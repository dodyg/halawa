using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using Goo;
using Goo.Embedding;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Halawa.Tests;

/// <summary>
/// Drives the browser window without a display through Goo's HeadlessWindowHost.
/// Halawa draws with the Windows system fonts, so no fonts are registered here. The picture test
/// draws no text, so system fonts cannot change its picture between machines.
/// </summary>
public class HeadlessBrowserTests
{
    private const int Width = 1200, Height = 800;

    [Test]
    public async Task StartPageShowsAddressAndCaption()
    {
        await using var browser = new Browser();
        var host = browser.Host;

        await Assert.That(host.Find(AccessibilityRole.Text, "Halawa")).IsNotNull();
        await Assert.That(host.Find(AccessibilityRole.Status)!.Value).IsEqualTo("Enter a web address or press Ctrl+L.");
        await Assert.That(host.Find(AccessibilityRole.TextInput, "Address")!.Value).IsEqualTo("");
        await Assert.That(host.Find(AccessibilityRole.Button, "Go to address")!.Disabled).IsTrue();
    }

    [Test]
    public async Task InvalidAddressShowsErrorThatCanBeDismissed()
    {
        await using var browser = new Browser();
        var host = browser.Host;
        const string message = "Enter a web address such as https://example.com/.";

        host.Click(AccessibilityRole.TextInput, "Address");
        host.TypeText("not an address");
        await Assert.That(host.Find(AccessibilityRole.Button, "Go to address")!.Disabled).IsFalse();
        host.Click(AccessibilityRole.Button, "Go to address");
        await Assert.That(host.Find(AccessibilityRole.Alert)!.Value).IsEqualTo(message);

        host.Click(AccessibilityRole.Button, "Dismiss message");
        await Assert.That(host.Find(AccessibilityRole.Alert)).IsNull();
    }

    [Test]
    public async Task AboutDialogListsProjectsAndCloses()
    {
        await using var browser = new Browser();
        var host = browser.Host;

        host.Click(AccessibilityRole.Button, "Browser menu");
        host.Click(AccessibilityRole.MenuItem, "About Halawa");
        await Assert.That(host.Find(AccessibilityRole.Dialog, "About Halawa")).IsNotNull();
        await Assert.That(host.Find(AccessibilityRole.Button, "Open Goo on GitHub")).IsNotNull();
        await Assert.That(host.Find(AccessibilityRole.Button, "Open Starling on GitHub")).IsNotNull();

        host.Click(AccessibilityRole.Button, "Close");
        await Assert.That(host.Find(AccessibilityRole.Dialog, "About Halawa")).IsNull();
    }

    [Test]
    public async Task AppearancePanelShowsChoicesAndCloses()
    {
        await using var browser = new Browser();
        var host = browser.Host;

        host.Click(AccessibilityRole.Button, "Browser menu");
        host.Click(AccessibilityRole.MenuItem, "Appearance");
        await Assert.That(host.Find(AccessibilityRole.Button, "Decrease text size")).IsNotNull();
        await Assert.That(host.Find(AccessibilityRole.Button, "Increase text size")).IsNotNull();
        foreach (var preset in BrowserTheme.Presets)
            await Assert.That(host.Find(AccessibilityRole.Button, preset.Name)).IsNotNull();

        host.Click(AccessibilityRole.Button, "Close panel");
        await Assert.That(host.Find(AccessibilityRole.Button, "Close panel")).IsNull();
        await Assert.That(host.Find(AccessibilityRole.Button, "Decrease text size")).IsNull();
    }

    [Test]
    public async Task EnteringAnAddressLoadsTheLocalPage()
    {
        await using var site = new LocalSite("<html><head><title>Halawa test page</title></head><body><h1>Hello</h1></body></html>");
        await using var browser = new Browser();
        var host = browser.Host;

        host.Click(AccessibilityRole.TextInput, "Address");
        host.TypeText(site.Address);
        host.Input.KeyPress(Key.Enter, KeyModifiers.None);
        host.Input.KeyRelease(Key.Enter);
        host.RenderFrame();

        await RenderUntil(host, () => host.Find(AccessibilityRole.Tab, "Halawa test page") is not null);
        await Assert.That(host.Find(AccessibilityRole.TextInput, "Address")!.Value).IsEqualTo(site.Address);
        await Assert.That(host.Find(AccessibilityRole.Button, "Reload")!.Disabled).IsFalse();
        await Assert.That(host.Find(AccessibilityRole.Button, "Back")!.Disabled).IsTrue();
        await Assert.That(host.Find(AccessibilityRole.Button, "Forward")!.Disabled).IsTrue();
    }

