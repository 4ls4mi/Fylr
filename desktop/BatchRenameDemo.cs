using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace Fylr;

// The small looping "video" in Batch rename. It is given sample names and what the rename engine makes of them, and
// plays each old name being edited into its new name: the part that changes lights up, is rubbed out, and the new
// part is typed in. Nothing is drawn by hand per preset, so the demo always shows what the preset really does.
// With Windows animations turned off it shows a still "old name → new name" list instead.
sealed class RenameDemoView : FrameworkElement
{
    readonly record struct Row(string Head, string Old, string New, string Tail);

    const double RowHeight = 27, Loop = 5.2, Stagger = .16;
    const double LightAt = .7, EraseAt = 1.35, TypeAt = 2.0, HoldAt = 2.95, FadeAt = 4.5;

    readonly Brush ink, muted, accent;
    readonly Stopwatch clock = new();
    readonly DispatcherTimer timer;
    Row[] rows = [];

    internal RenameDemoView(Brush ink, Brush muted, Brush accent)
    {
        this.ink = ink;
        this.muted = muted;
        this.accent = accent;
        Focusable = false;
        SnapsToDevicePixels = true;
        AppTypography.SetBaseSize(this, 13);
        timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        timer.Tick += (_, _) => InvalidateVisual();
        Loaded += (_, _) => Refresh();
        Unloaded += (_, _) => timer.Stop();
        IsVisibleChanged += (_, _) => Refresh();
    }

    // Still pictures when Windows animations are off (Settings > Accessibility > Visual effects) or in high contrast.
    internal static bool Animated => SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

    internal int RowCount => rows.Length;

    internal void Show(IReadOnlyList<(string Before, string After)> pairs)
    {
        var next = pairs.Select(pair => Split(pair.Before, pair.After)).ToArray();
        if (next.SequenceEqual(rows)) return;
        rows = next;
        AutomationProperties.SetName(this, "Example: " + string.Join("; ", pairs.Select(pair => pair.Before + " becomes " + pair.After)));
        clock.Restart();
        InvalidateMeasure();
        Refresh();
    }

    void Refresh()
    {
        var run = Animated && IsLoaded && IsVisible && rows.Any(row => row.Old != row.New);
        if (run) { if (!clock.IsRunning) clock.Restart(); timer.Start(); }
        else timer.Stop();
        InvalidateVisual();
    }

    // The old and new names share a start and an end; what is between them is the part that changes.
    static Row Split(string before, string after)
    {
        var head = 0;
        while (head < before.Length && head < after.Length && before[head] == after[head]) head++;
        var tail = 0;
        while (tail < before.Length - head && tail < after.Length - head && before[^(tail + 1)] == after[^(tail + 1)]) tail++;
        // The ending (.jpg) may stay put, but one stray letter that happens to match is not a shared part.
        var ending = System.IO.Path.GetExtension(before).Length;
        if (head == 1 && before.Length > 1 && after.Length > 1) head = 0;
        if (tail == ending + 1 && System.IO.Path.GetExtension(after).Length == ending && before.Length - head > tail && after.Length - head > tail) tail = ending;
        return new(before[..head], before[head..(before.Length - tail)], after[head..(after.Length - tail)], before[(before.Length - tail)..]);
    }

    protected override Size MeasureOverride(Size available) =>
        new(double.IsInfinity(available.Width) ? 360 : available.Width, Math.Max(1, rows.Length) * RowHeight + 6);

    FormattedText Line(string text, Brush brush, bool strong = false) => new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
        new Typeface(TextElement.GetFontFamily(this), FontStyles.Normal, strong ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal),
        TextElement.GetFontSize(this), brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override void OnRender(DrawingContext context)
    {
        var time = clock.Elapsed.TotalSeconds % Loop;
        var moving = Animated && timer.IsEnabled;
        for (var index = 0; index < rows.Length; index++)
        {
            var top = 3 + index * RowHeight;
            context.PushClip(new RectangleGeometry(new Rect(0, top, Math.Max(0, ActualWidth), RowHeight)));
            if (moving) DrawMoving(context, rows[index], top, time - index * Stagger);
            else DrawStill(context, rows[index], top);
            context.Pop();
        }
    }

    void DrawStill(DrawingContext context, Row row, double top)
    {
        var x = 2d;
        x = Draw(context, row.Head + row.Old + row.Tail, muted, x, top);
        if (row.Old == row.New) return;
        x = Draw(context, "  →  ", muted, x, top);
        x = Draw(context, row.Head, ink, x, top);
        x = Draw(context, row.New, accent, x, top, strong: true, wash: .16);
        Draw(context, row.Tail, ink, x, top);
    }

    void DrawMoving(DrawingContext context, Row row, double top, double time)
    {
        if (row.Old == row.New) { Draw(context, row.Head + row.Old + row.Tail, ink, 2, top); return; }
        // Each row fades in at the start of the loop and out at its end.
        var fade = time < 0 ? 0 : time < .3 ? time / .3 : time > FadeAt ? Math.Max(0, 1 - (time - FadeAt) / .45) : 1;
        context.PushOpacity(fade);
        string middle;
        var wash = 0d;
        var caret = false;
        if (time < LightAt) middle = row.Old;
        else if (time < EraseAt) { middle = row.Old; wash = Math.Min(1, (time - LightAt) / .3) * .2; caret = true; }
        else if (time < TypeAt)
        {
            var kept = row.Old.Length - (int)Math.Ceiling(row.Old.Length * Ease((time - EraseAt) / (TypeAt - EraseAt - .1)));
            middle = row.Old[..Math.Clamp(kept, 0, row.Old.Length)];
            wash = .2;
            caret = true;
        }
        else if (time < HoldAt)
        {
            var typed = (int)Math.Ceiling(row.New.Length * Ease((time - TypeAt) / (HoldAt - TypeAt - .15)));
            middle = row.New[..Math.Clamp(typed, 0, row.New.Length)];
            wash = .2;
            caret = true;
        }
        else { middle = row.New; wash = .2 - Math.Min(1, (time - HoldAt) / 1.2) * .08; }

        var changing = time >= LightAt;
        var x = Draw(context, row.Head, ink, 2, top);
        x = Draw(context, middle, changing ? accent : ink, x, top, strong: time >= TypeAt, wash: wash);
        if (caret && (int)(time * 2.6) % 2 == 0)
        {
            var mark = new Pen(accent, 1.4);
            context.DrawLine(mark, new Point(Math.Round(x) + .5, top + 5), new Point(Math.Round(x) + .5, top + RowHeight - 6));
        }
        Draw(context, row.Tail, ink, x, top);
        context.Pop();
    }

    static double Ease(double amount)
    {
        amount = Math.Clamp(amount, 0, 1);
        return 1 - (1 - amount) * (1 - amount);
    }

    double Draw(DrawingContext context, string text, Brush brush, double x, double top, bool strong = false, double wash = 0)
    {
        if (text.Length == 0) return x;
        var line = Line(text, brush, strong);
        var width = line.WidthIncludingTrailingWhitespace;
        if (wash > 0)
        {
            context.PushOpacity(wash);
            context.DrawRoundedRectangle(brush, null, new Rect(x - 2, top + 3, width + 4, RowHeight - 6), 4, 4);
            context.Pop();
        }
        context.DrawText(line, new Point(x, top + (RowHeight - line.Height) / 2));
        return x + width;
    }
}
