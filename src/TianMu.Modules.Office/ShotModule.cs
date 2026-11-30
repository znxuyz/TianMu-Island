using System.Diagnostics;
using System.Windows;
using TianMu.Core;
using TianMu.Modules.Office.Views;

namespace TianMu.Modules.Office;

/// <summary>
/// 法器「留影」：截圖並暫存。
///   · Ctrl + Alt + S 框選截圖（框選畫面按 Enter 是整個螢幕）；截好就複製到剪貼簿，同時存進留影匣
///   · 留影匣（圖片\天幕截圖）：所有截圖排成一格一格，點一下複製、拖出去就能貼到任何地方，
///     可以多選一起複製或拖出；別處複製的圖片也能貼進來暫存
/// </summary>
public sealed class ShotModule : IIslandModule, IDescribedModule
{
    private const int HotkeyId = 0x5348;   // 'SH'
    private const uint ModControlAlt = 0x0002 | 0x0001;
    private const uint KeyS = 0x53;

    private readonly ShotStash _stash = ShotStash.Default();
    private IIslandHost? _host;
    private MessageWindow? _window;
    private StashWindow? _stashWindow;
    private bool _busy;

    public string Id => "tianmu.shot";
    public string DisplayName => "留影";
    public string Description => "截圖暫存：Ctrl + Alt + S 框選截圖（按 Enter 截整個螢幕），自動複製並存進留影匣；留影匣裡可以多選、拖出、複製、另存。";
    public IReadOnlyList<ModuleOption> Options => [];

    public async Task InitializeAsync(IIslandHost host, CancellationToken cancellationToken)
    {
        _host = host;
        await host.InvokeAsync(() =>
        {
            _window = new MessageWindow();
            if (!_window.RegisterHotkey(HotkeyId, ModControlAlt, KeyS, () => _ = SnapAsync(delay: false)))
                Debug.WriteLine("[留影] Ctrl + Alt + S 已被其他程式佔用");
        });
        host.AddRadialAction(new RadialAction(Id, "留影", "截圖暫存", () => _ = SnapAsync(delay: true), Order: 46));
        host.AddQuickAction(new QuickAction(Id, "留影匣（截圖暫存）", () => host.InvokeAsync(OpenStash), Order: 46));
    }

    public void OpenStash()
    {
        if (_stashWindow is null)
        {
            _stashWindow = new StashWindow(_stash, () => _ = SnapAsync(delay: true));
            _stashWindow.Closed += (_, _) => _stashWindow = null;
        }
        _stashWindow.BringToFront();
    }

    private async Task SnapAsync(bool delay)
    {
        if (_host is null || _busy) return;
        _busy = true;
        bool stashWasOpen = _stashWindow?.IsVisible == true;
        try
        {
            // 留影匣開著時先藏起來，免得拍到它
            if (stashWasOpen) _stashWindow!.Hide();
            if (delay || stashWasOpen) await Task.Delay(250);
            var shot = ScreenCapture.CaptureMonitorUnderCursor();
            if (shot is null) return;

            var snip = new SnipWindow(shot.Image, shot.Bounds, "留影", "留影 · 框選要截的範圍　Enter 整個螢幕　Esc 取消", allowFullScreen: true);
            snip.ShowDialog();
            if (snip.Result is not { } crop) return;

            string path = _stash.Save(crop);
            try { Clipboard.SetImage(crop); } catch (Exception) { /* 剪貼簿被佔用：檔案還是存好了 */ }
            int count = _stash.List().Count;
            _host.Post(new IslandActivity(Id, "已截圖 · 已複製", $"{crop.PixelWidth}×{crop.PixelHeight}，留影匣共 {count} 張（系統匣 → 留影匣）",
                ActivityPriority.Normal, TimeSpan.FromSeconds(3)) { GlowKey = "MiaoJinBrush" });
            _stashWindow?.Reload();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[留影] 失敗：{ex}");
            _host.Post(new IslandActivity(Id, "截圖失敗", ex.Message, ActivityPriority.Normal, TimeSpan.FromSeconds(4)));
        }
        finally
        {
            if (stashWasOpen) _stashWindow?.BringToFront();
            _busy = false;
        }
    }

    public ValueTask DisposeAsync()
    {
        _host?.InvokeAsync(() => _window?.Dispose());
        return ValueTask.CompletedTask;
    }
}
