$ErrorActionPreference = 'Stop'
$app = Split-Path -Parent $PSScriptRoot
$release = Join-Path $app 'target/release'
$output = Join-Path $app 'target/installer'
$payload = Join-Path $output 'payload'
$hostOutput = Join-Path $output 'download-host'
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

$hostProject = Join-Path $app 'browser/host/Fylr.DownloadHost.csproj'
$nugetConfig = Join-Path $app 'desktop/NuGet.Config'
dotnet build $hostProject --nologo --configuration Release --output $hostOutput "-p:RestoreConfigFile=$nugetConfig" -p:NuGetAudit=false
if ($LASTEXITCODE -ne 0) { throw 'Fylr browser companion build failed.' }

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
}
foreach ($file in 'Fylr.Desktop.dll', 'Fylr.Desktop.deps.json', 'Fylr.Desktop.runtimeconfig.json') {
    $files[$file] = Join-Path $release "desktop/$file"
}
foreach ($file in 'manifest.json', 'worker.js', 'popup.html', 'popup.css', 'popup.js') {
    $files["browser/extension/$file"] = Join-Path $app "browser/extension/$file"
}
foreach ($file in 'Fylr.DownloadHost.exe', 'Fylr.DownloadHost.dll', 'Fylr.DownloadHost.deps.json', 'Fylr.DownloadHost.runtimeconfig.json') {
    $files["browser/host/$file"] = Join-Path $hostOutput $file
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$stream = [IO.File]::Open($archive, [IO.FileMode]::Create)
try {
    $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create, $true)
    try {
        foreach ($entry in $files.GetEnumerator()) {
            $file = Join-Path $payload $entry.Key
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $file) | Out-Null
            Copy-Item -LiteralPath $entry.Value -Destination $file -Force
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file, $entry.Key) | Out-Null
        }
    } finally {
        $zip.Dispose()
    }
} finally {
    $stream.Dispose()
}

$languageCatalog = Join-Path $PSScriptRoot 'installer-languages.psv'
& $compiler /nologo /target:winexe /platform:x64 /optimize+ "/win32icon:$icon" "/out:$setup" "/resource:$archive,Fylr.zip" "/resource:$languageCatalog,installer-languages.psv" /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll /reference:Microsoft.CSharp.dll (Join-Path $PSScriptRoot 'Setup.cs') (Join-Path $PSScriptRoot 'InstallerLanguage.cs') (Join-Path $app 'desktop/FolderAssociation.cs') (Join-Path $app 'browser/registration/BridgeRegistration.cs') $assemblyInfo
if ($LASTEXITCODE -ne 0) { throw 'Fylr installer build failed.' }
Get-Item -LiteralPath $setup
