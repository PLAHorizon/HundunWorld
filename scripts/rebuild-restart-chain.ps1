#requires -Version 5.1
<#
  PCG 协议变更后的"整链重建 + 重启"脚本（Silo → Gateway → DsHost）。

  为什么需要它：共享契约（PcgSceneUpdateMessage 新增签名字段）与 Grain 接口一旦改动，
  正在跑的三台服务仍是旧程序集；不重启就会出现"网关说发了、客户端验签永远失败"这类
  混合版本故障。而服务在跑的时候，bin 里的 DLL 被占用，dotnet build 只会报 MSB3027/MSB3021。

  脚本顺序刻意是：先停 → 再编 → 最后起。每一步都可单独跳过：
    -SkipStop     只编译+启动（服务已在跑时编译会因文件锁失败）
    -NoBuild      只重启（例如刚手动编过）
    -NoRestart    只停+编（不启动，便于先看编译结果）
    -DryRun       只打印"会停谁、会编什么、会起谁"，什么都不做

  用法：
    powershell -ExecutionPolicy Bypass -File scripts\rebuild-restart-chain.ps1 -DryRun
    powershell -ExecutionPolicy Bypass -File scripts\rebuild-restart-chain.ps1
    powershell -ExecutionPolicy Bypass -File scripts\rebuild-restart-chain.ps1 -BuildClient
    powershell -ExecutionPolicy Bypass -File scripts\rebuild-restart-chain.ps1 -SyncFlaxTools   # 需管理员

  说明：
  * 只停**本仓库路径下**的 Silo/Gateway/DsHost 进程；别处的同名进程不会被杀。
  * 客户端（Game.csproj）默认不编：它不随服务重启，且 Flax 编辑器开着时才会真正热载新程序集。
    需要时加 -BuildClient；之后仍在编辑器里"重新编译脚本"一次最稳。
  * -SyncFlaxTools 调用 scripts\copy-shared-dlls-to-flax-tools.ps1（写 Program Files，要管理员）。
#>
param(
    [string]$RepoRoot = '',
    [string]$Configuration = 'Debug',
    [string]$LogDirectory = '',
    [switch]$DryRun,
    [switch]$SkipStop,
    [switch]$NoBuild,
    [switch]$NoRestart,
    [switch]$BuildClient,
    [switch]$SyncFlaxTools,
    [int]$SiloPort = 11111,
    [int]$GatewayTcpPort = 7789,
    [int]$DsUplinkPort = 19871,
    [int]$DsListenPort = 19880,
    [string]$PcgSigningKeyFile = '',
    [switch]$EnableScriptedSpawn,
    [long[]]$BootstrapAdminIds = @()
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($RepoRoot)) { $RepoRoot = Split-Path -Parent $PSScriptRoot }
if ([string]::IsNullOrWhiteSpace($LogDirectory)) { $LogDirectory = Join-Path $env:TEMP 'hundun-chain-restart' }

$siloExe    = Join-Path $RepoRoot ("Horizon.Orleans.Silo\bin\{0}\net10.0\Horizon.Orleans.Silo.exe" -f $Configuration)
$gatewayExe = Join-Path $RepoRoot ("Horizon.Game.Gateway\bin\{0}\net10.0\Horizon.Game.Gateway.exe" -f $Configuration)
$dsHostExe  = Join-Path $RepoRoot ("Horizon.DsHost\bin\{0}\net10.0\Horizon.DsHost.exe" -f $Configuration)
$monsterCliExe = Join-Path $RepoRoot ("Horizon.MonsterCli\bin\{0}\net10.0\Horizon.MonsterCli.exe" -f $Configuration)

# 怪物内容快照：不导出就只剩代码目录兜底，编辑器/种子脚本配的掉落与刷怪点全都不会生效。
# 铸器材料（710001–710037）挂在怪物 4/6 的 MonsterLootBinding 上，必须走这份快照才掉得出来。
$monsterContentPath = Join-Path $RepoRoot 'Data\Monsters\monster_content.json'

