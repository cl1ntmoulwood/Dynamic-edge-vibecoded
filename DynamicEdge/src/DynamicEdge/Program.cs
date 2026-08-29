using System.Windows;
using DynamicEdge.Battery;
using DynamicEdge.Clipboard;
using DynamicEdge.Interop;
using DynamicEdge.Island;
using DynamicEdge.Media;
using DynamicEdge.QuickControls;
using DynamicEdge.QuickLaunch;
using DynamicEdge.Settings;
using DynamicEdge.Timing;
using DynamicEdge.Tray;

namespace DynamicEdge;

internal static class Program
{
    private const string SingleInstanceMutex = @"Local\DynamicEdge.SingleInstance.9F2C41A6";

    [STAThread]
    private static int Main()
    {
        using var mutex = new Mutex(true, SingleInstanceMutex, out bool isOwner);
        if (!isOwner)
            return 0; // already running; IPC hand-off lands here in a later phase

        // A WinRT DispatcherQueue must exist on this thread before the first Compositor
        // is constructed. WPF's Dispatcher and the WinRT queue coexist on one STA thread -
        // WPF's message pump dispatches the island's WM_* messages too, so there is no
        // second pump and no cross-thread marshalling.
        CompositionInterop.EnsureDispatcherQueue();

        // Before anything else touches Windows.UI.Notifications: registers the AUMID
        // and Start Menu shortcut Action Center requires from an unpackaged app before
        // it will show a toast at all. See Notifications/AppIdentity.cs.
        DynamicEdge.Notifications.ToastService.Initialize();

        var app = new Application
        {
            // The island is the app. There is no main window to close.
            ShutdownMode = ShutdownMode.OnExplicitShutdown
        };

        var settings = new SettingsService();
        settings.Load();

        using var island = new IslandWindow();
        // Attached BEFORE Show(): Show() immediately applies the Collapsed state, which
        // reads HairlineThicknessPx - attaching settings after Show() would mean a
        // previously-saved thickness only took effect once something later changed a
        // setting, rather than from the very first frame.
        island.AttachSettings(settings);
        island.Show();

        SettingsWindow? settingsWindow = null;
        void OpenSettings()
        {
            // Lazily created, then reused - Show()/Activate() on a Closed window would
            // throw, so Closing hides it instead of letting WPF actually destroy it.
            if (settingsWindow is null)
            {
                settingsWindow = new SettingsWindow(settings, island);
                settingsWindow.Closing += (_, e) => { e.Cancel = true; settingsWindow.Hide(); };
            }
            settingsWindow.Show();
            settingsWindow.Activate();
        }

        using var trayIcon = new TrayIconService(
            isVisible: () => island.State != IslandState.Hidden,
            toggleVisibility: island.ToggleVisibility,
            openSettings: OpenSettings,
            exit: () => app.Shutdown());
        trayIcon.Start();

        // The hotkey is the only override if click-through ever misbehaves; a total
        // failure to bind any candidate is worth knowing about immediately. Also shown
        // in Settings > Position & Docking and > About, via IslandWindow.BoundHotkeyLabel.
        System.Diagnostics.Debug.WriteLine(island.BoundHotkeyLabel is { } bound
            ? $"[DynamicEdge] Escape hotkey bound: {bound}"
            : "[DynamicEdge] WARNING: no escape hotkey could be registered - all candidates were already claimed.");

        var mediaService = new MediaSessionService(Windows.System.DispatcherQueue.GetForCurrentThread());
        var mediaWindow = new MediaContentWindow(mediaService, island, OpenSettings);

        // NOT Show(): Show() forces Visibility to Visible immediately, which would flash
        // the (empty, unpositioned) content window on screen before the island ever
        // settles. EnsureHandle() creates the underlying HWND - so SourceInitialized runs
        // and native styles get configured - without displaying anything. OnIslandSettled
        // is the only thing that flips Visibility to Visible from then on.
        new System.Windows.Interop.WindowInteropHelper(mediaWindow).EnsureHandle();

        // Fire-and-forget: GSMTC's RequestAsync resolves on its own via the WinRT
        // DispatcherQueue we already created on this thread (CompositionInterop.
        // EnsureDispatcherQueue above), so there is nothing here to await - see the
        // remarks on why Main stays synchronous rather than `static async Task Main`.
        _ = mediaService.InitializeAsync();

        var timerWindow = new TimerContentWindow(island, OpenSettings);
        new System.Windows.Interop.WindowInteropHelper(timerWindow).EnsureHandle();

        var clipboardHistory = new ClipboardHistoryService();
        clipboardHistory.Load();

        using var clipboardWatcher = new ClipboardWatcher();
        // WM_CLIPBOARDUPDATE arrives on this same STA thread's message pump (the listener
        // window was created on it), so this handler already runs on the UI thread - no
        // marshalling needed, same as the island's own WM_TIMER handling.
        clipboardWatcher.ClipboardChanged += clipboardHistory.OnClipboardChanged;
        clipboardWatcher.Start();

        var clipboardWindow = new ClipboardContentWindow(island, clipboardHistory);
        new System.Windows.Interop.WindowInteropHelper(clipboardWindow).EnsureHandle();

        var quickLaunch = new QuickLaunchService();
        quickLaunch.Load();
        var quickLaunchWindow = new QuickLaunchContentWindow(island, quickLaunch);
        new System.Windows.Interop.WindowInteropHelper(quickLaunchWindow).EnsureHandle();

        var batteryWindow = new BatteryContentWindow(island);
        new System.Windows.Interop.WindowInteropHelper(batteryWindow).EnsureHandle();

        var quickControlsWindow = new QuickControlsContentWindow(island);
        new System.Windows.Interop.WindowInteropHelper(quickControlsWindow).EnsureHandle();

        return app.Run();
    }
}
