# Stage the client's non-asset runtime content into a packaged client folder.
#
# Three payloads:
#   1. PCG raw files  <repo>/HundunWorld/Content/PCG/{Graphs,Scenes,Specs}
#      Flax packages only cooked assets, so these plain JSON/text files are not
#      in the build. Without them the client rejects region layer documents and
#      the world looks untouched.
#   2. Client data tables  <repo>/HundunWorld/Data/{Items,Npcs,Monsters,PlanetMap}
#      The client reads them from <GameDir>/Data via Globals.ProjectFolder.
#      Without Data/Items/client_items.json the item catalog overlay is empty:
#      equipment names/stats/icons and equipment model paths are all incomplete.
#   3. DEM base      <repo>/Data/GEBCO_2026/derived
#      Without it the near-field driver falls back to an analytic ramp, so the
#      same PCG terrain edit renders at different heights on different clients.
#
# Every required input is checked. A missing folder, a missing manifest.json,
# a missing client_items.json or an empty content folder is a hard error
# (exit 2), never a silent skip. After copying, the destination is checked
# file by file (name + size); a mismatch exits 1.
#
# Usage:
#   powershell -File scripts/stage-client-content.ps1 -GameDir "D:\Games\HundunWorld" -DryRun
#   powershell -File scripts/stage-client-content.ps1 -GameDir "D:\Games\HundunWorld"
#   powershell -File scripts/stage-client-content.ps1 -GameDir "D:\Games\HundunWorld" -VerifyOnly
#   powershell -File scripts/stage-client-content.ps1 -GameDir "D:\Games\HundunWorld" -SkipDem
#
# Exit codes: 0 = ok, 1 = verification failed, 2 = missing input or bad usage.

param(
    [string]$GameDir = '',
    [string]$PcgSource = '',
    [string]$DemSource = '',
    [switch]$SkipDem,
    [switch]$VerifyOnly,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)

$script:Missing = New-Object System.Collections.ArrayList

function Step([string]$m) { Write-Host "`n==> $m" -ForegroundColor Cyan }
function Ok([string]$m)   { Write-Host "    [OK] $m" -ForegroundColor Green }
function Bad([string]$m)  { Write-Host "    [FAIL] $m" -ForegroundColor Red }
function Info([string]$m) { Write-Host "    $m" -ForegroundColor DarkGray }
function Die([string]$m)  { Bad $m; exit 2 }

function Format-Size([double]$bytes) {
    if ($bytes -ge 1GB) { return ('{0:0.00} GB' -f ($bytes / 1GB)) }
    if ($bytes -ge 1MB) { return ('{0:0.00} MB' -f ($bytes / 1MB)) }
    if ($bytes -ge 1KB) { return ('{0:0.0} KB' -f ($bytes / 1KB)) }
    return ('{0} B' -f [int]$bytes)
}

