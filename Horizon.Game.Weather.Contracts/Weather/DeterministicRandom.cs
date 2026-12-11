using System.Buffers.Binary;

namespace Horizon.Game.Weather.Contracts.Weather;

/// <summary>跨进程稳定的 FNV-1a 与 splitmix64 派生随机数。</summary>
public static class DeterministicRandom
{
    public static int StableHash(long value)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
        return unchecked((int)StableHash(bytes));
    }

    public static uint StableHash(ReadOnlySpan<byte> bytes)
    {
        const uint prime = 16777619;
        uint hash = 2166136261;
        foreach (byte b in bytes)
        {
            hash ^= b;
            hash *= prime;
        }
        return hash;
    }

    public static ulong Mix64(ulong value)
    {
        value += 0x9E3779B97F4A7C15UL;
        value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
        value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
        return value ^ (value >> 31);
    }

    public static double Unit(ulong seed) => (Mix64(seed) >> 11) * (1.0 / (1UL << 53));

    public static int IntRange(ulong seed, int minInclusive, int maxExclusive)
    {
        if (maxExclusive <= minInclusive) return minInclusive;
        return minInclusive + (int)(Unit(seed) * (maxExclusive - minInclusive));
    }
}
