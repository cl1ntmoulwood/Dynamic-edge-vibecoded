using Microsoft.Win32;

namespace DynamicEdge.Startup;

/// <summary>
/// Run-at-login via the HKCU Run key rather than Task Scheduler: this app runs
/// unpackaged and non-elevated (asInvoked, see app.manifest), and HKCU\...\Run needs no
/// elevation and no scheduled-task maintenance. The registry key IS the source of truth
/// - there is deliberately no mirrored bool in SettingsService's JSON, which would just
/// be a second copy of the same fact that could drift out of sync with what's actually
/// registered.
/// </summary>
internal static class StartupManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "DynamicEdge";

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var value = key?.GetValue(ValueName) as string;
            if (string.IsNullOrEmpty(value)) return false;

            // Only report "enabled" if it still points at THIS install - a stale entry
            // left over from a different install location shouldn't read as "on" here.
            return string.Equals(value, ExpectedCommand(), StringComparison.OrdinalIgnoreCase);
        }
    }

    public static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
        if (key is null) return;

        if (enabled)
            key.SetValue(ValueName, ExpectedCommand());
        else
            key.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    private static string ExpectedCommand()
    {
        string exePath = Environment.ProcessPath ?? System.Reflection.Assembly.GetExecutingAssembly().Location;
        return $"\"{exePath}\"";
    }
}
