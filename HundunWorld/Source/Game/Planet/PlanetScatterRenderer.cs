using System;
using System.Collections.Generic;
using FlaxEngine;
using Horizon.Planet;
using Horizon.Planet.Content;
using PCG.Execution;
using PCG.Graph;
using HundunWorld.Game.PCG;

namespace HundunWorld.Game.Planet
{
    /// <summary>
    /// 星球地表散布的渲染器：把 <see cref="PlanetScatter"/> 的结论摆成 Flax Foliage 实例。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>一块 patch 一个 Foliage Actor。</b>Foliage 的实例是一个扁平数组，删中间一个会整体搬移；
    /// 玩家每走一格就要卸 5 块，用 RemoveInstance 逐条删会变成 O(n²)。整块 Actor 销毁重建是 O(1)，
    /// 而每块最多几千个实例，重建成本落在可接受范围。
    /// </para>
    /// <para>
    /// <b>只摆已经就位的地形。</b>散布点的高度来自 patch 高度图；地形还没上传就摆，会得到一圈
    /// 悬空或埋进地里的模型。所以 <c>IsPatchReady</c> 是硬门槛，没就位的下一帧再来。
    /// </para>
    /// <para>
    /// <b>规则来自区域文档。</b>密度/排除区/强制群系都读 <see cref="RegionContentRuntime.ActiveBiomeRules"/>：
    /// GM 改完（含本地预览）只要 <see cref="RequestRebuild"/> 一次，整个窗口按新规则重摆。
    /// </para>
    /// </remarks>
    public sealed class PlanetScatterRenderer : Script
    {
        /// <summary>散布种子：同一世界恒定；改它等于让全世界的植被重排。</summary>
        public const long Seed = PlanetScatter.DefaultSeed;

        /// <summary>每帧最多重建几块 patch（一块 ≈ 几千实例，别在一帧里做完整窗口）。</summary>
        public int PatchesPerFrame = 2;

        /// <summary>要渲染的驱动（由驱动在启动时注入）。</summary>
        public PlanetNearFieldDriver Driver;

        private static PlanetScatterRenderer _instance;

        private readonly Dictionary<PatchKey, Foliage> _patches = new Dictionary<PatchKey, Foliage>();

        /// <summary>每块 patch 建实例时用的是哪一版高度（与 <see cref="PlanetNearFieldDriver.UploadedVersion"/> 对账）。</summary>
        private readonly Dictionary<PatchKey, long> _builtVersion = new Dictionary<PatchKey, long>();

        private readonly Dictionary<int, Model> _models = new Dictionary<int, Model>();
        private readonly List<Model> _typeModels = new List<Model>();
        private readonly List<float> _typeCull = new List<float>();
        private readonly Dictionary<int, int> _typeIndex = new Dictionary<int, int>();
        private readonly Dictionary<PatchKey, int> _counts = new Dictionary<PatchKey, int>();
        private readonly List<ScatterPoint> _points = new List<ScatterPoint>(4096);

        private float[] _heights;
        private long _regionId;
        private bool _rebuildAll;
        private int _instances;

        /// <summary>
        /// 地形笔刷正在连续涂抹：这期间高度每 0.15 s 变一次，跟着重摆整窗植被会明显掉帧。
        /// 版本跟随时先按住，抬手（<see cref="SetTerrainEditing"/> 置回 false）再统一跟上。
        /// </summary>
        private static bool _terrainEditing;

        /// <summary>笔刷拖动期间暂停"高度版本变了就重摆"，抬手后由 <see cref="RequestRebuild"/> 统一重摆。</summary>
        public static void SetTerrainEditing(bool editing)
        {
            _terrainEditing = editing;
        }

        /// <summary>当前窗口里的 patch 数（诊断用）。</summary>
        public static int PatchCount => _instance?._patches.Count ?? 0;

        /// <summary>当前摆出来的实例数（诊断用）。</summary>
        public static int InstanceCount => _instance?._instances ?? 0;

        /// <summary>请求整个窗口按当前规则重摆（提交/预览/换区后调用）。</summary>
        public static void RequestRebuild()
        {
            if (_instance != null)
                _instance._rebuildAll = true;
        }

        /// <summary>一句话状态（<c>/pcg status</c> 用）。</summary>
        public static string Describe() =>
            _instance == null
                ? "散布渲染器未启动"
                : $"{_instance._patches.Count} 块 patch / {_instance._instances} 个实例";

        /// <summary>
        /// 当前窗口的植被摆放进度（过场加载就绪判定用，主线程调用）。
        /// built 把"确实为空、已记账"的 patch 也算作已处理，否则空 patch 会被误判成永远做不完。
        /// </summary>
        public static void GetWindowProgress(PlanetNearFieldDriver driver, out int built, out int total)
        {
            built = 0;
            total = 0;

            var instance = _instance;

            if (instance == null)
                return;

            driver ??= instance.Driver;

            if (driver == null)
                return;

            var desired = driver.DesiredPatches;

            if (desired == null)
                return;

            total = desired.Count;

            for (int i = 0; i < desired.Count; i++)
            {
                if (instance._patches.ContainsKey(desired[i]))
                    built++;
            }
        }

