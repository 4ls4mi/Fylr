using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace Fylr;

// Stdio-only MCP entry point. Tool results explicitly project fields so new inventory properties stay private.
internal sealed class TaskManagerMcp(string dataDirectory)
{
    const string Version = "2025-11-25";
    const int MaxRequest = 64 * 1024;
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    bool initialized;

    sealed record Tool(string Name, string Description, Dictionary<string, object> Properties, string[]? Required = null)
    {
        public object Definition => new
        {
            name = Name, description = Description,
            inputSchema = new { type = "object", properties = Properties, required = Required ?? [], additionalProperties = false },
            annotations = new { readOnlyHint = true, openWorldHint = false }
        };
    }

    static readonly Tool[] Tools =
    [
        new("get_overview", "Sample current CPU, memory, disks, GPUs and total network traffic.", []),
        new("list_processes", "Sample processes and sort them by CPU, memory, disk I/O or GPU use.", new()
        {
            ["query"] = new { type = "string", maxLength = 128 },
            ["sort"] = new { type = "string", @enum = new[] { "cpu", "memory", "disk", "gpu" } },
            ["limit"] = new { type = "integer", minimum = 1, maximum = 100 }
        }),
        new("get_process", "Sample one process by its Windows process ID.", new() { ["pid"] = new { type = "integer", minimum = 1 } }, ["pid"]),
        new("get_history_series", "Read recorded system usage and top apps from Fylr Task Manager history.", new()
        {
            ["hours"] = new { type = "integer", minimum = 1, maximum = 168 },
            ["limit"] = new { type = "integer", minimum = 1, maximum = 200 }
        }),
        new("list_services", "List Windows services with their state and startup type.", new() { ["query"] = new { type = "string", maxLength = 128 } }),
        new("list_startup_items", "List startup folder and registry entries.", new() { ["query"] = new { type = "string", maxLength = 128 } })
    ];

    internal static bool IsEnabled(string directory) => File.Exists(Path.Combine(directory, "task-manager-mcp.enabled"));

    internal static void SetEnabled(string directory, bool enabled)
    {
        var path = Path.Combine(directory, "task-manager-mcp.enabled");
        if (!enabled) { File.Delete(path); return; }
        Directory.CreateDirectory(directory);
        using var marker = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
    }

