using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Fylr;

sealed partial class FylrWindow
{
    const uint InternetLanOptions = 75, InternetRefresh = 37, InternetProxySettingsChanged = 95;
    const uint ConnectionFlags = 1, ConnectionProxy = 2, ConnectionBypass = 3, ConnectionPac = 4, ConnectionUiFlags = 10;
    const uint ManualProxyFlag = 2, PacFlag = 4, AutoDetectProxyFlag = 8;

    sealed record LanProxySettings(uint Flags, uint StoredFlags, string Address, string Server, string Bypass);
    readonly record struct LanProxyEditPolicy(bool Automatic, bool Manual);

    FrameworkElement BuildInternetOptionsApplet()
    {
        var body = new StackPanel();
        var status = Text("", 13, Muted);
        status.TextWrapping = TextWrapping.Wrap;
        status.Margin = new Thickness(0, 0, 0, 10);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        body.Children.Add(status);

        var detect = new CheckBox { Content = "Automatically detect LAN settings", Margin = new Thickness(0, 0, 0, 9) };
        var usePac = new CheckBox { Content = "Use an automatic configuration script", Margin = new Thickness(0, 0, 0, 9) };
        body.Children.Add(detect);
        body.Children.Add(usePac);
        var pac = AddLanOptionField(body, "Configuration script URL");
        var useProxy = new CheckBox { Content = "Use a manual proxy server", Margin = new Thickness(0, 4, 0, 9) };
        body.Children.Add(useProxy);
        var server = AddLanOptionField(body, "Proxy server");
        var bypass = AddLanOptionField(body, "Proxy bypass list");
        var bypassHelp = Text("Separate exceptions with semicolons. Use <local> for local host names.", 12, Muted);
        bypassHelp.TextWrapping = TextWrapping.Wrap;
        body.Children.Add(bypassHelp);

        var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        var apply = Capsule("\uE73E", "Apply LAN settings", () => { });
        apply.Margin = new Thickness(0, 0, 8, 0);
        actions.Children.Add(apply);
        var reload = Capsule("\uE72C", "Refresh LAN settings", () => { });
        actions.Children.Add(reload);
        body.Children.Add(actions);

        LanProxySettings? original = null;
        LanProxyEditPolicy policy = default;
        apply.Click += (_, _) => SaveChanges();
        reload.Click += (_, _) => Refresh();
        foreach (var choice in new[] { detect, usePac, useProxy })
        {
            choice.Checked += (_, _) => UpdateControls();
            choice.Unchecked += (_, _) => UpdateControls();
        }
        foreach (var field in new[] { pac, server, bypass }) field.TextChanged += (_, _) => UpdateControls();
        Refresh();
        return AppletSection("Windows LAN proxy", body);

        void Refresh(string? message = null)
        {
            policy = ReadLanProxyPolicy();
            original = ReadLanProxySettings();
            detect.IsEnabled = usePac.IsEnabled = policy.Automatic && original != null;
            useProxy.IsEnabled = policy.Manual && original != null;
            detect.IsChecked = HasLanFlag(original?.Flags ?? 0, AutoDetectProxyFlag);
            usePac.IsChecked = HasLanFlag(original?.Flags ?? 0, PacFlag);
            useProxy.IsChecked = HasLanFlag(original?.Flags ?? 0, ManualProxyFlag);
            pac.Text = original?.Address ?? "";
            server.Text = original?.Server ?? "";
            bypass.Text = original?.Bypass ?? "";
            status.Text = message ?? (original == null ? "Windows did not provide its LAN proxy settings." :
                policy.Automatic && policy.Manual ? "Changes apply to LAN proxy settings for your Windows account." :
                "Windows policy manages some or all of the LAN proxy settings shown here.");
            UpdateControls();
        }

        void UpdateControls()
        {
            pac.IsEnabled = usePac.IsEnabled && usePac.IsChecked == true;
            server.IsEnabled = bypass.IsEnabled = useProxy.IsEnabled && useProxy.IsChecked == true;
            apply.IsEnabled = original != null && (policy.Automatic &&
                (ChoiceChanged(detect, AutoDetectProxyFlag) || ChoiceChanged(usePac, PacFlag) || pac.Text != original.Address) ||
                policy.Manual && (ChoiceChanged(useProxy, ManualProxyFlag) || server.Text != original.Server || bypass.Text != original.Bypass));
        }

        bool ChoiceChanged(CheckBox choice, uint flag) =>
            original != null && (choice.IsChecked == true) != HasLanFlag(original.Flags, flag);

        void SaveChanges()
        {
            if (original is not { } before || !apply.IsEnabled) return;
            var currentPolicy = ReadLanProxyPolicy();
            if (currentPolicy != policy)
            {
                Refresh("Windows proxy policy changed. The settings have been refreshed.");
                return;
            }
            var address = pac.Text.Trim();
            var proxy = server.Text.Trim();
            var exceptions = bypass.Text.Trim();
            if (policy.Automatic && usePac.IsChecked == true && (ChoiceChanged(usePac, PacFlag) || pac.Text != before.Address) &&
                (!Uri.TryCreate(address, UriKind.Absolute, out var script) || script.Scheme is not ("http" or "https") || script.UserInfo.Length != 0))
            {
                status.Text = "Enter an HTTP or HTTPS configuration script URL.";
                pac.Focus();
                return;
            }
            if (policy.Manual && useProxy.IsChecked == true && (ChoiceChanged(useProxy, ManualProxyFlag) || server.Text != before.Server) && proxy.Length == 0)
            {
                status.Text = "Enter the proxy server address.";
                server.Focus();
                return;
            }
            if (policy.Automatic && pac.Text != before.Address && address.Any(char.IsControl) ||
                policy.Manual && (server.Text != before.Server && proxy.Any(char.IsControl) ||
                                  bypass.Text != before.Bypass && exceptions.Any(char.IsControl)))
            {
                status.Text = "Proxy fields cannot include control characters.";
                return;
            }

            var current = ReadLanProxySettings();
            if (current == null)
            {
                status.Text = "Windows proxy settings could not be refreshed. Your draft is still available.";
                return;
            }
            var flags = current.StoredFlags;
            var flagsEdited = false;
            foreach (var (control, mask, allowed) in new[]
            {
                (detect, AutoDetectProxyFlag, policy.Automatic), (usePac, PacFlag, policy.Automatic), (useProxy, ManualProxyFlag, policy.Manual)
            })
                if (allowed && ChoiceChanged(control, mask))
                {
                    flagsEdited = true;
                    flags = control.IsChecked == true ? flags | mask : flags & ~mask;
                }
            var fields = new List<(uint Option, string Value)>();
            if (policy.Automatic && pac.Text != before.Address) fields.Add((ConnectionPac, address));
            if (policy.Manual && server.Text != before.Server) fields.Add((ConnectionProxy, proxy));
            if (policy.Manual && bypass.Text != before.Bypass) fields.Add((ConnectionBypass, exceptions));
            if (!WriteLanProxySettings(flagsEdited ? flags : null, fields))
            {
                status.Text = "Windows could not apply the LAN proxy settings.";
                return;
            }
            Refresh("Windows LAN proxy settings saved.");
        }
    }

