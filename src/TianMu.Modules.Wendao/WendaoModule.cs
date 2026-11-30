using TianMu.Core;
using TianMu.Modules.Wendao.Ai;
using TianMu.Modules.Wendao.Gazette;
using TianMu.Modules.Wendao.Store;
using TianMu.Modules.Wendao.Views;

namespace TianMu.Modules.Wendao;

/// <summary>
/// 法器「問道」：天幕島自己的 AI 轉接。直接連各家免費 API（不經過中間平台），
/// 可以手動選模型，或依問題性質自動挑選；某家額度用完就換下一家。
/// 法陣盤的「問道」扇區：點一下開對話視窗；把圖片拖進去就附上那張圖。
/// </summary>
public sealed class WendaoModule : IIslandModule, IDescribedModule
{
    private IIslandHost? _host;
    private ChatClient? _client;
    private Conductor? _conductor;
    private ImageGenerator? _painter;
    private NewsFeed? _news;
    private GazetteService? _gazette;
    private GazetteWindow? _gazetteWindow;
    private Timer? _gazetteTimer;
    private int _gazetteRunning;
    private DateTime _gazetteRetryAt;
    private ChatWindow? _window;

    public string Id => "tianmu.wendao";
    public string DisplayName => "問道";
    public string Description => "一個視窗問各家 AI：API 模式用免費金鑰自動挑模型、額度用完換下一家；網頁模式直接開 ChatGPT、Gemini、Claude 等官網。可附 PDF、Word、Excel、圖片。";
    public IReadOnlyList<ModuleOption> Options => [];

    public Task InitializeAsync(IIslandHost host, CancellationToken cancellationToken)
    {
        _host = host;
        _client = new ChatClient();
        _conductor = new Conductor(_client, KeyStore.Get);
        _painter = new ImageGenerator(KeyStore.Get);
        host.AddRadialAction(new RadialAction(Id, "問道", "問各家 AI", () => Open(null), Order: 57, ToneKey: "MiaoJinBrush",
            OnFiles: files => host.InvokeAsync(() => Open(files.FirstOrDefault())), DefaultVisible: false));
        host.AddQuickAction(new QuickAction(Id, "問道", () => host.InvokeAsync(() => Open(null)), Order: 57));

        // 邸報：每天依你選的主題整理新聞
        _news = new NewsFeed();
        _gazette = new GazetteService(_conductor, _news, host.GetDataDirectory(Id));
        host.AddRadialAction(new RadialAction(Id, "邸報", "每日新聞", () => host.InvokeAsync(OpenGazette), Order: 58, ToneKey: "MiaoJinBrush", DefaultVisible: false));
        host.AddQuickAction(new QuickAction(Id, "邸報（每日新聞）", () => host.InvokeAsync(OpenGazette), Order: 58));
        _gazetteTimer = new Timer(_ => _ = GazetteTickAsync(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        return Task.CompletedTask;
    }

    private void Open(string? file)
    {
        if (_window is null)
        {
            _window = new ChatWindow(_conductor!, _painter!, _host?.GetDataDirectory(Id));
            _window.Closed += (_, _) => _window = null;
        }
        _window.BringToFront();   // 一定跳到最前面，第一次用也看得到
        if (file is not null) _window.AttachFile(file);
    }

    private void OpenGazette()
    {
        if (_gazette is null) return;
        if (_gazetteWindow is null)
        {
            _gazetteWindow = new GazetteWindow(_gazette);
            _gazetteWindow.Closed += (_, _) => _gazetteWindow = null;
        }
        _gazetteWindow.BringToFront();
    }

    /// <summary>每分鐘看一次：到了播報時間、今天還沒播，就整理新聞並在天幕上通知。</summary>
    private async Task GazetteTickAsync()
    {
        if (_gazette is null || _host is null || DateTime.Now < _gazetteRetryAt || !_gazette.Settings.IsDue(DateTime.Now)) return;
        if (Interlocked.Exchange(ref _gazetteRunning, 1) == 1) return;
        try
        {
            // 先把模型清單抓好（剛開機時可能還沒抓）
            if (_conductor is not null && _conductor.Models.Count == 0) await _conductor.RefreshAsync(CancellationToken.None);
            var b = await _gazette.BuildAsync(null, CancellationToken.None);
            _gazette.Settings.LastDate = DateTime.Now.ToString("yyyy-MM-dd");
            _gazette.SaveSettings();
            string first = b.Summary.Split('\n').Select(l => l.Trim().TrimStart('#', '-', '*', ' ')).FirstOrDefault(l => l.Length > 0 && !_gazette.Settings.Topics.Contains(l)) ?? "";
            _host.Post(new IslandActivity(Id, $"今日邸報 · {b.Headlines.Count} 則新聞",
                (first.Length > 40 ? first[..40] + "…" : first) + "　（系統匣 → 邸報）", ActivityPriority.Normal, TimeSpan.FromSeconds(8)) { GlowKey = "MiaoJinBrush" });
            await _host.InvokeAsync(() => _gazetteWindow?.Reload());
            if (_gazette.Settings.ReadAloud) await Speech.ToggleAsync(b.Summary);
        }
        catch (Exception e)
        {
            // 網路不通：半小時後再試（不標記為已播）
            _gazetteRetryAt = DateTime.Now.AddMinutes(30);
            System.Diagnostics.Debug.WriteLine($"[邸報] {e.Message}");
        }
        finally { Interlocked.Exchange(ref _gazetteRunning, 0); }
    }

    public ValueTask DisposeAsync()
    {
        _client?.Dispose();
        _painter?.Dispose();
        _gazetteTimer?.Dispose();
        _news?.Dispose();
        return ValueTask.CompletedTask;
    }
}
