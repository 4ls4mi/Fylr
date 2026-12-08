using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Fylr;

static class NetworkConnectionInventory
{
    const string ConnectionsKey = @"SYSTEM\CurrentControlSet\Control\Network\{4D36E972-E325-11CE-BFC1-08002BE10318}";
    const uint DisabledProblem = 22; // CM_PROB_DISABLED
    // Hardware buses. Software-enumerated adapters (ROOT, SWD, Wi-Fi Direct and Hyper-V switches) are virtual.
    static readonly string[] PhysicalBuses = ["PCI", "USB", "BTH", "PCMCIA", "SD", "SDIO", "ACPI", "VMBUS"];
    static readonly string[] VirtualNames = ["Hyper-V", "VirtualBox", "Virtual", "VMware", "WireGuard", "TAP-Windows", "TUN Adapter", "Wintun",
        "VPN", "Wi-Fi Direct", "WAN Miniport", "Kernel Debug", "Teredo", "6to4", "IP-HTTPS", "ISATAP", "Loopback", "Npcap", "Pseudo-Interface"];
    static readonly Regex FilterBinding = new(@"-\d{4}$", RegexOptions.CultureInvariant);

    // NDIS filter drivers (QoS, WFP, Npcap, VirtualBox NDIS) appear as extra interfaces named "<adapter>-<filter>-0000".
    internal static bool IsFilterBinding(string name, string description) =>
        FilterBinding.IsMatch(name.Trim()) || FilterBinding.IsMatch(description.Trim()) || FylrWindow.IsAdapterFilter(description);

    internal static bool LooksVirtual(NetworkInterface adapter) =>
        adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp ||
        VirtualNames.Any(part => adapter.Description.Contains(part, StringComparison.OrdinalIgnoreCase));

    // Windows lists each user-facing connection (what Network Connections shows) under the network class key, including
    // disabled adapters. The PnP instance tells hardware (PCI, USB, Bluetooth) from software adapters, and NDIS filter
    // bindings never appear there. Earlier versions read Win32_NetworkAdapter through late-bound WMI scripting, whose
    // enumeration throws on current .NET (DISP_E_EXCEPTION), so the page silently fell back to every interface.
    internal static NetworkInterface[] Read()
    {
        var interfaces = NetworkInterface.GetAllNetworkInterfaces();
        var result = new List<NetworkInterface>();
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(ConnectionsKey);
            if (root != null)
                foreach (var id in root.GetSubKeyNames())
                {
                    if (!Guid.TryParse(id, out var guid)) continue;
                    using var connection = root.OpenSubKey(id + @"\Connection");
                    if (connection?.GetValue("Name") is not string name || string.IsNullOrWhiteSpace(name)) continue;
                    var instance = connection.GetValue("PnPInstanceId") as string ?? "";
                    var wireless = connection.GetValue("MediaSubType") is int media && media == 2;
                    var inner = interfaces.FirstOrDefault(adapter => Guid.TryParse(adapter.Id, out var other) && other == guid);
                    var (present, disabled) = instance.Length > 0 ? DeviceState(instance) : (inner != null, false);
                    // Removed hardware and dormant tunnels (Teredo, 6to4, IP-HTTPS) stay registered but are not present.
                    if (!present || !disabled && inner?.OperationalStatus == OperationalStatus.NotPresent) continue;
                    var description = inner?.Description is { Length: > 0 } live ? live : DeviceDescription(instance) ?? name;
                    if (IsFilterBinding(name, description)) continue;
                    var physical = IsHardwareInstance(instance) && !description.Contains("Wi-Fi Direct", StringComparison.OrdinalIgnoreCase);
                    result.Add(new Connection(inner, guid.ToString("B").ToUpperInvariant(), name, description, physical,
                        false, wireless, !disabled));
                }
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException) { }
        return result.Count > 0 ? result.ToArray() : Fallback(interfaces);
    }

    internal static bool IsHardwareInstance(string instance) =>
        PhysicalBuses.Contains(instance.Split('\\', 2)[0], StringComparer.OrdinalIgnoreCase);

    static NetworkInterface[] Fallback(NetworkInterface[] interfaces) => interfaces
        .Where(adapter => adapter.NetworkInterfaceType != NetworkInterfaceType.Loopback && !IsFilterBinding(adapter.Name, adapter.Description) &&
            adapter.OperationalStatus != OperationalStatus.NotPresent)
        .DistinctBy(adapter => adapter.Id, StringComparer.OrdinalIgnoreCase)
        .Select(adapter => (NetworkInterface)new Connection(adapter, adapter.Id, adapter.Name, adapter.Description,
            !LooksVirtual(adapter), adapter.OperationalStatus == OperationalStatus.Up,
            adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211, null))
        .ToArray();

    static (bool Present, bool Disabled) DeviceState(string instance)
    {
        try
        {
            if (CM_Locate_DevNodeW(out var node, instance, 0) != 0) return (false, false);
            return (true, CM_Get_DevNode_Status(out _, out var problem, node, 0) == 0 && problem == DisabledProblem);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { return (true, false); }
    }

    static string? DeviceDescription(string instance)
    {
        if (instance.Length == 0) return null;
        try
        {
            using var device = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + instance);
            var text = device?.GetValue("FriendlyName") as string ?? device?.GetValue("DeviceDesc") as string;
            if (string.IsNullOrWhiteSpace(text)) return null;
            return text.StartsWith('@') && text.LastIndexOf(';') is var split and > 0 ? text[(split + 1)..] : text;
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException) { return null; }
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Locate_DevNodeW(out uint node, string instance, uint flags);
    [DllImport("cfgmgr32.dll")]
    static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint node, uint flags);

    // Disabled connections do not appear in GetAllNetworkInterfaces. Preserve their Windows name and actions.
    internal sealed class Connection(NetworkInterface? inner,string id,string name,string description,bool physical,bool connected,bool wireless,bool? enabled) : NetworkInterface
    {
        internal bool Physical => physical;
        internal bool? Enabled => enabled;
        public override string Id => id;
        public override string Name => name;
        public override string Description => description;
        public override OperationalStatus OperationalStatus => enabled==false?OperationalStatus.Down:inner?.OperationalStatus??(connected?OperationalStatus.Up:OperationalStatus.Down);
        public override NetworkInterfaceType NetworkInterfaceType => inner?.NetworkInterfaceType??(wireless?NetworkInterfaceType.Wireless80211:NetworkInterfaceType.Ethernet);
        public override long Speed => inner?.Speed??0;
        public override bool IsReceiveOnly => inner?.IsReceiveOnly??false;
        public override bool SupportsMulticast => inner?.SupportsMulticast??false;
        public override IPInterfaceProperties GetIPProperties() => inner?.GetIPProperties()??throw new NetworkInformationException();
        public override IPv4InterfaceStatistics GetIPv4Statistics() => inner?.GetIPv4Statistics()??throw new NetworkInformationException();
        public override PhysicalAddress GetPhysicalAddress() => inner?.GetPhysicalAddress()??PhysicalAddress.None;
        public override bool Supports(NetworkInterfaceComponent component) => inner?.Supports(component)??false;
    }
}
