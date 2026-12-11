using System.Collections.Generic;
using System.Threading.Tasks;
using Orleans;

namespace Horizon.Orleans.Interface
{
    /// <summary>
    /// 五行铸器 · 装备打造。
    /// <para>
    /// 与炼丹同一条幂等纪律：客户端提交 operationId，先预占（Forge），
    /// 成功扣料/发货后 Commit，失败 Abort；重放同一 operationId 返回同一结果。
    /// 材料与金币的扣减仍由调用方（网关处理器）执行，Grain 只做规则裁决与流水。
    /// </para>
    /// </summary>
    [global::Orleans.CodeGeneration.Version(1)]
    public interface IForgeGrain : IGrainWithGuidKey
    {
        /// <summary>预览：只算结果，不记账、不扣料。</summary>
        Task<ForgeResult> PreviewAsync(int recipeId, int branch, List<int> materialTemplateIds);

        /// <summary>预占并计算。同一 operationId 重放返回同一结果。</summary>
        Task<ForgeResult> ForgeAsync(string operationId, int recipeId, int branch, List<int> materialTemplateIds);

        /// <summary>结算：标记该 operationId 已完成，之后重放只读。</summary>
        Task<ForgeResult> CommitForgeAsync(string operationId);

        /// <summary>中止：材料/金币已退回时调用，之后同一 operationId 不再可结算。</summary>
        Task<ForgeResult> AbortForgeAsync(string operationId, string message);

        Task<ForgeResult?> GetOperationAsync(string operationId);

        /// <summary>材料升阶：3 个同族同档常材 → 1 个高一档。operationId 幂等。</summary>
        Task<MaterialSynthesisResultDto> SynthesizeMaterialAsync(string operationId, List<int> materialTemplateIds);

        /// <summary>材料提纯：3 个同元素不同族同档常材 → 指定稀材（80%）。operationId 幂等。</summary>
        Task<MaterialSynthesisResultDto> RefineMaterialAsync(string operationId, List<int> materialTemplateIds, int targetRareFamilyId);

        Task<MaterialSynthesisResultDto> CommitMaterialOperationAsync(string operationId);

        Task<MaterialSynthesisResultDto> AbortMaterialOperationAsync(string operationId, string message);
    }

    /// <summary>材料合成/提纯回执。State：0 预览 1 已预占 2 已结算 3 已中止。</summary>
    [GenerateSerializer]
    public sealed class MaterialSynthesisResultDto
    {
        [Id(0)] public bool Ok { get; set; }
        [Id(1)] public int Reject { get; set; }
        [Id(2)] public string Message { get; set; } = string.Empty;
        [Id(3)] public string OperationId { get; set; } = string.Empty;
        [Id(4)] public int OutputTemplateId { get; set; }
        [Id(5)] public int OutputCount { get; set; }
        [Id(6)] public int RefundTemplateId { get; set; }
        [Id(7)] public int RefundCount { get; set; }
        [Id(8)] public int SuccessRateBps { get; set; }
        [Id(9)] public int State { get; set; }

        /// <summary>输入材料的全局品阶（1..9，白..金）。0 = 未解析。</summary>
        [Id(10)] public int InputGrade { get; set; }

        /// <summary>产物的全局品阶（1..9）。成功时必然等于 <see cref="InputGrade"/> + 1。</summary>
        [Id(11)] public int OutputGrade { get; set; }

        /// <summary>
        /// 产物是否带属性。false 表示库里还没种材料属性（或该组材料缺属性），
        /// 此时四个 <c>Attr*</c> 字段都是 0，客户端应显示「见 ItemTemplate」而不是「属性为零」。
        /// </summary>
        [Id(12)] public bool HasAttributes { get; set; }

        [Id(13)] public int AttrAttack { get; set; }
        [Id(14)] public int AttrDefense { get; set; }
        [Id(15)] public int AttrAffinity { get; set; }
        [Id(16)] public int AttrHealth { get; set; }

        public MaterialSynthesisResultDto Clone() => new()
        {
            Ok = Ok, Reject = Reject, Message = Message, OperationId = OperationId,
            OutputTemplateId = OutputTemplateId, OutputCount = OutputCount,
            RefundTemplateId = RefundTemplateId, RefundCount = RefundCount,
            SuccessRateBps = SuccessRateBps, State = State,
            InputGrade = InputGrade, OutputGrade = OutputGrade, HasAttributes = HasAttributes,
            AttrAttack = AttrAttack, AttrDefense = AttrDefense, AttrAffinity = AttrAffinity, AttrHealth = AttrHealth,
        };
    }

    /// <summary>打造结果/预览回执。拒绝原因见 <c>Horizon.Game.Sim.Items.ForgeReject</c>。</summary>
    [GenerateSerializer]
    public sealed class ForgeResult
    {
        [Id(0)] public bool Ok { get; set; }
        [Id(1)] public int Reject { get; set; }
        [Id(2)] public string Message { get; set; } = string.Empty;
        [Id(3)] public string OperationId { get; set; } = string.Empty;
        [Id(4)] public int RecipeId { get; set; }
        [Id(5)] public int TemplateId { get; set; }
        [Id(6)] public int SetId { get; set; }
        [Id(7)] public int Element { get; set; }
        [Id(8)] public int Quality { get; set; }
        [Id(9)] public int ItemLevel { get; set; }
        [Id(10)] public int AffixCount { get; set; }

        [Id(11)] public int RequireConstitution { get; set; }
        [Id(12)] public int RequireAgility { get; set; }
        [Id(13)] public int RequireStrength { get; set; }
        [Id(14)] public int RequireIntelligence { get; set; }

        /// <summary>0 预览/未落账 1 已预占 2 已结算 3 已中止。</summary>
        [Id(15)] public int State { get; set; }

        public ForgeResult Clone() => new()
        {
            Ok = Ok, Reject = Reject, Message = Message, OperationId = OperationId,
            RecipeId = RecipeId, TemplateId = TemplateId, SetId = SetId, Element = Element,
            Quality = Quality, ItemLevel = ItemLevel, AffixCount = AffixCount,
            RequireConstitution = RequireConstitution, RequireAgility = RequireAgility,
            RequireStrength = RequireStrength, RequireIntelligence = RequireIntelligence, State = State,
        };
    }

    /// <summary>铸器 Grain 的持久状态。</summary>
    [GenerateSerializer]
    public sealed class ForgeState
    {
        [Id(0)] public Dictionary<string, ForgeResult> Operations { get; set; } = new();
        [Id(1)] public Dictionary<string, MaterialSynthesisResultDto> MaterialOperations { get; set; } = new();
    }
}
