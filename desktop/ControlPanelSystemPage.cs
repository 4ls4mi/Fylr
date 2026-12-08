using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Fylr;

sealed partial class FylrWindow
{
    FrameworkElement? BuildSystemApplet(string canonical) => canonical.ToUpperInvariant() switch
    {
        "MICROSOFT.SYSTEM" => Compose(BuildSystemInformation(), BuildSystemOptionsSection()),
        "MICROSOFT.DATEANDTIME" => Compose(BuildDateAndTime(), BuildDateTimeOptionsSection()),
        "MICROSOFT.REGIONANDLANGUAGE" or "MICROSOFT.REGION" => Compose(BuildRegionInformation(), BuildRegionFormatsSection()),
        "MICROSOFT.NETWORKANDSHARINGCENTER" => Compose(BuildNetworkSharingCenter(), BuildNetworkProfileSection()),
        "MICROSOFT.FONTS" => Compose(BuildInstalledFonts(), BuildFontInstallSection()),
        _ => null
    };

    static Grid AppletFacts(params (string Label, string? Value)[] details)
    {
        var facts = new Grid();
        facts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        facts.ColumnDefinitions.Add(new ColumnDefinition());
        foreach (var (label, value) in details)
        {
            var row = facts.RowDefinitions.Count;
            facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var description = Text(label, 13, Muted);
            description.Margin = new Thickness(0, 5, 15, 5);
            description.VerticalAlignment = VerticalAlignment.Top;
            description.TextWrapping = TextWrapping.Wrap;
            At(facts, description, row, 0);
            var content = Text(string.IsNullOrWhiteSpace(value) ? "Unavailable" : value, 13, Ink);
            content.Margin = Box(0, 5);
            content.TextWrapping = TextWrapping.Wrap;
            At(facts, content, row, 1);
        }
        return facts;
    }

    Border AppletSection(string title, FrameworkElement body)
    {
        var section = new StackPanel();
        var heading = Text(title, 14, Ink, FontWeights.SemiBold);
        heading.Margin = new Thickness(0, 0, 0, 7);
        heading.TextWrapping = TextWrapping.Wrap;
        section.Children.Add(heading);
        section.Children.Add(body);
        var card = ControlPanelPresentation.Card(section, new Thickness(11));
        card.Margin = new Thickness(0, 0, 0, 8);
        return card;
    }

