using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace TianMu.Modules.Office.Views;

/// <summary>
/// 留影匣：所有截圖一格一格排好。
///   · 點選後 Ctrl+C 或「複製」：一張時複製圖片本身，多張時複製成檔案（可以一次貼進資料夾、聊天軟體）
///   · 直接拖出去就能放到 LINE、Word、資料夾⋯；Ctrl／Shift 多選後可以一起拖
///   · Ctrl+V 或拖進來：把別處的圖片收進留影匣暫存
///   · Delete：移到資源回收筒
/// </summary>
internal sealed class StashWindow : Window
{
    private static readonly Brush Lacquer = Frozen(Color.FromRgb(0x11, 0x12, 0x18));
    private static readonly Brush Panel = Frozen(Color.FromRgb(0x17, 0x18, 0x1F));
    private static readonly Brush Gold = Frozen(Color.FromRgb(0xC8, 0xA8, 0x69));
    private static readonly Brush Moon = Frozen(Color.FromRgb(0xEC, 0xE6, 0xD8));
    private static readonly Brush Dim = Frozen(Color.FromArgb(0x90, 0xEC, 0xE6, 0xD8));
    private static readonly Brush Hairline = Frozen(Color.FromArgb(0x26, 0xEC, 0xE6, 0xD8));

    private readonly ShotStash _stash;
    private readonly Action _snap;
    private readonly ListBox _list = new()
    {
        SelectionMode = SelectionMode.Extended, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
        Padding = new Thickness(12), AllowDrop = true,
    };
    private readonly TextBlock _status = new() { Foreground = Dim, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private Point? _dragStart;

    public StashWindow(ShotStash stash, Action snap)
    {
        _stash = stash;
        _snap = snap;
        Title = "留影匣";
        Width = 980;
        Height = 680;
        MinWidth = 520;
        MinHeight = 360;
        Background = Lacquer;
        FontFamily = new FontFamily("Microsoft JhengHei UI, Segoe UI");
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var root = new DockPanel();
        var bar = new WrapPanel { Margin = new Thickness(14, 12, 14, 10) };
        bar.Children.Add(Btn("截圖（Ctrl+Alt+S）", () => _snap(), primary: true));
        bar.Children.Add(Btn("貼上圖片", PasteFromClipboard, tip: "把剪貼簿裡的圖片收進來（Ctrl+V）"));
        bar.Children.Add(Btn("加入檔案…", AddFiles));
        bar.Children.Add(Btn("複製", CopySelected, tip: "一張：複製圖片；多張：複製成檔案（Ctrl+C）"));
        bar.Children.Add(Btn("另存…", SaveSelected));
        bar.Children.Add(Btn("刪除", DeleteSelected, tip: "移到資源回收筒（Delete）"));
        bar.Children.Add(Btn("開啟資料夾", () => Open(_stash.Directory)));
        bar.Children.Add(_status);
        var top = new Border { Child = bar, BorderBrush = Hairline, BorderThickness = new Thickness(0, 0, 0, 1), Background = Panel };
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);

        var hint = new TextBlock
        {
            Text = "點選後拖出去就能貼到聊天軟體、文件或資料夾；Ctrl／Shift 可以多選。按兩下用看圖程式開啟。",
            Foreground = Dim, FontSize = 12, Margin = new Thickness(16, 6, 16, 8),
        };
        DockPanel.SetDock(hint, Dock.Bottom);
        root.Children.Add(hint);

        var panel = new FrameworkElementFactory(typeof(WrapPanel));
        _list.ItemsPanel = new ItemsPanelTemplate(panel);
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.ItemContainerStyle = TileStyle();
        _list.SelectionChanged += (_, _) => UpdateStatus();
        _list.MouseDoubleClick += (_, _) => { if (_list.SelectedItem is ListBoxItem { Tag: string p }) Open(p); };
        _list.PreviewMouseLeftButtonDown += (_, e) => _dragStart = e.GetPosition(_list);
        _list.PreviewMouseMove += OnDragMove;
        _list.Drop += OnDrop;
        _list.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.Bitmap) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        _list.ContextMenu = Menu(("複製", CopySelected), ("另存…", SaveSelected), ("用看圖程式開啟", () => { if (Selected().FirstOrDefault() is { } p) Open(p); }),
            ("在資料夾中顯示", () => { if (Selected().FirstOrDefault() is { } p) Open("/select,\"" + p + "\"", "explorer.exe"); }), ("刪除", DeleteSelected));
        root.Children.Add(_list);
        Content = root;

