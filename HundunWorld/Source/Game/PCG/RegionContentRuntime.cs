using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FlaxEngine;
using Horizon.Game.Message.Network;
using Horizon.Game.Message.Security;
using Horizon.Planet;
using Horizon.Planet.Content;
using HundunWorld.Game.Chat;
using HundunWorld.Game.Planet;
using PCG.Execution;
using PCG.Runtime;

namespace HundunWorld.Game.PCG
{
    /// <summary>
    /// 区域内容的客户端落地层：收包 → 验签 → 结构校验 → 换覆盖层 → 重建脏 patch。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么不复用 <see cref="PcgSceneClientBridge"/>：</b>那条链落地的是"整场景文档 + PCG 体积"，
    /// 而区域内容改的是<b>星球高度场</b>（<see cref="HeightOverlay"/>）与群落规则。
    /// 两者的校验、版本语义与脏区计算都不同；硬塞进一条链会让"地形改没改"和"体积建没建"
    /// 变成同一个布尔值，出问题时无法区分。
    /// </para>
    /// <para>
    /// <b>线程：</b>收到消息在网络线程，一切落地（采样器更新、建 Actor、重建 patch）在主线程。
    /// 与旧链同一条纪律。
    /// </para>
    /// </remarks>
    public static class RegionContentRuntime
    {
        /// <summary>区域文档文件扩展名（GM 外部编辑用，与 .pcgscene 区分）。</summary>
        public const string Extension = ".pcgregion";

        private static readonly object Gate = new object();
        private static readonly Dictionary<long, PcgRegionDoc> Documents = new Dictionary<long, PcgRegionDoc>();
        private static readonly Dictionary<long, PcgRegionDoc> Working = new Dictionary<long, PcgRegionDoc>();

        /// <summary>上一次把图层落到哪个区；换区时要先把旧区的体积清掉。</summary>
        private static long _layerRegion;

        /// <summary>已经向服务端登记过的关注区域（0 = 还没登记成功）。</summary>
        /// <remarks>
        /// 不能在发出订阅包时就当成"登记成功"：网络可能还没认证完、网关可能刚重启，
        /// 服务端的订阅表是进程内的，丢一次就再也收不到该区的广播。
        /// 这里只在**本地确认要重报**时更新，实际送达由周期性心跳保证。
        /// </remarks>
        private static long _subscribedRegion;

        /// <summary>下一次重报订阅的时刻（<see cref="Time.GameTime"/> 秒）。</summary>
        private static float _nextSubscribeAt;

        /// <summary>没有当前区文档时，下一次重试补发的时刻（秒）。</summary>
        private static float _nextSyncRetryAt;

        /// <summary>
        /// 断线重连后还要额外补发几次（广播只送达"推送那一刻在线"的人）。
        /// <para>
        /// 用次数而不是一个 bool：连接恢复事件可能早于认证/角色绑定，第一次补发会被服务端拒；
        /// 留几次 5 秒后的重试，才能跨过那段时序。
        /// </para>
        /// </summary>
        private static int _forceSyncAttempts;

        /// <summary>已挂接 ConnectedStateChanged 的网络实例；换实例时重挂。</summary>
        private static object _hookedNetwork;

        /// <summary>订阅心跳周期：服务端订阅表是进程内状态，靠周期重报自愈网关重启/丢包/重连。</summary>
        private const float SubscribeHeartbeatSeconds = 20.0f;

        /// <summary>没有文档时的补发重试周期。</summary>
        private const float SyncRetrySeconds = 5.0f;

        /// <summary>
        /// 同一区域连续补发多少次仍没有文档就停下。
        /// <para>
        /// 区域本来就没有编辑时，服务端会一直回"还没有任何编辑"；无限重试等于每 5 秒
        /// 向服务端问一次空答案。停下之后仍由广播覆盖后续编辑，不会漏内容。
        /// </para>
        /// </summary>
        private const int MaxSyncAttemptsWithoutDoc = 12;

        /// <summary>当前区域连续补发仍未拿到文档的次数。</summary>
        private static int _syncAttemptsWithoutDoc;

        /// <summary>
        /// 最近一次**真正落到某个驱动实例**上的版本：驱动引用 + 区域 + 修订。
        /// </summary>
        /// <remarks>
        /// <para>
        /// "缓存里有这一版"与"这一版已经落到当前场景"是两件事：<see cref="Documents"/> 是静态的，
        /// 场景重载、退回登录、重新进世界都还在，而驱动的覆盖层是新建的（空的）。
        /// 没有这三个标记时，服务端补发的"同一修订"会被版本闸当成重复丢在门外，
        /// 于是校验、重建、图层一次都不跑——表现就是"PCG 画过的地形有时加载不出来"。
        /// </para>
        /// <para>
        /// 标记只用于**跳过白跑**，不用于信任：驱动引用或覆盖层状态对不上时一律重新落地，
        /// 落地本身是幂等的（只重建受影响 patch）。
        /// </para>
        /// </remarks>
        private static PlanetNearFieldDriver _appliedDriver;
        private static long _appliedRegion;
        private static int _appliedRevision;

        private static List<HeightOp> _editOps = new List<HeightOp>();

        /// <summary>地形编辑后需要按新地面重生成的体积（一帧一个，等地形重传落地后再跑）。</summary>
        private static readonly List<PCGVolume> _volumeRefreshQueue = new List<PCGVolume>();
        private static readonly HashSet<PCGVolume> _volumeRefreshQueued = new HashSet<PCGVolume>();

        /// <summary>
        /// 体积刷新"等地形重传"的等待帧数。正常情况下几帧就等到；
        /// 超过上限就按当前地面先跑（宁可少等一点，也不能因为流送一直在忙而永远不刷新）。
        /// </summary>
        private static int _volumeRefreshWaitFrames;

        /// <summary>最多等多少帧（≈3 秒@60fps）。</summary>
        private const int MaxVolumeRefreshWaitFrames = 180;

        /// <summary>撤销快照（算子数组 + 群落密度）。最多 <see cref="MaxUndoSteps"/> 步。</summary>
        private static readonly List<EditSnapshot> _undo = new List<EditSnapshot>();

        /// <summary>撤销步数上限：够改错，又不会把内存拖成一个无界列表。</summary>
        public const int MaxUndoSteps = 32;

        private struct EditSnapshot
        {
            public HeightOp[] Ops;
            public float[] Density;
            public CityPlan[] Cities;
        }

        /// <summary>正在编辑的区域（0 = 没有会话）。</summary>
        public static long EditRegionId { get; private set; }

        /// <summary>会话基线修订（服务器当前版）。</summary>
        public static int EditBaseRevision { get; private set; }

        /// <summary>会话基线内容哈希（提交时写进 BaseHash）。</summary>
        public static string EditBaseHash { get; private set; } = string.Empty;

        /// <summary>会话里正在编辑的文档（本地预览用）。</summary>
        public static PcgRegionDoc EditDoc { get; private set; }

        /// <summary>会话是否已就绪（拿到租约文档）。</summary>
        public static bool HasEditSession => EditRegionId != 0 && EditDoc != null;

        /// <summary>当前区域最近一版文档（没有则为 null）。</summary>
        public static PcgRegionDoc CurrentDoc { get; private set; }

        /// <summary>
        /// 最近一次"开始编辑"被拒的原因（面板直接显示）。
        /// <para>没有它时面板只能停在"已请求…"，操作者看不到服务端到底说了什么——
        /// 而拒绝原因（未启用 ScriptedSpawn / 没有 WorldPcg 位 / 别人占着租约）恰恰是下一步该做什么。</para>
        /// </summary>
        public static string LastEditError { get; private set; } = string.Empty;

        /// <summary>租约请求已发出、还在等服务端回执。</summary>
        public static bool EditPending { get; private set; }

        /// <summary>本次租约请求已经等了多久（秒）。</summary>
        public static float EditPendingSeconds { get; private set; }

        /// <summary>当前区域的群落规则（没有则为 null，调用方按基础规则处理）。</summary>
        public static BiomeRules CurrentBiome => CurrentDoc?.Biome;

        /// <summary>
        /// 散布应使用的规则：编辑会话里用本地草稿（预览跟着手走），否则用已落地的权威版。
        /// <para>城市派生出的排除区（街区/路面）在这里并进规则，所以"城里不长树"不依赖文档作者手写。</para>
        /// </summary>
        public static BiomeRules ActiveBiomeRules =>
            RegionCityAdapter.BuildBiome(EditDoc ?? CurrentDoc);

        /// <summary>收到一版区域文档（<b>网络线程</b>）。</summary>
        public static void OnUpdateReceived(PcgSceneUpdateMessage message)
        {
            if (message == null || string.IsNullOrEmpty(message.Document))
                return;

            // 网络层拥有消息对象，不能跨线程长期持有：复制出落地需要的字段。
            var copy = new PcgSceneUpdateMessage
            {
                Revision = message.Revision,
                Checksum = message.Checksum ?? string.Empty,
                Document = message.Document,
                OperatorCharacterId = message.OperatorCharacterId,
                IssuedAtUnixMs = message.IssuedAtUnixMs,
                IsSnapshot = message.IsSnapshot,
                Signature = message.Signature ?? string.Empty,
                SignatureKeyId = message.SignatureKeyId ?? string.Empty,
                RegionId = message.RegionId,
                BaseHash = message.BaseHash ?? string.Empty,
            };

            Scripting.InvokeOnUpdate(() => Apply(copy));
        }

