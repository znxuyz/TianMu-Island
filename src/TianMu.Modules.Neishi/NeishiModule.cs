using System.Diagnostics.Eventing.Reader;
using System.IO;
using TianMu.Core;
using TianMu.Modules.Neishi.Views;

namespace TianMu.Modules.Neishi;

/// <summary>
/// 法器「內視」：電腦健康檢查。
///   · 硬體與健康狀況（CPU、記憶體、顯示卡、硬碟壽命與溫度、電池）、外接裝置、驅動有問題的裝置
///   · 讀事件紀錄與當機傾印檔，判斷每次當機、自己重開機或突然關機的原因，給出具體的處理步驟
///   · 開機時若發現上次是不正常關機，天幕會提醒你打開看原因
/// </summary>
public sealed class NeishiModule : IIslandModule, IDescribedModule
{
    private IIslandHost? _host;
    private NeishiWindow? _window;

    public string Id => "tianmu.neishi";
    public string DisplayName => "內視";
    public string Description => "電腦健康檢查：列出硬體與健康狀況、外接裝置；分析當機、自己重開機或突然關機的原因，並給出處理步驟。電腦不正常關機後，開機時會提醒你。";
    public IReadOnlyList<ModuleOption> Options => [];

    public Task InitializeAsync(IIslandHost host, CancellationToken cancellationToken)
    {
        _host = host;
        host.AddRadialAction(new RadialAction(Id, "內視", "電腦健康檢查", () => Open(null), Order: 62, ToneKey: "TianQingBrush", DefaultVisible: false));
        host.AddQuickAction(new QuickAction(Id, "內視（電腦健康檢查）", () => host.InvokeAsync(() => Open(null)), Order: 62));
        _ = Task.Run(() => CheckLastShutdownAsync(host.GetDataDirectory(Id), cancellationToken), cancellationToken);
        return Task.CompletedTask;
    }

    private void Open(string? page)
    {
        if (_window is null)
        {
            _window = new NeishiWindow(page, _host?.GetDataDirectory(Id) ?? Path.Combine(Path.GetTempPath(), "TianMu-Neishi"));
            _window.Closed += (_, _) => _window = null;
        }
        _window.BringToFront();
    }

    /// <summary>開機後看看：上次檢查以來有沒有不正常關機（Kernel-Power 41）；有就在天幕上提醒。</summary>
    private async Task CheckLastShutdownAsync(string? dataDir, CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(45), ct);   // 等開機忙完
            string? marker = dataDir is null ? null : Path.Combine(dataDir, "last-check.txt");
            DateTime since = DateTime.Now.AddDays(-2);
            if (marker is not null && File.Exists(marker) && DateTime.TryParse(File.ReadAllText(marker), null, System.Globalization.DateTimeStyles.RoundtripKind, out var last)) since = last;

            string iso = since.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
            var q = new EventLogQuery("System", PathType.LogName,
                $"*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41 and TimeCreated[@SystemTime > '{iso}']]]");
            int count = 0;
            DateTime? latest = null;
            using (var reader = new EventLogReader(q))
                for (var r = reader.ReadEvent(); r is not null; r = reader.ReadEvent())
                    using (r) { count++; latest = r.TimeCreated; }

            if (marker is not null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
                File.WriteAllText(marker, DateTime.Now.ToString("o"));
            }
            if (count == 0 || _host is null) return;
            _host.Post(new IslandActivity(Id, "上次是不正常關機",
                $"{latest:M/d HH:mm} 重新開機前沒有正常關機。右鍵系統匣 → 內視，看看是什麼原因",
                ActivityPriority.Alert, TimeSpan.FromSeconds(10)) { GlowKey = "ZhuShaBrush" });
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { System.Diagnostics.Debug.WriteLine($"[內視] 開機檢查失敗：{e.Message}"); }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