        public override void OnStart()
        {
            base.OnStart();

            _instance = this;
            _heights = new float[PlanetPatchSampler.HeightmapLength];

            // 上一轮会话若在涂抹中途结束，这个静态开关会留在"编辑中"；新会话必须复位，
            // 否则"高度版本变了就重摆"会一直被按住。
            _terrainEditing = false;

            LoadModels();

            _regionId = Driver != null ? Driver.CurrentFrame.Key.ToId() : 0;
        }

        public override void OnUpdate()
        {
            base.OnUpdate();

            if (Driver == null || _heights == null)
                return;

            long region = Driver.CurrentFrame.Key.ToId();

            if (region != _regionId)
            {
                ClearAll();
                _regionId = region;
            }

            if (_rebuildAll)
            {
                ClearAll();
                _rebuildAll = false;
            }

            var desired = Driver.DesiredPatches;

            if (desired == null || desired.Count == 0)
                return;

            // 出窗的整块销毁（不逐条删实例）。
            var wanted = new HashSet<PatchKey>();

            for (int i = 0; i < desired.Count; i++)
                wanted.Add(desired[i]);

            var stale = new List<PatchKey>();

            foreach (var pair in _patches)
                if (!wanted.Contains(pair.Key))
                    stale.Add(pair.Key);

            for (int i = 0; i < stale.Count; i++)
                DestroyPatch(stale[i]);

            // 地形被编辑后 patch 会重传：高度版本一变就说明这块已经驻留的实例长在旧地面上，
            // 必须重摆（否则抬/压完的地面上会浮着一层旧植被）。拖动期间先按住，抬手统一重摆。
            if (!_terrainEditing)
            {
                var outdated = new List<PatchKey>();

                foreach (var pair in _patches)
                {
                    if (!wanted.Contains(pair.Key))
                        continue;

                    long version = Driver.UploadedVersion(pair.Key);

                    if (version == 0)
                        continue;

                    if (!_builtVersion.TryGetValue(pair.Key, out long builtVersion) || builtVersion != version)
                        outdated.Add(pair.Key);
                }

                for (int i = 0; i < outdated.Count; i++)
                    DestroyPatch(outdated[i]);

                if (outdated.Count > 0)
                {
                    Debug.Log($"[PCG/Scatter] 地形高度已更新，重摆 {outdated.Count} 块 patch" +
                              "（实例跟随新地面）。");
                }
            }

            int built = 0;

            for (int i = 0; i < desired.Count && built < Math.Max(1, PatchesPerFrame); i++)
            {
                var key = desired[i];

                if (_patches.ContainsKey(key))
                    continue;

                if (!Driver.IsPatchReady(key))
                    continue;

                BuildPatch(key);
                built++;
            }
        }

        public override void OnDestroy()
        {
            ClearAll();

            if (ReferenceEquals(_instance, this))
                _instance = null;

            base.OnDestroy();
        }

        private void LoadModels()
        {
            _models.Clear();
            _typeModels.Clear();
            _typeCull.Clear();
            _typeIndex.Clear();

            var species = PlanetScatterCatalog.Species;
            var typeOfModelId = new Dictionary<Guid, int>();

            for (int i = 0; i < species.Count; i++)
            {
                var sp = species[i];
                string name = PlanetScatterCatalog.ModelNameOf(sp.Id);

                if (string.IsNullOrEmpty(name))
                    continue;

                Guid id = PCGBuiltinModels.IdOf(name);
                var model = PCGAssetLoading.Resolve<Model>(id);

                if (model == null)
                {
                    Debug.LogWarning($"[PCG/Scatter] 物种 {sp.Name} 的模型 '{name}' 取不到，跳过。");
                    continue;
                }

                _models[sp.Id] = model;

                // 一个 Foliage 里同一份模型只能占一个类型：引擎的 AddFoliageType 对重复模型
                // 只打一条错误并拒绝，而实例的 Type 是类型下标——按物种各加一份会让
                // 针叶/阔叶/芦苇/碎石的下标越过 FoliageTypes.Count，AddInstance 直接断言崩溃
                // （Foliage.cpp:810，实测 2026-12-05）。所以类型按模型去重，多个物种共用一个类型。
                int type;

                if (id != Guid.Empty && typeOfModelId.TryGetValue(id, out type))
                {
                    // 同一个模型资产：复用已有类型。
                }
                else
                {
                    type = -1;

                    for (int t = 0; t < _typeModels.Count; t++)
                    {
                        if (ReferenceEquals(_typeModels[t], model))
                        {
                            type = t;
                            break;
                        }
                    }

                    if (type < 0)
                    {
                        type = _typeModels.Count;
                        _typeModels.Add(model);
                        _typeCull.Add(0.0f);
                    }

                    if (id != Guid.Empty)
                        typeOfModelId[id] = type;
                }

                _typeIndex[sp.Id] = type;

                // 共用类型后视距只能取各物种里最大的那份：取小的会把阔叶（280 m）按灌木（120 m）裁掉。
                float cull = PlanetScatterCatalog.CullDistanceOf(sp.Id);
                if (cull > _typeCull[type])
                    _typeCull[type] = cull;
            }

            if (_typeModels.Count > 0)
            {
                Debug.Log($"[PCG/Scatter] 物种 {_typeIndex.Count} 个 → Foliage 类型 {_typeModels.Count} 个" +
                          "（同模型物种共用类型）。");
            }
        }

