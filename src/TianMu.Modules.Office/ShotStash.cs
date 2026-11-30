using System.IO;
using System.Windows.Media.Imaging;

namespace TianMu.Modules.Office;

/// <summary>
/// 留影匣：截圖與收進來的圖片存在「圖片\天幕截圖」，一張一個 PNG 檔；關掉天幕島也還在，隨時可以拖出去用。
/// </summary>
public sealed class ShotStash(string directory)
{
    public static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp"];

    public string Directory { get; } = directory;

    public static ShotStash Default() =>
        new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "天幕截圖"));

    /// <summary>依時間取檔名：「2026-11-30 14.05.33.png」；同一秒有兩張就加 -2、-3（純邏輯，方便測試）。</summary>
    public static string FileName(DateTime at, Func<string, bool> exists)
    {
        string stem = at.ToString("yyyy-MM-dd HH.mm.ss", System.Globalization.CultureInfo.InvariantCulture);
        string name = stem + ".png";
        for (int i = 2; exists(name); i++) name = $"{stem}-{i}.png";
        return name;
    }

    public string Save(BitmapSource image, DateTime? at = null)
    {
        System.IO.Directory.CreateDirectory(Directory);
        string path = Path.Combine(Directory, FileName(at ?? DateTime.Now, n => File.Exists(Path.Combine(Directory, n))));
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(image));
        using (var fs = File.Create(path)) enc.Save(fs);
        return path;
    }

    /// <summary>收進一個現有的圖檔（複製一份，原檔不動）。</summary>
    public string Import(string file)
    {
        System.IO.Directory.CreateDirectory(Directory);
        string ext = Path.GetExtension(file).ToLowerInvariant();
        string stem = Path.GetFileNameWithoutExtension(file);
        string target = Path.Combine(Directory, stem + ext);
        for (int i = 2; File.Exists(target); i++) target = Path.Combine(Directory, $"{stem}-{i}{ext}");
        File.Copy(file, target);
        return target;
    }

    /// <summary>新的在前面。</summary>
    public List<FileInfo> List()
    {
        if (!System.IO.Directory.Exists(Directory)) return [];
        return new DirectoryInfo(Directory).EnumerateFiles()
            .Where(f => ImageExtensions.Contains(f.Extension.ToLowerInvariant()))
            .OrderByDescending(f => f.LastWriteTime).ToList();
    }

    public static bool IsImage(string path) => ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());
}
