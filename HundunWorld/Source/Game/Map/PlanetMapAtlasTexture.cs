using System;
using FlaxEngine;
using Horizon.Planet;
using Horizon.Planet.Map;

namespace HundunWorld.Game.Map
{
    /// <summary>
    /// 把 P2 生成的六面 RGBA8 底图搬上 GPU：六张独立 2D 纹理，逐面上传。
    ///
    /// <para><b>为什么是六张而不是一张 atlas：</b><c>TextureData.SetPixels</c> 没有
    /// 目标偏移参数（只有 mipIndex / arrayIndex），拼成 512×3072 就只能整张重传——
    /// 逐面就绪、逐面上传的设计直接失效。六张独立纹理还能让渲染侧对每个面单独做剔除，
    /// 不可见的面连采样都不发生。</para>
    ///
    /// <para><b>为什么是 <c>R8G8B8A8_UNorm</c> 而不是 <c>_UNorm_sRGB</c>（已查证，不是猜）：</b>
    /// 底图字节是<b>已经 gamma 编码过的显示值</b>（<see cref="PlanetMapAtlasPalette"/> 的 LUT 里有
    /// <c>pow(v, 1/2.2)</c>），它们必须<b>原样</b>写进屏幕，中间不能让 GPU 做一次 sRGB→线性解码。
    /// 三条证据都指向"UI 的目标缓冲是 gamma 空间"：</para>
    /// <list type="number">
    /// <item>本工程的 <c>Content/Settings/Graphics Settings.json</c> 是 <c>"GammaColorSpace": true</c>
    /// （Flax 的默认值也是 <c>true</c>，见 <c>Engine/Core/Config/GraphicsSettings.h:195</c>），
    /// 即整条管线不做 final gamma encode，backbuffer 里放的就是显示值。</item>
    /// <item>GUI 着色器只有在顶点数据里带了 <c>RENDER2D_FEATURE_REMOVE_GAMMA</c> 位时才做
    /// <c>LinearToSrgb</c>（<c>Shaders/GUICommon.hlsl:65</c>）——这一步的<b>唯一用途</b>就是
    /// 把"GPU 采 sRGB 纹理时自动解出来的线性值"再编回去，等于反向证明目标缓冲是 gamma 空间。</item>
    /// <item>那个特性位<b>没有任何代码去设</b>：全引擎 C++ 源码里只有枚举定义与着色器宏
    /// （<c>Render2D.h:56</c>），托管侧 <c>FlaxEngine.CSharp.dll</c> 的字符串表里
    /// <c>RemoveGamma</c> 也只出现一次（= 只有声明）。所以它恒为关。</item>
    /// </list>
    /// <para>结论：声明成 <c>_UNorm_sRGB</c> 会让 GPU 在采样时把 0.464 解成 0.18，
    /// 屏幕上表现为<b>整张图明显变暗、对比度被拉大</b>（不是发白——之前按"线性管线"猜的方向是反的）。
    /// 若哪天把工程切到 Linear 工作流，则要么保持 <c>_UNorm</c>，要么用 sRGB 格式并把
    /// <c>Render2D.Features |= RemoveGamma</c>——<b>两者必须成对</b>，只改一个就会偏。</para>
    ///
    /// <para><b>没有 mip：</b>L0 在全球视图里是 1.38 倍<b>放大</b>（texel 195 km vs 屏幕像素
    /// 141.6 km），本来就只需要 mip0。缩得很小时会闪烁，那是 P4 瓦片层要解决的（那里才有 mip 链）；
    /// 当前位置把缩放钳在 <see cref="HundunWorld.Game.UI.Ink.Components.PlanetMapGlobeView.MinZoom"/>，
    /// 正是为了让 L0 不被缩过头。</para>
    /// </summary>
    public sealed class PlanetMapAtlasTexture : IDisposable
    {
        /// <summary>面数（cube-sphere 六面）。</summary>
        public const int FaceCount = CubeSphere.FaceCount;

        /// <summary>
        /// 底图纹理格式。<b>这是查证后的结论，不是可调参数</b>（推导见类型注释）。
        /// <para>唯一会想改它的场合是排障：把它临时改成 <c>R8G8B8A8_UNorm_sRGB</c>，
        /// 若画面正好变对，说明上游 <see cref="PlanetMapAtlasPalette"/> 的 gamma 编码被谁去掉了——
        /// 那是另一个 bug，不要靠在末尾换格式来"修"它（会把亮度曲线换成非线性的，调色全乱）。</para>
        /// </summary>
        public const PixelFormat Format = PixelFormat.R8G8B8A8_UNorm;

