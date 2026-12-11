# 客户端 C# 构建守卫（Flax）
# 用途：把 "Task xcopy ... failed（共享冲突）" 这种难懂的 Flax.Build MSB3073，
#       变成一句能照着做的话——它 99% 是「FlaxEditor 正握着插件 Binaries 里的 dll」。
#
# 用法：
#   powershell -File scripts/build-client.ps1                        # 默认 Editor.Windows.Development（编辑器用）
#   powershell -File scripts/build-client.ps1 -Config Editor.Windows.Debug
#   powershell -File scripts/build-client.ps1 -Force                 # 跳过占用检测，照样构建（Debug 配置能过）

param(
    [string]$Config = 'Editor.Windows.Development',
    [string]$Project = 'HundunWorld/Source/Game.csproj',
    [switch]$Force
)

$ErrorActionPreference = 'Continue'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$project = Join-Path $root $Project

if (-not (Test-Path $project)) {
    Write-Host "找不到 $project" -ForegroundColor Red
    exit 2
}

function Get-LockedPluginDlls {
    $result = New-Object System.Collections.ArrayList
    $binRoot = Join-Path $root 'HundunWorld/Plugins'
    if (-not (Test-Path $binRoot)) { return @() }

    Get-ChildItem -Path $binRoot -Recurse -Filter *.dll -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match 'Binaries' } |
        ForEach-Object {
            try {
                $fs = [System.IO.File]::Open($_.FullName, 'Open', 'Write', 'None')
                $fs.Close()
            } catch {
                [void]$result.Add($_.FullName)
            }
        }

    return $result.ToArray()
}

# 构建前先探一次锁：插件部署目录里只要有 dll 写不进去，Flax 的 xcopy 必然共享冲突。
$locked = @(Get-LockedPluginDlls)
$editor = Get-Process -Name FlaxEditor -ErrorAction SilentlyContinue

if ($locked.Count -gt 0 -and -not $Force) {
    Write-Host "检测到 $($locked.Count) 个插件 dll 正被占用，Flax 的部署拷贝会报『共享冲突』：" -ForegroundColor Yellow
    $locked | Select-Object -First 5 | ForEach-Object { Write-Host "  $_" }
    if ($editor) {
        Write-Host "占用者很可能是 FlaxEditor（PID $($editor.Id -join ',')）。" -ForegroundColor Yellow
    }
    Write-Host ""
    Write-Host "三选一：" -ForegroundColor Cyan
    Write-Host "  1) 保存场景后关闭 FlaxEditor，再跑本脚本（推荐：能把新代码带进编辑器）"
    Write-Host "  2) 换 -Config Editor.Windows.Debug 先验证编译（不影响运行中的编辑器，但编辑器跑的仍是旧 Development 产物）"
    Write-Host "  3) 确认没有未保存工作时用 -Force（本脚本不会替你结束编辑器）"
    exit 3
}

Write-Host "构建 $Project -c $Config ..." -ForegroundColor Cyan
& dotnet build $project -c $Config -p:DebugType=none --no-restore | Select-Object -Last 8
$code = $LASTEXITCODE

# 只认退出码：本地化文案（『个错误』/『Build succeeded』）在中文与英文控制台下不可靠。
if ($code -eq 0) {
    $short = $Config.Split('.')[-1]
    $dll = Join-Path $root "HundunWorld/Binaries/GameEditorTarget/Windows/x64/$short/Game.CSharp.dll"
    if (Test-Path $dll) {
        Write-Host ("OK：{0}（{1}）" -f $dll, (Get-Item $dll).LastWriteTime.ToString('MM-dd HH:mm')) -ForegroundColor Green
    } else {
        Write-Host "OK（未找到产物路径，检查 Binaries 目录）" -ForegroundColor Green
    }
    exit 0
}

$stillLocked = @(Get-LockedPluginDlls)
if ($stillLocked.Count -gt 0) {
    Write-Host "构建失败且仍有 $($stillLocked.Count) 个插件 dll 被占用——是占用问题，不是编译错误。" -ForegroundColor Red
    Write-Host "关掉 FlaxEditor（或正在跑的客户端）后重跑本脚本。" -ForegroundColor Yellow
    exit 3
}

Write-Host "构建失败（非占用原因），请看上面的完整输出。" -ForegroundColor Red
exit 1
