# HundunWorld / Horizon 备忘

## 客户端 Flax
- `Source/Game.csproj`：`EnableDefaultItems=false`，新增 .cs 必须手工登记。配置为 `Editor.Windows.Debug/Development`（`Game.Windows.*` 打包），**勿用 `-c Debug`**（会静默不产出）。产物 `Game.CSharp.dll`；校验看 `Binaries/GameEditorTarget/Windows/x64/<Config>/` 的 mtime。编辑器占锁时 Development 收尾 `MSB3073` 属预期；**根因是 Flax 把插件依赖 dll 部署进 `Plugins/*/Binaries/*`、而编辑器正持有该文件**，契约 dll 一变就必然复现（不关编辑器永远过不去）。守卫脚本 `scripts/build-client.ps1` 先探锁再构建，**只认退出码不解析本地化文案**；含中文的 .ps1 必须存 UTF-8 with BOM（PS 5.1 按 ANSI 读会变乱码语法错）。
- `Horizon.Planet` 引用是 `bin\Debug\net10.0`（非 Release）；改其 API 后必须 `dotnet build -c Debug`，并同步影子拷贝（Binaries、Flax Tools 1.13、`Output/Windows`）。
- 色彩空间 gamma：UI 贴图用 `R8G8B8A8_UNorm`，`_UNorm_sRGB` 会整体变暗。
- 日志 `Logs/Log_*.txt` UTF-16LE（须 `encoding='utf-16'`）；乱码行用 `line.encode('utf-16-le').decode('utf-8')` 还原。

## 环境
- Bash PATH 损坏，python/node 用绝对路径；PowerShell 常空输出；`dotnet msbuild` 被沙箱拦，用 `dotnet build`；exe 被占用加 `-p:BuildProjectReferences=false` + `dotnet test --no-build`。
- 编辑器内「重新编译脚本」本机失败，新增序列化字段须重启编辑器。`Start-Process` 启的 FlaxEditor 会被回收 → 用 WMI `Win32_Process.Create`。

## Orleans
- `Horizon.Game.Message.csproj` 须显式清空 `<Orleans_DesignTimeBuild>`，否则源生成器跳过 codec → `CodecNotFoundException`。校验 `grep -a -c Codec_ChatNotifyMessage <dll>`；改后同步所有 `*/bin/Debug/net10.0/Horizon.Game.Message.dll`。
- 新增 `[NetworkMessage]` 必在 `MessageUnion.cs` 手写块补 `[MemoryPackUnion]`；`UnionRegistrationParityTests` 校验。
- handler 构造期禁止 `GetGrain`（manifest 未就绪会挂进程）→ 按需属性。

## 批量写库（SQL Server）
- sqlcmd 的 `-i` 与 stdin 模式在 bash 下会**静默跳过长批量 INSERT**（退出 0、无报错）；用 `.dbg/run_sql.ps1`（PowerShell SqlClient 按 GO 分批）执行，再用 sqlcmd `-Q` 复查行数。实例目录是 MSSQL17。`source_detail` 不写带双引号 JSON（bash 传参会拆开）。

## 服务端
- `Horizon.WebApi` 不引用 Grains；改 Grain 须单独 build `Horizon.Orleans.Grains`（当前因 GM 字段移入 `UserModel<T>` 编译不过，且缺 `Basic_Sys_User` 的 IsGm 迁移）。
- `GameEntityContext` 不自动迁移；手写迁移须带 `[DbContext]`+`[Migration]`；连接串在 Silo `bin/Debug/net10.0/.env`。登录「密码错误」常是 SQL 缺列被吞异常。
- 密码用 `LocalSecretProtector`（PBKDF2+AES-GCM，可逆），不可改单向哈希；旧配置 Base64 / LiteDB 明文。

## Flax 资产 / 预览
- `.flax` ID 在 offset 28 起 16 字节；`Editor.Import` 会换 GUID（禁用），加载路径优先、GUID 回退。重建导入用 `ModelTool.Options.Default` + `TryRestoreImportOptions`。
- 离屏 `CustomActors` 是白名单：Sky/灯须显式加入；天空只能用 `Character.scene` 已有的，字段 `SunLight`。

