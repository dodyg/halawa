using System.Threading.Channels;
using Goo;
using Starling.Engine;

namespace Halawa;

internal sealed class BrowserPage
{
    private readonly Channel<Func<PageSession, CancellationToken, Task>> commands =
        Channel.CreateUnbounded<Func<PageSession, CancellationToken, Task>>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = true
        });
    private PageSession? session;
    private int frameQueued;
    private int moveQueued;
    private ViewportSize viewport = new(800, 600);
    private double deviceScale = 1;
    private PageInfo? lastInfo;
    private readonly Action<PageInfo> observe;
    private readonly Action<string> reportError;

    public BrowserPage(Action<PageInfo> observe, Action<string> reportError, Action<BonBonAction> bonBonAction)
    {
        this.observe = observe;
        this.reportError = reportError;
        BonBon = new BonBonTransport(BonBonProfile.Shared, bonBonAction);
    }

    public DynamicImageSource Image { get; } = new();
    public BonBonTransport BonBon { get; }
    public bool Stop() => Volatile.Read(ref session)?.Stop() == true;

    public bool Send(Func<PageSession, CancellationToken, Task> command) => commands.Writer.TryWrite(command);

    public void Move(Point point)
    {
        // Keep high-rate motion from accumulating behind a network or script operation.
        if (Interlocked.Exchange(ref moveQueued, 1) != 0)
            return;

        Send(async (page, token) =>
        {
            try { await page.MoveAsync(point.X, point.Y, token); }
            finally { Volatile.Write(ref moveQueued, 0); }
        });
    }

    public void Frame(ViewportSize size, double scale)
    {
        if (Interlocked.Exchange(ref frameQueued, 1) != 0)
            return;

        Send(async (page, token) =>
        {
            try
            {
                if (deviceScale != scale)
                {
                    await page.SetDeviceScaleAsync(scale, token);
                    deviceScale = scale;
                }
                if (viewport != size)
                {
                    await page.ResizeAsync(size, token);
                    viewport = size;
                }

                var state = lastInfo?.Url is null
                    ? await page.GetStateAsync(token)
                    : await page.AdvanceAsync(token);
                var info = new PageInfo(BonBon.Address(state.Url)?.AbsoluteUri ?? state.Url, state.Title,
                    state.CanGoBack, state.CanGoForward, state.Loading, state.Cursor, BonBon.Info(state.Url));
                if (state.Url is not null && await page.NeedsRenderAsync(token))
                {
                    using var frame = await page.RenderAsync(token);
                    Publish(frame.Width, frame.Height, frame.Rgba);
                }
                if (lastInfo != info)
                {
                    lastInfo = info;
                    observe(info);
                }
            }
            finally { Volatile.Write(ref frameQueued, 0); }
        });
    }

    private void Publish(int width, int height, byte[] pixels)
    {
        // Starling returns straight RGBA. Goo's texture upload expects premultiplied RGBA.
        for (var offset = 0; offset < pixels.Length; offset += 4)
        {
            var alpha = pixels[offset + 3];
            if (alpha == 255)
                continue;

            pixels[offset] = (byte)((pixels[offset] * alpha + 127) / 255);
            pixels[offset + 1] = (byte)((pixels[offset + 1] * alpha + 127) / 255);
            pixels[offset + 2] = (byte)((pixels[offset + 2] * alpha + 127) / 255);
        }
        Image.PublishTransfer(width, height, pixels, static () => { });
    }

    public async Task RunAsync(CancellationToken token)
    {
        // Leave Goo's UI context before constructing or driving the engine.
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        try
        {
            using var transport = BonBon;
            await using var page = new PageSession(new RenderOptions(viewport) { HttpTransport = transport });
            Volatile.Write(ref session, page);
            try
            {
                await foreach (var command in commands.Reader.ReadAllAsync(token))
                {
                    token.ThrowIfCancellationRequested();
                    try { await command(page, token); }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested) { /* Stopped by the user. */ }
                    catch (Exception error) { reportError(error.Message); }
                }
            }
            finally { Volatile.Write(ref session, null); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { reportError(error.Message); }
        finally { commands.Writer.TryComplete(); }
    }

}

internal sealed record PageInfo(string? Url, string? Title, bool CanGoBack, bool CanGoForward, bool Loading, PageCursor Cursor,
    BonBonPageInfo? BonBon);
