using System.Runtime.InteropServices;

namespace Halawa;

internal sealed class NativeWindowWorkarounds : IDisposable
{
    private const uint NonClientLeftButtonDown = 0x00A1;
    private const int MaximizeButton = 9;
    private const uint SystemCommand = 0x0112;
    private const nuint MoveCommand = 0xF010;
    private const uint EnterSizeMove = 0x0231;
    private const uint ExitSizeMove = 0x0232;
    private const nuint SubclassId = 0x484D;
    private readonly nint handle;
    private readonly SubclassProc callback;
    private bool moving;

    private NativeWindowWorkarounds(nint handle, Version gooVersion)
    {
        this.handle = handle;
        // Goo 0.34.0 fixes obselate/goo#1119. Goo.Widgets 0.24.0 still requires
        // the old Callback API, so keep the move bypass only for older Goo.
        callback = gooVersion < new Version(0, 34, 0) ? DispatchLegacy : Dispatch;
    }

    public static NativeWindowWorkarounds? Install(nint handle) =>
        Install(handle, typeof(Goo.Window).Assembly.GetName().Version!);

    internal static NativeWindowWorkarounds? Install(nint handle, Version gooVersion)
    {
        if (!OperatingSystem.IsWindows() || handle == 0)
            return null;
        var hook = new NativeWindowWorkarounds(handle, gooVersion);
        return SetWindowSubclass(handle, hook.callback, SubclassId, 0) ? hook : null;
    }

    private static nint Dispatch(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        // Goo routes native maximize clicks to a custom button.
        if (message == NonClientLeftButtonDown && wParam == MaximizeButton)
            return DefWindowProc(hwnd, message, wParam, lParam);

        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    private nint DispatchLegacy(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        // Windows runs the modal move loop inside SC_MOVE. Its low four bits
        // encode the hit test, so a title-bar drag and keyboard Move both match.
        if (message == SystemCommand && (wParam & 0xFFF0) == MoveCommand)
        {
            var previous = moving;
            moving = true;
            try { return DefSubclassProc(hwnd, message, wParam, lParam); }
            finally { moving = previous; }
        }

        // Both SDL and Goo start live-resize timers on entry. During a move
        // those force redundant presents and wait for the GPU on the UI thread.
        // Bypass the paired notifications only. Paint, size and DPI changes
        // still reach Goo, including when dragging between displays.
        if (moving && message is EnterSizeMove or ExitSizeMove)
            return DefWindowProc(hwnd, message, wParam, lParam);

        return Dispatch(hwnd, message, wParam, lParam, id, data);
    }

    public void Dispose() => RemoveWindowSubclass(handle, callback, SubclassId);

    private delegate nint SubclassProc(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint hwnd, SubclassProc callback, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProc callback, nuint id);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hwnd, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern nint DefWindowProc(nint hwnd, uint message, nuint wParam, nint lParam);
}
