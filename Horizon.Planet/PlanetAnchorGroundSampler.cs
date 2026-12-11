using System;
using Horizon.Planet.Content;

namespace Horizon.Planet;

/// <summary>
/// 把服务端 <c>IPlanetGroundSource</c>（按全局 ECEF 点取海拔）包成 <see cref="IHeightSource"/>
/// （按单位方向取海拔），供 <see cref="PlanetTerrain"/> / <see cref="PlanetPatchSampler"/> 复用。
/// <para>取不到高程时返回 <see cref="double.NaN"/>：调用方必须把 NaN 当"此处地面未知、跳过约束"，
/// 而不是当 0 —— 这颗星球的洋底是负的，用 0 当地面会把所有山上的人判成穿模。</para>
/// <para><b>为什么要带一份 <see cref="HeightOverlay"/>。</b>基础 DEM 只是"没被编辑过的那张地面"；
/// GM 用笔刷抬/压过的地形只存在于区域文档的覆盖层里。服务端若只采样 DEM，编辑之后权威地面仍停在
/// 旧高度，回放会认为玩家悬空、重力逐 tick 把权威 Z 往下拉，Correction 再把客户端拽进新地形——
/// 表现就是"角色穿透 PCG 绘制过的地形"（2026-12-06 用户反馈）。覆盖层与客户端近景地形用的是
/// 同一份 <see cref="HeightOverlay"/>，所以这一段不会变成第二套近似。</para>
/// </summary>
public sealed class PlanetGroundSourceHeightAdapter : IHeightSource
{
    private readonly IPlanetGroundSource _source;

    /// <summary>区域编辑覆盖层；null = 这块区域没被编辑过（等价于空覆盖层）。</summary>
    private volatile HeightOverlay? _overlay;

    public PlanetGroundSourceHeightAdapter(IPlanetGroundSource source, HeightOverlay? overlay = null)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _overlay = overlay;
    }

    public int SourceVersion => 0;

    /// <summary>当前覆盖层（可整体替换：覆盖层内部是"不可变快照 + 原子换指针"，替换不需要停采样）。</summary>
    public HeightOverlay? Overlay
    {
        get => _overlay;
        set => _overlay = value;
    }

    public double SampleElevationCm(in PlanetVector3 unitDirection)
    {
        var global = unitDirection * PlanetConstants.PlanetRadiusCm;
        if (!_source.TryGetGroundElevationCm(global, out double elevationCm))
            return double.NaN;

        // 与客户端 HeightSampler 同一口径：基础高程 + 覆盖层增量。
        var overlay = _overlay;
        return overlay is null ? elevationCm : elevationCm + overlay.DeltaCm(unitDirection, elevationCm);
    }
}

/// <summary>
/// 服务端权威地面采样器：把 SimWorld 的 ECS 水平坐标 (x=左右, y=前后) 换成 Flax 世界水平 (X=x, Z=y)，
/// 减去客户端上报的"星球局部原点在 Flax 世界的锚点"，走与客户端近景地形<b>逐顶点同一条公式</b>
/// （<see cref="PlanetPatchSampler.SampleGroundLocalYCm"/>）取地面局部 Y，再加回锚点 Y 得到 Flax 世界 Y
/// （= ECS Z）。
/// <para>为什么必须共用这条公式：客户端近景 Terrain 的每个顶点就是
/// <c>(R+h)·dot(dir,Up) − R</c>（含曲率下垂）。服务端若另抄一份（比如直接用海拔 h 当局部 Y），
/// 两者会在区域边缘差一个曲率项，而那不报错，只表现为权威与客户端永远差几厘米到几米、Correction 不断。</para>
/// <para>锚点与区域由客户端在落位/换区时上报（见 PlanetLocalFrameReport 链路）：Flax 世界与星球局部帧
/// 只差一个平移（轴序一致：X=东、Y=上、Z=南），所以服务端只需要这个平移 + 区域号就能重建整条映射。</para>
/// </summary>
public sealed class PlanetAnchorGroundSampler
{
    private readonly RegionFrame _frame;
    private readonly PlanetVector3 _anchorFlaxCm;
    private readonly PlanetTerrain _terrain;

    public PlanetAnchorGroundSampler(RegionFrame frame, PlanetVector3 anchorFlaxCm, IHeightSource heights)
    {
        _frame = frame;
        if (heights is null) throw new ArgumentNullException(nameof(heights));
        _anchorFlaxCm = anchorFlaxCm;
        _terrain = new PlanetTerrain(PlanetConstants.PlanetRadiusCm, heights);
    }

    public RegionFrame Frame => _frame;

    /// <summary>星球局部原点 (0,0,0) 对应的 Flax 世界坐标（厘米）。</summary>
    public PlanetVector3 AnchorFlaxCm => _anchorFlaxCm;

    /// <summary>
    /// ECS 水平 (x, y) → 地面 ECS.Z（= Flax 世界 Y，厘米）。
    /// 取不到高程（该部署没挂基场 / 退化点）返回 false，调用方应跳过地面约束而不是吸附到 0。
    /// </summary>
    public bool TryGroundEcsZ(double ecsX, double ecsY, out double groundZ)
    {
        groundZ = 0;
        if (!double.IsFinite(ecsX) || !double.IsFinite(ecsY)) return false;
        double localX = ecsX - _anchorFlaxCm.X;
        double localZ = ecsY - _anchorFlaxCm.Z;
        double localY = PlanetPatchSampler.SampleGroundLocalYCm(_frame, _terrain, localX, localZ);
        if (!double.IsFinite(localY)) return false;
        groundZ = _anchorFlaxCm.Y + localY;
        return double.IsFinite(groundZ);
    }
}