using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Horizon.SkillCli;

/// <summary>
/// 技能模板的命令行入口：技能编辑器（UE 插件）以「短生命周期子进程」的方式调用它，
/// 由它把读库、校验、写库这几件只在服务端一侧才说得清的事做完。
/// <para>
/// 输出恒为一段 UTF-8（无 BOM）JSON，字段固定 <c>ok/verb/message/data/warnings</c>；
/// 出错也走同一段 JSON，退出码非 0。编辑器不需要解析人类可读文本。
/// 与 Horizon.QuestCli / Horizon.NpcCli 逐字同构——解析代码可以照搬。
/// </para>
/// </summary>
public static class Program
{
    /// <summary>标准输出用的 JSON 约定：camelCase、紧凑、中文原样输出。</summary>
    private static readonly JsonSerializerOptions OutputOptions = new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        // 中文原样输出：这段 JSON 只被解析、不会被拼进 HTML，转成 \uXXXX 只是让日志没法读。
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>UTF-8（无 BOM）的标准输出。刻意不用 <see cref="Console.Out"/>：它的编码取决于控制台码页。</summary>
    private static TextWriter _stdout = Console.Out;

    /// <summary>UTF-8 的标准输入（容忍 BOM）。同理不用 <see cref="Console.In"/>。</summary>
    private static TextReader _stdin = Console.In;

