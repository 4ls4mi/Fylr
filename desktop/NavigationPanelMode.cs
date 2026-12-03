using System;
using System.Windows;
namespace Fylr;
sealed partial class FylrWindow
{
    void ApplyNavigationPanelMode()
    {
        if (layoutSidebarColumn == null || splitOwner != null) return;
        var tool = ToolWindowActive;
        if (toolSidebar != null) toolSidebar.Visibility = tool ? Visibility.Collapsed : Visibility.Visible;
        if (toolDivider != null) toolDivider.Visibility = tool ? Visibility.Collapsed : Visibility.Visible;
        if (tool)
        {
            layoutSidebarColumn.MinWidth = 0; layoutSidebarColumn.MaxWidth = 0; layoutSidebarColumn.Width = new GridLength(0);
            return;
        }
        var mode = prefs.NavigationPanelMode is "Icons only" or "Hidden" ? prefs.NavigationPanelMode : "Full";
        var fullWidth = Math.Clamp(double.IsFinite(prefs.SidebarWidth) ? prefs.SidebarWidth : 192,126,324);
        layoutSidebarColumn.MinWidth = mode == "Full" ? 126 : 0;
        layoutSidebarColumn.MaxWidth = mode == "Full" ? 324 : mode == "Icons only" ? 82 : 0;
        layoutSidebarColumn.Width = new GridLength(mode == "Hidden" ? 0 : mode == "Icons only" ? 82 : fullWidth);
    }
}
