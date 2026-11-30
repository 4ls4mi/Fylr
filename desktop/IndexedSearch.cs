using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    readonly record struct SearchEntry
    {
        readonly int nameStart;
        readonly int extensionStart;

        public SearchEntry(string path, bool folder)
        {
            Path = path;
            Folder = folder;
            var name = System.IO.Path.GetFileName(path.AsSpan());
            nameStart = path.Length - name.Length;
            extensionStart = path.Length - System.IO.Path.GetExtension(name).Length;
        }

        public string Path { get; }
        public bool Folder { get; }
        public ReadOnlySpan<char> Name => Path.AsSpan(nameStart);
        public ReadOnlySpan<char> Stem => Path.AsSpan(nameStart, extensionStart - nameStart);
        public ReadOnlySpan<char> Extension => Path.AsSpan(extensionStart);
    }

    sealed class SearchBatch
    {
        public const int Capacity = 2048;
        const int BlockSize = 128;
        const int FilterBits = 4096;
        const int FilterWords = FilterBits / 64;

        readonly ulong[] names;
        readonly ulong[] pathFilter;
        readonly uint unicodeBlocks;

        public SearchBatch(SearchEntry[] entries)
        {
            Entries = entries;
            names = IndexNames(entries);
            pathFilter = IndexPaths(entries, out unicodeBlocks);
        }

        public SearchEntry[] Entries { get; }
        public int BlockCount => (Entries.Length + BlockSize - 1) / BlockSize;

        static ulong[] IndexNames(SearchEntry[] entries)
        {
            var keys = new ulong[entries.Length * 2];
            var count = 0;
            for (var index = 0; index < entries.Length; index++)
            {
                var entry = entries[index];
                var name = NameHash(entry.Name);
                var stem = NameHash(entry.Stem);
                // Sort by hash, then by original entry position. The matcher confirms the actual name.
                keys[count++] = ((ulong)name << 32) | (uint)index;
                if (stem != name) keys[count++] = ((ulong)stem << 32) | (uint)index;
            }
            Array.Resize(ref keys, count);
            Array.Sort(keys);
            return keys;
        }

        public ReadOnlySpan<ulong> ExactCandidates(uint hash)
        {
            var start = Array.BinarySearch(names, (ulong)hash << 32);
            if (start < 0) start = ~start;
            var end = start;
            while (end < names.Length && (uint)(names[end] >> 32) == hash) end++;
            return names.AsSpan(start, end - start);
        }

        static ulong[] IndexPaths(SearchEntry[] entries, out uint unicodeBlocks)
        {
            var bits = new ulong[((entries.Length + BlockSize - 1) / BlockSize) * FilterWords];
            unicodeBlocks = 0;
            for (var index = 0; index < entries.Length; index++)
            {
                var block = index / BlockSize;
                if ((unicodeBlocks & (1u << block)) != 0) continue;
                var path = entries[index].Path;
                uint folded = 0;
                var offset = block * FilterWords;
                for (var which = 0; which < path.Length; which++)
                {
                    var symbol = path[which];
                    if (symbol > 127)
                    {
                        // A block containing non-ASCII paths always gets checked by the ordinal matcher.
                        unicodeBlocks |= 1u << block;
                        break;
                    }
                    folded = ((folded << 7) | ((uint)symbol | 0x20)) & 0x1fffff;
                    if (which < 2) continue;
                    var bit = GramBit(folded);
                    bits[offset + bit / 64] |= 1UL << (bit % 64);
                }
            }
            return bits;
        }

        static int GramBit(uint folded) => (int)(unchecked(folded * 2654435761u) >> 20);

        public static int[] FilterFor(string word)
        {
            if (word.Length < 3 || word.Any(symbol => symbol > 127)) return [];
            var bits = new int[word.Length - 2];
            uint folded = 0;
            for (var index = 0; index < word.Length; index++)
            {
                folded = ((folded << 7) | ((uint)word[index] | 0x20)) & 0x1fffff;
                if (index >= 2) bits[index - 2] = GramBit(folded);
            }
            return bits;
        }

        public bool ContainsGram(int block, int bit) => (unicodeBlocks & (1u << block)) != 0 ||
            (pathFilter[block * FilterWords + bit / 64] & (1UL << (bit % 64))) != 0;

        public ReadOnlySpan<SearchEntry> EntriesInBlock(int block)
        {
            var start = block * BlockSize;
            return Entries.AsSpan(start, Math.Min(BlockSize, Entries.Length - start));
        }
    }

    sealed record SearchRequest(string[] Words, string[] Extensions, string ExactName, bool ExactPath)
    {
        public static SearchRequest Parse(string query)
        {
            var words = new List<string>();
            var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var start = 0; start < query.Length;)
            {
                if (char.IsWhiteSpace(query[start])) { start++; continue; }
                var quoted = query[start] == '"';
                if (quoted) start++;
                var end = start;
                while (end < query.Length && (quoted ? query[end] != '"' : !char.IsWhiteSpace(query[end]) && query[end] != '"')) end++;
                var term = query[start..end];
                start = quoted && end < query.Length ? end + 1 : end;
                if (term.StartsWith("ext:", StringComparison.OrdinalIgnoreCase) || term.StartsWith("*.", StringComparison.Ordinal))
                {
                    foreach (var extension in term[(term[0] == '*' ? 2 : 4)..].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        var name = extension.TrimStart('.');
                        if (name.Length > 0) extensions.Add("." + name);
                    }
                }
                else
                {
                    term = term.Trim('*').Replace('/', '\\');
                    if (term.Length > 0) words.Add(term);
                }
            }
            var exact = string.Join(' ', words);
            return new(words.ToArray(), extensions.ToArray(), exact, exact.Contains('\\'));
        }
    }

    static uint NameHash(ReadOnlySpan<char> value) => (uint)string.GetHashCode(value, StringComparison.OrdinalIgnoreCase);

    static string[] QueryIndex(SearchBatch[] batches, SearchRequest request, string[] exclusions, bool includeFiles,
        bool includeFolders, bool exactOnly, bool fuzzy, int limit, CancellationToken token, Func<SearchEntry,bool>? additionalAllowed = null)
    {
        token.ThrowIfCancellationRequested();
        if (!includeFiles && !includeFolders || request.Words.Length == 0 && request.Extensions.Length == 0) return [];
        const StringComparison IgnoreCase = StringComparison.OrdinalIgnoreCase;
        // MatchesSimpleExpression treats a backslash as an escape. User-entered folder separators are literal.
        var patterns = exclusions.Select(pattern => pattern.Replace('/', '\\').Replace("\\", "\\\\")).ToArray();
        bool Allowed(SearchEntry entry)
        {
            if (entry.Folder ? !includeFolders : !includeFiles) return false;
            if (additionalAllowed != null && !additionalAllowed(entry)) return false;
            if (request.Extensions.Length > 0)
            {
                if (entry.Folder) return false;
                var matchesExtension = false;
                foreach (var extension in request.Extensions)
                {
                    if (!entry.Extension.Equals(extension, IgnoreCase)) continue;
                    matchesExtension = true;
                    break;
                }
                if (!matchesExtension) return false;
            }
            return !patterns.Any(pattern => FileSystemName.MatchesSimpleExpression(pattern, entry.Path));
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var best = new List<string>();
        if (request.ExactName.Length > 0 && !request.ExactPath)
        {
            var hash = NameHash(request.ExactName);
            foreach (var batch in batches)
            {
                token.ThrowIfCancellationRequested();
                foreach (var key in batch.ExactCandidates(hash))
                {
                    var item = batch.Entries[(int)(uint)key];
                    if ((!item.Name.Equals(request.ExactName, IgnoreCase) && !item.Stem.Equals(request.ExactName, IgnoreCase)) ||
                        !Allowed(item) || !seen.Add(item.Path)) continue;
                    best.Add(item.Path);
                    if (best.Count == limit) return best.ToArray();
                }
            }
            if (exactOnly) return best.ToArray();
        }

        var typoHits = new List<string>();
        var pathHits = new List<string>();
        var filter = request.Words.SelectMany(SearchBatch.FilterFor).Distinct().ToArray();
        var allowTypos = !exactOnly && fuzzy && request.Words is [var word] && word.Length >= 4 && !request.ExactPath;
        var fuzzyFilter = allowTypos && request.ExactName.Length >= 6 ? SearchBatch.FilterFor(request.ExactName) : [];
        var filterOnly = request.Words.Length == 0;
        foreach (var batch in batches)
        {
            for (var block = 0; block < batch.BlockCount; block++)
            {
                token.ThrowIfCancellationRequested();
                var literal = true;
                foreach (var bit in filter) if (!batch.ContainsGram(block, bit)) { literal = false; break; }
                // One edit can disrupt one of these two disjoint trigrams.
                var typo = allowTypos && typoHits.Count < limit && (fuzzyFilter.Length == 0 ||
                    batch.ContainsGram(block, fuzzyFilter[0]) || batch.ContainsGram(block, fuzzyFilter[^1]));
                if (!literal && !typo) continue;
                foreach (var item in batch.EntriesInBlock(block))
                {
                    if (item.Folder ? !includeFolders : !includeFiles) continue;
                    if (filterOnly || exactOnly && item.Path.Equals(request.ExactName, IgnoreCase) ||
                        !exactOnly && literal && Matches(item.Name, request.Words))
                    {
                        if (!Allowed(item) || !seen.Add(item.Path)) continue;
                        best.Add(item.Path);
                        if (best.Count == limit) return best.ToArray();
                    }
                    else if (!exactOnly && literal && Matches(item.Path.AsSpan(), request.Words))
                    {
                        if (pathHits.Count < limit && Allowed(item) && seen.Add(item.Path)) pathHits.Add(item.Path);
                    }
                    else if (typo && typoHits.Count < limit && WithinOneEdit(item.Stem, request.ExactName) &&
                        Allowed(item) && seen.Add(item.Path)) typoHits.Add(item.Path);
                }
            }
        }
        return best.Concat(typoHits).Concat(pathHits).Take(limit).ToArray();
    }
}
