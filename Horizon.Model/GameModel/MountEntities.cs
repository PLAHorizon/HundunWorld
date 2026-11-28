using Horizon.Core.Abstract;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Horizon.Model.GameModel
{
    [Table("Game_HunduShijie_MountTemplate")]
    [Comment("坐骑模板表")]
    [EntityStorage("Game")]
    public class MountTemplateEntity : BaseGameModel<int>
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.None)]
        [Column("template_id", TypeName = "int", Order = 1)]
        public new int Id { get; set; }

        [Required]
        [Column("name", TypeName = "nvarchar(64)", Order = 2)]
        public string Name { get; set; } = string.Empty;

        [Column("grade", TypeName = "nvarchar(32)", Order = 3)]
        public string Grade { get; set; } = "地阶";

        [Column("category", TypeName = "nvarchar(32)", Order = 4)]
        public string Category { get; set; } = "坐骑";

        [Column("level", TypeName = "int", Order = 5)]
        public int Level { get; set; } = 1;

        [Column("max_level", TypeName = "int", Order = 6)]
        public int MaxLevel { get; set; } = 10;

        [Column("speed_bonus_bps", TypeName = "int", Order = 7)]
        public int SpeedBonusBps { get; set; }

        [Column("health_bonus_bps", TypeName = "int", Order = 8)]
        public int HealthBonusBps { get; set; }

        [Column("evasion_bonus", TypeName = "int", Order = 9)]
        public int EvasionBonus { get; set; }

        [Column("can_fly", TypeName = "bit", Order = 10)]
        public bool CanFly { get; set; }

        [Column("starter_grant", TypeName = "bit", Order = 11)]
        public bool StarterGrant { get; set; }

        [Column("sort_order", TypeName = "int", Order = 12)]
        public int SortOrder { get; set; }

        [Column("model_key", TypeName = "nvarchar(64)", Order = 13)]
        public string ModelKey { get; set; } = string.Empty;

        [Column("lore", TypeName = "nvarchar(512)", Order = 14)]
        public string Lore { get; set; } = string.Empty;

        [Column("acquisition", TypeName = "nvarchar(256)", Order = 15)]
        public string Acquisition { get; set; } = string.Empty;

        [Column("skill_name", TypeName = "nvarchar(64)", Order = 16)]
        public string SkillName { get; set; } = string.Empty;

        [Column("skill_description", TypeName = "nvarchar(512)", Order = 17)]
        public string SkillDescription { get; set; } = string.Empty;

        [Column("appearances_json", TypeName = "nvarchar(max)", Order = 18)]
        public string AppearancesJson { get; set; } = "[]";

        [Column("enabled", TypeName = "bit", Order = 19)]
        public bool Enabled { get; set; } = true;
    }

    [Table("Game_HunduShijie_MountRoster")]
    [Comment("角色坐骑名册表（单行原子维护乘骑状态）")]
    [EntityStorage("Game")]
    public class MountRosterEntity : BaseGameModel<long>
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.None)]
        [Column("id", TypeName = "bigint", Order = 1)]
        public new long Id { get; set; }

        [Column("owner_character_id", TypeName = "bigint", Order = 2)]
        public long OwnerCharacterId { get; set; }

        [Column("owned_template_ids_csv", TypeName = "nvarchar(max)", Order = 3)]
        public string OwnedTemplateIdsCsv { get; set; } = string.Empty;

        [Column("active_template_id", TypeName = "int", Order = 4)]
        public int ActiveTemplateId { get; set; }

        [Column("selected_appearances_json", TypeName = "nvarchar(max)", Order = 5)]
        public string SelectedAppearancesJson { get; set; } = "{}";

        [Column("revision", TypeName = "int", Order = 6)]
        public int Revision { get; set; } = 1;
    }
}
