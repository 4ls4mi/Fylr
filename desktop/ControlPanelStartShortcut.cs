using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security;
using System.Text;
using System.Threading;

namespace Fylr
{
    internal static class ControlPanelStartShortcut
    {
        const string AllControlPanelItems = "::{21EC2020-3AEA-1069-A2DD-08002B30309D}";
        const string ControlPanelCategories = "::{26EE0668-A00A-44D7-9371-BEB064C98683}";
        const string DefaultControlPanel = "::{5399E694-6CE5-4D6C-8FCE-1D8870FDCBA0}";
        const string Arguments = "--shell-folder \"shell:" + AllControlPanelItems + "\"";
        const string OwnedDescription = "Control Panel in Fylr";
        const uint DesktopAbsoluteParsing = 0x80028000;
        const uint UpdateItem = 0x00002000;
        const uint UnicodePath = 0x0005;
        const int MaximumLinkBytes = 1024 * 1024;
        static readonly Guid ShellLinkClass = new Guid("00021401-0000-0000-C000-000000000046");

        internal static bool IsAvailable(string launcher, string dataDirectory)
        {
            return IsAvailable(launcher, WindowsShortcut(), BackupPath(dataDirectory));
        }

        internal static bool IsEnabled(string launcher, string dataDirectory)
        {
            return IsEnabled(launcher, WindowsShortcut(), BackupPath(dataDirectory));
        }

        internal static void SetEnabled(string launcher, string dataDirectory, bool enabled)
        {
            var shortcut = WindowsShortcut();
            if (string.IsNullOrEmpty(shortcut))
            {
                if (enabled) throw new IOException("Windows could not find your Start menu.");
                return;
            }
            SetEnabled(launcher, shortcut, BackupPath(dataDirectory), enabled);
        }

        internal static bool IsAvailable(string launcher, string shortcut, string backup)
        {
            return TryInspect(() =>
            {
                if (!IsPlainFile(shortcut)) return false;
                if (IsOwned(shortcut, launcher)) return IsPlainFile(backup) && IsWindowsControlPanel(backup);
                return IsWindowsControlPanel(shortcut) &&
                    (!File.Exists(backup) || (IsPlainFile(backup) && SameFile(backup, ReadLink(shortcut))));
            });
        }

        internal static bool IsEnabled(string launcher, string shortcut, string backup)
        {
            return TryInspect(() => IsPlainFile(shortcut) && IsOwned(shortcut, launcher));
        }

        internal static void SetEnabled(string launcher, string shortcut, string backup, bool enabled)
        {
            using (var mutex = new Mutex(false, @"Local\FylrControlPanelStartShortcut"))
            {
                bool locked;
                try { locked = mutex.WaitOne(TimeSpan.FromSeconds(5)); }
                catch (AbandonedMutexException) { locked = true; }
                if (!locked) throw new IOException("Another application is updating the Control Panel shortcut.");
                try
                {
                    if (enabled) Redirect(launcher, shortcut, backup);
                    else Restore(launcher, shortcut, backup);
                }
                finally { mutex.ReleaseMutex(); }
            }
        }

        static void Redirect(string launcher, string shortcut, string backup)
        {
            if (!File.Exists(launcher)) throw new IOException("Windows could not find the installed Fylr launcher.");
            if (!IsPlainFile(shortcut)) throw new IOException("Windows could not find the original Control Panel shortcut in Start.");
            if (IsOwned(shortcut, launcher))
            {
                if (!IsPlainFile(backup) || !IsWindowsControlPanel(backup)) throw MissingBackup();
                return;
            }

            var original = ReadLink(shortcut);
            var pending = NewNearbyPath(shortcut);
            try
            {
                WriteNew(pending, original);
                if (!IsWindowsControlPanel(pending))
                    throw new IOException("The Control Panel shortcut in Start already points to a different destination.");
                SaveBackup(backup, original);
                EditLink(pending, launcher);
                if (!IsOwned(pending, launcher)) throw new IOException("Windows could not create the Fylr Control Panel shortcut.");
                ReplaceShortcut(pending, shortcut, original);
            }
            finally { TryDelete(pending); }
        }

