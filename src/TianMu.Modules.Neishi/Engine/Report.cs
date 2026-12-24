using System.Globalization;
using System.Text;

namespace TianMu.Modules.Neishi.Engine;

/// <summary>把檢測結果寫成文字報告（可以複製給問道、技術人員或送修時附上）。</summary>
public static class Report
{
    public static string ToMarkdown(Snapshot s, IReadOnlyList<Finding> findings, IReadOnlyList<Episode> episodes)
    {
        var sb = new StringBuilder();
        var c = CultureInfo.InvariantCulture;
        sb.Append("# 電腦健康檢查報告（天幕島・內視）\n\n");
        sb.Append($"檢測時間：{s.TakenAt.ToString("yyyy/M/d HH:mm", c)}\n\n");

        sb.Append("## 結論\n\n");
        foreach (var f in findings)
        {
            sb.Append($"### 【{Finding.Label(f.Severity)}】{f.Title}\n\n");
            if (f.Detail.Length > 0) sb.Append(f.Detail).Append("\n\n");
            if (f.Cause.Length > 0) sb.Append("可能原因：").Append(f.Cause).Append("\n\n");
            for (int i = 0; i < f.Steps.Count; i++) sb.Append($"{i + 1}. {f.Steps[i]}\n");
            if (f.Steps.Count > 0) sb.Append('\n');
        }

        sb.Append("## 最近 30 天的關機與重開機\n\n");
        if (episodes.Count == 0) sb.Append("沒有不正常的關機紀錄。\n\n");
        foreach (var e in episodes)
            sb.Append($"- {e.BootTime.ToString("M/d HH:mm", c)} 重新開機：{e.Detail}" +
                      (e.LastSeen is { } t && e.Kind is not (EpisodeKind.WindowsUpdate or EpisodeKind.PlannedByApp) ? $"（最後紀錄 {t.ToString("M/d HH:mm", c)}）" : "") + "\n");
        sb.Append('\n');

        var changes = Diagnosis.RecentChanges(s);
        sb.Append("## 最近 30 天的變更\n\n");
        if (changes.Count == 0) sb.Append("沒有讀到新安裝的程式、Windows 更新或新的驅動。\n");
        foreach (var ch in changes.Take(60))
            sb.Append($"- {ch.Time.ToString("M/d", c)} {ch.Kind}：{ch.Name}" + (ch.Detail.Length > 0 ? $"（{ch.Detail}）" : "") +
                      (Diagnosis.TunesCpu(ch.Name) ? "　← 會調整處理器設定" : "") + "\n");
        if (changes.Count > 60) sb.Append($"- ⋯還有 {changes.Count - 60} 項\n");
        sb.Append('\n');

        if (s.Startup.Count > 0)
        {
            sb.Append("## 開機自動啟動\n\n");
            foreach (var st in s.Startup)
                sb.Append($"- {st.Name}（{st.Where}）" + (Diagnosis.TunesCpu(st.Name + " " + st.Command) ? "　← 會調整處理器設定" : "") + "\n");
            sb.Append('\n');
        }

        sb.Append("## 硬體\n\n");
        sb.Append($"- 電腦：{s.Computer}\n- 系統：{s.Os}\n");
        if (s.LastBoot is { } lb) sb.Append($"- 這次開機：{lb.ToString("yyyy/M/d HH:mm", c)}\n");
        sb.Append($"- 處理器：{s.Cpu}（{s.Cores} 核心 {s.Threads} 執行緒）\n");
        sb.Append($"- 記憶體：{s.MemoryTotalGb:0.#} GB（可用 {s.MemoryFreeGb:0.#} GB）");
        if (s.Memory.Count > 0) sb.Append("：" + string.Join("、", s.Memory.Select(m => $"{m.Slot} {m.SizeGb:0} GB {m.SpeedMhz} MHz {m.Maker} {m.Part}".Trim())));
        sb.Append('\n');
        foreach (var g in s.Gpus) sb.Append($"- 顯示卡：{g.Name}（驅動 {g.Driver}{(g.DriverDate is { } d ? "，" + d.ToString("yyyy/M/d", c) : "")}）\n");
        sb.Append($"- 主機板：{s.Board}；BIOS {s.Bios}{(s.BiosDate is { } bd ? "（" + bd.ToString("yyyy/M/d", c) + "）" : "")}\n");
        foreach (var d in s.Disks)
            sb.Append($"- 硬碟：{d.Name}，{d.Media}／{d.Bus}，{d.SizeGb:0} GB，狀態 {Diagnosis.HealthLabel(d.Health)}" +
                      (d.TemperatureC is { } t ? $"，{t}°C" : "") + (d.WearPercent is { } w ? $"，壽命已用 {w}%" : "") + (d.PowerOnHours is { } h ? $"，通電 {h} 小時" : "") + "\n");
        foreach (var v in s.Volumes) sb.Append($"- 磁碟 {v.Letter}：剩 {v.FreeGb:0.#} / {v.SizeGb:0} GB\n");
        foreach (var b in s.Batteries) sb.Append($"- 電池：剩原始容量 {100 - b.WearPercent:0}%（目前電量 {b.ChargePercent}%）\n");
        if (s.ThermalC.Count > 0) sb.Append($"- 溫度感測：{string.Join("、", s.ThermalC.Select(t => $"{t:0}°C"))}\n");
        if (s.Dumps.Count > 0)
            sb.Append("- 當機傾印檔：" + string.Join("、", s.Dumps.OrderByDescending(d => d.Time).Take(8).Select(d => $"{d.Time.ToString("M/d HH:mm", c)} 0x{d.BugCheck:X}"))).Append('\n');
        if (s.Gaps.Count > 0) sb.Append("\n沒讀到的項目：" + string.Join("；", s.Gaps) + "\n");
        return sb.ToString();
    }

