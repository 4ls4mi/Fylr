$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$env:GH_PROMPT_DISABLED = '1'

foreach ($name in 'GH_TOKEN', 'GITHUB_REPOSITORY', 'GITHUB_SHA',
    'FYLR_UPDATE_BASE_URL', 'FYLR_UPDATE_PUBLIC_KEY_PEM', 'FYLR_UPDATE_SIGNING_KEY_PEM', 'FYLR_UPDATE_PUBLISH_TOKEN') {
    if (![Environment]::GetEnvironmentVariable($name)) { throw "Missing $name." }
}

$releaseCommit = $env:GITHUB_SHA
$buildCommit = if ($env:FYLR_RELEASE_COMMIT) { $env:FYLR_RELEASE_COMMIT } else { $releaseCommit }
if ($releaseCommit -notmatch '^[a-f0-9]{40}$' -or $buildCommit -notmatch '^[a-f0-9]{40}$') {
    throw 'Full build and release commit SHAs are required.'
}
$items = @(Get-ChildItem -LiteralPath 'release-artifact' -Force)
if ($items.Count -ne 1 -or $items[0] -isnot [IO.FileInfo] -or
    $items[0].Name -cnotmatch '^Fylr-((?:0|[1-9][0-9]{0,8})\.(?:0|[1-9][0-9]{0,8})\.(?:0|[1-9][0-9]{0,8}))-x64-setup\.exe$') {
    throw 'Expected one Fylr-X.Y.Z-x64-setup.exe installer in the GitHub artifact.'
}
$installer = $items[0]
$version = $Matches[1]
if ($env:FYLR_RELEASE_VERSION -and $env:FYLR_RELEASE_VERSION -cne $version) { throw 'The installer version does not match the build.' }
$baseUrl = [uri]$env:FYLR_UPDATE_BASE_URL
if (!$baseUrl.IsAbsoluteUri -or $baseUrl.Scheme -ne 'https' -or !$baseUrl.Host -or $baseUrl.UserInfo -or
    $baseUrl.AbsolutePath -ne '/' -or $baseUrl.Query -or $baseUrl.Fragment) {
    throw 'FYLR_UPDATE_BASE_URL must be an HTTPS origin.'
}
$origin = $baseUrl.GetLeftPart([System.UriPartial]::Authority)
$tag = "v$version"
$fileName = $installer.Name
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $installer.FullName).Hash.ToLowerInvariant()
if ($installer.Length -lt 1 -or $installer.Length -gt 96MB) { throw 'The installer must fit within 96 MiB.' }

$repoApi = "repos/$env:GITHUB_REPOSITORY"
if ($buildCommit -cne $releaseCommit) {
    # The workflow token can tag the publishing commit. Confirm that it contains the exact same application sources.
    $buildTree = gh api "$repoApi/git/trees/$buildCommit" | ConvertFrom-Json
    $releaseTree = gh api "$repoApi/git/trees/$releaseCommit" | ConvertFrom-Json
    $buildFiles = @($buildTree.tree | Where-Object { $_.path -cnotin '.github', 'release-push' })
    $releaseFiles = @($releaseTree.tree | Where-Object { $_.path -cnotin '.github', 'release-push' })
    if (Compare-Object $buildFiles $releaseFiles -Property path, mode, sha -CaseSensitive) {
        throw 'Application files have changed since this artifact was built.'
    }
}
$releases = gh api --paginate --slurp "$repoApi/releases?per_page=100" | ConvertFrom-Json -Depth 50
$existing = $releases | ForEach-Object { $_ } | Where-Object tag_name -ceq $tag | Select-Object -First 1
if ($existing) {
    if ($existing.prerelease) { throw "$tag already belongs to a prerelease." }
    if ($existing.draft -and $existing.target_commitish -ne $releaseCommit) { throw "$tag targets a different commit." }
    if (!$existing.draft) {
        $tagCommit = gh api "$repoApi/commits/$tag" --jq '.sha'
        if ($tagCommit -ne $releaseCommit) { throw "$tag belongs to a different commit." }
    }
}
$notes = if ($existing) { [string]$existing.body } elseif ($env:FYLR_RELEASE_NOTES) {
    $env:FYLR_RELEASE_NOTES
} else { "Fylr $version for Windows x64." }
if (!$existing -and $buildCommit -cne $releaseCommit) {
    $notes = $notes + [Environment]::NewLine + [Environment]::NewLine + "Installer built from commit $buildCommit."
}

