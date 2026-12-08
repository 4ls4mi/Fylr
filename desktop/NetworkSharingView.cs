using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    FrameworkElement NetworkPanel(Func<PropertyShareUpdate.Share[]>? readLocalShares = null)
    {
        var page = new StackPanel();
        AutomationProperties.SetAutomationId(page, "FylrNetworkSharingPage");
        var address = PickerField("Network path");
        address.MinHeight = 31;
        address.Margin = new Thickness(0, 0, 6, 0);
        address.ToolTip = @"\\computer\share";
        var validation = Text("", 11, Muted);
        validation.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(validation, AutomationLiveSetting.Polite);
        var addressHost = new Grid();
        addressHost.Children.Add(address);
        var addressHint = Text(@"\\computer\share", 12, Muted);
        addressHint.Margin = new Thickness(12, 0, 10, 0);
        addressHint.IsHitTestVisible = false;
        addressHost.Children.Add(addressHint);
        address.TextChanged += (_, _) => addressHint.Visibility = address.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var connect = Horizontal();
        Put(connect, Capsule("\uE838", "Open path", OpenNetworkPath), Dock.Right);
        Put(connect, addressHost);
        page.Children.Add(connect);
        page.Children.Add(validation);
        address.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter) { args.Handled = true; OpenNetworkPath(); }
        };
        var tools = new WrapPanel { Margin = new Thickness(0, 6, 0, 7) };
        tools.Children.Add(Capsule("\uE774", "Browse Windows Network", () => Navigate(WindowsLocationPrefix + NetworkPlacesFolder)));
        tools.Children.Add(Capsule("\uE9E9", "Sharing settings", () => Navigate(AppletLocation("Fylr.AdvancedSharingSettings"))));
        var refresh = Capsule("\uE72C", "Refresh shares", () => { });
        tools.Children.Add(refresh);
        page.Children.Add(tools);
        var local = NetworkSection("Windows shares on this PC");
        var temporary = NetworkSection("Fylr sharing links");
        RenderLinks();
        refresh.Click += (_, _) => { RenderLinks(); _ = LoadShares(); };
        _ = LoadShares();
        return page;

        StackPanel NetworkSection(string title)
        {
            var contents = new StackPanel();
            var section = new StackPanel { Margin = new Thickness(0, 7, 0, 13) };
            section.Children.Add(Text(title, 15, Ink, FontWeights.SemiBold));
            section.Children.Add(contents);
            page.Children.Add(section);
            return contents;
        }

        void OpenNetworkPath()
        {
            var path = address.Text.Trim().Trim('"');
            if (IsUncComputer(path)) { Navigate(WindowsLocationPrefix + path.TrimEnd('\\')); return; }
            if (!path.StartsWith(@"\\", StringComparison.Ordinal) || !Path.IsPathFullyQualified(path))
            {
                validation.Text = @"Enter a computer or shared-folder path such as \\computer\share.";
                validation.Visibility = Visibility.Visible;
                return;
            }
            validation.Visibility = Visibility.Collapsed;
            OpenAddress(path);
        }

        async Task LoadShares()
        {
            refresh.IsEnabled = false;
            local.Children.Clear();
            local.Children.Add(Text("Reading Windows shares…", 12, Muted));
            PropertyShareUpdate.Share[] read = [];
            string? error = null;
            try { read = await Task.Run(readLocalShares ?? PropertyShareUpdate.ReadLocal).ConfigureAwait(false); }
            catch (Exception failure) when (failure is Win32Exception or IOException or UnauthorizedAccessException)
            { error = failure.Message; }
            if (page.Dispatcher.HasShutdownStarted) return;
            await page.Dispatcher.InvokeAsync(() =>
            {
                local.Children.Clear();
                if (error != null)
                {
                    var message = Text("Windows shares are unavailable. " + error, 12, Muted);
                    message.TextWrapping = TextWrapping.Wrap;
                    local.Children.Add(message);
                }
                else if (read.Length == 0) local.Children.Add(Text("No folders on this PC are shared through Windows.", 12, Muted));
                foreach (var share in read)
                {
                    var actions = new[]
                    {
                        IconButton("\uE8C8", "Copy network path", () => CopyText(share.Address)),
                        IconButton("\uE946", "Folder properties", () => ShowItemProperties(share.Path))
                    };
                    local.Children.Add(NetworkShareRow(share.Name, share.Address, "\uE8B7",
                        () => OpenAddress(share.Address), actions));
                }
                refresh.IsEnabled = true;
            });
        }

        void RenderLinks()
        {
            temporary.Children.Clear();
            var active = shares.Where(share => !share.Expired).ToArray();
            if (active.Length == 0) temporary.Children.Add(Text("No active sharing links.", 12, Muted));
            foreach (var share in active)
            {
                var stop = IconButton("\uE711", "Stop sharing", () =>
                {
                    share.Dispose();
                    shares.Remove(share);
                    RenderLinks();
                });
                temporary.Children.Add(NetworkShareRow(share.Name, share.Url, "\uE71B", () => CopyText(share.Url), [stop]));
            }
        }
    }

    Border NetworkShareRow(string title, string detail, string glyph, Action open, Button[] actions)
    {
        var row = Horizontal();
        var commands = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var action in actions) commands.Children.Add(action);
        Put(row, commands, Dock.Right);
        var icon = glyph == "\uE8B7" && !FollowsWindowsAppearance && !SystemParameters.HighContrast
            ? NavigationArtwork.Place(glyph, detail, 22, folder: true, drive: false) : NavigationGlyph(glyph, null);
        icon.Margin = new Thickness(0, 0, 8, 0);
        var caption = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        caption.Children.Add(Text(title, 12.5, Ink, FontWeights.SemiBold));
        caption.Children.Add(Text(detail, 11, Muted));
        var identity = Horizontal();
        Put(identity, icon);
        Put(identity, caption);
        var button = ButtonFor(identity, open, title);
        ApplyArtworkAccent(button, icon);
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        button.Padding = Box(5, 2);
        Put(row, button);
        var frame = PickerBand(row, "FylrPickerActionFill", new Thickness(1), Box(5, 3));
        frame.Margin = new Thickness(0, 4, 0, 1);
        frame.CornerRadius = new CornerRadius(7);
        return frame;
    }
}
