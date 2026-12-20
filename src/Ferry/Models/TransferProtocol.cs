namespace Ferry.Models;

/// <summary>
/// DataChannel メッセージの種別定数。
/// </summary>
public static class TransferProtocol
{
    /// <summary>ファイルメタデータ (JSON)。</summary>
    public const byte FileMeta = 0x01;

    /// <summary>ファイルチャンク [TransferId (16byte)] [chunkIndex (4byte)] [data]。</summary>
    public const byte FileChunk = 0x02;

    /// <summary>ファイル受信完了確認 [status (1byte)] [sha256 (32byte)]。</summary>
    public const byte FileAck = 0x03;

    /// <summary>ファイル受信拒否 [TransferId (16byte)] [reason (UTF-8)]。
    /// v1.0.38 で TransferId プレフィックスを追加 (同時複数転送の承認待ちを区別するため)。</summary>
    public const byte FileReject = 0x04;

    /// <summary>ファイル SHA-256 ハッシュ後送り [sha256 (32byte)]。
    /// P-3: 旧プロトコルは FileMeta に事前計算済みハッシュを入れていたが、
    /// 送信側でファイルを 2 度読み (ハッシュ計算 + 送信) する必要があった。
    /// 新プロトコルではチャンク送信中に IncrementalHash で並行計算し、最後にこのメッセージで送る。</summary>
    public const byte FileHash = 0x05;

    /// <summary>受信側がファイル受信を承認したことを送信側に通知する [TransferId (16byte)]。
    /// v1.0.38 で追加。送信側はこのメッセージを受信するまでチャンクを送らないので、
    /// 承認前の大量チャンク到着 → バッファ上限超過破棄 → ファイル破損というバグを根本解決する。
    /// AutoAcceptFileTransfer=true の場合、受信側は FileMeta 受信直後に自動で送信する。</summary>
    public const byte FileApprove = 0x06;

    /// <summary>【廃止・受信のみ互換】旧版がリレー経路のフロー制御用に送っていた ACK
    /// [TransferId (16byte)] [receivedChunkCount (4byte, BigEndian)]。
    /// リレー経路の撤去に伴い現行版は送受信ともフロー制御を持たない。旧版の受信側から届いた場合に
    /// 「不明メッセージ」警告を出さず無視するため、種別番号だけを予約として残す（再利用しない）。</summary>
    public const byte FileFlowAck = 0x07;

    /// <summary>フォルダ送信操作の終了 [BatchId 16byte]。旧版は未知メッセージとして無視する。</summary>
    public const byte FolderBatchEnd = 0x08;

    /// <summary>rere #D-001(b): セッション暗号ハンドシェイクの Hello [sessionNonce(16)][challenge(16)]。
    /// 接続確立直後に暗号対応の両端が送り合い、セッション鍵 nonce と相互認証チャレンジを交換する。
    /// transport 上の認証ゲートで消費し、TransferService には渡さない（平文経路では無視）。</summary>
    public const byte SecureHello = 0x30;

    /// <summary>rere #D-001(b): セッション暗号ハンドシェイクの Confirm [HMAC response(32)]。
    /// 相手の challenge への HMAC 応答。検証成功で暗号セッション確立、不一致なら即切断。</summary>
    public const byte SecureConfirm = 0x31;

    /// <summary>キープアライブ送信。</summary>
    public const byte Ping = 0x10;

    /// <summary>キープアライブ応答。</summary>
    public const byte Pong = 0x11;

    /// <summary>転送レジュームリクエスト [TransferId (16byte)] [LastChunkIndex (4byte)]。</summary>
    public const byte ResumeRequest = 0x20;

    /// <summary>転送レジューム応答。V1: [TransferId(16)][Status(1)][LastChunkIndex(4)]。
    /// rere #D-005 V2: [TransferId(16)][Status(1)][totalChunks(4 BigEndian)][packed bitmap((totalChunks+7)/8)]
    /// で受信済みチャンクを bitmap 返却（順不同・穴あき対応、FileChunker.CreateResumeResponseMessageV2）。種別は共通 0x21。
    /// ⚠️ 現状 TransferService.HandleResumeResponse は **V1 ParseResumeResponse のまま**。V2 は未配線（段階2 で結線予定）。</summary>
    public const byte ResumeResponse = 0x21;

    /// <summary>チャンクサイズ (64KB)。
    /// P-15: 旧 16KB から 4 倍化。1GB 転送のチャンク数を 65,536 → 16,384 に削減し、
    /// プロトコルヘッダー overhead を 1.4MB → 344KB へ圧縮。UDP transport は内部で
    /// MTU 1187 bytes にフラグメント化されるため、上位プロトコルから見て影響なし。</summary>
    public const int ChunkSize = 65_536;

    /// <summary>チャンクメッセージのヘッダ長 = 種別(1) + TransferId(16) + chunkIndex(4)。</summary>
    public const int ChunkHeaderSize = 1 + 16 + 4;

    /// <summary>送信バッファ閾値 (256KB)。これを超えたら送信を一時停止する。
    /// ChunkSize 4 倍化に合わせて閾値も 4 倍に拡大。</summary>
    public const int BufferedAmountThreshold = 262_144;

    /// <summary>受信を受け付ける FileSize の絶対上限 (1TB)。
    /// rere #A2-001: <see cref="Infrastructure.FileChunker.CalculateTotalChunks"/> の int キャストは
    /// FileSize ≈ 137TB 超で桁溢れし、悪意ある FileMeta の負/折り返し TotalChunks が
    /// 「再計算値との一致検証」を素通りして new bool[負値] の未処理例外を起こす。
    /// 一致検証より前にこの上限で弾くことで桁溢れ域に到達させない (1TB = TotalChunks 約 1,600 万)。</summary>
    public const long MaxFileSizeBytes = 1L << 40;
}
