using System;
using System.Collections.Generic;
using FlaxEngine;
using HundunWorld.GAS.Core;

namespace HundunWorld.GAS.Gasp
{
    /// <summary>UE5 GASP 高层状态：Chooser 路由与状态机使用。</summary>
    public enum GaspState
    {
        Ground = 0,
        Crouch = 1,
        Slide = 2,
        Air = 3,
        Traversal = 4,
        Ragdoll = 5,
        Interaction = 6,
    }

    public struct GaspStateInput
    {
        public bool Grounded;
        public bool Crouching;
        public bool Sliding;
        public bool Traversal;
        public bool Ragdoll;
        public bool Interaction;
    }

    /// <summary>
    /// 轻量状态机层：按优先级（Interaction > Ragdoll > Traversal > Air > Slide > Crouch > Ground）
    /// 维护当前高层状态与迁移计数，GaspAnimator 内部模式系统与 Chooser 路由都以它为准。
    /// </summary>
    public sealed class GaspStateMachine
    {
        public GaspState Current { get; private set; } = GaspState.Ground;
        public GaspState Previous { get; private set; } = GaspState.Ground;
        public int TransitionCount { get; private set; }
        public event Action<GaspState, GaspState> Changed;

        public GaspState Tick(in GaspStateInput input)
        {
            GaspState next = input.Interaction ? GaspState.Interaction
                : input.Ragdoll ? GaspState.Ragdoll
                : input.Traversal ? GaspState.Traversal
                : !input.Grounded ? GaspState.Air
                : input.Sliding ? GaspState.Slide
                : input.Crouching ? GaspState.Crouch
                : GaspState.Ground;
            if (next != Current)
            {
                Previous = Current;
                Current = next;
                TransitionCount++;
                Changed?.Invoke(Previous, Current);
            }
            return Current;
        }

        public void Reset()
        {
            Current = GaspState.Ground;
            Previous = GaspState.Ground;
            TransitionCount = 0;
        }

        public bool IsLocomotion => Current == GaspState.Ground || Current == GaspState.Crouch;
    }

    /// <summary>
    /// 次级特征库描述（UE5 PoseSearch 多库协同/混合口径）：主库之外同时检索的辅助库，
    /// 其代价按 CostScale 缩放 + Bias 偏置后与主库比较，差距落在 BlendBand 内时按平滑权重混合姿态。
    /// </summary>
    public struct GaspSecondaryDatabase
    {
        public GaspMotionDatabase Database;
        public string Label;
        public float CostScale;
        public float Bias;
        public float BlendBand;
    }

    /// <summary>
    /// PoseSearch Chooser 路由：按状态选择对应的 Motion Matching 特征库（Ground/Crouch）
    /// 或非 MM 剪辑族（Air/Slide/Traversal/Ragdoll/Interaction）。
    /// </summary>
    public sealed class GaspPoseSearchRouter
    {
        private readonly Dictionary<GaspState, GaspMotionDatabase> _databases = new Dictionary<GaspState, GaspMotionDatabase>();
        private readonly Dictionary<string, GaspMotionDatabase> _named = new Dictionary<string, GaspMotionDatabase>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _tagOverrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<GaspState, List<GaspSecondaryDatabase>> _secondaries = new Dictionary<GaspState, List<GaspSecondaryDatabase>>();
        private static readonly List<GaspSecondaryDatabase> EmptySecondaries = new List<GaspSecondaryDatabase>();

        /// <summary>
        /// 注册次级特征库：主库检索同时并行评估这些库（不替代主库，只提供候选姿态参与跨库混合）。
        /// </summary>
        public void RegisterSecondaryDatabase(GaspState state, GaspMotionDatabase db, string label = "",
            float costScale = 1f, float bias = 0f, float blendBand = 250f)
        {
            if (db == null)
                return;
            if (!_secondaries.TryGetValue(state, out var list))
            {
                list = new List<GaspSecondaryDatabase>();
                _secondaries[state] = list;
            }
            var entry = new GaspSecondaryDatabase
            {
                Database = db,
                Label = label ?? "",
                CostScale = costScale > 0f ? costScale : 1f,
                Bias = bias,
                BlendBand = blendBand > 0f ? blendBand : 1f,
            };
            for (int i = 0; i < list.Count; i++)
            {
                if (ReferenceEquals(list[i].Database, db))
                {
                    list[i] = entry;
                    return;
                }
            }
            list.Add(entry);
        }

        public IReadOnlyList<GaspSecondaryDatabase> GetSecondaryDatabases(GaspState state)
            => _secondaries.TryGetValue(state, out var list) ? list : EmptySecondaries;