    [Test]
    public async Task NewTabStartsEmptyAndKeepsTheLoadedPage()
    {
        await using var site = new LocalSite("<html><head><title>Halawa test page</title></head><body>Hello</body></html>");
        await using var browser = new Browser(site.Address);
        var host = browser.Host;
        await RenderUntil(host, () => host.Find(AccessibilityRole.Tab, "Halawa test page") is not null);

        host.Click(AccessibilityRole.Button, "New tab");
        await Assert.That(host.Find(AccessibilityRole.Tab, "New tab")).IsNotNull();
        await Assert.That(host.Find(AccessibilityRole.TextInput, "Address")!.Value).IsEqualTo("");

        host.Click(AccessibilityRole.Tab, "Halawa test page");
        await Assert.That(host.Find(AccessibilityRole.TextInput, "Address")!.Value).IsEqualTo(site.Address);

        host.Click(AccessibilityRole.Button, "Close New tab");
        await Assert.That(host.Find(AccessibilityRole.Tab, "New tab")).IsNull();
        await Assert.That(host.Find(AccessibilityRole.Tab, "Halawa test page")).IsNotNull();
    }

    [Test]
    public async Task PaletteSampleMatchesTheCommittedPicture()
    {
        using var host = new HeadlessWindowHost(new PaletteSample(), 160, 80);
        AssertPicture(host.Capture(), "palette-sample.png");
    }

    private static async Task RenderUntil(HeadlessWindowHost host, Func<bool> condition)
    {
        var reached = SpinWait.SpinUntil(() =>
        {
            host.RenderFrame();
            return condition();
        }, TimeSpan.FromSeconds(10));
        if (!reached)
            Assert.Fail("The window did not reach the expected state within 10 seconds.");
    }

    private static void AssertPicture(WindowCapture actual, string name, [CallerFilePath] string source = "")
    {
        var path = Path.Combine(Path.GetDirectoryName(source)!, "Pictures", name);
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            actual.SavePng(path);
            Assert.Fail($"Saved {path}. Check it, then run again.");
        }

        using var expected = ImageSource.FromFile(path)!;
        var pixels = new byte[expected.Width * expected.Height * 4];
        expected.CopyPixels(pixels);
        if (actual.Width == expected.Width && actual.Height == expected.Height && actual.Pixels.AsSpan().SequenceEqual(pixels))
            return;

        var changed = path + ".actual.png";
        actual.SavePng(changed);
        Assert.Fail($"The picture changed. Compare {path} with {changed}.");
    }

    /// <summary>
    /// A Halawa window as Program.Main runs it: the browser tabs in a window with the saved appearance.
    /// </summary>
    private sealed class Browser : IAsyncDisposable
    {
        private readonly BrowserTabs tabs;
        public HeadlessWindowHost Host { get; }

        public Browser(string? address = null)
        {
            tabs = new BrowserTabs(address);
            Host = new HeadlessWindowHost(tabs, Width, Height);
            var window = Host.Window ?? throw new InvalidOperationException("The headless host opened no window.");
            window.Theme = BrowserTheme.Create(tabs.Appearance);
            window.ThemeMode = tabs.Appearance.Mode;
            Host.RenderFrame();
        }

        public async ValueTask DisposeAsync()
        {
            Host.Dispose();
            await tabs.DisposeAsync();
        }
    }

    /// <summary>
    /// Draws the default palette without text, so the captured picture is the same on every machine.
    /// </summary>
    private sealed class PaletteSample : Cell
    {
        protected override Blob Build()
        {
            var theme = BrowserTheme.Create(Appearance.Default);
            return new Container
            {
                Width = Length.Percent(100), Height = Length.Percent(100),
                BackgroundColor = theme.BackgroundColor, Padding = 12, Gap = 8, FlexDirection = FlexDirection.Row,
                Children =
                [
                    new Container { Width = 40, Height = 40, BackgroundColor = theme.GetColor("accent", default) },
                    new Container { Width = 40, Height = 40, BackgroundColor = theme.GetColor("muted-text", default) }
                ]
            };
        }
    }

    /// <summary>
    /// Serves one HTML page on loopback, because the browser window's transport uses the network directly.
    /// </summary>
    private sealed class LocalSite : IAsyncDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stop = new();
        private readonly Task loop;
        private readonly byte[] response;

        public string Address { get; }

        public LocalSite(string html)
        {
            var body = Encoding.UTF8.GetBytes(html);
            response =
            [
                .. Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"),
                .. body
            ];
            listener.Start();
            Address = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";
            loop = Task.Run(AcceptAsync);
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    using var client = await listener.AcceptTcpClientAsync(stop.Token);
                    try { await RespondAsync(client); }
                    catch (IOException) { /* The page or the test closed the connection first. */ }
                }
            }
            catch (Exception error) when (error is OperationCanceledException or SocketException or ObjectDisposedException) { }
        }

        private async Task RespondAsync(TcpClient client)
        {
            var stream = client.GetStream();
            var request = new byte[8192];
            var filled = 0;
            while (filled < request.Length)
            {
                var read = await stream.ReadAsync(request.AsMemory(filled), stop.Token);
                if (read == 0)
                    break;
                filled += read;
                if (Encoding.ASCII.GetString(request, 0, filled).Contains("\r\n\r\n", StringComparison.Ordinal))
                    break;
            }
            await stream.WriteAsync(response, stop.Token);
            await stream.FlushAsync(stop.Token);
        }

        public async ValueTask DisposeAsync()
        {
            await stop.CancelAsync();
            listener.Stop();
            await loop;
            stop.Dispose();
        }
    }
}
