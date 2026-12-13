using Goo;

namespace Halawa;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        Application.Configure("Halawa", "0.1.0", "com.halawa.browser");
        var browser = new BrowserTabs(args.FirstOrDefault());
        try
        {
            Application.Run(new Window
            {
                Title = "Halawa",
                Size = new LayoutSize(1200, 800),
                MinSize = new LayoutSize(480, 320),
                Resizable = true,
                Theme = browser.Appearance.Preset.Create(),
                ThemeMode = browser.Appearance.Mode,
                Root = browser
            });
        }
        finally
        {
            browser.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }
}
