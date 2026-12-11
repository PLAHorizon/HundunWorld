using System;
using System.Collections.Generic;
using FlaxEngine;
using Horizon.Planet.Map;

namespace HundunWorld.Game.Map
{
    /// <summary>
    /// P4 瓦片的 GPU 纹理池：一块瓦片一张 256² 纹理，按最近使用回收槽位。
    ///
    /// <para><b>为什么不拼成一张 2048² atlas：</b>Flax 的 <c>TextureData.SetPixels</c> 没有"目标矩形"参数
    /// （只有 mipIndex / arrayIndex），往大 atlas 里补一块就得把整张 16 MB 重传一次。
    /// 每来一块瓦片重传 16 MB 会把"按需生成"变成"每帧 16 MB 带宽"。
    /// 一块一纹理的代价是每帧 64 次 draw call，而每次只有 2 个三角形——UI 本来就有这个量级的批次，
    /// 比带宽便宜得多。这也和 P2 的六面各一张纹理是同一条思路。</para>
    ///
    /// <para><b>槽位复用而不是销毁重建：</b>所有瓦片尺寸/格式相同，回收时直接往旧纹理上重新
    /// <c>UploadData</c> 即可，省掉每帧 CreateTexture/Destroy 的驱动开销。</para>
    ///
    /// <para><b>格式与 <see cref="PlanetMapAtlasTexture.Format"/> 必须一致。</b>结论见那个类的注释：
    /// 本工程是 Gamma 色彩空间、GUI 的 RemoveGamma 位全引擎无人设置，字节要原样进屏幕。</para>
    ///
    /// <para><b>线程：</b>只在 UI 线程调用（写入与绘制都在那里）。后台线程只负责算字节。</para>
    /// </summary>
    public sealed class PlanetMapTileTexture : IDisposable
    {
        /// <summary>默认槽位数。64 × 256² × 4 B = 16 MB，稳在相位表的 40 MB 预算内。</summary>
        public const int DefaultCapacity = 64;

        /// <summary>与 P2 底图同一个像素格式，理由见类型注释。</summary>
        public const PixelFormat Format = PlanetMapAtlasTexture.Format;

        private sealed class Slot
        {
            public GPUTexture Texture;
            public long KeyId;
            public bool Occupied;
            public long LastAccess;
        }

        private readonly Dictionary<long, Slot> _byKey = new Dictionary<long, Slot>();
        private readonly List<Slot> _slots = new List<Slot>();
        private readonly Color32[] _pixels;
        private readonly int _tilePixels;
        private readonly int _capacity;
        private long _clock;
        private bool _disposed;

        public PlanetMapTileTexture(int capacity = DefaultCapacity,
                                    int tilePixels = PlanetMapTileBuilder.DefaultTilePixels)
        {
            if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
            if (tilePixels < PlanetMapTileBuilder.MinTilePixels || tilePixels > PlanetMapTileBuilder.MaxTilePixels)
                throw new ArgumentOutOfRangeException(nameof(tilePixels));

            _capacity = capacity;
            _tilePixels = tilePixels;
            _pixels = new Color32[tilePixels * tilePixels];
        }

        public int TilePixels => _tilePixels;
        public int PayloadBytes => _tilePixels * _tilePixels * 4;
        public int Capacity => _capacity;

        /// <summary>当前驻留的瓦片数（≤ <see cref="Capacity"/>）。</summary>
        public int ResidentCount
        {
            get
            {
                int n = 0;
                foreach (var slot in _slots) if (slot.Occupied) n++;
                return n;
            }
        }

        /// <summary>显存占用（字节），不含 API 侧的常驻开销。</summary>
        public long GpuBytes => (long)ResidentCount * PayloadBytes;

        public bool Contains(long keyId) => _byKey.ContainsKey(keyId);

        /// <summary>取一块瓦片的纹理；未驻留返回 null（调用方应画占位色而不是跳过整块）。</summary>
        public GPUTexture TryGet(long keyId) =>
            _byKey.TryGetValue(keyId, out var slot) && slot.Occupied ? slot.Texture : null;

