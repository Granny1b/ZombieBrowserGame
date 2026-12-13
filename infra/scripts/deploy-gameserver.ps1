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

# ------------------------------------------------------------------ helpers

function Write-Step([string]$Message) {
    Write-Host "==> $Message" -ForegroundColor Cyan
}

function Resolve-NativeTool([string]$Name, [string[]]$Candidates) {
    foreach ($candidate in $Candidates) {
        if ($candidate -and (Test-Path -LiteralPath $candidate -PathType Leaf)) { return $candidate }
    }
    $cmd = Get-Command "$Name.exe" -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($null -ne $cmd) { return $cmd.Path }
    throw "$Name.exe not found. Install the Windows 'OpenSSH Client' optional feature (Settings > System > Optional features)."
}

function Invoke-Native {
    # Runs a native command and throws if its exit code is not 0.
    # ErrorActionPreference is relaxed inside so that Windows PowerShell 5.1 does not turn
    # ordinary stderr output (ssh banners, warnings) into terminating errors.
    param(
        [Parameter(Mandatory = $true)][string]$FilePath,
        [Parameter(Mandatory = $true)][string[]]$ArgumentList,
        [Parameter(Mandatory = $true)][string]$What,
        [switch]$CaptureOutput
    )
    Write-Verbose ("{0} {1}" -f $FilePath, ($ArgumentList -join ' '))
    $savedPreference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        if ($CaptureOutput) {
            $output = & $FilePath @ArgumentList
        } else {
            & $FilePath @ArgumentList | Out-Host
        }
        $exitCode = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $savedPreference
    }
    if ($exitCode -ne 0) {
        throw "$What failed (exit code $exitCode)."
    }
    if ($CaptureOutput) { return $output }
}

function Format-Size([double]$Bytes) {
    if ($Bytes -ge 1GB) { return '{0:N2} GB' -f ($Bytes / 1GB) }
    if ($Bytes -ge 1MB) { return '{0:N1} MB' -f ($Bytes / 1MB) }
    return '{0:N0} KB' -f ($Bytes / 1KB)
}

function Assert-Matches([string]$Value, [string]$Pattern, [string]$Name) {
    if ($Value -notmatch $Pattern) {
        throw "$Name '$Value' contains unsupported characters (allowed: $Pattern)."
    }
}

# ------------------------------------------------------------------ setup

$scriptDir = $PSScriptRoot
$repoRoot = Split-Path -Parent (Split-Path -Parent $scriptDir)
$releaseScript = Join-Path $scriptDir 'gameserver-release.sh'
$isDryRun = [bool]$DryRun -or [bool]$WhatIfPreference

