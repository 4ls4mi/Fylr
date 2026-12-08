using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Fylr;

const string password = "test only: låst🔑حماية";
var temp = Path.GetTempPath();
var fixture = Directory.CreateTempSubdirectory("fylr-protected-smoke-").FullName;
try
{
    var sources = Directory.CreateDirectory(Path.Combine(fixture, "sources")).FullName;
    var containers = Directory.CreateDirectory(Path.Combine(fixture, "protected")).FullName;
    var destination = Directory.CreateDirectory(Path.Combine(fixture, "restore")).FullName;
    var sourceFile = Path.Combine(sources, "file with spaces – اختبار.txt");
    var content = "Sample secret data visible only in plaintext"u8.ToArray();
    File.WriteAllBytes(sourceFile, content);
    var container = Path.Combine(containers, "renamed" + ProtectedFiles.Extension);
    Require(ProtectedFiles.Protect(sourceFile, container, password) == container, "Protect did not return its destination.");
    Require(File.ReadAllBytes(sourceFile).SequenceEqual(content), "Protect changed the original.");
    Require(File.ReadAllBytes(container).AsSpan().IndexOf(content) < 0 &&
        File.ReadAllBytes(container).AsSpan().IndexOf(Encoding.UTF8.GetBytes(Path.GetFileName(sourceFile))) < 0,
        "The protected copy contains plaintext data or its original name.");
    var second = Path.Combine(containers, "second" + ProtectedFiles.Extension);
    ProtectedFiles.Protect(sourceFile, second, password);
    Require(!File.ReadAllBytes(container).SequenceEqual(File.ReadAllBytes(second)),
        "Repeated encryption reused its randomness.");

    Fails<InvalidDataException>(() => ProtectedFiles.Unlock(container, destination, "wrong password"));
    Require(!Directory.EnumerateFileSystemEntries(destination).Any(), "Wrong password left an output.");
    var restored = ProtectedFiles.Unlock(container, destination, password);
    Require(restored == Path.Combine(destination, Path.GetFileName(sourceFile)) && File.ReadAllBytes(restored).SequenceEqual(content),
        "Unlocking a renamed container did not restore the original name and data.");
    Fails<IOException>(() => ProtectedFiles.Unlock(container, destination, password));
    Fails<IOException>(() => ProtectedFiles.Protect(sourceFile, container, password));
    Require(File.ReadAllBytes(restored).SequenceEqual(content) && File.Exists(container), "A collision overwrote an existing copy.");

    var tree = Directory.CreateDirectory(Path.Combine(sources, "nested folder")).FullName;
    var nested = Directory.CreateDirectory(Path.Combine(tree, "α", "β")).FullName;
    Directory.CreateDirectory(Path.Combine(nested, "empty directory"));
    File.WriteAllBytes(Path.Combine(nested, "empty.txt"), []);
    var hidden = Path.Combine(tree, "hidden.txt");
    File.WriteAllText(hidden, "include hidden files");
    File.SetAttributes(hidden, FileAttributes.Hidden);
    var big = Path.Combine(nested, "big.bin");
    WriteLargeFile(big);
    var treeContainer = Path.Combine(containers, "folder" + ProtectedFiles.Extension);
    Fails<IOException>(() => ProtectedFiles.Protect(tree, Path.Combine(nested, "invalid" + ProtectedFiles.Extension), password));
    ProtectedFiles.Protect(tree, treeContainer, password);
    var treeCopy = ProtectedFiles.Unlock(treeContainer, destination, password);
    var restoredNested = Path.Combine(treeCopy, "α", "β");
    Require(Hash(big).SequenceEqual(Hash(Path.Combine(restoredNested, "big.bin"))) &&
        new FileInfo(Path.Combine(restoredNested, "empty.txt")).Length == 0 &&
        Directory.Exists(Path.Combine(restoredNested, "empty directory")) &&
        File.ReadAllText(Path.Combine(treeCopy, "hidden.txt")) == "include hidden files",
        "A folder round trip lost nested, empty, hidden, or large-file contents.");
    Fails<IOException>(() => ProtectedFiles.Unlock(treeContainer, destination, password));

    var damageFolder = Directory.CreateDirectory(Path.Combine(fixture, "damaged")).FullName;
    var corruptDestination = Directory.CreateDirectory(Path.Combine(fixture, "damaged restore")).FullName;
    byte[] archive = File.ReadAllBytes(container);
    CheckDamage("header", bytes => bytes[9] ^= 1);
    CheckDamage("body", bytes => bytes[35 + 6] ^= 1);
    CheckDamage("terminal", bytes => bytes[^1] ^= 1);
    CheckArchive("missing final frame", archive[..^20]);
    CheckArchive("truncated final tag", archive[..^1]);
    CheckArchive("appended data", [.. archive, 0]);
    byte[] treeArchive = File.ReadAllBytes(treeContainer);
    treeArchive[^1] ^= 1;
    CheckArchive("tampered after extracting nested tree", treeArchive);

    foreach (var name in new[] { "..", "../outside", @"..\outside", @"D:\outside", "name:alternate", "CON.txt", "COM¹", "trailing." })
        CheckArchive("unsafe-name", BuildFixture(writer => { WriteItem(writer, 1, name); writer.Write(0L); writer.Write((byte)4); }));
    CheckArchive("duplicate", BuildFixture(writer =>
    {
        WriteItem(writer, 2, "root");
        WriteItem(writer, 1, "dup.txt");
        writer.Write(0L);
        WriteItem(writer, 1, "DUP.txt");
        writer.Write(0L);
        writer.Write((byte)3);
        writer.Write((byte)4);
    }), expectedCollision: true);

    using var canceled = new CancellationTokenSource();
    canceled.Cancel();
    var canceledCopy = Path.Combine(containers, "canceled" + ProtectedFiles.Extension);
    Fails<OperationCanceledException>(() => ProtectedFiles.Protect(sourceFile, canceledCopy, password, canceled.Token));
    Fails<OperationCanceledException>(() => ProtectedFiles.Unlock(container, corruptDestination, password, canceled.Token));
    Require(!File.Exists(canceledCopy) && !Directory.EnumerateFileSystemEntries(corruptDestination).Any() &&
        !Directory.EnumerateFileSystemEntries(containers, ".fylr-lock-*.tmp").Any(),
        "Canceled work or a previous failure left a partially staged copy.");

    var junction = Path.Combine(sources, "fixture junction");
    CreateJunction(junction, nested);
    string junctionDescendant = Path.Combine(junction, "big.bin");
    Fails<IOException>(() => ProtectedFiles.Protect(junction, canceledCopy, password));
    Fails<IOException>(() => ProtectedFiles.Protect(junctionDescendant, canceledCopy, password));
    Fails<IOException>(() => ProtectedFiles.Protect(sources, canceledCopy, password));
    Fails<IOException>(() => ProtectedFiles.Unlock(container, junction, password));
    Require(Directory.Exists(nested) && !File.Exists(canceledCopy), "Reparse-point handling changed the link target.");
    Directory.Delete(junction);
    Console.WriteLine("Reparse-point protections passed for inputs, ancestors, descendants and the extraction destination.");

    Console.WriteLine("ProtectedFiles passed single-file and directory round trips, authentication, unsafe entries, collisions, cancellation and staging cleanup.");
    return 0;

    void CheckDamage(string name, Action<byte[]> corrupt)
    {
        var changed = (byte[])archive.Clone();
        corrupt(changed);
        CheckArchive(name, changed);
    }

    void CheckArchive(string name, byte[] bytes, bool expectedCollision = false)
    {
        var damaged = Path.Combine(damageFolder, name + ProtectedFiles.Extension);
        File.WriteAllBytes(damaged, bytes);
        if (expectedCollision) Fails<IOException>(() => ProtectedFiles.Unlock(damaged, corruptDestination, password));
        else Fails<InvalidDataException>(() => ProtectedFiles.Unlock(damaged, corruptDestination, password));
        Require(!Directory.EnumerateFileSystemEntries(corruptDestination).Any(), name + " left a partial extraction.");
    }
}
finally
{
    if (Path.GetDirectoryName(fixture) == Path.TrimEndingDirectorySeparator(temp))
        Directory.Delete(fixture, recursive: true);
}

