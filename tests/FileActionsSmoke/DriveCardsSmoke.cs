using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Expression = System.Linq.Expressions.Expression;

static partial class Program
{
    static void VerifyDriveCards(Window browser, Application app)
    {
        var entryType = Browser.Assembly.GetType("Fylr.FileEntry", true)!;
        var drive = Path.GetPathRoot(Path.GetTempPath())!;
        const string longName = "Very long drive volume " + "with a label that must wrap or truncate instead of pushing the capacity readout away";
        object Entry(string path, string name) => Activator.CreateInstance(entryType,
            [path, name, true, 0L, DateTime.MinValue, "Drive"])!;
        var entries = Array.CreateInstance(entryType, 3);
        entries.SetValue(Entry(drive, "Drive"), 0);
        entries.SetValue(Entry(drive, longName), 1);
        entries.SetValue(Entry(drive, new string('W', 100)), 2);
        var names = new[] { "Small icons", "Medium icons", "Large icons", "Extra large icons" };

        Border Tile(string view, bool isDrive = true) =>
            (Border)Call(browser, "FileTileVisual", entries.GetValue(1), view, isDrive)!;
        Check(Tile("Tiles") is { Width: 250, MinHeight: 78 } tiles && Rail(tiles) != null,
            "the shared Tiles card keeps its existing dimensions and integrated rail");
        Call(browser, "StoreBrowserLayout", "Tiles");
        Call(browser, "RenderThisPc");
        var thisPc = (ScrollViewer)Browser.GetField("scroll", F)!.GetValue(browser)!;
        var thisPcTiles = Walk((DependencyObject)thisPc.Content).OfType<WrapPanel>()
            .Single(panel => panel.Children.OfType<Border>().Any(child => Rail(child) != null));
        Check(thisPcTiles.GetType() == typeof(WrapPanel) && thisPcTiles.Children.OfType<Border>()
            .All(tile => tile.Width == 230 && tile.MinHeight == 62),
            "This PC Tiles keeps its original panel and 230 by 62 card geometry");
        Check(Rail(Tile("Details")) == null && Rail(Tile("List")) == null,
            "drive Details and List stay compact rows");
        Check(Rail(Tile("Content")) != null && double.IsNaN(Tile("Content").Width) && Tile("Content").MinHeight > 78,
            "Content uses a taller drive card that fills its row");
        Check(Rail(Tile("Large icons", false)) == null, "ordinary folders keep their existing icon layout");
        var dimensions = names.Select(name => { var tile = Tile(name); return (tile.Width, tile.MinHeight); }).ToArray();
        Check(dimensions.Zip(dimensions.Skip(1)).All(pair => pair.Second.Width > pair.First.Width && pair.Second.MinHeight > pair.First.MinHeight) &&
            dimensions[0].Width > 250 && dimensions[0].MinHeight > 78,
            "drive icon views grow progressively from Small through Extra large");

        var settings = Browser.GetField("prefs", F)!.GetValue(browser)!;
        settings.GetType().GetProperty("FontScale")!.SetValue(settings, 125);
        Browser.Assembly.GetType("Fylr.AppTypography", true)!.GetMethod("Apply", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, [125, app.Resources]);
        foreach (var name in names)
        {
            var host = (WrapPanel)Call(browser, "FileLayout", entries, name, true)!;
            var first = (Border)host.Children[0];
            var second = (Border)host.Children[1];
            var preferred = first.Width;
            var column = preferred + first.Margin.Left + first.Margin.Right;
            Arrange(host, 2 * column + 1);
            Check(Math.Abs(first.ActualWidth - preferred) <= 1 && Top(first, host) == Top(second, host),
                name + " shows two full-width cards when the pane fits them");
            Arrange(host, 2 * column - 1);
            Check(Math.Abs(first.ActualWidth - preferred) <= 1 && Top(second, host) > Top(first, host),
                name + " drops a column before squeezing cards");
            Arrange(host, 182);
            var rail = Rail(second)!;
            var title = DriveText(second, longName);
            var space = Walk(second).OfType<TextBlock>().Single(text => text.Text.Contains(" free of ", StringComparison.Ordinal));
            Check(second.ActualWidth <= 182 && second.ActualWidth >= 175 && DockPanel.GetDock(rail) == Dock.Bottom &&
                rail.ActualWidth >= second.ActualWidth - 3 && title.ActualWidth > 30 && title.ActualHeight <= title.LineHeight * 2 &&
                space.ActualWidth > title.ActualWidth && space.ActualHeight <= space.LineHeight * 2,
                name + " fits one narrow card, with the bottom rail and room for wrapped labels");
        }

        var pickerType = Browser.GetNestedType("PickerListBox", BindingFlags.NonPublic)!;
        var pickerConstructor = pickerType.GetConstructors(F).Single();
        var entry = Expression.Parameter(entryType);
        var layout = Expression.Parameter(typeof(string));
        var isDriveArgument = Expression.Parameter(typeof(bool));
        Func<object, string, bool, Border> create = (value, view, isDrive) =>
            (Border)Call(browser, "FileTileVisual", value, view, isDrive)!;
        var factory = Expression.Lambda(pickerConstructor.GetParameters()[0].ParameterType,
            Expression.Invoke(Expression.Constant(create), Expression.Convert(entry, typeof(object)), layout, isDriveArgument),
            entry, layout, isDriveArgument).Compile();
        var picker = (ListBox)pickerConstructor.Invoke([factory]);
        Call(picker, "SetView", "Extra large icons", true, false);
        picker.Template = new ControlTemplate(typeof(ListBox))
        {
            VisualTree = new FrameworkElementFactory(typeof(ItemsPresenter))
        };
        picker.ItemsSource = entries;
        Arrange(picker, 190);
        var pickerRow = picker.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem;
        Check(pickerRow?.Content is Border card && Rail(card) != null && card.ActualWidth is > 150 and <= 190 &&
            picker.ItemsPanel.VisualTree.Type.Name == "DriveCardWrapPanel",
            "the drive picker uses the same accessible card and adapts it to a narrow viewport");
    }

    static FrameworkElement? Rail(Border tile) => Walk(tile).OfType<FrameworkElement>()
        .SingleOrDefault(element => AutomationProperties.GetAutomationId(element) == "FylrDriveCapacityRail");

    static TextBlock DriveText(Border tile, string text) => Walk(tile).OfType<TextBlock>().Single(label => label.Text == text);

    static void Arrange(FrameworkElement host, double width)
    {
        host.Measure(new Size(width, 800));
        host.Arrange(new Rect(0, 0, width, host.DesiredSize.Height));
        host.UpdateLayout();
    }

    static double Top(FrameworkElement child, UIElement relative) => child.TranslatePoint(new Point(0, 0), relative).Y;
}
