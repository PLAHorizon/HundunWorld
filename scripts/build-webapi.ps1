#requires -Version 5.1
<#
  先停掉正在运行的 Horizon.WebApi，再构建 Horizon.WebApi.csproj。

  为什么需要它：WebApi 还在跑的时候，bin\<配置>\net10.0 下的 Horizon.Entities.dll 等文件
  被进程锁住，dotnet build 会报 MSB3027（"文件被 Horizon.WebApi (PID) 锁定"）。
  本脚本固定按「停 → 等文件锁释放 → 编译」的顺序执行。

  用法：
    powershell -ExecutionPolicy Bypass -File scripts\build-webapi.ps1
    powershell -ExecutionPolicy Bypass -File scripts\build-webapi.ps1 -Configuration Release
    powershell -ExecutionPolicy Bypass -File scripts\build-webapi.ps1 -NoRestore
    powershell -ExecutionPolicy Bypass -File scripts\build-webapi.ps1 -DryRun        # 只打印，不执行

  说明：
  * 只停本仓库路径下的 Horizon.WebApi 进程；别的 checkout 里的同名进程不会被杀。
  * 若 WebApi 是管理员身份启动的，普通权限终端杀不掉（拒绝访问）：
    关掉启动它的那个终端/VS 调试会话，或用管理员终端重跑本脚本。
  * 退出码：0 成功；1 编译失败；3 进程停不掉 / 文件锁未释放；4 找不到工程。
