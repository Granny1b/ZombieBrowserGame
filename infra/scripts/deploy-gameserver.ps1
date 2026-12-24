<#
.SYNOPSIS
    Deploys the headless Unity Linux server build from this PC to the VM.

.DESCRIPTION
    Runs on the Windows PC (Windows PowerShell 5.1 or PowerShell 7). Uses the OpenSSH
    client (ssh.exe / scp.exe) and tar.exe that ship with Windows 10/11.

    Deploy (default):
      1. Checks that the build folder exists and contains the server executable
         (<Name>.x86_64 plus <Name>_Data/).
      2. Checks the repo path and free disk space on the VM (ssh).
      3. Packs it as gameserver-<UTC timestamp>.tar.gz in %TEMP% and copies it with scp
         to infra/gameserver/builds/ on the VM.
      4. Over ssh (infra/scripts/gameserver-release.sh, sent from this PC):
         extracts into builds/<timestamp>, chmod +x the executable, points
         'previous' at the old 'current' and 'current' at the new build
         (atomic ln -sfn + mv -T), keeps the newest -Keep builds (never deleting
         current or previous) and recreates running gameserver* and bots compose services.

    -Rollback swaps 'current' back to 'previous' and recreates the game servers.
    Running -Rollback twice rolls forward again.
    -Status shows what is deployed.

    Prerequisite: key-based SSH from this PC to the VM (see infra/README.md).

.EXAMPLE
    .\infra\scripts\deploy-gameserver.ps1 -VmHost zgz-vm -VmUser sam

.EXAMPLE
    .\infra\scripts\deploy-gameserver.ps1 -VmHost 192.168.1.50 -VmUser sam -DryRun

.EXAMPLE
    .\infra\scripts\deploy-gameserver.ps1 -VmHost zgz-vm -VmUser sam -Rollback
