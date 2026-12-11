using Orleans;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MemoryPack;
using Horizon.Game.Message.Network;

namespace Horizon.Orleans.Interface
{
    /// <summary>
    /// 任务系统Grain接口 - 负责任务接取、进度更新、完成、放弃
    /// </summary>
    [global::Orleans.CodeGeneration.Version(1)]
    public interface IQuestGrain : IGrainWithGuidKey
    {
        /// <summary>
        /// 接受任务
        /// </summary>
        /// <param name="questId">任务模板ID</param>
        /// <param name="questName">任务名称</param>
        /// <param name="description">任务描述</param>
        /// <param name="questType">任务类型 (0=主线, 1=支线, 2=日常, 3=周常)</param>
        /// <param name="level">任务等级要求</param>
        /// <param name="rewards">任务奖励</param>
        /// <returns>是否接受成功</returns>
        Task<bool> AcceptQuestAsync(int questId, string questName, string description, int questType, int level, Dictionary<string, int> rewards);

        /// <summary>
        /// 按服务端任务模板接任务：只收 questId，名称/描述/奖励全部读 <c>Game_HunduShijie_QuestTemplate</c>。
        /// <para>
        /// 上面那个 <see cref="AcceptQuestAsync"/> 由调用方自带 rewards，只能给服务端内部流程用；
        /// 任何来自客户端的"接任务"都必须走这一条，否则玩家可以自己声明任务奖励。
        /// </para>
        /// </summary>
        /// <param name="questId">任务模板 ID</param>
        /// <returns>接到的任务快照；模板缺失或未注册时为 null（不静默当成成功）。</returns>
        /// <summary>
        /// 按服务端模板接任务。<paramref name="characterLevel"/> 必须是**网关从角色 Grain 读到的权威等级**
        /// （不是客户端上报值）：等级门槛以前只在可接列表侧过滤，接取侧不校，等于"列表帮你挡、直连接取就绕过"。
        /// 读不到等级时传 0 —— 任何有门槛的任务都会因此被拒（fail closed）。
        /// </summary>
        Task<QuestData?> AcceptFromTemplateAsync(int questId, int characterLevel);

        /// <summary>
        /// 更新任务目标进度
        /// </summary>
        /// <param name="questId">任务ID</param>
        /// <param name="objectiveIndex">目标索引</param>
        /// <param name="progressCount">进度增量</param>
        /// <returns>是否更新成功</returns>
        Task<bool> UpdateQuestProgressAsync(int questId, int objectiveIndex, int progressCount);

        /// <summary>
        /// 完成任务（领取奖励）
        /// </summary>
        /// <param name="questId">任务ID</param>
        /// <returns>任务完成结果</returns>
        Task<QuestCompleteResult> CompleteQuestAsync(int questId);

        /// <summary>
        /// 放弃任务
        /// </summary>
        /// <param name="questId">任务ID</param>
        /// <returns>是否放弃成功</returns>
        Task<bool> AbandonQuestAsync(int questId);

        /// <summary>
        /// 获取所有进行中的任务
        /// </summary>
        /// <returns>进行中的任务列表</returns>
        Task<List<QuestData>> GetActiveQuestsAsync();

        /// <summary>
        /// 获取已完成的任务列表
        /// </summary>
        /// <returns>已完成的任务列表</returns>
        Task<List<QuestData>> GetCompletedQuestsAsync();

        /// <summary>
        /// 获取单个任务详情
        /// </summary>
        /// <param name="questId">任务ID</param>
        /// <returns>任务详情</returns>
        Task<QuestData?> GetQuestAsync(int questId);

        /// <summary>
        /// 添加任务目标
        /// </summary>
        /// <param name="questId">任务ID</param>
        /// <param name="objectiveType">目标类型</param>
        /// <param name="description">目标描述</param>
        /// <param name="requiredCount">需要完成数量</param>
        /// <returns>是否添加成功</returns>
        Task<bool> AddQuestObjectiveAsync(int questId, string objectiveType, string description, int requiredCount);

        /// <summary>
        /// 上报一条已经由服务端确认的任务触发事件（击杀、获得/使用物品、首次探索、对话、物件交互）。
        /// <para>
        /// Grain 只检查本角色活动任务中与 <see cref="QuestTriggerEvent.Kind"/>、目标编号匹配的条目，
        /// 调用方不需要也不应该先扫描任务列表。同一事件可能重复投递，目标完成后再次上报为 no-op。
        /// </para>
        /// </summary>
        Task<QuestTriggerResult> ReportTriggerAsync(QuestTriggerEvent trigger);

        /// <summary>背包等后台链路使用的单向通知：调用方不等待任务 Grain 返回，避免跨 Grain 循环等待。</summary>
        [global::Orleans.Concurrency.OneWay]
        Task NotifyTriggerAsync(QuestTriggerEvent trigger);

        /// <summary>背包持有量校准的单向通知版本。</summary>
        [global::Orleans.Concurrency.OneWay]
        Task NotifyItemHoldingsAsync(int templateId, int heldCount);

        /// <summary>
        /// 按权威持有量校准收集类目标。用于"收集/持有 N 个物品"：
        /// 获得、交易、消耗、丢弃后都以背包实际数量为准，避免把任务奖励/交易重复累计成收集数量。
        /// </summary>
        Task<QuestTriggerResult> SyncItemHoldingsAsync(int templateId, int heldCount);
    }

