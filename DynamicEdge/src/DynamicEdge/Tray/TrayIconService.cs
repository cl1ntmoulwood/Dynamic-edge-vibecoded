using System.Runtime.InteropServices;
using DynamicEdge.Interop;

namespace DynamicEdge.Tray;

/// <summary>
/// The system tray icon and its right-click context menu (Show/Hide, Settings, Exit).
///
/// Built on raw Shell_NotifyIconW/TrackPopupMenuEx rather than
/// System.Windows.Forms.NotifyIcon: this app has zero WinForms dependency today, and
/// pulling in the WinForms framework reference (UseWindowsForms=true) for a single
/// control isn't worth it when this codebase already has extensive precedent for raw
/// Win32 interop (see Interop/Win32.cs) - about 50 lines gets the same result with zero
/// new framework surface.
///
/// This owns its own tiny hidden message-only-style window rather than piggybacking on
/// IslandWindow's HWND: the tray icon's lifetime, its WM_TRAYICON callback, and its
/// context menu are a wholly separate concern from the island's composition/click-through
/// machinery, and keeping them apart means neither can accidentally interfere with the
/// other's WndProc.
/// </summary>
internal sealed class TrayIconService : IDisposable
{
    private const string WindowClassName = "DynamicEdge.TrayHost";
    private const uint IconId = 1;

    private const int CmdToggle = 1001;
    private const int CmdSettings = 1002;
    private const int CmdExit = 1003;

    private readonly Func<bool> _isVisible;
    private readonly Action _toggleVisibility;
    private readonly Action _openSettings;
    private readonly Action _exit;

    private IntPtr _hwnd;
    private Win32.WndProcDelegate _wndProc = null!;
    private IntPtr _hIcon;
    private uint _taskbarCreatedMessage;
    private bool _iconAdded;

    public TrayIconService(Func<bool> isVisible, Action toggleVisibility, Action openSettings, Action exit)
    {
        _isVisible = isVisible;
        _toggleVisibility = toggleVisibility;
        _openSettings = openSettings;
        _exit = exit;
    }

    public void Start()
    {
        RegisterClass();
        CreateHiddenHost();
        LoadIconFromOwnExecutable();
        _taskbarCreatedMessage = Win32.RegisterWindowMessageW(Win32.TaskbarCreatedMessage);
        AddIcon();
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
                throw new InvalidOperationException($"RegisterClassEx (tray) failed: {err}");
        }
    }

    private void CreateHiddenHost()
    {
        // WS_POPUP with no WS_VISIBLE: exists only to own a message queue and receive
        // WM_TRAYICON/WM_COMMAND. Never shown, never sized meaningfully.
        _hwnd = Win32.CreateWindowExW(0, WindowClassName, "DynamicEdge Tray", Win32.WS_POPUP,
            0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, Win32.GetModuleHandleW(null), IntPtr.Zero);

        if (_hwnd == IntPtr.Zero)
            throw new InvalidOperationException($"CreateWindowEx (tray) failed: {Marshal.GetLastWin32Error()}");
    }

    /// <summary>
    /// Pulls whatever icon is already embedded in DynamicEdge.exe rather than shipping a
    /// separate .ico asset - every .NET executable has at least a default icon, so this
    /// works with zero new asset files. A custom-designed icon is a reasonable future
    /// improvement, not a blocker for a working tray presence.
    /// </summary>
    private void LoadIconFromOwnExecutable()
    {
        string exePath = Environment.ProcessPath ?? "DynamicEdge.exe";
        var small = new IntPtr[1];
        int extracted = Win32.ExtractIconExW(exePath, 0, null, small, 1);
        _hIcon = extracted > 0 ? small[0] : IntPtr.Zero;
    }

    private void AddIcon()
    {
        var data = new Win32.NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<Win32.NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = IconId,
            uFlags = Win32.NIF_MESSAGE | Win32.NIF_ICON | Win32.NIF_TIP,
            uCallbackMessage = Win32.WM_TRAYICON,
            hIcon = _hIcon,
            szTip = "Dynamic Edge"
        };
        _iconAdded = Win32.Shell_NotifyIconW(Win32.NIM_ADD, ref data);
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == _taskbarCreatedMessage && _taskbarCreatedMessage != 0)
        {
            // Explorer just restarted (crash or manual restart) - every tray icon was
            // silently dropped when its old taskbar host died. Re-add rather than leave
            // the app tray-less until next launch.
            _iconAdded = false;
            AddIcon();
            return IntPtr.Zero;
        }

        if (msg == Win32.WM_TRAYICON)
        {
            const int WM_LBUTTONUP = 0x0202;
            const int WM_RBUTTONUP = 0x0205;
            int mouseMsg = unchecked((int)lParam.ToInt64());

            if (mouseMsg == WM_LBUTTONUP)
            {
                _toggleVisibility();
            }
            else if (mouseMsg == WM_RBUTTONUP)
            {
                ShowContextMenu();
            }
            return IntPtr.Zero;
        }

        if (msg == Win32.WM_COMMAND)
        {
            int id = unchecked((int)wParam.ToInt64()) & 0xFFFF;
            switch (id)
            {
                case CmdToggle: _toggleVisibility(); break;
                case CmdSettings: _openSettings(); break;
                case CmdExit: _exit(); break;
            }
            return IntPtr.Zero;
        }

        return Win32.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private void ShowContextMenu()
    {
        IntPtr menu = Win32.CreatePopupMenu();
        try
        {
            Win32.AppendMenuW(menu, Win32.MF_STRING, new IntPtr(CmdToggle), _isVisible() ? "Hide Island" : "Show Island");
            Win32.AppendMenuW(menu, Win32.MF_SEPARATOR, IntPtr.Zero, null);
            Win32.AppendMenuW(menu, Win32.MF_STRING, new IntPtr(CmdSettings), "Settings...");
            Win32.AppendMenuW(menu, Win32.MF_SEPARATOR, IntPtr.Zero, null);
            Win32.AppendMenuW(menu, Win32.MF_STRING, new IntPtr(CmdExit), "Exit");

            Win32.GetCursorPos(out var pt);

            // A popup menu tracked from a window that isn't foreground can fail to
            // dismiss itself on an outside click - the standard workaround is forcing
            // this hidden host briefly to the foreground around the call.
            Win32.SetForegroundWindow(_hwnd);
            Win32.TrackPopupMenuEx(menu, Win32.TPM_RIGHTBUTTON, pt.X, pt.Y, _hwnd, IntPtr.Zero);
        }
        finally
        {
            Win32.DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        if (_iconAdded)
        {
            var data = new Win32.NOTIFYICONDATAW
            {
                cbSize = (uint)Marshal.SizeOf<Win32.NOTIFYICONDATAW>(),
                hWnd = _hwnd,
                uID = IconId
            };
            Win32.Shell_NotifyIconW(Win32.NIM_DELETE, ref data);
        }

        if (_hIcon != IntPtr.Zero)
            Win32.DestroyIcon(_hIcon);

        if (_hwnd != IntPtr.Zero)
            Win32.DestroyWindow(_hwnd);
    }
}
