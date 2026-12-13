using System.Runtime.InteropServices;

namespace Halawa;

// Goo 0.33.1 routes clicks on the native maximize button to a custom button.
// Let Windows handle the native button until Goo fixes that routing.
internal sealed class NativeWindowWorkarounds : IDisposable
{
    private const uint NonClientLeftButtonDown = 0x00A1;
    private const int MaximizeButton = 9;
    private const nuint SubclassId = 0x484D;
    private readonly nint handle;
    private readonly SubclassProc callback;

    private NativeWindowWorkarounds(nint handle)
    {
        this.handle = handle;
        callback = Dispatch;
    }

    public static NativeWindowWorkarounds? Install(nint handle)
    {
        if (!OperatingSystem.IsWindows() || handle == 0)
            return null;
        var hook = new NativeWindowWorkarounds(handle);
        return SetWindowSubclass(handle, hook.callback, SubclassId, 0) ? hook : null;
    }

    private nint Dispatch(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == NonClientLeftButtonDown && wParam == MaximizeButton)
            return DefWindowProc(hwnd, message, wParam, lParam);

        return DefSubclassProc(hwnd, message, wParam, lParam);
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
