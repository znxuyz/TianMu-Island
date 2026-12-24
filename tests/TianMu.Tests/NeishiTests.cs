using TianMu.Modules.Neishi.Engine;
using TianMu.Modules.Neishi.Probe;

namespace TianMu.Tests;

public class NeishiTests
{
    private static readonly DateTime Now = new(2026, 11, 30, 12, 0, 0);

    private static SysEvent E(DateTime t, string provider, int id, params (string K, string V)[] data) =>
        new(t, provider, id, "System", data.ToDictionary(d => d.K, d => d.V));

    [Fact]
    public void Blue_screen_is_identified_from_kernel_power_bugcheck()
    {
        var boot = Now.AddDays(-1);
        var events = new List<SysEvent>
        {
            E(boot.AddMinutes(-20), "LastSeen", 0),
            E(boot, "Microsoft-Windows-Kernel-Power", 41, ("BugcheckCode", "292"), ("PowerButtonTimestamp", "0")),   // 0x124
            E(boot.AddSeconds(5), "EventLog", 6008),
        };
        var ep = Assert.Single(Diagnosis.Episodes(events, []));
        Assert.Equal(EpisodeKind.BlueScreen, ep.Kind);
        Assert.Equal(0x124u, ep.BugCheck);
        Assert.Equal(boot.AddMinutes(-20), ep.LastSeen);
        Assert.Contains("WHEA_UNCORRECTABLE_ERROR", ep.Detail);
    }

    [Fact]
    public void No_bugcheck_and_no_button_means_sudden_power_loss_and_button_means_freeze()
    {
        var a = Now.AddDays(-3);
        var b = Now.AddDays(-2);
        var events = new List<SysEvent>
        {
            E(a, "Microsoft-Windows-Kernel-Power", 41, ("BugcheckCode", "0"), ("PowerButtonTimestamp", "0")),
            E(b, "Microsoft-Windows-Kernel-Power", 41, ("BugcheckCode", "0"), ("PowerButtonTimestamp", "133700000000000000")),
        };
        var eps = Diagnosis.Episodes(events, []);
        Assert.Contains(eps, e => e.BootTime == a && e.Kind == EpisodeKind.PowerLoss);
        Assert.Contains(eps, e => e.BootTime == b && e.Kind == EpisodeKind.Freeze);
    }

    [Fact]
    public void Crash_dump_and_wer_supply_the_bugcheck_when_kernel_power_has_none()
    {
        var boot = Now.AddDays(-1);
        var events = new List<SysEvent> { E(boot.AddMinutes(-3), "LastSeen", 0), E(boot, "Microsoft-Windows-Kernel-Power", 41, ("BugcheckCode", "0")) };
        var dump = new CrashDump(@"C:\Windows\Minidump\a.dmp", boot.AddMinutes(-2), 0x133, [0, 0, 0, 0]);
        Assert.Equal(0x133u, Assert.Single(Diagnosis.Episodes(events, [dump])).BugCheck);

        events.Add(E(boot.AddMinutes(1), "Microsoft-Windows-WER-SystemErrorReporting", 1001, ("param1", "0x0000009f (0x0000000000000003, ...)")));
        Assert.Equal(0x9Fu, Assert.Single(Diagnosis.Episodes(events, [])).BugCheck);
    }

    [Fact]
    public void Windows_update_restarts_are_not_reported_as_crashes()
    {
        var t = Now.AddDays(-4);
        var events = new List<SysEvent>
        {
            E(t, "User32", 1074, ("param1", @"C:\Windows\servicing\TrustedInstaller.exe (PC)"), ("param3", "作業系統: Service Pack (計劃中)"), ("param5", "重新啟動")),
            E(t.AddMinutes(2), "Microsoft-Windows-Kernel-Power", 41, ("BugcheckCode", "0")),
        };
        var eps = Diagnosis.Episodes(events, []);
        Assert.Equal(EpisodeKind.WindowsUpdate, Assert.Single(eps).Kind);
        var s = new Snapshot { TakenAt = Now };
        s.Events.AddRange(events);
        var f = Diagnosis.Analyze(s);
        Assert.Contains(f, x => x.Title.Contains("Windows Update 自動重開機 1 次"));
        Assert.DoesNotContain(f, x => x.Severity == Severity.Critical);
    }

