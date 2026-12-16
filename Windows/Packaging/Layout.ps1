# The MSI manifest is the single allowlist for our flat per-user install,
# the portable ZIP and local smoke tests. Never copy an entire bin directory.
function Get-OpenClipboardPayload {
    $manifest = [xml](Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'Installer.wxs'))
    $files = @($manifest.SelectNodes("//*[local-name()='File']") | ForEach-Object { $_.GetAttribute('Source') })
    if ($files.Count -eq 0 -or $files.Count -ne ($files | Sort-Object -Unique).Count) {
        throw 'Missing or duplicate installer files.'
    }
    foreach ($path in $files) {
        if ($path -notmatch '^App/bin/Release/net48/[A-Za-z0-9.-]+$' -or !(Test-Path -LiteralPath $path -PathType Leaf)) {
            throw "Unexpected or missing install file: $path"
        }
        (Get-Item -LiteralPath $path).FullName
    }
}

function Test-OpenClipboardPayload {
    param([Parameter(Mandatory)][string[]]$Files, [Parameter(Mandatory)][string]$Zip,
          [Parameter(Mandatory)][string]$Directory)
    $archive = [System.IO.Compression.ZipFile]::OpenRead((Get-Item -LiteralPath $Zip).FullName)
    try {
        if ($archive.Entries.Count -ne $Files.Count) { throw 'ZIP file count differs from MSI manifest.' }
        foreach ($file in $Files) {
            $name = Split-Path -Leaf $file
            $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
            $entry = $archive.GetEntry($name)
            if (!$entry) { throw "Missing ZIP entry: $name" }
            $stream = $entry.Open()
            try {
                $zipped = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash
            } finally { $stream.Dispose() }
            $copy = (Get-FileHash -LiteralPath (Join-Path $Directory $name) -Algorithm SHA256).Hash
            if ($hash -ne $copy -or $hash -ne $zipped) { throw "Payload mismatch: $name" }
            if ($name -eq 'WebView2Loader.dll') {
                $pe = [IO.File]::ReadAllBytes($file)
                $offset = [BitConverter]::ToInt32($pe, 0x3c)
                if ([BitConverter]::ToUInt32($pe, $offset) -ne 0x4550 -or
                    [BitConverter]::ToUInt16($pe, $offset + 4) -ne 0x8664) { throw 'Expected x64 WebView2 loader.' }
            }
        }
    } finally { $archive.Dispose() }
    Write-Host "Verified $($Files.Count) files against the installer manifest, ZIP and $Directory."
}
