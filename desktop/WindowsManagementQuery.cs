using Microsoft.Win32.SafeHandles;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Fylr;

enum WindowsManagementInventory { Updates, Features, BitLocker }

static class WindowsManagementQuery
{
    const int MaximumInventoryBytes = 4 * 1024 * 1024;

    const string Setup = """
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        $env:PSModulePath = Join-Path $PSHOME 'Modules'
        """;

    static string Script(WindowsManagementInventory inventory, bool elevated) => inventory switch
    {
        WindowsManagementInventory.Updates => """
            $byId = @{}
            $read = $false
            try {
                Get-CimInstance -ClassName Win32_QuickFixEngineering | ForEach-Object {
                    if ($_.HotFixID) {
                        $date = if ($_.InstalledOn -is [datetime]) { $_.InstalledOn.ToString('yyyy-MM-dd') } else { [string]$_.InstalledOn }
                        $byId[$_.HotFixID] = [pscustomobject]@{ Id=[string]$_.HotFixID; Title=[string]$_.Description; Date=$date }
                    }
                }
                $read = $true
            } catch {}
            try {
                $session = New-Object -ComObject Microsoft.Update.Session
                $search = $session.CreateUpdateSearcher()
                $search.Online = $false
                $found = $search.Search("IsInstalled=1 and Type='Software'")
                for ($index = 0; $index -lt $found.Updates.Count; $index++) {
                    $update = $found.Updates.Item($index)
                    for ($kb = 0; $kb -lt $update.KBArticleIDs.Count; $kb++) {
                        $id = 'KB' + $update.KBArticleIDs.Item($kb)
                        $date = if ($byId.ContainsKey($id)) { $byId[$id].Date } else { '' }
                        $byId[$id] = [pscustomobject]@{ Id=$id; Title=[string]$update.Title; Date=$date }
                    }
                }
                $read = $true
            } catch {}
            if (!$read) { throw 'Windows did not grant access to the installed update inventory.' }
            $rows = @($byId.Values)
            """,
        WindowsManagementInventory.Features when elevated => """
            $captions = @{}
            try { Get-CimInstance -ClassName Win32_OptionalFeature | ForEach-Object { $captions[$_.Name] = $_ } } catch {}
            $rows = @(Get-WindowsOptionalFeature -Online | ForEach-Object {
                [pscustomobject]@{ Name=[string]$_.FeatureName; Caption=[string]$captions[$_.FeatureName].Caption; Description=[string]$captions[$_.FeatureName].Description; State=$_.State.ToString() }
            })
            """,
        WindowsManagementInventory.Features => """
            $states = @{ 1='Enabled'; 2='Disabled'; 3='Absent'; 4='Unknown' }
            $rows = @(Get-CimInstance -ClassName Win32_OptionalFeature | ForEach-Object {
                [pscustomobject]@{ Name=[string]$_.Name; Caption=[string]$_.Caption; Description=[string]$_.Description; State=[string]$states[[int]$_.InstallState] }
            })
            """,
        WindowsManagementInventory.BitLocker => """
            $rows = @(Get-BitLockerVolume | ForEach-Object {
                [pscustomobject]@{
                    MountPoint=[string]$_.MountPoint; VolumeType=[string]$_.VolumeType; VolumeStatus=[string]$_.VolumeStatus
                    ProtectionStatus=[string]$_.ProtectionStatus; LockStatus=[string]$_.LockStatus; Method=[string]$_.EncryptionMethod
                    Percentage=[int]$_.EncryptionPercentage; AutoUnlockEnabled=[bool]$_.AutoUnlockEnabled
                }
            })
            """,
        _ => throw new ArgumentOutOfRangeException(nameof(inventory))
    };

