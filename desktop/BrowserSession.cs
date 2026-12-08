using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    readonly BrowserSession? browserSession;
    FylrWindow IndexHost => browserSession?.IndexHost ?? this;
    FylrWindow UpdateHost => browserSession?.UpdateHost ?? this;
    bool FileActionsPending => browserSession?.HasFileActions ?? (fileActions.CurrentCount == 0);

    void ApplyToBrowsers(Action<FylrWindow> apply)
    {
        if (browserSession == null) apply(this);
        else browserSession.Apply(apply);
    }

    void OpenBrowserWindow(string location)
    {
        if (browserSession != null)
        {
            browserSession.Open(new BrowserActivation(location, null, false));
            return;
        }

        // The live browser always has a session. Keep standalone previews independent.
        var window = new FylrWindow(null, pickerOnly: false, null, restoreTabs: false);
        window.ApplyBrowserActivation(new BrowserActivation(location, null, false));
        window.Show();
    }

    sealed partial class BrowserSession
    {
        readonly Application application;
        readonly List<FylrWindow> windows = [];
        readonly DispatcherTimer preferencesSave;
        readonly ExternalFileDialogs openDialogs;
        readonly Dictionary<string, long> targetLayoutEdits = new(StringComparer.OrdinalIgnoreCase);
        bool preferencesDirty;
        long currentLayoutEdit;
        long lastRememberedLayoutEdit;
        bool exiting;
        int pendingFileActions;
        FylrWindow? parkedWindow;
        public Preferences Preferences { get; } = LoadPreferences();
        public SemaphoreSlim FileActions { get; } = new(1);
        public bool HasFileActions => pendingFileActions > 0;
        public (string[] Paths, bool Move) Clipboard { get; set; } = ([], false);
        public FylrWindow? IndexHost { get; private set; }
        public FylrWindow? UpdateHost { get; private set; }
        public FylrWindow? TrayHost => windows.FirstOrDefault(window => window.trayIcon != null);
        public bool KeepsRunningForFileDialogs => openDialogs.IsRunning;
        public bool DirectFileDialogsRunning => dialogServer != null;
        public string FileDialogStatus => openDialogs.Status;
        public bool WindowsReplacementChangeInProgress { get; private set; }
        public bool CanAutomaticallyRestart => !exiting && !HasFileActions && !openDialogs.IsBusy && !WindowsReplacementChangeInProgress;
        public string UpdateRestartMode => windows.Any(window => window.IsVisible) ? "show" : TrayHost != null ? "tray" : "hidden";
        public FylrWindow? VisibleWindow => windows.FirstOrDefault(window => window.CanShowUpdateInApp && window.IsActive) ??
            windows.LastOrDefault(window => window.CanShowUpdateInApp);

        public BrowserSession(Application application)
        {
            this.application = application;
            openDialogs = new ExternalFileDialogs(application.Dispatcher, dialog =>
            {
                var picker = new FylrWindow(null, pickerOnly: true, this, restoreTabs: false);
                try { return picker.ChooseFilesForExternalDialog(dialog); }
                finally { picker.Close(); }
            });
            if (Preferences.WindowsReplacementEnabled ?? Preferences.UseFylrForOpenDialogs ?? true) openDialogs.Start();
            try
            {
                var startDirectDialogs = Preferences.WindowsReplacementEnabled is true
                    ? ShellDialogReplacement.HasRegistration()
                    : Preferences.WindowsReplacementEnabled == null && Preferences.ReplaceWindowsFileDialogs == true;
                if (startDirectDialogs && InstalledForUpdates)
                {
                    StartDialogServer();
                    SetReplaceDialogsEnabled(true, removeOldCopies: true);
                }
            }
            catch (Exception error) when (IsWindowsReplacementError(error)) { }
            if (Preferences.WindowsReplacementEnabled == true && InstalledForUpdates)
                try { SetWindowsExplorerShortcut(true); }
                catch (Exception error) when (IsWindowsReplacementError(error)) { }
            if (Preferences.WindowsReplacementEnabled == null && InstalledForUpdates)
            {
                // Keep old opt-ins working until the user explicitly changes the combined switch.
                if (Preferences.OpenNetworkConnectionsInFylr ?? true)
                    try { ControlPanelStartShortcut.SetNetworkConnections(FolderLauncher, true); }
                    catch (Exception error) when (IsWindowsReplacementError(error)) { }
                if (Preferences.OpenDesktopRecycleBinInFylr ?? true)
                    try { ControlPanelStartShortcut.SetDesktopRecycleBin(FolderLauncher, DataDirectory, true); }
                    catch (Exception error) when (IsWindowsReplacementError(error)) { }
            }
            preferencesSave = new DispatcherTimer(DispatcherPriority.Background, application.Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(350)
            };
            preferencesSave.Tick += (_, _) => FlushPreferences();
            application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            application.SessionEnding += (_, _) =>
            {
                exiting = true;
                openDialogs.Stop();
                SetWindowsExplorerShortcut(false);
                foreach (var window in windows) window.FlushPendingWindowLayout();
                FlushPreferences();
                foreach (var window in windows) window.sessionEnding = true;
                if (windows.LastOrDefault(window => !window.standaloneTaskManager) is { } last) last.RememberTabs();
            };
        }

        FileDialogServer? dialogServer;
        static string DialogComponentVersion => typeof(BrowserSession).Assembly.GetName().Version?.ToString(3) ?? "0";

        void StartDialogServer()
        {
            dialogServer ??= new FileDialogServer(application.Dispatcher, AnswerDialog);
            dialogServer.Start();
        }

        void StopDialogServer()
        {
            dialogServer?.Dispose();
            dialogServer = null;
        }

        public Action CaptureDirectDialogsRollback()
        {
            var restoreRegistration = ShellDialogReplacement.CaptureRollback();
            var wasRunning = DirectFileDialogsRunning;
            return () =>
            {
                try { restoreRegistration(); }
                finally
                {
                    if (wasRunning) StartDialogServer();
                    else StopDialogServer();
                }
            };
        }

        string AnswerDialog(FileDialogRequest request)
        {
            var picker = new FylrWindow(null, pickerOnly: true, this, restoreTabs: false);
            try { return picker.AnswerDialogRequest(request); }
            finally { picker.Close(); }
        }

        // Turns Fylr's replacement of the Windows Open/Save dialogs on or off for this user; returns a reason on failure.
        public string? SetReplaceDialogsEnabled(bool enabled, bool removeOldCopies = false)
        {
            if (enabled)
            {
                if (!ShellDialogReplacement.Enable(InstallBin, DialogComponentVersion, out var problem, removeOldCopies))
                    return problem ?? "Fylr could not register its file dialog.";
                StartDialogServer();
                return null;
            }
            ShellDialogReplacement.Disable();
            StopDialogServer();
            return null;
        }

        public bool SetOpenDialogsEnabled(bool enabled)
        {
            if (enabled) return openDialogs.Start();
            openDialogs.Stop();
            return true;
        }

        WindowsExplorerShortcut? explorerShortcut;
        public bool WindowsExplorerShortcutRunning => explorerShortcut?.IsRunning == true;

        public void SetWindowsExplorerShortcut(bool enabled)
        {
            if (enabled && WindowsExplorerShortcutRunning) return;
            explorerShortcut?.Dispose();
            explorerShortcut = null;
            if (!enabled) return;
            explorerShortcut = WindowsExplorerShortcut.Start(() =>
            {
                if (application.Dispatcher.HasShutdownStarted) return false;
                return application.Dispatcher.BeginInvoke(() =>
                {
                    if (!exiting && WindowsExplorerShortcutRunning)
                        Open(new BrowserActivation(Preferences.ExplorerLanding == Home ? Home : ThisPc, null, false));
                }, DispatcherPriority.Input).Status != DispatcherOperationStatus.Aborted;
            });
        }

        public void Open(BrowserActivation activation)
        {
            if (exiting || (activation.Background && windows.Count > 0)) return;
            var opensTaskManager = IsTaskManagerLocation(activation.Location);
            if (opensTaskManager && windows.FirstOrDefault(window => window.standaloneTaskManager) is { } taskManager)
            {
                taskManager.BringToFront();
                return;
            }
            // "Open the folder and select this file" for a folder that is already open: use that window, bring it
            // to the front and select the file, instead of opening another window behind it.
            if (activation.Select != null && activation.Location != null && activation.Archive == null && !activation.Background)
            {
                var wanted = System.IO.Path.TrimEndingDirectorySeparator(activation.Location);
                var existing = windows.Where(window => window.IsVisible && string.Equals(System.IO.Path.TrimEndingDirectorySeparator(window.Location), wanted, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(window => window.IsActive).FirstOrDefault();
                if (existing != null)
                {
                    existing.Reveal([activation.Select]);
                    existing.BringToFront();
                    return;
                }
            }
            if (!opensTaskManager && parkedWindow is { } parked)
            {
                PrepareParkedWindow(parked, activation);
                parked.ShowBrowserWindow();
                return;
            }
            var first = windows.Count == 0;
            var restoreTabs = activation.Location == null && activation.Archive == null && windows.All(open => open.standaloneTaskManager);
            var window = CreateWindow(restoreTabs);
            var hidden = activation.Hidden || (activation.Startup && Preferences.StartHidden);
            var inTray = activation.Background && !hidden && (!activation.Startup || Preferences.StartInTray);
            if (hidden || inTray)
            {
                parkedWindow = window;
                window.silentBackgroundStart = hidden;
                if (inTray) window.SendToTray();
            }
            else
            {
                PrepareWindow(window, activation);
                window.Show();
                if (!activation.Startup && !activation.Background) window.BringToFront();
            }
            if (!first) UpdateHost?.QueueUpdateNotification();
            else StartWindowServices(window);
        }

        FylrWindow CreateWindow(bool restoreTabs)
        {
            var window = new FylrWindow(null, pickerOnly: false, this, restoreTabs);
            if (windows.Count == 0)
            {
                IndexHost = window;
                UpdateHost = window;
                application.MainWindow = window;
            }
            windows.Add(window);
            window.Activated += (_, _) => UpdateHost?.QueueUpdateNotification();
            return window;
        }

        void StartWindowServices(FylrWindow window)
        {
            application.Dispatcher.BeginInvoke(window.StartIndex, DispatcherPriority.ContextIdle);
            application.Dispatcher.BeginInvoke(window.StartUpdates, DispatcherPriority.ContextIdle);
        }

        public void PrepareParkedWindow(FylrWindow window, BrowserActivation? activation = null)
        {
            if (parkedWindow != window) return;
            parkedWindow = null;
            window.silentBackgroundStart = false;
            PrepareWindow(window, activation ?? new BrowserActivation(null, null, false));
        }

        void PrepareWindow(FylrWindow window, BrowserActivation activation)
        {
            var target = WindowLayoutTarget(activation);
            window.InitializeWindowLayout(target, windows.Count - 1, target != null &&
                windows.Any(open => open != window && string.Equals(open.windowLayoutTarget, target, StringComparison.OrdinalIgnoreCase)));
            window.ApplyBrowserActivation(activation);
            if (activation.Location == null && activation.Archive == null && windows.All(open => open == window || open.standaloneTaskManager))
                window.RestoreSplitWorkspace();
        }

        public void Closed(FylrWindow window)
        {
            if (parkedWindow == window) parkedWindow = null;
            windows.Remove(window);
            if (!window.standaloneTaskManager && !window.joinedIntoAnotherWindow && !exiting && windows.All(open => open.standaloneTaskManager))
                window.RememberTabs();
            if (windows.Count == 0)
            {
                FlushPreferences();
                if (window.updateInstalling) exiting = true;
                IndexHost?.StopIndex();
                IndexHost = null;
                UpdateHost = null;
                application.MainWindow = null;
                if (!exiting && openDialogs.IsRunning && Preferences.AutomaticUpdates)
                    application.Dispatcher.BeginInvoke(() => Open(new BrowserActivation(null, null, true) { Hidden = true }),
                        DispatcherPriority.ContextIdle);
                ShutdownWhenIdle();
                return;
            }

            if (exiting) return;
            if (UpdateHost == window)
            {
                var next = VisibleWindow ?? windows[0];
                UpdateHost = next;
                application.MainWindow = next;
                foreach (var item in windows.Where(item => item.Location == Settings)) item.RenderContent();
                next.StartUpdates();
            }
            UpdateHost?.TryInstallUpdateInBackground();
        }

        public IEnumerable<FylrWindow> OpenSearches() => windows.SelectMany(window => window.splitTree == null ? new[] { window } : SplitLeaves(window.splitTree).Select(node => node.Browser!)).Where(window => window.Location == Search);

        public void Apply(Action<FylrWindow> apply)
        {
            foreach (var window in windows.ToArray())
            {
                apply(window);
                if (window.splitTree != null) foreach (var pane in SplitLeaves(window.splitTree).Select(node => node.Browser!).Where(pane => pane != window).ToArray()) apply(pane);
            }
        }

        public void BeginFileAction() => pendingFileActions++;

        public bool BeginWindowsReplacementChange()
        {
            if (exiting || WindowsReplacementChangeInProgress) return false;
            WindowsReplacementChangeInProgress = true;
            return true;
        }

        public void EndWindowsReplacementChange()
        {
            WindowsReplacementChangeInProgress = false;
            if (windows.Count == 0) ShutdownWhenIdle();
        }

        public long NextWindowLayoutEdit() => ++currentLayoutEdit;

        public void RecordWindowLayout(WindowLayoutSnapshot layout, long edit)
        {
            var rememberAsLast = !IsTaskManagerLocation(layout.Target) && edit > lastRememberedLayoutEdit;
            if (rememberAsLast) lastRememberedLayoutEdit = edit;
            if (layout.Target != null)
            {
                if (targetLayoutEdits.TryGetValue(layout.Target, out var earlier) && earlier > edit)
                    layout = layout with { Target = null };
                else
                    targetLayoutEdits[layout.Target] = edit;
            }
            if (layout.Target == null && !rememberAsLast && Preferences.LastWindowLayout is { IsUsable: true }) return;
            WindowLayoutSnapshot.Remember(Preferences, layout, rememberAsLast);
            if (layout.Target != null && targetLayoutEdits.Count > Preferences.WindowLayouts.Count)
            {
                var knownTargets = Preferences.WindowLayouts.Select(item => item.Target).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var key in targetLayoutEdits.Keys.Where(key => !knownTargets.Contains(key)).ToArray())
                    targetLayoutEdits.Remove(key);
            }
            QueuePreferencesSave();
        }

        public void QueuePreferencesSave()
        {
            preferencesDirty = true;
            preferencesSave.Stop();
            preferencesSave.Start();
        }

        void FlushPreferences()
        {
            preferencesSave.Stop();
            if (!preferencesDirty) return;
            try
            {
                WritePreferences(Preferences);
                preferencesDirty = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        public void FinishFileAction()
        {
            pendingFileActions--;
            if (windows.Count == 0) ShutdownWhenIdle();
            else UpdateHost?.TryInstallUpdateInBackground();
        }

        void ShutdownWhenIdle()
        {
            if (HasFileActions || WindowsReplacementChangeInProgress || (!exiting && (openDialogs.IsRunning || dialogServer != null || WindowsExplorerShortcutRunning))) return;
            exiting = true;
            openDialogs.Stop();
            SetWindowsExplorerShortcut(false);
            application.Shutdown();
        }

        public void Exit(FylrWindow window)
        {
            exiting = true;
            openDialogs.Stop();
            SetWindowsExplorerShortcut(false);
            dialogServer?.Dispose();
            foreach (var item in windows) item.FlushPendingWindowLayout();
            FlushPreferences();
            (window.standaloneTaskManager ? windows.LastOrDefault(item => !item.standaloneTaskManager) : window)?.RememberTabs();
            foreach (var item in windows.ToArray())
            {
                item.sessionEnding = true;
                item.Close();
            }
        }
    }
}
