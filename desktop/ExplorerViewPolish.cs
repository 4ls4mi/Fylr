using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Fylr;

sealed partial class FylrWindow
{
    // Tiles view cards light up in the item's own icon colour on hover and selection, like the icon views'
    // artwork glow and the approved menu highlight: a soft halo and a firmer edge in that colour.
    static void GlowCard(Border card, bool selected, bool hovered)
    {
        if ((!selected && !hovered) || SystemParameters.HighContrast || !ItemAccents.TryGetValue(card, out var state) ||
            state.Edge is not SolidColorBrush { Color: var tone })
        {
            card.Effect = null;
            card.BorderThickness = new Thickness(1);
            return;
        }
        card.BorderThickness = new Thickness(selected ? 1.5 : 1);
        card.Effect = new DropShadowEffect
        {
            Color = tone, ShadowDepth = 0, BlurRadius = selected ? 16 : 11, Opacity = selected ? .55 : .35,
            RenderingBias = RenderingBias.Performance
        };
    }
}

sealed partial class FylrWindow
{
    // OneDrive-style availability badge at the item's lower left: cloud = online only, outlined check = on this device,
    // filled check = always kept on this device. Shown only inside a cloud sync root.
    void AddCloudBadge(Border panel, FileEntry entry, string layout)
    {
        RefreshCloudState();
        if (!currentFolderInSyncRoot || layout == "Details") return;
        var path = entry.Path;
        _ = System.Threading.Tasks.Task.Run(() => ShellProperties.StateOf(path)).ContinueWith(task =>
        {
            if (task.Status != System.Threading.Tasks.TaskStatus.RanToCompletion || task.Result == ShellProperties.CloudState.None) return;
            if (panel.Child is not UIElement content || panel.Child is Grid { Tag: "fylr-cloud" }) return;
            panel.Child = null;
            var host = new Grid { Tag = "fylr-cloud" };
            host.Children.Add(content);
            host.Children.Add(CloudBadge(task.Result));
            panel.Child = host;
        }, System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext());
    }

    static FrameworkElement CloudBadge(ShellProperties.CloudState state)
    {
        var green = BrushOf("#4FC27A");
        var (glyph, fill, ink, edge) = state switch
        {
            ShellProperties.CloudState.OnlineOnly => ("\uE753", (Brush)Brushes.Transparent, BrushOf("#7EB8F2"), (Brush)Brushes.Transparent),
            ShellProperties.CloudState.AlwaysAvailable => ("\uE73E", green, Brushes.White, green),
            _ => ("\uE73E", (Brush)Brushes.Transparent, green, green)
        };
        var mark = new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = state == ShellProperties.CloudState.OnlineOnly ? 13 : 8, Foreground = ink,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.Bold };
        var badge = new Border
        {
            Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Background = fill, BorderBrush = edge,
            BorderThickness = new Thickness(state == ShellProperties.CloudState.OnlineOnly ? 0 : 1.2), Child = mark,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(1, 0, 0, 1),
            IsHitTestVisible = false, ToolTip = CloudStatusText(state)
        };
        System.Windows.Automation.AutomationProperties.SetName(badge, CloudStatusText(state));
        return badge;
    }

    void SetCloudPinned(string[] paths, bool keep)
    {
        var failed = paths.Count(path => !ShellProperties.SetPinned(path, keep));
        Notify(failed == 0 ? (keep ? "These items will be kept on this device." : "Space will be freed; the items stay available online.")
            : "Some items could not be changed.");
        RenderContent(keepCount: true);
    }
}
