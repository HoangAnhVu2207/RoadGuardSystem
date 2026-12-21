[CmdletBinding()]
param(
    [int[]]$ApiLane,
    [int[]]$SqlLane,
    [switch]$SkipBuild,
    [switch]$SkipUnit,
    [switch]$SkipSql,
    [switch]$PlanOnly,
    [string]$ResultsPath = "",
    [string]$RepoRoot = ""
)

$ErrorActionPreference = 'Stop'
$scriptRoot = Split-Path -Parent $MyInvocation.MyCommand.Definition
if ([string]::IsNullOrWhiteSpace($RepoRoot)) {
    $RepoRoot = (Resolve-Path (Join-Path $scriptRoot '..\..')).Path
} else {
    $RepoRoot = (Resolve-Path $RepoRoot).Path
}

function Read-LaneNumbers {
    param([string]$ManifestPath)
    if (-not (Test-Path -LiteralPath $ManifestPath)) { throw "Missing lane manifest: $ManifestPath" }
    $manifest = Get-Content -LiteralPath $ManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $numbers = @($manifest.lanes | ForEach-Object { [int]$_.lane } | Sort-Object -Unique)
    if ($numbers.Count -eq 0) { throw "Lane manifest contains no lanes: $ManifestPath" }
    return $numbers
}

function Normalize-Lanes {
    param([int[]]$Requested, [int[]]$Available, [string]$Name)
    if ($null -eq $Requested -or $Requested.Count -eq 0) { return @($Available) }
    $invalid = @($Requested | Where-Object { $_ -notin $Available } | Sort-Object -Unique)
    if ($invalid.Count -gt 0) {
        throw "Invalid $Name lane(s): $($invalid -join ', '). Available: $($Available -join ', ')"
    }
    return @($Requested | Sort-Object -Unique)
}

function Invoke-Gate {
    param([string]$Name, [scriptblock]$Action, [System.Collections.Generic.List[object]]$Summary)
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $status = 'PASS'
    $exitCode = 0
    try {
        $global:LASTEXITCODE = 0
        & $Action
        if (-not $?) { $exitCode = if ($LASTEXITCODE -ne 0) { $LASTEXITCODE } else { 1 }; $status = 'FAIL' }
    } catch {
        $exitCode = 1
        $status = 'FAIL'
        Write-Error $_
    } finally {
        $watch.Stop()
        $Summary.Add([pscustomobject]@{
            Gate = $Name
            Status = $status
            ExitCode = $exitCode
            Seconds = [math]::Round($watch.Elapsed.TotalSeconds, 2)
        })
    }
    if ($status -eq 'FAIL') { throw "Preflight gate failed: $Name (exit $exitCode)" }
}

function Assert-TrxResults {
    param([string]$ResultsDirectory)
    $files = @(Get-ChildItem -LiteralPath $ResultsDirectory -Filter '*.trx' -Recurse -File -ErrorAction SilentlyContinue)
    if ($files.Count -eq 0) { throw "No TRX result file found in $ResultsDirectory" }
    foreach ($file in $files) {
        [xml]$trx = Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8
        $results = @($trx.TestRun.Results.UnitTestResult)
        if ($results.Count -eq 0) { throw "TRX contains no test results: $($file.FullName)" }
        $bad = @($results | Where-Object { $_.outcome -notin @('Passed', 'NotExecuted') -or $_.outcome -eq 'NotExecuted' })
        if ($bad.Count -gt 0) {
            $sample = ($bad | Select-Object -First 3 | ForEach-Object { "$($_.testName)=$($_.outcome)" }) -join '; '
            throw "TRX has $($bad.Count) non-passing result(s) in $($file.Name): $sample"
        }
        $counters = $trx.TestRun.ResultSummary.Counters
        if ($counters -and ([int]$counters.failed -gt 0 -or [int]$counters.error -gt 0)) {
            throw "TRX summary reports failed/error tests in $($file.Name)."
        }
    }
}

