using System;
using System.Collections.Generic;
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

namespace Fylr;

internal enum TaskHistoryMetric { Cpu, Memory, Disk, Network, Gpu }

internal sealed record TaskHistoryApp(string Name, double Cpu, long Memory, double Io, double Gpu)
{
    public string? Key { get; init; }      // the program path (lowercase) for watched programs
    public int Instances { get; init; }
}
internal sealed record TaskHistorySample(DateTimeOffset Time, double Cpu, double Memory, double Disk, double Network, double Gpu, TaskHistoryApp[] Apps)
{
    // Watched programs are recorded every sample whether or not they are among the busiest.
    public TaskHistoryApp[]? Watched { get; init; }

    public double Value(TaskHistoryMetric metric) => metric switch
    {
        TaskHistoryMetric.Cpu => Cpu,
        TaskHistoryMetric.Memory => Memory,
        TaskHistoryMetric.Disk => Disk,
        TaskHistoryMetric.Network => Network,
        _ => Gpu
    };

    public static double Usage(TaskHistoryApp app, TaskHistoryMetric metric) => metric switch
    {
        TaskHistoryMetric.Cpu => app.Cpu,
        TaskHistoryMetric.Memory => app.Memory,
        TaskHistoryMetric.Disk => app.Io,
        TaskHistoryMetric.Gpu => app.Gpu,
        _ => 0
    };

    public static TaskHistorySample Capture(DateTimeOffset now, TaskSystem system, IReadOnlyList<TaskProcess> processes,
        IReadOnlyList<TaskDisk> disks, IReadOnlyList<TaskNetwork> network, IReadOnlyList<TaskGpu> gpus, IReadOnlyCollection<string>? watched = null)
    {
        TaskHistoryApp[]? watchedApps = null;
        if (watched is { Count: > 0 })
            watchedApps = watched.Select(key =>
            {
                var running = processes.Where(item => item.Path != null && string.Equals(item.Path, key, StringComparison.OrdinalIgnoreCase)).ToArray();
                return new TaskHistoryApp(Path.GetFileName(key), running.Sum(item => item.Cpu), running.Sum(item => item.PrivateBytes),
                    running.Sum(item => item.IoBytesPerSecond), running.Select(item => item.Gpu).DefaultIfEmpty().Max()) { Key = key.ToLowerInvariant(), Instances = running.Length };
            }).ToArray();
        var apps = processes.Where(item => item.Pid > 0).GroupBy(item => item.GroupKey.Length == 0 ? item.Name : item.GroupKey)
            .Select(group =>
            {
                var lead = group.MaxBy(item => item.PrivateBytes)!;
                return new TaskHistoryApp(lead.Description ?? lead.Name, group.Sum(item => item.Cpu), group.Sum(item => item.PrivateBytes),
                    group.Sum(item => item.IoBytesPerSecond), group.Max(item => item.Gpu));
            }).ToArray();
        var leaders = new[] { TaskHistoryMetric.Cpu, TaskHistoryMetric.Memory, TaskHistoryMetric.Disk, TaskHistoryMetric.Gpu }
            .SelectMany(metric => apps.OrderByDescending(app => Usage(app, metric)).Where(app => Usage(app, metric) > 0).Take(8))
            .Distinct().ToArray();
        return new(now, system.Cpu, system.MemoryTotal <= 0 ? 0 : 100d * (system.MemoryTotal - system.MemoryAvailable) / system.MemoryTotal,
            disks.Sum(disk => disk.ReadBytesPerSecond + disk.WriteBytesPerSecond),
            network.Sum(adapter => adapter.ReceiveBitsPerSecond + adapter.SendBitsPerSecond) / 8,
            gpus.Select(gpu => gpu.Utilization).DefaultIfEmpty().Max(), leaders) { Watched = watchedApps };
    }
}

