// PCG 线上内容 M5.8 断言：客户端信任锚与签名钥匙的一致性。
// 见 docs/PCG_LIVE_WORLD_M5_2026-12-10.md §36。
//
// 这一层只有一个问题要回答：**工具签出来的包，客户端那把钥匙认不认**。
// 它不靠"记得同时改两处"来保证——锚是 P-256、KeyId 是它的指纹、出包时会拿整串公钥
// 与锚逐字比一次。断言就是为了让"换了公钥忘了改指纹"这类事在离屏阶段就红。

using System;
using System.Security.Cryptography;
using Horizon.Game.Message.Security;
using HundunWorld.Game.PCG;
using PCG.Runtime;

using CheckDelegate = PCGGoldenRunner.NodeBehaviourTests.CheckDelegate;

namespace PCGGoldenRunner
{
    internal static class LiveTrustTests
    {
        private static CheckDelegate _check;
        private static void check(bool ok, string what, string detail = null) => _check(what, ok, detail);

        internal static void Run(CheckDelegate callback)
        {
            _check = callback;

            AnchorShape();
            AnchorEnforced();
            MismatchReported();
        }

        // ---- 信任锚的形状 ---------------------------------------------------

        private static void AnchorShape()
        {
            string anchor = PcgSceneTrust.PublicKeyBase64;

            bool parsed = TryParse(anchor, out int keySize);

            check(parsed, "trust anchor parses as SPKI");
            check(parsed && keySize == 256, "trust anchor is P-256", keySize.ToString());

            // KeyId 必须就是这把公钥的指纹：它是审计里"包是谁签的"唯一的对账依据。
            string fingerprint = FingerprintOf(anchor);

            check(PcgSceneTrust.KeyId == fingerprint, "trust key id matches anchor fingerprint",
                $"{PcgSceneTrust.KeyId} vs {fingerprint}");
            check(PcgSceneTrust.KeyId.Length == 16 &&
                  PcgSceneTrust.KeyId == PcgSceneTrust.KeyId.ToLowerInvariant(),
                "trust key id is 16 lowercase hex", PcgSceneTrust.KeyId);

            // 内容包与场景文档共用同一把钥匙：两处不一致时，总有一类内容会被静默拒掉。
            check(PcgLiveTrust.PublicKeyBase64 == PcgSceneTrust.PublicKeyBase64 &&
                  PcgLiveTrust.KeyId == PcgSceneTrust.KeyId,
                "live trust mirrors scene trust");
            check(PcgLiveTrust.Keys.Count == 1 &&
                  PcgLiveTrust.Keys.TryGetValue(PcgSceneTrust.KeyId, out string ringKey) &&
                  ringKey == PcgSceneTrust.PublicKeyBase64,
                "live trust key ring holds the anchor");
        }

        // ---- 锚确实在拦人 ---------------------------------------------------

        private static void AnchorEnforced()
        {
            using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            string otherPem = other.ExportPkcs8PrivateKeyPem();
            string otherPublic = Convert.ToBase64String(other.ExportSubjectPublicKeyInfo());

            const string checksum = "0123456789abcdef0123456789abcdef";
            const string document = "{\"probe\":1}";

            bool signed = PcgLivePackSignature.TrySign(
                otherPem, 3, checksum, document, out string signature, out string signError);

            check(signed && !string.IsNullOrEmpty(signature), "trust probe signs with a fresh key", signError);

            // 自己的钥匙验得过，客户端的锚验不过：锚不是摆设，它确实只认那一把。
            check(PcgLivePackSignature.TryVerify(otherPublic, 3, checksum, document, signature, out _),
                "trust probe verifies with its own key");
            check(!PcgLivePackSignature.TryVerify(
                      PcgSceneTrust.PublicKeyBase64, 3, checksum, document, signature, out string rejectError),
                "trust anchor rejects a foreign signature", rejectError);
        }

        // ---- 出包时把不匹配说出来 -------------------------------------------

        private static void MismatchReported()
        {
            using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            string otherPem = other.ExportPkcs8PrivateKeyPem();

            var request = new PcgLivePackRequest
            {
                Doc = Doc(Area("a", 0, 500, 0, 500)),
                WorldId = 720001,
                ChunkSize = 500f,
                NowUnix = 1_760_000_000,
                PrivateKeyPem = otherPem,
            };

            var result = PcgLivePackBuild.Build(request, new PCG.Live.PCGLiveGenerationCache(16), out string error);

            check(result != null && result.Signed, "trust mismatch build succeeds", error);
            check(result != null && !result.TrustMatched &&
                  !string.IsNullOrEmpty(result.TrustNote) &&
                  result.TrustNote.Contains(PcgSceneTrust.KeyId),
                "trust mismatch is reported with the anchor id", result?.TrustNote);
            check(result != null && result.Summary().Contains("不一致"),
                "trust mismatch shows up in the summary", result?.Summary());
        }

        // ---- 工具 -----------------------------------------------------------

        private static bool TryParse(string publicKeyBase64, out int keySize)
        {
            keySize = 0;

            try
            {
                using var ecdsa = ECDsa.Create();
                ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyBase64), out _);
                keySize = ecdsa.KeySize;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string FingerprintOf(string publicKeyBase64)
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyBase64), out _);

            byte[] spki = ecdsa.ExportSubjectPublicKeyInfo();
            return Convert.ToHexString(SHA256.HashData(spki), 0, 8).ToLowerInvariant();
        }

        private static PCGSceneDoc Doc(params PCGSceneArea[] areas) => new PCGSceneDoc
        {
            Name = "trust-test",
            Revision = 1,
            Areas = areas,
            Graphs = Array.Empty<PCGSceneGraph>(),
        };

        private static PCGSceneArea Area(string id, float minX, float maxX, float minZ, float maxZ) => new PCGSceneArea
        {
            Id = id,
            Enabled = true,
            Graph = "forest",
            Position = FlaxEngine.Vector3.Zero,
            Rotation = FlaxEngine.Vector3.Zero,
            Scale = FlaxEngine.Vector3.One,
            VolumeMin = new FlaxEngine.Vector3(minX, -100f, minZ),
            VolumeMax = new FlaxEngine.Vector3(maxX, 100f, maxZ),
            Seed = 20261210,
            Parameters = Array.Empty<PCGSceneParam>(),
        };
    }
}