        /// <summary>
        /// 每帧重试一次"首次对齐"：驱动与网络都可能晚于进世界那一刻就绪，
        /// 只在 OnStart 发一次会静默漏掉（表现是进世界后一直看不到别人改过的地形）。
        /// </summary>
        public static void Tick()
        {
            // 线上内容补块：只在这里做，因为只有主线程知道玩家现在在哪，而请求必须带观察者坐标。
            // 节流 + 只在"收到过内容"之后才发，免得一条空管线每帧向服务端问一遍。
            TickLiveChunkRequest();

            // 体积刷新与"首次对齐"无关：它每帧都要有机会消化（一次只跑一个，等地形重传落地）。
            TickVolumeRefresh();

            // 缓存里已经有这一区的文档、但当前场景还没落地（重进世界、驱动晚就绪、补发被版本闸挡掉）：
            // 每帧检查一次，落地后 CurrentDoc 非空，这里随即变成一次空判断。
            TickCachedRegionApply();

            // 先记等待时长：租约等待可能发生在任何时候。
            if (EditPending)
                EditPendingSeconds += Time.DeltaTime;

            // 连接（重）建立时把对齐状态清掉：服务端的订阅表跟着连接走，断线就没了。
            EnsureConnectionHook();

            // 订阅心跳 + 缺文档重试：这两件事必须持续跑，而不是"进世界时做一次"。
            // 之前只做一次，任何一次失败（网络未就绪、网关重启、断线重连）都会让这台客户端
            // 整局收不到该区的广播——表现正是"远程客户端的地形/PCG 内容不更新"。
            TickRegionAlignment();
        }

        /// <summary>挂接连接状态事件；换 NetworkManager 实例时重挂。</summary>
        private static void EnsureConnectionHook()
        {
            var network = HundunWorldGame.Instance?.NetworkManager;

            if (network == null || ReferenceEquals(_hookedNetwork, network))
                return;

            _hookedNetwork = network;

            try
            {
                network.ConnectedStateChanged += OnConnectionStateChanged;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[PCG] 挂接连接状态失败（不影响订阅心跳）：" + ex.Message);
            }
        }

        /// <summary>连接恢复：重新登记订阅，并强制补发一次当前区域文档（断线期间可能错过了广播）。</summary>
        private static void OnConnectionStateChanged(bool connected)
        {
            if (!connected)
                return;

            _subscribedRegion = 0;
            _nextSubscribeAt = 0.0f;
            _nextSyncRetryAt = 0.0f;
            _forceSyncAttempts = 3;
            _syncAttemptsWithoutDoc = 0;

            Debug.Log("[PCG] 连接已恢复：将重新登记区域订阅并补发当前区域文档。");
        }

        /// <summary>
        /// 周期性把"我在哪个区"重新登记给服务端，并在还没有该区文档时重试补发。
        /// </summary>
        /// <remarks>
        /// <para>
        /// 订阅包很小（一个 region id），20 秒一次的开销可以忽略；换来的是自愈能力：
        /// 网关重启、订阅包丢失、登录时网络尚未就绪、断线重连，都只需要等一个心跳。
        /// </para>
        /// <para>
        /// 补发只在"本地还没有该区文档"时重试。已经有文档就不再周期拉全量——
        /// 重连漏掉的那一版由 <see cref="OnConnectionStateChanged"/> 的强制补发兜住。
        /// </para>
        /// </remarks>
        private static void TickRegionAlignment()
        {
            if (HundunWorldGame.Instance?.NetworkManager == null)
                return;

            var driver = FindDriver();

            if (driver == null)
                return;

            long regionId = driver.CurrentFrame.Key.ToId();

            if (regionId <= 0)
                return;

            float now = Time.GameTime;

            if (_subscribedRegion != regionId || now >= _nextSubscribeAt)
            {
                bool changed = _subscribedRegion != regionId;

                if (WorldScriptClient.Instance.SubscribeRegions(new[] { regionId }))
                {
                    _subscribedRegion = regionId;
                    _nextSubscribeAt = now + SubscribeHeartbeatSeconds;

                    if (changed)
                        Debug.Log($"[PCG] 已登记关注区域 {regionId}（每 {SubscribeHeartbeatSeconds:0} 秒重报一次）。");
                }
                else
                {
                    // 网络还没就绪：2 秒后再试，不能把这一次当成已完成。
                    _nextSubscribeAt = now + 2.0f;
                }
            }

            bool hasDoc;

            lock (Gate)
                hasDoc = Documents.ContainsKey(regionId);

            if (hasDoc)
            {
                _syncAttemptsWithoutDoc = 0;
            }

            if (now >= _nextSyncRetryAt)
            {
                bool needSync = false;

                if (!hasDoc && _syncAttemptsWithoutDoc < MaxSyncAttemptsWithoutDoc)
                {
                    _syncAttemptsWithoutDoc++;
                    needSync = true;
                }
                else if (hasDoc && _forceSyncAttempts > 0)
                {
                    _forceSyncAttempts--;
                    needSync = true;
                }

                if (needSync)
                {
                    _nextSyncRetryAt = now + SyncRetrySeconds;
                    WorldScriptClient.Instance.RequestPcgRegionSyncSilently(regionId);
                }
                else if (!hasDoc)
                {
                    // 空区域：停止轮询，等广播或换区。
                    _nextSyncRetryAt = now + 60.0f;
                }
            }
        }

        /// <summary>
        /// 当前区域在缓存里有文档、但当前场景还没落地时，把它补落地。
        /// </summary>
        /// <remarks>
        /// <para>
        /// 补的是"缓存了 ≠ 落地了"这条缝：<see cref="Documents"/> 是静态的，场景重载、退回登录、
        /// 重新进世界都还在，而驱动的覆盖层是新建的；服务端补发的同一修订又会被版本闸当作重复。
        /// 三条路都断了之后，地形就停在基础高度上——这正是"PCG 画过的地形有时加载不出来"。
        /// </para>
        /// <para>
        /// 落地后 <see cref="CurrentDoc"/> 非空，下一帧这里只做一次空判断，不产生额外开销。
        /// </para>
        /// </remarks>
        private static void TickCachedRegionApply()
        {
            if (CurrentDoc != null)
                return;

            var driver = FindDriver();

            if (driver == null)
                return;

            long regionId = driver.CurrentFrame.Key.ToId();

            if (regionId <= 0)
                return;

            PcgRegionDoc cached;
            lock (Gate)
            {
                Documents.TryGetValue(regionId, out cached);
            }

            if (cached == null)
                return;

            if (IsAppliedToDriver(driver, regionId, cached))
            {
                // 已经落地过（例如 OnRegionChanged 那条路先到了）：只补状态，不重建。
                CurrentDoc = cached;
                return;
            }

            ApplyToDriver(driver, cached);
            ApplyLayers(driver, cached);
            RefreshVolumesAfterTerrainEdit();

            Debug.Log($"[PCG] 区域 {regionId} 命中缓存 #{cached.Revision}，已补落地" +
                      $"（算子 {cached.Terrain?.Ops?.Length ?? 0}）。");
        }

        /// <summary>补块请求的节流间隔：服务端只能"补一整版"或"已是最新"，问得再勤也不会多出内容。</summary>
        private const float LiveChunkRequestIntervalSeconds = 3.0f;
        /// <summary>一次最多要多少块（客户端预算；服务端还会按自己的上限再裁一次）。</summary>
        private const int LiveChunkRequestMaxChunks = 64;

        private static float _nextLiveChunkRequestAt;

        /// <summary>
        /// 按节流问一次"我还缺这些块"。
        /// </summary>
        /// <remarks>
        /// 只在收到过至少一版内容之后才发：那时才有"已应用修订"可报，服务端也才有 diff 的基准。
        /// 观察者取本地玩家 Actor 的世界坐标——它就是服务端算 AOI 的输入，别的坐标源（相机、
        /// 驱动帧局部坐标）都要再换算一次，多一层换算就多一处可能对不上。
        /// </remarks>
        private static void TickLiveChunkRequest()
        {
            if (PcgLiveClientBridge.CurrentWorldId == 0)
                return;

            if (PcgLiveClientBridge.Ledger.AppliedRevision <= 0)
                return;

            float now = Time.GameTime;

            if (now < _nextLiveChunkRequestAt)
                return;

            _nextLiveChunkRequestAt = now + LiveChunkRequestIntervalSeconds;

            var actor = HundunWorldGame.Instance?.LocalPlayerActor;

            if (actor == null)
                return;

            // 失败只记在桥的 LastError 里（`/pcg status` 能看见），不在这里刷日志。
            _ = PcgLiveClientBridge.TrySendChunkRequestAsync(
                new[] { actor.Position }, 0.0f, LiveChunkRequestMaxChunks);
        }

        /// <summary>
        /// 退出世界：把这一局累计的托管状态清干净（文档缓存、首次对齐标记、落地标记、刷新队列）。
        /// </summary>
        /// <remarks>
        /// <para>
        /// 必须清的三样东西，任何一个留下来都会让**下一局**的地形加载出错：
        /// </para>
        /// <list type="number">
        /// <item><b>文档缓存</b>：服务端回滚过一版时，上一局缓存里的更高修订会把权威版当成"旧版本"拒掉，
        /// 于是玩家永远看到回滚前的地形。</item>
        /// <item><b>首次对齐标记</b>：它是静态的，留着就不会再订阅/补发一次；万一这一局的补发没成功，
        /// 整局都等不到内容。</item>
        /// <item><b>落地标记与刷新队列</b>：它们描述的 Actor 已经随场景卸载，留着只会指向失效句柄。</item>
        /// </list>
        /// <para>
        /// 由 <c>HundunWorldGame.CleanupWorldRuntimeForExit</c> 在场景卸载前调用（与
        /// <c>PcgLiveClientBridge.LeaveWorld</c> 同一时序，那时 Actor 还有效）。
        /// </para>
        /// </remarks>
        public static void LeaveWorld()
        {
            lock (Gate)
            {
                Documents.Clear();
            }

            CurrentDoc = null;

            _subscribedRegion = 0;
            _nextSubscribeAt = 0.0f;
            _nextSyncRetryAt = 0.0f;
            _forceSyncAttempts = 0;
            _syncAttemptsWithoutDoc = 0;

            _appliedDriver = null;
            _appliedRegion = 0;
            _appliedRevision = 0;

            _volumeRefreshQueue.Clear();
            _volumeRefreshQueued.Clear();
            _volumeRefreshWaitFrames = 0;

            _layerRegion = 0;
        }

