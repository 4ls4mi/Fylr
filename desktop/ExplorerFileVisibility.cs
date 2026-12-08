using System;
using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Media;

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

    static readonly Brush HiddenOnLight = BrushOf("#606060"), HiddenOnDark = BrushOf("#B8B8B8");
    static Brush HiddenItemForeground => SystemParameters.HighContrast ? SystemColors.WindowTextBrush :
        (WindowsAppearance.Active ? WindowsAppearance.Light : ModernDesign.Light) ? HiddenOnLight : HiddenOnDark;

    static void FadeHiddenArtwork(FrameworkElement graphic, bool hidden)
    {
        if (hidden && !SystemParameters.HighContrast) graphic.Opacity = .66;
    }
}
