#requires -Version 7.0
# Compare a per-user MSI install with the built files. Never launches,
# removes or modifies a product, even if a different version is present.
[CmdletBinding()]
param([switch]$Running)

$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
try {
    . (Join-Path $PSScriptRoot 'Layout.ps1')
    $manifest = [xml](Get-Content -Raw -LiteralPath 'Packaging/Installer.wxs')
    $upgrade = $manifest.Wix.Package.UpgradeCode
    $version = ([xml](Get-Content -Raw -LiteralPath 'App/OpenClipboard.csproj')).Project.PropertyGroup.Version
    $head = git rev-parse HEAD
    if ($LASTEXITCODE -ne 0 -or $head -notmatch '^[0-9a-f]{40}$') { throw 'Cannot read the source revision.' }

    $msi = New-Object -ComObject WindowsInstaller.Installer
    $products = $msi.GetType().InvokeMember('RelatedProducts', 'GetProperty', $null, $msi, @($upgrade))
    $versions = @(foreach ($code in $products) {
        $msi.GetType().InvokeMember('ProductInfo', 'GetProperty', $null, $msi, @($code, 'VersionString'))
    })
    if ($versions.Count -ne 1 -or $versions[0] -ne $version) {
        throw "Expected one MSI registration at $version. Found $($versions.Count) [$($versions -join ', ')]."
    }

    $directory = Join-Path $env:LOCALAPPDATA 'Programs/Open Clipboard'
    $exe = Get-Item -LiteralPath (Join-Path $directory 'OpenClipboard.exe')
    if ($exe.VersionInfo.ProductVersion -ne "$version+$head") { throw 'The installed EXE was built from another revision.' }
    $registry = Get-ItemProperty -LiteralPath 'HKCU:\Software\shubolab\OpenClipboard'
    if ($registry.Version -ne $version -or $registry.InstalledApp -ne $exe.FullName) {
        throw 'Installer registry values do not match this build.'
    }
    $programs = [Environment]::GetFolderPath([Environment+SpecialFolder]::Programs)
    $start = Get-Item -LiteralPath (Join-Path $programs 'Open Clipboard.lnk')
    $shell = New-Object -ComObject WScript.Shell
    $link = $shell.CreateShortcut($start.FullName)
    if ($link.TargetPath -ne $exe.FullName -or $link.Arguments) { throw 'Start menu shortcut does not launch the installed app.' }
    $files = @(Get-OpenClipboardPayload)
    Test-OpenClipboardPayload -Files $files -Zip "dist/Open-Clipboard-$version-Windows-x64.zip" -Directory $directory
    if (@(Get-ChildItem -LiteralPath $directory -File).Count -ne $files.Count) { throw 'Unexpected file in install folder.' }
    if ($Running) {
        $session = [Diagnostics.Process]::GetCurrentProcess().SessionId
        $app = @(Get-Process -Name OpenClipboard -ErrorAction SilentlyContinue |
            Where-Object SessionId -eq $session)
        if ($app.Count -ne 1 -or $app[0].Path -ne $exe.FullName) { throw 'Expected exactly one running instance at the installed path in this session.' }
    }
    Write-Host "MSI, start menu shortcut, registry and installed files match $version+$head."
} finally {
    Pop-Location
}