function Invoke-Main {
    if (-not (Test-Path -LiteralPath $releaseScript -PathType Leaf)) {
        throw "Missing $releaseScript (it is sent to the VM and must sit next to this script)."
    }

    Assert-Matches $VmHost '^[A-Za-z0-9._:-]+$' 'VmHost'
    if ($VmUser) { Assert-Matches $VmUser '^[A-Za-z0-9._-]+$' 'VmUser' }
    Assert-Matches $RemoteRepoPath '^[A-Za-z0-9_./~-]+$' 'RemoteRepoPath'

    $target = $VmHost
    if ($VmUser) { $target = "$VmUser@$VmHost" }

    $sshOptions = @('-o', 'ConnectTimeout=15', '-o', 'ServerAliveInterval=15', '-o', 'ServerAliveCountMax=4')
    if ($SshKey) {
        $keyPath = $PSCmdlet.GetUnresolvedProviderPathFromPSPath($SshKey)
        if (-not (Test-Path -LiteralPath $keyPath -PathType Leaf)) { throw "SSH key not found: $keyPath" }
        $sshOptions += @('-i', $keyPath, '-o', 'IdentitiesOnly=yes')
    }

    $sysRoot = $env:SystemRoot
    $ssh = Resolve-NativeTool 'ssh' @("$sysRoot\Sysnative\OpenSSH\ssh.exe", "$sysRoot\System32\OpenSSH\ssh.exe")
    $scp = Resolve-NativeTool 'scp' @("$sysRoot\Sysnative\OpenSSH\scp.exe", "$sysRoot\System32\OpenSSH\scp.exe")
    $tar = Resolve-NativeTool 'tar' @("$sysRoot\Sysnative\tar.exe", "$sysRoot\System32\tar.exe")

    # The VM-side logic lives in gameserver-release.sh. It is sent gzip+base64-encoded inside
    # the ssh command (so the PC's version always runs, LF line endings guaranteed, and the
    # command line stays a few KB) and run with bash on the VM.
    $releaseScriptText = [IO.File]::ReadAllText($releaseScript) -replace "`r`n", "`n"
    $releaseScriptBytes = [Text.Encoding]::UTF8.GetBytes($releaseScriptText)
    $buffer = New-Object IO.MemoryStream
    $gzip = New-Object IO.Compression.GZipStream($buffer, [IO.Compression.CompressionMode]::Compress)
    $gzip.Write($releaseScriptBytes, 0, $releaseScriptBytes.Length)
    $gzip.Close()
    $releaseScriptB64 = [Convert]::ToBase64String($buffer.ToArray())

    $invokeRemote = {
        param([string[]]$ScriptArgs, [string]$What, [switch]$CaptureOutput)
        $allArgs = @('--repo', $RemoteRepoPath) + $ScriptArgs
        foreach ($a in $allArgs) {
            if ($a.Contains("'")) { throw "Remote argument contains a single quote: $a" }
        }
        $quoted = ($allArgs | ForEach-Object { "'" + $_ + "'" }) -join ' '
        $remoteCommand = 't=$(mktemp) || exit 1; echo ' + $releaseScriptB64 +
            ' | base64 -d | gunzip > $t || { rm -f $t; exit 1; }; bash $t ' + $quoted + '; rc=$?; rm -f $t; exit $rc'
        $sshArgs = @('-p', "$SshPort") + $sshOptions + @($target, $remoteCommand)
        Invoke-Native -FilePath $ssh -ArgumentList $sshArgs -What $What -CaptureOutput:$CaptureOutput
    }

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
        & $invokeRemote -ScriptArgs @($command) -What "Remote $command"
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
        Write-Host "    2. $tar -czf `"$archive`" -C `"$buildDir`" ."
        Write-Host "    3. $scp `"$archive`" ${target}:$remoteUpload"
        Write-Host "    4. ssh ${target}: gameserver-release.sh --repo $RemoteRepoPath activate $remoteUpload $releaseId $exeName $Keep"
        Write-Host "       -> builds/$releaseId, current -> $releaseId, previous -> old current, keep $Keep, recreate running gameserver*/bots services"
        return
    }

    if (-not $PSCmdlet.ShouldProcess("$target ($RemoteRepoPath)", "Deploy game-server build $releaseId")) { return }

    try {
        # ---------------------------------------------------------- prepare on the VM
        Write-Step "Preparing $target"
        $prepareOutput = & $invokeRemote -ScriptArgs @('prepare') -What 'Remote prepare (ssh)' -CaptureOutput
        $buildsDir = $null
        $freeKb = $null
        foreach ($line in @($prepareOutput)) {
            if ("$line" -match '^BUILDS_DIR=(.+)$') { $buildsDir = $Matches[1].Trim() }
            if ("$line" -match '^FREE_KB=(\d+)$') { $freeKb = [double]$Matches[1] }
        }
        if (-not $buildsDir) { throw "Remote prepare did not report BUILDS_DIR. Output: $($prepareOutput -join ' | ')" }
        Assert-Matches $buildsDir '^/[A-Za-z0-9_./-]+$' 'Remote builds folder'
        Write-Host "    builds folder: $buildsDir"
        if ($null -ne $freeKb) {
            # extracted build + the uploaded archive (at most the build size) + 10 %
            $neededBytes = $buildBytes * 2.2
            if ($freeKb * 1KB -lt $neededBytes) {
                throw ("Not enough disk space on the VM: {0} free, about {1} needed." -f (Format-Size ($freeKb * 1KB)), (Format-Size $neededBytes))
            }
        }

        # ---------------------------------------------------------- pack
        Write-Step "Packing $archiveName"
        if (Test-Path -LiteralPath $archive) { Remove-Item -LiteralPath $archive -Force }
        Invoke-Native -FilePath $tar -ArgumentList @('-czf', $archive, '-C', $buildDir, '.') -What 'tar (packing the build)'
        $archiveBytes = (Get-Item -LiteralPath $archive).Length
        Write-Host ("    archive: {0}" -f (Format-Size $archiveBytes))

        # ---------------------------------------------------------- upload
        $remoteArchive = "$buildsDir/.upload-$releaseId.tar.gz"
        Write-Step "Uploading to ${target}:$remoteArchive"
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $scpArgs = @('-P', "$SshPort", '-q') + $sshOptions + @($archive, "${target}:$remoteArchive")
        Invoke-Native -FilePath $scp -ArgumentList $scpArgs -What 'scp (upload)'
        Write-Host ("    uploaded in {0:N1} s" -f $sw.Elapsed.TotalSeconds)

        # ---------------------------------------------------------- activate
        Write-Step "Activating release $releaseId on $target"
        & $invokeRemote -ScriptArgs @('activate', $remoteArchive, $releaseId, $exeName, "$Keep") -What 'Remote activate (ssh)'

        Write-Step "Deployed $releaseId to $target. Roll back with: .\infra\scripts\deploy-gameserver.ps1 -VmHost $VmHost$(if ($VmUser) { " -VmUser $VmUser" }) -Rollback"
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
