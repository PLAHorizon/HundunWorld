using Horizon.Core.Abstract;
using Horizon.Entities;
using Horizon.Model;
using Horizon.Model.GameModel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.IO;

namespace Horizon.Entities
{

    /// <summary>
    /// 仅限用于数据库设计生成或修改数据库结构使用
    /// 不要在生产环境中使用
    /// </summary>
    public class GameEntityContextDes : DbContext, IDesignTimeDbContextFactory<GameEntityContextDes>
    {
        DbContextOptions ContextOptions { get; }
        private static readonly ILoggerFactory _loggerFactory = LoggerFactory.Create(builder => { builder.AddConsole(); });
        #region 设计
        public GameEntityContextDes()
        {
            // 不在这里调用 Database.Migrate()，因为此时 DbContext 还没有配置数据库连接
            // 迁移应该在 OnConfiguring 之后或通过其他方式执行
        }
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        {
            // 只在设计时配置连接字符串
            if (DesignTimeContextChecker.IsDesignTime())
            {
                var config = new ConfigurationBuilder()
                    .SetBasePath(Directory.GetCurrentDirectory())
                    .AddJsonFile("repository.json")
                    .Build();

                optionsBuilder.UseSqlServer(DesignTimeConnection.Expand(config.GetConnectionString("GameSqlServer")));
            }
            // 运行时通过依赖注入接收配置，不调用base.OnConfiguring
        }
        public GameEntityContextDes CreateDbContext(string[] args)
        {

            var config = new ConfigurationBuilder()
                .SetBasePath(Directory.GetCurrentDirectory())
                .AddJsonFile("repository.json")
                .Build();
            var optionsBuilder = new DbContextOptionsBuilder<GameEntityContextDes>();

            optionsBuilder.UseSqlServer(DesignTimeConnection.Expand(config.GetConnectionString("GameSqlServer"))).UseLoggerFactory(_loggerFactory).UseRootApplicationServiceProvider();
            return FastActivator.Create<GameEntityContextDes>(isnewInstance: true, args: optionsBuilder.Options);
        }
        #endregion
        public GameEntityContextDes(DbContextOptions options) : base(options)
        {
            ContextOptions = options;
            Database.AutoSavepointsEnabled = true;
            Database.AutoTransactionBehavior = AutoTransactionBehavior.WhenNeeded;

            ChangeTracker.AutoDetectChangesEnabled = true;
            ChangeTracker.AcceptAllChanges();

        }

        #region  实体类
        public DbSet<UserEntity> Users { get; set; }
        public DbSet<GameEntity> Games { get; set; }
        public DbSet<ZoneEntity> Zones { get; set; }
        public DbSet<ServerEntity> Servers { get; set; }
        public DbSet<CharacterEntity> Characters { get; set; }
        public DbSet<CharacterAttributeEntity> CharacterAttributes { get; set; }
        public DbSet<ItemEntity> Items { get; set; }
        public DbSet<ItemAttributeEntity> ItemAttributes { get; set; }
        public DbSet<ItemTemplateEntity> ItemTemplates { get; set; }

        // 物品编辑器（设计文档 docs/ITEM_EDITOR_PLUGIN_DESIGN.md §3）。十张从表同样必须在**两个上下文**里都登记：
        // GameEntityContextDes 只服务设计期建表，漏一处会让迁移生成不出表而运行期只在读的时候才炸。
        public DbSet<ItemStatTemplateEntity> ItemStats { get; set; }
        public DbSet<ItemDamageTemplateEntity> ItemDamages { get; set; }
        public DbSet<ItemSpellTemplateEntity> ItemSpells { get; set; }
        public DbSet<ItemSocketTemplateEntity> ItemSockets { get; set; }
        public DbSet<ItemRandomAffixEntity> ItemAffixes { get; set; }
        public DbSet<ItemRandomAffixStatEntity> ItemAffixStats { get; set; }
        public DbSet<ItemSetEntity> ItemSets { get; set; }
        public DbSet<ItemSetBonusEntity> ItemSetBonuses { get; set; }
        public DbSet<ItemSetBonusStatEntity> ItemSetBonusStats { get; set; }
        public DbSet<ItemSourceEntity> ItemSources { get; set; }
        public DbSet<ItemLocalizationEntity> ItemLocalizations { get; set; }
        public DbSet<QuestTemplateEntity> QuestTemplates { get; set; }

