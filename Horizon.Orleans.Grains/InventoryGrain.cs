using Horizon.Core.Abstract;
using Horizon.Entities;
using Horizon.Game.Core;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Sim.Items;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Logging;
using Orleans;
using Orleans.Runtime;
using MemoryPack;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Horizon.Orleans.Grains
{
    /// <summary>
    /// 物品系统Grain实现 - 负责物品管理、背包操作
    /// </summary>
    public class InventoryGrain : Grain, IInventoryItemGrantGrain
    {
        /// <summary>
        /// 合法装备槽位上界。必须与客户端 <c>HundunWorld.Game.EquipmentSlot</c> 枚举的最大值一致
        /// （0=Head … 14=Face、<b>15=Appearance 外观</b>）。此前硬编码 13，导致客户端把面饰穿到
        /// Face 槽时被服务端静默拒绝——面饰永远装不上；外观槽追加后同步抬到 15。
        /// </summary>
        public const int MaxEquippedSlot = 15;

        /// <summary>行囊固定容量：540 格（客户端每页 12×5，共 9 页）。</summary>
        public const int BaseCapacity = 540;

        /// <summary>单件储物格的格数上限（模板 <c>container_slots</c> 的取值范围就是 0-36）。</summary>
        public const int MaxContainerSlots = 36;

        /// <summary>扩展储物格接口保留的槽位数；固定 540 格后不再增加总容量。</summary>
        public const int MaxContainers = 4;

        /// <summary>容量上限固定为 540 格，保证页面始终为 9 页。</summary>
        public const int MaxCapacity = BaseCapacity;

        private readonly ILogger<InventoryGrain> _logger;
        private readonly IPersistentState<InventoryState> _inventoryState;

        /// <summary>物品模板表上下文。只为把材料缺项说成"锐金砂×6"而不是"物品 910001 需 6"。</summary>
        private readonly IDataContext<GameEntityContext, Horizon.Model.GameModel.ItemTemplateEntity, int>? _itemTemplateContext;

        public InventoryGrain(
            ILogger<InventoryGrain> logger,
            [PersistentState("inventory", "GameStore")] IPersistentState<InventoryState> inventoryState,
            IDataContext<GameEntityContext, Horizon.Model.GameModel.ItemTemplateEntity, int>? itemTemplateContext = null)
        {
            _logger = logger;
            _inventoryState = inventoryState;
            _itemTemplateContext = itemTemplateContext;
        }

        public override async Task OnActivateAsync(CancellationToken cancellationToken)
        {
            _logger.LogInformation("InventoryGrain {GrainKey} activating.", this.GetPrimaryKey());

            if (_inventoryState.State.Items == null)
                _inventoryState.State.Items = new Dictionary<long, ItemInfo>();

            if (_inventoryState.State.EquippedItems == null)
                _inventoryState.State.EquippedItems = new Dictionary<int, long>();

            // 旧存档里没有明细字典：补空即可，卸下时会回退成桩 ItemInfo（不炸，但保真度受限）。
            if (_inventoryState.State.EquippedItemDetails == null)
                _inventoryState.State.EquippedItemDetails = new Dictionary<int, ItemInfo>();

            // 容量迁移：旧档容量不足 540 格时一次抬到 540，避免界面显示空格子而服务端拒收。
            // 已经扩到 540 格及以上的角色只会被收敛到固定上限，不会丢物品。
            if (_inventoryState.State.Capacity < BaseCapacity)
            {
                _logger.LogInformation(
                    "背包容量迁移：{Old} → {New}（基础容量），GrainKey={GrainKey}",
                    _inventoryState.State.Capacity, BaseCapacity, this.GetPrimaryKey());
                _inventoryState.State.Capacity = BaseCapacity;
                await _inventoryState.WriteStateAsync();
            }
            else if (_inventoryState.State.Capacity > MaxCapacity)
            {
                // 反方向也要兜：脏数据（手改库/旧脚本）读出 9999 格时，界面会画出十页空格。
                _logger.LogWarning(
                    "背包容量超上限，收敛到 {Max}（原值 {Old}），GrainKey={GrainKey}",
                    MaxCapacity, _inventoryState.State.Capacity, this.GetPrimaryKey());
                _inventoryState.State.Capacity = MaxCapacity;
                await _inventoryState.WriteStateAsync();
            }

                        _inventoryState.State.AlchemyOperations ??= new Dictionary<string, InventoryAlchemyJournal>();
            _inventoryState.State.EquipOperations ??= new Dictionary<string, EquipOperationJournal>();

            // 旧档修复：历史版本忽略 max_stack / 装备不堆叠，已经把多件装备或超上限材料写进同一格。
            // 激活时按模板事实拆回单件/多格，否则规则修好了界面仍显示"默2 / 玄10"的旧堆叠。
            await EnsureStacksNormalizedAsync();
            await base.OnActivateAsync(cancellationToken);
        }

        private bool _stacksNormalized;

        /// <summary>
        /// 把旧存档里违反堆叠规则的条目拆开（幂等，只处理 Count 超过模板上限的条目）：
        /// 装备/不可堆叠（上限 1）拆成逐件 Count=1 的独立实例；可堆叠物品按 max_stack 切成多格；
        /// 已穿装备明细里 Count&gt;1 的多余件退回背包。总数不变，容量不够时保留未拆部分并记日志。
        /// </summary>
        private async Task EnsureStacksNormalizedAsync()
        {
            if (_stacksNormalized) return;
            _stacksNormalized = true;

            var state = _inventoryState.State;
            if (state.Items == null) return;

            var factsCache = new Dictionary<int, ItemTemplateFacts>();
            var changed = false;

            // 已穿明细：旧 bug 可能把整叠穿在同一个槽上，只保留 1 件在槽位，其余逐件退回背包。
            if (state.EquippedItemDetails != null)
            {
                foreach (var entry in state.EquippedItemDetails.ToList())
                {
                    var detail = entry.Value;
                    if (detail == null || detail.Count <= 1) continue;
                    var overflow = detail.Count - 1;
                    detail.Count = 1;
                    while (overflow > 0)
                    {
                        if (state.Items.Count >= state.Capacity)
                        {
                            detail.Count += overflow;
                            _logger.LogWarning(
                                "装备堆叠归一：背包已满，槽位 {Slot} 仍保留多余 {Count} 件 template={TemplateId}",
                                entry.Key, overflow, detail.TemplateId);
                            break;
                        }
                        var piece = CloneReceipt(detail);
                        piece.Count = 1;
                        piece.ItemId = AllocateItemId(state);
                        state.Items[piece.ItemId] = piece;
                        overflow--;
                    }
                    changed = true;
                }
            }

            foreach (var entry in state.Items.OrderBy(kv => kv.Key).ToList())
            {
                var item = entry.Value;
                if (item == null || item.Count <= 0 || item.TemplateId <= 0) continue;

                if (!factsCache.TryGetValue(item.TemplateId, out var facts))
                {
                    facts = await ReadItemFactsAsync(item.TemplateId);
                    factsCache[item.TemplateId] = facts;
                }
                // 模板查不到时无法判断上限，保持原样，绝不误拆。
                if (!facts.Resolved) continue;

                var maxStack = ResolveMaxStack(facts);
                if (item.Count <= maxStack) continue;

                var overflow = item.Count - maxStack;
                var originalCount = item.Count;
                var moved = 0;
                while (overflow > 0)
                {
                    if (state.Items.Count >= state.Capacity)
                    {
                        _logger.LogWarning(
                            "背包堆叠归一：容量已满，保留超出上限的堆叠 itemId={ItemId} template={TemplateId} extra={Extra}",
                            item.ItemId, item.TemplateId, overflow);
                        break;
                    }
                    var chunk = Math.Min(maxStack, overflow);
                    var clone = CloneReceipt(item);
                    clone.Count = chunk;
                    clone.ItemId = AllocateItemId(state);
                    state.Items[clone.ItemId] = clone;
                    overflow -= chunk;
                    moved += chunk;
                    changed = true;
                }
                item.Count = originalCount - moved;
            }

            if (changed)
            {
                _logger.LogInformation("背包堆叠归一完成：按模板 max_stack/装备单件规则拆分旧堆叠 InBag={Count}", state.Items.Count);
                await _inventoryState.WriteStateAsync();
            }
        }

        public async Task<InventoryInfo> GetInventoryAsync()
        {
            try
            {
                var state = _inventoryState.State;
                await EnsureStacksNormalizedAsync();

                // 清掉历史数据里的 Attributes（Dictionary<string, object>）：MemoryPack 序列化 object 值
                // 会抛 "System.Object is not registered in this provider"，导致整包快照发不出去。
                // 这些条目是旧版本写入的 max_stack，客户端本来就按缺省 99 兜底，清掉不丢有效信息。
                foreach (var item in state.Items.Values)
                {
                    if (item.Attributes is { Count: > 0 })
                    {
                        item.Attributes.Clear();
                    }
                }

                var info = new InventoryInfo
                {
                    Items = state.Items.Values.ToList(),
                    Capacity = state.Capacity,
                    CurrentCount = state.Items.Count,
                    UpdateTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    EquipVersion = state.EquipVersion
                };
                return info;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "获取背包信息失败");
                throw;
            }
        }

        public async Task<ItemChangeInfo> ItemOperationAsync(ItemChangeInfo request)
        {
            try
            {
                _logger.LogInformation("物品操作: ItemId={ItemId}, ChangeType={ChangeType}", request.ItemId, request.ChangeType);

                switch (request.ChangeType)
                {
                    case 0: // 增加
                        await AddItemAsync(request.TemplateId, request.ChangeCount);
                        break;
                    case 1: // 减少
                        await RemoveItemAsync(request.ItemId, request.ChangeCount);
                        break;
                }

                return request;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "物品操作失败: ItemId={ItemId}", request.ItemId);
                throw;
            }
        }

        public async Task<bool> AddItemAsync(int templateId, int quantity, int quality = 0)
        {
            return await AddItemWithReceiptAsync(templateId, quantity, quality) != null;
        }

        public async Task<ItemInfo?> AddItemWithReceiptAsync(int templateId, int quantity, int quality = 0)
        {
            if (templateId <= 0 || quantity <= 0 || quality < 0) return null;
            var state = _inventoryState.State;
            var facts = await ReadItemFactsAsync(templateId);
            // 材料实例的品质跟着模板品阶走（见 NormalizeQuality），要赶在容量/堆叠判定之前换算，
            // 否则会按调用方随手传的 0 去比堆叠，同一个材料被拆成两行。
            quality = NormalizeQuality(facts, quality);

            // 容量与按 max_stack 拆分都在 AddItemCore 里一次性算清（不足整套拒绝，不静默少发）。
            var granted = AddItemCore(state, facts, templateId, quantity, quality);
            if (granted == null) return null;
            await _inventoryState.WriteStateAsync();
            await NotifyQuestTriggerAsync(new QuestTriggerEvent
            {
                Kind = QuestTriggerKind.CollectItem,
                TargetId = templateId,
                Count = granted.Count,
            });
            return granted;
        }

        /// <summary>
        /// 材料实例的品质不是自由属性：每个材料模板本身就是一个品阶（720 段是「一档一个 item_id」），
        /// 所以实例品质必须等于模板的 <c>base_quality</c>（= 全局品阶 - 1，见 <see cref="ItemQualityChain"/>）。
        /// <para>
        /// 在 Grain 这一层收敛，是因为发材料的入口太多（掉落、商店、任务、拍卖、合成），
        /// 任何一个漏传 quality 都会让「紫材料」在行囊里显示成「凡品」白框。
        /// 装备/丹药这类品质可变的物品不受影响——只有 <see cref="ItemClass.Material"/> 会被改写。
        /// </para>
        /// <para>模板表查不到（单测/降级）时保留调用方传进来的值，不凭空造品质。</para>
        /// </summary>
        private static int NormalizeQuality(in ItemTemplateFacts facts, int quality)
            => IsMaterial(facts) ? ItemQualityChain.Clamp(facts.BaseQuality) : quality;

        /// <summary>模板是否材料（item_type = 4）。未解析的模板一律当作"不是"。</summary>
        private static bool IsMaterial(in ItemTemplateFacts facts)
            => facts.Resolved && facts.ItemType == (int)ItemClass.Material;

        /// <summary>模板是否可穿戴装备（inventory_type 1..16，含外观槽 16）。未解析的模板一律当作"不是"。</summary>
        private static bool IsEquippable(in ItemTemplateFacts facts)
            => facts.Resolved && facts.InventoryType >= 1 && facts.InventoryType <= 16;

        private static ItemInfo? AddItemCore(InventoryState state, ItemTemplateFacts facts, int templateId, int quantity, int quality)
        {
            if (templateId <= 0 || quantity <= 0 || quality < 0) return null;
            quality = NormalizeQuality(facts, quality);

            var maxStack = ResolveMaxStack(facts);
            if (maxStack <= 1)
            {
                // 装备 / max_stack=1 的不可堆叠物品：每件独立占位（Count=1），绝不合并。
                if (state.Items.Count + quantity > state.Capacity) return null;
                ItemInfo? first = null;
                for (int i = 0; i < quantity; i++)
                {
                    var instance = new ItemInfo
                    {
                        ItemId = AllocateItemId(state),
                        TemplateId = templateId,
                        Count = 1,
                        Quality = quality,
                        ItemLevel = facts.ItemLevel > 0 ? facts.ItemLevel : 0,
                        SetId = facts.SetId > 0 ? facts.SetId : 0,
                        Durability = facts.Durability,
                        Affixes = new List<ItemAffixLine>(),
                    };
                    MergeTemplateFacts(instance, facts);
                    state.Items[instance.ItemId] = instance;
                    first ??= instance;
                }
                return first == null ? null : CloneReceipt(first);
            }

            // 可堆叠物品：按模板 max_stack 补齐已有堆叠，再按上限逐格新建；容量不足整套拒绝。
            var stacks = FindMergeStacks(state, facts, templateId, quality);
            var neededSlots = CountNewStacksNeeded(stacks, maxStack, quantity);
            if (state.Items.Count + neededSlots > state.Capacity) return null;

            var remaining = quantity;
            ItemInfo? receiptStack = null;
            foreach (var stack in stacks)
            {
                if (remaining <= 0) break;
                var room = maxStack - stack.Count;
                if (room <= 0) continue;
                if (IsMaterial(facts) && stack.Quality != quality) stack.Quality = quality;
                var add = Math.Min(room, remaining);
                stack.Count += add;
                remaining -= add;
                MergeTemplateFacts(stack, facts);
                receiptStack ??= stack;
            }

            while (remaining > 0)
            {
                var chunk = Math.Min(maxStack, remaining);
                var stack = new ItemInfo
                {
                    ItemId = AllocateItemId(state),
                    TemplateId = templateId,
                    Count = chunk,
                    Quality = quality,
                };
                MergeTemplateFacts(stack, facts);
                state.Items[stack.ItemId] = stack;
                remaining -= chunk;
                receiptStack ??= stack;
            }

            if (receiptStack == null) return null;
            var receipt = CloneReceipt(receiptStack);
            receipt.Count = quantity;
            return receipt;
        }

        /// <summary>
        /// 未查到模板时的叠加缺省值。与客户端兜底的 99 一致；查到模板则以模板 <c>max_stack</c> 为准。
        /// 装备（inventory_type 1..16）永远按单件处理，无视模板/调用方参数。
        /// </summary>
        private const int UnresolvedMaxStack = 99;

        private static int ResolveMaxStack(in ItemTemplateFacts facts)
        {
            if (IsEquippable(facts)) return 1;
            if (!facts.Resolved) return UnresolvedMaxStack;
            return facts.MaxStack > 0 ? facts.MaxStack : 1;
        }

        /// <summary>
        /// 可参与合并的已有堆叠：同模板 + 同品质；材料因历史上写入过错误品质（0），
        /// 只要模板相同就一并归位（材料品质由模板唯一决定）。
        /// </summary>
        private static List<ItemInfo> FindMergeStacks(InventoryState state, in ItemTemplateFacts facts, int templateId, int quality)
        {
            var material = IsMaterial(facts);
            var stacks = new List<ItemInfo>();
            foreach (var item in state.Items.Values)
            {
                if (item == null || item.Count <= 0 || item.TemplateId != templateId) continue;
                if (item.Quality == quality || material) stacks.Add(item);
            }
            stacks.Sort((a, b) => a.ItemId.CompareTo(b.ItemId));
            return stacks;
        }

        private static int CountNewStacksNeeded(List<ItemInfo> stacks, int maxStack, int quantity)
        {
            var remaining = quantity;
            foreach (var stack in stacks)
            {
                if (remaining <= 0) break;
                var room = maxStack - stack.Count;
                if (room <= 0) continue;
                remaining -= Math.Min(room, remaining);
            }
            return remaining <= 0 ? 0 : (remaining + maxStack - 1) / maxStack;
        }

        /// <summary>
        /// 分配新的背包实例 ID：跳过已被背包/装备占用的号，避免旧存档/测试夹具里
        /// <c>NextItemId</c> 落后于存量 KEY 时新实例覆盖旧物品。
        /// </summary>
        private static long AllocateItemId(InventoryState state)
        {
            state.Items ??= new Dictionary<long, ItemInfo>();
            var id = state.NextItemId;
            while (state.Items.ContainsKey(id)
                   || (state.EquippedItems != null && state.EquippedItems.ContainsValue(id))
                   || (state.EquippedItemDetails != null && state.EquippedItemDetails.Values.Any(d => d != null && d.ItemId == id)))
            {
                id++;
            }
            state.NextItemId = id + 1;
            return id;
        }

        private static List<ItemAffixLine> CloneAffixes(List<ItemAffixLine>? affixes)
        {
            if (affixes == null || affixes.Count == 0) return new List<ItemAffixLine>();
            var copy = new List<ItemAffixLine>(affixes.Count);
            foreach (var line in affixes)
            {
                if (line == null) continue;
                copy.Add(new ItemAffixLine { AffixId = line.AffixId, StatType = line.StatType, Value = line.Value });
            }
            return copy;
        }

        public async Task<bool> ConsumeAlchemyMaterialsAsync(string operationId, List<AlchemyMaterial> materials)
        {
            if (string.IsNullOrEmpty(operationId) || materials == null || materials.Count == 0) return false;
            var state = _inventoryState.State;
            if (state.AlchemyOperations.TryGetValue(operationId, out var existing))
            {
                if (existing.Consumed == null || existing.MaterialsRefunded) return false;
                return existing.Consumed.Count == materials.Count && existing.Consumed
                    .Zip(materials).All(pair => pair.First.ItemId == pair.Second.ItemId && pair.First.Count == pair.Second.Count);
            }
            if (materials.Any(m => m == null || m.ItemId <= 0 || m.Count <= 0)) return false;

            var needs = materials.GroupBy(m => m.ItemId).ToDictionary(g => g.Key, g => g.Sum(m => m.Count));
            var takeByItem = new Dictionary<long, int>();
            foreach (var need in needs)
            {
                var remaining = need.Value;
                foreach (var entry in state.Items)
                {
                    if (remaining <= 0) break;
                    if (entry.Value.TemplateId != need.Key || entry.Value.Count <= 0) continue;
                    var take = Math.Min(remaining, entry.Value.Count);
                    takeByItem[entry.Key] = take;
                    remaining -= take;
                }
                if (remaining > 0) return false;
            }

            foreach (var take in takeByItem) TakeItemCore(state, take.Key, take.Value);
            state.AlchemyOperations[operationId] = new InventoryAlchemyJournal
            {
                Consumed = materials.Select(m => new AlchemyMaterial
                {
                    ItemId = m.ItemId, Name = m.Name, Count = m.Count,
                    Held = m.Held, Season = m.Season, IsFuel = m.IsFuel
                }).ToList()
            };
            await _inventoryState.WriteStateAsync();
            return true;
        }

        public async Task<bool> RefundAlchemyMaterialsAsync(string operationId)
        {
            if (string.IsNullOrEmpty(operationId)) return false;
            var state = _inventoryState.State;
            if (!state.AlchemyOperations.TryGetValue(operationId, out var journal) || journal.Consumed == null)
                return false;
            if (journal.MaterialsRefunded) return true;

            var needs = journal.Consumed.GroupBy(m => m.ItemId).ToDictionary(g => g.Key, g => g.Sum(m => m.Count));
            var facts = new Dictionary<int, ItemTemplateFacts>();
            int extraSlots = 0;
            foreach (var need in needs)
            {
                facts[need.Key] = await ReadItemFactsAsync(need.Key);
                var maxStack = ResolveMaxStack(facts[need.Key]);
                extraSlots += maxStack <= 1
                    ? need.Value
                    : CountNewStacksNeeded(FindMergeStacks(state, facts[need.Key], need.Key, 0), maxStack, need.Value);
            }
            if (state.Items.Count + extraSlots > state.Capacity) return false;

            foreach (var need in needs)
                AddItemCore(state, facts[need.Key], need.Key, need.Value, 0);
            journal.MaterialsRefunded = true;
            await _inventoryState.WriteStateAsync();
            // 退款只是撤销本次炼丹消耗，不是新获得物品：不能借持有量校准把收集目标向前推。
            return true;
        }

        public async Task<ItemInfo?> GrantAlchemyItemAsync(string operationId, int templateId, int quality)
        {
            if (string.IsNullOrEmpty(operationId) || templateId <= 0 || quality < 0) return null;
            var state = _inventoryState.State;
            if (state.AlchemyOperations.TryGetValue(operationId, out var existing))
                return existing.Granted?.TemplateId == templateId && existing.Granted.Quality == quality
                    ? CloneReceipt(existing.Granted) : null;

            var granted = AddItemCore(state, await ReadItemFactsAsync(templateId), templateId, 1, quality);
            if (granted == null) return null;
            state.AlchemyOperations[operationId] = new InventoryAlchemyJournal { Granted = granted };
            await _inventoryState.WriteStateAsync();
            await NotifyQuestTriggerAsync(new QuestTriggerEvent
            {
                Kind = QuestTriggerKind.CollectItem,
                TargetId = templateId,
                Count = granted.Count,
            });
            return CloneReceipt(granted);
        }

        public async Task<bool> RefundAlchemyGrantAsync(string operationId)
        {
            if (string.IsNullOrEmpty(operationId)) return false;
            var state = _inventoryState.State;
            if (!state.AlchemyOperations.TryGetValue(operationId, out var journal) || journal.Granted == null)
                return false;
            if (journal.GrantRefunded) return true;

            var receipt = journal.Granted;
            if (!state.Items.TryGetValue(receipt.ItemId, out var item) || item.TemplateId != receipt.TemplateId || item.Count < receipt.Count)
                return false;
            TakeItemCore(state, receipt.ItemId, receipt.Count);
            journal.GrantRefunded = true;
            await _inventoryState.WriteStateAsync();
            return true;
        }

        private static ItemInfo CloneReceipt(ItemInfo item) => new()
        {
            ItemId = item.ItemId, TemplateId = item.TemplateId, Count = item.Count, Quality = item.Quality,
            Name = item.Name, Description = item.Description, ItemType = item.ItemType, Level = item.Level,
            IsBound = item.IsBound, ExpireTime = item.ExpireTime, Gems = new List<int>(item.Gems),
            Attributes = new Dictionary<string, object>(item.Attributes),
            Affixes = CloneAffixes(item.Affixes), EnhanceLevel = item.EnhanceLevel,
            Durability = item.Durability, ItemLevel = item.ItemLevel, SetId = item.SetId,
        };

        private static bool TakeItemCore(InventoryState state, long itemId, int quantity)
        {
            if (!state.Items.TryGetValue(itemId, out var item) || quantity <= 0 || item.Count < quantity) return false;
            item.Count -= quantity;
            if (item.Count == 0) state.Items.Remove(itemId);
            return true;
        }

        public async Task<bool> RemoveItemAsync(long itemId, int quantity)
        {
            try
            {
                var state = _inventoryState.State;

                if (!state.Items.TryGetValue(itemId, out var item))
                {
                    _logger.LogWarning("物品不存在: ItemId={ItemId}", itemId);
                    return false;
                }

                if (quantity <= 0 || item.Count < quantity)
                {
                    _logger.LogWarning("移除数量无效: ItemId={ItemId}, Count={Count}, RequestedRemove={Quantity}",
                        itemId, item.Count, quantity);
                    return false;
                }

                item.Count -= quantity;
                if (item.Count <= 0)
                {
                    state.Items.Remove(itemId);
                    _logger.LogInformation("物品移除完毕: ItemId={ItemId}", itemId);
                }
                else
                {
                    _logger.LogInformation("物品数量减少: ItemId={ItemId}, RemainingCount={Count}", itemId, item.Count);
                }

                await _inventoryState.WriteStateAsync();
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "移除物品失败: ItemId={ItemId}", itemId);
                throw;
            }
        }

        /// <summary>
        /// 秘籍模板 id 段起点：秘籍 id = 本值 + 它所教的技能 id。
        /// 与服务端种子、客户端 <c>ItemCatalog.BookIdBase</c> 同一契约，三处必须同值
        /// （docs/SKILL_WUXING_TREE_DESIGN.md §7.2）。
        /// </summary>
        public const int BookItemTemplateBase = 800000;

        /// <summary>物品表里"秘籍"这一档的 <c>item_type</c> 值。</summary>
        public const int SkillBookItemType = 6;

        /// <summary>
        /// 一件物品该不该按"秘籍"处理（转投 <c>SkillGrain.LearnFromBookAsync</c>）。
        /// <para>
        /// 号段只是**必要条件**，不是判据本身：库里有 15 行五行素材/信物也落在 800000+ 号段内
        /// （<c>910001..910015</c>，见 <c>docs/TECH_DEBT.md</c> T9）。只看号段会让
        /// ① 带 <c>use_effect=favor</c> 的信物被当成书研读、好感永远不加；
        /// ② 无效果的素材被拿去研读一个不存在的技能。
        /// 所以判据回到模板自己：未声明好感效果 **且** 档位确实是秘籍。
        /// </para>
        /// <para>
        /// <b>查不到模板时退回旧的号段口径</b>（未接库的部署、查询异常）——
        /// 读不到东西绝不能变成"所有书都用不了"。
        /// </para>
        /// </summary>
        /// <param name="templateId">物品模板 id。</param>
        /// <param name="profileResolved">是否真的读到了这一行模板。</param>
        /// <param name="itemType">读到的 <c>item_type</c>（读不到时为 0）。</param>
        /// <param name="declaresFavorEffect">模板 <c>use_effect</c> 是否声明了 <c>{"kind":"favor"}</c>。</param>
        public static bool RoutesAsSkillBook(int templateId, bool profileResolved, int itemType, bool declaresFavorEffect)
        {
            if (templateId < BookItemTemplateBase) return false;
            if (declaresFavorEffect) return false;
            return profileResolved ? itemType == SkillBookItemType : true;
        }

        public async Task<UseItemResponse> UseItemWithResultAsync(ulong characterId, long itemId, int count)
        {
            var response = new UseItemResponse();
            var take = count > 0 ? count : 1;
            var state = _inventoryState.State;

            if (!state.Items.TryGetValue(itemId, out var item))
            {
                response.Message = "物品不存在";
                return response;
            }
            if (item.Count < take)
            {
                response.Message = "物品数量不足";
                response.RemainingCount = item.Count;
                return response;
            }

            // 先问模板"这东西是什么档、声明了什么效果"，再决定走哪条分支。
            // 判据为什么要改：号段启发式（id ≥ 800000 就当秘籍）**排在**模板事实之前，
            // 于是同号段里的五行信物（910011..910015，use_effect={"kind":"favor"}）被当成"研读"转投
            // SkillGrain，好感效果**永远不会生效**——任务奖励发出去就是一张点了没反应的纸；
            // 而 910001..910010 这 10 件素材会被拿去研读一个不存在的技能。详见 TECH_DEBT T9。
            // 代价：每次"使用"多一次主键查询；原先非秘籍分支本来就要查一次，所以增量只落在真秘籍上。
            // 回退：把这三行换回 `if (item.TemplateId >= BookItemTemplateBase)` 即可（其余逻辑未动）。
            var profile = await ReadItemUseProfileAsync(item.TemplateId);
            var favorEffect = profile.Favor;

            // 秘籍：转投 SkillGrain 研读。门槛未达不吃书，掷签失败吃一本（由 BookConsumed 表达）。
            if (RoutesAsSkillBook(item.TemplateId, profile.Resolved, profile.ItemType, favorEffect is not null))
            {
                int skillId = item.TemplateId - BookItemTemplateBase;
                var skillGrain = GrainFactory.GetGrain<ISkillGrain>(
                    Horizon.Game.Core.GrainKeys.ForEntity(characterId));
                // 判定要用的事实（背包材料 / 分域好感 / 基础属性）在这里装配。
                // 本 Grain 处理这条消息期间是独占的（非重入），所以"判定时看到的数量"
                // 与稍后"真正扣掉的数量"之间不会被别的操作插队。
                var gate = await BuildLearnGateContextAsync(characterId);
                var learned = await skillGrain.LearnFromBookAsync((long)characterId, skillId, gate);

                response.Success = learned.Success;
                response.Message = learned.Message;
                // 修为随研读一并结算：数值由 SkillGrain 按经验两成算好带回，客户端据此更新顶部读数。
                response.ConsumedCultivation = learned.ConsumedCultivation;
                // 把"这一下其实是学会了技能"报给客户端：背包页只拿到 Success 时只能提示
                // "物品使用成功"，玩家不知道技能已经入手，也不会去刷新武学页/技能盘。
                if (learned.Success)
                {
                    response.LearnedSkillId = skillId;
                    response.LearnedSkillName = learned.LearnedSkill?.SkillName ?? string.Empty;
                }
                if (learned.BookConsumed) await UseItemAsync(itemId, take);

                // §14 的特殊材料：只有真习得成功才扣。扣减失败不回滚已成的习得——
                // 数量判定刚才已经过了，这里失败只可能是写库异常，记 warning 留人对着账补。
                if (learned.Success)
                {
                    for (int i = 0; i < learned.MaterialItemIds.Count && i < learned.MaterialCounts.Count; i++)
                    {
                        int templateId = learned.MaterialItemIds[i];
                        int need = learned.MaterialCounts[i];
                        if (need <= 0) continue;
                        if (!await ConsumeByTemplateAsync(characterId, templateId, need))
                            _logger.LogWarning(
                                "研读成功但材料扣减不完整: skill={SkillId} template={TemplateId} need={Need}",
                                skillId, templateId, need);
                    }
                }

                response.RemainingCount = state.Items.TryGetValue(itemId, out var left) ? left.Count : 0;
                return response;
            }

            // 五行信物一类的"用了就改变角色状态"的效果，只有这一方能同时看到"包里有几件"和
            // "该扣哪一格"，所以扣减与入账都在本 Grain 内完成：判定与写在同一条消息里，
            // 非重入 Grain 保证中间没有第二条操作插进来。
            // favorEffect 已在分支判定前取过（同一次查询，别在这再问一遍库）。
            var ok = await UseItemAsync(itemId, take);
            if (ok && favorEffect != null)
            {
                var favor = GrainFactory.GetGrain<IFavorabilityGrain>(
                    Horizon.Game.Core.GrainKeys.ForEntity(characterId));
                // 不记来源上限：信物本身就是一次性消耗品，成本即闸门
                int total = await favor.AddAsync(favorEffect.Value.Domain, favorEffect.Value.Delta * take);
                response.Success = true;
                response.Message = $"好感 +{favorEffect.Value.Delta * take}（该域现计 {total}）";
            }
            else
            {
                response.Success = ok;
                response.Message = ok ? "物品使用成功" : "使用失败";
            }
            response.RemainingCount = state.Items.TryGetValue(itemId, out var remaining) ? remaining.Count : 0;
            return response;
        }

        /// <summary>
        /// 读物品模板 <c>use_effect</c> 里的"换该域好感"效果
        /// （<c>{"kind":"favor","domain":n,"delta":m}</c>）。
        /// 模板表不可用时按"没有这种效果"处理：普通消耗品的使用绝不能因为查表失败而被拒。
        /// </summary>
        /// <summary>
        /// 一次查询读回"这行物品怎么用"的两条事实：档位 <c>item_type</c> 与 <c>use_effect</c> 里的好感效果。
        /// 分档判定与扣账都用它，所以**只查一次**（早先两个分支各查一次，改顺序后差点变成三次）。
        /// </summary>
        private async Task<(bool Resolved, int ItemType, (int Domain, int Delta)? Favor)> ReadItemUseProfileAsync(int templateId)
        {
            if (_itemTemplateContext == null || templateId <= 0) return (false, 0, null);
            try
            {
                var rows = await _itemTemplateContext.QueryAsync(t => t.Id == templateId);
                var row = rows?.FirstOrDefault();
                if (row == null) return (false, 0, null);
                return (true, row.ItemType, ParseFavorEffect(row.UseEffect));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "读物品模板失败，按号段旧口径处理。template={TemplateId}", templateId);
                return (false, 0, null);
            }
        }

        /// <summary>
        /// 物品模板的行囊事实（名称/描述/类型/堆叠/绑定/基础品质）。
        /// <c>Resolved=false</c> 表示模板表没查到这一行，其余字段无意义。
        /// </summary>
        private readonly record struct ItemTemplateFacts(
            bool Resolved, string Name, string Description, int ItemType, int MaxStack, int BindType,
            int InventoryType, int BaseQuality, int ItemLevel, int SetId, int Durability);

        /// <summary>
        /// 按模板 id 读一次行囊事实。模板表不可用时返回 <c>Resolved=false</c>，
        /// 调用方据此保留"只有模板 id"的旧行为，绝不让发货因为查表失败而失败。
        /// </summary>
        private async Task<ItemTemplateFacts> ReadItemFactsAsync(int templateId)
        {
            if (_itemTemplateContext == null || templateId <= 0)
            {
                return default;
            }

            try
            {
                var rows = await _itemTemplateContext.QueryAsync(t => t.Id == templateId);
                var row = rows?.FirstOrDefault();
                if (row == null)
                {
                    return default;
                }

                return new ItemTemplateFacts(
                    true,
                    row.ItemName ?? string.Empty,
                    row.Description ?? string.Empty,
                    row.ItemType,
                    row.MaxStack > 0 ? row.MaxStack : 1,
                    row.BindType,
                    row.InventoryType,
                    row.BaseQuality,
                    row.ItemLevel,
                    row.SetId ?? 0,
                    row.Durability);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "读物品模板事实失败，物品将只有模板 id。template={TemplateId}", templateId);
                return default;
            }
        }

        /// <summary>
        /// 把模板事实并进背包实例。<b>只补空、不覆盖</b>：
        /// 物品可能是玩家改造过的（改名/已绑定），每次堆叠都拿模板值刷一遍会把玩家状态抹掉。
        /// </summary>
        private static void MergeTemplateFacts(ItemInfo item, ItemTemplateFacts facts)
        {
            if (item == null || !facts.Resolved)
            {
                return;
            }

            if (string.IsNullOrEmpty(item.Name))
            {
                item.Name = facts.Name;
            }

            if (string.IsNullOrEmpty(item.Description))
            {
                item.Description = facts.Description;
            }

            if (item.ItemType == 0)
            {
                item.ItemType = facts.ItemType;
            }

            // 拾取绑定（bind_type=1）：进包即锁。装备绑定/使用绑定要等对应动作触发，这里不预判。
            if (facts.BindType == 1)
            {
                item.IsBound = true;
            }

            // 不再写 Attributes：它是 Dictionary<string, object>，MemoryPack 无法序列化 object 值
            // （System.Object is not registered in this provider），一旦有值整包背包快照就序列化失败，
            // 客户端收到 500 后行囊永远是空的。max_stack 走客户端缺省值（99），需要时再补专用字段。
        }

        /// <summary>解析 <c>{"kind":"favor","domain":n,"delta":m}</c>；格式不对就当作"没有这种效果"。</summary>
        private static (int Domain, int Delta)? ParseFavorEffect(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(raw);
                var root = doc.RootElement;
                if (root.ValueKind != System.Text.Json.JsonValueKind.Object) return null;
                if (!root.TryGetProperty("kind", out var kind)
                    || kind.GetString() != "favor") return null;
                if (!root.TryGetProperty("domain", out var domainEl) || !domainEl.TryGetInt32(out var domain)
                    || domain < 1 || domain > 5) return null;
                int delta = root.TryGetProperty("delta", out var deltaEl) && deltaEl.TryGetInt32(out var d) ? d : 0;
                return delta > 0 ? (domain, delta) : null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>模板表不可用时按"没有这种效果"处理：普通消耗品的使用绝不能因为查表失败而被拒。</summary>
        private async Task<(int Domain, int Delta)?> ReadFavorEffectAsync(int templateId)
            => (await ReadItemUseProfileAsync(templateId)).Favor;

        /// <summary>
        /// 装配 §14 动态门槛的判定输入。<b>只有 InventoryGrain 做这件事</b>：它本来就握着背包，
        /// 而 SkillGrain 反过来问它会与"秘籍研读"那条边凑成 Grain 环（非重入 Grain 互等死锁）。
        /// 读失败一律按"没有"处理：好感读不到就按零好感判，绝不因为查不到就放行。
        /// </summary>
        public async Task<LearnGateContext> BuildLearnGateContextAsync(ulong characterId)
        {
            var context = new LearnGateContext();

            var counts = new Dictionary<int, int>();
            if (_inventoryState.State.Items != null)
            {
                foreach (var entry in _inventoryState.State.Items.Values)
                {
                    if (entry == null || entry.TemplateId <= 0) continue;
                    counts.TryGetValue(entry.TemplateId, out var have);
                    counts[entry.TemplateId] = have + Math.Max(0, entry.Count);
                }
            }
            context.ItemCounts = counts;
            context.ItemNames = await LoadMaterialNamesAsync();

            try
            {
                var favor = GrainFactory.GetGrain<IFavorabilityGrain>(
                    Horizon.Game.Core.GrainKeys.ForEntity(characterId));
                context.FavorByDomain = await favor.GetByDomainAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "读取分域好感失败，本次按零好感判定。CharacterId={CharacterId}", characterId);
            }

            try
            {
                var info = await GrainFactory.GetGrain<ICharacterGrain>((long)characterId).GetCharacterInfoAsync(null);
                context.Allocation = info?.Allocation;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "读取角色基础属性失败。CharacterId={CharacterId}", characterId);
            }

            return context;
        }

        /// <summary>
        /// 只拉灵材那一段（按 id 区间），不为一句提示把整张物品模板表搬进 Grain。
        /// 模板表不可用时返回空表，判定文案退化成报 id。
        /// </summary>
        private async Task<Dictionary<int, string>> LoadMaterialNamesAsync()
        {
            var names = new Dictionary<int, string>();
            if (_itemTemplateContext == null) return names;

            try
            {
                var rows = await _itemTemplateContext.QueryAsync(t => t.Id >= 910000 && t.Id <= 919999);
                foreach (var t in rows)
                    if (t != null && !string.IsNullOrWhiteSpace(t.ItemName)) names[t.Id] = t.ItemName!;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "读取灵材名称失败，材料缺项将退化为报 id");
            }
            return names;
        }

        /// <summary>
        /// 按模板 id 跨堆叠扣减（材料可能散在好几个格子里）。先全量核对再动手：
        /// 不够就一票否决、一格都不扣，避免"扣了一半材料、习得又失败"的半态。
        /// </summary>
        public async Task<bool> ConsumeByTemplateAsync(ulong characterId, int templateId, int quantity)
        {
            var state = _inventoryState.State;
            if (quantity <= 0) return true;
            if (state.Items == null) return false;

            var stackIds = new List<long>();
            int available = 0;
            foreach (var entry in state.Items)
            {
                if (entry.Value == null || entry.Value.TemplateId != templateId) continue;
                available += Math.Max(0, entry.Value.Count);
                stackIds.Add(entry.Key);
                if (available >= quantity) break;
            }
            if (available < quantity) return false;

            int remaining = quantity;
            foreach (var stackId in stackIds)
            {
                if (remaining <= 0) break;
                if (!state.Items.TryGetValue(stackId, out var item)) continue;
                int take = Math.Min(remaining, Math.Max(0, item.Count));
                if (take <= 0) continue;
                await RemoveItemAsync(stackId, take);
                remaining -= take;
            }

            await _inventoryState.WriteStateAsync();
            return remaining <= 0;
        }

        /// <summary>按模板 id 跨堆叠统计持有数量（只读，不扣）。</summary>
        public Task<int> CountByTemplateAsync(ulong characterId, int templateId)
        {
            var state = _inventoryState.State;
            if (state.Items == null || templateId <= 0) return Task.FromResult(0);

            int total = 0;
            foreach (var entry in state.Items)
            {
                if (entry.Value == null || entry.Value.TemplateId != templateId) continue;
                total += Math.Max(0, entry.Value.Count);
            }
            return Task.FromResult(total);
        }

        /// <summary>
        /// 读取装备门槛。模板表不可用/行不存在/四项门槛全 0 时返回 null，调用方按 fail-open 处理，
        /// 不让"查不到门槛"变成"所有老装备都穿不上"。
        /// </summary>
        public async Task<EquipRequirementInfo?> GetEquipRequirementAsync(int templateId)
        {
            if (_itemTemplateContext == null || templateId <= 0) return null;

            try
            {
                var rows = await _itemTemplateContext.QueryAsync(t => t.Id == templateId);
                var row = rows?.FirstOrDefault();
                if (row == null) return null;
                if (row.RequireConstitution <= 0 && row.RequireAgility <= 0 &&
                    row.RequireStrength <= 0 && row.RequireIntelligence <= 0)
                    return null;

                return new EquipRequirementInfo
                {
                    Level = row.LevelRequire,
                    Constitution = row.RequireConstitution,
                    Agility = row.RequireAgility,
                    Strength = row.RequireStrength,
                    Intelligence = row.RequireIntelligence,
                };
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "读取装备门槛失败 TemplateId={TemplateId}", templateId);
                return null;
            }
        }

        public async Task<bool> UseItemAsync(long itemId, int quantity = 1)
        {
            try
            {
                var state = _inventoryState.State;

                if (!state.Items.TryGetValue(itemId, out var item))
                {
                    _logger.LogWarning("物品不存在: ItemId={ItemId}", itemId);
                    return false;
                }

                if (item.Count < quantity)
                {
                    _logger.LogWarning("物品数量不足: ItemId={ItemId}, Count={Count}, Required={Quantity}",
                        itemId, item.Count, quantity);
                    return false;
                }

                // 消耗物品
                item.Count -= quantity;
                if (item.Count <= 0)
                {
                    state.Items.Remove(itemId);
                }

                var templateId = item.TemplateId;
                await _inventoryState.WriteStateAsync();

                // 只在实际消耗成功后计数。使用效果仍由上层处理器按物品表执行，
                // 这里只负责任务事件，不把"打开使用界面/校验失败"算成使用次数。
                await NotifyQuestTriggerAsync(new QuestTriggerEvent
                {
                    Kind = QuestTriggerKind.UseItem,
                    TargetId = templateId,
                    Count = quantity,
                });

                _logger.LogInformation("使用物品成功: ItemId={ItemId}, UsedCount={Quantity}", itemId, quantity);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "使用物品失败: ItemId={ItemId}", itemId);
                throw;
            }
        }

        private async Task NotifyQuestTriggerAsync(QuestTriggerEvent trigger)
        {
            try
            {
                var characterId = GrainKeyMapper.ResolveCharacterId(this.GetPrimaryKey());
                if (characterId == 0) return;
                var quests = GrainFactory.GetGrain<IQuestGrain>(GrainKeys.ForQuest(characterId));
                await quests.NotifyTriggerAsync(trigger);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "物品使用任务事件上报失败 Kind={Kind}, Target={TargetId}",
                    trigger.Kind, trigger.TargetId);
            }
        }

        public async Task<bool> SortInventoryAsync()
        {
            try
            {
                var state = _inventoryState.State;

                // 按模板ID和品质排序重建字典
                var sortedItems = state.Items.Values
                    .OrderBy(i => i.TemplateId)
                    .ThenByDescending(i => i.Quality)
                    .ToList();

                state.Items.Clear();
                foreach (var item in sortedItems)
                {
                    state.Items[item.ItemId] = item;
                }

                await _inventoryState.WriteStateAsync();

                _logger.LogInformation("背包整理完成");
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "整理背包失败");
                throw;
            }
        }

        public async Task<bool> ExpandInventoryAsync(int slots)
        {
            try
            {
                if (slots <= 0)
                {
                    _logger.LogWarning("扩展背包槽位数无效: {Slots}", slots);
                    return false;
                }

                if (slots > MaxContainerSlots)
                {
                    // 单件储物格的格数（模板 container_slots 0-36）。超出的请求不是"多给几格"，
                    // 而是客户端算错了/被改包 —— 拒收，别把容量算成一个没人设计过的数。
                    _logger.LogWarning("单次扩展超过单件储物格上限: {Slots} > {Max}", slots, MaxContainerSlots);
                    return false;
                }

                var state = _inventoryState.State;
                int next = state.Capacity + slots;
                if (next > MaxCapacity)
                {
                    _logger.LogWarning(
                        "背包容量已达上限: {Current} + {Slots} > {Max}", state.Capacity, slots, MaxCapacity);
                    return false;
                }

                state.Capacity = next;
                await _inventoryState.WriteStateAsync();

                _logger.LogInformation("背包扩展成功: NewCapacity={Capacity}", _inventoryState.State.Capacity);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "扩展背包失败");
                throw;
            }
        }

        /// <summary>
        /// 按**模板 ID**（物品定义 ID）装备到指定槽位。
        /// <para>
        /// 存在的理由：客户端装备体系全程使用定义表 ID（10001..30001），而
        /// <see cref="EquipItemAsync"/> 要的是背包 grain 的自增实例 ID（从 1 起）。
        /// 让客户端去维护"定义 ID ↔ 实例 ID"映射极易出错，故在服务端做一次解析。
        /// 同模板多件时取实例 ID 最小的一件，保证行为确定。
        /// </para>
        /// <para><paramref name="slot"/> 传 -1 = 按模板部位自动选槽，见 <see cref="EquipItemAsync"/>。</para>
        /// </summary>
        public async Task<bool> EquipByTemplateAsync(int templateId, int slot)
            => (await EquipByTemplateWithResultAsync(templateId, slot, null, "")).Ok;

        public async Task<EquipVerdictInfo> EquipByTemplateWithResultAsync(
            int templateId, int slot, EquipCharacterFactsInfo? character, string operationId)
        {
            var state = _inventoryState.State;
            // 幂等：先查日志再解析实例（重放时物品可能已在身上/背包形态变了，不能再按当前状态裁决）。
            if (TryReplayEquipOperation(state, operationId, out var replay)) return replay;

            if (templateId <= 0)
                return await RejectEquipAsync(state, new EquipVerdict(EquipReject.NotOwned, "背包中没有该装备",
                    Array.Empty<EquipReason>(), -1, -1), operationId);

            long resolved = 0;
            foreach (var kv in state.Items)
            {
                if (kv.Value.TemplateId != templateId) continue;
                if (resolved == 0 || kv.Key < resolved) resolved = kv.Key;
            }

            if (resolved == 0)
            {
                _logger.LogWarning("背包内没有该模板的物品: TemplateId={TemplateId}", templateId);
                return await RejectEquipAsync(state, new EquipVerdict(EquipReject.NotOwned, "背包中没有该装备",
                    Array.Empty<EquipReason>(), -1, -1), operationId);
            }

            return await EquipItemWithResultAsync(resolved, slot, character, operationId ?? string.Empty);
        }

        /// <summary>模板 → 穿戴规则事实。模板表不可用或查不到行时返回 <c>Resolved=false</c>（调用方 fail-open）。</summary>
        private async Task<EquipTemplateFacts> ReadEquipFactsAsync(int templateId)
        {
            if (_itemTemplateContext == null || templateId <= 0)
                return default;

            try
            {
                var rows = await _itemTemplateContext.QueryAsync(t => t.Id == templateId);
                var row = rows?.FirstOrDefault();
                if (row == null) return default;

                return new EquipTemplateFacts(
                    true,
                    templateId,
                    row.ItemType,
                    row.SubType,
                    row.InventoryType,
                    row.ItemLevel,
                    row.LevelRequire,
                    row.RequireConstitution,
                    row.RequireAgility,
                    row.RequireStrength,
                    row.RequireIntelligence,
                    row.ItemFlags);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "读取穿戴模板事实失败 TemplateId={TemplateId}", templateId);
                return default;
            }
        }

        /// <summary>把当前已穿槽位装配成规则输入（模板 ID + 主手是否双手）。</summary>
        private async Task<EquipLoadoutFacts> BuildLoadoutAsync(InventoryState state)
        {
            var loadout = new EquipLoadoutFacts();
            foreach (var kv in state.EquippedItems)
            {
                var templateId = 0;
                if (state.EquippedItemDetails.TryGetValue(kv.Key, out var detail) && detail != null)
                    templateId = detail.TemplateId;

                var twoHanded = false;
                if (kv.Key == RoleEquipmentRules.RightHandSlot && templateId > 0)
                {
                    var facts = await ReadEquipFactsAsync(templateId);
                    twoHanded = facts.Resolved && RoleEquipmentRules.IsTwoHandedWeapon(facts.ItemType, facts.SubType);
                }

                loadout.BySlot[kv.Key] = new EquipEquippedItem(kv.Key, templateId, twoHanded);
            }
            return loadout;
        }

        private static EquipCharacterFacts ToCharacterFacts(EquipCharacterFactsInfo? info)
            => info is { Resolved: true }
                ? new EquipCharacterFacts(true, info.Level, info.Constitution, info.Agility, info.Strength, info.Intelligence)
                : new EquipCharacterFacts(false, 0, 0, 0, 0, 0);

        private static EquipVerdictInfo ToVerdictInfo(in EquipVerdict verdict, long equipVersion)
        {
            var info = new EquipVerdictInfo
            {
                Code = (int)verdict.Code,
                Text = verdict.Text ?? string.Empty,
                TargetSlot = verdict.TargetSlot,
                EvictSlot = verdict.EvictSlot,
                EquipVersion = equipVersion,
            };
            if (verdict.Reasons != null)
            {
                foreach (var r in verdict.Reasons)
                {
                    info.Reasons.Add(new EquipReasonInfo
                    {
                        Kind = (int)r.Kind,
                        Required = r.Required,
                        Current = r.Current,
                    });
                }
            }
            return info;
        }

        /// <summary>按 OperationId 回放已记录的裁决（幂等）；无日志/空 opId 返回 false。</summary>
        private static bool TryReplayEquipOperation(InventoryState state, string? operationId, out EquipVerdictInfo verdict)
        {
            verdict = null!;
            if (string.IsNullOrWhiteSpace(operationId) || state.EquipOperations == null) return false;
            if (!state.EquipOperations.TryGetValue(operationId.Trim(), out var journal) || journal == null)
                return false;

            verdict = new EquipVerdictInfo
            {
                Code = journal.Code,
                Text = journal.Text ?? string.Empty,
                TargetSlot = journal.TargetSlot,
                EvictSlot = journal.EvictSlot,
                EquipVersion = journal.EquipVersion,
            };
            if (journal.Reasons != null)
            {
                foreach (var r in journal.Reasons)
                {
                    if (r == null) continue;
                    verdict.Reasons.Add(new EquipReasonInfo { Kind = r.Kind, Required = r.Required, Current = r.Current });
                }
            }
            return true;
        }

        /// <summary>把裁决写入幂等日志（仅当 operationId 非空）。</summary>
        private static void RememberEquipOperation(InventoryState state, string? operationId, EquipVerdictInfo info)
        {
            if (string.IsNullOrWhiteSpace(operationId)) return;
            state.EquipOperations ??= new Dictionary<string, EquipOperationJournal>();
            var journal = new EquipOperationJournal
            {
                Code = info.Code,
                Text = info.Text ?? string.Empty,
                TargetSlot = info.TargetSlot,
                EvictSlot = info.EvictSlot,
                EquipVersion = info.EquipVersion,
            };
            if (info.Reasons != null)
            {
                foreach (var r in info.Reasons)
                {
                    if (r == null) continue;
                    journal.Reasons.Add(new EquipOperationReason { Kind = r.Kind, Required = r.Required, Current = r.Current });
                }
            }
            state.EquipOperations[operationId.Trim()] = journal;
        }

        /// <summary>失败裁决：带当前 EquipVersion；有 opId 时落幂等日志并持久化。</summary>
        private async Task<EquipVerdictInfo> RejectEquipAsync(InventoryState state, EquipVerdict verdict, string? operationId)
        {
            var info = ToVerdictInfo(verdict, state.EquipVersion);
            if (!string.IsNullOrWhiteSpace(operationId))
            {
                RememberEquipOperation(state, operationId, info);
                await _inventoryState.WriteStateAsync();
            }
            return info;
        }

        /// <summary>
        /// 把背包实例穿到槽位（旧签名，薄封装）。规则判定全部在 <see cref="EquipItemWithResultAsync"/> 内完成：
        /// 槽位裁决、等级/四维门槛、唯一装备、主副手互斥、背包空间。
        /// <para>
        /// <paramref name="slot"/> 传 <c>-1</c> 表示"由服务端按模板部位自动选槽"；
        /// 传具体槽位时必须与模板部位一致（防止把药水穿到头部）。
        /// 模板表不可用时退化为旧行为（信任客户端槽位），以免老数据/单测环境无法穿戴。
        /// </para>
        /// </summary>
        public async Task<bool> EquipItemAsync(long itemId, int slot)
            => (await EquipItemWithResultAsync(itemId, slot, null, "")).Ok;

        public async Task<EquipVerdictInfo> EquipItemWithResultAsync(
            long itemId, int slot, EquipCharacterFactsInfo? character, string operationId)
        {
            try
            {
                var state = _inventoryState.State;
                if (TryReplayEquipOperation(state, operationId, out var replay)) return replay;

                if (slot < -1 || slot > MaxEquippedSlot)
                {
                    _logger.LogWarning("装备槽位无效: Slot={Slot}", slot);
                    return await RejectEquipAsync(state, new EquipVerdict(EquipReject.SlotInvalid, "槽位无效",
                        Array.Empty<EquipReason>(), -1, -1), operationId);
                }

                if (!state.Items.TryGetValue(itemId, out var itemToEquip))
                {
                    _logger.LogWarning("物品不存在: ItemId={ItemId}", itemId);
                    return await RejectEquipAsync(state, new EquipVerdict(EquipReject.NotOwned, "背包中没有该装备",
                        Array.Empty<EquipReason>(), -1, -1), operationId);
                }

                // 规则裁决在 Grain 内执行（不依赖窗口层的预校验）：模板事实来自模板表，
                // 角色门槛事实由调用方（网关）从 CharacterGrain 画像装配传入。
                var facts = await ReadEquipFactsAsync(itemToEquip.TemplateId);
                var loadout = await BuildLoadoutAsync(state);
                var freeBagSlots = Math.Max(0, state.Capacity - state.Items.Count);
                var verdict = RoleEquipmentRules.CanEquip(
                    facts, ToCharacterFacts(character), loadout, slot, freeBagSlots);

                if (!verdict.Ok)
                {
                    _logger.LogWarning("装备被拒: ItemId={ItemId}, TemplateId={TemplateId}, Slot={Slot}, Code={Code}, Text={Text}",
                        itemId, itemToEquip.TemplateId, slot, verdict.Code, verdict.Text);
                    return await RejectEquipAsync(state, verdict, operationId);
                }

                var targetSlot = verdict.TargetSlot < 0 ? slot : verdict.TargetSlot;

                // 历史堆叠的装备（旧 bug 留下的 Count>1）只取 1 件上身，其余留背包：
                // 这种情况新件不腾出格子，换下的旧件/挤出的副手仍需有地方放，预检必须按净增重算。
                var splitsStack = itemToEquip.Count > 1;
                if (splitsStack)
                {
                    var returnedSlots = (state.EquippedItems.ContainsKey(targetSlot) ? 1 : 0)
                        + (verdict.EvictSlot >= 0 && state.EquippedItems.ContainsKey(verdict.EvictSlot) ? 1 : 0);
                    if (state.Items.Count + returnedSlots > state.Capacity)
                    {
                        return await RejectEquipAsync(state, new EquipVerdict(EquipReject.BagFull, "背包已满，无法退回被换下的装备",
                            new[] { new EquipReason(EquipReasonKind.Slot, 0, Math.Max(0, state.Capacity - state.Items.Count)) }, -1, -1), operationId);
                    }
                }

                // 主手双手武器挤出副手：副手先原样回背包（背包空间已在规则里预检）。
                if (verdict.EvictSlot >= 0)
                {
                    ReturnSlotToBag(state, verdict.EvictSlot);
                }

                // 换装：被换下的那件要按**原样**回到背包（含 Count/TemplateId 等），
                // 只凭物品ID重建会得到 Count=1 的桩物品。
                ReturnSlotToBag(state, targetSlot);

                ItemInfo equipped;
                if (splitsStack)
                {
                    // 从堆叠里拆出 1 件（新实例 ID，避免与留下的堆叠占同一个 ItemId），其余原地保留。
                    itemToEquip.Count -= 1;
                    equipped = CloneReceipt(itemToEquip);
                    equipped.ItemId = AllocateItemId(state);
                    equipped.Count = 1;
                }
                else
                {
                    state.Items.Remove(itemId);
                    equipped = itemToEquip;
                }
                // 穿上即绑（§12 决策⑧）：实例一旦上身即锁定绑定态，卸下后仍保持。
                equipped.IsBound = true;
                state.EquippedItems[targetSlot] = equipped.ItemId;
                state.EquippedItemDetails[targetSlot] = equipped;
                state.EquipVersion++;

                var success = ToVerdictInfo(new EquipVerdict(EquipReject.None, string.Empty,
                    Array.Empty<EquipReason>(), targetSlot, verdict.EvictSlot), state.EquipVersion);
                RememberEquipOperation(state, operationId, success);
                await _inventoryState.WriteStateAsync();
                _logger.LogInformation("装备物品成功: ItemId={ItemId}, Slot={Slot}, EquipVersion={Version}",
                    itemId, targetSlot, state.EquipVersion);
                return success;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "装备物品失败: ItemId={ItemId}, Slot={Slot}", itemId, slot);
                throw;
            }
        }

        /// <summary>把槽位上的装备按原样退回背包并清空槽位（旧存档缺明细时退化为单件并告警，绝不丢东西）。</summary>
        private void ReturnSlotToBag(InventoryState state, int slot)
        {
            if (!state.EquippedItems.TryGetValue(slot, out var itemId)) return;

            if (state.EquippedItemDetails.TryGetValue(slot, out var detail))
            {
                state.Items[itemId] = detail;
            }
            else
            {
                // 旧存档没有明细：至少保证物品不丢，退化为单件。
                state.Items[itemId] = new ItemInfo { ItemId = itemId, Count = 1 };
                _logger.LogWarning("槽位 {Slot} 的旧装备缺少完整明细，按 1 件还原: ItemId={ItemId}", slot, itemId);
            }

            state.EquippedItemDetails.Remove(slot);
            state.EquippedItems.Remove(slot);
        }

        public async Task<bool> UnequipItemAsync(int slot)
            => (await UnequipItemWithResultAsync(slot, "")).Ok;

        public async Task<EquipVerdictInfo> UnequipItemWithResultAsync(int slot, string operationId)
        {
            try
            {
                var state = _inventoryState.State;
                if (TryReplayEquipOperation(state, operationId, out var replay)) return replay;

                // 卸下只需要"哪些槽位有装备"这一层事实；装配用的模板查询不必做。
                var loadout = new EquipLoadoutFacts();
                foreach (var equippedSlot in state.EquippedItems.Keys)
                {
                    loadout.BySlot[equippedSlot] = new EquipEquippedItem(equippedSlot, 0, false);
                }

                var verdict = RoleEquipmentRules.CanUnequip(
                    loadout, slot, Math.Max(0, state.Capacity - state.Items.Count));
                if (!verdict.Ok)
                {
                    _logger.LogWarning("卸下被拒: Slot={Slot}, Code={Code}, Text={Text}", slot, verdict.Code, verdict.Text);
                    return await RejectEquipAsync(state, verdict, operationId);
                }

                var itemId = state.EquippedItems[slot];

                // 按装备时存下的完整明细原样还原；旧存档缺明细则退化为单件并告警。
                if (state.EquippedItemDetails.TryGetValue(slot, out var detail))
                {
                    state.Items[itemId] = detail;
                }
                else
                {
                    state.Items[itemId] = new ItemInfo { ItemId = itemId, Count = 1 };
                    _logger.LogWarning("槽位 {Slot} 的装备缺少完整明细，按 1 件还原: ItemId={ItemId}", slot, itemId);
                }

                state.EquippedItemDetails.Remove(slot);
                state.EquippedItems.Remove(slot);
                state.EquipVersion++;

                var success = ToVerdictInfo(new EquipVerdict(EquipReject.None, string.Empty,
                    Array.Empty<EquipReason>(), slot, -1), state.EquipVersion);
                RememberEquipOperation(state, operationId, success);
                await _inventoryState.WriteStateAsync();
                _logger.LogInformation("卸下装备成功: Slot={Slot}, ItemId={ItemId}, EquipVersion={Version}",
                    slot, itemId, state.EquipVersion);
                return success;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "卸下装备失败: Slot={Slot}", slot);
                throw;
            }
        }

        public Task<Dictionary<int, long>> GetEquippedItemsAsync()
        {
            try
            {
                return Task.FromResult(new Dictionary<int, long>(_inventoryState.State.EquippedItems));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "获取装备列表失败");
                throw;
            }
        }

        public Task<List<ItemInfo>> GetEquippedItemInfosAsync()
        {
            try
            {
                var state = _inventoryState.State;
                var result = new List<ItemInfo>(state.EquippedItems.Count);
                foreach (var kv in state.EquippedItems)
                {
                    // 明细缺失（旧存档）时至少回一个带 ID 的条目，别让整件装备在读取时消失。
                    result.Add(state.EquippedItemDetails.TryGetValue(kv.Key, out var detail)
                        ? detail
                        : new ItemInfo { ItemId = kv.Value, Count = 1 });
                }
                return Task.FromResult(result);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "获取已装备物品明细失败");
                throw;
            }
        }

        /// <summary>
        /// 槽位 → 完整物品信息。客户端渲染换装必须知道"哪件在哪个槽"，
        /// 只给 <see cref="GetEquippedItemInfosAsync"/> 的扁平列表会丢槽位。
        /// </summary>
        public Task<Dictionary<int, ItemInfo>> GetEquippedSlotsAsync()
        {
            try
            {
                var state = _inventoryState.State;
                var result = new Dictionary<int, ItemInfo>(state.EquippedItems.Count);
                foreach (var kv in state.EquippedItems)
                {
                    result[kv.Key] = state.EquippedItemDetails.TryGetValue(kv.Key, out var detail)
                        ? detail
                        : new ItemInfo { ItemId = kv.Value, Count = 1 };
                }
                return Task.FromResult(result);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "获取已装备槽位明细失败");
                throw;
            }
        }

        public Task<long> GetEquipVersionAsync()
            => Task.FromResult(_inventoryState.State.EquipVersion);

        /// <summary>已穿槽位 + 版本号的原子快照（同一次状态读，避免内容与版本错配）。</summary>
        public Task<EquipSnapshotInfo> GetEquippedSnapshotAsync()
        {
            try
            {
                var state = _inventoryState.State;
                var slots = new Dictionary<int, ItemInfo>(state.EquippedItems.Count);
                foreach (var kv in state.EquippedItems)
                {
                    slots[kv.Key] = state.EquippedItemDetails.TryGetValue(kv.Key, out var detail)
                        ? detail
                        : new ItemInfo { ItemId = kv.Value, Count = 1 };
                }
                return Task.FromResult(new EquipSnapshotInfo { Slots = slots, EquipVersion = state.EquipVersion });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "获取已装备快照失败");
                throw;
            }
        }

        /// <summary>
        /// 宝石槽上界。服务端没有物品定义表，孔数规则由客户端目录决定；
        /// 这里只做越界兜底（与 <see cref="MaxEquippedSlot"/> 的"信任客户端编号空间 + 硬夹上界"同模式）。
        /// </summary>
        public const int MaxGemSlots = 5;

        public async Task<(bool Success, string Message, List<int> Gems)> SocketGemAsync(long equipmentItemId, int gemSlot, int gemTemplateId)
        {
            try
            {
                var state = _inventoryState.State;

                if (gemSlot < 0 || gemSlot >= MaxGemSlots)
                    return (false, "宝石槽位无效", new List<int>());

                // 定位装备条目：背包内，或已装备（EquippedItemDetails 持完整条目，穿卸搬运的都是它）。
                ItemInfo equipment = null;
                if (!state.Items.TryGetValue(equipmentItemId, out equipment))
                {
                    foreach (var kv in state.EquippedItemDetails)
                    {
                        if (kv.Value != null && kv.Value.ItemId == equipmentItemId)
                        {
                            equipment = kv.Value;
                            break;
                        }
                    }
                }
                if (equipment == null)
                {
                    _logger.LogWarning("镶嵌宝石失败：装备不存在 ItemId={ItemId}", equipmentItemId);
                    return (false, "装备不存在", new List<int>());
                }

                var gems = equipment.Gems ??= new List<int>();

                if (gemTemplateId == 0)
                {
                    // 卸下：宝石从槽位回到背包（可再利用）。
                    if (gemSlot >= gems.Count || gems[gemSlot] <= 0)
                        return (false, "该槽位没有宝石", new List<int>(gems));

                    var removed = gems[gemSlot];
                    gems[gemSlot] = -1;
                    if (!await AddItemAsync(removed, 1, 0))
                    {
                        // 背包满：回滚槽位，宝石不能凭空蒸发。
                        gems[gemSlot] = removed;
                        return (false, "背包已满，无法卸下宝石", new List<int>(gems));
                    }
                    state.EquipVersion++;
                    await _inventoryState.WriteStateAsync();
                    _logger.LogInformation("卸下宝石: Equipment={Equip}, Slot={Slot}, Gem={Gem}", equipmentItemId, gemSlot, removed);
                    return (true, "宝石已卸下", new List<int>(gems));
                }

                // 镶嵌：从背包找一颗该模板宝石扣掉；槽内旧宝石换下回背包。
                ItemInfo gemSource = null;
                foreach (var kv in state.Items)
                {
                    if (kv.Value.TemplateId == gemTemplateId && kv.Value.Count > 0)
                    {
                        gemSource = kv.Value;
                        break;
                    }
                }
                // 无物品表可校验"gemTemplateId 确实是宝石"，至少拒绝拿装备实例自身当宝石。
                if (gemSource == null)
                    return (false, "背包中没有该宝石", new List<int>(gems));
                if (gemSource.ItemId == equipmentItemId)
                    return (false, "宝石无效", new List<int>(gems));

                while (gems.Count <= gemSlot)
                    gems.Add(-1);

                var replaced = gems[gemSlot];
                gems[gemSlot] = gemTemplateId;

                if (replaced > 0)
                {
                    // 先确认换下的旧宝石有地方放，再扣新宝石（避免"扣一还零"吞宝石）。
                    if (!await AddItemAsync(replaced, 1, 0))
                    {
                        gems[gemSlot] = replaced;
                        return (false, "背包已满，无法交换宝石", new List<int>(gems));
                    }
                }

                await RemoveItemAsync(gemSource.ItemId, 1);
                state.EquipVersion++;
                await _inventoryState.WriteStateAsync();

                _logger.LogInformation("镶嵌宝石: Equipment={Equip}, Slot={Slot}, Gem={Gem}, Replaced={Replaced}",
                    equipmentItemId, gemSlot, gemTemplateId, replaced);
                return (true, replaced > 0 ? "宝石已交换" : "宝石已镶嵌", new List<int>(gems));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "镶嵌宝石失败: Equipment={Equip}, Slot={Slot}", equipmentItemId, gemSlot);
                throw;
            }
        }
    }
}
