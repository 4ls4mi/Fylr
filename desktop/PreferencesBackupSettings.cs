using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Fylr;

sealed partial class FylrWindow
{
    static bool preferenceBackupBusy;
    static string? preferenceBackupMessage;

    Border PreferenceBackupOptions()
    {
        var content = new StackPanel();
        var actions = new WrapPanel { IsEnabled = !preferenceBackupBusy };
        actions.Children.Add(Capsule("\uE74E", "Export preferences", () => _ = ExportPreferenceBackupAsync()));
        actions.Children.Add(Capsule("\uE8B5", "Import preferences", () => _ = ChoosePreferenceBackupAsync()));
        var previous = PreferencesBackup.PreviousPath(DataDirectory);
        if (File.Exists(previous))
            actions.Children.Add(Capsule("\uE777", "Restore previous preferences", () => _ = SchedulePreferenceBackupAsync(previous)));
        bool pending = PreferencesBackup.IsPending(DataDirectory);
        if (pending)
            actions.Children.Add(Capsule("\uE711", "Cancel pending import", CancelPreferenceBackup));
        content.Children.Add(actions);

        var message = preferenceBackupBusy ? "Working with your preferences…" : pending
            ? "Import is ready. Close all Fylr windows, including Fylr in the tray, then reopen Fylr to apply it."
            : preferenceBackupMessage;
        if (!string.IsNullOrEmpty(message))
        {
            var status = Text(message, 12, Muted);
            status.Margin = new Thickness(0, 5, 0, 0);
            status.TextWrapping = TextWrapping.Wrap;
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            content.Children.Add(status);
        }
        return SettingCard("Settings backup",
            "Back up preferences, favourites, workspaces, tags, layouts and custom icons and fonts. Files and folders stay where they are.", content);
    }

    async Task ExportPreferenceBackupAsync()
    {
        if (preferenceBackupBusy) return;
        var target = ChoosePickerPath("Export Fylr preferences", null, [],
            $"Fylr-preferences-{DateTime.Now:yyyy-MM-dd}{PreferencesBackup.Extension}", this);
        if (target == null) return;
        if (!target.EndsWith(PreferencesBackup.Extension, StringComparison.OrdinalIgnoreCase))
            target += PreferencesBackup.Extension;

        await RunPreferenceBackupAsync(() =>
        {
            var snapshot = PreferencesBackup.Snapshot(prefs);
            return Task.Run(() =>
            {
                PreferencesBackup.Export(target, DataDirectory, snapshot);
                return $"Preferences exported to {target}";
            });
        });
    }

    async Task ChoosePreferenceBackupAsync()
    {
        if (preferenceBackupBusy) return;
        var source = ChoosePath("Import Fylr preferences", null, ("Fylr preference backups", [PreferencesBackup.Extension]));
        if (source != null) await SchedulePreferenceBackupAsync(source);
    }

    async Task SchedulePreferenceBackupAsync(string source)
    {
        if (preferenceBackupBusy) return;
        var confirm = MessageBox.Show(this,
            "Fylr will replace its preferences the next time it starts and save a backup of your current preferences. Continue?",
            "Import Fylr preferences", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;
        await RunPreferenceBackupAsync(() => Task.Run(() =>
        {
            PreferencesBackup.Schedule(source, DataDirectory);
            return "Import scheduled.";
        }));
    }

    void CancelPreferenceBackup()
    {
        try
        {
            PreferencesBackup.Cancel(DataDirectory);
            preferenceBackupMessage = "Pending import cancelled.";
        }
        catch (Exception error) when (PreferencesBackup.IsFileError(error))
        {
            preferenceBackupMessage = error.Message;
            Notify(preferenceBackupMessage);
        }
        RefreshPreferenceBackupOptions();
    }

    async Task RunPreferenceBackupAsync(Func<Task<string>> operation)
    {
        preferenceBackupBusy = true;
        RefreshPreferenceBackupOptions();
        try { preferenceBackupMessage = await operation(); }
        catch (Exception error) when (PreferencesBackup.IsFileError(error))
        {
            preferenceBackupMessage = error.Message;
            Notify(preferenceBackupMessage);
        }
        finally
        {
            preferenceBackupBusy = false;
            RefreshPreferenceBackupOptions();
        }
    }

    void RefreshPreferenceBackupOptions() =>
        ApplyToBrowsers(window => { if (window.Location == Settings) window.RenderContent(); });
}
