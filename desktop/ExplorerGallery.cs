using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace Fylr;

// Explorer's Gallery: the photos and videos from Pictures (and its Camera Roll and Screenshots), plus Videos, newest
// first and grouped by month, shown as thumbnails.
sealed partial class FylrWindow
{
    const string Gallery = "@gallery";
    static readonly string[] GalleryExtensions =
        [".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".heic", ".heif", ".tif", ".tiff", ".avif", ".jxl", ".raw", ".dng", ".cr2", ".nef", ".arw",
         ".mp4", ".mov", ".m4v", ".avi", ".mkv", ".wmv", ".webm", ".3gp"];
    const int GalleryLimit = 4000;
    static Task<List<string>>? galleryScan;
    static DateTime galleryScannedAt;

    static IEnumerable<string> GalleryFolders()
    {
        foreach (var folder in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                     Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
                     Environment.GetFolderPath(Environment.SpecialFolder.CommonPictures)
                 }.Where(folder => folder.Length > 0 && Directory.Exists(folder)).Distinct(StringComparer.OrdinalIgnoreCase))
            yield return folder;
    }

    // The file list of the Gallery, read in the background; the page re-renders when it is ready.
    List<string>? GalleryPaths()
    {
        if (galleryScan == null || DateTime.UtcNow - galleryScannedAt > TimeSpan.FromMinutes(2) && galleryScan.IsCompleted)
        {
            galleryScannedAt = DateTime.UtcNow;
            var visibility = CurrentFileVisibility;
            galleryScan = Task.Run(() => ScanGallery(visibility));
            galleryScan.ContinueWith(_ => ApplyToBrowsers(window => window.ForEachExplorerPane(pane =>
            {
                if (pane.Location == Gallery) pane.RenderContent(keepCount: true);
            })), TaskScheduler.FromCurrentSynchronizationContext());
        }
        return galleryScan.IsCompletedSuccessfully ? galleryScan.Result : null;
    }

    static List<string> ScanGallery(ExplorerFileVisibility visibility)
    {
        var found = new List<(string Path, DateTime Modified)>();
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System | FileAttributes.ReparsePoint };
        foreach (var folder in GalleryFolders())
        {
            try
            {
                foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", options))
                {
                    if (Array.IndexOf(GalleryExtensions, file.Extension.ToLowerInvariant()) < 0 || !visibility.Includes(file.Attributes)) continue;
                    found.Add((file.FullName, file.LastWriteTime));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return found.OrderByDescending(item => item.Modified).Take(GalleryLimit).Select(item => item.Path)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    // Month groups, newest first, like Explorer's Gallery timeline.
    void AddGalleryGroups(StackPanel body, IEnumerable<FileEntry> entries)
    {
        foreach (var month in entries.OrderByDescending(entry => entry.Modified)
                     .GroupBy(entry => new DateTime(entry.Modified.Year, entry.Modified.Month, 1)))
            AddFileGroup(body, month.Key.ToString("MMMM yyyy", CultureInfo.CurrentCulture), month.ToList());
    }
}
