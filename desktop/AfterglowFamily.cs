using System.Windows.Media;

namespace Fylr;

static class AfterglowFamily
{
    // The screenshot runner starts a fresh process per swatch.
    internal static bool Alternate { get; set; }

    internal sealed record Swatch(Color A, Color B, Color Core, TileStyles.Colors Material);

    static Swatch Create(string a, string b, string core, string face, string shadow, string trim) =>
        new(ThemeColors.Parse(a), ThemeColors.Parse(b), ThemeColors.Parse(core), new(core, a, face, shadow, trim));

    static readonly Swatch Rose = Create("#FF168F", "#FF604B", "#FFE2DD", "#4E233F", "#261521", "#CF618D");
    static readonly Swatch Tide = Create("#00EFBC", "#00B8FF", "#D0FFF6", "#123C46", "#0D232C", "#43CFC3");
    static readonly Swatch Violet = Create("#8E36FF", "#F638DF", "#F7CAFF", "#38234E", "#21152E", "#A278EB");
    static readonly Swatch Solar = Create("#FF4316", "#FFB81E", "#FFF0A9", "#492D23", "#281B19", "#DC9060");
    static readonly Swatch Polar = Create("#295FFF", "#3BE4FF", "#E0F8FF", "#203353", "#121B32", "#74AEFF");
    static readonly Swatch Jade = Create("#00ED88", "#CAFF38", "#EEFFB7", "#1D4132", "#12261E", "#70C68A");

    internal static Swatch For(string style) => style switch
    {
        TileStyles.InkAndEnamel => Alternate ? Solar : Violet,
        TileStyles.SmokedViolet => Alternate ? Jade : Polar,
        _ => Alternate ? Tide : Rose
    };

    internal static (Color A, Color B, Color Core) Colors(string style)
    {
        var swatch = For(style);
        return (swatch.A, swatch.B, swatch.Core);
    }
}
