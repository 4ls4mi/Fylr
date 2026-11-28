using System;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

namespace Fylr;

sealed partial class FylrWindow
{
    sealed record WindowsFeature(string Name, string Caption, string Description, string State)
    {
        public string DisplayName => string.IsNullOrWhiteSpace(Caption) ? Name : Caption;
        public string Status => State switch
        {
            "DisabledWithPayloadRemoved" or "Removed" or "Absent" => "Disabled · Windows files required",
            "EnablePending" => "Turning on · Restart required",
            "DisablePending" => "Turning off · Restart required",
            "" or "Unknown" => "Unknown",
            _ => State
        };

        public bool CanEnable => State is "Disabled" or "DisabledWithPayloadRemoved" or "Removed" or "Absent";
        public bool CanDisable => State == "Enabled";
    }

    sealed record InstalledWindowsUpdate(string Id, string Title, string Date)
    {
        public DateTime? DateValue => DateTime.TryParseExact(Date, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date) || DateTime.TryParse(Date, CultureInfo.CurrentCulture, DateTimeStyles.None, out date) ? date : null;
        public string Installed => DateValue?.ToString("d") ?? Date;
    }

    FrameworkElement BuildWindowsFeaturesApplet()
    {
        var layout = new DockPanel();
        var tools = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(tools, Dock.Top);
        layout.Children.Add(tools);
        var search = PickerField("Search Windows features");
        var list = ManagementTable("Windows features",
            ("Feature", nameof(WindowsFeature.DisplayName), 270), ("Status", nameof(WindowsFeature.Status), 245),
            ("Windows feature ID", nameof(WindowsFeature.Name), 320));
        var status = ManagementStatus();
        var details = ManagementStatus();
        var actions = new WrapPanel { Margin = new Thickness(0, 6, 0, 4) };
        var regular = ManagementButton("Refresh");
        var administrator = ManagementButton("Read with administrator approval");
        var enable = ManagementButton("Turn on");
        var disable = ManagementButton("Turn off");
        actions.Children.Add(regular);
        actions.Children.Add(administrator);
        actions.Children.Add(enable);
        actions.Children.Add(disable);
        tools.Children.Add(search);
        tools.Children.Add(actions);
        tools.Children.Add(status);
        tools.Children.Add(details);
        layout.Children.Add(list);
        WindowsFeature[] rows = [];
        var loaded = false;
        var busy = false;
        var request = new CancellationTokenSource();
        regular.Click += (_, _) => _ = Reload(false);
        administrator.Click += (_, _) => _ = Reload(true);
        enable.Click += (_, _) => _ = SetState(true);
        disable.Click += (_, _) => _ = SetState(false);
        layout.Loaded += (_, _) =>
        {
            if (request.IsCancellationRequested) { request.Dispose(); request = new(); }
            if (!loaded) _ = Reload(false);
        };
        layout.Unloaded += (_, _) => request.Cancel();
        search.TextChanged += (_, _) => Filter();
        list.SelectionChanged += (_, _) => UpdateButtons();
        UpdateButtons();
        return layout;

        void Filter()
        {
            var prior = (list.SelectedItem as WindowsFeature)?.Name;
            var text = search.Text.Trim();
            var matches = rows.Where(row => MatchesManagementSearch(text, row.DisplayName, row.Name, row.Status)).ToArray();
            list.ItemsSource = matches;
            list.SelectedItem = matches.FirstOrDefault(row => row.Name == prior);
            UpdateButtons();
        }

        void UpdateButtons()
        {
            var selected = list.SelectedItem as WindowsFeature;
            regular.IsEnabled = administrator.IsEnabled = !busy;
            enable.IsEnabled = !busy && selected?.CanEnable == true && ValidFeatureName(selected.Name);
            disable.IsEnabled = !busy && selected?.CanDisable == true && ValidFeatureName(selected.Name);
            details.Text = selected?.Description ?? "";
        }

        async Task Reload(bool elevated, string? result = null)
        {
            if (busy) return;
            busy = true;
            UpdateButtons();
            status.Text = "Reading Windows features…";
            var lifecycle = request;
            using var token = CancellationTokenSource.CreateLinkedTokenSource(lifecycle.Token);
            token.CancelAfter(TimeSpan.FromMinutes(2));
            try
            {
                var found = (await WindowsManagementQuery.Read<WindowsFeature>(WindowsManagementInventory.Features, elevated, token.Token))
                    .Where(row => !string.IsNullOrWhiteSpace(row.Name))
                    .OrderBy(row => row.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToArray();
                if (lifecycle.IsCancellationRequested) return;
                rows = found;
                loaded = true;
                Filter();
                status.Text = result ?? $"{rows.Length:N0} Windows features";
            }
            catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error))
            {
                if (!lifecycle.IsCancellationRequested)
                    status.Text = ManagementReadFailure(error, elevated, result);
            }
            finally
            {
                busy = false;
                UpdateButtons();
                if (!loaded && !ReferenceEquals(request, lifecycle) && layout.IsLoaded) _ = Reload(false);
            }
        }

