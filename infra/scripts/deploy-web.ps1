<#
.SYNOPSIS
    Puts the web page (the WebGL client) from this PC online on the VM, and takes it back.

.DESCRIPTION
    Runs on the Windows PC (Windows PowerShell 5.1 or PowerShell 7), with the same tools and the
    same SSH access as deploy-gameserver.ps1.

    Deploy (default):
      1. Checks that the build is whole: index.html, the four files in Build/ that it asks for,
         TemplateData/ and licenses/.
      2. Checks the repo path, WEBGL_BUILD_DIR and free disk space on the VM (ssh).
      3. Packs it with a list of checksums and copies it with scp to infra/webgl-builds/ on the VM,
         beside the live page and never into it.
      4. Over ssh (infra/scripts/web-release.sh, sent from this PC): unpacks it, compares the
         checksum of every file, keeps a page that was put there by hand as a release, and
         switches with renames, index.html last. Players see the old page or the new one.
         Keeps the newest -Keep releases (never deleting current or previous).

    -Rollback puts the page before this one online again. Running it twice goes forward again.
    -Status shows what is online.

    Page and game server belong together: deploy or roll back both.

.EXAMPLE
    .\infra\scripts\deploy-web.ps1 -VmHost zgz-vm -VmUser sam -DryRun

.EXAMPLE
    .\infra\scripts\deploy-web.ps1 -VmHost zgz-vm -VmUser sam

.EXAMPLE
    .\infra\scripts\deploy-web.ps1 -VmHost zgz-vm -VmUser sam -Rollback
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

    # Unity WebGL build folder. Default: <repo>/client/Builds/WebGL.
    [Parameter(ParameterSetName = 'Deploy')]
    [string]$BuildPath,

    # How many releases to keep on the VM (current and previous are always kept).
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

$scriptDir = $PSScriptRoot
. (Join-Path $scriptDir 'deploy-common.ps1')
$repoRoot = Split-Path -Parent (Split-Path -Parent $scriptDir)
$isDryRun = [bool]$DryRun -or [bool]$WhatIfPreference

