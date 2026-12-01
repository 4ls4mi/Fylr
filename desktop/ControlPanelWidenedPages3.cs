using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Fylr;

// Fonts, default apps, network profiles and indexing locations.
sealed partial class FylrWindow
{
    // ---- Fonts: install and remove ----

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern int AddFontResourceW(string file);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern bool RemoveFontResourceW(string file);

    const string UserFontsKey = @"Software\Microsoft\Windows NT\CurrentVersion\Fonts";

    FrameworkElement BuildFontInstallSection()
    {
        var body = new StackPanel();
        var list = new StackPanel();
        void Reload()
        {
            list.Children.Clear();
            using var key = Registry.CurrentUser.OpenSubKey(UserFontsKey);
            var names = key?.GetValueNames().OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).ToArray() ?? [];
            foreach (var name in names)
            {
                var file = key!.GetValue(name)?.ToString() ?? "";
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                var remove = Capsule("", "Remove", () =>
                {
                    if (!ConfirmWindowsChange("Microsoft.Fonts", "Remove font", name, "Programs that use this font fall back to another one.", "Remove", requiresElevation: false)) return;
                    try
                    {
                        RemoveFontResourceW(file);
                        using var writable = Registry.CurrentUser.OpenSubKey(UserFontsKey, true);
                        writable?.DeleteValue(name, false);
                        if (File.Exists(file)) File.Delete(file);
                        SendMessageTimeoutW(new IntPtr(0xFFFF), 0x001D, IntPtr.Zero, null, 0x0002, 1500, out _);
                        Notify("Font removed.");
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { Notify("Windows could not remove that font."); }
                    Reload();
                });
                remove.Margin = new Thickness(10, 0, 0, 0);
                Put(row, remove, Dock.Right);
                var text = new StackPanel();
                text.Children.Add(Text(name, 13, Ink, FontWeights.SemiBold));
                text.Children.Add(Text(file, 11, Muted));
                Put(row, text);
                list.Children.Add(row);
            }
            if (names.Length == 0) list.Children.Add(Text("You have not installed any fonts for your account.", 12.5, Muted));
        }
        var install = Capsule("", "Install fonts…", () =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Fonts (*.ttf;*.otf;*.ttc)|*.ttf;*.otf;*.ttc", Title = "Choose fonts to install", Multiselect = true };
            if (dialog.ShowDialog(BrowserOwner) != true) return;
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts");
            var added = 0;
            foreach (var source in dialog.FileNames)
            {
                try
                {
                    Directory.CreateDirectory(folder);
                    var target = Path.Combine(folder, Path.GetFileName(source));
                    File.Copy(source, target, true);
                    string family;
                    try { family = new GlyphTypeface(new Uri(target)).Win32FamilyNames.Values.FirstOrDefault() ?? Path.GetFileNameWithoutExtension(source); }
                    catch (Exception error) when (error is FileFormatException or ArgumentException or IOException) { family = Path.GetFileNameWithoutExtension(source); }
                    using var key = Registry.CurrentUser.CreateSubKey(UserFontsKey);
                    key.SetValue(family + (target.EndsWith(".otf", StringComparison.OrdinalIgnoreCase) ? " (OpenType)" : " (TrueType)"), target, RegistryValueKind.String);
                    if (AddFontResourceW(target) > 0) added++;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
            }
            SendMessageTimeoutW(new IntPtr(0xFFFF), 0x001D, IntPtr.Zero, null, 0x0002, 1500, out _);
            Notify(added > 0 ? $"{added} font{(added == 1 ? "" : "s")} installed." : "Windows could not install those fonts.");
            Reload();
        });
        install.HorizontalAlignment = HorizontalAlignment.Left;
        install.Margin = new Thickness(0, 0, 0, 8);
        body.Children.Add(install);
        body.Children.Add(list);
        Reload();
        return AppletSection("Fonts you installed", body);
    }

    // ---- Default programs: what opens each kind of file ----

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    static extern int AssocQueryStringW(uint flags, int what, string association, string? extra, StringBuilder output, ref uint size);

    static string? DefaultAppFor(string association)
    {
        var buffer = new StringBuilder(512);
        var size = (uint)buffer.Capacity;
        return AssocQueryStringW(0x400, 4, association, null, buffer, ref size) == 0 ? buffer.ToString() : null;
    }

