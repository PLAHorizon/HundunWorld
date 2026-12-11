# PCG 插件增强：图表体检 + 暴露参数命名 + 文件浏览

> 日期：2026-12-07
> 范围：`HundunWorld/Plugins/PCG`（运行时 + 编辑器）+ `Tools/PCGGoldenRunner`
> 前置：`docs/PCG_LIVE_WORLD_M2_2026-12-04.md`（GM 侧已能画地形/放城/调群落）

---

## 1. 一句话

这一轮补的是**编辑器里最后两个"只能靠眼睛发现"的格子**：

- 图里出了问题（暴露参数撞名、指到不存在的槽位、分支喂不到生成器）以前只能等到生成时静默失效；
  现在点「体检」就能在编译之前列出来。
- 暴露参数以前只有自动生成的长名字，没法改成 `block0` 这种约定名——而 M2 的"GM 画的街区进图"
  正是卡在名字对不上；现在每个已暴露参数下面都有一行可编辑的「暴露名」，并当场拒绝重名。

外加一个纯易用性改动：图文件可以直接用系统对话框挑，不必再手打文件名。

---

## 2. 改动清单

| 文件 | 改动 |
|---|---|
| `Plugins/PCG/Source/PCG/Execution/PCGGraphHealth.cs`（新） | 纯数据体检：节点/连线/汇/分类/禁用节点；暴露参数的空名、重名、节点或槽位越界、类型不符、零宽映射；"不在任何生成器上游"的分支。不建 Actor、不发日志 |
| `Plugins/PCG/Source/PCGEditor/PCGParameterText.cs` | `TrackedExposed.WithName`（改名保留映射/类型/默认值）；`UniqueExposedName`（自动命名避让重名）；`NormalizeExposedName`；`FindNameCollision` |
| `Plugins/PCG/Source/PCGEditor/PCGParameterLayout.cs` | `NameRow(panel)`：已暴露参数下面那一行「暴露名」的纯几何 |
| `Plugins/PCG/Source/PCGEditor/PCGGraphEditorWindow.cs` | 第三行新增「体检」按钮；第二行新增「浏览」（系统文件对话框，`Ctrl+O` 也走它）；已暴露参数多一行可编辑的暴露名，改名时校验空名/重名；自动暴露改用唯一名；增删暴露后重摆参数列 |
| `Tools/PCGGoldenRunner/HealthTests.cs`（新） | 体检报告 + 命名/布局纯函数的离屏断言 |
| `Tools/PCGGoldenRunner/PCGGoldenRunner.csproj` / `Program.cs` | 链接新源文件并接入断言 |

---

## 3. 三条口径（为什么这么做）

1. **体检与「校验」分工。** 校验问"能不能编译并运行"（未知类型、引脚越界、必需输入、成环）；
   体检问"跑出来的会不会是作者想要的那张图"。两者都不执行图：体检由编辑器按钮触发，报告写日志，
   状态行只给摘要 + 前三条。
2. **重名是错误，不是提示。** 体积按名字覆盖，一次覆盖会写进两个槽位；第二个静默盖掉第一个。
   自动命名现在会避让（`name#2`），手工改名撞名由编辑器当场拒绝。数值类型之间（Int/Float/Bool/Enum）
   仍然互通——节点读取走 `Convert.ChangeType`，老图暴露 Int 到 Float 槽位是有效做法。
3. **改名只换名字。** 映射（`HasMap`/四个端点）、类型、默认值、节点与槽位都逐项抄过去。
   改名一次顺手丢掉映射，正是"打开图、改个名字、保存"之后天气映射消失的那类事故。

---

## 4. 验证证据

| 门 | 命令 | 结果 |
|---|---|---|
| PCG 黄金基线（含新体检断言） | `dotnet run --project Tools/PCGGoldenRunner/PCGGoldenRunner.csproj` | **2506 通过 / 0 失败**（其中体检/命名/布局 35 条） |
| 运行时插件编译 | `dotnet build HundunWorld/Plugins/PCG/Source/PCG.csproj` | 0 警告 / 0 错误 |
| 编辑器插件编译 | `dotnet build HundunWorld/Plugins/PCG/Source/PCGEditor.csproj` | 0 警告 / 0 错误 |

新断言覆盖：健康图无问题、重名/越界/类型不符/空名/零宽映射、非贡献分支与汇、禁用节点、
空图与 null 图、越界边、自动命名避让、改名保留映射、名字行在 180/340/520 宽度下不越界。

---

## 5. 没做的

| # | 缺口 | 原因 |
|---|---|---|
| 1 | 体检结果画到节点角标 | 体检的 `NodeIndex` 已经给出，但角标目前只认编译诊断/试跑点数；接进去要区分"诊断优先"的着色规则，留待下一轮 |
| 2 | 参数列滚动 | 行数超过面板高度仍然溢出（既有问题），加滚动会动整个面板的构建方式 |
| 3 | 暴露参数的映射编辑 UI | 映射仍由描述（`.pcgspec`）声明，编辑器只保留它、不提供四端点输入框 |

---

## 6. 需要人跑一遍的门禁

编辑器里打开一张有暴露参数的图：勾选「暴露」→ 行下出现「暴露名」→ 改成 `block0` → 保存后重开仍是 `block0`；
把两个参数改成同名 → 错误行提示、旧名保留。修一张有断支的图，点「体检」→ 状态行与日志列出"不在生成器上游"的节点。
`Ctrl+O` 选一个 `Content/PCG/Graphs/*.json` → 路径框显示工程相对路径并载入。
