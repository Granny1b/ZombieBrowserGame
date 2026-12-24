<#
    What deploy-gameserver.ps1 and deploy-web.ps1 have in common: checks, ssh and scp, and sending the VM-side script.
    Not a command: both read it with ". deploy-common.ps1". Windows PowerShell 5.1 and PowerShell 7.
#>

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

# ------------------------------------------------------------------ the VM

function Connect-Vm {
    # Checks the arguments, finds the tools and packs the VM-side script. Contacts nobody yet.
    param(
        [string]$VmHost, [string]$VmUser, [int]$SshPort, [string]$SshKey, [string]$RemoteRepoPath,
        [string]$ReleaseScript
    )
    Assert-Matches $VmHost '^[A-Za-z0-9._:-]+$' 'VmHost'
    if ($VmUser) { Assert-Matches $VmUser '^[A-Za-z0-9._-]+$' 'VmUser' }
    Assert-Matches $RemoteRepoPath '^[A-Za-z0-9_./~-]+$' 'RemoteRepoPath'

    $target = $VmHost
    if ($VmUser) { $target = "$VmUser@$VmHost" }

    $sshOptions = @('-o', 'ConnectTimeout=15', '-o', 'ServerAliveInterval=15', '-o', 'ServerAliveCountMax=4')
    if ($SshKey) {
        $keyPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($SshKey)
        if (-not (Test-Path -LiteralPath $keyPath -PathType Leaf)) { throw "SSH key not found: $keyPath" }
        $sshOptions += @('-i', $keyPath, '-o', 'IdentitiesOnly=yes')
    }

    $sysRoot = $env:SystemRoot

    # The VM-side logic lives in the release script, with release-common.sh in front of it. Both are sent gzip+base64-encoded
    # inside the ssh command (so the PC's version always runs, LF line endings guaranteed, and the
    # command line stays a few KB) and run with bash on the VM.
    $text = ''
    foreach ($file in @((Join-Path (Split-Path -Parent $ReleaseScript) 'release-common.sh'), $ReleaseScript)) {
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing $file (it is sent to the VM and must sit next to this script)." }
        $text += ([IO.File]::ReadAllText($file) -replace "`r`n", "`n") + "`n"
    }
    $bytes = [Text.Encoding]::UTF8.GetBytes($text)
    $buffer = New-Object IO.MemoryStream
    $gzip = New-Object IO.Compression.GZipStream($buffer, [IO.Compression.CompressionMode]::Compress)
    $gzip.Write($bytes, 0, $bytes.Length)
    $gzip.Close()

    return [pscustomobject]@{
        Target         = $target
        SshPort        = $SshPort
        SshOptions     = $sshOptions
        RemoteRepoPath = $RemoteRepoPath
        ScriptB64      = [Convert]::ToBase64String($buffer.ToArray())
        Ssh            = Resolve-NativeTool 'ssh' @("$sysRoot\Sysnative\OpenSSH\ssh.exe", "$sysRoot\System32\OpenSSH\ssh.exe")
        Scp            = Resolve-NativeTool 'scp' @("$sysRoot\Sysnative\OpenSSH\scp.exe", "$sysRoot\System32\OpenSSH\scp.exe")
        Tar            = Resolve-NativeTool 'tar' @("$sysRoot\Sysnative\tar.exe", "$sysRoot\System32\tar.exe")
    }
}

function Invoke-VmScript($Vm, [string[]]$ScriptArgs, [string]$What, [switch]$CaptureOutput) {
    $allArgs = @('--repo', $Vm.RemoteRepoPath) + $ScriptArgs
    foreach ($a in $allArgs) {
        if ($a.Contains("'")) { throw "Remote argument contains a single quote: $a" }
    }
    $quoted = ($allArgs | ForEach-Object { "'" + $_ + "'" }) -join ' '
    $remoteCommand = 't=$(mktemp) || exit 1; echo ' + $Vm.ScriptB64 +
        ' | base64 -d | gunzip > $t || { rm -f $t; exit 1; }; bash $t ' + $quoted + '; rc=$?; rm -f $t; exit $rc'
    $sshArgs = @('-p', "$($Vm.SshPort)") + $Vm.SshOptions + @($Vm.Target, $remoteCommand)
    Invoke-Native -FilePath $Vm.Ssh -ArgumentList $sshArgs -What $What -CaptureOutput:$CaptureOutput
}

function Get-VmBuildsFolder($Vm, [double]$NeededBytes) {
    # Runs "prepare": the folder for the releases on the VM, once there is room enough.
    $prepareOutput = Invoke-VmScript $Vm -ScriptArgs @('prepare') -What 'Remote prepare (ssh)' -CaptureOutput
    $buildsDir = $null
    $freeKb = $null
    foreach ($line in @($prepareOutput)) {
        if ("$line" -match '^BUILDS_DIR=(.+)$') { $buildsDir = $Matches[1].Trim() }
        if ("$line" -match '^FREE_KB=(\d+)$') { $freeKb = [double]$Matches[1] }
    }
    if (-not $buildsDir) { throw "Remote prepare did not report BUILDS_DIR. Output: $($prepareOutput -join ' | ')" }
    Assert-Matches $buildsDir '^/[A-Za-z0-9_./-]+$' 'Remote builds folder'
    Write-Host "    builds folder: $buildsDir"
    if ($null -ne $freeKb -and $freeKb * 1KB -lt $NeededBytes) {
        throw ("Not enough disk space on the VM: {0} free, about {1} needed." -f (Format-Size ($freeKb * 1KB)), (Format-Size $NeededBytes))
    }
    return $buildsDir
}

function Send-VmFile($Vm, [string]$File, [string]$RemoteFile) {
    Write-Step "Uploading to $($Vm.Target):$RemoteFile"
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $scpArgs = @('-P', "$($Vm.SshPort)", '-q') + $Vm.SshOptions + @($File, "$($Vm.Target):$RemoteFile")
    Invoke-Native -FilePath $Vm.Scp -ArgumentList $scpArgs -What 'scp (upload)'
    Write-Host ("    uploaded in {0:N1} s" -f $sw.Elapsed.TotalSeconds)
}
