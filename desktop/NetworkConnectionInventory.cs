using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace Fylr;

static class NetworkConnectionInventory
{
    // NetConnectionID identifies the user-facing Windows connection, excluding NDIS filter bindings.
    internal static NetworkInterface[] Read()
    {
        var interfaces = NetworkInterface.GetAllNetworkInterfaces();
        object? locator=null, services=null, rows=null;
        try
        {
            var type=Type.GetTypeFromProgID("WbemScripting.SWbemLocator") ?? throw new InvalidOperationException("Windows connection inventory is unavailable.");
            locator=Activator.CreateInstance(type)!;
            services=((dynamic)locator).ConnectServer(".","root\\cimv2");
            rows=((dynamic)services).ExecQuery("SELECT GUID, Name, NetConnectionID, NetConnectionStatus, NetEnabled, PhysicalAdapter, AdapterTypeID FROM Win32_NetworkAdapter WHERE NetConnectionID IS NOT NULL","WQL",48);
            var result=new List<NetworkInterface>();
            foreach(object row in (IEnumerable)rows)
            {
                try
                {
                    dynamic data=row;
                    string? id=data.GUID as string, name=data.NetConnectionID as string, description=data.Name as string;
                    if(string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))continue;
                    if(FylrWindow.IsAdapterFilter(description??""))continue;
                    var existing=interfaces.FirstOrDefault(adapter=>ConnectionKey(adapter.Id)==ConnectionKey(id));
                    object? physicalValue=data.PhysicalAdapter, statusValue=data.NetConnectionStatus, typeValue=data.AdapterTypeID, enabledValue=data.NetEnabled;
                    result.Add(new Connection(existing,id,name,description??name,physicalValue is true,
                        Number(statusValue)==2,Number(typeValue)==9,enabledValue is bool enabled?enabled:null));
                }
                finally { Release(row); }
            }
            return result.Count>0 ? result.DistinctBy(adapter=>ConnectionKey(adapter.Id)).ToArray() : Fallback(interfaces);
        }
        catch(Exception error) when(error is COMException or InvalidOperationException or UnauthorizedAccessException or System.Security.SecurityException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return Fallback(interfaces);
        }
        finally { Release(rows);Release(services);Release(locator); }
    }

    static string ConnectionKey(string id) => Guid.TryParse(id,out var guid)?guid.ToString("D"):id.ToUpperInvariant();
    static int Number(object? value) => value is null or DBNull ? -1 : System.Convert.ToInt32(value);
    static NetworkInterface[] Fallback(NetworkInterface[] interfaces) => interfaces
        .Where(adapter=>adapter.NetworkInterfaceType!=NetworkInterfaceType.Loopback && !FylrWindow.IsAdapterFilter(adapter.Description))
        .DistinctBy(adapter=>ConnectionKey(adapter.Id)).ToArray();

    static void Release(object? value) { if(value!=null && Marshal.IsComObject(value))Marshal.ReleaseComObject(value); }

    // Disabled connections may not appear in GetAllNetworkInterfaces. Preserve their Windows name and actions.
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
