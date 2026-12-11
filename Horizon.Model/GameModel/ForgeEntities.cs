using Horizon.Core.Abstract;
using Microsoft.EntityFrameworkCore;
using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Horizon.Model.GameModel
{
    /// <summary>
    /// 五行铸器 · 材料族。
    /// <para>
    /// 一族对应一组连续编号的材料模板（<see cref="BaseItemId"/> .. <see cref="BaseItemId"/>+<see cref="TierCount"/>-1）。
    /// 打造时按"族"统计占比，超过 1/2 才归属该族套装；族与等级档绑定，避免低等级材料造出高等级套装。
    /// </para>
    /// </summary>
    [Table("Game_HunduShijie_ForgeMaterialFamily")]
    [Comment("五行铸器材料族表")]
    [EntityStorage("Game")]
    public class ForgeMaterialFamilyEntity : BaseGameModel<int>
    {
        [Key]
        [Column("family_id", TypeName = "int", Order = 1)]
        [Comment("材料族 id（700000+）")]
        public new int Id { get; set; }

        [Required]
        [Column("family_name", TypeName = "nvarchar(50)", Order = 2)]
        [Comment("材料族名")]
        public string FamilyName { get; set; } = string.Empty;

        [Column("element", TypeName = "int", Order = 3)]
        [Comment("五行 0金 1木 2水 3火 4土 5无")]
        public int Element { get; set; }

        [Column("sub_type", TypeName = "int", Order = 4)]
        [Comment("材料类 0兵材 1甲材 2饰材 3药材")]
        public int SubType { get; set; }

        [Column("rare", TypeName = "bit", Order = 5)]
        [Comment("是否稀有材料（不可升阶）")]
        public bool Rare { get; set; }

        [Column("base_item_id", TypeName = "int", Order = 6)]
        [Comment("该族第一档材料模板 id")]
        public int BaseItemId { get; set; }

        [Column("tier_count", TypeName = "int", Order = 7)]
        [Comment("该族档数（1..6）")]
        public int TierCount { get; set; }

        [Column("min_level", TypeName = "int", Order = 8)]
        [Comment("第一档材料等级")]
        public int MinLevel { get; set; }

        [Column("tier_step", TypeName = "int", Order = 9)]
        [Comment("每档等级跨度")]
        public int TierStep { get; set; } = 20;

        [Column("publish_state", TypeName = "tinyint", Order = 10)]
        [Comment("0 草稿 1 已发布 2 停用")]
        public byte PublishState { get; set; }
    }

    /// <summary>
    /// 五行铸器 · 打造配方。
    /// <para>
    /// 配方只约束"材料类 + 数量 + 部位"，不约束具体材料族；具体套装由材料占比决定。
    /// 这样 12 条部位配方就能覆盖全部套装，不需要为每套写一条配方。
    /// </para>
    /// </summary>
    [Table("Game_HunduShijie_ForgeRecipe")]
    [Comment("五行铸器配方表")]
    [EntityStorage("Game")]
    public class ForgeRecipeEntity : BaseGameModel<int>
    {
        [Key]
        [Column("recipe_id", TypeName = "int", Order = 1)]
        [Comment("配方 id")]
        public new int Id { get; set; }

        [Required]
        [Column("recipe_name", TypeName = "nvarchar(50)", Order = 2)]
        [Comment("配方名")]
        public string RecipeName { get; set; } = string.Empty;

        /// <summary>产出部位，取值同 ItemTemplate.inventory_type（1..17）。</summary>
        [Column("slot", TypeName = "int", Order = 3)]
        [Comment("产出部位（inventory_type）")]
        public int Slot { get; set; }

        [Column("material_sub_type", TypeName = "int", Order = 4)]
        [Comment("所需材料类 0兵材 1甲材 2饰材")]
        public int MaterialSubType { get; set; }

        [Column("material_count", TypeName = "int", Order = 5)]
        [Comment("所需材料件数")]
        public int MaterialCount { get; set; }

        [Column("fee_gold", TypeName = "bigint", Order = 6)]
        [Comment("工费（金币）")]
        public long FeeGold { get; set; }

        [Column("min_level", TypeName = "int", Order = 7)]
        [Comment("材料最低等级")]
        public int MinLevel { get; set; } = 1;

        [Column("max_level", TypeName = "int", Order = 8)]
        [Comment("材料最高等级")]
        public int MaxLevel { get; set; } = 300;

        [Column("publish_state", TypeName = "tinyint", Order = 9)]
        [Comment("0 草稿 1 已发布 2 停用")]
        public byte PublishState { get; set; }
    }

    /// <summary>
    /// 五行铸器 · 打造操作流水（幂等账本）。
    /// <para>
    /// 与炼丹同一条纪律：客户端提交 operationId，服务端预占/结算两段式；重放同一 id 返回同一结果，
    /// 不允许"再扣一次材料、再发一件装备"。
    /// </para>
    /// </summary>
    [Table("Game_HunduShijie_ForgeOperation")]
    [Comment("五行铸器操作流水表")]
    [EntityStorage("Game")]
    public class ForgeOperationEntity : BaseGameModel<long>
    {
        [Key]
        [Column("id", TypeName = "bigint", Order = 1)]
        [Comment("自增 id")]
        public new long Id { get; set; }

        [Required]
        [Column("operation_id", TypeName = "nvarchar(64)", Order = 2)]
        [Comment("客户端操作号（唯一）")]
        public string OperationId { get; set; } = string.Empty;

        [Column("character_id", TypeName = "bigint", Order = 3)]
        [Comment("角色 id")]
        public ulong CharacterId { get; set; }

        [Column("recipe_id", TypeName = "int", Order = 4)]
        [Comment("配方 id")]
        public int RecipeId { get; set; }

        [Column("branch", TypeName = "int", Order = 5)]
        [Comment("属性分支 0锋 1御 2灵 3生")]
        public int Branch { get; set; }

        [Column("output_template_id", TypeName = "int", Order = 6)]
        [Comment("产出装备模板 id")]
        public int OutputTemplateId { get; set; }

        [Column("quality", TypeName = "int", Order = 7)]
        [Comment("产出品质 0..5")]
        public int Quality { get; set; }

        [Column("state", TypeName = "int", Order = 8)]
        [Comment("0 已预占 1 已结算 2 已中止")]
        public int State { get; set; }

        [Column("payload_json", TypeName = "nvarchar(max)", Order = 9)]
        [Comment("材料/结果快照（审计与重放）")]
        public string PayloadJson { get; set; } = string.Empty;

        [Column("created_at", TypeName = "datetime", Order = 10)]
        [Comment("创建时间")]
        public DateTime CreatedAt { get; set; }
    }
}
