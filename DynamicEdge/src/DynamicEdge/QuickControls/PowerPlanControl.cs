using System.Runtime.InteropServices;

namespace DynamicEdge.QuickControls;

internal enum PowerPlan { Balanced, PowerSaver, HighPerformance }

/// <summary>
/// Windows Power Plan switching via powrprof.dll - the PC equivalent of iOS's Low Power
/// Mode, and arguably more useful: a laptop gets three real distinct profiles rather
/// than one on/off switch. The three GUIDs below are the well-known built-in scheme
/// IDs Windows has shipped since Vista - stable, documented, and present on every
/// Windows 10 install regardless of OEM power-plan customization.
/// </summary>
internal static class PowerPlanControl
{
    private static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    private static readonly Guid HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    private static readonly Guid PowerSaver = new("a1841308-3541-4fab-bc81-f71556f20b4a");

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr UserRootPowerKey, ref Guid SchemeGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr UserRootPowerKey, out IntPtr ActivePolicyGuid);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public static void SetPlan(PowerPlan plan)
    {
        var guid = plan switch
        {
            PowerPlan.HighPerformance => HighPerformance,
            PowerPlan.PowerSaver => PowerSaver,
            _ => Balanced
        };
        PowerSetActiveScheme(IntPtr.Zero, ref guid);
    }

    /// <summary>
    /// Null if the active scheme is none of the three well-known built-in GUIDs - a
    /// real, observed case, not a hypothetical: cloud/VM images commonly ship a custom
    /// "VM optimized" power plan under its own GUID. Silently reporting that as
    /// "Balanced" would highlight the wrong segment in the picker for something the
    /// user never chose - worse than admitting nothing recognized matches.
    /// </summary>
    public static PowerPlan? GetCurrentPlan()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) != 0 || ptr == IntPtr.Zero)
            return null;

        try
        {
            var guid = Marshal.PtrToStructure<Guid>(ptr);
            if (guid == Balanced) return PowerPlan.Balanced;
            if (guid == HighPerformance) return PowerPlan.HighPerformance;
            if (guid == PowerSaver) return PowerPlan.PowerSaver;
            return null;
        }
        finally
        {
            LocalFree(ptr);
        }
    }
}
