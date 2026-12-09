using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
namespace Fylr;

// What the Task Manager page shows: processes, system totals, disks, network and GPU, as read by the Rust engine.
internal sealed class TaskProcess
{
    public int Pid, ParentPid, Threads, Handles;
    public string Name = "";
    public string? Path, Description, User, Title;
    public bool HasWindow, NotResponding, Elevated, Efficient;
    public IntPtr Window;
    public uint MemoryPriority;
    public double Cpu;          // percent of the whole machine
    public long PrivateBytes;   // private working set
    public long CommitBytes;
    public double IoBytesPerSecond;
    public double? ReadBytesPerSecond, WriteBytesPerSecond;
    public double? DownloadBytesPerSecond, UploadBytesPerSecond;
    public double Gpu;          // percent
    public DateTime Started;
    public string Priority = "Normal";
    public long ReadBytes, WriteBytes;
    public bool Suspended;
    public string Group = "Background processes";
    public string GroupKey = "";
    public string? IconPath;
    public int SessionId;
    public int? IoPriority;       // 0 very low, 1 low, 2 normal, 3 high
    public long WorkingSet, PeakWorkingSet, PeakCommitBytes, VirtualBytes, PeakVirtualBytes, PageFaults, ContextSwitches;
    public TimeSpan KernelTime, UserTime;
    public bool PossibleLeak => LeakKind.Length > 0;
    public string LeakKind = "";  // "handles" (count kept climbing), "children" (child processes pile up) or "leftover" (orphaned copies)    // the file the row icon comes from (a packaged app's logo, the program, or null for kernel processes)
}

internal sealed record TaskSystem(
    double Cpu, double[] Cores, double CpuMhz, double BaseMhz, int LogicalProcessors,
    long MemoryTotal, long MemoryAvailable, long MemoryCached, long CommitUsed, long CommitLimit, long PagedPool, long NonPagedPool,
    int ProcessCount, int ThreadCount, int HandleCount, TimeSpan Uptime)
{
    internal double[] LogicalMhz { get; init; } = [];
    // Memory composition (page lists) and the battery, when there is one.
    internal long ModifiedBytes { get; init; }
    internal long StandbyBytes { get; init; }
    internal long FreeBytes { get; init; }
    internal int? BatteryPercent { get; init; }
    internal bool OnAcPower { get; init; }
    internal TimeSpan? BatteryRemaining { get; init; }
}

internal sealed record TaskDisk(string Instance, string Label, double ActivePercent, double ReadBytesPerSecond, double WriteBytesPerSecond, double ResponseMs);
internal sealed record TaskNetwork(string Id, string Name, string Kind, double SendBitsPerSecond, double ReceiveBitsPerSecond, long SpeedBits, string Address);
internal sealed record TaskGpu(string Id, double Utilization, double Engine3D, double MemoryBytes, string Name = "", long TotalMemory = 0);

internal sealed record TaskDiskHealth(int Number, string Model, string Bus, string Kind, int? Temperature, int? UsedPercent, long? PowerOnHours,
    long? BytesRead, long? BytesWritten, long? MediaErrors, long? Reallocated, string Status, string Source);

internal sealed record TaskSensors(IReadOnlyList<(string Name, double Celsius)> Zones,
    IReadOnlyList<(string Name, int? Celsius, double? Watts, int? FanPercent, int? Mhz)> NvidiaGpus,
    IReadOnlyList<(long Design, long Full, long Cycles, double? HealthPercent, long? RateMilliwatts)> Batteries);

internal enum TaskWindowAction { Activate, Restore, Minimize, Maximize, Close }
internal enum TaskProcessChange { Changed, Exited, Denied }

// Everything here is read and done by the Rust engine (fylrtm.dll, see TaskManagerNative.cs); this class turns its
// answers into the records the Task Manager page shows, keeping the API the page was written against.
internal static class TaskManagerData
{
    public static int LogicalProcessors => Environment.ProcessorCount;
    // Programs whose leak warnings the user chose to ignore (by image name).
    internal static HashSet<string> LeakIgnore = new(StringComparer.OrdinalIgnoreCase);
    static readonly object processLock = new(), systemLock = new(), diskLock = new(), gpuLock = new(), networkLock = new();

