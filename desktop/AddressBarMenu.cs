using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Fylr;

// Right-click menus for path fields (the main window's address bar and the file picker's path), like File Explorer:
// the edit field gets Cut/Copy/Paste/Paste and go/Delete/Select all; the clickable breadcrumb path gets
// Copy address, Copy address as text, Edit address and Paste and go.
sealed partial class FylrWindow
{
    void AttachAddressMenus() => AttachPathFieldMenus(
        address, addressBreadcrumbView,
        currentPath: () => WindowsLocationPath(Location) ?? (Location.StartsWith('@') ? "" : Location),
        go: CommitEditorAddress,
        beginEdit: () => BeginAddressEdit(selectAll: true),
        endEdit: () => { ResetAddress(); RefreshAddressCapacityLayout(); },
        closeHistory: () => addressHistory?.Close());

    void AttachPathFieldMenus(TextBox field, FrameworkElement? crumbView, Func<string> currentPath, Action<string> go,
        Action beginEdit, Action endEdit, Action closeHistory)
    {
        bool Editing() => !field.IsReadOnly && field.Visibility == Visibility.Visible;

        var editMenu = new ContextMenu();
        var cut = MenuEntry("Cut");
        var copy = MenuEntry("Copy", "", "#A9C6FF");
        var paste = MenuEntry("Paste");
        var pasteGo = MenuEntry("Paste and go", "", "#97E8B9");
        var delete = MenuEntry("Delete", "", "#FFBC89");
        var selectAll = MenuEntry("Select all");
        cut.Click += (_, _) => field.Cut();
        copy.Click += (_, _) => field.Copy();
        paste.Click += (_, _) => field.Paste();
        pasteGo.Click += (_, _) =>
        {
            var text = SafeClipboardText();
            if (string.IsNullOrWhiteSpace(text)) return;
            field.Text = text.Trim().Trim('"');
            go(field.Text);
        };
        delete.Click += (_, _) => field.SelectedText = "";
        selectAll.Click += (_, _) => field.SelectAll();
        editMenu.Items.Add(cut);
        editMenu.Items.Add(copy);
        editMenu.Items.Add(paste);
        editMenu.Items.Add(pasteGo);
        editMenu.Items.Add(delete);
        editMenu.Items.Add(new Separator());
        editMenu.Items.Add(selectAll);
        editMenu.Opened += (_, _) =>
        {
            var hasSelection = field.SelectionLength > 0;
            var hasClip = !string.IsNullOrEmpty(SafeClipboardText());
            cut.IsEnabled = hasSelection && !field.IsReadOnly;
            copy.IsEnabled = hasSelection;
            delete.IsEnabled = hasSelection && !field.IsReadOnly;
            paste.IsEnabled = hasClip && !field.IsReadOnly;
            pasteGo.IsEnabled = hasClip;
            selectAll.IsEnabled = field.Text.Length > 0;
        };
        // When the menu closes (command picked or Esc), go back to editing with the selection intact; if the user
        // clicked somewhere else instead, that click takes focus and the field returns to the breadcrumb path.
        editMenu.Closed += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (!Editing()) return;
            var focused = Keyboard.FocusedElement as DependencyObject;
            if (focused == null || focused is MenuItem or System.Windows.Controls.ContextMenu || focused == field) field.Focus();
            else endEdit();
        }, System.Windows.Threading.DispatcherPriority.Input);
        field.ContextMenu = editMenu;
        // Keep the recent-paths list from covering the menu while it is open.
        field.ContextMenuOpening += (_, _) => closeHistory();
        // WPF moves the caret (dropping the selection) on a right-click outside the selection; Windows edit fields
        // don't. Swallow the press so the selection stays; the menu still opens on button release.
        field.PreviewMouseRightButtonDown += (_, e) =>
        {
            if (!Editing()) return;
            if (!field.IsKeyboardFocusWithin) field.Focus();
            e.Handled = true;
        };

        if (crumbView == null) return;
        var crumbMenu = new ContextMenu();
        var copyAddress = MenuEntry("Copy address", "", "#A9C6FF");
        var copyText = MenuEntry("Copy address as text", "", "#CEAEFF");
        var edit = MenuEntry("Edit address", "", "#DDB1FF");
        var pasteAndGo = MenuEntry("Paste and go", "", "#97E8B9");
        copyAddress.Click += (_, _) => CopyPathText(currentPath());
        copyText.Click += (_, _) => CopyPathText(currentPath());
        edit.Click += (_, _) => beginEdit();
        pasteAndGo.Click += (_, _) =>
        {
            var text = SafeClipboardText();
            if (!string.IsNullOrWhiteSpace(text)) go(text.Trim().Trim('"'));
        };
        crumbMenu.Items.Add(copyAddress);
        crumbMenu.Items.Add(copyText);
        crumbMenu.Items.Add(edit);
        crumbMenu.Items.Add(pasteAndGo);
        crumbMenu.Opened += (_, _) =>
        {
            copyAddress.IsEnabled = copyText.IsEnabled = !string.IsNullOrEmpty(currentPath());
            pasteAndGo.IsEnabled = !string.IsNullOrEmpty(SafeClipboardText());
        };
        crumbView.ContextMenu = crumbMenu;
    }

    // True while focus has moved into a path field's own right-click menu (so editing must not end).
    static bool FocusInPathMenu(TextBox field, IInputElement? newFocus) =>
        field.ContextMenu?.IsOpen == true || newFocus is MenuItem or System.Windows.Controls.ContextMenu;

    static void CopyPathText(string path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { Clipboard.SetText(path); } catch (Exception) { }
    }

    static string SafeClipboardText()
    {
        try { return Clipboard.ContainsText() ? Clipboard.GetText() : ""; }
        catch (Exception) { return ""; }
    }
}
