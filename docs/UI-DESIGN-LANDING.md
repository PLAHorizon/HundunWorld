# 燕云融合 UI 设计方案落地台账（hundun-yy-ui → Flax 客户端）

> 设计稿：`hundun-yy-ui/`（当前 44 个页面 HTML + `colors_and_type.css` + `partials/project-shell.html`）
> 实现：`HundunWorld/Source/Game/UI/**`（Ink 组件库 + Ink 页面 + InkPageRouter 导航契约）
> 审计工具：`Tools/ui-fidelity-audit.mjs`（`node Tools/ui-fidelity-audit.mjs`，产出 `Tools/reports/ui-fidelity-audit.json` / `.md`）

## 1. 落地判定标准

审计脚本对每一页做三件事，全部可复跑：

1. **映射**：设计稿文件名 → `InkPageDomIds` 常量 → `MainUIManager.RegisterPage` 注册的工厂方法 → 工厂返回类型所在源文件。
   未映射 / 无实现文件会直接列在报告开头的 `unmapped` / `noImpl`。
2. **文案覆盖（本页）**：设计稿可见文案（剥离 `<head>/<style>/<script>/注释` 后的中文串）与「本页源文件的字符串字面量（剔除注释）」比对。
3. **文案覆盖（全局）**：同一批设计文案与「`HundunWorld/Source` 全部 .cs 的字符串字面量」比对 —— 用于回答"这条设计文案在客户端是否根本不存在"。

> 口径说明：审计只认字符串字面量。由运行时插值拼接（如 `$"按 {key} 键发动{type}"`）或纯数据驱动生成的文案会被计为"缺失"，
> 这类条目在对应页面的落地说明中逐条给出理由。`<title>` 与 `<head>` 内容不计入 UI 文案。

## 2. 全局结论（2026-12-06 复核）

- 设计稿页面：**44**（原 56 页；12 页已从目录删除，见 §2.1 / §2.3）。
- 映射：**44 / 44** 全部命中已注册 dom-id，`unmapped` / `noImpl` 均为空。
- 导航契约：`InkPageDomIds` 共 **87** 个 dom-id，全部在 `MainUIManager.RegisterInkPages` 注册工厂（含跨页直达动作与兼容别名）。
- 复跑：`node Tools/ui-fidelity-audit.mjs`。本次同时修正工具两处失配：`RegisterPage` 第三个 `InkPageFrame` 参数导致注册表零命中；三条与 dom-id 不同名的页面映射。

### 2.1 本轮精简：与客户端现有页面高度重合而删除的设计稿

| 删除的设计稿 | 原因 | 客户端承接页面 |
| --- | --- | --- |
| `menu-char-attributes.html` | 角色属性 V1，与 V2/角色面板并存 | `CharacterPanelPage`（`nav-character-v2` / `nav-character-panel` / `nav-inventory` 别名） |
| `menu-char-attributes-v2.html` | 同上，V2 已并入角色面板 | 同上 |
| `menu-equipment.html` | 装备/纸娃娃已在角色面板与装备强化内实现 | `CharacterPanelPage` + `nav-equipment-enhance` |
| `menu-personal-info.html` | 个人信息卡已并入角色面板顶栏 | `CharacterPanelPage` |
| `menu-shop.html` | 商店只有一套实现（社交商城为别名） | `MenuShopPage`（`nav-shop` / `nav-social-shop`） |
| `qte.html` | QTE 圆环由战斗 HUD 内的 `QtePage` 承载，非独立界面 | `qte` |

> 删除只针对设计稿目录；客户端页面与导航别名保持原样，不影响既有入口。

### 2.2 文件名与 dom-id 不同名的页面（已落地，审计按别名映射）

| 设计稿 | dom-id |
| --- | --- |
| `menu-hub.html` | `hub-root` |
| `cc-face-customize.html` | `cc-face-sculpt` |
| `cc-naming.html` | `cc-name` |
| `shop-rare-items.html` | `nav-shop-rare` |

### 2.3 复核时目录内已不存在的 7 页（删除未提交，客户端实现保留）

