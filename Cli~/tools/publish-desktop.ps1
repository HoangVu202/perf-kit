# Publishes PerfKit Desktop for win-x64, osx-arm64, osx-x64 into Cli~/dist/<rid>/.
# macOS outputs are wrapped as PerfKitDesktop.app. Usage: ./publish-desktop.ps1 [-Version 1.0.0]
param([string]$Version = '1.0.0')
$ErrorActionPreference = 'Stop'
$cli = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$project = Join-Path $cli 'src/PerfKit.Desktop'
$dist = Join-Path $cli 'dist'
$plist = Join-Path $PSScriptRoot 'macos/Info.plist'
if (Test-Path $dist) { Remove-Item -Recurse -Force $dist }

foreach ($rid in 'win-x64', 'osx-arm64', 'osx-x64') {
    $out = Join-Path $dist $rid
    $isMac = $rid.StartsWith('osx')
    $pub = if ($isMac) { Join-Path $dist "$rid.tmp" } else { $out }
    dotnet publish $project -c Release -r $rid --self-contained `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:Version=$Version -o $pub
    if ($LASTEXITCODE -ne 0) { throw "publish failed for $rid" }

    if ($isMac) {
        $contents = Join-Path $out 'PerfKitDesktop.app/Contents'
        $macos = Join-Path $contents 'MacOS'
        New-Item -ItemType Directory -Force -Path $macos | Out-Null
        Copy-Item (Join-Path $pub '*') $macos -Recurse -Force -Exclude '*.pdb'
        Remove-Item -Recurse -Force $pub
        $xml = [System.IO.File]::ReadAllText($plist).Replace('__VERSION__', $Version)
        [System.IO.File]::WriteAllText((Join-Path $contents 'Info.plist'), $xml, (New-Object System.Text.UTF8Encoding($false)))
    }
    else {
        Get-ChildItem $out -Filter *.pdb | Remove-Item -Force
    }
    Write-Output "published $rid -> $out"
}
