using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Horizon.Model;
using Horizon.Model.GameModel;
using Horizon.Orleans.Interface.World;
using Microsoft.Extensions.Logging;

namespace Horizon.Orleans.Grains.World;

/// <summary>
/// 聊天「系统」频道 GM 指令通道的实现（<see cref="GmCommandGrain"/> 的 partial）。
/// <para>
/// 身份主体是<b>通行证</b>：请求携带的 PassportId/CharacterId 由网关从已验签 AuthToken 解出，
/// 本类再按 PassportId 查权威层二次确认——调用方"声称是 GM"不作数。
/// <b>GM 标记的落点是通用用户基类（<c>Basic_Sys_User</c>）</b>：通行证表只做认证凭据，
/// 不再承载游戏业务字段；同一通行证下的多行用户记录按 PassportId 聚合判定。
/// </para>
/// <para>
/// 安全策略：命中时<b>静默吞没</b>（返回 <c>Swallowed=true</c>，网关不广播不回显）、
/// 记服务端安全风险日志（<c>_violationContext</c> + Warning 日志）、累计计数；
/// 连续 3 次或 5 分钟内 5 次触发则熔断该通行证全部 GM 权限（写回 <c>Basic_Sys_User.IsGm=false</c>）。
/// </para>
/// <para>
/// 读路径分层：Redis 热层缓存（<c>GmScriptAuthorityState.PassportGmCache</c>）→ 过期回库；
/// 授予/撤销/熔断立即写穿缓存，登录时由 <see cref="RefreshPassportGmCacheAsync"/> 强制刷新。
/// </para>
/// </summary>
public sealed partial class GmCommandGrain
{
    // ============ 安全策略阈值（定义在 GmCommandPolicy，便于离屏单测） ============
    /// <summary>指令原文最大长度（防超长输入刷审计表）。</summary>
    private const int MaxRawContentLength = 500;

    // ============================================================
    // 入口：执行聊天 GM 指令
    // ============================================================

    public async Task<GmChatCommandResult> ExecuteChatCommandAsync(GmChatCommandRequest request)
    {
        string operationId = string.IsNullOrWhiteSpace(request.OperationId)
            ? Guid.NewGuid().ToString("N")
            : request.OperationId;

        // 输入规整（防超长刷库）
        string raw = request.RawContent ?? string.Empty;
        if (raw.Length > MaxRawContentLength)
            raw = raw.Substring(0, MaxRawContentLength);

        // ① 解析指令。解析不出来 ≠ 一定是攻击（可能只是玩家在聊天框随便打字），
        //    但既然进了「系统」频道的 GM 通道，就按"非 GM 尝试"记一次违规并静默吞没。
        GmCommandPolicy.ParsedCommand? parsed = GmCommandPolicy.TryParseCommand(raw);
        string commandName = parsed?.Command ?? "<unparsed>";
        int riskLevel = parsed != null && GmCommandPolicy.IsDangerous(parsed.Command) ? 2 : 1;

        await EnsureLoadedAsync();

        // ①.5 频率护栏：在查库/审计之前拦截刷屏。普通玩家刷 /gm 时，
        //      每次都会触发权威层查询 + 审计落库，必须先于这些副作用拦下。
        if (await TryRejectByChatRateLimitAsync(request, operationId, commandName, raw))
        {
            return new GmChatCommandResult
            {
                Success = false,
                Swallowed = true,
                Message = "指令过于频繁",
                Command = commandName,
                OperationId = operationId,
                RiskLevel = 1,
            };
        }

        // ② 通行证身份二次确认（不信任调用方声称；权威层为 Basic_Sys_User，热层为 Redis 缓存）
        GmPassportGmCacheEntry? gmStatus = await LoadPassportGmAsync(request.PassportId);
        int gmLevel = gmStatus?.GmLevel ?? 0;

        // ③ 安全策略判定
        string? violationType = null;
        string violationDetail = string.Empty;
        if (gmStatus == null)
        {
            violationType = "UnknownPassport";
            violationDetail = "通行证不存在、无用户记录或仓储不可用";
        }
        else if (gmStatus.RevokedAt != null)
        {
            violationType = "RevokedPassport";
            violationDetail = "通行证已被熔断，仍尝试 GM 指令";
        }
        else if (!gmStatus.IsGm)
        {
            violationType = "NonGmAttempt";
            violationDetail = "非 GM 通行证尝试执行 GM 指令";
        }
        else if (parsed == null)
        {
            violationType = "MalformedCommand";
            violationDetail = "GM 通道收到无法解析的指令";
        }
        else if (gmLevel < parsed.MinGmLevel)
        {
            // 所有指令都校验等级：非危险指令（announce/mail）的 MinGmLevel=1，
            // 因此 GM 等级 0 不能再借"非危险"绕过。
            violationType = "CommandBelowLevel";
            violationDetail = $"指令 {parsed.Command} 要求 GM 等级≥{parsed.MinGmLevel}，实际 {gmLevel}";
            riskLevel = GmCommandPolicy.IsDangerous(parsed.Command) ? 2 : 1;
        }

        if (violationType != null)
        {
            // 命中安全策略：静默吞没 + 记风险日志 + 累计计数（可能触发熔断）
            bool shouldRevoke = await RecordViolationAndCheckRevokeAsync(
                request, operationId, commandName, violationType, violationDetail, raw, riskLevel);

            // 永久审计：安全策略吞没也要留痕（Result=3）
            await AppendCommandAuditAsync(new GmCommandAuditEntity
            {
                OperationId = operationId,
                PassportId = request.PassportId,
                CharacterId = request.CharacterId,
                Command = commandName,
                Arguments = Truncate(raw, 2000),
                Result = 3,
                RiskLevel = riskLevel,
                Detail = $"[{violationType}] {violationDetail}",
                IpAddress = Truncate(request.IpAddress, 64),
                CreateTime = DateTime.UtcNow,
            });

            // 熔断：撤销该通行证全部 GM 权限
            if (shouldRevoke)
            {
                await ApplyRevokePassportAsync(request.PassportId,
                    $"安全策略熔断：{violationType}（连续/5分钟内违规达阈值）", operatorPassportId: string.Empty);
            }

            return new GmChatCommandResult
            {
                Success = false,
                Swallowed = true,
                RevokePassport = shouldRevoke,
                Message = "指令未被接受",   // 网关不回显给客户端，这里仅内部诊断
                Command = commandName,
                OperationId = operationId,
                RiskLevel = riskLevel,
            };
        }

        // ④ 已授权：执行指令（复用本 Grain 现有 GM 能力）
        GmOperationResult execResult = await ExecuteAuthorizedCommandAsync(parsed!, request, operationId);

        // 成功执行 → 清零连续违规计数
        if (execResult.Success)
            await ResetViolationCountersAsync(request.PassportId);

        // 永久审计（Result=1 成功 / 4 失败）
        await AppendCommandAuditAsync(new GmCommandAuditEntity
        {
            OperationId = operationId,
            PassportId = request.PassportId,
            CharacterId = request.CharacterId,
            Command = commandName,
            Arguments = Truncate(raw, 2000),
            Result = execResult.Success ? 1 : 4,
            RiskLevel = 0,
            Detail = Truncate(execResult.ErrorMessage, 1000),
            IpAddress = Truncate(request.IpAddress, 64),
            CreateTime = DateTime.UtcNow,
        });

        return new GmChatCommandResult
        {
            Success = execResult.Success,
            Swallowed = false,
            Message = execResult.Success ? "指令已执行" : execResult.ErrorMessage,
            Command = commandName,
            OperationId = operationId,
            RiskLevel = 0,
        };
    }

