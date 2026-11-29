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
    static readonly Colors Mint = new("#BCFFF1", "#36DAC0", "#148B77", "#103E3D", "#81F6DE");
    static readonly Colors Enamel = new("#FEE4CF", "#FF735B", "#41474A", "#24272A", "#ED5E44");
    static readonly Colors Violet = new("#EDDDFF", "#BA89F6", "#7650A4", "#392A54", "#CDABF7");

    internal static string Normalize(string? value) => value switch
    {
        InkAndEnamel => InkAndEnamel,
        SmokedViolet => SmokedViolet,
        _ => MintGlass,
    };

    internal static Colors Palette(string style) => style switch
    {
        InkAndEnamel => Enamel,
        SmokedViolet => Violet,
        _ => Mint,
    };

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
