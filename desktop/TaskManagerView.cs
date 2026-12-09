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
    FrameworkElement BuildTaskManagerPage()
    {
        var manager = new TaskManagerPage(this);
        manager.Root.Tag = manager;
        return manager.Root;
    }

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
        readonly Dictionary<string, Button> navigationButtons = new();
        readonly Dictionary<string, FrameworkElement> tabs = new();
        readonly WrapPanel actions = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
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
        TaskManagerProcessNetwork? processNetworkCapture;
        ElevatedProcessNetwork? elevatedProcessNetwork;
        ProcessNetworkStatus processNetworkStatus;
        Button? enableNetworkRatesButton;
        bool? hasNetworkAdministratorToken;
        bool automaticNetworkApprovalAttempted;
        readonly Dictionary<string, List<double>> history = new();
        readonly HashSet<string> expandedApps = new();
        readonly HashSet<string> collapsedGroups = new();
        readonly HashSet<string> collapsedProcesses = new();

        // Tables
        TmTable? processTable, detailsTable;
        static readonly string[] ProcessViews = ["Apps", "Process tree", "List"];

        static readonly (string Id, string Label, string Glyph)[] Tabs =
        [
            ("Processes", "Processes", ""), ("Performance", "Performance", ""), ("ResourceHistory", "Resource history", "\uE9D9"), ("History", "App history", ""),
            ("Startup", "Startup apps", ""), ("Users", "Users", ""), ("Details", "Details", ""), ("Services", "Services", ""),
            ("Connections", "Connections", "\uE968"), ("FileLocks", "File locks", "\uE72E"), ("Limits", "App limits", "\uE72E")
        ];

        readonly Brush ink = Ink, muted = Muted, faint = Faint, edge = Edge;
        readonly Brush accent;

        public TaskManagerPage(FylrWindow window)
        {
            w = window;
            accent = Violet;
            TaskManagerLanguage.Apply(w.prefs.TaskManagerLanguage);
            Root.FlowDirection = TaskManagerLanguage.Direction;
            ApplyAppearance();
            ApplyLeakIgnore();
            if (!w.prefs.TaskManagerOnboarded) Root.Loaded += (_, _) => { if (!w.prefs.TaskManagerOnboarded) ShowOnboarding(); };
            Root.Margin = new Thickness(10, 0, 10, 6);
            Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Root.RowDefinitions.Add(new RowDefinition());
            Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var navigation = new WrapPanel { Margin = new Thickness(3, 2, 3, 2) };
            foreach (var (id, label, glyph) in Tabs) navigation.Children.Add(NavigationButton(id, label, glyph));
            navigation.Children.Add(NavigationButton("Settings", "Settings", ""));
            var navigationHost = TaskManagerGroup("FylrTaskManagerTabs", "Task Manager pages", DashboardSurface(navigation));
            Root.Children.Add(navigationHost);
            // When the window is too narrow for every page on one line, the page icons give way before the line wraps.
            navigation.SizeChanged += (_, e) => { if (e.WidthChanged) FitNavigation(navigation); };

            var top = new DockPanel { Margin = new Thickness(0, 5, 0, 5) };
            Grid.SetRow(top, 1);
            search.Height = 32;
            search.Width = 210;
            search.Padding = new Thickness(10, 2, 10, 2);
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
            searchHost = new Grid { Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            searchHost.Children.Add(search);
            searchHost.Children.Add(hint);
            DockPanel.SetDock(searchHost, Dock.Left);
            top.Children.Add(searchHost);
            top.Children.Add(actions);
            Root.Children.Add(top);

            Grid.SetRow(body, 2);
            body.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            body.VerticalContentAlignment = VerticalAlignment.Stretch;
            Root.Children.Add(body);
            var status = BuildDashboardStatus();
            Grid.SetRow(status, 3);
            Root.Children.Add(status);
            EnableFileLockDrops();

            tab = Environment.GetEnvironmentVariable("FYLR_TM_TAB") is { Length: > 0 } forced ? forced : w.prefs.TaskManagerTab is { Length: > 0 } saved && (Tabs.Any(item => item.Id == saved) || saved == "Settings") ? saved : "Processes";
            timer.Tick += (_, _) => Tick();
            Root.Loaded += (_, _) =>
            {
                if (loaded) return;
                loaded = true;
                ApplySpeed();
                Select(tab, remember: false);
                if (w.prefs.TaskManagerCompact) SetCompact(true, remember: false);
                timer.Start();
                if (w.visualTest) SampleNow(); else Tick();
            };
            Root.Unloaded += (_, _) =>
            {
                loaded = false;
                timer.Stop();
                UpdateProcessNetworkCapture();
                monitor?.Close();
                fileLockScan?.Cancel();
                SaveHistory();
            };
        }

        static void FitNavigation(WrapPanel navigation)
        {
            static void Icons(WrapPanel panel, bool visible)
            {
                foreach (var child in panel.Children)
                    if (child is Button { Content: StackPanel { Children.Count: 2 } content })
                    {
                        content.Children[0].Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                        ((FrameworkElement)content.Children[1]).Margin = new Thickness(visible ? 9 : 0, 0, 0, 0);
                    }
            }
            if (navigation.ActualWidth <= 0 || navigation.Children.Count == 0) return;
            Icons(navigation, true);
            navigation.Measure(new Size(navigation.ActualWidth, double.PositiveInfinity));
            var row = ((FrameworkElement)navigation.Children[0]).DesiredSize.Height;
            if (navigation.DesiredSize.Height > row * 1.5) Icons(navigation, false);
        }

        Button NavigationButton(string id, string label, string glyph)
        {
            // Short captions keep all pages on one line at the compact default width; the full name is the tooltip.
            var caption = label switch { "Resource history" => "Resources", "App history" => "History", "Startup apps" => "Startup", "App limits" => "Limits", _ => label };
            var button = Localized(w.Capsule(glyph, caption, () => Select(id)));
            if (caption != label) button.ToolTip = L(label);
            button.Padding = new Thickness(6, 3, 6, 3);
            button.Margin = new Thickness(1, 1, 1, 1);
            button.Background = Brushes.Transparent;
            button.BorderBrush = Brushes.Transparent;
            AutomationProperties.SetName(button, label);
            AutomationProperties.SetAutomationId(button, "FylrTaskManagerTab" + id);
            navigationButtons[id] = button;
            return button;
        }

        void Select(string id, bool remember = true)
        {
            tab = id;
            UpdateProcessNetworkCapture();
            if (remember) { w.prefs.TaskManagerTab = id; w.Save(); }
            foreach (var (key, button) in navigationButtons)
            {
                var on = key == id;
                NeonChrome.SetSelected(button, on);
                AutomationProperties.SetItemStatus(button, on ? "Current page" : "");
            }
            searchHost.Visibility = id is "Processes" or "Details" or "Services" or "Startup" or "Connections" ? Visibility.Visible : Visibility.Collapsed;
            search.ToolTip = id == "Connections" ? "Search by app, PID, address, or port" : "Search by name, PID or publisher";
            if (!tabs.TryGetValue(id, out var content)) tabs[id] = content = BuildTab(id);
            body.Content = content;
            BuildActions();
            Refresh();
        }

        FrameworkElement BuildTab(string id) => id switch
        {
            "Processes" => BuildProcessesTab(),
            "Performance" => BuildPerformanceTab(),
            "ResourceHistory" => BuildResourceHistoryTab(),
            "Connections" => BuildConnectionsTab(),
            "FileLocks" => BuildFileLocksTab(),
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
            var button = Localized(w.Capsule(glyph, label, click));
            button.Margin = new Thickness(4, 1, 0, 1);
            button.Padding = new Thickness(9, 4, 9, 4);
            if (primary) button.SetResourceReference(Control.BackgroundProperty, "FylrPickerPrimaryFill");
            return button;
        }

        void BuildActions()
        {
            actions.Children.Clear();
            enableNetworkRatesButton = null;
            if (tab == "Processes")
            {
                enableNetworkRatesButton = HeaderButton("\uE72E", "Enable network rates", EnableNetworkRates);
                enableNetworkRatesButton.ToolTip = "Approve the Windows prompt to collect live download and upload rates while Task Manager is open.";
                AutomationProperties.SetAutomationId(enableNetworkRatesButton, "FylrTaskManagerEnableNetworkRates");
                actions.Children.Add(enableNetworkRatesButton);
                UpdateNetworkRatePermissionButton();
            }
            var pause = HeaderButton(paused ? "" : "", paused ? "Resume updates" : "Pause updates", () =>
            {
                paused = !paused;
                UpdateProcessNetworkCapture();
                BuildActions();
                if (!paused) Tick();
            });
            monitor?.Refresh();
            switch (tab)
            {
                case "Processes":
                case "Details":
                    actions.Children.Add(HeaderButton("", "End task", () => EndSelected(tree: false), primary: true));
                    actions.Children.Add(HeaderButton("", "Efficiency mode", () => ToggleEfficiency()));
                    break;
                case "Performance":
                    actions.Children.Add(HeaderButton("\uE950", "Mini monitor", ShowMiniMonitor));
                    break;
                case "Connections":
                    actions.Children.Add(FilterButton("Protocol", connectionProtocol, ["All", "TCP", "UDP"], value => connectionProtocol = value));
                    actions.Children.Add(FilterButton("State", connectionState, ["All", "Established", "Listening", "Time wait", "Close wait", "SYN sent"], value => connectionState = value));
                    actions.Children.Add(FilterButton("System", connectionHideSystem ? "Hidden" : "Shown", ["Shown", "Hidden"], value => connectionHideSystem = value == "Hidden"));
                    break;
                case "Startup":
                    actions.Children.Add(FilterButton("Show", startupFilter, ["All", "Enabled", "Disabled", "Registry", "Startup folder", "Scheduled tasks"], value => startupFilter = value));
                    actions.Children.Add(HeaderButton("", "Enable or disable", ToggleStartup, primary: true));
                    break;
                case "Services":
                    actions.Children.Add(FilterButton("Show", serviceFilter, ["All", "Running", "Stopped"], value => serviceFilter = value));
                    actions.Children.Add(HeaderButton("", "Start", () => ServiceAction("Start")));
                    actions.Children.Add(HeaderButton("", "Stop", () => ServiceAction("Stop")));
                    actions.Children.Add(HeaderButton("", "Restart", () => ServiceAction("Restart")));
                    break;
                case "History":
                    actions.Children.Add(HeaderButton("", "Delete usage history", ResetHistory));
                    break;
            }
            if (ExportableTable() != null)
            {
                var export = IconButton("\uE898", "Export list as CSV", () => _ = ExportTaskTable());
                export.Margin = new Thickness(8, 0, 0, 0);
                actions.Children.Add(export);
            }
            actions.Children.Add(HeaderButton("", "Run new task", RunNewTask));
            actions.Children.Add(pause);
        }

        void ApplySpeed()
        {
            var speed = w.prefs.TaskManagerSpeed;
            timer.Interval = TimeSpan.FromMilliseconds(speed switch { "High" => 500, "Low" => 4000, _ => 1000 });
            TmGraph.StepDuration = timer.Interval;
            paused = speed == "Paused";
            UpdateProcessNetworkCapture();
        }

        // ---- Sampling ----

        void UpdateProcessNetworkCapture()
        {
            if ((!loaded || paused) && elevatedProcessNetwork != null)
            {
                elevatedProcessNetwork.Dispose();
                elevatedProcessNetwork = null;
                processNetworkStatus = ProcessNetworkStatus.Waiting;
            }
            if (loaded && !paused && !w.visualTest)
            {
                if (processNetworkCapture == null && elevatedProcessNetwork == null)
                {
                    foreach (var process in procs) (process.DownloadBytesPerSecond, process.UploadBytesPerSecond) = (null, null);
                    processNetworkCapture = new TaskManagerProcessNetwork();
                }
                return;
            }
            if (processNetworkCapture == null) return;
            var previousCapture = processNetworkCapture;
            processNetworkCapture = null;
            processNetworkStatus = ProcessNetworkStatus.Waiting;
            _ = Task.Run(previousCapture.Dispose);
        }

        void UpdateNetworkRatePermissionButton()
        {
            if (enableNetworkRatesButton == null) return;
            var needsApproval = !paused && processNetworkStatus is ProcessNetworkStatus.Denied or ProcessNetworkStatus.Unavailable;
            enableNetworkRatesButton.Visibility = needsApproval &&
                !(hasNetworkAdministratorToken ??= ElevatedProcessNetwork.HasAdministratorToken())
                ? Visibility.Visible : Visibility.Collapsed;
        }

        static bool ShouldRequestNetworkApproval(bool automatically, bool attempted, bool active, bool hasAdmin,
            ProcessNetworkStatus status) => automatically && !attempted && active && !hasAdmin && status == ProcessNetworkStatus.Denied;

        void StartNetworkRatesByDefault()
        {
            if (w.visualTest || !loaded || paused || !w.IsActive || processNetworkCapture == null ||
                processNetworkStatus != ProcessNetworkStatus.Denied) return;
            var administrator = hasNetworkAdministratorToken ??= ElevatedProcessNetwork.HasAdministratorToken();
            if (ShouldRequestNetworkApproval(w.prefs.TaskManagerAutoNetworkApproval,
                automaticNetworkApprovalAttempted, w.IsActive, administrator, processNetworkStatus))
                EnableNetworkRates();
        }

        void EnableNetworkRates()
        {
            if (!loaded || paused || w.visualTest) return;
            automaticNetworkApprovalAttempted = true;
            elevatedProcessNetwork?.Dispose();
            elevatedProcessNetwork = new ElevatedProcessNetwork();
            if (processNetworkCapture is { } direct)
            {
                processNetworkCapture = null;
                _ = Task.Run(direct.Dispose);
            }
            processNetworkStatus = ProcessNetworkStatus.Waiting;
            foreach (var process in procs) (process.DownloadBytesPerSecond, process.UploadBytesPerSecond) = (null, null);
            Refresh();
            Tick();
        }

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
            RecordResourceHistory();
            Refresh();
        }

        void Tick()
        {
            if (!loaded || sampling || paused) return;
            sampling = true;
            // The first sample only lists the processes so the table appears at once; a full sample follows right away.
            var quick = sys == null;
            var processNetwork = processNetworkCapture;
            var elevatedNetwork = elevatedProcessNetwork;
            _ = Task.Run(() =>
            {
                try
                {
                    if (quick) return (TaskManagerData.ReadProcesses(null, quick: true), TaskManagerData.ReadSystem(), new List<TaskDisk>(),
                        new List<TaskNetwork>(), new List<TaskGpu>(), new List<NetConnection>(), ProcessNetworkStatus.Waiting);
                    var (adapters, byProcess) = TaskManagerData.ReadGpu();
                    var list = TaskManagerData.ReadProcesses(byProcess);
                    return (list, TaskManagerData.ReadSystem(), TaskManagerData.ReadDisks(), TaskManagerData.ReadNetwork(w.prefs.TaskManagerVirtualAdapters), adapters,
                        TaskManagerLimits.ReadConnections(), elevatedNetwork?.Read(list) ?? processNetwork?.Read(list) ?? ProcessNetworkStatus.Waiting);
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException or IOException) { return default; }
            }).ContinueWith(task => Root.Dispatcher.BeginInvoke(() =>
            {
                sampling = false;
                if (!loaded || task.IsFaulted || task.Result.Item1 == null) return;
                var (list, system, diskList, netList, gpuList, connectionList, networkStatus) = task.Result;
                procs = list; sys = system; disks = diskList; nets = netList; gpus = gpuList; conns = connectionList;
                if (ReferenceEquals(elevatedNetwork, elevatedProcessNetwork) && ReferenceEquals(processNetwork, processNetworkCapture))
                {
                    processNetworkStatus = networkStatus;
                    if (networkStatus == ProcessNetworkStatus.Denied && elevatedNetwork?.ApprovalWasCanceled == true &&
                        w.prefs.TaskManagerAutoNetworkApproval)
                    {
                        w.prefs.TaskManagerAutoNetworkApproval = false;
                        w.Save();
                    }
                }
                else
                    foreach (var process in procs) (process.DownloadBytesPerSecond, process.UploadBytesPerSecond) = (null, null);
                connectionCount = connectionList.Where(item => item.Protocol.StartsWith("TCP") && item.State is "Established" or "SYN sent" or "Close wait").GroupBy(item => item.Pid).ToDictionary(group => group.Key, group => group.Count());
                tick++;
                if (DownloadLimits.All.Count > 0) _ = DownloadLimits.Sync(procs);
                ApplyRememberedEfficiencyRules();
                Record();
                if (!quick) RecordResourceHistory();
                // Holding Ctrl freezes the Processes and Performance pages so a row can be read or picked; sampling continues.
                if (!(Keyboard.Modifiers == ModifierKeys.Control && w.IsActive && tab is "Processes" or "Performance")) Refresh();
                StartNetworkRatesByDefault();
                if (quick) Tick();
            }, DispatcherPriority.Background), TaskScheduler.Default);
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
            if (gpus.Count > 0) Push("monitorGpu", gpus.Max(item => item.Utilization));
            if (disks.Count > 0) Push("monitorDisk", disks.Max(item => item.ActivePercent));
            if (nets.Count > 0)
            {
                Push("monitorDownload", nets.Sum(item => item.ReceiveBitsPerSecond));
                Push("monitorUpload", nets.Sum(item => item.SendBitsPerSecond));
            }
            monitor?.Refresh();
            TrackHistory();
        }

        void Refresh()
        {
            if (!loaded) return;
            if (compact) { RefreshCompact(); return; }
            RefreshDashboardStatus();
            switch (tab)
            {
                case "Processes": RefreshProcesses(); break;
                case "Details": RefreshDetails(); break;
                case "Performance": RefreshPerformance(); break;
                case "Connections": RefreshConnections(); break;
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
            processTable = new(w, ink, muted, faint, accent, edge) { AllowMultipleSelection = true, ProcessLayout = true };
            processTable.Columns.AddRange(
            [
                new TmColumn { Id = "process", Header = "Process", Width = 0, Sort = row => row.Sorts[0] },
                new TmColumn { Id = "pid", Header = "PID", Width = 58, Right = true, Sort = row => row.Sorts[1] },
                new TmColumn { Id = "cpu", Header = "CPU", Width = 58, Right = true, Heat = true, Sort = row => row.Sorts[2] },
                new TmColumn { Id = "memory", Header = "Memory", Width = 80, Right = true, Heat = true, Sort = row => row.Sorts[3] },
                new TmColumn { Id = "io-read", Header = "I/O read", Width = 76, Right = true, Heat = true, Sort = row => row.Sorts[4] },
                new TmColumn { Id = "io-write", Header = "I/O write", Width = 76, Right = true, Heat = true, Sort = row => row.Sorts[5] },
                new TmColumn { Id = "gpu", Header = "GPU", Width = 55, Right = true, Heat = true, Sort = row => row.Sorts[6] },
                new TmColumn { Id = "tcp", Header = "TCP", Width = 52, Right = true, Sort = row => row.Sorts[7] },
                new TmColumn { Id = "download", Header = "Download", Width = 80, Right = true, Heat = true, Sort = row => row.Sorts[8] },
                new TmColumn { Id = "upload", Header = "Upload", Width = 80, Right = true, Heat = true, Sort = row => row.Sorts[9] }
            ]);
            processTable.SortColumn = 2;
            processTable.SortDescending = true;
            EnableTableColumnResize(processTable, "Processes");
            ApplyProcessColumns();
            processTable.HeaderMenu = ShowProcessColumnMenu;
            processTable.ColumnMoved = MoveProcessColumn;
            processTable.SortChanged = Refresh;
            processTable.ToggleRequested += ToggleProcessRow;
            processTable.Activated += row =>
            {
                if (row.IsHeader) ToggleProcessRow(row);
                else if (!row.IsContext && SelectedProcesses(row).FirstOrDefault() is { } item) GoTo("Details", ProcessKey("d", item));
            };
            processTable.SelectionChanged += _ => UpdateProcessSelection();
            processTable.MenuFor = row => row.IsHeader || row.IsContext ? null : ProcessMenu(row);
            var modes = new WrapPanel { Margin = new Thickness(6, 4, 6, 3) };
            var modeButtons = new List<Button>();
            foreach (var mode in ProcessViews)
            {
                var button = Localized(w.Capsule(mode switch { "Apps" => "\uECAA", "Process tree" => "\uE8FD", _ => "\uE8FD" }, mode, () =>
                {
                    w.prefs.TaskManagerProcessView = mode;
                    w.Save();
                    processTable.Select(null);
                    foreach (var selector in modeButtons) NeonChrome.SetSelected(selector, Equals(selector.Tag, mode));
                    RefreshProcesses();
                    processTable.Root.Focus();
                }));
                button.Tag = mode;
                button.Margin = new Thickness(0, 0, 5, 0);
                button.Padding = new Thickness(9, 4, 9, 4);
                NeonChrome.SetSelected(button, mode == w.prefs.TaskManagerProcessView || mode == "Apps" &&
                    !ProcessViews.Contains(w.prefs.TaskManagerProcessView));
                modeButtons.Add(button);
                modes.Children.Add(button);
            }
            modes.Children.Add(BuildWindowPicker());
            var hide = Localized(w.Capsule("\uE8F2", "Hide Windows processes", () => { }));
            hide.Margin = new Thickness(5, 0, 0, 0);
            hide.Padding = new Thickness(9, 4, 9, 4);
            hide.ToolTip = "Show only apps and background programs. A search still finds Windows processes.";
            NeonChrome.SetSelected(hide, w.prefs.TaskManagerHideWindowsProcesses);
            hide.Click += (_, _) =>
            {
                w.prefs.TaskManagerHideWindowsProcesses = !w.prefs.TaskManagerHideWindowsProcesses;
                w.Save();
                NeonChrome.SetSelected(hide, w.prefs.TaskManagerHideWindowsProcesses);
                RefreshProcesses();
            };
            modes.Children.Add(hide);
            return BuildProcessDashboard(modes);
        }

        TmTable NewTable(bool multiple = false) => new(w, ink, muted, faint, accent, edge) { AllowMultipleSelection = multiple };

        void EnableTableColumnResize(TmTable table, string scope)
        {
            table.EnableColumnResize(w.prefs.TaskManagerColumnWidths?.GetValueOrDefault(scope), (id, width) =>
            {
                var settings = w.prefs.TaskManagerColumnWidths ??= new(StringComparer.Ordinal);
                if (width is { } value)
                {
                    if (!settings.TryGetValue(scope, out var columns)) settings[scope] = columns = new(StringComparer.Ordinal);
                    columns[id] = value;
                }
                else if (settings.TryGetValue(scope, out var columns))
                {
                    columns.Remove(id);
                    if (columns.Count == 0) settings.Remove(scope);
                }
                w.Save();
            });
        }

        void ToggleProcessRow(TmRow row)
        {
            var state = row.IsHeader ? collapsedGroups : row.Key.StartsWith("g:", StringComparison.Ordinal) ? expandedApps : collapsedProcesses;
            if (!state.Remove(row.Key)) state.Add(row.Key);
            RefreshProcesses();
        }

        void UpdateProcessSelection()
        {
            if (processTable == null) return;
            var selectedItems = processTable.SelectedRows.SelectMany(SelectedProcesses).DistinctBy(item => item.Pid).ToArray();
            RefreshProcessInspector(selectedItems);
            RefreshDashboardStatus();
        }

        void RefreshProcesses()
        {
            RefreshProcessVitals();
            if (processTable == null || sys == null) return;
            var query = search.Text.Trim();
            var rows = new List<TmRow>();
            var column = processTable.SortColumn;
            var descending = processTable.SortDescending;
            // "Hide Windows processes" keeps the list to apps and background programs; a search still finds everything.
            var visible = procs.Where(item => item.Pid != 0 && Matches(item, query) && ShownInProcesses(item, query.Length > 0)).ToList();
            IEnumerable<TmRow> Sort(IEnumerable<TmRow> source)
            {
                var comparer = Comparer<IComparable>.Create(Compare);
                var availableFirst = source.OrderBy(row => row.Sorts[column] == null);
                IComparable Value(TmRow row) => row.Sorts[column] ?? 0d;
                return (descending ? availableFirst.ThenByDescending(Value, comparer) : availableFirst.ThenBy(Value, comparer))
                    .ThenBy(row => row.Sorts[0]!, comparer).ThenBy(row => row.Key);
            }
            if (w.prefs.TaskManagerProcessView == "List") rows.AddRange(Sort(visible.Select(item => ChildRow(item, 0))));
            else if (w.prefs.TaskManagerProcessView == "Process tree")
            {
                var tree = new TaskManagerProcessTree(procs);
                if (collapsedProcesses.Count > 0) collapsedProcesses.IntersectWith(procs.Select(item => ProcessKey("p", item)));
                var matches = visible.Select(item => item.Pid).ToHashSet();
                var included = tree.MatchesWithParents(matches);
                void Append(IEnumerable<TaskProcess> branch, int depth)
                {
                    var siblings = branch.Where(item => included.Contains(item.Pid)).Select(item =>
                    {
                        var row = ChildRow(item, depth);
                        row.IsContext = !matches.Contains(item.Pid);
                        row.Expandable = tree.Children(item.Pid).Any(child => included.Contains(child.Pid));
                        row.Expanded = query.Length != 0 || !collapsedProcesses.Contains(row.Key);
                        return row;
                    });
                    foreach (var row in Sort(siblings))
                    {
                        rows.Add(row);
                        if (row.Expandable && row.Expanded) Append(tree.Children(((TaskProcess)row.Tag!).Pid), depth + 1);
                    }
                }
                Append(tree.Roots, 0);
            }
            else AppendAppGroups();
            processTable.SetRows(rows);
            UpdateProcessSelection();

            void AppendAppGroups()
            {
                foreach (var groupName in new[] { "Apps", "Background processes", "Windows processes" })
                {
                    var inGroup = visible.Where(item => item.Group == groupName).GroupBy(item => item.GroupKey).Select(group => group.ToList()).ToList();
                    if (inGroup.Count == 0) continue;
                    var groupKey = "h:" + groupName;
                    var collapsed = query.Length == 0 && collapsedGroups.Contains(groupKey);
                    var header = new TmRow { Key = groupKey, IsHeader = true, Title = $"{L(groupName)} ({inGroup.Count})", Expanded = !collapsed };
                    SetProcessColumns(header, header.Title, null, inGroup.SelectMany(group => group).ToArray());
                    rows.Add(header);
                    if (collapsed) continue;
                    var apps = inGroup.Select(members => AppRow(groupName, members));
                    foreach (var row in Sort(apps))
                    {
                        rows.Add(row);
                        if (row.Expandable && row.Expanded && row.Tag is TaskProcess[] members)
                        {
                            var children = processTable.Columns[column].Id is "download" or "upload" ? Sort(members.Select(child => ChildRow(child, 1))) :
                                members.OrderByDescending(item => item.Cpu).ThenByDescending(item => item.PrivateBytes).Select(child => ChildRow(child, 1));
                            rows.AddRange(children);
                        }
                    }
                }
            }
        }

        static int Compare(IComparable a, IComparable b)
        {
            if (a is string sa && b is string sb) return string.Compare(sa, sb, StringComparison.CurrentCultureIgnoreCase);
            return a.CompareTo(b);
        }

        TmRow AppRow(string group, List<TaskProcess> members)
        {
            var lead = members.FirstOrDefault(item => item.HasWindow) ?? members.OrderByDescending(item => item.PrivateBytes).First();
            var name = ProcessLabel(lead) + (members.Count > 1 ? $" ({members.Count})" : "");
            var status = members.Any(item => item.NotResponding) ? "Not responding" : members.All(item => item.Efficient) ? "Efficiency mode" : "";
            var key = "g:" + group + ":" + lead.GroupKey;
            var row = new TmRow
            {
                Key = key, Tag = members.ToArray(), Expandable = members.Count > 1, Expanded = expandedApps.Contains(key),
                Subtitle = ProcessSubtitle(lead.Name, status),
                Title = name, IconPath = TaskIcons.For(lead), Tip = (lead.Title is { Length: > 0 } title ? title + "\n" : "") + (lead.Path ?? lead.Name),
                Marker = members.Any(item => item.NotResponding) ? Solid("#FF6478") : group == "Apps" ? accent : null
            };
            SetProcessColumns(row, name, lead.Pid, members);
            return row;
        }

        static string ProcessKey(string prefix, TaskProcess item) => $"{prefix}:{item.Pid}:{item.Started.ToBinary()}";

        static string ProcessStatus(TaskProcess item, bool includeRunning = false) => L(EnglishStatus(item, includeRunning));

        static string EnglishStatus(TaskProcess item, bool includeRunning) => item.NotResponding ? "Not responding" :
            item.Suspended ? "Suspended" : item.LeakKind switch { "handles" => "Possible handle leak ", "children" => "Child processes piling up ", "leftover" => "Leftover process ", _ => "" } is { Length: > 0 } leak ? leak.TrimEnd() : item.Efficient ? "Efficiency mode" : includeRunning ? "Running" : "";

        TmRow ChildRow(TaskProcess item, int depth)
        {
            var row = new TmRow
            {
                Key = ProcessKey("p", item), Tag = item, Indent = Math.Min(depth, 12),
                Subtitle = ProcessSubtitle(item.Name, ProcessStatus(item)), IconPath = TaskIcons.For(item), Tip = item.Path ?? item.Name
            };
            SetProcessColumns(row, ProcessLabel(item), item.Pid, [item]);
            return row;
        }

        // ---- Details ----

        FrameworkElement BuildDetailsTab()
        {
            detailsTable = NewTable(multiple: true);
            detailsTable.SortColumn = 0;
            EnableTableColumnResize(detailsTable, "Details");
            ApplyDetailColumns();
            detailsTable.HeaderMenu = ShowDetailColumnMenu;
            detailsTable.ColumnMoved = MoveDetailColumn;
            detailsTable.SortChanged = Refresh;
            detailsTable.MenuFor = row => row.Tag is TaskProcess ? ProcessMenu(row) : null;
            detailsTable.Activated += row => { if (row.Tag is TaskProcess item) OpenFileLocation(item); };
            return detailsTable.BuildHorizontalScroller();
        }

        void RefreshDetails()
        {
            if (detailsTable == null) return;
            var query = search.Text.Trim();
            var column = detailsTable.SortColumn;
            var descending = detailsTable.SortDescending;
            var visible = VisibleDetailColumns();
            if (detailsTable.Columns.Count != visible.Length) ApplyDetailColumns();
            column = Math.Min(detailsTable.SortColumn, visible.Length - 1);
            var rows = procs.Where(item => Matches(item, query)).Select(item => DetailRow(item, visible)).ToList();
            var ordered = descending ? rows.OrderByDescending(row => row.Sorts[column] ?? "", Comparer<IComparable>.Create(Compare)) : rows.OrderBy(row => row.Sorts[column] ?? "", Comparer<IComparable>.Create(Compare));
            detailsTable.SetRows(ordered.ThenBy(row => row.Key, StringComparer.Ordinal).ToList());
        }

        // ---- Process actions ----

        TaskProcess[] SelectedProcesses(TmRow row) => row.Tag switch { TaskProcess[] group => group, TaskProcess single => [single], _ => [] };

        ContextMenu ProcessMenu(TmRow row)
        {
            var menu = w.AcrylicMenu();
            var table = tab == "Details" ? detailsTable : processTable;
            var chosen = table?.SelectedRows.ToArray() ?? [];
            var batch = chosen.Length > 1 && chosen.Any(selected => selected.Key == row.Key);
            var items = batch ? chosen.SelectMany(SelectedProcesses).DistinctBy(item => item.Pid).ToArray() : SelectedProcesses(row);
            var lead = items.FirstOrDefault(item => item.HasWindow) ?? items.FirstOrDefault();
            if (lead == null) return menu;
            var details = tab == "Details";
            // Short menu: an icon row for the most used actions, a few frequent rows, everything else grouped in submenus.
            var shell = TaskManagerData.IsShellExplorer(lead) && !batch;
            menu.Items.Add(IconRow(
                new MenuIcon(batch ? "End selected tasks (Del)" : "End task (Del)", "\uE74D", "#FFA5B8", () => EndTask(items, tree: false)),
                new MenuIcon("End process tree", "\uE7BA", "#FFBC89", () => EndTask(items, tree: true)),
                new MenuIcon("Open file location", "\uE8B7", "#FAC48D", () => OpenFileLocation(lead), !batch && lead.Path != null),
                new MenuIcon(details ? "Properties" : "Go to details", details ? "\uE946" : "\uE8FD", "#9BBCFF",
                    () => { if (details) { if (lead.Path != null) w.ShowItemProperties(lead.Path); } else GoTo("Details", ProcessKey("d", lead)); }, !batch)));
            menu.Items.Add(new Separator());
            if (row.Expandable && !batch)
                menu.Items.Add(MenuAction(row.Expanded ? "Collapse" : "Expand", () => ToggleProcessRow(row), null, "\uE70D"));
            if (lead.HasWindow && !batch)
            {
                menu.Items.Add(MenuAction("Switch to", () => ChangeWindow(lead, TaskWindowAction.Activate), null, "\uE8A7"));
                var window = MenuEntry("Window", "\uE737");
                foreach (var action in new[] { TaskWindowAction.Restore, TaskWindowAction.Minimize, TaskWindowAction.Maximize, TaskWindowAction.Close })
                    window.Items.Add(MenuAction(action.ToString(), () => ChangeWindow(lead, action), null, null));
                menu.Items.Add(window);
            }
            if (shell) menu.Items.Add(MenuAction("Restart Windows Explorer", RestartExplorer, null, "\uE72C"));
            menu.Items.Add(MenuAction(items.All(item => item.Efficient) ? "Turn off efficiency mode" : "Efficiency mode", () => ToggleEfficiency(items), null, "\uE9D2"));
            if (!batch)
            {
                menu.Items.Add(MenuAction("Search online", () => SearchOnline(lead), null, "\uE721"));
                menu.Items.Add(MenuAction("Go to service(s)", () => GoToServices(lead), null, "\uE713"));
            }
            menu.Items.Add(new Separator());

            var priority = MenuEntry("Priority", "\uE8D2");
            foreach (var level in new[] { "Realtime", "High", "Above normal", "Normal", "Below normal", "Low" })
                priority.Items.Add(CheckedMenu(level, items.All(item => item.Priority == level), () => SetPriority(items, level)));
            priority.Items.Add(new Separator());
            var memoryPriority = MenuEntry("Memory priority", "\uEEA1");
            for (uint index = 1; index <= ProcessMemoryPriorities.Length; index++)
            {
                var level = index;
                memoryPriority.Items.Add(CheckedMenu(MemoryPriorityName(level), items.All(item => item.MemoryPriority == level), () => SetMemoryPriority(items, level)));
            }
            priority.Items.Add(memoryPriority);
            var ioPriority = MenuEntry("I/O priority", "\uE8B7");
            for (var index = 0; index < TaskManagerData.IoPriorities.Length; index++)
            {
                var level = index;
                ioPriority.Items.Add(CheckedMenu(TaskManagerData.IoPriorities[level], items.All(item => item.IoPriority == level), () => SetIoPriority(items, level)));
            }
            priority.Items.Add(ioPriority);
            if (!batch) priority.Items.Add(MenuAction("Set affinity…", () => SetAffinity(lead), null, "\uE950"));
            if (!batch && lead.Path != null)
                priority.Items.Add(CheckedMenu("Enable efficiency mode on future launches", w.prefs.TaskManagerEfficiencyRules.Contains(lead.Path), () => SetEfficiencyRule(lead)));
            menu.Items.Add(priority);

            var control = MenuEntry("Process", "\uE9F5");
            control.Items.Add(MenuAction("Suspend", () => Suspend(items, true), null, "\uE769"));
            control.Items.Add(MenuAction("Resume", () => Suspend(items, false), null, "\uE768"));
            if (!batch)
            {
                control.Items.Add(MenuAction("Create memory dump file…", () => CreateDump(lead), null, "\uE74E"));
                control.Items.Add(CheckedMenu("Always show this program", InList(w.prefs.TaskManagerAlwaysShow, lead), () => ToggleList(() => w.prefs.TaskManagerAlwaysShow, list => w.prefs.TaskManagerAlwaysShow = list, lead)));
                control.Items.Add(CheckedMenu("Hide this program", InList(w.prefs.TaskManagerAlsoHide, lead), () => ToggleList(() => w.prefs.TaskManagerAlsoHide, list => w.prefs.TaskManagerAlsoHide = list, lead)));
                if (lead.PossibleLeak || InList(w.prefs.TaskManagerLeakIgnore, lead))
                    control.Items.Add(CheckedMenu("Ignore leak warnings for this program", InList(w.prefs.TaskManagerLeakIgnore, lead), () => ToggleList(() => w.prefs.TaskManagerLeakIgnore, list => w.prefs.TaskManagerLeakIgnore = list, lead)));
                if (lead.Path != null)
                    control.Items.Add(CheckedMenu("Watch this program", w.prefs.TaskManagerWatched?.Contains(lead.Path, StringComparer.OrdinalIgnoreCase) == true, () => ToggleWatch(lead)));
                var debug = MenuAction("Debug", () => DebugProcess(lead), null, "\uEBE8");
                debug.IsEnabled = debuggerCommand.Value != null;
                debug.ToolTip = debuggerCommand.Value ?? "No just-in-time debugger is registered with Windows.";
                control.Items.Add(debug);
                control.Items.Add(MenuAction("Show network connections…", () => ShowConnections(items), null, "\uE968"));
                control.Items.Add(MenuAction("Show loaded modules…", () => ShowModules(lead), null, "\uE74C"));
                control.Items.Add(MenuAction("End all with this name", () => EndAllNamed(lead), null, "\uE74D"));
            }
            else control.Items.Add(MenuAction("Show network connections…", () => ShowConnections(items), null, "\uE968"));
            menu.Items.Add(control);

            var copy = MenuEntry("Copy", "\uE8C8");
            copy.Items.Add(MenuAction(batch ? "Copy selected rows" : "Copy row", () => CopyProcessRows(batch ? chosen : [row]), "Ctrl+C", "\uE8C8"));
            if (!batch)
            {
                copy.Items.Add(MenuAction("Copy name", () => w.CopyText(lead.Name), null, "\uE8C8"));
                copy.Items.Add(MenuAction("Copy PID", () => w.CopyText(lead.Pid.ToString(CultureInfo.InvariantCulture)), null, "\uE8C8"));
                if (lead.Path != null) copy.Items.Add(MenuAction("Copy path", () => w.CopyText(lead.Path), null, "\uE8C8"));
                copy.Items.Add(MenuAction("Copy command line", () => CopyCommandLine(lead), null, "\uE8C8"));
            }
            menu.Items.Add(copy);
            if (!batch) menu.Items.Add(LimitsMenu(lead));
            if (!batch && details) menu.Items.Add(MenuAction("Properties", () => { if (lead.Path != null) w.ShowItemProperties(lead.Path); }, null, "\uE946"));
            return menu;
        }

        void GoTo(string target, string key)
        {
            Select(target);
            if (target != "Details") return;
            if (key.StartsWith("d:", StringComparison.Ordinal) && int.TryParse(key.AsSpan(2), out var pid) &&
                procs.FirstOrDefault(item => item.Pid == pid) is { } process)
                key = ProcessKey("d", process);
            Refresh();
            detailsTable?.Select(key);
            detailsTable?.ShowSelection();
        }

        async void GoToServices(TaskProcess item)
        {
            Select("Services");
            if (serviceRead != null) await serviceRead;
            if (tab != "Services") return;
            var match = services.FirstOrDefault(service => service.Pid == item.Pid);
            if (match != null)
            {
                servicesTable?.Select("s:" + match.Name);
                servicesTable?.ShowSelection();
            }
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

        void ChangeWindow(TaskProcess item, TaskWindowAction action)
        {
            if (!TaskManagerData.ChangeWindow(item, action)) w.Notify("Windows could not change this app's window.");
        }

        void EndSelected(bool tree, bool confirmBatch = true)
        {
            var items = SelectedList();
            if (items.Length == 0) { w.Notify("Select a process first."); return; }
            EndTask(items, tree, confirmBatch);
        }

        async void EndTask(TaskProcess[] items, bool tree, bool confirmBatch = true)
        {
            if (items.Length == 0) return;
            // Ending the desktop shell would leave no taskbar: offer what is almost always meant, a restart.
            if (!tree && items.Length == 1 && TaskManagerData.IsShellExplorer(items[0]))
            {
                if (w.ConfirmAction("Windows Explorer", "Restart Windows Explorer?", "The taskbar and desktop disappear for a moment and come back. Open folder windows close.",
                    "Restart", "")) RestartExplorer();
                return;
            }
            var hierarchy = tree ? new TaskManagerProcessTree(procs) : null;
            var targets = (hierarchy == null ? items : items.SelectMany(hierarchy.ChildrenFirst)).DistinctBy(item => (item.Pid, item.Started)).ToArray();
            var windows = targets.Any(item => item.Group == "Windows processes" || item.Pid <= 4);
            var name = targets.Length == 1 ? ProcessLabel(targets[0]) : $"{targets.Length} processes";
            if ((windows || confirmBatch && targets.Length > 1) && !w.ConfirmAction("End task", $"End {name}?",
                windows ? "Ending a Windows process can make Windows unstable or restart it. Unsaved data is lost." : "The selected processes may lose unsaved data.",
                "End task", "", destructive: true)) return;
            var closing = !tree && targets.Where(item => item.HasWindow && item.Pid != Environment.ProcessId)
                .Count(item => TaskManagerData.ChangeWindow(item, TaskWindowAction.Close)) > 0;
            if (closing) await Task.Delay(1800);
            var denied = new List<TaskProcess>();
            foreach (var process in targets.Where(item => item.Pid != Environment.ProcessId))
            {
                if (TaskManagerData.EndCurrentProcess(process.Pid, TaskManagerData.StartIdentity(process)) == TaskProcessChange.Denied) denied.Add(process);
            }
            if (denied.Count > 0)
            {
                try
                {
                    var elevatedTargets = denied.Where(item => item.Pid > 4 && TaskManagerData.StartIdentity(item) > 0).ToArray();
                    var launcher = Environment.ProcessPath;
                    if (elevatedTargets.Length == 0 || launcher == null || !Path.GetFileName(launcher).StartsWith("Fylr", StringComparison.OrdinalIgnoreCase))
                    {
                        w.Notify("Windows could not end every selected process.");
                    }
                    else
                    {
                        var arguments = new[] { "--end-task-processes" }.Concat(elevatedTargets.SelectMany(item => new[]
                        {
                            item.Pid.ToString(CultureInfo.InvariantCulture), TaskManagerData.StartIdentity(item).ToString(CultureInfo.InvariantCulture)
                        })).ToArray();
                        var exit = await WindowsManagementQuery.RunApprovedTool(launcher, arguments);
                        w.Notify(exit == 0 && elevatedTargets.Length == denied.Count ? "Ended " + name + "." : "Windows could not end every selected process.");
                    }
                }
                catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error)) { w.Notify("Windows could not end " + name + "."); }
            }
            else w.Notify("Ended " + name + ".");
            if (targets.FirstOrDefault(item => item.Pid == Environment.ProcessId) is { } ownProcess)
                TaskManagerData.EndCurrentProcess(ownProcess.Pid, TaskManagerData.StartIdentity(ownProcess));
            Tick();
        }

        static bool ProcessAlive(int pid)
        {
            try { using var process = Process.GetProcessById(pid); return !process.HasExited; }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return false; }
        }

        void ToggleEfficiency(TaskProcess[]? chosen = null)
        {
            var items = chosen ?? SelectedList();
            if (items.Length == 0) { w.Notify("Select a process first."); return; }
            var on = !items.All(item => item.Efficient);
            var ok = items.Count(item => TaskManagerData.SetCurrentEfficiency(item, on));
            ReportProcessChange(on ? "Enabled efficiency mode" : "Disabled efficiency mode", ok, items.Length);
            Tick();
        }

        TaskProcess[] SelectedList()
        {
            var table = tab == "Details" ? detailsTable : processTable;
            return table?.SelectedRows.SelectMany(SelectedProcesses).DistinctBy(item => item.Pid).ToArray() ?? [];
        }

        void SetPriority(TaskProcess[] items, string level)
        {
            if (level == "Realtime" && !w.ConfirmAction("Set priority", "Run at realtime priority?",
                "A realtime process can take the processor from Windows itself and make the PC stop responding.", "Set realtime", "")) return;
            var ok = items.Count(item => TaskManagerData.SetCurrentPriority(item, level));
            ReportProcessChange("Changed priority", ok, items.Length);
            Tick();
        }

        static readonly Lazy<string?> debuggerCommand = new(TaskManagerNative.Debugger);

        void DebugProcess(TaskProcess item)
        {
            if (!w.ConfirmAction("Debug", "Attach the debugger to " + ProcessLabel(item) + "?",
                "The registered debugger takes control of the program. Ending the debugger may end the program too.", "Debug", "\uEBE8")) return;
            var result = TaskManagerNative.fylrtm_debug((uint)item.Pid);
            w.Notify(result switch { 0 => "Debugger started.", 2 => "No just-in-time debugger is registered with Windows.", _ => "Windows could not start the debugger." });
        }

        void SetIoPriority(TaskProcess[] items, int level)
        {
            var ok = items.Count(item => TaskManagerData.SetCurrentIoPriority(item, level));
            ReportProcessChange("Changed I/O priority", ok, items.Length);
            Tick();
        }

        async void RestartExplorer()
        {
            var ok = await Task.Run(TaskManagerData.RestartExplorer);
            w.Notify(ok ? "Restarted Windows Explorer." : "Windows could not restart Explorer.");
            Tick();
        }

        void Suspend(TaskProcess[] items, bool suspend)
        {
            var ok = items.Count(item => TaskManagerData.SuspendCurrent(item, suspend));
            ReportProcessChange(suspend ? "Suspended" : "Resumed", ok, items.Length);
        }

        void ReportProcessChange(string action, int succeeded, int total) => w.Notify(succeeded == 0
            ? "Windows could not change the selected processes." : $"{action} for {succeeded} of {total} {(total == 1 ? "process" : "processes")}.");

        void CreateDump(TaskProcess item)
        {
            var path = w.ChoosePickerPath("Save the memory dump", null, [("Dump files", [".dmp"])],
                Path.GetFileNameWithoutExtension(item.Name) + ".DMP", allowExistingFile: true);
            if (path == null) return;
            if (!Path.HasExtension(path)) path += ".DMP";
            if (File.Exists(path) && !w.ConfirmAction("Replace memory dump", "Replace " + Path.GetFileName(path) + "?",
                    "The existing dump file will be overwritten.", "Replace", "\uE74E", destructive: true)) return;
            w.Notify(TaskManagerData.WriteDump(item.Pid, path) ? "Dump file saved." : "Windows could not create the dump file.");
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
            var command = Environment.ExpandEnvironmentVariables(text.Trim());
            var path = command.Trim('"');
            if (Path.IsPathFullyQualified(path))
            {
                if (ProtectedFiles.IsLocked(path)) { w.OpenPath(path); return; }
                if (!w.AuthorizeAppLaunch(path)) return;
            }
            var elevated = TaskManagerNative.fylrtm_is_elevated() != 0;
            var admin = w.ConfirmAction("Run new task", "Run with administrator rights?", elevated
                ? "Fylr runs as administrator. Choose Run elevated to keep that; otherwise the task runs as you, without administrator rights."
                : "Choose Yes to run it elevated. Windows asks you to approve it.", "Run elevated", "");
            // From an elevated Fylr, "not elevated" really means the standard user: the engine starts it under the desktop shell.
            if (elevated && !admin)
            {
                var line = Path.IsPathFullyQualified(path) && !command.StartsWith('"') ? "\"" + path + "\"" : command;
                if (TaskManagerNative.fylrtm_run_unelevated(line) == 0) return;
                if (TaskManagerNative.fylrtm_run_unelevated("cmd.exe /c " + text.Trim()) == 0) return;
                w.Notify("Windows cannot find “" + text.Trim() + "”.");
                return;
            }
            try
            {
                var info = new ProcessStartInfo(command) { UseShellExecute = true };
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
