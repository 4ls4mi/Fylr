using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using Microsoft.Win32;

namespace Fylr
{
    // The app and installer share the same ownership check for Windows' Task Manager registration.
    internal static class TaskManagerReplacement
    {
        const string Key = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\taskmgr.exe";
        const string BridgeResource = "Fylr.TaskManagerBridge.exe";
        static readonly string BridgeDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Fylr Task Manager");
        static readonly string BridgeExecutable = Path.Combine(BridgeDirectory, BridgeResource);
        static readonly object MissingDebugger = new object();

        static object RegisteredDebugger()
        {
            using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var key = root.OpenSubKey(Key))
                return key == null ? MissingDebugger : key.GetValue("Debugger", MissingDebugger, RegistryValueOptions.DoNotExpandEnvironmentNames) ?? MissingDebugger;
        }

        static string LegacyCommand(string launcher) { return "\"" + launcher + "\" --taskmgr"; }
        internal static string Command(string launcher) { return "\"" + BridgeExecutable + "\""; }

        internal static bool IsEnabled(string launcher)
        {
            return File.Exists(BridgeExecutable) && string.Equals(RegisteredDebugger() as string, Command(launcher), StringComparison.OrdinalIgnoreCase);
        }

        internal static bool HasRegistration(string launcher)
        {
            return Owns(RegisteredDebugger(), launcher);
        }

