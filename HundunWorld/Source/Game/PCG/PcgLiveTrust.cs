using System.Collections.Generic;

namespace HundunWorld.Game.PCG
{
    /// <summary>
    /// 线上内容包的客户端信任锚。
    /// </summary>
    /// <remarks>
    /// 复用场景文档同一把服务端签名公钥：两类内容有各自的域分离前缀（<c>live:</c> 与场景文档前缀），
    /// 同一把钥匙签不出可互相重放的文档。轮换时两处一起换，并由 <see cref="Keys"/> 同时保留新旧，
    /// 客户端只在包里的 KeyId 对不上时拒绝。
    /// </remarks>
    public static class PcgLiveTrust
    {
        /// <summary>当前签名公钥（Base64 SubjectPublicKeyInfo）。</summary>
        public const string PublicKeyBase64 = PcgSceneTrust.PublicKeyBase64;

        /// <summary>当前公钥指纹，仅用于日志对账。</summary>
        public const string KeyId = PcgSceneTrust.KeyId;

        /// <summary>密钥轮换期间认识的公钥环：KeyId → 公钥。</summary>
        public static readonly IReadOnlyDictionary<string, string> Keys =
            new Dictionary<string, string>(System.StringComparer.Ordinal)
            {
                [KeyId] = PublicKeyBase64,
            };
    }
}