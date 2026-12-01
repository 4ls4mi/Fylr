using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Fylr;

sealed class ControlPanelView : DockPanel
{
    const string AllItems = "::{21EC2020-3AEA-1069-A2DD-08002B30309D}";
    const string Categories = "::{26EE0668-A00A-44D7-9371-BEB064C98683}";
    const string ThisPc = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
    const string NamespaceKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\ControlPanel\NameSpace";
    const string ClassKey = @"SOFTWARE\Classes\CLSID\";
    const string CategoryView = "Category", LargeView = "Large icons", SmallView = "Small icons";
    const int OtherCategory = 99;
    static readonly string[] ViewModes = [CategoryView, LargeView, SmallView];
    static readonly Category[] CategoryGroups =
    [
        new(5, "System and Security", [
            new("Security and maintenance", "ActionCenter", "SecurityAndMaintenance"),
            new("File History", "FileHistory"),
            new("Backup and Restore", "BackupAndRestore")]),
        new(3, "Network and Internet", [
            new("View network status", "NetworkAndSharingCenter"),
            new("Change adapter settings", "Fylr.NetworkConnections"),
            new("Change advanced sharing settings", "Fylr.AdvancedSharingSettings"),
            new("Media streaming options", "Fylr.MediaStreamingOptions")]),
        new(2, "Hardware and Sound", [new("View devices and printers", "DevicesAndPrinters")]),
        new(8, "Programs", [new("Uninstall a program", "ProgramsAndFeatures")]),
        new(9, "User Accounts", []),
        new(1, "Appearance and Personalization", []),
        new(6, "Clock and Region", [
            new("Change the time zone", "DateAndTime"),
            new("Change regional formats", "RegionAndLanguage", "Region")]),
        new(7, "Ease of Access", [new("Accessibility settings", "EaseOfAccessCenter")]),
        new(OtherCategory, "Other Control Panel items", [])
    ];

