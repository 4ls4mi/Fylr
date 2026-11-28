using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.CSharp.RuntimeBinder;

namespace Fylr;

sealed partial class FylrWindow
{
    sealed record DesktopVoice(string Id, string Label);
    const string DesktopSpeechCategory = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech\Voices";
    const int SpeakPreviewFlags = 1 | 2 | 16; // Async, replace any preview already playing, plain text.

    FrameworkElement BuildWindowsSpeechApplet()
    {
        var body = new StackPanel();
        var status = Text("", 13, Muted);
        status.TextWrapping = TextWrapping.Wrap;
        status.Margin = new Thickness(0, 0, 0, 9);
        body.Children.Add(status);
        var choices = new ComboBox { DisplayMemberPath = nameof(DesktopVoice.Label), MinWidth = 200, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(choices, "Installed desktop voice");
        body.Children.Add(choices);
        var rate = AddSystemSlider(body, "Preview speed", 0, 20, 10);
        rate.AutoToolTipPlacement = System.Windows.Controls.Primitives.AutoToolTipPlacement.None;
        var phrase = new TextBox
        {
            Text = "This is a preview of the selected Windows desktop voice.", MinHeight = 38,
            MaxLength = 500, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 9)
        };
        AutomationProperties.SetName(phrase, "Speech preview text");
        body.Children.Add(phrase);
        var buttons = new WrapPanel();
        body.Children.Add(buttons);
        var preview = Capsule("\uE768", "Play preview", () => { });
        var stop = Capsule("\uE71A", "Stop preview", () => { });
        var makeDefault = Capsule("\uE73E", "Set default desktop voice", () => { });
        var refresh = Capsule("\uE72C", "Refresh voices", () => { });
        foreach (var button in new[] { preview, stop, makeDefault, refresh })
        {
            button.Margin = new Thickness(0, 0, 8, 5);
            buttons.Children.Add(button);
        }
        string? selectedDefault = null;
        object? talking = null;
        preview.Click += (_, _) => PlayPreview();
        stop.Click += (_, _) => StopPreview();
        makeDefault.Click += (_, _) => SetDefault();
        refresh.Click += (_, _) => Refresh();
        choices.SelectionChanged += (_, _) => UpdateButtons();
        phrase.TextChanged += (_, _) => UpdateButtons();
        body.Unloaded += (_, _) => StopPreview();
        StopPreview();
        Refresh();
        return AppletSection("Windows desktop speech", body);

        void Refresh()
        {
            var result = ReadDesktopVoices();
            selectedDefault = result.Current;
            choices.ItemsSource = result.Voices;
            choices.SelectedItem = result.Voices.FirstOrDefault(voice => string.Equals(voice.Id, selectedDefault, StringComparison.OrdinalIgnoreCase))
                ?? result.Voices.FirstOrDefault();
            choices.IsEnabled = result.Voices.Count > 0;
            status.Text = result.Voices.Count == 0 ? "Windows did not provide any desktop speech voices." :
                selectedDefault == null ? "Windows did not report the default desktop voice." :
                "Choose a voice for apps that use the Windows desktop speech service.";
            UpdateButtons();
        }

        void UpdateButtons()
        {
            preview.IsEnabled = choices.SelectedItem is DesktopVoice && !string.IsNullOrWhiteSpace(phrase.Text);
            makeDefault.IsEnabled = choices.SelectedItem is DesktopVoice voice &&
                !string.Equals(selectedDefault, voice.Id, StringComparison.OrdinalIgnoreCase);
        }

        void PlayPreview()
        {
            if (choices.SelectedItem is not DesktopVoice voice || string.IsNullOrWhiteSpace(phrase.Text)) return;
            StopPreview();
            object? token = null;
            try
            {
                talking = ActivateDesktopSpeech("SAPI.SpVoice");
                token = ActivateDesktopSpeech("SAPI.SpObjectToken");
                if (talking == null || token == null) throw new COMException("Speech automation is unavailable.");
                ((dynamic)token).SetId(voice.Id, DesktopSpeechCategory, false);
                ((dynamic)talking).Voice = token;
                ((dynamic)talking).Rate = (int)rate.Value - 10;
                ((dynamic)talking).Speak(phrase.Text.Trim(), SpeakPreviewFlags);
                stop.IsEnabled = true;
            }
            catch (Exception error) when (error is COMException or RuntimeBinderException or UnauthorizedAccessException)
            {
                StopPreview();
                Notify("Windows could not play the selected desktop voice.");
            }
            finally { Release(token); }
        }

        void StopPreview()
        {
            stop.IsEnabled = false;
            if (talking == null) return;
            try { ((dynamic)talking).Speak("", SpeakPreviewFlags); }
            catch (Exception error) when (error is COMException or RuntimeBinderException or UnauthorizedAccessException) { }
            finally { Release(talking); talking = null; }
        }

        void SetDefault()
        {
            if (choices.SelectedItem is not DesktopVoice voice) return;
            object? category = null;
            var saved = false;
            try
            {
                category = ActivateDesktopSpeech("SAPI.SpObjectTokenCategory");
                if (category != null)
                {
                    ((dynamic)category).SetId(DesktopSpeechCategory, false);
                    ((dynamic)category).Default = voice.Id;
                    saved = string.Equals((string)((dynamic)category).Default, voice.Id, StringComparison.OrdinalIgnoreCase);
                }
            }
            catch (Exception error) when (error is COMException or RuntimeBinderException or UnauthorizedAccessException) { }
            finally { Release(category); }
            Refresh();
            Notify(saved ? "Windows default desktop voice saved." : "Windows could not change the default desktop voice.");
        }
    }