    /// <summary>
    /// 任务触发事件。TargetId 的含义由 Kind 决定：怪物/NPC/物品模板、五行域号或区域 long ID。
    /// </summary>
    [GenerateSerializer]
    public sealed class QuestTriggerEvent
    {
        [Id(0)] public QuestTriggerKind Kind { get; set; }
        [Id(1)] public long TargetId { get; set; }
        [Id(2)] public int Count { get; set; } = 1;
        /// <summary>击杀怪物的五行域；仅 Kind=KillMonster 且目标为任意击杀时使用。</summary>
        [Id(3)] public int Domain { get; set; }
        /// <summary>调用方幂等键；当前用于日志/排障，目标完成状态本身可吸收重复事件。</summary>
        [Id(4)] public string EventId { get; set; } = string.Empty;
        /// <summary>true 时不经中继重复推送；仅供已拿到返回快照的兼容调用方使用。</summary>
        [Id(5)] public bool SuppressRelayPush { get; set; }
    }

    /// <summary>任务触发类别；数值与任务目标 codec 的类别一一对应。</summary>
    public enum QuestTriggerKind : byte
    {
        KillMonster = 1,
        KillDomain = 2,
        TalkNpc = 3,
        CollectItem = 4,
        UseItem = 5,
        ReachZone = 6,
        InteractProp = 7,
    }

    /// <summary>一次触发产生的已确认进度；没有匹配目标时 Updated 为空。</summary>
    [GenerateSerializer]
    public sealed class QuestTriggerResult
    {
        [Id(0)] public List<QuestTriggeredObjective> Updated { get; set; } = new();
    }

    /// <summary>任务 Grain 返回的权威目标快照，供网关推送客户端。</summary>
    [GenerateSerializer]
    public sealed class QuestTriggeredObjective
    {
        [Id(0)] public int QuestId { get; set; }
        [Id(1)] public string QuestName { get; set; } = string.Empty;
        [Id(2)] public int ObjectiveIndex { get; set; }
        [Id(3)] public int CurrentCount { get; set; }
        [Id(4)] public int RequiredCount { get; set; }
        [Id(5)] public bool IsCompleted { get; set; }
        [Id(6)] public bool QuestReadyToSubmit { get; set; }
        /// <summary>进度所属角色；网关据此只推给该角色的本网关连接。</summary>
        [Id(7)] public ulong CharacterId { get; set; }
    }

    /// <summary>
    /// 网关把任务进度推给在线角色的中继。实现必须是 IGrainObserver，
    /// 由任务 Grain 在进度变更后调用；多网关各自只推自己的连接。
    /// </summary>
    public interface IQuestProgressGatewayObserver : IGrainObserver
    {
        Task OnQuestProgressAsync(QuestTriggeredObjective update);
    }

    /// <summary>
    /// 全服任务进度中继：各网关注册自己的观察者，任务 Grain 只与这个单例通信。
    /// 订阅保存在内存中，网关断线/重启后由宿主服务重新注册。
    /// </summary>
    public interface IQuestProgressRelayGrain : IGrainWithIntegerKey
    {
        Task SubscribeAsync(string gatewayId, IQuestProgressGatewayObserver observer);
        Task UnsubscribeAsync(string gatewayId);
        Task BroadcastAsync(QuestTriggeredObjective update);
    }

    public static class QuestProgressRelayKeys
    {
        public const long Singleton = 1;
    }

    /// <summary>
    /// 副本系统Grain接口 - 负责副本创建、进入、通关、奖励发放
    /// </summary>
    [global::Orleans.CodeGeneration.Version(1)]
    public interface IDungeonGrain : IGrainWithGuidKey
    {
        /// <summary>
        /// 创建副本实例
        /// </summary>
        /// <param name="dungeonTemplateId">副本模板ID</param>
        /// <param name="dungeonName">副本名称</param>
        /// <param name="difficulty">难度 (0=普通, 1=困难, 2=英雄, 3=地狱)</param>
        /// <param name="maxPlayers">最大玩家数</param>
        /// <param name="timeLimitMinutes">时间限制（分钟）</param>
        /// <returns>是否创建成功</returns>
        Task<bool> CreateDungeonAsync(int dungeonTemplateId, string dungeonName, int difficulty, int maxPlayers, int timeLimitMinutes);

        /// <summary>
        /// 玩家进入副本
        /// </summary>
        /// <param name="playerId">玩家ID</param>
        /// <returns>是否进入成功</returns>
        Task<bool> EnterDungeonAsync(Guid playerId);

        /// <summary>
        /// 玩家离开副本
        /// </summary>
        /// <param name="playerId">玩家ID</param>
        /// <returns>是否离开成功</returns>
        Task<bool> LeaveDungeonAsync(Guid playerId);

        /// <summary>
        /// 击败Boss/完成阶段
        /// </summary>
        /// <param name="bossId">Boss/阶段ID</param>
        /// <returns>是否击败成功</returns>
        Task<bool> DefeatBossAsync(int bossId);

        /// <summary>
        /// 完成副本
        /// </summary>
        /// <returns>副本完成结果</returns>
        Task<DungeonCompleteResult> CompleteDungeonAsync();

        /// <summary>
        /// 获取副本信息
        /// </summary>
        /// <returns>副本信息</returns>
        Task<DungeonData> GetDungeonInfoAsync();

        /// <summary>
        /// 检查副本是否超时
        /// </summary>
        /// <returns>是否超时</returns>
        Task<bool> IsTimedOutAsync();

        /// <summary>
        /// 获取副本内玩家列表
        /// </summary>
        /// <returns>玩家列表</returns>
        Task<List<Guid>> GetPlayersAsync();

        /// <summary>
        /// 添加Boss/阶段到副本
        /// </summary>
        /// <param name="bossId">Boss/阶段ID</param>
        /// <param name="bossName">Boss名称</param>
        /// <returns>是否添加成功</returns>
        Task<bool> AddBossAsync(int bossId, string bossName);
    }
}
