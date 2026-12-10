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
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Fylr;

// Batch rename: pick a ready-made card (BatchRenamePresets.cs) or stack steps yourself in Advanced (template, find and
// replace, case, insert, remove, clean up, date, extension, swap), watch the new names appear live, see conflicts
// before anything changes, then rename in one undoable step. The demos are in BatchRenameDemo.cs, the guide and the
// help texts in BatchRenameGuide.cs.
sealed partial class FylrWindow
{
    enum RuleKind { Template, Replace, Case, Insert, Remove, Clean, Date, Extension, Swap }

    sealed class RenameRule
    {
        public RuleKind Kind;
        public string A = "", B = "";
        public bool F1, F2;
        public int I1, I2, I3, Mode;
    }

    // What a photo or a song says about itself. Read only when a step asks for it, as it means opening each file.
    sealed class BatchTags
    {
        public DateTime? Taken;
        public int? Track;
        public string Title = "", Artist = "", Album = "";
        public bool PhotoRead, MusicRead;
    }

    sealed record BatchItem(string Path, string Parent, string Stem, string Ext, bool Folder, DateTime Modified, DateTime Created, long Size)
    {
        public BatchTags? Tags { get; set; }
    }

    static readonly string[] ReservedNames = ["CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"];

    static RenameRule NewRule(RuleKind kind) => kind switch
    {
        RuleKind.Template => new() { Kind = kind, A = "{name}", I1 = 1, I2 = 1, I3 = 1 },
        RuleKind.Replace => new() { Kind = kind },
        RuleKind.Insert => new() { Kind = kind, A = "" },
        RuleKind.Remove => new() { Kind = kind, I1 = 1, I2 = 3 },
        RuleKind.Clean => new() { Kind = kind, F1 = true },
        RuleKind.Date => new() { Kind = kind, A = "yyyy-MM-dd", B = " - " },
        RuleKind.Swap => new() { Kind = kind, A = "-" },
        _ => new() { Kind = kind }
    };

    static string RuleTitle(RuleKind kind) => kind switch
    {
        RuleKind.Template => "Name template", RuleKind.Replace => "Find and replace", RuleKind.Case => "Change case", RuleKind.Insert => "Insert text",
        RuleKind.Remove => "Remove text", RuleKind.Clean => "Clean up", RuleKind.Date => "Add a date", RuleKind.Swap => "Swap two parts", _ => "File ending"
    };

    // ---- The engine ----

