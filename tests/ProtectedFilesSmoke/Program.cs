using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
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

    CheckInPlace(fixture);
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

static void CheckInPlace(string fixture)
{
    var area = Directory.CreateDirectory(Path.Combine(fixture, "in-place")).FullName;
    var unchangedPath = Path.Combine(area, "same name.txt");
    var payload = "This item returns to its original name."u8.ToArray();
    File.WriteAllBytes(unchangedPath, payload);
    var modified = new DateTime(2024, 3, 5, 10, 11, 12, DateTimeKind.Utc);
    File.SetLastWriteTimeUtc(unchangedPath, modified);
    File.SetAttributes(unchangedPath, FileAttributes.Hidden | FileAttributes.ReadOnly);
    Require(ProtectedFiles.LockInPlace(unchangedPath, password) == unchangedPath &&
        ProtectedFiles.IsLocked(unchangedPath) && File.GetAttributes(unchangedPath).HasFlag(FileAttributes.Hidden) &&
        Directory.EnumerateFileSystemEntries(area).Count() == 1,
        "Locking a file did not leave only the container at the original path.");
    var encrypted = File.ReadAllBytes(unchangedPath);
    Require(encrypted.AsSpan().IndexOf(payload) < 0, "The original file still contains plaintext.");
    Fails<InvalidDataException>(() => ProtectedFiles.UnlockInPlace(unchangedPath, "incorrect"));
    Require(File.ReadAllBytes(unchangedPath).SequenceEqual(encrypted) &&
        File.GetAttributes(unchangedPath).HasFlag(FileAttributes.Hidden) && Directory.EnumerateFileSystemEntries(area).Count() == 1,
        "A wrong password changed or moved the locked file.");
    File.SetAttributes(unchangedPath, File.GetAttributes(unchangedPath) & ~FileAttributes.Hidden);
    var damaged = (byte[])encrypted.Clone();
    damaged[^1] ^= 1;
    File.WriteAllBytes(unchangedPath, damaged);
    Fails<InvalidDataException>(() => ProtectedFiles.UnlockInPlace(unchangedPath, password));
    Require(File.ReadAllBytes(unchangedPath).SequenceEqual(damaged), "Tampering changed the locked file's state.");
    File.WriteAllBytes(unchangedPath, encrypted);
    Require(ProtectedFiles.UnlockInPlace(unchangedPath, password) == unchangedPath && !ProtectedFiles.IsLocked(unchangedPath) &&
        File.ReadAllBytes(unchangedPath).SequenceEqual(payload) && File.GetLastWriteTimeUtc(unchangedPath) == modified &&
        (File.GetAttributes(unchangedPath) & (FileAttributes.Hidden | FileAttributes.ReadOnly)) == FileAttributes.ReadOnly,
        "Unlocking did not keep the Unhide change or restore the original name, bytes, timestamps and read-only attribute.");
    File.SetAttributes(unchangedPath, FileAttributes.Normal);

    var folder = Directory.CreateDirectory(Path.Combine(area, "same folder")).FullName;
    var nested = Directory.CreateDirectory(Path.Combine(folder, "nested")).FullName;
    var nestedFile = Path.Combine(nested, "secret.txt");
    File.WriteAllText(nestedFile, "nested data");
    Directory.CreateDirectory(Path.Combine(folder, "empty"));
    ProtectedFiles.LockInPlace(folder, password);
    Require(File.Exists(folder) && !Directory.Exists(folder) && !File.Exists(nestedFile) && ProtectedFiles.IsLocked(folder) &&
        !File.GetAttributes(folder).HasFlag(FileAttributes.Hidden) &&
        Directory.EnumerateFileSystemEntries(area).Count() == 2, "A locked folder left a plaintext copy.");
    File.SetAttributes(folder, (File.GetAttributes(folder) & ~FileAttributes.Normal) | FileAttributes.Hidden);
    ProtectedFiles.UnlockInPlace(folder, password);
    Require(Directory.Exists(folder) && File.ReadAllText(nestedFile) == "nested data" &&
        File.GetAttributes(folder).HasFlag(FileAttributes.Hidden) && !File.GetAttributes(nestedFile).HasFlag(FileAttributes.Hidden) &&
        Directory.Exists(Path.Combine(folder, "empty")), "A folder did not retain the Hide change or restore its original path and type.");
    File.SetAttributes(folder, File.GetAttributes(folder) & ~FileAttributes.Hidden);

    var opened = Path.Combine(area, "open elsewhere.txt");
    File.WriteAllText(opened, "content");
    using (var holder = new FileStream(opened, FileMode.Open, FileAccess.Read, FileShare.None))
        Fails<IOException>(() => ProtectedFiles.LockInPlace(opened, password));
    Require(File.ReadAllText(opened) == "content" && !ProtectedFiles.GetInterruptedTransactions(area).Any(),
        "A failed in-place lock changed the open file or left an active recovery transaction.");

    var alternateStream = opened + ":fylr-fixture";
    File.WriteAllText(alternateStream, "alternate data");
    Fails<IOException>(() => ProtectedFiles.LockInPlace(opened, password));
    Require(File.ReadAllText(opened) == "content" && File.ReadAllText(alternateStream) == "alternate data",
        "The unsupported alternate stream was lost during rollback.");
    File.Delete(alternateStream);

    var alias = Path.Combine(area, "hard-link.txt");
    CreateLink("HardLink", alias, opened);
    Fails<IOException>(() => ProtectedFiles.LockInPlace(opened, password));
    Require(File.ReadAllText(opened) == "content" && File.ReadAllText(alias) == "content",
        "The hard-link refusal lost the original file.");
    File.Delete(alias);

    var crashPath = Path.Combine(area, "interrupted.txt");
    var stage = SimulateInterruptedLock(area, crashPath, "recover me");
    var pending = ProtectedFiles.GetInterruptedTransactions(area).Single();
    Require(pending.Path == crashPath && !pending.OriginalPathOccupied && pending.RecoveryFolder == stage,
        "Interrupted work could not be found in the parent directory.");
    File.WriteAllText(crashPath, "collision");
    Fails<IOException>(() => ProtectedFiles.RecoverInterrupted(crashPath));
    Require(File.ReadAllText(crashPath) == "collision" && File.ReadAllText(Path.Combine(stage, "original")) == "recover me",
        "Recovery overwrote a collision or discarded the recovery copy.");
    File.Delete(crashPath);
    Require(ProtectedFiles.RecoverInterrupted(crashPath) == crashPath && File.ReadAllText(crashPath) == "recover me" &&
        !Directory.Exists(stage), "Recovery did not restore the absent original and clean the staging folder.");
    TestConcurrentCleanup(area);
    Console.WriteLine("In-place locks passed unchanged paths, folder type restoration, wrong-password and damage handling, rollback, metadata, hard link and stream checks, and crash recovery.");
}

