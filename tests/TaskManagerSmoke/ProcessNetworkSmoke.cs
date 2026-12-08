using System;
using System.Collections;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

static class ProcessNetworkSmoke
{
    const BindingFlags Instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    const BindingFlags Static = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
    static readonly Assembly Fylr = Assembly.Load("Fylr.Desktop");
    static readonly Type ProcessRow = Fylr.GetType("Fylr.TaskProcess", throwOnError: true)!;
    static readonly Type Trace = Fylr.GetType("Fylr.TaskManagerProcessNetwork", throwOnError: true)!;
    static readonly Type Intervals = Fylr.GetType("Fylr.ProcessNetworkIntervals", throwOnError: true)!;

    internal static void VerifyProcessTable()
    {
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        application.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Fylr.Desktop;component/Theme.xaml") });
        var windowType = Fylr.GetType("Fylr.FylrWindow", throwOnError: true)!;
        var window = windowType.GetConstructors(Instance).Single(ctor => ctor.GetParameters().Length == 4).Invoke(["network-smoke", true, null, false]);
        windowType.GetMethod("BuildFrame", Instance)!.Invoke(window, null);
        var prefs = windowType.GetField("prefs", Instance)!.GetValue(window)!;
        prefs.GetType().GetProperty("TaskManagerProcessView")!.SetValue(prefs, "List");
        var pageType = windowType.GetNestedType("TaskManagerPage", BindingFlags.NonPublic)!;
        var page = Activator.CreateInstance(pageType, window)!;
        pageType.GetMethod("Select", Instance)!.Invoke(page, ["Processes", false]);
        var system = Activator.CreateInstance(Fylr.GetType("Fylr.TaskSystem", true)!, 1d, new[] { 1d }, 3400d, 4100d, 1,
            8L << 30, 4L << 30, 0L, 4L << 30, 8L << 30, 0L, 0L, 4, 10, 20, TimeSpan.FromHours(2))!;
        pageType.GetField("sys", Instance)!.SetValue(page, system);
        var processes = (IList)pageType.GetField("procs", Instance)!.GetValue(page)!;
        Add(10, "measured", 4096, 0);
        Add(11, "idle", 0, 0);
        Add(12, "unavailable", null, null);
        Add(13, "uploading", 0, 2048);

        var table = pageType.GetField("processTable", Instance)!.GetValue(page)!;
        var tableType = table.GetType();
        var rowType = Fylr.GetType("Fylr.TmRow", true)!;
        var columns = ((IEnumerable)tableType.GetProperty("Columns", Instance)!.GetValue(table)!).Cast<object>().ToArray();
        var header = columns[0].GetType().GetField("Header")!;
        var sort = columns[0].GetType().GetField("Sort")!;
        Check(new[] { "TCP", "Download", "Upload" }.SequenceEqual(columns.Skip(7).Select(column => (string)header.GetValue(column)!)) &&
            columns.Skip(7).All(column => sort.GetValue(column) != null), "the Processes table keeps TCP and adds both sortable rates");

        var received = ReadRows(8, descending: true);
        var sent = ReadRows(9, descending: true);
        var ascending = ReadRows(8, descending: false);
        Check(received[0][0] == "measured" && received[0][8] == "4 KB/s" && received[0][9] == "0 B/s" &&
            received[^1][8] == "—" && ascending[0][8] == "0 B/s" && ascending[^1][8] == "—" && sent[0][0] == "uploading",
            "both rates sort by measured bytes per second with unavailable rows last in either direction");

        var status = pageType.GetField("processNetworkStatus", Instance)!;
        pageType.GetField("hasNetworkAdministratorToken", Instance)!.SetValue(page, false);
        status.SetValue(page, Enum.Parse(status.FieldType, "Denied"));
        var mayRequest = pageType.GetMethod("ShouldRequestNetworkApproval", Static)!;
        bool Requests(bool automatic, bool attempted, bool active, bool admin, string sample) =>
            mayRequest.Invoke(null, [automatic, attempted, active, admin, Enum.Parse(status.FieldType, sample)]) is true;
        Check(prefs.GetType().GetProperty("TaskManagerAutoNetworkApproval")!.GetValue(prefs) is true &&
            Requests(true, false, true, false, "Denied") && !Requests(false, false, true, false, "Denied") &&
            !Requests(true, true, true, false, "Denied") && !Requests(true, false, false, false, "Denied") &&
            !Requests(true, false, true, true, "Denied") && !Requests(true, false, true, false, "Ready"),
            "an active Task Manager requests approval by default only after the normal sampler is denied");
        pageType.GetMethod("RefreshDashboardStatus", Instance)!.Invoke(page, null);
        var text = (TextBlock)pageType.GetField("dashboardStatus", Instance)!.GetValue(page)!;
        Check(text.Text.Contains("Windows approval is needed", StringComparison.Ordinal) &&
            text.ToolTip is string tooltip && tooltip.Contains("Enable network rates", StringComparison.Ordinal),
            "tracing denial points to the explicit network-rate approval action");
        var approval = (Button)pageType.GetField("enableNetworkRatesButton", Instance)!.GetValue(page)!;
        Check(approval.Visibility == Visibility.Visible &&
            AutomationProperties.GetAutomationId(approval) == "FylrTaskManagerEnableNetworkRates",
            "the approval command appears when the normal token cannot read live network rates");
        status.SetValue(page, Enum.Parse(status.FieldType, "Ready"));
        pageType.GetMethod("RefreshDashboardStatus", Instance)!.Invoke(page, null);
        Check(approval.Visibility == Visibility.Collapsed, "the approval command clears when rates are ready");

        void Add(int pid, string name, double? download, double? upload)
        {
            var process = Row(pid, DateTime.Now);
            ProcessRow.GetField("Name")!.SetValue(process, name);
            ProcessRow.GetField("DownloadBytesPerSecond")!.SetValue(process, download);
            ProcessRow.GetField("UploadBytesPerSecond")!.SetValue(process, upload);
            processes.Add(process);
        }

        string[][] ReadRows(int column, bool descending)
        {
            tableType.GetField("SortColumn", Instance)!.SetValue(table, column);
            tableType.GetField("SortDescending", Instance)!.SetValue(table, descending);
            pageType.GetMethod("RefreshProcesses", Instance)!.Invoke(page, null);
            return ((IEnumerable)tableType.GetField("rows", Instance)!.GetValue(table)!).Cast<object>()
                .Select(row => (string[])rowType.GetField("Cells")!.GetValue(row)!).ToArray();
        }
    }

