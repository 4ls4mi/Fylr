using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Fylr;

sealed partial class FylrWindow
{
    static bool IsPasswordProtectedFile(string path) =>
        string.Equals(Path.GetExtension(path), ProtectedFiles.Extension, StringComparison.OrdinalIgnoreCase) && File.Exists(path);

    void AddPasswordFileAction(ContextMenu menu, string path, bool isFile, bool rootDrive, Action? refresh)
    {
        if (rootDrive || (!isFile && !Directory.Exists(path))) return;
        if (isFile && IsPasswordProtectedFile(path))
            menu.Items.Add(MenuAction("Unlock with password…", () => UnlockProtectedCopy(path, refresh), null, "\uE785"));
        else
            menu.Items.Add(MenuAction("Protect copy with password…", () => CreateProtectedCopy(path, refresh), null, "\uE72E"));
    }

    void CreateProtectedCopy(string path, Action? refresh = null)
    {
        var source = Path.TrimEndingDirectorySeparator(path);
        var folder = PickFolder("Choose where to save the protected copy", Path.GetDirectoryName(source));
        if (folder == null) return;
        var destination = UniqueTarget(folder, Path.GetFileName(source) + ProtectedFiles.Extension, folder: false);
        var secret = AskProtectedFilePassword(creating: true);
        if (secret == null) return;

        string? created = null;
        RunFileAction("Protected copy created. The original is still in place.",
            () => created = ProtectedFiles.Protect(source, destination, secret),
            completed: () => RevealProtectedFileResult(created, refresh));
    }

    void UnlockProtectedCopy(string path, Action? refresh = null)
    {
        var folder = PickFolder("Choose where to save the unlocked item", Path.GetDirectoryName(path));
        if (folder == null) return;
        var secret = AskProtectedFilePassword(creating: false);
        if (secret == null) return;

        string? restored = null;
        RunFileAction("Unlocked item saved.", () => restored = ProtectedFiles.Unlock(path, folder, secret),
            completed: () => RevealProtectedFileResult(restored, refresh));
    }

    void RevealProtectedFileResult(string? path, Action? refresh)
    {
        if (path == null) return;
        if (refresh != null) refresh();
        else RevealResult(path);
    }

    string? AskProtectedFilePassword(bool creating)
    {
        var content = new StackPanel();
        var explanation = Text(creating ? "Fylr creates an encrypted copy. The original stays in its current location. Keep the password somewhere safe."
            : "Enter the password to save an unlocked copy in the destination you chose.", 13, Ink);
        explanation.TextWrapping = TextWrapping.Wrap;
        explanation.TextTrimming = TextTrimming.None;
        explanation.Margin = new Thickness(0, 0, 0, 10);
        content.Children.Add(explanation);
        var password = Field("Password");
        var confirm = creating ? Field("Confirm password") : null;
        var error = Text("", 12, ThemeBrush("#FF8294"));
        error.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Polite);
        content.Children.Add(error);
        string? selected = null;

        bool Validate()
        {
            var value = password.Password;
            if (value.Length == 0)
            {
                error.Text = "Enter a password.";
                password.Focus();
                return false;
            }
            if (confirm != null && !string.Equals(value, confirm.Password, StringComparison.Ordinal))
            {
                error.Text = "The passwords differ. Enter the same password twice.";
                confirm.Focus();
                return false;
            }
            selected = value;
            return true;
        }

        var dialog = ActionDialog(creating ? "Protect a copy with a password" : "Unlock a protected copy", content,
            creating ? "Create protected copy" : "Unlock copy", creating ? "\uE72E" : "\uE785", primaryIsDefault: true, canAccept: Validate);
        dialog.Loaded += (_, _) => password.Focus();
        try { return dialog.ShowDialog() == true ? selected : null; }
        finally { password.Clear(); confirm?.Clear(); }

        PasswordBox Field(string label)
        {
            content.Children.Add(Text(label, 12, Muted));
            var value = new PasswordBox { MinHeight = 34, Margin = new Thickness(0, 4, 0, 8), Padding = new Thickness(8, 5, 8, 5) };
            value.SetResourceReference(Control.ForegroundProperty, "FylrThemeText");
            value.SetResourceReference(Control.BackgroundProperty, "FylrFieldFill");
            value.SetResourceReference(Control.BorderBrushProperty, "FylrFieldEdge");
            AutomationProperties.SetName(value, label);
            content.Children.Add(value);
            return value;
        }
    }
}
