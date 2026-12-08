using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Fylr;

internal static partial class ProtectedFiles
{
    internal const string Extension = ".fylrlock";
    const int TransferSize = 128 * 1024;
    const int MaximumNameBytes = 1024;
    const string InvalidContent = "The protected copy is damaged or contains unsupported entries.";
    static readonly UTF8Encoding NameEncoding = new(false, true);
    static readonly char[] InvalidNameCharacters = Path.GetInvalidFileNameChars();
    static readonly EnumerationOptions ListAllEntries = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    enum Entry : byte { File = 1, Directory, EndDirectory, EndArchive }

    internal static string Protect(string sourcePath, string containerPath, string password,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        cancellationToken.ThrowIfCancellationRequested();
        var source = SafeFullPath(sourcePath);
        var container = SafeFullPath(containerPath);
        var parent = ParentDirectory(container);
        var sourceAttributes = CheckAncestors(source);
        CheckAncestors(parent);
        CheckAvailable(container);
        var name = Path.GetFileName(source);
        ValidateName(name);
        if (sourceAttributes.HasFlag(FileAttributes.Directory) &&
            container.StartsWith(Path.TrimEndingDirectorySeparator(source) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Save the protected copy outside the folder being protected.");

        var stage = NewStagePath(parent);
        var ownsStage = false;
        try
        {
            using (var file = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsStage = true;
                using var encrypted = new AuthenticatedStream(file, password, writing: true, cancellationToken);
                using var writer = new BinaryWriter(encrypted, NameEncoding, leaveOpen: true);
                WriteEntries(source, writer, cancellationToken);
                encrypted.Complete();
                file.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(stage, container, overwrite: false);
            ownsStage = false;
            return container;
        }
        finally
        {
            if (ownsStage) CleanStage(stage, directory: false);
        }
    }

    internal static string Unlock(string containerPath, string destinationDirectory, string password,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        cancellationToken.ThrowIfCancellationRequested();
        var container = SafeFullPath(containerPath);
        var destination = SafeFullPath(destinationDirectory);
        CheckAncestors(container);
        CheckAncestors(destination);
        if (!Directory.Exists(destination)) throw new DirectoryNotFoundException("Choose an existing destination folder.");

        using var file = OpenSource(container);
        using var encrypted = new AuthenticatedStream(file, password, writing: false, cancellationToken);
        using var reader = new BinaryReader(encrypted, NameEncoding, leaveOpen: true);
        string? stage = null;
        var stageIsDirectory = false;
        try
        {
            var item = ReadRoot(reader, encrypted.InPlaceFormat);
            var output = Path.Combine(destination, item.Name);
            CheckAvailable(output);
            if (item.Type == Entry.File)
            {
                var candidate = NewStagePath(destination);
                using (var restored = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stage = candidate;
                    ReadFile(reader, restored, cancellationToken);
                    restored.Flush(flushToDisk: true);
                }
                item.Metadata?.Restore(candidate);
            }
            else
            {
                stage = CreateStageDirectory(destination);
                stageIsDirectory = true;
                ReadDirectory(reader, stage, cancellationToken, item.Metadata, encrypted.InPlaceFormat);
            }
            FinishReading(reader);
            cancellationToken.ThrowIfCancellationRequested();
            if (stageIsDirectory) Directory.Move(stage, output);
            else File.Move(stage, output, overwrite: false);
            stage = null;
            return output;
        }
        catch (Exception error) when (error is EndOfStreamException or DecoderFallbackException)
        {
            throw new InvalidDataException(InvalidContent, error);
        }
        finally
        {
            if (stage != null) CleanStage(stage, stageIsDirectory);
        }
    }

    static (Entry Type, string Name, EntryMetadata? Metadata) ReadRoot(BinaryReader reader, bool inPlace)
    {
        var type = (Entry)reader.ReadByte();
        if (type is not (Entry.File or Entry.Directory)) throw new InvalidDataException(InvalidContent);
        var name = ReadName(reader);
        return (type, name, inPlace ? EntryMetadata.Read(reader) : null);
    }

    static void FinishReading(BinaryReader reader)
    {
        if ((Entry)reader.ReadByte() != Entry.EndArchive || reader.BaseStream.ReadByte() != -1)
            throw new InvalidDataException(InvalidContent);
    }

    static void WriteEntries(string source, BinaryWriter writer, CancellationToken cancellationToken, string? originalName = null)
    {
        var directories = new Stack<IEnumerator<string>>();
        var buffer = new byte[TransferSize];
        try
        {
            WriteEntry(source, originalName);
            while (directories.TryPeek(out var children))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (children.MoveNext()) WriteEntry(children.Current);
                else
                {
                    directories.Pop().Dispose();
                    writer.Write((byte)Entry.EndDirectory);
                }
            }
            writer.Write((byte)Entry.EndArchive);
        }
        finally
        {
            while (directories.TryPop(out var children)) children.Dispose();
            CryptographicOperations.ZeroMemory(buffer);
        }

        void WriteEntry(string path, string? rootName = null)
        {
            var attributes = CheckEntry(path);
            var name = rootName ?? Path.GetFileName(path);
            ValidateName(name);
            var isDirectory = attributes.HasFlag(FileAttributes.Directory);
            writer.Write((byte)(isDirectory ? Entry.Directory : Entry.File));
            var nameBytes = NameEncoding.GetBytes(name);
            writer.Write((ushort)nameBytes.Length);
            writer.Write(nameBytes);
            if (originalName != null) EntryMetadata.Capture(path, attributes).Write(writer);
            if (isDirectory)
            {
                directories.Push(Directory.EnumerateFileSystemEntries(path, "*", ListAllEntries).GetEnumerator());
                return;
            }
            using var file = originalName == null ? OpenSource(path) :
                new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, bufferSize: 4096, FileOptions.SequentialScan);
            if (originalName != null) CheckSingleLink(file);
            var length = file.Length;
            writer.Write(length);
            CopyExactly(file, writer.BaseStream, length, buffer, cancellationToken);
        }
    }

    static void ReadDirectory(BinaryReader reader, string stage, CancellationToken cancellationToken,
        EntryMetadata? metadata = null, bool inPlace = false)
    {
        var directories = new Stack<(string Directory, EntryMetadata? Metadata)>();
        directories.Push((stage, metadata));
        var buffer = new byte[TransferSize];
        try
        {
            while (directories.TryPeek(out var parent))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var type = (Entry)reader.ReadByte();
                if (type == Entry.EndDirectory)
                {
                    directories.Pop().Metadata?.Restore(parent.Directory, directory: true);
                    continue;
                }
                if (type is not (Entry.File or Entry.Directory)) throw new InvalidDataException(InvalidContent);
                var child = Path.Combine(parent.Directory, ReadName(reader));
                EntryMetadata? childMetadata = inPlace ? EntryMetadata.Read(reader) : null;
                CheckAvailable(child);
                if (type == Entry.Directory)
                {
                    Directory.CreateDirectory(child);
                    directories.Push((child, childMetadata));
                }
                else
                {
                    using (var restored = new FileStream(child, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        ReadFile(reader, restored, cancellationToken, buffer);
                    childMetadata?.Restore(child);
                }
            }
        }
        finally { CryptographicOperations.ZeroMemory(buffer); }
    }

    static void ReadFile(BinaryReader reader, Stream restored, CancellationToken cancellationToken, byte[]? sharedBuffer = null)
    {
        var length = reader.ReadInt64();
        if (length < 0) throw new InvalidDataException(InvalidContent);
        var buffer = sharedBuffer ?? new byte[TransferSize];
        try { CopyExactly(reader.BaseStream, restored, length, buffer, cancellationToken); }
        finally { if (sharedBuffer == null) CryptographicOperations.ZeroMemory(buffer); }
    }

    static void CopyExactly(Stream source, Stream destination, long length, byte[] buffer, CancellationToken cancellationToken)
    {
        while (length > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = (int)Math.Min(length, buffer.Length);
            source.ReadExactly(buffer.AsSpan(0, count));
            destination.Write(buffer.AsSpan(0, count));
            length -= count;
        }
    }

    static string ReadName(BinaryReader reader)
    {
        var length = reader.ReadUInt16();
        if (length is 0 or > MaximumNameBytes) throw new InvalidDataException(InvalidContent);
        var bytes = reader.ReadBytes(length);
        if (bytes.Length != length) throw new InvalidDataException(InvalidContent);
        var name = NameEncoding.GetString(bytes);
        ValidateName(name);
        return name;
    }

    static void ValidateName(string name)
    {
        if (name.Length is 0 or > 255 || name[^1] is '.' or ' ' || name.IndexOfAny(InvalidNameCharacters) >= 0)
            throw new InvalidDataException("The protected copy cannot contain an unsafe Windows file or folder name.");
        var dot = name.IndexOf('.');
        var stem = (dot < 0 ? name : name[..dot]).TrimEnd(' ').ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
                "0123456789¹²³".Contains(stem[3])))
            throw new InvalidDataException("The protected copy cannot contain a reserved Windows device name.");
    }

