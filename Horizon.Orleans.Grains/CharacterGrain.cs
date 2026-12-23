using AutoMapper;
using AutoMapper.QueryableExtensions;
using Horizon.Core.Abstract;
using Horizon.Core.Helper;
using Horizon.Entities;
using Horizon.Game.Core.Combat;
using Horizon.Game.Core.Interfaces;
using Horizon.Game.Core.Handlers;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Message;
using Horizon.Game.Message.Combat;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Game.Sim.Items;
using Horizon.Game.Sim.Pets;
using Horizon.Model.GameModel;
using Horizon.Orleans.Interface;
using Horizon.Orleans.Interface.World;
using CharacterState = Horizon.Game.Message.Network.CharacterState;
using Horizon.Share.Dtos.Games;
using MemoryPack;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Orleans;
using Orleans.Runtime;
using Orleans.Storage;
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using TouchSocket.Core;

namespace Horizon.Orleans.Grains
{
    /// <summary>
    /// Character Grain to manage all character-related logic and data.
    /// </summary>
    public class CharacterGrain : Grain<CharacterState>, ICharacterGrain
    {
        private readonly ILogger<CharacterGrain> _logger;
        private readonly IPersistentState<CharacterState> _characterState;
        private readonly ICharacterPresenceStore _presenceStore;
        private readonly ICharacterPositionStore _positionStore;
        private readonly ICharacterFingerprintService _fingerprintService;

        private readonly IDataContext<GameEntityContext, UserEntity, long> _gameUserContext;
        private readonly IDataContext<GameEntityContext, CharacterEntity, long> _gameCharacterContext;
        private readonly IDataContext<GameEntityContext, TitleEntity, long> _gameTitleContext;

        /// <summary>
        /// 属性加点落库通道（表 <c>Game_HunduShijie_CharacterAttribute</c>）。
        /// Redis grain 状态是热缓存，此表是权威持久层。
        /// </summary>
        private readonly IDataContext<GameEntityContext, CharacterAttributeEntity, long> _gameAttributeContext;

        /// <summary>
        /// 宠物反哺取数门（可注入；null = 本装配没有名册通路，面板那几列按 0 与"未查询"处理）。
        /// <para>注意这一份只<b>上报与显示</b>，没有进 <see cref="GetCombatProfileAsync"/> 的权威画像：
        /// 画像与受击裁决共用同一份数字，宠物要吃进结算得先给 CombatProfile 加一个来源，
        /// 那是另一条链（见设计文档 §10.4）。把宠物混进 Attack 而战斗不吃，
        /// 表现就是"面板写着 +1060，打怪一点没变"。</para>
        /// </summary>
        private readonly Horizon.Orleans.Interface.IPetBonusReader? _petBonusReader;

        /// <summary>属性点池：每级发放的自由点数（与客户端展示口径一致，服务端为权威）。</summary>
        private const int AllocationPointsPerLevel = 5;
        private const int AllocationKindCount = 9;

        /// <summary>
        /// 当前加点口径版本（写进 <c>CharacterState.AllocationEpoch</c>）。
        /// <para>
        /// 1 = 2026-11-19 之前的成长体系（出生资质 312 点、每点换算旧口径）；
        /// 2 = v2（资质 40 点 + 五行各 3、命中闪避双向折算、防御曲线按等级）。
        /// 版本不符时激活即重置加点为 0——点池按等级自动补满，玩家在加点面板重新投一遍。
        /// 见 <c>docs/CHARACTER_GROWTH_SYSTEM_PLAN_20261119.md</c> §6。
        /// </para>
        /// </summary>
        private const int CurrentAllocationEpoch = 2;

        private readonly IMapper _mapper;

        private ulong CharacterId { get; set; } = 0;

        /// <summary>
        /// 角色是否在线（内存缓存，不持久化）。<br/>
        /// 权威在线状态由 Redis presence key 管理，见 <see cref="ICharacterPresenceStore"/>。
        /// </summary>
        private bool _isOnline;

        /// <summary>
        /// P1.1：当前所在 ZoneShard 的 Grain Key（0 表示不在任何空间中）。<br/>
        /// 由 <see cref="OnEnterZoneAsync"/> 设置，<see cref="OnLeaveZoneAsync"/> 清除。
        /// </summary>
        private long _currentZoneShardId;



        public CharacterGrain(
            ILogger<CharacterGrain> logger,
            [PersistentState("character", "GameStore")] IPersistentState<CharacterState> characterState,
            ICharacterPresenceStore presenceStore,
            ICharacterPositionStore positionStore,
            ICharacterFingerprintService fingerprintService,

            IDataContext<GameEntityContext, UserEntity, long> gameUserContext,
            IDataContext<GameEntityContext, CharacterEntity, long> gameCharacterContext,
            IDataContext<GameEntityContext, TitleEntity, long> gameTitleContext,
            IDataContext<GameEntityContext, CharacterAttributeEntity, long> gameAttributeContext,
            IMapper mapper,
            IDataContext<GameEntityContext, ItemTemplateEntity, int>? itemTemplateContext = null,
            Horizon.Orleans.Interface.IPetBonusReader? petBonusReader = null)
        {
            _logger = logger;
            _characterState = characterState;
            _presenceStore = presenceStore;
            _positionStore = positionStore;
            _fingerprintService = fingerprintService;

            _mapper = mapper;
            _gameUserContext = gameUserContext;
            _gameCharacterContext = gameCharacterContext;
            _gameTitleContext = gameTitleContext;
            _gameAttributeContext = gameAttributeContext;
            _itemTemplateContext = itemTemplateContext;
            _petBonusReader = petBonusReader;
        }

        public override async Task OnActivateAsync(CancellationToken cancellationToken)
        {
            CharacterId = (ulong)this.GetPrimaryKeyLong();
            _logger.LogInformation("CharacterGrain {CharacterId} 正在激活。", CharacterId);

            // 防御性初始化：CustomGrainStorageSerializer 在 Redis 无数据或反序列化失败时会返回 default(T)，
            // 对于引用类型 CharacterState 即为 null，导致后续访问 .CharacterInfo 抛出 NullReferenceException。
            // 这里确保 State 一定为非 null 实例。
            if (_characterState.State == null)
            {
                _logger.LogWarning("CharacterGrain {CharacterId} 激活时 State 为 null（持久化存储无数据或反序列化失败），初始化为默认实例。", CharacterId);
                _characterState.State = new CharacterState();
            }

            // If the state is new, it means this is the first activation or state was cleared.
            // We try to load from the database as a fallback.
            if (_characterState.State.CharacterInfo == null)
            {
                _logger.LogInformation("未找到 {CharacterId} 的状态，尝试从数据库加载。", CharacterId);
                var characterEntity = await _gameCharacterContext.QueryFirstOrDefaultAsync(c => c.Id == (long)CharacterId);
                if (characterEntity != null)
                {
                    _characterState.State.CharacterInfo = _mapper.Map<CharacterInfo>(characterEntity);
                    _isOnline = false; // 内存缓存默认离线，权威状态由 Redis presence 管理
                    await _characterState.WriteStateAsync();
                    _logger.LogInformation("已从数据库成功加载角色 {CharacterName}。", characterEntity.CharacterName);
                }
                else
                {
                    _logger.LogWarning("激活期间未在数据库中找到角色 {CharacterId}。", CharacterId);
                }
            }
            else
            {
                // 双轨制架构：IsOnline 已从 CharacterState 中移除，不再持久化。
                // grain 激活即新实例，角色必然不在线（必须重新调用 EnterGameAsync 才能上线）。
                // 权威在线状态由 Redis presence key（TTL 90 秒）管理，IsOnlineAsync 查询 Redis。
                if (_isOnline)
                {
                    _logger.LogDebug(
                        "CharacterGrain {CharacterId} 激活时发现内存 _isOnline=true，重置为 false（权威状态由 Redis presence 管理）。",
                        CharacterId);
                    _isOnline = false;
                }

                // 体型档位：CharacterState 是 Redis 热缓存，可能停留在改库前的旧值（如 body_shape 从 0 改成 1）。
                // 每次激活用 SQL 权威层校正这一格，否则运维改库后角色一直显示旧体型，只能清缓存才生效。
                // 只校正这一格而非整份 CharacterInfo：等级/经验等有各自的服务端写入口，不能被库快照回退。
                try
                {
                    var dbCharacter = await _gameCharacterContext.QueryFirstOrDefaultAsync(
                        c => c.Id == (long)CharacterId);
                    if (dbCharacter != null && _characterState.State.CharacterInfo.BodyShape != dbCharacter.BodyShape)
                    {
                        _logger.LogInformation("CharacterGrain {CharacterId} 体型档位从 {Old} 校正为库值 {New}。",
                            CharacterId, _characterState.State.CharacterInfo.BodyShape, dbCharacter.BodyShape);
                        _characterState.State.CharacterInfo.BodyShape = dbCharacter.BodyShape;
                        await _characterState.WriteStateAsync();
                    }
                }
                catch (Exception ex)
                {
                    // 库不可用时按缓存值继续，不阻断角色激活。
                    _logger.LogWarning(ex, "CharacterGrain {CharacterId} 校正体型档位失败，沿用缓存值。", CharacterId);
                }
            }

            // ===== 属性加点：grain 状态为空时从 SQL 权威层回填（Redis 只是热缓存） =====
            // 典型触发场景：Redis 被清空/换环境、或该角色首次启用加点功能。
            await EnsureAllocationLoadedAsync();

            // 技能盘绑定：null 与空表同义（"确知没有绑定"），统一成非 null 避免消费方到处判空。
            _characterState.State.HotbarBindings ??= new List<HotkeyBinding>();

            // ===== 加点口径迁移（v1 → v2）=====
            // 必须在"回填之后、任何派生计算之前"跑：回填拿到的是旧口径的加点，
            // 而 v2 的资质、每点换算全变了，留着旧加点只会得到一堆对不上的数。
            await MigrateAllocationEpochAsync();

            // ===== 从 Redis 永久存储加载角色位置（双轨制架构） =====
            // 服务器重启后 Grain 重新激活时，从 Redis 恢复角色最后位置到内存缓存。
            // Redis 不可用时降级到 GrainState 中的旧值，加载失败不影响 Grain 激活。
            try
            {
                var savedPosition = await _positionStore.GetPositionAsync((long)CharacterId);
                if (savedPosition.HasValue)
                {
                    _characterState.State.LastPositionX = savedPosition.Value.X;
                    _characterState.State.LastPositionY = savedPosition.Value.Y;
                    _characterState.State.LastPositionZ = savedPosition.Value.Z;
                    _characterState.State.LastYaw = savedPosition.Value.Yaw;
                    _characterState.State.LastPositionUpdateUtc = DateTime.UtcNow;
                    _logger.LogInformation(
                        "CharacterGrain {CharacterId} 从 Redis 恢复位置：X={X}, Y={Y}, Z={Z}, Yaw={Yaw}",
                        CharacterId, savedPosition.Value.X, savedPosition.Value.Y,
                        savedPosition.Value.Z, savedPosition.Value.Yaw);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "CharacterGrain {CharacterId} 从 Redis 加载位置失败", CharacterId);
            }

            await base.OnActivateAsync(cancellationToken);
        }

        public async Task<CreateCharacterResponse> CreateCharacterAsync(CreateCharacterRequest request)
        {
            try
            {
                _logger.LogInformation("开始创建角色: {CharacterName}, UserId: {UserId}", 
                    request.CharacterName, request.UserId);

                // 1. 棄用现有角色检查（因为这个 Grain 是为单个角色设计的）
                if (_characterState.State.CharacterInfo != null&&CharacterId!=0)
                {
                    _logger.LogWarning("该 Grain 已经有角色了: {ExistingCharacterName}", 
                        _characterState.State.CharacterInfo.CharacterName);
                    return new CreateCharacterResponse 
                    { 
                        IsSuccess = false, 
                        Message = "该 Grain 已经有角色了。" 
                    };
                }

                // 2. 验证用户状态
                var gameuser = await _gameUserContext.QueryFirstOrDefaultAsync(
                    u => u.Id == (long)request.UserId && !u.IsDeleted && u.IsValid);
                    
                if (gameuser == null)
                {
                    _logger.LogWarning("用户不存在或已被禁用: UserId={UserId}", request.UserId);
                    return new CreateCharacterResponse 
                    { 
                        IsSuccess = false, 
                        Message = "用户不存在或已被禁用。" 
                    };
                }
                
                if (gameuser.Status > 0)
                {
                    _logger.LogWarning("用户账号被封禁: UserId={UserId}, Status={Status}", 
                        request.UserId, gameuser.Status);
                    return new CreateCharacterResponse 
                    { 
                        IsSuccess = false, 
                        Message = "账号被封禁，无法创建角色，请联系游戏管理员。" 
                    };
                }

                // 3. 验证角色数量限制
                var existingCharacterCount = await GetCharacterCountForUser((long)request.UserId, request.GameId);
                if (existingCharacterCount >= 5) // 最大角色数量限制
                {
                    _logger.LogWarning("用户角色数量已达上限: UserId={UserId}, Count={Count}", 
                        request.UserId, existingCharacterCount);
                    return new CreateCharacterResponse 
                    { 
                        IsSuccess = false, 
                        Message = "角色数量已达上限（5个），请删除不需要的角色后再创建。" 
                    };
                }

                // 4. 检查角色名是否已存在
                var cleanedName = await ValidateAndCleanCharacterName(request.CharacterName);
                if (string.IsNullOrEmpty(cleanedName))
                {
                    return new CreateCharacterResponse 
                    { 
                        IsSuccess = false, 
                        Message = "角色名包含非法字符或敏感词汇，请重新输入。" 
                    };
                }

                var nameExists = await _gameCharacterContext.QueryFirstOrDefaultAsync(
                    c => c.CharacterName == cleanedName && c.GameId == request.GameId && !c.IsDeleted);
                    
                if (nameExists != null)
                {
                    _logger.LogWarning("角色名已存在: {CharacterName}", cleanedName);
                    return new CreateCharacterResponse 
                    { 
                        IsSuccess = false, 
                        Message = "角色名已存在，请重新创建角色。" 
                    };
                }

                // 5. 创建角色实体
                var characterEntity = _mapper.Map<CharacterEntity>(request);
                characterEntity.CharacterName = cleanedName;
                characterEntity.Level = 1;
                characterEntity.Experience = 0;
                characterEntity.CreateTime = DateTime.Now;
                characterEntity.ServerId = request.ServerId;
                characterEntity.AreaId = request.ZoneId;
                characterEntity.GameId = request.GameId;
                characterEntity.UserId = (long)request.UserId;
                characterEntity.GameUserId = gameuser.Id;
                
                // 设置默认出生位置（根据职业不同可能不同）
                characterEntity = SetDefaultStartingLocation(characterEntity, request.Profession);

                // 6. 保存到数据库
                characterEntity = await _gameCharacterContext.AddAsync(characterEntity);

                // 7. 更新 Grain 状态
                _characterState.State.CharacterInfo = _mapper.Map<CharacterInfo>(characterEntity);
                _isOnline = false;
                await _characterState.WriteStateAsync();
                
                CharacterId = (ulong)characterEntity.Id;

                _logger.LogInformation("角色创建成功: {CharacterName} (ID: {CharacterId}), UserId: {UserId}", 
                    cleanedName, CharacterId, request.UserId);

                return new CreateCharacterResponse
                {
                    IsSuccess = true,
                    Message = "创建角色成功",
                    Character = _characterState.State.CharacterInfo
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "创建角色时发生异常: {CharacterName}, UserId: {UserId}", 
                    request.CharacterName, request.UserId);
                    
                return new CreateCharacterResponse
                {
                    IsSuccess = false,
                    Message = "创建角色失败，请稍后重试。"
                };
            }
        }

        /// <summary>
        /// 加经验并按曲线升等（服务端唯一的等级写入口）。
        /// <para>
        /// 状态与库两份都要写：技能门槛读的是激活时缓存进 <c>CharacterState.CharacterInfo</c> 的等级，
        /// 只写库会让在线角色的等级停在旧值；只写状态则下次激活时被库里的旧等级覆盖回去。
        /// </para>
        /// <para>
        /// 落库失败不改判"这次经验没给"：等级已在状态里生效，回滚它反而会让发奖方重复发放。
        /// 但这条必须报出来——它是"重启后等级回落"的唯一线索。
        /// </para>
        /// </summary>
        public Task<AddExpResult> AddExpAsync(long amount)
            => AddExpCoreAsync(amount, null);