    FrameworkElement BuildSystemInformation()
    {
        const string windowsKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        var edition = LocalMachineAppletValue(windowsKey, "EditionID") as string;
        var version = LocalMachineAppletValue(windowsKey, "DisplayVersion") as string;
        var revision = LocalMachineAppletValue(windowsKey, "UBR") as int?;
        var build = Environment.OSVersion.Version.Build.ToString(CultureInfo.InvariantCulture);
        if (revision is >= 0) build += "." + revision.Value.ToString(CultureInfo.InvariantCulture);
        var processor = LocalMachineAppletValue(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString") as string;
        var ram = GetPhysicallyInstalledSystemMemory(out var memoryKiB) && memoryKiB <= (ulong)(long.MaxValue / 1024)
            ? SizeText((long)memoryKiB * 1024) : null;

        var sections = new StackPanel();
        sections.Children.Add(AppletSection("Device specifications", AppletFacts(
            ("Device name", Environment.MachineName),
            ("Processor", processor?.Trim()),
            ("Logical processors available to Fylr", Environment.ProcessorCount.ToString("N0")),
            ("Installed RAM", ram),
            ("Architecture", RuntimeInformation.OSArchitecture.ToString()))));
        sections.Children.Add(AppletSection("Windows specifications", AppletFacts(
            ("Edition", edition),
            ("Release", version),
            ("OS build", build))));
        return sections;
    }

    static object? LocalMachineAppletValue(string path, string name)
    {
        try
        {
            using var registry = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,
                Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32);
            using var key = registry.OpenSubKey(path);
            return key?.GetValue(name);
        }
        catch (Exception error) when (error is SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    FrameworkElement BuildDateAndTime()
    {
        var display = new StackPanel();
        var clock = Text("", 28, Ink, FontWeights.SemiBold);
        var date = Text("", 14, Muted);
        var zoneDetails = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        date.TextWrapping = TextWrapping.Wrap;
        display.Children.Add(clock);
        display.Children.Add(date);
        display.Children.Add(zoneDetails);

        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        TimeZoneInfo? displayedZone = null;
        TimeSpan? displayedOffset = null;
        void RefreshClock()
        {
            var current = DateTimeOffset.Now;
            clock.Text = current.ToString("T");
            date.Text = current.ToString("D");
            var zone = TimeZoneInfo.Local;
            if (ReferenceEquals(zone, displayedZone) && current.Offset == displayedOffset) return;
            displayedZone = zone;
            displayedOffset = current.Offset;
            zoneDetails.Children.Clear();
            zoneDetails.Children.Add(AppletFacts(
                ("Time zone", zone.DisplayName),
                ("Current UTC offset", current.ToString("zzz", CultureInfo.InvariantCulture)),
                ("Daylight saving time", zone.IsDaylightSavingTime(current) ? "In effect" : "Inactive")));
        }
        display.Loaded += (_, _) =>
        {
            TimeZoneInfo.ClearCachedData();
            RefreshClock();
            timer.Start();
        };
        display.Unloaded += (_, _) => timer.Stop();
        timer.Tick += (_, _) => RefreshClock();
        RefreshClock();
        var settings = new StackPanel();
        settings.Children.Add(AppletSection("Local time", display));
        var zones = new ComboBox
        {
            ItemsSource = TimeZoneInfo.GetSystemTimeZones(), DisplayMemberPath = nameof(TimeZoneInfo.DisplayName),
            SelectedValuePath = nameof(TimeZoneInfo.Id), SelectedValue = TimeZoneInfo.Local.Id, MaxWidth = 560,
            HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 8)
        };
        AutomationProperties.SetName(zones, "Windows time zone");
        var zoneControls = new StackPanel();
        zoneControls.Children.Add(zones);
        var changing = false;
        var applyZone = ManagementButton("Apply time zone");
        applyZone.HorizontalAlignment = HorizontalAlignment.Left;
        zoneControls.Children.Add(applyZone);
        zones.SelectionChanged += (_, _) => UpdateZoneButton();
        UpdateZoneButton();
        applyZone.Click += async (_, _) =>
        {
            if (zones.SelectedItem is not TimeZoneInfo zone || changing) return;
            changing = true;
            UpdateZoneButton();
            try
            {
                var exit = await WindowsManagementQuery.RunApprovedTool("tzutil.exe", ["/s", zone.Id]);
                if (exit == 0) { TimeZoneInfo.ClearCachedData(); RefreshClock(); }
                Notify(WindowsManagementResult(exit, "Windows time zone updated."));
            }
            catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error)) { Notify(ManagementOperationFailure(error)); }
            finally { changing = false; UpdateZoneButton(); }
        };
        settings.Children.Add(AppletSection("Windows time zone", zoneControls));
        return settings;

