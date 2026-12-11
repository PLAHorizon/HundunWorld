using System;
using System.Security.Cryptography;
using Horizon.Game.Message.Security;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// <see cref="PcgSceneSignature"/> 的规则测试：签名覆盖了什么、什么改动必须验不过。
/// </summary>
/// <remarks>
/// 这一层是"内容级防伪"的唯一实现，客户端与服务端共用同一份代码。因此这里的判据不是
/// "签了能验过"这一条，而是**每一个被覆盖的字段单独改都会红**——否则漏掉某个字段的签名，
/// 攻击者改它就没人发现，而所有"happy path"用例照样绿。
/// </remarks>
public class PcgSceneSignatureTests
{
    private const int Revision = 7;
    private const string Checksum = "abc123def456";
    private const string Document = "{\"Format\":1,\"Revision\":7,\"Areas\":[]}";

    private static (string PrivateKeyPem, string PublicKeyBase64) NewKey()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        return (ecdsa.ExportPkcs8PrivateKeyPem(),
                Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo()));
    }

    [Fact]
    public void 签名往返通过()
    {
        var key = NewKey();

        Assert.True(PcgSceneSignature.TrySign(key.PrivateKeyPem, Revision, Checksum, Document,
            out string signature, out string signError), signError);

        Assert.False(string.IsNullOrEmpty(signature));
        Assert.True(PcgSceneSignature.TryVerify(key.PublicKeyBase64, Revision, Checksum, Document,
            signature, out string verifyError), verifyError);
    }

    [Fact]
    public void 改文档内容验不过()
    {
        var key = NewKey();
        Assert.True(PcgSceneSignature.TrySign(key.PrivateKeyPem, Revision, Checksum, Document,
            out string signature, out _));

        Assert.False(PcgSceneSignature.TryVerify(key.PublicKeyBase64, Revision, Checksum,
            Document.Replace("Areas", "Areaz"), signature, out string error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void 改修订号验不过()
    {
        var key = NewKey();
        Assert.True(PcgSceneSignature.TrySign(key.PrivateKeyPem, Revision, Checksum, Document,
            out string signature, out _));

        // 只签文档不签修订的话，这一条会绿——而"旧文档配更大的修订号"正是最省事的重放手法。
        Assert.False(PcgSceneSignature.TryVerify(key.PublicKeyBase64, Revision + 1, Checksum, Document,
            signature, out _));
    }

    [Fact]
    public void 改校验和验不过()
    {
        var key = NewKey();
        Assert.True(PcgSceneSignature.TrySign(key.PrivateKeyPem, Revision, Checksum, Document,
            out string signature, out _));

        Assert.False(PcgSceneSignature.TryVerify(key.PublicKeyBase64, Revision, "999",
            Document, signature, out _));
    }

    [Fact]
    public void 换一把钥匙验不过()
    {
        var signer = NewKey();
        var other = NewKey();

        Assert.True(PcgSceneSignature.TrySign(signer.PrivateKeyPem, Revision, Checksum, Document,
            out string signature, out _));

        Assert.False(PcgSceneSignature.TryVerify(other.PublicKeyBase64, Revision, Checksum, Document,
            signature, out _));
    }

    [Fact]
    public void 空签名与空公钥都拒绝并给出原因()
    {
        var key = NewKey();

        Assert.False(PcgSceneSignature.TryVerify(key.PublicKeyBase64, Revision, Checksum, Document,
            string.Empty, out string missingSignature));
        Assert.Contains("没有签名", missingSignature);

        Assert.False(PcgSceneSignature.TryVerify(string.Empty, Revision, Checksum, Document,
            "AAAA", out string missingKey));
        Assert.Contains("公钥", missingKey);
    }

    [Fact]
    public void 公私钥指纹一致且为十六位()
    {
        var key = NewKey();

        Assert.True(PcgSceneSignature.TryKeyIdFromPrivateKey(key.PrivateKeyPem, out string fromPrivate));
        Assert.True(PcgSceneSignature.TryKeyIdFromPublicKey(key.PublicKeyBase64, out string fromPublic));

        Assert.Equal(fromPrivate, fromPublic);
        Assert.Equal(16, fromPrivate.Length);
    }

    [Fact]
    public void 坏私钥不会安静地签出空串()
    {
        Assert.False(PcgSceneSignature.TrySign("not a pem", Revision, Checksum, Document,
            out string signature, out string error));

        Assert.False(string.IsNullOrEmpty(error));
        Assert.Equal(string.Empty, signature);
    }
}