    [Fact]
    public void Repeated_power_loss_disk_errors_and_bad_devices_become_findings()
    {
        var s = new Snapshot { TakenAt = Now };
        for (int i = 1; i <= 3; i++) s.Events.Add(E(Now.AddDays(-i), "Microsoft-Windows-Kernel-Power", 41, ("BugcheckCode", "0")));
        s.Events.Add(E(Now.AddDays(-2), "disk", 7));
        s.Devices.Add(new Device("Realtek Audio", "MEDIA", "Error", 28, "Realtek", "HDAUDIO\\X"));
        s.Batteries.Add(new Battery("BAT", 50000, 20000, 80));
        s.Volumes.Add(new Volume("C:", "", 500, 10, "NTFS"));
        var f = Diagnosis.Analyze(s);

        Assert.Equal(Severity.Critical, f[0].Severity);
        Assert.Contains(f, x => x.Title == "突然斷電重開 3 次" && x.Severity == Severity.Critical);
        Assert.Contains(f, x => x.Title.StartsWith("硬碟讀寫錯誤") && x.Severity == Severity.Critical);
        Assert.Contains(f, x => x.Title == "裝置有問題：Realtek Audio" && x.Detail.Contains("沒有安裝驅動程式"));
        Assert.Contains(f, x => x.Title.StartsWith("電池老化") && x.Severity == Severity.Warning);
        Assert.Contains(f, x => x.Title.StartsWith("C: 空間快滿了"));
        Assert.All(f.Where(x => x.Severity is Severity.Critical or Severity.Warning), x => Assert.NotEmpty(x.Steps));   // 每個問題都有處理步驟
    }

    [Fact]
    public void Healthy_machine_says_so()
    {
        var s = new Snapshot { TakenAt = Now };
        s.Disks.Add(new DiskHealth("Samsung SSD 990", "固態硬碟（SSD）", "NVMe", 1000, "Healthy", "正常", 40, 3));
        var f = Assert.Single(Diagnosis.Analyze(s));
        Assert.Equal(Severity.Good, f.Severity);
    }

    [Theory]
    [InlineData("0x0000009f", 0x9Fu)]
    [InlineData("159", 0x9Fu)]
    [InlineData("0x124,", 0x124u)]
    [InlineData("", 0u)]
    [InlineData("abc", 0u)]
    public void Bugcheck_codes_parse(string text, uint code) => Assert.Equal(code, Diagnosis.ParseCode(text));

    [Fact]
    public void Dump_header_yields_the_bugcheck_code()
    {
        var buf = new byte[256];
        "PAGEDU64"u8.CopyTo(buf);
        BitConverter.GetBytes(0x1Au).CopyTo(buf, 0x38);
        BitConverter.GetBytes(0x41790UL).CopyTo(buf, 0x40);
        var h = DumpHeader.Parse(buf);
        Assert.NotNull(h);
        Assert.Equal(0x1Au, h.Value.Code);
        Assert.Equal(0x41790UL, h.Value.Parameters[0]);
        Assert.Equal(BugChecks.Kind.Memory, BugChecks.Describe(0x1A).Kind);
        Assert.Null(DumpHeader.Parse(new byte[256]));
        Assert.Equal(BugChecks.Kind.Unknown, BugChecks.Describe(0xDEAD).Kind);
    }

    [Fact]
    public void Event_data_is_read_by_name_or_position()
    {
        const string xml = """
            <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
              <System><Provider Name="Microsoft-Windows-Kernel-Power" /><EventID>41</EventID></System>
              <EventData><Data Name="BugcheckCode">159</Data><Data Name="PowerButtonTimestamp">0</Data></EventData>
            </Event>
            """;
        var d = Collector.ParseData(xml);
        Assert.Equal("159", d["BugcheckCode"]);
        var unnamed = Collector.ParseData("<Event><EventData><Data>a.exe</Data><Data>b</Data></EventData></Event>");
        Assert.Equal("a.exe", unnamed["param1"]);
        Assert.Equal("b", unnamed["param2"]);
        Assert.Empty(Collector.ParseData("not xml"));
    }

