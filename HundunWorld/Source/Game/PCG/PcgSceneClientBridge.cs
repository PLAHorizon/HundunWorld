using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FlaxEngine;
using Horizon.Game.Message.Network;
using PCG.Graph;
using PCG.Runtime;

namespace HundunWorld.Game.PCG
{
    /// <summary>
    /// PCG 场景文档在客户端这一侧的门：接住服务端下发的文档（网络线程），
    /// 切到主线程交给场景里的 <see cref="PCGSceneDirector"/> 落地；
    /// 以及把 GM 本地编辑的一份文档打包成上行提交。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么必须有"切线程"这一层。</b>客户端消息处理器跑在网络线程（见
    /// <c>WorldScriptMessageHandler</c> 的注解），而落地会建 Actor、跑生成、读场景——
    /// 这些只能在主线程做。<see cref="Scripting.InvokeOnUpdate"/> 把这段排到下一帧更新，
    /// 顺带还避开了"在网络帧中途改场景树"这一类时序问题。
    /// </para>
    /// <para>
    /// <b>为什么提交前要改修订号。</b>服务端按"当前 + 1"乐观并发受理，而本地文件里的修订号
    /// 是作者随手写的。提交前统一改成"本地已落地版本 + 1"并重算校验和，
    /// 于是"改了内容忘了改修订号"不再是操作者的负担，也不会因此被拒。
    /// </para>
    /// </remarks>
    public static class PcgSceneClientBridge
    {
        /// <summary>收到服务端下发的一版文档（<b>网络线程</b>）。</summary>
        public static void OnUpdateReceived(PcgSceneUpdateMessage message)
        {
            if (message == null || string.IsNullOrEmpty(message.Document))
                return;

            // 复制一份局部引用再排队：消息对象归网络层所有，不该被跨线程长期持有。
            // 签名两字段必须一起复制——漏了它们，落到主线程时每一版都会被判"没有签名"而拒收。
            var copy = new PcgSceneUpdateMessage
            {
                Revision = message.Revision,
                Checksum = message.Checksum ?? string.Empty,
                Document = message.Document,
                OperatorCharacterId = message.OperatorCharacterId,
                IssuedAtUnixMs = message.IssuedAtUnixMs,
                IsSnapshot = message.IsSnapshot,
                Signature = message.Signature ?? string.Empty,
                SignatureKeyId = message.SignatureKeyId ?? string.Empty,
            };

            Scripting.InvokeOnUpdate(() => Apply(copy));
        }

        /// <summary>把一份本地文档打包成上行提交的内容（不改网络状态，调用方负责发）。</summary>
        /// <param name="name">文档名/路径：先找工程 Content/PCG/Scenes，再找 Saved/PCG/Live。</param>
        public static bool TryBuildPush(string name, out string document, out int expectedRevision,
                                        out string checksum, out string error)
        {
            document = null;
            checksum = null;
            expectedRevision = 0;
            error = null;

            if (!TryReadDocument(name, out string json, out error))
                return false;

            if (!PCGSceneDocJson.TryParse(json, out var doc, out error))
                return false;

            var director = FindDirector();

            // 修订号只有一个来源：服务端（经它下发、由导演记住）。本地没有已落地版本时从 0 起，
            // **不参考文件里写的数字**——那份数字是作者手写的，照着它推会与服务端账本分叉，
            // 而且"本地没有版本"时永远推不上去（每次都会猜同一个过期基础版本）。
            expectedRevision = director?.Current?.Revision ?? 0;
            doc.Revision = expectedRevision + 1;
            doc.Seal();

            string payload = PCGSceneDocJson.ToJson(doc);

            int bytes = Encoding.UTF8.GetByteCount(payload);
            if (bytes > PcgSceneLimits.MaxDocumentBytes)
            {
                // 图里的画布布局（EditorData）与生成无关，却常常占一大半。
                // 先剥掉它再量一次：这一步能把很多"就差一点"的文档救回来。
                int stripped = StripEditorData(doc);
                if (stripped > 0)
                {
                    doc.Seal();
                    payload = PCGSceneDocJson.ToJson(doc);
                    bytes = Encoding.UTF8.GetByteCount(payload);
                }
            }

            if (bytes > PcgSceneLimits.MaxDocumentBytes)
            {
                error = $"文档 {bytes} 字节，超过上限 {PcgSceneLimits.MaxDocumentBytes}，" +
                        "且剥掉图的画布布局后仍然超限；请拆成多次推送或减少随文档携带的图。";
                return false;
            }

            document = payload;
            checksum = doc.Checksum;

            Debug.Log($"[PCG] 场景文档 #{doc.Revision} 已打包：{bytes} 字节，{doc.Areas.Length} 个区域，" +
                      $"基于 #{expectedRevision}。");

            return true;
        }

        /// <summary>一句话说清本地导演的状态（<c>/pcg status</c> 用）。</summary>
        public static string StatusText()
        {
            var directors = FindDirectors();

            if (directors.Count == 0)
                return "场景里没有 PCG 场景导演（PCGSceneDirector）；先把导演放进场景再推送。";

            if (directors.Count > 1)
                return $"场景里有 {directors.Count} 个 PCG 场景导演；推送会同时落到它们身上，状态请分别看。";

            var director = directors[0];
            var audit = director.Audit.Last;

            var text = new StringBuilder(128);
            text.Append(director.Status);

            if (audit != null)
                text.Append("；最近一条：").Append(audit);

            return text.ToString();
        }

        /// <summary>本地是否存在可推送的文档（给命令提示用）。</summary>
        public static bool DocumentExists(string name) => TryReadDocument(name, out _, out _);

        // ---- 内部 ----------------------------------------------------------

