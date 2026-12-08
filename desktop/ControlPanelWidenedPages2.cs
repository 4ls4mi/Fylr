using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Fylr;

// More full option sets: sound devices, firewall rules, system, regional formats, date and time, accessibility, Internet options.
sealed partial class FylrWindow
{
    // ---- Sound: every playback and recording device ----

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface SoundDeviceCollection
    {
        void GetCount(out uint count);
        void Item(uint index, out SoundDevice device);
    }

    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface SoundPolicyConfig
    {
        [PreserveSig] int GetMixFormat(IntPtr a, IntPtr b);
        [PreserveSig] int GetDeviceFormat(IntPtr a, int b, IntPtr c);
        [PreserveSig] int ResetDeviceFormat(IntPtr a);
        [PreserveSig] int SetDeviceFormat(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int GetProcessingPeriod(IntPtr a, int b, IntPtr c, IntPtr d);
        [PreserveSig] int SetProcessingPeriod(IntPtr a, IntPtr b);
        [PreserveSig] int GetShareMode(IntPtr a, IntPtr b);
        [PreserveSig] int SetShareMode(IntPtr a, IntPtr b);
        [PreserveSig] int GetPropertyValue(IntPtr a, int b, IntPtr c, IntPtr d);
        [PreserveSig] int SetPropertyValue(IntPtr a, int b, IntPtr c, IntPtr d);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
        [PreserveSig] int SetEndpointVisibility(IntPtr a, int b);
    }

    [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
    class SoundPolicyConfigClass;

    sealed record AudioDevice(string Id, string Name, bool Capture, bool IsDefault, int Volume, bool Muted);

    static List<AudioDevice> ReadAudioDevices()
    {
        var found = new List<AudioDevice>();
        SoundDeviceEnumerator? enumerator = null;
        try
        {
            enumerator = (SoundDeviceEnumerator)new SoundDeviceEnumeratorClass();
            foreach (var flow in new[] { 0, 1 })
            {
                string? defaultId = null;
                try
                {
                    enumerator.GetDefaultAudioEndpoint(flow, 0, out var defaultDevice);
                    defaultDevice.GetId(out defaultId);
                    Marshal.ReleaseComObject(defaultDevice);
                }
                catch (COMException) { }
                enumerator.EnumAudioEndpoints(flow, 1, out var pointer);
                var collection = (SoundDeviceCollection)Marshal.GetObjectForIUnknown(pointer);
                Marshal.Release(pointer);
                try
                {
                    collection.GetCount(out var count);
                    for (uint index = 0; index < count; index++)
                    {
                        collection.Item(index, out var device);
                        object? endpoint = null;
                        try
                        {
                            device.GetId(out var id);
                            var volumeGuid = typeof(SoundEndpointVolume).GUID;
                            var volume = 0;
                            var muted = false;
                            try
                            {
                                device.Activate(in volumeGuid, AllComContexts, IntPtr.Zero, out endpoint);
                                if (endpoint is SoundEndpointVolume level)
                                {
                                    level.GetMasterVolumeLevelScalar(out var scalar);
                                    level.GetMute(out muted);
                                    volume = (int)Math.Round(Math.Clamp(scalar, 0, 1) * 100);
                                }
                            }
                            catch (COMException) { }
                            found.Add(new AudioDevice(id, ReadEndpointName(device) ?? id, flow == 1, string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase), volume, muted));
                        }
                        finally
                        {
                            if (endpoint != null) Marshal.ReleaseComObject(endpoint);
                            Marshal.ReleaseComObject(device);
                        }
                    }
                }
                finally { Marshal.ReleaseComObject(collection); }
            }
        }
        catch (Exception error) when (error is COMException or InvalidCastException) { }
        finally { if (enumerator != null) Marshal.ReleaseComObject(enumerator); }
        return found;
    }

    static bool WithAudioDevice(string id, Func<SoundEndpointVolume, bool> use)
    {
        SoundDeviceEnumerator? enumerator = null;
        SoundDevice? device = null;
        object? endpoint = null;
        try
        {
            enumerator = (SoundDeviceEnumerator)new SoundDeviceEnumeratorClass();
            var devices = ReadAudioDevices();
            if (!devices.Any(item => item.Id == id)) return false;
            // IMMDeviceEnumerator.GetDevice is the 3rd method; reach it through the collection instead.
            foreach (var flow in new[] { 0, 1 })
            {
                enumerator.EnumAudioEndpoints(flow, 1, out var pointer);
                var collection = (SoundDeviceCollection)Marshal.GetObjectForIUnknown(pointer);
                Marshal.Release(pointer);
                collection.GetCount(out var count);
                for (uint index = 0; index < count; index++)
                {
                    collection.Item(index, out var candidate);
                    candidate.GetId(out var candidateId);
                    if (candidateId == id) { device = candidate; break; }
                    Marshal.ReleaseComObject(candidate);
                }
                Marshal.ReleaseComObject(collection);
                if (device != null) break;
            }
            if (device == null) return false;
            var volumeGuid = typeof(SoundEndpointVolume).GUID;
            device.Activate(in volumeGuid, AllComContexts, IntPtr.Zero, out endpoint);
            return endpoint is SoundEndpointVolume level && use(level);
        }
        catch (Exception error) when (error is COMException or InvalidCastException) { return false; }
        finally
        {
            if (endpoint != null) Marshal.ReleaseComObject(endpoint);
            if (device != null) Marshal.ReleaseComObject(device);
            if (enumerator != null) Marshal.ReleaseComObject(enumerator);
        }
    }

    static bool SetDefaultAudioDevice(string id)
    {
        try
        {
            var policy = (SoundPolicyConfig)new SoundPolicyConfigClass();
            var ok = true;
            foreach (var role in new[] { 0, 1, 2 }) ok &= policy.SetDefaultEndpoint(id, role) >= 0;
            Marshal.ReleaseComObject(policy);
            return ok;
        }
        catch (Exception error) when (error is COMException or InvalidCastException) { return false; }
    }

    FrameworkElement BuildSoundDevicesSection()
    {
        var page = new StackPanel();
        var playback = new StackPanel();
        var recording = new StackPanel();
        page.Children.Add(AppletSection("Playback devices", playback));
        page.Children.Add(AppletSection("Recording devices", recording));
        void Reload()
        {
            playback.Children.Clear();
            recording.Children.Clear();
            var devices = ReadAudioDevices();
            foreach (var device in devices)
            {
                var target = device.Capture ? recording : playback;
                var row = new Grid { Margin = new Thickness(0, 6, 0, 8) };
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var left = new StackPanel();
                left.Children.Add(Text(device.Name + (device.IsDefault ? "  (default)" : ""), 13.5, Ink, FontWeights.SemiBold));
                var label = Text("Volume " + device.Volume + "%", 11.5, Muted);
                var slider = new Slider { Minimum = 0, Maximum = 100, Value = device.Volume, Width = 340, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0), IsSnapToTickEnabled = true, TickFrequency = 1 };
                AutomationProperties.SetName(slider, device.Name + " volume");
                slider.ValueChanged += (_, _) =>
                {
                    label.Text = "Volume " + (int)slider.Value + "%";
                    WithAudioDevice(device.Id, level => { level.SetMasterVolumeLevelScalar((float)(slider.Value / 100), IntPtr.Zero); return true; });
                };
                var mute = new CheckBox { Content = "Mute", IsChecked = device.Muted, Margin = new Thickness(0, 6, 0, 0) };
                void SetMute() => WithAudioDevice(device.Id, level => { level.SetMute(mute.IsChecked == true, IntPtr.Zero); return true; });
                mute.Checked += (_, _) => SetMute();
                mute.Unchecked += (_, _) => SetMute();
                left.Children.Add(label);
                left.Children.Add(slider);
                left.Children.Add(mute);
                Grid.SetColumn(left, 0);
                row.Children.Add(left);
                if (!device.IsDefault)
                {
                    var make = Capsule("", "Set as default", () =>
                    {
                        Notify(SetDefaultAudioDevice(device.Id) ? device.Name + " is now the default device." : "Windows could not change the default device.");
                        Reload();
                    });
                    make.VerticalAlignment = VerticalAlignment.Top;
                    Grid.SetColumn(make, 1);
                    row.Children.Add(make);
                }
                target.Children.Add(row);
            }
            if (!devices.Any(item => !item.Capture)) playback.Children.Add(Text("No playback devices are installed.", 12.5, Muted));
            if (!devices.Any(item => item.Capture)) recording.Children.Add(Text("No recording devices are installed.", 12.5, Muted));
        }
        Reload();
        var communications = new StackPanel();
        communications.Children.Add(Text("When Windows detects communications activity:", 12.5, Muted));
        communications.Children.Add(RegistryChoice("", @"Software\Microsoft\Multimedia\Audio", "UserDuckingPreference",
            [("Mute all other sounds", 1), ("Reduce all other sounds by 80%", 2), ("Reduce all other sounds by 50%", 3), ("Do nothing", 3 + 1)], 3));
        page.Children.Add(AppletSection("Communications", communications));
        return page;
    }

