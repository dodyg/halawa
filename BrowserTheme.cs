using Goo;

namespace Halawa;

internal static class BrowserTheme
{
    public static Theme Create()
    {
        var theme = new Theme();
        theme.SetClass("browser-surface", new Style { BackgroundColor = Color.White });
        theme.SetClass("browser-toolbar", new Style
        {
            BackgroundColor = Color.Rgb(236, 242, 248), Padding = 10, Gap = 6
        });
        theme.SetClass("browser-error", new Style { BackgroundColor = Color.Rgb(252, 236, 232), Padding = 10 });
        theme.SetClass("browser-error-text", new Style { Color = Color.Rgb(126, 39, 33), FontSize = 13 });
        theme.SetClass("browser-start", new Style { BackgroundColor = Color.Rgb(246, 249, 252), Gap = 10 });
        theme.SetClass("browser-start-title", new Style { Color = Color.Rgb(20, 38, 56), FontSize = 46 });
        theme.SetClass("browser-start-caption", new Style { Color = Color.Rgb(69, 88, 107), FontSize = 16 });
        return theme;
    }
}
