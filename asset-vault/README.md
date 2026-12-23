# 混沌资产库 · Hundun Asset Vault

面向 HundunWorld 的游戏资产管理网站：把分散在不同物理位置（磁盘目录、其他项目目录、网络共享）的游戏资产统一编目，支持按类型检索、内容预览、**SHA-256 版本链**与 **Git 提交历史**双轨追溯。

- 零第三方依赖：Node.js 内置 `http` + `node:sqlite`，不需要 `npm install`
- 只读扫描：只读取磁盘文件，绝不修改、移动或删除任何游戏资产
- 本地服务：默认只监听 `127.0.0.1:4600`，数据落在 `asset-vault/data/asset-vault.db`

## 快速开始

要求：Node.js ≥ 22.5（已在 v24.13 实测）

```powershell
cd C:\Works\GitHubProjects\HundunWorld\asset-vault
npm start
# 打开 http://127.0.0.1:4600
```

首次启动会自动为默认物理位置建立基线索引（约 1.6 GB / 1242 个文件，数秒完成）。之后再启动直接读取已有索引。

可选环境变量：

| 变量 | 默认值 | 说明 |
| --- | --- | --- |
| `PORT` | `4600` | 服务端口 |
| `HOST` | `127.0.0.1` | 设为 `0.0.0.0` 可供局域网访问（无鉴权，请自行评估） |
| `ASSET_VAULT_DATA` | `asset-vault/data` | SQLite 数据库与日志目录 |

想重建索引：停止服务后删除 `data/asset-vault.db*`，再次启动即可。

## 默认收录的物理位置

数据库为空时，仅当目录真实存在才会写入以下位置：

| 名称 | 物理地址 | 实测规模 |
| --- | --- | --- |
| 混沌世界 · 游戏内容 | `HundunWorld/Content` | 992 个文件 · 1.37 GB |
| MetaHuman 插件内容 | `HundunWorld/Plugins/MetaHuman/Content` | 18 个文件 · 90.8 MB |
| 混沌世界 · 设计文档 | `docs` | 232 个文件 · 24.6 MB |

在「存储位置」页面可以继续添加任意真实存在的目录（例如 `D:\Projects\OtherGame\Content`、`\\NAS\assets\tex`），填写显示名称与所属项目即可；相对路径会基于工作区根目录解析。不存在的路径会被明确拒绝。

## 页面导览

- **总览**：资产总数/体积/版本数/位置数、分类环形图、各物理位置占比、最近增量变更、Git 仓库动态与扫描记录。
- **资产库**：关键词搜索（名称/路径/引擎类型）、14 个分类快捷筛选、按物理位置/在库状态/排序筛选、列表与卡片两种视图、分页。
- **资产详情**：物理地址与哈希、内容预览（图片 / Markdown 渲染 / 纯文本 / Flax 二进制类型头与引用 / 二进制信息）、版本链、Git 提交历史与工作区状态、**版本对比**（文本行级 diff，可展开折叠的未变更行；二进制对比哈希与体积）、版本快照预览、复制路径、下载、在资源管理器中显示。
- **变更记录**：按新增/修改/删除/恢复筛选，查看每次扫描产生的变更、版本号与大小变化；默认只看增量变更，可勾选「包含基线收录」。
- **存储位置**：物理位置卡片（在线状态、资产数、占用、版本数、最近扫描摘要）、单点/全部扫描、添加/编辑/停用/移除（移除仅清理索引，不动磁盘文件）。

## 资产分类

引擎 `.flax`（以及带 CFWF 头的序列化资产）会解析文件头中的 `FlaxEngine.*` 类型，再按下表归类；其余按扩展名与路径规则归类：

| 分类 | 典型来源 |
| --- | --- |
| 3D 模型 | `SkinnedModel`、`.fbx/.glb/.obj/.blend…` |
| 静态网格体 | `Model`、`StaticModel`、`Mesh` |
| 骨骼动画 | `AnimationGraph`、`Animation`、`Skeleton`、`GASP` 目录下的烘焙数据、`.anim/.bvh` |
| 材质 | `Material`、`MaterialInstance`、`.mat` |
| 贴图 | `Texture`、`Texture2D`、`CubeTexture`、`.png/.tga/.dds/.exr…` |
| 粒子特效 | `ParticleSystem`、`ParticleEmitter`、`.vfx/.particle…` |
| 预制体 / 场景 | `Prefab`、`Scene`、`.prefab/.scene` |
| 设计方案 / 技术文档 | `.md/.txt/.docx/.pdf…`（路径或文件名含 `设计/方案/design/plan/策划/概念/gdd…` 归为设计方案，其余为技术文档） |
| 数据配置 | `JsonAsset`、`RawDataAsset`、`.json/.pcgspec/.yaml/.csv…` |
| 音频 / 字体 / 其他 | `AudioClip`、`FontAsset`、其余未识别类型 |

当前真实索引分布：3D 模型 260、静态网格体 21、骨骼动画 317、材质 55、贴图 152、粒子特效 3、预制体 60、场景 7、数据配置 172、音频 1、字体 10、设计方案 57、技术文档 92、其他 35。

