# 构建 OpenRigLogic 5.8（Release 静态库）+ 编译 rigprobe 探针。
# 为什么不用 cmake 在 PATH 里的版本：本机 PATH 没有 cmake，VS 18 自带 4.3.1；
# 为什么手工设 INCLUDE/LIB 而不调 vcvars：从 Bash/PowerShell 工具里调 cmd.exe 会被安全策略拦，
# vcvars64.bat 只能走 cmd。手工设这三组变量等价（MSVC 14.51 + SDK 10.0.26100）。
#
# 用法： powershell -NoProfile -File Tools\build-openriglogic.ps1
# 产物： .dbg\OpenRigLogic\build\riglogic413_2_9.lib  与  .dbg\rigprobe\rigprobe.exe

$ErrorActionPreference = "Continue"   # 原生命令往 stderr 写警告时也会被 PS 当成异常，改用 $LASTEXITCODE 判失败
$root = Split-Path -Parent $PSScriptRoot
$src   = Join-Path $root ".dbg\OpenRigLogic"
$probe = Join-Path $root ".dbg\rigprobe"

$vs   = "C:\Program Files\Microsoft Visual Studio\18\Enterprise"
$msvc = Join-Path $vs "VC\Tools\MSVC\14.51.36231"
$sdk  = "C:\Program Files (x86)\Windows Kits\10"
$sdkV = "10.0.26100.0"
$ninja = Join-Path $vs "Common7\IDE\CommonExtensions\Microsoft\CMake\Ninja"
$cmake = Join-Path $vs "Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe"

if (-not (Test-Path (Join-Path $src "CMakeLists.txt"))) {
    throw "缺 OpenRigLogic 源码：先 git clone --depth 1 -b 5.8 https://github.com/EpicGames/OpenRigLogic.git .dbg/OpenRigLogic"
}

$env:PATH = "$msvc\bin\Hostx64\x64;$ninja;$sdk\bin\$sdkV\x64;" + $env:PATH
$env:INCLUDE = "$msvc\include;$sdk\Include\$sdkV\ucrt;$sdk\Include\$sdkV\shared;$sdk\Include\$sdkV\um"
$env:LIB = "$msvc\lib\x64;$sdk\Lib\$sdkV\ucrt\x64;$sdk\Lib\$sdkV\um\x64"

# RL_BUILD_WITH_AVX=ON 不是可选优化：实测同一份 DNA、同一批输入，
# 不开 AVX 单次全量求值约 389µs（超 200µs 预算近一倍），开了约 90–115µs。
$extra = @("-DRL_BUILD_WITH_AVX=ON")
# 构建目录重建时别再去 GitHub 拉 googletest（实测会被慢网络拖到 configure 失败）
$gt = Join-Path $src "build\_deps\googletest-src"
if (Test-Path $gt) { $extra += "-DFETCHCONTENT_SOURCE_DIR_GOOGLETEST=$gt" }

& $cmake -S $src -B "$src\build" -G Ninja -DCMAKE_BUILD_TYPE=Release `
    -DREAD_ONLY_SOURCE_TREE=ON `
    -DCMAKE_C_COMPILER=cl -DCMAKE_CXX_COMPILER=cl @extra
if ($LASTEXITCODE -ne 0) { throw "configure 失败" }

& $cmake --build "$src\build" --config Release
if ($LASTEXITCODE -ne 0) { throw "build 失败" }

$lib = Get-ChildItem "$src\build" -Filter "riglogic*.lib" | Select-Object -First 1
if (-not $lib) { throw "没找到 riglogic 静态库" }

New-Item -ItemType Directory -Force -Path $probe | Out-Null
# /MD 必须显式给：cl 默认 /MT，而库是用 /MD 编的，混用会在 __imp__aligned_malloc 上炸链接。
# 参数必须走数组：PS 里 `/Fe:` 会被当成除法表达式解析（实测 ParserError）。
$clArgs = @(
    "/nologo", "/std:c++17", "/EHsc", "/O2", "/MD", "/utf-8",
    "/I", "$src\include",
    (Join-Path $root "Tools\riglogic_probe.cpp"),
    "/Fe:$probe\rigprobe.exe",
    "/link", $lib.FullName
)
& cl @clArgs
if ($LASTEXITCODE -ne 0) { throw "探针编译失败" }

Write-Output "[OK] lib = $($lib.FullName)"
Write-Output "[OK] probe = $probe\rigprobe.exe"
