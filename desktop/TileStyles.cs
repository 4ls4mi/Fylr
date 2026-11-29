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
    static readonly Colors Mint = new("#E8F9FF", "#78D6FF", "#344353", "#16232F", "#7597A8");
    static readonly Colors Enamel = new("#EEFFD0", "#B9F43B", "#262C26", "#101514", "#637745");
    static readonly Colors Violet = new("#FFE5F1", "#FF719B", "#4B3448", "#281927", "#A06A87");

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