# 编译顺序：契约 → 接口 → 核心 → Grain → 三台宿主。
# 显式列出来是为了失败时能一眼看出是"契约没编过"还是"宿主没编过"，
# 而不是让某个宿主的项目引用把错误埋在几百行 warning 里。
$buildProjects = @(
    'Horizon.Game.Message\Horizon.Game.Message.csproj',
    'Horizon.Orleans.Interface\Horizon.Orleans.Interface.csproj',
    'Horizon.Game.Core\Horizon.Game.Core.csproj',
    'Horizon.Orleans.Grains\Horizon.Orleans.Grains.csproj',
    'Horizon.Orleans.Silo\Horizon.Orleans.Silo.csproj',
    'Horizon.Game.Gateway\Horizon.Game.Gateway.csproj',
    'Horizon.DsHost\Horizon.DsHost.csproj'
)

$chainNames = @('Horizon.Orleans.Silo.exe', 'Horizon.Game.Gateway.exe', 'Horizon.DsHost.exe')

function Test-PortOwner([int]$Port) {
    try {
        $conn = Get-NetTCPConnection -State Listen -LocalPort $Port -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($null -eq $conn) { return $null }
        return $conn.OwningProcess
    } catch { return $null }
}

function Wait-PortFree([int]$Port, [int]$TimeoutSeconds = 15) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        if ($null -eq (Test-PortOwner $Port)) { return $true }
        Start-Sleep -Milliseconds 500
    }
    return ($null -eq (Test-PortOwner $Port))
}

function Wait-PortListen([int]$Port, [int]$TimeoutSeconds = 40) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        if ($null -ne (Test-PortOwner $Port)) { return $true }
        Start-Sleep -Milliseconds 500
    }
    return $false
}

