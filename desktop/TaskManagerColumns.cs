using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Controls;

namespace Fylr;

sealed partial class FylrWindow
{
    sealed partial class TaskManagerPage
    {
        // Every column the Details table can show. The visible set and order are the user's (right-click a header to
        // choose, drag a header to move it); hidden columns cost nothing.
        sealed record DetailColumn(string Id, string Header, double Width, bool Right, Func<TaskProcess, string> Text,
            Func<TaskProcess, IComparable> Sort, Func<TaskProcess, double>? Heat = null);

        static readonly string[] DefaultDetailColumns =
            ["name", "pid", "status", "user", "cpu", "memory", "io", "gpu", "priority", "threads", "handles", "started", "description", "path", "connections", "memory-priority"];

        DetailColumn[]? detailCatalog;
        readonly Dictionary<(int Pid, DateTime Started), (string? CommandLine, string? Architecture)> processDetails = new();

        DetailColumn[] DetailCatalog => detailCatalog ??=
        [
            new("name", "Name", 230, false, item => item.Name, item => item.Name),
            new("pid", "PID", 70, true, item => item.Pid.ToString(CultureInfo.InvariantCulture), item => item.Pid),
            new("status", "Status", 110, false, item => ProcessStatus(item, includeRunning: true), item => ProcessStatus(item, includeRunning: true)),
            new("user", "User name", 150, false, item => item.User ?? "", item => item.User ?? ""),
            new("cpu", "CPU", 70, true, item => Percent(item.Cpu).Replace("%", ""), item => item.Cpu, item => Math.Clamp(item.Cpu / 40, 0, 1)),
            new("memory", "Memory", 100, true, item => Megabytes(item.PrivateBytes), item => item.PrivateBytes,
                item => Math.Clamp(item.PrivateBytes / (double)Math.Max(1, (sys?.MemoryTotal ?? 1) * 0.08), 0, 1)),
            new("io", "I/O", 100, true, item => Rate(item.IoBytesPerSecond), item => item.IoBytesPerSecond, item => Math.Clamp(item.IoBytesPerSecond / (20 << 20), 0, 1)),
            new("gpu", "GPU", 70, true, item => item.Gpu < 0.05 ? "0" : Math.Round(item.Gpu).ToString(CultureInfo.CurrentCulture), item => item.Gpu, item => Math.Clamp(item.Gpu / 40, 0, 1)),
            new("priority", "Priority", 110, false, item => item.Priority, item => item.Priority),
            new("threads", "Threads", 80, true, item => item.Threads.ToString(CultureInfo.CurrentCulture), item => item.Threads),
            new("handles", "Handles", 80, true, item => item.Handles.ToString(CultureInfo.CurrentCulture), item => item.Handles),
            new("started", "Started", 150, false, item => item.Started == default ? "" : item.Started.ToString("g", CultureInfo.CurrentCulture), item => item.Started),
            new("description", "Description", 260, false, item => item.Description ?? "", item => item.Description ?? ""),
            new("path", "Path", 520, false, item => item.Path ?? "", item => item.Path ?? ""),
            new("connections", "Connections", 120, true, item => Connections(connectionCount.GetValueOrDefault(item.Pid)), item => connectionCount.GetValueOrDefault(item.Pid)),
            new("memory-priority", "Memory priority", 130, false, item => MemoryPriorityName(item.MemoryPriority), item => item.MemoryPriority),
            // Optional columns
            new("power", "Power usage", 110, false, item => PowerUsage(item), item => PowerScore(item), item => Math.Clamp(PowerScore(item) / 60, 0, 1)),
            new("io-priority", "I/O priority", 100, false, item => item.IoPriority is >= 0 and < 3 and var level ? TaskManagerData.IoPriorities[level] : item.IoPriority == 3 ? "High" : "",
                item => item.IoPriority ?? -1),
            new("ppid", "Parent PID", 90, true, item => item.ParentPid.ToString(CultureInfo.InvariantCulture), item => item.ParentPid),
            new("session", "Session", 70, true, item => item.SessionId.ToString(CultureInfo.InvariantCulture), item => item.SessionId),
            new("architecture", "Architecture", 100, false, item => Detail(item).Architecture ?? "", item => Detail(item).Architecture ?? ""),
            new("command-line", "Command line", 520, false, item => Detail(item).CommandLine ?? "", item => Detail(item).CommandLine ?? ""),
            new("elevated", "Elevated", 80, false, item => item.Elevated ? "Yes" : "No", item => item.Elevated),
            new("io-read", "I/O read", 100, true, item => item.ReadBytesPerSecond is { } read ? Rate(read) : "—", item => item.ReadBytesPerSecond ?? -1),
            new("io-write", "I/O write", 100, true, item => item.WriteBytesPerSecond is { } write ? Rate(write) : "—", item => item.WriteBytesPerSecond ?? -1),
            new("download", "Download", 100, true, item => item.DownloadBytesPerSecond is { } down ? Rate(down) : "—", item => item.DownloadBytesPerSecond ?? -1),
            new("upload", "Upload", 100, true, item => item.UploadBytesPerSecond is { } up ? Rate(up) : "—", item => item.UploadBytesPerSecond ?? -1),
            new("working-set", "Working set", 110, true, item => Megabytes(item.WorkingSet), item => item.WorkingSet),
            new("peak-working-set", "Peak working set", 130, true, item => Megabytes(item.PeakWorkingSet), item => item.PeakWorkingSet),
            new("commit", "Commit size", 110, true, item => Megabytes(item.CommitBytes), item => item.CommitBytes),
            new("peak-commit", "Peak commit", 110, true, item => Megabytes(item.PeakCommitBytes), item => item.PeakCommitBytes),
            new("virtual", "Virtual size", 110, true, item => Megabytes(item.VirtualBytes), item => item.VirtualBytes),
            new("page-faults", "Page faults", 110, true, item => item.PageFaults.ToString("N0", CultureInfo.CurrentCulture), item => item.PageFaults),
            new("cpu-time", "CPU time", 100, true, item => Duration(item.KernelTime + item.UserTime), item => item.KernelTime + item.UserTime),
            new("kernel-time", "Kernel time", 100, true, item => Duration(item.KernelTime), item => item.KernelTime),
            new("context-switches", "Context switches", 130, true, item => item.ContextSwitches.ToString("N0", CultureInfo.CurrentCulture), item => item.ContextSwitches),
            new("read-total", "Total read", 100, true, item => Megabytes(item.ReadBytes), item => item.ReadBytes),
            new("write-total", "Total written", 110, true, item => Megabytes(item.WriteBytes), item => item.WriteBytes),
        ];