    // ---- Firewall: allowed features and restore defaults ----

    FrameworkElement BuildFirewallExtrasSection()
    {
        var body = new StackPanel();
        var status = Text("Reading allowed apps and features…", 12.5, Muted);
        body.Children.Add(status);
        var host = AppletSection("Allowed apps and features", body);
        host.Loaded += async (_, _) =>
        {
            try
            {
                var text = await ReadPowerShell("Get-NetFirewallRule -PolicyStore ActiveStore -Direction Inbound -Action Allow | Where-Object { $_.DisplayGroup } | Group-Object DisplayGroup | Sort-Object Name | ForEach-Object { [pscustomobject]@{ Name=$_.Name; On=@($_.Group | Where-Object { $_.Enabled -eq 'True' }).Count; Total=$_.Count } } | ConvertTo-Json -Compress");
                body.Children.Clear();
                var rows = JsonRows(text);
                foreach (var row in rows)
                {
                    var group = Field(row, "Name");
                    var on = int.TryParse(Field(row, "On"), out var enabledCount) ? enabledCount : 0;
                    var box = new CheckBox { Content = group, IsChecked = on > 0, Margin = new Thickness(0, 0, 0, 6) };
                    var busy = false;
                    async void Changed()
                    {
                        if (busy) return;
                        var wanted = box.IsChecked == true;
                        try
                        {
                            var exit = await RunNetworkPowerShell($"Set-NetFirewallRule -DisplayGroup {PowerShellQuote(group)} -Enabled {(wanted ? "True" : "False")}");
                            if (exit == 0) { Notify(group + (wanted ? " allowed." : " blocked.")); return; }
                        }
                        catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error)) { }
                        busy = true; box.IsChecked = !wanted; busy = false;
                        Notify("Windows could not change “" + group + "”.");
                    }
                    box.Checked += (_, _) => Changed();
                    box.Unchecked += (_, _) => Changed();
                    body.Children.Add(box);
                }
                if (rows.Count == 0) body.Children.Add(Text("Windows did not list any allowed apps or features.", 12.5, Muted));
            }
            catch (Exception error) when (error is IOException or Win32Exception or JsonException)
            { body.Children.Clear(); body.Children.Add(Text("Windows could not read the firewall rules.", 12.5, Muted)); }
            var tools = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            tools.Children.Add(Capsule("", "Restore defaults", async () =>
            {
                if (!ConfirmWindowsChange("Microsoft.WindowsFirewall", "Restore firewall defaults", "Windows Defender Firewall",
                    "All firewall rules go back to what Windows ships with. Rules added by apps are removed.", "Restore")) return;
                try
                {
                    var exit = await WindowsManagementQuery.RunApprovedTool("netsh.exe", ["advfirewall", "reset"]);
                    Notify(exit == 0 ? "Firewall defaults restored." : "Windows could not restore the firewall defaults.");
                }
                catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error)) { Notify(ManagementOperationFailure(error)); }
            }));
            body.Children.Add(tools);
        };
        return host;
    }

    // ---- System: computer name, Remote Desktop and environment variables ----

    FrameworkElement BuildSystemOptionsSection()
    {
        var page = new StackPanel();
        var naming = new StackPanel();
        naming.Children.Add(AppletFacts(("Computer name", Environment.MachineName), ("Domain or workgroup", Environment.UserDomainName)));
        var rename = Capsule("", "Rename this PC", async () =>
        {
            var next = Prompt("Rename this PC", "Enter a new computer name (letters, numbers and hyphens, up to 15 characters)", Environment.MachineName, "Rename")?.Trim();
            if (string.IsNullOrWhiteSpace(next) || next.Length > 15 || !System.Text.RegularExpressions.Regex.IsMatch(next, "^[A-Za-z0-9-]+$")) { if (next != null) Notify("Enter a valid computer name."); return; }
            if (!ConfirmWindowsChange("Microsoft.System", "Rename this PC", next, "Windows restarts to finish renaming the PC.", "Rename")) return;
            try
            {
                var exit = await RunNetworkPowerShell("Rename-Computer -NewName " + PowerShellQuote(next) + " -Force");
                Notify(exit == 0 ? "The PC will be renamed after you restart." : "Windows could not rename the PC.");
            }
            catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error)) { Notify(ManagementOperationFailure(error)); }
        });
        rename.HorizontalAlignment = HorizontalAlignment.Left;
        rename.Margin = new Thickness(0, 8, 0, 0);
        naming.Children.Add(rename);
        page.Children.Add(AppletSection("Computer name", naming));

        var remote = new StackPanel();
        const string terminalKey = @"SYSTEM\CurrentControlSet\Control\Terminal Server";
        remote.Children.Add(InstantToggle("Allow remote connections to this computer", () => ReadRegistryNumber(Registry.LocalMachine, terminalKey, "fDenyTSConnections") is int deny ? deny == 0 : null, enabled =>
        {
            try { return RunNetworkPowerShell($"Set-ItemProperty 'HKLM:\\{terminalKey}' fDenyTSConnections {(enabled ? 0 : 1)} -Type DWord").GetAwaiter().GetResult() == 0; }
            catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error)) { return false; }
        }));
        page.Children.Add(AppletSection("Remote Desktop", remote));
        page.Children.Add(BuildEnvironmentVariablesSection());
        return page;
    }

    FrameworkElement BuildEnvironmentVariablesSection()
    {
        var body = new StackPanel();
        var user = new StackPanel();
        var machine = new StackPanel();
        body.Children.Add(Text("User variables", 13, Ink, FontWeights.SemiBold));
        body.Children.Add(user);
        body.Children.Add(Text("System variables", 13, Ink, FontWeights.SemiBold));
        ((TextBlock)body.Children[^1]).Margin = new Thickness(0, 14, 0, 0);
        body.Children.Add(machine);
        void Reload()
        {
            user.Children.Clear();
            machine.Children.Clear();
            foreach (var (target, panel) in new[] { (EnvironmentVariableTarget.User, user), (EnvironmentVariableTarget.Machine, machine) })
            {
                var variables = Environment.GetEnvironmentVariables(target).Cast<System.Collections.DictionaryEntry>()
                    .OrderBy(entry => (string)entry.Key, StringComparer.OrdinalIgnoreCase).ToList();
                foreach (var entry in variables)
                {
                    var name = (string)entry.Key;
                    var value = (string?)entry.Value ?? "";
                    var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                    var actions = new WrapPanel();
                    var edit = Capsule("", "Edit", async () =>
                    {
                        var next = Prompt("Edit variable", name, value, "Save");
                        if (next == null) return;
                        await SetEnvironment(target, name, next);
                        Reload();
                    });
                    var remove = Capsule("", "Delete", async () =>
                    {
                        if (!ConfirmWindowsChange("Microsoft.System", "Delete variable", name, "Programs that use this variable will not find it.", "Delete", requiresElevation: target == EnvironmentVariableTarget.Machine)) return;
                        await SetEnvironment(target, name, null);
                        Reload();
                    });
                    edit.Margin = new Thickness(6, 0, 0, 0);
                    remove.Margin = new Thickness(6, 0, 0, 0);
                    actions.Children.Add(edit);
                    actions.Children.Add(remove);
                    Put(row, actions, Dock.Right);
                    var text = new StackPanel();
                    text.Children.Add(Text(name, 12.5, Ink, FontWeights.SemiBold));
                    var shown = Text(value, 11.5, Muted);
                    shown.TextTrimming = TextTrimming.CharacterEllipsis;
                    shown.ToolTip = value;
                    text.Children.Add(shown);
                    Put(row, text);
                    panel.Children.Add(row);
                }
                var add = Capsule("", "New variable", async () =>
                {
                    var name = Prompt("New variable", "Variable name", "", "Next")?.Trim();
                    if (string.IsNullOrWhiteSpace(name)) return;
                    var value = Prompt("New variable", "Value for " + name, "", "Add");
                    if (value == null) return;
                    await SetEnvironment(target, name, value);
                    Reload();
                });
                add.HorizontalAlignment = HorizontalAlignment.Left;
                add.Margin = new Thickness(0, 6, 0, 0);
                panel.Children.Add(add);
            }
        }
        Reload();
        return AppletSection("Environment variables", body);
    }

    async Task SetEnvironment(EnvironmentVariableTarget target, string name, string? value)
    {
        try
        {
            if (target == EnvironmentVariableTarget.User) Environment.SetEnvironmentVariable(name, value, EnvironmentVariableTarget.User);
            else
            {
                var script = value == null
                    ? $"Remove-ItemProperty 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\Session Manager\\Environment' -Name {PowerShellQuote(name)}"
                    : $"Set-ItemProperty 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\Session Manager\\Environment' -Name {PowerShellQuote(name)} -Value {PowerShellQuote(value)}";
                var exit = await RunNetworkPowerShell(script);
                if (exit != 0) { Notify("Windows could not change the system variable."); return; }
            }
            BroadcastSettingChange("Environment");
            Notify("Saved. Programs started from now on see the change.");
        }
        catch (Exception error) when (error is System.Security.SecurityException or IOException or ArgumentException || WindowsManagementQuery.ExpectedFailure(error))
        { Notify("Windows could not save the variable."); }
    }

    // ---- Region: formats ----

    sealed record RegionalFormatOption(string Label, string? Value);

    FrameworkElement BuildRegionFormatsSection()
    {
        var body = new StackPanel();
        const string international = @"Control Panel\International";
        void Format(string label, string name, string[] suggestions)
        {
            var saved = ReadRegistryString(Registry.CurrentUser, international, name) ?? "";
            var values = suggestions.Prepend(saved).Distinct(StringComparer.Ordinal);
            var choices = new System.Collections.ObjectModel.ObservableCollection<RegionalFormatOption>(values.Select(value =>
                new RegionalFormatOption(value == "" ? "None" : value == " " ? "Space" : value, value)));
            var custom = new RegionalFormatOption("Custom format…", null);
            choices.Add(custom);
            var combo = new ComboBox
            {
                ItemsSource = choices, DisplayMemberPath = nameof(RegionalFormatOption.Label), SelectedIndex = 0,
                MinWidth = 152, MaxWidth = 360, HorizontalAlignment = HorizontalAlignment.Stretch
            };
            AutomationProperties.SetName(combo, label);
            var previous = choices[0];
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedItem is not RegionalFormatOption option) return;
                if (option.Value != null) { previous = option; return; }
                var value = Prompt(label, "Enter a custom format", previous.Value ?? "");
                if (value == null) { combo.SelectedItem = previous; return; }
                var choice = choices.FirstOrDefault(candidate => candidate.Value == value);
                if (choice == null)
                {
                    choice = new RegionalFormatOption(value == "" ? "None" : value == " " ? "Space" : value, value);
                    choices.Insert(choices.Count - 1, choice);
                }
                combo.SelectedItem = choice;
            };
            var apply = Capsule("", "Apply", () =>
            {
                if (combo.SelectedItem is not RegionalFormatOption { Value: { } value } || value == saved) return;
                if (value.Length > 80 || value.Any(char.IsControl)) { Notify("Enter a format of up to 80 characters."); return; }
                try
                {
                    using var key = Registry.CurrentUser.CreateSubKey(international);
                    key.SetValue(name, value, RegistryValueKind.String);
                    BroadcastSettingChange("intl");
                    saved = value;
                    Notify(label + " saved.");
                }
                catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { Notify("Windows could not save that format."); }
            });
            apply.Margin = new Thickness(8, 0, 0, 0);
            var row = new DockPanel();
            Put(row, apply, Dock.Right);
            Put(row, combo);
            body.Children.Add(Labelled(label, row));
        }
        Format("Short date", "sShortDate", ["dd/MM/yyyy", "d/M/yyyy", "MM/dd/yyyy", "M/d/yyyy", "yyyy-MM-dd", "dd-MM-yyyy", "dd.MM.yyyy"]);
        Format("Long date", "sLongDate", ["dddd, d MMMM yyyy", "d MMMM yyyy", "dddd, MMMM d, yyyy", "MMMM d, yyyy"]);
        Format("Short time", "sShortTime", ["HH:mm", "H:mm", "hh:mm tt", "h:mm tt"]);
        Format("Long time", "sTimeFormat", ["HH:mm:ss", "H:mm:ss", "hh:mm:ss tt", "h:mm:ss tt"]);
        Format("Decimal symbol", "sDecimal", [".", ","]);
        Format("Digit grouping symbol", "sThousand", [",", ".", " ", "'"]);
        Format("Currency symbol", "sCurrency", ["$", "€", "£", "¥", "EGP"]);
        body.Children.Add(RegistryChoice("First day of week", international, "iFirstDayOfWeek",
            [("Monday", 0), ("Tuesday", 1), ("Wednesday", 2), ("Thursday", 3), ("Friday", 4), ("Saturday", 5), ("Sunday", 6)], 0, "intl"));
        body.Children.Add(RegistryChoice("Measurement system", international, "iMeasure", [("Metric", 0), ("U.S.", 1)], 0, "intl"));
        return AppletSection("Regional formats", body);
    }

    // ---- Date and Time: automatic time, sync and additional clocks ----

    FrameworkElement BuildDateTimeOptionsSection()
    {
        var body = new StackPanel();
        body.Children.Add(InstantToggle("Set time automatically", () => ReadRegistryNumber(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Services\W32Time\Parameters", "Type") is null &&
            ReadRegistryString(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Services\W32Time\Parameters", "Type") is string type ? !type.Equals("NoSync", StringComparison.OrdinalIgnoreCase) : true, enabled =>
        {
            try
            {
                var script = enabled
                    ? "Set-ItemProperty 'HKLM:\\SYSTEM\\CurrentControlSet\\Services\\W32Time\\Parameters' Type NTP; Set-Service W32Time -StartupType Automatic; Start-Service W32Time"
                    : "Set-ItemProperty 'HKLM:\\SYSTEM\\CurrentControlSet\\Services\\W32Time\\Parameters' Type NoSync";
                return RunNetworkPowerShell(script).GetAwaiter().GetResult() == 0;
            }
            catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error)) { return false; }
        }));
        var tools = new WrapPanel();
        tools.Children.Add(Capsule("", "Sync now", async () =>
        {
            try
            {
                var exit = await WindowsManagementQuery.RunApprovedTool("w32tm.exe", ["/resync", "/force"]);
                Notify(exit == 0 ? "The clock was synchronized." : "Windows could not synchronize the clock.");
            }
            catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error)) { Notify(ManagementOperationFailure(error)); }
        }));
        tools.Children.Add(Capsule("", "Set the date and time manually…", async () =>
        {
            var text = Prompt("Set date and time", "Enter the new date and time, for example 2026-12-01 20:30", DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), "Set");
            if (text == null) return;
            if (!DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var moment)) { Notify("Enter a date and time like 2026-12-01 20:30."); return; }
            if (!ConfirmWindowsChange("Microsoft.DateAndTime", "Change the system clock", moment.ToString("f"), "Turn off “Set time automatically” first, or Windows will correct it again.", "Set")) return;
            try
            {
                var exit = await RunNetworkPowerShell("Set-Date -Date ([datetime]::Parse('" + moment.ToString("s", CultureInfo.InvariantCulture) + "'))");
                Notify(exit == 0 ? "The clock was changed." : "Windows could not change the clock.");
            }
            catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error)) { Notify(ManagementOperationFailure(error)); }
        }));
        foreach (var child in tools.Children.OfType<FrameworkElement>()) child.Margin = new Thickness(0, 0, 8, 8);
        body.Children.Add(tools);
        var servers = ReadRegistryString(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Services\W32Time\Parameters", "NtpServer");
        if (!string.IsNullOrEmpty(servers)) body.Children.Add(AppletFacts(("Time server", servers.Replace(",0x9", "").Replace(",0x8", "").Replace(",0xa", "").Trim())));

        const string clocks = @"Control Panel\TimeDate\AdditionalClocks";
        var zones = TimeZoneInfo.GetSystemTimeZones();
        for (var number = 1; number <= 2; number++)
        {
            var path = clocks + "\\" + number;
            var enabled = ReadRegistryNumber(Registry.CurrentUser, path, "Enable") == 1;
            var currentZone = ReadRegistryString(Registry.CurrentUser, path, "TzRegKeyName");
            var index = Math.Max(-1, Array.FindIndex(zones.ToArray(), zone => zone.Id == currentZone));
            var title = $"Additional clock {number}";
            body.Children.Add(Text(title, 13, Ink, FontWeights.SemiBold));
            ((TextBlock)body.Children[^1]).Margin = new Thickness(0, 10, 0, 4);
            body.Children.Add(InstantToggle("Show this clock", () => enabled, on =>
            {
                try
                {
                    using var key = Registry.CurrentUser.CreateSubKey(path);
                    key.SetValue("Enable", on ? 1 : 0, RegistryValueKind.DWord);
                    if (on && key.GetValue("TzRegKeyName") == null && zones.Count > 0) key.SetValue("TzRegKeyName", TimeZoneInfo.Local.Id);
                    return true;
                }
                catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return false; }
            }));
            body.Children.Add(Labelled("Time zone", InstantChoice(zones.Select(zone => zone.DisplayName).ToArray(), index, choice =>
            {
                try
                {
                    using var key = Registry.CurrentUser.CreateSubKey(path);
                    key.SetValue("TzRegKeyName", zones[choice].Id, RegistryValueKind.String);
                    key.SetValue("DisplayName", zones[choice].StandardName, RegistryValueKind.String);
                    return true;
                }
                catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return false; }
            })));
        }
        return AppletSection("Date and time options", body);
    }

    // ---- Ease of Access ----

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    static extern bool SystemParametersInfoBuffer(uint action, uint parameter, byte[] buffer, uint flags);

    static bool? ReadAccessibilityFlag(uint getAction, int size)
    {
        var buffer = new byte[size];
        BitConverter.GetBytes((uint)size).CopyTo(buffer, 0);
        return SystemParametersInfoBuffer(getAction, (uint)size, buffer, 0) ? (BitConverter.ToUInt32(buffer, 4) & 1) != 0 : null;
    }

    static bool WriteAccessibilityFlag(uint getAction, uint setAction, int size, bool on)
    {
        var buffer = new byte[size];
        BitConverter.GetBytes((uint)size).CopyTo(buffer, 0);
        if (!SystemParametersInfoBuffer(getAction, (uint)size, buffer, 0)) return false;
        var flags = BitConverter.ToUInt32(buffer, 4);
        BitConverter.GetBytes(on ? flags | 1 : flags & ~1u).CopyTo(buffer, 4);
        return SystemParametersInfoBuffer(setAction, (uint)size, buffer, 3);
    }

    FrameworkElement BuildEaseOfAccessOptionsSection()
    {
        var page = new StackPanel();
        var tools = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        tools.Children.Add(ToolCard("", "Start Narrator", "Read what is on the screen aloud.", () => StartWindowsTool("narrator.exe")));
        tools.Children.Add(ToolCard("", "Start Magnifier", "Zoom in on part of the screen.", () => StartWindowsTool("magnify.exe")));
        tools.Children.Add(ToolCard("", "Start On-Screen Keyboard", "Type with the mouse or a touch screen.", () => StartWindowsTool("osk.exe")));
        tools.Children.Add(ToolCard("", "Set up voice access", "Control the PC with your voice.", () => StartWindowsTool("ms-settings:easeofaccess-speechrecognition")));
        page.Children.Add(AppletSection("Quick access tools", tools));

        var keys = new StackPanel();
        keys.Children.Add(InstantToggle("Turn on Filter Keys (ignore brief or repeated keystrokes)", () => ReadAccessibilityFlag(0x0032, 24), on => WriteAccessibilityFlag(0x0032, 0x0033, 24, on)));
        keys.Children.Add(InstantToggle("Turn on Mouse Keys (control the pointer with the numeric keypad)", () => ReadAccessibilityFlag(0x0036, 28), on => WriteAccessibilityFlag(0x0036, 0x0037, 28, on)));
        page.Children.Add(AppletSection("Keyboard and mouse", keys));

        var display = new StackPanel();
        display.Children.Add(RegistryChoice("Text size", @"Software\Microsoft\Accessibility", "TextScaleFactor",
            [("100%", 100), ("110%", 110), ("125%", 125), ("150%", 150), ("175%", 175), ("200%", 200), ("225%", 225)], 100, "WindowMetrics"));
        display.Children.Add(RegistryChoice("Text cursor thickness", @"Control Panel\Desktop", "CaretWidth", Enumerable.Range(1, 20).Select(width => (width.ToString(), width)).ToArray(), 1, "WindowMetrics"));
        display.Children.Add(RegistryChoice("Show notifications for", @"Control Panel\Accessibility", "MessageDuration",
            [("5 seconds", 5), ("7 seconds", 7), ("15 seconds", 15), ("30 seconds", 30), ("1 minute", 60), ("5 minutes", 300)], 5));
        page.Children.Add(AppletSection("Display", display));
        return page;
    }

    // ---- Keyboard ----

    FrameworkElement BuildKeyboardOptionsSection() => AppletSection("Cursor", Compose(
        RegistryChoice("Cursor blink rate (milliseconds between blinks)", @"Control Panel\Desktop", "CursorBlinkRate",
            [("No blinking", -1), ("200", 200), ("400", 400), ("530 (default)", 530), ("700", 700), ("900", 900), ("1200", 1200)], 530, "WindowMetrics")));

    // ---- Internet Options ----

    FrameworkElement BuildInternetOptionsExtras()
    {
        var page = new StackPanel();
        var general = new StackPanel();
        var home = ReadRegistryString(Registry.CurrentUser, @"Software\Microsoft\Internet Explorer\Main", "Start Page") ?? "";
        var homeBox = new TextBox { Text = home, MinWidth = 320, MaxWidth = 520, MinHeight = 34, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 5, 8, 5) };
        general.Children.Add(Labelled("Home page", homeBox));
        general.Children.Add(Capsule("", "Save home page", () =>
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Internet Explorer\Main");
                key.SetValue("Start Page", homeBox.Text.Trim());
                Notify("Home page saved.");
            }
            catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { Notify("Windows could not save the home page."); }
        }));
        page.Children.Add(AppletSection("General", general));

        var security = new StackPanel();
        const string zonesKey = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings\Zones";
        (string Name, int Zone)[] zones = [("Internet", 3), ("Local intranet", 1), ("Trusted sites", 2), ("Restricted sites", 4)];
        (string Label, int Value)[] levels = [("Low", 0x10000), ("Medium-low", 0x10500), ("Medium", 0x11000), ("Medium-high", 0x11500), ("High", 0x12000)];
        foreach (var (name, zone) in zones)
            security.Children.Add(RegistryChoice(name + " zone security level", zonesKey + "\\" + zone, "CurrentLevel", levels, zone == 4 ? 0x12000 : zone == 3 ? 0x11000 : zone == 1 ? 0x10500 : 0x10000));
        page.Children.Add(AppletSection("Security", security));

        var advanced = new StackPanel();
        const string settingsKey = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
        foreach (var (label, bit) in new[] { ("Use TLS 1.0", 0x80), ("Use TLS 1.1", 0x200), ("Use TLS 1.2", 0x800), ("Use TLS 1.3", 0x2000) })
            advanced.Children.Add(InstantToggle(label, () => (ReadRegistryNumber(Registry.CurrentUser, settingsKey, "SecureProtocols") ?? 0xA80) is int flags ? (flags & bit) != 0 : null, on =>
            {
                var flags = ReadRegistryNumber(Registry.CurrentUser, settingsKey, "SecureProtocols") ?? 0xA80;
                return WriteRegistryNumber(settingsKey, "SecureProtocols", on ? flags | bit : flags & ~bit);
            }));
        advanced.Children.Add(RegistryToggle("Warn about certificate address mismatch", settingsKey, "WarnonBadCertRecving", defaultOn: true));
        advanced.Children.Add(RegistryToggle("Check for server certificate revocation", settingsKey, "CertificateRevocation", defaultOn: true));
        page.Children.Add(AppletSection("Advanced", advanced));

        var history = new StackPanel();
        var checks = new List<(CheckBox Box, int Flag)>();
        foreach (var (label, flag) in new[] { ("Temporary Internet files", 8), ("Cookies and website data", 2), ("History", 1), ("Form data", 16), ("Passwords", 32) })
        {
            var box = new CheckBox { Content = label, IsChecked = flag is 8 or 2 or 1, Margin = new Thickness(0, 0, 0, 6) };
            checks.Add((box, flag));
            history.Children.Add(box);
        }
        var delete = Capsule("", "Delete selected browsing data", () =>
        {
            var mask = checks.Where(item => item.Box.IsChecked == true).Sum(item => item.Flag);
            if (mask == 0) { Notify("Choose what to delete."); return; }
            try { Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "rundll32.exe"), "InetCpl.cpl,ClearMyTracksByProcess " + mask) { UseShellExecute = false, CreateNoWindow = true })?.Dispose(); Notify("Deleting browsing data…"); }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException) { Notify("Windows could not delete the browsing data."); }
        });
        delete.HorizontalAlignment = HorizontalAlignment.Left;
        history.Children.Add(delete);
        page.Children.Add(AppletSection("Delete browsing history", history));
        return page;
    }
}
