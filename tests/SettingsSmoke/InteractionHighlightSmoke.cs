using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Fylr;

internal static class InteractionHighlightSmoke
{
    const BindingFlags Instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    const BindingFlags Static = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

    internal static void Run()
    {
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        application.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Fylr.Desktop;component/Theme.xaml")
        });
        var type = typeof(FylrWindow);
        var window = (FylrWindow)type.GetConstructors(Instance).Single(ctor => ctor.GetParameters().Length == 4)
            .Invoke(["interaction-smoke", true, null, false]);
        var prefs = (Preferences)type.GetField("prefs", Instance)!.GetValue(window)!;
        WholeAppPresets.ApplyAuroraDefaults(prefs);
        var refresh = type.GetMethod("RefreshTypography", Instance)!;
        refresh.Invoke(window, null);

        SolidColorBrush Brush(string key) => (SolidColorBrush)application.Resources[key];
        var hover = Brush("FylrItemHover");
        var selected = Brush("FylrItemSelected");
        var hoverEdge = Brush("FylrItemHoverEdge");
        var selectedEdge = Brush("FylrItemSelectedEdge");
        Check(ReferenceEquals(hover, Brush("FylrThemeButtonHover")) && ReferenceEquals(hoverEdge, Brush("FylrThemeButtonHoverEdge")),
            "buttons, menus and item states share the same themed hover resources");
        if (SystemParameters.HighContrast)
        {
            Check(selected.Color == SystemColors.HighlightColor && selectedEdge.Color == SystemColors.HighlightTextColor,
                "the shared selection respects Windows high contrast colors");
        }
        else
        {
            Check(hover.Color.R < hover.Color.B && selected.Color.G > hover.Color.G && selectedEdge.Color.G > hoverEdge.Color.G,
                "Aurora has a cool hover wash with a stronger selected fill and edge");
        }

        var menu = new MenuItem { Header = "Open", Style = (Style)application.FindResource(typeof(MenuItem)) };
        menu.ApplyTemplate();
        var hoverTrigger = menu.Template.Triggers.OfType<Trigger>().Single(trigger => trigger.Property == MenuItem.IsHighlightedProperty);
        var openTrigger = menu.Template.Triggers.OfType<Trigger>().Single(trigger => trigger.Property == MenuItem.IsSubmenuOpenProperty);
        Check(Uses(hoverTrigger, "MenuWash", Border.BackgroundProperty, "FylrItemHover") &&
            Uses(hoverTrigger, "MenuHighlight", Border.BorderBrushProperty, "FylrItemHoverEdge") &&
            Uses(openTrigger, "MenuWash", Border.BackgroundProperty, "FylrItemSelected") &&
            Uses(openTrigger, "MenuHighlight", Border.BorderBrushProperty, "FylrItemSelectedEdge"),
            "generic menu items and open submenus keep the shared hover and selection styles");
        VerifySemanticActions(application, window, hover, hoverEdge, selected, selectedEdge);

        var button = new Button { Style = (Style)application.FindResource(typeof(Button)) };
        NeonChrome.SetSelected(button, true);
        button.ApplyTemplate();
        Check(button.Template.FindName("Face", button) is Border face && ReferenceEquals(face.Background, selected) &&
            ReferenceEquals(face.BorderBrush, selectedEdge), "selected buttons render the shared fill and outline");

        var paint = type.GetMethod("PaintSelectionState", Static)!;
        var item = new Border();
        var partition = (Border)Activator.CreateInstance(type.GetNestedType("DriveCapacityCard", BindingFlags.NonPublic)!, nonPublic: true)!;
        foreach (var visual in new[] { item, partition })
        {
            paint.Invoke(null, [visual, false, true]);
            Check(ReferenceEquals(visual.Background, hover) && ReferenceEquals(visual.BorderBrush, hoverEdge),
                "file and partition cards use the shared ordinary hover colors");
            paint.Invoke(null, [visual, true, true]);
            Check(ReferenceEquals(visual.Background, selected) && ReferenceEquals(visual.BorderBrush, selectedEdge),
                "file and partition selections stay visible under the pointer");
        }

        if (!SystemParameters.HighContrast)
        {
            var build = type.GetMethod("FileTileVisual", Instance)!;
            var path = Path.Combine(Path.GetTempPath(), "Fylr-icon-accent-test.exe");
            var file = new FileEntry(path, Path.GetFileName(path), false, 0, DateTime.MinValue, "Application");
            var folderPath = Path.Combine(Path.GetTempPath(), "Fylr-icon-accent-folder");
            var folder = new FileEntry(folderPath, Path.GetFileName(folderPath), true, 0, DateTime.MinValue, "Folder");
            foreach (var (entry, tone) in new[] { (file, Colors.Tomato), (folder, Colors.MediumSeaGreen) })
            {
                var tile = (Border)build.Invoke(window, [entry, "Tiles", false])!;
                var artwork = Descendants(tile).OfType<Image>().First();
                paint.Invoke(null, [tile, false, true]);
                IconAccent.Set(artwork, tone);
                Check(((SolidColorBrush)tile.Background).Color == Color.FromArgb(69, tone.R, tone.G, tone.B) &&
                    ((SolidColorBrush)tile.BorderBrush).Color == tone,
                    "ready " + entry.Kind + " artwork updates the hovered tile to its exact accent");
                paint.Invoke(null, [tile, true, true]);
                Check(((SolidColorBrush)tile.Background).Color == Color.FromArgb(103, tone.R, tone.G, tone.B),
                    "selection uses a stronger fill in the same artwork color");
            }
            var image = new DrawingImage(new GeometryDrawing(Brushes.Tomato, null, new RectangleGeometry(new Rect(0, 0, 24, 24))));
            Check(IconAccent.ForImage(image, Colors.Aqua) == Colors.Tomato, "real icon pixels provide the accent for artwork without a known palette");
        }

        var caption = new Grid();
        type.GetMethod("AttachWindowDockingHandle", Instance)!.Invoke(window, [caption]);
        Check(caption.ReadLocalValue(FrameworkElement.CursorProperty) == DependencyProperty.UnsetValue,
            "the title bar keeps the standard Windows pointer before a drag");
        var captionButton = (Button)type.GetMethod("FrameButton", Instance)!.Invoke(window,
            ["\uE8BB", "Close window", (Action)(() => { }), "#FF6478", "#FFC0CA"])!;
        Check(captionButton.Cursor == null, "title bar controls leave the cursor to Windows");

        var table = new TmTable(window, Brushes.White, Brushes.White, Brushes.White, Brushes.Blue, Brushes.Gray) { ProcessLayout = true };
        var row = new TmRow { Key = "app" };
        table.SetRows([row]);
        var rowType = typeof(TmTable).GetNestedType("RowView", BindingFlags.NonPublic)!;
        var rowView = Activator.CreateInstance(rowType, nonPublic: true)!;
        rowType.GetField("Row")!.SetValue(rowView, row);
        rowType.GetField("Hovered")!.SetValue(rowView, true);
        var appRow = (Border)rowType.GetField("Frame")!.GetValue(rowView)!;
        var paintRow = typeof(TmTable).GetMethod("Paint", Instance)!;
        paintRow.Invoke(table, [rowView]);
        Check(ReferenceEquals(appRow.Background, hover) && ReferenceEquals(appRow.BorderBrush, hoverEdge),
            "Task Manager applies the shared ordinary hover fill and edge to app rows");
        table.Select("app");
        paintRow.Invoke(table, [rowView]);
        Check(ReferenceEquals(appRow.Background, selected) && ReferenceEquals(appRow.BorderBrush, selectedEdge),
            "Task Manager app row selection takes precedence over hover");

        if (!SystemParameters.HighContrast)
        {
            prefs.ButtonHoverColor = "#FF8845";
            prefs.ButtonPressedColor = "#5034EF";
            refresh.Invoke(window, null);
            var custom = Brush("FylrItemHover").Color;
            var pressed = Brush("FylrThemeButtonPressed").Color;
            Check(custom.R > custom.B && pressed.B > pressed.R, "custom hover and pressed hues survive the shared styling");
        }

        prefs.UseWindowsAppearance = true;
        refresh.Invoke(window, null);
        Check(Brush("FylrItemHover").Color == WindowsAppearance.Hover && Brush("FylrItemSelected").Color == WindowsAppearance.Selection,
            "Follow Windows appearance keeps Windows hover and selection colors");
        window.Close();
        application.Shutdown();
    }

    static System.Collections.Generic.IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        yield return parent;
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
            foreach (var descendant in Descendants(child)) yield return descendant;
    }

    static void VerifySemanticActions(Application application, FylrWindow window, Brush genericHover, Brush genericEdge,
        Brush selected, Brush selectedEdge)
    {
        var type = typeof(FylrWindow);
        var menuEntry = type.GetMethod("MenuEntry", Static)!;
        var iconButton = type.GetMethod("IconButton", Static)!;
        var actionButton = type.GetMethod("ActionButton", Instance)!;
        var buttonStyle = (Style)application.FindResource(typeof(Button));
        var menuStyle = (Style)application.FindResource(typeof(MenuItem));
        var context = new ContextMenu();
        var actions = new[]
        {
            ("Rename", "#C6A5FF"), ("Copy", "#9BBCFF"), ("Move", "#84DCCE"), ("Create link", "#FFD089"),
            ("Move to Trash", "#FFBC89"), ("Delete permanently", "#FFA8BE"), ("Paste", "#A9C6FF")
        };
        foreach (var (name, tone) in actions)
        {
            var expected = (Color)ColorConverter.ConvertFromString(tone)!;
            var menu = (MenuItem)menuEntry.Invoke(null, [name, null, null])!;
            menu.Style = menuStyle;
            var button = (Button)iconButton.Invoke(null, ["\uE8C8", name, (Action)(() => { }), null])!;
            button.Style = buttonStyle;
            menu.SetValue(ActionHighlight.HighContrastProperty, false);
            button.SetValue(ActionHighlight.HighContrastProperty, false);
            menu.ApplyTemplate();
            button.ApplyTemplate();
            SetReadOnlyState(menu, typeof(MenuItem), "IsHighlighted", true);
            SetReadOnlyState(button, typeof(UIElement), "IsMouseOver", true);
            var wash = (Border)menu.Template.FindName("MenuWash", menu);
            var outline = (Border)menu.Template.FindName("MenuHighlight", menu);
            var face = (Border)button.Template.FindName("Face", button);
            var expectedWash = Color.FromArgb(69, expected.R, expected.G, expected.B);
            Require(
                wash.Visibility == Visibility.Visible && ColorOf(wash.Background) == expectedWash &&
                ColorOf(outline.BorderBrush) == expected && ColorOf(face.Background) == expectedWash &&
                ColorOf(face.BorderBrush) == expected, name + " did not share the exact menu wash and outline.");

            if (name is "Rename" or "Copy" or "Move" or "Create link")
            {
                var contextButton = (Button)actionButton.Invoke(window, [name, (Action)(() => { }), context])!;
                contextButton.SetValue(ActionHighlight.HighContrastProperty, false);
                contextButton.ApplyTemplate();
                SetReadOnlyState(contextButton, typeof(UIElement), "IsMouseOver", true);
                var contextFace = (Border)contextButton.Template.FindName("Face", contextButton);
                Require(ColorOf(contextFace.Background) == expectedWash && ColorOf(contextFace.BorderBrush) == expected,
                    name + " lost its highlight in the context action strip.");
            }

            SetReadOnlyState(button, typeof(ButtonBase), "IsPressed", true);
            Require(ColorOf(face.Background) == Color.FromArgb(103, expected.R, expected.G, expected.B) &&
                ColorOf(face.BorderBrush) == expected, name + " did not retain its accent while pressed.");
            SetReadOnlyState(button, typeof(ButtonBase), "IsPressed", false);
            NeonChrome.SetSelected(button, true);
            Require(ColorOf(face.Background) == Color.FromArgb(103, expected.R, expected.G, expected.B) &&
                ColorOf(face.BorderBrush) == expected, name + " did not keep its icon accent while selected.");
            NeonChrome.SetSelected(button, false);
            SetReadOnlyState(button, typeof(UIElement), "IsKeyboardFocused", true);
            Require(ReferenceEquals(face.BorderBrush, application.Resources["FylrThemeWindowFocus"]),
                name + " hover hid its keyboard focus outline.");
            SetReadOnlyState(button, typeof(UIElement), "IsKeyboardFocused", false);

            menu.SetValue(ActionHighlight.HighContrastProperty, true);
            button.SetValue(ActionHighlight.HighContrastProperty, true);
            Require(ReferenceEquals(wash.Background, genericHover) && ReferenceEquals(outline.BorderBrush, genericEdge) &&
                ReferenceEquals(face.Background, genericHover) && ReferenceEquals(face.BorderBrush, genericEdge),
                name + " overrode shared high contrast styling.");
        }
        Console.WriteLine("PASS: semantic context actions and buttons share distinct washes and outlines and retain keyboard focus, selection and high contrast.");

        if (SystemParameters.HighContrast) return;
        var toolbarItems = new[] { ("\uE72B", "Back"), ("\uE74A", "Up"), ("\uE80F", "Home"), ("\uE713", "Settings") };
        var tones = new HashSet<Color>();
        foreach (var (glyph, title) in toolbarItems)
        {
            var button = (Button)iconButton.Invoke(null, [glyph, title, (Action)(() => { }), null])!;
            button.Style = buttonStyle;
            button.ApplyTemplate();
            var mark = (NavigationArtwork.ArtworkImage)button.Content;
            Require(mark.Source is DrawingImage { Drawing: DrawingGroup { Children.Count: > 2 } } && mark.ActiveAccent is { },
                title + " has no detailed color artwork.");
            var accent = mark.ActiveAccent!.Value;
            tones.Add(accent);
            SetReadOnlyState(button, typeof(UIElement), "IsMouseOver", true);
            var face = (Border)button.Template.FindName("Face", button);
            Require(ColorOf(face.BorderBrush) == accent, title + " does not hover in its artwork color.");
            var picture = mark.Source;
            button.Resources["FylrMonochromeCommands"] = true;
            Require(mark.UseMonochrome && !ReferenceEquals(mark.Source, picture) && !ActionHighlight.GetHasAccent(button),
                title + " did not adopt the system command styling when requested.");
            button.Resources["FylrMonochromeCommands"] = false;
            Require(!mark.UseMonochrome && ReferenceEquals(mark.Source, picture) && ActionHighlight.GetHasAccent(button),
                title + " did not restore its detailed artwork and accent.");
        }
        Require(tones.Count == toolbarItems.Length, "The sampled navigation and tool buttons all need their own representative tone.");
        Console.WriteLine("PASS: detailed toolbar icons share their color with their state styling and switch to system command styling at runtime.");
    }

    internal static void SetReadOnlyState(DependencyObject control, Type owner, string name, bool value)
    {
        var key = (DependencyPropertyKey)owner.GetField(name + "PropertyKey", Static)!.GetValue(null)!;
        control.SetValue(key, value);
    }

    static Color? ColorOf(Brush brush) => (brush as SolidColorBrush)?.Color;

    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    static bool Uses(Trigger trigger, string target, DependencyProperty property, string key) =>
        trigger.Setters.OfType<Setter>().Any(setter => setter.TargetName == target && setter.Property == property &&
            setter.Value is DynamicResourceExtension resource && Equals(resource.ResourceKey, key));

    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("PASS: " + message);
    }
}