    static object? ActivateDesktopSpeech(string progId) =>
        Type.GetTypeFromProgID(progId) is Type type ? Activator.CreateInstance(type) : null;

    static (List<DesktopVoice> Voices, string? Current) ReadDesktopVoices()
    {
        var voices = new List<DesktopVoice>();
        object? speech = null, tokens = null, current = null;
        string? selected = null;
        try
        {
            speech = ActivateDesktopSpeech("SAPI.SpVoice");
            if (speech == null) return (voices, selected);
            current = ((dynamic)speech).Voice;
            selected = current == null ? null : (string)((dynamic)current).Id;
            tokens = ((dynamic)speech).GetVoices("", "");
            var count = (int)((dynamic)tokens).Count;
            for (var i = 0; i < count; i++)
            {
                object token = ((dynamic)tokens).Item(i);
                try { voices.Add(new((string)((dynamic)token).Id, (string)((dynamic)token).GetDescription(0))); }
                finally { Release(token); }
            }
        }
        catch (Exception error) when (error is COMException or RuntimeBinderException or UnauthorizedAccessException) { }
        finally { Release(tokens); Release(current); Release(speech); }
        return (voices, selected);
    }

    FrameworkElement BuildWindowsIndexingApplet()
    {
        var panel = new StackPanel();
        var details = new ContentControl();
        panel.Children.Add(details);
        var outcome = Text("", 13, Muted);
        outcome.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(outcome, AutomationLiveSetting.Polite);
        panel.Children.Add(outcome);
        bool canReindex;
        using (var identity = WindowsIdentity.GetCurrent())
            canReindex = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);

        var buttons = new WrapPanel { Margin = new Thickness(0, 9, 0, 0) };
        panel.Children.Add(buttons);
        var refresh = Capsule("\uE72C", "Refresh index status", () => { });
        refresh.Margin = new Thickness(0, 0, 8, 0);
        var reindex = Capsule("\uE895", "Re-index existing locations", () => { });
        if (!canReindex)
        {
            reindex.ToolTip = "Administrator access is required to request Windows indexing changes.";
            ToolTipService.SetShowOnDisabled(reindex, true);
        }
        reindex.IsEnabled = false;
        buttons.Children.Add(refresh);
        buttons.Children.Add(reindex);
        var revision = 0;
        Task<WindowsIndexStatus?>? pendingRead = null;
        refresh.Click += (_, _) => _ = Refresh();
        reindex.Click += (_, _) => _ = Reindex();
        panel.Loaded += (_, _) => _ = Refresh();
        panel.Unloaded += (_, _) => revision++;
        return AppletSection("Windows Search index", panel);

