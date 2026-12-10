using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// Batch rename: the naming engine, every ready-made card, and the dialog itself (pick a card, fill in a box, rename,
// undo, conflicts, saved presets, the guide and Advanced). Nothing here sends mouse or keyboard input to the desktop:
// controls are driven inside the process. Run on an interactive Windows desktop:
//   dotnet run --project tests/FileActionsSmoke -- --batch-rename <work folder> [folder for screenshots]
static partial class Program
{
    const BindingFlags S = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    static IEnumerable<DependencyObject> Tree(DependencyObject root)
    {
        yield return root;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            foreach (var child in Tree(VisualTreeHelper.GetChild(root, index))) yield return child;
    }

    static void Shot(Window window, string? folder, string name)
    {
        if (folder == null) return;
        Directory.CreateDirectory(folder);
        window.UpdateLayout();
        Pump(150);
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(folder, name + ".png"));
        encoder.Save(stream);
    }

    static Window? BatchWindow() => Application.Current.Windows.OfType<Window>().FirstOrDefault(candidate => candidate.Title.StartsWith("Batch rename") && !candidate.Title.Contains("How it works"));

    static T Part<T>(Window window, string id) where T : FrameworkElement =>
        Tree(window).OfType<T>().FirstOrDefault(element => AutomationProperties.GetAutomationId(element) == id) ?? throw new InvalidOperationException("Not found in the window: " + id);

    static bool Has(Window window, string id) => Tree(window).OfType<FrameworkElement>().Any(element => AutomationProperties.GetAutomationId(element) == id);

    // What a screen reader's "select" does to a card.
    static void Select(ToggleButton card) => card.IsChecked = true;

    static void Press(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    static void MakeFiles(string folder, params string[] names)
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        var stamp = new DateTime(2024, 7, 14, 15, 30, 0);
        for (var index = 0; index < names.Length; index++)
        {
            var path = Path.Combine(folder, names[index]);
            File.WriteAllText(path, "content of " + names[index]);
            File.SetLastWriteTime(path, stamp.AddDays(index));
        }
    }

    // A tiny MP3: an ID3v2.3 tag (title, artist, track) and a few silent frames.
    static void Song(string path, string title, string artist, int track)
    {
        byte[] Frame(string id, string text)
        {
            var body = new byte[] { 0 }.Concat(System.Text.Encoding.Latin1.GetBytes(text)).ToArray();
            return System.Text.Encoding.ASCII.GetBytes(id).Concat(new byte[] { (byte)(body.Length >> 24), (byte)(body.Length >> 16), (byte)(body.Length >> 8), (byte)body.Length, 0, 0 }).Concat(body).ToArray();
        }
        var frames = Frame("TIT2", title).Concat(Frame("TPE1", artist)).Concat(Frame("TRCK", track.ToString())).ToArray();
        var size = frames.Length;
        var header = new byte[] { (byte)'I', (byte)'D', (byte)'3', 3, 0, 0, (byte)(size >> 21 & 127), (byte)(size >> 14 & 127), (byte)(size >> 7 & 127), (byte)(size & 127) };
        var audio = new byte[417 * 24];
        for (var at = 0; at < audio.Length; at += 417) { audio[at] = 0xFF; audio[at + 1] = 0xFB; audio[at + 2] = 0x90; audio[at + 3] = 0x00; }
        File.WriteAllBytes(path, header.Concat(frames).Concat(audio).ToArray());
    }

    static string[] Names(string folder) => Directory.GetFiles(folder).Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal).ToArray()!;

    static Window OpenBatch(Window window, string folder)
    {
        Call(window, "OpenBatchRename", (object)Directory.GetFiles(folder).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray());
        Pump(700);
        return BatchWindow() ?? throw new InvalidOperationException("the batch rename window did not open");
    }

    // One full round: open on the folder, pick a card, fill in its boxes, rename, check the disk, undo, check again.
    static void RenameRound(Window window, string folder, string card, string[]? answers, string[] expected, string what)
    {
        var before = Names(folder);
        var contents = before.ToDictionary(name => File.ReadAllText(Path.Combine(folder, name)), name => name);
        var dialog = OpenBatch(window, folder);
        Select(Part<ToggleButton>(dialog, "RenameCard:" + card));
        Pump(200);
        for (var index = 0; index < (answers?.Length ?? 0); index++)
        {
            if (answers![index] == null) continue;
            var input = Part<FrameworkElement>(dialog, "RenameInput:" + index);
            if (input is TextBox box) box.Text = answers[index];
            else ((ComboBox)input).SelectedIndex = int.Parse(answers[index]);
        }
        Until(() => Part<Button>(dialog, "RenameApply").IsEnabled, what + ": Rename did not become available (" + Part<TextBlock>(dialog, "RenameSummary").Text + ")");
        Press(Part<Button>(dialog, "RenameApply"));
        Until(() => Names(folder).SequenceEqual(expected.OrderBy(name => name, StringComparer.Ordinal)), what + ": the names on disk are " + string.Join(" | ", Names(folder)));
        Check(contents.All(pair => Directory.GetFiles(folder).Count(path => File.ReadAllText(path) == pair.Key) == 1), what + " (" + string.Join(" | ", Names(folder)) + "), no file lost");
        Pump(400);
        Call(window, "UndoOrRedo", false);
        Until(() => Names(folder).SequenceEqual(before), what + ": undo did not bring the old names back, on disk: " + string.Join(" | ", Names(folder)));
        Check(contents.All(pair => File.ReadAllText(Path.Combine(folder, pair.Value)) == pair.Key), what + ": one undo brings every old name back");
        Pump(300);
    }

    static void VerifyBatchRename(Window window, string work, string? shots)
    {
        // ---- The engine and the cards ----
        var presets = (Array)Browser.GetField("RenamePresets", S)!.GetValue(null)!;
        var presetType = presets.GetType().GetElementType()!;
        var example = Browser.GetMethods(S).Single(method => method.Name == "RenameExample" && method.GetParameters().Length == 2 && method.GetParameters()[0].ParameterType == presetType);
        var problem = Browser.GetMethod("NameProblem", S)!;
        var examples = new Dictionary<string, string[]>();
        foreach (var preset in presets)
        {
            var id = (string)presetType.GetProperty("Id")!.GetValue(preset)!;
            var pairs = ((IEnumerable)example.Invoke(null, [preset, null])!).Cast<ITuple>().ToArray();
            examples[id] = pairs.Select(pair => (string)pair[1]!).ToArray();
            if (!pairs.All(pair => (string)pair[0]! != (string)pair[1]! && problem.Invoke(null, [pair[1]]) == null) || pairs.Select(pair => (string)pair[1]!).Distinct().Count() != pairs.Length)
                throw new InvalidOperationException("card " + id + " has a broken example: " + string.Join(" | ", pairs.Select(pair => pair[0] + " -> " + pair[1])));
            var title = (string)presetType.GetProperty("Title")!.GetValue(preset)!;
            var help = (string[])presetType.GetProperty("Help")!.GetValue(preset)!;
            if (title.Length == 0 || help.Length == 0) throw new InvalidOperationException("card " + id + " has no title or help");
        }
        Check(presets.Length >= 35, presets.Length + " ready-made cards each change all their sample names into valid, different names and carry their own help");
        void Expect(string id, params string[] wanted) =>
            Check(examples[id].SequenceEqual(wanted), id + " gives " + string.Join(" | ", examples[id]));
        Expect("number-name", "Holiday 001.jpg", "Holiday 002.jpg", "Holiday 003.jpg");
        Expect("number-start", "01 Beach.jpg", "02 Dinner.jpg", "03 Sunset.jpg");
        Expect("add-folder", "Paris 2024 - Beach.jpg", "Paris 2024 - Dinner.jpg", "Paris 2024 - Sunset.jpg");
        Expect("remove-first", "4821.jpg", "4822.jpg", "4823.jpg");
        Expect("remove-last", "Report.docx", "Budget.xlsx", "Notes.txt");
        Expect("keep-digits", "4821.jpg", "0007.jpg", "12.jpg");
        Expect("remove-brackets", "Report.docx", "Song.mp3", "Notes.txt");
        Expect("swap", "Radio Ga Ga - Queen.mp3", "Waterloo - Abba.mp3", "Hello - Adele.mp3");
        Expect("title", "My Holiday Photo.jpg", "Dinner Party.jpg", "Sunset Beach.jpg");
        Expect("sentence", "My holiday photo.jpg", "Dinner party.jpg", "Sunset beach.jpg");
        Expect("dots-spaces", "my movie 2020.mkv", "big concert live.mp4", "road trip.mov");
        Expect("tidy", "Holiday photo.jpg", "Dinner party.jpg", "Sunset beach.jpg");
        Expect("copy-marks", "Report.docx", "Budget.xlsx", "Notes.txt");
        Expect("accents", "Cafe menu.pdf", "Resume.docx", "Senor Lopez.txt");
        Expect("date-start", "2024-07-14 Beach.jpg", "2024-07-14 Dinner.jpg", "2024-07-14 Sunset.jpg");
        Expect("ext-change", "Beach.jpg", "Dinner.jpg", "Sunset.jpg");
        Expect("ext-upper", "Beach.JPG", "Dinner.JPG", "Sunset.JPG");
        Expect("photos", "2024-07-10 001.jpg", "2024-07-10 002.jpg", "2024-07-10 003.jpg");
        Expect("photos-time", "2024-07-10 10.00.00.jpg", "2024-07-10 11.07.00.jpg", "2024-07-10 12.14.00.jpg");
        Expect("episodes", "My Show S01E01.mkv", "My Show S01E02.mkv", "My Show S01E03.mkv");
        Expect("music", "01 - Blue Sky.mp3", "02 - Night Drive.mp3", "03 - Home Again.mp3");
        Expect("music-artist", "Queen - Blue Sky.mp3", "Queen - Night Drive.mp3", "Queen - Home Again.mp3");

        // ---- The dialog, on real files ----
        Call(window, "BuildFrame");
        Call(window, "InitializeViewportWork");
        Call(window, "RenderAll");
        window.Left = -20000; window.Top = 0; window.Width = 1200; window.Height = 800;
        window.ShowActivated = false; window.ShowInTaskbar = false;
        window.Show();
        Pump(600);

        var photos = Path.Combine(work, "photos");
        MakeFiles(photos, "IMG_4821.JPG", "IMG_4822.JPG", "IMG_4823.JPG");
        RenameRound(window, photos, "number-name", ["Trip", "5", null!], ["Trip 005.JPG", "Trip 006.JPG", "Trip 007.JPG"], "Number them: same name with a number, from 5");
        RenameRound(window, photos, "replace", ["img_", "Photo "], ["Photo 4821.JPG", "Photo 4822.JPG", "Photo 4823.JPG"], "Change text: replace");
        RenameRound(window, photos, "ext-lower", null, ["IMG_4821.jpg", "IMG_4822.jpg", "IMG_4823.jpg"], "File ending: small letters (a change of case only)");
        RenameRound(window, photos, "date-end", ["0", "1"], ["IMG_4821 20240714.JPG", "IMG_4822 20240715.JPG", "IMG_4823 20240716.JPG"], "Dates: date changed at the end");
        RenameRound(window, photos, "photos-time", null, ["2024-07-14 15.30.00.JPG", "2024-07-15 15.30.00.JPG", "2024-07-16 15.30.00.JPG"], "Photos: no taken date in these files, so the date changed is used");

        var mixed = Path.Combine(work, "mixed");
        MakeFiles(mixed, "holiday  photo (1).jpg", "Report final - Copy.docx", "Copy of budget_2024.xlsx", "Queen - Bohemian Rhapsody.mp3", "my.movie.2020.mkv");
        RenameRound(window, mixed, "copy-marks", null, ["holiday  photo.jpg", "Report final.docx", "budget_2024.xlsx", "Queen - Bohemian Rhapsody.mp3", "my.movie.2020.mkv"], "Tidy up: remove copy marks");
        RenameRound(window, mixed, "upper", null, ["HOLIDAY  PHOTO (1).jpg", "REPORT FINAL - COPY.docx", "COPY OF BUDGET_2024.xlsx", "QUEEN - BOHEMIAN RHAPSODY.mp3", "MY.MOVIE.2020.mkv"], "Letters: all capitals");
        RenameRound(window, mixed, "swap", ["-"], ["holiday  photo (1).jpg", "Copy - Report final.docx", "Copy of budget_2024.xlsx", "Bohemian Rhapsody - Queen.mp3", "my.movie.2020.mkv"], "Change text: swap two parts");
        RenameRound(window, mixed, "spaces-underscore", null, ["holiday__photo_(1).jpg", "Report_final_-_Copy.docx", "Copy_of_budget_2024.xlsx", "Queen_-_Bohemian_Rhapsody.mp3", "my.movie.2020.mkv"], "Spaces: spaces to _");

        // Songs: the track number and the title come from the file's own tags; a file without them keeps its name.
        var music = Path.Combine(work, "music");
        MakeFiles(music, "notes.txt");
        Song(Path.Combine(music, "track_a.mp3"), "Blue Sky", "Queen", 2);
        Song(Path.Combine(music, "track_b.mp3"), "Night: Drive", "Abba", 11);
        RenameRound(window, music, "music", null, ["02 - Blue Sky.mp3", "11 - Night- Drive.mp3", "notes.txt"], "Music: track and title from the song's tags");
        RenameRound(window, music, "music-artist", null, ["Queen - Blue Sky.mp3", "Abba - Night- Drive.mp3", "notes.txt"], "Music: artist and title from the song's tags");

        // ---- Conflicts and bad names block Rename ----
        var dialog = OpenBatch(window, photos);
        var apply = Part<Button>(dialog, "RenameApply");
        var summary = Part<TextBlock>(dialog, "RenameSummary");
        Check(!apply.IsEnabled && summary.Text.StartsWith("Pick a card"), "nothing is picked at first: Rename is off and the window says “" + summary.Text + "”");
        Shot(dialog, shots, "01-gallery-dark");
        Select(Part<ToggleButton>(dialog, "RenameCard:remove-digits"));
        Pump(300);
        Check(!apply.IsEnabled && summary.Text.StartsWith("3 names cannot be used"), "three files that would all be named IMG_.JPG block Rename: “" + summary.Text + "”");
        Shot(dialog, shots, "02-conflict-blocked-dark");
        Select(Part<ToggleButton>(dialog, "RenameCard:add-start"));
        Pump(200);
        Part<TextBox>(dialog, "RenameInput:0").Text = "a/b ";
        Pump(200);
        Check(!apply.IsEnabled && summary.Text.Contains("cannot be used"), "a sign Windows does not allow blocks Rename");
        Part<TextBox>(dialog, "RenameInput:0").Text = "Trip ";
        Pump(200);
        Check(apply.IsEnabled && summary.Text.StartsWith("3 of 3 items get a new name"), "fixing the text turns Rename back on: “" + summary.Text + "”");
        File.WriteAllText(Path.Combine(photos, "Trip IMG_4822.JPG"), "in the way");
        dialog.Close();
        dialog = OpenBatch(window, photos);
        var paths = new[] { "IMG_4821.JPG", "IMG_4822.JPG", "IMG_4823.JPG" }.Select(name => Path.Combine(photos, name)).ToArray();
        dialog.Close();
        Call(window, "OpenBatchRename", (object)paths);
        Pump(700);
        dialog = BatchWindow()!;
        Select(Part<ToggleButton>(dialog, "RenameCard:add-start"));
        Pump(300);
        Check(!Part<Button>(dialog, "RenameApply").IsEnabled && Part<TextBlock>(dialog, "RenameSummary").Text.StartsWith("1 name cannot be used"), "a name already used by another file in the folder blocks Rename");
        dialog.Close();
        File.Delete(Path.Combine(photos, "Trip IMG_4822.JPG"));

        // ---- One card picked: its boxes, its help, and the demo part-way through ----
        dialog = OpenBatch(window, mixed);
        Select(Part<ToggleButton>(dialog, "RenameCard:number-name"));
        Pump(200);
        Check(Part<ToggleButton>(dialog, "RenameCard:number-name").IsChecked == true && Has(dialog, "RenameInput:0") && Has(dialog, "RenameInput:2"), "one click on a card picks it and shows its boxes");
        Part<TextBox>(dialog, "RenameInput:0").Text = "Summer";
        var demo = Part<FrameworkElement>(dialog, "RenameDemo");
        Check(AutomationProperties.GetName(demo).Contains("IMG_4821.jpg becomes Summer 001.jpg"), "the demo follows what is typed: " + AutomationProperties.GetName(demo));
        Press(Part<Button>(dialog, "RenameCardHelp"));
        Pump(1900);
        Shot(dialog, shots, "03-card-picked-demo-playing-dark");
        Pump(700);
        Shot(dialog, shots, "04-demo-later-frame-dark");

        // ---- Save as my preset, use it, delete it ----
        Press(Part<Button>(dialog, "RenameSavePreset"));
        Pump(200);
        Part<TextBox>(dialog, "RenamePresetName").Text = "Summer photos";
        Press(Part<Button>(dialog, "RenamePresetSave"));
        Pump(300);
        var prefs = Browser.GetField("prefs", F)!.GetValue(window)!;
        var saved = (IList)prefs.GetType().GetProperty("RenamePresets")!.GetValue(prefs)!;
        Check(saved.Count == 1 && Has(dialog, "RenameCard:saved:Summer photos"), "“Save as my preset” adds a card under My presets");
        Shot(dialog, shots, "05-my-preset-saved-dark");
        var file = Path.Combine(work, "preferences-check.json");
        Browser.GetMethods(S).Single(method => method.Name == "WritePreferences" && method.GetParameters().Length == 2).Invoke(null, [prefs, file]);
        var read = System.Text.Json.JsonSerializer.Deserialize(File.ReadAllText(file), prefs.GetType())!;
        var back = (IList)read.GetType().GetProperty("RenamePresets")!.GetValue(read)!;
        Check(back.Count == 1 && (string)back[0]!.GetType().GetProperty("Name")!.GetValue(back[0])! == "Summer photos" && ((IList)back[0]!.GetType().GetProperty("Values")!.GetValue(back[0])!)[0] as string == "Summer",
            "the saved preset is written to the preferences file and read back");
        dialog.Close();
        dialog = OpenBatch(window, mixed);
        Select(Part<ToggleButton>(dialog, "RenameCard:saved:Summer photos"));
        Pump(300);
        Check(Part<TextBox>(dialog, "RenameInput:0").Text == "Summer" && Part<Button>(dialog, "RenameApply").IsEnabled, "the saved preset comes back with its own answers in a newly opened window");

        // ---- Advanced: the picked card's steps, plus one more ----
        Press(Part<Button>(dialog, "RenameAdvanced"));
        Pump(300);
        var add = Part<Button>(dialog, "RenameAddStep");
        Press(add);
        Pump(200);
        var menu = add.ContextMenu!;
        var entry = menu.Items.OfType<MenuItem>().First(item => (item.Header as string ?? AutomationProperties.GetName(item)).Contains("Change case") || Tree(item).OfType<TextBlock>().Any(text => text.Text == "Change case"));
        entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.IsOpen = false;
        Pump(300);
        var caseChoice = Tree(dialog).OfType<ComboBox>().First(combo => AutomationProperties.GetName(combo) == "Change to");
        caseChoice.SelectedIndex = 1;
        Pump(300);
        Shot(dialog, shots, "06-advanced-open-dark");
        Until(() => Part<Button>(dialog, "RenameApply").IsEnabled, "Advanced: Rename did not become available");
        Press(Part<Button>(dialog, "RenameSavePreset"));
        Pump(200);
        Part<TextBox>(dialog, "RenamePresetName").Text = "Summer, loud";
        Press(Part<Button>(dialog, "RenamePresetSave"));
        Pump(200);
        Press(Part<Button>(dialog, "RenameApply"));
        Until(() => File.Exists(Path.Combine(mixed, "SUMMER 001.xlsx")), "Advanced: on disk " + string.Join(" | ", Names(mixed)));
        Check(Names(mixed).All(name => name.StartsWith("SUMMER 00")), "Advanced adds a step to the card's own (number, then capitals): " + string.Join(" | ", Names(mixed)));
        Pump(400);
        Call(window, "UndoOrRedo", false);
        Until(() => File.Exists(Path.Combine(mixed, "my.movie.2020.mkv")), "undo after Advanced");
        Pump(300);

        dialog = OpenBatch(window, mixed);
        Select(Part<ToggleButton>(dialog, "RenameCard:saved:Summer, loud"));
        Pump(300);
        Check(Part<Button>(dialog, "RenameApply").IsEnabled && AutomationProperties.GetName(Part<FrameworkElement>(dialog, "RenameDemo")).Contains("becomes SUMMER 001.jpg"), "a preset saved from Advanced keeps its steps (" + Part<TextBlock>(dialog, "RenameSummary").Text + " / " + AutomationProperties.GetName(Part<FrameworkElement>(dialog, "RenameDemo")) + ")");
        Press(Part<Button>(dialog, "RenameDelete:Summer, loud"));
        Pump(300);
        Check(saved.Count == 1 && !Has(dialog, "RenameCard:saved:Summer, loud"), "a saved preset can be deleted");

        // ---- The guide ----
        Press(Part<Button>(dialog, "RenameGuide"));
        Pump(2400);
        var guide = Application.Current.Windows.OfType<Window>().FirstOrDefault(candidate => candidate.Title.Contains("How it works"));
        Check(guide != null && Tree(guide).OfType<ToggleButton>().Count(card => AutomationProperties.GetAutomationId(card).StartsWith("RenameGuideCard:")) == presets.Length, "“How it works” opens the guide with every card in it");
        Shot(guide!, shots, "07-guide-dark");
        guide!.Close();
        dialog.Close();

        // ---- The same window in the light theme and following Windows ----
        if (shots != null)
        {
            void Looks(string tag)
            {
                var view = OpenBatch(window, mixed);
                Shot(view, shots, "08-gallery-" + tag);
                Select(Part<ToggleButton>(view, "RenameCard:date-start"));
                Pump(2300);
                Shot(view, shots, "09-card-picked-" + tag);
                Select(Part<ToggleButton>(view, "RenameCard:keep-digits"));
                Pump(300);
                Shot(view, shots, "10-blocked-" + tag);
                Press(Part<Button>(view, "RenameAdvanced"));
                Pump(400);
                Shot(view, shots, "11-advanced-" + tag);
                Press(Part<Button>(view, "RenameGuide"));
                Pump(2300);
                var help = Application.Current.Windows.OfType<Window>().First(candidate => candidate.Title.Contains("How it works"));
                Shot(help, shots, "12-guide-" + tag);
                help.Close();
                view.Close();
            }
            Call(window, "ApplyWholeAppPreset", "porcelain_orbit");
            Pump(500);
            Looks("light");
            prefs.GetType().GetProperty("UseWindowsAppearance")!.SetValue(prefs, true);
            Call(window, "ApplyAccentAppearance");
            Pump(500);
            Looks("follow-windows");
        }
        Console.WriteLine("PASS: batch rename checks completed.");
    }
}