    /// <summary>已授权指令的执行分发（复用本 Grain 现有能力）。</summary>
    private async Task<GmOperationResult> ExecuteAuthorizedCommandAsync(
        GmCommandPolicy.ParsedCommand cmd, GmChatCommandRequest request, string operationId)
    {
        long gmId = request.CharacterId;   // 现有 GM 方法按角色 ID 记审计
        try
        {
            switch (cmd.Command)
            {
                case "BroadcastAnnouncement":
                    return await BroadcastAnnouncementCoreAsync(cmd.Args, GmAnnouncementType.Normal, gmId);

                case "SendMail":
                {
                    // 参数：mail <targetCharacterId> <title> <content>
                    string[] p = SplitArgs(cmd.Args, 3);
                    if (p.Length < 3 || !long.TryParse(p[0], out long target))
                        return FailResult("参数不足：mail <角色ID> <标题> <内容>");
                    return await SendMailCoreAsync(target, p[1], p[2], null, gmId);
                }

                // 以下几种高危指令需要更严格的参数校验；参数不合法按执行失败处理（不静默吞没，
                // 因为身份已通过 GM 校验，只是参数错误——与"未授权攻击"区别对待）。
                case "BanCharacter":
                {
                    string[] p = SplitArgs(cmd.Args, 2);
                    if (p.Length < 2 || !long.TryParse(p[0], out long target))
                        return FailResult("参数不足：ban <角色ID> <原因>");
                    return await BanCharacterCoreAsync(target, p[1], null, gmId);
                }

                case "UnbanCharacter":
                {
                    if (!long.TryParse(cmd.Args.Trim(), out long target))
                        return FailResult("参数非法：unban <角色ID>");
                    return await UnbanCharacterCoreAsync(target, gmId);
                }

                case "GrantCompensation":
                {
                    // 参数：comp <角色ID> <金币数> [原因]
                    string[] p = SplitArgs(cmd.Args, 3);
                    if (p.Length < 2 || !long.TryParse(p[0], out long target) || !long.TryParse(p[1], out long gold))
                        return FailResult("参数不足：comp <角色ID> <金币数> [原因]");
                    return await GrantCompensationCoreAsync(target,
                        new GmCompensation { GoldAmount = gold, Reason = p.Length > 2 ? p[2] : "GM 指令" }, gmId);
                }

                case "AddCurrency":
                {
                    // 参数：gold <角色ID> <数量> [原因]
                    string[] p = SplitArgs(cmd.Args, 3);
                    if (p.Length < 2 || !long.TryParse(p[0], out long target) || !long.TryParse(p[1], out long amount))
                        return FailResult("参数不足：gold <角色ID> <数量> [原因]");
                    if (amount <= 0) return FailResult("数量必须为正");
                    // 聊天通道鉴权已在 ExecuteChatCommandAsync 按通行证完成，
                    // 这里必须走 Core 版；GrantCompensationAsync 还会查旧脚本 GmOps 位，聊天通道必被拒。
                    return await GrantCompensationCoreAsync(target,
                        new GmCompensation { GoldAmount = amount, Reason = p.Length > 2 ? p[2] : "GM 指令" }, gmId);
                }

                case "AddExp":
                {
                    // 参数：exp <角色ID> <经验值> [原因]
                    string[] p = SplitArgs(cmd.Args, 3);
                    if (p.Length < 2 || !long.TryParse(p[0], out long target) || !long.TryParse(p[1], out long amount))
                        return FailResult("参数不足：exp <角色ID> <经验值> [原因]");
                    if (amount <= 0) return FailResult("经验值必须为正");
                    return await GrantCompensationCoreAsync(target,
                        new GmCompensation { ExpAmount = amount, Reason = p.Length > 2 ? p[2] : "GM 指令" }, gmId);
                }

                case "AddItem":
                {
                    // 参数：item <角色ID> <模板ID> <数量> [品质]
                    string[] p = SplitArgs(cmd.Args, 4);
                    if (p.Length < 3 || !long.TryParse(p[0], out long target)
                        || !int.TryParse(p[1], out int templateId) || !int.TryParse(p[2], out int count))
                        return FailResult("参数不足：item <角色ID> <模板ID> <数量> [品质]");
                    if (templateId <= 0 || count <= 0) return FailResult("模板ID与数量必须为正");
                    int quality = p.Length > 3 && int.TryParse(p[3], out int q) ? q : 0;
                    return await GrantCompensationCoreAsync(target,
                        new GmCompensation
                        {
                            Items = new[] { new GmItemGrant { ItemId = templateId, Count = count, Quality = quality } },
                            Reason = "GM 指令 additem",
                        }, gmId);
                }

                case "TeleportCharacter":
                {
                    // 参数：tp <角色ID> <x> <y> <z>（Flax Y-up：X左右/Y上下/Z前后）
                    string[] p = SplitArgs(cmd.Args, 4);
                    if (p.Length < 4 || !long.TryParse(p[0], out long target)
                        || !float.TryParse(p[1], out float x) || !float.TryParse(p[2], out float y)
                        || !float.TryParse(p[3], out float z))
                        return FailResult("参数不足：tp <角色ID> <x> <y> <z>");
                    return await TeleportCharacterCoreAsync(target, x, y, z, gmId);
                }

                case "SpawnPoint":
                    return await HandleSpawnPointCommandAsync(cmd.Args, gmId);

                // 注意：GrantPassportGm / RevokePassportGm / GrantScript / RevokeScript 等最高危的
                // "授权类"指令刻意**不**在聊天通道的执行分发里 —— 即便 GM 等级达标也返回"暂不支持"。
                // 这类操作必须走受控的 IGmCommandGrain 直调（管理会话/专用工具），
                // 避免有人攻陷一个 GM 聊天账号就能自我提权或扩散权限。
                default:
                    return FailResult($"未知或暂不支持的指令：{cmd.Command}");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "GM 指令执行异常。Command={Command}, OperationId={Op}", cmd.Command, operationId);
            return FailResult("指令执行异常：" + ex.Message);
        }
    }