        private static void Apply(PcgSceneUpdateMessage message)
        {
            // 先验签再落地：修订号只防乱序/重推，防不了有人伪造一份"修订更大"的文档。
            // 验不过就**一步都不动**（既不建 Actor 也不改体积），并留一条拒绝审计——
            // 静默显示旧世界会让人以为是"这次推送没效果"，而不是"有人动过手"。
            if (!Horizon.Game.Message.Security.PcgSceneSignature.TryVerify(
                    PcgSceneTrust.PublicKeyBase64,
                    message.Revision,
                    message.Checksum ?? string.Empty,
                    message.Document,
                    message.Signature,
                    out string signatureError))
            {
                Debug.LogError($"[PCG] 场景文档 #{message.Revision} 验签失败，已拒绝落地：{signatureError}" +
                               $"（签名钥 {message.SignatureKeyId}）");

                RecordRejected(message, signatureError);
                return;
            }

            var directors = FindDirectors();

            if (directors.Count == 0)
            {
                Debug.LogWarning($"[PCG] 收到场景文档 #{message.Revision}，但场景里没有 PCGSceneDirector，无法落地。");
                return;
            }

            string operatorId = message.OperatorCharacterId.ToString();

            for (int i = 0; i < directors.Count; i++)
            {
                var director = directors[i];

                // 提交者自己也会收到广播：那份正是它刚发出去的版本，落地一次即可。
                // 这里提前认出来，免得在审计里留下一条"重复推送"的噪声记录。
                if (director.Current != null &&
                    director.Current.Revision == message.Revision &&
                    string.Equals(director.Current.Checksum, message.Checksum, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                bool ok = director.ApplyDocument(message.Document, PCGSceneOrigin.Remote, operatorId, out string error);

                if (!ok)
                {
                    Debug.LogWarning($"[PCG] 场景文档 #{message.Revision} 落地失败：{error}");
                    continue;
                }

                Debug.Log($"[PCG] 场景文档 #{message.Revision} 已落地" +
                          (message.IsSnapshot ? "（补发）" : string.Empty) + $"：{director.Status}");
            }
        }

        /// <summary>验签失败时把这次拒绝写进每个导演的审计（没有导演就只剩 Debug.LogError）。</summary>
        private static void RecordRejected(PcgSceneUpdateMessage message, string reason)
        {
            var directors = FindDirectors();

            if (directors.Count == 0)
                return;

            string checksum = message.Checksum ?? string.Empty;

            if (checksum.Length > 16)
                checksum = checksum.Substring(0, 16);

            for (int i = 0; i < directors.Count; i++)
            {
                directors[i].Audit.Record(new PCGSceneAuditEntry
                {
                    Revision = message.Revision,
                    Outcome = PCGSceneOutcome.Rejected,
                    Origin = PCGSceneOrigin.Remote.ToString(),
                    Operator = message.OperatorCharacterId.ToString(),
                    Checksum = checksum,
                    Detail = "验签失败：" + reason,
                });
            }
        }

        private static bool TryReadDocument(string name, out string json, out string error)        {
            json = null;
            error = null;

            string trimmed = (name ?? string.Empty).Trim();

            if (trimmed.Length == 0)
            {
                error = "用法：/pcg push <文档名>（例如 /pcg push valley_north）。";
                return false;
            }

            // 开发期在工程里，发布后在 Saved/PCG/Live：两条路都试一遍，谁在就用谁。
            if (PCGSceneFile.TryRead(trimmed, out json, out error))
                return true;

            string liveFolder = PCGSceneFile.LiveFolder();
            if (!string.IsNullOrEmpty(liveFolder))
            {
                string candidate = Path.Combine(liveFolder,
                    trimmed.EndsWith(PCGSceneFile.Extension, StringComparison.OrdinalIgnoreCase)
                        ? trimmed
                        : trimmed + PCGSceneFile.Extension);

                if (File.Exists(candidate))
                {
                    try
                    {
                        json = File.ReadAllText(candidate, Encoding.UTF8);
                        error = null;
                        return true;
                    }
                    catch (Exception ex)
                    {
                        error = $"读不了 '{candidate}'：{ex.GetType().Name}: {ex.Message}";
                        return false;
                    }
                }
            }

            return false;
        }

        /// <summary>剥掉随文档携带的图里的画布布局；返回被剥掉的总字符数（0 = 没什么可剥）。</summary>
        private static int StripEditorData(PCGSceneDoc doc)
        {
            var graphs = doc?.Graphs;
            if (graphs == null)
                return 0;

            int removed = 0;

            for (int i = 0; i < graphs.Length; i++)
            {
                var packed = graphs[i];
                if (packed == null || string.IsNullOrEmpty(packed.Json))
                    continue;

                if (!PCGGraphJson.TryParse(packed.Json, out var graph, out _))
                    continue;

                if (string.IsNullOrEmpty(graph.EditorData))
                    continue;

                removed += graph.EditorData.Length;
                graph.EditorData = string.Empty;
                packed.Json = PCGGraphJson.ToJson(graph);
            }

            return removed;
        }

        private static PCGSceneDirector FindDirector()
        {
            var directors = FindDirectors();
            return directors.Count > 0 ? directors[0] : null;
        }

        private static List<PCGSceneDirector> FindDirectors()
        {
            var found = new List<PCGSceneDirector>(2);

            // 用基类枚举再判类型：PCGVolume 就 Lambda 了一样的写法，不依赖泛型是否按子类过滤。
            var actors = Level.GetActors<Actor>();
            if (actors == null)
                return found;

            for (int i = 0; i < actors.Length; i++)
            {
                if (actors[i] is PCGSceneDirector director && director.IsActiveInHierarchy)
                    found.Add(director);
            }

            return found;
        }
    }
}
