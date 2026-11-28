using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Horizon.Game.Sim.Content;

/// <summary>
/// 内容实时通道的**领域表**（5 个编辑器生产力工具各占一格）。
/// <para>
/// 领域名同时是 Redis 键的一部分与回执里的身份，**不允许各自另起别名**：
/// 发布侧（Horizon.&lt;X&gt;Cli）与消费侧（Horizon.DsHost）各写一份领域名时，
/// 「发布成功」与「运行时没反应」会同时成立，而且两边日志都正常。
/// </para>
/// </summary>
public static class ContentDomains
{
    public const string Item = "item";
    public const string Npc = "npc";
    public const string Monster = "monster";
    public const string Pet = "pet";
    public const string Quest = "quest";

    public static readonly string[] All = { Item, Npc, Monster, Pet, Quest };

    /// <summary>把任意写法归一成领域名（大小写不敏感）；不认识返回空串。</summary>
    public static string Normalize(string? domain)
    {
        if (string.IsNullOrWhiteSpace(domain)) return string.Empty;
        var value = domain.Trim().ToLowerInvariant();
        for (var i = 0; i < All.Length; i++)
        {
            if (All[i] == value) return value;
        }

        return string.Empty;
    }

    /// <summary>该领域是否需要在 DS 进程内装模板（物品/任务由库或网关侧消费，不需要）。</summary>
    public static bool NeedsProcessInstall(string domain) => domain switch
    {
        Monster or Npc or Pet => true,
        _ => false,
    };
}

/// <summary>
/// 内容实时通道的 Redis 键约定（发布侧与消费侧共用这一份，禁止在调用方拼字符串）。
/// <para>
/// 写入顺序是 <b>payload → meta → rev</b>：DS 只以 <c>rev</c> 作为「有新内容」的判据，
/// 先写 rev 后写 payload 会让 DS 读到新版本配旧内容（表现是"改了半天没生效"）。
/// </para>
/// </summary>
public static class ContentBusKeys
{
    public const string Prefix = "horizon:content:";

    /// <summary>单调递增的版本号（字符串整数，INCR 维护）。</summary>
    public static string Revision(string domain) => Prefix + "rev:" + domain;

    /// <summary>发布产物本体（与 CLI <c>export-*</c> 写出的 JSON 逐字一致）。</summary>
    public static string Payload(string domain) => Prefix + "payload:" + domain;

    /// <summary>发布元信息（谁、何时、哪个动词、几条）。</summary>
    public static string Meta(string domain) => Prefix + "meta:" + domain;

    /// <summary>运行期回执（Hash：field = 实例标识，value = <see cref="ContentRuntimeAck"/> 的 JSON）。</summary>
    public static string Ack(string domain) => Prefix + "ack:" + domain;
}

/// <summary>发布元信息（给人看的自证，不参与装载判据）。</summary>
public sealed class ContentPublishMeta
{
    public int Revision { get; set; }

    public string PublishedAtUtc { get; set; } = string.Empty;

    /// <summary>发布者（CLI 名）。</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>触发的动词（publish / retire / export-content / save 等）。</summary>
    public string Verb { get; set; } = string.Empty;

    /// <summary>条目计数（模板数/刷怪点数…），按领域自定义。</summary>
    public Dictionary<string, int> Counts { get; set; } = new();

    public string ToJson() => JsonSerializer.Serialize(this, ContentBusJson.Options);

    public static ContentPublishMeta? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<ContentPublishMeta>(json!, ContentBusJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// 运行期回执：某个 DS 实例是否已经把某个领域装到某个版本。
/// <para>
/// 编辑器「发布」之后要能回答的问题只有这一条——「生效了没有」。
/// 没有回执时，发布成功只能证明**库写进去了**，证明不了**世界里变了**。
/// </para>
/// </summary>
public sealed class ContentRuntimeAck
{
    public string InstanceId { get; set; } = string.Empty;

    public string Domain { get; set; } = string.Empty;

    /// <summary>已装载的内容版本。</summary>
    public int Revision { get; set; }

    public bool Ok { get; set; }

    public string AppliedAtUtc { get; set; } = string.Empty;

    /// <summary>一行自证（装了几个模板/几个刷怪点/为什么失败）。</summary>
    public string Detail { get; set; } = string.Empty;

    public string[] Problems { get; set; } = Array.Empty<string>();

    public string ToJson() => JsonSerializer.Serialize(this, ContentBusJson.Options);

    public static ContentRuntimeAck? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<ContentRuntimeAck>(json!, ContentBusJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>回执的一行摘要（CLI/编辑器直接念这一行）。</summary>
    public string Describe()
    {
        var counts = Ok ? "已生效" : "装载失败";
        var text = string.Format(
            CultureInfo.InvariantCulture,
            "{0} rev={1} {2} {3}",
            InstanceId, Revision, counts, Detail);
        if (Problems.Length == 0) return text;

        // 与 MonsterContentLoadReceipt.Describe 同一口径：最多念 3 条。
        // 全念出来会让编辑器控制台的一行变成一堵墙，而"另 N 条"至少还能让人知道总数。
        const int cap = 3;
        var head = string.Join(" | ", Problems, 0, Math.Min(cap, Problems.Length));
        return Problems.Length > cap
            ? text + "；问题=" + head + string.Format(CultureInfo.InvariantCulture, " …另有 {0} 条", Problems.Length - cap)
            : text + "；问题=" + head;
    }
}

/// <summary>内容通道共用的 JSON 口径（camelCase + 不转义中文，与 5 个 CLI 的输出逐字一致）。</summary>
public static class ContentBusJson
{
    public static readonly JsonSerializerOptions Options = new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}
