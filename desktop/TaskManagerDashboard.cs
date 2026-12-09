using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    sealed partial class TaskManagerPage
    {
        sealed record Vital(TextBlock Value, TextBlock Detail, TmGraph Graph);

        readonly Dictionary<string, Vital> processVitals = new();
        TextBlock? dashboardStatus, updateStatus;
        TextBlock? inspectorTitle, inspectorSubtitle, inspectorFacts;
        TextBlock? inspectorCpu, inspectorMemory;
        Button? inspectorDetails, inspectorEndTask, inspectorPerformance;
        TaskProcess[] inspected = [];

        static GroupBox TaskManagerGroup(string id, string name, FrameworkElement content)
        {
            var group = new GroupBox
            {
                Content = content,
                Template = new ControlTemplate(typeof(GroupBox)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) }
            };
            AutomationProperties.SetAutomationId(group, id);
            AutomationProperties.SetName(group, name);
            return group;
        }

        static Border DashboardSurface(FrameworkElement content, double radius = 9)
        {
            var border = new Border { Child = content, CornerRadius = new CornerRadius(radius), BorderThickness = new Thickness(1) };
            border.SetResourceReference(Border.BackgroundProperty, "FylrFieldFill");
            border.SetResourceReference(Border.BorderBrushProperty, "FylrFieldEdge");
            return border;
        }

        FrameworkElement BuildDashboardStatus()
        {
            var status = new DockPanel { Margin = new Thickness(1, 6, 1, 0) };
            dashboardStatus = Text("", 11, muted);
            dashboardStatus.TextTrimming = TextTrimming.CharacterEllipsis;
            updateStatus = Text("", 11, muted);
            DockPanel.SetDock(updateStatus, Dock.Right);
            status.Children.Add(updateStatus);
            var fewer = FewerDetailsButton();
            DockPanel.SetDock(fewer, Dock.Left);
            status.Children.Add(fewer);
            status.Children.Add(dashboardStatus);
            return status;
        }

        void RefreshDashboardStatus()
        {
            if (dashboardStatus == null || updateStatus == null) return;
            var counts = sys is { } system ? $"{system.ProcessCount:N0} processes   ·   {system.ThreadCount:N0} threads   ·   {system.HandleCount:N0} handles" : "Waiting for system data";
            dashboardStatus.Text = tab == "Processes" && inspected.Length > 0 ? $"{inspected.Length:N0} selected   ·   {counts}" : counts;
            var network = tab == "Processes" && !paused ? processNetworkStatus switch
            {
                ProcessNetworkStatus.Denied => "Windows approval is needed for live app network rates",
                ProcessNetworkStatus.Unavailable => "App network rates unavailable",
                ProcessNetworkStatus.LostSamples => "Windows dropped network samples",
                ProcessNetworkStatus.Waiting => "Measuring app network rates…",
                _ => null
            } : null;
            if (network != null) dashboardStatus.Text += "   ·   " + network;
            dashboardStatus.ToolTip = tab == "Processes" && !paused && processNetworkStatus == ProcessNetworkStatus.Denied
                ? "Choose Enable network rates and approve the Windows prompt. Fylr's file manager can keep running normally."
                : network;
            UpdateNetworkRatePermissionButton();
            updateStatus.Text = paused ? "Updates paused" : $"Refresh interval {timer.Interval.TotalSeconds:0.##} s";
        }

        FrameworkElement BuildProcessDashboard(FrameworkElement modes)
        {
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition());
            root.Children.Add(BuildProcessVitals());

            var workspace = new Grid();
            workspace.ColumnDefinitions.Add(new ColumnDefinition());
            workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
            var table = new DockPanel();
            DockPanel.SetDock(modes, Dock.Top);
            table.Children.Add(modes);
            table.Children.Add(processTable!.BuildHorizontalScroller());
            workspace.Children.Add(DashboardSurface(table));

            var inspector = BuildProcessInspector();
            Grid.SetColumn(inspector, 2);
            workspace.Children.Add(inspector);
            // In a small window the table keeps the room; the side panel returns when the window is wider.
            workspace.SizeChanged += (_, _) =>
            {
                var show = workspace.ActualWidth >= 1040;
                inspector.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                workspace.ColumnDefinitions[1].Width = new GridLength(show ? 6 : 0);
                workspace.ColumnDefinitions[2].Width = new GridLength(show ? 200 : 0);
            };
            Grid.SetRow(workspace, 1);
            root.Children.Add(workspace);
            return root;
        }

        FrameworkElement BuildProcessVitals()
        {
            var strip = new UniformGrid { Columns = 5, Margin = new Thickness(-3, 0, -3, 5) };
            strip.SizeChanged += (_, _) =>
            {
                var columns = strip.ActualWidth < 650 ? 3 : 5;
                if (strip.Columns != columns) strip.Columns = columns;
            };
            Add("cpu", "CPU", CpuColor, () => "cpu");
            Add("memory", "Memory", MemoryColor, () => "mem");
            Add("disk", "Disk", DiskColor, () => disks.OrderByDescending(item => item.ActivePercent).FirstOrDefault() is { } disk ? "disk:" + disk.Instance : "cpu");
            Add("network", "Network", NetColor, () => nets.OrderByDescending(item => item.ReceiveBitsPerSecond + item.SendBitsPerSecond).FirstOrDefault() is { } net ? "net:" + net.Id : "cpu");
            Add("gpu", "GPU", GpuColor, () => gpus.OrderByDescending(item => item.Utilization).FirstOrDefault() is { } gpu ? "gpu:" + gpu.Id : "cpu");
            return TaskManagerGroup("FylrTaskManagerVitals", "Live resource usage", strip);

            void Add(string id, string label, Brush color, Func<string> performancePage)
            {
                var card = new DockPanel();
                var graph = new TmGraph
                {
                    Height = 30, ClipToBounds = true, VerticalAlignment = VerticalAlignment.Center, Compact = true,
                    LineBrush = color, FillBrush = new SolidColorBrush(((SolidColorBrush)color).Color) { Opacity = .20 },
                    BackBrush = Brushes.Transparent, MinWidth = 32, Margin = new Thickness(5, 0, 0, 0)
                };
                var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                var caption = Text(L(label), 11, muted, FontWeights.SemiBold);
                var value = Text("—", 15, ink, FontWeights.SemiBold);
                var detail = Text("", 10.5, muted);
                // Readings ("12%", "25.3 GB in use") keep left-to-right order in a right-to-left page.
                value.FlowDirection = detail.FlowDirection = FlowDirection.LeftToRight;
                if (TaskManagerLanguage.RightToLeft) value.HorizontalAlignment = detail.HorizontalAlignment = HorizontalAlignment.Right;
                value.TextTrimming = TextTrimming.CharacterEllipsis;
                detail.TextTrimming = TextTrimming.CharacterEllipsis;
                detail.MaxWidth = 114;
                labels.Children.Add(caption);
                labels.Children.Add(value);
                labels.Children.Add(detail);
                DockPanel.SetDock(labels, Dock.Left);
                card.Children.Add(labels);
                card.Children.Add(graph);
                var button = ButtonFor(card, () => { perfKey = performancePage(); perfBuilt = ""; Select("Performance"); }, $"{label} performance");
                button.Padding = new Thickness(8, 3, 8, 3);
                button.Margin = new Thickness(3, 0, 3, 4);
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                button.SetResourceReference(Control.BackgroundProperty, "FylrFieldFill");
                button.SetResourceReference(Control.BorderBrushProperty, "FylrFieldEdge");
                AutomationProperties.SetName(button, $"{label} performance");
                AutomationProperties.SetAutomationId(button, "FylrTaskManagerVital" + id);
                strip.Children.Add(button);
                processVitals[id] = new(value, detail, graph);
            }
        }

        void RefreshProcessVitals()
        {
            if (sys is not { } system || processVitals.Count == 0) return;
            var used = system.MemoryTotal - system.MemoryAvailable;
            var fastestDisk = disks.OrderByDescending(item => item.ActivePercent).FirstOrDefault();
            var busiestGpu = gpus.OrderByDescending(item => item.Utilization).FirstOrDefault();
            var download = nets.Sum(item => item.ReceiveBitsPerSecond);
            var upload = nets.Sum(item => item.SendBitsPerSecond);
            var downloads = Series("monitorDownload");
            var uploads = Series("monitorUpload");
            Update("cpu", Percent(system.Cpu), system.CpuMhz > 0 ? FormatSpeed(system.CpuMhz) : "", Series("cpu"));
            Update("memory", system.MemoryTotal > 0 ? Percent(used * 100d / system.MemoryTotal) : "—",
                system.MemoryTotal > 0 ? $"{Megabytes(used)} in use" : "Unavailable", Series("mem"));
            Update("disk", fastestDisk is { } disk ? Percent(disk.ActivePercent) : "—",
                fastestDisk is { } named ? DiskName(named) : "Unavailable", fastestDisk == null ? [] : Series("monitorDisk"));
            Update("network", nets.Count > 0 ? $"↓ {Bits(download)}" : "—", nets.Count > 0 ? $"↑ {Bits(upload)}" : "Unavailable",
                nets.Count > 0 ? downloads : [], nets.Count > 0 ? uploads : [], Math.Max(1_000_000, downloads.Concat(uploads).DefaultIfEmpty().Max()));
            Update("gpu", busiestGpu is { } gpu ? Percent(gpu.Utilization) : "—",
                busiestGpu is { } graphics ? graphics.Name.Length > 0 ? graphics.Name : "Busiest GPU" : "Unavailable",
                busiestGpu == null ? [] : Series("monitorGpu"));

            void Update(string id, string value, string detail, IReadOnlyList<double> data, IReadOnlyList<double>? secondary = null, double max = 100)
            {
                var vital = processVitals[id];
                vital.Value.Text = value;
                vital.Detail.Text = detail;
                vital.Graph.Max = max;
                vital.Graph.Primary = data;
                vital.Graph.Secondary = secondary;
                vital.Graph.SecondLineBrush = CpuColor;
                vital.Graph.InvalidateVisual();
            }
        }

        FrameworkElement BuildProcessInspector()
        {
            var content = new StackPanel { Margin = new Thickness(13, 11, 13, 11) };
            inspectorTitle = Text("This PC", 17, ink, FontWeights.SemiBold);
            inspectorTitle.TextTrimming = TextTrimming.CharacterEllipsis;
            inspectorSubtitle = Text("", 11, muted);
            inspectorSubtitle.TextWrapping = TextWrapping.Wrap;
            inspectorSubtitle.Margin = new Thickness(0, 3, 0, 8);
            inspectorFacts = Text("", 12, ink);
            inspectorFacts.TextWrapping = TextWrapping.Wrap;
            inspectorFacts.LineHeight = 19;
            content.Children.Add(inspectorTitle);
            content.Children.Add(inspectorSubtitle);
            var metrics = new UniformGrid { Columns = 2, Margin = new Thickness(-2, 1, -2, 8) };
            inspectorCpu = Metric("CPU", CpuColor);
            inspectorMemory = Metric("Memory", MemoryColor);
            content.Children.Add(metrics);
            var commands = new WrapPanel { Margin = new Thickness(0, 0, 0, 9) };
            inspectorPerformance = Add("Open performance", "\uE9D9", () => Select("Performance"));
            inspectorDetails = Add("Go to details", "\uE8FD", () =>
            {
                if (inspected is [var process]) GoTo("Details", ProcessKey("d", process));
            });
            inspectorEndTask = Add("End selected", "\uE74D", () => EndSelected(tree: false));
            content.Children.Add(commands);
            content.Children.Add(inspectorFacts);
            RefreshProcessInspector([]);
            return TaskManagerGroup("FylrTaskManagerInspector", "Process and PC inspector", DashboardSurface(new ScrollViewer
            {
                Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            }));

            TextBlock Metric(string name, Brush color)
            {
                var panel = new StackPanel { Margin = new Thickness(8, 5, 8, 5) };
                panel.Children.Add(Text(L(name), 11, muted));
                var reading = Text("—", 15, ink, FontWeights.SemiBold);
                reading.FlowDirection = FlowDirection.LeftToRight;
                if (TaskManagerLanguage.RightToLeft) reading.HorizontalAlignment = HorizontalAlignment.Right;
                reading.TextTrimming = TextTrimming.CharacterEllipsis;
                panel.Children.Add(reading);
                var tile = DashboardSurface(panel, 6);
                tile.Margin = new Thickness(2, 0, 2, 0);
                tile.BorderBrush = new SolidColorBrush(((SolidColorBrush)color).Color) { Opacity = .45 };
                metrics.Children.Add(tile);
                return reading;
            }

            Button Add(string label, string glyph, Action click)
            {
                var button = w.Capsule(glyph, label, click);
                button.Margin = new Thickness(0, 0, 5, 4);
                button.Padding = new Thickness(7, 5, 7, 5);
                commands.Children.Add(button);
                return button;
            }
        }

        // Command line and architecture are read on demand and kept per process identity.
        (int Pid, DateTime Started, string? CommandLine, string? Architecture) inspectedDetails;

        (string? CommandLine, string? Architecture) InspectedDetails(TaskProcess item)
        {
            if (inspectedDetails.Pid != item.Pid || inspectedDetails.Started != item.Started)
            {
                var (commandLine, architecture) = TaskManagerNative.Details(item.Pid);
                inspectedDetails = (item.Pid, item.Started, commandLine, architecture);
            }
            return (inspectedDetails.CommandLine, inspectedDetails.Architecture);
        }

        TaskSensors? sensors;
        DateTime sensorsAt;

        // Temperatures and power Windows reports without a driver: ACPI thermal zones, NVIDIA GPUs, battery wear.
        string SensorFacts()
        {
            if ((DateTime.UtcNow - sensorsAt).TotalSeconds > 2) { sensors = TaskManagerData.ReadSensors(); sensorsAt = DateTime.UtcNow; }
            if (sensors == null) return "";
            var text = new System.Text.StringBuilder();
            foreach (var zone in sensors.Zones.Take(3)) text.Append($"\n{L("Thermal zone")} {zone.Name} · {zone.Celsius:0} °C");
            foreach (var gpu in sensors.NvidiaGpus)
                text.Append($"\n{gpu.Name} · " + string.Join(" · ", new[]
                {
                    gpu.Celsius is { } celsius ? celsius + " °C" : null, gpu.Watts is { } watts ? watts.ToString("0", CultureInfo.CurrentCulture) + " W" : null,
                    gpu.FanPercent is { } fan ? L("fan") + " " + fan + "%" : null, gpu.Mhz is { } mhz ? mhz + " MHz" : null
                }.Where(part => part != null)));
            foreach (var battery in sensors.Batteries)
                text.Append($"\n{L("Battery health")} · " + (battery.HealthPercent is { } health ? health.ToString("0", CultureInfo.CurrentCulture) + "%" : "—") +
                    (battery.Cycles > 0 ? $" · {battery.Cycles} {L("cycles")}" : "") +
                    (battery.RateMilliwatts is { } rate && rate != 0 ? $" · {Math.Abs(rate) / 1000d:0.0} W {(rate < 0 ? L("discharging") : L("charging"))}" : ""));
            return text.Length == 0 ? "" : "\n" + text;
        }

        void RefreshProcessInspector(TaskProcess[] selection)
        {
            if (inspectorTitle == null || inspectorSubtitle == null || inspectorFacts == null ||
                inspectorCpu == null || inspectorMemory == null || inspectorDetails == null ||
                inspectorEndTask == null || inspectorPerformance == null) return;
            inspected = selection;
            inspectorPerformance.Visibility = selection.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            inspectorDetails.Visibility = selection.Length == 1 ? Visibility.Visible : Visibility.Collapsed;
            inspectorEndTask.Visibility = selection.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (selection.Length == 0)
            {
                inspectorTitle.Text = L("This PC");
                inspectorSubtitle.Text = Environment.MachineName;
                inspectorCpu.Text = sys is { } readings ? Percent(readings.Cpu) : "—";
                inspectorMemory.Text = sys is { MemoryTotal: > 0 } memory ? Megabytes(memory.MemoryTotal - memory.MemoryAvailable) : "—";
                if (sys is not { } system) { inspectorFacts.Text = "Waiting for system data"; return; }
                var topology = TaskManagerCpuTopology.Current;
                var cpu = topology.Cores.Length > 0 ? $"{topology.Cores.Length} cores · {topology.ThreadCount} logical processors" : $"{system.LogicalProcessors} logical processors";
                var disk = disks.Count == 1 ? DiskName(disks[0]) : $"{disks.Count} monitored";
                var network = nets.Count == 1 ? nets[0].Name : $"{nets.Count} monitored";
                var graphics = gpus.Count == 1 && gpus[0].Name.Length > 0 ? gpus[0].Name : $"{gpus.Count} monitored";
                inspectorFacts.Text = $"{TaskManagerSystem.ProcessorName()}\n{cpu}\n\n" +
                    L("Installed memory") + $" · {Megabytes(system.MemoryTotal)}\n\n" +
                    L("Disk") + $" · {disk}\n" + L("Network") + $" · {network}\n" + L("GPU") + $" · {graphics}\n\n" + L("Uptime") + $" · {system.Uptime:d\\.hh\\:mm\\:ss}" +
                    (system.BatteryPercent is { } battery ? $"\n" + L("Battery") + $" · {battery}%" + (system.OnAcPower ? " · plugged in" :
                        system.BatteryRemaining is { } left ? $" · {left:h\\:mm} left" : "") : "") + SensorFacts();
                return;
            }

            inspectorTitle.Text = selection.Length == 1 ? ProcessLabel(selection[0]) : $"{selection.Length:N0} processes selected";
            inspectorSubtitle.Text = selection.Length == 1 ? $"{selection[0].Name} · PID {selection[0].Pid}" : "";
            inspectorCpu.Text = Percent(selection.Sum(item => item.Cpu));
            inspectorMemory.Text = Megabytes(selection.Sum(item => item.PrivateBytes));
            var read = SumProcessIo(selection, item => item.ReadBytesPerSecond);
            var write = SumProcessIo(selection, item => item.WriteBytesPerSecond);
            var (download, upload) = SumProcessNetwork(selection);
            var facts = L("I/O read") + $" · {ProcessRate(read)}\n" + L("I/O write") + $" · {ProcessRate(write)}\n" + L("GPU") + $" · {Percent(selection.Sum(item => item.Gpu))}\n" +
                L("Download") + $" · {ProcessRate(download)}\n" + L("Upload") + $" · {ProcessRate(upload)}\n" +
                L("TCP connections") + $" · {selection.Sum(item => connectionCount.GetValueOrDefault(item.Pid)):N0}\n" +
                L("Threads") + $" · {selection.Sum(item => item.Threads):N0}\n" + L("Handles") + $" · {selection.Sum(item => item.Handles):N0}";
            if (selection is [var lead])
            {
                facts += $"\n\n" + L("Status") + $" · {ProcessStatus(lead, includeRunning: true)}\n" + L("Priority") + $" · {lead.Priority}";
                if (lead.IoPriority is >= 0 and < 3 and var io) facts += "\n" + L("I/O priority") + $" · " + TaskManagerData.IoPriorities[io];
                if (lead.User is { Length: > 0 } user) facts += "\n" + L("User") + $" · " + user;
                if (lead.Started != default) facts += "\n" + L("Started") + $" · " + lead.Started.ToString("g", CultureInfo.CurrentCulture);
                facts += $"\n" + L("Parent PID") + $" · {lead.ParentPid} · Session {lead.SessionId}";
                var (commandLine, architecture) = InspectedDetails(lead);
                if (architecture is { Length: > 0 }) facts += "\n" + L("Architecture") + $" · " + architecture;
                facts += $"\n\n" + L("Working set") + $" · {Megabytes(lead.WorkingSet)} (peak {Megabytes(lead.PeakWorkingSet)})" +
                    $"\n" + L("Commit") + $" · {Megabytes(lead.CommitBytes)} (peak {Megabytes(lead.PeakCommitBytes)})" +
                    $"\n" + L("Page faults") + $" · {lead.PageFaults:N0}\n" + L("CPU time") + $" · {lead.KernelTime + lead.UserTime:h\\:mm\\:ss} (kernel {lead.KernelTime:h\\:mm\\:ss})" +
                    $"\n" + L("Context switches") + $" · {lead.ContextSwitches:N0}";
                if (lead.PossibleLeak) facts += "\n\n" + lead.LeakKind switch
                {
                    "handles" => "The handle count has kept climbing for five minutes: this program may be leaking handles.",
                    "children" => "This program keeps starting child processes that do not end.",
                    _ => "A leftover copy: its parent program has exited, and several copies keep running."
                };
                if (lead.Path is { Length: > 0 } path) facts += "\n\n" + path;
                if (commandLine is { Length: > 0 }) facts += "\n" + commandLine;
            }
            inspectorFacts.Text = facts;
        }

        // Rows stay one line; only a status (not responding, efficiency mode) adds a second line. The program file is in the tooltip.
        static string ProcessSubtitle(string executable, string status) => status;

        static (double? Download, double? Upload) SumProcessNetwork(IReadOnlyCollection<TaskProcess> processes)
        {
            // A process that started after the last sample has no rate yet; it must not blank its whole app group.
            double received = 0, sent = 0;
            var measured = false;
            foreach (var process in processes)
            {
                if (process.DownloadBytesPerSecond is not { } download || process.UploadBytesPerSecond is not { } upload) continue;
                received += download;
                sent += upload;
                measured = true;
            }
            return measured ? (received, sent) : (null, null);
        }

        static double? SumProcessIo(IReadOnlyCollection<TaskProcess> processes, Func<TaskProcess, double?> rate)
        {
            var values = processes.Select(rate).Where(value => value.HasValue).ToArray();
            return values.Length > 0 ? values.Sum() : null;
        }

        static string ProcessRate(double? bytes) => bytes switch
        {
            null => "—",
            < 1024 => bytes.Value.ToString("0", CultureInfo.CurrentCulture) + " B/s",
            < 1048576 => (bytes.Value / 1024).ToString("0.#", CultureInfo.CurrentCulture) + " KB/s",
            _ => (bytes.Value / 1048576).ToString("0.#", CultureInfo.CurrentCulture) + " MB/s"
        };

        void SetProcessColumns(TmRow row, string name, int? pid, IReadOnlyCollection<TaskProcess> members)
        {
            var cpu = members.Sum(item => item.Cpu);
            var memory = members.Sum(item => item.PrivateBytes);
            var read = SumProcessIo(members, item => item.ReadBytesPerSecond);
            var write = SumProcessIo(members, item => item.WriteBytesPerSecond);
            var gpu = members.Sum(item => item.Gpu);
            var tcp = members.Sum(item => connectionCount.GetValueOrDefault(item.Pid));
            var (download, upload) = SumProcessNetwork(members);
            row.Cells = [name, pid?.ToString(CultureInfo.CurrentCulture) ?? "", Percent(cpu), Megabytes(memory), ProcessRate(read), ProcessRate(write), Percent(gpu),
                tcp.ToString(CultureInfo.CurrentCulture), ProcessRate(download), ProcessRate(upload)];
            row.Heat = [0, 0, Math.Clamp(cpu / 40, 0, 1), Math.Clamp(memory / Math.Max(1, sys!.MemoryTotal * 0.08), 0, 1),
                Math.Clamp((read ?? 0) / (20 << 20), 0, 1), Math.Clamp((write ?? 0) / (20 << 20), 0, 1), Math.Clamp(gpu / 40, 0, 1), 0,
                Math.Clamp((download ?? 0) / (20 << 20), 0, 1), Math.Clamp((upload ?? 0) / (20 << 20), 0, 1)];
            row.Sorts = [name, pid ?? -1, cpu, memory, read ?? -1, write ?? -1, gpu, tcp, download, upload];
            AddOptionalProcessColumns(row, members);
            ProjectProcessColumns(row);
        }
    }
}
