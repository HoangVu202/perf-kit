#!/usr/bin/env bash
# Publishes PerfKit Desktop for win-x64, osx-arm64, osx-x64 into Cli~/dist/<rid>/.
# macOS outputs are wrapped as PerfKitDesktop.app. Usage: ./publish-desktop.sh [version]
set -euo pipefail
version="${1:-1.0.0}"
here="$(cd "$(dirname "$0")" && pwd)"
cli="$(cd "$here/.." && pwd)"
project="$cli/src/PerfKit.Desktop"
dist="$cli/dist"
rm -rf "$dist"

for rid in win-x64 osx-arm64 osx-x64; do
    out="$dist/$rid"
    case "$rid" in osx-*) pub="$dist/$rid.tmp" ;; *) pub="$out" ;; esac
    dotnet publish "$project" -c Release -r "$rid" --self-contained \
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:Version="$version" -o "$pub"
    case "$rid" in
        osx-*)
            contents="$out/PerfKitDesktop.app/Contents"
            mkdir -p "$contents/MacOS"
            cp -R "$pub"/. "$contents/MacOS/"
            rm -f "$contents"/MacOS/*.pdb
            rm -rf "$pub"
            chmod +x "$contents/MacOS/PerfKitDesktop"
            sed "s/__VERSION__/$version/g" "$here/macos/Info.plist" > "$contents/Info.plist"
            ;;
        *) rm -f "$out"/*.pdb ;;
    esac
    echo "published $rid -> $out"
done