// One append-only file per UTC day. A partial write costs at most one sample and does not discard other days.
internal sealed class TaskHistoryStore(string directory)
{
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);
    internal static readonly TimeSpan Retention = TimeSpan.FromDays(7);
    const long MaxDailySize = 24 * 1024 * 1024;
    static readonly object gate = new();

    static string DayName(DateTime day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".jsonl";

    internal void Append(TaskHistorySample sample)
    {
        lock (gate)
        {
            Directory.CreateDirectory(directory);
            var file = Path.Combine(directory, DayName(sample.Time.UtcDateTime));
            if (!File.Exists(file) || new FileInfo(file).Length < MaxDailySize)
                File.AppendAllText(file, JsonSerializer.Serialize(sample) + "\n");
            var keepFrom = sample.Time.UtcDateTime.Date - Retention;
            foreach (var day in Directory.EnumerateFiles(directory, "????-??-??.jsonl"))
                if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(day), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date) && date < keepFrom)
                    File.Delete(day);
        }
    }

    internal List<TaskHistorySample> Read(DateTimeOffset from, DateTimeOffset until)
    {
        from = from > until - Retention ? from : until - Retention;
        var samples = new List<TaskHistorySample>();
        lock (gate)
        {
            for (var day = from.UtcDateTime.Date; day <= until.UtcDateTime.Date; day = day.AddDays(1))
            {
                var file = Path.Combine(directory, DayName(day));
                if (!File.Exists(file) || new FileInfo(file).Length > MaxDailySize + 65536) continue;
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                while (reader.ReadLine() is { } line)
                {
                    if (line.Length is 0 or > 65536) continue;
                    try
                    {
                        var sample = JsonSerializer.Deserialize<TaskHistorySample>(line);
                        if (sample is { Apps.Length: <= 32 } && sample.Time >= from && sample.Time <= until) samples.Add(sample);
                    }
                    catch (JsonException) { }
                }
            }
        }
        return samples.OrderBy(sample => sample.Time).ToList();
    }
}

sealed partial class FylrWindow
{
    sealed partial class TaskManagerPage
    {
        readonly TaskHistoryStore timelineStore = new(Path.Combine(DataDirectory, "task-resource-history"));
        readonly List<TaskHistorySample> timeline = [];
        TaskHistoryGraph? timelineGraph;
        TmTable? timelineTable;
        TextBlock? timelineNote;
        DateTimeOffset lastTimelineSample, timelineStart, timelineEnd;
        TaskHistorySample? timelineSelection;
        TimeSpan timelineRange = TimeSpan.FromMinutes(15);
        TaskHistoryMetric timelineMetric;
        int timelineRead;
        bool timelineLoading, timelineStorageError;

        void RecordResourceHistory()
        {
            if (sys == null) return;
            var now = DateTimeOffset.UtcNow;
            if (now - lastTimelineSample < TaskHistoryStore.Interval && lastTimelineSample <= now) return;
            lastTimelineSample = now;
            var sample = TaskHistorySample.Capture(now, sys, procs, disks, nets, gpus, w.prefs.TaskManagerWatched);
            if (timelineGraph != null)
            {
                timeline.RemoveAll(item => item.Time < now - timelineRange);
                timeline.Add(sample);
                PaintResourceHistory();
            }
            if (!w.visualTest) _ = PersistResourceHistory(sample);
        }