        /// <summary>
        /// 上传（或刷新）一块瓦片。返回 true 表示这块瓦片现在可画。
        /// <para>每帧调用方应限制调用次数：单块 SetPixels + UploadData 约 1–2 ms。</para>
        /// </summary>
        public bool Upload(long keyId, ReadOnlySpan<byte> rgba8)
        {
            if (_disposed) return false;
            if (rgba8.Length < PayloadBytes)
                throw new ArgumentException($"瓦片载荷要 {PayloadBytes} 字节，实际 {rgba8.Length}", nameof(rgba8));

            if (!_byKey.TryGetValue(keyId, out var slot))
            {
                slot = AcquireSlot();
                _byKey[keyId] = slot;
                slot.KeyId = keyId;
                slot.Occupied = true;
            }

            for (int i = 0; i < _pixels.Length; i++)
            {
                int o = i * 4;
                _pixels[i] = new Color32(rgba8[o], rgba8[o + 1], rgba8[o + 2], rgba8[o + 3]);
            }

            // 与 PlanetMapAtlasTexture 同一个坑：TextureData 的 native 对象会被引擎 GC 回收，
            // 复用同一个容器会导致后续 SetPixels 空引用。每次上传现建、用完即销毁。
            var data = new TextureData();
            bool ok;
            try
            {
                if (data.Init(Format, _tilePixels, _tilePixels, 1, 1, 1))
                {
                    Debug.LogError("[PlanetMapTiles] TextureData.Init 失败");
                    return false;
                }
                if (data.SetPixels(_pixels, 0, 0))
                {
                    Debug.LogError("[PlanetMapTiles] SetPixels 失败");
                    return false;
                }

                ok = !slot.Texture.UploadData(data, true);
            }
            finally
            {
                // UploadData(copyData: true) 返回前已拷贝，销毁安全。
                try { FlaxEngine.Object.Destroy(data); }
                catch (Exception) { }
            }

            if (!ok)
            {
                Debug.LogError("[PlanetMapTiles] UploadData 失败");
                return false;
            }

            slot.LastAccess = ++_clock;
            return true;
        }

        /// <summary>丢掉一块的驻留（层级换了、或视图移远了）。</summary>
        public void Evict(long keyId)
        {
            if (!_byKey.Remove(keyId, out var slot)) return;
            slot.Occupied = false;
            slot.KeyId = 0;
            slot.LastAccess = 0;
        }

        /// <summary>清空驻留但保留纹理对象（切换视图时用，比 Dispose 再建便宜）。</summary>
        public void Clear()
        {
            foreach (var slot in _slots)
            {
                slot.Occupied = false;
                slot.KeyId = 0;
                slot.LastAccess = 0;
            }
            _byKey.Clear();
        }

        private Slot AcquireSlot()
        {
            if (_slots.Count < _capacity) return CreateSlot();

            Slot oldest = null;
            foreach (var slot in _slots)
            {
                if (!slot.Occupied) return slot;
                if (oldest == null || slot.LastAccess < oldest.LastAccess) oldest = slot;
            }

            _byKey.Remove(oldest.KeyId);
            return oldest;
        }

        private Slot CreateSlot()
        {
            var desc = GPUTextureDescription.New2D(_tilePixels, _tilePixels, Format,
                                                   GPUTextureFlags.ShaderResource, 1);
            var texture = new GPUTexture();
            if (texture.Init(ref desc))
                throw new InvalidOperationException("TileTexture: GPUTexture.Init 失败（true = 失败）");

            var slot = new Slot { Texture = texture };
            _slots.Add(slot);
            return slot;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            foreach (var slot in _slots)
            {
                var texture = slot.Texture;
                if (texture == null) continue;
                texture.ReleaseGPU();
                FlaxEngine.Object.Destroy(texture);
                slot.Texture = null;
            }
            _slots.Clear();
            _byKey.Clear();
        }
    }
}