        // List filters (Services, Startup, Connections): a capsule showing the current choice with a dropdown of choices.
        string serviceFilter = "All", startupFilter = "All", connectionProtocol = "All", connectionState = "All";
        bool connectionHideSystem;

        Button FilterButton(string label, string current, string[] choices, Action<string> choose)
        {
            var button = w.Capsule("\uE71C", current == "All" || current == "Shown" ? L(label) : L(label) + ": " + L(current), () => { });
            button.Margin = new System.Windows.Thickness(6, 0, 0, 0);
            button.ToolTip = L(label);
            w.SetDropdown(button, choices.Select(choice => CheckedMenu(choice, choice == current, () =>
            {
                choose(choice);
                renderedServices = default;
                BuildActions();
                Refresh();
            })));
            return button;
        }

        // ---- Processes table columns: the ten standard ones plus optional ones; Process always stays first ----

        sealed record ProcessColumn(string Id, string Header, double Width, bool Right, bool Heat);

        static readonly ProcessColumn[] ProcessCatalog =
        [
            new("process", "Process", 0, false, false), new("pid", "PID", 58, true, false), new("cpu", "CPU", 58, true, true),
            new("memory", "Memory", 80, true, true), new("io-read", "I/O read", 76, true, true), new("io-write", "I/O write", 76, true, true),
            new("gpu", "GPU", 55, true, true), new("tcp", "TCP", 52, true, false), new("download", "Download", 80, true, true), new("upload", "Upload", 80, true, true),
            // Optional
            new("power", "Power usage", 90, false, true), new("status", "Status", 110, false, false), new("user", "User name", 120, false, false),
            new("threads", "Threads", 64, true, false), new("handles", "Handles", 70, true, false), new("working-set", "Working set", 90, true, false),
            new("commit", "Commit size", 90, true, false), new("page-faults", "Page faults", 90, true, false), new("cpu-time", "CPU time", 80, true, false),
            new("started", "Started", 130, false, false),
        ];

        static readonly string[] DefaultProcessColumns = ["process", "pid", "cpu", "memory", "io-read", "io-write", "gpu", "tcp", "download", "upload"];

        int[] VisibleProcessIndexes()
        {
            var ids = w.prefs.TaskManagerProcessColumns is { Count: > 0 } saved ? saved : DefaultProcessColumns.ToList();
            var indexes = ids.Select(id => Array.FindIndex(ProcessCatalog, column => column.Id == id)).Where(index => index > 0).Distinct().ToList();
            indexes.Insert(0, 0);
            return indexes.ToArray();
        }

