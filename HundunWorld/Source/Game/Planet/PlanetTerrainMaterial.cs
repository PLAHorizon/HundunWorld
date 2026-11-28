using System;
using FlaxEngine;

namespace HundunWorld.Game.Planet
{
    /// <summary>
    /// 取引擎自带的 <c>DefaultTerrainMaterial</c>（按资产 Guid 加载）。
    /// <para>按路径 <c>"Engine/DefaultTerrainMaterial"</c> 会被按<em>工程</em> Content 解析，
    /// 日志里刷 <c>Missing file '.../HundunWorld/Engine/DefaultTerrainMaterial'</c>、SetMaterial 恒不执行（§13.81），
    /// 于是近景地形与壳都没有材质，画面是一块纯白板。Guid 是引擎资产身份，必须用它加载。</para>
    /// </summary>
    internal static class PlanetTerrainMaterial
    {
        /// <summary>引擎 Content/Engine/DefaultTerrainMaterial.flax 的资产 Id。</summary>
        static readonly Guid DefaultTerrainMaterialId = new Guid("f0608717-9f7b-4bbd-b81e-d5540a457de2");

        static MaterialBase _cached;
        static bool _tried;

        /// <summary>加载失败返回 null（调用方保持引擎默认，不能因此中断地形上线）。</summary>
        public static MaterialBase LoadDefault()
        {
            if (_tried) return _cached;
            _tried = true;
            try
            {
                _cached = Content.Load<MaterialBase>(DefaultTerrainMaterialId, 10000.0);
            }
            catch (Exception)
            {
                _cached = null;
            }
            return _cached;
        }
    }
}