function Stop-ChainProcesses {
    $stopped = New-Object System.Collections.Generic.List[string]

    # 1) 直接运行的三个宿主 exe。
    foreach ($name in $chainNames) {
        foreach ($proc in (Get-Process -Name ([System.IO.Path]::GetFileNameWithoutExtension($name)) -ErrorAction SilentlyContinue)) {
            $path = $null
            try { $path = $proc.Path } catch { $path = $null }

            # 只杀本仓库路径下的实例：同一个机器上可能有另一个 checkout 在跑。
            if (-not [string]::IsNullOrWhiteSpace($path) -and
                -not $path.StartsWith($RepoRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
                Write-Host ("  skip {0} (PID {1}) - 不在本仓库路径下：{2}" -f $name, $proc.Id, $path) -ForegroundColor DarkYellow
                continue
            }

            if ($DryRun) {
                Write-Host ("  would stop {0} (PID {1})" -f $name, $proc.Id)
                continue
            }

            try {
                $proc.Kill()
                $proc.WaitForExit(10000) | Out-Null
                $stopped.Add(("{0}(PID {1})" -f $name, $proc.Id))
            } catch {
                Write-Host ("  stop {0} (PID {1}) 失败：{2}" -f $name, $proc.Id, $_.Exception.Message) -ForegroundColor Red
            }
        }
    }

    # 2) 用 dotnet 跑 dll 的形态（部分开发机这样起）。
    try {
        $dotnetHosts = Get-CimInstance Win32_Process -Filter "Name='dotnet.exe'" -ErrorAction SilentlyContinue |
            Where-Object { $_.CommandLine -and $_.CommandLine.IndexOf($RepoRoot, [System.StringComparison]::OrdinalIgnoreCase) -ge 0 -and
                           ($_.CommandLine -match 'Horizon\.Orleans\.Silo|Horizon\.Game\.Gateway|Horizon\.DsHost') }

        foreach ($hostProc in $dotnetHosts) {
            if ($DryRun) {
                Write-Host ("  would stop dotnet host PID {0}: {1}" -f $hostProc.ProcessId, $hostProc.CommandLine)
                continue
            }

            try {
                Stop-Process -Id $hostProc.ProcessId -Force -ErrorAction Stop
                $stopped.Add(("dotnet(PID {0})" -f $hostProc.ProcessId))
            } catch {
                Write-Host ("  stop dotnet host PID {0} 失败：{1}" -f $hostProc.ProcessId, $_.Exception.Message) -ForegroundColor Red
            }
        }
    } catch {
        # CIM 不可用时跳过这一段，不影响主流程。
        Write-Host ("  (WMI 查询失败，跳过 dotnet 宿主检查：{0})" -f $_.Exception.Message) -ForegroundColor DarkYellow
    }

    if (-not $DryRun) {
        if ($stopped.Count -eq 0) { Write-Host '  没有发现需要停止的链上进程。' }
        else { Write-Host ("  已停止：{0}" -f ($stopped -join '、')) -ForegroundColor Yellow }
    }
}

function Invoke-Build([string]$RelativeProject) {
    $project = Join-Path $RepoRoot $RelativeProject
    $name = [System.IO.Path]::GetFileNameWithoutExtension($RelativeProject)
    $log = Join-Path $LogDirectory ("build-{0}.log" -f $name)

    if (-not (Test-Path -LiteralPath $project)) { throw "找不到工程：$project" }

    Write-Host ("  building {0}" -f $name)
    if ($DryRun) { return }

    $buildArgs = @('build', $project, '-c', $Configuration, '-v:q', '--nologo')
    # 统一重定向到日志：失败时只回读末尾，不把几百行 warning 糊到控制台。
    & dotnet @buildArgs *> $log
    if ($LASTEXITCODE -ne 0) {
        Write-Host ("  构建失败：{0}（日志 {1}）" -f $name, $log) -ForegroundColor Red

        $head = Get-Content -LiteralPath $log -ErrorAction SilentlyContinue | Select-String -Pattern 'MSB3027|MSB3021'
        if ($head) {
            Write-Host '  看起来是文件被占用（MSB3027/MSB3021）：常见原因是 Flax 编辑器/VS 还开着，' -ForegroundColor Yellow
            Write-Host '  它们加载了本仓库的 DLL。关掉编辑器后重跑本脚本即可（服务进程本脚本已经停掉了）。' -ForegroundColor Yellow
        }

        $tail = Get-Content -LiteralPath $log -ErrorAction SilentlyContinue | Select-Object -Last 40
        if ($tail) { $tail | ForEach-Object { Write-Host ("    " + $_) } }
        throw "构建失败：$name"
    }
}

function Start-ChainProcess([string]$FilePath, [string]$Name, [string[]]$Arguments, [int]$Port) {
    if (-not (Test-Path -LiteralPath $FilePath)) {
        throw ("{0} 没有构建产物：{1}" -f $Name, $FilePath)
    }

    $log = Join-Path $LogDirectory ("{0}.log" -f $Name)
    $err = $log + '.err'

    Write-Host ("  starting {0} -> {1}" -f $Name, $log)
    if ($DryRun) { return }

    $startArgs = @{
        FilePath               = $FilePath
        WorkingDirectory       = Split-Path -Parent $FilePath
        RedirectStandardOutput = $log
        RedirectStandardError  = $err
        PassThru               = $true
        WindowStyle            = 'Hidden'
    }
    if ($Arguments -and $Arguments.Count -gt 0) { $startArgs.ArgumentList = $Arguments }

    $proc = Start-Process @startArgs

    if (-not (Wait-PortListen $Port 90)) {
        if ($proc.HasExited) {
            throw ("{0} 启动后立即退出（exit={1}）；见 {2}" -f $Name, $proc.ExitCode, $log)
        }
        throw ("{0} 90 秒内没有监听端口 {1}；见 {2}" -f $Name, $Port, $log)
    }

    Write-Host ("  {0} 已就绪：PID {1}，端口 {2}" -f $Name, $proc.Id, $Port) -ForegroundColor Green
}

# ------------------------------------------------------------------ 0. 计划 ----
Write-Host ''
Write-Host '== 整链重建 / 重启 ==' -ForegroundColor Cyan
Write-Host ("repo        : {0}" -f $RepoRoot)
Write-Host ("configuration: {0}" -f $Configuration)
Write-Host ("logs        : {0}" -f $LogDirectory)
if ($DryRun) { Write-Host '模式        : DryRun（只打印，不执行）' -ForegroundColor Yellow }

Write-Host ''
Write-Host '1) 停止链上进程（DsHost → Gateway → Silo）'
if ($SkipStop) { Write-Host '  -SkipStop：跳过' } else { Stop-ChainProcesses }

if (-not $SkipStop -and -not $DryRun) {
    # DsHost 的存活判据是它的**监听**端口（--listen-port）；
    # 19871 是网关的 uplink 端口（DS 连过去的那一头），拿它判 DS 会一直误报。
    foreach ($pair in @(@{ P = $SiloPort; N = 'Silo' }, @{ P = $GatewayTcpPort; N = 'Gateway' }, @{ P = $DsListenPort; N = 'DsHost' })) {
        if (-not (Wait-PortFree $pair.P 20)) {
            $owner = Test-PortOwner $pair.P
            throw ("{0} 端口 {1} 仍被 PID {2} 占用；先手工结束它再重试。" -f $pair.N, $pair.P, $owner)
        }
    }
}

Write-Host ''
Write-Host '2) 编译'
if ($NoBuild) {
    Write-Host '  -NoBuild：跳过'
} else {
    New-Item -ItemType Directory -Force -Path $LogDirectory | Out-Null

    foreach ($project in $buildProjects) { Invoke-Build $project }

    if ($BuildClient) {
        Write-Host '  building 客户端 Game.csproj（Editor.Windows.Development）'
        if (-not $DryRun) {
            $clientLog = Join-Path $LogDirectory 'build-Game.log'
            & dotnet build (Join-Path $RepoRoot 'HundunWorld\Source\Game.csproj') `
                -c Editor.Windows.Development -p:Platform=x64 -m:1 -v:q --nologo *> $clientLog
            if ($LASTEXITCODE -ne 0) {
                Write-Host ("  客户端构建失败（日志 {0}）。若只是 Flax.Build 的 mutex/MSB3073，C# 往往已经编过，" -f $clientLog) -ForegroundColor Yellow
                Write-Host '  在编辑器里"重新编译脚本"即可；否则先关掉 Flax 编辑器再重跑。' -ForegroundColor Yellow
                Get-Content -LiteralPath $clientLog -ErrorAction SilentlyContinue | Select-Object -Last 30 |
                    ForEach-Object { Write-Host ("    " + $_) }
            }
        }
    }
}

# ------------------------------------------------------------------ 3. 启动 ----
Write-Host ''
Write-Host '3) 启动（Silo → Gateway → DsHost）'
if ($NoRestart) {
    Write-Host '  -NoRestart：跳过启动。'
    exit 0
}

# PCG 场景签名：Silo 读 PcgScene:SigningKeyFile（配置键环境变量写法是 PcgScene__SigningKeyFile），
# 同时设 HUNDUN_PCG_SIGNING_KEY_FILE —— Grain 的显式来源里两个都认，选一个生效即可。
$profileDir = $env:USERPROFILE
if ([string]::IsNullOrWhiteSpace($profileDir)) {
    $profileDir = [Environment]::GetFolderPath('UserProfile')
}

if ([string]::IsNullOrWhiteSpace($PcgSigningKeyFile)) {
    $PcgSigningKeyFile = Join-Path $profileDir '.hundun\pcg-scene-signing-key.pem'
}

if (Test-Path -LiteralPath $PcgSigningKeyFile) {
    [Environment]::SetEnvironmentVariable('PcgScene__SigningKeyFile', $PcgSigningKeyFile, 'Process')
    [Environment]::SetEnvironmentVariable('HUNDUN_PCG_SIGNING_KEY_FILE', $PcgSigningKeyFile, 'Process')
    Write-Host ("  PCG 签名私钥：{0}" -f $PcgSigningKeyFile)
} else {
    Write-Host ("  警告：找不到 PCG 签名私钥 {0}，本次提交会被 fail-closed 拒绝（服务仍可启动）。" -f $PcgSigningKeyFile) -ForegroundColor Yellow
}

# 脚本化世界（GM 指令 / PCG 区域编辑）：默认关闭（与发布态一致）。
# 本地要在游戏里 /grant 后编辑世界时加 -EnableScriptedSpawn；密钥优先取环境变量，
# 否则复用/生成 %USERPROFILE%\.hundun\scripted-spawn.key（不进仓库，重启后不必换密钥）。
if ($EnableScriptedSpawn) {
    $spawnKey = $env:ScriptedSpawn__SigningKeyBase64

    if ([string]::IsNullOrWhiteSpace($spawnKey)) {
        $keyPath = Join-Path $profileDir '.hundun\scripted-spawn.key'
        $keyDir = Split-Path -Parent $keyPath

        if (Test-Path -LiteralPath $keyPath) {
            $spawnKey = (Get-Content -LiteralPath $keyPath -Raw).Trim()
        } else {
            $keyBytes = New-Object byte[] 32
            $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
            $rng.GetBytes($keyBytes)
            $spawnKey = [Convert]::ToBase64String($keyBytes)
            New-Item -ItemType Directory -Force -Path $keyDir | Out-Null
            Set-Content -LiteralPath $keyPath -Value $spawnKey -Encoding ASCII -NoNewline
            Write-Host ("  已生成脚本化世界密钥：{0}" -f $keyPath)
        }
    }

    [Environment]::SetEnvironmentVariable('ScriptedSpawn__Enabled', '1', 'Process')
    [Environment]::SetEnvironmentVariable('ScriptedSpawn__SigningKeyBase64', $spawnKey, 'Process')

    for ($i = 0; $i -lt $BootstrapAdminIds.Count; $i++) {
        [Environment]::SetEnvironmentVariable(
            ("ScriptedSpawn__BootstrapAdminIds__{0}" -f $i), [string]$BootstrapAdminIds[$i], 'Process')
    }

    Write-Host ("  脚本化世界：已启用（引导管理员 {0}）" -f
        $(if ($BootstrapAdminIds.Count -gt 0) { $BootstrapAdminIds -join ',' } else { '无' }))
} else {
    Write-Host '  脚本化世界：关闭（要编辑世界请加 -EnableScriptedSpawn -BootstrapAdminIds <角色ID>）' -ForegroundColor Yellow
}

New-Item -ItemType Directory -Force -Path $LogDirectory | Out-Null

# 先导出怪物内容快照（掉落绑定/刷怪点/路线都在这份包里）。
# 导出失败不阻断启动：DsHost 会退回代码目录（但没有怪物掉落）。
$monsterContentArg = @()
if (Test-Path -LiteralPath $monsterCliExe) {
    if ($DryRun) {
        Write-Host ("  would export monster content -> {0}" -f $monsterContentPath)
    } else {
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $monsterContentPath) | Out-Null
        & $monsterCliExe export-content --out $monsterContentPath | Out-Host
        if ($LASTEXITCODE -eq 0 -and (Test-Path -LiteralPath $monsterContentPath)) {
            $monsterContentArg = @(("--monster-content={0}" -f $monsterContentPath))
        } else {
            Write-Host '  怪物内容导出失败，DsHost 将退回代码目录（怪物不会掉落）' -ForegroundColor Yellow
        }
    }
} else {
    Write-Host ("  未找到 MonsterCli（{0}），跳过怪物内容导出" -f $monsterCliExe) -ForegroundColor Yellow
}

Start-ChainProcess -FilePath $siloExe -Name 'Horizon.Orleans.Silo' -Arguments @() -Port $SiloPort
Start-Sleep -Seconds 3
Start-ChainProcess -FilePath $gatewayExe -Name 'Horizon.Game.Gateway' -Arguments @() -Port $GatewayTcpPort
Start-Sleep -Seconds 2
Start-ChainProcess -FilePath $dsHostExe -Name 'Horizon.DsHost' -Port $DsListenPort -Arguments (@(
    '--ds-id=ds-local',
    '--shard-ids=0',
    ("--listen-port={0}" -f $DsListenPort),
    '--advertise-host=127.0.0.1',
    '--gateway-host=127.0.0.1',
    ("--gateway-port={0}" -f $DsUplinkPort),
    '--tick-rate=60'
) + $monsterContentArg)

# ------------------------------------------------------------------ 4. 自检 ----
Write-Host ''
Write-Host '4) 启动后自检'
$gatewayLog = Join-Path $LogDirectory 'Horizon.Game.Gateway.log'

if (Test-Path -LiteralPath $gatewayLog) {
    # 扇出订阅是 30s 刷新一次；启动后一般几秒内就能看到这一行。
    $subscribed = Select-String -Path $gatewayLog -Pattern '[PcgFanout]' -SimpleMatch -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if ($null -eq $subscribed) {
        Write-Host '  [PcgFanout] 尚未出现——网关可能还在连集群；30 秒内会重试订阅。' -ForegroundColor Yellow
    } else {
        Write-Host ("  {0}" -f $subscribed.Line.Trim()) -ForegroundColor Green
    }
}

if ($SyncFlaxTools) {
    Write-Host ''
    Write-Host '5) 同步客户端共享程序集到引擎 Tools'
    if ($DryRun) {
        Write-Host '  would run scripts\copy-shared-dlls-to-flax-tools.ps1（需管理员）'
    } else {
        try {
            & (Join-Path $PSScriptRoot 'copy-shared-dlls-to-flax-tools.ps1') -SourceConfiguration $Configuration
        } catch {
            Write-Host ("  同步失败（通常是没以管理员运行）：{0}" -f $_.Exception.Message) -ForegroundColor Yellow
        }
    }
}

Write-Host ''
Write-Host '完成。客户端若未重启，请在 Flax 编辑器里"重新编译脚本"后再进 PIE。' -ForegroundColor Green
