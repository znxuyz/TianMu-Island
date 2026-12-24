using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using System.Xml.Linq;
using TianMu.Modules.Neishi.Engine;

namespace TianMu.Modules.Neishi.Probe;

/// <summary>
/// 收集檢測資料：硬體（WMI）、事件紀錄、當機傾印檔、防毒狀態。
/// 讀不到的項目（多半要系統管理員權限）記在 <see cref="Snapshot.Gaps"/>，不讓整個檢測失敗。
/// </summary>
internal static class Collector
{
    public static Snapshot Collect(IProgress<string>? progress = null, AdminData? admin = null)
    {
        var s = new Snapshot { Computer = Environment.MachineName };
        try { s.Elevated = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); } catch (Exception) { }

        progress?.Report("讀取系統與處理器…");
        Try(s, "系統資訊", () =>
        {
            foreach (var o in Query("SELECT Caption, Version, BuildNumber, LastBootUpTime, TotalVisibleMemorySize, FreePhysicalMemory FROM Win32_OperatingSystem"))
            {
                s.Os = $"{Str(o, "Caption")}（版本 {Str(o, "Version")}）";
                s.LastBoot = Date(o, "LastBootUpTime");
                s.MemoryTotalGb = Num(o, "TotalVisibleMemorySize") / 1024 / 1024;
                s.MemoryFreeGb = Num(o, "FreePhysicalMemory") / 1024 / 1024;
            }
            foreach (var o in Query("SELECT Manufacturer, Model FROM Win32_ComputerSystem")) s.Computer = $"{Str(o, "Manufacturer")} {Str(o, "Model")}".Trim();
            foreach (var o in Query("SELECT Manufacturer, Product FROM Win32_BaseBoard")) s.Board = $"{Str(o, "Manufacturer")} {Str(o, "Product")}".Trim();
            foreach (var o in Query("SELECT SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS")) { s.Bios = Str(o, "SMBIOSBIOSVersion"); s.BiosDate = Date(o, "ReleaseDate"); }
        });
        Try(s, "Windows 版本", () =>
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            s.BuildLab = key?.GetValue("BuildLabEx") as string ?? key?.GetValue("BuildLab") as string ?? "";
            // 新的測試版組建標籤不一定帶 prerelease，再看有沒有加入 Insider 計畫的設定
            using var selfHost = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\WindowsSelfHost\Applicability");
            s.InsiderBuild = IsInsider(s.BuildLab) || IsInsiderEnrolled(selfHost?.GetValue("BranchName") as string, selfHost?.GetValue("EnablePreviewBuilds"));
        }, quiet: true);
        Try(s, "處理器", () =>
        {
            foreach (var o in Query("SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, LoadPercentage FROM Win32_Processor"))
            {
                s.Cpu = Str(o, "Name").Trim();
                s.Cores += (int)Num(o, "NumberOfCores");
                s.Threads += (int)Num(o, "NumberOfLogicalProcessors");
                s.CpuMaxMhz = (int)Num(o, "MaxClockSpeed");
                s.CpuLoad = (int)Num(o, "LoadPercentage");
            }
        });
        Try(s, "記憶體", () =>
        {
            foreach (var o in Query("SELECT BankLabel, DeviceLocator, Capacity, ConfiguredClockSpeed, Speed, Manufacturer, PartNumber FROM Win32_PhysicalMemory"))
                s.Memory.Add(new MemoryStick(SlotName(Str(o, "BankLabel"), Str(o, "DeviceLocator")), Num(o, "Capacity") / 1024 / 1024 / 1024,
                    (int)(Num(o, "ConfiguredClockSpeed") is > 0 and var c ? c : Num(o, "Speed")), Str(o, "Manufacturer").Trim(), Str(o, "PartNumber").Trim()));
        });
        Try(s, "顯示卡", () =>
        {
            foreach (var o in Query("SELECT Name, DriverVersion, DriverDate, AdapterRAM FROM Win32_VideoController"))
                s.Gpus.Add(new Gpu(Str(o, "Name"), Str(o, "DriverVersion"), Date(o, "DriverDate"), Num(o, "AdapterRAM") / 1024 / 1024 / 1024));
        });

        progress?.Report("檢查硬碟健康…");
        Try(s, "硬碟健康", () =>
        {
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
            var counters = new Dictionary<string, ManagementBaseObject>();
            try
            {
                foreach (var c in Query("SELECT DeviceId, Temperature, Wear, ReadErrorsUncorrected, WriteErrorsUncorrected, PowerOnHours FROM MSFT_StorageReliabilityCounter", scope))
                    counters[Str(c, "DeviceId")] = c;
            }
            catch (Exception) { /* 需要系統管理員權限 */ }
            foreach (var o in Query("SELECT DeviceId, FriendlyName, MediaType, BusType, HealthStatus, OperationalStatus, Size FROM MSFT_PhysicalDisk", scope))
            {
                string name = Str(o, "FriendlyName");
                var c = counters.GetValueOrDefault(Str(o, "DeviceId"));
                var a = admin?.Disks.FirstOrDefault(d => d.Name == name);
                s.Disks.Add(new DiskHealth(name, MediaLabel((int)Num(o, "MediaType")), BusLabel((int)Num(o, "BusType")), Num(o, "Size") / 1e9,
                    // USB 外接盒讀不到溫度時回報 0，當作沒有讀數
                    HealthName((int)Num(o, "HealthStatus")), OperationalLabel(o["OperationalStatus"]),
                    (NullInt(c, "Temperature") ?? a?.Temp) is int temp and > 0 ? temp : (int?)null, NullInt(c, "Wear") ?? a?.Wear, NullLong(c, "ReadErrorsUncorrected") ?? a?.ReadErr,
                    NullLong(c, "WriteErrorsUncorrected") ?? a?.WriteErr, NullLong(c, "PowerOnHours") ?? a?.Hours));
            }
            if (counters.Count == 0 && admin is null) s.Gaps.Add("硬碟溫度與 SSD 壽命：需要系統管理員權限（按「完整檢測」）");
        });
        Try(s, "磁碟空間", () =>
        {
            foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
                s.Volumes.Add(new Volume(d.Name.TrimEnd('\\'), d.VolumeLabel, d.TotalSize / 1e9, d.AvailableFreeSpace / 1e9, d.DriveFormat));
        });

        progress?.Report("檢查電池與溫度…");
        Try(s, "電池", () =>
        {
            var wmi = new ManagementScope(@"\\.\root\wmi");
            var design = Query("SELECT DesignedCapacity FROM BatteryStaticData", wmi).Select(o => (int)Num(o, "DesignedCapacity")).ToList();
            var full = Query("SELECT FullChargedCapacity FROM BatteryFullChargedCapacity", wmi).Select(o => (int)Num(o, "FullChargedCapacity")).ToList();
            var batteries = Query("SELECT Name, EstimatedChargeRemaining FROM Win32_Battery").ToList();
            for (int i = 0; i < batteries.Count; i++)
                s.Batteries.Add(new Battery(Str(batteries[i], "Name"), i < design.Count ? design[i] : 0, i < full.Count ? full[i] : 0, (int)Num(batteries[i], "EstimatedChargeRemaining")));
        }, quiet: true);
        Try(s, "溫度", () =>
        {
            foreach (var o in Query("SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature", new ManagementScope(@"\\.\root\wmi")))
                s.ThermalC.Add(Math.Round(Num(o, "CurrentTemperature") / 10 - 273.15, 1));
        }, quiet: true);
        if (s.ThermalC.Count == 0 && admin?.Thermal is { Count: > 0 } t) s.ThermalC.AddRange(t);

        progress?.Report("列出裝置…");
        Try(s, "裝置", () =>
        {
            foreach (var o in Query("SELECT Name, PNPClass, Status, ConfigManagerErrorCode, Manufacturer, PNPDeviceID FROM Win32_PnPEntity"))
                s.Devices.Add(new Device(Str(o, "Name"), Str(o, "PNPClass"), Str(o, "Status"), (int)Num(o, "ConfigManagerErrorCode"), Str(o, "Manufacturer"), Str(o, "PNPDeviceID")));
        });

        progress?.Report("列出最近安裝的程式與開機自動啟動…");
        Try(s, "已安裝的程式", () => ReadInstalls(s), quiet: true);
        Try(s, "開機自動啟動", () => ReadStartup(s), quiet: true);

        progress?.Report("讀取事件紀錄（最近 30 天）…");
        ReadEvents(s);

        progress?.Report("尋找當機傾印檔…");
        Try(s, "當機傾印檔", () => ReadDumps(s, admin), quiet: true);

        progress?.Report("檢查防毒狀態…");
        Try(s, "防毒狀態", () =>
        {
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Defender");
            foreach (var o in Query("SELECT AntivirusEnabled, RealTimeProtectionEnabled, AntivirusSignatureAge FROM MSFT_MpComputerStatus", scope))
            {
                s.AntivirusOn = o["AntivirusEnabled"] as bool?;
                s.RealtimeOn = o["RealTimeProtectionEnabled"] as bool?;
                s.SignatureAgeDays = (int)Num(o, "AntivirusSignatureAge");
            }
            var names = Query("SELECT ThreatID, ThreatName FROM MSFT_MpThreat", scope).ToDictionary(o => Str(o, "ThreatID"), o => Str(o, "ThreatName"));
            foreach (var o in Query("SELECT ThreatID, InitialDetectionTime, Resources FROM MSFT_MpThreatDetection", scope))
            {
                var when = o["InitialDetectionTime"] is string dt ? ManagementDateTimeConverter.ToDateTime(dt) : DateTime.MinValue;
                string path = o["Resources"] is string[] res && res.Length > 0 ? res[0].Split('_', 2).Last() : "";
                s.Threats.Add((when, names.GetValueOrDefault(Str(o, "ThreatID"), "未知威脅"), path));
            }
        }, quiet: true);

        return s;
    }

    // ═══════════════════════ 事件紀錄 ═══════════════════════

    private static readonly int[] SystemIds =
        [41, 6008, 1074, 1001, 12, 13, 6005, 6006, 1, 17, 18, 19, 20, 46, 47, 7, 11, 51, 153, 55, 98, 137, 129, 4101, 14, 37, 2004, 161, 1101, 1102, 1201, 1202,
         7045];   // 19 也是 Windows Update「安裝成功」；7045 是新裝了服務或驅動

    private static void ReadEvents(Snapshot s)
    {
        long ms = (long)Diagnosis.Window.TotalMilliseconds;
        int ok = 0, failed = 0;
        string? error = null;
        // Windows 的事件查詢一次能放的條件有上限（太多會回「指定的查詢無效」），所以分批查
        foreach (var query in Queries(SystemIds, ms).Select(q => ("System", q)).Append(("Application", Queries([1000, 1002], ms).Single())))
        {
            try { Read(s, query.Item1, query.Item2); ok++; }
            catch (Exception e) when (e is EventLogException or UnauthorizedAccessException or InvalidOperationException)
            {
                failed++;
                error ??= e.Message.Trim();
                Debug.WriteLine($"[內視] 事件查詢失敗：{query.Item2}\n{e}");
            }
        }
        s.EventsRead = ok > 0;
        if (failed > 0) s.Gaps.Add($"系統事件紀錄：有 {failed} 組查詢讀不到（{error}）");

        // 每次不正常關機前「最後一筆紀錄」的時間，用來推算當機大約幾點發生
        foreach (var boot in s.Events.Where(e => e.Is("Kernel-Power", 41) || e.Is("EventLog", 6008)).Select(e => e.Time).Distinct().ToList())
        {
            try
            {
                string iso = boot.AddMinutes(-1).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);
                var q = new EventLogQuery("System", PathType.LogName, $"*[System[TimeCreated[@SystemTime < '{iso}']]]") { ReverseDirection = true };
                using var reader = new EventLogReader(q);
                using var last = reader.ReadEvent();
                if (last?.TimeCreated is { } t) s.Events.Add(new SysEvent(t, "LastSeen", 0, "System", new Dictionary<string, string>()));
            }
            catch (Exception e) when (e is EventLogException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>測試版的組建標籤帶有 prerelease（例如「26300.1000.amd64fre.ge_prerelease.…」）。</summary>
    public static bool IsInsider(string buildLab) => buildLab.Contains("prerelease", StringComparison.OrdinalIgnoreCase);

    /// <summary>有加入 Insider 計畫：登錄裡有測試通道名稱，或打開了預覽組建。</summary>
    public static bool IsInsiderEnrolled(string? branchName, object? enablePreviewBuilds) =>
        !string.IsNullOrWhiteSpace(branchName) || (enablePreviewBuilds is int v && v is 1 or 2);

    /// <summary>記憶體插槽名稱：兩支都叫「DIMM 1」時（分在 A、B 通道），把通道也帶上才分得出來。</summary>
    public static string SlotName(string bankLabel, string deviceLocator)
    {
        bankLabel = bankLabel.Trim(); deviceLocator = deviceLocator.Trim();
        if (bankLabel.Length == 0 || deviceLocator.Contains(bankLabel, StringComparison.OrdinalIgnoreCase)) return deviceLocator;
        if (deviceLocator.Length == 0 || bankLabel.Contains(deviceLocator, StringComparison.OrdinalIgnoreCase)) return bankLabel;
        return $"{bankLabel} {deviceLocator}";
    }

    /// <summary>把事件代碼分成一批批的查詢（每批最多 <paramref name="perQuery"/> 個，純邏輯，方便測試）。</summary>
    public static IEnumerable<string> Queries(IReadOnlyList<int> ids, long withinMs, int perQuery = 10)
    {
        for (int i = 0; i < ids.Count; i += perQuery)
        {
            string part = string.Join(" or ", ids.Skip(i).Take(perQuery).Select(id => $"EventID={id}"));
            yield return $"*[System[({part}) and TimeCreated[timediff(@SystemTime) <= {withinMs}]]]";
        }
    }

    private static void Read(Snapshot s, string log, string xpath)
    {
        var q = new EventLogQuery(log, PathType.LogName, xpath);
        using var reader = new EventLogReader(q);
        int wheaMessages = 0;   // 事件欄位裡沒有核心編號時，改從說明文字找（最多讀 300 筆，免得太慢）
        for (EventRecord? r = reader.ReadEvent(); r is not null; r = reader.ReadEvent())
        {
            using (r)
            {
                if (r.TimeCreated is not { } time) continue;
                string provider = r.ProviderName ?? "";
                var data = ParseData(r.ToXml());
                string message = "";
                bool wheaNoCore = provider.Contains("WHEA-Logger", StringComparison.OrdinalIgnoreCase)
                                  && !data.Keys.Any(k => k.Contains("apic", StringComparison.OrdinalIgnoreCase)) && wheaMessages++ < 300;
                if (wheaNoCore || provider.Contains("Resource-Exhaustion", StringComparison.OrdinalIgnoreCase) || provider.Contains("MemoryDiagnostics", StringComparison.OrdinalIgnoreCase))
                {
                    try { message = r.FormatDescription() ?? ""; } catch (Exception) { }
                }
                s.Events.Add(new SysEvent(time, provider, r.Id, log, data, message, r.Level ?? 0));
            }
        }
    }

    /// <summary>把事件的 EventData 轉成「名稱 → 值」；沒有名稱的依序叫 param1、param2⋯（純邏輯，方便測試）。</summary>
    public static Dictionary<string, string> ParseData(string xml)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var doc = XDocument.Parse(xml);
            int i = 0;
            foreach (var d in doc.Descendants().Where(x => x.Name.LocalName == "Data"))
            {
                i++;
                string name = d.Attribute("Name")?.Value is { Length: > 0 } n ? n : $"param{i}";
                dict[name] = d.Value;
            }
        }
        catch (System.Xml.XmlException) { }
        return dict;
    }

    // ═══════════════════════ 傾印檔 ═══════════════════════

    private static void ReadDumps(Snapshot s, AdminData? admin)
    {
        if (admin is not null)
        {
            foreach (var d in admin.Dumps)
                if (DumpHeader.Parse(Convert.FromBase64String(d.Head)) is { } h)
                    s.Dumps.Add(new CrashDump(d.Path, d.Time, h.Code, h.Parameters));
            return;
        }
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Minidump");
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*.dmp"))
            {
                var buf = new byte[256];
                using (var fs = File.OpenRead(f)) _ = fs.Read(buf, 0, buf.Length);
                if (DumpHeader.Parse(buf) is { } h) s.Dumps.Add(new CrashDump(f, File.GetLastWriteTime(f), h.Code, h.Parameters));
            }
        }
        catch (UnauthorizedAccessException) { s.Gaps.Add("當機傾印檔：需要系統管理員權限（按「完整檢測」）"); }
        catch (DirectoryNotFoundException) { }
    }

    // ═══════════════════════ 最近的變更 ═══════════════════════

    private static void ReadInstalls(Snapshot s)
    {
        var since = s.TakenAt - Diagnosis.Window;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        (Microsoft.Win32.RegistryKey Root, string Path)[] places =
        [
            (Microsoft.Win32.Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Microsoft.Win32.Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Microsoft.Win32.Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
        ];
        foreach (var (root, path) in places)
        {
            using var key = root.OpenSubKey(path);
            if (key is null) continue;
            foreach (var sub in key.GetSubKeyNames())
            {
                using var app = key.OpenSubKey(sub);
                if (app?.GetValue("DisplayName") is not string name || name.Trim().Length == 0) continue;
                if (ParseInstallDate(app.GetValue("InstallDate") as string) is not { } date || date < since.Date) continue;
                if (!seen.Add(name)) continue;
                string version = app.GetValue("DisplayVersion") as string ?? "";
                string publisher = app.GetValue("Publisher") as string ?? "";
                s.Installs.Add(new Change(date, "安裝的程式", name.Trim(), string.Join("，", new[] { version, publisher }.Where(x => x.Length > 0))));
            }
        }
    }

    /// <summary>登錄裡的安裝日期是「yyyyMMdd」（純邏輯，方便測試）。</summary>
    public static DateTime? ParseInstallDate(string? text) =>
        DateTime.TryParseExact(text?.Trim(), "yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : null;

    private static void ReadStartup(Snapshot s)
    {
        (Microsoft.Win32.RegistryKey Root, string Path, string Where)[] runs =
        [
            (Microsoft.Win32.Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", "目前使用者"),
            (Microsoft.Win32.Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", "所有使用者"),
            (Microsoft.Win32.Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "所有使用者"),
        ];
        foreach (var (root, path, where) in runs)
        {
            using var key = root.OpenSubKey(path);
            if (key is null) continue;
            foreach (var name in key.GetValueNames())
                if (key.GetValue(name) is string cmd && cmd.Trim().Length > 0 && !DisabledInTaskManager(root, "Run", name) && !DisabledInTaskManager(root, "Run32", name))
                    s.Startup.Add(new StartupItem(name, cmd.Trim(), where));
        }
        foreach (var (folder, where) in new[] { (Environment.SpecialFolder.Startup, "啟動資料夾"), (Environment.SpecialFolder.CommonStartup, "啟動資料夾（所有使用者）") })
        {
            string dir = Environment.GetFolderPath(folder);
            if (dir.Length == 0 || !Directory.Exists(dir)) continue;
            var root = folder == Environment.SpecialFolder.Startup ? Microsoft.Win32.Registry.CurrentUser : Microsoft.Win32.Registry.LocalMachine;
            foreach (var file in Directory.EnumerateFiles(dir).Where(f => !f.EndsWith("desktop.ini", StringComparison.OrdinalIgnoreCase))
                         .Where(f => !DisabledInTaskManager(root, "StartupFolder", Path.GetFileName(f))))
                s.Startup.Add(new StartupItem(Path.GetFileNameWithoutExtension(file), file, where));
        }
    }

    /// <summary>在工作管理員「啟動應用程式」裡被停用的項目（第一個位元組是奇數）就不列。</summary>
    private static bool DisabledInTaskManager(Microsoft.Win32.RegistryKey root, string kind, string name)
    {
        using var key = root.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\{kind}");
        return key?.GetValue(name) is byte[] { Length: > 0 } b && (b[0] & 1) == 1;
    }

    // ═══════════════════════ 小工具 ═══════════════════════

    private static void Try(Snapshot s, string what, Action act, bool quiet = false)
    {
        try { act(); }
        catch (Exception e) when (e is ManagementException or UnauthorizedAccessException or EventLogException or COMException or IOException or InvalidOperationException)
        {
            if (!quiet) s.Gaps.Add($"{what}：讀不到（{e.Message.Trim()}）");
            Debug.WriteLine($"[內視] {what}：{e}");
        }
    }

    private static IEnumerable<ManagementBaseObject> Query(string wql, ManagementScope? scope = null)
    {
        using var searcher = scope is null ? new ManagementObjectSearcher(wql) : new ManagementObjectSearcher(scope, new ObjectQuery(wql));
        return searcher.Get().Cast<ManagementBaseObject>().ToList();
    }

    private static string Str(ManagementBaseObject? o, string p) => o?[p]?.ToString() ?? "";

    private static double Num(ManagementBaseObject? o, string p)
    {
        try { return o?[p] is { } v ? Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture) : 0; }
        catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException) { return 0; }
    }

    private static int? NullInt(ManagementBaseObject? o, string p) => o?[p] is { } v ? Convert.ToInt32(v, System.Globalization.CultureInfo.InvariantCulture) : null;
    private static long? NullLong(ManagementBaseObject? o, string p) => o?[p] is { } v ? Convert.ToInt64(v, System.Globalization.CultureInfo.InvariantCulture) : null;

    private static DateTime? Date(ManagementBaseObject o, string p)
    {
        try { return o[p] is string s && s.Length >= 14 ? ManagementDateTimeConverter.ToDateTime(s) : null; }
        catch (Exception) { return null; }
    }

    public static string MediaLabel(int m) => m switch { 3 => "傳統硬碟（HDD）", 4 => "固態硬碟（SSD）", 5 => "SCM", _ => "未知" };
    public static string BusLabel(int b) => b switch { 7 => "USB", 11 => "SATA", 17 => "NVMe", 8 => "RAID", 3 => "ATA", 10 => "SAS", 12 => "SD", 13 => "MMC", _ => "其他" };
    public static string HealthName(int h) => h switch { 0 => "Healthy", 1 => "Warning", 2 => "Unhealthy", _ => "Unknown" };

    private static string OperationalLabel(object? v)
    {
        if (v is not ushort[] arr || arr.Length == 0) return "";
        return string.Join("、", arr.Select(x => x switch
        {
            2 => "正常", 3 => "降級", 5 => "預測即將故障", 6 => "錯誤", 7 => "無法復原的錯誤", 10 => "已停止", 0xD00D => "閒置",
            0xD010 => "正在維護", 0xD012 => "韌體需要更新", _ => x.ToString(System.Globalization.CultureInfo.InvariantCulture),
        }));
    }
}

/// <summary>以系統管理員身分讀到的資料（硬碟計數器、傾印檔、溫度）。</summary>
internal sealed class AdminData
{
    public sealed record DiskCounter(string Name, int? Temp, int? Wear, long? ReadErr, long? WriteErr, long? Hours);
    public sealed record Dump(string Path, DateTime Time, string Head);

    public List<DiskCounter> Disks { get; set; } = [];
    public List<Dump> Dumps { get; set; } = [];
    public List<double> Thermal { get; set; } = [];

    private const string Script = """
        $ErrorActionPreference = 'SilentlyContinue'
        $r = [ordered]@{}
        $r.Disks = @(Get-PhysicalDisk | ForEach-Object {
          $c = $_ | Get-StorageReliabilityCounter
          [pscustomobject]@{ Name = $_.FriendlyName; Temp = $c.Temperature; Wear = $c.Wear; ReadErr = $c.ReadErrorsUncorrected; WriteErr = $c.WriteErrorsUncorrected; Hours = $c.PowerOnHours }
        })
        $files = @(Get-ChildItem "$env:SystemRoot\Minidump" -Filter *.dmp) + @(Get-Item "$env:SystemRoot\MEMORY.DMP")
        $r.Dumps = @($files | Where-Object { $_ } | ForEach-Object {
          $b = New-Object byte[] 256; $fs = [IO.File]::OpenRead($_.FullName); [void]$fs.Read($b, 0, 256); $fs.Close()
          [pscustomobject]@{ Path = $_.FullName; Time = $_.LastWriteTime.ToString('o'); Head = [Convert]::ToBase64String($b) }
        })
        $r.Thermal = @(Get-CimInstance -Namespace root/wmi -ClassName MSAcpi_ThermalZoneTemperature | ForEach-Object { [math]::Round($_.CurrentTemperature / 10 - 273.15, 1) })
        $r | ConvertTo-Json -Depth 4 | Set-Content -Encoding UTF8 -Path '__OUT__'
        """;

    /// <summary>跳出 UAC 詢問，以系統管理員身分讀一次；你按「否」就回傳 null。</summary>
    public static async Task<AdminData?> ReadElevatedAsync()
    {
        string output = Path.Combine(Path.GetTempPath(), $"tianmu-neishi-{Guid.NewGuid():N}.json");
        string script = Script.Replace("__OUT__", output.Replace("'", "''"));
        var psi = new ProcessStartInfo("powershell.exe",
            "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand " + Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script)))
        { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        try
        {
            using var p = Process.Start(psi);
            if (p is null) return null;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            await p.WaitForExitAsync(cts.Token);
            if (!File.Exists(output)) return null;
            return Parse(await File.ReadAllTextAsync(output));
        }
        catch (System.ComponentModel.Win32Exception) { return null; }   // 按了「否」
        catch (OperationCanceledException) { return null; }
        finally { try { File.Delete(output); } catch (Exception) { } }
    }

    public static AdminData? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json.TrimStart('\uFEFF'));
            var root = doc.RootElement;
            var data = new AdminData();
            foreach (var d in Array(root, "Disks"))
                data.Disks.Add(new DiskCounter(S(d, "Name"), I(d, "Temp"), I(d, "Wear"), L(d, "ReadErr"), L(d, "WriteErr"), L(d, "Hours")));
            foreach (var d in Array(root, "Dumps"))
                if (DateTime.TryParse(S(d, "Time"), null, System.Globalization.DateTimeStyles.RoundtripKind, out var t))
                    data.Dumps.Add(new Dump(S(d, "Path"), t.ToLocalTime(), S(d, "Head")));
            foreach (var t in Array(root, "Thermal")) if (t.ValueKind == JsonValueKind.Number) data.Thermal.Add(t.GetDouble());
            return data;
        }
        catch (JsonException) { return null; }
    }

    // PowerShell 只有一筆時不會包成陣列
    private static IEnumerable<JsonElement> Array(JsonElement root, string name) =>
        !root.TryGetProperty(name, out var v) ? [] : v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().ToList() : v.ValueKind == JsonValueKind.Object ? [v] : [];

    private static string S(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    private static int? I(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;
    private static long? L(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : null;
}
