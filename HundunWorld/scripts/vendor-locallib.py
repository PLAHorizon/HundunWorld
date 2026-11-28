#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
把 Flax 引擎 / 工具链 / 插件的托管 DLL 固化到 HundunWorld/LocalLib/。

为什么需要它：
  Source/Game.Local.csproj 的目标是"不依赖 Flax 编辑器也能编译 Game.CSharp.dll"，
  因此它只引用 ..\\LocalLib\\ 下的 DLL。LocalLib 是从 Flax 安装目录一次性拷贝来的
  vendored 副本。当 Flax 升级（例如 Flax_1.13 -> Flax_1.14）或换了机器时，
  重新跑本脚本刷新 LocalLib，再 dotnet build Source/Game.Local.csproj 即可。

用法：
  python scripts/vendor-locallib.py                    # 自动选最新 Flax_*
  python scripts/vendor-locallib.py --flax "C:\\Program Files (x86)\\Flax\\Flax_1.13"
  python scripts/vendor-locallib.py --dry-run          # 只打印要拷什么

注意：
  · 只拷托管程序集；FlaxEngine.dll / OpenAL32.dll / nethost.dll 等原生库不拷
    （它们由编辑器/运行时自己提供，拷进 LocalLib 会让 MSBuild 当作程序集引用而报错）。
  · 插件 DLL 从 Plugins/*/Binaries/*EditorTarget/Windows/x64/Development/ 取本地产物，
    不从 Flax 安装目录取。
"""

import argparse
import glob
import os
import shutil
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.normpath(os.path.join(HERE, ".."))          # .../HundunWorld/HundunWorld
LOCALLIB = os.path.join(PROJECT, "LocalLib")

# 工具链目录里需要的托管 DLL（相对 Binaries/Tools）
FROM_TOOLS = [
    # 集合 / 内存
    "Arch.dll", "Arch.LowLevel.dll", "Collections.Pooled.dll",
    "CommunityToolkit.HighPerformance.dll", "Schedulers.dll",
    # 压缩 / 序列化 / 数据库
    "K4os.Compression.LZ4.dll", "LiteDB.dll", "MemoryPack.Core.dll",
    "Orleans.Serialization.dll", "Orleans.Serialization.Abstractions.dll",
    # 扩展框架
    "Microsoft.DotNet.PlatformAbstractions.dll",
    "Microsoft.Extensions.DependencyInjection.Abstractions.dll",
    "Microsoft.Extensions.DependencyModel.dll",
    "Microsoft.Extensions.Logging.Abstractions.dll",
    "Microsoft.Extensions.ObjectPool.dll",
    "Microsoft.Extensions.Options.dll",
    "Microsoft.Extensions.Primitives.dll",
    "System.IO.Hashing.dll",
    # 网络
    "TouchSocket.dll", "TouchSocket.Core.dll",
    # Horizon 共享程序集（编辑器运行时也从 Tools 加载这一份）
    "Horizon.Game.ECS.dll", "Horizon.Game.ECS.Arch.dll", "Horizon.Game.Message.dll",
    "Horizon.Game.Sim.dll", "Horizon.Game.Sim.Contracts.dll",
    "Horizon.Game.World.dll", "Horizon.Game.World.Contracts.dll",
    "Horizon.Planet.dll", "Horizon.Share.Client.dll",
]

# 引擎侧（Binaries/Editor/Win64/Development）
FROM_ENGINE = ["FlaxEngine.CSharp.dll", "Newtonsoft.Json.dll"]

# 插件（取项目自己的编译产物，不是 Flax 安装目录）
FROM_PLUGINS = [
    ("Plugins/NarrativePro/Binaries/NarrativeProEditorTarget/Windows/x64/Development/NarrativePro.CSharp.dll",
     "NarrativePro.CSharp.dll"),
    ("Plugins/MetaHuman/Binaries/MetaHumanEditorTarget/Windows/x64/Development/MetaHuman.CSharp.dll",
     "MetaHuman.CSharp.dll"),
]


def pick_flax_root(explicit):
    if explicit:
        return explicit
    base = r"C:\Program Files (x86)\Flax"
    cands = sorted(glob.glob(os.path.join(base, "Flax_*")))
    # 目录名形如 Flax_1.13，按版本号数字排序取最大
    def ver(p):
        name = os.path.basename(p).replace("Flax_", "")
        try:
            return tuple(int(x) for x in name.split("."))
        except ValueError:
            return (0,)
    cands = [c for c in cands if os.path.isdir(os.path.join(c, "Binaries", "Tools"))]
    if not cands:
        sys.exit("找不到任何 Flax 安装目录，请用 --flax 指定")
    return max(cands, key=ver)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--flax", default=None, help="Flax 安装根目录（默认自动选最新）")
    ap.add_argument("--dry-run", action="store_true")
    args = ap.parse_args()

    flax = pick_flax_root(args.flax)
    tools = os.path.join(flax, "Binaries", "Tools")
    engbin = os.path.join(flax, "Binaries", "Editor", "Win64", "Development")

    print(f"Flax root : {flax}")
    print(f"Tools     : {tools}")
    print(f"EngineBin : {engbin}")
    print(f"LocalLib  : {LOCALLIB}")
    print("")

    if not args.dry_run:
        os.makedirs(LOCALLIB, exist_ok=True)

    plan = []
    for n in FROM_TOOLS:
        plan.append((os.path.join(tools, n), n, "tools"))
    for n in FROM_ENGINE:
        plan.append((os.path.join(engbin, n), n, "engine"))
    for rel, n in FROM_PLUGINS:
        plan.append((os.path.join(PROJECT, rel.replace("/", os.sep)), n, "plugin"))

    missing, copied = [], 0
    for src, name, kind in plan:
        if not os.path.isfile(src):
            missing.append((kind, name, src))
            print(f"MISSING  [{kind:6}] {name}")
            print(f"                  {src}")
            continue
        if args.dry_run:
            print(f"WOULD    [{kind:6}] {name:58} {os.path.getsize(src):>10}")
        else:
            shutil.copy2(src, os.path.join(LOCALLIB, name))
            print(f"OK       [{kind:6}] {name:58} {os.path.getsize(src):>10}")
        copied += 1

    print("")
    print(f"copied={copied} missing={len(missing)}")
    if missing:
        print("有缺失项：若是插件 DLL，先在编辑器里编译该插件再重跑本脚本。")
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
