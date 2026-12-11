using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FlaxEngine;
using Horizon.Game.Message.Network;
using HundunWorld.Game.Scene;
using PCG.Execution;
using PCG.Graph;
using PCG.Live;
using PCG.Runtime;

namespace HundunWorld.Game.PCG
{
    /// <summary>
    /// 线上内容包的客户端落地桥：验签授权 → 账本暂存/原子提交 → 按分块写进 PCGVolume。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 只做转交与落地，不重算内容。包的结论（图、种子、气候键、参数）都是服务端签过的；
    /// 客户端能做的只有\"收下\"或\"整包拒绝\"，中途绝不做半信半疑的部分应用。
    /// </para>
    /// <para>
    /// 每个分块有一个自己的体积：分块内容描述的是\"这一格长什么\"，把多格内容压进一个体积
    /// 会让后到的块覆盖先到的块。体积按 <see cref="ChunkSize"/> 对齐到世界网格，
    /// 由 <see cref="PCGLiveVolumeRegistry"/> 登记为线上内容驱动，天气桥不再改它的图与流式窗口。
    /// </para>
    /// </remarks>
    public static class PcgLiveClientBridge
    {
        private const string HostName = "PCGLiveChunkHost";

        private static readonly Dictionary<long, PCGVolume> Volumes = new Dictionary<long, PCGVolume>();
        private static readonly HashSet<long> CreatedByBridge = new HashSet<long>();

        /// <summary>
        /// 每块"最近一次真正落地"的内容：体积引用、内容哈希与分块边长。
        /// </summary>
        /// <remarks>
        /// 只在 <see cref="PCGVolume.Generate"/> 成功后更新，所以它回答的是"这个体积现在显示的就是这份内容"，
        /// 而不是"这份内容曾经到过"。体积被场景卸载、或被外部登记的体积替换掉时，引用对不上，
        /// 跳过判据自动失效——那种情况下必须重新落地，否则留着的是一个没配图的空体积。
        /// 分块边长也进判据：改了边长，同样的内容要按新的格子重建。
        /// </remarks>
        private static readonly Dictionary<long, LandedChunk> Landed = new Dictionary<long, LandedChunk>();

        /// <summary>
        /// 已落地内容的内存有界记录（条数 + 字节双上限，见 <see cref="PCGLiveContentCache"/>）。
        /// </summary>
        /// <remarks>
        /// 客户端拿到一版内容之后，包本身没有别的地方留着它：账本只留哈希与参数，
        /// 物理世界留的是生成出来的 Actor。诊断（"这一格到底按什么参数长的"）与
        /// 重投递判定都需要那份内容本身，于是这里存一份，并按内存预算淘汰。
        /// </remarks>
        public static readonly PCGLiveContentCache ContentCache = new PCGLiveContentCache(512, 64L * 1024 * 1024);

        /// <summary>本次会话里真正跑过生成的块数（诊断用）。</summary>
        public static long GeneratedChunkCount { get; private set; }

        /// <summary>本次会话里因内容未变而跳过重编重生成的块数（诊断用）。</summary>
        public static long SkippedChunkCount { get; private set; }

        /// <summary>已落地账本；诊断与对账读它。</summary>
        public static PCGLiveApplyLedger Ledger { get; } = new PCGLiveApplyLedger();

        /// <summary>世界分块边长（世界单位）。0 = 用 <see cref="ChunkBasedSceneSystem"/> 的加载器边长。</summary>
        public static float ChunkSize;

        /// <summary>分块体积的高度（世界单位），竖直方向以 0 为中心。</summary>
        public static float ChunkHeight = 2000f;

        /// <summary>
        /// 预取半径（世界单位）：补块请求会多要这一圈里的分块，让玩家走进去之前内容已经在了。
        /// 0 表示不预取（行为与 M4 一致）。它永远排在视野内的块之后，预算不够时先掉的是它。
        /// </summary>
        public static float PrefetchRadius;

        /// <summary>补块请求的默认 AOI 半径（世界单位）；0 表示由分块边长推导（两格）。</summary>
        public static float RequestRadius;

