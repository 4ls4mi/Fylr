using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fylr;

static class TileStyles
{
    internal const string MintGlass = "mint_glass";
    internal const string InkAndEnamel = "ink_enamel";
    internal const string SmokedViolet = "smoked_violet";

    internal const string Frostline = "frostline";
    internal const string Signal = "signal";
    internal const string Afterglow = "afterglow";
    internal const string RoseArc = "rose_arc";
    internal const string TidalArc = "tidal_arc";
    internal const string VioletEcho = "violet_echo";
    internal const string SolarEcho = "solar_echo";
    internal const string PolarFlare = "polar_flare";
    internal const string JadeFlare = "jade_flare";

    internal sealed record Colors(string Highlight, string Accent, string Face, string Shadow, string Trim);
    internal sealed record Preset(string Id, string Label, string Geometry, Colors Material, string? Secondary = null);

    internal static readonly IReadOnlyList<Preset> Choices = Array.AsReadOnly<Preset>([
        new(WholeAppPresets.Obsidian, "Obsidian Ivory", MintGlass, new("#FFF8ED", "#EAE4DA", "#D9D1C6", "#8D857A", "#F6F0E6")),
        new(WholeAppPresets.Porcelain, "Orbit Blue", MintGlass, new("#E7F5FF", "#348AF5", "#93C7FF", "#4385C5", "#D0EAFF")),
        new(WholeAppPresets.Chromatic, "Chromatic Glass", SmokedViolet, new("#F2E1FF", "#59DEFF", "#514CA4", "#242153", "#B5A0FF")),
        new(MintGlass, "Edge Light", MintGlass, new("#BCFFF1", "#36DAC0", "#148B77", "#103E3D", "#81F6DE")),
        new(InkAndEnamel, "Corner Light", InkAndEnamel, new("#FEE4CF", "#FF735B", "#41474A", "#24272A", "#ED5E44")),
        new(SmokedViolet, "Prism Light", SmokedViolet, new("#EDDDFF", "#BA89F6", "#7650A4", "#392A54", "#CDABF7")),
        new(Frostline, "D · Frostline", MintGlass, new("#E8F9FF", "#78D6FF", "#344353", "#16232F", "#7597A8")),
        new(Signal, "E · Signal", InkAndEnamel, new("#EEFFD0", "#B9F43B", "#262C26", "#101514", "#637745")),
        new(Afterglow, "F · Afterglow", SmokedViolet, new("#FFE5F1", "#FF719B", "#4B3448", "#281927", "#A06A87")),
        new(RoseArc, "F1 · Rose Arc", MintGlass, new("#FFE2DD", "#FF168F", "#4E233F", "#261521", "#CF618D"), "#FF604B"),
        new(TidalArc, "F2 · Tidal Arc", MintGlass, new("#D0FFF6", "#00EFBC", "#123C46", "#0D232C", "#43CFC3"), "#00B8FF"),
        new(VioletEcho, "F3 · Violet Echo", InkAndEnamel, new("#F7CAFF", "#8E36FF", "#38234E", "#21152E", "#A278EB"), "#F638DF"),
        new(SolarEcho, "F4 · Solar Echo", InkAndEnamel, new("#FFF0A9", "#FF4316", "#492D23", "#281B19", "#DC9060"), "#FFB81E"),
        new(PolarFlare, "F5 · Polar Flare", SmokedViolet, new("#E0F8FF", "#295FFF", "#203353", "#121B32", "#74AEFF"), "#3BE4FF"),
        new(JadeFlare, "F6 · Jade Flare", SmokedViolet, new("#EEFFB7", "#00ED88", "#1D4132", "#12261E", "#70C68A"), "#CAFF38")
    ]);

    static readonly Dictionary<string, Preset> ById = Choices.ToDictionary(choice => choice.Id, StringComparer.Ordinal);

    static Preset Find(string? style) => style != null && ById.TryGetValue(style, out var preset) ? preset : ById[MintGlass];
    internal static string Normalize(string? value) => Find(value).Id;
    internal static Colors Palette(string style) => Find(style).Material;
    internal static string GeometryKey(string style) => Find(style).Geometry;
    internal static bool IsAfterglowVariant(string style) => Find(style).Secondary != null;
    internal static bool IsOriginalDirection(string style) => WholeAppPresets.IsModern(style) || style is Frostline or Signal or Afterglow;

    internal sealed class PreferenceConverter : JsonConverter<string>
    {
        public override bool HandleNull => true;

        public override string Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String) return Normalize(reader.GetString());
            reader.Skip();
            return MintGlass;
        }

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value);
    }
}
