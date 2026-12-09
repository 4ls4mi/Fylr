using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Fylr;

sealed partial class FylrWindow
{
    static bool IsProtectedCopy(string path) =>
        string.Equals(Path.GetExtension(path), ProtectedFiles.Extension, StringComparison.OrdinalIgnoreCase) && File.Exists(path);

    void AddPasswordFileAction(ItemsControl menu, string path, bool isFile, bool rootDrive, bool locked, Action? refresh)
    {
        if (rootDrive || (!isFile && !Directory.Exists(path))) return;
        if (locked)
            menu.Items.Add(MenuAction("Unlock with password…", () => UnlockItemInPlace(path, refresh), null, "\uE785"));
        else if (isFile && IsProtectedCopy(path))
            menu.Items.Add(MenuAction("Unlock with password…", () => UnlockProtectedCopy(path, refresh), null, "\uE785"));
        else
        {
            menu.Items.Add(MenuAction("Lock with password…", () => LockItemInPlace(path, refresh), null, "\uE72E"));
            menu.Items.Add(MenuAction("Protect copy with password…", () => CreateProtectedCopy(path, refresh), null, "\uE72E"));
        }
    }

    void LockItemInPlace(string path, Action? refresh)
    {
        var secret = AskPassword("Lock " + Path.GetFileName(Path.TrimEndingDirectorySeparator(path)),
            "Fylr will encrypt this item at its current path. Keep the password somewhere safe. The item can only be restored with that password.",
            "Lock item", confirmPassword: true);
        if (secret == null) return;
        string? locked = null;
        RunFileActionAsync("Item locked.", async () =>
        {
            locked = await Task.Run(() => ProtectedFiles.LockInPlace(path, secret));
            ApplyToBrowsers(pane =>
            {
                pane.glimpses.Clear();
                pane.thumbnails.Clear();
                pane.folderIcons.Clear();
                pane.systemIcons.Clear();
            });
        },
            completed: () => RevealProtectedFileResult(locked, refresh));
    }

    void UnlockItemInPlace(string path, Action? refresh = null, bool openAfter = false)
    {
        var secret = AskPassword("Unlock " + Path.GetFileName(path),
            "Enter the password to restore this item. It stays unlocked until you lock it again.",
            openAfter ? "Unlock and open" : "Unlock item");
        if (secret == null) return;
        string? restored = null;
        RunFileAction("Item unlocked.", () => restored = ProtectedFiles.UnlockInPlace(path, secret),
            completed: () =>
            {
                if (restored == null) return;
                if (openAfter) OpenPath(restored);
                else RevealProtectedFileResult(restored, refresh);
            });
    }

    void CreateProtectedCopy(string path, Action? refresh = null)
    {
        var source = Path.TrimEndingDirectorySeparator(path);
        var folder = PickFolder("Choose where to save the protected copy", Path.GetDirectoryName(source));
        if (folder == null) return;
        var destination = UniqueTarget(folder, Path.GetFileName(source) + ProtectedFiles.Extension, folder: false);
        var secret = AskPassword("Protect a copy with a password",
            "Fylr creates an encrypted copy. The original stays in its current location. Keep the password somewhere safe.",
            "Create protected copy", confirmPassword: true);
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
        var secret = AskPassword("Unlock a protected copy",
            "Enter the password to save an unlocked copy in the destination you chose.", "Unlock copy");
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

    async Task AddInterruptedFileActions(ContextMenu menu, string folder)
    {
        var dispatcher = menu.Dispatcher;
        try
        {
            var interrupted = await Task.Run(() => ProtectedFiles.GetInterruptedTransactions(folder)).ConfigureAwait(false);
            if (interrupted.Count == 0 || dispatcher.HasShutdownStarted) return;
            await dispatcher.InvokeAsync(() =>
            {
                if (!menu.IsOpen || !string.Equals(Location, folder, StringComparison.OrdinalIgnoreCase)) return;
                var recover = MenuEntry("Recover interrupted password lock");
                foreach (var item in interrupted)
                    recover.Items.Add(MenuAction(Path.GetFileName(item.Path), () => RecoverFileLock(item.Path), null, "\uE7A7"));
                menu.Items.Add(recover);
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
        catch (OperationCanceledException) when (dispatcher.HasShutdownStarted) { }
    }

    void RecoverFileLock(string path)
    {
        var locked = ProtectedFiles.IsLocked(path);
        var password = locked
            ? AskPassword("Finish interrupted password lock",
                "Enter the password so Fylr can verify the encrypted item before it removes the recovery data.", "Recover item")
            : null;
        if (locked && password == null) return;
        string? recovered = null;
        RunFileAction("Password lock recovery completed.", () => recovered = ProtectedFiles.RecoverInterrupted(path, password),
            completed: () => RevealProtectedFileResult(recovered, null));
    }

    string? AskPassword(string title, string message, string action, bool confirmPassword = false, Func<string, bool>? verify = null)
    {
        var content = new StackPanel();
        var explanation = Text(message, 13, Ink);
        explanation.TextWrapping = TextWrapping.Wrap;
        explanation.TextTrimming = TextTrimming.None;
        explanation.Margin = new Thickness(0, 0, 0, 10);
        content.Children.Add(explanation);
        var password = Field("Password");
        var confirm = confirmPassword ? Field("Confirm password") : null;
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
            if (verify != null && !verify(value))
            {
                error.Text = "That password is incorrect.";
                password.SelectAll();
                password.Focus();
                return false;
            }
            selected = value;
            return true;
        }

        var dialog = ActionDialog(title, content, action, confirmPassword ? "\uE72E" : "\uE785", primaryIsDefault: true, canAccept: Validate);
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