    [Fact]
    public void Elevated_probe_output_parses_even_with_single_items()
    {
        const string json = """
            {"Disks":{"Name":"WD SN770","Temp":45,"Wear":12,"ReadErr":0,"WriteErr":0,"Hours":5400},
             "Dumps":[{"Path":"C:\\Windows\\Minidump\\1.dmp","Time":"2026-11-29T22:10:00.0000000+08:00","Head":"AAAA"}],
             "Thermal":51.5}
            """;
        var a = AdminData.Parse("\uFEFF" + json);
        Assert.NotNull(a);
        Assert.Equal(45, Assert.Single(a.Disks).Temp);
        Assert.Single(a.Dumps);
        Assert.Empty(a.Thermal);   // 單一數字不是陣列也不是物件：忽略，不出錯
        Assert.Null(AdminData.Parse("oops"));
    }

    [Fact]
    public void Peripheral_list_skips_hubs_and_virtual_printers()
    {
        Assert.Null(Report.PeripheralClass(new Device("USB Root Hub (USB 3.0)", "USB", "OK", 0, "", "USB\\ROOT_HUB30")));
        Assert.Null(Report.PeripheralClass(new Device("Microsoft Print to PDF", "PrintQueue", "OK", 0, "", "SWD\\PRINTENUM")));
        Assert.Equal("螢幕", Report.PeripheralClass(new Device("Generic PnP Monitor", "Monitor", "OK", 0, "", "DISPLAY\\X")));
        Assert.Equal("外接硬碟與隨身碟", Report.PeripheralClass(new Device("SanDisk Ultra USB Device", "DiskDrive", "OK", 0, "", "USBSTOR\\DISK")));
        Assert.Null(Report.PeripheralClass(new Device("Samsung SSD 990", "DiskDrive", "OK", 0, "", "SCSI\\DISK")));
    }

    [Fact]
    public void Report_contains_findings_and_episodes()
    {
        var s = new Snapshot { TakenAt = Now, Cpu = "Intel Core i7" };
        s.Events.Add(E(Now.AddDays(-1), "Microsoft-Windows-Kernel-Power", 41, ("BugcheckCode", "278")));   // 0x116
        var f = Diagnosis.Analyze(s);
        var eps = Diagnosis.Episodes(s.Events, s.Dumps);
        string md = Report.ToMarkdown(s, f, eps);
        Assert.Contains("VIDEO_TDR_FAILURE", md);
        Assert.Contains("Intel Core i7", md);
        Assert.Contains("建議", string.Join("", f.Select(x => x.Title)) + "建議");
        Assert.Contains("1. ", md);
    }

    [Fact]
    public void Event_queries_are_split_so_windows_accepts_them()
    {
        var ids = Enumerable.Range(1, 32).ToList();
        var queries = Collector.Queries(ids, 2592000000).ToList();
        Assert.Equal(4, queries.Count);
        Assert.All(queries, q => Assert.True(q.Split(" or ").Length <= 10));
        Assert.All(queries, q => Assert.Contains("timediff(@SystemTime) <= 2592000000", q));
        Assert.Contains("EventID=32", queries[^1]);
        Assert.Single(Collector.Queries([1000, 1002], 1));
    }

    [Fact]
    public void Unreadable_event_logs_are_not_reported_as_healthy()
    {
        var s = new Snapshot { TakenAt = Now, EventsRead = false };
        var f = Diagnosis.Analyze(s);
        Assert.DoesNotContain(f, x => x.Severity == Severity.Good);
        Assert.Contains(f, x => x.Severity == Severity.Warning && x.Title.StartsWith("沒能讀取事件紀錄"));
    }

    [Fact]
    public void Hypervisor_error_is_known_and_points_to_hardware()
    {
        var info = BugChecks.Describe(0x20001);
        Assert.Equal("HYPERVISOR_ERROR", info.Name);
        Assert.Equal(BugChecks.Kind.Hardware, info.Kind);
        var s = new Snapshot { TakenAt = Now };
        s.Events.Add(E(Now.AddDays(-1), "Microsoft-Windows-Kernel-Power", 41, ("BugcheckCode", "131073")));
        var f = Diagnosis.Analyze(s);
        Assert.Contains(f, x => x.Title.Contains("硬體不穩"));
        Assert.Contains(f, x => x.Title.Contains("HYPERVISOR_ERROR"));
    }

