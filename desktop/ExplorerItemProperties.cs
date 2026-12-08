using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    sealed record ItemVersion(string? Description, string? FileVersion, string? Product, string? ProductVersion, string? Company,
        string? OriginalFilename, string? Copyright);
    sealed record DrivePropertyDetails(string? Label, string? Format, long Total, long Free, DriveType Type);
    sealed record ItemShortcut(string? Target, string? Arguments, string? WorkingDirectory, string? Description);
    sealed record ItemPropertyDetails(string Path, string Name, string Kind, FileAttributes Attributes, long? Bytes,
        DateTime Created, DateTime Modified, DateTime Accessed, string? Target, ItemVersion? Version, DrivePropertyDetails? Drive,
        ItemShortcut? Shortcut, bool IsShortcut, bool Compatibility, bool Locked)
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
        var shortcutInfo = shortcut ? ReadShortcut() : null;
        var target = shortcut ? shortcutInfo?.Target : ReadOptionalTarget();
        var executable = !directory && extension.Equals(".exe", StringComparison.OrdinalIgnoreCase);
        var versionable = executable || !directory && extension.Equals(".dll", StringComparison.OrdinalIgnoreCase);
        var locked = !directory && ProtectedFiles.IsLocked(path);
        var version = ReadVersion();
        return new(path, name, kind, attributes, directory ? null : entry.Bytes,
            info.CreationTime, info.LastWriteTime, info.LastAccessTime, target, version, drive, shortcutInfo, shortcut, executable && !locked, locked);

        DrivePropertyDetails ReadDrive()
        {
            try
            {
                var driveInfo = new DriveInfo(path);
                if (driveInfo.IsReady) return new(NonEmpty(driveInfo.VolumeLabel), driveInfo.DriveFormat, driveInfo.TotalSize,
                    driveInfo.AvailableFreeSpace, driveInfo.DriveType);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            return new(null, null, 0, 0, DriveType.Unknown);
        }

        ItemShortcut? ReadShortcut()
        {
            try
            {
                var link = ControlPanelStartShortcut.ReadShortcutProperties(path);
                return new(NonEmpty(link.Target), NonEmpty(link.Arguments), NonEmpty(link.WorkingDirectory), NonEmpty(link.Description));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or COMException or ArgumentException)
            { return null; }
        }

        string? ReadOptionalTarget()
        {
            try
            {
                return (attributes & FileAttributes.ReparsePoint) != 0 ? NonEmpty(info.LinkTarget) : null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or COMException) { return null; }
        }

        ItemVersion? ReadVersion()
        {
            if (!versionable || locked) return null;
            try
            {
                var versionInfo = FileVersionInfo.GetVersionInfo(path);
                var result = new ItemVersion(NonEmpty(versionInfo.FileDescription), NonEmpty(versionInfo.FileVersion),
                    NonEmpty(versionInfo.ProductName), NonEmpty(versionInfo.ProductVersion), NonEmpty(versionInfo.CompanyName),
                    NonEmpty(versionInfo.OriginalFilename), NonEmpty(versionInfo.LegalCopyright));
                return result == new ItemVersion(null, null, null, null, null, null, null) ? null : result;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception) { return null; }
        }

        static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    bool ShowItemProperties(string path, Window? owner = null, Action? refreshPicker = null)
    {
        if (!Path.IsPathFullyQualified(path))
        {
            Notify("Properties are available for files, folders, and drives.");
            return false;
        }
        BuildItemPropertiesWindow(path, owner, refreshPicker).Show();
        return true;
    }

    Window BuildItemPropertiesWindow(string path, Window? owner, Action? refreshPicker)
    {
        const FileAttributes mask = FileAttributes.Hidden | FileAttributes.ReadOnly | FileAttributes.Archive | FileAttributes.NotContentIndexed;
        var content = new DockPanel();
        var details = Horizontal();
        details.Margin = new Thickness(11, 7, 11, 0);
        var footer = Horizontal();
        var commands = new StackPanel { Orientation = Orientation.Horizontal };
        Put(footer, commands, Dock.Right);
        var footerStatus = Text("", 12, Muted);
        footerStatus.TextWrapping = TextWrapping.Wrap;
        footerStatus.Margin = new Thickness(0, 0, 7, 0);
        AutomationProperties.SetLiveSetting(footerStatus, AutomationLiveSetting.Polite);
        Put(footer, footerStatus);
        Put(content, PickerBand(footer, "FylrPickerFooterFill", new Thickness(0, 1, 0, 0), Box(11, 6)), Dock.Bottom);
        Put(content, details);
        var workArea = SystemParameters.WorkArea;
        var dialog = BuildPickerWindow("Properties", content, Math.Min(500, workArea.Width * .94),
            Math.Min(465, workArea.Height * .92), owner ?? this, resizable: true, nativeOwner: default,
            showTitleIcon: false, independent: false, compactCaption: true);
        dialog.MinWidth = Math.Min(350, dialog.Width);
        dialog.MinHeight = Math.Min(330, dialog.Height);
        AutomationProperties.SetAutomationId(dialog, "FylrItemPropertiesWindow");
        KeyboardNavigation.SetTabNavigation(content, KeyboardNavigationMode.Cycle);
        var close = ItemPropertyAction("\uE711", "Close", dialog.Close);
        dialog.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            dialog.Close();
        };
        var apply = ItemPropertyAction("\uE73E", "Apply", () => { });
        AutomationProperties.SetName(apply, "Apply changes");
        apply.IsEnabled = false;
        apply.Visibility = Visibility.Collapsed;
        apply.Margin = new Thickness(0, 0, 5, 0);
        apply.SetResourceReference(BackgroundProperty, "FylrPickerPrimaryFill");
        commands.Children.Add(apply);
        commands.Children.Add(close);

        var initialName = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        var identityTitle = Text(initialName.Length == 0 ? path : initialName, 15, Ink, FontWeights.SemiBold);
        identityTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        identityTitle.ToolTip = path;
        var identityKind = Text("", 11.5, Muted);
        identityKind.MaxWidth = 120;
        identityKind.Margin = new Thickness(8, 0, 0, 0);
        identityKind.TextTrimming = TextTrimming.CharacterEllipsis;
        var identity = Horizontal();
        identity.Margin = new Thickness(2, 0, 2, 6);
        var picture = new ContentControl
        {
            Content = Glyph("\uE7C3", 22, Violet), VerticalAlignment = VerticalAlignment.Center,
            Width = 29, Height = 29, Margin = new Thickness(0, 0, 8, 0)
        };
        Put(identity, picture);
        Put(identity, identityKind, Dock.Right);
        Put(identity, identityTitle);
        Put(details, identity, Dock.Top);
        var pages = new TabControl();
        pages.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Fylr.Desktop;component/ExplorerItemPropertiesTheme.xaml")
        });
        pages.Style = (Style)pages.Resources["FylrItemPropertyTabs"];
        AppTypography.SetBaseSize(pages, 12);
        KeyboardNavigation.SetTabIndex(pages, 0);
        AutomationProperties.SetName(pages, "Properties pages");
        AutomationProperties.SetAutomationId(pages, "FylrItemPropertiesTabs");
        Put(details, pages);
        var (generalTab, body) = AddPage("General", "General");
        pages.SelectedIndex = 0;
        var reading = Text("Reading properties…", 12, Muted);
        body.Children.Add(reading);

        var hidden = new CheckBox { Content = "Hidden" };
        var readOnly = new CheckBox { Content = "Read-only", Margin = new Thickness(18, 0, 0, 0) };
        var archive = new CheckBox { Content = "Ready for archiving" };
        var indexed = new CheckBox { Content = "Allow content indexing", Margin = new Thickness(18, 0, 0, 0) };
        var attributesControls = new[] { hidden, readOnly, archive, indexed };
        var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        var original = (FileAttributes)0;
        TextBlock? attributesDetail = null;
        bool loadedAttributes = false, saving = false, closed = false, started = false;
        apply.Click += (_, _) => SaveAttributes();
        pages.SelectionChanged += (_, args) =>
        {
            if (args.OriginalSource == pages) SyncApply();
        };
        foreach (var toggle in attributesControls)
        {
            toggle.Checked += (_, _) => SyncApply();
            toggle.Unchecked += (_, _) => SyncApply();
        }
        dialog.Closed += (_, _) => { closed = true; lifetime.Cancel(); lifetime.Dispose(); };
        dialog.Loaded += (_, _) =>
        {
            if (started) return;
            started = true;
            RunItemPropertyWork(dialog, token, () => ReadItemProperties(path), item =>
            {
                var sizes = DisplayProperties(item);
                if (sizes.Length == 0) return;
                if (item.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    ShowSize("Unavailable for linked folders");
                else
                    RunItemPropertyWork(dialog, token, () => FolderMetrics.Read(item.Path, token),
                        size => ShowSize(size.Readable ? (size.Complete ? "" : "At least ") + FormatPropertySize(size.Bytes) : "Unavailable"),
                        _ => ShowSize("Unavailable"));

                void ShowSize(string value)
                {
                    foreach (var field in sizes) field.Text = value;
                }
            }, error =>
            {
                body.Children.Clear();
                var issue = Text("Fylr could not read this item’s properties.", 14, Ink, FontWeights.SemiBold);
                issue.TextWrapping = TextWrapping.Wrap;
                body.Children.Add(issue);
                var explanation = Text(error.Message, 12, Muted);
                explanation.TextWrapping = TextWrapping.Wrap;
                body.Children.Add(explanation);
            });
        };
        return dialog;

        TextBlock[] DisplayProperties(ItemPropertyDetails item)
        {
            var sizes = new List<TextBlock>();
            body.Children.Clear();
            identityTitle.Text = item.Name;
            identityKind.Text = item.Kind;
            identityKind.ToolTip = item.Kind;
            picture.Content = IconVisual(item.Path, item.Drive != null ? "\uEDA2" : item.Folder ? "\uE8B7" : "\uE7C3", 23, Violet);
            var location = Path.GetDirectoryName(item.Path);
            var general = PropertySection(body);
            AddPath(general, "Location", location ?? item.Path);
            if (item.Target is { } target) AddPath(general, "Target", target);
            var tools = new WrapPanel { Margin = new Thickness(0, 3, 0, 5) };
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
            general.Children.Add(tools);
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
            else sizes.Add(Fact(general, "Size", "Calculating…"));
            Fact(general, "Created", item.Created.ToString("G", CultureInfo.CurrentCulture));
            Fact(general, "Modified", item.Modified.ToString("G", CultureInfo.CurrentCulture));
            Fact(general, "Accessed", item.Accessed.ToString("G", CultureInfo.CurrentCulture));

            if (CanEditItemAttributes(item.Path))
            {
                var attributes = PropertySection(body, "Attributes");
                var toggles = new WrapPanel();
                toggles.Children.Add(hidden);
                toggles.Children.Add(readOnly);
                attributes.Children.Add(toggles);
                var advanced = new WrapPanel { Margin = new Thickness(0, 4, 0, 0), Children = { archive, indexed } };
                attributes.Children.Add(advanced);
                original = item.Attributes & mask;
                DisplayAttributes(original);
                loadedAttributes = true;
                SyncApply();
            }
            if (item.Drive is { Type: not (DriveType.Network or DriveType.CDRom or DriveType.NoRootDirectory) } toolsDrive)
            {
                var (_, page) = AddPage("Tools", "Tools");
                var checks = PropertySection(page, "Drive maintenance");
                Fact(checks, "Drive", item.Path);
                Fact(checks, "File system", toolsDrive.Format);
                if (toolsDrive.Total > 0) Fact(checks, "Capacity", FormatPropertySize(toolsDrive.Total));
                PopulateDriveMaintenance(checks, item, token);
            }
            if (item.Folder)
            {
                var (tab, page) = AddPage("Sharing", "Sharing");
                BuildItemSharingPage(item, pages, tab, page, dialog, token);
            }
            if (item.IsShortcut)
            {
                var (_, page) = AddPage("Shortcut", "Shortcut");
                PopulateItemShortcut(page, item, dialog, refreshPicker);
            }
            if (item.Compatibility)
            {
                var (_, page) = AddPage("Compatibility", "Compatibility");
                PopulateItemCompatibility(page, item);
            }

            var (securityTab, securityPage) = AddPage("Security", "Security");
            BuildItemSecurityPage(item, pages, securityTab, securityPage, dialog, token);
            var (infoTab, info) = AddPage("Details", "Details");
            var metadata = PropertySection(info);
            Fact(metadata, "Name", item.Name);
            Fact(metadata, "Type", item.Kind);
            AddPath(metadata, "Full path", item.Path);
            if (item.Bytes is { } bytes) Fact(metadata, "Size", FormatPropertySize(bytes));
            else if (item.Drive is { } volume)
            {
                Fact(metadata, "File system", volume.Format);
                Fact(metadata, "Capacity", volume.Total > 0 ? FormatPropertySize(volume.Total) : "Unavailable");
                if (volume.Total > 0) Fact(metadata, "Free space", FormatPropertySize(volume.Free));
            }
            else sizes.Add(Fact(metadata, "Size", "Calculating…"));
            Fact(metadata, "Created", item.Created.ToString("G", CultureInfo.CurrentCulture));
            Fact(metadata, "Modified", item.Modified.ToString("G", CultureInfo.CurrentCulture));
            Fact(metadata, "Accessed", item.Accessed.ToString("G", CultureInfo.CurrentCulture));
            attributesDetail = Fact(metadata, "Attributes", item.Attributes.ToString());
            if (item.Version is { } detailsVersion)
            {
                var versionCard = PropertySection(info, "Version information");
                Fact(versionCard, "Description", detailsVersion.Description);
                Fact(versionCard, "File version", detailsVersion.FileVersion);
                Fact(versionCard, "Product", detailsVersion.Product);
                Fact(versionCard, "Product version", detailsVersion.ProductVersion);
                Fact(versionCard, "Company", detailsVersion.Company);
                Fact(versionCard, "Original filename", detailsVersion.OriginalFilename);
                Fact(versionCard, "Copyright", detailsVersion.Copyright);
            }
            if (!item.Folder && !item.IsShortcut && !item.Locked)
                PopulateShellDetails(info, pages, infoTab, item, token);

            if (!item.Attributes.HasFlag(FileAttributes.ReparsePoint) && item.Drive?.Type is not (DriveType.CDRom or DriveType.NoRootDirectory))
            {
                var (tab, page) = AddPage("Previous versions", "PreviousVersions");
                var previous = PropertySection(page, "Backups and snapshots");
                AddPath(previous, "Location", item.Path);
                PopulatePreviousVersions(previous, pages, tab, dialog, item, token);
            }
            if (item.Folder && item.Drive == null)
            {
                var (_, page) = AddPage("Customize", "Customize");
                var appearance = PropertySection(page, "Folder appearance");
                AddPath(appearance, "Folder", item.Path);
                var actions = new WrapPanel();
                AddAction(actions, "\uE790", "Change icon in Fylr", () =>
                {
                    ChangeIcon(item.Path, owner: dialog);
                    picture.Content = IconVisual(item.Path, "\uE8B7", 23, Violet);
                    refreshPicker?.Invoke();
                });
                appearance.Children.Add(actions);
                PopulateFolderCustomization(appearance, item, () =>
                {
                    picture.Content = IconVisual(item.Path, "\uE8B7", 23, Violet);
                    refreshPicker?.Invoke();
                });
            }
            return sizes.ToArray();
        }

        (TabItem Tab, StackPanel Body) AddPage(string title, string id)
        {
            var page = new StackPanel { Margin = new Thickness(2, 7, 4, 5) };
            var scroll = new ScrollViewer
            {
                Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            var tab = new TabItem { Header = title, Content = scroll, Style = (Style)pages.Resources["FylrItemPropertyTab"] };
            AutomationProperties.SetAutomationId(tab, "FylrItemProperties" + id);
            pages.Items.Add(tab);
            return (tab, page);
        }

        static StackPanel PropertySection(StackPanel panel, string? label = null)
        {
            var section = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            if (label != null)
            {
                if (panel.Children.Count != 0)
                {
                    var divider = new Border { Height = 1, Margin = new Thickness(0, 0, 0, 6) };
                    divider.SetResourceReference(Border.BackgroundProperty, "FylrChromeEdge");
                    section.Children.Add(divider);
                }
                var caption = Text(label, 12.5, Ink, FontWeights.SemiBold);
                caption.Margin = new Thickness(0, 0, 0, 3);
                section.Children.Add(caption);
            }
            panel.Children.Add(section);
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
            row.Margin = new Thickness(0, 2, 0, 2);
            var caption = Text(label, 12, Muted);
            caption.Width = 108;
            caption.Margin = new Thickness(0, 0, 5, 0);
            caption.ToolTip = label;
            caption.TextWrapping = TextWrapping.Wrap;
            caption.VerticalAlignment = VerticalAlignment.Top;
            AutomationProperties.SetLabeledBy(value, caption);
            Put(row, caption);
            Put(row, value);
            card.Children.Add(row);
        }

        Button AddAction(WrapPanel panel, string glyph, string label, Action action)
        {
            var button = ItemPropertyAction(glyph, label, action);
            button.Margin = new Thickness(0, 0, 5, 3);
            panel.Children.Add(button);
            return button;
        }

        FileAttributes Chosen() => (hidden.IsChecked == true ? FileAttributes.Hidden : 0) |
            (readOnly.IsChecked == true ? FileAttributes.ReadOnly : 0) |
            (archive.IsChecked == true ? FileAttributes.Archive : 0) |
            (indexed.IsChecked == false ? FileAttributes.NotContentIndexed : 0);

        void DisplayAttributes(FileAttributes flags)
        {
            hidden.IsChecked = flags.HasFlag(FileAttributes.Hidden);
            readOnly.IsChecked = flags.HasFlag(FileAttributes.ReadOnly);
            archive.IsChecked = flags.HasFlag(FileAttributes.Archive);
            indexed.IsChecked = !flags.HasFlag(FileAttributes.NotContentIndexed);
        }

        void SyncApply()
        {
            var generalIsActive = pages.SelectedItem == generalTab;
            var pending = loadedAttributes && Chosen() != original;
            apply.IsEnabled = generalIsActive && pending && !saving;
            apply.Visibility = loadedAttributes && generalIsActive ? Visibility.Visible : Visibility.Collapsed;
            footerStatus.Visibility = generalIsActive || saving ? Visibility.Visible : Visibility.Collapsed;
        }

        void SaveAttributes()
        {
            if (!loadedAttributes || saving) return;
            var chosen = Chosen();
            var changed = (chosen ^ original) & mask;
            if (changed == 0) return;
            saving = true;
            foreach (var toggle in attributesControls) toggle.IsEnabled = false;
            footerStatus.Text = "Applying changes…";
            SyncApply();
            FileAttributes? applied = null;
            RunFileAction("Properties updated.", () =>
            {
                UpdateItemAttributes(path, changed, chosen);
                applied = File.GetAttributes(path);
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
                foreach (var toggle in attributesControls) toggle.IsEnabled = true;
                if (applied is { } result)
                {
                    original = result & mask;
                    if (attributesDetail != null) attributesDetail.Text = result.ToString();
                    DisplayAttributes(result);
                    footerStatus.Text = (result & changed) == (chosen & changed) ? "Changes applied" : "Windows did not keep all selected attributes.";
                }
                else footerStatus.Text = "Fylr could not change these attributes.";
                SyncApply();
            });
        }
    }

    Button ItemPropertyAction(string icon, string title, Action action)
    {
        var button = PickerAction(icon, title, action);
        button.MinHeight = 28;
        button.Padding = Box(7, 3);
        return button;
    }

    static string FormatPropertySize(long bytes) => bytes switch
    {
        1 => "1 byte",
        < 1024 => $"{bytes:N0} bytes",
        _ => $"{SizeText(bytes)} ({bytes:N0} bytes)"
    };
}