function Get-Relative([string]$base, [string]$full) {
    return $full.Substring($base.Length).TrimStart([char[]]@('\', '/'))
}

function Test-SameFile([string]$src, [string]$dst) {
    if (-not (Test-Path $dst)) { return $false }
    $s = Get-Item $src
    $d = Get-Item $dst
    return ($d.Length -eq $s.Length) -and ($d.LastWriteTimeUtc -eq $s.LastWriteTimeUtc)
}

function Copy-Tree([string]$from, [string]$to) {
    $files = @(Get-ChildItem -Path $from -Recurse -File)
    $bytes = ($files | Measure-Object -Property Length -Sum).Sum
    Info ("{0} file(s), {1} -> {2}" -f $files.Count, (Format-Size $bytes), $to)

    $copied = 0

    foreach ($f in $files) {
        $dst = Join-Path $to (Get-Relative $from $f.FullName)

        # Same size and timestamp: keep the existing file so a repeat build does
        # not rewrite the whole DEM tree (about 9 GB).
        if (Test-SameFile $f.FullName $dst) { continue }

        $dstDir = Split-Path $dst -Parent
        if (-not (Test-Path $dstDir)) { New-Item -ItemType Directory -Force $dstDir | Out-Null }
        try {
            Copy-Item $f.FullName $dst -Force
            $copied++
        } catch {
            Bad ("cannot copy {0}: {1}" -f $f.FullName, $_.Exception.Message)
            exit 1
        }
    }

    Info ("copied {0}, unchanged {1}" -f $copied, ($files.Count - $copied))
    return $files.Count
}

function Test-Tree([string]$from, [string]$to) {
    $files = @(Get-ChildItem -Path $from -Recurse -File)

    if ($files.Count -eq 0) {
        [void]$script:Missing.Add("$to (source has no files)")
        return
    }

    foreach ($f in $files) {
        $rel = Get-Relative $from $f.FullName
        $dst = Join-Path $to $rel

        if (-not (Test-Path $dst)) {
            [void]$script:Missing.Add("$rel (missing)")
            continue
        }

        $len = (Get-Item $dst).Length
        if ($len -ne $f.Length) {
            [void]$script:Missing.Add(("{0} (size {1} != {2})" -f $rel, $len, $f.Length))
        }
    }
}

# ---------------------------------------------------------------------------
if ([string]::IsNullOrWhiteSpace($GameDir)) {
    $GameDir = Join-Path $root 'HundunWorld/Output/Windows'
}

if (-not (Test-Path $GameDir)) {
    Die ("client folder not found: {0}`n        build the client first, or pass -GameDir <packaged client folder>" -f $GameDir)
}

$GameDir = (Resolve-Path $GameDir).Path

if (-not (Test-Path (Join-Path $GameDir 'Content'))) {
    Die ("not a packaged client folder (no Content subfolder): {0}" -f $GameDir)
}

Step "Client content -> $GameDir"
if ($VerifyOnly) { Info 'mode: verify only' }
elseif ($DryRun) { Info 'mode: dry run (checks inputs, copies nothing)' }

# ---------------------------------------------------------------------------
if ([string]::IsNullOrWhiteSpace($PcgSource)) {
    $PcgSource = Join-Path $root 'HundunWorld/Content/PCG'
}

$pcgFolders = [ordered]@{
    Graphs = '.json'
    Scenes = '.pcgscene'
    Specs  = ''
}

$pcgTargets = @(Join-Path $GameDir 'Data/PCG')
if (Test-Path (Join-Path $GameDir 'Content')) {
    $pcgTargets += (Join-Path $GameDir 'Content/PCG')
}

if (-not (Test-Path $PcgSource)) {
    Die ("PCG content folder not found: {0}`n        the packaged client would reject every region layer document" -f $PcgSource)
}

Step "PCG raw content ($PcgSource)"

foreach ($folder in $pcgFolders.Keys) {
    $src = Join-Path $PcgSource $folder
    $ext = $pcgFolders[$folder]

    if (-not (Test-Path $src)) {
        Die ("missing PCG content folder: {0}`n        the packaged client would render no PCG layers/scatter" -f $src)
    }

    $files = @(Get-ChildItem -Path $src -File)
    if (-not [string]::IsNullOrEmpty($ext)) {
        $files = @($files | Where-Object { $_.Extension -ieq $ext })
    }

    if ($files.Count -eq 0) {
        $what = if ([string]::IsNullOrEmpty($ext)) { 'any file' } else { "*$ext" }
        Die ("PCG folder has no {0}: {1}`n        the packaged client would render no PCG layers/scatter" -f $what, $src)
    }

    Info ("{0}: {1} file(s) ({2})" -f $folder, $files.Count, (Format-Size (($files | Measure-Object -Property Length -Sum).Sum)))

    if ($VerifyOnly -or $DryRun) { continue }

    foreach ($target in $pcgTargets) {
        $dst = Join-Path $target $folder
        New-Item -ItemType Directory -Force $dst | Out-Null

        foreach ($f in $files) {
            $target = Join-Path $dst $f.Name
            if (Test-SameFile $f.FullName $target) { continue }

            try {
                Copy-Item $f.FullName $target -Force
            } catch {
                Bad ("cannot copy {0}: {1}" -f $f.FullName, $_.Exception.Message)
                exit 1
            }
        }
    }
}

# ---------------------------------------------------------------------------
# Client runtime data tables, read by the client from <GameDir>/Data/*.json.
# Items is required: without client_items.json the overlay is empty and every
# item falls back to the hardcoded catalog (missing names/attributes/icons and
# missing equipment model paths). The others are staged when their source exists
# (NpcStanceCatalog / MonsterTextCatalog / MonsterVisualCatalog / PlanetMapRegionService).
$clientDataRoot = Join-Path $root 'HundunWorld/Data'
$clientTables = [ordered]@{
    'Items/client_items.json'      = $true
    'Npcs/client_visuals.json'     = $false
    'Monsters/client_texts.json'   = $false
    'Monsters/client_visuals.json' = $false
    'PlanetMap/regions.json'       = $false
}

Step "客户端运行期内容表 ($clientDataRoot)"

if (-not (Test-Path $clientDataRoot)) {
    Die ("client data folder not found: {0}" -f $clientDataRoot)
}

foreach ($rel in $clientTables.Keys) {
    $required = $clientTables[$rel]
    $relOs = $rel.Replace('/', [System.IO.Path]::DirectorySeparatorChar)
    $src = Join-Path $clientDataRoot $relOs

    if (-not (Test-Path $src)) {
        if ($required) {
            Die ("missing required client table: {0}`n        packaged client would show incomplete item info and no icons (client_items.json)" -f $src)
        }
        Info ("skip (source missing): {0}" -f $rel)
        continue
    }

    $item = Get-Item $src
    Info ("{0} ({1})" -f $rel, (Format-Size $item.Length))

    if ($VerifyOnly -or $DryRun) { continue }

    $dst = Join-Path (Join-Path $GameDir 'Data') $relOs
    $dstDir = Split-Path $dst -Parent
    if (-not (Test-Path $dstDir)) { New-Item -ItemType Directory -Force $dstDir | Out-Null }
    if (Test-SameFile $src $dst) { continue }

    try {
        Copy-Item $src $dst -Force
    } catch {
        Bad ("cannot copy {0}: {1}" -f $src, $_.Exception.Message)
        exit 1
    }
}

# ---------------------------------------------------------------------------
if ($SkipDem) {
    Write-Host "`n==> DEM base: skipped (-SkipDem)" -ForegroundColor Yellow
    Write-Host "    the client will fall back to an analytic ramp; PCG terrain will not match other clients" -ForegroundColor Yellow
} else {
    if ([string]::IsNullOrWhiteSpace($DemSource)) {
        $DemSource = Join-Path $root 'Data/GEBCO_2026/derived'
    }

    Step "DEM base ($DemSource)"

    if (-not (Test-Path $DemSource)) {
        Die ("DEM folder not found: {0}`n        build it with Tools/gebco_build_dem_pyramid.py, or pass -DemSource <folder>" -f $DemSource)
    }

    $DemSource = (Resolve-Path $DemSource).Path
    $manifest = Join-Path $DemSource 'manifest.json'

    if (-not (Test-Path $manifest)) {
        Die ("DEM manifest.json missing: {0}`n        the client resolves the DEM folder by this file; without it terrain falls back to a ramp" -f $manifest)
    }

    $demTargets = @(Join-Path $GameDir 'Data/GEBCO_2026/derived')

    # The packaged client also searches <exe>/Content/..; mirror into Content only
    # when the client ships a plain Content tree (cooked builds keep assets there).
    $demFiles = @(Get-ChildItem -Path $DemSource -Recurse -File)
    Info ("{0} file(s), {1}" -f $demFiles.Count, (Format-Size (($demFiles | Measure-Object -Property Length -Sum).Sum)))

    if (-not $VerifyOnly -and -not $DryRun) {
        foreach ($target in $demTargets) {
            Info ("copying into {0}" -f $target)
            [void](Copy-Tree $DemSource $target)
        }
    }
}

# ---------------------------------------------------------------------------
Step "Verify destination"

if ($DryRun) {
    Ok "dry run: inputs are present and non-empty; nothing was copied or verified"
    Write-Host "`nStaging check finished (dry run)." -ForegroundColor Green
    exit 0
}

$script:Missing.Clear()

foreach ($folder in $pcgFolders.Keys) {
    $src = Join-Path $PcgSource $folder
    $ext = $pcgFolders[$folder]
    $files = @(Get-ChildItem -Path $src -File)
    if (-not [string]::IsNullOrEmpty($ext)) {
        $files = @($files | Where-Object { $_.Extension -ieq $ext })
    }

    $staged = 0
    foreach ($target in $pcgTargets) {
        $dst = Join-Path $target $folder
        if (-not (Test-Path $dst)) {
            [void]$script:Missing.Add("$dst (folder missing)")
            continue
        }
        foreach ($f in $files) {
            $copy = Join-Path $dst $f.Name
            if (-not (Test-Path $copy)) {
                [void]$script:Missing.Add(("{0}/{1} (missing)" -f $folder, $f.Name))
            } elseif ((Get-Item $copy).Length -ne $f.Length) {
                [void]$script:Missing.Add(("{0}/{1} (size differs)" -f $folder, $f.Name))
            } else {
                $staged++
            }
        }
    }
    Ok ("{0}: {1} file(s) verified" -f $folder, $staged)
}

foreach ($rel in $clientTables.Keys) {
    $required = $clientTables[$rel]
    $relOs = $rel.Replace('/', [System.IO.Path]::DirectorySeparatorChar)
    $src = Join-Path $clientDataRoot $relOs
    if (-not (Test-Path $src)) {
        if ($required) { [void]$script:Missing.Add("$rel (source missing)") }
        continue
    }
    $dst = Join-Path (Join-Path $GameDir 'Data') $relOs
    if (-not (Test-Path $dst)) {
        [void]$script:Missing.Add("$rel (missing in package)")
        continue
    }
    if ((Get-Item $dst).Length -ne (Get-Item $src).Length) {
        [void]$script:Missing.Add("$rel (size differs)")
        continue
    }
    Ok ("{0}: verified" -f $rel)
}

if (-not $SkipDem) {
    $demTargets = @(Join-Path $GameDir 'Data/GEBCO_2026/derived')
    foreach ($target in $demTargets) {
        if (-not (Test-Path (Join-Path $target 'manifest.json'))) {
            [void]$script:Missing.Add("$target/manifest.json (missing)")
        }
        Test-Tree $DemSource $target
        if (Test-Path (Join-Path $target 'manifest.json')) {
            Ok ("DEM: manifest.json + files verified in {0}" -f $target)
        }
    }
}

if ($script:Missing.Count -gt 0) {
    Write-Host ""
    Bad ("destination is incomplete ({0} problem(s)):" -f $script:Missing.Count)
    foreach ($m in ($script:Missing | Select-Object -First 20)) { Write-Host "      $m" -ForegroundColor Red }
    if ($script:Missing.Count -gt 20) { Write-Host ("      ... and {0} more" -f ($script:Missing.Count - 20)) -ForegroundColor Red }
    exit 1
}

Write-Host ""
Write-Host "Client content staging finished." -ForegroundColor Green
if (-not $SkipDem) {
    Write-Host "  expect client log: dem_loaded levels=... (not height_field_error / analytic_ramp)" -ForegroundColor Cyan
}
Write-Host "  expect client log: [PCG] content roots ... with graph count > 0" -ForegroundColor Cyan
exit 0