        public Task<AddExpResult> AddExpWithOperationAsync(long amount, string operationId)
        {
            if (string.IsNullOrWhiteSpace(operationId))
                return Task.FromResult(new AddExpResult { Success = false, Message = "经验操作号无效" });
            return AddExpCoreAsync(amount, operationId);
        }

        private async Task<AddExpResult> AddExpCoreAsync(long amount, string? operationId)
        {
            var state = _characterState.State;
            if (!string.IsNullOrEmpty(operationId))
            {
                state.ExperienceOperations ??= new Dictionary<string, AddExpResult>();
                if (state.ExperienceOperations.TryGetValue(operationId, out var existing))
                    return existing;
            }

            var info = state.CharacterInfo;
            if (info == null)
                return new AddExpResult { Success = false, Message = "角色状态未就绪" };

            if (amount <= 0)
                return new AddExpResult
                {
                    Success = false,
                    Message = "经验增量必须为正",
                    Level = info.Level,
                    Experience = info.Experience,
                };

            int fromLevel = info.Level;
            var applied = ProgressionCurve.ApplyExp(info.Level, info.Experience, amount);

            info.Level = applied.Level;
            info.Experience = applied.Experience;

            AddExpResult? operationResult = null;
            if (!string.IsNullOrEmpty(operationId))
            {
                operationResult = new AddExpResult
                {
                    Success = true,
                    Message = "经验已增加",
                    Level = applied.Level,
                    Experience = applied.Experience,
                    LevelsGained = applied.LevelsGained,
                };
                state.ExperienceOperations![operationId] = operationResult;
            }
            await _characterState.WriteStateAsync();

            bool persisted = true;
            try
            {
                var entity = await _gameCharacterContext.QueryFirstOrDefaultAsync(c => c.Id == (long)CharacterId);
                if (entity != null)
                {
                    entity.Level = applied.Level;
                    entity.Experience = applied.Experience;
                    entity.RealmLevel = ProgressionCurve.RealmForLevel(applied.Level);   // 境界由等级派生，两条轴不会互相矛盾
                    await _gameCharacterContext.UpdateAsync(entity, entity.Id);
                }
                else persisted = false;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "角色 {CharacterId} 经验落库失败（状态已生效，重启后会回落）: {Level}/{Exp}",
                    CharacterId, applied.Level, applied.Experience);
                persisted = false;
            }

            if (applied.LevelsGained > 0)
            {
                _logger.LogInformation("角色 {CharacterId} 升级: {From} → {To}（连升 {Gained} 级）",
                    CharacterId, fromLevel, applied.Level, applied.LevelsGained);

                // 等级成长（每级 +45 血 / +12 内 / +3.5 攻 / +2.2 防）由 AttributeDerivation 按 level 派生，
                // 但画像与血池都有缓存。不在这里失效重算，"升级"就只涨可加点数，
                // 面板攻防/血上限与战斗结算都停在旧等级（本次修复的 bug）。
                try
                {
                    await RefreshCombatProfileAsync();
                }
                catch (Exception ex)
                {
                    // 经验与等级已落库成功：重算失败不能让调用方以为升级失败，下次进场/换装会再算。
                    _logger.LogWarning(ex,
                        "升级后重算战斗画像失败（等级已生效，等待下次刷新）: CharacterId={CharacterId}", CharacterId);
                }
            }

            return operationResult ?? new AddExpResult
            {
                Success = true,
                Message = persisted
                    ? applied.LevelsGained > 0 ? $"升 {applied.LevelsGained} 级" : "经验已增加"
                    : "经验已在本次会话生效，但未能落库",
                Level = applied.Level,
                Experience = applied.Experience,
                LevelsGained = applied.LevelsGained,
            };
        }

        /// <summary>
        /// 扣除当前等级内的经验余量（修为研习的结算口）。不足则一票否决、不改状态；
        /// 等级不变，所以不触发画像重算——经验只影响修为折算，不参与战斗数值。
        /// </summary>
        public async Task<AddExpResult> SpendExperienceAsync(long amount)
        {
            var info = _characterState.State.CharacterInfo;
            if (info == null)
                return new AddExpResult { Success = false, Message = "角色状态未就绪" };

            if (amount <= 0)
                return new AddExpResult
                {
                    Success = false,
                    Message = "修为消耗必须为正",
                    Level = info.Level,
                    Experience = info.Experience,
                };

            if (info.Experience < amount)
                return new AddExpResult
                {
                    Success = false,
                    Message = "修为不足",
                    Level = info.Level,
                    Experience = info.Experience,
                };

            info.Experience -= amount;
            await _characterState.WriteStateAsync();

            bool persisted = true;
            try
            {
                var entity = await _gameCharacterContext.QueryFirstOrDefaultAsync(c => c.Id == (long)CharacterId);
                if (entity != null)
                {
                    entity.Experience = info.Experience;
                    await _gameCharacterContext.UpdateAsync(entity, entity.Id);
                }
                else persisted = false;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "角色 {CharacterId} 修为扣除落库失败（状态已生效，重启后会回落）: {Exp}",
                    CharacterId, info.Experience);
                persisted = false;
            }

