using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

static partial class Program
{
    static void VerifyItemProperties(Window browser)
    {
        VerifyItemPropertyChoices(browser);
        var folder = Directory.CreateTempSubdirectory("Fylr-item-properties-");
        var file = Path.Combine(folder.FullName, "Document.txt");
        var versioned = Path.Combine(folder.FullName, "Versioned.dll");
        var executable = Path.Combine(folder.FullName, "Versioned.exe");
        var shortcut = Path.Combine(folder.FullName, "Document link.lnk");
        File.WriteAllText(file, "properties fixture");
        var modified = new DateTime(2024, 7, 8, 12, 13, 14, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, modified);
        File.SetAttributes(file, FileAttributes.Archive | FileAttributes.Hidden);
        var read = Browser.GetMethod("ReadItemProperties", BindingFlags.Static | BindingFlags.NonPublic)!;
        try
        {
            var item = read.Invoke(null, [file])!;
            var type = item.GetType();
            Check((string)type.GetProperty("Name")!.GetValue(item)! == "Document.txt" &&
                (string)type.GetProperty("Kind")!.GetValue(item)! == "TXT file" &&
                (long?)type.GetProperty("Bytes")!.GetValue(item) == new FileInfo(file).Length &&
                ((DateTime)type.GetProperty("Modified")!.GetValue(item)!).ToUniversalTime() == modified,
                "Fylr Properties reads the filesystem name, type, exact size, and timestamp");
            Check(((FileAttributes)type.GetProperty("Attributes")!.GetValue(item)! & FileAttributes.Hidden) != 0,
                "Fylr Properties reads the current hidden attribute");

            File.Copy(Browser.Assembly.Location, versioned);
            var version = type.GetProperty("Version")!.GetValue(read.Invoke(null, [versioned]))!;
            Check(version.GetType().GetProperty("FileVersion")!.GetValue(version) is string { Length: > 0 },
                "Fylr Properties reads version information from a real PE resource");

            object? shell = null, link = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!);
                link = ((dynamic)shell!).CreateShortcut(shortcut);
                ((dynamic)link!).TargetPath = file;
                ((dynamic)link).Arguments = "--sample \"with spaces\"";
                ((dynamic)link).WorkingDirectory = folder.FullName;
                ((dynamic)link).Description = "Stored shortcut comments";
                ((dynamic)link).Save();
            }
            finally
            {
                if (link != null && Marshal.IsComObject(link)) Marshal.FinalReleaseComObject(link);
                if (shell != null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);
            }
            var linkDetails = read.Invoke(null, [shortcut])!;
            Check((string)type.GetProperty("Kind")!.GetValue(linkDetails)! == "Shortcut" &&
                type.GetProperty("Target")!.GetValue(linkDetails) is string target &&
                Environment.ExpandEnvironmentVariables(target).Equals(file, StringComparison.OrdinalIgnoreCase),
                "Fylr Properties displays a stored file shortcut target without launching it");
            var savedLink = type.GetProperty("Shortcut")!.GetValue(linkDetails)!;
            Check(savedLink.GetType().GetProperty("Arguments")!.GetValue(savedLink) is "--sample \"with spaces\"" &&
                savedLink.GetType().GetProperty("WorkingDirectory")!.GetValue(savedLink) is string startIn &&
                startIn == folder.FullName &&
                savedLink.GetType().GetProperty("Description")!.GetValue(savedLink) is "Stored shortcut comments",
                "Shortcut metadata preserves stored arguments, the working folder, and comments");

