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

# The Task Manager engine (fylrtm.dll), built first so the desktop build only copies it.
Push-Location (Join-Path $app 'taskmgr')
try {
    cargo build --release
    if ($LASTEXITCODE -ne 0) { throw 'The Task Manager engine failed to build.' }
} finally {
    Pop-Location
}

Push-Location $app
try {
    cargo build --release
    if ($LASTEXITCODE -ne 0) { throw 'Fylr release build failed.' }
} finally {
    Pop-Location
}

# Fylr's stand-in for the Windows Open/Save dialogs: a small native component loaded by other programs, 64-bit and 32-bit.
Push-Location (Join-Path $app 'shell-dialog')
try {
    rustup target add i686-pc-windows-msvc
    if ($LASTEXITCODE -ne 0) { throw 'The 32-bit Rust target could not be installed.' }
    cargo build --release
    if ($LASTEXITCODE -ne 0) { throw 'The file dialog component (64-bit) failed to build.' }
    cargo build --release --target i686-pc-windows-msvc
    if ($LASTEXITCODE -ne 0) { throw 'The file dialog component (32-bit) failed to build.' }
} finally {
    Pop-Location
}

New-Item -ItemType Directory -Force -Path $payload | Out-Null
# Fylr Setup carries the .NET Desktop Runtime installer and runs it when the PC has no suitable runtime.
$runtime = & (Join-Path $PSScriptRoot 'fetch-runtime.ps1') -Cache (Join-Path $app 'target/dotnet-runtime')
Set-Content -LiteralPath $assemblyInfo -Encoding Ascii -Value @"
[assembly: System.Reflection.AssemblyTitle("Fylr Setup")]
[assembly: System.Reflection.AssemblyProduct("Fylr")]
[assembly: System.Reflection.AssemblyFileVersion("$version.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("$version")]
internal static class BundledRuntime
{
    internal const string Version = "$($runtime.Version)";
    internal const string Sha512 = "$($runtime.Sha512)";
}
"@
$files = [ordered]@{
    'Fylr.exe' = Join-Path $release 'desktop/Fylr.Desktop.exe'
    'fylr-engine.exe' = Join-Path $release 'fylr.exe'
    'WinDivert.dll' = Join-Path $app 'desktop/native/WinDivert.dll'
    'WinDivert64.sys' = Join-Path $app 'desktop/native/WinDivert64.sys'
    'WinDivert-LICENSE.txt' = Join-Path $app 'desktop/native/WinDivert-LICENSE.txt'
    'fylrdlg.dll' = Join-Path $app 'shell-dialog/target/release/fylrdlg.dll'
    'fylrdlg32.dll' = Join-Path $app 'shell-dialog/target/i686-pc-windows-msvc/release/fylrdlg.dll'
    'fylrtm.dll' = Join-Path $app 'taskmgr/target/release/fylrtm.dll'
    'fylrtm-svc.exe' = Join-Path $app 'taskmgr/target/release/fylrtm-svc.exe'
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
# Two installers from the same sources: "Fylr Setup.exe" is small and is what updates download (it fetches the runtime
# from Microsoft in the rare case it is missing); "Fylr Setup Full.exe" carries the runtime for first installs.
$fullSetup = Join-Path $output 'Fylr Setup Full.exe'
foreach ($build in @{ Out = $setup; Runtime = @() }, @{ Out = $fullSetup; Runtime = @("/resource:$($runtime.Path),dotnet-desktop-runtime.exe") }) {
$runtimeResource = $build.Runtime
& $compiler /nologo /target:winexe /platform:x64 /optimize+ "/win32icon:$icon" "/out:$($build.Out)" "/resource:$archive,Fylr.zip" "/resource:$languageCatalog,installer-languages.psv" "/resource:$defaultPreferences,default-preferences.json" @runtimeResource /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll /reference:Microsoft.CSharp.dll /reference:System.Drawing.dll (Join-Path $PSScriptRoot 'Setup.cs') (Join-Path $PSScriptRoot 'InstallerLanguage.cs') (Join-Path $app 'desktop/BadgedIcons.cs') (Join-Path $app 'desktop/ControlPanelStartShortcut.cs') (Join-Path $app 'desktop/FolderAssociation.cs') (Join-Path $app 'desktop/WindowsDefaultApps.cs') (Join-Path $app 'desktop/WindowsStartupIntegration.cs') (Join-Path $app 'desktop/ShellDialogReplacement.cs') (Join-Path $app 'desktop/TaskManagerReplacement.cs') (Join-Path $PSScriptRoot 'LegacyBrowserBridge.cs') $assemblyInfo
if ($LASTEXITCODE -ne 0) { throw 'Fylr installer build failed.' }
}
Get-Item -LiteralPath $setup
