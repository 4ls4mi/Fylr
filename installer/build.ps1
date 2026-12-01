$ErrorActionPreference = 'Stop'
$app = Split-Path -Parent $PSScriptRoot
$release = Join-Path $app 'target/release'
$output = Join-Path $app 'target/installer'
$payload = Join-Path $output 'payload'
$archive = Join-Path $output 'Fylr.zip'
$setup = Join-Path $output 'Fylr Setup.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$icon = Join-Path $app 'desktop/Fylr.ico'
$assemblyInfo = Join-Path $output 'SetupVersion.cs'

$versionMatch = [regex]::Match((Get-Content -Raw -LiteralPath (Join-Path $app 'Cargo.toml')), '(?m)^version\s*=\s*"(\d+\.\d+\.\d+)"\s*$')
if (!$versionMatch.Success) { throw 'Expected a numeric major.minor.patch package version in Cargo.toml.' }
$version = $versionMatch.Groups[1].Value

Push-Location $app
try {
    cargo build --release
    if ($LASTEXITCODE -ne 0) { throw 'Fylr release build failed.' }
} finally {
    Pop-Location
}

New-Item -ItemType Directory -Force -Path $payload | Out-Null
Set-Content -LiteralPath $assemblyInfo -Encoding Ascii -Value @"
[assembly: System.Reflection.AssemblyTitle("Fylr Setup")]
[assembly: System.Reflection.AssemblyProduct("Fylr")]
[assembly: System.Reflection.AssemblyFileVersion("$version.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("$version")]
"@
$files = [ordered]@{
    'Fylr.exe' = Join-Path $release 'desktop/Fylr.Desktop.exe'
    'fylr-engine.exe' = Join-Path $release 'fylr.exe'
    'WinDivert.dll' = Join-Path $app 'desktop/native/WinDivert.dll'
    'WinDivert64.sys' = Join-Path $app 'desktop/native/WinDivert64.sys'
    'WinDivert-LICENSE.txt' = Join-Path $app 'desktop/native/WinDivert-LICENSE.txt'
}
foreach ($file in 'Fylr.Desktop.dll', 'Fylr.Desktop.deps.json', 'Fylr.Desktop.runtimeconfig.json') {
    $files[$file] = Join-Path $release "desktop/$file"
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$stream = [IO.File]::Open($archive, [IO.FileMode]::Create)
try {
    $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create, $true)
    try {
        foreach ($entry in $files.GetEnumerator()) {
            $file = Join-Path $payload $entry.Key
            Copy-Item -LiteralPath $entry.Value -Destination $file -Force
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file, $entry.Key) | Out-Null
        }
    } finally {
        $zip.Dispose()
    }
} finally {
    $stream.Dispose()
}

& (Join-Path $app 'tests/windows-folder-icons.ps1') -AppPath (Join-Path $payload 'Fylr.exe')

$languageCatalog = Join-Path $PSScriptRoot 'installer-languages.psv'
$defaultPreferences = Join-Path $PSScriptRoot 'default-preferences.json'
& $compiler /nologo /target:winexe /platform:x64 /optimize+ "/win32icon:$icon" "/out:$setup" "/resource:$archive,Fylr.zip" "/resource:$languageCatalog,installer-languages.psv" "/resource:$defaultPreferences,default-preferences.json" /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll /reference:Microsoft.CSharp.dll /reference:System.Drawing.dll (Join-Path $PSScriptRoot 'Setup.cs') (Join-Path $PSScriptRoot 'InstallerLanguage.cs') (Join-Path $app 'desktop/BadgedIcons.cs') (Join-Path $app 'desktop/ControlPanelStartShortcut.cs') (Join-Path $app 'desktop/FolderAssociation.cs') (Join-Path $app 'desktop/WindowsDefaultApps.cs') (Join-Path $app 'desktop/WindowsStartupIntegration.cs') (Join-Path $PSScriptRoot 'LegacyBrowserBridge.cs') $assemblyInfo
if ($LASTEXITCODE -ne 0) { throw 'Fylr installer build failed.' }
Get-Item -LiteralPath $setup
