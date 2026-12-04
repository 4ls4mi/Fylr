using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    static string FolderLauncher => Path.Combine(InstallBin, "Fylr.exe");
    Border? folderDefaultBanner;
    CheckBox? folderDefaultSetting;
    TextBlock? folderDefaultStatus;

    bool CanManageFolderDefault => !visualTest && File.Exists(FolderLauncher) && File.Exists(Path.Combine(InstallBin, "fylr-engine.exe"));

    Border BuildFolderDefaultBanner()
    {
        var row = Horizontal();
        var action = Capsule("\uE8B7", "Make Fylr the default", () => ChangeFolderDefault(true));
        action.Margin = new Thickness(12, 0, 0, 0);
        action.VerticalAlignment = VerticalAlignment.Center;
        Put(row, action, Dock.Right);
        var icon = Glyph("\uE7BA", 16, Violet);
        icon.Margin = new Thickness(0, 0, 10, 0);
        Put(row, icon);
        var message = Text("Fylr is no longer the default file manager.", 13, Ink, FontWeights.SemiBold);
        message.TextWrapping = TextWrapping.Wrap;
        message.VerticalAlignment = VerticalAlignment.Center;
        Put(row, message);
        var banner = FrameSurface(row, "#2A2338", "#B0362847", 0, Box(18, 5));
        banner.BorderBrush = Edge;
        banner.BorderThickness = new Thickness(0, 0, 0, 1);
        banner.Visibility = Visibility.Collapsed;
        return folderDefaultBanner = banner;
    }

    void InitializeFolderDefaultStatus()
    {
        if (!CanManageFolderDefault) return;
        if (prefs.OpenNetworkConnectionsInFylr)
        {
            try { ControlPanelStartShortcut.SetNetworkConnections(FolderLauncher, true); }
            catch (Exception error) when (error is SecurityException or UnauthorizedAccessException or IOException or COMException)
            { Notify("Fylr could not redirect Network Connections. " + error.Message); }
        }
        if (prefs.OpenDesktopRecycleBinInFylr)
        {
            try { ControlPanelStartShortcut.SetDesktopRecycleBin(FolderLauncher, DataDirectory, true); }
            catch (Exception error) when (error is SecurityException or UnauthorizedAccessException or IOException or COMException)
            { Notify("Fylr could not redirect the Desktop Recycle Bin. " + error.Message); }
        }
        var monitor = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(20)
        };
        monitor.Tick += (_, _) => RefreshFolderDefaultStatus();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                RefreshFolderDefaultStatus();
                monitor.Start();
            }
            else monitor.Stop();
        };
        Activated += (_, _) => RefreshFolderDefaultStatus();
        Closed += (_, _) => monitor.Stop();
        RefreshFolderDefaultStatus();
    }

    Border FolderDefaultOptions()
    {
        var folderDefault = new CheckBox
        {
            Content = "Open folders, drives, and This PC in Fylr by default",
            IsEnabled = CanManageFolderDefault,
            Padding = new Thickness(5, 0, 0, 0)
        };
        folderDefaultSetting = folderDefault;
        folderDefault.Click += (_, _) => ChangeFolderDefault(folderDefault.IsChecked == true);
        var windowsDefaults = Capsule("\uE713", "Choose ZIP and Windows library defaults", () =>
        {
            try
            {
                WindowsDefaultApps.Register(FolderLauncher);
                ShellExecute(WindowsDefaultApps.SettingsUri);
            }
            catch (Exception error) when (error is SecurityException or UnauthorizedAccessException or IOException)
            { Notify("Windows could not register Fylr. " + error.Message); }
        });
        windowsDefaults.IsEnabled = folderDefault.IsEnabled;
        windowsDefaults.HorizontalAlignment = HorizontalAlignment.Left;
        var options = new StackPanel();
        options.Children.Add(folderDefault);
        if (CanManageFolderDefault)
        {
            folderDefaultStatus = Text("", 12, Muted);
            folderDefaultStatus.TextWrapping = TextWrapping.Wrap;
            folderDefaultStatus.TextTrimming = TextTrimming.None;
            folderDefaultStatus.Margin = new Thickness(5, 4, 0, 9);
            options.Children.Add(folderDefaultStatus);
        }
        options.Children.Add(ShellShortcutOption("Open Control Panel from Windows Start in Fylr", "Control Panel Start",
            () => ControlPanelStartShortcut.IsAvailable(FolderLauncher, DataDirectory),
            () => ControlPanelStartShortcut.IsEnabled(FolderLauncher, DataDirectory),
            enabled => ControlPanelStartShortcut.SetEnabled(FolderLauncher, DataDirectory, enabled)));
        options.Children.Add(ShellShortcutOption("Open File Explorer from Windows Start in Fylr", "File Explorer Start",
            () => ControlPanelStartShortcut.IsExplorerAvailable(FolderLauncher, DataDirectory),
            () => ControlPanelStartShortcut.IsExplorerEnabled(FolderLauncher, DataDirectory),
            enabled => ControlPanelStartShortcut.SetExplorerEnabled(FolderLauncher, DataDirectory, enabled)));
        options.Children.Add(ShellShortcutOption("Open Fylr with Ctrl+Alt+E", "Fylr keyboard",
            () => true, () => ControlPanelStartShortcut.HasBrowserHotkey(FolderLauncher),
            enabled => ControlPanelStartShortcut.SetBrowserHotkey(FolderLauncher, enabled)));
        var recycleBin = new CheckBox
        {
            Content = "Open the Desktop Recycle Bin in Fylr",
            Margin = new Thickness(0, 2, 0, 8),
            Padding = new Thickness(5, 0, 0, 0)
        };
        var recycleBinHelp = Text("", 12, Muted);
        recycleBinHelp.TextWrapping = TextWrapping.Wrap;
        recycleBinHelp.Margin = new Thickness(5, 0, 0, 8);
        void RefreshRecycleBinOption()
        {
            var available = CanManageFolderDefault && ControlPanelStartShortcut.IsDesktopRecycleBinAvailable(FolderLauncher);
            recycleBin.IsEnabled = available;
            recycleBin.IsChecked = available && prefs.OpenDesktopRecycleBinInFylr;
            recycleBinHelp.Text = !CanManageFolderDefault ? "Install Fylr to open the Desktop Recycle Bin in Fylr."
                : available ? recycleBin.IsChecked == true
                    ? "The native Windows icon and context menu stay in place; Open launches Fylr."
                    : "Windows opens the Recycle Bin normally."
                : "Windows could not find the Desktop folder or Fylr launcher.";
        }
        RefreshRecycleBinOption();
        recycleBin.Click += (_, _) =>
        {
            var requested = recycleBin.IsChecked == true;
            try
            {
                ControlPanelStartShortcut.SetDesktopRecycleBin(FolderLauncher, DataDirectory, requested);
                prefs.OpenDesktopRecycleBinInFylr = requested;
                Save();
                RefreshRecycleBinOption();
            }
            catch (Exception error) when (error is SecurityException or UnauthorizedAccessException or IOException or COMException)
            {
                RefreshRecycleBinOption();
                Notify("Fylr could not change the Desktop Recycle Bin setting. " + error.Message);
            }
        };
        options.Children.Add(recycleBin);
        options.Children.Add(recycleBinHelp);
        options.Children.Add(ShellShortcutOption("Open Network Connections in Fylr", "Network Connections",
            () => CanManageFolderDefault,
            () => ControlPanelStartShortcut.IsNetworkConnectionsEnabled(FolderLauncher),
            enabled => { ControlPanelStartShortcut.SetNetworkConnections(FolderLauncher, enabled); prefs.OpenNetworkConnectionsInFylr = enabled; Save(); }));
        var networkHelp = Text("Routes supported shell Open actions and adds View network connections (Fylr) to Start. Direct control.exe / ncpa.cpl launches remain Windows dialogs.", 12, Muted);
        networkHelp.TextWrapping = TextWrapping.Wrap;
        networkHelp.Margin = new Thickness(5, 0, 0, 8);
        options.Children.Add(networkHelp);
        if (CanManageFolderDefault)
        {
            var taskbar = Text("For a permanent taskbar launcher, find Fylr in Start and choose Pin to taskbar.", 12, Muted);
            taskbar.TextWrapping = TextWrapping.Wrap;
            taskbar.Margin = new Thickness(5, 1, 0, 9);
            options.Children.Add(taskbar);
        }
        options.Children.Add(windowsDefaults);
        var associationHelp = Text("Windows Default Apps lists file and link types. To change how folders and This PC open, use the switch above.", 12, Muted);
        associationHelp.TextWrapping = TextWrapping.Wrap;
        associationHelp.TextTrimming = TextTrimming.None;
        associationHelp.Margin = new Thickness(5, 6, 0, 0);
        options.Children.Add(associationHelp);
        var openDialogs = new CheckBox
        {
            Content = "Use Fylr for supported Windows file dialogs",
            IsEnabled = browserSession != null,
            IsChecked = prefs.UseFylrForOpenDialogs,
            Padding = new Thickness(5, 0, 0, 0),
            Margin = new Thickness(0, 10, 0, 0)
        };
        openDialogs.Click += (_, _) =>
        {
            var enabled = openDialogs.IsChecked == true;
            if (browserSession?.SetOpenDialogsEnabled(enabled) != true)
            {
                openDialogs.IsChecked = prefs.UseFylrForOpenDialogs;
                Notify("Fylr could not watch for Windows file dialogs.");
                return;
            }
            prefs.UseFylrForOpenDialogs = enabled;
            Save();
            ApplyToBrowsers(window => { if (window != this && window.Location == Settings) window.RenderContent(); });
        };
        options.Children.Add(openDialogs);
        var openDialogsHelp = Text("Handles standard Windows Open and Save dialogs, including localized or renamed action buttons. The original app keeps its filters and validation. Custom, folder-only, and elevated-app pickers may stay with Windows. Fylr must be running; enable launch at sign-in to keep it available after restarting Windows.", 12, Muted);
        openDialogsHelp.TextWrapping = TextWrapping.Wrap;
        openDialogsHelp.Margin = new Thickness(5, 4, 0, 0);
        options.Children.Add(openDialogsHelp);
        var replaceDialogs = new CheckBox
        {
            Content = "Replace the Windows file dialogs in every app",
            IsEnabled = browserSession != null,
            IsChecked = prefs.ReplaceWindowsFileDialogs,
            Padding = new Thickness(5, 0, 0, 0),
            Margin = new Thickness(0, 14, 0, 0)
        };
        replaceDialogs.Click += (_, _) =>
        {
            var enabled = replaceDialogs.IsChecked == true;
            var problem = browserSession?.SetReplaceDialogsEnabled(enabled);
            if (problem != null)
            {
                replaceDialogs.IsChecked = prefs.ReplaceWindowsFileDialogs;
                Notify(problem);
                return;
            }
            prefs.ReplaceWindowsFileDialogs = enabled;
            Save();
            Notify(enabled ? "Apps you open from now on get Fylr's picker directly." : "The Windows file dialogs are back for apps you open from now on.");
        };
        options.Children.Add(replaceDialogs);
        var replaceDialogsHelp = Text("Fylr's picker opens directly, with no Windows dialog shown first. It works for apps that use the standard Windows Open, Save and Select Folder dialogs, such as browsers and most programs; apps with their own pickers are not affected. This is a per-user setting that does not change Windows itself, and turning it off removes it. Apps that are already open keep the Windows dialog until you reopen them. If Fylr is not running, apps use the normal Windows dialog. Some security software may flag a per-user file dialog replacement.", 12, Muted);
        replaceDialogsHelp.TextWrapping = TextWrapping.Wrap;
        replaceDialogsHelp.Margin = new Thickness(5, 4, 0, 0);
        options.Children.Add(replaceDialogsHelp);
        var pickerStatus = Text(browserSession?.FileDialogStatus ?? "File-picker detection is unavailable in this preview.", 12, Muted);
        pickerStatus.TextWrapping = TextWrapping.Wrap;
        pickerStatus.Margin = new Thickness(5, 5, 0, 0);
        var pickerStatusTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        pickerStatusTimer.Tick += (_, _) => pickerStatus.Text = browserSession?.FileDialogStatus ?? "File-picker detection is unavailable.";
        pickerStatus.Loaded += (_, _) => pickerStatusTimer.Start();
        pickerStatus.Unloaded += (_, _) => pickerStatusTimer.Stop();
        options.Children.Add(pickerStatus);
        RefreshFolderDefaultStatus();
        return SettingCard("Default file manager", folderDefault.IsEnabled
            ? "Choose how Windows opens folders, drives, and This PC through Fylr."
            : "Install Fylr to use it as your default file manager.", options);
    }

    CheckBox ShellShortcutOption(string label, string name, Func<bool> available, Func<bool> enabled, Action<bool> change)
    {
        var option = new CheckBox
        {
            Content = label,
            Margin = new Thickness(0, 2, 0, 8),
            Padding = new Thickness(5, 0, 0, 0)
        };
        void Refresh()
        {
            option.IsEnabled = false;
            option.IsChecked = false;
            if (!CanManageFolderDefault) return;
            try
            {
                option.IsEnabled = available();
                option.IsChecked = enabled();
            }
            catch (Exception error) when (error is SecurityException or UnauthorizedAccessException or IOException or COMException) { }
        }
        option.Click += (_, _) =>
        {
            try { change(option.IsChecked == true); }
            catch (Exception error) when (error is SecurityException or UnauthorizedAccessException or IOException or COMException)
            { Notify("Fylr could not change the " + name + " shortcut. " + error.Message); }
            Refresh();
        };
        Refresh();
        return option;
    }

    bool? RefreshFolderDefaultStatus()
    {
        if (!CanManageFolderDefault) return null;
        bool active, requested;
        try
        {
            active = FolderAssociation.IsEnabled(FolderLauncher);
            requested = FolderAssociation.WantsIntegration(FolderLauncher);
        }
        catch (Exception error) when (error is SecurityException or UnauthorizedAccessException or IOException)
        {
            if (folderDefaultStatus != null) folderDefaultStatus.Text = "Windows did not report the current folder associations.";
            return null;
        }

        if (folderDefaultSetting != null) folderDefaultSetting.IsChecked = requested;
        if (folderDefaultStatus != null)
            folderDefaultStatus.Text = active ? "Fylr is selected for folders, drives, and This PC."
                : requested ? "One or more folder actions still open in another app. Use Make Fylr the default above to retry."
                : "Fylr folder integration is off.";
        if (folderDefaultBanner != null)
            folderDefaultBanner.Visibility = requested && !active ? Visibility.Visible : Visibility.Collapsed;
        return active;
    }

    void ChangeFolderDefault(bool enabled)
    {
        if (!CanManageFolderDefault) return;
        try
        {
            FolderAssociation.SetEnabled(FolderLauncher, enabled);
        }
        catch (Exception error) when (error is SecurityException or UnauthorizedAccessException or IOException)
        {
            RefreshFolderDefaultStatus();
            Notify("Windows could not change the default file manager. " + error.Message);
            return;
        }
        if (RefreshFolderDefaultStatus() == false && enabled)
            Notify("Windows or another app still controls one or more folder actions.");
    }
}
