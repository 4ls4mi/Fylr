using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    static FileEntry[] PickerIndexedMatches(SearchBatch[] batches,string query,string[] extensions,bool foldersOnly,
        bool hidden,string[] exclusions,bool exact,bool fuzzy,int limit,CancellationToken cancellation)
    {
        bool Allowed(SearchEntry entry)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!entry.Folder && !PickerMatches(entry.Path,extensions)) return false;
            try
            {
                var attributes = File.GetAttributes(entry.Path);
                return hidden || (attributes & (FileAttributes.Hidden|FileAttributes.System)) == 0;
            }
            catch (Exception error) when(error is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException)
            { return false; }
        }
        var hits = QueryIndex(batches,SearchRequest.Parse(query),exclusions,!foldersOnly,true,exact,fuzzy,limit,cancellation,Allowed);
        return hits.Select(path => { cancellation.ThrowIfCancellationRequested(); return ReadFileEntry(path,Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar)) is { Length:>0 } name ? name : path); }).OfType<FileEntry>().ToArray();
    }
}
