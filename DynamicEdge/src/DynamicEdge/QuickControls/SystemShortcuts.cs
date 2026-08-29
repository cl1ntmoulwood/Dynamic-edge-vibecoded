using System.Diagnostics;
using System.Runtime.InteropServices;
using DynamicEdge.Interop;

namespace DynamicEdge.QuickControls;

/// <summary>
/// Two one-click shortcuts to built-in Windows tools, neither of which has a clean
/// direct API - both are launched the same way a keyboard shortcut or Start Menu
/// search would.
/// </summary>
internal static class SystemShortcuts
{
    /// <summary>Toggles Windows Magnifier: launches it if not running, closes it if it
    /// is. The process image name is literally "Magnify" (magnify.exe).</summary>
    public static bool ToggleMagnifier()
    {
        var running = Process.GetProcessesByName("Magnify");
        if (running.Length > 0)
        {
            foreach (var p in running) { try { p.CloseMainWindow(); p.Dispose(); } catch { } }
            return false; // now off
        }

        try
        {
            Process.Start(new ProcessStartInfo("magnify.exe") { UseShellExecute = true });
        }
        catch { /* Magnifier is a Windows feature that could theoretically be missing/disabled */ }
        return true; // now on
    }

    public static bool IsMagnifierRunning() => Process.GetProcessesByName("Magnify").Length > 0;

    /// <summary>
    /// Simulates the Win+Alt+R hotkey to toggle Xbox Game Bar screen recording. There
    /// is no documented WinRT/Win32 API to start/stop a Game Bar recording directly -
    /// the hotkey is the only public surface, and Game Bar itself decides start-vs-stop
    /// based on whether it thinks a recording is already running. Requires Game Bar's
    /// "Record game clips" setting to be enabled - if it's off, this keystroke simply
    /// does nothing, which is a Windows setting outside this app's control.
    /// </summary>
    public static void ToggleGameBarRecording()
    {
        var inputs = new[]
        {
            KeyDown(Win32.VK_LWIN), KeyDown(Win32.VK_MENU), KeyDown(Win32.VK_R),
            KeyUp(Win32.VK_R), KeyUp(Win32.VK_MENU), KeyUp(Win32.VK_LWIN)
        };
        Win32.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Win32.INPUT>());
    }

    private static Win32.INPUT KeyDown(ushort vk) => new()
    { type = Win32.INPUT_KEYBOARD, U = new Win32.INPUT_UNION { ki = new Win32.KEYBDINPUT { wVk = vk } } };

    private static Win32.INPUT KeyUp(ushort vk) => new()
    {
        type = Win32.INPUT_KEYBOARD,
        U = new Win32.INPUT_UNION { ki = new Win32.KEYBDINPUT { wVk = vk, dwFlags = Win32.KEYEVENTF_KEYUP } }
    };
}