        /// <summary>是否允许为没见过的新分块自动建体积。</summary>
        public static bool AutoCreateVolumes = true;

        /// <summary>最后一次拒绝/失败的原因；成功落地后清空。</summary>
        public static string LastError { get; private set; } = string.Empty;

        /// <summary>最近一次成功落地的包 id 与修订（诊断用）。</summary>
        public static string LastPackId { get; private set; } = string.Empty;

        /// <summary>最近一次成功落地的修订号。</summary>
        public static int LastLandedRevision => Ledger.AppliedRevision;

        private static readonly PcgLivePackPolicy Policy = new PcgLivePackPolicy
        {
            PublicKey = PcgLiveTrust.PublicKeyBase64,
            PublicKeys = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [PcgLiveTrust.KeyId] = PcgLiveTrust.PublicKeyBase64,
            },
        };

        /// <summary>配置只接受哪个世界的包（登录/进图时调用）。</summary>
        /// <remarks>
        /// <b>策略里没有"0 = 任意世界"这条兜底</b>：<c>PcgLivePackPolicy.TryAuthorize</c> 要求
        /// 包的世界与这里逐字相等。所以未配置（值为 0）等于"拒收一切"，这是刻意的安全默认——
        /// 一份不知道属于哪个世界的包，落地到哪个场景都可能是错的。
        /// 正常路径不要直接调这个方法，用 <see cref="EnterWorld"/> / <see cref="LeaveWorld"/>。
        /// </remarks>
        public static void Configure(long worldId)
        {
            Policy.WorldId = worldId;
        }

        /// <summary>当前策略接受的世界；0 表示尚未进入任何世界（此状态下任何包都会被拒）。</summary>
        public static long CurrentWorldId => Policy.WorldId;

        /// <summary>
        /// 进入某个世界：换世界先作废旧世界的一切（体积、账本、内容缓存、跳过判据），再改策略；
        /// 同一个世界重复调用是空操作。
        /// </summary>
        /// <param name="worldId">世界 id（客户端取当前区域 id）。</param>
        /// <returns>是否真的发生了世界切换。</returns>
        /// <remarks>
        /// <para>
        /// <b>必须在主线程调用</b>：换世界会销毁本桥建的体积（<see cref="Actor.Destroy"/>）。
        /// </para>
        /// <para>
        /// <b>调用时机只有两处</b>：① 玩法场景起来 / 跨区时由
        /// <c>RegionContentRuntime.OnRegionChanged</c> 转发（那正是"玩家现在在哪个区域"的唯一入口）；
        /// ② 手动调试。不要在每个 Tick 里调——虽然幂等，但它会在日志里制造"切世界"的假象。
        /// </para>
        /// </remarks>
        public static bool EnterWorld(long worldId)
        {
            if (worldId <= 0)
            {
                // 0/负数是"没有世界"：退到拒收状态，而不是把 0 当成一个能匹配的世界。
                LeaveWorld();
                return false;
            }

            if (Policy.WorldId == worldId)
                return false;

            long previous = Policy.WorldId;
            Reset();
            Configure(worldId);

            Debug.Log($"[PCGLive] 已进入世界 {worldId}" +
                      (previous != 0 ? $"（离开旧世界 {previous}：体积/账本/内容缓存已作废）" : string.Empty));

            return true;
        }

        /// <summary>
        /// 离开世界：清掉体积、账本、内容缓存，并把策略设回"不接受任何世界"。
        /// </summary>
        /// <remarks>
        /// 由 <c>HundunWorldGame.CleanupWorldRuntimeForExit</c> 在退世界的第一阶段调用——
        /// 那时场景还完整、体积 Actor 还有效，销毁是安全的；等场景卸载后再动就是对失效句柄二次释放。
        /// </remarks>
        public static void LeaveWorld()
        {
            bool alreadyIdle = Policy.WorldId == 0 &&
                               Ledger.AppliedRevision == 0 &&
                               Volumes.Count == 0;

            if (alreadyIdle)
                return;

            long previous = Policy.WorldId;
            Reset();
            Configure(0);

            Debug.Log($"[PCGLive] 已离开世界 {previous}：体积/账本/内容缓存已清空，此后不再接受内容包");
        }