            return new AddExpResult
            {
                Success = true,
                Message = persisted ? "修为已扣除" : "修为已在本次会话生效，但未能落库",
                Level = info.Level,
                Experience = info.Experience,
            };
        }

        public Task<CharacterInfo> GetCharacterInfoAsync(GameQueryDto gameQueryDto)
        {
            // The grain key is the characterId (as a Guid). This parameter seems redundant but we'll comply.
            if (_characterState.State.CharacterInfo == null)
            {
                // 调用方（SkillGrain 的门槛判定）传的是 null dto，所以这里连日志都不能碰它——
                // 真实触发路径：查一个没有存档的角色键，NRE 会从施放/研读判定里冒出来。
                var requestedId = gameQueryDto is null
                    ? this.GetPrimaryKey().ToString()
                    : gameQueryDto.CharacterId.ToString();
                _logger.LogWarning("请求角色 {CharacterId} 信息，但状态为空。", requestedId);
                return Task.FromResult<CharacterInfo>(null);
            }

            // 加点写的是 CharacterState.Allocation，而技能亲和门槛读的是 CharacterInfo.Allocation——
            // 两份不分岔的唯一办法是在这个读取口上同步（真集群实测：分配返回"加点成功"，
            // 门槛那边仍读 0，五行亲和的门就永远开不了）。
            _characterState.State.CharacterInfo.Allocation =
                _characterState.State.Allocation ??= new Horizon.Game.Message.Network.AttributeAllocationData();

            return Task.FromResult(_characterState.State.CharacterInfo);
        }

        public Task<EnterGameResponse> EnterGameAsync(EnterGameRequest request)
            => EnterGameAsync(request, 0);

        /// <inheritdoc />
        public async Task<EnterGameResponse> EnterGameAsync(EnterGameRequest request, long expectedUserId)
        {
            try
            {
                _logger.LogInformation("角色进入游戏: CharacterId={CharacterId}", request.CharacterId);

                // 0. 权威校验：删除只写角色表的 is_deleted，本 Grain 的持久状态、Redis 缓存与
                //    OnActivate 的数据库回退读（第 120 行）都不带这个判据，于是缺这道门时
                //    已删角色在删除之后仍能被登录（实测 delete_time 之后又写进了 last_login_time）。
                var persisted = await _gameCharacterContext.QueryFirstOrDefaultAsync(c => c.Id == (long)CharacterId);
                if (persisted == null || persisted.IsDeleted)
                {
                    _logger.LogWarning("拒绝已删除角色进入游戏: CharacterId={CharacterId}, 行存在={Exists}, IsDeleted={IsDeleted}",
                        CharacterId, persisted != null, persisted?.IsDeleted ?? true);
                    return new EnterGameResponse
                    {
                        Success = false,
                        Message = "角色不存在或已被删除。"
                    };
                }

                // 0.1 归属校验：expectedUserId 由网关从已验签 AuthToken 的 PassportId 反查得到。
                //     为 0 表示旧链路未提供权威用户，保持兼容；>0 时角色必须属于该用户。
                if (expectedUserId > 0 && persisted.UserId != expectedUserId)
                {
                    _logger.LogWarning(
                        "拒绝角色进入游戏：归属不匹配。CharacterId={CharacterId}, OwnerUserId={Owner}, ExpectedUserId={Expected}",
                        CharacterId, persisted.UserId, expectedUserId);
                    return new EnterGameResponse
                    {
                        Success = false,
                        Message = "角色不属于当前登录账号。"
                    };
                }

                // 0.2 封禁拦截：封禁记录持久化在 GmCommandGrain，重启后仍然生效。
                var ban = await GrainFactory.GetGrain<IGmCommandGrain>(0L).GetActiveBanAsync((long)CharacterId);
                if (ban != null)
                {
                    _logger.LogWarning(
                        "拒绝已封禁角色进入游戏。CharacterId={CharacterId}, Reason={Reason}, Expiry={Expiry}",
                        CharacterId, ban.Reason, ban.Expiry);
                    return new EnterGameResponse
                    {
                        Success = false,
                        Message = $"该角色已被封禁：{ban.Reason}"
                    };
                }

                // 1. 检查角色数据是否加载
                if (_characterState.State.CharacterInfo == null)
                {
                    _logger.LogWarning("角色数据未加载: CharacterId={CharacterId}", request.CharacterId);
                    return new EnterGameResponse
                    {
                        Success = false,
                        Message = "角色数据未加载。"
                    };
                }

                // 1.5 服务端生命池兜底 + 落库（§14.7 G15 / G24）：
                //     角色表的 max_health 此前没有任何写入方，于是状态里的上限是 0 ——
                //     死亡判定/复活/克制全在读一个不存在的池子，而客户端血条是满的（它自己按基值聚合）。
                //     只补状态是不够的：上限留在 Redis 热缓存里，清缓存或换环境就回到 0，
                //     而同一段代码的 1154 行读的就是这一列——写它的人才该是算它的人。
                if (await RefreshServerHealthPoolAsync())
                {
                    await _characterState.WriteStateAsync();
                    await PersistServerHealthToDatabaseAsync();
                }

                // 2. 检查角色是否已经在线（查询 Redis 权威源）
                //    注意：检测到残留在线状态时仅记录日志，不执行 ZoneShard 实体清理。
                //    EnterWorldAsync（ZoneShardGrain）已有幂等性检查：若实体已存在会先 UnregisterEntityAsync
                //    再重新注册，无需在 CharacterGrain 业务层提前清理。提前清理会在 EnterGameAsync（阶段1）
                //    与 EnterWorldAsync（阶段2，HandshakePacket 触发）之间产生实体空窗期，
                //    导致其他玩家在时间窗口内看不到该角色，且可能触发 PlayerDespawnScheduler 的
                //    实体丢失误检测（用默认出生点重新注册，AOI 不匹配 → 角色永久不可见）。
                var isOnlineInRedis = await _presenceStore.IsOnlineAsync((long)CharacterId);
                if (isOnlineInRedis || _isOnline)
                {
                    _logger.LogInformation("角色已经在线: {CharacterName} (Redis={Redis}, Mem={Mem})",
                        _characterState.State.CharacterInfo.CharacterName, isOnlineInRedis, _isOnline);
                    // 允许重复进入，但记录日志
                }

                // 3. 更新角色内存状态（IsOnline 不持久化，只保留在内存中）
                _isOnline = true;
                _characterState.State.CharacterInfo.LastLoginTime = DateTime.Now;

                // 4. 优先设置 Redis presence key（权威在线状态，TTL 90 秒）
                //    放在 WriteStateAsync 之前：即使后续业务数据持久化失败，Redis 在线状态已设置，
                //    避免角色"进入游戏但 IsOnlineAsync 返回 false"的不一致状态。
                //    gatewayId/connectionId 此处传空字符串，由 Gateway 侧在连接建立时更新真实值。
                //    如果 Redis 不可用，SetOnlineAsync 内部降级返回 false，不影响进入游戏流程。
                var presenceSet = await _presenceStore.SetOnlineAsync((long)CharacterId, string.Empty, string.Empty);
                if (!presenceSet)
                {
                    _logger.LogWarning(
                        "角色 {CharacterId} Redis presence 设置失败（Redis 可能不可用），仅使用内存状态。",
                        CharacterId);
                }

                // 4.5 同步更新 GameServerGrain 持久化在线角色列表（修复严重 BUG 的核心修复点）。
                //     原代码 GameServerState.OnlinePlayers 虽被 [PersistentState] 自动持久化，
                //     但业务层从未调用 PlayerOnlineAsync 维护此列表，导致角色离线后持久化在线信息
                //     一直未更新、角色永久残留服务端。此处显式调用以建立持久化在线列表的写入路径。
                //     默认服务器 ID = 1；调用失败不应阻断进入游戏主流程，仅记录告警。
                try
                {
                    var gameServerGrain = GrainFactory.GetGrain<IGameServerGrain>(1L);
                    await gameServerGrain.PlayerOnlineAsync((long)CharacterId);
                }
                catch (Exception gameServerEx)
                {
                    _logger.LogWarning(gameServerEx,
                        "更新 GameServerGrain 在线列表失败（不影响进入游戏流程）: CharacterId={CharacterId}",
                        CharacterId);
                }

                // 5. 在数据库中更新最后登录时间
                await UpdateCharacterLastLoginTime(_characterState.State.CharacterInfo.CharacterId);

                // 6. 保存 grain 状态（仅持久化 CharacterInfo 等业务数据，IsOnline 不再持久化）
                await _characterState.WriteStateAsync();

                _logger.LogInformation("角色成功进入游戏: {CharacterName} (ID: {CharacterId})",
                    _characterState.State.CharacterInfo.CharacterName,
                    _characterState.State.CharacterInfo.CharacterId);

                // 7. 返回成功响应。必须设置 CharacterId 顶层字段，网关依赖此字段
                //    注册 characterId → connection 映射，断线 Despawn 正确反查角色 ID。
                //    [修复] 返回前调用 EnrichCharacterInfo 从 Redis 持久化存储读取离线位置，
                //    填充到 CharacterInfo.Position，确保客户端使用服务端持久化的位置初始化角色，
                //    而非数据库中可能过期的 Position 字段或默认 (0,0,0)。
                //    客户端 EnterGameHandler 会用此 Position 创建本地 ECS 实体并发送握手包，
                //    服务端 ZoneShardGrain.EnterWorldAsync 也会优先从 CharacterGrain.GetLastPositionAsync()
                //    读取同一权威源，保证两端初始位置一致。
                await EnrichCharacterInfo(_characterState.State.CharacterInfo);
                // 加点随 CharacterInfo 一并下发：客户端无需再发查询即可重建第三层属性来源。
                await EnsureAllocationLoadedAsync();
                _characterState.State.CharacterInfo.Allocation = CurrentAllocation();
                return new EnterGameResponse
                {
                    Success = true,
                    Message = $"角色{_characterState.State.CharacterInfo.CharacterName}进入游戏",
                    CharacterId = _characterState.State.CharacterInfo.CharacterId,
                    CharacterInfo = _characterState.State.CharacterInfo
                    // 这里还可以加载其他数据，如背包、技能、任务等
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "角色进入游戏时发生异常: CharacterId={CharacterId}",
                    request.CharacterId);

                return new EnterGameResponse
                {
                    Success = false,
                    Message = "进入游戏失败，请稍后重试。"
                };
            }
        }

        public async Task<bool> GoOfflineAsync()
        {
            // 关键修复（严重 BUG 根因）：原实现在 CharacterInfo == null 时直接 return false，
            // 导致 Redis presence key / fingerprint key 不被清理、DeactivateOnIdle 不被调用，
            // 角色离线后仍以"在线"状态残留服务端长达 presence TTL（90 秒）甚至更久。
            //
            // 正确行为：无论 CharacterInfo 是否加载，都必须清理 Redis 权威在线状态，
            // 并标记 grain 停用。CharacterInfo == null 时仅跳过业务数据持久化。
            _isOnline = false;

            var hasCharacterInfo = _characterState.State?.CharacterInfo != null;
            var characterName = _characterState.State?.CharacterInfo?.CharacterName ?? "<未加载>";

            // 1) 清理 Redis presence key（权威在线状态，最高优先级）
            //    即使 Redis 不可用，SetOfflineAsync 内部降级返回 false，不影响后续清理步骤。
            try
            {
                var presenceCleared = await _presenceStore.SetOfflineAsync((long)CharacterId);
                if (!presenceCleared)
                {
                    _logger.LogWarning(
                        "角色 {CharacterId} Redis presence 清理失败（Redis 可能不可用），依赖 Monitor 兜底。",
                        CharacterId);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "角色 {CharacterId} Redis presence 清理异常，依赖 Monitor 兜底。",
                    CharacterId);
            }

            // 1.5) 立即更新 GameServerGrain 持久化在线列表（修复严重 BUG 的核心修复点）。
            //      原代码 GameServerState.OnlinePlayers 由 [PersistentState] 自动持久化，
            //      但业务层从未调用 PlayerOfflineAsync，导致角色离线后持久化在线信息从未被更新、
            //      角色永久残留服务端。此处显式调用，确保"角色离线后立即更新持久信息"。
            //      调用失败不应阻断后续清理（fingerprint、WriteState），仅记录告警，
            //      兜底由 PlayerDespawnScheduler.DespawnImmediatelyAsync 与 CharacterPresenceMonitor 完成。
            try
            {
                var gameServerGrain = GrainFactory.GetGrain<IGameServerGrain>(1L);
                await gameServerGrain.PlayerOfflineAsync((long)CharacterId);
            }
            catch (Exception gameServerEx)
            {
                _logger.LogWarning(gameServerEx,
                    "更新 GameServerGrain 在线列表失败（不影响后续离线清理流程）: CharacterId={CharacterId}",
                    CharacterId);
            }

            // 2) 清理 Redis fingerprint key（character:fingerprint:{id}，TTL 5min）。
            //    fingerprint 是网关侧防止同一角色重复登录的锁，离线时必须立即清理，
            //    否则角色离线后 Redis 中仍残留 fingerprint key 长达 5 分钟，
            //    外部观察"角色在线信息未及时更新"，且会导致角色重新上线时被指纹拦截（误判已在线）。
            try
            {
                await _fingerprintService.ReleaseAsync((long)CharacterId);
            }
            catch (Exception fpEx)
            {
                _logger.LogWarning(fpEx,
                    "角色 {CharacterId} Redis fingerprint 清理失败（依赖 TTL 5min 兜底过期）",
                    CharacterId);
            }

            // 3) 持久化 CharacterInfo 等业务数据（不含 IsOnline，IsOnline 已从 CharacterState 移除）。
            //    仅在 CharacterInfo 已加载时执行，避免持久化空状态覆盖已有数据。
            if (hasCharacterInfo)
            {
                try
                {
                    await _characterState.WriteStateAsync();
                }
                catch (Exception stateEx)
                {
                    _logger.LogWarning(stateEx,
                        "角色 {CharacterId} 持久化业务数据失败（不影响在线状态清理）",
                        CharacterId);
                }
            }
            else
            {
                _logger.LogWarning(
                    "角色 {CharacterId} GoOfflineAsync 时 CharacterInfo 为 null，跳过业务数据持久化（仍已清理 Redis 在线状态）",
                    CharacterId);
            }

            _logger.LogInformation("角色 '{CharacterName}'（{CharacterId}）已下线。", characterName, CharacterId);

            // 4) 标记 grain 停用以释放资源（必须执行，否则 grain 保持激活态）
            DeactivateOnIdle();

            return true;
        }

        public async Task<bool> IsOnlineAsync()
        {
            // 双轨制架构：查询 Redis presence 作为权威源。
            // Redis 不可用时返回 false（降级），调用方应结合 ConnectionManager 内存状态兜底判断。
            return await _presenceStore.IsOnlineAsync((long)CharacterId);
        }

        public async Task<List<CharacterInfo>> GetAllCharactersAsync(GameQueryDto gameQueryDto)
        {
            try
            {
                _logger.LogInformation("获取用户角色列表: UserId={UserId}, GameId={GameId}", 
                    gameQueryDto.GameUserId, gameQueryDto.GameId);

                // 查询用户的所有角色
                var charactersQuery = await _gameCharacterContext.QueryAsync(
                    m => m.UserId == gameQueryDto.GameUserId && 
                         m.GameId == gameQueryDto.GameId && 
                         m.IsValid && 
                         !m.IsDeleted);
                
                // 排序
                var characters = charactersQuery
                    .OrderByDescending(c => c.LastLoginTime)
                    .ThenByDescending(c => c.CreateTime)
                    .ToList();

                // 转换为 CharacterInfo 列表
                var characterInfos = _mapper.Map<List<CharacterInfo>>(characters);

                // 为每个角色填充额外信息（如需要）
                foreach (var characterInfo in characterInfos)
                {
                    // 这里可以添加额外的角色信息填充，比如装备、技能等
                    await EnrichCharacterInfo(characterInfo);
                }

                _logger.LogInformation("成功获取到 {Count} 个角色", characterInfos.Count);
                return characterInfos;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "获取角色列表时发生异常: UserId={UserId}, GameId={GameId}", 
                    gameQueryDto.GameUserId, gameQueryDto.GameId);
                return new List<CharacterInfo>();
            }
        }

        public async Task<DeathMessage> HandleDeathAsync(DeathMessage request)
        {
            if (_characterState.State.CharacterInfo == null)
            {
                _logger.LogWarning("尝试处理未加载角色的死亡: {CharacterId}", CharacterId);
                return request;
            }

            _logger.LogInformation("角色 {CharacterName} 死亡", _characterState.State.CharacterInfo.CharacterName);

            // 更新角色状态
            _characterState.State.CharacterInfo.IsAlive = false;
            _characterState.State.CharacterInfo.CurrentHealth = 0;
            _characterState.State.CharacterInfo.DeathCount++;
            _characterState.State.CharacterInfo.LastDeathTime = DateTime.Now;

            // 保存状态
            await _characterState.WriteStateAsync();

            _logger.LogInformation("角色 {CharacterName} 已标记为死亡", _characterState.State.CharacterInfo.CharacterName);

            return request;
        }

        public async Task<ResurrectMessage> ResurrectAsync(ResurrectMessage request)
        {
            if (_characterState.State.CharacterInfo == null)
            {
                _logger.LogWarning("尝试复活未加载的角色: {CharacterId}", CharacterId);
                return request;
            }

            _logger.LogInformation("角色 {CharacterName} 复活", _characterState.State.CharacterInfo.CharacterName);

            // 根据复活类型恢复血量
            float restoreRatio = request.ResurrectType == 1 ? 1.0f : 0.5f; // 1=完全复活，其他=半血复活
            _characterState.State.CharacterInfo.CurrentHealth = 
                (float)(_characterState.State.CharacterInfo.MaxHealth * restoreRatio);

            _characterState.State.CharacterInfo.IsAlive = true;
            _characterState.State.CharacterInfo.ResurrectionCount++;

            // 更新位置
            if (request.ResurrectPosition != null)
            {
                _characterState.State.CharacterInfo.Position = request.ResurrectPosition;
            }

            // 保存状态
            await _characterState.WriteStateAsync();
            // 复活改了血池的两端（上限可能刚被补出来、当前血按复活类型回填），一并写回角色表：
            // 否则"复活后离线再换环境"会拿回一个 0 上限的行。
            await PersistServerHealthToDatabaseAsync();

            // 创建响应
            var response = new ResurrectMessage
            {
                ResurrectedId = request.ResurrectedId,
                ResurrectPosition = _characterState.State.CharacterInfo.Position,
                ResurrectType = request.ResurrectType,
                RemainingHealth = _characterState.State.CharacterInfo.CurrentHealth,
                MaxHealth = _characterState.State.CharacterInfo.MaxHealth
            };

            _logger.LogInformation("角色 {CharacterName} 已复活，血量恢复至: {CurrentHealth}", _characterState.State.CharacterInfo.CharacterName, _characterState.State.CharacterInfo.CurrentHealth);

            return response;
        }

        #region 私有辅助方法

        /// <summary>
        /// 获取用户在指定游戏中的角色数量
        /// </summary>
        private async Task<int> GetCharacterCountForUser(long userId, int gameId)
        {
            try
            {
                var count = await _gameCharacterContext.CountAsync(
                    c => c.UserId == userId && c.GameId == gameId && c.IsValid && !c.IsDeleted);
                return count;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "获取用户角色数量时发生异常: UserId={UserId}, GameId={GameId}", 
                    userId, gameId);
                return 0;
            }
        }

        /// <summary>
        /// 验证并清理角色名
        /// </summary>
        private async Task<string> ValidateAndCleanCharacterName(string characterName)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(characterName))
                    return null;

                // 清理空格
                var cleaned = characterName.Trim();
                
                // 验证长度
                if (cleaned.Length < 2 || cleaned.Length > 12)
                    return null;

                // 过滤敏感词
                cleaned = cleaned.FilterSensitiveWords(sensitiveWords: null);
                
                // 验证是否为空（可能全部是敏感词）
                if (string.IsNullOrWhiteSpace(cleaned))
                    return null;

                return cleaned;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "验证角色名时发生异常: {CharacterName}", characterName);
                return null;
            }
        }

        /// <summary>
        /// 设置默认出生位置
        /// </summary>
        private CharacterEntity SetDefaultStartingLocation(CharacterEntity character, Profession profession)
        {
            // 根据不同职业设置不同的出生位置
            switch (profession)
            {
                case Profession.Shaolin:
                    character.MapId = 1001; // 少林寺
                    character.PositionX = 100.0f;
                    character.PositionY = 50.0f;
                    character.PositionZ = 200.0f;
                    break;
                case Profession.Wudang:
                    character.MapId = 1002; // 武当山
                    character.PositionX = 150.0f;
                    character.PositionY = 80.0f;
                    character.PositionZ = 250.0f;
                    break;
                case Profession.Emei:
                    character.MapId = 1003; // 峨眉山
                    character.PositionX = 120.0f;
                    character.PositionY = 60.0f;
                    character.PositionZ = 220.0f;
                    break;
                default:
                    // 默认新手村
                    character.MapId = 1000;
                    character.PositionX = 0.0f;
                    character.PositionY = 0.0f;
                    character.PositionZ = 0.0f;
                    break;
            }

            return character;
        }

        /// <summary>
        /// 丰富角色信息（添加额外的运时数据）。
        /// 当前实现：把角色离线位置填充到 <see cref="CharacterInfo.Position"/>，
        /// 供客户端在登录/选择角色时用该坐标初始化角色与握手包。
        /// </summary>
        private async Task EnrichCharacterInfo(CharacterInfo characterInfo)
        {
            try
            {
                // ===== 填充离线位置信息 =====
                // [修复 2026-11-14] 必须走 GetLastPositionAsync 的**三级回退**（Redis → SQL Server 归档 → 内存），
                // 不能只读 _positionStore（Redis）。
                // 实测：登录瞬间 Redis 里没有该角色的 key（被归档清理/新激活），但 SQL 归档里有真实位置，
                // 于是这条路径返回 null → CharacterInfo.Position 保持 (0,0,0) → 客户端出生在原点的同时，
                // ZoneShardGrain.EnterWorldAsync 却用 GetLastPositionAsync 把实体注册在 SQL 里的位置，
                // 两端从此错位（客户端视觉在原点、服务端实体在 y≈100）。
                // 两条路径必须共用同一个解析器，"位置"才只有一个事实源。
                try
                {
                    var savedPosition = await GetLastPositionAsync();
                    if (savedPosition.HasValue)
                    {
                        // ICharacterPositionStore / GetLastPositionAsync 返回 ECS Z-up 坐标（X=左右, Y=前后, Z=上下）。
                        // CharacterInfo.Position 使用 Flax Y-up 坐标系（X=左右, Y=上下, Z=前后），需 Y/Z 互换。
                        characterInfo.Position = new Position
                        {
                            X = savedPosition.Value.X,   // 左右（不变）
                            Y = savedPosition.Value.Z,   // ECS Z（上下）→ Flax Y
                            Z = savedPosition.Value.Y,   // ECS Y（前后）→ Flax Z
                            Yaw = savedPosition.Value.Yaw,
                        };
                        _logger.LogInformation(
                            "EnrichCharacterInfo: 角色 {CharacterId} 离线位置 ECS({EX:F2},{EY:F2},{EZ:F2},Yaw={Yaw:F2}) → Flax({FX:F2},{FY:F2},{FZ:F2})",
                            characterInfo.CharacterId,
                            savedPosition.Value.X, savedPosition.Value.Y, savedPosition.Value.Z, savedPosition.Value.Yaw,
                            characterInfo.Position.X, characterInfo.Position.Y, characterInfo.Position.Z);
                    }
                    else
                    {
                        // 三级回退全空（首次创建的角色），Position 保持默认值 (0,0,0)
                        _logger.LogInformation(
                            "EnrichCharacterInfo: 角色 {CharacterId} 无任何离线位置数据（新建角色或从未落位），下发原点。",
                            characterInfo.CharacterId);
                    }
                }
                catch (Exception posEx)
                {
                    _logger.LogWarning(posEx,
                        "EnrichCharacterInfo: 读取角色 {CharacterId} 离线位置失败，Position 将使用默认值",
                        characterInfo.CharacterId);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "丰富角色信息时发生异常: CharacterId={CharacterId}",
                    characterInfo.CharacterId);
            }
        }

        /// <summary>
        /// 更新角色最后登录时间
        /// </summary>
        private async Task UpdateCharacterLastLoginTime(ulong characterId)
        {
            try
            {
                var character = await _gameCharacterContext.QueryFirstOrDefaultAsync(
                    c => c.Id == (long)characterId);
                    
                if (character != null)
                {
                    character.LastLoginTime = DateTime.Now;
                    await _gameCharacterContext.UpdateAsync(character, character.Id);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "更新角色最后登录时间时发生异常: CharacterId={CharacterId}", 
                    characterId);
            }
        }

        #endregion

        #region 属性加点（服务端权威：Redis 缓存 + SQL 落库）

        /// <summary>
        /// 属性加点：校验期望终态后同时更新 grain 状态（Redis 持久缓存）与属性表（SQL 权威落库）。
        /// <para>
        /// 采用"提交终态"而非"增量"：客户端是预览式批量确认，终态提交让请求幂等，
        /// 且服务端只需一次总和校验；全零即重置。校验失败不改任何一层，直接把当前权威值回给客户端回滚预览。
        /// </para>
        /// </summary>
        public async Task<AttributeAllocateResponse> AllocateAttributeAsync(ulong characterId, AttributeAllocationData desired)
        {
            var info = _characterState.State.CharacterInfo;
            if (info == null)
                return AllocationResponse(false, "角色数据未加载。", characterId, new AttributeAllocationData(), 0, 0);

            desired ??= new AttributeAllocationData();

            var total = AllocationPointsPerLevel * Math.Max(1, info.Level);
            var values = new[]
            {
                desired.Strength, desired.Agility, desired.Health, desired.Intelligence,
                desired.Metal, desired.Wood, desired.Water, desired.Fire, desired.Earth
            };
            var spent = values.Sum();

            if (spent < 0 || values.Any(v => v < 0))
                return AllocationResponse(false, "加点数不能为负。", characterId, CurrentAllocation(), total, total - AllocationSpent(CurrentAllocation()));

            if (spent > total)
                return AllocationResponse(false, $"点数超出上限（已用 {spent} / 点池 {total}）。",
                    characterId, CurrentAllocation(), total, total - AllocationSpent(CurrentAllocation()));

            _characterState.State.Allocation = desired;
            InvalidateCombatProfile();
            await _characterState.WriteStateAsync();

            // 落库失败不回滚缓存：Redis 仍是当前会话的权威显示源，
            // 但必须显式告警——否则玩家下次冷启动会看到点数"缩水"回旧值。
            var persisted = await PersistAllocationToDatabaseAsync(characterId, desired);

            // 加点改变血上限与攻防基值：必须在这里把血池按新分配重算并落库。
            // 只调 InvalidateCombatProfile() 是不够的 —— 它只清缓存，info.MaxHealth 仍是
            // 进场那一刻算出来的数；而 GetCombatProfileSnapshotAsync 读的正是 info.MaxHealth，
            // 于是表现成"根骨 +1 已成功、气血上限一动不动"（2026-11-19 实测）。
            // RefreshCombatProfileAsync 内部走 RefreshServerHealthPoolAsync（含着装生命）
            // → 写 Redis → 写角色表 max_health 列，三处一起收敛。
            //
            // 单独兜住异常：加点本身已经落库成功，血池重算失败（例如跨 Grain 取装备超时）
            // 不该让玩家看到"加点失败"。缓存已失效，下次进场/换装/看面板都会再算一次。
            try
            {
                await RefreshCombatProfileAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "加点后重算血池失败（加点已生效，等待下次刷新）: CharacterId={CharacterId}", CharacterId);
            }

            _logger.LogInformation(
                "属性加点: CharacterId={CharacterId}, 已用 {Spent}/{Total}, 落库={Persisted}",
                characterId, spent, total, persisted);

            return AllocationResponse(true, persisted ? "加点成功。" : "加点已生效，但落库失败（重启后可能回退）。",
                characterId, desired, total, total - spent);
        }

        /// <summary>当前权威分配（grain 状态；为空按未分配处理）。</summary>
        private AttributeAllocationData CurrentAllocation()
            => _characterState.State.Allocation ??= new AttributeAllocationData();

        /// <summary>加点九项深拷贝（下发给客户端的副本，grain 状态对象不外泄）。</summary>
        private static AttributeAllocationData CloneAllocation(AttributeAllocationData a) => new()
        {
            Strength = a.Strength,
            Agility = a.Agility,
            Health = a.Health,
            Intelligence = a.Intelligence,
            Metal = a.Metal,
            Wood = a.Wood,
            Water = a.Water,
            Fire = a.Fire,
            Earth = a.Earth,
        };

        private static int AllocationSpent(AttributeAllocationData a)
            => a.Strength + a.Agility + a.Health + a.Intelligence + a.Metal + a.Wood + a.Water + a.Fire + a.Earth;

        private static AttributeAllocateResponse AllocationResponse(
            bool success, string message, ulong characterId,
            AttributeAllocationData allocation, int total, int available)
            => new AttributeAllocateResponse
            {
                Success = success,
                Message = message,
                CharacterId = characterId,
                Allocation = allocation,
                TotalPoints = total,
                AvailablePoints = available,
            };

        /// <summary>
        /// grain 状态里没有加点数据时，从属性表回填。
        /// 触发时机：Redis 被清空 / 换环境 / 角色首次启用加点。属性表也无记录时保持全零。
        /// </summary>
        private async Task EnsureAllocationLoadedAsync()
        {
            if (_characterState.State.Allocation != null) return;

            try
            {
                var row = await _gameAttributeContext.QueryFirstOrDefaultAsync(a => a.CharacterId == CharacterId);
                _characterState.State.Allocation = row == null
                    ? new AttributeAllocationData()
                    : new AttributeAllocationData
                    {
                        Strength = row.Strength,
                        Agility = row.Agility,
                        Health = row.Constitution,
                        // 该列历史上存"内力点数"，2026-09-28 起存"智力点数"（同一列，不改语义编号，免迁移）
                        Intelligence = row.InternalForce,
                        Metal = row.MetalPoint,
                        Wood = row.WoodPoint,
                        Water = row.WaterPoint,
                        Fire = row.FirePoint,
                        Earth = row.EarthPoint,
                    };
            }
            catch (Exception ex)
            {
                // 属性表可能尚未应用迁移（列不存在）：降级为"未分配"，不阻断角色激活。
                _logger.LogWarning(ex, "加载属性加点失败，按未分配处理: CharacterId={CharacterId}", CharacterId);
                _characterState.State.Allocation = new AttributeAllocationData();
            }
        }

        /// <summary>
        /// 把加点数据迁到当前口径版本（v1 → v2）：重置九项加点为 0，并落库 + 写回状态。
        /// <para>
        /// <b>为什么要重置而不是"按等级补点"</b>：点池本来就是 <c>等级 × 5</c>（公式没变），
        /// 重置之后玩家手上的可用点数自动等于满池，等于一次免费洗点；
        /// 反过来若保留旧加点，旧点数是在"出生资质 312 点"的换算下投的，落在 v2 的 40 点资质上
        /// 会得到一套既非旧也非新的中间值，谁也说不清该显示多少。
        /// </para>
        /// <para>
        /// <b>幂等</b>：版本号已经对齐时直接返回（每次激活都跑一遍是常态，不能每次都写库）。
        /// 迁移失败只记日志并保持旧版本号，下次激活重试——绝不在半途把版本号先写上去。
        /// </para>
        /// </summary>
        private async Task MigrateAllocationEpochAsync()
        {
            var state = _characterState.State;
            if (state == null || state.AllocationEpoch >= CurrentAllocationEpoch) return;

            // 角色不存在/没加载出来时不写状态：给一个空状态写 Redis 会在下次激活时
            // 变成"有状态但没角色"，把 OnActivate 里那条"从数据库回退读"的分支整段跳过。
            if (state.CharacterInfo == null) return;

            var previous = state.Allocation;
            var spent = previous == null ? 0 : AllocationSpent(previous);

            try
            {
                if (spent > 0)
                {
                    // 先落库再改内存：反过来一旦落库失败，"内存已清、库里还在"会让玩家
                    // 下次冷启动看到加点又回来了（与 PersistAllocationToDatabaseAsync 的注释同一条理由）。
                    var zeroed = new AttributeAllocationData();
                    var persisted = await PersistAllocationToDatabaseAsync(CharacterId, zeroed);
                    if (!persisted)
                    {
                        // 落库没成：内存/Redis 一律保持原样、版本号也不推进，下次激活整段重试。
                        // 最坏的形态是"这次迁移没做"，而不是"三份状态各说各话"。
                        _logger.LogWarning(
                            "加点迁移 v2：落库失败，本次跳过（下次激活重试）。CharacterId={CharacterId} Spent={Spent}",
                            CharacterId, spent);
                        return;
                    }

                    state.Allocation = zeroed;
                    InvalidateCombatProfile();
                    _logger.LogInformation(
                        "加点迁移 v2：已重置 {Spent} 点。CharacterId={CharacterId}（点池由等级重算，无需补发）",
                        spent, CharacterId);
                }

                state.AllocationEpoch = CurrentAllocationEpoch;
                await _characterState.WriteStateAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "加点迁移 v2 失败（保持旧版本号，下次激活重试）。CharacterId={CharacterId}", CharacterId);
            }
        }

        /// <summary>把分配写回属性表（有行则更新，无行则插入）。返回是否落库成功。</summary>
        private async Task<bool> PersistAllocationToDatabaseAsync(ulong characterId, AttributeAllocationData a)
        {
            try
            {
                var row = await _gameAttributeContext.QueryFirstOrDefaultAsync(x => x.CharacterId == characterId);
                if (row == null)
                {
                    // 只写加点相关列：该表其余属性列由各自的属性系统接入时维护，此处不越界初始化。
                    row = new CharacterAttributeEntity { CharacterId = characterId };
                    ApplyAllocationToRow(row, a);
                    row.UpdateTime = DateTime.Now;
                    await _gameAttributeContext.AddAsync(row);
                }
                else
                {
                    ApplyAllocationToRow(row, a);
                    row.UpdateTime = DateTime.Now;
                    await _gameAttributeContext.UpdateAsync(row, row.Id);
                }
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "属性加点落库失败: CharacterId={CharacterId}", characterId);
                return false;
            }
        }

        private static void ApplyAllocationToRow(CharacterAttributeEntity row, AttributeAllocationData a)
        {
            row.Strength = a.Strength;
            row.Agility = a.Agility;
            row.Constitution = a.Health;
            row.InternalForce = a.Intelligence;
            row.MetalPoint = a.Metal;
            row.WoodPoint = a.Wood;
            row.WaterPoint = a.Water;
            row.FirePoint = a.Fire;
            row.EarthPoint = a.Earth;
        }

        #endregion

        #region 战斗属性画像（五行权威）

        private CombatProfile? _combatProfileCache;
        private CharacterAttributeEntity? _attributeRowCache;
        private bool _attributeRowLoaded;

        /// <summary>物品模板上下文（装备防御的出处）。可为 null（单测/降级）→ 装备不进受击减免。</summary>
        private readonly IDataContext<GameEntityContext, ItemTemplateEntity, int>? _itemTemplateContext;

        /// <summary>装备模板缓存，随画像一起失效。</summary>
        private readonly Dictionary<int, ItemTemplateEntity?> _itemTemplateCache = new();

        /// <summary>装备插槽/套装内容缓存（与模板缓存同生命周期，随画像失效清空）。</summary>
        private CombatEquipmentSource.EquipmentContentCache? _equipmentContentCache = new();

        /// <summary>
        /// 穿戴贡献聚合结果缓存（含逐件明细与套装档）。画像与面板/协议快照共用同一份，
        /// 随画像失效清空（<see cref="RefreshCombatProfileAsync"/>/<see cref="InvalidateCombatProfile"/>）。
        /// </summary>
        private EquipmentContribution? _equipmentContributionCache;

        /// <summary>
        /// 受击裁决用的权威战斗画像：基础属性行的五行三行 + 加点派生三行 + 穿戴装备 + 通用防御基值。
        /// <para>
        /// 聚合口径全部委托 <see cref="CombatProfile"/>（攻=求和，防/破防=已高者计）；
        /// Grain 激活期内缓存，加点/穿戴/镶嵌变更后由 <see cref="RefreshCombatProfileAsync"/> 失效。
        /// 属性表或模板表读不到时逐级降级为"无该行五行 / 无装备"，与接入前逐值一致，不阻断裁决链路。
        /// </para>
        /// </summary>
        private async Task<CombatProfile> GetCombatProfileAsync()
        {
            if (_combatProfileCache != null) return _combatProfileCache;

            await EnsureAllocationLoadedAsync();
            var info = _characterState.State?.CharacterInfo;

            // 只有拿到模板上下文才去跨 Grain 取穿戴快照：
            // 没有它就没有装备贡献，也就没必要在每次画像重建时多打一个 Grain 往返。
            var equipment = await GatherEquipmentAsync();

            // element 传 0：守方命行只影响攻击侧克制倍率，那一步在 CombatGrain 完成。
            // 防御仍取角色状态里的 Defense（受击裁决的既有权威），只是缺省值不再与攻方画像不同：
            // 攻方缺省 20/50、受击侧缺省 0 会让同一个角色两侧算出不同基值。
            // 攻击基值走角色表那一份（状态里没有 AttackPower），与 CombatGrain 逐字同源。
            var characterRow = await LoadCharacterRowForProfileAsync();
            _combatProfileCache = CombatAttributeProfiles.Build(
                CurrentAllocation(),
                await LoadAttributeRowForProfileAsync(),
                level: info?.Level ?? 1,
                baseDefense: (info?.Defense ?? AttributeDerivation.DefaultBaseDefense) + equipment.PhysicalDefense,
                baseAttack: (characterRow?.AttackPower ?? AttributeDerivation.DefaultBaseAttack) + equipment.PhysicalAttack,
                extraAffinity: equipment.Affinity,
                extraSources: equipment.Contribution);

            return _combatProfileCache;
        }

        /// <summary>
        /// 穿戴快照 → 权威贡献聚合（含逐件明细/套装档）。画像、血池与 E4 协议快照共用这一份缓存，
        /// 避免同一次请求反复跨 Grain/打库，也避免面板与结算各算一套。
        /// </summary>
        private async Task<EquipmentContribution> GatherEquipmentContributionAsync()
        {
            if (_itemTemplateContext == null)
                return new EquipmentContribution();

            if (_equipmentContributionCache != null)
                return _equipmentContributionCache;

            _equipmentContributionCache = await CombatEquipmentSource.GatherContributionAsync(
                GrainFactory, _itemTemplateContext, CharacterId, _itemTemplateCache, _logger,
                _equipmentContentCache ??= new CombatEquipmentSource.EquipmentContentCache());
            return _equipmentContributionCache;
        }

        /// <summary>穿戴快照 → 属性贡献（画像与血池共用这一条，避免两处各算一份）。</summary>
        private async Task<ItemAttributeContract.ParsedItemAttributes> GatherEquipmentAsync()
            => CombatEquipmentSource.ToParsedAttributes(await GatherEquipmentContributionAsync());

        /// <summary>读当前装备版本号；背包 Grain 不可达时返回 0（不阻断画像/快照下发）。</summary>
        private async Task<long> GetEquipVersionSafeAsync()
        {
            try
            {
                var inventory = GrainFactory.GetGrain<IInventoryGrain>(GrainKeyMapper.ToInventoryKey(CharacterId));
                return await inventory.GetEquipVersionAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "读取装备版本号失败: CharacterId={CharacterId}", CharacterId);
                return 0L;
            }
        }

        /// <inheritdoc />
        public async Task<EquipmentContributionInfo?> GetEquipmentContributionAsync()
        {
            var contribution = await GatherEquipmentContributionAsync();
            return new EquipmentContributionInfo
            {
                EquipVersion = await GetEquipVersionSafeAsync(),
                Totals = ToTotalsInfo(contribution),
                SetTiers = ToSetTierInfos(contribution),
                Pieces = ToPieceContributionInfos(contribution),
            };
        }

        private static EquipmentTotalsInfo ToTotalsInfo(EquipmentContribution c)
            => new()
            {
                PhysicalAttack = c.PhysicalAttack,
                PhysicalDefense = c.PhysicalDefense,
                MaxHealth = c.MaxHealth,
                MaxMana = c.MaxMana,
                CritRate = c.CritRate,
                ElementAttack = CopyRow(c.ElementAttack),
                ElementDefense = CopyRow(c.ElementDefense),
                ElementPenetration = CopyRow(c.ElementPenetration),
                Affinity = CopyRow(c.Affinity),
                Stats = ToStatEntries(c.Stats),
            };

        private static List<EquipSetTierInfo> ToSetTierInfos(EquipmentContribution c)
        {
            var list = new List<EquipSetTierInfo>(c.SetTiers.Length);
            foreach (var set in c.SetTiers)
            {
                if (set == null) continue;
                var active = new List<int>(set.ActiveTierPieces.Length);
                foreach (var p in set.ActiveTierPieces) active.Add(p);
                list.Add(new EquipSetTierInfo
                {
                    SetId = set.SetId,
                    Pieces = set.Pieces,
                    ActiveTierPieces = active,
                    Stats = ToStatEntries(set.Stats),
                });
            }
            list.Sort((a, b) => a.SetId.CompareTo(b.SetId));
            return list;
        }

        private static List<EquipPieceContributionInfo> ToPieceContributionInfos(EquipmentContribution c)
        {
            var list = new List<EquipPieceContributionInfo>(c.Pieces.Length);
            foreach (var piece in c.Pieces)
            {
                if (piece == null) continue;
                list.Add(new EquipPieceContributionInfo
                {
                    Slot = piece.Slot,
                    TemplateId = piece.TemplateId,
                    SetId = piece.SetId,
                    Stats = ToStatEntries(piece.Stats),
                    SocketBonusActive = piece.SocketBonusActive,
                    CompatibleGemCount = piece.CompatibleGemCount,
                    IncompatibleGemCount = piece.IncompatibleGemCount,
                });
            }
            list.Sort((a, b) => a.Slot.CompareTo(b.Slot));
            return list;
        }

        private static List<EquipStatEntry> ToStatEntries(EquipStatLine[] stats)
        {
            var list = new List<EquipStatEntry>(stats?.Length ?? 0);
            if (stats == null) return list;
            foreach (var line in stats)
            {
                if (line.Type <= 0 || line.Value == 0) continue;
                list.Add(new EquipStatEntry { Type = line.Type, Value = line.Value });
            }
            return list;
        }

        private static int[] CopyRow(int[] row)
        {
            var copy = new int[5];
            if (row == null) return copy;
            for (var i = 0; i < 5 && i < row.Length; i++) copy[i] = row[i];
            return copy;
        }

        /// <summary>只在"上限从未被算过"时补一次血池（上限 ≤ 0），返回是否改动了状态。
        /// 真死的角色上限是正数、血是 0 —— 这条不能把它扶起来，否则复活就失去了意义。</summary>
        private async Task<bool> RefreshServerHealthPoolAsync()
        {
            var info = _characterState?.State?.CharacterInfo;
            if (info == null) return false;

            await EnsureAllocationLoadedAsync();
            var allocation = _characterState.State.Allocation ??= new AttributeAllocationData();

            // 装备生命必须计入权威血池：客户端血条读的就是这份 MaxHealth，
            // 不算进来的表现是"装备写着 +5000 生命，血条仍 100/100"（已实测）。
            var equipment = await GatherEquipmentAsync();
            // 等级必须传进来：v1 起气血含"每级 +45"的自动成长，不传等级会让高等级角色
            // 的血池永远停在 Lv1 的量级（表现是"升了 50 级，血条一点没长"）。
            var maxHealth = AttributeDerivation.DeriveMaxHealth(allocation, info.Level, 0f, equipment.MaxHealth);
            if (maxHealth <= 0f) return false;

            var previousMax = info.MaxHealth;
            // 原本满血的角色，在上限被重算（折入设计基线 / 加根骨 / 换装）之后必须还是满血。
            // 否则这次"初始化属性折入基线"会把老角色从 1000/1000 直接变成 1000/10660 ——
            // 玩家一进游戏就看到一条只剩 9% 的血条，像是被打过。
            bool wasFull = previousMax > 0f && info.CurrentHealth >= previousMax - 0.5f;
            info.MaxHealth = maxHealth;
            if (!previousMax.Equals(maxHealth))
            {
                // 留一条可对账的回执：装备生命是否真的进了血池，看这一行就能判。
                _logger.LogInformation(
                    "血池重算: CharacterId={CharacterId} 上限 {Old}->{New} 装备生命={Equipment} 当前={Current} 满血={WasFull}",
                    CharacterId, previousMax, maxHealth, equipment.MaxHealth, info.CurrentHealth, wasFull);
            }
            if (previousMax <= 0f)
            {
                // 上限从没建立过时，"血为 0"同样是缺失而不是死亡：按满池起。
                if (info.CurrentHealth <= 0f) info.CurrentHealth = maxHealth;
                info.IsAlive = true;
            }
            else if (wasFull)
            {
                // 满血 → 新上限下仍满血（比例 100%）。死亡（血=0）不在此列。
                info.CurrentHealth = maxHealth;
            }
            else if (info.CurrentHealth > maxHealth)
            {
                // 卸下装备/加点回退后按新上限夹取；死了的角色（血=0）保持死亡语义。
                info.CurrentHealth = maxHealth;
            }
            return true;
        }

        /// <summary>
        /// 把服务端刚算出来的血池写回角色表：只写 <c>max_health</c> 与 <c>health</c> 两列。
        /// <para>
        /// 为什么由这里写：<c>max_health</c> 这一列此前<b>没有任何写入方</b>，而同一 Grain 的
        /// <c>LoadCharacterRowForProfileAsync</c> 那条读路径又在读它——读写两头分家，
        /// 表现是"清过 Redis 或换环境的角色上限回到 0，死亡判定把活人当死人"。
        /// 补一次落库之后，热缓存不再是唯一真相。
        /// </para>
        /// <para>
        /// 只在有权威上限时写：<c>MaxHealth &lt;= 0</c> 时写 0 等于把别的系统算出来的数抹掉。
        /// 落库失败只记日志：状态与 Redis 已经是对的，DB 少这一列下次进游戏会再补。
        /// </para>
        /// </summary>
        private async Task PersistServerHealthToDatabaseAsync()
        {
            var info = _characterState.State.CharacterInfo;
            if (info == null || info.MaxHealth <= 0f) return;

            try
            {
                var row = await _gameCharacterContext.QueryFirstOrDefaultAsync(c => c.Id == (long)CharacterId);
                if (row == null)
                {
                    _logger.LogWarning("角色表无此行，血池不落库: CharacterId={CharacterId}", CharacterId);
                    return;
                }

                // 只碰这两列：该表其余列（攻防基值、等级经验、CreateTime/LastLoginTime 等）
                // 由各自的权威路径维护，此处不越界初始化——角色表没有 UpdateTime 列，别去动 CreateTime 冒充它。
                row.MaxHealth = info.MaxHealth;
                row.Health = info.CurrentHealth;
                await _gameCharacterContext.UpdateAsync(row, row.Id);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "服务端血池落库失败: CharacterId={CharacterId}", CharacterId);
            }
        }

        private CharacterEntity? _characterRowCache;
        private bool _characterRowLoaded;

        /// <summary>
        /// 读取角色表行（通用攻防基值与命行的出处）。只读一次；
        /// 读失败按缺省基值处理（与接入前一致），不让一次查询失败把整份画像拖成零。
        /// </summary>
        private async Task<CharacterEntity?> LoadCharacterRowForProfileAsync()
        {
            if (_characterRowLoaded) return _characterRowCache;
            _characterRowLoaded = true;

            try
            {
                _characterRowCache = await _gameCharacterContext.QueryFirstOrDefaultAsync(c => c.Id == (long)CharacterId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "CharacterGrain {CharacterId}: 加载角色表行失败，通用攻防基值按缺省处理。", CharacterId);
                _characterRowCache = null;
            }

            return _characterRowCache;
        }

        /// <summary>
        /// 把权威画像折成下行消息（<c>CharacterAttributeRefresh</c> 通道的服务端实现）。
        /// 与受击裁决共用 <see cref="GetCombatProfileAsync"/> 的同一份结果，因此面板读到的三行
        /// 就是这一击真正生效的三行。攻/防/血/蓝一并回填，客户端的"攻击力/防御力"不再各算一套。
        /// </summary>
        public async Task<Horizon.Game.Message.Network.CharacterAttributeRefreshResponse> GetCombatProfileSnapshotAsync()
        {
            var profile = await GetCombatProfileAsync();
            var info = _characterState.State?.CharacterInfo;
            var characterRow = await LoadCharacterRowForProfileAsync();
            var pet = await GatherPetBonusAsync();

            // 血池上限优先取状态里的 info.MaxHealth：它由 RefreshServerHealthPoolAsync 在进场/
            // 加点/装备变更时按权威 DeriveMaxHealth 重算（含加点/装备），是本 Grain 内最新的值。
            // 角色表行只是冷启动兜底——它落库有延迟，且此前被缓存成进场快照，优先读它会让
            // "加点后 HP 上限不联动"。角色表仍作为 info 缺失时的后备，最后才是派生基线。
            var level = info?.Level ?? 1;
            var maxHealth = info?.MaxHealth ?? characterRow?.MaxHealth ?? 0f;
            if (maxHealth <= 0f) maxHealth = characterRow?.MaxHealth ?? 0f;
            // 兜底也要按等级算：v1 起气血含"每级 +45"，退回零属性基数（120）会让高等级角色
            // 在一次冷启动里突然只剩三位数的血池。
            if (maxHealth <= 0f)
                maxHealth = AttributeDerivation.DeriveMaxHealth(CurrentAllocation(), level, 0f, 0f);
            var currentHealth = info?.CurrentHealth ?? maxHealth;
            // 服务端持久化的是 MaxHealth；当前血在本次会话内由 Damage/治疗裁决维护，
            // 进场与刷新时按"不高于上限"夹取。死亡（CurrentHealth==0）语义保留，不在这里扶起。
            if (currentHealth > maxHealth) currentHealth = maxHealth;

            // 加点标量派生（攻速/命中/暴击/暴伤/闪避/回复）来自画像同一份 Derive 结果，
            // 与受击结算共用，面板/HUD 只读不臆造（2026-11-19）。
            var bonuses = profile.Bonuses;
            var maxEnergy = AttributeDerivation.EnergyBaseline + bonuses.MaxEnergyBonus;
            // 四维/五行的"总值"（资质 + 加点）一并下发：客户端不再自己拿资质表做加法，
            // 从根本上消掉"面板显示 88 智力、服务端按 10 派生命运"这类两端各算一套的问题。
            var totals = AttributeDerivation.Totals(CurrentAllocation());
            var totalValues = AttributeDerivation.TotalAllocation(CurrentAllocation());
            // 加点池与已用：池只随等级变（每级 5 点），与 AllocateAttributeAsync 同一口径。
            // 不随画像下发，升级后客户端只能拿进场时的旧池，加点面板"可用潜力点"不会涨。
            var allocationPool = AllocationPointsPerLevel * Math.Max(1, level);
            var allocationSpent = AllocationSpent(CurrentAllocation());

            // 白板（等级成长 + 出生资质，不含加点、不含装备）：面板在总值后用括号标注，
            // 升级后随 level 自动增长。用同一份 Derive（allocation 传 null = 只有资质与等级成长），
            // 避免客户端再复制一套派生常数。
            var white = AttributeDerivation.Derive(null, level);

            // E4：贡献快照与画像同一拍取（聚合结果已按画像版本缓存，不会多算一遍）。
            var equipContribution = await GetEquipmentContributionAsync();

            return new Horizon.Game.Message.Network.CharacterAttributeRefreshResponse
            {
                Success = true,
                CharacterId = CharacterId,
                // 成长轴：等级已在下方 Level(36) 下发；经验余量/当级需求是新增字段，
                // 登录后涨经验（GM/任务/杀怪）不会再有进场包，只能随画像刷新下发。
                Experience = info?.Experience ?? 0L,
                ExpToNext = level >= ProgressionCurve.MaxLevel ? 0L : ProgressionCurve.ExpToNext(level),
                Attack = profile.BaseAttack,
                Defense = profile.BaseDefense,
                MaxHealth = maxHealth,
                // 战力总评：协议字段此前从无写入方（行囊/角色面板恒显示「—」）。
                // 口径沿用客户端既有加权式，见 AttributeDerivation.CombatPowerOf。
                CombatPower = AttributeDerivation.CombatPowerOf(profile.BaseAttack, profile.BaseDefense, maxHealth),
                // 之前 MaxEnergy 从不下发（客户端蓝条 0/100 占位），这里补上权威上限。
                MaxEnergy = maxEnergy,
                ElementAttack = profile.Attack,
                ElementDefense = profile.Defense,
                ElementPenetration = profile.Penetration,
                Affinity = profile.Affinity,
                // 命行取自角色表，与 CombatGrain 算克制时读的是同一个值。
                WuxingElement = characterRow?.WuxingElement ?? 0,
                // 宠物那一栏是**独立归因**，不并进上面的 Attack/Defense/MaxHealth（理由见 _petBonusReader 字段注释）。
                FromPetsAttack = pet.Attack,
                FromPetsHealth = pet.Health,
                FromPetsDefense = pet.Defense,
                FromPetsHit = pet.Hit,
                PetCritTankChanceBps = pet.CritTankChanceBps,
                PetBonusContributors = pet.Contributors,
                PetRosterCount = pet.RosterCount,
                PetBonusIssues = pet.Issues,

                // ── 动态表现量（2026-11-19）──
                CurrentHealth = currentHealth,
                CurrentEnergy = maxEnergy, // 当前内力客户端本地回复；刷新点按满池下发，HUD 不覆盖战斗中的实时值。
                AttackSpeed = bonuses.AttackSpeed,
                HitRate = bonuses.HitRate,
                CritRate = bonuses.CritRate,
                CritDamage = bonuses.CritDamage,
                DodgeRate = bonuses.DodgeRate,
                // 通用破防取五行破防向量之和（各来源已按"已高者计"聚合），作为单一标量展示。
                Penetration = profile.Penetration.Total,
                HealthRegen = bonuses.HealthRegen,
                EnergyRegen = bonuses.EnergyRegen,
                // 幸运：只吃 智力 + 木 + 水（v2），白板由角色 Id 稳定随机落在 10~35。
                // 用 Grain 的 CharacterId 而不是 Random：同角色每次进场必须同一个数，
                // 否则服务端按一个值结算爆率、客户端按另一个值显示面板。
                Luck = AttributeDerivation.LuckFromSum(
                    totals.Intelligence, totals.Wood, totals.Water,
                    AttributeDerivation.LuckFate(CharacterId)),
                // 成长率（v2）：1.0000~9.0000 的等级幂曲线，中项 3.512。纯展示量。
                GrowthRate = AttributeDerivation.GrowthRateOf(level),
                // 画像必须自带"基于哪份分配算的"：客户端加点面板的实时预览要拿它当基准，
                // 否则提交后本地 Allocation 先变、快照后到，增量算成 0，预览当场退回旧值。
                Allocation = CloneAllocation(CurrentAllocation()),

                // ── 等级与总值（v1）──
                Level = level,
                StrengthTotal = (int)totals.Strength,
                ConstitutionTotal = (int)totals.Constitution,
                IntelligenceTotal = (int)totals.Intelligence,
                AgilityTotal = (int)totals.Agility,
                MetalTotal = totalValues.Metal,
                WoodTotal = totalValues.Wood,
                WaterTotal = totalValues.Water,
                FireTotal = totalValues.Fire,
                EarthTotal = totalValues.Earth,

                // ── 加点池（2026-11-21）──
                AllocationPointsTotal = allocationPool,
                AllocationAvailablePoints = Math.Max(0, allocationPool - allocationSpent),

                // ── 白板属性（2026-11-25）──
                WhiteAttack = AttributeDerivation.AttackBaseline + white.AttackBonus,
                WhiteDefense = AttributeDerivation.DefenseBaseline + white.DefenseBonus,
                WhiteMaxHealth = AttributeDerivation.HealthBaseline + white.MaxHealthBonus,
                WhiteMaxEnergy = AttributeDerivation.EnergyBaseline + white.MaxEnergyBonus,

                // ── E4：装备贡献版本与汇总（与 RoleEquipmentSync 同源） ──
                EquipVersion = equipContribution?.EquipVersion ?? 0L,
                EquipTotals = equipContribution?.Totals,
            };
        }

        /// <summary>
        /// 宠物反哺的取数与折算（面板那几列的唯一出处）。折算本体在 <see cref="PetBonusProjection"/>，
        /// 这里只负责"有没有读数通路"这一件事——投影是纯函数，可以直接被单测喂快照断言数字。
        /// </summary>
        private async Task<Horizon.Orleans.Grains.Pets.PetBonusDisplay> GatherPetBonusAsync()
        {
            if (_petBonusReader == null)
                return Horizon.Orleans.Grains.Pets.PetBonusProjection.Project(null);

            var snapshot = await _petBonusReader.ReadAsync((long)CharacterId);
            return Horizon.Orleans.Grains.Pets.PetBonusProjection.Project(snapshot);
        }

        /// <summary>读取属性表行（五行基础三行的出处）。只读一次，失败按无基础属性处理。</summary>
        private async Task<CharacterAttributeEntity?> LoadAttributeRowForProfileAsync()
        {
            if (_attributeRowLoaded) return _attributeRowCache;
            _attributeRowLoaded = true;

            try
            {
                _attributeRowCache = await _gameAttributeContext.QueryFirstOrDefaultAsync(a => a.CharacterId == CharacterId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "CharacterGrain {CharacterId}: 加载属性表行失败，按无基础五行属性处理。", CharacterId);
                _attributeRowCache = null;
            }

            return _attributeRowCache;
        }

        /// <inheritdoc />
        public async Task RefreshCombatProfileAsync()
        {
            _combatProfileCache = null;
            _attributeRowLoaded = false;
            _attributeRowCache = null;
            // 角色表行缓存着 AttackPower / MaxHealth / 命行——加点/装备会改 MaxHealth（血池重算落库），
            // 不清这层就会一直读到进场那一刻的旧血上限/旧攻击基值，表现为"加点后 HP 上限不联动"。
            _characterRowLoaded = false;
            _characterRowCache = null;
            _itemTemplateCache?.Clear();   // 测试用裸对象构造时字段初始化器不跑，别在这里炸
            _equipmentContentCache?.Clear();
            _equipmentContributionCache = null;

            // 装备/宝石/加点变更同时影响血池上限：重算并落库，
            // 否则"装上 +5000 生命的甲"只在客户端看着变大，服务端仍按旧上限判死。
            if (_characterState?.State?.CharacterInfo == null) return;
            if (await RefreshServerHealthPoolAsync())
            {
                await _characterState.WriteStateAsync();
                await PersistServerHealthToDatabaseAsync();
            }
        }

        /// <summary>
        /// 失效画像缓存。加点等影响五行三行的本地写入之后直接调用（同一 Grain，无需走 Orleans）。
        /// </summary>
        private void InvalidateCombatProfile()
        {
            _combatProfileCache = null;
            _attributeRowLoaded = false;
            _attributeRowCache = null;
            // 同 RefreshCombatProfileAsync：角色表行（AttackPower/MaxHealth/命行）必须一起失效，
            // 否则每次画像重建都复用进场时的旧行，加点/装备后的血上限与攻击基值永远不刷新。
            _characterRowLoaded = false;
            _characterRowCache = null;
            _itemTemplateCache?.Clear();   // 测试用裸对象构造时字段初始化器不跑，别在这里炸
            _equipmentContentCache?.Clear();
            _equipmentContributionCache = null;
        }

        #endregion

        #region P1.1 统一角色状态模型：空间生命周期钩子

        /// <inheritdoc />
        public async Task OnEnterZoneAsync(long zoneShardId)
        {
            _currentZoneShardId = zoneShardId;
            _logger.LogInformation(
                "CharacterGrain {CharacterId}: 进入空间 ZoneShard={ZoneShardId}，推送权威 RPG 属性到广播缓存。",
                CharacterId, zoneShardId);

            // 将权威 RPG 属性推送到 ZoneShard 广播缓存，确保其他玩家看到正确的 HP/Level 等。
            try
            {
                var zoneShard = GrainFactory.GetGrain<IZoneShardGrain>(zoneShardId);
                var info = _characterState.State?.CharacterInfo;
                if (info != null)
                {
                    await zoneShard.UpdateCharacterAttributesAsync(
                        CharacterId,
                        level: info.Level,
                        exp: info.Experience,
                        hp: (int)info.CurrentHealth,
                        maxHp: (int)info.MaxHealth,
                        stateBits: info.IsAlive ? 0u : 1u,  // bit0 = 死亡标志
                        nickname: info.CharacterName,
                        title: await ResolveCurrentTitleNameAsync()
                    );
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "CharacterGrain {CharacterId}: 推送 RPG 属性到 ZoneShard={ZoneShardId} 失败。",
                    CharacterId, zoneShardId);
            }
        }

        /// <summary>
        /// 当前称号名的激活期缓存（null = 未查过；空串 = 查过且未佩戴）。
        /// 称号只在角色主动切换时变化，Grain 激活期内的重复查询没有价值。
        /// </summary>
        private string? _titleNameCache;

        /// <summary>
        /// 解析角色当前佩戴的称号名：CharacterEntity.CurrentTitleId → TitleEntity.TitleName。
        /// 未佩戴、称号行被删或查询异常时返回空串（客户端据此回退默认表现），不抛异常。
        /// </summary>
        private async Task<string> ResolveCurrentTitleNameAsync()
        {
            if (_titleNameCache != null) return _titleNameCache;

            var titleName = string.Empty;
            try
            {
                var character = await _gameCharacterContext.QueryFirstOrDefaultAsync(c => c.Id == (long)CharacterId);
                var titleId = character?.CurrentTitleId ?? 0;
                if (titleId > 0)
                {
                    var title = await _gameTitleContext.QueryFirstOrDefaultAsync(t => t.Id == titleId);
                    if (!string.IsNullOrEmpty(title?.TitleName))
                        titleName = title!.TitleName;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "CharacterGrain {CharacterId}: 解析当前称号名失败，按未佩戴处理。", CharacterId);
            }

            _titleNameCache = titleName;
            return titleName;
        }

        /// <inheritdoc />
        public async Task<CharacterSyncProfile> GetSyncProfileAsync()
        {
            var info = _characterState.State?.CharacterInfo;
            if (info == null)
            {
                _logger.LogWarning(
                    "CharacterGrain {CharacterId}: 档案状态为空，返回空昵称/等级 0（DS 侧将回退占位名）。",
                    CharacterId);
                return new CharacterSyncProfile { Nickname = "", Level = 0, Title = "" };
            }

            return new CharacterSyncProfile
            {
                Nickname = info.CharacterName ?? "",
                Level = info.Level,
                Title = await ResolveCurrentTitleNameAsync(),
                Faction = info.Faction,
                // 幸运随档案一起给 DS：掉落那一拍在 DS 侧，而加点只有这里知道。
                // 口径与面板完全同一份派生（AttributeDerivation.Derive → Luck），不另算一套。
                Luck = AttributeDerivation.Derive(
                    CurrentAllocation(), info.Level, AttributeDerivation.LuckFate(CharacterId)).Luck,
            };
        }

        /// <inheritdoc />
        public async Task<CharacterCombatAttributes?> GetCombatAttributesAsync()
        {
            var entity = await _gameCharacterContext.QueryFirstOrDefaultAsync(c => c.Id == (long)CharacterId);
            if (entity == null)
            {
                _logger.LogWarning(
                    "CharacterGrain {CharacterId}: 角色表无此行，无法提供战斗属性（DS 侧回退全局默认）。",
                    CharacterId);
                return null;
            }

            // 装备的物理攻击/防御增量必须并进来：角色表只存**基值**，
            // CombatGrain 算刀伤时是"角色表基值 + 装备 PhysicalAttack"两段相加；
            // DS 若只拿基值，就是"面板穿了一身装、打怪还按白板算"。
            // 模板上下文缺失（未迁移/服务不可用）时 GatherEquipmentAsync 自身降级为无贡献，不抛。
            var equipment = await GatherEquipmentAsync();

            float attackPower = entity.AttackPower + equipment.PhysicalAttack;
            float defense = entity.Defense + equipment.PhysicalDefense;
            float critRate = 0.1f;
            float dodgeRate = 0.05f;
            float critDamage = AttributeDerivation.BaseCritDamage;
            var elementAttack = ElementStatVector.Zero;
            var elementDefense = ElementStatVector.Zero;
            var elementPenetration = ElementStatVector.Zero;
            int element = entity.WuxingElement;
            int level = _characterState?.State?.CharacterInfo?.Level ?? entity.Level;
            if (level <= 0) level = entity.Level;
            float defenseCurve = AttributeDerivation.DefenseCurveConstantFor(level);

            // 与角色面板、Orleans 战斗共用同一份 CombatProfile：
            // 力量/智力/等级攻击、体质/敏捷/等级防御、金行暴击、五行三行都不能在 DS 入口另算一套。
            // 未激活的测试实例没有 CharacterInfo，沿用上面的角色表 + 装备降级值；
            // 生产实例若画像读取失败也只降级本次增强，不阻断 DS 属性下发。
            if (_characterState?.State?.CharacterInfo != null)
            {
                try
                {
                    await EnsureAllocationLoadedAsync();
                    var profile = await GetCombatProfileAsync();
                    var bonuses = profile.Bonuses;

                    attackPower = profile.BaseAttack;
                    defense = profile.BaseDefense;
                    critRate = Math.Clamp(bonuses.CritRate + equipment.CritRate, 0f, 1f);
                    critDamage = bonuses.CritDamage;
                    // DS CombatCore 把该字段当作直接闪避概率；DodgeRateVsPeer 是面板对同阶目标的命中抵消口径，
                    // 不能直接塞进来。沿用既有 DS 默认值，避免本次五行修复顺带改变敏捷平衡。
                    dodgeRate = 0.05f;
                    elementAttack = profile.Attack;
                    elementDefense = profile.Defense;
                    elementPenetration = profile.Penetration;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex,
                        "CharacterGrain {CharacterId}: 构建 DS 权威战斗画像失败，本次按角色表与装备降级。",
                        CharacterId);
                }
            }

            return new CharacterCombatAttributes
            {
                CharacterId = CharacterId,
                Level = entity.Level,
                AttackPower = attackPower,
                Defense = defense,
                // 生命上限**不再叠装备**：血池（含装备 MaxHealth）在 RefreshServerHealthPoolAsync
                // 已重算并落库到角色表这一格，再叠一次就是双计。
                MaxHealth = entity.MaxHealth,
                CurrentHealth = entity.Health,
                CritRate = critRate,
                DodgeRate = dodgeRate,
                Experience = entity.Experience,
                CritDamageMultiplier = critDamage,
                Element = element,
                ElementAttack = elementAttack,
                ElementDefense = elementDefense,
                ElementPenetration = elementPenetration,
                DefenseCurveConstant = defenseCurve,
            };
        }

        /// <inheritdoc />
        public async Task OnLeaveZoneAsync(long zoneShardId, int finalHp, ZoneLeaveReason reason)
        {
            _logger.LogInformation(
                "CharacterGrain {CharacterId}: 离开空间 ZoneShard={ZoneShardId}（原因={Reason}，最终HP={FinalHp}）。",
                CharacterId, zoneShardId, reason, finalHp);

            // 持久化最终 HP（仅当 finalHp > 0 时更新，避免孤儿清理时报告 0 覆盖正常值）。
            if (_characterState.State?.CharacterInfo != null && finalHp > 0)
            {
                _characterState.State.CharacterInfo.CurrentHealth = finalHp;
                await _characterState.WriteStateAsync();
            }

            // 清除空间标记（语义="已不在任何空间"的哨兵值，非路由到 shard 0；多 Shard 下由
            // 重新进入世界时按 ZoneBasedShardRouter 重新解析，详见 docs/SHARD_OPERATION.md）。
            _currentZoneShardId = 0;
        }

        /// <inheritdoc />
        public Task<HpChangeResult> RequestHpChangeAsync(int hpDelta, ulong sourceId, Horizon.Orleans.Interface.World.DamageType damageType)
            => RequestElementalHpChangeAsync(hpDelta, sourceId, damageType, 0, ElementStatVector.Zero, ElementStatVector.Zero);

        /// <inheritdoc />
        public async Task<HpChangeResult> RequestElementalHpChangeAsync(int hpDelta, ulong sourceId,
            Horizon.Orleans.Interface.World.DamageType damageType, int attackElement,
            ElementStatVector attackerPenetration, ElementStatVector defenderBuffDefense)
        {
            var info = _characterState.State?.CharacterInfo;
            if (info == null)
            {
                _logger.LogWarning(
                    "CharacterGrain {CharacterId}: RequestHpChange 时 CharacterInfo 为 null，拒绝伤害。",
                    CharacterId);
                return new HpChangeResult(0, 0, 0, false, true);
            }

            // Phase 2 裁决：防御/减伤/Buff 计算（HP 变更链路的唯一裁决点）。
            // 设计约束：CombatGrain 只做命中结算（闪避/暴击/格挡/五行攻击与克制），
            // 不再应用防御减免——防御/减伤/Buff 统一在此处按 DamageType 裁决，避免双重减免。
            var actualDelta = hpDelta;
            if (actualDelta < 0 && damageType != Horizon.Orleans.Interface.World.DamageType.True)
            {
                // 五行权威减免（ElementalDamageResolver 单点口径）：
                // 有效防御 = max(0, 通用防御 + 守方命中行五行防御(已高者计) - 攻方破防(已高者计))，
                // 曲线 eff/(eff+K)，K 随等级增长（Lv1 155 / Lv300 1650）——
                // 固定 K=100 在新量纲下会让 Lv300 减伤 94%，高等级角色直接无敌。
                var profile = await GetCombatProfileAsync();
                var sources = new List<CombatContribution>(profile.Sources)
                {
                    CombatContribution.FromVectors(CombatSourceType.Buff,
                        ElementStatVector.Zero, defenderBuffDefense, ElementStatVector.Zero),
                };
                var defense = CombatProfile.Aggregate(sources, profile.Affinity).Defense;

                float mitigated = -ElementalDamageResolver.Mitigate(
                    -actualDelta, profile.BaseDefense, defense, attackerPenetration, attackElement,
                    AttributeDerivation.DefenseCurveConstantFor(info.Level));

                // 减伤 Buff 叠加（0~1）。
                if (info.DamageReduction > 0)
                    mitigated *= (1 - info.DamageReduction);

                actualDelta = (int)Math.Round(mitigated);

                // 完全抵抗/免疫：减免后无实际伤害，HP 不变。
                if (actualDelta == 0)
                {
                    _logger.LogInformation(
                        "CharacterGrain {CharacterId}: 伤害被完全抵抗（来源={SourceId}，类型={DamageType}）。",
                        CharacterId, sourceId, damageType);
                    return new HpChangeResult(0, (int)info.CurrentHealth, (int)info.MaxHealth, false, true);
                }
            }

            var currentHp = (int)info.CurrentHealth;
            var maxHp = (int)info.MaxHealth;

            // 治疗不超过上限
            if (actualDelta > 0)
            {
                currentHp = Math.Min(currentHp + actualDelta, maxHp);
                actualDelta = currentHp - (int)info.CurrentHealth;
            }
            else
            {
                currentHp = Math.Max(currentHp + actualDelta, 0);
                actualDelta = currentHp - (int)info.CurrentHealth;
            }

            var isDead = currentHp <= 0;
            info.CurrentHealth = currentHp;
            info.IsAlive = !isDead;

            if (isDead)
            {
                info.DeathCount++;
                _logger.LogInformation(
                    "CharacterGrain {CharacterId}: 角色死亡（来源={SourceId}，类型={DamageType}）。",
                    CharacterId, sourceId, damageType);
            }

            await _characterState.WriteStateAsync();

            // 将新 HP 推送到 ZoneShard 广播缓存。
            if (_currentZoneShardId != 0)
            {
                try
                {
                    var zoneShard = GrainFactory.GetGrain<IZoneShardGrain>(_currentZoneShardId);
                    await zoneShard.UpdateCharacterAttributesAsync(
                        CharacterId,
                        hp: currentHp,
                        maxHp: maxHp,
                        stateBits: isDead ? 1u : 0u
                    );
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex,
                        "CharacterGrain {CharacterId}: HP 变更后推送到 ZoneShard={ZoneShardId} 失败。",
                        CharacterId, _currentZoneShardId);
                }
            }

            return new HpChangeResult(actualDelta, currentHp, maxHp, isDead, false);
        }

        #endregion

        #region 底部技能盘（热键栏）持久化

        /// <summary>技能盘几何（与客户端 <c>SkillWheelViewModel.RowCount/SlotsPerRow</c> 同值）。</summary>
        private const int HotbarRowCount = 6;
        private const int HotbarSlotsPerRow = 10;
        private const int HotbarSlotCount = HotbarRowCount * HotbarSlotsPerRow;

        /// <summary>绑定类型（与客户端 <c>HotbarSlotKind</c> 同值）。</summary>
        private const int HotbarKindSkill = 1;
        private const int HotbarKindItem = 2;

        /// <inheritdoc />
        public Task<HotkeyConfigMessage> GetHotkeyConfigAsync()
        {
            var state = _characterState.State;
            if (state == null)
            {
                return Task.FromResult(new HotkeyConfigMessage
                {
                    CharacterId = CharacterId,
                    Success = false,
                    Message = "角色状态未加载",
                    SnapshotRequest = true,
                });
            }

            return Task.FromResult(new HotkeyConfigMessage
            {
                CharacterId = CharacterId,
                Success = true,
                Message = string.Empty,
                SnapshotRequest = true,
                Bindings = CloneHotbar(state.HotbarBindings),
            });
        }

        /// <inheritdoc />
        public async Task<HotkeyConfigMessage> SaveHotkeyConfigAsync(List<HotkeyBinding> bindings)
        {
            var state = _characterState.State;
            if (state == null)
            {
                return new HotkeyConfigMessage
                {
                    CharacterId = CharacterId,
                    Success = false,
                    Message = "角色状态未加载",
                };
            }

            var normalized = NormalizeHotbar(bindings);
            state.HotbarBindings = normalized;
            await _characterState.WriteStateAsync();

            _logger.LogInformation(
                "技能盘绑定已保存: CharacterId={CharacterId}, 非空格数={Count}（提交 {Submitted}）",
                CharacterId, normalized.Count, bindings?.Count ?? 0);

            return new HotkeyConfigMessage
            {
                CharacterId = CharacterId,
                Success = true,
                Message = $"已保存 {normalized.Count} 个绑定",
                Bindings = CloneHotbar(normalized),
            };
        }

        /// <summary>
        /// 归一化客户端提交的全量快照：丢弃越界/重复格位、推断缺失的类型、
        /// 同一技能只保留最靠前的一格（与客户端"一个技能只占一个槽"同一口径）。
        /// <para>
        /// 不做"非法就整包拒绝"：绑定是展示/操作偏好，服务端把它夹到合法形状比让玩家整个栏位清零更合理；
        /// 归一回执照实返回，客户端可据此对齐。
        /// </para>
        /// </summary>
        private static List<HotkeyBinding> NormalizeHotbar(List<HotkeyBinding>? bindings)
        {
            var result = new List<HotkeyBinding>();
            if (bindings == null) return result;

            var usedSlots = new HashSet<int>();
            var usedSkills = new HashSet<int>();

            foreach (var b in bindings.OrderBy(x => x?.SlotIndex ?? int.MaxValue))
            {
                if (b == null) continue;
                if (b.SlotIndex < 0 || b.SlotIndex >= HotbarSlotCount) continue;
                if (!usedSlots.Add(b.SlotIndex)) continue;

                int kind = b.Kind;
                if (kind != HotbarKindSkill && kind != HotbarKindItem)
                {
                    kind = b.SkillId > 0 ? HotbarKindSkill
                        : (b.ItemInstanceId > 0 || b.ItemTemplateId > 0) ? HotbarKindItem
                        : 0;
                }

                if (kind == HotbarKindSkill)
                {
                    if (b.SkillId <= 0 || !usedSkills.Add(b.SkillId)) continue;
                    result.Add(new HotkeyBinding
                    {
                        SlotIndex = b.SlotIndex,
                        Kind = HotbarKindSkill,
                        SkillId = b.SkillId,
                        KeyName = ClampText(b.KeyName, 16),
                        Name = ClampText(b.Name, 32),
                        Glyph = ClampText(b.Glyph, 8),
                    });
                }
                else if (kind == HotbarKindItem)
                {
                    if (b.ItemInstanceId <= 0 && b.ItemTemplateId <= 0) continue;
                    result.Add(new HotkeyBinding
                    {
                        SlotIndex = b.SlotIndex,
                        Kind = HotbarKindItem,
                        ItemInstanceId = b.ItemInstanceId,
                        ItemTemplateId = b.ItemTemplateId,
                        KeyName = ClampText(b.KeyName, 16),
                        Name = ClampText(b.Name, 32),
                        Glyph = ClampText(b.Glyph, 8),
                    });
                }
            }

            return result;
        }

        private static List<HotkeyBinding> CloneHotbar(List<HotkeyBinding>? source)
        {
            var copy = new List<HotkeyBinding>();
            if (source == null) return copy;

            foreach (var b in source)
            {
                if (b == null) continue;
                copy.Add(new HotkeyBinding
                {
                    SlotIndex = b.SlotIndex,
                    Kind = b.Kind,
                    SkillId = b.SkillId,
                    ItemInstanceId = b.ItemInstanceId,
                    ItemTemplateId = b.ItemTemplateId,
                    KeyName = b.KeyName ?? string.Empty,
                    Name = b.Name ?? string.Empty,
                    Glyph = b.Glyph ?? string.Empty,
                });
            }

            return copy;
        }

        private static string ClampText(string? text, int max)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            return text!.Length <= max ? text : text.Substring(0, max);
        }

        private static readonly JsonSerializerOptions PlayerSettingsJsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
        };

        /// <inheritdoc />
        public async Task<PlayerSettingsSyncMessage> GetPlayerSettingsAsync()
        {
            var owner = await ResolvePlayerSettingsOwnerAsync();
            var response = new PlayerSettingsSyncMessage
            {
                CharacterId = (ulong)CharacterId,
                SnapshotRequest = true,
                Success = owner.Ok,
                Message = owner.Message,
                Settings = owner.Settings ?? new PlayerSettingsData(),
                Account = owner.Account ?? new PlayerSettingsAccountInfo
                {
                    CharacterId = (ulong)CharacterId,
                },
            };
            return response;
        }

        /// <inheritdoc />
        public async Task<PlayerSettingsSyncMessage> SavePlayerSettingsAsync(PlayerSettingsData settings)
        {
            var owner = await ResolvePlayerSettingsOwnerAsync();
            if (!owner.Ok || owner.User == null)
            {
                return new PlayerSettingsSyncMessage
                {
                    CharacterId = (ulong)CharacterId,
                    Success = false,
                    Message = owner.Message,
                    Settings = owner.Settings ?? new PlayerSettingsData(),
                    Account = owner.Account ?? new PlayerSettingsAccountInfo
                    {
                        CharacterId = (ulong)CharacterId,
                    },
                };
            }

            var normalized = PlayerSettingsNormalizer.Normalize(settings);
            owner.User.GameSettings = new[] { JsonSerializer.Serialize(normalized, PlayerSettingsJsonOptions) };
            await _gameUserContext.UpdateAsync(owner.User, owner.User.Id);

            _logger.LogInformation("账号游戏设置已保存: CharacterId={CharacterId}, UserId={UserId}",
                CharacterId, owner.User.Id);

            return new PlayerSettingsSyncMessage
            {
                CharacterId = (ulong)CharacterId,
                Success = true,
                Message = "设置已保存",
                Settings = normalized,
                Account = owner.Account!,
            };
        }

        private async Task<(bool Ok, string Message, UserEntity? User, PlayerSettingsData? Settings,
            PlayerSettingsAccountInfo? Account)> ResolvePlayerSettingsOwnerAsync()
        {
            var character = await _gameCharacterContext.QueryFirstOrDefaultAsync(c => c.Id == (long)CharacterId);
            if (character == null || character.GameUserId <= 0)
                return (false, "角色档案不存在", null, null, null);

            var user = await _gameUserContext.QueryFirstOrDefaultAsync(
                u => u.Id == character.GameUserId && !u.IsDeleted && u.IsValid);
            if (user == null)
                return (false, "账号不存在或已被禁用", null, null, null);

            var account = new PlayerSettingsAccountInfo
            {
                CharacterId = (ulong)CharacterId,
                CharacterName = character.CharacterName ?? string.Empty,
                UserId = user.Id,
                ServerId = user.ServerId,
                PhoneBound = !string.IsNullOrWhiteSpace(user.Phone),
                EmailBound = !string.IsNullOrWhiteSpace(user.Email),
            };

            var settings = new PlayerSettingsData();
            if (user.GameSettings != null)
            {
                foreach (var payload in user.GameSettings)
                {
                    if (string.IsNullOrWhiteSpace(payload)) continue;
                    try
                    {
                        settings = JsonSerializer.Deserialize<PlayerSettingsData>(payload, PlayerSettingsJsonOptions)
                                   ?? new PlayerSettingsData();
                        break;
                    }
                    catch (JsonException ex)
                    {
                        _logger.LogWarning(ex, "账号游戏设置 JSON 损坏，回退默认值: UserId={UserId}", user.Id);
                    }
                }
            }

            return (true, string.Empty, user, PlayerSettingsNormalizer.Normalize(settings), account);
        }

        #endregion

        #region 角色位置缓存

        /// <inheritdoc />