    static TextBox AddLanOptionField(Panel panel, string name)
    {
        panel.Children.Add(Text(name, 13, Ink));
        var field = new TextBox { MinHeight = 34, Margin = new Thickness(0, 4, 0, 9) };
        AutomationProperties.SetName(field, name);
        panel.Children.Add(field);
        return field;
    }

    static bool HasLanFlag(uint flags, uint flag) => (flags & flag) != 0;

    static LanProxyEditPolicy ReadLanProxyPolicy()
    {
        const string scope = @"Software\Policies\Microsoft\Windows\CurrentVersion\Internet Settings";
        const string settings = @"Software\Policies\Microsoft\Internet Explorer\Control Panel";
        try
        {
            using var machineScope = Registry.LocalMachine.OpenSubKey(scope);
            if (machineScope?.GetValue("ProxySettingsPerUser") is 0) return default;
            using var machine = Registry.LocalMachine.OpenSubKey(settings);
            using var user = Registry.CurrentUser.OpenSubKey(settings);
            bool Locked(string name) => machine?.GetValue(name) is 1 || user?.GetValue(name) is 1;
            return Locked("Connection Settings") ? default : new(!Locked("Autoconfig"), !Locked("Proxy"));
        }
        catch (Exception error) when (error is SecurityException or UnauthorizedAccessException or System.IO.IOException) { return default; }
    }

