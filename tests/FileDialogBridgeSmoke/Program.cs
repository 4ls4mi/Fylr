using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Windows.Forms;

// Native, cross-process integration tests. Run on an interactive Windows desktop with Fylr exited:
// dotnet run --project tests/FileDialogBridgeSmoke
// Every native dialog and every temporary path belongs to this test, never to another application.
internal static class Program
{
    static readonly Assembly Desktop = Assembly.Load("Fylr.Desktop");
    static readonly Type NativeDialog = Desktop.GetType("Fylr.WindowsOpenDialog", true)!;
    static readonly Type HiddenDialog = Desktop.GetType("Fylr.HiddenOpenDialog", true)!;
    const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--restore-hidden-open-dialog")
            return (int)HiddenDialog.GetMethod("RunRestoreGuard", Static)!.Invoke(null, [args])!;
        if (args.Length > 0 && args[0] == "--host") return Host(args);
        if (args.Length > 0 && args[0] == "--edge-watcher") return EdgePickerSmoke.Host(args);
        if (args is ["--edge"] or ["--edge", "--wait-for-focus"]) return EdgePickerSmoke.Run(args.Length == 2);
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("These tests need an interactive Windows desktop.");
        CheckFolderPickerLabels();
        var folder = Path.Combine(Path.GetTempPath(), "Fylr-picker-smoke-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var first = Path.Combine(folder, "existing file.txt");
            var second = Path.Combine(folder, "Unicode-ملف.txt");
            File.WriteAllText(first, "test fixture");
            File.WriteAllText(second, "test fixture");
            Run("localized Open", "open", "فتح", false, [first]);
            Run("renamed Upload", "open", "Upload…", false, [second]);
            Run("unfiltered native Open", "unfiltered", "Open", false, [first]);
            Run("legacy Open", "legacy", "Open", false, [first]);
            Run("multiple files", "multiple", "Attach", false, [first, second]);
            var newFile = Path.Combine(folder, "new document.txt");
            Run("Save new filename", "save", "Save", false, [newFile]);
            Check(!File.Exists(newFile), "Choosing a save path created a file prematurely.");
            Run("Save overwrite remains native", "save", "Save", true, [first]);
            Run("recovery restores native picker", "guard", "Open", false, [first]);
            Run("ordinary OK/Cancel dialog rejected", "ordinary", "OK", false, []);
            var chosenFolder = Path.Combine(folder, "chosen folder");
            Directory.CreateDirectory(chosenFolder);
            Run("native folder picker", "folder", "Select Folder", false, [chosenFolder]);
            Console.WriteLine("PASS: 10 native file-dialog bridge scenarios.");
            return 0;
        }
        finally { Directory.Delete(folder, true); }

