using Goo;

namespace Halawa;

internal sealed record Palette(int Surface, int Chrome, int Strip, int Border, int Ink, int Muted, int Accent);

internal sealed record BrowserTheme(string Name, Palette Light, Palette Dark)
{
    public static IReadOnlyList<BrowserTheme> Presets { get; } =
    [
        new("Slate",
            new(0xFFFFFF, 0xF5F7FA, 0xE6EBF2, 0xD8E0EA, 0x17263B, 0x4B5B70, 0x295DB9),
            new(0x171D27, 0x232B38, 0x1B222E, 0x40506A, 0xF1F5FA, 0xBCC9D9, 0x93BCFF)),
        new("Lagoon",
            new(0xFBFFFE, 0xE8F7F5, 0xCCEAE7, 0xA6CECA, 0x113A40, 0x39656A, 0x006F72),
            new(0x0B2026, 0x123038, 0x091C21, 0x345C60, 0xE3FAF7, 0xA0CECA, 0x57DFCD)),
        new("Orchard",
            new(0xFEFFF9, 0xF0F5E6, 0xDFE9CF, 0xBED0AD, 0x23351D, 0x536548, 0x416B23),
            new(0x171F16, 0x243021, 0x121B11, 0x485E3D, 0xEFF8E2, 0xBACDA6, 0xB0DB7C)),
        new("Saffron",
            new(0xFFFCF6, 0xFFF2DB, 0xF6E0BB, 0xDEBF94, 0x40291A, 0x765337, 0xA34113),
            new(0x251B16, 0x36271E, 0x1E1512, 0x6B4931, 0xFFF2DB, 0xE2C1A0, 0xFFB569)),
        new("Iris",
            new(0xFEFCFF, 0xF3EEFF, 0xE6DDF8, 0xCBBDE5, 0x302242, 0x65517D, 0x7041AF),
            new(0x20192E, 0x30243F, 0x191325, 0x574571, 0xF7F0FF, 0xCCBBE2, 0xCCA6FF))
    ];

    public static Theme Create(Appearance appearance)
    {
        var theme = CreatePalette(SystemTheme.Light, appearance.Preset.Light, appearance);
        theme.Dark = CreatePalette(SystemTheme.Dark, appearance.Preset.Dark, appearance);
        return theme;
    }

    private static Theme CreatePalette(SystemTheme frame, Palette palette, Appearance appearance)
    {
        var dark = frame == SystemTheme.Dark;
        var surface = Color.Hex(palette.Surface);
        var chrome = Color.Hex(palette.Chrome);
        var strip = Color.Hex(palette.Strip);
        var border = Color.Hex(palette.Border);
        var ink = Color.Hex(palette.Ink);
        var muted = Color.Hex(palette.Muted);
        var accent = Color.Hex(palette.Accent);
        var errorSurface = Color.Hex(dark ? 0x432729 : 0xFFF0ED);
        var errorInk = Color.Hex(dark ? 0xFFD5CF : 0x842E29);
        var size = appearance.FontSize;
        var gap = appearance.Spacing switch { UiSpacing.Compact => 2, UiSpacing.Roomy => 6, _ => 4 };
        var height = size + 10 + 2 * gap;
        var radius = appearance.Corners switch { UiCorners.Square => 0, UiCorners.Round => height / 2, _ => 6 };
        var theme = new Theme
        {
            FrameTheme = frame, BackgroundColor = surface, Color = ink,
            FontFamily = appearance.FontFamily, FontSize = size
        };
        theme.SetMetric("font-size", size);
        theme.SetMetric("caption-font-size", size - 2);
        theme.SetMetric("heading-font-size", size + 4);
        theme.SetMetric("control-height", height);
        theme.SetMetric("control-radius", radius);
        theme.SetMetric("panel-radius", radius);
        theme.SetMetric("control-padding", 8 + gap);
        theme.SetMetric("control-gap", 4 + gap);
        theme.SetMetric("spacing", gap);
        theme.SetColor("accent", accent);
        theme.SetColor("on-accent", dark ? surface : Color.White);
        theme.SetColor("accent-hover", Color.Lerp(accent, ink, 0.14));
        theme.SetColor("accent-pressed", Color.Lerp(accent, ink, 0.28));
        theme.SetColor("focus", accent);
        theme.SetColor("hover", Color.Lerp(chrome, accent, 0.12));
        theme.SetColor("pressed", Color.Lerp(chrome, accent, 0.22));
        theme.SetColor("selected", Color.Lerp(chrome, accent, 0.18));
        theme.SetColor("disabled-text", Color.Lerp(muted, chrome, 0.32));
        theme.SetColor("input-border", border);
        theme.SetColor("canvas", surface);
        theme.SetColor("panel", chrome);
        theme.SetColor("field", surface);
        theme.SetColor("border", border);
        theme.SetColor("text", ink);
        theme.SetColor("muted-text", muted);
        theme.SetClass("browser-surface", new Style { BackgroundColor = surface });
        theme.SetClass("browser-tab-strip", new Style { BackgroundColor = strip, Padding = gap, Gap = gap });
        theme.SetClass("browser-active-tab", new Style { BackgroundColor = chrome, BorderRadius = radius });
        theme.SetClass("browser-toolbar", new Style
        {
            BackgroundColor = chrome, Padding = 2 * gap, Gap = gap, BorderColor = border, BorderWidth = Edges.Only(bottom: 1)
        });
        theme.SetClass("browser-panel", new Style
        {
            BackgroundColor = surface, Padding = 2 * gap, Gap = gap, BorderColor = border, BorderWidth = Edges.Only(bottom: 1)
        });
        theme.SetClass("browser-stepper", new Style
        {
            BackgroundColor = chrome, BorderRadius = radius, BorderColor = border, BorderWidth = 1,
            FlexDirection = FlexDirection.Row, AlignItems = AlignItems.Center
        });
        theme.SetClass("browser-help", new Style { Color = muted, FontSize = size - 1, Padding = 6 });
        theme.SetClass("browser-link-preview", new Style
        {
            BackgroundColor = chrome, Padding = 6, BorderColor = border, BorderWidth = 1
        });
        theme.SetClass("browser-link-preview-text", new Style { Color = ink, FontSize = size - 1 });
        theme.SetClass("browser-panel-title", new Style { Color = ink, FontSize = size, FontWeight = 600 });
        theme.SetClass("browser-error", new Style { BackgroundColor = errorSurface, Padding = 8, Gap = 6 });
        theme.SetClass("browser-error-text", new Style { Color = errorInk, FontSize = size - 1 });
        theme.SetClass("browser-start", new Style { BackgroundColor = chrome, Gap = 8, Padding = 16 });
        theme.SetClass("browser-start-title", new Style { Color = accent, FontSize = size + 24 });
        theme.SetClass("browser-start-caption", new Style { Color = muted, FontSize = size + 1 });
        return theme;
    }
}