        /// <summary>
        /// 收到一版内容包（<b>网络线程</b>）。复制一份再切主线程，落地会建 Actor、跑生成。
        /// </summary>
        public static void OnPackReceived(PcgLivePackMessage message)
        {
            if (message == null)
                return;

            PcgLivePackMessage copy = null;
            string error = null;

            try
            {
                string json = PcgLivePackJson.ToCanonicalJson(message);

                if (!PcgLivePackJson.TryParse(json, out copy, out error))
                {
                    LastError = error;
                    Debug.LogError($"[PCGLive] 内容包无法解析，已丢弃：{error}");
                    return;
                }
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Debug.LogError($"[PCGLive] 内容包复制失败，已丢弃：{ex.GetType().Name}: {ex.Message}");
                return;
            }

            Scripting.InvokeOnUpdate(() => Apply(copy));
        }

        /// <summary>
        /// 收到一封线上内容包信封（<b>网络线程</b>）：拆封、核对信封与内容是否一致，再走同一条落地路径。
        /// </summary>
        /// <remarks>
        /// 信封只解决"字节到了、装对了"。世界是否匹配、修订是否前进、签名是否有效仍由
        /// <see cref="Apply"/> 里的 <c>PcgLivePackPolicy</c> 裁决——两处判据分开，
        /// 才不会出现"信封说合法、内容说非法"却没人拒绝的缝。
        /// </remarks>
        public static void OnWireReceived(PcgLivePackWireMessage message)
        {
            if (message == null)
                return;

            if (!message.TryGetPack(out var pack, out string error))
            {
                LastError = error;
                Debug.LogError($"[PCGLive] 内容包信封无法拆开，已丢弃：{error}");
                return;
            }

            OnPackReceived(pack);
        }

        /// <summary>
        /// 在主线程落地一版内容包。返回是否真的提交并写进了场景。
        /// </summary>
        public static bool Apply(PcgLivePackMessage pack)
        {
            if (pack == null)
                return false;

            Policy.NowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            Policy.AppliedRevision = Ledger.AppliedRevision;

            if (!Policy.TryAuthorize(pack, out string error))
            {
                LastError = error;
                Debug.LogError($"[PCGLive] 内容包 #{pack.Revision} 未通过授权，已拒绝：{error}");
                return false;
            }

            if (!Ledger.Begin(
                    pack.Revision, pack.PackId, pack.BaseRevision, pack.Snapshot, pack.ClimateKey, out error))
            {
                LastError = error;
                Debug.LogWarning($"[PCGLive] 内容包 #{pack.Revision} 不能开始暂存：{error}");
                return false;
            }

            for (int i = 0; i < (pack.Chunks?.Length ?? 0); i++)
            {
                var content = ToContent(pack.Chunks[i], pack.ClimateKey);

                if (!Ledger.Accept(content, out error))
                {
                    // 一块坏了就整版不落地：半版内容比旧版更糟，而且没有修订号能描述它。
                    Ledger.Abandon();
                    LastError = error;
                    Debug.LogError($"[PCGLive] 内容包 #{pack.Revision} 的分块被拒，整版丢弃：{error}");
                    return false;
                }
            }

            // 分块边长定不下来时不能先提交：账本一旦前进，下一版会以为这一版已经落地。
            if ((pack.Chunks?.Length ?? 0) > 0 && ResolveChunkSize() <= 0.0f)
            {
                Ledger.Abandon();
                LastError = "分块边长为 0：配置 PcgLiveClientBridge.ChunkSize，或先启动 ChunkBasedSceneSystem。";
                Debug.LogError($"[PCGLive] 内容包 #{pack.Revision} 无法确定分块边长，已拒绝落地：{LastError}");
                return false;
            }

            Ledger.MarkComplete(pack.RemovedChunks);

            if (!Ledger.TryCommit(out var upserts, out var removals, out error))
            {
                Ledger.Abandon();
                LastError = error;
                Debug.LogError($"[PCGLive] 内容包 #{pack.Revision} 提交失败：{error}");
                return false;
            }

            // 跳过数按"这一版里跳过了几块"报，而不是会话累计——累计数在日志里看不出这一版做了什么。
            long skippedBefore = SkippedChunkCount;

            Land(upserts, removals);

            LastError = string.Empty;
            LastPackId = pack.PackId ?? string.Empty;
            Debug.Log($"[PCGLive] 内容包 #{pack.Revision} 已落地：发 {upserts.Count} 块（其中跳过重算 {SkippedChunkCount - skippedBefore} 块），" +
                      $"删 {removals.Count} 块；{Ledger.Describe()}；{ContentCache.Describe()}");

            return true;
        }