        static void Restore(string launcher, string shortcut, string backup)
        {
            if (!IsPlainFile(shortcut) || !IsOwned(shortcut, launcher)) return;
            if (!IsPlainFile(backup)) throw MissingBackup();
            var redirected = ReadLink(shortcut);
            var pending = NewNearbyPath(shortcut);
            try
            {
                WriteNew(pending, ReadLink(backup));
                if (!IsWindowsControlPanel(pending)) throw MissingBackup();
                if (!IsOwned(shortcut, launcher))
                    throw new IOException("The Control Panel shortcut changed while Fylr was restoring it.");
                ReplaceShortcut(pending, shortcut, redirected);
                TryDelete(backup);
            }
            finally { TryDelete(pending); }
        }

        static void SaveBackup(string backup, byte[] original)
        {
            if (File.Exists(backup))
            {
                if (!SameFile(backup, original))
                    throw new IOException("Fylr has a different saved Control Panel shortcut. The current shortcut was preserved.");
                return;
            }
            Directory.CreateDirectory(ParentDirectory(backup));
            var pending = NewNearbyPath(backup);
            try
            {
                WriteNew(pending, original);
                File.Move(pending, backup);
            }
            finally { TryDelete(pending); }
        }

        static void ReplaceShortcut(string pending, string shortcut, byte[] expected)
        {
            if (!SameFile(shortcut, expected)) throw new IOException("The Control Panel shortcut changed while Fylr was updating it.");
            File.Replace(pending, shortcut, null);
            SHChangeNotify(UpdateItem, UnicodePath, shortcut, IntPtr.Zero);
        }

        static bool SameFile(string filename, byte[] expected)
        {
            return IsPlainFile(filename) && ReadLink(filename).SequenceEqual(expected);
        }

        static bool IsPlainFile(string filename)
        {
            return !string.IsNullOrEmpty(filename) && File.Exists(filename) &&
                (File.GetAttributes(filename) & FileAttributes.ReparsePoint) == 0;
        }

