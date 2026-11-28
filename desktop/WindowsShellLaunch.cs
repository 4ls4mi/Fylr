using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Fylr;

sealed partial class FylrWindow
{
    static readonly Guid ThisPcShellId = new("20D04FE0-3AEA-1069-A2D8-08002B30309D");
    const string ShellObject = @"::\{[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}\}";
    static readonly Regex ShellObjectPath = new(@"\A" + ShellObject + @"(?:\\?" + ShellObject + @"|\\[0-9]{1,4})*\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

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
        else if (IsShellNamespaceTarget(shellPath))
            nativeFolder = "shell:" + shellPath;
        return null;
    }

    static bool IsShellNamespaceTarget(string target)
    {
        if (target.Length is 0 or > 1024) return false;
        if (IsNamedShellFolder(target) || ShellObjectPath.IsMatch(target)) return true;
        var parts = target.Split('\\');
        return parts.Length > 1 && (IsNamedShellFolder(parts[0]) || ShellObjectPath.IsMatch(parts[0])) &&
            parts.Skip(1).All(part => ShellObjectPath.IsMatch(part) ||
                (part is not ("" or "." or "..") && part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0));
    }

    static bool IsNamedShellFolder(string name) => name.Length is > 0 and <= 80 && name.All(char.IsAsciiLetterOrDigit);

}
