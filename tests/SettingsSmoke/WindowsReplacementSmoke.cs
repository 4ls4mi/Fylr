using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using Fylr;
using Microsoft.Win32;

internal static class WindowsReplacementSmoke
{
    internal static void Run()
    {
        CheckShortcutPress();
        CheckDirectPicker();
        using var fixture = new Fixture();
        fixture.VerifyStartupValueRemoval();
        fixture.VerifyBackupKeepsReplacementState();
        Require(fixture.Inspect().IsChecked == false, "A fresh profile must show Off.");

        fixture.CancelApproval = true;
        var canceledOn = fixture.Click();
        Require(!canceledOn.Applied && fixture.Inspect().IsChecked == false && fixture.AllPerUser(false),
            "Canceling enable did not restore all per-user registrations and switch state.");
        Require(fixture.Reload().WindowsReplacementEnabled == false, "Canceling enable saved a new setting.");
        Require(fixture.Changes[fixture.IndexOfApproval + 1] == "native file dialogs:off", "Rollback did not run in reverse order.");

        fixture.CancelApproval = false;
        var on = fixture.Click();
        Require(on is { Applied: true, Saved: true } && fixture.Inspect().IsChecked == true &&
            fixture.AllPerUser(true) && fixture.TaskActive, "Turning On missed an available replacement.");
        Require(fixture.Changes[^1] == "task manager:on", "The privileged operation must follow per-user registration.");
        Require(fixture.Reload() is { WindowsReplacementEnabled: true, UseFylrForOpenDialogs: null, ReplaceWindowsFileDialogs: null },
            "On did not persist as a single setting.");

        fixture.CancelApproval = true;
        var canceledOff = fixture.Click();
        Require(!canceledOff.Applied && fixture.Inspect().IsChecked == true && fixture.AllPerUser(true) && fixture.TaskActive,
            "Canceling disable did not restore the active replacements.");
        Require(fixture.Reload().WindowsReplacementEnabled == true, "Canceling disable overwrote the saved On setting.");

        fixture.CancelApproval = false;
        var off = fixture.Click();
        Require(off is { Applied: true, Saved: true } && fixture.Inspect().IsChecked == false &&
            fixture.AllPerUser(false) && !fixture.TaskActive, "Turning Off left a registered replacement.");
        Require(fixture.Reload().WindowsReplacementEnabled == false, "Off did not survive preference reload.");

        fixture.SetLegacyMixedState();
        Require(fixture.Inspect() is { IsChecked: null, NeedsAttention: true } mixed &&
            mixed.Message.Contains("Task Manager replacement needs repair", StringComparison.Ordinal),
            "Legacy partial registration must show a mixed state and identify Task Manager.");
        fixture.CancelApproval = true;
        var canceledLegacy = fixture.Click();
        Require(!canceledLegacy.Applied && fixture.Inspect().IsChecked == null && fixture.HasLegacyFolderSelection &&
            fixture.LegacyTask && fixture.Reload().UseFylrForOpenDialogs == true &&
            fixture.Changes[fixture.IndexOfApproval] == "task manager:on" &&
            canceledLegacy.Message.Contains("Task Manager", StringComparison.Ordinal),
            "Canceling a mixed-state repair did not preserve the earlier settings or identify the failing step.");
        fixture.CancelApproval = false;
        var repaired = fixture.ToggleWithAutomation();
        Require(repaired is { Applied: true, Saved: true } && !fixture.LegacyTask && fixture.Inspect().IsChecked == true &&
            fixture.AllPerUser(true) && fixture.TaskActive && fixture.Reload().WindowsReplacementEnabled == true,
            "Activating the mixed switch through accessibility did not repair the legacy state and finish enabling.");
        Require(fixture.Click().Applied, "The fixture could not restore Off after repairing the mixed state.");

        fixture.SetLegacyMixedState();
        fixture.CancelApproval = true;
        var canceledRestore = fixture.RestoreWindows();
        Require(!canceledRestore.Applied && fixture.LegacyTask && fixture.HasLegacyFolderSelection &&
            fixture.Changes[fixture.IndexOfApproval] == "task manager:off",
            "Canceling the explicit mixed-state restore lost a legacy registration or asked to enable Task Manager.");
        fixture.CancelApproval = false;
        var legacy = fixture.RestoreWindows();
        Require(legacy.Applied && !fixture.LegacyTask && fixture.Inspect().IsChecked == false && fixture.AllPerUser(false) &&
            fixture.Reload().WindowsReplacementEnabled == false,
            "The explicit mixed-state restore did not clear legacy Task Manager ownership and other partial registrations.");

        fixture.ForeignTask = true;
        var refused = fixture.Click();
        Require(!refused.Applied && fixture.Changes.Count == 0 && fixture.ForeignTask,
            "A foreign Task Manager registration was disturbed.");
        fixture.ForeignTask = false;

        fixture.FailNetworkChange = true;
        var failed = fixture.Click();
        Require(!failed.Applied && fixture.AllPerUser(false) && fixture.IndexOfApproval == -1 &&
            fixture.Reload().WindowsReplacementEnabled == false &&
            failed.Message.Contains("replacement for Network Connections", StringComparison.Ordinal),
            "A per-user failure did not identify the failed integration or undo every attempted step before requesting approval.");
        fixture.FailNetworkChange = false;

        fixture.ControlPanelAvailable = false;
        var partial = fixture.Click();
        Require(partial is { Applied: true, Saved: true } && fixture.Inspect() is { IsChecked: true } &&
            fixture.Inspect().Message.Contains("Unavailable on this PC: Control Panel (Start)", StringComparison.Ordinal),
            "An unavailable optional shortcut prevented enabling or was hidden from status.");
        Require(fixture.Click().Applied, "The fixture could not restore Off after enabling the available replacements.");
        fixture.FailPreferencesSave = true;
        var unsaved = fixture.Click();
        Require(unsaved is { Applied: true, Saved: false } && fixture.Inspect().IsChecked == true &&
            fixture.Reload().WindowsReplacementEnabled == false,
            "A preferences write failure did not preserve the active switch state for retry.");
        fixture.FailPreferencesSave = false;
        Require(fixture.Click() is { Applied: true, Saved: true }, "The fixture could not restore Off after a preferences write failure.");
        Console.WriteLine("Windows replacement switch passed On, Off, accessible mixed-state repair, explicit mixed-state restore, persistence, canceled approval, rollback, unavailable shortcuts and foreign ownership.");
    }

