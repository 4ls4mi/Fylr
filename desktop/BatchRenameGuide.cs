using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Fylr;

// The words of Batch rename: the short guide ("How it works"), the one-line help of every Advanced step, and the
// name pieces a template understands. Short sentences, one idea per line, examples instead of explanations.
sealed partial class FylrWindow
{
    static readonly string[] RenameGuideSteps =
    [
        "Pick a card. Each card is one way to rename.",
        "Fill in the small boxes, if the card has any.",
        "Look at the list. It shows each old name and its new name.",
        "Press Rename."
    ];

    static readonly string[] RenameGuideFacts =
    [
        "Nothing changes until you press Rename.",
        "Wrong result? Press Ctrl+Z. Every old name comes back.",
        "A line with ✕ means that name cannot be used. Rename stays off until it is fixed.",
        "The ending of a file (.jpg, .docx) is kept, unless the card is about endings.",
        "Point at a card to watch what it does.",
        "Use the same set-up often? Press “Save as my preset”. It appears at the top under My presets.",
        "Keyboard: arrow keys move between cards. Enter picks one. Esc closes."
    ];

    static readonly string[] RenameGuideAdvanced =
    [
        "Advanced lets you use several steps, one after the other.",
        "Example: first “Remove text”, then “Change case”, then “Add a date”.",
        "Steps run from top to bottom. Use the arrows to change the order.",
        "Open Advanced after picking a card to start from that card's steps.",
        "In a name template, these pieces are swapped for real values:"
    ];

    // Piece, what it means, an example of what it becomes.
    static readonly (string Piece, string Means, string Example)[] RenamePieces =
    [
        ("{name}", "the old name", "Beach"),
        ("{n}", "a number that counts up", "1, 2, 3"),
        ("{n:3}", "the number with 3 digits", "001, 002"),
        ("{parent}", "the folder's name", "Holiday"),
        ("{modified}", "the date the file was changed", "2024-07-14"),
        ("{created}", "the date the file was made", "2024-07-12"),
        ("{taken}", "the date the photo was taken", "2024-07-10"),
        ("{today}", "today's date", "2026-12-11"),
        ("{modified:dd-MM-yyyy}", "a date in your own style", "14-07-2024"),
        ("{ext}", "the ending, without the dot", "jpg"),
        ("{track}", "the song's track number", "1"),
        ("{track:2}", "the track number with 2 digits", "01"),
        ("{title}", "the song's title", "Blue Sky"),
        ("{artist}", "the song's artist", "Queen"),
        ("{album}", "the song's album", "Greatest Hits")
    ];

    static string RuleHelp(RuleKind kind) => kind switch
    {
        RuleKind.Template => "Build the whole name from pieces. Click a piece to add it.",
        RuleKind.Replace => "Find some text and put other text in its place.",
        RuleKind.Case => "Change big and small letters.",
        RuleKind.Insert => "Add your text to each name.",
        RuleKind.Remove => "Take letters or numbers out of each name.",
        RuleKind.Clean => "Fix spaces, underscores and accents.",
        RuleKind.Date => "Add a date to each name.",
        RuleKind.Swap => "Cut the name at a sign and swap the two parts.",
        _ => "Change the ending after the last dot."
    };

    // A ready-to-run example for one Advanced step, used by its demo.
    static RenameRule RuleExample(RuleKind kind) => kind switch
    {
        RuleKind.Template => Step(RuleKind.Template, "Trip {n:2} {name}", i1: 1, i2: 1, i3: 1),
        RuleKind.Replace => Step(RuleKind.Replace, "IMG_", "Photo "),
        RuleKind.Case => Step(RuleKind.Case, mode: 1),
        RuleKind.Insert => Step(RuleKind.Insert, "New ", mode: 0),
        RuleKind.Remove => Step(RuleKind.Remove, mode: 5),
        RuleKind.Clean => Step(RuleKind.Clean, mode: 1, f1: true),
        RuleKind.Date => Step(RuleKind.Date, "yyyy-MM-dd", " ", 0, 0),
        RuleKind.Swap => Step(RuleKind.Swap, " "),
        _ => Step(RuleKind.Extension, "txt", mode: 0)
    };

