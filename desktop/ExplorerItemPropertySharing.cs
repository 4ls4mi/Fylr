using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Fylr;

sealed partial class FylrWindow
{
    sealed record FolderShareView(PropertyShareUpdate.Share Share, List<PropertyPermissionRow> Permissions)
    {
        public override string ToString() => Share.SystemShare ? Share.Name + "   ·   Windows-managed" : Share.Name;
    }

    sealed record ShareUserLimitChoice(string Label, uint? Count)
    {
        public override string ToString() => Label;
    }

    sealed record ShareSettingInputs(TextBox Comment, ComboBox Limit, TextBox CustomLimit);

    void BuildItemSharingPage(ItemPropertyDetails item, TabControl tabs, TabItem tab, StackPanel page, Window dialog,
        CancellationToken token)
    {
        var main = ItemPropertiesCard(page, "Network shares");
        var status = ItemPropertiesNote(main, "Select Sharing to check whether this folder is shared.");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        if (!PropertyShareUpdate.IsLocalFolder(item.Path))
        {
            status.Text = "Fylr manages SMB shares hosted on this PC. Use the host computer to manage a remote folder’s share.";
            return;
        }
        var shareList = ItemPropertiesList("Network shares");
        shareList.Visibility = Visibility.Collapsed;
        main.Children.Add(shareList);
        var address = ItemPropertiesField(main, "Network path", "");
        address.IsReadOnly = true;
        address.BorderThickness = new Thickness(0);
        address.Background = System.Windows.Media.Brushes.Transparent;
        var shareDetail = ItemPropertiesNote(main, "");
        var shareActions = new WrapPanel();
        main.Children.Add(shareActions);
        var refresh = ItemPropertiesButton(shareActions, "\uE72C", "Refresh shares");
        var create = ItemPropertiesButton(shareActions, "\uE710", "Share folder");
        var copy = ItemPropertiesButton(shareActions, "\uE8C8", "Copy network path");
        var edit = ItemPropertiesButton(shareActions, "\uE70F", "Edit share");
        var remove = ItemPropertiesButton(shareActions, "\uE74D", "Stop sharing");
        var security = ItemPropertiesCard(page, "Share permissions");
        var ruleNote = ItemPropertiesNote(security, "Share permissions limit remote access alongside the Security tab’s file permissions.");
        var ruleList = ItemPropertiesList("Share permissions");
        security.Children.Add(ruleList);
        var ruleActions = new WrapPanel();
        security.Children.Add(ruleActions);
        var addRule = ItemPropertiesButton(ruleActions, "\uE710", "Add share permission");
        var editRule = ItemPropertiesButton(ruleActions, "\uE70F", "Edit share permission");
        var removeRule = ItemPropertiesButton(ruleActions, "\uE74D", "Remove share permission");

        var started = false;
        var busy = false;
        var hasResult = false;
        refresh.Click += (_, _) => LoadShares();
        create.Click += (_, _) => CreateShare();
        copy.Click += (_, _) => { if (SelectedShare() is { } share) CopyText(share.Share.Address); };
        edit.Click += (_, _) => EditShare();
        remove.Click += (_, _) => RemoveShare();
        addRule.Click += (_, _) => EditRule(false);
        editRule.Click += (_, _) => EditRule(true);
        removeRule.Click += (_, _) => RemoveRule();
        shareList.SelectionChanged += (_, _) =>
        {
            var view = SelectedShare();
            ruleList.ItemsSource = view?.Permissions;
            address.Text = view?.Share.Address ?? "";
            shareDetail.Text = view == null ? "" : ShareDetails(view.Share);
            ruleNote.Text = view?.Share is { } share && share.Security?.DiscretionaryAcl == null
                ? "This share uses Windows defaults. Adding a permission creates an explicit permission list."
                : "Share permissions limit remote access alongside the Security tab’s file permissions.";
            Sync();
        };
        ruleList.SelectionChanged += (_, _) => Sync();
        tabs.SelectionChanged += (_, args) =>
        {
            if (args.OriginalSource == tabs && tabs.SelectedItem == tab && !started) LoadShares();
        };
        Sync();

        FolderShareView? SelectedShare() => shareList.SelectedItem as FolderShareView;

        void LoadShares(Func<PropertyShareUpdate.Request>? operation = null)
        {
            if (busy || token.IsCancellationRequested) return;
            var name = SelectedShare()?.Share.Name;
            var applied = false;
            started = busy = true;
            status.Text = operation == null ? "Reading network shares…" : "Applying share settings…";
            Sync();
            RunItemPropertyWork(dialog, token, () =>
            {
                if (operation != null)
                {
                    if (token.IsCancellationRequested) return [];
                    var request = operation();
                    PropertyShareUpdate.Apply(request);
                    name = request.Name;
                    applied = true;
                }
                return PropertyShareUpdate.Read(item.Path).Select(share => new FolderShareView(share,
                    share.Security is { } descriptor ? ReadPropertyPermissionRows(descriptor) : [])).ToArray();
            }, shares =>
            {
                hasResult = true;
                shareList.ItemsSource = shares;
                shareList.Visibility = shares.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                shareList.SelectedItem = shares.FirstOrDefault(view => string.Equals(view.Share.Name, name, StringComparison.OrdinalIgnoreCase)) ??
                                         shares.FirstOrDefault();
                status.Text = applied ? "Share settings updated." :
                    shares.Length == 0 ? "This folder is not shared over SMB." : "";
                busy = false;
                Sync();
            }, error =>
            {
                if (applied)
                {
                    hasResult = false;
                    shareList.ItemsSource = null;
                    shareList.Visibility = Visibility.Collapsed;
                }
                status.Text = (applied ? "Updated the share. Fylr could not reload the settings. " : "") + ItemPermissionMessage(error);
                busy = false;
                Sync();
            });
        }

        void Sync()
        {
            var share = SelectedShare()?.Share;
            var shareVisible = share == null ? Visibility.Collapsed : Visibility.Visible;
            ((FrameworkElement)address.Parent).Visibility = shareDetail.Visibility =
                ((FrameworkElement)security.Parent).Visibility = copy.Visibility = edit.Visibility = remove.Visibility = shareVisible;
            var editable = !busy && share is { SystemShare: false };
            refresh.IsEnabled = !busy;
            create.IsEnabled = !busy && hasResult;
            copy.IsEnabled = share != null;
            edit.IsEnabled = remove.IsEnabled = addRule.IsEnabled = editable;
            editRule.IsEnabled = removeRule.IsEnabled = editable &&
                ruleList.SelectedItem is PropertyPermissionRow { Entry: not null, Inherited: false };
        }

        string ShareDetails(PropertyShareUpdate.Share share)
        {
            var limit = share.MaximumUsers == uint.MaxValue ? "Unlimited" : share.MaximumUsers.ToString("N0", CultureInfo.CurrentCulture);
            var details = $"User limit: {limit} · Active connections: {share.ActiveUsers:N0}";
            return share.Comment.Length == 0 ? details : share.Comment + "\n" + details;
        }

        void CreateShare()
        {
            var body = new StackPanel();
            var defaults = ItemPropertiesField(body, "Share name", item.Drive == null ? item.Name : item.Path[..1] + "-Drive");
            defaults.MaxLength = 80;
            using var identity = WindowsIdentity.GetCurrent();
            var account = ItemPropertyAccountPicker(dialog, body, "User or group", identity.User, identity.Name);
            var access = ItemPropertiesChoice(body, "Share permission", ["Read", "Change", "Full control"], 0);
            var settings = ShareSettingsFields(body, null);
            var validation = ItemPropertiesNote(body, "");
            uint limit = 0;
            if (!ShowItemPropertyEditor(dialog, "Share folder", body, "Share folder", "\uE72D",
                () => CheckCreateFields() && TryReadShareLimit(settings, validation, out limit), defaults) ||
                SelectedPropertyAccount(account) is not { } source) return;
            var name = defaults.Text.Trim();
            var comment = settings.Comment.Text;
            var mask = access.SelectedIndex == 0 ? ItemPermissions.ReadExecute :
                access.SelectedIndex == 1 ? ItemPermissions.Modify : ItemPermissions.FullControl;
            LoadShares(() => new(PropertyShareUpdate.Operation.Create, name, item.Path, Comment: comment,
                MaximumUsers: limit, AccountSid: source.Value, Rights: mask));

            bool CheckCreateFields()
            {
                if (string.IsNullOrWhiteSpace(defaults.Text))
                {
                    validation.Text = "Enter a share name.";
                    defaults.Focus();
                    return false;
                }
                return RequirePropertyAccount(account, validation);
            }
        }

        void EditShare()
        {
            if (SelectedShare()?.Share is not { SystemShare: false } share) return;
            var body = new StackPanel();
            ItemPropertiesNote(body, share.Address);
            var settings = ShareSettingsFields(body, share);
            var validation = ItemPropertiesNote(body, "");
            uint limit = 0;
            if (!ShowItemPropertyEditor(dialog, "Edit share", body, "Save share", "\uE73E",
                () => TryReadShareLimit(settings, validation, out limit), settings.Comment)) return;
            var comment = settings.Comment.Text;
            LoadShares(() => new(PropertyShareUpdate.Operation.EditSettings, share.Name, item.Path, share.Version, comment, limit));
        }

        void RemoveShare()
        {
            if (SelectedShare()?.Share is not { SystemShare: false } share) return;
            var body = new StackPanel();
            ItemPropertiesNote(body, $"Stop sharing {share.Address}? People using this network path will be disconnected.");
            if (ShowItemPropertyEditor(dialog, "Stop sharing", body, "Stop sharing", "\uE74D", destructive: true))
                LoadShares(() => new(PropertyShareUpdate.Operation.Remove, share.Name, item.Path, share.Version));
        }

        void EditRule(bool existing)
        {
            if (SelectedShare()?.Share is not { SystemShare: false } share) return;
            var row = existing ? ruleList.SelectedItem as PropertyPermissionRow : null;
            if (existing && row is not { Entry: not null, Inherited: false }) return;
            if (EditItemPermission(dialog, row, folder: false, sharing: true) is not { } input) return;
            LoadShares(() => new(existing ? PropertyShareUpdate.Operation.EditRule : PropertyShareUpdate.Operation.AddRule,
                share.Name, item.Path, share.Version, AccountSid: input.Account.Value,
                Deny: input.Type == AceQualifier.AccessDenied, Rights: input.Mask, RuleIndex: row?.Index ?? -1));
        }

        void RemoveRule()
        {
            if (SelectedShare()?.Share is not { SystemShare: false } share ||
                ruleList.SelectedItem is not PropertyPermissionRow { Entry: not null, Inherited: false } row) return;
            var body = new StackPanel();
            ItemPropertiesNote(body, $"Remove this Share permission for {row.Account}?");
            if (ShowItemPropertyEditor(dialog, "Remove share permission", body, "Remove share permission", "\uE74D", destructive: true))
                LoadShares(() => new(PropertyShareUpdate.Operation.RemoveRule, share.Name, item.Path, share.Version, RuleIndex: row.Index));
        }
    }

