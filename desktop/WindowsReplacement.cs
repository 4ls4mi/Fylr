using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Fylr;

internal sealed class WindowsReplacement(WindowsReplacement.Step[] steps, WindowsReplacement.TaskManager taskManager)
{
    internal sealed record Step(string Name, Func<bool, bool> Matches, Action<bool> Change,
        Func<bool>? IsAvailable = null, Func<Action>? CaptureRollback = null);
    internal sealed record TaskManager(Func<bool> IsEnabled, Func<bool> HasRegistration,
        Func<bool> IsOccupiedByAnotherApp, Func<bool, Task<int>> Change);
    internal sealed record State(bool? IsChecked, bool NeedsAttention, string Message);
    internal sealed record Result(bool Applied, bool Saved, string Message);

    internal static bool ExpectedFailure(Exception error) =>
        WindowsManagementQuery.ExpectedFailure(error) || error is COMException;

    internal static CheckBox CreateSwitch(Func<bool, Task> change)
    {
        const string label = "Use Fylr for Windows replacements";
        var toggle = new CheckBox { Content = label, Padding = new Thickness(5, 0, 0, 0) };
        AutomationProperties.SetName(toggle, label);
        toggle.Click += async (_, _) => await change(toggle.IsChecked == true);
        return toggle;
    }

    internal State Inspect(bool requested)
    {
        var unavailable = steps.Where(step => step.IsAvailable?.Invoke() == false).ToArray();
        var active = taskManager.IsEnabled() && steps.All(step => unavailable.Contains(step) || step.Matches(true));
        var any = taskManager.HasRegistration() || steps.Any(step => !step.Matches(false));
        bool? isChecked = active ? true : any || requested ? null : false;
        if (active)
        {
            var message = unavailable.Length == 0 ? "Windows replacements are on."
                : "Windows replacements are on. Unavailable on this PC: " + string.Join(", ", unavailable.Select(step => step.Name)) + ".";
            return new State(isChecked, false, message);
        }
        return new State(isChecked, requested, any || requested
            ? "Some replacements are active or need repair. Switch off to restore Windows, then switch on to enable all available replacements."
            : "Windows replacements are off.");
    }

    internal async Task<Result> Apply(bool enabled, Preferences preferences, Action<Preferences> save)
    {
        var attempted = new Stack<(string Name, Action Restore)>();
        try
        {
            if (enabled && taskManager.IsOccupiedByAnotherApp())
                throw new IOException("Another application already replaces Windows Task Manager.");
            foreach (var step in steps)
            {
                if ((enabled && step.IsAvailable?.Invoke() == false) || step.Matches(enabled)) continue;
                var restore = step.CaptureRollback?.Invoke() ?? (() =>
                {
                    if (!step.Matches(!enabled)) step.Change(!enabled);
                    if (!step.Matches(!enabled)) throw new IOException("Windows could not restore " + step.Name + ".");
                });
                attempted.Push((step.Name, restore));
                step.Change(enabled);
                if (!step.Matches(enabled)) throw new IOException("Windows could not change " + step.Name + ".");
            }

            if (enabled ? !taskManager.IsEnabled() : taskManager.HasRegistration())
            {
                var exit = await taskManager.Change(enabled);
                var changed = enabled ? taskManager.IsEnabled() : !taskManager.HasRegistration();
                if (exit != 0 || !changed) throw new IOException("Windows could not change Task Manager.");
            }
        }
        catch (Exception error) when (ExpectedFailure(error))
        {
            var recoveryErrors = new List<string>();
            foreach (var (name, restore) in attempted)
            {
                try { restore(); }
                catch (Exception restoreError) when (ExpectedFailure(restoreError)) { recoveryErrors.Add(name); }
            }
            return new Result(false, false, "Windows replacements could not be changed. " + error.Message +
                (recoveryErrors.Count == 0 ? "" : " Check these settings before trying again: " + string.Join(", ", recoveryErrors) + "."));
        }

        preferences.WindowsReplacementEnabled = enabled;
        preferences.UseFylrForOpenDialogs = null;
        preferences.ReplaceWindowsFileDialogs = null;
        preferences.OpenDesktopRecycleBinInFylr = null;
        preferences.OpenNetworkConnectionsInFylr = null;
        try
        {
            save(preferences);
            return new Result(true, true, enabled ? "Windows replacements are on." : "Windows replacements are off.");
        }
        catch (Exception error) when (ExpectedFailure(error))
        {
            return new Result(true, false, "Windows replacements changed, but Fylr could not save the setting. " + error.Message);
        }
    }
}