    /// <summary>按最多 count 段切分参数（最后一段吃掉剩余空格，便于标题/原因含空格）。</summary>
    private static string[] SplitArgs(string args, int count)
    {
        if (string.IsNullOrWhiteSpace(args)) return Array.Empty<string>();
        var parts = args.Split(new[] { ' ' }, count, StringSplitOptions.RemoveEmptyEntries);
        return parts;
    }

    /// <summary>
    /// 系统频道 GM 指令限流：每通行证在 <see cref="GmCommandPolicy.ChatRateWindow"/> 内
    /// 最多受理 <see cref="GmCommandPolicy.ChatRateMax"/> 条。
    /// 超限返回 true（调用方静默吞没），并按 <see cref="GmCommandPolicy.ChatRateAuditInterval"/>
    /// 采样写一条审计，避免刷屏把审计表打爆。限流不计入安全违规计数/熔断。
    /// </summary>
    private async Task<bool> TryRejectByChatRateLimitAsync(
        GmChatCommandRequest request, string operationId, string commandName, string raw)
    {
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string key = request.PassportId ?? string.Empty;

        if (!_authority.State.ChatRateLimits.TryGetValue(key, out var limit))
        {
            limit = new GmChatRateLimitState();
            _authority.State.ChatRateLimits[key] = limit;
        }

        long cutoff = nowMs - (long)GmCommandPolicy.ChatRateWindow.TotalMilliseconds;
        limit.TimestampsMs.RemoveAll(t => t < cutoff);

        // 未超限：记录本次并放行。
        if (limit.TimestampsMs.Count < GmCommandPolicy.ChatRateMax)
        {
            limit.TimestampsMs.Add(nowMs);
            await _authority.WriteStateAsync();
            return false;
        }

        // 超限：按时间窗合并采样审计，避免频繁写库。
        if (nowMs - limit.LastAuditMs >= (long)GmCommandPolicy.ChatRateAuditInterval.TotalMilliseconds)
        {
            limit.LastAuditMs = nowMs;
            await _authority.WriteStateAsync();

            await AppendCommandAuditAsync(new GmCommandAuditEntity
            {
                OperationId = operationId,
                PassportId = request.PassportId,
                CharacterId = request.CharacterId,
                Command = commandName,
                Arguments = Truncate(raw, 2000),
                Result = 3,
                RiskLevel = 1,
                Detail = $"[RateLimited] {GmCommandPolicy.ChatRateWindow.TotalSeconds:0} 秒内超过 {GmCommandPolicy.ChatRateMax} 条指令",
                IpAddress = Truncate(request.IpAddress, 64),
                CreateTime = DateTime.UtcNow,
            });
        }

        return true;
    }

