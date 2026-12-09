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
