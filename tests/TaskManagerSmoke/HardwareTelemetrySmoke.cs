using System;
using System.Buffers.Binary;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Text.Json;

internal static class HardwareTelemetrySmoke
{
    const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly Assembly Desktop = Assembly.Load("Fylr.Desktop");

    internal static void Run()
    {
        CheckTopology();
        CheckDriverUnits();
        CheckSensorSources();
    }

    static void CheckTopology()
    {
        var topologyType = Type("TaskManagerCpuTopology");
        var parse = topologyType.GetMethod("Parse", Static)!;
        var singleGroup = Relationship(3, 0, 0, 0b111)
            .Concat(Relationship(0, 5, 0, 0b011))
            .Concat(Relationship(0, 1, 0, 0b100)).ToArray();
        var topology = parse.Invoke(null, [singleGroup, singleGroup.Length, 8])!;
        Check(Read<int>(topology, "Packages") == 1 && Read<int>(topology, "ThreadCount") == 3 && Read<int>(topology, "GroupCount") == 1,
            "Windows topology reports sockets, physical cores, sibling threads and processor groups from distinct records");
        var parsed = topology.GetType();
        var kind = parsed.GetMethod("CoreKind", Instance)!;
        Check((string?)kind.Invoke(topology, [(byte)5]) == "Performance" && (string?)kind.Invoke(topology, [(byte)1]) == "Efficiency",
            "higher Windows efficiency classes are labeled as higher performance on a two-class CPU");
        var mapping = parsed.GetMethod("CanLabelSamples", Instance)!;
        Check(mapping.Invoke(topology, [3]) is true && mapping.Invoke(topology, [2]) is false,
            "processor samples only receive topology labels if their indexes match the OS topology");

        var multipleGroups = singleGroup.Concat(Relationship(0, 3, 1, 0b1)).ToArray();
        topology = parse.Invoke(null, [multipleGroups, multipleGroups.Length, 8])!;
        Check(Read<int>(topology, "ThreadCount") == 4 && Read<int>(topology, "GroupCount") == 2 && mapping.Invoke(topology, [4]) is false,
            "multi-group CPU topology remains visible without guessing a utilization sample’s group");
        Check((string?)kind.Invoke(topology, [(byte)3]) == "Class 3", "three Windows classes retain their numeric labels without guessing vendor core types");
        var truncated = parse.Invoke(null, [singleGroup, singleGroup.Length - 1, 8])!;
        Check(Read<int>(truncated, "ThreadCount") == 0, "truncated native buffers are rejected safely");

        var host = topologyType.GetProperty("Current", Static)!.GetValue(null)!;
        var cores = Read<Array>(host, "Cores").Length;
        Check(cores > 0 && Read<int>(host, "ThreadCount") >= cores, "the live Windows CPU topology API reports logical processors and their physical cores");
        var system = Type("TaskManagerData").GetMethod("ReadSystem", Static)!.Invoke(null, null)!;
        var measured = Read<double[]>(system, "LogicalMhz");
        Check(measured.Length == Read<int>(system, "LogicalProcessors") && measured.All(clock => clock >= 0),
            "Windows reports a clock slot per logical sample and absent frequencies remain empty");

        static byte[] Relationship(int relationship, byte efficiency, ushort group, ulong processors)
        {
            var buffer = new byte[48];
            BinaryPrimitives.WriteInt32LittleEndian(buffer, relationship);
            BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(4), buffer.Length);
            buffer[9] = efficiency;
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(30), 1);
            BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(32), processors);
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(40), group);
            return buffer;
        }
    }

    static void CheckDriverUnits()
    {
        var telemetry = Type("TaskManagerGpuTelemetry");
        var convert = telemetry.GetMethod("ConvertReadings", Static)!;
        var readings = convert.Invoke(null, [467u, 9200000000ul, 1400u, 473u])!;
        Check(Read<double?>(readings, "Celsius") == 46.7 && Read<double?>(readings, "MemoryMhz") == 9200 &&
            Read<uint?>(readings, "FanRpm") == 1400u && Read<double?>(readings, "PowerPercent") == 47.3,
            "D3DKMT tenths of degrees and percent are converted, with power remaining a percentage");
        Check(convert.Invoke(null, [0u, 0ul, 0u, 0u]) == null && convert.Invoke(null, [uint.MaxValue, ulong.MaxValue, uint.MaxValue, uint.MaxValue]) == null,
            "the GPU sensor collector leaves unsupported or invalid driver readings unavailable");
        var parse = telemetry.GetMethod("ParseLuid", Static)!;
        object[] luid = ["0xFFFFFFFF0xABCDEF01", 0, 0u];
        Check(parse.Invoke(null, luid) is true && (int)luid[1] == -1 && (uint)luid[2] == 0xABCDEF01,
            "DXGI GPU identifiers map to the exact signed high and unsigned low parts of the adapter LUID");

        var hardware = Type("TaskManagerData").GetMethod("ReadAdapters", Static)!.Invoke(null, null)!;
        var read = telemetry.GetMethod("Read", Static)!;
        foreach (var adapter in ((IEnumerable)hardware).Cast<object>())
        {
            var live = read.Invoke(null, [Read<string>(adapter, "Key")]);
            Console.WriteLine($"  {Read<string>(adapter, "Name")} D3DKMT: {(live == null ? "sensor data unavailable" : live.ToString())}");
        }
    }

    static void CheckSensorSources()
    {
        using var json = JsonDocument.Parse("""
          {"Children":[
            {"HardwareId":"/superio/0","Text":"Board","Children":[
              {"Text":"CPU Package","SensorId":"/superio/0/temperature/0","Type":"Temperature","RawValue":30}
            ]},
            {"HardwareId":"/intelcpu/0","Text":"Intel fixture","Children":[
              {"Text":"Current power","Children":[
                {"Text":"CPU Cores","SensorId":"/intelcpu/0/power/0","Type":"Power","RawValue":410},
                {"Text":"CPU Package","SensorId":"/intelcpu/0/power/1","Type":"Power","RawValue":26.4}
              ]},
              {"Text":"CPU Package","SensorId":"/intelcpu/0/temperature/0","Type":"Temperature","RawValue":61.5}
            ]},
            {"HardwareId":"/amdcpu/1","Text":"AMD fixture","Children":[
              {"Text":"Core (Tctl/Tdie)","SensorId":"/amdcpu/1/temperature/0","Type":"Temperature","RawValue":78},
              {"Text":"Package","SensorId":"/amdcpu/1/power/0","Type":"Power","RawValue":null}
            ]},
            {"HardwareId":"/gpu-nvidia/0","Text":"Discrete fixture","Children":[
              {"Text":"GPU Package","SensorId":"/gpu-nvidia/0/power/0","Type":"Power","RawValue":199},
              {"Text":"GPU Core","SensorId":"/gpu-nvidia/0/clock/0","Type":"Clock","RawValue":2311}
            ]}
          ]}
          """);
        var parse = Type("TaskManagerHardwareSensors").GetMethod("ParseLocalTree", Static)!;
        var sample = parse.Invoke(null, [json.RootElement])!;
        var packages = Read<Array>(sample, "CpuPackages");
        var intel = packages.GetValue(0)!;
        var amd = packages.GetValue(1)!;
        Check(packages.Length == 2 && Read<double?>(intel, "Celsius") == 61.5 && Read<double?>(intel, "Watts") == 26.4,
            "CPU package readings come from the CPU’s own package sensor and exclude board readings or cores-only power");
        Check(Read<double?>(amd, "Celsius") == 78 && Read<double?>(amd, "Watts") == null &&
            Read<string>(amd, "TemperatureLabel") == "Control temperature (Tctl/Tdie)",
            "AMD control temperature keeps its own label and an empty package power reading stays unavailable");
        var findGpu = sample.GetType().GetMethod("FindGpu", Instance)!;
        var gpu = findGpu.Invoke(sample, ["Discrete fixture", new[] { "Discrete fixture" }])!;
        Check(Read<double?>(gpu, "Watts") == 199 && Read<double?>(gpu, "CoreMhz") == 2311 &&
            findGpu.Invoke(sample, ["Discrete fixture", new[] { "Discrete fixture", "Discrete fixture" }]) == null,
            "GPU watts come from the matched monitor device and are suppressed when two identical adapter names make the match ambiguous");
    }

    static Type Type(string name) => Desktop.GetType("Fylr." + name, throwOnError: true)!;
    static T Read<T>(object value, string property) => (T)value.GetType().GetProperty(property, Instance)!.GetValue(value)!;
    static void Check(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException(message);
        Console.WriteLine("PASS: " + message);
    }
}