function Assert-WholePage([string]$Dir) {
    $index = Join-Path $Dir 'index.html'
    if (-not (Test-Path -LiteralPath $index -PathType Leaf)) { throw "No index.html in $Dir. Is this a WebGL build?" }
    $html = [IO.File]::ReadAllText($index)
    $inBuild = @()
    if (Test-Path -LiteralPath (Join-Path $Dir 'Build') -PathType Container) {
        $inBuild = @(Get-ChildItem -LiteralPath (Join-Path $Dir 'Build') -File)
    }
    foreach ($part in 'loader.js', 'framework.js', 'data', 'wasm') {
        # Brotli or not packed: the proxy sends nothing else with the right header.
        $found = @($inBuild | Where-Object { $_.Length -gt 0 -and $_.Name -match ('\.' + [regex]::Escape($part) + '(\.br)?$') })
        if ($found.Count -ne 1) { throw "Build/ must hold exactly one *.$part or *.$part.br, found $($found.Count). The build is not whole; build it again into an empty folder." }
        if (-not $html.Contains("/$($found[0].Name)`"")) { throw "index.html does not ask for Build/$($found[0].Name): the files are of different builds." }
    }
    foreach ($name in 'TemplateData', 'licenses') {
        $folder = Join-Path $Dir $name
        if (-not (Test-Path -LiteralPath $folder -PathType Container) -or @(Get-ChildItem -LiteralPath $folder -Recurse -File).Count -eq 0) {
            throw "Missing $folder. The build is not whole (licenses/ must be online with the game)."
        }
    }
}

function Write-GoesTogether([string]$Options) {
    Write-Host 'The game server and the web page go together. If the game server is not at the same version yet:' -ForegroundColor Yellow
    Write-Host "    .\infra\scripts\deploy-gameserver.ps1 -VmHost $VmHost$(if ($VmUser) { " -VmUser $VmUser" })$Options" -ForegroundColor Yellow
}

function Invoke-Main {
    $vm = Connect-Vm -VmHost $VmHost -VmUser $VmUser -SshPort $SshPort -SshKey $SshKey -RemoteRepoPath $RemoteRepoPath `
        -ReleaseScript (Join-Path $scriptDir 'web-release.sh')
    $target = $vm.Target

    # -------------------------------------------------------------- rollback / status
    if ($PSCmdlet.ParameterSetName -eq 'Rollback' -or $PSCmdlet.ParameterSetName -eq 'Status') {
        $command = 'status'
        if ($Rollback) { $command = 'rollback' }
        if ($isDryRun) {
            Write-Step "DRY RUN: would run 'web-release.sh --repo $RemoteRepoPath $command' on $target (port $SshPort)"
        } else {
            if ($Rollback -and -not $PSCmdlet.ShouldProcess("$target ($RemoteRepoPath)", 'Put the previous web page online')) { return }
            Write-Step "Running '$command' on $target"
            Invoke-VmScript $vm -ScriptArgs @($command) -What "Remote $command"
        }
        if ($Rollback) { Write-GoesTogether ' -Rollback' }
        return
    }

    # -------------------------------------------------------------- deploy: validate build
    if (-not $BuildPath) { $BuildPath = Join-Path $repoRoot 'client\Builds\WebGL' }
    $buildDir = $PSCmdlet.GetUnresolvedProviderPathFromPSPath($BuildPath).TrimEnd('\', '/')
    Write-Step "Validating build folder $buildDir"
    if (-not (Test-Path -LiteralPath $buildDir -PathType Container)) {
        throw "Build folder not found: $buildDir. Build it first in Unity (Tools > Build > WebGL) or pass -BuildPath."
    }
    Assert-WholePage $buildDir

    $files = @(Get-ChildItem -LiteralPath $buildDir -Recurse -File -Force)
    $buildBytes = [double]0
    foreach ($f in $files) { $buildBytes += $f.Length }
    Write-Host ("    files: {0}   size: {1}   built: {2:yyyy-MM-dd HH:mm}" -f $files.Count, (Format-Size $buildBytes), (Get-Item -LiteralPath (Join-Path $buildDir 'index.html')).LastWriteTime)

    $releaseId = (Get-Date).ToUniversalTime().ToString('yyyyMMdd-HHmmss')
    $work = Join-Path ([IO.Path]::GetTempPath()) "webgl-$releaseId"
    $archive = "$work.tar.gz"
    $remoteUpload = "<webgl-builds>/.upload-$releaseId.tar.gz"

    if ($isDryRun) {
        Write-Step 'DRY RUN: nothing is packed, copied or changed. Plan:'
        Write-Host "    1. ssh $target (port $SshPort): web-release.sh --repo $RemoteRepoPath prepare"
        Write-Host "    2. $($vm.Tar) -czf `"$archive`" (the checksums) -C `"$buildDir`" ."
        Write-Host "    3. $($vm.Scp) `"$archive`" ${target}:$remoteUpload"
        Write-Host "    4. ssh ${target}: web-release.sh --repo $RemoteRepoPath activate $remoteUpload $releaseId $Keep"
        Write-Host "       -> webgl-builds/$releaseId, compared by checksum, then online by renames; previous -> the page online now; keep $Keep"
        Write-GoesTogether ''
        return
    }

    if (-not $PSCmdlet.ShouldProcess("$target ($RemoteRepoPath)", "Put web page $releaseId online")) { return }

    try {
        # ---------------------------------------------------------- prepare on the VM
        Write-Step "Preparing $target"
        # The archive, the release, the copy that goes online, and a page put there by hand that is kept: four times, + 10 %
        $buildsDir = Get-VmBuildsFolder $vm -NeededBytes ($buildBytes * 4.4)

        # ---------------------------------------------------------- pack
        Write-Step "Packing $(Split-Path -Leaf $archive)"
        New-Item -ItemType Directory -Path $work | Out-Null
        $sums = foreach ($f in $files) {
            $relative = $f.FullName.Substring($buildDir.Length + 1).Replace('\', '/')
            # As on the VM: what begins with a dot at the top is not part of the page.
            if (-not $relative.StartsWith('.')) { (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant() + "  ./$relative`n" }
        }
        [IO.File]::WriteAllText((Join-Path $work '.sha256'), ($sums -join ''), (New-Object Text.UTF8Encoding($false)))
        Invoke-Native -FilePath $vm.Tar -ArgumentList @('-czf', $archive, '-C', $work, '.sha256', '-C', $buildDir, '.') -What 'tar (packing the build)'
        Write-Host ("    archive: {0}" -f (Format-Size (Get-Item -LiteralPath $archive).Length))

        # ---------------------------------------------------------- upload
        $remoteArchive = "$buildsDir/.upload-$releaseId.tar.gz"
        Send-VmFile $vm $archive $remoteArchive

        # ---------------------------------------------------------- activate
        Write-Step "Putting $releaseId online on $target"
        Invoke-VmScript $vm -ScriptArgs @('activate', $remoteArchive, $releaseId, "$Keep") -What 'Remote activate (ssh)'

        Write-Step "Online: $releaseId on $target. Take it back with: .\infra\scripts\deploy-web.ps1 -VmHost $VmHost$(if ($VmUser) { " -VmUser $VmUser" }) -Rollback"
        Write-GoesTogether ''
    } finally {
        foreach ($left in $archive, $work) {
            if (Test-Path -LiteralPath $left) { Remove-Item -LiteralPath $left -Recurse -Force -WhatIf:$false }
        }
    }
}

try {
    Invoke-Main
    exit 0
} catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
