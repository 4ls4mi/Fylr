# Fetches the latest x64 .NET 10 Windows Desktop Runtime installer that Fylr Setup carries, and returns its path,
# version and SHA-512. The file and its hash come from Microsoft's release metadata; a mismatch fails the build.
param([Parameter(Mandatory)][string] $Cache)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$metadata = Invoke-RestMethod -Uri 'https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json' -TimeoutSec 120
$latest = [string]$metadata.'latest-release'
if ($latest -notmatch '^10\.0\.\d+$') { throw "Unexpected latest .NET 10 release in Microsoft's metadata: $latest" }
$release = @($metadata.releases | Where-Object { $_.'release-version' -eq $latest })[0]
$version = [string]$release.windowsdesktop.version
$file = @($release.windowsdesktop.files | Where-Object { $_.name -eq 'windowsdesktop-runtime-win-x64.exe' })[0]
if ($version -notmatch '^10\.0\.\d+$' -or !$file) { throw "Microsoft's metadata has no x64 Desktop Runtime installer for .NET $latest." }
$name = "windowsdesktop-runtime-$version-win-x64.exe"
$url = [string]$file.url
$hash = ([string]$file.hash).ToLowerInvariant()
if ($url -cne "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/$version/$name" -or $hash -notmatch '^[0-9a-f]{128}$') {
    throw "Unexpected Desktop Runtime download address or hash in Microsoft's metadata: $url"
}

New-Item -ItemType Directory -Force -Path $Cache | Out-Null
$target = Join-Path $Cache $name
function Test-Runtime([string] $Path) {
    (Test-Path -LiteralPath $Path) -and (Get-FileHash -LiteralPath $Path -Algorithm SHA512).Hash -ieq $hash
}
if (!(Test-Runtime $target)) {
    $partial = "$target.partial"
    Invoke-WebRequest -Uri $url -OutFile $partial -UseBasicParsing -TimeoutSec 900
    if (!(Test-Runtime $partial)) {
        Remove-Item -LiteralPath $partial -Force
        throw "The downloaded $name does not match the SHA-512 in Microsoft's release metadata."
    }
    Move-Item -LiteralPath $partial -Destination $target -Force
}
$signature = Get-AuthenticodeSignature -LiteralPath $target
if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '(^|, )O=Microsoft Corporation(,|$)') {
    throw "$name is not signed by Microsoft."
}
# Older versions are no longer needed once a newer one is cached.
Get-ChildItem -LiteralPath $Cache -Filter 'windowsdesktop-runtime-*' | Where-Object { $_.Name -ne $name } | Remove-Item -Force

[pscustomobject]@{ Path = $target; Version = $version; Sha512 = $hash }
