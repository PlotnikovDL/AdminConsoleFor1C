param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [switch]$NoBuild
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path $PSScriptRoot -Parent

Push-Location $repositoryRoot
try {
    if (-not $NoBuild) {
        & dotnet build AdminConsoleFor1C.slnx -c $Configuration --nologo
        if ($LASTEXITCODE -ne 0) { throw "Solution build failed with exit code $LASTEXITCODE." }
    }
    & dotnet test AdminConsoleFor1C.slnx -c $Configuration --no-build --nologo
    if ($LASTEXITCODE -ne 0) { throw "Unit tests failed with exit code $LASTEXITCODE." }

    foreach ($checkProject in @(
        'tests/AdminConsoleFor1C.InfobaseStateChecks/AdminConsoleFor1C.InfobaseStateChecks.csproj',
        'tests/AdminConsoleFor1C.SessionStateChecks/AdminConsoleFor1C.SessionStateChecks.csproj',
        'tests/AdminConsoleFor1C.ClusterLicenseStateChecks/AdminConsoleFor1C.ClusterLicenseStateChecks.csproj'
    )) {
        & dotnet run --project $checkProject -c $Configuration
        if ($LASTEXITCODE -ne 0) { throw "State check $checkProject failed with exit code $LASTEXITCODE." }
    }
}
finally { Pop-Location }
