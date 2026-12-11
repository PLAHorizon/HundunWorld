using System;
using System.Collections.Generic;
using System.IO;
using Horizon.Game.Message.Network;

namespace Horizon.Game.Core.World;

/// <summary>
/// 内容包目录的扫描与选取：从磁盘上取"每个世界当前该发的那一版"。
/// </summary>
/// <remarks>
/// <para>
/// 服务端不生成 PCG 内容——内容由内容侧产出（离线构建 / 未来的 Grain 规划器），
/// 落地成 <see cref="PcgLivePackMessage"/> 的规范 JSON 放进目录。网关只负责"选哪一份发出去"，
/// 所以这一层必须回答三件事：哪些文件能读、哪一份是最新、同修订两份不同内容时听谁的。
/// </para>
/// <para>
/// <b>校验和在这里算，签名不在这里验。</b>校验和是"文件没被改坏"的自洽判断，网关有能力也应当做；
/// 签名要用客户端信任锚对应的私钥，网关不持有（也刻意不持有），验签是客户端落地前的最后一道。
/// 所以"签名缺失/无效"的包可能被发出去，但会在客户端被拒——两条日志能对上号。
/// </para>
/// <para>
/// <b>同一世界同一修订出现两份不同内容时，保留先读到的那份并报冲突</b>，而不是按文件名字典序猜：
/// 两台机器同时产内容是可预见的，猜出来的结果取决于谁先被扫到，那种不确定比"少发一版"更难查。
/// </para>
/// </remarks>
public static class PcgLivePackCatalog
{
    /// <summary>一个世界里当前该发的那一版。</summary>
    public sealed class Entry
    {
        /// <summary>世界 id（= 客户端区域 id，见 docs/PCG_LIVE_WORLD_M5_2026-12-10.md §15.1）。</summary>
        public long WorldId;

        /// <summary>修订号。</summary>
        public int Revision;

        /// <summary>内容校验和（十六进制 SHA-256）。</summary>
        public string Checksum = string.Empty;

        /// <summary>来源文件绝对路径（日志与审计用）。</summary>
        public string Path = string.Empty;

        /// <summary>解析出的内容包（只读使用，不要再改字段：校验和与签名对着它算过）。</summary>
        public PcgLivePackMessage Pack;
    }

    /// <summary>扫一遍目录，返回每个世界的最新一版；被拒的文件写进 <paramref name="rejects"/>。</summary>
    /// <param name="directory">内容包目录（递归扫描 <c>*.json</c>）。</param>
    /// <param name="rejects">被拒原因（一行一条；调用方负责去重后再打日志）。</param>
    public static List<Entry> Load(string directory, out List<string> rejects)
    {
        rejects = new List<string>();

        var best = new Dictionary<long, Entry>();

        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return new List<Entry>();

        IEnumerable<string> files;

        try
        {
            files = Directory.EnumerateFiles(directory, "*.json", SearchOption.AllDirectories);
        }
        catch (Exception ex)
        {
            rejects.Add($"目录 {directory} 枚举失败：{ex.GetType().Name}: {ex.Message}");
            return new List<Entry>();
        }

        foreach (string path in files)
        {
            string json;

            try
            {
                json = File.ReadAllText(path);
            }
            catch (Exception ex)
            {
                rejects.Add($"{FileName(path)}：读取失败 {ex.GetType().Name}: {ex.Message}");
                continue;
            }

            if (!PcgLivePackJson.TryParse(json, out var pack, out string error))
            {
                rejects.Add($"{FileName(path)}：{error}");
                continue;
            }

            if (pack.WorldId <= 0)
            {
                rejects.Add($"{FileName(path)}：世界 id {pack.WorldId} 不合法（必须为正）。");
                continue;
            }

            if (!pack.TryVerifyChecksum(out error))
            {
                rejects.Add($"{FileName(path)}：{error}");
                continue;
            }

            var entry = new Entry
            {
                WorldId = pack.WorldId,
                Revision = pack.Revision,
                Checksum = pack.Checksum ?? string.Empty,
                Path = path,
                Pack = pack,
            };

            if (!best.TryGetValue(entry.WorldId, out var current))
            {
                best[entry.WorldId] = entry;
                continue;
            }

            if (entry.Revision > current.Revision)
            {
                best[entry.WorldId] = entry;
            }
            else if (entry.Revision == current.Revision &&
                     !string.Equals(entry.Checksum, current.Checksum, StringComparison.Ordinal))
            {
                rejects.Add($"{FileName(path)}：与 {FileName(current.Path)} 同为世界 {entry.WorldId} 的修订 " +
                            $"{entry.Revision}，但校验和不同；保留先读到的那份。");
            }
        }

        var result = new List<Entry>(best.Count);

        foreach (var pair in best)
            result.Add(pair.Value);

        result.Sort((a, b) => a.WorldId.CompareTo(b.WorldId));
        return result;
    }

    /// <summary>
    /// 这一版是否值得再发一次：修订或校验和任一变化都算变化；两者都没变就是同一版。
    /// </summary>
    /// <remarks>
    /// 只看修订号不够：服务端允许"同修订号修内容"的紧急更正（重新签名后覆盖文件），
    /// 只看修订号会把它当成旧版静默丢掉。
    /// </remarks>
    public static bool IsNewer(Entry candidate, int lastRevision, string lastChecksum)
    {
        if (candidate == null)
            return false;

        if (candidate.Revision > lastRevision)
            return true;

        return candidate.Revision == lastRevision &&
               !string.Equals(candidate.Checksum ?? string.Empty, lastChecksum ?? string.Empty, StringComparison.Ordinal);
    }

    private static string FileName(string path)
    {
        try
        {
            return System.IO.Path.GetFileName(path);
        }
        catch (ArgumentException)
        {
            return path;
        }
    }
}
