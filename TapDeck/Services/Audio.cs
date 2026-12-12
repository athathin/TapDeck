using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TapDeck.Services;

/// <summary>
/// Windows' Core Audio: one app's own volume and mute (as in the volume mixer, on every playback device it uses), and the
/// microphone's mute (the default recording devices). Call from a background (MTA) thread.
/// </summary>
internal static partial class Audio
{
    private const float Step = 0.1f;

    /// <summary>Null when done, else why not.</summary>
    public static string? App(string app, string action)
    {
        var volumes = Sessions(app);
        if (volumes.Count == 0) return $"{app} isn't making any sound right now.";

        try
        {
            var context = Guid.Empty;
            switch (action)
            {
                case "up":
                case "down":
                    volumes[0].GetMasterVolume(out var level);
                    var next = Math.Clamp(level + (action == "up" ? Step : -Step), 0f, 1f);
                    foreach (var v in volumes)
                    {
                        v.SetMasterVolume(next, ref context);
                        if (action == "up") v.SetMute(false, ref context);
                    }
                    break;

                case "mute":
                    volumes[0].GetMute(out var muted);
                    foreach (var v in volumes) v.SetMute(!muted, ref context);
                    break;

                default:
                    return "Unknown control.";
            }
            return null;
        }
        finally
        {
            foreach (var v in volumes) Marshal.ReleaseComObject(v);
        }
    }

    /// <summary>The app's sound is off (null when it has no sound session).</summary>
    public static bool? AppMuted(string app)
    {
        var volumes = Sessions(app);
        try
        {
            if (volumes.Count == 0) return null;
            volumes[0].GetMute(out var muted);
            return muted;
        }
        finally
        {
            foreach (var v in volumes) Marshal.ReleaseComObject(v);
        }
    }

    /// <summary>Volume 0–100 of the app (null without a sound session).</summary>
    public static int? AppLevel(string app)
    {
        var volumes = Sessions(app);
        try
        {
            if (volumes.Count == 0) return null;
            volumes[0].GetMasterVolume(out var level);
            return (int)Math.Round(level * 100);
        }
        finally
        {
            foreach (var v in volumes) Marshal.ReleaseComObject(v);
        }
    }

    /// <summary>Turns the microphone on or off. Null when done, else why not.</summary>
    public static string? ToggleMic()
    {
        var mics = Microphones();
        if (mics.Count == 0) return "No microphone found on the PC.";
        try
        {
            mics[0].GetMute(out var muted);
            var context = Guid.Empty;
            foreach (var m in mics) m.SetMute(!muted, ref context);
            return null;
        }
        finally
        {
            foreach (var m in mics) Marshal.ReleaseComObject(m);
        }
    }

    public static bool? MicMuted()
    {
        var mics = Microphones();
        try
        {
            if (mics.Count == 0) return null;
            mics[0].GetMute(out var muted);
            return muted;
        }
        finally
        {
            foreach (var m in mics) Marshal.ReleaseComObject(m);
        }
    }

    /// <summary>Sets the app's own volume (0–100; above 0 also unmutes it). Null when done, else why not.</summary>
    public static string? SetAppLevel(string app, int level)
    {
        var volumes = Sessions(app);
        if (volumes.Count == 0) return $"{app} isn't making any sound right now.";
        try
        {
            var context = Guid.Empty;
            foreach (var v in volumes)
            {
                v.SetMasterVolume(Math.Clamp(level, 0, 100) / 100f, ref context);
                if (level > 0) v.SetMute(false, ref context);
            }
            return null;
        }
        finally
        {
            foreach (var v in volumes) Marshal.ReleaseComObject(v);
        }
    }

    /// <summary>The PC's volume (the output Windows plays on) 0–100, and whether it is muted; null without an output.</summary>
    public static (int Level, bool Muted)? Speakers()
    {
        var speakers = Speaker();
        if (speakers is null) return null;
        try
        {
            speakers.GetMasterVolumeLevelScalar(out var level);
            speakers.GetMute(out var muted);
            return ((int)Math.Round(level * 100), muted);
        }
        catch (COMException) { return null; }
        finally { Marshal.ReleaseComObject(speakers); }
    }

    /// <summary>Sets the PC's volume 0–100 (above 0 also unmutes). Null when done, else why not.</summary>
    public static string? SetSpeakers(int level)
    {
        var speakers = Speaker();
        if (speakers is null) return "No sound output is connected to the PC.";
        try
        {
            var context = Guid.Empty;
            speakers.SetMasterVolumeLevelScalar(Math.Clamp(level, 0, 100) / 100f, ref context);
            if (level > 0) speakers.SetMute(false, ref context);
            return null;
        }
        catch (COMException) { return "Windows didn't take the new volume."; }
        finally { Marshal.ReleaseComObject(speakers); }
    }

    /// <summary>Mutes or unmutes the PC's sound. Null when done, else why not.</summary>
    public static string? ToggleSpeakers()
    {
        var speakers = Speaker();
        if (speakers is null) return "No sound output is connected to the PC.";
        try
        {
            speakers.GetMute(out var muted);
            var context = Guid.Empty;
            speakers.SetMute(!muted, ref context);
            return null;
        }
        catch (COMException) { return "Windows didn't take it."; }
        finally { Marshal.ReleaseComObject(speakers); }
    }

