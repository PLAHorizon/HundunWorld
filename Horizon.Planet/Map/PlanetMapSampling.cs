using System;

namespace Horizon.Planet.Map;

/// <summary>
/// 判据采样器：确定性的低差异序列，不许用 <see cref="Random"/>。
/// <para>判据要能"同一输入永远同一结论"，否则 CI 上偶发红、本地复现不出来，
/// 最后会被当成噪声忽略掉——而忽略掉的判据等于没有判据。</para>
/// </summary>
internal static class PlanetMapSampling
{
    /// <summary>Halton 低差异序列：比均匀随机覆盖得均匀，1024 个点就能把整张图铺满。</summary>
    internal static double Halton(int index, int radix)
    {
        double f = 1.0, r = 0.0;
        int i = index;
        while (i > 0)
        {
            f /= radix;
            r += f * (i % radix);
            i /= radix;
        }
        return r;
    }

    /// <summary>Fibonacci 球面采样：方向分布均匀，且同 n 永远同一组点（判据可复现）。</summary>
    internal static PlanetVector3 FibonacciSphere(int index, int count, ulong seed = 0)
    {
        const double goldenAngle = 2.39996322972865332;
        double z = 1.0 - (2.0 * index + 1.0) / count;

        // 同一个 n 下挪一个整体相位：换 seed 得到另一组点，但不破坏均匀性
        double phase = (double)(seed % 3600UL) * (Math.PI / 1800.0);
        double r = Math.Sqrt(Math.Max(0.0, 1.0 - z * z));
        double phi = index * goldenAngle + phase;

        return new PlanetVector3(r * Math.Cos(phi), r * Math.Sin(phi), z);
    }
}
