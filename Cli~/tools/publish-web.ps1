# Publishes PerfKit Web (localhost web UI) for win-x64, osx-arm64, osx-x64 into Cli~/dist/<rid>/perfkit-web(.exe),
# copies SnapshotReader~ next to the executable (found there automatically, see UnityLocator.DefaultReaderProject) and
# zips each folder to Cli~/dist/perfkit-web-<version>-<rid>.zip for a GitLab release.
# Usage: ./publish-web.ps1 [-Version 1.0.0]
param([string]$Version = '1.0.0')
$ErrorActionPreference = 'Stop'
$cli = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$project = Join-Path $cli 'src/PerfKit.Web'
$reader = (Resolve-Path (Join-Path $cli '../SnapshotReader~')).Path
$dist = Join-Path $cli 'dist'
if (Test-Path $dist) { Remove-Item -Recurse -Force $dist }

foreach ($rid in 'win-x64', 'osx-arm64', 'osx-x64') {
    $out = Join-Path $dist $rid
    dotnet publish $project -c Release -r $rid --self-contained `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:Version=$Version -o $out
    if ($LASTEXITCODE -ne 0) { throw "publish failed for $rid" }
    Get-ChildItem $out -Filter *.pdb | Remove-Item -Force

    # SnapshotReader~ sources only (Library/Logs/UserSettings are rebuilt by Unity on first run).
    $readerOut = Join-Path $out 'SnapshotReader~'
    New-Item -ItemType Directory -Force (Join-Path $readerOut 'ProjectSettings') | Out-Null
    Copy-Item -Recurse (Join-Path $reader 'Assets') $readerOut
    Copy-Item -Recurse (Join-Path $reader 'Packages') $readerOut
    Copy-Item (Join-Path $reader 'ProjectSettings/ProjectVersion.txt') (Join-Path $readerOut 'ProjectSettings')
    Copy-Item (Join-Path $reader 'README.md') $readerOut

    $zip = Join-Path $dist "perfkit-web-$Version-$rid.zip"
    Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip
    Write-Output "published $rid -> $out ($zip)"
}
