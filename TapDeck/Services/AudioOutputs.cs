using System.Runtime.InteropServices;

namespace TapDeck.Services;

/// <summary>
/// The PC's sound outputs (speakers, headset…): which ones there are, which one Windows plays on, and switching it (for
/// apps and games: Windows' "default device"; the "communications" device, which chat apps use, is left as it is).
/// </summary>
internal static partial class Audio
{
    public sealed record Output(string Id, string Name);

    /// <summary>The connected sound outputs, by their names as Windows' sound settings show them.</summary>
    public static List<Output> Outputs()
    {
        var found = new List<Output>();
        IMMDeviceEnumerator? enumerator = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            enumerator.EnumAudioEndpoints(DataFlow.Render, DeviceStateActive, out var devices);
            devices.GetCount(out var count);
            for (var i = 0; i < count; i++)
            {
                devices.Item(i, out var device);
                found.Add(new Output(IdOf(device), NameOf(device)));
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

    /// <summary>The short name of the output Windows plays on now ("Speakers (Realtek Audio)"), or null.</summary>
    public static string? CurrentOutputName()
    {
        var id = DefaultOutput();
        return id is null ? null : Outputs().FirstOrDefault(o => o.Id == id) is { } o ? ShortName(o.Name) : null;
    }

    /// <summary>The output Windows plays on now (its id), or null.</summary>
    public static string? DefaultOutput()
    {
        IMMDeviceEnumerator? enumerator = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            if (enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia, out var device) != 0 || device is null) return null;
            var id = IdOf(device);
            Marshal.ReleaseComObject(device);
            return id;
        }
        catch (COMException) { return null; }
        catch (InvalidCastException) { return null; }
        finally
        {
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
        }
    }

    /// <summary>
    /// Switches to the next of these outputs after the one playing now (the first, when another one plays). Null when done,
    /// else why not.
    /// </summary>
    public static string? NextOutput(IReadOnlyList<string> ids)
    {
        if (ids.Count == 0) return "Choose the sound outputs for this button in TapDeck on the PC.";
        var connected = Outputs();
        var usable = ids.Where(id => connected.Any(o => o.Id == id)).ToList();
        if (usable.Count == 0) return "None of this button's sound outputs is connected to the PC now.";

        var now = DefaultOutput();
        var next = usable[(usable.IndexOf(now ?? "") + 1) % usable.Count];
        if (next == now) return null;
        return SetDefaultOutput(next) ? null : "Windows didn't switch the sound output.";
    }

    public static bool SetDefaultOutput(string id)
    {
        IPolicyConfig? policy = null;
        try
        {
            policy = (IPolicyConfig)new PolicyConfigClient();
            return policy.SetDefaultEndpoint(id, Role.Console) == 0 & policy.SetDefaultEndpoint(id, Role.Multimedia) == 0;
        }
        catch (COMException) { return false; }
        catch (InvalidCastException) { return false; }
        finally
        {
            if (policy is not null) Marshal.ReleaseComObject(policy);
        }
    }

    /// <summary>"Speakers (Realtek(R) Audio)" → "Speakers (Realtek Audio)".</summary>
    public static string ShortName(string name) => name.Replace("(R)", "", StringComparison.Ordinal).Replace("(TM)", "", StringComparison.Ordinal).Trim();

    private static string IdOf(IMMDevice device)
    {
        device.GetId(out var idPtr);
        try { return Marshal.PtrToStringUni(idPtr) ?? ""; }
        finally { Marshal.FreeCoTaskMem(idPtr); }
    }

    private static string NameOf(IMMDevice device)
    {
        IntPtr storePtr = IntPtr.Zero;
        try
        {
            device.OpenPropertyStore(0, out storePtr);   // STGM_READ
            var store = (IPropertyStore)Marshal.GetObjectForIUnknown(storePtr);
            try
            {
                var key = new PropertyKey { Format = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 14 };   // friendly name
                store.GetValue(ref key, out var value);
                try { return value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) ?? "Sound output" : "Sound output"; }
                finally { PropVariantClear(ref value); }
            }
            finally
            {
                Marshal.ReleaseComObject(store);
            }
        }
        catch (COMException) { return "Sound output"; }
        finally
        {
            if (storePtr != IntPtr.Zero) Marshal.Release(storePtr);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid Format;
        public int Id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort Type;
        public ushort Reserved1, Reserved2, Reserved3;
        public IntPtr Pointer;
        public IntPtr Pointer2;
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out int count);
        void GetAt(int index, out PropertyKey key);
        void GetValue(ref PropertyKey key, out PropVariant value);
    }

    // Windows' own (undocumented, but stable since Windows 7) way to set the default device, as the sound settings do
    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    private class PolicyConfigClient;

    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr format);
        [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id, int defaultFormat, IntPtr format);
        [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr endpointFormat, IntPtr mixFormat);
        [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string id, int defaultPeriod, IntPtr period, IntPtr minimum);
        [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr period);
        [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr mode);
        [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr mode);
        [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, int store, IntPtr key, IntPtr value);
        [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, int store, IntPtr key, IntPtr value);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, Role role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string id, int visible);
    }
}
