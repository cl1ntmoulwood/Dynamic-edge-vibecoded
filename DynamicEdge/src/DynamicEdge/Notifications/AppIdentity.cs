using System.IO;
using System.Runtime.InteropServices;
using DynamicEdge.Interop;

namespace DynamicEdge.Notifications;

/// <summary>
/// The two pieces of app identity Action Center requires from an UNPACKAGED Win32 app
/// before it will accept a toast at all: an explicit AppUserModelID set on the process,
/// and a Start Menu shortcut carrying that same AUMID as a shell property
/// (PKEY_AppUserModel_ID). Without the shortcut, ToastNotificationManager.
/// CreateToastNotifier(aumid) resolves but the toast is either silently dropped or
/// throws, depending on Windows build - Action Center uses the shortcut to resolve the
/// notifying app's display name and icon, and has nothing to show without one.
///
/// This does NOT register a COM toast activator (INotificationActivationCallback) -
/// that machinery is only needed to run code when the user CLICKS the toast (e.g.
/// bring the app to the foreground on click). A plain toast that displays, sits in
/// Action Center, and dismisses normally does not need it, and skipping it avoids a
/// second, larger block of COM registration (HKCU\Software\Classes\CLSID\{guid}\
/// LocalServer32 plus a PKEY_AppUserModel_ToastActivatorCLSID property) for a
/// capability this app doesn't use.
/// </summary>
internal static class AppIdentity
{
    public const string Aumid = "DynamicEdge.App";
    private const string ShortcutName = "Dynamic Edge.lnk";

    /// <summary>Call once, early in Main, before anything touches
    /// Windows.UI.Notifications. Returns false if either step failed - callers should
    /// treat that as "toasts are unavailable" and fall back, not as fatal.</summary>
    public static bool EnsureRegistered()
    {
        try
        {
            int hr = Win32.SetCurrentProcessExplicitAppUserModelID(Aumid);
            if (hr != 0) return false;

            return EnsureShortcutExists();
        }
        catch
        {
            return false;
        }
    }

    private static bool EnsureShortcutExists()
    {
        string startMenuPrograms = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string shortcutPath = Path.Combine(startMenuPrograms, "Microsoft", "Windows", "Start Menu", "Programs", ShortcutName);
        string exePath = Environment.ProcessPath ?? System.Reflection.Assembly.GetExecutingAssembly().Location;

        // Idempotent and self-healing: if a shortcut already exists and points at the
        // CURRENT exe path, nothing to do. If the exe moved (a new publish/rebuild
        // output folder, most commonly during development), it's stale - recreate it
        // rather than leave Action Center resolving toasts against a dead target.
        if (File.Exists(shortcutPath) && ShortcutTargetMatches(shortcutPath, exePath))
            return true;

        return ShellInterop.CreateAumidShortcut(shortcutPath, exePath, Aumid);
    }

    private static bool ShortcutTargetMatches(string shortcutPath, string expectedTarget)
    {
        string? actual = ShellInterop.ReadShortcutTarget(shortcutPath);
        return actual is not null && string.Equals(actual, expectedTarget, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// The raw Shell COM interop needed to create a .lnk file carrying a
/// PKEY_AppUserModel_ID property - IShellLinkW to build the shortcut, IPersistFile to
/// save it, IPropertyStore to attach the AUMID. All three are among the most stable,
/// unchanged-since-Windows-95/2000 COM interfaces in the platform; the interface
/// declarations below list every method in their real vtable order (required for
/// COM interop to dispatch correctly) even though most are never called here.
/// </summary>
internal static class ShellInterop
{
    private static readonly Guid CLSID_ShellLink = new("00021401-0000-0000-C000-000000000046");
    private static readonly Guid IID_IShellLinkW = new("000214F9-0000-0000-C000-000000000046");

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLinkCoClass { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string? pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    /// <summary>Only the fields this code actually sets/reads (VT_LPWSTR) are used -
    /// the native PROPVARIANT is a much larger tagged union, but a struct only needs to
    /// match the layout up through the fields actually touched for a pointer-sized
    /// payload like a string.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct PROPVARIANT
    {
        public ushort vt;
        public ushort wReserved1;
        public ushort wReserved2;
        public ushort wReserved3;
        public IntPtr pointerValue;
        public IntPtr padding;
    }

    private const ushort VT_LPWSTR = 31;
    private static readonly PROPERTYKEY PKEY_AppUserModel_ID = new()
    { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        int GetCount(out uint cProps);
        int GetAt(uint iProp, out PROPERTYKEY pkey);
        int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
        int SetValue(ref PROPERTYKEY key, ref PROPVARIANT propvar);
        int Commit();
    }

    public static bool CreateAumidShortcut(string shortcutPath, string targetExePath, string aumid)
    {
        object? shellLinkObj = null;
        IntPtr aumidPtr = IntPtr.Zero;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(shortcutPath)!);

            object comObject = Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_ShellLink)!)
                ?? throw new InvalidOperationException("CoCreateInstance(ShellLink) returned null");
            shellLinkObj = comObject;

            var link = (IShellLinkW)comObject;
            link.SetPath(targetExePath);
            link.SetWorkingDirectory(Path.GetDirectoryName(targetExePath) ?? "");
            link.SetDescription("Dynamic Edge");

            var propertyStore = (IPropertyStore)comObject;

            aumidPtr = Marshal.StringToCoTaskMemUni(aumid);
            var pv = new PROPVARIANT { vt = VT_LPWSTR, pointerValue = aumidPtr };
            var key = PKEY_AppUserModel_ID;
            propertyStore.SetValue(ref key, ref pv);
            propertyStore.Commit();

            var persistFile = (IPersistFile)comObject;
            persistFile.Save(shortcutPath, true);

            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (aumidPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(aumidPtr);
            if (shellLinkObj is not null) Marshal.ReleaseComObject(shellLinkObj);
        }
    }

    /// <summary>Reads back the shortcut's target path, used only to decide whether an
    /// existing shortcut is stale (see AppIdentity.EnsureShortcutExists).</summary>
    public static string? ReadShortcutTarget(string shortcutPath)
    {
        object? shellLinkObj = null;
        try
        {
            object comObject = Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_ShellLink)!)
                ?? throw new InvalidOperationException("CoCreateInstance(ShellLink) returned null");
            shellLinkObj = comObject;

            var persistFile = (IPersistFile)comObject;
            persistFile.Load(shortcutPath, 0);

            var link = (IShellLinkW)comObject;
            var sb = new System.Text.StringBuilder(260);
            link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
            return sb.ToString();
        }
        catch
        {
            return null;
        }
        finally
        {
            if (shellLinkObj is not null) Marshal.ReleaseComObject(shellLinkObj);
        }
    }
}
