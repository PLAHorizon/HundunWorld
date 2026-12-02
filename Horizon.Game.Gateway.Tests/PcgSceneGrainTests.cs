using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using Horizon.Game.Message.Network;
using Horizon.Orleans.Grains.World;
using Horizon.Orleans.Interface.World;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Orleans;
using Orleans.Runtime;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// <see cref="PcgSceneGrain"/> 的规则测试：修订权威、权限位、体积上限、补发快照。
/// </summary>
/// <remarks>
/// <para>
/// 这一层是"发布后 GM 实时改世界"的**唯一权威**：客户端只能拒绝比手上更旧的版本，
/// 它不知道全局当前是哪一版；晚加入的客户端手上什么都没有，更无从判断。
/// 所以"谁能推、推到第几版"必须在这里被钉住。
/// </para>
/// <para>
/// 与 <see cref="GmCommandGrainScriptAuthorityTests"/> 同一套办法：直接 new 出 Grain，
/// 用替身顶替持久状态与 GM 权威 Grain，不启 Silo。规则是纯判断，不该需要集群才能验。
/// </para>
/// </remarks>
public class PcgSceneGrainTests
{
    private const long OperatorId = 7001;

    private sealed class Harness
    {
        public PcgSceneAuthorityState State = new();
        public Mock<IPersistentState<PcgSceneAuthorityState>> Store = null!;
        public Mock<IGmCommandGrain> Gm = null!;
        public List<GmAuditEntry> Audits = new();
        public PcgSceneGrain Grain = null!;
    }

    private static string DocJson(int revision) =>
        $"{{\"Format\":1,\"Name\":\"test\",\"Revision\":{revision},\"Areas\":[]}}";

    private static Harness Build(
        ScriptPermissionFlags flags = ScriptPermissionFlags.WorldPcg,
        bool hasGrant = true,
        bool expired = false)
    {
        var harness = new Harness();

        harness.Store = new Mock<IPersistentState<PcgSceneAuthorityState>>();
        harness.Store.SetupGet(s => s.State).Returns(() => harness.State);
        harness.Store.SetupGet(s => s.RecordExists).Returns(() => harness.State.Revision > 0);
        harness.Store.Setup(s => s.WriteStateAsync()).Returns(Task.CompletedTask);

        harness.Gm = new Mock<IGmCommandGrain>();
        harness.Gm.Setup(g => g.GetScriptPermissionsAsync(It.IsAny<long>()))
            .ReturnsAsync(hasGrant
                ? new GmScriptGrantSnapshot { Flags = (uint)flags, IsExpired = expired, OperatorCharacterId = OperatorId }
                : null);
        harness.Gm.Setup(g => g.RecordAuditLogAsync(It.IsAny<GmAuditEntry>()))
            .Callback<GmAuditEntry>(entry => harness.Audits.Add(entry))
            .Returns(Task.CompletedTask);

        var factory = new Mock<IGrainFactory>();
        factory.Setup(f => f.GetGrain<IGmCommandGrain>(0L, It.IsAny<string>())).Returns(harness.Gm.Object);

        harness.Grain = new PcgSceneGrain(NullLogger<PcgSceneGrain>.Instance, harness.Store.Object, factory.Object);
        return harness;
    }

    private static PcgSceneSubmission Submission(int expectedRevision, int documentRevision, string document = null) => new()
    {
        OperatorCharacterId = OperatorId,
        ExpectedRevision = expectedRevision,
        Checksum = "checksum-" + documentRevision,
        Document = document ?? DocJson(documentRevision),
    };

    [Fact]
    public async Task 首次提交被受理并写进持久层()
    {
        var h = Build();

        var verdict = await h.Grain.SubmitAsync(Submission(expectedRevision: 0, documentRevision: 1));

        Assert.True(verdict.Allowed);
        Assert.Equal(1, verdict.Revision);
        Assert.Equal(1, h.State.Revision);
        Assert.Equal(DocJson(1), h.State.Document);
        Assert.Equal(OperatorId, h.State.OperatorCharacterId);
        h.Store.Verify(s => s.WriteStateAsync(), Times.Once);

        var audit = Assert.Single(h.Audits);
        Assert.Equal("Script.WorldPcg", audit.OperationType);
        Assert.Equal(OperatorId, audit.GmId);
        Assert.Contains("#1", audit.Details);
    }

    [Fact]
    public async Task 缺WorldPcg位一律拒绝且不落库()
    {
        var h = Build(flags: ScriptPermissionFlags.WorldDirector); // 世界编排档**不含**这一位

        var verdict = await h.Grain.SubmitAsync(Submission(0, 1));

        Assert.False(verdict.Allowed);
        Assert.Equal(ScriptRejectReason.InsufficientPermission, verdict.Reason);
        Assert.Equal(0, h.State.Revision);
        h.Store.Verify(s => s.WriteStateAsync(), Times.Never);
        Assert.Empty(h.Audits);
    }

