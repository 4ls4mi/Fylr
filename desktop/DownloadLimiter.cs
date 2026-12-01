using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Fylr;

// Per-app download speed limits. Windows can only shape what an app sends, so incoming packets are held back here with the
// WinDivert network driver (an elevated helper process runs it), and when the driver cannot load, a pause-and-resume
// throttle approximates the same limit.
internal static class WinDivertNative
{
    [DllImport("WinDivert.dll", EntryPoint = "WinDivertOpen", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi, SetLastError = true)]
    public static extern IntPtr Open(string filter, int layer, short priority, ulong flags);
    [DllImport("WinDivert.dll", EntryPoint = "WinDivertRecv", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    public static extern bool Receive(IntPtr handle, byte[] packet, uint length, out uint received, byte[] address);
    [DllImport("WinDivert.dll", EntryPoint = "WinDivertSend", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    public static extern bool Send(IntPtr handle, byte[] packet, uint length, out uint sent, byte[] address);
    [DllImport("WinDivert.dll", EntryPoint = "WinDivertClose", CallingConvention = CallingConvention.Cdecl)]
    public static extern bool Close(IntPtr handle);
    [DllImport("WinDivert.dll", EntryPoint = "WinDivertShutdown", CallingConvention = CallingConvention.Cdecl)]
    public static extern bool Shutdown(IntPtr handle, int how);
}

// Runs inside the elevated helper: owns the driver handle, maps ports to processes and delays packets.
internal sealed class LimiterEngine : IDisposable
{
    sealed class Group
    {
        public double Rate;                       // bytes per second
        public double Tokens;
        public long Last = Stopwatch.GetTimestamp();
        public readonly Queue<(byte[] Packet, uint Length, byte[] Address)> Queue = new();
        public long Queued;
        public HashSet<int> Pids = [];
        public long Dropped, Delayed, Seen;
    }

    IntPtr handle;
    volatile bool running;
    readonly object gate = new();
    readonly Dictionary<int, Group> byPid = new();
    readonly List<Group> groups = [];
    volatile Dictionary<int, int> tcpPorts = new(), udpPorts = new();
    Thread? receiver, drainer, mapper;

    [DllImport("iphlpapi.dll", SetLastError = true)] static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int klass, uint reserved);
    [DllImport("iphlpapi.dll", SetLastError = true)] static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool order, int family, int klass, uint reserved);

    public int Start()
    {
        if (running) return 0;
        handle = WinDivertNative.Open("inbound and !loopback and (tcp or udp)", 0, 0, 0);
        if (handle == IntPtr.Zero || handle == new IntPtr(-1))
        {
            var code = Marshal.GetLastWin32Error();
            handle = IntPtr.Zero;
            return code == 0 ? -1 : code;
        }
        running = true;
        RefreshPorts();
        mapper = new Thread(() => { while (running) { Thread.Sleep(250); RefreshPorts(); } }) { IsBackground = true, Name = "Fylr limiter ports" };
        receiver = new Thread(ReceiveLoop) { IsBackground = true, Name = "Fylr limiter receive", Priority = ThreadPriority.AboveNormal };
        drainer = new Thread(DrainLoop) { IsBackground = true, Name = "Fylr limiter release", Priority = ThreadPriority.AboveNormal };
        mapper.Start(); receiver.Start(); drainer.Start();
        return 0;
    }

    public void Limit(double bytesPerSecond, IEnumerable<int> pids)
    {
        lock (gate)
        {
            var list = pids.ToList();
            var group = list.Select(pid => byPid.GetValueOrDefault(pid)).FirstOrDefault(existing => existing != null);
            if (group == null) { group = new Group { Tokens = bytesPerSecond / 10 }; groups.Add(group); }
            group.Rate = Math.Max(1000, bytesPerSecond);
            foreach (var old in group.Pids.Where(pid => !list.Contains(pid)).ToList()) { group.Pids.Remove(old); byPid.Remove(old); }
            foreach (var pid in list) { group.Pids.Add(pid); byPid[pid] = group; }
        }
    }

    public void Clear(int pid)
    {
        lock (gate)
        {
            if (!byPid.TryGetValue(pid, out var group)) return;
            foreach (var member in group.Pids) byPid.Remove(member);
            groups.Remove(group);
            // Held packets are released at once, so nothing is lost when a limit is removed.
            while (group.Queue.TryDequeue(out var held)) WinDivertNative.Send(handle, held.Packet, held.Length, out _, held.Address);
        }
    }

    public string Status()
    {
        lock (gate)
            return string.Join(";", groups.Select(group => $"{string.Join(",", group.Pids)}|{(long)group.Rate}|{group.Seen}|{group.Delayed}|{group.Dropped}"));
    }

    void RefreshPorts()
    {
        var tcp = new Dictionary<int, int>();
        var udp = new Dictionary<int, int>();
        foreach (var family in new[] { 2, 23 })
        {
            ReadTable(family, true, family == 2 ? 24 : 56, family == 2 ? 8 : 20, family == 2 ? 20 : 52, tcp);
            ReadTable(family, false, family == 2 ? 12 : 28, family == 2 ? 4 : 20, family == 2 ? 8 : 24, udp);
        }
        tcpPorts = tcp;
        udpPorts = udp;
    }

    static void ReadTable(int family, bool tcp, int rowSize, int portOffset, int pidOffset, Dictionary<int, int> map)
    {
        var size = 0;
        if (tcp) GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, 5, 0); else GetExtendedUdpTable(IntPtr.Zero, ref size, false, family, 1, 0);
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            var result = tcp ? GetExtendedTcpTable(buffer, ref size, false, family, 5, 0) : GetExtendedUdpTable(buffer, ref size, false, family, 1, 0);
            if (result != 0) return;
            var count = Marshal.ReadInt32(buffer);
            for (var index = 0; index < count; index++)
            {
                var row = IntPtr.Add(buffer, 4 + index * rowSize);
                var raw = Marshal.ReadInt32(row, portOffset);
                var port = ((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF);
                map[port] = Marshal.ReadInt32(row, pidOffset);
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    void ReceiveLoop()
    {
        var packet = new byte[65600];
        var address = new byte[80];
        while (running)
        {
            if (!WinDivertNative.Receive(handle, packet, (uint)packet.Length, out var length, address)) { if (!running) break; continue; }
            Group? group = null;
            var port = DestinationPort(packet, (int)length, out var isTcp);
            if (port >= 0)
            {
                var ports = isTcp ? tcpPorts : udpPorts;
                if (ports.TryGetValue(port, out var pid))
                    lock (gate) byPid.TryGetValue(pid, out group);
            }
            if (group == null)
            {
                WinDivertNative.Send(handle, packet, length, out _, address);
                continue;
            }
            lock (gate)
            {
                group.Seen += length;
                Refill(group);
                if (group.Queue.Count == 0 && group.Tokens >= length)
                {
                    group.Tokens -= length;
                }
                else
                {
                    var limit = Math.Max(group.Rate * 0.4, 96 * 1024);
                    if (group.Queued + length > limit) { group.Dropped++; continue; }
                    group.Queue.Enqueue((packet.AsSpan(0, (int)length).ToArray(), length, (byte[])address.Clone()));
                    group.Queued += length;
                    group.Delayed++;
                    continue;
                }
            }
            WinDivertNative.Send(handle, packet, length, out _, address);
        }
    }

    static void Refill(Group group)
    {
        var now = Stopwatch.GetTimestamp();
        var seconds = (now - group.Last) / (double)Stopwatch.Frequency;
        group.Last = now;
        group.Tokens = Math.Min(group.Tokens + group.Rate * seconds, Math.Max(group.Rate * 0.1, 3000));
    }

    void DrainLoop()
    {
        while (running)
        {
            Thread.Sleep(2);
            List<(byte[] Packet, uint Length, byte[] Address)>? ready = null;
            lock (gate)
                foreach (var group in groups)
                {
                    if (group.Queue.Count == 0) continue;
                    Refill(group);
                    while (group.Queue.Count > 0 && group.Tokens >= group.Queue.Peek().Length)
                    {
                        var next = group.Queue.Dequeue();
                        group.Tokens -= next.Length;
                        group.Queued -= next.Length;
                        (ready ??= []).Add(next);
                    }
                }
            if (ready != null)
                foreach (var held in ready) WinDivertNative.Send(handle, held.Packet, held.Length, out _, held.Address);
        }
    }

    static int DestinationPort(byte[] packet, int length, out bool tcp)
    {
        tcp = false;
        if (length < 20) return -1;
        int offset, protocol;
        switch (packet[0] >> 4)
        {
            case 4: offset = (packet[0] & 0xF) * 4; protocol = packet[9]; break;
            case 6: if (length < 44) return -1; offset = 40; protocol = packet[6]; break;
            default: return -1;
        }
        if (protocol is not (6 or 17) || length < offset + 4) return -1;
        tcp = protocol == 6;
        return (packet[offset + 2] << 8) | packet[offset + 3];
    }

    public void Dispose()
    {
        running = false;
        if (handle != IntPtr.Zero)
        {
            WinDivertNative.Shutdown(handle, 3);
            lock (gate)
                foreach (var group in groups)
                    while (group.Queue.TryDequeue(out var held)) WinDivertNative.Send(handle, held.Packet, held.Length, out _, held.Address);
            WinDivertNative.Close(handle);
            handle = IntPtr.Zero;
        }
    }
}

// The elevated helper process: "Fylr.exe --download-limiter <parent pid> <user sid>". It lives only as long as Fylr does.
internal static class LimiterHost
{
    public static string PipeName(int parent) => "FylrLimiter_" + parent;

    public static int Run(string[] args)
    {
        if (args.Length < 3 || !int.TryParse(args[1], out var parent)) return 2;
        Process? owner = null;
        try { owner = Process.GetProcessById(parent); }
        catch (ArgumentException) { return 3; }
        new Thread(() => { owner.WaitForExit(); Environment.Exit(0); }) { IsBackground = true }.Start();
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(args[2]), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        using var engine = new LimiterEngine();
        while (true)
        {
            using var pipe = NamedPipeServerStreamAcl.Create(PipeName(parent), PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.None, 4096, 4096, security);
            pipe.WaitForConnection();
            try
            {
                using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, true);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, true) { AutoFlush = true };
                string? line;
                while ((line = reader.ReadLine()) != null) writer.WriteLine(Handle(engine, line));
            }
            catch (IOException) { }
        }
    }

    static string Handle(LimiterEngine engine, string line)
    {
        var parts = line.Split(' ', 3);
        try
        {
            switch (parts[0])
            {
                case "start": { var code = engine.Start(); return code == 0 ? "ok" : "err " + code; }
                case "limit" when parts.Length == 3:
                    engine.Limit(double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture), parts[2].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse));
                    return "ok";
                case "clear" when parts.Length >= 2: engine.Clear(int.Parse(parts[1])); return "ok";
                case "status": return "ok " + engine.Status();
                default: return "err unknown";
            }
        }
        catch (Exception error) when (error is FormatException or ArgumentException or OverflowException) { return "err " + error.Message; }
    }
}

