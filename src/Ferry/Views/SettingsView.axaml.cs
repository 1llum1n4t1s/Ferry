using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Ferry.Views;

/// <summary>
/// 設定ビュー。
///
/// v1.0.38: 保存先選択ダイアログはメイン画面のアドレスバー側 (MainWindow) へ移設済み。
/// ロケール ComboBox も AXAML の宣言的バインディング（ItemsSource / SelectedItem +
/// x:DataType 付き ItemTemplate）へ移したため、code-behind の処理は無くなった。
/// 旧実装は OnLoaded で ItemsSource を代入し DisplayMemberBinding に
/// reflection binding (new Binding("DisplayName")) を渡していたため、Native AOT で
/// IL3050 (RequiresDynamicCode) 警告が出ていた。
/// </summary>
public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
    }

    private void DisplayName_LostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is not TextBox box) return;
        if (box.ContextFlyout is { IsOpen: true } menu)
        {
            // メニューは全欄で共有される。別の欄で開いたときに書き換えると閉じてしまうので、閉じてから整える。
            if (menu.Target != box) menu.Closed += OnClosed;
            return;

            void OnClosed(object? s, EventArgs args)
            {
                menu.Closed -= OnClosed;
                if (!box.IsFocused && TopLevel.GetTopLevel(box) is not Window { IsActive: false }) TrimText(box);
            }
        }
        // 別ウィンドウへ移っただけでも LostFocus が来る。書きかけの欄は整えない。
        Dispatcher.UIThread.Post(() =>
        {
            if (TopLevel.GetTopLevel(box) is not Window { IsActive: false }) TrimText(box);
        });
    }

    private void DisplayName_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) TrimText(sender);
    }

    private static void TrimText(object? sender)
    {
        if (sender is TextBox { Text: { } text } box) box.Text = text.Trim();
    }
}
