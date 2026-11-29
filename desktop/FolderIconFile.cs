using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Fylr;

readonly record struct FolderIconReference(string File, int Index);

static class FolderIconFile
{
    static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static List<FolderIconReference> Read(string ini)
    {
        using var stream = new FileStream(ini, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        // A damaged or unrelated desktop.ini should not allocate arbitrarily large icon metadata.
        if (stream.Length > 256 * 1024) return [];
        var data = new byte[(int)stream.Length];
        stream.ReadExactly(data);
        var encoding = data.Length >= 2 && data[0] != 0 && data[1] == 0 ? Encoding.Unicode :
            data.Length >= 2 && data[0] == 0 && data[1] != 0 ? Encoding.BigEndianUnicode : StrictUtf8;
        string contents;
        try
        {
            using var reader = new StreamReader(new MemoryStream(data), encoding, detectEncodingFromByteOrderMarks: true);
            contents = reader.ReadToEnd();
        }
        catch (DecoderFallbackException)
        {
            // Legacy Explorer customizers use the Windows ANSI code page, including for non-Latin filenames.
            contents = (CodePagesEncodingProvider.Instance.GetEncoding(0) ?? Encoding.Default).GetString(data);
        }

        using var lines = new StringReader(contents);
        string? resource = null, legacy = null;
        int index = 0;
        bool section = false;
        while (lines.ReadLine() is { } raw)
        {
            var line = raw.Trim();
            if (line.StartsWith('['))
            {
                section = line.Equals("[.ShellClassInfo]", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (!section || line.StartsWith(';') || line.StartsWith('#')) continue;
            var equals = line.IndexOf('=');
            if (equals < 1) continue;
            var key = line[..equals].Trim();
            var value = line[(equals + 1)..].Trim();
            if (key.Equals("IconResource", StringComparison.OrdinalIgnoreCase)) resource = value;
            if (key.Equals("IconFile", StringComparison.OrdinalIgnoreCase)) legacy = value;
            if (key.Equals("IconIndex", StringComparison.OrdinalIgnoreCase))
                int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out index);
        }

        List<FolderIconReference> references = [];
        if (!string.IsNullOrWhiteSpace(resource))
        {
            // Both "full path",index and "full path,index" occur in metadata produced by icon tools.
            var value = Unquote(resource);
            var comma = value.LastIndexOf(',');
            int resourceIndex = 0;
            if (comma >= 0 && int.TryParse(value[(comma + 1)..], NumberStyles.Integer,
                CultureInfo.InvariantCulture, out resourceIndex))
                value = value[..comma];
            references.Add(new(Unquote(value.Trim()), resourceIndex));
        }
        if (!string.IsNullOrWhiteSpace(legacy))
        {
            var candidate = new FolderIconReference(Unquote(legacy), index);
            if (!references.Contains(candidate)) references.Add(candidate);
        }
        return references;
    }

    static string Unquote(string value) =>
        value.Length >= 2 && value[0] == '"' && value[^1] == '"' ? value[1..^1] : value;
}
