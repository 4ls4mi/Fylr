using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;

namespace Fylr;

static class AfterglowFamily
{
    static readonly Dictionary<string, (Color A, Color B, Color Core)> Swatches = TileStyles.Choices
        .Where(preset => preset.Secondary != null)
        .ToDictionary(preset => preset.Id, preset => (
            ThemeColors.Parse(preset.Material.Accent), ThemeColors.Parse(preset.Secondary!), ThemeColors.Parse(preset.Material.Highlight)),
            StringComparer.Ordinal);

    internal static (Color A, Color B, Color Core) Colors(string style) => Swatches[style];
}
