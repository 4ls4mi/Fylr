using System;
using System.Windows;
using System.Windows.Controls;
namespace Fylr;

// Control Panel, its pages, Task Manager and Settings are tools, not folders. Like the Windows versions they open in their own
// window and show none of the file manager's chrome: no tab strip, navigation sidebar, file search, file commands or status bar.
sealed partial class FylrWindow
{
    Grid? toolsGrid;
    UIElement? toolSidebar, toolDivider, toolStatus, toolSearch, toolCommands, toolBar;

    static bool IsToolLocation(string location) =>
        location == Settings || ControlPanelAppletAt(location) != null ||
        (WindowsLocationPath(location) is { } path && ControlPanelView.Handles(path));

    bool ToolWindowActive => splitOwner == null && tabs.Count > 0 && IsToolLocation(Location);

    bool ToolWindowHasAddress => ToolWindowActive && Location != Settings && ControlPanelAppletAt(Location)?.Canonical != "Fylr.TaskManager";

    string ToolWindowTitle => Location == Settings ? "Settings" : ControlPanelAppletAt(Location)?.Label ?? LabelFor(Location);

    void ApplyToolWindowChrome()
    {
        if (toolsGrid == null) return;
        var tool = ToolWindowActive;
        var address = ToolWindowHasAddress;
        void Show(UIElement? element, bool visible) { if (element != null) element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed; }
        Show(toolBar, !tool || address);
        Show(toolSearch, !tool);
        Show(toolCommands, !tool);
        Show(toolStatus, !tool);
        if (toolsGrid.RowDefinitions.Count > 1) toolsGrid.RowDefinitions[1].Height = tool ? new GridLength(0) : new GridLength(48);
        ApplyNavigationPanelMode();
    }
}