        public void ClearSecondaryDatabases(GaspState state) => _secondaries.Remove(state);

        public void RegisterDatabase(GaspState state, GaspMotionDatabase db)
        {
            if (db == null)
                return;
            _databases[state] = db;
            _named[state.ToString()] = db;
        }

        /// <summary>按动作意图里的 matcher 名注册特征库（如 Ground/Crouch/Slide_Into）。</summary>
        public void RegisterNamedDatabase(string matcher, GaspMotionDatabase db)
        {
            if (string.IsNullOrWhiteSpace(matcher) || db == null)
                return;
            _named[matcher.Trim()] = db;
        }

        /// <summary>
        /// 解析本帧应使用的检索库：能力层 GaspMotionIntent.Matcher 明确指定且已注册时优先，
        /// 其次按上下文标签（层级匹配）覆盖，最后按状态回退（对应 UE5 Chooser 的 matcher/database 路由）。
        /// </summary>
        public GaspMotionDatabase Resolve(string matcher, GaspState fallbackState)
            => Resolve(matcher, fallbackState, null);

        public GaspMotionDatabase Resolve(string matcher, GaspState fallbackState, IReadOnlyList<string> activeTags)
        {
            if (!string.IsNullOrWhiteSpace(matcher)
                && _named.TryGetValue(matcher.Trim(), out var named) && named != null)
                return named;
            if (activeTags != null && _tagOverrides.Count > 0)
            {
                string matched = null;
                int matchedLength = -1;
                for (int t = 0; t < activeTags.Count; t++)
                {
                    string owned = activeTags[t];
                    if (string.IsNullOrEmpty(owned))
                        continue;
                    foreach (var pair in _tagOverrides)
                    {
                        if (!GameplayTag.MatchesName(owned, pair.Key))
                            continue;
                        // 更具体的查询标签优先（State.Crouch 压过 State）。
                        if (pair.Key.Length > matchedLength)
                        {
                            matched = pair.Value;
                            matchedLength = pair.Key.Length;
                        }
                    }
                }
                if (!string.IsNullOrEmpty(matched)
                    && _named.TryGetValue(matched, out var byTag) && byTag != null)
                    return byTag;
            }
            return GetDatabase(fallbackState);
        }

        public bool HasNamedMatcher(string matcher)
            => !string.IsNullOrWhiteSpace(matcher) && _named.ContainsKey(matcher.Trim());

        /// <summary>注册标签条件覆盖（如 State.Crouch -> Crouch），子标签自动层级命中。</summary>
        public void RegisterTagOverride(string contextTag, string matcher)
        {
            if (string.IsNullOrWhiteSpace(contextTag) || string.IsNullOrWhiteSpace(matcher))
                return;
            _tagOverrides[contextTag.Trim()] = matcher.Trim();
        }

        public bool HasTagOverrides => _tagOverrides.Count > 0;

        public GaspMotionDatabase GetDatabase(GaspState state)
        {
            if (_databases.TryGetValue(state, out var db) && db != null)
                return db;
            _databases.TryGetValue(GaspState.Ground, out var fallback);
            return fallback;
        }

        public bool HasDatabase(GaspState state) => _databases.ContainsKey(state);

        /// <summary>该状态是否走逐帧特征最近邻 Motion Matching；其余状态由专用 Chooser 按标签/上下文选剪辑。</summary>
        public bool UseMotionMatching(GaspState state)
            => state == GaspState.Ground || state == GaspState.Crouch;

        public GaspClipTag GetClipTag(GaspState state)
        {
            switch (state)
            {
                case GaspState.Crouch: return GaspClipTag.Crouch;
                case GaspState.Slide: return GaspClipTag.Slide;
                case GaspState.Air: return GaspClipTag.Air;
                case GaspState.Traversal: return GaspClipTag.Traversal;
                case GaspState.Ragdoll: return GaspClipTag.Ragdoll;
                case GaspState.Interaction: return GaspClipTag.Interaction;
                default: return GaspClipTag.Ground;
            }
        }

        /// <summary>Chooser 兜底选剪辑：返回该状态标签下名称包含 token 的第一条（token 空则取第一条）。</summary>
        public int ChooseFirstClip(GaspAnimationDatabase db, GaspState state, string token = null)
        {
            if (db == null || !db.IsLoaded)
                return -1;
            GaspClipTag tag = GetClipTag(state);
            int fallback = -1;
            for (int i = 0; i < db.Clips.Count; i++)
            {
                var c = db.Clips[i];
                if (c.Tag != tag)
                    continue;
                if (string.IsNullOrEmpty(token))
                    return i;
                if (fallback < 0)
                    fallback = i;
                if (c.Name.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                    return i;
            }
            return fallback;
        }

        public void Clear()
        {
            _databases.Clear();
            _named.Clear();
            _tagOverrides.Clear();
            _secondaries.Clear();
        }
    }

