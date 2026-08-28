using System.Runtime.InteropServices;
using DynamicEdge.Interop;

namespace DynamicEdge.Clipboard;

/// <summary>
/// Listens for clipboard changes via a dedicated message-only window
/// (AddClipboardFormatListener + WM_CLIPBOARDUPDATE), deliberately separate from the
/// island's own visible HWND. A message-only window (parent = HWND_MESSAGE) never
/// appears anywhere - no taskbar entry, no z-order, not enumerable by EnumWindows in the
/// normal desktop set - and needs no styles, sizing, or composition at all: it exists
/// purely to receive this one message reliably for the life of the process.
/// </summary>
internal sealed class ClipboardWatcher : IDisposable
{
    private const string WindowClassName = "DynamicEdge.ClipboardListener";
    private static readonly IntPtr HWND_MESSAGE = new(-3);

    private IntPtr _hwnd;
    private Win32.WndProcDelegate _wndProc = null!;
    private bool _listening;

    /// <summary>Fires on the UI thread whenever the system clipboard content changes,
    /// after this class's own privacy filtering (see ClipboardPrivacy) already excluded
    /// anything a password manager marked private. No payload - the caller re-reads the
    /// clipboard itself, since by the time this fires it is already the current content.</summary>
    public event Action? ClipboardChanged;

    public void Start()
    {
        RegisterClass();
        CreateListenerWindow();

        _listening = Win32.AddClipboardFormatListener(_hwnd);
        if (!_listening)
        {
            // Not fatal - the rest of the app works without clipboard history. Logged so
            // a silent feature gap is at least discoverable, matching the pattern used
            // for the escape-hotkey registration failure in IslandWindow.
            System.Diagnostics.Debug.WriteLine(
                $"[DynamicEdge] AddClipboardFormatListener failed: {Marshal.GetLastWin32Error()}");
        }
    }

    private void RegisterClass()
    {
        _wndProc = WndProc;

        var wc = new Win32.WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<Win32.WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = Win32.GetModuleHandleW(null),
            lpszClassName = Marshal.StringToHGlobalUni(WindowClassName)
        };

        if (Win32.RegisterClassExW(ref wc) == 0)
        {
            int err = Marshal.GetLastWin32Error();
            if (err != 1410) // ERROR_CLASS_ALREADY_EXISTS
                throw new InvalidOperationException($"RegisterClassEx (clipboard listener) failed: {err}");
        }
    }

    private void CreateListenerWindow()
    {
        _hwnd = Win32.CreateWindowExW(
            0, WindowClassName, "DynamicEdge Clipboard Listener", 0,
            0, 0, 0, 0, HWND_MESSAGE, IntPtr.Zero, Win32.GetModuleHandleW(null), IntPtr.Zero);

        if (_hwnd == IntPtr.Zero)
            throw new InvalidOperationException($"CreateWindowEx (clipboard listener) failed: {Marshal.GetLastWin32Error()}");
    }

    private const uint WM_CLIPBOARDUPDATE = 0x031D;

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_CLIPBOARDUPDATE)
        {
            ClipboardChanged?.Invoke();
            return IntPtr.Zero;
        }
        return Win32.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_hwnd != IntPtr.Zero)
        {
            if (_listening) Win32.RemoveClipboardFormatListener(_hwnd);
            Win32.DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
    }
}
