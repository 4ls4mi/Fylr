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

static partial class Program
{
    static void VerifyItemProperties(Window browser)
    {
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
                    controls.OfType<Button>().Any(button => AutomationProperties.GetName(button) == "Windows properties"),
                    "the Fylr dialog exposes selectable location, copy, and an explicit Windows fallback");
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
                Until(() => Walk(securityPage).OfType<TextBlock>().Any(text => text.Text == "Owner"), "security owner was not loaded");
                Check(Walk(securityPage).OfType<TextBlock>().Any(text => text.Text.StartsWith("Allow · ", StringComparison.Ordinal)) &&
                    HasWindowsAction(securityPage, "Security"), "Security shows real read-only access entries and a native permissions action");
                Check(HasWindowsAction(Page(pages, "Previous versions"), "PreviousVersions"),
                    "Previous versions opens the Windows-owned history page");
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
                    HasWindowsAction(Page(pages, "Sharing"), "Sharing"), "folders have a Sharing tab tied to the Windows settings for that path");
                var customize = Page(pages, "Customize");
                Check(HasWindowsAction(customize, "Customize") &&
                    Walk(customize).OfType<Button>().Any(button => AutomationProperties.GetName(button) == "Change icon in Fylr") &&
                    pages.Items.OfType<TabItem>().All(tab => tab.Focusable &&
                        !string.IsNullOrEmpty(AutomationProperties.GetAutomationId(tab))),
                    "folder customization exposes Fylr and Windows actions under keyboard-focusable named tabs");
            }
            finally { folderDialog.Close(); }

            VerifySpecialPage(shortcut, "Shortcut", "Shortcut", page =>
                Check(Walk(page).OfType<TextBox>().Any(field => field.IsReadOnly && field.Text == "--sample \"with spaces\""),
                    "the Shortcut tab exposes selectable stored launch details"));
            File.Copy(Path.Combine(Environment.SystemDirectory, "whoami.exe"), executable);
            VerifySpecialPage(executable, "Compatibility", "Compatibility", page =>
                Check(HasWindowsAction(page, "Compatibility"), "executable compatibility controls stay in Windows"));
            VerifySpecialPage(Path.GetPathRoot(Environment.SystemDirectory)!, "Tools", "Tools", page =>
                Check(Walk(page).OfType<TextBlock>().Any(text => text.Text == "Drive maintenance"),
                    "Windows volumes offer a Tools tab with maintenance and volume details"));

            var native = Browser.GetMethod("TryWindowsPropertyPage", BindingFlags.Static | BindingFlags.NonPublic)!;
            var requests = new List<(uint Type, string Path, string? Page)>();
            Func<uint, string, string?, bool> request = (kind, path, page) => { requests.Add((kind, path, page)); return page == null; };
            Check((bool)native.Invoke(null, [file, "Security", request])! &&
                requests.SequenceEqual([(2u, file, "Security"), (2u, file, (string?)null)]),
                "a missing optional Windows page falls back to the same item's standard properties");
            requests.Clear();
            var root = Path.GetPathRoot(Environment.SystemDirectory)!;
            Check((bool)native.Invoke(null, [root, "Tools", request])! &&
                requests.SequenceEqual([(4u, root[..2], "Tools"), (4u, root[..2], (string?)null)]),
                "the Windows drive action requests Tools using the volume form of the native API");

            void VerifySpecialPage(string path, string title, string id, Action<TabItem> verify)
            {
                var special = (Window)Call(browser, "BuildItemPropertiesWindow", path, null, null)!;
                try
                {
                    special.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                    var pages = PropertiesTabs(special);
                    Until(() => Headers(pages).Contains(title), title + " tab did not render");
                    var page = Page(pages, title);
                    Check(HasWindowsAction(page, id), title + " has an explicit native action");
                    verify(page);
                }
                finally { special.Close(); }
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    static TabControl PropertiesTabs(Window dialog) => Walk(dialog).OfType<TabControl>()
        .Single(control => AutomationProperties.GetAutomationId(control) == "FylrItemPropertiesTabs");

    static TabItem Page(TabControl tabs, string title) => tabs.Items.OfType<TabItem>().Single(tab => Equals(tab.Header, title));

    static string[] Headers(TabControl tabs) => tabs.Items.OfType<TabItem>().Select(tab => tab.Header.ToString()!).ToArray();

    static bool HasWindowsAction(DependencyObject page, string id) => Walk(page).OfType<Button>()
        .Any(button => AutomationProperties.GetAutomationId(button) == "FylrWindowsProperties" + id);

    static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var next in Walk(child)) yield return next;
    }
}