| 已删除的设计稿 | 客户端承接页面 |
| --- | --- |
| `combat-hud.html` | `CombatHudPage`（`combat-hud`） |
| `combat-hud-v2.html` | `CombatHudV2Page`（`combat-hud-v2`） |
| `guide-action.html` | `GuideActionPage`（`guide-action`） |
| `guide-hud.html` | `GuideHudPage`（`guide-hud`） |
| `guide-martial.html` | `GuideMartialPage`（`guide-martial`） |
| `settings.html` | `SettingsPage`（`nav-settings`） |
| `settings-audio.html` | `SettingsAudioPage`（`nav-settings-audio`） |

> 这 7 页在复跑审计时已不在 `hundun-yy-ui/pages`，因此不再计入 44 页的覆盖率表；客户端对应页面与注册入口未动。

### 2.4 抽样复核：4 个低覆盖页面（2026-12-06）

| 设计稿 / 页面 | 复核结论 | 依据 |
| --- | --- | --- |
| `menu-quests.html` → `MenuQuestsPage` | **仅 mock 文案差异，无缺界面** | 卷宗列表/标签页/详情/目标/奖励/委托信息全部已实现；缺失文案是设计稿任务名与剧情，运行时由 `QuestClientService` 的服务端任务替换（等级/区域/难度协议没有的字段显示“—”，不编造）。 |
| `multiplayer.html` → `MultiplayerPage` | **仅 mock 数据差异，无缺界面** | 模式栏、匹配横幅、筛选栏、房间表、页脚全部已实现；缺失文案是区服/房主/模式名/匹配 meta 示例值。房间表为空时给“暂无房间 · 大厅服务尚未开放”，匹配/模式/加载更多按钮因队列与大厅服务未接而显式禁用，不做假切换。 |
| `menu-mail.html` → `SocialMailPage` | **UI 完整，差的是邮件协议数据** | 标题栏、检索框、分类 Tab、分组列表、三栏详情、赏赐明细、附件栏、领取/回复/转发/删除全部已建；`mails` 已置空，列表给“收件箱为空 · 邮件服务尚未接入服务端”，详情整块收起。缺失文案是设计稿的 8 封示例信与正文，不是缺控件。 |
| `settings.html` → `SettingsPage` | **真缺界面，本轮已补** | 设计稿有、客户端原先没有的控件：`阴影质量`（下拉）、`抗锯齿`（开关）、`自动隐藏UI`（开关）、`搜索设置项`（输入框 + 当前分类行过滤重排）。前三项分别落到 `GameSettings.ShadowQuality` / `AntiAliasing` 与 `GameConfigurationService`（`AutoHideUI`）；画面页改为设计稿的双列网格以容纳新增项。`settings.html` 在本轮复跑前已被删除，故不再出现在 §3 表中；客户端页面保留并通过编译。 |

> 验证口径：本轮以设计稿结构与页面实现逐项比对，并完成 `dotnet build ... Editor.Windows.Debug`（0 error）。未在 Flax PIE 中实机点开这四页做截图走查。
> 设计库索引 `hundun-yy-ui/index.html` 已同步为 **44 页 / 6 分类**（移除已删除页面与空分类，卡片的文件全部存在）。

## 3. 设计稿 → 实现 映射与覆盖率

当前目录实况：**44** 页（2026-12-06 复跑）。

