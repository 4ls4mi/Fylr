using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Fylr;

static class PreferencesBackup
{
    internal const string Extension = ".fylrbackup";
    internal const string PreviousName = "preferences-before-import" + Extension;
    const string PendingName = "preferences-import-pending";
    const string ApplyingName = "preferences-import-applying";
    const string ManifestName = "preferences.json";
    const string AssetPrefix = "assets/";
    const int FormatVersion = 1;
    const int MaximumManifestBytes = 8 * 1024 * 1024;
    const long MaximumAssetBytes = 32 * 1024 * 1024;
    const long MaximumPackageBytes = 128 * 1024 * 1024;
    const int MaximumAssets = 512;

    sealed record Manifest(int Version, Preferences Settings);
    sealed record ArchiveContents(Preferences Settings, Dictionary<string, ZipArchiveEntry> Assets);
    static readonly JsonSerializerOptions BackupJson = CreateBackupOptions();

    static JsonSerializerOptions CreateBackupOptions()
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(type =>
        {
            if (type.Type != typeof(Preferences)) return;
            for (var i = type.Properties.Count - 1; i >= 0; i--)
            {
                if (type.Properties[i].Name is nameof(Preferences.Recent) or nameof(Preferences.PreviousTabs)
                    or nameof(Preferences.PreviousActiveTab) or nameof(Preferences.WindowLayouts) or nameof(Preferences.LastNotifiedUpdate)
                    or nameof(Preferences.LastUpdateAttempt) or nameof(Preferences.SplitWorkspace) or nameof(Preferences.PickerWindows)
                    or nameof(Preferences.WindowsReplacementEnabled) or nameof(Preferences.UseFylrForOpenDialogs)
                    or nameof(Preferences.ReplaceWindowsFileDialogs) or nameof(Preferences.OpenDesktopRecycleBinInFylr)
                    or nameof(Preferences.OpenNetworkConnectionsInFylr)) type.Properties.RemoveAt(i);
            }
        });
        return new JsonSerializerOptions
        {
            TypeInfoResolver = resolver, WriteIndented = true, MaxDepth = 12,
            RespectNullableAnnotations = true, AllowDuplicateProperties = false
        };
    }

    internal static Preferences Snapshot(Preferences settings)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(settings, BackupJson);
        if (bytes.Length > MaximumManifestBytes) throw new InvalidDataException("There are too many settings to export.");
        var snapshot = JsonSerializer.Deserialize<Preferences>(bytes, BackupJson)!;
        snapshot.LastWindowLayout = snapshot.LastWindowLayout is { IsUsable: true } layout ? layout with { Target = null } : null;
        return snapshot;
    }

    internal static string PreviousPath(string profile) => Path.Combine(profile, PreviousName);
    internal static bool IsPending(string profile) => File.Exists(Path.Combine(profile, PendingName));
    internal static void Cancel(string profile) => File.Delete(Path.Combine(profile, PendingName));

    internal static void Export(string target, string profile, Preferences snapshot, bool overwrite = false)
    {
        var assets = new Dictionary<string, string>(StringComparer.Ordinal);
        UpdateAssetPaths(snapshot, (path, category) =>
        {
            if (!Path.IsPathFullyQualified(path) ||
                !SamePath(Path.GetDirectoryName(path), Path.Combine(profile, category))) return path;

            var name = AssetPrefix + category + "/" + Path.GetFileName(path).ToLowerInvariant();
            if (!IsAssetName(name, category) || !File.Exists(path)) return path;
            if (IsReparsePoint(path) || IsReparsePoint(Path.GetDirectoryName(path)!)) return path;
            assets.TryAdd(name, path);
            return name;
        });

        byte[] manifest = JsonSerializer.SerializeToUtf8Bytes(new Manifest(FormatVersion, snapshot), BackupJson);
        if (manifest.Length > MaximumManifestBytes || assets.Count > MaximumAssets)
            throw new InvalidDataException("There are too many settings or custom assets to export.");

        WriteAtomically(target, overwrite, file =>
        {
            long total = manifest.LongLength;
            using var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true);
            using (var entry = zip.CreateEntry(ManifestName).Open()) entry.Write(manifest);
            foreach (var (name, path) in assets)
            {
                using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                var length = source.Length;
                total += length;
                if (length is < 1 or > MaximumAssetBytes || total > MaximumPackageBytes)
                    throw new InvalidDataException("The custom assets are too large for one backup.");
                using var entry = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
                CopyExactly(source, entry, length);
            }
        });
    }

    internal static void Schedule(string source, string profile)
    {
        Directory.CreateDirectory(profile);
        WriteAtomically(Path.Combine(profile, PendingName), overwrite: true, file =>
        {
            using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
            CheckPackageSize(input);
            CopyExactly(input, file, input.Length);
            file.Position = 0;
            using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
            var contents = ReadArchive(zip);
            foreach (var entry in contents.Assets.Values)
            {
                using var data = entry.Open();
                CopyExactly(data, Stream.Null, entry.Length);
            }
        });
    }

    internal static string? ApplyScheduled(string profile, string settingsFile)
    {
        var pending = Path.Combine(profile, PendingName);
        var applying = Path.Combine(profile, ApplyingName);
        if (!File.Exists(pending))
            return File.Exists(applying) ? "The last import was interrupted. Choose the backup again or restore the previous preferences." : null;

        // Claim the pending file before writing preferences so an interrupted restart cannot replay the import.
        var createdAssets = new List<string>();
        try
        {
            File.Move(pending, applying, overwrite: true);
            using (var file = new FileStream(applying, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                CheckPackageSize(file);
                using var zip = new ZipArchive(file, ZipArchiveMode.Read);
                var contents = ReadArchive(zip);
                var current = ReadCurrentSettings(settingsFile);
                RestoreRuntimeState(contents.Settings, current);
                var restored = new Dictionary<string, string>(StringComparer.Ordinal);
                UpdateAssetPaths(contents.Settings, (path, category) =>
                {
                    if (!contents.Assets.TryGetValue(path, out var entry)) return path;
                    if (restored.TryGetValue(path, out var destination)) return destination;
                    var folder = Path.Combine(profile, category);
                    Directory.CreateDirectory(folder);
                    if (IsReparsePoint(folder)) throw new IOException("A custom asset folder is redirected.");
                    destination = Path.Combine(folder, Guid.NewGuid().ToString("N") + Path.GetExtension(path));
                    using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    createdAssets.Add(destination);
                    using var source = entry.Open();
                    CopyExactly(source, output, entry.Length);
                    restored.Add(path, destination);
                    return destination;
                });

                WriteAtomically(settingsFile, overwrite: true, target =>
                {
                    JsonSerializer.Serialize(target, contents.Settings, new JsonSerializerOptions { WriteIndented = true });
                    Export(PreviousPath(profile), profile, Snapshot(current), overwrite: true);
                });
            }
        }
        catch (Exception error) when (IsFileError(error))
        {
            foreach (var asset in createdAssets) TryDelete(asset);
            return $"Preferences could not be imported. {error.Message}";
        }
        TryDelete(applying);
        return "Preferences imported. The previous preferences are available to restore.";
    }

    static Preferences ReadCurrentSettings(string path)
    {
        if (!File.Exists(path)) return new Preferences();
        using var current = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return JsonSerializer.Deserialize<Preferences>(current) ?? throw new InvalidDataException("The current preferences cannot be read.");
    }

    static void RestoreRuntimeState(Preferences target, Preferences current)
    {
        target.Recent = current.Recent;
        target.PreviousTabs = current.PreviousTabs;
        target.PreviousActiveTab = current.PreviousActiveTab;
        target.WindowLayouts = current.WindowLayouts;
        target.LastNotifiedUpdate = current.LastNotifiedUpdate;
        target.LastUpdateAttempt = current.LastUpdateAttempt;
        target.WindowsReplacementEnabled = current.WindowsReplacementEnabled;
        target.UseFylrForOpenDialogs = current.UseFylrForOpenDialogs;
        target.ReplaceWindowsFileDialogs = current.ReplaceWindowsFileDialogs;
        target.OpenDesktopRecycleBinInFylr = current.OpenDesktopRecycleBinInFylr;
        target.OpenNetworkConnectionsInFylr = current.OpenNetworkConnectionsInFylr;
    }

    static ArchiveContents ReadArchive(ZipArchive zip)
    {
        if (zip.Entries.Count is < 1 or > MaximumAssets + 1) throw new InvalidDataException("The backup has an invalid file list.");
        var assets = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        ZipArchiveEntry? manifest = null;
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            if (entry.Length < 1 || entry.Length > MaximumAssetBytes || entry.Length > MaximumPackageBytes - total)
                throw new InvalidDataException("A file in the backup exceeds the size limit.");
            total += entry.Length;
            if (entry.FullName == ManifestName && manifest == null && entry.Length <= MaximumManifestBytes)
                manifest = entry;
            else if (!IsAssetName(entry.FullName) || !assets.TryAdd(entry.FullName, entry))
                throw new InvalidDataException("The backup contains an unexpected or duplicate file.");
        }
        if (manifest == null) throw new InvalidDataException("This file does not contain Fylr preferences.");
        using var source = manifest.Open();
        using var data = new MemoryStream((int)manifest.Length);
        CopyExactly(source, data, manifest.Length);
        var document = JsonSerializer.Deserialize<Manifest>(data.GetBuffer().AsSpan(0, (int)data.Length), BackupJson);
        if (document is not { Version: FormatVersion, Settings: { } settings })
            throw new InvalidDataException("This Fylr backup version is unsupported.");
        if (!Enum.IsDefined(settings.UpdateNotifications) || settings.Icons.Values.Any(string.IsNullOrWhiteSpace) ||
            settings.Layouts.Values.Any(string.IsNullOrWhiteSpace) || settings.Tags.Values.Any(value => value == null) ||
            settings.Workspaces.Values.Any(value => value == null) || settings.Favorites.Any(string.IsNullOrWhiteSpace) ||
            settings.SearchExclusions.Any(value => value == null) ||
            settings.LastWindowLayout is { IsUsable: false } or { Target: not null })
            throw new InvalidDataException("The backup contains an invalid setting.");

        var referenced = new HashSet<string>(StringComparer.Ordinal);
        UpdateAssetPaths(settings, (path, category) =>
        {
            if (path.StartsWith(AssetPrefix, StringComparison.Ordinal))
            {
                if (!IsAssetName(path, category) || !assets.ContainsKey(path))
                    throw new InvalidDataException("A custom asset referenced by the backup is missing or invalid.");
                referenced.Add(path);
            }
            else if (path.Length > 0 && (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\.\", StringComparison.Ordinal)
                || path.StartsWith(@"\\?\", StringComparison.Ordinal)))
                throw new InvalidDataException("A custom asset reference is not a valid file path.");
            return path;
        });
        if (referenced.Count != assets.Count) throw new InvalidDataException("The backup contains unreferenced files.");
        return new ArchiveContents(settings, assets);
    }

    static void UpdateAssetPaths(Preferences settings, Func<string, string, string> transform)
    {
        settings.Background = transform(settings.Background, "background");
        settings.HomeBanner = transform(settings.HomeBanner, "banner");
        foreach (var key in settings.Icons.Keys.ToArray()) settings.Icons[key] = transform(settings.Icons[key], "icons");
        settings.Font = TransformFont(settings.Font);
        if (settings.AppearanceBeforeDefault is { } saved)
        {
            if (!saved.IsRestorable) throw new InvalidDataException("The saved appearance is incomplete.");
            settings.AppearanceBeforeDefault = saved with
            {
                Icons = saved.Icons.ToDictionary(pair => pair.Key, pair => transform(pair.Value, "icons"), StringComparer.OrdinalIgnoreCase),
                Media = saved.Media with
                {
                    Background = transform(saved.Media.Background, "background"),
                    HomeBanner = transform(saved.Media.HomeBanner, "banner")
                },
                Text = saved.Text with { Font = TransformFont(saved.Text.Font) }
            };
        }

        string TransformFont(string font)
        {
            if (font.StartsWith("system|", StringComparison.Ordinal)) return font;
            var separator = font.IndexOf('|');
            return separator > 0 ? transform(font[..separator], "fonts") + font[separator..] : font;
        }
    }

    static bool IsAssetName(string value, string? expectedCategory = null)
    {
        var parts = value.Split('/');
        if (parts.Length != 3 || parts[0] != "assets" || (expectedCategory != null && parts[1] != expectedCategory)) return false;
        var extension = Path.GetExtension(parts[2]);
        if (parts[2].Length != 32 + extension.Length || !Guid.TryParseExact(parts[2][..32], "N", out _)) return false;
        return parts[1] switch
        {
            "fonts" => extension is ".otf" or ".ttf",
            "icons" => extension is ".ico" or ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp",
            "background" or "banner" => extension is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".gif" or ".tif" or ".tiff"
                or ".webp" or ".ico" or ".mp4" or ".wmv" or ".avi" or ".mov" or ".m4v" or ".mpg" or ".mkv" or ".webm",
            _ => false
        };
    }

    static bool SamePath(string? first, string second) => first != null &&
        string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase);

    static bool IsReparsePoint(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    static void CheckPackageSize(Stream input)
    {
        if (input.Length is < 1 or > MaximumPackageBytes + MaximumManifestBytes)
            throw new InvalidDataException("The Fylr backup exceeds the size limit.");
    }

    static void CopyExactly(Stream source, Stream destination, long length)
    {
        var buffer = new byte[81920];
        while (length > 0)
        {
            var count = source.Read(buffer, 0, (int)Math.Min(length, buffer.Length));
            if (count == 0) throw new InvalidDataException("The backup or source file is incomplete.");
            destination.Write(buffer, 0, count);
            length -= count;
        }
        if (source.ReadByte() != -1) throw new InvalidDataException("The backup or source file changed while reading.");
    }

    static void WriteAtomically(string path, bool overwrite, Action<FileStream> write)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, ".fylr-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                write(file);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite);
        }
        finally { TryDelete(temporary); }
    }

    static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    internal static bool IsFileError(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException or
        JsonException or ArgumentException or NotSupportedException or System.Security.SecurityException;
}
