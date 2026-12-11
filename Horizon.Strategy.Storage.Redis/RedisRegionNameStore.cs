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
    /// 区域名目录的 Redis 存储。
    /// <para>
    /// Key: <c>planet:regionnames</c> → Hash，field = 区域号（十进制字符串），value = 地名。
    /// 全局共享、永久保存（不设 TTL）：地名是内容，删掉就退回生成名，不是玩家数据。
    /// </para>
    /// <para>
    /// 用 Hash 而不是每个区域一个 Key：区域名是"几百到几万条的小字典"，
    /// Hash 的批量读（HMGET）一次往返就够；逐 Key 读会把一个界面的请求放大成 N 次 RTT。
    /// </para>
    /// </summary>
    public class RedisRegionNameStore : IRegionNameStore
    {
        /// <summary>目录键（与 <c>character:*</c> 区分开：它不是角色数据）。</summary>
        private const string Key = "planet:regionnames";

        /// <summary>地名最大长度（服务端裁剪；超长会在地图标签上溢出）。</summary>
        private const int MaxNameLength = 16;

        private readonly RedisConnection _redisConnection;
        private readonly int _defaultDb;
        private readonly ILogger<RedisRegionNameStore>? _logger;

        public RedisRegionNameStore(
            RedisConnection redisConnection,
            ILogger<RedisRegionNameStore>? logger = null,
            int defaultDb = -1)
        {
            _redisConnection = redisConnection ?? throw new ArgumentNullException(nameof(redisConnection));
            _logger = logger;
            _defaultDb = defaultDb;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyDictionary<long, string>> GetNamesAsync(IReadOnlyList<long> regionIds)
        {
            var result = new Dictionary<long, string>();
            if (regionIds == null || regionIds.Count == 0) return result;

            try
            {
                var database = await _redisConnection.GetDatabaseAsync(_defaultDb);

                // 去重并清掉非法号：非法号进不了 HMGET 的下标映射，掺进来会让结果与入参错位。
                var distinct = new List<long>(regionIds.Count);
                var seen = new HashSet<long>();
                foreach (var id in regionIds)
                {
                    if (id < 0 || !seen.Add(id)) continue;
                    distinct.Add(id);
                }
                if (distinct.Count == 0) return result;

                var fields = distinct.Select(ToField).ToArray();
                var values = await database.HashGetAsync(Key, fields);

                for (int i = 0; i < distinct.Count && i < values.Length; i++)
                {
                    var value = values[i];
                    if (!value.HasValue) continue;   // 未命名：交给调用方用生成器补
                    var name = value.ToString();
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    result[distinct[i]] = name;
                }

                return result;
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Redis GetNamesAsync 失败（{Count} 个区域号），降级为空", regionIds.Count);
                return result;
            }
        }

        /// <inheritdoc />
        public async Task<bool> SetNameAsync(long regionId, string name)
        {
            if (regionId < 0) return false;

            var trimmed = (name ?? string.Empty).Trim();
            if (trimmed.Length == 0) return false;
            if (trimmed.Length > MaxNameLength) trimmed = trimmed.Substring(0, MaxNameLength);

            try
            {
                var database = await _redisConnection.GetDatabaseAsync(_defaultDb);
                await database.HashSetAsync(Key, ToField(regionId), trimmed);
                _logger?.LogInformation("区域名已写入。RegionId={RegionId}, Name={Name}", regionId, trimmed);
                return true;
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Redis SetNameAsync 失败（RegionId={RegionId}）", regionId);
                return false;
            }
        }

        /// <inheritdoc />
        public async Task<int> SetNamesAsync(IReadOnlyList<KeyValuePair<long, string>> names)
        {
            if (names == null || names.Count == 0) return 0;

            try
            {
                var database = await _redisConnection.GetDatabaseAsync(_defaultDb);

                var entries = new List<HashEntry>(names.Count);
                var seen = new HashSet<long>();
                foreach (var pair in names)
                {
                    if (pair.Key < 0 || !seen.Add(pair.Key)) continue;
                    var name = (pair.Value ?? string.Empty).Trim();
                    if (name.Length == 0) continue;
                    if (name.Length > MaxNameLength) name = name.Substring(0, MaxNameLength);
                    entries.Add(new HashEntry(ToField(pair.Key), name));
                }

                if (entries.Count == 0) return 0;

                await database.HashSetAsync(Key, entries.ToArray());
                return entries.Count;
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Redis SetNamesAsync 失败（{Count} 条）", names.Count);
                return 0;
            }
        }

        private static RedisValue ToField(long regionId) =>
            regionId.ToString(CultureInfo.InvariantCulture);
    }
}
