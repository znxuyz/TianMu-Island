namespace TianMu.Modules.Neishi.Engine;

/// <summary>
/// 讀 WHEA 事件附帶的原始錯誤紀錄（RawData，UEFI 規格的 CPER 格式），找出是哪個核心、哪個 MCA bank 報的錯。
/// 新版 Windows 的事件欄位有時沒有核心編號，但原始紀錄裡一定有（純邏輯，方便測試）。
/// </summary>
public static class Cper
{
    public sealed record Info(long? ApicId, int? CpuNumber, int? Bank, int Vendor);

    // 區段種類（GUID 的 16 個位元組，依記憶體中的順序）
    private static readonly Guid ProcessorGeneric = new("9876CCAD-47B4-4BDB-B65E-16F193C4F3DB");
    private static readonly Guid XpfProcessor = new("DC3EA0B0-A144-4797-B95B-53FA242B6E1D");
    private static readonly Guid XpfMca = new("8A1E1D01-42F9-4557-9C33-565E5CC3F7E8");

    /// <summary>WHEA 的處理器廠牌代碼：2 是 AMD。</summary>
    public const int VendorAmd = 2;

    public static Info? Parse(string hex)
    {
        byte[] b;
        try { b = Convert.FromHexString(hex.Trim()); }
        catch (FormatException) { return null; }
        if (b.Length < 128 || b[0] != 'C' || b[1] != 'P' || b[2] != 'E' || b[3] != 'R') return null;

        int count = BitConverter.ToUInt16(b, 10);
        long? apic = null; int? cpu = null, bank = null; int vendor = 0;
        for (int i = 0; i < count && i < 16; i++)
        {
            int d = 128 + i * 72;
            if (d + 72 > b.Length) break;
            int off = (int)BitConverter.ToUInt32(b, d);
            int len = (int)BitConverter.ToUInt32(b, d + 4);
            var type = new Guid(b.AsSpan(d + 16, 16));
            if (off < 0 || len <= 0 || off + len > b.Length) continue;

            if (type == XpfProcessor && len >= 16)
                apic ??= (long)BitConverter.ToUInt64(b, off + 8);
            else if (type == ProcessorGeneric && len >= 160 && (BitConverter.ToUInt64(b, off) & (1UL << 8)) != 0)
                apic ??= (long)BitConverter.ToUInt64(b, off + 152);   // ProcessorId（ValidBits 第 8 位元表示有效）
            else if (type == XpfMca && len >= 40)
            {
                vendor = (int)BitConverter.ToUInt32(b, off + 4);
                cpu = (int)BitConverter.ToUInt32(b, off + 16);
                bank = (int)BitConverter.ToUInt32(b, off + 36);
            }
        }
        return apic is null && cpu is null && bank is null ? null : new Info(apic, cpu, bank, vendor);
    }

    /// <summary>
    /// AMD Zen 處理器的 MCA bank 是什麼部位（每個核心的前幾個 bank 固定；其他依型號而異就不猜）。
    /// </summary>
    public static string AmdBankName(int bank) => bank switch
    {
        0 => "核心的載入／儲存單元",
        1 => "核心的指令擷取單元",
        2 => "核心的 L2 快取",
        3 => "核心的指令解碼單元",
        5 => "核心的執行單元",
        6 => "核心的浮點運算單元",
        _ => "",
    };
}
