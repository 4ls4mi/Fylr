using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace Fylr;

sealed partial class FylrWindow
{
    sealed partial class TaskManagerPage
    {
        // ---- Performance ----

        sealed class Tile
        {
            public Border Frame = new();
            public TextBlock Title = new(), Value = new(), Sub = new();
            public TmGraph Graph = new() { Compact = true, Height = 44, Width = 92 };
        }

        readonly Dictionary<string, Tile> tiles = new();
        readonly StackPanel tileList = new();
        readonly StackPanel detail = new();
        readonly Dictionary<string, TextBlock> stats = new();
        readonly List<TmGraph> detailGraphs = new();
        enum CpuGraphMode { Overall, Physical, Logical }
        sealed record CpuChart(TmGraph Graph, TextBlock Reading, int[] LogicalProcessors);
        string perfKey = "cpu";
        CpuGraphMode cpuGraphMode;
        TextBlock? hardwareReadings;
        Dictionary<string, (string Name, string Kind, long Size)> diskInfo = new();
        List<string> gpuNames = [];
        bool perfInfoLoaded;
        string perfBuilt = "";

        static readonly Brush CpuColor = Solid("#4FB6FF"), MemoryColor = Solid("#B58CFF"), DiskColor = Solid("#5BE3A8"), NetColor = Solid("#FFB066"), GpuColor = Solid("#FF7AB6");

        FrameworkElement BuildPerformanceTab()
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(290) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var list = new ScrollViewer
            {
                Content = tileList, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Margin = new Thickness(0, 0, 14, 0)
            };
            AutomationProperties.SetName(list, "Performance metrics");
            grid.Children.Add(list);
            var scroll = new ScrollViewer { Content = detail, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
            Grid.SetColumn(scroll, 1);
            grid.Children.Add(scroll);
            if (!perfInfoLoaded)
            {
                perfInfoLoaded = true;
                _ = LoadPerformanceNames();
            }
            return grid;
        }

        async Task LoadPerformanceNames()
        {
            try
            {
                var disks = JsonRows(await ReadPowerShell("Get-PhysicalDisk | ForEach-Object { [pscustomobject]@{ Id=[string]$_.DeviceId; Name=$_.FriendlyName; Kind=[string]$_.MediaType; Size=[string]$_.Size } } | ConvertTo-Json -Compress"));
                diskInfo = disks.ToDictionary(row => Field(row, "Id"), row => (Field(row, "Name"), Field(row, "Kind"), long.TryParse(Field(row, "Size"), out var size) ? size : 0L));
                var video = JsonRows(await ReadPowerShell("Get-CimInstance Win32_VideoController | ForEach-Object { [pscustomobject]@{ Name=$_.Name } } | ConvertTo-Json -Compress"));
                gpuNames = video.Select(row => Field(row, "Name")).ToList();
                perfBuilt = "";
            }
            catch (Exception error) when (error is IOException or Win32Exception or JsonException) { }
        }

        Tile EnsureTile(string key, string title, Brush color)
        {
            if (tiles.TryGetValue(key, out var tile)) { tile.Title.Text = title; return tile; }
            tile = new Tile();
            tile.Title = Text(title, 13, ink, FontWeights.SemiBold);
            tile.Value = Text("", 12, muted);
            tile.Sub = Text("", 11.5, faint);
            tile.Graph.LineBrush = color;
            tile.Graph.FillBrush = new SolidColorBrush(((SolidColorBrush)color).Color) { Opacity = .22 };
            tile.Graph.Margin = new Thickness(0, 0, 12, 0);
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(tile.Title);
            texts.Children.Add(tile.Value);
            texts.Children.Add(tile.Sub);
            var row = new DockPanel();
            DockPanel.SetDock(tile.Graph, Dock.Left);
            row.Children.Add(tile.Graph);
            row.Children.Add(texts);
            tile.Frame = new Border { Child = row, Padding = new Thickness(9), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 0, 6), Cursor = Cursors.Hand, Background = Brushes.Transparent };
            var captured = key;
            tile.Frame.MouseLeftButtonUp += (_, _) => { perfKey = captured; perfBuilt = ""; Refresh(); };
            tile.Frame.MouseEnter += (_, _) => PaintSelectionState(tile.Frame, selected: perfKey == captured, hovered: true);
            tile.Frame.MouseLeave += (_, _) => PaintSelectionState(tile.Frame, selected: perfKey == captured, hovered: false);
            tiles[key] = tile;
            tileList.Children.Add(tile.Frame);
            return tile;
        }

        string DiskName(TaskDisk disk) => diskInfo.TryGetValue(disk.Instance.Split(' ')[0], out var info) && info.Name.Length > 0 ? info.Name : "Disk " + disk.Instance.Split(' ')[0];

        void RefreshPerformance()
        {
            if (sys == null) return;
            var system = sys;
            var memoryPercent = system.MemoryTotal > 0 ? (system.MemoryTotal - system.MemoryAvailable) * 100d / system.MemoryTotal : 0;
            var cpu = EnsureTile("cpu", "CPU", CpuColor);
            cpu.Value.Text = Percent(system.Cpu) + "  " + (system.CpuMhz > 0 ? (system.CpuMhz / 1000).ToString("0.00", CultureInfo.CurrentCulture) + " GHz" : "");
            cpu.Sub.Text = TaskManagerSystem.ProcessorName();
            cpu.Sub.TextTrimming = TextTrimming.CharacterEllipsis;
            cpu.Graph.Primary = Series("cpu"); cpu.Graph.InvalidateVisual();
            var memory = EnsureTile("mem", "Memory", MemoryColor);
            memory.Value.Text = $"{Megabytes(system.MemoryTotal - system.MemoryAvailable)} / {Megabytes(system.MemoryTotal)}";
            memory.Sub.Text = Math.Round(memoryPercent) + "% in use";
            memory.Graph.Primary = Series("mem"); memory.Graph.InvalidateVisual();
            foreach (var disk in disks)
            {
                var tile = EnsureTile("disk:" + disk.Instance, "Disk " + disk.Instance.Split(' ')[0] + (disk.Label != disk.Instance ? " (" + disk.Label + ")" : ""), DiskColor);
                tile.Value.Text = Percent(disk.ActivePercent);
                tile.Sub.Text = DiskName(disk);
                tile.Sub.TextTrimming = TextTrimming.CharacterEllipsis;
                tile.Graph.Primary = Series("disk" + disk.Instance); tile.Graph.InvalidateVisual();
            }
            foreach (var net in nets)
            {
                var tile = EnsureTile("net:" + net.Id, net.Kind == "Wi-Fi" ? "Wi-Fi" : "Ethernet", NetColor);
                tile.Value.Text = $"S {Bits(net.SendBitsPerSecond)}  R {Bits(net.ReceiveBitsPerSecond)}";
                tile.Sub.Text = net.Name;
                tile.Graph.Max = Math.Max(1e6, Series("netr" + net.Id).Concat(Series("nets" + net.Id)).DefaultIfEmpty(0).Max());
                tile.Graph.Primary = Series("netr" + net.Id); tile.Graph.Secondary = Series("nets" + net.Id);
                tile.Graph.SecondLineBrush = Solid("#FFD9A8");
                tile.Graph.InvalidateVisual();
            }
            for (var index = 0; index < gpus.Count; index++)
            {
                var gpu = gpus[index];
                var tile = EnsureTile("gpu:" + gpu.Id, "GPU " + index, GpuColor);
                tile.Value.Text = Percent(gpu.Utilization);
                tile.Sub.Text = gpu.Name;
                tile.Sub.TextTrimming = TextTrimming.CharacterEllipsis;
                tile.Graph.Primary = Series("gpu" + gpu.Id); tile.Graph.InvalidateVisual();
            }
            if (!tiles.ContainsKey(perfKey)) perfKey = "cpu";
            foreach (var (key, tile) in tiles) PaintSelectionState(tile.Frame, selected: key == perfKey, hovered: tile.Frame.IsMouseOver);
            var detailKey = perfKey + cpuGraphMode;
            if (perfBuilt != detailKey) { BuildDetail(); perfBuilt = detailKey; }
            UpdateDetail();
        }

        IReadOnlyList<double> Series(string key) => history.TryGetValue(key, out var list) ? list : [];

        TextBlock StatCell(string label)
        {
            if (!stats.TryGetValue(label, out var cell)) stats[label] = cell = Text("", 15, ink, FontWeights.SemiBold);
            return cell;
        }

