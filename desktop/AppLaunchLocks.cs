using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace Fylr;

sealed class AppLaunchLocks(string storePath)
{
    const int Iterations = 600_000;
    static readonly object Gate = new();

    internal sealed record PasswordHash(byte[] Salt, byte[] Digest)
    {
        internal bool Matches(string password)
        {
            var candidate = Rfc2898DeriveBytes.Pbkdf2(password, Salt, Iterations, HashAlgorithmName.SHA256, 32);
            try { return CryptographicOperations.FixedTimeEquals(candidate, Digest); }
            finally { CryptographicOperations.ZeroMemory(candidate); }
        }
    }

    internal PasswordHash? Get(string executable)
    {
        lock (Gate) return Load().GetValueOrDefault(Path.GetFullPath(executable));
    }

    internal void Enable(string executable, string password)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = new PasswordHash(salt, Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32));
        lock (Gate)
        {
            var entries = Load();
            if (!entries.TryAdd(Path.GetFullPath(executable), hash))
                throw new InvalidOperationException("This app already requires a password in Fylr.");
            Save(entries);
        }
    }

    internal bool Remove(string executable, string password)
    {
        lock (Gate)
        {
            var entries = Load();
            var path = Path.GetFullPath(executable);
            if (!entries.TryGetValue(path, out var current) || !current.Matches(password)) return false;
            entries.Remove(path);
            Save(entries);
            return true;
        }
    }

    Dictionary<string, PasswordHash> Load()
    {
        var entries = new Dictionary<string, PasswordHash>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, PasswordHash>? stored;
        try
        {
            using var file = new FileStream(storePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            stored = JsonSerializer.Deserialize<Dictionary<string, PasswordHash>>(file);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return entries; }
        if (stored == null) throw new InvalidDataException("Fylr's app password settings could not be read.");
        foreach (var (path, hash) in stored)
        {
            if (!Path.IsPathFullyQualified(path) || hash?.Salt?.Length != 16 || hash.Digest?.Length != 32 || !entries.TryAdd(path, hash))
                throw new InvalidDataException("Fylr's app password settings could not be read.");
        }
        return entries;
    }

    void Save(Dictionary<string, PasswordHash> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(storePath)!);
        var pending = storePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, entries);
                file.Flush(flushToDisk: true);
            }
            File.Move(pending, storePath, overwrite: true);
        }
        finally
        {
            File.Delete(pending);
        }
    }
}