## PCG
- 重建判据 `PCGSceneArea.ContentSignature()` + 图内容 FNV-1a；`Vector3` 须用 `Vector3JsonConverter`（写成数组）。校验和无密钥 SHA-256 仅防传输损坏。
- `Tools/PCGVerify` / `PCGGoldenRunner` 跑时加 `-p:EngineRoot="...\Flax_1.13"`。基线 2320 passed / 19 failed（夹具缺失）。
- 实时世界分发：客户端 `/pcg sub` 登记关注区；`PcgRegionSubscriptions`（含 `Changed` 事件 + `GetSubscribedRegions()`）→ `PcgSceneFanoutService.SubscribeAsync(..., regionIds)` → `PcgSceneBroadcasterGrain` 按区推给相关网关。任一端"无人订阅"都退回全量兜底，不能丢版。
- 脚本指令 handler 纪律：override `HandleAsync` 必须自己 `client.SendAsync`（或走 `base.HandleAsync`）；`ClientPacketPipeline` 不代发业务回包。`PrepareResponsePacket` 已改 `protected static`。
- M4 两条服务端链路同构（kind 17 生态 / 18 POI）：Grain `GetEcologyAsync`/`GetPoisAsync` → `Ds*PlanBuilder` → `IDs*Dispatcher`（DsUplinkServer 扇出全部 DS + 注册后 `Pcg*BackfillSource` 补发）→ `DsWorldSession.Reconcile*` → DsHostRunner tick 应用。**POI NPC ID 段 -4_000_000，生态 -3_000_000，GM/脚本 -1xxx，静态正号**，互不清除；都按区域 256 子段。
- M5 服务端口径：配额 `IPcgCommitQuotaGrain` **按操作者分键**（挂区域 Grain 上等于额度×区域数），UTC+8 自然日重置，`DailyCommitLimit=200`/`DailyCommitBytes=64MiB`；扣额必须在**全部校验之后、写状态之前**，Grain 异常 fail-open。审计 `ListAuditAsync` 只回摘要（修订/时间/操作者/字节/哈希），不回正文；入口 `ScriptOp.WorldPcgAudit=19` → 客户端 `/pcg audit <区域>`。`PcgSceneDirector.ApplyRegionDocument` 早按 `r{regionId}_` 前缀局部 reconcile。§11 的 7 个视频对齐节点仍全缺。
- POI 权威传送：`ReconcilePoiAnchors` 建 `PoiTag→权威坐标` 目录，`HandleFastTravelFromClient` 命中即覆盖客户端自报（未命中保持原行为）。**覆盖的是 ECS Z-up 坐标**，与请求 Flax→ECS 换轴后同口径。POI 与生态共用 `EcologyMapEnabled/OriginX/OriginY` 映射；POI 模板键配 `PcgRegion:PoiTemplates`（templateKey:templateId，键可含冒号取最后段为 id）。
- 本地 Silo 无 `PcgRegion` 配置节 → 映射默认关 → 生态/POI 都不下发（部署现状非 bug）；实机验证需配 `PcgRegion:EcologyMapEnabled=true` + Origin + PoiTemplates。`PoiAnchor.Id` 只允许 `[a-zA-Z0-9_-]`。
- Orleans 后台订阅循环：`GetGrain<T>()` 必须放在 `try` 内惰性取。启动早期 ClusterManifest 未就绪会同步抛 `Could not find an implementation for interface…`；放在循环外会让 Task 静默 fault，之后再不重试也不打日志。
- 网关控制台默认 Warning，业务 INFO 只写 `bin/Debug/net10.0/Logs/HundunWorld-Gateway-YYYY-MM-DD.log`；判断订阅/扇出是否成功要查文件日志，别只看控制台。

## UI
- 含中文的文本必须把 text 传给 `GetFontForText` / `GetFontRef` / `MakeLabel`，否则 Inter-Bold 缺字方框。