    /// <summary>BlendStack 插值与 Inertialization 权重曲线。</summary>
    public static class GaspBlendCurves
    {
        /// <summary>
        /// 临界阻尼惯性化响应（0→1）：起始速度 0、快速趋近目标并在进度 1 精确收束，
        /// 比线性淡入更接近 UE Inertialization 的手感（无过冲）。
        /// </summary>
        public static float EvaluateInertial(float progress, float damping = 6f)
        {
            if (progress <= 0f) return 0f;
            if (progress >= 1f) return 1f;
            double k = Mathf.Max(0.1f, damping);
            double e = Math.Exp(-k * progress);
            double denom = 1.0 - (1.0 + k) * Math.Exp(-k);
            if (Math.Abs(denom) < 1e-8)
                return progress;
            double v = (1.0 - (1.0 + k * progress) * e) / denom;
            return Mathf.Clamp((float)v, 0f, 1f);
        }

        /// <summary>惯性化姿态偏移衰减：从 1 平滑衰减到 0。</summary>
        public static float DecayPoseOffset(float elapsed, float duration)
        {
            if (duration <= 1e-5f) return 0f;
            if (elapsed <= 0f) return 1f;
            if (elapsed >= duration) return 0f;
            return 1f - EvaluateInertial(elapsed / duration);
        }
    }

    public enum GaspInteractionType
    {
        BenchSit = 0,
        Shove = 1,
        Tackle = 2,
        Takedown = 3,
    }

    /// <summary>交互 Montage 角色：发起方（A=Attacker）或受击/受制方（V=Victim）。</summary>
    public enum GaspInteractionRole
    {
        Attacker = 0,
        Victim = 1,
    }

    public enum GaspInteractionSection
    {
        Into = 0,
        IdleLoop = 1,
        OutStand = 2,
        OutWalk = 3,
        OutRun = 4,
    }

    /// <summary>SmartObject 实例（例如长椅、可推物体等交互点）。</summary>
    public sealed class GaspSmartObject
    {
        public string Name = "";
        public GaspInteractionType Type = GaspInteractionType.BenchSit;
        public Vector3 Position;
        public Quaternion Rotation = Quaternion.Identity;
        public float Radius = 1.5f;
        public int Capacity = 1;
        public int Occupant = -1;
        public bool HasFreeSlot => Occupant < 0 || Capacity > 1;
    }

    /// <summary>SmartObject 注册与占用管理；供交互系统按距离/类型挑选可用交互点。</summary>
    public sealed class GaspSmartObjectRegistry
    {
        private readonly List<GaspSmartObject> _objects = new List<GaspSmartObject>();

        public int Count => _objects.Count;
        public IReadOnlyList<GaspSmartObject> Objects => _objects;

        public void Register(GaspSmartObject obj)
        {
            if (obj != null && !_objects.Contains(obj))
                _objects.Add(obj);
        }

        public bool Unregister(GaspSmartObject obj) => obj != null && _objects.Remove(obj);
        public void Clear() => _objects.Clear();

        public bool TryReserve(GaspSmartObject obj, int userId)
        {
            if (obj == null || !_objects.Contains(obj) || obj.Occupant >= 0)
                return false;
            obj.Occupant = userId;
            return true;
        }

        public void Release(GaspSmartObject obj, int userId)
        {
            if (obj != null && obj.Occupant == userId)
                obj.Occupant = -1;
        }

        public GaspSmartObject FindBest(Vector3 position, GaspInteractionType type, float maxDistance, int userId = -1)
        {
            GaspSmartObject best = null;
            float bestDist = maxDistance <= 0f ? float.MaxValue : maxDistance;
            for (int i = 0; i < _objects.Count; i++)
            {
                var o = _objects[i];
                if (o.Type != type)
                    continue;
                if (o.Occupant >= 0 && o.Occupant != userId)
                    continue;
                float d = Vector3.Distance(o.Position, position);
                if (d <= bestDist)
                {
                    bestDist = d;
                    best = o;
                }
            }
            return best;
        }
    }

