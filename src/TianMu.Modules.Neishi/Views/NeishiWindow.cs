using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using TianMu.Modules.Neishi.Engine;
using TianMu.Modules.Neishi.Probe;

namespace TianMu.Modules.Neishi.Views;

/// <summary>
/// 內視的視窗：左邊分頁（總結、當機紀錄、硬體、裝置、工具），右邊內容。
/// 開啟就自動檢測一次；「完整檢測」會跳出 Windows 的權限詢問，多讀硬碟壽命、溫度與當機傾印檔。
/// </summary>
internal sealed class NeishiWindow : Window
{
    private readonly StackPanel _nav = new() { Margin = new Thickness(12, 0, 12, 0) };
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(28, 20, 28, 24) };
    private readonly TextBlock _status = new() { Foreground = Look.Tertiary, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _rescan, _full, _copy, _save;
    private Snapshot? _snapshot;
    private List<Finding> _findings = [];
    private List<Episode> _episodes = [];
    private AdminData? _admin;
    private string _page = "總結";
    private bool _busy;

    public NeishiWindow(string? focus = null)
    {
        Title = "內視 — 電腦健康檢查";
        Width = 1040;
        Height = 760;
        MinWidth = 720;
        MinHeight = 480;
        Background = Look.Lacquer;
        FontFamily = Look.Sans;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (focus is not null) _page = focus;

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
        root.ColumnDefinitions.Add(new ColumnDefinition());

        var left = new DockPanel { Background = Look.Panel };
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 18, 16, 18) };
        brand.Children.Add(new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(5), Background = Look.Cinnabar,
            Child = new TextBlock { Text = "視", FontFamily = Look.Serif, FontWeight = FontWeights.Bold, FontSize = 16, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } });
        brand.Children.Add(new TextBlock { Text = "內視", FontFamily = Look.Serif, FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Look.Gold, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(brand, Dock.Top);
        left.Children.Add(brand);
        DockPanel.SetDock(_nav, Dock.Top);
        left.Children.Add(_nav);
        left.Children.Add(new Border());
        root.Children.Add(left);

        var right = new DockPanel();
        Grid.SetColumn(right, 1);
        var bar = new DockPanel { Margin = new Thickness(28, 14, 28, 12) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        _rescan = Look.Button("重新檢測", () => _ = ScanAsync(elevated: false));
        _full = Look.Button("完整檢測", () => _ = ScanAsync(elevated: true), primary: true, tip: "會跳出 Windows 權限詢問：多讀硬碟壽命與溫度、當機傾印檔（藍屏代碼）、溫度感測器");
        _copy = Look.Button("複製報告", CopyReport, tip: "複製成文字，可以貼給問道請 AI 解讀，或送修時給技術人員看");
        _save = Look.Button("存成檔案", SaveReport);
        foreach (var b in new[] { _rescan, _full, _copy, _save }) { b.Margin = new Thickness(0, 0, 8, 0); buttons.Children.Add(b); }
        DockPanel.SetDock(buttons, Dock.Right);
        bar.Children.Add(buttons);
        bar.Children.Add(_status);
        var barBorder = new Border { Child = bar, BorderBrush = Look.Hairline, BorderThickness = new Thickness(0, 0, 0, 1) };
        DockPanel.SetDock(barBorder, Dock.Top);
        right.Children.Add(barBorder);
        right.Children.Add(_scroll);
        root.Children.Add(right);
        Content = root;

        BuildNav();
        ShowLoading("正在檢查你的電腦…");
        Loaded += (_, _) => _ = ScanAsync(elevated: false);
    }

    // ═══════════════════════ 檢測 ═══════════════════════

    private async Task ScanAsync(bool elevated)
    {
        if (_busy) return;
        _busy = true;
        foreach (var b in new[] { _rescan, _full, _copy, _save }) b.IsEnabled = false;
        try
        {
            if (elevated)
            {
                _status.Text = "請在 Windows 的權限詢問按「是」…";
                var admin = await AdminData.ReadElevatedAsync();
                if (admin is null) { _status.Text = "沒有取得系統管理員權限，改用一般檢測。"; }
                else _admin = admin;
            }
            ShowLoading("正在檢查你的電腦…（約 5–20 秒）");
            var progress = new Progress<string>(m => _status.Text = m);
            var admin2 = _admin;
            var snapshot = await Task.Run(() => Collector.Collect(progress, admin2));
            _snapshot = snapshot;
            _findings = Diagnosis.Analyze(snapshot);
            _episodes = Diagnosis.Episodes(snapshot.Events.Where(e => e.Time >= snapshot.TakenAt - Diagnosis.Window).ToList(), snapshot.Dumps);
            int bad = _findings.Count(f => f.Severity is Severity.Critical or Severity.Warning);
            _status.Text = $"{snapshot.TakenAt:HH:mm} 檢測完成：{(bad == 0 ? "沒有發現明顯問題" : $"{bad} 個需要注意的地方")}" +
                           (_admin is null ? "　·　按「完整檢測」可以多讀硬碟壽命與藍屏代碼" : "　·　已含完整檢測");
            BuildNav();
            ShowPage(_page);
        }
        catch (Exception e)
        {
            _status.Text = "檢測時出錯：" + e.Message;
            ShowLoading("檢測失敗：" + e.Message);
        }
        finally
        {
            _busy = false;
            foreach (var b in new[] { _rescan, _full, _copy, _save }) b.IsEnabled = true;
        }
    }

    // ═══════════════════════ 分頁 ═══════════════════════

    private static readonly string[] Pages = ["總結", "當機紀錄", "硬體", "裝置", "工具"];

    private void BuildNav()
    {
        _nav.Children.Clear();
        foreach (var p in Pages)
        {
            string label = p;
            if (p == "總結" && _findings.Count(f => f.Severity is Severity.Critical or Severity.Warning) is > 0 and var n) label += $"（{n}）";
            if (p == "當機紀錄" && _episodes.Count(e => e.Kind is not (EpisodeKind.WindowsUpdate or EpisodeKind.PlannedByApp)) is > 0 and var m) label += $"（{m}）";
            var b = Look.Button(label, () => ShowPage(p));
            b.HorizontalContentAlignment = HorizontalAlignment.Left;
            b.Margin = new Thickness(0, 0, 0, 6);
            b.Padding = new Thickness(14, 7, 14, 7);
            if (p == _page) { b.Background = Look.Gold; b.Foreground = Look.Lacquer; }
            _nav.Children.Add(b);
        }
    }

    private void ShowPage(string page)
    {
        _page = page;
        BuildNav();
        if (_snapshot is null) return;
        var body = new StackPanel();
        switch (page)
        {
            case "總結": Summary(body); break;
            case "當機紀錄": Timeline(body); break;
            case "硬體": Hardware(body); break;
            case "裝置": Devices(body); break;
            default: Tools(body); break;
        }
        _scroll.Content = body;
        _scroll.ScrollToTop();
    }

    private void ShowLoading(string text)
    {
        var p = new StackPanel { Margin = new Thickness(0, 80, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        p.Children.Add(new TextBlock { Text = "內觀自身", FontFamily = Look.Serif, FontSize = 26, Foreground = Look.Gold, HorizontalAlignment = HorizontalAlignment.Center });
        p.Children.Add(new TextBlock { Text = text, Foreground = Look.Secondary, FontSize = 14, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Center });
        _scroll.Content = p;
    }

    private void Summary(StackPanel body)
    {
        body.Children.Add(Look.Heading("總結"));
        body.Children.Add(Look.Text("依 Windows 自己留下的紀錄（最近 30 天）與硬體回報的狀態判斷。嚴重的排在最上面；每一項都附上判斷依據與處理步驟。", 13, Look.Secondary));
        body.Children.Add(new Border { Height = 12 });
        foreach (var f in _findings) body.Children.Add(FindingCard(f));
        if (_snapshot!.Gaps.Count > 0)
        {
            var gaps = new StackPanel();
            gaps.Children.Add(Look.Text("沒讀到的項目", 13.5, Look.Secondary, bold: true));
            foreach (var g in _snapshot.Gaps) gaps.Children.Add(Look.Text("· " + g, 12.5, Look.Tertiary));
            body.Children.Add(Look.CardOf(gaps));
        }
    }

    private static Border FindingCard(Finding f)
    {
        var p = new StackPanel();
        var head = new DockPanel();
        var tag = new Border { Background = Look.SeverityBrush(f.Severity), CornerRadius = new CornerRadius(4), Padding = new Thickness(7, 1, 7, 1), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = Finding.Label(f.Severity), Foreground = Look.Lacquer, FontSize = 12, FontWeight = FontWeights.SemiBold } };
        DockPanel.SetDock(tag, Dock.Left);
        head.Children.Add(tag);
        var cat = new TextBlock { Text = f.Category, Foreground = Look.Tertiary, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(cat, Dock.Right);
        head.Children.Add(cat);
        head.Children.Add(Look.Text(f.Title, 15, Look.Moon, bold: true));
        p.Children.Add(head);
        if (f.Detail.Length > 0) p.Children.Add(Look.Text(f.Detail, 13, Look.Secondary).With(t => t.Margin = new Thickness(0, 8, 0, 0)));
        if (f.Cause.Length > 0) p.Children.Add(Look.Text("可能原因：" + f.Cause, 13, Look.Moon).With(t => t.Margin = new Thickness(0, 8, 0, 0)));
        if (f.Steps.Count > 0)
        {
            p.Children.Add(Look.Text("建議這樣做", 13, Look.Gold, bold: true).With(t => t.Margin = new Thickness(0, 10, 0, 2)));
            for (int i = 0; i < f.Steps.Count; i++) p.Children.Add(Look.Text($"{i + 1}. {f.Steps[i]}", 13, Look.Moon).With(t => t.Margin = new Thickness(6, 2, 0, 0)));
        }
        return Look.CardOf(p, Look.SeverityBrush(f.Severity));
    }

    private void Timeline(StackPanel body)
    {
        body.Children.Add(Look.Heading("最近 30 天的關機與重開機"));
        body.Children.Add(Look.Text("每一次重新開機都依當時的紀錄判斷原因。「最後紀錄」是當機前 Windows 寫下的最後一筆紀錄，當機大約就發生在那之後。", 13, Look.Secondary));
        body.Children.Add(new Border { Height = 12 });
        if (_episodes.Count == 0) { body.Children.Add(Look.CardOf(Look.Text("最近 30 天沒有不正常的關機，也沒有自動重開機的紀錄。", 14, Look.Jade))); return; }
        foreach (var e in _episodes)
        {
            var (label, brush) = e.Kind switch
            {
                EpisodeKind.BlueScreen => ("藍屏當機", Look.Cinnabar),
                EpisodeKind.HardwareError => ("硬體錯誤", Look.Cinnabar),
                EpisodeKind.Freeze => ("卡死強制關機", Look.Amber),
                EpisodeKind.PowerLoss => ("突然斷電", Look.Amber),
                EpisodeKind.WindowsUpdate => ("Windows Update", Look.Jade),
                _ => ("程式要求", Look.Jade),
            };
            var p = new StackPanel();
            p.Children.Add(Look.Text($"{e.BootTime:yyyy/M/d HH:mm} 重新開機　·　{label}", 14, Look.Moon, bold: true));
            p.Children.Add(Look.Text(e.Detail, 13, Look.Secondary));
            if (e.LastSeen is { } t && e.Kind is not (EpisodeKind.WindowsUpdate or EpisodeKind.PlannedByApp))
                p.Children.Add(Look.Text($"最後紀錄：{t:M/d HH:mm}（當機大約在這之後）", 12.5, Look.Tertiary));
            body.Children.Add(Look.CardOf(p, brush));
        }
        if (_snapshot!.Dumps.Count > 0)
        {
            body.Children.Add(Look.Heading("當機傾印檔"));
            var p = new StackPanel();
            foreach (var d in _snapshot.Dumps.OrderByDescending(d => d.Time).Take(20))
            {
                var info = BugChecks.Describe(d.BugCheck);
                p.Children.Add(Look.Text($"{d.Time:yyyy/M/d HH:mm}　0x{d.BugCheck:X}　{info.Name}：{info.Meaning}", 13));
            }
            body.Children.Add(Look.CardOf(p));
        }
    }

    private void Hardware(StackPanel body)
    {
        var s = _snapshot!;
        body.Children.Add(Look.Heading("硬體"));
        Rows(body, "電腦", [("型號", s.Computer), ("系統", s.Os), ("這次開機", s.LastBoot?.ToString("yyyy/M/d HH:mm") ?? "—"), ("主機板", s.Board), ("BIOS", $"{s.Bios}　{s.BiosDate:yyyy/M/d}")]);
        Rows(body, "處理器", [("型號", s.Cpu), ("核心", $"{s.Cores} 核心 {s.Threads} 執行緒"), ("最高時脈", $"{s.CpuMaxMhz / 1000.0:0.0#} GHz"), ("目前使用率", $"{s.CpuLoad}%")]);
        var mem = new List<(string, string)> { ("總量", $"{s.MemoryTotalGb:0.#} GB（目前可用 {s.MemoryFreeGb:0.#} GB）") };
        mem.AddRange(s.Memory.Select(m => (m.Slot, $"{m.SizeGb:0} GB　{m.SpeedMhz} MHz　{m.Maker} {m.Part}".Trim())));
        Rows(body, "記憶體", mem);
        foreach (var g in s.Gpus) Rows(body, "顯示卡", [("型號", g.Name), ("驅動版本", g.Driver), ("驅動日期", g.DriverDate?.ToString("yyyy/M/d") ?? "—")]);
        foreach (var d in s.Disks)
            Rows(body, "硬碟：" + d.Name, [("類型", $"{d.Media}　{d.Bus}"), ("容量", $"{d.SizeGb:0} GB"), ("健康狀態", $"{Diagnosis.HealthLabel(d.Health)}　{d.Status}"),
                ("溫度", d.TemperatureC is { } t ? $"{t}°C" : "—（需完整檢測）"), ("SSD 壽命已用", d.WearPercent is { } w ? $"{w}%" : "—"),
                ("通電時數", d.PowerOnHours is { } h ? $"{h} 小時（約 {h / 24 / 365.0:0.#} 年）" : "—"),
                ("無法修正的錯誤", d.ReadErrors is null && d.WriteErrors is null ? "—" : $"讀 {d.ReadErrors ?? 0}、寫 {d.WriteErrors ?? 0}")]);
        if (s.Volumes.Count > 0) Rows(body, "磁碟空間", s.Volumes.Select(v => (v.Letter + (v.Label.Length > 0 ? $"（{v.Label}）" : ""), $"剩 {v.FreeGb:0.#} GB / 共 {v.SizeGb:0} GB")).ToList());
        foreach (var b in s.Batteries) Rows(body, "電池", [("名稱", b.Name), ("健康", $"剩原始容量的 {100 - b.WearPercent:0}%"), ("目前電量", $"{b.ChargePercent}%")]);
        if (s.ThermalC.Count > 0) Rows(body, "溫度感測", s.ThermalC.Select((t, i) => ($"感測器 {i + 1}", $"{t:0}°C")).ToList());
        body.Children.Add(Look.Text("CPU／顯示卡的即時溫度 Windows 沒有統一的讀法；需要時可以用 HWiNFO、Core Temp 這類工具查看。", 12, Look.Tertiary));
    }

    private static void Rows(StackPanel body, string title, IReadOnlyList<(string Key, string Value)> rows)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var p = new StackPanel();
        p.Children.Add(Look.Text(title, 14.5, Look.Gold, bold: true).With(t => t.Margin = new Thickness(0, 0, 0, 6)));
        for (int i = 0; i < rows.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var k = Look.Text(rows[i].Key, 13, Look.Tertiary);
            var v = Look.Text(rows[i].Value.Length > 0 ? rows[i].Value : "—", 13);
            Grid.SetRow(k, i);
            Grid.SetRow(v, i);
            Grid.SetColumn(v, 1);
            grid.Children.Add(k);
            grid.Children.Add(v);
        }
        p.Children.Add(grid);
        body.Children.Add(Look.CardOf(p));
    }

    private void Devices(StackPanel body)
    {
        var s = _snapshot!;
        body.Children.Add(Look.Heading("裝置"));
        var problems = s.Devices.Where(d => d.ErrorCode != 0 && d.ErrorCode != 22).ToList();
        if (problems.Count > 0)
            Rows(body, $"有問題的裝置（{problems.Count}）", problems.Select(d => (d.Class.Length > 0 ? d.Class : "裝置", $"{d.Name}：{Diagnosis.DeviceError(d.ErrorCode)}（代碼 {d.ErrorCode}）")).ToList());
        else body.Children.Add(Look.CardOf(Look.Text("所有裝置的驅動都正常。", 13.5, Look.Jade)));

        var groups = s.Devices.Select(d => (Device: d, Group: Report.PeripheralClass(d))).Where(x => x.Group is not null)
            .GroupBy(x => x.Group!).OrderBy(g => g.Key);
        body.Children.Add(Look.Heading("目前連接的周邊與外接裝置"));
        foreach (var g in groups)
            Rows(body, $"{g.Key}（{g.Select(x => x.Device.Name).Distinct().Count()}）",
                g.GroupBy(x => x.Device.Name).Select(x => (x.Count() > 1 ? $"×{x.Count()}" : "", x.Key + (x.First().Device.Manufacturer is { Length: > 0 } m && !m.StartsWith("(") ? $"　{m}" : ""))).ToList());
        body.Children.Add(Look.Text("拔插外接裝置時天幕的「靈識感應」也會提示；某個裝置一插上就當機，可以先換 USB 孔、換線，或更新它的驅動。", 12, Look.Tertiary));
    }

    private void Tools(StackPanel body)
    {
        body.Children.Add(Look.Heading("工具"));
        body.Children.Add(Look.Text("這些是 Windows 內建的檢查工具；需要系統管理員權限的會跳出詢問。檢查完回來按「重新檢測」，結果會出現在總結裡。", 13, Look.Secondary));
        body.Children.Add(new Border { Height = 12 });
        Tool(body, "系統檔檢查（SFC + DISM）", "掃描並修復損壞的 Windows 系統檔。約 10–30 分鐘，期間可以繼續用電腦。",
            () => Elevated("cmd.exe", "/k echo 正在檢查系統檔，請稍候⋯ & sfc /scannow & echo. & echo 正在修復系統映像⋯ & DISM /Online /Cleanup-Image /RestoreHealth & echo. & echo 完成，可以關閉這個視窗。"));
        Tool(body, "記憶體檢測", "Windows 記憶體診斷：會重新開機，開機時檢測約 10–20 分鐘，結果會寫進事件紀錄（下次檢測會看到）。請先存好檔案。",
            () => Run("mdsched.exe", ""));
        Tool(body, "磁碟檢查", "線上掃描系統碟的檔案系統錯誤（不用重開機）。",
            () => Elevated("cmd.exe", "/k chkdsk C: /scan & echo. & echo 完成，可以關閉這個視窗。"));
        Tool(body, "病毒掃描", "開啟 Windows 安全性的病毒與威脅防護，可以做快速或完整掃描。",
            () => Run("windowsdefender://threat", ""));
        Tool(body, "可靠性監視器", "Windows 內建的當機與錯誤時間軸，按日期列出每一次問題。",
            () => Run("perfmon.exe", "/rel"));
        Tool(body, "事件檢視器", "所有原始事件紀錄（進階）。",
            () => Run("eventvwr.msc", ""));
        Tool(body, "請問道解讀", "把報告複製起來，打開天幕島的「問道」貼上，請 AI 依你的狀況解說。",
            () => { CopyReport(); _status.Text = "報告已複製，打開問道貼上（Ctrl+V）即可。"; });
    }

    private void Tool(StackPanel body, string title, string desc, Action run)
    {
        var dock = new DockPanel();
        var b = Look.Button("執行", run, primary: true);
        b.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(b, Dock.Right);
        dock.Children.Add(b);
        var p = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        p.Children.Add(Look.Text(title, 14.5, Look.Moon, bold: true));
        p.Children.Add(Look.Text(desc, 12.5, Look.Secondary));
        dock.Children.Add(p);
        body.Children.Add(Look.CardOf(dock));
    }

    private void Run(string file, string args)
    {
        try { Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true }); }
        catch (Exception e) { _status.Text = "無法執行：" + e.Message; }
    }

    private void Elevated(string file, string args)
    {
        try { Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true, Verb = "runas" }); }
        catch (System.ComponentModel.Win32Exception) { _status.Text = "沒有取得系統管理員權限。"; }
    }

    // ═══════════════════════ 報告 ═══════════════════════

    private string ReportText() => _snapshot is null ? "" : Report.ToMarkdown(_snapshot, _findings, _episodes);

    private void CopyReport()
    {
        if (_snapshot is null) return;
        try { Clipboard.SetText(ReportText()); _status.Text = "報告已複製。"; } catch (Exception) { }
    }

    private void SaveReport()
    {
        if (_snapshot is null) return;
        var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "Markdown|*.md|純文字|*.txt", DefaultExt = ".md", FileName = $"電腦健康檢查 {DateTime.Now:yyyy-MM-dd}" };
        if (dlg.ShowDialog(this) != true) return;
        try { File.WriteAllText(dlg.FileName, ReportText(), new UTF8Encoding(false)); _status.Text = "已儲存：" + Path.GetFileName(dlg.FileName); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _status.Text = "存不起來：" + e.Message; }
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
}

internal static class Fluent
{
    public static T With<T>(this T value, Action<T> act) { act(value); return value; }
}
