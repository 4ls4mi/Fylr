using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Fylr;

sealed partial class FylrWindow
{
    static (List<string> Locations, int Active) BrowserStartupTabs(string landing, IReadOnlyList<string> saved)
    {
        var (locations, _) = BrowserTabsForRestore(saved, 0);
        var tab = locations.IndexOf(landing);
        if (tab >= 0) return (locations, tab);
        locations.Insert(0, landing);
        return (locations, 0);
    }

    void OpenFolderInBackgroundTab(string location)
    {
        var window = splitOwner ?? this;
        window.tabs.Add(new BrowserTab(location));
        window.RenderTabs();
    }

    void AddMiddleClickFolderGesture(UIElement element, string location)
    {
        if (IsToolLocation(location)) return;
        element.MouseUp += (_, args) =>
        {
            if (args.ChangedButton != MouseButton.Middle || !IsFolderOrPage(location)) return;
            OpenFolderInBackgroundTab(location);
            args.Handled = true;
        };
    }

    void DuplicateTab(int index)
    {
        var source = tabs[index];
        var copy = new BrowserTab(source.Location) { Query = source.Query, SearchFrom = source.SearchFrom };
        tabs.Insert(index + 1, copy);
        if (index < currentTab) currentTab++;
        SwitchTab(index + 1);
    }

    void ConfigureExplorerTabMenu(Border tab, int index)
    {
        tab.PreviewMouseUp += (_, args) =>
        {
            if (args.ChangedButton != MouseButton.Middle) return;
            CloseTab(index);
            args.Handled = true;
        };
        tab.ContextMenu = AcrylicMenu();
        tab.ContextMenu.Items.Add(MenuAction("Duplicate tab", () => DuplicateTab(index), null, "\uE8C8"));
        tab.ContextMenu.Items.Add(MenuAction("Close tab", () => CloseTab(index), "Ctrl+W", "\uE711"));
    }
}
