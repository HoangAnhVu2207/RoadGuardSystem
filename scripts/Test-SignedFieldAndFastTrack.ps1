param(
    [Parameter(Mandatory)][string]$MinioImage,
    [Parameter(Mandatory)][string]$ResultsPath
)
$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repository 'tests/RoadGuardSystem.ApiTests/RoadGuardSystem.ApiTests.csproj'
$previous = $env:RG_MINIO_IMAGE
try {
    # Only Testcontainers-owned SQL/MinIO and a generated per-test database are used.
    # No external connection string, server SSH, compose down, seed or shared DB reset.
    $env:RG_MINIO_IMAGE = $MinioImage
    Push-Location $repository
    try {
        & dotnet test $project --filter 'FullyQualifiedName~H5OfflinePositiveHttpTests|FullyQualifiedName~ND01OriginalWindowHttpTests|FullyQualifiedName~LD07RoadCoverageHttpTests' --logger 'trx;LogFileName=signed-field-ft.trx' --results-directory $ResultsPath --verbosity quiet
        if ($LASTEXITCODE -ne 0) { throw 'Signed FIELD/Fast Track fixture tests failed; inspect TRX.' }
        & (Join-Path $repository 'tests/CI/Verify-TestResults.ps1') -ResultsPath $ResultsPath
    } finally { Pop-Location }
} finally { $env:RG_MINIO_IMAGE = $previous }