    /// <summary>一次交互解析结果：命中的剪辑、Montage、PSIA 资产与当前/对侧角色的权重与 Origin。</summary>
    public sealed class GaspInteractionBinding
    {
        public int ClipIndex = -1;
        public GaspMontage Montage;
        public string MontageName = "";
        /// <summary>命中的 PSIA（PoseSearchInteractionAsset）；命名回退时为 null。</summary>
        public GaspPoseSearchInteractionAsset InteractionAsset;
        /// <summary>当前角色侧（Attacker/Victim）的 PSIA 条目：Warping 权重与 Origin。</summary>
        public GaspPsiaItem Item;
        /// <summary>对侧角色条目。</summary>
        public GaspPsiaItem PartnerItem;
        /// <summary>是否走真实 CHT→PSD→PSIA 路由（false 表示旧库/无规则时按命名规则回退）。</summary>
        public bool FromChooser;
        public string PsdName = "";
        public string PsiaName = "";
    }

    /// <summary>
    /// 交互 Montage 分段选择器（对齐 UE5 GASP 的 CHT_CharacterInteractionPSDs / PSD_Interaction_* 路由）：
    /// - BenchSit：Into（按 approach 朝向 + 左右脚）→ IdleLoop → OutStand/OutWalk/OutRun；
    /// - Shove/Tackle/Takedown：优先按烘焙进库的 CHT 规则表（InteractionType + Speed）选 PSD，
    ///   再按方向/脚步从 PSD 的 DatabaseAnimationAssets 选 PSIA，用 PSIA 对应角色（Attacker/Victim）的 Montage 定剪辑；
    ///   旧库无 CHT/PSD/PSIA 时按命名规则回退：
    ///   Shove：`ragdoll_shove_stand_{F|B|L|R}_{A|V}`；
    ///   Tackle：`ragdoll_tackle_run_{F|B|L|R}_{Lfoot|Rfoot}_{A|V}`（脚步由 footSide 指定）；
    ///   Takedown：`takedown_{stand|walk|run}_{F|B|L|R}_{A|V}`（步态由 gait 指定）。
    /// attack 类交互的 approach 编码统一为：0=F(前)、1=B(后)、2=L(左)、3=R(右)。
    /// </summary>
    public static class GaspInteractionChooser
    {
        public static int Select(GaspAnimationDatabase db, GaspInteractionType type, GaspInteractionSection section,
            int footSide = 0, byte approach = 0)
            => Select(db, type, section, footSide, approach, GaspInteractionRole.Attacker, 0);

        /// <summary>
        /// 解析一次交互：Into 段优先走 CHT→PSD→PSIA 真实路由（返回权重/Origin/Montage 绑定），
        /// 规则缺失或无匹配时回退到命名规则；Out/Idle 段仍走命名规则（Bench）。
        /// </summary>
        public static GaspInteractionBinding Resolve(GaspAnimationDatabase db, GaspInteractionType type,
            GaspInteractionSection section, int footSide, byte approach, GaspInteractionRole role, byte gait,
            float speed = -1f)
        {
            if (db == null || !db.IsLoaded)
                return null;
            if (type != GaspInteractionType.BenchSit && section == GaspInteractionSection.Into && db.Choosers.Count > 0)
            {
                if (TryResolveChooser(db, type, footSide, approach, role, gait, speed, out var viaChooser))
                    return viaChooser;
            }
            int clip = Select(db, type, section, footSide, approach, role, gait);
            if (clip < 0)
                return null;
            var montage = db.FindMontageForClip(db.Clips[clip]);
            return new GaspInteractionBinding
            {
                ClipIndex = clip,
                Montage = montage,
                MontageName = montage != null ? montage.Name : "",
            };
        }

        /// <summary>由真实 CHT/PSD/PSIA 路由选出剪辑索引；无规则/无匹配返回 -1（不落到命名回退）。</summary>
        public static int SelectFromChooser(GaspAnimationDatabase db, GaspInteractionType type, int footSide,
            byte approach, GaspInteractionRole role, byte gait, float speed = -1f)
        {
            if (db == null || !db.IsLoaded || type == GaspInteractionType.BenchSit || db.Choosers.Count == 0)
                return -1;
            return TryResolveChooser(db, type, footSide, approach, role, gait, speed, out var b) ? b.ClipIndex : -1;
        }

