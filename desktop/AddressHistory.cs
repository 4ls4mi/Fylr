using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    AddressHistory? addressHistory;
    AddressHistory? splitAddressHistory;

    sealed class AddressHistory
    {
        const int NonClientLeftDown = 0x00A1, NonClientRightDown = 0x00A4, NonClientMiddleDown = 0x00A7, EnterSizeMove = 0x0231;
        readonly FylrWindow owner;
        readonly TextBox editor;
        readonly FrameworkElement anchor;
        readonly Action<string> openPath;
        readonly Popup popup;
        readonly ListBox recent;
        readonly Border surface;
        Window? host;
        HwndSource? hostSource;
        HwndSourceHook? hostHook;

        internal AddressHistory(FylrWindow owner, TextBox editor, FrameworkElement anchor, Action<string> openPath)
        {
            this.owner = owner;
            this.editor = editor;
            this.anchor = anchor;
            this.openPath = openPath;
            recent = new ListBox
            {
                Focusable = false,
                IsTabStop = false,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                MaxHeight = 250,
            };
            AutomationProperties.SetName(recent, "Recent paths");
            ScrollViewer.SetVerticalScrollBarVisibility(recent, ScrollBarVisibility.Auto);
            ScrollViewer.SetHorizontalScrollBarVisibility(recent, ScrollBarVisibility.Disabled);
            var scrollBar = new Style(typeof(ScrollBar), Application.Current.TryFindResource(typeof(ScrollBar)) as Style);
            scrollBar.Setters.Add(new Setter(UIElement.FocusableProperty, false));
            recent.Resources[typeof(ScrollBar)] = scrollBar;
            surface = new Border
            {
                Child = recent,
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(4),
                Margin = new Thickness(0, 2, 0, 3),
            };
            surface.SetResourceReference(Border.BorderBrushProperty, "FylrThemeMenuEdge");
            popup = new Popup
            {
                PlacementTarget = anchor,
                Placement = PlacementMode.Bottom,
                StaysOpen = true,
                AllowsTransparency = true,
                PopupAnimation = PopupAnimation.Fade,
                Focusable = false,
                Child = surface,
            };
            popup.Opened += (_, _) => owner.PaintPopup(surface, () => popup.IsOpen, brush => surface.Background = brush);
            editor.PreviewMouseLeftButtonDown += (_, _) =>
            {
                if (editor.IsKeyboardFocusWithin && !popup.IsOpen) Show();
            };
            editor.TextChanged += (_, _) =>
            {
                if (popup.IsOpen && editor.IsKeyboardFocusWithin) Show(editor.Text);
            };
            editor.LostKeyboardFocus += (_, _) => Close();
            editor.Unloaded += (_, _) => { Close(); WatchHost(null); };
            editor.Loaded += (_, _) => WatchHost(Window.GetWindow(editor));
            if (editor.IsLoaded) WatchHost(Window.GetWindow(editor));
        }

        // The popup is its own top-level window, so it does not follow the host window and a press on the title
        // bar (non-client area) never reaches WPF as a mouse event. Watch the host window for both.
        void WatchHost(Window? window)
        {
            if (ReferenceEquals(window, host) && (window == null || hostSource != null)) return;
            if (host != null)
            {
                host.LocationChanged -= HostMoved;
                host.SizeChanged -= HostResized;
                host.StateChanged -= HostMoved;
                host.Deactivated -= HostMoved;
                host.SourceInitialized -= HostReady;
            }
            if (hostHook != null) hostSource?.RemoveHook(hostHook);
            hostSource = null;
            hostHook = null;
            host = window;
            if (window == null) return;
            window.LocationChanged += HostMoved;
            window.SizeChanged += HostResized;
            window.StateChanged += HostMoved;
            window.Deactivated += HostMoved;
            if (PresentationSource.FromVisual(window) is HwndSource source)
            {
                hostSource = source;
                // HwndSource keeps only a weak reference to this delegate.
                hostHook = HostMessage;
                source.AddHook(hostHook);
            }
            else window.SourceInitialized += HostReady;
        }

        void HostReady(object? sender, EventArgs e) => WatchHost(host);
        void HostMoved(object? sender, EventArgs e) => Close();
        void HostResized(object sender, SizeChangedEventArgs e) => Close();

        IntPtr HostMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // Left, right or middle button pressed on the title bar or window frame, or a move/resize starting.
            if (message is NonClientLeftDown or NonClientRightDown or NonClientMiddleDown or EnterSizeMove) EndEditing();
            return IntPtr.Zero;
        }

        // Where keyboard focus goes when editing ends this way (the file listing), so shortcuts keep working.
        internal Action? LeaveEditor { get; set; }

        // Same result as clicking elsewhere in the window: the list closes and the field stops editing.
        void EndEditing()
        {
            Close();
            if (!editor.IsKeyboardFocusWithin) return;
            LeaveEditor?.Invoke();
            if (editor.IsKeyboardFocusWithin) Keyboard.ClearFocus();
        }

        internal void Show(string? filter = null)
        {
            var paths = AddressHistoryPaths(owner.prefs.PathHistory, filter);
            recent.Items.Clear();
            if (paths.Length == 0) { Close(); return; }
            surface.Width = Math.Clamp(anchor.ActualWidth, 180, Math.Max(180, SystemParameters.WorkArea.Width));
            foreach (var path in paths)
            {
                var label = Text(path, 12, Ink);
                label.Margin = new Thickness(8, 5, 8, 5);
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                var row = new ListBoxItem
                {
                    Content = label,
                    Tag = path,
                    ToolTip = path,
                    Focusable = false,
                    Style = (Style)owner.FindResource("FylrWindowsLocationRow"),
                };
                AutomationProperties.SetName(row, path);
                row.PreviewMouseLeftButtonDown += (_, args) => args.Handled = true;
                row.PreviewMouseLeftButtonUp += (_, args) =>
                {
                    args.Handled = true;
                    Commit(path);
                };
                recent.Items.Add(row);
            }
            recent.SelectedIndex = -1;
            popup.IsOpen = true;
            recent.ScrollIntoView(recent.Items[0]);
        }

        internal bool Navigate(Key key)
        {
            if (!editor.IsKeyboardFocusWithin) return false;
            if (key == Key.Escape && popup.IsOpen) { Close(); return true; }
            if (key is not (Key.Up or Key.Down)) return false;
            if (!popup.IsOpen) Show();
            if (recent.Items.Count == 0) return false;
            var index = recent.SelectedIndex;
            recent.SelectedIndex = key == Key.Up ? index < 0 ? recent.Items.Count - 1 : Math.Max(0, index - 1)
                : Math.Min(recent.Items.Count - 1, index + 1);
            recent.ScrollIntoView(recent.SelectedItem);
            return true;
        }

        internal bool TryCommitSelection()
        {
            if (!popup.IsOpen || recent.SelectedItem is not ListBoxItem { Tag: string path }) return false;
            Commit(path);
            return true;
        }

        void Commit(string path)
        {
            Close();
            openPath(path);
        }

        internal void Close() => popup.IsOpen = false;
    }

    static string[] AddressHistoryPaths(IEnumerable<string> history, string? filter)
    {
        var query = filter?.Trim().Trim('"') ?? "";
        return history.Where(path => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) &&
            (query.Length == 0 || path.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    bool NavigateAddressHistory(Key key) => splitAddressHistory?.Navigate(key) == true || addressHistory?.Navigate(key) == true;
}