        void UpdateZoneButton() => applyZone.IsEnabled = !changing && zones.SelectedValue is string id && id != TimeZoneInfo.Local.Id;
    }

    FrameworkElement BuildRegionInformation()
    {
        var culture = CultureInfo.CurrentCulture;
        var language = CultureInfo.CurrentUICulture;
        var region = RegionInfo.CurrentRegion;
        var now = DateTime.Now;
        var sections = new StackPanel();
        sections.Children.Add(AppletSection("Region and language", AppletFacts(
            ("Country or region", region.DisplayName),
            ("Regional format", culture.DisplayName),
            ("Display language", language.DisplayName),
            ("Measurement system", region.IsMetric ? "Metric" : "Non-metric"))));
        sections.Children.Add(AppletSection("Format examples", AppletFacts(
            ("Short date", now.ToString("d", culture)),
            ("Long date", now.ToString("D", culture)),
            ("Short time", now.ToString("t", culture)),
            ("Long time", now.ToString("T", culture)),
            ("First day of the week", culture.DateTimeFormat.GetDayName(culture.DateTimeFormat.FirstDayOfWeek)),
            ("Number", 12345.67M.ToString("N", culture)),
            ("Currency", 12345.67M.ToString("C", culture)))));
        var formats = new ComboBox
        {
            ItemsSource = CultureInfo.GetCultures(CultureTypes.SpecificCultures).Where(candidate =>
                candidate.Name.Length > 0 && candidate.Name.All(character => char.IsAsciiLetterOrDigit(character) || character == '-'))
                .OrderBy(candidate => candidate.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToArray(),
            DisplayMemberPath = nameof(CultureInfo.DisplayName),
            SelectedValuePath = nameof(CultureInfo.Name), SelectedValue = culture.Name, IsTextSearchEnabled = true,
            MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 8)
        };
        AutomationProperties.SetName(formats, "Windows regional format");
        var formatControls = new StackPanel();
        formatControls.Children.Add(formats);
        var apply = ManagementButton("Apply regional format");
        apply.HorizontalAlignment = HorizontalAlignment.Left;
        formatControls.Children.Add(apply);
        var preview = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        formatControls.Children.Add(preview);
        var working = false;
        void PreviewFormat()
        {
            var selected = formats.SelectedItem as CultureInfo;
            apply.IsEnabled = !working && selected != null && selected.Name != CultureInfo.CurrentCulture.Name;
            preview.Content = selected == null ? null : AppletFacts(
                ("Short date", now.ToString("d", selected)),
                ("Time", now.ToString("t", selected)),
                ("Number", 12345.67M.ToString("N", selected)));
        }
        formats.SelectionChanged += (_, _) => PreviewFormat();
        PreviewFormat();
        apply.Click += async (_, _) =>
        {
            if (working || formats.SelectedItem is not CultureInfo selected) return;
            working = true;
            PreviewFormat();
            try
            {
                var exit = await SetWindowsRegionalFormat(selected.Name);
                if (exit == 0)
                {
                    CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(selected.Name);
                    Notify("Windows regional format updated.");
                }
                else Notify("Windows did not change the regional format.");
            }
            catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error)) { Notify(ManagementOperationFailure(error)); }
            finally { working = false; PreviewFormat(); }
        };
        sections.Children.Add(AppletSection("Change regional format", formatControls));
        return sections;
    }

    static async Task<int> SetWindowsRegionalFormat(string culture)
    {
        if (culture.Length is not (> 0 and <= 100) || !culture.All(character => char.IsAsciiLetterOrDigit(character) || character == '-'))
            return 2;
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        { UseShellExecute = false, CreateNoWindow = true };
        start.Environment["PSModulePath"] = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\Modules");
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command",
            $"$ErrorActionPreference = 'Stop'; International\\Set-Culture -CultureInfo '{culture}'" })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("Windows PowerShell did not start.");
        await process.WaitForExitAsync().ConfigureAwait(false);
        return process.ExitCode;
    }

    FrameworkElement BuildNetworkInformation()
    {
        var body = new StackPanel();
        var adapters = new StackPanel();
        var refresh = ButtonFor("Refresh adapters", ShowAdapters);
        refresh.HorizontalAlignment = HorizontalAlignment.Left;
        refresh.Margin = new Thickness(0, 0, 0, 9);
        body.Children.Add(refresh);
        body.Children.Add(adapters);

        void ShowAdapters()
        {
            adapters.Children.Clear();
            NetworkInterface[] interfaces;
            try { interfaces = NetworkInterface.GetAllNetworkInterfaces(); }
            catch (NetworkInformationException)
            {
                adapters.Children.Add(Text("Windows could not enumerate network adapters.", 13, Muted));
                return;
            }

            foreach (var adapter in interfaces
                .Where(adapter => adapter.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .OrderByDescending(adapter => adapter.OperationalStatus == OperationalStatus.Up)
                .ThenBy(adapter => adapter.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var properties = new List<(string, string?)>
                {
                    ("Adapter", adapter.Description),
                    ("Status", AdapterStatus(adapter.OperationalStatus))
                };
                if (adapter.OperationalStatus == OperationalStatus.Up)
                {
                    var speed = adapter.Speed;
                    if (speed > 0)
                        properties.Add(("Link speed", speed >= 1_000_000_000 ? $"{speed / 1_000_000_000d:0.##} Gbit/s" : $"{speed / 1_000_000d:0.##} Mbit/s"));
                    try
                    {
                        var ip = adapter.GetIPProperties();
                        var addresses = ip.UnicastAddresses.Select(address => address.Address.ToString()).ToArray();
                        if (addresses.Length > 0) properties.Add(("IP addresses", string.Join(", ", addresses)));
                        if (!string.IsNullOrWhiteSpace(ip.DnsSuffix)) properties.Add(("DNS suffix", ip.DnsSuffix));
                    }
                    catch (NetworkInformationException) { }
                }
                adapters.Children.Add(AppletSection(adapter.Name, AppletFacts(properties.ToArray())));
            }
            if (adapters.Children.Count == 0) adapters.Children.Add(Text("No network adapters found.", 13, Muted));
        }

        ShowAdapters();
        return body;
    }

    static string AdapterStatus(OperationalStatus status) => status switch
    {
        OperationalStatus.Up => "Up",
        OperationalStatus.Down => "Down",
        OperationalStatus.Testing => "Testing",
        OperationalStatus.Dormant => "Dormant",
        OperationalStatus.NotPresent => "Missing",
        OperationalStatus.LowerLayerDown => "Underlying connection down",
        _ => "Unknown"
    };

    FrameworkElement BuildInstalledFonts()
    {
        var families = Fonts.SystemFontFamilies
            .DistinctBy(font => font.Source, StringComparer.OrdinalIgnoreCase)
            .OrderBy(font => font.Source, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
        var sample = PickerField("Font preview", "The quick brown fox jumps over the lazy dog.\n0123456789");
        sample.AcceptsReturn = true;
        sample.TextWrapping = TextWrapping.Wrap;
        sample.FontSize = 23;
        sample.Height = 93;
        sample.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        var preview = AppletSection("Type to preview the selected font", sample);
        return BuildAppletList("Search fonts", "Installed font families", families, nameof(FontFamily.Source),
            (font, query) => font.Source.Contains(query, StringComparison.CurrentCultureIgnoreCase), preview,
            font =>
            {
                sample.FontFamily = font ?? RegularFont;
                sample.IsEnabled = font != null;
            });
    }

    FrameworkElement BuildAppletList<T>(string searchLabel, string listLabel, T[] items, string displayProperty,
        Func<T, string, bool> matches, FrameworkElement details, Action<T?> selectionChanged) where T : class
    {
        var layout = new StackPanel();
        var search = PickerField(searchLabel);
        search.Margin = new Thickness(0, 0, 0, 7);
        layout.Children.Add(new Label { Content = searchLabel, Target = search, Foreground = Muted, Padding = Box(0, 3) });
        layout.Children.Add(search);
        var list = new ListBox
        {
            DisplayMemberPath = displayProperty, Background = CardSurface, BorderBrush = Edge,
            Foreground = Ink, FontSize = 14, Padding = new Thickness(5),
            Height = 210, Margin = new Thickness(0, 0, 0, 9), ItemContainerStyle = FontChoiceStyle()
        };
        AutomationProperties.SetName(list, listLabel);
        layout.Children.Add(list);
        var noResults = Text("No matching entries.", 13, Muted);
        noResults.Margin = new Thickness(0, 0, 0, 9);
        layout.Children.Add(noResults);
        layout.Children.Add(details);

        void Filter()
        {
            var previous = list.SelectedItem as T;
            var query = search.Text.Trim();
            var results = query.Length == 0 ? items : items.Where(item => matches(item, query)).ToArray();
            list.ItemsSource = results;
            list.SelectedItem = previous != null && results.Contains(previous) ? previous : results.FirstOrDefault();
            list.Visibility = results.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            noResults.Visibility = results.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        list.SelectionChanged += (_, _) => selectionChanged(list.SelectedItem as T);
        search.TextChanged += (_, _) => Filter();
        selectionChanged(null);
        Filter();
        return layout;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetPhysicallyInstalledSystemMemory(out ulong totalMemoryInKilobytes);
}
