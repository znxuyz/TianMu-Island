using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using TianMu.Modules.Wendao.Ai;

namespace TianMu.Modules.Wendao.Gazette;

/// <summary>一份播報。</summary>
public sealed class Briefing
{
    public DateTime At { get; set; } = DateTime.Now;
    public string Summary { get; set; } = "";
    public string? Model { get; set; }
    public List<Headline> Headlines { get; set; } = [];
}

/// <summary>
/// 邸報：依你選的主題抓今天的新聞標題，交給問道接好的 AI 整理成重點播報；沒有可用的 AI 時就只列標題。
/// 每份播報存在本機（問道/gazette），可以回頭看。
/// </summary>
public sealed class GazetteService(Conductor conductor, NewsFeed feed, string? dataDir)
{
    private const string SystemPrompt =
        "你是新聞主播，用繁體中文（台灣用語）為使用者整理今天的新聞。只根據提供的標題整理，不要編造標題裡沒有的細節或數字；" +
        "依主題分段，每個主題用「## 主題」當標題，下面列 2–4 個重點，每點一兩句話並在句尾用括號註明來源；" +
        "相同事件合併成一點。最後用「## 今日一句」寫一句總結。";

    private readonly string? _dir = dataDir is null ? null : Path.Combine(dataDir, "gazette");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public GazetteSettings Settings { get; } = GazetteSettings.Load(dataDir);

    public void SaveSettings() => Settings.Save(dataDir);

    public async Task<Briefing> BuildAsync(IProgress<string>? progress, CancellationToken ct)
    {
        var all = new List<Headline>();
        var failed = new List<string>();
        foreach (var topic in Settings.Topics.Where(t => t.Trim().Length > 0))
        {
            progress?.Report($"抓取「{topic}」的新聞…");
            try { all.AddRange(await feed.FetchAsync(topic.Trim(), Math.Clamp(Settings.PerTopic, 3, 12), ct)); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Xml.XmlException) { failed.Add(topic); }
        }
        if (all.Count == 0)
            throw new InvalidOperationException(failed.Count > 0 ? "抓不到新聞（網路連不上 Google 新聞）。" : "今天這些主題沒有新聞。");

        var briefing = new Briefing { Headlines = all };
        var candidates = conductor.Candidates(Conductor.Auto, TaskKind.General);
        if (candidates.Count > 0)
        {
            progress?.Report("請 AI 整理重點…");
            var sb = new StringBuilder();
            try
            {
                var used = await conductor.AskAsync([new ChatMessage(Role.System, SystemPrompt), new ChatMessage(Role.User, Prompt(all))], candidates,
                    (_, _) => { }, piece => { lock (sb) sb.Append(piece); }, ct);
                briefing.Model = $"{ModelCatalog.Pretty(used.Id)} · {Provider.Find(used.ProviderId)?.Name}";
                briefing.Summary = sb.ToString().Trim();
            }
            catch (ProviderException) { briefing.Summary = ""; }
        }
        if (briefing.Summary.Length == 0) briefing.Summary = Plain(all) + "\n\n（沒有可用的 AI，只列出標題。到問道的「連線設定」貼上免費金鑰，就會整理成重點。）";
        if (failed.Count > 0) briefing.Summary += $"\n\n（「{string.Join("」「", failed)}」暫時抓不到）";
        Save(briefing);
        return briefing;
    }

    /// <summary>交給 AI 的內容：依主題列出標題與來源（純邏輯，方便測試）。</summary>
    public static string Prompt(IEnumerable<Headline> headlines)
    {
        var sb = new StringBuilder("以下是今天的新聞標題：\n");
        foreach (var g in headlines.GroupBy(h => h.Topic))
        {
            sb.Append("\n【").Append(g.Key).Append("】\n");
            foreach (var h in g) sb.Append("- ").Append(h.Title).Append(h.Source.Length > 0 ? $"（{h.Source}）" : "").Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>沒有 AI 時的版本：依主題列標題。</summary>
    public static string Plain(IEnumerable<Headline> headlines) =>
        string.Join("\n\n", headlines.GroupBy(h => h.Topic).Select(g => $"## {g.Key}\n" + string.Join("\n", g.Select(h => $"- {h.Title}" + (h.Source.Length > 0 ? $"（{h.Source}）" : "")))));

    // ── 存檔 ──

    private void Save(Briefing b)
    {
        if (_dir is null) return;
        try
        {
            Directory.CreateDirectory(_dir);
            File.WriteAllText(Path.Combine(_dir, b.At.ToString("yyyy-MM-dd HHmm", CultureInfo.InvariantCulture) + ".json"), JsonSerializer.Serialize(b, Json));
            foreach (var old in new DirectoryInfo(_dir).GetFiles("*.json").OrderByDescending(f => f.Name).Skip(30)) old.Delete();   // 只留最近 30 份
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public List<Briefing> History()
    {
        if (_dir is null || !Directory.Exists(_dir)) return [];
        var list = new List<Briefing>();
        foreach (var f in new DirectoryInfo(_dir).GetFiles("*.json").OrderByDescending(f => f.Name))
        {
            try { if (JsonSerializer.Deserialize<Briefing>(File.ReadAllText(f.FullName)) is { } b) list.Add(b); }
            catch (Exception e) when (e is IOException or JsonException) { }
        }
        return list;
    }
}
