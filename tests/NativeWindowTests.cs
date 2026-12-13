using System.Runtime.InteropServices;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Halawa.Tests;

public class NativeWindowTests
{
    [Test]
    public async Task OnlyMoveCommandsBypassLiveResizeNotifications()
    {
        // A message-only window lets us stand in for Goo without moving a real window.
        var received = new List<uint>();
        const uint command = 0x0112, enter = 0x0231, exit = 0x0232, move = 0x0003;
        nint Backend(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
        {
            if (message == command)
            {
                SendMessageW(hwnd, enter, 0, 0);
                SendMessageW(hwnd, move, 0, 0);
                SendMessageW(hwnd, exit, 0, 0);
                return 0;
            }
            if (message is enter or exit or move)
                received.Add(message);
            return DefSubclassProc(hwnd, message, wParam, lParam);
        }

        SubclassProc backend = Backend;
        var window = CreateWindowExW(0, "STATIC", "", 0, 0, 0, 0, 0, -3, 0, 0, 0);
        if (window == 0)
            throw new InvalidOperationException("Could not create message-only window.");
        try
        {
            if (!SetWindowSubclass(window, backend, 1, 0))
                throw new InvalidOperationException("Could not attach test backend.");
            using var hook = NativeWindowWorkarounds.Install(window)
                ?? throw new InvalidOperationException("Could not attach native workarounds.");
            SendMessageW(window, command, 0xF012, 0); // Title bar
            SendMessageW(window, command, 0xF010, 0); // Keyboard Move
            SendMessageW(window, command, 0xF002, 0); // Resize from right edge
        }
        finally
        {
            DestroyWindow(window);
            GC.KeepAlive(backend);
        }

        await Assert.That(received.SequenceEqual([move, move, enter, move, exit])).IsTrue();
    }

    private delegate nint SubclassProc(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern nint SendMessageW(nint hwnd, uint message, nuint wParam, nint lParam);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(nint hwnd, SubclassProc callback, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hwnd, uint message, nuint wParam, nint lParam);
}
