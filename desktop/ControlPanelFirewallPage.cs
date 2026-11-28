using System;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Fylr;

sealed partial class FylrWindow
{
    static readonly SemaphoreSlim FirewallChanges = new(1, 1);

    sealed record FirewallProfile(string Name, string Argument, bool Active, bool Enabled,
        bool BlocksAllInbound, int DefaultInbound, int DefaultOutbound);

    FrameworkElement BuildFirewallApplet()
    {
        var page = new StackPanel();
        var profiles = new StackPanel();
        var feedback = Text("Reading Windows Firewall profiles…", 13, Muted);
        feedback.Margin = new Thickness(0, 8, 0, 8);
        feedback.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite);
        page.Children.Add(feedback);
        var refresh = new Button
        {
            Content = Inline("\uE72C", "Refresh profiles", Ink), HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 10)
        };
        AutomationProperties.SetName(refresh, "Refresh firewall profiles");
        page.Children.Add(refresh);
        page.Children.Add(profiles);
        bool busy = false, loaded = false;
        FirewallProfile[] current = [];

        void RenderProfiles()
        {
            profiles.Children.Clear();
            foreach (var profile in current)
            {
                var body = new StackPanel();
                body.Children.Add(AppletFacts(("Network profile", profile.Active ? "Active" : "Inactive"),
                    ("Local firewall", profile.Enabled ? "On" : "Off"),
                    ("Default inbound", FirewallActionLabel(profile.DefaultInbound)),
                    ("Default outbound", FirewallActionLabel(profile.DefaultOutbound)),
                    ("Inbound allow rules", profile.BlocksAllInbound ? "Ignored. All inbound connections are blocked." : "Applied")));
                var change = new Button
                {
                    Content = profile.Enabled ? "Turn firewall off" : "Turn firewall on",
                    HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 7, 0, 0), IsEnabled = !busy
                };
                AutomationProperties.SetName(change, (string)change.Content + " for " + profile.Name.ToLowerInvariant());
                change.Click += async (_, _) => await ChangeProfile(profile);
                body.Children.Add(change);
                profiles.Children.Add(AppletSection(profile.Name, body));
            }
        }

        async Task<bool> ReadProfiles()
        {
            try
            {
                current = await Task.Run(ReadFirewallProfiles);
                return true;
            }
            catch (Exception error) when (error is COMException or TypeLoadException or InvalidCastException or
                InvalidOperationException or UnauthorizedAccessException)
            {
                current = [];
                feedback.Text = error is UnauthorizedAccessException
                    ? "Windows denied access to the firewall profiles."
                    : "Windows Firewall could not be read. Check that its Windows service is running.";
                return false;
            }
        }

        void SetBusy(bool value)
        {
            busy = value;
            refresh.IsEnabled = !value;
            profiles.IsEnabled = !value;
        }

        async Task Refresh()
        {
            if (busy) return;
            SetBusy(true);
            feedback.Text = "Reading Windows Firewall profiles…";
            try
            {
                if (await ReadProfiles()) feedback.Text = "Organization policy can override local firewall settings.";
            }
            finally
            {
                SetBusy(false);
                RenderProfiles();
            }
        }

        async Task ChangeProfile(FirewallProfile profile)
        {
            if (busy || !ConfirmFirewallChange(profile)) return;
            if (!FirewallChanges.Wait(0))
            {
                feedback.Text = "A firewall change is already in progress.";
                return;
            }
            SetBusy(true);
            feedback.Text = "Waiting for Windows to apply the firewall change…";
            try
            {
                var turnOn = !profile.Enabled;
                var result = await WindowsManagementQuery.RunApprovedTool("netsh.exe",
                    ["advfirewall", "set", profile.Argument, "state", turnOn ? "on" : "off"]);
                var refreshed = await ReadProfiles();
                if (result != 0) feedback.Text = $"Windows could not change the firewall (code {result}).";
                else if (refreshed)
                {
                    var updated = current.Single(item => item.Argument == profile.Argument);
                    feedback.Text = updated.Enabled == turnOn
                        ? $"The local firewall is {(turnOn ? "on" : "off")} for {profile.Name.ToLowerInvariant()}."
                        : "Windows still reports the previous setting. Organization policy may control this profile.";
                }
            }
            catch (Win32Exception error) when (error.NativeErrorCode == 1223)
            {
                feedback.Text = "Administrator approval was canceled.";
            }
            catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error))
            {
                feedback.Text = "Windows could not start the firewall change.";
            }
            finally
            {
                FirewallChanges.Release();
                SetBusy(false);
                RenderProfiles();
            }
        }

        refresh.Click += async (_, _) => await Refresh();
        page.Loaded += async (_, _) =>
        {
            if (loaded) return;
            loaded = true;
            await Refresh();
        };
        return page;
    }

    static FirewallProfile[] ReadFirewallProfiles()
    {
        var firewallType = Type.GetTypeFromProgID("HNetCfg.FwPolicy2", throwOnError: true);
        var instance = Activator.CreateInstance(firewallType!) ??
            throw new InvalidOperationException("Windows did not return its firewall policy.");
        try
        {
            dynamic policy = instance;
            int active = policy.CurrentProfileTypes;
            FirewallProfile Profile(int mask, string name, string argument) =>
                new(name, argument, (active & mask) != 0, (bool)policy.FirewallEnabled[mask],
                    (bool)policy.BlockAllInboundTraffic[mask], (int)policy.DefaultInboundAction[mask],
                    (int)policy.DefaultOutboundAction[mask]);
            // NET_FW_PROFILE_TYPE2 is a flag set; the property calls accept one profile at a time.
            return [Profile(1, "Domain networks", "domainprofile"), Profile(2, "Private networks", "privateprofile"),
                Profile(4, "Public networks", "publicprofile")];
        }
        finally { Marshal.FinalReleaseComObject(instance); }
    }

    static string FirewallActionLabel(int action) => action switch
    {
        0 => "Block",
        1 => "Allow",
        _ => "Unavailable"
    };

    bool ConfirmFirewallChange(FirewallProfile profile)
    {
        var verb = profile.Enabled ? "Turn off" : "Turn on";
        var explanation = profile.Enabled
            ? "Turning off the firewall stops Windows Firewall from filtering connections on this network profile."
            : "Turning on the firewall applies its existing network rules to this profile.";
        return ConfirmWindowsChange("Microsoft.WindowsDefenderFirewall", verb + " Windows Firewall", profile.Name, explanation, verb);
    }
}