        static bool Owns(object debugger, string launcher)
        {
            var command = debugger as string;
            return string.Equals(command, Command(launcher), StringComparison.OrdinalIgnoreCase) ||
                string.Equals(command, LegacyCommand(launcher), StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsOccupiedByAnotherApp(string launcher)
        {
            var debugger = RegisteredDebugger();
            return !ReferenceEquals(debugger, MissingDebugger) && !Owns(debugger, launcher);
        }

        static string PackedBridge()
        {
            using (var source = typeof(TaskManagerReplacement).Assembly.GetManifestResourceStream(BridgeResource))
            {
                if (source == null) throw new IOException("The Task Manager bridge is missing from this build.");
                return Pack(source);
            }
        }

        static string Pack(Stream source)
        {
            using (var buffer = new MemoryStream())
            {
                using (var zip = new GZipStream(buffer, CompressionLevel.Optimal, true)) source.CopyTo(zip);
                return Convert.ToBase64String(buffer.ToArray());
            }
        }

        internal static string Script(bool enable, string launcher)
        {
            var script = RegistrationScript(enable, launcher);
            using (var source = new MemoryStream(Encoding.UTF8.GetBytes(script)))
                return "$data = '" + Pack(source) + "'\n" + @"
$source = New-Object IO.MemoryStream (,[Convert]::FromBase64String($data))
$reader = New-Object IO.StreamReader (New-Object IO.Compression.GZipStream ($source, [IO.Compression.CompressionMode]::Decompress))
try { & ([scriptblock]::Create($reader.ReadToEnd())) } finally { $reader.Dispose() }";
        }

        static string RegistrationScript(bool enable, string launcher)
        {
            return "$path = '" + Key + "'\n" +
                "$ours = '" + Command(launcher).Replace("'", "''") + "'\n" +
                "$legacy = '" + LegacyCommand(launcher).Replace("'", "''") + "'\n" +
                "$bridge = '" + BridgeExecutable.Replace("'", "''") + "'\n" +
                "$payload = '" + (enable ? PackedBridge() : "") + "'\n" +
                "$enable = " + (enable ? "$true" : "$false") + "\n" + BridgeInstaller + @"
$hive = [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine', 'Registry64')
try {
    $key = $hive.OpenSubKey($path, $true)
    if ($null -eq $key) {
        if (-not $enable) { return }
        $key = $hive.CreateSubKey($path)
    }
    try {
        $current = $key.GetValue('Debugger', $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        $currentCommand = $current -as [string]
        $owned = [string]::Equals($currentCommand, $ours, [StringComparison]::OrdinalIgnoreCase) -or
            [string]::Equals($currentCommand, $legacy, [StringComparison]::OrdinalIgnoreCase)
        if ($enable) {
            if ($null -ne $current -and -not $owned) { throw 'Another application is already registered as Task Manager.' }
            Install-Bridge
            $key.SetValue('Debugger', $ours, 'String')
        } elseif ($owned) {
            $key.DeleteValue('Debugger', $false)
            if ([string]::Equals($currentCommand, $ours, [StringComparison]::OrdinalIgnoreCase)) {
                try { Remove-Bridge } catch { }
            }
        }
    } finally { $key.Dispose() }
} finally { $hive.Dispose() }";
        }

        // The elevated operation installs only bytes compiled into the desktop assembly, with an explicit ACL.
        const string BridgeInstaller = @"
function Get-ProtectedBridgeDirectory([bool]$create) {
    $directory = [IO.Path]::GetDirectoryName($bridge)
    $programFiles = New-Object IO.DirectoryInfo ([IO.Path]::GetDirectoryName($directory))
    if (-not [string]::Equals($programFiles.FullName, [Environment]::GetFolderPath('ProgramFiles'), [StringComparison]::OrdinalIgnoreCase)) {
        throw 'The Task Manager bridge must be installed under Program Files.'
    }
    for ($ancestor = $programFiles; $null -ne $ancestor; $ancestor = $ancestor.Parent) {
        if (($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'The Task Manager bridge path crosses a reparse point.' }
    }
    $sidType = [Security.Principal.SecurityIdentifier]
    $trustedInstaller = (New-Object Security.Principal.NTAccount 'NT SERVICE\TrustedInstaller').Translate($sidType).Value
    $trusted = @('S-1-5-18', 'S-1-5-32-544', $trustedInstaller)
    $mutable = [Security.AccessControl.FileSystemRights]'WriteData, AppendData, WriteExtendedAttributes, DeleteSubdirectoriesAndFiles, WriteAttributes, Delete, ChangePermissions, TakeOwnership'
    $parentAcl = $programFiles.GetAccessControl()
    if ($parentAcl.GetOwner($sidType).Value -notin $trusted) { throw 'Program Files has an unexpected owner.' }
    foreach ($rule in $parentAcl.GetAccessRules($true, $true, $sidType)) {
        if ($rule.AccessControlType -eq 'Allow' -and ($rule.PropagationFlags -band [Security.AccessControl.PropagationFlags]::InheritOnly) -eq 0 -and
            $rule.IdentityReference.Value -notin $trusted -and
            (([int]$rule.FileSystemRights -band [int]$mutable) -ne 0 -or ([int]$rule.FileSystemRights -band 0x50000000) -ne 0)) {
            throw 'Program Files is writable by other accounts.'
        }
    }
    $acl = New-Object Security.AccessControl.DirectorySecurity
    $acl.SetSecurityDescriptorSddlForm('O:BAG:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)')
    if ($create) { $folder = [IO.Directory]::CreateDirectory($directory, $acl) }
    else { $folder = New-Object IO.DirectoryInfo $directory; if (-not $folder.Exists) { return $null } }
    if (($folder.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'The Task Manager bridge directory is a reparse point.' }
    $sections = [Security.AccessControl.AccessControlSections]'Access, Owner'
    if ($folder.GetAccessControl($sections).GetSecurityDescriptorSddlForm($sections) -ne $acl.GetSecurityDescriptorSddlForm($sections)) {
        throw 'The Task Manager bridge directory has unexpected permissions.'
    }
    return $folder
}

function Get-BridgeFileAcl {
    $acl = New-Object Security.AccessControl.FileSecurity
    $acl.SetSecurityDescriptorSddlForm('O:BAG:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;0x1200a9;;;BU)')
    return $acl
}

function Confirm-BridgeFile($acl) {
    if (([IO.File]::GetAttributes($bridge) -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw 'The Task Manager bridge is a reparse point.'
    }
    $sections = [Security.AccessControl.AccessControlSections]'Access, Owner'
    if ([IO.File]::GetAccessControl($bridge, $sections).GetSecurityDescriptorSddlForm($sections) -ne $acl.GetSecurityDescriptorSddlForm($sections)) {
        throw 'The Task Manager bridge has unexpected permissions.'
    }
}

function Install-Bridge {
    $folder = Get-ProtectedBridgeDirectory $true
    $acl = Get-BridgeFileAcl
    if ([IO.File]::Exists($bridge)) { Confirm-BridgeFile $acl }
    $packed = New-Object IO.MemoryStream (,[Convert]::FromBase64String($payload))
    $zip = New-Object IO.Compression.GZipStream ($packed, [IO.Compression.CompressionMode]::Decompress)
    $bytes = New-Object IO.MemoryStream
    $next = [IO.Path]::Combine($folder.FullName, [Guid]::NewGuid().ToString() + '.tmp')
    try {
        $zip.CopyTo($bytes)
        [IO.File]::WriteAllBytes($next, $bytes.ToArray())
        [IO.File]::SetAccessControl($next, $acl)
        if ([IO.File]::Exists($bridge)) { [IO.File]::Replace($next, $bridge, $null) }
        else { [IO.File]::Move($next, $bridge) }
    } finally { $bytes.Dispose(); $zip.Dispose(); [IO.File]::Delete($next) }
}

function Remove-Bridge {
    $folder = Get-ProtectedBridgeDirectory $false
    if ($null -eq $folder -or -not [IO.File]::Exists($bridge)) { return }
    Confirm-BridgeFile (Get-BridgeFileAcl)
    [IO.File]::Delete($bridge)
    $folder.Delete($false)
}
";
    }
}
