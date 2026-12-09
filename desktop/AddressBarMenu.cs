using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Fylr;

// Right-click menus for the address bar, like File Explorer: the edit field gets Cut/Copy/Paste/Delete/Select all
// plus "Paste and go"; the clickable breadcrumb path gets Copy address, Copy address as text and Edit address.
sealed partial class FylrWindow
{
    void AttachAddressMenus()
    {
        var editMenu = new ContextMenu();
        var cut = MenuEntry("Cut");
        var copy = MenuEntry("Copy", "", "#A9C6FF");
        var paste = MenuEntry("Paste");
        var pasteGo = MenuEntry("Paste and go", "", "#97E8B9");
        var delete = MenuEntry("Delete", "", "#FFBC89");
        var selectAll = MenuEntry("Select all");
        cut.Click += (_, _) => address.Cut();
        copy.Click += (_, _) => address.Copy();
        paste.Click += (_, _) => address.Paste();
        pasteGo.Click += (_, _) =>
        {
            var text = SafeClipboardText();
            if (string.IsNullOrWhiteSpace(text)) return;
            address.Text = text.Trim().Trim('"');
            CommitEditorAddress(address.Text);
        };
        delete.Click += (_, _) => address.SelectedText = "";
        selectAll.Click += (_, _) => address.SelectAll();
        editMenu.Items.Add(cut);
        editMenu.Items.Add(copy);
        editMenu.Items.Add(paste);
        editMenu.Items.Add(pasteGo);
        editMenu.Items.Add(delete);
        editMenu.Items.Add(new Separator());
        editMenu.Items.Add(selectAll);
        editMenu.Opened += (_, _) =>
        {
            var hasSelection = address.SelectionLength > 0;
            var hasClip = !string.IsNullOrEmpty(SafeClipboardText());
            cut.IsEnabled = hasSelection && !address.IsReadOnly;
            copy.IsEnabled = hasSelection;
            delete.IsEnabled = hasSelection && !address.IsReadOnly;
            paste.IsEnabled = hasClip && !address.IsReadOnly;
            pasteGo.IsEnabled = hasClip;
            selectAll.IsEnabled = address.Text.Length > 0;
        };
        // When the menu closes (command picked or Esc), go back to editing with the selection intact; if the user
        // clicked somewhere else instead, that click takes focus and the field returns to the breadcrumb path.
        editMenu.Closed += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (address.IsReadOnly || address.Visibility != Visibility.Visible) return;
            var focused = Keyboard.FocusedElement as DependencyObject;
            if (focused == null || focused is MenuItem or System.Windows.Controls.ContextMenu || focused == address) address.Focus();
            else { ResetAddress(); RefreshAddressCapacityLayout(); }
        }, System.Windows.Threading.DispatcherPriority.Input);
        address.ContextMenu = editMenu;
        // WPF moves the caret (dropping the selection) on a right-click outside the selection; Windows edit fields
        // don't. Swallow the press so the selection stays; the menu still opens on button release.
        address.PreviewMouseRightButtonDown += (_, e) =>
        {
            if (address.IsReadOnly || address.Visibility != Visibility.Visible) return;
            if (!address.IsKeyboardFocusWithin) address.Focus();
            e.Handled = true;
        };
        // Keep the recent-paths list from covering the menu while it is open.
        address.ContextMenuOpening += (_, _) => addressHistory?.Close();

        if (addressBreadcrumbView == null) return;
        var crumbMenu = new ContextMenu();
        var copyAddress = MenuEntry("Copy address", "", "#A9C6FF");
        var copyText = MenuEntry("Copy address as text", "", "#CEAEFF");
        var edit = MenuEntry("Edit address", "", "#DDB1FF");
        var pasteAndGo = MenuEntry("Paste and go", "", "#97E8B9");
        copyAddress.Click += (_, _) => CopyAddressText();
        copyText.Click += (_, _) => CopyAddressText();
        edit.Click += (_, _) => BeginAddressEdit(selectAll: true);
        pasteAndGo.Click += (_, _) =>
        {
            var text = SafeClipboardText();
            if (!string.IsNullOrWhiteSpace(text)) CommitEditorAddress(text.Trim().Trim('"'));
        };
        crumbMenu.Items.Add(copyAddress);
        crumbMenu.Items.Add(copyText);
        crumbMenu.Items.Add(edit);
        crumbMenu.Items.Add(pasteAndGo);
        crumbMenu.Opened += (_, _) => pasteAndGo.IsEnabled = !string.IsNullOrEmpty(SafeClipboardText());
        addressBreadcrumbView.ContextMenu = crumbMenu;
    }

    void CopyAddressText()
    {
        var path = WindowsLocationPath(Location) ?? (Location.StartsWith('@') ? "" : Location);
        if (string.IsNullOrEmpty(path)) return;
        try { Clipboard.SetText(path); } catch (Exception) { }
    }

    static string SafeClipboardText()
    {
        try { return Clipboard.ContainsText() ? Clipboard.GetText() : ""; }
        catch (Exception) { return ""; }
    }
}
