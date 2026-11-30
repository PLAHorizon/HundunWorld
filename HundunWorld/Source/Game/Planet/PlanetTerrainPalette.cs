using System;
using System.Collections.Generic;
using FlaxEngine;

namespace HundunWorld.Game.Planet
{
    /// <summary>地表分带：由海拔与坡度决定的五档地貌。</summary>
    public enum PlanetTerrainBand
    {
        Water = 0,
        Lowland = 1,
        Highland = 2,
        Rock = 3,
        Snow = 4,
    }

    /// <summary>
    /// 地表分带的<b>共享调色板</b>：分带判定、固定颜色与按带缓存的材质实例。
    /// <para>近景 chunk（<see cref="PlanetNearFieldDriver"/>）与中远景壳（<see cref="PlanetShellDriver"/>）
    /// 共用同一套阈值与颜色，保证两处看到的是同一条色带，不会各算一份。</para>
    /// </summary>
    public static class PlanetTerrainPalette
    {
        private static readonly Dictionary<PlanetTerrainBand, MaterialBase> Cache =
            new Dictionary<PlanetTerrainBand, MaterialBase>();

        /// <summary>按海拔（相对海平面，cm）与坡度分带；陡坡优先于低海拔，归入 Rock。</summary>
        public static PlanetTerrainBand BandFor(float elevationAboveSeaCm, float slope)
        {
            PlanetTerrainBand band;
            if (elevationAboveSeaCm <= 0f) band = PlanetTerrainBand.Water;
            else if (elevationAboveSeaCm <= 550000f) band = PlanetTerrainBand.Lowland;
            else if (elevationAboveSeaCm <= 700000f) band = PlanetTerrainBand.Highland;
            else if (elevationAboveSeaCm <= 900000f) band = PlanetTerrainBand.Rock;
            else band = PlanetTerrainBand.Snow;

            if (slope >= 0.5f && (band == PlanetTerrainBand.Lowland || band == PlanetTerrainBand.Highland))
                band = PlanetTerrainBand.Rock;
            return band;
        }

        /// <summary>各带固定颜色（sRGB）。</summary>
        public static Color ColorForBand(PlanetTerrainBand band)
        {
            switch (band)
            {
                case PlanetTerrainBand.Water: return new Color(0x2E / 255f, 0x4A / 255f, 0x66 / 255f, 1f);
                case PlanetTerrainBand.Lowland: return new Color(0x4C / 255f, 0x6B / 255f, 0x3C / 255f, 1f);
                case PlanetTerrainBand.Highland: return new Color(0x7A / 255f, 0x6F / 255f, 0x4E / 255f, 1f);
                case PlanetTerrainBand.Rock: return new Color(0x6B / 255f, 0x66 / 255f, 0x5F / 255f, 1f);
                case PlanetTerrainBand.Snow: return new Color(0xE6 / 255f, 0xEC / 255f, 0xF2 / 255f, 1f);
                default: return Color.White;
            }
        }

        /// <summary>
        /// 按带取材质实例（首次创建、之后缓存）。引擎地形材质加载失败返回 null，
        /// 消费者须保留既有材质并只警告一次。
        /// </summary>
        public static MaterialBase MaterialForBand(PlanetTerrainBand band)
        {
            if (Cache.TryGetValue(band, out var cached)) return cached;

            MaterialBase made = null;
            try
            {
                var baseMaterial = PlanetTerrainMaterial.LoadDefault();
                if (baseMaterial != null)
                {
                    var instance = Content.CreateVirtualAsset<MaterialInstance>();
                    if (instance != null)
                    {
                        instance.BaseMaterial = baseMaterial;
                        instance.SetParameterValue("Color", ColorForBand(band));
                        made = instance;
                    }
                }
            }
            catch (Exception)
            {
                made = null;
            }

            Cache[band] = made;
            return made;
        }

        /// <summary>清空材质实例缓存（引擎材质加载器的复位由 <see cref="PlanetTerrainMaterial"/> 自身负责）。</summary>
        public static void ResetCache()
        {
            Cache.Clear();
        }
    }
}