        FrameworkElement StatBlock(params string[] labels)
        {
            var wrap = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            foreach (var label in labels)
            {
                var stack = new StackPanel { Width = 190, Margin = new Thickness(0, 0, 14, 12) };
                stack.Children.Add(Text(label, 12, muted));
                stack.Children.Add(StatCell(label));
                wrap.Children.Add(stack);
            }
            return wrap;
        }

        TmGraph NewGraph(Brush color, double height = 210)
        {
            var graph = new TmGraph { Height = height, LineBrush = color, FillBrush = new SolidColorBrush(((SolidColorBrush)color).Color) { Opacity = .20 }, Margin = new Thickness(0, 6, 0, 0) };
            detailGraphs.Add(graph);
            return graph;
        }

        TmGraph mainGraph = new(), secondGraph = new();
        readonly List<CpuChart> coreGraphs = new();

        void BuildDetail()
        {
            detail.Children.Clear();
            stats.Clear();
            detailGraphs.Clear();
            coreGraphs.Clear();
            hardwareReadings = null;
            var titleRow = new DockPanel();
            var title = Text("", 22, ink, FontWeights.SemiBold);
            var model = Text("", 12.5, muted);
            model.VerticalAlignment = VerticalAlignment.Bottom;
            model.TextAlignment = TextAlignment.Right;
            DockPanel.SetDock(model, Dock.Right);
            titleRow.Children.Add(model);
            titleRow.Children.Add(title);
            detail.Children.Add(titleRow);
            var kind = perfKey.Split(':')[0];
            var id = perfKey.Contains(':') ? perfKey[(perfKey.IndexOf(':') + 1)..] : "";
            switch (kind)
            {
                case "cpu":
                    title.Text = "CPU"; model.Text = TaskManagerSystem.ProcessorName();
                    var topology = TaskManagerCpuTopology.Current;
                    var sampleCount = sys?.Cores.Length ?? 0;
                    var hasCoreMapping = topology.CanLabelSamples(sampleCount);
                    if (!hasCoreMapping && cpuGraphMode == CpuGraphMode.Physical) cpuGraphMode = CpuGraphMode.Overall;
                    detail.Children.Add(CpuGraphOptions(hasCoreMapping));
                    if (cpuGraphMode != CpuGraphMode.Overall) detail.Children.Add(BuildCpuCharts(topology, sampleCount, hasCoreMapping));
                    else { mainGraph = NewGraph(CpuColor); detail.Children.Add(Text("% utilization over 60 seconds", 11.5, faint)); detail.Children.Add(mainGraph); }
                    detail.Children.Add(StatBlock("Utilization", "Average reported speed", "Reported maximum speed", "Processes", "Threads", "Handles", "Up time",
                        "Sockets", "Physical cores", "Logical processors", "Processor groups", "Core types"));
                    AddHardwareReadings("CPU hardware sensors");
                    break;
                case "mem":
                    title.Text = "Memory"; model.Text = Megabytes(sys?.MemoryTotal ?? 0);
                    mainGraph = NewGraph(MemoryColor); detail.Children.Add(Text("Memory usage over 60 seconds", 11.5, faint)); detail.Children.Add(mainGraph);
                    detail.Children.Add(StatBlock("In use", "Available", "Committed", "Cached", "Modified", "Standby", "Free", "Paged pool", "Non-paged pool"));
                    break;
                case "disk":
                    var disk = disks.FirstOrDefault(item => item.Instance == id);
                    title.Text = "Disk " + id.Split(' ')[0]; model.Text = disk == null ? "" : DiskName(disk);
                    mainGraph = NewGraph(DiskColor, 150); detail.Children.Add(Text("Active time", 11.5, faint)); detail.Children.Add(mainGraph);
                    secondGraph = NewGraph(DiskColor, 110);
                    detail.Children.Add(Text("Disk transfer rate (read and write)", 11.5, faint)); detail.Children.Add(secondGraph);
                    detail.Children.Add(StatBlock("Active time", "Average response time", "Read speed", "Write speed", "Type", "Capacity", "Letters",
                        "Health", "Temperature", "Life used", "Power-on hours", "Data written", "Data read", "Media errors", "Health source"));
                    break;
                case "net":
                    var net = nets.FirstOrDefault(item => item.Id == id);
                    title.Text = net?.Kind ?? "Network"; model.Text = net?.Name ?? "";
                    mainGraph = NewGraph(NetColor);
                    mainGraph.SecondLineBrush = Solid("#FFD9A8"); mainGraph.SecondFillBrush = Solid("#FFD9A8", 25);
                    detail.Children.Add(Text("Throughput: receive (orange) and send (light)", 11.5, faint)); detail.Children.Add(mainGraph);
                    detail.Children.Add(StatBlock("Send", "Receive", "Link speed", "IPv4 address", "Adapter"));
                    break;
                case "gpu":
                    var number = gpus.FindIndex(item => item.Id == id);
                    title.Text = "GPU " + Math.Max(0, number); model.Text = number >= 0 ? gpus[number].Name : "";
                    mainGraph = NewGraph(GpuColor, 170); detail.Children.Add(Text("Overall utilization", 11.5, faint)); detail.Children.Add(mainGraph);
                    secondGraph = NewGraph(GpuColor, 110); detail.Children.Add(Text("3D engine", 11.5, faint)); detail.Children.Add(secondGraph);
                    detail.Children.Add(StatBlock("Utilization", "3D engine", "Dedicated memory in use"));
                    AddHardwareReadings("GPU hardware sensors");
                    break;
            }
        }

        FrameworkElement CpuGraphOptions(bool hasCoreMapping)
        {
            var options = new WrapPanel { Margin = new Thickness(0, 10, 0, 4) };
            Add("Overall", CpuGraphMode.Overall);
            if (hasCoreMapping) Add("Physical cores", CpuGraphMode.Physical);
            Add("Logical processors", CpuGraphMode.Logical);
            return options;

            void Add(string label, CpuGraphMode mode)
            {
                var button = w.Capsule("\uE9D9", label, () =>
                {
                    cpuGraphMode = mode;
                    perfBuilt = "";
                    RefreshPerformance();
                });
                button.Margin = new Thickness(0, 0, 6, 4);
                NeonChrome.SetSelected(button, cpuGraphMode == mode);
                options.Children.Add(button);
            }
        }

        FrameworkElement BuildCpuCharts(TaskCpuTopology topology, int sampleCount, bool hasCoreMapping)
        {
            var wrap = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            if (hasCoreMapping)
            {
                foreach (var core in topology.Cores)
                {
                    var kind = topology.CoreKind(core.EfficiencyClass);
                    var suffix = kind.Length == 0 ? "" : " · " + kind;
                    if (cpuGraphMode == CpuGraphMode.Physical) Add("Core " + core.Number + suffix, core.Threads.Select(thread => thread.Number).ToArray());
                    else
                        foreach (var thread in core.Threads)
                            Add("CPU " + thread.Number + suffix, [thread.Number], "Physical core " + core.Number);
                }
            }
            else
                for (var index = 0; index < sampleCount; index++) Add("CPU " + index, [index]);
            return wrap;

            void Add(string title, int[] processors, string? tooltip = null)
            {
                var chart = new StackPanel { Width = 145, Margin = new Thickness(0, 0, 12, 10), ToolTip = tooltip };
                chart.Children.Add(Text(title, 12, ink, FontWeights.SemiBold));
                var graph = NewGraph(CpuColor, 58);
                graph.Compact = true;
                chart.Children.Add(graph);
                var reading = Text("", 11.5, muted);
                chart.Children.Add(reading);
                coreGraphs.Add(new(graph, reading, processors));
                wrap.Children.Add(chart);
            }
        }

        void UpdateCpuCharts(TaskSystem system)
        {
            var hasCoreMapping = TaskManagerCpuTopology.Current.CanLabelSamples(system.Cores.Length);
            foreach (var chart in coreGraphs)
            {
                var processorHistory = chart.LogicalProcessors.Select(index => Series("core" + index)).ToArray();
                if (processorHistory.Length == 1) chart.Graph.Primary = processorHistory[0];
                else
                {
                    var length = processorHistory.Min(series => series.Count);
                    chart.Graph.Primary = Enumerable.Range(0, length)
                        .Select(sample => processorHistory.Average(series => series[series.Count - length + sample])).ToArray();
                }
                var load = chart.LogicalProcessors.Average(index => system.Cores[index]);
                var mhz = hasCoreMapping ? chart.LogicalProcessors.Where(index => index < system.LogicalMhz.Length).Select(index => system.LogicalMhz[index])
                    .Where(value => value > 0).DefaultIfEmpty(0).Average() : 0;
                chart.Reading.Text = Percent(load) + (mhz > 0 ? " · " + FormatSpeed(mhz) : "");
                chart.Graph.InvalidateVisual();
            }
        }