Push-Location $RepoRoot
try {
    $apiManifest = Join-Path $scriptRoot 'api-lanes.json'
    $sqlManifest = Join-Path $scriptRoot 'sql-lanes.json'
    $apiAvailable = Read-LaneNumbers $apiManifest
    $sqlAvailable = Read-LaneNumbers $sqlManifest
    $apiSelected = Normalize-Lanes $ApiLane $apiAvailable 'API'
    $sqlSelected = if ($SkipSql) { @() } else { Normalize-Lanes $SqlLane $sqlAvailable 'SQL' }

    $runId = [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ') + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 8)
    if ([string]::IsNullOrWhiteSpace($ResultsPath)) {
        $ResultsPath = Join-Path $RepoRoot ("TestResults/Preflight/$runId")
    } elseif (-not [IO.Path]::IsPathRooted($ResultsPath)) {
        $ResultsPath = Join-Path $RepoRoot $ResultsPath
    }
    $ResultsPath = [IO.Path]::GetFullPath($ResultsPath)
    $null = New-Item -ItemType Directory -Force -Path $ResultsPath

    $summary = [System.Collections.Generic.List[object]]::new()
    Write-Host "Preflight repository: $RepoRoot"
    Write-Host "API lanes: $($apiSelected -join ', ')"
    Write-Host "SQL lanes: $($sqlSelected -join ', ')"
    Write-Host "Results: $ResultsPath"

    if ($PlanOnly) {
        $plan = [pscustomobject]@{
            RepoRoot = $RepoRoot
            ApiLanes = @($apiSelected)
            SqlLanes = @($sqlSelected)
            SkipBuild = [bool]$SkipBuild
            SkipUnit = [bool]$SkipUnit
            SkipSql = [bool]$SkipSql
            Coverage = $false
            ResultsPath = $ResultsPath
        }
        $plan | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $ResultsPath 'preflight-plan.json') -Encoding UTF8
        Write-Host 'PLAN_ONLY: no build or tests were started.' -ForegroundColor Yellow
        exit 0
    }

    Invoke-Gate 'Verify-CiWorkflow' { pwsh -NoProfile -File (Join-Path $scriptRoot 'Verify-CiWorkflow.ps1') } $summary
    Invoke-Gate 'Verify-TestLanes' { pwsh -NoProfile -File (Join-Path $scriptRoot 'Verify-TestLanes.Tests.ps1') } $summary
    Invoke-Gate 'GitDiffCheck' { git diff --check } $summary

    if (-not $SkipBuild) {
        Invoke-Gate 'Restore' { dotnet restore RoadGuardSystem.slnx } $summary
        Invoke-Gate 'Build' { dotnet build RoadGuardSystem.slnx --no-restore --no-incremental } $summary
    } else {
        $summary.Add([pscustomobject]@{ Gate = 'Restore'; Status = 'SKIPPED'; ExitCode = 0; Seconds = 0 })
        $summary.Add([pscustomobject]@{ Gate = 'Build'; Status = 'SKIPPED'; ExitCode = 0; Seconds = 0 })
    }

    if (-not $SkipUnit) {
        $unitResults = Join-Path $ResultsPath 'UnitTests'
        Invoke-Gate 'UnitTests' { dotnet test tests/RoadGuardSystem.UnitTests/RoadGuardSystem.UnitTests.csproj --no-build --no-restore --nologo -v q --logger "trx;LogFileName=unit.trx" --results-directory $unitResults } $summary
    } else {
        $summary.Add([pscustomobject]@{ Gate = 'UnitTests'; Status = 'SKIPPED'; ExitCode = 0; Seconds = 0 })
    }

    foreach ($lane in $apiSelected) {
        $laneResults = Join-Path $ResultsPath "ApiLane-$lane"
        Invoke-Gate "ApiLane-$lane" { pwsh -NoProfile -File (Join-Path $scriptRoot 'Invoke-ApiLane.ps1') -Lane $lane -ResultsPath $laneResults } $summary
        Invoke-Gate "ApiLane-$lane-Results" { Assert-TrxResults $laneResults } $summary
    }

    if ($sqlSelected.Count -gt 0 -and -not $env:ROADGUARD_TEST_SQL_SERVER_CONNECTION_STRING) {
        $summary.Add([pscustomobject]@{ Gate = 'SqlPrerequisite'; Status = 'BLOCKED'; ExitCode = 2; Seconds = 0 })
        throw 'SQL preflight is BLOCKED: ROADGUARD_TEST_SQL_SERVER_CONNECTION_STRING is not set. Start the approved disposable SQL container and provide its scoped connection string.'
    }
    foreach ($lane in $sqlSelected) {
        $laneResults = Join-Path $ResultsPath "SqlLane-$lane"
        Invoke-Gate "SqlLane-$lane" { pwsh -NoProfile -File (Join-Path $scriptRoot 'Invoke-SqlLane.ps1') -Lane $lane -ResultsPath $laneResults } $summary
        Invoke-Gate "SqlLane-$lane-Results" { Assert-TrxResults $laneResults } $summary
    }

    $summaryPath = Join-Path $ResultsPath 'preflight-summary.json'
    $summary | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $summaryPath -Encoding UTF8
    $summary | Format-Table -AutoSize | Out-Host
    Write-Host "Preflight PASS. Summary: $summaryPath" -ForegroundColor Green
    exit 0
} catch {
    if ($summary) {
        $summaryPath = Join-Path $ResultsPath 'preflight-summary.json'
        $summary | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $summaryPath -Encoding UTF8
        $summary | Format-Table -AutoSize | Out-Host
        Write-Error "Preflight FAILED or BLOCKED. Summary: $summaryPath"
    } else {
        Write-Error "Preflight input or setup failed: $($_.Exception.Message)"
    }
    exit 1
} finally {
    Pop-Location
}
