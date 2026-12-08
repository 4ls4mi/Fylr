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

    internal const string RestoreLabel = "Turn off and restore Windows";

    internal static bool ExpectedFailure(Exception error) =>
        WindowsManagementQuery.ExpectedFailure(error) || error is COMException;

    sealed class ReplacementSwitch(Func<bool, Task> change) : CheckBox
    {
        // A mixed state represents an incomplete configuration. Activating the switch repairs it.
        protected override async void OnToggle()
        {
            var enabled = IsChecked != true;
            SetCurrentValue(IsCheckedProperty, enabled);
            await change(enabled);
        }
    }

    internal static CheckBox CreateSwitch(Func<bool, Task> change)
    {
        const string label = "Use Fylr for Windows replacements";
        var toggle = new ReplacementSwitch(change) { Content = label, Padding = new Thickness(5, 0, 0, 0) };
        toggle.SetResourceReference(FrameworkElement.StyleProperty, typeof(CheckBox));
        AutomationProperties.SetName(toggle, label);
        return toggle;
    }

    internal State Inspect(bool requested)
    {
        var unavailable = steps.Where(step => step.IsAvailable?.Invoke() == false).ToArray();
        var taskManagerActive = taskManager.IsEnabled();
        var active = taskManagerActive && steps.All(step => unavailable.Contains(step) || step.Matches(true));
        if (active)
        {
            var message = unavailable.Length == 0 ? "Windows replacements are on."
                : "Windows replacements are on. Unavailable on this PC: " + string.Join(", ", unavailable.Select(step => step.Name)) + ".";
            return new State(true, false, message);
        }
        var hasTaskManagerRegistration = taskManager.HasRegistration();
        var any = hasTaskManagerRegistration || steps.Any(step => !step.Matches(false));
        if (!any && !requested) return new State(false, false, "Windows replacements are off.");

        var needsTaskManagerRepair = hasTaskManagerRegistration && !taskManagerActive;
        var detail = needsTaskManagerRepair ? "The Task Manager replacement needs repair. "
            : "Some Windows replacements are incomplete. ";
        return new State(null, requested || needsTaskManagerRepair, detail + "Turn on the switch to finish setting them up.");
    }

    internal async Task<Result> Apply(bool enabled, Preferences preferences, Action<Preferences> save)
    {
        var attempted = new Stack<(string Name, Action Restore)>();
        const string taskManagerName = "Task Manager";
        var currentStep = taskManagerName;
        try
        {
            if (enabled && taskManager.IsOccupiedByAnotherApp())
                throw new IOException("Another application already replaces Windows Task Manager.");
            foreach (var step in steps)
            {
                currentStep = step.Name;
                if ((enabled && step.IsAvailable?.Invoke() == false) || step.Matches(enabled)) continue;
                var restore = step.CaptureRollback?.Invoke() ?? (() =>
                {
                    if (!step.Matches(!enabled)) step.Change(!enabled);
                    if (!step.Matches(!enabled)) throw new IOException("Windows could not restore " + step.Name + ".");
                });
                attempted.Push((step.Name, restore));
                step.Change(enabled);
                if (!step.Matches(enabled)) throw new IOException("Windows did not report the expected configuration after the change.");
            }

            currentStep = taskManagerName;
            if (enabled ? !taskManager.IsEnabled() : taskManager.HasRegistration())
            {
                var exit = await taskManager.Change(enabled);
                var changed = enabled ? taskManager.IsEnabled() : !taskManager.HasRegistration();
                if (exit != 0) throw new IOException("The administrator operation exited with code " + exit + ".");
                if (!changed) throw new IOException("Windows did not report the expected registration after the change.");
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
            return new Result(false, false, "Windows could not " + (enabled ? "enable" : "disable") +
                " the replacement for " + currentStep + ". " + error.Message +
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
