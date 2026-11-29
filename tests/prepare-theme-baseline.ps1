param([Parameter(Mandatory)][string]$BeforeDirectory)
$ErrorActionPreference = 'Stop'
$before = (Resolve-Path -LiteralPath $BeforeDirectory).Path
$proposal = Split-Path -Parent $PSScriptRoot
if ($before -eq $proposal) { throw 'The baseline must be a separate, clean checkout.' }
$utf8 = [Text.UTF8Encoding]::new($false)
$desktop = Join-Path $before desktop
$path = Join-Path $desktop FylrWindow.cs
$text = [IO.File]::ReadAllText($path).Replace("`r`n","`n")
$proposedText = [IO.File]::ReadAllText((Join-Path $proposal 'desktop/FylrWindow.cs')).Replace("`r`n","`n")
# Copy only the screenshot-specific insertions. Require the same surrounding stock lines on both versions.
function Add-ReviewCode([string]$First, [string]$Last) {
    $suffix = $proposedText.IndexOf($Last, [StringComparison]::Ordinal)
    if ($suffix -lt 0) { throw "Missing capture anchor: $Last" }
    $prefix = $proposedText.LastIndexOf($First, $suffix, [StringComparison]::Ordinal)
    if ($prefix -lt 0) { throw "Missing capture anchor: $First" }
    $original = $First + "`n" + $Last
    if ($text.IndexOf($original, [StringComparison]::Ordinal) -lt 0) { throw "The baseline layout has changed at $First" }
    $inserted = $proposedText.Substring($prefix, $suffix + $Last.Length - $prefix)
    $script:text = $text.Replace($original, $inserted)
}
Add-ReviewCode '        prefs = visualTest ? new() : session?.Preferences ?? LoadPreferences();' '        if (pickerOnly) RefreshAccentPalette();'
Add-ReviewCode '        RefreshDrives();' '        InitializeTooltipOptions();'
Add-ReviewCode '            window.ApplyBrowserActivation(activation);' '            if (location == null && viewOption >= 0) window.RenderContent();'
# The screenshot routines finish the partial class on both revisions.
$stockCapture = $text.IndexOf('    void QueueScreenshot(string output)', [StringComparison]::Ordinal)
$proposedCapture = $proposedText.IndexOf('    void SaveWindowScreenshot(string file)', [StringComparison]::Ordinal)
if ($stockCapture -lt 0 -or $proposedCapture -lt 0) { throw 'Missing screenshot capture method.' }
$text = $text.Substring(0, $stockCapture) + $proposedText.Substring($proposedCapture)
[IO.File]::WriteAllText($path, $text, $utf8)
foreach ($file in 'ThemeReviewCapture.cs','ReviewDialogCapture.cs') {
    Copy-Item -LiteralPath (Join-Path $proposal "desktop/$file") -Destination (Join-Path $desktop $file)
}
$project = Join-Path $desktop 'Fylr.Desktop.csproj'
$xml = [IO.File]::ReadAllText($project).Replace('</Project>', '<PropertyGroup><DefineConstants>$(DefineConstants);FYLR_REVIEW_BASELINE</DefineConstants></PropertyGroup></Project>')
[IO.File]::WriteAllText($project, $xml, $utf8)
