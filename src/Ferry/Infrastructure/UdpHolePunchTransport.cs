using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Ferry.Models;

namespace Ferry.Infrastructure;

/// <summary>
/// UDP ホールパンチングによる NAT 越え P2P トランスポート。
/// STUN で外部エンドポイントを取得 → 両側から同時に UDP パケットを送信して NAT に穴を開ける。
/// 信頼性レイヤー（選択的 ACK + フラグメンテーション）で TCP 相当のメッセージ配信を保証する。
///
/// パケットフォーマット:
///   共通ヘッダー: [type: 1byte][seq: 4bytes]
///   DATA 追加:    [msgId: 4bytes][fragIdx: 2bytes][fragCount: 2bytes][data: Nbytes]
///   ACK:          ヘッダーの seq = ACK 対象シーケンス番号
///   PUNCH/PUNCH_ACK: ヘッダーのみ（ペイロードなし）
/// </summary>
public sealed class UdpHolePunchTransport : ITransport
{
    // === パケットフォーマット定数 ===
    private const int PacketHeaderSize = 5;     // type(1) + seq(4)
    private const int FragmentHeaderSize = 8;   // msgId(4) + fragIdx(2) + fragCount(2)
    private const int MaxUdpPayload = 1200;     // MTU 安全マージン
    private const int MaxFragmentData = MaxUdpPayload - PacketHeaderSize - FragmentHeaderSize; // 1187 bytes

    // === プロトコル定数 ===
    private const byte PktPunch = 0x01;
    private const byte PktPunchAck = 0x02;
    private const byte PktData = 0x03;
    private const byte PktAck = 0x04;

    // === 信頼性パラメータ ===
    private const int WindowSize = 128;         // 同時送信可能パケット数
    private const int RetransmitIntervalMs = 100;
    private const int RetransmitTimeoutMs = 300;
    private const int MaxFragments = 16384;     // 1メッセージ最大フラグメント数（攻撃者制御 fragCount による OOM 防止。約19MB相当）
    // rere #B1-007: 1 回の SendAsync が ACK 待ちで滞留できる上限。相手無応答 (クラッシュ等、UDP は
    // 切断イベントが無い) の検知線。再送は RetransmitIntervalMs で回り続けるため、健全な相手なら
    // 30 秒あれば必ず ACK が返る
    private const int SendDeadlineMs = 30_000;
    // rere #C2-003: 未完成のまま放置された受信中メッセージ (_receivingMessages) を掃除する TTL。
    // 一部フラグメントが恒久ロストし、送信側も SendDeadlineMs で諦めた message は永久に完成せず
    // 滞留する (最大 ~19MB/message。切断まで回収されない)。最終フラグメント到着からこの時間
    // 無進捗なら破棄する。SendDeadlineMs の 2 倍に取り、送信側が再送を続けている間 (届くたびに
    // LastFragmentTick が更新される) は決して落とさない = 健全な転送を誤って壊さない。
    private const int PartialMessageTtlMs = 60_000;
    // 確立後の NAT マッピング維持 keepalive 間隔。restricted-cone NAT の最短マッピング TTL(~21s)を
    // 確実に下回る 12s。FileMeta 送出〜FileApprove 承認待ち(最大 60s)のアイドル中に穴が失効するのを防ぐ。
    private const int KeepAliveIntervalMs = 12_000;

    // === ソケット ===
    private readonly UdpClient _udp;
    private IPEndPoint? _remoteEp;
    private CancellationTokenSource? _loopCts;

    // === 送信状態 ===
    private uint _nextSeq;
    private uint _nextMsgId;
    private readonly SemaphoreSlim _windowSem = new(WindowSize, WindowSize);
    private readonly ConcurrentDictionary<uint, SentPacketInfo> _sentPackets = new();
    private readonly ConcurrentDictionary<uint, PendingMessage> _pendingMessages = new();

    // === 受信状態 ===
    // 実際の受信ロックは ReceivingMessage 単位の `lock (msg)` で行う（HandleData 内）
    private readonly ConcurrentDictionary<uint, ReceivingMessage> _receivingMessages = new();

