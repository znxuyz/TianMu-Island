using System.Globalization;
using System.Net.Http;
using System.Xml.Linq;

namespace TianMu.Modules.Wendao.Gazette;

/// <summary>一則新聞標題。</summary>
public sealed record Headline(string Topic, string Title, string Source, string Link, DateTime? Published);

/// <summary>
/// 新聞來源：Google 新聞的 RSS（免費、不用金鑰），依你選的主題搜尋最近一天的新聞。
/// 只讀標題與來源，點標題才會開原文。
/// </summary>
public sealed class NewsFeed : IDisposable
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };

    public NewsFeed() => _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) TianMuIsland/1.0");

    public static string FeedUrl(string topic, string region = "TW") => region switch
    {
        "US" => $"https://news.google.com/rss/search?q={Uri.EscapeDataString(topic + " when:1d")}&hl=en-US&gl=US&ceid=US:en",
        _ => $"https://news.google.com/rss/search?q={Uri.EscapeDataString(topic + " when:1d")}&hl=zh-TW&gl=TW&ceid=TW:zh-Hant",
    };

    public async Task<List<Headline>> FetchAsync(string topic, int max, CancellationToken ct)
    {
        string xml = await _http.GetStringAsync(FeedUrl(topic), ct);
        return Parse(topic, xml, max);
    }

    /// <summary>解析 RSS：標題「新聞標題 - 來源」拆成兩段；同一則新聞多家報導時只留第一則（純邏輯，方便測試）。</summary>
    public static List<Headline> Parse(string topic, string xml, int max)
    {
        var doc = XDocument.Parse(xml);
        var list = new List<Headline>();
        var seen = new HashSet<string>();
        foreach (var item in doc.Descendants("item"))
        {
            string title = item.Element("title")?.Value.Trim() ?? "";
            string source = item.Element("source")?.Value.Trim() ?? "";
            if (source.Length > 0 && title.EndsWith(" - " + source, StringComparison.Ordinal)) title = title[..^(source.Length + 3)].Trim();
            else if (source.Length == 0 && title.LastIndexOf(" - ", StringComparison.Ordinal) is var i and > 0) { source = title[(i + 3)..]; title = title[..i]; }
            if (title.Length == 0) continue;
            string key = new string(title.Where(char.IsLetterOrDigit).Take(18).ToArray());
            if (!seen.Add(key)) continue;
            DateTime? when = DateTime.TryParse(item.Element("pubDate")?.Value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d.ToLocalTime() : null;
            list.Add(new Headline(topic, title, source, item.Element("link")?.Value.Trim() ?? "", when));
            if (list.Count >= max) break;
        }
        return list;
    }

    public void Dispose() => _http.Dispose();
}