    /// <summary>
    /// 显式接管两条标准流。
    /// <para>
    /// 为什么不靠 <c>Console.OutputEncoding/InputEncoding</c>：在**被重定向的句柄**上这个 setter 会抛
    /// <see cref="IOException"/>，把异常 catch 掉之后编码就悄悄退回控制台码页（本机 936）。
    /// 后果：编辑器送来的 UTF-8 BOM 被按 GBK 解坏、中文在管道里被读坏——正是「库能写进去但名字是乱码」
    /// 那类静默缺陷。所以这里必须显式用 StreamWriter 接管标准输出。
    /// </para>
    /// </summary>
    private static void InitializeStreams()
    {
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        _stdout = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true };
        _stdin = new StreamReader(Console.OpenStandardInput(), utf8, detectEncodingFromByteOrderMarks: true);
    }

    /// <summary>入口。</summary>
    /// <returns>0 = ok=true；1 = 失败。</returns>
    public static int Main(string[] args)
    {
        var verb = (args.Length > 0 ? args[0] : "help").Trim().ToLowerInvariant();
        var rest = args.Skip(1).ToArray();

        try
        {
            // 流接管失败不影响主流程（诊断走 stderr），但绝不静默退回码页。
            try
            {
                InitializeStreams();
            }
            catch (Exception streamFailure)
            {
                Console.Error.WriteLine("标准流接管失败：" + streamFailure.Message);
            }

            return verb switch
            {
                "help" or "--help" or "-h" => Run("help", true, HelpText(), null),
                "list" => RunList(rest, "list"),
                "catalog" => RunList(rest, "catalog"),
                "assets" => RunAssets(),
                "get" => RunGet(rest),
                "save" => RunSave(rest),
                "validate" => RunValidate(rest),
                "delete" => RunDelete(rest),
                _ => Run(verb, false, "未知动词：" + verb + "（跑 help 看用法）", null),
            };
        }
        catch (Exception ex)
        {
            // 未捕获异常也必须走 JSON 信封：编辑器只解析一行 JSON，裸栈会让它显示「无输出」。
            return Run(verb, false, "执行失败：" + ex.GetBaseException().Message, null);
        }
    }

    private static string HelpText() =>
        "技能模板 CLI（UE 技能编辑器数据后端）。动词："
        + "list [--search <kw>] | catalog | assets | get <id> | save --draft <json>（也接受 save <json> / save - 走 stdin） | "
        + "validate --draft <json>（也接受 validate - 走 stdin） | delete <id> | help。"
        + "输出恒为 {ok,verb,message,data,warnings} 的 UTF-8 JSON；编辑器在 data.draftJson 里取完整草稿。";

    /// <summary>
    /// 资源字段候选：库里已经填过的图标路径 / 技系标识 / 特效 id / 音效 id。
    /// <para>编辑器的这几格改成「下拉选择」，选项来自这里；库为空时如实报错，编辑器退回手填。</para>
    /// </summary>
    private static int RunAssets()
    {
        if (!TryOpenStore(out var store, out var sqlError)) return Run("assets", false, sqlError, null);

        using (store)
        {
            try
            {
                var data = store!.AssetCatalog();
                var total = data.Values.Sum(values => values.Length);
                return Run("assets", true, $"资源候选 {total} 条（库中已用过的值）", data);
            }
            catch (Exception ex)
            {
                return Run("assets", false, "读资源候选失败：" + ex.GetBaseException().Message, null);
            }
        }
    }

    /// <summary>
    /// list / catalog：data 是数组，每项为技能摘要。从 GameEntityContext.SkillTemplates 读，
    /// --search 按 id / 名称模糊过滤。DB 连不上直接 ok:false，绝不静默返回空数组。
    /// </summary>
    private static int RunList(string[] rest, string verb)
    {
        var search = FindSearch(rest);
        if (!TryOpenStore(out var store, out var sqlError)) return Run(verb, false, sqlError, null);

        using (store)
        {
            var rows = store!.All();
            IEnumerable<Horizon.Model.GameModel.SkillTemplateEntity> filtered = rows;
            if (!string.IsNullOrWhiteSpace(search))
            {
                var kw = search.Trim();
                filtered = rows.Where(r =>
                    r.Id.ToString(CultureInfo.InvariantCulture).Contains(kw, StringComparison.OrdinalIgnoreCase)
                    || (r.SkillName ?? string.Empty).Contains(kw, StringComparison.OrdinalIgnoreCase));
            }

            var data = filtered.Select(r => new
            {
                skillId = r.Id,
                name = r.SkillName ?? string.Empty,
                skillType = r.SkillType,
                skillSchool = r.SkillSchool,
                wuxingElement = r.WuxingElement,
                skillGrade = r.SkillGrade,
                gradeStage = r.GradeStage,
                seriesId = r.SeriesId ?? string.Empty,
                castTimeFormula = r.CastTimeFormula ?? string.Empty,
                cooldownFormula = r.CooldownFormula ?? string.Empty,
                attackRange = r.AttackRange,
                maxTargets = r.MaxTargets,
                targetType = r.TargetType,
                effectRange = r.EffectRange,
                damageMultiplier = r.DamageMultiplier,
            }).ToArray();

            return Run(verb, true, "共 " + data.Length + " 条技能模板。", data);
        }
    }

    /// <summary>get &lt;id&gt;：data = {draftJson:"&lt;完整草稿紧凑 JSON&gt;", skillId:id}。以库为权威源。</summary>
    private static int RunGet(string[] rest)
    {
        if (!TryId(rest, out var skillId, out var idError)) return Run("get", false, idError, null);
        if (!TryOpenStore(out var store, out var sqlError)) return Run("get", false, sqlError, null);

        using (store)
        {
            var row = store!.Find(skillId);
            if (row == null) return Run("get", false, "技能模板不存在：" + skillId, null);
            var draft = SkillStore.ToDraft(row);
            return Run("get", true, "ok", new { draftJson = draft.ToJson(), skillId });
        }
    }

    /// <summary>
    /// save：解析草稿 → 按 skillId upsert 实体（含 CreateTime/UpdateTime）→ 把草稿快照写 Redis。
    /// Redis 只是 best-effort 快照，连不上加一条 warning，不阻断已成功的写库。
    /// </summary>
    private static int RunSave(string[] rest)
    {
        if (!ReadDraft(rest, out var draft, out var readError)) return Run("save", false, readError, null);
        if (draft!.SkillId <= 0) return Run("save", false, "skillId 必须 > 0 才能保存。", null);

        if (!TryOpenStore(out var store, out var sqlError)) return Run("save", false, sqlError, null);
        var warnings = new List<string>();
        using (store)
        {
            if (!store!.Upsert(draft, out var upsertError))
                return Run("save", false, "写库失败：" + upsertError, null, warnings);
        }

        if (SkillDraftStore.TryConnect(out var drafts, out _, out var redisError))
        {
            using (drafts)
            {
                drafts!.Save(draft);
            }
        }
        else
        {
            warnings.Add("草稿快照未写入 Redis（写库已成功）：" + redisError);
        }

        return Run("save", true, "已保存（库 + Redis 草稿快照）。", new { skillId = draft.SkillId }, warnings);
    }

    /// <summary>validate：data = {errors:[...]}；有错时 ok=false（退出码 1）。</summary>
    private static int RunValidate(string[] rest)
    {
        if (!ReadDraft(rest, out var draft, out var readError)) return Run("validate", false, readError, null);
        var errors = ValidateDraft(draft!);
        var data = new { errors = errors.ToArray(), errorCount = errors.Count };
        return Run("validate", errors.Count == 0,
            errors.Count == 0 ? "校验通过。" : "发现 " + errors.Count + " 条错误。", data);
    }

    /// <summary>delete &lt;id&gt;：删实体并删 Redis 草稿，data = {skillId:id}。</summary>
    private static int RunDelete(string[] rest)
    {
        if (!TryId(rest, out var skillId, out var idError)) return Run("delete", false, idError, null);

        var warnings = new List<string>();
        // 先握住 Redis 草稿层（连不上不挡住删库，但要留一句说明）。
        var hasRedis = SkillDraftStore.TryConnect(out var drafts, out _, out var redisError);
        using (drafts)
        {
            if (!TryOpenStore(out var store, out var sqlError))
                return Run("delete", false, sqlError, null, warnings);

            using (store)
            {
                var deletedRow = store!.Delete(skillId);
                var deletedDraft = hasRedis && drafts != null && drafts.Delete(skillId);
                if (!hasRedis) warnings.Add("Redis 草稿层不可用，未清理草稿：" + redisError);

                if (!deletedRow)
                {
                    return Run("delete", false,
                        deletedDraft
                            ? "库里没有技能 " + skillId + " 这一行（已清掉残留的 Redis 草稿）。"
                            : "技能 " + skillId + " 不存在：库里没有这一行，Redis 里也没有草稿。",
                        new { skillId }, warnings);
                }

                return Run("delete", true,
                    "已删除技能 " + skillId + (deletedDraft ? "（含 Redis 草稿）。" : "。"),
                    new { skillId }, warnings);
            }
        }
    }

    // ────────────────────────────── 校验规则 ──────────────────────────────

    /// <summary>服务端硬规则。errors 是中文短句，直接给编辑器点名到字段。</summary>
    private static List<string> ValidateDraft(SkillDraft d)
    {
        var errors = new List<string>();
        if (d.SkillId <= 0) errors.Add("skillId 必须 > 0（当前 " + d.SkillId + "）");
        if (string.IsNullOrWhiteSpace(d.Name)) errors.Add("name 不能为空");
        if (d.MaxLevel < 1 || d.MaxLevel > 100) errors.Add("maxLevel 必须在 1..100（当前 " + d.MaxLevel + "）");
        if (d.AttackRange < 0) errors.Add("attackRange 必须 >= 0（当前 " + d.AttackRange + "）");
        if (d.EffectRange < 0) errors.Add("effectRange 必须 >= 0（当前 " + d.EffectRange + "）");
        if (d.MaxTargets < 1) errors.Add("maxTargets 必须 >= 1（当前 " + d.MaxTargets + "）");
        if (!(d.DamageMultiplier > 0)) errors.Add("damageMultiplier 必须 > 0（当前 " + d.DamageMultiplier + "）");
        if (d.SkillGrade < 1 || d.SkillGrade > 7) errors.Add("skillGrade 必须在 1..7（当前 " + d.SkillGrade + "）");
        if (d.GradeStage < 1 || d.GradeStage > 3) errors.Add("gradeStage 必须在 1..3（当前 " + d.GradeStage + "）");
        if (d.WuxingElement < 0 || d.WuxingElement > 5) errors.Add("wuxingElement 必须在 0..5（当前 " + d.WuxingElement + "）");
        if (d.LearnLevelRequire < 0) errors.Add("learnLevelRequire 必须 >= 0（当前 " + d.LearnLevelRequire + "）");
        return errors;
    }

    // ────────────────────────────── 连接与输入 ──────────────────────────────

    /// <summary>打开库并真打一次查询判可达性；连不上回明确中文错误，绝不返回「假可用」的 store。</summary>
    private static bool TryOpenStore(out SkillStore? store, out string error)
    {
        var connection = ConnectionConfig.Resolve(out var hint);
        if (string.IsNullOrWhiteSpace(connection))
        {
            store = null;
            error = "拿不到 Game 库连接串。" + hint;
            return false;
        }

        try
        {
            var candidate = new SkillStore(connection);
            if (!candidate.Reachable(out var dbError))
            {
                candidate.Dispose();
                store = null;
                error = "连不上技能模板表（数据库不可达）：" + dbError;
                return false;
            }
            store = candidate;
            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            store = null;
            error = "打不开数据库：" + ex.GetBaseException().Message;
            return false;
        }
    }

    /// <summary>取正整数 id（跳过 --xxx 选项）。</summary>
    private static bool TryId(string[] rest, out int skillId, out string error)
    {
        skillId = 0;
        error = string.Empty;
        var first = rest.FirstOrDefault(a => !a.StartsWith("-", StringComparison.Ordinal));
        if (first == null || !int.TryParse(first, NumberStyles.Integer, CultureInfo.InvariantCulture, out skillId) || skillId <= 0)
        {
            error = "需要一个正整数技能 id。";
            return false;
        }
        return true;
    }

    /// <summary>取 --search &lt;kw&gt; / --search=&lt;kw&gt;。</summary>
    private static string? FindSearch(string[] rest)
    {
        for (var i = 0; i < rest.Length - 1; i++)
        {
            if (string.Equals(rest[i], "--search", StringComparison.OrdinalIgnoreCase)) return rest[i + 1];
        }
        var hit = rest.FirstOrDefault(a => a.StartsWith("--search=", StringComparison.OrdinalIgnoreCase));
        return hit != null ? hit.Substring("--search=".Length) : null;
    }

    /// <summary>
    /// 读草稿，兼容四种调用口径：
    /// <c>--draft &lt;json&gt;</c> / <c>--draft=&lt;json&gt;</c> / 位置参数 <c>&lt;json&gt;</c> /
    /// <c>-</c> 或空（走 stdin）。位置参数也可给文件路径。
    /// <para>
    /// TrimStart('\uFEFF')：StreamReader 的 BOM 探测只在真的存在 BOM 时生效，而「BOM 已被上游当普通字符
    /// 送进来」这条路上字符串首会留一个 U+FEFF，STJ 照样拒。
    /// </para>
    /// </summary>
    private static bool ReadDraft(string[] rest, out SkillDraft? draft, out string error)
    {
        draft = null;
        error = string.Empty;
        string? source = null;

        // 1) --draft <json> / --draft=<json>
        for (var i = 0; i < rest.Length; i++)
        {
            var a = rest[i];
            if (a.StartsWith("--draft=", StringComparison.OrdinalIgnoreCase))
            {
                source = a.Substring("--draft=".Length);
                break;
            }
            if (string.Equals(a, "--draft", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < rest.Length) source = rest[i + 1];
                break;
            }
        }

        // 2) 位置参数（save <json> / save - / save <file>）：跳过 --xxx 及其取值
        if (source == null)
        {
            for (var i = 0; i < rest.Length; i++)
            {
                var a = rest[i];
                if (a.StartsWith("--", StringComparison.Ordinal)) continue;
                if (i > 0 && rest[i - 1].StartsWith("--", StringComparison.Ordinal) && !rest[i - 1].Contains('='))
                    continue;
                source = a;
                break;
            }
        }

        string json;
        try
        {
            if (source == null || string.Equals(source, "-", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(source))
                json = _stdin.ReadToEnd().TrimStart('\uFEFF');
            else if (source.TrimStart().StartsWith("{", StringComparison.Ordinal))
                json = source;                                      // 内联 JSON
            else
                json = File.ReadAllText(source).TrimStart('\uFEFF'); // 文件路径
        }
        catch (Exception ex)
        {
            error = "读草稿失败：" + ex.GetBaseException().Message;
            return false;
        }

        if (string.IsNullOrWhiteSpace(json))
        {
            error = "草稿为空（--draft / 位置参数 / stdin 都没有内容）。";
            return false;
        }

        draft = SkillDraft.FromJson(json, out var parseError);
        if (draft == null)
        {
            error = parseError ?? "草稿解析失败。";
            return false;
        }
        return true;
    }

    // ────────────────────────────── 输出 ──────────────────────────────

    /// <summary>统一 JSON 信封：{ok,verb,message,data,warnings}。成功 0，失败 1。</summary>
    private static int Run(string verb, bool ok, string message, object? data, List<string>? warnings = null)
    {
        var payload = new Dictionary<string, object?>
        {
            ["ok"] = ok,
            ["verb"] = verb,
            ["message"] = message,
            ["data"] = data,
            ["warnings"] = warnings ?? new List<string>(),
        };
        _stdout.WriteLine(JsonSerializer.Serialize(payload, OutputOptions));
        return ok ? 0 : 1;
    }
}
