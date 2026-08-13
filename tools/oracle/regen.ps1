# Regenerates the orangebox oracle fixtures used to verify the C# decoder.
#
# Creates the Python virtualenv if needed, installs orangebox, then dumps every session of
# every log in TestData/ to tests/BetaflightBlackbox.Tests/fixtures/{sample,full}.
#
#   ./tools/oracle/regen.ps1                  regenerate both tiers
#   ./tools/oracle/regen.ps1 -Tier sample     the committed tier only
#   ./tools/oracle/regen.ps1 -File btfl_004   one log

[CmdletBinding()]
param(
    [ValidateSet('sample', 'full', 'both')]
    [string]$Tier = 'both',

    [string]$File,

    [int]$Session
)

$ErrorActionPreference = 'Stop'
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..' '..')
Push-Location $repoRoot

try {
    $python = Join-Path $repoRoot '.venv/Scripts/python.exe'

    if (-not (Test-Path $python)) {
        Write-Host 'Creating .venv...' -ForegroundColor Cyan
        python -m venv .venv
        if ($LASTEXITCODE -ne 0) { throw 'Failed to create the virtualenv. Is Python 3 on PATH?' }
    }

    # orangebox declares a malformed console-script entry point, so its install reports a
    # non-zero exit even though the package itself imports fine. Verify by import instead.
    & $python -c 'import orangebox' 2>$null
    if ($LASTEXITCODE -ne 0) {
        Write-Host 'Installing orangebox...' -ForegroundColor Cyan
        & $python -m pip install --quiet orangebox 2>&1 | Out-Null
        & $python -c 'import orangebox'
        if ($LASTEXITCODE -ne 0) { throw 'orangebox could not be installed into .venv.' }
    }

    $arguments = @((Join-Path $PSScriptRoot 'dump_oracle.py'), '--tier', $Tier)
    if ($File) { $arguments += @('--file', $File) }
    if ($Session) { $arguments += @('--session', $Session) }

    Write-Host "Dumping oracle fixtures (tier: $Tier)..." -ForegroundColor Cyan
    & $python @arguments
    if ($LASTEXITCODE -ne 0) { throw 'Oracle dump failed.' }

    Write-Host 'Done.' -ForegroundColor Green
}
finally {
    Pop-Location
}