            var dialog = (Window)Call(browser, "BuildItemPropertiesWindow", file, null, null)!;
            try
            {
                Check(AutomationProperties.GetAutomationId(dialog) == "FylrItemPropertiesWindow" && !dialog.IsVisible,
                    "the standard action builds a native Fylr Properties window without showing it in the fixture");
                Check(dialog.Width <= 500 && dialog.Height <= 465,
                    "Properties opens at the compact initial size");
                dialog.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                Until(() => Walk(dialog).OfType<TextBlock>().Any(text => text.Text == "TXT file"), "item details did not render");
                var controls = Walk(dialog).ToArray();
                var pages = PropertiesTabs(dialog);
                Check(Headers(pages).SequenceEqual(["General", "Security", "Details", "Previous versions"]) &&
                    (pages.SelectedItem as TabItem)?.Header is "General", "ordinary files show applicable Properties tabs and open on General");
                var hidden = controls.OfType<CheckBox>().Single(control => control.Content as string == "Hidden");
                var readOnly = controls.OfType<CheckBox>().Single(control => control.Content as string == "Read-only");
                var apply = controls.OfType<Button>().Single(control => AutomationProperties.GetName(control) == "Apply changes");
                Check(controls.OfType<TextBox>().Any(field => field.IsReadOnly && field.Text == folder.FullName) &&
                    controls.OfType<Button>().Any(button => AutomationProperties.GetName(button) == "Copy path") &&
                    !HasWindowsAction(dialog),
                    "General includes a selectable location and keeps its controls inside Fylr");
                Check(hidden.IsChecked == true && readOnly.IsChecked == false && !apply.IsEnabled, "attribute controls reflect the saved file flags");
                readOnly.IsChecked = true;
                Check(apply.IsEnabled, "editing an attribute enables Apply");
                readOnly.IsChecked = false;
                Check(!apply.IsEnabled, "restoring the original attributes disables Apply");

                var detailsPage = Page(pages, "Details");
                Check(Walk(detailsPage).OfType<TextBlock>().Any(text => text.Text == "TXT file") &&
                    Walk(detailsPage).OfType<TextBlock>().Any(text => text.Text == "Hidden, Archive") &&
                    Walk(detailsPage).OfType<TextBox>().Any(field => field.IsReadOnly && field.Text == file),
                    "Details shows real type, attributes and a selectable full path");
                var securityPage = Page(pages, "Security");
                Check(Walk(securityPage).OfType<TextBlock>().Any(text => text.Text == "Select Security to read access rules."),
                    "Security waits until the tab is first selected");
                var sync = SynchronizationContext.Current;
                SynchronizationContext.SetSynchronizationContext(null);
                try { pages.SelectedItem = securityPage; }
                finally { SynchronizationContext.SetSynchronizationContext(sync); }
                Until(() => Walk(securityPage).OfType<TextBlock>().Any(text => text.Text.StartsWith("Owner: ", StringComparison.Ordinal)),
                    "security owner was not loaded");
                Check(Walk(securityPage).OfType<ListBox>().Any(list => AutomationProperties.GetName(list) == "Permission entries" &&
                    list.Items.Cast<object>().Any(rule => rule.ToString()!.Contains("Allow · ", StringComparison.Ordinal))) &&
                    HasButton(securityPage, "Change owner") && HasButton(securityPage, "Add permission") &&
                    HasButton(securityPage, "Check my access") && !HasWindowsAction(securityPage),
                    "Security shows real access rules and provides in-app owner and permission editors");
                var history = Page(pages, "Previous versions");
                Check(HasButton(history, "Refresh versions") && HasButton(history, "Restore a copy…") && !HasWindowsAction(history),
                    "Previous versions can list and restore copy data in Fylr");
                pages.SelectedItem = history;
                Until(() => Walk(history).OfType<Button>().Any(button => AutomationProperties.GetName(button) == "Refresh versions" &&
                    button.IsEnabled), "the configured snapshot provider did not finish responding");
                Check(Walk(history).OfType<TextBlock>().Any(text =>
                    text.Text.Contains("snapshots", StringComparison.OrdinalIgnoreCase) ||
                    text.Text == "Choose the version to open or save as a copy."),
                    "Previous versions reports the real availability of snapshots inside Fylr");
            }
            finally { dialog.Close(); }

            var folderDialog = (Window)Call(browser, "BuildItemPropertiesWindow", folder.FullName, null, null)!;
            try
            {
                folderDialog.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                Until(() => Walk(folderDialog).OfType<TextBlock>().Any(text =>
                    text.Text.EndsWith("bytes)", StringComparison.Ordinal)), "folder size did not finish loading");
                Check(Walk(folderDialog).OfType<TextBlock>().Any(text => text.Text == "Folder"),
                    "the same Properties interface calculates folder size asynchronously");
                var pages = PropertiesTabs(folderDialog);
                Check(Headers(pages).SequenceEqual(["General", "Sharing", "Security", "Details", "Previous versions", "Customize"]) &&
                    HasButton(Page(pages, "Sharing"), "Share folder") && HasButton(Page(pages, "Sharing"), "Stop sharing"),
                    "folders have in-app SMB management actions under Sharing");
                var customize = Page(pages, "Customize");
                Check(HasButton(customize, "Save folder view") && HasButton(customize, "Restore default icon") &&
                    HasButton(customize, "Change icon in Fylr") &&
                    pages.Items.OfType<TabItem>().All(tab => tab.Focusable &&
                        !string.IsNullOrEmpty(AutomationProperties.GetAutomationId(tab))),
                    "Customize edits saved folder layouts and icons inside Fylr");
            }
            finally { folderDialog.Close(); }

