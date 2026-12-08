using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Fylr;

// Renaming happens in place: the name under the file becomes an editable box. Enter or clicking elsewhere saves,
// Esc cancels, and there is no dialog or confirmation.
sealed partial class FylrWindow
{
    internal const string NameTag = "fylr-item-name";

    static TextBlock? FindNameLabel(DependencyObject root)
    {
        if (root is TextBlock { Tag: NameTag } found) return found;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindNameLabel(VisualTreeHelper.GetChild(root, i)) is { } label) return label;
        return null;
    }

    bool BeginInlineRename(string path, Action<string> commit)
    {
        if (!drawnItems.TryGetValue(path, out var tile) || FindNameLabel(tile) is not { IsVisible: true } label) return false;
        if (AdornerLayer.GetAdornerLayer(tile) is not { } layer) return false;
        tile.BringIntoView();
        var original = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        var folder = Directory.Exists(path);
        var hiddenExtension = folder ? "" : HiddenExtension(original);
        var displayName = original[..(original.Length - hiddenExtension.Length)];
        var centered = label.TextAlignment == TextAlignment.Center || label.HorizontalAlignment == HorizontalAlignment.Center;
        var box = new TextBox
        {
            Text = displayName, FontSize = label.FontSize, FontFamily = label.FontFamily, FontWeight = label.FontWeight,
            TextWrapping = TextWrapping.Wrap, TextAlignment = centered ? TextAlignment.Center : TextAlignment.Left,
            AcceptsReturn = false, Padding = new Thickness(3, 2, 3, 2), BorderThickness = new Thickness(1.5),
            Foreground = Ink, CaretBrush = Ink, Background = SurfaceBrush("#1E1B30", "#F3F0FA"),
            BorderBrush = Violet, VerticalContentAlignment = VerticalAlignment.Center
        };
        box.SetResourceReference(TextBox.SelectionBrushProperty, SystemColors.HighlightBrushKey);
        box.SetResourceReference(TextBox.SelectionTextBrushProperty, SystemColors.HighlightTextBrushKey);
        System.Windows.Automation.AutomationProperties.SetName(box, "New name");
        var adorner = new RenameAdorner(tile, label, box, centered);
        layer.Add(adorner);
        var finished = false;
        void Finish(bool save)
        {
            if (finished) return;
            finished = true;
            var text = box.Text.Trim();
            layer.Remove(adorner);
            if (save && text.Length > 0 && !string.Equals(text, displayName, StringComparison.Ordinal))
                commit(text.EndsWith(hiddenExtension, StringComparison.OrdinalIgnoreCase) ? text : text + hiddenExtension);
            else if (BrowserFocusTarget() is { } target) Keyboard.Focus(target);
        }
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; Finish(true); }
            else if (e.Key == Key.Escape) { e.Handled = true; Finish(false); }
        };
        box.LostKeyboardFocus += (_, _) => Dispatcher.BeginInvoke(() => Finish(true));
        label.Unloaded += (_, _) => { if (!finished) { finished = true; layer.Remove(adorner); } };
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

    sealed class RenameAdorner : Adorner
    {
        readonly FrameworkElement tile, label;
        readonly TextBox box;
        readonly bool centered;

        public RenameAdorner(FrameworkElement tile, FrameworkElement label, TextBox box, bool centered) : base(tile)
        {
            this.tile = tile; this.label = label; this.box = box; this.centered = centered;
            AddVisualChild(box);
            AddLogicalChild(box);
        }

        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) => box;

        Rect LabelBounds()
        {
            try { return label.TransformToAncestor(tile).TransformBounds(new Rect(0, 0, label.ActualWidth, label.ActualHeight)); }
            catch (InvalidOperationException) { return new Rect(0, 0, tile.ActualWidth, 20); }
        }

        double BoxWidth(Rect bounds) => centered
            ? Math.Max(60, tile.ActualWidth - 4)
            : Math.Max(150, Math.Min(bounds.Width + 30, Math.Max(150, tile.ActualWidth - bounds.X - 4)));

        protected override Size MeasureOverride(Size constraint)
        {
            box.Measure(new Size(BoxWidth(LabelBounds()), double.PositiveInfinity));
            return constraint;
        }

        protected override Size ArrangeOverride(Size size)
        {
            var bounds = LabelBounds();
            var width = BoxWidth(bounds);
            box.Measure(new Size(width, double.PositiveInfinity));
            var x = centered ? (tile.ActualWidth - width) / 2 : bounds.X - 4;
            box.Arrange(new Rect(x, bounds.Y - 2, width, Math.Max(box.DesiredSize.Height, bounds.Height + 4)));
            return size;
        }
    }
}