        static string FormatSpeed(double mhz) => (mhz / 1000).ToString("0.00", CultureInfo.CurrentCulture) + " GHz";

        void AddHardwareReadings(string title)
        {
            var header = Text(title, 13, ink, FontWeights.SemiBold);
            header.Margin = new Thickness(0, 4, 0, 4);
            detail.Children.Add(header);
            hardwareReadings = Text("", 12, muted);
            hardwareReadings.TextWrapping = TextWrapping.Wrap;
            hardwareReadings.Margin = new Thickness(0, 0, 0, 10);
            detail.Children.Add(hardwareReadings);
        }

        void UpdateCpuSensors()
        {
            if (hardwareReadings == null) return;
            var sample = TaskManagerHardwareSensors.Latest();
            if (!sample.CpuPackages.Any(package => package.Celsius != null || package.Watts != null))
            {
                hardwareReadings.Text = "Package temperature and power are unavailable. Fylr can read an active local LibreHardwareMonitor provider.";
                return;
            }
            var readings = sample.CpuPackages.Select((package, index) =>
            {
                var label = sample.CpuPackages.Length > 1 ? $"CPU package {index + 1} · " : "";
                var temperature = package.Celsius is { } celsius ? $"{package.TemperatureLabel} {celsius:0.#} °C" : "Temperature unavailable";
                var power = package.Watts is { } watts ? $"Package power {watts:0.#} W" : "Package power unavailable";
                return label + temperature + " · " + power;
            });
            hardwareReadings.Text = string.Join(Environment.NewLine, readings.Append(sample.Source));
        }

        void UpdateGpuSensors(TaskGpu gpu)
        {
            if (hardwareReadings == null) return;
            var driver = TaskManagerGpuTelemetry.Latest(gpu.Id);
            var sample = TaskManagerHardwareSensors.Latest();
            var local = sample.FindGpu(gpu.Name, gpus.Select(adapter => adapter.Name));
            var reads = new List<string>();
            if (driver != null)
            {
                var windows = new List<string>();
                if (driver.Celsius is { } celsius) windows.Add($"Temperature {celsius:0.#} °C");
                if (driver.MemoryMhz is { } memory) windows.Add("Memory clock " + FormatSpeed(memory));
                if (driver.FanRpm is { } fan) windows.Add($"Fan {fan:N0} RPM");
                if (driver.PowerPercent is { } percent) windows.Add($"Driver-reported power {percent:0.#}%");
                reads.Add(string.Join(" · ", windows) + " (Windows driver)");
            }
            if (local != null)
            {
                var monitored = new List<string>();
                if (local.Celsius is { } celsius && driver?.Celsius == null) monitored.Add($"Core temperature {celsius:0.#} °C");
                if (local.Watts is { } watts) monitored.Add($"GPU power {watts:0.#} W");
                if (local.CoreMhz is { } core) monitored.Add("Core clock " + FormatSpeed(core));
                if (local.MemoryMhz is { } memory && driver?.MemoryMhz == null) monitored.Add("Memory clock " + FormatSpeed(memory));
                if (local.FanRpm is { } fan && driver?.FanRpm == null) monitored.Add($"Fan {fan:N0} RPM");
                if (monitored.Count != 0) reads.Add(string.Join(" · ", monitored) + " (" + sample.Source + ")");
            }
            hardwareReadings.Text = reads.Count == 0 ? "This adapter has no available hardware sensor readings." : string.Join(Environment.NewLine, reads);
        }

        void UpdateDetail()
        {
            if (sys == null) return;
            var system = sys;
            var kind = perfKey.Split(':')[0];
            var id = perfKey.Contains(':') ? perfKey[(perfKey.IndexOf(':') + 1)..] : "";
            void Set(string label, string text) { if (stats.TryGetValue(label, out var cell) && cell.Text != text) cell.Text = text; }
            switch (kind)
            {
                case "cpu":
                    if (cpuGraphMode != CpuGraphMode.Overall) UpdateCpuCharts(system);
                    else { mainGraph.Primary = Series("cpu"); mainGraph.InvalidateVisual(); }
                    Set("Utilization", Percent(system.Cpu));
                    Set("Average reported speed", system.CpuMhz > 0 ? FormatSpeed(system.CpuMhz) : "—");
                    Set("Reported maximum speed", system.BaseMhz > 0 ? FormatSpeed(system.BaseMhz) : "—");
                    Set("Processes", system.ProcessCount.ToString("N0")); Set("Threads", system.ThreadCount.ToString("N0")); Set("Handles", system.HandleCount.ToString("N0"));
                    Set("Up time", $"{(int)system.Uptime.TotalDays}:{system.Uptime.Hours:00}:{system.Uptime.Minutes:00}:{system.Uptime.Seconds:00}");
                    var topology = TaskManagerCpuTopology.Current;
                    Set("Sockets", topology.Packages > 0 ? topology.Packages.ToString() : "—");
                    Set("Physical cores", topology.Cores.Length > 0 ? topology.Cores.Length.ToString() : "—");
                    Set("Logical processors", (topology.ThreadCount > 0 ? topology.ThreadCount : system.LogicalProcessors).ToString());
                    Set("Processor groups", topology.GroupCount > 0 ? topology.GroupCount.ToString() : "—");
                    var classes = topology.Cores.GroupBy(core => core.EfficiencyClass).OrderByDescending(group => group.Key).ToArray();
                    Set("Core types", classes.Length > 1 ? string.Join(" · ", classes.Select(group => $"{group.Count()} {topology.CoreKind(group.Key).ToLowerInvariant()}")) :
                        classes.Length == 1 ? "One Windows class" : "—");
                    UpdateCpuSensors();
                    break;
                case "mem":
                    mainGraph.Primary = Series("mem"); mainGraph.InvalidateVisual();
                    Set("In use", Megabytes(system.MemoryTotal - system.MemoryAvailable)); Set("Available", Megabytes(system.MemoryAvailable));
                    Set("Committed", Megabytes(system.CommitUsed) + " / " + Megabytes(system.CommitLimit)); Set("Cached", Megabytes(system.MemoryCached));
                    Set("Paged pool", Megabytes(system.PagedPool)); Set("Non-paged pool", Megabytes(system.NonPagedPool));
                    Set("Modified", Megabytes(system.ModifiedBytes)); Set("Standby", Megabytes(system.StandbyBytes)); Set("Free", Megabytes(system.FreeBytes));
                    break;
                case "disk":
                    var disk = disks.FirstOrDefault(item => item.Instance == id);
                    if (disk == null) break;
                    mainGraph.Primary = Series("disk" + id); mainGraph.InvalidateVisual();
                    var reads = Series("diskr" + id); var writes = Series("diskw" + id);
                    secondGraph.Max = Math.Max(1 << 20, reads.Concat(writes).DefaultIfEmpty(0).Max());
                    secondGraph.Primary = reads; secondGraph.Secondary = writes; secondGraph.SecondLineBrush = Solid("#A8F2D0"); secondGraph.InvalidateVisual();
                    Set("Active time", Percent(disk.ActivePercent)); Set("Average response time", disk.ResponseMs.ToString("0.0", CultureInfo.CurrentCulture) + " ms");
                    Set("Read speed", Rate(disk.ReadBytesPerSecond)); Set("Write speed", Rate(disk.WriteBytesPerSecond));
                    if (TaskManagerData.DiskHealthFor(disk.Instance) is { } health)
                    {
                        Set("Health", L(health.Status)); Set("Temperature", health.Temperature is { } celsius ? celsius + " °C" : "—");
                        Set("Life used", health.UsedPercent is { } used ? used + "%" : "—");
                        Set("Power-on hours", health.PowerOnHours is { } hours ? hours.ToString("N0", CultureInfo.CurrentCulture) : "—");
                        Set("Data written", health.BytesWritten is { } written ? Megabytes(written) : "—");
                        Set("Data read", health.BytesRead is { } read ? Megabytes(read) : "—");
                        Set("Media errors", (health.MediaErrors ?? health.Reallocated) is { } errors ? errors.ToString("N0", CultureInfo.CurrentCulture) : "—");
                        Set("Health source", health.Source.Length == 0 ? L("Turn on the background service to read SMART from this drive") : health.Source);
                    }
                    var number = id.Split(' ')[0];
                    Set("Type", diskInfo.TryGetValue(number, out var info) ? info.Kind : ""); Set("Capacity", diskInfo.TryGetValue(number, out info) && info.Size > 0 ? Megabytes(info.Size) : "—");
                    Set("Letters", disk.Label);
                    break;
                case "net":
                    var net = nets.FirstOrDefault(item => item.Id == id);
                    if (net == null) break;
                    var received = Series("netr" + id); var sent = Series("nets" + id);
                    mainGraph.Max = Math.Max(1e6, received.Concat(sent).DefaultIfEmpty(0).Max());
                    mainGraph.Primary = received; mainGraph.Secondary = sent; mainGraph.InvalidateVisual();
                    Set("Send", Bits(net.SendBitsPerSecond)); Set("Receive", Bits(net.ReceiveBitsPerSecond));
                    Set("Link speed", net.SpeedBits > 0 ? Bits(net.SpeedBits) : "—"); Set("IPv4 address", net.Address); Set("Adapter", net.Name);
                    break;
                case "gpu":
                    var gpu = gpus.FirstOrDefault(item => item.Id == id);
                    if (gpu == null) break;
                    mainGraph.Primary = Series("gpu" + id); mainGraph.InvalidateVisual();
                    secondGraph.Primary = Series("gpu3d" + id); secondGraph.InvalidateVisual();
                    Set("Utilization", Percent(gpu.Utilization)); Set("3D engine", Percent(gpu.Engine3D));
                    Set("Dedicated memory in use", gpu.MemoryBytes > 0 ? Megabytes((long)gpu.MemoryBytes) + (gpu.TotalMemory > 0 ? " / " + Megabytes(gpu.TotalMemory) : "") : "—");
                    UpdateGpuSensors(gpu);
                    break;
            }
        }

