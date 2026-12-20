using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using Ferry.Infrastructure;
using Ferry.Models;
using Ferry.Services;
using NSubstitute;

namespace Ferry.Tests.Services;

/// <summary>
/// 複数ペアの Session 独立性を固定する。単数の State / ConnectedPeer / Route は「最後のイベントの投影」であり、
/// 別 peer の Session（State / Transport / Signaling / PairId）へ書き込んではならない。
/// 旧 SyncShadowSession は SetState のたびに単数フィールドを ConnectedPeer（無ければ最後に listen を始めた peer）の
/// Session へ複製しており、B へ接続すると C の listener が Connecting のまま固まる、A 接続中に C へ接続を始めると
/// A が ConnectedPeers から消える、といった退行を起こしていた。
/// 実 TCP（ループバック）で接続を確立し、シグナリングだけ fake にして Session の状態を観測する。
/// </summary>
public class ConnectionServiceMultiPeerSessionTests
{
    // self < 各 peer（CompareOrdinal）にして role調停の譲歩分岐を通さず、素の offerer 経路だけを使う。
    private static readonly string Self = new('a', 32);
    private static readonly string PeerB = new('b', 32);
    private static readonly string PeerC = new('c', 32);

    private static readonly BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly Type SessionType = typeof(ConnectionService).GetNestedType("ConnectionSession", BindingFlags.NonPublic)!;

    private static string PairIdOf(string peer) => $"{Self}_{peer}";

    private static object? FindSession(ConnectionService svc, string peerId)
    {
        var sessions = typeof(ConnectionService).GetField("_sessions", NonPublicInstance)!.GetValue(svc)!;
        var args = new object?[] { peerId, null };
        var found = (bool)sessions.GetType().GetMethod("TryGetValue")!.Invoke(sessions, args)!;
        return found ? args[1] : null;
    }

    private static PeerState SessionStateOf(ConnectionService svc, string peerId)
    {
        var session = FindSession(svc, peerId);
        return session == null ? PeerState.Disconnected : (PeerState)SessionType.GetProperty("State")!.GetValue(session)!;
    }

    private static object? SessionPropertyOf(ConnectionService svc, string peerId, string property)
    {
        var session = FindSession(svc, peerId);
        return session == null ? null : SessionType.GetProperty(property)!.GetValue(session);
    }

