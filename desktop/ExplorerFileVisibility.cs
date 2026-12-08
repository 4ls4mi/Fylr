using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

    static bool CanEditItemAttributes(string path) => Path.IsPathFullyQualified(path) &&
        !string.Equals(Path.TrimEndingDirectorySeparator(path), Path.TrimEndingDirectorySeparator(Path.GetPathRoot(path)!), StringComparison.OrdinalIgnoreCase);

    static FileAttributes? ReadItemAttributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException)
        { return null; }
    }

    FileEntry? ReadVisibleItem(string path)
    {
        try { return ReadFileEntry(path, LabelFor(path), CurrentFileVisibility); }
        catch (ArgumentException) { return null; }
    }

    static bool UpdateItemAttributes(string path, FileAttributes mask, FileAttributes values)
    {
        var current = File.GetAttributes(path);
        var updated = (current & ~mask) | (values & mask);
        if (updated == current) return false;
        updated &= ~FileAttributes.Normal;
        File.SetAttributes(path, updated == 0 ? FileAttributes.Normal : updated);
        return true;
    }

    void ChangeItemVisibility(string[] paths, bool hide, Action? refreshPicker)
    {
        var targets = paths.Where(CanEditItemAttributes).Select(Path.TrimEndingDirectorySeparator)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (targets.Length == 0) return;
        var changed = new List<string>();
        var status = hide ? "Hidden. Use View → Show → Hidden items to find hidden items." : "Hidden attribute cleared.";
        RunFileAction(status, () =>
        {
            Exception? firstFailure = null;
            var failures = 0;
            foreach (var path in targets)
            {
                try
                {
                    if (UpdateItemAttributes(path, FileAttributes.Hidden, hide ? FileAttributes.Hidden : 0))
                        changed.Add(path);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException)
                {
                    firstFailure ??= error;
                    failures++;
                }
            }
            if (firstFailure != null)
            {
                var action = hide ? "hide" : "unhide";
                throw new IOException($"Could not {action} {failures} of {targets.Length} items. {firstFailure.Message}", firstFailure);
            }
        }, completed: () =>
        {
            RefreshItemAttributeViews(changed);
            refreshPicker?.Invoke();
        });
    }

    void RefreshItemAttributeViews(IReadOnlyCollection<string> paths)
    {
        if (paths.Count == 0) return;
        var visibility = CurrentFileVisibility;
        var invisible = paths.Where(path => !visibility.IncludesPath(path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var parents = paths.Select(Path.GetDirectoryName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        (splitOwner ?? this).ApplyToBrowsers(pane =>
        {
            if (pane.firstSelection is { } anchor && invisible.Contains(anchor)) pane.firstSelection = null;
            pane.keyboardRangeBase?.ExceptWith(invisible);
            pane.selectionBeforeMenu.ExceptWith(invisible);
            pane.selection.ExceptWith(invisible);
            if (pane == this) pane.RefreshSelection();
            else if (pane.Location is Home or Recent or Favorites or Tags or Search ||
                     parents.Contains(Path.TrimEndingDirectorySeparator(pane.Location))) pane.Refresh(false);
        });
    }

    static readonly Brush HiddenOnLight = BrushOf("#606060"), HiddenOnDark = BrushOf("#B8B8B8");
    static Brush HiddenItemForeground => SystemParameters.HighContrast ? SystemColors.WindowTextBrush :
        (WindowsAppearance.Active ? WindowsAppearance.Light : ModernDesign.Light) ? HiddenOnLight : HiddenOnDark;

    static void FadeHiddenArtwork(FrameworkElement graphic, bool hidden)
    {
        if (hidden && !SystemParameters.HighContrast) graphic.Opacity = .66;
    }
}
