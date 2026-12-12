using System.Runtime.InteropServices;

namespace TapDeck.Services;

/// <summary>
/// How busy the PC is, for the info tiles: CPU (since the last look), memory in use, and the graphics card's 3D engines
/// (as Task Manager's GPU column). Each look is cheap; <see cref="LiveState"/> looks every two seconds while a phone watches.
/// </summary>
internal static class SystemInfo
{
    private static readonly object Gate = new();
    private static ulong _idle, _total;
    private static IntPtr _gpuQuery, _gpuCounter;
    private static bool _gpuFailed;

    /// <summary>CPU use in percent since the last call (null the first time).</summary>
    public static int? Cpu()
    {
        lock (Gate)
        {
            if (!GetSystemTimes(out var idle, out var kernel, out var user)) return null;
            var total = kernel + user;   // (kernel time includes idle time)
            int? percent = null;
            if (_total != 0 && total > _total)
                percent = (int)Math.Round(100.0 * (1 - (double)(idle - _idle) / (total - _total)));
            (_idle, _total) = (idle, total);
            return percent is null ? null : Math.Clamp(percent.Value, 0, 100);
        }
    }

    /// <summary>Memory in use, percent.</summary>
    public static int? Memory()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref status) ? (int)status.Load : null;
    }

    /// <summary>The graphics card's 3D use in percent (null the first time, or when Windows doesn't count it).</summary>
    public static int? Gpu()
    {
        lock (Gate)
        {
            if (_gpuFailed) return null;
            if (_gpuQuery == IntPtr.Zero)
            {
                if (PdhOpenQuery(null, IntPtr.Zero, out _gpuQuery) != 0 ||
                    PdhAddEnglishCounter(_gpuQuery, @"\GPU Engine(*engtype_3D)\Utilization Percentage", IntPtr.Zero, out _gpuCounter) != 0)
                {
                    _gpuFailed = true;
                    return null;
                }
                PdhCollectQueryData(_gpuQuery);
                return null;
            }

            if (PdhCollectQueryData(_gpuQuery) != 0) return null;
            uint size = 0;
            const uint FormatDouble = 0x200;
            var status = PdhGetFormattedCounterArray(_gpuCounter, FormatDouble, ref size, out _, IntPtr.Zero);
            if (status != unchecked((int)0x800007D2) || size == 0) return status == 0 ? 0 : null;   // PDH_MORE_DATA

            var buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArray(_gpuCounter, FormatDouble, ref size, out var count, buffer) != 0) return null;
                // PDH_FMT_COUNTERVALUE_ITEM: name pointer, then { status, (padding), double }
                var itemSize = IntPtr.Size + 16;
                double sum = 0;
                for (var i = 0; i < count; i++)
                {
                    var item = buffer + i * itemSize;
                    if (Marshal.ReadInt32(item, IntPtr.Size) is 0 or 1)
                        sum += BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, IntPtr.Size + 8));
                }
                return (int)Math.Clamp(Math.Round(sum), 0, 100);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    private static long _received, _sent;
    private static readonly System.Diagnostics.Stopwatch NetworkClock = new();

    /// <summary>
    /// Bytes per second down and up since the last call (null the first time), over the connections that reach the internet
    /// (up, with a gateway): so a Hyper-V switch and the network card under it aren't counted twice, and loopback never.
    /// </summary>
    public static (double Down, double Up)? Network()
    {
        long received = 0, sent = 0;
        try
        {
            foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up ||
                    nic.NetworkInterfaceType is System.Net.NetworkInformation.NetworkInterfaceType.Loopback
                        or System.Net.NetworkInformation.NetworkInterfaceType.Tunnel ||
                    nic.GetIPProperties().GatewayAddresses.Count == 0) continue;
                var stats = nic.GetIPStatistics();
                received += stats.BytesReceived;
                sent += stats.BytesSent;
            }
        }
        catch (System.Net.NetworkInformation.NetworkInformationException) { return null; }

        lock (Gate)
        {
            var seconds = NetworkClock.Elapsed.TotalSeconds;
            (double, double)? rate = null;
            if (NetworkClock.IsRunning && seconds > 0.2)
                rate = (Math.Max(0, received - _received) / seconds, Math.Max(0, sent - _sent) / seconds);
            (_received, _sent) = (received, sent);
            NetworkClock.Restart();
            return rate;
        }
    }

    /// <summary>"0 KB/s", "850 KB/s", "1.2 MB/s", "35 MB/s".</summary>
    public static string Speed(double bytesPerSecond)
    {
        var kb = bytesPerSecond / 1024;
        if (kb < 1000) return $"{Math.Round(kb):0} KB/s";
        var mb = kb / 1024;
        if (mb < 1000) return mb < 10 ? $"{mb:0.0} MB/s" : $"{Math.Round(mb):0} MB/s";
        var gb = mb / 1024;
        return gb < 10 ? $"{gb:0.0} GB/s" : $"{Math.Round(gb):0} GB/s";
    }

    /// <summary>"120 GB free" on a drive ("C:"; empty = Windows' drive), or null when it isn't there.</summary>
    public static string? Disk(string drive)
    {
        try
        {
            var name = drive.Trim().TrimEnd('\\');
            if (name.Length == 0) name = System.IO.Path.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\');
            if (name.Length == 1) name += ":";
            var info = new System.IO.DriveInfo(name + "\\");
            if (!info.IsReady) return null;
            return $"{Size(info.AvailableFreeSpace)} free";
        }
        catch (Exception ex) when (ex is ArgumentException or System.IO.IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>"850 MB", "120 GB", "1.8 TB".</summary>
    public static string Size(long bytes)
    {
        double gb = bytes / 1024.0 / 1024 / 1024;
        if (gb < 1) return $"{Math.Round(bytes / 1024.0 / 1024):0} MB";
        if (gb < 1000) return gb < 10 ? $"{gb:0.0} GB" : $"{Math.Round(gb):0} GB";
        return $"{gb / 1024:0.0} TB";
    }

    /// <summary>"85%" (charging: "85% ⚡"), or null when the PC has no battery.</summary>
    public static string? Battery()
    {
        if (!GetSystemPowerStatus(out var status) || status.BatteryFlag == 128 || status.BatteryFlag == 255 || status.BatteryLifePercent > 100)
            return null;
        return $"{status.BatteryLifePercent}%" + (status.ACLineStatus == 1 ? " ⚡" : "");
    }

    /// <summary>How long since Windows started: "3d 4h", "5h 12m", "17m".</summary>
    public static string Uptime() => Duration(TimeSpan.FromMilliseconds(Environment.TickCount64));

    public static string Duration(TimeSpan t) =>
        t.TotalDays >= 1 ? $"{(int)t.TotalDays}d {t.Hours}h" : t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}m" : $"{Math.Max(0, t.Minutes)}m";

    /// <summary>"23 ms" to an address (empty = 1.1.1.1), or null when it doesn't answer within a second.</summary>
    public static async Task<string?> PingAsync(string host)
    {
        try
        {
            using var ping = new System.Net.NetworkInformation.Ping();
            var reply = await ping.SendPingAsync(host.Trim().Length == 0 ? "1.1.1.1" : host.Trim(), 1000);
            return reply.Status == System.Net.NetworkInformation.IPStatus.Success ? $"{reply.RoundtripTime} ms" : null;
        }
        catch (Exception ex) when (ex is System.Net.NetworkInformation.PingException or ArgumentException or InvalidOperationException) { return null; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out PowerStatus status);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhOpenQuery(string? source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern int PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint size, out uint count, IntPtr items);
}
