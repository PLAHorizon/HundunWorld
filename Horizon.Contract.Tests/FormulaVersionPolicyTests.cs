using Horizon.Game.Sim;
using Xunit;

namespace Horizon.Game.Gateway.Tests.Contract;

/// <summary>
/// 阶段 0.5 — 公式版本协商策略契约测试。
/// <para>
/// <see cref="FormulaVersionPolicy"/> 是双端（Orleans 服务端 / UE5 DS）共享的确定性版本判定。
/// 任何公式修改必须 bump <see cref="MovementFormula.FormulaVersion"/> 并在本测试中更新断言。
/// </para>
/// </summary>
public class FormulaVersionPolicyTests
{
    [Fact]
    public void Current_Matches_MovementFormula()
    {
        Assert.Equal(MovementFormula.FormulaVersion, FormulaVersionPolicy.Current);
    }

    [Fact]
    public void IsCompatible_AcceptsCurrent()
    {
        Assert.True(FormulaVersionPolicy.IsCompatible(MovementFormula.FormulaVersion));
    }

    [Fact]
    public void IsCompatible_RejectsUnset()
    {
        // FormulaVersion 字段默认值为 0（旧客户端未填写 / 协议版本低于 v9），必须拒绝。
        Assert.False(FormulaVersionPolicy.IsCompatible(0));
    }

    [Fact]
    public void IsCompatible_RejectsWrongVersion()
    {
        Assert.False(FormulaVersionPolicy.IsCompatible(1));
        Assert.False(FormulaVersionPolicy.IsCompatible(99));
    }

    [Fact]
    public void GetRejectionReason_Unset_IsDescriptive()
    {
        var reason = FormulaVersionPolicy.GetRejectionReason(0);
        Assert.Contains("0", reason);
        Assert.Contains("3", reason); // 当前 FormulaVersion
    }

    [Fact]
    public void GetRejectionReason_WrongVersion_IsDescriptive()
    {
        var reason = FormulaVersionPolicy.GetRejectionReason(1);
        Assert.Contains("1", reason);
        Assert.Contains("3", reason);
    }
}