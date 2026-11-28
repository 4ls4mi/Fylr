using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Threading.Tasks;

namespace Fylr;

sealed partial class FylrWindow
{
    string? filePickerDirectory;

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
        string? saveName = null, Window? owner = null)
    {
        var saving = saveName != null;
        var chooseFolder = !saving && filters.Length == 0;
        var filter = 0;
        var request = 0;
        var loading = false;
        string? folder = null;
        string? result = null;
        var selectedView = prefs.Layouts.TryGetValue("folders", out var savedView) && Views.Contains(savedView) ? savedView : "Details";
        FileEntry[] entries = [];
        ObservableCollection<FileEntry> displayed = [];
        var content = new DockPanel { Margin = new Thickness(18) };
        var navigation = Horizontal();
        navigation.Margin = new Thickness(0, 0, 0, 10);
        Put(content, navigation, Dock.Top);

        var path = PickerField(chooseFolder || saving ? "Folder path" : "File or folder path");
        path.MinWidth = 90;
        path.Margin = new Thickness(5, 0, 5, 0);
        var up = IconButton("\uE74A", "Up one folder", () => { });
        Button? newFolder = null;

        var footer = Horizontal();
        footer.LastChildFill = false;
        footer.Margin = new Thickness(0, 10, 0, 0);
        Put(content, footer, Dock.Bottom);
        var message = Text("", 12, Muted);
        message.TextWrapping = TextWrapping.Wrap;
        message.Margin = new Thickness(0, 7, 0, 0);
        AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
        Put(content, message, Dock.Bottom);

        TextBox? filename = null;
        if (saving)
        {
            var nameRow = Horizontal();
            nameRow.Margin = new Thickness(0, 8, 0, 0);
            filename = PickerField("File name", saveName!);
            Put(nameRow, new Label { Content = "_File name", Target = filename, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center });
            Put(nameRow, filename);
            Put(content, nameRow, Dock.Bottom);
        }

        var items = new PickerListBox(FileTileVisual)
        {
            Foreground = Ink, BorderBrush = Edge, BorderThickness = new Thickness(1),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(4)
        };
        items.SetResourceReference(BackgroundProperty, "FylrPickerCardFill");
        AutomationProperties.SetName(items, chooseFolder ? "Folders" : "Files and folders");
        var list = new DockPanel();
        var headings = FileDetailsHeading(sortable: false);
        Put(list, headings, Dock.Top);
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
        Put(content, list);

        var dialog = PickerWindow(title, content, 780, 550, owner ?? (saving ? null : this));
        dialog.MinWidth = 430;
        dialog.MinHeight = 330;
        var confirm = ButtonFor(saving ? "Save" : chooseFolder ? "Choose folder" : "Open", () => { });
        confirm.Background = ThemeBrush("#493467");
        confirm.Padding = Box(13, 5);
        confirm.IsDefault = true;
        confirm.IsEnabled = false;
        Put(footer, confirm, Dock.Right);
        var cancel = ButtonFor("Cancel", () => dialog.DialogResult = false);
        cancel.IsCancel = true;
        cancel.Margin = new Thickness(0, 0, 7, 0);
        Put(footer, cancel, Dock.Right);
        up.Click += (_, _) =>
        {
            if (folder != null) _ = Browse(Directory.GetParent(folder)?.FullName);
        };
        Put(navigation, up);
        Put(navigation, IconButton("\uE80F", "Home folder", () => _ = Browse(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))));
        Put(navigation, IconButton("\uEDA2", "Drives", () => _ = Browse(null)));
        var viewButton = Capsule("\uE80A", "View", () => { });
        viewButton.Margin = new Thickness(0);
        SetDropdown(viewButton, []);
        UpdateViewMenu();
        Put(navigation, viewButton, Dock.Right);
        Put(navigation, ButtonFor("Go", () => OpenPath(navigateOnly: true)), Dock.Right);
        Put(navigation, path);
        confirm.Click += (_, _) => OpenPath(navigateOnly: false);
        if (chooseFolder || saving)
        {
            newFolder = ButtonFor("New folder", () => CreatePickerFolder(dialog, folder, child => _ = Browse(child)));
            newFolder.IsEnabled = false;
            Put(footer, newFolder);
        }
        else if (filters.Length > 1)
        {
            var filterButton = Capsule("\uE71C", filters[0].Label, () => { });
            filterButton.Margin = new Thickness(0);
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

        path.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter) return;
            args.Handled = true;
            OpenPath(navigateOnly: true);
        };
        dialog.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.L || Keyboard.Modifiers != ModifierKeys.Control) return;
            path.Focus();
            path.SelectAll();
            args.Handled = true;
        };
        items.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter || items.SelectedItem is not FileEntry entry) return;
            args.Handled = true;
            Activate(entry);
        };
        items.MouseDoubleClick += (_, args) =>
        {
            if (args.OriginalSource is DependencyObject view && ItemsControl.ContainerFromElement(items, view) is ListBoxItem row &&
                items.ItemContainerGenerator.ItemFromContainer(row) is FileEntry entry)
                Activate(entry);
        };
        dialog.Closed += (_, _) => request++;
        var initial = Directory.Exists(initialDirectory) ? initialDirectory :
            !chooseFolder && Directory.Exists(filePickerDirectory) ? filePickerDirectory :
            Directory.Exists(Location) ? Location : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        dialog.Loaded += (_, _) =>
        {
            _ = Browse(string.IsNullOrWhiteSpace(initial) ? null : initial);
            if (filename != null)
            {
                filename.Focus();
                var stemLength = Path.GetFileNameWithoutExtension(filename.Text).Length;
                filename.Select(0, stemLength > 0 ? stemLength : filename.Text.Length);
            }
        };
        if (dialog.ShowDialog() != true || result == null) return null;
        if (!chooseFolder && !saving) filePickerDirectory = Path.GetDirectoryName(result);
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
                var nextEntries = await Task.Run(() => PickerEntries(destination, chooseFolder, extensions, prefs.Hidden, prefs.Sort));
                if (generation != request) return;
                folder = destination;
                path.Text = folder ?? "";
                up.IsEnabled = folder != null;
                if (newFolder != null) newFolder.IsEnabled = folder != null;
                entries = nextEntries;
                ShowEntries();
                message.Text = entries.Length == 0 ? chooseFolder ? "No subfolders" : "No matching files or folders" : "";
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

        void UpdateViewMenu()
        {
            var menu = viewButton.ContextMenu!;
            menu.Items.Clear();
            foreach (var candidate in Views)
            {
                menu.Items.Add(CheckedMenu(candidate, selectedView == candidate, () =>
                {
                    var selected = items.SelectedItem as FileEntry;
                    selectedView = candidate;
                    UpdateViewMenu();
                    ShowEntries(selected);
                }));
            }
        }

        void ShowEntries(FileEntry? selected = null)
        {
            items.ItemsSource = null;
            headings.Visibility = selectedView == "Details" ? Visibility.Visible : Visibility.Collapsed;
            items.SetView(selectedView, folder == null, prefs.WiderItems);
            var count = selectedView is "Details" or "Content" ? entries.Length :
                Math.Max(PageSize, selected == null ? 0 : Array.IndexOf(entries, selected) + 1);
            displayed = new ObservableCollection<FileEntry>(entries.Take(count));
            items.ItemsSource = displayed;
            if (selected != null)
            {
                items.SelectedItem = selected;
                items.ScrollIntoView(selected);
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
            if (saving)
            {
                SaveInFolder(folder);
                return;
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
                filename.Focus();
                filename.SelectAll();
            }
            else if (File.Exists(entry.Path)) Accept(entry.Path);
            else message.Text = "This file is no longer available.";
        }

        void SaveInFolder(string? destination)
        {
            if (destination == null || !Directory.Exists(destination))
            {
                message.Text = "Choose a folder for this download.";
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
            if (Path.Exists(target))
            {
                message.Text = "That name already exists. Enter a different file name.";
                filename.Focus();
                return;
            }
            Accept(target);
        }

        void Accept(string selection)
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
        extensions.Length == 0 || extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    FileEntry[] PickerEntries(string? folder, bool chooseFolder, string[] extensions, bool showHidden, string sort)
    {
        if (folder == null)
            return DriveInfo.GetDrives().Select(drive => ReadItem(drive.Name) ??
                new FileEntry(drive.Name, LabelFor(drive.Name), true, 0, DateTime.MinValue, "Drive")).ToArray();
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = false,
            AttributesToSkip = showHidden ? 0 : FileAttributes.Hidden | FileAttributes.System
        };
        var entries = new DirectoryInfo(folder).EnumerateFileSystemInfos("*", options)
            .Where(entry => entry is DirectoryInfo || (!chooseFolder && PickerMatches(entry.FullName, extensions)))
            .Select(entry => ReadItem(entry.FullName)).OfType<FileEntry>();
        return SortEntries(entries, sort).ToArray();
    }

    void CreatePickerFolder(Window owner, string? parent, Action<string> created)
    {
        if (parent == null) return;
        var content = new StackPanel { Margin = new Thickness(16) };
        var name = PickerField("New folder name");
        content.Children.Add(name);
        var message = Text("", 12, Muted);
        message.TextWrapping = TextWrapping.Wrap;
        content.Children.Add(message);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        content.Children.Add(buttons);
        var dialog = PickerWindow("New folder", content, 400, 192, owner, resizable: false);
        var cancel = ButtonFor("Cancel", () => dialog.DialogResult = false);
        cancel.IsCancel = true;
        buttons.Children.Add(cancel);
        var create = ButtonFor("Create folder", () =>
        {
            var value = name.Text.Trim();
            if (value.Length == 0 || !ValidName(value)) { message.Text = "Enter a valid folder name."; return; }
            try
            {
                var target = Path.Combine(parent, value);
                if (Path.Exists(target)) { message.Text = "An item already has that name."; return; }
                Directory.CreateDirectory(target);
                dialog.DialogResult = true;
                created(target);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                message.Text = error.Message;
            }
        });
        create.Background = ThemeBrush("#493467");
        create.IsDefault = true;
        buttons.Children.Add(create);
        dialog.Loaded += (_, _) => name.Focus();
        dialog.ShowDialog();
    }
}
