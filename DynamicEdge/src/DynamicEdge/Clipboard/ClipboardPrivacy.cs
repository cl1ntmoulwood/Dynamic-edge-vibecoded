namespace DynamicEdge.Clipboard;

/// <summary>
/// Checks the private/exclude clipboard formats password managers register before this
/// app (or any clipboard monitor) is allowed to read the content at all. This is checked
/// FIRST, before any text/image extraction - a rejected clipboard change is never opened,
/// decoded, or even inspected further, so a password manager's actual secret content
/// never touches this process's memory in the first place.
/// </summary>
internal static class ClipboardPrivacy
{
    /// <summary>
    /// The de-facto standard clipboard format 1Password, Bitwarden, KeePass, and others
    /// register alongside the real content specifically so clipboard managers know to
    /// skip it. There is no Win32 API for this beyond checking whether a clipboard format
    /// of this exact registered name is present.
    /// </summary>
    private const string ExcludeFormat = "ExcludeClipboardContentFromMonitorProcessing";

    /// <summary>Windows' own opt-out flag, respected the same way as the above.</summary>
    private const string CanIncludeInHistoryFormat = "CanIncludeInClipboardHistory";

    public static bool IsAllowed(System.Windows.IDataObject data)
    {
        if (data.GetDataPresent(ExcludeFormat))
            return false;

        // When an app explicitly publishes this format, Windows' own Clipboard History
        // (Win+V) honors whatever boolean value is stored in it; a value of false means
        // "do not retain this". We apply the same rule rather than only checking presence.
        if (data.GetDataPresent(CanIncludeInHistoryFormat))
        {
            if (data.GetData(CanIncludeInHistoryFormat) is bool allowed && !allowed)
                return false;
        }

        return true;
    }
}
