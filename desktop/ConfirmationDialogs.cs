using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Fylr;

// The tone picks the colour of a dialog's icon: the accent for questions and notes, amber for warnings, red for
// destructive choices and errors, green for success.
enum DialogTone { Accent, Warning, Danger, Success }

// Fylr's one dialog style: the themed picker window (rounded, Mica or the theme surface, follows light, dark and the
// Windows appearance), a card with the icon in its semantic colour, a heading and message, optional details that fold
// open, and the actions in the footer band. Enter takes the default button and Esc cancels.
sealed partial class FylrWindow
{
    bool ConfirmAction(string title, string subject, string detail, string action, string glyph,
        bool destructive = false, ImageSource? artwork = null, bool primaryIsDefault = false, Window? owner = null,
        string? details = null, DialogTone? tone = null)
    {
        var body = ConfirmationText(subject, detail, glyph, destructive, artwork, details, tone);
        PlayFeedback(FeedbackCue.Question);
        var accepted = ActionDialog(title, body, action, glyph, destructive, artwork: artwork, primaryIsDefault: primaryIsDefault,
            owner: owner).ShowDialog() == true;
        if (!accepted) PlayFeedback(FeedbackCue.Cancel);
        return accepted;
    }

    void ShowActionMessage(string title, string message, string detail = "", DialogTone tone = DialogTone.Accent,
        string? details = null, Window? owner = null)
    {
        PlayFeedback(tone is DialogTone.Warning or DialogTone.Danger ? FeedbackCue.Error : FeedbackCue.Question);
        var glyph = tone switch { DialogTone.Warning => "", DialogTone.Danger => "", DialogTone.Success => "", _ => "" };
        var body = ConfirmationText(message, detail, glyph, details: details, tone: tone);
        ActionDialog(title, body, "OK", "", acknowledgeOnly: true, owner: owner).ShowDialog();
    }

    // A one-line question with a text field. validate returns why the text cannot be used, shown under the field,
    // or null to accept it; the dialog stays open until the text is accepted or the user cancels.
    string? Prompt(string title, string message, string initial, string confirm = "Save", string glyph = "",
        Func<string, string?>? validate = null, Window? owner = null, string detail = "")
    {
        var content = new StackPanel();
        // The icon takes the colour the same action has in Fylr's menus (Rename violet, folders amber, ...).
        var iconTone = MenuActionAppearance(confirm).Tone ?? MenuActionAppearance(title).Tone;
        content.Children.Add(ConfirmationText(message, detail, glyph, iconColor: iconTone));
        var box = PickerField(message, initial);
        box.Margin = new Thickness(0, 12, 0, 0);
        content.Children.Add(box);
        var problem = Text("", 12, ThemeColors.TextBrush("#FF6478", "#FF6478"));
        problem.TextWrapping = TextWrapping.Wrap;
        problem.TextTrimming = TextTrimming.None;
        problem.Margin = new Thickness(2, 7, 0, 0);
        problem.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(problem, AutomationLiveSetting.Assertive);
        content.Children.Add(problem);
        box.TextChanged += (_, _) => problem.Visibility = Visibility.Collapsed;
        bool Accept()
        {
            if (validate?.Invoke(box.Text) is not { Length: > 0 } reason) return true;
            problem.Text = reason;
            problem.Visibility = Visibility.Visible;
            PlayFeedback(FeedbackCue.Error);
            box.Focus();
            return false;
        }
        var dialog = ActionDialog(title, content, confirm, glyph, primaryIsDefault: true, canAccept: Accept, owner: owner);
        dialog.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return dialog.ShowDialog() == true ? box.Text : null;
    }

    static string ToneColor(DialogTone tone) => tone switch
    {
        DialogTone.Warning => "#FFC34F",
        DialogTone.Danger => "#FF6478",
        DialogTone.Success => "#42E6A0",
        _ => ""
    };

