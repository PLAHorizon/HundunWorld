using System;

namespace Horizon.Game.Sim;

/// <summary>
/// 轴对齐静态障碍盒（ECS 世界坐标，Z-up，厘米）。
/// <para>
/// 当前角色移动是客户端预测 + 服务端权威回放（<c>LocalSimulationSystem</c> /
/// <c>ReconciliationSystem</c> / <c>MovementValidator</c>），三处必须使用同一份障碍数据与
/// 同一套碰撞求解，否则一端穿墙一端被挡，立刻触发 correction 风暴。
/// 因此测试障碍不再依赖客户端场景里的 Flax 物理体（服务端看不到 Flax 场景），
/// 而是登记在这份共享契约里；场景里的 <c>GaspTestField</c> 盒尺寸/位置必须与下表保持一致。
/// </para>
/// </summary>
public readonly struct StaticBoxObstacle
{
    public readonly string Name;
    public readonly float MinX;
    public readonly float MaxX;
    public readonly float MinY;
    public readonly float MaxY;
    public readonly float MinZ;
    public readonly float MaxZ;

    /// <summary>由 ECS 中心点与尺寸构造 AABB。</summary>
    public StaticBoxObstacle(string name, float centerX, float centerY, float centerZ,
        float sizeX, float sizeY, float sizeZ)
    {
        Name = name;
        var halfX = sizeX * 0.5f;
        var halfY = sizeY * 0.5f;
        var halfZ = sizeZ * 0.5f;
        MinX = centerX - halfX;
        MaxX = centerX + halfX;
        MinY = centerY - halfY;
        MaxY = centerY + halfY;
        MinZ = centerZ - halfZ;
        MaxZ = centerZ + halfZ;
    }
}

/// <summary>
/// 静态盒障碍的水平碰撞与顶面地面采样（客户端预测 / 客户端修正重放 / 服务端权威校验共用）。
/// <para>
/// 数据目前是 World.scene 中 <c>GaspTestField</c> 的 7 个测试物体的镜像
/// （Flax 坐标 (x, y_up, z) → ECS 坐标 (x, z, y_up)，单位厘米）。
/// 角色碰撞半径 30cm（与 CharacterRoot.prefab 的 BodyCollider 半径一致）。
/// </para>
/// </summary>
public static class StaticObstacleCollision
{
    /// <summary>角色水平碰撞半径（厘米），与 CharacterRoot.prefab 的胶囊半径 30 一致。</summary>
    public const float DefaultBodyRadius = 30f;

    /// <summary>
    /// 脚底高于障碍顶面多少厘米以内仍视为「可跨越」：
    /// 站/走在地面时（脚底 15cm 左右）60cm 矮墙顶面 73cm 仍 > 脚底+35cm → 阻挡；
    /// 跳跃/翻越到顶面附近后不再水平阻挡，可以落在顶面上。
    /// </summary>
    public const float DefaultStepHeight = 35f;

    /// <summary>
    /// World.scene <c>GaspTestField</c> 的 7 个轴对齐测试盒（ECS 坐标，厘米；已含 2cm 埋底）。
    /// 顺序固定，求解按此顺序遍历，保证客户端/服务端逐位一致。
    /// </summary>
    public static readonly StaticBoxObstacle[] GaspTestFieldBoxes =
    {
        // 翻越/攀爬排（Flax: 正面朝 -Z，前表面 Flax Z = -15828.4）
        // Flax 中心 (3844.4673, 43.1213, -15768.4)，尺寸 200×60×120
        new("GaspTest_Hurdle_60", 3844.4673f, -15768.4f, 43.1213f, 200f, 120f, 60f),
        // Flax 中心 (4264.4673, 63.1213, -15768.4)，尺寸 200×100×120
        new("GaspTest_Vault_100", 4264.4673f, -15768.4f, 63.1213f, 200f, 120f, 100f),
        // Flax 中心 (4684.4673, 73.1213, -15768.4)，尺寸 200×120×120
        new("GaspTest_Mantle_120", 4684.4673f, -15768.4f, 73.1213f, 200f, 120f, 120f),
        // Flax 中心 (5104.4673, 123.1213, -15758.4)，尺寸 280×220×140
        new("GaspTest_Climb_220", 5104.4673f, -15758.4f, 123.1213f, 280f, 140f, 220f),
        // 避障
        // Flax 中心 (5404.4673, 113.1213, -16288.4)，尺寸 90×200×90
        new("GaspTest_Avoid_Pillar_90", 5404.4673f, -16288.4f, 113.1213f, 90f, 90f, 200f),
        // Flax 中心 (3964.4673, 103.1213, -16288.4)，尺寸 240×180×240
        new("GaspTest_Avoid_Block_240", 3964.4673f, -16288.4f, 103.1213f, 240f, 240f, 180f),
        // Flax 中心 (4684.4673, 103.1213, -17088.4)，尺寸 500×180×40
        new("GaspTest_Avoid_Wall_500", 4684.4673f, -17088.4f, 103.1213f, 500f, 40f, 180f),
    };