        private static bool TryResolveChooser(GaspAnimationDatabase db, GaspInteractionType type, int footSide,
            byte approach, GaspInteractionRole role, byte gait, float speed, out GaspInteractionBinding binding)
        {
            binding = null;
            // CHT 规则表里 Shove 类型覆盖推搡与冲撞两档：Speed<200 → PSD_Interaction_Shove，>=200 → PSD_Interaction_Tackle；
            // Takedown 按 Speed<150 / 150..200 / >=200 分 stand / Walk / Run 三个 PSD。
            string typeName = type == GaspInteractionType.Takedown ? "Takedown" : "Shove";
            float evalSpeed;
            if (speed >= 0f)
            {
                evalSpeed = speed;
            }
            else if (type == GaspInteractionType.Takedown)
            {
                evalSpeed = gait >= 2 ? 300f : (gait == 1 ? 175f : 75f);
            }
            else if (type == GaspInteractionType.Tackle)
            {
                evalSpeed = 300f;
            }
            else
            {
                evalSpeed = 0f;
            }

            var cht = db.FindChooser("CHT_CharacterInteractionPSDs");
            if (cht == null)
                return false;
            string psdName = cht.EvaluateResult(typeName, evalSpeed);
            if (string.IsNullOrEmpty(psdName))
                return false;
            var psd = db.FindPoseSearchDatabase(psdName);
            if (psd == null || psd.Assets.Count == 0)
                return false;

            string dir = AttackDirection(approach);
            string footTok = footSide == 1 ? "Rfoot" : "Lfoot";
            GaspPsdAsset chosen = null;
            // 逐级回退：方向+脚步 → 仅方向 → 仅脚步 → 第一个启用项。
            for (int pass = 0; pass < 4 && chosen == null; pass++)
            {
                for (int i = 0; i < psd.Assets.Count; i++)
                {
                    var a = psd.Assets[i];
                    if (!a.Enabled)
                        continue;
                    string n = a.AnimAsset;
                    bool hasFoot = n.IndexOf("_Lfoot", StringComparison.OrdinalIgnoreCase) >= 0
                                   || n.IndexOf("_Rfoot", StringComparison.OrdinalIgnoreCase) >= 0;
                    bool dirMatch = HasDirectionToken(n, dir);
                    bool footMatch = n.IndexOf("_" + footTok, StringComparison.OrdinalIgnoreCase) >= 0;
                    bool ok;
                    switch (pass)
                    {
                        case 0: ok = dirMatch && (footMatch || !hasFoot); break;
                        case 1: ok = dirMatch; break;
                        case 2: ok = footMatch || !hasFoot; break;
                        default: ok = true; break;
                    }
                    if (ok)
                    {
                        chosen = a;
                        break;
                    }
                }
            }
            if (chosen == null)
                return false;

            var psia = db.FindInteractionAsset(chosen.AnimAsset);
            if (psia == null)
                return false;
            var item = psia.GetItem(role);
            if (item == null && psia.Items.Count > 0)
                item = psia.Items[0];
            if (item == null || string.IsNullOrEmpty(item.Animation))
                return false;
            var montage = db.FindMontage(item.Animation);
            if (montage == null)
                return false;

            int clip = -1;
            var primarySeg = montage.PrimarySegment;
            if (primarySeg != null)
                clip = db.FindClipIndex(primarySeg.AnimReference);
            if (clip < 0)
                clip = db.FindClipIndex(item.Animation);
            if (clip < 0)
                return false;

            binding = new GaspInteractionBinding
            {
                ClipIndex = clip,
                Montage = montage,
                MontageName = montage.Name,
                InteractionAsset = psia,
                Item = item,
                PartnerItem = psia.GetItem(role == GaspInteractionRole.Attacker
                    ? GaspInteractionRole.Victim
                    : GaspInteractionRole.Attacker),
                FromChooser = true,
                PsdName = psd.Name,
                PsiaName = psia.Name,
            };
            return true;
        }

