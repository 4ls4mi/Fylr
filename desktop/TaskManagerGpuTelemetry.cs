using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Fylr;

internal sealed record TaskGpuDriverReadings(double? Celsius, double? MemoryMhz, uint? FanRpm, double? PowerPercent);

internal static class TaskManagerGpuTelemetry
{
    const uint AdapterPerformanceDataType = 62;
    static readonly Dictionary<string, Reading> cache = new(StringComparer.OrdinalIgnoreCase);

    sealed class Reading
    {
        public DateTime Updated;
        public Task<TaskGpuDriverReadings?>? Pending;
        public TaskGpuDriverReadings? Value;
    }

    // Only the selected GPU page requests data, so querying performance registers does not keep every adapter awake.
    internal static TaskGpuDriverReadings? Latest(string adapterId)
    {
        lock (cache)
        {
            if (!cache.TryGetValue(adapterId, out var reading)) cache[adapterId] = reading = new Reading();
            var now = DateTime.UtcNow;
            if (reading.Pending is { IsCompleted: true } pending)
            {
                reading.Value = pending.IsCompletedSuccessfully ? pending.Result : null;
                reading.Pending = null;
                reading.Updated = now;
            }
            var age = now - reading.Updated;
            if (reading.Pending == null && age >= TimeSpan.FromSeconds(reading.Value != null ? 2 : 12))
                reading.Pending = Task.Run(() => Read(adapterId));
            return age <= TimeSpan.FromSeconds(10) ? reading.Value : null;
        }
    }

    internal static TaskGpuDriverReadings? Read(string adapterId)
    {
        if (!ParseLuid(adapterId, out var high, out var low)) return null;
        var adapter = new OpenAdapterFromLuid { Low = low, High = high };
        try
        {
            if (D3DKMTOpenAdapterFromLuid(ref adapter) < 0 || adapter.Handle == 0) return null;
            try
            {
                var size = Marshal.SizeOf<AdapterPerformanceData>();
                var buffer = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.StructureToPtr(new AdapterPerformanceData(), buffer, false);
                    var query = new QueryAdapterInfo { Adapter = adapter.Handle, Type = AdapterPerformanceDataType, Data = buffer, DataSize = (uint)size };
                    if (D3DKMTQueryAdapterInfo(ref query) < 0) return null;
                    var data = Marshal.PtrToStructure<AdapterPerformanceData>(buffer);
                    return ConvertReadings(data.Temperature, data.MemoryFrequency, data.FanRpm, data.Power);
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            finally { D3DKMTCloseAdapter(new CloseAdapter { Handle = adapter.Handle }); }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    internal static TaskGpuDriverReadings? ConvertReadings(uint temperature, ulong memoryFrequency, uint fanRpm, uint power)
    {
        // The driver reports degrees Celsius and percent in tenths. Zero is also returned by unsupported fields.
        double? celsius = temperature is > 0 and <= 1500 ? temperature / 10d : null;
        double? memoryMhz = memoryFrequency is > 0 and <= 100_000_000_000 ? memoryFrequency / 1e6 : null;
        uint? reportedFan = fanRpm is > 0 and <= 100_000 ? fanRpm : null;
        double? powerPercent = power is > 0 and <= 3000 ? power / 10d : null;
        return celsius == null && memoryMhz == null && reportedFan == null && powerPercent == null ? null :
            new TaskGpuDriverReadings(celsius, memoryMhz, reportedFan, powerPercent);
    }

    internal static bool ParseLuid(string id, out int high, out uint low)
    {
        high = 0;
        low = 0;
        if (id.Length != 20 || !id.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ||
            !id.AsSpan(10, 2).Equals("0x", StringComparison.OrdinalIgnoreCase) ||
            !uint.TryParse(id.AsSpan(2, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var highUnsigned) ||
            !uint.TryParse(id.AsSpan(12, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out low)) return false;
        high = unchecked((int)highUnsigned);
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct OpenAdapterFromLuid { public uint Low; public int High; public uint Handle; }

    [StructLayout(LayoutKind.Sequential)]
    struct CloseAdapter { public uint Handle; }

    [StructLayout(LayoutKind.Sequential)]
    struct QueryAdapterInfo { public uint Adapter, Type; public IntPtr Data; public uint DataSize; }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    struct AdapterPerformanceData
    {
        public uint PhysicalAdapterIndex;
        public ulong MemoryFrequency, MaxMemoryFrequency, MaxMemoryFrequencyOverclocked, MemoryBandwidth, PcieBandwidth;
        public uint FanRpm, Power, Temperature;
        public byte PowerStateOverride;
    }

    [DllImport("gdi32.dll")] static extern int D3DKMTOpenAdapterFromLuid(ref OpenAdapterFromLuid data);
    [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(ref QueryAdapterInfo query);
    [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(in CloseAdapter data);
}