    FrameworkElement ConfirmationText(string subject, string detail, string glyph, bool destructive = false, ImageSource? artwork = null,
        string? details = null, DialogTone? tone = null, string? iconColor = null)
    {
        var shade = ToneColor(tone ?? (destructive ? DialogTone.Danger : DialogTone.Accent));
        var color = shade.Length > 0 ? ThemeColors.IconBrush(shade, shade) :
            iconColor != null ? ThemeColors.IconBrush(iconColor, iconColor) : ThemeColors.IconBrush(prefs.AccentColor, prefs.AccentColor);
        var summary = Horizontal();
        UIElement icon = artwork != null ? new Image { Source = artwork, Width = 28, Height = 28 } : Glyph(glyph, 21, color);
        var marker = Pill(icon, ColoredWash(color, 37), 9, outline: ColoredWash(color, 110));
        marker.Width = marker.Height = 42;
        marker.Margin = new Thickness(0, 0, 13, 0);
        marker.VerticalAlignment = VerticalAlignment.Top;
        Put(summary, marker);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var heading = Text(subject, 16, Ink, FontWeights.SemiBold);
        heading.TextTrimming = TextTrimming.None;
        heading.TextWrapping = TextWrapping.Wrap;
        text.Children.Add(heading);
        if (!string.IsNullOrEmpty(detail))
        {
            var explanation = Text(detail, 13, Muted);
            explanation.TextTrimming = TextTrimming.None;
            explanation.TextWrapping = TextWrapping.Wrap;
            explanation.Margin = new Thickness(0, 6, 0, 0);
            text.Children.Add(explanation);
        }
        if (!string.IsNullOrEmpty(details))
        {
            var more = new TextBox
            {
                Text = details, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0),
                Background = Brushes.Transparent, Foreground = Muted, Padding = new Thickness(10, 2, 10, 9), MaxHeight = 160,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            AppTypography.SetBaseSize(more, 12);
            var expander = new Expander
            {
                Header = Text("Details", 12, Ink, FontWeights.SemiBold), Content = more, Margin = new Thickness(0, 10, 0, 0),
                Style = (Style)FindResource("FylrSettingsExpander")
            };
            AutomationProperties.SetName(expander, "Details");
            text.Children.Add(expander);
        }
        Put(summary, text);
        return Pill(summary, CardSurface, 10, new Thickness(14), Edge);
    }

    Window ActionDialog(string title, FrameworkElement body, string action, string glyph, bool destructive = false,
        ImageSource? artwork = null, bool acknowledgeOnly = false, bool primaryIsDefault = false, Func<bool>? canAccept = null,
        bool compact = false, Window? owner = null, double? bodyHeight = null)
    {
        var content = new DockPanel();
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var footer = PickerBand(actions, "FylrPickerFooterFill", new Thickness(0, 1, 0, 0), compact ? Box(10, 6) : Box(16, 10));
        Put(content, footer, Dock.Bottom);
        Put(content, new ScrollViewer
        {
            Content = body, Margin = new Thickness(compact ? 10 : 17),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = bodyHeight.HasValue ? Math.Min(bodyHeight.Value, SystemParameters.WorkArea.Height * .7) :
                compact ? Math.Min(410, SystemParameters.WorkArea.Height * .62) : Math.Min(330, SystemParameters.WorkArea.Height * .52)
        });

        var width = Math.Min(compact ? 420 : 510, SystemParameters.WorkArea.Width * .95);
        var dialog = compact
            ? BuildPickerWindow(title, content, width, 220, owner ?? this, resizable: false, nativeOwner: IntPtr.Zero,
                showTitleIcon: false, independent: false, compactCaption: true)
            : PickerWindow(title, content, width, 220, owner ?? this, resizable: false);
        dialog.SizeToContent = SizeToContent.Height;
        if (artwork != null) dialog.Icon = artwork;
        var accept = CreateButton(glyph, action, () =>
        {
            if (canAccept?.Invoke() != false) dialog.DialogResult = true;
        });
        if (!compact) accept.Padding = Box(12, 7);
        accept.SetResourceReference(BackgroundProperty, "FylrPickerPrimaryFill");
        if (destructive)
        {
            var tone = ThemeColors.IconBrush("#FF6478", "#FF6478");
            accept.BorderBrush = ColoredWash(tone, 170);
            accept.Background = ColoredWash(tone, 68);
        }

        Button focused = accept;
        if (!acknowledgeOnly)
        {
            var cancel = CreateButton("", "Cancel", () => dialog.DialogResult = false);
            cancel.IsCancel = true;
            cancel.IsDefault = !primaryIsDefault;
            cancel.Margin = new Thickness(0, 0, 8, 0);
            actions.Children.Add(cancel);
            if (!primaryIsDefault) focused = cancel;
        }
        accept.IsDefault = acknowledgeOnly || primaryIsDefault;
        accept.IsCancel = acknowledgeOnly;
        if (destructive && primaryIsDefault)
        {
            var accent = ThemeColors.TextBrush("#FF6478", "#FF6478");
            var ring = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1.5),
                BorderBrush = accent, Padding = new Thickness(2), Child = accept };
            actions.Children.Add(ring);
            accept.IsKeyboardFocusWithinChanged += (_, _) => ring.BorderBrush =
                accept.IsKeyboardFocusWithin ? accent : Brushes.Transparent;
            FocusManager.SetFocusedElement(dialog, accept);
        }
        else actions.Children.Add(accept);
        dialog.Loaded += (_, _) => focused.Focus();
        return dialog;

        Button CreateButton(string icon, string label, Action click) =>
            compact ? ItemPropertyAction(icon, label, click) : PickerAction(icon, label, click);
    }
}