        /// <summary>换区后调用：把该区缓存的文档落到刚切过来的帧上，并向服务端对齐。</summary>
        public static void OnRegionChanged(long regionId)
        {
            // 线上内容包按世界签发：这里的区域 id 就是客户端能拿到的"世界身份"，
            // 换区必须让落地桥跟着换世界——否则新区的包会被"世界不匹配"整包拒掉，
            // 而旧区的分块体积会跟着玩家跨区继续留在世界里。幂等：同区重入是空操作。
            PcgLiveClientBridge.EnterWorld(regionId);

            // 旧区的图层体积是挂在旧区前缀上的：不主动清，它们会跟着玩家跨区继续存在。
            if (_layerRegion != 0 && _layerRegion != regionId)
                ClearLayers(_layerRegion);

            // 城市体块同理：它们是当前区域的实体 Actor，不清理会留在世界里。
            RegionCityRenderer.Clear();

            // 旧区的体积可能跟着换区被清掉：刷新队列里的引用先丢掉，别在新区里重跑旧东西。
            _volumeRefreshQueue.Clear();
            _volumeRefreshQueued.Clear();
            _volumeRefreshWaitFrames = 0;

            CurrentDoc = null;

            // 换区等于换了一份"当前落地物"：标记清掉，新区的文档必须重新落地一次。
            _appliedDriver = null;
            _appliedRegion = 0;
            _appliedRevision = 0;

            PcgRegionDoc cached = null;
            lock (Gate)
            {
                Documents.TryGetValue(regionId, out cached);
            }

            var driver = FindDriver();

            if (cached != null && driver != null && driver.CurrentFrame.Key.ToId() == regionId)
            {
                ApplyToDriver(driver, cached);
                ApplyLayers(driver, cached);
            }

            // 订阅 + 补发：广播只送达"推送那一刻在线"的人，换区后必须自己对齐一次。
            // 这里只是"立刻做一次"，失败也没关系——TickRegionAlignment 会按心跳继续重试。
            var client = WorldScriptClient.Instance;
            bool subscribed = client.SubscribeRegions(new[] { regionId });

            if (subscribed)
            {
                _subscribedRegion = regionId;
                _nextSubscribeAt = Time.GameTime + SubscribeHeartbeatSeconds;
            }
            else
            {
                _subscribedRegion = 0;
                _nextSubscribeAt = 0.0f;
            }

            _nextSyncRetryAt = Time.GameTime + SyncRetrySeconds;
            _syncAttemptsWithoutDoc = 0;
            client.RequestPcgRegionSyncSilently(regionId);
        }

        /// <summary>登记一条租赁返回的文档（GM 编辑会话的基线）。</summary>
        public static void AcceptLeaseDocument(long regionId, string json, int baseRevision)
        {
            if (string.IsNullOrEmpty(json))
                return;

            if (!PcgRegionDocJson.TryParse(json, out var doc, out string error))
            {
                Debug.LogWarning($"[PCG] 租约文档无法解析：{error}");
                return;
            }

            lock (Gate)
            {
                Working[regionId] = doc;
            }

            if (EditRegionId == regionId)
            {
                EditDoc = doc;
                EditBaseRevision = baseRevision;
                EditBaseHash = baseRevision <= 0 ? string.Empty : (doc.ContentHash ?? string.Empty);
                _editOps = new List<HeightOp>(doc.Terrain?.Ops ?? Array.Empty<HeightOp>());
                _undo.Clear();
                EditPending = false;
                LastEditError = string.Empty;
                Debug.Log($"[PCG] 编辑会话就绪：区域 {regionId}，基线 #{baseRevision}。");
            }
        }

        /// <summary>取某个区域已落地的文档（外部编辑器拼提交时当基线用）。</summary>
        public static bool TryGetDoc(long regionId, out PcgRegionDoc doc)
        {
            lock (Gate)
            {
                if (Documents.TryGetValue(regionId, out doc) || Working.TryGetValue(regionId, out doc))
                    return true;
            }

            doc = null;
            return false;
        }

        /// <summary>一句话说清当前状态（<c>/pcg status</c> 用）。</summary>
        public static string StatusText()
        {
            var driver = FindDriver();

            if (driver == null)
                return "场景里没有 PlanetNearFieldDriver，区域内容无处落地。";

            long regionId = driver.CurrentFrame.Key.ToId();
            var doc = CurrentDoc;

            // 订阅状态也放进读数：收不到远程更新时，第一件事就是确认"这客户端到底有没有登记关注区"。
            string align = _subscribedRegion == regionId ? "关注区已上报" : "关注区待上报";

            if (doc == null)
                return $"区域 {regionId}：没有编辑内容（基础地形；{align}）。";

            return $"区域 {regionId} #{doc.Revision}" +
                   $"（{(IsAppliedToDriver(driver, regionId, doc) ? "已落地" : "未落地")}）：" +
                   $"算子 {doc.Terrain?.Ops?.Length ?? 0}、" +
                   $"群落多边形 {doc.Biome?.Polygons?.Length ?? 0}、图层 {doc.Layers?.Length ?? 0}、" +
                   $"城市 {doc.Cities?.Length ?? 0}（建筑 {RegionCityRenderer.BuildingCount}）、" +
                   $"POI {RegionCityAdapter.CountPois(doc)}；哈希 {Short(doc.ContentHash)}；" +
                   $"{align}；" + PlanetScatterRenderer.Describe() + "。";
        }

        /// <summary>
        /// 开始一次编辑会话：向服务端要租约与当前文档。返回 false 表示网络不可用（不是"被拒"）。
        /// </summary>
        public static bool StartEdit(long regionId)
        {
            if (regionId == 0)
                return false;

            EditRegionId = regionId;
            EditDoc = null;
            EditBaseRevision = 0;
            EditBaseHash = string.Empty;
            _editOps = new List<HeightOp>();
            _undo.Clear();

            LastEditError = string.Empty;
            EditPending = true;
            EditPendingSeconds = 0.0f;

            return WorldScriptClient.Instance.RequestPcgRegionEdit(regionId);
        }

        /// <summary>
        /// 服务端拒绝了"开始编辑"：把原因留在面板上，并结束半开的会话。
        /// <para>由 <see cref="WorldScriptClient"/> 在回执失败时调用；没有这一步，面板会一直停在
        /// "已请求…"，操作者只能去翻聊天记录才知道被拒。</para>
        /// </summary>
        public static void OnEditRejected(long regionId, string message)
        {
            if (EditRegionId == 0)
                return;

            if (regionId != 0 && EditRegionId != regionId)
                return;

            EditPending = false;
            LastEditError = string.IsNullOrWhiteSpace(message)
                ? "服务端拒绝了编辑请求（未给出原因）。"
                : message.Trim();

            EditRegionId = 0;
            EditDoc = null;
            EditBaseRevision = 0;
            EditBaseHash = string.Empty;
            _editOps = new List<HeightOp>();
            _undo.Clear();
            RegionBrush.Stop();

            Debug.LogWarning($"[PCG] 区域 {regionId} 编辑请求被拒：{LastEditError}");
        }

        /// <summary>结束会话；<paramref name="revertPreview"/> 为 true 时把本地预览撤回到服务器的当前版。</summary>
        public static void EndEdit(bool revertPreview)
        {
            if (revertPreview)
                RevertPreview();

            EditRegionId = 0;
            EditDoc = null;
            EditBaseRevision = 0;
            EditBaseHash = string.Empty;
            _editOps = new List<HeightOp>();
            _undo.Clear();
            EditPending = false;
            RegionBrush.Stop();
        }

        /// <summary>
        /// 以玩家当前位置为中心加一个地形算子，并立即本地预览。
        /// </summary>
        public static bool AddOp(HeightOpKind kind, float radiusM, float strengthM, out string error)
        {
            error = null;

            if (EditDoc == null)
            {
                error = "编辑会话还没就绪（先 /pcg edit 或面板上点“开始编辑”）。";
                return false;
            }

            var driver = FindDriver();

            if (driver == null)
            {
                error = "场景里没有 PlanetNearFieldDriver，取不到落点。";
                return false;
            }

            return AddOpAt(kind, driver.LocalXCm / 100.0, driver.LocalZCm / 100.0,
                radiusM, strengthM, rebuildScatter: true, merge: false, out error);
        }

