namespace TianMu.Modules.Neishi.Engine;

/// <summary>藍屏代碼對照：名稱、白話說明、最可能的原因類別與處理方式。</summary>
public static class BugChecks
{
    public enum Kind { Hardware, Memory, Storage, Driver, Graphics, Power, System, Unknown }

    public sealed record Info(string Name, string Meaning, Kind Kind);

    private static readonly Dictionary<uint, Info> Table = new()
    {
        [0x0A] = new("IRQL_NOT_LESS_OR_EQUAL", "驅動程式或記憶體存取了不該碰的位址", Kind.Driver),
        [0x1A] = new("MEMORY_MANAGEMENT", "記憶體管理出錯，常見於記憶體條不穩或超頻", Kind.Memory),
        [0x1E] = new("KMODE_EXCEPTION_NOT_HANDLED", "核心程式發生未處理的錯誤，多半是驅動程式", Kind.Driver),
        [0x24] = new("NTFS_FILE_SYSTEM", "NTFS 檔案系統出錯，可能是硬碟或檔案系統損壞", Kind.Storage),
        [0x3B] = new("SYSTEM_SERVICE_EXCEPTION", "系統服務發生錯誤，常見原因是驅動程式（顯示卡、防毒、虛擬化軟體）", Kind.Driver),
        [0x4E] = new("PFN_LIST_CORRUPT", "記憶體分頁清單損壞，常見於記憶體條故障或驅動程式", Kind.Memory),
        [0x50] = new("PAGE_FAULT_IN_NONPAGED_AREA", "存取了不存在的記憶體，常見於記憶體條或驅動程式", Kind.Memory),
        [0x7A] = new("KERNEL_DATA_INPAGE_ERROR", "從硬碟讀回記憶體的資料失敗，硬碟或線材可能有問題", Kind.Storage),
        [0x7E] = new("SYSTEM_THREAD_EXCEPTION_NOT_HANDLED", "系統執行緒發生未處理的錯誤，多半是驅動程式", Kind.Driver),
        [0x7F] = new("UNEXPECTED_KERNEL_MODE_TRAP", "處理器發生無法處理的例外，常見於硬體不穩（過熱、超頻、記憶體）", Kind.Hardware),
        [0x9F] = new("DRIVER_POWER_STATE_FAILURE", "裝置的驅動程式在睡眠或喚醒時沒有回應", Kind.Power),
        [0xA0] = new("INTERNAL_POWER_ERROR", "電源管理內部錯誤", Kind.Power),
        [0xC2] = new("BAD_POOL_CALLER", "驅動程式錯誤地使用記憶體", Kind.Driver),
        [0xC5] = new("DRIVER_CORRUPTED_EXPOOL", "驅動程式破壞了系統記憶體", Kind.Driver),
        [0xD1] = new("DRIVER_IRQL_NOT_LESS_OR_EQUAL", "驅動程式存取了錯誤的記憶體位址（網路卡、無線網卡、顯示卡驅動最常見）", Kind.Driver),
        [0xEF] = new("CRITICAL_PROCESS_DIED", "重要的系統程序意外結束，可能是系統檔損壞或硬碟問題", Kind.System),
        [0xF4] = new("CRITICAL_OBJECT_TERMINATION", "重要的系統程序被終止，常見於硬碟或線材故障", Kind.Storage),
        [0x101] = new("CLOCK_WATCHDOG_TIMEOUT", "處理器有核心沒有回應，常見於 CPU 超頻、電壓不足或過熱", Kind.Hardware),
        [0x109] = new("CRITICAL_STRUCTURE_CORRUPTION", "核心資料結構被改動，可能是記憶體故障或有問題的驅動程式", Kind.Memory),
        [0x116] = new("VIDEO_TDR_FAILURE", "顯示卡沒有回應且無法重新啟動", Kind.Graphics),
        [0x117] = new("VIDEO_TDR_TIMEOUT_DETECTED", "顯示卡沒有回應", Kind.Graphics),
        [0x119] = new("VIDEO_SCHEDULER_INTERNAL_ERROR", "顯示卡排程出錯", Kind.Graphics),
        [0x124] = new("WHEA_UNCORRECTABLE_ERROR", "硬體回報了無法修正的錯誤（CPU、記憶體、主機板、電源都有可能）", Kind.Hardware),
        [0x133] = new("DPC_WATCHDOG_VIOLATION", "驅動程式卡住太久，常見於 SSD 韌體、儲存裝置驅動或音效卡驅動", Kind.Storage),
        [0x139] = new("KERNEL_SECURITY_CHECK_FAILURE", "核心安全檢查失敗，多半是驅動程式或記憶體", Kind.Driver),
        [0x13A] = new("KERNEL_MODE_HEAP_CORRUPTION", "核心記憶體堆積損壞，多半是驅動程式", Kind.Driver),
        [0x154] = new("UNEXPECTED_STORE_EXCEPTION", "記憶體壓縮存放區出錯，常見於硬碟／SSD 問題", Kind.Storage),
        [0x20001] = new("HYPERVISOR_ERROR", "Windows 的虛擬化層（記憶體完整性、Hyper-V、WSL、模擬器都會用到）遇到致命錯誤；同時有大量 WHEA 硬體錯誤時，多半是處理器不穩", Kind.Hardware),
        [0x9C] = new("MACHINE_CHECK_EXCEPTION", "處理器偵測到硬體錯誤", Kind.Hardware),
        [0x19] = new("BAD_POOL_HEADER", "記憶體配置資訊損壞，多半是驅動程式", Kind.Driver),
        [0x3D] = new("INTERRUPT_EXCEPTION_NOT_HANDLED", "中斷處理出錯，多半是驅動程式", Kind.Driver),
        [0x1000007E] = new("SYSTEM_THREAD_EXCEPTION_NOT_HANDLED_M", "系統執行緒發生未處理的錯誤，多半是驅動程式", Kind.Driver),
        [0x1000008E] = new("KERNEL_MODE_EXCEPTION_NOT_HANDLED_M", "核心模式發生未處理的錯誤，多半是驅動程式或記憶體", Kind.Driver),
    };

