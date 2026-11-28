using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace Fylr;

sealed partial class FylrWindow
{
    const string CursorRegistryPath = @"Control Panel\Cursors";
    const string InstalledCursorSchemes = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Control Panel\Cursors\Schemes";
    const string CursorSchemeSource = "Scheme Source";
    const uint ReloadSystemCursors = 0x0057, BroadcastCursorChange = 2;
    const uint ReadCursorShadow = 0x101A, SetCursorShadow = 0x101B;
    const int UserCursorScheme = 1, MachineCursorScheme = 2;
    static readonly CursorRole[] WindowsCursorRoles =
    [
        new("Arrow", "Normal select", 32512), new("Help", "Help select", 32651),
        new("AppStarting", "Working in background", 32650), new("Wait", "Busy", 32514),
        new("Crosshair", "Precision select", 32515), new("IBeam", "Text select", 32513),
        new("NWPen", "Handwriting", 0), new("No", "Unavailable", 32648),
        new("SizeNS", "Vertical resize", 32645), new("SizeWE", "Horizontal resize", 32644),
        new("SizeNWSE", "Diagonal resize (top left)", 32642), new("SizeNESW", "Diagonal resize (top right)", 32643),
        new("SizeAll", "Move", 32646), new("UpArrow", "Alternate select", 32516),
        new("Hand", "Link select", 32649), new("Pin", "Location select", 32671),
        new("Person", "Person select", 32672)
    ];

    sealed record CursorRole(string Key, string Label, int DefaultResource);
    readonly record struct CursorSetting(string Path, bool Expand = false)
    {
        public bool IsDefault => string.IsNullOrEmpty(Path);

        public string? FullPath()
        {
            if (IsDefault) return null;
            var value = Expand ? Environment.ExpandEnvironmentVariables(Path) : Path;
            if (value.IndexOf('\0') >= 0) return null;
            if (System.IO.Path.IsPathFullyQualified(value)) return value;
            // Some installed schemes refer to a file by name in the Windows Cursors folder.
            return System.IO.Path.GetFileName(value) == value ? System.IO.Path.Combine(WindowsCursorFolder(), value) : null;
        }
    }

    sealed record NativeCursorScheme(string Name, string Label, int Source, CursorSetting[] Roles)
    {
        public string? StoredData { get; init; }
    }
    sealed record WindowsCursorProfile(string Name, int Source, CursorSetting[] Roles);

    readonly record struct CursorRegistryValue(object? Data, RegistryValueKind Kind)
    {
        public static CursorRegistryValue Read(RegistryKey key, string name)
        {
            var data = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            return data == null ? default : new(data, key.GetValueKind(name));
        }

        public void Write(RegistryKey key, string name)
        {
            if (Data == null) key.DeleteValue(name, false);
            else key.SetValue(name, Data, Kind);
        }
    }

    sealed record CursorRegistryEdit(string Name, CursorRegistryValue Previous, CursorRegistryValue Applied);
    sealed record CursorAppearanceEdit(IReadOnlyList<CursorRegistryEdit> Roles, bool? PreviousShadow, bool? AppliedShadow);

