param(
    [Parameter(Mandatory)][string]$AppPath,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$BeforeExe
)
$ErrorActionPreference = 'Stop'
$root = [IO.Directory]::CreateDirectory($OutputDirectory).FullName
$after = (Get-Item -LiteralPath $AppPath).FullName
$temp = Join-Path ([IO.Path]::GetTempPath()) ('fylr-theme-review-' + [Guid]::NewGuid().ToString('N'))
$alias = $null

function Check-Window($Style, $Scene) {
    $path = Join-Path $root "$Style-$Scene.png"
    $image = [Drawing.Bitmap]::new($path)
    try {
        if ($image.Width -lt 320 -or $image.Height -lt 100) { throw "Incomplete $Style $Scene image." }
        $colors = [Collections.Generic.HashSet[int]]::new()
        for ($y=1; $y -lt $image.Height; $y+=13) {
            for ($x=1; $x -lt $image.Width; $x+=17) { [void]$colors.Add($image.GetPixel($x,$y).ToArgb()) }
        }
        if ($colors.Count -lt 15) { throw "Blank $Style $Scene image." }
    } finally { $image.Dispose() }
    Write-Host "$Style $Scene capture complete"
}

function Render-Window($Style, $Scene, $Location, $View, [string[]]$Extra) {
    $png = Join-Path $root "$Style-$Scene.png"
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $after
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
        Check-Window $Style $Scene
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
    $logoFile = if ($BeforeExe) { (Get-Item -LiteralPath $BeforeExe).FullName } else { $after }
    Copy-Item -LiteralPath $logoFile -Destination (Join-Path $fixture 'Fylr.exe')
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
    foreach ($style in 'mint','enamel','violet') {
        Render-Window $style grid-rest $fixture Tiles @('--review-interactions')
        foreach ($scene in 'grid-hover','file-hover','button-hover','sidebar-hover') {
            Check-Window $style $scene
        }
        $manifest = Get-Content -LiteralPath (Join-Path $root "$style-targets.json") -Raw | ConvertFrom-Json
        foreach ($key in 'games','file','button','sidebar') {
            $r = $manifest.targets.$key
            if ($null -eq $r -or $r.width -le 0 -or $r.height -le 0 -or
                $r.x -lt 0 -or $r.y -lt 0 -or $r.x + $r.width -gt $manifest.width -or $r.y + $r.height -gt $manifest.height) {
                throw "Invalid $style hotspot for $key."
            }
        }
        Render-Window $style home '--this-pc' List @()
        Check-Window $style home-open
        Render-Window $style list-hover $fixture List @('--review-hover=Games')
        Render-Window $style control-panel $panel Tiles @()
        Render-Window $style settings '@settings' Tiles @()
    }
} finally {
    if ($alias) { & subst.exe $alias /d }
    if ([IO.Directory]::Exists($temp)) { Remove-Item -LiteralPath $temp -Force -Recurse }
}