/// <inheritdoc />
        public async Task<Horizon.Game.Message.Network.UpdateCharacterAppearanceResponse> UpdateAppearanceAsync(
            Horizon.Game.Message.Network.MetaHumanLookPayload look)
        {
            var response = new Horizon.Game.Message.Network.UpdateCharacterAppearanceResponse();
            var state = _characterState.State;
            if (state == null)
            {
                response.Error = "角色状态未加载";
                return response;
            }

            // 三道闸，顺序即优先级；每一条都报得出「为什么被拒」，不静默吞。
            // 每条拒绝门都带回「库里现在到底是哪一份」——客户端拿到拒绝后要能判断是自己算错、
            // 被截断，还是撞上了封存；只有一条门带这组字段时，其余分支上的客户端只能靠猜。
            if (look == null || look.Blob == null || look.Blob.Length == 0)
            {
                response.Error = "外观数据为空";
                FillStoredReceipt(response, state.MetaHumanLook, state.MetaHumanLookRevision);
                return response;
            }

            const int MaxBlobBytes = 256 * 1024;
            if (look.Blob.Length > MaxBlobBytes)
            {
                response.Error = $"外观超出上限：{look.Blob.Length} > {MaxBlobBytes} 字节";
                FillStoredReceipt(response, state.MetaHumanLook, state.MetaHumanLookRevision);
                return response;
            }

            // 校验和由服务端按同一算法**另算一遍**再比：客户端自述的数只能证明它想让我存什么。
            var recomputed = Horizon.Game.Message.Network.MetaHumanLookBlobHash.Compute(look.Blob);
            if (recomputed != look.BlobChecksum)
            {
                response.Error = $"校验和不符（服务端 {recomputed}，随包 {look.BlobChecksum}）";
                FillStoredReceipt(response, state.MetaHumanLook, state.MetaHumanLookRevision);
                return response;
            }

            // 封存判定不信热缓存单独一份：Redis 被清或 LRU 淘汰后 state.MetaHumanLook 会是 null，
            // 只看状态就等于「清一次缓存便能把已发布的脸改回去」，与 SQL 那列承诺的「发布后永久生效」相反。
            // GetAppearanceAsync 补水读的正是同一列，两处必须同一个口径。
            // 状态里已经写着已发布时无需查库；否则把行读出来（成功路径本来也要它，不额外多一次查询）。
            var stored = state.MetaHumanLook;
            var sealedByState = stored != null && stored.Published;
            Horizon.Model.GameModel.CharacterEntity? row = null;
            if (!sealedByState)
            {
                try
                {
                    row = await _gameCharacterContext.QueryFirstOrDefaultAsync(x => x.Id == (long)CharacterId);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "CharacterGrain {CharacterId} 读取角色行以判定发布封存失败", CharacterId);
                }
            }

            var sealedByRow = stored == null && row != null && row.MetaHumanPublished;
            if (sealedByState || sealedByRow)
            {
                response.Error = "该角色外观已发布，服务端拒绝再改";
                response.AppearanceSealed = true;
                // 库里那份在哪：状态被清空时只能从行里报，报 0 会让客户端以为「从没存过」而重建一份。
                response.StoredChecksum = stored != null
                    ? stored.BlobChecksum
                    : unchecked((uint)(row?.MetaHumanChecksum ?? 0));
                response.StoredRevision = stored != null
                    ? state.MetaHumanLookRevision
                    : (row?.MetaHumanRevision ?? 0);
                return response;
            }

            if (stored != null && !string.IsNullOrEmpty(stored.TemplateId) && stored.TemplateId != look.TemplateId)
            {
                // 换模板要让旧存档整体作废重建，按错位槽位解释旧 blob 是最阴的一类数据损坏
                response.Error = $"模板不一致（已存 {stored.TemplateId}，收到 {look.TemplateId}）";
                response.StoredChecksum = stored.BlobChecksum;
                response.StoredRevision = state.MetaHumanLookRevision;
                return response;
            }

            state.MetaHumanLook = look;
            state.MetaHumanLookRevision += 1;
            state.MetaHumanLookSavedUtc = DateTime.UtcNow;
            var newRevision = state.MetaHumanLookRevision;
            var savedUtc = state.MetaHumanLookSavedUtc;
            CharacterInfo? infoWithLook = state.CharacterInfo;
            if (infoWithLook != null)
            {
                // 让建角列表与进场直接带上外观，省一次往返
                infoWithLook.MetaHumanLook = look;
            }

            // 外观只在保存/发布时写一次，不像位置那样每帧写，所以这里直接 WriteState 是合适的。
            // 但热缓存那份键可能已经被外部清掉（手工删键、清库），此时手里这把 ETag 是旧的，
            // 直接写会抛 InconsistentStateException，把整条链路断在 SQL 落库之前——
            // 玩家上传的外观连一份权威副本都留不下。版本冲突要自愈，不许往上炸。
            await WriteStateWithConflictRecoveryAsync(fresh =>
            {
                fresh.MetaHumanLook = look;
                fresh.MetaHumanLookRevision = newRevision;
                fresh.MetaHumanLookSavedUtc = savedUtc;
                if (fresh.CharacterInfo == null && infoWithLook != null)
                {
                    fresh.CharacterInfo = infoWithLook;
                }
                else if (fresh.CharacterInfo != null)
                {
                    fresh.CharacterInfo.MetaHumanLook = look;
                }
            });

            // 权威副本必须进 SQL：GameStore 其实是 Redis grain storage，Redis 被清或被淘汰时，
            // 「发布后永久生效」就只能靠这一列兜住（与位置双轨持久化同一个道理）。
            try
            {
                // 封存判定那一步已经把行读出来了，这里复用同一份，不再查第二次
                var entity = row ?? await _gameCharacterContext.QueryFirstOrDefaultAsync(x => x.Id == (long)CharacterId);
                if (entity != null)
                {
                    entity.MetaHumanLook = look.Blob;
                    entity.MetaHumanTemplateId = look.TemplateId;
                    entity.MetaHumanChecksum = unchecked((int)recomputed);
                    entity.MetaHumanRevision = newRevision;
                    entity.MetaHumanPublished = look.Published;
                    await _gameCharacterContext.UpdateAsync(entity, entity.Id);
                }
                else
                {
                    // 状态存住了不等于永久存住了：Redis 被淘汰后这一格才是"发布后不可回溯"的唯一凭据。
                    // 光记日志会让客户端以为一切正常（真集群那轮对不存在的角色也全绿就是这么来的）。
                    response.AuthorityCopyMissing = true;

                    _logger.LogWarning("CharacterGrain {CharacterId} 外观已进 grain 状态但找不到角色实体，SQL 侧未落库", CharacterId);
                }
            }
            catch (Exception ex)
            {
                // 落库失败要说出来：状态里存住了不等于永久存住了
                _logger.LogError(ex, "CharacterGrain {CharacterId} 外观写入 SQL 失败", CharacterId);
            }

            response.Success = true;
            response.StoredChecksum = recomputed;
            response.StoredRevision = newRevision;
            return response;
        }

        /// <summary>
        /// 写 grain 状态：遇到「热缓存那份已被外部清除或被别人改过」的版本冲突时自愈一次——
        /// 重新读回（换回一把有效的 ETag）、把要写的字段重新贴上去、再写一次。
        /// 仍然失败只记日志不外抛：调用方后面还要单独写 SQL 权威副本，让缓存写打断整条保存链路，
        /// 等于玩家这次上传的外观哪里都没留下。
        /// </summary>
        private async Task WriteStateWithConflictRecoveryAsync(Action<CharacterState> reapply)
        {
            try
            {
                await _characterState.WriteStateAsync();
                return;
            }
            catch (InconsistentStateException ex)
            {
                _logger.LogWarning(ex,
                    "CharacterGrain {CharacterId} 写状态版本冲突（热缓存那份已不在或已改写），重新读回后重试一次",
                    CharacterId);
            }

            try
            {
                await _characterState.ReadStateAsync();
                var fresh = _characterState.State;
                if (fresh == null)
                {
                    fresh = new CharacterState();
                    _characterState.State = fresh;
                }

                reapply(fresh);
                await _characterState.WriteStateAsync();
                _logger.LogInformation("CharacterGrain {CharacterId} 状态写在冲突恢复后成功", CharacterId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "CharacterGrain {CharacterId} 状态写重试仍失败，grain 热缓存未更新（SQL 权威副本仍会单独写入）",
                    CharacterId);
            }
        }

        /// <summary>
        /// 拒绝回执统一带上「库里现在到底是哪一份」。每条拒绝门都填这组字段，客户端才能不问协议就分清
        /// 「被封存」「包自己坏了」「库里根本没有存档」——只有一条门填了时，其余分支上回执全 0 只能靠猜。
        /// </summary>
        private static void FillStoredReceipt(
            Horizon.Game.Message.Network.UpdateCharacterAppearanceResponse response,
            Horizon.Game.Message.Network.MetaHumanLookPayload? stored,
            int revision)
        {
            if (stored != null)
            {
                response.StoredChecksum = stored.BlobChecksum;
                response.StoredRevision = revision;
            }
        }

        /// <inheritdoc />
        public async Task<Horizon.Game.Message.Network.MetaHumanLookPayload> GetAppearanceAsync()
        {
            var stored = _characterState.State?.MetaHumanLook;
            if (stored != null && stored.Blob != null && stored.Blob.Length > 0)
            {
                return stored;
            }

            // Redis 里的状态可能已经没了（清库/LRU 淘汰）：从 SQL 的权威副本补水，
            // 而不是让玩家看到默认脸却查不出原因。
            try
            {
                var entity = await _gameCharacterContext.QueryFirstOrDefaultAsync(x => x.Id == (long)CharacterId);
                if (entity == null || entity.MetaHumanLook == null || entity.MetaHumanLook.Length == 0)
                {
                    return stored;
                }

                var restored = new Horizon.Game.Message.Network.MetaHumanLookPayload
                {
                    TemplateId = entity.MetaHumanTemplateId,
                    Blob = entity.MetaHumanLook,
                    // 库里这两列是可空的：没写过就是 NULL，不能当 0 之外的值读。
                    BlobChecksum = unchecked((uint)(entity.MetaHumanChecksum ?? 0)),
                    Published = entity.MetaHumanPublished,
                };

                // 补水也要自校验：库里那把校验和与自己另算的必须一致，否则说明行被截断或写坏
                if (Horizon.Game.Message.Network.MetaHumanLookBlobHash.Compute(restored.Blob) != restored.BlobChecksum)
                {
                    _logger.LogWarning("CharacterGrain {CharacterId} 从 SQL 补回的外观校验和不符，按无外观处理", CharacterId);
                    return stored;
                }

                var state = _characterState.State;
                if (state != null)
                {
                    state.MetaHumanLook = restored;
                    state.MetaHumanLookRevision = entity.MetaHumanRevision ?? 0;
                    if (state.CharacterInfo != null)
                    {
                        state.CharacterInfo.MetaHumanLook = restored;
                    }
                    await _characterState.WriteStateAsync();
                }

                _logger.LogInformation("CharacterGrain {CharacterId} 外观已从 SQL 补回（revision={Revision}）",
                    CharacterId, entity.MetaHumanRevision);
                return restored;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "CharacterGrain {CharacterId} 从 SQL 读外观失败", CharacterId);
                return stored;
            }
        }

        /// <inheritdoc />
        public async Task<bool> IsAppearancePublishedAsync()
        {
            var stored = _characterState.State?.MetaHumanLook;
            if (stored != null)
            {
                return stored.Published;
            }
            // 状态里没有那份（清缓存/LRU 淘汰）时不能答"未发布"：写路径已经回看 SQL 那列，
            // 读路径若还只看缓存，客户端会拿到"没封存"的答复而把回溯入口点亮，再写时才被拒——
            // 同一个事实在两个方法上给出两个答案，比一律答已发布更难查。
            try
            {
                var entity = await _gameCharacterContext.QueryFirstOrDefaultAsync(x => x.Id == (long)CharacterId);
                return entity != null && entity.MetaHumanPublished;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "CharacterGrain {CharacterId} 从 SQL 判定发布状态失败", CharacterId);
                return false;
            }
        }

        /// <summary>
        /// 本激活期内是否已收到过客户端自身的位置上报（客户端权威 = true）。
        /// <para>
        /// 一旦置位，<see cref="UpdateLastPositionAsync"/>（DS 快照写回）在本 grain 实例的整个
        /// 生命周期内一律丢弃。**不用时间窗口**：曾用 30 秒窗口，但 DS 的快照写回是每 3 秒一次的
        /// 常驻通道，客户端退场 30 秒后照旧把存档盖掉（实测 11:26 退场值 ECS(-127.9,-104.5,30.1)
        /// 被 DS 的 (-33.41,-18.81,10.18) 覆盖，下次登录就落回 DS 认为的那个点）。
        /// 玩家实体的 DS 模拟位置与客户端本地预测本就相差数十米，它永远不该成为存档来源。
        /// 关闭粒激活后自然归零，不影响"从未有客户端上报"的角色（如脚本 bot / 旧版客户端）。
        /// </para>
        /// </summary>
        private bool _clientPositionAuthoritative;

        public async Task UpdateLastPositionAsync(float x, float y, float z, float yaw)
        {
            // DS 快照写回（DsPositionWritebackService / ZoneShardGrain 定期归档）：仅作兜底。
            // 客户端一旦上报过，存档就以客户端为准，这里直接丢弃。
            if (_clientPositionAuthoritative)
            {
                return;
            }

            await ApplyPositionAsync(x, y, z, yaw).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task UpdateLastPositionFromClientAsync(float x, float y, float z, float yaw)
        {
            _clientPositionAuthoritative = true;
            await ApplyPositionAsync(x, y, z, yaw).ConfigureAwait(false);
        }

        /// <summary>真正落库（内存缓存 + Redis 热缓存）。</summary>
        private async Task ApplyPositionAsync(float x, float y, float z, float yaw)
        {
            var state = _characterState.State;

            // 内存缓存只是"Redis 不可用时的降级兜底"，State 未就绪就跳过它，
            // 但**不能**因此跳过 Redis 写入（原实现 `if (state == null) return;` 会静默丢位置，
            // 而调用方——包括落库日志——都以为写成功了）。Redis 才是位置的权威存储。
            float effectiveYaw = yaw;
            if (state != null)
            {
                state.LastPositionX = x;
                state.LastPositionY = y;
                state.LastPositionZ = z;
                // yaw 传 NaN 表示"调用方不掌握朝向"（客户端位置包里没有朝向字段），保留原值，
                // 避免把朝向重置成 0 让角色下次登录面朝正北。
                if (!float.IsNaN(yaw))
                {
                    state.LastYaw = yaw;
                }
                effectiveYaw = state.LastYaw;
                state.LastPositionUpdateUtc = DateTime.UtcNow;
            }
            if (float.IsNaN(effectiveYaw))
            {
                effectiveYaw = 0f;
            }

            // 写入 Redis 永久存储（双轨制：不再调用 WriteStateAsync 持久化整个 CharacterState）
            // CharacterState 含 CharacterInfo 大对象，每秒一次 WriteState 性能开销大且与业务数据写入争抢锁
            try
            {
                await _positionStore.SavePositionAsync((long)CharacterId, x, y, z, effectiveYaw);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "CharacterGrain {CharacterId} 位置写入 Redis 失败，降级为仅内存缓存", CharacterId);
            }
        }

        /// <inheritdoc />
        public async Task<(float X, float Y, float Z, float Yaw)?> GetLastPositionAsync()
        {
            // 优先从 Redis 读取（热缓存；24h 无更新会被归档服务清到 SQL）
            try
            {
                var redisPosition = await _positionStore.GetPositionAsync((long)CharacterId);
                if (redisPosition.HasValue)
                {
                    return redisPosition;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "CharacterGrain {CharacterId} 从 Redis 读取位置失败，降级到 SQL Server 归档", CharacterId);
            }

            // Redis 未命中：读 SQL Server 归档位置（CharacterPositionArchiveService 落库的 Flax Y-up 列），
            // 转回本方法约定的 ECS Z-up：ecsX=flaxX, ecsY=flaxZ, ecsZ=flaxY。
            // 全零视为"从未有位置数据"（新建角色默认出生点即 (0,0,0)），交给调用方回退握手坐标。
            try
            {
                var entity = await _gameCharacterContext.QueryFirstOrDefaultAsync(c => c.Id == (long)CharacterId);
                if (entity != null &&
                    (entity.PositionX != 0f || entity.PositionY != 0f || entity.PositionZ != 0f))
                {
                    _logger.LogInformation(
                        "CharacterGrain {CharacterId} Redis 未命中，从 SQL Server 归档恢复位置 Flax({PX:F2},{PY:F2},{PZ:F2})。",
                        CharacterId, entity.PositionX, entity.PositionY, entity.PositionZ);
                    return (entity.PositionX, entity.PositionZ, entity.PositionY, entity.Rotation);
                }
            }
            catch (Exception sqlEx)
            {
                _logger.LogWarning(sqlEx, "CharacterGrain {CharacterId} 读取 SQL Server 归档位置失败，降级到内存缓存", CharacterId);
            }

            // 降级：Redis 与 SQL 均无数据时，回退到内存缓存（CharacterState.LastPosition*）
            var state = _characterState.State;
            if (state == null || state.LastPositionUpdateUtc == default)
            {
                return null;
            }

            return (state.LastPositionX, state.LastPositionY, state.LastPositionZ, state.LastYaw);
        }

        // ===== 终局：道纹位与本命神通（C-ENDGAME-STATE@1）=====

        /// <summary>道纹层数上限：1 时序3 / 2 空间2 / 3 因果1 / 4 生死5 / 5 五行5 / 6 罡劲5；未知键不可累加。</summary>
        private static int MaxLayers(int markType) => markType switch
        {
            1 => 3,
            2 => 2,
            3 => 1,
            4 => 5,
            5 => 5,
            6 => 5,
            _ => 0,
        };

        public async Task AddDaoMarkLayerAsync(int markType, int delta)
        {
            var daoMarks = _characterState.State.DaoMarks ??= new DaoMarkState();
            int current = daoMarks.Layers.TryGetValue(markType, out var value) ? value : 0;
            daoMarks.Layers[markType] = Math.Clamp(current + delta, 0, MaxLayers(markType));
            // 层数变化即重算道纹组合并一并持久化（C-DAOWEN-COMBO@1）。
            await EvaluateCombosAsync();
        }

        public Task<DaoMarkState> GetDaoMarkStateAsync()
        {
            var daoMarks = _characterState.State.DaoMarks ??= new DaoMarkState();
            return Task.FromResult(daoMarks);
        }

        public async Task<bool> ChooseNatalArtAsync(int artId)
        {
            var natalArt = _characterState.State.NatalArt ??= new NatalArtState();
            if (natalArt.ArtId != 0)
                return false;

            natalArt.ArtId = artId;
            natalArt.Tier = 0;
            await _characterState.WriteStateAsync();
            return true;
        }

        public async Task<bool> AdvanceNatalArtAsync()
        {
            var natalArt = _characterState.State.NatalArt ??= new NatalArtState();
            if (natalArt.Tier >= 3)
                return false;

            natalArt.Tier += 1;
            await _characterState.WriteStateAsync();
            return true;
        }

        public Task<NatalArtState> GetNatalArtStateAsync()
        {
            var natalArt = _characterState.State.NatalArt ??= new NatalArtState();
            return Task.FromResult(natalArt);
        }

        // ===== 终局：法则技施放 / 道纹组合 / 渡劫状态机（C-LAWSKILL@1 / C-DAOWEN-COMBO@1 / C-TRIBULATION@1）=====

        public async Task<LawCastResult> TryCastLawSkillAsync(int lawId)
        {
            // lawId → 道纹键：1 时序 / 2 空间 / 3 因果 / 4→6 罡劲；阈值直接取该类道纹的层数上限。
            int markType = lawId switch { 1 => 1, 2 => 2, 3 => 3, 4 => 6, _ => 0 };
            if (markType == 0)
                return new LawCastResult { Success = false, Message = "未知法则技", LawId = lawId };

            var daoMarks = _characterState.State.DaoMarks ??= new DaoMarkState();
            int required = MaxLayers(markType);
            int current = daoMarks.Layers.TryGetValue(markType, out var value) ? value : 0;
            if (current < required)
                return new LawCastResult { Success = false, Message = "道纹未满", LawId = lawId };

            // 成功：因果（3）消耗 1 层，其余（时序/空间/罡劲）清零。
            daoMarks.Layers[markType] = markType == 3 ? Math.Max(0, current - 1) : 0;

            // 层数变化会改变道纹组合，重算并持久化。
            await EvaluateCombosAsync();

            return new LawCastResult
            {
                Success = true,
                Message = "法则技施放成功",
                LawId = lawId,
                EffectSeconds = LawEffectSeconds(lawId),
            };
        }

        /// <summary>法则技效果持续秒数（§5.4）：F-01 减速 5s / F-02 裂隙 3s / F-03 瞬时 / F-04 法相 10s。</summary>
        private static int LawEffectSeconds(int lawId) => lawId switch
        {
            1 => 5,
            2 => 3,
            3 => 0,
            4 => 10,
            _ => 0,
        };

        public async Task<IReadOnlyList<int>> EvaluateCombosAsync()
        {
            var daoMarks = _characterState.State.DaoMarks ??= new DaoMarkState();

            int Layer(int markType) => daoMarks.Layers.TryGetValue(markType, out var v) ? v : 0;

            int t1 = Layer(1), t2 = Layer(2), t3 = Layer(3), t4 = Layer(4), t5 = Layer(5), t6 = Layer(6);
            var combos = new List<int>();

            if (t1 >= 1 && t2 >= 1) combos.Add(6);                    // F-06 时序+空间
            if (t3 >= 1 && t4 >= 1) combos.Add(7);                    // F-07 因果+生死
            if (t5 >= 2) combos.Add(8);                               // F-08 五行+五行
            if (t1 >= 1 && t3 >= 1 && t2 >= 1) combos.Add(9);         // F-09 时序+因果+空间
            if (t4 >= 1 && t5 >= 2) combos.Add(10);                   // F-10 生死+五行+五行
            if (t1 >= MaxLayers(1) && t2 >= MaxLayers(2) && t3 >= MaxLayers(3)
                && t4 >= MaxLayers(4) && t5 >= MaxLayers(5) && t6 >= MaxLayers(6))
                combos.Add(11);                                       // F-11 全道纹满配

            daoMarks.ActiveCombos = combos;
            await _characterState.WriteStateAsync();
            return combos;
        }

        /// <summary>天劫各阶段时长（秒）：文档 §5.4 Boss 模板 45/60/60/90。</summary>
        private static int TribulationPhaseSeconds(int phase) => phase switch
        {
            1 => 45,
            2 => 60,
            3 => 60,
            4 => 90,
            _ => 30,
        };

        public async Task StartTribulationAsync(int bossId)
        {
            var tribulation = _characterState.State.Tribulation ??= new TribulationState();
            tribulation.BossId = bossId;
            tribulation.Phase = 0;
            tribulation.PhaseEndUtc = default;
            tribulation.WindowOpen = false;
            tribulation.WindowEndUtc = default;
            tribulation.Completed = false;
            await _characterState.WriteStateAsync();
        }

        public async Task<bool> AdvanceTribulationPhaseAsync()
        {
            var tribulation = _characterState.State.Tribulation ??= new TribulationState();
            var now = DateTime.UtcNow;

            if (tribulation.Phase < 5)
            {
                tribulation.Phase += 1;
                tribulation.PhaseEndUtc = now.AddSeconds(TribulationPhaseSeconds(tribulation.Phase));
                await _characterState.WriteStateAsync();
                return true;
            }

            // Phase 5：开启 10s 渡劫窗口（一次性，未完成时）。
            if (!tribulation.WindowOpen && !tribulation.Completed)
            {
                tribulation.WindowOpen = true;
                tribulation.WindowEndUtc = now.AddSeconds(10);
                await _characterState.WriteStateAsync();
                return true;
            }

            return false;
        }

        public async Task<bool> TriggerFinalBurstAsync()
        {
            var tribulation = _characterState.State.Tribulation ??= new TribulationState();
            var now = DateTime.UtcNow;

            if (!tribulation.WindowOpen)
                return false;
            if (tribulation.WindowEndUtc != default && now > tribulation.WindowEndUtc)
                return false;

            tribulation.Completed = true;
            tribulation.WindowOpen = false;
            await _characterState.WriteStateAsync();
            return true;
        }

        public Task<TribulationState> GetTribulationAsync()
        {
            var tribulation = _characterState.State.Tribulation ??= new TribulationState();
            return Task.FromResult(tribulation);
        }

        // ===== 终局：过渡事件状态机（T-01~T-05，C-TRANSITION-EVENT@1）=====

        /// <summary>
        /// 过渡事件等级门槛：T-01 内息觉醒 10（肉身期内触发），其余复用世代解锁等级 31/91/166/256。
        /// </summary>
        private static int TransitionLevelThreshold(int eventId) => eventId switch
        {
            1 => 10,
            2 => EraCatalog.UnlockLevel(SkillEra.Inner),
            3 => EraCatalog.UnlockLevel(SkillEra.Grandmaster),
            4 => EraCatalog.UnlockLevel(SkillEra.Xianxia),
            5 => EraCatalog.UnlockLevel(SkillEra.Immortal),
            _ => int.MaxValue,
        };

        public async Task<bool> TryTriggerTransitionAsync(int eventId)
        {
            if (eventId < 1 || eventId > 5)
                return false;

            var transition = _characterState.State.TransitionEvent ??= new TransitionEventState();
            transition.Completed ??= new HashSet<int>();

            // 触发门：未完成过、等级达标、前一事件已完成（T-01 无前置）。
            if (transition.Completed.Contains(eventId))
                return false;
            if (eventId > 1 && !transition.Completed.Contains(eventId - 1))
                return false;

            int level = _characterState.State.CharacterInfo?.Level ?? 0;
            if (level < TransitionLevelThreshold(eventId))
                return false;

            transition.CurrentEventId = eventId;
            transition.Phase = 1;
            await _characterState.WriteStateAsync();
            return true;
        }

        public async Task<bool> CompleteTransitionAsync(int eventId, bool success)
        {
            var transition = _characterState.State.TransitionEvent ??= new TransitionEventState();
            transition.Completed ??= new HashSet<int>();

            // 只结算当前进行中的事件；成功记入已完成，失败只清进行中（失败保护：不扣境界/资源/已完成）。
            if (transition.CurrentEventId != eventId)
                return false;

            if (success)
                transition.Completed.Add(eventId);

            transition.CurrentEventId = 0;
            await _characterState.WriteStateAsync();
            return true;
        }

        public Task<TransitionEventState> GetTransitionAsync()
        {
            var transition = _characterState.State.TransitionEvent ??= new TransitionEventState();
            transition.Completed ??= new HashSet<int>();
            return Task.FromResult(transition);
        }

        #endregion
    }
}