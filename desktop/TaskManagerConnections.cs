using System;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Fylr;

internal static class TaskManagerConnections
{
    internal static bool TryEndpoints(NetConnection connection, out IPEndPoint? local, out IPEndPoint? remote)
    {
        local = remote = null;
        return connection.Protocol == "TCP" && connection.State == "Established" && connection.Pid > 0
            && IPEndPoint.TryParse(connection.Local, out local) && IPEndPoint.TryParse(connection.Remote, out remote)
            && local.AddressFamily == AddressFamily.InterNetwork && remote.AddressFamily == AddressFamily.InterNetwork
            && local.Port != 0 && remote.Port != 0;
    }

    internal static string CloseScript(NetConnection connection)
    {
        if (!TryEndpoints(connection, out var local, out var remote)) throw new ArgumentException("Choose an established IPv4 connection.");
        // The interpolation contains only IPv4 literals, unsigned Windows address values and numeric PID/ports.
        // Recheck the exact endpoints and their owner after administrator approval.
        var from = local!;
        var to = remote!;
        return FormattableString.Invariant($$"""
            $current = Get-NetTCPConnection -LocalAddress '{{from.Address}}' -LocalPort {{from.Port}} -RemoteAddress '{{to.Address}}' -RemotePort {{to.Port}} -State Established -ErrorAction SilentlyContinue |
                Where-Object OwningProcess -eq {{connection.Pid}}
            if ($null -eq $current) { exit 20 }
            Add-Type -TypeDefinition @'
            using System.Runtime.InteropServices;
            public static class FylrCloseTcp {
                [StructLayout(LayoutKind.Sequential)] public struct Row {
                    public uint State, LocalAddress, LocalPort, RemoteAddress, RemotePort;
                }
                [DllImport("iphlpapi.dll")] public static extern uint SetTcpEntry(ref Row row);
            }
            '@
            $row = New-Object 'FylrCloseTcp+Row'
            $row.State = 12
            $row.LocalAddress = {{BitConverter.ToUInt32(from.Address.GetAddressBytes())}}
            $row.LocalPort = {{BinaryPrimitives.ReverseEndianness((ushort)from.Port)}}
            $row.RemoteAddress = {{BitConverter.ToUInt32(to.Address.GetAddressBytes())}}
            $row.RemotePort = {{BinaryPrimitives.ReverseEndianness((ushort)to.Port)}}
            if ([FylrCloseTcp]::SetTcpEntry([ref]$row) -ne 0) { exit 21 }
            """);
    }
}

sealed partial class FylrWindow
{
    sealed partial class TaskManagerPage
    {
        TmTable? connectionsTable;

        FrameworkElement BuildConnectionsTab()
        {
            connectionsTable = NewTable();
            connectionsTable.Columns.AddRange(
            [
                new TmColumn { Header = "Process", Width = 0, Sort = row => row.Sorts[0] },
                new TmColumn { Header = "PID", Width = 76, Right = true, Sort = row => row.Sorts[1] },
                new TmColumn { Header = "Protocol", Width = 90, Sort = row => row.Sorts[2] },
                new TmColumn { Header = "Local endpoint", Width = 195, Sort = row => row.Sorts[3] },
                new TmColumn { Header = "Remote endpoint", Width = 195, Sort = row => row.Sorts[4] },
                new TmColumn { Header = "State", Width = 108, Sort = row => row.Sorts[5] }
            ]);
            connectionsTable.SortColumn = 0;
            connectionsTable.SortChanged = RefreshConnections;
            connectionsTable.BuildHeader();
            connectionsTable.MenuFor = row =>
            {
                if (row.Tag is not NetConnection entry) return null;
                var menu = w.AcrylicMenu();
                var closable = TaskManagerConnections.TryEndpoints(entry, out _, out _);
                menu.Items.Add(IconRow(
                    new MenuIcon(closable ? "Close connection" : "Windows supports closing established IPv4 TCP connections", "\uE711", "#FFA5B8", () => _ = CloseConnection(entry), closable),
                    new MenuIcon("Go to process details", "\uE8FD", "#9BBCFF", () => GoTo("Details", "d:" + entry.Pid), entry.Pid > 0),
                    new MenuIcon("Copy endpoints", "\uE8C8", "#9BBCFF", () => w.CopyText(entry.Local + " → " + entry.Remote))));
                menu.Items.Add(new Separator());
                menu.Items.Add(MenuAction("Copy local address", () => w.CopyText(entry.Local)));
                if (entry.Remote != "*") menu.Items.Add(MenuAction("Copy remote address", () => w.CopyText(entry.Remote)));
                if (procs.FirstOrDefault(item => item.Pid == entry.Pid && item.Pid > 4) is { } owner)
                    menu.Items.Add(MenuAction("End " + ProcessLabel(owner), () => EndTask([owner], tree: false), null, "\uE74D"));
                return menu;
            };
            return connectionsTable.BuildHorizontalScroller();
        }

