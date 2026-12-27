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

    /// <summary>窄缝侧身：两侧实体障碍净宽小于该值（厘米）时自动侧身通过（碰撞半径收窄）。</summary>
    public const float SidewaysSqueezeGap = 80f;
    /// <summary>侧身碰撞半径下限（厘米，直径 28cm）。</summary>
    public const float MinSidewaysBodyRadius = 14f;
    /// <summary>侧身碰撞半径上限（厘米，肩宽约 40cm）。</summary>
    public const float MaxSidewaysBodyRadius = 20f;

    /// <summary>
    /// 计算窄缝侧身后的水平碰撞半径：角色在 X 或 Y 轴被两侧实体障碍夹在净宽 &lt; 80cm 的缝隙/走廊里时，
    /// 自动侧身（肩对走廊）通过，半径按净宽收窄为 (gap-30)/2 并钳在 [14,20]（70cm 缝 → 20cm，每侧余量 15cm）；
    /// 单侧墙/开阔地保持原半径。纯函数、只依赖静态障碍几何，客户端预测/修正重放/服务端校验同口径。
    /// </summary>
    public static float ResolveSidewaysBodyRadius(ReadOnlySpan<StaticBoxObstacle> boxes,
        float x, float y, float feetZ, float radius)
    {
        if (radius <= 0f)
            return radius;
        float best = radius;
        float left = float.MinValue, right = float.MaxValue;
        float down = float.MinValue, up = float.MaxValue;
        for (var i = 0; i < boxes.Length; i++)
        {
            ref readonly var box = ref boxes[i];
            if (box.MaxZ <= feetZ + 30f || box.MinZ >= feetZ + 150f)
                continue;
            if (y >= box.MinY && y <= box.MaxY)
            {
                if (box.MaxX <= x && box.MaxX > left) left = box.MaxX;
                if (box.MinX >= x && box.MinX < right) right = box.MinX;
            }
            if (x >= box.MinX && x <= box.MaxX)
            {
                if (box.MaxY <= y && box.MaxY > down) down = box.MaxY;
                if (box.MinY >= y && box.MinY < up) up = box.MinY;
            }
        }
        if (left > float.MinValue * 0.5f && right < float.MaxValue * 0.5f)
        {
            float gap = right - left;
            if (gap > 32f && gap < SidewaysSqueezeGap)
                best = Math.Min(best, SidewaysRadiusForGap(gap));
        }
        if (down > float.MinValue * 0.5f && up < float.MaxValue * 0.5f)
        {
            float gap = up - down;
            if (gap > 32f && gap < SidewaysSqueezeGap)
                best = Math.Min(best, SidewaysRadiusForGap(gap));
        }
        return best;
    }

    private static float SidewaysRadiusForGap(float gap)
    {
        float r = (gap - 30f) * 0.5f;
        if (r < MinSidewaysBodyRadius) r = MinSidewaysBodyRadius;
        if (r > MaxSidewaysBodyRadius) r = MaxSidewaysBodyRadius;
        return r;
    }

    /// <summary>
    /// World.scene <c>GaspTestField</c> 的轴对齐障碍盒（原有 7 个 + 扩展训练场 135 个，
    /// ECS 坐标，厘米；已含 2cm 埋底）。顺序固定，求解按此顺序遍历，保证客户端/服务端逐位一致。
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

        // ── 论文场景训练场 GaspEnvB_*（Ponton et al., Environment-aware Motion Matching，v3 连续 L 形 course）──
        // 出生点 → +Z 穿 Mantle/Climb 180cm 间隙 → A Fig.12 沙漏走廊（x=4874，z -15610..-14760，宽 260→70→260）
        // → B Fig.13 之字锥桶+单侧半闭门 90cm（z -14690..-14040）→ 右转东行至 x=5900
        // → C Fig.10 7×8 高密度小锥阵（中心 5900,-14750，最小净缝 77.5cm）→ 向南
        // → D Fig.18 单道跳跃矮栏（5900,-15820，400×25×55）
        // → E Fig.19 三块悬空递降天花板 GaspEnvB_Ceiling_140/_95/_55（净空 140/95/55cm，无立柱，
        //   sensor-only 只挂 Flax 场景供 GaspEnvironmentSensor 高度探测，不进 ECS 水平阻挡表）。
        // narrowing_corridor | Flax (4729.0, 113.12, -15597.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L01", 4729.0f, -15597.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (5019.0, 113.12, -15597.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R01", 5019.0f, -15597.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4729.0, 113.12, -15572.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L02", 4729.0f, -15572.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (5019.0, 113.12, -15572.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R02", 5019.0f, -15572.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4729.0, 113.12, -15547.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L03", 4729.0f, -15547.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (5019.0, 113.12, -15547.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R03", 5019.0f, -15547.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4729.0, 113.12, -15522.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L04", 4729.0f, -15522.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (5019.0, 113.12, -15522.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R04", 5019.0f, -15522.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4729.0, 113.12, -15497.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L05", 4729.0f, -15497.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (5019.0, 113.12, -15497.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R05", 5019.0f, -15497.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4735.65, 113.12, -15472.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L06", 4735.65f, -15472.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (5012.35, 113.12, -15472.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R06", 5012.35f, -15472.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4745.15, 113.12, -15447.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L07", 4745.15f, -15447.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (5002.85, 113.12, -15447.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R07", 5002.85f, -15447.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4754.65, 113.12, -15422.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L08", 4754.65f, -15422.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4993.35, 113.12, -15422.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R08", 4993.35f, -15422.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4764.15, 113.12, -15397.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L09", 4764.15f, -15397.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4983.85, 113.12, -15397.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R09", 4983.85f, -15397.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4773.65, 113.12, -15372.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L10", 4773.65f, -15372.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4974.35, 113.12, -15372.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R10", 4974.35f, -15372.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4783.15, 113.12, -15347.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L11", 4783.15f, -15347.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4964.85, 113.12, -15347.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R11", 4964.85f, -15347.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4792.65, 113.12, -15322.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L12", 4792.65f, -15322.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4955.35, 113.12, -15322.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R12", 4955.35f, -15322.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4802.15, 113.12, -15297.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L13", 4802.15f, -15297.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4945.85, 113.12, -15297.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R13", 4945.85f, -15297.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4811.65, 113.12, -15272.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L14", 4811.65f, -15272.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4936.35, 113.12, -15272.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R14", 4936.35f, -15272.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4821.15, 113.12, -15247.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L15", 4821.15f, -15247.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4926.85, 113.12, -15247.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R15", 4926.85f, -15247.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4824.0, 113.12, -15222.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L16", 4824.0f, -15222.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4924.0, 113.12, -15222.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R16", 4924.0f, -15222.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4824.0, 113.12, -15197.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L17", 4824.0f, -15197.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4924.0, 113.12, -15197.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R17", 4924.0f, -15197.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4824.0, 113.12, -15172.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L18", 4824.0f, -15172.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4924.0, 113.12, -15172.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R18", 4924.0f, -15172.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4823.05, 113.12, -15147.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L19", 4823.05f, -15147.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4924.95, 113.12, -15147.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R19", 4924.95f, -15147.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4813.55, 113.12, -15122.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L20", 4813.55f, -15122.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4934.45, 113.12, -15122.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R20", 4934.45f, -15122.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4804.05, 113.12, -15097.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L21", 4804.05f, -15097.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4943.95, 113.12, -15097.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R21", 4943.95f, -15097.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4794.55, 113.12, -15072.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L22", 4794.55f, -15072.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4953.45, 113.12, -15072.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R22", 4953.45f, -15072.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4785.05, 113.12, -15047.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L23", 4785.05f, -15047.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4962.95, 113.12, -15047.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R23", 4962.95f, -15047.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4775.55, 113.12, -15022.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L24", 4775.55f, -15022.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4972.45, 113.12, -15022.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R24", 4972.45f, -15022.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4766.05, 113.12, -14997.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L25", 4766.05f, -14997.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4981.95, 113.12, -14997.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R25", 4981.95f, -14997.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4756.55, 113.12, -14972.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L26", 4756.55f, -14972.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4991.45, 113.12, -14972.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R26", 4991.45f, -14972.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4747.05, 113.12, -14947.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L27", 4747.05f, -14947.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (5000.95, 113.12, -14947.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R27", 5000.95f, -14947.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4737.55, 113.12, -14922.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L28", 4737.55f, -14922.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (5010.45, 113.12, -14922.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R28", 5010.45f, -14922.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4729.0, 113.12, -14897.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L29", 4729.0f, -14897.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (5019.0, 113.12, -14897.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R29", 5019.0f, -14897.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4729.0, 113.12, -14872.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L30", 4729.0f, -14872.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (5019.0, 113.12, -14872.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R30", 5019.0f, -14872.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4729.0, 113.12, -14847.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L31", 4729.0f, -14847.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (5019.0, 113.12, -14847.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R31", 5019.0f, -14847.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4729.0, 113.12, -14822.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L32", 4729.0f, -14822.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (5019.0, 113.12, -14822.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R32", 5019.0f, -14822.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4729.0, 113.12, -14797.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L33", 4729.0f, -14797.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (5019.0, 113.12, -14797.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R33", 5019.0f, -14797.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (4729.0, 113.12, -14772.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_L34", 4729.0f, -14772.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // narrowing_corridor | Flax (5019.0, 113.12, -14772.5), size 30×200×25 (X×Y_up×Z)
        new("GaspEnvB_Corridor_R34", 5019.0f, -14772.5f, 113.12f, 30.0f, 25.0f, 200.0f),
        // zigzag_door | Flax (4709.0, 113.12, -14365.0), size 30×200×650 (X×Y_up×Z)
        new("GaspEnvB_Zigzag_WallL", 4709.0f, -14365.0f, 113.12f, 30.0f, 650.0f, 200.0f),
        // zigzag_door | Flax (5039.0, 113.12, -14365.0), size 30×200×650 (X×Y_up×Z)
        new("GaspEnvB_Zigzag_WallR", 5039.0f, -14365.0f, 113.12f, 30.0f, 650.0f, 200.0f),
        // zigzag_door | Flax (4828.0, 48.12, -14650.0), size 36×70×36 (X×Y_up×Z)
        new("GaspEnvB_Zigzag_Cone1", 4828.0f, -14650.0f, 48.12f, 36.0f, 36.0f, 70.0f),
        // zigzag_door | Flax (4926.0, 48.12, -14585.0), size 36×70×36 (X×Y_up×Z)
        new("GaspEnvB_Zigzag_Cone2", 4926.0f, -14585.0f, 48.12f, 36.0f, 36.0f, 70.0f),
        // zigzag_door | Flax (4822.0, 48.12, -14510.0), size 36×70×36 (X×Y_up×Z)
        new("GaspEnvB_Zigzag_Cone3", 4822.0f, -14510.0f, 48.12f, 36.0f, 36.0f, 70.0f),
        // zigzag_door | Flax (4920.0, 48.12, -14445.0), size 36×70×36 (X×Y_up×Z)
        new("GaspEnvB_Zigzag_Cone4", 4920.0f, -14445.0f, 48.12f, 36.0f, 36.0f, 70.0f),
        // zigzag_door | Flax (4832.0, 48.12, -14370.0), size 36×70×36 (X×Y_up×Z)
        new("GaspEnvB_Zigzag_Cone5", 4832.0f, -14370.0f, 48.12f, 36.0f, 36.0f, 70.0f),
        // zigzag_door | Flax (4926.0, 48.12, -14305.0), size 36×70×36 (X×Y_up×Z)
        new("GaspEnvB_Zigzag_Cone6", 4926.0f, -14305.0f, 48.12f, 36.0f, 36.0f, 70.0f),
        // zigzag_door | Flax (4828.0, 48.12, -14240.0), size 36×70×36 (X×Y_up×Z)
        new("GaspEnvB_Zigzag_Cone7", 4828.0f, -14240.0f, 48.12f, 36.0f, 36.0f, 70.0f),
        // zigzag_door | Flax (4919.0, 98.12, -14120.0), size 210×170×30 (X×Y_up×Z)
        new("GaspEnvB_Door_Panel", 4919.0f, -14120.0f, 98.12f, 210.0f, 30.0f, 170.0f),
        // dense_field | Flax (5524.6797, 50.62, -15220.4396), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C1_1", 5524.6797f, -15220.4396f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5650.4313, 50.62, -15216.7491), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C1_2", 5650.4313f, -15216.7491f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5770.5344, 50.62, -15217.9795), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C1_3", 5770.5344f, -15217.9795f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5893.7635, 50.62, -15226.5461), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C1_4", 5893.7635f, -15226.5461f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (6020.0795, 50.62, -15213.5498), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C1_5", 6020.0795f, -15213.5498f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (6145.5659, 50.62, -15226.2715), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C1_6", 6145.5659f, -15226.2715f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (6273.6071, 50.62, -15221.2586), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C1_7", 6273.6071f, -15221.2586f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5580.769, 50.62, -15092.6817), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C2_1", 5580.769f, -15092.6817f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5708.4327, 50.62, -15083.6971), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C2_2", 5708.4327f, -15083.6971f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5832.5651, 50.62, -15081.8008), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C2_3", 5832.5651f, -15081.8008f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5970.6304, 50.62, -15086.3999), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C2_4", 5970.6304f, -15086.3999f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (6089.0311, 50.62, -15091.4592), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C2_5", 6089.0311f, -15091.4592f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (6209.318, 50.62, -15085.5658), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C2_6", 6209.318f, -15085.5658f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (6337.6078, 50.62, -15079.6729), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C2_7", 6337.6078f, -15079.6729f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5521.2889, 50.62, -14947.7687), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C3_1", 5521.2889f, -14947.7687f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5649.0714, 50.62, -14947.8412), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C3_2", 5649.0714f, -14947.8412f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5780.6642, 50.62, -14955.3759), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C3_3", 5780.6642f, -14955.3759f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5897.6169, 50.62, -14953.5109), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C3_4", 5897.6169f, -14953.5109f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (6020.7301, 50.62, -14950.8372), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C3_5", 6020.7301f, -14950.8372f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (6149.0244, 50.62, -14950.1401), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C3_6", 6149.0244f, -14950.1401f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (6285.542, 50.62, -14951.7928), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C3_7", 6285.542f, -14951.7928f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5577.3363, 50.62, -14824.7691), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C4_1", 5577.3363f, -14824.7691f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5716.9489, 50.62, -14818.3579), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C4_2", 5716.9489f, -14818.3579f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5834.7408, 50.62, -14814.4158), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C4_3", 5834.7408f, -14814.4158f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5956.0513, 50.62, -14815.4718), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C4_4", 5956.0513f, -14815.4718f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (6083.2444, 50.62, -14820.9628), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C4_5", 6083.2444f, -14820.9628f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (6211.9775, 50.62, -14820.8674), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C4_6", 6211.9775f, -14820.8674f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (6334.1379, 50.62, -14821.5121), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C4_7", 6334.1379f, -14821.5121f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5519.2479, 50.62, -14677.6862), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C5_1", 5519.2479f, -14677.6862f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5651.968, 50.62, -14682.1587), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C5_2", 5651.968f, -14682.1587f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5781.2631, 50.62, -14677.6765), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C5_3", 5781.2631f, -14677.6765f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5895.7358, 50.62, -14686.5071), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C5_4", 5895.7358f, -14686.5071f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (6024.0992, 50.62, -14677.4123), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C5_5", 6024.0992f, -14677.4123f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (6158.6631, 50.62, -14684.7062), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C5_6", 6158.6631f, -14684.7062f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (6272.2092, 50.62, -14686.4898), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C5_7", 6272.2092f, -14686.4898f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5579.2076, 50.62, -14546.0112), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C6_1", 5579.2076f, -14546.0112f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5715.5234, 50.62, -14542.9067), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C6_2", 5715.5234f, -14542.9067f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5839.619, 50.62, -14551.7113), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C6_3", 5839.619f, -14551.7113f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5958.4979, 50.62, -14556.4115), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C6_4", 5958.4979f, -14556.4115f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (6095.4233, 50.62, -14556.1614), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C6_5", 6095.4233f, -14556.1614f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (6217.7716, 50.62, -14550.0097), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C6_6", 6217.7716f, -14550.0097f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (6341.4878, 50.62, -14555.1733), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C6_7", 6341.4878f, -14555.1733f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5526.303, 50.62, -14413.8428), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C7_1", 5526.303f, -14413.8428f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5641.7339, 50.62, -14412.626), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C7_2", 5641.7339f, -14412.626f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5778.5982, 50.62, -14413.7587), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C7_3", 5778.5982f, -14413.7587f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5904.2502, 50.62, -14415.5818), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C7_4", 5904.2502f, -14415.5818f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (6023.0921, 50.62, -14408.9233), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C7_5", 6023.0921f, -14408.9233f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (6150.0097, 50.62, -14416.3142), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C7_6", 6150.0097f, -14416.3142f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (6280.0978, 50.62, -14410.3322), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C7_7", 6280.0978f, -14410.3322f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5590.3108, 50.62, -14287.3559), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C8_1", 5590.3108f, -14287.3559f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5706.6365, 50.62, -14282.3506), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C8_2", 5706.6365f, -14282.3506f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5842.3822, 50.62, -14276.1585), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C8_3", 5842.3822f, -14276.1585f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (5957.0238, 50.62, -14278.8191), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C8_4", 5957.0238f, -14278.8191f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (6083.2763, 50.62, -14284.9456), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C8_5", 6083.2763f, -14284.9456f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (6209.7076, 50.62, -14282.4911), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C8_6", 6209.7076f, -14282.4911f, 50.62f, 36.0f, 36.0f, 75.0f),
        // dense_field | Flax (6334.1596, 50.62, -14276.1866), size 36×75×36 (X×Y_up×Z)
        new("GaspEnvB_Dense_C8_7", 6334.1596f, -14276.1866f, 50.62f, 36.0f, 36.0f, 75.0f),
        // height_gate | Flax (5900.0, 40.62, -15820.0), size 400×55×25 (X×Y_up×Z)
        new("GaspEnvB_JumpFence", 5900.0f, -15820.0f, 40.62f, 400.0f, 25.0f, 55.0f),
    };

    /// <summary>按默认测试场障碍求解水平移动（ECS 坐标，厘米）；窄缝中自动按侧身半径收窄（见 ResolveSidewaysBodyRadius）。</summary>
    public static void ResolveHorizontalWorld(float fromX, float fromY, float feetZ,
        ref float toX, ref float toY,
        float radius = DefaultBodyRadius, float stepHeight = DefaultStepHeight)
    {
        float sideRadius = ResolveSidewaysBodyRadius(GaspTestFieldBoxes, fromX, fromY, feetZ, radius);
        ResolveHorizontal(GaspTestFieldBoxes, fromX, fromY, feetZ, ref toX, ref toY, sideRadius, stepHeight);
    }

    /// <summary>
    /// 将期望终点 (toX, toY) 修正为不与障碍穿插的终点，沿障碍侧面滑动。
    /// <para>
    /// 轴分离求解：先解 X 轴（Y 取起点），再解 Y 轴（X 取已解出的结果）。
    /// 障碍按 <paramref name="radius"/> 向外膨胀为 Minkowski 盒，先到先挡；
    /// 贴着侧面时另一轴可继续滑动，不会卡死。
    /// 起点已在膨胀盒内时先沿穿透最浅的轴推出（避免沿长轴被弹到障碍远端）。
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

        // 起点已在膨胀盒内（典型：爬上窄障碍顶面后从长边滑落——脚底刚降到水平阻挡高度，
        // 中心却还在膨胀半径内；或被挤入/传送进盒）：先按“穿透最浅的轴”把起点与终点一起推出，
        // 再走常规轴分离求解。
        // 旧实现只把该分支放在 X 轴里 → 一律弹到最近的 X 出口：站在 500cm 长、40cm 厚的窄墙侧面滑落时
        // 被一键弹到墙端（横向瞬移 2m+），落到 40cm 窄端面后翻越探针宽度检查（±28cm）必然拒绝，
        // 表现为“攀爬窄墙后滑到墙的一侧，跳起攀爬/跨越全部失效”。
        for (var i = 0; i < boxes.Length; i++)
        {
            ref readonly var box = ref boxes[i];
            if (box.MaxZ <= feetZ + stepHeight)
                continue;
            var minX = box.MinX - radius;
            var maxX = box.MaxX + radius;
            var minY = box.MinY - radius;
            var maxY = box.MaxY + radius;
            if (fromX <= minX || fromX >= maxX || fromY <= minY || fromY >= maxY)
                continue;
            var penMinX = fromX - minX;
            var penMaxX = maxX - fromX;
            var penMinY = fromY - minY;
            var penMaxY = maxY - fromY;
            if (MathF.Min(penMinX, penMaxX) <= MathF.Min(penMinY, penMaxY))
            {
                var exitX = penMinX <= penMaxX ? minX : maxX;
                fromX = exitX;
                if (toX > minX && toX < maxX)
                    toX = exitX;
            }
            else
            {
                var exitY = penMinY <= penMaxY ? minY : maxY;
                fromY = exitY;
                if (toY > minY && toY < maxY)
                    toY = exitY;
            }
        }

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
