using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

static partial class Program
{
    static void VerifyItemPropertyChoices(Window browser)
    {
        const BindingFlags serviceMethods = BindingFlags.Static | BindingFlags.NonPublic;
        var catalogType = Browser.Assembly.GetType("Fylr.WindowsPropertyAccounts", throwOnError: true)!;
        var read = catalogType.GetMethod("Read", serviceMethods)!;
        var find = catalogType.GetMethod("Find", serviceMethods)!;
        using var identity = WindowsIdentity.GetCurrent();
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
        var catalog = read.Invoke(null, [CancellationToken.None])!;
        var choices = ((IEnumerable)catalog.GetType().GetProperty("Choices")!.GetValue(catalog)!).Cast<object>().ToArray();
        var ids = choices.Select(Sid).ToArray();
        Check(ids.Contains(identity.User) && ids.Contains(everyone) && ids.Contains(administrators) &&
            ids.Distinct().Count() == ids.Length,
            "the Windows account catalog lists real current and built-in principals once per SID");
        Check(Sid(find.Invoke(null, [administrators.Value])!) == administrators &&
            Sid(find.Invoke(null, [identity.Name])!) == identity.User,
            "extra account lookup resolves qualified names and recognized SIDs");
        const string missing = "S-1-5-21-0-0-0-4294967294";
        try
        {
            _ = find.Invoke(null, [missing]);
            throw new InvalidOperationException("The account picker accepted an unresolved SID.");
        }
        catch (TargetInvocationException error) when (error.InnerException is ArgumentException)
        {
            Check(true, "lookup rejects an unresolved SID instead of presenting it as a selectable account");
        }

        var parent = new StackPanel();
        var list = (ComboBox)Call(browser, "ItemPropertyAccountPicker", browser, parent, "Owner", identity.User, identity.Name)!;
        var pickerInput = Walk(parent).OfType<TextBox>().Single();
        Check(!list.IsEditable && AutomationProperties.GetAutomationId(list) == "FylrPropertyAccountList" &&
            Sid(list.SelectedItem) == identity.User && ((FrameworkElement)pickerInput.Parent).Parent is StackPanel { Visibility: Visibility.Collapsed },
            "an existing owner is selected in a read-only account list and raw lookup starts collapsed");
        list.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        Until(() => list.Items.Cast<object>().Any(item => Sid(item) == administrators) &&
            list.Items.Cast<object>().Any(item => Sid(item) == everyone), "the account chooser did not load Windows principals");
        var other = Walk(parent).OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Find account…");
        other.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        pickerInput.Text = administrators.Value;
        var lookup = Walk(parent).OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Look up");
        lookup.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Until(() => Sid(list.SelectedItem) == administrators, "a looked-up account was not selected");
        list.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        Check(Sid(list.SelectedItem) == administrators,
            "a verified account lookup selects the matching list item");
        var orphan = new SecurityIdentifier(missing);
        var existing = (ComboBox)Call(browser, "ItemPropertyAccountPicker", browser, new StackPanel(), "User or group", orphan, missing)!;
        Check(Sid(existing.SelectedItem) == orphan,
            "an existing permission for an unresolved account keeps its saved SID");

        var form = new StackPanel();
        var settings = Browser.GetMethod("ShareSettingsFields", serviceMethods)!.Invoke(null, [form, null])!;
        var limit = ById<ComboBox>(form, "FylrShareUserLimit");
        var custom = (TextBox)settings.GetType().GetProperty("CustomLimit")!.GetValue(settings)!;
        var customGroup = (FrameworkElement)custom.Parent;
        Check(!limit.IsEditable && Maximum(limit.SelectedItem) == uint.MaxValue && customGroup.Visibility == Visibility.Collapsed,
            "Share settings start with a selectable unlimited limit and hide the optional number field");
        var validate = Browser.GetMethod("TryReadShareLimit", serviceMethods)!;
        limit.SelectedItem = limit.Items.Cast<object>().Single(option => Maximum(option) == 20u);
        Check(Valid(out var saved) && saved == 20 && customGroup.Visibility == Visibility.Collapsed,
            "selecting a share limit preserves the chosen number without typing");
        limit.SelectedItem = limit.Items.Cast<object>().Single(option => Maximum(option) == null);
        custom.Text = "37";
        Check(customGroup.Visibility == Visibility.Visible && Valid(out saved) && saved == 37,
            "the explicit custom option supports a count outside the offered presets");
        custom.Text = "0";
        Check(!Valid(out _), "a zero share limit is rejected");
        var shareType = Browser.Assembly.GetType("Fylr.PropertyShareUpdate", throwOnError: true)!
            .GetNestedType("Share", BindingFlags.NonPublic)!;
        var savedShare = Activator.CreateInstance(shareType, ["test", @"C:\Temp", "", 0u, 37u, 0u, null]);
        var existingForm = new StackPanel();
        Browser.GetMethod("ShareSettingsFields", serviceMethods)!.Invoke(null, [existingForm, savedShare]);
        Check(Maximum(ById<ComboBox>(existingForm, "FylrShareUserLimit").SelectedItem) == 37,
            "an existing share limit outside presets remains available as a selected choice");

        bool Valid(out uint count)
        {
            object[] args = [settings, new TextBlock(), 0u];
            var valid = validate.Invoke(null, args) is true;
            count = (uint)args[2];
            return valid;
        }

        static SecurityIdentifier? Sid(object? choice) => (SecurityIdentifier?)choice?.GetType().GetProperty("Sid")?.GetValue(choice);
        static uint? Maximum(object? choice) => (uint?)choice?.GetType().GetProperty("Count")?.GetValue(choice);
    }
}