// The Fylr side: starts the helper (one approval prompt) and sends it commands.
internal sealed class LimiterClient : IDisposable
{
    NamedPipeClientStream? pipe;
    StreamReader? reader;
    StreamWriter? writer;
    Process? helper;
    public string? Failure { get; private set; }
    public bool Connected => pipe is { IsConnected: true };

    public async Task<bool> EnsureAsync()
    {
        if (Connected) return true;
        Failure = null;
        var parent = Environment.ProcessId;
        var exe = Environment.ProcessPath ?? "";
        if (exe.Length == 0 || !File.Exists(Path.Combine(AppContext.BaseDirectory, "WinDivert.dll")) || !File.Exists(Path.Combine(AppContext.BaseDirectory, "WinDivert64.sys")))
        { Failure = "The network driver files are missing from this Fylr installation."; return false; }
        try
        {
            var start = new ProcessStartInfo(exe, $"--download-limiter {parent} {WindowsIdentity.GetCurrent().User!.Value}") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            helper = Process.Start(start);
        }
        catch (Win32Exception error) { Failure = error.NativeErrorCode == 1223 ? "Windows approval was declined." : error.Message; return false; }
        for (var attempt = 0; attempt < 80; attempt++)
        {
            try
            {
                pipe = new NamedPipeClientStream(".", LimiterHost.PipeName(parent), PipeDirection.InOut);
                await pipe.ConnectAsync(250);
                reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, true);
                writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, true) { AutoFlush = true };
                return true;
            }
            catch (Exception error) when (error is TimeoutException or IOException)
            {
                pipe?.Dispose(); pipe = null;
                if (helper is { HasExited: true }) break;
                await Task.Delay(150);
            }
        }
        Failure = "The limiter helper did not start.";
        return false;
    }

    readonly SemaphoreSlim sync = new(1, 1);

    public async Task<string> SendAsync(string command)
    {
        await sync.WaitAsync();
        try
        {
            if (writer == null || reader == null || !Connected) return "err not connected";
            await writer.WriteLineAsync(command);
            return await reader.ReadLineAsync() ?? "err closed";
        }
        catch (IOException) { return "err closed"; }
        finally { sync.Release(); }
    }

    public void Dispose()
    {
        try { writer?.Dispose(); reader?.Dispose(); pipe?.Dispose(); } catch (IOException) { }
        try { if (helper is { HasExited: false }) helper.Kill(); } catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
    }
}

