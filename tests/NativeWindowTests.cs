using System.Runtime.InteropServices;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Halawa.Tests;

public class NativeWindowTests
{
    [Test]
    public async Task LegacyGooBypassesOnlyMoveNotifications()
    {
        var received = CaptureNotifications(new Version(0, 33, 1, 0));
        await Assert.That(received.SequenceEqual([Move, Move, Enter, Move, Exit])).IsTrue();
    }

    [Test]
    public async Task FixedGooReceivesMoveAndResizeNotifications()
    {
        var received = CaptureNotifications(new Version(0, 34, 0, 0));
        await Assert.That(received.SequenceEqual([Enter, Move, Exit, Enter, Move, Exit, Enter, Move, Exit])).IsTrue();
    }

    private const uint Enter = 0x0231, Exit = 0x0232, Move = 0x0003;

    private static List<uint> CaptureNotifications(Version gooVersion)
    {
        // A message-only window lets us stand in for Goo without moving a real window.
        var received = new List<uint>();
        const uint command = 0x0112;
        nint Backend(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
        {
            if (message == command)
            {
                SendMessageW(hwnd, Enter, 0, 0);
                SendMessageW(hwnd, Move, 0, 0);
                SendMessageW(hwnd, Exit, 0, 0);
                return 0;
            }
            if (message is Enter or Exit or Move)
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
            using var hook = NativeWindowWorkarounds.Install(window, gooVersion)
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

        return received;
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