    // ---- Processes ----

    // quick: list every process now without the slow per-program lookups (publisher descriptions, account names);
    // anything already known is still filled in, and the next full sample completes the rest.
    public static List<TaskProcess> ReadProcesses(Dictionary<int, GpuShare>? gpuByProcess, bool quick = false)
    {
        JsonDocument document;
        lock (processLock) document = TaskManagerNative.Query(TaskManagerNative.Processes, quick ? 1u : 0u);
        using (document)
        {
            var result = new List<TaskProcess>(512);
            foreach (var row in document.Items("p"))
            {
                var started = row.Long("st");
                var item = new TaskProcess
                {
                    Pid = (int)row.Long("pid"), ParentPid = (int)row.Long("ppid"), Threads = (int)row.Long("th"), Handles = (int)row.Long("h"),
                    Name = row.Text("n"), Path = row.OptionalText("path"), IconPath = row.OptionalText("icon"), Description = row.OptionalText("desc"),
                    User = row.OptionalText("user"), Title = row.OptionalText("title"), Window = new IntPtr(row.Long("win")),
                    NotResponding = row.Flag("hung"), Elevated = row.Flag("elev"), Efficient = row.Flag("eff"), Suspended = row.Flag("susp"),
                    MemoryPriority = (uint)row.Long("mp"), Cpu = row.Number("cpu"), PrivateBytes = row.Long("priv"), CommitBytes = row.Long("commit"),
                    IoBytesPerSecond = row.Number("io"), ReadBytesPerSecond = row.OptionalNumber("rd"), WriteBytesPerSecond = row.OptionalNumber("wr"),
                    Priority = row.Text("prio", "Normal"), ReadBytes = row.Long("rb"), WriteBytes = row.Long("wb"),
                    Group = row.Text("grp", "Background processes"), GroupKey = row.Text("gk")
                };
                item.HasWindow = item.Window != IntPtr.Zero;
                item.SessionId = (int)row.Long("ses");
                item.IoPriority = row.OptionalNumber("iop") is { } io ? (int)io : null;
                item.WorkingSet = row.Long("ws"); item.PeakWorkingSet = row.Long("pws"); item.PeakCommitBytes = row.Long("pcm");
                item.VirtualBytes = row.Long("vm"); item.PeakVirtualBytes = row.Long("pvm"); item.PageFaults = row.Long("pf");
                item.ContextSwitches = row.Long("cs");
                item.KernelTime = TimeSpan.FromTicks(row.Long("kt")); item.UserTime = TimeSpan.FromTicks(row.Long("ut"));
                item.LeakKind = LeakIgnore.Contains(row.Text("n")) ? "" : row.Text("leak");
                if (started > 0)
                    try { item.Started = DateTime.FromFileTimeUtc(started).ToLocalTime(); } catch (ArgumentOutOfRangeException) { }
                if (gpuByProcess != null && gpuByProcess.TryGetValue(item.Pid, out var gpu)) item.Gpu = gpu.Utilization;
                result.Add(item);
            }
            return result;
        }
    }

    // ---- Process actions ----

    internal static long StartIdentity(TaskProcess item) => item.Started == default ? 0 : item.Started.ToFileTimeUtc();

    static uint PriorityLevel(string priority) => priority switch
    {
        "Low" => 0, "Below normal" => 1, "Above normal" => 3, "High" => 4, "Realtime" => 5, _ => 2
    };

    // A known process identity is required, so a reused PID is never changed by mistake. When Windows denies the
    // change and Fylr's background service is installed, the service (which runs as SYSTEM) is asked instead.
    static TaskProcessChange Current(TaskProcess item, Func<uint, long, int> change, string? serviceVerb = null, params object[] serviceArguments)
    {
        var started = StartIdentity(item);
        if (item.Pid <= 4 || started <= 0) return TaskProcessChange.Denied;
        var result = TaskManagerNative.Change(change((uint)item.Pid, started));
        if (result == TaskProcessChange.Denied && serviceVerb != null && TaskManagerService.Change(serviceVerb, item.Pid, started, serviceArguments) is { } viaService)
            return viaService;
        return result;
    }

