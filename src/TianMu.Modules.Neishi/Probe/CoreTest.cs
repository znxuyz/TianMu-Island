using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using TianMu.Modules.Neishi.Engine;

namespace TianMu.Modules.Neishi.Probe;

/// <summary>一顆核心的測試結果。</summary>
/// <param name="WheaHere">這顆核心測試期間、而且是這顆核心報的硬體錯誤。</param>
/// <param name="WheaOther">這顆核心測試期間、別的核心（或認不出是哪顆）報的硬體錯誤。</param>
internal sealed record CoreResult(int Core, int LogicalCpu, int WheaHere, int WheaOther, int ComputeErrors, double Seconds, bool Finished);

/// <summary>測試進行中的狀態（給畫面顯示用）。</summary>
internal sealed record CoreTestProgress(int Core, int Cores, double CoreSeconds, double PerCoreSeconds, int WheaTotal, IReadOnlyList<CoreResult> Done);

/// <summary>
/// 處理器逐核測試：一次只讓一顆核心跑，負載「跑 0.8 秒、停 0.15 秒」反覆切換（讓它一直在衝高時脈與降下來之間來回，
/// 這正是不穩的核心最容易出錯的情況）；計算以大量讀寫與核對為主（測載入／儲存單元），同時盯著 Windows 的硬體錯誤（WHEA）。
/// 每換一顆核心就先把進度寫進檔案：測到一半當機，下次打開內視就知道是測到哪一顆時當的。
/// </summary>
internal sealed class CoreTest
{
    private const int Words = 32 * 1024;   // 每塊 256 KB，放得進 L2 快取，讀寫都很密集
    private readonly string _logPath;

    public CoreTest(string dataDirectory) => _logPath = Path.Combine(dataDirectory, "core-test.json");

    // ═══════════════════════ 執行 ═══════════════════════

