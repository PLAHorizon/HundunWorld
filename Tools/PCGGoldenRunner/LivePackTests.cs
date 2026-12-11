// PCG Plugin - Executable tests for the live content pack protocol (the same sources the gateway ships).
//
// These files live in Horizon.Game.Message, but that assembly's bin is routinely locked by a running
// gateway/Silo (and by the IDE). Linking the three protocol sources here keeps the *rules* executable
// without a live service: canonical text, checksum, signature domain separation, replay/expiry policy and
// AOI subsetting. A pack that cannot prove these offline is not safe to put on the wire.

using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using Horizon.Game.Message.Network;

using CheckDelegate = PCGGoldenRunner.NodeBehaviourTests.CheckDelegate;

namespace PCGGoldenRunner
{
    internal static class LivePackTests
    {
        private static CheckDelegate _check;

        private static void check(bool ok, string what, string detail = null) => _check(what, ok, detail);

        internal static void Run(CheckDelegate callback)
        {
            _check = callback;

            SignAndVerify();
            Tampering();
            PolicyRules();
            CanonicalForm();
            AoiSubset();
        }

        private static (string PrivateKeyPem, string PublicKeyBase64) NewKey()
        {
            using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);

            return (ecdsa.ExportPkcs8PrivateKeyPem(),
                    Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo()));
        }

        private static PcgLivePackMessage Build(string privateKeyPem, int chunkCount = 2)
        {
            var chunks = new PcgLiveChunkPayload[chunkCount];

            for (int i = 0; i < chunkCount; i++)
            {
                chunks[i] = new PcgLiveChunkPayload
                {
                    X = i,
                    Z = 0,
                    Graph = "forest_summer",
                    Seed = 20261207 + i,
                    ClimateKey = "v1;s=1;t=10;e=0",
                    ContentHash = new string((char)('a' + i), 64),
                    Params = new[]
                    {
                        new PcgLiveParamPayload { Name = "Bloom", Kind = "Float", Number = 0.2f },
                        new PcgLiveParamPayload { Name = "DensityScale", Kind = "Float", Number = 0.8f + i * 0.05f },
                    },
                    RemovedLayers = new[] { "snowbank" },
                };
            }

            var pack = new PcgLivePackMessage
            {
                PackId = "live-1",
                WorldId = 42,
                Revision = 3,
                BaseRevision = 2,
                IssuedAtUnix = 1000,
                ExpiresAtUnix = 2000,
                Climate = new PcgLiveClimatePayload
                {
                    Season = 1,
                    YearPhaseQ = 16384,
                    SolarTerm = 10,
                    EcologyPhase = 0,
                    TemperatureDeciC = 245,
                    HumidityPct = 62,
                    SnowPct = 0,
                    WindDeciMps = 25,
                    WetnessPct = 30,
                    TimeOfDayMinutes = 720,
                },
                ClimateKey = "v1;s=1;t=10;e=0",
                Chunks = chunks,
                RemovedChunks = new[] { PcgLiveChunkKey.Of(-9, -9) },
            };

            pack.Seal();

            // A signing failure here is a harness bug, not a policy rejection: surface it loudly.
            if (!pack.TrySign(privateKeyPem, out string error))
                throw new InvalidOperationException("测试包签名失败：" + error);

            return pack;
        }

        private static PcgLivePackPolicy PolicyFor(string publicKey) => new PcgLivePackPolicy
        {
            WorldId = 42,
            PublicKey = publicKey,
            NowUnix = 1500,
            AppliedRevision = 2,
        };

        private static void SignAndVerify()
        {
            var key = NewKey();
            var pack = Build(key.PrivateKeyPem);
            var policy = PolicyFor(key.PublicKeyBase64);

            check(pack.TryVerifyChecksum(out string checksumError), "封包后的校验和与内容一致", checksumError);
            check(!string.IsNullOrEmpty(pack.Signature) && !string.IsNullOrEmpty(pack.KeyId), "封包写出签名与密钥指纹");
            check(policy.TryAuthorize(pack, out string error), "签名有效、世界/版本/有效期都对时授权通过", error);

            var wrongPolicy = PolicyFor(NewKey().PublicKeyBase64);
            check(!wrongPolicy.TryAuthorize(pack, out string wrongKeyError), "换一把公钥验不过");
            check(!string.IsNullOrEmpty(wrongKeyError), "换钥匙的拒绝给出原因");
        }

        private static void Tampering()
        {
            var key = NewKey();

            var seedChanged = Build(key.PrivateKeyPem);
            seedChanged.Chunks[0].Seed += 1;
            check(!seedChanged.TryVerifyChecksum(out _), "改分块种子后校验和验不过");

            var climateChanged = Build(key.PrivateKeyPem);
            climateChanged.Climate.SnowPct = 100;
            check(!PolicyFor(key.PublicKeyBase64).TryAuthorize(climateChanged, out _), "改气候字段后授权被拒");

            var graphRemoved = Build(key.PrivateKeyPem);
            graphRemoved.Chunks[0].Graph = string.Empty;
            graphRemoved.Chunks[0].GraphJson = string.Empty;
            graphRemoved.Seal();
            graphRemoved.TrySign(key.PrivateKeyPem, out _);
            check(!PolicyFor(key.PublicKeyBase64).TryAuthorize(graphRemoved, out string noGraphError),
                "既没有图名也没有内嵌图的块被拒");
            check(!string.IsNullOrEmpty(noGraphError), "缺图的拒绝给出原因");
        }

        private static void PolicyRules()
        {
            var key = NewKey();
            var pack = Build(key.PrivateKeyPem);

            var replay = PolicyFor(key.PublicKeyBase64);
            replay.AppliedRevision = 3;
            check(!replay.TryAuthorize(pack, out string replayError) &&
                  replayError.Contains("回放", StringComparison.Ordinal),
                "重放已应用的修订被拒");

            var expired = PolicyFor(key.PublicKeyBase64);
            expired.NowUnix = 10000;
            check(!expired.TryAuthorize(pack, out string expiredError) &&
                  expiredError.Contains("过期", StringComparison.Ordinal),
                "过期包被拒");

            var future = PolicyFor(key.PublicKeyBase64);
            future.NowUnix = 100;
            check(!future.TryAuthorize(pack, out string futureError) &&
                  futureError.Contains("未来", StringComparison.Ordinal),
                "未来签发的包被拒");

            var otherWorld = PolicyFor(key.PublicKeyBase64);
            otherWorld.WorldId = 43;
            check(!otherWorld.TryAuthorize(pack, out string worldError) &&
                  worldError.Contains("世界", StringComparison.Ordinal),
                "别的世界的包被拒");

            var duplicate = Build(key.PrivateKeyPem);
            duplicate.Chunks[1].X = duplicate.Chunks[0].X;
            duplicate.Chunks[1].Z = duplicate.Chunks[0].Z;
            duplicate.Seal();
            duplicate.TrySign(key.PrivateKeyPem, out _);
            check(!PolicyFor(key.PublicKeyBase64).TryAuthorize(duplicate, out string dupError) &&
                  dupError.Contains("两次", StringComparison.Ordinal),
                "同一包内重复分块被拒");

            var noExpiryKey = NewKey();
            var noExpiry = Build(noExpiryKey.PrivateKeyPem);
            noExpiry.ExpiresAtUnix = 0;
            noExpiry.Seal();
            noExpiry.TrySign(noExpiryKey.PrivateKeyPem, out _);
            var requireExpiry = PolicyFor(noExpiryKey.PublicKeyBase64);
            requireExpiry.RequireExpiry = true;
            check(!requireExpiry.TryAuthorize(noExpiry, out string expiryError) &&
                  expiryError.Contains("过期时刻", StringComparison.Ordinal),
                "策略要求过期时刻时无过期包被拒");
        }

        private static void CanonicalForm()
        {
            var key = NewKey();
            var pack = Build(key.PrivateKeyPem);

            string before = PcgLivePackJson.ToCanonicalJson(pack);
            string checksum = pack.Checksum;

            Array.Reverse(pack.Chunks);
            var reversedParams = pack.Chunks[0].Params;
            if (reversedParams != null && reversedParams.Length > 1)
            {
                var first = reversedParams[0];
                reversedParams[0] = reversedParams[1];
                reversedParams[1] = first;
            }

            check(before == PcgLivePackJson.ToCanonicalJson(pack), "规范文本与分块/参数顺序无关");
            check(checksum == pack.ComputeChecksum(), "重排后校验和不变");

            string wire = PcgLivePackJson.ToWireJson(pack);
            bool parsed = PcgLivePackJson.TryParse(wire, out var roundTripped, out string parseError);

            check(parsed, "线上 JSON 可以解析回来", parseError);
            check(parsed && roundTripped.Checksum == pack.Checksum, "往返后校验和原样保留");

            string roundTripError = null;
            bool authorized = parsed &&
                              PolicyFor(key.PublicKeyBase64).TryAuthorize(roundTripped, out roundTripError);
            check(authorized, "往返后仍能验签", roundTripError);
        }

        private static void AoiSubset()
        {
            var key = NewKey();
            var pack = Build(key.PrivateKeyPem, 4);

            var visible = new HashSet<long> { PcgLiveChunkKey.Of(1, 0), PcgLiveChunkKey.Of(3, 0) };
            var subset = PcgLiveAoi.Subset(pack, visible, 0);

            check(subset.Chunks.Length == 2, "AOI 只保留可见块", $"got {subset.Chunks.Length}");
            check(subset.Chunks[0].X == 1 && subset.Chunks[1].X == 3, "AOI 子集按 (Z, X) 规范排序");
            check(pack.Chunks.Length == 4 && !string.IsNullOrEmpty(pack.Signature), "裁剪不修改母包");
            check(string.IsNullOrEmpty(subset.Signature) && string.IsNullOrEmpty(subset.Checksum),
                "裁剪出的子集不带签名与校验和（必须重签）");

            var capped = PcgLiveAoi.Subset(pack, visible, 1);
            check(capped.Chunks.Length == 1, "AOI 子集遵守条数上限");
        }
    }
}
