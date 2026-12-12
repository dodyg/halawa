using Goo;

namespace Halawa;

internal static class BrowserTheme
{
    public static Theme Create()
    {
        var theme = CreatePalette(
            SystemTheme.Light,
            Color.Parse("#FFFFFF"), Color.Parse("#F5F7FA"), Color.Parse("#E6EBF2"), Color.Parse("#D8E0EA"),
            Color.Parse("#17263B"), Color.Parse("#4B5B70"), Color.Parse("#FFF0ED"), Color.Parse("#842E29"));
        theme.Dark = CreatePalette(
            SystemTheme.Dark,
            Color.Parse("#171D27"), Color.Parse("#232B38"), Color.Parse("#1B222E"), Color.Parse("#40506A"),
            Color.Parse("#F1F5FA"), Color.Parse("#BCC9D9"), Color.Parse("#432729"), Color.Parse("#FFD5CF"));
        return theme;
    }

    private static Theme CreatePalette(SystemTheme frame, Color surface, Color chrome, Color strip, Color border, Color ink,
        Color muted, Color errorSurface, Color errorInk)
    {
        var theme = new Theme { FrameTheme = frame };
        theme.SetColor("canvas", surface);
        theme.SetColor("panel", chrome);
        theme.SetColor("field", surface);
        theme.SetColor("border", border);
        theme.SetColor("text", ink);
        theme.SetColor("muted-text", muted);
        theme.SetClass("browser-surface", new Style { BackgroundColor = surface });
        theme.SetClass("browser-tab-strip", new Style { BackgroundColor = strip, Padding = 4, Gap = 4 });
        theme.SetClass("browser-active-tab", new Style { BackgroundColor = chrome, BorderRadius = 8 });
        theme.SetClass("browser-toolbar", new Style
        {
            BackgroundColor = chrome, Padding = 8, Gap = 4, BorderColor = border, BorderWidth = Edges.Only(bottom: 1)
        });
        theme.SetClass("browser-panel", new Style
        {
            BackgroundColor = surface, Padding = 8, Gap = 4, BorderColor = border, BorderWidth = Edges.Only(bottom: 1)
        });
        theme.SetClass("browser-help", new Style { Color = muted, FontSize = 13, Padding = 6 });
        theme.SetClass("browser-panel-title", new Style { Color = ink, FontSize = 14 });
        theme.SetClass("browser-error", new Style { BackgroundColor = errorSurface, Padding = 8, Gap = 6 });
        theme.SetClass("browser-error-text", new Style { Color = errorInk, FontSize = 13 });
        theme.SetClass("browser-start", new Style { BackgroundColor = chrome, Gap = 8, Padding = 16 });
        theme.SetClass("browser-start-title", new Style { Color = ink, FontSize = 38 });
        theme.SetClass("browser-start-caption", new Style { Color = muted, FontSize = 15 });
        return theme;
    }
}
