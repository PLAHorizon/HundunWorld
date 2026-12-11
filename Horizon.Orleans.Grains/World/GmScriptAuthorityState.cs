using System;
using System.Collections.Generic;
using MemoryPack;
using Orleans;

namespace Horizon.Orleans.Grains.World;

/// <summary>
/// 脚本化世界生成的授权热层状态（Orleans 持久化 → Redis 存储提供程序）。
/// <para>
/// 分层职责：<b>本状态是热层</b>，裁决读路径只碰它；<c>gm_script_grant</c> 表是权威层，
/// 授予/回收先落表再刷这里，Grain 激活时若热层为空则从表重建（设计方案 §4.4）。
/// </para>
/// </summary>
/// <remarks>
/// 项目规范：Grain 状态类需同时标注 <c>MemoryPackable</c> 与 <c>MemoryPackOrder</c>。
/// </remarks>
[MemoryPackable]
[GenerateSerializer]
public partial class GmScriptAuthorityState
{
    /// <summary>操作者角色 ID → 授权与预算状态。</summary>
    [MemoryPackOrder(0)]
    [Id(0)]
    public Dictionary<long, Horizon.Orleans.Interface.World.GmScriptGrantState> Operators { get; set; } = new();

    /// <summary>
    /// GM / 脚本操作审计（**有界环形**，最新在末尾）。
    /// <para>
    /// 为什么必须进持久层而不是只放 Grain 字段：Orleans 会按需**去激活**空闲 Grain，
    /// 进程内列表随之消失——于是"授予了什么、谁在什么时候造了怪"这类问题在重启或去激活后
    /// 一律查无记录，而 <c>/audit</c> 会如实返回空表，看起来像"没人做过"。
    /// 授权面要求可核查，因此审计与授权同层存 Redis。
    /// </para>
    /// <para>
    /// 只保留最近若干条：这是**运营留痕**不是合规归档，长期留存依赖 Silo 日志（每次授予/拒绝都有
    /// Warning/Information 行）。条数上限见 <c>GmCommandGrain.MaxDurableAuditEntries</c>。
    /// </para>
    /// </summary>
    [MemoryPackOrder(1)]
    [Id(1)]
    public List<Horizon.Orleans.Interface.World.GmAuditEntry> AuditLog { get; set; } = new();

    /// <summary>
    /// 通行证 GM 安全违规热计数（PassportId → 计数状态）。
    /// <para>
    /// 熔断判定（连续 3 次 / 5 分钟内 5 次）读这份热计数；权威记录在 SQL 的
    /// <c>GmSecurityViolation</c> 表。热层丢失时回查权威表重建（见 GmCommandGrain）。
    /// </para>
    /// </summary>
    [MemoryPackOrder(2)]
    [Id(2)]
    public Dictionary<string, Horizon.Orleans.Interface.World.GmViolationCounter> ViolationCounters { get; set; } = new();

    /// <summary>
    /// 通行证 GM 能力缓存（PassportId → 聚合快照）。
    /// <para>
    /// GM 标记的权威层是 Basic 库 <c>Basic_Sys_User</c>；这里只做读缓存，降低每条 GM 指令的查库开销。
    /// 授予/撤销/熔断写穿本缓存，登录时强制刷新；条目带 TTL，超时后回库重读。
    /// </para>
    /// </summary>
    [MemoryPackOrder(3)]
    [Id(3)]
    public Dictionary<string, Horizon.Orleans.Interface.World.GmPassportGmCacheEntry> PassportGmCache { get; set; } = new();

    /// <summary>
    /// 角色封禁记录（characterId → 封禁信息）。
    /// <para>
    /// 必须进持久层：进程内字典在 Grain 去激活或 Silo 重启后消失，封禁随之失效。
    /// 进游戏时由 <c>CharacterGrain.EnterGameAsync</c> 读取本表拦截。
    /// </para>
    /// </summary>
    [MemoryPackOrder(4)]
    [Id(4)]
    public Dictionary<long, Horizon.Orleans.Interface.World.GmBanRecord> Bans { get; set; } = new();

    /// <summary>
    /// 系统频道 GM 指令限流热状态（PassportId → 窗口时间戳）。
    /// <para>只做频率护栏，不参与安全违规计数/熔断。</para>
    /// </summary>
    [MemoryPackOrder(5)]
    [Id(5)]
    public Dictionary<string, Horizon.Orleans.Interface.World.GmChatRateLimitState> ChatRateLimits { get; set; } = new();

    /// <summary>
    /// 通行证级脚本授权（PassportId → 授权与预算状态）。
    /// <para>
    /// 与 <see cref="Operators"/>（角色级）并存：同一通行证下所有角色共享这里的权限位。
    /// 裁决时按"角色位 ∪ 通行证位"取并集，因此给通行证授权后换角色、换设备都不必重新授予。
    /// 键是字符串（通行证 ID 是业务主键，不是数字），与 <c>Operators</c> 的 long 键互不冲突。
    /// </para>
    /// </summary>
    [MemoryPackOrder(6)]
    [Id(6)]
    public Dictionary<string, Horizon.Orleans.Interface.World.GmScriptGrantState> Passports { get; set; } = new();
}
