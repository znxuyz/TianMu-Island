using System.Globalization;
using System.IO;

namespace TianMu.Modules.Neishi.Engine;

/// <summary>一次不正常的關機／重開機。</summary>
public enum EpisodeKind { BlueScreen, HardwareError, Freeze, PowerLoss, WindowsUpdate, PlannedByApp }

public sealed record Episode(DateTime BootTime, DateTime? LastSeen, EpisodeKind Kind, uint BugCheck, string Detail);

/// <summary>
/// 依事件紀錄、傾印檔與硬體資料做判斷（純邏輯，方便測試）。
/// 判斷依據都是 Windows 自己留下的紀錄，每一項都附上時間與次數，讓你知道為什麼這樣判斷。
/// </summary>
public static class Diagnosis
{
    public static readonly TimeSpan Window = TimeSpan.FromDays(30);

    private static readonly string[] UpdateProcesses = ["trustedinstaller", "mousocoreworker", "usoclient", "wuauclt", "musnotification", "updateorchestrator", "wuaucltcore"];

    // ═══════════════════════ 不正常關機 ═══════════════════════

    /// <summary>把事件整理成一次一次的關機／重開機（同一次的多筆紀錄合併）。</summary>
    public static List<Episode> Episodes(IReadOnlyList<SysEvent> events, IReadOnlyList<CrashDump> dumps)
    {
        var sorted = events.OrderBy(e => e.Time).ToList();
        var result = new List<Episode>();

        // 1) 計畫中的重開機：User32 1074
        foreach (var e in sorted.Where(e => e.Is("User32", 1074)))
        {
            string proc = e.Get("param1").ToLowerInvariant();
            bool update = UpdateProcesses.Any(proc.Contains) || e.Get("param3").Contains("Windows Update", StringComparison.OrdinalIgnoreCase);
            string who = Path.GetFileName(e.Get("param1").Split(' ')[0]);
            string type = e.Get("param5");
            bool off = type.Contains("power off", StringComparison.OrdinalIgnoreCase) || type.Contains("關機");
            result.Add(new Episode(e.Time, null, update ? EpisodeKind.WindowsUpdate : EpisodeKind.PlannedByApp, 0,
                update ? "Windows Update 安裝更新後自動重新啟動" : PlannedLabel(who, off)));
        }

        // 2) 不正常關機：Kernel-Power 41、EventLog 6008（同一次開機的合併）
        var unexpected = sorted.Where(e => e.Is("Kernel-Power", 41) || e.Is("EventLog", 6008)).ToList();
        var groups = new List<List<SysEvent>>();
        foreach (var e in unexpected)
        {
            if (groups.Count > 0 && (e.Time - groups[^1][0].Time).Duration() < TimeSpan.FromMinutes(10)) groups[^1].Add(e);
            else groups.Add([e]);
        }

        foreach (var g in groups)
        {
            var boot = g.Min(e => e.Time);
            // 當機大約發生在：這次開機前，最後一筆紀錄的時間
            var before = sorted.LastOrDefault(e => e.Time < boot.AddMinutes(-1) && !(e.Is("Kernel-General", 12) || e.Is("EventLog", 6005, 6009)));
            DateTime? lastSeen = before?.Time;
            DateTime from = (lastSeen ?? boot.AddHours(-1)).AddMinutes(-30);

            var kp = g.FirstOrDefault(e => e.Is("Kernel-Power", 41));
            uint bug = ParseCode(kp?.Get("BugcheckCode"));
            var wer = sorted.FirstOrDefault(e => e.Is("WER-SystemErrorReporting", 1001) && e.Time >= boot.AddMinutes(-5) && e.Time <= boot.AddMinutes(30));
            if (bug == 0 && wer is not null) bug = ParseCode(wer.Get("param1").Split(' ')[0]);
            var dump = dumps.Where(d => d.Time >= from && d.Time <= boot.AddMinutes(10)).OrderByDescending(d => d.Time).FirstOrDefault();
            if (bug == 0 && dump is not null) bug = dump.BugCheck;

            bool planned = sorted.Any(e => e.Is("User32", 1074) && e.Time >= from && e.Time <= boot);
            if (planned && bug == 0) continue;   // 已經算在計畫中的重開機

            var whea = sorted.Where(e => e.Provider.Contains("WHEA-Logger", StringComparison.OrdinalIgnoreCase) && e.Time >= from && e.Time <= boot.AddMinutes(5)).ToList();
            bool button = kp is not null && kp.Get("PowerButtonTimestamp") is { Length: > 0 } pb && pb != "0";

            Episode ep;
            if (bug != 0)
            {
                var info = BugChecks.Describe(bug);
                ep = new Episode(boot, lastSeen, EpisodeKind.BlueScreen, bug, $"藍屏 {info.Name}（0x{bug:X}）：{info.Meaning}");
            }
            else if (whea.Count > 0)
                ep = new Episode(boot, lastSeen, EpisodeKind.HardwareError, 0, $"當機前有 {whea.Count} 筆硬體錯誤（WHEA）紀錄：{WheaSummary(whea)}");
            else if (button)
                ep = new Episode(boot, lastSeen, EpisodeKind.Freeze, 0, "電腦卡住沒反應，被長按電源鍵強制關機");
            else
                ep = new Episode(boot, lastSeen, EpisodeKind.PowerLoss, 0, "沒有留下任何錯誤就斷電重開：像是電源被突然切斷");
            result.Add(ep);
        }
        return result.OrderByDescending(e => e.BootTime).ToList();
    }

