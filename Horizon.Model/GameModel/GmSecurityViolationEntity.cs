using Horizon.Core.Abstract;
using Microsoft.EntityFrameworkCore;
using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Horizon.Model.GameModel
{
    /// <summary>
    /// GM 安全策略违规记录（服务端安全风险日志的一部分，永久落库）。
    /// <para>
    /// 每次命中安全策略（含非 GM 身份尝试 GM 指令、危险指令集、越权操作）都记一行。
    /// 熔断判定（连续 3 次 / 5 分钟内 5 次）既读 Redis 热计数也以本表为准：
    /// 热层丢失时可回查本表重建，避免"重启后违规计数清零"被绕过。
    /// </para>
    /// </summary>
    [Table("Game_HunduShijie_GmSecurityViolation"), TableDescription(Name = "Game_HunduShijie_GmSecurityViolation", Order = "HundunWorld_GM_002", Description = "GM安全策略违规记录")]
    [Comment("GM安全策略违规记录表")]
    [EntityStorage("Game")]
    public class GmSecurityViolationEntity : BaseGameModel<long>
    {
        /// <summary>记录ID</summary>
        [Key]
        [Column("id", TypeName = "bigint", Order = 1)]
        [Comment("记录ID")]
        public new long Id { get; set; }

        /// <summary>通行证ID（身份主体）</summary>
        [Column("passport_id", TypeName = "nvarchar(128)", Order = 2)]
        [MaxLength(128)]
        [Comment("通行证ID")]
        public string PassportId { get; set; } = string.Empty;

        /// <summary>发起角色ID</summary>
        [Column("character_id", TypeName = "bigint", Order = 3)]
        [Comment("发起角色ID")]
        public long CharacterId { get; set; }

        /// <summary>违规类型（如 NonGmAttempt / DangerousCommand / OutOfScope）</summary>
        [Column("violation_type", TypeName = "nvarchar(64)", Order = 4)]
        [MaxLength(64)]
        [Comment("违规类型")]
        public string ViolationType { get; set; } = string.Empty;

        /// <summary>尝试的指令名</summary>
        [Column("command", TypeName = "nvarchar(64)", Order = 5)]
        [MaxLength(64)]
        [Comment("尝试的指令名")]
        public string Command { get; set; } = string.Empty;

        /// <summary>关键信息（脱敏后的原始输入/参数摘要，供安全风险日志核查）</summary>
        [Column("key_info", TypeName = "nvarchar(1000)", Order = 6)]
        [MaxLength(1000)]
        [Comment("关键信息")]
        public string KeyInfo { get; set; } = string.Empty;

        /// <summary>是否已触发熔断</summary>
        [Column("triggered_revoke", TypeName = "bit", Order = 7)]
        [Comment("是否触发熔断")]
        public bool TriggeredRevoke { get; set; }

        /// <summary>违规时刻（UTC）</summary>
        [Column("create_time", TypeName = "datetime2", Order = 8)]
        [Comment("违规时刻UTC")]
        public DateTime CreateTime { get; set; }
    }
}