        // ---- App history (kept by Fylr while it runs) ----

        sealed class UsageEntry { public string Name { get; set; } = ""; public double CpuSeconds { get; set; } public long PeakMemory { get; set; } public DateTime LastSeen { get; set; } public double IoBytes { get; set; } }
        readonly Dictionary<string, UsageEntry> usage = new(StringComparer.OrdinalIgnoreCase);
        DateTime usageSince = DateTime.Now;
        DateTime lastUsageAt = DateTime.MinValue, lastUsageSave = DateTime.MinValue;
        bool usageLoaded;
        TmTable? historyTable;
        static string HistoryFile => Path.Combine(DataDirectory, "task-manager-history.json");

        sealed class UsageFile { public DateTime Since { get; set; } = DateTime.Now; public List<UsageEntry> Entries { get; set; } = []; }

        void LoadHistory()
        {
            usageLoaded = true;
            try
            {
                if (!File.Exists(HistoryFile)) return;
                var file = JsonSerializer.Deserialize<UsageFile>(File.ReadAllText(HistoryFile));
                if (file == null) return;
                usageSince = file.Since;
                foreach (var entry in file.Entries ?? [])
                {
                    if (entry == null || string.IsNullOrWhiteSpace(entry.Name)) continue;
                    if (usage.TryAdd(entry.Name, entry)) continue;
                    // Older versions saved capitalization variants as separate rows.
                    var current = usage[entry.Name];
                    current.CpuSeconds += entry.CpuSeconds;
                    current.IoBytes += entry.IoBytes;
                    current.PeakMemory = Math.Max(current.PeakMemory, entry.PeakMemory);
                    if (entry.LastSeen > current.LastSeen) current.LastSeen = entry.LastSeen;
                }
            }
            catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { }
        }

        void TrackHistory()
        {
            if (!usageLoaded) LoadHistory();
            var now = DateTime.UtcNow;
            var seconds = lastUsageAt == DateTime.MinValue ? 0 : Math.Min(10, (now - lastUsageAt).TotalSeconds);
            lastUsageAt = now;
            if (seconds <= 0) return;
            foreach (var group in procs.Where(item => item.Pid > 4 && item.Group != "Windows processes").GroupBy(item => item.GroupKey))
            {
                var lead = group.OrderByDescending(item => item.PrivateBytes).First();
                var name = ProcessLabel(lead);
                if (!usage.TryGetValue(name, out var entry)) usage[name] = entry = new UsageEntry { Name = name };
                entry.CpuSeconds += group.Sum(item => item.Cpu) / 100 * Environment.ProcessorCount * seconds;
                entry.IoBytes += group.Sum(item => item.IoBytesPerSecond) * seconds;
                entry.PeakMemory = Math.Max(entry.PeakMemory, group.Sum(item => item.PrivateBytes));
                entry.LastSeen = DateTime.Now;
            }
            if ((DateTime.Now - lastUsageSave).TotalSeconds > 60) SaveHistory();
        }

        void SaveHistory()
        {
            if (!usageLoaded) return;
            lastUsageSave = DateTime.Now;
            try
            {
                Directory.CreateDirectory(DataDirectory);
                File.WriteAllText(HistoryFile, JsonSerializer.Serialize(new UsageFile { Since = usageSince, Entries = usage.Values.OrderByDescending(entry => entry.CpuSeconds).Take(500).ToList() }));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }

        void ResetHistory()
        {
            if (!w.ConfirmAction("Delete usage history", "Delete the usage history?", "Fylr starts counting CPU time and I/O for each app again from now.", "Delete", "", destructive: true)) return;
            usage.Clear();
            usageSince = DateTime.Now;
            SaveHistory();
            Refresh();
        }

        FrameworkElement BuildHistoryTab()
        {
            if (!usageLoaded) LoadHistory();
            historyTable = NewTable();
            historyTable.Columns.AddRange(
            [
                new TmColumn { Header = "Name", Width = 0, Sort = row => row.Sorts[0] },
                new TmColumn { Header = "CPU time", Width = 130, Right = true, Heat = true, Sort = row => row.Sorts[1] },
                new TmColumn { Header = "I/O total", Width = 130, Right = true, Sort = row => row.Sorts[2] },
                new TmColumn { Header = "Peak memory", Width = 130, Right = true, Sort = row => row.Sorts[3] },
                new TmColumn { Header = "Last seen", Width = 160, Sort = row => row.Sorts[4] }
            ]);
            historyTable.SortColumn = 1;
            historyTable.SortDescending = true;
            historyTable.BuildHeader();
            historyTable.SortChanged = Refresh;
            var stack = new DockPanel();
            var note = Text("", 12, muted);
            note.Margin = new Thickness(0, 0, 0, 8);
            note.Tag = "note";
            DockPanel.SetDock(note, Dock.Top);
            stack.Children.Add(note);
            stack.Children.Add(historyTable.Root);
            return stack;
        }

        void RefreshHistory()
        {
            if (historyTable == null) return;
            if (tabs.TryGetValue("History", out var host) && host is DockPanel panel && panel.Children[0] is TextBlock note)
                note.Text = "Fylr has been counting since " + usageSince.ToString("f") + ". Windows' own history database is not readable by other apps, so this history starts when you first open the Task Manager in Fylr.";
            var column = historyTable.SortColumn;
            var maxCpu = usage.Values.Select(entry => entry.CpuSeconds).DefaultIfEmpty(1).Max();
            var rows = usage.Values.Select(entry => new TmRow
            {
                Key = "u:" + entry.Name, Tag = entry,
                Cells = [entry.Name, Duration(entry.CpuSeconds), Megabytes((long)entry.IoBytes), Megabytes(entry.PeakMemory), entry.LastSeen.ToString("g")],
                Heat = [0, Math.Clamp(entry.CpuSeconds / Math.Max(1, maxCpu), 0, 1) * .8, 0, 0, 0],
                Sorts = [entry.Name, entry.CpuSeconds, entry.IoBytes, entry.PeakMemory, entry.LastSeen]
            }).ToList();
            var ordered = historyTable.SortDescending ? rows.OrderByDescending(row => row.Sorts[column] ?? "", Comparer<IComparable>.Create(Compare)) : rows.OrderBy(row => row.Sorts[column] ?? "", Comparer<IComparable>.Create(Compare));
            historyTable.SetRows(ordered.ToList());
        }

        static string Duration(double seconds)
        {
            var span = TimeSpan.FromSeconds(seconds);
            return span.TotalHours >= 1 ? $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}" : $"{span.Minutes}:{span.Seconds:00}";
        }

        // ---- Startup apps ----

