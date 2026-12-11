using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Horizon.Game.Core.Map;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Horizon.Strategy.Storage.Redis
{
    /// <summary>
    /// 角色"已探索区域"集合的 Redis 存储（小地图迷雾的服务端真相）。
    /// <para>
    /// Key: <c>character:explored:{characterId}:{level}</c> → Set，member = 区域号（十进制字符串）。
    /// 永久保存（无 TTL）：探索是玩家资产的"记忆"，换网关、重启服务都不该忘。
    /// </para>
    /// <para>
    /// 用 Set 而不是 Hash：这里只需要"有没有"与"新增了几个"，SADD 天然幂等并返回新增数，
    /// 不需要先读后写（先读后写在多端同时上报时会互相覆盖）。
    /// </para>
    /// </summary>
    public class RedisRegionExplorationStore : IRegionExplorationStore
    {
        /// <summary>Key 前缀（与 <c>character:mapmarkers:</c> 同一命名空间风格）。</summary>
        private const string KeyPrefix = "character:explored:";

        /// <summary>
        /// 单角色单层上限。L12 一格 ≈ 1.5 km，两万格 ≈ 走遍 6.7 万 km²，
        /// 远超正常探索量；设上限只为防"上报洪水把 Redis 写爆"。
        /// </summary>
        private const int MaxExplored = 20000;

        /// <summary>单次请求最多接受的区域号数量（网关侧处理器也会按它裁剪）。</summary>
        private const int MaxBatchPerRequest = 512;

        private readonly RedisConnection _redisConnection;
        private readonly int _defaultDb;
        private readonly ILogger<RedisRegionExplorationStore>? _logger;

        public RedisRegionExplorationStore(
            RedisConnection redisConnection,
            ILogger<RedisRegionExplorationStore>? logger = null,
            int defaultDb = -1)
        {
            _redisConnection = redisConnection ?? throw new ArgumentNullException(nameof(redisConnection));
            _logger = logger;
            _defaultDb = defaultDb;
        }

        /// <inheritdoc />
        public int MaxExploredPerCharacter => MaxExplored;

        /// <inheritdoc />
        public async Task<IReadOnlyList<long>> GetExploredAsync(long characterId, int level)
        {
            if (characterId <= 0 || level < 0) return Array.Empty<long>();

            try
            {
                var database = await _redisConnection.GetDatabaseAsync(_defaultDb);
                var members = await database.SetMembersAsync(BuildKey(characterId, level));
                if (members.Length == 0) return Array.Empty<long>();

                var result = new List<long>(members.Length);
                foreach (var member in members)
                {
                    // 坏数据（人工改坏/旧格式）跳过：一条脏记录不该让这个角色的迷雾整片失效。
                    if (long.TryParse(member.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)
                        && id >= 0)
                    {
                        result.Add(id);
                    }
                }

                return result;
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Redis GetExploredAsync 失败（CharacterId={CharacterId}, Level={Level}），降级为空",
                    characterId, level);
                return Array.Empty<long>();
            }
        }

        /// <inheritdoc />
        public async Task<(int Added, bool AtCapacity)> MarkExploredAsync(long characterId, int level,
            IReadOnlyList<long> regionIds)
        {
            if (characterId <= 0 || level < 0 || regionIds == null || regionIds.Count == 0)
                return (0, false);

            try
            {
                var database = await _redisConnection.GetDatabaseAsync(_defaultDb);
                var key = BuildKey(characterId, level);

                var existing = await database.SetLengthAsync(key);
                if (existing >= MaxExplored)
                {
                    return (0, true);
                }

                // 去重 + 裁到单次上限 + 丢非法号（负数在 Set 里无法与合法号区分，进不去）。
                var members = new List<RedisValue>(Math.Min(regionIds.Count, MaxBatchPerRequest));
                var seen = new HashSet<long>();
                foreach (var id in regionIds)
                {
                    if (id < 0 || !seen.Add(id)) continue;
                    members.Add(id.ToString(CultureInfo.InvariantCulture));
                    if (members.Count >= MaxBatchPerRequest) break;
                }

                if (members.Count == 0) return (0, existing >= MaxExplored);

                long added = await database.SetAddAsync(key, members.ToArray());
                long total = existing + added;

                if (total > MaxExplored)
                {
                    // 超上限：把这一批新增的全部撤回（Set 无法部分回滚，撤回整批比留下一个"半满"更好解释）。
                    await database.SetRemoveAsync(key, members.ToArray());
                    _logger?.LogWarning(
                        "探索记录超上限，已拒绝本次上报。CharacterId={CharacterId}, Level={Level}, Existing={Existing}, Requested={Requested}",
                        characterId, level, existing, members.Count);
                    return (0, true);
                }

                if (added > 0)
                {
                    _logger?.LogDebug("探索记录已更新。CharacterId={CharacterId}, Level={Level}, Added={Added}, Total={Total}",
                        characterId, level, added, total);
                }

                return ((int)added, total >= MaxExplored);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Redis MarkExploredAsync 失败（CharacterId={CharacterId}, Level={Level}）",
                    characterId, level);
                return (0, false);
            }
        }

        private static string BuildKey(long characterId, int level) =>
            KeyPrefix + characterId.ToString(CultureInfo.InvariantCulture) + ":" +
            level.ToString(CultureInfo.InvariantCulture);
    }
}
