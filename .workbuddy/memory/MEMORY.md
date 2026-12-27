# HundunWorld / Horizon 备忘（精简版 2026-12-06，全文见 MEMORY-archive-2026-12-06.md）

## Flax 客户端构建
- `Source/Game.csproj` `EnableDefaultItems=false`，新 .cs 必须手工登记；配置 `Editor.Windows.Debug/Development`（`-c Debug` 静默不产出）；产物 `Game.CSharp.dll`，校验 `Binaries/GameEditorTarget/Windows/x64/<Config>/` mtime。Development 收尾 `MSB3073` 属预期（编辑器持有 `Plugins/*/Binaries/*` 依赖 dll）。守卫 `scripts/build-client.ps1` 只认退出码；含中文 .ps1 存 UTF-8 BOM。
- Flax C# 项目（含 `Plugins/*/Source/*.csproj`）注入 `Flax.Build.CSharp.SkipBuild.targets` 覆盖 `Build` target → `dotnet build -c Debug/Development` 报成功但不编译。真实编译须 `-c Editor.Windows.<Cfg> -p:Platform=x64 -p:CustomAfterMicrosoftCommonTargets= -p:BuildProjectReferences=false -p:OutputPath=bin/verify-<Cfg>/ -p:DocumentationFile=`（先编被引用的核心库到同一 OutputPath），再同步 DLL 到 `Binaries/.../<Cfg>/`。
- UE 5.9 实际装在 `C:\Users\33011\Epic Games\UE_5.9`（HKCU `SOFTWARE\Epic Games\Unreal Engine\Builds` 的 `5.9`），不在 `C:\Program Files\Epic Games\UE_5.9`；`UEAssetConverter` 的 `-ExportFbx` 依赖工程内 UsmapDumper 插件（位于 `C:\Works\GitHubProjects\20260801\HundunWorld\Plugins\UsmapDumper`）。
- `Horizon.Planet` 引用 `bin\Debug\net10.0`；改 API 后必须 `dotnet build -c Debug` 并同步影子拷贝（Binaries / Flax Tools 1.13 / `Output/Windows`）。
- UI 贴图用 `R8G8B8A8_UNorm`（sRGB 会变暗）。日志 `Logs/Log_*.txt` 为 UTF-16LE。

## 环境
- Bash PATH 坏：python/node 用绝对路径；用 `dotnet build`（`dotnet msbuild` 被拦）；exe 占锁加 `-p:BuildProjectReferences=false` + `dotnet test --no-build`。新增序列化字段须重启编辑器；`Start-Process` 启的编辑器会被回收，改 WMI `Win32_Process.Create`。

## Orleans / 服务端
- `Horizon.Game.Message.csproj` 显式清空 `<Orleans_DesignTimeBuild>`，否则 codec 缺失 `CodecNotFoundException`；改后同步所有 `bin/Debug/net10.0/Horizon.Game.Message.dll`。新 `[NetworkMessage]` 须在 `MessageUnion.cs` 补 `[MemoryPackUnion]`。
- 游戏内聊天合规（2026-12-10）：正文不落库/不写日志，仅 `ChatGrain` 内存缓存 2h（历史/撤回/举报），Silo 给该 Grain 配 24h CollectionAge 防提前回收；违规在 `ChatHandler` 过滤前置直接拒绝并提示文明用语。`Horizon.Game.Core.Chat.SensitiveWordFilter` 委托 `Horizon.Core.Security` 分类词库（不可关闭），抗零宽/空白插空。`ChatAppendRequest` 的 `HasSensitive`/`FilteredContent` 已废弃但保留序列化 ID。IM（GengDi）不受此约束。编译验证用 `-p:BuildProjectReferences=false -p:OutputPath=bin/verify/` 绕开运行中 exe 文件锁。
- handler 构造期禁止 `GetGrain`（manifest 未就绪挂进程）→ 按需属性；后台订阅循环把 `GetGrain` 放 try 内惰性取。
- `Horizon.WebApi` 不引用 Grains，改 Grain 单独 build `Horizon.Orleans.Grains`。密码 `LocalSecretProtector`（PBKDF2+AES-GCM，可逆）。网关 INFO 只写文件日志 `bin/Debug/net10.0/Logs/`。
- 批量写库：sqlcmd `-i`/stdin 会静默跳过长 INSERT，用 `.dbg/run_sql.ps1`，再用 sqlcmd `-Q` 复查行数。

