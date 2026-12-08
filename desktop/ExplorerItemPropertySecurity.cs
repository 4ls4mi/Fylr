using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    sealed record PropertyPermissionRow(int Index, string Account, string Description, ItemPermissions.Entry? Entry, bool Inherited)
    {
        public override string ToString() => Account + "   ·   " + Description;
    }

    sealed record FilePermissionView(ItemPermissions.State State, string Owner, bool Protected, List<PropertyPermissionRow> Entries,
        bool HasAcl);

    sealed record PermissionInput(string Account, AceQualifier Type, AceFlags Flags, int Mask, SecurityIdentifier? ExistingAccount)
    {
        internal ItemPermissions.Entry Resolve() => new(ExistingAccount ?? ItemPermissions.ResolveAccount(Account), Type, Flags, Mask);
    }

    static readonly (int Mask, string Name)[] FilePermissionRights =
    [
        (0x1, "List folder / read data"), (0x2, "Create files / write data"), (0x4, "Create folders / append data"),
        (0x8, "Read extended attributes"), (0x10, "Write extended attributes"), (0x20, "Traverse folder / execute file"),
        (0x40, "Delete subfolders and files"), (0x80, "Read attributes"), (0x100, "Write attributes"),
        (0x10000, "Delete"), (0x20000, "Read permissions"), (0x40000, "Change permissions"),
        (0x80000, "Take ownership"), (0x100000, "Synchronize")
    ];

    static readonly (AceFlags Flags, string Name)[] PermissionScopes =
    [
        (AceFlags.None, "This folder only"),
        (AceFlags.ContainerInherit | AceFlags.ObjectInherit, "This folder, subfolders, and files"),
        (AceFlags.ContainerInherit, "This folder and subfolders"),
        (AceFlags.ObjectInherit, "This folder and files"),
        (AceFlags.ContainerInherit | AceFlags.ObjectInherit | AceFlags.InheritOnly, "Subfolders and files only"),
        (AceFlags.ContainerInherit | AceFlags.InheritOnly, "Subfolders only"),
        (AceFlags.ObjectInherit | AceFlags.InheritOnly, "Files only")
    ];

    const AceFlags PermissionScopeFlags = AceFlags.ContainerInherit | AceFlags.ObjectInherit | AceFlags.InheritOnly;

    void BuildItemSecurityPage(ItemPropertyDetails item, TabControl tabs, TabItem tab, StackPanel page, Window dialog,
        CancellationToken token)
    {
        var identity = ItemPropertiesCard(page, "Owner and inheritance");
        var ownerField = ItemPropertiesNote(identity, "Select Security to read access rules.");
        var inheritanceField = ItemPropertiesNote(identity, "");
        var ownerActions = new WrapPanel();
        identity.Children.Add(ownerActions);

        var permissions = ItemPropertiesCard(page, "Permission entries");
        var list = ItemPropertiesList("Permission entries");
        permissions.Children.Add(list);
        var selectedDetail = ItemPropertiesNote(permissions, "");
        var actions = new WrapPanel();
        permissions.Children.Add(actions);
        var status = ItemPropertiesNote(permissions, "");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);

        var refresh = ItemPropertiesButton(ownerActions, "\uE72C", "Refresh permissions");
        var changeOwner = ItemPropertiesButton(ownerActions, "\uE77B", "Change owner");
        var changeInheritance = ItemPropertiesButton(ownerActions, "\uE8D4", "Change inheritance");
        var add = ItemPropertiesButton(actions, "\uE710", "Add permission");
        var edit = ItemPropertiesButton(actions, "\uE70F", "Edit permission");
        var remove = ItemPropertiesButton(actions, "\uE74D", "Remove permission");
        var effective = ItemPropertiesCard(page, "Effective access");
        ItemPropertiesNote(effective, "Checks the file permissions for the account running Fylr. Share permissions and system policies can also affect access.");
        var checkAccess = ItemPropertiesButton(effective, "\uE72E", "Check my access");
        checkAccess.HorizontalAlignment = HorizontalAlignment.Left;
        var accessResult = ItemPropertiesNote(effective, "");
        AutomationProperties.SetLiveSetting(accessResult, AutomationLiveSetting.Polite);
        FilePermissionView? current = null;
        var started = false;
        var busy = false;
        var checkingAccess = false;
        var securityRevision = 0;
        refresh.Click += (_, _) => Load();
        changeOwner.Click += (_, _) => ChangeOwner();
        changeInheritance.Click += (_, _) => ChangeInheritance();
        add.Click += (_, _) => Edit(false);
        edit.Click += (_, _) => Edit(true);
        remove.Click += (_, _) => Remove();
        checkAccess.Click += (_, _) => CheckAccess();
        list.SelectionChanged += (_, _) => Sync();
        tabs.SelectionChanged += (_, args) =>
        {
            if (args.OriginalSource == tabs && tabs.SelectedItem == tab && !started) Load();
        };
        Sync();

        void Load(Action<ItemPermissions.State>? change = null)
        {
            if (busy || token.IsCancellationRequested) return;
            var previous = current?.State;
            var applied = false;
            started = busy = true;
            securityRevision++;
            accessResult.Text = "";
            status.Text = change == null ? "Reading permissions…" : "Applying permissions…";
            Sync();
            RunItemPropertyWork(dialog, token, () =>
            {
                if (change != null && previous != null)
                {
                    change(previous);
                    applied = true;
                }
                var snapshot = ItemPermissions.ReadFile(item.Path);
                var descriptor = snapshot.Security;
                return new FilePermissionView(snapshot, ItemPermissions.AccountName(descriptor.Owner),
                    descriptor.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclProtected), ReadPropertyPermissionRows(descriptor),
                    descriptor.DiscretionaryAcl != null);
            }, result =>
            {
                current = result;
                ownerField.Text = $"Owner: {result.Owner}";
                inheritanceField.Text = result.Protected ? "Inheritance: Disabled" : "Inheritance: Enabled";
                list.ItemsSource = result.Entries;
                status.Text = result.HasAcl ? applied ? "Permissions updated." : "" :
                    "Windows did not give this item a permission list.";
                busy = false;
                Sync();
            }, error =>
            {
                if (applied) current = null;
                busy = false;
                status.Text = (applied ? "Updated permissions. Fylr could not reload them. " : "") + ItemPermissionMessage(error);
                Sync();
            });
        }

        void Sync()
        {
            refresh.IsEnabled = !busy;
            changeOwner.IsEnabled = !busy && current != null;
            checkAccess.IsEnabled = !busy && !checkingAccess && current != null;
            var canEdit = !busy && current?.HasAcl == true;
            changeInheritance.IsEnabled = add.IsEnabled = canEdit;
            var row = list.SelectedItem as PropertyPermissionRow;
            edit.IsEnabled = remove.IsEnabled = canEdit && row is { Entry: not null, Inherited: false };
            selectedDetail.Text = row == null ? "" : row.Account + "\n" + row.Description;
        }

        void CheckAccess()
        {
            if (busy || checkingAccess || current == null) return;
            var revision = securityRevision;
            checkingAccess = true;
            accessResult.Text = "Checking access…";
            Sync();
            RunItemPropertyWork(dialog, token, () => ItemPermissions.EffectiveFileAccess(item.Path), mask =>
            {
                var rights = FilePermissionRights.Where(right => (item.Folder || right.Mask != 0x40) && (mask & right.Mask) != 0);
                var granted = string.Join("\n", rights.Select(right => "✓  " + right.Name));
                Complete(granted.Length == 0 ? "Windows granted no standard file rights to this account." : granted);
            }, error => Complete(ItemPermissionMessage(error)));

            void Complete(string result)
            {
                checkingAccess = false;
                if (revision == securityRevision) accessResult.Text = result;
                Sync();
            }
        }

        void ChangeOwner()
        {
            if (current == null) return;
            var body = new StackPanel();
            ItemPropertiesNote(body, "Enter the user or group that should own this item.");
            var owner = ItemPropertiesField(body, "Owner account or SID", current.Owner);
            if (ShowItemPropertyEditor(dialog, "Change owner", body, "Change owner", "\uE77B",
                () => !string.IsNullOrWhiteSpace(owner.Text), owner))
            {
                var account = owner.Text;
                Load(state => ItemPermissions.SetFileOwner(item.Path, state, ItemPermissions.ResolveAccount(account)));
            }
        }

        void ChangeInheritance()
        {
            if (current == null) return;
            var body = new StackPanel();
            if (current.Protected)
            {
                ItemPropertiesNote(body, "Allow inheritable permissions from the parent folder to apply to this item.");
                if (ShowItemPropertyEditor(dialog, "Enable inheritance", body, "Enable inheritance", "\uE8D4"))
                    ApplyInheritance(ItemPermissions.Inheritance.Enable);
                return;
            }
            ItemPropertiesNote(body, "Choose what happens to permissions inherited from the parent folder.");
            var keep = new RadioButton { Content = "Convert inherited permissions to explicit permissions", IsChecked = true };
            body.Children.Add(keep);
            body.Children.Add(new RadioButton { Content = "Remove inherited permissions", Margin = new Thickness(0, 7, 0, 0) });
            if (ShowItemPropertyEditor(dialog, "Disable inheritance", body, "Disable inheritance", "\uE8D4"))
                ApplyInheritance(keep.IsChecked == true ? ItemPermissions.Inheritance.KeepInheritedAsExplicit :
                    ItemPermissions.Inheritance.RemoveInherited);
        }

        void ApplyInheritance(ItemPermissions.Inheritance value) => Load(state =>
            ItemPermissions.UpdateFileAcl(item.Path, state, descriptor => ItemPermissions.ChangeInheritance(descriptor, value), value));

        void Edit(bool existing)
        {
            var row = existing ? list.SelectedItem as PropertyPermissionRow : null;
            if (existing && row is not { Entry: not null, Inherited: false }) return;
            if (EditItemPermission(dialog, row, item.Folder, sharing: false) is not { } input) return;
            Load(state => ItemPermissions.UpdateFileAcl(item.Path, state,
                descriptor => ItemPermissions.EditAcl(descriptor, row?.Index, input.Resolve())));
        }

        void Remove()
        {
            if (list.SelectedItem is not PropertyPermissionRow { Entry: not null, Inherited: false } row) return;
            var body = new StackPanel();
            ItemPropertiesNote(body, $"Remove this permission entry for {row.Account}?");
            if (ShowItemPropertyEditor(dialog, "Remove permission", body, "Remove permission", "\uE74D", destructive: true))
                Load(state => ItemPermissions.UpdateFileAcl(item.Path, state,
                    descriptor => ItemPermissions.EditAcl(descriptor, row.Index, null)));
        }
    }

    static List<PropertyPermissionRow> ReadPropertyPermissionRows(RawSecurityDescriptor descriptor)
    {
        var rows = new List<PropertyPermissionRow>();
        if (descriptor.DiscretionaryAcl is not { } acl) return rows;
        var accountNames = new Dictionary<SecurityIdentifier, string>();
        for (var index = 0; index < acl.Count; index++)
        {
            var ace = acl[index];
            var entry = ItemPermissions.ReadEntry(ace);
            var account = "Advanced entry";
            if (ace is KnownAce known && !accountNames.TryGetValue(known.SecurityIdentifier, out account!))
                account = accountNames[known.SecurityIdentifier] = ItemPermissions.AccountName(known.SecurityIdentifier);
            var description = entry == null ? ace.AceType.ToString() :
                $"{(entry.Type == AceQualifier.AccessAllowed ? "Allow" : "Deny")} · {DescribePermissionMask(entry.Mask)}";
            if (entry is { } rule && (rule.Flags & PermissionScopeFlags) is not AceFlags.None)
            {
                var scope = PermissionScopes.FirstOrDefault(option => option.Flags == (rule.Flags & PermissionScopeFlags)).Name;
                if (scope != null) description += " · " + scope;
            }
            if (ace.IsInherited) description += " · Inherited";
            rows.Add(new(index, account, description, entry, ace.IsInherited));
        }
        return rows;
    }

    static string DescribePermissionMask(int access) => access switch
    {
        ItemPermissions.FullControl => "Full control",
        ItemPermissions.Modify or (ItemPermissions.Modify & ~0x100000) => "Modify",
        ItemPermissions.ReadExecute or (ItemPermissions.ReadExecute & ~0x100000) => "Read & execute",
        ItemPermissions.Write or (ItemPermissions.Write & ~0x100000) => "Write",
        ItemPermissions.Read or (ItemPermissions.Read & ~0x100000) => "Read",
        _ => $"Special permissions ({access:X8})"
    };

    PermissionInput? EditItemPermission(Window dialog, PropertyPermissionRow? row, bool folder, bool sharing)
    {
        var original = row?.Entry;
        var body = new StackPanel();
        var account = ItemPropertiesField(body, "User or group name or SID", row?.Account ?? "");
        var type = ItemPropertiesChoice(body, "Type", ["Allow", "Deny"], original?.Type == AceQualifier.AccessDenied ? 1 : 0);
        var originalFlags = original?.Flags ?? (folder ? AceFlags.ContainerInherit | AceFlags.ObjectInherit : AceFlags.None);
        var scopeIndex = Array.FindIndex(PermissionScopes, entry => entry.Flags == (originalFlags & PermissionScopeFlags));
        var scopeOptions = PermissionScopes.Select(option => option.Name);
        if (scopeIndex < 0)
        {
            scopeIndex = PermissionScopes.Length;
            scopeOptions = scopeOptions.Append("Existing inheritance flags");
        }
        var scope = folder ? ItemPropertiesChoice(body, "Applies to", scopeOptions, scopeIndex) : null;
        var immediate = new CheckBox { Content = "Apply only to immediate children", IsChecked = (originalFlags & AceFlags.NoPropagateInherit) != 0 };
        if (scope != null) body.Children.Add(immediate);
        var presetLabels = sharing ? new[] { "Read", "Change", "Full control", "Custom rights" } :
            ["Read", "Read & execute", "Write", "Modify", "Full control", "Custom rights"];
        var masks = sharing ? new[] { ItemPermissions.ReadExecute, ItemPermissions.Modify, ItemPermissions.FullControl } :
            [ItemPermissions.Read, ItemPermissions.ReadExecute, ItemPermissions.Write, ItemPermissions.Modify, ItemPermissions.FullControl];
        var mask = original?.Mask ?? masks[0];
        var presetIndex = Array.FindIndex(masks, value => value == mask || !sharing &&
            original?.Type == AceQualifier.AccessDenied && value != ItemPermissions.FullControl && (value & ~0x100000) == mask);
        var preset = ItemPropertiesChoice(body, "Permissions", presetLabels, presetIndex < 0 ? masks.Length : presetIndex);
        var customPanel = new WrapPanel { Margin = new Thickness(0, 3, 0, 0) };
        var choices = FilePermissionRights.Select(right =>
        {
            var option = new CheckBox { Content = right.Name, Margin = new Thickness(0, 4, 12, 0), IsChecked = (mask & right.Mask) != 0 };
            customPanel.Children.Add(option);
            return (right.Mask, Option: option);
        }).ToArray();
        body.Children.Add(customPanel);
        var customMask = ItemPropertiesField(body, "Additional rights (hexadecimal)", (mask & ~FilePermissionRights.Aggregate(0,
            (total, right) => total | right.Mask)).ToString("X8", CultureInfo.InvariantCulture));
        var customInput = (FrameworkElement)customMask.Parent;
        var validation = ItemPropertiesNote(body, "");
        preset.SelectionChanged += (_, _) => ShowCustom();
        if (scope != null) scope.SelectionChanged += (_, _) => immediate.IsEnabled = scope.SelectedIndex > 0;
        immediate.IsEnabled = scope?.SelectedIndex > 0;
        ShowCustom();
        var finalMask = 0;
        if (!ShowItemPropertyEditor(dialog, row == null ? "Add permission" : "Edit permission", body, "Save permission", "\uE73E",
            () =>
            {
                if (string.IsNullOrWhiteSpace(account.Text))
                {
                    validation.Text = "Enter a user or group name or SID.";
                    return false;
                }
                if (preset.SelectedIndex < masks.Length)
                {
                    finalMask = masks[preset.SelectedIndex];
                    if (!sharing && type.SelectedIndex == 1 && finalMask != ItemPermissions.FullControl)
                        finalMask &= ~0x100000;
                }
                else
                {
                    if (!int.TryParse(customMask.Text.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out finalMask))
                    {
                        validation.Text = "Use hexadecimal digits for the additional rights.";
                        return false;
                    }
                    foreach (var choice in choices) if (choice.Option.IsChecked == true) finalMask |= choice.Mask;
                }
                if (finalMask != 0) return true;
                validation.Text = "Choose one or more access rights.";
                return false;
            }, account)) return null;
        var flags = originalFlags & ~AceFlags.Inherited;
        if (scope != null && scope.SelectedIndex < PermissionScopes.Length)
        {
            flags &= ~(PermissionScopeFlags | AceFlags.NoPropagateInherit);
            flags |= PermissionScopes[scope.SelectedIndex].Flags;
            if (scope.SelectedIndex > 0 && immediate.IsChecked == true) flags |= AceFlags.NoPropagateInherit;
        }
        return new(account.Text, type.SelectedIndex == 0 ? AceQualifier.AccessAllowed : AceQualifier.AccessDenied, flags, finalMask,
            string.Equals(account.Text.Trim(), row?.Account, StringComparison.OrdinalIgnoreCase) ? original?.Account : null);

        void ShowCustom() => customPanel.Visibility = customInput.Visibility =
            preset.SelectedIndex == masks.Length ? Visibility.Visible : Visibility.Collapsed;
    }

    static StackPanel ItemPropertiesCard(StackPanel parent, string title)
    {
        var content = new StackPanel();
        content.Children.Add(Text(title, 14, Ink, FontWeights.SemiBold));
        var card = PickerBand(content, "FylrPickerActionFill", new Thickness(1), new Thickness(12));
        card.CornerRadius = new CornerRadius(9);
        card.Margin = new Thickness(0, 0, 0, 10);
        parent.Children.Add(card);
        return content;
    }

    static TextBlock ItemPropertiesNote(Panel parent, string message)
    {
        var note = Text(message, 12, Muted);
        note.TextWrapping = TextWrapping.Wrap;
        note.Margin = new Thickness(0, 3, 0, 4);
        parent.Children.Add(note);
        return note;
    }

    Button ItemPropertiesButton(Panel parent, string glyph, string title)
    {
        var button = PickerAction(glyph, title, () => { });
        button.Margin = new Thickness(0, 5, 6, 3);
        parent.Children.Add(button);
        return button;
    }

    ListBox ItemPropertiesList(string name)
    {
        var list = new ListBox { MinHeight = 58, MaxHeight = 172, Margin = new Thickness(0, 6, 0, 3),
            Background = Brushes.Transparent, Foreground = Ink, BorderBrush = Edge };
        list.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "FylrWindowsLocationRow");
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(list, name);
        return list;
    }

    static T ItemPropertyInput<T>(Panel parent, string label, T field) where T : Control
    {
        var group = new StackPanel { Margin = new Thickness(0, 3, 0, 5) };
        var caption = ItemPropertiesNote(group, label);
        AutomationProperties.SetLabeledBy(field, caption);
        group.Children.Add(field);
        parent.Children.Add(group);
        return field;
    }

    static TextBox ItemPropertiesField(Panel parent, string label, string value) =>
        ItemPropertyInput(parent, label, new TextBox { Text = value, MinHeight = 31, MaxLength = 256 });

    static ComboBox ItemPropertiesChoice(Panel parent, string label, IEnumerable<string> choices, int index)
    {
        var choice = new ComboBox { ItemsSource = choices.ToArray(), MinHeight = 34, SelectedIndex = index };
        choice.SetResourceReference(StyleProperty, "FylrSettingsComboBox");
        return ItemPropertyInput(parent, label, choice);
    }

    bool ShowItemPropertyEditor(Window owner, string title, FrameworkElement content, string action, string glyph,
        Func<bool>? validate = null, Control? focus = null, bool destructive = false)
    {
        var editor = ActionDialog(title, content, action, glyph, destructive: destructive, primaryIsDefault: !destructive, canAccept: validate);
        if (owner.IsVisible) editor.Owner = owner;
        if (focus != null) editor.Loaded += (_, _) => focus.Focus();
        return editor.ShowDialog() == true;
    }

    static string ItemPermissionMessage(Exception error) => error switch
    {
        System.ComponentModel.Win32Exception { NativeErrorCode: 5 or 1314 } or UnauthorizedAccessException =>
            "Windows denied access. Use an account with permission to make this change.",
        System.ComponentModel.Win32Exception { NativeErrorCode: 1223 } => "Windows approval was canceled.",
        _ => error.Message
    };

    static async void RunItemPropertyWork<T>(Window window, CancellationToken token, Func<T> work, Action<T> success, Action<Exception> failure)
    {
        try
        {
            var result = await Task.Run(work, token).ConfigureAwait(false);
            await Dispatch(() => success(result)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || window.Dispatcher.HasShutdownStarted) { }
        catch (Exception error) when (ItemPermissions.IsExpectedError(error))
        {
            try { await Dispatch(() => failure(error)).ConfigureAwait(false); }
            catch (OperationCanceledException) when (token.IsCancellationRequested || window.Dispatcher.HasShutdownStarted) { }
        }

        async Task Dispatch(Action action)
        {
            if (token.IsCancellationRequested || window.Dispatcher.HasShutdownStarted) return;
            await window.Dispatcher.InvokeAsync(action, DispatcherPriority.Background, token).Task.ConfigureAwait(false);
        }
    }
}
