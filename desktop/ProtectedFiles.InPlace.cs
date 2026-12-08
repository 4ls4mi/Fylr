using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Fylr;

internal static partial class ProtectedFiles
{
    const string TransactionPrefix = ".fylr-lock-transaction-";
    const string JournalVersion = "FYLR-LOCK-RECOVERY-1";
    const int NoMoreStreams = 38;
    const FileAttributes PreservedAttributes = FileAttributes.ReadOnly | FileAttributes.Hidden |
        FileAttributes.Archive | FileAttributes.System | FileAttributes.NotContentIndexed;
    const FileAttributes EligibleAttributes = PreservedAttributes | FileAttributes.Normal | FileAttributes.Directory;

    internal sealed record InterruptedLock(string Path, string RecoveryFolder, bool OriginalPathOccupied);

    internal static bool IsLocked(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                return false;
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return AuthenticatedStream.IsInPlaceArchive(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    internal static string LockInPlace(string path, string password, CancellationToken cancellationToken = default) =>
        ChangeInPlace(path, password, locking: true, cancellationToken);

    internal static string UnlockInPlace(string path, string password, CancellationToken cancellationToken = default) =>
        ChangeInPlace(path, password, locking: false, cancellationToken);

    static string ChangeInPlace(string path, string password, bool locking, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        cancellationToken.ThrowIfCancellationRequested();
        var full = SafeFullPath(path);
        var parent = ParentDirectory(full);
        return WithPathLock(full, () =>
        {
            CheckAncestors(parent);
            RecoverPending(full, password, cancellationToken);
            var attributes = CheckAncestors(full);
            var wasDirectory = attributes.HasFlag(FileAttributes.Directory);
            if (locking && IsLocked(full)) throw new IOException("This item already has password protection.");
            if (!locking && !IsLocked(full)) throw new InvalidDataException("This item is not a Fylr in-place lock.");
            // Authentication happens before an unlock moves the encrypted original or creates plaintext staging.
            if (!locking) VerifyArchive(full, password, cancellationToken);

            var transaction = CreateTransaction(parent, Path.GetFileName(full), locking);
            var moved = false;
            var published = false;
            try
            {
                MoveItem(full, transaction.Original, wasDirectory);
                moved = true;
                var hidden = CheckEntry(transaction.Original).HasFlag(FileAttributes.Hidden);
                bool restoredDirectory;
                if (locking)
                {
                    WriteInPlaceArchive(transaction, password, cancellationToken);
                    VerifyArchive(transaction.Replacement, password, cancellationToken);
                    restoredDirectory = false;
                }
                else
                    restoredDirectory = ExtractInPlaceArchive(transaction, password, cancellationToken);

                // The envelope carries visibility while locked. Its latest Hidden bit overrides the old
                // visibility on the root during unlock, while the rest of the authenticated attributes remain.
                SetInPlaceHidden(transaction.Replacement, hidden);
                cancellationToken.ThrowIfCancellationRequested();
                WriteJournalValue(transaction.Receipt, FileIdentity(transaction.Replacement, restoredDirectory));
                MoveItem(transaction.Replacement, full, restoredDirectory);
                published = true;
                if (locking) RemoveArchivedOriginal(transaction.Original, full, password);
                RemoveTransaction(transaction, removeOriginal: !locking);
                return full;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
                                              CryptographicException or OperationCanceledException or Win32Exception)
            {
                if (published)
                    throw new IOException("The item was replaced but Fylr could not remove the recovery data in " + transaction.Folder + ".", error);
                try
                {
                    if (moved) MoveItem(transaction.Original, full, wasDirectory);
                    RemoveTransaction(transaction);
                }
                catch (Exception restoreError) when (restoreError is IOException or UnauthorizedAccessException or Win32Exception)
                {
                    throw new IOException("Fylr could not restore the original path. The recovery data is in " + transaction.Folder + ".",
                        new AggregateException(error, restoreError));
                }
                throw;
            }
        });
    }

    static void SetInPlaceHidden(string path, bool hidden)
    {
        var attributes = CheckEntry(path);
        if (attributes.HasFlag(FileAttributes.Hidden) == hidden) return;
        var changed = attributes & ~(FileAttributes.Hidden | FileAttributes.Normal);
        if (hidden) changed |= FileAttributes.Hidden;
        File.SetAttributes(path, changed == 0 ? FileAttributes.Normal : changed);
    }

    static void WriteInPlaceArchive(LockTransaction transaction, string password, CancellationToken cancellationToken)
    {
        using var file = new FileStream(transaction.Replacement, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var encrypted = new AuthenticatedStream(file, password, writing: true, cancellationToken, inPlace: true);
        using var writer = new BinaryWriter(encrypted, NameEncoding, leaveOpen: true);
        WriteEntries(transaction.Original, writer, cancellationToken, transaction.Name);
        encrypted.Complete();
        file.Flush(flushToDisk: true);
    }

    static bool ExtractInPlaceArchive(LockTransaction transaction, string password, CancellationToken cancellationToken)
    {
        using var file = OpenSource(transaction.Original);
        using var authenticated = new AuthenticatedStream(file, password, writing: false, cancellationToken);
        using var reader = new BinaryReader(authenticated, NameEncoding, leaveOpen: true);
        try
        {
            var item = ReadRoot(reader, inPlace: true);
            var isDirectory = item.Type == Entry.Directory;
            if (isDirectory)
            {
                Directory.CreateDirectory(transaction.Replacement);
                ReadDirectory(reader, transaction.Replacement, cancellationToken, item.Metadata, inPlace: true);
            }
            else
            {
                using (var restored = new FileStream(transaction.Replacement, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    ReadFile(reader, restored, cancellationToken);
                    restored.Flush(flushToDisk: true);
                }
                item.Metadata?.Restore(transaction.Replacement);
            }
            FinishReading(reader);
            return isDirectory;
        }
        catch (Exception error) when (error is EndOfStreamException or System.Text.DecoderFallbackException)
        {
            throw new InvalidDataException(InvalidContent, error);
        }
    }

    static void VerifyArchive(string path, string password, CancellationToken cancellationToken)
    {
        using var file = OpenSource(path);
        VerifyArchive(file, password, cancellationToken);
    }

    static void VerifyArchive(Stream file, string password, CancellationToken cancellationToken)
    {
        using var authenticated = new AuthenticatedStream(file, password, writing: false, cancellationToken);
        if (!authenticated.InPlaceFormat) throw new InvalidDataException("This item is not a Fylr in-place lock.");
        var buffer = new byte[TransferSize];
        try { while (authenticated.Read(buffer) != 0) { } }
        finally { CryptographicOperations.ZeroMemory(buffer); }
    }

    static void MoveItem(string source, string destination, bool directory)
    {
        if (directory) Directory.Move(source, destination);
        else File.Move(source, destination, overwrite: false);
    }

    internal static IReadOnlyList<InterruptedLock> GetInterruptedTransactions(string directory)
    {
        var parent = SafeFullPath(directory);
        CheckAncestors(parent);
        var pending = new List<InterruptedLock>();
        foreach (var transaction in ReadTransactions(parent))
        {
            var full = Path.Combine(parent, transaction.Name);
            if (!Path.Exists(transaction.Original) && !Path.Exists(transaction.Replacement)) continue;
            pending.Add(new(full, transaction.Folder, Path.Exists(full)));
        }
        return pending;
    }

    internal static string RecoverInterrupted(string path, string? password = null, CancellationToken cancellationToken = default)
    {
        var full = SafeFullPath(path);
        return WithPathLock(full, () =>
        {
            CheckAncestors(ParentDirectory(full));
            RecoverPending(full, password, cancellationToken);
            return full;
        });
    }

    static void RecoverPending(string path, string? password, CancellationToken cancellationToken)
    {
        var name = Path.GetFileName(path);
        foreach (var transaction in ReadTransactions(ParentDirectory(path)))
        {
            if (!string.Equals(transaction.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            cancellationToken.ThrowIfCancellationRequested();
            if (!Path.Exists(transaction.Original))
            {
                if (Path.Exists(path)) RemoveTransaction(transaction, removeOriginal: false);
                else throw new IOException("The original path is missing. Check the recovery data in " + transaction.Folder + ".");
                continue;
            }
            var old = CheckEntry(transaction.Original);
            if (!Path.Exists(path))
            {
                MoveItem(transaction.Original, path, old.HasFlag(FileAttributes.Directory));
                RemoveTransaction(transaction);
                continue;
            }

            // The successful rename keeps the staged item's file ID. A different item at the path is a collision.
            var current = CheckEntry(path);
            var expected = ReadSmallText(transaction.Receipt);
            if (expected != null && expected == FileIdentity(path, current.HasFlag(FileAttributes.Directory)))
            {
                if (transaction.Locking)
                {
                    if (string.IsNullOrEmpty(password))
                        throw new IOException("Enter the password to verify the protected copy and finish the interrupted lock.");
                    RemoveArchivedOriginal(transaction.Original, path, password, cancellationToken);
                }
                RemoveTransaction(transaction, removeOriginal: !transaction.Locking);
                continue;
            }

            throw new IOException("Another item occupies the original path. The recovery data is in " + transaction.Folder + ".");
        }
    }

    sealed record LockTransaction(string Folder, string Name, bool Locking)
    {
        public string Journal => Path.Combine(Folder, "recover.txt");
        public string Original => Path.Combine(Folder, "original");
        public string Replacement => Path.Combine(Folder, "replacement");
        public string Receipt => Path.Combine(Folder, "publish.txt");
    }

    static LockTransaction CreateTransaction(string parent, string name, bool locking)
    {
        var folder = Path.Combine(parent, TransactionPrefix + Guid.NewGuid().ToString("N"));
        var transaction = new LockTransaction(folder, name, locking);
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new IOException("Windows could not identify the current account.");
        var access = PrivateAccess(user);
        CheckAvailable(folder);
        FileSystemAclExtensions.CreateDirectory(access, folder);
        try
        {
            WriteJournalValue(transaction.Journal, JournalVersion + "\n" + (locking ? "lock" : "unlock") + "\n" + name);
            return transaction;
        }
        catch
        {
            CleanStage(folder, directory: true);
            throw;
        }
    }

    static DirectorySecurity PrivateAccess(SecurityIdentifier user)
    {
        var access = new DirectorySecurity();
        access.SetOwner(user);
        access.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        access.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        return access;
    }

    static IEnumerable<LockTransaction> ReadTransactions(string parent)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User is not { } user) yield break;
        foreach (var folder in Directory.EnumerateDirectories(parent, TransactionPrefix + "*", ListAllEntries))
        {
            var leaf = Path.GetFileName(folder);
            if (!Guid.TryParseExact(leaf.AsSpan(TransactionPrefix.Length), "N", out _) ||
                !IsPrivateTransaction(folder, user)) continue;
            var journal = ReadSmallText(Path.Combine(folder, "recover.txt"))?.Split('\n');
            if (journal is not [JournalVersion, "lock" or "unlock", var name]) continue;
            try { ValidateName(name); }
            catch (InvalidDataException) { continue; }
            yield return new LockTransaction(folder, name, journal[1] == "lock");
        }
    }

    static bool IsPrivateTransaction(string folder, SecurityIdentifier user)
    {
        const AccessControlSections sections = AccessControlSections.Owner | AccessControlSections.Access;
        try
        {
            if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint)) return false;
            var access = new DirectoryInfo(folder).GetAccessControl(sections);
            return access.GetSecurityDescriptorSddlForm(sections) == PrivateAccess(user).GetSecurityDescriptorSddlForm(sections);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    static string? ReadSmallText(string path)
    {
        try
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return null;
            using var file = OpenSource(path);
            if (file.Length > 2048) return null;
            using var reader = new StreamReader(file, NameEncoding, detectEncodingFromByteOrderMarks: false);
            return reader.ReadToEnd();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException) { return null; }
    }

    static void WriteJournalValue(string path, string text)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        file.Write(NameEncoding.GetBytes(text));
        file.Flush(flushToDisk: true);
    }

    static T WithPathLock<T>(string path, Func<T> operation)
    {
        var hash = SHA256.HashData(NameEncoding.GetBytes(path.ToUpperInvariant()));
        using var gate = new Mutex(false, @"Local\FylrPasswordLock-" + Convert.ToHexString(hash));
        try
        {
            if (!gate.WaitOne(0)) throw new IOException("Fylr is already changing this item's password protection.");
        }
        catch (AbandonedMutexException) { } // Ownership transfers to this caller and pending recovery is checked next.
        try { return operation(); }
        finally { gate.ReleaseMutex(); }
    }

    static void RemoveTransaction(LockTransaction transaction, bool removeOriginal = true)
    {
        if (removeOriginal) DeletePrivateItem(transaction.Original);
        else if (Path.Exists(transaction.Original)) throw new IOException("Changes remain in the original recovery data.");
        DeletePrivateItem(transaction.Replacement);
        File.Delete(transaction.Receipt);
        File.Delete(transaction.Journal);
        Directory.Delete(transaction.Folder);
    }

    static void RemoveArchivedOriginal(string original, string container, string password, CancellationToken cancellationToken = default)
    {
        // Hold the same archive open without write/delete sharing between verification and removal.
        // Remove only members whose bytes still match it. Nonempty directories retain any new members.
        using var file = OpenSource(container);
        VerifyArchive(file, password, cancellationToken);
        file.Position = 0;
        using var authenticated = new AuthenticatedStream(file, password, writing: false, CancellationToken.None);
        using var reader = new BinaryReader(authenticated, NameEncoding, leaveOpen: true);
        var item = ReadRoot(reader, authenticated.InPlaceFormat);
        var encryptedBytes = new byte[TransferSize];
        var originalBytes = new byte[TransferSize];
        try
        {
            if (item.Type == Entry.File) RemoveFile(original, item.Metadata!.Value);
            else
            {
                var directories = new Stack<string>();
                directories.Push(original);
                while (directories.TryPeek(out var parent))
                {
                    if (Path.Exists(parent) && !CheckEntry(parent).HasFlag(FileAttributes.Directory)) throw ChangedOriginal();
                    var type = (Entry)reader.ReadByte();
                    if (type == Entry.EndDirectory)
                    {
                        directories.Pop();
                        if (Path.Exists(parent))
                        {
                            if (!CheckEntry(parent).HasFlag(FileAttributes.Directory)) throw ChangedOriginal();
                            CheckAlternateStreams(parent);
                            Directory.Delete(parent);
                        }
                        continue;
                    }
                    if (type is not (Entry.File or Entry.Directory)) throw new InvalidDataException(InvalidContent);
                    var child = Path.Combine(parent, ReadName(reader));
                    var metadata = EntryMetadata.Read(reader);
                    if (type == Entry.File) RemoveFile(child, metadata);
                    else
                    {
                        if (Path.Exists(child) && !CheckEntry(child).HasFlag(FileAttributes.Directory)) throw ChangedOriginal();
                        directories.Push(child);
                    }
                }
            }
            FinishReading(reader);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(encryptedBytes);
            CryptographicOperations.ZeroMemory(originalBytes);
        }

        void RemoveFile(string path, EntryMetadata metadata)
        {
            var length = reader.ReadInt64();
            if (length < 0) throw new InvalidDataException(InvalidContent);
            if (!Path.Exists(path))
            {
                CopyExactly(authenticated, Stream.Null, length, encryptedBytes, CancellationToken.None);
                return;
            }

            const uint genericRead = 0x80000000, delete = 0x00010000, shareDelete = 4, openExisting = 3, openReparsePoint = 0x00200000;
            using var handle = CreateFileW(ExtendedPath(path), genericRead | delete, shareDelete, IntPtr.Zero,
                openExisting, openReparsePoint, IntPtr.Zero);
            if (handle.IsInvalid)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not exclusively open an original recovery file.");
            using var existing = new FileStream(handle, FileAccess.Read);
            var attributes = CheckEntry(path);
            if ((attributes & ~EligibleAttributes) != 0 || (attributes & PreservedAttributes) != metadata.Attributes ||
                existing.Length != length || File.GetLastWriteTimeUtc(path).Ticks != metadata.Written)
                throw ChangedOriginal();
            CheckSingleLink(existing);
            CheckAlternateStreams(path);
            while (length > 0)
            {
                var amount = (int)Math.Min(length, encryptedBytes.Length);
                authenticated.ReadExactly(encryptedBytes.AsSpan(0, amount));
                existing.ReadExactly(originalBytes.AsSpan(0, amount));
                if (!encryptedBytes.AsSpan(0, amount).SequenceEqual(originalBytes.AsSpan(0, amount))) throw ChangedOriginal();
                length -= amount;
            }
            const int dispositionInfoEx = 21;
            const uint deleteFile = 1, ignoreReadOnly = 0x10;
            var disposition = deleteFile | ignoreReadOnly;
            if (!SetFileInformationByHandle(handle, dispositionInfoEx, ref disposition, sizeof(uint)))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not remove the verified original file.");
        }

        static IOException ChangedOriginal() => new("An original recovery item changed during the operation. Fylr kept it.");
    }

    static void DeletePrivateItem(string path)
    {
        if (!Path.Exists(path)) return;
        var directories = new Stack<(string Path, IEnumerator<string> Children)>();
        try
        {
            DeleteEntry(path);
            while (directories.TryPeek(out var directory))
            {
                if (directory.Children.MoveNext()) DeleteEntry(directory.Children.Current);
                else
                {
                    directories.Pop().Children.Dispose();
                    Directory.Delete(directory.Path);
                }
            }
        }
        finally { while (directories.TryPop(out var directory)) directory.Children.Dispose(); }

        void DeleteEntry(string item)
        {
            var attributes = CheckEntry(item);
            if (attributes.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(item, attributes & ~FileAttributes.ReadOnly);
            if (attributes.HasFlag(FileAttributes.Directory))
                directories.Push((item, Directory.EnumerateFileSystemEntries(item, "*", ListAllEntries).GetEnumerator()));
            else File.Delete(item);
        }
    }

    readonly record struct EntryMetadata(FileAttributes Attributes, long Creation, long Written, long Accessed)
    {
        public static EntryMetadata Capture(string path, FileAttributes attributes)
        {
            if ((attributes & ~EligibleAttributes) != 0)
                throw new IOException("In-place protection cannot preserve the attributes on " + Path.GetFileName(path) + ".");
            CheckAlternateStreams(path);
            return new(attributes & PreservedAttributes, File.GetCreationTimeUtc(path).Ticks,
                File.GetLastWriteTimeUtc(path).Ticks, File.GetLastAccessTimeUtc(path).Ticks);
        }

        public void Write(BinaryWriter writer)
        {
            writer.Write((int)Attributes);
            writer.Write(Creation);
            writer.Write(Written);
            writer.Write(Accessed);
        }

        public static EntryMetadata Read(BinaryReader reader)
        {
            var metadata = new EntryMetadata((FileAttributes)reader.ReadInt32(), reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt64());
            if ((metadata.Attributes & ~PreservedAttributes) != 0 || !ValidTime(metadata.Creation) ||
                !ValidTime(metadata.Written) || !ValidTime(metadata.Accessed)) throw new InvalidDataException(InvalidContent);
            return metadata;
        }

        static bool ValidTime(long ticks) => ticks >= DateTime.FromFileTimeUtc(0).Ticks && ticks <= DateTime.MaxValue.Ticks;

        public void Restore(string path, bool directory = false)
        {
            var creation = new DateTime(Creation, DateTimeKind.Utc);
            var written = new DateTime(Written, DateTimeKind.Utc);
            var accessed = new DateTime(Accessed, DateTimeKind.Utc);
            if (directory)
            {
                Directory.SetCreationTimeUtc(path, creation);
                Directory.SetLastWriteTimeUtc(path, written);
                Directory.SetLastAccessTimeUtc(path, accessed);
            }
            else
            {
                File.SetCreationTimeUtc(path, creation);
                File.SetLastWriteTimeUtc(path, written);
                File.SetLastAccessTimeUtc(path, accessed);
            }
            File.SetAttributes(path, Attributes == 0 ? FileAttributes.Normal : Attributes);
        }
    }

    static void CheckAlternateStreams(string path)
    {
        var search = FindFirstStreamW(ExtendedPath(path), 0, out var stream, 0);
        if (search == new IntPtr(-1))
        {
            var error = Marshal.GetLastWin32Error();
            if (error == NoMoreStreams) return;
            throw new Win32Exception(error, "Windows could not verify the item's alternate streams.");
        }
        try
        {
            var onlyDefault = stream.Name == "::$DATA" && !FindNextStreamW(search, out _);
            if (onlyDefault && Marshal.GetLastWin32Error() == NoMoreStreams) return;
            throw new IOException("In-place protection cannot remove an item with alternate data streams.");
        }
        finally { FindClose(search); }
    }

    static void CheckSingleLink(FileStream file)
    {
        if (!GetFileInformationByHandle(file.SafeFileHandle, out var details))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not verify the file's links.");
        if (details.Links != 1) throw new IOException("In-place protection cannot protect a file with multiple hard links.");
    }

    static string FileIdentity(string path, bool directory)
    {
        const uint readAttributes = 0x80, allSharing = 7, openExisting = 3, backupSemantics = 0x02000000, openReparsePoint = 0x00200000;
        using var handle = CreateFileW(ExtendedPath(path), readAttributes, allSharing, IntPtr.Zero, openExisting,
            openReparsePoint | (directory ? backupSemantics : 0), IntPtr.Zero);
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var details))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not verify this item's filesystem identity.");
        if (((FileAttributes)details.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("A reparse point cannot be used as an in-place recovery target.");
        return details.Volume.ToString("X8") + details.IndexHigh.ToString("X8") + details.IndexLow.ToString("X8");
    }

    static string ExtendedPath(string path) => path.StartsWith(@"\\", StringComparison.Ordinal)
        ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct StreamData
    {
        public long Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 296)] public string Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FileDetails
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime, AccessTime, WriteTime;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    static extern IntPtr FindFirstStreamW(string name, int level, out StreamData data, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    static extern bool FindNextStreamW(IntPtr find, out StreamData data);
    [DllImport("kernel32.dll")]
    static extern bool FindClose(IntPtr find);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileDetails details);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, ref uint info, uint size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint sharing, IntPtr security,
        uint disposition, uint flags, IntPtr template);
}