    [Fact]
    public async Task 授权过期被拒()
    {
        var h = Build(expired: true);

        var verdict = await h.Grain.SubmitAsync(Submission(0, 1));

        Assert.False(verdict.Allowed);
        Assert.Equal(ScriptRejectReason.Expired, verdict.Reason);
        Assert.Equal(0, h.State.Revision);
    }

    [Fact]
    public async Task 没有任何授权记录时拒绝()
    {
        var h = Build(hasGrant: false);

        var verdict = await h.Grain.SubmitAsync(Submission(0, 1));

        Assert.False(verdict.Allowed);
        Assert.Equal(ScriptRejectReason.NoGrant, verdict.Reason);
    }

    [Fact]
    public async Task 修订不匹配被拒且回传当前版本()
    {
        var h = Build();
        h.State.Revision = 7;
        h.State.Document = DocJson(7);

        // 手上是 #6，但服务器已经到 #7：这就是"别人抢先推了一版"。
        var verdict = await h.Grain.SubmitAsync(Submission(expectedRevision: 6, documentRevision: 7));

        Assert.False(verdict.Allowed);
        Assert.Equal(ScriptRejectReason.StaleRevision, verdict.Reason);
        Assert.Equal(7, verdict.Revision);            // 操作者据此知道自己落后几版
        Assert.Contains("#7", verdict.Message);
        Assert.Equal(7, h.State.Revision);            // 账本不动
        h.Store.Verify(s => s.WriteStateAsync(), Times.Never);
    }

    [Fact]
    public async Task 文档自报修订必须正好是当前加一()
    {
        var h = Build();

        // 并发声明 #0（= 服务器当前），但文档自称 #5：客户端按文档修订裁决，
        // 两者一旦不一致，客户端会按 #5 前进而账本写的是 #1，从此分叉。
        var verdict = await h.Grain.SubmitAsync(Submission(expectedRevision: 0, documentRevision: 5));

        Assert.False(verdict.Allowed);
        Assert.Equal(ScriptRejectReason.InvalidArgument, verdict.Reason);
        Assert.Contains("#1", verdict.Message);
        Assert.Equal(0, h.State.Revision);
    }

    [Fact]
    public async Task 超过体积上限被拒且不落库()
    {
        var h = Build();
        string oversized = DocJson(1) + new string(' ', PcgSceneLimits.MaxDocumentBytes);

        var verdict = await h.Grain.SubmitAsync(Submission(0, 1, oversized));

        Assert.False(verdict.Allowed);
        Assert.Equal(ScriptRejectReason.PayloadTooLarge, verdict.Reason);
        Assert.Equal(0, h.State.Revision);
        h.Store.Verify(s => s.WriteStateAsync(), Times.Never);
    }

    [Fact]
    public async Task 不是JSON的文档被拒()
    {
        var h = Build();

        var verdict = await h.Grain.SubmitAsync(Submission(0, 1, "{ 这不是 JSON"));

        Assert.False(verdict.Allowed);
        Assert.Equal(ScriptRejectReason.InvalidArgument, verdict.Reason);
        Assert.Equal(0, h.State.Revision);
    }

    [Fact]
    public async Task 连续两版后快照返回最后一版()
    {
        var h = Build();

        Assert.True((await h.Grain.SubmitAsync(Submission(0, 1))).Allowed);
        Assert.True((await h.Grain.SubmitAsync(Submission(1, 2))).Allowed);

        var snapshot = await h.Grain.GetCurrentAsync();

        Assert.True(snapshot.HasDocument);
        Assert.Equal(2, snapshot.Revision);
        Assert.Equal(DocJson(2), snapshot.Document);
        Assert.Equal("checksum-2", snapshot.Checksum);
        Assert.Equal(OperatorId, snapshot.OperatorCharacterId);
        Assert.True(snapshot.UpdatedAtUnixMs > 0);
    }

    [Fact]
    public async Task 从没推过时快照说没有()
    {
        var h = Build();

        var snapshot = await h.Grain.GetCurrentAsync();

        Assert.False(snapshot.HasDocument);
        Assert.Equal(0, snapshot.Revision);
        Assert.Equal(string.Empty, snapshot.Document);
    }

    [Fact]
    public async Task 身份无效时拒绝()
    {
        var h = Build();
        var submission = Submission(0, 1);
        submission.OperatorCharacterId = 0;

        var verdict = await h.Grain.SubmitAsync(submission);

        Assert.False(verdict.Allowed);
        Assert.Equal(ScriptRejectReason.InsufficientPermission, verdict.Reason);
        h.Store.Verify(s => s.WriteStateAsync(), Times.Never);
    }
}
