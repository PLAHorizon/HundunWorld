using System;
using System.Collections.Generic;
using FlaxEngine;
using Horizon.Game.Message.Network;
using ManagedHundunWorld.Network.Handlers;

namespace HundunWorld.Game.Network
{
    /// <summary>
    /// 制作客户端服务：清单 / 学配方 / 制作。
    /// <para>与商店、任务同一套纪律：回包在连接线程写缓存，页面靠 <see cref="Revision"/> 脏标记重绘；
    /// 价格、材料与成败全由服务端裁决，本地不预扣材料。</para>
    /// </summary>
    public sealed class CraftClientService
    {
        /// <summary>全局单例。</summary>
        public static CraftClientService Instance { get; } = new CraftClientService();

        private readonly object _gate = new object();
        private CraftMessageHandler _handler;
        private CraftingRecipe[] _recipes = Array.Empty<CraftingRecipe>();
        private int _revision;
        private string _lastNotice = string.Empty;
        private bool _pending;
        private bool _lastSuccess;
        private ItemInfo[] _craftedItems = Array.Empty<ItemInfo>();
        private long _consumedGold;
        private int _lastRequestAction = -1;

        /// <summary>下一页制作页应绑定的 NPC/设施实体 id（交互入口写入，页面取走后清零）。</summary>
        private ulong _requestedVendorEntity;

        private CraftClientService() { }

        public int Revision { get { lock (_gate) return _revision; } }

        /// <summary>当前 NPC/设施提供的配方（服务端算好的清单）。</summary>
        public CraftingRecipe[] Recipes { get { lock (_gate) return (CraftingRecipe[])_recipes.Clone(); } }

        public string LastNotice { get { lock (_gate) return _lastNotice; } }

        public bool Pending { get { lock (_gate) return _pending; } }

        /// <summary>最近一次回执是否成功（铸器页据此区分结果卡与红色失败原因）。</summary>
        public bool LastSuccess { get { lock (_gate) return _lastSuccess; } }

        /// <summary>最近一次成功回执的成品条目（铸器页显示结果卡）。</summary>
        public ItemInfo[] CraftedItems { get { lock (_gate) return (ItemInfo[])_craftedItems.Clone(); } }

        /// <summary>最近一次回执消耗的金币。</summary>
        public long ConsumedGold { get { lock (_gate) return _consumedGold; } }

        /// <summary>最近一次请求的动作：0 制作 / 1 学配方 / 2 清单 / 3 打造 / 4 材料升阶 / 5 材料提纯。</summary>
        public int LastRequestAction { get { lock (_gate) return _lastRequestAction; } }

        public void EnsureAttached()
        {
            var nm = HundunWorldGame.Instance?.NetworkManager;
            var handler = nm?.GetHandler<CraftMessageHandler>();
            if (handler == null || ReferenceEquals(handler, _handler)) return;

            if (_handler != null) _handler.Responded -= OnResponded;

            _handler = handler;
            _handler.Responded += OnResponded;
        }

        /// <summary>
        /// 拉取"这位 NPC 教什么 / 这个设施能做什么"，并记下"下一页制作页要绑定谁"。
        /// <para>分开记是因为路由会复用页面实例：页面在自己的 Update 里取走这个值再绑，
        /// 首次打开与复用旧页面走同一条路（与商店页同一条纪律）。</para>
        /// </summary>
        public bool RequestList(ulong entityId)
        {
            lock (_gate) _requestedVendorEntity = entityId;
            return Send(entityId, recipeId: 0, action: 2);
        }

        /// <summary>
        /// 页面绑定后拉清单：<b>只发请求，不改"待绑定实体"</b>。
        /// <para>与 <see cref="RequestList"/> 分开是必须的：<c>CraftingPage.Update</c> 每帧都
        /// <see cref="TakeRequestedVendor"/> 取走后调用 <c>OpenForVendor</c>；如果那里也用
        /// <see cref="RequestList"/>（它会把 entityId 重新写回待绑定），就形成
        /// "取走 → 写回 → 再取走"的每帧死循环——疯狂重发清单，并把
        /// <see cref="LastRequestAction"/> 一直压成 2（清单），合成回执到达时永远进不了
        /// "4/5" 分支复位 <c>_synthPending</c>，表现为一直停在"合成进行中…"且合成点不动。</para>
        /// <para>商店页早就是这个对称结构：<c>RequestOpen</c> 只记待绑定，<c>Open</c> 才发送。</para>
        /// </summary>
        public bool Open(ulong entityId) => Send(entityId, recipeId: 0, action: 2);

        /// <summary>取走待绑定实体（取一次即清；0 = 没有待绑定）。</summary>
        public ulong TakeRequestedVendor()
        {
            lock (_gate)
            {
                var value = _requestedVendorEntity;
                _requestedVendorEntity = 0;
                return value;
            }
        }

        /// <summary>向训练师学配方。</summary>
        public bool Learn(ulong entityId, int recipeId) => Send(entityId, recipeId, action: 1);

        /// <summary>在设施旁制作。</summary>
        public bool Craft(ulong entityId, int recipeId) => Send(entityId, recipeId, action: 0);

