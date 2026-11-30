using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using System.Windows.Input;
using TianMu.Core;
using TianMu.Island.Settings;

namespace TianMu.Island.Shell;

/// <summary>
/// 天幕捷徑列（點開天幕時辰頁下方那排按鈕）要放哪些：最多 <see cref="Max"/> 個，依法器順序排。
/// 沒設定過時用預設（凝神、飲水、記一筆）。右鍵天幕的選單永遠列出全部。（純邏輯，方便測試）
/// </summary>
public static partial class QuickBarLayout
{
    public const int Max = 5;

    public static string Key(QuickAction a) => $"{a.ModuleId}|{a.Label}";

    /// <summary>預設放的：早期就有的三個日常捷徑（凝神、飲水、記一筆，排序在 40 以前）。</summary>
    public static bool IsDefault(QuickAction a) => a.Order < 40;

    public static List<QuickAction> Choose(IEnumerable<QuickAction> all, IReadOnlyCollection<string>? chosen) =>
        all.OrderBy(a => a.Order)
           .Where(a => chosen is null ? IsDefault(a) : chosen.Contains(Key(a)))
           .Take(Max)
           .ToList();

    /// <summary>捷徑列按鈕上的字：拿掉括號裡的說明（「內視（電腦健康檢查）」→「內視」）。</summary>
    public static string Short(string label) => Paren().Replace(label, "").Trim();

    [GeneratedRegex(@"\s*[（(][^）)]*[）)]\s*")]
    private static partial Regex Paren();
}

/// <summary>設定面板「天幕捷徑列」一節。每次勾選立刻存檔，天幕馬上更新。</summary>
public sealed class QuickBarViewModel : Observable
{
    private readonly SettingsStore _store;

    public QuickBarViewModel(SettingsStore store, IReadOnlyList<QuickAction> actions)
    {
        _store = store;
        var chosen = QuickBarLayout.Choose(actions, store.Read(s => s.QuickBar)).Select(QuickBarLayout.Key).ToHashSet();
        foreach (var a in actions.OrderBy(a => a.Order))
            Rows.Add(new QuickBarRow(this, a.Label, QuickBarLayout.Key(a), chosen.Contains(QuickBarLayout.Key(a)), QuickBarLayout.IsDefault(a)));
        ResetCommand = new RadialSlotsViewModel.Command(Reset);
    }

    public ObservableCollection<QuickBarRow> Rows { get; } = [];
    public ICommand ResetCommand { get; }
    public int Count => Rows.Count(r => r.IsOn);
    public string CountText => $"捷徑列上 {Count} 個（最多 {QuickBarLayout.Max} 個）";
    public bool HasRows => Rows.Count > 0;

    internal bool CanTurnOn => Count < QuickBarLayout.Max;

    internal void Changed()
    {
        _store.Update(s => s.QuickBar = Rows.Where(r => r.IsOn).Select(r => r.Key).ToList());
        foreach (var r in Rows) r.RaiseCanToggle();
        Raise(nameof(Count));
        Raise(nameof(CountText));
    }

    private void Reset()
    {
        _store.Update(s => s.QuickBar = null);
        int n = 0;
        foreach (var r in Rows) r.SetOn(r.IsDefault && n++ < QuickBarLayout.Max);
        foreach (var r in Rows) r.RaiseAll();
        Raise(nameof(Count));
        Raise(nameof(CountText));
    }
}

public sealed class QuickBarRow : Observable
{
    private readonly QuickBarViewModel _owner;
    private bool _isOn;

    internal QuickBarRow(QuickBarViewModel owner, string label, string key, bool isOn, bool isDefault)
    {
        _owner = owner;
        Label = label;
        Key = key;
        _isOn = isOn;
        IsDefault = isDefault;
    }

    public string Label { get; }
    internal string Key { get; }

    /// <summary>沒設定過時預設會放上捷徑列。</summary>
    internal bool IsDefault { get; }

    public bool IsOn
    {
        get => _isOn;
        set
        {
            if (value == _isOn || (value && !_owner.CanTurnOn)) { Raise(); return; }
            _isOn = value;
            Raise();
            _owner.Changed();
        }
    }

    public bool CanToggle => _isOn || _owner.CanTurnOn;

    internal void SetOn(bool on) => _isOn = on;
    internal void RaiseCanToggle() => Raise(nameof(CanToggle));
    internal void RaiseAll() { Raise(nameof(IsOn)); Raise(nameof(CanToggle)); }
}