        static byte[] ReadLink(string filename)
        {
            using (var file = File.Open(filename, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                if (file.Length <= 0 || file.Length > MaximumLinkBytes)
                    throw new IOException("The Control Panel shortcut has an unexpected size.");
                var bytes = new byte[(int)file.Length];
                int offset = 0;
                while (offset < bytes.Length)
                {
                    int count = file.Read(bytes, offset, bytes.Length - offset);
                    if (count == 0) throw new EndOfStreamException();
                    offset += count;
                }
                return bytes;
            }
        }

        static void WriteNew(string filename, byte[] data)
        {
            using (var file = File.Open(filename, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(data, 0, data.Length);
                file.Flush(true);
            }
        }

        static string NewNearbyPath(string filename)
        {
            return Path.Combine(ParentDirectory(filename), ".fylr-control-panel-" + Guid.NewGuid().ToString("N") + ".lnk");
        }

        static string ParentDirectory(string filename)
        {
            var directory = Path.GetDirectoryName(filename);
            if (directory == null || directory.Length == 0) throw new IOException("Windows could not find the shortcut directory.");
            return directory;
        }

        static string WindowsShortcut()
        {
            var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            return string.IsNullOrEmpty(programs) ? "" : Path.Combine(programs, "System Tools", "Control Panel.lnk");
        }

        static string BackupPath(string dataDirectory)
        {
            return Path.Combine(dataDirectory, "Shortcuts", "Control Panel (Windows original).lnk");
        }

        static IOException MissingBackup()
        {
            return new IOException("Fylr could not verify its saved copy of the Windows Control Panel shortcut.");
        }

        static void TryDelete(string filename)
        {
            try { File.Delete(filename); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
        }

        static bool TryInspect(Func<bool> inspect)
        {
            try { return inspect(); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (SecurityException) { return false; }
            catch (COMException) { return false; }
        }

        static bool IsOwned(string filename, string launcher)
        {
            return ReadShellLink(filename, link =>
                string.Equals(ReadText((path, length) => link.GetPath(path, length, IntPtr.Zero, 0)), launcher, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(ReadText(link.GetArguments), Arguments, StringComparison.Ordinal) &&
                string.Equals(ReadText(link.GetDescription), OwnedDescription, StringComparison.Ordinal));
        }

        static bool IsWindowsControlPanel(string filename)
        {
            return ReadShellLink(filename, link =>
            {
                if (ReadText((path, length) => link.GetPath(path, length, IntPtr.Zero, 0)).Length != 0 ||
                    ReadText(link.GetArguments).Length != 0) return false;
                IntPtr idList = IntPtr.Zero, name = IntPtr.Zero;
                try
                {
                    if (link.GetIdList(out idList) != 0 || idList == IntPtr.Zero ||
                        SHGetNameFromIDList(idList, DesktopAbsoluteParsing, out name) < 0 || name == IntPtr.Zero) return false;
                    var target = Marshal.PtrToStringUni(name);
                    return string.Equals(target, DefaultControlPanel, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(target, AllControlPanelItems, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(target, ControlPanelCategories, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(target, ControlPanelCategories + @"\0", StringComparison.OrdinalIgnoreCase);
                }
                finally
                {
                    if (name != IntPtr.Zero) Marshal.FreeCoTaskMem(name);
                    if (idList != IntPtr.Zero) Marshal.FreeCoTaskMem(idList);
                }
            });
        }

        static T ReadShellLink<T>(string filename, Func<IShellLink, T> read)
        {
            var link = NewShellLink();
            try
            {
                ((IPersistFile)link).Load(filename, 0);
                return read(link);
            }
            finally { Marshal.FinalReleaseComObject(link); }
        }

        static void EditLink(string filename, string launcher)
        {
            var link = NewShellLink();
            try
            {
                var file = (IPersistFile)link;
                file.Load(filename, 2);
                Marshal.ThrowExceptionForHR(link.SetPath(launcher));
                Marshal.ThrowExceptionForHR(link.SetArguments(Arguments));
                Marshal.ThrowExceptionForHR(link.SetDescription(OwnedDescription));
                Marshal.ThrowExceptionForHR(link.SetWorkingDirectory(ParentDirectory(launcher)));
                file.Save(filename, true);
            }
            finally { Marshal.FinalReleaseComObject(link); }
        }

        static IShellLink NewShellLink()
        {
            var type = Type.GetTypeFromCLSID(ShellLinkClass, true);
            if (type == null) throw new COMException("The Windows shortcut service is unavailable.");
            var link = Activator.CreateInstance(type) as IShellLink;
            if (link == null) throw new COMException("Windows could not create a shortcut object.");
            return link;
        }

        static string ReadText(Func<StringBuilder, int, int> get)
        {
            var buffer = new StringBuilder(1024);
            Marshal.ThrowExceptionForHR(get(buffer, buffer.Capacity));
            return buffer.ToString();
        }

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellLink
        {
            [PreserveSig] int GetPath([MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int length, IntPtr findData, uint flags);
            [PreserveSig] int GetIdList(out IntPtr idList);
            void SetIdList();
            [PreserveSig] int GetDescription([MarshalAs(UnmanagedType.LPWStr)] StringBuilder value, int length);
            [PreserveSig] int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string description);
            void GetWorkingDirectory();
            [PreserveSig] int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);
            [PreserveSig] int GetArguments([MarshalAs(UnmanagedType.LPWStr)] StringBuilder value, int length);
            [PreserveSig] int SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
            void GetHotkey();
            void SetHotkey();
            void GetShowCommand();
            void SetShowCommand();
            void GetIconLocation();
            void SetIconLocation();
            void SetRelativePath();
            void Resolve();
            [PreserveSig] int SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
        }

        [DllImport("shell32.dll")]
        static extern int SHGetNameFromIDList(IntPtr idList, uint nameKind, out IntPtr name);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern void SHChangeNotify(uint eventId, uint flags, string path, IntPtr unused);
    }
}
