using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fylr;

static class TileStyles
{
    internal const string MintGlass = "mint_glass";
    internal const string InkAndEnamel = "ink_enamel";
    internal const string SmokedViolet = "smoked_violet";

    internal sealed record Colors(string Highlight, string Accent, string Face, string Shadow, string Trim);
    internal static string Normalize(string? value) => value switch
    {
        InkAndEnamel => InkAndEnamel,
        SmokedViolet => SmokedViolet,
        _ => MintGlass,
    };

    internal static Colors Palette(string style) => AfterglowFamily.For(style).Material;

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