    public async Task<List<CoreResult>> RunAsync(int cores, int threadsPerCore, TimeSpan perCore, IProgress<CoreTestProgress> progress, CancellationToken ct)
    {
        threadsPerCore = Math.Max(1, threadsPerCore);
        cores = Math.Min(cores, Environment.ProcessorCount / threadsPerCore);
        // 標準答案：算到連續兩次一樣為止（萬一剛好排到不穩的核心上算錯）
        ulong expected = await Task.Run(() =>
        {
            ulong prev = Work(Seed);
            for (int i = 0; i < 5; i++) { ulong now = Work(Seed); if (now == prev) return now; prev = now; }
            return prev;
        }, ct);
        var results = new List<CoreResult>();
        var log = new CoreTestLog { Started = DateTime.Now, PerCoreSeconds = perCore.TotalSeconds, Cores = cores };
        int wheaTotal = 0;

        for (int core = 0; core < cores && !ct.IsCancellationRequested; core++)
        {
            int lp = core * threadsPerCore;
            log.Running = core;
            log.RunningSince = DateTime.Now;
            Save(log);

            var start = DateTime.Now;
            var stop = new CancellationTokenSource();
            using var link = CancellationTokenSource.CreateLinkedTokenSource(ct, stop.Token);
            int errors = 0;
            var worker = new Thread(() => errors = Hammer(lp, expected, link.Token)) { IsBackground = true, Name = $"內視逐核測試 {core}" };
            worker.Start();

            var until = start + perCore;
            int seen = 0;
            while (DateTime.Now < until && !ct.IsCancellationRequested)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(1), ct); } catch (OperationCanceledException) { break; }
                seen = WheaSince(start).Count;
                progress.Report(new CoreTestProgress(core, cores, (DateTime.Now - start).TotalSeconds, perCore.TotalSeconds, wheaTotal + seen, results));
            }
            stop.Cancel();
            worker.Join(TimeSpan.FromSeconds(5));
            var whea = WheaSince(start);
            int here = whea.Count(apic => CoreOfApic(apic, threadsPerCore) is not { } c || c == core);
            wheaTotal += whea.Count;
            var r = new CoreResult(core, lp, here, whea.Count - here, errors, (DateTime.Now - start).TotalSeconds, !ct.IsCancellationRequested);
            results.Add(r);
            log.Results.Add(r);
            Save(log);
        }

        log.Running = null;
        log.Finished = DateTime.Now;
        Save(log);
        progress.Report(new CoreTestProgress(cores, cores, 0, perCore.TotalSeconds, wheaTotal, results));
        return results;
    }

    /// <summary>在指定的邏輯處理器上反覆計算並核對，回傳算錯的次數。</summary>
    private static int Hammer(int logicalCpu, ulong expected, CancellationToken ct)
    {
        Thread.BeginThreadAffinity();
        try
        {
            SetThreadAffinityMask(GetCurrentThread(), (UIntPtr)(1UL << logicalCpu));
            int errors = 0;
            var a = new ulong[Words];
            var b = new ulong[Words];
            var v = new double[VectorLength];
            var burst = System.Diagnostics.Stopwatch.StartNew();
            while (!ct.IsCancellationRequested)
            {
                if (Work(Seed, a, b, v) != expected) errors++;
                if (burst.ElapsedMilliseconds >= 800)
                {
                    Thread.Sleep(150);   // 停一下：時脈會降下來，再衝上去
                    burst.Restart();
                }
            }
            return errors;
        }
        finally { Thread.EndThreadAffinity(); }
    }

    private const ulong Seed = 0x9E3779B97F4A7C15;

    /// <summary>
    /// 固定的計算：兩塊 256 KB 的資料反覆交錯讀寫（載入／儲存單元），再加一段向量浮點運算；
    /// 相同的種子一定得到相同的結果，算出來不一樣就是處理器算錯了（純邏輯，方便測試）。
    /// </summary>
    public static ulong Work(ulong seed) => Work(seed, new ulong[Words], new ulong[Words], new double[VectorLength]);

    private const int VectorLength = 4096;

    private static ulong Work(ulong seed, ulong[] a, ulong[] b, double[] v)
    {
        ulong x = seed;
        for (int i = 0; i < Words; i++) { x ^= x << 13; x ^= x >> 7; x ^= x << 17; a[i] = x; }
        const int mask = Words - 1;
        for (int round = 0; round < 6; round++)
        {
            int r = 1 + round * 7;
            for (int i = 0; i < Words; i++) b[i] = a[(i * 7 + round) & mask] ^ BitOperations.RotateLeft(a[i], r);
            for (int i = 0; i < Words; i++) a[(i * 13) & mask] = b[i] + (ulong)i;
        }

        for (int i = 0; i < v.Length; i++) v[i] = (a[i] & 0xFFFF) / 65536.0 + 1;
        int w = Vector<double>.Count;
        var k = new Vector<double>(1.0000001);
        var h = new Vector<double>(0.5);
        for (int round = 0; round < 8; round++)
            for (int i = 0; i + w <= v.Length; i += w)
            {
                var t = new Vector<double>(v, i);
                (t * k + h * Vector.SquareRoot(t)).CopyTo(v, i);
            }

        ulong hash = 1469598103934665603;
        for (int i = 0; i < Words; i++) hash = (hash ^ a[i]) * 1099511628211;
        for (int i = 0; i < v.Length; i++) hash = (hash ^ (ulong)BitConverter.DoubleToInt64Bits(v[i])) * 1099511628211;
        return hash;
    }

    /// <summary>WHEA 的核心編號（APIC）換成第幾顆實體核心；認不出來回傳 null（純邏輯，方便測試）。</summary>
    public static int? CoreOfApic(string apic, int threadsPerCore) =>
        int.TryParse(apic, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n >= 0 ? n / Math.Max(1, threadsPerCore) : null;

    /// <summary>從 start 之後 Windows 記下的硬體錯誤（WHEA），每筆回傳它的核心編號（APIC；讀不到是空字串）。</summary>
    private static List<string> WheaSince(DateTime start)
    {
        var list = new List<string>();
        try
        {
            string iso = start.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
            var q = new EventLogQuery("System", PathType.LogName,
                $"*[System[Provider[@Name='Microsoft-Windows-WHEA-Logger'] and TimeCreated[@SystemTime >= '{iso}']]]");
            using var reader = new EventLogReader(q);
            for (var r = reader.ReadEvent(); r is not null; r = reader.ReadEvent())
                using (r)
                {
                    var e = new SysEvent(r.TimeCreated ?? DateTime.Now, r.ProviderName ?? "", r.Id, "System", Collector.ParseData(r.ToXml()));
                    list.Add(Diagnosis.WheaApic(e));
                }
        }
        catch (Exception e) when (e is EventLogException or UnauthorizedAccessException) { }
        return list;
    }

    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll")] private static extern UIntPtr SetThreadAffinityMask(IntPtr thread, UIntPtr mask);

    // ═══════════════════════ 紀錄（當機也留得住） ═══════════════════════

    internal sealed class CoreTestLog
    {
        public DateTime Started { get; set; }
        public DateTime? Finished { get; set; }
        public double PerCoreSeconds { get; set; }
        public int Cores { get; set; }
        public int? Running { get; set; }
        public DateTime? RunningSince { get; set; }
        public List<CoreResult> Results { get; set; } = [];
    }

    public CoreTestLog? Load()
    {
        try { return File.Exists(_logPath) ? JsonSerializer.Deserialize<CoreTestLog>(File.ReadAllText(_logPath)) : null; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    private void Save(CoreTestLog log)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_logPath)!);
            string tmp = _logPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(log));
            File.Move(tmp, _logPath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // ═══════════════════════ 結論 ═══════════════════════

    /// <summary>把一次測試寫成白話（純邏輯，方便測試）。</summary>
    public static string Summarize(CoreTestLog log, bool running = false)
    {
        var sb = new StringBuilder();
        var c = CultureInfo.InvariantCulture;
        sb.Append($"測試時間：{log.Started.ToString("M/d HH:mm", c)}，每顆核心 {log.PerCoreSeconds / 60:0.#} 分鐘（核心從 0 開始編號，和 HWiNFO 的 Core 0、Core 1⋯ 相同）\n");
        foreach (var r in log.Results)
            sb.Append($"- 核心 {r.Core}（邏輯處理器 {r.LogicalCpu}）：" + Verdict(r) + "\n");
        if (running && log.Running is { } now)
        {
            sb.Append($"- 核心 {now}：測試中⋯\n");
            return sb.ToString();
        }
        if (log.Running is { } core && log.Finished is null)
            sb.Append($"- 核心 {core}：**測到一半電腦就當機或重開了**（{log.RunningSince?.ToString("M/d HH:mm", c)} 開始測）\n");

        var bad = log.Results.Where(r => r.WheaHere > 0 || r.ComputeErrors > 0).Select(r => r.Core).ToList();
        int other = log.Results.Sum(r => r.WheaOther);
        if (log.Running is { } crashed && log.Finished is null) bad.Add(crashed);
        if (other > 0) sb.Append($"- 另外有 {other} 筆硬體錯誤是別的核心報的（測試期間背景程式剛好用到它）\n");
        sb.Append('\n');
        if (bad.Count == 0 && log.Finished is not null)
            sb.Append("結論：每顆核心都沒有出錯。");
        else if (bad.Distinct().Count() == 1)
            sb.Append($"結論：只有核心 {bad[0]} 出問題，其他核心都正常：這顆核心本身不穩，建議送修更換處理器。");
        else if (bad.Count > 0)
            sb.Append($"結論：核心 {string.Join("、", bad.Distinct())} 出問題。好幾顆都出錯時，先確認 BIOS 沒有超頻或降壓，再檢查散熱與電源。");
        else
            sb.Append("結論：測試沒有做完。");
        return sb.ToString();
    }

    /// <summary>測試結果放進「總結」：有核心出錯或測到一半當機才放（純邏輯，方便測試）。</summary>
    public static Finding? AsFinding(CoreTestLog log)
    {
        bool crashed = log.Running is not null && log.Finished is null;
        var bad = log.Results.Where(r => r.WheaHere > 0 || r.ComputeErrors > 0).Select(r => r.Core).ToList();
        if (crashed) bad.Add(log.Running!.Value);
        if (bad.Count == 0) return null;
        string cores = string.Join("、", bad.Distinct());
        return new Finding(Severity.Critical,
            crashed ? $"逐核測試時當機：測到核心 {log.Running} 時電腦當掉了" : $"逐核測試發現核心 {cores} 不穩",
            Summarize(log),
            "一次只讓一顆核心跑的時候出錯，代表問題就在那顆核心本身，不是記憶體、顯示卡或軟體。",
            [
                "確認 BIOS 的 PBO、Curve Optimizer 沒有開（有降壓就先還原再測一次）",
                "還原後還是同一顆出錯：處理器瑕疵，附上這份報告申請保固更換",
            ], "處理器");
    }

    private static string Verdict(CoreResult r)
    {
        var parts = new List<string>();
        if (r.WheaHere > 0) parts.Add($"這顆核心報了 {r.WheaHere} 筆硬體錯誤（WHEA）");
        if (r.ComputeErrors > 0) parts.Add($"算錯 {r.ComputeErrors} 次");
        if (parts.Count == 0) return r.Finished ? "正常" : $"只測了 {r.Seconds:0} 秒就停止，沒有出錯";
        return string.Join("、", parts) + (r.Finished ? "" : $"（只測了 {r.Seconds:0} 秒）");
    }
}