## 命名与材料体系口径（2026-12-03）
- 材料 9 档品阶：白/绿/蓝/黄/紫/绯红/京红/橙/金（**无暗红**；绯红≠京红）。技能简化名 = 原名末段招名；材料沿用描述性原名，品阶是独立列。
- **物品品质 = 九色基座 + 品质名显性，同一张表两列**（2026-12-03 起，`base_quality` 0..8 ↔ `material_grade` 1..9，偏移 +1）。唯一权威 `ItemQualityChain`（Contracts，namespace `Horizon.Game.Sim.Items`）：
  值 0..8 ↔ 基座色（`ColorName`，白/绿/蓝/黄/紫/绯红/京红/橙/金，直接委托 `MaterialGradeChain`，**不要另建档名表**）↔ 品质名（`QualityName`/`Display`，凡/良/上/精/极/灵/玄/仙/神 +「品」）；`Label()` = 「极品（紫）」，Tooltip/编辑器下拉用。
  **玩家可见一律走 `Display`**；旧 7 档（普通/优秀/精良/史诗/传说/神器/神话）已废止，存量按同色换号迁移（紫3→4、橙4→7、金5→8、红6→6），脚本 `scripts/sql/050`，幂等靠 `dbo.SchemaPatch`。
  `ItemCore.QualityNames` = 品名表、`QualityColorNames` = 色名表（插件 `ItemPreviewMath` 逐字镜像，契约测试对账）。`Horizon.Game.Message` 里两个旧 `ItemQuality` 枚举是历史遗留（秘籍 byte 上线，**不可重排**），物品品质不要用。