    static string SafeFullPath(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (full.StartsWith(@"\\?\", StringComparison.Ordinal) || full.StartsWith(@"\\.\", StringComparison.Ordinal))
            throw new IOException("Choose a regular file or folder path.");
        for (var part = full; Path.GetDirectoryName(part) is { } parent; part = parent)
            ValidateName(Path.GetFileName(part));
        return full;
    }

    static string ParentDirectory(string path) =>
        Path.GetDirectoryName(path) ?? throw new IOException("Choose a file path for the protected copy.");

    static FileAttributes CheckAncestors(string path)
    {
        var attributes = CheckEntry(path);
        for (var part = Path.GetDirectoryName(path); part != null; part = Path.GetDirectoryName(part))
            CheckEntry(part);
        return attributes;
    }

    static FileAttributes CheckEntry(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
            throw new IOException("Protected copies cannot include links, reparse points, or devices.");
        return attributes;
    }

    static FileStream OpenSource(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read,
        bufferSize: 4096, FileOptions.SequentialScan);

    static void CheckAvailable(string path)
    {
        if (Path.Exists(path)) throw new IOException("A file or folder already exists at the destination.");
    }

    static string NewStagePath(string parent) => Path.Combine(parent, ".fylr-lock-" + Guid.NewGuid().ToString("N") + ".tmp");

    static string CreateStageDirectory(string parent)
    {
        var stage = NewStagePath(parent);
        CheckAvailable(stage);
        Directory.CreateDirectory(stage);
        return stage;
    }

    static void CleanStage(string stage, bool directory)
    {
        try
        {
            if (directory) Directory.Delete(stage, recursive: true);
            else File.Delete(stage);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Both versions use PBKDF2-HMAC-SHA256 (600,000 iterations, random 128-bit salt) and AES-256-GCM.
    /// Every frame authenticates the exact header, its index and length. A final authenticated empty frame marks EOF.
    /// </summary>
    sealed class AuthenticatedStream : Stream
    {
        static ReadOnlySpan<byte> Magic => "FYLRLOCK"u8;
        const byte Version = 1;
        const byte InPlaceVersion = 2;
        const int SaltSize = 16;
        const int NoncePrefixSize = 8;
        const int HeaderSize = 8 + 1 + SaltSize + NoncePrefixSize;
        const int ChunkSize = 256 * 1024;
        const int TagSize = 16;
        const int LengthSize = sizeof(int);
        const int Iterations = 600_000;
        const string AuthenticationFailure = "The password is incorrect or the protected copy is damaged.";

        readonly Stream file;
        readonly bool writing;
        readonly CancellationToken cancellationToken;
        readonly AesGcm cipher;
        readonly byte[] plaintext = new byte[ChunkSize];
        readonly byte[] ciphertext = new byte[ChunkSize];
        readonly byte[] nonce = new byte[NoncePrefixSize + sizeof(uint)];
        readonly byte[] associatedData = new byte[HeaderSize + sizeof(uint) + LengthSize];
        readonly byte[] tag = new byte[TagSize];
        uint frame;
        int offset, count;
        bool finished;

        public bool InPlaceFormat => associatedData[Magic.Length] == InPlaceVersion;

        public static bool IsInPlaceArchive(Stream file)
        {
            Span<byte> header = stackalloc byte[HeaderSize];
            return file.ReadAtLeast(header, header.Length, false) == header.Length &&
                header[..Magic.Length].SequenceEqual(Magic) && header[Magic.Length] == InPlaceVersion;
        }

        public AuthenticatedStream(Stream file, string password, bool writing, CancellationToken cancellationToken, bool inPlace = false)
        {
            this.file = file;
            this.writing = writing;
            this.cancellationToken = cancellationToken;
            var header = associatedData.AsSpan(0, HeaderSize);
            if (writing)
            {
                Magic.CopyTo(header);
                header[Magic.Length] = inPlace ? InPlaceVersion : Version;
                RandomNumberGenerator.Fill(header[(Magic.Length + 1)..]);
                file.Write(header);
            }
            else
            {
                try { file.ReadExactly(header); }
                catch (EndOfStreamException error) { throw new InvalidDataException("This file is not a valid Fylr protected copy.", error); }
                if (!header[..Magic.Length].SequenceEqual(Magic) || header[Magic.Length] is not (Version or InPlaceVersion))
                    throw new InvalidDataException("This file uses an unrecognized Fylr protection format.");
            }
            header[^NoncePrefixSize..].CopyTo(nonce);
            Span<byte> key = stackalloc byte[32];
            try
            {
                Rfc2898DeriveBytes.Pbkdf2(password.AsSpan(), header.Slice(Magic.Length + 1, SaltSize), key,
                    Iterations, HashAlgorithmName.SHA256);
                cancellationToken.ThrowIfCancellationRequested();
                cipher = new AesGcm(key, TagSize);
            }
            finally { CryptographicOperations.ZeroMemory(key); }
        }

        public override bool CanRead => !writing;
        public override bool CanWrite => writing;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Flush() => file.Flush();

        public void Complete()
        {
            if (!writing || finished) throw new InvalidOperationException();
            if (count > 0) WriteFrame(count);
            WriteFrame(0);
            finished = true;
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (!writing || finished) throw new InvalidOperationException();
            while (!buffer.IsEmpty)
            {
                var copied = Math.Min(plaintext.Length - count, buffer.Length);
                buffer[..copied].CopyTo(plaintext.AsSpan(count));
                count += copied;
                buffer = buffer[copied..];
                if (count != plaintext.Length) continue;
                WriteFrame(count);
                count = 0;
            }
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (writing) throw new InvalidOperationException();
            if (buffer.IsEmpty || finished) return 0;
            if (offset == count) ReadFrame();
            if (finished) return 0;
            var copied = Math.Min(buffer.Length, count - offset);
            plaintext.AsSpan(offset, copied).CopyTo(buffer);
            offset += copied;
            return copied;
        }

        public override int ReadByte()
        {
            Span<byte> value = stackalloc byte[1];
            return Read(value) == 1 ? value[0] : -1;
        }

        void PrepareFrame(int length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (frame == uint.MaxValue) throw new InvalidDataException("This protected copy exceeds the format's size limit.");
            BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(NoncePrefixSize), frame);
            BinaryPrimitives.WriteUInt32BigEndian(associatedData.AsSpan(HeaderSize), frame);
            BinaryPrimitives.WriteInt32LittleEndian(associatedData.AsSpan(HeaderSize + sizeof(uint)), length);
            frame++;
        }

        void WriteFrame(int length)
        {
            PrepareFrame(length);
            cipher.Encrypt(nonce, plaintext.AsSpan(0, length), ciphertext.AsSpan(0, length), tag, associatedData);
            file.Write(associatedData.AsSpan(associatedData.Length - LengthSize));
            file.Write(ciphertext.AsSpan(0, length));
            file.Write(tag);
        }

        void ReadFrame()
        {
            Span<byte> length = stackalloc byte[LengthSize];
            try
            {
                file.ReadExactly(length);
                count = BinaryPrimitives.ReadInt32LittleEndian(length);
                if (count < 0 || count > ciphertext.Length) throw new InvalidDataException(AuthenticationFailure);
                file.ReadExactly(ciphertext.AsSpan(0, count));
                file.ReadExactly(tag);
                PrepareFrame(count);
                cipher.Decrypt(nonce, ciphertext.AsSpan(0, count), tag, plaintext.AsSpan(0, count), associatedData);
                offset = 0;
                finished = count == 0;
                if (finished && file.ReadByte() != -1) throw new InvalidDataException(AuthenticationFailure);
            }
            catch (Exception error) when (error is CryptographicException or EndOfStreamException)
            {
                throw new InvalidDataException(AuthenticationFailure, error);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                cipher.Dispose();
                CryptographicOperations.ZeroMemory(plaintext);
            }
            base.Dispose(disposing);
        }
    }
}
