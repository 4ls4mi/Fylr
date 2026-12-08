using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    sealed record FileSelectionGesture(ScrollContentPresenter Viewport, ScrollViewer? ListScroll,
        Point Origin, double VerticalOffset, double HorizontalOffset, HashSet<string> StartingSelection,
        string? StartingAnchor, string? StartingFocus)
    {
        public bool Dragging { get; set; }
        public ModifierKeys Modifiers { get; set; }
    }

    const ModifierKeys SelectionModifiers = ModifierKeys.Control | ModifierKeys.Shift;
    readonly Canvas selectionOverlay = new() { ClipToBounds = true, IsHitTestVisible = false };
    readonly Border selectionRectangle = new()
    {
        BorderThickness = new Thickness(1),
        Visibility = Visibility.Collapsed
    };
    readonly DispatcherTimer selectionScrollTimer = new() { Interval = TimeSpan.FromMilliseconds(35) };
    FileSelectionGesture? fileSelectionGesture;
    string? focusedFile;
    string? fileKeyboardLocation;
    string fileNamePrefix = "";
    long fileNamePrefixAt;
    (string Location, string File)? pendingKeyboardReveal;
    HashSet<string>? keyboardRangeBase;
    bool deferItemSelection;
    ModifierKeys itemSelectionModifiers;

    FrameworkElement BuildBrowserSelectionSurface()
    {
        scroll.Background = Brushes.Transparent;
        scroll.Focusable = true;
        var layer = new Grid();
        layer.Children.Add(scroll);
        layer.Children.Add(selectionOverlay);
        selectionOverlay.Children.Add(selectionRectangle);
        // Ctrl + mouse wheel steps through the view sizes, as in File Explorer.
        scroll.PreviewMouseWheel += (_, e) =>
        {
            if (e.Delta == 0 || !Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
            var index = Array.IndexOf(Views, CurrentView);
            if (index < 0) return;
            var next = Math.Clamp(index + (e.Delta > 0 ? -1 : 1), 0, Views.Length - 1);
            if (next != index) SetBrowserView(Views[next]);
            e.Handled = true;
        };
        scroll.PreviewMouseLeftButtonDown += StartFileSelectionGesture;
        scroll.PreviewMouseDown += (_, _) => fileNamePrefix = "";
        scroll.PreviewTextInput += SelectFileByTyping;
        scroll.PreviewMouseMove += MoveFileSelectionGesture;
        scroll.PreviewMouseLeftButtonUp += FinishFileSelectionGesture;
        scroll.LostMouseCapture += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, fileSelectionGesture?.Viewport)) CancelFileSelectionGesture();
        };
        scroll.ScrollChanged += (_, _) =>
        {
            if (fileSelectionGesture is { Dragging: true } gesture)
                UpdateFileSelectionGesture(gesture, Mouse.GetPosition(gesture.Viewport), Keyboard.Modifiers);
        };
        selectionScrollTimer.Tick += ScrollFileSelectionGesture;
        PreviewKeyUp += (_, e) =>
        {
            if (e.Key is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl)
                keyboardRangeBase = null;
        };
        return layer;
    }

    static ScrollContentPresenter? FileViewport(ScrollViewer viewer) =>
        viewer.Template?.FindName("PART_ScrollContentPresenter", viewer) as ScrollContentPresenter;

    static DependencyObject? SelectionParent(DependencyObject? element) => element switch
    {
        Visual visual => VisualTreeHelper.GetParent(visual),
        FrameworkContentElement content => content.Parent,
        _ => null
    };

    void StartFileSelectionGesture(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 1 || drawnItems.Count == 0 || Location == Home ||
            FileViewport(scroll) is not { } viewport) return;

        var origin = e.GetPosition(viewport);
        var target = e.OriginalSource as DependencyObject;
        if (!new Rect(viewport.RenderSize).Contains(origin) || !IsFileSelectionStart(target, out var listScroll)) return;

        var modifiers = Keyboard.Modifiers & SelectionModifiers;
        var gesture = new FileSelectionGesture(viewport, listScroll, origin, scroll.VerticalOffset,
            listScroll?.HorizontalOffset ?? 0, new(selection, selection.Comparer), firstSelection, focusedFile);
        if (!viewport.CaptureMouse()) return;
        fileSelectionGesture = gesture;
        dragItem = null;
        Keyboard.Focus(scroll);
        keyboardRangeBase = null;
        if (modifiers == ModifierKeys.None) ClearFileSelection();
        e.Handled = true;
    }

    bool IsFileSelectionStart(DependencyObject? target, out ScrollViewer? listScroll)
    {
        listScroll = null;
        for (; target != null && target != scroll; target = SelectionParent(target))
        {
            if (target is ButtonBase or ScrollBar or TextBoxBase or Hyperlink ||
                target is Border { Tag: string path } && drawnItems.ContainsKey(path)) return false;
            if (target is ScrollViewer nested) listScroll = nested;
        }
        return target == scroll;
    }

    void MoveFileSelectionGesture(object sender, MouseEventArgs e)
    {
        if (fileSelectionGesture is not { } gesture) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            CancelFileSelectionGesture();
            return;
        }
        var end = e.GetPosition(gesture.Viewport);
        if (!gesture.Dragging)
        {
            if (Math.Abs(end.X - gesture.Origin.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(end.Y - gesture.Origin.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            gesture.Dragging = true;
            selectionRectangle.Background = ColoredWash(Violet, 46);
            selectionRectangle.BorderBrush = ColoredWash(Violet, 175);
            selectionRectangle.Visibility = Visibility.Visible;
            selectionScrollTimer.Start();
        }
        UpdateFileSelectionGesture(gesture, end, Keyboard.Modifiers);
        e.Handled = true;
    }

    void FinishFileSelectionGesture(object sender, MouseButtonEventArgs e)
    {
        if (fileSelectionGesture is not { } gesture) return;
        if (gesture.Dragging)
        {
            UpdateFileSelectionGesture(gesture, e.GetPosition(gesture.Viewport), Keyboard.Modifiers);
            firstSelection = drawnItems.Keys.FirstOrDefault(selection.Contains);
            focusedFile = drawnItems.Keys.LastOrDefault(selection.Contains);
        }
        CancelFileSelectionGesture();
        e.Handled = true;
    }

    void CancelFileSelectionGesture(bool restoreSelection = false)
    {
        if (fileSelectionGesture is not { } gesture) return;
        fileSelectionGesture = null;
        selectionScrollTimer.Stop();
        selectionRectangle.Visibility = Visibility.Collapsed;
        if (gesture.Viewport.IsMouseCaptured) gesture.Viewport.ReleaseMouseCapture();
        if (!restoreSelection) return;
        firstSelection = gesture.StartingAnchor;
        focusedFile = gesture.StartingFocus;
        ReplaceFileSelection(gesture.StartingSelection);
    }

    void ScrollFileSelectionGesture(object? sender, EventArgs args)
    {
        if (fileSelectionGesture is not { } gesture) return;
        if (Mouse.LeftButton != MouseButtonState.Pressed)
        {
            CancelFileSelectionGesture();
            return;
        }
        var point = Mouse.GetPosition(gesture.Viewport);
        var top = AutoScrollOffset(scroll.VerticalOffset, scroll.ScrollableHeight, point.Y, gesture.Viewport.ActualHeight);
        if (top != scroll.VerticalOffset) scroll.ScrollToVerticalOffset(top);
        if (gesture.ListScroll is { } list && FileViewport(list) is { } listViewport)
        {
            var localX = Mouse.GetPosition(listViewport).X;
            var left = AutoScrollOffset(list.HorizontalOffset, list.ScrollableWidth, localX, listViewport.ActualWidth);
            if (left != list.HorizontalOffset) list.ScrollToHorizontalOffset(left);
        }
        if ((Keyboard.Modifiers & SelectionModifiers) != gesture.Modifiers)
            UpdateFileSelectionGesture(gesture, point, Keyboard.Modifiers);
    }

    static double AutoScrollOffset(double offset, double extent, double position, double size)
    {
        const double edge = 24;
        var direction = position < edge ? position - edge : position > size - edge ? position - (size - edge) : 0;
        return Math.Clamp(offset + Math.Clamp(direction * .55, -58, 58), 0, extent);
    }

    void UpdateFileSelectionGesture(FileSelectionGesture gesture, Point end, ModifierKeys modifiers)
    {
        var viewport = gesture.Viewport;
        var origin = new Point(gesture.Origin.X - ((gesture.ListScroll?.HorizontalOffset ?? 0) - gesture.HorizontalOffset),
            gesture.Origin.Y - (scroll.VerticalOffset - gesture.VerticalOffset));
        Point ClampToViewport(Point point) =>
            new(Math.Clamp(point.X, 0, viewport.ActualWidth), Math.Clamp(point.Y, 0, viewport.ActualHeight));
        end = ClampToViewport(end);

        var bounds = new Rect(origin, end);
        var marker = new Rect(viewport.TranslatePoint(ClampToViewport(origin), selectionOverlay),
            viewport.TranslatePoint(end, selectionOverlay));
        Canvas.SetLeft(selectionRectangle, marker.Left);
        Canvas.SetTop(selectionRectangle, marker.Top);
        selectionRectangle.Width = Math.Max(1, marker.Width);
        selectionRectangle.Height = Math.Max(1, marker.Height);

        gesture.Modifiers = modifiers & SelectionModifiers;
        var hit = new HashSet<string>(selection.Comparer);
        foreach (var (path, tile) in drawnItems)
        {
            if (!viewport.IsAncestorOf(tile) || !tile.IsVisible) continue;
            var itemBounds = tile.TransformToAncestor(viewport).TransformBounds(new Rect(tile.RenderSize));
            for (var parent = SelectionParent(tile); parent != null && parent != viewport; parent = SelectionParent(parent))
            {
                if (parent is not ScrollContentPresenter { TemplatedParent: ScrollViewer owner } nested || owner == gesture.ListScroll)
                    continue;
                var visible = nested.TransformToAncestor(viewport).TransformBounds(new Rect(nested.RenderSize));
                itemBounds.Intersect(new Rect(visible.X, itemBounds.Y, visible.Width, itemBounds.Height));
                if (itemBounds.IsEmpty) break;
            }
            if (bounds.IntersectsWith(itemBounds)) hit.Add(path);
        }
        if (gesture.Modifiers.HasFlag(ModifierKeys.Control)) hit.SymmetricExceptWith(gesture.StartingSelection);
        else if (gesture.Modifiers.HasFlag(ModifierKeys.Shift)) hit.UnionWith(gesture.StartingSelection);
        ReplaceFileSelection(hit);
    }

    // Items to select once their folder has been listed: what a copy or paste just created, a renamed item,
    // or the file named by "Open file location". Expires so a missing item cannot linger.
    (string Folder, HashSet<string> Paths, DateTime Expires)? pendingReveal;

    void Reveal(IEnumerable<string> paths, string? folder = null)
    {
        var wanted = paths.Select(path => Path.TrimEndingDirectorySeparator(path)).ToList();
        if (wanted.Count == 0) return;
        folder ??= Path.GetDirectoryName(wanted[0]);
        if (folder == null) return;
        pendingReveal = (Path.TrimEndingDirectorySeparator(folder), new HashSet<string>(wanted, StringComparer.OrdinalIgnoreCase),
            DateTime.UtcNow.AddSeconds(15));
        ApplyPendingReveal();
    }

    void ApplyPendingReveal()
    {
        if (pendingReveal is not { } pending) return;
        if (DateTime.UtcNow > pending.Expires ||
            !string.Equals(pending.Folder, Path.TrimEndingDirectorySeparator(Location), StringComparison.OrdinalIgnoreCase))
        {
            // Another folder is showing; keep waiting only until the request expires.
            if (DateTime.UtcNow > pending.Expires) pendingReveal = null;
            return;
        }
        if (visible.Count == 0) return;
        var found = visible.Select((entry, index) => (entry.Path, index)).Where(item => pending.Paths.Contains(item.Path)).ToList();
        if (found.Count == 0) return;
        var last = found.Max(item => item.index);
        if (last >= shown)
        {
            // The item is on a page that is not drawn yet.
            shown = (last / PageSize + 1) * PageSize;
            RenderContent(true);
            return;
        }
        var entry = visible[found.Min(item => item.index)];
        var first = entry.Path;
        if (!drawnItems.TryGetValue(first, out var tile))
        {
            if (CurrentItemGroup(entry) is { } group && collapsedGroups.Remove(Location + "\0" + group)) RenderContent(keepCount: true);
            return;
        }
        pendingReveal = null;
        ReplaceFileSelection(new HashSet<string>(found.Select(item => item.Path), selection.Comparer));
        firstSelection = first;
        focusedFile = first;
        Dispatcher.BeginInvoke(() =>
        {
            tile.BringIntoView();
            if (Keyboard.FocusedElement is not TextBox && IsActive) Keyboard.Focus(tile);
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    // "Open file location": show the folder that holds the item, with the item selected.
    void OpenFileLocation(string path)
    {
        var folder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path));
        if (folder == null || !Directory.Exists(folder)) { Notify("That location is not available."); return; }
        if (standaloneTaskManager && browserSession is { } session)
        {
            session.Open(new BrowserActivation(folder, null, false) { Select = path });
            return;
        }
        Navigate(folder);
        Reveal([path], folder);
    }

    void ResetFileKeyboardFocus()
    {
        if (fileKeyboardLocation == Location) return;
        fileKeyboardLocation = Location;
        focusedFile = null;
        keyboardRangeBase = null;
        fileNamePrefix = "";
        pendingKeyboardReveal = null;
    }

    void ClearFileSelection()
    {
        firstSelection = null;
        focusedFile = null;
        keyboardRangeBase = null;
        if (selection.Count == 0) return;
        selection.Clear();
        RefreshSelection();
    }

    void ReplaceFileSelection(HashSet<string> paths)
    {
        if (selection.SetEquals(paths)) return;
        selection.Clear();
        selection.UnionWith(paths);
        RefreshSelection();
    }

    void SelectItem(string path, ModifierKeys modifiers)
    {
        PlayFeedback(FeedbackCue.Selection);
        keyboardRangeBase = null;
        SelectFileWithModifiers(path, modifiers);
    }

    void SelectFileWithModifiers(string path, ModifierKeys modifiers)
    {
        bool extend = modifiers.HasFlag(ModifierKeys.Shift), add = modifiers.HasFlag(ModifierKeys.Control);
        if (extend)
        {
            var paths = drawnItems.Keys.ToList();
            var start = paths.FindIndex(item => selection.Comparer.Equals(item, firstSelection));
            var end = paths.FindIndex(item => selection.Comparer.Equals(item, path));
            if (start >= 0 && end >= 0)
            {
                var range = paths.Skip(Math.Min(start, end)).Take(Math.Abs(start - end) + 1);
                var combined = new HashSet<string>(range, selection.Comparer);
                if (add) combined.UnionWith(keyboardRangeBase ?? selection);
                ReplaceFileSelection(combined);
                return;
            }
        }
        if (!add) selection.Clear();
        if (!selection.Add(path)) selection.Remove(path);
        firstSelection = path;
        RefreshSelection();
    }

    void SelectAllFiles()
    {
        keyboardRangeBase = null;
        var paths = Location is Home or ThisPc or Settings or Network || WindowsLocationPath(Location) != null
            ? drawnItems.Keys.AsEnumerable()
            : visible.Select(entry => entry.Path);
        ReplaceFileSelection(new(paths, selection.Comparer));
        firstSelection = focusedFile ?? drawnItems.Keys.FirstOrDefault();
    }

    // Selects everything that is not selected and clears what was, as Explorer's Invert selection does.
    // The empty-space menu clears the selection as it opens, so the previous one is remembered.
    void InvertFileSelection()
    {
        keyboardRangeBase = null;
        var paths = Location is Home or ThisPc or Settings or Network || WindowsLocationPath(Location) != null
            ? drawnItems.Keys.AsEnumerable()
            : visible.Select(entry => entry.Path);
        ReplaceFileSelection(new(paths.Where(path => !selectionBeforeMenu.Contains(path)), selection.Comparer));
        firstSelection = focusedFile ?? drawnItems.Keys.FirstOrDefault(selection.Contains);
    }

    HashSet<string> selectionBeforeMenu = new(StringComparer.OrdinalIgnoreCase);

    static string? LetterForKey(Key key, ModifierKeys modifiers)
    {
        if ((modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0) return null;
        if (key is >= Key.A and <= Key.Z) return ((char)('A' + (key - Key.A))).ToString();
        if (key is >= Key.D0 and <= Key.D9) return ((char)('0' + (key - Key.D0))).ToString();
        return null;
    }

    void SelectFileByTyping(object sender, TextCompositionEventArgs args)
    {
        if (Location is Home or Settings or Network || Keyboard.FocusedElement is TextBoxBase or ButtonBase ||
            Keyboard.Modifiers.HasFlag(ModifierKeys.Windows) || string.IsNullOrWhiteSpace(args.Text) ||
            args.Text.Any(char.IsControl) || visible.Count == 0) return;

        const StringComparison comparison = StringComparison.CurrentCultureIgnoreCase;
        var now = Environment.TickCount64;
        var extend = fileNamePrefix.Length != 0 && now - fileNamePrefixAt <= 850 &&
            !string.Equals(fileNamePrefix, args.Text, comparison);
        fileNamePrefix = extend ? fileNamePrefix + args.Text : args.Text;
        fileNamePrefixAt = now;
        var current = visible.FindIndex(entry => selection.Comparer.Equals(entry.Path, focusedFile));
        var match = FindMatch(fileNamePrefix, current + (extend ? 0 : 1));
        if (match < 0 && extend)
        {
            fileNamePrefix = args.Text;
            match = FindMatch(fileNamePrefix, current + 1);
        }
        if (match >= 0)
        {
            var entry = visible[match];
            if (CurrentItemGroup(entry) is { } group && collapsedGroups.Remove(Location + "\0" + group)) RenderContent(keepCount: true);
            if (!drawnItems.TryGetValue(entry.Path, out var tile)) Reveal([entry.Path], Location);
            else
            {
                SelectItem(entry.Path, ModifierKeys.None);
                focusedFile = entry.Path;
                Keyboard.Focus(tile);
                tile.BringIntoView();
            }
        }
        args.Handled = true;

        int FindMatch(string prefix, int start)
        {
            start = Math.Max(0, start);
            for (var offset = 0; offset < visible.Count; offset++)
            {
                var index = (start + offset) % visible.Count;
                if (DisplayFileName(visible[index]).StartsWith(prefix, comparison)) return index;
            }
            return -1;
        }
    }

    bool HandleFileSelectionKey(Key key, ModifierKeys modifiers)
    {
        if (key == Key.Escape && fileSelectionGesture != null)
        {
            CancelFileSelectionGesture(true);
            return true;
        }
        var focused = Keyboard.FocusedElement;
        if (modifiers.HasFlag(ModifierKeys.Alt) || drawnItems.Count == 0 ||
            !(scroll.IsKeyboardFocusWithin || focused == null || focused == this)) return false;
        var current = focusedFile != null && drawnItems.ContainsKey(focusedFile)
            ? focusedFile : drawnItems.Keys.FirstOrDefault(selection.Contains);
        if (key == Key.Space && modifiers.HasFlag(ModifierKeys.Control) && current != null)
        {
            SelectItem(current, ModifierKeys.Control);
            return true;
        }
        if (key is not (Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown)) return false;
        if (key is Key.Home or Key.End && MoveToListingEdge(key == Key.End, modifiers, current)) return true;
        var next = FindNextFile(current, key);
        if (next == null && (key is Key.Down or Key.PageDown or Key.Right) && Location != Tags &&
            CurrentExplorerView.Group == NoExplorerGroup && shown < visible.Count &&
            current != null && selection.Comparer.Equals(current, drawnItems.Keys.LastOrDefault()))
            return MoveToFileIndex(visible, shown, modifiers, current);
        if (next == null || !drawnItems.TryGetValue(next, out var tile)) return current != null;
        var extend = modifiers.HasFlag(ModifierKeys.Shift);
        var add = modifiers.HasFlag(ModifierKeys.Control);
        if (extend)
        {
            firstSelection ??= current ?? next;
            if (add) keyboardRangeBase ??= new(selection, selection.Comparer);
        }
        else keyboardRangeBase = null;
        if (!add || extend) SelectFileWithModifiers(next, modifiers);
        Keyboard.Focus(tile);
        tile.BringIntoView();
        return true;
    }

    bool MoveToListingEdge(bool end, ModifierKeys modifiers, string? current)
    {
        if (visible.Count == 0) return false;
        IReadOnlyList<FileEntry> order = visible;
        if (Location == Tags || CurrentExplorerView.Group != NoExplorerGroup)
        {
            order = GroupExplorerItems(visible).Where(group => !collapsedGroups.Contains(Location + "\0" + group.Key)).SelectMany(group => group).ToArray();
        }
        return order.Count > 0 && MoveToFileIndex(order, end ? order.Count - 1 : 0, modifiers, current);
    }

    bool MoveToFileIndex(IReadOnlyList<FileEntry> ordered, int index, ModifierKeys modifiers, string? current)
    {
        var target = ordered[index].Path;
        var extend = modifiers.HasFlag(ModifierKeys.Shift);
        var add = modifiers.HasFlag(ModifierKeys.Control);
        if (extend)
        {
            firstSelection ??= current ?? target;
            int anchor = 0;
            while (anchor < ordered.Count && !selection.Comparer.Equals(ordered[anchor].Path, firstSelection)) anchor++;
            if (anchor == ordered.Count) anchor = index;
            var range = new HashSet<string>(ordered.Skip(Math.Min(index, anchor)).Take(Math.Abs(index - anchor) + 1)
                .Select(entry => entry.Path), selection.Comparer);
            if (add)
            {
                keyboardRangeBase ??= new(selection, selection.Comparer);
                range.UnionWith(keyboardRangeBase);
            }
            ReplaceFileSelection(range);
        }
        else
        {
            keyboardRangeBase = null;
            if (!add)
            {
                firstSelection = target;
                ReplaceFileSelection(new HashSet<string>([target], selection.Comparer));
            }
        }
        focusedFile = target;
        pendingKeyboardReveal = (Location, target);
        var underlyingIndex = visible.FindIndex(entry => selection.Comparer.Equals(entry.Path, target));
        if (underlyingIndex >= shown)
        {
            shown = (underlyingIndex / PageSize + 1) * PageSize;
            RenderContent(keepCount: true);
        }
        else ApplyPendingKeyboardReveal();
        return true;
    }

    void ApplyPendingKeyboardReveal()
    {
        if (pendingKeyboardReveal is not { } request || request.Location != Location ||
            !drawnItems.TryGetValue(request.File, out var tile)) return;
        pendingKeyboardReveal = null;
        Dispatcher.BeginInvoke(() =>
        {
            if (focusedFile != request.File || !tile.IsVisible || Keyboard.FocusedElement is TextBoxBase) return;
            tile.BringIntoView();
            if (BrowserOwner.IsActive) Keyboard.Focus(tile);
        }, DispatcherPriority.Loaded);
    }

    string? FindNextFile(string? current, Key key)
    {
        if (key == Key.Home || current == null && key is Key.Right or Key.Down or Key.PageDown)
            return drawnItems.Keys.FirstOrDefault();
        if (key == Key.End || current == null) return drawnItems.Keys.LastOrDefault();
        if (FileViewport(scroll) is not { } viewport || !viewport.IsAncestorOf(drawnItems[current])) return null;

        Rect TileBounds(Border tile) => tile.TransformToAncestor(viewport).TransformBounds(new Rect(tile.RenderSize));
        var bounds = TileBounds(drawnItems[current]);
        var horizontal = key is Key.Left or Key.Right;
        var advancing = key is Key.Right or Key.Down or Key.PageDown;
        var span = key is Key.PageDown or Key.PageUp ? Math.Max(0, viewport.ActualHeight - bounds.Height) : 0;
        var candidates = drawnItems.Where(item => item.Key != current && viewport.IsAncestorOf(item.Value)).Select(item =>
        {
            var target = TileBounds(item.Value);
            var deltaX = (target.Left + target.Right - bounds.Left - bounds.Right) / 2;
            var deltaY = (target.Top + target.Bottom - bounds.Top - bounds.Bottom) / 2;
            var aligns = horizontal ? target.Bottom > bounds.Top + 1 && target.Top < bounds.Bottom - 1
                : target.Right > bounds.Left + 1 && target.Left < bounds.Right - 1;
            return (item.Key, forward: (horizontal ? deltaX : deltaY) * (advancing ? 1 : -1),
                sideways: Math.Abs(horizontal ? deltaY : deltaX), aligns);
        }).Where(candidate => candidate.forward > .5 && (!horizontal || candidate.aligns));
        return candidates.OrderByDescending(candidate => candidate.aligns)
            .ThenBy(candidate => Math.Abs(candidate.forward - span))
            .ThenBy(candidate => candidate.sideways)
            .Select(candidate => candidate.Key).FirstOrDefault();
    }
}
