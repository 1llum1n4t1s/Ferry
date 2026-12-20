using Ferry.Models;
using Ferry.Services;
using Ferry.ViewModels;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Ferry.Tests.ViewModels;

/// <summary>
/// TransferViewModel のファイル送信、レジューム、進捗更新、イベントハンドリングを検証する。
/// </summary>
public class TransferViewModelTests : IDisposable
{
    private readonly IConnectionService _connectionService;
    private readonly ITransferService _transferService;
    private readonly ConnectionViewModel _connectionViewModel;
    private readonly string _tempDir;

    private readonly ISettingsService _settingsService;

    public TransferViewModelTests()
    {
        _connectionService = Substitute.For<IConnectionService>();
        _transferService = Substitute.For<ITransferService>();
        _tempDir = Path.Combine(Path.GetTempPath(), $"FerryTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        // ConnectionViewModel のスタブ依存
        var qrCodeService = Substitute.For<IQrCodeService>();
        _settingsService = Substitute.For<ISettingsService>();
        _settingsService.Settings.Returns(new AppSettings { DisplayName = "TestPC" });
        var peerRegistry = Substitute.For<IPeerRegistryService>();
        peerRegistry.GetPairedPeers().Returns(new List<PairedPeer>());
        // rere #B1-001: presence ファクトリはスタブ。テストは StartPresenceMonitoring を呼ばないので Create は走らない。
        var presenceFactory = Substitute.For<IPresenceServiceFactory>();
        _connectionViewModel = new ConnectionViewModel(_connectionService, qrCodeService, _settingsService, peerRegistry, presenceFactory);
    }

    private TransferViewModel CreateViewModel(bool withSelectedPeer = false)
    {
        if (withSelectedPeer)
        {
            _connectionViewModel.SelectedPeer = new PairedPeer { PeerId = "test-peer", DisplayName = "TestPeer" };
            var peerInfo = new PeerInfo { SessionId = "test-peer", DisplayName = "TestPeer", State = PeerState.Connected };
            // v1.0.47: EnsureConnectedAsync が ConnectedPeer.SessionId == peer.PeerId を要求するため、
            // 接続済みシナリオでは ConnectedPeer も同じ SessionId を返すよう mock を整える。
            _connectionService.ConnectedPeer.Returns(peerInfo);
            // 複数ペア対応 Stage 5: EnsureConnectedToPeerAsync は ConnectedPeers 集合で接続済みを判定する。
            _connectionService.ConnectedPeers.Returns(new Dictionary<string, PeerInfo> { ["test-peer"] = peerInfo });
        }
        // v1.0.38: TransferViewModel が ISettingsService に依存するようになった (AutoAccept チェック用)
        return new TransferViewModel(_connectionService, _transferService, _connectionViewModel, _settingsService);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, true);
    }

    /// <summary>一時ファイルを作成して絶対パスを返す。</summary>
    private string CreateTempFile(string name = "test.txt", int sizeBytes = 100)
    {
        var path = Path.Combine(_tempDir, name);
        File.WriteAllBytes(path, new byte[sizeBytes]);
        return path;
    }

    // === SendFilesAsync ===

    [Fact]
    public async Task SendFilesAsync_未接続時は何もしないこと()
    {
        _connectionService.State.Returns(PeerState.Disconnected);
        var filePath = CreateTempFile();

        using var vm = CreateViewModel();
        await vm.SendFilesCommand.ExecuteAsync(new[] { filePath });

        Assert.Empty(vm.Transfers);
        await _transferService.DidNotReceive().SendFileAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<Guid?>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SendFilesAsync_正常送信でTransferItemがCompletedになること()
    {
        _connectionService.State.Returns(PeerState.Connected);
        var filePath = CreateTempFile("send.txt", 200);

        using var vm = CreateViewModel(withSelectedPeer: true);
        await vm.SendFilesCommand.ExecuteAsync(new[] { filePath });

        Assert.Single(vm.Transfers);
        var item = vm.Transfers[0];
        Assert.Equal("send.txt", item.FileName);
        Assert.Equal(200, item.FileSize);
        Assert.Equal(TransferDirection.Send, item.Direction);
        Assert.Equal(TransferState.Completed, item.State);
        Assert.Equal(200, item.TransferredBytes);
    }

    [Fact]
    public async Task SendFilesAsync_例外発生時にTransferItemがErrorになること()
    {
        _connectionService.State.Returns(PeerState.Connected);
        var filePath = CreateTempFile("error.txt");
        _transferService.SendFileAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<Guid?>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new IOException("ディスクエラー"));

        using var vm = CreateViewModel(withSelectedPeer: true);
        await vm.SendFilesCommand.ExecuteAsync(new[] { filePath });

        Assert.Single(vm.Transfers);
        var item = vm.Transfers[0];
        Assert.Equal(TransferState.Error, item.State);
        // ローカライズ後: 生の例外メッセージは漏らさず種別文言に変換される（テスト環境では App.Text() がキーを返す場合がある）
        Assert.True(
            item.ErrorMessage == "ファイルの読み書きに失敗しました（容量不足・ロックの可能性）" || item.ErrorMessage == "Text.Transfer.Error.Io",
            $"ErrorMessage should be IO error text, but was: {item.ErrorMessage}");
    }

