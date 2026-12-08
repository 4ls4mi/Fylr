using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.CSharp.RuntimeBinder;

// Machine-wide Windows registration starts this executable from an administrator-owned directory.
// It ignores the original caller's command line and asks the real, standard-rights desktop to start Fylr.
internal static class TaskManagerBridge
{
    const int QueryLimitedInformation = 0x1000, TokenQuery = 0x0008;
    const int TokenElevation = 20, TokenIntegrityLevel = 25;

    [STAThread]
    static int Main()
    {
        object windows = null, browser = null, view = null, shell = null, local = null, folder = null;
        try
        {
            int desktopPid;
            if (GetWindowThreadProcessId(GetShellWindow(), out desktopPid) == 0 ||
                !IsStandardExplorer(desktopPid)) return 2;

            var shellWindows = new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
            const int desktopWindow = 8, needDispatch = 1, showNormal = 1, localAppData = 28;
            windows = Activator.CreateInstance(Type.GetTypeFromCLSID(shellWindows, true));
            object desktop = 0, root = 0;
            int window;
            browser = ((dynamic)windows).FindWindowSW(ref desktop, ref root, desktopWindow, out window, needDispatch);
            int browserPid;
            if (browser == null || GetWindowThreadProcessId(new IntPtr(window), out browserPid) == 0 ||
                browserPid != desktopPid) return 2;

            view = ((dynamic)browser).Document;
            shell = ((dynamic)view).Application;
            local = ((dynamic)shell).NameSpace(localAppData);
            folder = ((dynamic)local).Self;
            string profileDirectory = ((dynamic)folder).Path;
            if (string.IsNullOrEmpty(profileDirectory) || profileDirectory.Length < 3 ||
                !char.IsLetter(profileDirectory[0]) || profileDirectory[1] != ':' || profileDirectory[2] != '\\') return 2;
            var launcher = Path.Combine(profileDirectory, "Programs", "Fylr", "bin", "Fylr.exe");
            if (!File.Exists(launcher)) return 2;
            ((dynamic)shell).ShellExecute(launcher, "--taskmgr-desktop", Path.GetDirectoryName(launcher), "open", showNormal);
            return 0;
        }
        catch (Exception error)
        {
            if (error is COMException || error is RuntimeBinderException || error is Win32Exception ||
                error is IOException || error is UnauthorizedAccessException || error is ArgumentException || error is InvalidOperationException)
                return 2;
            throw;
        }
        finally { Release(folder); Release(local); Release(shell); Release(view); Release(browser); Release(windows); }
    }

    static bool IsStandardExplorer(int id)
    {
        int desktopSession, bridgeSession;
        using (var bridge = Process.GetCurrentProcess())
        {
            if (!ProcessIdToSessionId(id, out desktopSession) || !ProcessIdToSessionId(bridge.Id, out bridgeSession) ||
                desktopSession == 0 || desktopSession != bridgeSession) return false;
        }
        var process = OpenProcess(QueryLimitedInformation, false, id);
        if (process == IntPtr.Zero) return false;
        try
        {
            var image = new StringBuilder(32768);
            var length = image.Capacity;
            var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            if (!QueryFullProcessImageName(process, 0, image, ref length) ||
                !string.Equals(image.ToString(), explorer, StringComparison.OrdinalIgnoreCase)) return false;
            IntPtr token;
            if (!OpenProcessToken(process, TokenQuery, out token)) return false;
            try { return IsMediumToken(token); }
            finally { CloseHandle(token); }
        }
        finally { CloseHandle(process); }
    }

    static bool IsMediumToken(IntPtr token)
    {
        int size, elevated;
        if (!GetTokenInformation(token, TokenElevation, out elevated, sizeof(int), out size) || elevated != 0) return false;
        GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out size);
        if (size <= 0 || size > 1024) return false;
        var information = Marshal.AllocHGlobal(size);
        try
        {
            if (!GetTokenInformation(token, TokenIntegrityLevel, information, size, out size)) return false;
            var sid = Marshal.ReadIntPtr(information);
            var last = Marshal.ReadByte(GetSidSubAuthorityCount(sid)) - 1;
            if (last < 0) return false;
            var level = Marshal.ReadInt32(GetSidSubAuthority(sid, last));
            return level >= 0x2000 && level < 0x3000;
        }
        finally { Marshal.FreeHGlobal(information); }
    }

    static void Release(object value) { if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value); }

    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("kernel32.dll")] static extern bool ProcessIdToSessionId(int process, out int session);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(int access, bool inherit, int process);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);
    [DllImport("advapi32.dll")] static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);
    [DllImport("advapi32.dll")] static extern bool GetTokenInformation(IntPtr token, int type, out int value, int length, out int size);
    [DllImport("advapi32.dll")] static extern bool GetTokenInformation(IntPtr token, int type, IntPtr value, int length, out int size);
    [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);
    [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthority(IntPtr sid, int index);
}