    private static GmOperationResult FailResult(string message) => new()
    {
        Success = false,
        ErrorMessage = message,
        OperationId = Guid.NewGuid().ToString("N"),
    };

    // ============================================================
    // 安全策略计数 + 熔断判定
    // ============================================================

    /// <summary>
    /// 记一次违规并检查是否达到熔断阈值。返回 true 表示应熔断该通行证。
    /// </summary>
    private async Task<bool> RecordViolationAndCheckRevokeAsync(
        GmChatCommandRequest request, string operationId, string command,
        string violationType, string detail, string raw, int riskLevel)
    {
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        if (!_authority.State.ViolationCounters.TryGetValue(request.PassportId, out var counter))
        {
            counter = new GmViolationCounter();
            _authority.State.ViolationCounters[request.PassportId] = counter;
        }

        counter.Consecutive++;
        counter.WindowTimestampsMs.Add(nowMs);
        // 裁掉窗口外的旧记录
        long cutoff = nowMs - (long)GmCommandPolicy.ViolationWindow.TotalMilliseconds;
        counter.WindowTimestampsMs.RemoveAll(t => t < cutoff);
        int windowCount = counter.WindowTimestampsMs.Count;

        bool shouldRevoke = GmCommandPolicy.ShouldRevoke(counter.Consecutive, counter.WindowTimestampsMs, nowMs);

        // 服务端安全风险日志：结构化 Warning（关键信息脱敏后写入）
        _logger.LogWarning(
            "[GmSecurityRisk] 命中安全策略。OpId={Op}, Type={Type}, Passport={Passport}, Character={Character}, " +
            "Command={Command}, Risk={Risk}, Consecutive={Consecutive}, Window5m={Window}, Raw={Raw}, Detail={Detail}, WillRevoke={Revoke}",
            operationId, violationType, MaskPassport(request.PassportId), request.CharacterId, command,
            riskLevel, counter.Consecutive, windowCount, Truncate(raw, 200), detail, shouldRevoke);

        // 违规记录落库（永久，服务端安全风险日志的持久化部分）
        if (_violationContext != null)
        {
            try
            {
                await _violationContext.AddAsync(new GmSecurityViolationEntity
                {
                    PassportId = request.PassportId,
                    CharacterId = request.CharacterId,
                    ViolationType = violationType,
                    Command = command,
                    KeyInfo = Truncate($"raw={raw}; detail={detail}; ip={request.IpAddress}", 1000),
                    TriggeredRevoke = shouldRevoke,
                    CreateTime = DateTime.UtcNow,
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[GmSecurityRisk] 违规记录落库失败（不阻断吞没）。Passport={Passport}",
                    MaskPassport(request.PassportId));
            }
        }

        if (shouldRevoke)
            counter.Revoked = true;

        await _authority.WriteStateAsync();
        return shouldRevoke;
    }

    private async Task ResetViolationCountersAsync(string passportId)
    {
        if (_authority.State.ViolationCounters.Remove(passportId))
            await _authority.WriteStateAsync();
    }

    // ============================================================
    // 通行证 GM 权限查询 / 授予 / 撤销
    //   权威层：Basic 库 Basic_Sys_User（按 PassportId 聚合该通行证下全部用户行）
    //   热  层：Redis（GmScriptAuthorityState.PassportGmCache，写穿 + TTL）
    // ============================================================

    /// <summary>GM 能力缓存有效期：授予/撤销会写穿缓存，这里只兜底"外部直接改库"造成的漂移。</summary>
    private static readonly TimeSpan PassportGmCacheTtl = TimeSpan.FromMinutes(1);

    /// <summary>缓存条目上限，防止长期运行把 Redis 热层撑大。</summary>
    private const int MaxPassportGmCacheEntries = 4096;

    public async Task<GmPassportGmStatus> GetPassportGmStatusAsync(string passportId)
    {
        await EnsureLoadedAsync();
        var gm = await LoadPassportGmAsync(passportId);
        _authority.State.ViolationCounters.TryGetValue(passportId, out var counter);

        return new GmPassportGmStatus
        {
            PassportId = passportId,
            IsGm = gm?.IsGm ?? false,
            GmLevel = gm?.GmLevel ?? 0,
            IsRevoked = gm?.RevokedAt != null || (counter?.Revoked ?? false),
            RevokedAt = gm?.RevokedAt,
            RevokedReason = gm?.RevokedReason ?? string.Empty,
            RecentViolations = counter?.WindowTimestampsMs.Count ?? 0,
            ConsecutiveViolations = counter?.Consecutive ?? 0,
        };
    }

    /// <inheritdoc />
    public async Task RefreshPassportGmCacheAsync(string passportId)
    {
        await EnsureLoadedAsync();
        await LoadPassportGmAsync(passportId, forceRefresh: true);
    }

    public async Task<GmOperationResult> RevokePassportGmAsync(string passportId, string reason, string operatorPassportId)
    {
        // 操作者鉴权：系统自动熔断（空串）跳过；否则操作者必须是 GM
        if (!string.IsNullOrWhiteSpace(operatorPassportId))
        {
            var op = await LoadPassportGmAsync(operatorPassportId);
            if (op == null || !op.IsGm || op.RevokedAt != null)
                return FailResult("操作者无 GM 权限");
        }

        bool ok = await ApplyRevokePassportAsync(passportId, reason, operatorPassportId);
        if (!ok)
            return FailResult("撤销失败：通行证下没有用户记录或仓储不可用");

        await AppendCommandAuditAsync(new GmCommandAuditEntity
        {
            OperationId = Guid.NewGuid().ToString("N"),
            PassportId = passportId,
            CharacterId = 0,
            Command = "RevokePassportGm",
            Arguments = Truncate(reason, 2000),
            Result = 1,
            RiskLevel = 1,
            Detail = $"撤销通行证 GM 权限，操作者={operatorPassportId}",
            CreateTime = DateTime.UtcNow,
        });

        _logger.LogWarning("[GmSecurityRisk] 通行证 GM 权限已撤销。Passport={Passport}, Reason={Reason}, Operator={Operator}",
            MaskPassport(passportId), reason, MaskPassport(operatorPassportId));
        return new GmOperationResult { Success = true, OperationId = Guid.NewGuid().ToString("N") };
    }

    public async Task<GmOperationResult> GrantPassportGmAsync(string passportId, int gmLevel, string reason, string operatorPassportId)
    {
        // 操作者鉴权（引导口子：空串仅允许系统使用，网络调用方不得传空串伪造系统）
        if (string.IsNullOrWhiteSpace(operatorPassportId))
            return FailResult("授予操作必须指定操作者");

        var op = await LoadPassportGmAsync(operatorPassportId);
        if (op == null || !op.IsGm || op.RevokedAt != null)
            return FailResult("操作者无 GM 权限");

        // 等级校验：范围合法 + 不能授予高于自身的等级（防低等级自提权/造脏数据）。
        if (gmLevel < 1 || gmLevel > GmCommandPolicy.MaxGmLevel)
            return FailResult($"GM 等级必须在 1..{GmCommandPolicy.MaxGmLevel} 之间");
        if (op.GmLevel < gmLevel)
            return FailResult("不能授予高于自身的 GM 等级");

        if (_userContext == null)
            return FailResult("用户仓储不可用");

        // 通行证主体口径：该通行证下所有用户行一并授予（撤销同理），角色切换/多端不会漏。
        var (updated, _) = await UpdatePassportGmRowsAsync(
            passportId, isGm: true, gmLevel: gmLevel, revokedAtUtc: null, revokedReason: string.Empty);
        if (updated == 0)
            return FailResult("目标通行证不存在");

        // 写穿 Redis 热层：避免紧随其后的 GM 指令读到过期缓存。
        await WritePassportGmCacheAsync(passportId, new GmPassportGmCacheEntry
        {
            Exists = true,
            IsGm = true,
            GmLevel = gmLevel,
            RevokedAt = null,
            RevokedReason = string.Empty,
            CachedAtUtc = DateTime.UtcNow,
        });

        // 恢复时清零违规计数
        await ResetViolationCountersAsync(passportId);

        await AppendCommandAuditAsync(new GmCommandAuditEntity
        {
            OperationId = Guid.NewGuid().ToString("N"),
            PassportId = passportId,
            CharacterId = 0,
            Command = "GrantPassportGm",
            Arguments = $"level={gmLevel}; reason={reason}",
            Result = 1,
            RiskLevel = 0,
            Detail = $"授予通行证 GM 权限（影响 {updated} 条用户记录），操作者={operatorPassportId}",
            CreateTime = DateTime.UtcNow,
        });

        _logger.LogWarning("通行证 GM 权限已授予。Passport={Passport}, Level={Level}, UserRows={Rows}, Operator={Operator}",
            MaskPassport(passportId), gmLevel, updated, MaskPassport(operatorPassportId));
        return new GmOperationResult { Success = true, OperationId = Guid.NewGuid().ToString("N") };
    }

    /// <summary>真正写回 Basic_Sys_User.IsGm=false + 熔断标记，并写穿 Redis 热层。返回是否成功。</summary>
    private async Task<bool> ApplyRevokePassportAsync(string passportId, string reason, string operatorPassportId)
    {
        if (_userContext == null) return false;

        // 热层里的集合字段可能是旧记录（反序列化后为 null），先补初始化再访问。
        await EnsureLoadedAsync();

        var revokedAtUtc = DateTime.UtcNow;
        string revokedReason = Truncate(reason, 200);

        // 等级保留（不置 0）：撤销是"收回能力"，历史等级留档便于复核与恢复。
        var (updated, keptLevel) = await UpdatePassportGmRowsAsync(
            passportId, isGm: false, gmLevel: null, revokedAtUtc: revokedAtUtc, revokedReason: revokedReason);
        if (updated == 0) return false;

        await WritePassportGmCacheAsync(passportId, new GmPassportGmCacheEntry
        {
            Exists = true,
            IsGm = false,
            GmLevel = keptLevel,
            RevokedAt = revokedAtUtc,
            RevokedReason = revokedReason,
            CachedAtUtc = DateTime.UtcNow,
        });

        if (_authority.State.ViolationCounters.TryGetValue(passportId, out var counter))
        {
            counter.Revoked = true;
            await _authority.WriteStateAsync();
        }
        return true;
    }

    /// <summary>
    /// <summary>
    /// 按通行证批量更新用户行的 GM 标记；返回受影响行数与该通行证下的最大 GM 等级
    /// （0 = 通行证下没有用户记录）。<paramref name="gmLevel"/> 传 null 表示保持原等级不变。
    /// </summary>
    private async Task<(int Updated, int MaxLevel)> UpdatePassportGmRowsAsync(
        string passportId, bool isGm, int? gmLevel, DateTime? revokedAtUtc, string revokedReason)
    {
        if (_userContext == null || string.IsNullOrWhiteSpace(passportId)) return (0, 0);

        var query = await _userContext.QueryAsync(u => u.PassportId == passportId, isTracking: true);
        var rows = query?.ToList();
        if (rows == null || rows.Count == 0) return (0, 0);

        int maxLevel = 0;
        foreach (var row in rows)
        {
            row.IsGm = isGm;
            if (gmLevel.HasValue) row.GmLevel = gmLevel.Value;
            row.GmRevokedAt = revokedAtUtc;
            row.GmRevokedReason = revokedReason ?? string.Empty;
            if (row.GmLevel > maxLevel) maxLevel = row.GmLevel;
            await _userContext.UpdateAsync(row, row.Id);
        }
        return (rows.Count, maxLevel);
    }

    /// <summary>
    /// 权威层读取：按 PassportId 取该通行证的全部用户行并聚合成通行证口径。
    /// 返回 null 表示查不到用户记录（或仓储不可用）。
    /// <para>
    /// 聚合规则（fail-closed）：任一行带熔断标记即视为该通行证已熔断；
    /// 否则任一行 IsGm=true 即具备 GM 能力；等级取各行之最大。
    /// </para>
    /// </summary>
    private async Task<GmPassportGmCacheEntry?> ReadPassportGmFromDbAsync(string passportId)
    {
        if (_userContext == null || string.IsNullOrWhiteSpace(passportId)) return null;

        try
        {
            var query = await _userContext.QueryAsync(u => u.PassportId == passportId);
            var rows = query?.ToList();
            if (rows == null || rows.Count == 0) return null;

            var gmRow = rows.Where(r => r.IsGm).OrderByDescending(r => r.GmLevel).FirstOrDefault();
            var revokedRow = rows.Where(r => r.GmRevokedAt != null)
                                 .OrderByDescending(r => r.GmRevokedAt)
                                 .FirstOrDefault();

            return new GmPassportGmCacheEntry
            {
                Exists = true,
                IsGm = gmRow != null && revokedRow == null,
                GmLevel = rows.Max(r => r.GmLevel),
                RevokedAt = revokedRow?.GmRevokedAt,
                RevokedReason = revokedRow?.GmRevokedReason ?? string.Empty,
                CachedAtUtc = DateTime.UtcNow,
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "查询通行证 GM 标记失败。Passport={Passport}", MaskPassport(passportId));
            return null;
        }
    }

    /// <summary>
    /// 缓存优先读取通行证 GM 能力：未过期读 Redis 热层，过期则回库并回填。
    /// 负缓存（查不到用户行）同样受 TTL 约束，避免刷无效通行证打穿到数据库。
    /// </summary>
    private async Task<GmPassportGmCacheEntry?> LoadPassportGmAsync(string passportId, bool forceRefresh = false)
    {
        if (string.IsNullOrWhiteSpace(passportId)) return null;

        await EnsureLoadedAsync();
        var cache = _authority.State.PassportGmCache;

        if (!forceRefresh
            && cache.TryGetValue(passportId, out var cached)
            && DateTime.UtcNow - cached.CachedAtUtc <= PassportGmCacheTtl)
        {
            return cached.Exists ? cached : null;
        }

        var fresh = await ReadPassportGmFromDbAsync(passportId);
        await WritePassportGmCacheAsync(passportId, fresh ?? new GmPassportGmCacheEntry
        {
            Exists = false,
            CachedAtUtc = DateTime.UtcNow,
        });
        return fresh;
    }

    /// <summary>写穿缓存（Redis 热层）。条目超上限时先清过期、再按写入时间淘汰最旧。</summary>
    private async Task WritePassportGmCacheAsync(string passportId, GmPassportGmCacheEntry entry)
    {
        if (string.IsNullOrWhiteSpace(passportId)) return;

        await EnsureLoadedAsync();
        var cache = _authority.State.PassportGmCache;
        cache[passportId] = entry;

        if (cache.Count > MaxPassportGmCacheEntries)
        {
            var now = DateTime.UtcNow;
            foreach (var key in cache.Where(kv => now - kv.Value.CachedAtUtc > PassportGmCacheTtl)
                                     .Select(kv => kv.Key).ToList())
                cache.Remove(key);

            if (cache.Count > MaxPassportGmCacheEntries)
            {
                foreach (var key in cache.OrderBy(kv => kv.Value.CachedAtUtc)
                                         .Take(cache.Count - MaxPassportGmCacheEntries)
                                         .Select(kv => kv.Key).ToList())
                    cache.Remove(key);
            }
        }

        await _authority.WriteStateAsync();
    }

    // ============================================================
    // 审计查询
    // ============================================================

    public async Task<GmCommandAuditRecord[]> QueryCommandAuditAsync(string passportId, DateTime? from, DateTime? to, int limit)
    {
        if (_commandAuditContext == null) return Array.Empty<GmCommandAuditRecord>();
        try
        {
            var query = await _commandAuditContext.QueryAsync(e =>
                (string.IsNullOrWhiteSpace(passportId) || e.PassportId == passportId)
                && (!from.HasValue || e.CreateTime >= from.Value)
                && (!to.HasValue || e.CreateTime <= to.Value));

            return query.OrderByDescending(e => e.CreateTime)
                .Take(Math.Clamp(limit, 1, 1000))
                .Select(e => new GmCommandAuditRecord
                {
                    OperationId = e.OperationId, PassportId = e.PassportId, CharacterId = e.CharacterId,
                    Command = e.Command, Arguments = e.Arguments, Result = e.Result, RiskLevel = e.RiskLevel,
                    Detail = e.Detail, IpAddress = e.IpAddress, CreateTime = e.CreateTime,
                }).ToArray();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "查询 GM 指令审计失败");
            return Array.Empty<GmCommandAuditRecord>();
        }
    }

