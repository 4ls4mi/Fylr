using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Fylr;

static class BitLockerRecovery
{
    internal sealed record Password(Guid VolumeId, Guid ProtectorId, string RecoveryPassword)
    {
        public override string ToString() => ProtectorId.ToString("D");
    }
    internal sealed record EncryptionResult(uint Code, bool RestartRequired);

    internal static Task<Password[]> ReadPasswords(string drive, bool createIfMissing, CancellationToken token) =>
        WindowsManagementQuery.RunBitLockerScript<Password>(PasswordScript(drive, createIfMissing), token);

    internal static async Task<EncryptionResult> Encrypt(string drive, Password backedUp, bool systemDrive, CancellationToken token)
    {
        var result = await WindowsManagementQuery.RunBitLockerScript<EncryptionResult>(
            EncryptionScript(drive, backedUp.VolumeId, backedUp.ProtectorId, systemDrive), token);
        return result.Length == 1 ? result[0] : throw new InvalidDataException("Windows did not return an encryption result.");
    }

    internal static string PasswordScript(string drive, bool createIfMissing) => FindVolume(drive) + "\n" + """
        $lock = Invoke-CimMethod -InputObject $volume -MethodName GetLockStatus
        if ($lock.ReturnValue -ne 0 -or $lock.LockStatus -ne 0) { throw 'The volume is locked or unavailable.' }
        $keys = Invoke-CimMethod -InputObject $volume -MethodName GetKeyProtectors -Arguments @{KeyProtectorType=[uint32]3}
        $ids = @($keys.VolumeKeyProtectorID | Where-Object { $_ })
        if ($ids.Count -eq 0 -and __CREATE__) {
            $created = Invoke-CimMethod -InputObject $volume -MethodName ProtectKeyWithNumericalPassword
            if ($created.ReturnValue -ne 0 -or !$created.VolumeKeyProtectorID) { throw 'A recovery password could not be created.' }
            $ids = @($created.VolumeKeyProtectorID)
        }
        $rows = @(
            foreach ($id in $ids) {
                $key = Invoke-CimMethod -InputObject $volume -MethodName GetKeyProtectorNumericalPassword -Arguments @{VolumeKeyProtectorID=[string]$id}
                if ($key.ReturnValue -eq 0 -and $key.NumericalPassword) {
                    [pscustomobject]@{ VolumeId=$volumeId.ToString('D'); ProtectorId=([guid]$id).ToString('D'); RecoveryPassword=[string]$key.NumericalPassword }
                }
            }
        )
        """.Replace("__CREATE__", createIfMissing ? "$true" : "$false", StringComparison.Ordinal);

    internal static string EncryptionScript(string drive, Guid volume, Guid protector, bool systemDrive) => FindVolume(drive) + "\n" + """
        if ($volumeId -ne [guid]'__VOLUME__') { throw 'The selected drive changed.' }
        $state = Invoke-CimMethod -InputObject $volume -MethodName GetConversionStatus
        if ($state.ReturnValue -ne 0 -or $state.ConversionStatus -ne 0) { throw 'This drive is no longer fully decrypted.' }
        $ft = Get-BitLockerVolume -MountPoint $mount
        if (!$ft -or [string]$ft.LockStatus -ne 'Unlocked') { throw 'The volume is locked or unavailable.' }
        $keys = Invoke-CimMethod -InputObject $volume -MethodName GetKeyProtectors -Arguments @{KeyProtectorType=[uint32]3}
        if ($keys.ReturnValue -ne 0 -or !(@($keys.VolumeKeyProtectorID | ForEach-Object { [guid]$_ }) -contains [guid]'__PROTECTOR__')) {
            throw 'The backed up recovery protector is no longer present.'
        }
        $requiresRestart = __SYSTEM__
        $code = [uint32]0
        if ($requiresRestart) {
            if ($mount -ine $env:SystemDrive -or [string]$ft.VolumeType -ne 'OperatingSystem') { throw 'The selected drive is no longer the system drive.' }
            $selected = Invoke-CimMethod -InputObject $volume -MethodName GetKeyProtectors -Arguments @{KeyProtectorType=[uint32]1}
            if (!$selected.VolumeKeyProtectorID) {
                $tpm = Invoke-CimMethod -InputObject $volume -MethodName ProtectKeyWithTPM
                $code = [uint32]$tpm.ReturnValue
            }
            $method = 'EncryptAfterHardwareTest'
        } else {
            if ($mount -ieq $env:SystemDrive -or [string]$ft.VolumeType -notin @('Data','FixedData') -or
                (Get-CimInstance -ClassName Win32_LogicalDisk -Filter "DeviceID='$mount'").DriveType -ne 3) {
                throw 'The selected drive is not fixed data storage.'
            }
            $method = 'Encrypt'
        }
        if ($code -eq 0) {
            $applied = Invoke-CimMethod -InputObject $volume -MethodName $method -Arguments @{EncryptionMethod=[uint32]0; EncryptionFlags=[uint32]0}
            $code = [uint32]$applied.ReturnValue
        }
        $rows = @([pscustomobject]@{ Code=$code; RestartRequired=[bool]($requiresRestart -and $code -eq 0) })
        """.Replace("__VOLUME__", volume.ToString("D"), StringComparison.Ordinal)
            .Replace("__PROTECTOR__", protector.ToString("D"), StringComparison.Ordinal)
            .Replace("__SYSTEM__", systemDrive ? "$true" : "$false", StringComparison.Ordinal);