        /// <summary>把一个外部体积固定到某个分块键（不自动建体积时由游戏代码登记）。</summary>
        public static void RegisterVolume(long chunkKey, PCGVolume volume)
        {
            if (volume == null)
                return;

            // 同一个键换体积时，旧体积必须先解除接管：否则它仍被登记为"线上内容驱动"，
            // 天气桥不再维护它，而它已经不在 Volumes 里、永远不会被删除或更新。
            if (Volumes.TryGetValue(chunkKey, out var previous) && previous != null && previous != volume)
            {
                PCGLiveVolumeRegistry.Unmark(previous);

                if (CreatedByBridge.Remove(chunkKey))
                    Actor.Destroy(previous);
            }

            Landed.Remove(chunkKey);
            Volumes[chunkKey] = volume;
            CreatedByBridge.Remove(chunkKey);
            PCGLiveVolumeRegistry.MarkLiveDriven(volume);
        }

        /// <summary>当前由本桥管理的分块体积数（诊断用）。</summary>
        public static int VolumeCount => Volumes.Count;

        /// <summary>
        /// 一行诊断（<c>/pcg status</c> 用）：世界身份、账本修订、体积数、跳过统计与最近失败。
        /// </summary>
        /// <remarks>
        /// 没有这一行，"内容包到底有没有落地"只能靠翻日志；而落地是网络线程 + 主线程两段拼起来的，
        /// 出问题时最先要回答的正是"现在接受哪个世界、已经停在第几版"。
        /// </remarks>
        public static string StatusText() =>
            $"世界 {(Policy.WorldId == 0 ? "未进入（拒收一切）" : Policy.WorldId.ToString())}；" +
            $"修订 {Ledger.AppliedRevision}" +
            (string.IsNullOrEmpty(Ledger.AppliedPackId) ? string.Empty : $"（{Ledger.AppliedPackId}）") +
            $"；体积 {Volumes.Count}；生成 {GeneratedChunkCount}、跳过 {SkippedChunkCount}；" +
            ContentCache.Describe() +
            (string.IsNullOrEmpty(LastError) ? string.Empty : $"；最近失败：{LastError}");

        /// <summary>世界重载/切图时清空：销毁本桥建的体积并重置账本。</summary>
        /// <remarks>
        /// 账本必须一起重置。新世界的修订号从 1 开始，而账本若记着上一个世界的"已应用修订 37"，
        /// 新世界的第一版会撞上"拒绝回放"，此后每一版都被拒——客户端永远停在上一个世界的内容里，
        /// 而消息本身是完全合法的。同样要清掉的是跳过判据与内容缓存：它们描述的是旧世界的分块。
        /// </remarks>
        public static void Reset()
        {
            foreach (var pair in Volumes)
            {
                var volume = pair.Value;

                if (volume == null)
                    continue;

                PCGLiveVolumeRegistry.Unmark(volume);

                if (CreatedByBridge.Contains(pair.Key))
                    Actor.Destroy(volume);
            }

            Volumes.Clear();
            CreatedByBridge.Clear();
            Landed.Clear();
            ContentCache.Clear();
            Ledger.Reset();
            PCGLiveVolumeRegistry.Clear();
            LastError = string.Empty;
            LastPackId = string.Empty;
            GeneratedChunkCount = 0;
            SkippedChunkCount = 0;
        }