    internal static TaskProcessChange EndCurrentProcess(int pid, long created)
    {
        if (pid <= 4 || created <= 0) return TaskProcessChange.Denied;
        var result = TaskManagerNative.Change(TaskManagerNative.fylrtm_end((uint)pid, created));
        return result == TaskProcessChange.Denied && TaskManagerService.Change("end", pid, created) is { } viaService ? viaService : result;
    }

    internal static TaskProcessChange EndCurrentTree(TaskProcess item) => Current(item, TaskManagerNative.fylrtm_end_tree, "end-tree");

    internal static bool SetCurrentPriority(TaskProcess item, string priority) =>
        Current(item, (pid, started) => TaskManagerNative.fylrtm_set_priority(pid, started, PriorityLevel(priority)), "priority", PriorityLevel(priority)) == TaskProcessChange.Changed;

    internal static bool SetCurrentEfficiency(TaskProcess item, bool on, bool changePriority = true) =>
        Current(item, (pid, started) => TaskManagerNative.fylrtm_set_efficiency(pid, started, on ? 1 : 0, changePriority ? 1 : 0), "efficiency", on ? 1 : 0) == TaskProcessChange.Changed;

    internal static bool SuspendCurrent(TaskProcess item, bool suspend) =>
        Current(item, (pid, started) => TaskManagerNative.fylrtm_suspend(pid, started, suspend ? 1 : 0), "suspend", suspend ? 1 : 0) == TaskProcessChange.Changed;

    internal static bool SetCurrentMemoryPriority(TaskProcess item, uint priority) => priority is >= 1 and <= 5 &&
        Current(item, (pid, started) => TaskManagerNative.fylrtm_set_memory_priority(pid, started, priority), "memory-priority", priority) == TaskProcessChange.Changed;

    internal static readonly string[] IoPriorities = ["Very low", "Low", "Normal"];

    internal static bool SetCurrentIoPriority(TaskProcess item, int level) => level is >= 0 and <= 2 &&
        Current(item, (pid, started) => TaskManagerNative.fylrtm_set_io_priority(pid, started, (uint)level), "io-priority", level) == TaskProcessChange.Changed;

    // Ends the desktop shell and starts it again.
    internal static bool RestartExplorer() => TaskManagerNative.fylrtm_restart_explorer() == 0;

    // The Explorer process that is the desktop shell (ending it would leave no taskbar), as opposed to folder windows.
    internal static bool IsShellExplorer(TaskProcess item) => item.Pid > 4 && item.Pid == (int)TaskManagerNative.fylrtm_shell_pid();

    internal static int WindowProcessAtCursor() => (int)TaskManagerNative.fylrtm_window_at_cursor();

    internal static bool ChangeWindow(TaskProcess item, TaskWindowAction action) =>
        item.Window != IntPtr.Zero && Current(item, (pid, started) => TaskManagerNative.fylrtm_window(pid, started, item.Window, (uint)action)) == TaskProcessChange.Changed;

    internal static int EndApprovedProcesses(string[] args)
    {
        if (args.Length < 3 || args.Length % 2 == 0) return 2;
        var targets = new List<(int Pid, long Started)>();
        for (var index = 1; index < args.Length; index += 2)
        {
            if (!int.TryParse(args[index], out var pid) || pid <= 4 ||
                !long.TryParse(args[index + 1], out var started) || started <= 0) return 2;
            targets.Add((pid, started));
        }
        return targets.Count(target => EndCurrentProcess(target.Pid, target.Started) == TaskProcessChange.Denied) > 0 ? 1 : 0;
    }

    public static (ulong Process, ulong System)? ReadAffinity(int pid) =>
        TaskManagerNative.fylrtm_get_affinity((uint)pid, out var process, out var system) != 0 ? (process, system) : null;

