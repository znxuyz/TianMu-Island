using System.IO;
using System.Text.Json;

namespace TianMu.Modules.Wendao.Gazette;

/// <summary>邸報的設定：主題、播報時間、要不要朗讀。</summary>
public sealed class GazetteSettings
{
    public List<string> Topics { get; set; } = ["台灣 頭條", "AI 人工智慧", "台股"];
    public string Time { get; set; } = "08:30";
    public bool Enabled { get; set; } = true;
    public bool ReadAloud { get; set; }
    public int PerTopic { get; set; } = 6;
    public string? LastDate { get; set; }

    /// <summary>今天到播報時間了、而且還沒播過（純邏輯，方便測試）。</summary>
    public bool IsDue(DateTime now)
    {
        if (!Enabled || Topics.Count == 0) return false;
        if (LastDate == now.ToString("yyyy-MM-dd")) return false;
        return TimeSpan.TryParse(Time, out var t) && now.TimeOfDay >= t;
    }

    public static string? NormalizeTime(string text)
    {
        text = text.Trim().Replace('：', ':').Replace('.', ':');
        if (text.Length is 3 or 4 && text.All(char.IsDigit)) text = text[..^2] + ":" + text[^2..];
        return TimeSpan.TryParse(text, out var t) && t >= TimeSpan.Zero && t < TimeSpan.FromDays(1) ? $"{t.Hours:00}:{t.Minutes:00}" : null;
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static GazetteSettings Load(string? dir)
    {
        try
        {
            if (dir is not null && File.Exists(Path.Combine(dir, "gazette.json")))
                return JsonSerializer.Deserialize<GazetteSettings>(File.ReadAllText(Path.Combine(dir, "gazette.json"))) ?? new();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return new();
    }

    public void Save(string? dir)
    {
        if (dir is null) return;
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "gazette.json"), JsonSerializer.Serialize(this, Json));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
