using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    // One indexed path: a view into its batch's shared text. The index holds millions of paths; keeping each one as
    // its own string object made every full garbage collection walk all of them, which froze the window for a moment.
    readonly struct SearchEntry(SearchBatch batch, int index)
    {
        public bool Folder => batch.IsFolder(index);
        public ReadOnlySpan<char> PathSpan => batch.PathOf(index);
        // Allocates; read it only for matches.
        public string Path => batch.PathOf(index).ToString();
        public ReadOnlySpan<char> Name => batch.NameOf(index);
        public ReadOnlySpan<char> Stem => batch.StemOf(index);
        public ReadOnlySpan<char> Extension => batch.ExtensionOf(index);
    }

    sealed class SearchBatch
    {
        public const int Capacity = 2048;
        const int BlockSize = 128;
        const int FilterBits = 4096;
        const int FilterWords = FilterBits / 64;

        // All paths of the batch, back to back. starts has Count + 1 entries; the name and extension offsets are relative to
        // each path's start (Windows paths are at most 32,767 characters).
        readonly char[] text;
        readonly int[] starts;
        readonly ushort[] nameOffsets;
        readonly ushort[] extensionOffsets;
        readonly bool[] folders;
        readonly ulong[] names;
        readonly ulong[] pathFilter;
        readonly uint unicodeBlocks;

        SearchBatch(char[] text, int[] starts, ushort[] nameOffsets, ushort[] extensionOffsets, bool[] folders)
        {
            this.text = text;
            this.starts = starts;
            this.nameOffsets = nameOffsets;
            this.extensionOffsets = extensionOffsets;
            this.folders = folders;
            names = IndexNames(this);
            pathFilter = IndexPaths(this, out unicodeBlocks);
        }

        public static SearchBatch From(IEnumerable<(string Path, bool Folder)> entries)
        {
            var builder = new Builder();
            foreach (var (path, folder) in entries) builder.Add(path, folder);
            return builder.Build();
        }

        public int Count => folders.Length;
        public int BlockCount => (Count + BlockSize - 1) / BlockSize;
        public SearchEntry this[int index] => new(this, index);
        public bool IsFolder(int index) => folders[index];
        public ReadOnlySpan<char> PathOf(int index) => text.AsSpan(starts[index], starts[index + 1] - starts[index]);
        public ReadOnlySpan<char> NameOf(int index) => text.AsSpan(starts[index] + nameOffsets[index], starts[index + 1] - starts[index] - nameOffsets[index]);
        public ReadOnlySpan<char> StemOf(int index) => text.AsSpan(starts[index] + nameOffsets[index], extensionOffsets[index] - nameOffsets[index]);
        public ReadOnlySpan<char> ExtensionOf(int index) => text.AsSpan(starts[index] + extensionOffsets[index], starts[index + 1] - starts[index] - extensionOffsets[index]);

        public sealed class Builder
        {
            char[] text = new char[Capacity * 96];
            int[] starts = new int[Capacity + 1];
            ushort[] nameOffsets = new ushort[Capacity];
            ushort[] extensionOffsets = new ushort[Capacity];
            bool[] folders = new bool[Capacity];
            int used;

            public int Count { get; private set; }

            public void Add(ReadOnlySpan<char> path, bool folder)
            {
                if (path.Length == 0 || path.Length > ushort.MaxValue) return;
                if (Count == folders.Length)
                {
                    Array.Resize(ref starts, Count * 2 + 1);
                    Array.Resize(ref nameOffsets, Count * 2);
                    Array.Resize(ref extensionOffsets, Count * 2);
                    Array.Resize(ref folders, Count * 2);
                }
                if (used + path.Length > text.Length) Array.Resize(ref text, Math.Max(text.Length * 2, used + path.Length));
                path.CopyTo(text.AsSpan(used));
                var name = System.IO.Path.GetFileName(path);
                starts[Count] = used;
                nameOffsets[Count] = (ushort)(path.Length - name.Length);
                extensionOffsets[Count] = (ushort)(path.Length - System.IO.Path.GetExtension(name).Length);
                folders[Count] = folder;
                used += path.Length;
                Count++;
            }

            // Copies the collected paths into an exactly sized batch and starts over.
            public SearchBatch Build()
            {
                var count = Count;
                var finalStarts = new int[count + 1];
                Array.Copy(starts, finalStarts, count);
                finalStarts[count] = used;
                var batch = new SearchBatch(text.AsSpan(0, used).ToArray(), finalStarts, nameOffsets.AsSpan(0, count).ToArray(),
                    extensionOffsets.AsSpan(0, count).ToArray(), folders.AsSpan(0, count).ToArray());
                used = 0;
                Count = 0;
                return batch;
            }
        }

        static ulong[] IndexNames(SearchBatch batch)
        {
            var keys = new ulong[batch.Count * 2];
            var count = 0;
            for (var index = 0; index < batch.Count; index++)
            {
                var name = NameHash(batch.NameOf(index));
                var stem = NameHash(batch.StemOf(index));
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

        static ulong[] IndexPaths(SearchBatch batch, out uint unicodeBlocks)
        {
            var bits = new ulong[((batch.Count + BlockSize - 1) / BlockSize) * FilterWords];
            unicodeBlocks = 0;
            for (var index = 0; index < batch.Count; index++)
            {
                var block = index / BlockSize;
                if ((unicodeBlocks & (1u << block)) != 0) continue;
                var path = batch.PathOf(index);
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

        public (int Start, int End) BlockRange(int block)
        {
            var start = block * BlockSize;
            return (start, Math.Min(start + BlockSize, Count));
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
            foreach (var pattern in patterns)
                if (FileSystemName.MatchesSimpleExpression(pattern, entry.PathSpan)) return false;
            return true;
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
                    var item = batch[(int)(uint)key];
                    if ((!item.Name.Equals(request.ExactName, IgnoreCase) && !item.Stem.Equals(request.ExactName, IgnoreCase)) ||
                        !Allowed(item)) continue;
                    var path = item.Path;
                    if (!seen.Add(path)) continue;
                    best.Add(path);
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
                var (first, last) = batch.BlockRange(block);
                for (var index = first; index < last; index++)
                {
                    var item = batch[index];
                    if (item.Folder ? !includeFolders : !includeFiles) continue;
                    if (filterOnly || exactOnly && item.PathSpan.Equals(request.ExactName, IgnoreCase) ||
                        !exactOnly && literal && Matches(item.Name, request.Words))
                    {
                        if (!Allowed(item)) continue;
                        var path = item.Path;
                        if (!seen.Add(path)) continue;
                        best.Add(path);
                        if (best.Count == limit) return best.ToArray();
                    }
                    else if (!exactOnly && literal && Matches(item.PathSpan, request.Words))
                    {
                        if (pathHits.Count < limit && Allowed(item) && item.Path is var path && seen.Add(path)) pathHits.Add(path);
                    }
                    else if (typo && typoHits.Count < limit && WithinOneEdit(item.Stem, request.ExactName) &&
                        Allowed(item) && item.Path is var path && seen.Add(path)) typoHits.Add(path);
                }
            }
        }
        return best.Concat(typoHits).Concat(pathHits).Take(limit).ToArray();
    }
}
