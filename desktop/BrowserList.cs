using System;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    static Grid BrowserListColumns()
    {
        var row = new Grid { ClipToBounds = true };
        foreach (var weight in new[] { 48d, 12.5, 12.5, 12.5, 14.5 })
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(weight, GridUnitType.Star) });
        return row;
    }

    static TextBlock BrowserListText(string value, bool primary = false)
    {
        var label = Text(value, 12.5, primary ? Ink : Muted);
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        label.Margin = new Thickness(0, 0, 7, 0);
        label.VerticalAlignment = VerticalAlignment.Center;
        return label;
    }

    Border BrowserListHeading(bool sortable = true)
    {
        var row = BrowserListColumns();
        var labels = new[] { ("Name", "Name"), ("Items", ""), ("Size", "Size"), ("Modified", "Modified"), ("Kind", "Type") };
        for (int i = 0; i < labels.Length; i++)
        {
            var (label, sort) = labels[i];
            FrameworkElement heading = sortable && sort.Length != 0
                ? SortHeading(label, sort) : BrowserListText(label);
            At(row, heading, 0, i);
        }
        return new Border
        {
            Background = SystemParameters.HighContrast ? SystemColors.WindowBrush : BrushOf("#18212935"),
            BorderBrush = Muted, BorderThickness = new Thickness(0, 0, 0, .35),
            Padding = new Thickness(11, 4, 11, 4), Child = row
        };
    }

    Border BrowserListRow(FileEntry entry, bool drive)
    {
        var row = BrowserListColumns();
        var title = Horizontal();
        FrameworkElement icon = drive ? Glyph("\uEDA2", 17, Muted) : CompactEntryGraphic(entry, 18);
        icon.Margin = new Thickness(0, 0, 10, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;
        Put(title, icon);
        Put(title, BrowserListText(entry.Name, true));
        At(row, title, 0, 0);
        var items = BrowserListText("—");
        var size = BrowserListText(entry.Folder ? "…" : SizeText(entry.Bytes));
        At(row, items, 0, 1);
        At(row, size, 0, 2);
        At(row, BrowserListText(entry.Modified == DateTime.MinValue ? "—" : entry.Modified.ToString("g", CultureInfo.CurrentCulture)), 0, 3);
        string kind = drive ? "Drive" : string.Equals(Path.GetExtension(entry.Name), ".exe", StringComparison.OrdinalIgnoreCase) && !entry.Folder
            ? "Application" : entry.Kind;
        At(row, BrowserListText(kind), 0, 4);
        if (drive)
        {
            var (total, free) = Space(drives.Find(d => StringComparer.OrdinalIgnoreCase.Equals(d.Name, entry.Path)));
            size.Text = total > 0 ? SizeText(free) + " free" : "—";
        }
        else if (entry.Folder) BindFolderMetrics(row, entry, size, items);
        var line = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, .5), BorderBrush = BrushOf("#253F4950"),
            Child = row, Padding = new Thickness(11, 4, 11, 4)
        };
        return new BrowserListItem
        {
            Child = line, Background = Brushes.Transparent, MinHeight = 35,
            SnapsToDevicePixels = true
        };
    }

    sealed class BrowserListItem : Border { }

    static void PaintBrowserListItem(Border row, bool selected, bool hovered)
    {
        row.Background = SystemParameters.HighContrast && selected ? SystemColors.HighlightBrush :
            selected ? BrushOf("#53616D77") : hovered ? BrushOf("#263F4E58") : Brushes.Transparent;
    }
}