    public static bool SetAffinity(int pid, ulong mask) => TaskManagerNative.fylrtm_set_affinity((uint)pid, 0, mask) == 0;

    // Efficiency mode by PID alone (no identity check): lowest priority and EcoQoS, the way Windows' own Task Manager does it.
    public static bool SetEfficiency(int pid, bool on) => TaskManagerNative.fylrtm_set_efficiency((uint)pid, 0, on ? 1 : 0, 1) == 0;

    public static bool WriteDump(int pid, string file) => TaskManagerNative.fylrtm_dump((uint)pid, file) != 0;

    // ---- System totals ----

    public static TaskSystem ReadSystem()
    {
        JsonDocument document;
        lock (systemLock) document = TaskManagerNative.Query(TaskManagerNative.System);
        using (document)
        {
            var s = document.RootElement.TryGetProperty("s", out var value) ? value : default;
            if (s.ValueKind != JsonValueKind.Object)
                return new TaskSystem(0, new double[LogicalProcessors], 0, 0, LogicalProcessors, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, TimeSpan.Zero);
            static double[] Numbers(JsonElement s, string name) =>
                s.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().Select(item => item.GetDouble()).ToArray() : [];
            return new TaskSystem(s.Number("cpu"), Numbers(s, "cores"), s.Number("cur"), s.Number("base"), (int)s.Long("lp"),
                s.Long("mt"), s.Long("ma"), s.Long("mc"), s.Long("cu"), s.Long("cl"), s.Long("pp"), s.Long("np"),
                (int)s.Long("pc"), (int)s.Long("tc"), (int)s.Long("hc"), TimeSpan.FromMilliseconds(s.Long("up")))
            {
                LogicalMhz = Numbers(s, "mhz"), ModifiedBytes = (long)s.Number("mod"), StandbyBytes = (long)s.Number("sb"), FreeBytes = (long)s.Number("fr"),
                BatteryPercent = s.OptionalNumber("bat") is { } battery ? (int)battery : null, OnAcPower = s.Flag("ac"),
                BatteryRemaining = s.OptionalNumber("batl") is { } seconds ? TimeSpan.FromSeconds(seconds) : null
            };
        }
    }

    // ---- Disks, GPU ----

    public sealed record GpuShare(double Utilization);
    public sealed record DxgiAdapter(string Key, string Name, long DedicatedBytes);

    public static List<TaskDisk> ReadDisks()
    {
        JsonDocument document;
        lock (diskLock) document = TaskManagerNative.Query(TaskManagerNative.Disks);
        using (document)
            return document.Items("d").Select(disk => new TaskDisk(disk.Text("i"), disk.Text("l"), disk.Number("a"), disk.Number("r"), disk.Number("w"), disk.Number("ms"))).ToList();
    }

    static List<DxgiAdapter>? adapters;

    // Real graphics adapters (DXGI), so software and remote adapters do not show up as extra GPUs.
    public static List<DxgiAdapter> ReadAdapters()
    {
        if (adapters != null) return adapters;
        JsonDocument document;
        lock (gpuLock) document = TaskManagerNative.Query(TaskManagerNative.Adapters);
        using (document)
            return adapters = document.Items("a").Select(card => new DxgiAdapter(card.Text("k"), card.Text("n"), card.Long("m"))).ToList();
    }

    public static (List<TaskGpu> Adapters, Dictionary<int, GpuShare> ByProcess) ReadGpu()
    {
        JsonDocument document;
        lock (gpuLock) document = TaskManagerNative.Query(TaskManagerNative.Gpu);
        using (document)
        {
            var cards = document.Items("g").Select(card => new TaskGpu(card.Text("id"), card.Number("u"), card.Number("e3"), card.Number("m"), card.Text("n"), card.Long("tm"))).ToList();
            // Neural processors (NPUs) show as their own accelerator tiles.
            cards.AddRange(document.Items("npu").Select(npu => new TaskGpu("NPU" + npu.Text("id"), npu.Number("u"), npu.Number("u"), 0, "NPU · " + npu.Text("n"), 0)));
            var byProcess = new Dictionary<int, GpuShare>();
            foreach (var pair in document.Items("gp"))
                if (pair.GetArrayLength() == 2) byProcess[pair[0].GetInt32()] = new GpuShare(pair[1].GetDouble());
            return (cards, byProcess);
        }
    }