    private static async Task WaitUntilAsync(Func<bool> cond, int timeoutMs = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!cond() && sw.ElapsedMilliseconds < timeoutMs)
            await Task.Delay(25, TestContext.Current.CancellationToken);
        Assert.True(cond());
    }

    /// <summary>fake シグナリング。offer の TCP ポートを記録し、answer は <see cref="ReleaseAnswer"/> まで返さない。</summary>
    private sealed class Harness : IDisposable
    {
        public ISignalingService Sig { get; } = Substitute.For<ISignalingService>();
        public ConnectionService Svc { get; }
        private readonly ConcurrentDictionary<string, int> _offerPorts = new();
        private readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _answers = new();
        private readonly ConcurrentDictionary<string, byte> _failingOfferPeers = new();
        private readonly List<TcpClient> _clients = [];

        public Harness()
        {
            Sig.TryReadOfferOnceAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<long>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult<string?>(null));
            Sig.ReadProbeOffersAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult<IReadOnlyList<(string Nonce, string Sdp)>>([]));
            Sig.SendSdpOfferAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(ci =>
                {
                    var pairId = ci.ArgAt<string>(0);
                    if (_failingOfferPeers.Keys.Any(p => pairId.EndsWith(p, StringComparison.Ordinal)))
                        throw new InvalidOperationException("offer 送信失敗（テスト用）");
                    using var doc = JsonDocument.Parse(ci.ArgAt<string>(2));
                    _offerPorts[pairId] = doc.RootElement.GetProperty("port").GetInt32();
                    return Task.CompletedTask;
                });
            Sig.WaitForAnswerAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(ci => AnswerSource(ci.ArgAt<string>(1)).Task.WaitAsync(ci.ArgAt<CancellationToken>(2)));
            Svc = new ConnectionService(Self, "TestPC", signalingFactory: () => Sig);
        }

        private TaskCompletionSource<string> AnswerSource(string peerId) =>
            _answers.GetOrAdd(peerId, _ => new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously));

        public void FailOfferFor(string peerId) => _failingOfferPeers[peerId] = 0;

        public void ReleaseAnswer(string peerId) => AnswerSource(peerId).TrySetResult("{\"from\":\"" + peerId + "\"}");

        public Task WaitForOfferAsync(string peerId) => WaitUntilAsync(() => _offerPorts.ContainsKey(PairIdOf(peerId)));

        /// <summary>offer を出した相手として TCP 接続する（= 相手側が offer の待ち受けに繋ぐ）。</summary>
        public async Task<TcpClient> AcceptAsRemoteAsync(string peerId)
        {
            var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, _offerPorts[PairIdOf(peerId)], TestContext.Current.CancellationToken);
            _clients.Add(client);
            return client;
        }

        /// <summary>ConnectToPeerAsync を完走させ、確立済みの接続（相手側ソケット）を返す。</summary>
        public async Task<TcpClient> ConnectAsync(string peerId)
        {
            var connecting = Svc.ConnectToPeerAsync(peerId, TestContext.Current.CancellationToken);
            await WaitForOfferAsync(peerId);
            var client = await AcceptAsRemoteAsync(peerId);
            // TCP accept が answer より先に勝った（= session.Transport が据え付け済み）のを見てから answer を返す。
            await WaitUntilAsync(() => SessionPropertyOf(Svc, peerId, "Transport") != null);
            ReleaseAnswer(peerId);
            await connecting.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            return client;
        }

        public void Dispose()
        {
            Svc.Dispose();
            foreach (var c in _clients) c.Dispose();
        }
    }

    [Fact]
    public async Task 別peerへ接続しても全ペア監視中のlistenerがConnectingのまま固まらない()
    {
        using var h = new Harness();
        // 起動時の「全ペア listen」。_currentListeningPeerId は最後に開始した C になる。
        h.Svc.StartListeningForConnection(PeerB);
        h.Svc.StartListeningForConnection(PeerC);

        using var remoteB = await h.ConnectAsync(PeerB);

        Assert.Equal(PeerState.Connected, h.Svc.State);
        Assert.Equal([PeerB], h.Svc.ConnectedPeers.Keys.ToArray());
        Assert.Equal(PeerState.Connected, SessionStateOf(h.Svc, PeerB));
        // C は B の接続に巻き込まれず待機のまま（Connecting のままだと offer を処理できず、C からの送信も 30s 待たされる）。
        Assert.Equal(PeerState.Disconnected, SessionStateOf(h.Svc, PeerC));
        Assert.Null(SessionPropertyOf(h.Svc, PeerC, "Transport"));
        Assert.Null(SessionPropertyOf(h.Svc, PeerC, "ConnectedPeer"));
    }

    [Fact]
    public async Task 接続中のpeerがある間に別peerへ接続を始めても接続中peerがConnectedPeersに残る()
    {
        using var h = new Harness();
        using var remoteB = await h.ConnectAsync(PeerB);
        var transportB = SessionPropertyOf(h.Svc, PeerB, "Transport");
        Assert.NotNull(transportB);

        // C への接続を始める（answer 待ちで Connecting に留め置く）。
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var connectingC = h.Svc.ConnectToPeerAsync(PeerC, cts.Token);
        await h.WaitForOfferAsync(PeerC);
        Assert.Equal(PeerState.Connecting, SessionStateOf(h.Svc, PeerC));

        // B は C の接続試行に巻き込まれず Connected のまま（ConnectedPeers から消えると送信 VM が B へ再接続を始める）。
        Assert.Equal(PeerState.Connected, SessionStateOf(h.Svc, PeerB));
        Assert.Contains(PeerB, h.Svc.ConnectedPeers.Keys);
        Assert.Same(transportB, SessionPropertyOf(h.Svc, PeerB, "Transport"));

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connectingC);
        Assert.Contains(PeerB, h.Svc.ConnectedPeers.Keys);
        Assert.Same(transportB, SessionPropertyOf(h.Svc, PeerB, "Transport"));
    }

    [Fact]
    public async Task 接続中のpeerがある間に別peerへの接続が失敗しても接続中peerの受信と切断通知が保たれる()
    {
        using var h = new Harness();
        using var remoteB = await h.ConnectAsync(PeerB);
        var transportB = SessionPropertyOf(h.Svc, PeerB, "Transport");
        Assert.NotNull(transportB);

        var lost = new ConcurrentQueue<string>();
        h.Svc.ConnectionLost += (_, e) => lost.Enqueue(e.PeerId);

        // C への offer 送信が失敗 → C は Error。B の Session（Transport / State）は無傷でなければならない。
        h.FailOfferFor(PeerC);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => h.Svc.ConnectToPeerAsync(PeerC, TestContext.Current.CancellationToken));

        Assert.Equal(PeerState.Error, SessionStateOf(h.Svc, PeerC));
        Assert.Equal(PeerState.Connected, SessionStateOf(h.Svc, PeerB));
        Assert.Contains(PeerB, h.Svc.ConnectedPeers.Keys);
        Assert.Same(transportB, SessionPropertyOf(h.Svc, PeerB, "Transport"));

        // B 側の切断は B の transport から検知でき、ConnectionLost(B) が出る（transport が捨てられていると無音になる）。
        remoteB.Close();
        await WaitUntilAsync(() => lost.Contains(PeerB));
        Assert.Equal(PeerState.Disconnected, SessionStateOf(h.Svc, PeerB));
        Assert.DoesNotContain(PeerB, h.Svc.ConnectedPeers.Keys);
    }

    [Fact]
    public async Task TCP確立後の確認応答待ちでキャンセルされるとtransportが破棄され単数aliasにも残らない()
    {
        using var h = new Harness();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var connecting = h.Svc.ConnectToPeerAsync(PeerB, cts.Token);
        await h.WaitForOfferAsync(PeerB);
        using var remote = await h.AcceptAsRemoteAsync(PeerB);
        // TCP を据え付けた後、answer（確認応答）を返さないままキャンセルする。
        await WaitUntilAsync(() => SessionPropertyOf(h.Svc, PeerB, "Transport") != null);

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connecting);

        Assert.Equal(PeerState.Disconnected, SessionStateOf(h.Svc, PeerB));
        Assert.Null(SessionPropertyOf(h.Svc, PeerB, "Transport"));
        Assert.Null(typeof(ConnectionService).GetField("_transport", NonPublicInstance)!.GetValue(h.Svc));
        Assert.Equal(PeerState.Disconnected, h.Svc.State);
        // transport が実際に Dispose されていれば、相手側のソケットは閉じられて EOF（または切断）を観測する。
        var buffer = new byte[16];
        using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        readTimeout.CancelAfter(TimeSpan.FromSeconds(3));
        int read;
        try { read = await remote.GetStream().ReadAsync(buffer, readTimeout.Token); }
        catch (IOException) { read = 0; }
        Assert.Equal(0, read);
    }

    [Fact]
    public async Task 接続確立後もpeerごとのsignalingとpairIdが保たれる()
    {
        // 接続用の signaling は peer ごとに NewSignaling() で作る。単数の _signaling（ペアリング用）で上書きされると、
        // 本来の signaling がリークし、後の Dispose がペアリング用を巻き込んで破棄する。
        // ペアリング用の単数 _signaling は未生成（null）なので、旧実装では Connected 遷移で Session.Signaling が null になった。
        using var h = new Harness();
        using var remoteB = await h.ConnectAsync(PeerB);

        Assert.Same(h.Sig, SessionPropertyOf(h.Svc, PeerB, "Signaling"));
        Assert.Equal(PairIdOf(PeerB), SessionPropertyOf(h.Svc, PeerB, "PairId"));
    }
}
