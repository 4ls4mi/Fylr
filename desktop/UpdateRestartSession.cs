using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;

namespace Fylr;

sealed partial class FylrWindow
{
    enum RestartVisibility { Visible, Minimized, Tray, Hidden }

    sealed record RestartSession(int Schema, DateTimeOffset SavedAt, RestartWindow[] Windows);
    sealed record RestartWindow(RestartVisibility Visibility, bool Parked, bool Active, WindowLayoutSnapshot? Layout,
        int ActiveTab, RestartTab[] Tabs);
    sealed record RestartTab(string Location, string SearchFrom, string Query, RestartScroll Scroll,
        RestartScroll? SearchOrigin, RestartHistory[] Back, RestartHistory[] Forward);
    sealed record RestartHistory(string Location, RestartScroll Scroll);

    sealed record RestartScroll(int ShownItems, int AppletSection, Dictionary<string, BrowserScrollOffset> Offsets)
    {
        public static RestartScroll Capture(BrowserScrollState scroll) =>
            new(scroll.ShownItems, scroll.AppletSection, new(scroll.Offsets, StringComparer.Ordinal));

        public BrowserScrollState Restore()
        {
            var state = new BrowserScrollState { ShownItems = Math.Clamp(ShownItems, 0, 500_000), AppletSection = Math.Max(0, AppletSection) };
            if (Offsets == null) return state;
            foreach (var (key, offset) in Offsets.Take(64))
                if (key.Length <= 1024 && double.IsFinite(offset.Horizontal) && double.IsFinite(offset.Vertical) &&
                    offset.Horizontal >= 0 && offset.Vertical >= 0)
                    state.Offsets.Add(key, offset);
            return state;
        }
    }

    static bool CanRestoreRestartLocation(string? location) => location is { Length: > 0 and <= 32767 } &&
        !location.Contains('\0') && (location is Home or ThisPc or Favorites or Recent or Tags or Network or Settings ||
            WindowsLocationPath(location) != null || Path.IsPathFullyQualified(location));

    static RestartHistory[] CaptureRestartHistory(Stack<BrowserHistoryEntry> history) =>
        history.Take(32).Select(entry => new RestartHistory(entry.Location, RestartScroll.Capture(entry.Scroll))).ToArray();

    static void RestoreRestartHistory(Stack<BrowserHistoryEntry> history, RestartHistory[]? entries)
    {
        foreach (var entry in (entries ?? []).Take(32).Reverse())
            if (entry != null && CanRestoreRestartLocation(entry.Location))
                history.Push(new BrowserHistoryEntry(entry.Location, entry.Scroll?.Restore() ?? new()));
    }

    RestartWindow CaptureRestartWindow(bool parked)
    {
        CaptureBrowserScroll();
        var visibility = IsVisible ? WindowState == WindowState.Minimized ? RestartVisibility.Minimized : RestartVisibility.Visible :
            trayIcon != null ? RestartVisibility.Tray : RestartVisibility.Hidden;
        return new RestartWindow(visibility, parked, IsActive, ReadWindowLayout(allowMinimized: true) ?? observedWindowLayout ?? updateRestartLayout,
            currentTab, tabs.Select(tab => new RestartTab(tab.Location, tab.SearchFrom, tab.Query, RestartScroll.Capture(tab.Scroll),
                tab.SearchOriginScroll is { } origin ? RestartScroll.Capture(origin) : null,
                CaptureRestartHistory(tab.Back), CaptureRestartHistory(tab.Forward))).ToArray());
    }

    void RestoreRestartTabs(RestartWindow saved)
    {
        tabs.Clear();
        foreach (var item in saved.Tabs ?? [])
        {
            var location = item?.Location;
            if (location == Search && item is { Query.Length: > 0 and <= 32000 } && CanRestoreRestartLocation(item.SearchFrom))
            {
                tabs.Add(new BrowserTab(Search)
                {
                    SearchFrom = item.SearchFrom,
                    Query = item.Query,
                    Scroll = item.Scroll?.Restore() ?? new(),
                    SearchOriginScroll = item.SearchOrigin?.Restore()
                });
            }
            else
            {
                tabs.Add(new BrowserTab(CanRestoreRestartLocation(location) ? location! : PreferredExplorerLanding)
                {
                    Scroll = item?.Scroll?.Restore() ?? new()
                });
            }
            var tab = tabs[^1];
            RestoreRestartHistory(tab.Back, item?.Back);
            RestoreRestartHistory(tab.Forward, item?.Forward);
        }
        if (tabs.Count == 0) tabs.Add(new BrowserTab(PreferredExplorerLanding));
        standaloneTaskManager = tabs.Count == 1 && IsTaskManagerLocation(tabs[0].Location);
        SwitchTab(Math.Clamp(saved.ActiveTab, 0, tabs.Count - 1));
    }