        // ---- 补块请求 ------------------------------------------------------

        /// <summary>
        /// 用账本"已应用修订 + 当前持有的块"组一份补块请求：视野内缺失或停在旧修订的分块写进
        /// <c>NeededChunks</c>，确实属于当前修订的块写进 <c>HeldChunks</c>。
        /// </summary>
        /// <remarks>
        /// 基线 0 的 AOI 子包只描述视野里的那几块，其余块的内容仍停在上一修订，但账本已经
        /// 前进到新修订。把那些块当作"已持有当前修订"报给服务端，服务端的 diff 会认为它们
        /// 不需要重发，玩家走进视野时就会看到旧内容。所以这里只报当前修订的块为持有，
        /// 旧块明确点名要——服务端返回的子包仍然要签名、并走同一条落地账本。
        /// 返回 null 表示暂无可请求的内容（分块边长未知，或视野内都是当前内容）。
        /// </remarks>
        public static PcgLiveChunkRequestMessage BuildChunkRequest(
            IReadOnlyList<Vector3> viewers, float radius, int maxChunks)
        {
            if (viewers == null || viewers.Count == 0)
                return null;

            float chunkSize = ResolveChunkSize();

            if (chunkSize <= 0.0f)
            {
                LastError = "分块边长为 0：无法把视野换算成分块键去请求补发。";
                return null;
            }

            // 半径留空时按"两格外"算：补块的目的就是补视野边缘外一点，
            // 精确半径由调用方（区域运行时）按相机距离给，这里只兜底。
            if (!(radius > 0.0f))
                radius = RequestRadius > 0.0f ? RequestRadius : chunkSize * 2.0f;

            var plan = PCGLiveChunkRequests.Build(
                Ledger, viewers, radius, chunkSize, maxChunks, null, PrefetchRadius);

            if (plan.IsEmpty)
                return null;

            var viewerX = new float[viewers.Count];
            var viewerZ = new float[viewers.Count];

            for (int i = 0; i < viewers.Count; i++)
            {
                viewerX[i] = viewers[i].X;
                viewerZ[i] = viewers[i].Z;
            }

            return new PcgLiveChunkRequestMessage
            {
                Format = PcgLiveProtocol.Format,
                WorldId = Policy.WorldId,
                AppliedRevision = plan.AppliedRevision,
                HeldChunks = plan.HeldCurrent.ToArray(),
                NeededChunks = plan.Needed.ToArray(),
                ViewerX = viewerX,
                ViewerZ = viewerZ,
                Radius = Math.Max(0.0f, radius),
                KeepRadius = Math.Max(0.0f, radius),
                ChunkSize = chunkSize,
                MaxChunks = maxChunks,
                RequestedAtUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            };
        }

        /// <summary>
        /// 组一份补块请求并发上行；没有要补的块（或网络没就绪）时返回 false，不产生空请求。
        /// </summary>
        /// <param name="viewers">观察者世界坐标（通常只有本地玩家）。</param>
        /// <param name="radius">AOI 半径；0 表示用 <see cref="RequestRadius"/> 或两格。</param>
        /// <param name="maxChunks">一次最多要多少块。</param>
        /// <remarks>
        /// 服务端的答复只有两种：自己手上更新就补一整版，否则如实说"已是最新"。
        /// 所以这一层不做重试——重复请求不会让服务端变出新版，只会让日志变成噪声。
        /// 发送时机由调用方决定（区域运行时按节流调用，见 <c>RegionContentRuntime.Tick</c>）。
        /// </remarks>
        public static async Task<bool> TrySendChunkRequestAsync(
            IReadOnlyList<Vector3> viewers, float radius, int maxChunks)
        {
            var request = BuildChunkRequest(viewers, radius, maxChunks);

            if (request == null)
                return false;

            var network = HundunWorld.Game.HundunWorldGame.Instance?.NetworkManager;

            if (network == null)
            {
                LastError = "网络未就绪，补块请求未发送。";
                return false;
            }

            try
            {
                bool sent = await network.SendAsync(PcgLiveChunkRequestWireMessage.FromRequest(request));
                Debug.Log($"[PCGLive] 补块请求已发送：世界 {request.WorldId} 修订 {request.AppliedRevision}，" +
                          $"要 {request.NeededChunks.Length} 块（{sent}）");
                return sent;
            }
            catch (Exception ex)
            {
                LastError = $"补块请求发送异常：{ex.GetType().Name}: {ex.Message}";
                Debug.LogWarning($"[PCGLive] {LastError}");
                return false;
            }
        }