    static LanProxySettings? ReadLanProxySettings() => ReadLanProxySettings(true) ?? ReadLanProxySettings(false);

    static LanProxySettings? ReadLanProxySettings(bool queryUiFlags)
    {
        var options = new LanOption[queryUiFlags ? 5 : 4];
        options[0].Id = ConnectionFlags;
        options[1].Id = ConnectionPac;
        options[2].Id = ConnectionProxy;
        options[3].Id = ConnectionBypass;
        if (queryUiFlags) options[4].Id = ConnectionUiFlags;
        try
        {
            if (!AccessLanOptions(options, write: false)) return null;
            string Read(int index) => Marshal.PtrToStringUni(options[index].Value.Pointer) ?? "";
            var flags = options[0].Value.Number;
            return new(queryUiFlags ? options[4].Value.Number : flags, flags, Read(1), Read(2), Read(3));
        }
        finally
        {
            for (var index = 1; index <= 3; index++)
                if (options[index].Value.Pointer != IntPtr.Zero) GlobalFree(options[index].Value.Pointer);
        }
    }

    static bool WriteLanProxySettings(uint? flags, IReadOnlyList<(uint Option, string Value)> values)
    {
        var options = new LanOption[values.Count + (flags.HasValue ? 1 : 0)];
        if (options.Length == 0) return true;
        var offset = flags.HasValue ? 1 : 0;
        if (flags is uint newFlags) options[0] = new LanOption { Id = ConnectionFlags, Value = new LanValue { Number = newFlags } };
        try
        {
            for (var i = 0; i < values.Count; i++)
                options[i + offset] = new LanOption { Id = values[i].Option, Value = new LanValue { Pointer = Marshal.StringToHGlobalUni(values[i].Value) } };
            if (!AccessLanOptions(options, write: true)) return false;
            InternetSetOptionSignal(IntPtr.Zero, InternetProxySettingsChanged, IntPtr.Zero, 0);
            InternetSetOptionSignal(IntPtr.Zero, InternetRefresh, IntPtr.Zero, 0);
            return true;
        }
        finally
        {
            for (var i = offset; i < options.Length; i++) Marshal.FreeHGlobal(options[i].Value.Pointer);
        }
    }

    static bool AccessLanOptions(LanOption[] options, bool write)
    {
        var buffer = GCHandle.Alloc(options, GCHandleType.Pinned);
        try
        {
            var size = (uint)Marshal.SizeOf<LanOptionList>();
            var list = new LanOptionList { Size = size, Count = (uint)options.Length, Options = buffer.AddrOfPinnedObject() };
            return write
                ? InternetSetLanOptions(IntPtr.Zero, InternetLanOptions, ref list, size)
                : InternetQueryLanOptions(IntPtr.Zero, InternetLanOptions, ref list, ref size);
        }
        finally { buffer.Free(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct LanOptionList
    {
        public uint Size;
        public IntPtr Connection; // Null selects the current user's LAN connection.
        public uint Count, FailedOption;
        public IntPtr Options;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct LanOption { public uint Id; public LanValue Value; }

    [StructLayout(LayoutKind.Explicit)]
    struct LanValue
    {
        [FieldOffset(0)] public uint Number;
        [FieldOffset(0)] public IntPtr Pointer;
        [FieldOffset(0)] public System.Runtime.InteropServices.ComTypes.FILETIME Time;
    }

    [DllImport("wininet.dll", EntryPoint = "InternetQueryOptionW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool InternetQueryLanOptions(IntPtr internet, uint option, ref LanOptionList list, ref uint size);

    [DllImport("wininet.dll", EntryPoint = "InternetSetOptionW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool InternetSetLanOptions(IntPtr internet, uint option, ref LanOptionList list, uint size);

    [DllImport("wininet.dll", EntryPoint = "InternetSetOptionW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool InternetSetOptionSignal(IntPtr internet, uint option, IntPtr value, uint size);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern IntPtr GlobalFree(IntPtr memory);
}
