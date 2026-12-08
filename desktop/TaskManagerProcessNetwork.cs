using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace Fylr;

internal enum ProcessNetworkStatus { Waiting, Ready, Denied, Unavailable, LostSamples }

internal readonly record struct ProcessNetworkRate(int Pid, long Started, double Download, double Upload);
internal sealed record ProcessNetworkSnapshot(ProcessNetworkStatus Status, ProcessNetworkRate[] Rates);

// A real-time Windows trace. No capture files, endpoint logging, privilege changes or drivers.
internal sealed class TaskManagerProcessNetwork : IDisposable
{
    static readonly Guid KernelNetworkProvider = new("7dd42a49-5329-4832-8dfd-43d979153a88");
    const uint RealTimeMode = 0x100;
    const ulong NetworkKeywords = 0x10 | 0x20; // IPv4 and IPv6 in Microsoft-Windows-Kernel-Network.
    const uint ProcessRealTime = 0x100, ProcessEventRecord = 0x10000000;
    const uint TraceQuery = 0, TraceStop = 1, AccessDenied = 5;
    const ulong InvalidTrace = ulong.MaxValue;
    readonly object native = new();
    readonly ProcessNetworkIntervals intervals = new();
    readonly RecordCallback callback;
    readonly string name;
    ulong session, consumer;
    bool disposed;
    ProcessNetworkStatus status = ProcessNetworkStatus.Waiting;

    internal TaskManagerProcessNetwork()
    {
        using var process = Process.GetCurrentProcess();
        name = $"Fylr.ProcessNetwork.{process.Id}.{Guid.NewGuid():N}";
        callback = OnRecord;
        AppDomain.CurrentDomain.ProcessExit += OnExit;
        new Thread(Run) { IsBackground = true, Name = "Fylr network telemetry" }.Start();
    }

    void Run()
    {
        IntPtr loggerName = IntPtr.Zero;
        try
        {
            ulong trace;
            lock (native)
            {
                if (disposed) return;
                var properties = AllocateProperties();
                try
                {
                    var error = StartTrace(out var started, name, properties);
                    if (error != 0)
                    {
                        status = error == AccessDenied ? ProcessNetworkStatus.Denied : ProcessNetworkStatus.Unavailable;
                        return;
                    }
                    session = started;
                    error = EnableTraceEx2(session, KernelNetworkProvider, 1, 0, NetworkKeywords, 0, 0, IntPtr.Zero);
                    if (error != 0)
                    {
                        status = error == AccessDenied ? ProcessNetworkStatus.Denied : ProcessNetworkStatus.Unavailable;
                        return;
                    }
                }
                finally { Marshal.FreeHGlobal(properties); }

                loggerName = Marshal.StringToHGlobalUni(name);
                var settings = new TraceLogfile
                {
                    LoggerName = loggerName, ProcessMode = ProcessRealTime | ProcessEventRecord,
                    EventRecordCallback = Marshal.GetFunctionPointerForDelegate(callback)
                };
                trace = OpenTrace(ref settings);
                if (trace == InvalidTrace)
                {
                    status = Marshal.GetLastWin32Error() == AccessDenied ? ProcessNetworkStatus.Denied : ProcessNetworkStatus.Unavailable;
                    return;
                }
                consumer = trace;
                status = ProcessNetworkStatus.Ready;
            }
            _ = ProcessTrace(in trace, 1, IntPtr.Zero, IntPtr.Zero);
        }
        catch (Exception error) when (error is EntryPointNotFoundException or DllNotFoundException) { }
        finally
        {
            lock (native)
            {
                if (status != ProcessNetworkStatus.Denied) status = ProcessNetworkStatus.Unavailable;
                CloseHandles();
            }
            Marshal.FreeHGlobal(loggerName);
        }
    }

    internal ProcessNetworkStatus Read(IReadOnlyList<TaskProcess> processes)
    {
        lock (native)
        {
            if (status != ProcessNetworkStatus.Ready) return status;
            var properties = AllocateProperties();
            try
            {
                var error = ControlTrace(session, null, properties, TraceQuery);
                if (error != 0) return error == AccessDenied ? ProcessNetworkStatus.Denied : ProcessNetworkStatus.Unavailable;
                var trace = Marshal.PtrToStructure<TraceProperties>(properties);
                return intervals.Sample(processes, Stopwatch.GetTimestamp(), trace.EventsLost, trace.RealTimeBuffersLost);
            }
            finally { Marshal.FreeHGlobal(properties); }
        }
    }