    sealed partial class BrowserSession
    {
        const int RestartSessionSchema = 1;
        const int RestartSessionMaxBytes = 12 * 1024 * 1024;
        const int RestartSessionMaxWindows = 256;
        static string UpdateRestartFile => Path.Combine(DataDirectory, "update-restart.json");

        public string PrepareUpdateRestart(string mode)
        {
            DiscardUpdateRestart();
            if (mode is not ("show" or "hidden" or "tray") || windows.Count is 0 or > RestartSessionMaxWindows)
                return mode;

            try
            {
                var saved = new RestartSession(RestartSessionSchema, DateTimeOffset.UtcNow,
                    windows.Select(window => window.CaptureRestartWindow(window == parkedWindow)).ToArray());
                var payload = JsonSerializer.SerializeToUtf8Bytes(saved, JsonOptions);
                if (payload.Length > RestartSessionMaxBytes) return mode;
                Directory.CreateDirectory(DataDirectory);
                File.WriteAllBytes(UpdateRestartFile + ".pending", payload);
                File.Move(UpdateRestartFile + ".pending", UpdateRestartFile, overwrite: true);
                return "resume-" + mode;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                DiscardUpdateRestart();
                return mode;
            }
        }

        public void DiscardUpdateRestart()
        {
            foreach (var path in new[] { UpdateRestartFile, UpdateRestartFile + ".pending" })
                try { File.Delete(path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        static RestartSession? ReadUpdateRestart()
        {
            try
            {
                using var file = new FileStream(UpdateRestartFile, FileMode.Open, FileAccess.Read, FileShare.None, 4096,
                    FileOptions.DeleteOnClose | FileOptions.SequentialScan);
                if (file.Length > RestartSessionMaxBytes) return null;
                var snapshot = JsonSerializer.Deserialize<RestartSession>(file, JsonOptions);
                var age = DateTimeOffset.UtcNow - snapshot?.SavedAt;
                return snapshot is { Schema: RestartSessionSchema, Windows.Length: > 0 and <= RestartSessionMaxWindows } &&
                    age is { } duration && duration >= TimeSpan.FromMinutes(-5) && duration <= TimeSpan.FromHours(2) &&
                    Array.TrueForAll(snapshot.Windows, window => window != null && Enum.IsDefined(window.Visibility)) ? snapshot : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
        }

        public bool TryRestoreUpdateRestart()
        {
            if (exiting || windows.Count != 0 || ReadUpdateRestart() is not { } saved) return false;

            FylrWindow? active = null;
            foreach (var item in saved.Windows)
            {
                var window = CreateWindow(restoreTabs: false);
                window.updateRestartLayout = item.Layout is { IsUsable: true } ? item.Layout : null;
                var hidden = item.Visibility is RestartVisibility.Hidden or RestartVisibility.Tray;
                if (hidden && item.Parked) parkedWindow = window;
                else window.InitializeWindowLayout(window.updateRestartLayout?.Target, windows.Count - 1, false);
                window.RestoreRestartTabs(item);
                if (hidden)
                {
                    window.silentBackgroundStart = item.Visibility == RestartVisibility.Hidden;
                    if (item.Visibility == RestartVisibility.Tray && TrayHost == null) window.SendToTray();
                    continue;
                }

                window.ShowActivated = false;
                window.Show();
                if (item.Visibility == RestartVisibility.Minimized) window.WindowState = WindowState.Minimized;
                else if (item.Active) active = window;
            }
            active?.Activate();
            StartWindowServices(windows[0]);
            return true;
        }
    }
}