$downloadUrl = "$origin/downloads/Fylr-$version-$hash-x64-setup.exe"
$manifest = [ordered]@{ version = $version; url = $downloadUrl; sha256 = $hash; size = $installer.Length; notes = $notes }
$manifestBytes = [Text.Encoding]::UTF8.GetBytes(($manifest | ConvertTo-Json -Compress))
$sha256 = [Security.Cryptography.HashAlgorithmName]::SHA256
$padding = [Security.Cryptography.RSASignaturePadding]::Pkcs1
$privateKey = [Security.Cryptography.RSA]::Create()
$publicKey = [Security.Cryptography.RSA]::Create()
try {
    $privateKey.ImportFromPem($env:FYLR_UPDATE_SIGNING_KEY_PEM)
    $publicKey.ImportFromPem($env:FYLR_UPDATE_PUBLIC_KEY_PEM)
    $signature = $privateKey.SignData($manifestBytes, $sha256, $padding)
    if ($publicKey.KeySize -lt 2048 -or !$publicKey.VerifyData($manifestBytes, $signature, $sha256, $padding)) {
        throw 'The update signing key does not match the configured RSA public key (2048 bits or larger).'
    }
    $envelope = [ordered]@{
        manifest = [Convert]::ToBase64String($manifestBytes)
        signature = [Convert]::ToBase64String($signature)
    } | ConvertTo-Json -Compress

    $latest = Invoke-WebRequest "$origin/latest" -MaximumRedirection 0 -SkipHttpErrorCheck -TimeoutSec 30
    if ($latest.StatusCode -eq 200) {
        $currentEnvelope = $latest.Content | ConvertFrom-Json
        $currentBytes = [Convert]::FromBase64String($currentEnvelope.manifest)
        $currentSignature = [Convert]::FromBase64String($currentEnvelope.signature)
        if (!$publicKey.VerifyData($currentBytes, $currentSignature, $sha256, $padding)) {
            throw 'The current published release uses a different verification key.'
        }
        $current = [Text.Encoding]::UTF8.GetString($currentBytes) | ConvertFrom-Json
        if ([version]$current.version -gt [version]$version -or
            ($current.version -eq $version -and $currentEnvelope.manifest -cne [Convert]::ToBase64String($manifestBytes))) {
            throw 'This version has already been published with different metadata or superseded.'
        }
    } elseif ($latest.StatusCode -ne 404) {
        throw "Could not check the Cloudflare update feed (HTTP $($latest.StatusCode))."
    }
} finally {
    $privateKey.Dispose()
    $publicKey.Dispose()
}

$artifactDir = $installer.Directory.Parent.FullName
$manifestName = 'fylr-update.json'
$manifestPath = Join-Path $artifactDir $manifestName
if ([Text.Encoding]::UTF8.GetByteCount($envelope) -gt 64KB) { throw 'The release notes make the signed manifest too large.' }
[IO.File]::WriteAllText($manifestPath, $envelope)
$notesPath = Join-Path $artifactDir 'release-notes.md'
[IO.File]::WriteAllText($notesPath, $notes)

$assets = @(
    @{ Name = $fileName; Path = $installer.FullName; Digest = "sha256:$hash" }
    @{ Name = $manifestName; Path = $manifestPath; Digest = 'sha256:' + (Get-FileHash -LiteralPath $manifestPath -Algorithm SHA256).Hash.ToLowerInvariant() }
)
# The full installer (with the .NET Desktop Runtime inside) is a GitHub download only; updates use the small one.
$fullName = "Fylr-$version-x64-full-setup.exe"
$fullPath = Join-Path 'release-full' $fullName
if (Test-Path -LiteralPath $fullPath -PathType Leaf) {
    $full = Get-Item -LiteralPath $fullPath
    if ($full.Length -gt 200MB) { throw 'The full installer must fit within 200 MiB.' }
    $assets += @{ Name = $fullName; Path = $full.FullName; Digest = 'sha256:' + (Get-FileHash -LiteralPath $full.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
}
$missing = foreach ($asset in $assets) {
    $record = $existing.assets | Where-Object name -ceq $asset.Name | Select-Object -First 1
    if ($record.digest -ceq $asset.Digest) { continue }
    if ($record -or ($existing -and !$existing.draft)) {
        throw "$tag already exists with different assets. Reuse the original artifact or increment the version."
    }
    $asset.Path
}

$headers = @{ Authorization = "Bearer $env:FYLR_UPDATE_PUBLISH_TOKEN" }
Invoke-WebRequest $downloadUrl -Method Put -InFile $installer.FullName -ContentType 'application/octet-stream' `
    -Headers $headers -MaximumRedirection 0 -TimeoutSec 240 | Out-Null

if (!$existing) {
    gh release create $tag --draft --target $releaseCommit --title "Fylr $version" --notes-file $notesPath
}
if ($missing) { gh release upload $tag @missing }
if (!$existing -or $existing.draft) { gh release edit $tag --draft=false --latest }
$tagCommit = gh api "$repoApi/commits/$tag" --jq '.sha'
if ($tagCommit -ne $releaseCommit) { throw "$tag was published against a different commit." }

Invoke-WebRequest "$origin/publish" -Method Post -InFile $manifestPath -ContentType 'application/json' `
    -Headers $headers -MaximumRedirection 0 -TimeoutSec 30 | Out-Null
Write-Host "Published Fylr $version to GitHub and the update feed."
