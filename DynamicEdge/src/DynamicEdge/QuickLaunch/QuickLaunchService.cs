using System.IO;
using System.Text.Json;

namespace DynamicEdge.QuickLaunch;

/// <summary>
/// Three configurable quick-launch slots (apps, terminals, or files), persisted the
/// same way as clipboard history: local-only JSON, no cloud sync. Folder-picking
/// specifically isn't wired up in this build - see SetSlot's remarks - only a file
/// picker exists, which still covers "launch this .exe/.lnk" fully.
/// </summary>
internal sealed class QuickLaunchService
{
    public const int SlotCount = 3;

    private static readonly string StorePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DynamicEdge", "quick-launch.json");

    private readonly string?[] _slots = new string?[SlotCount];
    public event Action? Changed;

    public string? GetSlot(int index) => index is >= 0 and < SlotCount ? _slots[index] : null;

    /// <summary>
    /// Sets a slot to an absolute file path. No dedicated folder-browser dialog is
    /// wired up here: .NET 7 WPF (this project's TFM - see DynamicEdge.csproj's remarks
    /// on the .NET 8 SDK not being available) doesn't yet have the OpenFolderDialog
    /// added in .NET 8, and pulling in System.Windows.Forms.FolderBrowserDialog for one
    /// picker isn't worth the framework reference. A shortcut (.lnk) that targets a
    /// folder still launches correctly via ShellExecute, which is the practical
    /// workaround until a dedicated folder picker is worth adding.
    /// </summary>
    public void SetSlot(int index, string? path)
    {
        if (index is < 0 or >= SlotCount) return;
        _slots[index] = path;
        Save();
        Changed?.Invoke();
    }

    public void Load()
    {
        try
        {
            if (!File.Exists(StorePath)) return;
            var loaded = JsonSerializer.Deserialize<string?[]>(File.ReadAllText(StorePath));
            if (loaded is null) return;
            for (int i = 0; i < SlotCount && i < loaded.Length; i++)
                _slots[i] = loaded[i];
        }
        catch
        {
            // Corrupt/missing file: three empty slots is a fully valid starting state.
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            File.WriteAllText(StorePath, JsonSerializer.Serialize(_slots));
        }
        catch
        {
            // Best-effort persistence, matching every other JSON-backed service here.
        }
    }
}
