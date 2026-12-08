using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Fylr;

// Batch rename: stack rules (template, find and replace, case, insert, remove, clean up, date, extension), watch the
// new names appear live, see conflicts before anything changes, then rename in one undoable step.
sealed partial class FylrWindow
{
    enum RuleKind { Template, Replace, Case, Insert, Remove, Clean, Date, Extension }

    sealed class RenameRule
    {
        public RuleKind Kind;
        public string A = "", B = "";
        public bool F1, F2;
        public int I1, I2, I3, Mode;
    }

    sealed record BatchItem(string Path, string Parent, string Stem, string Ext, bool Folder, DateTime Modified, DateTime Created, long Size);

    static readonly string[] ReservedNames = ["CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"];

    static RenameRule NewRule(RuleKind kind) => kind switch
    {
        RuleKind.Template => new() { Kind = kind, A = "{name}", I1 = 1, I2 = 1, I3 = 1 },
        RuleKind.Replace => new() { Kind = kind },
        RuleKind.Insert => new() { Kind = kind, A = "" },
        RuleKind.Remove => new() { Kind = kind, I1 = 1, I2 = 3 },
        RuleKind.Clean => new() { Kind = kind, F1 = true },
        RuleKind.Date => new() { Kind = kind, A = "yyyy-MM-dd", B = " - " },
        _ => new() { Kind = kind }
    };

    static string RuleTitle(RuleKind kind) => kind switch
    {
        RuleKind.Template => "Name template", RuleKind.Replace => "Find and replace", RuleKind.Case => "Change case", RuleKind.Insert => "Insert text",
        RuleKind.Remove => "Remove text", RuleKind.Clean => "Clean up", RuleKind.Date => "Add a date", _ => "File extension"
    };

    // ---- The engine ----

    static string ApplyRule(RenameRule rule, string stem, ref string ext, BatchItem item, int index)
    {
        switch (rule.Kind)
        {
            case RuleKind.Template:
            {
                var text = Regex.Replace(rule.A, @"\{n(?::(\d+))?\}", match =>
                {
                    var digits = match.Groups[1].Success ? int.Parse(match.Groups[1].Value) : Math.Max(1, rule.I3);
                    return (rule.I1 + (long)index * rule.I2).ToString("D" + Math.Clamp(digits, 1, 12), CultureInfo.InvariantCulture);
                });
                text = Regex.Replace(text, @"\{(modified|created|today)(?::([^}]*))?\}", match =>
                {
                    var moment = match.Groups[1].Value switch { "modified" => item.Modified, "created" => item.Created, _ => DateTime.Now };
                    try { return moment.ToString(match.Groups[2].Success ? match.Groups[2].Value : "yyyy-MM-dd", CultureInfo.InvariantCulture); }
                    catch (FormatException) { return match.Value; }
                });
                return text.Replace("{name}", stem).Replace("{ext}", item.Ext.TrimStart('.')).Replace("{parent}", Path.GetFileName(item.Parent));
            }
            case RuleKind.Replace:
                if (rule.A.Length == 0) return stem;
                try
                {
                    var options = rule.F1 ? RegexOptions.None : RegexOptions.IgnoreCase;
                    return rule.F2 ? Regex.Replace(stem, rule.A, rule.B, options, TimeSpan.FromMilliseconds(200))
                        : Regex.Replace(stem, Regex.Escape(rule.A), rule.B.Replace("$", "$$"), options);
                }
                catch (Exception error) when (error is ArgumentException or RegexMatchTimeoutException) { return stem; }
            case RuleKind.Case:
            {
                string Change(string value) => rule.Mode switch
                {
                    0 => value.ToLower(CultureInfo.CurrentCulture),
                    1 => value.ToUpper(CultureInfo.CurrentCulture),
                    2 => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(value.ToLower(CultureInfo.CurrentCulture)),
                    _ => value.Length == 0 ? value : char.ToUpper(value[0], CultureInfo.CurrentCulture) + value[1..].ToLower(CultureInfo.CurrentCulture)
                };
                if (rule.F1 && ext.Length > 1) ext = "." + Change(ext[1..]);
                return Change(stem);
            }
            case RuleKind.Insert:
                return rule.Mode switch
                {
                    0 => rule.A + stem,
                    1 => stem + rule.A,
                    2 => stem.Insert(Math.Clamp(rule.I1, 0, stem.Length), rule.A),
                    _ => stem.Insert(Math.Clamp(stem.Length - rule.I1, 0, stem.Length), rule.A)
                };
            case RuleKind.Remove:
                switch (rule.Mode)
                {
                    case 0: return stem[Math.Min(Math.Max(0, rule.I1), stem.Length)..];
                    case 1: return stem[..Math.Max(0, stem.Length - Math.Max(0, rule.I1))];
                    case 2:
                    {
                        var from = Math.Clamp(rule.I1 - 1, 0, stem.Length);
                        var to = Math.Clamp(rule.I2, from, stem.Length);
                        return stem.Remove(from, to - from);
                    }
                    case 3: return new string(stem.Where(letter => !rule.A.Contains(letter)).ToArray());
                    case 4: return new string(stem.Where(letter => !char.IsDigit(letter)).ToArray());
                    default: return Regex.Replace(stem, @"\([^)]*\)|\[[^\]]*\]|\{[^}]*\}", "");
                }
            case RuleKind.Clean:
            {
                var text = stem;
                if (rule.I1 == 1)
                    text = new string(text.Normalize(NormalizationForm.FormD).Where(letter => CharUnicodeInfo.GetUnicodeCategory(letter) != UnicodeCategory.NonSpacingMark).ToArray()).Normalize(NormalizationForm.FormC);
                if (rule.F2) text = text.Replace('_', ' ').Replace('-', ' ');
                if (rule.F1) text = Regex.Replace(text, @"\s{2,}", " ");
                text = text.Trim();
                return rule.Mode switch { 1 => text.Replace(' ', '_'), 2 => text.Replace(' ', '-'), 3 => text.Replace(' ', '.'), _ => text };
            }
            case RuleKind.Date:
            {
                var moment = rule.Mode switch { 0 => item.Modified, 1 => item.Created, _ => DateTime.Now };
                string stamp;
                try { stamp = moment.ToString(rule.A.Length == 0 ? "yyyy-MM-dd" : rule.A, CultureInfo.InvariantCulture); }
                catch (FormatException) { return stem; }
                return rule.I1 == 0 ? stamp + rule.B + stem : stem + rule.B + stamp;
            }
            default:
                switch (rule.Mode)
                {
                    case 0: ext = rule.A.Length == 0 ? ext : "." + rule.A.TrimStart('.'); break;
                    case 1: ext = ext.ToLower(CultureInfo.CurrentCulture); break;
                    case 2: ext = ext.ToUpper(CultureInfo.CurrentCulture); break;
                    default: ext = ""; break;
                }
                return stem;
        }
    }

