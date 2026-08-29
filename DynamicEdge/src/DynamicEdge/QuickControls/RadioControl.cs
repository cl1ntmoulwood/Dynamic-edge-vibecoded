using System.Linq;
using Windows.Devices.Radios;

namespace DynamicEdge.QuickControls;

/// <summary>
/// Wi-Fi, Bluetooth, and "Airplane Mode" via the WinRT Radio API - the same kind of
/// WinRT surface this project already leans on for GSMTC, so no new interop pattern.
///
/// There is no single WinRT "airplane mode" switch distinct from the individual radios:
/// airplane mode is implemented here as literally what it means - turn every radio off,
/// remembering which ones were actually on beforehand so turning it back off restores
/// them rather than leaving everything off or guessing.
/// </summary>
internal sealed class RadioControl
{
    private bool _airplaneModeActive;
    private bool _wifiWasOnBeforeAirplaneMode;
    private bool _bluetoothWasOnBeforeAirplaneMode;

    public event Action? Changed;

    private async Task<IReadOnlyList<Radio>> GetRadiosAsync()
    {
        var access = await Radio.RequestAccessAsync();
        return access == RadioAccessStatus.Allowed
            ? await Radio.GetRadiosAsync()
            : Array.Empty<Radio>();
    }

    private async Task<Radio?> FindAsync(RadioKind kind) =>
        (await GetRadiosAsync()).FirstOrDefault(r => r.Kind == kind);

    public async Task<bool?> IsOnAsync(RadioKind kind)
    {
        var radio = await FindAsync(kind);
        return radio is null ? null : radio.State == RadioState.On;
    }

    public async Task SetOnAsync(RadioKind kind, bool on)
    {
        var radio = await FindAsync(kind);
        if (radio is null) return;
        await radio.SetStateAsync(on ? RadioState.On : RadioState.Off);
        Changed?.Invoke();
    }

    public bool IsAirplaneModeActive => _airplaneModeActive;

    public async Task ToggleAirplaneModeAsync()
    {
        if (_airplaneModeActive)
        {
            // Restore only what was actually on before - not a blanket "turn everything
            // back on", which would incorrectly re-enable Bluetooth for a user who had
            // it off already before airplane mode was ever toggled.
            if (_wifiWasOnBeforeAirplaneMode) await SetOnAsync(RadioKind.WiFi, true);
            if (_bluetoothWasOnBeforeAirplaneMode) await SetOnAsync(RadioKind.Bluetooth, true);
            _airplaneModeActive = false;
        }
        else
        {
            _wifiWasOnBeforeAirplaneMode = await IsOnAsync(RadioKind.WiFi) ?? false;
            _bluetoothWasOnBeforeAirplaneMode = await IsOnAsync(RadioKind.Bluetooth) ?? false;
            await SetOnAsync(RadioKind.WiFi, false);
            await SetOnAsync(RadioKind.Bluetooth, false);
            _airplaneModeActive = true;
        }
        Changed?.Invoke();
    }
}