    static string FindVolume(string drive)
    {
        if (drive.Length != 2 || !char.IsAsciiLetter(drive[0]) || drive[1] != ':')
            throw new ArgumentException("Expected a local Windows drive letter.", nameof(drive));
        return "$mount = '" + drive + "'\n" + """
            $volume = @(Get-CimInstance -Namespace 'root\CIMV2\Security\MicrosoftVolumeEncryption' -ClassName Win32_EncryptableVolume -Filter "DriveLetter='$mount'")
            if ($volume.Count -ne 1 -or $volume[0].DeviceID -notmatch '\{([a-fA-F0-9-]{36})\}') { throw 'BitLocker could not identify this volume.' }
            $volumeId = [guid]$Matches[1]
            $volume = $volume[0]
            """;
    }

    internal static bool ValidPassword(string value)
    {
        var parts = value.Split('-');
        return parts.Length == 8 && parts.All(part => part.Length == 6 && part.All(char.IsAsciiDigit) &&
            int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var digits) && digits < 720896 && digits % 11 == 0);
    }

    internal static string SavePassword(Password key, string drive, string folder)
    {
        if (!ValidPassword(key.RecoveryPassword)) throw new InvalidDataException("Windows did not return a valid recovery password.");
        using var destination = OpenFolder(folder, 0, 3, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
        var resolved = CheckedBackupPath(destination, key.VolumeId);
        var filename = $"BitLocker Recovery Key {key.ProtectorId:D}.txt";
        var file = Path.Combine(resolved, filename);
        using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
        CheckedBackupPath(stream.SafeFileHandle, key.VolumeId);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
        writer.WriteLine("BitLocker Drive Encryption recovery password");
        writer.WriteLine("Drive  " + drive);
        writer.WriteLine("Key identifier  " + key.ProtectorId.ToString("D").ToUpperInvariant());
        writer.WriteLine("Recovery password");
        writer.WriteLine(key.RecoveryPassword);
        writer.Flush();
        stream.Flush(flushToDisk: true);
        return Path.Combine(folder, filename);
    }

    internal static bool BackupMatches(Password key, string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        CheckedBackupPath(stream.SafeFileHandle, key.VolumeId);
        if (stream.Length is <= 0 or > 4096) return false;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Contains(key.RecoveryPassword, StringComparer.Ordinal);
    }

    static string CheckedBackupPath(SafeFileHandle handle, Guid source)
    {
        var path = new StringBuilder(32768);
        // Ask Windows for the opened object's resolved volume GUID, including when a link or mount point was used.
        const uint volumeNameGuid = 1;
        if (!handle.IsInvalid && GetFinalPathNameByHandle(handle, path, (uint)path.Capacity, volumeNameGuid) is uint size &&
            size > 0 && size < path.Capacity)
        {
            var resolved = path.ToString();
            const string prefix = @"\\?\Volume";
            if (resolved.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && resolved.Length >= prefix.Length + 38 &&
                Guid.TryParseExact(resolved.AsSpan(prefix.Length, 38), "B", out var destination) && destination != source)
                return resolved;
        }
        throw new IOException("Choose a folder on a different accessible local drive.");
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode)]
    static extern SafeFileHandle OpenFolder(string path, uint access, uint share, IntPtr security, uint creation, uint attributes, IntPtr template);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode)]
    static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint capacity, uint flags);
}
