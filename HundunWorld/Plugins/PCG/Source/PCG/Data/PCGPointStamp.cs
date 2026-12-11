// PCG 插件 - 手工点印章
// 属于 FlaxEngine PCG 插件。见 docs/PCG_PLUGIN_DESIGN.md §7.1。

using System;
using FlaxEngine;

namespace PCG
{
    /// <summary>
    /// 一笔手工放置：位置、朝向、缩放、模型，以及一个用于过滤的标签。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 手工印章是图的**一等输入**，不是生成出来的东西：它存在体积上（<c>PCGVolume.Stamps</c>），
    /// 重生成只清上一次的产物，印章原样留着。这样"先让程序化撒一片，再手工补几棵被漏掉的树"
    /// 才是一件可重复的事——再跑一次图不会把手工那几笔冲掉。
    /// </para>
    /// <para>
    /// <see cref="Id"/> 是稳定种子来源：同一个 id 在每次重生成里都得到同一个 <c>Seed</c>，
    /// 于是手工物件身上的随机朝向/缩放不会每次重跑都跳一遍。
    /// </para>
    /// </remarks>
    [Serializable]
    public struct PCGPointStamp
    {
        /// <summary>稳定 id；空字符串也能用，但同 id 会得到同一种子，所以应保持唯一。</summary>
        public string Id;

        /// <summary>世界位置。</summary>
        public Vector3 Position;

        /// <summary>朝向。</summary>
        public Quaternion Rotation;

        /// <summary>缩放（与点的缩放同一种类型）。</summary>
        public Float3 Scale;

        /// <summary>要摆的模型路径；空表示由下游节点决定。</summary>
        public string ModelPath;

        /// <summary>用于按标签过滤（大小写不敏感）。</summary>
        public string Tag;
    }
}
