using System;
using System.Collections.Generic;

namespace Fylr;

internal enum ProcessNetworkStatus { Waiting, Ready, Denied, Unavailable, LostSamples }

internal readonly record struct ProcessNetworkRate(int Pid, long Started, double Download, double Upload);
internal sealed record ProcessNetworkSnapshot(ProcessNetworkStatus Status, ProcessNetworkRate[] Rates);

// Per-process network rates for every process from a real-time Windows trace (Microsoft-Windows-Kernel-Network), run
// by the Rust engine: no capture files, endpoint logging, privilege changes or drivers. Starting the trace needs
// administrator rights; without them the status is Denied and the page falls back to ElevatedProcessNetwork, an
// elevated Fylr helper that runs this same trace and sends only the per-process rates back.
internal sealed class TaskManagerProcessNetwork : IDisposable
{
    readonly object sync = new();
    IntPtr trace;

    internal TaskManagerProcessNetwork()
    {
        trace = TaskManagerNative.fylrtm_net_start();
        AppDomain.CurrentDomain.ProcessExit += OnExit;
    }

    // Sets DownloadBytesPerSecond/UploadBytesPerSecond on each process (null until a full one-second window is known).
    internal ProcessNetworkStatus Read(IReadOnlyList<TaskProcess> processes)
    {
        var count = processes.Count;
        var pids = new uint[count];
        var started = new long[count];
        var down = new double[count];
        var up = new double[count];
        for (var index = 0; index < count; index++)
        {
            pids[index] = (uint)Math.Max(0, processes[index].Pid);
            started[index] = TaskManagerData.StartIdentity(processes[index]);
        }
        int status;
        lock (sync)
        {
            if (trace == IntPtr.Zero) return ProcessNetworkStatus.Unavailable;
            status = TaskManagerNative.fylrtm_net_sample(trace, pids, started, count, down, up);
        }
        // Without administrator rights the trace is denied; Fylr's background service, when installed, runs it instead.
        if (status is 2 or 3 && TaskManagerService.NetworkRates() is { } service)
        {
            var byPid = new Dictionary<int, ProcessNetworkRate>();
            foreach (var rate in service.Rates) byPid[rate.Pid] = rate;
            foreach (var process in processes)
                (process.DownloadBytesPerSecond, process.UploadBytesPerSecond) = service.Status == ProcessNetworkStatus.Ready &&
                    byPid.TryGetValue(process.Pid, out var rate) && rate.Started == TaskManagerData.StartIdentity(process) ? ((double?)rate.Download, (double?)rate.Upload) : (null, null);
            return service.Status;
        }
        for (var index = 0; index < count; index++)
            (processes[index].DownloadBytesPerSecond, processes[index].UploadBytesPerSecond) =
                double.IsNaN(down[index]) ? ((double?)null, (double?)null) : (down[index], up[index]);
        return (ProcessNetworkStatus)Math.Clamp(status, 0, 4);
    }

    // Rates for every running process; the engine enumerates them itself (services, protected processes and System included).
    internal ProcessNetworkSnapshot Capture()
    {
        var rows = new TaskManagerNative.NetRate[16_384];
        int status, written;
        lock (sync)
        {
            if (trace == IntPtr.Zero) return new ProcessNetworkSnapshot(ProcessNetworkStatus.Unavailable, []);
            status = TaskManagerNative.fylrtm_net_capture(trace, rows, rows.Length, out written);
        }
        var result = (ProcessNetworkStatus)Math.Clamp(status, 0, 4);
        if (result != ProcessNetworkStatus.Ready) return new ProcessNetworkSnapshot(result, []);
        var rates = new ProcessNetworkRate[Math.Clamp(written, 0, rows.Length)];
        for (var index = 0; index < rates.Length; index++)
            rates[index] = new ProcessNetworkRate(rows[index].Pid, rows[index].Created, rows[index].Down, rows[index].Up);
        return new ProcessNetworkSnapshot(result, rates);
    }

    // Send (10, 26, 42, 58) and receive (11, 27, 43, 59) events of IPv4/IPv6 TCP and UDP; the engine decides.
    internal static bool TryDirection(Guid provider, ushort eventId, byte version, out bool download)
    {
        var known = TaskManagerNative.fylrtm_net_classify(provider, eventId, version, out var value) != 0;
        download = known && value != 0;
        return known;
    }

    void OnExit(object? sender, EventArgs args) => Dispose();

    public void Dispose()
    {
        AppDomain.CurrentDomain.ProcessExit -= OnExit;
        lock (sync)
        {
            if (trace == IntPtr.Zero) return;
            TaskManagerNative.fylrtm_net_stop(trace);
            trace = IntPtr.Zero;
        }
    }
}