        private readonly GPUTexture[] _textures;
        private readonly bool[] _ready;
        private readonly Color32[] _pixels;
        private readonly int _facePixels;

        private bool _disposed;

        public PlanetMapAtlasTexture(int facePixels = PlanetMapAtlasBuilder.DefaultFacePixels)
        {
            PlanetMapAtlasLayout.ValidateFacePixels(facePixels);

            _facePixels = facePixels;
            _textures = new GPUTexture[FaceCount];
            _ready = new bool[FaceCount];
            _pixels = new Color32[facePixels * facePixels];

            for (int face = 0; face < FaceCount; face++)
            {
                // mipLevels 显式给 1：默认值若带 mip，我们只传 mip0 就会采到未初始化的层级
                var desc = GPUTextureDescription.New2D(facePixels, facePixels, Format,
                                                       GPUTextureFlags.ShaderResource, 1);
                var texture = new GPUTexture();
                // 注意：GPUTexture.Init 返回 true 表示失败（0 = 成功）
                if (texture.Init(ref desc))
                {
                    Debug.LogError($"[PlanetMapAtlas] 面 {face} 的 GPUTexture.Init 失败");
                    throw new InvalidOperationException($"面 {face} 纹理创建失败");
                }

                _textures[face] = texture;
            }
        }

        public int FacePixels => _facePixels;

        public int ReadyCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < FaceCount; i++) if (_ready[i]) n++;
                return n;
            }
        }

        public bool IsComplete => ReadyCount == FaceCount;

        public bool IsFaceReady(int face) => face >= 0 && face < FaceCount && _ready[face];

        /// <summary>取某一面的纹理；未上传时返回 null（调用方应跳过绘制）。</summary>
        public GPUTexture GetFace(int face) =>
            face >= 0 && face < FaceCount && _ready[face] ? _textures[face] : null;

        /// <summary>
        /// 上传一面。必须<b>在 UI 线程</b>调用（<c>UploadData</c> 内部提交 GPU 任务）。
        /// </summary>
        /// <param name="face">面号 0..5（<see cref="CubeSphere"/> 的口径）。</param>
        /// <param name="rgba8">一面的 RGBA8 交错像素，长度须为 <c>FacePixels²×4</c>。</param>
        public bool UploadFace(int face, ReadOnlySpan<byte> rgba8)
        {
            if (_disposed) return false;
            if (face < 0 || face >= FaceCount)
                throw new ArgumentOutOfRangeException(nameof(face), face, "face 必须在 0..5");

            int expected = _facePixels * _facePixels * 4;
            if (rgba8.Length < expected)
                throw new ArgumentException($"一面的 RGBA 数据应为 {expected} 字节，实际 {rgba8.Length}", nameof(rgba8));

            // RGBA8 → Color32：Color32 的字段顺序就是 R,G,B,A，所以这是纯搬运。
            // 262144 次写入实测亚毫秒级，是"每帧只上一面"预算（< 8 ms）里最小的一块。
            for (int i = 0; i < _pixels.Length; i++)
            {
                int o = i * 4;
                _pixels[i] = new Color32(rgba8[o], rgba8[o + 1], rgba8[o + 2], rgba8[o + 3]);
            }

            // TextureData 是 FlaxEngine.Object：长期持有会被引擎 GC 回收掉 native 对象，
            // 之后每次 SetPixels 都会以"空引用"失败。改为每次上传现建、用完即销毁。
            var data = new TextureData();
            bool failed = false;
            try
            {
                if (data.Init(Format, _facePixels, _facePixels, 1, 1, 1))
                {
                    Debug.LogError($"[PlanetMapAtlas] 面 {face} TextureData.Init 失败");
                    failed = true;
                }
                else if (data.SetPixels(_pixels, 0, 0))
                {
                    Debug.LogError($"[PlanetMapAtlas] 面 {face} SetPixels 失败");
                    failed = true;
                }
                else if (_textures[face].UploadData(data, true))
                {
                    Debug.LogError($"[PlanetMapAtlas] 面 {face} UploadData 失败");
                    failed = true;
                }
            }
            finally
            {
                // UploadData(copyData: true) 在返回前已把数据拷走，这里销毁是安全的。
                try { FlaxEngine.Object.Destroy(data); }
                catch (Exception) { }
            }

            if (failed) return false;

            _ready[face] = true;
            return true;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            for (int i = 0; i < _textures.Length; i++)
            {
                var texture = _textures[i];
                if (texture == null) continue;

                // 与 CharacterPreview3D 的释放顺序一致：先放 GPU 侧，再销毁托管对象
                texture.ReleaseGPU();
                FlaxEngine.Object.Destroy(texture);
                _textures[i] = null;
                _ready[i] = false;
            }
        }
    }
}
