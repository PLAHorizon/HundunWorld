using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Horizon.Game.Core.Map;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Horizon.Strategy.Storage.Redis
{
    /// <summary>
    /// 玩家自建地图标记的 Redis 存储。
    /// <para>
    /// Key: <c>character:mapmarkers:{characterId}</c> → Hash，field = markerId，value = 标记 JSON。
    /// 永久保存（不设 TTL）：标记是玩家自己插的旗，只有他删了才会消失——服务端重启、换网关都不影响。
    /// </para>
    /// <para>
    /// 降级：所有 Redis 操作 try-catch，失败记日志并返回安全默认值（空列表 / null / false），
    /// 与 <see cref="RedisCharacterPositionStore"/> 同一条纪律，避免 Redis 抖动把地图界面拖垮。
    /// </para>
    /// </summary>
    public class RedisMapMarkerStore : IMapMarkerStore
    {
        /// <summary>Redis 键前缀（与 <c>character:position:</c> 同一命名空间风格）。</summary>
        private const string KeyPrefix = "character:mapmarkers:";

        /// <summary>单角色上限：够玩家插满一张图，又不至于让一次拉取撑爆包。</summary>
        private const int MaxMarkers = 50;

        /// <summary>名称最大长度（服务端裁剪；超长名字会把地图标签画花）。</summary>
        private const int MaxNameLength = 24;

        /// <summary>位置说明最大长度（服务端裁剪；说明只在地点卡/右键菜单展示）。</summary>
        private const int MaxDescriptionLength = 60;

        /// <summary>标记 JSON 序列化选项：字段名用短名，省 Redis 内存也省带宽。</summary>
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = false,
        };

        private readonly RedisConnection _redisConnection;
        private readonly int _defaultDb;
        private readonly ILogger<RedisMapMarkerStore>? _logger;

        public RedisMapMarkerStore(
            RedisConnection redisConnection,
            ILogger<RedisMapMarkerStore>? logger = null,
            int defaultDb = -1)
        {
            _redisConnection = redisConnection ?? throw new ArgumentNullException(nameof(redisConnection));
            _logger = logger;
            _defaultDb = defaultDb;
        }

        /// <inheritdoc />
        public int MaxMarkersPerCharacter => MaxMarkers;

        /// <inheritdoc />
        public async Task<IReadOnlyList<MapMarkerRecord>> GetMarkersAsync(long characterId)
        {
            try
            {
                var database = await _redisConnection.GetDatabaseAsync(_defaultDb);
                var entries = await database.HashGetAllAsync(BuildKey(characterId));
                if (entries.Length == 0) return Array.Empty<MapMarkerRecord>();

                var markers = new List<MapMarkerRecord>(entries.Length);
                foreach (var entry in entries)
                {
                    var parsed = TryParse(entry.Value);
                    if (parsed == null)
                    {
                        // 坏数据（人工改坏 / 旧格式）：跳过而不是整表失败，否则一条脏记录会让
                        // 这个角色的全部标记都读不出来（玩家视角是"我的标记全没了"）。
                        _logger?.LogWarning(
                            "地图标记解析失败，已跳过。CharacterId={CharacterId}, Field={Field}",
                            characterId, entry.Name.ToString());
                        continue;
                    }

                    // 旧格式（没有说明字段）反序列化后 Description 为 null，统一成空串，
                    // 免得调用方到处判空。
                    markers.Add(parsed with { Description = parsed.Description ?? string.Empty });
                }

                // 按写入时间升序：客户端按这个顺序编号"标记 1/2/3"，保证多次拉取稳定。
                markers.Sort((a, b) => a.UpdatedAtTicks.CompareTo(b.UpdatedAtTicks));
                return markers;
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Redis GetMarkersAsync 失败（CharacterId={CharacterId}），降级为空列表", characterId);
                return Array.Empty<MapMarkerRecord>();
            }
        }

        /// <inheritdoc />
        public async Task<MapMarkerWriteResult> UpsertAsync(long characterId, MapMarkerRecord marker)
        {
            if (marker == null)
            {
                return MapMarkerWriteResult.Fail("标记内容为空");
            }

            try
            {
                var database = await _redisConnection.GetDatabaseAsync(_defaultDb);
                var key = BuildKey(characterId);

                var isCreate = string.IsNullOrWhiteSpace(marker.MarkerId);
                var markerId = isCreate ? Guid.NewGuid().ToString("N") : marker.MarkerId.Trim();

                // 上限只管"新增"：修改已有标记不该因为攒满而被拒绝。
                if (isCreate)
                {
                    var count = await database.HashLengthAsync(key);
                    if (count >= MaxMarkers)
                    {
                        return MapMarkerWriteResult.Fail($"标记数量已达上限（{MaxMarkers} 个），请先删除一些");
                    }
                }

                var nowTicks = DateTime.UtcNow.Ticks;
                var normalized = new MapMarkerRecord(
                    markerId,
                    NormalizeName(marker.Name),
                    NormalizeDescription(marker.Description),
                    marker.RegionId,
                    marker.X,
                    marker.Y,
                    marker.Z,
                    marker.Yaw,
                    nowTicks);

                await database.HashSetAsync(key, markerId, JsonSerializer.Serialize(normalized, JsonOptions));

                _logger?.LogDebug(
                    "地图标记已写入。CharacterId={CharacterId}, MarkerId={MarkerId}, Name={Name}, Pos=({X:F1},{Y:F1},{Z:F1})",
                    characterId, markerId, normalized.Name, normalized.X, normalized.Y, normalized.Z);
                return MapMarkerWriteResult.Ok(normalized);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Redis UpsertAsync 失败（CharacterId={CharacterId}）", characterId);
                return MapMarkerWriteResult.Fail("标记保存失败，请稍后重试");
            }
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(long characterId, string markerId)
        {
            if (string.IsNullOrWhiteSpace(markerId)) return false;
            try
            {
                var database = await _redisConnection.GetDatabaseAsync(_defaultDb);
                await database.HashDeleteAsync(BuildKey(characterId), markerId.Trim());
                _logger?.LogDebug("地图标记已删除。CharacterId={CharacterId}, MarkerId={MarkerId}", characterId, markerId);
                return true;
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Redis DeleteAsync 失败（CharacterId={CharacterId}, MarkerId={MarkerId}）",
                    characterId, markerId);
                return false;
            }
        }

        /// <summary>名称裁剪：去首尾空白、掐到上限；空名给一个可读的默认名。</summary>
        private static string NormalizeName(string? name)
        {
            var trimmed = (name ?? string.Empty).Trim();
            if (trimmed.Length == 0) return "我的标记";
            return trimmed.Length <= MaxNameLength ? trimmed : trimmed.Substring(0, MaxNameLength);
        }

        /// <summary>说明裁剪：去首尾空白、掐到上限；留空是合法的（表示不写说明）。</summary>
        private static string NormalizeDescription(string? description)
        {
            var trimmed = (description ?? string.Empty).Trim();
            return trimmed.Length <= MaxDescriptionLength ? trimmed : trimmed.Substring(0, MaxDescriptionLength);
        }

        private static MapMarkerRecord? TryParse(RedisValue value)
        {
            if (!value.HasValue) return null;
            try
            {
                return JsonSerializer.Deserialize<MapMarkerRecord>(value.ToString(), JsonOptions);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static string BuildKey(long characterId) =>
            KeyPrefix + characterId.ToString(CultureInfo.InvariantCulture);
    }
}
