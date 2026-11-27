using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Fylr;

sealed partial class FylrWindow
{
    static readonly Guid ThisPcShellId = new("20D04FE0-3AEA-1069-A2D8-08002B30309D");

    static string? ResolveShellFolder(string argument, out string? nativeFolder)
    {
        nativeFolder = null;
        // The registry command appends a dot to keep a drive root's trailing slash inside quotes.
        var path = argument.EndsWith(@"\.", StringComparison.Ordinal) ? argument[..^2] : argument;
        if (path.Length == 2 && char.IsAsciiLetter(path[0]) && path[1] == ':') path += "\\";
        if (Path.IsPathFullyQualified(path) && Directory.Exists(path)) return Path.GetFullPath(path);
        if (!path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) && !path.StartsWith("::", StringComparison.Ordinal))
            return null;

        var shellPath = path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) ? path[6..] : path;
        if (shellPath.Equals("MyComputerFolder", StringComparison.OrdinalIgnoreCase)) return "--this-pc";
        if (shellPath.StartsWith("::", StringComparison.Ordinal) && Guid.TryParseExact(shellPath[2..], "B", out var id))
        {
            if (id == ThisPcShellId) return "--this-pc";
            nativeFolder = "shell:::" + id.ToString("B");
        }
        else if (shellPath.Length is > 0 and <= 80 && shellPath.All(char.IsAsciiLetterOrDigit))
            nativeFolder = "shell:" + shellPath;
        return null;
    }

    static int OpenNativeShellFolder(string? folder)
    {
        if (folder == null) return 2;
        try
        {
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var explorer = new ProcessStartInfo(Path.Combine(windows, "explorer.exe")) { UseShellExecute = false };
            explorer.ArgumentList.Add(folder);
            using var process = Process.Start(explorer);
            return process != null ? 0 : 2;
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException) { return 2; }
    }
}
