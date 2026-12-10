using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Fylr;
sealed class SplitPaneState
{
    public string? Location { get; set; }
    public string? View { get; set; }
    public string Direction { get; set; } = "Horizontal";
    public double Ratio { get; set; } = .5;
    public SplitPaneState? First { get; set; }
    public SplitPaneState? Second { get; set; }
}
sealed partial class FylrWindow
{
    readonly Grid splitWorkspaceHost = new();
    FylrWindow? splitOwner;
    string? splitView;
    SplitNode? splitTree;
    TextBox? splitPath;
    Border? splitFocusScope;
    bool restoringSplits;
    FylrWindow? activeSplitBrowser;
    FylrWindow ActiveSplitBrowser => activeSplitBrowser ?? this;
    // While a picker is open, every dialog it spawns (delete confirmation, rename, properties, shell menus) must belong to the
    // picker. A picker-only window is never shown, and WPF throws when a dialog is owned by a window that was never shown.
    Window BrowserOwner => openPicker is { IsActive: true } picker ? picker : splitOwner ?? this;
    Window? openPicker;

    // The owner a new dialog can safely use, or null when the candidate has never been shown.
    static Window? ShownOwner(Window? candidate) =>
        candidate is { IsVisible: true } && new System.Windows.Interop.WindowInteropHelper(candidate).Handle != IntPtr.Zero ? candidate : null;
    sealed class SplitNode
    {
        internal FylrWindow? Browser;
        internal FrameworkElement? View;
        internal Orientation Direction;
        internal double Ratio = .5;
        internal SplitNode? First, Second;
    }
    static IEnumerable<SplitNode> SplitLeaves(SplitNode tree)
    {
        if (tree.Browser != null) { yield return tree; yield break; }
        if (tree.First != null) foreach (var node in SplitLeaves(tree.First)) yield return node;
        if (tree.Second != null) foreach (var node in SplitLeaves(tree.Second)) yield return node;
    }
    Button BuildSplitButton()
    {
        var button = Capsule("\uE8A4", "Split", () => { });
        var owner = splitOwner ?? this;
        var restore = MenuAction("Restore saved split panes", owner.RestoreSplitWorkspace);
        var collapse = MenuAction("Return to one pane", owner.ClearSplits);
        SetDropdown(button, new[] {
            MenuAction("Split side by side", () => owner.AddSplit(this, Orientation.Horizontal)),
            MenuAction("Split above and below", () => owner.AddSplit(this, Orientation.Vertical)),
            restore,
            MenuAction("Close this pane", () => owner.CloseSplit(this)),
            MenuAction("Move this pane to a new window", () => owner.MoveSplitToWindow(this)),
            collapse
        });
        button.ContextMenu.Opened += (_, _) =>
        {
            collapse.IsEnabled = owner.splitTree != null;
            restore.IsEnabled = !collapse.IsEnabled && owner.prefs.SplitWorkspace is { First: not null, Second: not null };
        };
        return button;
    }
    SplitNode CreateEmbeddedPane(string location, string? view = null)
    {
        var pane = new FylrWindow(visualTest ? "split-preview" : null, true, browserSession, false) { splitOwner = this, splitView = view ?? CurrentView };
        pane.BuildFrame();
        pane.InitializeViewportWork();
        pane.InitializeBrowserScrollTracking();
        pane.queryTimer.Tick += (_, _) => { pane.queryTimer.Stop(); pane.ChangeQuery(); };
        pane.search.TextChanged += (_, _) => { pane.queryTimer.Stop(); pane.queryTimer.Start(); };
        // Retain the complete independent browser controller, but give it a compact pane header.
        foreach (UIElement child in pane.workspace.Children)
            if (Grid.GetRow(child) != 2 || Grid.GetColumn(child) == 0) child.Visibility = Visibility.Collapsed;
        pane.workspace.RowDefinitions[0].Height = new GridLength(0);
        pane.workspace.RowDefinitions[1].Height = new GridLength(0);
        pane.workspace.RowDefinitions[3].Height = new GridLength(0);
        var side = pane.workspace.ColumnDefinitions[0]; side.MinWidth = 0; side.MaxWidth = 0; side.Width = new GridLength(0);
        pane.tabs[0].Location = location;
        pane.RenderAll();
        pane.Content = null;
        return new SplitNode { Browser = pane, View = pane.root };
    }
    void AddSplit(FylrWindow target, Orientation direction)
    {
        splitView ??= CurrentView;
        splitTree ??= new SplitNode { Browser = this, View = main };
        if (SplitLeaves(splitTree).Count() >= 10) { Notify("You can open up to 10 split panes."); return; }
        var leaf = SplitLeaves(splitTree).FirstOrDefault(node => node.Browser == target);
        if (leaf == null) return;
        var other = CreateEmbeddedPane(target.Location, target.CurrentView);
        var branch = new SplitNode { First = leaf, Second = other, Direction = direction };
        splitTree = ReplaceSplit(splitTree, leaf, branch);
        DrawSplits(); SaveSplitWorkspace(); PlayFeedback(FeedbackCue.Split);
    }
    static SplitNode ReplaceSplit(SplitNode node, SplitNode target, SplitNode replacement)
    {
        if (node == target) return replacement;
        if (node.First != null) node.First = ReplaceSplit(node.First, target, replacement);
        if (node.Second != null) node.Second = ReplaceSplit(node.Second, target, replacement);
        return node;
    }
    void DrawSplits()
    {
        if (splitTree == null) return;
        foreach (var node in SplitLeaves(splitTree))
        {
            if (node.View?.Parent is Panel parent) parent.Children.Remove(node.View);
            else if (node.View?.Parent is Decorator decorator) decorator.Child = null;
        }
        splitWorkspaceHost.Children.Clear();
        splitWorkspaceHost.Children.Add(DrawSplitNode(splitTree));
    }
    FrameworkElement DrawSplitNode(SplitNode node)
    {
        if (node.Browser is { } browser)
        {
            var shell = new DockPanel();
            var path = browser.splitPath = new TextBox { Text = browser.Location.StartsWith('@') ? LabelFor(browser.Location) : browser.Location, MinWidth = 40, Padding = new Thickness(6, 4, 6, 4) };
            AutomationProperties.SetName(path, "Split pane folder path");
            var history = browser.splitAddressHistory = new AddressHistory(browser, path, path, location =>
            {
                browser.OpenAddress(location);
                browser.FocusExplorerListing();
            });
            history.LeaveEditor = browser.FocusExplorerListing;
            path.GotKeyboardFocus += (_, _) => history.Show();
            path.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                if (!history.TryCommitSelection())
                    browser.Navigate(path.Text == (browser.Location.StartsWith('@') ? LabelFor(browser.Location) : browser.Location) ? browser.Location : path.Text == LabelFor(Home) ? Home : path.Text);
                e.Handled = true;
            };
            var commands = new DockPanel { Margin = new Thickness(3) };
            var grip = new Border { Child = Glyph("\uE784", 16, Muted), Padding = new Thickness(6), Cursor = Cursors.SizeAll, ToolTip = "Drag this pane into a new window" };
            Point? dragOrigin = null;
            grip.MouseLeftButtonDown += (_, e) => { dragOrigin = e.GetPosition(grip); grip.CaptureMouse(); e.Handled = true; };
            grip.MouseMove += (_, e) =>
            {
                if (dragOrigin is not Point start || e.LeftButton != MouseButtonState.Pressed) return;
                var point = e.GetPosition(grip);
                if (Math.Abs(point.X-start.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(point.Y-start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                dragOrigin = null; grip.ReleaseMouseCapture(); MoveSplitToWindow(browser, drag: true);
            };
            grip.MouseLeftButtonUp += (_, _) => { dragOrigin = null; grip.ReleaseMouseCapture(); };
            Put(commands, grip);
            Put(commands, browser.IconButtonForPane("\uE72B", "Back", () => browser.History(false)));
            Put(commands, browser.IconButtonForPane("\uE80F", "Home", () => browser.Navigate(Home)));
            Put(commands, browser.BuildSplitButton(), Dock.Right);
            var view = Capsule("\uE80A", "View", () => { });
            SetDropdown(view, Views.Select(value => CheckedMenu(value, browser.CurrentView == value, () => browser.SetBrowserView(value))));
            view.ContextMenu!.Opened += (_, _) =>
            {
                view.ContextMenu.Items.Clear();
                foreach (var value in Views) view.ContextMenu.Items.Add(CheckedMenu(value, browser.CurrentView == value, () => browser.SetBrowserView(value)));
                view.ContextMenu.Items.Add(new Separator());
                foreach (var item in browser.ExplorerPaneMenuItems()) view.ContextMenu.Items.Add(item);
                view.ContextMenu.Items.Add(browser.ExplorerDisplayMenu());
                foreach (var item in browser.ExplorerFolderViewMenu()) view.ContextMenu.Items.Add(item);
            };
            Put(commands, view, Dock.Right);
            Put(commands, path);
            Put(shell, commands, Dock.Top);
            Put(shell, node.View!);
            var border = browser.splitFocusScope = new Border { ClipToBounds = true, Child = shell, BorderThickness = new Thickness(1), Margin = new Thickness(2), BorderBrush = Edge, Background = Surface };
            border.PreviewMouseDown += (_, _) =>
            {
                if (activeSplitBrowser == browser) return;
                activeSplitBrowser = browser; RenderFolderCommands();
            };
            border.GotKeyboardFocus += (_, _) =>
            {
                border.BorderBrush = Violet;
                if (activeSplitBrowser == browser) return;
                activeSplitBrowser = browser;
                RenderFolderCommands();
            };
            border.LostKeyboardFocus += (_, _) => { if (!border.IsKeyboardFocusWithin) border.BorderBrush = Edge; };
            return border;
        }
        var grid = new Grid { ClipToBounds = true };
        var horizontal = node.Direction == Orientation.Horizontal;
        var ratio = double.IsFinite(node.Ratio) ? Math.Clamp(node.Ratio, .05, .95) : .5;
        if (horizontal)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(7) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1-ratio, GridUnitType.Star) });
        }
        else
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ratio, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(7) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1-ratio, GridUnitType.Star) });
        }
        var first = DrawSplitNode(node.First!); var second = DrawSplitNode(node.Second!);
        grid.Children.Add(first); grid.Children.Add(second);
        if (horizontal) Grid.SetColumn(second, 2); else Grid.SetRow(second, 2);
        var splitter = new GridSplitter { Background = Edge, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            ResizeDirection = horizontal ? GridResizeDirection.Columns : GridResizeDirection.Rows, ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            ShowsPreview = false, Focusable = true, Cursor = horizontal ? Cursors.SizeWE : Cursors.SizeNS };
        AutomationProperties.SetName(splitter, "Resize split panes");
        if (horizontal) Grid.SetColumn(splitter, 1); else Grid.SetRow(splitter, 1);
        grid.Children.Add(splitter);
        void Remember()
        {
            var a = horizontal ? grid.ColumnDefinitions[0].ActualWidth : grid.RowDefinitions[0].ActualHeight;
            var b = horizontal ? grid.ColumnDefinitions[2].ActualWidth : grid.RowDefinitions[2].ActualHeight;
            if (a+b > 0) node.Ratio = a/(a+b);
            SaveSplitWorkspace();
        }
        splitter.DragCompleted += (_, _) => { Remember(); PlayFeedback(FeedbackCue.Resize); };
        splitter.KeyUp += (_, _) => Remember();
        return grid;
    }
    Button IconButtonForPane(string glyph, string label, Action action) => IconButton(glyph, label, action);
    void CloseSplit(FylrWindow browser)
    {
        if (splitTree == null) return;
        var leaf = SplitLeaves(splitTree).FirstOrDefault(node => node.Browser == browser);
        if (leaf == null) return;
        if (browser == this)
        {
            var survivor = SplitLeaves(splitTree).LastOrDefault(node => node.Browser != this);
            if (survivor == null) { ClearSplits(); return; }
            Navigate(survivor.Browser!.Location); splitView = survivor.Browser.CurrentView; leaf = survivor;
        }
        if (activeSplitBrowser == leaf.Browser) activeSplitBrowser = this;
        splitTree = RemoveSplit(splitTree, leaf);
        DisposeEmbedded(leaf.Browser!);
        if (SplitLeaves(splitTree).Count() == 1) ClearSplits();
        else { DrawSplits(); SaveSplitWorkspace(); }
    }
    static SplitNode RemoveSplit(SplitNode node, SplitNode leaf)
    {
        if (node.First == leaf) return node.Second!;
        if (node.Second == leaf) return node.First!;
        if (node.First != null) node.First = RemoveSplit(node.First, leaf);
        if (node.Second != null) node.Second = RemoveSplit(node.Second, leaf);
        return node;
    }
    void MoveSplitToWindow(FylrWindow browser, bool drag = false)
    {
        OpenBrowserWindow(browser.Location);
        var detached = Application.Current.Windows.OfType<FylrWindow>().LastOrDefault(window => window != this && window.IsVisible);
        if (detached == null) return;
        detached.StoreBrowserLayout(browser.CurrentView);
        detached.splitView = null;
        detached.Save();
        detached.RenderContent();
        CloseSplit(browser);
        if (!drag) return;
        detached.WindowState = WindowState.Normal;
        var cursor = System.Windows.Forms.Cursor.Position;
        var dpi = VisualTreeHelper.GetDpi(detached);
        detached.Left = cursor.X / dpi.DpiScaleX - 160;
        detached.Top = cursor.Y / dpi.DpiScaleY - 20;
        if (Mouse.LeftButton == MouseButtonState.Pressed)
        {
            try { detached.DragMove(); }
            catch (InvalidOperationException) { }
        }
    }
    void DisposeSplitChildren()
    {
        if (splitTree != null) foreach (var pane in SplitLeaves(splitTree).Select(node => node.Browser!).Where(pane => pane != this).ToArray()) DisposeEmbedded(pane);
    }
    void DisposeEmbedded(FylrWindow pane)
    {
        if (pane == this) return;
        pane.CancelFileSelectionGesture(); pane.toastTimer.Stop(); pane.refreshTimer.Stop();
        pane.matching?.Cancel(); pane.queryTimer.Stop(); pane.ResetFolderMetrics(); pane.metricsCancellation.Cancel();
        pane.InvalidateBrowserListing(); pane.ClearViewportWork(); pane.ClearWindowsLocation(); pane.Close();
    }
    void ClearSplits()
    {
        if (splitTree != null) foreach (var pane in SplitLeaves(splitTree).Select(node => node.Browser!).Where(pane => pane != this).ToArray()) DisposeEmbedded(pane);
        if (main.Parent is Panel parent) parent.Children.Remove(main);
        else if (main.Parent is Decorator decorator) decorator.Child = null;
        splitPath = null;
        splitAddressHistory = null;
        splitTree = null; activeSplitBrowser = null; splitWorkspaceHost.Children.Clear(); splitWorkspaceHost.Children.Add(main);
        if (splitView != null) { StoreBrowserLayout(splitView); splitView = null; }
        prefs.SplitWorkspace = null; Save(); RenderContent();
    }
    void SaveSplitWorkspace()
    {
        if (splitOwner != null) { splitOwner.SaveSplitWorkspace(); return; }
        if (restoringSplits || splitTree == null) return;
        SplitPaneState Snapshot(SplitNode node) => node.Browser is { } browser
            ? new() { Location = browser.Location, View = browser.CurrentView }
            : new() { Direction = node.Direction.ToString(), Ratio = node.Ratio, First = Snapshot(node.First!), Second = Snapshot(node.Second!) };
        prefs.SplitWorkspace = Snapshot(splitTree);
        foreach (var node in SplitLeaves(splitTree)) if (node.Browser!.splitPath is { } path && !path.IsKeyboardFocusWithin) path.Text = node.Browser.Location.StartsWith('@') ? LabelFor(node.Browser.Location) : node.Browser.Location;
        Save();
    }
    void RestoreSplitWorkspace()
    {
        if (prefs.SplitWorkspace is not { First: not null, Second: not null } saved || splitTree != null) return;
        var leaves = 0;
        bool Valid(SplitPaneState state, int depth)
        {
            if (depth > 9) return false;
            if (state.First == null && state.Second == null) return ++leaves <= 10;
            return state.First != null && state.Second != null && Valid(state.First, depth+1) && Valid(state.Second, depth+1);
        }
        if (!Valid(saved, 0)) return;
        restoringSplits = true;
        var count = 0;
        SplitNode Restore(SplitPaneState state, int depth)
        {
            if (state.First != null && state.Second != null)
                return new() { Direction = state.Direction == "Vertical" ? Orientation.Vertical : Orientation.Horizontal, Ratio = state.Ratio,
                    First = Restore(state.First, depth+1), Second = Restore(state.Second, depth+1) };
            var location = state.Location is { Length: > 0 } path && !IsTaskManagerLocation(path) && IsFolderOrPage(path) ? path : Home;
            var view = state.View != null && Views.Contains(state.View) ? state.View : "Details";
            if (count++ == 0) { tabs[currentTab].Location = location!; splitView = view; RenderAll(); return new() { Browser = this, View = main }; }
            return CreateEmbeddedPane(location!, view);
        }
        try { splitTree = Restore(saved, 0); DrawSplits(); }
        finally { restoringSplits = false; }
    }
}