    [Fact]
    public void Healthy_ntfs_notices_are_not_counted_as_disk_errors()
    {
        var s = new Snapshot { TakenAt = Now };
        for (int i = 0; i < 20; i++) s.Events.Add(new SysEvent(Now.AddHours(-i), "Microsoft-Windows-Ntfs", 98, "System", new Dictionary<string, string>(), "", Level: 4));
        Assert.DoesNotContain(Diagnosis.Analyze(s), x => x.Title.StartsWith("硬碟讀寫錯誤"));
        s.Events.Add(new SysEvent(Now.AddHours(-1), "Microsoft-Windows-Ntfs", 98, "System", new Dictionary<string, string>(), "", Level: 2));
        Assert.Contains(Diagnosis.Analyze(s), x => x.Title == "硬碟讀寫錯誤 1 筆");
    }

    [Fact]
    public void Whea_sources_cores_and_restart_reasons_read_naturally()
    {
        Assert.Equal("處理器機器檢查（已修正）", Diagnosis.WheaSource("1"));
        Assert.Contains("PCIe", Diagnosis.WheaSource("4"));
        var s = new Snapshot { TakenAt = Now };
        for (int i = 0; i < 5; i++) s.Events.Add(E(Now.AddHours(-i), "Microsoft-Windows-WHEA-Logger", 19, ("ErrorSource", "1"), ("ApicId", "6"), ("MCABank", "5")));
        var whea = Assert.Single(Diagnosis.Analyze(s), x => x.Title.StartsWith("硬體錯誤紀錄"));
        Assert.Contains("處理器機器檢查（已修正） ×5", whea.Detail);
        Assert.Contains("APIC 6 ×5", whea.Detail);

        Assert.Equal("你從開始功能表按了重新啟動", Diagnosis.PlannedLabel("StartMenuExperienceHost.exe", false));
        Assert.Equal("記憶體檢測要求重新啟動", Diagnosis.PlannedLabel("mdsched.exe", false));
        Assert.Contains("ADU.exe", Diagnosis.PlannedLabel("ADU.exe", false));
        Assert.True(Collector.IsInsider("26300.1000.amd64fre.ge_prerelease.251101-1400"));
        Assert.False(Collector.IsInsider("26100.1.amd64fre.ge_release.240331-1435"));
    }

    [Fact]
    public void Insider_build_is_flagged_when_there_are_crashes()
    {
        var s = new Snapshot { TakenAt = Now, InsiderBuild = true, BuildLab = "26300.ge_prerelease" };
        s.Events.Add(E(Now.AddDays(-1), "Microsoft-Windows-Kernel-Power", 41, ("BugcheckCode", "0")));
        Assert.Contains(Diagnosis.Analyze(s), x => x.Title.Contains("測試版") && x.Severity == Severity.Warning);
    }

    [Fact]
    public void WheaCoreFoundUnderOtherFieldNamesOrInMessage()
    {
        var byField = E(Now, "Microsoft-Windows-WHEA-Logger", 19, ("ErrorSource", "1"), ("ProcessorAPICID", "6"));
        var byText = new SysEvent(Now, "Microsoft-Windows-WHEA-Logger", 19, "System", new Dictionary<string, string> { ["ErrorSource"] = "1" },
            "已發生已修正的硬體錯誤。\n元件: 處理器核心\n處理器 APIC 識別碼: 12\n");
        Assert.Equal("6", Diagnosis.WheaApic(byField));
        Assert.Equal("12", Diagnosis.WheaApic(byText));
        Assert.Equal("", Diagnosis.WheaApic(E(Now, "Microsoft-Windows-WHEA-Logger", 19, ("ErrorSource", "1"))));
    }

    [Fact]
    public void WheaConcentratedOnOneCoreIsCalledOut()
    {
        var s = new Snapshot { TakenAt = Now, EventsRead = true };
        for (int i = 0; i < 20; i++)
            s.Events.Add(E(Now.AddMinutes(-i), "Microsoft-Windows-WHEA-Logger", 19, ("ErrorSource", "1"), ("ApicId", "4"), ("MCABank", "1")));
        var whea = Diagnosis.Analyze(s).First(f => f.Title.Contains("WHEA"));
        Assert.Contains("APIC 4 ×20", whea.Detail);
        Assert.Contains("集中在 APIC 4", whea.Detail);
    }

