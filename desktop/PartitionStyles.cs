using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fylr;

static class PartitionStyles
{
    internal const string Lightpipe = "lightpipe";
    internal const string Pulse = "pulse";
    internal const string Afterglow = "afterglow";
    internal const string TwinRail = "twin_rail";
    internal const string Beacon = "beacon";
    internal const string Helix = "helix";
    internal const string Facet = "facet";
    internal const string Tideglass = "tideglass";
    internal const string Notch = "notch";
    internal const string Halo = "halo";
    internal const string Offset = "offset";

    internal sealed record Preset(string Id, string Label, string Accent);
    internal static readonly IReadOnlyList<Preset> Choices = Array.AsReadOnly<Preset>([
        new(Lightpipe, "A · Lightpipe", "#00DFFF"),
        new(Pulse, "B · Pulse", "#A95BFF"),
        new(Afterglow, "C · Afterglow", "#FF358D"),
        new(TwinRail, "D · Twin Rail", "#FFAB24"),
        new(Beacon, "E · Beacon", "#B8FC13"),
        new(Helix, "F · Helix", "#268AFF"),
        new(Facet, "G · Facet", "#FF6642"),
        new(Tideglass, "H · Tideglass", "#08FFE3"),
        new(Notch, "I · Notch", "#C2FF23"),
        new(Halo, "J · Halo", "#FF652A"),
        new(Offset, "K · Offset", "#61C1FF")
    ]);

    static Preset Find(string? id) => Choices.FirstOrDefault(choice => choice.Id == id) ?? Choices[0];
    internal static string Normalize(string? id) => Find(id).Id;

    internal static string DriveAccent(string id, string root, double used, bool systemDrive)
    {
        if (systemDrive && used >= .9) return "#FF3C65";
        if (root.Length < 2 || root[1] != ':') return Find(id).Accent;
        char letter = char.ToUpperInvariant(root[0]);
        if (letter is < 'A' or > 'Z') return Find(id).Accent;
        // Assign by drive letter so attaching a volume never recolors its neighbours.
        return ((letter - 'A') % 6) switch
        {
            0 => "#618DFF",
            1 => "#E46EFF",
            2 => "#FF657D",
            3 => "#00EBB1",
            4 => "#FF9B50",
            _ => Find(id).Accent
        };
    }

    internal sealed class PreferenceConverter : JsonConverter<string>
    {
        public override bool HandleNull => true;
        public override string Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String) return Normalize(reader.GetString());
            reader.Skip();
            return Lightpipe;
        }

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value);
    }
}
