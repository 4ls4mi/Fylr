using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    sealed partial class TaskManagerPage
    {
        // ---- Settings: search, appearance presets, lists, About ----

        void AddExtraSettings(StackPanel card)
        {
            // Search: typing hides every setting whose text does not match.
            var search = new TextBox { Margin = new Thickness(0, 0, 0, 14), Height = 30, Padding = new Thickness(8, 4, 8, 4), ToolTip = L("Search settings") };
            search.SetResourceReference(Control.BackgroundProperty, "FylrFieldFill");
            search.SetResourceReference(Control.BorderBrushProperty, "FylrFieldEdge");
            search.SetResourceReference(Control.ForegroundProperty, "FylrThemeText");
            System.Windows.Automation.AutomationProperties.SetName(search, L("Search settings"));
            search.TextChanged += (_, _) =>
            {
                var query = search.Text.Trim();
                foreach (UIElement child in card.Children)
                {
                    if (ReferenceEquals(child, search)) continue;
                    child.Visibility = query.Length == 0 || SettingText(child).Contains(query, StringComparison.CurrentCultureIgnoreCase) ? Visibility.Visible : Visibility.Collapsed;
                }
            };
            card.Children.Insert(0, search);

            card.Children.Add(Heading("Appearance"));
            card.Children.Add(Choice("Interface scale", ["80%", "90%", "100%", "110%", "125%", "150%"], (w.prefs.TaskManagerScale * 100).ToString("0", CultureInfo.InvariantCulture) + "%", value =>
            {
                w.prefs.TaskManagerScale = double.Parse(value.TrimEnd('%'), CultureInfo.InvariantCulture) / 100;
                w.Save();
                ApplyAppearance();
            }));
            var fonts = new[] { "Fylr default", "Segoe UI Variable Text", "Segoe UI", "Bahnschrift", "Calibri", "Cascadia Mono" };
            card.Children.Add(Choice("Font", fonts, w.prefs.TaskManagerFont ?? "Fylr default", value =>
            {
                w.prefs.TaskManagerFont = value == "Fylr default" ? null : value;
                w.Save();
                ApplyAppearance();
            }));
            card.Children.Add(Choice("Animations", ["Off", "Subtle", "Smooth"], w.prefs.TaskManagerAnimation, value =>
            {
                w.prefs.TaskManagerAnimation = value;
                w.Save();
                ApplyAppearance();
            }));

            card.Children.Add(Heading("Lists"));
            card.Children.Add(ListEditor("Always show (even when Windows processes are hidden)", () => w.prefs.TaskManagerAlwaysShow, list => w.prefs.TaskManagerAlwaysShow = list));
            card.Children.Add(ListEditor("Also hide (programs to keep out of the Processes list)", () => w.prefs.TaskManagerAlsoHide, list => w.prefs.TaskManagerAlsoHide = list));
            card.Children.Add(ListEditor("Ignore leak warnings for", () => w.prefs.TaskManagerLeakIgnore, list => { w.prefs.TaskManagerLeakIgnore = list; ApplyLeakIgnore(); }));
            var tips = Localized(w.Capsule("", "Show the tips again", () => { w.prefs.TaskManagerOnboarded = false; w.Save(); ShowOnboarding(); }));
            tips.HorizontalAlignment = HorizontalAlignment.Left;
            tips.Margin = new Thickness(0, 0, 0, 14);
            card.Children.Add(tips);

            card.Children.Add(Heading("About"));
            var version = typeof(FylrWindow).Assembly.GetName().Version?.ToString(3) ?? "";
            var about = Text(L("Fylr Task Manager") + " " + version + "\n" +
                L("Data and process actions come from Fylr's own Rust engine (fylrtm.dll); the optional background service is fylrtm-svc.exe.") + "\n" +
                L("Inspired by Argus, an open-source task manager by Ray-lea (github.com/Ray-lea/Argus). Fylr's code is its own.") + "\n" +
                L("Uses WinDivert for the Net Limiter (see WinDivert-LICENSE.txt in the Fylr folder)."), 12, muted);
            about.TextWrapping = TextWrapping.Wrap;
            about.Margin = new Thickness(0, 0, 0, 18);
            card.Children.Add(about);
        }

        static string SettingText(UIElement element) => element switch
        {
            TextBlock text => text.Text,
            ContentControl { Content: string text } => text,
            ContentControl { Content: UIElement inner } => SettingText(inner),
            Panel panel => string.Join(" ", panel.Children.Cast<UIElement>().Select(SettingText)),
            Decorator { Child: { } inner } => SettingText(inner),
            ComboBox combo => string.Join(" ", combo.Items.Cast<object>()),
            _ => ""
        };

        TextBlock Heading(string text)
        {
            var heading = Text(L(text), 13.5, ink, FontWeights.SemiBold);
            heading.Margin = new Thickness(0, 4, 0, 8);
            return heading;
        }

        FrameworkElement Choice(string label, string[] options, string current, Action<string> choose)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            var caption = Text(L(label), 12.5, ink);
            caption.Width = 150;
            caption.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(caption);
            var combo = new ComboBox { ItemsSource = options.Select(L).ToArray(), MinWidth = 190, SelectedIndex = Math.Max(0, Array.IndexOf(options, current)) };
            combo.Style = (Style)w.FindResource("FylrSettingsComboBox");
            combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0) choose(options[combo.SelectedIndex]); };
            row.Children.Add(combo);
            return row;
        }

        // A list of program names (for example chrome.exe), edited as comma-separated text through Fylr's prompt.
        FrameworkElement ListEditor(string label, Func<List<string>?> read, Action<List<string>?> write)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var edit = Localized(w.Capsule("", "Edit", () => { }));
            DockPanel.SetDock(edit, Dock.Right);
            row.Children.Add(edit);
            var stack = new StackPanel();
            stack.Children.Add(Text(L(label), 12.5, ink));
            var value = Text("", 11.5, muted);
            value.TextWrapping = TextWrapping.Wrap;
            void Show() => value.Text = read() is { Count: > 0 } list ? string.Join(", ", list) : L("(none)");
            Show();
            stack.Children.Add(value);
            row.Children.Add(stack);
            edit.Click += (_, _) =>
            {
                var text = w.Prompt(L(label), L("Program names separated by commas, for example chrome.exe, Teams.exe"), string.Join(", ", read() ?? []), L("Save"));
                if (text == null) return;
                var list = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                write(list.Count == 0 ? null : list);
                w.Save();
                Show();
                Refresh();
            };
            return row;
        }

        void ApplyAppearance()
        {
            var scale = Math.Clamp(w.prefs.TaskManagerScale, 0.8, 1.5);
            Root.LayoutTransform = Math.Abs(scale - 1) < 0.01 ? Transform.Identity : new ScaleTransform(scale, scale);
            if (w.prefs.TaskManagerFont is { Length: > 0 } font) Root.SetValue(TextElement.FontFamilyProperty, new FontFamily(font));
            else Root.ClearValue(TextElement.FontFamilyProperty);
            TmGraph.Animation = w.prefs.TaskManagerAnimation;
        }

        void ApplyLeakIgnore() => TaskManagerData.LeakIgnore = new HashSet<string>(w.prefs.TaskManagerLeakIgnore ?? [], StringComparer.OrdinalIgnoreCase);

        static bool InList(List<string>? list, TaskProcess item) => list is { Count: > 0 } &&
            list.Any(name => string.Equals(name, item.Name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, System.IO.Path.GetFileNameWithoutExtension(item.Name), StringComparison.OrdinalIgnoreCase));

        // Whether the Processes list shows a process, given "Hide Windows processes" and the two lists.
        bool ShownInProcesses(TaskProcess item, bool searching)
        {
            if (searching) return true;
            if (InList(w.prefs.TaskManagerAlsoHide, item)) return false;
            if (w.prefs.TaskManagerHideWindowsProcesses && item.Group == "Windows processes") return InList(w.prefs.TaskManagerAlwaysShow, item);
            return true;
        }

        void ToggleList(Func<List<string>?> read, Action<List<string>?> write, TaskProcess item)
        {
            var list = read() ?? [];
            var existing = list.FirstOrDefault(name => string.Equals(name, item.Name, StringComparison.OrdinalIgnoreCase));
            if (existing != null) list.Remove(existing); else list.Add(item.Name);
            write(list.Count == 0 ? null : list);
            w.Save();
            ApplyLeakIgnore();
            Refresh();
        }

        // ---- First-run tips (skippable) ----

        static readonly (string Title, string Body)[] OnboardingTips =
        [
            ("Welcome to Fylr Task Manager", "Everything here is live: processes, performance, services, startup apps, connections and history."),
            ("Right-click anything", "The icon row at the top of a menu has the most used actions. The rest is grouped below."),
            ("Choose your columns", "Right-click a column header to show or hide columns, and drag a header to move it."),
            ("Hold Ctrl to freeze", "Holding Ctrl pauses the list so you can read or pick a row. Ctrl+Alt+Esc opens Task Manager from anywhere."),
            ("No more prompts", "Turn on the background service in Settings so network rates and changes to elevated programs need no UAC prompt."),
        ];

        Border? onboarding;

        void ShowOnboarding()
        {
            if (onboarding != null || w.visualTest) return;
            var index = 0;
            var title = Text("", 16, ink, FontWeights.SemiBold);
            var body = Text("", 12.5, muted);
            body.TextWrapping = TextWrapping.Wrap;
            body.Margin = new Thickness(0, 6, 0, 14);
            var step = Text("", 11, faint);
            var next = Localized(w.Capsule("", "Next", () => { }));
            var skip = Localized(w.Capsule("", "Skip", () => { }));
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(skip);
            buttons.Children.Add(next);
            var footer = new DockPanel();
            DockPanel.SetDock(buttons, Dock.Right);
            footer.Children.Add(buttons);
            step.VerticalAlignment = VerticalAlignment.Center;
            footer.Children.Add(step);
            var content = new StackPanel { Margin = new Thickness(20) };
            content.Children.Add(title);
            content.Children.Add(body);
            content.Children.Add(footer);
            var cardSurface = new Border { Child = content, Width = 420, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            cardSurface.SetResourceReference(Border.BackgroundProperty, "FylrThemeMenuFill");
            cardSurface.SetResourceReference(Border.BorderBrushProperty, "FylrFieldEdge");
            onboarding = new Border { Background = new SolidColorBrush(Color.FromArgb(120, 0, 0, 0)), Child = cardSurface };
            Grid.SetRowSpan(onboarding, Math.Max(1, Root.RowDefinitions.Count));
            void Show()
            {
                title.Text = L(OnboardingTips[index].Title);
                body.Text = L(OnboardingTips[index].Body);
                step.Text = $"{index + 1} / {OnboardingTips.Length}";
                if (next.Content is StackPanel { Children.Count: 2 } panel && panel.Children[1] is TextBlock caption)
                    caption.Text = L(index == OnboardingTips.Length - 1 ? "Done" : "Next");
            }
            void Close()
            {
                Root.Children.Remove(onboarding);
                onboarding = null;
                w.prefs.TaskManagerOnboarded = true;
                w.Save();
            }
            next.Click += (_, _) => { if (++index >= OnboardingTips.Length) Close(); else Show(); };
            skip.Click += (_, _) => Close();
            Show();
            Root.Children.Add(onboarding);
        }
    }
}
