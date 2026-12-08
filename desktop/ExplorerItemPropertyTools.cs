using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    void PopulateFolderCustomization(StackPanel page, ItemPropertyDetails item, Action changed)
    {
        if (ExplorerFolderKey(item.Path) is not { } path) return;
        var resetIcon = PickerAction("\uE777", "Restore default icon", () =>
        {
            prefs.Icons.Remove(path);
            InvalidateArtwork(path);
            Save();
            ApplyToBrowsers(window => window.RenderAll());
            changed();
        });
        AutomationProperties.SetAutomationId(resetIcon, "FylrFolderRestoreIcon");
        page.Children.Add(resetIcon);

        var heading = Text("Folder view", 14, Ink, FontWeights.SemiBold);
        heading.Margin = new Thickness(0, 14, 0, 6);
        page.Children.Add(heading);
        var layout = new ComboBox { ItemsSource = Views, SelectedItem = (LookupExplorerView(path) ?? DefaultExplorerFolderView).Layout };
        layout.SetResourceReference(StyleProperty, "FylrSettingsComboBox");
        AutomationProperties.SetName(layout, "Folder layout");
        AutomationProperties.SetAutomationId(layout, "FylrFolderLayout");
        page.Children.Add(layout);
        var inherit = new CheckBox
        {
            Content = "Apply to subfolders without a saved view", Margin = new Thickness(0, 8, 0, 8),
            IsChecked = SavedExplorerView(path)?.IncludeSubfolders == true
        };
        page.Children.Add(inherit);
        var actions = new WrapPanel();
        var saveView = PickerAction("\uE73E", "Save folder view", () =>
        {
            if (layout.SelectedItem is not string view) return;
            var profile = LookupExplorerView(path) ?? DefaultExplorerFolderView;
            StoreExplorerView(path, profile with { Layout = view }, inherit.IsChecked == true);
            Saved();
        });
        var resetView = PickerAction("\uE777", "Reset folder view", () =>
        {
            prefs.ExplorerFolderViews?.RemoveAll(view => string.Equals(view.Path, path, StringComparison.OrdinalIgnoreCase));
            layout.SelectedItem = (LookupExplorerView(path) ?? DefaultExplorerFolderView).Layout;
            inherit.IsChecked = false;
            Saved();
        });
        actions.Children.Add(saveView);
        actions.Children.Add(resetView);
        page.Children.Add(actions);

        void Saved()
        {
            Save();
            ApplyToBrowsers(window => window.ForEachExplorerPane(pane =>
            {
                if (ExplorerFolderKey(pane.Location) != null) pane.RenderContent(keepCount: true);
            }));
            changed();
        }
    }

    void PopulateDriveMaintenance(StackPanel page, ItemPropertyDetails item, CancellationToken lifetime)
    {
        if (item.Path is not [>= 'A' and <= 'Z' or >= 'a' and <= 'z', ':', '\\']) return;
        var scope = item.Path[..2];
        var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 5) };
        var output = new TextBox
        {
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 62, MaxHeight = 255,
            BorderThickness = new Thickness(1), Padding = new Thickness(7)
        };
        output.SetResourceReference(Control.BackgroundProperty, "FylrFieldFill");
        output.SetResourceReference(Control.BorderBrushProperty, "FylrFieldEdge");
        AutomationProperties.SetName(output, "Drive maintenance results");
        AutomationProperties.SetAutomationId(output, "FylrDriveMaintenanceResults");
        AutomationProperties.SetLiveSetting(output, AutomationLiveSetting.Polite);
        var canRun = ElevatedProcessNetwork.HasAdministratorToken();
        output.Text = canRun ? "Choose a drive operation." : "Windows requires an administrator session to check or optimize this volume.";
        AddOperation("\uE946", "Check for errors", "FylrDriveCheck", "chkdsk.exe");
        AddOperation("\uE9D9", "Analyze", "FylrDriveAnalyze", "defrag.exe", "/A");
        AddOperation("\uE8CB", "Optimize", "FylrDriveOptimize", "defrag.exe", "/O");
        page.Children.Add(actions);
        page.Children.Add(output);

        void AddOperation(string glyph, string label, string id, string program, params string[] args)
        {
            var button = PickerAction(glyph, label, () => _ = Execute());
            button.IsEnabled = canRun;
            button.Margin = new Thickness(0, 0, 6, 4);
            AutomationProperties.SetAutomationId(button, id);
            actions.Children.Add(button);

            async Task Execute()
            {
                actions.IsEnabled = false;
                output.Text = label + " is running…";
                try
                {
                    var (code, result) = await RunPropertyCommand(program, [scope, .. args]).ConfigureAwait(false);
                    if (!lifetime.IsCancellationRequested)
                        await page.Dispatcher.InvokeAsync(() => output.Text =
                            result.Length > 0 ? result : code == 0 ? "Completed." : $"Windows returned error {code}.");
                }
                catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    if (!lifetime.IsCancellationRequested)
                        await page.Dispatcher.InvokeAsync(() => output.Text = error.Message);
                }
                finally
                {
                    if (!lifetime.IsCancellationRequested)
                        await page.Dispatcher.InvokeAsync(() => actions.IsEnabled = true);
                }
            }
        }
    }

    static async Task<(int ExitCode, string Output)> RunPropertyCommand(string systemProgram, string[] arguments,
        CancellationToken cancellation = default)
    {
        var launch = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, systemProgram))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Environment.SystemDirectory
        };
        foreach (var argument in arguments) launch.ArgumentList.Add(argument);
        using var process = Process.Start(launch) ?? throw new IOException("Windows could not start the operation.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var stopping = cancellation.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        });
        await process.WaitForExitAsync().ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return (process.ExitCode, ((await stdout.ConfigureAwait(false)) + (await stderr.ConfigureAwait(false))).Trim());
    }
}
