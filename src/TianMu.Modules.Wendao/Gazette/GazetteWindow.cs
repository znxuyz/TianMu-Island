using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TianMu.Modules.Wendao.Views;

namespace TianMu.Modules.Wendao.Gazette;

/// <summary>邸報視窗：左邊設定主題與時間，右邊是播報內容與新聞標題（點標題開原文）。</summary>
internal sealed class GazetteWindow : Window
{
    private readonly GazetteService _service;
    private readonly WrapPanel _topics = new() { Margin = new Thickness(0, 4, 0, 8) };
    private readonly TextBox _newTopic = Look.Input(13);
    private readonly TextBox _time = Look.Input(13);
    private readonly CheckBox _enabled = new() { Content = "每天自動播報", Foreground = Look.Moon, Margin = new Thickness(0, 6, 0, 0) };
    private readonly CheckBox _speak = new() { Content = "播報時朗讀出來", Foreground = Look.Moon, Margin = new Thickness(0, 6, 0, 0) };
    private readonly ComboBox _history = new() { FontSize = 12.5, Height = 28, MinWidth = 180, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly StackPanel _body = new() { Margin = new Thickness(28, 18, 28, 24) };
    private readonly TextBlock _status = new() { Foreground = Look.Tertiary, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    private Briefing? _shown;
    private bool _busy;

    public GazetteWindow(GazetteService service)
    {
        _service = service;
        Title = "邸報 — 每日新聞播報";
        Width = 1040;
        Height = 740;
        MinWidth = 720;
        MinHeight = 460;
        Background = Look.Lacquer;
        FontFamily = Look.Sans;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280) });
        root.ColumnDefinitions.Add(new ColumnDefinition());