    // volatile: ReceiveLoop(書き) / HolePunchAsync・KeepAliveLoop(読み) / SetConnected(書き) が別スレッドで
    // 触るため、弱メモリモデル(ARM64 を win/osx/linux で配信)でも確立フラグの可視性を保証する。
    private volatile bool _isConnected;
    public bool IsConnected => _isConnected;
    public ConnectionRoute Route => ConnectionRoute.StunAssisted;

    /// <summary>複数ペア同時接続対応 Stage 1: 1 transport = 1 peer の対応関係を保持する。
    /// <see cref="DataReceivedEventArgs.PeerId"/> に常時付帯される。
    /// 生成側 (ConnectionService) が接続文脈の peerId(SessionId) を init で渡す。</summary>
    public string PeerId { get; init; } = string.Empty;

    public event EventHandler<DataReceivedEventArgs>? DataReceived;
    public event EventHandler? ChannelOpened;
    public event EventHandler? ChannelClosed;
    public event EventHandler<ConnectionRoute>? RouteChanged;

    public UdpHolePunchTransport()
    {
        _udp = new UdpClient(0, AddressFamily.InterNetwork); // IPv4 で OS にポートを自動割り当て
        _udp.Client.ReceiveBufferSize = 256 * 1024;
        _udp.Client.SendBufferSize = 256 * 1024;
    }

    /// <summary>
    /// 複数の STUN サーバーに順次問い合わせて外部 IP:port を取得する。
    /// 1つのサーバーが応答しなければ次のサーバーにフォールバックする。
    /// このソケットと同じ NAT マッピングを使うため、結果はそのままホールパンチに利用可能。
    /// 先頭は Cloudflare 公開 STUN (Tokyo PoP 近接、Anycast)。Cloudflare 障害時の従として Google 公開 STUN を残す。
    /// 自前 coturn (旧 1llum1n4t1.net VPS) は Cloudflare 移行に伴い撤去済み。
    /// </summary>
    private static readonly (string host, int port)[] StunServers =
    [
        ("stun.cloudflare.com", 3478),
        ("stun.l.google.com", 19302),
    ];

