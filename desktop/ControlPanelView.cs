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
using System.Windows.Controls.Primitives;
using System.Windows.Input;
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
    const string CategoryView = "Category", LargeView = "Large icons", SmallView = "Small icons", DetailsView = "Details";
    const int OtherCategory = 99;
    static readonly string[] ViewModes = [CategoryView, LargeView, SmallView, DetailsView];
    static readonly string[] CategoryViewModes = [LargeView, SmallView, DetailsView];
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
    readonly Func<string, bool, int, ImageSource?>? resolveIcon;
    readonly Action<string, bool>? changeIcon;
    readonly Category? category;
    readonly TextBox search;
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

    public ControlPanelView(Action<string, bool> openApplet, string shellPath, string preferredView, Action<string> saveView,
        Action<string, bool> openCategory, Func<string, bool, int, ImageSource?>? resolveIcon = null,
        Action<string, bool>? changeIcon = null)
    {
        this.openApplet = openApplet;
        this.openCategory = openCategory;
        this.resolveIcon = resolveIcon;
        this.changeIcon = changeIcon;
        category = CategoryFor(shellPath);
        view = NormalizeView(preferredView);
        if (category != null && view == CategoryView) view = LargeView;
        Margin = new Thickness(18, 4, 18, 12);
        ControlPanelPresentation.ApplyResources(this);

        var heading = ControlPanelPresentation.Heading(category?.Label ?? "Control Panel",
            category is { } group ? CategoryArtwork(group.Id, 64) : AppletArtwork("ControlPanel", 64));
        DockPanel.SetDock(heading, Dock.Top);
        Children.Add(heading);
        var commands = new WrapPanel();
        if (category != null)
        {
            var all = new Button { Content = "All categories", Margin = new Thickness(0, 0, 12, 0) };
            all.Click += (_, _) =>
            {
                saveView(CategoryView);
                openCategory(RootPath, false);
            };
            commands.Children.Add(all);
        }
        var choices = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 0) };
        var picker = new ComboBox
        {
            MinWidth = 128, VerticalContentAlignment = VerticalAlignment.Center,
            ItemsSource = category == null ? ViewModes : CategoryViewModes, SelectedItem = view
        };
        AutomationProperties.SetName(picker, "View by");
        AutomationProperties.SetAutomationId(picker, "Fylr.ControlPanel.ViewBy");
        var viewLabel = new Label { Content = "View by", Target = picker, VerticalAlignment = VerticalAlignment.Center };
        viewLabel.SetResourceReference(Control.ForegroundProperty, "FylrPaletteLabel");
        choices.Children.Add(viewLabel);
        choices.Children.Add(picker);
        commands.Children.Add(choices);
        search = new TextBox { Width = 210, MinHeight = 34, Padding = new Thickness(9, 6, 9, 6) };
        AutomationProperties.SetName(search, "Search Control Panel");
        AutomationProperties.SetAutomationId(search, "Fylr.ControlPanel.Search");
        var query = new Grid { Children = { search } };
        var hint = ControlPanelPresentation.Label("Search Control Panel", 12, secondary: true);
        hint.Margin = new Thickness(10, 0, 0, 0);
        hint.IsHitTestVisible = false;
        query.Children.Add(hint);
        commands.Children.Add(query);
        var commandBar = ControlPanelPresentation.Card(commands, new Thickness(7));
        commandBar.Margin = new Thickness(0, 0, 0, 9);
        DockPanel.SetDock(commandBar, Dock.Top);
        Children.Add(commandBar);
        scroller.Focusable = false;
        AutomationProperties.SetName(scroller, category?.Label ?? "Control Panel items");
        Children.Add(scroller);
        RefreshContents();

        search.TextChanged += (_, _) =>
        {
            hint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            RenderView();
        };
        search.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape || search.Text.Length == 0) return;
            search.Clear();
            args.Handled = true;
        };
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedItem is not string selected || selected == view) return;
            view = selected;
            saveView(view);
            RenderView();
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
            scroller.Content = ControlPanelPresentation.Label("Windows has no available Control Panel items.", 13, secondary: true);
            return;
        }
        var query = search.Text.Trim();
        if (category == null && view == CategoryView && query.Length == 0)
        {
            scroller.Content = CategoryLanding();
            return;
        }
        var items = applets.Where(item => (category == null || item.CategoryIds.Contains(category.Id)) &&
            (query.Length == 0 || item.Label.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
             DescribeCategory(item).Contains(query, StringComparison.CurrentCultureIgnoreCase))).ToArray();
        if (items.Length == 0)
        {
            scroller.Content = ControlPanelPresentation.Label(query.Length == 0
                ? "This category has no installed Control Panel items."
                : "No Control Panel items match your search.", 13, secondary: true);
            return;
        }
        var mode = view == CategoryView ? DetailsView : view;
        var list = mode == DetailsView ? (Panel)new StackPanel() : Columns(mode == SmallView ? 166 : 184, 6);
        AutomationProperties.SetAutomationId(list, "Fylr.ControlPanel." + (mode == DetailsView ? "Details" : mode == SmallView ? "SmallIcons" : "LargeIcons"));
        foreach (var item in items) list.Children.Add(AppletButton(item, mode));
        scroller.Content = list;
    }

    static string DescribeCategory(Applet item) =>
        string.Join(", ", CategoryGroups.Where(group => item.CategoryIds.Contains(group.Id)).Select(group => group.Label));

    static UniformGrid Columns(double cardWidth, int maximum)
    {
        var grid = new UniformGrid { Columns = 1, VerticalAlignment = VerticalAlignment.Top };
        grid.SizeChanged += (_, args) =>
        {
            var columns = Math.Clamp((int)(args.NewSize.Width / cardWidth), 1, Math.Min(maximum, Math.Max(grid.Children.Count, 1)));
            if (columns != grid.Columns) grid.Columns = columns;
        };
        return grid;
    }

    FrameworkElement CategoryLanding()
    {
        var layout = Columns(312, 3);
        AutomationProperties.SetAutomationId(layout, "Fylr.ControlPanel.Categories");
        foreach (var group in CategoryGroups)
        {
            var items = applets.Where(item => item.CategoryIds.Contains(group.Id)).ToArray();
            if (group.Id == OtherCategory && items.Length == 0) continue;
            layout.Children.Add(CategorySection(group, items));
        }
        return layout;
    }

    FrameworkElement CategorySection(Category category, Applet[] items)
    {
        var section = new StackPanel();
        var categoryPath = CategoryPath(category.Id);
        var artwork = ControlPanelPresentation.Icon(CategoryArtwork(category.Id, 64), 33);
        var heading = NavigationButton(category.Label, artwork, "FylrControlPanelLink", newWindow => openCategory(categoryPath, newWindow),
            Customize(categoryPath, category: true), emphasis: true);
        AutomationProperties.SetAutomationId(heading, "Fylr.ControlPanel.Category." + category.Id.ToString(CultureInfo.InvariantCulture));
        section.Children.Add(heading);
        foreach (var task in category.Tasks)
        {
            var canonical = task.Applet.Contains('.') ? task.Applet : "Microsoft." + task.Applet;
            var applet = items.FirstOrDefault(item => item.Canonical.Equals(canonical, StringComparison.OrdinalIgnoreCase) ||
                (task.AlternateApplet != null && item.Canonical.Equals("Microsoft." + task.AlternateApplet, StringComparison.OrdinalIgnoreCase)));
            if (applet != null)
            {
                var link = NavigationButton(task.Label, ControlPanelPresentation.Icon(AppletArtwork(applet.Canonical, 32), 19),
                    "FylrControlPanelLink", newWindow => openApplet(applet.Canonical, newWindow), Customize(applet.Canonical));
                link.Margin = new Thickness(7, 1, 0, 0);
                AutomationProperties.SetAutomationId(link, applet.Canonical);
                section.Children.Add(link);
            }
        }
        var card = ControlPanelPresentation.Card(section, new Thickness(6));
        card.Margin = new Thickness(0, 0, 8, 8);
        return card;
    }

    Button AppletButton(Applet item, string mode)
    {
        var large = mode == LargeView;
        var artwork = ControlPanelPresentation.Icon(AppletArtwork(item.Canonical, large ? 96 : 32), large ? 37 : 22);
        var button = NavigationButton(item.Label, artwork, "FylrControlPanelTile", newWindow => openApplet(item.Canonical, newWindow),
            Customize(item.Canonical), large: large, detail: mode == DetailsView ? DescribeCategory(item) : null);
        button.Margin = mode == DetailsView ? new Thickness(0, 0, 1, 4) : new Thickness(0, 0, 7, 7);
        AutomationProperties.SetAutomationId(button, item.Canonical);
        return button;
    }

    Button NavigationButton(string label, Image artwork, string style, Action<bool> open, Action? customize,
        bool emphasis = false, bool large = false, string? detail = null)
    {
        var text = ControlPanelPresentation.Label(label, emphasis ? 15 : 12.5, emphasis || large);
        var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        if (large)
        {
            artwork.HorizontalAlignment = HorizontalAlignment.Left;
            artwork.Margin = new Thickness(0, 0, 0, 6);
            content.Children.Add(artwork);
            content.Children.Add(text);
        }
        else
        {
            artwork.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(artwork, Dock.Left);
            var row = new DockPanel();
            row.Children.Add(artwork);
            var captions = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { text } };
            if (detail is { Length: > 0 }) captions.Children.Add(ControlPanelPresentation.Label(detail, 11, secondary: true));
            row.Children.Add(captions);
            content.Children.Add(row);
        }
        var button = new Button
        {
            Style = (Style)Resources[style], Content = content, ToolTip = label
        };
        AutomationProperties.SetName(button, label);
        BindNavigation(button, open, customize);
        ControlPanelPresentation.Accent(button, artwork);
        return button;
    }

    static string CategoryPath(int id) => "shell:" + Categories + "\\" + id.ToString(CultureInfo.InvariantCulture);

    ImageSource CategoryArtwork(int id, int size) =>
        resolveIcon?.Invoke(CategoryPath(id), true, size) ?? ControlPanelCategoryArtwork.Create(id);

    ImageSource AppletArtwork(string canonical, int size) =>
        resolveIcon?.Invoke(canonical, false, size) ?? ControlPanelIcons.Create(canonical);

    Action? Customize(string key, bool category = false) => changeIcon == null
        ? null : () => { changeIcon(key, category); RenderView(); };

    static void BindNavigation(Button button, Action<bool> open, Action? customize)
    {
        button.Click += (_, _) => open(false);
        var newWindow = new MenuItem { Header = "Open in new window" };
        newWindow.Click += (_, _) => open(true);
        button.ContextMenu = new ContextMenu { Items = { newWindow } };
        if (customize == null) return;
        var change = new MenuItem { Header = "Change icon…" };
        change.Click += (_, _) => customize();
        button.ContextMenu.Items.Add(change);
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
