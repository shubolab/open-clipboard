[CmdletBinding()]
param([switch]$Test, [switch]$Package, [switch]$Screenshots)

$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$dotnet = Join-Path $PSScriptRoot '.build\dotnet\dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet)) {
    $dotnet = (Get-Command dotnet -CommandType Application -ErrorAction Stop).Source
}
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_UI_LANGUAGE = 'en'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'

$project = if ($Test -or $Screenshots) { 'Tests' } else { 'App' }
& $dotnet build $project -c Release --nologo -m:2
if ($LASTEXITCODE) { throw 'Build failed' }

if ($Test -or $Screenshots) {
    $options = @()
    if ($Screenshots) { $options += '--screenshots' }
    & .\Tests\bin\Release\net48\OpenClipboard.Tests.exe @options
    if ($LASTEXITCODE) { throw 'Checks failed' }
}

if ($Package) {
    $destination = New-Item -ItemType Directory -Force -Path 'dist'
    $binary = 'App\bin\Release\net48\OpenClipboard.exe'
    Copy-Item -LiteralPath $binary -Destination $destination -Force
    Get-Item 'dist\OpenClipboard.exe' | Select-Object FullName, Length
}