        // 五行铸器（F0 金系闭环）：材料族 / 配方 / 幂等操作流水。
        public DbSet<ForgeMaterialFamilyEntity> ForgeMaterialFamilies { get; set; }
        public DbSet<ForgeRecipeEntity> ForgeRecipes { get; set; }
        public DbSet<ForgeOperationEntity> ForgeOperations { get; set; }

        // 怪物编辑器（设计文档 §3）。八张表必须在**两个上下文**里都登记：
        // GameEntityContextDes 只服务设计期建表，漏一处会让迁移生成不出表而运行期只在读的时候才炸。
        public DbSet<MonsterTemplateEntity> MonsterTemplates { get; set; }
        public DbSet<MonsterBehaviorEntity> MonsterBehaviors { get; set; }
        public DbSet<MonsterSkillMountEntity> MonsterSkillMounts { get; set; }
        public DbSet<MonsterPatrolRouteEntity> MonsterPatrolRoutes { get; set; }
        public DbSet<MonsterPatrolPointEntity> MonsterPatrolPoints { get; set; }
        public DbSet<MonsterSpawnPointEntity> MonsterSpawnPoints { get; set; }
        public DbSet<MonsterLootBindingEntity> MonsterLootBindings { get; set; }
        public DbSet<MonsterDropEntryEntity> MonsterDropEntries { get; set; }

        // 宠物编辑器（设计文档 docs/PET_EDITOR_PLUGIN_DESIGN.md §4）。十一张表同样必须在**两个上下文**里都登记：
        // GameEntityContextDes 只服务设计期建表，漏一处会让迁移生成不出表而运行期只在读的时候才炸。
        public DbSet<PetTemplateEntity> PetTemplates { get; set; }
        public DbSet<PetStatBandEntity> PetStatBands { get; set; }
        public DbSet<PetSkillRuleEntity> PetSkillRules { get; set; }
        public DbSet<PetSkillPoolEntity> PetSkillPools { get; set; }
        public DbSet<PetBehaviorEntity> PetBehaviors { get; set; }
        public DbSet<PetEquipRuleEntity> PetEquipRules { get; set; }
        public DbSet<PetAssistRuleEntity> PetAssistRules { get; set; }
        public DbSet<PetMergeRuleEntity> PetMergeRules { get; set; }
        public DbSet<PetMutationRuleEntity> PetMutationRules { get; set; }
        public DbSet<PetInstanceEntity> PetInstances { get; set; }
        public DbSet<PetInstanceEventEntity> PetInstanceEvents { get; set; }

        public DbSet<MountTemplateEntity> MountTemplates { get; set; }
        public DbSet<MountRosterEntity> MountRosters { get; set; }

