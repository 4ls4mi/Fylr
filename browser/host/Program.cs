using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Fylr.DownloadHost;

internal static class Program
{
    private const string Origin = "chrome-extension://deadhcoidnihbdnjippakdnbebbjfdap";
    private const string StagingFolder = "_Fylr Downloads";
    private const int MaximumMessageLength = 64 * 1024;
    private const int ErrorNotSameDevice = 17;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    public static int Main(string[] args)
    {
        if (args.Length == 0 || (args[0] != Origin && args[0] != Origin + "/"))
            return 2;

        using Stream input = Console.OpenStandardInput();
        using Stream output = Console.OpenStandardOutput();
        Reply reply;
        try
        {
            reply = Run(ReadRequest(input));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
            or InvalidOperationException or NotSupportedException or JsonException
            or Win32Exception or System.Security.SecurityException)
        {
            reply = new("error", Message: e.Message);
        }

        byte[] body = JsonSerializer.SerializeToUtf8Bytes(reply, Json);
        Span<byte> header = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        try
        {
            output.Write(header);
            output.Write(body);
            output.Flush();
            return 0;
        }
        catch (IOException)
        {
            return 1;
        }
    }

    private static Request ReadRequest(Stream input)
    {
        Span<byte> header = stackalloc byte[4];
        input.ReadExactly(header);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length <= 0 || length > MaximumMessageLength)
            throw new IOException("The browser sent an invalid request length.");