static void Require(bool passed, string failure)
{
    if (!passed) throw new InvalidOperationException(failure);
}

static void Fails<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new InvalidOperationException("Expected " + typeof(T).Name + ".");
}

static byte[] Hash(string path)
{
    using var file = File.OpenRead(path);
    return SHA256.HashData(file);
}

static void WriteLargeFile(string path)
{
    using var output = File.Create(path);
    var block = new byte[64 * 1024];
    for (var i = 0; i < 384; i++)
    {
        RandomNumberGenerator.Fill(block);
        output.Write(block);
    }
}

static void CreateJunction(string path, string target)
{
    var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
    {
        UseShellExecute = false,
        CreateNoWindow = true
    };
    start.ArgumentList.Add("-NoProfile");
    start.ArgumentList.Add("-NonInteractive");
    start.ArgumentList.Add("-Command");
    start.ArgumentList.Add("$ErrorActionPreference = 'Stop'; New-Item -ItemType Junction -Path $env:FYLR_TEST_JUNCTION -Target $env:FYLR_TEST_JUNCTION_TARGET | Out-Null");
    start.Environment["FYLR_TEST_JUNCTION"] = path;
    start.Environment["FYLR_TEST_JUNCTION_TARGET"] = target;
    using var process = Process.Start(start) ?? throw new InvalidOperationException("The junction fixture could not start.");
    Require(process.WaitForExit(15_000) && process.ExitCode == 0 &&
        File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint), "The fixture could not create a reparse point.");
}