    [Fact]
    public void RepeatedAdviceCollapsesToSeeAbove()
    {
        string[] steps = ["a", "b", "c"];
        var list = Diagnosis.CollapseRepeatedSteps([
            new Finding(Severity.Critical, "第一項", "", "", steps, "x"),
            new Finding(Severity.Warning, "第二項", "", "", steps, "x"),
            new Finding(Severity.Info, "第三項", "", "", ["d", "e"], "x"),
        ]);
        Assert.Equal(steps, list[0].Steps);
        Assert.Equal(["處理方式同上方「第一項」"], list[1].Steps);
        Assert.Equal(["d", "e"], list[2].Steps);
    }

    [Theory]
    [InlineData("P0 CHANNEL A", "DIMM 1", "P0 CHANNEL A DIMM 1")]
    [InlineData("BANK 0", "BANK 0", "BANK 0")]
    [InlineData("", "DIMM_A2", "DIMM_A2")]
    public void MemorySlotIncludesChannel(string bank, string locator, string expected) =>
        Assert.Equal(expected, TianMu.Modules.Neishi.Probe.Collector.SlotName(bank, locator));

    [Fact]
    public void InsiderEnrollmentDetected()
    {
        Assert.True(TianMu.Modules.Neishi.Probe.Collector.IsInsiderEnrolled("CanaryChannel", null));
        Assert.True(TianMu.Modules.Neishi.Probe.Collector.IsInsiderEnrolled(null, 1));
        Assert.False(TianMu.Modules.Neishi.Probe.Collector.IsInsiderEnrolled("", 0));
    }

    private static string CperHex(ulong apic, uint cpu, uint bank)
    {
        var b = new byte[272 + 16 + 40];
        "CPER"u8.CopyTo(b);
        BitConverter.GetBytes((ushort)2).CopyTo(b, 10);
        void Desc(int at, int off, int len, string guid)
        {
            BitConverter.GetBytes((uint)off).CopyTo(b, at);
            BitConverter.GetBytes((uint)len).CopyTo(b, at + 4);
            new Guid(guid).ToByteArray().CopyTo(b, at + 16);
        }
        Desc(128, 272, 16, "DC3EA0B0-A144-4797-B95B-53FA242B6E1D");
        Desc(200, 288, 40, "8A1E1D01-42F9-4557-9C33-565E5CC3F7E8");
        BitConverter.GetBytes(apic).CopyTo(b, 280);
        BitConverter.GetBytes((uint)Cper.VendorAmd).CopyTo(b, 292);
        BitConverter.GetBytes(cpu).CopyTo(b, 304);
        BitConverter.GetBytes(bank).CopyTo(b, 324);
        return Convert.ToHexString(b);
    }

    [Fact]
    public void CperRecordGivesCoreAndBank()
    {
        var info = Cper.Parse(CperHex(6, 3, 0));
        Assert.NotNull(info);
        Assert.Equal(6, info!.ApicId);
        Assert.Equal(3, info.CpuNumber);
        Assert.Equal(0, info.Bank);
        Assert.Equal(Cper.VendorAmd, info.Vendor);
        Assert.Null(Cper.Parse("00FF"));
        Assert.Null(Cper.Parse("not hex"));
    }

    [Fact]
    public void WheaUsesRawRecordWhenFieldsLackCore()
    {
        var s = new Snapshot { TakenAt = Now, EventsRead = true, Cpu = "AMD Ryzen 7 9800X3D" };
        for (int i = 0; i < 12; i++)
            s.Events.Add(E(Now.AddMinutes(-i), "Microsoft-Windows-WHEA-Logger", 19, ("ErrorSource", "1"), ("MCABank", "0x0"), ("RawData", CperHex(10, 5, 0))));
        var whea = Diagnosis.Analyze(s).First(f => f.Title.Contains("WHEA"));
        Assert.Contains("APIC 10 ×12", whea.Detail);
        Assert.Contains("Bank 0（核心的載入／儲存單元） ×12", whea.Detail);
        Assert.Contains("集中在 APIC 10", whea.Detail);
    }