    public async Task<GmSecurityViolationRecord[]> QuerySecurityViolationsAsync(string passportId, DateTime? from, int limit)
    {
        if (_violationContext == null) return Array.Empty<GmSecurityViolationRecord>();
        try
        {
            var query = await _violationContext.QueryAsync(e =>
                (string.IsNullOrWhiteSpace(passportId) || e.PassportId == passportId)
                && (!from.HasValue || e.CreateTime >= from.Value));

            return query.OrderByDescending(e => e.CreateTime)
                .Take(Math.Clamp(limit, 1, 1000))
                .Select(e => new GmSecurityViolationRecord
                {
                    PassportId = e.PassportId, CharacterId = e.CharacterId, ViolationType = e.ViolationType,
                    Command = e.Command, KeyInfo = e.KeyInfo, TriggeredRevoke = e.TriggeredRevoke,
                    CreateTime = e.CreateTime,
                }).ToArray();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "查询 GM 安全违规记录失败");
            return Array.Empty<GmSecurityViolationRecord>();
        }
    }

    // ============================================================
    // 审计写入 / 工具
    // ============================================================

    private async Task AppendCommandAuditAsync(GmCommandAuditEntity entity)
    {
        if (_commandAuditContext == null) return;
        try
        {
            await _commandAuditContext.AddAsync(entity);
        }
        catch (Exception ex)
        {
            // 审计落库失败不能吞掉整个 GM 指令结果，但必须留下服务端日志（合规要求）
            _logger.LogError(ex, "[GmAudit] GM 指令审计落库失败。OpId={Op}, Command={Command}, Passport={Passport}",
                entity.OperationId, entity.Command, MaskPassport(entity.PassportId));
        }
    }

    /// <summary>
    /// 常驻刷怪点指令：在当前 GM 角色的<b>权威位置</b>新增刷怪点（跨 DS 重启保留）。
    /// <para>
    /// 语法：
    /// <c>spawn mob &lt;模板ID&gt; &lt;等级&gt; &lt;最大数量&gt; &lt;活动半径米&gt;</c>
    /// <c>spawn npc &lt;模板ID&gt; [数量]</c>
    /// </para>
    /// 位置来自 <see cref="_positionStore"/>（DS 权威写回），不采信客户端上报坐标。
    /// </summary>
    private async Task<GmOperationResult> HandleSpawnPointCommandAsync(string args, long gmId)
    {
        string[] p = SplitArgs(args, 5);
        if (p.Length < 2)
            return FailResult("参数不足：spawn mob <模板ID> <等级> <最大数量> <活动半径米> / spawn npc <模板ID> [数量]");

        string kindToken = p[0].Trim();
        int kind;
        int templateId;
        int level = 0;
        int maxAlive = 1;
        float radius = 6f;   // SpawnPointConfig.Default.WanderRadius

        if (string.Equals(kindToken, "npc", StringComparison.OrdinalIgnoreCase))
        {
            kind = 2;   // ScriptedKind.Npc
            if (!int.TryParse(p[1], out templateId) || templateId <= 0)
                return FailResult("模板ID非法：spawn npc <模板ID> [数量]");
            if (p.Length > 2 && int.TryParse(p[2], out int npcCount))
                maxAlive = Math.Clamp(npcCount, 1, 8);
            radius = 0f;   // NPC 不游荡（与 DsWorldSession NPC 分支一致）
        }
        else if (string.Equals(kindToken, "mob", StringComparison.OrdinalIgnoreCase)
                 || string.Equals(kindToken, "monster", StringComparison.OrdinalIgnoreCase))
        {
            kind = 1;   // ScriptedKind.Monster
            if (p.Length < 5
                || !int.TryParse(p[1], out templateId) || templateId <= 0
                || !int.TryParse(p[2], out level) || level < 0
                || !int.TryParse(p[3], out maxAlive) || maxAlive <= 0
                || !float.TryParse(p[4], out radius) || radius < 0f)
                return FailResult("参数不足或非法：spawn mob <模板ID> <等级> <最大数量> <活动半径米>");
            maxAlive = Math.Clamp(maxAlive, 1, 64);
        }
        else
        {
            return FailResult("未知刷怪点类别（应为 mob 或 npc）：" + kindToken);
        }

        // 权威位置：GM 当前所在（ECS Z-up）。取不到就拒绝，绝不用客户端上报坐标。
        var position = _positionStore != null
            ? await _positionStore.GetPositionAsync(gmId)
            : null;
        if (position == null)
            return FailResult("无法获取操作者权威位置（角色未进场或位置存储不可用）");

        if (_shardRouter == null)
            return FailResult("ShardRouter 未注入，无法确定刷怪点所属分片");

        long shardId = _shardRouter.Resolve(gmId);
        var overlay = GrainFactory.GetGrain<IWorldOverlayGrain>(shardId);
        long spawnPointId = await overlay.AddSpawnPointAsync(new GmWorldSpawnPointRequest
        {
            ShardId = shardId,
            Kind = kind,
            TemplateId = templateId,
            Level = level,
            MaxAlive = maxAlive,
            WanderRadiusMeters = radius,
            X = position.Value.X,
            Y = position.Value.Y,
            Z = position.Value.Z,
            OwnerCharacterId = gmId,
        });

        if (spawnPointId == 0)
            return FailResult("刷怪点写入失败（权威层不可用或参数被拒）");

        _logger.LogInformation(
            "[GmSpawnPoint] 新增常驻刷怪点。SpawnPointId={SpawnId}, Shard={Shard}, Kind={Kind}, Template={Template}, Level={Level}, MaxAlive={MaxAlive}, Radius={Radius}, GmId={GmId}",
            spawnPointId, shardId, kind, templateId, level, maxAlive, radius, gmId);

        return new GmOperationResult
        {
            Success = true,
            OperationId = spawnPointId.ToString(),
        };
    }

    private static string Truncate(string? value, int max) =>
        string.IsNullOrEmpty(value) ? string.Empty : (value.Length <= max ? value : value.Substring(0, max));

    /// <summary>通行证 ID 脱敏（日志里只留前后各 4 位）。</summary>
    private static string MaskPassport(string? id)
    {
        if (string.IsNullOrEmpty(id)) return string.Empty;
        if (id.Length <= 8) return new string('*', id.Length);
        return id.Substring(0, 4) + "****" + id.Substring(id.Length - 4);
    }
}
