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
    readonly record struct SearchEntry(string Path, bool Folder);
    readonly List<SearchEntry[]> indexed = [];
    static readonly string CacheFile = Path.Combine(DataDirectory, "search-index.gz");
    int indexCount;
    int IndexedCount { get { var host = IndexHost; lock (host.indexGuard) return host.indexCount; } }
    bool indexing;
    bool indexStopped;
    bool refreshIndexAfterScan;
    bool shuttingDown;
    Process? indexProcess;
    CancellationTokenSource? matching;
    readonly List<string> searchResults = [];
    readonly List<LanShare> shares = [];
    string previousQuery = "";
    bool forceSearchStatus;

    async void StartIndex()
    {
        if (visualTest || indexStopped) return;
        reindexTimer.Tick += (_, _) => { reindexTimer.Stop(); BuildIndex(); };
        indexPulse.Tick += (_, _) => { if (indexing) RefreshOpenSearches(); };
        indexPulse.Start();
        periodicIndex.Tick += (_, _) => { if (prefs.SearchAutoRefresh) ScheduleIndexRefresh(); };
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
        var searches = browserSession?.OpenSearches() ?? (Location == Search ? [this] : Enumerable.Empty<FylrWindow>());
        foreach (var window in searches)
        {
            window.forceSearchStatus |= refreshStatus;
            _ = window.Match();
        }
    }

    string[] IndexRoots() => drives.Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Ram)
        .OrderBy(d => d.Name != Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))).Select(d => d.Name).ToArray();

    bool RestoreIndex(string[] paths)
    {
        try
        {
            if (!File.Exists(CacheFile)) return false;
            var loaded = new List<SearchEntry[]>();
            var count = 0;
            using var stream = new GZipStream(File.OpenRead(CacheFile), CompressionMode.Decompress);
            using var reader = new StreamReader(stream);
            if (reader.ReadLine() != CacheHeader(paths)) return false;
            var batch = new List<SearchEntry>(2048);
            while (reader.ReadLine() is string line)
            {
                if (line.Length < 3 || line[1] != '\t') continue;
                batch.Add(new SearchEntry(line[2..], line[0] == 'D'));
                count++;
                if (batch.Count < 2048) continue;
                loaded.Add(batch.ToArray());
                batch.Clear();
            }
            if (batch.Count > 0) loaded.Add(batch.ToArray());
            if (count == 0) return false;
            lock (indexGuard) { indexed.AddRange(loaded); indexCount = count; }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return false; }
    }

    static string CacheHeader(string[] paths) => "FYLR1|" + string.Join('|', paths);

    void PersistIndex(string[] paths)
    {
        SearchEntry[][] sets;
        lock (indexGuard) sets = indexed.ToArray();
        if (sets.Length == 0) return;
        var pending = CacheFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(DataDirectory);
            using (var writer = new StreamWriter(new GZipStream(File.Open(pending, FileMode.Create), CompressionLevel.Fastest)))
            {
                writer.WriteLine(CacheHeader(paths));
                foreach (var batch in sets)
                {
                    foreach (var item in batch)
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

    void ScheduleIndexRefresh()
    {
        if (IndexHost != this) { IndexHost.ScheduleIndexRefresh(); return; }
        if (indexStopped) return;
        if (indexing) { refreshIndexAfterScan = true; return; }
        reindexTimer.Stop();
        reindexTimer.Start();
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
        try
        {
            indexProcess = Process.Start(start);
            if (indexProcess == null) throw new InvalidOperationException("Could not start the search engine.");
            var reader = indexProcess.StandardOutput;
            await Task.Run(async () =>
            {
                var refreshed = new List<SearchEntry[]>();
                var count = 0;
                var batch = new List<SearchEntry>(2048);
                void CompleteBatch()
                {
                    if (batch.Count == 0) return;
                    var complete = batch.ToArray();
                    refreshed.Add(complete);
                    count += complete.Length;
                    batch.Clear();
                    if (!startedWithExisting)
                    {
                        lock (indexGuard) { indexed.Add(complete); indexCount += complete.Length; }
                    }
                }
                while (await reader.ReadLineAsync().ConfigureAwait(false) is string line)
                {
                    if (line.Length < 3 || line[1] != '\t') continue;
                    batch.Add(new SearchEntry(line[2..], line[0] == 'D'));
                    if (batch.Count == 2048) CompleteBatch();
                }
                CompleteBatch();
                if (startedWithExisting && count > 0)
                {
                    lock (indexGuard) { indexed.Clear(); indexed.AddRange(refreshed); indexCount = count; }
                }
            });
            await indexProcess.WaitForExitAsync();
            if (!indexStopped && indexProcess.ExitCode != 0) (browserSession?.VisibleWindow ?? this).Notify("Search could only index part of your drives.");
            else if (!indexStopped) _ = Task.Run(() => PersistIndex(paths));
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            if (!indexStopped) (browserSession?.VisibleWindow ?? this).Notify(error.Message);
        }
        finally
        {
            indexProcess?.Dispose();
            indexProcess = null;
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
        matching?.Cancel();
        var cancel = new CancellationTokenSource();
        matching = cancel;
        var token = cancel.Token;
        var keywords = query.Trim('"').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var allKeywords = keywords.Select(x => x.StartsWith("ext:", StringComparison.OrdinalIgnoreCase) ? "." + x[4..].TrimStart('.') : x.Trim('*', '"')).Where(x => x.Length > 0).ToArray();
        if (allKeywords.Length == 0) { cancel.Dispose(); matching = null; return; }
        var exclusions = prefs.SearchExclusions.Select(x => x.Replace('/', '\\')).ToArray();
        var includeFiles = prefs.SearchFiles;
        var includeFolders = prefs.SearchFolders;
        var exactMatch = prefs.SearchExact;
        var typoTolerance = prefs.SearchTypos;
        var limit = Math.Clamp(prefs.SearchLimit, 25, 5000);
        SearchEntry[][] sets;
        var host = IndexHost;
        lock (host.indexGuard) sets = host.indexed.ToArray();
        try
        {
            var hits = await Task.Run(() =>
            {
                var exact = new List<string>();
                var partial = new List<string>();
                var paths = new List<string>();
                var typos = new List<string>();
                foreach (var batch in sets)
                {
                    token.ThrowIfCancellationRequested();
                    foreach (var item in batch)
                    {
                        var path = item.Path;
                        if (item.Folder ? !includeFolders : !includeFiles) continue;
                        if (exclusions.Any(exclusion => System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(exclusion, path))) continue;
                        var file = Path.GetFileName(path.AsSpan());
                        var sameName = file.Equals(query, StringComparison.OrdinalIgnoreCase) ||
                            Path.GetFileNameWithoutExtension(file).Equals(query, StringComparison.OrdinalIgnoreCase);
                        if (sameName && exact.Count < limit)
                            exact.Add(path);
                        else if (!exactMatch && partial.Count < limit && Matches(file, allKeywords)) partial.Add(path);
                        else if (!exactMatch && paths.Count < limit && Matches(path.AsSpan(), allKeywords)) paths.Add(path);
                        else if (!exactMatch && typoTolerance && allKeywords.Length == 1 && typos.Count < limit && allKeywords[0].Length >= 4 &&
                                 WithinOneEdit(Path.GetFileNameWithoutExtension(file), allKeywords[0])) typos.Add(path);
                    }
                }
                return exact.Concat(partial).Concat(typos).Concat(paths).Distinct(StringComparer.OrdinalIgnoreCase).Take(limit).ToArray();
            }, token);
            if (token.IsCancellationRequested || search.Text.Trim() != query || Location != Search) return;
            if (!searchResults.SequenceEqual(hits, StringComparer.OrdinalIgnoreCase) || host.indexing || searchResults.Count == 0 || forceSearchStatus)
            {
                forceSearchStatus = false;
                searchResults.Clear();
                searchResults.AddRange(hits);
                RenderContent(true);
            }
        }
        catch (OperationCanceledException) { }
        finally { if (matching == cancel) matching = null; cancel.Dispose(); }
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
        if (visualTest || !Directory.Exists(Location)) return;
        try
        {
            var active = Location;
            watcher = new FileSystemWatcher(active) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size };
            FileSystemEventHandler change = (sender, change) => Dispatcher.BeginInvoke(() =>
            {
                if (Location != active) return;
                thumbnails.TryRemove(change.FullPath, out _);
                glimpses.TryRemove(change.FullPath, out _);
                sizes.TryRemove(change.FullPath, out _);
                fileChangePending = true;
                refreshTimer.Stop();
                refreshTimer.Start();
                if (change.ChangeType is WatcherChangeTypes.Created or WatcherChangeTypes.Deleted or WatcherChangeTypes.Renamed)
                    ScheduleIndexRefresh();
            });
            watcher.Changed += change;
            watcher.Created += change;
            watcher.Deleted += change;
            watcher.Renamed += (sender, changeArgs) => change(sender, changeArgs);
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    void Refresh()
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
        sizes.Clear();
        thumbnails.Clear();
        glimpses.Clear();
        folderIcons.Clear();
        systemIcons.Clear();
        RefreshDrives();
        RenderAll();
        if (Location == Search) { _ = Match(); ScheduleIndexRefresh(); }
    }

    void ShutdownServices()
    {
        shuttingDown = true;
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
        prefs.PreviousTabs = tabs.Select(tab => tab.Location == Search ? tab.SearchFrom : tab.Location).ToList();
        prefs.PreviousActiveTab = currentTab;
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
        if (MessageBox.Show(this, $"Share “{name}” for 15 minutes? Anyone on your network with the private link can download it.",
                "Share over LAN", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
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