        // ---- 落地 ----------------------------------------------------------

        private static void Land(List<PCGChunkContent> upserts, List<long> removals)
        {
            float chunkSize = ResolveChunkSize();

            for (int i = 0; i < upserts.Count; i++)
            {
                if (chunkSize <= 0.0f)
                {
                    LastError = "分块边长为 0：配置 PcgLiveClientBridge.ChunkSize，或先启动 ChunkBasedSceneSystem。";
                    Debug.LogError($"[PCGLive] 无法落地分块 ({upserts[i].ChunkX},{upserts[i].ChunkZ})：{LastError}");
                    continue;
                }

                ApplyChunk(upserts[i], chunkSize);
            }

            for (int i = 0; i < removals.Count; i++)
                RemoveChunk(removals[i]);
        }

        private static float ResolveChunkSize()
        {
            if (ChunkSize > 0.01f)
                return ChunkSize;

            var loader = ChunkBasedSceneSystem.Instance?.ChunkLoader;

            if (loader != null && loader.ChunkSize > 0.01f)
                return loader.ChunkSize;

            return 0.0f;
        }

        private static void ApplyChunk(PCGChunkContent content, float chunkSize)
        {
            long key = content.Key;
            var center = new Vector3(
                (content.ChunkX + 0.5f) * chunkSize,
                0.0f,
                (content.ChunkZ + 0.5f) * chunkSize);

            var volume = GetOrCreateVolume(key, content.ChunkX, content.ChunkZ, center, chunkSize);

            if (volume == null)
                return;

            string hash = content.ContentHash;

            if (string.IsNullOrEmpty(hash))
                hash = content.EnsureHash();

            // 同一体积、同一分块边长、同一内容哈希：体积显示的已经就是这份内容，
            // 重编重生成只会把完全相同的 Actor 拆掉再建一遍（并让玩家看到一帧空档）。
            // 这不是"信任客户端"：哈希是服务端算进包里、账本逐块验过的。
            if (Landed.TryGetValue(key, out var landed) &&
                ReferenceEquals(landed.Volume, volume) &&
                string.Equals(landed.ContentHash, hash, StringComparison.Ordinal) &&
                Math.Abs(landed.ChunkSize - chunkSize) <= 0.001f)
            {
                SkippedChunkCount++;
                ContentCache.Put(content);
                return;
            }

            volume.Transform = new Transform(center, Quaternion.Identity, Vector3.One);
            volume.GraphPath = content.Graph;
            volume.Seed = content.Seed;
            volume.Mode = PCGGenerationMode.Runtime;

            // 一格一个体积：分区只用来让流式窗口有\"格子\"这个单位，最细格就是分块本身。
            volume.Partitioned = true;
            volume.PartitionCellSize = chunkSize;
            volume.PartitionWorldVersion++;

            volume.Streaming = true;
            volume.StreamChunkSize = chunkSize;
            volume.StreamRadius = 0.0f;
            volume.StreamKeepRadius = chunkSize * 1.5f;
            volume.StreamCellsPerRequest = 1;
            volume.StreamCenter = center;

            // 分块体积只覆盖自己那一格，窗口不跟相机：相机在别处时窗口里根本不含这一格。
            // 服务器已经按 AOI 裁过包，落地就立即生成；窗口字段保留给将来的卸载驱动。
            volume.StreamFollowTarget = null;

            ApplyGraph(volume, content);
            ApplyParameters(volume, content);

            // 图可能换了内容却没换结构（只改常量），结构哈希看不出来；一次新版本就该重编重算。
            volume.InvalidateCompilation();

            bool generated = volume.Generate();

            if (!generated)
            {
                LastError = $"分块 ({content.ChunkX},{content.ChunkZ}) 生成失败（图缺失或编译失败）。";
                Debug.LogWarning($"[PCGLive] {LastError}");

                // 失败不记入"已落地"：下一版重发这一块时必须重新走一遍，
                // 否则这条块会永远停在"看起来落地过、实际是空的"的状态。
                Landed.Remove(key);
                return;
            }

            Landed[key] = new LandedChunk
            {
                Volume = volume,
                ContentHash = hash,
                ChunkSize = chunkSize,
            };

            GeneratedChunkCount++;
            ContentCache.Put(content);
        }

