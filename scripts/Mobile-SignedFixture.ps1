param(
    [Parameter(Mandatory)][ValidateSet('Start', 'AddCases', 'Smoke', 'Journey', 'RouteSegment', 'Status', 'Cleanup')][string]$Action,
    [Parameter(Mandatory)][string]$StateDirectory,
    [ValidateRange(1024,65535)][int]$ApiPort = 18194,
    [ValidateRange(1024,65535)][int]$StoragePort = 19194,
    [string]$MinioImage = 'roadguard-ci/minio:source-pinned',
    [ValidatePattern('^[a-zA-Z0-9-]{1,60}$')][string]$CaseSet
)
$ErrorActionPreference = 'Stop'
$repository = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$state = [IO.Path]::GetFullPath($StateDirectory)
if ($state.Equals($repository, [StringComparison]::OrdinalIgnoreCase) -or $state.StartsWith($repository + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'StateDirectory must be outside the repository.'
}
$ancestor = $state
while ($ancestor) {
    if (Test-Path -LiteralPath (Join-Path $ancestor '.git')) { throw 'Private state cannot be placed inside any Git checkout.' }
    if ((Test-Path -LiteralPath $ancestor) -and ((Get-Item -LiteralPath $ancestor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Use an ordinary private directory, not a symlink/junction.'
    }
    $parent = [IO.Path]::GetDirectoryName($ancestor)
    if ($parent -eq $ancestor) { break }
    $ancestor = $parent
}
if ($ApiPort -eq $StoragePort) { throw 'API and storage ports must differ.' }
$recordPath = Join-Path $state 'owner.json'
if (-not (Test-Path -LiteralPath $recordPath)) {
    if ($Action -ne 'Start') { throw 'Start must create the owned fixture first.' }
    if ((Test-Path -LiteralPath $state) -and @(Get-ChildItem -LiteralPath $state -Force).Count) { throw 'Refusing a nonempty unowned state directory.' }
    [void](New-Item -ItemType Directory -Path $state -Force)
    if ($IsWindows) {
        $grant = '{0}\{1}:(OI)(CI)F' -f $env:USERDOMAIN,$env:USERNAME
        & icacls $state /inheritance:r /grant:r $grant | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Could not restrict private state directory ACL.' }
    }
    $owner = [guid]::NewGuid().ToString('N')
    @{ owner=$owner; project=('rg-signed-' + $owner.Substring(0,12)); apiPort=$ApiPort; storagePort=$StoragePort; minioImage=$MinioImage } |
        ConvertTo-Json | Set-Content -LiteralPath $recordPath -Encoding utf8NoBOM
}
$operationLock = [IO.File]::Open((Join-Path $state 'operation.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
$previousEnvironment = @{}
foreach ($name in @('RG_SIGNED_OWNER','RG_SIGNED_API_PORT','RG_SIGNED_STORAGE_PORT','RG_SIGNED_MINIO_IMAGE','RG_SIGNED_SHA','RG_SIGNED_TREE')) {
    $previousEnvironment[$name] = [Environment]::GetEnvironmentVariable($name)
}
try {
    $record = Get-Content -LiteralPath $recordPath -Raw | ConvertFrom-Json
    if ($record.owner -notmatch '^[0-9a-f]{32}$' -or $record.project -cne ('rg-signed-' + $record.owner.Substring(0,12))) { throw 'Invalid owner marker.' }
    $compose = Join-Path $repository 'deploy/mobile-signed/compose.yaml'
    function InvokeOwnedDocker([string[]]$Arguments) {
        & docker @Arguments
        if ($LASTEXITCODE -ne 0) { throw ('Docker operation failed: ' + $Arguments[0]) }
    }
    function Resources([string]$Kind) {
        $selector = 'label=com.docker.compose.project=' + $record.project
        $ids = switch ($Kind) {
            'container' { @(& docker ps -aq --filter $selector) }
            'network' { @(& docker network ls -q --filter $selector) }
            'volume' { @(& docker volume ls -q --filter $selector) }
        }
        if ($LASTEXITCODE -ne 0) { throw 'Cannot inspect owned resources.' }
        foreach ($id in $ids) {
            $info = & docker $Kind inspect $id | ConvertFrom-Json
            if ($LASTEXITCODE -ne 0) { throw 'Resource inspection failed.' }
            $labels = if ($Kind -eq 'container') { $info[0].Config.Labels } else { $info[0].Labels }
            if ($labels.'roadguard.mobile-signed.owner' -cne $record.owner -or $labels.'com.docker.compose.project' -cne $record.project) {
                throw ('Refusing unowned resource: ' + $id)
            }
            $id
        }
    }
    # Verify all existing project resources before any Docker mutation, including cleanup.
    $containers = @(Resources 'container'); $networks = @(Resources 'network'); $volumes = @(Resources 'volume')
    foreach($id in $containers){
        $running = & docker container inspect $id | ConvertFrom-Json
        if($LASTEXITCODE -ne 0){throw 'Cannot inspect active fixture writer.'}
        if($running[0].Config.Labels.'com.docker.compose.service' -ceq 'fixture' -and $running[0].State.Running){
            throw 'Owned fixture helper is already running; no concurrent build/recreate/cleanup is allowed.'
        }
    }
    if ($Action -eq 'Cleanup') {
        foreach ($id in $containers) { InvokeOwnedDocker -Arguments @('container','rm','--force',$id) }
        foreach ($id in $networks) { InvokeOwnedDocker -Arguments @('network','rm',$id) }
        foreach ($id in $volumes) { InvokeOwnedDocker -Arguments @('volume','rm',$id) }
        Write-Output 'Removed only ownership-verified fixture containers/networks/volumes. Host manifest/credentials retained; no image or other stack removed.'
        return
    }
    $sha = (& git -C $repository rev-parse HEAD).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'Cannot determine source revision.' }
    $files = @(& git -C $repository ls-files --cached --others --exclude-standard) | Sort-Object -Unique | Where-Object {
        $_ -match '^(RoadGuardSystem\.(API|BusinessObjects|DTOs|Repositories|Services)/|tools/RoadGuardSystem.MobileFixture/|contracts/ai/fixtures/anh02/synthetic-road-v1.mp4$|deploy/mobile-signed/(Dockerfile|compose.yaml|init.py)$|sandbox/seeds/v1/|Directory.Build.props|global.json|\.dockerignore)' -and $_ -notmatch '/(bin|obj)/'
    }
    $hashes = foreach ($file in $files) { $file + ':' + (Get-FileHash -LiteralPath (Join-Path $repository $file) -Algorithm SHA256).Hash }
    $tree = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes(($hashes -join "`n")))).ToLowerInvariant()
    if ($Action -ne 'Start' -and $record.sourceTree -cne $tree) { throw 'Source differs from built fixture. Use Start to build/update only this owned stack first.' }
    $env:RG_SIGNED_OWNER = $record.owner
    $env:RG_SIGNED_API_PORT = [string]$record.apiPort
    $env:RG_SIGNED_STORAGE_PORT = [string]$record.storagePort
    $env:RG_SIGNED_MINIO_IMAGE = $record.minioImage
    $env:RG_SIGNED_SHA = if ($Action -eq 'Start') { $sha } else { $record.sourceSha }
    $env:RG_SIGNED_TREE = $tree
    $prefix = @('compose','--project-name',$record.project,'--file',$compose)
    if ($Action -eq 'Start') {
        if ($record.apiPort -ne $ApiPort -or $record.storagePort -ne $StoragePort -or $record.minioImage -cne $MinioImage) { throw 'Existing fixture ports/image differ; no silent configuration change.' }
        InvokeOwnedDocker ($prefix + @('build','init','sql','api','fixture'))
        InvokeOwnedDocker ($prefix + @('up','-d','api'))
        $record | Add-Member -NotePropertyName sourceTree -NotePropertyValue $tree -Force
        $record | Add-Member -NotePropertyName sourceSha -NotePropertyValue $sha -Force
        $record | ConvertTo-Json | Set-Content -LiteralPath $recordPath -Encoding utf8NoBOM
    }
    $ready = $false
    for ($attempt=0; $attempt -lt 90; $attempt++) {
        try { $response=Invoke-WebRequest -Uri ('http://127.0.0.1:' + $record.apiPort + '/ready') -TimeoutSec 5; $ready=$response.StatusCode -eq 200 } catch { $ready=$false }
        if ($ready) { break }
        $apiState = @(& docker ps -a --filter ('label=com.docker.compose.project='+$record.project) --filter 'label=com.docker.compose.service=api' --format '{{.State}}')
        if ($LASTEXITCODE -ne 0) { throw 'Cannot inspect owned API startup.' }
        if ($apiState -contains 'exited' -or $apiState -contains 'dead') {
            throw 'Owned API exited during startup. Inspect its private logs; no reset or seed-marker modification performed.'
        }
        Start-Sleep -Seconds 2
    }
    if (-not $ready) { throw 'Owned API dependencies not ready; no reset/cleanup performed.' }
    $apiIds = @(& docker ps -q --filter ('label=com.docker.compose.project='+$record.project) --filter 'label=com.docker.compose.service=api')
    if($LASTEXITCODE -ne 0 -or $apiIds.Count -ne 1){throw 'Exactly one owned API instance is required.'}
    $runtime = & docker container inspect $apiIds[0] | ConvertFrom-Json
    if($LASTEXITCODE -ne 0 -or $runtime[0].Config.Labels.'roadguard.mobile-signed.source-tree' -cne $tree -or
        $runtime[0].Config.Labels.'org.opencontainers.image.revision' -cne $record.sourceSha){
        throw 'Runtime source label/tree differs from the built fixture; refusing old-binary verification.'
    }
    $toolName = $record.project + '-fixture'
    $prior = @(& docker ps -aq --filter ('name=^/' + $toolName + '$'))
    foreach ($id in $prior) {
        $info = & docker container inspect $id | ConvertFrom-Json
        if ($info[0].Config.Labels.'roadguard.mobile-signed.owner' -cne $record.owner -or $info[0].State.Running) { throw 'Fixture helper is unowned or already running; no competing writer.' }
        InvokeOwnedDocker -Arguments @('container','rm',$id)
    }
    $command = if ($Action -eq 'Smoke') {'smoke'} elseif ($Action -eq 'Journey') {'journey'} elseif ($Action -eq 'RouteSegment') {'route-segment'} elseif ($Action -eq 'Status') {'status'} else {'prepare'}
    if (-not $CaseSet) { $CaseSet = if ($Action -eq 'Start' -or $Action -eq 'Status') {'initial'} else { $Action.ToLowerInvariant() + '-' + [guid]::NewGuid().ToString('N') } }
    InvokeOwnedDocker ($prefix + @('run','--no-deps','--name',$toolName,'fixture',$command,$CaseSet))
    InvokeOwnedDocker -Arguments @('cp',($toolName + ':/progress/manifest.json'),(Join-Path $state 'manifest.json'))
    InvokeOwnedDocker -Arguments @('cp',($toolName + ':/progress/last-http-checks.json'),(Join-Path $state 'last-http-checks.json'))
    # Copy the private accounts file without ever writing its contents to stdout.
    InvokeOwnedDocker -Arguments @('cp',($toolName + ':/handoff/accounts.private.json'),(Join-Path $state 'accounts.private.json'))
    Write-Output ('Persistent API: http://127.0.0.1:' + $record.apiPort + '/api/v1; Emulator: http://10.0.2.2:' + $record.apiPort + '/api/v1')
    Write-Output ('Signed storage authority: http://10.0.2.2:' + $record.storagePort + '; host manifest/private accounts: ' + $state)
} finally {
    foreach ($name in $previousEnvironment.Keys) { [Environment]::SetEnvironmentVariable($name,$previousEnvironment[$name]) }
    $operationLock.Dispose()
}