        PreviewKeyDown += OnKey;
        Activated += (_, _) => Reload();
        Reload();
    }

    public void BringToFront()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, Activate);
    }

    // ═══════════════════════ 清單 ═══════════════════════

    public void Reload()
    {
        var keep = Selected().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = _stash.List();
        var existing = _list.Items.OfType<ListBoxItem>().ToDictionary(i => (string)i.Tag, StringComparer.OrdinalIgnoreCase);
        _list.Items.Clear();
        foreach (var f in files)
        {
            var item = existing.TryGetValue(f.FullName, out var old) ? old : Tile(f);
            _list.Items.Add(item);
            if (keep.Contains(f.FullName)) item.IsSelected = true;
        }
        UpdateStatus();
    }

    private static ListBoxItem Tile(FileInfo f)
    {
        var image = new Image { Width = 200, Height = 130, Stretch = Stretch.Uniform };
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;   // 讀進記憶體，不鎖住檔案（才能刪除）
            bmp.DecodePixelWidth = 400;
            bmp.UriSource = new Uri(f.FullName);
            bmp.EndInit();
            bmp.Freeze();
            image.Source = bmp;
        }
        catch (Exception) { }
        var stack = new StackPanel();
        stack.Children.Add(new Border { Background = Frozen(Color.FromRgb(0x0A, 0x0B, 0x0E)), CornerRadius = new CornerRadius(4), Child = image });
        stack.Children.Add(new TextBlock { Text = f.LastWriteTime.ToString("M/d HH:mm:ss"), Foreground = Dim, FontSize = 11.5, Margin = new Thickness(2, 5, 0, 0) });
        return new ListBoxItem { Content = stack, Tag = f.FullName, ToolTip = f.Name };
    }

    private IEnumerable<string> Selected() => _list.SelectedItems.OfType<ListBoxItem>().Select(i => (string)i.Tag).Where(File.Exists);

    private void UpdateStatus()
    {
        int n = _list.Items.Count, sel = _list.SelectedItems.Count;
        _status.Text = n == 0 ? "還沒有截圖：按 Ctrl+Alt+S 開始" : sel > 0 ? $"共 {n} 張，選了 {sel} 張" : $"共 {n} 張";
    }

    // ═══════════════════════ 動作 ═══════════════════════

    private void CopySelected()
    {
        var files = Selected().ToList();
        if (files.Count == 0) { _status.Text = "先點選要複製的圖"; return; }
        try
        {
            var data = new DataObject();
            var list = new StringCollection();
            list.AddRange(files.ToArray());
            data.SetFileDropList(list);
            if (files.Count == 1)
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(files[0]);
                bmp.EndInit();
                data.SetImage(bmp);   // 貼到聊天軟體、文件是圖片；貼到資料夾是檔案
            }
            Clipboard.SetDataObject(data, copy: true);
            _status.Text = files.Count == 1 ? "已複製圖片" : $"已複製 {files.Count} 張（貼到資料夾或聊天軟體）";
        }
        catch (Exception e) { _status.Text = "複製失敗：" + e.Message; }
    }

    private void PasteFromClipboard()
    {
        try
        {
            if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } img)
            {
                _stash.Save(img);
                Reload();
                _status.Text = "已收進留影匣";
            }
            else if (Clipboard.ContainsFileDropList())
            {
                int n = 0;
                foreach (string? f in Clipboard.GetFileDropList())
                    if (f is not null && ShotStash.IsImage(f) && !IsInStash(f)) { _stash.Import(f); n++; }
                Reload();
                _status.Text = n > 0 ? $"已收進 {n} 張" : "剪貼簿裡沒有圖片";
            }
            else _status.Text = "剪貼簿裡沒有圖片";
        }
        catch (Exception e) { _status.Text = "加入失敗：" + e.Message; }
    }

    private void AddFiles()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "加入圖片", Filter = "圖片|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp" };
        if (dlg.ShowDialog(this) != true) return;
        foreach (var f in dlg.FileNames) try { _stash.Import(f); } catch (IOException) { }
        Reload();
    }

    private void SaveSelected()
    {
        var files = Selected().ToList();
        if (files.Count == 0) { _status.Text = "先點選要另存的圖"; return; }
        if (files.Count == 1)
        {
            var dlg = new Microsoft.Win32.SaveFileDialog { FileName = Path.GetFileName(files[0]), Filter = "圖片|*" + Path.GetExtension(files[0]), Title = "另存圖片" };
            if (dlg.ShowDialog(this) == true) try { File.Copy(files[0], dlg.FileName, overwrite: true); _status.Text = "已另存"; } catch (IOException e) { _status.Text = e.Message; }
            return;
        }
        var folder = new Microsoft.Win32.OpenFolderDialog { Title = $"選擇要存放 {files.Count} 張圖的資料夾" };
        if (folder.ShowDialog(this) != true) return;
        foreach (var f in files)
            try { File.Copy(f, Path.Combine(folder.FolderName, Path.GetFileName(f)), overwrite: false); } catch (IOException) { }
        _status.Text = $"已另存 {files.Count} 張到 {folder.FolderName}";
    }

    private void DeleteSelected()
    {
        var files = Selected().ToList();
        if (files.Count == 0) return;
        if (MessageBox.Show(this, $"把 {files.Count} 張圖移到資源回收筒？", "留影匣", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        Recycle(files);
        Reload();
    }

    private bool IsInStash(string path) =>
        string.Equals(Path.GetDirectoryName(Path.GetFullPath(path))?.TrimEnd('\\'), Path.GetFullPath(_stash.Directory).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    // ═══════════════════════ 拖放與鍵盤 ═══════════════════════

    private void OnDragMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragStart is not { } start) return;
        var pos = e.GetPosition(_list);
        if (Math.Abs(pos.X - start.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(pos.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        // 拖的是選取的那幾張（若在沒選的圖上開始拖，就拖那一張）
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(_list, d) is ListBoxItem item && !item.IsSelected)
        {
            _list.SelectedItems.Clear();
            item.IsSelected = true;
        }
        var files = Selected().ToArray();
        if (files.Length == 0) return;
        _dragStart = null;
        var data = new DataObject(DataFormats.FileDrop, files);
        DragDrop.DoDragDrop(_list, data, DragDropEffects.Copy);
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            int n = 0;
            foreach (var f in files.Where(ShotStash.IsImage).Where(f => !IsInStash(f))) { try { _stash.Import(f); n++; } catch (IOException) { } }
            if (n > 0) { Reload(); _status.Text = $"已收進 {n} 張"; }
        }
        else if (e.Data.GetData(DataFormats.Bitmap) is BitmapSource bmp) { _stash.Save(bmp); Reload(); }
        e.Handled = true;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (ctrl && e.Key == Key.C) { CopySelected(); e.Handled = true; }
        else if (ctrl && e.Key == Key.V) { PasteFromClipboard(); e.Handled = true; }
        else if (ctrl && e.Key == Key.A) { _list.SelectAll(); e.Handled = true; }
        else if (e.Key == Key.Delete) { DeleteSelected(); e.Handled = true; }
        else if (e.Key == Key.Escape) { Close(); e.Handled = true; }
    }

    // ═══════════════════════ 小工具 ═══════════════════════

    private void Open(string target, string? exe = null)
    {
        try { Process.Start(exe is null ? new ProcessStartInfo(target) { UseShellExecute = true } : new ProcessStartInfo(exe, target) { UseShellExecute = true }); }
        catch (Exception e) { _status.Text = "無法開啟：" + e.Message; }
    }

    private static Button Btn(string text, Action click, bool primary = false, string? tip = null)
    {
        var b = new Button
        {
            Content = text, ToolTip = tip, Margin = new Thickness(0, 0, 8, 4), Padding = new Thickness(12, 5, 12, 5), Cursor = Cursors.Hand,
            Foreground = primary ? Lacquer : Moon, Background = primary ? Gold : Brushes.Transparent, BorderBrush = primary ? Gold : Hairline, BorderThickness = new Thickness(1),
        };
        b.Click += (_, _) => click();
        return b;
    }

    private static ContextMenu Menu(params (string Label, Action Click)[] items)
    {
        var m = new ContextMenu();
        foreach (var (label, click) in items)
        {
            var mi = new MenuItem { Header = label };
            mi.Click += (_, _) => click();
            m.Items.Add(mi);
        }
        return m;
    }

    private static Style TileStyle()
    {
        var s = new Style(typeof(ListBoxItem));
        s.Setters.Add(new Setter(MarginProperty, new Thickness(6)));
        s.Setters.Add(new Setter(PaddingProperty, new Thickness(8)));
        s.Setters.Add(new Setter(BackgroundProperty, Panel));
        s.Setters.Add(new Setter(BorderBrushProperty, Hairline));
        s.Setters.Add(new Setter(BorderThicknessProperty, new Thickness(1)));
        s.Setters.Add(new Setter(CursorProperty, Cursors.Hand));
        var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(BorderBrushProperty, Gold));
        selected.Setters.Add(new Setter(BorderThicknessProperty, new Thickness(2)));
        s.Triggers.Add(selected);
        return s;
    }

    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    // 移到資源回收筒（可以找回來）
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public nint hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public nint hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    private static void Recycle(IEnumerable<string> files)
    {
        const uint FO_DELETE = 3;
        const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400;
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = string.Join("\0", files) + "\0\0",
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI,
        };
        _ = SHFileOperation(ref op);
    }
}