        /// <summary>
        /// 在区域局部坐标（米）处加一个地形算子并预览。
        /// <para><b>合并</b>：连续涂抹时相邻两个落点距离小于半径的 35% 就只保留一个，
        /// 否则一次拖动几秒就能撞上 512 个/区的上限。</para>
        /// <para><paramref name="rebuildScatter"/> 为假时只重建地形；抬手后再整窗重摆植被。</para>
        /// </summary>
        public static bool AddOpAt(HeightOpKind kind, double eastM, double southM,
                                   float radiusM, float strengthM,
                                   bool rebuildScatter, bool merge, out string error)
        {
            error = null;

            if (EditDoc == null)
            {
                error = "编辑会话还没就绪（先 /pcg edit 或面板上点“开始编辑”）。";
                return false;
            }

            radiusM = Mathf.Clamp(radiusM, RegionBrush.MinRadiusM, RegionBrush.MaxRadiusM);
            strengthM = Mathf.Clamp(strengthM, RegionBrush.MinStrengthM, RegionBrush.MaxStrengthM);

            if (merge && _editOps.Count > 0)
            {
                var last = _editOps[_editOps.Count - 1];
                double dx = last.X - eastM;
                double dz = last.Z - southM;
                double threshold = Mathf.Max(last.Radius, radiusM) * 0.35;

                if (last.Kind == kind && dx * dx + dz * dz < threshold * threshold)
                    return true;   // 同一笔里的重复落点：不新增算子，也不重复重建
            }

            if (_editOps.Count >= PcgRegionLimits.MaxTerrainOps)
            {
                error = $"本区算子已达上限 {PcgRegionLimits.MaxTerrainOps} 个；先提交或用“撤销”。";
                return false;
            }

            PushUndo();

            _editOps.Add(new HeightOp
            {
                Kind = kind,
                X = (float)eastM,
                Z = (float)southM,
                Radius = radiusM,
                Falloff = 0.6f,
                Strength = strengthM,
            });

            Preview(rebuildScatter);
            return true;
        }

        /// <summary>撤销上一步（算子或群落密度），最多 <see cref="MaxUndoSteps"/> 步。</summary>
        public static bool UndoOp()
        {
            if (_undo.Count == 0)
                return false;

            var snapshot = _undo[_undo.Count - 1];
            _undo.RemoveAt(_undo.Count - 1);

            _editOps = new List<HeightOp>(snapshot.Ops ?? Array.Empty<HeightOp>());

            if (snapshot.Density != null && EditDoc?.Biome != null)
                EditDoc.Biome.DensityScale = (float[])snapshot.Density.Clone();

            if (EditDoc != null)
                EditDoc.Cities = (CityPlan[])(snapshot.Cities ?? Array.Empty<CityPlan>()).Clone();

            RegionCityAdapter.InvalidateBiomeCache();
            Preview();
            ApplyCityVisuals();
            return true;
        }

        /// <summary>还能撤销几步（面板显示用）。</summary>
        public static int UndoDepth => _undo.Count;

        private static void PushUndo()
        {
            _undo.Add(new EditSnapshot
            {
                Ops = _editOps.ToArray(),
                Density = EditDoc?.Biome?.DensityScale is { Length: > 0 } density
                    ? (float[])density.Clone()
                    : null,
                Cities = EditDoc?.Cities is { Length: > 0 } cities
                    ? (CityPlan[])cities.Clone()
                    : Array.Empty<CityPlan>(),
            });

            if (_undo.Count > MaxUndoSteps)
                _undo.RemoveAt(0);
        }

        // ───────────────────────── 城市 ─────────────────────────

        // ───────────────────────── 群落 ─────────────────────────

        /// <summary>某物种在本区草稿里的当前权重（没有覆盖时返回 1）。</summary>
        public static float SpeciesWeight(int speciesId)
        {
            var rule = EditDoc?.Biome?.FindSpecies(speciesId);
            return rule?.Weight ?? 1.0f;
        }

        /// <summary>设某个物种的权重（0 = 本区不出现）。</summary>
        public static bool SetSpeciesWeight(int speciesId, float weight)
        {
            if (EditDoc == null)
                return false;

            EditDoc.Biome ??= new BiomeRules();

            var list = new List<SpeciesRule>(EditDoc.Biome.Species ?? Array.Empty<SpeciesRule>());
            int index = list.FindIndex(rule => rule != null && rule.SpeciesId == speciesId);

            PushUndo();

            if (index >= 0)
            {
                list[index].Weight = Mathf.Clamp(weight, 0.0f, 8.0f);
            }
            else
            {
                list.Add(new SpeciesRule
                {
                    SpeciesId = speciesId,
                    Weight = Mathf.Clamp(weight, 0.0f, 8.0f),
                });
            }

            EditDoc.Biome.Species = list.ToArray();

            RegionCityAdapter.InvalidateBiomeCache();
            PlanetScatterRenderer.RequestRebuild();
            return true;
        }

        /// <summary>群落多边形数（含强制群系与排除区）。</summary>
        public static int BiomePolygonCount => EditDoc?.Biome?.Polygons?.Length ?? CurrentDoc?.Biome?.Polygons?.Length ?? 0;

        /// <summary>
        /// 加一块群落多边形：<paramref name="biomeId"/> ≥ 0 表示"区内强制该群系"，
        /// 小于 0 表示"区内不散布任何东西"（广场/路面/建筑退界）。
        /// </summary>
        public static bool AddBiomePolygon(RegionVec2[] vertices, int biomeId, out string error)
        {
            error = null;

            if (EditDoc == null)
            {
                error = "编辑会话还没就绪（先 /pcg edit 或面板上点“开始编辑”）。";
                return false;
            }

            if (vertices is not { Length: >= 3 })
            {
                error = "多边形至少需要 3 个顶点。";
                return false;
            }

            EditDoc.Biome ??= new BiomeRules();

            var list = new List<BiomeRegion>(EditDoc.Biome.Polygons ?? Array.Empty<BiomeRegion>());

            if (list.Count >= PcgRegionLimits.MaxBiomePolygons)
            {
                error = $"本区群落多边形已达上限 {PcgRegionLimits.MaxBiomePolygons} 个。";
                return false;
            }

            PushUndo();

            list.Add(new BiomeRegion
            {
                Id = "poly" + list.Count,
                BiomeId = biomeId,
                Vertices = vertices,
            });

            EditDoc.Biome.Polygons = list.ToArray();

            RegionCityAdapter.InvalidateBiomeCache();
            PlanetScatterRenderer.RequestRebuild();
            return true;
        }

        /// <summary>删掉最后一块群落多边形。</summary>
        public static bool RemoveLastBiomePolygon(out string error)
        {
            error = null;

            if (EditDoc?.Biome?.Polygons is not { Length: > 0 } polygons)
            {
                error = "当前没有群落多边形可删。";
                return false;
            }

            PushUndo();

            var trimmed = new BiomeRegion[polygons.Length - 1];
            Array.Copy(polygons, trimmed, trimmed.Length);
            EditDoc.Biome.Polygons = trimmed;

            RegionCityAdapter.InvalidateBiomeCache();
            PlanetScatterRenderer.RequestRebuild();
            return true;
        }

        /// <summary>文档里的城市数（面板显示用）。</summary>
        public static int CityCount => EditDoc?.Cities?.Length ?? CurrentDoc?.Cities?.Length ?? 0;

        /// <summary>本区 POI 数（区域级 + 城市级）。</summary>
        public static int PoiCount => RegionCityAdapter.CountPois(EditDoc ?? CurrentDoc);

        /// <summary>
        /// 在区域局部坐标（米）处放一座城。<paramref name="grammar"/> 为空时走代码街区兜底，
        /// 非空时由 PCG 图生成几何（服务端按 <c>graphId@version</c> 白名单校验）。
        /// </summary>
        public static bool AddCity(double eastM, double southM, float radiusM, string grammar, out string error)
        {
            error = null;

            if (EditDoc == null)
            {
                error = "编辑会话还没就绪（先 /pcg edit 或面板上点“开始编辑”）。";
                return false;
            }

            var cities = new List<CityPlan>(EditDoc.Cities ?? Array.Empty<CityPlan>());

            if (cities.Count >= PcgRegionLimits.MaxCities)
            {
                error = $"本区城市已达上限 {PcgRegionLimits.MaxCities} 座。";
                return false;
            }

            PushUndo();

            cities.Add(new CityPlan
            {
                Id = "city" + cities.Count,
                Center = new RegionVec2((float)eastM, (float)southM),
                RadiusM = Mathf.Clamp(radiusM, 60.0f, 800.0f),
                Blocks = Array.Empty<RegionVec2[]>(),
                Roads = Array.Empty<RoadSpline>(),
                Grammar = grammar ?? string.Empty,
                GrammarVersion = 1,
                Params = Array.Empty<RegionParam>(),
                Pois = Array.Empty<PoiAnchor>(),
            });

            EditDoc.Cities = cities.ToArray();

            ApplyCityVisuals();
            PlanetScatterRenderer.RequestRebuild();
            return true;
        }

        /// <summary>删掉最后一座城（撤销栈里还能找回来）。</summary>
        public static bool RemoveLastCity(out string error)
        {
            error = null;

            if (EditDoc?.Cities is not { Length: > 0 } cities)
            {
                error = "当前没有城市可删。";
                return false;
            }

            PushUndo();

            var trimmed = new CityPlan[cities.Length - 1];
            Array.Copy(cities, trimmed, trimmed.Length);
            EditDoc.Cities = trimmed;

            ApplyCityVisuals();
            PlanetScatterRenderer.RequestRebuild();
            return true;
        }

        /// <summary>把城市摆到地面上（代码兜底）并把派生图层交给导演。</summary>
        public static void ApplyCityVisuals()
        {
            var driver = FindDriver();

            if (driver == null)
                return;

            RegionCityRenderer.Apply(driver, EditDoc ?? CurrentDoc);
            ApplyLayers(driver, EditDoc ?? CurrentDoc);
        }

