using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace Fylr;

sealed record WindowsOpenDialog(IntPtr Handle, uint Thread, uint Process, IntPtr OpenButton, int[] RuntimeId,
    string? InitialDirectory, string[] Extensions, bool AllowMultiple, string OriginalName)
{
    const uint CommandMessage = 0x0111;
    const uint SetTextMessage = 0x000C;
    const uint StopIfUnresponsive = 0x0002;
    const int OpenControlId = 1;
    const int FileNameControlId = 1148;
    const int FileTypeControlId = 1136;
    const int AddressToolbarId = 1001;
    const int ShellViewId = 1121;
    const int AncestorRoot = 2;

    public bool IsAvailable => GetDialogThread(Handle) == Thread &&
        GetWindowThreadProcessId(Handle, out var process) == Thread && process == Process;
    public bool IsForeground => IsForegroundWindow(Handle) && IsAvailable;
    public static bool IsForegroundWindow(IntPtr window) => GetForegroundWindow() == window;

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

    public static void PrepareAutomation()
    {
        try { _ = AutomationElement.RootElement; }
        catch (Exception error) when (AutomationFailure(error)) { }
    }

    public static WindowsOpenDialog? Inspect(IntPtr window, uint thread)
    {
        try
        {
            if (GetForegroundWindow() != window || GetDialogThread(window) != thread ||
                GetDlgItem(window, OpenControlId) == IntPtr.Zero) return null;
            var root = AutomationElement.FromHandle(window);
            if (GetControls(root, window) is not { } controls) return null;
            GetWindowThreadProcessId(window, out var process);
            var (toolbar, shellView) = FindShellWindows(window);
            var address = (FindNative(toolbar, "1001", ControlType.ToolBar) ?? Find(root, "1001", ControlType.ToolBar))?.Current.Name;
            var directory = ReadFolder(address);
            var type = FindNative(GetDlgItem(window, FileTypeControlId), "1136", ControlType.ComboBox) ??
                Find(root, "1136", ControlType.ComboBox);
            if (type == null) return null;
            var filter = type.TryGetCurrentPattern(SelectionPattern.Pattern, out var selectedType) ?
                ((SelectionPattern)selectedType).Current.GetSelection().FirstOrDefault()?.Current.Name : null;
            var fileList = FindFileList(shellView, root);
            if (fileList == null || !fileList.TryGetCurrentPattern(SelectionPattern.Pattern, out var selection)) return null;
            var multiple = ((SelectionPattern)selection).Current.CanSelectMultiple;
            return new WindowsOpenDialog(window, thread, process, controls.Button, root.GetRuntimeId(),
                directory, FileExtensions(filter), multiple, controls.Name.Current.Value);
        }
        catch (Exception error) when (AutomationFailure(error)) { return null; }
    }

    public void Submit(string[] files)
    {
        if (files.Length == 0 || (!AllowMultiple && files.Length != 1) ||
            files.Any(file => file.Contains('"') || !Path.IsPathFullyQualified(file) || !File.Exists(file))) return;
        var value = files.Length == 1 ? files[0] : string.Join(' ', files.Select(file => '"' + file + '"'));
        if (value.Length >= 32767 || !IsAvailable) return;
        try
        {
            var root = AutomationElement.FromHandle(Handle);
            if (!RuntimeId.SequenceEqual(root.GetRuntimeId()) || GetControls(root, Handle) is not { } controls ||
                controls.Button != OpenButton || controls.Name.Current.Value != OriginalName) return;
            if (SendMessageTimeout(controls.Edit, SetTextMessage, IntPtr.Zero, value, StopIfUnresponsive, 500, out var result) != IntPtr.Zero &&
                result != IntPtr.Zero && controls.Name.Current.Value == value && IsAvailable && GetDlgItem(Handle, OpenControlId) == OpenButton)
                PostMessage(Handle, CommandMessage, (IntPtr)OpenControlId, OpenButton);
        }
        catch (Exception error) when (AutomationFailure(error)) { }
    }

    static (IntPtr Button, IntPtr Edit, ValuePattern Name)? GetControls(AutomationElement root, IntPtr window)
    {
        var button = GetDlgItem(window, OpenControlId);
        if (button == IntPtr.Zero) return null;
        var open = FindNative(button, "1", ControlType.Button) ?? Find(root, "1", ControlType.Button);
        var nameHost = GetDlgItem(window, FileNameControlId);
        var comboBox = nameHost != IntPtr.Zero ? GetDlgItem(nameHost, FileNameControlId) : IntPtr.Zero;
        var nameEdit = comboBox != IntPtr.Zero ? GetDlgItem(comboBox, FileNameControlId) : IntPtr.Zero;
        var name = FindNative(nameEdit, "1148", ControlType.Edit) ?? Find(root, "1148", ControlType.Edit);
        if (open == null || name == null ||
            open.Current.NativeWindowHandle != unchecked((int)button.ToInt64()) || !open.Current.IsEnabled ||
            !string.Equals(open.Current.Name, "Open", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(name.Current.ClassName, "Edit", StringComparison.Ordinal) ||
            !name.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) || pattern is not ValuePattern value ||
            value.Current.IsReadOnly || !name.Current.IsEnabled) return null;
        var edit = (IntPtr)name.Current.NativeWindowHandle;
        if (edit == IntPtr.Zero || !IsChild(window, edit) || GetDlgCtrlID(edit) != FileNameControlId) return null;
        return (button, edit, value);
    }

    static AutomationElement? FindNative(IntPtr handle, string id, ControlType type)
    {
        var element = FromNative(handle);
        return element != null && element.Current.AutomationId == id && element.Current.ControlType == type ? element : null;
    }

    static AutomationElement? FromNative(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return null;
        try { return AutomationElement.FromHandle(handle); }
        catch (Exception error) when (AutomationFailure(error)) { return null; }
    }

    static AutomationElement? FindFileList(IntPtr shellView, AutomationElement root)
    {
        var itemsView = new PropertyCondition(AutomationElement.ClassNameProperty, "UIItemsView");
        return FromNative(shellView)?.FindFirst(TreeScope.Descendants, itemsView) ??
            root.FindFirst(TreeScope.Descendants, itemsView);
    }

    static (IntPtr Toolbar, IntPtr ShellView) FindShellWindows(IntPtr window)
    {
        var toolbar = IntPtr.Zero;
        var shellView = IntPtr.Zero;
        var name = new StringBuilder(32);
        EnumChildWindows(window, (child, _) =>
        {
            var id = GetDlgCtrlID(child);
            if (id == AddressToolbarId && GetClassName(child, name, name.Capacity) != 0 && name.ToString() == "ToolbarWindow32")
                toolbar = child;
            if (id == ShellViewId && GetClassName(child, name, name.Capacity) != 0 && name.ToString() == "SHELLDLL_DefView")
                shellView = child;
            return toolbar == IntPtr.Zero || shellView == IntPtr.Zero;
        }, IntPtr.Zero);
        return (toolbar, shellView);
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
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] static extern IntPtr GetDlgItem(IntPtr window, int id);
    [DllImport("user32.dll")] static extern int GetDlgCtrlID(IntPtr window);
    delegate bool ChildWindowProc(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool EnumChildWindows(IntPtr window, ChildWindowProc callback, IntPtr parameter);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool IsChild(IntPtr parent, IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
    static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, string text, uint flags, uint timeout, out IntPtr result);
}