    /// <summary>計畫中的重開機是誰按的（純邏輯，方便測試）。</summary>
    public static string PlannedLabel(string process, bool powerOff)
    {
        string act = powerOff ? "關機" : "重新啟動";
        return process.ToLowerInvariant() switch
        {
            "startmenuexperiencehost.exe" => $"你從開始功能表按了{act}",
            "winlogon.exe" => $"從登入畫面或 Ctrl+Alt+Del 選單{act}（也可能是開始功能表的後續步驟）",
            "systemsettings.exe" => $"你在 Windows 設定裡按了{act}",
            "mdsched.exe" => "記憶體檢測要求重新啟動",
            "explorer.exe" => $"你從桌面{act}",
            "shutdown.exe" => $"用 shutdown 指令{act}",
            "" => $"某個程式要求{act}",
            _ => $"由「{process}」要求{act}（多半是安裝程式或驅動更新）",
        };
    }

    /// <summary>「0x0000009f」「159」都看得懂。</summary>
    public static uint ParseCode(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return 0;
        s = s.Trim().TrimEnd(',', ')');
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return uint.TryParse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var h) ? h : 0;
        return ulong.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var d) ? (uint)(d & 0xFFFFFFFF) : 0;
    }

    /// <summary>WHEA 錯誤來源代碼的白話（Windows 的 WHEA_ERROR_SOURCE_TYPE）。</summary>
    public static string WheaSource(string code) => code.Trim() switch
    {
        "0" => "處理器機器檢查（無法修正）",
        "1" => "處理器機器檢查（已修正）",
        "2" => "平台已修正錯誤",
        "3" => "NMI 中斷",
        "4" => "PCIe 裝置（顯示卡、SSD、網卡）",
        "5" => "一般硬體錯誤",
        "6" => "INIT",
        "7" => "開機時的錯誤",
        "8" => "SCI",
        "11" => "PCIe 裝置（顯示卡、SSD、網卡）",
        "" => "未知來源",
        var c => $"來源 {c}",
    };

    private static string WheaSummary(IEnumerable<SysEvent> whea)
    {
        var list = whea.ToList();
        var parts = list.GroupBy(e => WheaSource(e.Get("ErrorSource"))).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} ×{g.Count()}");
        string text = string.Join("、", parts);
        // 處理器錯誤集中在哪個核心、哪個 MCA bank（某一核心特別多，常見於 Curve Optimizer 降壓太多或處理器本身瑕疵）
        var withCore = list.Select(WheaApic).Where(a => a.Length > 0).ToList();
        var cores = withCore.GroupBy(a => a).OrderByDescending(g => g.Count()).ToList();
        bool amd = _cpuIsAmd || list.Any(e => e.RawCper()?.Vendor == Cper.VendorAmd);
        var banks = list.Select(WheaBank).Where(b => b.Length > 0).GroupBy(b => b).OrderByDescending(g => g.Count()).Take(3)
            .Select(g => $"Bank {g.Key}{BankName(g.Key, amd)} ×{g.Count()}").ToList();
        if (cores.Count > 0) text += $"；核心：{string.Join("、", cores.Take(3).Select(g => $"APIC {g.Key} ×{g.Count()}"))}";
        if (banks.Count > 0) text += $"；MCA：{string.Join("、", banks)}";
        // 九成以上落在同一個核心：通常是那顆核心本身不穩（降壓太多或處理器瑕疵），不是記憶體或電源
        if (withCore.Count >= 10 && cores[0].Count() >= withCore.Count * 0.9)
            text += $"。幾乎全部集中在 APIC {cores[0].Key} 這一個核心：多半是這顆核心本身不穩，Curve Optimizer 有調就先還原，沒調過就是處理器瑕疵，建議送修";
        // AMD 的 bank 0～6 都在核心內部：錯誤全落在這裡，就跟記憶體、顯示卡、SSD 無關
        var bankNums = list.Select(WheaBank).Where(b => b.Length > 0).ToList();
        if (amd && bankNums.Count >= 10 && bankNums.Count(b => int.TryParse(b, out int k) && k is >= 0 and <= 6) >= bankNums.Count * 0.9)
            text += "。錯誤幾乎都發生在處理器核心內部，跟記憶體、顯示卡、硬碟無關";
        return text;
    }

    private static readonly System.Text.RegularExpressions.Regex ApicText = new(@"APIC[^0-9\n]{0,16}?(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    private static readonly System.Text.RegularExpressions.Regex BankText = new(@"Bank[^0-9\n]{0,16}?(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>WHEA 事件是哪個核心報的：欄位名稱隨 Windows 版本不同（ApicId、ProcessorAPICID⋯），找不到再看說明文字。</summary>
    public static string WheaApic(SysEvent e) =>
        Field(e, "apic") is { Length: > 0 } f ? f
        : e.RawCper() is { } c && (c.ApicId?.ToString(CultureInfo.InvariantCulture) ?? (c.CpuNumber is { } n ? $"#{n}" : null)) is { } fromRaw ? fromRaw
        : Text(e, ApicText);

    /// <summary>WHEA 事件的 MCA bank（欄位、原始紀錄或說明文字），統一成十進位。</summary>
    public static string WheaBank(SysEvent e)
    {
        string v = Field(e, "bank") is { Length: > 0 } f ? f : e.RawCper()?.Bank?.ToString(CultureInfo.InvariantCulture) ?? Text(e, BankText);
        return ParseNumber(v) is { } n ? n.ToString(CultureInfo.InvariantCulture) : v;
    }

    private static long? ParseNumber(string v) =>
        v.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? long.TryParse(v.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var h) ? h : null
            : long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var d) ? d : null;

    private static string BankName(string bank, bool amd) =>
        amd && int.TryParse(bank, out int n) && Cper.AmdBankName(n) is { Length: > 0 } name ? $"（{name}）" : "";

    private static string Field(SysEvent e, string keyPart)
    {
        foreach (var (k, v) in e.Data)
            if (k.Contains(keyPart, StringComparison.OrdinalIgnoreCase) && v.Trim().Length > 0) return v.Trim();
        return "";
    }

    private static string Text(SysEvent e, System.Text.RegularExpressions.Regex pattern) =>
        pattern.Match(e.Message) is { Success: true } m ? m.Groups[1].Value : "";

    private static Cper.Info? RawCper(this SysEvent e) => e.Get("RawData") is { Length: > 0 } raw ? Cper.Parse(raw) : null;

    /// <summary>
    /// 每天各幾筆（只列有錯誤的日子，並標出中間完全沒有錯誤的空檔），
    /// 用來看錯誤是一直都有，還是某天突然開始（例如更新 BIOS 後消失、某天又出現）。
    /// </summary>
    public static string DailyCounts(IEnumerable<DateTime> times)
    {
        var days = times.GroupBy(t => t.Date).OrderBy(g => g.Key).Select(g => (Day: g.Key, Count: g.Count())).ToList();
        var parts = new List<string>();
        for (int i = 0; i < days.Count; i++)
        {
            if (i > 0 && (days[i].Day - days[i - 1].Day).TotalDays >= 3)
                parts.Add($"（{days[i - 1].Day.AddDays(1):M/d}～{days[i].Day.AddDays(-1):M/d} 沒有錯誤）");
            parts.Add($"{days[i].Day:M/d} {days[i].Count}");
        }
        return string.Join("、", parts);
    }

    // ═══════════════════════ 最近的變更 ═══════════════════════

    /// <summary>
    /// 最近 30 天的變更：新裝的程式、Windows 更新、新的服務或驅動，新的在前。
    /// 同一天重複出現的同一項合併成一筆並記下次數（反覆安裝的驅動本身就是線索）。
    /// </summary>
    public static List<Change> RecentChanges(Snapshot s)
    {
        var list = new List<Change>(s.Installs);
        foreach (var e in s.Events)
        {
            if (e.Id == 19 && e.Provider.Contains("WindowsUpdateClient", StringComparison.OrdinalIgnoreCase) && e.Get("updateTitle") is { Length: > 0 } title)
                list.Add(new Change(e.Time, "Windows 更新", UpdateName(title), ""));
            else if (e.Id == 7045 && e.Provider.Contains("Service Control Manager", StringComparison.OrdinalIgnoreCase) && e.Get("ServiceName") is { Length: > 0 } svc)
            {
                string image = e.Get("ImagePath");
                bool driver = image.EndsWith(".sys", StringComparison.OrdinalIgnoreCase) || e.Get("ServiceType").Contains("kernel", StringComparison.OrdinalIgnoreCase);
                list.Add(new Change(e.Time, driver ? "新的驅動程式" : "新的服務", svc, image));
            }
        }
        return list.GroupBy(c => (c.Time.Date, c.Kind, c.Name, c.Detail))
            .Select(g => g.OrderByDescending(c => c.Time).First() with { Count = g.Sum(c => c.Count) })
            .OrderByDescending(c => c.Time).ToList();
    }

    /// <summary>Defender 病毒碼一天更新好幾次，版本號不同但都是同一件事，合成一種名稱。</summary>
    private static string UpdateName(string title) =>
        title.Contains("KB2267602", StringComparison.OrdinalIgnoreCase) ? "Microsoft Defender 病毒碼更新" : title;

    private static readonly string[] CpuTuners =
        ["Ryzen Master", "Armoury Crate", "ArmouryCrate", "AI Suite", "AISuite", "ThrottleStop", "Process Lasso", "ClockTuner", "PBO2 Tuner",
         "Intel XTU", "Extreme Tuning", "MSI Center", "Dragon Center", "Gigabyte Control Center", "EasyTune", "CPU-Tweaker"];

    /// <summary>會調整處理器電壓、時脈或核心排程的軟體（裝了不一定有事，但會讓「預設設定」不再是預設）。</summary>
    public static bool TunesCpu(string name) => CpuTuners.Any(k => name.Contains(k, StringComparison.OrdinalIgnoreCase));

    // 能直接讀寫硬體（處理器暫存器、I/O 埠、實體記憶體）的驅動：主機板工具、超頻、燈效、硬體監控軟體常帶這類驅動
    private static readonly string[] LowLevelDrivers =
        ["IOMap", "AsIO", "AsUpIO", "GLCKIO", "WinRing0", "RTCore", "inpoutx", "NTIOLib", "EneIo", "EneTechIo", "AsrDrv", "PhyMem",
         "gdrv", "cpuz", "HwRwDrv", "MsIo", "AMDRyzenMasterDriver", "LHMDriver", "OpenLibSys"];

    /// <summary>名稱或路徑是不是能直接存取硬體的驅動。</summary>
    public static bool LowLevelDriver(string nameOrPath) => LowLevelDrivers.Any(k => nameOrPath.Contains(k, StringComparison.OrdinalIgnoreCase));

    /// <summary>變更後面的提醒字樣。</summary>
    public static string ChangeMark(Change c) =>
        TunesCpu(c.Name) ? "　← 會調整處理器設定"
        : c.Kind == "新的驅動程式" && LowLevelDriver(c.Name + " " + c.Detail) ? "　← 能直接存取硬體的驅動（主機板、超頻、燈效、監控軟體常帶）"
        : "";

    /// <summary>一行變更：日期、種類、名稱、路徑、次數、提醒。</summary>
    public static string ChangeLine(Change c) =>
        $"{c.Time:M/d} {c.Kind}：{c.Name}" + (c.Detail.Length > 0 ? $"（{c.Detail}）" : "") + (c.Count > 1 ? $" ×{c.Count}" : "") + ChangeMark(c);

    private static void AddChangeFindings(List<Finding> f, Snapshot s, List<Episode> episodes)
    {
        var changes = RecentChanges(s);

        var tuners = s.Installs.Where(c => TunesCpu(c.Name)).Select(c => c.Name)
            .Concat(s.Startup.Where(x => TunesCpu(x.Name + " " + x.Command)).Select(x => $"{x.Name}（開機自動啟動）"))
            .Concat(changes.Where(c => c.Kind == "新的驅動程式" && LowLevelDriver(c.Name + " " + c.Detail)).Select(c => $"{c.Name} 驅動（{c.Detail}）"))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (tuners.Count > 0)
            f.Add(new Finding(Severity.Info, "有會調整處理器設定或直接存取硬體的軟體",
                string.Join("\n", tuners.Select(t => "· " + t)),
                "這類軟體或驅動可以改處理器的電壓、時脈，或直接讀寫硬體暫存器；開機自動執行時可能蓋過 BIOS 的預設值，也可能和「記憶體完整性」等虛擬化安全功能衝突。處理器不穩時要先排除。",
                [
                    "找出是哪個程式帶來的（多半是華碩 DriverHub／Armoury Crate／AI Suite、GPU Tweak、燈效或硬體監控軟體），測試期間先解除安裝",
                    "解除安裝後驅動還在：用系統管理員開「命令提示字元」，輸入 sc query 驅動名稱 確認，再用 sc delete 驅動名稱 移除，重開機",
                    "還要用的話，打開它確認沒有套用超頻、降壓、「AI 超頻」或效能模式",
                ], "變更"));

        var crash = episodes.Where(e => e.Kind is EpisodeKind.BlueScreen or EpisodeKind.HardwareError or EpisodeKind.Freeze or EpisodeKind.PowerLoss)
            .OrderByDescending(e => e.BootTime).FirstOrDefault();
        if (crash is null) return;
        var at = crash.LastSeen ?? crash.BootTime;
        // 可疑的排前面：會調整處理器的、直接存取硬體的驅動、其他驅動，最後才是一般更新
        var near = changes.Where(c => c.Time <= at && c.Time >= at.Date.AddDays(-4))
            .OrderBy(c => ChangeMark(c).Length > 0 ? 0 : c.Kind == "新的驅動程式" ? 1 : c.Kind == "安裝的程式" ? 2 : c.Kind == "新的服務" ? 3 : 4)
            .ThenByDescending(c => c.Time).ToList();
        if (near.Count == 0)
        {
            f.Add(new Finding(Severity.Info, $"最近一次當機（{at:M/d HH:mm}）前 4 天沒有新裝的東西",
                "這段時間沒有新安裝的程式、Windows 更新或新的驅動，觸發點比較可能是設定被改過，或硬體本身變得更不穩。", "",
                ["進 BIOS 確認 PBO、Curve Optimizer、AI 超頻沒有被打開", "看下方「開機自動啟動」有沒有不認得的程式"], "變更"));
            return;
        }
        f.Add(new Finding(Severity.Info, $"最近一次當機（{at:M/d HH:mm}）前 4 天內的變更",
            string.Join("\n", near.Take(15).Select(c => "· " + ChangeLine(c))) +
            (near.Count > 15 ? $"\n⋯還有 {near.Count - 15} 項（完整清單在報告下方）" : ""),
            "時間點最接近當機的變更，最值得懷疑（可疑的排在最前面）；不一定是它造成的，但可能剛好觸發了原本就不穩的硬體。",
            [
                "先移除或停用最可疑的一個（標了「←」的優先），觀察一兩天",
                "Windows 更新可以在「設定 → Windows Update → 更新記錄 → 解除安裝更新」移除",
                "不確定是哪個：做乾淨開機測試（msconfig 停用所有非 Microsoft 服務、工作管理員停用所有啟動程式），不當機就一半一半打開找出來",
            ], "變更"));
    }

    /// <summary>好幾項建議一模一樣時，後面的改成「同上」，報告不用重複三次。</summary>
    public static List<Finding> CollapseRepeatedSteps(List<Finding> findings)
    {
        var seen = new List<Finding>();
        var result = new List<Finding>();
        foreach (var f in findings)
        {
            var first = f.Steps.Count > 1 ? seen.FirstOrDefault(p => p.Steps.SequenceEqual(f.Steps)) : null;
            if (first is null) { seen.Add(f); result.Add(f); }
            else result.Add(f with { Steps = [$"處理方式同上方「{first.Title}」"] });
        }
        return result;
    }

    // ═══════════════════════ 總判斷 ═══════════════════════

    // 這次分析的電腦是不是 AMD 處理器（決定 MCA bank 怎麼解讀；只在 Analyze 執行期間有效）
    [ThreadStatic] private static bool _cpuIsAmd;

    public static List<Finding> Analyze(Snapshot s)
    {
        _cpuIsAmd = s.Cpu.Contains("AMD", StringComparison.OrdinalIgnoreCase);
        var findings = new List<Finding>();
        var since = s.TakenAt - Window;
        var events = s.Events.Where(e => e.Time >= since).ToList();
        var episodes = Episodes(events, s.Dumps.Where(d => d.Time >= since).ToList());

        AddEpisodeFindings(findings, episodes);
        AddEventFindings(findings, events, s.Dumps);
        AddSystemFindings(findings, s, episodes);
        AddHardwareFindings(findings, s);
        AddSecurityFindings(findings, s);
        AddChangeFindings(findings, s, episodes);

        if (!s.EventsRead)
            findings.Add(new Finding(Severity.Warning, "沒能讀取事件紀錄，無法判斷當機與關機的原因",
                "Windows 的事件紀錄讀不到，所以這次沒辦法分析當機、自己重開機或突然關機。下面「沒讀到的項目」有錯誤原因。",
                "可能是權限不足，或 Windows 事件記錄服務沒有執行。",
                [
                    "按「完整檢測」，在 Windows 的詢問按「是」再試一次",
                    "按 Win+R 輸入 services.msc，確認「Windows Event Log」服務是「執行中」",
                    "也可以到「工具」→「可靠性監視器」直接看 Windows 記下的當機時間軸",
                ], "當機與重開機"));
        else if (!findings.Any(f => f.Severity is Severity.Critical or Severity.Warning))
            findings.Add(new Finding(Severity.Good, "最近 30 天沒有發現明顯問題",
                "事件紀錄裡沒有不正常關機、藍屏或硬體錯誤，硬碟與裝置狀態也正常。", "", [], "總結"));
        return CollapseRepeatedSteps(findings.OrderBy(f => f.Severity).ToList());
    }

    private static string Times(IEnumerable<DateTime> times) =>
        string.Join("、", times.OrderByDescending(t => t).Take(6).Select(t => t.ToString("M/d HH:mm", CultureInfo.InvariantCulture))) + (times.Count() > 6 ? "⋯" : "");

    private static void AddEpisodeFindings(List<Finding> f, List<Episode> episodes)
    {
        // 藍屏：依原因類別分組
        foreach (var g in episodes.Where(e => e.Kind == EpisodeKind.BlueScreen).GroupBy(e => BugChecks.Describe(e.BugCheck).Kind))
        {
            var codes = g.GroupBy(e => e.BugCheck).Select(c => $"{BugChecks.Describe(c.Key).Name}（0x{c.Key:X}）×{c.Count()}");
            var first = BugChecks.Describe(g.First().BugCheck);
            f.Add(new Finding(g.Count() >= 2 ? Severity.Critical : Severity.Warning,
                $"藍屏當機 {g.Count()} 次 · {BugChecks.KindLabel(g.Key)}",
                $"時間：{Times(g.Select(e => e.BootTime))}（重新開機的時間）\n代碼：{string.Join("、", codes)}\n{first.Meaning}。",
                $"最可能是{BugChecks.KindLabel(g.Key)}的問題。", BugChecks.Advice(g.Key), "當機與重開機"));
        }

        var hw = episodes.Where(e => e.Kind == EpisodeKind.HardwareError).ToList();
        if (hw.Count > 0)
            f.Add(new Finding(Severity.Critical, $"硬體錯誤導致當機 {hw.Count} 次",
                $"時間：{Times(hw.Select(e => e.BootTime))}\n{hw[0].Detail}",
                "Windows 收到處理器、記憶體或 PCIe 裝置回報的硬體錯誤後停機。", BugChecks.Advice(BugChecks.Kind.Hardware), "當機與重開機"));

        var freeze = episodes.Where(e => e.Kind == EpisodeKind.Freeze).ToList();
        if (freeze.Count > 0)
            f.Add(new Finding(freeze.Count >= 2 ? Severity.Critical : Severity.Warning, $"卡死後被強制關機 {freeze.Count} 次",
                $"時間：{Times(freeze.Select(e => e.BootTime))}\n電腦沒有回應，最後是長按電源鍵關掉的。",
                "整台卡死通常是顯示卡驅動、過熱，或硬碟沒有回應；也可能是記憶體不穩。",
                [
                    "卡住時如果滑鼠還能動、只有畫面不動，多半是顯示卡驅動：更新或用 DDU 重裝驅動",
                    "檢查溫度：清灰塵、確認風扇有轉；筆電不要放在床上或棉被上使用",
                    "看下方「硬碟健康」與「硬碟錯誤」項目，硬碟沒回應也會整台卡住",
                    "做一次記憶體檢測（本頁「工具」）",
                ], "當機與重開機"));

        var power = episodes.Where(e => e.Kind == EpisodeKind.PowerLoss).ToList();
        if (power.Count > 0)
            f.Add(new Finding(power.Count >= 2 ? Severity.Critical : Severity.Warning, $"突然斷電重開 {power.Count} 次",
                $"時間：{Times(power.Select(e => e.BootTime))}\n" +
                string.Join("\n", power.Take(3).Where(e => e.LastSeen is not null).Select(e => $"· {e.LastSeen:M/d HH:mm} 之後就沒有紀錄，{e.BootTime:M/d HH:mm} 重新開機")),
                "沒有藍屏、也沒有人按關機，電腦像被拔掉電源一樣直接停掉。最常見的是電源供應器（老化、瓦數不足）、過熱保護、電源線或插座鬆動；筆電則是電池或變壓器。",
                [
                    "桌機：電源供應器用超過 5 年、或最近換了更耗電的顯示卡，最可能是電源不夠力；有備用電源可以交換測試",
                    "確認電源線、延長線、插座插緊；延長線上有電暖器、吹風機等大電器時換一個插座",
                    "過熱也會直接斷電保護：清灰塵、確認 CPU 與顯示卡風扇正常，玩遊戲或重度使用時特別容易發生",
                    "筆電：電池老化（看下方「電池」）時拔掉變壓器容易直接關機；試著一直插著電使用觀察",
                    "如果是在玩遊戲或轉檔時發生，幾乎可以確定是電源或溫度",
                ], "當機與重開機"));

        var updates = episodes.Where(e => e.Kind == EpisodeKind.WindowsUpdate).ToList();
        if (updates.Count > 0)
            f.Add(new Finding(Severity.Info, $"Windows Update 自動重開機 {updates.Count} 次",
                $"時間：{Times(updates.Select(e => e.BootTime))}\n這些不是故障，是安裝更新後 Windows 自己重新啟動。",
                "沒在使用電腦時，Windows 會在「使用時段」以外自動重開來完成更新。",
                [
                    "設定 → Windows Update → 進階選項 → 使用時段：設成你常用電腦的時間",
                    "同一頁打開「需要重新啟動時通知我」，就不會在你沒注意時重開",
                    "要開長時間工作（轉檔、下載）前，可以先「暫停更新」一週",
                ], "當機與重開機"));

        var apps = episodes.Where(e => e.Kind == EpisodeKind.PlannedByApp).ToList();
        if (apps.Count > 0)
            f.Add(new Finding(Severity.Info, $"程式要求的重開機／關機 {apps.Count} 次",
                string.Join("\n", apps.Take(5).Select(e => $"· {e.BootTime:M/d HH:mm} {e.Detail}")),
                "安裝程式、驅動更新或你自己按的重新啟動，屬於正常的關機。", [], "當機與重開機"));
    }

    private static void AddEventFindings(List<Finding> f, List<SysEvent> events, IReadOnlyList<CrashDump> dumps)
    {
        var whea = events.Where(e => e.Provider.Contains("WHEA-Logger", StringComparison.OrdinalIgnoreCase)).ToList();
        if (whea.Count > 0)
        {
            bool fatal = whea.Any(e => e.Id is 1 or 18 or 20 or 46);   // 17、19、47 是已修正的錯誤
            f.Add(new Finding(fatal ? Severity.Critical : Severity.Warning, $"硬體錯誤紀錄（WHEA）{whea.Count} 筆",
                $"時間：{Times(whea.Select(e => e.Time))}\n每天筆數：{DailyCounts(whea.Select(e => e.Time))}\n來源：{WheaSummary(whea)}",
                "處理器、記憶體或 PCIe 裝置（顯示卡、SSD）回報了錯誤。偶爾一兩筆可修正的錯誤不一定有事，但經常出現代表硬體不穩。",
                BugChecks.Advice(BugChecks.Kind.Hardware), "硬體"));
        }

        // Ntfs 98 在新版 Windows 多半是「磁碟區狀況良好，不需處理」的資訊，只算錯誤／警告等級的
        var disk = events.Where(e => e.IsProblem).Where(e => e.Is("disk", 7, 11, 51, 153) || e.Is("Ntfs", 55, 98, 137) ||
                                     (e.Id == 129 && (e.Provider.Contains("stor", StringComparison.OrdinalIgnoreCase) || e.Provider.Contains("iaStor", StringComparison.OrdinalIgnoreCase) || e.Provider.Contains("nvme", StringComparison.OrdinalIgnoreCase)))).ToList();
        if (disk.Count > 0)
        {
            var kinds = disk.GroupBy(e => e.Provider + " " + e.Id).Select(g => $"{DiskEventLabel(g.First())} ×{g.Count()}");
            f.Add(new Finding(disk.Count >= 5 || disk.Any(e => e.Id == 7) ? Severity.Critical : Severity.Warning, $"硬碟讀寫錯誤 {disk.Count} 筆",
                $"時間：{Times(disk.Select(e => e.Time))}\n{string.Join("、", kinds)}",
                "硬碟或線材回應異常。硬碟出問題時，常見症狀就是卡住、當機、自己重開。", BugChecks.Advice(BugChecks.Kind.Storage), "硬碟"));
        }

        var tdr = events.Where(e => e.Is("Display", 4101) || e.Is("nvlddmkm", 13, 14, 153) || e.Is("amdkmdag", 4101) || e.Is("amdwddmg", 4101)).ToList();
        if (tdr.Count > 0)
            f.Add(new Finding(tdr.Count >= 3 ? Severity.Warning : Severity.Info, $"顯示卡驅動沒有回應 {tdr.Count} 次",
                $"時間：{Times(tdr.Select(e => e.Time))}\n畫面可能閃黑、卡住一下又恢復，嚴重時會整台當掉。",
                "顯示卡驅動逾時（TDR），常見於驅動版本、顯示卡過熱或超頻。", BugChecks.Advice(BugChecks.Kind.Graphics), "顯示卡"));

        var throttle = events.Where(e => e.Is("Kernel-Processor-Power", 37)).ToList();
        if (throttle.Count > 0)
            f.Add(new Finding(throttle.Count >= 10 ? Severity.Warning : Severity.Info, $"處理器被韌體降速 {throttle.Count} 次",
                $"時間：{Times(throttle.Select(e => e.Time))}",
                "BIOS／韌體因為溫度或供電限制把處理器降速。頻繁出現代表散熱或供電吃緊，過熱嚴重時就會直接斷電。",
                ["清灰塵、確認風扇正常；筆電墊高底部", "電源計畫改成「平衡」觀察", "更新 BIOS"], "溫度與效能"));

        var lowMem = events.Where(e => e.Is("Resource-Exhaustion-Detector", 2004)).ToList();
        if (lowMem.Count > 0)
            f.Add(new Finding(Severity.Warning, $"記憶體不足 {lowMem.Count} 次",
                $"時間：{Times(lowMem.Select(e => e.Time))}\n{Shorten(lowMem[0].Message)}",
                "Windows 的可用記憶體快用完了，程式會變慢、閃退。",
                ["關掉用不到的瀏覽器分頁與程式", "工作管理員 → 處理程序，看誰吃最多記憶體", "常態不夠用就考慮加記憶體"], "記憶體"));

        var noDump = events.Where(e => e.Is("volmgr", 161, 46) && !dumps.Any(d => (d.Time - e.Time).Duration() < TimeSpan.FromMinutes(15))).ToList();
        if (noDump.Count > 0)
            f.Add(new Finding(Severity.Info, "當機時沒能寫下傾印檔",
                $"時間：{Times(noDump.Select(e => e.Time))}",
                "藍屏時 Windows 沒有成功寫下當機紀錄，所以有些當機可能被判斷成「突然斷電」。",
                ["設定 → 系統 → 關於 → 進階系統設定 → 啟動及修復：「寫入偵錯資訊」選「小型記憶體傾印」", "確認系統碟有足夠空間，並且有分頁檔"], "當機與重開機"));

        var memTest = events.Where(e => e.Provider.Contains("MemoryDiagnostics-Results", StringComparison.OrdinalIgnoreCase)).OrderByDescending(e => e.Time).FirstOrDefault();
        if (memTest is not null)
        {
            string m = memTest.Message;
            bool bad = (m.Contains("偵測到硬體錯誤") || m.Contains("detected hardware errors", StringComparison.OrdinalIgnoreCase)) && !m.Contains("沒有偵測到") && !m.Contains("no errors", StringComparison.OrdinalIgnoreCase);
            f.Add(new Finding(bad ? Severity.Critical : Severity.Good, bad ? "記憶體檢測發現錯誤" : "記憶體檢測沒有發現錯誤",
                $"檢測時間：{memTest.Time:M/d HH:mm}", bad ? "記憶體條有瑕疵，會造成藍屏、當機與資料損壞。" : "",
                bad ? ["一次只插一條記憶體再測，找出有問題的那條", "在保固內送修或更換"] : [], "記憶體"));
        }

        var crashes = events.Where(e => e.Is("Application Error", 1000) || e.Is("Application Hang", 1002)).ToList();
        if (crashes.Count > 0)
        {
            var top = crashes.GroupBy(e => e.Get("AppName") is { Length: > 0 } n ? n : e.Get("param1") is { Length: > 0 } a ? a : "未知程式").OrderByDescending(g => g.Count()).Take(5)
                .Select(g => $"{g.Key}（閃退／沒回應 {g.Count()} 次）");
            f.Add(new Finding(crashes.Count >= 20 ? Severity.Warning : Severity.Info, $"程式閃退或沒回應 {crashes.Count} 次",
                string.Join("\n", top),
                "單一程式常閃退多半是程式本身或它的外掛；很多不同程式都閃退，才要懷疑記憶體或系統檔。",
                ["更新或重裝常閃退的程式", "很多程式都閃退時：做系統檔檢查與記憶體檢測（本頁「工具」）"], "程式"));
        }
    }

    private static string DiskEventLabel(SysEvent e) => (e.Provider.ToLowerInvariant(), e.Id) switch
    {
        ("disk", 7) => "磁碟有壞軌",
        ("disk", 11) => "控制器錯誤",
        ("disk", 51) => "分頁時發生錯誤",
        ("disk", 153) => "讀寫重試",
        ("ntfs", 55) or ("ntfs", 98) => "檔案系統損壞",
        ("ntfs", 137) => "檔案系統交易錯誤",
        (_, 129) => "儲存控制器重設",
        _ => $"{e.Provider} {e.Id}",
    };

    private static void AddSystemFindings(List<Finding> f, Snapshot s, List<Episode> episodes)
    {
        bool crashes = episodes.Any(e => e.Kind is EpisodeKind.BlueScreen or EpisodeKind.HardwareError or EpisodeKind.Freeze or EpisodeKind.PowerLoss);
        if (s.InsiderBuild)
            f.Add(new Finding(crashes ? Severity.Warning : Severity.Info, "你用的是 Windows 測試版（Insider）",
                $"組建：{s.BuildLab}",
                "測試版的系統、虛擬化層與驅動還在開發中，比正式版容易藍屏；當機時很難分清楚是硬體還是測試版的問題。",
                [
                    "設定 → Windows Update → Windows 測試人員計畫 →「停止取得預覽組建」",
                    "Dev／Canary 通道通常不能直接退回正式版，需要備份後用微軟官方的安裝媒體重新安裝正式版",
                    "排查硬體問題時，最好先在正式版上確認還會不會當機",
                ], "系統"));

        bool hypervisor = episodes.Any(e => e.BugCheck == 0x20001);
        if (hypervisor)
            f.Add(new Finding(Severity.Info, "藍屏代碼 HYPERVISOR_ERROR 是什麼",
                "Windows 11 預設開著「記憶體完整性」等虛擬化安全功能，所以處理器發生無法處理的硬體錯誤時，常常由虛擬化層先停機，代碼就變成 HYPERVISOR_ERROR（0x20001），而不是 WHEA_UNCORRECTABLE_ERROR。",
                "它本身不是原因，真正的問題要看同時出現的 WHEA 硬體錯誤；Hyper-V、WSL、Android 模擬器、虛擬機軟體也可能觸發。",
                [
                    "先處理上面「硬體錯誤」的項目（還原超頻、更新 BIOS）",
                    "暫時關閉「記憶體完整性」測試：Windows 安全性 → 裝置安全性 → 核心隔離。關掉後若改成 0x124 藍屏，就確定是硬體不穩；問題解決後記得打開",
                    "有裝 VirtualBox、VMware、BlueStacks 等虛擬化軟體的話，先更新或移除再觀察",
                ], "當機與重開機"));
    }

    private static void AddHardwareFindings(List<Finding> f, Snapshot s)
    {
        foreach (var d in s.Disks)
        {
            bool unhealthy = d.Health is { Length: > 0 } h && !h.Equals("Healthy", StringComparison.OrdinalIgnoreCase) && h != "良好";
            if (unhealthy)
                f.Add(new Finding(Severity.Critical, $"硬碟狀態異常：{d.Name}", $"Windows 回報健康狀態：{HealthLabel(d.Health)}（{d.Status}）",
                    "硬碟本身回報有問題，隨時可能故障。", ["立刻備份重要資料", "準備更換這顆硬碟", "SSD 可以先到品牌官網更新韌體"], "硬碟"));
            if (d.WearPercent is >= 80)
                f.Add(new Finding(d.WearPercent >= 95 ? Severity.Critical : Severity.Warning, $"SSD 壽命用掉 {d.WearPercent}%：{d.Name}",
                    $"已通電 {d.PowerOnHours?.ToString() ?? "?"} 小時", "SSD 的寫入次數有上限，快用完時容易出錯。", ["備份資料", "規劃更換新的 SSD"], "硬碟"));
            if (d.TemperatureC is >= 65)
                f.Add(new Finding(Severity.Warning, $"硬碟溫度偏高：{d.Name} {d.TemperatureC}°C", "",
                    "SSD 長時間超過 70°C 會降速，太熱也可能出錯。", ["M.2 SSD 加裝散熱片", "改善機殼通風"], "硬碟"));
            if (d.ReadErrors is > 0 || d.WriteErrors is > 0)
                f.Add(new Finding(Severity.Warning, $"硬碟有無法修正的讀寫錯誤：{d.Name}", $"讀取 {d.ReadErrors ?? 0} 次、寫入 {d.WriteErrors ?? 0} 次",
                    "硬碟回報過讀寫失敗。", BugChecks.Advice(BugChecks.Kind.Storage), "硬碟"));
        }

        foreach (var v in s.Volumes.Where(v => v.SizeGb > 20 && v.FreeGb / v.SizeGb < 0.08))
            f.Add(new Finding(v.Letter.StartsWith("C", StringComparison.OrdinalIgnoreCase) ? Severity.Warning : Severity.Info,
                $"{v.Letter} 空間快滿了：剩 {v.FreeGb:0.#} GB", $"總共 {v.SizeGb:0} GB",
                "系統碟太滿會讓更新失敗、無法寫下當機紀錄，甚至變慢卡頓。", ["用天幕島的「洗髓」清理快取與大檔案"], "硬碟"));

        foreach (var d in s.Devices.Where(d => d.ErrorCode != 0 && d.ErrorCode != 22))
            f.Add(new Finding(d.ErrorCode is 43 or 10 ? Severity.Warning : Severity.Info, $"裝置有問題：{d.Name}",
                $"類別：{d.Class}　錯誤代碼 {d.ErrorCode}：{DeviceError(d.ErrorCode)}",
                "裝置的驅動沒裝好或裝置回報錯誤；有問題的驅動也可能造成當機。",
                d.ErrorCode == 28
                    ? ["到電腦或主機板品牌官網下載這個裝置的驅動", "或在裝置管理員對它按右鍵 →「更新驅動程式」"]
                    : ["裝置管理員對它按右鍵 →「解除安裝裝置」後重新開機，讓 Windows 重新安裝", "外接裝置換一個 USB 孔或換線試試", "到品牌官網下載最新驅動"],
                "裝置"));

        foreach (var g in s.Gpus.Where(g => g.DriverDate is { } dd && (s.TakenAt - dd).TotalDays > 540))
            f.Add(new Finding(Severity.Info, $"顯示卡驅動很舊：{g.Name}", $"驅動版本 {g.Driver}，日期 {g.DriverDate:yyyy/M/d}",
                "舊驅動常有已修正的當機問題。", ["到 NVIDIA／AMD／Intel 官網下載最新驅動"], "顯示卡"));

        foreach (var b in s.Batteries.Where(b => b.WearPercent >= 40))
            f.Add(new Finding(b.WearPercent >= 60 ? Severity.Warning : Severity.Info, $"電池老化：剩原本容量的 {100 - b.WearPercent:0}%",
                $"設計容量 {b.DesignMWh / 1000.0:0.#} Wh，現在充飽只有 {b.FullMWh / 1000.0:0.#} Wh",
                "電池老化後，拔掉電源時容易突然沒電關機。", ["盡量插著電使用", "考慮更換電池"], "電池"));

        if (s.ThermalC.Count > 0 && s.ThermalC.Max() >= 90)
            f.Add(new Finding(Severity.Warning, $"溫度偏高：{s.ThermalC.Max():0}°C", "主機板回報的溫度感測器讀數。",
                "溫度太高時處理器會降速，嚴重時直接斷電保護。", ["清灰塵、確認風扇正常", "筆電墊高、不要放在軟的表面上"], "溫度與效能"));

        if (s.BiosDate is { } bd && (s.TakenAt - bd).TotalDays > 365 * 4)
            f.Add(new Finding(Severity.Info, "BIOS 很久沒更新", $"版本 {s.Bios}，日期 {bd:yyyy/M/d}",
                "新版 BIOS 常修正穩定性與相容性問題。", ["到主機板或筆電品牌官網，依型號下載最新 BIOS，照官方步驟更新（更新時不要斷電）"], "硬體"));
    }

    private static void AddSecurityFindings(List<Finding> f, Snapshot s)
    {
        if (s.AntivirusOn == false || s.RealtimeOn == false)
            f.Add(new Finding(Severity.Warning, "Windows 防毒沒有開啟即時保護", "",
                "沒有即時保護時，惡意程式可能在背景執行。（如果你裝了其他防毒軟體，這是正常的）",
                ["Windows 安全性 → 病毒與威脅防護 → 開啟即時保護"], "安全"));
        if (s.SignatureAgeDays is > 7)
            f.Add(new Finding(Severity.Info, $"病毒碼 {s.SignatureAgeDays} 天沒有更新", "", "病毒碼太舊會認不出新的惡意程式。", ["Windows 安全性 → 病毒與威脅防護 → 檢查更新"], "安全"));
        if (s.Threats.Count > 0)
            f.Add(new Finding(Severity.Warning, $"防毒曾經抓到 {s.Threats.Count} 個威脅",
                string.Join("\n", s.Threats.OrderByDescending(t => t.Time).Take(6).Select(t => $"· {t.Time:M/d HH:mm} {t.Threat}{(t.Path.Length > 0 ? "（" + t.Path + "）" : "")}")),
                "大多已被 Windows 安全性處理，但值得確認來源。",
                ["Windows 安全性 → 病毒與威脅防護 → 保護歷程記錄，確認都已隔離或移除", "做一次完整掃描（本頁「工具」→「病毒掃描」）", "想想這些檔案是從哪裡下載的，之後避開"], "安全"));
    }

    public static string HealthLabel(string h) => h switch
    {
        "Healthy" => "良好",
        "Warning" => "警告",
        "Unhealthy" => "異常",
        _ => h,
    };

    public static string DeviceError(int code) => code switch
    {
        1 => "裝置設定不正確",
        3 => "驅動可能損壞，或記憶體不足",
        10 => "裝置無法啟動",
        12 => "找不到足夠的資源",
        14 => "需要重新開機",
        18 => "需要重新安裝驅動",
        19 => "登錄設定損壞",
        21 => "正在移除裝置",
        22 => "裝置已被停用",
        24 => "裝置不存在或沒有運作",
        28 => "沒有安裝驅動程式",
        29 => "韌體沒有提供資源而停用",
        31 => "驅動無法載入",
        37 => "驅動初始化失敗",
        39 => "驅動損壞或遺失",
        43 => "裝置回報了問題，已被 Windows 停止",
        45 => "裝置目前沒有連接",
        48 => "驅動與 Windows 不相容，已被封鎖",
        52 => "驅動沒有數位簽章",
        _ => "裝置有問題",
    };

    private static string Shorten(string s) => s.Length > 200 ? s[..200] + "…" : s;
}
