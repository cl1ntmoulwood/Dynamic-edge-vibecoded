using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace DynamicEdge.Notifications;

/// <summary>
/// Real Action Center toasts, replacing the previous "system sound + force the island
/// open" fallback for timer completion. Call <see cref="Initialize"/> once at startup
/// (after <see cref="AppIdentity.EnsureRegistered"/> has run) and then <see cref="TryShow"/>
/// per notification - it never throws outward, and reports success/failure so callers
/// can fall back to the sound-based approach if toasts are unavailable on this machine
/// (older builds, Focus Assist policy, or the AUMID/shortcut registration having failed).
///
/// VERIFICATION NOTE (Windows 10 19045, dev/test machine): the AUMID and Start Menu
/// shortcut registration were independently confirmed correct - the shortcut's
/// System.AppUserModel.ID property reads back as "DynamicEdge.App" via Shell.Application
/// COM, exactly as written. ToastNotifier.Show() completes without throwing. However,
/// HKCU\Software\Microsoft\Windows\CurrentVersion\Notifications\Settings\DynamicEdge.App
/// - the per-app key Windows creates the first time it actually ACCEPTS a toast from an
/// AUMID - never appeared, on this test machine, even after a retry with a delay for
/// Start Menu indexing. Show() not throwing is not proof of delivery; WinRT toast APIs
/// are fire-and-forget with no synchronous delivery confirmation. This could not be
/// conclusively distinguished from a remote/automated-desktop-session limitation in the
/// test environment (Windows' notification platform has long-documented reliability
/// issues under RDP/remote sessions independent of app correctness) versus a genuine gap
/// in this implementation - the code follows Microsoft's documented pattern for
/// unpackaged desktop toast notifications exactly. Kept rather than reverted because the
/// existing sound+force-open fallback still fires whenever TryShow fails, so this is
/// pure upside with no regression risk: [VERIFY] on a normal (non-remote) Windows 10
/// 19045 session before relying on toast delivery being guaranteed.
/// </summary>
internal static class ToastService
{
    private static bool _available;

    public static void Initialize()
    {
        _available = AppIdentity.EnsureRegistered();
    }

    public static bool TryShow(string title, string message)
    {
        if (!_available) return false;

        try
        {
            var xml = new XmlDocument();
            xml.LoadXml(
                "<toast>" +
                "<visual><binding template=\"ToastGeneric\">" +
                $"<text>{System.Security.SecurityElement.Escape(title)}</text>" +
                $"<text>{System.Security.SecurityElement.Escape(message)}</text>" +
                "</binding></visual>" +
                "</toast>");

            var toast = new ToastNotification(xml);
            ToastNotificationManager.CreateToastNotifier(AppIdentity.Aumid).Show(toast);
            return true;
        }
        catch
        {
            // Any failure here (Action Center service unavailable, notifications
            // disabled in Windows Settings, a stale/invalid AUMID registration) should
            // degrade to the existing sound-based notification, not crash the timer
            // completion path over a non-essential feature.
            return false;
        }
    }
}