#>
[CmdletBinding(SupportsShouldProcess = $true, DefaultParameterSetName = 'Deploy')]
param(
    # VM host name or IP (or a Host alias from ~/.ssh/config).
    [Parameter(Mandatory = $true)]
    [string]$VmHost,

    # SSH user on the VM. Omit to use the user from ~/.ssh/config or your Windows user name.
    [string]$VmUser,

    [ValidateRange(1, 65535)]
    [int]$SshPort = 22,

    # Private key file. Omit to use ssh-agent / the default keys in ~/.ssh.
    [string]$SshKey,

    # Repo checkout on the VM. '~/' is expanded on the VM.
    [string]$RemoteRepoPath = '~/ZombieGrandZ',

    # Unity Linux Dedicated Server build folder. Default: <repo>/client/Builds/LinuxServer.
    [Parameter(ParameterSetName = 'Deploy')]
    [string]$BuildPath,

    # Server executable file name inside the build folder. Default: the single *.x86_64 file.
    [Parameter(ParameterSetName = 'Deploy')]
    [string]$ExecutableName,

    # How many release folders to keep on the VM (current and previous are always kept).
    [Parameter(ParameterSetName = 'Deploy')]
    [ValidateRange(1, 100)]
    [int]$Keep = 3,

    [Parameter(ParameterSetName = 'Rollback', Mandatory = $true)]
    [switch]$Rollback,

    [Parameter(ParameterSetName = 'Status', Mandatory = $true)]
    [switch]$Status,

    # Validate and print the plan without packing, copying or touching the VM. Same as -WhatIf.
    [switch]$DryRun
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

# ------------------------------------------------------------------ setup

$scriptDir = $PSScriptRoot
. (Join-Path $scriptDir 'deploy-common.ps1')
$repoRoot = Split-Path -Parent (Split-Path -Parent $scriptDir)
$releaseScript = Join-Path $scriptDir 'gameserver-release.sh'
$isDryRun = [bool]$DryRun -or [bool]$WhatIfPreference

function Invoke-Main {
    if (-not (Test-Path -LiteralPath $releaseScript -PathType Leaf)) {
        throw "Missing $releaseScript (it is sent to the VM and must sit next to this script)."
    }

    $vm = Connect-Vm -VmHost $VmHost -VmUser $VmUser -SshPort $SshPort -SshKey $SshKey -RemoteRepoPath $RemoteRepoPath -ReleaseScript $releaseScript
    $target = $vm.Target

    # -------------------------------------------------------------- rollback / status
    if ($PSCmdlet.ParameterSetName -eq 'Rollback' -or $PSCmdlet.ParameterSetName -eq 'Status') {
        $command = 'status'
        if ($Rollback) { $command = 'rollback' }
        if ($isDryRun) {
            Write-Step "DRY RUN: would run 'gameserver-release.sh --repo $RemoteRepoPath $command' on $target (port $SshPort)"
            return
        }
        if ($Rollback -and -not $PSCmdlet.ShouldProcess("$target ($RemoteRepoPath)", 'Roll back game-server build to previous')) { return }
        Write-Step "Running '$command' on $target"
        Invoke-VmScript $vm -ScriptArgs @($command) -What "Remote $command"
        if ($Rollback) { Write-Host "The web page goes together with the game server and was not touched: .\infra\scripts\deploy-web.ps1 ... -Rollback" -ForegroundColor Yellow }
        return
    }

    # -------------------------------------------------------------- deploy: validate build
    if (-not $BuildPath) { $BuildPath = Join-Path $repoRoot 'client\Builds\LinuxServer' }
    $buildDir = $PSCmdlet.GetUnresolvedProviderPathFromPSPath($BuildPath)
    Write-Step "Validating build folder $buildDir"
    if (-not (Test-Path -LiteralPath $buildDir -PathType Container)) {
        throw "Build folder not found: $buildDir. Build it first in Unity (Tools > Build > Linux Server) or pass -BuildPath."
    }

    if ($ExecutableName) {
        Assert-Matches $ExecutableName '^[A-Za-z0-9._-]+$' 'ExecutableName'
        $exeName = $ExecutableName
    } else {
        $candidates = @(Get-ChildItem -LiteralPath $buildDir -File -Filter '*.x86_64')
        if ($candidates.Count -eq 0) {
            throw "No *.x86_64 server executable in $buildDir. Is this a Linux Dedicated Server build? (or pass -ExecutableName)"
        }
        if ($candidates.Count -gt 1) {
            throw "Several *.x86_64 files in ${buildDir}: $(($candidates | ForEach-Object Name) -join ', '). Pass -ExecutableName."
        }
        $exeName = $candidates[0].Name
        Assert-Matches $exeName '^[A-Za-z0-9._-]+$' 'Server executable name'
    }
    $exePath = Join-Path $buildDir $exeName
    if (-not (Test-Path -LiteralPath $exePath -PathType Leaf)) { throw "Server executable not found: $exePath" }
    $dataDir = Join-Path $buildDir ([IO.Path]::GetFileNameWithoutExtension($exeName) + '_Data')
    if (-not (Test-Path -LiteralPath $dataDir -PathType Container)) {
        throw "Missing $dataDir next to the executable; the build looks incomplete."
    }

    $files = @(Get-ChildItem -LiteralPath $buildDir -Recurse -File -Force)
    $buildBytes = [double]0
    foreach ($f in $files) { $buildBytes += $f.Length }
    Write-Host ("    executable: {0}   files: {1}   size: {2}" -f $exeName, $files.Count, (Format-Size $buildBytes))

    $releaseId = (Get-Date).ToUniversalTime().ToString('yyyyMMdd-HHmmss')
    $archiveName = "gameserver-$releaseId.tar.gz"
    $archive = Join-Path ([IO.Path]::GetTempPath()) $archiveName
    $remoteUpload = "<builds>/.upload-$releaseId.tar.gz"

    if ($isDryRun) {
        Write-Step 'DRY RUN: nothing is packed, copied or changed. Plan:'
        Write-Host "    1. ssh $target (port $SshPort): gameserver-release.sh --repo $RemoteRepoPath prepare"
        Write-Host "    2. $($vm.Tar) -czf `"$archive`" -C `"$buildDir`" ."
        Write-Host "    3. $($vm.Scp) `"$archive`" ${target}:$remoteUpload"
        Write-Host "    4. ssh ${target}: gameserver-release.sh --repo $RemoteRepoPath activate $remoteUpload $releaseId $exeName $Keep"
        Write-Host "       -> builds/$releaseId, current -> $releaseId, previous -> old current, keep $Keep, recreate running gameserver*/bots services"
        return
    }

    if (-not $PSCmdlet.ShouldProcess("$target ($RemoteRepoPath)", "Deploy game-server build $releaseId")) { return }

    try {
        # ---------------------------------------------------------- prepare on the VM
        Write-Step "Preparing $target"
        # extracted build + the uploaded archive (at most the build size) + 10 %
        $buildsDir = Get-VmBuildsFolder $vm -NeededBytes ($buildBytes * 2.2)

        # ---------------------------------------------------------- pack
        Write-Step "Packing $archiveName"
        if (Test-Path -LiteralPath $archive) { Remove-Item -LiteralPath $archive -Force }
        Invoke-Native -FilePath $vm.Tar -ArgumentList @('-czf', $archive, '-C', $buildDir, '.') -What 'tar (packing the build)'
        $archiveBytes = (Get-Item -LiteralPath $archive).Length
        Write-Host ("    archive: {0}" -f (Format-Size $archiveBytes))

        # ---------------------------------------------------------- upload
        $remoteArchive = "$buildsDir/.upload-$releaseId.tar.gz"
        Send-VmFile $vm $archive $remoteArchive

        # ---------------------------------------------------------- activate
        Write-Step "Activating release $releaseId on $target"
        Invoke-VmScript $vm -ScriptArgs @('activate', $remoteArchive, $releaseId, $exeName, "$Keep") -What 'Remote activate (ssh)'

        Write-Step "Deployed $releaseId to $target. Roll back with: .\infra\scripts\deploy-gameserver.ps1 -VmHost $VmHost$(if ($VmUser) { " -VmUser $VmUser" }) -Rollback"
        Write-Host "The web page goes together with the game server: put the one of the same version online with .\infra\scripts\deploy-web.ps1" -ForegroundColor Yellow
    } finally {
        if (Test-Path -LiteralPath $archive) { Remove-Item -LiteralPath $archive -Force -WhatIf:$false }
    }
}

try {
    Invoke-Main
    exit 0
} catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