        private void BuildPatch(PatchKey key)
        {
            var terrain = Driver.EngineTerrain;

            if (terrain == null)
                return;

            // 用"已经写进引擎的那份"高度：主线程重新采样一块要近 180 ms，不能放在帧里。
            // 高度与版本必须一起取（同一把锁）：否则可能"用旧高度摆、记下新版本"，之后再也不重摆。
            if (!Driver.TryGetUploadedHeights(key, _heights, out long heightsVersion))
                return;

            var frame = Driver.CurrentFrame;
            var rules = RegionContentRuntime.ActiveBiomeRules;

            PlanetScatter.BuildPatch(key, in frame, _heights, PlanetScatterCatalog.Species, _points, Seed, rules);

            if (_points.Count == 0)
            {
                // 空也要留一个记账：否则每帧都会重新采样一遍这块。
                _patches[key] = null;
                _counts[key] = 0;
                _builtVersion[key] = heightsVersion;
                return;
            }

            var foliage = new Foliage
            {
                Name = $"PCG_Scatter_{key.X}_{key.Z}",
                Parent = terrain,
                LocalPosition = Vector3.Zero,
                LocalOrientation = Quaternion.Identity,
                LocalScale = Vector3.One,
            };

            // 类型必须在同一块 foliage 里按同一顺序加，实例里的 Type 才是下标。
            for (int t = 0; t < _typeModels.Count; t++)
            {
                foliage.AddFoliageType(_typeModels[t]);

                // 视距：草/芦苇远看没有意义，一直画只是白烧填充率。
                // 共用类型的物种在这里已经取过最大视距（见 LoadModels）。
                float cull = _typeCull[t];

                if (cull > 0.0f)
                {
                    var foliageType = foliage.GetFoliageType(t);

                    if (foliageType != null && foliageType.CullDistance != cull)
                        foliageType.CullDistance = cull;
                }
            }

            int added = 0;
            int typeCount = foliage.FoliageTypesCount;

            for (int i = 0; i < _points.Count; i++)
            {
                var point = _points[i];

                if (!_typeIndex.TryGetValue(point.SpeciesId, out int type))
                    continue;

                // 防御：类型下标越界会让引擎在 AddInstance 里直接断言（Foliage.cpp:810）。
                // 正常装配下不会发生；这里宁可少摆一株，也不要把编辑器打崩。
                if (type < 0 || type >= typeCount)
                    continue;

                var instance = new FoliageInstance
                {
                    Type = (ushort)type,
                    Transform = new Transform(
                        new Vector3((float)point.EastCm, (float)point.UpCm, (float)point.SouthCm),
                        Quaternion.RotationAxis(Vector3.Up, point.YawDeg * Mathf.DegreesToRadians),
                        new Vector3((float)point.ScaleXZ, (float)point.ScaleY, (float)point.ScaleXZ)),
                    Random = RandomOf(point),
                };

                foliage.AddInstance(ref instance);
                added++;
            }

            foliage.RebuildClusters();

            _patches[key] = foliage;
            _counts[key] = added;
            _builtVersion[key] = heightsVersion;
            _instances += added;
        }

        private static float RandomOf(ScatterPoint point)
        {
            // 位置派生 [0,1]：同一处每次重建得到同一个随机值，避免"重建一次树就换一副样子"。
            double value = point.EastCm * 0.017 + point.SouthCm * 0.031 + point.SpeciesId * 0.113;
            value -= Math.Floor(value);
            return (float)value;
        }

        private void DestroyPatch(PatchKey key)
        {
            if (!_patches.TryGetValue(key, out var foliage))
                return;

            if (foliage != null)
                Destroy(foliage);

            _patches.Remove(key);
            _builtVersion.Remove(key);

            if (_counts.TryGetValue(key, out int count))
            {
                _instances = Math.Max(0, _instances - count);
                _counts.Remove(key);
            }
        }

        private void ClearAll()
        {
            foreach (var pair in _patches)
                if (pair.Value != null)
                    Destroy(pair.Value);

            _patches.Clear();
            _counts.Clear();
            _builtVersion.Clear();
            _instances = 0;
        }
    }
}