        // NPC 编辑器（设计文档 §3）。十二张表同样必须在**两个上下文**里都登记，理由与上面八张一致。
        public DbSet<NpcTemplateEntity> NpcTemplates { get; set; }
        public DbSet<NpcSpawnPointEntity> NpcSpawnPoints { get; set; }
        public DbSet<NpcVendorEntryEntity> NpcVendorEntries { get; set; }
        public DbSet<NpcTrainerEntryEntity> NpcTrainerEntries { get; set; }
        public DbSet<NpcCraftRecipeEntity> NpcCraftRecipes { get; set; }
        public DbSet<NpcRecipeTaughtEntity> NpcRecipeTaught { get; set; }
        public DbSet<NpcGossipOptionEntity> NpcGossipOptions { get; set; }
        public DbSet<NpcQuestLinkEntity> NpcQuestLinks { get; set; }
        public DbSet<NpcWaypointPathEntity> NpcWaypointPaths { get; set; }
        public DbSet<NpcWaypointNodeEntity> NpcWaypointNodes { get; set; }
        public DbSet<NpcScheduleSlotEntity> NpcScheduleSlots { get; set; }
        public DbSet<ItemGemEntity> ItemGems { get; set; }
        public DbSet<MaterialEntity> Materials { get; set; }
        public DbSet<MaterialSynthesisLogEntity> MaterialSynthesisLogs { get; set; }
        public DbSet<CurrencyEntity> Currencies { get; set; }
        public DbSet<EconomyLedgerEntity> EconomyLedgers { get; set; }
        public DbSet<EconomySnapshotEntity> EconomySnapshots { get; set; }
        public DbSet<SkillTemplateEntity> SkillTemplates { get; set; }
        public DbSet<CharacterSkillEntity> CharacterSkills { get; set; }
        public DbSet<SkillAdvancePathEntity> SkillAdvancePaths { get; set; }
        public DbSet<SkillCustomCreateEntity> SkillCustomCreates { get; set; }
        public DbSet<SkillBookEntity> SkillBooks { get; set; }
        public DbSet<TitleEntity> Titles { get; set; }
        public DbSet<ChatMessageEntity> ChatMessages { get; set; }
        public DbSet<ChatPrivateMessageEntity> ChatPrivateMessages { get; set; }
        public DbSet<ChatChannelSettingEntity> ChatChannelSettings { get; set; }
        public DbSet<ChatBlacklistEntity> ChatBlacklists { get; set; }
        public DbSet<ChatReportEntity> ChatReports { get; set; }
        public DbSet<GuildEntity> Guilds { get; set; }
        public DbSet<ActivityEntity> Activities { get; set; }
        public DbSet<SetItemEntity> SetItems { get; set; }
        public DbSet<BagEntity> Bags { get; set; }
        public DbSet<TradeLogEntity> TradeLogs
        {
            get; set;
        }

        // Arena System
        public DbSet<Horizon.Model.Arena.ArenaSeason> ArenaSeasons { get; set; }
        public DbSet<Horizon.Model.Arena.ArenaPlayerRecord> ArenaPlayerRecords { get; set; }
        public DbSet<Horizon.Model.Arena.ArenaMatchRecord> ArenaMatchRecords { get; set; }

        // Cross Server System
        public DbSet<Horizon.Model.CrossServer.CrossServerMatch> CrossServerMatches { get; set; }
        public DbSet<Horizon.Model.CrossServer.CrossServerPlayer> CrossServerPlayers { get; set; }
        // GM 脚本化世界生成授权（设计时间上下文，供 migrations script 生成建表语句）
        public DbSet<Horizon.Model.GameModel.GmScriptGrantEntity> GmScriptGrants { get; set; }
        // GM 指令执行审计 / 安全策略违规（永久落库）
        public DbSet<Horizon.Model.GameModel.GmCommandAuditEntity> GmCommandAudits { get; set; }
        public DbSet<Horizon.Model.GameModel.GmSecurityViolationEntity> GmSecurityViolations { get; set; }
        public DbSet<Horizon.Model.GameModel.GmWorldSpawnPointEntity> GmWorldSpawnPoints { get; set; }

        // World Sync
        public DbSet<ChunkStateEntity> ChunkStates { get; set; }
        public DbSet<DiffLogEntity> DiffLogs { get; set; }

