using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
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

            var dialog = (Window)Call(browser, "BuildItemPropertiesWindow", file, null, null)!;
            try
            {
                Check(AutomationProperties.GetAutomationId(dialog) == "FylrItemPropertiesWindow" && !dialog.IsVisible,
                    "the standard action builds a native Fylr Properties window without showing it in the fixture");
                dialog.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                Until(() => Walk(dialog).OfType<TextBlock>().Any(text => text.Text == "TXT file"), "item details did not render");
                var controls = Walk(dialog).ToArray();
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
            }
            finally { folderDialog.Close(); }
        }
        finally { folder.Delete(recursive: true); }
    }

    static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var next in Walk(child)) yield return next;
    }
}