    [Fact]
    public async Task SendFilesAsync_存在しないファイルと存在するファイルが混在する場合は存在するもののみ送信すること()
    {
        _connectionService.State.Returns(PeerState.Connected);
        var validFile = CreateTempFile("valid.txt", 50);

        using var vm = CreateViewModel(withSelectedPeer: true);
        await vm.SendFilesCommand.ExecuteAsync(new[] { @"C:\nonexistent.txt", validFile });

        Assert.Single(vm.Transfers);
        Assert.Equal("valid.txt", vm.Transfers[0].FileName);
    }

    // === ResumeTransferAsync ===

    [Fact]
    public async Task ResumeTransferAsync_Suspended状態のアイテムのみ対象であること()
    {
        _transferService.ResumeTransferAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(true);

        using var vm = CreateViewModel();
        var suspendedItem = new TransferItem
        {
            FileName = "resume.txt",
            FileSize = 1000,
            State = TransferState.Suspended,
        };
        vm.Transfers.Add(suspendedItem);

        await vm.ResumeTransferCommand.ExecuteAsync(suspendedItem.TransferId);

        Assert.Equal(TransferState.Completed, suspendedItem.State);
        Assert.Equal(1000, suspendedItem.TransferredBytes);
    }

    [Fact]
    public async Task ResumeTransferAsync_Suspended以外の状態のアイテムは無視されること()
    {
        using var vm = CreateViewModel();
        var errorItem = new TransferItem
        {
            FileName = "err.txt",
            State = TransferState.Error,
        };
        vm.Transfers.Add(errorItem);

        await vm.ResumeTransferCommand.ExecuteAsync(errorItem.TransferId);

        // 状態は変わらない
        Assert.Equal(TransferState.Error, errorItem.State);
        await _transferService.DidNotReceive().ResumeTransferAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ResumeTransferAsync_失敗時にErrorになること()
    {
        _transferService.ResumeTransferAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(false);

        using var vm = CreateViewModel();
        var item = new TransferItem { FileName = "fail.txt", State = TransferState.Suspended };
        vm.Transfers.Add(item);

        await vm.ResumeTransferCommand.ExecuteAsync(item.TransferId);

        Assert.Equal(TransferState.Error, item.State);
        // ローカライズ後: テスト環境では App.Text() がキーを返す場合がある
        Assert.True(
            item.ErrorMessage == "レジュームに失敗しました" || item.ErrorMessage == "Text.Transfer.ResumeFailed",
            $"ErrorMessage should be resume failed text, but was: {item.ErrorMessage}");
    }

    [Fact]
    public async Task ResumeTransferAsync_例外発生時にErrorになること()
    {
        _transferService.ResumeTransferAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new Exception("ネットワークエラー"));

        using var vm = CreateViewModel();
        var item = new TransferItem { FileName = "exc.txt", State = TransferState.Suspended };
        vm.Transfers.Add(item);

        await vm.ResumeTransferCommand.ExecuteAsync(item.TransferId);

        Assert.Equal(TransferState.Error, item.State);
        // ローカライズ後: 生の例外メッセージは漏らさず種別文言に変換される（テスト環境では App.Text() がキーを返す場合がある）
        Assert.True(
            item.ErrorMessage == "転送中にエラーが発生しました" || item.ErrorMessage == "Text.Transfer.Error.Generic",
            $"ErrorMessage should be generic error text, but was: {item.ErrorMessage}");
    }

    // === ClearHistory ===

    // v1.0.47: ClearHistory は宛先（選択中ピア）の終端アイテムのみ削除する。
    // テストでは withSelectedPeer:true で "test-peer" を選び、各アイテムに同じ PeerId を付与して検証する。
    private const string TestPeerId = "test-peer";