    static ShareSettingInputs ShareSettingsFields(Panel body, PropertyShareUpdate.Share? share)
    {
        var comment = ItemPropertiesField(body, "Description", share?.Comment ?? "");
        var existing = share?.MaximumUsers ?? uint.MaxValue;
        uint[] common = [1, 2, 5, 10, 20, 50, 100];
        var counts = common.Append(existing).Where(count => count > 0 && count != uint.MaxValue).Distinct().Order();
        var options = counts.Select(count => new ShareUserLimitChoice(count.ToString("N0", CultureInfo.CurrentCulture), count))
            .Prepend(new("Unlimited", uint.MaxValue)).Append(new("Custom…", null)).ToArray();
        var limit = new ComboBox
        {
            ItemsSource = options, SelectedItem = options.FirstOrDefault(choice => choice.Count == existing) ?? options[0],
            Padding = new Thickness(8, 3, 28, 3), MinHeight = 27
        };
        limit.SetResourceReference(StyleProperty, "FylrSettingsComboBox");
        AutomationProperties.SetAutomationId(limit, "FylrShareUserLimit");
        ItemPropertyInput(body, "Maximum simultaneous users", limit);
        var customLimit = ItemPropertiesField(body, "Custom user limit", existing is > 0 and not uint.MaxValue
            ? existing.ToString(CultureInfo.InvariantCulture) : "");
        customLimit.MaxLength = 10;
        var customRow = (FrameworkElement)customLimit.Parent;
        limit.SelectionChanged += (_, _) =>
        {
            var custom = limit.SelectedItem is ShareUserLimitChoice { Count: null };
            customRow.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        };
        customRow.Visibility = Visibility.Collapsed;
        return new(comment, limit, customLimit);
    }

    static bool TryReadShareLimit(ShareSettingInputs settings, TextBlock validation, out uint count)
    {
        if (settings.Limit.SelectedItem is ShareUserLimitChoice { Count: uint value })
        {
            count = value;
            return true;
        }
        if (uint.TryParse(settings.CustomLimit.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out count) &&
            count is > 0 and < uint.MaxValue) return true;
        validation.Text = "Enter a positive whole number or choose Unlimited.";
        settings.CustomLimit.Focus();
        return false;
    }
}
