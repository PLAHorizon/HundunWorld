using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using FlaxEngine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace HundunWorld.GAS.Core
{
    /// <summary>能力定义（Content/GAS/Abilities/*.json）。</summary>
    public sealed class AbilityDefinition
    {
        public string ability = "";
        public string type = "";
        public int priority = 0;
        public string inputTag = "";
        public string[] abilityTags;
        public string[] activationRequiredTags;
        public string[] activationBlockedTags;
        public string[] triggerOnGameplayEventTags;
        public CostDefinition cost;
        public CooldownDefinition cooldown;
        public MotionDefinition motion;
        /// <summary>能力等级（默认 1）；GrantAbility/SetAbilityLevel 可动态覆盖。</summary>
        public int level = 1;
        /// <summary>激活时应用的 GameplayEffect 名称（Content/GAS/Effects.json）。</summary>
        public string[] effectsOnActivate;
        /// <summary>能力结束时应用的 GameplayEffect 名称。</summary>
        public string[] effectsOnEnd;
        /// <summary>能力结束时移除的持续 GameplayEffect 名称（对应 effectsOnActivate 授予的无限/定时效果）。</summary>
        public string[] effectsToRemoveOnEnd;
        public bool commitOnActivate = true;
        public bool activateOnGranted = false;
        public bool cancelOnInputReleased = true;
        public Dictionary<string, object> parameters;
    }

    public sealed class CostDefinition
    {
        public string attribute = "";
        public float amount = 0f;
        /// <summary>持续型能力的每秒消耗（如冲刺），由能力 Tick 按 GAS 属性扣减。</summary>
        public float perSecond = 0f;
        public float minAttribute = 0f;
    }

    public sealed class CooldownDefinition
    {
        public float duration = 0f;
        public string tag = "";
    }

    /// <summary>
    /// Motion Matching 融合配置（Content/GAS/Abilities/*.json 的 motion 字段）：
    /// 能力只声明动作意图与 MM 查询/连续性参数，具体运动匹配仍由 GaspAnimator/MM 统一求解，
    /// 避免能力层直接切剪辑导致与 MM 轨迹/惯性化双轨冲突。
    /// </summary>
    public sealed class MotionDefinition
    {
        public string mode = "";
        public string matcher = "";
        /// <summary>特征模式名（per-schema 权重）：如 Trajectory/Pose/Facing/Aim，空=默认等权。</summary>
        public string featureProfile = "";
        public float? gaitOverride;
        public float? continuationBias;
        public float? playRateScale;
        public float? trajectoryScale;
        /// <summary>朝向通道（偏航角速度）缩放：0 关闭朝向预测，1 使用原始转向率。</summary>
        public float? facingScale;
        /// <summary>查询级 PoseReselectHistory 惩罚强度/窗口（秒）：近期已选过的剪辑帧再次被选中时加罚。</summary>
        public float? recentSelectionPenalty;
        public float? recentSelectionWindow;
        /// <summary>同剪辑续播时间窗（秒）：进入该窗口的候选获得线性续播偏置。</summary>
        public float? continuationWindow;
        public bool resetMatcherOnEnter;
        public bool resetMatcherOnExit;
        /// <summary>环境感知开关覆盖：false = 该能力激活期间关闭障碍探测与罚分（如冲锋/固定套路）。</summary>
        public bool? environmentAware;
        /// <summary>规避下限覆盖：障碍贴近时方向通道权重最低降到此比例。</summary>
        public float? environmentEvasion;
        /// <summary>预期系数覆盖：乘目标速度（m/s），速度越快越早避让。</summary>
        public float? environmentAnticipation;
    }

    /// <summary>GameplayEffect 属性修饰（Content/GAS/Effects.json）。</summary>
    public sealed class GameplayEffectModifierDefinition
    {
        public string attribute = "";
        /// <summary>add（加法）/ multiply（乘法因子）/ override（覆盖）。</summary>
        public string operation = "add";
        public float magnitude = 0f;
        /// <summary>true 时仅在 period 触发的周期刻应用（DoT/HoT），否则在效果持续期间常驻。</summary>
        public bool periodic = false;
    }

    /// <summary>
    /// 轻量 GameplayEffect：duration=0 立即生效；&gt;0 定时持续；&lt;0 无限持续（UntilRemoved）。
    /// 持续期间授予 tag，并聚合 modifiers 到目标属性（支持周期修饰）。
    /// </summary>
    public sealed class GameplayEffectDefinition
    {
        public string name = "";
        public float duration = 0f;
        public string tag = "";
        /// <summary>周期修饰触发间隔（秒）；&lt;=0 表示无周期。</summary>
        public float period = 0f;
        public GameplayEffectModifierDefinition[] modifiers;
    }

    /// <summary>属性定义（Content/GAS/Attributes.json）。</summary>
    public sealed class AttributeDefinition
    {
        public string name = "";
        public float defaultValue = 0f;
        public float maxValue = 0f;
        public float regenPerSecond = 0f;
        public string[] suppressRegenTags;
    }

    /// <summary>输入映射条目（Content/GAS/InputMapping.json）：动作名到能力输入标签/可选按键。</summary>
    public sealed class InputMappingEntry
    {
        public string action = "";
        public string inputTag = "";
        public string key = "";
    }

    internal sealed class AttributeFileDto
    {
        public List<AttributeDefinition> attributes;
    }

    internal sealed class InputMappingFileDto
    {
        public List<InputMappingEntry> mappings;
    }

    internal sealed class EffectFileDto
    {
        public List<GameplayEffectDefinition> effects;
    }

    /// <summary>GAS 数据驱动配置：属性、输入映射、GameplayEffect 与全部能力定义从 Content/GAS 读取。</summary>
    public sealed class GASRuntimeConfig
    {
        public List<AttributeDefinition> Attributes = new List<AttributeDefinition>();
        public List<InputMappingEntry> InputMapping = new List<InputMappingEntry>();
        public List<GameplayEffectDefinition> Effects = new List<GameplayEffectDefinition>();
        public List<AbilityDefinition> Abilities = new List<AbilityDefinition>();

        public static string ResolveContentRoot()
        {
            string project = null;
            try
            {
                project = Globals.ProjectFolder;
            }
            catch
            {
                // 编辑器外环境可能没有 Globals，由下方回退路径兜底。
            }
            if (!string.IsNullOrEmpty(project))
            {
                string p = Path.Combine(project, "Content", "GAS");
                if (Directory.Exists(p))
                    return p;
                string p2 = Path.Combine(project, "..", "Content", "GAS");
                if (Directory.Exists(p2))
                    return p2;
            }
            string cwd = Path.Combine(Directory.GetCurrentDirectory(), "Content", "GAS");
            return cwd;
        }

        public static GASRuntimeConfig Load() => Load(null);

        /// <summary>从指定 Content/GAS 根目录加载（测试/工具可显式传入）；null 时走引擎项目目录解析。</summary>
        public static GASRuntimeConfig Load(string contentRoot)
        {
            var config = new GASRuntimeConfig();
            string root = !string.IsNullOrEmpty(contentRoot) ? contentRoot : ResolveContentRoot();
            try
            {
                string attrPath = Path.Combine(root, "Attributes.json");
                if (File.Exists(attrPath))
                {
                    var dto = JsonConvert.DeserializeObject<AttributeFileDto>(File.ReadAllText(attrPath));
                    if (dto?.attributes != null)
                        config.Attributes.AddRange(dto.attributes);
                }

                string mapPath = Path.Combine(root, "InputMapping.json");
                if (File.Exists(mapPath))
                {
                    var dto = JsonConvert.DeserializeObject<InputMappingFileDto>(File.ReadAllText(mapPath));
                    if (dto?.mappings != null)
                        config.InputMapping.AddRange(dto.mappings);
                }

                string effectPath = Path.Combine(root, "Effects.json");
                if (File.Exists(effectPath))
                {
                    var dto = JsonConvert.DeserializeObject<EffectFileDto>(File.ReadAllText(effectPath));
                    if (dto?.effects != null)
                        config.Effects.AddRange(dto.effects);
                }

                string abilityDir = Path.Combine(root, "Abilities");
                if (Directory.Exists(abilityDir))
                {
                    var files = Directory.GetFiles(abilityDir, "*.json");
                    Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                    foreach (string file in files)
                    {
                        try
                        {
                            var token = JToken.Parse(File.ReadAllText(file));
                            if (token.Type == JTokenType.Array)
                            {
                                var list = token.ToObject<List<AbilityDefinition>>();
                                if (list != null)
                                    config.Abilities.AddRange(list);
                            }
                            else
                            {
                                var def = token.ToObject<AbilityDefinition>();
                                if (def != null)
                                    config.Abilities.Add(def);
                            }
                        }
                        catch (Exception ex)
                        {
                            Debug.LogWarning($"[GAS] 能力定义解析失败 {Path.GetFileName(file)}: {ex.Message}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[GAS] 配置加载失败 root={root}: {ex.Message}");
            }
            return config;
        }

        public GameplayEffectDefinition FindEffect(string name)
        {
            if (string.IsNullOrEmpty(name))
                return null;
            for (int i = 0; i < Effects.Count; i++)
            {
                var effect = Effects[i];
                if (effect != null && string.Equals(effect.name, name, StringComparison.OrdinalIgnoreCase))
                    return effect;
            }
            return null;
        }

        public AbilityDefinition FindAbility(string name)
        {
            if (string.IsNullOrEmpty(name))
                return null;
            for (int i = 0; i < Abilities.Count; i++)
            {
                var ability = Abilities[i];
                if (ability != null && string.Equals(ability.ability, name, StringComparison.OrdinalIgnoreCase))
                    return ability;
            }
            return null;
        }

        public string ResolveInputTag(string action, string fallback)
        {
            if (!string.IsNullOrEmpty(action))
            {
                for (int i = 0; i < InputMapping.Count; i++)
                {
                    var entry = InputMapping[i];
                    if (entry != null && string.Equals(entry.action, action, StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrEmpty(entry.inputTag))
                        return entry.inputTag;
                }
            }
            return fallback;
        }

        public static Dictionary<string, string> NormalizeParameters(Dictionary<string, object> raw)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (raw == null)
                return result;
            foreach (var pair in raw)
            {
                if (pair.Value == null)
                    result[pair.Key] = "";
                else if (pair.Value is JValue jv)
                    result[pair.Key] = Convert.ToString(jv.Value, CultureInfo.InvariantCulture) ?? "";
                else
                    result[pair.Key] = Convert.ToString(pair.Value, CultureInfo.InvariantCulture) ?? "";
            }
            return result;
        }
    }
}