    private static IAudioEndpointVolume? Speaker()
    {
        IMMDeviceEnumerator? enumerator = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            if (enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia, out var device) != 0 || device is null) return null;
            var iid = typeof(IAudioEndpointVolume).GUID;
            device.Activate(ref iid, ClsctxAll, IntPtr.Zero, out var volume);
            Marshal.ReleaseComObject(device);
            return (IAudioEndpointVolume)volume;
        }
        catch (COMException) { return null; }
        catch (InvalidCastException) { return null; }
        finally
        {
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
        }
    }

    // ---------- Core Audio ----------

    private static List<ISimpleAudioVolume> Sessions(string app)
    {
        var found = new List<ISimpleAudioVolume>();
        if (string.IsNullOrWhiteSpace(app)) return found;

        IMMDeviceEnumerator? enumerator = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            enumerator.EnumAudioEndpoints(DataFlow.Render, DeviceStateActive, out var devices);
            devices.GetCount(out var count);

            for (var i = 0; i < count; i++)
            {
                devices.Item(i, out var device);
                var iid = typeof(IAudioSessionManager2).GUID;
                device.Activate(ref iid, ClsctxAll, IntPtr.Zero, out var managerObject);
                var manager = (IAudioSessionManager2)managerObject;
                manager.GetSessionEnumerator(out var sessions);
                sessions.GetCount(out var sessionCount);

                for (var s = 0; s < sessionCount; s++)
                {
                    sessions.GetSession(s, out var control);
                    if (Matches(control, app) && control is ISimpleAudioVolume volume)
                        found.Add(volume);
                    else
                        Marshal.ReleaseComObject(control);
                }

                Marshal.ReleaseComObject(sessions);
                Marshal.ReleaseComObject(manager);
                Marshal.ReleaseComObject(device);
            }
            Marshal.ReleaseComObject(devices);
        }
        catch (COMException) { }
        catch (InvalidCastException) { }
        finally
        {
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
        }

        return found;
    }

    private static bool Matches(IAudioSessionControl2 control, string app)
    {
        try
        {
            control.GetProcessId(out var pid);
            if (pid == 0) return false;
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName.Contains(app, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or COMException)
        {
            return false;
        }
    }

    private static List<IAudioEndpointVolume> Microphones()
    {
        var found = new List<IAudioEndpointVolume>();
        IMMDeviceEnumerator? enumerator = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            var ids = new HashSet<string>();
            foreach (var role in new[] { Role.Communications, Role.Console })
            {
                if (enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, role, out var device) != 0 || device is null) continue;
                device.GetId(out var idPtr);
                var id = Marshal.PtrToStringUni(idPtr) ?? "";
                Marshal.FreeCoTaskMem(idPtr);
                if (ids.Add(id))
                {
                    var iid = typeof(IAudioEndpointVolume).GUID;
                    device.Activate(ref iid, ClsctxAll, IntPtr.Zero, out var volume);
                    found.Add((IAudioEndpointVolume)volume);
                }
                Marshal.ReleaseComObject(device);
            }
        }
        catch (COMException) { }
        catch (InvalidCastException) { }
        finally
        {
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
        }
        return found;
    }

    private const int DeviceStateActive = 1;
    private const int ClsctxAll = 23;

    private enum DataFlow { Render = 0, Capture = 1 }
    private enum Role { Console = 0, Multimedia = 1, Communications = 2 }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(DataFlow flow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(DataFlow flow, Role role, out IMMDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        void GetCount(out int count);
        void Item(int index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        void Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        void OpenPropertyStore(int access, out IntPtr properties);
        void GetId(out IntPtr id);
        void GetState(out int state);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        void GetAudioSessionControl(IntPtr sessionGuid, int flags, out IntPtr control);
        void GetSimpleAudioVolume(IntPtr sessionGuid, int flags, out IntPtr volume);
        void GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        void GetCount(out int count);
        void GetSession(int index, out IAudioSessionControl2 session);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        // IAudioSessionControl
        void GetState(out int state);
        void GetDisplayName(out IntPtr name);
        void SetDisplayName(IntPtr name, ref Guid context);
        void GetIconPath(out IntPtr path);
        void SetIconPath(IntPtr path, ref Guid context);
        void GetGroupingParam(out Guid grouping);
        void SetGroupingParam(ref Guid grouping, ref Guid context);
        void RegisterAudioSessionNotification(IntPtr client);
        void UnregisterAudioSessionNotification(IntPtr client);
        // IAudioSessionControl2
        void GetSessionIdentifier(out IntPtr id);
        void GetSessionInstanceIdentifier(out IntPtr id);
        void GetProcessId(out uint pid);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        void SetMasterVolume(float level, ref Guid context);
        void GetMasterVolume(out float level);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify(IntPtr notify);
        void UnregisterControlChangeNotify(IntPtr notify);
        void GetChannelCount(out int count);
        void SetMasterVolumeLevel(float level, ref Guid context);
        void SetMasterVolumeLevelScalar(float level, ref Guid context);
        void GetMasterVolumeLevel(out float level);
        void GetMasterVolumeLevelScalar(out float level);
        void SetChannelVolumeLevel(int channel, float level, ref Guid context);
        void SetChannelVolumeLevelScalar(int channel, float level, ref Guid context);
        void GetChannelVolumeLevel(int channel, out float level);
        void GetChannelVolumeLevelScalar(int channel, out float level);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
