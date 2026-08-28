using System.Windows;
using DynamicEdge.Interop;
using DynamicEdge.Island;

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

        var app = new Application
        {
            // The island is the app. There is no main window to close.
            ShutdownMode = ShutdownMode.OnExplicitShutdown
        };

        using var island = new IslandWindow();
        island.Show();

        // The hotkey is the only override if click-through ever misbehaves; a total
        // failure to bind any candidate is worth knowing about immediately rather than
        // discovering it the hard way. TODO(Phase 5): surface this in Settings/About
        // instead of the debug console once that window exists.
        System.Diagnostics.Debug.WriteLine(island.BoundHotkeyLabel is { } bound
            ? $"[DynamicEdge] Escape hotkey bound: {bound}"
            : "[DynamicEdge] WARNING: no escape hotkey could be registered - all candidates were already claimed.");

        return app.Run();
    }
}
