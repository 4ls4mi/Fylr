using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fylr;

sealed partial class FylrWindow
{
    FrameworkElement BuildWindowsCursorAppearance()
    {
        var body = new StackPanel();
        var status = Text("", 13, Muted);
        status.TextTrimming = TextTrimming.None;
        status.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        body.Children.Add(status);

        var schemes = new ComboBox
        {
            DisplayMemberPath = nameof(NativeCursorScheme.Label), MinWidth = 170, MaxWidth = 380,
            Margin = new Thickness(0, 7, 0, 11), HorizontalAlignment = HorizontalAlignment.Left
        };
        AutomationProperties.SetName(schemes, "Windows cursor scheme");
        var schemeControls = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        schemes.Margin = new Thickness(0, 7, 7, 7);
        schemeControls.Children.Add(schemes);
        var saveScheme = CursorAction(schemeControls, "\uE74E", "Save scheme as");
        var deleteScheme = CursorAction(schemeControls, "\uE74D", "Delete scheme");
        body.Children.Add(schemeControls);

        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
        var roles = new ListBox
        {
            ItemsSource = WindowsCursorRoles, DisplayMemberPath = nameof(CursorRole.Label), SelectedIndex = 0,
            MaxHeight = 290, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top
        };
        AutomationProperties.SetName(roles, "Windows pointer roles");
        layout.Children.Add(roles);
        var details = new StackPanel();
        Grid.SetColumn(details, 1);
        layout.Children.Add(details);
        var picture = new Image { Width = 55, Height = 55, Stretch = Stretch.Uniform };
        var target = Pill(picture, CardSurface, 9, new Thickness(10), Edge);
        target.HorizontalAlignment = HorizontalAlignment.Left;
        target.MinWidth = 75;
        target.MinHeight = 75;
        details.Children.Add(target);
        var source = Text("", 12, Muted);
        source.TextTrimming = TextTrimming.None;
        source.TextWrapping = TextWrapping.Wrap;
        source.Margin = new Thickness(0, 7, 0, 0);
        details.Children.Add(source);
        var previewHint = Text("Move the pointer over the preview to try this cursor.", 12, Muted);
        previewHint.TextWrapping = TextWrapping.Wrap;
        previewHint.Margin = new Thickness(0, 3, 0, 8);
        details.Children.Add(previewHint);
        var roleActions = new WrapPanel();
        var browse = CursorAction(roleActions, "\uE8B7", "Browse cursor files");
        var restoreRole = CursorAction(roleActions, "\uE777", "Restore scheme cursor");
        var defaultRole = CursorAction(roleActions, "\uE73E", "Use Windows default");
        details.Children.Add(roleActions);
        body.Children.Add(layout);

        var shadow = new CheckBox { Content = "Enable pointer shadow", Margin = new Thickness(0, 13, 0, 0) };
        body.Children.Add(shadow);
        var actions = new WrapPanel { Margin = new Thickness(0, 13, 0, 0) };
        var apply = CursorAction(actions, "\uE73E", "Apply cursors");
        var refresh = CursorAction(actions, "\uE72C", "Reload from Windows");
        var undo = CursorAction(actions, "\uE7A7", "Undo last cursor change");
        body.Children.Add(actions);

        WindowsCursorProfile? baseline = null;
        CursorSetting[] draft = new CursorSetting[WindowsCursorRoles.Length];
        NativeCursorScheme? saved = null, chosen = null;
        CursorAppearanceEdit? recent = null;
        bool? savedShadow = null;
        bool editable = false, changingScheme = false;
        Cursor? hover = null;
        string? previewPath = null;
        roles.SelectionChanged += (_, _) => Update();
        schemes.SelectionChanged += (_, _) =>
        {
            if (changingScheme || schemes.SelectedItem is not NativeCursorScheme selected) return;
            chosen = selected;
            draft = (CursorSetting[])selected.Roles.Clone();
            Update();
        };
        saveScheme.Click += (_, _) => SaveScheme();
        deleteScheme.Click += (_, _) => DeleteScheme();
        shadow.Checked += (_, _) => Update();
        shadow.Unchecked += (_, _) => Update();
        browse.Click += (_, _) => Browse();
        defaultRole.Click += (_, _) =>
        {
            if (roles.SelectedIndex < 0) return;
            draft[roles.SelectedIndex] = default;
            Update();
        };
        restoreRole.Click += (_, _) =>
        {
            if (roles.SelectedIndex < 0 || chosen == null) return;
            draft[roles.SelectedIndex] = chosen.Roles[roles.SelectedIndex];
            Update();
        };
        refresh.Click += (_, _) => LoadCurrent();
        apply.Click += (_, _) => Apply();
        undo.Click += (_, _) => Undo();
        target.MouseEnter += (_, _) => PreviewOnHover();
        target.MouseLeave += (_, _) => ClearHover();
        body.Unloaded += (_, _) => ClearHover();
        LoadCurrent();
        return AppletSection("Cursor appearance", body);

        void LoadCurrent(string? message = null)
        {
            baseline = ReadWindowsCursorProfile();
            editable = baseline != null && CanChangeWindowsCursors();
            draft = baseline != null ? (CursorSetting[])baseline.Roles.Clone() : new CursorSetting[WindowsCursorRoles.Length];
            saved = new(baseline?.Name ?? "", "Current Windows pointers", -1, (CursorSetting[])draft.Clone());
            savedShadow = ReadWindowsCursorShadow();
            shadow.IsChecked = savedShadow == true;
            RefreshSchemes();
            var configuration = baseline == null ? "Windows did not provide its cursor settings." :
                baseline.Name.Length > 0 ? "Current scheme · " + baseline.Name :
                baseline.Roles.Any(role => !role.IsDefault) ? "Current scheme · Custom pointers" : "Current scheme · Windows defaults";
            status.Text = message ?? (editable || baseline == null ? configuration : configuration + "\nWindows policy manages cursor appearance.");
            Update();
        }

        void RefreshSchemes(string? selectUserScheme = null)
        {
            if (saved == null) return;
            var installed = ReadNativeCursorSchemes();
            var selected = selectUserScheme == null ? null : installed.FirstOrDefault(item =>
                item.Source == UserCursorScheme && string.Equals(item.Name, selectUserScheme, StringComparison.OrdinalIgnoreCase));
            chosen = selected ?? saved;
            if (selected != null) draft = (CursorSetting[])selected.Roles.Clone();
            changingScheme = true;
            schemes.ItemsSource = installed.Prepend(saved).ToArray();
            schemes.SelectedItem = chosen;
            changingScheme = false;
        }

        bool SelectingWholeScheme() => chosen != null && chosen != saved;

        bool HasCursorDraft() => baseline != null && (draft.Zip(baseline.Roles, SameCursorSetting).Any(same => !same) ||
            SelectingWholeScheme() && (chosen!.Name != baseline.Name || chosen.Source != baseline.Source));

        bool HasShadowDraft() => savedShadow is bool original && (shadow.IsChecked == true) != original;

        void Update()
        {
            var index = roles.SelectedIndex;
            var selected = index >= 0;
            schemes.IsEnabled = editable;
            saveScheme.IsEnabled = editable;
            deleteScheme.IsEnabled = editable && chosen?.Source == UserCursorScheme;
            shadow.IsEnabled = editable && savedShadow.HasValue;
            browse.IsEnabled = editable && selected;
            defaultRole.IsEnabled = browse.IsEnabled && !draft[index].IsDefault;
            restoreRole.IsEnabled = browse.IsEnabled && chosen != null && !SameCursorSetting(chosen.Roles[index], draft[index]);
            apply.IsEnabled = editable && (HasCursorDraft() || HasShadowDraft());
            undo.IsEnabled = editable && recent != null;
            ClearHover();
            previewPath = null;
            picture.Source = null;
            source.ToolTip = null;
            previewHint.Visibility = Visibility.Collapsed;
            if (!selected) { source.Text = "Select a pointer role."; return; }
            var current = draft[index];
            if (current.IsDefault)
            {
                picture.Source = CursorPreviewImage(null, WindowsCursorRoles[index].DefaultResource);
                source.Text = "Windows default for this role";
                return;
            }
            var file = current.FullPath();
            picture.Source = file != null ? CursorPreviewImage(file, 0) : null;
            source.Text = picture.Source == null ? "Cursor file unavailable" : Path.GetFileName(file) ?? "";
            source.ToolTip = file ?? current.Path;
            if (picture.Source == null) return;
            previewPath = file;
            previewHint.Visibility = Visibility.Visible;
            if (target.IsMouseOver) PreviewOnHover();
        }

        void Browse()
        {
            var index = roles.SelectedIndex;
            if (!editable || index < 0) return;
            var existing = draft[index].FullPath();
            var initial = existing != null ? Path.GetDirectoryName(existing) : WindowsCursorFolder();
            var path = ChoosePath("Choose a cursor", initial, ("Windows cursors", [".cur", ".ani"]));
            if (path == null) return;
            if (CursorPreviewImage(path, 0) == null)
            {
                Notify("Windows could not preview this cursor file.");
                return;
            }
            draft[index] = new(path);
            Update();
        }

        void SaveScheme()
        {
            if (!editable) return;
            var encoded = FormatUserCursorScheme(draft);
            if (encoded == null)
            {
                Notify("Windows could not encode one of these cursor paths in a named scheme.");
                return;
            }
            var name = Prompt("Save cursor scheme", "Enter a name for this cursor scheme.", "")?.Trim();
            if (string.IsNullOrEmpty(name)) return;
            if (name.Any(char.IsControl))
            {
                Notify("Use a scheme name without control characters.");
                return;
            }
            if (!SaveUserCursorScheme(name, encoded))
            {
                Notify("Windows could not save this scheme under that name.");
                return;
            }
            RefreshSchemes(name);
            Update();
            Notify("Cursor scheme saved.");
        }

        void DeleteScheme()
        {
            if (!editable || chosen is not { Source: UserCursorScheme } userScheme ||
                !ConfirmWindowsChange("Microsoft.Mouse", "Delete cursor scheme", userScheme.Name,
                    "Remove this saved cursor scheme from your Windows account?", "Delete", requiresElevation: false))
                return;
            if (!DeleteUserCursorScheme(userScheme))
            {
                Notify("Windows could not delete this scheme. It may have changed separately.");
                return;
            }
            RefreshSchemes();
            Update();
            Notify("Cursor scheme deleted.");
        }

        void Apply()
        {
            if (!editable || baseline == null) return;
            var savePointers = HasCursorDraft();
            var saveShadow = HasShadowDraft();
            if (!savePointers && !saveShadow) return;
            var whole = SelectingWholeScheme();
            for (var i = 0; savePointers && i < draft.Length; i++)
            {
                if (draft[i].IsDefault || !whole && SameCursorSetting(baseline.Roles[i], draft[i])) continue;
                if (draft[i].FullPath() is { } filename && CursorPreviewImage(filename, 0) != null) continue;
                roles.SelectedIndex = i;
                Notify("Choose an available cursor for " + WindowsCursorRoles[i].Label + " or use its Windows default.");
                return;
            }
            CursorAppearanceEdit? written = null;
            var applied = WithWindowsCursorSettings(key =>
            {
                bool? beforeShadow = null, afterShadow = null;
                if (saveShadow)
                {
                    var desired = shadow.IsChecked == true;
                    if (ReadWindowsCursorShadow() is not bool current) return false;
                    if (current != desired) { beforeShadow = current; afterShadow = desired; }
                }
                var pointerEdits = savePointers ? ComposeCursorRegistryEdits(key, baseline, draft, whole ? chosen : null, whole) : [];
                written = new(pointerEdits, beforeShadow, afterShadow);
                return ChangeCursorAppearance(key, written, undo: false);
            });
            if (!applied) { Notify("Windows could not apply the cursor changes."); return; }
            if (written != null && (written.Roles.Count > 0 || written.AppliedShadow.HasValue)) recent = written;
            LoadCurrent("Windows cursors updated.");
        }

        void Undo()
        {
            if (!editable || recent == null) return;
            if (!WithWindowsCursorSettings(key => ChangeCursorAppearance(key, recent, undo: true)))
            {
                Notify("Windows could not undo the cursor changes. Some settings may have changed separately.");
                return;
            }
            recent = null;
            LoadCurrent("The previous Windows cursor settings were restored.");
        }

        void PreviewOnHover()
        {
            if (previewPath == null || hover != null) return;
            try
            {
                hover = new Cursor(previewPath);
                target.Cursor = hover;
            }
            catch (Exception error) when (CursorPreviewFailure(error)) { }
        }

        void ClearHover()
        {
            target.Cursor = null;
            hover?.Dispose();
            hover = null;
        }
    }

