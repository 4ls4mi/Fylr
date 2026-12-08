using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    sealed class ItemInteractionAccent
    {
        internal Brush Edge = Brushes.Transparent;
        internal Brush Hover = Brushes.Transparent;
        internal Brush SelectedFill = Brushes.Transparent;
        internal bool Selected, Hovered;
    }

    static readonly ConditionalWeakTable<Border, ItemInteractionAccent> ItemAccents = new();

    static void UseItemAccent(Border panel, FrameworkElement artwork, Brush fallback)
    {
        if (SystemParameters.HighContrast || WindowsAppearance.Active) return;
        var state = ItemAccents.GetOrCreateValue(panel);
        var fallbackColor = fallback is SolidColorBrush solid ? solid.Color : Color.FromRgb(137, 187, 232);
        IconAccent.Observe(panel, artwork, fallbackColor, color =>
        {
            state.Edge = IconAccent.Brush(color);
            state.Hover = IconAccent.Fill(color, selected: false);
            state.SelectedFill = IconAccent.Fill(color, selected: true);
            if (state.Selected || state.Hovered) PaintSelectionState(panel, state.Selected, state.Hovered);
        });
    }

    static void ApplyItemAccent(Border card, Border wash, bool selected)
    {
        if (!SystemParameters.HighContrast && ItemAccents.TryGetValue(card, out var state))
        {
            wash.Background = selected ? state.SelectedFill : state.Hover;
            card.BorderBrush = state.Edge;
        }
        else
        {
            wash.SetResourceReference(Border.BackgroundProperty, selected ? "FylrItemSelected" : "FylrItemHover");
            card.SetResourceReference(Border.BorderBrushProperty, selected ? "FylrItemSelectedEdge" : "FylrItemHoverEdge");
        }
    }
}
