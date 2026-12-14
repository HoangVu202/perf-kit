# Copies the shared *.memory.json schema into the SnapshotReader~ Unity project.
# Cli~/shared/MemorySnapshotSchema.cs is the source of truth; the Unity copy is generated.
$ErrorActionPreference = 'Stop'
$src = Join-Path $PSScriptRoot '..\shared\MemorySnapshotSchema.cs'
$dst = Join-Path $PSScriptRoot '..\..\SnapshotReader~\Assets\Editor\MemorySnapshotSchema.cs'
New-Item -ItemType Directory -Force -Path (Split-Path $dst) | Out-Null
$body = [System.IO.File]::ReadAllText((Resolve-Path $src))
$header = "// generated copy " + [char]0x2014 + " edit Cli~/shared`n"
[System.IO.File]::WriteAllText([System.IO.Path]::GetFullPath($dst), $header + $body, (New-Object System.Text.UTF8Encoding($false)))
Write-Output "synced $dst"