    internal ProcessNetworkSnapshot Capture()
    {
        lock (native)
        {
            if (status != ProcessNetworkStatus.Ready) return new ProcessNetworkSnapshot(status, []);
        }

        Process[] running;
        try { running = Process.GetProcesses(); }
        catch (Win32Exception) { return new ProcessNetworkSnapshot(ProcessNetworkStatus.Unavailable, []); }

        var processes = new List<TaskProcess>(running.Length);
        foreach (var process in running)
        {
            using (process)
            {
                try
                {
                    if (process.Id > 0)
                        processes.Add(new TaskProcess { Pid = process.Id, Started = process.StartTime });
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException)
                {
                    // Processes can exit during enumeration, or forbid querying their creation time.
                }
            }
        }

        var sampleStatus = Read(processes);
        if (sampleStatus != ProcessNetworkStatus.Ready) return new ProcessNetworkSnapshot(sampleStatus, []);

        var rates = new List<ProcessNetworkRate>(processes.Count);
        foreach (var process in processes)
        {
            if (process.DownloadBytesPerSecond is double download && process.UploadBytesPerSecond is double upload)
                rates.Add(new ProcessNetworkRate(process.Pid, TaskManagerData.StartIdentity(process), download, upload));
        }
        return new ProcessNetworkSnapshot(sampleStatus, rates.ToArray());
    }

    void OnRecord(in EventRecord record)
    {
        var header = record.Header;
        if (!TryDirection(header.Provider, header.Descriptor.Id, header.Descriptor.Version, out var download)) return;
        // The provider manifest puts PID and size first on these events. The header PID can belong to a worker thread.
        if (record.UserData == IntPtr.Zero || record.UserDataLength < 8) return;
        var pid = Marshal.ReadInt32(record.UserData);
        var size = Marshal.ReadInt32(record.UserData, sizeof(int));
        if (pid > 0 && size > 0) intervals.Record(pid, header.Timestamp, size, download);
    }

    internal static bool TryDirection(Guid provider, ushort eventId, byte version, out bool download)
    {
        download = eventId is 11 or 27 or 43 or 59;
        return provider == KernelNetworkProvider && version == 0 && (download || eventId is 10 or 26 or 42 or 58);
    }

    void CloseHandles()
    {
        if (consumer != 0)
        {
            _ = CloseTrace(consumer);
            consumer = 0;
        }
        if (session == 0) return;
        var properties = AllocateProperties();
        try { _ = ControlTrace(session, null, properties, TraceStop); }
        finally
        {
            Marshal.FreeHGlobal(properties);
            session = 0;
        }
    }

    void OnExit(object? sender, EventArgs args) => Dispose();

    public void Dispose()
    {
        AppDomain.CurrentDomain.ProcessExit -= OnExit;
        lock (native)
        {
            if (disposed) return;
            disposed = true;
            status = ProcessNetworkStatus.Unavailable;
            CloseHandles();
        }
    }

