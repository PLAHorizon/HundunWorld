using Horizon.Core.Abstract;
using Microsoft.EntityFrameworkCore;
using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Horizon.Model.GameModel
{
    /// <summary>
    /// GM 指令执行审计日志（永久落库，不可删）。
    /// <para>
    /// 与 <c>GmScriptAuthorityState.AuditLog</c>（Redis 环形缓冲，上限 500）刻意分离：
    /// 那是运营热查询用的短期留痕，本表是<b>合规级永久归档</b> —— 每一次 GM 指令的
    /// 受理/拒绝/静默吞没都在此留一行，供事后核查。身份主体是<b>通行证</b>，
    /// 因此同时记录 PassportId 与发起角色 CharacterId。
    /// </para>
    /// </summary>
    [Table("Game_HunduShijie_GmCommandAudit"), TableDescription(Name = "Game_HunduShijie_GmCommandAudit", Order = "HundunWorld_GM_001", Description = "GM指令执行审计")]
    [Comment("GM指令执行审计表")]
    [EntityStorage("Game")]
    public class GmCommandAuditEntity : BaseGameModel<long>
    {
        /// <summary>记录ID</summary>
        [Key]
        [Column("id", TypeName = "bigint", Order = 1)]
        [Comment("记录ID")]
        public new long Id { get; set; }

        /// <summary>操作ID（一次指令执行的唯一追踪号）</summary>
        [Column("operation_id", TypeName = "nvarchar(64)", Order = 2)]
        [MaxLength(64)]
        [Comment("操作ID")]
        public string OperationId { get; set; } = string.Empty;

        /// <summary>通行证ID（身份主体）</summary>
        [Column("passport_id", TypeName = "nvarchar(128)", Order = 3)]
        [MaxLength(128)]
        [Comment("通行证ID")]
        public string PassportId { get; set; } = string.Empty;

        /// <summary>发起角色ID（从已验签令牌解出，非 body 自报）</summary>
        [Column("character_id", TypeName = "bigint", Order = 4)]
        [Comment("发起角色ID")]
        public long CharacterId { get; set; }

        /// <summary>指令名（如 BanCharacter / GrantCompensation）</summary>
        [Column("command", TypeName = "nvarchar(64)", Order = 5)]
        [MaxLength(64)]
        [Comment("指令名")]
        public string Command { get; set; } = string.Empty;

        /// <summary>指令参数（JSON，敏感字段由调用方脱敏）</summary>
        [Column("arguments", TypeName = "nvarchar(2000)", Order = 6)]
        [MaxLength(2000)]
        [Comment("指令参数JSON")]
        public string Arguments { get; set; } = string.Empty;

        /// <summary>结果：1=执行成功 2=鉴权拒绝 3=安全策略静默吞没 4=执行失败</summary>
        [Column("result", TypeName = "int", Order = 7)]
        [Comment("结果 1成功 2鉴权拒绝 3安全策略吞没 4执行失败")]
        public int Result { get; set; }

        /// <summary>风险等级：0=无 1=可疑 2=危险（触发安全策略）</summary>
        [Column("risk_level", TypeName = "int", Order = 8)]
        [Comment("风险等级 0无 1可疑 2危险")]
        public int RiskLevel { get; set; }

        /// <summary>说明（拒绝原因/风险原因/结果描述）</summary>
        [Column("detail", TypeName = "nvarchar(1000)", Order = 9)]
        [MaxLength(1000)]
        [Comment("说明")]
        public string Detail { get; set; } = string.Empty;

        /// <summary>客户端IP（网关侧取，可空）</summary>
        [Column("ip_address", TypeName = "nvarchar(64)", Order = 10)]
        [MaxLength(64)]
        [Comment("客户端IP")]
        public string IpAddress { get; set; } = string.Empty;

        /// <summary>执行时刻（UTC）</summary>
        [Column("create_time", TypeName = "datetime2", Order = 11)]
        [Comment("执行时刻UTC")]
        public DateTime CreateTime { get; set; }
    }
}