        private static void ApplyGraph(PCGVolume volume, PCGChunkContent content)
        {
            if (string.IsNullOrWhiteSpace(content.GraphJson))
            {
                volume.GraphResolver = null;
                return;
            }

            if (!PCGGraphJson.TryParse(content.GraphJson, out var graph, out string error))
            {
                LastError = $"分块 ({content.ChunkX},{content.ChunkZ}) 的内嵌图解析失败：{error}";
                Debug.LogError($"[PCGLive] {LastError}");
                volume.GraphResolver = null;
                return;
            }

            // 包里带图时客户端必须用它，而不是磁盘上同名的旧图。
            // 只回答这一张图自己的名字：子图引用仍交给磁盘。否则一张带子图节点的内嵌图
            // 会把根图当成自己的每个子图，检视阶段就成环。
            // 空名字永远回答：只带 GraphJson、没有图名的分块走的就是这条（见 PCGVolume 的解析器语义）。
            string embeddedName = graph.Name ?? string.Empty;
            string chunkGraph = content.Graph ?? string.Empty;

            volume.GraphResolver = name =>
            {
                if (string.IsNullOrEmpty(name))
                    return graph;

                if (!string.IsNullOrEmpty(chunkGraph) &&
                    string.Equals(name, chunkGraph, StringComparison.Ordinal))
                    return graph;

                return !string.IsNullOrEmpty(embeddedName) &&
                       string.Equals(name, embeddedName, StringComparison.Ordinal)
                    ? graph
                    : null;
            };
        }

        private static void ApplyParameters(PCGVolume volume, PCGChunkContent content)
        {
            var desired = new List<PCGParameterOverride>(content.Params?.Length ?? 0);

            if (content.Params != null)
            {
                for (int i = 0; i < content.Params.Length; i++)
                {
                    var parameter = content.Params[i];

                    if (parameter == null || string.IsNullOrEmpty(parameter.Name))
                        continue;

                    desired.Add(new PCGParameterOverride
                    {
                        ParameterName = parameter.Name,
                        Value = ScenarioValue(parameter),
                        ApplyMap = false,
                    });
                }
            }

            var merged = new List<PCGParameterOverride>((volume.ParameterOverrides?.Length ?? 0) + desired.Count);
            var weather = RegionWeatherPcgBridge.Active;

            bool changed = PCGLiveParameterMerge.Merge(
                volume.ParameterOverrides,
                desired,
                name => weather != null && weather.OwnsParameter(volume, name),
                merged);

            if (changed)
                volume.ParameterOverrides = merged.ToArray();
        }

        private static PCGParameterValue ScenarioValue(PCGSceneParam parameter)
        {
            switch ((parameter.Kind ?? string.Empty).ToLowerInvariant())
            {
            case "int":
                return PCGParameterValue.FromInt((int)parameter.Number);
            case "bool":
                return PCGParameterValue.FromBool(parameter.Number != 0.0f);
            case "vector":
                return PCGParameterValue.FromVector(parameter.Vector);
            case "text":
            case "string":
            case "polygon":
            case "spline":
                return PCGParameterValue.FromString(parameter.Text ?? string.Empty);
            default:
                return PCGParameterValue.FromFloat(parameter.Number);
            }
        }

