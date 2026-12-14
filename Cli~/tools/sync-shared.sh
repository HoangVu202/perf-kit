#!/usr/bin/env bash
# Copies the shared *.memory.json schema into the SnapshotReader~ Unity project.
# Cli~/shared/MemorySnapshotSchema.cs is the source of truth; the Unity copy is generated.
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
src="$here/../shared/MemorySnapshotSchema.cs"
dst="$here/../../SnapshotReader~/Assets/Editor/MemorySnapshotSchema.cs"
mkdir -p "$(dirname "$dst")"
{ printf '// generated copy — edit Cli~/shared\n'; cat "$src"; } > "$dst"
echo "synced $dst"