#>
param(
    [string]$RepoRoot = '',
    [string]$Configuration = 'Debug',
    [switch]$NoRestore,
    [switch]$DryRun
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

if ([string]::IsNullOrWhiteSpace($RepoRoot)) { $RepoRoot = Split-Path -Parent $PSScriptRoot }
$RepoRoot = [System.IO.Path]::GetFullPath($RepoRoot)

$project    = Join-Path $RepoRoot 'Horizon.WebApi\Horizon.WebApi.csproj'
$outputDir  = Join-Path $RepoRoot ("Horizon.WebApi\bin\{0}\net10.0" -f $Configuration)
$probeFiles = @('Horizon.Entities.dll', 'Horizon.WebApi.dll', 'Horizon.WebApi.exe') |
    ForEach-Object { Join-Path $outputDir $_ }

if (-not (Test-Path -LiteralPath $project)) {
    Write-Host ("找不到工程：{0}" -f $project) -ForegroundColor Red
    exit 4
}

function Get-WebApiProcesses {
    $list = New-Object System.Collections.Generic.List[object]

    # 1) 直接运行的 exe（bin\<配置>\net10.0\Horizon.WebApi.exe）
    foreach ($p in (Get-Process -Name 'Horizon.WebApi' -ErrorAction SilentlyContinue)) {
        $path = $null
        try { $path = $p.Path } catch { $path = $null }

        # 只杀本仓库路径下的实例：同一个机器上可能有另一个 checkout 在跑。
        if (-not [string]::IsNullOrWhiteSpace($path) -and
            -not $path.StartsWith($RepoRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
            Write-Host ("  skip PID {0} - 不在本仓库路径下：{1}" -f $p.Id, $path) -ForegroundColor DarkYellow
            continue
        }

        $list.Add([pscustomobject]@{ Id = $p.Id; Desc = ("Horizon.WebApi(PID {0})" -f $p.Id) })
    }

    # 2) 用 dotnet 跑 dll 的形态（dotnet Horizon.WebApi.dll / dotnet run）。
    try {
        $hosts = Get-CimInstance Win32_Process -Filter "Name='dotnet.exe'" -ErrorAction SilentlyContinue |
            Where-Object {
                $_.CommandLine -and
                $_.CommandLine.IndexOf($RepoRoot, [System.StringComparison]::OrdinalIgnoreCase) -ge 0 -and
                $_.CommandLine -match 'Horizon\.WebApi'
            }
        foreach ($h in $hosts) {
            $list.Add([pscustomobject]@{ Id = [int]$h.ProcessId; Desc = ("dotnet(PID {0})" -f $h.ProcessId) })
        }
    } catch {
        Write-Host ("  (WMI 查询失败，跳过 dotnet 宿主检查：{0})" -f $_.Exception.Message) -ForegroundColor DarkYellow
    }

    return $list.ToArray()
}

function Stop-WebApiProcesses {
    $targets = @(Get-WebApiProcesses)
    if ($targets.Count -eq 0) {
        Write-Host '  没有发现运行中的 Horizon.WebApi。'
        return $true
    }

    $allStopped = $true
    foreach ($t in $targets) {
        if ($DryRun) {
            Write-Host ("  would stop {0}" -f $t.Desc)
            continue
        }
        try {
            $proc = Get-Process -Id $t.Id -ErrorAction Stop
            $proc.Kill()
            if (-not $proc.WaitForExit(10000)) { throw '10 秒内没有退出' }
            Write-Host ("  已停止 {0}" -f $t.Desc) -ForegroundColor Yellow
        } catch {
            $allStopped = $false
            Write-Host ("  停止 {0} 失败：{1}" -f $t.Desc, $_.Exception.Message) -ForegroundColor Red
        }
    }
    return $allStopped
}

function Test-FileWritable([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return $true }
    try {
        $fs = [System.IO.File]::Open($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
        $fs.Close()
        return $true
    } catch {
        return $false
    }
}

function Wait-LockReleased([string[]]$Paths, [int]$TimeoutSeconds = 15) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ($true) {
        $locked = @($Paths | Where-Object { -not (Test-FileWritable $_) })
        if ($locked.Count -eq 0) { return $true }
        if ((Get-Date) -ge $deadline) { return $false }
        Start-Sleep -Milliseconds 300
    }
}

Write-Host ''
Write-Host '== Horizon.WebApi 停服务 + 构建 ==' -ForegroundColor Cyan
Write-Host ("repo         : {0}" -f $RepoRoot)
Write-Host ("configuration: {0}" -f $Configuration)
if ($DryRun) { Write-Host '模式         : DryRun（只打印，不执行）' -ForegroundColor Yellow }

# ------------------------------------------------------------------ 1. 停服务 ----
Write-Host ''
Write-Host '1) 停止 Horizon.WebApi'
$stopped = Stop-WebApiProcesses

if (-not $stopped) {
    Write-Host ''
    Write-Host '有进程没能停掉。最常见原因是它以管理员身份运行（当前终端权限不够）：' -ForegroundColor Yellow
    Write-Host '  1) 关掉启动它的那个（管理员）终端 / VS 调试会话；或' -ForegroundColor Yellow
    Write-Host '  2) 用“以管理员身份运行”的终端重跑本脚本。' -ForegroundColor Yellow
    exit 3
}

if (-not $DryRun) {
    Write-Host ''
    Write-Host '   等待文件锁释放...'
    if (-not (Wait-LockReleased $probeFiles 15)) {
        $still = @($probeFiles | Where-Object { -not (Test-FileWritable $_) })
        Write-Host ("   以下文件仍被占用：{0}" -f ($still -join '、')) -ForegroundColor Red
        Write-Host '   占用者可能不是 Horizon.WebApi（如测试宿主 / VS 设计器 / 另一个服务），结束它后重跑本脚本。' -ForegroundColor Yellow
        exit 3
    }
}

# ------------------------------------------------------------------ 2. 构建 ----
Write-Host ''
Write-Host ("2) 构建 Horizon.WebApi（{0}）" -f $Configuration)

# -v:q：只留错误与汇总，不把几千条 XML 注释警告(CS1591)刷满控制台；需要细节时看日志或加 -v:m。
$buildArgs = @('build', $project, '-c', $Configuration, '--nologo', '-v:q')
if ($NoRestore) { $buildArgs += '--no-restore' }

if ($DryRun) {
    Write-Host ("  dotnet {0}" -f ($buildArgs -join ' '))
    exit 0
}

$logDir = Join-Path $env:TEMP 'hundun-build'
New-Item -ItemType Directory -Force -Path $logDir | Out-Null
$log = Join-Path $logDir ("build-webapi-{0}.log" -f (Get-Date -Format 'yyyyMMdd-HHmmss'))

$writer = New-Object System.IO.StreamWriter($log, $false, (New-Object System.Text.UTF8Encoding($false)))
try {
    & dotnet @buildArgs | ForEach-Object {
        $line = "$_"
        Write-Host $line
        $writer.WriteLine($line)
    }
    $code = $LASTEXITCODE
} finally {
    $writer.Close()
}

if ($code -eq 0) {
    $dll = Join-Path $outputDir 'Horizon.WebApi.dll'
    if (Test-Path -LiteralPath $dll) {
        Write-Host ''
        Write-Host ("OK：{0}（{1}）" -f $dll, (Get-Item -LiteralPath $dll).LastWriteTime.ToString('MM-dd HH:mm:ss')) -ForegroundColor Green
    } else {
        Write-Host ''
        Write-Host 'OK（未找到产物路径，检查 bin 目录）' -ForegroundColor Green
    }
    exit 0
}

$locked = @($probeFiles | Where-Object { -not (Test-FileWritable $_) })
if ($locked.Count -gt 0) {
    Write-Host ''
    Write-Host '构建失败且输出文件仍被占用——是文件锁问题，不是编译错误。' -ForegroundColor Red
    Write-Host '结束占用进程后重跑本脚本。' -ForegroundColor Yellow
    exit 3
}

Write-Host ''
Write-Host ("构建失败（非占用原因），完整日志：{0}" -f $log) -ForegroundColor Red
exit 1