    Button CursorAction(Panel group, string icon, string label)
    {
        var button = Capsule(icon, label, () => { });
        button.Margin = new Thickness(0, 0, 7, 5);
        group.Children.Add(button);
        return button;
    }

    static string WindowsCursorFolder() => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Cursors");

    static ImageSource? CursorPreviewImage(string? file, int defaultResource)
    {
        const uint imageCursor = 2, loadFromFile = 0x10, defaultSize = 0x40;
        IntPtr handle = IntPtr.Zero;
        try
        {
            if (file != null && IsCursorImagePath(file) && File.Exists(file))
                handle = LoadCursorImageFromFile(IntPtr.Zero, file, imageCursor, 0, 0, loadFromFile | defaultSize);
            else if (file == null && defaultResource != 0)
                handle = LoadCursorImageFromResource(IntPtr.Zero, (IntPtr)defaultResource, imageCursor, 0, 0, defaultSize);
            if (handle == IntPtr.Zero) return null;
            var bitmap = Imaging.CreateBitmapSourceFromHIcon(handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception error) when (CursorPreviewFailure(error)) { return null; }
        finally { if (handle != IntPtr.Zero) DestroyOwnedCursor(handle); }
    }

    static bool CursorPreviewFailure(Exception error) => CursorSettingsFailure(error) ||
        error is ArgumentException or InvalidOperationException or ExternalException or NotSupportedException;

    [DllImport("user32.dll", EntryPoint = "LoadImageW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern IntPtr LoadCursorImageFromFile(IntPtr module, string path, uint type, int width, int height, uint flags);

    [DllImport("user32.dll", EntryPoint = "LoadImageW", ExactSpelling = true)]
    static extern IntPtr LoadCursorImageFromResource(IntPtr module, IntPtr resource, uint type, int width, int height, uint flags);

    [DllImport("user32.dll", EntryPoint = "DestroyCursor", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool DestroyOwnedCursor(IntPtr cursor);
}