    IntPtr AllocateProperties()
    {
        var size = Marshal.SizeOf<TraceProperties>();
        var length = size + (name.Length + 1) * sizeof(char);
        var pointer = Marshal.AllocHGlobal(length);
        Marshal.StructureToPtr(new TraceProperties
        {
            Wnode = new TraceWnode { BufferSize = (uint)length, ClientContext = 1, Flags = 0x00020000 },
            BufferSize = 64, FlushTimer = 1, LogFileMode = RealTimeMode, LoggerNameOffset = (uint)size
        }, pointer, false);
        return pointer;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct TraceWnode
    {
        public uint BufferSize, ProviderId;
        public ulong HistoricalContext;
        public long Timestamp;
        public Guid Guid;
        public uint ClientContext, Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct TraceProperties
    {
        public TraceWnode Wnode;
        public uint BufferSize, MinBuffers, MaxBuffers, MaxFileSize, LogFileMode, FlushTimer, EnableFlags;
        public int AgeLimit;
        public uint BufferCount, FreeBuffers, EventsLost, BuffersWritten, LogBuffersLost, RealTimeBuffersLost;
        public IntPtr LoggerThread;
        public uint LogFileNameOffset, LoggerNameOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct EventDescriptor
    {
        public ushort Id;
        public byte Version, Channel, Level, Opcode;
        public ushort Task;
        public ulong Keyword;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct EventHeader
    {
        public ushort Size, Type, Flags, EventProperty;
        public uint ThreadId, ProcessId;
        public long Timestamp;
        public Guid Provider;
        public EventDescriptor Descriptor;
        public ulong ProcessorTime;
        public Guid Activity;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct EventRecord
    {
        public EventHeader Header;
        public uint BufferContext;
        public ushort ExtendedDataCount, UserDataLength;
        public IntPtr ExtendedData, UserData, UserContext;
    }

    // OpenTrace writes these reserved/output fields even though the consumer only supplies the session and callback.
    [StructLayout(LayoutKind.Sequential)]
    struct ClassicEvent
    {
        public ulong HeaderFields, ThreadAndProcess, Timestamp;
        public Guid EventGuid;
        public ulong ProcessorTime;
        public uint Instance, ParentInstance;
        public Guid ParentGuid;
        public IntPtr MofData;
        public uint MofLength, ClientContext;
    }

    [StructLayout(LayoutKind.Sequential, Size = 172)]
    struct TimeZoneInformation { public int Bias; }

    [StructLayout(LayoutKind.Sequential)]
    struct LogfileHeader
    {
        public uint BufferSize, Version, ProviderVersion, NumberOfProcessors;
        public long EndTime;
        public uint TimerResolution, MaxFileSize, LogFileMode, BuffersWritten;
        public Guid LogInstance;
        public IntPtr LoggerName, LogFileName;
        public TimeZoneInformation TimeZone;
        public long BootTime, PerfFrequency, StartTime;
        public uint ReservedFlags, BuffersLost;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct TraceLogfile
    {
        public IntPtr LogFileName, LoggerName;
        public long CurrentTime;
        public uint BuffersRead, ProcessMode;
        public ClassicEvent CurrentEvent;
        public LogfileHeader Header;
        public IntPtr BufferCallback;
        public uint BufferSize, Filled, EventsLost;
        public IntPtr EventRecordCallback;
        public uint IsKernelTrace;
        public IntPtr Context;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate void RecordCallback(in EventRecord record);

    [DllImport("advapi32.dll", EntryPoint = "StartTraceW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern uint StartTrace(out ulong session, string name, IntPtr properties);
    [DllImport("advapi32.dll", EntryPoint = "ControlTraceW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern uint ControlTrace(ulong session, string? name, IntPtr properties, uint command);
    [DllImport("advapi32.dll", ExactSpelling = true)]
    static extern uint EnableTraceEx2(ulong session, in Guid provider, uint enable, byte level, ulong matchAnyKeyword,
        ulong matchAllKeyword, uint timeout, IntPtr parameters);
    [DllImport("advapi32.dll", EntryPoint = "OpenTraceW", ExactSpelling = true, SetLastError = true)]
    static extern ulong OpenTrace(ref TraceLogfile settings);
    [DllImport("advapi32.dll", ExactSpelling = true)]
    static extern uint ProcessTrace(in ulong handles, uint count, IntPtr start, IntPtr end);
    [DllImport("advapi32.dll", ExactSpelling = true)]
    static extern uint CloseTrace(ulong trace);
}

internal sealed class ProcessNetworkIntervals
{
    readonly object sync = new();
    sealed class Counters(long started)
    {
        internal readonly long Started = started;
        internal long Download, Upload;
    }

    Dictionary<int, Counters> counters = new();
    Dictionary<int, (long Started, double Download, double Upload)> rates = new();
    long? previous;
    (uint Events, uint Buffers) loss;
    ProcessNetworkStatus status = ProcessNetworkStatus.Waiting;

    internal void Record(int pid, long timestamp, int bytes, bool download)
    {
        lock (sync)
        {
            if (!counters.TryGetValue(pid, out var counter) || timestamp < counter.Started) return;
            if (download) counter.Download += bytes;
            else counter.Upload += bytes;
        }
    }

    internal ProcessNetworkStatus Sample(IReadOnlyList<TaskProcess> processes, long now, uint eventsLost, uint buffersLost)
    {
        lock (sync)
        {
            var elapsed = previous is { } before ? Stopwatch.GetElapsedTime(before, now).TotalSeconds : 0;
            var lost = loss != (eventsLost, buffersLost);
            if (previous == null || elapsed >= 1 || lost)
            {
                var current = new Dictionary<int, Counters>(processes.Count);
                var updated = new Dictionary<int, (long Started, double Download, double Upload)>(processes.Count);
                foreach (var process in processes)
                {
                    var started = TaskManagerData.StartIdentity(process);
                    if (process.Pid <= 0 || started <= 0) continue;
                    current[process.Pid] = new Counters(started);
                    if (!lost && elapsed >= 1 && counters.TryGetValue(process.Pid, out var count) && count.Started == started)
                        updated[process.Pid] = (started, count.Download / elapsed, count.Upload / elapsed);
                }
                status = previous == null ? ProcessNetworkStatus.Waiting : lost ? ProcessNetworkStatus.LostSamples : ProcessNetworkStatus.Ready;
                counters = current;
                rates = updated;
                previous = now;
                loss = (eventsLost, buffersLost);
            }

            foreach (var process in processes)
            {
                if (rates.TryGetValue(process.Pid, out var rate) && rate.Started == TaskManagerData.StartIdentity(process))
                    (process.DownloadBytesPerSecond, process.UploadBytesPerSecond) = (rate.Download, rate.Upload);
                else
                    (process.DownloadBytesPerSecond, process.UploadBytesPerSecond) = (null, null);
            }
            return status;
        }
    }
}
