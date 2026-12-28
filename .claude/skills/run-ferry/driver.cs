// Ferry の実ウィンドウ（MainWindow）を Avalonia.Headless で描画して操作する driver（画面にウィンドウを出さない）。
// 接続サービスは tests/Ferry.StartupSmoke のスタブで、本番の relay へは通信しない。設定は一時フォルダーに置く。
// 使い方: dotnet run .claude/skills/run-ferry/driver.cs -- <手順>...
//   click <ボタンの名前> | list | shot <png> | wait <ミリ秒>
#:project ../../../tests/Ferry.StartupSmoke/Ferry.StartupSmoke.csproj
#:package Avalonia.Headless@12.2.2
#:package Avalonia.Skia@12.2.2
#:property PublishAot=false
#:property RestorePackagesWithLockFile=false

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ferry.Infrastructure;
using Ferry.Models;
using Ferry.Services;
using Ferry.ViewModels;
using Ferry.Views;

var data = Path.Combine(Path.GetTempPath(), "run-skills", "Ferry", "data");
Directory.CreateDirectory(data);

using var session = HeadlessUnitTestSession.StartNew(typeof(Driver));
await session.Dispatch(async () =>
{
    Ferry.App.SetLocale("ja_JP");
    var settings = new MemorySettings();
    using var registry = new PeerRegistryService(Path.Combine(data, "peers.json"));
    var connection = new StubConnectionService();
    var connectionVm = new ConnectionViewModel(connection, new QrCodeGenerator(), settings, registry, null!);
    var transferVm = new TransferViewModel(connection, new TransferService(connection, settings), connectionVm, settings);
    var mainVm = new MainWindowViewModel(connectionVm, transferVm, new SettingsViewModel(settings));
    var window = new MainWindow { DataContext = mainVm };
    window.SetSettingsService(settings);
    window.Width = 900;
    window.Height = 640;
    window.Show();
    await Settle(800);

    for (var i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "click":
                var name = args[++i];
                var button = Buttons().FirstOrDefault(b => Label(b) == name)
                    ?? throw new InvalidOperationException($"ボタンが無い: {name}");
                var p = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
                window.MouseDown(p, MouseButton.Left);
                window.MouseUp(p, MouseButton.Left);
                await Settle(700);
                break;
            case "list":
                Console.WriteLine("buttons: " + string.Join(" | ", Buttons().Select(Label).Where(x => x.Length > 0)));
                Console.WriteLine("texts: " + string.Join(" | ", window.GetVisualDescendants().OfType<TextBlock>()
                    .Where(t => t.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(t.Text)).Select(t => t.Text)));
                break;
            case "shot":
                var png = Path.GetFullPath(args[++i]);
                Directory.CreateDirectory(Path.GetDirectoryName(png)!);
                using (var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("描画結果が無い"))
                {
                    frame.Save(png, new PngBitmapEncoderOptions());
                }
                Console.WriteLine($"shot: {png}");
                break;
            case "wait":
                await Settle(int.Parse(args[++i]));
                break;
            default:
                throw new ArgumentException($"不明な手順: {args[i]}");
        }
    }

    // 残ったスレッドやタイマーを待たずに終了する
    Environment.Exit(0);
    return true;

    IEnumerable<Button> Buttons() => window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible);
    static string Label(Button b) => AutomationProperties.GetName(b) ?? b.Content as string ?? "";
}, CancellationToken.None);

static async Task Settle(int milliseconds)
{
    var end = DateTime.UtcNow.AddMilliseconds(milliseconds);
    while (DateTime.UtcNow < end)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        await Task.Delay(50);
    }
}

sealed class MemorySettings : ISettingsService
{
    public AppSettings Settings { get; } = new() { DeviceId = "run-skill", DisplayName = "run-skill-pc" };
    public Task LoadAsync() => Task.CompletedTask;
    public Task SaveAsync() => Task.CompletedTask;
    public void SetAutoStart(bool enabled) { }
}

public static class Driver
{
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<Ferry.App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
