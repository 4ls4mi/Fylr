using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Fylr;

// A preset the user saved in Batch rename ("My presets"). It is either a ready-made card with the user's own
// answers (Base + Values), or a list of steps built in Advanced (Rules).
sealed class SavedRenamePreset
{
    public string Name { get; set; } = "";
    public string Base { get; set; } = "";
    public List<string> Values { get; set; } = new();
    public List<SavedRenameRule> Rules { get; set; } = new();
    public int Sort { get; set; }
    public bool WithExtension { get; set; }
}

sealed class SavedRenameRule
{
    public string Kind { get; set; } = "";
    public string A { get; set; } = "";
    public string B { get; set; } = "";
    public bool F1 { get; set; }
    public bool F2 { get; set; }
    public int I1 { get; set; }
    public int I2 { get; set; }
    public int I3 { get; set; }
    public int Mode { get; set; }
}

// The ready-made cards of Batch rename. Each card is data: its words, its sample names, the one or two things the
// user can fill in, and a function that turns those answers into steps for the rename engine. The card's example,
// its demo and the real rename all run the same steps.
sealed partial class FylrWindow
{
    enum RenameInputKind { Text, Number, Choice }

    sealed record RenameInput(string Label, RenameInputKind Kind, string Default, string[]? Choices = null, double Width = 150);

    sealed record RenamePlan(List<RenameRule> Rules, int Sort = 0, bool WithExtension = false);

    sealed record RenamePreset(string Id, string Group, string Title, string About, string[] Samples, RenameInput[] Inputs,
        Func<string[], RenamePlan> Build, string[] Help, string SampleFolder = "Holiday")
    {
        public string[] Defaults => Inputs.Select(input => input.Default).ToArray();
    }

    static readonly string[] RenameDigitChoices = ["1, 2, 3", "01, 02, 03", "001, 002, 003", "0001, 0002, 0003"];
    static readonly (string Label, string Format)[] RenameDateFormats =
    [
        ("2024-07-14", "yyyy-MM-dd"), ("20240714", "yyyyMMdd"), ("14-07-2024", "dd-MM-yyyy"), ("07-14-2024", "MM-dd-yyyy"),
        ("14 Jul 2024", "dd MMM yyyy"), ("2024-07-14 15.30", "yyyy-MM-dd HH.mm")
    ];
    // The position in this list is what the user picks; the number is the engine's date source.
    static readonly (string Label, int Mode)[] RenameDateSources =
        [("Date changed", 0), ("Date created", 1), ("Date the photo was taken", 3), ("Today", 2)];
    static readonly string[] GenericRenameSamples = ["IMG_4821.jpg", "holiday photo.jpg", "Report (final).docx"];

    static RenameRule Step(RuleKind kind, string a = "", string b = "", int mode = 0, int i1 = 0, int i2 = 0, int i3 = 0, bool f1 = false, bool f2 = false) =>
        new() { Kind = kind, A = a, B = b, Mode = mode, I1 = i1, I2 = i2, I3 = i3, F1 = f1, F2 = f2 };

    static RenamePlan Plan(params RenameRule[] steps) => new(steps.ToList());

