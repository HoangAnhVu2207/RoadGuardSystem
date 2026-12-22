$ErrorActionPreference = 'Stop'
$script = Join-Path $PSScriptRoot 'Preflight-CI.ps1'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$temp = Join-Path ([IO.Path]::GetTempPath()) "RoadGuard_Preflight_$([Guid]::NewGuid().ToString('N'))"
$null = New-Item -ItemType Directory -Force -Path $temp
try {
    function Invoke-Preflight([string[]]$Arguments) {
        $output = & pwsh -NoProfile -File $script -RepoRoot $root -ResultsPath $temp @Arguments 2>&1 | Out-String
        [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = $output }
    }

    $default = Invoke-Preflight @('-PlanOnly')
    if ($default.ExitCode -ne 0 -or $default.Output -notmatch 'PLAN_ONLY') { throw "Default plan failed: $($default.Output)" }
    $plan = Get-Content (Join-Path $temp 'preflight-plan.json') -Raw | ConvertFrom-Json
    if (@($plan.ApiLanes).Count -ne 10 -or @($plan.SqlLanes).Count -ne 10 -or $plan.Coverage) { throw 'Default plan did not select all lanes or enabled coverage.' }

    $selected = Invoke-Preflight @('-ApiLane', 2, '-SqlLane', 3, '-SkipBuild', '-SkipUnit', '-PlanOnly')
    if ($selected.ExitCode -ne 0 -or $selected.Output -notmatch 'API lanes: 2' -or $selected.Output -notmatch 'SQL lanes: 3') { throw "Selected lane plan failed: $($selected.Output)" }

    $invalid = Invoke-Preflight @('-ApiLane', '99', '-PlanOnly')
    if ($invalid.ExitCode -eq 0 -or $invalid.Output -notmatch 'Invalid API lane') { throw 'Invalid API lane was accepted.' }

    $invalidSql = Invoke-Preflight @('-SqlLane', '99', '-PlanOnly')
    if ($invalidSql.ExitCode -eq 0 -or $invalidSql.Output -notmatch 'Invalid SQL lane') { throw 'Invalid SQL lane was accepted.' }

    $planText = Get-Content $script -Raw
    if ($planText -match 'CollectCoverage' -or $planText -match 'XPlat Code Coverage') { throw 'Normal preflight must not collect coverage.' }
    if ($planText -notmatch 'ROADGUARD_TEST_SQL_SERVER_CONNECTION_STRING') { throw 'SQL prerequisite gate is missing.' }

    $apiOnly = Invoke-Preflight @('-ApiLane', 2, '-SkipSql', '-SkipBuild', '-SkipUnit', '-PlanOnly')
    if ($apiOnly.ExitCode -ne 0 -or $apiOnly.Output -notmatch 'API lanes: 2' -or $apiOnly.Output -notmatch 'SQL lanes:') { throw "API-only plan failed: $($apiOnly.Output)" }
    Write-Output 'PASS: Preflight parameter, lane selection, invalid input, summary and coverage guards.'
} finally {
    $resolved = [IO.Path]::GetFullPath($temp)
    $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
    if (-not $resolved.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -or
        [IO.Path]::GetFileName($resolved) -notmatch '^RoadGuard_Preflight_[a-f0-9]{32}$') { throw 'Unsafe test cleanup path.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
