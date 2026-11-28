using System;
using System.Collections.Generic;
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

    sealed class BrowserSession
    {
        readonly Application application;
        readonly List<FylrWindow> windows = [];
        bool exiting;
        int pendingFileActions;
        public Preferences Preferences { get; } = LoadPreferences();
        public SemaphoreSlim FileActions { get; } = new(1);
        public bool HasFileActions => pendingFileActions > 0;
        public (string[] Paths, bool Move) Clipboard { get; set; } = ([], false);
        public FylrWindow? IndexHost { get; private set; }
        public FylrWindow? UpdateHost { get; private set; }
        public FylrWindow? TrayHost => windows.FirstOrDefault(window => window.trayIcon != null);
        public bool CanInstallInBackground => windows.Count == 1;
        public FylrWindow? VisibleWindow => windows.FirstOrDefault(window => window.CanShowUpdateInApp && window.IsActive) ??
            windows.LastOrDefault(window => window.CanShowUpdateInApp);

        public BrowserSession(Application application)
        {
            this.application = application;
            application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            application.SessionEnding += (_, _) =>
            {
                exiting = true;
                foreach (var window in windows) window.sessionEnding = true;
                if (windows.LastOrDefault() is { } last) last.RememberTabs();
            };
        }

        public void Open(BrowserActivation activation, bool startInTray = false)
        {
            if (exiting || (activation.Background && windows.Count > 0)) return;
            var first = windows.Count == 0;
            var window = new FylrWindow(null, pickerOnly: false, this, restoreTabs: first && activation.Location == null && activation.Archive == null);
            if (first)
            {
                IndexHost = window;
                UpdateHost = window;
                application.MainWindow = window;
            }
            windows.Add(window);
            window.Activated += (_, _) => UpdateHost?.QueueUpdateNotification();
            window.ApplyBrowserActivation(activation);
            if (activation.Background || (startInTray && Preferences.StartInTray)) window.SendToTray();
            else window.Show();
            if (!first) UpdateHost?.QueueUpdateNotification();
            else
            {
                application.Dispatcher.BeginInvoke(window.StartIndex, DispatcherPriority.ContextIdle);
                application.Dispatcher.BeginInvoke(window.StartUpdates, DispatcherPriority.ContextIdle);
            }
        }

        public void Closed(FylrWindow window)
        {
            windows.Remove(window);
            if (windows.Count == 0)
            {
                if (!window.joinedIntoAnotherWindow && !exiting) window.RememberTabs();
                IndexHost?.StopIndex();
                IndexHost = null;
                UpdateHost = null;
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
            if (CanInstallInBackground) TrayHost?.TryInstallUpdateFromTray();
        }

        public IEnumerable<FylrWindow> OpenSearches() => windows.Where(window => window.Location == Search);

        public void Apply(Action<FylrWindow> apply)
        {
            foreach (var window in windows.ToArray()) apply(window);
        }

        public void BeginFileAction() => pendingFileActions++;

        public void FinishFileAction()
        {
            pendingFileActions--;
            if (windows.Count == 0) ShutdownWhenIdle();
            else if (CanInstallInBackground) TrayHost?.TryInstallUpdateFromTray();
        }

        void ShutdownWhenIdle()
        {
            if (HasFileActions) return;
            exiting = true;
            application.Shutdown();
        }

        public void CloseForUpdate(FylrWindow window)
        {
            exiting = true;
            window.RememberTabs();
            foreach (var item in windows.ToArray())
            {
                item.sessionEnding = true;
                item.Close();
            }
        }
    }
}
