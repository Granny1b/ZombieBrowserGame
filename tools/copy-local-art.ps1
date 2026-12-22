# Copies what git ignores but Unity needs (bought art, the local registry with the map, the import cache) from another
# worktree on this PC into this one. Reads the source, never changes it. Run it before Unity opens this project.
#   powershell -ExecutionPolicy Bypass -File tools/copy-local-art.ps1 -From "<other worktree>"
param([Parameter(Mandatory = $true)][string]$From)
$ErrorActionPreference = 'Stop'
$to = Split-Path -Parent $PSScriptRoot
if ((Resolve-Path $From).Path -eq (Resolve-Path $to).Path) { throw 'Source and target are the same worktree.' }
if (-not (Test-Path "$From\client\Library")) { throw "No client\Library in $From" }
if (Test-Path "$to\client\Library") { throw 'This worktree already has a client\Library: nothing copied.' }
foreach ($d in 'Assets\Synty', 'Assets\ThirdParty', 'Assets\AssetRegistry\Local', 'Library') {
    robocopy "$From\client\$d" "$to\client\$d" /E /MT:16 /R:1 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "robocopy failed ($LASTEXITCODE) on $d" }
    Write-Output "copied $d"
}
foreach ($f in 'Assets\Synty.meta', 'Assets\ThirdParty.meta', 'Assets\AssetRegistry\Local.meta') {
    if (Test-Path "$From\client\$f") { Copy-Item "$From\client\$f" "$to\client\$f" }
}
exit 0