    FrameworkElement BuildDefaultAppsReadout()
    {
        var body = new StackPanel();
        (string Label, string Association)[] kinds =
        [
            ("Web browser (http)", "http"), ("Email (mailto)", "mailto"), ("Text documents (.txt)", ".txt"), ("PDF documents (.pdf)", ".pdf"),
            ("Pictures (.jpg)", ".jpg"), ("Pictures (.png)", ".png"), ("Music (.mp3)", ".mp3"), ("Video (.mp4)", ".mp4"),
            ("Archives (.zip)", ".zip"), ("Web pages (.html)", ".html"), ("Word documents (.docx)", ".docx"), ("Spreadsheets (.xlsx)", ".xlsx")
        ];
        body.Children.Add(AppletFacts(kinds.Select(kind => (kind.Label, (string?)(DefaultAppFor(kind.Association) ?? "None chosen"))).ToArray()));
        var note = Text("Windows only lets you pick a default app in its own picker, so Fylr cannot change these for you. Choose one there and it shows here.", 12, Muted);
        note.TextWrapping = TextWrapping.Wrap;
        note.Margin = new Thickness(0, 10, 0, 0);
        body.Children.Add(note);
        var wrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        wrap.Children.Add(ToolCard("", "Choose default apps", "Pick an app for each file type or link type.", () => StartWindowsTool("ms-settings:defaultapps")));
        body.Children.Add(wrap);
        return AppletSection("Current defaults", body);
    }

    // ---- Network profile type ----

    FrameworkElement BuildNetworkProfileSection()
    {
        var body = new StackPanel();
        body.Children.Add(Text("Reading network profiles…", 12.5, Muted));
        var section = AppletSection("Network profile type", body);
        section.Loaded += async (_, _) =>
        {
            try
            {
                var rows = JsonRows(await ReadPowerShell("Get-NetConnectionProfile | ForEach-Object { [pscustomobject]@{ Name=$_.Name; Interface=$_.InterfaceAlias; Category=[string]$_.NetworkCategory; Index=$_.InterfaceIndex; IPv4=[string]$_.IPv4Connectivity } } | ConvertTo-Json -Compress"));
                body.Children.Clear();
                foreach (var row in rows)
                {
                    var alias = Field(row, "Interface");
                    var category = Field(row, "Category");
                    var index = category switch { "Public" => 0, "Private" => 1, _ => 2 };
                    var combo = InstantChoice(["Public network (Recommended)", "Private network", "Domain network"], index, picked =>
                    {
                        if (picked == 2) return false;
                        try { return RunNetworkPowerShell($"Set-NetConnectionProfile -InterfaceAlias {PowerShellQuote(alias)} -NetworkCategory {(picked == 0 ? "Public" : "Private")}").GetAwaiter().GetResult() == 0; }
                        catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error)) { return false; }
                    });
                    body.Children.Add(Labelled(Field(row, "Name") + "  ·  " + alias + "  ·  Internet: " + Field(row, "IPv4"), combo));
                }
                if (rows.Count == 0) body.Children.Add(Text("You are not connected to a network.", 12.5, Muted));
            }
            catch (Exception error) when (error is IOException or Win32Exception or JsonException)
            { body.Children.Clear(); body.Children.Add(Text("Windows could not read the network profiles.", 12.5, Muted)); }
            var wrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            wrap.Children.Add(ToolCard("", "Troubleshoot problems", "Diagnose and repair network problems.", () => Navigate(AppletLocation("Microsoft.Troubleshooting"))));
            wrap.Children.Add(ToolCard("", "Internet Options", "Proxy, security zones and browsing data.", () => Navigate(AppletLocation("Microsoft.InternetOptions"))));
            wrap.Children.Add(ToolCard("", "Windows Defender Firewall", "Firewall profiles and allowed apps.", () => Navigate(AppletLocation("Microsoft.WindowsFirewall"))));
            body.Children.Add(wrap);
        };
        return section;
    }

    // ---- Indexing Options: included locations ----

    FrameworkElement BuildIndexedLocationsSection()
    {
        var body = new StackPanel();
        var any = false;
        try
        {
            using var rules = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows Search\CrawlScopeManager\Windows\SystemIndex\WorkingSetRules");
            if (rules != null)
                foreach (var name in rules.GetSubKeyNames())
                {
                    using var rule = rules.OpenSubKey(name);
                    if (rule?.GetValue("URL")?.ToString() is not { Length: > 0 } url || rule.GetValue("Include") is not int include) continue;
                    var location = Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsFile ? uri.LocalPath : url;
                    var row = Text(location + (include == 0 ? "   (excluded)" : ""), 12.5, include == 0 ? Muted : Ink);
                    row.Margin = new Thickness(0, 3, 0, 3);
                    body.Children.Add(row);
                    any = true;
                }
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        if (!any) body.Children.Add(Text("Windows did not list any indexed locations.", 12.5, Muted));
        return AppletSection("Included and excluded locations", body);
    }
}