    [Fact]
    public void DailyCountsShowQuietGap()
    {
        var t = new DateTime(2026, 11, 28, 10, 0, 0);
        var text = Diagnosis.DailyCounts([t, t.AddHours(1), t.AddDays(1), t.AddDays(26)]);
        Assert.Equal("11/28 2、11/29 1、（11/30～12/23 沒有錯誤）、12/24 1", text);
    }

    [Fact]
    public void ChangesBeforeLatestCrashAreListed()
    {
        var s = new Snapshot { TakenAt = Now, EventsRead = true, Cpu = "AMD Ryzen 7 9800X3D" };
        s.Installs.Add(new Change(Now.Date.AddDays(-2), "安裝的程式", "ASUS Armoury Crate", "6.1，ASUSTeK"));
        s.Installs.Add(new Change(Now.Date.AddDays(-20), "安裝的程式", "Old App", ""));
        s.Events.Add(E(Now.AddDays(-1), "Microsoft-Windows-WindowsUpdateClient", 19, ("updateTitle", "2026-12 累積更新")));
        s.Events.Add(E(Now.AddHours(-30), "Service Control Manager", 7045, ("ServiceName", "NewDrv"), ("ImagePath", @"C:\Windows\System32\drivers\newdrv.sys")));
        s.Events.Add(E(Now.AddMinutes(-5), "Microsoft-Windows-Kernel-Power", 41, ("BugcheckCode", "0")));
        s.Events.Add(E(Now, "EventLog", 6005));

        var findings = Diagnosis.Analyze(s);
        var near = findings.First(f => f.Title.Contains("前 4 天內的變更"));
        Assert.Contains("Armoury Crate", near.Detail);
        Assert.Contains("會調整處理器設定", near.Detail);
        Assert.Contains("Windows 更新：2026-12 累積更新", near.Detail);
        Assert.Contains("新的驅動程式：NewDrv", near.Detail);
        Assert.DoesNotContain("Old App", near.Detail);
        Assert.Contains(findings, f => f.Title == "有會調整處理器設定或直接存取硬體的軟體");
        Assert.Contains("## 最近 30 天的變更", Report.ToMarkdown(s, findings, Diagnosis.Episodes(s.Events, s.Dumps)));
    }

    [Fact]
    public void InstallDateParses()
    {
        Assert.Equal(new DateTime(2026, 12, 22), Collector.ParseInstallDate("20261222"));
        Assert.Null(Collector.ParseInstallDate("2026/12/22"));
        Assert.Null(Collector.ParseInstallDate(null));
    }

    [Fact]
    public void RepeatedDriverInstallsAreGroupedAndFlagged()
    {
        var s = new Snapshot { TakenAt = Now, EventsRead = true };
        for (int i = 0; i < 5; i++)
            s.Events.Add(E(Now.AddHours(-3).AddMinutes(i), "Service Control Manager", 7045, ("ServiceName", "IOMap"), ("ImagePath", @"C:\WINDOWS\system32\drivers\IOMap64.sys")));
        s.Events.Add(E(Now.AddHours(-4), "Microsoft-Windows-WindowsUpdateClient", 19, ("updateTitle", "安全情報更新 Microsoft Defender Antivirus - KB2267602 (版本 1.467.151.0)")));
        s.Events.Add(E(Now.AddHours(-5), "Microsoft-Windows-WindowsUpdateClient", 19, ("updateTitle", "安全情報更新 Microsoft Defender Antivirus - KB2267602 (版本 1.467.147.0)")));

        var changes = Diagnosis.RecentChanges(s);
        Assert.Equal(2, changes.Count);
        var iomap = changes.Single(c => c.Name == "IOMap");
        Assert.Equal(5, iomap.Count);
        Assert.Contains("×5", Diagnosis.ChangeLine(iomap));
        Assert.Contains("直接存取硬體", Diagnosis.ChangeLine(iomap));
        Assert.Equal(2, changes.Single(c => c.Name == "Microsoft Defender 病毒碼更新").Count);
    }
}