    /// <summary>周邊裝置的類別名稱；基礎設施類（集線器、控制器）回傳 null 不列出。</summary>
    public static string? PeripheralClass(Device d)
    {
        string n = d.Name;
        if (n.Length == 0 || n.Contains("Root Hub", StringComparison.OrdinalIgnoreCase) || n.Contains("Host Controller", StringComparison.OrdinalIgnoreCase) ||
            n.Contains("Generic USB Hub", StringComparison.OrdinalIgnoreCase) || n.Contains("USB Composite Device", StringComparison.OrdinalIgnoreCase) ||
            n.Contains("vendor-defined", StringComparison.OrdinalIgnoreCase) || n.Contains("system controller", StringComparison.OrdinalIgnoreCase) ||
            n.Contains("consumer control", StringComparison.OrdinalIgnoreCase) || n.Contains("Enumerator", StringComparison.OrdinalIgnoreCase))
            return null;
        bool usb = d.Id.StartsWith("USB", StringComparison.OrdinalIgnoreCase) || d.Id.StartsWith("USBSTOR", StringComparison.OrdinalIgnoreCase);
        bool bt = d.Id.StartsWith("BTH", StringComparison.OrdinalIgnoreCase);
        return d.Class switch
        {
            "Monitor" => "螢幕",
            "Keyboard" => "鍵盤",
            "Mouse" => "滑鼠與觸控板",
            "AudioEndpoint" => "喇叭與麥克風",
            "Camera" or "Image" => "相機",
            "Printer" or "PrintQueue" when !n.Contains("PDF", StringComparison.OrdinalIgnoreCase) && !n.Contains("XPS", StringComparison.OrdinalIgnoreCase) && !n.Contains("OneNote", StringComparison.OrdinalIgnoreCase) && !n.Contains("Fax", StringComparison.OrdinalIgnoreCase) => "印表機",
            "WPD" => "手機與可攜式裝置",
            "DiskDrive" when usb => "外接硬碟與隨身碟",
            "Bluetooth" when bt || n.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase) => "藍牙",
            "Net" when usb => "USB 網路卡",
            "HIDClass" or "USB" or "MEDIA" or "Biometric" or "SmartCardReader" when usb || bt => "其他 USB／藍牙裝置",
            _ => null,
        };
    }
}
