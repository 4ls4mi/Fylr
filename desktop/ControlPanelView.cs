using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Fylr;

sealed class ControlPanelView : ScrollViewer
{
    const string AllItems = "::{21EC2020-3AEA-1069-A2DD-08002B30309D}";
    const string Categories = "::{26EE0668-A00A-44D7-9371-BEB064C98683}";
    const string ThisPc = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
    const string NamespaceKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\ControlPanel\NameSpace";
    const string ClassKey = @"SOFTWARE\Classes\CLSID\";
    readonly Action<string> failed;
    readonly WrapPanel applets = new() { ItemWidth = 246, Margin = new Thickness(16, 6, 14, 18) };
    int refreshVersion;

    sealed record Applet(string Canonical, string Label, string ClassId, string? IconResource);

    public ControlPanelView(Action<string> failed)
    {
        this.failed = failed;
        Content = applets;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        AutomationProperties.SetName(this, "Control Panel");
        RefreshContents();
    }

    public static bool Handles(string parsingName)
    {
        var name = parsingName.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) ? parsingName[6..] : parsingName;
        if (name.StartsWith(ThisPc + @"\::", StringComparison.OrdinalIgnoreCase)) name = name[(ThisPc.Length + 1)..];
        else if (name.StartsWith(ThisPc + "::", StringComparison.OrdinalIgnoreCase)) name = name[ThisPc.Length..];
        if (name.Equals("ControlPanelFolder", StringComparison.OrdinalIgnoreCase) ||
            name.Equals(AllItems, StringComparison.OrdinalIgnoreCase) ||
            name.Equals(Categories, StringComparison.OrdinalIgnoreCase)) return true;
        if (!name.StartsWith(Categories + "\\", StringComparison.OrdinalIgnoreCase)) return false;
        var category = name[(Categories.Length + 1)..];
        return category.Length is 1 or 2 && category.All(char.IsAsciiDigit);
    }

    public bool RefreshContents()
    {
        var version = ++refreshVersion;
        try
        {
            var installed = ReadApplets();
            applets.Children.Clear();
            var icons = new List<(Applet Item, Border Slot)>();
            foreach (var item in installed)
            {
                var slot = AddButton(item.Label, () =>
                {
                    if (!OpenControlPanel(item.Canonical)) failed("Windows could not open " + item.Label + ".");
                });
                icons.Add((item, slot));
            }
            if (icons.Count > 0)
            {
                _ = LoadIcons(icons, version);
                return true;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { }
        if (applets.Children.Count == 0)
        {
            applets.Children.Add(new TextBlock
            {
                Text = "Windows has no available Control Panel items.",
                Margin = new Thickness(8),
                TextWrapping = TextWrapping.Wrap
            });
            AddButton("Open Control Panel in Windows", () =>
            {
                if (!OpenControlPanel(null)) failed("Windows could not open Control Panel.");
            });
        }
        return false;
    }

    Border AddButton(string label, Action open)
    {
        var fallback = new TextBlock
        {
            Text = "\uE713", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 19,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        fallback.SetResourceReference(TextBlock.ForegroundProperty, "FylrThemeMenuAccent");
        var icon = new Border
        {
            Width = 32, Height = 32, Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Child = fallback
        };
        DockPanel.SetDock(icon, Dock.Left);
        var content = new DockPanel();
        content.Children.Add(icon);
        content.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        var button = new Button
        {
            Content = content,
            Margin = new Thickness(2, 2, 8, 4),
            Padding = new Thickness(12, 7, 8, 7),
            MinHeight = 42,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            ToolTip = label
        };
        AutomationProperties.SetName(button, label);
        button.Click += (_, _) => open();
        applets.Children.Add(button);
        return icon;
    }

    async Task LoadIcons(List<(Applet Item, Border Slot)> icons, int version)
    {
        var artwork = await Task.Run(() => icons.Select(icon => ReadAppletIcon(icon.Item)).ToArray()).ConfigureAwait(false);
        if (Dispatcher.HasShutdownStarted) return;
        await Dispatcher.InvokeAsync(() =>
        {
            if (refreshVersion != version) return;
            for (var index = 0; index < artwork.Length; index++)
            {
                if (artwork[index] is { } image)
                    icons[index].Slot.Child = new Image { Source = image, Stretch = Stretch.Uniform };
            }
        });
    }

    static BitmapSource? ReadAppletIcon(Applet item)
    {
        if (item.IconResource is { Length: > 0 } resource)
        {
            try
            {
                var index = 0;
                var comma = resource.LastIndexOf(',');
                if (comma >= 0 && int.TryParse(resource[(comma + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
                {
                    index = number;
                    resource = resource[..comma];
                }
                var path = Environment.ExpandEnvironmentVariables(resource.Trim().TrimStart('@').Trim('"'));
                if (Path.IsPathFullyQualified(path) && File.Exists(path) && Native.ExtractIcon(path, index) is { } icon)
                    return icon;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or ExternalException) { }
        }
        return Native.SystemIcon("shell:::" + item.ClassId, 32);
    }

    static List<Applet> ReadApplets()
    {
        var items = new List<Applet>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var index = Registry.LocalMachine.OpenSubKey(NamespaceKey);
        if (index == null) return items;
        foreach (var key in index.GetSubKeyNames())
        {
            if (!Guid.TryParseExact(key, "B", out _)) continue;
            using var applet = Registry.LocalMachine.OpenSubKey(ClassKey + key);
            if (applet?.GetValue("System.ApplicationName") is not string canonical ||
                !IsCanonicalName(canonical) || !names.Add(canonical)) continue;
            var display = applet.GetValue("LocalizedString") as string;
            var label = LocalizedName(display) ?? applet.GetValue("") as string ?? canonical;
            if (string.IsNullOrWhiteSpace(label)) continue;
            using var icon = applet.OpenSubKey("DefaultIcon");
            items.Add(new Applet(canonical, label.Trim(), key, icon?.GetValue("") as string));
        }
        return items.OrderBy(item => item.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    static bool IsCanonicalName(string value) => value.Length is > 2 and <= 160 && char.IsAsciiLetter(value[0]) &&
        value.Contains('.') && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-');

    static string? LocalizedName(string? indirectName)
    {
        if (string.IsNullOrWhiteSpace(indirectName)) return null;
        if (indirectName[0] != '@') return indirectName;
        var resolved = new StringBuilder(512);
        return SHLoadIndirectString(Environment.ExpandEnvironmentVariables(indirectName), resolved,
            (uint)resolved.Capacity, IntPtr.Zero) >= 0 && resolved.Length != 0 ? resolved.ToString() : null;
    }

    static bool OpenControlPanel(string? canonical)
    {
        if (canonical != null && !IsCanonicalName(canonical)) return false;
        try
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "control.exe")) { UseShellExecute = false };
            if (canonical != null)
            {
                start.ArgumentList.Add("/name");
                start.ArgumentList.Add(canonical);
            }
            using var panel = Process.Start(start);
            return panel != null;
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException) { return false; }
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SHLoadIndirectString(string source, StringBuilder output, uint size, IntPtr reserved);
}
