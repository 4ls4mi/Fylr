using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Fylr;

// File Explorer's New menu: Folder, Shortcut, then every file type that registers a ShellNew template
// (Word, Excel, PowerPoint, Bitmap, Rich Text, Compressed (zipped) Folder, ...).
sealed record ShellNewType(string Extension, string Name, string? NullFile, string? TemplateFile, byte[]? Data);

sealed partial class FylrWindow
{
    static Task<List<ShellNewType>>? shellNewTypes;

    static Task<List<ShellNewType>> ShellNewTypes() => shellNewTypes ??= Task.Run(ReadShellNewTypes);

    static List<ShellNewType> ReadShellNewTypes()
    {
        var found = new List<ShellNewType>();
        // Explorer keeps the list of extensions with ShellNew entries here; scan HKCR only if it is missing.
        IEnumerable<string> extensions;
        try
        {
            using var cache = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Discardable\PostSetup\ShellNew");
            extensions = cache?.GetValue("Classes") is string[] { Length: > 0 } listed
                ? listed.Where(item => item.StartsWith('.'))
                : Registry.ClassesRoot.GetSubKeyNames().Where(name => name.StartsWith('.'));
        }
        catch (Exception error) when (error is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        { extensions = []; }

        foreach (var extension in extensions.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            // Fylr has its own Text document and Shortcut entries; libraries and briefcases are not files you type into.
            if (extension is ".txt" or ".lnk" or ".library-ms" or ".bfc") continue;
            try
            {
                using var type = Registry.ClassesRoot.OpenSubKey(extension);
                if (type == null) continue;
                var progId = type.GetValue(null) as string;
                using var shellNew = FindShellNew(type, progId);
                if (shellNew == null) continue;
                var nullFile = shellNew.GetValue("NullFile") != null ? "" : null;
                var template = shellNew.GetValue("FileName") as string;
                var data = shellNew.GetValue("Data") switch
                {
                    byte[] bytes => bytes,
                    string text => Encoding.Default.GetBytes(text),
                    _ => null
                };
                // Command-only entries run installer-specific helpers; leave those to the Windows menu.
                if (nullFile == null && template == null && data == null) continue;
                var name = ShellTypeName(extension);
                if (string.IsNullOrWhiteSpace(name)) continue;
                found.Add(new ShellNewType(extension, name, nullFile, template, data));
            }
            catch (Exception error) when (error is System.Security.SecurityException or IOException or UnauthorizedAccessException) { }
        }
        return found.DistinctBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

        static RegistryKey? FindShellNew(RegistryKey type, string? progId)
        {
            if (progId != null && type.OpenSubKey(progId + @"\ShellNew") is { } underProgId) return underProgId;
            if (type.OpenSubKey("ShellNew") is { } direct) return direct;
            foreach (var child in type.GetSubKeyNames())
                if (type.OpenSubKey(child + @"\ShellNew") is { } nested) return nested;
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ShellTypeInfo
    {
        public IntPtr Icon;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHGetFileInfoW")]
    static extern IntPtr GetShellTypeInfo(string path, uint attributes, ref ShellTypeInfo info, uint size, uint flags);

    static string ShellTypeName(string extension)
    {
        const uint typeName = 0x400, useAttributes = 0x10, normal = 0x80;
        var info = new ShellTypeInfo();
        return GetShellTypeInfo("new" + extension, normal, ref info, (uint)Marshal.SizeOf<ShellTypeInfo>(), typeName | useAttributes) != IntPtr.Zero
            ? info.TypeName : "";
    }

    void FillNewMenu(ItemsControl menu, string folder)
    {
        menu.Items.Add(MenuAction("Folder", () => CreateItem(folder, true), "Ctrl+Shift+N", ""));
        menu.Items.Add(MenuAction("Shortcut", () => NewShortcut(folder), null, ""));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuAction("Text document", () => CreateItem(folder, false), null, ""));
        var types = ShellNewTypes();
        if (types.IsCompleted) AddTypes(types.Result);
        else
        {
            var loading = MenuEntry("Loading file types…");
            loading.IsEnabled = false;
            menu.Items.Add(loading);
            types.ContinueWith(task =>
            {
                menu.Items.Remove(loading);
                AddTypes(task.Result);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        void AddTypes(List<ShellNewType> list)
        {
            foreach (var type in list) menu.Items.Add(MenuAction(type.Name, () => CreateShellNewItem(folder, type), null, ""));
        }
    }

    void CreateShellNewItem(string folder, ShellNewType type)
    {
        var suggested = "New " + type.Name + type.Extension;
        var name = Prompt("New " + type.Name.ToLowerInvariant(), "Enter a name.", suggested, "Create", "\uE8A5", typed =>
        {
            var value = typed.Trim();
            if (value.Length == 0) return "Enter a name.";
            if (!ValidName(value)) return InvalidNameMessage;
            if (!Path.HasExtension(value)) value += type.Extension;
            var target = Path.Combine(folder, value);
            return File.Exists(target) || Directory.Exists(target) ? "An item with that name already exists. Choose a different name." : null;
        });
        if (string.IsNullOrWhiteSpace(name)) return;
        name = name.Trim();
        if (!ValidName(name)) { Notify("Enter a valid file name."); return; }
        if (!Path.HasExtension(name)) name += type.Extension;
        var path = Path.Combine(folder, name);
        var template = ShellNewTemplatePath(type.TemplateFile);
        var created = false;
        void Create()
        {
            if (File.Exists(path) || Directory.Exists(path)) throw new IOException("An item with that name already exists.");
            if (template != null) File.Copy(template, path);
            else
            {
                using var file = File.Open(path, FileMode.CreateNew);
                if (type.Data is { Length: > 0 } data && type.NullFile == null) file.Write(data);
            }
        }
        RunFileAction("Created " + name, () => { Create(); created = true; }, completed: () =>
        {
            if (!created) return;
            UndoHistory.Record("new file", () => RecyclePathsAsync([path]),
                () => Task.Run(() => { try { Create(); return true; } catch (IOException) { return false; } }));
            Reveal([path]);
        });
    }

    // A ShellNew FileName is absolute, or relative to the user's Templates, the shared Templates or Windows\ShellNew.
    static string? ShellNewTemplatePath(string? file)
    {
        if (string.IsNullOrWhiteSpace(file)) return null;
        file = Environment.ExpandEnvironmentVariables(file.Trim('"'));
        if (Path.IsPathFullyQualified(file)) return File.Exists(file) ? file : null;
        string[] folders =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Templates),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonTemplates),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "ShellNew")
        ];
        return folders.Where(folder => folder.Length > 0).Select(folder => Path.Combine(folder, file)).FirstOrDefault(File.Exists);
    }

    // Explorer's Create Shortcut wizard: the item's location (typed or browsed), then the shortcut's name.
    void NewShortcut(string folder)
    {
        var body = new StackPanel();
        body.Children.Add(ConfirmationText("What item would you like to create a shortcut for?",
            "Type the location of a file, folder or web address, or browse for it.", "\uE71B", iconColor: "#FFD089"));
        var row = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var browseFile = Capsule("", "File…", () => { });
        var browseFolder = Capsule("", "Folder…", () => { });
        Put(row, browseFolder, Dock.Right);
        Put(row, browseFile, Dock.Right);
        var target = PickerField("Location of the item");
        Put(row, target);
        body.Children.Add(row);
        browseFile.Click += (_, _) => { if (ChoosePickerPath("Choose the item for the shortcut", folder, [], allowExistingFile: true) is { } file) target.Text = file; };
        browseFolder.Click += (_, _) => { if (ChoosePath("Choose the folder for the shortcut", folder) is { } chosen) target.Text = chosen; };
        var problem = Text("", 12, ThemeColors.TextBrush("#FF6478", "#FF6478"));
        problem.TextWrapping = TextWrapping.Wrap;
        problem.Margin = new Thickness(2, 7, 0, 0);
        problem.Visibility = Visibility.Collapsed;
        body.Children.Add(problem);
        target.TextChanged += (_, _) => problem.Visibility = Visibility.Collapsed;
        // The location is checked inside the wizard instead of closing it with a status-bar note.
        bool LocationFound()
        {
            var typed = Environment.ExpandEnvironmentVariables(target.Text.Trim().Trim('"'));
            var isWeb = Uri.TryCreate(typed, UriKind.Absolute, out var address) && address.Scheme is "http" or "https";
            if (typed.Length > 0 && (isWeb || File.Exists(typed) || Directory.Exists(typed))) return true;
            problem.Text = typed.Length == 0 ? "Type a location or browse for it." : "Fylr can’t find that item. Check the location and try again.";
            problem.Visibility = Visibility.Visible;
            PlayFeedback(FeedbackCue.Error);
            target.Focus();
            return false;
        }
        var dialog = ActionDialog("Create shortcut", body, "Next", "\uE72A", primaryIsDefault: true, canAccept: LocationFound);
        dialog.Loaded += (_, _) => target.Focus();
        if (dialog.ShowDialog() != true) return;
        var location = Environment.ExpandEnvironmentVariables(target.Text.Trim().Trim('"'));
        var web = Uri.TryCreate(location, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";
        if (!web && !File.Exists(location) && !Directory.Exists(location)) { Notify("Fylr can’t find that item."); return; }
        var label = web ? uri!.Host : LabelFor(location);
        var name = Prompt("Create shortcut", "What would you like to name the shortcut?", label, "Finish", "\uE71B",
            typed => typed.Trim().Length == 0 ? "Enter a name." : ValidName(typed.Trim()) ? null : InvalidNameMessage);
        if (string.IsNullOrWhiteSpace(name)) return;
        name = name.Trim();
        if (!ValidName(name)) { Notify("Enter a valid file name."); return; }
        var path = UniqueTarget(folder, name + (web ? ".url" : ".lnk"), false);
        try
        {
            if (web) File.WriteAllText(path, "[InternetShortcut]\r\nURL=" + uri + "\r\n");
            else
            {
                object? shell = null, shortcut = null;
                try
                {
                    shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!);
                    shortcut = ((dynamic)shell!).CreateShortcut(path);
                    ((dynamic)shortcut).TargetPath = location;
                    if (Path.GetDirectoryName(location) is { Length: > 0 } work && File.Exists(location)) ((dynamic)shortcut).WorkingDirectory = work;
                    ((dynamic)shortcut).Save();
                }
                finally { Release(shortcut); Release(shell); }
            }
        }
        catch (Exception error) when (error is COMException or IOException or UnauthorizedAccessException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            Notify(error.Message);
            return;
        }
        Notify("Shortcut created.");
        Refresh();
        Reveal([path]);
    }
}
