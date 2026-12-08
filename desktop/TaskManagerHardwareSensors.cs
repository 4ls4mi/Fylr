using System;
using System.Buffers;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CSharp.RuntimeBinder;

namespace Fylr;

internal sealed record TaskMonitorDevice(string Id, string Name, string Kind);
internal sealed record TaskMonitorSensor(string DeviceId, string Name, string Kind, double Value);
internal sealed record TaskCpuPackageSensor(string DeviceId, string Name, double? Celsius, string? TemperatureLabel, double? Watts);
internal sealed record TaskGpuSensors(string Name, double? Celsius, double? Watts, double? CoreMhz, double? MemoryMhz, double? FanRpm);

internal sealed record TaskHardwareSample(string Source, TaskCpuPackageSensor[] CpuPackages, TaskGpuSensors[] Gpus)
{
    internal static readonly TaskHardwareSample Empty = new("", [], []);

    internal TaskGpuSensors? FindGpu(string name, IEnumerable<string> adapterNames)
    {
        // DXGI names cannot distinguish two identical boards. Do not guess which sensor group belongs to each adapter.
        if (name.Length == 0 || adapterNames.Count(value => value.Equals(name, StringComparison.OrdinalIgnoreCase)) != 1) return null;
        var matching = Gpus.Where(gpu => gpu.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return matching.Length == 1 ? matching[0] : null;
    }
}

internal static class TaskManagerHardwareSensors
{
    const string WmiSource = "LibreHardwareMonitor WMI";
    const string LocalSource = "LibreHardwareMonitor local web server";
    const int WebSizeLimit = 1024 * 1024;
    static readonly object gate = new();
    static readonly HttpClient local = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false });
    static DateTime updated;
    static Task<TaskHardwareSample>? pending;
    static TaskHardwareSample sample = TaskHardwareSample.Empty;

    internal static TaskHardwareSample Latest()
    {
        lock (gate)
        {
            var now = DateTime.UtcNow;
            if (pending is { IsCompleted: true } finished)
            {
                sample = finished.IsCompletedSuccessfully ? finished.Result : TaskHardwareSample.Empty;
                pending = null;
                updated = now;
            }
            var age = now - updated;
            if (pending == null && age >= TimeSpan.FromSeconds(sample.Source.Length == 0 ? 15 : 3)) pending = Task.Run(ReadLatestAsync);
            return age <= TimeSpan.FromSeconds(12) ? sample : TaskHardwareSample.Empty;
        }
    }

    static async Task<TaskHardwareSample> ReadLatestAsync()
    {
        var wmi = ReadWmi();
        return wmi.CpuPackages.Any(cpu => cpu.Celsius != null || cpu.Watts != null) || wmi.Gpus.Length != 0 ?
            wmi : await ReadLocalServerAsync().ConfigureAwait(false);
    }

    static TaskHardwareSample ReadWmi()
    {
        object? locator = null, service = null;
        try
        {
            var type = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (type == null) return TaskHardwareSample.Empty;
            locator = Activator.CreateInstance(type);
            if (locator == null) return TaskHardwareSample.Empty;
            service = ((dynamic)locator).ConnectServer(".", @"root\LibreHardwareMonitor");
            if (service == null) return TaskHardwareSample.Empty;
            var devices = ReadObjects(service, "SELECT * FROM Hardware", item =>
                new TaskMonitorDevice((string)item.Identifier, (string)item.Name, (string)item.HardwareType));
            var sensors = ReadObjects(service, "SELECT * FROM Sensor", item =>
            {
                object? value = item.Value;
                return new TaskMonitorSensor((string)item.Parent, (string)item.Name, (string)item.SensorType,
                    value == null ? double.NaN : Convert.ToDouble(value, CultureInfo.InvariantCulture));
            });
            return SelectSensors(WmiSource, devices, sensors);
        }
        catch (Exception error) when (error is COMException or RuntimeBinderException or InvalidCastException or FormatException or OverflowException)
        { return TaskHardwareSample.Empty; }
        finally { Release(service); Release(locator); }
    }

    static List<T> ReadObjects<T>(object service, string query, Func<dynamic, T> decode)
    {
        var objects = (object)((dynamic)service).ExecQuery(query, "WQL", 0x30);
        try
        {
            var result = new List<T>();
            foreach (var item in (IEnumerable)objects)
            {
                if (item == null) continue;
                try { result.Add(decode(item)); }
                finally { Release(item); }
            }
            return result;
        }
        finally { Release(objects); }
    }

    static void Release(object? value)
    {
        if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
    }

    static async Task<TaskHardwareSample> ReadLocalServerAsync()
    {
        // The provider's optional web server is read-only here, with no proxy, redirects, or non-loopback hosts.
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            using var response = await local.GetAsync("http://127.0.0.1:8085/data.json", HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > WebSizeLimit) return TaskHardwareSample.Empty;
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            var buffer = ArrayPool<byte>.Shared.Rent(WebSizeLimit + 1);
            try
            {
                var size = await stream.ReadAtLeastAsync(buffer.AsMemory(0, WebSizeLimit + 1), WebSizeLimit + 1,
                    throwOnEndOfStream: false, cancellationToken: timeout.Token).ConfigureAwait(false);
                if (size > WebSizeLimit) return TaskHardwareSample.Empty;
                using var parsed = JsonDocument.Parse(buffer.AsMemory(0, size));
                return ParseLocalTree(parsed.RootElement);
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or JsonException)
        { return TaskHardwareSample.Empty; }
    }

    internal static TaskHardwareSample ParseLocalTree(JsonElement root)
    {
        var devices = new List<TaskMonitorDevice>();
        var sensors = new List<TaskMonitorSensor>();
        Visit(root, null);
        return SelectSensors(LocalSource, devices, sensors);

        void Visit(JsonElement node, string? parent)
        {
            if (node.ValueKind != JsonValueKind.Object) return;
            var name = Text(node, "Text");
            if (Text(node, "HardwareId") is { Length: > 1 } hardware)
            {
                parent = hardware;
                var kind = hardware.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                if (kind.Contains("cpu", StringComparison.OrdinalIgnoreCase)) devices.Add(new(hardware, name, "Cpu"));
                else if (kind.Contains("gpu", StringComparison.OrdinalIgnoreCase)) devices.Add(new(hardware, name, "Gpu"));
            }
            if (parent != null && Text(node, "SensorId").StartsWith(parent + "/", StringComparison.OrdinalIgnoreCase) &&
                node.TryGetProperty("RawValue", out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var measurement))
                sensors.Add(new(parent, name, Text(node, "Type"), measurement));
            if (node.TryGetProperty("Children", out var branches) && branches.ValueKind == JsonValueKind.Array)
                foreach (var child in branches.EnumerateArray()) Visit(child, parent);
        }

        static string Text(JsonElement node, string field) => node.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : "";
    }

    internal static TaskHardwareSample SelectSensors(string source, IEnumerable<TaskMonitorDevice> devices, IEnumerable<TaskMonitorSensor> sensors)
    {
        var byDevice = sensors.Where(sensor => double.IsFinite(sensor.Value)).ToLookup(sensor => sensor.DeviceId, StringComparer.OrdinalIgnoreCase);
        var packages = new List<TaskCpuPackageSensor>();
        var gpus = new List<TaskGpuSensors>();
        foreach (var device in devices.Where(device => device.Id.Length > 0).DistinctBy(device => device.Id, StringComparer.OrdinalIgnoreCase))
        {
            var attached = byDevice[device.Id];
            double? Pick(string kind, double maximum, params string[] names)
            {
                foreach (var name in names)
                    foreach (var sensor in attached)
                        if (sensor.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase) && sensor.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                            (kind == "Temperature" ? sensor.Value >= -40 : sensor.Value >= 0) && sensor.Value <= maximum)
                            return sensor.Value;
                return null;
            }

            if (device.Kind.Equals("Cpu", StringComparison.OrdinalIgnoreCase))
            {
                var temperature = Pick("Temperature", 150, "CPU Package");
                var label = temperature != null ? "Package temperature" : null;
                if (temperature == null && Pick("Temperature", 150, "Core (Tdie)") is { } die) { temperature = die; label = "Die temperature (Tdie)"; }
                if (temperature == null && Pick("Temperature", 150, "Core (Tctl/Tdie)") is { } control) { temperature = control; label = "Control temperature (Tctl/Tdie)"; }
                packages.Add(new(device.Id, device.Name, temperature, label, Pick("Power", 10_000, "CPU Package", "Package")));
            }
            else if (device.Kind.StartsWith("Gpu", StringComparison.OrdinalIgnoreCase))
            {
                var gpu = new TaskGpuSensors(device.Name, Pick("Temperature", 150, "GPU Core"), Pick("Power", 10_000, "GPU Package", "GPU Total Board Power"),
                    Pick("Clock", 100_000, "GPU Core"), Pick("Clock", 100_000, "GPU Memory"), Pick("Fan", 100_000, "GPU Fan", "GPU Fan 1"));
                if (gpu.Celsius != null || gpu.Watts != null || gpu.CoreMhz != null || gpu.MemoryMhz != null || gpu.FanRpm != null) gpus.Add(gpu);
            }
        }
        return packages.Count == 0 && gpus.Count == 0 ? TaskHardwareSample.Empty : new(source, packages.ToArray(), gpus.ToArray());
    }
}
