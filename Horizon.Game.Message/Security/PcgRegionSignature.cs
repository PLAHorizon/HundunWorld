using System;

namespace Horizon.Game.Message.Security;

/// <summary>
/// 区域内容文档的签名（在 <see cref="PcgSceneSignature"/> 之上做域分离）。
/// </summary>
/// <remarks>
/// <para>
/// 两者共用同一把 ECDSA P-256 私钥，但覆盖的语义不同：场景文档是"整片世界的一次快照"，
/// 区域文档是"某一块的某一版"。如果直接把区域内容哈希塞进场景签名，
/// 一份区域文档可以被当成场景文档重放（或反过来），审计里就会留下一条来源错误但签名有效的记录。
/// </para>
/// <para>
/// 做法是给校验和加固定前缀 <c>region:</c>：签名覆盖的字节因此不同，
/// 而客户端与服务端只需要调用本类，不会各拼一份前缀。
/// </para>
/// </remarks>
public static class PcgRegionSignature
{
    /// <summary>域分离前缀。</summary>
    public const string DomainPrefix = "region:";

    /// <summary>把内容哈希包装成签名用的校验和。</summary>
    public static string ChecksumFor(string contentHash) => DomainPrefix + (contentHash ?? string.Empty);

    /// <summary>签名。</summary>
    public static bool TrySign(string privateKeyPem, int revision, string contentHash, string document,
                               out string signature, out string error) =>
        PcgSceneSignature.TrySign(privateKeyPem, revision, ChecksumFor(contentHash), document,
                                  out signature, out error);

    /// <summary>验签。</summary>
    public static bool TryVerify(string publicKeyBase64, int revision, string contentHash, string document,
                                 string signature, out string error) =>
        PcgSceneSignature.TryVerify(publicKeyBase64, revision, ChecksumFor(contentHash), document,
                                    signature, out error);

    /// <summary>公钥指纹。</summary>
    public static bool TryKeyIdFromPrivateKey(string privateKeyPem, out string keyId) =>
        PcgSceneSignature.TryKeyIdFromPrivateKey(privateKeyPem, out keyId);
}
