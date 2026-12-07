using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TianMu.Modules.Notify.Notifications;

namespace TianMu.Modules.Notify.Views;

/// <summary>
/// 傳音紀錄：左邊最近收到的通知，右邊是選中那則的完整內容（可以選取、複製），
/// 也可以直接打開發出通知的 App。只存在記憶體裡，關掉天幕島就清空。
/// </summary>
internal sealed class NoticeHistoryWindow : Window
{
    private static readonly Brush Lacquer = Frozen(Color.FromRgb(0x11, 0x12, 0x18));
    private static readonly Brush Panel = Frozen(Color.FromRgb(0x17, 0x18, 0x1F));
    private static readonly Brush Gold = Frozen(Color.FromRgb(0xC8, 0xA8, 0x69));
    private static readonly Brush Moon = Frozen(Color.FromRgb(0xEC, 0xE6, 0xD8));
    private static readonly Brush Dim = Frozen(Color.FromArgb(0x99, 0xEC, 0xE6, 0xD8));
    private static readonly Brush Hairline = Frozen(Color.FromArgb(0x26, 0xEC, 0xE6, 0xD8));

    private readonly Func<IReadOnlyList<ToastNotice>> _source;
    private readonly Func<ToastNotice, string> _sourceName;
    private readonly ListBox _list = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _app = new() { Foreground = Gold, FontSize = 13 };
    private readonly TextBlock _time = new() { Foreground = Dim, FontSize = 12, Margin = new Thickness(0, 2, 0, 10) };
    private readonly TextBox _title = ReadOnly(17, FontWeights.SemiBold);
    private readonly TextBox _body = ReadOnly(14.5, FontWeights.Normal);
    private readonly Button _open;
    private ToastNotice? _current;

    public NoticeHistoryWindow(Func<IReadOnlyList<ToastNotice>> source, Func<ToastNotice, string> sourceName)
    {
        _source = source;
        _sourceName = sourceName;
        Title = "傳音紀錄";
        Width = 860;
        Height = 560;
        MinWidth = 560;
        MinHeight = 360;
        Background = Lacquer;
        FontFamily = new FontFamily("Microsoft JhengHei UI, Segoe UI");
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
        root.ColumnDefinitions.Add(new ColumnDefinition());

        var left = new DockPanel { Background = Panel };
        var head = new TextBlock { Text = "最近的通知", Foreground = Gold, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(16, 14, 16, 8) };
        DockPanel.SetDock(head, Dock.Top);
        left.Children.Add(head);
        var note = new TextBlock { Text = "只存在記憶體，關掉天幕島就清空。", Foreground = Dim, FontSize = 11.5, Margin = new Thickness(16, 6, 16, 12), TextWrapping = TextWrapping.Wrap };
        DockPanel.SetDock(note, Dock.Bottom);
        left.Children.Add(note);
        _list.SelectionChanged += (_, _) => { if (_list.SelectedItem is ListBoxItem { Tag: ToastNotice n }) ShowNotice(n); };
        left.Children.Add(_list);
        root.Children.Add(left);

        var right = new DockPanel { Margin = new Thickness(24, 18, 24, 18) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(Btn("複製內容", Copy, primary: true));
        _open = Btn("開啟 App", OpenApp);
        buttons.Children.Add(_open);
        DockPanel.SetDock(buttons, Dock.Bottom);
        right.Children.Add(buttons);
        var header = new StackPanel();
        header.Children.Add(_app);
        header.Children.Add(_time);
        header.Children.Add(_title);
        DockPanel.SetDock(header, Dock.Top);
        right.Children.Add(header);
        _body.Margin = new Thickness(0, 10, 0, 0);
        right.Children.Add(new ScrollViewer { Content = _body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Grid.SetColumn(right, 1);
        root.Children.Add(right);
        Content = root;

        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    /// <summary>重新整理清單並選中指定的那則（null：最新的一則）。</summary>
    public void Reload(ToastNotice? focus)
    {
        var all = _source();
        _list.Items.Clear();
        foreach (var n in all)
        {
            var p = new StackPanel();
            var top = new DockPanel();
            var time = new TextBlock { Text = When(n.ArrivedAt), Foreground = Dim, FontSize = 11 };
            DockPanel.SetDock(time, Dock.Right);
            top.Children.Add(time);
            top.Children.Add(new TextBlock { Text = _sourceName(n), Foreground = Gold, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis });
            p.Children.Add(top);
            p.Children.Add(new TextBlock { Text = n.Title, Foreground = Moon, FontSize = 13.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            p.Children.Add(new TextBlock { Text = n.Body.Replace('\n', ' '), Foreground = Dim, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis });
            _list.Items.Add(new ListBoxItem { Content = p, Tag = n, Padding = new Thickness(14, 8, 14, 8), BorderBrush = Hairline, BorderThickness = new Thickness(0, 0, 0, 1), Cursor = Cursors.Hand });
        }
        if (all.Count == 0) { ShowEmpty(); return; }
        var target = _list.Items.OfType<ListBoxItem>().FirstOrDefault(i => focus is not null && ReferenceEquals(i.Tag, focus)) ?? (ListBoxItem)_list.Items[0];
        _list.SelectedItem = target;
        _list.ScrollIntoView(target);
    }

    private void ShowNotice(ToastNotice n)
    {
        _current = n;
        _app.Text = _sourceName(n);
        _time.Text = n.ArrivedAt.ToString("yyyy/M/d HH:mm:ss");
        _title.Text = n.Title;
        _body.Text = n.Body;
        _open.IsEnabled = n.AppId.Length > 0;
    }

    private void ShowEmpty()
    {
        _current = null;
        _app.Text = "";
        _time.Text = "";
        _title.Text = "還沒有通知";
        _body.Text = "收到的系統通知會列在左邊，點一則就能看完整內容。";
        _open.IsEnabled = false;
    }

    private void Copy()
    {
        if (_current is null) return;
        try { Clipboard.SetText(string.IsNullOrWhiteSpace(_current.Title) ? _current.Body : $"{_current.Title}\n{_current.Body}"); } catch (Exception) { }
    }

    /// <summary>打開發出通知的 App（用它在 Windows 的應用程式識別碼）。</summary>
    private void OpenApp()
    {
        if (_current is null || _current.AppId.Length == 0) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{_current.AppId}") { UseShellExecute = true }); }
        catch (Exception) { }
    }

    public void BringToFront()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, Activate);
    }

    private static string When(DateTime t) => t.Date == DateTime.Today ? t.ToString("HH:mm") : t.ToString("M/d HH:mm");

    private static TextBox ReadOnly(double size, FontWeight weight) => new()
    {
        IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
        Foreground = Moon, FontSize = size, FontWeight = weight, Padding = new Thickness(0), SelectionBrush = Gold,
    };

    private static Button Btn(string text, Action click, bool primary = false)
    {
        var b = new Button
        {
            Content = text, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(14, 5, 14, 5), Cursor = Cursors.Hand,
            Foreground = primary ? Lacquer : Moon, Background = primary ? Gold : Brushes.Transparent, BorderBrush = primary ? Gold : Hairline, BorderThickness = new Thickness(1),
        };
        b.Click += (_, _) => click();
        return b;
    }

    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
}