        async Task Refresh(string? completion = null)
        {
            var request = ++revision;
            reindex.IsEnabled = refresh.IsEnabled = false;
            outcome.Text = "Reading the Windows Search index…";
            if (pendingRead == null || pendingRead.IsCompleted) pendingRead = Task.Run(ReadWindowsIndex);
            WindowsIndexStatus? result = null;
            string? readIssue = null;
            try { result = await pendingRead.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (TimeoutException) { readIssue = "Windows Search has not responded yet."; }
            if (request != revision || !panel.IsLoaded) return;
            refresh.IsEnabled = true;
            reindex.IsEnabled = canReindex && result != null;
            outcome.Text = completion ?? readIssue ?? (result == null ? "Windows Search did not provide its index status." : "");
            details.Content = result == null ? null : AppletFacts(
                ("Status", result.Status), ("Items indexed", result.Indexed.ToString("N0", CultureInfo.CurrentCulture)),
                ("Items pending in the next pass", result.Queued?.ToString("N0", CultureInfo.CurrentCulture)));
        }

        async Task Reindex()
        {
            var request = ++revision;
            reindex.IsEnabled = refresh.IsEnabled = false;
            outcome.Text = "Requesting a refresh from Windows Search…";
            var result = await Task.Run(ReindexWindowsSearch);
            if (request != revision || !panel.IsLoaded) return;
            await Refresh(result ? "Windows Search accepted the re-index request." : "Windows Search could not start re-indexing.");
        }
    }

    sealed record WindowsIndexStatus(string Status, int Indexed, int? Queued);

    static WindowsIndexStatus? ReadWindowsIndex()
    {
        try
        {
            var service = (WindowsSearchManager)new SearchManagerComClass();
            WindowsSearchCatalog? catalog = null;
            try
            {
                service.GetCatalog("SystemIndex", out catalog);
                catalog.GetCatalogStatus(out var status, out _);
                catalog.NumberOfItems(out var count);
                int? queued = null;
                try { catalog.NumberOfItemsToIndex(out var queue, out _, out _); queued = queue; }
                catch (Exception error) when (error is COMException or UnauthorizedAccessException) { }
                return new(status switch
                {
                    0 => "Idle", 1 => "Paused", 2 => "Recovering", 3 => "Full indexing",
                    4 => "Incremental indexing", 5 => "Processing changes", 6 => "Shutting down", _ => "Unavailable"
                }, count, queued);
            }
            finally { Release(catalog); Release(service); }
        }
        catch (Exception error) when (error is COMException or InvalidCastException or UnauthorizedAccessException) { return null; }
    }

    static bool ReindexWindowsSearch()
    {
        try
        {
            var service = (WindowsSearchManager)new SearchManagerComClass();
            WindowsSearchCatalog? catalog = null;
            try
            {
                service.GetCatalog("SystemIndex", out catalog);
                catalog.Reindex(); // Re-crawl the catalog while retaining entries until replacements are ready.
                return true;
            }
            finally { Release(catalog); Release(service); }
        }
        catch (Exception error) when (error is COMException or InvalidCastException or UnauthorizedAccessException) { return false; }
    }

    [ComImport, Guid("7D096C5F-AC08-4F1F-BEB7-5C22C517CE39")]
    class SearchManagerComClass;

    [ComImport, Guid("AB310581-AC80-11D1-8DF3-00C04FB6EF69"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface WindowsSearchManager
    {
        // Keep the Windows SDK method order for the native COM vtables.
        void GetIndexerVersionString([MarshalAs(UnmanagedType.LPWStr)] out string version);
        void GetIndexerVersion(out uint major, out uint minor);
        void GetParameter([MarshalAs(UnmanagedType.LPWStr)] string name, out IntPtr value);
        void SetParameter([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr value);
        void GetProxyName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        void GetBypassList([MarshalAs(UnmanagedType.LPWStr)] out string list);
        void SetProxy(uint access, [MarshalAs(UnmanagedType.Bool)] bool bypassLocal, uint port,
            [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string bypassList);
        void GetCatalog([MarshalAs(UnmanagedType.LPWStr)] string name, out WindowsSearchCatalog catalog);
    }

    [ComImport, Guid("AB310581-AC80-11D1-8DF3-00C04FB6EF50"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface WindowsSearchCatalog
    {
        void GetName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        void GetParameter([MarshalAs(UnmanagedType.LPWStr)] string name, out IntPtr value);
        void SetParameter([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr value);
        void GetCatalogStatus(out int status, out int pauseReason);
        void Reset();
        void Reindex();
        void ReindexMatchingUrls([MarshalAs(UnmanagedType.LPWStr)] string pattern);
        void ReindexSearchRoot([MarshalAs(UnmanagedType.LPWStr)] string root);
        void SetConnectTimeout(uint value);
        void GetConnectTimeout(out uint value);
        void SetDataTimeout(uint value);
        void GetDataTimeout(out uint value);
        void NumberOfItems(out int count);
        void NumberOfItemsToIndex(out int incremental, out int notifications, out int highPriority);
    }
}