    static string ApplyRule(RenameRule rule, string stem, ref string ext, BatchItem item, int index)
    {
        switch (rule.Kind)
        {
            case RuleKind.Template:
            {
                // F1: a song with no track number or title keeps its old name instead of getting a half-empty one.
                var tags = item.Tags;
                if (rule.F1 && (rule.A.Contains("{track") && tags?.Track == null || rule.A.Contains("{title}") && string.IsNullOrWhiteSpace(tags?.Title) ||
                    rule.A.Contains("{artist}") && string.IsNullOrWhiteSpace(tags?.Artist) || rule.A.Contains("{album}") && string.IsNullOrWhiteSpace(tags?.Album))) return stem;
                var text = Regex.Replace(rule.A, @"\{n(?::(\d+))?\}", match =>
                {
                    var digits = match.Groups[1].Success ? int.Parse(match.Groups[1].Value) : Math.Max(1, rule.I3);
                    return (rule.I1 + (long)index * rule.I2).ToString("D" + Math.Clamp(digits, 1, 12), CultureInfo.InvariantCulture);
                });
                text = Regex.Replace(text, @"\{track(?::(\d+))?\}", match =>
                    tags?.Track is { } track ? track.ToString("D" + Math.Clamp(match.Groups[1].Success ? int.Parse(match.Groups[1].Value) : 1, 1, 12), CultureInfo.InvariantCulture) : "");
                text = Regex.Replace(text, @"\{(modified|created|today|taken)(?::([^}]*))?\}", match =>
                {
                    var moment = match.Groups[1].Value switch { "modified" => item.Modified, "created" => item.Created, "taken" => tags?.Taken ?? item.Modified, _ => DateTime.Now };
                    try { return moment.ToString(match.Groups[2].Success ? match.Groups[2].Value : "yyyy-MM-dd", CultureInfo.InvariantCulture); }
                    catch (FormatException) { return match.Value; }
                });
                return text.Replace("{name}", stem).Replace("{ext}", item.Ext.TrimStart('.')).Replace("{parent}", Path.GetFileName(item.Parent))
                    .Replace("{title}", TagText(tags?.Title)).Replace("{artist}", TagText(tags?.Artist)).Replace("{album}", TagText(tags?.Album));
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
                    case 6: return new string(stem.Where(char.IsDigit).ToArray());
                    case 7:
                    {
                        // The marks Windows adds to copies: "Copy of name", "name - Copy", "name - Copy (2)", "name (1)".
                        var text = stem;
                        for (var pass = 0; pass < 8; pass++)
                        {
                            var next = Regex.Replace(text, @"^\s*copy of\s+", "", RegexOptions.IgnoreCase);
                            next = Regex.Replace(next, @"\s*-\s*copy(\s*\(\d+\))?\s*$", "", RegexOptions.IgnoreCase);
                            next = Regex.Replace(next, @"\s*\(\d+\)\s*$", "");
                            if (next == text) break;
                            text = next;
                        }
                        return text.Trim();
                    }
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
                var moment = rule.Mode switch { 0 => item.Modified, 1 => item.Created, 3 => item.Tags?.Taken ?? item.Modified, _ => DateTime.Now };
                string stamp;
                try { stamp = moment.ToString(rule.A.Length == 0 ? "yyyy-MM-dd" : rule.A, CultureInfo.InvariantCulture); }
                catch (FormatException) { return stem; }
                return rule.I1 == 0 ? stamp + rule.B + stem : stem + rule.B + stamp;
            }
            case RuleKind.Swap:
            {
                // "Queen - Hello" cut at "-" becomes "Hello - Queen": the parts change places, the spaces around the sign stay.
                var sign = rule.A.Trim().Length == 0 ? rule.A : rule.A.Trim();
                var at = sign.Length == 0 ? -1 : rule.Mode == 1 ? stem.LastIndexOf(sign, StringComparison.Ordinal) : stem.IndexOf(sign, StringComparison.Ordinal);
                if (at < 0) return stem;
                var left = stem[..at];
                var right = stem[(at + sign.Length)..];
                if (left.Trim().Length == 0 || right.Trim().Length == 0) return stem;
                return right.TrimStart().TrimEnd() + left[left.TrimEnd().Length..] + sign + right[..(right.Length - right.TrimStart().Length)] + left.TrimEnd().TrimStart();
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

    // The order the items are counted in (and listed in the preview).
    static List<int> BatchOrder(IReadOnlyList<BatchItem> items, int sortMode)
    {
        var order = Enumerable.Range(0, items.Count).ToList();
        return sortMode switch
        {
            1 => order.OrderBy(i => items[i].Stem + items[i].Ext, StringComparer.Create(CultureInfo.CurrentCulture, ignoreCase: true)).ToList(),
            2 => order.OrderBy(i => items[i].Modified).ToList(),
            3 => order.OrderBy(i => items[i].Created).ToList(),
            4 => order.OrderBy(i => items[i].Size).ToList(),
            5 => order.OrderBy(i => items[i].Tags?.Taken ?? items[i].Modified).ToList(),
            _ => order
        };
    }

    // Returns the new full names for the items, in the order of the items.
    static string[] BatchNames(IReadOnlyList<BatchItem> items, IReadOnlyList<RenameRule> rules, bool includeExtension, int sortMode)
    {
        var order = BatchOrder(items, sortMode);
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

    // Text from a tag, made safe for a file name.
    static string TagText(string? value) => value == null ? "" : string.Join("-", value.Split(Path.GetInvalidFileNameChars())).Trim();

    static string? NameProblem(string name)
    {
        if (name.Length == 0) return "The name would be empty";
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "Has a sign Windows does not allow:  \\ / : * ? \" < > |";
        if (name != name.TrimEnd('.', ' ')) return "Ends with a dot or a space";
        if (name.Length > 255) return "The name is too long";
        if (ReservedNames.Contains(Path.GetFileNameWithoutExtension(name).ToUpperInvariant())) return "Windows keeps this name for itself";
        return null;
    }

    static readonly ShellProperties.PropertyKey TakenKey = new("14B81DA1-0135-4D31-96D9-6CBFC9671A99", 36867), TitleKey = new("F29F85E0-4FF9-1068-AB91-08002B27B3D9", 2),
        ArtistKey = new("56A3372E-CE9C-11D2-9F0E-006097C686F6", 2), AlbumKey = new("56A3372E-CE9C-11D2-9F0E-006097C686F6", 4), TrackKey = new("56A3372E-CE9C-11D2-9F0E-006097C686F6", 7);

    static bool NeedsPhotoTags(IEnumerable<RenameRule> rules, int sortMode) => sortMode == 5 ||
        rules.Any(rule => rule.Kind == RuleKind.Date && rule.Mode == 3 || rule.Kind == RuleKind.Template && rule.A.Contains("{taken"));

    static bool NeedsMusicTags(IEnumerable<RenameRule> rules) =>
        rules.Any(rule => rule.Kind == RuleKind.Template && (rule.A.Contains("{track") || rule.A.Contains("{title}") || rule.A.Contains("{artist}") || rule.A.Contains("{album}")));

    // Runs off the window's thread: opens the file's own properties, as the Details columns do.
    static BatchTags ReadBatchTags(string path, BatchTags? known, bool photo, bool music)
    {
        var tags = new BatchTags();
        if (known != null) { tags.Taken = known.Taken; tags.Track = known.Track; tags.Title = known.Title; tags.Artist = known.Artist; tags.Album = known.Album; tags.PhotoRead = known.PhotoRead; tags.MusicRead = known.MusicRead; }
        if (photo && !tags.PhotoRead)
        {
            tags.Taken = ShellProperties.Read(path, TakenKey).Sort as DateTime?;
            tags.PhotoRead = true;
        }
        if (music && !tags.MusicRead)
        {
            tags.Track = ShellProperties.Read(path, TrackKey).Sort is double number && number is >= 0 and < 100000 ? (int)number : null;
            tags.Title = ShellProperties.Read(path, TitleKey).Display;
            tags.Artist = ShellProperties.Read(path, ArtistKey).Display;
            tags.Album = ShellProperties.Read(path, AlbumKey).Display;
            tags.MusicRead = true;
        }
        return tags;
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
        // Count the items the way the folder lists them, whatever order they were clicked in.
        var listed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in visible) listed.TryAdd(Path.TrimEndingDirectorySeparator(entry.Path), listed.Count);
        if (items.All(item => listed.ContainsKey(item.Path))) items = items.OrderBy(item => listed[item.Path]).ToList();
        var existing = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var current = new HashSet<string>(items.Select(item => item.Path), StringComparer.OrdinalIgnoreCase);
        foreach (var folder in items.Select(item => item.Parent).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try { existing[folder] = Directory.EnumerateFileSystemEntries(folder).Where(entry => !current.Contains(entry)).Select(entry => Path.GetFileName(entry)).ToHashSet(StringComparer.OrdinalIgnoreCase); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { existing[folder] = []; }
        }

        // What is set up right now. A card fills "rules" from the user's answers; Advanced edits "rules" directly.
        var rules = new List<RenameRule>();
        var includeExtension = false;
        var sortMode = 0;
        RenamePreset? chosen = null;        // the ready-made card in use
        string[] values = [];               // the answers typed into that card's boxes
        string? chosenSaved = null;         // the name of the saved preset in use
        var custom = false;                 // the steps were changed by hand in Advanced
        var advancedOpen = false;
        var helpOpen = false;
        var savingName = false;
        RenamePreset? pointed = null;       // the card under the mouse or with the keyboard focus
        RenameRule? pointedRule = null;
        var reading = 0;
        var closed = false;

        var table = new TmTable(this, Ink, Muted, Faint, Violet, Edge);
        table.Columns.AddRange([new TmColumn { Header = "Name now", Width = 0 }, new TmColumn { Header = "New name", Width = 0 }, new TmColumn { Header = "", Width = 240 }]);
        table.SortColumn = -1;
        table.BuildHeader();
        var summary = Text("", 12.5, Muted);
        AutomationProperties.SetAutomationId(summary, "RenameSummary");
        AutomationProperties.SetLiveSetting(summary, AutomationLiveSetting.Polite);
        Window? dialog = null;
        Button? apply = null;
        string[] names = [];
        var problems = 0;
        var changes = 0;
        var bad = ThemeBrush("#FF6478");
        var good = ThemeBrush("#5BE3A8");
        var (demoPanel, showDemo) = RenameDemoPanel();
        var cards = new List<(ToggleButton Card, RenamePreset? Preset, SavedRenamePreset? Saved)>();
        var gallery = new StackPanel { Margin = new Thickness(0, 0, 4, 0) };
        var setup = new StackPanel();
        var ruleList = new StackPanel();

        bool Empty() => rules.Count == 0;

        void RefreshDemo()
        {
            if (pointedRule != null) showDemo(RuleTitle(pointedRule.Kind), RuleHelp(pointedRule.Kind), RenameExample(GenericRenameSamples, "Holiday", Plan(pointedRule)));
            else if (pointed != null && !(pointed == chosen && !custom && chosenSaved == null)) showDemo(pointed.Title, pointed.About, RenameExample(pointed));
            else if (custom) showDemo("your own steps", Empty() ? "Add a step on the left to see it here." : "These sample names go through all your steps.", RenameExample(GenericRenameSamples, "Holiday", new(rules, sortMode, includeExtension)));
            else if (chosen != null) showDemo(chosenSaved ?? chosen.Title, chosen.About, RenameExample(chosen, values));
            else showDemo(RenamePresets[0].Title, RenamePresets[0].About, RenameExample(RenamePresets[0]));
        }

        // A date or a song title is inside the file. Read those only when a step asks, and not on the window's thread.
        async void ReadTags(bool photo, bool music)
        {
            reading++;
            var work = items.Where(item => !item.Folder && (photo && item.Tags?.PhotoRead != true || music && item.Tags?.MusicRead != true)).ToList();
            var read = await Task.Run(() => work.Select(item => ReadBatchTags(item.Path, item.Tags, photo, music)).ToList());
            for (var index = 0; index < work.Count; index++) work[index].Tags = read[index];
            reading--;
            if (!closed) Recompute();
        }

        void Recompute()
        {
            if (reading == 0)
            {
                var photo = NeedsPhotoTags(rules, sortMode) && items.Any(item => !item.Folder && item.Tags?.PhotoRead != true);
                var music = NeedsMusicTags(rules) && items.Any(item => !item.Folder && item.Tags?.MusicRead != true);
                if (photo || music) ReadTags(photo, music);
            }
            names = BatchNames(items, rules, includeExtension, sortMode);
            var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < items.Count; index++) { var key = items[index].Parent + "\\" + names[index]; seen[key] = seen.GetValueOrDefault(key) + 1; }
            var rows = new List<TmRow>();
            problems = changes = 0;
            foreach (var index in BatchOrder(items, sortMode))
            {
                var item = items[index];
                var oldName = item.Stem + item.Ext;
                var fresh = names[index];
                string status;
                var wrong = false;
                if (string.Equals(fresh, oldName, StringComparison.Ordinal)) status = "Stays the same";
                else if (NameProblem(fresh) is { } problem) { status = problem; wrong = true; }
                else if (!item.Folder && item.Stem.Trim().Length > 0 && Path.GetFileNameWithoutExtension(fresh).Trim().Length == 0) { status = "The name would be empty"; wrong = true; }
                else if (seen[item.Parent + "\\" + fresh] > 1) { status = "Two items would get this name"; wrong = true; }
                else if (existing.TryGetValue(item.Parent, out var others) && others.Contains(fresh)) { status = "Another item here already has this name"; wrong = true; }
                else { status = "New name"; changes++; }
                if (wrong) problems++;
                rows.Add(new TmRow { Key = "b:" + index, IconPath = item.Path, Cells = [oldName, fresh, (wrong ? "✕  " : status == "New name" ? "✓  " : "") + status], Marker = wrong ? bad : status == "New name" ? good : null, Tip = item.Path });
            }
            table.SetRows(rows);
            summary.Text = reading > 0 ? "Reading dates and song info from the files…"
                : problems > 0 ? $"{problems} name{(problems == 1 ? "" : "s")} cannot be used. Look for ✕ in the list. Rename is off until {(problems == 1 ? "it is" : "they are")} fixed."
                : Empty() ? "Pick a card on the left to start."
                : changes == 0 ? "Nothing would change yet."
                : $"{changes} of {items.Count} items get a new name. Ctrl+Z brings the old names back.";
            summary.Foreground = problems > 0 && reading == 0 ? bad : Muted;
            if (apply != null) apply.IsEnabled = reading == 0 && problems == 0 && changes > 0;
            RefreshDemo();
        }

        // ---- Small parts ----

        TextBox Field(string label, string value, Action<string> set, double width = 200, bool digits = false)
        {
            var box = new TextBox { Text = value, MinHeight = 30, Width = width, Padding = new Thickness(7, 3, 7, 3), HorizontalAlignment = HorizontalAlignment.Left };
            AutomationProperties.SetName(box, label);
            if (digits) box.PreviewTextInput += (_, e) => e.Handled = !e.Text.All(letter => char.IsDigit(letter) || letter == '-');
            box.TextChanged += (_, _) => { set(box.Text); Recompute(); };
            return box;
        }
        TextBox Number(string label, int value, Action<int> set) => Field(label, value.ToString(CultureInfo.InvariantCulture), text => set(int.TryParse(text, out var number) ? number : 0), 64, digits: true);
        ComboBox Pick(string label, string[] choices, int selected, Action<int> set, double width = 200, bool rebuild = false)
        {
            var combo = new ComboBox { ItemsSource = choices, SelectedIndex = Math.Clamp(selected, 0, choices.Length - 1), Width = width, HorizontalAlignment = HorizontalAlignment.Left };
            combo.SetResourceReference(StyleProperty, "FylrSettingsComboBox");
            combo.MinHeight = 30;
            combo.Padding = new Thickness(9, 4, 28, 4);
            AutomationProperties.SetName(combo, label);
            combo.SelectionChanged += (_, _) => { set(Math.Max(0, combo.SelectedIndex)); if (rebuild) RebuildRules(); else Recompute(); };
            return combo;
        }
        CheckBox Check(string label, bool value, Action<bool> set)
        {
            var box = new CheckBox { Content = label, IsChecked = value, Margin = new Thickness(0, 16, 14, 6), VerticalAlignment = VerticalAlignment.Center };
            box.Checked += (_, _) => { set(true); Recompute(); };
            box.Unchecked += (_, _) => { set(false); Recompute(); };
            return box;
        }
        FrameworkElement Labelled(string label, FrameworkElement control)
        {
            var stack = new StackPanel { Margin = new Thickness(0, 0, 12, 7) };
            stack.Children.Add(Text(label, 11.5, Muted));
            control.Margin = new Thickness(0, 3, 0, 0);
            stack.Children.Add(control);
            return stack;
        }
        Button Small(string glyph, string label, Action click)
        {
            var button = Capsule(glyph, label, click);
            button.Padding = Box(9, 4);
            button.Margin = new Thickness(0, 0, 7, 0);
            button.MinHeight = 28;
            return button;
        }
        // A small word-only button: the jump links and the name pieces.
        Button Chip(string label, Brush color, string tip, Action click)
        {
            var button = ButtonFor(Text(label, 11.5, color), click, tip);
            button.Background = SurfaceBrush("#27233B", "#32282042");
            button.BorderBrush = ThemeBrush("#64585078");
            button.Padding = Box(8, 2);
            button.MinHeight = 24;
            button.MinWidth = 0;
            button.Margin = new Thickness(0, 0, 5, 5);
            return button;
        }

        // ---- The boxes of the chosen card (right side, next to the demo) ----

        void RebuildSetup()
        {
            setup.Children.Clear();
            if (Empty() && !custom)
            {
                setup.Children.Add(Text("Three steps", 14, Ink, FontWeights.SemiBold));
                setup.Children.Add(RenameLine("1.  Pick a card on the left.", 12.5, Muted, 7));
                setup.Children.Add(RenameLine("2.  Check the new names in the list below.", 12.5, Muted, 4));
                setup.Children.Add(RenameLine("3.  Press Rename.", 12.5, Muted, 4));
                setup.Children.Add(RenameLine("Point at any card to watch what it does.", 12.5, Faint, 10));
                return;
            }
            setup.Children.Add(Text(custom ? chosenSaved ?? "Your own steps" : chosenSaved ?? chosen!.Title, 14, Ink, FontWeights.SemiBold));
            if (custom) setup.Children.Add(RenameLine(advancedOpen ? "Change the steps on the left." : "Made in Advanced. Open Advanced to change the steps.", 12.5, Muted, 5));
            else if (chosenSaved != null) setup.Children.Add(RenameLine("My preset · " + chosen!.Title, 12, Faint, 2));
            if (!custom && chosen!.Inputs.Length > 0)
            {
                var boxes = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
                var card = chosen;
                for (var index = 0; index < card.Inputs.Length; index++)
                {
                    var input = card.Inputs[index];
                    var at = index;
                    void Set(string value)
                    {
                        values[at] = value;
                        var plan = card.Build(values);
                        rules = plan.Rules;
                        sortMode = plan.Sort;
                        includeExtension = plan.WithExtension;
                    }
                    FrameworkElement control = input.Kind switch
                    {
                        RenameInputKind.Choice => Pick(input.Label, input.Choices!, Whole(values, at), choice => Set(choice.ToString(CultureInfo.InvariantCulture)), input.Width),
                        RenameInputKind.Number => Field(input.Label, values[at], Set, input.Width, digits: true),
                        _ => Field(input.Label, values[at], Set, input.Width)
                    };
                    AutomationProperties.SetAutomationId(control, "RenameInput:" + index);
                    boxes.Children.Add(Labelled(input.Label, control));
                }
                setup.Children.Add(boxes);
            }
            else if (!custom) setup.Children.Add(RenameLine("Nothing to fill in. Check the list below.", 12.5, Muted, 6));

            var tools = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            if (!custom)
            {
                var help = Small("", helpOpen ? "Hide help" : "Help for this card", () => { helpOpen = !helpOpen; RebuildSetup(); });
                AutomationProperties.SetAutomationId(help, "RenameCardHelp");
                tools.Children.Add(help);
            }
            if (!Empty())
            {
                var save = Small("", "Save as my preset", () => { savingName = !savingName; RebuildSetup(); });
                AutomationProperties.SetAutomationId(save, "RenameSavePreset");
                tools.Children.Add(save);
            }
            setup.Children.Add(tools);
            if (savingName && !Empty())
            {
                var row = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
                var nameBox = new TextBox { Text = chosenSaved ?? "", MinHeight = 30, Width = 190, Padding = new Thickness(7, 3, 7, 3) };
                AutomationProperties.SetName(nameBox, "Name for my preset");
                AutomationProperties.SetAutomationId(nameBox, "RenamePresetName");
                void Keep()
                {
                    var name = nameBox.Text.Trim();
                    if (name.Length == 0) { nameBox.Focus(); return; }
                    var saved = new SavedRenamePreset { Name = name };
                    if (!custom && chosen != null) { saved.Base = chosen.Id; saved.Values = values.ToList(); }
                    else { saved.Rules = rules.Select(ToSaved).ToList(); saved.Sort = sortMode; saved.WithExtension = includeExtension; }
                    prefs.RenamePresets.RemoveAll(other => string.Equals(other.Name, name, StringComparison.OrdinalIgnoreCase));
                    prefs.RenamePresets.Insert(0, saved);
                    Save();
                    savingName = false;
                    chosenSaved = name;
                    RebuildGallery();
                    RebuildSetup();
                    Notify("Saved “" + name + "” under My presets.");
                }
                nameBox.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Keep(); } };
                var keep = Small("", "Save", Keep);
                AutomationProperties.SetAutomationId(keep, "RenamePresetSave");
                keep.VerticalAlignment = VerticalAlignment.Bottom;
                keep.Margin = new Thickness(0, 0, 0, 7);
                row.Children.Add(Labelled("Give it a name", nameBox));
                row.Children.Add(keep);
                setup.Children.Add(row);
                nameBox.Loaded += (_, _) => { nameBox.Focus(); nameBox.SelectAll(); };
            }
            if (helpOpen && !custom)
                foreach (var line in chosen!.Help) setup.Children.Add(RenameLine("•  " + line, 12.5, Muted, 5));
        }

        // Shows which card is in use. "marking" tells the cards that this is not the user picking one.
        var marking = false;
        void Mark()
        {
            marking = true;
            foreach (var entry in cards)
                entry.Card.IsChecked = entry.Saved != null ? entry.Saved.Name == chosenSaved : !custom && chosenSaved == null && entry.Preset == chosen;
            marking = false;
        }

        void Choose(RenamePreset preset, string[]? answers = null, string? savedName = null)
        {
            pointed = null;
            chosen = preset;
            values = answers ?? preset.Defaults;
            chosenSaved = savedName;
            custom = false;
            savingName = false;
            var plan = preset.Build(values);
            rules = plan.Rules;
            sortMode = plan.Sort;
            includeExtension = plan.WithExtension;
            Mark();
            RebuildSetup();
            RebuildRules();
        }

        void ChooseSaved(SavedRenamePreset saved)
        {
            var (plan, origin, answers) = OpenSaved(saved);
            if (origin != null) { Choose(origin, answers, saved.Name); return; }
            pointed = null;
            chosen = null;
            chosenSaved = saved.Name;
            custom = true;
            savingName = false;
            rules = plan.Rules;
            sortMode = plan.Sort;
            includeExtension = plan.WithExtension;
            Mark();
            RebuildSetup();
            RebuildRules();
        }

        // ---- The cards (left side) ----

        void Watch(ToggleButton card, RenamePreset preset)
        {
            card.MouseEnter += (_, _) => { pointed = preset; RefreshDemo(); };
            card.MouseLeave += (_, _) => { if (pointed == preset) { pointed = null; RefreshDemo(); } };
            card.GotKeyboardFocus += (_, _) => { pointed = preset; RefreshDemo(); };
            card.LostKeyboardFocus += (_, _) => { if (pointed == preset) { pointed = null; RefreshDemo(); } };
        }

        UniformGrid Shelf(string heading)
        {
            var label = Text(heading, 12.5, Muted, FontWeights.SemiBold);
            label.Margin = new Thickness(1, gallery.Children.Count == 0 ? 0 : 9, 0, 7);
            label.Tag = heading;
            AutomationProperties.SetHeadingLevel(label, AutomationHeadingLevel.Level2);
            gallery.Children.Add(label);
            var shelf = new UniformGrid { Columns = 2, VerticalAlignment = VerticalAlignment.Top };
            gallery.Children.Add(shelf);
            return shelf;
        }

        void RebuildGallery()
        {
            gallery.Children.Clear();
            cards.Clear();
            if (prefs.RenamePresets.Count > 0)
            {
                var mine = Shelf("My presets");
                foreach (var saved in prefs.RenamePresets.ToList())
                {
                    var (plan, origin, _) = OpenSaved(saved);
                    var samples = origin?.Samples ?? GenericRenameSamples;
                    var about = origin != null ? "My preset · " + origin.Title : "My preset · my own steps";
                    var asCard = new RenamePreset("saved:" + saved.Name, "My presets", saved.Name, about, samples, [], _ => plan, [], origin?.SampleFolder ?? "Holiday");
                    var card = RenameCard(saved.Name, about, RenameExample(asCard)[0], "RenameCard:saved:" + saved.Name);
                    card.Checked += (_, _) => { if (!marking) ChooseSaved(saved); };
                    void Forget()
                    {
                        prefs.RenamePresets.Remove(saved);
                        Save();
                        if (chosenSaved == saved.Name) chosenSaved = null;
                        RebuildGallery();
                        RebuildSetup();
                        Notify("Removed “" + saved.Name + "” from My presets.");
                    }
                    card.KeyDown += (_, e) => { if (e.Key == Key.Delete) { e.Handled = true; Forget(); } };
                    card.ContextMenu = AcrylicMenu();
                    card.ContextMenu.Items.Add(MenuAction("Delete this preset", Forget));
                    var remove = ButtonFor(Glyph("", 9, Muted), Forget, "Delete my preset “" + saved.Name + "”");
                    remove.MinWidth = remove.MinHeight = 0;
                    remove.Width = remove.Height = 20;
                    remove.Padding = new Thickness(0);
                    remove.Background = Clear;
                    remove.HorizontalAlignment = HorizontalAlignment.Right;
                    remove.VerticalAlignment = VerticalAlignment.Top;
                    remove.Margin = new Thickness(0, 5, 12, 0);
                    AutomationProperties.SetAutomationId(remove, "RenameDelete:" + saved.Name);
                    var holder = new Grid();
                    holder.Children.Add(card);
                    holder.Children.Add(remove);
                    Watch(card, asCard);
                    cards.Add((card, null, saved));
                    mine.Children.Add(holder);
                }
            }
            foreach (var group in RenameGroups)
            {
                var shelf = Shelf(group);
                foreach (var preset in RenamePresets.Where(preset => preset.Group == group))
                {
                    var card = RenameCard(preset.Title, preset.About, RenameExample(preset)[0], "RenameCard:" + preset.Id);
                    card.Checked += (_, _) => { if (!marking) Choose(preset); };
                    Watch(card, preset);
                    cards.Add((card, preset, null));
                    shelf.Children.Add(card);
                }
            }
            Mark();
        }

        // ---- Advanced: your own steps ----

        void RebuildRules()
        {
            ruleList.Children.Clear();
            if (advancedOpen)
            {
                foreach (var rule in rules.ToList()) ruleList.Children.Add(RuleCard(rule));
                if (rules.Count == 0) ruleList.Children.Add(RenameLine("No steps yet. Press “Add a step”.", 12.5, Muted, 4));
            }
            Recompute();
        }

        // Any change made in Advanced turns the set-up into the user's own steps.
        void Mine()
        {
            if (custom && chosenSaved == null) return;
            custom = true;
            chosenSaved = null;
            Mark();
            RebuildSetup();
        }

        FrameworkElement RuleCard(RenameRule rule)
        {
            TextBox Words(string label, string value, Action<string> set, double width = 170) => Field(label, value, text => { Mine(); set(text); }, width);
            TextBox Count(string label, int value, Action<int> set) => Number(label, value, number => { Mine(); set(number); });
            ComboBox Choice(string label, string[] choices, int selected, Action<int> set, double width = 200) => Pick(label, choices, selected, index => { Mine(); set(index); }, width, rebuild: true);
            CheckBox Tick(string label, bool value, Action<bool> set) => Check(label, value, on => { Mine(); set(on); });
            void Add(Panel panel, string label, FrameworkElement control) => panel.Children.Add(Labelled(label, control));

            var row = new WrapPanel();
            FrameworkElement? extra = null;
            switch (rule.Kind)
            {
                case RuleKind.Template:
                {
                    var name = Words("New name", rule.A, text => rule.A = text, 400);
                    Add(row, "New name. Click a piece below to add it.", name);
                    // The pieces a name can be built from. A click puts the piece where the cursor is.
                    var pieces = new WrapPanel { Margin = new Thickness(0, 0, 0, 3) };
                    foreach (var (piece, means, example) in RenamePieces.Where(entry => !entry.Piece.Contains(':')))
                    {
                        var chip = Chip(piece, Violet, "Add " + piece + ": " + means + ", like " + example, () =>
                        {
                            var at = Math.Clamp(name.CaretIndex > 0 || name.IsKeyboardFocusWithin ? name.CaretIndex : name.Text.Length, 0, name.Text.Length);
                            name.Text = name.Text.Insert(at, piece);
                            name.CaretIndex = at + piece.Length;
                        });
                        pieces.Children.Add(chip);
                    }
                    var counts = new WrapPanel();
                    Add(counts, "{n} counts from", Count("Count from", rule.I1, number => rule.I1 = number));
                    Add(counts, "Step", Count("Step", rule.I2, number => rule.I2 = number));
                    Add(counts, "Digits", Count("Digits", rule.I3, number => rule.I3 = number));
                    var keepOld = Tick("No song info? Keep the old name", rule.F1, value => rule.F1 = value);
                    keepOld.Margin = new Thickness(4, 16, 0, 6);
                    keepOld.Visibility = NeedsMusicTags([rule]) ? Visibility.Visible : Visibility.Collapsed;
                    name.TextChanged += (_, _) => keepOld.Visibility = NeedsMusicTags([rule]) ? Visibility.Visible : Visibility.Collapsed;
                    counts.Children.Add(keepOld);
                    var below = new StackPanel();
                    below.Children.Add(pieces);
                    below.Children.Add(counts);
                    extra = below;
                    break;
                }
                case RuleKind.Replace:
                    Add(row, "Find", Words("Find", rule.A, text => rule.A = text));
                    Add(row, "Replace with", Words("Replace with", rule.B, text => rule.B = text));
                    row.Children.Add(Tick("Big and small letters must match", rule.F1, value => rule.F1 = value));
                    row.Children.Add(Tick("Pattern (regular expression)", rule.F2, value => rule.F2 = value));
                    break;
                case RuleKind.Case:
                    Add(row, "Change to", Choice("Change to", ["all small letters", "ALL CAPITAL LETTERS", "Every Word Starts Big", "Only the first letter big"], rule.Mode, index => rule.Mode = index, 210));
                    row.Children.Add(Tick("Also the ending", rule.F1, value => rule.F1 = value));
                    break;
                case RuleKind.Insert:
                    Add(row, "Text", Words("Text", rule.A, text => rule.A = text));
                    Add(row, "Where", Choice("Where", ["At the start", "At the end", "After some letters from the start", "Before some letters from the end"], rule.Mode, index => rule.Mode = index, 250));
                    if (rule.Mode >= 2) Add(row, "How many letters", Count("How many letters", rule.I1, number => rule.I1 = number));
                    break;
                case RuleKind.Remove:
                    Add(row, "Remove", Choice("Remove", ["The first letters", "The last letters", "Letters from place to place", "These signs", "All numbers", "Text in brackets ( ) [ ] { }", "Everything but numbers", "Copy marks: (1), - Copy, Copy of"], rule.Mode, index => rule.Mode = index, 260));
                    if (rule.Mode <= 1) Add(row, "How many", Count("How many", rule.I1, number => rule.I1 = number));
                    if (rule.Mode == 2) { Add(row, "From place", Count("From place", rule.I1, number => rule.I1 = number)); Add(row, "To place", Count("To place", rule.I2, number => rule.I2 = number)); }
                    if (rule.Mode == 3) Add(row, "Signs to remove", Words("Signs to remove", rule.A, text => rule.A = text, 130));
                    break;
                case RuleKind.Clean:
                    Add(row, "Spaces become", Choice("Spaces become", ["Spaces (no change)", "Underscore _", "Dash -", "Dot ."], rule.Mode, index => rule.Mode = index, 170));
                    row.Children.Add(Tick("Make double spaces single", rule.F1, value => rule.F1 = value));
                    row.Children.Add(Tick("Turn _ and - into spaces", rule.F2, value => rule.F2 = value));
                    row.Children.Add(Tick("Remove accents (é → e)", rule.I1 == 1, value => rule.I1 = value ? 1 : 0));
                    break;
                case RuleKind.Date:
                    Add(row, "Which date", Choice("Which date", ["Date changed", "Date created", "Today", "Date the photo was taken"], rule.Mode, index => rule.Mode = index, 200));
                    Add(row, "Where", Choice("Where", ["Before the name", "After the name"], rule.I1, index => rule.I1 = index, 150));
                    Add(row, "Looks like (yyyy-MM-dd)", Words("Date style", rule.A, text => rule.A = text, 140));
                    Add(row, "Between", Words("Between the date and the name", rule.B, text => rule.B = text, 60));
                    break;
                case RuleKind.Swap:
                    Add(row, "Sign between the parts", Words("Sign between the parts", rule.A, text => rule.A = text, 90));
                    Add(row, "Cut at", Choice("Cut at", ["The first sign", "The last sign"], rule.Mode, index => rule.Mode = index, 140));
                    break;
                default:
                    Add(row, "Ending", Choice("Ending", ["Change to…", "small letters", "CAPITAL LETTERS", "Remove it"], rule.Mode, index => rule.Mode = index, 160));
                    if (rule.Mode == 0) Add(row, "New ending", Words("New ending", rule.A, text => rule.A = text, 90));
                    break;
            }
            var header = new DockPanel();
            var tools = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(tools, Dock.Right);
            Button Tool(string glyph, string tip, Action click)
            {
                var button = ButtonFor(NavigationArtwork.ThemeCommand(glyph, 13, ActionIconColor(tip)), click, tip);
                button.Padding = new Thickness(6, 3, 6, 3);
                button.MinHeight = 26;
                button.MinWidth = 28;
                button.Margin = new Thickness(3, 0, 0, 0);
                return button;
            }
            var place = rules.IndexOf(rule);
            if (place > 0) tools.Children.Add(Tool("", "Move this step up", () => { Mine(); rules.RemoveAt(place); rules.Insert(place - 1, rule); RebuildRules(); }));
            if (place < rules.Count - 1) tools.Children.Add(Tool("", "Move this step down", () => { Mine(); rules.RemoveAt(place); rules.Insert(place + 1, rule); RebuildRules(); }));
            tools.Children.Add(Tool("", "Remove this step", () => { Mine(); rules.Remove(rule); pointedRule = null; RebuildSetup(); RebuildRules(); }));
            header.Children.Add(tools);
            header.Children.Add(Text((place + 1) + ".  " + RuleTitle(rule.Kind), 13, Ink, FontWeights.SemiBold));
            var stack = new StackPanel();
            stack.Children.Add(header);
            stack.Children.Add(RenameLine(RuleHelp(rule.Kind), 12, Muted, 1));
            row.Margin = new Thickness(0, 8, 0, 0);
            stack.Children.Add(row);
            if (extra != null) stack.Children.Add(extra);
            var card = new Border { Child = stack, Padding = new Thickness(12, 9, 8, 4), Margin = new Thickness(0, 0, 4, 8), CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1) };
            card.SetResourceReference(Border.BackgroundProperty, "FylrPickerActionFill");
            card.SetResourceReference(Border.BorderBrushProperty, "FylrChromeEdge");
            // Pointing at a step plays that step alone.
            card.MouseEnter += (_, _) => { pointedRule = rule; RefreshDemo(); };
            card.MouseLeave += (_, _) => { if (pointedRule == rule) { pointedRule = null; RefreshDemo(); } };
            return card;
        }

        // ---- Layout ----

        var galleryScroll = new ScrollViewer { Content = gallery, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        RenameCardKeys(gallery, () => cards.Select(entry => entry.Card).ToList());
        // Tab steps into the cards once; the arrow keys move between them.
        KeyboardNavigation.SetTabNavigation(gallery, KeyboardNavigationMode.Once);
        var question = Text("What do you want to do?", 15, Ink, FontWeights.SemiBold);
        question.Margin = new Thickness(1, 0, 0, 8);
        // Small links that jump to a group of cards.
        var jumps = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        foreach (var (label, group) in new[] { ("Numbers", "Number them"), ("Add", "Add text"), ("Change", "Change or remove text"), ("Letters", "Capital and small letters"), ("Spaces", "Spaces and tidy up"), ("Dates", "Dates"), ("Ending", "File ending"), ("Photos, shows, music", "Photos, shows and music") })
            jumps.Children.Add(Chip(label, Muted, "Go to “" + group + "”", () =>
            {
                if (gallery.Children.OfType<TextBlock>().FirstOrDefault(heading => Equals(heading.Tag, group)) is not { } heading) return;
                galleryScroll.ScrollToVerticalOffset(heading.TranslatePoint(new Point(0, 0), gallery).Y - 2);
                cards.FirstOrDefault(entry => entry.Preset?.Group == group).Card?.Focus();
            }));
        var presetsPage = new DockPanel();
        Put(presetsPage, question, Dock.Top);
        Put(presetsPage, jumps, Dock.Top);
        presetsPage.Children.Add(galleryScroll);

        var advancedTitle = Text("Advanced: your own steps", 15, Ink, FontWeights.SemiBold);
        var advancedNote = RenameLine("Steps run from top to bottom. Point at a step to watch it.", 12.5, Muted, 3);
        advancedNote.Margin = new Thickness(1, 3, 0, 10);
        var sort = Pick("Count the items in this order", ["As listed in the folder", "By name", "By date changed", "By date created", "By size", "By date the photo was taken"], 0, index => { if (advancedOpen && index != sortMode) { Mine(); sortMode = index; } }, 200);
        var withExtension = Check("Steps can change the ending", false, value => { if (advancedOpen && value != includeExtension) { Mine(); includeExtension = value; } });
        withExtension.Margin = new Thickness(4, 16, 0, 6);
        var options = new WrapPanel();
        options.Children.Add(Labelled("Count the items", sort));
        options.Children.Add(withExtension);
        var add = Small("", "Add a step", () => { });
        AutomationProperties.SetAutomationId(add, "RenameAddStep");
        add.Click += (_, _) =>
        {
            var menu = AcrylicMenu();
            foreach (RuleKind kind in Enum.GetValues<RuleKind>())
            {
                var picked = kind;
                var sample = RuleExample(picked);
                var entry = MenuAction(RuleTitle(kind), () => { Mine(); rules.Add(NewRule(picked)); pointedRule = null; RebuildSetup(); RebuildRules(); });
                entry.ToolTip = RuleHelp(kind);
                entry.MouseEnter += (_, _) => { pointedRule = sample; RefreshDemo(); };
                entry.MouseLeave += (_, _) => { if (pointedRule == sample) { pointedRule = null; RefreshDemo(); } };
                menu.Items.Add(entry);
            }
            menu.Closed += (_, _) => { pointedRule = null; RefreshDemo(); };
            menu.PlacementTarget = add;
            add.ContextMenu = menu;
            menu.IsOpen = true;
        };
        var advancedPage = new DockPanel { Visibility = Visibility.Collapsed };
        Put(advancedPage, advancedTitle, Dock.Top);
        Put(advancedPage, advancedNote, Dock.Top);
        Put(advancedPage, options, Dock.Bottom);
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Margin = new Thickness(0, 2, 0, 10);
        Put(advancedPage, add, Dock.Bottom);
        advancedPage.Children.Add(new ScrollViewer { Content = ruleList, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false });

        Button? advancedToggle = null;
        void ShowAdvanced(bool open)
        {
            pointed = null;
            pointedRule = null;
            presetsPage.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
            advancedPage.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            if (open)
            {
                // Advanced starts from the card that is picked, so its steps can be changed or added to.
                sort.SelectedIndex = sortMode;
                withExtension.IsChecked = includeExtension;
            }
            advancedOpen = open;
            advancedToggle!.Content = Inline(open ? "" : "", open ? "Back to the cards" : "Advanced: your own steps", Ink, 12);
            AutomationProperties.SetName(advancedToggle, open ? "Back to the cards" : "Advanced: your own steps");
            advancedToggle.ToolTip = open ? "Go back to the ready-made cards" : "Combine several steps yourself";
            RebuildSetup();
            RebuildRules();
        }
        advancedToggle = Small("", "Advanced: your own steps", () => ShowAdvanced(!advancedOpen));
        AutomationProperties.SetAutomationId(advancedToggle, "RenameAdvanced");
        advancedToggle.ToolTip = "Combine several steps yourself";
        advancedToggle.HorizontalAlignment = HorizontalAlignment.Left;
        advancedToggle.Margin = new Thickness(0, 8, 0, 0);

        var left = new DockPanel { Margin = new Thickness(0, 0, 16, 0) };
        Put(left, advancedToggle, Dock.Bottom);
        var pages = new Grid();
        pages.Children.Add(presetsPage);
        pages.Children.Add(advancedPage);
        left.Children.Add(pages);

        var top = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.05, GridUnitType.Star), MinWidth = 300 });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.Children.Add(demoPanel);
        demoPanel.VerticalAlignment = VerticalAlignment.Top;
        setup.Margin = new Thickness(16, 2, 0, 0);
        At(top, setup, 0, 1);

        var preview = new DockPanel();
        var previewTitle = Text($"Your {items.Count} items", 13, Muted, FontWeights.SemiBold);
        previewTitle.Margin = new Thickness(1, 0, 0, 4);
        Put(preview, top, Dock.Top);
        Put(preview, previewTitle, Dock.Top);
        preview.Children.Add(table.Root);

        var grid = new Grid { Margin = new Thickness(18, 14, 18, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(476), MinWidth = 380 });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(left);
        At(grid, preview, 0, 1);

        var footer = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(buttons, Dock.Right);
        var cancel = PickerAction("", "Cancel", () => dialog!.Close());
        cancel.IsCancel = true;
        cancel.Margin = new Thickness(0, 0, 8, 0);
        apply = PickerAction("", "Rename", () => { });
        apply.IsEnabled = false;
        apply.IsDefault = true;
        apply.SetResourceReference(Control.BackgroundProperty, "FylrPickerPrimaryFill");
        AutomationProperties.SetAutomationId(apply, "RenameApply");
        apply.Click += (_, _) =>
        {
            if (reading > 0 || problems > 0 || changes == 0) return;
            var plan = Enumerable.Range(0, items.Count).Where(index => names[index] != items[index].Stem + items[index].Ext).Select(index => (From: items[index].Path, Parent: items[index].Parent, To: Path.Combine(items[index].Parent, names[index]))).ToList();
            dialog!.Close();
            ApplyBatchRename(plan);
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(apply);
        var guide = PickerAction("", "How it works", () => OpenRenameGuide(dialog!, custom ? null : chosen?.Id));
        AutomationProperties.SetAutomationId(guide, "RenameGuide");
        guide.Margin = new Thickness(0, 0, 14, 0);
        guide.ToolTip = "A short guide, with a demo for every card (F1)";
        Put(footer, guide, Dock.Left);
        footer.Children.Add(buttons);
        footer.Children.Add(summary);
        summary.VerticalAlignment = VerticalAlignment.Center;
        summary.TextWrapping = TextWrapping.Wrap;
        var content = new DockPanel();
        Put(content, PickerBand(footer, "FylrPickerFooterFill", new Thickness(0, 1, 0, 0), Box(16, 10)), Dock.Bottom);
        Put(content, grid);
        dialog = PickerWindow($"Batch rename · {items.Count} items", content, Math.Min(1240, SystemParameters.WorkArea.Width * .94), Math.Min(800, SystemParameters.WorkArea.Height * .92), this, resizable: true);
        dialog.MinWidth = 900;
        dialog.MinHeight = 560;
        dialog.PreviewKeyDown += (_, e) => { if (e.Key == Key.F1) { e.Handled = true; OpenRenameGuide(dialog, custom ? null : chosen?.Id); } };
        dialog.Closed += (_, _) => { closed = true; renameGuide?.Close(); };
        dialog.ShowActivated = !visualTest;
        RebuildGallery();
        RebuildSetup();
        RebuildRules();
        dialog.Show();
        // Start on the first card, so the arrow keys and Enter work at once.
        dialog.Dispatcher.BeginInvoke(() => cards.FirstOrDefault(entry => entry.Preset != null).Card?.Focus(), System.Windows.Threading.DispatcherPriority.Input);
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