        TmTable? startupTable;
        List<StartupItem> startupItems = [];
        DateTime startupReadAt = DateTime.MinValue;
        bool startupLoading;
        int startupRevision;

        FrameworkElement BuildStartupTab()
        {
            startupTable = NewTable();
            startupTable.Columns.AddRange(
            [
                new TmColumn { Header = "Name", Width = 0, Sort = row => row.Sorts[0] },
                new TmColumn { Header = "Publisher", Width = 200, Sort = row => row.Sorts[1] },
                new TmColumn { Header = "Status", Width = 110, Sort = row => row.Sorts[2] },
                new TmColumn { Header = "Source", Width = 210, Sort = row => row.Sorts[3] },
                new TmColumn { Header = "Command", Width = 340, Sort = row => row.Sorts[4] }
            ]);
            startupTable.SortColumn = 0;
            startupTable.BuildHeader();
            startupTable.SortChanged = Refresh;
            startupTable.MenuFor = row =>
            {
                if (row.Tag is not StartupItem item) return null;
                var menu = w.AcrylicMenu();
                menu.Items.Add(IconRow(
                    new MenuIcon(item.Enabled ? "Disable" : "Enable", item.Enabled ? "\uE71A" : "\uE768", item.Enabled ? "#FFBC89" : "#97E8B9", () => ToggleStartup(item)),
                    new MenuIcon("Open file location", "\uE8B7", "#FAC48D", () => w.OpenFileLocation(item.FilePath!), item.FilePath != null),
                    new MenuIcon("Properties", "\uE946", "#9BBCFF", () => w.ShowItemProperties(item.FilePath!), item.FilePath != null),
                    new MenuIcon(item.Kind == "Scheduled task" ? "Remove scheduled task…" : item.Kind == "Store app" ? "Store apps cannot be removed from startup; disable them instead" : "Remove startup entry…", "\uE74D", "#FFA5B8",
                        () => _ = item.Kind == "Scheduled task" ? RemoveScheduledStartup(item) : RemoveStartupEntry(item), item.Kind != "Store app")));
                menu.Items.Add(new Separator());
                menu.Items.Add(MenuAction("Search online", () => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://www.bing.com/search?q=" + Uri.EscapeDataString(item.Name + " startup")) { UseShellExecute = true })?.Dispose(); } catch (Win32Exception) { } }, null, "\uE721"));
                menu.Items.Add(MenuAction("Copy command", () => w.CopyText(item.Command), null, "\uE8C8"));
                return menu;
            };
            startupTable.Activated += row => { if (row.Tag is StartupItem item) ToggleStartup(item); };
            return startupTable.Root;
        }

        void RefreshStartup()
        {
            if (startupTable == null) return;
            if (!startupLoading && (DateTime.UtcNow - startupReadAt).TotalSeconds > 30) _ = LoadStartupItems();
            var query = search.Text.Trim();
            var column = startupTable.SortColumn;
            var rows = startupItems.Where(item => startupFilter switch
                {
                    "Enabled" => item.Enabled, "Disabled" => !item.Enabled, "Registry" => item.Kind == "Registry", "Startup folder" => item.Kind == "Folder",
                    "Scheduled tasks" => item.Kind == "Scheduled task", _ => true
                }).Where(item => query.Length == 0 || item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.Publisher.Contains(query, StringComparison.OrdinalIgnoreCase) || item.Location.Contains(query, StringComparison.OrdinalIgnoreCase)).Select(item => new TmRow
            {
                Key = "st:" + item.Hive + item.ApprovalKey + item.ApprovalName, Tag = item,
                Cells = [item.Name, item.Publisher, item.Enabled ? "Enabled" : "Disabled", item.Location, item.Command],
                Sorts = [item.Name, item.Publisher, item.Enabled ? "Enabled" : "Disabled", item.Location, item.Command],
                Marker = item.Enabled ? Solid("#5BE3A8") : null, IconPath = item.FilePath, Tip = item.Command
            }).ToList();
            var ordered = startupTable.SortDescending ? rows.OrderByDescending(row => row.Sorts[column] ?? "", Comparer<IComparable>.Create(Compare)) : rows.OrderBy(row => row.Sorts[column] ?? "", Comparer<IComparable>.Create(Compare));
            startupTable.SetRows(ordered.ToList());
        }

        async Task LoadStartupItems()
        {
            var revision = startupRevision;
            startupLoading = true;
            try
            {
                var entries = await Task.Run(TaskManagerSystem.ReadStartup);
                if (revision != startupRevision || !loaded) return;
                startupItems = entries;
                if (tab == "Startup") RefreshStartup();
                const string query = """
                    Get-ScheduledTask | Where-Object {
                        $_.TaskPath -notlike '\Microsoft\Windows\*' -and
                        ($_.Triggers | Where-Object { $_.Enabled -and $_.CimClass.CimClassName -in 'MSFT_TaskBootTrigger','MSFT_TaskLogonTrigger' })
                    } | ForEach-Object {
                        $action = $_.Actions | Where-Object Execute | Select-Object -First 1
                        [pscustomobject]@{ Name=$_.TaskName; Path=$_.TaskPath; State=[string]$_.State; Author=$_.Author;
                            Executable=[string]$action.Execute; Arguments=[string]$action.Arguments }
                    } | ConvertTo-Json -Compress
                    """;
                var scheduled = JsonRows(await ReadPowerShell(query));
                if (revision != startupRevision || !loaded) return;
                foreach (var row in scheduled)
                {
                    var name = Field(row, "Name");
                    var path = Field(row, "Path");
                    if (name.Length == 0 || !path.StartsWith('\\')) continue;
                    var executable = Field(row, "Executable");
                    var command = (executable + " " + Field(row, "Arguments")).Trim();
                    entries.Add(new StartupItem(name, command, "Task Scheduler · " + path, Field(row, "Author"),
                        Field(row, "State") != "Disabled", "Scheduled task", "Task Scheduler", path, name,
                        TaskManagerSystem.ExecutableOf(executable)));
                }
            }
            catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error) || error is JsonException) { }
            finally
            {
                startupLoading = false;
                if (revision == startupRevision) startupReadAt = DateTime.UtcNow;
                if (loaded && tab == "Startup") RefreshStartup();
            }
        }

        void ToggleStartup()
        {
            var key = startupTable?.SelectedKey;
            var item = startupItems.FirstOrDefault(entry => "st:" + entry.Hive + entry.ApprovalKey + entry.ApprovalName == key);
            if (item == null) { w.Notify("Select a startup item first."); return; }
            ToggleStartup(item);
        }