## 版本追溯机制

**1. 哈希快照（本地版本链）**

1. 扫描先递归枚举文件（自动跳过 `.git`、`node_modules`、`bin`、`obj`、`Binaries`、`Cache`、`Saved` 等干扰目录）。
2. 文件的大小与修改时间未变时复用上次结果；否则计算 SHA-256。内容哈希不变不产生新版本。
3. 新文件 → 建立 `v1`；哈希变化 → 生成 `vN+1` 并写入变更记录（`modified`）。
4. 物理文件消失 → 资产标记为 `removed`，保留全部历史版本；重新出现且内容一致 → 恢复为 `restored`；内容不同 → 生成新版本。
5. 每个位置第一次扫描记为「基线扫描」，基线收录的条目不算增量变更。之后每次增量扫描都会生成一条扫描记录与对应的变更条目。

文本类文件（`.md/.mdx/.txt/.json/.jsonc/.pcgspec/.pcgscene/.yml/.yaml/.xml/.csv/.ini/.cfg/.toml/.py/.js/.mjs/.css/.html/.shader/.hlsl/.glsl/.wgsl`，≤ 512 KB）的新版本会同时保存文本快照，因此支持：

- 任意两个版本之间的行级 diff 与旧版本快照预览；
- 二进制资产（模型、贴图、`.flax` 等）对比 SHA-256、文件体积、修改时间与版本说明。

**2. Git 历史关联**

- 当物理位置位于 Git 仓库内时，资产详情实时读取 `git log --follow --name-status` 与该文件的 `git status --porcelain`，展示分支、工作区状态（未追踪/已修改/已暂存等）、提交哈希、作者、时间与提交说明；未提交的改动由本地版本链兜底。
- 不在 Git 仓库中的位置会明确提示「仅由本地哈希快照追踪」。
- 总览页展示主仓库最近的提交。

## 目录结构

```
asset-vault/
├─ server.mjs            # HTTP 服务、REST API、静态资源、扫描队列
├─ lib/
│  ├─ db.mjs             # node:sqlite 结构与语句、默认位置种子
│  ├─ scanner.mjs        # 递归枚举、SHA-256、版本/变更写入、Flax 头解析
│  ├─ classify.mjs       # 资产分类映射
│  ├─ git.mjs            # Git 仓库定位、提交历史、工作区状态
│  ├─ markdown.mjs       # 服务端 Markdown 渲染（先转义再转换，防 XSS）
│  └─ diff.mjs           # 精简公共前后缀 + LCS 行级差异
├─ public/               # 无构建步骤的前端 SPA（index.html / app.js / styles.css）
├─ data/                 # 运行时生成：asset-vault.db、server.log（已 gitignore）
└─ package.json
```

## REST API

| 方法 | 路径 | 说明 |
| --- | --- | --- |
| GET | `/api/meta` | 分类字典、工作区根路径 |
| GET | `/api/overview` | 总览统计、最近变更、扫描与 Git 动态 |
| GET | `/api/assets` | 列表；参数 `q/category/rootId/status/ext/sort/page/pageSize` |
| GET | `/api/assets/:id` | 详情 + 版本列表（不含快照正文） |
| GET | `/api/assets/:id/preview` | 内容预览（markdown html / text / image / flax / binary / missing） |
| GET | `/api/assets/:id/raw` | 图片内联流 |
| GET | `/api/assets/:id/download` | 附件下载 |
| GET | `/api/assets/:id/compare?from=v&to=v` | 版本对比（文本 diff 或元数据） |
| GET | `/api/assets/:id/git` | Git 状态与提交历史 |
| GET | `/api/versions/:vid/preview` | 版本文本快照预览 |
| GET | `/api/changes` | 变更记录；参数 `type/rootId/q/includeBaseline/page/pageSize` |
| GET | `/api/scans` | 扫描记录 |
| GET / POST | `/api/roots` | 位置列表 / 添加位置（添加后自动扫描） |
| PATCH / DELETE | `/api/roots/:id` | 编辑、启停 / 移除位置（仅清理索引） |
| POST | `/api/scan` | 触发扫描：`{}` 全部启用位置，`{rootId}` 指定位置 |
| GET | `/api/scan/status` | 扫描进度与最近结果（前端轮询） |
| POST | `/api/assets/:id/reveal` | 在资源管理器中定位文件 |

## 说明与边界

- 预览无法在浏览器中还原 Flax 二进制资产的外观，仅展示类型头、引用类型与版本元数据；需要查看外观请使用「在资源管理器中显示」或用 Flax 编辑器打开。
- 版本判定基于「大小 + 修改时间」缓存与 SHA-256 内容哈希；若文件被修改后又恢复原内容，不会产生新版本（哈希一致）。
- 移除存储位置会从索引中删除该位置下的资产、版本与变更记录，但**不会删除磁盘上的任何文件**。
- 服务无登录鉴权，默认仅绑定本机；需要团队访问时请通过 `HOST=0.0.0.0` 在内网使用，并自行加一层反向代理鉴权。