    // The "video" box: a heading, the looping demo, and one line that says what happens.
    (Border Panel, Action<string, string, IReadOnlyList<(string Before, string After)>> Show) RenameDemoPanel()
    {
        var heading = Text("", 12, Muted, FontWeights.SemiBold);
        var demo = new RenameDemoView(Ink, Muted, Violet) { Margin = new Thickness(0, 6, 0, 4) };
        var caption = Text("", 12, Muted);
        caption.TextWrapping = TextWrapping.Wrap;
        caption.TextTrimming = TextTrimming.None;
        var stack = new StackPanel();
        stack.Children.Add(heading);
        stack.Children.Add(demo);
        stack.Children.Add(caption);
        var panel = new Border { Child = stack, CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1), Padding = new Thickness(13, 10, 13, 10) };
        panel.SetResourceReference(Border.BackgroundProperty, "FylrFieldFill");
        panel.SetResourceReference(Border.BorderBrushProperty, "FylrFieldEdge");
        AutomationProperties.SetAutomationId(demo, "RenameDemo");
        return (panel, (title, line, pairs) =>
        {
            heading.Text = (RenameDemoView.Animated ? "Watch: " : "Example: ") + title;
            caption.Text = line;
            demo.Show(pairs);
        });
    }

    static Style? renameCardStyle;

    // The soft card used for presets: a fine edge, a wash when pointed at, the selection colour when picked.
    static Style RenameCardStyle()
    {
        if (renameCardStyle != null) return renameCardStyle;
        var card = new FrameworkElementFactory(typeof(Border), "Card");
        card.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
        card.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        card.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        card.SetValue(UIElement.SnapsToDevicePixelsProperty, true);
        card.SetResourceReference(Border.BackgroundProperty, "FylrPickerActionFill");
        card.SetResourceReference(Border.BorderBrushProperty, "FylrChromeEdge");
        card.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var template = new ControlTemplate(typeof(ToggleButton)) { VisualTree = card };
        Trigger When(DependencyProperty property, string? fill, string edge)
        {
            var trigger = new Trigger { Property = property, Value = true };
            if (fill != null) trigger.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension(fill), "Card"));
            trigger.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension(edge), "Card"));
            return trigger;
        }
        template.Triggers.Add(When(UIElement.IsMouseOverProperty, "FylrItemHover", "FylrItemHoverEdge"));
        template.Triggers.Add(When(ToggleButton.IsCheckedProperty, "FylrItemSelected", "FylrItemSelectedEdge"));
        template.Triggers.Add(When(UIElement.IsKeyboardFocusedProperty, null, "FylrThemeWindowFocus"));
        var style = new Style(typeof(ToggleButton));
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        style.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(11, 7, 10, 8)));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        style.Setters.Add(new Setter(FrameworkElement.CursorProperty, Cursors.Hand));
        style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 0, 7, 7)));
        style.Seal();
        return renameCardStyle = style;
    }

    // Title, one line about it, and a real "old name → new name" example.
    ToggleButton RenameCard(string title, string about, (string Before, string After)? example, string automationId, bool twoLines = true)
    {
        var body = new StackPanel();
        body.Children.Add(Text(title, 13, Ink, FontWeights.SemiBold));
        var line = Text(about, 11.5, Muted);
        line.TextWrapping = TextWrapping.Wrap;
        line.TextTrimming = TextTrimming.None;
        line.Margin = new Thickness(0, 2, 0, 0);
        body.Children.Add(line);
        if (example is { } pair)
        {
            var sample = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 5, 0, 0), Foreground = Faint };
            AppTypography.SetBaseSize(sample, 11.5);
            sample.Inlines.Add(new Run(pair.Before));
            if (twoLines) sample.Inlines.Add(new LineBreak());
            sample.Inlines.Add(new Run(twoLines ? "→ " : "  →  "));
            sample.Inlines.Add(new Run(pair.After) { Foreground = Violet, FontWeight = FontWeights.SemiBold });
            body.Children.Add(sample);
        }
        // A radio button, so one card is picked at a time and assistive tools can select it.
        var card = new RadioButton { Content = body, Style = RenameCardStyle() };
        // Enter picks the card, like Space does.
        KeyboardNavigation.SetAcceptsReturn(card, true);
        AutomationProperties.SetAutomationId(card, automationId);
        AutomationProperties.SetName(card, title);
        AutomationProperties.SetHelpText(card, about + (example is { } shown ? " Example: " + shown.Before + " becomes " + shown.After + "." : ""));
        return card;
    }

    // Arrow keys walk the cards like a grid; Home and End jump to the first and the last.
    static void RenameCardKeys(FrameworkElement area, Func<IReadOnlyList<ToggleButton>> cards) => area.PreviewKeyDown += (_, e) =>
    {
        if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End) || Keyboard.FocusedElement is not ToggleButton focused) return;
        var all = cards().Where(card => card.IsVisible).ToList();
        var at = all.IndexOf(focused);
        if (at < 0) return;
        Point Place(ToggleButton card) => card.TranslatePoint(new Point(0, 0), area);
        var from = Place(focused);
        ToggleButton? next = e.Key switch
        {
            Key.Left => at > 0 ? all[at - 1] : null,
            Key.Right => at < all.Count - 1 ? all[at + 1] : null,
            Key.Home => all[0],
            Key.End => all[^1],
            Key.Down => all.Skip(at + 1).Where(card => Place(card).Y > from.Y + 2).OrderBy(card => Place(card).Y).ThenBy(card => Math.Abs(Place(card).X - from.X)).FirstOrDefault(),
            _ => all.Take(at).Where(card => Place(card).Y < from.Y - 2).OrderByDescending(card => Place(card).Y).ThenBy(card => Math.Abs(Place(card).X - from.X)).FirstOrDefault()
        };
        e.Handled = true;
        if (next == null) return;
        next.Focus();
        next.BringIntoView();
    };

    static TextBlock RenameLine(string text, double size, Brush color, double top = 3)
    {
        var line = Text(text, size, color);
        line.TextWrapping = TextWrapping.Wrap;
        line.TextTrimming = TextTrimming.None;
        line.Margin = new Thickness(0, top, 0, 0);
        return line;
    }

    Window? renameGuide;

    // "How it works": the three steps, a few facts, and every card with its example. Pointing at a card plays its demo.
    void OpenRenameGuide(Window owner, string? showId = null)
    {
        if (renameGuide != null) { renameGuide.Activate(); return; }
        var (demoPanel, showDemo) = RenameDemoPanel();
        var help = new StackPanel { Margin = new Thickness(2, 10, 0, 0) };
        var cards = new List<(RenamePreset Preset, ToggleButton Card)>();
        RenamePreset? pinned = null;

        void Play(RenamePreset preset)
        {
            showDemo(preset.Title, preset.About, RenameExample(preset));
            help.Children.Clear();
            foreach (var line in preset.Help) help.Children.Add(RenameLine("•  " + line, 12.5, Ink, 4));
        }

        var page = new StackPanel { Margin = new Thickness(20, 16, 14, 18) };
        page.Children.Add(Text("Rename many files at once", 17, Ink, FontWeights.SemiBold));
        for (var index = 0; index < RenameGuideSteps.Length; index++)
            page.Children.Add(RenameLine((index + 1) + ".  " + RenameGuideSteps[index], 13, Ink, index == 0 ? 10 : 5));
        var good = Text("Good to know", 13.5, Ink, FontWeights.SemiBold);
        good.Margin = new Thickness(0, 18, 0, 3);
        page.Children.Add(good);
        foreach (var fact in RenameGuideFacts) page.Children.Add(RenameLine("•  " + fact, 12.5, Muted, 4));

        var all = Text("What each card does", 13.5, Ink, FontWeights.SemiBold);
        all.Margin = new Thickness(0, 20, 0, 0);
        page.Children.Add(all);
        page.Children.Add(RenameLine("Point at a card, or pick it, to watch it on the right.", 12.5, Muted));
        foreach (var group in RenameGroups)
        {
            var heading = Text(group, 12.5, Muted, FontWeights.SemiBold);
            heading.Margin = new Thickness(0, 14, 0, 6);
            page.Children.Add(heading);
            foreach (var preset in RenamePresets.Where(preset => preset.Group == group))
            {
                var card = RenameCard(preset.Title, preset.About, RenameExample(preset)[0], "RenameGuideCard:" + preset.Id, twoLines: false);
                card.Padding = new Thickness(11, 6, 11, 7);
                card.Margin = new Thickness(0, 0, 0, 5);
                var chosen = preset;
                card.Checked += (_, _) => { pinned = chosen; foreach (var other in cards) if (other.Preset != chosen) other.Card.IsChecked = false; Play(chosen); };
                card.MouseEnter += (_, _) => Play(chosen);
                card.GotKeyboardFocus += (_, _) => Play(chosen);
                card.MouseLeave += (_, _) => { if (pinned != null) Play(pinned); };
                cards.Add((preset, card));
                page.Children.Add(card);
            }
        }

        var advanced = Text("Advanced", 13.5, Ink, FontWeights.SemiBold);
        advanced.Margin = new Thickness(0, 20, 0, 3);
        page.Children.Add(advanced);
        foreach (var line in RenameGuideAdvanced) page.Children.Add(RenameLine("•  " + line, 12.5, Muted, 4));
        var pieces = new Grid { Margin = new Thickness(12, 8, 0, 0) };
        pieces.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pieces.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pieces.ColumnDefinitions.Add(new ColumnDefinition());
        for (var index = 0; index < RenamePieces.Length; index++)
        {
            pieces.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var piece = Text(RenamePieces[index].Piece, 12.5, Violet, FontWeights.SemiBold);
            var means = Text(RenamePieces[index].Means, 12.5, Ink);
            var example = Text(RenamePieces[index].Example, 12.5, Muted);
            piece.Margin = new Thickness(0, 3, 16, 3);
            means.Margin = new Thickness(0, 3, 16, 3);
            At(pieces, piece, index, 0);
            At(pieces, means, index, 1);
            At(pieces, example, index, 2);
        }
        page.Children.Add(pieces);

        var scroll = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        RenameCardKeys(page, () => cards.Select(entry => entry.Card).ToList());
        KeyboardNavigation.SetTabNavigation(page, KeyboardNavigationMode.Once);
        var side = new StackPanel { Margin = new Thickness(6, 18, 20, 16) };
        side.Children.Add(demoPanel);
        side.Children.Add(help);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(370) });
        grid.Children.Add(scroll);
        At(grid, side, 0, 1);

        var footer = new DockPanel();
        var close = PickerAction("", "Got it", () => renameGuide?.Close());
        close.IsCancel = true;
        close.IsDefault = true;
        Put(footer, close, Dock.Right);
        footer.Children.Add(RenameLine("Nothing is renamed from this window.", 12.5, Muted, 0));
        var content = new DockPanel();
        Put(content, PickerBand(footer, "FylrPickerFooterFill", new Thickness(0, 1, 0, 0), Box(16, 10)), Dock.Bottom);
        Put(content, grid);
        renameGuide = PickerWindow("Batch rename · How it works", content, Math.Min(900, SystemParameters.WorkArea.Width * .9), Math.Min(700, SystemParameters.WorkArea.Height * .88), owner, resizable: true);
        renameGuide.Closed += (_, _) => renameGuide = null;
        renameGuide.ShowActivated = !visualTest;
        var first = cards.FirstOrDefault(entry => entry.Preset.Id == showId);
        if (first.Card != null) { pinned = first.Preset; first.Card.IsChecked = true; }
        Play(pinned ?? RenamePresets[0]);
        renameGuide.Show();
        if (first.Card != null) first.Card.BringIntoView();
    }
}
