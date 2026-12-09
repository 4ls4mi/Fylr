using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

// Checks the Task Manager's data layer against the real machine: process list, CPU cap through a job object, connections.
static partial class Program
{
    const BindingFlags S = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    const BindingFlags I = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly Assembly Fylr = Assembly.Load("Fylr.Desktop");
    static Type T(string name) => Fylr.GetType("Fylr." + name, true)!;
    static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); Console.WriteLine("PASS: " + message); }

    [STAThread]
    static int Main(string[] args)
    {
        if (args is ["--process-network"] or ["--process-network", "--live"])
        {
            CheckElevatedNetworkTransport();
            ProcessNetworkSmoke.Run(live: args.Length == 2);
            ProcessNetworkSmoke.VerifyProcessTable();
            return 0;
        }
        CheckElevatedNetworkTransport();
        ProcessNetworkSmoke.Run(live: false);
        CheckBrowserTabRestore();
        CheckResourceTimeline();
        CheckFileLocks();
        CheckConnectionEndpoint();
        CheckCsvExport();
        CheckProcessTree();
        HardwareTelemetrySmoke.Run();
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
            object SnapshotBusy() => ((IList)read.Invoke(null, [null, false])!).Cast<object>()
                .Single(item => (int)item.GetType().GetField("Pid")!.GetValue(item)! == busy.Id);
            var memoryPriority = data.GetMethod("SetCurrentMemoryPriority", S)!;
            Check(memoryPriority.Invoke(null, [SnapshotBusy(), 2u]) is true &&
                (uint)T("TaskProcess").GetField("MemoryPriority")!.GetValue(SnapshotBusy())! == 2u,
                "sets and reads Windows memory priority for the selected process");
            var terminate = data.GetMethod("EndCurrentProcess", S)!;
            var started = busy.StartTime.ToFileTimeUtc();
            Check(terminate.Invoke(null, [busy.Id, started - 1])?.ToString() == "Exited" && !busy.HasExited,
                "does not end a process with a mismatched creation time");
            Check(terminate.Invoke(null, [busy.Id, started])?.ToString() == "Changed" && busy.WaitForExit(5000),
                "ends the process after verifying its creation time");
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
        var application = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
        application.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary { Source = new Uri("pack://application:,,,/Fylr.Desktop;component/Theme.xaml") });
        var windowType = T("FylrWindow");
        var window = (System.Windows.Window)windowType.GetConstructors(I).Single(c => c.GetParameters().Length == 4).Invoke(["task-menu-smoke", true, null, false]);
        windowType.GetMethod("BuildFrame", I)!.Invoke(window, null);
        var pageType = windowType.GetNestedType("TaskManagerPage", BindingFlags.NonPublic)!;
        var page = Activator.CreateInstance(pageType, window)!;
        CheckTaskManagerDashboard(pageType, page);
        CheckProcessSelection(pageType, page);
        CheckTaskManagerTableControls(pageType, page);
        CheckFittedProcessTable(pageType, page, window, application);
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
        var menu = (System.Windows.Controls.ContextMenu)pageType.GetMethod("ProcessMenu", I)!.Invoke(page, [row])!;
        var menuItems = menu.Items.OfType<System.Windows.Controls.MenuItem>().Select(item => item.Header?.ToString() ?? "").ToArray();
        Check(menuItems.Contains("Limits"), "the process right-click menu has a Limits entry (" + string.Join(", ", menuItems) + ")");
        var limitsMenu = menu.Items.OfType<MenuItem>().Single(item => item.Header as string == "Limits");
        Check(limitsMenu.Items.Count == 1 && pageType.GetField("rulesRead", I)!.GetValue(page) == null,
            "opening the main process menu leaves limit submenu construction and rule reads for later");
        pageType.GetMethod("BuildLimitEntries", I)!.Invoke(page, [limitsMenu, process]);
        Check(limitsMenu.Items.OfType<MenuItem>().Any(item => item.Header as string == "Limit download speed"),
            "the lazily built Limits submenu keeps the download limiter");
        Console.WriteLine("PASS: Task Manager data checks completed.");
        return 0;
    }

    static void CheckProcessTree()
    {
        var process = T("TaskProcess");
        var snapshot = Array.CreateInstance(process, 4);
        var moment = DateTime.Now;
        var entries = new[] { (100, 0, 0), (200, 100, 1), (300, 200, 2), (400, 100, -1) };
        for (var index = 0; index < entries.Length; index++)
        {
            var (pid, parent, seconds) = entries[index];
            var item = Activator.CreateInstance(process)!;
            process.GetField("Pid")!.SetValue(item, pid);
            process.GetField("ParentPid")!.SetValue(item, parent);
            process.GetField("Started")!.SetValue(item, moment.AddSeconds(seconds));
            snapshot.SetValue(item, index);
        }
        var treeType = T("TaskManagerProcessTree");
        var tree = treeType.GetConstructors(I).Single().Invoke([snapshot]);
        var parentMatches = (System.Collections.Generic.HashSet<int>)treeType.GetMethod("MatchesWithParents", I)!.Invoke(tree, [new[] { 300 }])!;
        Check(parentMatches.SetEquals([100, 200, 300]), "process tree search retains the matching process's real ancestors");
        var branch = (IEnumerable)treeType.GetMethod("ChildrenFirst", I)!.Invoke(tree, [snapshot.GetValue(0)])!;
        var pids = branch.Cast<object>().Select(item => (int)process.GetField("Pid")!.GetValue(item)!);
        Check(pids.SequenceEqual([300, 200, 100]), "process tree orders children before parents and excludes a reused parent PID");
    }

    static void CheckProcessSelection(Type pageType, object page)
    {
        var table = pageType.GetMethod("NewTable", I)!.Invoke(page, [true])!;
        var type = T("TmTable");
        var rowType = T("TmRow");
        var rows = Array.CreateInstance(rowType, 4);
        for (var index = 0; index < rows.Length; index++)
        {
            var row = Activator.CreateInstance(rowType)!;
            rowType.GetField("Key")!.SetValue(row, index.ToString());
            rowType.GetField("IsContext")!.SetValue(row, index == 1);
            rows.SetValue(row, index);
        }
        type.GetMethod("SetRows", I)!.Invoke(table, [rows]);
        var select = type.GetMethod("Select", I, null, [typeof(string), typeof(System.Windows.Input.ModifierKeys)], null)!;
        string[] Selection() => ((IEnumerable)type.GetProperty("SelectedRows", I)!.GetValue(table)!).Cast<object>()
            .Select(row => (string)rowType.GetField("Key")!.GetValue(row)!).ToArray();
        select.Invoke(table, ["0", System.Windows.Input.ModifierKeys.None]);
        select.Invoke(table, ["3", System.Windows.Input.ModifierKeys.Shift]);
        Check(Selection().SequenceEqual(["0", "2", "3"]), "process range selection skips context-only ancestors");
        select.Invoke(table, ["2", System.Windows.Input.ModifierKeys.Control]);
        Check(Selection().SequenceEqual(["0", "3"]), "Ctrl selection toggles one process while preserving the other rows");
        rowType.GetField("IsContext")!.SetValue(rows.GetValue(0), true);
        type.GetMethod("SetRows", I)!.Invoke(table, [rows]);
        Check(Selection().SequenceEqual(["3"]), "a filter refresh clears selection from a row that became context-only");
    }

    static void CheckTaskManagerDashboard(Type pageType, object page)
    {
        var root = (Grid)pageType.GetField("Root", I)!.GetValue(page)!;
        pageType.GetMethod("Select", I)!.Invoke(page, ["Processes", false]);
        FrameworkElement Find(string id) => Descendants(root).OfType<FrameworkElement>()
            .Single(element => AutomationProperties.GetAutomationId(element) == id);
        var navigation = (GroupBox)Find("FylrTaskManagerTabs");
        var vitals = (GroupBox)Find("FylrTaskManagerVitals");
        var inspector = (GroupBox)Find("FylrTaskManagerInspector");
        Check(navigation.Parent == root && Grid.GetRow(navigation) == 0 && root.ColumnDefinitions.Count == 0 &&
            new GroupBoxAutomationPeer(navigation).GetAutomationId() == "FylrTaskManagerTabs",
            "Task Manager uses top navigation with an accessible group and no left rail");
        Check(Find("FylrTaskManagerTabLimits") is Button limits && AutomationProperties.GetName(limits) == "App limits" &&
            Descendants(navigation).OfType<Button>().Count() == 12, "top navigation retains App limits and every built-in page");
        Check(Descendants(vitals).OfType<Button>().Select(button => AutomationProperties.GetName(button))
            .SequenceEqual(["CPU performance", "Memory performance", "Disk performance", "Network performance", "GPU performance"]),
            "Processes shows five accessible resource cards above the workspace");
        var inspectorTitle = (TextBlock)pageType.GetField("inspectorTitle", I)!.GetValue(page)!;
        Check(Grid.GetColumn(inspector) == 2 && inspectorTitle.Text == "This PC" &&
            new GroupBoxAutomationPeer(inspector).GetAutomationId() == "FylrTaskManagerInspector",
            "the right-hand inspector opens to This PC before any process is selected");

        var system = Activator.CreateInstance(T("TaskSystem"), 42d, new[] { 42d }, 3400d, 4100d, 1,
            8L << 30, 4L << 30, 0L, 4L << 30, 8L << 30, 0L, 0L, 2, 10, 20, TimeSpan.FromHours(2))!;
        pageType.GetField("sys", I)!.SetValue(page, system);
        pageType.GetMethod("Push", I)!.Invoke(page, ["cpu", 33d, 60]);
        pageType.GetMethod("Push", I)!.Invoke(page, ["cpu", 42d, 60]);
        var processType = T("TaskProcess");
        var processes = (IList)pageType.GetField("procs", I)!.GetValue(page)!;
        var process = Activator.CreateInstance(processType)!;
        processType.GetField("Name")!.SetValue(process, "fixture.exe");
        processType.GetField("Description")!.SetValue(process, "Dashboard fixture");
        processType.GetField("Pid")!.SetValue(process, 245);
        processType.GetField("GroupKey")!.SetValue(process, "fixture");
        processType.GetField("Cpu")!.SetValue(process, 3d);
        processType.GetField("ReadBytesPerSecond")!.SetValue(process, 16384d);
        processes.Add(process);
        pageType.GetMethod("RefreshProcesses", I)!.Invoke(page, null);
        var cpu = Descendants(vitals).OfType<Button>().Single(button => AutomationProperties.GetAutomationId(button) == "FylrTaskManagerVitalcpu");
        var graph = Descendants(cpu).Single(element => element.GetType() == T("TmGraph"));
        Check(Descendants(cpu).OfType<TextBlock>().Any(text => text.Text == "42%") &&
            ((IEnumerable<double>)graph.GetType().GetProperty("Primary")!.GetValue(graph)!).SequenceEqual([33d, 42d]),
            "the CPU card displays the measured sample and its history");

        var table = pageType.GetField("processTable", I)!.GetValue(page)!;
        var tableType = table.GetType();
        var rows = ((IEnumerable)tableType.GetField("rows", I)!.GetValue(table)!).Cast<object>().ToArray();
        var rowType = T("TmRow");
        var row = rows.Single(item => !(bool)rowType.GetField("IsHeader", I)!.GetValue(item)!);
        var values = (string[])rowType.GetField("Cells", I)!.GetValue(row)!;
        Check(values[1] == "245" && values[4] == "16 KB/s" && values[5] == "—" &&
            ((string)rowType.GetField("Tip", I)!.GetValue(row)!).Contains("fixture.exe") && ((string)rowType.GetField("Subtitle", I)!.GetValue(row)!).Length == 0,
            "process rows are one line with a separate PID, the executable in the tooltip, measured read I/O, and an unavailable write rate");
        var select = tableType.GetMethod("Select", I, null, [typeof(string)], null)!;
        select.Invoke(table, [rowType.GetField("Key", I)!.GetValue(row)]);
        var inspectorSubtitle = (TextBlock)pageType.GetField("inspectorSubtitle", I)!.GetValue(page)!;
        Check(inspectorTitle.Text == "Dashboard fixture" && inspectorSubtitle.Text == "fixture.exe · PID 245",
            "selecting a process changes the inspector to that executable and PID");
        select.Invoke(table, [null]);
        Check(inspectorTitle.Text == "This PC", "clearing selection returns the inspector to This PC");

        static IEnumerable<object> Descendants(DependencyObject root)
        {
            yield return root;
            foreach (var item in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                foreach (var descendant in Descendants(item)) yield return descendant;
        }
    }

    static void CheckBrowserTabRestore()
    {
        var window = T("FylrWindow");
        var restore = window.GetMethod("BrowserTabsForRestore", S)!;
        var taskManager = (string)window.GetField("TaskManagerLocation", S)!.GetValue(null)!;
        var home = (string)window.GetField("Home", S)!.GetRawConstantValue()!;
        var folder = Path.GetTempPath();
        var (locations, selected) = ((System.Collections.Generic.List<string>, int))restore.Invoke(null, [new[] { home, taskManager, folder }, 2])!;
        Check(locations.SequenceEqual([home, folder]) && selected == 1, "normal launch drops legacy Task Manager tabs and retains the selected folder");
        (locations, selected) = ((System.Collections.Generic.List<string>, int))restore.Invoke(null, [new[] { home, taskManager, folder }, 1])!;
        Check(locations.SequenceEqual([home, folder]) && selected == 0, "normal launch chooses the previous browse tab when Task Manager was active");
        (locations, selected) = ((System.Collections.Generic.List<string>, int))restore.Invoke(null, [new[] { taskManager }, 0])!;
        Check(locations.Count == 0, "Task Manager-only legacy state falls back to the configured landing page");
    }

    static void CheckResourceTimeline()
    {
        const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var root = Path.Combine(Path.GetTempPath(), "Fylr-resource-history-smoke-" + Guid.NewGuid().ToString("N"));
        var store = T("TaskHistoryStore");
        var append = store.GetMethod("Append", Instance)!;
        var read = store.GetMethod("Read", Instance)!;
        var now = DateTimeOffset.UtcNow;
        var sampleType = T("TaskHistorySample");
        var apps = Array.CreateInstance(T("TaskHistoryApp"), 0);
        object Sample(DateTimeOffset time, double cpu) => Activator.CreateInstance(sampleType, [time, cpu, 10d, 0d, 0d, 0d, apps])!;
        try
        {
            var first = Activator.CreateInstance(store, [root])!;
            append.Invoke(first, [Sample(now.AddDays(-8), 2)]);
            append.Invoke(first, [Sample(now.AddSeconds(-30), 31)]);
            var currentDay = Directory.EnumerateFiles(root, "*.jsonl").Last();
            File.AppendAllText(currentDay, "{ incomplete sample }\n");
            append.Invoke(first, [Sample(now, 42)]);
            var reopened = Activator.CreateInstance(store, [root])!;
            var values = ((IList)read.Invoke(reopened, [now.AddMinutes(-5), now])!).Cast<object>()
                .Select(sample => (double)sampleType.GetProperty("Cpu")!.GetValue(sample)!).ToArray();
            Check(values.SequenceEqual([31d, 42d]), "resource history survives reopening and skips damaged records");
            Check(!Directory.EnumerateFiles(root).Any(file => Path.GetFileName(file).StartsWith(now.AddDays(-8).ToString("yyyy-MM-dd"))),
                "resource history prunes data beyond its retention window");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    static void CheckFileLocks()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "Synthetic locked file");
            using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var report = T("TaskManagerFileLocks").GetMethod("Read", S)!.Invoke(null, [path, CancellationToken.None])!;
            var holders = (IEnumerable)report.GetType().GetProperty("Holders")!.GetValue(report)!;
            Check(holders.Cast<object>().Any(holder => (int)holder.GetType().GetProperty("Pid")!.GetValue(holder)! == Environment.ProcessId),
                "file locks identify the actual process using a synthetic file");
        }
        finally { File.Delete(path); }
    }

    static void CheckConnectionEndpoint()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var address = (IPEndPoint)listener.LocalEndpoint;
        using var client = new TcpClient(AddressFamily.InterNetwork);
        client.Connect(address);
        using var server = listener.AcceptTcpClient();
        var rows = (IEnumerable)T("TaskManagerLimits").GetMethod("ReadConnections", S)!.Invoke(null, null)!;
        var selected = rows.Cast<object>().First(row =>
            row.GetType().GetProperty("Local")!.GetValue(row)?.ToString() == address.ToString() &&
            row.GetType().GetProperty("State")!.GetValue(row)?.ToString() == "Established");
        var args = new object?[] { selected, null, null };
        Check(T("TaskManagerConnections").GetMethod("TryEndpoints", S)!.Invoke(null, args) is true && Equals(args[1], address),
            "Connections finds an established loopback socket with its exact IPv4 port");
    }

    static void CheckCsvExport()
    {
        var format = T("TaskManagerCsv").GetMethod("Serialize", S)!;
        var csv = (string)format.Invoke(null, [new[] { "Name", "Command" }, new[] { new[] { "App, \"Test\"", " =1+1" } }, 2])!;
        Check(csv == "\"Name\",\"Command\"\r\n\"App, \"\"Test\"\"\",\"' =1+1\"\r\n",
            "CSV export preserves escaped text and treats formula-like commands as data");
    }
}
