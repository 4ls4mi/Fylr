using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace Fylr;

sealed partial class FylrWindow
{
    static readonly int?[] TooltipDelays = [null, 0, 250, 500, 750, 1000, 1500, 2000, 2500, 3000];
    static readonly DependencyProperty TooltipDelayProperty =
        DependencyProperty.Register("TooltipDelay", typeof(int?), typeof(FylrWindow), new PropertyMetadata(null));

    static FylrWindow()
    {
        // Set the timing when the hover starts, before WPF schedules the tooltip.
        EventManager.RegisterClassHandler(typeof(FrameworkElement), Mouse.MouseEnterEvent,
            new MouseEventHandler((sender, _) => BindTooltipDelay(sender)));
    }

    static void BindTooltipDelay(object sender)
    {
        if (sender is not FrameworkElement { ToolTip: not null } owner ||
            owner.ReadLocalValue(ToolTipService.InitialShowDelayProperty) != DependencyProperty.UnsetValue)
            return;

        var window = GetWindow(owner) as FylrWindow ?? Application.Current?.MainWindow as FylrWindow;
        if (window == null) return;
        BindingOperations.SetBinding(owner, ToolTipService.InitialShowDelayProperty, new Binding
        {
            Source = window,
            Path = new PropertyPath("(0)", TooltipDelayProperty),
            TargetNullValue = ToolTipService.GetInitialShowDelay(owner)
        });
    }

    int? ChosenTooltipDelay => prefs.TooltipDelayMilliseconds is { } milliseconds ? Math.Clamp(milliseconds, 0, 3000) : null;

    void InitializeTooltipOptions() => SetValue(TooltipDelayProperty, ChosenTooltipDelay);

    void FillTooltipOptions(StackPanel appearance)
    {
        var current = ChosenTooltipDelay;
        var change = Capsule("\uE946", TooltipDelayLabel(current), () => { });
        change.HorizontalAlignment = HorizontalAlignment.Left;
        SetDropdown(change, TooltipDelays.Select(delay => CheckedMenu(TooltipDelayLabel(delay), current == delay, () =>
        {
            prefs.TooltipDelayMilliseconds = delay;
            InitializeTooltipOptions();
            Save();
            RenderContent();
        })));
        appearance.Children.Add(SettingCard("Tooltips", "Initial hover delay for Fylr tooltips.", change));
    }

    static string TooltipDelayLabel(int? milliseconds) => milliseconds switch
    {
        null => "Default timing",
        0 => "Immediately",
        _ => $"{milliseconds} ms"
    };
}