        /// <summary>
        /// 五行铸器：提交配方 + 逐件材料模板 id + 属性分支。
        /// <para>operationId 由调用方生成并保留；重试必须复用同一个 id，服务端据此幂等。</para>
        /// </summary>
        public bool Forge(ulong entityId, int recipeId, int branch, IReadOnlyList<int> materialTemplateIds, string operationId)
        {
            EnsureAttached();
            var game = HundunWorldGame.Instance;
            var nm = game?.NetworkManager;
            if (nm == null || string.IsNullOrWhiteSpace(operationId)) return false;

            var materials = new List<int>(materialTemplateIds?.Count ?? 0);
            if (materialTemplateIds != null)
            {
                for (var i = 0; i < materialTemplateIds.Count; i++) materials.Add(materialTemplateIds[i]);
            }

            lock (_gate)
            {
                _pending = true;
                _lastRequestAction = 3;
                _lastSuccess = false;
                _craftedItems = Array.Empty<ItemInfo>();
                _consumedGold = 0;
            }

            _ = nm.SendAsync(new CraftingRequest
            {
                CharacterId = game.PlayerId,
                RecipeId = recipeId,
                EntityId = entityId,
                Action = 3,
                Count = 1,
                OperationId = operationId,
                ForgeBranch = branch,
                ForgeMaterialTemplateIds = materials,
            });
            return true;
        }

        /// <summary>材料升阶（Action=4）：3 个同族同档材料。</summary>
        public bool Synthesize(ulong entityId, IReadOnlyList<int> materialTemplateIds, string operationId) =>
            SendMaterialSynthesis(entityId, materialTemplateIds, targetFamilyId: 0, action: 4, operationId);

        /// <summary>材料提纯（Action=5）：3 个同元素不同族材料 + 目标稀材族。</summary>
        public bool Refine(ulong entityId, IReadOnlyList<int> materialTemplateIds, int targetFamilyId, string operationId) =>
            SendMaterialSynthesis(entityId, materialTemplateIds, targetFamilyId, action: 5, operationId);

        private bool SendMaterialSynthesis(ulong entityId, IReadOnlyList<int> materialTemplateIds,
            int targetFamilyId, int action, string operationId)
        {
            EnsureAttached();
            var game = HundunWorldGame.Instance;
            var nm = game?.NetworkManager;
            if (nm == null || string.IsNullOrWhiteSpace(operationId)) return false;

            var materials = new List<int>(materialTemplateIds?.Count ?? 0);
            if (materialTemplateIds != null)
            {
                for (var i = 0; i < materialTemplateIds.Count; i++) materials.Add(materialTemplateIds[i]);
            }

            lock (_gate)
            {
                _pending = true;
                _lastRequestAction = action;
                _lastSuccess = false;
                _craftedItems = Array.Empty<ItemInfo>();
                _consumedGold = 0;
            }

            _ = nm.SendAsync(new CraftingRequest
            {
                CharacterId = game.PlayerId,
                EntityId = entityId,
                Action = action,
                Count = 1,
                OperationId = operationId,
                ForgeTargetFamilyId = targetFamilyId,
                ForgeMaterialTemplateIds = materials,
            });
            return true;
        }

        private bool Send(ulong entityId, int recipeId, int action)
        {
            EnsureAttached();
            var game = HundunWorldGame.Instance;
            var nm = game?.NetworkManager;
            if (nm == null || entityId == 0) return false;

            lock (_gate)
            {
                _pending = true;
                _lastRequestAction = action;
            }
            _ = nm.SendAsync(new CraftingRequest
            {
                CharacterId = game.PlayerId,
                RecipeId = recipeId,
                EntityId = entityId,
                Action = action,
                Count = 1,
            });
            return true;
        }

        private void OnResponded(CraftingResponse response)
        {
            if (response == null) return;

            lock (_gate)
            {
                _pending = false;
                _lastSuccess = response.Success;
                _consumedGold = response.ConsumedGold;
                _craftedItems = response.CraftedItems?.ToArray() ?? Array.Empty<ItemInfo>();

                // 清单回执带 Recipes；学/做回执带 Success + Message。两类共用同一个缓存。
                if (response.Recipes != null && response.Recipes.Count > 0) _recipes = response.Recipes.ToArray();
                _lastNotice = response.Success
                    ? response.Message
                    : "失败：" + response.Message;

                // 材料合成（升阶/提纯）：Message 之外还有品阶与产物属性，拼在提示后面，
                // 免得玩家只看到"升阶成功"却不知道升成了什么。
                var detail = DescribeSynthesis(response);
                if (detail.Length > 0) _lastNotice += detail;

                _revision++;
            }
        }

        /// <summary>合成回执的品阶/属性摘要；非合成路径返回空串（那几条路径不回填这些字段）。</summary>
        private static string DescribeSynthesis(CraftingResponse response)
        {
            if (!response.Success) return string.Empty;
            if (response.InputGrade <= 0 && response.OutputGrade <= 0) return string.Empty;

            var text = $"（{Horizon.Game.Sim.Items.MaterialGradeChain.Name(response.InputGrade)}"
                       + $" → {Horizon.Game.Sim.Items.MaterialGradeChain.Name(response.OutputGrade)}）";

            if (!response.HasAttributes) return text;

            return text + $" 攻{response.AttrAttack} 防{response.AttrDefense}"
                          + $" 亲和{response.AttrAffinity} 生{response.AttrHealth}";
        }
    }
}
