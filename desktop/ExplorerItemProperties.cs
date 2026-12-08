using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    sealed record ItemVersion(string? Description, string? FileVersion, string? Product, string? ProductVersion, string? Company);
    sealed record DrivePropertyDetails(string? Label, string? Format, long Total, long Free);
    sealed record ItemPropertyDetails(string Path, string Name, string Kind, FileAttributes Attributes, long? Bytes,
        DateTime Created, DateTime Modified, DateTime Accessed, string? Target, ItemVersion? Version, DrivePropertyDetails? Drive)
    {
        public bool Folder => (Attributes & FileAttributes.Directory) != 0;
    }

    static ItemPropertyDetails ReadItemProperties(string path)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var attributes = File.GetAttributes(path);
        var directory = (attributes & FileAttributes.Directory) != 0;
        FileSystemInfo info = directory ? new DirectoryInfo(path) : new FileInfo(path);
        var name = Path.GetFileName(path);
        var parent = Path.GetDirectoryName(path);
        var drive = directory && parent == null && path.Length == 3 ? ReadDrive() : null;
        if (name.Length == 0) name = drive?.Label is { } volume ? $"{volume} ({path[..2]})" : path;
        var entry = EntryFromInfo(info, path, name, attributes);
        var extension = Path.GetExtension(path);
        var shortcut = !directory && extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase);
        var kind = drive != null ? "Drive" : shortcut ? "Shortcut" : entry.Kind;
        var target = ReadOptionalTarget();
        var version = ReadVersion();
        return new(path, name, kind, attributes, directory ? null : entry.Bytes,
            info.CreationTime, info.LastWriteTime, info.LastAccessTime, target, version, drive);

        DrivePropertyDetails ReadDrive()
        {
            try
            {
                var driveInfo = new DriveInfo(path);
                if (driveInfo.IsReady) return new(NonEmpty(driveInfo.VolumeLabel), driveInfo.DriveFormat, driveInfo.TotalSize, driveInfo.AvailableFreeSpace);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            return new(null, null, 0, 0);
        }

        string? ReadOptionalTarget()
        {
            try
            {
                if (shortcut) return NonEmpty(ControlPanelStartShortcut.ReadShortcutTarget(path));
                return (attributes & FileAttributes.ReparsePoint) != 0 ? NonEmpty(info.LinkTarget) : null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or COMException) { return null; }
        }

        ItemVersion? ReadVersion()
        {
            if (directory || !extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) &&
                !extension.Equals(".dll", StringComparison.OrdinalIgnoreCase)) return null;
            try
            {
                if (ProtectedFiles.IsLocked(path)) return null;
                var versionInfo = FileVersionInfo.GetVersionInfo(path);
                var result = new ItemVersion(NonEmpty(versionInfo.FileDescription), NonEmpty(versionInfo.FileVersion),
                    NonEmpty(versionInfo.ProductName), NonEmpty(versionInfo.ProductVersion), NonEmpty(versionInfo.CompanyName));
                return result == new ItemVersion(null, null, null, null, null) ? null : result;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception) { return null; }
        }

        static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    bool ShowItemProperties(string path, Window? owner = null, Action? refreshPicker = null)
    {
        if (!Path.IsPathFullyQualified(path)) return OpenWindowsItemProperties(path, owner);
        BuildItemPropertiesWindow(path, owner, refreshPicker).Show();
        return true;
    }

    bool OpenWindowsItemProperties(string path, Window? owner)
    {
        var window = ShownOwner(owner) ?? ShownOwner(BrowserOwner);
        if (SHObjectProperties(window == null ? IntPtr.Zero : new WindowInteropHelper(window).Handle, 0x2, path, null)) return true;
        Notify("Windows could not open Properties for this item.");
        return false;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern bool SHObjectProperties(IntPtr owner, uint objectType,
        [MarshalAs(UnmanagedType.LPWStr)] string objectName, [MarshalAs(UnmanagedType.LPWStr)] string? propertyPage);

    Window BuildItemPropertiesWindow(string path, Window? owner, Action? refreshPicker)
    {
        const FileAttributes mask = FileAttributes.Hidden | FileAttributes.ReadOnly;
        var content = new DockPanel();
        var details = new StackPanel();
        var footer = Horizontal();
        var commands = new StackPanel { Orientation = Orientation.Horizontal };
        Put(footer, commands, Dock.Right);
        var footerStatus = Text("", 12, Muted);
        footerStatus.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(footerStatus, AutomationLiveSetting.Polite);
        Put(footer, footerStatus);
        Put(content, PickerBand(footer, "FylrPickerFooterFill", new Thickness(0, 1, 0, 0), Box(16, 10)), Dock.Bottom);
        Put(content, new ScrollViewer
        {
            Content = details, Margin = new Thickness(17, 13, 17, 12),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        var dialog = PickerWindow("Properties", content, Math.Min(650, SystemParameters.WorkArea.Width * .95),
            Math.Min(620, SystemParameters.WorkArea.Height * .91), owner ?? this, showTitleIcon: false);
        dialog.MinWidth = Math.Min(445, dialog.Width);
        dialog.MinHeight = Math.Min(320, dialog.Height);
        AutomationProperties.SetAutomationId(dialog, "FylrItemPropertiesWindow");
        KeyboardNavigation.SetTabNavigation(content, KeyboardNavigationMode.Cycle);
        var close = PickerAction("\uE711", "Close", dialog.Close);
        dialog.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            dialog.Close();
        };
        var apply = PickerAction("\uE73E", "Apply changes", () => { });
        apply.IsEnabled = false;
        apply.Margin = new Thickness(8, 0, 0, 0);
        apply.SetResourceReference(BackgroundProperty, "FylrPickerPrimaryFill");
        commands.Children.Add(close);
        commands.Children.Add(apply);

        var initialName = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        var identityTitle = Text(initialName.Length == 0 ? path : initialName, 21, Ink, FontWeights.SemiBold);
        identityTitle.TextWrapping = TextWrapping.Wrap;
        var identityKind = Text("", 12, Muted);
        var identity = Horizontal();
        var picture = new ContentControl { Content = Glyph("\uE7C3", 26, Violet), VerticalAlignment = VerticalAlignment.Center };
        var pictureBox = Pill(picture, CardSurface, 8, Box(10, 10), Edge);
        pictureBox.Width = pictureBox.Height = 50;
        pictureBox.Margin = new Thickness(0, 0, 12, 0);
        Put(identity, pictureBox);
        Put(identity, new StackPanel { Children = { identityTitle, identityKind } });
        var hero = PickerBand(identity, "FylrPickerActionFill", new Thickness(1), new Thickness(12));
        hero.CornerRadius = new CornerRadius(10);
        hero.Margin = new Thickness(0, 0, 0, 10);
        details.Children.Add(hero);
        var body = new StackPanel();
        details.Children.Add(body);
        var reading = Text("Reading properties…", 12, Muted);
        body.Children.Add(reading);

        var hidden = new CheckBox { Content = "Hidden" };
        var readOnly = new CheckBox { Content = "Read-only", Margin = new Thickness(18, 0, 0, 0) };
        var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        var original = (FileAttributes)0;
        bool loadedAttributes = false, saving = false, closed = false, started = false;
        apply.Click += (_, _) => SaveAttributes();
        hidden.Checked += (_, _) => SyncApply();
        hidden.Unchecked += (_, _) => SyncApply();
        readOnly.Checked += (_, _) => SyncApply();
        readOnly.Unchecked += (_, _) => SyncApply();
        dialog.Closed += (_, _) => { closed = true; lifetime.Cancel(); lifetime.Dispose(); };
        dialog.Loaded += async (_, _) =>
        {
            if (started) return;
            started = true;
            close.Focus();
            try
            {
                var item = await Task.Run(() => ReadItemProperties(path), token);
                if (closed) return;
                var folderSize = DisplayProperties(item);
                if (folderSize != null && (item.Attributes & FileAttributes.ReparsePoint) == 0)
                {
                    var size = await Task.Run(() => FolderMetrics.Read(item.Path, token), token);
                    if (!closed) folderSize.Text = size.Readable
                        ? (size.Complete ? "" : "At least ") + FormatPropertySize(size.Bytes)
                        : "Unavailable";
                }
                else if (folderSize != null) folderSize.Text = "Unavailable for linked folders";
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
            {
                if (!closed)
                {
                    body.Children.Clear();
                    var issue = Text("Fylr could not read this item’s properties.", 14, Ink, FontWeights.SemiBold);
                    issue.TextWrapping = TextWrapping.Wrap;
                    body.Children.Add(issue);
                    var explanation = Text(error.Message, 12, Muted);
                    explanation.TextWrapping = TextWrapping.Wrap;
                    body.Children.Add(explanation);
                    body.Children.Add(PickerAction("\uE8A7", "Windows properties", () => OpenWindowsItemProperties(path, dialog)));
                }
            }
        };
        return dialog;

        TextBlock? DisplayProperties(ItemPropertyDetails item)
        {
            body.Children.Clear();
            identityTitle.Text = item.Name;
            identityKind.Text = item.Kind;
            picture.Content = IconVisual(item.Path, item.Drive != null ? "\uEDA2" : item.Folder ? "\uE8B7" : "\uE7C3", 28, Violet);
            var location = Path.GetDirectoryName(item.Path);
            var tools = new WrapPanel { Margin = new Thickness(0, 1, 0, 8) };
            AddAction(tools, "\uE8C8", "Copy path", () => CopyText(item.Path));
            if (location != null) AddAction(tools, "\uE838", "Open location", () =>
            {
                dialog.Close();
                if (owner == null) OpenFileLocation(item.Path);
                else if (browserSession != null) browserSession.Open(new BrowserActivation(location, null, false) { Select = item.Path });
                else OpenBrowserWindow(location);
            });
            if (CanEditItemAttributes(item.Path)) AddAction(tools, "\uE8AC", "Rename", () =>
            {
                dialog.Close();
                PromptToRename(item.Path, refreshPicker);
            });
            body.Children.Add(tools);
            var general = PropertySection("General");
            AddPath(general, "Location", location ?? item.Path);
            if (item.Target is { } target) AddPath(general, "Target", target);
            TextBlock? folderSize = null;
            if (item.Drive is { } drive)
            {
                if (drive.Format != null) Fact(general, "File system", drive.Format);
                if (drive.Total > 0)
                {
                    Fact(general, "Capacity", FormatPropertySize(drive.Total));
                    Fact(general, "Free space", FormatPropertySize(drive.Free));
                    general.Children.Add(DriveCapacityBar(drive.Total, drive.Free));
                }
                else Fact(general, "Capacity", "Unavailable");
            }
            else if (item.Bytes is { } size) Fact(general, "Size", FormatPropertySize(size));
            else folderSize = Fact(general, "Size", "Calculating…");
            Fact(general, "Created", item.Created.ToString("G", CultureInfo.CurrentCulture));
            Fact(general, "Modified", item.Modified.ToString("G", CultureInfo.CurrentCulture));
            Fact(general, "Accessed", item.Accessed.ToString("G", CultureInfo.CurrentCulture));

            if (CanEditItemAttributes(item.Path))
            {
                var attributes = PropertySection("Attributes");
                var toggles = new WrapPanel();
                toggles.Children.Add(hidden);
                toggles.Children.Add(readOnly);
                attributes.Children.Add(toggles);
                original = item.Attributes & mask;
                hidden.IsChecked = (original & FileAttributes.Hidden) != 0;
                readOnly.IsChecked = (original & FileAttributes.ReadOnly) != 0;
                loadedAttributes = true;
                SyncApply();
            }
            if (item.Version is { } version)
            {
                var executable = PropertySection("Version information");
                Fact(executable, "Description", version.Description);
                Fact(executable, "File version", version.FileVersion);
                Fact(executable, "Product", version.Product);
                Fact(executable, "Product version", version.ProductVersion);
                Fact(executable, "Company", version.Company);
            }
            var advanced = new WrapPanel();
            var native = AddAction(advanced, "\uE8A7", "Windows properties", () => OpenWindowsItemProperties(item.Path, dialog));
            native.ToolTip = "Windows security, previous versions, and extension-specific settings";
            body.Children.Add(advanced);
            return folderSize;
        }

        StackPanel PropertySection(string label)
        {
            var section = new StackPanel();
            var caption = Text(label, 14, Ink, FontWeights.SemiBold);
            caption.Margin = new Thickness(0, 0, 0, 7);
            section.Children.Add(caption);
            var card = PickerBand(section, "FylrPickerActionFill", new Thickness(1), new Thickness(12));
            card.CornerRadius = new CornerRadius(9);
            card.Margin = new Thickness(0, 0, 0, 10);
            body.Children.Add(card);
            return section;
        }

        static TextBlock Fact(StackPanel card, string label, string? value)
        {
            var reading = Text(value ?? "", 12.5, Ink);
            reading.TextWrapping = TextWrapping.Wrap;
            if (value != null) AddRow(card, label, reading);
            return reading;
        }

        static void AddPath(StackPanel card, string label, string value)
        {
            var field = new TextBox
            {
                Text = value, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
                Padding = new Thickness(0), TextWrapping = TextWrapping.Wrap, ToolTip = value
            };
            AutomationProperties.SetName(field, label);
            AddRow(card, label, field);
        }

        static void AddRow(StackPanel card, string label, FrameworkElement value)
        {
            var row = Horizontal();
            row.Margin = new Thickness(0, 3, 0, 3);
            var caption = Text(label, 12, Muted);
            caption.Width = 118;
            caption.VerticalAlignment = VerticalAlignment.Top;
            Put(row, caption);
            Put(row, value);
            card.Children.Add(row);
        }

        Button AddAction(WrapPanel panel, string glyph, string label, Action action)
        {
            var button = PickerAction(glyph, label, action);
            button.Margin = new Thickness(0, 0, 6, 4);
            panel.Children.Add(button);
            return button;
        }

        FileAttributes Chosen() => (hidden.IsChecked == true ? FileAttributes.Hidden : 0) |
            (readOnly.IsChecked == true ? FileAttributes.ReadOnly : 0);

        void SyncApply() => apply.IsEnabled = loadedAttributes && !saving && Chosen() != original;

        void SaveAttributes()
        {
            if (!loadedAttributes || saving) return;
            var chosen = Chosen();
            var changed = (chosen ^ original) & mask;
            if (changed == 0) return;
            saving = true;
            hidden.IsEnabled = readOnly.IsEnabled = false;
            footerStatus.Text = "Applying changes…";
            SyncApply();
            FileAttributes? applied = null;
            RunFileAction("Properties updated.", () =>
            {
                UpdateItemAttributes(path, changed, chosen);
                applied = File.GetAttributes(path) & mask;
                if ((applied & changed) != (chosen & changed)) throw new IOException("Windows did not keep all selected attributes.");
            }, completed: () =>
            {
                if (applied != null)
                {
                    RefreshItemAttributeViews([path]);
                    refreshPicker?.Invoke();
                }
                if (closed) return;
                saving = false;
                hidden.IsEnabled = readOnly.IsEnabled = true;
                if (applied is { } result)
                {
                    original = result;
                    hidden.IsChecked = (result & FileAttributes.Hidden) != 0;
                    readOnly.IsChecked = (result & FileAttributes.ReadOnly) != 0;
                    footerStatus.Text = (result & changed) == (chosen & changed) ? "Changes applied" : "Windows did not keep all selected attributes.";
                }
                else footerStatus.Text = "Fylr could not change these attributes.";
                SyncApply();
            });
        }
    }

    static string FormatPropertySize(long bytes) => bytes switch
    {
        1 => "1 byte",
        < 1024 => $"{bytes:N0} bytes",
        _ => $"{SizeText(bytes)} ({bytes:N0} bytes)"
    };
}
