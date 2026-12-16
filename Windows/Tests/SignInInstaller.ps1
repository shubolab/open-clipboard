# Run explicitly after building the .NET tests and WiX tools. Exercise the
# real optional MSI feature in a disposable product. Its shortcut lives in
# TestLinks under a unique local app-data folder, never the startup folder.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $id = [guid]::NewGuid()
    $tag = $id.ToString('N')
    $name = "OpenClipboard.SignInTest.$tag"
    $root = Join-Path $env:LOCALAPPDATA $name
    $out = (New-Item -ItemType Directory -Path ".build/signin/$tag" -Force).FullName
    $upgrade = [guid]::NewGuid().ToString('B').ToUpperInvariant()
    $key = "Software\shubolab\$name"
    $linkFile = Join-Path $root 'TestLinks\Open Clipboard (shubolab).lnk'
    $wix = (Resolve-Path -LiteralPath '.build/tools/wix.exe').Path
    $env:DOTNET_ROOT = (Resolve-Path -LiteralPath '.build/dotnet').Path
    $tests = (Resolve-Path -LiteralPath 'Tests/bin/Release/net48/OpenClipboard.Tests.exe').Path
    $installer = New-Object -ComObject WindowsInstaller.Installer
    $doc = [xml](Get-Content -Raw -LiteralPath 'Packaging/Installer.wxs')
    $package = $doc.Wix.Package
    $ns = $package.NamespaceURI
    $package.SetAttribute('Name', $name)
    $package.SetAttribute('UpgradeCode', $upgrade)
    foreach ($node in @($package.SelectNodes("./*[local-name()='CustomAction' or local-name()='UI'] | .//*[@Id='ProgramMenuFolder' or @Id='Menu' or @Id='LocalLinks' or @Id='CURRENT_CLIP_HANDLER' or @Id='MANAGED_CLIP_HANDLER']"))) {
        [void]$node.ParentNode.RemoveChild($node)
    }
    $base = $package.SelectSingleNode(".//*[@Id='Programs']")
    $base.SetAttribute('Name', $name)
    $startup = $package.SelectSingleNode("./*[@Id='StartupFolder']")
    $testLinks = $doc.CreateElement('Directory', $ns)
    $testLinks.SetAttribute('Id','TestLinks')
    $testLinks.SetAttribute('Name','TestLinks')
    [void]$base.AppendChild($testLinks)
    [void]$testLinks.AppendChild($startup.SelectSingleNode("*[@Id='LoginShortcut']"))
    [void]$package.RemoveChild($startup)
    foreach ($component in $package.SelectNodes(".//*[local-name()='Component']")) {
        $guid = if ($component.Id -eq 'Application') { $id } else { [guid]::NewGuid() }
        $component.SetAttribute('Guid', $guid.ToString('B').ToUpperInvariant())
    }
    foreach ($value in $package.SelectNodes(".//*[local-name()='RegistryValue']")) {
        if ($value.Root -ne 'HKCU' -or $value.Key -ne 'Software\shubolab\OpenClipboard') { throw 'Unknown registry target' }
        $value.SetAttribute('Key', $key)
    }
    if ($doc.OuterXml -match 'StartupFolder|ProgramMenuFolder|CustomAction|Software\\Classes\\|CurrentVersion\\Run' -or
        $package.SelectNodes("./*[local-name()='StandardDirectory']").Count -ne 1 -or
        $base.ParentNode.Id -ne 'LocalAppDataFolder' -or $package.SelectNodes(".//*[local-name()='Component']").Count -ne 2 -or
        $package.SelectNodes(".//*[local-name()='Shortcut']").Count -ne 1 -or
        $package.SelectSingleNode(".//*[@Id='LoginEntry']").ParentNode.ParentNode.Id -ne 'TestLinks' -or
        (Test-Path -LiteralPath $root)) { throw 'Unsafe or unexpected test manifest' }
    $source = Join-Path $out 'Feature.wxs'
    $doc.Save($source)
    foreach ($v in 1..3) {
        & $wix build $source -arch x64 -d "Version=0.1.$v" -o "$out\v$v.msi" -pdbtype none -intermediateFolder "$out\obj"
        if ($LASTEXITCODE) { throw 'WiX test build failed' }
    }
    function Get-TestSignInProducts {
        $installer.GetType().InvokeMember('RelatedProducts', 'GetProperty', $null, $installer, @($upgrade))
    }
    function Invoke-TestSignInPackage([string]$op, [string]$target, [string]$log) {
        $arguments = '/{0} "{1}" /qn /norestart /L*v "{2}\{3}.log"' -f $op, $target, $out, $log
        $job = Start-Process -FilePath msiexec.exe -ArgumentList $arguments -WindowStyle Hidden -Wait -PassThru
        if ($job.ExitCode -ne 0) { throw "$log failed ($($job.ExitCode)) in $out" }
    }
    function Test-SignInState([string]$operation) {
        & $tests --test-sign-in $tag $operation
        if ($LASTEXITCODE) { throw "Unexpected feature state: $operation in $out" }
        if ($operation -in 'enable','On') {
            if (!(Test-Path -LiteralPath $linkFile)) { throw 'Missing test shortcut' }
            $shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut($linkFile)
            if ($shortcut.TargetPath -ne (Join-Path $root 'Open Clipboard\OpenClipboard.exe') -or
                $shortcut.Arguments -ne '--background') { throw 'Wrong target' }
        } elseif (Test-Path -LiteralPath $linkFile) { throw 'Unexpected shortcut' }
    }
    if (@(Get-TestSignInProducts).Count -ne 0) { throw 'Upgrade code in use' }
    try {
        Invoke-TestSignInPackage i "$out\v1.msi" install
        Test-SignInState Off
        Test-SignInState conflict
        # The downloaded MSI may be moved or deleted after installation.
        Rename-Item -LiteralPath "$out\v1.msi" -NewName 'moved-v1.msi'
        $running = [IO.File]::Open((Join-Path $root 'Open Clipboard\OpenClipboard.exe'),
            [IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
        try {
            Test-SignInState enable
            Test-SignInState enable
            Test-SignInState disable
            Test-SignInState enable
        } finally { $running.Dispose() }
        Invoke-TestSignInPackage i "$out\v2.msi" upgrade
        Test-SignInState On
        Test-SignInState disable
        Test-SignInState disable
        Invoke-TestSignInPackage i "$out\v3.msi" upgradeOff
        Test-SignInState Off
        Test-SignInState enable
    } finally {
        foreach ($code in @(Get-TestSignInProducts)) {
            if ($code -notmatch '^\{[0-9A-Fa-f-]{36}\}$') { throw 'Invalid test product' }
            Invoke-TestSignInPackage x $code uninstall
        }
    }
    if ((Test-Path -LiteralPath $linkFile) -or (Test-Path -LiteralPath $root) -or
        (Test-Path -LiteralPath "HKCU:\$key") -or @(Get-TestSignInProducts).Count -gt 0) { throw 'Incomplete test cleanup' }
    Write-Output 'PASS MSI sign-in feature, migration on/off, removed source and uninstall cleanup'
} finally { Pop-Location }
