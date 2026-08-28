using System.Runtime.InteropServices;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using WinRT;

namespace DynamicEdge.Interop;

/// <summary>
/// Bridges a plain Win32 HWND to a WinRT <see cref="Compositor"/>.
///
/// Order matters and is the single most common way this fails on an unpackaged app:
/// a WinRT DispatcherQueue must exist on the calling thread BEFORE the first
/// Compositor is constructed, otherwise the Compositor ctor throws.
/// </summary>
internal static class CompositionInterop
{
    // ---- DispatcherQueueController ------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    private struct DispatcherQueueOptions
    {
        public int dwSize;
        public int threadType;      // DQTYPE_THREAD_CURRENT = 2
        public int apartmentType;   // DQTAT_COM_STA = 2
    }

    [DllImport("CoreMessaging.dll", EntryPoint = "CreateDispatcherQueueController",
        CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int CreateDispatcherQueueController(
        DispatcherQueueOptions options, out IntPtr dispatcherQueueController);

    private static object? _queueController;

    /// <summary>
    /// Creates a DispatcherQueue on the current thread if one is not already present.
    /// Must be called on the UI thread before any Compositor is created.
    /// </summary>
    public static void EnsureDispatcherQueue()
    {
        if (Windows.System.DispatcherQueue.GetForCurrentThread() is not null)
            return;

        var options = new DispatcherQueueOptions
        {
            dwSize = Marshal.SizeOf<DispatcherQueueOptions>(),
            threadType = 2,     // DQTYPE_THREAD_CURRENT
            apartmentType = 2   // DQTAT_COM_STA
        };

        int hr = CreateDispatcherQueueController(options, out IntPtr ptr);
        if (hr < 0)
            Marshal.ThrowExceptionForHR(hr);

        // Hold the controller alive for the life of the process. If it is collected the
        // queue shuts down and every composition animation silently stops.
        _queueController = MarshalInspectable<object>.FromAbi(ptr);
        Marshal.Release(ptr);
    }

    // ---- ICompositorDesktopInterop ------------------------------------------

    /// <remarks>
    /// Vtable order matters: CreateDesktopWindowTarget then EnsureOnThread. Both must be
    /// declared even though only the first is used, or the vtable slot is wrong.
    /// </remarks>
    [ComImport]
    [Guid("29E691FA-4567-4DCA-B319-D0F207EB6807")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICompositorDesktopInterop
    {
        void CreateDesktopWindowTarget(
            IntPtr hwndTarget,
            [MarshalAs(UnmanagedType.Bool)] bool isTopmost,
            out IntPtr result);

        void EnsureOnThread(uint threadId);
    }

    /// <summary>
    /// Creates the DesktopWindowTarget that hosts a composition visual tree in <paramref name="hwnd"/>.
    /// </summary>
    public static DesktopWindowTarget CreateDesktopWindowTarget(Compositor compositor, IntPtr hwnd, bool isTopmost)
    {
        var interop = compositor.As<ICompositorDesktopInterop>();
        interop.CreateDesktopWindowTarget(hwnd, isTopmost, out IntPtr rawTarget);

        try
        {
            return MarshalInterface<DesktopWindowTarget>.FromAbi(rawTarget);
        }
        finally
        {
            // FromAbi adds its own reference; release the one CreateDesktopWindowTarget gave us.
            if (rawTarget != IntPtr.Zero)
                Marshal.Release(rawTarget);
        }
    }
}