    internal static int Run(string directory)
    {
        if (!IsEnabled(directory)) return 2;
        using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8, detectEncodingFromByteOrderMarks: false);
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        try { return new TaskManagerMcp(directory).Serve(input, output); }
        catch (IOException) { return 2; }
    }

    internal int Serve(TextReader input, TextWriter output)
    {
        while (IsEnabled(dataDirectory))
        {
            var request = new StringBuilder();
            var current = input.Read();
            if (current == -1) return 0;
            while (current != -1 && current != '\n' && request.Length < MaxRequest)
            {
                request.Append((char)current);
                current = input.Read();
            }
            if (!IsEnabled(dataDirectory)) return 2;
            if (current != -1 && current != '\n') return 2;
            try
            {
                using var document = JsonDocument.Parse(request.ToString());
                var answer = Handle(document.RootElement);
                if (answer != null && IsEnabled(dataDirectory)) output.WriteLine(JsonSerializer.Serialize(answer, Json));
            }
            catch (JsonException) { output.WriteLine(JsonSerializer.Serialize(Error(null, -32700, "Invalid JSON."), Json)); }
        }
        return 2;
    }

    object? Handle(JsonElement request)
    {
        var id = Field(request, "id");
        if (String(request, "jsonrpc") != "2.0" || String(request, "method") is not { } method ||
            id.ValueKind is not (JsonValueKind.String or JsonValueKind.Number or JsonValueKind.Undefined))
            return Error(null, -32600, "Invalid request.");
        if (id.ValueKind == JsonValueKind.Undefined) return null;
        var values = Field(request, "params");
        object Result(object value) => new { jsonrpc = "2.0", id, result = value };
        if (method == "initialize")
        {
            var requested = String(values, "protocolVersion");
            if (requested == null) return Error(id, -32602, "Missing protocolVersion.");
            initialized = true;
            return Result(new
            {
                protocolVersion = requested is "2025-03-26" or "2025-06-18" ? requested : Version,
                capabilities = new { tools = new { listChanged = false } },
                serverInfo = new { name = "fylr-task-manager", version = typeof(TaskManagerMcp).Assembly.GetName().Version?.ToString(3) ?? "1.0.0" }
            });
        }
        if (method == "ping") return Result(new { });
        if (!initialized) return Error(id, -32600, "Initialize the server first.");
        if (method == "tools/list") return Result(new { tools = Tools.Select(tool => tool.Definition).ToArray() });
        if (method != "tools/call") return Error(id, -32601, "Unknown method.");
        if (Tools.FirstOrDefault(tool => tool.Name == String(values, "name")) is not { } selected)
            return Error(id, -32602, "Unknown tool.");
        try
        {
            var arguments = Field(values, "arguments");
            if (arguments.ValueKind != JsonValueKind.Undefined && (arguments.ValueKind != JsonValueKind.Object ||
                arguments.EnumerateObject().Any(property => !selected.Properties.ContainsKey(property.Name))))
                return Error(id, -32602, "Invalid tool arguments.");
            var data = Query(selected.Name, arguments);
            return Result(new { content = new[] { new { type = "text", text = JsonSerializer.Serialize(data, Json) } } });
        }
        catch (ArgumentException) { return Error(id, -32602, "Invalid tool arguments."); }
        catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error))
        {
            return Result(new { isError = true, content = new[] { new { type = "text", text = "Windows could not read the requested inventory." } } });
        }
    }

    object Query(string tool, JsonElement args) => tool switch
    {
        "get_overview" => Overview(),
        "list_processes" => Processes(args),
        "get_process" => Process(args),
        "get_history_series" => History(args),
        "list_services" => TaskManagerSystem.ReadServices().Where(item => Matches(item.Display, args) || Matches(item.Name, args))
            .Take(500).Select(item => new { item.Name, item.Display, item.State, item.StartType, item.Pid }).ToArray(),
        "list_startup_items" => TaskManagerSystem.ReadStartup().Where(item => Matches(item.Name, args)).Take(300)
            .Select(item => new { item.Name, item.Publisher, item.Location, item.Enabled }).ToArray(),
        _ => throw new ArgumentException()
    };

    static object Overview()
    {
        _ = TaskManagerData.ReadSystem();
        _ = TaskManagerData.ReadDisks();
        _ = TaskManagerData.ReadNetwork(false);
        _ = TaskManagerData.ReadGpu();
        Thread.Sleep(650);
        var system = TaskManagerData.ReadSystem();
        var network = TaskManagerData.ReadNetwork(false);
        return new
        {
            system.Cpu, system.LogicalProcessors, system.MemoryTotal, system.MemoryAvailable, system.ProcessCount,
            disks = TaskManagerData.ReadDisks().Select(item => new { item.ActivePercent, item.ReadBytesPerSecond, item.WriteBytesPerSecond }).ToArray(),
            gpus = TaskManagerData.ReadGpu().Item1.Select(item => new { item.Name, item.Utilization, item.MemoryBytes, item.TotalMemory }).ToArray(),
            sentBitsPerSecond = network.Sum(item => item.SendBitsPerSecond), receivedBitsPerSecond = network.Sum(item => item.ReceiveBitsPerSecond)
        };
    }

    static List<TaskProcess> ReadProcesses()
    {
        _ = TaskManagerData.ReadGpu();
        _ = TaskManagerData.ReadProcesses(null);
        Thread.Sleep(650);
        return TaskManagerData.ReadProcesses(TaskManagerData.ReadGpu().Item2);
    }

    static object Processes(JsonElement args)
    {
        var sortBy = Field(args, "sort");
        Func<TaskProcess, double> sort = (sortBy.ValueKind == JsonValueKind.Undefined ? "cpu" : String(args, "sort")) switch
        {
            "cpu" => item => item.Cpu, "memory" => item => item.PrivateBytes, "disk" => item => item.IoBytesPerSecond, "gpu" => item => item.Gpu,
            _ => throw new ArgumentException()
        };
        var limit = Number(args, "limit", 30, 1, 100);
        var search = Search(args);
        return ReadProcesses().Where(item => item.Name.Contains(search, StringComparison.OrdinalIgnoreCase)).OrderByDescending(sort)
            .ThenBy(item => item.Pid).Take(limit).Select(ProcessRow).ToArray();
    }

    static object ProcessRow(TaskProcess item) => new { item.Pid, item.ParentPid, item.Name, item.Cpu, item.PrivateBytes, item.IoBytesPerSecond, item.Gpu, item.Threads, item.Handles };

    static object Process(JsonElement args)
    {
        var pid = Number(args, "pid", 0, 1, int.MaxValue);
        return ReadProcesses().FirstOrDefault(item => item.Pid == pid) is { } process
            ? ProcessRow(process) : new { message = "The process is no longer running." };
    }

    object History(JsonElement args)
    {
        var end = DateTimeOffset.UtcNow;
        var hours = Number(args, "hours", 1, 1, 168);
        var limit = Number(args, "limit", 120, 1, 200);
        var samples = new TaskHistoryStore(Path.Combine(dataDirectory, "task-resource-history")).Read(end.AddHours(-hours), end);
        return new { availableSamples = samples.Count, samples = samples.TakeLast(limit).ToArray() };
    }

    static string Search(JsonElement args)
    {
        var query = Field(args, "query");
        if (query.ValueKind == JsonValueKind.Undefined) return "";
        return query.ValueKind == JsonValueKind.String && query.GetString() is { Length: <= 128 } text ? text : throw new ArgumentException();
    }

    static bool Matches(string value, JsonElement args) => value.Contains(Search(args), StringComparison.OrdinalIgnoreCase);
    static JsonElement Field(JsonElement element, string name) => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;
    static string? String(JsonElement element, string name) => Field(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    static int Number(JsonElement element, string name, int fallback, int minimum, int maximum)
    {
        var value = Field(element, name);
        if (value.ValueKind == JsonValueKind.Undefined && fallback >= minimum) return fallback;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number >= minimum && number <= maximum
            ? number : throw new ArgumentException();
    }

    static object Error(JsonElement? id, int code, string message) => new { jsonrpc = "2.0", id, error = new { code, message } };
}
