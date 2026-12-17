using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Microsoft.Win32;

namespace Ferry.Views;

/// <summary>ダイアログの背景・タイトルバー・本文面・操作領域をまとめた共通の枠。</summary>
public partial class DialogChrome : UserControl
{
    private const int SmRemoteSession = 0x1000;

    public DialogChrome() => InitializeComponent();

    /// <summary>
    /// 本文と操作ボタンを共通の枠に入れて <paramref name="window"/> の内容にする。
    /// × は引数なしの <see cref="Window.Close()"/> なので、戻り値や結果フラグは未選択のままになる。
    /// </summary>
    internal static void Apply(Window window, Control body, Control actions)
    {
        var buttons = actions is Button single ? [single] : actions.GetLogicalDescendants().OfType<Button>();
        foreach (var button in buttons)
            button.Classes.Add("dialogAction");

        var chrome = new DialogChrome();
        chrome.BodyHost.Content = body;
        chrome.ActionHost.Content = actions;
        chrome.Caption.Bind(TextBlock.TextProperty, window.GetObservable(Window.TitleProperty));
        chrome.CloseButton.Click += (_, _) => window.Close();
        chrome.TitleBar.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(window).Properties.IsLeftButtonPressed)
                window.BeginMoveDrag(e);
        };
        var surface = chrome.Surface;
        surface.SizeChanged += (_, _) => surface.Clip = new RectangleGeometry(new Rect(surface.Bounds.Size), 14, 14);

        window.Content = chrome;
        window.Background = Brushes.Transparent;
        window.TransparencyLevelHint = [WindowTransparencyLevel.AcrylicBlur];
        window.WindowDecorations = WindowDecorations.BorderOnly;
        window.ExtendClientAreaToDecorationsHint = true;
        window.ExtendClientAreaTitleBarHeightHint = 32;

        // 透過効果の切替は設定アプリから戻ったとき (Activated) にも反映する
        window.Opened += (_, _) => chrome.UpdateBackground(window);
        window.Activated += (_, _) => chrome.UpdateBackground(window);
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == TopLevel.ActualTransparencyLevelProperty)
                chrome.UpdateBackground(window);
        };
    }

    /// <summary>アクリルが効かない環境 (透過効果 OFF・RDP・非対応) では不透明の地色にする。</summary>
    private void UpdateBackground(Window window)
    {
        // Windows は透過効果 OFF / RDP でも AcrylicBlur を適用済みと報告するので OS 側も確認する
        var opaque = window.ActualTransparencyLevel != WindowTransparencyLevel.AcrylicBlur
            || (OperatingSystem.IsWindows() && !IsWindowsTransparencyAvailable());
        Acrylic.IsVisible = !opaque;
        Scrim.Opacity = opaque ? 1 : 0.5;
    }

    [SupportedOSPlatform("windows")]
    private static bool IsWindowsTransparencyAvailable()
    {
        try
        {
            if (GetSystemMetrics(SmRemoteSession) != 0)
                return false;
            var value = Registry.GetValue(
                @"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "EnableTransparency",
                1);
            // 値が無い / 想定外の型なら透過有効とみなす
            return value is not int enabled || enabled != 0;
        }
        catch (Exception ex)
        {
            Util.Logger.Log($"透過効果の判定に失敗: {ex.Message}", Util.LogLevel.Warning);
            return true;
        }
    }

    [SupportedOSPlatform("windows")]
    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int nIndex);
}
