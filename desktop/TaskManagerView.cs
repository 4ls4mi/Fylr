using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Fylr;

// Fylr's Task Manager: every tab of the Windows Task Manager in Fylr's interface, plus extras.
sealed partial class FylrWindow
{
    FrameworkElement BuildTaskManagerPage() => new TaskManagerPage(this).Root;

    static SolidColorBrush Solid(string hex, byte alpha = 255)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex);
        var brush = new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
        brush.Freeze();
        return brush;
    }

    sealed partial class TaskManagerPage
    {
        readonly FylrWindow w;
        public readonly Grid Root = new();
        readonly ContentControl body = new();
        readonly StackPanel rail = new();
        readonly Dictionary<string, Border> railButtons = new();
        readonly Dictionary<string, FrameworkElement> tabs = new();
        readonly TextBlock heading;
        readonly StackPanel actions = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBox search = new();
        Grid searchHost = new();
        readonly DispatcherTimer timer = new();
        string tab = "Processes";
        bool sampling, loaded, paused;
        int tick;

        // Latest numbers
        List<TaskProcess> procs = [];
        TaskSystem? sys;
        List<TaskDisk> disks = [];
        List<TaskNetwork> nets = [];
        List<TaskGpu> gpus = [];
        List<NetConnection> conns = [];
        Dictionary<int, int> connectionCount = new();
        readonly Dictionary<string, List<double>> history = new();
        readonly HashSet<string> expandedApps = new();
        readonly HashSet<string> collapsedGroups = new();

        // Tables
        TmTable? processTable, detailsTable;
        string? selectedPid;

        static readonly (string Id, string Label, string Glyph)[] Tabs =
        [
            ("Processes", "Processes", ""), ("Performance", "Performance", ""), ("History", "App history", ""),
            ("Startup", "Startup apps", ""), ("Users", "Users", ""), ("Details", "Details", ""), ("Services", "Services", ""), ("Limits", "App limits", "\uE72E")
        ];

        readonly Brush ink = Ink, muted = Muted, faint = Faint, edge = Edge;
        readonly Brush accent;
        readonly Brush hover, selected;

        public TaskManagerPage(FylrWindow window)
        {
            w = window;
            accent = Violet;
            hover = Solid("#FFFFFF", 14);
            selected = Solid("#FFFFFF", 30);
            Root.Margin = new Thickness(26, 0, 26, 16);
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
            Root.ColumnDefinitions.Add(new ColumnDefinition());
            Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Root.RowDefinitions.Add(new RowDefinition());

            // Header: title, search and the actions of the current tab.
            var top = new DockPanel { Margin = new Thickness(0, 4, 0, 12), LastChildFill = true };
            Grid.SetColumnSpan(top, 2);
            heading = Text("Task Manager", 23, Ink, FontWeights.SemiBold);
            heading.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(heading, Dock.Left);
            top.Children.Add(heading);
            DockPanel.SetDock(actions, Dock.Right);
            top.Children.Add(actions);
            search.Height = 34;
            search.Width = 230;

            search.Padding = new Thickness(11, 5, 11, 5);
            search.VerticalContentAlignment = VerticalAlignment.Center;
            search.HorizontalAlignment = HorizontalAlignment.Left;
            search.SetResourceReference(Control.BackgroundProperty, "FylrFieldFill");
            search.SetResourceReference(Control.BorderBrushProperty, "FylrFieldEdge");
            search.SetResourceReference(Control.ForegroundProperty, "FylrThemeText");
            search.ToolTip = "Search by name, PID or publisher";
            AutomationProperties.SetName(search, "Search the Task Manager");
            search.TextChanged += (_, _) => Refresh();
            var hint = Text("Search", 12.5, faint);
            hint.IsHitTestVisible = false;
            hint.Margin = new Thickness(12, 0, 0, 0);
            hint.VerticalAlignment = VerticalAlignment.Center;
            hint.HorizontalAlignment = HorizontalAlignment.Left;
            search.TextChanged += (_, _) => hint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            searchHost = new Grid { Margin = new Thickness(18, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
            searchHost.Children.Add(search);
            searchHost.Children.Add(hint);
            search.Margin = new Thickness(0);
            search.Margin = new Thickness(0);
            top.Children.Add(searchHost);
            Root.Children.Add(top);
            // One-time offer: send every "open Task Manager" request on this PC to Fylr.
            if (TaskManagerReplacement.CanManage(w) && !TaskManagerReplacement.IsEnabled() && !w.prefs.TaskManagerOfferDismissed)
            {
                var offer = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 12), Background = Solid("#FFFFFF", 16), BorderBrush = edge, BorderThickness = new Thickness(1) };
                Grid.SetRow(offer, 1);
                Grid.SetColumnSpan(offer, 2);
                var line = new DockPanel();
                var buttons = new StackPanel { Orientation = Orientation.Horizontal };
                DockPanel.SetDock(buttons, Dock.Right);
                var use = w.Capsule("", "Use Fylr", async () =>
                {
                    if (await w.SetTaskManagerReplacement(true)) { offer.Visibility = Visibility.Collapsed; w.Notify("Fylr is now your Task Manager."); }
                });
                var later = w.Capsule("", "Not now", () => { w.prefs.TaskManagerOfferDismissed = true; w.Save(); offer.Visibility = Visibility.Collapsed; });
                later.Margin = new Thickness(8, 0, 0, 0);
                buttons.Children.Add(use);
                buttons.Children.Add(later);
                line.Children.Add(buttons);
                var message = Text("Open this Task Manager from anywhere: the taskbar menu, Ctrl+Shift+Esc and Ctrl+Alt+Del. Windows asks you to approve it once.", 12.5, ink);
                message.VerticalAlignment = VerticalAlignment.Center;
                message.TextWrapping = TextWrapping.Wrap;
                line.Children.Add(message);
                offer.Child = line;
                Root.Children.Add(offer);
            }

            // Rail
            var railHost = new Border { Margin = new Thickness(0, 0, 18, 0) };
            Grid.SetRow(railHost, 2);
            var railPanel = new DockPanel();
            foreach (var (id, label, glyph) in Tabs) rail.Children.Add(RailButton(id, label, glyph));
            DockPanel.SetDock(rail, Dock.Top);
            railPanel.Children.Add(rail);
            var settings = RailButton("Settings", "Settings", "");
            DockPanel.SetDock(settings, Dock.Bottom);
            settings.VerticalAlignment = VerticalAlignment.Bottom;
            railPanel.Children.Add(settings);
            railHost.Child = railPanel;
            Root.Children.Add(railHost);

            Grid.SetRow(body, 2);
            Grid.SetColumn(body, 1);
            body.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            body.VerticalContentAlignment = VerticalAlignment.Stretch;
            Root.Children.Add(body);

            tab = Environment.GetEnvironmentVariable("FYLR_TM_TAB") is { Length: > 0 } forced ? forced : w.prefs.TaskManagerTab is { Length: > 0 } saved && (Tabs.Any(item => item.Id == saved) || saved == "Settings") ? saved : "Processes";
            timer.Tick += (_, _) => Tick();
            Root.Loaded += (_, _) =>
            {
                if (loaded) return;
                loaded = true;
                ApplySpeed();
                Select(tab, remember: false);
                timer.Start();
                if (w.visualTest) SampleNow(); else Tick();
            };
            Root.Unloaded += (_, _) => { loaded = false; timer.Stop(); SaveHistory(); };
        }

        Border RailButton(string id, string label, string glyph)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 15, Foreground = muted, Width = 24, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = label, FontSize = 13.5, Foreground = ink, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) });
            var button = new Border
            {
                Child = row, Padding = new Thickness(12, 9, 12, 9), CornerRadius = new CornerRadius(9), Margin = new Thickness(0, 0, 0, 3),
                Background = Brushes.Transparent, Cursor = Cursors.Hand, Focusable = true
            };
            AutomationProperties.SetName(button, label);
            button.MouseLeftButtonUp += (_, _) => Select(id);
            button.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { Select(id); e.Handled = true; } };
            button.MouseEnter += (_, _) => { if (tab != id) button.Background = hover; };
            button.MouseLeave += (_, _) => { if (tab != id) button.Background = Brushes.Transparent; };
            railButtons[id] = button;
            return button;
        }

        void Select(string id, bool remember = true)
        {
            tab = id;
            if (remember) { w.prefs.TaskManagerTab = id; w.Save(); }
            foreach (var (key, button) in railButtons)
            {
                var on = key == id;
                button.Background = on ? selected : Brushes.Transparent;
                if (button.Child is StackPanel row && row.Children[0] is TextBlock glyph) glyph.Foreground = on ? accent : muted;
            }
            heading.Text = id switch { "History" => "App history", "Startup" => "Startup apps", "Limits" => "App limits", _ => id };
            searchHost.Visibility = id is "Processes" or "Details" or "Services" or "Startup" ? Visibility.Visible : Visibility.Collapsed;
            if (!tabs.TryGetValue(id, out var content)) tabs[id] = content = BuildTab(id);
            body.Content = content;
            BuildActions();
            Refresh();
        }

        FrameworkElement BuildTab(string id) => id switch
        {
            "Processes" => BuildProcessesTab(),
            "Performance" => BuildPerformanceTab(),
            "History" => BuildHistoryTab(),
            "Startup" => BuildStartupTab(),
            "Users" => BuildUsersTab(),
            "Details" => BuildDetailsTab(),
            "Services" => BuildServicesTab(),
            "Limits" => BuildLimitsTab(),
            _ => BuildSettingsTab()
        };

        Button HeaderButton(string glyph, string label, Action click, bool primary = false)
        {
            var button = w.Capsule(glyph, label, click);
            button.Margin = new Thickness(8, 0, 0, 0);
            if (primary) button.SetResourceReference(Control.BackgroundProperty, "FylrPickerPrimaryFill");
            return button;
        }

        void BuildActions()
        {
            actions.Children.Clear();
            var pause = HeaderButton(paused ? "" : "", paused ? "Resume updates" : "Pause updates", () => { paused = !paused; BuildActions(); if (!paused) Tick(); });
            switch (tab)
            {
                case "Processes":
                case "Details":
                    actions.Children.Add(HeaderButton("", "End task", () => EndSelected(tab == "Details"), primary: true));
                    actions.Children.Add(HeaderButton("", "Efficiency mode", () => ToggleEfficiency()));
                    break;
                case "Startup":
                    actions.Children.Add(HeaderButton("", "Enable or disable", ToggleStartup, primary: true));
                    break;
                case "Services":
                    actions.Children.Add(HeaderButton("", "Start", () => ServiceAction("Start")));
                    actions.Children.Add(HeaderButton("", "Stop", () => ServiceAction("Stop")));
                    actions.Children.Add(HeaderButton("", "Restart", () => ServiceAction("Restart")));
                    break;
                case "History":
                    actions.Children.Add(HeaderButton("", "Delete usage history", ResetHistory));
                    break;
            }
            actions.Children.Add(HeaderButton("", "Run new task", RunNewTask));
            actions.Children.Add(pause);
        }

        void ApplySpeed()
        {
            var speed = w.prefs.TaskManagerSpeed;
            timer.Interval = TimeSpan.FromMilliseconds(speed switch { "High" => 500, "Low" => 4000, _ => 1000 });
            paused = speed == "Paused";
        }

        // ---- Sampling ----

        // Screenshots are taken before the first background sample arrives, so capture mode samples twice right away.
        void SampleNow()
        {
            for (var pass = 0; pass < 2; pass++)
            {
                var (adapters, byProcess) = TaskManagerData.ReadGpu();
                procs = TaskManagerData.ReadProcesses(byProcess); sys = TaskManagerData.ReadSystem(); disks = TaskManagerData.ReadDisks();
                nets = TaskManagerData.ReadNetwork(w.prefs.TaskManagerVirtualAdapters); gpus = adapters; conns = TaskManagerLimits.ReadConnections();
                connectionCount = conns.Where(item => item.Protocol.StartsWith("TCP") && item.State is "Established" or "SYN sent" or "Close wait").GroupBy(item => item.Pid).ToDictionary(group => group.Key, group => group.Count());
                if (pass == 0) System.Threading.Thread.Sleep(600);
            }
            tick++;
            Record();
            Refresh();
        }

        void Tick()
        {
            if (!loaded || sampling || paused) return;
            sampling = true;
            // The first sample only lists the processes so the table appears at once; a full sample follows right away.
            var quick = sys == null;
            _ = Task.Run(() =>
            {
                try
                {
                    if (quick) return (TaskManagerData.ReadProcesses(null, quick: true), TaskManagerData.ReadSystem(), new List<TaskDisk>(),
                        new List<TaskNetwork>(), new List<TaskGpu>(), new List<NetConnection>());
                    var (adapters, byProcess) = TaskManagerData.ReadGpu();
                    var list = TaskManagerData.ReadProcesses(byProcess);
                    return (list, TaskManagerData.ReadSystem(), TaskManagerData.ReadDisks(), TaskManagerData.ReadNetwork(w.prefs.TaskManagerVirtualAdapters), adapters, TaskManagerLimits.ReadConnections());
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException or IOException) { return default; }
            }).ContinueWith(task =>
            {
                sampling = false;
                if (!loaded || task.IsFaulted || task.Result.Item1 == null) return;
                var (list, system, diskList, netList, gpuList, connectionList) = task.Result;
                procs = list; sys = system; disks = diskList; nets = netList; gpus = gpuList; conns = connectionList;
                connectionCount = connectionList.Where(item => item.Protocol.StartsWith("TCP") && item.State is "Established" or "SYN sent" or "Close wait").GroupBy(item => item.Pid).ToDictionary(group => group.Key, group => group.Count());
                tick++;
                if (DownloadLimits.All.Count > 0) _ = DownloadLimits.Sync(procs);
                Record();
                Refresh();
                if (quick) Tick();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        void Push(string key, double value, int capacity = 60)
        {
            if (!history.TryGetValue(key, out var list)) history[key] = list = [];
            list.Add(value);
            if (list.Count > capacity) list.RemoveRange(0, list.Count - capacity);
        }

        void Record()
        {
            if (sys == null) return;
            Push("cpu", sys.Cpu);
            for (var core = 0; core < sys.Cores.Length; core++) Push("core" + core, sys.Cores[core]);
            Push("mem", sys.MemoryTotal > 0 ? (sys.MemoryTotal - sys.MemoryAvailable) * 100d / sys.MemoryTotal : 0);
            foreach (var disk in disks) { Push("disk" + disk.Instance, disk.ActivePercent); Push("diskr" + disk.Instance, disk.ReadBytesPerSecond); Push("diskw" + disk.Instance, disk.WriteBytesPerSecond); }
            foreach (var net in nets) { Push("nets" + net.Id, net.SendBitsPerSecond); Push("netr" + net.Id, net.ReceiveBitsPerSecond); }
            foreach (var gpu in gpus) { Push("gpu" + gpu.Id, gpu.Utilization); Push("gpu3d" + gpu.Id, gpu.Engine3D); }
            TrackHistory();
        }

        void Refresh()
        {
            if (!loaded) return;
            switch (tab)
            {
                case "Processes": RefreshProcesses(); break;
                case "Details": RefreshDetails(); break;
                case "Performance": RefreshPerformance(); break;
                case "History": RefreshHistory(); break;
                case "Startup": RefreshStartup(); break;
                case "Users": RefreshUsers(); break;
                case "Services": RefreshServices(); break;
                case "Limits": RefreshLimits(); break;
                case "Settings": RefreshSettings(); break;
            }
        }

        // ---- Number formatting ----

        static string Connections(int count) => count == 0 ? "" : count + (count == 1 ? " connection" : " connections");
        static string Percent(double value) => value < 0.05 ? "0%" : value < 10 ? value.ToString("0.0", CultureInfo.CurrentCulture) + "%" : Math.Round(value).ToString("0", CultureInfo.CurrentCulture) + "%";
        static string Megabytes(long bytes) => bytes <= 0 ? "0 MB" : bytes >= 1L << 30 ? (bytes / 1073741824d).ToString("0.0", CultureInfo.CurrentCulture) + " GB" : Math.Max(0.1, bytes / 1048576d).ToString(bytes >= 100 << 20 ? "0" : "0.0", CultureInfo.CurrentCulture) + " MB";
        static string Rate(double bytesPerSecond) => bytesPerSecond < 1024 * 50 ? "0 MB/s" : (bytesPerSecond / 1048576d).ToString(bytesPerSecond >= 10 << 20 ? "0" : "0.0", CultureInfo.CurrentCulture) + " MB/s";
        static string Bits(double bitsPerSecond) => bitsPerSecond >= 1e9 ? (bitsPerSecond / 1e9).ToString("0.0") + " Gbps" : bitsPerSecond >= 1e6 ? (bitsPerSecond / 1e6).ToString("0.0") + " Mbps" : (bitsPerSecond / 1e3).ToString("0") + " Kbps";

        static string ProcessLabel(TaskProcess item)
        {
            var name = item.Name;
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
            return item.Description is { Length: > 0 } text && item.Group != "Windows processes" ? text : name;
        }

        bool Matches(TaskProcess item, string query) =>
            query.Length == 0 || item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            (item.Description?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) || item.Pid.ToString() == query ||
            (item.Title?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
            (item.User?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);

        // ---- Processes ----

        FrameworkElement BuildProcessesTab()
        {
            processTable = NewTable();
            processTable.Columns.AddRange(
            [
                new TmColumn { Header = "Name", Width = 0, Sort = row => row.Sorts[0] },
                new TmColumn { Header = "Status", Width = 120, Sort = row => row.Sorts[1] },
                new TmColumn { Header = "CPU", Width = 90, Right = true, Heat = true, Sort = row => row.Sorts[2] },
                new TmColumn { Header = "Memory", Width = 110, Right = true, Heat = true, Sort = row => row.Sorts[3] },
                new TmColumn { Header = "I/O", Width = 110, Right = true, Heat = true, Sort = row => row.Sorts[4] },
                new TmColumn { Header = "GPU", Width = 90, Right = true, Heat = true, Sort = row => row.Sorts[5] },
                new TmColumn { Header = "Network", Width = 100, Right = true, Sort = row => row.Sorts[6] }
            ]);
            processTable.SortColumn = 2;
            processTable.SortDescending = true;
            processTable.BuildHeader();
            processTable.SortChanged = Refresh;
            processTable.ToggleRequested += row =>
            {
                if (row.IsHeader) { if (!collapsedGroups.Remove(row.Key)) collapsedGroups.Add(row.Key); }
                else if (!expandedApps.Remove(row.Key)) expandedApps.Add(row.Key);
                Refresh();
            };
            processTable.Activated += row => { if (row.IsHeader) { if (!collapsedGroups.Remove(row.Key)) collapsedGroups.Add(row.Key); Refresh(); } else if (row.Tag is TaskProcess[] group) OpenFileLocation(group[0]); };
            processTable.SelectionChanged += row => selectedPid = row?.Tag is TaskProcess[] group ? group[0].Pid.ToString() : row?.Tag is TaskProcess single ? single.Pid.ToString() : null;
            processTable.MenuFor = row => row.IsHeader ? null : ProcessMenu(row);
            return processTable.Root;
        }

        TmTable NewTable() => new(w, ink, muted, faint, accent, hover, selected, edge);

        void RefreshProcesses()
        {
            if (processTable == null || sys == null) return;
            var query = search.Text.Trim();
            var rows = new List<TmRow>();
            var column = processTable.SortColumn;
            var descending = processTable.SortDescending;
            processTable.Columns[2].Sub = sys.Cpu < 0.05 ? "0%" : Percent(sys.Cpu);
            processTable.Columns[3].Sub = sys.MemoryTotal > 0 ? Math.Round((sys.MemoryTotal - sys.MemoryAvailable) * 100d / sys.MemoryTotal) + "%" : "";
            processTable.Columns[4].Sub = Rate(disks.Sum(disk => disk.ReadBytesPerSecond + disk.WriteBytesPerSecond));
            processTable.Columns[5].Sub = gpus.Count > 0 ? Percent(gpus.Max(gpu => gpu.Utilization)) : "";
            if (processTable.HeaderStamp != $"{processTable.Columns[2].Sub}|{processTable.Columns[3].Sub}|{processTable.Columns[4].Sub}|{processTable.Columns[5].Sub}")
            {
                processTable.HeaderStamp = $"{processTable.Columns[2].Sub}|{processTable.Columns[3].Sub}|{processTable.Columns[4].Sub}|{processTable.Columns[5].Sub}";
                processTable.BuildHeader();
            }
            var visible = procs.Where(item => item.Pid != 0 && Matches(item, query)).ToList();
            foreach (var groupName in new[] { "Apps", "Background processes", "Windows processes" })
            {
                var inGroup = visible.Where(item => item.Group == groupName).GroupBy(item => item.GroupKey).Select(group => group.ToList()).ToList();
                if (inGroup.Count == 0) continue;
                var collapsed = collapsedGroups.Contains(groupName);
                rows.Add(new TmRow { Key = "h:" + groupName, IsHeader = true, Title = $"{groupName} ({inGroup.Count})", Expanded = !collapsed });
                if (collapsed) continue;
                var apps = inGroup.Select(members => AppRow(groupName, members)).ToList();
                IEnumerable<TmRow> ordered = descending ? apps.OrderByDescending(row => row.Sorts[column] ?? "", Comparer<IComparable>.Create(Compare)).ThenBy(row => row.Sorts[0]) :
                    apps.OrderBy(row => row.Sorts[column] ?? "", Comparer<IComparable>.Create(Compare)).ThenBy(row => row.Sorts[0]);
                foreach (var row in ordered)
                {
                    rows.Add(row);
                    if (row.Expandable && row.Expanded && row.Tag is TaskProcess[] members)
                        foreach (var child in members.OrderByDescending(item => item.Cpu).ThenByDescending(item => item.PrivateBytes))
                            rows.Add(ChildRow(child));
                }
            }
            processTable.SetRows(rows);
        }

        static int Compare(IComparable a, IComparable b)
        {
            if (a is string sa && b is string sb) return string.Compare(sa, sb, StringComparison.CurrentCultureIgnoreCase);
            return a.CompareTo(b);
        }

        TmRow AppRow(string group, List<TaskProcess> members)
        {
            var lead = members.FirstOrDefault(item => item.HasWindow) ?? members.OrderByDescending(item => item.PrivateBytes).First();
            var cpu = members.Sum(item => item.Cpu);
            var memory = members.Sum(item => item.PrivateBytes);
            var io = members.Sum(item => item.IoBytesPerSecond);
            var gpu = members.Sum(item => item.Gpu);
            var name = ProcessLabel(lead) + (members.Count > 1 ? $" ({members.Count})" : "");
            var status = members.Any(item => item.NotResponding) ? "Not responding" : "";
            var key = "g:" + group + ":" + lead.GroupKey;
            return new TmRow
            {
                Key = key, Tag = members.ToArray(), Expandable = members.Count > 1, Expanded = expandedApps.Contains(key),
                Cells = [name, status, Percent(cpu), Megabytes(memory), Rate(io), gpu < 0.05 ? "0%" : Percent(gpu), Connections(members.Sum(item => connectionCount.GetValueOrDefault(item.Pid)))],
                Heat = [0, 0, Math.Clamp(cpu / 40, 0, 1), Math.Clamp(memory / (double)(sys!.MemoryTotal * 0.08), 0, 1), Math.Clamp(io / (20 << 20), 0, 1), Math.Clamp(gpu / 40, 0, 1), 0],
                Sorts = [name, status, cpu, memory, io, gpu, members.Sum(item => connectionCount.GetValueOrDefault(item.Pid))],
                Title = name, IconPath = lead.Path, Tip = lead.Title is { Length: > 0 } title ? title + (lead.Path != null ? "\n" + lead.Path : "") : lead.Path ?? "",
                Marker = members.Any(item => item.NotResponding) ? Solid("#FF6478") : group == "Apps" ? accent : null
            };
        }

        TmRow ChildRow(TaskProcess item)
        {
            var name = ProcessLabel(item) + "  ·  PID " + item.Pid;
            return new TmRow
            {
                Key = "p:" + item.Pid, Tag = item, Indent = 1,
                Cells = [name, item.NotResponding ? "Not responding" : "", Percent(item.Cpu), Megabytes(item.PrivateBytes), Rate(item.IoBytesPerSecond), item.Gpu < 0.05 ? "0%" : Percent(item.Gpu), Connections(connectionCount.GetValueOrDefault(item.Pid))],
                Heat = [0, 0, Math.Clamp(item.Cpu / 40, 0, 1), Math.Clamp(item.PrivateBytes / (double)(sys!.MemoryTotal * 0.08), 0, 1), Math.Clamp(item.IoBytesPerSecond / (20 << 20), 0, 1), Math.Clamp(item.Gpu / 40, 0, 1)],
                Sorts = [name, "", item.Cpu, item.PrivateBytes, item.IoBytesPerSecond, item.Gpu, connectionCount.GetValueOrDefault(item.Pid)], IconPath = item.Path, Tip = item.Path ?? ""
            };
        }

        // ---- Details ----

        FrameworkElement BuildDetailsTab()
        {
            detailsTable = NewTable();
            detailsTable.Columns.AddRange(
            [
                new TmColumn { Header = "Name", Width = 230, Sort = row => row.Sorts[0] },
                new TmColumn { Header = "PID", Width = 70, Right = true, Sort = row => row.Sorts[1] },
                new TmColumn { Header = "Status", Width = 110, Sort = row => row.Sorts[2] },
                new TmColumn { Header = "User name", Width = 150, Sort = row => row.Sorts[3] },
                new TmColumn { Header = "CPU", Width = 70, Right = true, Heat = true, Sort = row => row.Sorts[4] },
                new TmColumn { Header = "Memory", Width = 100, Right = true, Heat = true, Sort = row => row.Sorts[5] },
                new TmColumn { Header = "I/O", Width = 100, Right = true, Heat = true, Sort = row => row.Sorts[6] },
                new TmColumn { Header = "GPU", Width = 70, Right = true, Heat = true, Sort = row => row.Sorts[7] },
                new TmColumn { Header = "Priority", Width = 110, Sort = row => row.Sorts[8] },
                new TmColumn { Header = "Threads", Width = 80, Right = true, Sort = row => row.Sorts[9] },
                new TmColumn { Header = "Handles", Width = 80, Right = true, Sort = row => row.Sorts[10] },
                new TmColumn { Header = "Started", Width = 150, Sort = row => row.Sorts[11] },
                new TmColumn { Header = "Description", Width = 260, Sort = row => row.Sorts[12] },
                new TmColumn { Header = "Path", Width = 520, Sort = row => row.Sorts[13] },
                new TmColumn { Header = "Connections", Width = 120, Right = true, Sort = row => row.Sorts[14] }
            ]);
            detailsTable.SortColumn = 0;
            detailsTable.BuildHeader();
            detailsTable.SortChanged = Refresh;
            detailsTable.SelectionChanged += row => selectedPid = row?.Tag is TaskProcess item ? item.Pid.ToString() : null;
            detailsTable.MenuFor = row => row.Tag is TaskProcess ? ProcessMenu(row) : null;
            detailsTable.Activated += row => { if (row.Tag is TaskProcess item) OpenFileLocation(item); };
            var scroller = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = detailsTable.Root };
            detailsTable.Root.Width = detailsTable.Columns.Sum(column => column.Width) + 20;
            scroller.PreviewMouseWheel += (_, e) => { };
            return scroller;
        }

        void RefreshDetails()
        {
            if (detailsTable == null) return;
            var query = search.Text.Trim();
            var column = detailsTable.SortColumn;
            var descending = detailsTable.SortDescending;
            var rows = procs.Where(item => Matches(item, query)).Select(item => new TmRow
            {
                Key = "d:" + item.Pid, Tag = item,
                Cells =
                [
                    item.Name, item.Pid.ToString(), item.NotResponding ? "Not responding" : "Running", item.User ?? "", Percent(item.Cpu).Replace("%", ""),
                    Megabytes(item.PrivateBytes), Rate(item.IoBytesPerSecond), item.Gpu < 0.05 ? "0" : Math.Round(item.Gpu).ToString(), item.Priority,
                    item.Threads.ToString(), item.Handles.ToString(), item.Started == default ? "" : item.Started.ToString("g"), item.Description ?? "", item.Path ?? "", Connections(connectionCount.GetValueOrDefault(item.Pid))
                ],
                Heat = [0, 0, 0, 0, Math.Clamp(item.Cpu / 40, 0, 1), Math.Clamp(item.PrivateBytes / (double)Math.Max(1, sys!.MemoryTotal * 0.08), 0, 1), Math.Clamp(item.IoBytesPerSecond / (20 << 20), 0, 1), Math.Clamp(item.Gpu / 40, 0, 1)],
                Sorts = [item.Name, item.Pid, item.NotResponding ? "Not responding" : "Running", item.User ?? "", item.Cpu, item.PrivateBytes, item.IoBytesPerSecond, item.Gpu, item.Priority, item.Threads, item.Handles, item.Started, item.Description ?? "", item.Path ?? "", connectionCount.GetValueOrDefault(item.Pid)],
                IconPath = item.Path, Tip = item.Path ?? ""
            }).ToList();
            var ordered = descending ? rows.OrderByDescending(row => row.Sorts[column] ?? "", Comparer<IComparable>.Create(Compare)) : rows.OrderBy(row => row.Sorts[column] ?? "", Comparer<IComparable>.Create(Compare));
            detailsTable.SetRows(ordered.ToList());
        }

        // ---- Process actions ----

        TaskProcess[] SelectedProcesses(TmRow row) => row.Tag switch { TaskProcess[] group => group, TaskProcess single => [single], _ => [] };

        ContextMenu ProcessMenu(TmRow row)
        {
            var items = SelectedProcesses(row);
            var lead = items.FirstOrDefault();
            var menu = w.AcrylicMenu();
            if (lead == null) return menu;
            var details = tab == "Details";
            if (row.Expandable)
                menu.Items.Add(MenuAction(row.Expanded ? "Collapse" : "Expand", () => { if (!expandedApps.Remove(row.Key)) expandedApps.Add(row.Key); Refresh(); }, null, ""));
            if (lead.HasWindow && lead.Group == "Apps") menu.Items.Add(MenuAction("Switch to", () => SwitchTo(lead), null, ""));
            menu.Items.Add(MenuAction("End task", () => EndTask(items, tree: false), "Del", ""));
            if (items.Length == 1 || details) menu.Items.Add(MenuAction("End process tree", () => EndTask(items, tree: true), null, ""));
            menu.Items.Add(MenuAction(lead.Priority == "Low" ? "Turn off efficiency mode" : "Efficiency mode", () => ToggleEfficiency(items), null, ""));
            menu.Items.Add(new Separator());
            var priority = MenuEntry("Set priority", "");
            foreach (var level in new[] { "Realtime", "High", "Above normal", "Normal", "Below normal", "Low" })
                priority.Items.Add(CheckedMenu(level, lead.Priority == level, () => SetPriority(items, level)));
            menu.Items.Add(priority);
            menu.Items.Add(MenuAction("Set affinity…", () => SetAffinity(lead), null, ""));
            menu.Items.Add(MenuAction("Suspend", () => Suspend(items, true), null, ""));
            menu.Items.Add(MenuAction("Resume", () => Suspend(items, false), null, ""));
            menu.Items.Add(MenuAction("Create memory dump file…", () => CreateDump(lead), null, ""));
            AddPowerEntries(menu, row, items, lead);
            menu.Items.Add(new Separator());
            if (!details) menu.Items.Add(MenuAction("Go to details", () => { selectedPid = lead.Pid.ToString(); GoTo("Details", "d:" + lead.Pid); }, null, ""));
            menu.Items.Add(MenuAction("Go to service(s)", () => GoToServices(lead), null, ""));
            menu.Items.Add(MenuAction("Open file location", () => OpenFileLocation(lead), null, ""));
            menu.Items.Add(MenuAction("Search online", () => SearchOnline(lead), null, ""));
            menu.Items.Add(MenuAction("Copy path", () => { if (lead.Path != null) { try { Clipboard.SetText(lead.Path); w.Notify("Path copied."); } catch (ExternalException) { } } }, null, ""));
            menu.Items.Add(MenuAction("Properties", () => { if (lead.Path != null) w.ShellExecute(lead.Path, "properties"); }, null, ""));
            return menu;
        }

        void GoTo(string target, string key)
        {
            Select(target);
            if (target == "Details") { Refresh(); detailsTable?.Select(key); }
        }

        void GoToServices(TaskProcess item)
        {
            Select("Services");
            var match = services.FirstOrDefault(service => service.Pid == item.Pid);
            if (match != null) servicesTable?.Select("s:" + match.Name);
            else w.Notify("This process does not host a Windows service.");
        }

        void OpenFileLocation(TaskProcess item)
        {
            if (item.Path == null || !File.Exists(item.Path)) { w.Notify("Windows did not give Fylr this process's location."); return; }
            w.OpenFileLocation(item.Path);
        }

        static void SearchOnline(TaskProcess item)
        {
            var query = Uri.EscapeDataString((item.Description ?? item.Name) + " process");
            try { Process.Start(new ProcessStartInfo("https://www.bing.com/search?q=" + query) { UseShellExecute = true })?.Dispose(); }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException) { }
        }

        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window, int command);

        void SwitchTo(TaskProcess item)
        {
            try
            {
                using var process = Process.GetProcessById(item.Pid);
                var handle = process.MainWindowHandle;
                if (handle == IntPtr.Zero) { w.Notify("This app has no window to switch to."); return; }
                ShowWindow(handle, 9);
                SetForegroundWindow(handle);
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException) { w.Notify("That app is no longer running."); }
        }

        void EndSelected(bool tree)
        {
            var table = tab == "Details" ? detailsTable : processTable;
            if (table?.SelectedKey == null) { w.Notify("Select a process first."); return; }
            var row = procs.Where(item => ("d:" + item.Pid) == table.SelectedKey || ("p:" + item.Pid) == table.SelectedKey).ToArray();
            if (row.Length == 0 && processTable != null)
            {
                var group = procs.Where(item => ("g:" + item.Group + ":" + item.GroupKey) == table.SelectedKey).ToArray();
                row = group;
            }
            if (row.Length == 0) { w.Notify("Select a process first."); return; }
            EndTask(row, tree: false);
        }

        async void EndTask(TaskProcess[] items, bool tree)
        {
            if (items.Length == 0) return;
            var windows = items.Any(item => item.Group == "Windows processes" || item.Pid <= 4);
            var name = items.Length == 1 ? ProcessLabel(items[0]) : ProcessLabel(items[0]) + " and " + (items.Length - 1) + " more";
            if (windows && !w.ConfirmAction("End task", $"End “{name}”?", "Ending a Windows process can make Windows unstable or restart it. Unsaved data is lost.", "End task", "", destructive: true)) return;
            var denied = new List<int>();
            var targets = new List<int>();
            foreach (var item in items)
            {
                if (tree) targets.AddRange(Enumerable.Reverse(Descendants(item.Pid)));
                targets.Add(item.Pid);
            }
            foreach (var item in items.Where(item => item.HasWindow && !tree))
            {
                try { using var process = Process.GetProcessById(item.Pid); process.CloseMainWindow(); }
                catch (Exception error) when (error is ArgumentException or InvalidOperationException) { }
            }
            if (items.Any(item => item.HasWindow && !tree)) await Task.Delay(1800);
            foreach (var pid in targets.Distinct())
            {
                if (!ProcessAlive(pid)) continue;
                if (!TaskManagerData.Terminate(pid)) denied.Add(pid);
            }
            if (denied.Count > 0)
            {
                try
                {
                    var arguments = denied.SelectMany(pid => new[] { "/PID", pid.ToString() }).Concat(["/F"]).ToArray();
                    var exit = await WindowsManagementQuery.RunApprovedTool("taskkill.exe", arguments);
                    w.Notify(exit == 0 ? "Ended " + name + "." : "Windows could not end " + name + ".");
                }
                catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error)) { w.Notify("Windows could not end " + name + "."); }
            }
            else w.Notify("Ended " + name + ".");
            Tick();
        }

        static bool ProcessAlive(int pid)
        {
            try { using var process = Process.GetProcessById(pid); return !process.HasExited; }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return false; }
        }

        List<int> Descendants(int pid)
        {
            var result = new List<int>();
            void Walk(int parent)
            {
                foreach (var child in procs.Where(item => item.ParentPid == parent && item.Pid != parent && item.Pid != 0))
                    if (!result.Contains(child.Pid)) { result.Add(child.Pid); Walk(child.Pid); }
            }
            Walk(pid);
            return result;
        }

        void ToggleEfficiency(TaskProcess[]? chosen = null)
        {
            var items = chosen ?? SelectedList();
            if (items.Length == 0) { w.Notify("Select a process first."); return; }
            var on = items[0].Priority != "Low";
            var ok = items.Count(item => TaskManagerData.SetEfficiency(item.Pid, on));
            w.Notify(ok > 0 ? (on ? "Efficiency mode on." : "Efficiency mode off.") : "Windows would not change that process. It may need administrator rights.");
        }

        TaskProcess[] SelectedList()
        {
            var table = tab == "Details" ? detailsTable : processTable;
            var key = table?.SelectedKey;
            if (key == null) return [];
            if (key.StartsWith("d:") || key.StartsWith("p:")) return procs.Where(item => item.Pid.ToString() == key[2..]).ToArray();
            return procs.Where(item => ("g:" + item.Group + ":" + item.GroupKey) == key).ToArray();
        }

        void SetPriority(TaskProcess[] items, string level)
        {
            var ok = items.Count(item => TaskManagerData.SetPriority(item.Pid, level));
            w.Notify(ok > 0 ? "Priority set to " + level.ToLowerInvariant() + "." : "Windows would not change the priority. The process may need administrator rights.");
        }

        void Suspend(TaskProcess[] items, bool suspend)
        {
            var ok = items.Count(item => TaskManagerData.Suspend(item.Pid, suspend));
            w.Notify(ok > 0 ? (suspend ? "Suspended." : "Resumed.") : "Windows would not change that process.");
        }

        void CreateDump(TaskProcess item)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog { FileName = Path.GetFileNameWithoutExtension(item.Name) + ".DMP", Filter = "Dump files (*.DMP)|*.DMP", Title = "Save the memory dump" };
            if (dialog.ShowDialog(w.BrowserOwner) != true) return;
            w.Notify(TaskManagerData.WriteDump(item.Pid, dialog.FileName) ? "Dump file saved." : "Windows could not create the dump file.");
        }

        void SetAffinity(TaskProcess item)
        {
            if (TaskManagerData.ReadAffinity(item.Pid) is not { } masks) { w.Notify("Windows would not show this process's processor affinity."); return; }
            var boxes = new List<CheckBox>();
            var wrap = new WrapPanel { Margin = new Thickness(18, 14, 18, 8) };
            var all = new CheckBox { Content = "All processors", Margin = new Thickness(0, 0, 0, 10), IsChecked = masks.Process == masks.System };
            var list = new StackPanel();
            list.Children.Add(all);
            for (var core = 0; core < Environment.ProcessorCount && core < 64; core++)
            {
                if ((masks.System & (1UL << core)) == 0) continue;
                var box = new CheckBox { Content = "CPU " + core, IsChecked = (masks.Process & (1UL << core)) != 0, Width = 92, Margin = new Thickness(0, 0, 8, 8) };
                boxes.Add(box);
                wrap.Children.Add(box);
            }
            all.Checked += (_, _) => { foreach (var box in boxes) box.IsChecked = true; };
            list.Children.Add(wrap);
            var content = new DockPanel();
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            Window? dialog = null;
            var cancel = w.PickerAction("", "Cancel", () => dialog!.Close());
            cancel.IsCancel = true;
            cancel.Margin = new Thickness(0, 0, 8, 0);
            var ok = w.PickerAction("", "OK", () =>
            {
                ulong mask = 0;
                for (var core = 0; core < boxes.Count; core++) if (boxes[core].IsChecked == true) mask |= 1UL << int.Parse(((string)boxes[core].Content)[4..]);
                if (mask == 0) { w.Notify("Choose at least one processor."); return; }
                w.Notify(TaskManagerData.SetAffinity(item.Pid, mask) ? "Processor affinity set." : "Windows would not change the processor affinity.");
                dialog!.Close();
            });
            buttons.Children.Add(cancel);
            buttons.Children.Add(ok);
            Put(content, PickerBand(buttons, "FylrPickerFooterFill", new Thickness(0, 1, 0, 0), Box(16, 10)), Dock.Bottom);
            Put(content, new ScrollViewer { Content = list, Margin = new Thickness(0, 4, 0, 0) });
            dialog = w.PickerWindow("Processor affinity", content, 520, 330, w, resizable: false);
            dialog.Title = "Processor affinity · " + item.Name;
            dialog.ShowDialog();
        }

        void RunNewTask()
        {
            var text = w.Prompt("Run new task", "Type the name of a program, folder, document or Internet resource.", "", "Run");
            if (string.IsNullOrWhiteSpace(text)) return;
            var admin = w.ConfirmAction("Run new task", "Run with administrator rights?", "Choose Yes to run it elevated. Windows asks you to approve it.", "Run elevated", "");
            try
            {
                var info = new ProcessStartInfo(Environment.ExpandEnvironmentVariables(text.Trim())) { UseShellExecute = true };
                if (admin) info.Verb = "runas";
                Process.Start(info)?.Dispose();
            }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException or FileNotFoundException)
            {
                try { Process.Start(new ProcessStartInfo("cmd.exe", "/c " + text.Trim()) { UseShellExecute = true, Verb = admin ? "runas" : "" })?.Dispose(); }
                catch (Exception inner) when (inner is Win32Exception or InvalidOperationException) { w.Notify("Windows cannot find “" + text.Trim() + "”."); }
            }
        }
    }
}
