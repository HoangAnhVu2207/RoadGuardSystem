param([Parameter(Mandatory)][string]$EvidenceDirectory)
$ErrorActionPreference = 'Stop'
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$runner = Join-Path $repository 'scripts/Mobile-SignedFixture.ps1'
$owner = [guid]::NewGuid().ToString('N')
$project = 'rg-signed-' + $owner.Substring(0,12)
$state = Join-Path ([IO.Path]::GetFullPath($EvidenceDirectory)) ('cleanup-' + $owner)
[void](New-Item -ItemType Directory -Path $state -Force)
@{owner=$owner;project=$project;apiPort=18194;storagePort=19194;minioImage='unused'} | ConvertTo-Json |
    Set-Content -LiteralPath (Join-Path $state 'owner.json') -Encoding utf8NoBOM
$owned = $project + '-owned'
$foreign = $project + '-foreign'
$sentinel = $project + '-unrelated'
$writer = $project + '-writer'
function Native([string[]]$Arguments) { & docker @Arguments | Out-Null; if($LASTEXITCODE -ne 0){throw 'Docker ownership test setup failed.'} }
try {
    Native @('volume','create','--label',('com.docker.compose.project='+$project),'--label',('roadguard.mobile-signed.owner='+$owner),$owned)
    Native @('volume','create','--label',('com.docker.compose.project='+$project),'--label',('roadguard.mobile-signed.owner=foreign'),'--label',('roadguard.ownership-test='+$owner),$foreign)
    Native @('volume','create','--label',('roadguard.ownership-test='+$owner),$sentinel)
    $denied = $false
    try { & $runner -Action Cleanup -StateDirectory $state | Out-Null } catch { $denied = $_.Exception.Message -like '*unowned*' }
    if(-not $denied){throw 'Cleanup did not reject the conflicting owner.'}
    Native @('volume','inspect',$owned)
    Native @('volume','inspect',$foreign)
    Native @('volume','inspect',$sentinel)
    Native @('volume','rm',$foreign)
    Native @('container','create','--name',$writer,'--label',('com.docker.compose.project='+$project),
        '--label','com.docker.compose.service=fixture','--label',('roadguard.mobile-signed.owner='+$owner),
        '--label',('roadguard.ownership-test='+$owner),'--entrypoint','/bin/sh','roadguard-ci/minio:source-pinned','-c','sleep 90')
    Native @('container','start',$writer)
    $busy = $false
    try { & $runner -Action Cleanup -StateDirectory $state | Out-Null } catch { $busy = $_.Exception.Message -like '*already running*' }
    if(-not $busy){throw 'Cleanup did not reject an active fixture writer.'}
    Native @('volume','inspect',$owned)
    Native @('container','rm','--force',$writer)
    & $runner -Action Cleanup -StateDirectory $state
    $remaining = @(& docker volume ls --format '{{.Name}}' --filter ('label=com.docker.compose.project='+$project))
    if($LASTEXITCODE -ne 0 -or $remaining.Count){throw 'Owned cleanup did not finish.'}
    Native @('volume','inspect',$sentinel)
    & $runner -Action Cleanup -StateDirectory $state
    if(-not (Test-Path -LiteralPath (Join-Path $state 'owner.json'))){throw 'Cleanup deleted host evidence.'}
    Write-Output 'PASS: conflicting owner and active writer denied before deletion; owned resources removed; unrelated volume and host evidence preserved; cleanup retry safe.'
} finally {
    # Test-created empty volumes only, selected by exact unique names and verified test marker.
    foreach($name in @($foreign,$sentinel)){
        $exists = @(& docker volume ls --format '{{.Name}}' --filter ('name=^'+$name+'$'))
        if($exists.Count){
            $info = & docker volume inspect $name | ConvertFrom-Json
            if($info[0].Labels.'roadguard.ownership-test' -ceq $owner){Native @('volume','rm',$name)}
        }
    }
}
