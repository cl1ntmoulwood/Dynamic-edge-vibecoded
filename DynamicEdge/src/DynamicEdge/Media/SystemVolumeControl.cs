using System.Runtime.InteropServices;

namespace DynamicEdge.Media;

/// <summary>
/// System (master) volume control via the classic WASAPI endpoint-volume COM
/// interfaces - not a NuGet package (no audio library exists in this project's
/// dependency list and none is justified for four method calls): the
/// IMMDeviceEnumerator/IMMDevice/IAudioEndpointVolume interfaces have been stable since
/// Windows Vista and are exactly what every "how do I control system volume from C#"
/// answer eventually bottoms out in anyway.
///
/// GSMTC has no volume API of its own - a session's own app-level volume isn't exposed
/// there, and the reference app's "Master Volume Flyout" controls the SYSTEM output
/// level, not any one app's session - so this intentionally targets the default render
/// endpoint's master volume, not per-app (IAudioSessionManager2) volume.
/// </summary>
internal sealed class SystemVolumeControl : IDisposable
{
    private const int CLSCTX_ALL = 23; // INPROC_SERVER | INPROC_HANDLER | LOCAL_SERVER | REMOTE_SERVER

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject { }

    private enum EDataFlow { eRender = 0, eCapture = 1, eAll = 2 }
    private enum ERole { eConsole = 0, eMultimedia = 1, eCommunications = 2 }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(EDataFlow dataFlow, int dwStateMask, out IntPtr ppDevices);
        int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice ppEndpoint);
        int GetDevice(string pwstrId, out IMMDevice ppDevice);
        int RegisterEndpointNotificationCallback(IntPtr pClient);
        int UnregisterEndpointNotificationCallback(IntPtr pClient);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        int OpenPropertyStore(int stgmAccess, out IntPtr ppProperties);
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
        int GetState(out int pdwState);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        int RegisterControlChangeNotify(IntPtr pNotify);
        int UnregisterControlChangeNotify(IntPtr pNotify);
        int GetChannelCount(out int pnChannelCount);
        int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
        int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
        int GetMasterVolumeLevel(out float pfLevelDB);
        int GetMasterVolumeLevelScalar(out float pfLevel);
        int SetChannelVolumeLevel(int nChannel, float fLevelDB, ref Guid pguidEventContext);
        int SetChannelVolumeLevelScalar(int nChannel, float fLevel, ref Guid pguidEventContext);
        int GetChannelVolumeLevel(int nChannel, out float pfLevelDB);
        int GetChannelVolumeLevelScalar(int nChannel, out float pfLevel);
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
        int GetVolumeStepInfo(out int pnStep, out int pnStepCount);
        int VolumeStepUp(ref Guid pguidEventContext);
        int VolumeStepDown(ref Guid pguidEventContext);
        int QueryHardwareSupport(out int pdwHardwareSupportMask);
        int GetVolumeRange(out float pflVolumeMindB, out float pflVolumeMaxdB, out float pflVolumeIncrementdB);
    }

    private readonly IAudioEndpointVolume? _endpointVolume;
    private static readonly Guid EventContext = Guid.NewGuid();

    public SystemVolumeControl()
    {
        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out var device);

            var iid = typeof(IAudioEndpointVolume).GUID;
            device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var obj);
            _endpointVolume = (IAudioEndpointVolume)obj;
        }
        catch
        {
            // No default render endpoint (no audio device at all) is a real, if rare,
            // configuration - the volume button degrades to disabled rather than the
            // whole media widget failing to construct.
            _endpointVolume = null;
        }
    }

    public bool IsAvailable => _endpointVolume is not null;

    public float GetVolumeScalar()
    {
        if (_endpointVolume is null) return 0f;
        _endpointVolume.GetMasterVolumeLevelScalar(out float level);
        return level;
    }

    public void SetVolumeScalar(float level)
    {
        if (_endpointVolume is null) return;
        var ctx = EventContext;
        _endpointVolume.SetMasterVolumeLevelScalar(Math.Clamp(level, 0f, 1f), ref ctx);
    }

    public bool GetMute()
    {
        if (_endpointVolume is null) return false;
        _endpointVolume.GetMute(out bool muted);
        return muted;
    }

    public void SetMute(bool mute)
    {
        if (_endpointVolume is null) return;
        var ctx = EventContext;
        _endpointVolume.SetMute(mute, ref ctx);
    }

    public void ToggleMute() => SetMute(!GetMute());

    public void Dispose()
    {
        if (_endpointVolume is not null)
            Marshal.ReleaseComObject(_endpointVolume);
    }
}
