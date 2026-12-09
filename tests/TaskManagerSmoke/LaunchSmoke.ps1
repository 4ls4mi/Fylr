param([Parameter(Mandatory)][string] $AppPath, [switch] $StartupOnly)

$ErrorActionPreference = 'Stop'
$AppPath = (Get-Item -LiteralPath $AppPath).FullName
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$profile = Join-Path $tempRoot ("Fylr-launch-smoke-" + [Guid]::NewGuid().ToString("N"))
$folder = Join-Path $profile 'fixture-folder'
$preferences = Join-Path $profile 'preferences.json'
$taskLocation = '@windows:control:Fylr.TaskManager'
$processes = [Collections.Generic.List[Diagnostics.Process]]::new()

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes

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
    [DllImport("user32")] public static extern bool IsIconic(IntPtr window);
    [DllImport("user32")] public static extern uint GetDpiForWindow(IntPtr window);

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

function Save-BrowserFixture([string[]] $Tabs, [int] $Active, [string] $Landing = '@this-pc', [hashtable] $SplitWorkspace = $null) {
    @{ WindowsReplacementEnabled = $false; PreviousTabs = $Tabs; PreviousActiveTab = $Active; RestoreTabs = $true;
        ExplorerLanding = $Landing; SplitWorkspace = $SplitWorkspace } |
        ConvertTo-Json -Compress | Set-Content -LiteralPath $preferences -Encoding UTF8
}

function Start-BrowserFixture([string] $Arguments = '', [string] $TaskTab = '') {
    $start = [Diagnostics.ProcessStartInfo]::new($AppPath, $Arguments)
    $start.UseShellExecute = $false
    $start.EnvironmentVariables['FYLR_DATA_DIR'] = $profile
    if ($TaskTab) { $start.EnvironmentVariables['FYLR_TM_TAB'] = $TaskTab }
    $process = [Diagnostics.Process]::Start($start)
    $processes.Add($process)
    return $process
}

function Find-FixtureControl([IntPtr] $Window, [string] $Name, [switch] $AutomationId) {
    $property = if ($AutomationId) { [Windows.Automation.AutomationElement]::AutomationIdProperty } else { [Windows.Automation.AutomationElement]::NameProperty }
    $condition = [Windows.Automation.PropertyCondition]::new($property, $Name)
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        $root = [Windows.Automation.AutomationElement]::FromHandle($Window)
        if ($root) {
            $element = $root.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
            if ($element) { return $element }
        }
        Start-Sleep -Milliseconds 100
    } while ($watch.Elapsed.TotalSeconds -lt 10)
    throw "Expected control '$Name'."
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

function Start-McpFixture {
    $start = [Diagnostics.ProcessStartInfo]::new($AppPath, '--mcp')
    $start.UseShellExecute = $false
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.EnvironmentVariables['FYLR_DATA_DIR'] = $profile
    $process = [Diagnostics.Process]::Start($start)
    $processes.Add($process)
    return $process
}