            VerifySpecialPage(shortcut, "Shortcut", page =>
            {
                var arguments = ById<TextBox>(page, "FylrShortcutArguments");
                Until(() => arguments.IsEnabled && !arguments.IsReadOnly && arguments.Text == "--sample \"with spaces\"", "shortcut arguments did not load");
                Check(ById<ComboBox>(page, "FylrShortcutShowCommand").SelectedItem is string { Length: > 0 },
                    "Shortcut Properties displays the current window mode as a readable choice");
                var applyShortcut = ById<Button>(page, "FylrShortcutApply");
                arguments.Text = "--changed";
                Check(applyShortcut.IsEnabled, "editing real Shortcut arguments enables in-app Apply");
                applyShortcut.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Until(() =>
                {
                    var current = type.GetProperty("Shortcut")!.GetValue(read.Invoke(null, [shortcut]));
                    return current?.GetType().GetProperty("Arguments")!.GetValue(current) is "--changed";
                }, "shortcut argument change did not persist");
                Check(true, "applying writes changed arguments to the original shortcut");
            });
            File.Copy(Path.Combine(Environment.SystemDirectory, "whoami.exe"), executable);
            VerifySpecialPage(executable, "Compatibility", page =>
                Check(ById<ComboBox>(page, "FylrCompatibilityMode").Items.Count > 2 &&
                    ById<CheckBox>(page, "FylrCompatibilityRUNASADMIN") != null,
                    "Compatibility offers operating system and run-as-administrator settings in Fylr"));
            VerifySpecialPage(Path.GetPathRoot(Environment.SystemDirectory)!, "Tools", page =>
                Check(HasButton(page, "Check for errors") && HasButton(page, "Analyze") && HasButton(page, "Optimize"),
                    "Tools supplies drive maintenance controls and dedicated results in Fylr"));
            VerifyItemPermissionBackend(folder.FullName);
            VerifyImageMetadata(browser, Path.Combine(folder.FullName, "Artwork.jpg"));

            void VerifySpecialPage(string path, string title, Action<TabItem> verify)
            {
                var special = (Window)Call(browser, "BuildItemPropertiesWindow", path, null, null)!;
                try
                {
                    special.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                    var pages = PropertiesTabs(special);
                    Until(() => Headers(pages).Contains(title), title + " tab did not render");
                    var page = Page(pages, title);
                    Check(!HasWindowsAction(page), title + " has no legacy Windows Properties action");
                    verify(page);
                }
                finally { special.Close(); }
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    static void VerifyImageMetadata(Window browser, string path)
    {
        var pixels = BitmapSource.Create(8, 8, 96, 96, PixelFormats.Bgr24, null, new byte[8 * 8 * 3], 8 * 3);
        var encoder = new JpegBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(pixels, null, new BitmapMetadata("jpg") { Title = "Original JPEG title" }, null));
        using (var output = File.Create(path)) encoder.Save(output);
        var dialog = (Window)Call(browser, "BuildItemPropertiesWindow", path, null, null)!;
        try
        {
            dialog.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            var tabs = PropertiesTabs(dialog);
            Until(() => Headers(tabs).Contains("Details"), "JPEG properties did not finish loading");
            var page = Page(tabs, "Details");
            tabs.SelectedItem = page;
            TextBox? title = null;
            Until(() => (title = Walk(page).OfType<TextBox>().FirstOrDefault(field => AutomationProperties.GetName(field) == "Title"))
                ?.Text == "Original JPEG title", "Embedded JPEG title did not load");
            Check(!title!.IsReadOnly, "the JPEG title is editable through its Windows property handler in Fylr");
            title.Text = "Fylr metadata edit";
            ById<Button>(page, "FylrFileMetadataApply").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Until(() => Walk(page).OfType<TextBlock>().Any(field => field.Text == "Metadata saved."), "JPEG metadata change did not finish");
            var frame = BitmapDecoder.Create(new MemoryStream(File.ReadAllBytes(path)), BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad).Frames[0];
            Check((frame.Metadata as BitmapMetadata)?.Title == "Fylr metadata edit",
                "editing Details writes the JPEG's embedded title and keeps the file readable");
        }
        finally { dialog.Close(); }
    }

    static TabControl PropertiesTabs(Window dialog) => Walk(dialog).OfType<TabControl>()
        .Single(control => AutomationProperties.GetAutomationId(control) == "FylrItemPropertiesTabs");

    static TabItem Page(TabControl tabs, string title) => tabs.Items.OfType<TabItem>().Single(tab => Equals(tab.Header, title));

    static string[] Headers(TabControl tabs) => tabs.Items.OfType<TabItem>().Select(tab => tab.Header.ToString()!).ToArray();

    static bool HasWindowsAction(DependencyObject page) => Walk(page).OfType<Button>()
        .Any(button => AutomationProperties.GetAutomationId(button).StartsWith("FylrWindowsProperties", StringComparison.Ordinal) ||
            AutomationProperties.GetName(button).StartsWith("Open Windows ", StringComparison.Ordinal));

    static bool HasButton(DependencyObject page, string name) => Walk(page).OfType<Button>()
        .Any(button => AutomationProperties.GetName(button) == name);

    static T ById<T>(DependencyObject page, string id) where T : DependencyObject =>
        Walk(page).OfType<T>().Single(control => AutomationProperties.GetAutomationId(control) == id);

    static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var next in Walk(child)) yield return next;
    }
}
