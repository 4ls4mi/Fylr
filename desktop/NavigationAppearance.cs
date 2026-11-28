using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    static (string Artwork, string Text, string Fill) SidebarStyle(string destination, string glyph) => destination switch
    {
        Home => ("Fylr.Navigation.Home", "#B7E9FF", "#9B184066"),
        Favorites => ("Fylr.Navigation.Favourites", "#FFE1A1", "#9B553B22"),
        Recent => ("Fylr.Navigation.Recent", "#BDCEFF", "#9B283A65"),
        Tags => ("Fylr.Navigation.Tags", "#AEECCA", "#9B1D5144"),
        Network => ("Microsoft.NetworkAndSharingCenter", "#D3C1FF", "#9B442C68"),
        Settings => ("Fylr.Navigation.Settings", "#F0CBFF", "#9B522C5D"),
        _ => glyph switch
        {
            "\uE713" => ("Microsoft.ControlPanel", "#E2C9FF", "#9B4E3166"),
            "\uE74D" => ("Fylr.RecycleBin", "#A8E9DF", "#9B184C4C"),
            "\uE749" => ("Microsoft.DevicesAndPrinters", "#FFD0AC", "#9B603C28"),
            "\uE968" => ("Microsoft.NetworkAndSharingCenter", "#A9DEFC", "#9B214960"),
            "\uE8F1" => ("Fylr.Navigation.Libraries", "#FDC1E6", "#9B5F2F50"),
            "\uEDA2" => ("Fylr.Navigation.Drive", "#B9E1ED", "#9B2E4E60"),
            _ => ("Fylr.Navigation.Workspace", "#C6D4FF", "#9B353E68")
        }
    };

    static Brush NavigationButtonColor(string glyph) => ThemeColors.IconBrush("#A6A3BE", glyph switch
    {
        "\uE72B" or "\uE72A" => "#91C9FF",
        "\uE74A" or "\uE72C" => "#7BDFC4",
        "\uE80F" or "\uE8C8" => "#9CDDFF",
        "\uE77F" or "\uE710" => "#9FE8BA",
        "\uE8BB" or "\uE711" or "\uE74D" => "#FFA8BF",
        "\uE713" => "#E0B4FB",
        "\uE921" or "\uE922" or "\uE923" => "#BACCFF",
        "\uE895" or "\uE896" => "#9FD6FF",
        "\uE734" => "#FFDA88",
        _ => "#CCBEFF"
    });
}
