using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Controls;

namespace Fylr;

// Columns / Widths: the Details view's chosen columns and their widths (null = Explorer's default set, filling the width).
sealed record ExplorerViewProfile(string Layout, string Sort, bool? SortDescending, string Group,
    string[]? Columns = null, double[]? Widths = null);
sealed record RememberedExplorerView(string Path, ExplorerViewProfile Profile, bool IncludeSubfolders = false);

sealed partial class FylrWindow
{
    const int RememberedExplorerViewLimit = 256;
    const string NoExplorerGroup = "None";
    static readonly (string Name, string Value)[] ExplorerColumns =
        [("Name", "Name"), ("Date modified", "Modified"), ("Size", "Size"), ("Type", "Type")];

    static string? ExplorerFolderKey(string location)
    {
        if (location.Length > 2048 || !Path.IsPathFullyQualified(location)) return null;
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(location)); }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { return null; }
    }

    static bool ExplorerGroupIsSupported(string? group) => group == NoExplorerGroup || ExplorerColumns.Any(column => column.Value == group);

    static bool ValidExplorerView(ExplorerViewProfile? profile) => profile != null && Views.Contains(profile.Layout) &&
        (ExplorerColumns.Any(column => column.Value == profile.Sort) || DetailsColumnCatalog.Any(column => column.Sort == profile.Sort)) &&
        ExplorerGroupIsSupported(profile.Group);

    ExplorerViewProfile LegacyExplorerView(string viewKey, string fallback)
    {
        var layout = prefs.Layouts.GetValueOrDefault(viewKey, fallback);
        if (!Views.Contains(layout)) layout = fallback;
        var sort = ExplorerColumns.Any(column => column.Value == prefs.Sort) ? prefs.Sort : "Name";
        return new ExplorerViewProfile(layout, sort, prefs.SortDescending, prefs.Group ? "Type" : NoExplorerGroup);
    }

    ExplorerViewProfile DefaultExplorerFolderView => ValidExplorerView(prefs.ExplorerFolderDefaults)
        ? prefs.ExplorerFolderDefaults! : LegacyExplorerView("folders", "Details");

    ExplorerViewProfile CurrentExplorerView
    {
        get
        {
            var key = ExplorerFolderKey(Location);
            var profile = key == null ? LegacyExplorerView(ViewKey, Location is Home or ThisPc ? "Tiles" : Location == Gallery ? "Large icons" : "Details") :
                LookupExplorerView(key) ?? DefaultExplorerFolderView;
            return splitView == null ? profile : profile with { Layout = splitView };
        }
    }

    RememberedExplorerView? SavedExplorerView(string key) => (prefs.ExplorerFolderViews ?? []).Take(RememberedExplorerViewLimit)
        .FirstOrDefault(entry => entry != null && ValidExplorerView(entry.Profile) &&
            string.Equals(entry.Path, key, StringComparison.OrdinalIgnoreCase));

    ExplorerViewProfile? LookupExplorerView(string key) => SavedExplorerView(key)?.Profile ??
        (prefs.ExplorerFolderViews ?? []).Take(RememberedExplorerViewLimit)
            .Where(entry => entry is { IncludeSubfolders: true, Path: { Length: > 0 } parent } && ValidExplorerView(entry.Profile) &&
                key.StartsWith(Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase))
            .MaxBy(entry => entry.Path.Length)?.Profile;

    void StoreExplorerView(string key, ExplorerViewProfile profile, bool? includeSubfolders = null) => prefs.ExplorerFolderViews = [
        new(key, profile, includeSubfolders ?? SavedExplorerView(key)?.IncludeSubfolders ?? false),
        .. (prefs.ExplorerFolderViews ?? []).Where(entry => entry != null &&
            !string.Equals(entry.Path, key, StringComparison.OrdinalIgnoreCase)).Take(RememberedExplorerViewLimit - 1)
    ];

    void StoreBrowserLayout(string layout)
    {
        if (ExplorerFolderKey(Location) is { } key) StoreExplorerView(key, CurrentExplorerView with { Layout = layout });
        else prefs.Layouts[ViewKey] = layout;
    }

    void ApplyExplorerFolderSettings(Func<ExplorerViewProfile, ExplorerViewProfile> change, Action changeDefaults, Action refresh)
    {
        if (ExplorerFolderKey(Location) is { } key)
        {
            var basis = CurrentExplorerView;
            // A split pane's private layout does not become the default layout for this folder.
            if (splitView != null) basis = basis with { Layout = LookupExplorerView(key)?.Layout ?? DefaultExplorerFolderView.Layout };
            StoreExplorerView(key, change(basis));
        }
        else changeDefaults();
        Save();
        refresh();
    }

    IEnumerable<MenuItem> ExplorerFolderViewMenu()
    {
        if (ExplorerFolderKey(Location) is not { } key) yield break;
        yield return MenuAction("Use this view as the default for folders", () =>
        {
            prefs.ExplorerFolderDefaults = CurrentExplorerView;
            Save();
            ApplyToBrowsers(window => window.ForEachExplorerPane(pane =>
            {
                if (ExplorerFolderKey(pane.Location) != null) pane.RenderContent(keepCount: true);
            }));
            Notify("Saved the default folder view.");
        });
        var reset = MenuAction("Reset this folder to its default view", () =>
        {
            prefs.ExplorerFolderViews?.RemoveAll(entry => entry != null && string.Equals(entry.Path, key, StringComparison.OrdinalIgnoreCase));
            collapsedGroups.RemoveWhere(group => group.StartsWith(Location + "\0", StringComparison.OrdinalIgnoreCase));
            if (splitView != null) splitView = DefaultExplorerFolderView.Layout;
            Save();
            RenderContent(keepCount: true);
            (splitOwner ?? this).SaveSplitWorkspace();
        });
        reset.IsEnabled = SavedExplorerView(key) != null || splitView != null;
        yield return reset;
    }

    static (int Order, string Label) FolderGroupKey(FileEntry entry, string group) => group switch
    {
        "Name" => NameGroup(entry.Name),
        "Modified" => ModifiedGroup(entry.Modified.Date, DateTime.Today),
        "Size" when entry.Folder => (0, "Folders"),
        "Size" => entry.Bytes switch
        {
            0 => (1, "Empty (0 B)"),
            <= 16 * 1024 => (2, "Tiny (up to 16 KB)"),
            <= 1024 * 1024 => (3, "Small (up to 1 MB)"),
            <= 128 * 1024 * 1024 => (4, "Medium (up to 128 MB)"),
            <= 1024L * 1024 * 1024 => (5, "Large (up to 1 GB)"),
            _ => (6, "Very large (over 1 GB)")
        },
        _ => (entry.Folder ? 0 : 1, entry.Kind)
    };

    static (int Order, string Label) NameGroup(string name)
    {
        if (name.Length == 0 || !char.IsLetterOrDigit(name[0])) return (0, "Other");
        if (char.IsDigit(name[0])) return (1, "0–9");
        return (2, StringInfo.GetNextTextElement(name).ToUpper(CultureInfo.CurrentCulture));
    }

    static (int Order, string Label) ModifiedGroup(DateTime date, DateTime today)
    {
        if (date == DateTime.MinValue) return (8, "Unknown date");
        if (date > today) return (-1, "Future");
        if (date == today) return (0, "Today");
        if (date == today.AddDays(-1)) return (1, "Yesterday");
        var firstDay = CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        var weekStart = today.AddDays(-((7 + (int)today.DayOfWeek - (int)firstDay) % 7));
        if (date >= weekStart) return (2, "Earlier this week");
        if (date >= weekStart.AddDays(-7)) return (3, "Last week");
        var monthStart = new DateTime(today.Year, today.Month, 1);
        if (date >= monthStart) return (4, "Earlier this month");
        if (date >= monthStart.AddMonths(-1)) return (5, "Last month");
        return date.Year == today.Year ? (6, "Earlier this year") : (7, "Older");
    }

    IEnumerable<IGrouping<string, FileEntry>> GroupExplorerItems(IEnumerable<FileEntry> entries)
    {
        if (Location == Tags) return entries.GroupBy(entry => prefs.Tags.GetValueOrDefault(entry.Path, ""));
        var group = CurrentExplorerView.Group;
        return entries.GroupBy(entry => FolderGroupKey(entry, group).Label).OrderBy(grouping => FolderGroupKey(grouping.First(), group).Order)
            .ThenBy(grouping => grouping.Key, StringComparer.CurrentCultureIgnoreCase);
    }

    string? CurrentItemGroup(FileEntry item) => Location == Tags ? prefs.Tags.GetValueOrDefault(item.Path, "") :
        CurrentExplorerView.Group is { } group && group != NoExplorerGroup ? FolderGroupKey(item, group).Label : null;
}
