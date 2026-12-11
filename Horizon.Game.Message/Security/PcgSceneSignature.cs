using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Horizon.Game.Message.Security
{
    /// <summary>
    /// PCG 场景文档的**内容级签名**（ECDSA P-256 / SHA-256）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 为什么需要它：修订号只能防"乱序 / 重推 / 两个人抢同一版"，防不了"有人伪造一份修订更大的文档"。
    /// 真正的内容防伪只有两条路——服务端签名，或服务端持有内容并逐字节比对。后者要求服务端理解 PCG 图，
    /// 而图的解析与生成只在客户端插件里；因此选前者：**服务端用私钥签，客户端用内置公钥验**。
    /// </para>
    /// <para>
    /// 签名覆盖 <c>Revision + Checksum + Document</c> 三者。只签文档不签修订，攻击者可以把旧文档
    /// 配上一个更大的修订号重放；只签修订不签文档，改内容不会被发现。校验和是提交方按内容算的，
    /// 它进签名后，客户端那一步"校验和是否与内容相符"的检查也一并被钉住。
    /// </para>
    /// <para>
    /// 规范字节序是手写的（不是 JSON 序列化）：字段顺序、长度前缀、大端整数都固定下来，
    /// 换一台机器、换一个 .NET 版本签出来的字节必须逐字相同，否则"服务端签过、客户端验不过"。
    /// </para>
    /// <para>
    /// 私钥**绝不入库**：开发期走环境变量 <c>HUNDUN_PCG_SIGNING_KEY_PEM</c> 或仓库外的本机文件，
    /// 生产走部署环境的密钥注入。仓库里只出现公钥（客户端内置），公钥泄露不构成风险。
    /// </para>
    /// </remarks>
    public static class PcgSceneSignature
    {
        /// <summary>签名算法标识（进日志与审计，便于密钥/算法轮换时对账）。</summary>
        public const string Algorithm = "ECDSA-P256-SHA256";

        private const string Magic = "HUNDUN-PCG-SCENE/1";

        /// <summary>把一次签名覆盖的内容折成规范字节（字段顺序与长度前缀是协议的一部分）。</summary>
        public static byte[] BuildCanonicalPayload(int revision, string checksum, string document)
        {
            byte[] checksumBytes = Encoding.UTF8.GetBytes(checksum ?? string.Empty);
            byte[] documentBytes = Encoding.UTF8.GetBytes(document ?? string.Empty);
            byte[] magicBytes = Encoding.ASCII.GetBytes(Magic);

            var buffer = new byte[magicBytes.Length + 1 + 4 + 4 + checksumBytes.Length + 4 + documentBytes.Length];
            int offset = 0;

            Buffer.BlockCopy(magicBytes, 0, buffer, offset, magicBytes.Length);
            offset += magicBytes.Length;

            buffer[offset++] = (byte)'\n';

            BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(offset, 4), revision);
            offset += 4;

            BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(offset, 4), checksumBytes.Length);
            offset += 4;
            Buffer.BlockCopy(checksumBytes, 0, buffer, offset, checksumBytes.Length);
            offset += checksumBytes.Length;

            BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(offset, 4), documentBytes.Length);
            offset += 4;
            Buffer.BlockCopy(documentBytes, 0, buffer, offset, documentBytes.Length);

            return buffer;
        }

        /// <summary>用私钥签一版文档；失败时返回 false 并给出可读原因（调用方据此 fail-closed）。</summary>
        public static bool TrySign(string privateKeyPem, int revision, string checksum, string document,
                                   out string signatureBase64, out string error)
        {
            signatureBase64 = string.Empty;
            error = null;

            if (string.IsNullOrWhiteSpace(privateKeyPem))
            {
                error = "没有配置 PCG 场景签名私钥。";
                return false;
            }

            try
            {
                using var ecdsa = ECDsa.Create();
                ecdsa.ImportFromPem(privateKeyPem);

                byte[] hash = SHA256.HashData(BuildCanonicalPayload(revision, checksum, document));
                byte[] signature = ecdsa.SignHash(hash, DSASignatureFormat.Rfc3279DerSequence);

                signatureBase64 = Convert.ToBase64String(signature);
                return true;
            }
            catch (Exception ex)
            {
                // 私钥格式不对是部署事故，必须让调用方看到具体异常而不是静默签出空串。
                error = $"签名失败：{ex.GetType().Name}: {ex.Message}";
                return false;
            }
        }

        /// <summary>
        /// 用公钥验一版文档。公钥可以是 Base64 的 SubjectPublicKeyInfo，也可以是 PEM。
        /// </summary>
        /// <returns>签名有效返回 true；否则 false 且 <paramref name="error"/> 说明是哪一步不过。</returns>
        public static bool TryVerify(string publicKey, int revision, string checksum, string document,
                                     string signatureBase64, out string error)
        {
            error = null;

            if (string.IsNullOrWhiteSpace(publicKey))
            {
                error = "客户端没有配置 PCG 场景验签公钥。";
                return false;
            }

            if (string.IsNullOrWhiteSpace(signatureBase64))
            {
                error = "这一版文档没有签名（拒绝落地）。";
                return false;
            }

            try
            {
                using var ecdsa = ECDsa.Create();
                ImportPublicKey(ecdsa, publicKey);

                byte[] signature = Convert.FromBase64String(signatureBase64);
                byte[] hash = SHA256.HashData(BuildCanonicalPayload(revision, checksum, document));

                if (!ecdsa.VerifyHash(hash, signature, DSASignatureFormat.Rfc3279DerSequence))
                {
                    error = "签名与内容不匹配（文档、修订号或校验和被改过）。";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                error = $"验签失败：{ex.GetType().Name}: {ex.Message}";
                return false;
            }
        }

        /// <summary>公钥指纹（SHA-256 前 8 字节的十六进制），进日志与审计，便于核对"签的是哪把钥匙"。</summary>
        public static bool TryKeyIdFromPublicKey(string publicKey, out string keyId)
        {
            keyId = string.Empty;

            if (string.IsNullOrWhiteSpace(publicKey))
                return false;

            try
            {
                using var ecdsa = ECDsa.Create();
                ImportPublicKey(ecdsa, publicKey);

                keyId = FingerprintOf(ecdsa.ExportSubjectPublicKeyInfo());
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>从私钥推出同一把钥匙的公钥指纹（签发时写进账本，和客户端报错里的指纹对得上）。</summary>
        public static bool TryKeyIdFromPrivateKey(string privateKeyPem, out string keyId)
        {
            keyId = string.Empty;

            if (string.IsNullOrWhiteSpace(privateKeyPem))
                return false;

            try
            {
                using var ecdsa = ECDsa.Create();
                ecdsa.ImportFromPem(privateKeyPem);

                keyId = FingerprintOf(ecdsa.ExportSubjectPublicKeyInfo());
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>从私钥导出公钥（Base64 SubjectPublicKeyInfo），用于生成"内置到客户端的那一串"。</summary>
        public static bool TryExportPublicKey(string privateKeyPem, out string publicKeyBase64, out string error)
        {
            publicKeyBase64 = string.Empty;
            error = null;

            if (string.IsNullOrWhiteSpace(privateKeyPem))
            {
                error = "没有配置 PCG 场景签名私钥。";
                return false;
            }

            try
            {
                using var ecdsa = ECDsa.Create();
                ecdsa.ImportFromPem(privateKeyPem);

                publicKeyBase64 = Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo());
                return true;
            }
            catch (Exception ex)
            {
                error = $"导出公钥失败：{ex.GetType().Name}: {ex.Message}";
                return false;
            }
        }

        private static void ImportPublicKey(ECDsa ecdsa, string publicKey)
        {
            string trimmed = publicKey.Trim();

            // PEM 直接交给 ImportFromPem；Base64 走 SPKI。两条都支持是为了让现场
            // 贴哪一份格式都能用（转格式失败在排查现场只会多一次来回）。
            if (trimmed.Contains("-----BEGIN", StringComparison.Ordinal))
            {
                ecdsa.ImportFromPem(trimmed);
                return;
            }

            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(trimmed), out _);
        }

        private static string FingerprintOf(byte[] subjectPublicKeyInfo)
        {
            byte[] hash = SHA256.HashData(subjectPublicKeyInfo);
            return Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
        }
    }
}
