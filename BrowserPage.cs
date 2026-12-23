using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Goo;
using Starling.Common;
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
    private string? lastRoute;
    private int lastRevision;
    private Point pendingMove;
    private ViewportSize pendingSize;
    private double pendingScale;
    private readonly Func<PageSession, CancellationToken, Task> moveCommand;
    private readonly Func<PageSession, CancellationToken, Task> frameCommand;
    private readonly Action<PageInfo> observe;
    private readonly Action<string> reportError;

    public BrowserPage(Action<PageInfo> observe, Action<string> reportError, Action<BonBonAction> bonBonAction)
    {
        moveCommand = MoveAsync;
        frameCommand = FrameAsync;
        pendingSize = viewport;
        this.observe = observe;
        this.reportError = reportError;
        BonBon = new BonBonTransport(BonBonProfile.Shared, bonBonAction);
    }

    public DynamicImageSource Image { get; } = new();
    public BonBonTransport BonBon { get; }
    public bool Stop() => Volatile.Read(ref session)?.Stop() == true;

    public bool Send(Func<PageSession, CancellationToken, Task> command) => commands.Writer.TryWrite(command);

    public ValueTask<Result<PageState, RenderError>> FollowMarkdownAsync(PageSession page, Result<PageState, RenderError> result,
        CancellationToken token)
    {
        if (result.IsOk && result.Value.Navigation is NavigationResult.Download { Response: var download } &&
            BonBonDocument.IsMarkdown(BonBonDocument.MediaType(download.MimeType), "") &&
            Uri.TryCreate(download.Url, UriKind.Absolute, out var url) && BonBonDocument.WebUri(url) is not null)
        {
            // The original response did not commit a page. Let BonBon negotiate and load the final URL.
            BonBon.PrepareSite(url);
            return new(page.NavigateAsync(BonBon.Open(url), token));
        }

        return new(result);
    }

    public async ValueTask<PageState> FollowMarkdownAsync(PageSession page, PageState state, CancellationToken token)
    {
        if (state.Navigation is not NavigationResult.Download)
            return state;

        var result = await FollowMarkdownAsync(page, Result<PageState, RenderError>.Ok(state), token);
        if (result.IsOk)
            return result.Value;

        if (!BonBon.IsEmptyNavigation(result.Error.Message))
            reportError(result.Error.Message);
        return state;
    }

    public void Move(Point point)
    {
        // Keep high-rate motion from accumulating behind a network or script operation.
        if (Interlocked.Exchange(ref moveQueued, 1) != 0)
            return;

        pendingMove = point;
        Send(moveCommand);
    }

    private async Task MoveAsync(PageSession page, CancellationToken token)
    {
        try { await page.MoveAsync(pendingMove.X, pendingMove.Y, token); }
        finally { Volatile.Write(ref moveQueued, 0); }
    }

    public void Frame(ViewportSize size, double scale)
    {
        // The queued flag owns these arguments until the single reader releases it.
        if (Interlocked.Exchange(ref frameQueued, 1) != 0)
            return;

        pendingSize = size;
        pendingScale = scale;
        Send(frameCommand);
    }

    private async Task FrameAsync(PageSession page, CancellationToken token)
    {
        try
        {
            if (deviceScale != pendingScale)
            {
                await page.SetDeviceScaleAsync(pendingScale, token);
                deviceScale = pendingScale;
            }
            if (viewport != pendingSize)
            {
                await page.ResizeAsync(pendingSize, token);
                viewport = pendingSize;
            }

            var state = lastInfo?.Url is null
                ? await page.GetStateAsync(token)
                : await page.AdvanceAsync(token);
            state = await FollowMarkdownAsync(page, state, token);
            if (state.Url is not null && await page.BitmapOutput.NeedsRenderAsync(token))
            {
                using var frame = await page.BitmapOutput.AcquireAsync(token);
                // Goo retains the premultiplied pixels beyond the Starling frame lease.
                Publish(frame.View.Width, frame.View.Height, frame.View.Rgba.ToArray());
            }
            UpdateInfo(state);
        }
        finally { Volatile.Write(ref frameQueued, 0); }
    }

    private void UpdateInfo(PageState state)
    {
        // A reload can replace BonBon metadata without changing the route.
        var revision = BonBon.PageRevision;
        if (lastInfo is { } previous && lastRoute == state.Url && lastRevision == revision &&
            previous.Title == state.Title && previous.CanGoBack == state.CanGoBack &&
            previous.CanGoForward == state.CanGoForward && previous.Loading == state.Loading &&
            previous.Cursor == state.Cursor)
            return;

        var info = new PageInfo(BonBon.Address(state.Url)?.AbsoluteUri ?? state.Url, state.Title,
            state.CanGoBack, state.CanGoForward, state.Loading, state.Cursor, BonBon.Info(state.Url));
        lastRoute = state.Url;
        lastRevision = revision;
        if (lastInfo != info)
        {
            lastInfo = info;
            observe(info);
        }
    }

    private void Publish(int width, int height, byte[] pixels)
    {
        Premultiply(pixels);
        Image.PublishTransfer(width, height, pixels, static () => { });
    }

    internal static void Premultiply(Span<byte> pixels)
    {
        // Most browser pixels are opaque. Skip whole vectors before doing the
        // straight-to-premultiplied RGBA conversion required by Goo.
        var rgba = MemoryMarshal.Cast<byte, uint>(pixels);
        var offset = 0;
        if (Vector.IsHardwareAccelerated && BitConverter.IsLittleEndian)
        {
            var mask = new Vector<uint>(0xFF000000);
            for (; offset <= rgba.Length - Vector<uint>.Count; offset += Vector<uint>.Count)
            {
                if ((new Vector<uint>(rgba[offset..]) & mask) != mask)
                    PremultiplyBlock(pixels.Slice(offset * 4, Vector<byte>.Count));
            }
        }
        PremultiplyBlock(pixels[(offset * 4)..]);
    }

    private static void PremultiplyBlock(Span<byte> pixels)
    {
        for (var offset = 0; offset < pixels.Length; offset += 4)
        {
            var alpha = pixels[offset + 3];
            if (alpha == 255)
                continue;

            pixels[offset] = (byte)((pixels[offset] * alpha + 127) / 255);
            pixels[offset + 1] = (byte)((pixels[offset + 1] * alpha + 127) / 255);
            pixels[offset + 2] = (byte)((pixels[offset + 2] * alpha + 127) / 255);
        }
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
