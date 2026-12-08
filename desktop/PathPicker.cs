using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    string? filePickerDirectory;
    int lastPickerFilter;
    bool wantedWindowsPicker;

    // Answers a request from the stand-in Windows file dialog (fylrdlg.dll) loaded into another program.
    // Reply: "ok<TAB>filterIndex<TAB>path...", "cancel", or "windows" (the user asked for the Windows dialog).
    internal string AnswerDialogRequest(FileDialogRequest request)
    {
        lastPickerFilter = 1;
        wantedWindowsPicker = false;
        var owner = request.Owner != IntPtr.Zero && IsWindow(request.Owner) ? request.Owner : IntPtr.Zero;
        var folder = Directory.Exists(request.Folder) ? request.Folder : null;
        string[]? chosen;
        // The program's own button text when it set one, otherwise what the Windows dialog would show.
        var action = request.OkLabel.Length > 0 ? request.OkLabel :
            request.Kind == "folder" ? "Select Folder" : request.Kind == "save" ? "Save" : "Open";
        if (request.Kind == "folder")
            chosen = ChoosePickerPaths(request.Title.Length > 0 ? request.Title : "Choose a folder with Fylr", folder, [],
                allowMultiple: false, externalOwner: owner, nativeActionLabel: action,
                ownerIsApplication: true, onShown: request.Shown, onClosing: () => { request.Closing?.Invoke(); if (owner != IntPtr.Zero) PickerFocus.Return(owner); });
        else
        {
            var filters = request.Filters.Select(item => (item.Name, ExtensionsFromSpec(item.Spec))).ToArray();
            if (filters.Length == 0) filters = [("All files", [])];
            var name = request.FileName.Trim().Trim('"');
            chosen = ChoosePickerPaths(request.Title.Length > 0 ? request.Title :
                request.Multiple ? "Select files with Fylr" : request.Kind == "save" ? "Save with Fylr" : "Choose a file with Fylr",
                folder, filters, saveName: ValidDownloadFileName(name) ? name : "", allowMultiple: request.Multiple && request.Kind == "open",
                externalOwner: owner, nativeActionLabel: action,
                ownerIsApplication: true, initialFilter: request.FilterIndex - 1, onShown: request.Shown, onClosing: () => { request.Closing?.Invoke(); if (owner != IntPtr.Zero) PickerFocus.Return(owner); });
        }
        if (chosen is not { Length: > 0 }) return wantedWindowsPicker ? "windows" : "cancel";
        // A Save dialog adds the program's default extension when the typed name has none, as the Windows dialog does.
        if (request.Kind == "save" && request.DefaultExtension.Length > 0 && chosen.Length == 1 &&
            !Path.HasExtension(chosen[0]) && !Directory.Exists(chosen[0]))
            chosen[0] += "." + request.DefaultExtension.TrimStart('.');
        return "ok	" + lastPickerFilter + "	" + string.Join('	', chosen);
    }

    // "*.png;*.jpg" -> [".png", ".jpg"]; anything that is not a plain extension mask means every file.
    static string[] ExtensionsFromSpec(string spec)
    {
        var masks = spec.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (masks.Length == 0 || masks.Any(mask => !mask.StartsWith("*.", StringComparison.Ordinal) || mask.Length <= 2 ||
            !mask.Skip(2).All(char.IsLetterOrDigit))) return [];
        return masks.Select(mask => mask[1..]).ToArray();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    static extern bool IsWindow(IntPtr window);

    string? ChoosePath(string title, string? initialDirectory, params (string Label, string[] Extensions)[] filters) =>
        ChoosePickerPath(title, initialDirectory, filters);

    static int RunSavePicker(Application application, string[] args)
    {
        if (args.Length != 4 || !Path.IsPathFullyQualified(args[3])) return 2;
        application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            var resultFile = Path.GetFullPath(args[3]);
            if (!Directory.Exists(Path.GetDirectoryName(resultFile)) || Path.Exists(resultFile)) return 2;
            var picker = new FylrWindow(null, pickerOnly: true);
            var initial = Directory.Exists(args[2]) ? Path.GetFullPath(args[2]) :
                Native.KnownFolder("374DE290-123F-4565-9164-39C4925E467B");
            var suggestion = ValidDownloadFileName(args[1]) ? args[1] : "Download";
            var selected = picker.ChoosePickerPath("Save download with Fylr", initial, [], suggestion);
            if (selected == null) return 1;
            using var result = new FileStream(resultFile, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var writer = new StreamWriter(result, new UTF8Encoding(false));
            writer.Write(selected);
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return 2;
        }
        finally
        {
            application.Shutdown();
        }
    }

    string? ChoosePickerPath(string title, string? initialDirectory, (string Label, string[] Extensions)[] filters,
        string? saveName = null, Window? owner = null) =>
        ChoosePickerPaths(title, initialDirectory, filters, saveName, owner)?[0];

    string[]? ChooseFilesForExternalDialog(WindowsOpenDialog request)
    {
        // The Windows dialog stays where it is (parked off-screen) while Fylr builds its picker, and is hidden only
        // at the moment the picker is about to appear. Hiding it earlier lets Windows hand focus to whichever other
        // window is next in line for the whole time the picker takes to build.
        HiddenOpenDialog? hidden = null;
        HiddenOpenDialog? HideOriginal()
        {
            hidden = HiddenOpenDialog.TryHide(request.Handle);
            if (hidden == null)
                request.ReportFailure("The native picker could not be safely hidden. Complete the request in its original window.");
            return hidden;
        }
        try
        {
            // No filters and no save name puts ChoosePickerPaths in its folder mode.
            if (request.FolderOnly)
                return ChoosePickerPaths("Choose a folder with Fylr", request.InitialDirectory, [], allowMultiple: false,
                    externalOwner: request.Handle, hideOriginal: HideOriginal, nativeActionLabel: request.ActionLabel);
            var original = request.OriginalName.Trim().Trim('"');
            var initialName = original.Contains('"') ? "" : Path.GetFileName(original);
            if (!ValidDownloadFileName(initialName)) initialName = "";
            return ChoosePickerPaths(request.AllowMultiple ? "Select files with Fylr" : "Choose a file with Fylr", request.InitialDirectory,
                [("Files", request.Extensions)], saveName: initialName, allowMultiple: request.AllowMultiple,
                externalOwner: request.Handle, hideOriginal: HideOriginal, nativeActionLabel: request.ActionLabel);
        }
        finally
        {
            hidden?.Dispose();
        }
    }

    string[]? ChoosePickerPaths(string title, string? initialDirectory, (string Label, string[] Extensions)[] filters,
        string? saveName = null, Window? owner = null, bool allowMultiple = false, IntPtr? externalOwner = null,
        Func<HiddenOpenDialog?>? hideOriginal = null, string? nativeActionLabel = null, bool ownerIsApplication = false,
        int initialFilter = 0, Action? onShown = null, Action? onClosing = null)
    {
        HiddenOpenDialog? hiddenOwner = null;
        var saving = saveName != null;
        var chooseFolder = !saving && filters.Length == 0;
        var filter = Math.Clamp(initialFilter, 0, Math.Max(0, filters.Length - 1));
        var request = 0;
        var loading = false;
        string? folder = null;
        string[]? result = null;
        var useWindowsPicker = false;
        var pickerKey = saving ? "save" : chooseFolder ? "folder" : "open";
        var savedView = prefs.PickerViews.GetValueOrDefault(pickerKey) ?? prefs.Layouts.GetValueOrDefault("folders");
        var selectedView = savedView != null && Views.Contains(savedView) ? savedView : "Details";
        FileEntry[] entries = [];
        FileEntry[] folderEntries = [];
        System.Threading.CancellationTokenSource? pickerMatching = null;
        int pickerSearchRequest = 0, pickerIndexRevision = -1;
        bool pickerIndexing = false;
        bool ownsPickerIndex = false;
        ObservableCollection<FileEntry> displayed = [];
        var content = new DockPanel();
        var navigation = Horizontal();
        navigation.VerticalAlignment = VerticalAlignment.Center;
        var toolbar = PickerBand(navigation, "FylrPickerToolFill", new Thickness(0, 0, 0, 1), Box(14, 0));
        toolbar.MinHeight = 61;
        Put(content, toolbar, Dock.Top);
        var searchField = PickerField("Search this PC");
        AutomationProperties.SetAutomationId(searchField, "FylrPickerSearch");
        AutomationProperties.SetHelpText(searchField, "Search indexed files and folders across this PC. Ctrl+F focuses search; Escape restores the current folder.");
        var searchRow = new DockPanel();
        var searchLabel = new Label { Content = "_Search this PC", Target = searchField, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center };
        Put(searchRow, searchLabel);
        var clearSearch = IconButton("\uE711", "Clear picker search", () => searchField.Clear());
        Put(searchRow, clearSearch, Dock.Right);
        var rescanSearch = IconButton("\uE72C", "Refresh PC search index", () => { });
        Put(searchRow, rescanSearch, Dock.Right);
        searchRow.Children.Add(searchField);
        Put(content, PickerBand(searchRow, "FylrPickerToolFill", new Thickness(0,0,0,1), Box(14,5)), Dock.Top);
        var searchDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        var pickerIndexPulse = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };

        var path = PickerField(chooseFolder || saving ? "Folder path" : "File or folder path");
        AutomationProperties.SetAutomationId(path, "FylrPickerPath");
        path.MinWidth = 90;
        path.Margin = new Thickness(6, 0, 7, 0);
        path.Visibility = Visibility.Collapsed;
        var pathCrumbs = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var pathView = new ScrollViewer
        {
            Content = pathCrumbs, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent
        };
        var pathHost = new Grid { Background = Brushes.Transparent, ClipToBounds = true, VerticalAlignment = VerticalAlignment.Center };
        pathHost.ToolTip = "Click a path segment to navigate. Click empty space in the path bar to type a path.";
        AutomationProperties.SetHelpText(pathHost, "Click a path segment to navigate. Click empty space in the path bar to edit the path.");
        WheelScrollsSideways(pathView);
        pathHost.Children.Add(pathView);
        pathHost.Children.Add(path);
        var go = IconButton("\uE70F", "Edit path", () => { });
        Button? locationMenuButton = null;
        Button? historyMenuButton = null;
        var up = IconButton("\uE74A", "Up one folder", () => { });
        Button? newFolder = null;

        var footer = Horizontal();
        footer.LastChildFill = false;
        var footerBand = PickerBand(footer, "FylrPickerFooterFill", new Thickness(0, 1, 0, 0), Box(16, 9));
        Put(content, footerBand, Dock.Bottom);
        var message = Text("", 12, Muted);
        message.TextWrapping = TextWrapping.Wrap;
        message.Margin = new Thickness(16, 4, 16, 5);
        AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
        Put(content, message, Dock.Bottom);

        TextBox? filename = null;
        if (saving)
        {
            var nameRow = Horizontal();
            nameRow.Margin = new Thickness(16, 7, 16, 2);
            filename = PickerField("File name", saveName!);
            AutomationProperties.SetAutomationId(filename, "FylrPickerFileName");
            var nameLabel = new Label { Content = "_File name", Target = filename, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center };
            nameLabel.Margin = new Thickness(0, 0, 6, 0);
            AppTypography.SetBaseSize(nameLabel, 13);
            Put(nameRow, nameLabel);
            Put(nameRow, filename);
            Put(content, nameRow, Dock.Bottom);
        }

        var items = new PickerListBox(PickerFileTileVisual)
        {
            Foreground = Ink, Background = Clear, BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(0),
            SelectionMode = allowMultiple ? SelectionMode.Extended : SelectionMode.Single
        };
        items.SelectionChanged += (_, _) => { if (!loading) PlayFeedback(FeedbackCue.Selection); };
        items.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(ViewportScrolled));
        items.SizeChanged += (_, _) => ViewportChanged();
        items.IsVisibleChanged += (_, _) => ViewportChanged();
        AutomationProperties.SetName(items, chooseFolder ? "Folders" : "Files and folders");
        AutomationProperties.SetAutomationId(items, "FylrPickerItems");
        var list = new DockPanel { Margin = new Thickness(10, 11, 14, 0) };
        var headings = FileDetailsHeading(sortable: false);
        Put(list, headings, Dock.Top);
        var listHeadings = BrowserListHeading(sortable: false);
        Put(list, listHeadings, Dock.Top);
        var more = ButtonFor("Show more items", () => { });
        more.Click += (_, _) =>
        {
            foreach (var entry in entries.Skip(displayed.Count).Take(PageSize)) displayed.Add(entry);
            UpdateMoreItemsVisibility();
        };
        more.HorizontalAlignment = HorizontalAlignment.Center;
        more.Visibility = Visibility.Collapsed;
        Put(list, more, Dock.Bottom);
        Put(list, items);

        var dialog = PickerWindow(title, content, 780, 550, owner ?? (saving || externalOwner.HasValue ? null : this),
            nativeOwner: externalOwner.GetValueOrDefault());
        // Dialogs opened from inside the picker (delete, rename, new folder, properties) are owned by the picker.
        var previousPicker = openPicker;
        dialog.Loaded += (_, _) => openPicker = dialog;
        // An unexpected error in a picker action must never take Fylr down: that would hand the user back to the
        // Windows dialog mid-task. Report it in the picker and keep it open instead.
        void PickerActionFailed(object? sender, DispatcherUnhandledExceptionEventArgs args)
        {
            if (!dialog.IsVisible) return;
            args.Handled = true;
            PlayFeedback(FeedbackCue.Error);
            message.Text = "That action could not be completed: " + args.Exception.Message;
        }
        dialog.Dispatcher.UnhandledException += PickerActionFailed;
        dialog.Closed += (_, _) =>
        {
            dialog.Dispatcher.UnhandledException -= PickerActionFailed;
            if (openPicker == dialog) openPicker = previousPicker;
        };
        if (hideOriginal != null)
        {
            var visibilityCheck = new DispatcherTimer(DispatcherPriority.Background, dialog.Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(150)
            };
            var rehides = 0;
            visibilityCheck.Tick += (_, _) =>
            {
                if (hiddenOwner == null || hiddenOwner.IsActive) return;
                // The app showed its dialog again on its own: put it back out of sight a few times before giving up.
                if (rehides < 5 && hiddenOwner.RequestRehide()) { rehides++; return; }
                useWindowsPicker = true;
                dialog.Close();
            };
            dialog.Loaded += (_, _) => visibilityCheck.Start();
            dialog.Closed += (_, _) => visibilityCheck.Stop();
        }
        dialog.MinWidth = externalOwner.HasValue ? 520 : 430;
        dialog.MinHeight = 330;
        RememberPickerWindow(dialog, pickerKey);
        var confirm = PickerAction(externalOwner.HasValue ? "\uE8E5" : saving ? "\uE74E" : chooseFolder ? "\uE8B7" : "\uE8E5",
            nativeActionLabel ?? (saving ? "Save" : chooseFolder ? "Choose folder" : allowMultiple ? "Open selected files" : "Open"), () => { });
        confirm.SetResourceReference(BackgroundProperty, "FylrPickerPrimaryFill");
        confirm.SetResourceReference(BorderBrushProperty, "FylrThemeMenuAccent");
        confirm.Padding = Box(13, 6);
        confirm.IsDefault = true;
        AutomationProperties.SetAutomationId(confirm, "FylrPickerAccept");
        confirm.IsEnabled = false;
        Put(footer, confirm, Dock.Right);
        var cancel = PickerAction("\uE711", "Cancel", () => dialog.DialogResult = false);
        AutomationProperties.SetAutomationId(cancel, "FylrPickerCancel");
        cancel.IsCancel = true;
        cancel.Margin = new Thickness(0, 0, 7, 0);
        Put(footer, cancel, Dock.Right);
        if (externalOwner.HasValue)
        {
            var windowsPicker = PickerAction("\uE8A7", "Use Windows picker", () =>
            {
                useWindowsPicker = true;
                dialog.DialogResult = false;
            });
            windowsPicker.Margin = new Thickness(0, 0, 7, 0);
            Put(footer, windowsPicker, Dock.Right);
        }
        up.Click += (_, _) =>
        {
            if (folder != null) _ = Browse(Directory.GetParent(folder)?.FullName);
        };
        Put(navigation, up);
        locationMenuButton = PickerAction("\uE8B7", "Browse locations", () => { });
        var locationGlyphs = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        locationGlyphs.Children.Add(Glyph("\uE8B7", 14, ThemeBrush("#70D1C1")));
        locationGlyphs.Children.Add(Glyph("\uE70D", 8, Muted));
        locationMenuButton.Content = locationGlyphs;
        locationMenuButton.Width = 42;
        locationMenuButton.Height = 39;
        locationMenuButton.Padding = new Thickness(4, 0, 4, 0);
        AutomationProperties.SetName(locationMenuButton, "Browse locations");
        SetDropdown(locationMenuButton, PickerLocationMenuItems());
        Put(navigation, locationMenuButton);
        var viewButton = PickerAction("\uE80A", "View", () => { });
        SetDropdown(viewButton, []);
        UpdateViewMenu();
        Put(navigation, viewButton, Dock.Right);
        go.Click += (_, _) =>
        {
            if (path.Visibility == Visibility.Collapsed) BeginPickerPathEdit(selectAll: true);
            else OpenPath(navigateOnly: true);
        };
        AutomationProperties.SetAutomationId(go, "FylrPickerGo");
        go.Margin = new Thickness(0, 0, 7, 0);
        Put(navigation, go, Dock.Right);
        historyMenuButton = PickerAction("\uE70D", "Recent paths", () => { });
        historyMenuButton.Content = Glyph("\uE70D", 9, Muted);
        historyMenuButton.Width = 28;
        historyMenuButton.Height = 34;
        historyMenuButton.Padding = new Thickness(3, 0, 3, 0);
        AutomationProperties.SetName(historyMenuButton, "Show recent paths");
        SetDropdown(historyMenuButton, []);
        historyMenuButton.ContextMenu!.Opened += (_, _) => PopulateAddressHistoryMenu(historyMenuButton.ContextMenu, destination => _ = Browse(destination));
        Put(navigation, historyMenuButton, Dock.Right);
        Put(navigation, pathHost);
        confirm.Click += (_, _) => OpenPath(navigateOnly: false);
        if (chooseFolder || saving)
        {
            newFolder = PickerAction("\uE8F4", "New folder", () => CreatePickerFolder(dialog, folder, child => _ = Browse(child)));
            newFolder.IsEnabled = false;
            Put(footer, newFolder);
        }
        // A file-type list, as in the Windows dialog (an external request keeps it even though it uses the name field).
        if (!chooseFolder && filters.Length > 1 && (!saving || externalOwner.HasValue))
        {
            var filterButton = PickerAction("\uE71C", filters[filter].Label, () => { });
            void SetFilterMenu()
            {
                var menu = filterButton.ContextMenu!;
                menu.Items.Clear();
                for (var index = 0; index < filters.Length; index++)
                {
                    var selected = index;
                    menu.Items.Add(CheckedMenu(filters[index].Label, index == filter, () =>
                    {
                        filter = selected;
                        filterButton.Content = Inline("\uE71C", filters[filter].Label, Ink, 12);
                        AutomationProperties.SetName(filterButton, filters[filter].Label);
                        SetFilterMenu();
                        _ = Browse(folder);
                    }));
                }
            }
            SetDropdown(filterButton, []);
            SetFilterMenu();
            Put(footer, filterButton);
        }

        pathHost.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (pathView.Visibility != Visibility.Visible ||
                IsPickerBreadcrumbButton(e.OriginalSource as DependencyObject)) return;
            BeginPickerPathEdit(selectAll: true);
            e.Handled = true;
        };
        bool IsPickerBreadcrumbButton(DependencyObject? element)
        {
            while (element != null && element != pathCrumbs)
            {
                if (element is Button button && pathCrumbs.Children.Contains(button)) return true;
                element = VisualTreeHelper.GetParent(element);
            }
            return false;
        }
        path.LostKeyboardFocus += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Background,
            new Action(() => { if (!path.IsKeyboardFocusWithin) RefreshPickerBreadcrumbs(); }));
        items.ContextMenu = AcrylicMenu();
        items.ContextMenu.Opened += (_, _) =>
        {
            var menu = items.ContextMenu!;
            menu.Items.Clear();
            items.UnselectAll();
            var create = MenuEntry("New");
            create.Items.Add(MenuAction("Folder", () => CreatePickerItem(dialog, folder, true, child => _ = Browse(child)), "Ctrl+Shift+N", "\uE8F4"));
            create.Items.Add(MenuAction("Text document", () => CreatePickerItem(dialog, folder, false, _createdPath => _ = Browse(folder)), null, "\uE7C3"));
            create.IsEnabled = folder != null;
            menu.Items.Add(create);
            var paste = MenuAction("Paste", () => { if (folder != null) Paste(folder, () => _ = Browse(folder)); }, "Ctrl+V", "\uE77F");
            paste.IsEnabled = folder != null && HasFileClipboard();
            menu.Items.Add(paste);
            menu.Items.Add(new Separator());
            var selectAll = MenuAction("Select all", items.SelectAll, "Ctrl+A", "\uE8B3");
            selectAll.IsEnabled = displayed.Count > 0;
            menu.Items.Add(selectAll);
            var sort = MenuEntry("Sort by");
            foreach (var item in ExplorerSortMenu(() => _ = Browse(folder), picker: true)) sort.Items.Add(item);
            menu.Items.Add(sort);
            var view = MenuEntry("View");
            foreach (var value in Views)
                view.Items.Add(CheckedMenu(value, selectedView == value, () =>
                {
                    selectedView = value;
                    prefs.PickerViews[pickerKey] = value;
                    Save();
                    UpdateViewMenu();
                    ShowEntries(items.SelectedItems.OfType<FileEntry>().ToArray());
                }));
            menu.Items.Add(view);
            menu.Items.Add(new Separator());
            var copyPath = MenuAction("Copy folder path", () => { if (folder != null) CopyText(folder); }, null, "\uE8C8");
            copyPath.IsEnabled = folder != null;
            menu.Items.Add(copyPath);
            var terminal = MenuAction("Open in Terminal", () => { if (folder != null) OpenTerminal(folder); }, null, "\uE756");
            terminal.IsEnabled = folder != null;
            menu.Items.Add(terminal);
            var properties = MenuAction("Open Windows Properties", () => { if (folder != null) ShellExecute(folder, "properties"); }, null, "\uE946");
            properties.IsEnabled = folder != null;
            menu.Items.Add(properties);
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuAction("Refresh", () => _ = Browse(folder), "F5", "\uE72C"));
        };
        items.ContextMenuOpening += (_, args) =>
        {
            if (args.OriginalSource is DependencyObject target &&
                ItemsControl.ContainerFromElement(items, target) is ListBoxItem)
                args.Handled = true;
        };
        items.PreviewMouseRightButtonUp += (_, args) =>
        {
            if (args.OriginalSource is not DependencyObject target ||
                ItemsControl.ContainerFromElement(items, target) is not ListBoxItem row ||
                items.ItemContainerGenerator.ItemFromContainer(row) is not FileEntry entry) return;
            if (!items.SelectedItems.Contains(entry))
            {
                items.UnselectAll();
                items.SelectedItem = entry;
            }
            var menu = ItemMenu(entry.Path,
                selectedPaths: _ => items.SelectedItems.OfType<FileEntry>().Select(selected => selected.Path).ToArray(),
                openAction: _ => Activate(entry), shellOwner: dialog, refreshPicker: () => _ = Browse(folder));
            menu.PlacementTarget = row;
            menu.IsOpen = true;
            args.Handled = true;
        };

        var pickerBody = new Grid { Margin = new Thickness(8, 8, 0, 0) };
        pickerBody.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        pickerBody.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        pickerBody.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var places = new StackPanel { Margin = new Thickness(5, 0, 7, 0) };
        places.Children.Add(Text("QUICK ACCESS", 10, Faint, FontWeights.SemiBold));
        AddPlace("Home", "\uE80F", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        AddPlace("Desktop", "\uE8FC", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        AddPlace("Documents", "\uE8A5", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        AddPlace("Downloads", "\uE896", Native.KnownFolder("374DE290-123F-4565-9164-39C4925E467B"));
        AddPlace("Pictures", "\uEB9F", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
        AddPlace("Music", "\uE8D6", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
        AddPlace("Videos", "\uE714", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
        var navigationLifetime = new System.Threading.CancellationTokenSource();
        places.Children.Add(BuildPickerFolderTree(true, destination => _ = Browse(destination), navigationLifetime.Token));
        var favouriteFolders = prefs.Favorites.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).Take(6).ToArray();
        if (favouriteFolders.Length > 0)
        {
            places.Children.Add(Text("FAVOURITES", 10, Faint, FontWeights.SemiBold));
            foreach (var favourite in favouriteFolders) AddPlace(Path.GetFileName(favourite.TrimEnd(Path.DirectorySeparatorChar)) is { Length: > 0 } name ? name : favourite, "\uE734", favourite);
        }
        var recentFolders = prefs.PathHistory.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).Take(6).ToArray();
        if (recentFolders.Length > 0)
        {
            places.Children.Add(Text("RECENT", 10, Faint, FontWeights.SemiBold));
            foreach (var recent in recentFolders) AddPlace(recent, "\uE823", recent);
        }
        places.Children.Add(Text("PARTITIONS", 10, Faint, FontWeights.SemiBold));
        places.Children.Add(BuildPickerFolderTree(false, destination => _ = Browse(destination), navigationLifetime.Token));
        var placesScroll = new ScrollViewer
        {
            Content = places, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden
        };
        WheelScrollsSideways(placesScroll, always: false);
        AutomationProperties.SetName(placesScroll, "Quick access, favourites, recent folders, and partitions");
        At(pickerBody, placesScroll, 0, 0);
        At(pickerBody, new Border { Background = Edge }, 0, 1);
        At(pickerBody, list, 0, 2);
        Put(content, pickerBody);
        rescanSearch.Click += (_, _) =>
        {
            var host = IndexHost;
            if (!host.indexStarted) { ownsPickerIndex = host == this; host.StartIndex(); }
            else host.BuildIndex();
            message.Text = "Refreshing the PC search index…";
        };
        searchDelay.Tick += (_, _) => { searchDelay.Stop(); ApplyPickerSearch(); };
        searchField.TextChanged += (_, _) => { searchDelay.Stop(); searchDelay.Start(); };
        searchField.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && searchField.Text.Length > 0) { searchField.Clear(); e.Handled = true; }
            else if (e.Key == Key.Enter) { searchDelay.Stop(); ApplyPickerSearch(); e.Handled = true; }
        };
        pickerIndexPulse.Tick += (_, _) =>
        {
            if (searchField.Text.Trim().Length == 0 || searchDelay.IsEnabled || pickerMatching != null) return;
            var host = IndexHost;
            int revision; lock (host.indexGuard) revision = host.indexRevision;
            if (revision != pickerIndexRevision || pickerIndexing != host.indexing) ApplyPickerSearch();
        };
        dialog.Loaded += (_, _) => pickerIndexPulse.Start();
        items.SelectionChanged += (_, _) =>
        {
            if (!loading && searchField.Text.Trim().Length > 0 && items.SelectedItem is FileEntry selected)
                message.Text = selected.Path;
        };

        path.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter) return;
            args.Handled = true;
            OpenPath(navigateOnly: true);
        };
        dialog.PreviewKeyDown += (_, args) =>
        {
            if (args.Key is Key.F or Key.K && Keyboard.Modifiers == ModifierKeys.Control)
            { searchField.Focus(); searchField.SelectAll(); args.Handled = true; return; }
            if (args.Key != Key.L || Keyboard.Modifiers != ModifierKeys.Control) return;
            BeginPickerPathEdit(selectAll: true);
            args.Handled = true;
        };
        if (externalOwner.HasValue && filename != null)
            items.SelectionChanged += (_, _) =>
            {
                var selectedFiles = items.SelectedItems.OfType<FileEntry>().Where(entry => !entry.Folder).ToArray();
                if (selectedFiles.Length == 1) filename.Text = selectedFiles[0].Name;
                else if (selectedFiles.Length > 1) filename.Text = "";
            };
        items.PreviewKeyDown += (_, args) =>
        {
            var letter = LetterForKey(args.Key, Keyboard.Modifiers);
            if (letter != null)
            {
                var start = items.SelectedItem is FileEntry current ? Array.IndexOf(entries, current) : -1;
                for (var offset = 1; offset <= entries.Length; offset++)
                {
                    var index = (start + offset) % entries.Length;
                    var candidate = entries[index];
                    if (!candidate.Name.StartsWith(letter, StringComparison.CurrentCultureIgnoreCase)) continue;
                    while (displayed.Count <= index) displayed.Add(entries[displayed.Count]);
                    items.SelectedItems.Clear();
                    items.SelectedItem = candidate;
                    items.ScrollIntoView(candidate);
                    break;
                }
                args.Handled = true;
                return;
            }
            if (args.Key != Key.Enter || items.SelectedItem is not FileEntry entry) return;
            args.Handled = true;
            if (allowMultiple) ConfirmSelection();
            else Activate(entry);
        };
        items.MouseDoubleClick += (_, args) =>
        {
            if (args.OriginalSource is DependencyObject view && ItemsControl.ContainerFromElement(items, view) is ListBoxItem row &&
                items.ItemContainerGenerator.ItemFromContainer(row) is FileEntry entry)
                Activate(entry);
        };
        dialog.Closed += (_, _) =>
        {
            request++;
            searchDelay.Stop();
            pickerIndexPulse.Stop();
            pickerSearchRequest++;
            pickerMatching?.Cancel();
            if (ownsPickerIndex) IndexHost.StopIndex();
            navigationLifetime.Cancel();
            navigationLifetime.Dispose();
            ClearPickerViewportWork(items);
        };
        var previousDirectory = filePickerDirectory;
        var currentLocation = Location;
        string? FindInitialFolder() => Directory.Exists(initialDirectory) ? initialDirectory :
            !chooseFolder && Directory.Exists(previousDirectory) ? previousDirectory :
            Directory.Exists(currentLocation) ? currentLocation : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        dialog.Loaded += async (_, _) =>
        {
            if (filename != null)
            {
                filename.Focus();
                var stemLength = Path.GetFileNameWithoutExtension(filename.Text).Length;
                filename.Select(0, stemLength > 0 ? stemLength : filename.Text.Length);
            }
            var initialRequest = request;
            string? initial;
            if (externalOwner.HasValue)
            {
                items.Focus();
                message.Text = "Loading…";
                initial = await Task.Run(FindInitialFolder);
            }
            else initial = FindInitialFolder();
            if (!dialog.IsVisible || request != initialRequest) return;
            _ = Browse(string.IsNullOrWhiteSpace(initial) ? null : initial);
        };
        if (onClosing != null)
        {
            var closingSent = false;
            dialog.Closing += (_, _) =>
            {
                if (closingSent) return;
                closingSent = true;
                onClosing();
            };
        }
        if (externalOwner.HasValue)
            dialog.ContentRendered += (_, _) =>
            {
                PickerFocus.Bring(dialog);
                onShown?.Invoke();
            };
        if (hideOriginal != null)
        {
            // Hiding the focused Windows dialog makes Windows activate whichever window is next in line, which is how
            // another app briefly came to the front. Give focus to a tiny invisible Fylr window first, so hiding the
            // dialog changes nothing about who is active; the picker takes over from it a moment later.
            var focusHolder = new Window
            {
                Width = 1, Height = 1, Left = -32000, Top = -32000, WindowStyle = WindowStyle.None, ShowInTaskbar = false,
                AllowsTransparency = true, Background = Brushes.Transparent, ShowActivated = true, ResizeMode = ResizeMode.NoResize
            };
            try { focusHolder.Show(); PickerFocus.Bring(focusHolder); }
            catch (InvalidOperationException) { }
            var holderClosed = false;
            void CloseFocusHolder()
            {
                if (holderClosed) return;
                holderClosed = true;
                focusHolder.Close();
            }
            dialog.ContentRendered += (_, _) => CloseFocusHolder();
            dialog.Closed += (_, _) => CloseFocusHolder();
            // Hide the Windows dialog only now, right before the picker appears.
            hiddenOwner = hideOriginal();
            if (hiddenOwner == null)
            {
                CloseFocusHolder();
                dialog.Dispatcher.UnhandledException -= PickerActionFailed;
                navigationLifetime.Cancel();
                // The Windows dialog stays; hand focus straight back to it.
                if (externalOwner.HasValue) WindowsOpenDialog.ReturnFocusToOwner(externalOwner.Value);
                return null;
            }
        }
        if (dialog.ShowDialog() != true || result == null)
        {
            wantedWindowsPicker = useWindowsPicker;
            if (!useWindowsPicker)
            {
                var returnOwner = !externalOwner.HasValue ? IntPtr.Zero :
                    ownerIsApplication ? externalOwner.Value : WindowsOpenDialog.DialogOwner(externalOwner.Value);
                hiddenOwner?.CancelOriginal();
                WindowsOpenDialog.ReturnFocusToOwner(returnOwner);
            }
            return null;
        }
        if (!chooseFolder && !saving) filePickerDirectory = Path.GetDirectoryName(result[0]);
        lastPickerFilter = filter + 1;
        return result;

        async Task Browse(string? destination)
        {
            var generation = ++request;
            var extensions = filters.Length == 0 ? [] : filters[filter].Extensions;
            loading = true;
            confirm.IsEnabled = false;
            message.Text = "Loading…";
            try
            {
                var sort = prefs.Sort;
                var sortDescending = prefs.SortDescending;
                var visibility = CurrentFileVisibility;
                var nextEntries = await Task.Run(() => PickerEntries(destination, chooseFolder, extensions, visibility, sort, sortDescending));
                if (generation != request) return;
                if (!string.Equals(folder, destination, StringComparison.OrdinalIgnoreCase)) PlayFeedback(FeedbackCue.Navigation);
                if (!string.Equals(folder, destination, StringComparison.OrdinalIgnoreCase)) searchField.Clear();
                folder = destination;
                path.Text = folder ?? "";
                RefreshPickerBreadcrumbs();
                RememberPath(folder);
                up.IsEnabled = folder != null;
                if (newFolder != null) newFolder.IsEnabled = folder != null;
                folderEntries = nextEntries;
                ApplyPickerSearch();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                if (generation == request) message.Text = error.Message;
            }
            finally
            {
                if (generation == request)
                {
                    loading = false;
                    confirm.IsEnabled = true;
                }
            }
        }

        async void ApplyPickerSearch()
        {
            var generation = ++pickerSearchRequest;
            pickerMatching?.Cancel();
            var query = searchField.Text.Trim();
            if (query.Length == 0)
            {
                entries = folderEntries;
                ShowEntries();
                message.Text = entries.Length == 0 ? "No files or folders in this location" : "";
                return;
            }
            var host = IndexHost;
            if (!host.indexStarted && !visualTest)
            {
                ownsPickerIndex = host == this;
                host.StartIndex();
            }
            SearchBatch[] batches;
            lock (host.indexGuard) { batches = host.indexed.ToArray(); pickerIndexRevision = host.indexRevision; }
            pickerIndexing = host.indexing;
            var local = folderEntries;
            var extensions = filters.Length == 0 ? [] : filters[filter].Extensions.ToArray();
            var exclusions = prefs.SearchExclusions.ToArray();
            var visibility = CurrentFileVisibility;
            var exact = prefs.SearchExact;
            var fuzzy = prefs.SearchTypos;
            var limit = Math.Clamp(prefs.SearchLimit,25,5000);
            var cancel = new System.Threading.CancellationTokenSource();
            pickerMatching = cancel;
            message.Text = "Searching indexed files across this PC…";
            try
            {
                var results = await Task.Run(() =>
                {
                    var available = local.Length == 0 ? batches : batches.Append(new SearchBatch(local.Select(entry => new SearchEntry(entry.Path,entry.Folder)).ToArray())).ToArray();
                    return PickerIndexedMatches(available,query,extensions,chooseFolder,visibility,exclusions,exact,fuzzy,limit,cancel.Token);
                },cancel.Token);
                if (cancel.IsCancellationRequested || generation != pickerSearchRequest) return;
                var selectedPaths = items.SelectedItems.OfType<FileEntry>().Select(entry => entry.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                entries = results;
                ShowEntries(results.Where(entry => selectedPaths.Contains(entry.Path)).ToArray());
                message.Text = entries.Length > 0 ? $"{entries.Length:N0} indexed matches across this PC" : "No matching indexed files or folders";
                if (host.indexing) message.Text += " · Indexing drives; results will update";
                else if (host.IndexedCount == 0) message.Text += " · The PC index is not available yet";
            }
            catch (OperationCanceledException) { }
            finally { if (pickerMatching == cancel) pickerMatching = null; cancel.Dispose(); }
        }

        void AddPlace(string label, string glyph, string? destination)
        {
            var button = PickerAction(glyph, label, () => _ = Browse(destination));
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.Padding = new Thickness(9, 6, 5, 6);
            button.Margin = new Thickness(0, 2, 0, 0);
            button.ToolTip = destination ?? "Browse all drives";
            AutomationProperties.SetName(button, label);
            places.Children.Add(button);
        }

        IEnumerable<MenuItem> PickerLocationMenuItems()
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var items = new List<MenuItem>
            {
                MenuAction("Home", () => _ = Browse(home), null, "\uE80F"),
                MenuAction("Desktop", () => _ = Browse(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)), null, "\uE8FC"),
                MenuAction("Documents", () => _ = Browse(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)), null, "\uE8A5"),
                MenuAction("Downloads", () => _ = Browse(Native.KnownFolder("374DE290-123F-4565-9164-39C4925E467B")), null, "\uE896"),
                MenuAction("Pictures", () => _ = Browse(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)), null, "\uEB9F"),
                MenuAction("Music", () => _ = Browse(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)), null, "\uE8D6"),
                MenuAction("Videos", () => _ = Browse(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)), null, "\uE714"),
                MenuAction("This PC", () => _ = Browse(null), null, "\uEDA2")
            };
            foreach (var drive in DriveInfo.GetDrives())
            {
                var root = drive.Name;
                items.Add(MenuAction(LabelFor(root), () => _ = Browse(root), null, "\uEDA2"));
            }
            return items;
        }

        void BeginPickerPathEdit(bool selectAll)
        {
            pathView.Visibility = Visibility.Collapsed;
            path.Visibility = Visibility.Visible;
            UpdatePickerPathAction(editing: true);
            path.Text = folder ?? "";
            path.Focus();
            if (selectAll) path.SelectAll();
            else path.CaretIndex = path.Text.Length;
        }

        void RefreshPickerBreadcrumbs()
        {
            pathCrumbs.Children.Clear();
            path.Visibility = Visibility.Collapsed;
            pathView.Visibility = Visibility.Visible;
            UpdatePickerPathAction(editing: false);
            if (folder == null)
            {
                AddPickerCrumb("This PC", null);
                return;
            }
            try
            {
                var fullPath = Path.GetFullPath(folder);
                var root = Path.GetPathRoot(fullPath);
                AddPickerCrumb("This PC", null);
                if (string.IsNullOrEmpty(root)) return;
                AddPickerSeparator();
                AddPickerCrumb(LabelFor(root), root);
                var current = root;
                foreach (var part in fullPath[root.Length..].Split(
                    [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
                {
                    current = Path.Combine(current, part);
                    AddPickerSeparator();
                    AddPickerCrumb(part, current);
                }
            }
            catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
            {
                pathCrumbs.Children.Clear();
                AddPickerCrumb(folder, folder);
            }

            void AddPickerSeparator() => pathCrumbs.Children.Add(Text("›", 13, Muted));
            void AddPickerCrumb(string label, string? destination)
            {
                var button = ButtonFor(Text(label, 12, Ink, FontWeights.SemiBold), () => _ = Browse(destination), "Go to " + label);
                button.Padding = new Thickness(5, 2, 5, 2);
                button.Margin = new Thickness(0);
                button.MinHeight = 27;
                button.MinWidth = 0;
                button.Background = Brushes.Transparent;
                button.BorderBrush = Brushes.Transparent;
                pathCrumbs.Children.Add(button);
            }
        }

        void UpdatePickerPathAction(bool editing)
        {
            var label = editing ? "Go" : "Edit path";
            go.ToolTip = label;
            AutomationProperties.SetName(go, label);
            if (go.Content is TextBlock mark) mark.Text = editing ? "\uE72A" : "\uE70F";
        }

        Border PickerFileTileVisual(FileEntry entry, string layout, bool isDrive)
        {
            var tile = FileTileVisual(entry, layout, isDrive);
            tile.ToolTip = entry.Path;
            AutomationProperties.SetName(tile, DisplayFileName(entry));
            return tile;
        }

        void UpdateViewMenu()
        {
            var menu = viewButton.ContextMenu!;
            menu.Items.Clear();
            foreach (var candidate in Views)
            {
                menu.Items.Add(CheckedMenu(candidate, selectedView == candidate, () =>
                {
                    var selected = items.SelectedItems.OfType<FileEntry>().ToArray();
                    selectedView = candidate;
                    prefs.PickerViews[pickerKey] = candidate;
                    Save();
                    UpdateViewMenu();
                    ShowEntries(selected);
                }));
            }
        }

        void ShowEntries(FileEntry[]? selected = null)
        {
            ClearPickerViewportWork(items);
            items.ItemsSource = null;
            headings.Visibility = selectedView == "Details" ? Visibility.Visible : Visibility.Collapsed;
            listHeadings.Visibility = selectedView == "List" ? Visibility.Visible : Visibility.Collapsed;
            items.SetView(selectedView, folder == null, prefs.WiderItems);
            int count = entries.Length;
            if (selectedView is not ("List" or "Details" or "Content"))
            {
                var selectedEntries = selected?.ToHashSet();
                count = selectedEntries is { Count: > 0 }
                    ? Math.Max(PageSize, Array.FindLastIndex(entries, selectedEntries.Contains) + 1) : PageSize;
            }
            displayed = new ObservableCollection<FileEntry>(entries.Take(count));
            items.ItemsSource = displayed;
            if (selected is { Length: > 0 })
            {
                if (allowMultiple)
                    foreach (var entry in selected) items.SelectedItems.Add(entry);
                else items.SelectedItem = selected[0];
                items.ScrollIntoView(selected[0]);
            }
            UpdateMoreItemsVisibility();
        }

        void UpdateMoreItemsVisibility() => more.Visibility = displayed.Count < entries.Length ? Visibility.Visible : Visibility.Collapsed;

        void OpenPath(bool navigateOnly)
        {
            if (loading) return;
            var value = path.Text.Trim().Trim('"');
            if (value.Length != 0 && !string.Equals(value, folder, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var target = Path.IsPathFullyQualified(value) || folder == null ? Path.GetFullPath(value) : Path.GetFullPath(value, folder);
                    if (Directory.Exists(target))
                    {
                        if (saving && !navigateOnly) SaveInFolder(target);
                        else if (chooseFolder && !navigateOnly) Accept(target);
                        else _ = Browse(target);
                        return;
                    }
                    if (externalOwner.HasValue && filename != null && Directory.Exists(Path.GetDirectoryName(target)) &&
                        ValidDownloadFileName(Path.GetFileName(target)))
                    {
                        if (navigateOnly)
                        {
                            filename.Text = Path.GetFileName(target);
                            _ = Browse(Path.GetDirectoryName(target));
                        }
                        else Accept(target);
                        return;
                    }
                    if (!chooseFolder && !saving && File.Exists(target) && PickerMatches(target, filters[filter].Extensions))
                    {
                        Accept(target);
                        return;
                    }
                }
                catch (Exception error) when (error is IOException or ArgumentException or NotSupportedException or UnauthorizedAccessException) { }
                message.Text = chooseFolder || saving ? "Enter an existing folder path." : "Enter a folder or a matching file path.";
                return;
            }
            if (navigateOnly) return;
            if (externalOwner.HasValue && allowMultiple && filename != null && filename.Text.Length == 0 &&
                items.SelectedItems.OfType<FileEntry>().Count(entry => !entry.Folder) > 1)
            {
                ConfirmSelection();
                return;
            }
            if (saving)
            {
                SaveInFolder(searchField.Text.Trim().Length > 0 && items.SelectedItem is FileEntry { Folder:false } selected ? Path.GetDirectoryName(selected.Path) : folder);
                return;
            }
            ConfirmSelection();
        }

        void ConfirmSelection()
        {
            if (loading) return;
            if (allowMultiple)
            {
                var files = items.SelectedItems.OfType<FileEntry>().Where(entry => !entry.Folder)
                    .Select(entry => entry.Path).ToArray();
                if (files.Length > 0)
                {
                    if (files.Any(file => !File.Exists(file)))
                        message.Text = "A selected file is no longer available.";
                    else CompleteSelection(files);
                    return;
                }
            }
            if (items.SelectedItem is FileEntry entry)
            {
                if (chooseFolder && Directory.Exists(entry.Path)) Accept(entry.Path);
                else Activate(entry);
            }
            else if (chooseFolder && Directory.Exists(folder)) Accept(folder!);
            else message.Text = chooseFolder ? "Choose a folder." : "Select a file to open.";
        }

        void Activate(FileEntry entry)
        {
            if (loading) return;
            if (entry.Folder) _ = Browse(entry.Path);
            else if (filename != null)
            {
                filename.Text = entry.Name;
                if (externalOwner.HasValue) SaveInFolder(Path.GetDirectoryName(entry.Path));
                else
                {
                    if (searchField.Text.Trim().Length > 0) _ = Browse(Path.GetDirectoryName(entry.Path));
                    filename.Focus();
                    filename.SelectAll();
                }
            }
            else if (File.Exists(entry.Path)) Accept(entry.Path);
            else message.Text = "This file is no longer available.";
        }

        void SaveInFolder(string? destination)
        {
            if (destination == null || !Directory.Exists(destination))
            {
                message.Text = externalOwner.HasValue ? "Choose a destination folder." : "Choose a folder for this download.";
                return;
            }
            var name = filename!.Text;
            if (!ValidDownloadFileName(name))
            {
                message.Text = "Enter a valid file name.";
                filename.Focus();
                return;
            }
            var target = Path.Combine(destination, name);
            if (Directory.Exists(target) || (!externalOwner.HasValue && File.Exists(target)))
            {
                message.Text = "That name already exists. Enter a different file name.";
                filename.Focus();
                return;
            }
            Accept(target);
        }

        void Accept(string selection) => CompleteSelection([selection]);

        void CompleteSelection(string[] selection)
        {
            result = selection;
            dialog.DialogResult = true;
        }
    }

    static bool ValidDownloadFileName(string name)
    {
        if (name.Length is 0 or > 255 || name != name.Trim() || !ValidName(name)) return false;
        var dot = name.IndexOf('.');
        var stem = (dot < 0 ? name : name[..dot]).TrimEnd().ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$") return false;
        return stem.Length != 4 || (stem[..3] is not ("COM" or "LPT")) || !("123456789¹²³".Contains(stem[3]));
    }

    static bool PickerMatches(string path, string[] extensions) =>
        extensions.Length == 0 || extensions.Any(extension => extension is "*" or "*.*" or ".*") || extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    FileEntry[] PickerEntries(string? folder, bool chooseFolder, string[] extensions, ExplorerFileVisibility visibility, string sort, bool? sortDescending)
    {
        if (folder == null)
            return DriveInfo.GetDrives().Select(drive => ReadItem(drive.Name) ??
                new FileEntry(drive.Name, LabelFor(drive.Name), true, 0, DateTime.MinValue, "Drive")).ToArray();
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = false,
            AttributesToSkip = visibility.AttributesToSkip
        };
        var entries = new DirectoryInfo(folder).EnumerateFileSystemInfos("*", options)
            .Where(entry => visibility.Includes(entry.Attributes) && (entry is DirectoryInfo || (!chooseFolder && PickerMatches(entry.FullName, extensions))))
            .Select(entry => ReadItem(entry.FullName)).OfType<FileEntry>();
        var sorted = SortEntries(entries, sort, descending: sortDescending);
        if (prefs.Group)
            sorted = sorted.GroupBy(entry => entry.Kind).OrderByDescending(group => group.Key == "Folder")
                .ThenBy(group => group.Key).SelectMany(group => group);
        return sorted.ToArray();
    }

    void CreatePickerFolder(Window owner, string? parent, Action<string> created) => CreatePickerItem(owner, parent, true, created);

    void CreatePickerItem(Window owner, string? parent, bool createFolder, Action<string> created)
    {
        if (parent == null) return;
        var content = new StackPanel { Margin = new Thickness(16) };
        var name = PickerField(createFolder ? "New folder name" : "New text document name",
            createFolder ? "New folder" : "New document.txt");
        content.Children.Add(name);
        var message = Text("", 12, Muted);
        message.TextWrapping = TextWrapping.Wrap;
        content.Children.Add(message);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        content.Children.Add(buttons);
        var dialog = PickerWindow(createFolder ? "New folder" : "New text document", content, 400, 192, owner, resizable: false);
        var cancel = PickerAction("\uE711", "Cancel", () => dialog.DialogResult = false);
        cancel.IsCancel = true;
        cancel.Margin = new Thickness(0, 0, 7, 0);
        buttons.Children.Add(cancel);
        var create = PickerAction(createFolder ? "\uE8F4" : "\uE7C3", createFolder ? "Create folder" : "Create document", () =>
        {
            var value = name.Text.Trim();
            if (value.Length == 0 || !ValidName(value)) { message.Text = "Enter a valid name."; return; }
            if (!createFolder && !Path.HasExtension(value)) value += ".txt";
            try
            {
                var target = Path.Combine(parent, value);
                if (Path.Exists(target)) { message.Text = "An item already has that name."; return; }
                if (createFolder) Directory.CreateDirectory(target);
                else { using var document = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None); }
                dialog.DialogResult = true;
                created(target);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                message.Text = error.Message;
            }
        });
        create.SetResourceReference(BackgroundProperty, "FylrPickerPrimaryFill");
        create.IsDefault = true;
        buttons.Children.Add(create);
        dialog.Loaded += (_, _) => name.Focus();
        dialog.ShowDialog();
    }
}