- **铸器 = 锻造**，功能合并；废止「铸器材料」，与基础材料统一为「材料」；材料合成包含锻造（升阶/提纯/打造一个入口）。
- 容量：`1024 = 4 来源域 × 8 物种/域 × 8 部位 × 4 品阶带/域`（金档唯一物不进容量）；第一阶段 128 种，ID `720001–720128`。
- ⚠️ **基础层必须现实生物**：不要拿妖魔谱系神话物种当基础材料（用户明确纠正过「跑得太远」）。当前第一阶段 128 = 现实生物 16 种 × 4 核心部位（64）+ 天骄 II 高级怪物 8 族 × 8 部位（64）；天骄 II 资料页 `tj2new.object.com.cn/gameLib/getGameLib.action?id=66..70`，取 50/56/62/65 级族。
- **合成硬约束（第 3 章）**：九档单向链 白→绿→蓝→黄→紫→绯红→京红→橙→金；只能相邻合成、3:1、金档封顶；产物属性 ≤ 输入属性 max × **1.3**（`k_config` 默认 1.20，上界不可放宽）；合成只改品阶/属性，不改 ID/五行/部位。
- 文档 `docs/命名简化对照表_2026-12-03.md`；脚本 `.dbg/gen_names.py`、`.dbg/expand_materials.py`、`.dbg/add_tj2_materials.py`、`.dbg/add_synthesis_rule.py`。
- **品阶 = `material_grade`（1..9 同轴）**（2026-12-03 起；旧备忘说「不同轴」已作废，044 脚本把 material_grade 直接写成品阶值）。**但 `ForgeMaterialInput.Grade` 是族内档位（1..N），喂打造品质公式；品阶走 `GlobalGrade`**——两个轴别混。
- 代码侧已落地：`MaterialGradeChain`（九档链/终点/相邻）、`MaterialGainRule`+`MaterialAttributes`（max 基准 × k_eff，整数 ×13/10 防浮点抬一档）、`ForgeMaterialFamilySpec.GradeBase`（常材 1 白、稀材 6 绯红，与 044 的映射一致）。稀材**可逐级升阶**；金档用独立拒绝码 `GoldIsTerminal=11`；`RareCannotUpgrade=5` 保留占位，只由提纯产生。
- 门禁：`MaterialSynthesisCoreTests` / `MaterialGradeChainTests` / `MaterialGainRuleTests` / `MaterialAttributeCatalogTests`，与铸器合跑 122 通过。**`ForgeCatalog.Grade` 不要改成全局品阶**——会改掉品质公式与 4 条既有断言。
- **材料属性**（2026-12-03）：存在 `ItemTemplate.base_attributes`，四通道 `Attack/Defense/{五行}Affinity/MaxHealth`。递推 `min(floor(v×1.2), floor(v×1.3))` —— **必须用递推不能用 `基准×1.2^(n-1)`**（10 的第 4 档递推 16、乘幂 17，会让合成产物与库里下一档差一格）。
- **048 属性重算**（取代 047）：白档 = `round(基准 × 部位系数 × 物种系数)`，一次乘完（先乘部位再乘物种的两次取整会差 1 点）。部位 8 项行和恒 4000（毛羽 850/1050/1050/1050、皮甲 750/1450/900/900、骨骼 1150/1200/750/900、眼 1150/750/1350/750、内丹 1000/800/1450/750、脏器 850/900/850/1400、角牙 1450/850/850/850、血髓 1050/1000/800/1150）；物种绝对值替换域默认（鸡900 鸭鹅1000 鸽950 猪羊1050 牛马1150 狼鹿1050 松950 竹900 鲤950 虾875 蟹900 龟1100 天骄八族1150）。78 条旧材料无部位 → 整材 1000：700xxx 1000、710xxx 常材1050/稀材1150。脚本 `.dbg/gen_material_attributes_v2.py` → `scripts/sql/048_*.sql`（206 条）。
- **系数只能烧进 `base_attributes`，不许进结算公式**：否则 `(1.2×c)^8` 会击穿 `1.3^8`。门禁 `scripts/verify-material-seed.py` 内置同一份系数表独立复算（两边不一致就红）；`MaterialAttributeCurveTests` 读 048 比对 `MaterialGainRule.Scale`。
- **客户端材料属性走内容表**：`Horizon.ItemCli export-client` → `HundunWorld/Data/Items/client_items.json` 的 `stats`（type 6/7/14/36–40），`ItemCatalogOverlay` 按 **type 号**拆进 `ItemDefinition.MaterialAttack/Defense/Affinity/Health`，`MaterialAttributeLookup` 取数（不另加缓存）。改库属性后必须重新导出，否则卡片显示"属性未导出"。
- **`ForgeMaterialEntry.Grade` 是族内档位**，材料卡显示品阶要用 `GlobalGrade` + `MaterialGradeChain.Name()`；稀材族否则显示成"1 档"。
- ⚠️ **720 段 128 种基础材料未进 `ForgeCatalog`**（`ForgeSelectionModel.IsMaterialTemplateId` 只认 710001–710037），合成页看不到鸡毛/鲤鳞/虾须；接族需要第二阶段补齐各品阶带。
- 属性→目录：`MaterialAttributeTable`（不可变快照，缺一条整组不解析）+ `ForgeMaterialAttributeLoader`（复用 `ItemCore.ParseAttributeJson`，认 HP/裸元素短名）。`ForgeGrain` 注入可选 `IDataContext<...,ItemTemplateEntity,int>` 按激活装表；未注入或读失败退空表，只判档位，回执 `HasAttributes=false`。
- 客户端回执：`CraftingResponse` 加 `[MemoryPackOrder(8..14)]` 品阶+四通道，`CraftHandler.ApplySynthesisDetail` 在成功与幂等重放两条路径回填，`CraftClientService.DescribeSynthesis` 拼进 `LastNotice`。
- ⚠️ 用户手动改过文档（简化名改回原名、列名为品阶、道阶技能归入五行组），后续**在该文档上增量改**，不要重新生成覆盖。

