namespace TianMu.Modules.Neishi.Engine;

public enum Severity { Critical, Warning, Info, Good }

/// <summary>一項檢查結果：發生什麼事、可能原因、怎麼處理。</summary>
public sealed record Finding(Severity Severity, string Title, string Detail, string Cause, IReadOnlyList<string> Steps, string Category)
{
    public static string Label(Severity s) => s switch
    {
        Severity.Critical => "嚴重",
        Severity.Warning => "注意",
        Severity.Info => "參考",
        _ => "正常",
    };
}

/// <summary>一筆 Windows 事件（只留判斷需要的欄位）。</summary>
/// <param name="Level">1 重大、2 錯誤、3 警告、4 資訊（0 表示未知，當成錯誤看待）。</param>
public sealed record SysEvent(DateTime Time, string Provider, int Id, string Log, IReadOnlyDictionary<string, string> Data, string Message = "", int Level = 0)
{
    public string Get(string name) => Data.TryGetValue(name, out var v) ? v : "";

    /// <summary>錯誤或警告等級（資訊類的不算問題）。</summary>
    public bool IsProblem => Level is 0 or 1 or 2 or 3;

    public bool Is(string providerContains, params int[] ids) =>
        Provider.Contains(providerContains, StringComparison.OrdinalIgnoreCase) && ids.Contains(Id);
}

/// <summary>當機傾印檔（藍屏時 Windows 寫下的紀錄）。</summary>
public sealed record CrashDump(string Path, DateTime Time, uint BugCheck, ulong[] Parameters);

public sealed record DiskHealth(string Name, string Media, string Bus, double SizeGb, string Health, string Status,
    int? TemperatureC = null, int? WearPercent = null, long? ReadErrors = null, long? WriteErrors = null, long? PowerOnHours = null);

/// <summary>最近的變更：新裝的程式、Windows 更新、新的服務或驅動。</summary>
public sealed record Change(DateTime Time, string Kind, string Name, string Detail, int Count = 1);

/// <summary>開機會自動執行的程式。</summary>
public sealed record StartupItem(string Name, string Command, string Where);

public sealed record MemoryStick(string Slot, double SizeGb, int SpeedMhz, string Maker, string Part);

public sealed record Gpu(string Name, string Driver, DateTime? DriverDate, double MemoryGb);

public sealed record Battery(string Name, int DesignMWh, int FullMWh, int ChargePercent)
{
    public double WearPercent => DesignMWh > 0 ? Math.Clamp(100.0 - FullMWh * 100.0 / DesignMWh, 0, 100) : 0;
}

public sealed record Device(string Name, string Class, string Status, int ErrorCode, string Manufacturer, string Id);

public sealed record Volume(string Letter, string Label, double SizeGb, double FreeGb, string FileSystem);

/// <summary>一次檢測抓到的所有資料（給規則判斷，也給畫面顯示）。</summary>
public sealed class Snapshot
{
    public DateTime TakenAt { get; set; } = DateTime.Now;
    public string Computer { get; set; } = "";
    public string Os { get; set; } = "";
    public DateTime? LastBoot { get; set; }
    public string Board { get; set; } = "";
    public string Bios { get; set; } = "";
    public DateTime? BiosDate { get; set; }
    public string Cpu { get; set; } = "";
    public int Cores { get; set; }
    public int Threads { get; set; }
    public int CpuMaxMhz { get; set; }
    public int CpuLoad { get; set; }
    public double MemoryTotalGb { get; set; }
    public double MemoryFreeGb { get; set; }
    public List<MemoryStick> Memory { get; } = [];
    public List<Gpu> Gpus { get; } = [];
    public List<DiskHealth> Disks { get; } = [];
    public List<Volume> Volumes { get; } = [];
    public List<Battery> Batteries { get; } = [];
    public List<Device> Devices { get; } = [];
    public List<double> ThermalC { get; } = [];
    public List<SysEvent> Events { get; } = [];

    /// <summary>最近 30 天新裝的程式（從「已安裝的應用程式」清單讀的）。</summary>
    public List<Change> Installs { get; } = [];
    public List<StartupItem> Startup { get; } = [];

    /// <summary>事件紀錄有沒有讀到（讀不到就不能說「沒有發現問題」）。</summary>
    public bool EventsRead { get; set; } = true;

    /// <summary>是不是 Windows 測試版（Insider）。</summary>
    public bool InsiderBuild { get; set; }
    public string BuildLab { get; set; } = "";
    public List<CrashDump> Dumps { get; } = [];

    /// <summary>防毒狀態：null 表示讀不到。</summary>
    public bool? AntivirusOn { get; set; }
    public bool? RealtimeOn { get; set; }
    public int? SignatureAgeDays { get; set; }
    public List<(DateTime Time, string Threat, string Path)> Threats { get; } = [];

    /// <summary>沒讀到的項目與原因（例如需要系統管理員權限）。</summary>
    public List<string> Gaps { get; } = [];
    public bool Elevated { get; set; }
}