| 设计稿 | dom-id | 实现文件 | 全局文案覆盖 | 缺失 |
| --- | --- | --- | --- | --- |
| menu-mail.html | nav-mail | HundunWorld/Source/Game/UI/Ink/Pages/Social/SocialMailPage.cs | 35% | 44 |
| cc-face-customize.html | cc-face-sculpt | HundunWorld/Source/Game/UI/Ink/Pages/CharacterCreation/CcCreationPages.cs | 42% | 11 |
| cc-naming.html | cc-name | HundunWorld/Source/Game/UI/Ink/Pages/CharacterCreation/CcCreationPages.cs | 47% | 9 |
| popup-martial-detail.html | popup-martial-detail | HundunWorld/Source/Game/UI/Ink/Pages/PopupPages.cs | 55% | 25 |
| menu-quests.html | nav-quests | HundunWorld/Source/Game/UI/Ink/Pages/MenuQuestsPage.cs | 67% | 22 |
| multiplayer.html | nav-multiplayer | HundunWorld/Source/Game/UI/Ink/Pages/Multiplayer/MultiplayerPage.cs | 68% | 16 |
| acupoint.html | acupoint | HundunWorld/Source/Game/UI/Ink/Pages/Combat/AcupointPage.cs | 72% | 8 |
| menu-battle-prep.html | nav-battle-prep | HundunWorld/Source/Game/UI/Ink/Pages/Combat/MenuBattlePrepPage.cs | 76% | 15 |
| menu-team.html | nav-team | HundunWorld/Source/Game/UI/Ink/Pages/Team/TeamRosterPage.cs | 77% | 11 |
| menu-casual-mode.html | nav-casual-mode | HundunWorld/Source/Game/UI/Ink/Pages/Casual/MenuCasualModePage.cs | 82% | 13 |
| shop-rare-items.html | nav-shop-rare | HundunWorld/Source/Game/UI/Ink/Pages/Shop/ShopRareItemsPage.cs | 87% | 9 |
| menu-activities.html | nav-activities | HundunWorld/Source/Game/UI/Ink/Pages/Activities/ActivityHubPage.cs | 89% | 6 |
| photo-mode.html | nav-photo-mode | HundunWorld/Source/Game/UI/Ink/Pages/PhotoMode/PhotoModePage.cs | 92% | 2 |
| menu-time.html | nav-time | HundunWorld/Source/Game/UI/Ink/Pages/Time/MenuTimePage.cs | 93% | 4 |
| menu-gacha.html | nav-gacha | HundunWorld/Source/Game/UI/Ink/Pages/Gacha/MenuGachaPage.cs | 96% | 2 |
| menu-martial-record.html | nav-martial-record | HundunWorld/Source/Game/UI/Ink/Pages/MartialRecord/MenuMartialRecordPage.cs | 96% | 2 |
| menu-sect.html | nav-sect | HundunWorld/Source/Game/UI/Ink/Pages/Sect/MenuSectPage.cs | 97% | 3 |
| menu-battle-pass.html | nav-battle-pass | HundunWorld/Source/Game/UI/Ink/Pages/BattlePass/MenuBattlePassPage.cs | 98% | 2 |
| menu-livelihood.html | nav-livelihood | HundunWorld/Source/Game/UI/Ink/Pages/Livelihood/MenuLivelihoodPage.cs | 98% | 1 |
| popup-martial-arts.html | popup-martial-arts | HundunWorld/Source/Game/UI/Ink/Pages/PopupPages.cs | 98% | 1 |
| menu-hub.html | hub-root | HundunWorld/Source/Game/UI/Ink/Pages/MenuHubPage.cs | 99% | 1 |
| chapter-transition.html | chapter-transition | HundunWorld/Source/Game/UI/Ink/Pages/ChapterTransition/ChapterTransitionPage.cs | 100% | 0 |
| death-screen.html | death-screen | HundunWorld/Source/Game/UI/Ink/Pages/Combat/DeathScreenPage.cs | 100% | 0 |
| dialogue-confirm.html | dialogue-confirm | HundunWorld/Source/Game/UI/Ink/Pages/Social/DialogueConfirmPage.cs | 100% | 0 |
| element-vision.html | nav-element-vision | HundunWorld/Source/Game/UI/Ink/Pages/ElementVision/ElementVisionPage.cs | 100% | 0 |
| ink-anim-ref-1.html | ink-anim-ref-1 | HundunWorld/Source/Game/UI/Ink/Pages/InkAnim/InkAnimationRefPages.cs | 100% | 0 |
| ink-anim-ref-2.html | ink-anim-ref-2 | HundunWorld/Source/Game/UI/Ink/Pages/InkAnim/InkAnimationRefPages.cs | 100% | 0 |
| loading-1.html | loading-1 | HundunWorld/Source/Game/UI/Ink/Pages/LoadingPages.cs | 100% | 0 |
| loading-2.html | loading-2 | HundunWorld/Source/Game/UI/Ink/Pages/LoadingPages.cs | 100% | 0 |
| menu-appearance.html | nav-appearance | HundunWorld/Source/Game/UI/Ink/Pages/Appearance/MenuAppearancePage.cs | 100% | 0 |
| menu-bestiary.html | nav-bestiary | HundunWorld/Source/Game/UI/Ink/Pages/Bestiary/CollectionWorkbenchPage.cs | 100% | 0 |
| mini-game-complete.html | mini-game-complete | HundunWorld/Source/Game/UI/Ink/Pages/MiniGameCompletePage.cs | 100% | 0 |
| popup-bestiary-side.html | popup-bestiary-side | HundunWorld/Source/Game/UI/Ink/Pages/PopupPages.cs | 100% | 0 |
| popup-guide-side.html | popup-guide-side | HundunWorld/Source/Game/UI/Ink/Pages/PopupPages.cs | 100% | 0 |
| popup-item-acquired.html | popup-item-acquired | HundunWorld/Source/Game/UI/Ink/Pages/PopupPages.cs | 100% | 0 |
| popup-message.html | popup-message | HundunWorld/Source/Game/UI/Ink/Pages/PopupPages.cs | 100% | 0 |
| popup-skill-realization.html | popup-skill-realization | HundunWorld/Source/Game/UI/Ink/Pages/PopupPages.cs | 100% | 0 |
| popup-verification.html | popup-verification | HundunWorld/Source/Game/UI/Ink/Pages/PopupPages.cs | 100% | 0 |
| reward-achievement.html | reward-achievement | HundunWorld/Source/Game/UI/Ink/Pages/RewardPages.cs | 100% | 0 |
| reward-congratulations.html | reward-congratulations | HundunWorld/Source/Game/UI/Ink/Pages/RewardPages.cs | 100% | 0 |
| reward-level-up.html | reward-level-up | HundunWorld/Source/Game/UI/Ink/Pages/Reward/RewardLevelUpPage.cs | 100% | 0 |
| reward-map-unlock.html | reward-map-unlock | HundunWorld/Source/Game/UI/Ink/Pages/RewardPages.cs | 100% | 0 |
| reward-quest-complete.html | reward-quest-complete | HundunWorld/Source/Game/UI/Ink/Pages/RewardPages.cs | 100% | 0 |
| reward-teleport-unlock.html | reward-teleport-unlock | HundunWorld/Source/Game/UI/Ink/Pages/RewardPages.cs | 100% | 0 |

