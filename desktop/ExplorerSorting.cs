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
    bool FileSortDescending => prefs.SortDescending ?? DefaultDescending(prefs.Sort);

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

    IEnumerable<object> ExplorerSortMenu(Action refresh)
    {
        foreach (var (label, value) in new[] { ("Name", "Name"), ("Date modified", "Modified"), ("Size", "Size"), ("Type", "Type") })
            yield return CheckedMenu(label, prefs.Sort == value, () => SetSort(value, prefs.Sort == value ? prefs.SortDescending : null, refresh));
        yield return new Separator();
        yield return CheckedMenu("Ascending", !FileSortDescending, () => SetSort(prefs.Sort, false, refresh));
        yield return CheckedMenu("Descending", FileSortDescending, () => SetSort(prefs.Sort, true, refresh));
        yield return new Separator();
        yield return CheckedMenu("Group by type", prefs.Group, () => { prefs.Group = !prefs.Group; Save(); refresh(); });
    }

    void SetSort(string sort, bool? descending, Action refresh)
    {
        prefs.Sort = sort;
        prefs.SortDescending = descending;
        Save();
        refresh();
    }
}
