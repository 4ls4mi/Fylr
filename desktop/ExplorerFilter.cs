using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;

namespace Fylr;

// The command bar's Filter, like File Explorer's column filters: show only some types, modified dates or sizes.
// A filter belongs to the folder it was set in and is dropped when you go somewhere else, as in Explorer.
sealed class ExplorerFilterState
{
    public string Location = "";
    public readonly HashSet<string> Kinds = new(StringComparer.CurrentCultureIgnoreCase);
    public readonly HashSet<string> Dates = [];
    public readonly HashSet<string> Sizes = [];
    public bool Empty => Kinds.Count == 0 && Dates.Count == 0 && Sizes.Count == 0;
}

sealed partial class FylrWindow
{
    ExplorerFilterState? explorerFilter;
    List<FileEntry> unfilteredVisible = [];

    bool ExplorerFilterActive => explorerFilter is { Empty: false } filter && string.Equals(filter.Location, Location, StringComparison.OrdinalIgnoreCase);

    List<FileEntry> FilterExplorerItems(List<FileEntry> entries)
    {
        unfilteredVisible = entries;
        if (!ExplorerFilterActive) return entries;
        var filter = explorerFilter!;
        var today = DateTime.Today;
        return entries.Where(entry =>
            (filter.Kinds.Count == 0 || filter.Kinds.Contains(entry.Kind)) &&
            (filter.Dates.Count == 0 || filter.Dates.Contains(ModifiedGroup(entry.Modified.Date, today).Label)) &&
            (filter.Sizes.Count == 0 || filter.Sizes.Contains(FolderGroupKey(entry, "Size").Label))).ToList();
    }

    string ExplorerFilterStatus => ExplorerFilterActive ? $"  •  filtered from {unfilteredVisible.Count:N0}" : "";

    Button ExplorerFilterButton(FylrWindow browser)
    {
        var button = Capsule("", "Filter", () => { });
        button.ToolTip = "Filter";
        if (browser.ExplorerFilterActive)
        {
            button.BorderBrush = Violet;
            button.Background = ColoredWash(Violet, 52);
            button.ToolTip = "Filter (on)";
        }
        SetDropdown(button, []);
        button.ContextMenu!.Opened += (_, _) =>
        {
            var menu = button.ContextMenu;
            menu.Items.Clear();
            foreach (var item in browser.ExplorerFilterMenu()) menu.Items.Add(item);
        };
        return button;
    }

    IEnumerable<object> ExplorerFilterMenu()
    {
        var active = ExplorerFilterActive ? explorerFilter! : null;
        var today = DateTime.Today;
        var entries = unfilteredVisible;

        var kinds = MenuEntry("Type", "");
        foreach (var kind in entries.Select(entry => entry.Kind).Distinct(StringComparer.CurrentCultureIgnoreCase)
                     .Order(StringComparer.CurrentCultureIgnoreCase).Take(60))
            kinds.Items.Add(CheckedMenu(kind, active?.Kinds.Contains(kind) == true, () => ToggleExplorerFilter(filter => filter.Kinds, kind)));
        kinds.IsEnabled = kinds.Items.Count > 0;
        yield return kinds;

        var dates = MenuEntry("Date modified", "");
        foreach (var label in entries.Select(entry => ModifiedGroup(entry.Modified.Date, today)).Distinct().OrderBy(group => group.Order).Select(group => group.Label))
            dates.Items.Add(CheckedMenu(label, active?.Dates.Contains(label) == true, () => ToggleExplorerFilter(filter => filter.Dates, label)));
        dates.IsEnabled = dates.Items.Count > 0;
        yield return dates;

        var sizes = MenuEntry("Size", "");
        foreach (var label in entries.Select(entry => FolderGroupKey(entry, "Size")).Distinct().OrderBy(group => group.Order).Select(group => group.Label))
            sizes.Items.Add(CheckedMenu(label, active?.Sizes.Contains(label) == true, () => ToggleExplorerFilter(filter => filter.Sizes, label)));
        sizes.IsEnabled = sizes.Items.Count > 0;
        yield return sizes;

        yield return new Separator();
        var clear = MenuAction("Clear filter", ClearExplorerFilter, null, "");
        clear.IsEnabled = active != null;
        yield return clear;
    }

    void ToggleExplorerFilter(Func<ExplorerFilterState, HashSet<string>> part, string value)
    {
        if (explorerFilter == null || !string.Equals(explorerFilter.Location, Location, StringComparison.OrdinalIgnoreCase))
            explorerFilter = new ExplorerFilterState { Location = Location };
        var set = part(explorerFilter);
        if (!set.Remove(value)) set.Add(value);
        ClearFileSelection();
        RenderContent(keepCount: true);
    }

    void ClearExplorerFilter()
    {
        explorerFilter = null;
        RenderContent(keepCount: true);
    }
}