        void AddOptionalProcessColumns(TmRow row, IReadOnlyCollection<TaskProcess> members)
        {
            var lead = members.FirstOrDefault(item => item.HasWindow) ?? members.FirstOrDefault();
            var power = members.Count == 0 ? 0 : members.Sum(PowerScore);
            var threads = members.Sum(item => item.Threads);
            var handles = members.Sum(item => item.Handles);
            var workingSet = members.Sum(item => item.WorkingSet);
            var commit = members.Sum(item => item.CommitBytes);
            var faults = members.Sum(item => item.PageFaults);
            var cpuTime = TimeSpan.FromTicks(members.Sum(item => (item.KernelTime + item.UserTime).Ticks));
            var status = lead == null ? "" : ProcessStatus(lead);
            var started = members.Where(item => item.Started != default).Select(item => item.Started).DefaultIfEmpty().Min();
            row.Cells = [.. row.Cells, L(PowerUsageLevel(power)), status, lead?.User ?? "", threads.ToString("N0", CultureInfo.CurrentCulture),
                handles.ToString("N0", CultureInfo.CurrentCulture), Megabytes(workingSet), Megabytes(commit), faults.ToString("N0", CultureInfo.CurrentCulture),
                Duration(cpuTime), started == default ? "" : started.ToString("g", CultureInfo.CurrentCulture)];
            row.Heat = [.. row.Heat, Math.Clamp(power / 60, 0, 1), 0, 0, 0, 0, 0, 0, 0, 0, 0];
            row.Sorts = [.. row.Sorts, power, status, lead?.User ?? "", threads, handles, workingSet, commit, faults, cpuTime, started];
        }

        void ProjectProcessColumns(TmRow row)
        {
            var visible = VisibleProcessIndexes();
            if (visible.Length == ProcessCatalog.Length && visible.SequenceEqual(Enumerable.Range(0, visible.Length))) return;
            string[] cells = row.Cells; double[] heat = row.Heat; IComparable?[] sorts = row.Sorts;
            row.Cells = visible.Select(index => index < cells.Length ? cells[index] : "").ToArray();
            row.Heat = visible.Select(index => index < heat.Length ? heat[index] : 0).ToArray();
            row.Sorts = visible.Select(index => index < sorts.Length ? sorts[index] : null).ToArray();
        }

        void ApplyProcessColumns()
        {
            if (processTable == null) return;
            var visible = VisibleProcessIndexes();
            processTable.Columns.Clear();
            for (var position = 0; position < visible.Length; position++)
            {
                var at = position;
                var column = ProcessCatalog[visible[position]];
                processTable.Columns.Add(new TmColumn { Id = column.Id, Header = column.Header, Width = column.Width, Right = column.Right, Heat = column.Heat, Sort = row => row.Sorts[at] });
            }
            if (processTable.SortColumn >= visible.Length) processTable.SortColumn = 2;
            processTable.BuildHeader();
        }

        void SaveProcessColumns(IEnumerable<string> ids)
        {
            w.prefs.TaskManagerProcessColumns = ids.Where(id => id != "process").Prepend("process").Distinct().ToList();
            w.Save();
            ApplyProcessColumns();
            RefreshProcesses();
        }

        void ShowProcessColumnMenu(int index)
        {
            var visible = VisibleProcessIndexes().Select(position => ProcessCatalog[position].Id).ToList();
            var menu = w.AcrylicMenu();
            if (index > 0 && index < visible.Count)
            {
                var id = visible[index];
                menu.Items.Add(MenuAction("Hide “" + L(ProcessCatalog.First(column => column.Id == id).Header) + "”", () => SaveProcessColumns(visible.Where(item => item != id)), null, "\uE8F2"));
                menu.Items.Add(new Separator());
            }
            var choose = MenuEntry("Columns", "\uE71D");
            foreach (var column in ProcessCatalog.Skip(1))
            {
                var id = column.Id;
                var on = visible.Contains(id);
                choose.Items.Add(CheckedMenu(column.Header, on, () => SaveProcessColumns(on ? visible.Where(entry => entry != id) : visible.Append(id))));
            }
            menu.Items.Add(choose);
            menu.Items.Add(MenuAction("Reset columns", () => SaveProcessColumns(DefaultProcessColumns), null, "\uE777"));
            menu.Items.Add(new MenuItem { Header = L("Drag a header to move its column"), IsEnabled = false });
            menu.IsOpen = true;
        }

        void MoveProcessColumn(int from, int to)
        {
            var visible = VisibleProcessIndexes().Select(position => ProcessCatalog[position].Id).ToList();
            if (from <= 0 || to <= 0 || from >= visible.Count || to >= visible.Count) return;
            var id = visible[from];
            visible.RemoveAt(from);
            visible.Insert(to, id);
            SaveProcessColumns(visible);
        }

