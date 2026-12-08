using System;
using System.IO;
using System.Security;

namespace Fylr;

readonly record struct ExplorerFileVisibility(bool Hidden, bool ProtectedSystem)
{
    public FileAttributes AttributesToSkip => Hidden || ProtectedSystem ? 0 : FileAttributes.Hidden;

    public bool Includes(FileAttributes attributes)
    {
        if (!attributes.HasFlag(FileAttributes.Hidden)) return true;
        return attributes.HasFlag(FileAttributes.System) ? ProtectedSystem : Hidden;
    }

    public bool IncludesPath(string path)
    {
        if (Hidden && ProtectedSystem) return true;
        try { return Includes(File.GetAttributes(path)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException)
        { return false; }
    }
}

sealed partial class FylrWindow
{
    ExplorerFileVisibility CurrentFileVisibility => new(prefs.Hidden, prefs.ShowProtectedSystemFiles);
}