        /// <summary>改某个群系的密度倍率（0..4）。</summary>
        public static bool SetDensity(int biome, float value)
        {
            if (EditDoc == null || biome < 0 || biome >= 9)
                return false;

            EditDoc.Biome ??= new BiomeRules();
            EditDoc.Biome.DensityScale ??= new float[9];

            if (EditDoc.Biome.DensityScale.Length < 9)
            {
                var resized = new float[9];
                EditDoc.Biome.DensityScale.CopyTo(resized, 0);
                for (int i = EditDoc.Biome.DensityScale.Length; i < 9; i++)
                    resized[i] = 1.0f;
                EditDoc.Biome.DensityScale = resized;
            }

            PushUndo();
            EditDoc.Biome.DensityScale[biome] = Mathf.Clamp(value, 0.0f, 4.0f);

            // 密度是本地草稿：先让散布按新规则重摆，提交后才成为权威版。
            RegionCityAdapter.InvalidateBiomeCache();
            PlanetScatterRenderer.RequestRebuild();
            return true;
        }

        /// <summary>把当前编辑内容应用到本地地形（预览，不发包）。</summary>
        /// <param name="rebuildScatter">
        /// 是否顺带整窗重摆植被。笔刷拖动期间传 false：地形每 0.15 s 变一次，
        /// 植被整窗重摆要十几帧，跟着拖动跑会明显掉帧；抬手时再统一重摆一次。
        /// </param>
        public static void Preview(bool rebuildScatter = true)
        {
            if (EditDoc == null)
                return;

            // 笔刷拖动期间（rebuildScatter=false）先按住"高度版本变了就重摆"，
            // 抬手时再统一跟上——否则每 0.15 s 重摆一次整窗植被会明显掉帧。
            PlanetScatterRenderer.SetTerrainEditing(!rebuildScatter);

            EditDoc.Terrain ??= new TerrainOverlay();
            EditDoc.Terrain.Ops = _editOps.ToArray();

            var driver = FindDriver();

            if (driver == null)
                return;

            bool hadOps = !driver.Overlay.IsEmpty;
            var previousBounds = driver.Overlay.BoundsM;    // 清空前记下：算子被删空时体积还要按这一片刷新

            driver.Overlay.Update(EditDoc.Terrain);

            var bounds = driver.Overlay.BoundsM;

            if (driver.Overlay.IsEmpty)
            {
                if (hadOps)
                    driver.RegenerateAllPatches(fresh: rebuildScatter);

                // 算子被删空（撤销到最后一步）同样是"地形变了"：摆动/城市/体积也要回到基础地面。
                if (rebuildScatter)
                {
                    OnTerrainEdited(refreshTerrainPatches: false);

                    // 覆盖层空了就算不出受影响范围了，用清空前的范围把体积排进刷新队列。
                    QueueVolumeRefresh(driver, previousBounds.MinX - 64.0, previousBounds.MinZ - 64.0,
                                       previousBounds.MaxX + 64.0, previousBounds.MaxZ + 64.0);
                }

                return;
            }

            // 撤销/删算子会让覆盖层范围**缩小**：只按新范围重投，被删掉那一片的 patch 就不会重建，
            // 旧地面留在原地，与已恢复的邻块之间出现台阶。所以取"编辑前 ∪ 编辑后"的范围。
            double minXM = bounds.MinX, maxXM = bounds.MaxX;
            double minZM = bounds.MinZ, maxZM = bounds.MaxZ;

            if (hadOps)
            {
                minXM = Math.Min(minXM, previousBounds.MinX);
                maxXM = Math.Max(maxXM, previousBounds.MaxX);
                minZM = Math.Min(minZM, previousBounds.MinZ);
                maxZM = Math.Max(maxZM, previousBounds.MaxZ);
            }

            // 拖动中只重建地形；抬手那一次（rebuildScatter=true）标记为 fresh：
            // 在飞的旧批次落地后会自动再生成一次，保证接缝两侧来自同一份覆盖层。
            driver.RegeneratePatchesInRect(minXM - 64, minZM - 64, maxXM + 64, maxZM + 64,
                                           fresh: rebuildScatter);

            // 中远景壳与近景 patch 是两条渲染路径：只重生成 patch 的话，
            // 脚下的地变了、抬头看远处的山还是旧形状。预览也必须作废壳上的对应块。
            InvalidateShell(EditDoc.Terrain, driver.Overlay);

            // 地形高度变了，贴在上面的东西都得按新地面重摆。
            if (rebuildScatter)
                OnTerrainEdited();
        }

        /// <summary>
        /// 一笔地形编辑落地（抬手/撤销/面板加算子）后：把所有"按地面高度摆出来的内容"对齐到新地形。
        /// <para>三类必须分开处理，因为它们各自持有一份高度：</para>
        /// <list type="number">
        /// <item>散布（Foliage）——用已上传 patch 高度，等重传落地后按高度版本自动重摆；</item>
        /// <item>代码兜底城市——用 <see cref="PlanetNearFieldDriver.TryGetGroundElevationMCm"/>（含覆盖层）重建；</item>
        /// <item>PCG 体积（四季森林/区域图层）——按新地面重跑图，排队一帧一个。</item>
        /// </list>
        /// </summary>
        /// <param name="refreshTerrainPatches">
        /// 是否再补一次 patch 重生成（笔刷抬手这一条路要；<see cref="Preview"/> 刚做过就传 false）。
        /// 这一遍必须是 fresh：在飞的旧件完成后要按最新覆盖层再生成，否则接缝两侧版本不同。
        /// </param>
        public static void OnTerrainEdited(bool refreshTerrainPatches = true)
        {
            var driver = FindDriver();

            // 笔刷最后一笔可能还在生成中：收尾时再按最新覆盖层重投一次受影响 patch。
            if (refreshTerrainPatches && driver?.Overlay != null && !driver.Overlay.IsEmpty)
            {
                var bounds = driver.Overlay.BoundsM;
                driver.RegeneratePatchesInRect(bounds.MinX - 64.0, bounds.MinZ - 64.0,
                                               bounds.MaxX + 64.0, bounds.MaxZ + 64.0, fresh: true);
            }

            PlanetScatterRenderer.SetTerrainEditing(false);
            PlanetScatterRenderer.RequestRebuild();

            // 城市体块：地面高程直接变了，必须整体重建（数量少，一次重建足够便宜）。
            ApplyCityVisuals();

            RefreshVolumesAfterTerrainEdit();
        }

        /// <summary>
        /// 地形编辑后：把受影响、且不会改写地形的 PCG 体积排进刷新队列。
        /// <para>体积里的物件是"生成那一刻"按地形射线取的高度，地形一改它们就浮着/埋着；
        /// 只有按新地面重跑一次图才会贴合。队列由 <see cref="Tick"/> 消化：
        /// 等地形重传落地、且不在连续涂抹时，一帧只跑一个体积。</para>
        /// </summary>
        public static void RefreshVolumesAfterTerrainEdit()
        {
            var driver = FindDriver();

            if (driver?.Overlay == null || driver.Overlay.IsEmpty)
                return;

            var bounds = driver.Overlay.BoundsM;

            // 外扩 64 m：与 patch 脏区同一口径，覆盖算子羽化跨出去的那一圈。
            QueueVolumeRefresh(driver, bounds.MinX - 64.0, bounds.MinZ - 64.0,
                               bounds.MaxX + 64.0, bounds.MaxZ + 64.0);
        }

        private static void QueueVolumeRefresh(PlanetNearFieldDriver driver,
                                               double minXM, double minZM, double maxXM, double maxZM)
        {
            var origin = driver.RegionOriginWorld;
            double minX = origin.X + minXM * 100.0, maxX = origin.X + maxXM * 100.0;
            double minZ = origin.Z + minZM * 100.0, maxZ = origin.Z + maxZM * 100.0;

            var actors = Level.GetActors<Actor>();

            if (actors == null)
                return;

            int before = _volumeRefreshQueue.Count;

            for (int i = 0; i < actors.Length; i++)
            {
                if (actors[i] is not PCGVolume volume || volume.GeneratedActorCount <= 0)
                    continue;

                // 只动运行期生成的体积：烘焙体积由编辑器负责，运行期重跑会与烘焙结果打架。
                if (volume.Mode != PCGGenerationMode.Runtime)
                    continue;

                // 带地形配方的图会改写场景 Terrain：只要场景里有可写地形就绝不能重跑
                // （否则会把玩家刚编辑的地面按配方覆盖掉）。没有可写地形时地形合成整段跳过，
                // 重跑只会按新地面重建散布/体块，是安全的。
                if (volume.HasTerrainSynthesis && PCGTerrainWriter.TryFindTerrain(volume, out _))
                    continue;

                if (!VolumeTouchesRect(volume, minX, maxX, minZ, maxZ))
                    continue;

                if (_volumeRefreshQueued.Add(volume))
                    _volumeRefreshQueue.Add(volume);
            }

            if (_volumeRefreshQueue.Count > before)
            {
                Debug.Log($"[PCG] 地形编辑后排队重建体积 {_volumeRefreshQueue.Count} 个" +
                          $"（本次新增 {_volumeRefreshQueue.Count - before}）。");
            }
        }

        /// <summary>体积（局部 Box + 世界变换）与编辑矩形（世界厘米）是否有交集；保守按包围球算。</summary>
        private static bool VolumeTouchesRect(PCGVolume volume, double minX, double maxX, double minZ, double maxZ)
        {
            var world = volume.TransformVolumeToWorld();
            var center = (world.Minimum + world.Maximum) * 0.5f;
            float radius = (world.Maximum - world.Minimum).Length * 0.5f;

            return center.X + radius >= minX && center.X - radius <= maxX &&
                   center.Z + radius >= minZ && center.Z - radius <= maxZ;
        }

