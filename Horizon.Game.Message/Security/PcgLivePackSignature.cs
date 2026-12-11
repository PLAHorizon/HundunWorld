using System;

namespace Horizon.Game.Message.Security;

/// <summary>
/// 线上 PCG 内容包（<c>pcg-live</c>）的签名，在 <see cref="PcgSceneSignature"/> 之上做域分离。
/// </summary>
/// <remarks>
/// <para>
/// 内容包与场景文档共用同一把 ECDSA P-256 私钥，但覆盖的语义不同：场景文档是"整片世界的一次快照"，
/// 内容包是"某个世界在某一修订上的分块增量"。直接把包内容哈希塞进场景签名，一份内容包可以被
/// 当成场景文档重放（或反过来），审计里就会出现一条来源错误但签名有效的记录。
/// </para>
/// <para>
/// 做法与 <see cref="PcgRegionSignature"/> 相同：给校验和加固定前缀 <c>live:</c>，
/// 签名覆盖的字节因此不同，而调用方只需要走本类，不会各拼一份前缀。
/// </para>
/// <para>
/// 签名的文档部分是**规范 JSON**（<c>PcgLivePackJson.ToCanonicalJson</c>），
/// 它把分块与参数排序、并清空签名相关字段，所以发送端的消息顺序、字段顺序都不影响验签结果。
/// </para>
/// </remarks>
public static class PcgLivePackSignature
{
    /// <summary>域分离前缀。</summary>
    public const string DomainPrefix = "live:";

    /// <summary>把内容哈希包装成签名用的校验和。</summary>
    public static string ChecksumFor(string contentHash) => DomainPrefix + (contentHash ?? string.Empty);

    /// <summary>签名一版内容包；失败时返回 false 并给出可读原因（调用方据此 fail-closed）。</summary>
    public static bool TrySign(
        string privateKeyPem, int revision, string contentHash, string canonicalDocument,
        out string signature, out string error) =>
        PcgSceneSignature.TrySign(
            privateKeyPem, revision, ChecksumFor(contentHash), canonicalDocument, out signature, out error);

    /// <summary>验签一版内容包。</summary>
    public static bool TryVerify(
        string publicKeyBase64, int revision, string contentHash, string canonicalDocument,
        string signature, out string error) =>
        PcgSceneSignature.TryVerify(
            publicKeyBase64, revision, ChecksumFor(contentHash), canonicalDocument, signature, out error);

    /// <summary>公钥指纹（进日志与审计，便于核对"签的是哪把钥匙"）。</summary>
    public static bool TryKeyIdFromPrivateKey(string privateKeyPem, out string keyId) =>
        PcgSceneSignature.TryKeyIdFromPrivateKey(privateKeyPem, out keyId);
}
