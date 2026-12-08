using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    const double PickerNavigationMinimum = 126;
    const double PickerNavigationCompact = 82;
    const double PickerNavigationDividerWidth = 8;
    const double PickerFilesMinimum = 240;

    sealed record PickerPlace(string Label, string Glyph, string? Path, string? Identity = null);

    sealed class PickerNavigationGrid : Grid
    {
        public double AvailableWidth { get; private set; } = double.NaN;
        public Action<double>? FitNavigation { get; set; }
        public Action<string?>? SelectLocation { get; set; }

        protected override Size MeasureOverride(Size constraint)
        {
            // A fixed ColumnDefinition can otherwise outgrow the available width before SizeChanged.
            if (double.IsFinite(constraint.Width) && constraint.Width != AvailableWidth)
            {
                AvailableWidth = constraint.Width;
                FitNavigation?.Invoke(AvailableWidth);
            }
            return base.MeasureOverride(constraint);
        }
    }

    PickerNavigationGrid BuildPickerNavigationPanel(Window dialog, FrameworkElement files, Action<string?> browse, CancellationToken cancellation)
    {
        var body = new PickerNavigationGrid { Margin = new Thickness(8, 8, 0, 0), ClipToBounds = true };
        var navigationColumn = new ColumnDefinition();
        var dividerColumn = new ColumnDefinition();
        body.ColumnDefinitions.Add(navigationColumn);
        body.ColumnDefinitions.Add(dividerColumn);
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = PickerFilesMinimum });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition());

        var display = PickerNavigationButton("Navigation panel display");
        AutomationProperties.SetAutomationId(display, "FylrPickerNavigationMode");
        var restore = PickerNavigationButton("Show navigation panel");
        AutomationProperties.SetAutomationId(restore, "FylrPickerShowNavigation");
        At(body, restore, 0, 2);

        var selectingLocation = false;
        var (full, compact) = BuildPickerPlaces(path => { if (!selectingLocation) browse(path); }, cancellation);
        body.SelectLocation = path =>
        {
            var location = path == null ? null : Path.TrimEndingDirectorySeparator(path);
            selectingLocation = true;
            try
            {
                foreach (var button in full.Children.OfType<Button>().Concat(compact.Children.OfType<Button>()))
                    NeonChrome.SetSelected(button, IsLocation(button.Tag));
                foreach (var tree in full.Children.OfType<TreeView>())
                {
                    var selected = tree.Items.OfType<TreeViewItem>().Select(FindCurrent).FirstOrDefault(node => node != null);
                    if (selected != null) selected.IsSelected = true;
                    else if (tree.SelectedItem is TreeViewItem item) item.IsSelected = false;
                }
            }
            finally { selectingLocation = false; }

            bool IsLocation(object? tag) => tag is string target && target != ThisPc
                ? string.Equals(Path.TrimEndingDirectorySeparator(target), location, StringComparison.OrdinalIgnoreCase)
                : location == null;
            TreeViewItem? FindCurrent(TreeViewItem node)
            {
                if (node.IsEnabled && node.Tag != null && IsLocation(node.Tag)) return node;
                return node.IsExpanded ? node.Items.OfType<TreeViewItem>().Select(FindCurrent).FirstOrDefault(child => child != null) : null;
            }
        };
        var links = new Grid();
        links.Children.Add(full);
        links.Children.Add(compact);
        var scroll = new ScrollViewer
        {
            Content = links, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        AutomationProperties.SetName(scroll, "Quick access, favourites, recent folders, and drives");
        AutomationProperties.SetAutomationId(scroll, "FylrPickerNavigation");
        EnableSidebarWheelScrolling(scroll);
        var navigation = Horizontal();
        navigation.Margin = new Thickness(2, 0, 4, 0);
        navigation.SetResourceReference(Panel.BackgroundProperty, "FylrSidebarSurface");
        Put(navigation, display, Dock.Top);
        Put(navigation, scroll);
        At(body, navigation, 1, 0);

        var divider = new GridSplitter
        {
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            Background = Clear, ShowsPreview = false, KeyboardIncrement = 16,
            Template = (ControlTemplate)FindResource("SidebarDivider"),
            ToolTip = "Drag to resize the navigation panel. Use Left and Right arrows when focused."
        };
        AutomationProperties.SetName(divider, "Resize navigation panel");
        AutomationProperties.SetHelpText(divider, "Use Left and Right arrows to change the panel width.");
        AutomationProperties.SetAutomationId(divider, "FylrPickerNavigationDivider");
        divider.DragCompleted += (_, args) => { if (!args.Canceled) SaveWidth(); };
        divider.KeyUp += (_, args) => { if (args.Key is Key.Left or Key.Right) SaveWidth(); };
        At(body, divider, 1, 1);
        At(body, files, 1, 2);

        var modes = Array.ConvertAll(NavigationPanelModes, mode =>
            CheckedMenu(mode, CurrentMode() == mode, () => ChangeMode(mode)));
        SetDropdown(display, modes);
        display.ContextMenu!.Opened += (_, _) =>
        {
            foreach (var item in modes) item.IsChecked = (string)item.Header == CurrentMode();
        };
        restore.Click += (_, _) => ChangeMode("Full");
        body.FitNavigation = ApplyMode;
        dialog.Activated += (_, _) => ApplyMode(AvailableWidth());
        ApplyMode(AvailableWidth());
        return body;

        string CurrentMode() => prefs.NavigationPanelMode is "Hidden" or "Icons only" ? prefs.NavigationPanelMode : "Full";

        double AvailableWidth() => double.IsFinite(body.AvailableWidth) ? body.AvailableWidth :
            double.IsFinite(dialog.Width) ? Math.Max(0, dialog.Width - body.Margin.Left - body.Margin.Right) : 780;

        void ApplyMode(double availableWidth)
        {
            var mode = CurrentMode();
            var hidden = mode == "Hidden";
            var iconsOnly = mode == "Icons only";
            var showDivider = !hidden && !iconsOnly;
            navigation.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
            restore.Visibility = hidden ? Visibility.Visible : Visibility.Collapsed;
            divider.Visibility = showDivider ? Visibility.Visible : Visibility.Collapsed;
            full.Visibility = iconsOnly ? Visibility.Collapsed : Visibility.Visible;
            compact.Visibility = iconsOnly ? Visibility.Visible : Visibility.Collapsed;
            dividerColumn.Width = new GridLength(showDivider ? PickerNavigationDividerWidth : 0);
            var maximum = Math.Max(0, availableWidth - dividerColumn.Width.Value - PickerFilesMinimum);
            navigationColumn.MinWidth = 0;
            navigationColumn.MaxWidth = hidden ? 0 : iconsOnly ? Math.Min(maximum, PickerNavigationCompact) : maximum;
            navigationColumn.MinWidth = showDivider ? Math.Min(PickerNavigationMinimum, maximum) : 0;
            var preferred = prefs.PickerSidebarWidth ?? prefs.SidebarWidth;
            navigationColumn.Width = new GridLength(showDivider
                ? Math.Clamp(double.IsFinite(preferred) ? preferred : 192, navigationColumn.MinWidth, maximum)
                : navigationColumn.MaxWidth);
        }

        void ChangeMode(string mode)
        {
            if (prefs.NavigationPanelMode == mode) return;
            prefs.NavigationPanelMode = mode;
            Save();
            if (browserSession != null) ApplyToBrowsers(window => window.RenderSidebar());
            ApplyMode(AvailableWidth());
            var focus = mode == "Hidden" ? restore : display;
            body.Dispatcher.BeginInvoke(() => focus.Focus(), DispatcherPriority.Input);
        }

        void SaveWidth()
        {
            if (divider.Visibility != Visibility.Visible || !navigationColumn.Width.IsAbsolute) return;
            var width = navigationColumn.Width.Value;
            if (width < PickerNavigationMinimum || width == prefs.PickerSidebarWidth) return;
            prefs.PickerSidebarWidth = width;
            Save();
        }
    }

    Button PickerNavigationButton(string label)
    {
        var button = SidebarButton(SidebarSymbol("\uE700", "@navigation-mode", 19), () => { }, label);
        button.Width = 34;
        button.Height = 30;
        button.Padding = new Thickness(0);
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.Margin = new Thickness(2, 0, 0, 5);
        button.ToolTip = label;
        return button;
    }

    (StackPanel Full, StackPanel Compact) BuildPickerPlaces(Action<string?> browse, CancellationToken cancellation)
    {
        var known = new PickerPlace[]
        {
            new("Home", "\uE80F", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
            new("Desktop", "\uE8FC", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
            new("Documents", "\uE8A5", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
            new("Downloads", "\uE896", Native.KnownFolder("374DE290-123F-4565-9164-39C4925E467B")),
            new("Pictures", "\uEB9F", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
            new("Music", "\uE8D6", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)),
            new("Videos", "\uE714", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos))
        }.Where(place => !string.IsNullOrEmpty(place.Path)).ToArray();
        var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var placeIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var standardPaths = known.Select(place => Path.TrimEndingDirectorySeparator(place.Path!)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var quickAccess = CustomPlaces(QuickAccessFolders.Where(path => !standardPaths.Contains(Path.TrimEndingDirectorySeparator(path))), "\uE8B7");
        var favourites = CustomPlaces(prefs.Favorites.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).Take(6), "\uE734");
        var recent = CustomPlaces(prefs.PathHistory.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).Take(6), "\uE823");
        var partitions = DriveInfo.GetDrives().Select(drive => new PickerPlace(
            LabelFor(drive.Name), SidebarDriveGlyph(drive), drive.Name, drive.Name.TrimEnd(Path.DirectorySeparatorChar))).ToArray();

        return (Layout(compact: false), Layout(compact: true));

        PickerPlace[] CustomPlaces(IEnumerable<string> paths, string glyph) => paths.Where(Directory.Exists)
            .Select(Path.TrimEndingDirectorySeparator).Distinct(StringComparer.OrdinalIgnoreCase).Select(path =>
            {
                var label = Path.GetFileName(path);
                if (string.IsNullOrEmpty(label)) label = path;
                if (!placeIds.TryGetValue(path, out var identity))
                    placeIds[path] = identity = SidebarIdentity(label, usedIds);
                return new PickerPlace(label, glyph, path, identity);
            }).ToArray();

        StackPanel Layout(bool compact)
        {
            var panel = new StackPanel();
            AutomationProperties.SetAutomationId(panel, compact ? "FylrPickerCompactPlaces" : "FylrPickerFullPlaces");
            Group("Quick access", known.Concat(quickAccess));
            if (compact) panel.Children.Add(PickerPlaceButton(new("This PC", "\uEDA2", null), browse, compact));
            else panel.Children.Add(BuildPickerFolderTree(true, browse, cancellation));
            if (favourites.Length > 0) Group("Favourites", favourites);
            if (recent.Length > 0) Group("Recent folders", recent);
            if (compact) Group("Drives", partitions);
            else
            {
                Heading("Drives");
                panel.Children.Add(BuildPickerFolderTree(false, browse, cancellation));
            }
            return panel;

            void Group(string title, IEnumerable<PickerPlace> entries)
            {
                Heading(title);
                foreach (var place in entries) panel.Children.Add(PickerPlaceButton(place, browse, compact));
            }

            void Heading(string title)
            {
                if (compact) return;
                var label = SidebarLabel(title, 10.5);
                label.SetResourceReference(TextBlock.ForegroundProperty, "FylrSideHeading");
                label.Margin = new Thickness(9, panel.Children.Count == 0 ? 2 : 12, 0, 5);
                panel.Children.Add(label);
            }
        }
    }

    Button PickerPlaceButton(PickerPlace place, Action<string?> browse, bool compact)
    {
        var destination = place.Path ?? ThisPc;
        var symbol = SidebarSymbol(place.Glyph, destination);
        symbol.Effect = null;
        Panel contents = compact ? new StackPanel() : Horizontal();
        symbol.HorizontalAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        symbol.Margin = compact ? new Thickness(0) : new Thickness(0, 0, 8, 0);
        if (!compact) DockPanel.SetDock(symbol, Dock.Left);
        contents.Children.Add(symbol);
        if (!compact || place.Identity != null)
        {
            var label = SidebarLabel(compact ? place.Identity! : place.Label, compact ? 10.5 : 12);
            label.HorizontalAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            if (compact) label.Margin = new Thickness(0, 2, 0, 0);
            contents.Children.Add(label);
        }
        var button = SidebarButton(contents, () => browse(place.Path), place.Label);
        ApplyArtworkAccent(button, symbol);
        button.HorizontalContentAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        button.ToolTip = place.Path == null ? place.Label : place.Label + Environment.NewLine + place.Path;
        button.Tag = place.Path;
        button.Margin = new Thickness(0, 0, 0, 2);
        button.Padding = Box(7, 4);
        button.MinHeight = compact && place.Identity != null ? 42 : 31;
        return button;
    }
}