    // Returns the new full names for the items, in the order of the items.
    static string[] BatchNames(IReadOnlyList<BatchItem> items, IReadOnlyList<RenameRule> rules, bool includeExtension, int sortMode)
    {
        var order = Enumerable.Range(0, items.Count).ToList();
        order = sortMode switch
        {
            1 => order.OrderBy(i => items[i].Stem + items[i].Ext, StringComparer.Create(CultureInfo.CurrentCulture, ignoreCase: true)).ToList(),
            2 => order.OrderBy(i => items[i].Modified).ToList(),
            3 => order.OrderBy(i => items[i].Created).ToList(),
            4 => order.OrderBy(i => items[i].Size).ToList(),
            _ => order
        };
        var result = new string[items.Count];
        for (var position = 0; position < order.Count; position++)
        {
            var item = items[order[position]];
            var stem = includeExtension ? item.Stem + item.Ext : item.Stem;
            var ext = includeExtension ? "" : item.Ext;
            foreach (var rule in rules) stem = ApplyRule(rule, stem, ref ext, item, position);
            result[order[position]] = stem + ext;
        }
        return result;
    }

    static string? NameProblem(string name)
    {
        if (name.Length == 0) return "Empty name";
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "Contains a character Windows does not allow";
        if (name != name.TrimEnd('.', ' ')) return "Ends with a dot or space";
        if (name.Length > 255) return "Name is too long";
        if (ReservedNames.Contains(Path.GetFileNameWithoutExtension(name).ToUpperInvariant())) return "Reserved Windows name";
        return null;
    }

    // ---- The window ----

