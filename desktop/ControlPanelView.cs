using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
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
        try
        {
            var installed = ReadApplets();
            applets.Children.Clear();
            foreach (var (canonical, label) in installed)
            {
                AddButton(label, () =>
                {
                    if (!OpenControlPanel(canonical)) failed("Windows could not open " + label + ".");
                });
            }
            if (installed.Count > 0) return true;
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

    void AddButton(string label, Action open)
    {
        var button = new Button
        {
            Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap },
            Margin = new Thickness(2, 2, 8, 4),
            Padding = new Thickness(12, 7, 8, 7),
            MinHeight = 42,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            ToolTip = label
        };
        AutomationProperties.SetName(button, label);
        button.Click += (_, _) => open();
        applets.Children.Add(button);
    }

    static List<(string Canonical, string Label)> ReadApplets()
    {
        var items = new List<(string, string)>();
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
            if (!string.IsNullOrWhiteSpace(label)) items.Add((canonical, label.Trim()));
        }
        return items.OrderBy(item => item.Item2, StringComparer.CurrentCultureIgnoreCase).ToList();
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
