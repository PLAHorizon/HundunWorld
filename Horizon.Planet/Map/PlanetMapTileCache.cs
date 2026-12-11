using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

namespace Horizon.Planet.Map;

/// <summary>瓦片缓存读不回来的原因。<see cref="MissingFile"/> 是正常未命中，其余意味着"盘上有东西但不能信"。</summary>
public enum MapTileCacheReject
{
    None = 0,
    MissingFile,
    BadLength,
    BadMagic,
    BadFormatVersion,
    BadIdentity,
    BadRegion,
    BadPayload,
    BadCrc,
}

/// <summary>
/// P4 瓦片的磁盘缓存：一块瓦片一个文件，头 64 字节自证身份，载荷是 RGBA8。
///
/// <para><b>为什么不复用 <see cref="PlanetPatchCache"/>：</b>那个类把载荷长度写死成
/// 近景高度图的 509² float（<c>EntryBytes</c> 是常量），而瓦片是 256² 的字节——两者除了
/// "头 + 载荷 + crc"这个骨架以外没有共同点。硬塞进去只会得到一个两边都不像的类。</para>
///
/// <para><b>为什么身份要写进文件名和文件头两遍：</b>文件名说"这是哪一版的哪块瓦片"，
/// 文件头必须自己再证明一遍。只有文件名时，改过的一版图被改名顶替就会命中；
/// 只有文件头时，扫描目录算占用还得把每个文件都读一遍。两边不一致就当坏文件删掉重算——
/// 这与 <c>PlanetPatchCache</c> 的口径一致，也是"改了地形地图不变"那类 bug 的既有解药。</para>
///
/// <para><b>目录里带 identity.facePixels 吗：</b>不带。<see cref="MapAtlasIdentity.StableHash"/>
/// 已经把 FacePixels 折进去了，而瓦片边长单独一层（同一个 identity 下可以有不同边长的瓦片）。
/// </para>
/// </summary>
public sealed class PlanetMapTileCache
{
    /// <summary>文件格式版本。头布局变一次就 +1（老文件全部失效，不会误读）。</summary>
    public const int FileFormatVersion = 1;

    public const int HeaderSize = 64;

    private const int MagicOffset = 0;
    private const int FormatVersionOffset = 4;
    private const int IdentityOffset = 8;
    private const int RegionOffset = 16;
    private const int TilePixelsOffset = 24;
    private const int PayloadOffset = 28;
    private const int CrcOffset = 32;
    private const int ReservedOffset = 36;
    private const int ReservedBytes = HeaderSize - ReservedOffset;

    private static readonly byte[] Magic = { (byte)'H', (byte)'M', (byte)'T', (byte)'1' };

    /// <summary>默认磁盘预算 256 MB：按每块 256 KB 算约 1000 块，够覆盖几次远行的视觉历史。</summary>
    public const long DefaultBudgetBytes = 256L * 1024 * 1024;

    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private readonly Func<long> _clock;
    private readonly long[] _rejectCounts = new long[(int)MapTileCacheReject.BadCrc + 1];

    private long _bytesUsed;
    private long _hits, _misses, _writes, _evictions, _deleteFailures;
    private int _tmpCounter;

    public MapAtlasIdentity Identity { get; }
    public int TilePixels { get; }
    public int PayloadBytes { get; }

    /// <summary>版本化根目录：{root}/tiles-v{format}/{identityHash:x16}/{pixels}。</summary>
    public string RootDirectory { get; }

    public long Hits => Interlocked.Read(ref _hits);
    public long Misses => Interlocked.Read(ref _misses);
    public long Writes => Interlocked.Read(ref _writes);
    public long Evictions => Interlocked.Read(ref _evictions);
    public long DeleteFailures => Interlocked.Read(ref _deleteFailures);
    public long BytesUsed { get { lock (_gate) return _bytesUsed; } }
    public int EntryCount { get { lock (_gate) return _entries.Count; } }

