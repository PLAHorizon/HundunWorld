using System;
using System.Runtime.CompilerServices;

namespace Horizon.Game.Sim;

/// <summary>
/// 确定性移动数学层（P1-b，自 Horizon.Game.Core.Sim 抽取）。<br/>
/// 客户端 <c>LocalSimulationSystem</c>（预测）、服务端 <c>ZoneShardGrain</c>（权威回放）
/// 与未来的 UE5 DS 都必须调用本类，以保证在同样 (pos, input, dt) 下得到**按位一致**的位移结果。
/// </summary>
/// <remarks>
/// 实现约束：
/// <list type="bullet">
///   <item>纯静态方法，不依赖全局状态；所有入参 + 出参用 <c>float</c>。</item>
///   <item>不得调用 <c>System.Numerics.Vector</c> 等 SIMD 路径（不同 CPU 结果可能微差）。</item>
///   <item>运算顺序、类型转换严格固定，便于跨语言/跨运行时复现。</item>
/// </list>
/// 任何修改都必须更新 <see cref="FormulaVersion"/>，以便两端协商。
/// </remarks>
public static class MovementFormula
{
    /// <summary>
    /// 移动公式版本号；客户端/服务器不一致则视为协议不兼容，须升级包体。
    /// <para>v3（1.3.4）：权威路径跨 tick 跳跃状态持久化——<c>MovementValidator.Validate</c>
    /// 接受 <c>startJumpCount</c>，<c>SimWorld</c> 传入/回写 <c>SimWorldEntity.JumpCount</c>；
    /// 轻功连按跨批延续段数（不再每批从 0 起跳只给首段冲量）。位置/速度数学本身未变，
    /// 但回放语义演进（跳跃段数决定冲量）不同，故 bump 强制两端同步升级。</para>
    /// <para>v4（2026-12-06）：垂直物理与反作弊阈值统一改为**厘米**口径——位置空间一直是 cm，
    /// 而 <see cref="Gravity"/> 曾按 m/s² 写 9.81，导致跳跃顶点只有 1.54 cm、下落慢 100 倍。
    /// 现在 <c>Gravity=981</c>、<c>TerminalVelocity=5000</c>、<c>DefaultMaxSpeed=500</c>、
    /// 段冲量 550/450/350（跳跃顶点 ≈154 cm）。位置/速度数学的<b>形式</b>没变，但同一输入
    /// 的结果变了，旧客户端回放必然分叉，故 bump 并在握手中硬拒 v3。</para>
    /// </summary>
    public const int FormulaVersion = 4;

    /// <summary>世界重力加速度（厘米/秒²），沿 -Z 方向。与引擎默认 -981 cm/s² 同口径。</summary>
    public const float Gravity = 981f;

    /// <summary>垂直速度终端值（厘米/秒，达到后不再加速）。</summary>
    public const float TerminalVelocity = 5000f;

    /// <summary>玩家移动的默认最大水平速度（厘米/秒）；可被外部 override。</summary>
    public const float DefaultMaxSpeed = 500f;

    /// <summary>
    /// 水平移动一步：在 XY 平面按 (moveX, moveY) 输入量以 <paramref name="maxSpeed"/> 前进 <paramref name="dt"/> 秒。
    /// </summary>
    /// <param name="x">当前 X。</param>
    /// <param name="y">当前 Y。</param>
    /// <param name="moveX">输入 X 分量，[-1, 1]，超出将被夹紧。</param>
    /// <param name="moveY">输入 Y 分量，[-1, 1]，超出将被夹紧。</param>
    /// <param name="dt">时间步长（秒），要求严格正数。</param>
    /// <param name="maxSpeed">最大速度；非正值时使用 <see cref="DefaultMaxSpeed"/>。</param>
    /// <returns>新的 (X, Y)。</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static (float X, float Y) StepHorizontal(float x, float y, float moveX, float moveY, float dt, float maxSpeed)
    {
        if (dt <= 0f) return (x, y);
        if (maxSpeed <= 0f) maxSpeed = DefaultMaxSpeed;

        // 1) 夹紧输入
        moveX = Clamp(moveX, -1f, 1f);
        moveY = Clamp(moveY, -1f, 1f);

        // 2) 归一化输入向量（长度 > 1 时），避免斜向走得比正向快
        var lenSq = moveX * moveX + moveY * moveY;
        if (lenSq > 1f)
        {
            var inv = 1f / MathF.Sqrt(lenSq);
            moveX *= inv;
            moveY *= inv;
        }

        // 3) 线性步进；顺序严格固定
        var vx = moveX * maxSpeed;
        var vy = moveY * maxSpeed;
        return (x + vx * dt, y + vy * dt);
    }

    /// <summary>
    /// 垂直移动一步：在 Z 轴按 (vz, jump) 做跳跃/重力模拟。
    /// 返回新的 (Z, Vz)；外部应在地面检测后将 Vz 置 0。
    /// </summary>
    /// <param name="z">当前 Z。</param>
    /// <param name="vz">当前 Z 方向速度。</param>
    /// <param name="jumpImpulse">本帧跳跃冲量（0 表示不跳；推荐 550f cm/s，顶点 ≈1.54 m）。</param>
    /// <param name="dt">时间步长（秒）。</param>
    /// <returns>(新 Z, 新 Vz)。</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static (float Z, float Vz) StepVertical(float z, float vz, float jumpImpulse, float dt)
    {
        if (dt <= 0f) return (z, vz);

        // 1) 跳跃冲量叠加（仅在 jumpImpulse > 0 时生效；地面检测由调用方保证）
        vz += jumpImpulse;

        // 2) 重力积分
        vz -= Gravity * dt;

        // 3) 终端速度截断（双向都截，避免浮点积分飞出）
        if (vz < -TerminalVelocity) vz = -TerminalVelocity;
        else if (vz > TerminalVelocity) vz = TerminalVelocity;

        return (z + vz * dt, vz);
    }

    /// <summary>
    /// 组合一步：水平 + 垂直按 (input, dt) 推进。便于测试/简单场景。
    /// </summary>
    public static (float X, float Y, float Z, float Vz) Step(
        float x, float y, float z, float vz,
        float moveX, float moveY, float jumpImpulse,
        float dt, float maxSpeed)
    {
        var (nx, ny) = StepHorizontal(x, y, moveX, moveY, dt, maxSpeed);
        var (nz, nvz) = StepVertical(z, vz, jumpImpulse, dt);
        return (nx, ny, nz, nvz);
    }

    /// <summary>
    /// 计算 (a, b) 两点之间的 3D 欧氏距离。用于 <see cref="MovementValidator"/> 位置偏差阈值比较。
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Distance3D(float ax, float ay, float az, float bx, float by, float bz)
    {
        var dx = ax - bx;
        var dy = ay - by;
        var dz = az - bz;
        return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    /// <summary>
    /// <see cref="Math.Clamp(float, float, float)"/> 的内联等价物，避免 netstandard 场景下的封装开销。
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Clamp(float v, float lo, float hi)
    {
        if (v < lo) return lo;
        if (v > hi) return hi;
        return v;
    }
}