using System;
using System.Collections.Generic;
using StackExchange.Redis;

namespace Horizon.SkillCli;

/// <summary>
/// 技能草稿层：save 时把草稿原文快照写 Redis，delete 时删掉。
/// <para>
/// 键布局与 <c>QuestDraftStore</c> 同口径：正文 <c>skill:draft:{id}</c>（string，
/// 值为 <see cref="SkillDraft.ToJson"/> 的原文），索引 <c>skill:drafts</c>（ZSET，
/// score = 最后写入的 Unix 毫秒）。索引会因 TTL 先行删除而残留，读取时惰性剔除。
/// </para>
/// </summary>
public sealed class SkillDraftStore : IDisposable
{
    /// <summary>正文键前缀。</summary>
    public const string KeyPrefix = "skill:draft:";

    /// <summary>索引键（ZSET）。</summary>
    public const string IndexKey = "skill:drafts";

    /// <summary>草稿存活 72 小时；每次保存续期。</summary>
    public static readonly TimeSpan DraftTtl = TimeSpan.FromHours(72);

    private readonly ConnectionMultiplexer _redis;

    public SkillDraftStore(ConnectionMultiplexer redis) => _redis = redis;

    /// <summary>
    /// 依次尝试候选连接串，**每个都必须打一次 PING 才算可用**。
    /// <c>abortConnect=false</c> 时 <c>Connect()</c> 无论目标通不通都会返回对象，
    /// 只有 PING 有应答才能把「能用的 Redis」和「配置里写了一个不存在的地址」分开。
    /// </summary>
    public static bool TryConnect(out SkillDraftStore? store, out string source, out string error)
    {
        var tried = new List<string>();

        foreach (var (connectionString, origin) in ConnectionConfig.RedisCandidates())
        {
            try
            {
                var options = ConfigurationOptions.Parse(connectionString);
                options.ConnectTimeout = 3000;
                options.AbortOnConnectFail = false;
                var redis = ConnectionMultiplexer.Connect(options);
                redis.GetDatabase().Ping();

                store = new SkillDraftStore(redis);
                source = origin;
                error = string.Empty;
                return true;
            }
            catch (Exception ex)
            {
                tried.Add(origin + "（" + ex.GetBaseException().Message + "）");
            }
        }

        store = null;
        source = string.Empty;
        error = "连不上任何 Redis。试过：" + string.Join("；", tried) +
                "。在 .env 里补 GATEWAY_REDIS_CONNECTION_STRING 或设 HORIZON_SKILL_REDIS 环境变量。";
        return false;
    }

    public static string BodyKey(int skillId) => KeyPrefix + skillId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>写草稿并续期到 72 小时。</summary>
    public void Save(SkillDraft draft)
    {
        var db = _redis.GetDatabase();
        var now = DateTimeOffset.UtcNow;
        db.StringSet(BodyKey(draft.SkillId), draft.ToJson(), DraftTtl);
        db.SortedSetAdd(IndexKey, draft.SkillId, now.ToUnixTimeMilliseconds());
    }

    /// <summary>取草稿（解析成对象）；不存在（或已过期）返回 null。</summary>
    public SkillDraft? Get(int skillId)
    {
        var json = _redis.GetDatabase().StringGet(BodyKey(skillId));
        if (json.IsNullOrEmpty) return null;
        return SkillDraft.FromJson(json.ToString(), out _);
    }

    /// <summary>取原始 JSON（核验与排错要看原文，而不是被反序列化抹平后的对象）。</summary>
    public string? GetRaw(int skillId)
    {
        var json = _redis.GetDatabase().StringGet(BodyKey(skillId));
        return json.IsNullOrEmpty ? null : json.ToString();
    }

    /// <summary>删除草稿（delete 动词调用：行和草稿一起清掉）。</summary>
    public bool Delete(int skillId)
    {
        var db = _redis.GetDatabase();
        var removed = db.KeyDelete(BodyKey(skillId));
        db.SortedSetRemove(IndexKey, skillId);
        return removed;
    }

    public void Dispose() => _redis.Dispose();
}