    readonly Action<string, bool> openApplet;
    readonly Action<string, bool> openCategory;
    readonly Category? category;
    readonly ScrollViewer scroller = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalContentAlignment = HorizontalAlignment.Stretch
    };
    IReadOnlyList<Applet> applets = [];
    string view;
    static List<Applet>? knownApplets;
    sealed record CategoryTask(string Label, string Applet, string? AlternateApplet = null);
    sealed record Category(int Id, string Label, CategoryTask[] Tasks);
    internal sealed record Applet(string Canonical, string Label, string ClassId)
    {
        public int[] CategoryIds { get; init; } = [];
    }

    public ControlPanelView(Action<string, bool> openApplet, string shellPath, string preferredView, Action<string> saveView, Action<string, bool> openCategory)
    {
        this.openApplet = openApplet;
        this.openCategory = openCategory;
        category = CategoryFor(shellPath);
        view = category != null ? CategoryView : NormalizeView(preferredView);
        Margin = new Thickness(24, 3, 21, 12);

        var commands = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(commands, Dock.Top);
        if (category != null)
        {
            var all = new Button { Content = "All categories", Padding = new Thickness(9, 4, 9, 4) };
            all.Click += (_, _) =>
            {
                saveView(CategoryView);
                openCategory(RootPath, false);
            };
            commands.Children.Add(all);
        }
        var choices = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(choices, Dock.Right);
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Fylr.Desktop;component/ControlPanelViewTheme.xaml")
        });
        var picker = new ComboBox
        {
            MinWidth = 142, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(9, 4, 25, 4),
            ItemsSource = ViewModes, SelectedItem = view, Style = (Style)Resources["FylrControlPanelViewPicker"]
        };
        AutomationProperties.SetName(picker, "View by");
        AutomationProperties.SetAutomationId(picker, "Fylr.ControlPanel.ViewBy");
        var viewLabel = new Label { Content = "View by", Target = picker, VerticalAlignment = VerticalAlignment.Center };
        viewLabel.SetResourceReference(Control.ForegroundProperty, "FylrPaletteLabel");
        choices.Children.Add(viewLabel);
        choices.Children.Add(picker);
        commands.Children.Add(choices);
        Children.Add(commands);
        scroller.Focusable = false;
        AutomationProperties.SetName(scroller, category?.Label ?? "Control Panel items");
        Children.Add(scroller);
        RefreshContents();

        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedItem is not string selected || selected == view) return;
            view = selected;
            saveView(view);
            if (category != null) openCategory(RootPath, false);
            else RenderView();
        };
    }

    static string RootPath => "shell:" + AllItems;

    static string NormalizeView(string? value) =>
        ViewModes.FirstOrDefault(mode => mode.Equals(value, StringComparison.OrdinalIgnoreCase)) ?? CategoryView;

    public static bool Handles(string parsingName)
    {
        var name = UnwrapParsingName(parsingName);
        if (name.Equals("ControlPanelFolder", StringComparison.OrdinalIgnoreCase) ||
            name.Equals(AllItems, StringComparison.OrdinalIgnoreCase) ||
            name.Equals(Categories, StringComparison.OrdinalIgnoreCase)) return true;
        return CategoryId(name).HasValue;
    }

    internal static string? CategoryLabel(string parsingName) => CategoryFor(parsingName)?.Label;

    internal static string? ParentPath(string parsingName) =>
        CategoryFor(parsingName) == null ? null : RootPath;

    static string UnwrapParsingName(string parsingName)
    {
        var name = parsingName.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) ? parsingName[6..] : parsingName;
        if (name.StartsWith(ThisPc + @"\::", StringComparison.OrdinalIgnoreCase)) return name[(ThisPc.Length + 1)..];
        return name.StartsWith(ThisPc + "::", StringComparison.OrdinalIgnoreCase) ? name[ThisPc.Length..] : name;
    }

    static int? CategoryId(string name)
    {
        if (!name.StartsWith(Categories + "\\", StringComparison.OrdinalIgnoreCase)) return null;
        var value = name.AsSpan(Categories.Length + 1);
        return value.Length is 1 or 2 && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
    }

    static Category? CategoryFor(string parsingName) =>
        CategoryId(UnwrapParsingName(parsingName)) is int id ? CategoryGroups.FirstOrDefault(group => group.Id == ModernCategory(id)) : null;

    static int ModernCategory(int id) => id switch { 4 => 2, 10 => 5, 11 => 0, _ => id };

    public bool RefreshContents()
    {
        try { applets = knownApplets = ReadApplets(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { }
        RenderView();
        return applets.Count > 0;
    }

    void RenderView()
    {
        scroller.ScrollToTop();
        if (applets.Count == 0)
        {
            scroller.Content = new TextBlock
            {
                Text = "Windows has no available Control Panel items.",
                Margin = new Thickness(8),
                TextWrapping = TextWrapping.Wrap
            };
            return;
        }
        if (category == null && view == CategoryView)
        {
            scroller.Content = CategoryLanding();
            return;
        }
        var items = category == null ? applets : applets.Where(item => item.CategoryIds.Contains(category.Id)).ToArray();
        if (items.Count == 0)
        {
            scroller.Content = new TextBlock { Text = "This category has no installed Control Panel items.", Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap };
            return;
        }
        var small = view == SmallView;
        var tiles = new AdaptiveTilePanel(small ? 172 : 221, small ? .24 : .32, 8);
        foreach (var item in items)
            tiles.Children.Add(AppletButton(item, small ? 22 : 42));
        scroller.Content = tiles;
    }

    FrameworkElement CategoryLanding()
    {
        var layout = new Grid
        {
            MaxWidth = 1050, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(14, 9, 14, 0)
        };
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        var groups = new List<(int Id, FrameworkElement Element)>();
        foreach (var group in CategoryGroups)
        {
            var items = applets.Where(item => item.CategoryIds.Contains(group.Id)).ToArray();
            if (group.Id == OtherCategory && items.Length == 0) continue;
            var element = CategorySection(group, items);
            groups.Add((group.Id, element));
            layout.Children.Add(element);
        }

        void ArrangeSections(bool twoColumns)
        {
            layout.ColumnDefinitions[1].Width = twoColumns ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            layout.RowDefinitions.Clear();
            var rowCount = twoColumns ? 4 + (groups.Count > 8 ? 1 : 0) : groups.Count;
            for (var row = 0; row < rowCount; row++) layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var index = 0; index < groups.Count; index++)
            {
                var (id, element) = groups[index];
                var column = twoColumns && index is >= 4 and < 8 ? 1 : 0;
                var row = twoColumns ? (id == OtherCategory ? 4 : index % 4) : index;
                Grid.SetRow(element, row);
                Grid.SetColumn(element, column);
                Grid.SetColumnSpan(element, twoColumns && id == OtherCategory ? 2 : 1);
                element.Margin = new Thickness(0, 0, twoColumns && column == 0 && id != OtherCategory ? 30 : 0, 27);
            }
        }

        var wide = false;
        ArrangeSections(wide);
        layout.SizeChanged += (_, args) =>
        {
            var nextWide = args.NewSize.Width >= 680;
            if (nextWide == wide) return;
            wide = nextWide;
            ArrangeSections(wide);
        };
        return layout;
    }

    FrameworkElement CategorySection(Category category, Applet[] items)
    {
        var row = new Grid { MinHeight = 65 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition());
        var categoryPath = "shell:" + Categories + "\\" + category.Id.ToString(CultureInfo.InvariantCulture);

        var illustration = new Image
        {
            Width = 62, Height = 62,
            IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
        };
        if (category.Id == OtherCategory) illustration.Source = ControlPanelIcons.Create("ControlPanel");
        else illustration.SetResourceReference(Image.SourceProperty, $"FylrCategory{category.Id}Icon");
        Grid.SetRowSpan(illustration, 2);
        row.Children.Add(illustration);

        var heading = CategoryButton(category.Label, "FylrControlPanelCategoryHeading",
            category.Id == OtherCategory ? "FylrPaletteTitle" : $"FylrCategory{category.Id}Title", newWindow => openCategory(categoryPath, newWindow));
        heading.Margin = new Thickness(0, 1, 0, 0);
        AutomationProperties.SetAutomationId(heading, "Fylr.ControlPanel.Category." + category.Id.ToString(CultureInfo.InvariantCulture));
        Grid.SetColumn(heading, 1);
        row.Children.Add(heading);
        VividMotion.DecorateIcon(heading, illustration);

        var links = new StackPanel { Margin = new Thickness(0, 1, 0, 1) };
        Grid.SetColumn(links, 1);
        Grid.SetRow(links, 1);
        foreach (var task in category.Tasks)
        {
            var canonical = task.Applet.Contains('.') ? task.Applet : "Microsoft." + task.Applet;
            var applet = items.FirstOrDefault(item => item.Canonical.Equals(canonical, StringComparison.OrdinalIgnoreCase) ||
                (task.AlternateApplet != null && item.Canonical.Equals("Microsoft." + task.AlternateApplet, StringComparison.OrdinalIgnoreCase)));
            if (applet != null)
            {
                var link = CategoryButton(task.Label, "FylrControlPanelCategoryTask",
                    $"FylrCategory{category.Id}Link", newWindow => openApplet(applet.Canonical, newWindow));
                AutomationProperties.SetAutomationId(link, applet.Canonical);
                links.Children.Add(link);
            }
        }
        if (links.Children.Count != 0) row.Children.Add(links);
        return row;
    }

    Button CategoryButton(string label, string style, string foreground, Action<bool> open)
    {
        var button = new Button { Content = label, Style = (Style)Resources[style] };
        button.SetResourceReference(Control.ForegroundProperty, foreground);
        AutomationProperties.SetName(button, label);
        BindNavigation(button, open);
        return button;
    }

    Button AppletButton(Applet item, double iconSize)
    {
        var button = TileButton(item.Label, item.Canonical, iconSize, newWindow => openApplet(item.Canonical, newWindow));
        button.Style = (Style)Resources["FylrControlPanelApplet"];
        AutomationProperties.SetAutomationId(button, item.Canonical);
        return button;
    }

    static Button TileButton(string label, string artwork, double iconSize, Action<bool> open)
    {
        var icon = new Image
        {
            Width = iconSize, Height = iconSize, Margin = new Thickness(0, 0, 9, 0),
            VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
            Source = ControlPanelIcons.Create(artwork)
        };
        DockPanel.SetDock(icon, Dock.Left);
        var content = new DockPanel();
        content.Children.Add(icon);
        content.Children.Add(new TextBlock
        {
            Text = label, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        });
        var button = new Button
        {
            Content = content,
            Padding = new Thickness(9, 5, 8, 5),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            ToolTip = label
        };
        AutomationProperties.SetName(button, label);
        BindNavigation(button, open);
        VividMotion.DecorateIcon(button, icon);
        return button;
    }

    static void BindNavigation(Button button, Action<bool> open)
    {
        button.Click += (_, _) => open(false);
        var newWindow = new MenuItem { Header = "Open in new window" };
        newWindow.Click += (_, _) => open(true);
        button.ContextMenu = new ContextMenu { Items = { newWindow } };
    }

    internal static Applet? FindApplet(string id)
    {
        try
        {
            return (knownApplets ??= ReadApplets()).FirstOrDefault(item => string.Equals(item.Canonical, id, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(item.ClassId, id, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { return null; }
    }

    static List<Applet> ReadApplets()
    {
        var items = new List<Applet>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var index = Registry.LocalMachine.OpenSubKey(NamespaceKey);
        if (index != null) foreach (var key in index.GetSubKeyNames())
        {
            if (!Guid.TryParseExact(key, "B", out _)) continue;
            using var applet = Registry.LocalMachine.OpenSubKey(ClassKey + key);
            if (applet?.GetValue("System.ApplicationName") is not string canonical ||
                !IsCanonicalName(canonical) || !names.Add(canonical)) continue;
            var display = applet.GetValue("LocalizedString") as string;
            var label = LocalizedName(display) ?? applet.GetValue("") as string ?? canonical;
            if (string.IsNullOrWhiteSpace(label)) continue;
            items.Add(new Applet(canonical, label.Trim(), key)
            {
                CategoryIds = AppletCategories(applet.GetValue("System.ControlPanel.Category"), canonical)
            });
        }
        AddInternalApplet(items, names, "Fylr.TaskManager", "Task Manager", [5]);
        AddInternalApplet(items, names, "Fylr.NetworkConnections", "Change adapter settings", [3]);
        AddInternalApplet(items, names, "Fylr.AdvancedSharingSettings", "Change advanced sharing settings", [3]);
        AddInternalApplet(items, names, "Fylr.MediaStreamingOptions", "Media streaming options", [3]);
        if (!names.Contains("Microsoft.InternetOptions"))
            AddInternalApplet(items, names, "Fylr.InternetOptions", "Internet Options", [3]);
        if (!names.Contains("Microsoft.WindowsDefenderFirewall") && !names.Contains("Microsoft.WindowsFirewall"))
            AddInternalApplet(items, names, "Fylr.WindowsDefenderFirewall", "Windows Defender Firewall", [5]);
        if (!names.Contains("Microsoft.PowerOptions"))
            AddInternalApplet(items, names, "Fylr.PowerOptions", "Power Options", [2]);
        return items.OrderBy(item => item.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    static void AddInternalApplet(List<Applet> items, HashSet<string> names, string canonical, string label, int[] categories)
    {
        if (!names.Add(canonical)) return;
        items.Add(new Applet(canonical, label, canonical) { CategoryIds = categories });
    }

    static int[] AppletCategories(object? registration, string canonical)
    {
        IEnumerable<string> values = registration switch
        {
            int category => [category.ToString(CultureInfo.InvariantCulture)],
            string text => text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
            string[] multi => multi.SelectMany(value => value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)),
            _ => []
        };
        var categories = values
            .Select(value => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? ModernCategory(id) : 0)
            .Where(id => id != OtherCategory && CategoryGroups.Any(group => group.Id == id))
            .Distinct()
            .ToArray();
        if (categories.Length > 0) return categories;

        return canonical.ToUpperInvariant() switch
        {
            "MICROSOFT.DEVICEMANAGER" or "MICROSOFT.PHONEANDMODEM" or "MICROSOFT.MOUSE" or "MICROSOFT.KEYBOARD" or "MICROSOFT.COLORMANAGEMENT" => [2],
            "MICROSOFT.REMOTEAPPANDDESKTOPCONNECTIONS" or "MICROSOFT.SYNCCENTER" => [3],
            "MICROSOFT.INDEXINGOPTIONS" or "MICROSOFT.RECOVERY" or "MICROSOFT.TROUBLESHOOTING" => [5],
            "MICROSOFT.TEXTTOSPEECH" => [7],
            _ => [OtherCategory]
        };
    }

    static bool IsCanonicalName(string value) => value.Length is > 2 and <= 160 && char.IsAsciiLetter(value[0]) &&
        value.Contains('.') && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-');

    static string? LocalizedName(string? indirectName)
    {
        if (string.IsNullOrWhiteSpace(indirectName)) return null;
        if (indirectName[0] != '@') return indirectName;
        var resolved = new StringBuilder(512);
        return SHLoadIndirectString(Environment.ExpandEnvironmentVariables(indirectName), resolved,
            (uint)resolved.Capacity, IntPtr.Zero) >= 0 && resolved.Length != 0 ? resolved.ToString() : null;
    }

    internal static bool OpenControlPanel(string canonical)
    {
        if (!IsCanonicalName(canonical)) return false;
        try
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "control.exe")) { UseShellExecute = false };
            start.ArgumentList.Add("/name");
            start.ArgumentList.Add(canonical);
            using var panel = Process.Start(start);
            return panel != null;
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException) { return false; }
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SHLoadIndirectString(string source, StringBuilder output, uint size, IntPtr reserved);
}
