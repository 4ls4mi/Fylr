param([Parameter(Mandatory)][string] $AppPath)

$ErrorActionPreference = 'Stop'
$AppPath = (Get-Item -LiteralPath $AppPath).FullName
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$profile = Join-Path $tempRoot ("Fylr-launch-smoke-" + [Guid]::NewGuid().ToString("N"))
$folder = Join-Path $profile 'fixture-folder'
$preferences = Join-Path $profile 'preferences.json'
$taskLocation = '@windows:control:Fylr.TaskManager'
$processes = [Collections.Generic.List[Diagnostics.Process]]::new()

Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class FylrSmokeWindows
{
    delegate bool WindowCallback(IntPtr window, IntPtr ignored);
    [DllImport("user32")] static extern bool EnumWindows(WindowCallback callback, IntPtr ignored);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr window, StringBuilder title, int size);
    [DllImport("user32")] public static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    public static Dictionary<string, IntPtr> Titles(int process)
    {
        var result = new Dictionary<string, IntPtr>();
        EnumWindows((window, ignored) =>
        {
            uint owner;
            GetWindowThreadProcessId(window, out owner);
            if (owner != process || !IsWindowVisible(window)) return true;
            var title = new StringBuilder(512);
            if (GetWindowText(window, title, title.Capacity) > 0) result[title.ToString()] = window;
            return true;
        }, IntPtr.Zero);
        return result;
    }
}
'@

function Save-BrowserFixture([string[]] $Tabs, [int] $Active) {
    @{ WindowsReplacementEnabled = $false; PreviousTabs = $Tabs; PreviousActiveTab = $Active; RestoreTabs = $true } |
        ConvertTo-Json -Compress | Set-Content -LiteralPath $preferences -Encoding UTF8
}

function Start-BrowserFixture([string] $Arguments = '') {
    $start = [Diagnostics.ProcessStartInfo]::new($AppPath, $Arguments)
    $start.UseShellExecute = $false
    $start.EnvironmentVariables['FYLR_DATA_DIR'] = $profile
    $process = [Diagnostics.Process]::Start($start)
    $processes.Add($process)
    return $process
}

function Find-FixtureWindow([Diagnostics.Process] $Process, [string] $Prefix) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($Process.HasExited) { throw "Fixture process exited before opening $Prefix." }
        $titles = [FylrSmokeWindows]::Titles($Process.Id)
        foreach ($title in $titles.Keys) {
            if ($title.StartsWith($Prefix, [StringComparison]::OrdinalIgnoreCase)) { return $titles[$title] }
        }
        Start-Sleep -Milliseconds 100
    } while ($watch.Elapsed.TotalSeconds -lt 15)
    throw "Expected window '$Prefix', found $($titles.Keys -join ', ')."
}

function Close-FixtureWindow([IntPtr] $Window) {
    if (![FylrSmokeWindows]::PostMessage($Window, 0x10, [IntPtr]::Zero, [IntPtr]::Zero)) {
        throw 'Windows could not close the fixture window.'
    }
}

try {
    New-Item -ItemType Directory -Path $folder | Out-Null
    Save-BrowserFixture @($taskLocation) 0
    $ordinary = Start-BrowserFixture
    Close-FixtureWindow (Find-FixtureWindow $ordinary 'This PC')
    if (!$ordinary.WaitForExit(12000)) { throw 'The This PC fixture did not exit.' }
    Write-Host 'PASS: a legacy Task Manager-only session opens This PC on ordinary launch.'

    Save-BrowserFixture @($folder, $taskLocation) 1
    @{
        Since = '2026-01-01T00:00:00'
        Entries = @(
            @{ Name = 'Fixture App'; CpuSeconds = 1; IoBytes = 2; PeakMemory = 3 }
            @{ Name = 'fixture app'; CpuSeconds = 4; IoBytes = 5; PeakMemory = 6 }
        )
    } | ConvertTo-Json -Depth 4 -Compress | Set-Content -LiteralPath (Join-Path $profile 'task-manager-history.json') -Encoding UTF8
    $primary = Start-BrowserFixture '--taskmgr-desktop'
    $tool = Find-FixtureWindow $primary 'Task Manager'
    $null = Start-BrowserFixture
    $browser = Find-FixtureWindow $primary 'fixture-folder'
    if ($browser -eq $tool) { throw 'Normal launch reused the dedicated Task Manager window.' }
    Close-FixtureWindow $browser
    Start-Sleep -Milliseconds 500
    Close-FixtureWindow $tool
    if (!$primary.WaitForExit(12000)) { throw 'The Task Manager fixture did not exit.' }
    $saved = Get-Content -LiteralPath $preferences -Raw | ConvertFrom-Json
    if ($saved.PreviousTabs -notcontains $folder -or $saved.PreviousTabs -contains $taskLocation) {
        throw 'Closing Task Manager last replaced the saved browser tabs.'
    }
    $restored = Start-BrowserFixture
    Close-FixtureWindow (Find-FixtureWindow $restored 'fixture-folder')
    if (!$restored.WaitForExit(12000)) { throw 'The restored browser fixture did not exit.' }
    Write-Host 'PASS: explicit Task Manager and normal launches open separate windows and preserve saved browser tabs.'
    Write-Host 'PASS: Task Manager opens with legacy app history containing capitalization variants.'
}
finally {
    foreach ($process in $processes) {
        if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
        $process.Dispose()
    }
    if (Test-Path -LiteralPath $profile) {
        $resolved = (Resolve-Path -LiteralPath $profile).ProviderPath
        if ($resolved.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -and
            (Split-Path -Leaf $resolved).StartsWith('Fylr-launch-smoke-', [StringComparison]::Ordinal)) {
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}
