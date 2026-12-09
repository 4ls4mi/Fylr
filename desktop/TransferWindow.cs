using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Fylr;

// Fylr's own window for copying, moving and deleting: progress, speed and time left, Pause and Cancel,
// and the Replace / Skip / Keep both and Retry / Skip / Cancel prompts. Quick jobs finish before the window ever opens.
sealed partial class FylrWindow
{
    internal Task<ShellOutcome<TransferredItem>> TransferInWindow(IReadOnlyList<TransferRequest> requests, string destination, TransferKind kind)
    {
        var verb = kind == TransferKind.Move ? "Moving" : "Copying";
        var parents = requests.Select(r => Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(r.Source)) ?? r.Source).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var from = parents.Count == 1 ? Path.GetFileName(parents[0]) is { Length: > 0 } leaf ? leaf : parents[0] : "several folders";
        var to = Path.GetFileName(Path.TrimEndingDirectorySeparator(destination)) is { Length: > 0 } name ? name : destination;
        // Files that already exist in the destination, so "Choose files" can list them all at the first conflict.
        var conflicts = requests.Select(request => (Source: request.Source,
                Existing: Path.Combine(destination, request.NewName ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(request.Source)))))
            .Where(pair => File.Exists(pair.Source) && File.Exists(pair.Existing) &&
                !string.Equals(pair.Source, pair.Existing, StringComparison.OrdinalIgnoreCase)).ToList();
        return RunOperation(verb + " " + ItemCount(requests.Count), verb == "Moving" ? "" : "", "From " + from + " to " + to, true,
            host => FileTransferEngine.Transfer(host, requests, destination, kind), conflicts);
    }

    internal Task<ShellOutcome<string>> DeleteInWindow(IReadOnlyList<string> paths) =>
        RunOperation("Deleting " + ItemCount(paths.Count), "", "Permanently deleting from " + FolderLabel(paths[0]), true,
            host => FileTransferEngine.Delete(host, paths));

    internal Task<ShellOutcome<RecycledItem>> RecycleInWindow(IReadOnlyList<string> paths) =>
        RunOperation("Moving " + ItemCount(paths.Count) + " to the Recycle Bin", "", "From " + FolderLabel(paths[0]), false, host =>
        {
            host.Status = "Moving to the Recycle Bin…";
            var owner = Dispatcher.Invoke(ShellOwner);
            return ShellFileOperations.RecycleAsync(owner, paths).GetAwaiter().GetResult();
        });

    static string ItemCount(int count) => count == 1 ? "1 item" : $"{count:N0} items";

    static string FolderLabel(string path)
    {
        var folder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) ?? path;
        return Path.GetFileName(folder) is { Length: > 0 } leaf ? leaf : folder;
    }

    async Task<T> RunOperation<T>(string title, string glyph, string detail, bool determinate, Func<TransferHost, T> work,
        IReadOnlyList<(string Source, string Existing)>? conflicts = null)
    {
        var host = new TransferHost { Determinate = determinate };
        var view = new TransferView(this, host, title, glyph, detail) { KnownConflicts = conflicts ?? [] };
        // Answers chosen in the "Choose files" list are used without asking again.
        host.Conflict = info => view.Decisions.TryGetValue(info.Existing, out var decided)
            ? new ConflictAnswer(decided, false) : Dispatcher.Invoke(() => view.AskConflict(info));
        host.Failure = (path, message) => Dispatcher.Invoke(() => view.AskError(path, message));
        view.Start();
        try { return await Task.Run(() => work(host)); }
        finally { view.Finish(); }
    }

    // One window for every running copy, move and delete, like Explorer's: each operation is a card, the window has
    // its own taskbar button with the overall progress, and it is not owned by a browser window, so Alt+Tab and the
    // taskbar switch to it on its own.
    static Window? operationsWindow;
    static StackPanel? operationsList;
    static readonly List<TransferView> runningOperations = [];

    sealed class TransferView
    {
        readonly FylrWindow owner;
        readonly TransferHost host;
        readonly string title, glyph, detail;
        readonly DispatcherTimer timer;
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly List<double> rates = [];
        Border? card;
        TextBlock? heading, percent, current, speed, remaining, counts;
        Border? track, fill;
        System.Windows.Shapes.Polyline? graph;
        FrameworkElement? details;
        Button? pause;
        bool finished;
        long lastBytes;
        long lastTicks;
        double rate;
        double sweep;
        internal IReadOnlyList<(string Source, string Existing)> KnownConflicts { get; init; } = [];
        internal readonly System.Collections.Concurrent.ConcurrentDictionary<string, ConflictChoice> Decisions = new(StringComparer.OrdinalIgnoreCase);
        internal double Fraction { get; private set; }
        internal bool Indeterminate { get; private set; }
        internal bool Paused => host.Paused;
        internal string Title => title;

        public TransferView(FylrWindow owner, TransferHost host, string title, string glyph, string detail)
        {
            this.owner = owner; this.host = host; this.title = title; this.glyph = glyph; this.detail = detail;
            timer = new DispatcherTimer(DispatcherPriority.Background, owner.Dispatcher) { Interval = TimeSpan.FromMilliseconds(120) };
            timer.Tick += (_, _) => Tick();
        }

        public void Start()
        {
            owner.Notify(title + "…");
            timer.Start();
        }

        public void Finish()
        {
            finished = true;
            timer.Stop();
            if (card == null) return;
            runningOperations.Remove(this);
            operationsList?.Children.Remove(card);
            card = null;
            if (runningOperations.Count == 0 && operationsWindow is { } closing)
            {
                operationsWindow = null;
                operationsList = null;
                closing.Close();
            }
            else UpdateWindow();
        }

        // Delete, copy, move and recycle each keep the colour their menu command uses.
        Color Tone() => ThemeColors.Parse(title.StartsWith("Deleting", StringComparison.Ordinal) ? "#FF8FA3"
            : title.Contains("Recycle", StringComparison.Ordinal) ? "#FFBC89"
            : title.StartsWith("Moving", StringComparison.Ordinal) ? "#84DCCE" : "#9BBCFF");

        // The window only opens once a job is slow enough to be worth showing.
        void Tick()
        {
            if (finished) return;
            if (card == null && clock.ElapsedMilliseconds > 350) Show();
            if (card == null) return;
            var now = clock.ElapsedMilliseconds;
            var done = Interlocked_Read(ref host.DoneBytes);
            var total = host.TotalBytes;
            var items = host.DoneItems;
            Indeterminate = !host.Determinate || (total <= 0 && host.TotalItems <= 0);
            if (Indeterminate)
            {
                sweep = (sweep + .02) % 1.3;
                percent!.Text = host.Status;
                Fraction = 0;
            }
            else
            {
                Fraction = total > 0 ? Math.Min(1.0, (double)done / total) : Math.Min(1.0, (double)items / Math.Max(1, host.TotalItems));
                percent!.Text = $"{(int)(Fraction * 100)}% complete";
            }
            PaintBar();
            if (now - lastTicks >= 500)
            {
                var seconds = (now - lastTicks) / 1000.0;
                var measured = total > 0 ? done : items;
                var instant = (measured - lastBytes) / Math.Max(seconds, .001);
                rate = rate <= 0 ? instant : rate * .6 + instant * .4;
                lastBytes = measured; lastTicks = now;
                rates.Add(Math.Max(rate, 0));
                if (rates.Count > 60) rates.RemoveAt(0);
                DrawGraph();
                speed!.Text = total > 0 && host.Determinate ? "Speed: " + SizeText((long)Math.Max(rate, 0)) + "/s"
                    : rate > 0 ? $"Speed: {rate:N0} items/s" : "";
                var left = total > 0 ? (total - done) / Math.Max(rate, 1) : (host.TotalItems - items) / Math.Max(rate, 1);
                remaining!.Text = rate > 1 && !Indeterminate ? "Time remaining: about " + Duration(left)
                    : host.Determinate ? "Calculating time remaining…" : "";
            }
            var itemsLeft = Math.Max(0, host.TotalItems - items);
            counts!.Text = host.TotalItems > 0
                ? $"Items remaining: {itemsLeft:N0} of {host.TotalItems:N0}" + (total > 0 ? $" ({SizeText(Math.Max(0, total - done))})" : "")
                : "";
            current!.Text = host.Current.Length > 0 ? "Name: " + host.Current : host.Status;
            heading!.Text = host.Paused ? title + " — paused" : title;
            UpdateWindow();
        }

        void PaintBar()
        {
            if (track == null || fill == null) return;
            var width = track.ActualWidth;
            if (Indeterminate)
            {
                fill.Width = width * .3;
                fill.Margin = new Thickness(width * (sweep - .3), 0, 0, 0);
            }
            else
            {
                fill.Margin = new Thickness(0);
                fill.Width = Math.Max(0, width * Fraction);
            }
            fill.Opacity = host.Paused ? .45 : 1;
        }

        void DrawGraph()
        {
            if (graph == null || rates.Count < 2) return;
            var peak = Math.Max(1, rates.Max());
            const double width = 440, height = 34;
            var points = new PointCollection();
            for (var index = 0; index < rates.Count; index++)
                points.Add(new Point(width * index / 59, height - height * rates[index] / peak));
            graph.Points = points;
        }

        static long Interlocked_Read(ref long value) => System.Threading.Interlocked.Read(ref value);

        static string Duration(double seconds)
        {
            if (seconds < 1.5) return "a second";
            if (seconds < 90) return (int)Math.Round(seconds) + " seconds";
            if (seconds < 5400) return (int)Math.Round(seconds / 60) + " minutes";
            return $"{seconds / 3600:0.#} hours";
        }

        Window Show()
        {
            var window = EnsureWindow();
            if (card != null) return window;
            var tone = Tone();
            var toneBrush = new SolidColorBrush(tone);
            heading = Text(title, 15, Ink, FontWeights.SemiBold);
            heading.TextTrimming = TextTrimming.CharacterEllipsis;
            var sub = Text(detail, 12.5, Muted);
            sub.Margin = new Thickness(0, 3, 0, 0);
            sub.TextTrimming = TextTrimming.CharacterEllipsis;

            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
            pause = IconButton("\uE769", "Pause", TogglePause);
            var cancel = IconButton("\uE711", "Cancel", () => host.Cancel());
            actions.Children.Add(pause);
            actions.Children.Add(cancel);
            var top = Horizontal();
            Put(top, actions, Dock.Right);
            var titles = new StackPanel();
            titles.Children.Add(heading);
            titles.Children.Add(sub);
            Put(top, titles);

            percent = Text("0% complete", 12.5, Ink, FontWeights.SemiBold);
            percent.Margin = new Thickness(0, 12, 0, 6);
            track = new Border { Height = 8, CornerRadius = new CornerRadius(4), Background = ColoredWash(toneBrush, 34), BorderBrush = ColoredWash(toneBrush, 70), BorderThickness = new Thickness(1) };
            fill = new Border
            {
                Height = 8, CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left, Width = 0,
                Background = new LinearGradientBrush(FylrWindow.Blend(tone, Colors.White, .35, 255), tone, 0),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = tone, BlurRadius = 10, ShadowDepth = 0, Opacity = .75 }
            };
            var bar = new Grid { ClipToBounds = false };
            bar.Children.Add(track);
            bar.Children.Add(fill);
            bar.SizeChanged += (_, _) => PaintBar();

            var facts = new Grid { Margin = new Thickness(0, 7, 0, 0) };
            facts.ColumnDefinitions.Add(new ColumnDefinition());
            facts.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            remaining = Text("", 12, Muted);
            counts = Text("", 12, Muted);
            counts.HorizontalAlignment = HorizontalAlignment.Right;
            At(facts, remaining, 0, 0);
            At(facts, counts, 0, 1);

            // "More details": current item, speed and a small speed graph.
            current = Text("", 12, Muted);
            current.TextTrimming = TextTrimming.CharacterEllipsis;
            speed = Text("", 12, Muted);
            speed.Margin = new Thickness(0, 3, 0, 0);
            graph = new System.Windows.Shapes.Polyline { Stroke = toneBrush, StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round };
            var graphHost = new Border
            {
                Height = 38, Margin = new Thickness(0, 6, 0, 0), CornerRadius = new CornerRadius(6), Padding = new Thickness(4, 2, 4, 2),
                Background = ColoredWash(toneBrush, 22), Child = new Viewbox { Stretch = Stretch.Fill, Child = new Canvas { Width = 440, Height = 34, Children = { graph } } }
            };
            var more = new StackPanel { Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
            more.Children.Add(current);
            more.Children.Add(speed);
            more.Children.Add(graphHost);
            details = more;
            var toggle = ButtonFor(Inline("\uE70D", "More details", Muted, 12), () => { });
            toggle.HorizontalAlignment = HorizontalAlignment.Left;
            toggle.Padding = Box(4, 2);
            toggle.Margin = new Thickness(-4, 6, 0, 0);
            toggle.Background = Clear;
            toggle.BorderThickness = new Thickness(0);
            toggle.Click += (_, _) =>
            {
                var open = more.Visibility != Visibility.Visible;
                more.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                toggle.Content = Inline(open ? "\uE70E" : "\uE70D", open ? "Fewer details" : "More details", Muted, 12);
            };

            var body = new StackPanel();
            body.Children.Add(top);
            body.Children.Add(percent);
            body.Children.Add(bar);
            body.Children.Add(facts);
            body.Children.Add(toggle);
            body.Children.Add(more);
            var accent = new Border { Width = 3, CornerRadius = new CornerRadius(2), Background = toneBrush, Margin = new Thickness(0, 2, 12, 2) };
            var row = Horizontal();
            Put(row, accent);
            Put(row, body);
            card = Pill(row, owner.CardSurface, 10, new Thickness(12, 11, 14, 10), ColoredWash(toneBrush, 70));
            card.Margin = new Thickness(0, 0, 0, 10);
            runningOperations.Add(this);
            operationsList!.Children.Add(card);
            UpdateWindow();
            if (!window.IsVisible) window.Show();
            return window;
        }

        Window EnsureWindow()
        {
            if (operationsWindow != null) return operationsWindow;
            operationsList = new StackPanel { Margin = new Thickness(16, 12, 16, 4) };
            var content = new ScrollViewer
            {
                Content = operationsList, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                MaxHeight = Math.Min(620, SystemParameters.WorkArea.Height * .7)
            };
            var window = owner.PickerWindow("File operations", content, 520, 200, null, resizable: false, independent: true);
            window.SizeToContent = SizeToContent.Height;
            window.ShowInTaskbar = true;
            window.ResizeMode = ResizeMode.CanMinimize;
            window.TaskbarItemInfo = new System.Windows.Shell.TaskbarItemInfo { ProgressState = System.Windows.Shell.TaskbarItemProgressState.Normal };
            window.Closing += (_, args) =>
            {
                if (runningOperations.Count == 0) return;
                foreach (var view in runningOperations.ToList()) view.host.Cancel();
                args.Cancel = true;
            };
            operationsWindow = window;
            return window;
        }

        // The window title and its taskbar button show the overall state.
        static void UpdateWindow()
        {
            if (operationsWindow is not { } window || runningOperations.Count == 0) return;
            var running = runningOperations;
            var determinate = running.Where(view => !view.Indeterminate).ToList();
            var overall = determinate.Count > 0 ? determinate.Average(view => view.Fraction) : 0;
            var title = running.Count == 1 ? running[0].Title : $"{running.Count} operations running";
            window.Title = determinate.Count > 0 ? $"{(int)(overall * 100)}% · {title}" : title;
            if (window.TaskbarItemInfo is { } taskbar)
            {
                taskbar.ProgressState = running.All(view => view.Paused) ? System.Windows.Shell.TaskbarItemProgressState.Paused
                    : determinate.Count == 0 ? System.Windows.Shell.TaskbarItemProgressState.Indeterminate
                    : System.Windows.Shell.TaskbarItemProgressState.Normal;
                taskbar.ProgressValue = overall;
            }
        }

        void TogglePause()
        {
            if (host.Paused) host.Resume(); else host.Pause();
            if (pause != null)
            {
                pause.Content = NavigationGlyph(host.Paused ? "\uE768" : "\uE769", null);
                pause.ToolTip = host.Paused ? "Resume" : "Pause";
                System.Windows.Automation.AutomationProperties.SetName(pause, (string)pause.ToolTip);
            }
        }

        public ConflictAnswer AskConflict(ConflictInfo info)
        {
            var parent = Show();
            string Describe(string path, bool folder)
            {
                try
                {
                    if (folder || Directory.Exists(path)) return "Folder · modified " + Directory.GetLastWriteTime(path).ToString("g");
                    var file = new FileInfo(path);
                    return SizeText(file.Length) + " · modified " + file.LastWriteTime.ToString("g");
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return ""; }
            }
            var name = Path.GetFileName(info.Existing);
            var body = new StackPanel { Margin = new Thickness(18, 14, 18, 14) };
            // Same heading card as Fylr's other dialogs: the icon in the warning colour, then the question.
            var heading = owner.ConfirmationText("“" + name + "” already exists",
                info.SourceIsFolder ? "A file with this folder's name is already in the destination." : "The destination already has a file with this name.",
                "\uE7BA", tone: DialogTone.Warning);
            heading.Margin = new Thickness(0, 0, 0, 12);
            body.Children.Add(heading);
            Border Card(string label, string path, bool folder)
            {
                var stack = new StackPanel();
                stack.Children.Add(Text(label, 12, Faint, FontWeights.SemiBold));
                var where = Text(Path.GetDirectoryName(path) ?? "", 12.5, Muted);
                where.TextTrimming = TextTrimming.CharacterEllipsis;
                stack.Children.Add(where);
                stack.Children.Add(Text(Describe(path, folder), 12.5, Ink));
                var card = owner.CardPill(stack);
                card.Margin = new Thickness(0, 0, 0, 8);
                return card;
            }
            var cards = new StackPanel();
            cards.Children.Add(Card("Copy from", info.Source, info.SourceIsFolder));
            cards.Children.Add(Card("Already in the destination", info.Existing, false));
            body.Children.Add(cards);
            // "Compare info", as in File Explorer: both items side by side with picture, size and dates.
            var compare = owner.ConflictComparison(info);
            compare.Visibility = Visibility.Collapsed;
            body.Children.Add(compare);
            var all = new CheckBox { Content = "Do this for all conflicts", Foreground = Ink, Margin = new Thickness(0, 6, 0, 0) };
            body.Children.Add(all);

            var choice = ConflictChoice.Skip;
            Window? dialog = null;
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            void Add(string glyph, string label, ConflictChoice result, bool allowed = true)
            {
                if (!allowed) return;
                var button = owner.PickerAction(glyph, label, () => { choice = result; dialog!.Close(); });
                button.Margin = new Thickness(8, 0, 0, 0);
                actions.Children.Add(button);
            }
            var cancel = owner.PickerAction("", "Cancel", () => { host.Cancel(); dialog!.Close(); });
            cancel.IsCancel = true;
            actions.Children.Add(cancel);
            Button? compareButton = null;
            compareButton = owner.PickerAction("\uE9D5", "Compare info", () =>
            {
                var show = compare.Visibility != Visibility.Visible;
                compare.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                cards.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
                compareButton!.Content = Inline("\uE9D5", show ? "Hide comparison" : "Compare info", Ink, 12);
            });
            compareButton.Margin = new Thickness(8, 0, 0, 0);
            actions.Children.Add(compareButton);
            Add("", "Skip", ConflictChoice.Skip);
            Add("", "Keep both", ConflictChoice.KeepBoth);
            Add("", "Replace", ConflictChoice.Replace, !info.SourceIsFolder);
            // Explorer's "Choose the files to keep": every conflicting file in one list, keep left, right or both.
            var pending = KnownConflicts.Where(pair => !Decisions.ContainsKey(pair.Existing)).ToList();
            if (pending.Count > 1)
            {
                var choose = owner.PickerAction("\uE762", $"Choose files ({pending.Count:N0})…", () =>
                {
                    if (owner.ChooseConflictFiles(pending, Decisions, dialog!) && Decisions.TryGetValue(info.Existing, out var picked))
                    {
                        choice = picked;
                        dialog!.Close();
                    }
                });
                choose.Margin = new Thickness(8, 0, 0, 0);
                actions.Children.Insert(1, choose);
            }
            var content = new DockPanel();
            Put(content, PickerBand(actions, "FylrPickerFooterFill", new Thickness(0, 1, 0, 0), Box(16, 10)), Dock.Bottom);
            Put(content, body);
            dialog = owner.PickerWindow("Replace or skip", content, 600, 320, parent, resizable: false);
            dialog.SizeToContent = SizeToContent.Height;
            owner.PlayFeedback(FeedbackCue.Question);
            dialog.ShowDialog();
            return new ConflictAnswer(choice, all.IsChecked == true);
        }

        public ErrorChoice AskError(string path, string message)
        {
            var parent = Show();
            var body = new StackPanel { Margin = new Thickness(18, 14, 18, 14) };
            body.Children.Add(owner.ConfirmationText("Fylr couldn't finish “" + Path.GetFileName(path) + "”", message, "\uEA39", tone: DialogTone.Danger));
            var choice = ErrorChoice.Cancel;
            Window? dialog = null;
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            void Add(string glyph, string label, ErrorChoice result, bool cancel = false)
            {
                var button = owner.PickerAction(glyph, label, () => { choice = result; dialog!.Close(); });
                button.Margin = new Thickness(actions.Children.Count == 0 ? 0 : 8, 0, 0, 0);
                button.IsCancel = cancel;
                actions.Children.Add(button);
            }
            Add("", "Cancel", ErrorChoice.Cancel, true);
            Add("", "Skip", ErrorChoice.Skip);
            Add("", "Try again", ErrorChoice.Retry);
            var content = new DockPanel();
            Put(content, PickerBand(actions, "FylrPickerFooterFill", new Thickness(0, 1, 0, 0), Box(16, 10)), Dock.Bottom);
            Put(content, body);
            dialog = owner.PickerWindow("File operation problem", content, 500, 220, parent, resizable: false);
            dialog.SizeToContent = SizeToContent.Height;
            owner.PlayFeedback(FeedbackCue.Error);
            dialog.ShowDialog();
            return choice;
        }
    }

    // Side-by-side comparison for the conflict prompt: thumbnail or icon, size, modified and created dates, with the
    // newer and larger item marked, like the "Compare info" view of File Explorer's conflict dialog.
    FrameworkElement ConflictComparison(ConflictInfo info)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        static FileSystemInfo? Read(string path)
        {
            try
            {
                FileSystemInfo item = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
                return item.Exists ? item : null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
        }
        var source = Read(info.Source);
        var existing = Read(info.Existing);
        static long Size(FileSystemInfo? item) => item is FileInfo file ? file.Length : -1;
        At(grid, Side("Copy from", info.Source, source, existing), 0, 0);
        At(grid, Side("Already in the destination", info.Existing, existing, source), 0, 2);
        return grid;

        Border Side(string label, string path, FileSystemInfo? item, FileSystemInfo? other)
        {
            var stack = new StackPanel();
            stack.Children.Add(Text(label, 12, Faint, FontWeights.SemiBold));
            var picture = new Image { Width = 96, Height = 96, Stretch = Stretch.Uniform, Margin = new Thickness(0, 8, 0, 8), HorizontalAlignment = HorizontalAlignment.Left };
            stack.Children.Add(picture);
            _ = Task.Run(() => (ImageSource?)(Native.Thumbnail(path, 96) ?? Native.SystemIcon(path, 96)))
                .ContinueWith(task => { if (task.Status == TaskStatus.RanToCompletion) picture.Source = task.Result; },
                    TaskScheduler.FromCurrentSynchronizationContext());
            var name = Text(Path.GetFileName(path), 13, Ink, FontWeights.SemiBold);
            name.ToolTip = path;
            stack.Children.Add(name);
            var where = Text(Path.GetDirectoryName(path) ?? "", 12, Muted);
            where.ToolTip = path;
            stack.Children.Add(where);
            if (item != null)
            {
                var size = Size(item);
                if (size >= 0)
                    stack.Children.Add(Fact("Size", SizeText(size) + (Size(other) >= 0 && size > Size(other) ? "  · larger" : "")));
                stack.Children.Add(Fact("Modified", item.LastWriteTime.ToString("g") +
                    (other != null && item.LastWriteTime > other.LastWriteTime ? "  · newer" : "")));
                stack.Children.Add(Fact("Created", item.CreationTime.ToString("g")));
            }
            return Pill(stack, CardSurface, 9, new Thickness(12, 9, 12, 10), Edge);
        }

        static TextBlock Fact(string label, string value)
        {
            var text = Text(label + ": " + value, 12.5, value.Contains(" · ") ? Ink : Muted);
            text.Margin = new Thickness(0, 4, 0, 0);
            return text;
        }
    }

    // A list of every conflicting file: a check box for the copy coming in (left) and the one already there (right).
    // Left only replaces, right only skips, both keeps both (the new one gets a numbered name).
    bool ChooseConflictFiles(IReadOnlyList<(string Source, string Existing)> conflicts,
        System.Collections.Concurrent.ConcurrentDictionary<string, ConflictChoice> decisions, Window parent)
    {
        var rows = new List<(CheckBox Left, CheckBox Right, string Existing)>();
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        CheckBox Header(string label, int column)
        {
            var box = new CheckBox { Content = label, Foreground = Ink, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            At(grid, box, 0, column);
            return box;
        }
        var fromFolder = Path.GetDirectoryName(conflicts[0].Source) ?? "";
        var toFolder = Path.GetDirectoryName(conflicts[0].Existing) ?? "";
        var allLeft = Header("Files from " + (Path.GetFileName(fromFolder) is { Length: > 0 } a ? a : fromFolder), 0);
        var allRight = Header("Files already in " + (Path.GetFileName(toFolder) is { Length: > 0 } b ? b : toFolder), 2);
        var index = 1;
        foreach (var (source, existing) in conflicts)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var left = ConflictFileBox(source, existing);
            var right = ConflictFileBox(existing, source);
            At(grid, left, index, 0);
            At(grid, right, index, 2);
            rows.Add((left, right, existing));
            index++;
        }
        void Sync(CheckBox all, Func<(CheckBox Left, CheckBox Right, string Existing), CheckBox> pick) =>
            all.Click += (_, _) => { foreach (var row in rows) pick(row).IsChecked = all.IsChecked == true; };
        Sync(allLeft, row => row.Left);
        Sync(allRight, row => row.Right);
        var body = new StackPanel();
        var intro = Text($"Which files do you want to keep? If you select both versions, the copied file will have a number added to its name.", 12.5, Muted);
        intro.TextWrapping = TextWrapping.Wrap;
        intro.Margin = new Thickness(0, 0, 0, 12);
        body.Children.Add(intro);
        body.Children.Add(grid);
        var dialog = ActionDialog($"{conflicts.Count:N0} file conflicts", body, "Continue", "\uE73E", primaryIsDefault: true);
        dialog.Owner = parent;
        dialog.Width = Math.Min(760, SystemParameters.WorkArea.Width * .9);
        if (dialog.ShowDialog() != true) return false;
        foreach (var (left, right, existing) in rows)
            decisions[existing] = (left.IsChecked == true, right.IsChecked == true) switch
            {
                (true, true) => ConflictChoice.KeepBoth,
                (true, false) => ConflictChoice.Replace,
                _ => ConflictChoice.Skip
            };
        return true;
    }

    CheckBox ConflictFileBox(string path, string other)
    {
        var picture = new Image { Width = 40, Height = 40, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 8, 0) };
        _ = Task.Run(() => (ImageSource?)(Native.Thumbnail(path, 48) ?? Native.SystemIcon(path, 48)))
            .ContinueWith(task => { if (task.Status == TaskStatus.RanToCompletion) picture.Source = task.Result; }, TaskScheduler.FromCurrentSynchronizationContext());
        var facts = new StackPanel();
        var name = Text(Path.GetFileName(path), 12.5, Ink, FontWeights.SemiBold);
        facts.Children.Add(name);
        try
        {
            var info = new FileInfo(path);
            var otherInfo = new FileInfo(other);
            var newer = otherInfo.Exists && info.LastWriteTime > otherInfo.LastWriteTime;
            var larger = otherInfo.Exists && info.Length > otherInfo.Length;
            facts.Children.Add(Text(info.LastWriteTime.ToString("g") + (newer ? "  · newer" : ""), 11.5, newer ? Ink : Muted));
            facts.Children.Add(Text(SizeText(info.Length) + (larger ? "  · larger" : ""), 11.5, larger ? Ink : Muted));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        var content = Horizontal();
        Put(content, picture);
        Put(content, facts);
        var box = new CheckBox { Content = content, Foreground = Ink, Margin = new Thickness(0, 0, 0, 8), VerticalContentAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(box, Path.GetFileName(path));
        return box;
    }

    Border CardPill(UIElement content) => Pill(content, CardSurface, 9, new Thickness(12, 9, 12, 9), Edge);
}