    static void CheckShortcutPress()
    {
        var press = new WindowsExplorerShortcut.ShortcutPress();
        var opens = 0;
        bool Open() { opens++; return true; }
        Require(press.Handle(false, Open) && press.Handle(false, Open) && opens == 1,
            "The Win+E chord did not suppress key repeat or opened more than once.");
        Require(press.Handle(true, Open) && !press.Handle(true, Open),
            "Only the matching key release should be suppressed.");
        Require(!press.Handle(false, () => false) && !press.Handle(false, Open) && !press.Handle(true, Open) && opens == 1,
            "A plain E press or an unavailable Win+E route was swallowed.");
        Require(press.Handle(false, Open) && opens == 2, "A second Win+E chord did not open Fylr.");
        Console.WriteLine("Win+E press, repeat, release and pass-through checks passed.");
    }

    static void CheckDirectPicker()
    {
        const string variable = "FYLR_DIALOG_PIPE";
        var previous = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, "Fylr-direct-smoke-" + Guid.NewGuid().ToString("N"));
        try
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            bool reachedDirectly = false, wasBusy = false, dispatcherReady = false;
            var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finishFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            FileDialogServer? active = null;
            using var server = new FileDialogServer(dispatcher, async request =>
            {
                if (request.Title == "Second picker fixture") return "cancel";
                reachedDirectly = request is { Kind: "open", Title: "Direct picker fixture" };
                wasBusy = active?.IsBusy == true;
                firstEntered.TrySetResult();
                await finishFirst.Task;
                return "windows";
            });
            active = server;
            server.Start();
            var pipeName = FileDialogServer.PipeName();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            async Task<string?> SendRequest(string title)
            {
                using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await client.ConnectAsync(timeout.Token);
                await client.WriteAsync(Encoding.UTF8.GetBytes($"kind\topen\ntitle\t{title}\n\n"), timeout.Token);
                using var reader = new StreamReader(client, Encoding.UTF8);
                return await reader.ReadLineAsync(timeout.Token);
            }
            var reply = Task.Run(async () =>
            {
                var first = SendRequest("Direct picker fixture");
                try
                {
                    await firstEntered.Task.WaitAsync(timeout.Token);
                    await dispatcher.InvokeAsync(() => dispatcherReady = active.IsBusy, DispatcherPriority.Normal, timeout.Token).Task;
                    Require(await SendRequest("Second picker fixture") == "cancel" && !first.IsCompleted,
                        "A pending picker request blocked or received the result of a second picker.");
                }
                finally { finishFirst.TrySetResult(); }
                return await first;
            });
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Send, dispatcher) { Interval = TimeSpan.FromSeconds(6) };
            timer.Tick += (_, _) => frame.Continue = false;
            _ = reply.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)), TaskScheduler.Default);
            timer.Start();
            Dispatcher.PushFrame(frame);
            timer.Stop();
            Require(reply.IsCompleted && reply.GetAwaiter().GetResult() == "windows" && reachedDirectly && wasBusy && dispatcherReady,
                "The picker listener did not answer its first request directly or preserve the explicit Windows handoff.");
            Console.WriteLine("A pending direct picker request kept the dispatcher and a second picker request responsive.");
        }
        finally { Environment.SetEnvironmentVariable(variable, previous); }
    }

    static void Require(bool pass, string message)
    {
        if (!pass) throw new InvalidOperationException(message);
    }

    sealed class Fixture : IDisposable
    {
        static readonly MethodInfo ClickMethod = typeof(CheckBox).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!;
        const string Classes = @"Software\Classes";
        readonly string registryPath = @"Software\Fylr.ReplacementSmoke." + Guid.NewGuid().ToString("N");
        readonly string temp = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "Fylr-ReplacementSmoke-" + Guid.NewGuid().ToString("N")));
        readonly RegistryKey user;
        readonly string launcher;
        readonly string shortcut;
        readonly string settingsPath;
        readonly Preferences prefs = new() { WindowsReplacementEnabled = false };
        readonly WindowsReplacement operation;
        readonly WindowsReplacement.Step[] perUser;
        readonly CheckBox toggle;
        readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        TaskCompletionSource<WindowsReplacement.Result>? completion;
        bool controlPanel, explorer, explorerShortcut, recycleBin, network, dialogs;
        public bool TaskActive, LegacyTask, ForeignTask, CancelApproval, FailNetworkChange, FailPreferencesSave, ControlPanelAvailable = true;
        public List<string> Changes { get; } = [];
        public int IndexOfApproval => Changes.FindIndex(change => change.StartsWith("task manager:", StringComparison.Ordinal));
        public bool HasLegacyFolderSelection => FolderAssociation.WantsIntegration(user, launcher);

        public Fixture()
        {
            user = Registry.CurrentUser.CreateSubKey(registryPath);
            Directory.CreateDirectory(temp);
            launcher = Path.Combine(temp, "Fylr.exe");
            File.WriteAllBytes(launcher, []);
            shortcut = Path.Combine(temp, "Fylr fixture hotkey.lnk");
            settingsPath = Path.Combine(temp, "settings.json");
            FylrWindow.WritePreferences(prefs, settingsPath);

            perUser =
            [
                new("folders, drives and This PC", FolderMatches,
                    wanted => { Record("folders", wanted); FolderAssociation.SetUserIntegration(user, launcher, wanted); },
                    CaptureRollback: () => FolderAssociation.CaptureRollback(user, launcher, useMergedClasses: false)),
                Simulated("Control Panel (Start)", () => controlPanel, wanted => controlPanel = wanted, () => ControlPanelAvailable),
                Simulated("File Explorer (Start)", () => explorer, wanted => explorer = wanted),
                new("Ctrl+Alt+E", wanted => ControlPanelStartShortcut.HasBrowserHotkeyAt(launcher, shortcut) == wanted,
                    wanted => { Record("hotkey", wanted); ControlPanelStartShortcut.SetBrowserHotkeyAt(launcher, shortcut, wanted); }),
                Simulated("Win+E", () => explorerShortcut, wanted => explorerShortcut = wanted),
                Simulated("Desktop Recycle Bin", () => recycleBin, wanted => recycleBin = wanted),
                Simulated("Network Connections", () => network, wanted =>
                {
                    network = wanted;
                    if (wanted && FailNetworkChange) throw new IOException("Simulated error after a partial write.");
                }),
                Simulated("native file dialogs", () => dialogs, wanted => dialogs = wanted)
            ];
            operation = new WindowsReplacement(perUser,
                new(() => TaskActive, () => TaskActive || LegacyTask, () => ForeignTask, ChangeTaskManager));
            toggle = WindowsReplacement.CreateSwitch(Change);
        }

        async Task Change(bool wanted)
        {
            try
            {
                var result = await operation.Apply(wanted, prefs, settings =>
                {
                    if (FailPreferencesSave) throw new IOException("Simulated preferences write failure.");
                    FylrWindow.WritePreferences(settings, settingsPath);
                });
                completion!.SetResult(result);
            }
            catch (Exception error) { completion!.SetException(error); }
        }

        bool FolderMatches(bool wanted)
        {
            using var classes = user.OpenSubKey(Classes);
            return wanted ? classes != null && FolderAssociation.IsEnabled(classes, launcher)
                : !FolderAssociation.WantsIntegration(user, launcher) &&
                    (classes == null || !FolderAssociation.HasRegistration(classes, launcher));
        }

        WindowsReplacement.Step Simulated(string name, Func<bool> active, Action<bool> change, Func<bool>? available = null) =>
            new(name, wanted => active() == wanted, wanted => { Record(name, wanted); change(wanted); }, available);

        void Record(string name, bool enabled) => Changes.Add(name + (enabled ? ":on" : ":off"));

        async Task<int> ChangeTaskManager(bool wanted)
        {
            Record("task manager", wanted);
            await Task.Yield();
            if (CancelApproval) throw new Win32Exception(1223, "Administrator approval was canceled.");
            TaskActive = wanted;
            LegacyTask = false;
            return 0;
        }

        public WindowsReplacement.State Inspect() => operation.Inspect(prefs.WindowsReplacementEnabled ?? FolderAssociation.WantsIntegration(user, launcher));
        public bool AllPerUser(bool wanted) => perUser.All(step => step.Matches(wanted));
        public Preferences Reload() => JsonSerializer.Deserialize<Preferences>(File.ReadAllText(settingsPath))!;

        public void VerifyStartupValueRemoval()
        {
            const string path = "StartupEntriesTest", name = "Test [startup]", command = @"%SystemRoot%\example.exe --fixture";
            using var registration = user.CreateSubKey(path);
            registration.SetValue(name, command, RegistryValueKind.ExpandString);
            registration.SetValue("Unrelated", 1);
            Require(!TaskManagerSystem.RemoveStartupValue(user, path, name, command + " --different"),
                "A stale startup entry was changed.");
            Require(TaskManagerSystem.RemoveStartupValue(user, path, name, command) && registration.GetValue(name) == null &&
                registration.GetValue("Unrelated") is 1, "Removing a startup entry did not preserve its neighbors.");
            Console.WriteLine("Exact startup value removal preserved neighboring values and rejected a changed command.");
        }

        public void VerifyBackupKeepsReplacementState()
        {
            var backup = Path.Combine(temp, "external" + PreferencesBackup.Extension);
            var source = new Preferences { WindowsReplacementEnabled = true, UseFylrForOpenDialogs = true, FontScale = 125 };
            var snapshot = PreferencesBackup.Snapshot(source);
            Require(snapshot.WindowsReplacementEnabled == null && snapshot.UseFylrForOpenDialogs == null,
                "A portable settings backup exported local replacement consent.");
            PreferencesBackup.Export(backup, temp, snapshot);
            PreferencesBackup.Schedule(backup, temp);
            PreferencesBackup.ApplyScheduled(temp, settingsPath);
            Require(Reload() is { WindowsReplacementEnabled: false, UseFylrForOpenDialogs: null, FontScale: 125 },
                "Restoring preferences changed the live machine's replacement choice.");
            Console.WriteLine("Preferences backup imported appearance settings and preserved local Windows replacement consent.");
        }

        public void SetLegacyMixedState()
        {
            FolderAssociation.SetUserIntegration(user, launcher, true);
            using (var classes = user.OpenSubKey(Classes, true)!) FolderAssociation.SetEnabled(classes, launcher, false);
            prefs.WindowsReplacementEnabled = null;
            prefs.UseFylrForOpenDialogs = true;
            prefs.ReplaceWindowsFileDialogs = false;
            prefs.OpenDesktopRecycleBinInFylr = false;
            prefs.OpenNetworkConnectionsInFylr = false;
            FylrWindow.WritePreferences(prefs, settingsPath);
            LegacyTask = true;
        }

        public WindowsReplacement.Result Click() => RunAction(() => ClickMethod.Invoke(toggle, null));

        public WindowsReplacement.Result ToggleWithAutomation() => RunAction(() =>
        {
            var provider = (IToggleProvider)new CheckBoxAutomationPeer(toggle).GetPattern(PatternInterface.Toggle);
            Require(provider.ToggleState == ToggleState.Indeterminate, "Accessibility did not expose the mixed state.");
            provider.Toggle();
        });

        public WindowsReplacement.Result RestoreWindows() => RunAction(() => _ = Change(false));

        WindowsReplacement.Result RunAction(Action activate)
        {
            Changes.Clear();
            toggle.IsChecked = Inspect().IsChecked;
            completion = new TaskCompletionSource<WindowsReplacement.Result>();
            var previousContext = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            try
            {
                activate();
                if (!completion.Task.IsCompleted)
                {
                    var frame = new DispatcherFrame();
                    var timer = new DispatcherTimer(DispatcherPriority.Send, dispatcher) { Interval = TimeSpan.FromSeconds(5) };
                    timer.Tick += (_, _) => frame.Continue = false;
                    timer.Start();
                    _ = completion.Task.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)), TaskScheduler.Default);
                    Dispatcher.PushFrame(frame);
                    timer.Stop();
                }
                Require(completion.Task.IsCompleted, "The replacement switch did not complete.");
                return completion.Task.GetAwaiter().GetResult();
            }
            finally { SynchronizationContext.SetSynchronizationContext(previousContext); }
        }

        public void Dispose()
        {
            user.Dispose();
            Registry.CurrentUser.DeleteSubKeyTree(registryPath, false);
            if (Path.GetDirectoryName(temp) == Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) && Directory.Exists(temp))
                Directory.Delete(temp, recursive: true);
        }
    }
}