static void WriteItem(BinaryWriter writer, byte type, string name)
{
    var bytes = Encoding.UTF8.GetBytes(name);
    writer.Write(type);
    writer.Write((ushort)bytes.Length);
    writer.Write(bytes);
}

// Build correctly authenticated version-1 archives independent of the production writer.
// These let the reader reach its safety checks instead of rejecting bad MACs first.
static byte[] BuildFixture(Action<BinaryWriter> payload)
{
    const int headerLength = 33;
    var header = new byte[headerLength];
    "FYLRLOCK"u8.CopyTo(header);
    header[8] = 1;
    RandomNumberGenerator.Fill(header.AsSpan(9));
    using var clear = new MemoryStream();
    using (var writer = new BinaryWriter(clear, Encoding.UTF8, leaveOpen: true)) payload(writer);
    using var archive = new MemoryStream();
    archive.Write(header);
    byte[] key = Rfc2898DeriveBytes.Pbkdf2(password, header.AsSpan(9, 16), 600_000, HashAlgorithmName.SHA256, 32);
    try
    {
        using var aes = new AesGcm(key, 16);
        WriteFrame(0, clear.ToArray());
        WriteFrame(1, []);

        void WriteFrame(uint index, byte[] bytes)
        {
            Span<byte> aad = stackalloc byte[headerLength + 8];
            Span<byte> nonce = stackalloc byte[12];
            header.CopyTo(aad);
            header.AsSpan(25).CopyTo(nonce);
            BinaryPrimitives.WriteUInt32BigEndian(nonce[8..], index);
            BinaryPrimitives.WriteUInt32BigEndian(aad[headerLength..], index);
            BinaryPrimitives.WriteInt32LittleEndian(aad[(headerLength + 4)..], bytes.Length);
            var ciphertext = new byte[bytes.Length];
            Span<byte> tag = stackalloc byte[16];
            aes.Encrypt(nonce, bytes, ciphertext, tag, aad);
            archive.Write(aad[(headerLength + 4)..]);
            archive.Write(ciphertext);
            archive.Write(tag);
        }
    }
    finally { CryptographicOperations.ZeroMemory(key); }
    return archive.ToArray();
}