        async Task SetState(bool enabled)
        {
            if (busy || list.SelectedItem is not WindowsFeature feature || !ValidFeatureName(feature.Name) ||
                (enabled ? !feature.CanEnable : !feature.CanDisable)) return;
            var change = enabled ? "Turn on" : "Turn off";
            var consequence = enabled ? "Windows may also enable required features." : "Windows may also disable dependent features.";
            if (!ConfirmWindowsChange("Fylr.WindowsFeatures", "Windows Features", feature.DisplayName, consequence, change)) return;
            busy = true;
            UpdateButtons();
            status.Text = $"{change} pending…";
            string? result = null;
            try
            {
                var arguments = enabled ? new[] { "/Online", "/Enable-Feature", $"/FeatureName:{feature.Name}", "/All", "/NoRestart" } :
                    new[] { "/Online", "/Disable-Feature", $"/FeatureName:{feature.Name}", "/NoRestart" };
                var exit = await WindowsManagementQuery.RunApprovedTool("dism.exe", arguments);
                result = WindowsManagementResult(exit, "Windows applied the feature change.");
            }
            catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error))
            {
                status.Text = ManagementOperationFailure(error);
            }
            finally { busy = false; UpdateButtons(); }
            if (result != null && !request.IsCancellationRequested) await Reload(false, result);
        }
    }

    FrameworkElement BuildInstalledUpdatesApplet()
    {
        var layout = new DockPanel();
        var top = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(top, Dock.Top);
        layout.Children.Add(top);
        var search = PickerField("Search installed Windows updates");
        top.Children.Add(search);
        var controls = new WrapPanel { Margin = new Thickness(0, 6, 0, 4) };
        var refresh = ManagementButton("Refresh");
        var admin = ManagementButton("Read with administrator approval");
        controls.Children.Add(refresh);
        controls.Children.Add(admin);
        top.Children.Add(controls);
        var status = ManagementStatus();
        top.Children.Add(status);
        var list = ManagementTable("Installed Windows updates",
            ("Update", nameof(InstalledWindowsUpdate.Id), 180), ("Description", nameof(InstalledWindowsUpdate.Title), 340),
            ("Installed", nameof(InstalledWindowsUpdate.Installed), 160));
        list.Columns[2].SortMemberPath = nameof(InstalledWindowsUpdate.DateValue);
        layout.Children.Add(list);
        InstalledWindowsUpdate[] rows = [];
        var request = new CancellationTokenSource();
        var busy = false;
        var loaded = false;
        refresh.Click += (_, _) => _ = Reload(false);
        admin.Click += (_, _) => _ = Reload(true);
        search.TextChanged += (_, _) => Filter();
        layout.Loaded += (_, _) =>
        {
            if (request.IsCancellationRequested) { request.Dispose(); request = new(); }
            if (!loaded) _ = Reload(false);
        };
        layout.Unloaded += (_, _) => request.Cancel();
        return layout;

        void Filter()
        {
            var text = search.Text.Trim();
            list.ItemsSource = rows.Where(row => MatchesManagementSearch(text, row.Id, row.Title, row.Installed)).ToArray();
        }

        async Task Reload(bool elevated)
        {
            if (busy) return;
            busy = true;
            refresh.IsEnabled = admin.IsEnabled = false;
            status.Text = "Reading installed Windows updates…";
            var lifecycle = request;
            using var token = CancellationTokenSource.CreateLinkedTokenSource(lifecycle.Token);
            token.CancelAfter(TimeSpan.FromMinutes(2));
            try
            {
                var found = (await WindowsManagementQuery.Read<InstalledWindowsUpdate>(WindowsManagementInventory.Updates, elevated, token.Token))
                    .Where(row => !string.IsNullOrWhiteSpace(row.Id)).DistinctBy(row => row.Id, StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(row => row.DateValue).ThenBy(row => row.Id, StringComparer.OrdinalIgnoreCase).ToArray();
                if (lifecycle.IsCancellationRequested) return;
                rows = found;
                loaded = true;
                Filter();
                status.Text = rows.Length == 0 ? "Windows reported no installed servicing updates." : $"{rows.Length:N0} Windows servicing updates";
            }
            catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error))
            {
                if (!lifecycle.IsCancellationRequested) status.Text = ManagementReadFailure(error, elevated);
            }
            finally
            {
                busy = false;
                refresh.IsEnabled = admin.IsEnabled = true;
                if (!loaded && !ReferenceEquals(request, lifecycle) && layout.IsLoaded) _ = Reload(false);
            }
        }
    }

    Button ManagementButton(string label, Action? action = null)
    {
        var button = new Button { Content = label };
        if (action != null) button.Click += (_, _) => action();
        button.Margin = new Thickness(0, 0, 7, 5);
        button.Padding = Box(11, 5);
        return button;
    }

    static TextBlock ManagementStatus()
    {
        var status = Text("", 13, Muted);
        status.Margin = new Thickness(0, 3, 0, 3);
        status.TextWrapping = TextWrapping.Wrap;
        status.TextTrimming = TextTrimming.None;
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        return status;
    }

    DataGrid ManagementTable(string accessibleName, params (string Heading, string Property, double Width)[] columns)
    {
        var headerStyle = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader));
        headerStyle.Setters.Add(new Setter(BackgroundProperty, Surface));
        headerStyle.Setters.Add(new Setter(ForegroundProperty, Ink));
        headerStyle.Setters.Add(new Setter(PaddingProperty, Box(9, 8)));
        var table = new DataGrid
        {
            AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, CanUserDeleteRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column, SelectionMode = DataGridSelectionMode.Single,
            SelectionUnit = DataGridSelectionUnit.FullRow, Background = CardSurface, BorderBrush = Edge,
            Foreground = Ink, RowBackground = Clear, AlternatingRowBackground = Surface,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, HorizontalGridLinesBrush = Edge,
            ColumnHeaderStyle = headerStyle, RowHeight = 32, EnableRowVirtualization = true, EnableColumnVirtualization = true
        };
        AutomationProperties.SetName(table, accessibleName);
        foreach (var (heading, property, width) in columns)
            table.Columns.Add(new DataGridTextColumn { Header = heading, Binding = new Binding(property), Width = width, MinWidth = 90 });
        if (table.Columns.Count > 0) table.Columns[^1].Width = new DataGridLength(1, DataGridLengthUnitType.Star);
        return table;
    }

    static bool MatchesManagementSearch(string query, params string?[] values) =>
        query.Length == 0 || values.Any(value => value?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true);

    static bool ValidFeatureName(string value) => value.Length is > 0 and <= 200 &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.');

    static string ManagementReadFailure(Exception error, bool elevated, string? previous = null) =>
        (previous == null ? "" : previous + " ") + (error is Win32Exception { NativeErrorCode: 1223 } ? "Administrator approval was canceled." :
            elevated ? "Windows could not read the approved inventory." : "Windows did not provide an inventory. Select Read with administrator approval to retry.");

    static string ManagementOperationFailure(Exception error) =>
        error is Win32Exception { NativeErrorCode: 1223 } ? "Administrator approval was canceled." : "Windows could not start or complete the action.";

    static string WindowsManagementResult(int code, string completed) => code switch
    {
        0 => completed,
        1641 or 3010 => completed + " Restart Windows to finish.",
        _ => $"Windows reported error 0x{unchecked((uint)code):X8}. No restart was scheduled."
    };
}