        private static PCGVolume GetOrCreateVolume(
            long key, int chunkX, int chunkZ, Vector3 center, float chunkSize)
        {
            if (Volumes.TryGetValue(key, out var existing) && existing != null)
                return existing;

            if (!AutoCreateVolumes)
            {
                LastError = $"分块 ({chunkX},{chunkZ}) 没有已登记的体积，且自动建体积已关闭。";
                Debug.LogWarning($"[PCGLive] {LastError}");
                return null;
            }

            var host = GetOrCreateHost();

            if (host == null)
                return null;

            var volume = new PCGVolume { Name = $"PCGLiveChunk_{chunkX}_{chunkZ}" };

            if (!PCGActors.TrySpawn(volume, host))
            {
                LastError = $"分块 ({chunkX},{chunkZ}) 的体积生成失败。";
                Debug.LogError($"[PCGLive] {LastError}");
                return null;
            }

            float half = chunkSize * 0.5f;
            float halfHeight = Math.Max(1.0f, ChunkHeight) * 0.5f;

            volume.Volume = new BoundingBox(
                new Vector3(-half, -halfHeight, -half),
                new Vector3(half, halfHeight, half));

            Volumes[key] = volume;
            CreatedByBridge.Add(key);
            PCGLiveVolumeRegistry.MarkLiveDriven(volume);

            return volume;
        }

        private static Actor GetOrCreateHost()
        {
            var host = Level.FindActor(HostName);

            if (host != null)
                return host;

            host = new EmptyActor { Name = HostName };

            if (!PCGActors.TrySpawn(host, null))
            {
                LastError = "线上内容分块宿主 Actor 生成失败。";
                Debug.LogError($"[PCGLive] {LastError}");
                return null;
            }

            return host;
        }

        private static void RemoveChunk(long key)
        {
            if (!Volumes.TryGetValue(key, out var volume))
                return;

            Volumes.Remove(key);

            // 体积没了，跳过判据也失去意义：下一次这格再进视野时必须重新落地。
            Landed.Remove(key);

            if (volume == null)
                return;

            PCGLiveVolumeRegistry.Unmark(volume);

            // 外部登记的体积归场景所有，只解除线上内容的接管，不销毁。
            if (CreatedByBridge.Remove(key))
                Actor.Destroy(volume);
        }

        private static PCGChunkContent ToContent(PcgLiveChunkPayload payload, string packClimateKey)
        {
            var content = new PCGChunkContent
            {
                ChunkX = payload.X,
                ChunkZ = payload.Z,
                Graph = payload.Graph ?? string.Empty,
                Seed = payload.Seed,
                ClimateKey = string.IsNullOrEmpty(payload.ClimateKey) ? packClimateKey : payload.ClimateKey,
                GraphJson = payload.GraphJson ?? string.Empty,
                RemovedLayers = payload.RemovedLayers ?? Array.Empty<string>(),
                ContentHash = payload.ContentHash ?? string.Empty,
            };

            var parameters = new PCGSceneParam[payload.Params?.Length ?? 0];

            for (int i = 0; i < parameters.Length; i++)
            {
                var source = payload.Params[i];

                parameters[i] = source == null
                    ? new PCGSceneParam()
                    : new PCGSceneParam
                    {
                        Name = source.Name ?? string.Empty,
                        Kind = string.IsNullOrEmpty(source.Kind) ? "Float" : source.Kind,
                        Number = source.Number,
                        Vector = new Vector3(source.X, source.Y, source.Z),
                        Text = source.Text ?? string.Empty,
                    };
            }

            content.Params = parameters;

            return content;
        }

        /// <summary>一块"已真正落地"的记录：哪个体积、哪份内容、按多大的格子。</summary>
        private sealed class LandedChunk
        {
            public PCGVolume Volume;
            public string ContentHash = string.Empty;
            public float ChunkSize;
        }
    }
}