    internal static void Run(bool live)
    {
        var kernelNetwork = new Guid("7dd42a49-5329-4832-8dfd-43d979153a88");
        var classify = Trace.GetMethod("TryDirection", Static)!;
        bool Direction(Guid provider, ushort eventId, byte version, bool download)
        {
            object?[] args = [provider, eventId, version, false];
            return classify.Invoke(null, args) is true && Equals(args[3], download);
        }
        Check(new ushort[] { 10, 26, 42, 58 }.All(id => Direction(kernelNetwork, id, 0, false)) &&
            new ushort[] { 11, 27, 43, 59 }.All(id => Direction(kernelNetwork, id, 0, true)), "classifies IPv4/IPv6 TCP and UDP send and receive events");
        Check(!Direction(kernelNetwork, 14, 0, false) && !Direction(kernelNetwork, 18, 0, false) && !Direction(kernelNetwork, 10, 1, false) &&
            !Direction(Guid.Empty, 10, 0, false), "ignores retransmits, copies, unknown layouts and unrelated providers");

        var interval = Activator.CreateInstance(Intervals, nonPublic: true)!;
        var sample = Intervals.GetMethod("Sample", Instance)!;
        var record = Intervals.GetMethod("Record", Instance)!;
        var start = DateTime.Now.AddMinutes(-1);
        var first = Row(42, start);
        var idle = Row(43, start);
        var unknown = Row(44, default);
        var current = Rows(first, idle, unknown);
        string Sample(int seconds, uint lost = 0) => sample.Invoke(interval, [current, (long)seconds * Stopwatch.Frequency, lost, 0u])!.ToString()!;
        void Traffic(int pid, DateTime timestamp, int bytes, bool download) => record.Invoke(interval, [pid, timestamp.ToFileTimeUtc(), bytes, download]);
        Check(Sample(0) == "Waiting" && Download(first) == null, "the first interval has no rate yet");
        Traffic(42, start.AddSeconds(5), 2400, true);
        Traffic(42, start.AddSeconds(5), 1200, false);
        Traffic(42, start.AddTicks(-1), 10000, false);
        Traffic(44, start.AddSeconds(5), 10000, true);
        Check(Sample(2) == "Ready" && Download(first) == 1200 && Upload(first) == 600 && Download(idle) == 0 &&
            Upload(unknown) == null, "computes directional bytes per elapsed second and distinguishes idle from unknown identity");

        Traffic(42, start.AddSeconds(10), 9000, true);
        var reused = Row(42, start.AddSeconds(15));
        current = Rows(reused);
        Check(Sample(3) == "Ready" && Download(reused) == null, "a reused PID does not inherit a previous process rate");
        Traffic(42, start.AddSeconds(10), 9000, true);
        Traffic(42, start.AddSeconds(16), 700, false);
        Check(Sample(4) == "Ready" && Download(reused) == 0 && Upload(reused) == 700, "ignores late events older than the process at the reused PID");
        Traffic(42, start.AddSeconds(17), 8000, true);
        Check(Sample(5, 1) == "LostSamples" && Download(reused) == null, "a window with dropped trace data has no misleading rate");
        Traffic(42, start.AddSeconds(18), 1234, true);
        Check(Sample(6, 1) == "Ready" && Download(reused) == 1234 && Upload(reused) == 0, "clean sampling resumes after lost ETW data");
        using (var trace = (IDisposable)Activator.CreateInstance(Trace, nonPublic: true)!)
        {
            trace.Dispose();
            var stopped = Capture(trace);
            Check(stopped.Status == "Unavailable" && stopped.Rates.Length == 0, "a stopped sampler publishes no stale process rates");
        }
        if (live) VerifyWindowsTrace();
    }

