using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace Fylr;

sealed partial class FylrWindow
{
    readonly record struct ShortcutIconChoice(string Path, int Index);
    sealed record ShortcutIconSource(string Name, string Path);

    ShortcutIconChoice? PickShortcutIcon(Window owner, string target, ShortcutIconChoice current)
    {
        const int pageSize = 48;
        var content = new DockPanel { Margin = new Thickness(12) };
        var dialog = PickerWindow("Choose shortcut icon", content, 470, 405, owner, showTitleIcon: false);
        var choices = new List<ShortcutIconSource>
        {
            new("Windows icons", Path.Combine(Environment.SystemDirectory, "imageres.dll")),
            new("Classic Windows icons", Path.Combine(Environment.SystemDirectory, "shell32.dll"))
        };
        if (TryShortcutPath(target, out var targetValue))
            choices.Insert(0, new("Shortcut target", targetValue));
        if (current.Path.Length != 0 && choices.All(choice => !string.Equals(choice.Path, current.Path, StringComparison.OrdinalIgnoreCase)))
            choices.Insert(0, new("Current icon file", current.Path));
        var sources = new ComboBox { DisplayMemberPath = nameof(ShortcutIconSource.Name), ItemsSource = choices,
            Margin = new Thickness(0, 0, 6, 0) };
        sources.SetResourceReference(StyleProperty, "FylrSettingsComboBox");
        AutomationProperties.SetName(sources, "Icon source");
        var sourceRow = Horizontal();
        var browse = PickerAction("\uE838", "Browse…", Browse);
        Put(sourceRow, browse, Dock.Right);
        Put(sourceRow, sources);
        Put(content, sourceRow, Dock.Top);

        var footer = new WrapPanel { Margin = new Thickness(0, 7, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
        ShortcutIconChoice? selected = null;
        void Accept(ShortcutIconChoice choice) { selected = choice; dialog.DialogResult = true; }
        footer.Children.Add(PickerAction("\uE72C", "Use target icon", () => Accept(new("", 0))));
        var cancel = PickerAction("\uE711", "Cancel", dialog.Close);
        cancel.IsCancel = true;
        footer.Children.Add(cancel);
        Put(content, footer, Dock.Bottom);
        var pages = Horizontal();
        pages.Margin = new Thickness(0, 5, 0, 0);
        var previous = IconButton("\uE72B", "Previous icons", () => { });
        var next = IconButton("\uE72A", "More icons", () => { });
        var status = Text("", 12, Muted);
        Put(pages, previous);
        Put(pages, next, Dock.Right);
        Put(pages, status);
        Put(content, pages, Dock.Bottom);
        var icons = new WrapPanel();
        Put(content, new ScrollViewer { Content = icons, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        var offset = 0;
        var request = 0;
        var closed = false;
        dialog.Closed += (_, _) => closed = true;
        previous.Click += (_, _) => { offset = Math.Max(0, offset - pageSize); _ = LoadIcons(); };
        next.Click += (_, _) => { offset += pageSize; _ = LoadIcons(); };
        sources.SelectionChanged += (_, _) => { offset = 0; _ = LoadIcons(); };
        sources.SelectedItem = choices.FirstOrDefault(source => source.Path.Equals(current.Path, StringComparison.OrdinalIgnoreCase)) ?? choices[0];
        return dialog.ShowDialog() == true ? selected : null;

        void Browse()
        {
            string? initial = null;
            if (sources.SelectedItem is ShortcutIconSource source && TryShortcutPath(source.Path, out var path))
                initial = Path.GetDirectoryName(Environment.ExpandEnvironmentVariables(path));
            var file = ChoosePickerPath("Choose an icon file", initial, [("Icon resources", [".ico", ".exe", ".dll", ".icl", ".cpl"])], owner: dialog);
            if (file == null) return;
            var entry = choices.FirstOrDefault(choice => string.Equals(choice.Path, file, StringComparison.OrdinalIgnoreCase));
            if (entry == null)
            {
                entry = new(Path.GetFileName(file), file);
                choices.Add(entry);
                sources.Items.Refresh();
            }
            sources.SelectedItem = entry;
        }

        async Task LoadIcons()
        {
            var attempt = ++request;
            if (sources.SelectedItem is not ShortcutIconSource source) return;
            var first = offset;
            icons.Children.Clear();
            previous.IsEnabled = next.IsEnabled = false;
            status.Text = "Reading icons…";
            var path = Environment.ExpandEnvironmentVariables(source.Path);
            (int Count, (int Index, BitmapSource Artwork)[] Icons) result;
            try { result = await Task.Run(() => ReadShortcutIcons(path, first, pageSize)).ConfigureAwait(false); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            { result = (0, []); }
            if (closed || dialog.Dispatcher.HasShutdownStarted) return;
            await dialog.Dispatcher.InvokeAsync(() =>
            {
                if (closed || attempt != request) return;
                foreach (var (index, art) in result.Icons)
                {
                    var icon = new Image { Source = art, Width = 28, Height = 28 };
                    var button = ButtonFor(icon, () => Accept(new(source.Path, index)), $"Icon {index + 1}");
                    button.Width = button.Height = 43;
                    button.Margin = new Thickness(0, 0, 4, 4);
                    icons.Children.Add(button);
                }
                previous.IsEnabled = first > 0;
                next.IsEnabled = first + pageSize < result.Count;
                status.Text = result.Count == 0 ? "This file has no available icons." :
                    $"{first + 1}–{Math.Min(first + pageSize, result.Count)} of {result.Count}";
            });
        }
    }

    static (int Count, (int Index, BitmapSource Artwork)[] Icons) ReadShortcutIcons(string path, int first, int pageSize)
    {
        var count = File.Exists(path) ? Native.IconResourceCount(path) : 0;
        List<(int Index, BitmapSource Artwork)> icons = [];
        for (var index = first; index < count && index < first + pageSize; index++)
            if (Native.ProgramIcon(path, index) is { } picture) icons.Add((index, picture));
        return (count, icons.ToArray());
    }
}
