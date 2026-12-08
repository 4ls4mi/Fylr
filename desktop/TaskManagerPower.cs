using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    sealed partial class TaskManagerPage
    {
        const string RuleGroup = "Fylr Task Manager";
        record BlockRule(string Name, string Program);
        record UploadRule(string Name, string App, long Bits);

        List<BlockRule> blockRules = [];
        List<UploadRule> uploadRules = [];
        Dictionary<string, string> permanentPriorities = new(StringComparer.OrdinalIgnoreCase);
        List<LimitRecord> limitRecords = [];
        Task? rulesRead;
        DateTime rulesAt = DateTime.MinValue;

        bool IsBlocked(string? path) => path != null && blockRules.Any(rule => string.Equals(rule.Program, path, StringComparison.OrdinalIgnoreCase));
        UploadRule? UploadFor(string? path) => path == null ? null : uploadRules.FirstOrDefault(rule => string.Equals(rule.App, Path.GetFileName(path), StringComparison.OrdinalIgnoreCase) || string.Equals(rule.App, path, StringComparison.OrdinalIgnoreCase));

        Task LoadRules() => rulesRead is { IsCompleted: false } pending ? pending : rulesRead = ReadRules();

        async Task ReadRules()
        {
            try
            {
                var blocks = JsonRows(await ReadPowerShell($"Get-NetFirewallRule -Group '{RuleGroup}' -ErrorAction SilentlyContinue | ForEach-Object {{ $f = $_ | Get-NetFirewallApplicationFilter; [pscustomobject]@{{ Name=$_.DisplayName; Program=[string]$f.Program }} }} | ConvertTo-Json -Compress"));
                blockRules = blocks.Select(row => new BlockRule(Field(row, "Name"), Field(row, "Program"))).GroupBy(rule => rule.Program, StringComparer.OrdinalIgnoreCase).Select(group => group.First()).ToList();
                var uploads = JsonRows(await ReadPowerShell("Get-NetQosPolicy -ErrorAction SilentlyContinue | Where-Object { $_.Name -like 'Fylr limit*' } | ForEach-Object { [pscustomobject]@{ Name=$_.Name; App=[string]$_.AppPathNameMatchCondition; Rate=[string]$_.ThrottleRateActionBitsPerSecond } } | ConvertTo-Json -Compress"));
                uploadRules = uploads.Select(row => new UploadRule(Field(row, "Name"), Field(row, "App"), long.TryParse(Field(row, "Rate"), out var bits) ? bits : 0)).ToList();
            }
            catch (Exception error) when (error is IOException or Win32Exception or JsonException) { }
            (permanentPriorities, limitRecords) = await Task.Run(() => (TaskManagerLimits.ReadPermanentPriorities(),
                TaskManagerLimits.ReadRecords().Where(record => ProcessAlive(record.Pid) && StartedMatches(record)).ToList()));
            rulesAt = DateTime.UtcNow;
            if (tab == "Limits") RefreshLimits();
        }

        bool StartedMatches(LimitRecord record)
        {
            try { using var process = Process.GetProcessById(record.Pid); return Math.Abs((process.StartTime - record.Started).TotalSeconds) < 3; }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception) { return false; }
        }

        // ---- Menu entries ----

        void AddPowerEntries(ContextMenu menu, TaskProcess[] items, TaskProcess lead)
        {
            var limits = MenuEntry("Limits", "");
            limits.Items.Add(new MenuItem { Header = "Loading limits…", IsEnabled = false });
            limits.SubmenuOpened += async (_, e) =>
            {
                if (!ReferenceEquals(e.OriginalSource, limits)) return;
                var refreshChecks = BuildLimitEntries(limits, lead);
                if (rulesAt != DateTime.MinValue) return;
                await LoadRules();
                if (limits.IsSubmenuOpen) refreshChecks();
            };
            menu.Items.Add(limits);
            menu.Items.Add(MenuAction("Show network connections…", () => ShowConnections(items), null, ""));
            menu.Items.Add(MenuAction("Show loaded modules…", () => ShowModules(lead), null, ""));
            menu.Items.Add(MenuAction("Copy command line", () => CopyCommandLine(lead), null, ""));
            menu.Items.Add(MenuAction("End all with this name", () => EndAllNamed(lead), null, ""));
        }

        Action BuildLimitEntries(MenuItem limits, TaskProcess lead)
        {
            limits.Items.Clear();
            var path = lead.Path;
            var block = CheckedMenu("Block internet access", false, () => BlockInternet(lead, !IsBlocked(path)));
            limits.Items.Add(block);
            var uploadMenu = MenuEntry("Limit upload speed", "");
            var uploadChoices = new Dictionary<long, MenuItem>();
            foreach (var (label, bits) in new[] { ("256 Kbps", 256_000L), ("1 Mbps", 1_000_000L), ("5 Mbps", 5_000_000L), ("20 Mbps", 20_000_000L) })
            {
                var choice = CheckedMenu(label, false, () => LimitUpload(lead, bits));
                uploadChoices.Add(bits, choice);
                uploadMenu.Items.Add(choice);
            }
            uploadMenu.Items.Add(MenuAction("Custom…", () => CustomUpload(lead), null, ""));
            uploadMenu.Items.Add(MenuAction("Remove the limit", () => LimitUpload(lead, 0), null, ""));
            limits.Items.Add(uploadMenu);
            var download = DownloadLimits.For(lead.GroupKey);
            var downloadMenu = MenuEntry("Limit download speed", "");
            foreach (var (label, bits) in new[] { ("256 Kbps", 256_000L), ("1 Mbps", 1_000_000L), ("5 Mbps", 5_000_000L), ("20 Mbps", 20_000_000L), ("50 Mbps", 50_000_000L) })
                downloadMenu.Items.Add(CheckedMenu(label, download?.BytesPerSecond * 8 == bits, () => SetDownload(lead, bits)));
            downloadMenu.Items.Add(MenuAction("Custom…", () => CustomDownload(lead), null, ""));
            downloadMenu.Items.Add(MenuAction("Remove the limit", () => SetDownload(lead, 0), null, ""));
            limits.Items.Add(downloadMenu);
            var cpu = MenuEntry("Limit CPU use", "");
            foreach (var percent in new[] { 10, 25, 50, 75 })
                cpu.Items.Add(MenuAction(percent + "% of the CPU", () => CapCpu(lead, percent), null, null));
            cpu.Items.Add(MenuAction("Remove the limit", () => CapCpu(lead, 0), null, ""));
            limits.Items.Add(cpu);
            var memory = MenuEntry("Limit memory", "");
            foreach (var (label, megabytes) in new[] { ("512 MB", 512), ("1 GB", 1024), ("2 GB", 2048), ("4 GB", 4096) })
                memory.Items.Add(MenuAction(label, () => CapMemory(lead, megabytes), null, null));
            memory.Items.Add(MenuAction("Remove the limit", () => CapMemory(lead, 0), null, ""));
            limits.Items.Add(memory);
            var always = MenuEntry("Always run with this priority", "");
            var priorities = new Dictionary<string, MenuItem>(StringComparer.Ordinal);
            foreach (var level in new[] { "Low", "Below normal", "Normal", "Above normal", "High" })
            {
                var choice = CheckedMenu(level, false, () => PermanentPriority(lead, level));
                priorities.Add(level, choice);
                always.Items.Add(choice);
            }
            always.Items.Add(MenuAction("Stop remembering", () => PermanentPriority(lead, null), null, ""));
            limits.Items.Add(always);
            RefreshChecks();
            return RefreshChecks;

            void RefreshChecks()
            {
                block.IsChecked = IsBlocked(path);
                var upload = UploadFor(path);
                foreach (var (bits, choice) in uploadChoices) choice.IsChecked = upload?.Bits == bits;
                permanentPriorities.TryGetValue(Path.GetFileName(path ?? ""), out var saved);
                foreach (var (level, choice) in priorities) choice.IsChecked = saved == level;
            }
        }

        async Task<bool> RunElevated(string script, string title, string subject, string explanation, string action)
        {
            if (!w.ConfirmWindowsChange("Fylr.TaskManager", title, subject, explanation, action)) return false;
            try { return await RunNetworkPowerShell(script) == 0; }
            catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error)) { w.Notify(ManagementOperationFailure(error)); return false; }
        }

        async void BlockInternet(TaskProcess item, bool block)
        {
            if (item.Path == null) { w.Notify("Windows did not give Fylr this app's location."); return; }
            var exe = Path.GetFileName(item.Path);
            var path = PowerShellQuote(item.Path);
            var script = block
                ? $"foreach ($d in 'Outbound','Inbound') {{ New-NetFirewallRule -DisplayName ('Fylr block: {exe.Replace("'", "''")} (' + $d + ')') -Group '{RuleGroup}' -Direction $d -Program {path} -Action Block -Profile Any | Out-Null }}"
                : $"Get-NetFirewallRule -Group '{RuleGroup}' | Where-Object {{ ($_ | Get-NetFirewallApplicationFilter).Program -eq {path} }} | Remove-NetFirewallRule";
            var ok = await RunElevated(script, block ? "Block internet access" : "Allow internet access again", exe,
                block ? "Windows Firewall stops this app from sending or receiving anything over the network, including the Internet. You can undo it from this menu or the App limits page." : "The firewall rule Fylr added for this app is removed.", block ? "Block" : "Allow");
            w.Notify(ok ? (block ? exe + " is blocked from the network." : exe + " can use the network again.") : "Windows could not change the firewall.");
            if (ok) await LoadRules();
        }

        async void LimitUpload(TaskProcess item, long bits)
        {
            if (item.Path == null) { w.Notify("Windows did not give Fylr this app's location."); return; }
            var exe = Path.GetFileName(item.Path);
            var name = PowerShellQuote("Fylr limit: " + exe);
            var script = bits > 0
                ? $"Get-NetQosPolicy -Name {name} -ErrorAction SilentlyContinue | Remove-NetQosPolicy -Confirm:$false; New-NetQosPolicy -Name {name} -AppPathNameMatchCondition {PowerShellQuote(exe)} -ThrottleRateActionBitsPerSecond {bits} | Out-Null"
                : $"Get-NetQosPolicy -Name {name} -ErrorAction SilentlyContinue | Remove-NetQosPolicy -Confirm:$false";
            var ok = await RunElevated(script, bits > 0 ? "Limit upload speed" : "Remove the upload limit", exe,
                bits > 0 ? $"Windows caps what {exe} can send to about {Bits(bits)}. Downloads are not limited, because Windows only shapes outgoing traffic." : "The upload limit for this app is removed.", bits > 0 ? "Limit" : "Remove");
            w.Notify(ok ? (bits > 0 ? $"{exe} can upload at {Bits(bits)} at most." : "Upload limit removed.") : "Windows could not change the limit.");
            if (ok) await LoadRules();
        }

        void CustomUpload(TaskProcess item)
        {
            var text = w.Prompt("Limit upload speed", "Maximum upload speed in megabits per second, for example 2.5", "2", "Limit");
            if (text == null) return;
            if (!double.TryParse(text.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out var megabits) || megabits < 0.05 || megabits > 10000) { w.Notify("Enter a number between 0.05 and 10000."); return; }
            LimitUpload(item, (long)(megabits * 1_000_000));
        }

        void Remember(TaskProcess item, int cpu, int memory)
        {
            var records = TaskManagerLimits.ReadRecords().Where(record => record.Pid != item.Pid).ToList();
            var existing = TaskManagerLimits.ReadRecords().FirstOrDefault(record => record.Pid == item.Pid);
            var next = new LimitRecord(item.Pid, item.Name, cpu >= 0 ? cpu : existing?.CpuPercent ?? 0, memory >= 0 ? memory : existing?.MemoryMegabytes ?? 0, item.Started);
            if (next.CpuPercent > 0 || next.MemoryMegabytes > 0) records.Add(next);
            TaskManagerLimits.WriteRecords(records);
            limitRecords = records.Where(record => ProcessAlive(record.Pid)).ToList();
        }

        void CapCpu(TaskProcess item, int percent)
        {
            var error = TaskManagerLimits.SetCpuCap(item.Pid, percent);
            if (error != null) { w.Notify(error); return; }
            Remember(item, percent, -1);
            w.Notify(percent > 0 ? $"{item.Name} can use at most {percent}% of the CPU." : "CPU limit removed.");
        }

        void CapMemory(TaskProcess item, int megabytes)
        {
            if (megabytes > 0 && !w.ConfirmAction("Limit memory", $"Limit {item.Name} to {Megabytes(megabytes * 1048576L)}?", "If the app needs more it may fail to allocate memory and crash. Unsaved data in it can be lost.", "Limit", "", destructive: true)) return;
            var error = TaskManagerLimits.SetMemoryCap(item.Pid, megabytes);
            if (error != null) { w.Notify(error); return; }
            Remember(item, -1, megabytes);
            w.Notify(megabytes > 0 ? $"{item.Name} is limited to {Megabytes(megabytes * 1048576L)}." : "Memory limit removed.");
        }

        async void PermanentPriority(TaskProcess item, string? level)
        {
            if (item.Path == null) return;
            var exe = Path.GetFileName(item.Path);
            var ok = await RunElevated(TaskManagerLimits.PermanentPriorityScript(exe, level), level == null ? "Stop remembering the priority" : "Always run with this priority", exe,
                level == null ? "New copies of this app start with Windows' normal priority again." : $"Every time {exe} starts, Windows runs it at {level.ToLowerInvariant()} priority.", level == null ? "Remove" : "Remember");
            w.Notify(ok ? (level == null ? "Priority is no longer remembered." : $"{exe} will always start at {level.ToLowerInvariant()} priority.") : "Windows could not save the priority.");
            if (ok) await LoadRules();
        }

        // ---- Download limits: the network driver, or an approximate pause-based throttle ----

        void CustomDownload(TaskProcess item)
        {
            var text = w.Prompt("Limit download speed", "Maximum download speed in megabits per second, for example 8", "8", "Limit");
            if (text == null) return;
            if (!double.TryParse(text.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out var megabits) || megabits < 0.05 || megabits > 10000) { w.Notify("Enter a number between 0.05 and 10000."); return; }
            SetDownload(item, (long)(megabits * 1_000_000));
        }

        async void SetDownload(TaskProcess item, long bits)
        {
            var name = ProcessLabel(item);
            if (bits == 0)
            {
                await DownloadLimits.Remove(item.GroupKey);
                w.Notify("Download limit removed.");
                if (tab == "Limits") RefreshLimits();
                return;
            }
            var pids = procs.Where(other => string.Equals(other.GroupKey, item.GroupKey, StringComparison.OrdinalIgnoreCase)).Select(other => other.Pid).ToArray();
            var bytes = bits / 8;
            if (DownloadLimits.All.Count == 0 && !w.ConfirmAction("Limit download speed", $"Limit {name} to {Bits(bits)}?",
                "Windows can only slow what an app sends. To slow what it receives, Fylr starts a helper with administrator rights that uses the open-source WinDivert network driver to hold incoming data back. The limit lasts until you close Fylr.", "Limit", "")) return;
            w.Notify("Starting the network driver…");
            var failure = await DownloadLimits.TryDriver(item.GroupKey, name, bytes, pids);
            if (failure == null) { w.Notify($"{name} can download at {Bits(bits)} at most."); if (tab == "Limits") RefreshLimits(); return; }
            w.ShowActionMessage("Limit download speed", failure + " Upload limits and blocking an app's internet access do not need the driver.");
        }

        // ---- Information dialogs ----

        void ShowText(string title, string subtitle, Func<string, string> build, string initial = "")
        {
            var box = new TextBox
            {
                IsReadOnly = true, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, TextWrapping = TextWrapping.NoWrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, AcceptsReturn = true,
                BorderThickness = new Thickness(0), Background = Brushes.Transparent, Margin = new Thickness(0, 6, 0, 0)
            };
            box.SetResourceReference(Control.ForegroundProperty, "FylrThemeText");
            var filter = new TextBox { Height = 32, Padding = new Thickness(9, 4, 9, 4), Text = initial, VerticalContentAlignment = VerticalAlignment.Center };
            filter.SetResourceReference(Control.BackgroundProperty, "FylrFieldFill");
            filter.SetResourceReference(Control.BorderBrushProperty, "FylrFieldEdge");
            filter.SetResourceReference(Control.ForegroundProperty, "FylrThemeText");
            filter.ToolTip = "Filter";
            void Update() => box.Text = build(filter.Text.Trim());
            filter.TextChanged += (_, _) => Update();
            Update();
            var top = new StackPanel { Margin = new Thickness(18, 12, 18, 0) };
            top.Children.Add(Text(subtitle, 12.5, Muted));
            var host = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            DockPanel.SetDock(filter, Dock.Top);
            host.Children.Add(filter);
            host.Children.Add(box);
            top.Children.Add(host);
            var content = new DockPanel();
            Window? dialog = null;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var copy = w.PickerAction("", "Copy", () => { try { Clipboard.SetText(box.Text); w.Notify("Copied."); } catch (System.Runtime.InteropServices.ExternalException) { } });
            copy.Margin = new Thickness(0, 0, 8, 0);
            var close = w.PickerAction("", "Close", () => dialog!.Close());
            close.IsCancel = true;
            buttons.Children.Add(copy);
            buttons.Children.Add(close);
            Put(content, PickerBand(buttons, "FylrPickerFooterFill", new Thickness(0, 1, 0, 0), Box(16, 10)), Dock.Bottom);
            Put(content, top);
            dialog = w.PickerWindow(title, content, 820, 560, w, resizable: true);
            dialog.Show();
        }

        void ShowConnections(TaskProcess[] items)
        {
            var pids = items.Select(item => item.Pid).ToHashSet();
            var name = items.Length == 1 ? ProcessLabel(items[0]) : ProcessLabel(items[0]) + " and " + (items.Length - 1) + " more";
            ShowText("Network connections", name + " · who this app is talking to right now", filter =>
            {
                var lines = conns.Where(item => pids.Contains(item.Pid)).Where(item => filter.Length == 0 || item.Remote.Contains(filter, StringComparison.OrdinalIgnoreCase) || item.Local.Contains(filter, StringComparison.OrdinalIgnoreCase) || item.State.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(item => item.State == "Established" ? 0 : 1).ThenBy(item => item.Remote).ToList();
                if (lines.Count == 0) return "No open connections.";
                var text = new StringBuilder();
                text.AppendLine($"{"Protocol",-9}{"Local address",-30}{"Remote address",-40}State");
                foreach (var line in lines) text.AppendLine($"{line.Protocol,-9}{line.Local,-30}{line.Remote,-40}{line.State}");
                return text.ToString();
            });
        }

        void ShowModules(TaskProcess item)
        {
            List<(string Name, string Path)> modules = [];
            try
            {
                using var process = Process.GetProcessById(item.Pid);
                foreach (ProcessModule module in process.Modules) modules.Add((module.ModuleName, module.FileName));
            }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException or ArgumentException or NotSupportedException)
            {
                w.Notify("Windows would not list this process's modules. It may be protected or need administrator rights.");
                return;
            }
            ShowText("Loaded modules", ProcessLabel(item) + " · " + modules.Count + " files loaded", filter =>
            {
                var lines = modules.Where(module => filter.Length == 0 || module.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) || module.Path.Contains(filter, StringComparison.OrdinalIgnoreCase)).OrderBy(module => module.Name, StringComparer.OrdinalIgnoreCase);
                var text = new StringBuilder();
                foreach (var module in lines) text.AppendLine($"{module.Name,-40}{module.Path}");
                return text.Length == 0 ? "No matching modules." : text.ToString();
            });
        }

        async void CopyCommandLine(TaskProcess item)
        {
            try
            {
                var text = (await ReadPowerShell($"(Get-CimInstance Win32_Process -Filter 'ProcessId={item.Pid}').CommandLine")).Trim();
                if (text.Length == 0) { w.Notify("Windows did not return a command line for this process."); return; }
                Clipboard.SetText(text);
                w.Notify("Command line copied.");
            }
            catch (Exception error) when (error is IOException or Win32Exception or System.Runtime.InteropServices.ExternalException) { w.Notify("Windows could not read the command line."); }
        }

        void EndAllNamed(TaskProcess item)
        {
            var same = procs.Where(other => string.Equals(other.Name, item.Name, StringComparison.OrdinalIgnoreCase) && other.Pid > 4).ToArray();
            if (same.Length == 0) return;
            if (!w.ConfirmAction("End all", $"End all {same.Length} “{item.Name}” processes?", "Every process with this name is ended. Unsaved data in them is lost.", "End all", "", destructive: true)) return;
            EndTask(same, tree: false);
        }

        // ---- App limits tab ----

        readonly StackPanel limitsPanel = new();

        FrameworkElement BuildLimitsTab()
        {
            _ = LoadRules();
            return new ScrollViewer { Content = limitsPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
        }

        void RefreshLimits()
        {
            if ((DateTime.UtcNow - rulesAt).TotalSeconds > 30) _ = LoadRules();
            limitsPanel.Children.Clear();
            Border Section(string title, string empty, IEnumerable<(string Name, string Detail, Action Remove)> rows)
            {
                var stack = new StackPanel();
                stack.Children.Add(Text(title, 14, ink, FontWeights.SemiBold));
                var any = false;
                foreach (var (name, detail, remove) in rows)
                {
                    any = true;
                    var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
                    var button = w.Capsule("", "Remove", remove);
                    DockPanel.SetDock(button, Dock.Right);
                    row.Children.Add(button);
                    var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                    text.Children.Add(Text(name, 13, ink, FontWeights.SemiBold));
                    text.Children.Add(Text(detail, 11.5, muted));
                    row.Children.Add(text);
                    stack.Children.Add(row);
                }
                if (!any) { var none = Text(empty, 12.5, muted); none.Margin = new Thickness(0, 6, 0, 0); stack.Children.Add(none); }
                return new Border { Child = stack, Padding = new Thickness(16), CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 0, 0, 12), Background = Solid("#FFFFFF", 10), BorderBrush = edge, BorderThickness = new Thickness(1), MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Stretch };
            }
            var note = Text("Everything you limit from the Task Manager shows up here, so you can see it and undo it.", 12.5, muted);
            note.Margin = new Thickness(0, 0, 0, 12);
            limitsPanel.Children.Add(note);
            limitsPanel.Children.Add(Section("Blocked from the network", "No app is blocked.", blockRules.Select(rule => (Path.GetFileName(rule.Program), rule.Program, (Action)(async () =>
            {
                var script = $"Get-NetFirewallRule -Group '{RuleGroup}' | Where-Object {{ ($_ | Get-NetFirewallApplicationFilter).Program -eq {PowerShellQuote(rule.Program)} }} | Remove-NetFirewallRule";
                if (await RunElevated(script, "Allow internet access again", Path.GetFileName(rule.Program), "The firewall rule Fylr added for this app is removed.", "Allow")) await LoadRules();
            })))));
            limitsPanel.Children.Add(Section("Download speed limits (until Fylr closes)", "No app has a download limit.", DownloadLimits.All.Select(limit => (limit.Name, "Down to " + Bits(limit.BytesPerSecond * 8) + "  ·  network driver", (Action)(async () =>
            {
                await DownloadLimits.Remove(limit.GroupKey);
                w.Notify("Download limit removed.");
                RefreshLimits();
            })))));
            limitsPanel.Children.Add(Section("Upload speed limits", "No app has an upload limit.", uploadRules.Select(rule => (rule.App, "Up to " + Bits(rule.Bits), (Action)(async () =>
            {
                if (await RunElevated($"Remove-NetQosPolicy -Name {PowerShellQuote(rule.Name)} -Confirm:$false", "Remove the upload limit", rule.App, "The upload limit for this app is removed.", "Remove")) await LoadRules();
            })))));
            limitsPanel.Children.Add(Section("CPU and memory limits (running now)", "No running app has a CPU or memory limit.", limitRecords.Select(record => (record.Exe,
                string.Join("  ·  ", new[] { record.CpuPercent > 0 ? "CPU up to " + record.CpuPercent + "%" : "", record.MemoryMegabytes > 0 ? "Memory up to " + Megabytes(record.MemoryMegabytes * 1048576L) : "" }.Where(part => part.Length > 0)),
                (Action)(() =>
                {
                    TaskManagerLimits.SetCpuCap(record.Pid, 0);
                    TaskManagerLimits.SetMemoryCap(record.Pid, 0);
                    TaskManagerLimits.WriteRecords(TaskManagerLimits.ReadRecords().Where(other => other.Pid != record.Pid).ToList());
                    limitRecords = limitRecords.Where(other => other.Pid != record.Pid).ToList();
                    w.Notify("Limits removed from " + record.Exe + ".");
                    RefreshLimits();
                })))));
            limitsPanel.Children.Add(Section("Remembered priorities", "No app has a remembered priority.", permanentPriorities.Select(pair => (pair.Key, "Always starts at " + pair.Value.ToLowerInvariant() + " priority", (Action)(async () =>
            {
                if (await RunElevated(TaskManagerLimits.PermanentPriorityScript(pair.Key, null), "Stop remembering the priority", pair.Key, "New copies of this app start with Windows' normal priority again.", "Remove")) await LoadRules();
            })))));
        }
    }
}
