using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;

namespace Fylr;

sealed record FileDialogInspection(WindowsOpenDialog? Dialog, string Reason);

sealed record WindowsOpenDialog(IntPtr Handle, uint Thread, uint Process, IntPtr OpenButton, int[] RuntimeId,
    string? InitialDirectory, string[] Extensions, bool AllowMultiple, string OriginalName, string ActionLabel,
    bool FolderOnly = false)
{
    const uint CommandMessage = 0x0111;
    const uint SetTextMessage = 0x000C;
    const uint StopIfUnresponsive = 0x0002;
    const int OpenControlId = 1;
    const int FileNameControlId = 1148;
    const int LegacyFileNameControlId = 1152;
    const int SaveFileNameControlId = 1001;
    const int CancelControlId = 2;
    const int FileTypeControlId = 1136;
    const int AddressToolbarId = 1001;
    const int AncestorRoot = 2;

    public string? FailureReason { get; private set; }
    public void ReportFailure(string reason) => FailureReason = reason;

    internal static IntPtr DialogOwner(IntPtr dialog) => GetWindow(dialog, 4);

    internal static async void ReturnFocusToOwner(IntPtr owner)
    {
        if (owner == IntPtr.Zero) return;
        for (var attempt = 0; attempt < 20; attempt++)
        {
            if (IsWindowEnabled(owner)) { SetForegroundWindow(owner); return; }
            await System.Threading.Tasks.Task.Delay(50);
        }
    }

    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);

    public bool IsAvailable => GetDialogThread(Handle) == Thread &&
        GetWindowThreadProcessId(Handle, out var process) == Thread && process == Process;
    public bool IsForeground => IsForegroundWindow(Handle) && IsAvailable;
    public static bool IsForegroundWindow(IntPtr window) => GetForegroundWindow() == window;
    internal static IntPtr ForegroundWindow => GetForegroundWindow();
    internal static IntPtr RootWindow(IntPtr window) => GetAncestor(window, AncestorRoot);

    public static uint GetDialogThread(IntPtr window) =>
        IsWindowVisible(window) && IsWindowEnabled(window) ? GetDialogCandidateThread(window) : 0;

    internal static uint GetDialogCandidateThread(IntPtr window)
    {
        if (window == IntPtr.Zero || GetAncestor(window, AncestorRoot) != window) return 0;
        var name = new StringBuilder(32);
        if (GetClassName(window, name, name.Capacity) == 0 || !string.Equals(name.ToString(), "#32770", StringComparison.Ordinal))
            return 0;
        var thread = GetWindowThreadProcessId(window, out var process);
        return process == Environment.ProcessId ? 0 : thread;
    }

    public static bool HasThread(IntPtr window, uint thread) => GetWindowThreadProcessId(window, out _) == thread;

    // Even cheaper: only what a file dialog has the instant it is created (accept and cancel buttons plus the file-name
    // field). The shell's file view is built a little later, so waiting for it would leave the dialog on screen first.
    internal static bool LooksLikeFileDialogEarly(IntPtr window)
    {
        try
        {
            var parts = FindNativeParts(window);
            return parts.Button != IntPtr.Zero && parts.Cancel != IntPtr.Zero && parts.NameEdit != IntPtr.Zero;
        }
        catch (Exception error) when (AutomationFailure(error)) { return false; }
    }

    // A cheap Win32-only check (no UI Automation) for the same controls Inspect requires. It lets Fylr get a
    // recognizable file dialog out of sight immediately instead of after the slower automation inspection.
    internal static bool LooksLikeFileDialog(IntPtr window)
    {
        try
        {
            var parts = FindNativeParts(window);
            return parts.Button != IntPtr.Zero && parts.Cancel != IntPtr.Zero && parts.HasShellView && parts.NameEdit != IntPtr.Zero;
        }
        catch (Exception error) when (AutomationFailure(error)) { return false; }
    }

    public static void PrepareAutomation()
    {
        try { _ = AutomationElement.RootElement; }
        catch (Exception error) when (AutomationFailure(error)) { }
    }

    public static WindowsOpenDialog? Inspect(IntPtr window, uint thread) => InspectWithStatus(window, thread).Dialog;

    public static FileDialogInspection InspectWithStatus(IntPtr window, uint thread)
    {
        try
        {
            if (GetForegroundWindow() != window || GetDialogThread(window) != thread)
                return new(null, "The dialog is no longer ready or in the foreground.");
            var parts = FindNativeParts(window);
            if (parts.Button == IntPtr.Zero || parts.Cancel == IntPtr.Zero)
                return new(null, "The standard file-dialog actions are unavailable; child controls: " + DescribeNativeChildren(window));
            // This bridge handles native file choosers, not arbitrary dialogs with an OK button.
            // Folder pickers built on the standard Windows dialog are bridged too; custom
            // application pickers without a shell view remain with their original app.
            if (!parts.HasShellView)
                return new(null, "This window does not expose a standard Windows file view; child controls: " + DescribeNativeChildren(window));
            if (parts.NameEdit == IntPtr.Zero)
                return new(null, "The native file-name field is unavailable; child controls: " + DescribeNativeChildren(window));
            var root = AutomationElement.FromHandle(window);
            if (GetControls(window, parts) is not { } controls)
                return new(null, "Windows did not allow access to the file-name field; child controls: " + DescribeNativeChildren(window));
            GetWindowThreadProcessId(window, out var process);
            // Chromium can request an unfiltered IFileOpenDialog. A filter combo, an address,
            // and a particular list provider are optional metadata, never recognition gates.
            var directory = Optional(() => ReadFolder(FromNative(parts.Toolbar)?.Current.Name));
            var filter = Optional(() => SelectedFilter(FromNative(parts.FileType) ?? Find(root, "1136", ControlType.ComboBox)));
            var multiple = Optional(() => CanSelectMultiple(FindFileList(parts.ShellView, root)));
            var caption = FromNative(controls.Button)?.Current.Name;
            // Keep the caller's label; it can be translated or customized to Upload/Attach/etc.
            // Open and Save have the same controls. The original dialog retains its mode and validation.
            var action = string.IsNullOrWhiteSpace(caption) ? "Choose" : caption.Replace("&", "").Trim();
            // A folder picker (FOS_PICKFOLDERS) labels its name field "Folder:" and its button "Select Folder".
            var folderOnly = LooksLikeFolderPicker(Optional(() => FromNative(parts.NameEdit)?.Current.Name) ?? "",
                caption ?? "", Optional(() => root.Current.Name) ?? "");
            return new(new WindowsOpenDialog(window, thread, process, controls.Button, root.GetRuntimeId(),
                directory, folderOnly ? [] : FileExtensions(filter), !folderOnly && multiple, controls.Name.Current.Value, action,
                folderOnly), folderOnly ? "Recognized a native Windows folder picker." : "Recognized a native Windows file dialog.");
        }
        catch (Exception error) when (AutomationFailure(error))
        {
            // Do not include exception messages, titles, filenames, URLs or user paths in diagnostics.
            return new(null, "Windows file-dialog controls are not accessible (" + error.GetType().Name + ").");
        }
    }

    public static string ApplicationName(IntPtr window)
    {
        GetWindowThreadProcessId(window, out var id);
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById((int)id);
            return process.ProcessName.ToLowerInvariant() switch
            {
                "msedge" => "Microsoft Edge", "chrome" => "Google Chrome", "firefox" => "Firefox",
                "brave" => "Brave", "vivaldi" => "Vivaldi", "opera" => "Opera", _ => "Application"
            };
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return "Application"; }
    }

    // A non-blank file-name label decides alone: it is a folder picker only when it mentions
    // "folder" and not "file" ("Folder:" yes, "File name:" and "File or folder:" no). A blank
    // label falls back to the accept-button caption, then the window title, judged the same way
    // except that text mentioning neither word moves on to the next source.
    internal static bool LooksLikeFolderPicker(string nameLabel, string actionCaption, string title)
    {
        static bool Mentions(string text, string word) => text.Contains(word, StringComparison.OrdinalIgnoreCase);
        static bool? Judge(string? text, bool decisive)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var clean = text.Replace("&", "");
            if (Mentions(clean, "file")) return false;
            if (Mentions(clean, "folder")) return true;
            return decisive ? false : null;
        }
        return Judge(nameLabel, true) ?? Judge(actionCaption, false) ?? Judge(title, false) ?? false;
    }

    static T? Optional<T>(Func<T> read)
    {
        try { return read(); }
        catch (Exception error) when (AutomationFailure(error)) { return default; }
    }

    static string? SelectedFilter(AutomationElement? type) =>
        type != null && type.TryGetCurrentPattern(SelectionPattern.Pattern, out var selected)
            ? ((SelectionPattern)selected).Current.GetSelection().FirstOrDefault()?.Current.Name : null;

    static bool CanSelectMultiple(AutomationElement? list) =>
        list != null && list.TryGetCurrentPattern(SelectionPattern.Pattern, out var selection) &&
        ((SelectionPattern)selection).Current.CanSelectMultiple;

    internal FileDialogInspection Revalidate()
    {
        try
        {
            if (IsForeground && RuntimeId.SequenceEqual(AutomationElement.FromHandle(Handle).GetRuntimeId()) &&
                GetControls(Handle, FindNativeParts(Handle)) is { } controls && controls.Button == OpenButton &&
                controls.Name.Current.Value == OriginalName && IsForeground)
                return new(this, "Recognized a native Windows file dialog.");
        }
        catch (Exception error) when (AutomationFailure(error)) { }
        return new(null, "The original file dialog changed while Windows was responding.");
    }

    public bool Submit(string[] files, CancellationToken cancellation = default)
    {
        if (FolderOnly)
        {
            // A folder picker accepts exactly one existing folder typed into its "Folder:" field.
            if (files.Length != 1 || files[0].Contains('"') || !Path.IsPathFullyQualified(files[0]) ||
                !Directory.Exists(files[0])) return false;
        }
        else if (files.Length == 0 || (!AllowMultiple && files.Length != 1) ||
            files.Any(file => file.Contains('"') || !Path.IsPathFullyQualified(file) || Directory.Exists(file) ||
                !Directory.Exists(Path.GetDirectoryName(file))) ||
            (files.Length > 1 && files.Any(file => !File.Exists(file)))) return false;
        var value = files.Length == 1 ? files[0] : string.Join(' ', files.Select(file => '"' + file + '"'));
        if (value.Length >= 32767 || !IsAvailable) return false;
        try
        {
            var root = AutomationElement.FromHandle(Handle);
            if (!RuntimeId.SequenceEqual(root.GetRuntimeId()) || GetControls(Handle, FindNativeParts(Handle)) is not { } controls ||
                controls.Button != OpenButton || controls.Name.Current.Value != OriginalName) return false;
            // A new name is allowed here because a Save dialog must be able to create a new file.
            // The owning native dialog still performs its Open/Save filters, validation and overwrite prompt.
            cancellation.ThrowIfCancellationRequested();
            if (SendMessageTimeout(controls.Edit, SetTextMessage, IntPtr.Zero, value, StopIfUnresponsive, 500, out var changed) == IntPtr.Zero ||
                changed == IntPtr.Zero) return false;
            for (var retry = 0; retry < 10; retry++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!IsAvailable || !IsChild(Handle, OpenButton) || GetDlgCtrlID(OpenButton) != OpenControlId ||
                    !RuntimeId.SequenceEqual(AutomationElement.FromHandle(Handle).GetRuntimeId())) return false;
                if (controls.Name.Current.Value == value && IsWindowEnabled(OpenButton))
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (!PostMessage(Handle, CommandMessage, (IntPtr)OpenControlId, OpenButton)) return false;
                    return !FolderOnly || ConfirmFolder(controls.Edit, controls.Name, files[0], cancellation);
                }
                System.Threading.Thread.Sleep(25);
            }
        }
        catch (Exception error) when (AutomationFailure(error)) { }
        return false;
    }

    // A folder picker treats a typed folder path as navigation: the first Select Folder press
    // opens that folder, and a second press with an empty name selects the folder now shown.
    // Only press again once the picker shows the requested folder, so nothing else is chosen.
    bool ConfirmFolder(IntPtr edit, ValuePattern name, string folder, CancellationToken cancellation)
    {
        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        for (var attempt = 0; attempt < 80; attempt++)
        {
            cancellation.ThrowIfCancellationRequested();
            System.Threading.Thread.Sleep(25);
            if (!IsWindow(Handle)) return true; // Windows accepted the folder on the first press.
            if (!IsChild(Handle, OpenButton) || !IsChild(Handle, edit) ||
                !RuntimeId.SequenceEqual(AutomationElement.FromHandle(Handle).GetRuntimeId())) return false;
            if (!IsWindowEnabled(Handle) || !IsWindowEnabled(OpenButton)) continue;
            var shown = Optional(() => ReadFolder(FromNative(FindNativeParts(Handle).Toolbar)?.Current.Name));
            // Without a readable address, the name field showing the folder's own name is the evidence.
            var arrived = shown != null
                ? string.Equals(Path.TrimEndingDirectorySeparator(shown), target, StringComparison.OrdinalIgnoreCase)
                : string.Equals(Optional(() => name.Current.Value)?.Trim(), Path.GetFileName(target), StringComparison.OrdinalIgnoreCase);
            if (!arrived) continue;
            if (SendMessageTimeout(edit, SetTextMessage, IntPtr.Zero, "", StopIfUnresponsive, 500, out var cleared) == IntPtr.Zero ||
                cleared == IntPtr.Zero) return false;
            for (var retry = 0; retry < 10; retry++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (name.Current.Value.Length == 0 && IsWindowEnabled(OpenButton))
                    return PostMessage(Handle, CommandMessage, (IntPtr)OpenControlId, OpenButton);
                System.Threading.Thread.Sleep(25);
            }
            return false;
        }
        return false;
    }

    static (IntPtr Button, IntPtr Edit, ValuePattern Name)? GetControls(IntPtr window, NativeParts parts)
    {
        var button = parts.Button;
        if (button == IntPtr.Zero) return null;
        var accept = FromNative(button);
        if (accept == null || accept.Current.ControlType != ControlType.Button ||
            accept.Current.NativeWindowHandle != unchecked((int)button.ToInt64())) return null;
        // Locate the actual native Edit through its file-name combo ancestry. Modern dialogs
        // need not repeat the combo's ID on the nested Edit or its AutomationId.
        var name = FromNative(parts.NameEdit);
        if (name == null || !string.Equals(name.Current.ClassName, "Edit", StringComparison.Ordinal) ||
            !name.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) || pattern is not ValuePattern value ||
            value.Current.IsReadOnly || !name.Current.IsEnabled) return null;
        var edit = (IntPtr)name.Current.NativeWindowHandle;
        if (edit != parts.NameEdit || !IsChild(window, edit) || !IsFileNameEdit(window, edit))
            return null;
        // The native accept button may remain disabled until a filename is supplied.
        return (button, edit, value);
    }

    static AutomationElement? FromNative(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return null;
        try { return AutomationElement.FromHandle(handle); }
        catch (Exception error) when (AutomationFailure(error)) { return null; }
    }

    static AutomationElement? FindFileList(IntPtr shellView, AutomationElement root)
    {
        var view = FromNative(shellView);
        var nativeLists = new OrCondition(
            new PropertyCondition(AutomationElement.ClassNameProperty, "UIItemsView"),
            new PropertyCondition(AutomationElement.ClassNameProperty, "SysListView32"));
        if (view?.Current.ClassName is "UIItemsView" or "SysListView32") return view;
        return view?.FindFirst(TreeScope.Descendants, nativeLists) ?? root.FindFirst(TreeScope.Descendants, nativeLists);
    }

    readonly record struct NativeParts(IntPtr Button, IntPtr Cancel, IntPtr NameEdit, IntPtr FileType,
        IntPtr Toolbar, IntPtr ShellView, bool HasShellView);

    static NativeParts FindNativeParts(IntPtr window)
    {
        var button = FindDialogButton(window, OpenControlId);
        var cancel = FindDialogButton(window, CancelControlId);
        var edit = IntPtr.Zero;
        var type = IntPtr.Zero;
        var toolbar = IntPtr.Zero;
        var shellView = IntPtr.Zero;
        var hasShell = false;
        var shellHosts = new List<IntPtr>();
        var directHosts = new List<IntPtr>();
        var name = new StringBuilder(32);
        EnumChildWindows(window, (child, _) =>
        {
            var id = GetDlgCtrlID(child);
            if (GetClassName(child, name, name.Capacity) == 0) return true;
            var kind = name.ToString();
            if (kind == "Edit" && edit == IntPtr.Zero && IsFileNameEdit(window, child)) edit = child;
            if (id == FileTypeControlId && kind is "ComboBox" or "ComboBoxEx32") type = child;
            if (id == AddressToolbarId && kind == "ToolbarWindow32") toolbar = child;
            if (kind == "SHELLDLL_DefView")
            {
                shellView = child;
                hasShell = true;
            }
            if (kind == "DUIViewWndClassName") shellHosts.Add(child);
            if (kind == "DirectUIHWND") directHosts.Add(child);
            return true;
        }, IntPtr.Zero);
        // DirectUIHWND alone is a generic UI host. Require the shell's DUIView host
        // hierarchy as well as the file-name combo and native actions above.
        if (!hasShell)
        {
            shellView = shellHosts.FirstOrDefault(host => directHosts.Any(child => IsChild(host, child)));
            hasShell = shellView != IntPtr.Zero;
        }
        return new(button, cancel, edit, type, toolbar, shellView, hasShell);
    }

    static bool IsFileNameEdit(IntPtr dialog, IntPtr edit)
    {
        // cmb13/1148 may own nested ComboBoxEx32/ComboBox/Edit windows. edt1/1152
        // is the legacy filename field. Never use an unrelated search/address Edit.
        var current = edit;
        var name = new StringBuilder(32);
        for (var depth = 0; current != IntPtr.Zero && current != dialog && depth < 8; depth++)
        {
            var id = GetDlgCtrlID(current);
            if (current == edit && (id == FileNameControlId || id == LegacyFileNameControlId || id == SaveFileNameControlId)) return true;
            if ((id == FileNameControlId || id == SaveFileNameControlId) &&
                GetClassName(current, name, name.Capacity) != 0 &&
                (name.ToString() is "ComboBox" or "ComboBoxEx32")) return true;
            current = GetParent(current);
        }
        return false;
    }

    static string DescribeNativeChildren(IntPtr window)
    {
        var controls = new List<string>();
        var name = new StringBuilder(32);
        EnumChildWindows(window, (child, _) =>
        {
            if (controls.Count >= 48) return false;
            var id = GetDlgCtrlID(child);
            var kind = GetClassName(child, name, name.Capacity) == 0 ? "?" : name.ToString();
            controls.Add(id.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + kind);
            return true;
        }, IntPtr.Zero);
        return string.Join(", ", controls);
    }

    internal static IntPtr FindDialogButton(IntPtr window, int controlId)
    {
        var match = IntPtr.Zero;
        var name = new StringBuilder(32);
        EnumChildWindows(window, (child, _) =>
        {
            if (GetDlgCtrlID(child) == controlId && GetClassName(child, name, name.Capacity) != 0 &&
                name.ToString() == "Button") match = child;
            return match == IntPtr.Zero;
        }, IntPtr.Zero);
        return match;
    }

    static AutomationElement? Find(AutomationElement root, string id, ControlType type) =>
        root.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.AutomationIdProperty, id),
            new PropertyCondition(AutomationElement.ControlTypeProperty, type)));

    static string? ReadFolder(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return null;
        var prefix = address.IndexOf(": ", StringComparison.Ordinal);
        var folder = prefix >= 0 ? address[(prefix + 2)..] : address;
        return Path.IsPathFullyQualified(folder) ? folder : null;
    }

    static string[] FileExtensions(string? filter)
    {
        if (filter == null || !filter.EndsWith(')')) return [];
        var start = filter.LastIndexOf('(');
        if (start < 0) return [];
        var masks = filter[(start + 1)..^1].Split(';', StringSplitOptions.TrimEntries);
        if (masks.Any(mask => !mask.StartsWith("*.", StringComparison.Ordinal) || mask.Length <= 2 ||
            !mask.Skip(2).All(char.IsLetterOrDigit))) return [];
        return masks.Select(mask => mask[1..]).ToArray();
    }

    static bool AutomationFailure(Exception error) => error is COMException or InvalidOperationException or
        ElementNotAvailableException or ElementNotEnabledException or UnauthorizedAccessException or ArgumentException;

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window, int flags);
    [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr window);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] static extern int GetDlgCtrlID(IntPtr window);
    delegate bool ChildWindowProc(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool EnumChildWindows(IntPtr window, ChildWindowProc callback, IntPtr parameter);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool IsChild(IntPtr parent, IntPtr window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
    static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, string text, uint flags, uint timeout, out IntPtr result);
}