    public static Info Describe(uint code) =>
        Table.TryGetValue(code, out var i) ? i : new Info($"0x{code:X}", "Windows 遇到無法繼續的錯誤", Kind.Unknown);

    /// <summary>依原因類別給的處理步驟。</summary>
    public static IReadOnlyList<string> Advice(Kind kind) => kind switch
    {
        Kind.Memory =>
        [
            "用 Windows 記憶體診斷檢查記憶體（本頁「工具」→「記憶體檢測」，會重新開機後檢測約 10–20 分鐘）",
            "如果有開 XMP/EXPO 或超頻，先到 BIOS 關掉，用預設頻率觀察幾天",
            "有兩條以上記憶體時，可以一次只插一條輪流測試，找出有問題的那條",
            "記憶體檢測有錯誤：送修或更換那條記憶體",
        ],
        Kind.Storage =>
        [
            "先備份重要資料",
            "看下方「硬碟健康」：狀態不是「良好」或壽命剩不多就要換硬碟",
            "到硬碟品牌官網更新 SSD 韌體（Samsung Magician、WD Dashboard、Crucial Storage Executive⋯）",
            "桌機：重新插拔或更換 SATA 線、換一個 SATA 插槽；M.2 SSD 確認有鎖緊",
            "執行磁碟檢查（本頁「工具」→「磁碟檢查」）",
        ],
        Kind.Driver =>
        [
            "更新顯示卡驅動（NVIDIA／AMD／Intel 官網），以及網路卡、無線網卡、音效卡驅動（主機板或筆電品牌官網）",
            "想想問題開始前裝了什麼：防毒、VPN、虛擬機、遊戲防作弊、RGB 燈控軟體都常見，先移除觀察",
            "執行系統檔檢查（本頁「工具」→「系統檔檢查」）",
            "若一直出現，把這份報告貼給問道，請它依藍屏代碼與參數幫你縮小範圍",
        ],
        Kind.Graphics =>
        [
            "用 DDU（Display Driver Uninstaller）在安全模式完整移除顯示卡驅動，再裝官網最新版",
            "顯示卡有超頻就先還原；檢查顯示卡溫度（滿載不應長時間超過 85°C），清灰塵、確認風扇有轉",
            "桌機：確認顯示卡的 PCIe 供電線插好、電源瓦數足夠",
        ],
        Kind.Power =>
        [
            "更新晶片組、網卡、藍牙、USB 裝置的驅動",
            "暫時關閉「快速啟動」（控制台 → 電源選項 → 選擇按電源按鈕時的行為）",
            "裝置管理員裡，把網卡、USB 根集線器的「允許電腦關閉這個裝置以節省電源」取消勾選",
        ],
        Kind.Hardware =>
        [
            "還原所有超頻：BIOS 載入預設值（Load Optimized Defaults）。AMD 處理器特別注意 PBO、Curve Optimizer（降壓）、主機板的「PBO Enhancement／AI 超頻」，以及記憶體的 EXPO／XMP",
            "更新 BIOS 到主機板官網的最新版（新版的 AGESA／微碼常修正處理器穩定性問題）",
            "用 HWiNFO（免費）看處理器溫度與「WHEA 錯誤」計數：預設值下溫度正常、錯誤還是一直增加，就是硬體本身的問題",
            "檢查散熱：清灰塵、確認風扇正常、散熱器鎖緊；桌機電源供應器老舊或瓦數不足也會這樣",
            "全部恢復預設、更新 BIOS 後還是發生：處理器（或主機板）在保固內送修更換",
        ],
        Kind.System =>
        [
            "執行系統檔檢查（本頁「工具」→「系統檔檢查」：SFC 與 DISM）",
            "最近有更新 Windows 或驅動後才發生，可以到「設定 → Windows Update → 更新記錄」解除安裝最近的更新",
            "有用虛擬機、WSL、Android 模擬器的話，先更新它們",
        ],
        _ =>
        [
            "執行系統檔檢查與記憶體檢測（本頁「工具」）",
            "更新顯示卡、晶片組驅動與 BIOS",
            "把這份報告貼給問道，請它依藍屏代碼協助判斷",
        ],
    };

