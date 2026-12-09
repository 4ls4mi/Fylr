using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Fylr;

// Renaming works like File Explorer: the item's own name turns into the edit box, in the same place, font, size and
// wrapping (the label itself is hidden while you type, so the name is never shown twice). The name is selected
// without its extension; Enter or clicking elsewhere saves, Esc cancels, Tab moves on to the next item, characters
// Windows does not allow are refused with Explorer's tip, and changing the extension asks first.
sealed partial class FylrWindow
{
    internal const string NameTag = "fylr-item-name";
    static readonly char[] InvalidNameCharacters = ['\\', '/', ':', '*', '?', '"', '<', '>', '|'];
    bool renamingInPlace;
    // Set while a menu is opened from the keyboard with Shift (Shift+F10) or by automation, to get the full list.
    bool? forceExtendedMenu = null;

    static TextBlock? FindNameLabel(DependencyObject root)
    {
        if (root is TextBlock { Tag: NameTag } found) return found;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindNameLabel(VisualTreeHelper.GetChild(root, i)) is { } label) return label;
        return null;
    }

    // A label that shows this name: the tagged item label, else any text block whose words are the name
    // (the picker rows, the navigation tree and sidebar).
    static TextBlock? FindLabelFor(DependencyObject root, string name, string displayName)
    {
        if (FindNameLabel(root) is { } tagged) return tagged;
        TextBlock? match = null;
        void Walk(DependencyObject node)
        {
            if (match != null) return;
            if (node is TextBlock { IsVisible: true } text && text.FontFamily != IconFont)
            {
                var shown = (text.Text ?? "").Replace("​", "");
                if (shown == name || shown == displayName) { match = text; return; }
            }
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) Walk(VisualTreeHelper.GetChild(node, i));
        }
        Walk(root);
        return match;
    }

    // The file area: the drawn tile's own name label.
    bool BeginInlineRename(string path, Action<string, Action?> commit)
    {
        if (!drawnItems.TryGetValue(path, out var tile) || FindNameLabel(tile) is not { IsVisible: true } label) return false;
        tile.BringIntoView();
        return BeginNameEdit(label, path, commit, step => NextRenameTarget(path, step));
    }

    // Anything else that shows the item: a picker row, a tree node or a sidebar link.
    bool BeginHostRename(FrameworkElement? host, string path, Action<string, Action?> commit)
    {
        if (host == null) return false;
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        var display = Directory.Exists(path) ? name : name[..(name.Length - HiddenExtension(name).Length)];
        return FindLabelFor(host, name, display) is { IsVisible: true } label && BeginNameEdit(label, path, commit, null);
    }

    string? NextRenameTarget(string path, int step)
    {
        var index = visible.FindIndex(entry => selection.Comparer.Equals(entry.Path, path));
        if (index < 0) return null;
        var next = index + step;
        return next >= 0 && next < visible.Count && drawnItems.ContainsKey(visible[next].Path) ? visible[next].Path : null;
    }

    bool BeginNameEdit(TextBlock label, string path, Action<string, Action?> commit, Func<int, string?>? next)
    {
        if (AdornerLayer.GetAdornerLayer(label) is not { } layer) return false;
        var original = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        var folder = Directory.Exists(path);
        var hiddenExtension = folder ? "" : HiddenExtension(original);
        var displayName = original[..(original.Length - hiddenExtension.Length)];
        var centered = label.TextAlignment == TextAlignment.Center || label.HorizontalAlignment == HorizontalAlignment.Center;
        var box = new TextBox
        {
            Text = displayName, FontSize = label.FontSize, FontFamily = label.FontFamily, FontWeight = label.FontWeight,
            FontStyle = label.FontStyle, FontStretch = label.FontStretch,
            TextWrapping = label.TextWrapping == TextWrapping.NoWrap ? TextWrapping.NoWrap : TextWrapping.Wrap,
            TextAlignment = centered ? TextAlignment.Center : label.TextAlignment,
            AcceptsReturn = false, AcceptsTab = false, Padding = new Thickness(0), Margin = new Thickness(0), MinHeight = 0,
            BorderThickness = new Thickness(1), Foreground = label.Foreground, CaretBrush = label.Foreground,
            VerticalContentAlignment = VerticalAlignment.Top, MaxLength = 255
        };
        // The theme's text box style sets its own base size; use the label's so the letters keep their size.
        var baseSize = AppTypography.GetBaseSize(label);
        if (baseSize > 0) AppTypography.SetBaseSize(box, baseSize);
        else box.FontSize = label.FontSize;
        if (label.LineHeight is > 0 and var lineHeight && double.IsFinite(lineHeight))
        {
            TextBlock.SetLineHeight(box, lineHeight);
            TextBlock.SetLineStackingStrategy(box, label.LineStackingStrategy);
        }
        box.SetResourceReference(BackgroundProperty, "FylrFieldFill");
        box.SetResourceReference(BorderBrushProperty, "FylrThemeMenuAccent");
        box.SetResourceReference(TextBox.SelectionBrushProperty, SystemColors.HighlightBrushKey);
        box.SetResourceReference(TextBox.SelectionTextBrushProperty, SystemColors.HighlightTextBrushKey);
        System.Windows.Automation.AutomationProperties.SetName(box, "New name");
        var adorner = new NameEditAdorner(label, box, centered);
        var previousOpacity = label.Opacity;
        label.Opacity = 0;
        layer.Add(adorner);
        renamingInPlace = true;
        var finished = false;
        ToolTip? tip = null;
        DispatcherTimer? tipTimer = null;

        void Close()
        {
            layer.Remove(adorner);
            label.Opacity = previousOpacity;
            renamingInPlace = false;
            if (tip != null) tip.IsOpen = false;
            tipTimer?.Stop();
        }

        void Finish(bool save, int step = 0)
        {
            if (finished) return;
            finished = true;
            var text = box.Text.Trim().TrimEnd('.');
            var changed = save && text.Length > 0 && !string.Equals(text, displayName, StringComparison.Ordinal);
            var target = text.EndsWith(hiddenExtension, StringComparison.OrdinalIgnoreCase) ? text : text + hiddenExtension;
            Close();
            Action? after = step != 0 && next?.Invoke(step) is { } following
                ? () => Dispatcher.BeginInvoke(() => Rename(following), DispatcherPriority.Loaded) : null;
            if (changed && !folder && hiddenExtension.Length == 0 &&
                !string.Equals(Path.GetExtension(original), Path.GetExtension(target), StringComparison.OrdinalIgnoreCase) &&
                !ConfirmAction("Rename", "Change the file name extension?",
                    "If you change a file name extension, the file might become unusable. " +
                    (Path.GetExtension(original) is { Length: > 0 } before ? "“" + before + "” becomes " : "It becomes ") +
                    (Path.GetExtension(target) is { Length: > 0 } changedTo ? "“" + changedTo + "”." : "no extension."),
                    "Change extension", "\uE8AC", tone: DialogTone.Warning))
                changed = false;
            if (changed) commit(target, after);
            else
            {
                if (BrowserFocusTarget() is { } focus && label.IsDescendantOf(scroll)) Keyboard.Focus(focus);
                after?.Invoke();
            }
        }

        void ShowInvalidTip()
        {
            tip ??= new ToolTip
            {
                Content = "A file name can't contain any of the following characters:\n\\ / : * ? \" < > |",
                PlacementTarget = box, Placement = PlacementMode.Bottom
            };
            tip.IsOpen = true;
            tipTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Normal, (_, _) => { tip.IsOpen = false; tipTimer!.Stop(); }, Dispatcher);
            tipTimer.Stop();
            tipTimer.Start();
            System.Media.SystemSounds.Beep.Play();
        }

        box.PreviewTextInput += (_, e) =>
        {
            if (e.Text.IndexOfAny(InvalidNameCharacters) < 0) return;
            e.Handled = true;
            ShowInvalidTip();
        };
        DataObject.AddPastingHandler(box, (_, e) =>
        {
            if (e.DataObject.GetData(DataFormats.UnicodeText) is not string pasted || pasted.IndexOfAny(InvalidNameCharacters) < 0) return;
            var cleaned = new string(pasted.Where(letter => Array.IndexOf(InvalidNameCharacters, letter) < 0 && !char.IsControl(letter)).ToArray());
            e.DataObject = new DataObject(DataFormats.UnicodeText, cleaned);
            ShowInvalidTip();
        });
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; Finish(true); }
            else if (e.Key == Key.Escape) { e.Handled = true; Finish(false); }
            else if (e.Key == Key.Tab && next != null) { e.Handled = true; Finish(true, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1); }
        };
        box.LostKeyboardFocus += (_, _) => Dispatcher.BeginInvoke(() => { if (!box.IsKeyboardFocusWithin) Finish(true); });
        label.Unloaded += (_, _) => { if (!finished) { finished = true; Close(); } };
        box.Loaded += (_, _) =>
        {
            box.Focus();
            Keyboard.Focus(box);
            var stem = folder || hiddenExtension.Length > 0 ? displayName.Length : Path.GetFileNameWithoutExtension(displayName).Length;
            box.Select(0, stem == 0 ? displayName.Length : stem);
        };
        return true;
    }

    IInputElement? BrowserFocusTarget() => scroll;

    // Click the name of the one selected item again, slowly, to rename it, as in Explorer.

    [DllImport("user32.dll", EntryPoint = "GetDoubleClickTime")] static extern uint DoubleClickMilliseconds();
    DispatcherTimer? slowRenameTimer;

    long activatedAt = long.MinValue / 2;
    bool slowRenameHooked;

    void AttachSlowClickRename(Border panel, string path)
    {
        if (!slowRenameHooked)
        {
            slowRenameHooked = true;
            // A click that only brings the window forward does not start a rename.
            (splitOwner ?? this).Activated += (_, _) => activatedAt = Environment.TickCount64;
        }
        var armed = false;
        Point pressedAt = default;
        panel.AddHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((_, e) =>
        {
            slowRenameTimer?.Stop();
            armed = e.ClickCount <= 1 && Keyboard.Modifiers == ModifierKeys.None && !renamingInPlace &&
                Environment.TickCount64 - activatedAt > 400 &&
                selection.Count == 1 && selection.Contains(path) && FindNameLabel(panel) is { } label &&
                e.OriginalSource is DependencyObject hit && (hit == label || hit is Visual visual && visual.IsDescendantOf(label));
            pressedAt = e.GetPosition(panel);
        }), true);
        panel.AddHandler(PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((_, e) =>
        {
            if (!armed) return;
            armed = false;
            if ((e.GetPosition(panel) - pressedAt).Length > SystemParameters.MinimumHorizontalDragDistance) return;
            slowRenameTimer?.Stop();
            slowRenameTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(DoubleClickMilliseconds() + 60), DispatcherPriority.Input, (_, _) =>
            {
                slowRenameTimer?.Stop();
                if (!renamingInPlace && selection.Count == 1 && selection.Contains(path) && IsVisible) Rename(path);
            }, Dispatcher);
            slowRenameTimer.Start();
        }), true);
    }

    sealed class NameEditAdorner : Adorner
    {
        readonly TextBlock label;
        readonly TextBox box;
        readonly bool centered;

        public NameEditAdorner(TextBlock label, TextBox box, bool centered) : base(label)
        {
            this.label = label; this.box = box; this.centered = centered;
            AddVisualChild(box);
            AddLogicalChild(box);
            IsClipEnabled = false;
        }

        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) => box;

        // The room the label may use: its layout slot, so a short name can still grow to the column's width.
        (double X, double Width) Span()
        {
            var slot = LayoutInformation.GetLayoutSlot(label);
            var room = Math.Max(label.ActualWidth, slot.Width - label.Margin.Left - label.Margin.Right);
            if (!double.IsFinite(room) || room <= 0) room = label.ActualWidth;
            if (centered) return (-(room - label.ActualWidth) / 2, room);
            // A one-line label (Small icons, sidebar) lets the box grow to the whole name, as Explorer's does.
            if (label.TextWrapping == TextWrapping.NoWrap)
            {
                var text = new FormattedText(box.Text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    new Typeface(box.FontFamily, box.FontStyle, box.FontWeight, box.FontStretch), box.FontSize, Brushes.Black,
                    VisualTreeHelper.GetDpi(label).PixelsPerDip);
                return (0, Math.Min(Math.Max(room, text.WidthIncludingTrailingWhitespace + 16), 460));
            }
            return (0, Math.Max(room, label.ActualWidth + 24));
        }

        protected override Size MeasureOverride(Size constraint)
        {
            box.Measure(new Size(Span().Width + 6, double.PositiveInfinity));
            return new Size(label.ActualWidth, label.ActualHeight);
        }

        protected override Size ArrangeOverride(Size size)
        {
            var (x, width) = Span();
            // TextBox draws its text 3 px in from the border; shift the box so the letters stay where the label had them.
            box.Measure(new Size(width + 6, double.PositiveInfinity));
            box.Arrange(new Rect(x - 4, -2, width + 6, Math.Max(box.DesiredSize.Height, label.ActualHeight + 4)));
            return size;
        }
    }
}
