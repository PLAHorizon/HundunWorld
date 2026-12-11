// PCG 插件 - 场景导演（把一份场景文档落到真实场景里）
// 属于 FlaxEngine PCG 插件。见 docs/PCG_DUAL_MODE_AUDIT_2026-12-02.md §6。

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FlaxEngine;
using PCG.Execution;
using PCG.Graph;
using PCG.Live;

namespace PCG.Runtime
{
    /// <summary>一份场景文档是从哪条通道来的。审计里要能分清"设计期"与"线上"。</summary>
    public enum PCGSceneOrigin
    {
        /// <summary>工程里的文件（开发期）。</summary>
        Project = 0,

        /// <summary>运行中掉在热更目录里的文件（运维/联调）。</summary>
        Live = 1,

        /// <summary>网络推送（GM）。</summary>
        Remote = 2,

        /// <summary>回滚到上一版。</summary>
        Rollback = 3,
    }

    /// <summary>场景文档的文件位置约定，与图表/描述文件那两层同一个形状。</summary>
    public static class PCGSceneFile
    {
        /// <summary>工程里的文档目录（相对 Content）。</summary>
        public const string ScenesFolder = "PCG/Scenes";

        /// <summary>文档扩展名。</summary>
        public const string Extension = ".pcgscene";

        /// <summary>新文档默认落在这个目录。</summary>
        public static string DefaultFolder()
        {
            string content = ProjectContentFolder();
            return string.IsNullOrEmpty(content) ? ScenesFolder : Path.Combine(content, ScenesFolder);
        }

        /// <summary>把裸名或相对路径变成完整路径。</summary>
        public static string ResolvePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return string.Empty;

            string trimmed = path.Trim();
            string resolved;

            if (Path.IsPathRooted(trimmed))
            {
                resolved = trimmed;
            }
            else if (trimmed.IndexOf('/') >= 0 || trimmed.IndexOf('\\') >= 0)
            {
                string content = ProjectContentFolder();
                resolved = string.IsNullOrEmpty(content) ? trimmed : Path.Combine(content, trimmed);
            }
            else
            {
                resolved = Path.Combine(DefaultFolder(), trimmed);
            }

            try
            {
                resolved = Path.GetFullPath(resolved);
            }
            catch (Exception)
            {
                // 非法路径在用它的时候报，不在这里报。
            }

