using System.IO;

namespace TianMu.Modules.Wendao.Views;

/// <summary>用 Windows 內建語音朗讀；正在唸時再呼叫就停止。</summary>
internal static class Speech
{
    private static System.Media.SoundPlayer? _player;

    public static bool Speaking => _player is not null;

    /// <summary>開始或停止朗讀；回傳給使用者看的狀態文字。</summary>
    public static async Task<string> ToggleAsync(string markdown)
    {
        if (_player is not null) { _player.Stop(); _player = null; return "已停止朗讀"; }
        string plain = Markdown.Plain(string.Join("\n", MessageView.Split(markdown).Where(p => !p.IsCode).Select(p => p.Text)));
        if (plain.Length > 6000) plain = plain[..6000];
        using var synth = new Windows.Media.SpeechSynthesis.SpeechSynthesizer();
        var voices = Windows.Media.SpeechSynthesis.SpeechSynthesizer.AllVoices;
        bool chinese = plain.Any(c => c >= 0x4E00 && c <= 0x9FFF);
        var voice = chinese
            ? voices.FirstOrDefault(v => v.Language.StartsWith("zh-TW", StringComparison.OrdinalIgnoreCase)) ?? voices.FirstOrDefault(v => v.Language.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            : voices.FirstOrDefault(v => v.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase));
        if (voice is not null) synth.Voice = voice;
        using var stream = await synth.SynthesizeTextToStreamAsync(plain);
        var ms = new MemoryStream();
        await stream.AsStreamForRead().CopyToAsync(ms);
        ms.Position = 0;
        var player = new System.Media.SoundPlayer(ms);
        _player = player;
        _ = Task.Run(() =>
        {
            try { player.PlaySync(); } catch (Exception) { }
            if (_player == player) _player = null;
        });
        return chinese && voice is null ? "這台電腦沒有中文語音（設定 → 時間與語言 → 語音 可以新增）" : "朗讀中（再按一次停止）";
    }
}
