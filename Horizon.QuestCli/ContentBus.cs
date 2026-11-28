using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Horizon.Game.Sim.Content;
using StackExchange.Redis;

namespace Horizon.QuestCli;

/// <summary>一次发布的回执（给 CLI 的 JSON 用）。</summary>
public sealed class ContentBusPublishReceipt
{
    public bool Ok { get; set; }

    /// <summary>本次发布后的内容版本（DS 以此为「有新内容」的判据）。</summary>
    public int Revision { get; set; }

    public string RedisSource { get; set; } = string.Empty;

    public string Error { get; set; } = string.Empty;

    /// <summary>一行自证：发布失败也要能念出原因，否则编辑器只看到"发布成功但没生效"。</summary>
    public string Describe(string domain)
    {
        if (!Ok) return string.Format(CultureInfo.InvariantCulture, "实时通道未发布（{0}）：{1}", domain, Error);
        return string.Format(CultureInfo.InvariantCulture, "实时通道已发布 {0} rev={1}（{2}）", domain, Revision, RedisSource);
    }
}

/// <summary>
/// 内容实时通道的**发布侧**（5 个 CLI 共用）。
/// <para>
/// 为什么把发布放进 CLI 而不是编辑器插件：校验、导出、发布本来就只有 CLI 一份，
/// 编辑器只负责把按钮点下去；再在插件里拼一份内容包必然与 CLI 的 <c>export-*</c> 分叉。
/// </para>
/// <para>
/// 为什么失败不抛：编辑器把 CLI 当子进程拉起，写库已经成功而 Redis 不可用的场景（本机没起 Redis）
/// 必须降级成"发布成功 + 实时通道未发布"的**可读回执**，而不是让整个发布动作报错、
/// 让策划以为库也没写进去。
/// </para>
/// </summary>
public static class ContentBus
{
    /// <summary>
    /// 发布一份内容产物：写 payload → 递增版本 → 写元信息。
    /// <para>
    /// 顺序刻意如此：DS 只按 <c>rev</c> 判断"有新内容"，先递增再写 payload 会让它读到
    /// 新版本配旧内容。元信息最后写，因为它只影响人读的自证，不影响装载。
    /// </para>
    /// </summary>
    public static ContentBusPublishReceipt Publish(
        string domain,
        string payloadJson,
        string source,
        string verb,
        IReadOnlyDictionary<string, int>? counts = null)
    {
        var receipt = new ContentBusPublishReceipt();
        var normalized = ContentDomains.Normalize(domain);
        if (normalized.Length == 0)
        {
            receipt.Error = "未知内容领域：" + domain;
            return receipt;
        }

        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            receipt.Error = "内容产物为空（拒绝发布空包：DS 会把世界里已装的模板整包替换成空）";
            return receipt;
        }

        if (!TryConnect(out var redis, out var origin, out var error))
        {
            receipt.Error = error;
            return receipt;
        }