        #endregion



        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            GameEntityIndexConfiguration.ConfigureIndexes(modelBuilder);
            modelBuilder.ApplyConfiguration(new MountRosterEntityConfiguration());
        }


    }


    public class GameEntityContext : DbContext
    {
        DbContextOptions ContextOptions { get; }
        private static readonly ILoggerFactory _loggerFactory
    = LoggerFactory.Create(builder => { builder.AddConsole(); });
        #region 设计
        public GameEntityContext()
        {
            //Database.Migrate();
        }

        public GameEntityContext CreateDbContext(string[] args)
        {

            var config = new ConfigurationBuilder()
                .SetBasePath(Directory.GetCurrentDirectory())
                .AddJsonFile("repository.json")
                .Build();
            var optionsBuilder = new DbContextOptionsBuilder<GameEntityContext>();

            optionsBuilder.UseSqlServer(DesignTimeConnection.Expand(config.GetConnectionString("GameSqlServer"))).UseLoggerFactory(_loggerFactory).UseRootApplicationServiceProvider();
            return FastActivator.Create<GameEntityContext>(isnewInstance: true, args: optionsBuilder.Options);
        }
        #endregion
        public GameEntityContext(DbContextOptions options) : base(options)
        {
            ContextOptions = options;
            Database.AutoSavepointsEnabled = true;
            Database.AutoTransactionBehavior = AutoTransactionBehavior.WhenNeeded;

            ChangeTracker.AutoDetectChangesEnabled = true;
            ChangeTracker.AcceptAllChanges();

        }

        #region  实体类
        public DbSet<GameEntity> Games { get; set; }
        public DbSet<ZoneEntity> Zones { get; set; }
        public DbSet<ServerEntity> Servers { get; set; }
        public DbSet<UserEntity> Users { get; set; }
        public DbSet<CharacterEntity> Characters { get; set; }
        public DbSet<CharacterAttributeEntity> CharacterAttributes { get; set; }
        public DbSet<ItemEntity> Items { get; set; }
        public DbSet<ItemAttributeEntity> ItemAttributes { get; set; }
        public DbSet<ItemTemplateEntity> ItemTemplates { get; set; }

        // 物品编辑器（设计文档 docs/ITEM_EDITOR_PLUGIN_DESIGN.md §3）。十张从表同样必须在**两个上下文**里都登记：
        // GameEntityContextDes 只服务设计期建表，漏一处会让迁移生成不出表而运行期只在读的时候才炸。
        public DbSet<ItemStatTemplateEntity> ItemStats { get; set; }
        public DbSet<ItemDamageTemplateEntity> ItemDamages { get; set; }
        public DbSet<ItemSpellTemplateEntity> ItemSpells { get; set; }
        public DbSet<ItemSocketTemplateEntity> ItemSockets { get; set; }
        public DbSet<ItemRandomAffixEntity> ItemAffixes { get; set; }
        public DbSet<ItemRandomAffixStatEntity> ItemAffixStats { get; set; }
        public DbSet<ItemSetEntity> ItemSets { get; set; }
        public DbSet<ItemSetBonusEntity> ItemSetBonuses { get; set; }
        public DbSet<ItemSetBonusStatEntity> ItemSetBonusStats { get; set; }
        public DbSet<ItemSourceEntity> ItemSources { get; set; }
        public DbSet<ItemLocalizationEntity> ItemLocalizations { get; set; }
        public DbSet<QuestTemplateEntity> QuestTemplates { get; set; }

        // 五行铸器（F0 金系闭环）：材料族 / 配方 / 幂等操作流水。
        public DbSet<ForgeMaterialFamilyEntity> ForgeMaterialFamilies { get; set; }
        public DbSet<ForgeRecipeEntity> ForgeRecipes { get; set; }
        public DbSet<ForgeOperationEntity> ForgeOperations { get; set; }

        // 怪物编辑器（设计文档 §3）。八张表必须在**两个上下文**里都登记：
        // GameEntityContextDes 只服务设计期建表，漏一处会让迁移生成不出表而运行期只在读的时候才炸。
        public DbSet<MonsterTemplateEntity> MonsterTemplates { get; set; }
        public DbSet<MonsterBehaviorEntity> MonsterBehaviors { get; set; }
        public DbSet<MonsterSkillMountEntity> MonsterSkillMounts { get; set; }
        public DbSet<MonsterPatrolRouteEntity> MonsterPatrolRoutes { get; set; }
        public DbSet<MonsterPatrolPointEntity> MonsterPatrolPoints { get; set; }
        public DbSet<MonsterSpawnPointEntity> MonsterSpawnPoints { get; set; }
        public DbSet<MonsterLootBindingEntity> MonsterLootBindings { get; set; }
        public DbSet<MonsterDropEntryEntity> MonsterDropEntries { get; set; }

        // 宠物编辑器（设计文档 docs/PET_EDITOR_PLUGIN_DESIGN.md §4）。十一张表同样必须在**两个上下文**里都登记：
        // GameEntityContextDes 只服务设计期建表，漏一处会让迁移生成不出表而运行期只在读的时候才炸。
        public DbSet<PetTemplateEntity> PetTemplates { get; set; }
        public DbSet<PetStatBandEntity> PetStatBands { get; set; }
        public DbSet<PetSkillRuleEntity> PetSkillRules { get; set; }
        public DbSet<PetSkillPoolEntity> PetSkillPools { get; set; }
        public DbSet<PetBehaviorEntity> PetBehaviors { get; set; }
        public DbSet<PetEquipRuleEntity> PetEquipRules { get; set; }
        public DbSet<PetAssistRuleEntity> PetAssistRules { get; set; }
        public DbSet<PetMergeRuleEntity> PetMergeRules { get; set; }
        public DbSet<PetMutationRuleEntity> PetMutationRules { get; set; }
        public DbSet<PetInstanceEntity> PetInstances { get; set; }
        public DbSet<PetInstanceEventEntity> PetInstanceEvents { get; set; }

        public DbSet<MountTemplateEntity> MountTemplates { get; set; }
        public DbSet<MountRosterEntity> MountRosters { get; set; }

        // NPC 编辑器（设计文档 §3）。十二张表同样必须在**两个上下文**里都登记，理由与上面八张一致。
        public DbSet<NpcTemplateEntity> NpcTemplates { get; set; }
        public DbSet<NpcSpawnPointEntity> NpcSpawnPoints { get; set; }
        public DbSet<NpcVendorEntryEntity> NpcVendorEntries { get; set; }
        public DbSet<NpcTrainerEntryEntity> NpcTrainerEntries { get; set; }
        public DbSet<NpcCraftRecipeEntity> NpcCraftRecipes { get; set; }
        public DbSet<NpcRecipeTaughtEntity> NpcRecipeTaught { get; set; }
        public DbSet<NpcGossipOptionEntity> NpcGossipOptions { get; set; }
        public DbSet<NpcQuestLinkEntity> NpcQuestLinks { get; set; }
        public DbSet<NpcWaypointPathEntity> NpcWaypointPaths { get; set; }
        public DbSet<NpcWaypointNodeEntity> NpcWaypointNodes { get; set; }
        public DbSet<NpcScheduleSlotEntity> NpcScheduleSlots { get; set; }
        public DbSet<ItemGemEntity> ItemGems { get; set; }
        public DbSet<MaterialEntity> Materials { get; set; }
        public DbSet<MaterialSynthesisLogEntity> MaterialSynthesisLogs { get; set; }
        public DbSet<CurrencyEntity> Currencies { get; set; }
        public DbSet<EconomyLedgerEntity> EconomyLedgers { get; set; }
        public DbSet<EconomySnapshotEntity> EconomySnapshots { get; set; }
        public DbSet<SkillTemplateEntity> SkillTemplates { get; set; }
        public DbSet<CharacterSkillEntity> CharacterSkills { get; set; }
        public DbSet<SkillAdvancePathEntity> SkillAdvancePaths { get; set; }
        public DbSet<SkillCustomCreateEntity> SkillCustomCreates { get; set; }
        public DbSet<SkillBookEntity> SkillBooks { get; set; }
        public DbSet<TitleEntity> Titles { get; set; }
        public DbSet<ChatMessageEntity> ChatMessages { get; set; }
        public DbSet<ChatPrivateMessageEntity> ChatPrivateMessages { get; set; }
        public DbSet<ChatChannelSettingEntity> ChatChannelSettings { get; set; }
        public DbSet<ChatBlacklistEntity> ChatBlacklists { get; set; }
        public DbSet<ChatReportEntity> ChatReports { get; set; }
        public DbSet<GuildEntity> Guilds { get; set; }
        public DbSet<ActivityEntity> Activities { get; set; }
        public DbSet<SetItemEntity> SetItems { get; set; }
        public DbSet<BagEntity> Bags { get; set; }
        public DbSet<TradeLogEntity> TradeLogs
        {
            get; set;
        }

        // Arena System
        public DbSet<Horizon.Model.Arena.ArenaSeason> ArenaSeasons { get; set; }
        public DbSet<Horizon.Model.Arena.ArenaPlayerRecord> ArenaPlayerRecords { get; set; }
        public DbSet<Horizon.Model.Arena.ArenaMatchRecord> ArenaMatchRecords { get; set; }

        // Cross Server System
        public DbSet<Horizon.Model.CrossServer.CrossServerMatch> CrossServerMatches { get; set; }
        public DbSet<Horizon.Model.CrossServer.CrossServerPlayer> CrossServerPlayers { get; set; }
        // GM 脚本化世界生成授权（设计方案 §4.4：SQLServer 权威层）
        public DbSet<Horizon.Model.GameModel.GmScriptGrantEntity> GmScriptGrants { get; set; }
        // GM 指令执行审计 / 安全策略违规（永久落库）
        public DbSet<Horizon.Model.GameModel.GmCommandAuditEntity> GmCommandAudits { get; set; }
        public DbSet<Horizon.Model.GameModel.GmSecurityViolationEntity> GmSecurityViolations { get; set; }
        public DbSet<Horizon.Model.GameModel.GmWorldSpawnPointEntity> GmWorldSpawnPoints { get; set; }

        // World Sync
        public DbSet<ChunkStateEntity> ChunkStates { get; set; }
        public DbSet<DiffLogEntity> DiffLogs { get; set; }
        #endregion



        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            GameEntityIndexConfiguration.ConfigureIndexes(modelBuilder);
            modelBuilder.ApplyConfiguration(new MountRosterEntityConfiguration());
        }


    }

    /// <summary>
    /// 数据库索引配置（共享方法）
    /// </summary>
    internal static class GameEntityIndexConfiguration
    {
        /// <summary>
        /// 配置数据库索引以优化查询性能
        /// </summary>
        public static void ConfigureIndexes(ModelBuilder modelBuilder)
        {
            // Characters表索引
            modelBuilder.Entity<CharacterEntity>(entity =>
            {
                entity.HasIndex(e => e.UserId).HasDatabaseName("IX_Character_UserId");
                entity.HasIndex(e => new { e.UserId, e.GameId }).HasDatabaseName("IX_Character_UserId_GameId");
                entity.HasIndex(e => e.LastLoginTime).HasDatabaseName("IX_Character_LastLoginTime");
                entity.HasIndex(e => e.CharacterName).HasDatabaseName("IX_Character_CharacterName");
            });

            // TradeLogs表索引
            modelBuilder.Entity<TradeLogEntity>(entity =>
            {
                entity.HasIndex(e => e.SellerId).HasDatabaseName("IX_TradeLog_SellerId");
                entity.HasIndex(e => e.BuyerId).HasDatabaseName("IX_TradeLog_BuyerId");
                entity.HasIndex(e => e.TradeTime).HasDatabaseName("IX_TradeLog_TradeTime");
            });

            // Bags表索引
            modelBuilder.Entity<BagEntity>(entity =>
            {
                entity.HasIndex(e => e.CharacterId).HasDatabaseName("IX_Bag_CharacterId");
            });

            // ChatMessages表索引
            modelBuilder.Entity<ChatMessageEntity>(entity =>
            {
                entity.HasIndex(e => e.SendTime).HasDatabaseName("IX_ChatMessage_SendTime");
                entity.HasIndex(e => new { e.Channel, e.SendTime }).HasDatabaseName("IX_ChatMessage_Channel_SendTime");
                entity.HasIndex(e => e.SenderId).HasDatabaseName("IX_ChatMessage_SenderId");
            });

            // Guilds表索引
            modelBuilder.Entity<GuildEntity>(entity =>
            {
                entity.HasIndex(e => e.LeaderId).HasDatabaseName("IX_Guild_LeaderId");
                entity.HasIndex(e => e.GuildName).HasDatabaseName("IX_Guild_GuildName");
            });

            // Users表索引
            modelBuilder.Entity<UserEntity>(entity =>
            {
                entity.HasIndex(e => e.AccountName).IsUnique().HasDatabaseName("IX_User_AccountName");
                entity.HasIndex(e => e.LastLoginTime).HasDatabaseName("IX_User_LastLoginTime");
            });

            // ChunkState（世界 Chunk 快照）：复合主键 (morton_bucket, morton_key)
            modelBuilder.Entity<ChunkStateEntity>(entity =>
            {
                entity.HasKey(e => new { e.MortonBucket, e.MortonKey })
                      .HasName("PK_chunk_state");
                entity.HasIndex(e => e.MortonKey).HasDatabaseName("IX_chunk_state_morton_key");
                // 对齐 DDL: updated_at DEFAULT SYSUTCDATETIME()
                entity.Property(e => e.UpdatedAt)
                      .HasDefaultValueSql("SYSUTCDATETIME()");
            });

            // DiffLog（世界 Diff 追加日志）：复合主键 (morton_bucket, seq)
            modelBuilder.Entity<DiffLogEntity>(entity =>
            {
                entity.HasKey(e => new { e.MortonBucket, e.Seq })
                      .HasName("PK_diff_log");
                entity.HasIndex(e => new { e.MortonKey, e.Seq }).HasDatabaseName("IX_diff_log_morton_key");
                entity.HasIndex(e => e.Seq).HasDatabaseName("IX_diff_log_seq");
                entity.HasIndex(e => e.CreatedAt).HasDatabaseName("IX_diff_log_created_at");
                // 对齐 DDL: created_at DEFAULT SYSUTCDATETIME()
                entity.Property(e => e.CreatedAt)
                      .HasDefaultValueSql("SYSUTCDATETIME()");
            });

            // GM 指令审计（按通行证+时间倒查，供合规核查）
            modelBuilder.Entity<Horizon.Model.GameModel.GmCommandAuditEntity>(entity =>
            {
                entity.HasIndex(e => new { e.PassportId, e.CreateTime }).HasDatabaseName("IX_GmCommandAudit_Passport_Time");
                entity.HasIndex(e => e.CreateTime).HasDatabaseName("IX_GmCommandAudit_Time");
                entity.HasIndex(e => e.OperationId).HasDatabaseName("IX_GmCommandAudit_OperationId");
            });

            // GM 安全违规（熔断判定：按通行证+时间窗口计数）
            modelBuilder.Entity<Horizon.Model.GameModel.GmSecurityViolationEntity>(entity =>
            {
                entity.HasIndex(e => new { e.PassportId, e.CreateTime }).HasDatabaseName("IX_GmViolation_Passport_Time");
                entity.HasIndex(e => e.CreateTime).HasDatabaseName("IX_GmViolation_Time");
            });
            // GM 常驻刷怪点（按分片拉取覆盖层）
            modelBuilder.Entity<Horizon.Model.GameModel.GmWorldSpawnPointEntity>(entity =>
            {
                entity.HasIndex(e => e.ShardId).HasDatabaseName("IX_GmWorldSpawnPoint_ShardId");
                entity.HasIndex(e => e.SpawnPointId).HasDatabaseName("IX_GmWorldSpawnPoint_SpawnPointId");
            });
        }
    }

}