## Flax 资产 / PCG
- `.flax` ID 在 offset 28 起 16 字节；`Editor.Import` 会换 GUID（禁用），路径优先 GUID 回退。离屏 `CustomActors` 是白名单（Sky/灯显式加）。
- PCG：`Tools/PCGVerify`/`PCGGoldenRunner` 加 `-p:EngineRoot=...\Flax_1.13`；基线 2320 passed / 19 failed（夹具缺失）。区域订阅 `PcgRegionSubscriptions → PcgSceneFanoutService → PcgSceneBroadcasterGrain`，任一端无订阅退全量。POI NPC 段 -4_000_000、生态 -3_000_000、GM/脚本 -1xxx、静态正号，按区域 256 子段。本地 Silo 无 `PcgRegion` 节 → 生态/POI 映射默认关（非 bug）。
- UI：含中文文本必须把 text 传 `GetFontForText`/`MakeLabel`，否则方框缺字。

## 物品 / 材料体系（2026-12-03 起）
- 九档品阶：白/绿/蓝/黄/紫/绯红/京红/橙/金（无暗红）。`base_quality` 0..8 ↔ `material_grade` 1..9（+1）；唯一权威 `ItemQualityChain`（`ColorName`/`QualityName`/`Display`），玩家可见一律 `Display`；旧 7 档已废止（`scripts/sql/050`）。
- **品阶=`material_grade`（1..9）；`ForgeMaterialInput.Grade` 是族内档位（1..N）喂品质公式，两个轴别混**；`ForgeCatalog.Grade` 不要改成全局品阶（会破 4 条断言）。
- 材料属性在 `ItemTemplate.base_attributes`（Attack/Defense/五行 Affinity/MaxHealth），递推 `min(floor(v×1.2), floor(v×1.3))`（**必须递推，不能乘幂**）；系数只烧进 base_attributes 不进结算公式。脚本 048（206 条）。
- 720 段：388 模板（720001–720388），族=同名材料，同族 id 不连续，升阶走 `ForgeCatalog.TryGetNextBand`；生成器 `.dbg/gen_material_lines.py` → `049.sql` + `ForgeMaterialLineTable.cs`（门禁 `scripts/verify-material-seed.py` 交叉比对）。材料 `base_quality` 必须 = `material_grade-1`（存量跑 051）。
- 客户端属性走内容表：`Horizon.ItemCli export-client` → `Data/Items/client_items.json` 的 `stats`，改库必须重导。铸器页 `BuildEntries(onlyWithSet:true)`，合成页全量。
- 技能显示名走 `skills.json.displayName`（`generate.mjs`），`SkillDisplayNameRules` 唯一 UI 取数口。700 段旧材料 `ForgeLegacyMaterialTable.cs`。
- **材料名不带品阶**（2026-12-06）：710 段 `item_name` 只留物种词根（`053` 幂等，已落库）；混沌秘籍 `890001` = `混沌一炁玉简`；门禁 `scripts/verify-item-names.py`。改库后必须重导 `client_items.json`（覆盖层热重载只认这个文件）。

## 其他
- 登录页动态背景（2026-12-15）：`LoginBackdropLayer` 纯 2D 逐帧绘制（底图 `Content/Textures/Login/login_bg_ink.flax` + 矢量云团/云雾遮罩/灵光/飞鸟/花叶），`LoginBackground3D` 已空壳化；不改登录逻辑。Flax 导入贴图默认 ColorRGB 丢 alpha（BC1），`asset_import` options 对贴图无效；`FillTriangles` 用整个数组长度（复用缓冲须定长）；`Mathf` 无 `Clamp01`；禁用控件不派发 `Update`，动画放 `DrawSelf` 取绝对时间。
- 文档 `docs/命名简化对照表_2026-12-03.md` 用户手改过 → 增量改勿覆盖。
- 排障技能：`flax-offscreen-preview-triage`、`flax-client-scene-transition-triage`、`horizon-dotnet-build-error-triage`、`horizon-game-wire-protocol-triage`、`horizon-gateway-concurrency-triage`。