    // ---- Disk health and sensors ----

    static List<TaskDiskHealth> diskHealth = [];
    static DateTime diskHealthAt;

    // Drive health from the engine (NVMe health log, drive temperature). ATA SMART needs administrator rights, so for
    // drives the engine cannot read directly the background service is asked when installed. Refreshed every minute.
    public static List<TaskDiskHealth> ReadDiskHealth()
    {
        if ((DateTime.UtcNow - diskHealthAt).TotalSeconds < 60) return diskHealth;
        diskHealthAt = DateTime.UtcNow;
        List<TaskDiskHealth> Parse(JsonDocument document) => document.Items("dh").Select(drive => new TaskDiskHealth((int)drive.Long("n"), drive.Text("model"), drive.Text("bus"),
            drive.Text("kind"), Optional(drive, "t"), Optional(drive, "used"), OptionalLong(drive, "hours"), OptionalLong(drive, "read"), OptionalLong(drive, "written"),
            OptionalLong(drive, "media"), OptionalLong(drive, "realloc"), drive.Text("health", "Unknown"), drive.Text("src"))).ToList();
        List<TaskDiskHealth> list;
        using (var document = TaskManagerNative.Query(TaskManagerNative.DiskHealth)) list = Parse(document);
        if (list.Any(drive => drive.Source is "" or "temperature") && TaskManagerService.Available && TaskManagerService.Send("disk-health") is { Code: 0, Payload.Length: > 0 } answer)
        {
            try
            {
                using var document = JsonDocument.Parse(answer.Payload);
                var elevated = Parse(document).ToDictionary(drive => drive.Number);
                list = list.Select(drive => drive.Source is "" or "temperature" && elevated.TryGetValue(drive.Number, out var better) ? better : drive).ToList();
            }
            catch (JsonException) { }
        }
        return diskHealth = list;
    }

    static int? Optional(JsonElement item, string name) => item.OptionalNumber(name) is { } value ? (int)value : null;
    static long? OptionalLong(JsonElement item, string name) => item.TryGetProperty(name, out var value) && value.TryGetInt64(out var number) ? number : null;

    // The Performance disk instance "1 C: E:" is PhysicalDrive1.
    public static TaskDiskHealth? DiskHealthFor(string instance) =>
        int.TryParse(instance.Split(' ')[0], out var number) ? ReadDiskHealth().FirstOrDefault(drive => drive.Number == number) : null;

    public static TaskSensors ReadSensors()
    {
        using var document = TaskManagerNative.Query(TaskManagerNative.Sensors);
        return new TaskSensors(
            document.Items("zones").Select(zone => (zone.Text("n"), zone.Number("c"))).ToList(),
            document.Items("nv").Select(gpu => (gpu.Text("n"), Optional(gpu, "c"), gpu.OptionalNumber("w"), Optional(gpu, "fan"), Optional(gpu, "mhz"))).ToList(),
            document.Items("bat").Select(battery => (battery.Long("design"), battery.Long("full"), battery.Long("cycles"), battery.OptionalNumber("health"), OptionalLong(battery, "rate"))).ToList());
    }

    // ---- Network adapters ----

    public static List<TaskNetwork> ReadNetwork(bool includeVirtual = false)
    {
        JsonDocument document;
        lock (networkLock) document = TaskManagerNative.Query(TaskManagerNative.Network, includeVirtual ? 1u : 0u);
        using (document)
            return document.Items("n").Select(nic => new TaskNetwork(nic.Text("id"), nic.Text("n"), nic.Text("k", "Ethernet"), nic.Number("s"), nic.Number("r"), nic.Long("sp"), nic.Text("a"))).ToList();
    }
}
