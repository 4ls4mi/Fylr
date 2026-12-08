using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    bool ConfirmAction(string title, string subject, string detail, string action, string glyph,
        bool destructive = false, ImageSource? artwork = null, bool primaryIsDefault = false)
    {
        var body = ConfirmationText(subject, detail, glyph, destructive, artwork);
        PlayFeedback(FeedbackCue.Question);
        var accepted = ActionDialog(title, body, action, glyph, destructive, artwork: artwork, primaryIsDefault: primaryIsDefault).ShowDialog() == true;
        if (!accepted) PlayFeedback(FeedbackCue.Cancel);
        return accepted;
    }

    void ShowActionMessage(string title, string message)
    {
        PlayFeedback(FeedbackCue.Question);
        var body = ConfirmationText(message, "", "\uE946");
        ActionDialog(title, body, "OK", "\uE73E", acknowledgeOnly: true).ShowDialog();
    }

    FrameworkElement ConfirmationText(string subject, string detail, string glyph, bool destructive = false, ImageSource? artwork = null)
    {
        var color = destructive ? ThemeColors.IconBrush("#FF6478", "#FF6478") : ThemeColors.IconBrush(prefs.AccentColor, prefs.AccentColor);
        var summary = Horizontal();
        UIElement icon = artwork != null ? new Image { Source = artwork, Width = 28, Height = 28 } : Glyph(glyph, 21, color);
        var marker = Pill(icon, ColoredWash(color, 37), 9, outline: ColoredWash(color, 110));
        marker.Width = marker.Height = 42;
        marker.Margin = new Thickness(0, 0, 13, 0);
        marker.VerticalAlignment = VerticalAlignment.Top;
        Put(summary, marker);

        var text = new StackPanel();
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
        Put(summary, text);
        return Pill(summary, CardSurface, 10, new Thickness(14), Edge);
    }

    Window ActionDialog(string title, FrameworkElement body, string action, string glyph, bool destructive = false,
        ImageSource? artwork = null, bool acknowledgeOnly = false, bool primaryIsDefault = false, Func<bool>? canAccept = null,
        bool compact = false)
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
            MaxHeight = compact ? Math.Min(410, SystemParameters.WorkArea.Height * .62) : Math.Min(330, SystemParameters.WorkArea.Height * .52)
        });

        var width = Math.Min(compact ? 420 : 510, SystemParameters.WorkArea.Width * .95);
        var dialog = compact
            ? BuildPickerWindow(title, content, width, 220, this, resizable: false, nativeOwner: IntPtr.Zero,
                showTitleIcon: false, independent: false, compactCaption: true)
            : PickerWindow(title, content, width, 220, this, resizable: false);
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
            var cancel = CreateButton("\uE711", "Cancel", () => dialog.DialogResult = false);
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
