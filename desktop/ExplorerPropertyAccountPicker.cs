using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Fylr;

sealed partial class FylrWindow
{
    ComboBox ItemPropertyAccountPicker(Window owner, Panel parent, string label, SecurityIdentifier? selectedSid = null,
        string? selectedAccount = null)
    {
        var choices = new ObservableCollection<WindowsPropertyAccounts.Choice>();
        var row = Horizontal();
        var labelElement = ItemPropertiesNote(parent, label);
        var list = new ComboBox
        {
            ItemsSource = choices, IsEditable = false, MinHeight = 27, MaxDropDownHeight = 260,
            Padding = new Thickness(8, 3, 28, 3)
        };
        list.SetResourceReference(StyleProperty, "FylrSettingsComboBox");
        AutomationProperties.SetLabeledBy(list, labelElement);
        AutomationProperties.SetName(list, label);
        AutomationProperties.SetAutomationId(list, "FylrPropertyAccountList");
        var other = ItemPropertyAction("\uE721", "Find account…", () => { });
        other.Margin = new Thickness(6, 0, 0, 0);
        Put(row, other, Dock.Right);
        Put(row, list);
        parent.Children.Add(row);

        var lookup = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 3, 0, 0) };
        var input = ItemPropertiesField(lookup, "Account name or SID", "");
        input.ToolTip = "For a domain account, enter DOMAIN\\name.";
        var find = ItemPropertyAction("\uE721", "Look up", () => { });
        find.HorizontalAlignment = HorizontalAlignment.Left;
        lookup.Children.Add(find);
        parent.Children.Add(lookup);
        var status = ItemPropertiesNote(parent, "");
        status.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);

        if (selectedSid != null)
        {
            var selection = new WindowsPropertyAccounts.Choice(selectedSid, selectedAccount ?? selectedSid.Value);
            choices.Add(selection);
            list.SelectedItem = selection;
        }

        list.SelectionChanged += (_, _) => list.ToolTip = list.SelectedItem?.ToString();
        list.ToolTip = list.SelectedItem?.ToString();
        CancellationTokenSource? active = null;
        list.Loaded += (_, _) =>
        {
            if (active != null) return;
            active = new CancellationTokenSource();
            find.IsEnabled = true;
            var token = active.Token;
            ShowStatus("Reading local users and groups…");
            RunItemPropertyWork(owner, token, () => WindowsPropertyAccounts.Read(token), catalog =>
            {
                foreach (var account in catalog.Choices) AddOrRefresh(account);
                if (find.IsEnabled)
                    ShowStatus(catalog.LocalAccountsComplete ? "" : "Some local accounts are unavailable. Use Find account to look up a specific user or group.");
            }, error =>
            {
                if (find.IsEnabled) ShowStatus(ItemPermissionMessage(error));
            });
        };
        list.Unloaded += (_, _) =>
        {
            active?.Cancel();
            active?.Dispose();
            active = null;
        };
        other.Click += (_, _) =>
        {
            lookup.Visibility = lookup.Visibility == Visibility.Collapsed ? Visibility.Visible : Visibility.Collapsed;
            if (lookup.Visibility == Visibility.Visible) input.Focus();
        };
        find.Click += (_, _) => Lookup();
        input.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter) return;
            args.Handled = true;
            Lookup();
        };
        return list;

        void Lookup()
        {
            if (active == null || !find.IsEnabled) return;
            var value = input.Text.Trim();
            if (value.Length == 0)
            {
                ShowStatus("Enter an account name or SID to look up.");
                input.Focus();
                return;
            }
            find.IsEnabled = false;
            var token = active.Token;
            ShowStatus("Looking up the account…");
            RunItemPropertyWork(owner, token, () => WindowsPropertyAccounts.Find(value), choice =>
            {
                list.SelectedItem = AddOrRefresh(choice);
                lookup.Visibility = Visibility.Collapsed;
                input.Clear();
                find.IsEnabled = true;
                ShowStatus("");
                list.Focus();
            }, error =>
            {
                find.IsEnabled = true;
                ShowStatus(ItemPermissionMessage(error));
            });
        }

        WindowsPropertyAccounts.Choice AddOrRefresh(WindowsPropertyAccounts.Choice choice)
        {
            var existing = choices.FirstOrDefault(value => value.Sid == choice.Sid);
            if (existing == null)
            {
                choices.Add(choice);
                return choice;
            }
            if (existing.Account == choice.Account) return existing;
            var wasSelected = ReferenceEquals(existing, list.SelectedItem);
            choices[choices.IndexOf(existing)] = choice;
            if (wasSelected) list.SelectedItem = choice;
            return choice;
        }

        void ShowStatus(string message)
        {
            status.Text = message;
            status.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    static SecurityIdentifier? SelectedPropertyAccount(ComboBox list) =>
        (list.SelectedItem as WindowsPropertyAccounts.Choice)?.Sid;

    static bool RequirePropertyAccount(ComboBox list, TextBlock validation)
    {
        if (SelectedPropertyAccount(list) != null) return true;
        validation.Text = "Select a user or group.";
        list.Focus();
        return false;
    }
}
