using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Fylr;

sealed partial class FylrWindow
{
    sealed partial class TaskManagerPage
    {
        readonly HashSet<(int Pid, long Started)> processedEfficiencyRules = new();
        static readonly string[] ProcessMemoryPriorities = ["Very low", "Low", "Medium", "Below normal", "Normal"];

        Button BuildWindowPicker()
        {
            Button? button = null;
            button = w.Capsule("\uE7C2", "Find window", () =>
            {
                var choices = procs.Where(item => item.HasWindow && item.Title is { Length: > 0 })
                    .OrderBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
                if (choices.Length == 0) { w.Notify("There are no app windows in the current snapshot."); return; }
                var menu = w.AcrylicMenu();
                foreach (var item in choices)
                    menu.Items.Add(MenuAction($"{item.Title} ({item.Pid})", () => RevealWindowProcess(item.Pid), null, null));
                menu.PlacementTarget = button;
                menu.Placement = PlacementMode.Bottom;
                menu.IsOpen = true;
            });
            button.ToolTip = "Drag to a window to locate its process. Click to choose from open windows.";
            button.Margin = new Thickness(0);
            Point? origin = null;
            Cursor? previousCursor = null;
            var tracking = false;
            button.PreviewMouseLeftButtonDown += (_, args) => origin = args.GetPosition(button);
            button.PreviewMouseMove += (_, args) =>
            {
                if (tracking || origin is not { } start || args.LeftButton != MouseButtonState.Pressed) return;
                var at = args.GetPosition(button);
                if (Math.Abs(at.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(at.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                if (!button.CaptureMouse()) return;
                tracking = true;
                previousCursor = Mouse.OverrideCursor;
                Mouse.OverrideCursor = Cursors.Cross;
            };
            button.PreviewMouseLeftButtonUp += (_, args) =>
            {
                origin = null;
                if (!tracking) return;
                args.Handled = true;
                var pid = TaskManagerData.WindowProcessAtCursor();
                EndTracking();
                RevealWindowProcess(pid);
            };
            button.LostMouseCapture += (_, _) => EndTracking();
            button.Unloaded += (_, _) => EndTracking();
            return button;

            void EndTracking()
            {
                origin = null;
                if (!tracking) return;
                tracking = false;
                Mouse.OverrideCursor = previousCursor;
                if (button.IsMouseCaptured) button.ReleaseMouseCapture();
            }
        }

        void RevealWindowProcess(int pid)
        {
            var item = procs.FirstOrDefault(process => process.Pid == pid);
            if (item == null) { w.Notify("That window's process is no longer in the current snapshot."); return; }
            if (tab != "Processes") Select("Processes");
            search.Clear();
            var key = ProcessKey("p", item);
            if (w.prefs.TaskManagerProcessView == "Process tree")
                foreach (var parent in new TaskManagerProcessTree(procs).Ancestors(pid)) collapsedProcesses.Remove(ProcessKey("p", parent));
            else if (w.prefs.TaskManagerProcessView != "List")
            {
                collapsedGroups.Remove("h:" + item.Group);
                var appKey = "g:" + item.Group + ":" + item.GroupKey;
                if (procs.Count(process => process.Group == item.Group && process.GroupKey == item.GroupKey) > 1) expandedApps.Add(appKey);
                else key = appKey;
            }
            RefreshProcesses();
            processTable?.Select(key);
            processTable?.ShowSelection();
            processTable?.Root.Focus();
        }

        static string MemoryPriorityName(uint priority) => priority is >= 1 and <= 5 ? ProcessMemoryPriorities[priority - 1] : "";

        void SetMemoryPriority(TaskProcess[] items, uint priority)
        {
            var changed = items.Count(item => TaskManagerData.SetCurrentMemoryPriority(item, priority));
            ReportProcessChange("Changed memory priority", changed, items.Length);
            Tick();
        }

        internal bool HandleWindowKey(Key key, ModifierKeys modifiers)
        {
            var ctrl = modifiers.HasFlag(ModifierKeys.Control);
            var shift = modifiers.HasFlag(ModifierKeys.Shift);
            var alt = modifiers.HasFlag(ModifierKeys.Alt);
            if (modifiers == ModifierKeys.Control && key == Key.F)
            {
                if (!search.IsVisible) return false;
                search.Focus();
                search.SelectAll();
                return true;
            }
            if (ctrl && !alt && key == Key.Tab)
            {
                var pages = Tabs.Select(item => item.Id).Append("Settings").ToArray();
                var index = Math.Max(0, Array.IndexOf(pages, tab));
                Select(pages[(index + (shift ? -1 : 1) + pages.Length) % pages.Length]);
                return true;
            }
            if (modifiers == ModifierKeys.Control && key is >= Key.D1 and <= Key.D9)
            {
                var index = (int)(key - Key.D1);
                if (index >= Tabs.Length) return false;
                Select(Tabs[index].Id);
                return true;
            }

            var table = tab == "Details" ? detailsTable : tab == "Processes" ? processTable : null;
            if (table == null) return false;
            if (modifiers == ModifierKeys.Alt && key == Key.E)
            {
                EndSelected(tree: false);
                return true;
            }
            if (!table.Root.IsKeyboardFocusWithin) return false;
            if (modifiers == ModifierKeys.Control && key == Key.A) table.SelectAll();
            else if (modifiers == ModifierKeys.Control && key == Key.C) CopyProcessRows(table.SelectedRows);
            else if (key == Key.Delete && !ctrl && !alt) EndSelected(tree: false, confirmBatch: !shift);
            else if (modifiers == ModifierKeys.None && key == Key.Escape) table.Select(null);
            else return false;
            return true;
        }

        void CopyProcessRows(IEnumerable<TmRow> rows)
        {
            static string SingleLine(string text) => text.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
            var text = string.Join(Environment.NewLine, rows.Select(row => string.Join("\t", row.Cells.Select(SingleLine))));
            if (text.Length == 0) return;
            try { Clipboard.SetText(text); w.Notify("Process rows copied."); }
            catch (ExternalException) { w.Notify("Windows could not open the clipboard."); }
        }

        void SetEfficiencyRule(TaskProcess item)
        {
            if (item.Path == null) return;
            var rules = w.prefs.TaskManagerEfficiencyRules;
            if (rules.Remove(item.Path))
            {
                w.Notify($"Fylr will stop applying the efficiency rule for {item.Name}.");
            }
            else
            {
                rules.Add(item.Path);
                processedEfficiencyRules.Clear();
                ApplyRememberedEfficiencyRules();
                w.Notify($"Fylr will apply efficiency mode to {item.Name} while Task Manager is monitoring processes.");
            }
            w.Save();
        }

        void ApplyRememberedEfficiencyRules()
        {
            var rules = w.prefs.TaskManagerEfficiencyRules;
            if (rules.Count == 0) { processedEfficiencyRules.Clear(); return; }
            var running = new HashSet<(int Pid, long Started)>();
            foreach (var item in procs)
            {
                if (item.Path == null || !rules.Contains(item.Path)) continue;
                var identity = (item.Pid, TaskManagerData.StartIdentity(item));
                if (identity.Item2 <= 0) continue;
                running.Add(identity);
                if (processedEfficiencyRules.Add(identity) && !item.Efficient)
                    TaskManagerData.SetCurrentEfficiency(item, on: true, changePriority: false);
            }
            processedEfficiencyRules.IntersectWith(running);
        }
    }
}
