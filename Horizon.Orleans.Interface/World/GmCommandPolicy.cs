using System;
using System.Collections.Generic;

namespace Horizon.Orleans.Interface.World;

/// <summary>
/// GM 指令通道的纯策略逻辑（无 Orleans / DB 依赖，便于离屏单测）。
/// <para>
/// 承载两件事：① 指令文本解析（<c>/gm &lt;Command&gt; [args]</c>）；
/// ② 安全策略熔断判定（连续 3 次 / 5 分钟内 5 次）。
/// Grain 只负责取数与副作用（落库/熔断），判定规则集中在这里，避免"一处改、两处漂移"。
/// </para>
/// </summary>
public static class GmCommandPolicy
{
    /// <summary>连续违规达到此数即熔断。</summary>
    public const int RevokeOnConsecutiveViolations = 3;
    /// <summary>滑动窗口内的违规次数达到此数即熔断。</summary>
    public const int RevokeOnWindowViolations = 5;
    /// <summary>滑动窗口长度（5 分钟）。</summary>
    public static readonly TimeSpan ViolationWindow = TimeSpan.FromMinutes(5);

    /// <summary>系统频道 GM 指令限流窗口。</summary>
    public static readonly TimeSpan ChatRateWindow = TimeSpan.FromSeconds(10);
    /// <summary>系统频道 GM 指令在窗口内允许的最大条数。</summary>
    public const int ChatRateMax = 10;
    /// <summary>限流审计的最小间隔（同一通行证最多每 10 秒记一条）。</summary>
    public static readonly TimeSpan ChatRateAuditInterval = TimeSpan.FromSeconds(10);

    /// <summary>GM 等级上限（授予时校验，防越权与脏数据）。</summary>
    public const int MaxGmLevel = 10;

    /// <summary>
    /// 危险指令集：改变世界状态的高危操作。非 GM 或等级不足者尝试时按风险等级 2 静默吞没。
    /// </summary>
    public static readonly HashSet<string> DangerousCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "BanCharacter", "UnbanCharacter", "GrantCompensation", "TeleportCharacter",
        "AddCurrency", "AddExp", "AddItem", "SpawnPoint",
        "SendGlobalMail", "RevokePassportGm", "GrantPassportGm", "GrantScript", "RevokeScript",
    };

    /// <summary>解析结果。</summary>
    public sealed record ParsedCommand(string Command, string Args, int MinGmLevel);

    /// <summary>
    /// 把全角 ASCII（U+FF01–U+FF5E）与全角空格（U+3000）折叠成半角。
    /// <para>
    /// 中文输入法在全角模式下会把 <c>/gm exp 71 1000</c> 打成
    /// <c>／ｇｍ　ｅｘｐ　７１　１０００</c>；不折叠的话 <c>/gm</c> 前缀和数字参数都识别不了，
    /// 指令会被当成"无法解析"静默吞没。
    /// </para>
    /// </summary>
    public static string NormalizeFullWidth(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;

        char[] chars = text.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            char c = chars[i];
            if (c == '\u3000')
                chars[i] = ' ';
            else if (c >= '\uFF01' && c <= '\uFF5E')
                chars[i] = (char)(c - 0xFEE0);
        }

        return new string(chars);
    }

    /// <summary>
    /// 解析 "/gm ban 12345 原因" / "gm announce ..." 这类指令文本。
    /// 无 GM 前缀或空指令返回 null。<br/>
    /// 解析前先折叠全角字符，保证中文输入法全角模式下输入的指令同样可用。
    /// </summary>
    public static ParsedCommand? TryParseCommand(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        string text = NormalizeFullWidth(raw).Trim();
        if (text.StartsWith("/gm", StringComparison.OrdinalIgnoreCase))
            text = text.Substring(3).TrimStart();
        else if (text.StartsWith("gm ", StringComparison.OrdinalIgnoreCase))
            text = text.Substring(3).TrimStart();
        else
            return null;   // 没有 GM 前缀 → 不是 GM 指令

        if (text.Length == 0) return null;

        int split = text.IndexOf(' ');
        string name = split < 0 ? text : text.Substring(0, split);
        string args = split < 0 ? string.Empty : text.Substring(split + 1).Trim();

        string canonical = name switch
        {
            "ban" => "BanCharacter",
            "unban" => "UnbanCharacter",
            "comp" or "compensate" => "GrantCompensation",
            "gold" or "addgold" or "currency" => "AddCurrency",
            "exp" or "addexp" => "AddExp",
            "item" or "additem" => "AddItem",
            "tp" or "teleport" => "TeleportCharacter",
            "spawn" or "spawnpoint" or "point" => "SpawnPoint",
            "announce" or "broadcast" => "BroadcastAnnouncement",
            "mail" => "SendMail",
            "globalmail" => "SendGlobalMail",
            "grantgm" => "GrantPassportGm",
            "revokegm" => "RevokePassportGm",
            _ => name,
        };

        int minLevel = DangerousCommands.Contains(canonical) ? 2 : 1;
        return new ParsedCommand(canonical, args, minLevel);
    }

    /// <summary>指令是否属于危险集。</summary>
    public static bool IsDangerous(string command) => DangerousCommands.Contains(command);

    /// <summary>
    /// 判定一次违规后是否应熔断。
    /// </summary>
    /// <param name="consecutiveAfterThis">本次累计后的连续违规次数。</param>
    /// <param name="windowTimestampsMs">滑动窗口内的违规时间戳（Unix ms，含本次）。</param>
    /// <param name="nowMs">当前时刻（Unix ms）。</param>
    /// <returns>true = 达到熔断阈值。</returns>
    public static bool ShouldRevoke(int consecutiveAfterThis, IReadOnlyList<long> windowTimestampsMs, long nowMs)
    {
        if (consecutiveAfterThis >= RevokeOnConsecutiveViolations)
            return true;

        long cutoff = nowMs - (long)ViolationWindow.TotalMilliseconds;
        int inWindow = 0;
        for (int i = 0; i < windowTimestampsMs.Count; i++)
        {
            if (windowTimestampsMs[i] >= cutoff)
                inWindow++;
        }
        return inWindow >= RevokeOnWindowViolations;
    }
}