    static (string Status, (int Pid, long Started, double Download, double Upload)[] Rates) Capture(IDisposable trace)
    {
        var snapshot = Trace.GetMethod("Capture", Instance)!.Invoke(trace, null)!;
        var type = snapshot.GetType();
        var rates = (IEnumerable)type.GetProperty("Rates")!.GetValue(snapshot)!;
        return (type.GetProperty("Status")!.GetValue(snapshot)!.ToString()!, rates.Cast<object>().Select(rate =>
        {
            var rateType = rate.GetType();
            return ((int)rateType.GetProperty("Pid")!.GetValue(rate)!,
                (long)rateType.GetProperty("Started")!.GetValue(rate)!,
                (double)rateType.GetProperty("Download")!.GetValue(rate)!,
                (double)rateType.GetProperty("Upload")!.GetValue(rate)!);
        }).ToArray());
    }

    static void VerifyWindowsTrace()
    {
        using var trace = (IDisposable)Activator.CreateInstance(Trace, nonPublic: true)!;
        using var process = Process.GetCurrentProcess();
        var started = process.StartTime.ToFileTimeUtc();
        (int Pid, long Started, double Download, double Upload) ownRate = default;
        int measured = 0;
        string Sample()
        {
            var snapshot = Capture(trace);
            measured = snapshot.Rates.Length;
            ownRate = snapshot.Rates.SingleOrDefault(rate => rate.Pid == process.Id);
            return snapshot.Status;
        }

        var wait = Stopwatch.StartNew();
        string status;
        while ((status = Sample()) == "Waiting" && wait.Elapsed < TimeSpan.FromSeconds(8)) Thread.Sleep(150);
        if (status == "Denied")
        {
            var row = Row(process.Id, process.StartTime);
            var read = Trace.GetMethod("Read", Instance)!;
            Check(measured == 0 && read.Invoke(trace, [Rows(row)])!.ToString() == "Denied" &&
                Download(row) == null && Upload(row) == null, "Windows denied tracing and neither source publishes rates");
            return;
        }
        Check(status == "Ready" && ownRate.Started == started, "the live trace identifies the sample process by its creation FILETIME (" + status + ")");
        foreach (var address in Socket.OSSupportsIPv6 ? new[] { IPAddress.Loopback, IPAddress.IPv6Loopback } : [IPAddress.Loopback])
        {
            VerifyTraffic(address, ProtocolType.Tcp);
            VerifyTraffic(address, ProtocolType.Udp);
        }

        void VerifyTraffic(IPAddress address, ProtocolType protocol)
        {
            // Each case sends its own loopback bytes using only an ephemeral port owned by the fixture.
            var payload = new byte[1024];
            using var server = new Socket(address.AddressFamily, protocol == ProtocolType.Tcp ? SocketType.Stream : SocketType.Dgram, protocol);
            using var client = new Socket(address.AddressFamily, server.SocketType, protocol);
            server.ReceiveTimeout = client.SendTimeout = 3000;
            server.Bind(new IPEndPoint(address, 0));
            if (protocol == ProtocolType.Tcp) server.Listen(1);
            client.Connect(server.LocalEndPoint!);
            using var peer = protocol == ProtocolType.Tcp ? server.Accept() : null;
            var receiving = peer ?? server;
            receiving.ReceiveTimeout = 3000;
            for (var n = 0; n < 32; n++)
            {
                client.Send(payload);
                var readBytes = 0;
                while (readBytes < payload.Length)
                {
                    var bytes = receiving.Receive(payload.AsSpan(readBytes));
                    if (bytes <= 0) throw new InvalidOperationException("The loopback peer closed before receiving the payload.");
                    readBytes += bytes;
                }
            }
            var traffic = Stopwatch.StartNew();
            do
            {
                Thread.Sleep(250);
                status = Sample();
                if (status == "Ready" && ownRate.Download > 0 && ownRate.Upload > 0) break;
            } while (traffic.Elapsed < TimeSpan.FromSeconds(5));
            Check(status == "Ready" && ownRate.Started == started && ownRate.Download > 0 && ownRate.Upload > 0,
                $"captures live {protocol} {address.AddressFamily} download and upload");
            // Drain the previous case's rate before checking the next protocol/family.
            Thread.Sleep(1250);
            _ = Sample();
        }
    }

    static object Row(int pid, DateTime started)
    {
        var row = Activator.CreateInstance(ProcessRow)!;
        ProcessRow.GetField("Pid")!.SetValue(row, pid);
        ProcessRow.GetField("Started")!.SetValue(row, started);
        return row;
    }

    static Array Rows(params object[] values)
    {
        var rows = Array.CreateInstance(ProcessRow, values.Length);
        for (var index = 0; index < values.Length; index++) rows.SetValue(values[index], index);
        return rows;
    }

    static double? Download(object row) => (double?)ProcessRow.GetField("DownloadBytesPerSecond")!.GetValue(row);
    static double? Upload(object row) => (double?)ProcessRow.GetField("UploadBytesPerSecond")!.GetValue(row);
    static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
        Console.WriteLine("PASS: " + message);
    }
}
