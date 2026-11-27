$ErrorActionPreference = 'Stop'
$app = Split-Path -Parent $PSScriptRoot
$release = Join-Path $app 'target/release'
$output = Join-Path $app 'target/installer'
$payload = Join-Path $output 'payload'
$archive = Join-Path $output 'Fylr.zip'
$setup = Join-Path $output 'Fylr Setup.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$icon = Join-Path $app 'desktop/Fylr.ico'

Push-Location $app
try {
    cargo build --release
    if ($LASTEXITCODE -ne 0) { throw 'Fylr release build failed.' }
} finally {
    Pop-Location
}

New-Item -ItemType Directory -Force -Path $payload | Out-Null
foreach ($file in 'Fylr.Desktop.dll', 'Fylr.Desktop.deps.json', 'Fylr.Desktop.runtimeconfig.json') {
    Copy-Item -LiteralPath (Join-Path $release "desktop/$file") -Destination $payload
}
Copy-Item -LiteralPath (Join-Path $release 'desktop/Fylr.Desktop.exe') -Destination (Join-Path $payload 'Fylr.exe')
Copy-Item -LiteralPath (Join-Path $release 'fylr.exe') -Destination (Join-Path $payload 'fylr-engine.exe')
Compress-Archive -LiteralPath (Get-ChildItem -LiteralPath $payload -File).FullName -DestinationPath $archive -Force

& $compiler /nologo /target:winexe /platform:x64 /optimize+ "/win32icon:$icon" "/out:$setup" "/resource:$archive,Fylr.zip" /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll /reference:Microsoft.CSharp.dll (Join-Path $PSScriptRoot 'Setup.cs')
if ($LASTEXITCODE -ne 0) { throw 'Fylr installer build failed.' }
Get-Item -LiteralPath $setup