        async Task PersistResourceHistory(TaskHistorySample sample)
        {
            try { await Task.Run(() => timelineStore.Append(sample)); timelineStorageError = false; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            { timelineStorageError = true; PaintResourceHistory(); }
        }

        FrameworkElement BuildResourceHistoryTab()
        {
            var root = new DockPanel();
            var controls = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            (string Label, TimeSpan Value)[] ranges =
            [
                ("15 minutes", TimeSpan.FromMinutes(15)), ("1 hour", TimeSpan.FromHours(1)),
                ("24 hours", TimeSpan.FromDays(1)), ("3 days", TimeSpan.FromDays(3)), ("7 days", TaskHistoryStore.Retention)
            ];
            var time = new ComboBox { ItemsSource = ranges.Select(range => range.Label).ToArray(), SelectedIndex = 0, MinWidth = 125, Margin = new Thickness(0, 0, 8, 0) };
            var metric = new ComboBox { ItemsSource = new[] { "CPU", "Memory", "Disk I/O", "Network I/O", "GPU" }, SelectedIndex = 0, MinWidth = 125 };
            foreach (var dropdown in new[] { time, metric }) dropdown.Style = (Style)w.FindResource("FylrSettingsComboBox");
            AutomationProperties.SetName(time, "Resource history time range");
            AutomationProperties.SetName(metric, "Resource history metric");
            time.SelectionChanged += (_, _) =>
            {
                if (time.SelectedIndex < 0) return;
                timelineRange = ranges[time.SelectedIndex].Value;
                _ = LoadResourceHistory();
            };
            metric.SelectionChanged += (_, _) =>
            {
                if (metric.SelectedIndex < 0) return;
                timelineMetric = (TaskHistoryMetric)metric.SelectedIndex;
                PaintResourceHistory();
            };
            controls.Children.Add(time);
            controls.Children.Add(metric);
            DockPanel.SetDock(controls, Dock.Top);
            root.Children.Add(controls);
            timelineGraph = new TaskHistoryGraph { Height = 158, Focusable = true };
            timelineGraph.Chosen += sample => { timelineSelection = sample; PaintResourceHistory(); };
            AutomationProperties.SetName(timelineGraph, "Resource timeline. Click a point or use the Left and Right arrow keys.");
            DockPanel.SetDock(timelineGraph, Dock.Top);
            root.Children.Add(timelineGraph);
            BuildHistoryViews(controls, root);
            timelineNote = Text("", 12, muted);
            timelineNote.Margin = new Thickness(0, 8, 0, 6);
            timelineNote.TextWrapping = TextWrapping.Wrap;
            DockPanel.SetDock(timelineNote, Dock.Top);
            root.Children.Add(timelineNote);
            timelineTable = NewTable();
            timelineTable.Columns.AddRange(
            [
                new TmColumn { Header = "Busiest apps at selected time", Width = 0 },
                new TmColumn { Header = "CPU", Width = 92, Right = true },
                new TmColumn { Header = "Private memory", Width = 132, Right = true },
                new TmColumn { Header = "Process I/O", Width = 122, Right = true },
                new TmColumn { Header = "GPU", Width = 90, Right = true }
            ]);
            timelineTable.BuildHeader();
            root.Children.Add(timelineTable.Root);
            if (!w.visualTest) _ = LoadResourceHistory();
            return root;
        }

        async Task LoadResourceHistory()
        {
            var request = ++timelineRead;
            var end = DateTimeOffset.UtcNow;
            var start = end - timelineRange;
            var rangeChanged = !timelineLoading && timeline.Count != 0 && timelineStart != start;
            if (rangeChanged) timelineSelection = null;
            timelineLoading = true;
            PaintResourceHistory();
            try
            {
                var result = await Task.Run(() => timelineStore.Read(start, end));
                if (request != timelineRead) return;
                result.AddRange(timeline.Where(sample => sample.Time > end));
                timeline.Clear();
                timeline.AddRange(result);
                timelineStorageError = false;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            { if (request == timelineRead) timelineStorageError = true; }
            finally
            {
                if (request == timelineRead)
                {
                    timelineLoading = false;
                    PaintResourceHistory();
                }
            }
        }

        void PaintResourceHistory()
        {
            if (timelineGraph == null || timelineNote == null || timelineTable == null) return;
            timelineEnd = DateTimeOffset.UtcNow;
            timelineStart = timelineEnd - timelineRange;
            if (timelineSelection?.Time < timelineStart) timelineSelection = null;
            var sample = timelineSelection ?? timeline.LastOrDefault();
            var color = timelineMetric switch
            {
                TaskHistoryMetric.Cpu => CpuColor, TaskHistoryMetric.Memory => MemoryColor, TaskHistoryMetric.Disk => DiskColor,
                TaskHistoryMetric.Network => NetColor, _ => GpuColor
            };
            var points = timeline.Where(item => item.Time >= timelineStart).ToArray();
            timelineGraph.Update(points, timelineStart, timelineEnd, timelineMetric, sample, color, edge, ProgramReading(timelineMetric));
            PaintHistoryViews(points, sample);
            timelineNote.Text = timelineLoading ? "Loading resource history…"
                : timelineStorageError ? "Windows could not read or save resource history."
                : sample == null ? "Resource history records every 30 seconds while Task Manager is open."
                : sample.Time.ToLocalTime().ToString("g") + "  ·  " + (timelineMetric is TaskHistoryMetric.Disk or TaskHistoryMetric.Network
                    ? Rate(sample.Value(timelineMetric)) : Percent(sample.Value(timelineMetric))) +
                    (timelineMetric == TaskHistoryMetric.Network ? "  ·  Network history shows total adapter traffic." : "");
            timelineTable.SetRows(sample == null || timelineMetric == TaskHistoryMetric.Network ? [] : sample.Apps
                .Where(item => TaskHistorySample.Usage(item, timelineMetric) > 0)
                .OrderByDescending(item => TaskHistorySample.Usage(item, timelineMetric)).Take(8)
                .Select((item, index) => new TmRow
                {
                    Key = "history:" + index,
                    Cells = [item.Name, Percent(item.Cpu), Megabytes(item.Memory), Rate(item.Io), Percent(item.Gpu)]
                }).ToList());
        }
    }
}

internal sealed class TaskHistoryGraph : FrameworkElement
{
    TaskHistorySample[] samples = [];
    TaskHistorySample? selected;
    DateTimeOffset start, end;
    TaskHistoryMetric metric;
    Brush line = Brushes.White, grid = Brushes.Gray;
    double maximum = 100;
    public event Action<TaskHistorySample>? Chosen;