    [Fact]
    public void ClearHistory_InProgressとPendingのアイテムは残ること()
    {
        using var vm = CreateViewModel(withSelectedPeer: true);
        var inProgress = new TransferItem { FileName = "sending.txt", State = TransferState.InProgress, PeerId = TestPeerId };
        var pending = new TransferItem { FileName = "pending.txt", State = TransferState.Pending, PeerId = TestPeerId };
        var completed = new TransferItem { FileName = "done.txt", State = TransferState.Completed, PeerId = TestPeerId };
        var error = new TransferItem { FileName = "err.txt", State = TransferState.Error, PeerId = TestPeerId };
        vm.Transfers.Add(inProgress);
        vm.Transfers.Add(pending);
        vm.Transfers.Add(completed);
        vm.Transfers.Add(error);

        vm.ClearHistoryCommand.Execute(null);

        // 進行中・待機中は残り、終端状態（Completed/Error）だけが消える
        Assert.Equal(new[] { "sending.txt", "pending.txt" }, vm.Transfers.Select(t => t.FileName).ToArray());
        Assert.Equal(TransferState.InProgress, vm.Transfers[0].State);
        Assert.Equal(TransferState.Pending, vm.Transfers[1].State);
    }

    [Fact]
    public void ClearHistory_CompletedとErrorとCancelledとSuspendedが削除されること()
    {
        using var vm = CreateViewModel(withSelectedPeer: true);
        vm.Transfers.Add(new TransferItem { FileName = "a.txt", State = TransferState.Completed, PeerId = TestPeerId });
        vm.Transfers.Add(new TransferItem { FileName = "b.txt", State = TransferState.Error, PeerId = TestPeerId });
        vm.Transfers.Add(new TransferItem { FileName = "c.txt", State = TransferState.Cancelled, PeerId = TestPeerId });
        vm.Transfers.Add(new TransferItem { FileName = "d.txt", State = TransferState.Suspended, PeerId = TestPeerId });

        vm.ClearHistoryCommand.Execute(null);

        Assert.Empty(vm.Transfers);
    }

    [Fact]
    public void ClearHistory_別ピアのアイテムは残ること()
    {
        using var vm = CreateViewModel(withSelectedPeer: true);
        vm.Transfers.Add(new TransferItem { FileName = "mine.txt", State = TransferState.Completed, PeerId = TestPeerId });
        vm.Transfers.Add(new TransferItem { FileName = "other.txt", State = TransferState.Completed, PeerId = "other-peer" });

        vm.ClearHistoryCommand.Execute(null);

        Assert.Single(vm.Transfers);
        Assert.Equal("other.txt", vm.Transfers[0].FileName);
    }

    // === Stage 6: per-peer 集計 (PairedPeer.IsTransferring / ActiveTransferCount) ===

    /// <summary>Stage 6: 進行中転送が peer A に 2 件、peer B に 1 件、peer C に 0 件のとき、
    /// 各 PairedPeer の IsTransferring / ActiveTransferCount が正しく集計されること。
    /// 集計トリガは ResumeTransferAsync 経由（Suspended→Completed で RecomputeIsTransferring が走る）で起こす。</summary>
    [Fact]
    public async Task RecomputeIsTransferring_進行中件数がPeerIdで集計されること()
    {
        // PairedPeer A/B/C を ConnectionViewModel.PairedPeers に登録
        var peerA = new PairedPeer { PeerId = "peer-A", DisplayName = "PeerA" };
        var peerB = new PairedPeer { PeerId = "peer-B", DisplayName = "PeerB" };
        var peerC = new PairedPeer { PeerId = "peer-C", DisplayName = "PeerC" };
        _connectionViewModel.PairedPeers.Add(peerA);
        _connectionViewModel.PairedPeers.Add(peerB);
        _connectionViewModel.PairedPeers.Add(peerC);

        // ResumeTransferAsync が走ると最後に RecomputeIsTransferring 経由で集計が走る。
        // テスト対象の peer/state 構成を事前に Transfers に並べておく。
        _transferService.ResumeTransferAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(true);

        using var vm = CreateViewModel();
        vm.Transfers.Add(new TransferItem { FileName = "a1.txt", PeerId = "peer-A", State = TransferState.InProgress });
        vm.Transfers.Add(new TransferItem { FileName = "a2.txt", PeerId = "peer-A", State = TransferState.InProgress });
        vm.Transfers.Add(new TransferItem { FileName = "b1.txt", PeerId = "peer-B", State = TransferState.InProgress });
        // peer-C には進行中なし
        vm.Transfers.Add(new TransferItem { FileName = "a-done.txt", PeerId = "peer-A", State = TransferState.Completed });

        // ResumeTransferAsync 経由で RecomputeIsTransferring を発火させる。
        // Suspended な dummy item を Resume 完了 (Completed) させると、最後の RecomputeIsTransferring で集計が走る。
        var trigger = new TransferItem { FileName = "trigger.txt", PeerId = "peer-A", FileSize = 1, State = TransferState.Suspended };
        vm.Transfers.Add(trigger);
        await vm.ResumeTransferCommand.ExecuteAsync(trigger.TransferId);

        // 集計結果を検証。trigger は最終的に Completed なので peer-A は依然 InProgress 2 件のまま。
        Assert.Equal(2, peerA.ActiveTransferCount);
        Assert.True(peerA.IsTransferring);
        Assert.Equal(1, peerB.ActiveTransferCount);
        Assert.True(peerB.IsTransferring);
        Assert.Equal(0, peerC.ActiveTransferCount);
        Assert.False(peerC.IsTransferring);
    }