        var body = new byte[length];
        input.ReadExactly(body);
        return JsonSerializer.Deserialize<Request>(body, Json)
            ?? throw new IOException("The browser sent an empty request.");
    }

    private static Reply Run(Request request)
    {
        if (request.Op == "ping")
        {
            FindFylr();
            return new("ready");
        }

        if (request.Op is not ("pick" or "finish" or "forget"))
            throw new IOException("The browser sent an unknown download request.");

        if (request.Token is not { Length: 32 } token || !token.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'))
            throw new IOException("The browser sent an invalid download token.");

        using var gate = new Mutex(false, @"Local\FylrDownloadHost-" + token);
        try
        {
            if (!gate.WaitOne(TimeSpan.FromSeconds(2)))
                throw new IOException("Fylr is already handling this download.");
        }
        catch (AbandonedMutexException) { }

        try
        {
            string stateDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Fylr", "BrowserDownloads");
            Directory.CreateDirectory(stateDirectory);
            RequireRealDirectories(stateDirectory);
            string statePath = Path.Combine(stateDirectory, token + ".json");
            Transfer? transfer = ReadTransfer(statePath);
            return request.Op switch
            {
                "pick" => Pick(request, transfer, statePath),
                "finish" => Finish(request, token, transfer, statePath),
                _ => Forget(transfer, statePath)
            };
        }
        finally
        {
            gate.ReleaseMutex();
        }
    }

    private static string FindFylr()
    {
        string configPath = Path.Combine(AppContext.BaseDirectory, "fylr-host-config.json");
        string? configured = File.Exists(configPath)
            ? JsonSerializer.Deserialize<HostConfig>(File.ReadAllText(configPath), Json)?.FylrExe
            : null;
        string executable = configured is null ? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Fylr", "bin", "Fylr.exe")
            : AbsolutePath(configured);

        if (!Path.GetExtension(executable).Equals(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(executable))
            throw new IOException("Install Fylr 0.2.7 or later, then register the download bridge again.");
        FileVersionInfo version = FileVersionInfo.GetVersionInfo(executable);
        if (!string.Equals(version.ProductName, "Fylr", StringComparison.OrdinalIgnoreCase)
            || new Version(version.FileMajorPart, version.FileMinorPart, version.FileBuildPart) < new Version(0, 2, 7))
            throw new IOException("The registered Fylr executable must be version 0.2.7 or later.");

        return executable;
    }

    private static Reply Pick(Request request, Transfer? transfer, string statePath)
    {
        if (transfer is not null)
            return new("chosen", transfer.Destination);

        string suggested = FileName(request.Filename);
        string initialDirectory = "";
        if (!string.IsNullOrWhiteSpace(request.InitialDirectory))
        {
            string candidate = AbsolutePath(request.InitialDirectory);
            if (Directory.Exists(candidate))
                initialDirectory = candidate;
        }

        string picker = FindFylr();
        string result = Path.Combine(Path.GetDirectoryName(statePath)!, "pick-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            var start = new ProcessStartInfo(picker)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(picker)!
            };
            start.ArgumentList.Add("--pick-save-path");
            start.ArgumentList.Add(suggested);
            start.ArgumentList.Add(initialDirectory);
            start.ArgumentList.Add(result);
            using Process process = Process.Start(start) ?? throw new IOException("Fylr's download picker could not start.");
            process.WaitForExit();
            if (process.ExitCode == 1)
                return new("canceled");
            if (process.ExitCode != 0)
                throw new IOException("Fylr's download picker closed without returning a destination.");
            RequireRealFile(result);
            if (new FileInfo(result).Length > MaximumMessageLength)
                throw new IOException("Fylr returned an invalid destination.");

            string destination = AbsolutePath(File.ReadAllText(result, Utf8));
            FileName(Path.GetFileName(destination));
            RequireRealDirectories(Path.GetDirectoryName(destination)!);
            if (destination.Split(Path.DirectorySeparatorChar).Any(part => part.Equals(StagingFolder, StringComparison.OrdinalIgnoreCase)))
                throw new IOException("Choose a destination outside Fylr's download staging folder.");

            SaveTransfer(statePath, new(destination));
            return new("chosen", destination);
        }
        finally
        {
            TryDelete(result);
        }
    }

    private static Reply Finish(Request request, string token, Transfer? record, string statePath)
    {
        if (record is null)
            throw new IOException("Choose a destination in Fylr before saving this download.");
        if (record.Moved)
            return new("moved", record.Destination);

        string source = AbsolutePath(request.Source);
        string suggested = FileName(Path.GetFileName(source));
        string sourceDirectory = Path.GetDirectoryName(source)!;
        string? stagingDirectory = Path.GetDirectoryName(sourceDirectory);
        if (!string.Equals(Path.GetFileName(sourceDirectory), token, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetFileName(stagingDirectory), StagingFolder, StringComparison.OrdinalIgnoreCase)
            || suggested.EndsWith(".crdownload", StringComparison.OrdinalIgnoreCase))
            throw new IOException("The browser did not provide a completed file in Fylr's staging folder.");
        if (record.Source is not null && !string.Equals(record.Source, source, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The staged file path changed while Fylr was saving it.");

        string destinationDirectory = Path.GetDirectoryName(record.Destination)!;
        RequireRealDirectories(destinationDirectory);
        string? publishIdentity = record.Temporary is null ? record.SourceIdentity : record.TemporaryIdentity;
        if (record.Source is not null && !File.Exists(record.Temporary ?? source)
            && HasIdentity(record.Destination, publishIdentity))
            return Complete(record, statePath);

        RequireRealDirectories(sourceDirectory);
        RequireRealFile(source);
        if (record.Source is null)
        {
            // Record the source identity before publishing the final file, including an atomic rename.
            record = record with { Source = source, SourceIdentity = FileIdentity(source) };
            SaveTransfer(statePath, record);
        }
        else if (!HasIdentity(source, record.SourceIdentity))
        {
            throw new IOException("The staged file changed while Fylr was saving it.");
        }

        if (Path.Exists(record.Destination))
            throw new IOException("A file already exists at the chosen destination. The download is still in Fylr's staging folder.");

        if (record.Temporary is null)
        {
            if (MoveFileEx(source, record.Destination, 0))
                return Complete(record, statePath);
            var error = Marshal.GetLastWin32Error();
            if (error != ErrorNotSameDevice)
                throw new Win32Exception(error);

            string temporary = Path.Combine(destinationDirectory, ".fylr-" + token + "-" + Guid.NewGuid().ToString("N") + ".tmp");
            using (new FileStream(temporary, FileMode.CreateNew)) { }
            try
            {
                File.Copy(source, temporary, overwrite: true);
                // A copy to another volume must retain the browser's security-zone stream.
                VerifyDownloadZone(source, temporary);
                record = record with { Temporary = temporary, TemporaryIdentity = FileIdentity(temporary) };
                SaveTransfer(statePath, record);
            }
            catch
            {
                TryDelete(temporary);
                throw;
            }
        }

        if (!HasIdentity(record.Temporary!, record.TemporaryIdentity))
            throw new IOException("The temporary copy changed while Fylr was saving the download.");
        VerifyDownloadZone(source, record.Temporary!);
        if (!MoveFileEx(record.Temporary!, record.Destination, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error());

        return Complete(record, statePath);
    }

    private static Reply Complete(Transfer record, string statePath)
    {
        if (record.Temporary is not null && HasIdentity(record.Source!, record.SourceIdentity))
        {
            RequireRealDirectories(Path.GetDirectoryName(record.Source!)!);
            File.Delete(record.Source!);
        }
        SaveTransfer(statePath, record with { Moved = true });
        return new("moved", record.Destination);
    }

    private static Reply Forget(Transfer? record, string statePath)
    {
        if (record is { Source: not null, Moved: false })
            throw new IOException("A save is pending. Fylr kept the staged download and its destination.");
        File.Delete(statePath);
        return new("forgotten");
    }

    private static Transfer? ReadTransfer(string path)
    {
        if (!File.Exists(path))
            return null;
        RequireRealFile(path);
        if (new FileInfo(path).Length > MaximumMessageLength)
            throw new IOException("Fylr's saved download record is invalid.");
        return JsonSerializer.Deserialize<Transfer>(File.ReadAllBytes(path), Json)
            ?? throw new IOException("Fylr's saved download record is empty.");
    }

    private static void SaveTransfer(string path, Transfer record)
    {
        string pending = path + "-" + Guid.NewGuid().ToString("N") + ".tmp";
        var stream = new FileStream(pending, FileMode.CreateNew);
        try
        {
            using (stream)
            {
                JsonSerializer.Serialize(stream, record, Json);
                stream.Flush(flushToDisk: true);
            }
            File.Move(pending, path, overwrite: true);
        }
        finally
        {
            TryDelete(pending);
        }
    }

    private static string AbsolutePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new IOException("An ordinary, absolute Windows path is required.");
        string fullPath = Path.GetFullPath(path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar));
        if (fullPath.StartsWith(@"\\?\", StringComparison.Ordinal) || fullPath.StartsWith(@"\\.\", StringComparison.Ordinal))
            throw new IOException("An ordinary, absolute Windows path is required.");
        return fullPath;
    }

    private static string FileName(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 255 || value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || value.Trim() != value || value.EndsWith('.'))
            throw new IOException("The download filename is invalid.");

        var device = value.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
        if (device is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
            || (device.Length == 4 && (device.StartsWith("COM", StringComparison.Ordinal)
                || device.StartsWith("LPT", StringComparison.Ordinal))
                && (char.IsAsciiDigit(device[3]) || device[3] is '¹' or '²' or '³')))
            throw new IOException("The download filename is a reserved Windows device name.");
        return value;
    }

    private static void RequireRealDirectories(string path)
    {
        for (DirectoryInfo? entry = new(path); entry is not null; entry = entry.Parent)
        {
            FileAttributes attributes = File.GetAttributes(entry.FullName);
            if ((attributes & FileAttributes.Directory) == 0 || (attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Fylr cannot move downloads through redirected directories.");
        }
    }

    private static void RequireRealFile(string path)
    {
        FileAttributes attributes = File.GetAttributes(path);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("Fylr requires a regular file.");
    }

    private static bool HasIdentity(string path, string? expected) =>
        expected is not null && File.Exists(path) && FileIdentity(path) == expected;

    private static string FileIdentity(string path)
    {
        RequireRealFile(path);
        using var file = File.OpenRead(path);
        if (GetFileInformationByHandleEx(file.SafeFileHandle, 18, out FileIdInfo id, 24)
            && (id.Low != 0 || id.High != 0))
            return $"{id.Volume:X16}:{id.Low:X16}:{id.High:X16}";
        return "sha256:" + Convert.ToHexString(SHA256.HashData(file));
    }

    private static void VerifyDownloadZone(string source, string target)
    {
        byte[]? expected = ReadZone(source);
        if (expected is null)
            return;
        byte[]? actual = ReadZone(target);
        if (actual is null || !expected.AsSpan().SequenceEqual(actual))
            throw new IOException("The destination cannot preserve Windows download security information. The download was kept in Fylr's staging folder.");
    }

    private static byte[]? ReadZone(string path)
    {
        try
        {
            using var zone = File.OpenRead(path + ":Zone.Identifier");
            if (zone.Length > MaximumMessageLength)
                throw new IOException("The download security information is unexpectedly large.");
            var data = new byte[zone.Length];
            zone.ReadExactly(data);
            return data;
        }
        catch (IOException e) when (e is FileNotFoundException or DirectoryNotFoundException
            || (e.HResult & 0xFFFF) is 1 or 50 or 123)
        {
            return null;
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private sealed record Request(string? Op, string? Token, string? Filename, string? InitialDirectory, string? Source);
    private sealed record Reply(string Status, string? Path = null, string? Message = null);
    private sealed record HostConfig(string? FylrExe);
    private sealed record Transfer(string Destination, string? Source = null, string? SourceIdentity = null,
        string? Temporary = null, string? TemporaryIdentity = null, bool Moved = false);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdInfo
    {
        public ulong Volume;
        public ulong Low;
        public ulong High;
    }

    [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileEx(string existing, string destination, int flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass, out FileIdInfo information, uint size);
}
