# Full verification: regenerate the oracle fixtures from orangebox, then check the C# decoder
# against them frame-by-frame and field-by-field, including the exhaustive tier.
#
# This is the check to run after touching anything in src/BetaflightBlackbox/Decoding.
#
#   ./tools/oracle/verify.ps1             regenerate, then run every test
#   ./tools/oracle/verify.ps1 -SkipRegen  reuse existing fixtures

[CmdletBinding()]
param(
    [switch]$SkipRegen
)

$ErrorActionPreference = 'Stop'
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..' '..')
Push-Location $repoRoot

try {
    if (-not $SkipRegen) {
        & (Join-Path $PSScriptRoot 'regen.ps1') -Tier both
        if ($LASTEXITCODE -ne 0) { throw 'Fixture regeneration failed.' }
    }

    Write-Host 'Running decoder tests (including the exhaustive oracle tier)...' -ForegroundColor Cyan
    dotnet test (Join-Path $repoRoot 'tests/BetaflightBlackbox.Tests/BetaflightBlackbox.Tests.csproj') `
        --configuration Release
    if ($LASTEXITCODE -ne 0) { throw 'Decoder tests failed.' }

    Write-Host 'Decoder output matches orangebox exactly.' -ForegroundColor Green
}
finally {
    Pop-Location
}