        static string PowerUsageLevel(double score) => score switch { < 1 => "Very low", < 5 => "Low", < 15 => "Moderate", < 35 => "High", _ => "Very high" };

        static string Duration(TimeSpan time) => time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time:mm\\:ss}" : time.ToString("mm\\:ss", CultureInfo.InvariantCulture);

        // Windows' five power-usage levels from the process's CPU, GPU, disk and network activity.
        static double PowerScore(TaskProcess item) =>
            item.Cpu + item.Gpu * 0.6 + item.IoBytesPerSecond / (4 << 20) + ((item.DownloadBytesPerSecond ?? 0) + (item.UploadBytesPerSecond ?? 0)) / (2 << 20);

        static string PowerUsage(TaskProcess item) => L(PowerUsageLevel(PowerScore(item)));

        (string? CommandLine, string? Architecture) Detail(TaskProcess item)
        {
            if (item.Pid <= 4) return (null, null);
            if (!processDetails.TryGetValue((item.Pid, item.Started), out var known))
            {
                if (processDetails.Count > 4096) processDetails.Clear();
                processDetails[(item.Pid, item.Started)] = known = TaskManagerNative.Details(item.Pid);
            }
            return known;
        }

        DetailColumn[] VisibleDetailColumns()
        {
            var chosen = w.prefs.TaskManagerDetailsColumns is { Count: > 0 } saved ? saved : DefaultDetailColumns.ToList();
            var byId = DetailCatalog.ToDictionary(column => column.Id);
            var visible = chosen.Where(byId.ContainsKey).Distinct().Select(id => byId[id]).ToArray();
            return visible.Length > 0 ? visible : DefaultDetailColumns.Select(id => byId[id]).ToArray();
        }

        void ApplyDetailColumns()
        {
            if (detailsTable == null) return;
            var visible = VisibleDetailColumns();
            detailsTable.Columns.Clear();
            for (var index = 0; index < visible.Length; index++)
            {
                var at = index;
                var column = visible[index];
                detailsTable.Columns.Add(new TmColumn { Id = column.Id, Header = column.Header, Width = column.Width, Right = column.Right, Heat = column.Heat != null, Sort = row => row.Sorts[at] });
            }
            if (detailsTable.SortColumn >= visible.Length) detailsTable.SortColumn = 0;
            detailsTable.BuildHeader();
        }

        void SaveDetailColumns(IEnumerable<string> ids)
        {
            w.prefs.TaskManagerDetailsColumns = ids.ToList();
            w.Save();
            ApplyDetailColumns();
            RefreshDetails();
        }

        // Right-click a header: hide it, or tick any column on or off; reset restores Windows' usual set.
        void ShowDetailColumnMenu(int index)
        {
            var visible = VisibleDetailColumns().Select(column => column.Id).ToList();
            var menu = w.AcrylicMenu();
            if (index >= 0 && index < visible.Count && visible.Count > 1)
            {
                var id = visible[index];
                menu.Items.Add(MenuAction("Hide “" + DetailCatalog.First(column => column.Id == id).Header + "”", () => SaveDetailColumns(visible.Where(item => item != id)), null, ""));
                menu.Items.Add(new Separator());
            }
            var choose = MenuEntry("Columns", "");
            foreach (var column in DetailCatalog)
            {
                var id = column.Id;
                var on = visible.Contains(id);
                var item = CheckedMenu(column.Header, on, () => SaveDetailColumns(on ? visible.Where(entry => entry != id) : visible.Append(id)));
                item.StaysOpenOnClick = false;
                choose.Items.Add(item);
            }
            menu.Items.Add(choose);
            menu.Items.Add(MenuAction("Reset columns", () => SaveDetailColumns(DefaultDetailColumns), null, ""));
            menu.Items.Add(new MenuItem { Header = "Drag a header to move its column", IsEnabled = false });
            menu.IsOpen = true;
        }

        void MoveDetailColumn(int from, int to)
        {
            var visible = VisibleDetailColumns().Select(column => column.Id).ToList();
            if (from < 0 || from >= visible.Count || to < 0 || to >= visible.Count) return;
            var id = visible[from];
            visible.RemoveAt(from);
            visible.Insert(to, id);
            SaveDetailColumns(visible);
        }

        TmRow DetailRow(TaskProcess item, DetailColumn[] visible) => new()
        {
            Key = ProcessKey("d", item), Tag = item,
            Cells = visible.Select(column => column.Text(item)).ToArray(),
            Heat = visible.Select(column => column.Heat?.Invoke(item) ?? 0).ToArray(),
            Sorts = visible.Select(column => column.Sort(item)).ToArray(),
            IconPath = TaskIcons.For(item), Tip = item.Path ?? item.Name
        };
    }
}
