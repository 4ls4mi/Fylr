using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    FolderContentsPane? contentsPane;

    void ShowContentsListing(FileEntry entry)
    {
        if (contentsPane is { } existing && string.Equals(existing.Root, entry.Path, StringComparison.OrdinalIgnoreCase))
        {
            existing.UpdateOptions();
            return;
        }
        CloseContentsListing();
        if (previewBorder?.Child is ScrollViewer outer) outer.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        preview.VerticalContentAlignment = VerticalAlignment.Stretch;
        preview.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        contentsPane = new FolderContentsPane(this, entry);
        preview.Content = contentsPane;
        contentsPane.Start();
    }

    void RefreshContentsListing() => contentsPane?.Refresh();

    void CloseContentsListing()
    {
        if (contentsPane == null) return;
        contentsPane.Dispose();
        contentsPane = null;
        preview.Content = null;
        if (previewBorder?.Child is ScrollViewer outer) outer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
    }

    sealed class FolderContentsPane : DockPanel, IDisposable
    {
        sealed class ContentsList(FylrWindow window) : ListBox
        {
            protected override DependencyObject GetContainerForItemOverride()
            {
                var item = new ListBoxItem();
                window.ConfigureDrop(item, () => item.Tag is FileEntry { Folder: true } row ? row.Path : null);
                return item;
            }

            protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
            {
                base.PrepareContainerForItemOverride(element, item);
                var row = (ListBoxItem)element;
                var entry = (FileEntry)item;
                row.Tag = entry;
                var content = new DockPanel { Margin = new Thickness(4, 6, 4, 6) };
                var art = window.CompactEntryGraphic(entry, 19);
                art.Margin = new Thickness(1, 0, 8, 0);
                Put(content, art, Dock.Left);
                var size = Text(entry.Folder ? "…" : SizeText(entry.Bytes), 11, Muted);
                size.Margin = new Thickness(4, 0, 0, 0);
                size.VerticalAlignment = VerticalAlignment.Center;
                Put(content, size, Dock.Right);
                var name = Text(window.DisplayFileName(entry), 12, entry.Hidden ? HiddenItemForeground : Ink);
                name.ToolTip = entry.Name;
                name.TextTrimming = TextTrimming.CharacterEllipsis;
                name.VerticalAlignment = VerticalAlignment.Center;
                content.Children.Add(name);
                if (entry.Folder) window.BindFolderMetrics(content, entry, size);
                row.Content = content;
                AutomationProperties.SetName(row, window.DisplayFileName(entry));
                AutomationProperties.SetItemStatus(row, entry.Hidden ? "Hidden" : "");
            }

            protected override void ClearContainerForItemOverride(DependencyObject element, object item)
            {
                var row = (ListBoxItem)element;
                row.Tag = null;
                row.Content = null;
                base.ClearContainerForItemOverride(element, item);
            }
        }

        readonly FylrWindow window;
        internal string Root { get; }
        string directory;
        readonly ContentsList list;
        readonly TextBlock title, summary;
        readonly Button up, open, copy, delete, load;
        readonly DispatcherTimer refreshTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
        FileSystemWatcher? watcher;
        CancellationTokenSource? reading;
        string sort, tileStyle;
        bool? sortDescending;
        ExplorerFileVisibility visibility;
        bool autoLoad, loaded, disposed, showExtensions;
        Point? dragStart;
        string[] dragPaths = [];
        int watcherDispatchQueued;

        internal FolderContentsPane(FylrWindow window, FileEntry entry)
        {
            this.window = window;
            Root = directory = entry.Path;
            sort = window.prefs.Sort;
            sortDescending = window.prefs.SortDescending;
            tileStyle = window.prefs.TileStyle;
            visibility = window.CurrentFileVisibility;
            showExtensions = window.prefs.ShowFileNameExtensions;
            autoLoad = window.prefs.AutoPreviewLists;
            Background = Brushes.Transparent;
            var head = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
            Put(this, head, Dock.Top);
            head.Children.Add(Text("Contents", 14, Muted, FontWeights.SemiBold));
            var heading = new DockPanel { Margin = new Thickness(0, 5, 0, 6) };
            head.Children.Add(heading);
            up = IconButton("\uE74A", "Up within contents", Up);
            Put(heading, up, Dock.Right);
            title = Text(entry.Name, 17, Ink, FontWeights.SemiBold);
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            heading.Children.Add(title);
            var actions = new WrapPanel();
            head.Children.Add(actions);
            open = AddAction(actions, "\uE8A7", "Open selected item", OpenSelected);
            copy = AddAction(actions, "\uE8C8", "Copy selected items", () => window.Stage(Paths(), false));
            AddAction(actions, "\uE77F", "Paste into this folder", () => window.Paste(directory));
            delete = AddAction(actions, "\uE74D", "Move selected items to Recycle Bin", () => window.Remove(Paths(), true));
            summary = Text("", 11.5, Muted);
            summary.Margin = new Thickness(0, 6, 0, 1);
            summary.TextWrapping = TextWrapping.Wrap;
            head.Children.Add(summary);
            load = window.Capsule("\uE8B7", "Load contents", StartReading);
            load.HorizontalAlignment = HorizontalAlignment.Left;
            head.Children.Add(load);

            list = new ContentsList(window)
            {
                Background = Brushes.Transparent, Foreground = Ink, BorderThickness = new Thickness(0),
                SelectionMode = SelectionMode.Extended,
                ItemContainerStyle = (Style)window.FindResource("FylrWindowsLocationRow")
            };
            AutomationProperties.SetName(list, "Folder contents");
            VirtualizingPanel.SetIsVirtualizing(list, true);
            VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
            ScrollViewer.SetCanContentScroll(list, true);
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            list.SelectionChanged += (_, _) => UpdateActions();
            list.MouseDoubleClick += (_, e) =>
            {
                if (e.ChangedButton == MouseButton.Left && RowAt(e.OriginalSource) != null)
                {
                    e.Handled = true;
                    OpenSelected();
                }
            };
            list.PreviewMouseLeftButtonDown += (_, e) =>
            {
                var row = RowAt(e.OriginalSource);
                dragStart = row == null || e.ClickCount > 1 ? null : e.GetPosition(list);
                dragPaths = row == null ? [] : list.SelectedItems.Contains(row) ? Paths() : [row.Path];
            };
            list.PreviewMouseMove += StartDrag;
            list.PreviewMouseLeftButtonUp += (_, _) => { dragStart = null; dragPaths = []; };
            Children.Add(list);
            window.ConfigureDrop(this, () => directory);
            refreshTimer.Tick += (_, _) => { refreshTimer.Stop(); Refresh(); };
            UpdateActions();
        }

        static Button AddAction(Panel parent, string glyph, string label, Action action)
        {
            var button = IconButton(glyph, label, action);
            button.Margin = new Thickness(0, 0, 4, 0);
            parent.Children.Add(button);
            return button;
        }

        internal void Start()
        {
            DisplayDirectory();
            if (autoLoad) StartReading();
        }

        void DisplayDirectory()
        {
            title.Text = window.LabelFor(directory);
            title.ToolTip = directory;
            up.Visibility = string.Equals(Root, directory, StringComparison.OrdinalIgnoreCase) ? Visibility.Collapsed : Visibility.Visible;
            list.ItemsSource = null;
            summary.Text = "";
            load.Visibility = loaded ? Visibility.Collapsed : Visibility.Visible;
        }

        internal void UpdateOptions()
        {
            bool requestedAutoLoad = window.prefs.AutoPreviewLists;
            var listingChanged = sort != window.prefs.Sort || sortDescending != window.prefs.SortDescending ||
                visibility != window.CurrentFileVisibility || tileStyle != window.prefs.TileStyle || showExtensions != window.prefs.ShowFileNameExtensions;
            sort = window.prefs.Sort;
            sortDescending = window.prefs.SortDescending;
            tileStyle = window.prefs.TileStyle;
            visibility = window.CurrentFileVisibility;
            showExtensions = window.prefs.ShowFileNameExtensions;
            if (autoLoad != requestedAutoLoad)
            {
                autoLoad = requestedAutoLoad;
                if (autoLoad) StartReading();
                else
                {
                    StopReading();
                    loaded = false;
                    DisplayDirectory();
                }
            }
            else if (listingChanged) Refresh();
        }

        string[] Paths() => list.SelectedItems.OfType<FileEntry>().Select(r => r.Path).ToArray();

        FileEntry? RowAt(object source) => source is DependencyObject hit &&
            ItemsControl.ContainerFromElement(list, hit) is ListBoxItem { Tag: FileEntry row } ? row : null;

        void UpdateActions()
        {
            open.IsEnabled = list.SelectedItems.Count == 1;
            copy.IsEnabled = delete.IsEnabled = list.SelectedItems.Count > 0;
        }

        void OpenSelected()
        {
            if (list.SelectedItems.Count != 1 || list.SelectedItem is not FileEntry row) return;
            if (row.Folder) NavigateWithin(row.Path);
            else window.OpenPath(row.Path);
        }

        void Up()
        {
            if (!string.Equals(directory, Root, StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(directory) is { } parent)
                NavigateWithin(parent);
        }

        void NavigateWithin(string path)
        {
            StopReading();
            directory = path;
            DisplayDirectory();
            StartReading();
        }

        internal bool HandleKey(Key key, ModifierKeys modifiers)
        {
            if (modifiers == ModifierKeys.Alt && key == Key.Enter && list.IsKeyboardFocusWithin &&
                list.SelectedItem is FileEntry selected) return window.ShowItemProperties(selected.Path);
            if (modifiers.HasFlag(ModifierKeys.Alt)) return false;
            var ctrl = modifiers.HasFlag(ModifierKeys.Control);
            var shift = modifiers.HasFlag(ModifierKeys.Shift);
            if (ctrl && key is Key.C or Key.X or Key.Insert) window.Stage(Paths(), key == Key.X);
            else if (ctrl && key == Key.V || shift && key == Key.Insert) window.Paste(directory);
            else if (ctrl && key == Key.A) list.SelectAll();
            else if (ctrl && key == Key.Z) window.UndoOrRedo(redo: shift);
            else if (ctrl && key == Key.Y) window.UndoOrRedo(redo: true);
            else if (key == Key.Delete && modifiers is ModifierKeys.None or ModifierKeys.Shift) window.Remove(Paths(), !shift);
            else if (key == Key.D && modifiers == ModifierKeys.Control) window.Remove(Paths(), true);
            else if (!list.IsKeyboardFocusWithin) return false; // Keep keyboard activation of the focused action button.
            else if (key == Key.Enter) OpenSelected();
            else if (key == Key.Back) Up();
            else if (key == Key.Escape) list.UnselectAll();
            else return false;
            return true;
        }

        void StartDrag(object sender, MouseEventArgs args)
        {
            if (args.LeftButton != MouseButtonState.Pressed || dragStart is not { } start) return;
            var point = args.GetPosition(list);
            if (Math.Abs(point.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(point.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            dragStart = null;
            var paths = dragPaths;
            dragPaths = [];
            if (paths.Length != 0)
                DragDrop.DoDragDrop(list, new DataObject(DataFormats.FileDrop, paths), DragDropEffects.Copy | DragDropEffects.Link);
        }

        void StartReading()
        {
            loaded = true;
            load.Visibility = Visibility.Collapsed;
            Watch();
            Refresh();
        }

        internal void Refresh()
        {
            if (disposed || !loaded) return;
            reading?.Cancel();
            var cancellation = reading = new CancellationTokenSource();
            summary.Text = "Loading contents…";
            _ = ReadAsync(new ListingRequest(directory, sort, visibility, null, sortDescending), cancellation);
        }

        async Task ReadAsync(ListingRequest request, CancellationTokenSource cancellation)
        {
            var token = cancellation.Token;
            try
            {
                var result = await Task.Run(() => ReadListing(request, token), token);
                if (disposed || token.IsCancellationRequested || reading != cancellation) return;
                var selected = Paths().ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (list.IsKeyboardFocusWithin) list.Focus();
                list.ItemsSource = result.Entries;
                if (selected.Count > 0)
                    foreach (var row in result.Entries.Where(r => selected.Contains(r.Path))) list.SelectedItems.Add(row);
                summary.Text = result.Error ?? (result.Entries.Count == 1 ? "1 item" : $"{result.Entries.Count:N0} items");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally
            {
                if (reading == cancellation) reading = null;
                cancellation.Dispose();
            }
        }

        void Watch()
        {
            if (watcher != null) return;
            try
            {
                var observed = watcher = new FileSystemWatcher(directory)
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite | NotifyFilters.Attributes
                };
                FileSystemEventHandler changed = (_, _) => QueueWatchUpdate(observed);
                observed.Changed += changed;
                observed.Created += changed;
                observed.Deleted += changed;
                observed.Renamed += (_, _) => QueueWatchUpdate(observed);
                observed.Error += (_, _) => QueueWatchUpdate(observed);
                observed.EnableRaisingEvents = true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                watcher?.Dispose();
                watcher = null;
            }
        }

        void QueueWatchUpdate(FileSystemWatcher observed)
        {
            if (Dispatcher.HasShutdownStarted || Interlocked.Exchange(ref watcherDispatchQueued, 1) != 0) return;
            Dispatcher.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref watcherDispatchQueued, 0);
                if (disposed || watcher != observed) return;
                window.InvalidateFolderMetrics(directory);
                refreshTimer.Stop();
                refreshTimer.Start();
            }, DispatcherPriority.Background);
        }

        void StopReading()
        {
            reading?.Cancel();
            reading = null;
            watcher?.Dispose();
            watcher = null;
            refreshTimer.Stop();
        }

        public void Dispose()
        {
            disposed = true;
            StopReading();
        }
    }
}
