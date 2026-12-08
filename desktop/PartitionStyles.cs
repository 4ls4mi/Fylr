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

    internal sealed record Preset(string Id, string Label);
    internal static readonly IReadOnlyList<Preset> Choices = Array.AsReadOnly<Preset>([
        new(Lightpipe, "A · Lightpipe"),
        new(Pulse, "B · Pulse"),
        new(Afterglow, "C · Afterglow"),
        new(TwinRail, "D · Twin Rail"),
        new(Beacon, "E · Beacon"),
        new(Helix, "F · Helix"),
        new(Facet, "G · Facet"),
        new(Tideglass, "H · Tideglass"),
        new(Notch, "I · Notch"),
        new(Halo, "J · Halo"),
        new(Offset, "K · Offset")
    ]);

    internal static string? NormalizeOptional(string? id) => Choices.FirstOrDefault(choice => choice.Id == id)?.Id;
    internal static string Normalize(string? id) => NormalizeOptional(id) ?? Lightpipe;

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