        void RefreshConnections()
        {
            if (connectionsTable == null) return;
            var column = connectionsTable.SortColumn;
            var query = search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var processes = procs.ToDictionary(item => item.Pid);
            var rows = conns.Where(item => (connectionProtocol == "All" || item.Protocol.StartsWith(connectionProtocol, StringComparison.Ordinal)) &&
                (connectionState == "All" || item.State == connectionState) && !(connectionHideSystem && item.Pid <= 4)).Select(item =>
            {
                processes.TryGetValue(item.Pid, out var app);
                var name = app == null ? "PID " + item.Pid : ProcessLabel(app);
                return new TmRow
                {
                    Key = $"net:{item.Pid}:{item.Protocol}:{item.Local}:{item.Remote}", Tag = item, IconPath = app == null ? TaskIcons.SystemKey : TaskIcons.For(app),
                    Cells = [name, item.Pid.ToString(), item.Protocol, item.Local, item.Remote, item.State],
                    Sorts = [name, item.Pid, item.Protocol, item.Local, item.Remote, item.State]
                };
            }).DistinctBy(row => row.Key).Where(row => query.All(token => row.Cells.Any(cell => cell.Contains(token, StringComparison.OrdinalIgnoreCase))));
            var comparer = System.Collections.Generic.Comparer<IComparable>.Create(Compare);
            var ordered = connectionsTable.SortDescending ? rows.OrderByDescending(row => row.Sorts[column] ?? "", comparer)
                : rows.OrderBy(row => row.Sorts[column] ?? "", comparer);
            connectionsTable.SetRows(ordered.ThenBy(row => row.Key, StringComparer.Ordinal).ToList());
        }

        async Task CloseConnection(NetConnection connection)
        {
            if (!TaskManagerConnections.TryEndpoints(connection, out _, out _) ||
                !w.ConfirmAction("Close network connection", $"Close the connection from {connection.Local} to {connection.Remote}?",
                    "This may interrupt the app’s current transfer. Windows may ask for administrator approval.", "Close connection", "\uE711", destructive: true)) return;
            // The engine closes it directly when Fylr already runs elevated; otherwise an approved elevated script does.
            if (TaskManagerConnections.TryEndpoints(connection, out var from, out var to) &&
                TaskManagerNative.fylrtm_close_tcp(System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(from!.Address.GetAddressBytes()), (ushort)from.Port,
                    System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(to!.Address.GetAddressBytes()), (ushort)to.Port) == 0)
            {
                w.Notify("Connection closed.");
                Tick();
                return;
            }
            if (TaskManagerService.Available && from != null && to != null && TaskManagerService.Send("close-tcp",
                    System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(from.Address.GetAddressBytes()), from.Port,
                    System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(to.Address.GetAddressBytes()), to.Port).Code == 0)
            {
                w.Notify("Connection closed.");
                Tick();
                return;
            }
            try
            {
                var result = await RunNetworkPowerShell(TaskManagerConnections.CloseScript(connection));
                w.Notify(result switch { 0 => "Connection closed.", 20 => "This connection is no longer open.", _ => "Windows could not close this connection." });
                if (result == 0) Tick();
            }
            catch (Win32Exception error) when (error.NativeErrorCode == 1223) { w.Notify("Closing the connection was canceled."); }
            catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error))
            { w.Notify("Windows could not close this connection. " + error.Message); }
        }
    }
}