static void TestConcurrentCleanup(string parent)
{
    var container = Directory.CreateDirectory(Path.Combine(parent, "verified members")).FullName;
    var sample = Path.Combine(container, "example.txt");
    File.WriteAllText(sample, "expected");
    var stamp = File.GetLastWriteTimeUtc(sample);
    var attributes = File.GetAttributes(sample);
    ProtectedFiles.LockInPlace(container, password);
    var remove = typeof(ProtectedFiles).GetMethod("RemoveArchivedOriginal", BindingFlags.Static | BindingFlags.NonPublic)!;
    var staged = Directory.CreateDirectory(Path.Combine(parent, "simulated original")).FullName;
    var archivedMember = Path.Combine(staged, "example.txt");
    var extra = Path.Combine(staged, "added.txt");

    Prepare("changed!");
    MustKeepUnverified();
    Require(File.ReadAllText(archivedMember) == "changed!", "An edited recovery file was deleted.");

    Prepare("expected");
    using (var handle = new FileStream(archivedMember, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        MustKeepUnverified();
    Require(File.ReadAllText(archivedMember) == "expected", "A recovery file still open elsewhere was deleted.");

    File.WriteAllText(extra, "new content");
    MustKeepUnverified();
    Require(!File.Exists(archivedMember) && File.ReadAllText(extra) == "new content",
        "Cleanup removed a child that was added after locking.");
    Console.WriteLine("Committed lock cleanup preserved changed files, open handles and new children.");

    void Prepare(string value)
    {
        File.WriteAllText(archivedMember, value);
        File.SetLastWriteTimeUtc(archivedMember, stamp);
        File.SetAttributes(archivedMember, attributes);
    }

    void MustKeepUnverified()
    {
        Fails<TargetInvocationException>(() => remove.Invoke(null, [staged, container, password, CancellationToken.None]));
    }
}

static string SimulateInterruptedLock(string parent, string original, string contents)
{
    using var identity = WindowsIdentity.GetCurrent();
    var user = identity.User!;
    var mode = new DirectorySecurity();
    mode.SetOwner(user);
    mode.SetAccessRuleProtection(true, false);
    mode.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
        InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
    var path = Path.Combine(parent, ".fylr-lock-transaction-" + Guid.NewGuid().ToString("N"));
    FileSystemAclExtensions.CreateDirectory(mode, path);
    File.WriteAllText(Path.Combine(path, "recover.txt"), "FYLR-LOCK-RECOVERY-1\nlock\n" + Path.GetFileName(original));
    File.WriteAllText(original, contents);
    File.Move(original, Path.Combine(path, "original"));
    return path;
}

static void CreateJunction(string path, string target)
{
    CreateLink("Junction", path, target);
    Require(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint), "The fixture could not create a reparse point.");
}

static void CreateLink(string type, string path, string target)
{
    var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
    {
        UseShellExecute = false,
        CreateNoWindow = true
    };
    start.ArgumentList.Add("-NoProfile");
    start.ArgumentList.Add("-NonInteractive");
    start.ArgumentList.Add("-Command");
    start.ArgumentList.Add("$ErrorActionPreference = 'Stop'; New-Item -ItemType $env:FYLR_TEST_LINK_TYPE -Path $env:FYLR_TEST_JUNCTION -Target $env:FYLR_TEST_JUNCTION_TARGET | Out-Null");
    start.Environment["FYLR_TEST_LINK_TYPE"] = type;
    start.Environment["FYLR_TEST_JUNCTION"] = path;
    start.Environment["FYLR_TEST_JUNCTION_TARGET"] = target;
    using var process = Process.Start(start) ?? throw new InvalidOperationException("The junction fixture could not start.");
    Require(process.WaitForExit(15_000) && process.ExitCode == 0 && Path.Exists(path), "The fixture could not create the link.");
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