        /// <summary>一帧最多重跑一个体积；等笔刷抬手、且地形重传全部落地后才动手。</summary>
        private static void TickVolumeRefresh()
        {
            if (_volumeRefreshQueue.Count == 0)
                return;

            if (RegionBrush.IsPainting)
                return;

            var driver = FindDriver();

            if (driver == null)
            {
                _volumeRefreshQueue.Clear();
                _volumeRefreshQueued.Clear();
                return;
            }

            // 早跑一次就是按旧地形再摆一遍：先等地形重传真正落地。
            if (!driver.IsPatchWorkIdle)
            {
                _volumeRefreshWaitFrames++;

                // 兜底：流送长期不空闲时不能永远不刷新（玩家一直在走就会一直有请求在飞）。
                if (_volumeRefreshWaitFrames < MaxVolumeRefreshWaitFrames)
                    return;
            }

            _volumeRefreshWaitFrames = 0;

            var volume = _volumeRefreshQueue[0];
            _volumeRefreshQueue.RemoveAt(0);
            _volumeRefreshQueued.Remove(volume);

            if (volume == null || !volume.IsActiveInHierarchy || volume.GeneratedActorCount <= 0)
                return;

            try
            {
                // 地形变了：分区缓存必须整体作废，否则会复用"按旧地面采好的"那一批格子。
                volume.PartitionWorldVersion++;

                long started = DateTime.UtcNow.Ticks;
                bool ok = volume.Generate();
                double ms = (DateTime.UtcNow.Ticks - started) / (double)TimeSpan.TicksPerMillisecond;

                Debug.Log($"[PCG] 地形编辑后重建体积 {volume.Name}：{(ok ? "成功" : "没有产出")}，" +
                          $"{volume.GeneratedActorCount} 个 Actor，{ms:F1} ms。");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PCG] 地形编辑后重建体积 {volume.Name} 失败：" +
                                 $"{ex.GetType().Name}: {ex.Message}");
            }
        }

        /// <summary>把本地预览撤回到"服务器当前版"（没有则清空覆盖层）。</summary>
        public static void RevertPreview()
        {
            var driver = FindDriver();

            if (driver == null)
                return;

            PcgRegionDoc applied = null;

            lock (Gate)
            {
                if (EditRegionId != 0)
                    Documents.TryGetValue(EditRegionId, out applied);
            }

            // 撤回前记下预览覆盖的范围：覆盖层被清空后就没法再从它算"哪些体积受影响"了。
            var previewBounds = driver.Overlay.BoundsM;

            driver.Overlay.Update(applied?.Terrain);
            driver.RegenerateAllPatches();
            PlanetScatterRenderer.RequestRebuild();

            if (!driver.Overlay.IsEmpty)
            {
                RefreshVolumesAfterTerrainEdit();
            }
            else
            {
                QueueVolumeRefresh(driver, previewBounds.MinX - 64.0, previewBounds.MinZ - 64.0,
                                   previewBounds.MaxX + 64.0, previewBounds.MaxZ + 64.0);
            }

            // 城市与图层也是"预览的一部分"：撤回时一并回到权威版（没有则清空）。
            RegionCityRenderer.Apply(driver, applied);
            ApplyLayers(driver, applied);
        }

        /// <summary>提交当前会话；成功发出返回 true（受理结果仍走服务端回执）。</summary>
        public static bool Commit(out string error)
        {
            error = null;

            if (EditDoc == null || EditRegionId == 0)
            {
                error = "没有可提交的编辑会话。";
                return false;
            }

            EditDoc.Terrain ??= new TerrainOverlay();
            EditDoc.Terrain.Ops = _editOps.ToArray();
            EditDoc.Revision = EditBaseRevision + 1;
            EditDoc.BaseHash = EditBaseHash ?? string.Empty;
            EditDoc.Seal();

            var errors = EditDoc.Validate();

            if (errors.Count > 0)
            {
                error = string.Join("；", errors.GetRange(0, Math.Min(6, errors.Count)));
                return false;
            }

            if (!WorldScriptClient.Instance.CommitPcgRegion(EditRegionId, EditDoc.ToJson(),
                    EditBaseRevision, EditDoc.ContentHash))
            {
                error = "网络不可用，提交没有发出去。";
                return false;
            }

            return true;
        }

        /// <summary>
        /// 读一份外部编辑的区域文档并拼成可直接提交的一版：
        /// 修订 = 本地已落地 + 1，BaseHash = 本地内容哈希，随后重算内容哈希。
        /// </summary>
        public static bool TryBuildCommit(long regionId, out string json, out int baseRevision,
                                          out string contentHash, out string error)
        {
            json = null;
            baseRevision = 0;
            contentHash = null;
            error = null;

            string path = FilePath(regionId);

            if (!File.Exists(path))
            {
                error = $"找不到 {path}；先用 /pcg pull {regionId} 导出一份再改。";
                return false;
            }

            try
            {
                json = File.ReadAllText(path, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                error = $"读不了 {path}：{ex.GetType().Name}: {ex.Message}";
                return false;
            }

            if (!PcgRegionDocJson.TryParse(json, out var doc, out error))
                return false;

            if (doc.RegionId != regionId)
            {
                error = $"文件里的 RegionId={doc.RegionId} 与命令的 {regionId} 不一致。";
                return false;
            }

            TryGetDoc(regionId, out var local);
            baseRevision = local?.Revision ?? 0;
            doc.Revision = baseRevision + 1;
            doc.BaseHash = local?.ContentHash ?? string.Empty;
            doc.Seal();

            var errors = doc.Validate();

            if (errors.Count > 0)
            {
                error = "本地校验未通过：" + string.Join("；", errors.GetRange(0, Math.Min(6, errors.Count)));
                return false;
            }

            json = doc.ToJson();
            contentHash = doc.ContentHash;
            return true;
        }

        /// <summary>把当前区域文档写到磁盘（GM 外部编辑的起点）。</summary>
        public static bool TryWriteDocToDisk(long regionId, out string path, out string error)
        {
            path = FilePath(regionId);
            error = null;

            PcgRegionDoc doc;

            if (!TryGetDoc(regionId, out doc))
            {
                doc = PcgRegionDoc.Empty(regionId, 1);
                doc.Seal();
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
                File.WriteAllText(path, doc.ToJson(), new UTF8Encoding(false));
                return true;
            }
            catch (Exception ex)
            {
                error = $"写不了 {path}：{ex.GetType().Name}: {ex.Message}";
                return false;
            }
        }

        /// <summary>区域文档目录。</summary>
        public static string Folder() =>
            Path.Combine(Globals.ProjectFolder, "Saved", "PCG", "Regions");

        /// <summary>某个区域的文档路径。</summary>
        public static string FilePath(long regionId) =>
            Path.Combine(Folder(), regionId + Extension);

        // ───────────────────────── 落地 ─────────────────────────

        private static void Apply(PcgSceneUpdateMessage message)
        {
            long regionId = message.RegionId;

            if (regionId == 0)
            {
                // 整场景通道（旧路径）：交给原来的桥，区域运行时不插手。
                PcgSceneClientBridge.OnUpdateReceived(message);
                return;
            }

            if (!PcgRegionSignature.TryVerify(PcgSceneTrust.PublicKeyBase64, message.Revision,
                    message.Checksum ?? string.Empty, message.Document, message.Signature,
                    out string signatureError))
            {
                Debug.LogError($"[PCG] 区域 {regionId} #{message.Revision} 验签失败，已拒绝落地：{signatureError}");
                return;
            }

            if (!PcgRegionDocJson.TryParse(message.Document, out var doc, out string parseError))
            {
                Debug.LogError($"[PCG] 区域 {regionId} #{message.Revision} 文档解析失败：{parseError}");
                return;
            }

            if (doc.RegionId != regionId)
            {
                Debug.LogError($"[PCG] 区域键不一致：消息 {regionId}，文档 {doc.RegionId}。");
                return;
            }

            if (!doc.VerifyContentHash(out string hashError))
            {
                Debug.LogError($"[PCG] 区域 {regionId} #{message.Revision} 内容哈希不符：{hashError}");
                return;
            }

            var errors = doc.Validate();

            if (errors.Count > 0)
            {
                Debug.LogError($"[PCG] 区域 {regionId} #{message.Revision} 校验未通过：" +
                               string.Join("；", errors.GetRange(0, Math.Min(6, errors.Count))));
                return;
            }

            // 版本闸：只接受"比手上更新"或"完全相同"的一版；更旧的拒收，同修订不同内容也拒收。
            // 注意：同修订**不能**在这里直接 return —— 它只说明内容没变，不说明"已经落到当前场景"。
            lock (Gate)
            {
                if (Documents.TryGetValue(regionId, out var local) && local != null)
                {
                    if (doc.Revision < local.Revision)
                    {
                        Debug.LogWarning($"[PCG] 区域 {regionId} 收到旧版本 #{doc.Revision}（当前 #{local.Revision}），忽略。");
                        return;
                    }

                    if (doc.Revision == local.Revision &&
                        !string.Equals(doc.ContentHash, local.ContentHash, StringComparison.OrdinalIgnoreCase))
                    {
                        Debug.LogError($"[PCG] 区域 {regionId} 同修订 #{doc.Revision} 但内容不同，拒绝（修订闸只能防到这一步）。");
                        return;
                    }

                    if (doc.Revision > local.Revision && local.Revision > 0 &&
                        !string.Equals(doc.BaseHash ?? string.Empty, local.ContentHash ?? string.Empty,
                                       StringComparison.OrdinalIgnoreCase))
                    {
                        // BaseHash 不衔接**不能**当作伪造：客户端只读，服务端是唯一写入者。
                        // 对不上最常见的含义是"这台客户端漏了一版"（断线、订阅丢包、被区域过滤），
                        // 此时如果拒收，它就再也追不上了——后续每一版都以漏掉的那版为 BaseHash，
                        // 于是永久停在旧世界。这里按"服务端最新版"接受，只把缺口记进日志。
                        Debug.LogWarning($"[PCG] 区域 {regionId} #{doc.Revision} 的 BaseHash 与本地 #{local.Revision} 不衔接，" +
                                         "按漏版处理并接受最新版（客户端只读，服务端是唯一写入者）。");
                    }
                }

                Documents[regionId] = doc;

                // 服务端受理后会把这一版广播回来：用"修订超过了本次会话的基线"认出它，
                // 然后结束会话（预览内容此时已经是权威版）。
                if (EditRegionId == regionId && doc.Revision > EditBaseRevision)
                {
                    EditRegionId = 0;
                    EditDoc = null;
                    EditBaseRevision = 0;
                    EditBaseHash = string.Empty;
                    _editOps = new List<HeightOp>();
                    _undo.Clear();
                    RegionBrush.Stop();
                    Debug.Log($"[PCG] 区域 {regionId} #{doc.Revision} 已被服务端受理，编辑会话结束。");
                }
            }

            var driver = FindDriver();

            if (driver == null)
            {
                Debug.LogWarning($"[PCG] 区域 {regionId} #{doc.Revision} 已缓存，但场景里没有 PlanetNearFieldDriver。");
                return;
            }

            if (driver.CurrentFrame.Key.ToId() != regionId)
            {
                Debug.Log($"[PCG] 区域 {regionId} #{doc.Revision} 已缓存（当前在 {driver.CurrentFrame.Key.ToId()}，换区时应用）。");
                return;
            }

            // 同修订重复到达：只有"确实已经落在**这个**驱动上"才跳过，否则照常落地。
            if (IsAppliedToDriver(driver, regionId, doc))
                return;

            ApplyToDriver(driver, doc);

            // 地形与图层是两条落地路径：地形改采样器，图层交给 PCG 导演。
            ApplyLayers(driver, doc);

            // 图层刚生成的那批物件也是按“生成那一刻”的地面摆的，而 patch 高度是异步上传的：
            // ApplyToDriver 里排队时这些体积还不存在，等真正生成时很可能采到的仍是旧地表，
            // 于是整片 PCG 内容浮在新地面上方。这里再排一次——队列按体积去重，
            // 并且 Tick 会等到 patch 全部落地才重跑，不会拿到半新半旧的地形。
            RefreshVolumesAfterTerrainEdit();
        }

        private static void ApplyToDriver(PlanetNearFieldDriver driver, PcgRegionDoc doc)
        {
            CurrentDoc = doc;

            bool hadOps = !driver.Overlay.IsEmpty;
            var previousBounds = driver.Overlay.BoundsM;    // 清空前记下：体积刷新要用它圈范围

            driver.Overlay.Update(doc?.Terrain);

            if (driver.Overlay.IsEmpty)
            {
                // 算子被清空：之前抬起来的地必须塌回去，否则"撤销一次编辑"在画面上没有效果。
                int restored = hadOps ? driver.RegenerateAllPatches() : 0;
                Debug.Log($"[PCG] 区域 {doc?.RegionId} #{doc?.Revision}：地形覆盖层已清空，重建 {restored} 块 patch。");
            }
            else
            {
                var bounds = driver.Overlay.BoundsM;

                // 外扩 2 个格：算子羽化与坡度插值会跨到相邻 patch 的边缘顶点。
                int rebuilt = driver.RegeneratePatchesInRect(
                    bounds.MinX - 64, bounds.MinZ - 64, bounds.MaxX + 64, bounds.MaxZ + 64);

                Debug.Log($"[PCG] 区域 {doc.RegionId} #{doc.Revision} 已应用：" +
                          $"算子 {doc.Terrain?.Ops?.Length ?? 0}、重建 patch {rebuilt}。");
            }

            // 地形/群系可能都变了：散布整窗重摆（预算由渲染器自己按帧摊）。
            PlanetScatterRenderer.RequestRebuild();

            // 中远景壳：同一份覆盖层 + 作废受影响块，否则"脚下变了、远处的山还是旧形状"。
            InvalidateShell(doc?.Terrain, driver.Overlay);

            // 体积里的物件也是按"生成那一刻"的地面高度摆的：权威地形换了，得按新地面重跑一次。
            if (driver.Overlay.IsEmpty)
            {
                QueueVolumeRefresh(driver, previousBounds.MinX - 64.0, previousBounds.MinZ - 64.0,
                                   previousBounds.MaxX + 64.0, previousBounds.MaxZ + 64.0);
            }
            else
            {
                RefreshVolumesAfterTerrainEdit();
            }

            // 城市几何：有 grammar 的走图层（下面 ApplyLayers），没有的走代码街区兜底。
            RegionCityRenderer.Apply(driver, doc);

            // 权威地形刚变：让服务端也立刻刷新它的地面覆盖层。
            // 少了这一下，服务端要等客户端下一个 5s 周期上报才跟上，这段时间里权威 Z 仍按旧地面
            // 回放、Correction 会把角色拽进刚抬起来的山体（"穿透 PCG 绘制过的地形"）。
            driver.RequestLocalFrameReport();

            // 记下"这一版已经落在这个驱动上"：同修订再到达时用它跳过白跑。
            // 驱动或覆盖层被重建（场景重载、重新进世界）时这组标记自然对不上，于是会重新落地。
            if (doc == null)
            {
                _appliedDriver = null;
                _appliedRegion = 0;
                _appliedRevision = 0;
            }
            else
            {
                _appliedDriver = driver;
                _appliedRegion = doc.RegionId;
                _appliedRevision = doc.Revision;
            }
        }

        /// <summary>
        /// 这一版是否已经落到**当前这个驱动实例**上（用来把"同一修订重复到达"变成幂等）。
        /// </summary>
        /// <remarks>
        /// 只看修订号不够：驱动会在场景重载后换成新实例，而静态缓存还留着上一版文档。
        /// 覆盖层空不空也必须与文档一致才算数——它被清空过（换区、撤销）就意味着要重新落地。
        /// </remarks>
        private static bool IsAppliedToDriver(PlanetNearFieldDriver driver, long regionId, PcgRegionDoc doc)
        {
            if (driver == null || doc == null)
                return false;

            if (!ReferenceEquals(_appliedDriver, driver) ||
                _appliedRegion != regionId || _appliedRevision != doc.Revision)
            {
                return false;
            }

            bool hasOps = (doc.Terrain?.Ops?.Length ?? 0) > 0;

            // 有算子却覆盖层是空的（或反过来）说明中间被清过：标记不可信，重新落地。
            return driver.Overlay.IsEmpty != hasOps;
        }

        /// <summary>把当前覆盖层接到远景壳上，并作废编辑范围内的块（下一帧起按当前高度重建）。</summary>
        private static void InvalidateShell(TerrainOverlay overlay, HeightOverlay runtime)
        {
            var shell = FindShell();

            if (shell == null || runtime == null)
                return;

            shell.SetHeightOverlay(runtime);

            if (overlay?.Ops is not { Length: > 0 } ops)
                return;

            double minX = double.MaxValue, minZ = double.MaxValue;
            double maxX = double.MinValue, maxZ = double.MinValue;

            for (int i = 0; i < ops.Length; i++)
            {
                var op = ops[i];
                minX = Math.Min(minX, op.X - op.Radius);
                maxX = Math.Max(maxX, op.X + op.Radius);
                minZ = Math.Min(minZ, op.Z - op.Radius);
                maxZ = Math.Max(maxZ, op.Z + op.Radius);
            }

            shell.InvalidateAround((minX + maxX) * 0.5, (minZ + maxZ) * 0.5,
                (float)(Math.Max(maxX - minX, maxZ - minZ) * 0.5));
        }

        private static PlanetShellDriver FindShell()
        {
            var actors = Level.GetActors<Actor>();

            if (actors == null)
                return null;

            for (int i = 0; i < actors.Length; i++)
            {
                var shell = actors[i].GetScript<PlanetShellDriver>();

                if (shell != null && shell.Enabled)
                    return shell;
            }

            return null;
        }

        /// <summary>把区域图层交给 PCG 导演（按 <c>r{regionId}_</c> 前缀局部重建）。</summary>
        private static void ApplyLayers(PlanetNearFieldDriver driver, PcgRegionDoc doc)
        {
            if (doc == null)
                return;

            var director = EnsureDirector(driver);

            if (director == null)
            {
                Debug.LogWarning("[PCG] 找不到也建不出 PCGSceneDirector，区域图层未落地。");
                return;
            }

            if (!RegionLayerAdapter.TryBuild(doc.RegionId, RegionCityAdapter.BuildLayers(doc),
                    out string json, out string buildError))
            {
                Debug.LogWarning($"[PCG] 区域 {doc.RegionId} 图层适配失败：{buildError}");
                return;
            }

            // 群系来源要在体积生成之前接上：已经存在的体积先拿到来源，
            // ApplyRegionDocument 里新造出来的那一批在它返回后再补一次。
            ApplyBiomeSource(driver, doc.RegionId);

            if (!director.ApplyRegionDocument(json, doc.RegionId, PCGSceneOrigin.Remote,
                    doc.OperatorCharacterId.ToString(), out string error))
            {
                Debug.LogWarning($"[PCG] 区域 {doc.RegionId} 图层落地失败：{error}");
                return;
            }

            ApplyBiomeSource(driver, doc.RegionId);

            _layerRegion = doc.RegionId;
            Debug.Log($"[PCG] 区域 {doc.RegionId} 图层已落地：{doc.Layers?.Length ?? 0} 个。");
        }

        /// <summary>
        /// 把"这个区域怎么判群系"接到该区的图层体积上（失败静默，不影响主链路）。
        /// </summary>
        /// <remarks>
        /// 群系只是给 PCG 图多一列信息，取不到时节点会退回参数里的默认值；
        /// 因此这里的任何失败都不该让地形、图层或散布停下来——所以整段吞掉异常、不记日志。
        /// </remarks>
        private static void ApplyBiomeSource(PlanetNearFieldDriver driver, long regionId)
        {
            try
            {
                if (!TryBuildBiomeSource(driver, out var source) || source == null)
                    return;

                var volumes = FindRegionVolumes(regionId);

                for (int i = 0; i < volumes.Count; i++)
                    volumes[i].BiomeSource = source;
            }
            catch (Exception)
            {
                // 静默：群系接入是锦上添花，不能拖垮主链路。
            }
        }

        /// <summary>场景里属于某个区的图层体积（名字前缀 <c>PCG_Area_r{regionId}_</c>）。</summary>
        private static List<PCGVolume> FindRegionVolumes(long regionId)
        {
            var result = new List<PCGVolume>();
            var actors = Level.GetActors<Actor>();

            if (actors == null)
                return result;

            string prefix = PCGSceneDirector.AreaActorPrefix + "r" + regionId + "_";

            for (int i = 0; i < actors.Length; i++)
            {
                if (actors[i] is PCGVolume volume && volume.Name != null &&
                    volume.Name.StartsWith(prefix, StringComparison.Ordinal))
                {
                    result.Add(volume);
                }
            }

            return result;
        }

        /// <summary>
        /// 用当前驱动的区域地表与群落规则拼一个群系来源；缺任何一环都返回 false。
        /// </summary>
        /// <remarks>
        /// 判定口径与 <see cref="PlanetScatter"/> 保持一致：海拔是"局部 Y − 同点海平面 Y"，
        /// 坡度是 ±2 m 中央差分，湿度是全局 ECEF 上的确定性噪声；这样 PCG 图里的
        /// <c>$Biome</c> 与脚下真正长出来的植被不会各说各话。
        /// </remarks>
        private static bool TryBuildBiomeSource(
            PlanetNearFieldDriver driver, out Func<Vector3, PCGBiomeSample> source)
        {
            source = null;

            if (driver?.PlanetTerrain == null)
                return false;

            var frame = driver.CurrentFrame;
            var rules = ActiveBiomeRules;
            var noise = PlanetScatter.CreateNoise(PlanetScatter.DefaultSeed);

            int[] speciesIds = Array.Empty<int>();
            float[] speciesWeights = Array.Empty<float>();

            if (rules?.Species is { Length: > 0 } species)
            {
                var ids = new List<int>(species.Length);
                var weights = new List<float>(species.Length);

                for (int i = 0; i < species.Length; i++)
                {
                    var rule = species[i];

                    if (rule == null)
                        continue;

                    ids.Add(rule.SpeciesId);
                    weights.Add(Mathf.Clamp(rule.Weight, 0.0f, 8.0f));
                }

                speciesIds = ids.ToArray();
                speciesWeights = weights.ToArray();
            }

            source = position => SampleBiome(driver, frame, rules, noise, speciesIds, speciesWeights, position);
            return true;
        }

        /// <summary>在某个世界位置上判一次群系（不抛异常，采样失败退回默认值）。</summary>
        private static PCGBiomeSample SampleBiome(
            PlanetNearFieldDriver driver, RegionFrame frame, BiomeRules rules,
            DeterministicValueNoise noise, int[] speciesIds, float[] speciesWeights, Vector3 position)
        {
            var fallback = new PCGBiomeSample
            {
                Biome = 0,
                DensityScale = 1.0f,
                SpeciesIds = speciesIds,
                SpeciesWeights = speciesWeights,
            };

            if (!driver.TryWorldToRegionM(position, out double eastM, out double southM))
                return fallback;

            if (!driver.TryGetGroundElevationMCm(eastM, southM, out double localY))
                return fallback;

            double seaLevel = PlanetBiome.SeaLevelLocalYCm(in frame, eastM * 100.0, southM * 100.0);
            double elevation = localY - seaLevel;
            double slope = GroundSlope(driver, eastM, southM, localY);

            var global = frame.GlobalFromLocalCm(new PlanetVector3(eastM * 100.0, 0.0, southM * 100.0));
            double moisture = PlanetBiome.Moisture(in global, noise);

            var sample = PlanetBiome.Classify(elevation, slope, moisture, rules, eastM, southM);
            int biome = (int)sample.Biome;

            if (biome < 0 || biome > 8)
                biome = 0;

            return new PCGBiomeSample
            {
                Biome = biome,
                DensityScale = rules == null ? 1.0f : (float)rules.DensityFor(biome),
                SpeciesIds = speciesIds,
                SpeciesWeights = speciesWeights,
            };
        }

        /// <summary>地面坡度（无量纲）：±2 m 中央差分，与 <see cref="PlanetScatter"/> 同口径。</summary>
        private static double GroundSlope(
            PlanetNearFieldDriver driver, double eastM, double southM, double centerY)
        {
            const double offsetM = 2.0;

            double eastPlus = GroundOr(driver, eastM + offsetM, southM, centerY);
            double eastMinus = GroundOr(driver, eastM - offsetM, southM, centerY);
            double southPlus = GroundOr(driver, eastM, southM + offsetM, centerY);
            double southMinus = GroundOr(driver, eastM, southM - offsetM, centerY);

            double spanCm = 2.0 * offsetM * 100.0;
            double dzde = (eastPlus - eastMinus) / spanCm;
            double dzds = (southPlus - southMinus) / spanCm;

            return Math.Sqrt(dzde * dzde + dzds * dzds);
        }

        private static double GroundOr(
            PlanetNearFieldDriver driver, double eastM, double southM, double fallbackCm)
        {
            return driver.TryGetGroundElevationMCm(eastM, southM, out double elevationCm)
                ? elevationCm
                : fallbackCm;
        }

        /// <summary>清掉某个区的图层体积（换区/该区不再有图层时）。</summary>
        private static void ClearLayers(long regionId)
        {
            var director = FindDirectorScript();

            if (director == null)
            {
                _layerRegion = 0;
                return;
            }

            string json = RegionLayerAdapter.BuildEmpty(regionId, 1);

            if (!director.ApplyRegionDocument(json, regionId, PCGSceneOrigin.Remote, "system", out string error))
                Debug.LogWarning($"[PCG] 区域 {regionId} 旧图层清理失败：{error}");

            _layerRegion = 0;
        }

        /// <summary>找导演；没有就在驱动所在的 Actor 下建一个（世界场景不需要预摆）。</summary>
        private static PCGSceneDirector EnsureDirector(PlanetNearFieldDriver driver)
        {
            var existing = FindDirectorScript();

            if (existing != null)
            {
                EnsureTick(existing);
                return existing;
            }

            var owner = driver?.Actor;

            if (owner == null)
                return null;

            // 导演本身是 Actor（生成器脚本是它的子组件），所以直接 new 出来挂到驱动下。
            var director = new PCGSceneDirector { Name = "PCG_RegionDirector", Parent = owner };

            director.ApplyOnStart = false;
            director.AllowLiveUpdates = true;
            director.MaxGenerationsPerApply = 2;

            EnsureTick(director);

            Debug.Log("[PCG] 场景里没有 PCGSceneDirector，已自动创建一个区域导演。");
            return director;
        }

        /// <summary>导演只排队，不自己逐帧跑；挂一个 driver 脚本，否则排到第 3 个图层就再也不动了。</summary>
        private static void EnsureTick(PCGSceneDirector director)
        {
            var tick = director.GetScript<PCGSceneDirectorDriver>();

            if (tick == null)
                tick = director.AddScript<PCGSceneDirectorDriver>();

            if (tick == null)
            {
                Debug.LogWarning("[PCG] 给导演挂 PCGSceneDirectorDriver 失败，生成队列不会继续消化。");
                return;
            }

            tick.Target = director;
            tick.LivePollSeconds = 0f;
        }

        private static PCGSceneDirector FindDirectorScript()
        {
            var actors = Level.GetActors<Actor>();

            if (actors == null)
                return null;

            for (int i = 0; i < actors.Length; i++)
            {
                if (actors[i] is PCGSceneDirector director && director.IsActiveInHierarchy)
                    return director;
            }

            return null;
        }

        private static PlanetNearFieldDriver FindDriver()
        {
            var actors = Level.GetActors<Actor>();

            if (actors == null)
                return null;

            // 驱动是 Script 不是 Actor：脚本挂在某个 Actor 上，要逐个问 GetScript。
            for (int i = 0; i < actors.Length; i++)
            {
                var driver = actors[i].GetScript<PlanetNearFieldDriver>();

                if (driver != null && driver.Enabled)
                    return driver;
            }

            return null;
        }

        private static string Short(string value) =>
            string.IsNullOrEmpty(value) ? "-" : (value.Length <= 12 ? value : value.Substring(0, 12) + "…");
    }
}