## 720 段材料线（2026-12-03 补档落地）
- **族 = 同名材料**（A4：同名不同档 = 不同 item_id）。不能用「物种 × 部位大类」做键：`化蛇鳞`/`化蛇皮` 都归「皮甲」但属两条线。族首 = 现有 `720001–720128`。
- 每族补到本域品阶带上限（家禽家畜 白→黄 / 野生动植物 绿→紫 / 水生生物 白→黄 / 稀有·神话动植物 紫→橙），**新增 260 档 = `720129–720388`**，388 个模板；只补品阶，不加物种部位，**不绑掉落**（046 仍只挂 128 条投放档）。
- 新增 id 按族序连续取号 → **同族 id 不连续**（鸡毛 720001/720129/720130/720131）。升阶下一档必须走 `ForgeCatalog.TryGetNextBand`（710 = id+1，720 = 查 `ForgeMaterialLineTable`）；写成 `id+1` 会窜到隔壁材料（720002 是鸡皮）。族顶 = `MaxGrade`，与金档终点 `GoldIsTerminal` 是两个码。
- 生成器 `.dbg/gen_material_lines.py` 一份数据出两个产物：`scripts/sql/049_expand_material_lines.sql` + `Horizon.Game.Sim.Contracts/Items/ForgeMaterialLineTable.cs`（`<auto-generated>`）。门禁 `verify-material-seed.py` **交叉比对 SQL 与 C#**，改一处漏另一处会红。
- 新增档属性 = 上一档 `MaterialGainRule.Scale`，逐通道精确相等（`MaterialLineCatalogTests` 逐条比对 260 条）。
- 客户端 `ForgeSelectionModel.IsMaterialTemplateId` 改成「`ForgeCatalog` 能解析」，不再用 710001–710037 区间；**铸器页传 `BuildEntries(onlyWithSet: true)`**——720 段没套装，选中必 `SetNotFound`；合成页全量。
- 服务端 `ForgeGrain` 属性表按 `ItemType==4` 全量查、按激活缓存：**加材料后要重启 silo/等新激活**。客户端内容表要重导（`Horizon.ItemCli export-client`，现 680 件）。
- 门禁 `python scripts/verify-material-seed.py` → `PASS: … + 388 材料线档位（128 线 / 260 补档）`；`dotnet test --filter "Material|Forge|Crafting"` 134 通过。
- **材料 `base_quality` 必须 = `material_grade - 1`**（2026-12-04 修）：045/049 曾把 388 个材料模板的 base_quality 全写 0，合成产物进包是「凡品白框」。现 045/049 字面量 + 生成器 + 044 兜底 UPDATE 都已对齐，存量库跑 `scripts/sql/051_material_quality_follows_grade.sql`。`InventoryGrain.NormalizeQuality` 是唯一口径（材料实例品质取模板 base_quality，五个发放入口共用；旧 quality 0 行会归位合并，不另开格）；`CraftHandler` 发成品带 `ItemQualityChain.QualityOf(OutputGrade)`。门禁 `verify-material-seed.py` + `MaterialLineCatalogTests.Row49` + `InventoryMaterialQualityTests`。
- 材料 tooltip 副类显示「草药」：720 段 `sub_type` 存的是部位序号（1 毛羽 …），与旧材料子类（0 矿石 1 草药 2 木材 3 兽皮）撞车，属未修的文案问题。

## 技能显示名 / 统一入口（2026-12-03）
- 技能 UI 显示末段招名走 `skills.json` 的 `displayName`（`generate.mjs` 生成 + 唯一性自检），全名 `skill_name` 仍是动画查表与存档身份；`SkillDisplayNameRules` / `WuxingSkillTree.DisplayNameOf` 是唯一 UI 取数口，服务端下行不覆盖 `displayName`。重跑 `generate.mjs` 会补回 `era/variantOf/tier/keySlot/costRatio`（曾手工补过）。门禁 `scripts/verify-skill-names.py` + `SkillDisplayNameTests`（6 条）。
- `CraftingPage` 顶层三页签「采集/制造/材料合成」，子页签升阶/提纯/打造；Action 3/4/5 与 Grain/协议不动，切页签只显隐容器。
- 700 段 41 条旧材料已进 `ForgeCatalog`：`.dbg/gen_legacy_material_table.py` 从 015/044 生成 `ForgeLegacyMaterialTable.cs`，每条=单档族（`Grade`/`GlobalGrade`=material_grade，`Rare=false`），无下一档无套装；打造 `SetNotFound`、升阶 `MaxGrade`、提纯可当同元素同档输入。`verify-material-seed.py` 有 SQL↔C# 交叉比对。改 Contracts 后测试 bin 与 `HundunWorld/Output/Windows/` 要手动同步 dll。

## 排障技能
`flax-offscreen-preview-triage`、`flax-client-scene-transition-triage`、`horizon-dotnet-build-error-triage`、`horizon-game-wire-protocol-triage`、`horizon-gateway-concurrency-triage`