    void OpenBatchRename(string[] paths)
    {
        var items = new List<BatchItem>();
        foreach (var path in paths)
        {
            try
            {
                var folder = Directory.Exists(path);
                FileSystemInfo info = folder ? new DirectoryInfo(path) : new FileInfo(path);
                if (!info.Exists) continue;
                var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
                var ext = folder ? "" : Path.GetExtension(name);
                items.Add(new BatchItem(Path.TrimEndingDirectorySeparator(path), Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) ?? "", folder ? name : Path.GetFileNameWithoutExtension(name), ext, folder, info.LastWriteTime, info.CreationTime, folder ? 0 : ((FileInfo)info).Length));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        if (items.Count == 0) { Notify("Those items are no longer available."); return; }
        var rules = new List<RenameRule> { NewRule(RuleKind.Template) };
        var includeExtension = false;
        var sortMode = 0;
        var existing = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var current = new HashSet<string>(items.Select(item => item.Path), StringComparer.OrdinalIgnoreCase);
        foreach (var folder in items.Select(item => item.Parent).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try { existing[folder] = Directory.EnumerateFileSystemEntries(folder).Where(entry => !current.Contains(entry)).Select(entry => Path.GetFileName(entry)).ToHashSet(StringComparer.OrdinalIgnoreCase); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { existing[folder] = []; }
        }

        var table = new TmTable(this, Ink, Muted, Faint, Violet, Edge);
        table.Columns.AddRange([new TmColumn { Header = "Current name", Width = 0 }, new TmColumn { Header = "New name", Width = 0 }, new TmColumn { Header = "Status", Width = 200 }]);
        table.BuildHeader();
        var summary = Text("", 12.5, Muted);
        Window? dialog = null;
        Button? apply = null;
        string[] names = [];
        var problems = 0;
        var changes = 0;

        void Recompute()
        {
            names = BatchNames(items, rules, includeExtension, sortMode);
            var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < items.Count; index++) { var key = items[index].Parent + "\\" + names[index]; seen[key] = seen.GetValueOrDefault(key) + 1; }
            var rows = new List<TmRow>();
            problems = changes = 0;
            for (var index = 0; index < items.Count; index++)
            {
                var item = items[index];
                var oldName = item.Stem + item.Ext;
                var fresh = names[index];
                string status;
                var bad = false;
                if (string.Equals(fresh, oldName, StringComparison.Ordinal)) status = "No change";
                else if (NameProblem(fresh) is { } problem) { status = problem; bad = true; }
                else if (seen[item.Parent + "\\" + fresh] > 1) { status = "Same name as another item"; bad = true; }
                else if (existing.TryGetValue(item.Parent, out var others) && others.Contains(fresh)) { status = "A different item has this name"; bad = true; }
                else { status = "Will be renamed"; changes++; }
                if (bad) problems++;
                rows.Add(new TmRow { Key = "b:" + index, IconPath = item.Path, Cells = [oldName, fresh, status], Marker = bad ? SolidBrush("#FF6478") : status == "Will be renamed" ? SolidBrush("#5BE3A8") : null, Tip = item.Path });
            }
            table.SetRows(rows);
            summary.Text = problems > 0 ? $"{problems} item{(problems == 1 ? "" : "s")} cannot be renamed yet. Fix the rules or change the names." : changes == 0 ? "Nothing changes with these rules yet." : $"{changes} of {items.Count} items will be renamed.";
            summary.Foreground = problems > 0 ? SolidBrush("#FF9AA6") : Muted;
            if (apply != null) apply.IsEnabled = problems == 0 && changes > 0;
        }

        // Rule cards
        var ruleList = new StackPanel();
        void RebuildRules()
        {
            ruleList.Children.Clear();
            foreach (var rule in rules.ToList()) ruleList.Children.Add(RuleCard(rule));
            Recompute();
        }

        FrameworkElement RuleCard(RenameRule rule)
        {
            var body = new StackPanel();
            TextBox Box(string value, Action<string> set, double width = 200)
            {
                var box = new TextBox { Text = value, MinHeight = 30, Width = width, Padding = new Thickness(7, 3, 7, 3), VerticalContentAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
                box.SetResourceReference(Control.BackgroundProperty, "FylrFieldFill");
                box.SetResourceReference(Control.BorderBrushProperty, "FylrFieldEdge");
                box.SetResourceReference(Control.ForegroundProperty, "FylrThemeText");
                box.TextChanged += (_, _) => { set(box.Text); Recompute(); };
                return box;
            }
            TextBox Number(int value, Action<int> set) => Box(value.ToString(CultureInfo.InvariantCulture), text => set(int.TryParse(text, out var number) ? number : 0), 70);
            ComboBox Pick(string[] choices, int selected, Action<int> set, double width = 200)
            {
                var combo = new ComboBox { ItemsSource = choices, SelectedIndex = selected, Width = width, HorizontalAlignment = HorizontalAlignment.Left };
                combo.SelectionChanged += (_, _) => { set(Math.Max(0, combo.SelectedIndex)); Recompute(); };
                return combo;
            }
            CheckBox Check(string label, bool value, Action<bool> set)
            {
                var box = new CheckBox { Content = label, IsChecked = value, Margin = new Thickness(0, 6, 14, 0) };
                box.Checked += (_, _) => { set(true); Recompute(); };
                box.Unchecked += (_, _) => { set(false); Recompute(); };
                return box;
            }
            FrameworkElement Labelled(string label, FrameworkElement control)
            {
                var stack = new StackPanel { Margin = new Thickness(0, 0, 14, 6) };
                stack.Children.Add(Text(label, 11.5, Muted));
                control.Margin = new Thickness(0, 3, 0, 0);
                stack.Children.Add(control);
                return stack;
            }
            var row = new WrapPanel();
            switch (rule.Kind)
            {
                case RuleKind.Template:
                    row.Children.Add(Labelled("Name (tokens: {name} {n} {n:3} {ext} {parent} {modified:yyyy-MM-dd} {created} {today})", Box(rule.A, text => rule.A = text, 430)));
                    row.Children.Add(Labelled("Count from", Number(rule.I1, number => rule.I1 = number)));
                    row.Children.Add(Labelled("Step", Number(rule.I2, number => rule.I2 = number)));
                    row.Children.Add(Labelled("Digits", Number(rule.I3, number => rule.I3 = number)));
                    break;
                case RuleKind.Replace:
                    row.Children.Add(Labelled("Find", Box(rule.A, text => rule.A = text)));
                    row.Children.Add(Labelled("Replace with", Box(rule.B, text => rule.B = text)));
                    row.Children.Add(Check("Match case", rule.F1, value => rule.F1 = value));
                    row.Children.Add(Check("Regular expression", rule.F2, value => rule.F2 = value));
                    break;
                case RuleKind.Case:
                    row.Children.Add(Labelled("Change to", Pick(["lowercase", "UPPERCASE", "Title Case", "Sentence case"], rule.Mode, index => rule.Mode = index)));
                    row.Children.Add(Check("Also the extension", rule.F1, value => rule.F1 = value));
                    break;
                case RuleKind.Insert:
                    row.Children.Add(Labelled("Text", Box(rule.A, text => rule.A = text)));
                    row.Children.Add(Labelled("Where", Pick(["At the start", "At the end", "After this many characters", "Before this many characters from the end"], rule.Mode, index => rule.Mode = index, 270)));
                    row.Children.Add(Labelled("Characters", Number(rule.I1, number => rule.I1 = number)));
                    break;
                case RuleKind.Remove:
                    row.Children.Add(Labelled("Remove", Pick(["The first characters", "The last characters", "Characters from position to position", "These characters", "All digits", "Text in brackets ( ) [ ] { }"], rule.Mode, index => rule.Mode = index, 280)));
                    row.Children.Add(Labelled("How many / from", Number(rule.I1, number => rule.I1 = number)));
                    row.Children.Add(Labelled("To", Number(rule.I2, number => rule.I2 = number)));
                    row.Children.Add(Labelled("Characters to remove", Box(rule.A, text => rule.A = text, 150)));
                    break;
                case RuleKind.Clean:
                    row.Children.Add(Labelled("Replace spaces with", Pick(["Leave spaces", "Underscore _", "Dash -", "Dot ."], rule.Mode, index => rule.Mode = index, 150)));
                    row.Children.Add(Check("Collapse repeated spaces", rule.F1, value => rule.F1 = value));
                    row.Children.Add(Check("Turn _ and - into spaces", rule.F2, value => rule.F2 = value));
                    row.Children.Add(Check("Remove accents", rule.I1 == 1, value => rule.I1 = value ? 1 : 0));
                    break;
                case RuleKind.Date:
                    row.Children.Add(Labelled("Date from", Pick(["Date modified", "Date created", "Today"], rule.Mode, index => rule.Mode = index, 150)));
                    row.Children.Add(Labelled("Format", Box(rule.A, text => rule.A = text, 150)));
                    row.Children.Add(Labelled("Separator", Box(rule.B, text => rule.B = text, 90)));
                    row.Children.Add(Labelled("Where", Pick(["Before the name", "After the name"], rule.I1, index => rule.I1 = index, 160)));
                    break;
                default:
                    row.Children.Add(Labelled("Extension", Pick(["Change to…", "lowercase", "UPPERCASE", "Remove it"], rule.Mode, index => rule.Mode = index, 150)));
                    row.Children.Add(Labelled("New extension", Box(rule.A, text => rule.A = text, 100)));
                    break;
            }
            body.Children.Add(row);
            var header = new DockPanel();
            var tools = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(tools, Dock.Right);
            Button Small(string glyph, string tip, Action click)
            {
                var button = ButtonFor(NavigationArtwork.ThemeCommand(glyph, 14, ActionIconColor(tip)), click, tip);
                button.Padding = new Thickness(7, 4, 7, 4);
                button.Margin = new Thickness(4, 0, 0, 0);
                return button;
            }
            tools.Children.Add(Small("", "Move up", () => { var at = rules.IndexOf(rule); if (at > 0) { rules.RemoveAt(at); rules.Insert(at - 1, rule); RebuildRules(); } }));
            tools.Children.Add(Small("", "Move down", () => { var at = rules.IndexOf(rule); if (at < rules.Count - 1) { rules.RemoveAt(at); rules.Insert(at + 1, rule); RebuildRules(); } }));
            tools.Children.Add(Small("", "Remove this rule", () => { rules.Remove(rule); RebuildRules(); }));
            header.Children.Add(tools);
            header.Children.Add(Text((rules.IndexOf(rule) + 1) + ".  " + RuleTitle(rule.Kind), 13.5, Ink, FontWeights.SemiBold));
            var stack = new StackPanel();
            stack.Children.Add(header);
            stack.Children.Add(body);
            ((FrameworkElement)body).Margin = new Thickness(0, 8, 0, 0);
            return new Border { Child = stack, Padding = new Thickness(13, 10, 13, 6), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(10), Background = SolidBrush("#FFFFFF", 10), BorderBrush = Edge, BorderThickness = new Thickness(1) };
        }

        // Layout
        var options = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        var sort = new ComboBox { ItemsSource = new[] { "As selected", "Name", "Date modified", "Date created", "Size" }, SelectedIndex = 0, Width = 150 };
        sort.SelectionChanged += (_, _) => { sortMode = Math.Max(0, sort.SelectedIndex); Recompute(); };
        var withExtension = new CheckBox { Content = "Rules also change the extension", Margin = new Thickness(18, 4, 0, 0) };
        withExtension.Checked += (_, _) => { includeExtension = true; Recompute(); };
        withExtension.Unchecked += (_, _) => { includeExtension = false; Recompute(); };
        var sortLabel = Text("Number in this order:", 12.5, Muted);
        sortLabel.VerticalAlignment = VerticalAlignment.Center;
        sortLabel.Margin = new Thickness(0, 0, 8, 0);
        options.Children.Add(sortLabel);
        options.Children.Add(sort);
        options.Children.Add(withExtension);
        var add = Capsule("", "Add a rule", () => { });
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Click += (_, _) =>
        {
            var menu = AcrylicMenu();
            foreach (RuleKind kind in Enum.GetValues<RuleKind>())
            {
                var chosen = kind;
                menu.Items.Add(MenuAction(RuleTitle(kind), () => { rules.Add(NewRule(chosen)); RebuildRules(); }));
            }
            menu.PlacementTarget = add;
            menu.IsOpen = true;
        };
        var left = new DockPanel { Margin = new Thickness(0, 0, 16, 0) };
        DockPanel.SetDock(options, Dock.Top);
        left.Children.Add(options);
        DockPanel.SetDock(add, Dock.Bottom);
        add.Margin = new Thickness(0, 6, 0, 0);
        left.Children.Add(add);
        left.Children.Add(new ScrollViewer { Content = ruleList, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden });
        var grid = new Grid { Margin = new Thickness(18, 14, 18, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(560), MinWidth = 420 });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(left);
        var preview = new DockPanel();
        var previewTitle = Text("Preview", 13.5, Ink, FontWeights.SemiBold);
        previewTitle.Margin = new Thickness(0, 0, 0, 6);
        DockPanel.SetDock(previewTitle, Dock.Top);
        preview.Children.Add(previewTitle);
        preview.Children.Add(table.Root);
        Grid.SetColumn(preview, 1);
        grid.Children.Add(preview);

        var footer = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(buttons, Dock.Right);
        var cancel = PickerAction("", "Cancel", () => dialog!.Close());
        cancel.IsCancel = true;
        cancel.Margin = new Thickness(0, 0, 8, 0);
        apply = PickerAction("", "Rename", () => { });
        apply.IsEnabled = false;
        apply.SetResourceReference(Control.BackgroundProperty, "FylrPickerPrimaryFill");
        apply.Click += (_, _) =>
        {
            var plan = Enumerable.Range(0, items.Count).Where(index => names[index] != items[index].Stem + items[index].Ext).Select(index => (From: items[index].Path, Parent: items[index].Parent, To: Path.Combine(items[index].Parent, names[index]))).ToList();
            dialog!.Close();
            ApplyBatchRename(plan);
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(apply);
        footer.Children.Add(buttons);
        footer.Children.Add(summary);
        summary.VerticalAlignment = VerticalAlignment.Center;
        var content = new DockPanel();
        Put(content, PickerBand(footer, "FylrPickerFooterFill", new Thickness(0, 1, 0, 0), Box(16, 10)), Dock.Bottom);
        Put(content, grid);
        dialog = PickerWindow($"Batch rename · {items.Count} items", content, Math.Min(1280, SystemParameters.WorkArea.Width * .92), Math.Min(760, SystemParameters.WorkArea.Height * .9), this, resizable: true);
        RebuildRules();
        dialog.Show();
    }

    static SolidColorBrush SolidBrush(string hex, byte alpha = 255) => Solid(hex, alpha);

    // Two steps (to a temporary name, then to the final one) so swaps and shifts such as a→b, b→c work. If anything fails,
    // names still held temporarily are put back, so nothing is lost.
    static List<(string From, string To)> MoveInTwoSteps(IReadOnlyList<(string From, string To)> steps, Action<string, string>? moved = null)
    {
        var done = new List<(string From, string To)>();
        var temporary = new List<(string Temp, string To, string From)>();
        try
        {
            foreach (var step in steps)
            {
                var temp = Path.Combine(Path.GetDirectoryName(step.From)!, ".fylr-rename-" + Guid.NewGuid().ToString("N"));
                if (Directory.Exists(step.From)) Directory.Move(step.From, temp); else File.Move(step.From, temp);
                temporary.Add((temp, step.To, step.From));
            }
            foreach (var step in temporary)
            {
                if (File.Exists(step.To) || Directory.Exists(step.To)) throw new IOException("An item named “" + Path.GetFileName(step.To) + "” appeared while renaming.");
                if (Directory.Exists(step.Temp)) Directory.Move(step.Temp, step.To); else File.Move(step.Temp, step.To);
                done.Add((step.From, step.To));
                moved?.Invoke(step.From, step.To);
            }
            return done;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            foreach (var step in temporary.Where(step => !done.Any(item => item.From == step.From)))
            {
                try { if (Directory.Exists(step.Temp)) Directory.Move(step.Temp, step.From); else if (File.Exists(step.Temp)) File.Move(step.Temp, step.From); }
                catch (Exception inner) when (inner is IOException or UnauthorizedAccessException) { }
            }
            throw;
        }
    }

    // Undo and redo of a batch run the same two steps, so swapped names come back correctly.
    async Task<bool> RenameBatchAsync(IReadOnlyList<(string From, string To)> steps)
    {
        try
        {
            var done = await Task.Run(() => MoveInTwoSteps(steps));
            foreach (var step in done) Remap(step.From, step.To);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    void ApplyBatchRename(List<(string From, string Parent, string To)> plan)
    {
        var done = new List<(string From, string To)>();
        RunFileAction($"Renamed {plan.Count} items.", () =>
        {
            foreach (var step in MoveInTwoSteps(plan.Select(item => (item.From, item.To)).ToList(), (from, to) => Dispatcher.Invoke(() => Remap(from, to)))) done.Add(step);
        }, completed: () =>
        {
            if (done.Count == 0) return;
            var forward = done.ToList();
            var backward = done.Select(step => (From: step.To, To: step.From)).ToList();
            UndoHistory.Record($"batch rename of {done.Count} items", () => RenameBatchAsync(backward), () => RenameBatchAsync(forward));
            Reveal(done.Select(step => step.To));
        });
    }
}
