using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace Fylr;

internal static partial class NativeDeviceManager
{
    const uint RegistryMultiString = 7, DeviceFileTime = 0x10, DeviceUInt32 = 0x07;
    const uint HardwareIds = 1, CompatibleIds = 2, DeviceService = 4, DeviceEnumerator = 0x16, LocationPaths = 0x23;
    const uint DriverDate = 2, DriverDisplayName = 4, DriverInf = 5, DriverInfSection = 6, DriverMatchingId = 8, DriverRank = 14;
    const uint AbsoluteInfName = 2;
    const int PackageFileDisplayLimit = 3000;

    internal sealed record DriverSignature(string? Signer, string? Catalog, string? Version);
    internal sealed record DriverStorePackage(string InfPath, DriverSignature? Signature, string[] Files, bool FileListTruncated);
    internal sealed record DeviceProperties(Guid ClassId, string? Enumerator, string? Service, string[] HardwareIds,
        string[] CompatibleIds, string[] LocationPaths, string? DriverName, DateTime? DriverDate, string? DriverInf,
        string? DriverSection, string? MatchingId, uint? Rank, DriverStorePackage? Store);

    internal static DeviceProperties ReadDeviceProperties(string instanceId)
    {
        var set = SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
        if (set == new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastPInvokeError());
        try
        {
            var device = new DeviceInfo { Size = (uint)Marshal.SizeOf<DeviceInfo>() };
            if (!SetupDiOpenDeviceInfoW(set, instanceId, IntPtr.Zero, 0, ref device))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            var inf = ReadDriverString(set, ref device, DriverInf);
            var details = new DeviceProperties(device.Class, ReadRegistryString(set, ref device, DeviceEnumerator),
                ReadRegistryString(set, ref device, DeviceService), ReadDeviceValues(set, ref device, HardwareIds),
                ReadDeviceValues(set, ref device, CompatibleIds), ReadDeviceValues(set, ref device, LocationPaths),
                ReadDriverString(set, ref device, DriverDisplayName), ReadDriverDate(set, ref device), inf,
                ReadDriverString(set, ref device, DriverInfSection), ReadDriverString(set, ref device, DriverMatchingId),
                ReadDriverRank(set, ref device), Store: null);
            return details with { Store = ReadDriverStorePackage(inf) };
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    static string[] ReadDeviceValues(IntPtr set, ref DeviceInfo device, uint property) =>
        ReadRegistryValue(set, ref device, property) is { Kind: RegistryMultiString, Size: > 0 } value
            ? Encoding.Unicode.GetString(value.Buffer, 0, (int)value.Size).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            : [];

    static DateTime? ReadDriverDate(IntPtr set, ref DeviceInfo device)
    {
        if (ReadDriverValue(set, ref device, DriverDate) is not { Kind: DeviceFileTime, Size: 8 } value) return null;
        var fileTime = BitConverter.ToInt64(value.Buffer);
        if (fileTime <= 0 || fileTime > DateTime.MaxValue.ToFileTimeUtc()) return null;
        return DateTime.FromFileTimeUtc(fileTime);
    }

    static uint? ReadDriverRank(IntPtr set, ref DeviceInfo device) =>
        ReadDriverValue(set, ref device, DriverRank) is { Kind: DeviceUInt32, Size: 4 } value
            ? BitConverter.ToUInt32(value.Buffer) : null;

    static DriverStorePackage? ReadDriverStorePackage(string? inf)
    {
        if (string.IsNullOrWhiteSpace(inf) || !inf.Equals(Path.GetFileName(inf), StringComparison.Ordinal) ||
            !string.Equals(Path.GetExtension(inf), ".inf", StringComparison.OrdinalIgnoreCase)) return null;
        var publishedInf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", inf);
        var path = FindDriverStoreInf(publishedInf);
        if (path == null) return null;
        var directory = Path.GetDirectoryName(path);
        if (directory == null || !Path.IsPathFullyQualified(path)) return null;
        var signature = ReadDriverSignature(path) ?? ReadDriverSignature(publishedInf);
        string[] files = [];
        try
        {
            // The API returns one package's INF and its directory, which contains the staged package payload.
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint
            };
            files = Directory.EnumerateFiles(directory, "*", options).Take(PackageFileDisplayLimit + 1)
                .Select(file => Path.GetRelativePath(directory, file)).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return new DriverStorePackage(path, signature, files.Take(PackageFileDisplayLimit).ToArray(), files.Length > PackageFileDisplayLimit);
    }

    static string? FindDriverStoreInf(string publishedInf)
    {
        var buffer = new StringBuilder(1024);
        if (SetupGetInfDriverStoreLocationW(publishedInf, IntPtr.Zero, null, buffer, (uint)buffer.Capacity, out var needed))
            return buffer.ToString();
        if (Marshal.GetLastPInvokeError() == BufferTooSmall && needed is > 0 and <= 32767)
        {
            buffer = new StringBuilder((int)needed);
            if (SetupGetInfDriverStoreLocationW(publishedInf, IntPtr.Zero, null, buffer, (uint)buffer.Capacity, out _))
                return buffer.ToString();
        }

        // Some restricted environments cannot resolve the published name. Use Windows' original INF name
        // and surface a repository path only if exactly one package contains the identical INF.
        SetupGetInfInformationW(publishedInf, AbsoluteInfName, null, 0, out var size);
        if (size is 0 or > 1024 * 1024) return null;
        var data = new byte[size];
        if (!SetupGetInfInformationW(publishedInf, AbsoluteInfName, data, size, out _)) return null;
        var original = new OriginalInfInfo { Size = (uint)Marshal.SizeOf<OriginalInfInfo>() };
        if (!SetupQueryInfOriginalFileInformationW(data, 0, IntPtr.Zero, ref original)
            || string.IsNullOrEmpty(original.Inf)
            || original.Inf.IndexOfAny(['*', '?']) >= 0
            || !original.Inf.Equals(Path.GetFileName(original.Inf), StringComparison.Ordinal)) return null;
        try
        {
            var repository = Path.Combine(Environment.SystemDirectory, "DriverStore", "FileRepository");
            var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            using var source = File.OpenRead(publishedInf);
            var hash = SHA256.HashData(source);
            string? match = null;
            foreach (var directory in Directory.EnumerateDirectories(repository, original.Inf + "_*", options))
            {
                var candidate = Path.Combine(directory, original.Inf);
                if (!File.Exists(candidate)) continue;
                using var file = File.OpenRead(candidate);
                if (source.Length != file.Length || !hash.AsSpan().SequenceEqual(SHA256.HashData(file))) continue;
                if (match != null) return null;
                match = candidate;
            }
            return match;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static DriverSignature? ReadDriverSignature(string path)
    {
        var signer = new InfSignerInfo { Size = (uint)Marshal.SizeOf<InfSignerInfo>() };
        if (!SetupVerifyInfFileW(path, IntPtr.Zero, ref signer)) return null;
        return new DriverSignature(signer.Signer, signer.Catalog, signer.Version);
    }

    internal static bool CanImportDriver => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 14393);

    internal static string[]? DriverPackageArguments(string path, bool install)
    {
        if (!Path.IsPathFullyQualified(path) || path.IndexOfAny(['*', '?', '"', '\0']) >= 0 ||
            !string.Equals(Path.GetExtension(path), ".inf", StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) return null;
        return install ? ["/add-driver", path, "/install"] : ["/add-driver", path];
    }

    internal static Task<string> ImportDriverPackage(string path, bool install)
    {
        if (!CanImportDriver) return Task.FromResult("Adding driver packages requires Windows 10 version 1607 or later.");
        if (DriverPackageArguments(path, install) is not { } arguments)
            return Task.FromResult("Choose an existing driver setup information (.inf) file.");
        return RunDeviceCommand(arguments, exit => exit switch
        {
            0 => install ? "Windows added the package and applied it where its driver ranking permitted." : "Windows added the driver package.",
            1641 or RestartRequired => "Windows reports that a restart is required to finish the driver change.",
            NoMoreItems when install => "Windows found no matching device that needed this driver.",
            _ => $"Windows could not add the driver package (code {exit})."
        });
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct InfSignerInfo
    {
        public uint Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Catalog;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Signer;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Version;
        public uint Score;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct OriginalInfInfo
    {
        public uint Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Inf;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Catalog;
    }

    [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true)]
    static extern IntPtr SetupDiCreateDeviceInfoList(IntPtr classId, IntPtr owner);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern bool SetupDiOpenDeviceInfoW(IntPtr set, string instanceId, IntPtr owner, uint flags, ref DeviceInfo device);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern bool SetupGetInfDriverStoreLocationW(string inf, IntPtr alternatePlatform, string? locale, StringBuilder path,
        uint capacity, out uint required);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern bool SetupVerifyInfFileW(string inf, IntPtr alternatePlatform, ref InfSignerInfo signer);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern bool SetupGetInfInformationW(string inf, uint searchControl, [Out] byte[]? info, uint capacity, out uint required);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern bool SetupQueryInfOriginalFileInformationW(byte[] info, uint index, IntPtr alternatePlatform, ref OriginalInfInfo original);
}
