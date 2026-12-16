param([Parameter(Mandatory)][string]$DotNet)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Layout.ps1')
$files = @(Get-OpenClipboardPayload)
$wix = Join-Path $PWD '.build\tools\wix.exe'
$env:DOTNET_ROOT = Split-Path -Parent $DotNet
if (-not (Test-Path -LiteralPath $wix)) {
    & $DotNet tool install wix --version 4.0.6 --tool-path .build/tools --allow-roll-forward
    if ($LASTEXITCODE) { throw 'WiX installation failed' }
}
$destination = New-Item -ItemType Directory -Force -Path 'dist'
$version = ([xml](Get-Content -Raw 'App/OpenClipboard.csproj')).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Windows versions must use three numeric fields.' }
$prefix = "Open-Clipboard-$version-Windows-x64"
$installer = Join-Path $destination "$prefix.msi"
& $wix build 'Packaging/Installer.wxs' -arch x64 -d "Version=$version" -o $installer -pdbtype none -intermediateFolder .build/wix
if ($LASTEXITCODE) { throw 'MSI build failed' }

$zip = Join-Path $destination "$prefix.zip"
Copy-Item -LiteralPath $files -Destination $destination -Force
Compress-Archive -LiteralPath $files -DestinationPath $zip -Force
Test-OpenClipboardPayload -Files $files -Zip $zip -Directory $destination.FullName
foreach ($file in $installer, $zip) {
    $digest = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
    $name = Split-Path -Leaf $file
    [IO.File]::WriteAllText("$file.sha256", "$digest  $name" + [char]10, [Text.Encoding]::ASCII)
    Write-Host "$digest  $name"
}
