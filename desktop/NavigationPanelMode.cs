using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    static readonly string[] NavigationPanelModes = ["Full", "Icons only", "Hidden"];
    Button? navigationPanelDisplay, showNavigationPanel;

    Button BuildNavigationPanelDisplayButton()
    {
        var button = SidebarButton(SidebarSymbol("\uE700", "@navigation-mode", 19), () => { }, "Navigation panel display");
        var options = Array.ConvertAll(NavigationPanelModes, mode => CheckedMenu(mode, prefs.NavigationPanelMode == mode, () => ChangeNavigationPanelMode(mode)));
        SetDropdown(button, options);
        button.ContextMenu!.Opened += (_, _) =>
        {
            foreach (var item in options) item.IsChecked = (string)item.Header == prefs.NavigationPanelMode;
        };
        button.Width = 34;
        button.Height = 32;
        button.Padding = new Thickness(0);
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.Margin = new Thickness(1, 0, 0, 6);
        return navigationPanelDisplay = button;
    }

    Button BuildShowNavigationPanelButton()
    {
        showNavigationPanel = SidebarButton(SidebarSymbol("\uE700", "@navigation-mode", 19), () => ChangeNavigationPanelMode("Full"), "Show navigation panel");
        showNavigationPanel.Width = 34;
        showNavigationPanel.Padding = new Thickness(0);
        showNavigationPanel.Margin = new Thickness(0, 0, 4, 0);
        showNavigationPanel.Visibility = Visibility.Collapsed;
        return showNavigationPanel;
    }

    void ChangeNavigationPanelMode(string mode)
    {
        if (prefs.NavigationPanelMode == mode) return;
        prefs.NavigationPanelMode = mode;
        Save();
        ApplyToBrowsers(window => window.RenderSidebar());
        var target = mode == "Hidden" ? showNavigationPanel : navigationPanelDisplay;
        if (target != null)
            Dispatcher.BeginInvoke(() => target.Focus(), DispatcherPriority.Input);
    }

    void ApplyNavigationPanelMode()
    {
        if (layoutSidebarColumn == null || splitOwner != null) return;
        var tool = ToolWindowActive;
        var mode = prefs.NavigationPanelMode;
        var full = mode is not ("Icons only" or "Hidden");
        var hidden = mode == "Hidden";
        if (toolSidebar != null) toolSidebar.Visibility = tool || hidden ? Visibility.Collapsed : Visibility.Visible;
        if (toolDivider != null) toolDivider.Visibility = tool || !full ? Visibility.Collapsed : Visibility.Visible;
        if (showNavigationPanel != null) showNavigationPanel.Visibility = !tool && hidden ? Visibility.Visible : Visibility.Collapsed;
        if (tool || hidden)
        {
            layoutSidebarColumn.MinWidth = 0;
            layoutSidebarColumn.MaxWidth = 0;
            layoutSidebarColumn.Width = new GridLength(0);
            return;
        }
        var fullWidth = Math.Clamp(double.IsFinite(prefs.SidebarWidth) ? prefs.SidebarWidth : 192, 126, 324);
        layoutSidebarColumn.MinWidth = 0;
        layoutSidebarColumn.MaxWidth = full ? 324 : 82;
        if (full) layoutSidebarColumn.MinWidth = 126;
        layoutSidebarColumn.Width = new GridLength(full ? fullWidth : 82);
    }
}
