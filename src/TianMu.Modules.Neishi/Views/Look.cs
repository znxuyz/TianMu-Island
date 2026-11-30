using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TianMu.Modules.Neishi.Views;

/// <summary>「玄漆描金」的顏色與小元件。</summary>
internal static class Look
{
    public static Brush B(string key, Color fallback) => Application.Current?.TryFindResource(key) as Brush ?? Frozen(fallback);
    public static Brush Lacquer => B("XuanQiBrush", Color.FromRgb(0x14, 0x11, 0x0E));
    public static Brush Panel => Frozen(Color.FromRgb(0x1D, 0x18, 0x13));
    public static Brush Card => Frozen(Color.FromRgb(0x22, 0x1C, 0x16));
    public static Brush Gold => B("MiaoJinBrush", Color.FromRgb(0xC8, 0xA8, 0x69));
    public static Brush Moon => B("YueBaiBrush", Color.FromRgb(0xEC, 0xE6, 0xD8));
    public static Brush Secondary => Frozen(Color.FromArgb(0xB0, 0xEC, 0xE6, 0xD8));
    public static Brush Tertiary => Frozen(Color.FromArgb(0x78, 0xEC, 0xE6, 0xD8));
    public static Brush Hairline => Frozen(Color.FromArgb(0x22, 0xEC, 0xE6, 0xD8));
    public static Brush Cinnabar => B("ZhuShaBrush", Color.FromRgb(0xC0, 0x41, 0x2F));
    public static Brush Amber => Frozen(Color.FromRgb(0xD9, 0x9A, 0x3A));
    public static Brush Jade => Frozen(Color.FromRgb(0x6F, 0xA8, 0x8C));
    public static FontFamily Serif => Application.Current?.TryFindResource("SerifFont") as FontFamily ?? new FontFamily("serif");
    public static readonly FontFamily Sans = new("Microsoft JhengHei UI, Segoe UI");

    public static SolidColorBrush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    public static Button Button(string text, Action click, bool primary = false, string? tip = null)
    {
        var b = new Button
        {
            Content = text, ToolTip = tip, Cursor = System.Windows.Input.Cursors.Hand, Padding = new Thickness(12, 5, 12, 5),
            Foreground = primary ? Lacquer : Moon, Background = primary ? Gold : Brushes.Transparent,
            BorderBrush = primary ? Gold : Hairline, BorderThickness = new Thickness(1), FontFamily = Sans, FontSize = 13, Template = Flat(),
        };
        b.Click += (_, _) => click();
        return b;
    }

    private static ControlTemplate? _flat;

    private static ControlTemplate Flat()
    {
        if (_flat is not null) return _flat;
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        foreach (var (dp, path) in new (DependencyProperty, string)[] { (Border.BackgroundProperty, "Background"), (Border.BorderBrushProperty, "BorderBrush"), (Border.BorderThicknessProperty, "BorderThickness"), (Border.PaddingProperty, "Padding") })
            border.SetBinding(dp, new System.Windows.Data.Binding(path) { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(content);
        var t = new ControlTemplate(typeof(Button)) { VisualTree = border };
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(UIElement.OpacityProperty, 0.85));
        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.4));
        t.Triggers.Add(hover);
        t.Triggers.Add(disabled);
        t.Seal();
        return _flat = t;
    }

    public static TextBlock Text(string text, double size = 13.5, Brush? fg = null, bool bold = false) => new()
    {
        Text = text, FontSize = size, Foreground = fg ?? Moon, TextWrapping = TextWrapping.Wrap, FontFamily = Sans,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, LineHeight = size * 1.55,
    };

    public static TextBlock Heading(string text) => new()
    {
        Text = text, FontFamily = Serif, FontSize = 19, FontWeight = FontWeights.Bold, Foreground = Gold, Margin = new Thickness(0, 6, 0, 10),
    };

    public static Border CardOf(UIElement child, Brush? accent = null) => new()
    {
        Child = child, Background = Card, BorderBrush = accent ?? Hairline, BorderThickness = accent is null ? new Thickness(1) : new Thickness(3, 1, 1, 1),
        CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(0, 0, 0, 10),
    };

    public static Brush SeverityBrush(Engine.Severity s) => s switch
    {
        Engine.Severity.Critical => Cinnabar,
        Engine.Severity.Warning => Amber,
        Engine.Severity.Info => Gold,
        _ => Jade,
    };
}
