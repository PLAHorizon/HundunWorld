// PCG 插件 - 生成结果缓存键：同一 (图, 种子, 气候, 参数) 永远长出同一份输出。
// 属于 FlaxEngine PCG 插件。对应 UE5 的 pcg.Cache.Runtime：缓存 CPU 节点输出，
// 避免同一份输入被反复执行。

using System;
using System.Globalization;
using System.Collections.Generic;
using System.Text;
using PCG.Runtime;

namespace PCG.Live
{
    /// <summary>
    /// 生成结果的缓存键。键覆盖图身份（内嵌图优先于图名）、种子、气候内容键与参数。
    /// </summary>
    /// <remarks>
    /// 连续天气值刻意不进键：雪压变化了，林子雪压得更低，但仍然是\"同一份生成\"，
    /// 只是参数不同——参数已经进了键，所以雪压变化会自然产生新键。
    /// </remarks>
    public static class PCGLiveGenerationCacheKey
    {
        public static string For(PCGChunkContent chunk)
        {
            if (chunk == null)
                throw new ArgumentNullException(nameof(chunk));

            var builder = new StringBuilder(128);

            // 内嵌图优先：两份内容即使图名相同，内嵌图不同也算不同生成。
            string graphIdentity = string.IsNullOrEmpty(chunk.GraphJson) ? (chunk.Graph ?? string.Empty) : ("json:" + chunk.GraphJson);
            builder.Append(graphIdentity).Append('|');
            builder.Append(chunk.Seed).Append('|');
            builder.Append(chunk.ClimateKey ?? string.Empty).Append('|');

            var sorted = new List<PCGSceneParam>();
            if (chunk.Params != null)
            {
                for (int i = 0; i < chunk.Params.Length; i++)
                    if (chunk.Params[i] != null)
                        sorted.Add(chunk.Params[i]);
            }
            sorted.Sort((a, b) =>
            {
                int byName = string.CompareOrdinal(a.Name ?? string.Empty, b.Name ?? string.Empty);
                return byName != 0 ? byName : string.CompareOrdinal(a.Kind ?? string.Empty, b.Kind ?? string.Empty);
            });

            builder.Append(sorted.Count).Append('|');
            for (int i = 0; i < sorted.Count; i++)
            {
                var p = sorted[i];
                builder.Append(p.Name ?? string.Empty).Append('=').Append(p.Kind ?? string.Empty).Append(':');
                builder.Append(p.Number.ToString("R", CultureInfo.InvariantCulture)).Append(',');
                builder.Append(p.Vector.X.ToString("R", CultureInfo.InvariantCulture)).Append(',');
                builder.Append(p.Vector.Y.ToString("R", CultureInfo.InvariantCulture)).Append(',');
                builder.Append(p.Vector.Z.ToString("R", CultureInfo.InvariantCulture)).Append(',');
                builder.Append(p.Text ?? string.Empty).Append('|');
            }

            return builder.ToString();
        }

        public static string For(string graph, int seed, string climateKey, PCGSceneParam[] parameters) =>
            For(new PCGChunkContent
            {
                Graph = graph ?? string.Empty,
                Seed = seed,
                ClimateKey = climateKey ?? string.Empty,
                Params = parameters ?? Array.Empty<PCGSceneParam>(),
            });
    }
}