    public async Task<(string ip, int port)?> GetExternalEndpointAsync(CancellationToken ct = default)
    {
        foreach (var (host, port) in StunServers)
        {
            try
            {
                var result = await StunClient.GetExternalEndpointAsync(_udp, host, port, ct);
                if (result != null)
                {
                    Util.Logger.Log($"STUN 成功: {host}:{port} → {Util.Logger.MaskIp(result.Value.ip)}:{result.Value.port}");
                    return result;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw; // 外部キャンセルはそのまま伝播
            }
            catch (Exception ex)
            {
                Util.Logger.Log($"STUN 失敗: {host}:{port} → {ex.Message}", Util.LogLevel.Warning);
            }
        }

        Util.Logger.Log("全 STUN サーバーに接続失敗", Util.LogLevel.Warning);
        return null;
    }

    /// <summary>
    /// UDP ホールパンチングを実行して相手との接続を確立する。
    /// 両側が同時にこのメソッドを呼ぶことで NAT に穴を開ける。
    /// </summary>
    /// <param name="remoteIp">相手の外部 IP。</param>
    /// <param name="remotePort">相手の外部ポート。</param>
    /// <param name="ct">キャンセルトークン（タイムアウト制御用）。</param>
    public async Task HolePunchAsync(string remoteIp, int remotePort, CancellationToken ct = default)
    {
        if (!PeerEndpointPolicy.IsAllowedPort(remotePort))
            throw new ArgumentOutOfRangeException(nameof(remotePort), "UDP 接続先ポートが許可範囲外です");
        if (!IPAddress.TryParse(remoteIp, out var address) || !PeerEndpointPolicy.IsAllowedAddress(address))
            throw new ArgumentException("不正または許可されていない UDP 接続先です", nameof(remoteIp));

        _remoteEp = new IPEndPoint(address, remotePort);
        Util.Logger.Log($"UDP ホールパンチ開始: {Util.Logger.MaskIp(remoteIp)}:{remotePort}");

        // 受信ループを先に起動（PUNCH_ACK を受け取るため）
        StartBackgroundLoops();

        // PUNCH パケットを 200ms 間隔で送信し続ける
        var punchPacket = MakeHeaderOnlyPacket(PktPunch, 0);

        while (!ct.IsCancellationRequested && !IsConnected)
        {
            try
            {
                await _udp.SendAsync(punchPacket, _remoteEp, ct);
            }
            catch (SocketException ex)
            {
                Util.Logger.Log($"PUNCH 送信エラー: {ex.Message}", Util.LogLevel.Warning);
            }
            catch (OperationCanceledException)
            {
                // 送信中のキャンセルも待機中のキャンセルと同じく、確立済みかの判定へ抜ける
                break;
            }

            try
            {
                await Task.Delay(200, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        if (!IsConnected)
            throw new OperationCanceledException("UDP ホールパンチ失敗");

        Util.Logger.Log("UDP ホールパンチ成功！");
    }

    public Task SendAsync(byte[] data, CancellationToken ct = default)
        => SendAsync(data.AsMemory(), ct);

    /// <summary>
    /// P-1: ArrayPool 借用バッファを受け取り、MTU フラグメント化して送信する。
    /// 信頼性レイヤー（再送用）でフラグメント byte[] は保持が必要なため、
    /// フラグメント化時点で再送用配列にコピーする（入力バッファは即解放可能）。
    /// </summary>
    public async Task SendAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        if (!IsConnected || _remoteEp == null)
            throw new InvalidOperationException("接続されていません");

        var msgId = Interlocked.Increment(ref _nextMsgId);
        var fragments = FragmentMessage(data.Span, (uint)msgId);
        var pending = new PendingMessage(fragments.Length);
        _pendingMessages[(uint)msgId] = pending;

        // rere #B1-007: 相手プロセス消滅などで ACK が永久に返らないと、_windowSem (Release は ACK 経路のみ)
        // と Completion 待ちが hang する。ct を渡さない fire-and-forget 呼び出し (Reject/Pong) でも
        // 有界になるよう、送信単位のデッドラインを設ける
        using var deadlineCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadlineCts.CancelAfter(TimeSpan.FromMilliseconds(SendDeadlineMs));
        try
        {
            // 各フラグメントをウィンドウ制御付きで送信
            foreach (var frag in fragments)
            {
                await _windowSem.WaitAsync(deadlineCts.Token);

                var seq = (uint)Interlocked.Increment(ref _nextSeq);
                // シーケンス番号をパケットに書き込み（Slice で範囲を明示）
                BinaryPrimitives.WriteUInt32BigEndian(frag.AsSpan(1, 4), seq);

                var info = new SentPacketInfo((uint)msgId, frag);
                _sentPackets[seq] = info;

                try
                {
                    await _udp.SendAsync(frag, _remoteEp, deadlineCts.Token);
                }
                catch (SocketException ex)
                {
                    Util.Logger.Log($"UDP 送信エラー: {ex.Message}", Util.LogLevel.Warning);
                }
            }

            // 全フラグメントの ACK 完了を待つ
            await pending.Completion.Task.WaitAsync(deadlineCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"UDP 送信が ACK 待ちでタイムアウトしました ({SendDeadlineMs / 1000}s、相手無応答)");
        }
        finally
        {
            // 利用者のキャンセルも含め、送信が終了したら占有枠と再送バッファを回収する。
            // ACK 側と TryRemove で所有権を取り合うため二重 Release は起きない。
            var reclaimed = 0;
            foreach (var kv in _sentPackets)
            {
                if (kv.Value.MsgId == (uint)msgId && _sentPackets.TryRemove(kv.Key, out _))
                    reclaimed++;
            }
            if (reclaimed > 0)
            {
                try { _windowSem.Release(reclaimed); } catch (SemaphoreFullException) { }
            }
            _pendingMessages.TryRemove((uint)msgId, out _);
        }
    }

    public void Close()
    {
        if (!IsConnected && _loopCts == null) return;

        Util.Logger.Log("UDP 接続クローズ");
        _isConnected = false;

        _loopCts?.Cancel();
        _loopCts?.Dispose();
        _loopCts = null;

        try { _udp.Close(); } catch { }

        // rere #B1-005: ACK 待ちで停止中の SendAsync (特に ct なしの fire-and-forget 呼び出し) が
        // 永久待機しないよう、未完了の Completion を解決してから辞書を空にする
        foreach (var p in _pendingMessages.Values)
            p.Completion.TrySetException(new OperationCanceledException("UDP 接続がクローズされました"));

        // 未完成メッセージ・未 ACK パケットを解放（切断時のメモリ滞留を防止）
        _receivingMessages.Clear();
        _sentPackets.Clear();
        _pendingMessages.Clear();
    }

    public void Dispose()
    {
        var wasConnected = IsConnected;
        Close();
        _udp.Dispose();
        _windowSem.Dispose();
        if (wasConnected)
            ChannelClosed?.Invoke(this, EventArgs.Empty);
    }

    // === バックグラウンドループ ===

    private void StartBackgroundLoops()
    {
        if (_loopCts != null) return;
        _loopCts = new CancellationTokenSource();
        var ct = _loopCts.Token;

        _ = Task.Run(() => ReceiveLoopAsync(ct), ct);
        _ = Task.Run(() => RetransmitLoopAsync(ct), ct);
        _ = Task.Run(() => KeepAliveLoopAsync(ct), ct);
    }

    /// <summary>受信ループ: UDP パケットを読み取ってタイプ別にディスパッチする。</summary>
    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                UdpReceiveResult result;
                try
                {
                    result = await _udp.ReceiveAsync(ct);
                }
                catch (SocketException)
                {
                    break;
                }

                var packet = result.Buffer;
                if (packet.Length < PacketHeaderSize) continue;

                var type = packet[0];

                // rere レビュー #C-02: DATA / ACK は確立済みセッションの中身を動かすので、
                // 送信元が確立相手であることを必ず確認する（旧実装は HandleData / HandleAck に
                // 送信元を渡してすらおらず、任意の第三者が偽装パケットを注入できた）。
                // PUNCH / PUNCH_ACK は穴あけの性質上あらゆる送信元から来るので各ハンドラ側で判定する。
                if ((type == PktData || type == PktAck)
                    && (!IsConnected || !result.RemoteEndPoint.Equals(_remoteEp)))
                {
                    continue;
                }

                switch (type)
                {
                    case PktPunch:
                        HandlePunch(result.RemoteEndPoint);
                        break;
                    case PktPunchAck:
                        HandlePunchAck(result.RemoteEndPoint);
                        break;
                    case PktData:
                        HandleData(packet);
                        break;
                    case PktAck:
                        HandleAck(packet);
                        break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex)
        {
            Util.Logger.Log($"UDP 受信ループエラー: {ex.Message}", Util.LogLevel.Warning);
        }
        finally
        {
            if (IsConnected)
            {
                _isConnected = false;
                ChannelClosed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>
    /// 再送ループ: 未 ACK パケットを定期的に再送する。
    /// P-5: <see cref="Task.Delay(int, CancellationToken)"/> を <see cref="PeriodicTimer"/> に置換し、
    /// ループあたりの Task allocation を撲滅。再送タイムアウト超過のパケットを 1 周期で一括スキャンする。
    /// （RTT 推定は導入せず固定値のまま。動作中の信頼性レイヤーへの侵襲を最小化）
    /// </summary>
    private async Task RetransmitLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(RetransmitIntervalMs));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                if (_remoteEp == null) continue;

                var now = Environment.TickCount64;
                foreach (var kvp in _sentPackets)
                {
                    var info = kvp.Value;
                    if (now - info.SentAtTick > RetransmitTimeoutMs)
                    {
                        info.SentAtTick = now;
                        try
                        {
                            await _udp.SendAsync(info.Packet, _remoteEp, ct);
                        }
                        catch (OperationCanceledException)
                        {
                            // 全体キャンセル → ループ全体を終了
                            return;
                        }
                        catch
                        {
                            // rere レビュー #C1-001: 旧 `break` だと一時的な ENETUNREACH /
                            // EHOSTUNREACH / ObjectDisposedException で再送タイマー全停止 →
                            // _windowSem.WaitAsync が永久 hang。個別失敗は次のパケットへ continue する
                            continue;
                        }
                    }
                }

                // rere #C2-003: 未完成のまま放置された受信中メッセージを掃除する。
                // 送信側が SendDeadlineMs で諦めて再送が止まった partial message は永久に
                // 完成せず _receivingMessages に滞留する。最終フラグメント到着から
                // PartialMessageTtlMs 無進捗のものだけ破棄する (再送中は LastFragmentTick が
                // 更新され続けるので健全な転送は落ちない)。
                foreach (var kvp in _receivingMessages)
                {
                    if (now - kvp.Value.LastFragmentTick > PartialMessageTtlMs
                        && _receivingMessages.TryRemove(kvp.Key, out _))
                    {
                        Util.Logger.Log(
                            $"未完成の受信メッセージを TTL 掃除: msgId={kvp.Key}, " +
                            $"{kvp.Value.ReceivedCount}/{kvp.Value.TotalFragments} frag",
                            Util.LogLevel.Debug);
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }

    // === パケットハンドラ ===

    internal void HandlePunch(IPEndPoint from)
    {
        // 相手の PUNCH に PUNCH_ACK を返すのは無条件。これが相手側の双方向確認(相手の HandlePunchAck)を
        // 成立させる。ここに IsConnected ゲートを足すと、片側が先に確立して PUNCH 送信を止めた後に
        // 相手の PUNCH へ ACK を返さなくなり相互収束しない＝デッドロックするので絶対に足さない。
        //
        // ⚠ ただし ACK の返送先を `from` にするのと、送信先 `_remoteEp` を書き換えるのは別物。
        // rere レビュー #C-02: 旧実装は確立後でも無条件に `_remoteEp = from` していたため、
        // 転送中のローカル UDP ポートへ 5 バイトの PUNCH を 1 通投げるだけで以降の全チャンク・
        // 再送・ACK の宛先が攻撃者側へ移る（正規ピアには 1 バイトも届かない）転送ハイジャックが
        // 成立した。確立後はエンドポイントを固定し、ACK だけを要求元へ返す。
        if (!IsConnected)
            _remoteEp = from;
        else if (!from.Equals(_remoteEp))
            Util.Logger.Log($"確立済み UDP セッションに別エンドポイントから PUNCH: {Util.Logger.MaskIp(from.Address.ToString())} → 宛先は据え置き", Util.LogLevel.Warning);

        SendHeaderOnlyPacketFireAndForget(PktPunchAck, 0, from);

        // ⚠ ここでは確立しない。相手の PUNCH 受信は「相手→こちら」方向の開通確認に過ぎず、
        // 「こちら→相手」の開通(自分の PUNCH が相手 NAT を通って PUNCH_ACK が返る)は HandlePunchAck で確認する。
        // 片方向だけで確立して即データ(FileMeta)を送ると、相手 NAT にこちら向けの穴が開く前に落ちる
        // （別NAT間で承認待ち60sタイムアウト→切断する片肺誤確立バグの根本原因。2026-06-18 修正）。
        if (!IsConnected)
            Util.Logger.Log($"UDP PUNCH 受信: {Util.Logger.MaskIp(from.Address.ToString())}:{from.Port} → PUNCH_ACK 返送（双方向確認待ち）");
    }

    internal void HandlePunchAck(IPEndPoint from)
    {
        // PUNCH_ACK 受信 = 自分の PUNCH が相手 NAT を通って届き、相手が ACK を返した
        // = 「こちら→相手」方向の開通確認。ここで初めて双方向開通とみなして確立する。
        // #C-02: HandlePunch と同じ理由で、確立後のエンドポイント差し替えは受け付けない。
        if (IsConnected)
        {
            if (!from.Equals(_remoteEp))
                Util.Logger.Log($"確立済み UDP セッションに別エンドポイントから PUNCH_ACK: {Util.Logger.MaskIp(from.Address.ToString())} → 無視", Util.LogLevel.Warning);
            return;
        }

        _remoteEp = from;
        {
            Util.Logger.Log($"UDP PUNCH_ACK 受信: {Util.Logger.MaskIp(from.Address.ToString())}:{from.Port} → 接続確立（双方向開通確認）");
            SetConnected();
        }
    }

    internal void HandleData(byte[] packet)
    {
        // 確立前（双方向開通確認の前）に届いた DATA は ACK も配送もせずドロップする。
        // 非対称タイミング: 片側が PUNCH_ACK を先に受けて確立→送信開始する一方、もう片側は自分の
        // PUNCH_ACK 到着まで HolePunchAsync に留まり、ConnectionService がまだ DataReceived を購読していない。
        // ここで ACK を返すと送信側が再送を止め、確立前に届いた最初のアプリメッセージ（SecureHello/FileMeta）が
        // ロストする。ドロップすれば送信側は ACK 不達で再送を続け、確立・購読が済んでから正しく受信できる。
        if (!IsConnected) return;

        if (packet.Length < PacketHeaderSize + FragmentHeaderSize) return;

        // P-4: BinaryPrimitives.Read* を 1 度の AsSpan() からスライスして読む
        var packetSpan = packet.AsSpan();
        var seq = BinaryPrimitives.ReadUInt32BigEndian(packetSpan.Slice(1, 4));
        var msgId = BinaryPrimitives.ReadUInt32BigEndian(packetSpan.Slice(5, 4));
        var fragIdx = BinaryPrimitives.ReadUInt16BigEndian(packetSpan.Slice(9, 2));
        var fragCount = BinaryPrimitives.ReadUInt16BigEndian(packetSpan.Slice(11, 2));

        // 攻撃者制御の生値を弾く（OOM・配列外アクセス防止）
        if (fragCount == 0 || fragCount > MaxFragments || fragIdx >= fragCount) return;

        // フラグメントのペイロード長も上限と突き合わせる。正規の送信側は MaxFragmentData 以下しか作らない。
        // 未検証だと UDP の最大長 (~64KB) のフラグメントを MaxFragments 個まで保持でき、
        // MaxFragments の見積り (約 19MB) を大きく超えるメモリを消費させられる。ACK も返さず捨てる。
        if (packet.Length - (PacketHeaderSize + FragmentHeaderSize) > MaxFragmentData)
        {
            Util.Logger.Log(
                $"UDP 受信: 上限超過のフラグメントを破棄 (payload={packet.Length - (PacketHeaderSize + FragmentHeaderSize)}B, 上限={MaxFragmentData}B)",
                Util.LogLevel.Debug);
            return;
        }

        // P-4: ACK は 5 バイトの固定長ヘッダのみ。byte[] を新規確保せず、fire-and-forget の
        // 内部で ArrayPool 借用 → SendAsync(ReadOnlyMemory) → Return で alloc を 0 に近づける。
        if (_remoteEp != null)
            SendHeaderOnlyPacketFireAndForget(PktAck, seq, _remoteEp);

        // フラグメントデータを抽出
        var dataOffset = PacketHeaderSize + FragmentHeaderSize;
        var fragData = packetSpan.Slice(dataOffset).ToArray();

        // メッセージ再構築
        var msg = _receivingMessages.GetOrAdd(msgId, _ => new ReceivingMessage(fragCount));

        lock (msg)
        {
            // 確保済み配列長で再検証（同一 msgId で異なる fragCount を送る攻撃を防ぐ）
            if (fragIdx >= msg.Received.Length) return;
            if (msg.Received[fragIdx]) return; // 重複パケット

            msg.Fragments[fragIdx] = fragData;
            msg.Received[fragIdx] = true;
            msg.ReceivedCount++;
            msg.LastFragmentTick = Environment.TickCount64;  // rere #C2-003: TTL 掃除の基準を更新

            if (msg.ReceivedCount != msg.TotalFragments) return;
        }

        // 全フラグメント受信完了 → メッセージを再構築して配信
        _receivingMessages.TryRemove(msgId, out _);

        // 1パスでサイズ計算とコピーを同時実行
        var totalSize = 0;
        for (var i = 0; i < msg.TotalFragments; i++)
            totalSize += msg.Fragments[i].Length;

        var fullData = new byte[totalSize];
        var offset = 0;
        for (var i = 0; i < msg.TotalFragments; i++)
        {
            msg.Fragments[i].CopyTo(fullData.AsSpan(offset));
            offset += msg.Fragments[i].Length;
        }

        DataReceived?.Invoke(this, new DataReceivedEventArgs(PeerId, fullData));
    }

    private void HandleAck(byte[] packet)
    {
        if (packet.Length < PacketHeaderSize) return;
        var ackedSeq = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(1, 4));

        if (!_sentPackets.TryRemove(ackedSeq, out var info)) return;

        // ウィンドウスロットを解放
        try { _windowSem.Release(); } catch (SemaphoreFullException) { }

        // メッセージの全フラグメント ACK チェック
        if (_pendingMessages.TryGetValue(info.MsgId, out var pending))
        {
            if (Interlocked.Increment(ref pending.AckedCount) == pending.TotalFragments)
            {
                pending.Completion.TrySetResult();
                _pendingMessages.TryRemove(info.MsgId, out _);
            }
        }
    }

    /// <summary>
    /// 確立後の NAT マッピング維持 keepalive。FileMeta 送出後〜FileApprove 承認待ち(最大 60s)の
    /// アイドル区間で restricted-cone NAT のマッピング TTL(最短 ~21s)が失効し、相手からの逆送
    /// パケットが落ちるのを防ぐ。確立後は PUNCH を定期送信し、相手の HandlePunch が無条件で
    /// PUNCH_ACK を返すことで相互に穴を維持する。信頼層 window を消費しない fire-and-forget 送出。
    /// </summary>
    private async Task KeepAliveLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(KeepAliveIntervalMs));
        var punch = MakeHeaderOnlyPacket(PktPunch, 0);
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                var ep = _remoteEp;
                if (IsConnected && ep != null)
                {
                    // ct を伝播してクローズ時に送信を即中断する（.NET 6+ の ReadOnlyMemory オーバーロード）。
                    try { await _udp.SendAsync(punch, ep, ct); }
                    catch (SocketException) { /* 一過性は無視。次周期で再送 */ }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex)
        {
            // バックグラウンドタスクの未処理例外でアプリを巻き込まない（ReceiveLoop と同方針）。
            Util.Logger.Log($"UDP KeepAlive ループで予期せぬエラー: {ex.Message}", Util.LogLevel.Warning);
        }
    }

    private void SetConnected()
    {
        _isConnected = true;
        ChannelOpened?.Invoke(this, EventArgs.Empty);
        RouteChanged?.Invoke(this, ConnectionRoute.StunAssisted);
    }

    // === フラグメンテーション ===

    /// <summary>メッセージをフラグメントに分割し、送信可能なパケットを生成する。
    /// P-1: 入力を <see cref="ReadOnlySpan{T}"/> に変更し、ArrayPool 借用バッファをコピーなしで読めるようにした。
    /// 生成するパケット byte[] は再送ループで保持する必要があるためそのまま byte[] のまま。</summary>
    private static byte[][] FragmentMessage(ReadOnlySpan<byte> data, uint msgId)
    {
        var fragCount = (data.Length + MaxFragmentData - 1) / MaxFragmentData;
        if (fragCount == 0) fragCount = 1; // 空メッセージでも1フラグメント

        var packets = new byte[fragCount][];

        for (var i = 0; i < fragCount; i++)
        {
            var fragOffset = i * MaxFragmentData;
            var fragLen = Math.Min(MaxFragmentData, data.Length - fragOffset);

            var packet = new byte[PacketHeaderSize + FragmentHeaderSize + fragLen];
            var packetSpan = packet.AsSpan();
            packetSpan[0] = PktData;
            // seq は送信時に書き込む（ここでは 0）
            BinaryPrimitives.WriteUInt32BigEndian(packetSpan.Slice(5, 4), msgId);
            BinaryPrimitives.WriteUInt16BigEndian(packetSpan.Slice(9, 2), (ushort)i);
            BinaryPrimitives.WriteUInt16BigEndian(packetSpan.Slice(11, 2), (ushort)fragCount);
            data.Slice(fragOffset, fragLen).CopyTo(packetSpan.Slice(PacketHeaderSize + FragmentHeaderSize));

            packets[i] = packet;
        }

        return packets;
    }

    // === バイナリヘルパー ===

    /// <summary>
    /// ヘッダーのみのパケット（PUNCH / PUNCH_ACK 用、5 byte）を生成する。
    /// HolePunchAsync ループで使い回されるため byte[] のまま保持できる用途向け。
    /// </summary>
    private static byte[] MakeHeaderOnlyPacket(byte type, uint seq)
    {
        var packet = new byte[PacketHeaderSize];
        packet[0] = type;
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(1, 4), seq);
        return packet;
    }

    /// <summary>
    /// P-4: ACK / PUNCH_ACK 等の 5 バイト固定パケットを ArrayPool 借用バッファで送信する。
    /// 受信ループのホットパスで <c>new byte[5]</c> を毎回 alloc するのを避けるため、
    /// 借用 → <see cref="UdpClient.SendAsync(ReadOnlyMemory{byte}, IPEndPoint, CancellationToken)"/>
    /// → 完了後 Return の fire-and-forget で発射する。
    /// 失敗時のログは握りつぶす（ACK は冪等で再送ループ側がリカバリするため）。
    /// </summary>
    private void SendHeaderOnlyPacketFireAndForget(byte type, uint seq, IPEndPoint to)
    {
        var rented = System.Buffers.ArrayPool<byte>.Shared.Rent(PacketHeaderSize);
        rented[0] = type;
        BinaryPrimitives.WriteUInt32BigEndian(rented.AsSpan(1, 4), seq);

        // Rent は要求以上の長さを返すため、明示的に PacketHeaderSize 分だけスライスして渡す。
        _ = SendAndReturnAsync(_udp, new ReadOnlyMemory<byte>(rented, 0, PacketHeaderSize), to, rented);

        static async Task SendAndReturnAsync(UdpClient udp, ReadOnlyMemory<byte> payload, IPEndPoint to, byte[] rented)
        {
            try
            {
                // .NET 6+ の ReadOnlyMemory オーバーロード。借用バッファを直接渡せる。
                await udp.SendAsync(payload, to);
            }
            catch
            {
                // ACK 送信失敗は呼び出し側で握りつぶす（再送ループでリカバリ）
            }
            finally
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    // === 内部クラス ===

    private sealed class SentPacketInfo
    {
        public readonly uint MsgId;
        public readonly byte[] Packet;
        public long SentAtTick;

        public SentPacketInfo(uint msgId, byte[] packet)
        {
            MsgId = msgId;
            Packet = packet;
            SentAtTick = Environment.TickCount64;
        }
    }

    private sealed class PendingMessage
    {
        public readonly int TotalFragments;
        public int AckedCount;
        public readonly TaskCompletionSource Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public PendingMessage(int totalFragments) => TotalFragments = totalFragments;
    }

    private sealed class ReceivingMessage
    {
        public readonly int TotalFragments;
        public readonly byte[][] Fragments;
        public readonly bool[] Received;
        public int ReceivedCount;
        /// <summary>最後にフラグメントを受信した tick(ms)。rere #C2-003 の TTL 掃除に使う。</summary>
        public long LastFragmentTick;

        public ReceivingMessage(int totalFragments)
        {
            TotalFragments = totalFragments;
            Fragments = new byte[totalFragments][];
            Received = new bool[totalFragments];
            LastFragmentTick = Environment.TickCount64;
        }
    }
}
