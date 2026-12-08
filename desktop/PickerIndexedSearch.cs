using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    static FileEntry[] PickerIndexedMatches(SearchBatch[] batches,string query,string[] extensions,bool foldersOnly,
        ExplorerFileVisibility visibility,string[] exclusions,bool exact,bool fuzzy,int limit,CancellationToken cancellation)
    {
        bool Allowed(SearchEntry entry)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!entry.Folder && !PickerMatches(entry.Path,extensions)) return false;
            return visibility.IncludesPath(entry.Path);
        }
        var hits = QueryIndex(batches,SearchRequest.Parse(query),exclusions,!foldersOnly,true,exact,fuzzy,limit,cancellation,Allowed);
        return hits.Select(path => { cancellation.ThrowIfCancellationRequested(); return ReadFileEntry(path,Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar)) is { Length:>0 } name ? name : path, visibility); }).OfType<FileEntry>().ToArray();
    }
}