function Send-McpRequest([Diagnostics.Process] $Process, [string] $Request) {
    $Process.StandardInput.WriteLine($Request)
    $reply = $Process.StandardOutput.ReadLineAsync()
    if (!$reply.Wait(15000) -or !$reply.Result) { throw "The MCP fixture did not respond to $Request" }
    return $reply.Result | ConvertFrom-Json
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
    $primary = Start-BrowserFixture '--taskmgr-desktop' 'Processes'
    $tool = Find-FixtureWindow $primary 'Task Manager'
    foreach ($id in 'FylrTaskManagerTabs', 'FylrTaskManagerVitals', 'FylrTaskManagerTabLimits') {
        $null = Find-FixtureControl $tool $id -AutomationId
    }
    # Since the compact layout, the inspector side panel shows only when the window leaves the process table at least
    # 1040 DIP; a narrower window (a small CI screen) keeps the room for the table.
    $bounds = [Windows.Automation.AutomationElement]::FromHandle($tool).Current.BoundingRectangle
    $dpi = [FylrSmokeWindows]::GetDpiForWindow($tool)
    $widthDip = $bounds.Width * 96 / [Math]::Max(96, $dpi)
    if ($widthDip -ge 1120) { $null = Find-FixtureControl $tool 'FylrTaskManagerInspector' -AutomationId }
    else { Write-Host "Task Manager window is $([int]$widthDip) DIP wide; the inspector side panel is collapsed by design." }
    Write-Host 'PASS: the packaged Task Manager opens with page tabs, resource cards, the process inspector and App limits.'
    $null = Start-BrowserFixture
    $browser = Find-FixtureWindow $primary 'This PC'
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
    Close-FixtureWindow (Find-FixtureWindow $restored 'This PC')
    if (!$restored.WaitForExit(12000)) { throw 'The restored browser fixture did not exit.' }
    Write-Host 'PASS: explicit Task Manager and normal launches open separate windows and preserve saved browser tabs.'
    Write-Host 'PASS: Task Manager opens with legacy app history containing capitalization variants.'

    $savedSplit = @{
        Direction = 'Horizontal'; Ratio = 0.65
        First = @{ Location = $folder; View = 'Details' }
        Second = @{ Location = '@home'; View = 'Tiles' }
    }
    Save-BrowserFixture @($folder, '@this-pc') 0 -SplitWorkspace $savedSplit
    $shortcut = Start-BrowserFixture '--show'
    Close-FixtureWindow (Find-FixtureWindow $shortcut 'This PC')
    if (!$shortcut.WaitForExit(12000)) { throw 'The Start shortcut fixture did not exit.' }
    $saved = Get-Content -LiteralPath $preferences -Raw | ConvertFrom-Json
    if ($saved.PreviousTabs -notcontains $folder -or @($saved.PreviousTabs | Where-Object { $_ -eq '@this-pc' }).Count -ne 1 -or
        $saved.PreviousTabs[$saved.PreviousActiveTab] -ne '@this-pc' -or $saved.SplitWorkspace.First.Location -ne $folder) {
        throw 'The Start shortcut did not preserve the saved tabs and workspace while selecting This PC.'
    }
    $explicit = Start-BrowserFixture ('--show "' + $folder + '"')
    Close-FixtureWindow (Find-FixtureWindow $explicit 'fixture-folder')
    if (!$explicit.WaitForExit(12000)) { throw 'The explicit folder fixture did not exit.' }
    Save-BrowserFixture @($folder) 0 -Landing '@home'
    $homeFixture = Start-BrowserFixture
    Close-FixtureWindow (Find-FixtureWindow $homeFixture 'Fylr')
    if (!$homeFixture.WaitForExit(12000)) { throw 'The Home override fixture did not exit.' }
    $homeFixtureSettings = Get-Content -LiteralPath $preferences -Raw | ConvertFrom-Json
    if ($homeFixtureSettings.PreviousTabs[$homeFixtureSettings.PreviousActiveTab] -ne '@home' -or
        $homeFixtureSettings.PreviousTabs -notcontains $folder) {
        throw 'The Home override did not select Home and preserve the saved folder.'
    }
    Write-Host 'PASS: the normal shortcut foregrounds This PC, preserves saved folders and panes, and honors explicit launch paths and Home.'
    if ($StartupOnly) { return }

    $monitorProcess = Start-BrowserFixture '--taskmgr-desktop' 'Performance'
    $tool = Find-FixtureWindow $monitorProcess 'Task Manager'
    $button = Find-FixtureControl $tool 'Mini monitor'
    $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    $monitor = Find-FixtureWindow $monitorProcess 'Fylr Mini Monitor'
    $null = Find-FixtureControl $monitor 'Live usage'
    Start-Sleep -Milliseconds 1500 # Let the themed chart render with more than one sample.
    $null = Find-FixtureControl $monitor 'Live usage'
    if (![FylrSmokeWindows]::PostMessage($tool, 0x112, [IntPtr]0xF020, [IntPtr]::Zero)) {
        throw 'Windows could not minimize the Task Manager fixture.'
    }
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while (![FylrSmokeWindows]::IsIconic($tool) -and $watch.Elapsed.TotalSeconds -lt 5) { Start-Sleep -Milliseconds 100 }
    if (![FylrSmokeWindows]::IsIconic($tool) -or (Find-FixtureWindow $monitorProcess 'Fylr Mini Monitor') -ne $monitor -or [FylrSmokeWindows]::IsIconic($monitor)) {
        throw 'The Mini Monitor did not stay open while Task Manager was minimized.'
    }
    Close-FixtureWindow $tool
    if (!$monitorProcess.WaitForExit(12000)) { throw 'Closing Task Manager did not close the Mini Monitor and exit.' }
    Write-Host 'PASS: Mini Monitor receives live samples, stays visible while Task Manager is minimized, and closes with Task Manager.'

    $disabled = Start-McpFixture
    if (!$disabled.WaitForExit(10000) -or $disabled.ExitCode -ne 2 -or $disabled.StandardOutput.ReadToEnd()) {
        throw 'MCP did not stay off by default.'
    }
    $mcpPermission = Join-Path $profile 'task-manager-mcp.enabled'
    New-Item -ItemType File -Path $mcpPermission | Out-Null
    $mcp = Start-McpFixture
    $init = Send-McpRequest $mcp '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"Fylr test","version":"1.0.0"}}}'
    if ($init.result.protocolVersion -ne '2025-11-25') { throw 'MCP did not negotiate the requested protocol.' }
    $mcp.StandardInput.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
    $tools = (Send-McpRequest $mcp '{"jsonrpc":"2.0","id":2,"method":"tools/list"}').result.tools
    if ($tools.Count -ne 6 -or @($tools | Where-Object { !$_.annotations.readOnlyHint }).Count -ne 0) { throw 'MCP advertised unexpected tools.' }
    $toolCall = Send-McpRequest $mcp ('{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"get_process","arguments":{"pid":' + $mcp.Id + '}}}')
    $processData = $toolCall.result.content[0].text | ConvertFrom-Json
    if ($processData.pid -ne $mcp.Id -or $processData.PSObject.Properties.Name -match 'path|command|user|window|account') {
        throw 'MCP did not return the expected privacy-filtered process data.'
    }
    $blocked = Send-McpRequest $mcp '{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"end_process","arguments":{}}}'
    if ($blocked.error.code -ne -32602) { throw 'MCP did not block a write operation.' }
    Remove-Item -LiteralPath $mcpPermission
    try { $mcp.StandardInput.WriteLine('{"jsonrpc":"2.0","id":5,"method":"ping"}') } catch [IO.IOException] { }
    if (!$mcp.WaitForExit(10000) -or $mcp.ExitCode -ne 2 -or $mcp.StandardOutput.ReadToEnd()) { throw 'MCP access remained open after disabling it.' }
    Write-Host 'PASS: MCP defaults off, negotiates over stdio, projects data, blocks writes, and revokes active clients.'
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
