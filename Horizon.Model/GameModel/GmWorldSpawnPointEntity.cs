using Horizon.Core.Abstract;
using Microsoft.EntityFrameworkCore;
using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Horizon.Model.GameModel
{
    /// <summary>
    /// GM 常驻刷怪点覆盖层（跨 DS 重启保留）。
    /// <para>
    /// 与脚本化一次性刷怪点（DsWorldSession 内负 serial ID，重启即消失）分开：
    /// 本表是<b>权威层</b>，由 GmWorldOverlayGrain 写入；DS 启动时按其 shardId 拉取，
    /// 经 ConfigureSpawnPoints 注入运行期刷怪点池。spawn_point_id 用独立负号段，
    /// 与一次性脚本点（-1,-2...）不冲突。
    /// </para>
    /// </summary>
    [Table("Game_HunduShijie_GmWorldSpawnPoint"), TableDescription(Name = "Game_HunduShijie_GmWorldSpawnPoint", Order = "HundunWorld_GM_003", Description = "GM常驻刷怪点")]
    [Comment("GM常驻刷怪点覆盖层")]
    [EntityStorage("Game")]
    public class GmWorldSpawnPointEntity : BaseGameModel<long>
    {
        [Key]
        [Column("id", TypeName = "bigint", Order = 1)]
        [Comment("记录ID")]
        public new long Id { get; set; }

        /// <summary>运行期刷怪点 ID（负数，独立段 -(1000000+dbId)）。</summary>
        [Column("spawn_point_id", TypeName = "int", Order = 2)]
        [Comment("运行期刷怪点ID(负)")]
        public int SpawnPointId { get; set; }

        /// <summary>所属分片（IGrainWithIntegerKey 的 key）。</summary>
        [Column("shard_id", TypeName = "bigint", Order = 3)]
        [Comment("所属分片ID")]
        public long ShardId { get; set; }

        /// <summary>类别：1=怪物 2=NPC（对齐 ScriptedKind）。</summary>
        [Column("kind", TypeName = "int", Order = 4)]
        [Comment("类别1怪物2NPC")]
        public int Kind { get; set; }

        /// <summary>怪物/NPC 模板 ID。</summary>
        [Column("template_id", TypeName = "int", Order = 5)]
        [Comment("模板ID")]
        public int TemplateId { get; set; }

        /// <summary>等级覆盖（0=模板基准）。</summary>
        [Column("level", TypeName = "int", Order = 6)]
        [Comment("等级覆盖0为模板基准")]
        public int Level { get; set; }

        /// <summary>同屏最大存活数量（槽位数）。</summary>
        [Column("max_alive", TypeName = "int", Order = 7)]
        [Comment("最大存活数量")]
        public int MaxAlive { get; set; }

        /// <summary>活动半径（米）：游荡/仇恨/脱战半径的基准。</summary>
        [Column("wander_radius_m", TypeName = "float", Order = 8)]
        [Comment("活动半径米")]
        public float WanderRadiusMeters { get; set; }

        /// <summary>坐标（ECS Z-up，米）。</summary>
        [Column("x", TypeName = "float", Order = 9)] public float X { get; set; }
        [Column("y", TypeName = "float", Order = 10)] public float Y { get; set; }
        [Column("z", TypeName = "float", Order = 11)] public float Z { get; set; }

        /// <summary>创建者角色 ID（审计）。</summary>
        [Column("owner_character_id", TypeName = "bigint", Order = 12)]
        [Comment("创建者角色ID")]
        public long OwnerCharacterId { get; set; }

        /// <summary>是否启用。</summary>
        [Column("enabled", TypeName = "bit", Order = 13)]
        [Comment("是否启用")]
        public bool Enabled { get; set; } = true;

        [Column("create_time", TypeName = "datetime2", Order = 14)]
        [Comment("创建时刻UTC")]
        public DateTime CreateTime { get; set; }
    }
}
