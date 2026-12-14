#!/usr/bin/env bash
# Publishes PerfKit Web (localhost web UI) for win-x64, osx-arm64, osx-x64 into Cli~/dist/<rid>/perfkit-web(.exe),
# copies SnapshotReader~ next to the executable (found there automatically, see UnityLocator.DefaultReaderProject) and
# zips each folder to Cli~/dist/perfkit-web-<version>-<rid>.zip for a GitLab release.
# Usage: ./publish-web.sh [version]
set -euo pipefail
version="${1:-1.0.0}"
here="$(cd "$(dirname "$0")" && pwd)"
cli="$(cd "$here/.." && pwd)"
project="$cli/src/PerfKit.Web"
reader="$(cd "$cli/../SnapshotReader~" && pwd)"
dist="$cli/dist"
rm -rf "$dist"

for rid in win-x64 osx-arm64 osx-x64; do
    out="$dist/$rid"
    dotnet publish "$project" -c Release -r "$rid" --self-contained \
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:Version="$version" -o "$out"
    rm -f "$out"/*.pdb
    case "$rid" in osx-*) chmod +x "$out/perfkit-web" ;; esac

    # SnapshotReader~ sources only (Library/Logs/UserSettings are rebuilt by Unity on first run).
    mkdir -p "$out/SnapshotReader~/ProjectSettings"
    cp -R "$reader/Assets" "$reader/Packages" "$reader/README.md" "$out/SnapshotReader~/"
    cp "$reader/ProjectSettings/ProjectVersion.txt" "$out/SnapshotReader~/ProjectSettings/"

    zip_path="$dist/perfkit-web-$version-$rid.zip"
    (cd "$out" && zip -qr "$zip_path" .)   # zip keeps the macOS executable bit
    echo "published $rid -> $out ($zip_path)"
done