    static int Whole(string[] values, int index, int fallback = 0) =>
        index < values.Length && int.TryParse(values[index], NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : fallback;

    static string Word(string[] values, int index) => index < values.Length ? values[index] : "";

    static RenameRule Numbered(string template, string[] values, int startAt, int digitsAt) =>
        Step(RuleKind.Template, template, i1: Whole(values, startAt, 1), i2: 1, i3: Math.Clamp(Whole(values, digitsAt, 1), 0, 3) + 1);

    static RenameRule Dated(string[] values, int where) =>
        Step(RuleKind.Date, RenameDateFormats[Math.Clamp(Whole(values, 1), 0, RenameDateFormats.Length - 1)].Format, " ",
            RenameDateSources[Math.Clamp(Whole(values, 0), 0, RenameDateSources.Length - 1)].Mode, where);

    static readonly RenameInput StartAt = new("Start at", RenameInputKind.Number, "1", Width: 70);
    static RenameInput Digits(int chosen) => new("Numbers look like", RenameInputKind.Choice, chosen.ToString(CultureInfo.InvariantCulture), RenameDigitChoices, 150);
    static readonly RenameInput[] DateInputs =
    [
        new("Which date", RenameInputKind.Choice, "0", RenameDateSources.Select(source => source.Label).ToArray(), 210),
        new("Looks like", RenameInputKind.Choice, "0", RenameDateFormats.Select(format => format.Label).ToArray(), 150)
    ];
    static readonly string[] DateHelp =
    [
        "Each file gets its own date.",
        "A photo with no taken date uses the date it was changed.",
        "Use 2024-07-14 if you want names to sort by date."
    ];
    static readonly string[] Photos = ["IMG_4821.jpg", "IMG_4822.jpg", "IMG_4823.jpg"];
    static readonly string[] Plain = ["Beach.jpg", "Dinner.jpg", "Sunset.jpg"];

    static readonly string[] RenameGroups =
    [
        "Number them", "Add text", "Change or remove text", "Capital and small letters", "Spaces and tidy up", "Dates",
        "File ending", "Photos, shows and music"
    ];

    static readonly RenamePreset[] RenamePresets =
    [
        // ---- Number them ----
        new("number-name", "Number them", "Same name with a number", "All files get one name and a number.", Photos,
            [new("Name", RenameInputKind.Text, "Holiday", Width: 170), StartAt, Digits(2)],
            values => Plan(Numbered((Word(values, 0).Length == 0 ? "" : Word(values, 0) + " ") + "{n}", values, 1, 2)),
            ["Type the name you want.", "The files are counted in the order of the list.", "001 keeps more than 100 files in order."]),
        new("number-end", "Number them", "Number at the end", "Keep each name. Put a number after it.", Plain,
            [StartAt, Digits(1)],
            values => Plan(Numbered("{name} {n}", values, 0, 1)),
            ["The old name stays.", "A space and a number are added after it."]),
        new("number-start", "Number them", "Number at the start", "Keep each name. Put a number before it.", Plain,
            [StartAt, Digits(1)],
            values => Plan(Numbered("{n} {name}", values, 0, 1)),
            ["The old name stays.", "A number and a space are added before it.", "Good for keeping files in order."]),
        new("number-only", "Number them", "Only a number", "Replace each name with a number.", Photos,
            [StartAt, Digits(2)],
            values => Plan(Numbered("{n}", values, 0, 1)),
            ["The old name is removed.", "Only the number is left."]),

        // ---- Add text ----
        new("add-start", "Add text", "Add text at the start", "Put your words before each name.", Plain,
            [new("Text to add", RenameInputKind.Text, "Trip ", Width: 190)],
            values => Plan(Step(RuleKind.Insert, Word(values, 0), mode: 0)),
            ["Type the text.", "Want a space after it? Type the space too."]),
        new("add-end", "Add text", "Add text at the end", "Put your words after each name.", Plain,
            [new("Text to add", RenameInputKind.Text, " 2024", Width: 190)],
            values => Plan(Step(RuleKind.Insert, Word(values, 0), mode: 1)),
            ["Type the text.", "Want a space before it? Type the space first.", "The ending (.jpg) is not touched."]),
        new("add-folder", "Add text", "Add the folder name", "Put the name of the folder on each file.", Plain,
            [new("Where", RenameInputKind.Choice, "0", ["At the start", "At the end"], 130), new("Between", RenameInputKind.Text, " - ", Width: 70)],
            values => Plan(Step(RuleKind.Template, Whole(values, 0) == 0 ? "{parent}" + Word(values, 1) + "{name}" : "{name}" + Word(values, 1) + "{parent}", i1: 1, i2: 1, i3: 1)),
            ["The folder is the one the file is in.", "“Between” is what goes between the two names."], "Paris 2024"),

        // ---- Change or remove text ----
        new("replace", "Change or remove text", "Replace text", "Swap one word for another.", Photos,
            [new("Find", RenameInputKind.Text, "IMG_", Width: 140), new("Replace with", RenameInputKind.Text, "Photo ", Width: 140)],
            values => Plan(Step(RuleKind.Replace, Word(values, 0), Word(values, 1))),
            ["Type the text to look for.", "Type what you want instead.", "Big and small letters count as the same."]),
        new("remove-text", "Change or remove text", "Remove text", "Take a word out of every name.", ["Report_final.docx", "Budget_final.xlsx", "Notes_final.txt"],
            [new("Text to remove", RenameInputKind.Text, "_final", Width: 190)],
            values => Plan(Step(RuleKind.Replace, Word(values, 0), "")),
            ["Type the text you do not want.", "It is removed wherever it is found."]),
        new("remove-first", "Change or remove text", "Remove the first letters", "Cut letters off the start.", Photos,
            [new("How many", RenameInputKind.Number, "4", Width: 70)],
            values => Plan(Step(RuleKind.Remove, mode: 0, i1: Math.Max(0, Whole(values, 0)))),
            ["Count the letters you want gone.", "Spaces count too."]),
        new("remove-last", "Change or remove text", "Remove the last letters", "Cut letters off the end.", ["Report-copy.docx", "Budget-copy.xlsx", "Notes-copy.txt"],
            [new("How many", RenameInputKind.Number, "5", Width: 70)],
            values => Plan(Step(RuleKind.Remove, mode: 1, i1: Math.Max(0, Whole(values, 0)))),
            ["Count the letters you want gone.", "The ending (.docx) is not counted."]),
        new("remove-digits", "Change or remove text", "Remove all numbers", "Take every digit out of the names.", ["Beach2024.jpg", "Dinner2023.jpg", "Sunset77.jpg"],
            [], _ => Plan(Step(RuleKind.Remove, mode: 4), Step(RuleKind.Clean, f1: true)),
            ["Every 0 to 9 is removed.", "Letters stay."]),
        new("keep-digits", "Change or remove text", "Keep only the numbers", "Take out everything that is not a digit.", ["IMG_4821.jpg", "Scan-0007.jpg", "Photo 12.jpg"],
            [], _ => Plan(Step(RuleKind.Remove, mode: 6)),
            ["Only 0 to 9 stay.", "A name with no number cannot be renamed this way."]),
        new("remove-brackets", "Change or remove text", "Remove text in brackets", "Take out ( ), [ ] and { } with what is inside.", ["Report (final).docx", "Song [live].mp3", "Notes (old).txt"],
            [], _ => Plan(Step(RuleKind.Remove, mode: 5), Step(RuleKind.Clean, f1: true)),
            ["The brackets go.", "The words inside them go too."]),
        new("swap", "Change or remove text", "Swap two parts", "Turn “Artist - Title” into “Title - Artist”.", ["Queen - Radio Ga Ga.mp3", "Abba - Waterloo.mp3", "Adele - Hello.mp3"],
            [new("Sign between the parts", RenameInputKind.Text, "-", Width: 70)],
            values => Plan(Step(RuleKind.Swap, Word(values, 0))),
            ["The name is cut at the first sign.", "The two parts change places.", "Other signs work too, like a comma."]),

        // ---- Capital and small letters ----
        new("lower", "Capital and small letters", "all small letters", "Make every letter small.", ["My HOLIDAY Photo.jpg", "Dinner PARTY.jpg", "SUNSET.jpg"],
            [], _ => Plan(Step(RuleKind.Case, mode: 0)), ["Every letter becomes small.", "The ending (.jpg) is not touched."]),
        new("upper", "Capital and small letters", "ALL CAPITAL LETTERS", "Make every letter big.", ["my holiday photo.jpg", "Dinner party.jpg", "sunset.jpg"],
            [], _ => Plan(Step(RuleKind.Case, mode: 1)), ["Every letter becomes a capital.", "The ending (.jpg) is not touched."]),
        new("title", "Capital and small letters", "Every Word Starts Big", "A capital at the start of each word.", ["my holiday photo.jpg", "DINNER PARTY.jpg", "sunset beach.jpg"],
            [], _ => Plan(Step(RuleKind.Case, mode: 2)), ["Each word starts with a capital.", "The other letters become small."]),
        new("sentence", "Capital and small letters", "Only the first letter big", "One capital at the start, the rest small.", ["my HOLIDAY photo.jpg", "DINNER PARTY.jpg", "sunset Beach.jpg"],
            [], _ => Plan(Step(RuleKind.Case, mode: 3)), ["The first letter becomes a capital.", "All other letters become small."]),

        // ---- Spaces and tidy up ----
        new("spaces-underscore", "Spaces and tidy up", "Spaces to _", "Turn every space into an underscore.", ["my holiday photo.jpg", "dinner party.jpg", "sunset beach.jpg"],
            [], _ => Plan(Step(RuleKind.Clean, mode: 1)), ["Each space becomes _.", "Good for websites and programs."]),
        new("spaces-dash", "Spaces and tidy up", "Spaces to -", "Turn every space into a dash.", ["my holiday photo.jpg", "dinner party.jpg", "sunset beach.jpg"],
            [], _ => Plan(Step(RuleKind.Clean, mode: 2)), ["Each space becomes -."]),
        new("underscore-spaces", "Spaces and tidy up", "_ to spaces", "Turn every underscore into a space.", ["my_holiday_photo.jpg", "dinner_party.jpg", "sunset_beach.jpg"],
            [], _ => Plan(Step(RuleKind.Replace, "_", " "), Step(RuleKind.Clean, f1: true)), ["Each _ becomes a space."]),
        new("dash-spaces", "Spaces and tidy up", "- to spaces", "Turn every dash into a space.", ["my-holiday-photo.jpg", "dinner-party.jpg", "sunset-beach.jpg"],
            [], _ => Plan(Step(RuleKind.Replace, "-", " "), Step(RuleKind.Clean, f1: true)), ["Each - becomes a space."]),
        new("dots-spaces", "Spaces and tidy up", "Dots to spaces", "Turn the dots inside a name into spaces.", ["my.movie.2020.mkv", "big.concert.live.mp4", "road.trip.mov"],
            [], _ => Plan(Step(RuleKind.Replace, ".", " "), Step(RuleKind.Clean, f1: true)), ["Each dot in the name becomes a space.", "The last dot and the ending (.mkv) stay."]),
        new("tidy", "Spaces and tidy up", "Tidy the spaces", "Remove double spaces and spaces at the ends.", ["Holiday   photo.jpg", " Dinner  party.jpg", "Sunset  beach .jpg"],
            [], _ => Plan(Step(RuleKind.Clean, f1: true)), ["Two or more spaces become one.", "Spaces at the start and the end are removed."]),
        new("copy-marks", "Spaces and tidy up", "Remove copy marks", "Take out “(1)”, “- Copy” and “Copy of”.", ["Report (1).docx", "Budget - Copy.xlsx", "Copy of Notes.txt"],
            [], _ => Plan(Step(RuleKind.Remove, mode: 7)),
            ["Windows adds these marks when you copy a file.", "If the clean name is already used, the list shows it in red."]),
        new("accents", "Spaces and tidy up", "Remove accents", "Turn é into e, ñ into n, and so on.", ["Café menu.pdf", "Résumé.docx", "Señor López.txt"],
            [], _ => Plan(Step(RuleKind.Clean, i1: 1)), ["Letters keep their shape but lose the mark on top."]),

        // ---- Dates ----
        new("date-start", "Dates", "Date at the start", "Put the file's date before its name.", Plain, DateInputs,
            values => Plan(Dated(values, 0)), DateHelp),
        new("date-end", "Dates", "Date at the end", "Put the file's date after its name.", Plain, DateInputs,
            values => Plan(Dated(values, 1)), DateHelp),

        // ---- File ending ----
        new("ext-change", "File ending", "Change the ending", "Give every file a new ending, like .jpg.", ["Beach.jpeg", "Dinner.jpeg", "Sunset.jpeg"],
            [new("New ending", RenameInputKind.Text, "jpg", Width: 90)],
            values => Plan(Step(RuleKind.Extension, Word(values, 0).Trim(), mode: 0)),
            ["Type the new ending. The dot is added for you.", "Only the name changes.", "The file is not converted to another type."]),
        new("ext-lower", "File ending", "Ending in small letters", "Turn .JPG into .jpg.", ["Beach.JPG", "Dinner.JPG", "Sunset.PNG"],
            [], _ => Plan(Step(RuleKind.Extension, mode: 1)), ["Only the ending changes.", "The name stays as it is."]),
        new("ext-upper", "File ending", "Ending in capital letters", "Turn .jpg into .JPG.", Plain,
            [], _ => Plan(Step(RuleKind.Extension, mode: 2)), ["Only the ending changes.", "The name stays as it is."]),

        // ---- Photos, shows and music ----
        new("photos", "Photos, shows and music", "Photos: date and number", "Name photos by the day they were taken.", Photos,
            [new("Name (you can leave it empty)", RenameInputKind.Text, "", Width: 190)],
            values => new([Step(RuleKind.Template, "{taken:yyyy-MM-dd} " + (Word(values, 0).Trim().Length == 0 ? "" : Word(values, 0).Trim() + " ") + "{n:3}", i1: 1, i2: 1, i3: 3)], Sort: 5),
            ["The date comes from the photo itself.", "The oldest photo gets number 001.", "A file with no taken date uses the date it was changed."]),
        new("photos-time", "Photos, shows and music", "Photos: date and time", "Name photos by the exact moment they were taken.", Photos,
            [], _ => Plan(Step(RuleKind.Template, "{taken:yyyy-MM-dd HH.mm.ss}", i1: 1, i2: 1, i3: 1)),
            ["The date and time come from the photo itself.", "Two photos from the same second show in red."]),
        new("episodes", "Photos, shows and music", "TV episodes", "Name episodes like “Show S01E01”.", ["episode one.mkv", "episode two.mkv", "episode three.mkv"],
            [new("Show name", RenameInputKind.Text, "My Show", Width: 150), new("Season", RenameInputKind.Number, "1", Width: 60), new("First episode", RenameInputKind.Number, "1", Width: 60)],
            values => Plan(Step(RuleKind.Template, (Word(values, 0).Trim().Length == 0 ? "" : Word(values, 0).Trim() + " ") + "S" + Math.Max(0, Whole(values, 1, 1)).ToString("D2", CultureInfo.InvariantCulture) + "E{n:2}",
                i1: Whole(values, 2, 1), i2: 1, i3: 2)),
            ["S is the season. E is the episode.", "The files are counted in the order of the list.", "Check the list before you rename."]),
        new("music", "Photos, shows and music", "Music: track and title", "Name songs like “01 - Title” from the song's own info.", ["track_a.mp3", "track_b.mp3", "track_c.mp3"],
            [], _ => Plan(Step(RuleKind.Template, "{track:2} - {title}", i1: 1, i2: 1, i3: 1, f1: true)),
            ["The track number and title are read from the song file.", "A song with no such info keeps its old name."]),
        new("music-artist", "Photos, shows and music", "Music: artist and title", "Name songs like “Artist - Title” from the song's own info.", ["track_a.mp3", "track_b.mp3", "track_c.mp3"],
            [], _ => Plan(Step(RuleKind.Template, "{artist} - {title}", i1: 1, i2: 1, i3: 1, f1: true)),
            ["The artist and title are read from the song file.", "A song with no such info keeps its old name."])
    ];

    static RenamePreset? FindRenamePreset(string id) => RenamePresets.FirstOrDefault(preset => preset.Id == id);

    // Made-up files for the card examples and the demos. They go through the real engine.
    static List<BatchItem> SampleBatchItems(IReadOnlyList<string> names, string folder)
    {
        string[] titles = ["Blue Sky", "Night Drive", "Home Again", "One More Day"];
        var items = new List<BatchItem>();
        for (var index = 0; index < names.Count; index++)
        {
            var ext = System.IO.Path.GetExtension(names[index]);
            items.Add(new BatchItem(@"C:\" + folder + @"\" + names[index], @"C:\" + folder, names[index][..(names[index].Length - ext.Length)], ext, false,
                new DateTime(2024, 7, 14, 15, 30, 5).AddMinutes(index * 7), new DateTime(2024, 7, 12, 9, 10, 0).AddMinutes(index * 7), 1000 + index)
            {
                Tags = new BatchTags
                {
                    Taken = new DateTime(2024, 7, 10, 10, 0, 0).AddMinutes(index * 67), Track = index + 1, Title = titles[index % titles.Length],
                    Artist = "Queen", Album = "Greatest Hits", PhotoRead = true, MusicRead = true
                }
            });
        }
        return items;
    }

    static List<(string Before, string After)> RenameExample(IReadOnlyList<string> samples, string folder, RenamePlan plan)
    {
        var names = BatchNames(SampleBatchItems(samples, folder), plan.Rules, plan.WithExtension, plan.Sort);
        return samples.Select((sample, index) => (sample, names[index])).ToList();
    }

    static List<(string Before, string After)> RenameExample(RenamePreset preset, string[]? values = null) =>
        RenameExample(preset.Samples, preset.SampleFolder, preset.Build(values ?? preset.Defaults));

    static SavedRenameRule ToSaved(RenameRule rule) => new()
    {
        Kind = rule.Kind.ToString(), A = rule.A, B = rule.B, F1 = rule.F1, F2 = rule.F2, I1 = rule.I1, I2 = rule.I2, I3 = rule.I3, Mode = rule.Mode
    };

    static RenameRule? FromSaved(SavedRenameRule saved) => Enum.TryParse<RuleKind>(saved.Kind, out var kind)
        ? new() { Kind = kind, A = saved.A ?? "", B = saved.B ?? "", F1 = saved.F1, F2 = saved.F2, I1 = saved.I1, I2 = saved.I2, I3 = saved.I3, Mode = saved.Mode }
        : null;

    // The steps a saved preset stands for, and the ready-made card it came from (if any).
    static (RenamePlan Plan, RenamePreset? Origin, string[] Values) OpenSaved(SavedRenamePreset saved)
    {
        if (FindRenamePreset(saved.Base) is { } origin)
        {
            var values = origin.Defaults;
            for (var index = 0; index < values.Length && index < (saved.Values?.Count ?? 0); index++) values[index] = saved.Values![index] ?? values[index];
            return (origin.Build(values), origin, values);
        }
        var rules = (saved.Rules ?? []).Select(FromSaved).Where(rule => rule != null).Select(rule => rule!).ToList();
        return (new(rules, Math.Clamp(saved.Sort, 0, 5), saved.WithExtension), null, []);
    }
}
