using System.Diagnostics;
using System.Runtime.InteropServices;
using TrainerBridge.Core;

namespace TrainerBridge.Platform;

/// <summary>
/// An app's sound in Windows' volume mixer (Core Audio sessions, on every output device): muted for cinema mode, and on
/// again afterwards, but only what this muted; a session muted by hand stays muted.
/// </summary>
sealed class AppSound(string processPart)
{
    /// <summary>The sessions this muted (their instance ids): only these are turned on again.</summary>
    readonly HashSet<string> _muted = new(StringComparer.Ordinal);
    bool _warned;

    /// <summary>Some of the app's sound is off because of this.</summary>
    public bool Muted => _muted.Count > 0;

    /// <summary>
    /// Mutes the app's sessions that are not muted yet (again for a session the app opened since); returns how many
    /// were muted now.
    /// </summary>
    public int Mute() => Each((id, volume) =>
    {
        if (volume.GetMute(out bool muted) != 0 || muted) return false;
        var ctx = Guid.Empty;
        if (volume.SetMute(true, ref ctx) != 0) return false;
        _muted.Add(id);
        return true;
    });

    /// <summary>How many of the app's sessions are muted now (by anyone; cinema-test).</summary>
    public int MutedNow() => Each((_, volume) => volume.GetMute(out bool muted) == 0 && muted);

    /// <summary>Turns on again what <see cref="Mute"/> muted; returns how many.</summary>
    public int Restore()
    {
        if (_muted.Count == 0) return 0;
        int n = Each((id, volume) =>
        {
            if (!_muted.Contains(id)) return false;
            var ctx = Guid.Empty;
            return volume.SetMute(false, ref ctx) == 0;
        });
        _muted.Clear();
        return n;
    }

    /// <summary>
    /// Runs <paramref name="act"/> for each of the app's sessions on each active output device; counts its trues. On a
    /// pool thread (MTA): from the UI thread (STA) a session gives no volume (E_NOINTERFACE, no proxy for it).
    /// </summary>
    int Each(Func<string, ISimpleAudioVolume, bool> act) =>
        Thread.CurrentThread.GetApartmentState() == ApartmentState.MTA ? EachHere(act) : Task.Run(() => EachHere(act)).GetAwaiter().GetResult();

    int EachHere(Func<string, ISimpleAudioVolume, bool> act)
    {
        int n = 0;
        var names = new Dictionary<uint, string>();
        IMMDeviceEnumerator? devices = null;
        IMMDeviceCollection? list = null;
        try
        {
            devices = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            Check(devices.EnumAudioEndpoints(0, 1, out list)); // eRender, DEVICE_STATE_ACTIVE
            Check(list.GetCount(out uint count));
            for (uint i = 0; i < count; i++)
            {
                IMMDevice? device = null;
                object? manager = null;
                IAudioSessionEnumerator? sessions = null;
                try
                {
                    Check(list.Item(i, out device));
                    var iid = typeof(IAudioSessionManager2).GUID;
                    Check(device.Activate(ref iid, 23, IntPtr.Zero, out manager)); // CLSCTX_ALL
                    Check(((IAudioSessionManager2)manager).GetSessionEnumerator(out sessions));
                    Check(sessions.GetCount(out int sessionCount));
                    for (int j = 0; j < sessionCount; j++)
                    {
                        object? session = null;
                        try
                        {
                            Check(sessions.GetSession(j, out session));
                            var control = (IAudioSessionControl2)session;
                            if (control.GetProcessId(out uint pid) < 0 || pid == 0) continue;
                            if (!names.TryGetValue(pid, out var name)) names[pid] = name = ProcessName(pid);
                            if (!name.Contains(processPart, StringComparison.OrdinalIgnoreCase)) continue;
                            if (control.GetSessionInstanceIdentifier(out var id) != 0 || id is null) continue;
                            if (act(id, (ISimpleAudioVolume)session)) n++;
                        }
                        finally { Release(session); }
                    }
                }
                finally { Release(sessions); Release(manager); Release(device); }
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            if (!_warned) Log.Warn($"sound: the volume mixer did not answer ({ex.Message})");
            _warned = true;
        }
        finally { Release(list); Release(devices); }
        return n;
    }

    static string ProcessName(uint pid)
    {
        try { using var p = Process.GetProcessById((int)pid); return p.ProcessName; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return ""; }
    }

    static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }
    static void Release(object? o) { if (o is not null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); }

    // ---------------------------------------------------------------- Core Audio (mmdeviceapi.h, audiopolicy.h)

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        [PreserveSig] int OpenPropertyStore(uint access, out IntPtr properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out uint state);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        // IAudioSessionManager
        [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, uint streamFlags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, uint streamFlags, out IntPtr volume);
        // IAudioSessionManager2
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
        [PreserveSig] int RegisterSessionNotification(IntPtr notification);
        [PreserveSig] int UnregisterSessionNotification(IntPtr notification);
        [PreserveSig] int RegisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string sessionId, IntPtr notification);
        [PreserveSig] int UnregisterDuckNotification(IntPtr notification);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        // IAudioSessionControl
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr name);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, ref Guid context);
        [PreserveSig] int GetIconPath(out IntPtr path);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid context);
        [PreserveSig] int GetGroupingParam(out Guid group);
        [PreserveSig] int SetGroupingParam(ref Guid group, ref Guid context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr notification);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr notification);
        // IAudioSessionControl2
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid context);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