    public static string KindLabel(Kind k) => k switch
    {
        Kind.Hardware => "硬體不穩",
        Kind.Memory => "記憶體",
        Kind.Storage => "硬碟／儲存",
        Kind.Driver => "驅動程式",
        Kind.Graphics => "顯示卡",
        Kind.Power => "電源管理",
        Kind.System => "系統檔案",
        _ => "未分類",
    };
}

/// <summary>讀當機傾印檔的檔頭，取出藍屏代碼（不需要 WinDbg）。</summary>
public static class DumpHeader
{
    /// <summary>
    /// 64 位元傾印檔以「PAGEDU64」開頭，0x38 是藍屏代碼、0x40 起是四個參數；
    /// 32 位元（PAGEDUMP）是 0x20 與 0x24 起。讀不懂回傳 null。
    /// </summary>
    public static (uint Code, ulong[] Parameters)? Parse(ReadOnlySpan<byte> header)
    {
        if (header.Length < 0x60) return null;
        if (header[..8].SequenceEqual("PAGEDU64"u8))
        {
            uint code = BitConverter.ToUInt32(header[0x38..]);
            var p = new ulong[4];
            for (int i = 0; i < 4; i++) p[i] = BitConverter.ToUInt64(header[(0x40 + i * 8)..]);
            return (code, p);
        }
        if (header[..8].SequenceEqual("PAGEDUMP"u8))
        {
            uint code = BitConverter.ToUInt32(header[0x20..]);
            var p = new ulong[4];
            for (int i = 0; i < 4; i++) p[i] = BitConverter.ToUInt32(header[(0x24 + i * 4)..]);
            return (code, p);
        }
        return null;
    }
}