    internal static async Task<T[]> Read<T>(WindowsManagementInventory inventory, bool elevated, CancellationToken token)
    {
        var command = Setup + "\n" + Script(inventory, elevated) + "\n" + "$result = ConvertTo-Json -InputObject @($rows) -Depth 4 -Compress";
        var json = elevated ? await ReadWithApproval(command, token).ConfigureAwait(false) :
            await ReadFromProcess(command + "\n$bytes = [System.Text.Encoding]::UTF8.GetBytes($result)\n[Console]::OpenStandardOutput().Write($bytes, 0, $bytes.Length)", token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T[]>(json) ?? throw new InvalidDataException("Windows did not return an inventory.");
    }

    internal static async Task<T[]> RunBitLockerScript<T>(string script, CancellationToken token)
    {
        var command = Setup + "\n" + script + "\n" + "$result = ConvertTo-Json -InputObject @($rows) -Depth 4 -Compress";
        var json = await ReadWithApproval(command, token, authenticateServer: true).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T[]>(json) ?? throw new InvalidDataException("Windows did not return the approved BitLocker result.");
    }

    static ProcessStartInfo PowerShell(string script)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        { WorkingDirectory = Environment.SystemDirectory };
        foreach (var value in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) })
            start.ArgumentList.Add(value);
        return start;
    }

    static async Task<string> ReadFromProcess(string command, CancellationToken token)
    {
        var start = PowerShell(command);
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.StandardOutputEncoding = Encoding.UTF8;
        using var process = Process.Start(start) ?? throw new IOException("Windows PowerShell did not start.");
        try
        {
            var output = ReadBounded(process.StandardOutput.BaseStream, token);
            var errors = process.StandardError.ReadToEndAsync(token);
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            await errors.ConfigureAwait(false);
            var result = await output.ConfigureAwait(false);
            if (process.ExitCode != 0) throw new UnauthorizedAccessException("Windows did not grant access to the inventory.");
            return result;
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
        }
    }

    static async Task<string> ReadWithApproval(string command, CancellationToken token, bool authenticateServer = false)
    {
        using var user = WindowsIdentity.GetCurrent();
        var sid = user.User ?? throw new UnauthorizedAccessException("The current Windows account could not be identified.");
        var security = new PipeSecurity();
        security.SetOwner(sid);
        security.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.ReadWrite, AccessControlType.Allow));
        var pipeName = "Fylr.Management." + Guid.NewGuid().ToString("N");
        using var pipe = NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 0, 0, security);
        var serverCheck = authenticateServer ? """
            $parameters = @'
            [DllImport("kernel32.dll", ExactSpelling=true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint id);
            '@
            Add-Type -Namespace Fylr -Name ApprovedPipe -MemberDefinition $parameters -UsingNamespace System.Runtime.InteropServices -ErrorAction Stop
            [uint32]$server = 0
            if (![Fylr.ApprovedPipe]::GetNamedPipeServerProcessId($pipe.SafePipeHandle, [ref]$server) -or $server -ne __PID__) { exit 24 }
            """ .Replace("__PID__", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal) : "";
        var script = """
            $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', '__PIPE__', [System.IO.Pipes.PipeDirection]::Out)
            try {
                $pipe.Connect(15000)
                __CHECK__
                __COMMAND__
                $bytes = [System.Text.Encoding]::UTF8.GetBytes($result)
                $pipe.Write($bytes, 0, $bytes.Length)
            } catch { exit 23 } finally { $pipe.Dispose() }
            """.Replace("__PIPE__", pipeName, StringComparison.Ordinal).Replace("__CHECK__", serverCheck, StringComparison.Ordinal)
                .Replace("__COMMAND__", command, StringComparison.Ordinal);
        var start = PowerShell(script);
        start.UseShellExecute = true;
        start.Verb = "runas";
        start.WindowStyle = ProcessWindowStyle.Hidden;
        using var process = Process.Start(start) ?? throw new IOException("Windows did not start the approved query.");
        using var running = CancellationTokenSource.CreateLinkedTokenSource(token);
        var exited = process.WaitForExitAsync(running.Token);
        try
        {
            var accepted = pipe.WaitForConnectionAsync(running.Token);
            await Task.WhenAny(accepted, exited).ConfigureAwait(false);
            if (!accepted.IsCompletedSuccessfully)
            {
                token.ThrowIfCancellationRequested();
                throw new UnauthorizedAccessException("Windows did not return the approved inventory.");
            }
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var clientId) || clientId != (uint)process.Id)
                throw new UnauthorizedAccessException("Windows returned an unexpected inventory connection.");
            var response = await ReadBounded(pipe, running.Token).ConfigureAwait(false);
            if (response.Length == 0) throw new UnauthorizedAccessException("Windows did not complete the approved request.");
            return response;
        }
        finally { await running.CancelAsync().ConfigureAwait(false); }
    }

    static async Task<string> ReadBounded(Stream source, CancellationToken token)
    {
        using var output = new MemoryStream();
        var buffer = new byte[16384];
        int count;
        while ((count = await source.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
        {
            if (output.Length + count > MaximumInventoryBytes) throw new InvalidDataException("The Windows inventory is too large to display.");
            output.Write(buffer, 0, count);
        }
        return Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length);
    }

    internal static async Task<int> RunApprovedTool(string executable, string[] arguments, bool visible = false)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, executable))
        {
            UseShellExecute = true, Verb = "runas",
            WorkingDirectory = Environment.SystemDirectory,
            WindowStyle = visible ? ProcessWindowStyle.Normal : ProcessWindowStyle.Hidden
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("Windows did not start the requested operation.");
        await process.WaitForExitAsync().ConfigureAwait(false);
        return process.ExitCode;
    }

    internal static bool ExpectedFailure(Exception error) => error is IOException or UnauthorizedAccessException or
        OperationCanceledException or JsonException or Win32Exception or InvalidOperationException or System.Security.SecurityException;

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);
}
