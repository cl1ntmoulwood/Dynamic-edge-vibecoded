using System.Management;

namespace DynamicEdge.QuickControls;

/// <summary>
/// Laptop built-in panel brightness via WMI's WmiMonitorBrightness/
/// WmiMonitorBrightnessMethods classes in the root\wmi namespace. This deliberately
/// does NOT attempt external monitor brightness (DDC/CI via dxva2.dll's
/// SetMonitorBrightness) - that's a different mechanism entirely, per-monitor rather
/// than system-wide, and not every external monitor honors it. Disclosed as a known
/// limitation rather than half-implemented.
/// </summary>
internal static class BrightnessControl
{
    /// <summary>Null if no WMI-controllable panel exists - a desktop PC with only
    /// external monitors, most commonly.</summary>
    public static int? GetBrightnessPercent()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM WmiMonitorBrightness");
            foreach (ManagementObject obj in searcher.Get())
                return Convert.ToInt32(obj["CurrentBrightness"]);
        }
        catch
        {
            // No WMI brightness provider on this machine - not an error, just absence.
        }
        return null;
    }

    public static bool IsAvailable => GetBrightnessPercent() is not null;

    public static void SetBrightnessPercent(int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM WmiMonitorBrightnessMethods");
            foreach (ManagementObject obj in searcher.Get())
            {
                // Params: (Timeout in seconds, target brightness 0-100).
                obj.InvokeMethod("WmiSetBrightness", new object[] { 1, percent });
                return;
            }
        }
        catch
        {
            // Best-effort - a failed set (driver refused, no provider) should not crash
            // the widget over a hardware capability that may simply not exist here.
        }
    }
}