        async void ToggleStartup(StartupItem item)
        {
            var enable = !item.Enabled;
            bool ok;
            if (item.Kind == "Scheduled task")
            {
                if (!w.ConfirmWindowsChange(FylrTaskManager, enable ? "Enable startup task" : "Disable startup task", item.Name, item.Location, enable ? "Enable" : "Disable")) return;
                ok = await ChangeScheduledStartup(item, enable ? "Enable-ScheduledTask" : "Disable-ScheduledTask");
            }
            else if (item.Kind == "Store app") ok = TaskManagerNative.fylrtm_store_startup(item.ApprovalName, enable ? 1 : 0) == 0;
            else if (item.Hive == "HKCU") ok = TaskManagerSystem.SetStartupEnabled(item, enable);
            else
            {
                if (!w.ConfirmWindowsChange("Fylr.TaskManager", enable ? "Enable startup item" : "Disable startup item", item.Name, "This item starts for every user on this PC.", enable ? "Enable" : "Disable")) return;
                var script = $"$k='HKLM:\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\StartupApproved\\{item.ApprovalKey}'; if (-not (Test-Path $k)) {{ New-Item $k -Force | Out-Null }}; Set-ItemProperty $k -Name {PowerShellQuote(item.ApprovalName)} -Type Binary -Value ([byte[]]({(enable ? "2" : "3")},0,0,0,0,0,0,0,0,0,0,0))";
                try { ok = await RunNetworkPowerShell(script) == 0; }
                catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error)) { ok = false; }
            }
            w.Notify(ok ? item.Name + (enable ? " will start with Windows." : " will no longer start with Windows.") : "Windows could not change that startup item.");
            startupRevision++;
            startupReadAt = DateTime.MinValue;
            Refresh();
        }

        async Task<bool> ChangeScheduledStartup(StartupItem item, string command)
        {
            var script = $"{command} -TaskName {PowerShellQuote(item.ApprovalName)} -TaskPath {PowerShellQuote(item.ApprovalKey)}";
            try { return await RunNetworkPowerShell(script) == 0; }
            catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error)) { return false; }
        }

        async Task RemoveScheduledStartup(StartupItem item)
        {
            if (!w.ConfirmAction("Remove scheduled startup task", $"Remove “{item.Name}” from Task Scheduler?",
                item.Location + "  ·  This removes the task registration.", "Remove task", "\uE74D", destructive: true)) return;
            var removed = await ChangeScheduledStartup(item, "Unregister-ScheduledTask -Confirm:$false");
            w.Notify(removed ? "Scheduled task removed." : "Windows could not remove that scheduled task.");
            startupRevision++;
            startupReadAt = DateTime.MinValue;
            Refresh();
        }

        async Task RemoveStartupEntry(StartupItem item)
        {
            if (item.Kind == "Folder" && item.FilePath is { } file)
            {
                if (!w.ConfirmAction("Remove startup file", $"Move “{item.Name}” to the Recycle Bin?",
                        "This removes the file itself from the Startup folder.", "Move to Recycle Bin", "\uE74D", destructive: true)) return;
                w.Remove([file], recycle: true, RefreshStartupAfterChange);
                return;
            }

            if (TaskManagerSystem.StartupRegistryPath(item) is not { } path ||
                !w.ConfirmAction("Remove startup entry", $"Remove “{item.Name}” from startup?",
                    item.Location + " · This removes the startup registration.", "Remove entry", "\uE74D", destructive: true)) return;
            var removed = false;
            if (item.Hive == "HKCU")
                removed = TaskManagerSystem.RemoveStartupValue(Microsoft.Win32.Registry.CurrentUser, path, item.ApprovalName, item.Command);
            else
            {
                var name = PowerShellQuote(item.ApprovalName);
                var script = $$"""
                    $key = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey({{PowerShellQuote(path)}}, $true)
                    if ($null -eq $key) { exit 1 }
                    try {
                        $old = $key.GetValue({{name}}, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
                        if (-not [string]::Equals($old, {{PowerShellQuote(item.Command)}}, [StringComparison]::Ordinal)) { exit 1 }
                        $key.DeleteValue({{name}})
                    } finally { $key.Dispose() }
                    """;
                try { removed = await RunNetworkPowerShell(script) == 0; }
                catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error)) { }
            }
            w.Notify(removed ? "Startup entry removed." : "Windows could not remove that startup entry. Refresh and verify the item.");
            RefreshStartupAfterChange();
        }

        void RefreshStartupAfterChange()
        {
            startupRevision++;
            startupReadAt = DateTime.MinValue;
            Refresh();
        }

        // ---- Users ----

        TmTable? usersTable;
        readonly HashSet<string> expandedUsers = new();
        List<SessionItem> sessions = [];
        DateTime sessionsAt = DateTime.MinValue;

        FrameworkElement BuildUsersTab()
        {
            usersTable = NewTable();
            usersTable.Columns.AddRange(
            [
                new TmColumn { Header = "User", Width = 0, Sort = row => row.Sorts[0] },
                new TmColumn { Header = "Status", Width = 130 },
                new TmColumn { Header = "CPU", Width = 90, Right = true, Heat = true },
                new TmColumn { Header = "Memory", Width = 110, Right = true, Heat = true },
                new TmColumn { Header = "Processes", Width = 100, Right = true }
            ]);
            usersTable.BuildHeader();
            usersTable.ToggleRequested += row => { if (!expandedUsers.Remove(row.Key)) expandedUsers.Add(row.Key); Refresh(); };
            usersTable.MenuFor = row =>
            {
                if (row.Tag is not SessionItem session) return null;
                var menu = w.AcrylicMenu();
                menu.Items.Add(MenuAction("Disconnect", () => { w.Notify(TaskManagerSystem.WTSDisconnectSession(IntPtr.Zero, session.Id, false) ? "Disconnected." : "Windows could not disconnect that session."); sessionsAt = DateTime.MinValue; }, null, ""));
                menu.Items.Add(MenuAction("Sign off", () =>
                {
                    if (w.ConfirmAction("Sign off", "Sign off " + session.User + "?", "Their unsaved work is lost.", "Sign off", "", destructive: true)) { TaskManagerSystem.WTSLogoffSession(IntPtr.Zero, session.Id, false); sessionsAt = DateTime.MinValue; }
                }, null, ""));
                return menu;
            };
            return usersTable.Root;
        }

        void RefreshUsers()
        {
            if (usersTable == null) return;
            if ((DateTime.UtcNow - sessionsAt).TotalSeconds > 4) { sessions = TaskManagerSystem.ReadSessions(); sessionsAt = DateTime.UtcNow; }
            var rows = new List<TmRow>();
            var byUser = procs.Where(item => !string.IsNullOrEmpty(item.User)).GroupBy(item => item.User!, StringComparer.OrdinalIgnoreCase).ToList();
            var names = sessions.Select(session => session.User).Concat(byUser.Select(group => group.Key)).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(name => !name.StartsWith("NT AUTHORITY", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("Window Manager", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("Font Driver", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("NT SERVICE", StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var name in names)
            {
                var mine = procs.Where(item => string.Equals(item.User, name, StringComparison.OrdinalIgnoreCase)).ToList();
                var session = sessions.FirstOrDefault(entry => string.Equals(entry.User, name, StringComparison.OrdinalIgnoreCase));
                var key = "us:" + name;
                var isMe = string.Equals(name, Environment.UserDomainName + "\\" + Environment.UserName, StringComparison.OrdinalIgnoreCase);
                rows.Add(new TmRow
                {
                    Key = key, Tag = session, Expandable = mine.Count > 0, Expanded = expandedUsers.Contains(key),
                    Cells = [name + (isMe ? "  (you)" : ""), session?.State ?? "", Percent(mine.Sum(item => item.Cpu)), Megabytes(mine.Sum(item => item.PrivateBytes)), mine.Count.ToString()],
                    Heat = [0, 0, Math.Clamp(mine.Sum(item => item.Cpu) / 40, 0, 1), 0, 0], Sorts = [name], Marker = isMe ? accent : null
                });
                if (expandedUsers.Contains(key))
                    foreach (var item in mine.Where(entry => entry.Group != "Windows processes").OrderByDescending(entry => entry.Cpu).ThenByDescending(entry => entry.PrivateBytes).Take(60))
                        rows.Add(new TmRow { Key = "up:" + name + item.Pid, Indent = 1, Cells = [ProcessLabel(item) + "  ·  PID " + item.Pid, "", Percent(item.Cpu), Megabytes(item.PrivateBytes), ""], Heat = [0, 0, Math.Clamp(item.Cpu / 40, 0, 1), 0, 0], Sorts = [item.Name] });
            }
            usersTable.SetRows(rows);
        }

        // ---- Services ----

        TmTable? servicesTable;
        List<ServiceItem> services = [];
        Dictionary<string, string?> serviceIcons = new(StringComparer.Ordinal);
        (List<ServiceItem>?, string, int, bool) renderedServices;
        Task? serviceRead;
        int serviceRevision;
        DateTime servicesAt = DateTime.MinValue;
        static readonly Brush runningService = Solid("#5BE3A8");

        FrameworkElement BuildServicesTab()
        {
            servicesTable = NewTable();
            servicesTable.Columns.AddRange(
            [
                new TmColumn { Header = "Name", Width = 0, Sort = row => row.Sorts[0] },
                new TmColumn { Header = "PID", Width = 70, Right = true, Sort = row => row.Sorts[1] },
                new TmColumn { Header = "Status", Width = 110, Sort = row => row.Sorts[2] },
                new TmColumn { Header = "Startup type", Width = 160, Sort = row => row.Sorts[3] },
                new TmColumn { Header = "Description", Width = 420, Sort = row => row.Sorts[4] }
            ]);
            servicesTable.SortColumn = 0;
            servicesTable.BuildHeader();
            servicesTable.SortChanged = Refresh;
            servicesTable.MenuFor = row =>
            {
                if (row.Tag is not ServiceItem item) return null;
                var menu = w.AcrylicMenu();
                var running = item.State == "Running";
                menu.Items.Add(IconRow(
                    new MenuIcon("Start", "\uE768", "#97E8B9", () => ServiceAction("Start", item), !running),
                    new MenuIcon("Stop", "\uE71A", "#FFA5B8", () => ServiceAction("Stop", item), running),
                    new MenuIcon("Restart", "\uE72C", "#9BBCFF", () => ServiceAction("Restart", item), running),
                    new MenuIcon("Go to details", "\uE8FD", "#9BBCFF", () => GoTo("Details", "d:" + item.Pid), item.Pid > 0)));
                menu.Items.Add(new Separator());
                var startup = MenuEntry("Startup type", "\uE7E8");
                foreach (var (label, mode) in new[] { ("Automatic", "auto"), ("Automatic (delayed)", "delayed-auto"), ("Manual", "demand"), ("Disabled", "disabled") })
                    startup.Items.Add(CheckedMenu(label, item.StartType == label, () => ServiceStartup(item, label, mode)));
                menu.Items.Add(startup);
                menu.Items.Add(MenuAction("Search online", () => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://www.bing.com/search?q=" + Uri.EscapeDataString(item.Display + " windows service")) { UseShellExecute = true })?.Dispose(); } catch (Win32Exception) { } }, null, "\uE721"));
                menu.Items.Add(MenuAction("Copy name", () => w.CopyText(item.Name), null, "\uE8C8"));
                menu.Items.Add(MenuAction("Open Services console", () => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("services.msc") { UseShellExecute = true })?.Dispose(); } catch (Win32Exception) { } }, null, "\uE713"));
                menu.Items.Add(MenuAction("Delete service…", () => _ = DeleteService(item)));
                return menu;
            };
            return servicesTable.BuildHorizontalScroller();
        }

        void RefreshServices()
        {
            if (serviceRead is not { IsCompleted: false } && DateTime.UtcNow - servicesAt > TimeSpan.FromSeconds(3))
                serviceRead = ReadServiceSnapshot();
            RenderServices();
        }

        async Task ReadServiceSnapshot()
        {
            int revision;
            do
            {
                revision = serviceRevision;
                try
                {
                    var (snapshot, icons) = await Task.Run(() =>
                    {
                        var entries = TaskManagerSystem.ReadServices();
                        return (entries, entries.ToDictionary(item => item.Name,
                            item => TaskManagerSystem.ExecutableOf(item.ImagePath ?? ""), StringComparer.Ordinal));
                    });
                    if (revision == serviceRevision && !services.SequenceEqual(snapshot))
                    {
                        services = snapshot;
                        serviceIcons = icons;
                    }
                }
                catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error)) { }
            } while (revision != serviceRevision);
            servicesAt = DateTime.UtcNow;
            if (loaded && tab == "Services") RenderServices();
        }

        void RenderServices()
        {
            if (servicesTable == null) return;
            var query = search.Text.Trim();
            var column = servicesTable.SortColumn;
            var signature = (services, query + "\u0001" + serviceFilter, column, servicesTable.SortDescending);
            if (renderedServices == signature) return;
            renderedServices = signature;
            var rows = services.Where(item => serviceFilter switch { "Running" => item.State == "Running", "Stopped" => item.State != "Running", _ => true }).Where(item => query.Length == 0 || item.Display.Contains(query, StringComparison.OrdinalIgnoreCase) || item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || item.Description.Contains(query, StringComparison.OrdinalIgnoreCase)).Select(item => new TmRow
            {
                Key = "s:" + item.Name, Tag = item,
                Cells = [item.Display, item.Pid > 0 ? item.Pid.ToString() : "", item.State, item.StartType, item.Description],
                Sorts = [item.Display, item.Pid, item.State, item.StartType, item.Description],
                Marker = item.State == "Running" ? runningService : null, IconPath = serviceIcons.GetValueOrDefault(item.Name) ?? TaskIcons.ServiceKey, Tip = item.Name
            }).ToList();
            var ordered = servicesTable.SortDescending ? rows.OrderByDescending(row => row.Sorts[column] ?? "", Comparer<IComparable>.Create(Compare)) : rows.OrderBy(row => row.Sorts[column] ?? "", Comparer<IComparable>.Create(Compare));
            servicesTable.SetRows(ordered.ThenBy(row => row.Key, StringComparer.Ordinal).ToList());
        }

        void InvalidateServices()
        {
            ++serviceRevision;
            servicesAt = DateTime.MinValue;
            Refresh();
        }

        void ServiceAction(string verb)
        {
            var item = services.FirstOrDefault(entry => "s:" + entry.Name == servicesTable?.SelectedKey);
            if (item == null) { w.Notify("Select a service first."); return; }
            ServiceAction(verb, item);
        }

        async void ServiceAction(string verb, ServiceItem item)
        {
            if (verb != "Start" && !w.ConfirmWindowsChange("Fylr.TaskManager", verb + " service", item.Display, verb + "ing a service can stop programs that depend on it.", verb)) return;
            if (verb == "Start" && !w.ConfirmWindowsChange("Fylr.TaskManager", "Start service", item.Display, "Windows starts this service.", "Start")) return;
            // The engine asks the Service Control Manager directly; only when Windows wants administrator rights does an
            // approved elevated PowerShell do it.
            if (verb is "Start" or "Stop" && await Task.Run(() => TaskManagerSystem.ControlService(item.Name, verb == "Start")) == 0)
            {
                w.Notify(item.Display + ": " + verb.ToLowerInvariant() + " requested.");
                InvalidateServices();
                return;
            }
            try
            {
                var command = verb switch { "Start" => "Start-Service", "Stop" => "Stop-Service -Force", _ => "Restart-Service -Force" } + " -Name " + PowerShellQuote(item.Name);
                var exit = await RunNetworkPowerShell(command);
                w.Notify(exit == 0 ? item.Display + ": " + verb.ToLowerInvariant() + " finished." : "Windows could not " + verb.ToLowerInvariant() + " " + item.Display + ".");
            }
            catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error)) { w.Notify(ManagementOperationFailure(error)); }
            InvalidateServices();
        }

        async void ServiceStartup(ServiceItem item, string type, string mode)
        {
            if (!w.ConfirmWindowsChange("Fylr.TaskManager", "Change startup type", item.Display, "The new startup type is " + type + ".", "Change")) return;
            if (TaskManagerService.Available && await Task.Run(() => TaskManagerService.Send("service-startup", item.Name, mode).Code) == 0)
            {
                w.Notify("Startup type set to " + type + ".");
                InvalidateServices();
                return;
            }
            try
            {
                var exit = await WindowsManagementQuery.RunApprovedTool("sc.exe", ["config", item.Name, "start=", mode]);
                w.Notify(exit == 0 ? "Startup type set to " + type + "." : "Windows could not change the startup type.");
            }
            catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error)) { w.Notify(ManagementOperationFailure(error)); }
            InvalidateServices();
        }

        async Task DeleteService(ServiceItem item)
        {
            if (!w.ConfirmAction("Delete service", $"Delete the Windows service “{item.Display}”?",
                    item.Name + " · Programs that depend on this service can stop working.", "Delete service", "\uE74D", destructive: true)) return;
            if (TaskManagerService.Available && await Task.Run(() => TaskManagerService.Send("service-delete", item.Name).Code) == 0)
            {
                w.Notify(item.Display + " was deleted.");
                InvalidateServices();
                return;
            }
            try
            {
                var exit = await WindowsManagementQuery.RunApprovedTool("sc.exe", ["delete", item.Name]);
                w.Notify(exit == 0 ? "Windows accepted the service deletion." : "Windows could not delete that service.");
            }
            catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error)) { w.Notify(ManagementOperationFailure(error)); }
            InvalidateServices();
        }

        // ---- Settings ----

        readonly StackPanel settingsPanel = new();

        FrameworkElement BuildSettingsTab()
        {
            var scroll = new ScrollViewer { Content = settingsPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
            BuildSettings();
            return scroll;
        }

        void RefreshSettings() { }

        void BuildSettings()
        {
            settingsPanel.Children.Clear();
            var card = new StackPanel { MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left };
            card.Children.Add(Text("Update speed", 13.5, ink, FontWeights.SemiBold));
            var speed = new ComboBox { ItemsSource = new[] { "High", "Normal", "Low", "Paused" }, SelectedItem = w.prefs.TaskManagerSpeed, Width = 220, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 14) };
            speed.SelectionChanged += (_, _) => { w.prefs.TaskManagerSpeed = (string)speed.SelectedItem; w.Save(); ApplySpeed(); BuildActions(); };
            card.Children.Add(speed);
            card.Children.Add(Text("Default tab", 13.5, ink, FontWeights.SemiBold));
            var start = new ComboBox { ItemsSource = Tabs.Select(item => item.Label).ToArray(), SelectedIndex = Math.Max(0, Array.FindIndex(Tabs, item => item.Id == w.prefs.TaskManagerTab)), Width = 220, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 14) };
            start.SelectionChanged += (_, _) => { w.prefs.TaskManagerTab = Tabs[start.SelectedIndex].Id; w.Save(); };
            card.Children.Add(start);
            var top = new CheckBox { Content = "Keep the Fylr window on top of other windows while this page is open", IsChecked = w.prefs.TaskManagerTopmost, Margin = new Thickness(0, 0, 0, 10) };
            top.Checked += (_, _) => { w.prefs.TaskManagerTopmost = true; w.Save(); w.Topmost = true; };
            top.Unchecked += (_, _) => { w.prefs.TaskManagerTopmost = false; w.Save(); w.Topmost = false; };
            card.Children.Add(top);
            var user = new CheckBox { Content = "Show the full account name (DOMAIN\\user)", IsChecked = w.prefs.TaskManagerFullAccount, Margin = new Thickness(0, 0, 0, 14) };
            user.Checked += (_, _) => { w.prefs.TaskManagerFullAccount = true; w.Save(); };
            user.Unchecked += (_, _) => { w.prefs.TaskManagerFullAccount = false; w.Save(); };
            card.Children.Add(user);
            var virtualAdapters = new CheckBox { Content = "Show virtual adapters (Hyper-V, WSL, VPN, VirtualBox, Bluetooth) in Performance", IsChecked = w.prefs.TaskManagerVirtualAdapters, Margin = new Thickness(0, 0, 0, 14) };
            virtualAdapters.Checked += (_, _) => { w.prefs.TaskManagerVirtualAdapters = true; w.Save(); };
            virtualAdapters.Unchecked += (_, _) => { w.prefs.TaskManagerVirtualAdapters = false; w.Save(); };
            card.Children.Add(virtualAdapters);
            var hotkey = new CheckBox { Content = "Ctrl+Alt+Esc shows or hides Task Manager from anywhere (after Fylr restarts)", IsChecked = w.prefs.TaskManagerHotkey, Margin = new Thickness(0, 0, 0, 10) };
            hotkey.Checked += (_, _) => { w.prefs.TaskManagerHotkey = true; w.Save(); };
            hotkey.Unchecked += (_, _) => { w.prefs.TaskManagerHotkey = false; w.Save(); };
            card.Children.Add(hotkey);
            var trayCpu = new CheckBox { Content = "Show live CPU use in the notification area", IsChecked = w.prefs.TaskManagerTrayCpu, Margin = new Thickness(0, 0, 0, 14) };
            trayCpu.Checked += (_, _) => { w.prefs.TaskManagerTrayCpu = true; w.Save(); w.UpdateCpuMeter(); };
            trayCpu.Unchecked += (_, _) => { w.prefs.TaskManagerTrayCpu = false; w.Save(); w.UpdateCpuMeter(); };
            card.Children.Add(trayCpu);
            var readout = new CheckBox { Content = "Show CPU, memory and network on the taskbar, next to the notification area", IsChecked = w.prefs.TaskManagerTaskbarReadout, Margin = new Thickness(0, 0, 0, 14) };
            readout.Checked += (_, _) => { w.prefs.TaskManagerTaskbarReadout = true; w.Save(); w.UpdateTaskbarReadout(); };
            readout.Unchecked += (_, _) => { w.prefs.TaskManagerTaskbarReadout = false; w.Save(); w.UpdateTaskbarReadout(); };
            card.Children.Add(readout);
            var background = new CheckBox
            {
                Content = "Background service (no UAC prompts)", IsChecked = TaskManagerService.Available, Margin = new Thickness(0, 0, 0, 14),
                ToolTip = "Installs a small Fylr service that runs as SYSTEM and does only Task Manager work: network rates, ending or changing " +
                    "elevated processes, services and connections. Only you and administrators can use it. Turning it on or off asks Windows once."
            };
            var changing = false;
            async void SetBackground(bool on)
            {
                if (changing) return;
                changing = true;
                var ok = await TaskManagerService.SetInstalled(on);
                w.Notify(ok ? (on ? "The background service is installed." : "The background service was removed.") : "Windows did not change the background service.");
                background.IsChecked = TaskManagerService.Available || (ok && on);
                changing = false;
            }
            background.Checked += (_, _) => { if (!TaskManagerService.Available) SetBackground(true); };
            background.Unchecked += (_, _) => SetBackground(false);
            card.Children.Add(background);
            var languageRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
            var languageLabel = Text(L("Language"), 12.5, ink);
            languageLabel.VerticalAlignment = VerticalAlignment.Center;
            languageLabel.Margin = new Thickness(0, 0, 10, 0);
            languageRow.Children.Add(languageLabel);
            var language = new ComboBox { ItemsSource = TaskManagerLanguage.Available.Select(item => item.Id == "System" ? L(item.Name) : item.Name).ToArray(), MinWidth = 190 };
            language.Style = (Style)w.FindResource("FylrSettingsComboBox");
            language.SelectedIndex = Math.Max(0, Array.FindIndex(TaskManagerLanguage.Available, item => item.Id == (w.prefs.TaskManagerLanguage ?? "System")));
            language.SelectionChanged += (_, _) =>
            {
                if (language.SelectedIndex < 0) return;
                w.prefs.TaskManagerLanguage = TaskManagerLanguage.Available[language.SelectedIndex].Id;
                w.Save();
                w.Notify("The Task Manager language changes the next time it opens.");
            };
            languageRow.Children.Add(language);
            card.Children.Add(languageRow);
            var debuggerInfo = Text("Debugger used by Debug: " + (debuggerCommand.Value ?? "none registered (Visual Studio or WinDbg register one with Windows)"), 12, muted);
            debuggerInfo.TextWrapping = TextWrapping.Wrap;
            debuggerInfo.Margin = new Thickness(0, 0, 0, 14);
            card.Children.Add(debuggerInfo);

            var networkApproval = new CheckBox
            {
                Content = "Request Windows approval for network rates automatically",
                IsChecked = w.prefs.TaskManagerAutoNetworkApproval,
                Margin = new Thickness(0, 0, 0, 14),
                ToolTip = "Task Manager first tries to collect rates with its current Windows permissions."
            };
            networkApproval.Click += (_, _) =>
            {
                w.prefs.TaskManagerAutoNetworkApproval = networkApproval.IsChecked == true;
                w.Save();
                if (w.prefs.TaskManagerAutoNetworkApproval && processNetworkStatus == ProcessNetworkStatus.Denied)
                    EnableNetworkRates();
            };
            card.Children.Add(networkApproval);

            var aiAccess = new CheckBox { Content = "Allow local MCP clients to read Task Manager data", IsChecked = TaskManagerMcp.IsEnabled(TaskMcpDirectory) };
            aiAccess.Click += (_, _) =>
            {
                try { TaskManagerMcp.SetEnabled(TaskMcpDirectory, aiAccess.IsChecked == true); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    aiAccess.IsChecked = TaskManagerMcp.IsEnabled(TaskMcpDirectory);
                    w.Notify("Fylr could not change MCP access. " + error.Message);
                }
            };
            card.Children.Add(aiAccess);
            var aiDescription = Text("Clients you configure can read resource usage, process names, services, startup entries and saved history.", 12, muted);
            aiDescription.TextWrapping = TextWrapping.Wrap;
            aiDescription.Margin = new Thickness(0, 4, 0, 6);
            card.Children.Add(aiDescription);
            var aiConfig = w.Capsule("\uE8C8", "Copy MCP configuration", () =>
            {
                if (Environment.ProcessPath is not { } executable) return;
                var config = new { mcpServers = new Dictionary<string, object> { ["fylr-task-manager"] = new { command = executable, args = new[] { "--mcp" } } } };
                try { Clipboard.SetText(JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true })); w.Notify("MCP configuration copied."); }
                catch (System.Runtime.InteropServices.ExternalException) { w.Notify("Windows could not copy the MCP configuration."); }
            });
            aiConfig.HorizontalAlignment = HorizontalAlignment.Left;
            aiConfig.Margin = new Thickness(0, 0, 0, 14);
            card.Children.Add(aiConfig);

            var replacementSettings = w.Capsule("\uE713", "Windows replacement settings", w.OpenWindowsReplacementSettings);
            replacementSettings.HorizontalAlignment = HorizontalAlignment.Left;
            card.Children.Add(replacementSettings);
            AddExtraSettings(card);
            settingsPanel.Children.Add(card);
        }
    }
}