## 4. 本轮新增/重写的关键文件

| 文件 | 说明 |
| --- | --- |
| `Source/Game/UI/Ink/Data/InkAnimationSpecs.cs` | 水墨动画规格数据（晕染 Spread 2.4s / 笔触 Brush 2.0s，含分镜标注、技术参数、时间轴阶段） |
| `Source/Game/UI/Ink/Pages/InkAnim/InkAnimationRefPages.cs` | 分镜参考页 01/02：标题栏 + 分镜标注 + 宣纸实时动画预览 + 技术参数面板 + 可点击时间轴 |
| `Source/Game/UI/Ink/InkPageRouter.cs` | 新增 `InkAnimRefSpread` / `InkAnimRefBrush` 两个 dom-id 常量 |
| `Source/Game/UI/MainUIManager.cs` | 注册两页工厂；接通设置页 `NavigationRequested`；加载页 2 改为「点击继续」出口；接通 QTE→点穴经络、引导侧弹窗→上一步 |
| `Tools/ui-fidelity-audit.mjs` | 设计落地保真度审计工具（可复跑） |

## 5. 已知有意偏差

- **登录 / 角色属性 / 背包 / 装备**：按项目要求视为已完成微调，不在本轮审计整改范围内。
- **静态 mock 数据**：设计稿中的示例数据（角色名、数值、邮件正文等）按稿落地为初值；运行时若已接入真实数据源（如角色属性组件、`GameConfigurationService`），以真实数据覆盖 mock。
- **不可字面量等价项**：CSS 的 `blur()`/`mix-blend-mode`/`letter-spacing`/`svg 图标` 以引擎侧近似实现（径向渐变分层、矢量绘制、字体字号），不作为审计缺失项。

## 6. 复跑方式

```powershell
cd C:\Works\GitHubProjects\HundunWorld
node Tools/ui-fidelity-audit.mjs                      # 生成审计报告
node -e "const j=require('./Tools/reports/ui-fidelity-audit.json');console.log(j.rows.filter(r=>r.globalMissing.length).map(r=>r.design+': '+r.globalMissing.length).join('\n'))"
cd HundunWorld; dotnet build Source/Game.csproj -v:q  # 编译验证
```