        // ── 左：設定 ──
        var left = new StackPanel { Margin = new Thickness(18, 18, 18, 18) };
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 16) };
        brand.Children.Add(new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(5), Background = Look.Cinnabar,
            Child = new TextBlock { Text = "報", FontFamily = Look.Serif, FontWeight = FontWeights.Bold, FontSize = 16, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } });
        brand.Children.Add(new TextBlock { Text = "邸報", FontFamily = Look.Serif, FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Look.Gold, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        left.Children.Add(brand);
        left.Children.Add(Label("關心的主題"));
        left.Children.Add(_topics);
        var add = new DockPanel();
        var addBtn = Look.Button("加入", AddTopic);
        addBtn.Margin = new Thickness(6, 0, 0, 0);
        DockPanel.SetDock(addBtn, Dock.Right);
        add.Children.Add(addBtn);
        _newTopic.ToolTip = "例如：半導體、日本旅遊、NBA、氣候變遷、某家公司名稱";
        _newTopic.KeyDown += (_, e) => { if (e.Key == Key.Enter) AddTopic(); };
        add.Children.Add(_newTopic);
        left.Children.Add(add);
        left.Children.Add(Small("可以用關鍵字組合，例如「電動車 台灣」。"));
        left.Children.Add(Label("播報時間").With(t => t.Margin = new Thickness(0, 18, 0, 4)));
        _time.Width = 90;
        _time.HorizontalAlignment = HorizontalAlignment.Left;
        _time.LostKeyboardFocus += (_, _) => SaveSettings();
        left.Children.Add(_time);
        left.Children.Add(Small("天幕島開著時，每天這個時間後播報一次；錯過了會在下次開機補播。"));
        _enabled.Click += (_, _) => SaveSettings();
        _speak.Click += (_, _) => SaveSettings();
        left.Children.Add(_enabled);
        left.Children.Add(_speak);
        var now = Look.Button("立即播報", () => _ = BuildAsync(), primary: true);
        now.Margin = new Thickness(0, 20, 0, 0);
        left.Children.Add(now);
        left.Children.Add(Small("新聞來自 Google 新聞（只讀標題與來源）；重點由問道接好的 AI 整理，沒有 AI 時只列標題。").With(t => t.Margin = new Thickness(0, 14, 0, 0)));
        root.Children.Add(new Border { Child = new ScrollViewer { Content = left, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, Background = Look.Panel });

        // ── 右：播報 ──
        var right = new DockPanel();
        Grid.SetColumn(right, 1);
        var bar = new DockPanel { Margin = new Thickness(28, 12, 28, 10) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(_history);
        foreach (var (text, act) in new (string, Action)[] { ("朗讀", () => _ = SpeakAsync()), ("複製", Copy) })
        {
            var b = Look.Button(text, act);
            b.Margin = new Thickness(8, 0, 0, 0);
            buttons.Children.Add(b);
        }
        DockPanel.SetDock(buttons, Dock.Right);
        bar.Children.Add(buttons);
        bar.Children.Add(_status);
        var top = new Border { Child = bar, BorderBrush = Look.Hairline, BorderThickness = new Thickness(0, 0, 0, 1) };
        DockPanel.SetDock(top, Dock.Top);
        right.Children.Add(top);
        right.Children.Add(new ScrollViewer { Content = _body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        root.Children.Add(right);
        Content = root;

        _history.SelectionChanged += (_, _) => { if (_history.SelectedItem is ComboBoxItem { Tag: Briefing b }) ShowBriefing(b); };
        LoadSettings();
        LoadHistory();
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

    /// <summary>背景播報完成後更新畫面。</summary>
    public void Reload() => LoadHistory();

    // ═══════════════════════ 設定 ═══════════════════════

    private void LoadSettings()
    {
        var s = _service.Settings;
        _time.Text = s.Time;
        _enabled.IsChecked = s.Enabled;
        _speak.IsChecked = s.ReadAloud;
        RefreshTopics();
    }

    private void RefreshTopics()
    {
        _topics.Children.Clear();
        foreach (var t in _service.Settings.Topics.ToList())
        {
            var chip = new StackPanel { Orientation = Orientation.Horizontal };
            chip.Children.Add(new TextBlock { Text = t, Foreground = Look.Moon, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
            var x = Look.Button("✕", () => { _service.Settings.Topics.Remove(t); SaveSettings(); RefreshTopics(); }, tip: "移除");
            x.Padding = new Thickness(5, 0, 5, 0);
            x.FontSize = 10.5;
            x.Margin = new Thickness(6, 0, 0, 0);
            chip.Children.Add(x);
            _topics.Children.Add(new Border { Child = chip, Background = Look.Field, CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 3, 4, 3), Margin = new Thickness(0, 0, 6, 6) });
        }
        if (_service.Settings.Topics.Count == 0) _topics.Children.Add(Small("還沒有主題，在下面加入。"));
    }

    private void AddTopic()
    {
        string t = _newTopic.Text.Trim();
        if (t.Length == 0) return;
        if (!_service.Settings.Topics.Contains(t, StringComparer.OrdinalIgnoreCase)) _service.Settings.Topics.Add(t);
        _newTopic.Clear();
        SaveSettings();
        RefreshTopics();
    }

    private void SaveSettings()
    {
        var s = _service.Settings;
        if (GazetteSettings.NormalizeTime(_time.Text) is { } t) s.Time = t;
        _time.Text = s.Time;
        s.Enabled = _enabled.IsChecked == true;
        s.ReadAloud = _speak.IsChecked == true;
        _service.SaveSettings();
        _status.Text = s.Enabled ? $"已儲存：每天 {s.Time} 播報" : "已儲存：不自動播報";
    }

    // ═══════════════════════ 播報 ═══════════════════════

    private void LoadHistory(Briefing? select = null)
    {
        _history.Items.Clear();
        var list = _service.History();
        foreach (var b in list) _history.Items.Add(new ComboBoxItem { Content = b.At.ToString("M/d（ddd）HH:mm"), Tag = b });
        if (list.Count == 0) { ShowEmpty(); return; }
        _history.SelectedItem = _history.Items.OfType<ComboBoxItem>().FirstOrDefault(i => select is not null && ((Briefing)i.Tag).At == select.At) ?? _history.Items[0];
    }

    public async Task BuildAsync()
    {
        if (_busy) return;
        _busy = true;
        _body.Children.Clear();
        _body.Children.Add(Look.ReadOnlyText("整理今天的新聞中…", fg: Look.Secondary));
        try
        {
            var b = await _service.BuildAsync(new Progress<string>(m => _status.Text = m), CancellationToken.None);
            _status.Text = $"{b.At:HH:mm} 播報完成";
            LoadHistory(b);
            if (_service.Settings.ReadAloud) _ = SpeakAsync();
        }
        catch (Exception e)
        {
            _status.Text = e.Message;
            _body.Children.Clear();
            _body.Children.Add(Look.ReadOnlyText("沒辦法播報：" + e.Message, fg: Look.Cinnabar));
        }
        finally { _busy = false; }
    }

    private void ShowEmpty()
    {
        _body.Children.Clear();
        _body.Children.Add(new TextBlock { Text = "還沒有播報", FontFamily = Look.Serif, FontSize = 24, Foreground = Look.Gold, Margin = new Thickness(0, 40, 0, 10) });
        _body.Children.Add(Look.ReadOnlyText("在左邊選好主題，按「立即播報」；之後每天會在你設定的時間自動整理好。", fg: Look.Secondary));
    }

    private void ShowBriefing(Briefing b)
    {
        _shown = b;
        _body.Children.Clear();
        _body.Children.Add(new TextBlock { Text = b.At.ToString("yyyy 年 M 月 d 日（dddd）"), FontFamily = Look.Serif, FontSize = 22, FontWeight = FontWeights.Bold, Foreground = Look.Gold });
        if (b.Model is { } m) _body.Children.Add(new TextBlock { Text = $"由 {m} 整理", Foreground = Look.Tertiary, FontSize = 12, Margin = new Thickness(0, 2, 0, 10) });
        _body.Children.Add(Markdown.Render(b.Summary, Look.Moon, 14.5));

        _body.Children.Add(new TextBlock { Text = "新聞標題（點標題開原文）", FontFamily = Look.Serif, FontSize = 17, FontWeight = FontWeights.Bold, Foreground = Look.Gold, Margin = new Thickness(0, 22, 0, 6) });
        foreach (var g in b.Headlines.GroupBy(h => h.Topic))
        {
            _body.Children.Add(new TextBlock { Text = g.Key, Foreground = Look.Secondary, FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 2) });
            foreach (var h in g)
            {
                var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13.5, Margin = new Thickness(10, 2, 0, 2) };
                var link = new Hyperlink(new Run(h.Title)) { Foreground = Look.Moon, TextDecorations = null, Cursor = Cursors.Hand, ToolTip = h.Link };
                string url = h.Link;
                link.Click += (_, _) => { try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch (Exception) { } };
                tb.Inlines.Add(link);
                tb.Inlines.Add(new Run($"　{h.Source}{(h.Published is { } p ? " · " + p.ToString("M/d HH:mm") : "")}") { Foreground = Look.Tertiary, FontSize = 12 });
                _body.Children.Add(tb);
            }
        }
    }

    private async Task SpeakAsync()
    {
        if (_shown is null) return;
        try { _status.Text = await Speech.ToggleAsync(_shown.Summary); }
        catch (Exception e) { _status.Text = "無法朗讀：" + e.Message; }
    }

    private void Copy()
    {
        if (_shown is null) return;
        var text = $"# 邸報 {_shown.At:yyyy/M/d}\n\n{_shown.Summary}\n\n## 新聞標題\n" +
                   string.Join("\n", _shown.Headlines.Select(h => $"- [{h.Title}]({h.Link})（{h.Source}）"));
        try { Clipboard.SetText(text); _status.Text = "已複製"; } catch (Exception) { }
    }

    private static TextBlock Label(string text) => new() { Text = text, Foreground = Look.Gold, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
    private static TextBlock Small(string text) => new() { Text = text, Foreground = Look.Tertiary, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
}

internal static class GazetteFluent
{
    public static T With<T>(this T value, Action<T> act) { act(value); return value; }
}
