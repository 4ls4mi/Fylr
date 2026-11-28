using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    bool ConfirmAction(string title, string subject, string detail, string action, string glyph,
        bool destructive = false, ImageSource? artwork = null)
    {
        var body = ConfirmationText(subject, detail, glyph, destructive, artwork);
        return ActionDialog(title, body, action, glyph, destructive, artwork: artwork).ShowDialog() == true;
    }

    void ShowActionMessage(string title, string message)
    {
        var body = ConfirmationText(message, "", "\uE946");
        ActionDialog(title, body, "OK", "\uE73E", acknowledgeOnly: true).ShowDialog();
    }

    FrameworkElement ConfirmationText(string subject, string detail, string glyph, bool destructive = false, ImageSource? artwork = null)
    {
        var color = destructive ? ThemeColors.IconBrush("#FFA8BE", "#FFA8BE") : Violet;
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
        ImageSource? artwork = null, bool acknowledgeOnly = false, bool primaryIsDefault = false)
    {
        var content = new DockPanel();
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var footer = PickerBand(actions, "FylrPickerFooterFill", new Thickness(0, 1, 0, 0), Box(16, 10));
        Put(content, footer, Dock.Bottom);
        Put(content, new ScrollViewer
        {
            Content = body, Margin = new Thickness(17),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = Math.Min(330, SystemParameters.WorkArea.Height * .52)
        });

        var dialog = PickerWindow(title, content, Math.Min(510, SystemParameters.WorkArea.Width * .95), 220, this, resizable: false);
        dialog.SizeToContent = SizeToContent.Height;
        if (artwork != null) dialog.Icon = artwork;
        var accept = PickerAction(glyph, action, () => dialog.DialogResult = true);
        accept.Padding = Box(12, 7);
        accept.SetResourceReference(BackgroundProperty, "FylrPickerPrimaryFill");
        if (destructive)
        {
            var tone = ThemeColors.IconBrush("#FFA8BE", "#FFA8BE");
            accept.BorderBrush = ColoredWash(tone, 170);
            accept.Background = ColoredWash(tone, 68);
        }

        Button focused = accept;
        if (!acknowledgeOnly)
        {
            var cancel = PickerAction("\uE711", "Cancel", () => dialog.DialogResult = false);
            cancel.IsCancel = true;
            cancel.IsDefault = !primaryIsDefault;
            cancel.Margin = new Thickness(0, 0, 8, 0);
            actions.Children.Add(cancel);
            if (!primaryIsDefault) focused = cancel;
        }
        accept.IsDefault = acknowledgeOnly || primaryIsDefault;
        accept.IsCancel = acknowledgeOnly;
        actions.Children.Add(accept);
        dialog.Loaded += (_, _) => focused.Focus();
        return dialog;
    }
}
