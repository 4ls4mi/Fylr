using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;

// Checks the Task Manager's data layer against the real machine: process list, CPU cap through a job object, connections.
static class Program
{
    const BindingFlags S = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly Assembly Fylr = Assembly.Load("Fylr.Desktop");
    static Type T(string name) => Fylr.GetType("Fylr." + name, true)!;
    static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); Console.WriteLine("PASS: " + message); }

    static int Main()
    {
        CheckTaskManagerProvider();
        var data = T("TaskManagerData");
        var limits = T("TaskManagerLimits");
        var read = data.GetMethod("ReadProcesses", S)!;
        var first = (IList)read.Invoke(null, [null, false])!;
        Check(first.Count > 20, "lists the running processes (" + first.Count + ")");
        var system = data.GetMethod("ReadSystem", S)!.Invoke(null, null)!;
        Thread.Sleep(700);
        system = data.GetMethod("ReadSystem", S)!.Invoke(null, null)!;
        var total = (long)system.GetType().GetProperty("MemoryTotal")!.GetValue(system)!;
        Check(total > 1L << 30, "reads system memory");
        foreach (var adapter in (IList)data.GetMethod("ReadNetwork", S)!.Invoke(null, [false])!) Console.WriteLine("  network tile: " + adapter.GetType().GetProperty("Name")!.GetValue(adapter) + " / " + adapter.GetType().GetProperty("Kind")!.GetValue(adapter));
        var gpuResult = data.GetMethod("ReadGpu", S)!.Invoke(null, null)!;
        foreach (var gpu in (IList)gpuResult.GetType().GetField("Item1")!.GetValue(gpuResult)!) Console.WriteLine("  gpu tile: " + gpu.GetType().GetProperty("Name")!.GetValue(gpu) + " / " + gpu.GetType().GetProperty("TotalMemory")!.GetValue(gpu));
        var connections = (IList)limits.GetMethod("ReadConnections", S)!.Invoke(null, null)!;
        Check(connections.Count > 0, "reads network connections (" + connections.Count + ")");
        var startup = (IList)T("TaskManagerSystem").GetMethod("ReadStartup", S)!.Invoke(null, null)!;
        Console.WriteLine("  startup items: " + startup.Count);
        var services = (IList)T("TaskManagerSystem").GetMethod("ReadServices", S)!.Invoke(null, null)!;
        Check(services.Count > 50, "lists Windows services (" + services.Count + ")");

        // A busy child process, capped to 10 percent of the CPU.
        var busy = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"while($true){ }\"") { UseShellExecute = false, CreateNoWindow = true })!;
        try
        {
            Thread.Sleep(1500);
            double Measure()
            {
                read.Invoke(null, [null, false]);
                Thread.Sleep(2500);
                var list = (IList)read.Invoke(null, [null, false])!;
                foreach (var item in list)
                    if ((int)item.GetType().GetField("Pid")!.GetValue(item)! == busy.Id) return (double)item.GetType().GetField("Cpu")!.GetValue(item)!;
                return -1;
            }
            var before = Measure() * Environment.ProcessorCount;
            Console.WriteLine($"  busy process uses about {before:0}% of one core before the cap");
            var error = (string?)limits.GetMethod("SetCpuCap", S)!.Invoke(null, [busy.Id, 10]);
            Check(error == null, "applies a CPU cap" + (error != null ? ": " + error : ""));
            var after = Measure() * Environment.ProcessorCount / Environment.ProcessorCount;
            var perMachine = after;
            Console.WriteLine($"  after the cap it uses {perMachine:0.0}% of the whole machine (cap is 10%)");
            Check(perMachine < 14, "the cap holds the process to about 10 percent of the machine");
            Check((string?)limits.GetMethod("SetMemoryCap", S)!.Invoke(null, [busy.Id, 4096]) == null, "applies a memory cap");
            limits.GetMethod("SetCpuCap", S)!.Invoke(null, [busy.Id, 0]);
            limits.GetMethod("SetMemoryCap", S)!.Invoke(null, [busy.Id, 0]);
            Check(data.GetMethod("SetEfficiency", S)!.Invoke(null, [busy.Id, true]) is true, "efficiency mode applies");
            Check(data.GetMethod("Terminate", S)!.Invoke(null, [busy.Id]) is true, "ends the process");
        }
        finally { try { busy.Kill(); } catch (InvalidOperationException) { } }

        // Real download limit through the WinDivert driver. Needs administrator rights, so it only runs when asked for.
        if (Environment.GetEnvironmentVariable("TM_TEST_DRIVER") == "1")
        {
            var engineType = T("LimiterEngine");
            var engine = Activator.CreateInstance(engineType)!;
            try
            {
                var started = (int)engineType.GetMethod("Start")!.Invoke(engine, null)!;
                Check(started == 0, "the WinDivert driver loads (code " + started + ")");
                double Download(long limitBytes)
                {
                    var info = new ProcessStartInfo("curl.exe", "-s -o NUL -w %{speed_download} --max-time 25 https://speed.cloudflare.com/__down?bytes=40000000") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
                    using var curl = Process.Start(info)!;
                    if (limitBytes > 0) engineType.GetMethod("Limit")!.Invoke(engine, [(double)limitBytes, new[] { curl.Id }]);
                    var output = curl.StandardOutput.ReadToEnd();
                    curl.WaitForExit();
                    if (limitBytes > 0) engineType.GetMethod("Clear")!.Invoke(engine, [curl.Id]);
                    return double.TryParse(output.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var speed) ? speed : -1;
                }
                var free = Download(0);
                Console.WriteLine($"  unlimited download: {free / 1048576:0.0} MB/s");
                var limited = Download(300_000);
                Console.WriteLine($"  limited to 0.3 MB/s: {limited / 1048576:0.00} MB/s");
                Check(free > 0 && limited > 0 && limited < 480_000 && limited < free, "the download limit holds a real download near 0.3 MB/s");
                Console.WriteLine("  helper status: " + engineType.GetMethod("Status")!.Invoke(engine, null));
            }
            finally { ((IDisposable)engine).Dispose(); }
        }

        // The helper's pipe protocol, the way Fylr talks to it.
        if (Environment.GetEnvironmentVariable("TM_TEST_DRIVER") == "1")
        {
            var hostType = T("LimiterHost");
            var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
            var thread = new Thread(() => hostType.GetMethod("Run", S)!.Invoke(null, [new[] { "--download-limiter", Environment.ProcessId.ToString(), sid }])) { IsBackground = true };
            thread.Start();
            using var pipe = new System.IO.Pipes.NamedPipeClientStream(".", "FylrLimiter_" + Environment.ProcessId, System.IO.Pipes.PipeDirection.InOut);
            pipe.Connect(5000);
            using var reader = new System.IO.StreamReader(pipe);
            using var writer = new System.IO.StreamWriter(pipe) { AutoFlush = true };
            string Ask(string text) { writer.WriteLine(text); return reader.ReadLine() ?? ""; }
            Check(Ask("start") == "ok", "the helper starts the driver over its pipe");
            var info = new ProcessStartInfo("curl.exe", "-s -o NUL -w %{speed_download} --max-time 25 https://speed.cloudflare.com/__down?bytes=40000000") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
            using var curl = Process.Start(info)!;
            Check(Ask($"limit 300000 {curl.Id}") == "ok", "the helper accepts a limit for a process");
            var speed = double.Parse(curl.StandardOutput.ReadToEnd().Trim(), System.Globalization.CultureInfo.InvariantCulture);
            Console.WriteLine($"  through the helper: {speed / 1048576:0.00} MB/s, status: {Ask("status")}");
            Check(speed < 480_000, "a download limited through the helper stays near 0.3 MB/s");
            Check(Ask("clear " + curl.Id) == "ok", "the helper removes the limit");
        }
        // The right-click menu of a process must offer Limits (it was missing from two releases).
        string[]? menuItems = null;
        Exception? menuError = null;
        var sta = new Thread(() =>
        {
            try
            {
                var application = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
                application.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary { Source = new Uri("pack://application:,,,/Fylr.Desktop;component/Theme.xaml") });
                var windowType = T("FylrWindow");
                var window = (System.Windows.Window)windowType.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Single(c => c.GetParameters().Length == 4).Invoke(["task-menu-smoke", true, null, false]);
                windowType.GetMethod("BuildFrame", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
                var pageType = windowType.GetNestedType("TaskManagerPage", BindingFlags.NonPublic)!;
                var page = Activator.CreateInstance(pageType, window)!;
                var processType = T("TaskProcess");
                var process = Activator.CreateInstance(processType)!;
                processType.GetField("Pid")!.SetValue(process, Environment.ProcessId);
                processType.GetField("Name")!.SetValue(process, "smoke.exe");
                processType.GetField("Path")!.SetValue(process, Environment.ProcessPath);
                processType.GetField("Group")!.SetValue(process, "Apps");
                var group = Array.CreateInstance(processType, 1);
                group.SetValue(process, 0);
                var row = Activator.CreateInstance(T("TmRow"))!;
                T("TmRow").GetField("Tag")!.SetValue(row, group);
                var menu = (System.Windows.Controls.ContextMenu)pageType.GetMethod("ProcessMenu", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(page, [row])!;
                menuItems = menu.Items.OfType<System.Windows.Controls.MenuItem>().Select(item => item.Header?.ToString() ?? "").ToArray();
            }
            catch (Exception error) { menuError = error; }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        if (menuError != null) throw new InvalidOperationException("building the process menu failed: " + (menuError.InnerException ?? menuError));
        Check(menuItems!.Contains("Limits"), "the process right-click menu has a Limits entry (" + string.Join(", ", menuItems!) + ")");
        Console.WriteLine("PASS: Task Manager data checks completed.");
        return 0;
    }

    static void CheckTaskManagerProvider()
    {
        var provider = T("TaskManagerProvider");
        var read = provider.GetMethod("ReadSelection", S)!;
        var verifyExecutable = provider.GetMethod("IsArgusExecutable", S)!;
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "{}");
            Check(((bool, string?))read.Invoke(null, [file])! == (true, null), "old preferences use Argus when available");
            File.WriteAllText(file, """{"PreferArgusTaskManager":false,"ArgusExecutable":"C:\\Argus\\argus.exe"}""");
            Check(((bool, string?))read.Invoke(null, [file])! == (false, @"C:\Argus\argus.exe"), "Windows Task Manager launch reads the saved provider choice");
            File.WriteAllText(file, "[invalid");
            Check(((bool, string?))read.Invoke(null, [file])! == (true, null), "invalid settings leave Task Manager launch available");
            Check(verifyExecutable.Invoke(null, [Environment.ProcessPath]) is false, "rejects an unrelated executable as Argus");
            Check(verifyExecutable.Invoke(null, ["argus.exe"]) is false, "Argus launch does not resolve a relative path through PATH");
        }
        finally { File.Delete(file); }
    }
}
