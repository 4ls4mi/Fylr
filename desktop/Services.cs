using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    readonly object indexGuard = new();
    readonly DispatcherTimer reindexTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    readonly DispatcherTimer indexPulse = new() { Interval = TimeSpan.FromMilliseconds(700) };
    readonly DispatcherTimer periodicIndex = new() { Interval = TimeSpan.FromHours(1) };
    readonly List<SearchBatch> indexed = [];
    static readonly string CacheFile = Path.Combine(DataDirectory, "search-index.gz");
    int indexCount;
    int indexRevision;
    int lastSearchRefreshRevision;
    int IndexedCount { get { var host = IndexHost; lock (host.indexGuard) return host.indexCount; } }
    bool indexing;
    bool indexStarted;
    bool indexStopped;
    bool refreshIndexAfterScan;
    bool shuttingDown;
    Process? indexProcess;
    CancellationTokenSource? matching;
    readonly List<string> searchResults = [];
    readonly List<LanShare> shares = [];
    string previousQuery = "";
    bool forceSearchStatus;
    bool searchRefreshPending;

    async void StartIndex()
    {
        if (visualTest || indexStopped || indexStarted) return;
        indexStarted = true;
        reindexTimer.Tick += (_, _) => ReindexTick();
        indexPulse.Tick += (_, _) =>
        {
            if (!indexing) return;
            lock (indexGuard) { if (lastSearchRefreshRevision == indexRevision) return; }
            RefreshOpenSearches();
        };
        periodicIndex.Tick += (_, _) => { if (prefs.SearchAutoRefresh) ScheduleIndexRefresh(immediate: true); };
        periodicIndex.Start();
        indexing = true;
        var drivesToIndex = IndexRoots();
        var restored = await Task.Run(() => RestoreIndex(drivesToIndex));
        indexing = false;
        if (indexStopped) return;
        var requested = refreshIndexAfterScan;
        refreshIndexAfterScan = false;
        if (requested || !restored || DateTime.UtcNow - File.GetLastWriteTimeUtc(CacheFile) >= periodicIndex.Interval) BuildIndex();
        else RefreshOpenSearches(refreshStatus: true);
    }

    void RefreshOpenSearches(bool refreshStatus = false)
    {
        lock (indexGuard) lastSearchRefreshRevision = indexRevision;
        var searches = browserSession?.OpenSearches() ?? (Location == Search ? [this] : Enumerable.Empty<FylrWindow>());
        foreach (var window in searches)
        {
            window.forceSearchStatus |= refreshStatus;
            window.UpdateSearchIndexProgress();
            if (window.matching != null) window.searchRefreshPending = true;
            else _ = window.Match();
        }
    }

    string[] IndexRoots() => drives.Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Ram)
        .OrderBy(d => d.Name != Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))).Select(d => d.Name).ToArray();

    bool RestoreIndex(string[] paths)
    {
        try
        {
            if (!File.Exists(CacheFile)) return false;
            var loaded = new List<SearchBatch>();
            var count = 0;
            using var stream = new GZipStream(File.OpenRead(CacheFile), CompressionMode.Decompress);
            using var reader = new StreamReader(stream);
            if (reader.ReadLine() != CacheHeader(paths)) return false;
            var batch = new List<SearchEntry>(SearchBatch.Capacity);
            while (reader.ReadLine() is string line)
            {
                if (!IsIndexEntry(line)) continue;
                batch.Add(new SearchEntry(line[2..], line[0] == 'D'));
                count++;
                if (batch.Count < SearchBatch.Capacity) continue;
                loaded.Add(new SearchBatch(batch.ToArray()));
                batch.Clear();
            }
            if (batch.Count > 0) loaded.Add(new SearchBatch(batch.ToArray()));
            if (count == 0) return false;
            ReplaceIndex(loaded, count);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return false; }
    }

    static string CacheHeader(string[] paths) => "FYLR1|" + string.Join('|', paths);

    static bool IsIndexEntry(string line) => line.Length > 2 && line[1] == '\t' && line[0] is 'D' or 'F';

    void ReplaceIndex(List<SearchBatch> batches, int count)
    {
        lock (indexGuard)
        {
            indexed.Clear();
            indexed.AddRange(batches);
            indexCount = count;
            indexRevision++;
        }
    }

    void PersistIndex(string[] paths, List<SearchBatch> sets)
    {
        if (sets.Count == 0) return;
        var pending = CacheFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(DataDirectory);
            using (var writer = new StreamWriter(new GZipStream(File.Open(pending, FileMode.Create), CompressionLevel.Fastest)))
            {
                writer.WriteLine(CacheHeader(paths));
                foreach (var batch in sets)
                {
                    foreach (var item in batch.Entries)
                    {
                        writer.Write(item.Folder ? "D\t" : "F\t");
                        writer.WriteLine(item.Path);
                    }
                }
            }
            File.Move(pending, CacheFile, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(pending); } catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { }
        }
    }

    // Index rebuilds walk every drive, so ordinary file changes (a running program writing logs, a copy) only schedule one
    // after things have been quiet for a minute and at most every ten minutes. "Rescan drives" starts one right away.
    DateTime lastIndexFinished = DateTime.MinValue;
    bool immediateIndex;

    void ScheduleIndexRefresh(bool immediate = false)
    {
        if (IndexHost != this) { IndexHost.ScheduleIndexRefresh(immediate); return; }
        if (indexStopped) return;
        immediateIndex |= immediate;
        if (indexing) { refreshIndexAfterScan = true; return; }
        reindexTimer.Stop();
        reindexTimer.Interval = immediateIndex ? TimeSpan.FromSeconds(3) : TimeSpan.FromSeconds(60);
        reindexTimer.Start();
    }

    void ReindexTick()
    {
        reindexTimer.Stop();
        var wait = TimeSpan.FromMinutes(10) - (DateTime.UtcNow - lastIndexFinished);
        if (!immediateIndex && wait > TimeSpan.Zero)
        {
            reindexTimer.Interval = wait;
            reindexTimer.Start();
            return;
        }
        immediateIndex = false;
        BuildIndex();
    }

    [System.Runtime.InteropServices.DllImport("ntdll.dll")]
    static extern int NtSetInformationProcess(IntPtr process, int informationClass, ref int value, int size);

    // The search engine is a background job: lowest CPU and disk priority so browsing never waits for it.
    static void LowerPriority(Process process)
    {
        try
        {
            process.PriorityClass = ProcessPriorityClass.BelowNormal;
            var lowIo = 0; // ProcessIoPriority: very low
            NtSetInformationProcess(process.Handle, 33, ref lowIo, sizeof(int));
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
    }

    async void BuildIndex()
    {
        if (IndexHost != this) { IndexHost.BuildIndex(); return; }
        if (indexing || visualTest || indexStopped) return;
        var engine = Environment.GetEnvironmentVariable("FYLR_ENGINE");
        if (!File.Exists(engine)) engine = Path.Combine(AppContext.BaseDirectory, "fylr-engine.exe");
        if (!File.Exists(engine))
        {
            engine = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "fylr.exe"));
            if (!File.Exists(engine)) { (browserSession?.VisibleWindow ?? this).Notify("The search engine is missing from this build."); return; }
        }
        var paths = IndexRoots();
        var start = new ProcessStartInfo(engine)
        {
            RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8, UseShellExecute = false, CreateNoWindow = true
        };
        start.ArgumentList.Add("--index");
        foreach (var path in paths) start.ArgumentList.Add(path);
        indexing = true;
        var startedWithExisting = IndexedCount > 0;
        if (!startedWithExisting) indexPulse.Start();
        try
        {
            indexProcess = Process.Start(start);
            if (indexProcess == null) throw new InvalidOperationException("Could not start the search engine.");
            LowerPriority(indexProcess);
            var reader = indexProcess.StandardOutput;
            var (refreshed, count) = await Task.Run(() =>
            {
                var refreshed = new List<SearchBatch>();
                var count = 0;
                var batch = new List<SearchEntry>(SearchBatch.Capacity);
                void CompleteBatch()
                {
                    if (batch.Count == 0) return;
                    var complete = new SearchBatch(batch.ToArray());
                    refreshed.Add(complete);
                    count += batch.Count;
                    batch.Clear();
                    if (!startedWithExisting)
                    {
                        lock (indexGuard)
                        {
                            indexed.Add(complete);
                            indexCount += complete.Entries.Length;
                            indexRevision++;
                        }
                    }
                }
                while (reader.ReadLine() is string line)
                {
                    if (!IsIndexEntry(line)) continue;
                    batch.Add(new SearchEntry(line[2..], line[0] == 'D'));
                    if (batch.Count == SearchBatch.Capacity) CompleteBatch();
                }
                CompleteBatch();
                return (refreshed, count);
            });
            await indexProcess.WaitForExitAsync();
            if (!indexStopped && indexProcess.ExitCode != 0) (browserSession?.VisibleWindow ?? this).Notify("Search could only index part of your drives.");
            else if (!indexStopped)
            {
                if (startedWithExisting && count > 0) ReplaceIndex(refreshed, count);
                _ = Task.Run(() => PersistIndex(paths, refreshed));
            }
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            if (!indexStopped) (browserSession?.VisibleWindow ?? this).Notify(error.Message);
        }
        finally
        {
            lastIndexFinished = DateTime.UtcNow;
            indexProcess?.Dispose();
            indexProcess = null;
            indexPulse.Stop();
            indexing = false;
            if (!indexStopped) RefreshOpenSearches(refreshStatus: true);
            if (refreshIndexAfterScan)
            {
                refreshIndexAfterScan = false;
                if (!indexStopped) ScheduleIndexRefresh();
            }
        }
    }

    void ChangeQuery()
    {
        var query = search.Text.Trim();
        if (query.Length == 0)
        {
            matching?.Cancel();
            if (Location == Search)
            {
                RestoreSearchOrigin(tabs[currentTab]);
                BrowserLocationChanged(true);
            }
            previousQuery = "";
            return;
        }
        var current = tabs[currentTab];
        if (Location != Search)
        {
            current.SearchFrom = Location;
            current.SearchOriginScroll = current.Scroll;
            current.Location = Search;
            current.Scroll = new();
            BrowserLocationChanged(true);
        }
        else if (current.Query != query) current.Scroll = new();
        current.Query = query;
        if (query != previousQuery) { previousQuery = query; searchResults.Clear(); RenderContent(); }
        _ = Match();
    }

    static void RestoreSearchOrigin(BrowserTab tab)
    {
        tab.Location = tab.SearchFrom;
        tab.Query = "";
        tab.Scroll = tab.SearchOriginScroll ?? new();
        tab.SearchOriginScroll = null;
    }

    async Task Match()
    {
        var query = search.Text.Trim();
        if (query.Length == 0) return;
        searchRefreshPending = false;
        matching?.Cancel();
        var cancel = new CancellationTokenSource();
        matching = cancel;
        var token = cancel.Token;
        var request = SearchRequest.Parse(query);
        var exclusions = prefs.SearchExclusions.ToArray();
        var includeFiles = prefs.SearchFiles;
        var includeFolders = prefs.SearchFolders;
        var exactMatch = prefs.SearchExact;
        var typoTolerance = prefs.SearchTypos;
        var visibility = CurrentFileVisibility;
        var limit = Math.Clamp(prefs.SearchLimit, 25, 5000);
        SearchBatch[] sets;
        var host = IndexHost;
        lock (host.indexGuard) sets = host.indexed.ToArray();
        try
        {
            var hits = await Task.Run(() => QueryIndex(sets, request, exclusions, includeFiles, includeFolders,
                exactMatch, typoTolerance, limit, token, item => visibility.IncludesPath(item.Path)), token);
            if (token.IsCancellationRequested || search.Text.Trim() != query || Location != Search) return;
            if (!searchResults.SequenceEqual(hits, StringComparer.OrdinalIgnoreCase) || forceSearchStatus)
            {
                forceSearchStatus = false;
                searchResults.Clear();
                searchResults.AddRange(hits);
                RenderContent(true);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            cancel.Dispose();
            if (matching == cancel)
            {
                matching = null;
                if (searchRefreshPending && !shuttingDown && Location == Search) _ = Match();
            }
        }
    }

    static bool Matches(ReadOnlySpan<char> path, string[] words)
    {
        foreach (var word in words)
        {
            if (!path.Contains(word, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    static bool WithinOneEdit(ReadOnlySpan<char> first, ReadOnlySpan<char> second)
    {
        if (Math.Abs(first.Length - second.Length) > 1) return false;
        if (first.Length < second.Length)
        {
            var temporary = first;
            first = second;
            second = temporary;
        }
        var mismatches = 0;
        for (int one = 0, two = 0; two < second.Length; one++, two++)
        {
            if (char.ToUpperInvariant(first[one]) == char.ToUpperInvariant(second[two])) continue;
            if (++mismatches > 1) return false;
            if (first.Length != second.Length) two--;
        }
        return true;
    }

    void ObserveFolder()
    {
        watcher?.Dispose();
        watcher = null;
        fileChangePending = false;
        refreshTimer.Stop();
        if (visualTest || Location.StartsWith('@')) return;
        try
        {
            var active = Location;
            watcher = new FileSystemWatcher(active)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.Attributes
            };
            // Busy folders can raise hundreds of events a second. Collect them and handle each batch once on the UI thread.
            var changes = new System.Collections.Concurrent.ConcurrentQueue<FileSystemEventArgs>();
            var drainQueued = 0;
            void Drain()
            {
                System.Threading.Interlocked.Exchange(ref drainQueued, 0);
                var indexNeeded = false;
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                while (changes.TryDequeue(out var change))
                {
                    if (Location != active) continue;
                    if (seen.Add(change.FullPath))
                    {
                        InvalidateArtwork(change.FullPath);
                        InvalidateFolderMetrics(change.FullPath);
                        thumbnails.TryRemove(change.FullPath, out _);
                        glimpses.TryRemove(change.FullPath, out _);
                    }
                    if (change is RenamedEventArgs renamed && seen.Add(renamed.OldFullPath))
                    {
                        InvalidateArtwork(renamed.OldFullPath);
                        InvalidateFolderMetrics(renamed.OldFullPath);
                    }
                    fileChangePending = true;
                    if (change.ChangeType is WatcherChangeTypes.Created or WatcherChangeTypes.Deleted or WatcherChangeTypes.Renamed) indexNeeded = true;
                }
                if (!fileChangePending) return;
                refreshTimer.Stop();
                refreshTimer.Start();
                if (indexNeeded) ScheduleIndexRefresh();
            }
            FileSystemEventHandler change = (sender, args) =>
            {
                changes.Enqueue(args);
                if (System.Threading.Interlocked.Exchange(ref drainQueued, 1) == 0)
                    Dispatcher.BeginInvoke(Drain, System.Windows.Threading.DispatcherPriority.Background);
            };
            watcher.Changed += change;
            watcher.Created += change;
            watcher.Deleted += change;
            watcher.Renamed += (sender, changeArgs) => change(sender, changeArgs);
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    // hard: F5 and explicit refreshes reload every icon and thumbnail. After a file action only the listing is
    // re-read, so the items that did not change stay on screen instead of flashing as they reload.
    void Refresh(bool hard = true)
    {
        if (WindowsLocationPath(Location) != null)
        {
            CaptureBrowserScroll();
            if (RefreshWindowsLocation())
            {
                RestoreBrowserScroll();
                return;
            }
            ClearWindowsLocation();
            RenderContent();
            return;
        }
        if (hard) ResetFolderMetrics();
        RefreshContentsListing();
        if (hard)
        {
            thumbnails.Clear();
            glimpses.Clear();
            folderIcons.Clear();
            systemIcons.Clear();
        }
        InvalidateBrowserListing();
        if (hard) RefreshDrives();
        RenderAll();
        if (Location == Search) { _ = Match(); ScheduleIndexRefresh(); }
    }

    void ShutdownServices()
    {
        shuttingDown = true;
        metricsCancellation.Cancel();
        CloseContentsListing();
        matching?.Cancel();
        watcher?.Dispose();
        video?.Close();
        queryTimer.Stop();
        toastTimer.Stop();
        refreshTimer.Stop();
        foreach (var share in shares) share.Dispose();
        if (browserSession == null)
        {
            StopIndex();
            if (!visualTest && !joinedIntoAnotherWindow) RememberTabs();
        }
    }

    void StopIndex()
    {
        indexStopped = true;
        indexPulse.Stop();
        periodicIndex.Stop();
        reindexTimer.Stop();
        try { if (indexProcess is { HasExited: false }) indexProcess.Kill(); }
        catch (InvalidOperationException) { }
    }

    void RememberTabs()
    {
        if (standaloneTaskManager) return;
        var (locations, active) = BrowserTabsForRestore(tabs.Select(tab => tab.Location == Search ? tab.SearchFrom : tab.Location).ToArray(), currentTab);
        if (locations.Count == 0) return;
        prefs.PreviousTabs = locations;
        prefs.PreviousActiveTab = active;
        Save();
    }

    FrameworkElement NetworkPanel()
    {
        var body = new StackPanel();
        var pathButtons = new WrapPanel();
        pathButtons.Children.Add(Capsule("\uE968", "Open a network folder", () =>
        {
            var path = Prompt("Open network folder", @"Enter a Windows network path such as \\computer\share.", @"\\", "Open");
            if (path != null) OpenAddress(path);
        }));
        body.Children.Add(SettingCard("Shared folders", "Open a Windows network location by its path.", pathButtons));
        var active = new StackPanel();
        foreach (var share in shares.Where(x => !x.Expired).ToArray())
        {
            var row = Horizontal();
            Put(row, Capsule("\uE71B", "Copy link", () => CopyText(share.Url)), Dock.Right);
            Put(row, Capsule("\uE711", "Stop sharing", () => { share.Dispose(); shares.Remove(share); RenderContent(); }), Dock.Right);
            Put(row, Text(share.Name, 13, Ink));
            active.Children.Add(row);
        }
        if (active.Children.Count == 0) active.Children.Add(Text("No active shares", 13, Muted));
        body.Children.Add(SettingCard("LAN shares", "Use More options on a file or folder to share it.", active));
        return body;
    }

    async void Share(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return;
        var name = LabelFor(path);
        if (!ConfirmAction("Share over LAN", $"Share “{name}” for 15 minutes?",
            "Anyone on your network with the private link can download it.", "Share", "\uE72D")) return;
        string? package = null;
        try
        {
            if (Directory.Exists(path))
            {
                if (Path.GetPathRoot(path)?.Equals(path, StringComparison.OrdinalIgnoreCase) == true) { Notify("Select a folder or file to share."); return; }
                Directory.CreateDirectory(DataDirectory);
                package = Path.Combine(DataDirectory, $"share-{Guid.NewGuid():N}.zip");
                Notify("Preparing the folder to share…");
                await Task.Run(() => CompressFolder(path, package, Path.GetFileName(path)));
            }
            var share = new LanShare(package ?? path, package == null ? name : name + ".zip", package);
            shares.Add(share);
            CopyText(share.Url);
            if (Location == Network) RenderContent();
            RefreshExplorerHomeViews();
            Prompt("Share over LAN", "Send this link to a device on the same local network. It expires in 15 minutes.", share.Url, "Done");
        }
        catch (Exception error) when (error is IOException or SocketException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (package != null) { try { File.Delete(package); } catch (IOException) { } }
            Notify(error.Message);
        }
    }
}

sealed class LanShare : IDisposable
{
    readonly TcpListener listener;
    readonly CancellationTokenSource lifetime = new(TimeSpan.FromMinutes(15));
    readonly string path;
    readonly string? temp;
    readonly string token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
    int disposed;
    public string Name { get; }
    public string Url { get; }
    public bool Expired => lifetime.IsCancellationRequested;

    public LanShare(string path, string name, string? temporaryPackage)
    {
        this.path = path;
        temp = temporaryPackage;
        Name = name;
        var address = NetworkInterface.GetAllNetworkInterfaces()
            .Where(x => x.OperationalStatus == OperationalStatus.Up && x.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)
            .OrderByDescending(x => x.GetIPProperties().GatewayAddresses.Count > 0)
            .SelectMany(x => x.GetIPProperties().UnicastAddresses)
            .Select(x => x.Address).FirstOrDefault(x => x.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(x))
            ?? throw new InvalidOperationException("Fylr could not find an active local network.");
        listener = new TcpListener(address, 0);
        listener.Start();
        Url = $"http://{address}:{((IPEndPoint)listener.LocalEndpoint).Port}/{token}";
        _ = Listen();
    }

    async Task Listen()
    {
        try
        {
            while (!Expired)
            {
                using var client = await listener.AcceptTcpClientAsync(lifetime.Token);
                try { await Send(client); }
                catch (IOException) { }
                catch (OperationCanceledException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (OperationCanceledException) { }
        catch (SocketException) { }
        finally { Dispose(); }
    }

    async Task Send(TcpClient client)
    {
        var stream = client.GetStream();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var request = new byte[8192];
        var written = 0;
        while (written < request.Length)
        {
            var count = await stream.ReadAsync(request.AsMemory(written), timeout.Token);
            if (count == 0) return;
            written += count;
            if (request.AsSpan(0, written).IndexOf("\r\n\r\n"u8) >= 0) break;
        }
        var first = Encoding.ASCII.GetString(request, 0, written).Split("\r\n", 2)[0].Split(' ');
        if (first.Length < 3 || first[1] != "/" + token || first[0] is not ("GET" or "HEAD") || !File.Exists(path))
        {
            await stream.WriteAsync("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), lifetime.Token);
            return;
        }
        await using var file = File.OpenRead(path);
        var header = $"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: {file.Length}\r\nContent-Disposition: attachment; filename*=UTF-8''{Uri.EscapeDataString(Name)}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header), lifetime.Token);
        if (first[0] == "GET") await file.CopyToAsync(stream, lifetime.Token);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        lifetime.Cancel();
        listener.Stop();
        if (temp != null) { try { File.Delete(temp); } catch (IOException) { } }
    }
}
