# Copy the PCG raw files (Graphs / Scenes / Specs) into a packaged client folder.
#
# Kept for old call sites. All checks and the copy live in
# scripts/stage-client-content.ps1, which also stages the DEM base.
# This wrapper stages the PCG files only (-SkipDem).
#
# Why this step exists: PCG graphs and scene documents are plain JSON/text files
# under Content/PCG, and Flax packages only cooked assets. Without them the
# client rejects region layer documents, so the world looks untouched while
# other clients show the PCG content.
#
# Usage:
#   powershell -File scripts/copy-pcg-content.ps1 -GameDir "D:\Games\HundunWorld" -DryRun
#   powershell -File scripts/copy-pcg-content.ps1 -GameDir "D:\Games\HundunWorld"
#   powershell -File scripts/copy-pcg-content.ps1 -GameDir "D:\Games\HundunWorld" -VerifyOnly
#
# Exit codes: 0 = ok, 1 = verification failed, 2 = missing input or bad usage.

param(
    [Parameter(Mandatory = $true)][string]$GameDir,
    [string]$Source = '',
    [switch]$VerifyOnly,
    [switch]$DryRun
)

$stage = Join-Path (Split-Path -Parent $MyInvocation.MyCommand.Path) 'stage-client-content.ps1'

if (-not (Test-Path $stage)) {
    Write-Host "    [FAIL] missing $stage" -ForegroundColor Red
    exit 2
}

& $stage -GameDir $GameDir -PcgSource $Source -SkipDem -VerifyOnly:$VerifyOnly -DryRun:$DryRun
exit $LASTEXITCODE
