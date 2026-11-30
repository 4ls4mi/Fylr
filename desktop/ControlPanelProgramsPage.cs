using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using Microsoft.Win32;

namespace Fylr;

sealed partial class FylrWindow
{
    const string WindowsUninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    bool managingInstalledProgram;

    sealed record ProgramAction(string Executable, string Arguments, string? InstallerVerb = null, string? InstallerTarget = null)
    {
        public ProcessStartInfo StartInfo()
        {
            var start = new ProcessStartInfo(Executable)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(Executable) ?? Environment.SystemDirectory
            };
            if (InstallerVerb != null && InstallerTarget != null)
            {
                start.ArgumentList.Add(InstallerVerb);
                start.ArgumentList.Add(InstallerTarget);
                start.ArgumentList.Add("/norestart");
            }
            else start.Arguments = Arguments;
            return start;
        }
    }

    sealed record InstalledProgram(string RegistryId, string Name, string? Publisher, DateTime? InstallDate,
        long? SizeBytes, string? Version, System.Windows.Media.Imaging.BitmapSource? Icon,
        ProgramAction? Uninstall, ProgramAction? Change, ProgramAction? Repair)
    {
        public string? FormattedSize => SizeBytes is long size ? SizeText(size) : null;
    }

    FrameworkElement BuildProgramsApplet()
    {
        var layout = new DockPanel();
        var options = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        var content = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        var views = new (string Label, string Icon, Func<FrameworkElement> Create)[]
        {
            ("Installed programs", "Microsoft.ProgramsAndFeatures", BuildInstalledProgramList),
            ("Installed updates", "Microsoft.WindowsUpdate", BuildInstalledUpdatesApplet),
            ("Windows Features", "Fylr.WindowsFeatures", BuildWindowsFeaturesApplet)
        };
        var visit = tabs[currentTab].Scroll;
        var pages = new FrameworkElement?[views.Length];
        var buttons = new Button[views.Length];
        for (var index = 0; index < views.Length; index++)
        {
            var pageIndex = index;
            var label = new StackPanel { Orientation = Orientation.Horizontal };
            label.Children.Add(new Image
            {
                Source = ControlPanelIcons.Create(views[index].Icon),
                Width = 21, Height = 21, Margin = new Thickness(0, 0, 7, 0),
                IsHitTestVisible = false
            });
            label.Children.Add(Text(views[index].Label, 13, Ink));
            var button = ButtonFor(label, () =>
            {
                if (visit.AppletSection == pageIndex) return;
                CaptureBrowserScroll();
                visit.AppletSection = pageIndex;
                OpenPage(pageIndex);
                RestoreBrowserScroll();
            }, views[index].Label);
            AutomationProperties.SetName(button, views[index].Label);
            button.Margin = new Thickness(0, 0, 7, 4);
            buttons[index] = button;
            options.Children.Add(button);
        }

        void OpenPage(int index)
        {
            content.Content = pages[index] ??= views[index].Create();
            for (var item = 0; item < buttons.Length; item++)
            {
                buttons[item].Background = item == index ? ThemeBrush(FoundryTheme.CopperWash) : CardSurface;
                buttons[item].BorderBrush = item == index ? Violet : Edge;
                AutomationProperties.SetItemStatus(buttons[item], item == index ? "Current page" : "");
            }
        }

        DockPanel.SetDock(options, Dock.Top);
        layout.Children.Add(options);
        layout.Children.Add(content);
        OpenPage(Math.Clamp(visit.AppletSection, 0, views.Length - 1));
        return layout;
    }

    FrameworkElement BuildInstalledProgramList()
    {
        var layout = new DockPanel();
        var grid = BuildProgramTable();
        var inventory = new List<InstalledProgram>();
        var view = new ListCollectionView(inventory);
        grid.ItemsSource = view;
        var search = PickerField("Search installed programs");
        search.Margin = new Thickness(0, 4, 0, 9);
        DockPanel.SetDock(search, Dock.Top);
        var commands = new WrapPanel { Margin = new Thickness(0, 0, 0, 5) };
        var message = Text("", 13, Muted);
        message.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
        message.Margin = new Thickness(0, 5, 0, 7);
        DockPanel.SetDock(commands, Dock.Top);
        DockPanel.SetDock(message, Dock.Bottom);

        var confirmRow = new DockPanel();
        var confirmText = Text("", 13, Ink);
        confirmText.TextWrapping = TextWrapping.Wrap;
        var confirmActions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(confirmActions, Dock.Right);
        confirmRow.Children.Add(confirmActions);
        confirmRow.Children.Add(confirmText);
        var confirmation = Pill(confirmRow, CardSurface, 7, new Thickness(9), Edge);
        confirmation.Margin = new Thickness(0, 0, 0, 7);
        confirmation.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(confirmation, Dock.Top);
        var confirm = ButtonFor("Uninstall", () => { });
        var cancel = ButtonFor("Cancel", () => { });
        confirm.Margin = new Thickness(6, 0, 4, 0);
        confirmActions.Children.Add(confirm);
        confirmActions.Children.Add(cancel);

        var install = Capsule("\uE896", "Install from file…", () => { });
        var uninstall = Capsule("\uE74D", "Uninstall", () => { });
        var change = Capsule("\uE70F", "Change", () => { });
        var repair = Capsule("\uE90F", "Repair", () => { });
        var refresh = Capsule("\uE72C", "Refresh", () => { });
        foreach (var button in new[] { install, uninstall, change, repair, refresh })
        {
            button.Margin = new Thickness(0, 0, 7, 4);
            commands.Children.Add(button);
        }
        layout.Children.Add(commands);
        layout.Children.Add(search);
        layout.Children.Add(confirmation);
        layout.Children.Add(message);
        layout.Children.Add(grid);

        string? confirmationTarget = null;
        var loading = false;
        var loaded = false;
        install.Click += (_, _) => _ = Install();
        uninstall.Click += (_, _) => AskToUninstall();
        change.Click += (_, _) => _ = RunSelected(program => program.Change, "Change");
        repair.Click += (_, _) => _ = RunSelected(program => program.Repair, "Repair");
        refresh.Click += (_, _) => _ = Reload();
        cancel.Click += (_, _) => HideConfirmation();
        grid.SelectionChanged += (_, _) => { HideConfirmation(); UpdateCommands(); };
        search.TextChanged += (_, _) => Filter();
        confirm.Click += (_, _) =>
        {
            if (grid.SelectedItem is not InstalledProgram program || program.RegistryId != confirmationTarget) return;
            HideConfirmation();
            _ = RunSelected(item => item.Uninstall, "Uninstall");
        };
        layout.Loaded += (_, _) =>
        {
            if (!loaded) _ = Reload();
            else UpdateCommands();
        };
        UpdateCommands();
        return layout;

        void ShowMessage(string detail)
        {
            message.Text = detail;
            message.Visibility = detail.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        void UpdateCommands()
        {
            var selected = grid.SelectedItem as InstalledProgram;
            var idle = !managingInstalledProgram && !loading;
            install.IsEnabled = idle;
            uninstall.IsEnabled = idle && selected?.Uninstall != null;
            change.IsEnabled = idle && selected?.Change != null;
            repair.IsEnabled = idle && selected?.Repair != null;
            refresh.IsEnabled = idle;
        }

        void HideConfirmation()
        {
            confirmation.Visibility = Visibility.Collapsed;
            confirmationTarget = null;
        }

        void AskToUninstall()
        {
            if (grid.SelectedItem is not InstalledProgram { Uninstall: not null } program) return;
            confirmationTarget = program.RegistryId;
            confirmText.Text = $"Uninstall {program.Name} from this PC?";
            confirmation.Visibility = Visibility.Visible;
            cancel.Focus();
        }

        void Filter()
        {
            var query = search.Text.Trim();
            view.Filter = query.Length == 0 ? null : item =>
                item is InstalledProgram program &&
                (program.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                    program.Publisher?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true ||
                    program.Version?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true);
            if (!loading && !managingInstalledProgram) ShowMessage($"{grid.Items.Count:N0} programs");
        }

        async Task Reload(string? result = null)
        {
            if (loading) return;
            loading = true;
            HideConfirmation();
            UpdateCommands();
            ShowMessage("Loading installed programs…");
            var selectedId = (grid.SelectedItem as InstalledProgram)?.RegistryId;
            try
            {
                var programs = await Task.Run(ReadRegisteredPrograms);
                inventory.Clear();
                inventory.AddRange(programs);
                view.Refresh();
                if (selectedId != null)
                    grid.SelectedItem = programs.FirstOrDefault(program => program.RegistryId == selectedId && view.Contains(program));
                loaded = true;
                ShowMessage(result ?? $"{grid.Items.Count:N0} programs");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                ShowMessage($"Windows could not refresh the installed programs. {error.Message}");
            }
            finally
            {
                loading = false;
                UpdateCommands();
            }
        }

        async Task Install()
        {
            if (managingInstalledProgram) return;
            var path = ChoosePath("Choose an installer", null, ("Windows installers", [".exe", ".msi", ".msix", ".msixbundle", ".appx", ".appxbundle"]));
            if (path == null) return;
            var extension = Path.GetExtension(path);
            if (extension.Equals(".msi", StringComparison.OrdinalIgnoreCase))
                await Run(WindowsInstallerAction("/i", path), "Install");
            else if (extension.ToLowerInvariant() is ".exe" or ".msix" or ".msixbundle" or ".appx" or ".appxbundle")
                await Run(new ProgramAction(path, ""), "Install");
            else
                ShowMessage("Choose an EXE, MSI, MSIX, or AppX installer.");
        }

        Task RunSelected(Func<InstalledProgram, ProgramAction?> action, string label) =>
            grid.SelectedItem is InstalledProgram program && action(program) is { } command
                ? Run(command, label) : Task.CompletedTask;

        async Task Run(ProgramAction command, string label)
        {
            if (managingInstalledProgram || loading) return;
            managingInstalledProgram = true;
            UpdateCommands();
            ShowMessage("Waiting for the installer…");
            string result;
            try
            {
                using var process = Process.Start(command.StartInfo());
                if (process == null) result = "The installer opened. Refresh the list after it finishes.";
                else
                {
                    await process.WaitForExitAsync();
                    result = process.ExitCode switch
                    {
                        0 => $"{label} finished.",
                        1602 or 1223 => $"{label} was canceled.",
                        1641 or 3010 => $"{label} finished. Restart Windows to complete the change.",
                        _ => $"The installer exited with code {process.ExitCode}."
                    };
                }
            }
            catch (Win32Exception error) when (error.NativeErrorCode == 1223)
            {
                result = $"{label} was canceled.";
            }
            catch (Exception error) when (error is Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
            {
                result = $"Windows could not start the installer. {error.Message}";
            }
            finally
            {
                managingInstalledProgram = false;
            }
            await Reload(result);
        }
    }

    DataGrid BuildProgramTable()
    {
        var grid = new DataGrid
        {
            AutoGenerateColumns = false, HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, HorizontalGridLinesBrush = Edge,
            IsReadOnly = true, SelectionMode = DataGridSelectionMode.Single, SelectionUnit = DataGridSelectionUnit.FullRow,
            CanUserAddRows = false, CanUserDeleteRows = false, CanUserResizeRows = false,
            Background = CardSurface, Foreground = Ink, BorderBrush = Edge, BorderThickness = new Thickness(1),
            RowHeight = 34, ColumnHeaderHeight = 36, MinColumnWidth = 72, EnableRowVirtualization = true
        };
        AutomationProperties.SetName(grid, "Registered desktop programs");
        VirtualizingPanel.SetVirtualizationMode(grid, VirtualizationMode.Recycling);
        ScrollViewer.SetCanContentScroll(grid, true);
        grid.Resources[SystemColors.HighlightBrushKey] = ThemeBrush(FoundryTheme.CopperPressed).CloneCurrentValue();
        grid.Resources[SystemColors.HighlightTextBrushKey] = Ink.CloneCurrentValue();
        grid.Resources[SystemColors.InactiveSelectionHighlightBrushKey] = ThemeBrush(FoundryTheme.CopperWash).CloneCurrentValue();
        grid.Resources[SystemColors.InactiveSelectionHighlightTextBrushKey] = Ink.CloneCurrentValue();
        grid.RowBackground = CardSurface;
        grid.AlternatingRowBackground = Surface;
        grid.AlternationCount = 2;
        var header = new Style(typeof(DataGridColumnHeader));
        header.Setters.Add(new Setter(Control.BackgroundProperty, ProgramTableBrush(nameof(DataGrid.AlternatingRowBackground))));
        header.Setters.Add(new Setter(Control.ForegroundProperty, ProgramTableBrush(nameof(DataGrid.Foreground))));
        header.Setters.Add(new Setter(Control.BorderBrushProperty, ProgramTableBrush(nameof(DataGrid.BorderBrush))));
        header.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 1, 1)));
        header.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 0, 10, 0)));
        header.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
        grid.ColumnHeaderStyle = header;
        grid.Columns.Add(ProgramNameColumn());
        grid.Columns.Add(ProgramColumn("Publisher", nameof(InstalledProgram.Publisher), 1.5, 100));
        grid.Columns.Add(ProgramColumn("Install date", nameof(InstalledProgram.InstallDate), 1, 106, format: "{0:d}"));
        grid.Columns.Add(ProgramColumn("Size", nameof(InstalledProgram.FormattedSize), .75, 82, sort: nameof(InstalledProgram.SizeBytes)));
        grid.Columns.Add(ProgramColumn("Version", nameof(InstalledProgram.Version), 1, 88));
        return grid;
    }

    static Binding ProgramTableBrush(string property) =>
        new(property) { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(DataGrid), 1) };

    static DataGridTemplateColumn ProgramNameColumn()
    {
        var content = new FrameworkElementFactory(typeof(DockPanel));
        content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        var icon = new FrameworkElementFactory(typeof(Image));
        icon.SetValue(FrameworkElement.WidthProperty, 25d);
        icon.SetValue(FrameworkElement.HeightProperty, 25d);
        icon.SetValue(FrameworkElement.MarginProperty, new Thickness(1, 0, 9, 0));
        icon.SetValue(Image.StretchProperty, System.Windows.Media.Stretch.Uniform);
        icon.SetBinding(Image.SourceProperty, new Binding(nameof(InstalledProgram.Icon)));
        icon.SetValue(DockPanel.DockProperty, Dock.Left);
        content.AppendChild(icon);
        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(InstalledProgram.Name)));
        name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        name.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        name.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(InstalledProgram.Name)));
        content.AppendChild(name);
        return new DataGridTemplateColumn
        {
            Header = "Name", CellTemplate = new DataTemplate { VisualTree = content },
            Width = new DataGridLength(2.5, DataGridLengthUnitType.Star), MinWidth = 220,
            SortMemberPath = nameof(InstalledProgram.Name)
        };
    }

    static DataGridTextColumn ProgramColumn(string title, string property, double width, double minimum,
        string? format = null, string? sort = null)
    {
        var text = new Style(typeof(TextBlock));
        text.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(10, 0, 10, 0)));
        text.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
        text.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        text.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding(property) { StringFormat = format }));
        return new DataGridTextColumn
        {
            Header = title, Binding = new Binding(property) { StringFormat = format, TargetNullValue = "" },
            Width = new DataGridLength(width, DataGridLengthUnitType.Star), MinWidth = minimum,
            SortMemberPath = sort ?? property, ElementStyle = text
        };
    }

    static InstalledProgram[] ReadRegisteredPrograms()
    {
        var programs = new List<InstalledProgram>();
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        foreach (var view in Environment.Is64BitOperatingSystem ? new[] { RegistryView.Registry64, RegistryView.Registry32 } : [RegistryView.Registry32])
        {
            try
            {
                using var registry = RegistryKey.OpenBaseKey(hive, view);
                using var uninstall = registry.OpenSubKey(WindowsUninstallKey);
                if (uninstall == null) continue;
                foreach (var name in uninstall.GetSubKeyNames())
                {
                    try
                    {
                        using var entry = uninstall.OpenSubKey(name);
                        if (entry != null && ReadProgramRegistration(entry, hive, view, name) is { } program) programs.Add(program);
                    }
                    catch (Exception error) when (error is SecurityException or UnauthorizedAccessException or IOException) { }
                }
            }
            catch (Exception error) when (error is SecurityException or UnauthorizedAccessException or IOException) { }
        }
        return programs.DistinctBy(program => program with
            { RegistryId = program.RegistryId[..program.RegistryId.LastIndexOf('|')], Icon = null })
            .OrderBy(program => program.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(program => program.Version, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    static InstalledProgram? ReadProgramRegistration(RegistryKey entry, RegistryHive hive, RegistryView view, string name)
    {
        if (entry.GetValue("DisplayName") is not string displayName || string.IsNullOrWhiteSpace(displayName) ||
            entry.GetValue("SystemComponent") is 1 || entry.GetValue("ParentKeyName") is not null)
            return null;
        var installDate = DateTime.TryParseExact(entry.GetValue("InstallDate") as string, "yyyyMMdd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : (DateTime?)null;
        var size = entry.GetValue("EstimatedSize") is int kib && kib > 0 ? kib * 1024L : (long?)null;
        ProgramAction? uninstall = null, change = null, repair = null;
        if (entry.GetValue("WindowsInstaller") is 1 && Guid.TryParse(name, out var code))
        {
            var id = code.ToString("B").ToUpperInvariant();
            if (entry.GetValue("NoRemove") is not 1) uninstall = WindowsInstallerAction("/x", id);
            if (entry.GetValue("NoModify") is not 1) change = WindowsInstallerAction("/i", id);
            if (entry.GetValue("NoRepair") is not 1) repair = WindowsInstallerAction("/f", id);
        }
        else
        {
            if (entry.GetValue("NoRemove") is not 1) uninstall = ParseProgramAction(entry.GetValue("UninstallString") as string);
            if (entry.GetValue("NoModify") is not 1) change = ParseProgramAction(entry.GetValue("ModifyPath") as string);
        }
        var icon = ReadProgramIcon(entry, uninstall, change);
        return new($"{hive}|{name.ToUpperInvariant()}|{view}", displayName.Trim(), entry.GetValue("Publisher") as string,
            installDate, size, entry.GetValue("DisplayVersion") as string, icon, uninstall, change, repair);
    }

    static System.Windows.Media.Imaging.BitmapSource? ReadProgramIcon(RegistryKey entry, ProgramAction? uninstall, ProgramAction? change)
    {
        var value = entry.GetValue("DisplayIcon") as string;
        if (string.IsNullOrWhiteSpace(value)) value = uninstall?.Executable ?? change?.Executable;
        if (string.IsNullOrWhiteSpace(value)) return null;
        value = Environment.ExpandEnvironmentVariables(value.Trim());
        var index = 0;
        var comma = value.LastIndexOf(',');
        if (comma > 0 && int.TryParse(value[(comma + 1)..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var registeredIndex))
        {
            index = registeredIndex;
            value = value[..comma].Trim();
        }
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"') value = value[1..^1];
        return File.Exists(value) ? Native.ProgramIcon(value, index) : null;
    }

    static ProgramAction WindowsInstallerAction(string option, string target) =>
        new(Path.Combine(Environment.SystemDirectory, "msiexec.exe"), "", option, target);

    static ProgramAction? ParseProgramAction(string? registration)
    {
        if (string.IsNullOrWhiteSpace(registration)) return null;
        var command = Environment.ExpandEnvironmentVariables(registration.Trim());
        if (command[0] == '"')
        {
            var quote = command.IndexOf('"', 1);
            return quote > 1 && (quote == command.Length - 1 || char.IsWhiteSpace(command[quote + 1]))
                ? ResolveProgramAction(command[1..quote], command[(quote + 1)..].TrimStart()) : null;
        }

        for (var position = 0; (position = command.IndexOf(".exe", position, StringComparison.OrdinalIgnoreCase)) >= 0; position += 4)
        {
            var boundary = position + 4;
            if (boundary < command.Length && !char.IsWhiteSpace(command[boundary])) continue;
            if (ResolveProgramAction(command[..boundary], command[boundary..].TrimStart()) is { } action) return action;
        }
        return null;
    }

    static ProgramAction? ResolveProgramAction(string executable, string arguments)
    {
        if (executable.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase) ||
            executable.Equals("rundll32.exe", StringComparison.OrdinalIgnoreCase))
            executable = Path.Combine(Environment.SystemDirectory, executable);
        if (!Path.IsPathFullyQualified(executable) || !Path.GetExtension(executable).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            return null;
        return new(executable, arguments);
    }
}
