using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Expression = System.Linq.Expressions.Expression;
using System.Net.Http;
using System.Net.WebSockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;

// Opt-in, real browser integration test. It uses an isolated Edge profile, a local HTML page,
// and generated fixture files. It never uploads to a website or touches an existing Edge profile.
// Run on an interactive Windows desktop: dotnet run --project tests/FileDialogBridgeSmoke -- --edge
internal static class EdgePickerSmoke
{
    const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly Assembly Desktop = Assembly.Load("Fylr.Desktop");
    static readonly Type NativeDialog = Desktop.GetType("Fylr.WindowsOpenDialog", true)!;
    static readonly Type FylrWindow = Desktop.GetType("Fylr.FylrWindow", true)!;
    const uint OwnerWindow = 4;
    static uint allowedBrowserProcess;
    static IntPtr allowedBrowserWindow;
    static string allowedBrowserPath = "";
    static int pickerCount;
    static long nativeHandle;
    static string hostStateFile = "";
    static object? watcher;

    public static int Host(string[] args)
    {
        if (args.Length != 5 || !uint.TryParse(args[1], out allowedBrowserProcess) || allowedBrowserProcess == 0 ||
            !long.TryParse(args[2], out var browserHandle) || browserHandle == 0) return 2;
        allowedBrowserWindow = (IntPtr)browserHandle;
        allowedBrowserPath = args[3];
        hostStateFile = args[4];
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        application.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Fylr.Desktop;component/Theme.xaml")
        });
        var parameter = Expression.Parameter(NativeDialog, "request");
        var callback = Expression.Lambda(typeof(Func<,>).MakeGenericType(NativeDialog, typeof(string[])),
            Expression.Call(typeof(EdgePickerSmoke).GetMethod(nameof(ShowPicker), Static)!, Expression.Convert(parameter, typeof(object))), parameter).Compile();
        var watcherType = Desktop.GetType("Fylr.ExternalFileDialogs", true)!;
        watcher = Activator.CreateInstance(watcherType, Instance, null, new object[] { application.Dispatcher, callback }, null)!;
        if (!(bool)watcherType.GetMethod("Start", Instance)!.Invoke(watcher, null)!) return 3;
        WriteState();
        var statusTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(300)
        };
        statusTimer.Tick += (_, _) => WriteState();
        statusTimer.Start();
        application.Exit += (_, _) => watcherType.GetMethod("Stop", Instance)!.Invoke(watcher, null);
        return application.Run();
    }

    static string[]? ShowPicker(object request)
    {
        // Edge can put a native chooser in a utility process. Require its owner chain to
        // reach this isolated browser window before allowing the fixture to hide or submit.
        var window = (IntPtr)NativeDialog.GetProperty("Handle")!.GetValue(request)!;
        if (!IsFixtureDialog(window, allowedBrowserWindow, allowedBrowserProcess, allowedBrowserPath)) return null;
        pickerCount++;
        nativeHandle = window.ToInt64();
        WriteState();
        // A non-null visual-test argument uses default preferences and disables Save().
        // pickerOnly avoids screenshots, indexing, updates, startup, and shell integration.
        var picker = (Window)Activator.CreateInstance(FylrWindow, Instance, null, ["edge-picker-fixture", true], null)!;
        try { return (string[]?)FylrWindow.GetMethod("ChooseFilesForExternalDialog", Instance)!.Invoke(picker, [request]); }
        finally { picker.Close(); }
    }

    static void WriteState()
    {
        var status = watcher?.GetType().GetProperty("Status")!.GetValue(watcher) as string ?? "Starting";
        var pending = hostStateFile + ".tmp";
        try
        {
            File.WriteAllText(pending, JsonSerializer.Serialize(new { pickerCount, nativeHandle, status }));
            File.Move(pending, hostStateFile, true);
        }
        catch (IOException) { } // The parent can briefly be reading the previous state on Windows.
    }

    public static int Run(bool waitForFocus)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Edge picker smoke tests require Windows.");
        var edge = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft", "Edge", "Application", "msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft", "Edge", "Application", "msedge.exe")
        }.FirstOrDefault(File.Exists) ?? throw new InvalidOperationException("Microsoft Edge is not installed.");
        var fixture = Path.Combine(Path.GetTempPath(), "Fylr-edge-picker-" + Guid.NewGuid().ToString("N"));
        var profile = Path.Combine(fixture, "profile");
        var files = Path.Combine(fixture, "files");
        Directory.CreateDirectory(files);
        Directory.CreateDirectory(profile);
        File.WriteAllText(Path.Combine(files, "existing file.txt"), "Fylr local fixture");
        File.WriteAllText(Path.Combine(files, "Unicode-ملف.txt"), "Fylr local fixture");
        var title = "Fylr Edge picker fixture " + Guid.NewGuid().ToString("N");
        var html = Path.Combine(fixture, "upload.html");
        File.WriteAllText(html, "<!doctype html><meta charset='utf-8'><title>" + title + "</title>" +
            "<style>body{font:18px sans-serif;padding:40px}label{display:block;margin:25px}input{padding:12px}</style>" +
            "<h1>Local file picker test</h1><p>No files leave this computer.</p>" +
            "<label>Any file <input id='any' type='file'></label>" +
            "<label>Text file <input id='text' type='file' accept='.txt'></label>" +
            "<label>Multiple files <input id='multi' type='file' multiple></label>" +
            "<label>Cancel <input id='cancel' type='file'></label>");
        var start = new ProcessStartInfo(edge) { UseShellExecute = false };
        foreach (var argument in new[] { "--user-data-dir=" + profile, "--remote-debugging-port=0", "--no-first-run",
            "--no-default-browser-check", "--new-window", "--window-size=1100,800", new Uri(html).AbsoluteUri })
            start.ArgumentList.Add(argument);
        using var launched = Process.Start(start)!;
        Process? host = null;
        Process? browser = null;
        Cdp? cdp = null;
        try
        {
            var portFile = Path.Combine(profile, "DevToolsActivePort");
            Wait(() => File.Exists(portFile) && File.ReadAllLines(portFile).Length >= 2, "Edge did not expose its isolated test endpoint.");
            var port = int.Parse(File.ReadAllLines(portFile)[0]);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            JsonElement page = default;
            Wait(() =>
            {
                using var listing = JsonDocument.Parse(http.GetStringAsync("http://127.0.0.1:" + port + "/json/list").GetAwaiter().GetResult());
                var match = listing.RootElement.EnumerateArray().FirstOrDefault(item =>
                    item.GetProperty("type").GetString() == "page" && item.GetProperty("url").GetString() == new Uri(html).AbsoluteUri);
                if (match.ValueKind == JsonValueKind.Undefined) return false;
                page = match.Clone();
                return true;
            }, "Edge did not load the local fixture page.");
            cdp = new Cdp(page.GetProperty("webSocketDebuggerUrl").GetString()!);
            cdp.Call("Page.bringToFront", new { });
            IntPtr browserWindow = IntPtr.Zero;
            Wait(() => (browserWindow = FindWindow(0, title)) != IntPtr.Zero, "The isolated Edge window was not found.");
            GetWindowThreadProcessId(browserWindow, out var browserId);
            browser = Process.GetProcessById((int)browserId);
            var stateFile = Path.Combine(fixture, "watcher-state.json");
            var hostStart = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
            if (Path.GetFileNameWithoutExtension(Environment.ProcessPath!).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                hostStart.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
            foreach (var value in new[] { "--edge-watcher", browserId.ToString(), browserWindow.ToInt64().ToString(), edge, stateFile })
                hostStart.ArgumentList.Add(value);
            host = Process.Start(hostStart)!;
            Wait(() => File.Exists(stateFile), "The Fylr test watcher did not start.");
            var expectedCount = 0;
            foreach (var id in new[] { "any", "text", "multi", "cancel" })
            {
                cdp.Call("Page.bringToFront", new { });
                SetForegroundWindow(browserWindow);
                if (waitForFocus && GetForegroundWindow() != browserWindow)
                {
                    Console.WriteLine("Bring the isolated window to the foreground for the " + id + " case: " + title);
                    Wait(() => GetForegroundWindow() == browserWindow,
                        () => "The isolated Edge window did not regain foreground focus.", timeoutMilliseconds: 90000);
                }
                var point = cdp.Evaluate("(()=>{let r=document.getElementById('" + id + "').getBoundingClientRect();return {x:r.x+30,y:r.y+r.height/2}})()");
                var x = point.GetProperty("x").GetDouble();
                var y = point.GetProperty("y").GetDouble();
                cdp.Call("Input.dispatchMouseEvent", new { type = "mousePressed", x, y, button = "left", buttons = 1, clickCount = 1 });
                cdp.Call("Input.dispatchMouseEvent", new { type = "mouseReleased", x, y, button = "left", buttons = 0, clickCount = 1 });
                IntPtr pickerWindow = IntPtr.Zero;
                Wait(() => (pickerWindow = FindWindow(host.Id, "with Fylr")) != IntPtr.Zero,
                    () => id + ": the real Edge chooser did not become a Fylr picker. " + ReadStatus(stateFile) +
                        $" Browser window foreground={GetForegroundWindow() == browserWindow}; " +
                        $"fixture chooser foreground={IsFixtureDialog(GetForegroundWindow(), browserWindow, browserId, edge)}.");
                expectedCount++;
                Wait(() =>
                {
                    using var state = JsonDocument.Parse(File.ReadAllText(stateFile));
                    return state.RootElement.GetProperty("pickerCount").GetInt32() >= expectedCount;
                }, "The watcher did not report the browser request.");
                IntPtr original;
                using (var state = JsonDocument.Parse(File.ReadAllText(stateFile)))
                {
                    Check(state.RootElement.GetProperty("pickerCount").GetInt32() == expectedCount, "The browser request was not detected exactly once.");
                    original = (IntPtr)state.RootElement.GetProperty("nativeHandle").GetInt64();
                }
                Check(IsFixtureDialog(original, browserWindow, browserId, edge), "The watcher did not preserve the originating Edge dialog identity.");
                var root = AutomationElement.FromHandle(pickerWindow);
                if (id == "cancel")
                {
                    Invoke(Find(root, "FylrPickerCancel"));
                    Wait(() => FindWindow(host.Id, "with Fylr") == IntPtr.Zero, "Cancel did not close the Fylr picker.");
                    Wait(() => !IsWindow(original), () => "Cancel did not close Edge's native picker. " + ReadStatus(stateFile));
                    Check(cdp.Evaluate("document.getElementById('cancel').files.length").GetInt32() == 0, "Cancel selected a file in Edge.");
                }
                else
                {
                    Wait(() => Find(root, "FylrPickerAccept").Current.IsEnabled, "Fylr did not finish loading its initial folder.");
                    Invoke(Find(root, "FylrPickerGo"));
                    AutomationElement? path = null;
                    Wait(() => (path = FindOptional(root, "FylrPickerPath")) != null, "Fylr did not reveal the editable path.");
                    ((ValuePattern)path!.GetCurrentPattern(ValuePattern.Pattern)).SetValue(files);
                    Invoke(Find(root, "FylrPickerGo"));
                    var expected = id == "multi" ? new[] { "existing file.txt", "Unicode-ملف.txt" } : new[] { "existing file.txt" };
                    foreach (var name in expected)
                    {
                        AutomationElement? row = null;
                        Wait(() => (row = FindRow(root, name)) != null, "Fylr did not show the fixture file.");
                        var selection = (SelectionItemPattern)row!.GetCurrentPattern(SelectionItemPattern.Pattern);
                        if (name == expected[0]) selection.Select();
                        else selection.AddToSelection();
                    }
                    Invoke(Find(root, "FylrPickerAccept"));
                    Wait(() => FindWindow(host.Id, "with Fylr") == IntPtr.Zero, "Fylr did not finish selection.");
                    Wait(() => !IsWindow(original), () => "Edge's native picker did not accept the selected path. " + ReadStatus(stateFile));
                    Wait(() => cdp.Evaluate("Array.from(document.getElementById('" + id + "').files,f=>f.name)")
                        .EnumerateArray().Select(value => value.GetString()!).Order().SequenceEqual(expected.Order()),
                        "Edge received different files from those selected in Fylr.");
                }
                Console.WriteLine("PASS: Edge " + id + " picker through the real watcher and Fylr UI.");
            }
            Console.WriteLine("PASS: 4 Edge end-to-end scenarios. The page remained local; no upload was performed.");
            return 0;
        }
        finally
        {
            if (host != null)
            {
                if (!host.HasExited) host.Kill(entireProcessTree: true);
                host.WaitForExit(3000);
                host.Dispose();
            }
            try { cdp?.Call("Browser.close", new { }); } catch (Exception) { }
            cdp?.Dispose();
            if (browser != null)
            {
                if (!browser.HasExited && !browser.WaitForExit(3000)) browser.Kill(entireProcessTree: true);
                browser.Dispose();
            }
            if (!launched.HasExited && !launched.WaitForExit(1000)) launched.Kill(entireProcessTree: true);
            for (var attempt = 0; attempt < 20; attempt++)
            {
                try { Directory.Delete(fixture, true); break; }
                catch (IOException) { Thread.Sleep(100); }
                catch (UnauthorizedAccessException) { Thread.Sleep(100); }
            }
        }
    }

    static string ReadStatus(string path)
    {
        try { using var state = JsonDocument.Parse(File.ReadAllText(path)); return state.RootElement.GetProperty("status").GetString() ?? ""; }
        catch (Exception error) when (error is IOException or JsonException) { return ""; }
    }

    static bool IsFixtureDialog(IntPtr dialog, IntPtr browserWindow, uint browserId, string edgePath)
    {
        if (GetWindowThreadProcessId(browserWindow, out var liveBrowser) == 0 || liveBrowser != browserId ||
            GetWindowThreadProcessId(dialog, out var dialogProcess) == 0) return false;
        var owner = dialog;
        for (var depth = 0; depth < 16; depth++)
        {
            owner = GetWindow(owner, OwnerWindow);
            if (owner == IntPtr.Zero) break;
            if (owner != browserWindow) continue;
            try
            {
                using var process = Process.GetProcessById((int)dialogProcess);
                return string.Equals(process.MainModule?.FileName, edgePath, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception)
            { return false; }
        }
        return false;
    }

    static AutomationElement Find(AutomationElement root, string id) => FindOptional(root, id)
        ?? throw new InvalidOperationException("Missing Fylr control: " + id);
    static AutomationElement? FindOptional(AutomationElement root, string id) => root.FindFirst(TreeScope.Descendants,
        new PropertyCondition(AutomationElement.AutomationIdProperty, id));
    static AutomationElement? FindRow(AutomationElement root, string name) => root.FindFirst(TreeScope.Descendants,
        new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
            new PropertyCondition(AutomationElement.NameProperty, name)));
    static void Invoke(AutomationElement button) => ((InvokePattern)button.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    static void Wait(Func<bool> predicate, string message) => Wait(predicate, () => message);
    static void Wait(Func<bool> predicate, Func<string> message, int timeoutMilliseconds = 15000)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.ElapsedMilliseconds < timeoutMilliseconds)
        {
            try { if (predicate()) return; }
            catch (Exception error) when (error is IOException or HttpRequestException or ElementNotAvailableException) { }
            Thread.Sleep(60);
        }
        throw new InvalidOperationException(message());
    }
    static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

    static IntPtr FindWindow(int process, string title)
    {
        var match = IntPtr.Zero;
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var owner);
            if (!IsWindowVisible(window) || (process != 0 && owner != process)) return true;
            var text = new StringBuilder(512);
            GetWindowTextW(window, text, text.Capacity);
            if (text.ToString().Contains(title, StringComparison.Ordinal)) match = window;
            return match == IntPtr.Zero;
        }, IntPtr.Zero);
        return match;
    }
    sealed class Cdp : IDisposable
    {
        readonly ClientWebSocket socket = new();
        int nextId;
        public Cdp(string endpoint)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            socket.ConnectAsync(new Uri(endpoint), timeout.Token).GetAwaiter().GetResult();
        }
        public JsonElement Call(string method, object arguments) => Send(method, arguments).GetAwaiter().GetResult();
        public JsonElement Evaluate(string expression) => Call("Runtime.evaluate", new { expression, returnByValue = true })
            .GetProperty("result").GetProperty("value");
        async Task<JsonElement> Send(string method, object arguments)
        {
            var id = ++nextId;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var payload = JsonSerializer.SerializeToUtf8Bytes(new { id, method, @params = arguments });
            await socket.SendAsync(new ArraySegment<byte>(payload), WebSocketMessageType.Text, true, timeout.Token);
            var buffer = new byte[32768];
            while (true)
            {
                using var message = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), timeout.Token);
                    if (result.MessageType == WebSocketMessageType.Close) throw new IOException("Edge closed the test endpoint.");
                    message.Write(buffer, 0, result.Count);
                    if (message.Length > 2 * 1024 * 1024) throw new IOException("Unexpectedly large Edge test response.");
                } while (!result.EndOfMessage);
                using var document = JsonDocument.Parse(message.ToArray());
                if (!document.RootElement.TryGetProperty("id", out var responseId) || responseId.GetInt32() != id) continue;
                if (document.RootElement.TryGetProperty("error", out _)) throw new InvalidOperationException("Edge rejected the test command " + method + ".");
                return document.RootElement.GetProperty("result").Clone();
            }
        }
        public void Dispose() => socket.Dispose();
    }
    delegate bool WindowProc(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowProc callback, IntPtr parameter);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr window, StringBuilder text, int capacity);
}