        /// <summary>PSIA 资产名里是否含方向 token（F/B/L/R，按 '_' 分段比较，避免误伤普通单词）。</summary>
        private static bool HasDirectionToken(string assetName, string dir)
        {
            if (string.IsNullOrEmpty(assetName) || string.IsNullOrEmpty(dir))
                return false;
            var parts = assetName.Split('_');
            for (int i = 1; i < parts.Length; i++)
            {
                if (string.Equals(parts[i], dir, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public static int Select(GaspAnimationDatabase db, GaspInteractionType type, GaspInteractionSection section,
            int footSide, byte approach, GaspInteractionRole role, byte gait)
        {
            if (db == null || !db.IsLoaded)
                return -1;
            switch (type)
            {
                case GaspInteractionType.BenchSit:
                    return SelectBench(db, section, footSide, approach);
                case GaspInteractionType.Shove:
                    return section == GaspInteractionSection.Into
                        ? SelectShove(db, approach, role)
                        : -1;
                case GaspInteractionType.Tackle:
                    return section == GaspInteractionSection.Into
                        ? SelectTackle(db, approach, footSide, role)
                        : -1;
                case GaspInteractionType.Takedown:
                    return section == GaspInteractionSection.Into
                        ? SelectTakedown(db, approach, gait, role)
                        : -1;
                default:
                    return -1;
            }
        }

        private static string AttackDirection(byte approach)
        {
            switch (approach)
            {
                case 1: return "B";
                case 2: return "L";
                case 3: return "R";
                default: return "F";
            }
        }

        private static string RoleLetter(GaspInteractionRole role)
            => role == GaspInteractionRole.Victim ? "V" : "A";

        /// <summary>在 Interaction 剪辑族里按顺序尝试 token，返回第一个命中的索引。</summary>
        private static int FindInteractionClip(GaspAnimationDatabase db, params string[] tokens)
        {
            for (int t = 0; t < tokens.Length; t++)
            {
                string token = tokens[t];
                if (string.IsNullOrEmpty(token))
                    continue;
                for (int i = 0; i < db.Clips.Count; i++)
                {
                    var c = db.Clips[i];
                    if (c.Tag != GaspClipTag.Interaction)
                        continue;
                    if (c.Name.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                        return i;
                }
            }
            return -1;
        }

        private static int SelectShove(GaspAnimationDatabase db, byte approach, GaspInteractionRole role)
        {
            string dir = AttackDirection(approach);
            string r = RoleLetter(role);
            return FindInteractionClip(db,
                "ragdoll_shove_stand_" + dir + "_" + r,
                "ragdoll_shove_stand_" + dir + "_A",
                "ragdoll_shove_stand_" + r,
                "ragdoll_shove_stand_");
        }

        private static int SelectTackle(GaspAnimationDatabase db, byte approach, int footSide, GaspInteractionRole role)
        {
            string dir = AttackDirection(approach);
            string r = RoleLetter(role);
            string foot = footSide == 1 ? "Rfoot" : "Lfoot";
            string altFoot = footSide == 1 ? "Lfoot" : "Rfoot";
            return FindInteractionClip(db,
                "ragdoll_tackle_run_" + dir + "_" + foot + "_" + r,
                "ragdoll_tackle_run_" + dir + "_" + altFoot + "_" + r,
                "ragdoll_tackle_run_" + dir + "_" + foot + "_A",
                "ragdoll_tackle_run_" + dir + "_" + altFoot + "_A",
                "ragdoll_tackle_run_" + dir + "_",
                "ragdoll_tackle_run_");
        }

        private static int SelectTakedown(GaspAnimationDatabase db, byte approach, byte gait, GaspInteractionRole role)
        {
            string dir = AttackDirection(approach);
            string r = RoleLetter(role);
            string gaitWord = gait >= 2 ? "run" : (gait == 1 ? "walk" : "stand");
            return FindInteractionClip(db,
                "takedown_" + gaitWord + "_" + dir + "_" + r,
                "takedown_" + gaitWord + "_" + dir + "_A",
                "takedown_stand_" + dir + "_" + r,
                "takedown_" + gaitWord + "_",
                "takedown_");
        }

        /// <summary>Bench 长椅交互分段选择：保留原有 approach 编码（0=F、1=L_090、2=R_090、3=BL、4=BR）。</summary>
        private static int SelectBench(GaspAnimationDatabase db, GaspInteractionSection section, int footSide, byte approach)
        {
            string foot = footSide == 1 ? "Rfoot" : "Lfoot";
            string altFoot = footSide == 1 ? "Lfoot" : "Rfoot";
            string token;
            string preferred1 = null, preferred2 = null;
            switch (section)
            {
                case GaspInteractionSection.Into:
                    token = "bench_into_";
                    switch (approach)
                    {
                        case 1: preferred1 = "bench_into_L_090_" + foot; break;
                        case 2: preferred1 = "bench_into_R_090_" + foot; break;
                        case 3: preferred1 = "bench_into_BL_" + foot; break;
                        case 4: preferred1 = "bench_into_BR_" + foot; break;
                        default: preferred1 = "bench_into_F_" + foot; break;
                    }
                    preferred2 = preferred1.Replace(foot, altFoot);
                    break;
                case GaspInteractionSection.IdleLoop:
                    token = "bench_idle_loop";
                    break;
                case GaspInteractionSection.OutWalk:
                    token = "bench_out_to_walk";
                    break;
                case GaspInteractionSection.OutRun:
                    token = "bench_out_to_run";
                    break;
                case GaspInteractionSection.OutStand:
                    token = "bench_out_to_stand";
                    break;
                default:
                    token = "";
                    break;
            }
            if (string.IsNullOrEmpty(token))
                return -1;

            int fallback = -1;
            for (int i = 0; i < db.Clips.Count; i++)
            {
                var c = db.Clips[i];
                if (c.Tag != GaspClipTag.Interaction)
                    continue;
                if (c.Name.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (fallback < 0) fallback = i;
                    if (preferred1 != null && c.Name.IndexOf(preferred1, StringComparison.OrdinalIgnoreCase) >= 0)
                        return i;
                    if (preferred2 != null && c.Name.IndexOf(preferred2, StringComparison.OrdinalIgnoreCase) >= 0)
                        fallback = i;
                    if (preferred1 == null && preferred2 == null)
                        return i;
                }
            }
            return fallback;
        }

        /// <summary>查找当前交互剪辑对应的真实 AnimMontage 元数据（无则返回 null）。</summary>
        public static GaspMontage FindMontage(GaspAnimationDatabase db, int clipIndex)
        {
            if (db == null || clipIndex < 0 || clipIndex >= db.Clips.Count)
                return null;
            return db.FindMontageForClip(db.Clips[clipIndex]);
        }
    }

    /// <summary>
    /// Verlet 点质量布娃娃物理求解器（pelvis/head/hand_l/hand_r/foot_l/foot_r 六质点 + 距离约束 + 地面碰撞）。
    /// 用于 Ragdoll 状态的物理驱动：受击冲量、重力、地面摩擦与约束收敛后触发 GetUp。
    /// </summary>
    public sealed class GaspRagdollSolver
    {
        public const int Pelvis = 0, Head = 1, HandL = 2, HandR = 3, FootL = 4, FootR = 5;
        public const int PointCount = 6;

        private readonly Vector3[] _pos = new Vector3[PointCount];
        private readonly Vector3[] _prev = new Vector3[PointCount];
        private readonly float[] _invMass = { 1f, 1f, 1f, 1f, 1f, 1f };
        private readonly float[] _radius = { 10f, 12f, 6f, 6f, 8f, 8f };
        private static readonly int[] JointA = { Pelvis, Pelvis, Pelvis, Pelvis, Pelvis, Head, Head };
        private static readonly int[] JointB = { Head, HandL, HandR, FootL, FootR, HandL, HandR };
        private float[] _restLength = new float[JointA.Length];
        private float _dtGuard = 1f / 60f;

        public Vector3 Gravity = new Vector3(0f, -980f, 0f);
        public float GroundY;
        public int Iterations = 4;
        public float Damping = 0.985f;
        public float GroundFriction = 0.5f;
        public float Elapsed { get; private set; }
        public bool IsSettled { get; private set; }
        public bool Active { get; private set; }

        public Vector3 GetPoint(int index) => _pos[Mathf.Clamp(index, 0, PointCount - 1)];
        public float GetSpeed(int index)
        {
            int i = Mathf.Clamp(index, 0, PointCount - 1);
            return (_pos[i] - _prev[i]).Length / Mathf.Max(_dtGuard, 0.001f);
        }
        public Vector3 GetVelocity(int index)
        {
            int i = Mathf.Clamp(index, 0, PointCount - 1);
            return (_pos[i] - _prev[i]) / Mathf.Max(_dtGuard, 0.001f);
        }

        /// <summary>以角色根位置初始化六质点（身高/四肢偏移按厘米近似）。</summary>
        public void Begin(Vector3 root, float groundY)
        {
            GroundY = groundY;
            Active = true;
            Elapsed = 0f;
            IsSettled = false;
            _pos[Pelvis] = root + new Vector3(0f, 90f, 0f);
            _pos[Head] = root + new Vector3(0f, 155f, 0f);
            _pos[HandL] = root + new Vector3(35f, 105f, 0f);
            _pos[HandR] = root + new Vector3(-35f, 105f, 0f);
            _pos[FootL] = root + new Vector3(15f, 8f, 0f);
            _pos[FootR] = root + new Vector3(-15f, 8f, 0f);
            for (int i = 0; i < PointCount; i++)
                _prev[i] = _pos[i];
            for (int j = 0; j < JointA.Length; j++)
                _restLength[j] = Vector3.Distance(_pos[JointA[j]], _pos[JointB[j]]);
        }

        public void AddImpulse(Vector3 impulse)
        {
            if (!Active) return;
            // Verlet: v = (pos - prev)/dt，冲量改速度 => prev -= impulse * dt / mass
            float dt = _dtGuard;
            for (int i = 0; i < PointCount; i++)
                _prev[i] -= impulse * _invMass[i] * dt;
        }

        public void Step(float dt)
        {
            if (!Active) return;
            dt = Mathf.Clamp(dt, 0.001f, 0.05f);
            _dtGuard = dt;
            Elapsed += dt;
            for (int i = 0; i < PointCount; i++)
            {
                Vector3 vel = (_pos[i] - _prev[i]) * Damping;
                _prev[i] = _pos[i];
                _pos[i] += vel + Gravity * (dt * dt);
            }
            for (int it = 0; it < Iterations; it++)
            {
                for (int j = 0; j < JointA.Length; j++)
                {
                    int a = JointA[j], b = JointB[j];
                    Vector3 d = _pos[b] - _pos[a];
                    float len = d.Length;
                    if (len < 1e-4f) continue;
                    float diff = (len - _restLength[j]) / len;
                    float wSum = _invMass[a] + _invMass[b];
                    if (wSum <= 0f) continue;
                    Vector3 corr = d * (diff / wSum);
                    _pos[a] += corr * _invMass[a];
                    _pos[b] -= corr * _invMass[b];
                }
                ResolveGround();
            }
            // 静置判定：所有点贴地且速度很小并持续一段时间。
            float maxSpeed = 0f;
            bool nearGround = true;
            for (int i = 0; i < PointCount; i++)
            {
                maxSpeed = Mathf.Max(maxSpeed, GetSpeed(i));
                if (_pos[i].Y > GroundY + 80f) nearGround = false;
            }
            IsSettled = nearGround && maxSpeed < 80f && Elapsed > 0.5f;
        }

        private void ResolveGround()
        {
            for (int i = 0; i < PointCount; i++)
            {
                float minY = GroundY + _radius[i];
                if (_pos[i].Y >= minY) continue;
                Vector3 p = _pos[i];
                Vector3 prev = _prev[i];
                float friction = GroundFriction;
                _prev[i] = new Vector3(
                    Mathf.Lerp(prev.X, p.X, friction),
                    minY,
                    Mathf.Lerp(prev.Z, p.Z, friction));
                p.Y = minY;
                _pos[i] = p;
            }
        }

        public void Stop() => Active = false;
    }

    /// <summary>Ragdoll 剪辑选择：按冲量/下落速度选 flail，按朝向/起身步态选 getup。</summary>
    public static class GaspRagdollChooser
    {
        public static int SelectFlail(GaspAnimationDatabase db, Vector3 impulse, float verticalSpeed)
        {
            if (db == null || !db.IsLoaded)
                return -1;
            string token = verticalSpeed < -600f ? "flail_legsFirst"
                : (impulse.Y > 150f ? "flail_armsFirst" : "flail_armsDown");
            return FindClip(db, GaspClipTag.Ragdoll, token, "flail");
        }

        public static int SelectGetUp(GaspAnimationDatabase db, Vector3 facingDir, Vector3 actorForward, byte gait = 0)
        {
            if (db == null || !db.IsLoaded)
                return -1;
            Vector3 f = new Vector3(actorForward.X, 0f, actorForward.Z);
            Vector3 d = new Vector3(facingDir.X, 0f, facingDir.Z);
            if (f.LengthSquared < 1e-4f) f = Vector3.Forward;
            if (d.LengthSquared < 1e-4f) d = f;
            f.Normalize();
            d.Normalize();
            Vector3 right = Vector3.Cross(Vector3.Up, f);
            if (right.LengthSquared < 1e-4f) right = Vector3.Right;
            right.Normalize();
            float forwardDot = Vector3.Dot(d, f);
            float sideDot = Vector3.Dot(d, right);
            string dirWord = Mathf.Abs(forwardDot) >= Mathf.Abs(sideDot)
                ? (forwardDot >= 0f ? "F" : "B")
                : (sideDot >= 0f ? "R" : "L");
            string gaitWord = gait >= 2 ? "run" : (gait == 1 ? "walk" : "stand");
            int clip = FindClip(db, GaspClipTag.Ragdoll, "getup_" + gaitWord + "_" + dirWord, null);
            if (clip >= 0) return clip;
            return FindClip(db, GaspClipTag.Ragdoll, "getup_stand_" + dirWord, "getup_");
        }

        private static int FindClip(GaspAnimationDatabase db, GaspClipTag tag, string token, string fallbackToken)
        {
            int fallback = -1;
            for (int i = 0; i < db.Clips.Count; i++)
            {
                var c = db.Clips[i];
                if (c.Tag != tag) continue;
                if (c.Name.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                    return i;
                if (!string.IsNullOrEmpty(fallbackToken) && fallback < 0 &&
                    c.Name.IndexOf(fallbackToken, StringComparison.OrdinalIgnoreCase) >= 0)
                    fallback = i;
            }
            return fallback;
        }
    }
}
