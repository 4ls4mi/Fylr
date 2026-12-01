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
        return RunOperation(verb + " " + ItemCount(requests.Count), verb == "Moving" ? "" : "", "From " + from + " to " + to, true,
            host => FileTransferEngine.Transfer(host, requests, destination, kind));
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

    static string ItemCount(int count) => count == 1 ? "1 item" : count + " items";

    static string FolderLabel(string path)
    {
        var folder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) ?? path;
        return Path.GetFileName(folder) is { Length: > 0 } leaf ? leaf : folder;
    }

    async Task<T> RunOperation<T>(string title, string glyph, string detail, bool determinate, Func<TransferHost, T> work)
    {
        var host = new TransferHost { Determinate = determinate };
        var view = new TransferView(this, host, title, glyph, detail);
        host.Conflict = info => Dispatcher.Invoke(() => view.AskConflict(info));
        host.Failure = (path, message) => Dispatcher.Invoke(() => view.AskError(path, message));
        view.Start();
        try { return await Task.Run(() => work(host)); }
        finally { view.Finish(); }
    }

    sealed class TransferView
    {
        readonly FylrWindow owner;
        readonly TransferHost host;
        readonly string title, glyph, detail;
        readonly DispatcherTimer timer;
        readonly Stopwatch clock = Stopwatch.StartNew();
        Window? window;
        TextBlock? heading, percent, current, speed, remaining, status;
        ProgressBar? bar;
        Button? pause;
        bool finished;
        long lastBytes;
        long lastTicks;
        double rate;
        double sweep;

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
            if (window != null)
            {
                var closing = window;
                window = null;
                closing.Close();
            }
        }

        // The window only opens once a job is slow enough to be worth showing.
        void Tick()
        {
            if (finished) return;
            if (window == null && clock.ElapsedMilliseconds > 350) Show();
            if (window == null) return;
            var now = clock.ElapsedMilliseconds;
            var done = Interlocked_Read(ref host.DoneBytes);
            var total = host.TotalBytes;
            var items = host.DoneItems;
            double fraction;
            if (!host.Determinate || (total <= 0 && host.TotalItems <= 0))
            {
                sweep = (sweep + 4) % 100;
                bar!.Value = sweep;
                percent!.Text = host.Status;
                fraction = 0;
            }
            else
            {
                fraction = total > 0 ? Math.Min(1.0, (double)done / total) : Math.Min(1.0, (double)items / Math.Max(1, host.TotalItems));
                bar!.Value = fraction * 100;
                percent!.Text = $"{(int)(fraction * 100)}% complete";
            }
            if (now - lastTicks >= 500)
            {
                var seconds = (now - lastTicks) / 1000.0;
                var instant = (done - lastBytes) / Math.Max(seconds, .001);
                rate = rate <= 0 ? instant : rate * .6 + instant * .4;
                lastBytes = done; lastTicks = now;
                speed!.Text = total > 0 && host.Determinate ? SizeText((long)Math.Max(rate, 0)) + "/s" : "";
                if (total > 0 && rate > 1) remaining!.Text = "About " + Duration((total - done) / rate) + " left";
                else if (host.Determinate && total > 0) remaining!.Text = "Calculating time left…";
                else remaining!.Text = host.TotalItems > 0 ? $"{Math.Max(0, host.TotalItems - items)} items left" : "";
            }
            current!.Text = host.Current.Length > 0 ? host.Current : host.Status;
            heading!.Text = host.Paused ? title + " (paused)" : title;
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
            if (window != null) return window;
            heading = Text(title, 17, Ink, FontWeights.SemiBold);
            heading.TextTrimming = TextTrimming.CharacterEllipsis;
            var sub = Text(detail, 12.5, Muted);
            sub.Margin = new Thickness(0, 4, 0, 0);
            sub.TextTrimming = TextTrimming.CharacterEllipsis;
            percent = Text("0% complete", 13, Ink, FontWeights.SemiBold);
            percent.Margin = new Thickness(0, 16, 0, 6);
            bar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 9, Style = (Style)owner.FindResource("FylrUpdateProgress") };
            current = Text("", 12.5, Muted);
            current.Margin = new Thickness(0, 10, 0, 0);
            current.TextTrimming = TextTrimming.CharacterEllipsis;
            var facts = new Grid { Margin = new Thickness(0, 4, 0, 0) };
            facts.ColumnDefinitions.Add(new ColumnDefinition());
            facts.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            speed = Text("", 12.5, Muted);
            remaining = Text("", 12.5, Muted);
            remaining.HorizontalAlignment = HorizontalAlignment.Right;
            At(facts, speed, 0, 0);
            At(facts, remaining, 0, 1);
            status = Text("", 12, Faint);

            var body = new StackPanel { Margin = new Thickness(18, 14, 18, 16) };
            body.Children.Add(heading);
            body.Children.Add(sub);
            body.Children.Add(percent);
            body.Children.Add(bar);
            body.Children.Add(current);
            body.Children.Add(facts);

            var content = new DockPanel();
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            pause = owner.PickerAction("", "Pause", TogglePause);
            pause.Margin = new Thickness(0, 0, 8, 0);
            var cancel = owner.PickerAction("", "Cancel", () => host.Cancel());
            cancel.IsCancel = true;
            actions.Children.Add(pause);
            actions.Children.Add(cancel);
            Put(content, PickerBand(actions, "FylrPickerFooterFill", new Thickness(0, 1, 0, 0), Box(16, 10)), Dock.Bottom);
            Put(content, body);
            var dialog = owner.PickerWindow(title, content, 500, 250, owner, resizable: false);
            dialog.SizeToContent = SizeToContent.Height;
            dialog.Closing += (_, args) =>
            {
                if (finished) return;
                host.Cancel();
                args.Cancel = true;
            };
            window = dialog;
            dialog.Show();
            return dialog;
        }

        void TogglePause()
        {
            if (host.Paused) host.Resume(); else host.Pause();
            if (pause != null) pause.Content = Inline(host.Paused ? "" : "", host.Paused ? "Resume" : "Pause", Ink, 12);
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
            body.Children.Add(Text(info.SourceIsFolder ? "A file with this folder's name already exists" : "This destination already has a file named", 15, Ink, FontWeights.SemiBold));
            var file = Text(name, 15, Ink, FontWeights.SemiBold);
            file.Margin = new Thickness(0, 2, 0, 12);
            body.Children.Add(file);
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
            body.Children.Add(Card("Copy from", info.Source, info.SourceIsFolder));
            body.Children.Add(Card("Already in the destination", info.Existing, false));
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
            Add("", "Skip", ConflictChoice.Skip);
            Add("", "Keep both", ConflictChoice.KeepBoth);
            Add("", "Replace", ConflictChoice.Replace, !info.SourceIsFolder);
            var content = new DockPanel();
            Put(content, PickerBand(actions, "FylrPickerFooterFill", new Thickness(0, 1, 0, 0), Box(16, 10)), Dock.Bottom);
            Put(content, body);
            dialog = owner.PickerWindow("Replace or skip", content, 520, 320, parent, resizable: false);
            dialog.SizeToContent = SizeToContent.Height;
            owner.PlayFeedback(FeedbackCue.Question);
            dialog.ShowDialog();
            return new ConflictAnswer(choice, all.IsChecked == true);
        }

        public ErrorChoice AskError(string path, string message)
        {
            var parent = Show();
            var body = new StackPanel { Margin = new Thickness(18, 14, 18, 14) };
            body.Children.Add(Text("Fylr couldn't finish “" + Path.GetFileName(path) + "”", 15, Ink, FontWeights.SemiBold));
            var reason = Text(message, 13, Muted);
            reason.TextWrapping = TextWrapping.Wrap;
            reason.Margin = new Thickness(0, 6, 0, 0);
            body.Children.Add(reason);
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

    Border CardPill(UIElement content) => Pill(content, CardSurface, 9, new Thickness(12, 9, 12, 9), Edge);
}