        void Run(string name, string mode, string caption, bool expectPrompt, string[] paths)
        {
            var title = "Fylr smoke " + Guid.NewGuid().ToString("N");
            var resultPath = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".json");
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
            if (Path.GetFileNameWithoutExtension(Environment.ProcessPath!).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
            foreach (var arg in new[] { "--host", mode, title, folder, resultPath }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            IntPtr window = IntPtr.Zero;
            try
            {
                Wait(() =>
                {
                    window = FindWindowW("#32770", title);
                    return window != IntPtr.Zero && IsWindowVisible(window) && IsWindowEnabled(window);
                }, name + ": the native dialog did not become visible and ready.");
                var thread = GetWindowThreadProcessId(window, out var owner);
                Check(owner == process.Id, name + ": wrong dialog owner.");
                IntPtr accept = IntPtr.Zero;
                Wait(() => (accept = GetDlgItem(window, 1)) != IntPtr.Zero, name + ": the native action button was not created.");
                Check(SetWindowTextW(accept, caption), name + ": could not set test caption.");
                var activationGranted = SetForegroundWindow(window);
                Wait(() => GetForegroundWindow() == window, () => name + ": the fixture did not become foreground. " +
                    $"Foreground request granted={activationGranted}; {DescribeFocus(window, process.Id)}.");
                if (mode == "ordinary")
                {
                    Check(NativeDialog.GetMethod("Inspect", Static)!.Invoke(null, [window, thread]) == null,
                        "An ordinary OK/Cancel dialog was mistaken for a file picker.");
                    PostMessageW(window, 0x0111, (IntPtr)2, GetDlgItem(window, 2));
                    Check(process.WaitForExit(2000), "The ordinary-dialog fixture did not close.");
                    Console.WriteLine("PASS: " + name);
                    return;
                }
                object? request = null;
                object? inspection = null;
                var inspectWithStatus = NativeDialog.GetMethod("InspectWithStatus", Static)!;
                Wait(() =>
                {
                    inspection = inspectWithStatus.Invoke(null, [window, thread]);
                    request = inspection!.GetType().GetProperty("Dialog")!.GetValue(inspection);
                    return request != null;
                }, () => name + ": supported picker was not recognized (" +
                    (inspection?.GetType().GetProperty("Reason")?.GetValue(inspection) ?? "no diagnostic") + "). " +
                    $"Foreground request granted={activationGranted}; {DescribeFocus(window, process.Id)}.");
                Check((string)NativeDialog.GetProperty("ActionLabel")!.GetValue(request)! == caption,
                    name + ": caller action label was lost.");
                Check((bool)NativeDialog.GetProperty("FolderOnly")!.GetValue(request)! == (mode == "folder"),
                    name + (mode == "folder" ? ": folder picker was treated as a file dialog." : ": file dialog was treated as a folder picker."));
                if (mode == "guard")
                {
                    var hidden = (IDisposable?)HiddenDialog.GetMethod("TryHide", Static)!.Invoke(null, [window]);
                    Check(hidden != null, "Recovery guard failed to start.");
                    Check(!IsWindowVisible(window), "Native picker was not hidden.");
                    hidden!.Dispose();
                    Wait(() => IsWindowVisible(window), "Recovery guard did not restore the picker.");
                    PostMessageW(window, 0x0111, (IntPtr)2, GetDlgItem(window, 2));
                }
                else
                {
                    var submitted = (bool)NativeDialog.GetMethod("Submit", Instance)!.Invoke(request, [paths, CancellationToken.None])!;
                    Check(submitted, name + ": selection was not submitted.");
                    if (expectPrompt)
                    {
                        IntPtr prompt = IntPtr.Zero;
                        Wait(() => (prompt = FindOwnedDialog(process.Id, window)) != IntPtr.Zero,
                            "The native overwrite confirmation was bypassed.");
                        Check(File.ReadAllText(paths[0]) == "test fixture", "Choosing a save path modified the existing file.");
                        // Click the native No button itself. Sending WM_COMMAND to the parent
                        // can be ignored by common-dialog implementations while the prompt is modal.
                        SetForegroundWindow(prompt);
                        var decline = FindButton(prompt, "No");
                        if (decline == IntPtr.Zero) decline = GetDlgItem(prompt, 7); // IDNO
                        Check(decline != IntPtr.Zero, "The native overwrite prompt has no No button.");
                        SendMessageW(decline, 0x00F5, IntPtr.Zero, IntPtr.Zero);
                        Wait(() => !IsWindowVisible(prompt) && IsWindowEnabled(window),
                            "The native picker did not resume after declining overwrite; promptVisible=" +
                            IsWindowVisible(prompt) + ", pickerEnabled=" + IsWindowEnabled(window) + ".");
                        PostMessageW(window, 0x0111, (IntPtr)2, GetDlgItem(window, 2));
                    }
                }
                Wait(() => File.Exists(resultPath), name + ": native caller did not receive a result.");
                Check(process.WaitForExit(2000), name + ": test host did not finish writing its result.");
                var result = JsonSerializer.Deserialize<Result>(File.ReadAllText(resultPath))!;
                if (mode == "guard" || expectPrompt) Check(!result.Accepted, name + ": cancellation was not preserved.");
                else Check(result.Accepted && result.Paths.Order().SequenceEqual(paths.Order()), name + ": caller received different paths.");
                Console.WriteLine("PASS: " + name);
            }
            finally
            {
                if (!process.HasExited)
                {
                    if (window != IntPtr.Zero) PostMessageW(window, 0x0010, IntPtr.Zero, IntPtr.Zero);
                    if (!process.WaitForExit(2000)) process.Kill(entireProcessTree: true);
                }
            }
        }
    }

