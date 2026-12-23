using Goo;

namespace Halawa;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        Application.Configure("Halawa", "0.1.0", "com.halawa.browser");
        using var iconData = typeof(Program).Assembly.GetManifestResourceStream("Halawa.WindowIcon.png")!;
        using var icon = ImageSource.FromStream(iconData);
        var browser = new BrowserTabs(args.FirstOrDefault());
        try
        {
            Application.Run(new Window
            {
                Title = "Halawa",
                Icon = icon,
                Size = new LayoutSize(1200, 800),
                MinSize = new LayoutSize(480, 320),
                Resizable = true,
                Theme = BrowserTheme.Create(browser.Appearance),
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