            return resolved.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)
                ? resolved
                : resolved + Extension;
        }

        /// <summary>读一份文档文本；读不到时给出试过的路径。</summary>
        public static bool TryRead(string path, out string json, out string error)
        {
            json = null;
            error = null;

            // 与图文件同一套定位规则：打包后没有工程 Content，文档可能被镜像到 Data/PCG/Scenes
            // 或落在可执行文件目录旁，只认 Content 会把"文件在包里"当成"文件不存在"。
            var candidates = PCGContentSearch.Candidates(path, Extension, ScenesFolder);

            for (int i = 0; i < candidates.Count; i++)
            {
                if (!File.Exists(candidates[i]))
                    continue;

                try
                {
                    json = File.ReadAllText(candidates[i], Encoding.UTF8);
                    return true;
                }
                catch (Exception ex)
                {
                    error = $"读不了场景文档 '{candidates[i]}'：{ex.GetType().Name}: {ex.Message}";
                    return false;
                }
            }

            error = $"找不到场景文档 '{path}'（试过 {candidates.Count} 处：{string.Join(", ", candidates)}）。" +
                    $"新文档应放在 {DefaultFolder()}。";
            return false;
        }

        /// <summary>运行期热更目录：发布后的客户端没有工程 Content，这里走 Saved。</summary>
        public static string LiveFolder()
        {
            try
            {
                string project = Globals.ProjectFolder;
                return string.IsNullOrEmpty(project)
                    ? string.Empty
                    : Path.Combine(project, "Saved", "PCG", "Live");
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        private static string ProjectContentFolder()
        {
            try
            {
                return Globals.ProjectContentFolder;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }
    }

    /// <summary>
    /// 场景导演：把一份 <see cref="PCGSceneDoc"/> 变成场景里的若干 <see cref="PCGVolume"/>，并在文档变化时**只动变的那部分**。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>它补的是哪一格。</b>开发期是一个体积一个体积手摆，发布后 GM 想改一片林子只能改代码重发版。
    /// 中间缺的从来不是"生成能力"（生成早就能跑），而是一份可传输、可比较、可审计的描述，
    /// 以及一个"把它落到场景里"的执行者。这个类就是那个执行者，而它是**通道无关**的：
    /// 工程文件、热更目录、GM 推送都只是同一份文档的不同来路。
    /// </para>
    /// <para>
    /// <b>未变的东西一定不动。</b>一步都不做的推送必须真的什么都不做——不重编、不重生成、不重建 Actor。
    /// 这条比"能更新"更重要：线上一次无谓的全量重生成就是一片区域瞬间空掉再长回来，
    /// 而目击者会把它报成"GM 一操作世界就消失了一下"。
    /// </para>
    /// <para>
    /// <b>回滚 = 重新落地上一版，而不是撤销 Actor 操作。</b>生成是确定性的（同样的文档、同样的种子得到同样的产出），
    /// 所以"回到上一版"就是"把上一版再应用一次"。这比记一份反向操作账本可靠得多——
    /// 账本会随代码演进失配，而文档永远是可重放的输入。
    /// </para>
    /// </remarks>
#if FLAX_EDITOR
    [ActorContextMenu("New/PCG/PCG Scene")]
#endif
    public class PCGSceneDirector : Actor
    {
        /// <summary>由本导演创建的体积都带这个名字前缀；所有权因此是结构性的。</summary>
        public const string AreaActorPrefix = "PCG_Area_";

        /// <summary>默认最多回滚到几版之前。</summary>
        public const int MaxHistory = 8;

        /// <summary>开发期：工程里的文档名（裸名会去 Content/PCG/Scenes 下找）。</summary>
        [Tooltip("工程里的场景文档名（裸名去 Content/PCG/Scenes 下找）。空着表示这个导演不自动加载。")]
        public string ScenePath;

        /// <summary>启动时自动落地工程文档（由驱动组件调用）。</summary>
        [Tooltip("启动时自动把工程文档落地一次。")]
        public bool ApplyOnStart = true;

        /// <summary>
        /// 允许运行期更新（热更目录与网络推送）。
        /// </summary>
        /// <remarks>
        /// 发布版默认开着——这正是"发布后 GM 实时更新"要的能力；但把它当开关留着，
        /// 于是单机打包、回放取证这类"世界必须一动不动"的场合可以关掉它，
        /// 而不必改代码。
        /// </remarks>
        [Tooltip("允许运行期落地新文档（热更目录 / GM 推送）。关掉后只认工程文件。")]
        public bool AllowLiveUpdates = true;

        /// <summary>一次落地里最多生成几个区域；其余排队等 <see cref="ProcessPending"/>。</summary>
        /// <remarks>
        /// 生成是同步的：一次推送里二十个区域若全在同一帧跑完，客户端会卡住一整秒。
        /// 排队让"这一帧做四块、下几帧做完剩下的"成为默认行为，而排队**不丢东西**。
        /// </remarks>
        [Tooltip("一次落地最多同步生成几个区域；0 = 一次做完（会卡帧）。剩下的排队等驱动逐帧消化。")]
        public int MaxGenerationsPerApply = 4;

        /// <summary>把每一步都打进日志（排障时开）。</summary>
        [Tooltip("逐步打印落地细节。")]
        public bool Verbose;

        /// <summary>
        /// 流式区域跟随哪个 Actor（通常是本地玩家）。
        /// </summary>
        /// <remarks>
        /// 文档里能写"窗口多大"，但写不出"跟着谁"——那是一个运行期对象引用，不是数据。
        /// 留空时流式窗口停在文档给的 <see cref="PCGSceneStreaming.Center"/> 上，
        /// 于是"生成了一块但不跟着人走"，看起来像没生效。游戏侧应在玩家生成后把它指过来。
        /// </remarks>
        [Tooltip("流式区域跟随哪个 Actor（通常是本地玩家）。留空则窗口停在文档给的中心。")]
        public Actor StreamFollowActor;

        [NoSerialize] private readonly Dictionary<string, PCGVolume> _volumes = new Dictionary<string, PCGVolume>(StringComparer.Ordinal);
        [NoSerialize] private readonly List<PCGSceneDoc> _history = new List<PCGSceneDoc>(4);
        [NoSerialize] private readonly List<string> _pendingAreas = new List<string>(8);
        [NoSerialize] private readonly HashSet<Guid> _dying = new HashSet<Guid>();
        // 场景文档自己上次写进每个体积的参数名：重放文档时只有这些名字允许被改或撤掉。
        [NoSerialize] private readonly Dictionary<Guid, string[]> _authoredParameters = new Dictionary<Guid, string[]>();
        [NoSerialize] private bool _busy;
        [NoSerialize] private string _liveSignature;

        /// <summary>
        /// 别的参数写入者的归属查询：返回 true 的名字，导演重放文档时不覆盖现有值。
        /// </summary>
        /// <remarks>
        /// 插件不能反向引用游戏层，所以天气桥在启动时把"哪些名字归它"挂上来
        /// （见 <c>RegionWeatherPcgBridge.OnStart</c>）。为 null 时导演只按自己的历史归属判断。
        /// </remarks>
        public static Func<PCGVolume, string, bool> ExternalParameterOwner;

        /// <summary>当前已落地的那版文档，或 null。</summary>
        public PCGSceneDoc Current { get; private set; }

        /// <summary>落地审计（有界，最新在前）。</summary>
        public PCGSceneAuditLog Audit { get; } = new PCGSceneAuditLog();

        /// <summary>是否正在落地（落地过程中拒绝重入）。</summary>
        public bool IsBusy => _busy;

        /// <summary>还有几个区域排在生成队列里。</summary>
        public int PendingCount => _pendingAreas.Count;

        /// <summary>一行话描述当前状态（编辑器标签、GM 回显都能直接用）。</summary>
        public string Status { get; private set; } = "未落地任何场景文档";

        /// <summary>本导演名下的体积（按区域 id）。</summary>
        public IReadOnlyDictionary<string, PCGVolume> Volumes => _volumes;

        /// <summary>读工程里的文档并落地（开发期入口）。</summary>
        public bool ApplyFromProject(out string error)
        {
            if (!PCGSceneFile.TryRead(ScenePath, out string json, out error))
            {
                Record(0, PCGSceneOutcome.Rejected, PCGSceneOrigin.Project, string.Empty, string.Empty, 0, null, error);
                return false;
            }

            return ApplyDocument(json, PCGSceneOrigin.Project, string.Empty, out error);
        }

        /// <summary>
        /// 落地一份文档文本。
        /// </summary>
        /// <param name="json">文档 JSON（工程文件、热更文件、GM 推送都是它）。</param>
        /// <param name="origin">来路，只影响审计与开关判定。</param>
        /// <param name="authenticatedOperator">
        /// 传输层认定的操作者。**传了它就以它为准**：文档里的 Operator 是自报的，不能当身份。
        /// </param>
        /// <param name="error">失败原因（成功时为 null）。</param>
        public bool ApplyDocument(string json, PCGSceneOrigin origin, string authenticatedOperator, out string error)
        {
            return ApplyInternal(json, origin, authenticatedOperator, false, true, out error);
        }

        /// <summary>
        /// 落地一个区域的图层文档（只动 <c>r{regionId}_</c> 前缀的体积）。
        /// <para>
        /// 与 <see cref="ApplyDocument"/> 的区别只有一处、但很关键：计划只比较<b>本区子集</b>。
        /// 否则整份世界文档里没有的那些体积会被判成 Remove——一次区域提交就会把别的区的林子删掉。
        /// </para>
        /// </summary>
        /// <param name="json">只含本区图层的场景文档（客户端按 <c>Layers[]</c> 适配出来）。</param>
        /// <param name="regionId">区域键，用来生成 <c>r{regionId}_</c> 前缀。</param>
        public bool ApplyRegionDocument(string json, long regionId, PCGSceneOrigin origin,
                                        string authenticatedOperator, out string error)
        {
            error = null;

            if (_busy)
            {
                error = "上一次落地还没结束（重入被拒）。";
                return false;
            }

            if (origin != PCGSceneOrigin.Project && origin != PCGSceneOrigin.Rollback && !AllowLiveUpdates)
            {
                error = "这个导演关掉了运行期更新（AllowLiveUpdates = false）。";
                Record(0, PCGSceneOutcome.Rejected, origin, authenticatedOperator, string.Empty, 0, null, error);
                return false;
            }

            if (!PCGSceneDocJson.TryParse(json, out var doc, out error))
            {
                Record(0, PCGSceneOutcome.Rejected, origin, authenticatedOperator, string.Empty, 0, null, error);
                return false;
            }

            if (!doc.VerifyChecksum(out string checksumNote) &&
                origin != PCGSceneOrigin.Project && origin != PCGSceneOrigin.Rollback)
            {
                error = checksumNote;
                Record(doc.Revision, PCGSceneOutcome.Rejected, origin, authenticatedOperator,
                       doc.Checksum, doc.Areas?.Length ?? 0, null, error);
                return false;
            }

            string prefix = AreaPrefix(regionId);

            // 前缀外的区域直接拒：这是"区域文档"与"整场景文档"混淆时最该早点炸掉的地方。
            if (doc.Areas != null)
            {
                for (int i = 0; i < doc.Areas.Length; i++)
                {
                    var area = doc.Areas[i];
                    if (area == null || string.IsNullOrEmpty(area.Id))
                        continue;

                    if (!area.Id.StartsWith(prefix, StringComparison.Ordinal))
                    {
                        error = $"区域文档里出现不属于本区的图层 '{area.Id}'（前缀应为 {prefix}）。";
                        Record(doc.Revision, PCGSceneOutcome.Rejected, origin, authenticatedOperator,
                               doc.Checksum, doc.Areas.Length, null, error);
                        return false;
                    }
                }
            }

            var currentScoped = new PCGSceneDoc
            {
                Revision = Current?.Revision ?? 0,
                Graphs = Current?.Graphs ?? Array.Empty<PCGSceneGraph>(),
                Areas = FilterAreas(Current?.Areas, prefix),
            };

            var plan = PCGScenePlan.Build(currentScoped, doc, out error);
            if (plan == null)
            {
                Record(doc.Revision, PCGSceneOutcome.Rejected, origin, authenticatedOperator,
                       doc.Checksum, doc.Areas?.Length ?? 0, null, error);
                return false;
            }

            if (!PreflightGraphs(doc, out error))
            {
                Record(doc.Revision, PCGSceneOutcome.Rejected, origin, authenticatedOperator,
                       doc.Checksum, doc.Areas?.Length ?? 0, null, error);
                return false;
            }

            _busy = true;
            var applyError = new StringBuilder();

            try
            {
                PruneDying();

                for (int i = 0; i < plan.Steps.Length; i++)
                {
                    var step = plan.Steps[i];

                    if (step.Kind == PCGSceneStepKind.Remove)
                    {
                        RemoveArea(step.AreaId);
                        continue;
                    }

                    var volume = EnsureVolume(step.AreaId);
                    if (volume == null)
                    {
                        applyError.Append($"{step.AreaId}: 建不出体积；");
                        continue;
                    }

                    if (!ConfigureVolume(volume, doc, step.Area, out string configureError))
                    {
                        applyError.Append($"{step.AreaId}: {configureError}；");
                        continue;
                    }

                    _pendingAreas.Add(step.AreaId);
                }

                // 合并回整份世界文档：前缀内换成新的一版，前缀外原样保留。
                var merged = new List<PCGSceneArea>(64);

                if (Current?.Areas != null)
                {
                    for (int i = 0; i < Current.Areas.Length; i++)
                    {
                        var area = Current.Areas[i];
                        if (area?.Id != null && area.Id.StartsWith(prefix, StringComparison.Ordinal))
                            continue;

                        merged.Add(area);
                    }
                }

                if (doc.Areas != null)
                    merged.AddRange(doc.Areas);

                var next = Current ?? new PCGSceneDoc();
                next.Areas = merged.ToArray();
                next.Revision = Math.Max(Current?.Revision ?? 0, doc.Revision);
                Current = next;
            }
            catch (Exception ex)
            {
                error = $"区域落地过程中抛异常：{ex.GetType().Name}: {ex.Message}";
                Record(doc.Revision, PCGSceneOutcome.Failed, origin, authenticatedOperator,
                       doc.Checksum, doc.Areas?.Length ?? 0, plan.Summary(), error);

                Debug.LogError($"[PCG] {Name}: {error}\n{ex.StackTrace}");
                return false;
            }
            finally
            {
                _busy = false;
            }

            if (MaxGenerationsPerApply > 0)
                ProcessPending(MaxGenerationsPerApply);

            bool partial = applyError.Length > 0;
            if (partial)
                error = applyError.ToString().TrimEnd('；');

            var outcome = partial ? PCGSceneOutcome.Failed : PCGSceneOutcome.Applied;

            Record(doc.Revision, outcome, origin, authenticatedOperator, doc.Checksum,
                   doc.Areas?.Length ?? 0, partial ? string.Empty : plan.Summary(),
                   partial ? error : plan.Detail());

            Status = DescribeStatus();

            Debug.Log($"[PCG] {Name}: 区域 {regionId} 落地 #{doc.Revision}（{origin}）——{plan.Summary()}" +
                      (partial ? $"；有失败：{error}" : string.Empty));

            return !partial;
        }

        private static string AreaPrefix(long regionId) => "r" + regionId + "_";

        private static PCGSceneArea[] FilterAreas(PCGSceneArea[] areas, string prefix)
        {
            if (areas == null || areas.Length == 0)
                return Array.Empty<PCGSceneArea>();

            var kept = new List<PCGSceneArea>(areas.Length);

            for (int i = 0; i < areas.Length; i++)
            {
                var area = areas[i];
                if (area?.Id != null && area.Id.StartsWith(prefix, StringComparison.Ordinal))
                    kept.Add(area);
            }

            return kept.ToArray();
        }

        /// <summary>回滚到上一版（重新落地它）。</summary>
        public bool Rollback(out string error)
        {
            if (_history.Count == 0)
            {
                error = "没有可回滚的版本（这份导演还没成功落地过任何文档）。";
                Record(Current?.Revision ?? 0, PCGSceneOutcome.Rejected, PCGSceneOrigin.Rollback,
                       string.Empty, string.Empty, 0, null, error);
                return false;
            }

            var previous = _history[_history.Count - 1];
            _history.RemoveAt(_history.Count - 1);

            if (!ApplyInternal(PCGSceneDocJson.ToJson(previous), PCGSceneOrigin.Rollback, string.Empty, true, false, out error))
            {
                // 回滚失败就把那一版放回历史，否则"再试一次"会跳到更早的一版。
                _history.Add(previous);
                return false;
            }

            return true;
        }

        /// <summary>消化排队中的生成，最多 <paramref name="budget"/> 个；返回真正跑了几个。</summary>
        public int ProcessPending(int budget)
        {
            if (_busy || budget <= 0)
                return 0;

            int done = 0;

            while (done < budget && _pendingAreas.Count > 0)
            {
                string id = _pendingAreas[0];
                _pendingAreas.RemoveAt(0);

                if (!_volumes.TryGetValue(id, out var volume) || volume == null)
                    continue;

                try
                {
                    volume.Generate();
                }
                catch (Exception ex)
                {
                    Debug.LogError($"[PCG] {Name}: 区域 '{id}' 生成失败：{ex.GetType().Name}: {ex.Message}");
                }

                done++;

                if (Verbose)
                    Debug.Log($"[PCG] {Name}: 排队区域 '{id}' 已生成（还剩 {_pendingAreas.Count}）。");
            }

            if (done > 0)
                Status = DescribeStatus();

            return done;
        }

        /// <summary>
        /// 给流式区域一个心跳：逐个调 <see cref="PCGVolume.UpdateStreaming"/>。
        /// </summary>
        /// <remarks>
        /// 不这么做的话，文档里写了 `Streaming` 也只是一块**停在原地**的窗口——
        /// 玩家走开之后脚下就没有东西了，而现场第一反应会是"流式坏了"。
        /// 决策仍然在体积里（它需要格子计划、层积压与缓存）；这里只负责"该有人问它了"。
        /// 不流式的体积一次都不碰，所以这圈循环的代价与区域数量成正比、与格子数量无关。
        /// </remarks>
        /// <returns>这一帧有几次请求真的产生了新产出。</returns>
        public int TickStreaming()
        {
            int generated = 0;

            foreach (var pair in _volumes)
            {
                var volume = pair.Value;
                if (volume == null || !volume.Streaming)
                    continue;

                try
                {
                    if (volume.UpdateStreaming())
                        generated++;
                }
                catch (Exception ex)
                {
                    Debug.LogError($"[PCG] {Name}: 区域 '{pair.Key}' 的流式窗口更新失败：{ex.GetType().Name}: {ex.Message}");
                }
            }

            return generated;
        }

        /// <summary>
        /// 把本导演名下的每个区域都重算一遍（丢掉编译产物与分区缓存）。
        /// </summary>
        /// <remarks>
        /// 给开发期用：改了磁盘上的图文件之后，文档一个字没变，于是差量会正确地判成"没变"——
        /// 那是对的（文档没变），但设计者要的是"把新图重新跑一遍"。
        /// 线上不该用它：一次全量重算就是一片区域瞬间空掉再长回来。
        /// </remarks>
        /// <returns>重算的区域个数。</returns>
        public int RegenerateAll()
        {
            if (_busy)
                return 0;

            int done = 0;

            foreach (var pair in _volumes)
            {
                var volume = pair.Value;
                if (volume == null)
                    continue;

                volume.InvalidateCompilation();

                try
                {
                    volume.Generate();
                    done++;
                }
                catch (Exception ex)
                {
                    Debug.LogError($"[PCG] {Name}: 区域 '{pair.Key}' 重算失败：{ex.GetType().Name}: {ex.Message}");
                }
            }

            Status = DescribeStatus();

            if (done > 0)
                Debug.Log($"[PCG] {Name}: 已重算 {done} 个区域（图文件可能改过）。");

            return done;
        }

        /// <summary>
        /// 检查热更目录里有没有新文档并落地它。
        /// </summary>
        /// <remarks>
        /// 用"文件名 + 最后写入时间"当指纹，而不是每次读全文：这个函数会被驱动逐帧调用。
        /// 一份文件在同一秒内被改两次（编辑器保存 + 手改）会漏掉后一次，这是刻意接受的代价——
        /// 另一种做法是每帧读几兆文本。
        /// </remarks>
        public bool PollLiveFolder(out string error)
        {
            error = null;

            if (!AllowLiveUpdates)
                return false;

            string folder = PCGSceneFile.LiveFolder();
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
                return false;

            string newest = null;
            DateTime newestTime = DateTime.MinValue;

            try
            {
                foreach (var file in Directory.GetFiles(folder, "*" + PCGSceneFile.Extension))
                {
                    var time = File.GetLastWriteTimeUtc(file);
                    if (time > newestTime)
                    {
                        newestTime = time;
                        newest = file;
                    }
                }
            }
            catch (Exception ex)
            {
                error = $"扫不了热更目录 '{folder}'：{ex.GetType().Name}: {ex.Message}";
                return false;
            }

            if (newest == null)
                return false;

            string signature = newest + "|" + newestTime.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (string.Equals(signature, _liveSignature, StringComparison.Ordinal))
                return false;

            if (!PCGSceneFile.TryRead(newest, out string json, out error))
                return false;

            // 指纹先记下：即使这份文档被拒不应用，也不该每帧重读它一次。
            _liveSignature = signature;

            if (!ApplyDocument(json, PCGSceneOrigin.Live, string.Empty, out error))
                return false;

            Debug.Log($"[PCG] {Name}: 已落地热更文档 {Path.GetFileName(newest)}。");
            return true;
        }

        /// <summary>清空本导演名下的一切产出并忘掉当前文档。</summary>
        /// <returns>被清走的区域个数。</returns>
        public int ClearAll()
        {
            int areas = 0;
            int actors = 0;

            foreach (var pair in new List<KeyValuePair<string, PCGVolume>>(_volumes))
            {
                if (pair.Value != null)
                    actors += pair.Value.Clear();

                DestroyVolume(pair.Value);
                areas++;
            }

            _volumes.Clear();
            _pendingAreas.Clear();
            Current = null;
            Status = "未落地任何场景文档";

            Record(0, PCGSceneOutcome.Applied, PCGSceneOrigin.Project, string.Empty, string.Empty, 0,
                   $"清空 {areas} 个区域（{actors} 个 Actor）", null);

            return areas;
        }

        /// <summary>按区域 id 拿体积（诊断用）。</summary>
        public PCGVolume GetVolume(string areaId)
        {
            if (string.IsNullOrEmpty(areaId))
                return null;

            return _volumes.TryGetValue(areaId, out var volume) ? volume : null;
        }

        /// <summary>审计折成多行文本。</summary>
        public string FormatAudit(int max = 10) => Audit.Format(max);

        private bool ApplyInternal(string json, PCGSceneOrigin origin, string authenticatedOperator,
                                   bool force, bool keepHistory, out string error)
        {
            error = null;

            if (_busy)
            {
                error = "上一次落地还没结束（重入被拒）。";
                return false;
            }

            if (origin != PCGSceneOrigin.Project && origin != PCGSceneOrigin.Rollback && !AllowLiveUpdates)
            {
                error = "这个导演关掉了运行期更新（AllowLiveUpdates = false）。";
                Record(0, PCGSceneOutcome.Rejected, origin, authenticatedOperator, string.Empty, 0, null, error);
                return false;
            }

            if (!PCGSceneDocJson.TryParse(json, out var doc, out error))
            {
                Record(0, PCGSceneOutcome.Rejected, origin, authenticatedOperator, string.Empty, 0, null, error);
                return false;
            }

            if (!doc.VerifyChecksum(out string checksumNote) &&
                origin != PCGSceneOrigin.Project && origin != PCGSceneOrigin.Rollback)
            {
                // 工程文件不走校验和：设计者在编辑器里手改，再逼他重算一遍哈希只会让人关掉它。
                // 推来的字节必须自证没被截断——那是网络与序列化唯一能自己发现的那类错。
                error = checksumNote;
                Record(doc.Revision, PCGSceneOutcome.Rejected, origin, OperatorOf(doc, authenticatedOperator),
                       doc.Checksum, doc.Areas?.Length ?? 0, null, error);
                return false;
            }

            var verdict = PCGSceneRevisionGate.Evaluate(Current, doc, force, out string revisionNote);
            if (verdict == PCGSceneRevisionVerdict.Duplicate || verdict == PCGSceneRevisionVerdict.Stale)
            {
                error = revisionNote;
                Record(doc.Revision, PCGSceneOutcome.Rejected, origin, OperatorOf(doc, authenticatedOperator),
                       doc.Checksum, doc.Areas?.Length ?? 0, null, error);
                return false;
            }

            if (verdict == PCGSceneRevisionVerdict.Forced)
                Debug.LogWarning($"[PCG] {Name}: {revisionNote}");

            var plan = PCGScenePlan.Build(Current, doc, out error);
            if (plan == null)
            {
                Record(doc.Revision, PCGSceneOutcome.Rejected, origin, OperatorOf(doc, authenticatedOperator),
                       doc.Checksum, doc.Areas?.Length ?? 0, null, error);
                return false;
            }

            // 图引用先全部解析一遍再动手：一半区域建好了、另一半因为缺图失败，
            // 得到的世界既不是旧的也不是新的，而回滚还得再来一次。
            if (!PreflightGraphs(doc, out error))
            {
                Record(doc.Revision, PCGSceneOutcome.Rejected, origin, OperatorOf(doc, authenticatedOperator),
                       doc.Checksum, doc.Areas?.Length ?? 0, null, error);
                return false;
            }

            _busy = true;
            var applyError = new StringBuilder();

            try
            {
                PruneDying();

                for (int i = 0; i < plan.Steps.Length; i++)
                {
                    var step = plan.Steps[i];

                    if (step.Kind == PCGSceneStepKind.Remove)
                    {
                        RemoveArea(step.AreaId);
                        continue;
                    }

                    var volume = EnsureVolume(step.AreaId);
                    if (volume == null)
                    {
                        applyError.Append($"{step.AreaId}: 建不出体积；");
                        continue;
                    }

                    if (!ConfigureVolume(volume, doc, step.Area, out string configureError))
                    {
                        applyError.Append($"{step.AreaId}: {configureError}；");
                        continue;
                    }

                    _pendingAreas.Add(step.AreaId);

                    if (Verbose)
                        Debug.Log($"[PCG] {Name}: {step} 已排队生成。");
                }

                if (keepHistory && Current != null)
                {
                    _history.Add(Current);
                    if (_history.Count > MaxHistory)
                        _history.RemoveAt(0);
                }

                Current = doc;
            }
            catch (Exception ex)
            {
                error = $"落地过程中抛异常：{ex.GetType().Name}: {ex.Message}";
                Record(doc.Revision, PCGSceneOutcome.Failed, origin, OperatorOf(doc, authenticatedOperator),
                       doc.Checksum, doc.Areas?.Length ?? 0, plan.Summary(), error);

                Debug.LogError($"[PCG] {Name}: {error}\n{ex.StackTrace}");
                return false;
            }
            finally
            {
                _busy = false;
            }

            // 生成放在记账之后：一条推送的"已受理"指的是文档已落地，
            // 而排队的生成会由驱动逐帧补完（<see cref="PendingCount"/> 是它还欠几个）。
            if (MaxGenerationsPerApply > 0)
                ProcessPending(MaxGenerationsPerApply);

            bool partial = applyError.Length > 0;
            if (partial)
                error = applyError.ToString().TrimEnd('；');

            var outcome = origin == PCGSceneOrigin.Rollback ? PCGSceneOutcome.RolledBack
                        : partial ? PCGSceneOutcome.Failed
                        : PCGSceneOutcome.Applied;

            Record(doc.Revision, outcome, origin, OperatorOf(doc, authenticatedOperator), doc.Checksum,
                   doc.Areas?.Length ?? 0, partial ? string.Empty : plan.Summary(),
                   partial ? error : plan.Detail());

            // 状态在记账之后取：它要能说出"上一次是失败还是被拒"。
            Status = DescribeStatus();

            string summary = plan.IsEmpty ? "与当前一致，未做任何改动" : plan.Summary();

            Debug.Log($"[PCG] {Name}: 落地 #{doc.Revision}（{origin}）——{summary}" +
                      (plan.IsEmpty ? string.Empty : $"；{plan.Detail()}") +
                      (partial ? $"；有失败：{error}" : string.Empty));

            return !partial;
        }

        private static string OperatorOf(PCGSceneDoc doc, string authenticated)
        {
            // 传输层给了身份就以它为准：文档里的 Operator 与它不同时，审计记认定的那个，
            // 并在 Detail 里保留文档自报值——"谁签发的"只能有一个真值源。
            if (string.IsNullOrEmpty(authenticated))
                return doc?.Operator ?? string.Empty;

            if (doc != null && !string.IsNullOrEmpty(doc.Operator) &&
                !string.Equals(doc.Operator, authenticated, StringComparison.Ordinal))
            {
                return $"{authenticated}（文档自报 {doc.Operator}）";
            }

            return authenticated;
        }

        /// <summary>文档里引用的每一张图都必须解析得到（随文档带的，或磁盘上的）。</summary>
        private bool PreflightGraphs(PCGSceneDoc doc, out string error)
        {
            error = null;

            var areas = doc.Areas ?? Array.Empty<PCGSceneArea>();
            for (int i = 0; i < areas.Length; i++)
            {
                var area = areas[i];
                if (area == null || !area.Enabled)
                    continue;

                if (!GraphAvailable(doc, area.Graph))
                {
                    error = $"区域 '{area.Id}' 的图 '{area.Graph}' 既不在文档里，也在磁盘上找不到。" +
                            $"试过：{PCGGraphFile.DescribeSearch(area.Graph)}";

                    // 这条几乎只会在打包版上出现：区域文档按名字引用图，而裸 JSON 不随包体发布。
                    Debug.LogError($"[PCG] {Name}: {error}");
                    return false;
                }

                var layers = area.Layers;
                for (int k = 0; layers != null && k < layers.Length; k++)
                {
                    var layer = layers[k];
                    if (layer == null || string.IsNullOrEmpty(layer.Graph))
                        continue;

                    if (!GraphAvailable(doc, layer.Graph))
                    {
                        error = $"区域 '{area.Id}' 第 {k} 层的图 '{layer.Graph}' 既不在文档里，也在磁盘上找不到。" +
                                $"试过：{PCGGraphFile.DescribeSearch(layer.Graph)}";
                        Debug.LogError($"[PCG] {Name}: {error}");
                        return false;
                    }
                }
            }

            return true;
        }

        private static bool GraphAvailable(PCGSceneDoc doc, string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;

            return doc.FindGraph(name) != null || PCGGraphFile.Exists(name);
        }

        /// <summary>把文档里的图解析成图对象：文档图谱优先，文件兜底。</summary>
        private static PCGGraph ResolveGraph(PCGSceneDoc doc, string name)
        {
            var packed = doc?.FindGraph(name);

            if (packed != null)
            {
                if (PCGGraphJson.TryParse(packed.Json, out var graph, out string graphError))
                    return graph;

                // 校验阶段已经解析过一次，走到这里说明文档在解析之后被改过。
                Debug.LogError($"[PCG] 文档里的图 '{name}' 解析失败：{graphError}");
                return null;
            }

            return PCGGraphFile.TryLoad(name, out var fromDisk, out _) ? fromDisk : null;
        }

        private void RemoveArea(string areaId)
        {
            if (_volumes.TryGetValue(areaId, out var volume))
            {
                _volumes.Remove(areaId);
                DestroyVolume(volume);
            }

            _pendingAreas.Remove(areaId);

            if (Verbose)
                Debug.Log($"[PCG] {Name}: 区域 '{areaId}' 的产出已清走。");
        }

        private void DestroyVolume(PCGVolume volume)
        {
            if (volume == null)
                return;

            // 先收走它自己的产出，再销毁它：Destroy 是延迟到帧末的，
            // 光销毁父级在这几帧里会留下一批"名字还在、马上要没"的 Actor。
            _authoredParameters.Remove(volume.ID);
            volume.Clear();
            _dying.Add(volume.ID);
            Actor.Destroy(volume);
        }

        private void PruneDying()
        {
            if (_dying.Count == 0)
                return;

            var alive = new HashSet<Guid>();
            var children = GetChildren<Actor>();

            if (children != null)
            {
                for (int i = 0; i < children.Length; i++)
                {
                    if (children[i] != null)
                        alive.Add(children[i].ID);
                }
            }

            _dying.RemoveWhere(id => !alive.Contains(id));
        }

        private PCGVolume EnsureVolume(string areaId)
        {
            if (_volumes.TryGetValue(areaId, out var existing) && existing != null && !_dying.Contains(existing.ID))
                return existing;

            string actorName = AreaActorPrefix + areaId;

            // 先认领场景里已有的那个，再考虑新建：场景存盘之后这些体积是真实存在的 Actor，
            // 重新加载时若无视它们就会得到两套重叠的产出（一套永远清不掉）。
            var children = GetChildren<Actor>();
            if (children != null)
            {
                for (int i = 0; i < children.Length; i++)
                {
                    var child = children[i];
                    if (child is PCGVolume volume &&
                        !_dying.Contains(child.ID) &&
                        string.Equals(child.Name, actorName, StringComparison.Ordinal))
                    {
                        _volumes[areaId] = volume;
                        return volume;
                    }
                }
            }

            var created = new PCGVolume { Name = actorName };

            if (!PCGActors.TrySpawn(created, this))
            {
                Debug.LogError($"[PCG] {Name}: 建不出区域 '{areaId}' 的体积（Level.SpawnActor 失败）。");
                return null;
            }

            _volumes[areaId] = created;
            return created;
        }

        private bool ConfigureVolume(PCGVolume volume, PCGSceneDoc doc, PCGSceneArea area, out string error)
        {
            error = null;

            if (!area.TryGetMode(out var mode, out error))
                return false;

            volume.Name = AreaActorPrefix + area.Id;
            volume.GraphPath = area.Graph;
            volume.GraphResolver = name => ResolveGraph(doc, name);
            volume.RevisionTag = $"{doc.Name}@{doc.Revision}";

            // 体积空间是局部的，所以先摆位再生成：生成时会把这一层变换一次性复合进点里。
            volume.Transform = new Transform(area.Position, Quaternion.Euler(area.Rotation.X, area.Rotation.Y, area.Rotation.Z), area.Scale);
            volume.Volume = new BoundingBox(area.VolumeMin, area.VolumeMax);
            volume.Seed = area.Seed;
            volume.Mode = mode;

            var partition = area.Partition ?? new PCGScenePartition();
            volume.Partitioned = partition.Enabled;
            volume.PartitionCellSize = partition.CellSize;
            volume.PartitionPadding = partition.Padding;
            volume.PartitionWorldVersion = partition.WorldVersion;
            volume.Hierarchical = partition.Hierarchical;
            volume.HierarchicalCoarseSize = partition.CoarseSize;
            volume.HierarchicalLevels = partition.Levels;
            volume.HierarchicalMinCoarsePoints = partition.MinCoarsePoints;

            var streaming = area.Streaming ?? new PCGSceneStreaming();
            volume.Streaming = streaming.Enabled;
            volume.StreamCenter = streaming.Center;
            volume.StreamRadius = streaming.Radius;
            volume.StreamKeepRadius = streaming.KeepRadius;
            volume.StreamChunkSize = streaming.ChunkSize;
            volume.StreamChunkBorder = streaming.Border;
            volume.StreamCellsPerRequest = streaming.CellsPerRequest;
            volume.StreamMaxViewers = streaming.MaxViewers;
            volume.StreamFollowTarget = StreamFollowActor;

            volume.Layers = ConvertLayers(area.Layers);

            var authored = ConvertParameters(area.Parameters, out string parameterError);

            if (authored == null)
            {
                error = parameterError ?? "场景文档的参数无法转换。";
                return false;
            }

            ApplyAuthoredParameters(volume, authored);

            // 图可能换了内容却没换结构（比如只改了某个常量），而结构哈希看不出来。
            // 一次更新本来就该重编重算，所以这里直接丢掉编译产物与分区缓存：
            // 宁可多算一次，也不要交回上一版的点。
            volume.InvalidateCompilation();

            return true;
        }

        /// <summary>
        /// 把场景文档的参数并进体积现有的覆盖，而不是整体替换。
        /// </summary>
        /// <remarks>
        /// 同一个 <see cref="PCGVolume.ParameterOverrides"/> 上有三个写入者：场景文档、天气桥、
        /// 线上内容包。整体赋值会把另外两家的值静默删掉——表现是"重放一次文档之后天气不生效了"，
        /// 却没有任何报错。这里只改文档上一次自己写过的名字：外来名字（线上包的分块参数、
        /// 天气连续值）原样留下，而文档自己改掉或撤掉的名字仍然生效，作者不会被旧值卡住。
        /// </remarks>
        private void ApplyAuthoredParameters(PCGVolume volume, PCGParameterOverride[] authored)
        {
            ICollection<string> previous = _authoredParameters.TryGetValue(volume.ID, out var names)
                ? names
                : Array.Empty<string>();

            var merged = new List<PCGParameterOverride>(authored.Length + 4);
            var written = new List<string>(authored.Length);

            bool changed = PCGLiveParameterMerge.MergeAuthored(
                volume.ParameterOverrides,
                authored,
                previous,
                name => ExternalParameterOwner != null && ExternalParameterOwner(volume, name),
                merged,
                written);

            _authoredParameters[volume.ID] = written.ToArray();

            if (changed)
                volume.ParameterOverrides = merged.ToArray();
        }

        private static PCGPartitionLayer[] ConvertLayers(PCGSceneLayer[] layers)
        {
            if (layers == null || layers.Length == 0)
                return null;

            var converted = new PCGPartitionLayer[layers.Length];

            for (int i = 0; i < layers.Length; i++)
            {
                var layer = layers[i];
                converted[i] = layer == null
                    ? new PCGPartitionLayer()
                    : new PCGPartitionLayer
                    {
                        Name = layer.Name,
                        GraphPath = layer.Graph,
                        SeedOffset = layer.SeedOffset,
                        CellSize = layer.CellSize,
                        Padding = layer.Padding,
                        Enabled = true,
                    };
            }

            return converted;
        }

        private static PCGParameterOverride[] ConvertParameters(PCGSceneParam[] parameters, out string error)
        {
            error = null;

            if (parameters == null || parameters.Length == 0)
                return Array.Empty<PCGParameterOverride>();

            var converted = new List<PCGParameterOverride>(parameters.Length);

            for (int i = 0; i < parameters.Length; i++)
            {
                var parameter = parameters[i];
                if (parameter == null || string.IsNullOrWhiteSpace(parameter.Name))
                    continue;

                if (!parameter.TryToValue(out var value, out string parameterError))
                {
                    error = parameterError;
                    return null;
                }

                // 场景文档里的值是槽位量纲（"这里密度 0.2"），不是天气量：不能过参数定义上的 map，
                // 否则同一个 0.2 会被当成 0.2 的积雪再换算一次。
                converted.Add(new PCGParameterOverride
                {
                    ParameterName = parameter.Name,
                    Value = value,
                    ApplyMap = false,
                });
            }

            return converted.ToArray();
        }

        private string DescribeStatus()
        {
            if (Current == null)
                return "未落地任何场景文档";

            var last = Audit.Last;

            string text = $"#{Current.Revision} {Current.Name}：{_volumes.Count} 个区域";
            if (_pendingAreas.Count > 0)
                text += $"（{_pendingAreas.Count} 个待生成）";

            if (last != null && last.Outcome != PCGSceneOutcome.Applied)
                text += $"；上次{OutcomeText(last.Outcome)}";

            return text;
        }

        private static string OutcomeText(PCGSceneOutcome outcome) => outcome switch
        {
            PCGSceneOutcome.Applied => "已落地",
            PCGSceneOutcome.Rejected => "被拒绝",
            PCGSceneOutcome.RolledBack => "已回滚",
            _ => "失败",
        };

        private void Record(int revision, PCGSceneOutcome outcome, PCGSceneOrigin origin, string operatorId,
                            string checksum, int areaCount, string plan, string detail)
        {
            Audit.Record(new PCGSceneAuditEntry
            {
                Revision = revision,
                Outcome = outcome,
                Origin = origin.ToString(),
                Operator = operatorId ?? string.Empty,
                Checksum = ShortChecksum(checksum),
                AreaCount = areaCount,
                Plan = plan ?? string.Empty,
                Detail = detail ?? string.Empty,
            });
        }

        private static string ShortChecksum(string checksum) =>
            string.IsNullOrEmpty(checksum) ? string.Empty
            : checksum.Length <= 16 ? checksum
            : checksum.Substring(0, 16);
    }

    /// <summary>
    /// 场景导演的逐帧驱动。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="PCGStreamingDriver"/> 同一个理由：Flax 的 update 钩子挂在 <see cref="Script"/> 上，
    /// 而导演是 <see cref="Actor"/>。它只做三件转发——启动时落地工程文档、每帧消化生成队列、
    /// 偶尔扫一眼热更目录。判断都在导演里，因为那需要当前文档、队列与审计。
    /// </remarks>
    public class PCGSceneDirectorDriver : Script
    {
        /// <summary>要驱动的导演。</summary>
        [Tooltip("要驱动的 PCG 场景导演。")]
        public PCGSceneDirector Target;

        /// <summary>每帧最多消化几个排队区域。</summary>
        [Tooltip("每帧最多生成几个排队区域（0 = 不消化，只由外部显式调用）。")]
        public int GenerationsPerFrame = 1;

        /// <summary>每隔多久看一眼热更目录（秒）。</summary>
        [Tooltip("热更目录的轮询间隔（秒）；0 = 不轮询。")]
        public float LivePollSeconds = 1.0f;

        private float _nextPoll;

        /// <inheritdoc />
        public override void OnStart()
        {
            base.OnStart();

            if (Target == null)
                return;

            if (Target.ApplyOnStart && !string.IsNullOrWhiteSpace(Target.ScenePath))
            {
                if (!Target.ApplyFromProject(out string error))
                    Debug.LogError($"[PCG] 场景导演启动落地失败：{error}");
            }

            Target.PollLiveFolder(out _);
        }

        /// <inheritdoc />
        public override void OnUpdate()
        {
            base.OnUpdate();

            if (Target == null)
                return;

            if (GenerationsPerFrame > 0 && Target.PendingCount > 0)
                Target.ProcessPending(GenerationsPerFrame);

            // 流式窗口的心跳：不调它，窗口就停在文档给的中心上。
            Target.TickStreaming();

            if (LivePollSeconds <= 0.0f)
                return;

            _nextPoll -= Time.DeltaTime;
            if (_nextPoll > 0.0f)
                return;

            _nextPoll = LivePollSeconds;
            Target.PollLiveFolder(out _);
        }
    }
}
