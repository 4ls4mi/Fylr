using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Controls;

namespace Fylr;

sealed partial class FylrWindow
{
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int StrCmpLogicalW(string left, string right);

    static readonly IComparer<string> ExplorerNameOrder = Comparer<string>.Create(StrCmpLogicalW);
    static bool DefaultDescending(string sort) => sort is "Modified" or "Size";
    bool FileSortDescending => CurrentExplorerView.SortDescending ?? DefaultDescending(CurrentExplorerView.Sort);

    static IEnumerable<FileEntry> SortEntries(IEnumerable<FileEntry> entries, string sort,
        bool preserveOrder = false, bool? descending = null)
    {
        bool reverse = descending ?? DefaultDescending(sort);
        return sort switch
        {
            "Modified" => (reverse ? entries.OrderByDescending(entry => entry.Modified) : entries.OrderBy(entry => entry.Modified))
                .ThenBy(entry => entry.Name, ExplorerNameOrder),
            "Size" => (reverse ? entries.OrderByDescending(entry => entry.Bytes) : entries.OrderBy(entry => entry.Bytes))
                .ThenBy(entry => entry.Name, ExplorerNameOrder),
            "Type" => (reverse ? entries.OrderByDescending(entry => entry.Kind) : entries.OrderBy(entry => entry.Kind))
                .ThenBy(entry => entry.Name, ExplorerNameOrder),
            _ when preserveOrder && descending == null => entries,
            _ => reverse ? entries.OrderByDescending(entry => entry.Folder).ThenByDescending(entry => entry.Name, ExplorerNameOrder)
                : entries.OrderByDescending(entry => entry.Folder).ThenBy(entry => entry.Name, ExplorerNameOrder)
        };
    }

    IEnumerable<object> ExplorerSortMenu(Action refresh, bool picker = false)
    {
        var profile = CurrentExplorerView;
        var sort = picker ? prefs.Sort : profile.Sort;
        var direction = picker ? prefs.SortDescending : profile.SortDescending;
        var descending = direction ?? DefaultDescending(sort);
        foreach (var (label, value) in ExplorerColumns)
            yield return CheckedMenu(label, sort == value, () => ChangeSort(value, sort == value ? direction : null));
        yield return new Separator();
        yield return CheckedMenu("Ascending", !descending, () => ChangeSort(sort, false));
        yield return CheckedMenu("Descending", descending, () => ChangeSort(sort, true));
        yield return new Separator();
        if (picker || ExplorerFolderKey(Location) == null)
            yield return CheckedMenu("Group by type", prefs.Group, () => { prefs.Group = !prefs.Group; Save(); refresh(); });
        else
        {
            var grouping = MenuEntry("Group by");
            grouping.Items.Add(CheckedMenu("None", profile.Group == NoExplorerGroup, () => SetGroup(NoExplorerGroup, refresh)));
            foreach (var (label, value) in ExplorerColumns)
                grouping.Items.Add(CheckedMenu(label, profile.Group == value, () => SetGroup(value, refresh)));
            yield return grouping;
        }

        void ChangeSort(string value, bool? reverse)
        {
            if (!picker) { SetSort(value, reverse, refresh); return; }
            prefs.Sort = value;
            prefs.SortDescending = reverse;
            Save();
            refresh();
        }
    }

    void SetSort(string sort, bool? descending, Action refresh) => ApplyExplorerFolderSettings(
        profile => profile with { Sort = sort, SortDescending = descending },
        () => { prefs.Sort = sort; prefs.SortDescending = descending; }, refresh);

    void SetGroup(string group, Action refresh) => ApplyExplorerFolderSettings(
        profile => profile with { Group = group }, () => prefs.Group = group == "Type", refresh);
}
