using System;
using System.Buffers;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Fylr;

// The Task Manager's engine is the Rust library fylrtm.dll (taskmgr/ in the repository). It reads everything from
// Windows and performs every process action; this file is only the bridge. Data comes back as compact JSON per area.
internal static class TaskManagerNative
{
    const string Library = "fylrtm";

    internal const uint Processes = 1, System = 2, Disks = 3, Gpu = 4, Network = 5, Connections = 6, Services = 7, Sessions = 8, Startup = 9, Adapters = 10, Vitals = 11, DiskHealth = 12, Sensors = 13;

    [DllImport(Library)] static extern IntPtr fylrtm_open();
    [DllImport(Library)] static extern int fylrtm_query(IntPtr engine, uint section, uint flags, [Out] byte[] buffer, int capacity);
    [DllImport(Library)] static extern int fylrtm_last([Out] byte[] buffer, int capacity);

    [DllImport(Library)] internal static extern int fylrtm_end(uint pid, long created);
    [DllImport(Library)] internal static extern int fylrtm_end_tree(uint pid, long created);
    [DllImport(Library)] internal static extern int fylrtm_set_priority(uint pid, long created, uint level);
    [DllImport(Library)] internal static extern int fylrtm_set_efficiency(uint pid, long created, int on, int changePriority);
    [DllImport(Library)] internal static extern int fylrtm_set_memory_priority(uint pid, long created, uint priority);
    [DllImport(Library)] internal static extern int fylrtm_suspend(uint pid, long created, int suspend);
    [DllImport(Library)] internal static extern int fylrtm_get_affinity(uint pid, out ulong process, out ulong system);
    [DllImport(Library)] internal static extern int fylrtm_set_affinity(uint pid, long created, ulong mask);
    [DllImport(Library)] internal static extern int fylrtm_window(uint pid, long created, IntPtr window, uint action);
    [DllImport(Library)] internal static extern uint fylrtm_window_at_cursor();
    [DllImport(Library, CharSet = CharSet.Unicode)] internal static extern int fylrtm_dump(uint pid, string path);
    [DllImport(Library, CharSet = CharSet.Unicode)] internal static extern int fylrtm_service(string name, int start);

    [DllImport(Library)] internal static extern int fylrtm_set_io_priority(uint pid, long created, uint level);
    [DllImport(Library)] internal static extern int fylrtm_restart_explorer();
    [DllImport(Library)] internal static extern uint fylrtm_shell_pid();
    [DllImport(Library)] static extern int fylrtm_details(uint pid, [Out] byte[] buffer, int capacity);
    [DllImport(Library)] internal static extern int fylrtm_close_tcp(uint localAddress, ushort localPort, uint remoteAddress, ushort remotePort);
    [DllImport(Library)] internal static extern int fylrtm_session(uint id, uint action);
    [DllImport(Library)] static extern double fylrtm_cpu(IntPtr engine);

    [DllImport(Library)] internal static extern int fylrtm_debug(uint pid);
    [DllImport(Library)] static extern int fylrtm_debugger([Out] byte[] buffer, int capacity);
    [DllImport(Library, CharSet = CharSet.Unicode)] internal static extern int fylrtm_run_unelevated(string command);
    [DllImport(Library)] internal static extern int fylrtm_is_elevated();

    [DllImport(Library, CharSet = CharSet.Unicode)] internal static extern int fylrtm_store_startup(string task, int enabled);

    [DllImport(Library)] internal static extern IntPtr fylrtm_net_start();
    [DllImport(Library)] internal static extern void fylrtm_net_stop(IntPtr network);
    [DllImport(Library)] internal static extern int fylrtm_net_sample(IntPtr network, uint[] pids, long[] created, int count, [Out] double[] down, [Out] double[] up);
    [DllImport(Library)] internal static extern int fylrtm_net_capture(IntPtr network, [Out] NetRate[] rows, int capacity, out int written);
    [DllImport(Library)] internal static extern int fylrtm_net_classify(in Guid provider, ushort id, byte version, out int download);

    [StructLayout(LayoutKind.Sequential)]
    internal struct NetRate { public int Pid; public long Created; public double Down, Up; }

    static readonly Lazy<IntPtr> engine = new(fylrtm_open);

    // Samples one area. The engine keeps its own rate state per area, so each area should be read by one caller at a time.
    internal static JsonDocument Query(uint section, uint flags = 0)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(256 * 1024);
        try
        {
            int length;
            length = fylrtm_query(engine.Value, section, flags, buffer, buffer.Length);
            if (length < 0)
            {
                ArrayPool<byte>.Shared.Return(buffer);
                buffer = ArrayPool<byte>.Shared.Rent(-length);
                length = fylrtm_last(buffer, buffer.Length);
                if (length < 0) length = 0;
            }
            return JsonDocument.Parse(buffer.AsMemory(0, length).ToArray());
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    // Command line and architecture of one process, read on demand.
    internal static (string? CommandLine, string? Architecture) Details(int pid)
    {
        var buffer = new byte[64 * 1024];
        var length = fylrtm_details((uint)pid, buffer, buffer.Length);
        if (length < 0) { buffer = new byte[-length]; length = fylrtm_last(buffer, buffer.Length); }
        if (length <= 0) return (null, null);
        using var document = JsonDocument.Parse(buffer.AsMemory(0, length));
        return (document.RootElement.OptionalText("cmd"), document.RootElement.OptionalText("arch"));
    }

    // The just-in-time debugger Windows has registered (AeDebug), or null.
    internal static string? Debugger()
    {
        var buffer = new byte[4096];
        var length = fylrtm_debugger(buffer, buffer.Length);
        return length > 0 ? global::System.Text.Encoding.UTF8.GetString(buffer, 0, length) : null;
    }

    // Whole-machine CPU percent from the engine's separate meter sampler (tray icon).
    internal static double Cpu() => fylrtm_cpu(engine.Value);

    internal static string Text(this JsonElement item, string name, string fallback = "") =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? fallback : fallback;
    internal static string? OptionalText(this JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    internal static double Number(this JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : 0;
    internal static double? OptionalNumber(this JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;
    internal static long Long(this JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : 0;
    internal static bool Flag(this JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
    internal static System.Collections.Generic.IEnumerable<JsonElement> Items(this JsonDocument document, string name) =>
        document.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];

    internal static TaskProcessChange Change(int code) => code switch { 0 => TaskProcessChange.Changed, 1 => TaskProcessChange.Exited, _ => TaskProcessChange.Denied };
}
