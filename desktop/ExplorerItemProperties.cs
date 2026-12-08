using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    sealed record ItemVersion(string? Description, string? FileVersion, string? Product, string? ProductVersion, string? Company,
        string? OriginalFilename, string? Copyright);
    sealed record DrivePropertyDetails(string? Label, string? Format, long Total, long Free, DriveType Type);
    sealed record ItemShortcut(string? Target, string? Arguments, string? WorkingDirectory, string? Description);
    sealed record ItemAccessRule(string Account, string Rights, AccessControlType Type, bool Inherited);
    sealed record ItemSecurityDetails(string? Owner, ItemAccessRule[] Rules, bool InheritsPermissions, int TotalRules);
    sealed record ItemPropertyDetails(string Path, string Name, string Kind, FileAttributes Attributes, long? Bytes,
        DateTime Created, DateTime Modified, DateTime Accessed, string? Target, ItemVersion? Version, DrivePropertyDetails? Drive,
        ItemShortcut? Shortcut, bool IsShortcut, bool Compatibility)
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
        var locked = versionable && ProtectedFiles.IsLocked(path);
        var version = ReadVersion();
        return new(path, name, kind, attributes, directory ? null : entry.Bytes,
            info.CreationTime, info.LastWriteTime, info.LastAccessTime, target, version, drive, shortcutInfo, shortcut, executable && !locked);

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

    static ItemSecurityDetails ReadItemSecurity(ItemPropertyDetails item, CancellationToken cancellation)
    {
        const AccessControlSections sections = AccessControlSections.Owner | AccessControlSections.Access;
        const int displayedRuleLimit = 128;
        FileSystemSecurity security = item.Folder
            ? new DirectoryInfo(item.Path).GetAccessControl(sections)
            : new FileInfo(item.Path).GetAccessControl(sections);
        var labels = new Dictionary<SecurityIdentifier, string>();
        string Name(SecurityIdentifier sid)
        {
            cancellation.ThrowIfCancellationRequested();
            if (labels.TryGetValue(sid, out var name)) return name;
            try { name = sid.Translate(typeof(NTAccount)).Value; }
            catch (IdentityNotMappedException) { name = sid.Value; }
            catch (SystemException) { name = sid.Value; }
            return labels[sid] = name;
        }

        var owner = security.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier ownerSid ? Name(ownerSid) : null;
        var entries = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier));
        var rules = entries.OfType<FileSystemAccessRule>().Take(displayedRuleLimit).Select(rule => new ItemAccessRule(
            Name((SecurityIdentifier)rule.IdentityReference), rule.FileSystemRights.ToString(), rule.AccessControlType,
            rule.IsInherited)).ToArray();
        return new(owner, rules, !security.AreAccessRulesProtected, entries.Count);
    }

    bool ShowItemProperties(string path, Window? owner = null, Action? refreshPicker = null)
    {
        if (!Path.IsPathFullyQualified(path)) return OpenWindowsItemProperties(path, owner);
        BuildItemPropertiesWindow(path, owner, refreshPicker).Show();
        return true;
    }

    bool OpenWindowsItemProperties(string path, Window? owner, string? page = null)
    {
        var window = ShownOwner(owner) ?? ShownOwner(BrowserOwner);
        var handle = window == null ? IntPtr.Zero : new WindowInteropHelper(window).Handle;
        if (TryWindowsPropertyPage(path, page, (type, target, startPage) => SHObjectProperties(handle, type, target, startPage)))
            return true;
        Notify("Windows could not open Properties for this item.");
        return false;
    }

    static bool TryWindowsPropertyPage(string path, string? page, Func<uint, string, string?, bool> open)
    {
        const uint filePath = 0x2, volumeGuid = 0x4;
        var drive = path.Length == 3 && path[1] == ':' && Path.GetPathRoot(path) == path;
        var type = drive ? volumeGuid : filePath;
        var target = drive ? path[..2] : path;
        return open(type, target, page) || page != null && open(type, target, null) ||
            drive && open(filePath, path, null);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern bool SHObjectProperties(IntPtr owner, uint objectType,
        [MarshalAs(UnmanagedType.LPWStr)] string objectName, [MarshalAs(UnmanagedType.LPWStr)] string? propertyPage);

    Window BuildItemPropertiesWindow(string path, Window? owner, Action? refreshPicker)
    {
        const FileAttributes mask = FileAttributes.Hidden | FileAttributes.ReadOnly;
        var content = new DockPanel();
        var details = Horizontal();
        details.Margin = new Thickness(17, 13, 17, 12);
        var footer = Horizontal();
        var commands = new StackPanel { Orientation = Orientation.Horizontal };
        Put(footer, commands, Dock.Right);
        var footerStatus = Text("", 12, Muted);
        footerStatus.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(footerStatus, AutomationLiveSetting.Polite);
        Put(footer, footerStatus);
        Put(content, PickerBand(footer, "FylrPickerFooterFill", new Thickness(0, 1, 0, 0), Box(16, 10)), Dock.Bottom);
        Put(content, details);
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
        Put(details, hero, Dock.Top);
        var pages = new TabControl();
        pages.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Fylr.Desktop;component/ControlPanelMouseTheme.xaml")
        });
        pages.Style = (Style)pages.Resources["FylrMouseTabs"];
        AutomationProperties.SetName(pages, "Properties pages");
        AutomationProperties.SetAutomationId(pages, "FylrItemPropertiesTabs");
        Put(details, pages);
        var (_, body) = AddPage("General", "General");
        pages.SelectedIndex = 0;
        var reading = Text("Reading properties…", 12, Muted);
        body.Children.Add(reading);

        var hidden = new CheckBox { Content = "Hidden" };
        var readOnly = new CheckBox { Content = "Read-only", Margin = new Thickness(18, 0, 0, 0) };
        var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        var original = (FileAttributes)0;
        TextBlock? attributesDetail = null;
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
                var sizes = DisplayProperties(item);
                if (sizes.Length > 0 && (item.Attributes & FileAttributes.ReparsePoint) == 0)
                {
                    var size = await Task.Run(() => FolderMetrics.Read(item.Path, token), token);
                    if (!closed)
                        foreach (var field in sizes)
                            field.Text = size.Readable ? (size.Complete ? "" : "At least ") + FormatPropertySize(size.Bytes) : "Unavailable";
                }
                else foreach (var field in sizes) field.Text = "Unavailable for linked folders";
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

        TextBlock[] DisplayProperties(ItemPropertyDetails item)
        {
            var sizes = new List<TextBlock>();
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
            var general = PropertySection(body, "General");
            AddPath(general, "Location", location ?? item.Path);
            if (item.Target is { } target) AddPath(general, "Target", target);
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
                original = item.Attributes & mask;
                hidden.IsChecked = (original & FileAttributes.Hidden) != 0;
                readOnly.IsChecked = (original & FileAttributes.ReadOnly) != 0;
                loadedAttributes = true;
                SyncApply();
            }
            if (item.Version is { } version)
            {
                var executable = PropertySection(body, "Version information");
                Fact(executable, "Description", version.Description);
                Fact(executable, "File version", version.FileVersion);
                Fact(executable, "Product", version.Product);
                Fact(executable, "Product version", version.ProductVersion);
                Fact(executable, "Company", version.Company);
            }
            AddNativePage(body, item.Path, "Windows properties", null, "General");

            if (item.Drive is { Type: not (DriveType.Network or DriveType.CDRom or DriveType.NoRootDirectory) } toolsDrive)
            {
                var (_, page) = AddPage("Tools", "Tools");
                var checks = PropertySection(page, "Drive maintenance");
                Fact(checks, "Drive", item.Path);
                Fact(checks, "File system", toolsDrive.Format);
                if (toolsDrive.Total > 0) Fact(checks, "Capacity", FormatPropertySize(toolsDrive.Total));
                Hint(checks, "Windows provides error checking and drive optimization for supported volumes.");
                AddNativePage(page, item.Path, "Open Windows drive tools", "Tools", "Tools");
            }
            if (item.Folder)
            {
                var (_, page) = AddPage("Sharing", "Sharing");
                var sharing = PropertySection(page, "Network sharing");
                AddPath(sharing, "Folder", item.Path);
                Hint(sharing, "Use Windows sharing settings to view or manage access over the network.");
                AddNativePage(page, item.Path, "Open Windows sharing", "Sharing", "Sharing");
            }
            if (item.IsShortcut)
            {
                var (_, page) = AddPage("Shortcut", "Shortcut");
                var link = PropertySection(page, "Stored shortcut");
                if (item.Shortcut is { } shortcut)
                {
                    Fact(link, "Description", shortcut.Description);
                    AddPath(link, "Target", shortcut.Target ?? "Unavailable or managed by Windows");
                    AddPath(link, "Arguments", shortcut.Arguments ?? "None");
                    AddPath(link, "Start in", shortcut.WorkingDirectory ?? "Not specified");
                }
                else Hint(link, "Fylr could not read the stored shortcut.");
                AddNativePage(page, item.Path, "Open Windows shortcut settings", "Shortcut", "Shortcut");
            }
            if (item.Compatibility)
            {
                var (_, page) = AddPage("Compatibility", "Compatibility");
                var compatibility = PropertySection(page, "Application compatibility");
                Fact(compatibility, "Program", item.Name);
                Fact(compatibility, "File version", item.Version?.FileVersion);
                Hint(compatibility, "Compatibility mode and application display settings are managed by Windows.");
                AddNativePage(page, item.Path, "Open Windows compatibility", "Compatibility", "Compatibility");
            }

            AddSecurityPage(item);
            var (_, info) = AddPage("Details", "Details");
            var metadata = PropertySection(info, "File information");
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
            AddNativePage(info, item.Path, "Open Windows details", "Details", "Details");

            if (!item.Attributes.HasFlag(FileAttributes.ReparsePoint) && item.Drive?.Type is not (DriveType.CDRom or DriveType.NoRootDirectory))
            {
                var (_, page) = AddPage("Previous versions", "PreviousVersions");
                var previous = PropertySection(page, "Backups and snapshots");
                AddPath(previous, "Location", item.Path);
                Hint(previous, "Windows shows versions available from backups or snapshots for this location.");
                AddNativePage(page, item.Path, "Open Windows previous versions", "Previous Versions", "PreviousVersions");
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
                    picture.Content = IconVisual(item.Path, "\uE8B7", 28, Violet);
                    refreshPicker?.Invoke();
                });
                appearance.Children.Add(actions);
                AddNativePage(page, item.Path, "Open Windows customization", "Customize", "Customize");
            }
            return sizes.ToArray();
        }

        void AddSecurityPage(ItemPropertyDetails item)
        {
            var (tab, page) = AddPage("Security", "Security");
            AddNativePage(page, item.Path, "Open Windows permissions", "Security", "Security");
            var access = PropertySection(page, "Owner and access rules");
            var status = Hint(access, "Select Security to read access rules.");
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            var loaded = false;
            pages.SelectionChanged += async (_, args) =>
            {
                if (args.OriginalSource != pages || pages.SelectedItem != tab || loaded || closed) return;
                loaded = true;
                status.Text = "Reading access rules…";
                try
                {
                    var security = await Task.Run(() => ReadItemSecurity(item, token), token).ConfigureAwait(false);
                    await UpdateSecurityPage(() =>
                    {
                        access.Children.Remove(status);
                        Fact(access, "Owner", security.Owner ?? "Unavailable");
                        Fact(access, "Inheritance", security.InheritsPermissions ? "Enabled" : "Disabled");
                        if (security.Rules.Length == 0) Hint(access, "Windows did not return any standard access entries.");
                        foreach (var rule in security.Rules)
                        {
                            var rights = $"{rule.Type} · {rule.Rights}" + (rule.Inherited ? " · Inherited" : "");
                            Fact(access, rule.Account, rights);
                        }
                        if (security.TotalRules > security.Rules.Length)
                            Hint(access, $"Showing {security.Rules.Length:N0} of {security.TotalRules:N0} access entries. Open Windows permissions for the full list.");
                    }).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException or ArgumentException or Win32Exception)
                {
                    await UpdateSecurityPage(() => status.Text = "Windows did not make the owner or access rules available for this item.").ConfigureAwait(false);
                }
            };

            async Task UpdateSecurityPage(Action update)
            {
                var dispatcher = pages.Dispatcher;
                if (token.IsCancellationRequested || dispatcher.HasShutdownStarted) return;
                try
                {
                    await dispatcher.InvokeAsync(() =>
                    {
                        if (!closed && !token.IsCancellationRequested) update();
                    }, DispatcherPriority.Background, token).Task.ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested || dispatcher.HasShutdownStarted) { }
            }
        }

        (TabItem Tab, StackPanel Body) AddPage(string title, string id)
        {
            var page = new StackPanel { Margin = new Thickness(0, 0, 4, 0) };
            var scroll = new ScrollViewer
            {
                Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            var tab = new TabItem { Header = title, Content = scroll, Style = (Style)pages.Resources["FylrMouseTab"] };
            AutomationProperties.SetAutomationId(tab, "FylrItemProperties" + id);
            pages.Items.Add(tab);
            return (tab, page);
        }

        void AddNativePage(StackPanel panel, string itemPath, string label, string? startPage, string id)
        {
            var actions = new WrapPanel();
            var action = AddAction(actions, "\uE8A7", label, () => OpenWindowsItemProperties(itemPath, dialog, startPage));
            AutomationProperties.SetAutomationId(action, "FylrWindowsProperties" + id);
            panel.Children.Add(actions);
        }

        static TextBlock Hint(StackPanel panel, string text)
        {
            var hint = Text(text, 12, Muted);
            hint.TextWrapping = TextWrapping.Wrap;
            hint.Margin = new Thickness(0, 4, 0, 2);
            panel.Children.Add(hint);
            return hint;
        }

        StackPanel PropertySection(StackPanel panel, string label)
        {
            var section = new StackPanel();
            var caption = Text(label, 14, Ink, FontWeights.SemiBold);
            caption.Margin = new Thickness(0, 0, 0, 7);
            section.Children.Add(caption);
            var card = PickerBand(section, "FylrPickerActionFill", new Thickness(1), new Thickness(12));
            card.CornerRadius = new CornerRadius(9);
            card.Margin = new Thickness(0, 0, 0, 10);
            panel.Children.Add(card);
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
            caption.ToolTip = label;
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
                hidden.IsEnabled = readOnly.IsEnabled = true;
                if (applied is { } result)
                {
                    original = result & mask;
                    if (attributesDetail != null) attributesDetail.Text = result.ToString();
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