    static bool CanChangeWindowsCursors()
    {
        const string policy = @"Software\Policies\Microsoft\Windows\Personalization";
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(policy);
            return key?.GetValue("NoChangingMousePointers") is not 1;
        }
        catch (Exception error) when (CursorSettingsFailure(error)) { return false; }
    }

    static WindowsCursorProfile? ReadWindowsCursorProfile()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(CursorRegistryPath);
            return ReadWindowsCursorProfile(key);
        }
        catch (Exception error) when (CursorSettingsFailure(error)) { return null; }
    }

    static WindowsCursorProfile ReadWindowsCursorProfile(RegistryKey? key)
    {
        var roles = new CursorSetting[WindowsCursorRoles.Length];
        if (key == null) return new("", 0, roles);
        for (var i = 0; i < roles.Length; i++)
        {
            var value = CursorRegistryValue.Read(key, WindowsCursorRoles[i].Key);
            roles[i] = new(value.Data as string ?? "", value.Kind == RegistryValueKind.ExpandString);
        }
        return new(key.GetValue("") as string ?? "", key.GetValue(CursorSchemeSource) as int? ?? 0, roles);
    }

    static IReadOnlyList<NativeCursorScheme> ReadNativeCursorSchemes()
    {
        var choices = new List<NativeCursorScheme>
        {
            new("", "Windows defaults", 0, new CursorSetting[WindowsCursorRoles.Length])
        };
        AddInstalled(Registry.CurrentUser, CursorRegistryPath + @"\Schemes", UserCursorScheme);
        AddInstalled(Registry.LocalMachine, InstalledCursorSchemes, MachineCursorScheme);
        return choices;

        void AddInstalled(RegistryKey root, string location, int source)
        {
            try
            {
                using var key = root.OpenSubKey(location);
                if (key == null) return;
                foreach (var name in key.GetValueNames().OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase))
                {
                    if (name.Length == 0 || key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string value ||
                        ParseCursorScheme(value) is not { } roles) continue;
                    var label = source == UserCursorScheme ? name + " (user scheme)" : name;
                    choices.Add(new(name, label, source, roles) { StoredData = value });
                }
            }
            catch (Exception error) when (CursorSettingsFailure(error)) { }
        }
    }

    static CursorSetting[]? ParseCursorScheme(string value)
    {
        // Windows stores the first 15 pointer roles in older schemes and adds Pin and Person in newer schemes.
        // Built-in schemes may append a localized name pointer and its resource ID.
        var fields = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < value.Length; i++)
        {
            var character = value[i];
            if (character == '"')
            {
                if (quoted && i + 1 < value.Length && value[i + 1] == '"') { field.Append('"'); i++; }
                else quoted = !quoted;
            }
            else if (character == ',' && !quoted) { fields.Add(field.ToString().Trim()); field.Clear(); }
            else field.Append(character);
        }
        if (quoted) return null;
        fields.Add(field.ToString().Trim());
        var last = fields.Count - 1;
        if (last >= 16 && fields[last - 1].StartsWith('@') && int.TryParse(fields[last], out _))
            fields.RemoveRange(last - 1, 2);
        if (fields.Count < 15 || fields.Count > WindowsCursorRoles.Length) return null;
        var roles = new CursorSetting[WindowsCursorRoles.Length];
        for (var i = 0; i < fields.Count; i++)
        {
            if (fields[i].Length == 0) continue;
            if (!IsCursorImagePath(fields[i])) return null;
            roles[i] = new(fields[i], true);
        }
        return roles;
    }

    static bool IsCursorImagePath(string path) => Path.GetExtension(path).ToLowerInvariant() is ".cur" or ".ani";

    static string? FormatUserCursorScheme(CursorSetting[] roles)
    {
        var fields = new string[WindowsCursorRoles.Length];
        for (var index = 0; index < fields.Length; index++)
        {
            var role = roles[index];
            var path = role.Path ?? "";
            // A Windows registry cursor scheme uses commas as separators. An ambiguous path can
            // still be applied to an individual role without storing it in a named scheme.
            if (path.Contains(',') || path.Contains('"') || path.Any(char.IsControl) || !role.IsDefault && !IsCursorImagePath(path) ||
                !role.Expand && Environment.ExpandEnvironmentVariables(path) != path) return null;
            fields[index] = path;
        }
        return string.Join(',', fields);
    }

    static bool SaveUserCursorScheme(string name, string value)
    {
        return WithWindowsCursorSettings(cursorKey =>
        {
            using var machine = Registry.LocalMachine.OpenSubKey(InstalledCursorSchemes);
            if (machine?.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase) == true) return false;
            using var schemes = cursorKey.CreateSubKey("Schemes");
            if (schemes.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase)) return false;
            schemes.SetValue(name, value, RegistryValueKind.ExpandString);
            return true;
        });
    }

    static bool CanDeleteCursorScheme(NativeCursorScheme? selected, string? current) =>
        selected is { Source: UserCursorScheme, StoredData: not null } &&
        string.Equals(selected.StoredData, current, StringComparison.Ordinal);

    static bool DeleteUserCursorScheme(NativeCursorScheme selected)
    {
        if (selected.Source != UserCursorScheme) return false;
        return WithWindowsCursorSettings(cursorKey =>
        {
            using var schemes = cursorKey.OpenSubKey("Schemes", writable: true);
            var current = schemes?.GetValue(selected.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            if (schemes == null || !CanDeleteCursorScheme(selected, current)) return false;
            schemes.DeleteValue(selected.Name);
            return true;
        });
    }

    static bool SameCursorSetting(CursorSetting left, CursorSetting right) => left.IsDefault && right.IsDefault ||
        left.Expand == right.Expand && string.Equals(left.Path, right.Path, StringComparison.OrdinalIgnoreCase);

    static List<CursorRegistryEdit> ComposeCursorRegistryEdits(RegistryKey key, WindowsCursorProfile baseline,
        CursorSetting[] draft, NativeCursorScheme? scheme, bool wholeScheme)
    {
        var changes = new List<CursorRegistryEdit>();
        var matchesScheme = scheme != null && scheme.Roles.Zip(draft, SameCursorSetting).All(same => same);
        for (var i = 0; i < draft.Length; i++)
        {
            if (!wholeScheme && SameCursorSetting(baseline.Roles[i], draft[i])) continue;
            var selected = draft[i];
            Add(WindowsCursorRoles[i].Key, new(selected.Path ?? "", selected.Expand || selected.IsDefault
                ? RegistryValueKind.ExpandString : RegistryValueKind.String));
        }
        Add("", new(matchesScheme ? scheme!.Name : "", RegistryValueKind.String));
        Add(CursorSchemeSource, new(matchesScheme ? scheme!.Source : 0, RegistryValueKind.DWord));
        return changes;

        void Add(string name, CursorRegistryValue value)
        {
            var existing = CursorRegistryValue.Read(key, name);
            if (existing != value) changes.Add(new(name, existing, value));
        }
    }

    static bool ChangeCursorRegistry(RegistryKey key, IReadOnlyList<CursorRegistryEdit> changes, bool undo, Func<bool> reload)
    {
        return ChangeCursorValues(changes, undo, reload,
            name => CursorRegistryValue.Read(key, name), (name, value) => value.Write(key, name));
    }

    static bool? ReadWindowsCursorShadow() => ReadSystemUInt(ReadCursorShadow) is uint value ? value != 0 : null;

    static bool UpdateWindowsCursorShadow(bool enabled) =>
        WriteSystemParameter(SetCursorShadow, 0, enabled ? (IntPtr)1 : IntPtr.Zero, PersistAndBroadcastSetting);

    static bool ChangeCursorAppearance(RegistryKey key, CursorAppearanceEdit change, bool undo) =>
        ChangeCursorAppearance(change, undo, ReadWindowsCursorShadow, UpdateWindowsCursorShadow,
            reverse => ChangeCursorRegistry(key, change.Roles, reverse, RefreshSystemCursorImages));

    static bool ChangeCursorAppearance(CursorAppearanceEdit change, bool undo, Func<bool?> readShadow,
        Func<bool, bool> writeShadow, Func<bool, bool> writeRoles)
    {
        var before = undo ? change.AppliedShadow : change.PreviousShadow;
        var next = undo ? change.PreviousShadow : change.AppliedShadow;
        if (next.HasValue && readShadow() != before) return false;
        if (!writeRoles(undo)) return false;
        if (!next.HasValue || writeShadow(next.Value)) return true;
        writeRoles(!undo);
        return false;
    }

    static bool ChangeCursorValues(IReadOnlyList<CursorRegistryEdit> changes, bool undo, Func<bool> reload,
        Func<string, CursorRegistryValue> read, Action<string, CursorRegistryValue> write)
    {
        if (changes.Count == 0) return true;
        if (undo && changes.Any(change => read(change.Name) != change.Applied)) return false;
        var written = 0;
        try
        {
            for (; written < changes.Count; written++)
            {
                var change = changes[written];
                write(change.Name, undo ? change.Previous : change.Applied);
            }
            if (reload()) return true;
        }
        catch (Exception error) when (CursorSettingsFailure(error)) { }

        // Keep Windows's previous running configuration when a write or cursor reload fails.
        for (var i = written - 1; i >= 0; i--)
        {
            var change = changes[i];
            try { write(change.Name, undo ? change.Applied : change.Previous); }
            catch (Exception error) when (CursorSettingsFailure(error)) { }
        }
        if (written != 0) reload();
        return false;
    }

    static bool WithWindowsCursorSettings(Func<RegistryKey, bool> save)
    {
        try
        {
            using var mutex = new Mutex(false, @"Local\Fylr.WindowsCursorSettings");
            bool locked;
            try { locked = mutex.WaitOne(TimeSpan.FromSeconds(3)); }
            catch (AbandonedMutexException) { locked = true; }
            if (!locked) return false;
            try
            {
                if (!CanChangeWindowsCursors()) return false;
                using var key = Registry.CurrentUser.CreateSubKey(CursorRegistryPath);
                return save(key);
            }
            finally { mutex.ReleaseMutex(); }
        }
        catch (Exception error) when (CursorSettingsFailure(error)) { return false; }
    }

    static bool RefreshSystemCursorImages() => WriteSystemParameter(ReloadSystemCursors, 0, IntPtr.Zero, BroadcastCursorChange);

    static bool CursorSettingsFailure(Exception error) => error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException;
}
