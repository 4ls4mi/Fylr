using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;

namespace Fylr;

// Client of Fylr's optional background service (fylrtm-svc.exe, taskmgr/src/service.rs). When it is installed the
// Task Manager does privileged work through it with no UAC prompt; otherwise everything falls back to the elevated
// helpers as before. The service accepts only a fixed command set, only from this user and only from Fylr's own folder.
internal static class TaskManagerService
{
    const string PipeName = "Fylr.TaskManager.Service";
    internal const string ServiceName = "FylrTaskManager";
    static DateTime checkedAt;
    static bool present;

    // Whether the service's pipe exists (checked at most every 5 seconds; costs one file-system call).
    internal static bool Available
    {
        get
        {
            if ((DateTime.UtcNow - checkedAt).TotalSeconds < 5) return present;
            checkedAt = DateTime.UtcNow;
            try { present = File.Exists(@"\\.\pipe\" + PipeName); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { present = false; }
            return present;
        }
    }

    // One request line; returns (code, payload). Code -1 means the service could not be reached.
    internal static (int Code, string Payload) Send(params object[] parts)
    {
        if (!Available) return (-1, "");
        var line = string.Join('\t', Array.ConvertAll(parts, part => Convert.ToString(part, CultureInfo.InvariantCulture) ?? ""));
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.None, TokenImpersonationLevel.Identification);
            pipe.Connect(1500);
            var request = Encoding.UTF8.GetBytes(line + "\n");
            pipe.Write(request, 0, request.Length);
            pipe.Flush();
            using var reader = new StreamReader(pipe, Encoding.UTF8);
            var answer = reader.ReadLine() ?? "";
            var tab = answer.IndexOf('\t');
            var code = int.TryParse(tab < 0 ? answer : answer[..tab], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : -1;
            return (code, tab < 0 ? "" : answer[(tab + 1)..]);
        }
        catch (Exception error) when (error is IOException or TimeoutException or UnauthorizedAccessException or InvalidOperationException)
        {
            present = false;
            checkedAt = DateTime.UtcNow;
            return (-1, "");
        }
    }

    // A process change through the service: the engine's codes (0 changed, 1 exited, 2 denied), or null when unavailable.
    internal static TaskProcessChange? Change(string verb, int pid, long created, params object[] extra)
    {
        if (!Available) return null;
        var parts = new List<object> { verb, pid, created };
        parts.AddRange(extra);
        var (code, _) = Send(parts.ToArray());
        return code < 0 ? null : TaskManagerNative.Change(code);
    }

    // Per-process network rates from the service's trace; null when the service is unavailable.
    internal static ProcessNetworkSnapshot? NetworkRates()
    {
        var (code, payload) = Send("net-rates");
        if (code < 0) return null;
        var status = (ProcessNetworkStatus)Math.Clamp(code, 0, 4);
        var rates = new List<ProcessNetworkRate>();
        foreach (var entry in payload.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = entry.Split(',');
            if (fields.Length == 4 && int.TryParse(fields[0], out var pid) && long.TryParse(fields[1], out var started) &&
                double.TryParse(fields[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var down) &&
                double.TryParse(fields[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var up))
                rates.Add(new ProcessNetworkRate(pid, started, down, up));
        }
        return new ProcessNetworkSnapshot(status, rates.ToArray());
    }

    // Installs (one UAC prompt) or removes the service. The service copies itself to Program Files before registering.
    internal static async Task<bool> SetInstalled(bool install)
    {
        var folder = AppContext.BaseDirectory.TrimEnd('\\');
        var source = Path.Combine(folder, "fylrtm-svc.exe");
        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Fylr", "fylrtm-svc.exe");
        var program = install ? source : File.Exists(installed) ? installed : source;
        if (!File.Exists(program)) return false;
        using var identity = WindowsIdentity.GetCurrent();
        var arguments = install ? new[] { "--install", identity.User?.Value ?? "", folder } : ["--uninstall"];
        try
        {
            var exit = await WindowsManagementQuery.RunApprovedTool(program, arguments);
            checkedAt = DateTime.MinValue;
            return exit == 0;
        }
        catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error)) { return false; }
    }

    // For the developer check `Fylr.Desktop.exe --task-service-ping`: 0 when the service answered this executable.
    internal static int Ping() => Send("ping").Code;
}
