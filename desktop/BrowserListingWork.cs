using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    sealed record ListingRequest(string Location, string Sort, ExplorerFileVisibility Visibility, string[]? Paths, bool? SortDescending)
    {
        public bool Matches(ListingRequest other) =>
            string.Equals(Location, other.Location, StringComparison.OrdinalIgnoreCase) &&
            Sort == other.Sort && SortDescending == other.SortDescending && Visibility == other.Visibility &&
            (Paths == null ? other.Paths == null : other.Paths != null && Paths.SequenceEqual(other.Paths, StringComparer.OrdinalIgnoreCase));
    }

    sealed record ListingResult(List<FileEntry> Entries, string? Error = null);
    ListingRequest? requestedListing;
    ListingResult? readyListing;
    CancellationTokenSource? listingCancellation;

    ListingResult? BrowserListing(IReadOnlyList<string>? paths)
    {
        var view = CurrentExplorerView;
        var request = new ListingRequest(Location, view.Sort, CurrentFileVisibility, paths?.ToArray(), view.SortDescending);
        if (visualTest) return ReadListing(request, CancellationToken.None);
        if (requestedListing?.Matches(request) == true) return readyListing;
        InvalidateBrowserListing();
        requestedListing = request;
        var cancellation = listingCancellation = new CancellationTokenSource();
        _ = CompleteBrowserListing(request, cancellation);
        return null;
    }

    async Task CompleteBrowserListing(ListingRequest request, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        try
        {
            // A cold launch can request a folder before WPF starts pumping dispatcher messages.
            var result = await Task.Run(() => ReadListing(request, token), token).ConfigureAwait(false);
            await Dispatcher.InvokeAsync(() =>
            {
                if (listingCancellation == cancellation) listingCancellation = null;
                if (token.IsCancellationRequested || !ReferenceEquals(requestedListing, request) || shuttingDown) return;
                readyListing = result;
                if (string.Equals(Location, request.Location, StringComparison.OrdinalIgnoreCase))
                {
                    RenderContent(true, refreshCommands: false);
                    if (result.Error != null) Notify(result.Error);
                }
            }, DispatcherPriority.Background);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || Dispatcher.HasShutdownStarted) { }
        finally { cancellation.Dispose(); }
    }

    static string ListingSignature(ListingResult listing) =>
        listing.Error + "\n" + string.Join("\n", listing.Entries.Select(entry => $"{entry.Path}|{entry.Bytes}|{entry.Modified.Ticks}|{entry.Folder}|{entry.Hidden}"));

    void InvalidateBrowserListing()
    {
        listingCancellation?.Cancel();
        listingCancellation = null;
        requestedListing = null;
        readyListing = null;
    }

    static ListingResult ReadListing(ListingRequest request, CancellationToken token)
    {
        try
        {
            var items = new List<FileEntry>();
            if (request.Paths is { } paths)
            {
                foreach (var path in paths)
                {
                    token.ThrowIfCancellationRequested();
                    var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
                    if (ReadFileEntry(path, name.Length == 0 ? path : name, request.Location == Search ? request.Visibility : null) is { } item)
                        items.Add(item);
                }
            }
            else
            {
                var options = new EnumerationOptions
                {
                    IgnoreInaccessible = true, AttributesToSkip = request.Visibility.AttributesToSkip
                };
                foreach (var info in new DirectoryInfo(request.Location).EnumerateFileSystemInfos("*", options))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var attributes = info.Attributes;
                        if (request.Visibility.Includes(attributes)) items.Add(EntryFromInfo(info, info.FullName, info.Name, attributes));
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
            }
            token.ThrowIfCancellationRequested();
            return new(SortEntries(items, request.Sort, request.Location is Recent or Search, request.SortDescending).ToList());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new([], error.Message);
        }
    }

    static FileEntry EntryFromInfo(FileSystemInfo info, string path, string name, FileAttributes attributes)
    {
        var file = info as FileInfo;
        var ext = file?.Extension.TrimStart('.').ToUpperInvariant() ?? "";
        return new(path, name, file == null, file?.Length ?? 0, info.LastWriteTime,
            file == null ? "Folder" : ext.Length == 0 ? "File" : ext + " file")
        {
            Hidden = attributes.HasFlag(FileAttributes.Hidden)
        };
    }

    static FileEntry? ReadFileEntry(string path, string name, ExplorerFileVisibility? visibility = null)
    {
        try
        {
            var info = new FileInfo(path);
            var attributes = info.Attributes;
            if (attributes == (FileAttributes)(-1) || visibility is { } filter && !filter.Includes(attributes)) return null;
            return EntryFromInfo((attributes & FileAttributes.Directory) == 0 ? info : new DirectoryInfo(path), path, name, attributes);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }
}