    /// <summary>Stage 6: 全ての進行中転送が完了したら全 peer の IsTransferring が false に戻ること。</summary>
    [Fact]
    public async Task RecomputeIsTransferring_全完了で全PeerのIsTransferringがfalseに戻ること()
    {
        var peerA = new PairedPeer { PeerId = "peer-A", DisplayName = "PeerA", IsTransferring = true, ActiveTransferCount = 3 };
        var peerB = new PairedPeer { PeerId = "peer-B", DisplayName = "PeerB", IsTransferring = true, ActiveTransferCount = 1 };
        _connectionViewModel.PairedPeers.Add(peerA);
        _connectionViewModel.PairedPeers.Add(peerB);

        _transferService.ResumeTransferAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(true);

        using var vm = CreateViewModel();
        // 全て Completed/Error/Cancelled — InProgress 0 件で集計
        vm.Transfers.Add(new TransferItem { FileName = "a1.txt", PeerId = "peer-A", State = TransferState.Completed });
        vm.Transfers.Add(new TransferItem { FileName = "b1.txt", PeerId = "peer-B", State = TransferState.Error });

        // Resume 経由で集計を発火
        var trigger = new TransferItem { FileName = "t.txt", PeerId = "peer-A", FileSize = 1, State = TransferState.Suspended };
        vm.Transfers.Add(trigger);
        await vm.ResumeTransferCommand.ExecuteAsync(trigger.TransferId);

        Assert.Equal(0, peerA.ActiveTransferCount);
        Assert.False(peerA.IsTransferring);
        Assert.Equal(0, peerB.ActiveTransferCount);
        Assert.False(peerB.IsTransferring);
    }

    /// <summary>一時停止すると per-peer の進行中件数から外れ、再開すると戻ること
    /// （Paused は集計対象外。進捗イベント側の再集計は State 不変では走らないため Pause/Resume 自身が再集計する）。</summary>
    [Fact]
    public void PauseTransfer_ResumeSend_ピアの進行中件数が一時停止で減り再開で戻ること()
    {
        // 進行中 1 件が既に集計済みの状態から始める。
        var peerA = new PairedPeer { PeerId = "peer-A", DisplayName = "PeerA", IsTransferring = true, ActiveTransferCount = 1 };
        _connectionViewModel.PairedPeers.Add(peerA);
        _transferService.PauseSendTransfer(Arg.Any<string>()).Returns(true);

        using var vm = CreateViewModel();
        var item = new TransferItem
        {
            FileName = "a1.txt", PeerId = "peer-A", Direction = TransferDirection.Send, State = TransferState.InProgress,
        };
        vm.Transfers.Add(item);

        vm.PauseTransferCommand.Execute(item.TransferId);

        Assert.Equal(TransferState.Paused, item.State);
        Assert.Equal(0, peerA.ActiveTransferCount);
        Assert.False(peerA.IsTransferring);

        vm.ResumeSendCommand.Execute(item.TransferId);

        Assert.Equal(TransferState.InProgress, item.State);
        Assert.Equal(1, peerA.ActiveTransferCount);
        Assert.True(peerA.IsTransferring);
    }
}