        try
        {
            var db = redis.GetDatabase();
            db.StringSet(ContentBusKeys.Payload(normalized), payloadJson);
            var revision = (int)db.StringIncrement(ContentBusKeys.Revision(normalized));

            var meta = new ContentPublishMeta
            {
                Revision = revision,
                PublishedAtUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                Source = source,
                Verb = verb,
            };
            if (counts != null)
            {
                foreach (var pair in counts) meta.Counts[pair.Key] = pair.Value;
            }

            db.StringSet(ContentBusKeys.Meta(normalized), meta.ToJson());

            receipt.Ok = true;
            receipt.Revision = revision;
            receipt.RedisSource = origin;
            return receipt;
        }
        catch (Exception ex)
        {
            // 只回 Message 的话，"连上了但写失败"与"根本没连上"在回执里同形。
            receipt.Error = ex.GetBaseException().GetType().Name + ": " + ex.GetBaseException().Message;
            return receipt;
        }
        finally
        {
            try { redis.Dispose(); } catch { /* 短命进程，释放失败无副作用 */ }
        }
    }

    /// <summary>读某个领域当前发布版本（0 = 从没发布过）。失败返回 null。</summary>
    public static int? ReadRevision(string domain)
    {
        var normalized = ContentDomains.Normalize(domain);
        if (normalized.Length == 0) return null;
        if (!TryConnect(out var redis, out _, out _)) return null;

        try
        {
            var value = redis.GetDatabase().StringGet(ContentBusKeys.Revision(normalized));
            if (value.IsNullOrEmpty) return 0;
            return (int)value;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            try { redis.Dispose(); } catch { /* 同上 */ }
        }
    }

    /// <summary>读某领域的全部运行期回执（按实例标识排序，顺序稳定便于对账）。</summary>
    public static IReadOnlyList<ContentRuntimeAck> ReadAcks(string domain)
    {
        var normalized = ContentDomains.Normalize(domain);
        if (normalized.Length == 0) return Array.Empty<ContentRuntimeAck>();
        if (!TryConnect(out var redis, out _, out _)) return Array.Empty<ContentRuntimeAck>();

        try
        {
            var entries = redis.GetDatabase().HashGetAll(ContentBusKeys.Ack(normalized));
            var acks = new List<ContentRuntimeAck>(entries.Length);
            foreach (var entry in entries)
            {
                var ack = ContentRuntimeAck.FromJson(entry.Value);
                if (ack != null) acks.Add(ack);
            }

            acks.Sort(static (a, b) => string.CompareOrdinal(a.InstanceId, b.InstanceId));
            return acks;
        }
        catch (Exception)
        {
            return Array.Empty<ContentRuntimeAck>();
        }
        finally
        {
            try { redis.Dispose(); } catch { /* 同上 */ }
        }
    }

    /// <summary>
    /// 「运行时有没跟上」的一行结论：已发布版本 vs 每个实例已装版本。
    /// <para>
    /// 分开报两件事：<b>发布版本</b>说明库里的东西发出去了没有；
    /// <b>实例回执</b>说明世界里真的变了没有。只报前者就是这次要消灭的那种"看起来通了"。
    /// </para>
    /// </summary>
    public static string DescribeRuntime(string domain)
    {
        var normalized = ContentDomains.Normalize(domain);
        if (normalized.Length == 0) return "未知内容领域：" + domain;

        var published = ReadRevision(normalized);
        if (published is null) return normalized + "：Redis 不可用，读不到发布版本与运行期回执";

        var acks = ReadAcks(normalized);
        if (acks.Count == 0)
        {
            return string.Format(CultureInfo.InvariantCulture,
                "{0}：已发布 rev={1}，暂无运行中实例回执（DS 未启动或未连同一 Redis）", normalized, published.Value);
        }

        var parts = new List<string>(acks.Count);
        var behind = 0;
        foreach (var ack in acks)
        {
            if (ack.Revision < published.Value) behind++;
            parts.Add(ack.Describe());
        }

        return string.Format(CultureInfo.InvariantCulture,
            "{0}：已发布 rev={1}，实例 {2} 个{3}；{4}",
            normalized, published.Value, acks.Count,
            behind > 0 ? string.Format("，其中 {0} 个落后", behind) : "，全部已跟上",
            string.Join(" ｜ ", parts));
    }

    /// <summary>按候选清单逐个尝试连接 Redis，并 PING 验证（连上但不可用与没连上必须区分）。</summary>
    public static bool TryConnect(out ConnectionMultiplexer redis, out string origin, out string error)
    {
        redis = null!;
        origin = string.Empty;
        error = string.Empty;

        var failures = new List<string>();
        foreach (var (candidate, source) in ConnectionConfig.RedisCandidates())
        {
            try
            {
                var mux = ConnectionMultiplexer.Connect(candidate);
                mux.GetDatabase().Ping();
                redis = mux;
                origin = source;
                return true;
            }
            catch (Exception ex)
            {
                failures.Add(source + " → " + ex.GetBaseException().GetType().Name);
            }
        }

        error = "Redis 不可用（候选 " + failures.Count.ToString(CultureInfo.InvariantCulture) + " 个全部失败）："
                + string.Join("；", failures.Take(3));
        return false;
    }
}
