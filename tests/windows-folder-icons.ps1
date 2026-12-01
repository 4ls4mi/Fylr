param([Parameter(Mandatory)][string] $AppPath)

$ErrorActionPreference = 'Stop'
$AppPath = (Get-Item -LiteralPath $AppPath).FullName
Add-Type -AssemblyName System.Drawing

# A split red/green face remains identifiable after the folder mask, shading and caption.
function New-MarkerIcon([string] $Path) {
    $image = [Drawing.Bitmap]::new(64, 64)
    $graphics = [Drawing.Graphics]::FromImage($image)
    $png = [IO.MemoryStream]::new()
    try {
        $graphics.Clear([Drawing.Color]::Lime)
        $graphics.FillRectangle([Drawing.Brushes]::Red, 0, 0, 32, 64)
        $image.Save($png, [Drawing.Imaging.ImageFormat]::Png)
        $file = [IO.BinaryWriter]::new([IO.File]::Create($Path))
        try {
            # ICONDIR, one ICONDIRENTRY, and its 32-bit PNG image.
            $file.Write([byte[]] (0,0,1,0,1,0,64,64,0,0,1,0,32,0))
            $file.Write([int] $png.Length)
            $file.Write([int] 22)
            $file.Write($png.ToArray())
        } finally { $file.Dispose() }
    } finally { $png.Dispose(); $graphics.Dispose(); $image.Dispose() }
}

function Capture-Tiles([string] $Folder, [string] $ImagePath) {
    # UseShellExecute=false and quoted full paths also support Windows PowerShell 5.1.
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $AppPath
    $start.UseShellExecute = $false
    $start.WorkingDirectory = $temp
    $start.Arguments = '--screenshot "{0}" "{1}" --view "Large icons" --offscreen --capture-info' -f $ImagePath, $Folder
    $process = [Diagnostics.Process]::Start($start)
    try {
        if (!$process.WaitForExit(60000)) {
            $process.Kill()
            $process.WaitForExit()
            throw 'Packaged Fylr timed out capturing the fixture folder.'
        }
        if ($process.ExitCode -ne 0 -or !(Test-Path -LiteralPath $ImagePath)) {
            throw "Fylr screenshot failed (exit $($process.ExitCode))."
        }
    } finally { $process.Dispose() }
}

function Get-MarkerCenters([string] $ImagePath) {
    $image = [Drawing.Bitmap]::new($ImagePath)
    try {
        $best = @()
        for ($y = 0; $y -lt $image.Height; $y += 6) {
            $samples = [Text.StringBuilder]::new()
            for ($x = 0; $x -lt $image.Width; $x += 3) {
                $c = $image.GetPixel($x, $y)
                $signal = if ($c.R -gt 135 -and $c.G -lt 45 -and $c.B -lt 45) { 'R' }
                    elseif ($c.G -gt 135 -and $c.R -lt 45 -and $c.B -lt 45) { 'G' } else { '.' }
                [void] $samples.Append($signal)
            }
            # Each half must occupy >=24 adjacent pixels. A small row icon or accent cannot qualify.
            $bands = [regex]::Matches($samples.ToString(), 'R{8,}[^RG]{0,2}G{8,}')
            if ($bands.Count -gt $best.Count) {
                $best = @($bands | ForEach-Object { 3 * ($_.Index + $_.Value.IndexOf('G')) })
            }
        }
        return $best
    } finally { $image.Dispose() }
}

function Show-CaptureFailure([string] $Path) {
    if (Test-Path -LiteralPath "$Path.txt") { Get-Content -LiteralPath "$Path.txt" | ForEach-Object { Write-Host $_ } }
    $onlyTile = "$Path.fixture-tile.png"
    if (!(Test-Path -LiteralPath $onlyTile)) { return }
    $data = [Convert]::ToBase64String([IO.File]::ReadAllBytes($onlyTile))
    Write-Host 'FYLR_PNG_BEGIN synthetic-folder-tile.png'
    for ($i = 0; $i -lt $data.Length; $i += 2000) {
        Write-Host ("FYLR_PNG " + $data.Substring($i, [Math]::Min(2000, $data.Length - $i)))
    }
    Write-Host 'FYLR_PNG_END'
}

$temp = Join-Path ([IO.Path]::GetTempPath()) ("fylr-icon-test-" + [Guid]::NewGuid().ToString('N'))
try {
    $folder = Join-Path $temp 'Sample folders'
    $names = '01 Resource', '02 Legacy', '03 Conventional', '04 Plain'
    $dirs = @($names | ForEach-Object { [IO.Directory]::CreateDirectory((Join-Path $folder $_)).FullName })
    $marker = Join-Path $temp 'marker.ico'
    New-MarkerIcon $marker
    $reference = Join-Path $temp 'marker-source.png'
    $bytes = [IO.File]::ReadAllBytes($marker)
    [IO.File]::WriteAllBytes($reference, [byte[]]$bytes[22..($bytes.Length - 1)])
    $detected = @(Get-MarkerCenters $reference)
    if ($detected.Count -ne 1) { throw 'The marker detector did not recognize the original ICO payload.' }
    foreach ($dir in $dirs) { [IO.File]::Copy($marker, (Join-Path $dir 'folder.ico')) }

    $baseline = Join-Path $temp 'all-four.png'
    $currentCapture = $baseline
    Capture-Tiles $folder $baseline
    $before = @(Get-MarkerCenters $baseline)
    if ($before.Count -ne 4) { throw "Expected 4 full-size custom folder faces in Large icons, saw $($before.Count)." }

    # Deliberately omit the optional Windows system/read-only attributes.
    $resourceName = "Caf$([char]0xE9), games.ico"
    [IO.File]::Move((Join-Path $dirs[0] 'folder.ico'), (Join-Path $dirs[0] $resourceName))
    $resourceIni = "[.ShellClassInfo]`r`nIconResource=`"$resourceName,0`"`r`n"
    [IO.File]::WriteAllText((Join-Path $dirs[0] 'desktop.ini'), $resourceIni, [Text.UnicodeEncoding]::new($false, $false))

    [IO.File]::Move((Join-Path $dirs[1] 'folder.ico'), (Join-Path $dirs[1] 'legacy.ico'))
    $legacyIni = "[.ShellClassInfo]`r`nIconResource=missing.dll,-21`r`nIconFile=legacy.ico`r`nIconIndex=0`r`n"
    [IO.File]::WriteAllText((Join-Path $dirs[1] 'desktop.ini'), $legacyIni, [Text.Encoding]::Unicode)
    [IO.File]::Move((Join-Path $dirs[3] 'folder.ico'), (Join-Path $dirs[3] 'unrelated.ico'))

    $changed = Join-Path $temp 'assigned-and-plain.png'
    $currentCapture = $changed
    Capture-Tiles $folder $changed
    $after = @(Get-MarkerCenters $changed)
    if ($after.Count -ne 3) { throw "Expected 3 assigned folder faces and 1 plain folder, saw $($after.Count) marker faces." }
    for ($i = 0; $i -lt 3; $i++) {
        if ([Math]::Abs($before[$i] - $after[$i]) -gt 6) { throw "Wrong tile retained artwork at position $($i + 1)." }
    }
    Write-Host 'Packaged Fylr rendered Unicode IconResource, legacy IconFile fallback and folder.ico; the unrelated ICO in the fourth folder stayed off its tile.'
} catch {
    if ($currentCapture) { Show-CaptureFailure $currentCapture }
    throw
} finally {
    if (Test-Path -LiteralPath $temp) { Remove-Item -Recurse -Force -LiteralPath $temp }
}
