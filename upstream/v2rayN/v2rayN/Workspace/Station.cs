#nullable enable
using System.ComponentModel;

using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace v2rayN.Workspace;

internal readonly record struct RadioSample(Guid Adapter, string? Name, (long Rx, long Tx) Totals, long At);

// Native Wi-Fi API: profile names are Unicode. No command shell or profile keys involved.
internal sealed partial class Station : INetwork, IDisposable
{
    private readonly string target;
    public string[] Profiles { get; }
    private IntPtr handle;
    private Guid id;

    public Station(string target = "", string back = "")
    {
        this.target = target;
        Check(WlanOpenHandle(2, 0, out _, out handle));
        try
        {
            Check(WlanEnumInterfaces(handle, 0, out var list));
            var adapters = Entries<Adapter>(list).Select(a =>
            {
                Guid guid = a.Id;
                Check(WlanGetProfileList(handle, ref guid, 0, out var profiles));
                var names = Entries<Profile>(profiles).Select(p => p.Name).ToArray();
                return (a.Id, a.State, names);
            }).Where(a => (target.Length == 0 || a.names.Contains(target))
                && (back.Length == 0 || a.names.Contains(back))).ToArray();
            if (adapters.Length == 0)
                throw new InvalidOperationException("请确认无线网卡已启用，且选定的 Wi-Fi 已在同一网卡上保存。可先在 Windows 中连接一次。");
            if (adapters.Length > 1) adapters = adapters.Where(a => a.State == 1).ToArray();
            if (adapters.Length != 1)
                throw new InvalidOperationException("有多张可用的无线网卡，请只启用其中一张后重试。");
            id = adapters[0].Id;
            Profiles = adapters[0].names;
        }
        catch { Dispose(); throw; }
    }

    public string? Current => ReadCurrent(handle, id);

    private static string? ReadCurrent(IntPtr wlan, Guid adapter)
    {
        const int currentConnection = 7, invalidState = 5023;
        var result = WlanQueryInterface(wlan, ref adapter, currentConnection, 0, out _, out var p, 0);
        if (result == invalidState) return null;
        Check(result);
        try
        {
            var c = Marshal.PtrToStructure<Connection>(p);
            return c.State == 1 ? c.Profile : null;
        }
        finally { WlanFreeMemory(p); }
    }

    public bool Visible
    {
        get
        {
            Check(WlanGetAvailableNetworkList(handle, ref id, 0, 0, out var list));
            return Entries<AvailableNetwork>(list).Any(n => n.Profile == target || n.Ssid.Text == target);
        }
    }

    public void Refresh() => Check(WlanScan(handle, ref id, 0, 0, 0));

    public void Connect(string profile)
    {
        var args = new ConnectArgs { Mode = 0, Profile = profile, BssType = 3 };
        Check(WlanConnect(handle, ref id, ref args, 0));
    }

    public bool Ready
    {
        get
        {
            // A route lookup in the local IP table, not a probe to an external service.
            if (GetBestInterface(0x01010101, out var best) != 0) return false;
            var adapter = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n =>
                Guid.TryParse(n.Id, out var guid) && guid == id && n.OperationalStatus == OperationalStatus.Up);
            if (adapter == null || !adapter.Supports(NetworkInterfaceComponent.IPv4)) return false;
            var ip = adapter.GetIPProperties();
            return ip.GetIPv4Properties().Index == best
                && ip.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork)
                && ip.UnicastAddresses.Any(u => u.Address.AddressFamily == AddressFamily.InterNetwork
                    && u.DuplicateAddressDetectionState == DuplicateAddressDetectionState.Preferred);
        }
    }

    // The worker owns the query handle: a rescan or session exit can dispose the UI station at any time.
    internal static RadioSample Measure(Guid adapter)
    {
        Check(WlanOpenHandle(2, 0, out _, out var wlan));
        string? name;
        try { name = ReadCurrent(wlan, adapter); }
        finally { WlanCloseHandle(wlan, 0); }
        var stats = name == null ? null : NetworkInterface.GetAllNetworkInterfaces()
            .FirstOrDefault(n => Guid.TryParse(n.Id, out var guid) && guid == adapter)?.GetIPStatistics();
        return new(adapter, name, (stats?.BytesReceived ?? 0, stats?.BytesSent ?? 0), Environment.TickCount64);
    }

    public void Dispose()
    {
        if (handle != 0) WlanCloseHandle(handle, 0);
        handle = 0;
    }

    private static void Check(uint result)
    {
        if (result == 5)
            throw new InvalidOperationException("Windows 拒绝读取 Wi-Fi。请检查「设置 → 隐私和安全性 → 位置」中的位置服务和桌面应用权限。");
        if (result != 0) throw new Win32Exception((int)result);
    }

    // WLAN_*_LIST begins with two DWORDs (count and cursor), then fixed-width records.
    private static T[] Entries<T>(IntPtr list) where T : struct
    {
        try
        {
            var entries = new T[Marshal.ReadInt32(list)];
            for (int i = 0; i < entries.Length; i++)
                entries[i] = Marshal.PtrToStructure<T>(list + 8 + i * Marshal.SizeOf<T>());
            return entries;
        }
        finally { WlanFreeMemory(list); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Adapter
    {
        public Guid Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Description;
        public uint State;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Profile
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Name;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Ssid
    {
        public uint Length;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Data;
        public readonly string Text => Encoding.UTF8.GetString(Data, 0, checked((int)Length));
    }

    // Only the prefix through wlanAssociationAttributes.dot11Ssid is needed.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Connection
    {
        public uint State, Mode;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Profile;
        public Ssid Ssid;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AvailableNetwork
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Profile;
        public Ssid Ssid;
        public uint BssType, BssidCount, Connectable, Reason, PhyCount;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public uint[] PhyTypes;
        public uint MorePhyTypes, Signal, Security, Auth, Cipher, Flags, Reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ConnectArgs
    {
        public uint Mode;
        [MarshalAs(UnmanagedType.LPWStr)] public string Profile;
        public IntPtr Ssid, Bssids;
        public uint BssType, Flags;
    }

    private const string Wlan = "wlanapi.dll";
    [DllImport(Wlan)] private static extern uint WlanOpenHandle(uint version, IntPtr reserved, out uint actual, out IntPtr handle);
    [DllImport(Wlan)] private static extern uint WlanCloseHandle(IntPtr handle, IntPtr reserved);
    [DllImport(Wlan)] private static extern void WlanFreeMemory(IntPtr memory);
    [DllImport(Wlan)] private static extern uint WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
    [DllImport(Wlan)] private static extern uint WlanGetProfileList(IntPtr handle, ref Guid id, IntPtr reserved, out IntPtr list);
    [DllImport(Wlan)] private static extern uint WlanQueryInterface(IntPtr handle, ref Guid id, int opcode, IntPtr reserved, out uint size, out IntPtr data, IntPtr type);
    [DllImport(Wlan)] private static extern uint WlanGetAvailableNetworkList(IntPtr handle, ref Guid id, uint flags, IntPtr reserved, out IntPtr list);
    [DllImport(Wlan)] private static extern uint WlanScan(IntPtr handle, ref Guid id, IntPtr ssid, IntPtr ieData, IntPtr reserved);
    [DllImport(Wlan)] private static extern uint WlanConnect(IntPtr handle, ref Guid id, ref ConnectArgs args, IntPtr reserved);
    [DllImport("iphlpapi.dll")] private static extern uint GetBestInterface(uint address, out uint index);
}