internal sealed record DownloadLimit(string GroupKey, string Name, long BytesPerSecond, string Mode, int[] Pids);

// Process-wide state of the download limits so they survive leaving and re-entering the Task Manager page.
internal static class DownloadLimits
{
    static LimiterClient? client;
    static readonly Dictionary<string, DownloadLimit> limits = new(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyCollection<DownloadLimit> All => limits.Values.ToList();
    public static DownloadLimit? For(string groupKey) => limits.GetValueOrDefault(groupKey);
    public static string? LastFailure => client?.Failure;

    // Returns null on success, or the reason the driver could not be used.
    public static async Task<string?> TryDriver(string groupKey, string name, long bytesPerSecond, int[] pids)
    {
        client ??= new LimiterClient();
        if (!await client.EnsureAsync()) return client.Failure ?? "The limiter helper did not start.";
        var started = await client.SendAsync("start");
        if (started != "ok") return started.StartsWith("err ") ? DriverMessage(started[4..]) : started;
        var result = await client.SendAsync($"limit {bytesPerSecond.ToString(System.Globalization.CultureInfo.InvariantCulture)} {string.Join(",", pids)}");
        if (result != "ok") return result;
        limits[groupKey] = new DownloadLimit(groupKey, name, bytesPerSecond, "Driver", pids);
        return null;
    }

    static string DriverMessage(string code) => code switch
    {
        "577" => "Windows blocked the network driver because it could not verify its signature.",
        "5" => "Windows did not allow the network driver to load.",
        "1275" => "Windows or security software blocked the network driver.",
        "2" => "The network driver files are missing from this Fylr installation.",
        "1058" => "The network driver is disabled in Windows.",
        _ => "The network driver could not start (code " + code + ")."
    };


    public static async Task Remove(string groupKey)
    {
        if (!limits.Remove(groupKey, out var limit)) return;
        if (limit.Mode == "Driver" && client != null && limit.Pids.Length > 0) await client.SendAsync("clear " + limit.Pids[0]);
    }

    // Helper processes of an app come and go (a browser's tabs), so the set of processes a limit covers is refreshed.
    public static async Task Sync(IReadOnlyList<TaskProcess> processes)
    {
        foreach (var limit in limits.Values.ToList())
        {
            var now = processes.Where(item => string.Equals(item.GroupKey, limit.GroupKey, StringComparison.OrdinalIgnoreCase)).Select(item => item.Pid).OrderBy(pid => pid).ToArray();
            if (now.Length == 0) { await Remove(limit.GroupKey); continue; }
            if (now.SequenceEqual(limit.Pids.OrderBy(pid => pid))) continue;
            limits[limit.GroupKey] = limit with { Pids = now };
            if (limit.Mode == "Driver" && client != null) await client.SendAsync($"limit {limit.BytesPerSecond} {string.Join(",", now)}");
        }
    }
}