    /// <summary>按默认测试场障碍求解水平移动（ECS 坐标，厘米）。</summary>
    public static void ResolveHorizontalWorld(float fromX, float fromY, float feetZ,
        ref float toX, ref float toY,
        float radius = DefaultBodyRadius, float stepHeight = DefaultStepHeight)
        => ResolveHorizontal(GaspTestFieldBoxes, fromX, fromY, feetZ, ref toX, ref toY, radius, stepHeight);

    /// <summary>
    /// 将期望终点 (toX, toY) 修正为不与障碍穿插的终点，沿障碍侧面滑动。
    /// <para>
    /// 轴分离求解：先解 X 轴（Y 取起点），再解 Y 轴（X 取已解出的结果）。
    /// 障碍按 <paramref name="radius"/> 向外膨胀为 Minkowski 盒，先到先挡；
    /// 贴着侧面时另一轴可继续滑动，不会卡死。
    /// 脚底高度 <paramref name="feetZ"/> 高于顶面-<paramref name="stepHeight"/> 的盒不参与水平阻挡
    /// （已在顶面上或跳跃越过时允许进入）。
    /// </para>
    /// </summary>
    public static void ResolveHorizontal(ReadOnlySpan<StaticBoxObstacle> boxes,
        float fromX, float fromY, float feetZ,
        ref float toX, ref float toY,
        float radius = DefaultBodyRadius, float stepHeight = DefaultStepHeight)
    {
        if (radius < 0f) radius = 0f;

        // ── X 轴：Y 用起点 ──
        var rx = toX;
        for (var i = 0; i < boxes.Length; i++)
        {
            ref readonly var box = ref boxes[i];
            if (box.MaxZ <= feetZ + stepHeight)
                continue;
            var minX = box.MinX - radius;
            var maxX = box.MaxX + radius;
            var minY = box.MinY - radius;
            var maxY = box.MaxY + radius;
            if (fromY <= minY || fromY >= maxY)
                continue;

            if (fromX <= minX)
            {
                if (rx > minX) rx = minX;
            }
            else if (fromX >= maxX)
            {
                if (rx < maxX) rx = maxX;
            }
            else
            {
                // 起点已在膨胀盒的 X 区间内（例如被挤入/传送）：沿最近出口推出。
                var exitX = (fromX - minX) <= (maxX - fromX) ? minX : maxX;
                if ((exitX == minX && rx > exitX) || (exitX == maxX && rx < exitX) || (rx > minX && rx < maxX))
                    rx = exitX;
            }
        }

        // ── Y 轴：X 用已修正的 rx ──
        var ry = toY;
        for (var i = 0; i < boxes.Length; i++)
        {
            ref readonly var box = ref boxes[i];
            if (box.MaxZ <= feetZ + stepHeight)
                continue;
            var minX = box.MinX - radius;
            var maxX = box.MaxX + radius;
            if (rx <= minX || rx >= maxX)
                continue;
            var minY = box.MinY - radius;
            var maxY = box.MaxY + radius;

            if (fromY <= minY)
            {
                if (ry > minY) ry = minY;
            }
            else if (fromY >= maxY)
            {
                if (ry < maxY) ry = maxY;
            }
            else
            {
                var exitY = (fromY - minY) <= (maxY - fromY) ? minY : maxY;
                if ((exitY == minY && ry > exitY) || (exitY == maxY && ry < exitY) || (ry > minY && ry < maxY))
                    ry = exitY;
            }
        }

        toX = rx;
        toY = ry;
    }

    /// <summary>把障碍顶面并入地面高度：位于障碍投影内时取 max(原地面, 顶面)。</summary>
    public static float ComposeGroundWorld(float x, float y, float baseGroundZ)
        => ComposeGround(GaspTestFieldBoxes, x, y, baseGroundZ);

    public static float ComposeGround(ReadOnlySpan<StaticBoxObstacle> boxes,
        float x, float y, float baseGroundZ)
    {
        var result = baseGroundZ;
        for (var i = 0; i < boxes.Length; i++)
        {
            ref readonly var box = ref boxes[i];
            if (x < box.MinX || x > box.MaxX || y < box.MinY || y > box.MaxY)
                continue;
            if (float.IsNaN(result) || box.MaxZ > result)
                result = box.MaxZ;
        }
        return result;
    }
}