    public PlanetMapTileCache(string rootDirectory, in MapAtlasIdentity identity,
                              int tilePixels = PlanetMapTileBuilder.DefaultTilePixels,
                              Func<long>? accessClock = null)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory))
            throw new ArgumentException("缓存根目录不能为空", nameof(rootDirectory));
        if (tilePixels < PlanetMapTileBuilder.MinTilePixels || tilePixels > PlanetMapTileBuilder.MaxTilePixels)
            throw new ArgumentOutOfRangeException(nameof(tilePixels), tilePixels, "瓦片边长越界");
        if (!BitConverter.IsLittleEndian)
            throw new PlatformNotSupportedException("缓存文件按小端写入，大端平台需要显式换序后才能启用");

        Identity = identity;
        TilePixels = tilePixels;
        PayloadBytes = tilePixels * tilePixels * 4;
        _clock = accessClock ?? (static () => DateTime.UtcNow.Ticks);

        RootDirectory = Path.Combine(rootDirectory,
                                     "tiles-v" + FileFormatVersion.ToString(CultureInfo.InvariantCulture),
                                     identity.StableHash.ToString("x16", CultureInfo.InvariantCulture),
                                     tilePixels.ToString(CultureInfo.InvariantCulture));

        ScanExisting();
    }

    public long RejectCount(MapTileCacheReject reason) => Interlocked.Read(ref _rejectCounts[(int)reason]);

    /// <summary>除"文件本来就不在"之外的拒绝总数：缓存真正坏掉的数量。</summary>
    public long CorruptRejects
    {
        get
        {
            long sum = 0;
            for (int i = 0; i < _rejectCounts.Length; i++)
            {
                if (i == (int)MapTileCacheReject.None || i == (int)MapTileCacheReject.MissingFile) continue;
                sum += Interlocked.Read(ref _rejectCounts[i]);
            }
            return sum;
        }
    }

    /// <summary>某块瓦片的缓存路径。face/level/x/y 打包成 <see cref="RegionKey.ToId"/>，一个 16 进制名。</summary>
    public string PathFor(RegionKey key) =>
        Path.Combine(RootDirectory, "t" + key.ToId().ToString("x16", CultureInfo.InvariantCulture) + ".hmt");

    /// <summary>header 的唯一写法（写盘与测试改坏单个字段都用它，所以布局只有一份）。</summary>
    public static void BuildHeader(Span<byte> header, in MapAtlasIdentity identity, RegionKey key,
                                   int tilePixels, int payloadBytes, uint crc)
    {
        if (header.Length != HeaderSize)
            throw new ArgumentException($"header 必须恰好 {HeaderSize} 字节", nameof(header));

        header.Clear();
        Magic.CopyTo(header.Slice(MagicOffset, Magic.Length));
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(FormatVersionOffset, 4), FileFormatVersion);
        BinaryPrimitives.WriteUInt64LittleEndian(header.Slice(IdentityOffset, 8), identity.StableHash);
        BinaryPrimitives.WriteInt64LittleEndian(header.Slice(RegionOffset, 8), key.ToId());
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(TilePixelsOffset, 4), tilePixels);
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(PayloadOffset, 4), payloadBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(CrcOffset, 4), crc);
    }

    /// <summary>
    /// header 校验：身份字段逐条比对期望值。任何一条不符都不能用——错的瓦片比没有瓦片更糟，
    /// 它会在地图上留下一块"颜色对但位置错"的补丁，而且永远不知道该怀疑谁。
    /// </summary>
    public static bool TryMatchHeader(ReadOnlySpan<byte> header, in MapAtlasIdentity identity, RegionKey key,
                                      int tilePixels, int payloadBytes, out MapTileCacheReject reason)
    {
        if (header.Length != HeaderSize)
        {
            reason = MapTileCacheReject.BadLength;
            return false;
        }
        for (int i = 0; i < Magic.Length; i++)
        {
            if (header[MagicOffset + i] != Magic[i])
            {
                reason = MapTileCacheReject.BadMagic;
                return false;
            }
        }
        for (int i = 0; i < ReservedBytes; i++)
        {
            if (header[ReservedOffset + i] != 0)
            {
                reason = MapTileCacheReject.BadMagic;
                return false;
            }
        }
        if (BinaryPrimitives.ReadInt32LittleEndian(header.Slice(FormatVersionOffset, 4)) != FileFormatVersion)
        {
            reason = MapTileCacheReject.BadFormatVersion;
            return false;
        }
        if (BinaryPrimitives.ReadUInt64LittleEndian(header.Slice(IdentityOffset, 8)) != identity.StableHash)
        {
            reason = MapTileCacheReject.BadIdentity;
            return false;
        }
        if (BinaryPrimitives.ReadInt64LittleEndian(header.Slice(RegionOffset, 8)) != key.ToId())
        {
            reason = MapTileCacheReject.BadRegion;
            return false;
        }
        int pixels = BinaryPrimitives.ReadInt32LittleEndian(header.Slice(TilePixelsOffset, 4));
        int payload = BinaryPrimitives.ReadInt32LittleEndian(header.Slice(PayloadOffset, 4));
        if (pixels != tilePixels || payload != payloadBytes)
        {
            reason = MapTileCacheReject.BadPayload;
            return false;
        }

        reason = MapTileCacheReject.None;
        return true;
    }

    /// <summary>写一块瓦片。原子：先写 .tmp、flush，再 Move 覆盖。</summary>
    public void Write(RegionKey key, ReadOnlySpan<byte> rgba)
    {
        if (rgba.Length != PayloadBytes)
            throw new ArgumentException($"瓦片载荷必须是 {PayloadBytes} 字节，实际 {rgba.Length}", nameof(rgba));

        string path = PathFor(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var file = new byte[HeaderSize + PayloadBytes];
        BuildHeader(file.AsSpan(0, HeaderSize), Identity, key, TilePixels, PayloadBytes, Crc32.Compute(rgba));
        rgba.CopyTo(file.AsSpan(HeaderSize));

        string tmp = path + "." + Interlocked.Increment(ref _tmpCounter).ToString(CultureInfo.InvariantCulture) + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
        {
            fs.Write(file);
            fs.Flush(true);
        }

        MoveIntoPlace(tmp, path);
        lock (_gate)
        {
            Interlocked.Increment(ref _writes);
            Track(path, file.Length, _clock());
        }
    }

    /// <summary>读一块瓦片。每次拒绝都会删掉这个文件并记账，下一次就是干净的未命中。</summary>
    public bool TryRead(RegionKey key, Span<byte> rgba, out MapTileCacheReject reason)
    {
        if (rgba.Length < PayloadBytes)
            throw new ArgumentException($"目标缓冲要 {PayloadBytes} 字节，实际 {rgba.Length}", nameof(rgba));

        string path = PathFor(key);
        if (!File.Exists(path))
        {
            Forget(path);
            reason = MapTileCacheReject.MissingFile;
            Interlocked.Increment(ref _misses);
            Interlocked.Increment(ref _rejectCounts[(int)reason]);
            return false;
        }

        byte[] all;
        try
        {
            all = File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is FileNotFoundException || e is DirectoryNotFoundException)
        {
            Forget(path);
            reason = MapTileCacheReject.MissingFile;
            Interlocked.Increment(ref _misses);
            Interlocked.Increment(ref _rejectCounts[(int)reason]);
            return false;
        }
        catch (IOException) { return BenignUnreadable(out reason); }
        catch (UnauthorizedAccessException) { return BenignUnreadable(out reason); }

        if (all.Length != HeaderSize + PayloadBytes)
        {
            reason = MapTileCacheReject.BadLength;
            Interlocked.Increment(ref _rejectCounts[(int)reason]);
            Discard(path);
            return false;
        }

        if (!TryMatchHeader(all.AsSpan(0, HeaderSize), Identity, key, TilePixels, PayloadBytes, out reason))
        {
            Interlocked.Increment(ref _rejectCounts[(int)reason]);
            Discard(path);
            return false;
        }

        uint storedCrc = BinaryPrimitives.ReadUInt32LittleEndian(all.AsSpan(CrcOffset, 4));
        var payload = all.AsSpan(HeaderSize);
        if (Crc32.Compute(payload) != storedCrc)
        {
            reason = MapTileCacheReject.BadCrc;
            Interlocked.Increment(ref _rejectCounts[(int)reason]);
            Discard(path);
            return false;
        }

        payload.CopyTo(rgba);
        Interlocked.Increment(ref _hits);
        Track(path, all.Length, _clock());
        reason = MapTileCacheReject.None;
        return true;
    }

    /// <summary>按"最后访问"淘汰到预算内，返回真正删掉的块数。</summary>
    public int TrimToBudget(long maxBytes)
    {
        if (maxBytes < 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));

        int deleted = 0;
        while (true)
        {
            lock (_gate)
            {
                if (_bytesUsed <= maxBytes) return deleted;
                Entry? oldest = OldestEntry();
                if (oldest is null) return deleted;

                try
                {
                    File.Delete(oldest.Path);
                    deleted++;
                    Interlocked.Increment(ref _evictions);
                }
                catch (IOException) { Interlocked.Increment(ref _deleteFailures); }
                catch (UnauthorizedAccessException) { Interlocked.Increment(ref _deleteFailures); }

                ForgetLocked(oldest.Path);
            }
        }
    }

    /// <summary>给日志用的一行统计（键名 ASCII，避免中文标签吞掉后面的数字）。</summary>
    public string DescribeStats()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("tile_cache hits=").Append(Hits)
          .Append(" misses=").Append(Misses)
          .Append(" writes=").Append(Writes)
          .Append(" evictions=").Append(Evictions)
          .Append(" delete_failures=").Append(DeleteFailures)
          .Append(" entries=").Append(EntryCount)
          .Append(" bytes=").Append(BytesUsed);
        for (int i = 0; i < _rejectCounts.Length; i++)
        {
            if (i == (int)MapTileCacheReject.None || i == (int)MapTileCacheReject.MissingFile) continue;
            sb.Append(" reject_").Append(((MapTileCacheReject)i).ToString().ToLowerInvariant())
              .Append('=').Append(Interlocked.Read(ref _rejectCounts[i]));
        }
        return sb.ToString();
    }

    private bool BenignUnreadable(out MapTileCacheReject reason)
    {
        // 读不到但没有证据说明文件坏了（共享冲突/占用）：按未命中处理，不出账、不删文件
        reason = MapTileCacheReject.MissingFile;
        Interlocked.Increment(ref _misses);
        Interlocked.Increment(ref _rejectCounts[(int)reason]);
        return false;
    }

    private void Discard(string path)
    {
        lock (_gate)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            ForgetLocked(path);
        }
    }

    private void MoveIntoPlace(string tmp, string path)
    {
        Exception? last = null;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                File.Move(tmp, path, true);
                return;
            }
            catch (IOException e) { last = e; }
            catch (UnauthorizedAccessException e) { last = e; }
            if (attempt < 2) Thread.Sleep(1);
        }

        try { if (File.Exists(tmp)) File.Delete(tmp); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        throw new IOException($"瓦片缓存落盘失败（目标 {path} 被占用）", last);
    }

    private void ScanExisting()
    {
        if (!Directory.Exists(RootDirectory)) return;
        foreach (string path in Directory.EnumerateFiles(RootDirectory, "*.hmt", SearchOption.TopDirectoryOnly))
        {
            try
            {
                var info = new FileInfo(path);
                Track(path, info.Length, info.LastWriteTimeUtc.Ticks);
            }
            catch (IOException) { }
        }
    }

    private void Track(string path, long bytes, long lastAccess)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(path, out var existing)) _bytesUsed -= existing.Bytes;
            _entries[path] = new Entry(path, bytes, lastAccess);
            _bytesUsed += bytes;
        }
    }

    private void Forget(string path)
    {
        lock (_gate) ForgetLocked(path);
    }

    private void ForgetLocked(string path)
    {
        if (_entries.TryGetValue(path, out var entry))
        {
            _bytesUsed -= entry.Bytes;
            _entries.Remove(path);
        }
    }

    private Entry? OldestEntry()
    {
        // 调用方已持锁：同刻并列用路径序打破，不依赖时钟分辨率
        Entry? oldest = null;
        foreach (var entry in _entries.Values)
        {
            if (oldest is null || entry.LastAccess < oldest.LastAccess ||
                (entry.LastAccess == oldest.LastAccess &&
                 string.CompareOrdinal(entry.Path, oldest.Path) < 0))
                oldest = entry;
        }
        return oldest;
    }

    private sealed class Entry
    {
        public Entry(string path, long bytes, long lastAccess)
        {
            Path = path;
            Bytes = bytes;
            LastAccess = lastAccess;
        }

        public string Path { get; }
        public long Bytes { get; }
        public long LastAccess { get; }
    }
}