    static int Host(string[] args)
    {
        Application.EnableVisualStyles();
        var mode = args[1];
        if (mode == "ordinary")
        {
            MessageBox.Show("This is not a file dialog.", args[2], MessageBoxButtons.OKCancel);
            return 0;
        }
        if (mode == "folder")
        {
            // .NET's FolderBrowserDialog shows the Windows IFileOpenDialog with FOS_PICKFOLDERS.
            using var picker = new FolderBrowserDialog { Description = args[2], UseDescriptionForTitle = true, InitialDirectory = args[3] };
            var chosen = picker.ShowDialog() == DialogResult.OK;
            File.WriteAllText(args[4], JsonSerializer.Serialize(new Result(chosen, chosen ? [picker.SelectedPath] : [])));
            return 0;
        }
        using FileDialog dialog = mode == "save" ? new SaveFileDialog { OverwritePrompt = true } :
            new OpenFileDialog { Multiselect = mode == "multiple", AutoUpgradeEnabled = mode != "legacy" };
        dialog.Title = args[2];
        dialog.InitialDirectory = args[3];
        dialog.Filter = mode == "unfiltered" ? "" : "Text files (*.txt)|*.txt|All files (*.*)|*.*";
        dialog.CheckPathExists = true;
        dialog.FileName = "";
        var accepted = dialog.ShowDialog() == DialogResult.OK;
        File.WriteAllText(args[4], JsonSerializer.Serialize(new Result(accepted, accepted ? dialog.FileNames : [])));
        return 0;
    }

    // Pure label rules; needs no desktop, so it runs before the native fixtures.
    static void CheckFolderPickerLabels()
    {
        var looksLikeFolderPicker = NativeDialog.GetMethod("LooksLikeFolderPicker", Static)!;
        (string Label, string Caption, string Title, bool Expected)[] cases =
        [
            ("File name:", "Open", "Open", false),
            ("File or folder:", "Open", "Choose", false),
            ("Folder:", "Select Folder", "Select a folder", true),
            ("", "Select Folder", "", true),
            ("", "", "Choose a folder", true),
            ("", "", "", false),
            // A non-blank label decides alone, even when the caption mentions a folder.
            ("Name:", "Select Folder", "", false),
        ];
        foreach (var (label, caption, title, expected) in cases)
        {
            var actual = (bool)looksLikeFolderPicker.Invoke(null, [label, caption, title])!;
            Check(actual == expected, "LooksLikeFolderPicker(\"" + label + "\", \"" + caption + "\", \"" + title + "\") returned " +
                actual + ", expected " + expected + ".");
        }
        Console.WriteLine("PASS: " + cases.Length + " folder-picker label rules.");
    }

    static IntPtr FindOwnedDialog(int process, IntPtr original)
    {
        var result = IntPtr.Zero;
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var owner);
            if (window != original && owner == process && IsWindowVisible(window) && GetWindow(window, 4) == original)
                result = window;
            return result == IntPtr.Zero;
        }, IntPtr.Zero);
        return result;
    }

    static IntPtr FindButton(IntPtr parent, string caption)
    {
        var result = IntPtr.Zero;
        EnumChildWindows(parent, (window, _) =>
        {
            var className = new StringBuilder(64);
            GetClassNameW(window, className, className.Capacity);
            if (!string.Equals(className.ToString(), "Button", StringComparison.OrdinalIgnoreCase)) return true;
            var label = new StringBuilder(128);
            GetWindowTextW(window, label, label.Capacity);
            if (!string.Equals(label.ToString().Replace("&", "").Trim(), caption, StringComparison.OrdinalIgnoreCase)) return true;
            result = window;
            return false;
        }, IntPtr.Zero);
        return result;
    }

    static void Wait(Func<bool> predicate, string message) => Wait(predicate, () => message);

    static void Wait(Func<bool> predicate, Func<string> message)
    {
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 7000)
        {
            if (predicate()) return;
            Thread.Sleep(25);
        }
        throw new InvalidOperationException(message());
    }

    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    static string DescribeFocus(IntPtr window, int fixtureProcess)
    {
        var foreground = GetForegroundWindow();
        GetWindowThreadProcessId(foreground, out var foregroundProcess);
        return $"fixture foreground={foreground == window}, foreground process is fixture={foregroundProcess == fixtureProcess}, " +
            $"fixture visible={IsWindowVisible(window)}, fixture enabled={IsWindowEnabled(window)}";
    }

    public sealed record Result(bool Accepted, string[] Paths);
    delegate bool WindowProc(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string className, string title);
    [DllImport("user32.dll")] static extern IntPtr GetDlgItem(IntPtr window, int id);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool SetWindowTextW(IntPtr window, string value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr window, StringBuilder text, int maxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr window, StringBuilder className, int maxCount);
    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern IntPtr SendMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowProc callback, IntPtr parameter);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, WindowProc callback, IntPtr parameter);
}
