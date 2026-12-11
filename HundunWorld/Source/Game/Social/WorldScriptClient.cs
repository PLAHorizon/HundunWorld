using FlaxEngine;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using HundunWorld.Game.PCG;
using HundunWorld.Game.Social;
using ManagedHundunWorld.Network.Handlers;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace HundunWorld.Game.Chat
{
    /// <summary>
    /// 脚本化世界生成的客户端入口：把聊天框里的 <c>/xxx</c> 指令拆成
    /// <see cref="GmScriptCommandMessage"/> 上行，并把服务端回包写回聊天日志。
    /// <para>
    /// 客户端<b>只做拆分</b>：模板是否存在、数量/半径/TTL 是否越界、有没有权限，全部由
    /// Grain 裁决（见 <c>WorldScriptCommandHandler</c>）。这里不复刻任何校验，避免双端口径漂移。
    /// </para>
    /// </summary>
    /// <remarks>
    /// 与 <see cref="ChatClient"/> 同处 <c>HundunWorld.Game.Chat</c>：指令回显要走聊天日志，
    /// 且该命名空间能屏蔽 <c>HundunWorld.Game.Social.ChatChannel</c> 的同名遮蔽问题。
    /// </remarks>
    public sealed class WorldScriptClient
    {
        public static WorldScriptClient Instance { get; } = new WorldScriptClient();

        private static readonly char[] WhiteSpaces = { ' ', '\t' };

        // 回包可能因断线丢失：待配对请求带时间戳，超龄即清理，字典不会无界增长。
        private static readonly TimeSpan PendingTtl = TimeSpan.FromSeconds(30);

        private readonly object _gate = new object();
        private readonly Dictionary<long, PendingRequest> _pending = new Dictionary<long, PendingRequest>();
        private WorldScriptMessageHandler _handler;
        private long _lastRequestId;

        /// <summary>单调递增的请求序号：服务端原样回填，用于把结果回包配对到本地指令。</summary>
        private static long NextRequestId => Interlocked.Increment(ref Instance._lastRequestId);

        private WorldScriptClient() { }

        private readonly struct PendingRequest
        {
            public readonly string Command;
            public readonly ScriptOp Op;
            public readonly long SentTicks;

            /// <summary>
            /// 静默请求：成功回包不写聊天（进入世界时的自动补发用）。
            /// 失败仍然回显——"世界没对齐"这件事必须让玩家/操作者看见。
            /// </summary>
            public readonly bool Silent;

            public PendingRequest(string command, ScriptOp op, bool silent = false)
            {
                Command = command;
                Op = op;
                SentTicks = DateTime.UtcNow.Ticks;
                Silent = silent;
            }
        }

        /// <summary>惰性挂接网络处理器（首次执行指令或重连后可再次调用；幂等）。</summary>
        public void EnsureAttached()
        {
            var nm = HundunWorldGame.Instance?.NetworkManager;
            var handler = nm?.GetHandler<WorldScriptMessageHandler>();
            if (handler == null || ReferenceEquals(handler, _handler))
                return;

            if (_handler != null)
                _handler.ScriptResultReceived -= OnScriptResult;

            _handler = handler;
            _handler.ScriptResultReceived += OnScriptResult;
        }

        /// <summary>
        /// 进入玩法世界时<b>静默</b>向服务端要一次当前 PCG 场景文档。
        /// <para>
        /// 广播只送达"推送那一刻在线的人"，晚加入/重连的客户端手上什么都没有；
        /// 没有这一次补发，同一张地图上两拨玩家会站在两个世界里。
        /// 回执成功不写聊天，失败才提示；文档本身走 <c>PcgSceneUpdateMessage</c> 那条下行，
        /// 与广播是同一条落地路径。
        /// </para>
        /// </summary>
        public bool RequestPcgSyncSilently()
        {
            EnsureAttached();

            var nm = HundunWorldGame.Instance?.NetworkManager;
            if (nm == null)
                return false;

            var cmd = New(ScriptOp.WorldPcgSync, ScriptedKind.None);

            lock (_gate)
            {
                PruneExpired();
                _pending[cmd.RequestId] = new PendingRequest("/pcg sync", cmd.Op, silent: true);
            }

            _ = DeliverAsync(cmd, "/pcg sync");
            return true;
        }

        /// <summary>
        /// 登记"这个连接关心哪些区域"。换区时调用；服务端据此只把该区的更新推给这里。
        /// 失败不提示（下一次换区会重报），成功也不写聊天——它是心跳级的动作。
        /// </summary>
        public bool SubscribeRegions(IReadOnlyList<long> regionIds)
        {
            EnsureAttached();

            if (HundunWorldGame.Instance?.NetworkManager == null)
                return false;

            var cmd = New(ScriptOp.WorldPcgSubscribe, ScriptedKind.None);
            cmd.RegionIds = regionIds is null ? Array.Empty<long>() : System.Linq.Enumerable.ToArray(regionIds);

            lock (_gate)
            {
                PruneExpired();
                _pending[cmd.RequestId] = new PendingRequest("/pcg sub", cmd.Op, silent: true);
            }

            _ = DeliverAsync(cmd, "/pcg sub");
            return true;
        }

        /// <summary>静默对齐某个区域（换区/进入世界时用）。</summary>
        public bool RequestPcgRegionSyncSilently(long regionId)
        {
            EnsureAttached();

            if (HundunWorldGame.Instance?.NetworkManager == null || regionId == 0)
                return false;

            var cmd = New(ScriptOp.WorldPcgRegionSync, ScriptedKind.None);
            cmd.RegionId = regionId;

            lock (_gate)
            {
                PruneExpired();
                _pending[cmd.RequestId] = new PendingRequest($"/pcg pull {regionId}", cmd.Op, silent: true);
            }

            _ = DeliverAsync(cmd, $"/pcg pull {regionId}");
            return true;
        }

        /// <summary>申请区域编辑租约（面板/命令共用）。</summary>
        public bool RequestPcgRegionEdit(long regionId)
        {
            EnsureAttached();

            if (HundunWorldGame.Instance?.NetworkManager == null || regionId == 0)
                return false;

            var cmd = New(ScriptOp.WorldPcgEdit, ScriptedKind.None);
            cmd.RegionId = regionId;

            lock (_gate)
            {
                PruneExpired();
                _pending[cmd.RequestId] = new PendingRequest($"/pcg edit {regionId}", cmd.Op);
            }

            _ = DeliverAsync(cmd, $"/pcg edit {regionId}");
            return true;
        }

        /// <summary>提交一版区域文档（面板/命令共用）。</summary>
        public bool CommitPcgRegion(long regionId, string document, int baseRevision, string contentHash)
        {
            EnsureAttached();

            if (HundunWorldGame.Instance?.NetworkManager == null || regionId == 0 || string.IsNullOrEmpty(document))
                return false;

            var cmd = New(ScriptOp.WorldPcgCommit, ScriptedKind.None);
            cmd.RegionId = regionId;
            cmd.SceneDocument = document;
            cmd.ExpectedRevision = baseRevision;
            cmd.SceneChecksum = contentHash ?? string.Empty;

            lock (_gate)
            {
                PruneExpired();
                _pending[cmd.RequestId] = new PendingRequest($"/pcg commit {regionId}", cmd.Op);
            }

            _ = DeliverAsync(cmd, $"/pcg commit {regionId}");
            return true;
        }

        /// <summary>回滚到某个历史修订（服务端会生成一个更新的修订号）。</summary>
        public bool RollbackPcgRegion(long regionId, int targetRevision)
        {
            EnsureAttached();

            if (HundunWorldGame.Instance?.NetworkManager == null || regionId == 0 || targetRevision <= 0)
                return false;

            var cmd = New(ScriptOp.WorldPcgRollback, ScriptedKind.None);
            cmd.RegionId = regionId;
            cmd.ExpectedRevision = targetRevision;

            lock (_gate)
            {
                PruneExpired();
                _pending[cmd.RequestId] = new PendingRequest($"/pcg rollback {regionId} {targetRevision}", cmd.Op);
            }

            _ = DeliverAsync(cmd, $"/pcg rollback {regionId} {targetRevision}");
            return true;
        }

        /// <summary>
        /// 尝试把输入当指令执行。返回 true 表示这是斜杠指令（调用方据此不再发送聊天），
        /// 无论指令本身是否合法——语法错误已在聊天日志里回显。
        /// </summary>
        public bool TryHandleCommand(string text)
        {
            var raw = (text ?? string.Empty).Trim();
            if (raw.Length < 2 || raw[0] != '/')
                return false;

            EnsureAttached();

            var parts = raw.Split(WhiteSpaces, StringSplitOptions.RemoveEmptyEntries);
            var verb = parts[0].Substring(1).ToLowerInvariant();

            switch (verb)
            {
                case "spawn": return HandleSpawn(parts, raw);
                case "event": return HandleEvent(parts, raw);
                case "trigger": return HandleTrigger(parts, raw);
                case "despawn": return HandleDespawn(parts, raw);
                case "scriptperm": return Submit(New(ScriptOp.Query, ScriptedKind.None), raw);
                case "grant": return HandleGrant(parts, raw);
                case "revoke": return HandleRevoke(parts, raw);
                case "audit": return HandleAudit(parts, raw);
                case "pcg": return HandlePcg(parts, raw);
                case "weather": return WeatherCommandClient.Handle(parts, raw);
                default:
                    Echo($"{raw}：未知指令。可用 /spawn monster|npc、/event、/trigger、/despawn <实体ID>|mine、"
                         + "/scriptperm、/grant、/revoke、/audit、/pcg push|sync|status。");
                    return true;
            }
        }

        #region 解析

        private bool HandleSpawn(string[] parts, string raw)
        {
            if (parts.Length < 3)
                return Reject(raw, "用法：/spawn monster <模板> [数量] [x,y,z] [存活秒] 或 /spawn npc <模板> [x,y,z]。坐标填你在场景里看到的 xyz。");

            var kind = parts[1].ToLowerInvariant();
            if (kind == "monster")
            {
                var cmd = New(ScriptOp.Spawn, ScriptedKind.Monster);
                cmd.TemplateKey = parts[2];

                // 坐标可省，后续裸数字无法按下标定位：按出现顺序归位，先数量后存活秒。
                int seenNumbers = 0;
                for (int i = 3; i < parts.Length; i++)
                {
                    if (parts[i].IndexOf(',') >= 0)
                    {
                        if (!TryApplyPosition(cmd, parts[i]))
                            return Reject(raw, "坐标需为 x,y,z 三段数字（服务端 Z-up 坐标，米）。");
                        continue;
                    }
                    if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
                        return Reject(raw, $"无法识别的参数：{parts[i]}。");
                    if (seenNumbers++ == 0) cmd.Count = n;
                    else cmd.TtlSeconds = n;
                }
                return Submit(cmd, raw);
            }

            if (kind == "npc")
            {
                var cmd = New(ScriptOp.Spawn, ScriptedKind.Npc);
                cmd.TemplateKey = parts[2];
                for (int i = 3; i < parts.Length; i++)
                {
                    if (!TryApplyPosition(cmd, parts[i]))
                        return Reject(raw, "NPC 只接受可选坐标 x,y,z（数量与 TTL 由模板决定）。");
                }
                return Submit(cmd, raw);
            }

            return Reject(raw, $"未知生成类别：{parts[1]}（可用 monster / npc）。");
        }

        private bool HandleEvent(string[] parts, string raw)
        {
            if (parts.Length < 2)
                return Reject(raw, "用法：/event <模板> [x,y,z] [半径]。");

            var cmd = New(ScriptOp.Spawn, ScriptedKind.Event);
            cmd.TemplateKey = parts[1];
            for (int i = 2; i < parts.Length; i++)
            {
                if (parts[i].IndexOf(',') >= 0)
                {
                    if (!TryApplyPosition(cmd, parts[i]))
                        return Reject(raw, "坐标需为 x,y,z 三段数字（服务端 Z-up 坐标，米）。");
                    continue;
                }
                if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var radius))
                    return Reject(raw, $"无法识别的参数：{parts[i]}。");
                cmd.Radius = radius;
            }
            return Submit(cmd, raw);
        }

        private bool HandleTrigger(string[] parts, string raw)
        {
            if (parts.Length < 4)
                return Reject(raw, "用法：/trigger <模板> <x,y,z> <半径> [once|repeat] [存活秒] [冷却秒]。坐标填你在场景里看到的 xyz。");

            var cmd = New(ScriptOp.Spawn, ScriptedKind.TriggerZone);
            cmd.TemplateKey = parts[1];
            // 触发区域必须显式给定点位（缺省点会落在角色脚下，语义上不是"区域"）。
            if (!TryApplyPosition(cmd, parts[2]))
                return Reject(raw, "坐标需为 x,y,z 三段数字（服务端 Z-up 坐标，米）。");
            if (!float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var triggerRadius))
                return Reject(raw, "半径需为数字（米）。");
            cmd.Radius = triggerRadius;

            int seenNumbers = 0;
            for (int i = 4; i < parts.Length; i++)
            {
                var token = parts[i].ToLowerInvariant();
                if (token == "once") { cmd.TriggerMode = ScriptTriggerMode.Once; continue; }
                if (token == "repeat") { cmd.TriggerMode = ScriptTriggerMode.Repeat; continue; }
                if (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
                    return Reject(raw, $"无法识别的参数：{parts[i]}。");
                if (seenNumbers++ == 0) cmd.TtlSeconds = n;
                else cmd.CooldownSeconds = n;
            }
            return Submit(cmd, raw);
        }

        private bool HandleDespawn(string[] parts, string raw)
        {
            if (parts.Length < 2)
                return Reject(raw, "用法：/despawn <实体ID>（需'清除他人生成物'位）或 /despawn mine（需'清除本人生成物'位）。");

            if (parts[1].ToLowerInvariant() == "mine")
                return Submit(New(ScriptOp.DespawnMine, ScriptedKind.None), raw);

            if (!ulong.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var entityId))
                return Reject(raw, $"实体 ID 需为非负整数：{parts[1]}。");

            var cmd = New(ScriptOp.Despawn, ScriptedKind.None);
            cmd.TargetEntityId = entityId;
            return Submit(cmd, raw);
        }

        /// <summary>
        /// /grant &lt;角色ID|通行证ID&gt; &lt;权限位数值&gt; [有效小时]
        /// <para>
        /// 授权主体支持两种：角色（纯数字）与<b>通行证</b>（<c>p:通行证ID</c> / <c>@self</c>，
        /// 或直接写非数字的通行证名）。通行证授权下该账号的所有角色共享权限位——
        /// 换角色、换设备都不必重新授予。
        /// </para>
        /// <para>
        /// 授权面刻意留在游戏内指令这条链上（客户端 → GameGateway → Grain）：<b>不新增 HTTP 管理端点</b>。
        /// 页面/工具做管理只是表现层的事，权限判定的入口必须只有一个。
        /// </para>
        /// </summary>
        private bool HandleGrant(string[] parts, string raw)
        {
            if (parts.Length < 3)
                return Reject(raw,
                    "用法：/grant <角色ID|p:通行证ID|@self> <权限位数值> [有效小时，0=不过期]。\n" +
                    "例：/grant @self 28671 0（向本人通行证授予 GameMaster，之后该账号所有角色都可用）。");

            var cmd = New(ScriptOp.Grant, ScriptedKind.None);

            if (!TryApplyGrantTarget(cmd, parts[1]))
                return Reject(raw, "目标需为角色ID（纯数字），或通行证（p:<通行证ID> / @self / 非数字通行证名）。");

            if (!uint.TryParse(parts[2], out var flags) || flags == 0)
                return Reject(raw, "权限位需为正的无符号整数（按位相加）。");

            var hours = 168;
            if (parts.Length >= 4 && (!int.TryParse(parts[3], out hours) || hours < 0))
                return Reject(raw, "有效小时需为非负整数。");

            cmd.RequestedFlags = flags;
            cmd.TtlHours = hours;
            return Submit(cmd, raw);
        }

        /// <summary>/revoke [角色ID|p:通行证ID|@self]：省略时回收本人授权。</summary>
        private bool HandleRevoke(string[] parts, string raw)
        {
            var cmd = New(ScriptOp.Revoke, ScriptedKind.None);

            if (parts.Length >= 2)
            {
                if (!TryApplyGrantTarget(cmd, parts[1]))
                    return Reject(raw, "目标需为角色ID（纯数字），或通行证（p:<通行证ID> / @self / 非数字通行证名）。");
            }

            return Submit(cmd, raw);
        }

        /// <summary>
        /// 解析授权目标：<c>@self</c> 交给网关替换为调用者通行证；
        /// <c>p:</c> 前缀或非数字视为通行证；纯数字视为角色 ID。
        /// </summary>
        private static bool TryApplyGrantTarget(GmScriptCommandMessage cmd, string token)
        {
            if (string.IsNullOrWhiteSpace(token))
                return false;

            if (string.Equals(token, "@self", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(token, "self", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(token, "me", StringComparison.OrdinalIgnoreCase))
            {
                cmd.TargetPassportId = "@self";
                return true;
            }

            if (token.StartsWith("p:", StringComparison.OrdinalIgnoreCase) ||
                token.StartsWith("passport:", StringComparison.OrdinalIgnoreCase))
            {
                string id = token.Substring(token.IndexOf(':') + 1).Trim();
                if (id.Length == 0) return false;
                cmd.TargetPassportId = id;
                return true;
            }

            if (long.TryParse(token, out var characterId))
            {
                if (characterId <= 0) return false;
                cmd.TargetOperatorId = characterId;
                return true;
            }

            // 非数字 = 通行证名（例如账号名），直接按通行证授权。
            cmd.TargetPassportId = token;
            return true;
        }

        /// <summary>/audit [条数]：查最近若干条脚本授权/操作审计。</summary>
        private bool HandleAudit(string[] parts, string raw)
        {
            var cmd = New(ScriptOp.Audit, ScriptedKind.None);

            if (parts.Length >= 2 && (!int.TryParse(parts[1], out var limit) || limit <= 0 || limit > 200))
                return Reject(raw, "条数需在 1 ~ 200。");
            else if (parts.Length >= 2)
                cmd.AuditLimit = int.Parse(parts[1]);

            return Submit(cmd, raw);
        }

        /// <summary>
        /// /pcg ...：场景文档通道（整场景）与区域内容通道（按区分片）。
        /// <para>
        /// 区域通道的提交是<b>乐观并发</b>：本地必须先对齐到服务器当前版本（<c>/pcg pull</c>），
        /// 再推"当前 + 1"。不对齐时服务端回 <c>StaleRevision</c> 并附当前版本号——
        /// 那是唯一能防止"两台机器同时改、后到的那份覆盖掉先到的"的机制。
        /// </para>
        /// </summary>
        private bool HandlePcg(string[] parts, string raw)
        {
            var sub = parts.Length >= 2 ? parts[1].ToLowerInvariant() : "status";

            switch (sub)
            {
                case "status":
                {
                    // 五条状态各自独立取值：任一子系统的 StatusText 抛异常，不能让后面几条整段消失
                    // （那种"只回了半句、或者干脆没动静"最容易被当成指令没生效）。
                    // 同时双写日志：发布版里聊天「系统」频道可能被频道过滤或静音，
                    // 那 5 行会被 ChatClient.Add 直接丢弃，日志才是稳定可见的那一份。
                    StatusLine("/pcg status", PcgSceneClientBridge.StatusText);
                    StatusLine("/pcg status（区域）", RegionContentRuntime.StatusText);
                    StatusLine("/pcg status（线上内容）", PcgLiveClientBridge.StatusText);
                    StatusLine("/pcg status（四季森林）", SeasonForestDemo.Describe);
                    StatusLine("/pcg status（气候）", PcgLiveClimateExport.Describe);
                    return true;
                }

                case "season":
                {
                    if (SeasonForestDemo.Instance == null)
                        return Reject(raw, "当前场景没有挂 SeasonForestDemo（World 场景出生点旁的那个脚本）。");

                    string name = parts.Length >= 3 ? parts[2] : "next";

                    if (!SeasonForestDemo.TrySetSeasonByName(name))
                        return Reject(raw, "用法：/pcg season spring|summer|autumn|winter|next（也可写 春/夏/秋/冬）。");

                    Echo($"/pcg season → {SeasonForestDemo.Describe()}");
                    return true;
                }

                case "sync":
                    return Submit(New(ScriptOp.WorldPcgSync, ScriptedKind.None), raw);

                case "push":
                {
                    if (parts.Length < 3)
                        return Reject(raw, "用法：/pcg push <文档名>（先 /pcg sync 把本地对齐到服务器当前版本）。");

                    if (!PcgSceneClientBridge.TryBuildPush(parts[2], out string document, out int expected,
                            out string checksum, out string error))
                    {
                        return Reject(raw, error);
                    }

                    var cmd = New(ScriptOp.WorldPcg, ScriptedKind.None);
                    cmd.SceneDocument = document;
                    cmd.ExpectedRevision = expected;
                    cmd.SceneChecksum = checksum;
                    return Submit(cmd, raw);
                }

                case "edit":
                {
                    if (!TryRegionId(parts, out long regionId, out string why))
                        return Reject(raw, why);

                    var cmd = New(ScriptOp.WorldPcgEdit, ScriptedKind.None);
                    cmd.RegionId = regionId;
                    return Submit(cmd, raw);
                }

                case "pull":
                {
                    if (!TryRegionId(parts, out long regionId, out string why))
                        return Reject(raw, why);

                    var cmd = New(ScriptOp.WorldPcgRegionSync, ScriptedKind.None);
                    cmd.RegionId = regionId;
                    return Submit(cmd, raw);
                }

                case "commit":
                {
                    if (!TryRegionId(parts, out long regionId, out string why))
                        return Reject(raw, why);

                    if (!RegionContentRuntime.TryBuildCommit(regionId, out string document, out int baseRevision,
                            out string checksum, out string error))
                    {
                        return Reject(raw, error);
                    }

                    var cmd = New(ScriptOp.WorldPcgCommit, ScriptedKind.None);
                    cmd.RegionId = regionId;
                    cmd.SceneDocument = document;
                    cmd.ExpectedRevision = baseRevision;
                    cmd.SceneChecksum = checksum;
                    return Submit(cmd, raw);
                }

                case "climate":
                {
                    // 气候快照：把游戏日历/天气系统的当刻结论交给离线出包工具（--climate-from）。
                    // export 才落盘；不落盘时只打印，便于"先看一眼对不对"。
                    bool export = parts.Length >= 3 &&
                                  string.Equals(parts[2], "export", StringComparison.OrdinalIgnoreCase);

                    if (!export)
                    {
                        Echo($"/pcg climate：{PcgLiveClimateExport.Describe()}");
                        return true;
                    }

                    if (!PcgLiveClimateExport.TryWrite(out string path, out string error))
                        return Reject(raw, error);

                    Echo($"/pcg climate → 已写出 {path}");
                    return true;
                }

                case "manifest":
                    return Submit(New(ScriptOp.WorldPcgManifest, ScriptedKind.None), raw);

                case "audit":
                {
                    if (!TryRegionId(parts, out long regionId, out string why))
                        return Reject(raw, why);

                    var auditCmd = New(ScriptOp.WorldPcgAudit, ScriptedKind.None);
                    auditCmd.RegionId = regionId;

                    // 可选条数：/pcg audit <区域> [条数]，缺省沿用服务端 20 条上限。
                    if (parts.Length >= 4 &&
                        int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int auditLimit) &&
                        auditLimit > 0)
                    {
                        auditCmd.AuditLimit = auditLimit;
                    }

                    return Submit(auditCmd, raw);
                }

                case "rollback":
                {
                    if (!TryRegionId(parts, out long regionId, out string why))
                        return Reject(raw, why);

                    if (parts.Length < 4 ||
                        !int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int target) ||
                        target <= 0)
                    {
                        return Reject(raw, "用法：/pcg rollback <区域ID> <目标修订号>（修订号从 /pcg status 的历史里看）。");
                    }

                    var cmd = New(ScriptOp.WorldPcgRollback, ScriptedKind.None);
                    cmd.RegionId = regionId;
                    cmd.ExpectedRevision = target;
                    return Submit(cmd, raw);
                }

                case "sub":
                {
                    var driver = FindNearFieldDriver();
                    if (driver == null)
                        return Reject(raw, "场景里没有 PlanetNearFieldDriver，不知道该订阅哪个区。");

                    return SubscribeRegions(new[] { driver.CurrentFrame.Key.ToId() });
                }

                case "panel":
                    HundunWorld.Game.UI.Ink.PcgGmPanel.Toggle();
                    return true;

                default:
                    return Reject(raw,
                        "用法：/pcg push <文档> | /pcg sync | /pcg status | " +
                        "/pcg edit|pull|commit <区域ID> | /pcg rollback <区域ID> <版本> | " +
                        "/pcg manifest | /pcg sub | /pcg panel | /pcg season <春|夏|秋|冬|next> | " +
                        "/pcg climate [export]。");
            }
        }

        private static bool TryRegionId(string[] parts, out long regionId, out string error)
        {
            regionId = 0;
            error = null;

            if (parts.Length < 3 || !long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out regionId)
                || regionId <= 0)
            {
                error = "区域ID 必须是正整数（可用 /pcg sub 或 /pcg manifest 查）。";
                return false;
            }

            return true;
        }

        private static HundunWorld.Game.Planet.PlanetNearFieldDriver FindNearFieldDriver()
        {
            var actors = Level.GetActors<Actor>();

            if (actors == null)
                return null;

            for (int i = 0; i < actors.Length; i++)
            {
                var driver = actors[i].GetScript<HundunWorld.Game.Planet.PlanetNearFieldDriver>();

                if (driver != null && driver.Enabled)
                    return driver;
            }

            return null;
        }

        private static GmScriptCommandMessage New(ScriptOp op, ScriptedKind kind) => new GmScriptCommandMessage
        {
            RequestId = NextRequestId,
            Op = op,
            Kind = kind,
        };

        /// <summary>
        /// 解析并写入 <c>x,y,z</c>。坐标缺省时调用方不写 <see cref="GmScriptCommandMessage.HasPosition"/>
        /// （保持 false）——服务端据此采用该角色的<b>权威坐标</b>，这里绝不用本地演员位置顶替，
        /// 否则等于把"我在哪"交给客户端断言。
        /// <para>
        /// <b>输入用的是玩家在游戏里看到的坐标（Flax Y-up：Y 是上下），发出去前换成服务端口径</b>
        /// （ECS Z-up：Y 是前后、Z 是上下）。DS 的生成点、触发区域球心、距离校验基准全在 Z-up 空间，
        /// 而快照下发给客户端时才换回 Y-up；不换这一刀，"<code>x,y,z</code>"里的高低与前后会互换，
        /// 生成点落到错处、距离校验也会把同一位置算成几十米外。与
        /// <c>HundunWorldGame</c> 收快照时的 <c>(x, z, y)</c> 正好对称。
        /// </para>
        /// </summary>
        private static bool TryApplyPosition(GmScriptCommandMessage cmd, string token)
        {
            var comps = token.Split(',');
            if (comps.Length != 3) return false;
            if (!float.TryParse(comps[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)) return false;
            if (!float.TryParse(comps[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)) return false;
            if (!float.TryParse(comps[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var z)) return false;

            cmd.X = x;
            cmd.Y = z; // 服务端 Y（前后）← 客户端 Z（前后）
            cmd.Z = y; // 服务端 Z（上下）← 客户端 Y（上下）
            cmd.HasPosition = true;
            return true;
        }

        #endregion

        #region 上行与回显

        private bool Submit(GmScriptCommandMessage cmd, string raw)
        {
            var nm = HundunWorldGame.Instance?.NetworkManager;
            if (nm == null)
                return Reject(raw, "网络未就绪，指令未发送。");

            // 记下原始指令与操作类别：回包只带 RequestId，靠它把结果配对回指令文本并决定回显粒度。
            lock (_gate)
            {
                PruneExpired();
                _pending[cmd.RequestId] = new PendingRequest(raw, cmd.Op);
            }

            // 没有送达回执就不能算"已发出"：DeliverAsync 会撤配对记录并如实回显，
            // 避免操作者以为指令已在执行（真正的成败结论仍只认服务端回包）。
            _ = DeliverAsync(cmd, raw);
            return true;
        }

        private async Task DeliverAsync(GmScriptCommandMessage cmd, string raw)
        {
            bool delivered;
            try
            {
                delivered = await HundunWorldGame.Instance.NetworkManager.SendAsync(cmd);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[WorldScriptClient] 指令上行异常: {ex.Message}");
                delivered = false;
            }

            if (delivered) return;

            lock (_gate) _pending.Remove(cmd.RequestId);
            Echo($"{raw}：指令未能送达服务器（连接不可用）。");
        }

        private bool Reject(string raw, string reason)
        {
            Echo($"{raw}：{reason}");
            return true;
        }

        private void OnScriptResult(GmScriptResultMessage result)
        {
            if (result == null) return;

            string command = null;
            bool isQuery = false;
            bool silent = false;
            ScriptOp op = default;
            lock (_gate)
            {
                if (_pending.TryGetValue(result.RequestId, out var pending))
                {
                    command = pending.Command;
                    isQuery = pending.Op == ScriptOp.Query;
                    silent = pending.Silent;
                    op = pending.Op;
                    _pending.Remove(result.RequestId);
                }
            }

            // 自动补发的成功回执不写聊天：每次进世界都刷一行"已同步"只会变成噪声。
            // 失败不走这条分支（下面照常回显原因），"世界没对齐"必须让人看见。
            if (silent && result.Success)
            {
                Debug.Log($"[WorldScriptClient] 自动补发场景文档 → 版本 #{result.SceneRevision}");
                return;
            }

            // 区域通道：租约/补发回来的文档要留在本地，GM 才能在它上面继续改。
            if (result.Success && result.RegionId != 0 && !string.IsNullOrEmpty(result.RegionDocument))
            {
                RegionContentRuntime.AcceptLeaseDocument(result.RegionId, result.RegionDocument, result.SceneRevision);
            }

            // 租约被拒：把原因送回面板。只写聊天日志的话，面板会永远停在"已请求…"。
            if (!result.Success && (op == ScriptOp.WorldPcgEdit ||
                                    (command != null && command.StartsWith("/pcg edit", StringComparison.Ordinal))))
            {
                RegionContentRuntime.OnEditRejected(result.RegionId, ServerText(result));
            }

            if (result.Success && command != null && command.StartsWith("/pcg pull", StringComparison.Ordinal))
            {
                if (RegionContentRuntime.TryWriteDocToDisk(result.RegionId, out string path, out string writeError))
                    Debug.Log($"[WorldScriptClient] 区域 {result.RegionId} 已导出到 {path}");
                else
                    Debug.LogWarning($"[WorldScriptClient] 区域文档导出失败：{writeError}");
            }

            // 审计：回执里带的是摘要表，展开成人能读的几行（谁/何时/多大）。
            if (result.Success && command != null && command.StartsWith("/pcg audit", StringComparison.Ordinal))
                EchoAuditDigest(result.RegionAudit);

            var head = string.IsNullOrEmpty(command) ? "脚本指令" : command;
            var text = $"{head} → {ServerText(result)}";

            if (!result.Success)
            {
                // 失败只回原因：服务端未走完裁决流程时 RemainingBudget 无意义，不拿来误导操作者。
                Echo($"{text}（原因码 {result.Reason}：{ReasonText(result.Reason)}）");
                return;
            }

            var extras = new List<string>();
            if (result.EntityIds != null && result.EntityIds.Count > 0)
                extras.Add($"实体ID：{string.Join(", ", result.EntityIds)}");

            // PCG 通道没有配额的语义，回显版本号；其余操作照旧报配额。
            if (result.SceneRevision > 0)
                extras.Add($"版本：#{result.SceneRevision}");
            else
                extras.Add($"剩余配额：{result.RemainingBudget}");

            // 查询才展开权限位：其余操作回显保持一行，避免刷屏。
            if (isQuery)
                extras.Add($"权限位：{FlagText(result.PermissionFlags)}");
            Echo($"{text}（{string.Join("，", extras)}）");
        }

        /// <summary>
        /// DS 执行完成后的<b>实体 ID 回执</b>（走同步通道的 ScriptedSpawnResult，比网关的受理回包更晚到）。
        /// <para>
        /// 分成两条是必要的：网关那条只代表"裁决通过、指令已投递"，而实体 ID 只有 DS 知道。
        /// 把两者混在一条上会让"已受理"谎报成"世界里已经有了"。
        /// </para>
        /// </summary>
        public void ApplySpawnResult(long requestId, ulong[] entityIds, bool removed)
        {
            if (requestId <= 0) return;

            var verb = removed ? "已清除" : "已生成";
            if (entityIds == null || entityIds.Length == 0)
            {
                Echo($"[脚本回执] {verb}：0 个实体（可能已被清理、超出上限或目标本就不存在）。");
                return;
            }

            // ID 用十进制打印：与 /despawn <id> 的解析口径一致，复制即可用。
            Echo($"[脚本回执] {verb} {entityIds.Length} 个实体：{string.Join(", ", entityIds)}"
                 + (removed ? string.Empty : "（可用 /despawn <id> 清除）"));
        }

        /// <summary>
        /// 审计回执展开成可读行：修订号、时间、操作者、字节数、内容哈希前 8 位、备注。
        /// <para>每行一条，最多 10 行——审计是用来判断"谁动了这片地"的，不是拿来刷屏的。</para>
        /// </summary>
        private void EchoAuditDigest(PcgRegionAuditEntryMessage[] rows)
        {
            if (rows == null || rows.Length == 0)
            {
                Echo("[PCG 审计] 该区域暂无历史记录。");
                return;
            }

            int shown = Math.Min(rows.Length, 10);
            for (int i = 0; i < shown; i++)
            {
                var row = rows[i];
                var at = DateTimeOffset.FromUnixTimeMilliseconds(row.CreatedAtUnixMs)
                                         .ToOffset(TimeSpan.FromHours(8))
                                         .ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
                string hash = string.IsNullOrEmpty(row.ContentHash)
                    ? "-"
                    : row.ContentHash.Substring(0, Math.Min(8, row.ContentHash.Length));
                string note = string.IsNullOrEmpty(row.Note) ? string.Empty : $" 「{row.Note}」";

                Echo($"[PCG 审计] #{row.Revision} {at} 操作者 {row.OperatorCharacterId} " +
                     $"{row.DocumentBytes}B 哈希 {hash}{note}");
            }

            if (rows.Length > shown)
                Echo($"[PCG 审计] ……共 {rows.Length} 条，只显示最近 {shown} 条。");
        }

        /// <summary>服务端 <c>Message</c> 是权威文案；缺失时按成败给一句兜底。</summary>
        private static string ServerText(GmScriptResultMessage result)            => string.IsNullOrWhiteSpace(result.Message)
                ? (result.Success ? "已完成。" : "未执行。")
                : result.Message;

        private static void Echo(string text)
        {
            try
            {
                ChatClient.Instance.AddLocalSystem(text);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[WorldScriptClient] 回显聊天日志失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 取一条状态并"双写"：聊天日志（可能被频道过滤/静音丢掉）+ 客户端日志（一定在）。
        /// </summary>
        /// <remarks>
        /// 取值本身也包在 try 里：<c>StatusText</c> 会去数场景里的 Actor、读地形与网络缓存，
        /// 任何一个子系统在打包版里状态异常（例如场景里没有对应组件）都可能抛出来。
        /// 若在 <see cref="Echo"/> 的实参里抛，异常会冒到指令分发之外，
        /// 表现就是"指令没反应、也没有任何提示"。
        /// </remarks>
        private static void StatusLine(string label, Func<string> read)
        {
            string text;

            try
            {
                text = read != null ? read() : "（无读取器）";
            }
            catch (Exception ex)
            {
                text = $"取值失败：{ex.GetType().Name}: {ex.Message}";
            }

            if (string.IsNullOrWhiteSpace(text))
                text = "（空）";

            Debug.Log($"[PCG] {label}：{text}");
            Echo($"{label}：{text}");
        }

        private void PruneExpired()
        {
            var cutoff = DateTime.UtcNow.Subtract(PendingTtl).Ticks;
            if (_pending.Count == 0) return;
            foreach (var id in _pending.Where(kv => kv.Value.SentTicks < cutoff).Select(kv => kv.Key).ToList())
                _pending.Remove(id);
        }

        private static string ReasonText(ScriptRejectReason reason) => reason switch
        {
            ScriptRejectReason.Disabled => "脚本化生成功能未开启",
            ScriptRejectReason.NoGrant => "该角色未被授予脚本权限",
            ScriptRejectReason.InsufficientPermission => "权限位不足",
            ScriptRejectReason.Expired => "授权已过期",
            ScriptRejectReason.UnknownTemplate => "模板不在白名单内",
            ScriptRejectReason.InvalidArgument => "参数非法",
            ScriptRejectReason.TooFar => "目标点超出允许距离",
            ScriptRejectReason.Cooldown => "指令冷却中",
            ScriptRejectReason.QuotaExhausted => "每分钟配额已用尽",
            ScriptRejectReason.EntityBudgetExceeded => "该 shard 脚本实体已达上限",
            ScriptRejectReason.Internal => "服务端内部错误",
            _ => "无",
        };

        private static string FlagText(uint flags)
        {
            if (flags == 0) return "无";
            var named = new List<string>();
            if ((flags & (uint)ScriptPermissionFlags.SpawnMonster) != 0) named.Add("生成怪物");
            if ((flags & (uint)ScriptPermissionFlags.SpawnNpc) != 0) named.Add("生成NPC");
            if ((flags & (uint)ScriptPermissionFlags.FireEvent) != 0) named.Add("表现型事件");
            if ((flags & (uint)ScriptPermissionFlags.SpawnEvent) != 0) named.Add("玩法型事件");
            if ((flags & (uint)ScriptPermissionFlags.PlaceTrigger) != 0) named.Add("触发区域");
            if ((flags & (uint)ScriptPermissionFlags.DespawnOwned) != 0) named.Add("清除本人生成物");
            if ((flags & (uint)ScriptPermissionFlags.DespawnAny) != 0) named.Add("清除他人生成物");
            if ((flags & (uint)ScriptPermissionFlags.MultiEntity) != 0) named.Add("多实体");
            if ((flags & (uint)ScriptPermissionFlags.BypassDist) != 0) named.Add("超距");
            if ((flags & (uint)ScriptPermissionFlags.Query) != 0) named.Add("查询");
            if ((flags & (uint)ScriptPermissionFlags.GmOps) != 0) named.Add("GM运维");
            return named.Count > 0 ? string.Join("、", named) : $"0x{flags:X8}";
        }

        #endregion
    }
}
