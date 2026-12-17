# Run in PowerShell 7 after building and testing the exact binaries to upload.
[CmdletBinding()]
param([switch]$Publish)

$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
try {
    $repo = 'vibecodingworks/open-clipboard'
    $version = ([xml](Get-Content -Raw 'App/OpenClipboard.csproj')).Project.PropertyGroup.Version
    if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Expected a Windows version like 0.1.2.' }
    $tag = "windows-$version-preview"
    $notes = "Packaging/Notes/$version.md"
    if (-not (Test-Path -LiteralPath $notes -PathType Leaf)) { throw "Missing $notes" }
    $head = git rev-parse HEAD
    if ($LASTEXITCODE -or (git branch --show-current) -ne 'dev-windows' -or (git status --porcelain)) {
        throw 'Release from a clean dev-windows checkout.'
    }

    $prefix = "dist/Open-Clipboard-$version-Windows-x64"
    . (Join-Path $PSScriptRoot 'Layout.ps1')
    Test-OpenClipboardPayload -Files @(Get-OpenClipboardPayload) -Zip "$prefix.zip" -Directory 'dist'
    $assets = @("$prefix.msi", "$prefix.msi.sha256", "$prefix.zip", "$prefix.zip.sha256")
    foreach ($file in "$prefix.msi", "$prefix.zip") {
        $actual = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
        if ($actual -ne (Get-Content -Raw "$file.sha256").Split(' ')[0]) { throw "Checksum mismatch for $file" }
    }
    $exe = Get-Item -LiteralPath 'dist/OpenClipboard.exe'
    if ($exe.VersionInfo.ProductVersion -ne "$version+$head") { throw 'Rebuild the installer from this commit.' }
    $remote = gh api "repos/$repo/git/ref/heads/dev-windows" --jq '.object.sha'
    if ($LASTEXITCODE -or $remote -ne $head) { throw 'Push dev-windows before publishing.' }
    Write-Host "Verified $tag at $head."
    if (-not $Publish) { return }

    # The independent tag namespace and explicit flags keep macOS Latest intact.
    $latest = gh api "repos/$repo/releases/latest" --jq .tag_name
    if ($LASTEXITCODE) { throw 'Could not read the stable release.' }
    gh release create $tag --repo $repo --target $head --prerelease --latest=false --title "Open Clipboard $version · Windows 探索版" --notes-file $notes @assets
    if ($LASTEXITCODE) { throw 'Publishing failed. Inspect the draft and tag before retrying.' }

    $release = gh release view $tag --repo $repo --json isDraft,isPrerelease,assets,url | ConvertFrom-Json
    if ($LASTEXITCODE -or $release.isDraft -or -not $release.isPrerelease) { throw 'Unexpected release state.' }
    foreach ($file in $assets) {
        $name = Split-Path -Leaf $file
        $uploaded = $release.assets | Where-Object name -eq $name
        $digest = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
        if ($uploaded.digest -ne "sha256:$digest") { throw "Uploaded asset mismatch for $name" }
    }
    if ((gh api "repos/$repo/releases/latest" --jq .tag_name) -ne $latest) {
        throw 'Latest changed. Check whether a stable release was published concurrently.'
    }
    git fetch --no-tags origin "refs/tags/${tag}:refs/tags/$tag"
    if ($LASTEXITCODE -or (git rev-parse $tag) -ne $head) { throw 'Unexpected remote tag target.' }

    Write-Host $release.url
} finally {
    Pop-Location
}
