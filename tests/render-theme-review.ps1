param(
    [Parameter(Mandatory)][string]$BeforeExe,
    [Parameter(Mandatory)][string]$AppPath,
    [Parameter(Mandatory)][string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
$root = [IO.Directory]::CreateDirectory($OutputDirectory).FullName
$before = (Get-Item -LiteralPath $BeforeExe).FullName
$after = (Get-Item -LiteralPath $AppPath).FullName
$temp = Join-Path ([IO.Path]::GetTempPath()) ('fylr-theme-review-' + [Guid]::NewGuid().ToString('N'))
$alias = $null

function Render-Window($App, $Style, $Scene, $Location, $View, [string[]]$Extra) {
    $png = Join-Path $root "$Style-$Scene.png"
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $App
    $start.UseShellExecute = $false
    $start.Environment['FYLR_REVIEW_FIXTURE'] = $fixture
    foreach ($arg in @('--screenshot', $png, $Location, '--view', $View, '--offscreen', "--review-style=$Style") + $Extra) {
        if (![string]::IsNullOrEmpty($arg)) { $start.ArgumentList.Add($arg) }
    }
    $process = [Diagnostics.Process]::Start($start)
    try {
        if (!$process.WaitForExit(70000)) {
            $process.Kill()
            $process.WaitForExit()
            throw "$Style $Scene timed out."
        }
        if ($process.ExitCode -ne 0 -or ![IO.File]::Exists($png)) {
            throw "$Style $Scene capture failed, exit $($process.ExitCode)."
        }
        $image = [Drawing.Bitmap]::new($png)
        try {
            $minWidth = if ($Scene -eq 'menu') { 200 } else { 320 }
            if ($image.Width -lt $minWidth -or $image.Height -lt 100) { throw "Incomplete $Style $Scene image." }
            $colors = [Collections.Generic.HashSet[int]]::new()
            for ($y=1; $y -lt $image.Height; $y+=13) {
                for ($x=1; $x -lt $image.Width; $x+=17) { [void]$colors.Add($image.GetPixel($x,$y).ToArgb()) }
            }
            if ($colors.Count -lt 15) { throw "Blank $Style $Scene image." }
        } finally { $image.Dispose() }
        Write-Host "$Style $Scene capture complete"
    } finally { $process.Dispose() }
}

try {
    Add-Type -AssemblyName System.Drawing
    $storage = [IO.Directory]::CreateDirectory($temp).FullName
    # The common snapshot uses a fresh drive alias and test-only files, independent of user paths.
    $taken = [IO.DriveInfo]::GetDrives().Name
    $available = @('D','X','Y','W','V','U') | Where-Object { $taken -notcontains "${_}:\" } | Select-Object -First 1
    if (!$available) { throw 'A temporary drive letter is required for the isolated fixture.' }
    $candidate = "${available}:"
    & subst.exe $candidate $storage
    if ($LASTEXITCODE -ne 0) { throw 'Unable to map the synthetic review drive.' }
    $alias = $candidate
    $fixture = [IO.Directory]::CreateDirectory("${alias}\Workspace").FullName
    foreach ($folder in 'Games','Projects','Audio','Pictures') {
        [IO.Directory]::CreateDirectory((Join-Path $fixture $folder)) | Out-Null
    }
    [IO.File]::WriteAllText((Join-Path $fixture 'session.rig'), 'Synthetic Fylr session')
    [IO.File]::WriteAllText((Join-Path $fixture 'notes.txt'), 'Project notes')
    foreach ($pair in @(@('Games/level.pak', 8388608), @('Projects/scene.json', 2048), @('Audio/cue.wav', 8192))) {
        $s = [IO.File]::Create((Join-Path $fixture $pair[0]))
        try { $s.SetLength($pair[1]) } finally { $s.Dispose() }
    }
    Copy-Item -LiteralPath $before -Destination (Join-Path $fixture 'Fylr.exe')
    $ico = Join-Path (Split-Path -Parent $PSScriptRoot) 'desktop/Fylr.ico'
    Copy-Item -LiteralPath $ico -Destination (Join-Path $fixture 'Games/cover.ico')
    [IO.File]::WriteAllText((Join-Path $fixture 'Games/desktop.ini'), "[.ShellClassInfo]`r`nIconResource=cover.ico,0`r`n", [Text.Encoding]::Unicode)
    $stamp = [DateTime]::SpecifyKind([DateTime]::new(2026,11,1,12,0,0),[DateTimeKind]::Utc)
    foreach ($entry in [IO.Directory]::EnumerateFileSystemEntries($fixture,'*',[IO.SearchOption]::AllDirectories)) {
        if ([IO.Directory]::Exists($entry)) { [IO.Directory]::SetLastWriteTimeUtc($entry,$stamp) }
        else { [IO.File]::SetLastWriteTimeUtc($entry,$stamp) }
    }
    (Get-Item -LiteralPath (Join-Path $fixture 'Games')).Attributes = [IO.FileAttributes]::Directory -bor [IO.FileAttributes]::ReadOnly
    $panel = '@windows:shell:::{21EC2020-3AEA-1069-A2DD-08002B30309D}'
    foreach ($style in 'before','mint','enamel','violet') {
        $executable = if ($style -eq 'before') { $before } else { $after }
        $extra = if ($style -eq 'mint') { @('--review-sounds='+(Join-Path $root sounds)) } else { @() }
        Render-Window $executable $style home '--this-pc' Tiles $extra
        Render-Window $executable $style home-list '--this-pc' List @()
        Render-Window $executable $style home-details '--this-pc' Details @()
        Render-Window $executable $style grid $fixture Tiles @('--review-hover=Games')
        Render-Window $executable $style list $fixture List @('--review-hover=Games')
        Render-Window $executable $style control-panel $panel Tiles @()
        Render-Window $executable $style settings '@settings' Tiles @()
        Render-Window $executable $style delete $fixture Tiles @('--review-dialog=delete')
    }
    # Shell extensions available on the Windows runner can affect the native context menu.
    # Preserve the complete set of primary views if a particular shell menu is unavailable.
    foreach ($style in 'before','mint','enamel','violet') {
        $executable = if ($style -eq 'before') { $before } else { $after }
        try { Render-Window $executable $style menu $fixture Tiles @('--review-dialog=menu') }
        catch {
            $partial = Join-Path $root "$style-menu.png"
            if (Test-Path -LiteralPath $partial) { Remove-Item -LiteralPath $partial }
            Write-Warning "Native context menu capture unavailable for ${style}: $_"
        }
    }
} finally {
    if ($alias) { & subst.exe $alias /d }
    if ([IO.Directory]::Exists($temp)) { Remove-Item -LiteralPath $temp -Force -Recurse }
}
