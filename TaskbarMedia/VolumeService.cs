using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace TaskbarMedia;

public readonly record struct VolumeState(float Level, bool Muted, bool IsAppSession);

/// <summary>
/// Lightweight WASAPI COM interop for system master volume and per-app session volume.
/// When per-app matching cannot find a session for the active player, it falls back seamlessly to master volume.
/// </summary>
internal static class VolumeService
{
    public static VolumeState Get(string? sourceAppAumid, bool preferApp) =>
        WithTarget(sourceAppAumid, preferApp,
            app =>
            {
                app.GetMasterVolume(out float level);
                app.GetMute(out bool muted);
                return new VolumeState(Math.Clamp(level, 0f, 1f), muted, true);
            },
            master =>
            {
                master.GetMasterVolumeLevelScalar(out float level);
                master.GetMute(out bool muted);
                return new VolumeState(Math.Clamp(level, 0f, 1f), muted, false);
            });

    public static VolumeState Set(float level, string? sourceAppAumid, bool preferApp)
    {
        float clamped = Math.Clamp(level, 0f, 1f);
        var ctx = Guid.Empty;
        return WithTarget(sourceAppAumid, preferApp,
            app =>
            {
                app.SetMasterVolume(clamped, ref ctx);
                if (clamped > 0f)
                {
                    app.GetMute(out bool muted);
                    if (muted) app.SetMute(false, ref ctx);
                }
                app.GetMute(out bool finalMuted);
                return new VolumeState(clamped, finalMuted, true);
            },
            master =>
            {
                master.SetMasterVolumeLevelScalar(clamped, ref ctx);
                if (clamped > 0f)
                {
                    master.GetMute(out bool muted);
                    if (muted) master.SetMute(false, ref ctx);
                }
                master.GetMute(out bool finalMuted);
                return new VolumeState(clamped, finalMuted, false);
            });
    }

    public static VolumeState Adjust(float delta, string? sourceAppAumid, bool preferApp)
    {
        var cur = Get(sourceAppAumid, preferApp);
        return Set(cur.Level + delta, sourceAppAumid, preferApp);
    }

    public static VolumeState ToggleMute(string? sourceAppAumid, bool preferApp)
    {
        var ctx = Guid.Empty;
        return WithTarget(sourceAppAumid, preferApp,
            app =>
            {
                app.GetMasterVolume(out float level);
                app.GetMute(out bool muted);
                bool next = !muted;
                app.SetMute(next, ref ctx);
                return new VolumeState(Math.Clamp(level, 0f, 1f), next, true);
            },
            master =>
            {
                master.GetMasterVolumeLevelScalar(out float level);
                master.GetMute(out bool muted);
                bool next = !muted;
                master.SetMute(next, ref ctx);
                return new VolumeState(Math.Clamp(level, 0f, 1f), next, false);
            });
    }

    private static VolumeState WithTarget(
        string? sourceAppAumid,
        bool preferApp,
        Func<ISimpleAudioVolume, VolumeState> onApp,
        Func<IAudioEndpointVolume, VolumeState> onMaster)
    {
        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            if (enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out var device) != 0 || device == null)
                return new VolumeState(1f, false, false);

            if (preferApp && !string.IsNullOrEmpty(sourceAppAumid))
            {
                var appVol = FindAppSessionVolume(device, sourceAppAumid);
                if (appVol != null)
                    return onApp(appVol);
            }

            var iidEndpoint = typeof(IAudioEndpointVolume).GUID;
            if (device.Activate(ref iidEndpoint, 23 /* CLSCTX_ALL */, IntPtr.Zero, out object epObj) == 0 && epObj is IAudioEndpointVolume master)
                return onMaster(master);
        }
        catch (Exception)
        {
            // Audio endpoint unavailable or disconnected; return a safe default.
        }
        return new VolumeState(1f, false, false);
    }

    private static ISimpleAudioVolume? FindAppSessionVolume(IMMDevice device, string aumid)
    {
        string token = ExtractMatchToken(aumid);
        if (token.Length == 0) return null;

        ISimpleAudioVolume? fallback = null;
        try
        {
            var iidMgr = typeof(IAudioSessionManager2).GUID;
            if (device.Activate(ref iidMgr, 23, IntPtr.Zero, out object mgrObj) != 0 || mgrObj is not IAudioSessionManager2 mgr)
                return null;

            if (mgr.GetSessionEnumerator(out var sessionEnum) != 0 || sessionEnum == null)
                return null;

            sessionEnum.GetCount(out int count);
            for (int i = 0; i < count; i++)
            {
                if (sessionEnum.GetSession(i, out var ctrl) != 0 || ctrl == null) continue;
                if (ctrl.GetState(out int state) == 0 && state == 2 /* AudioSessionStateExpired */) continue;
                if (ctrl is not IAudioSessionControl2 ctrl2) continue;
                if (ctrl2.IsSystemSoundsSession() == 0) continue; // S_OK (0) = system sounds

                bool matched = false;
                if (ctrl2.GetSessionIdentifier(out string? sid) == 0 && !string.IsNullOrEmpty(sid)
                    && sid.Contains(token, StringComparison.OrdinalIgnoreCase))
                {
                    matched = true;
                }
                else if (ctrl2.GetProcessId(out uint pid) == 0 && pid != 0)
                {
                    try
                    {
                        using var p = Process.GetProcessById((int)pid);
                        if (p.ProcessName.Contains(token, StringComparison.OrdinalIgnoreCase)
                            || token.Contains(p.ProcessName, StringComparison.OrdinalIgnoreCase))
                            matched = true;
                    }
                    catch (Exception) { }
                }

                if (matched && ctrl is ISimpleAudioVolume vol)
                {
                    if (state == 1 /* AudioSessionStateActive */)
                        return vol;
                    fallback ??= vol;
                }
            }
        }
        catch (Exception)
        {
            // Fall back to master volume.
        }
        return fallback;
    }

    private static string ExtractMatchToken(string aumid)
    {
        int bang = aumid.IndexOf('!');
        if (bang >= 0)
        {
            int under = aumid.IndexOf('_');
            string pkg = under > 0 && under < bang ? aumid[..under] : aumid[..bang];
            int dot = pkg.LastIndexOf('.');
            return dot >= 0 && dot + 1 < pkg.Length ? pkg[(dot + 1)..] : pkg;
        }
        return Path.GetFileNameWithoutExtension(aumid);
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? endpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object interfacePointer);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint channelCount);
        [PreserveSig] int SetMasterVolumeLevel(float levelDB, ref Guid eventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid eventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDB);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channelNumber, float levelDB, ref Guid eventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channelNumber, float level, ref Guid eventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint channelNumber, out float levelDB);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channelNumber, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr audioSessionGuid, int streamFlags, out IntPtr sessionControl);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr audioSessionGuid, int streamFlags, out IntPtr audioVolume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator? sessionEnum);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int sessionCount);
        [PreserveSig] int GetSession(int sessionIndex, out IAudioSessionControl? session);
    }

    [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
        [PreserveSig] int GetGroupingParam(out Guid groupingParam);
        [PreserveSig] int SetGroupingParam(ref Guid @override, ref Guid eventContext);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr client);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr client);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        // IAudioSessionControl slots 0..8
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
        [PreserveSig] int GetGroupingParam(out Guid groupingParam);
        [PreserveSig] int SetGroupingParam(ref Guid @override, ref Guid eventContext);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr client);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr client);
        // IAudioSessionControl2 slots 9..12
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string? retVal);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string? retVal);
        [PreserveSig] int GetProcessId(out uint retVal);
        [PreserveSig] int IsSystemSoundsSession();
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid eventContext);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