    Func<TaskHistorySample, double>? selector;
    double Value(TaskHistorySample sample) => selector?.Invoke(sample) ?? sample.Value(metric);

    // selector: an alternative reading per sample (a watched program); absolute readings scale to their own maximum.
    public void Update(TaskHistorySample[] points, DateTimeOffset first, DateTimeOffset last, TaskHistoryMetric measure,
        TaskHistorySample? selection, Brush series, Brush lines, Func<TaskHistorySample, double>? reading = null)
    {
        (samples, start, end, metric, selected, line, grid, selector) = (points, first, last, measure, selection, series, lines, reading);
        maximum = metric is TaskHistoryMetric.Disk or TaskHistoryMetric.Network || (reading != null && metric == TaskHistoryMetric.Memory)
            ? Math.Max(1, points.Select(Value).DefaultIfEmpty().Max()) : 100;
        InvalidateVisual();
    }

    double X(DateTimeOffset time) => (time - start).TotalSeconds / Math.Max(1, (end - start).TotalSeconds) * ActualWidth;

    protected override void OnRender(DrawingContext context)
    {
        base.OnRender(context);
        var bounds = new Rect(0, 0, ActualWidth, ActualHeight);
        if (bounds.Width < 4 || bounds.Height < 4) return;
        context.DrawRectangle(Brushes.Transparent, new Pen(grid, 1), bounds);
        for (var index = 1; index < 4; index++)
        {
            context.DrawLine(new Pen(grid, 1), new Point(0, bounds.Height * index / 4), new Point(bounds.Width, bounds.Height * index / 4));
            context.DrawLine(new Pen(grid, 1), new Point(bounds.Width * index / 4, 0), new Point(bounds.Width * index / 4, bounds.Height));
        }
        context.PushClip(new RectangleGeometry(bounds));
        Point? previous = null;
        var previousTime = DateTimeOffset.MinValue;
        var stroke = new Pen(line, 1.5);
        foreach (var sample in samples)
        {
            var point = new Point(X(sample.Time), bounds.Height - Math.Clamp(Value(sample) / maximum, 0, 1) * (bounds.Height - 4) - 2);
            if (previous is { } prior && sample.Time - previousTime <= 3 * TaskHistoryStore.Interval) context.DrawLine(stroke, prior, point);
            else context.DrawEllipse(line, null, point, 2.2, 2.2);
            previous = point;
            previousTime = sample.Time;
        }
        if (selected != null)
        {
            var x = X(selected.Time);
            context.DrawLine(new Pen(line, 1), new Point(x, 0), new Point(x, bounds.Height));
        }
        context.Pop();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (samples.Length == 0) return;
        Focus();
        var x = e.GetPosition(this).X;
        Chosen?.Invoke(samples.MinBy(sample => Math.Abs(X(sample.Time) - x))!);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (samples.Length == 0 || e.Key is not (Key.Left or Key.Right or Key.Home or Key.End)) return;
        var index = selected == null ? samples.Length - 1 : Array.IndexOf(samples, selected);
        var next = e.Key switch
        {
            Key.Home => 0, Key.End => samples.Length - 1,
            Key.Left => Math.Max(0, index - 1), _ => Math.Min(samples.Length - 1, index + 1)
        };
        Chosen?.Invoke(samples[next]);
        e.Handled = true;
    }
}
