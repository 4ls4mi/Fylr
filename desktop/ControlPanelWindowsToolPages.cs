using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Fylr;

// Control Panel items that Windows builds out of tools, lists and accounts, drawn in Fylr's interface.
sealed partial class FylrWindow
{
    FrameworkElement? BuildWindowsToolApplet(string canonical) => canonical.ToUpperInvariant() switch
    {
        "MICROSOFT.ADMINISTRATIVETOOLS" => BuildAdministrativeToolsApplet(),
        "MICROSOFT.CREDENTIALMANAGER" => BuildCredentialManagerApplet(),
        "MICROSOFT.TROUBLESHOOTING" => BuildTroubleshootingApplet(),
        "MICROSOFT.RECOVERY" => BuildRecoveryApplet(),
        "MICROSOFT.USERACCOUNTS" => BuildUserAccountsApplet(),
        _ => BuildSystemToolApplet(canonical)
    };

    // A card that starts a Windows tool.
    FrameworkElement ToolCard(string glyph, string title, string description, Action launch)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Text(title, 13.5, Ink, FontWeights.SemiBold));
        var detail = Text(description, 11.5, Muted);
        detail.TextWrapping = TextWrapping.Wrap;
        detail.Margin = new Thickness(0, 2, 0, 0);
        if (description.Length > 0) text.Children.Add(detail);
        var row = new DockPanel { Margin = new Thickness(4, 5, 4, 5) };
        var icon = NavigationArtwork.ThemeCommand(glyph, 24, null);
        icon.Margin = new Thickness(0, 0, 13, 0);
        Put(row, icon);
        Put(row, text);
        var button = ButtonFor(row, launch, title);
        ApplyArtworkAccent(button, icon);
        button.SetResourceReference(Control.BackgroundProperty, "FylrChromeSurface");
        button.SetResourceReference(Control.BorderBrushProperty, "FylrPanelEdge");
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Margin = new Thickness(0, 0, 8, 8);
        button.MaxWidth = 330;
        button.MinHeight = 42;
        button.HorizontalAlignment = HorizontalAlignment.Left;
        return button;
    }

    void StartWindowsTool(string file, string arguments = "")
    {
        try
        {
            var path = Path.IsPathRooted(file) ? file : Path.Combine(Environment.SystemDirectory, file);
            Process.Start(new ProcessStartInfo(path, arguments) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            Notify("Windows could not start " + Path.GetFileNameWithoutExtension(file) + ".");
        }
    }

    // ---- Windows Tools (Administrative Tools) ----

    FrameworkElement BuildAdministrativeToolsApplet()
    {
        var wrap = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        string[] folders =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "Administrative Tools"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "Windows Tools"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Administrative Tools")
        ];
        var tools = new SortedDictionary<string, string>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var folder in folders.Where(Directory.Exists))
            foreach (var shortcut in Directory.EnumerateFiles(folder, "*.lnk"))
                tools.TryAdd(Path.GetFileNameWithoutExtension(shortcut), shortcut);
        foreach (var (name, shortcut) in tools)
            wrap.Children.Add(ToolCard("\uE770", name, "", () => StartWindowsTool(shortcut)));
        if (tools.Count == 0) wrap.Children.Add(Text("Windows did not list any administrative tools for this account.", 13, Muted));
        return AppletSection("Windows Tools", wrap);
    }

    // ---- Recovery ----

    FrameworkElement BuildRecoveryApplet()
    {
        var wrap = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        wrap.Children.Add(ToolCard("\uE777", "Open System Restore", "Undo recent system changes by restoring a restore point.", () => StartWindowsTool("rstrui.exe")));
        wrap.Children.Add(ToolCard("\uE713", "Configure System Restore", "Turn protection on or off for each drive and set how much space restore points can use.", () => StartWindowsTool("SystemPropertiesProtection.exe")));
        wrap.Children.Add(ToolCard("\uE88E", "Create a recovery drive", "Make a USB drive that can start the PC and reinstall or repair Windows.", () => StartWindowsTool("RecoveryDrive.exe")));
        wrap.Children.Add(ToolCard("\uE7EF", "Advanced startup and reset", "Restart into recovery options, or reset this PC.", () => StartWindowsTool("ms-settings:recovery")));
        return AppletSection("Advanced recovery tools", wrap);
    }

    // ---- Troubleshooting ----

    FrameworkElement BuildTroubleshootingApplet()
    {
        var wrap = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        (string Glyph, string Title, string Description, string Id)[] packs =
        [
            ("\uE968", "Network Adapter", "Find and fix problems with wireless and other network adapters.", "NetworkDiagnosticsNetworkAdapter"),
            ("\uE774", "Internet Connections", "Find and fix problems with connecting to the Internet or websites.", "NetworkDiagnosticsWeb"),
            ("\uE749", "Printer", "Find and fix problems with printing.", "PrinterDiagnostic"),
            ("\uE767", "Playing Audio", "Find and fix problems with playing sound.", "AudioPlaybackDiagnostic"),
            ("\uE720", "Recording Audio", "Find and fix problems with recording sound.", "AudioRecordingDiagnostic"),
            ("\uE895", "Windows Update", "Resolve problems that prevent you from updating Windows.", "WindowsUpdateDiagnostic"),
            ("\uE721", "Search and Indexing", "Find and fix problems with Windows Search.", "SearchDiagnostic"),
            ("\uE702", "Bluetooth", "Find and fix problems with Bluetooth devices.", "BluetoothDiagnostic"),
            ("\uE83F", "Power", "Find and fix problems with your computer's power settings.", "PowerDiagnostic"),
            ("\uE7B8", "Program Compatibility", "Find and fix problems with running older programs on this version of Windows.", "PCWDiagnostic"),
            ("\uE772", "Hardware and Devices", "Find and fix problems with devices and hardware.", "DeviceDiagnostic"),
            ("\uE713", "System Maintenance", "Clean up unused files and shortcuts and perform maintenance tasks.", "MaintenanceDiagnostic")
        ];
        foreach (var pack in packs)
            wrap.Children.Add(ToolCard(pack.Glyph, pack.Title, pack.Description, () =>
            {
                var tool = Path.Combine(Environment.SystemDirectory, "msdt.exe");
                try
                {
                    if (!File.Exists(tool)) throw new FileNotFoundException();
                    Process.Start(new ProcessStartInfo(tool, "/id " + pack.Id) { UseShellExecute = true })?.Dispose();
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException or FileNotFoundException)
                {
                    StartWindowsTool("ms-settings:troubleshoot");
                    Notify("This Windows version opens troubleshooters from Settings.");
                }
            }));
        wrap.Children.Add(ToolCard("\uE8F2", "More troubleshooters", "The full list of troubleshooters for this version of Windows.", () => StartWindowsTool("ms-settings:troubleshoot")));
        return AppletSection("Fix a problem", wrap);
    }

    // ---- Credential Manager ----

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NativeCredential
    {
        public uint Flags, Type;
        public string TargetName, Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist, AttributeCount;
        public IntPtr Attributes;
        public string TargetAlias, UserName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredEnumerateW(string? filter, uint flags, out uint count, out IntPtr credentials);
    [DllImport("advapi32.dll")] static extern void CredFree(IntPtr buffer);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredDeleteW(string target, uint type, uint flags);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredWriteW(ref NativeCredential credential, uint flags);

    sealed record StoredCredential(string Target, string User, uint Type, DateTime Written);

    static List<StoredCredential> ReadCredentials()
    {
        var found = new List<StoredCredential>();
        if (!CredEnumerateW(null, 0, out var count, out var buffer)) return found;
        try
        {
            for (var index = 0; index < count; index++)
            {
                var pointer = Marshal.ReadIntPtr(buffer, index * IntPtr.Size);
                var credential = Marshal.PtrToStructure<NativeCredential>(pointer);
                var ticks = ((long)credential.LastWritten.dwHighDateTime << 32) | (uint)credential.LastWritten.dwLowDateTime;
                found.Add(new StoredCredential(credential.TargetName ?? "", credential.UserName ?? "", credential.Type,
                    ticks > 0 ? DateTime.FromFileTime(ticks) : DateTime.MinValue));
            }
        }
        finally { CredFree(buffer); }
        return found.OrderBy(item => item.Target, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    FrameworkElement BuildCredentialManagerApplet()
    {
        var page = new StackPanel();
        var lists = new StackPanel();
        void Reload()
        {
            lists.Children.Clear();
            List<StoredCredential> all;
            try { all = ReadCredentials(); }
            catch (Exception error) when (error is Win32Exception or MarshalDirectiveException or AccessViolationException) { all = []; }
            void AddGroup(string title, IEnumerable<StoredCredential> items)
            {
                var group = new StackPanel();
                var count = 0;
                foreach (var item in items)
                {
                    count++;
                    var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                    var remove = Capsule("\uE74D", "Remove", () =>
                    {
                        if (!ConfirmWindowsChange("Microsoft.CredentialManager", "Remove credential", item.Target,
                            "Windows will forget this saved sign-in. You will be asked for it again next time.", "Remove", requiresElevation: false)) return;
                        if (CredDeleteW(item.Target, item.Type, 0)) Notify("Credential removed.");
                        else Notify("Windows could not remove that credential.");
                        Reload();
                    });
                    remove.Margin = new Thickness(10, 0, 0, 0);
                    Put(row, remove, Dock.Right);
                    var text = new StackPanel();
                    text.Children.Add(Text(item.Target, 13, Ink, FontWeights.SemiBold));
                    text.Children.Add(Text((item.User.Length > 0 ? item.User : "No user name") +
                        (item.Written > DateTime.MinValue ? "  ·  modified " + item.Written.ToString("g") : ""), 11.5, Muted));
                    Put(row, text);
                    group.Children.Add(row);
                }
                if (count == 0) group.Children.Add(Text("Nothing saved here.", 12.5, Muted));
                lists.Children.Add(AppletSection(title, group));
            }
            AddGroup("Windows Credentials", all.Where(item => item.Type is 2 or 3 or 4));
            AddGroup("Generic Credentials", all.Where(item => item.Type == 1));
        }

        var form = new StackPanel();
        var target = new TextBox { MinHeight = 34, Padding = new Thickness(8, 5, 8, 5), MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 300 };
        var user = new TextBox { MinHeight = 34, Padding = new Thickness(8, 5, 8, 5), MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 300 };
        var password = new PasswordBox { MinHeight = 34, Padding = new Thickness(8, 5, 8, 5), MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 300 };
        foreach (var field in new Control[] { target, user, password })
        {
            field.SetResourceReference(Control.BackgroundProperty, "FylrFieldFill");
            field.SetResourceReference(Control.BorderBrushProperty, "FylrFieldEdge");
            field.SetResourceReference(Control.ForegroundProperty, "FylrThemeText");
        }
        AutomationProperties.SetName(target, "Internet or network address");
        AutomationProperties.SetName(user, "User name");
        AutomationProperties.SetName(password, "Password");
        void Labelled(string label, Control field)
        {
            var caption = Text(label, 12, Muted);
            caption.Margin = new Thickness(0, 6, 0, 3);
            form.Children.Add(caption);
            form.Children.Add(field);
        }
        Labelled("Internet or network address", target);
        Labelled("User name", user);
        Labelled("Password", password);
        var add = Capsule("\uE710", "Add a generic credential", () =>
        {
            if (string.IsNullOrWhiteSpace(target.Text) || string.IsNullOrWhiteSpace(user.Text)) { Notify("Enter an address and a user name."); return; }
            var bytes = Encoding.Unicode.GetBytes(password.Password);
            var blob = Marshal.AllocHGlobal(Math.Max(1, bytes.Length));
            try
            {
                Marshal.Copy(bytes, 0, blob, bytes.Length);
                var credential = new NativeCredential
                {
                    Type = 1, TargetName = target.Text.Trim(), UserName = user.Text.Trim(), Persist = 2,
                    CredentialBlobSize = (uint)bytes.Length, CredentialBlob = blob
                };
                Notify(CredWriteW(ref credential, 0) ? "Credential saved." : "Windows could not save that credential.");
            }
            finally
            {
                Marshal.FreeHGlobal(blob);
                Array.Clear(bytes);
            }
            target.Text = user.Text = "";
            password.Clear();
            Reload();
        });
        add.Margin = new Thickness(0, 12, 0, 0);
        add.HorizontalAlignment = HorizontalAlignment.Left;
        form.Children.Add(add);
        Reload();
        page.Children.Add(lists);
        page.Children.Add(AppletSection("Add a generic credential", form));
        return page;
    }

    // ---- User Accounts ----

    sealed record LocalAccount(string Name, bool Enabled, bool Administrator, bool Current, string Description);

    static async Task<List<LocalAccount>> ReadLocalAccounts()
    {
        const string script = "$ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue'; $admins=@(Get-LocalGroupMember -SID S-1-5-32-544 | ForEach-Object { $_.Name.Split('\\')[-1] }); " +
            "Get-LocalUser | ForEach-Object { [pscustomobject]@{ Name=$_.Name; Enabled=[bool]$_.Enabled; Admin=($admins -contains $_.Name); Description=[string]$_.Description } } | ConvertTo-Json -Compress";
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell\\v1.0\\powershell.exe"))
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8
        };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("Windows did not start the account query.");
        var text = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        var accounts = new List<LocalAccount>();
        if (string.IsNullOrWhiteSpace(text)) return accounts;
        using var document = JsonDocument.Parse(text);
        var elements = document.RootElement.ValueKind == JsonValueKind.Array ? document.RootElement.EnumerateArray().ToArray() : [document.RootElement];
        foreach (var element in elements)
        {
            var name = element.GetProperty("Name").GetString() ?? "";
            accounts.Add(new LocalAccount(name, element.GetProperty("Enabled").GetBoolean(), element.GetProperty("Admin").GetBoolean(),
                string.Equals(name, Environment.UserName, StringComparison.OrdinalIgnoreCase), element.GetProperty("Description").GetString() ?? ""));
        }
        return accounts;
    }

    static string PowerShellQuote(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    FrameworkElement BuildUserAccountsApplet()
    {
        var page = new StackPanel();
        var yours = new StackPanel();
        var others = new StackPanel();
        var status = Text("Reading accounts…", 12.5, Muted);
        page.Children.Add(AppletSection("Your account", yours));
        page.Children.Add(AppletSection("Accounts on this PC", others));
        page.Children.Add(status);
        var revision = 0;

        async void Run(string operation, string subject, string explanation, string script)
        {
            if (!ConfirmWindowsChange("Microsoft.UserAccounts", operation, subject, explanation, operation.Split(' ')[0])) return;
            try
            {
                var exit = await RunNetworkPowerShell(script);
                Notify(exit == 0 ? operation + " finished." : $"Windows could not finish: {operation.ToLowerInvariant()} (code {exit}).");
            }
            catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error)) { Notify(ManagementOperationFailure(error)); }
            await Load();
        }

        async Task Load()
        {
            var request = ++revision;
            List<LocalAccount> accounts;
            try { accounts = await ReadLocalAccounts(); }
            catch (Exception error) when (error is IOException or Win32Exception or JsonException or InvalidOperationException or KeyNotFoundException)
            {
                if (request == revision) status.Text = "Windows could not list the accounts on this PC.";
                return;
            }
            if (request != revision || !page.IsLoaded) return;
            status.Text = accounts.Count == 0 ? "Windows did not list any local accounts. Microsoft accounts and work accounts are managed in Windows Settings." : "";
            yours.Children.Clear();
            others.Children.Clear();
            var me = accounts.FirstOrDefault(item => item.Current);
            yours.Children.Add(AppletFacts(
                ("Name", Environment.UserName),
                ("Account type", me == null ? "Not a local account (Microsoft or work account)" : me.Administrator ? "Administrator" : "Standard user"),
                ("Computer", Environment.MachineName)));
            foreach (var account in accounts)
            {
                var row = new DockPanel { Margin = new Thickness(0, 5, 0, 5) };
                var actions = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
                Button Action(string glyph, string label, Action click) { var b = Capsule(glyph, label, click); b.Margin = new Thickness(6, 2, 0, 2); return b; }
                var name = PowerShellQuote(account.Name);
                actions.Children.Add(Action("\uE8D4", account.Administrator ? "Make standard" : "Make administrator", () =>
                    Run(account.Administrator ? "Make standard user" : "Make administrator", account.Name,
                        account.Administrator ? "This account will no longer be able to change system settings." : "This account will be able to change system settings and install software.",
                        account.Administrator ? $"Remove-LocalGroupMember -SID S-1-5-32-544 -Member {name}; Add-LocalGroupMember -SID S-1-5-32-545 -Member {name} -ErrorAction SilentlyContinue"
                            : $"Add-LocalGroupMember -SID S-1-5-32-544 -Member {name}")));
                if (!account.Current)
                {
                    actions.Children.Add(Action(account.Enabled ? "\uE72E" : "\uE785", account.Enabled ? "Disable" : "Enable", () =>
                        Run(account.Enabled ? "Disable account" : "Enable account", account.Name,
                            account.Enabled ? "This person will not be able to sign in." : "This person will be able to sign in again.",
                            (account.Enabled ? "Disable-LocalUser -Name " : "Enable-LocalUser -Name ") + name)));
                    actions.Children.Add(Action("\uE74D", "Delete", () =>
                        Run("Delete account", account.Name, "The account is removed. Its files in C:\\Users stay on the disk.", "Remove-LocalUser -Name " + name)));
                }
                actions.Children.Add(Action("\uE8AC", "Rename", () =>
                {
                    var next = Prompt("Rename account", "Enter a new account name", account.Name)?.Trim();
                    if (string.IsNullOrWhiteSpace(next) || next == account.Name) return;
                    Run("Rename account", account.Name, "Sign-in name changes to “" + next + "”. The profile folder keeps its old name.",
                        $"Rename-LocalUser -Name {name} -NewName {PowerShellQuote(next)}");
                }));
                Put(row, actions, Dock.Right);
                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(Text(account.Name + (account.Current ? "  (you)" : ""), 13.5, Ink, FontWeights.SemiBold));
                text.Children.Add(Text((account.Administrator ? "Administrator" : "Standard user") + (account.Enabled ? "" : "  ·  Disabled") +
                    (account.Description.Length > 0 ? "  ·  " + account.Description : ""), 11.5, Muted));
                Put(row, text);
                others.Children.Add(row);
            }
            var create = Capsule("\uE710", "Add a new local account", () =>
            {
                var next = Prompt("New account", "Enter a name for the new local account", "", "Create")?.Trim();
                if (string.IsNullOrWhiteSpace(next)) return;
                Run("Create account", next, "A standard local account without a password is added. Set a password in Windows afterwards.",
                    $"New-LocalUser -Name {PowerShellQuote(next)} -NoPassword | Out-Null; Add-LocalGroupMember -SID S-1-5-32-545 -Member {PowerShellQuote(next)}");
            });
            create.Margin = new Thickness(0, 10, 0, 0);
            create.HorizontalAlignment = HorizontalAlignment.Left;
            others.Children.Add(create);
        }

        page.Loaded += (_, _) => _ = Load();
        page.Unloaded += (_, _) => revision++;
        return page;
    }
}
