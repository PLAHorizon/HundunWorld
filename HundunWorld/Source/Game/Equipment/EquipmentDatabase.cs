using FlaxEngine;
using Game.Character.Attributes;
using System;
using System.Collections.Generic;
using System.Linq;

namespace HundunWorld.Game.Equipment
{
    /// <summary>
    /// 装备/配饰/武器数据库
    /// </summary>
    public static class EquipmentDatabase
    {
        /// <summary>默认身体装备ID</summary>
        public static int DefaultBodyId => 10001;

        /// <summary>默认长剑ID</summary>
        public static int DefaultLongswordId => 20001;

        /// <summary>默认头巾ID</summary>
        public static int DefaultHeadScarfId => 30001;

        /// <summary>
        /// 全身护甲外观模型（Soldier_Outfit_v1）：与 bodyShape 身体同源骨架（292 骨，含 spine_05 等），
        /// 用于"穿戴身体/护甲类装备后更新角色模型"的首版美术资产。
        /// </summary>
        public const string EquipOutfitModelPath = "Content/Models/Items/Equipments/Soldier_Outfit_v1.flax";

        /// <summary>
        /// 头部护甲外观模型（Soldier_Helmet_Outfit_v1）：只含 neck_01/neck_02/head 三根骨骼，
        /// 挂载时按主角色头颈骨同步，保证头盔跟随角色动作。
        /// </summary>
        public const string EquipHelmetModelPath = "Content/Models/Items/Equipments/Soldier_Helmet_Outfit_v1.flax";

        /// <summary>
        /// 护甲外观模型整体缩放：Soldier_Outfit 原始包围盒高约 199cm，bodyShape 身体约 175cm，
        /// 缩到 0.88 让角色身高/相机/碰撞口径保持与换装前一致。
        /// </summary>
        public static readonly Vector3 EquipOutfitScale = new Vector3(0.88f, 0.88f, 0.88f);

        /// <summary>默认项链ID</summary>
        public static int DefaultNecklaceId => 10002;

        /// <summary>默认护肩ID</summary>
        public static int DefaultShoulderGuardId => 10003;

        /// <summary>默认披风ID</summary>
        public static int DefaultCloakId => 10004;

        /// <summary>默认腰带ID</summary>
        public static int DefaultBeltId => 10005;

        /// <summary>默认长裤ID</summary>
        public static int DefaultLeggingsId => 10006;

        /// <summary>默认布鞋ID</summary>
        public static int DefaultShoesId => 10007;

        /// <summary>默认短剑ID</summary>
        public static int DefaultDaggerId => 10008;

        /// <summary>默认右戒指ID</summary>
        public static int DefaultRightRingId => 10009;

        /// <summary>默认左戒指ID</summary>
        public static int DefaultLeftRingId => 10010;

        /// <summary>默认右手腕ID</summary>
        public static int DefaultRightWristId => 10011;

        /// <summary>默认左手腕ID</summary>
        public static int DefaultLeftWristId => 10012;

        /// <summary>默认面具ID</summary>
        public static int DefaultMaskId => 10013;

        /// <summary>粗布小包ID</summary>
        public static int SmallClothBagId => 2001;

        /// <summary>皮革中包ID</summary>
        public static int MediumLeatherBagId => 2002;

        /// <summary>丝绸大包ID</summary>
        public static int LargeSilkBagId => 2003;

        /// <summary>龙皮巨包ID</summary>
        public static int HugeDragonBagId => 2004;

        /// <summary>外观装备号段起点（90001 起，与战斗装备 10001/20001/30001 分开）。</summary>
        public const int AppearanceIdBase = 91000;

        /// <summary>男性外观「玄墨劲装」</summary>
        public static int AppearanceXuanmoId => 91001;

        /// <summary>男性外观「玄铁重铠」</summary>
        public static int AppearanceXuantieId => 91002;

        /// <summary>女性外观「流云霓裳」</summary>
        public static int AppearanceLiuyunId => 91003;

        /// <summary>女性外观「素雪罗裙」</summary>
        public static int AppearanceSuxueId => 91004;

        /// <summary>
        /// 外观装备当前没有独立的时装网格资产（工程内唯一候选 <c>skm_uefn_mannequin.flax</c>
        /// 实测 0 顶点且骨架与 Character_1/2 不同族，不能用）。因此现阶段用
        /// <see cref="EquipmentData.BodyScale"/> 改变整体身形轮廓；美术补了正式时装后，
        /// 只需把对应外观的 <see cref="EquipmentData.BodyModelPath"/> 指向新资产
        /// （加载与切换链路已就绪），运行时逻辑不用改。
        /// </summary>

        /// <summary>
        /// 身体模型资产路径 —— **这一层只有路径是可靠键，不要再往代码里写 GUID**。
        /// <para>
        /// 2026-09-27：<c>skm_uefn_mannequin.flax</c> 已被 FBX 重导入产物 <c>Character_1</c>（男）/
        /// <c>Character_2</c>（女）取代，但代码仍指旧路径与旧 GUID ⇒ 创角/选角离屏预览拿不到模型
        /// （也就拿不到骨骼基准姿态，待机动画同时消失）。
        /// </para>
        /// <para>
        /// 2026-10-16 把这里的 <c>MaleBodyModelGuid</c> / <c>FemaleBodyModelGuid</c> **删掉**了。理由不是洁癖：
        /// 同一天内 <c>Character_1.flax</c> 的头两度变脸（<c>afa7789e-…</c> 悬空 → 现读
        /// <c>528b2144-…</c> → 当天晚些时候重导后又变成 <c>216f8857-…</c>），
        /// 而 <c>HundunWorldGame.LoadAssetFullyLoaded</c> 是"**GUID 优先、失败才回退路径**"，
        /// 于是每次重导都要白等一次超时 + 满屏 <c>Cannot find asset</c>，严重时角色直接没身体。
        /// 唯一消费者 <c>HundunWorldGame.SkinnedModelGuid</c> 已改填 <c>Guid.Empty</c>（= 走路径）。
        /// ⇒ 纪律：**GUID 是易碎快照，不是标识**；要现读就用工具现读，别落成常量。见任务 #56 与方案 §171.9。
        /// </para>
        /// </summary>
        // ============================================================================
        // 2026-12-12：角色资产目录被整体清空（Content/Character 已按用户要求删除，待重新导入）。
        // 下面这一组路径现在都指向不存在的资产，所以**统一清成空串**：
        // 消费方一律把空串当成"还没有资产"，直接跳过加载，而不是把空路径送进 Content.Load
        // （否则每次进世界 / 开创角预览都会刷一片 "Cannot find asset ''"）。
        // 重新导入后把这些常量逐个填回新路径即可，调用方一行都不用改。
        // ============================================================================
        // ============================================================================
        // 2026-12-14：出厂身体换成 bodyShapeA~D 四具**同源骨架**的体型网格。
        // 四具的骨名集合逐根相同（288 骨 / 344 节点，含 ankle_* / clavicle_out / *_side_* 等矫正骨），
        // 差别只在网格：身高 A 168.49 / B 175.19 / C 167.71 / D 176.47 cm，三角面数一致（95,330）。
        // 因为同源，切换档位不会丢骨骼参数，创角里"两档体型 + 滑杆微调"才能成立。
        // 注意：这四具的 morph 通道数为 0（面部形状在被另行导入的头上），
        // 所以身体只能靠骨骼缩放/位移驱动，不要指望 body 模板有 morph 落点。
        // ============================================================================
        public const string BodyShapeModelPathA = "Content/Models/Characters/bodyShapeAof4_CombinedSkelMesh.flax";
        public const string BodyShapeModelPathB = "Content/Models/Characters/bodyShapeBof4_CombinedSkelMesh.flax";
        public const string BodyShapeModelPathC = "Content/Models/Characters/bodyShapeCof4_CombinedSkelMesh.flax";
        public const string BodyShapeModelPathD = "Content/Models/Characters/bodyShapeDof4_CombinedSkelMesh.flax";

        /// <summary>四档体型的路径表，下标即 <see cref="GetBodyShapeModelPath"/> 的档位号。</summary>
        public static readonly string[] BodyShapeModelPaths =
        {
            BodyShapeModelPathA,
            BodyShapeModelPathB,
            BodyShapeModelPathC,
            BodyShapeModelPathD,
        };

        /// <summary>
        /// 男 / 女各两档：按实测身高分组（男取较高的 B、D；女取较矮的 A、C）。
        /// <para>
        /// 分组只影响"界面上这两档属于哪个性别"，不改资产本身；要换分组就改这两个数组，
        /// 别去散着改调用方 —— 创角页、预览、世界角色生成都从这里取。
        /// </para>
        /// </summary>
        public static readonly int[] MaleBodyShapeSlots = { 1, 3 };

        /// <summary>女性可选的两档（见 <see cref="MaleBodyShapeSlots"/>）。</summary>
        public static readonly int[] FemaleBodyShapeSlots = { 0, 2 };

        /// <summary>每个性别的体型档数（男/女各两档）。</summary>
        public const int BodyShapeSlotsPerGender = 2;

        /// <summary>
        /// 体型网格的**朝向修正角（度）**。
        /// <para>
        /// bodyShapeA~D 这四具网格的模型前向是 **+X**（包围盒实测：左右沿 Z 对称 ±50.94cm，
        /// 前后沿 X 不对称 −13.55/+26.46cm ⇒ 朝向落在 X 轴上），而 Flax 的 Actor 前向是 **+Z**。
        /// 不做修正直接挂上去，整具角色会顺时针偏 90°，表现就是"移动时左肩朝着前进方向"。
        /// </para>
        /// <para>
        /// 只在挂载点应用（世界 / 预览 / 换装三条入口共用 <see cref="GetBodyModelYawDegrees"/>），
        /// 以后换成朝向正确的网格时把这里改成 0 即可，不需要去改三个调用点。
        /// </para>
        /// </summary>
        public const float BodyShapeModelYawDegrees = -90f;

        /// <summary>该路径是否属于 bodyShape 系列（需要朝向修正的那一族资产）。</summary>
        public static bool IsBodyShapeModelPath(string path)
        {
            return !string.IsNullOrEmpty(path)
                   && path.IndexOf("bodyShape", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>按资产路径给出朝向修正角（度）；非 bodyShape 资产返回 0（保持原样）。</summary>
        public static float GetBodyModelYawDegrees(string path)
        {
            return IsBodyShapeModelPath(path) ? BodyShapeModelYawDegrees : 0f;
        }

        /// <summary>取某性别可选的两档体型档位号（0..3）。</summary>
        public static int[] GetBodyShapeSlots(int gender)
        {
            return gender == 1 ? FemaleBodyShapeSlots : MaleBodyShapeSlots;
        }

        /// <summary>按档位号（0..3）取体型网格路径；越界返回空串（调用方按"缺资产"跳过加载）。</summary>
        public static string GetBodyShapeModelPath(int shapeSlot)
        {
            if (shapeSlot < 0 || shapeSlot >= BodyShapeModelPaths.Length)
                return string.Empty;

            return BodyShapeModelPaths[shapeSlot];
        }

        /// <summary>
        /// 按"性别 + 该性别内的第几档"取身体路径。
        /// <para>
        /// 这是创角与预览的推荐入口：它把"档位"翻译成真实资产，调用方不用记 A/B/C/D 与性别的对应关系。
        /// 档位越界时夹到该性别的第 0 档，而不是返回空串 —— 空串会让预览直接没有身体，
        /// 而"夹到默认档"至少还是个人，问题在界面上看得出来。
        /// </para>
        /// </summary>
        public static string GetBodyModelPath(int gender, int slotInGender)
        {
            int[] slots = GetBodyShapeSlots(gender);
            int index = slotInGender < 0 || slotInGender >= slots.Length ? 0 : slotInGender;
            return GetBodyShapeModelPath(slots[index]);
        }

        /// <summary>男性默认体型（男·第 1 档）。</summary>
        public const string MaleBodyModelPath = BodyShapeModelPathB;

        /// <summary>女性默认体型（女·第 1 档）。</summary>
        public const string FemaleBodyModelPath = BodyShapeModelPathA;

        /// <summary>
        /// MetaHuman 头部模型资产路径（创角捏脸预览用）。
        /// <para>
        /// **为什么预览里要单独挂一具头**：头与身体是**两套骨架**
        /// （身体 = UE mannequin 系 Character_1/2；头 = MetaHuman FACIAL 系），
        /// 不能把脸当子网格蒙皮到身体上，只能另起一个 AnimatedModel。
        /// 在此之前创角预览**只有身体**，于是"头部 120 项"滑杆没有可见对象
        /// （用户实测截图 + 代码核实，见方案文档 §170）。
        /// </para>
        /// <para>
        /// 这具资产的 **slot 0 已指认 <c>Content/Character/Materials/MH_Head.flax</c>**
        /// （见方案文档 §168 续三），所以捏脸的形状/妆色改动能在这具头上直接看见。
        /// </para>
        /// <para>
        /// <b>2026-10-17 换成"模板形状的可捏脸头"</b>（<c>Ada_FaceMesh_conformhead.flax</c>）：
        /// 它就是把 <c>Ada_FaceMesh_slotpacked.glb</c> 皮肤层的**基础顶点**换成模板头
        /// （conform topology v130）的形状，骨架 669 骨 876 节点、9 个材质槽、
        /// <b>821 个形状通道全部原样</b>（引擎 <c>model_inspect</c> 写后复检逐项相等）。
        /// 为什么只换顶点不换 <c>head.flax</c> 那具静态网格：模板头的源 FBX 里
        /// <c>BlendShape/Deformer/Skin/Cluster</c> 全 0，而 Flax 只有
        /// <c>AnimatedModel.SetBlendShapeWeight</c>（静态 <c>Model</c> 没有运行时形状 API）
        /// ⇒ 换上去就永远捏不了（方案文档 §172 的三条实测）。
        /// 换形的收益是**与模板身体同族 ⇒ 颈缝只剩 0.26mm 级贴合误差**，
        /// 而不是 Ada 那截比模板窄一整圈的颈根。
        /// </para>
        /// <para>
        /// 回退：把这一行改回 <c>.../Ada_FaceMesh_slotpacked.flax</c> 即可（旧资产与
        /// <c>Tools/_backup_Ada_FaceMesh_conformhead_20261017.flax</c> 都还在盘上）；
        /// 生成与复核：<c>Tools/_head_template_patch.py</c> / <c>_head_template_verify.py</c>
        /// （六项判据，含"退化三角数必须与源相同"）。
        /// </para>
        /// <para>
        /// 2026-10-19：改指向 <c>conformhead4</c>。UE 导出带 12 路蒙皮影响，Flax 顶点格式只有 4 路；
        /// 旧资产按第一组取权（和≈0.43）再归一化，面部骨有效权重只剩约 27%，滑杆满量程只动一两个像素。
        /// 新资产由 <c>Tools/_head_bake4.py</c> 把 12 路合并成 top-4 并归一化（每个顶点权重和恰为 255），
        /// morph 821 条全部保留。回退：把这一行改回 <c>conformhead.flax</c> 即可。
        /// </para>
        /// </summary>
        public const string HeadModelPath = "";

        /// <summary>
        /// 世界角色头发：UE 毛发卡片（Hair_S_Coil_Cards）以 Scale=100 静态导入（米→厘米），
        /// 几何包围盒与头资产同空间（y 142..163cm），直接挂到头 Actor 下、本地零变换即可对齐。
        /// 材质 MH_Hair：Mask=RootUVSeedCoverage.a（Flax 无 Masked 混合模式，走 Opaque+Mask）。
        /// </summary>
        public const string HairCardsModelPath = "";

        /// <summary>
        /// MetaHuman 基础模板**身体**（2026-10-16 导入的 conform topology v130）。
        /// <para>
        /// 为什么需要它：原先预览的身体是 <see cref="MaleBodyModelPath"/>（一具自带脑袋的完整角色），
        /// MetaHuman 的头装上去会和它自带的头重叠 ⇒ 脸被罩住（方案文档 §170 的目视堵点）。
        /// 这具模板身体是**脖子以下**：引擎实测包围盒 y ∈ [-0.08, 142.35]（cm），**到颈顶就没了**，
        /// 所以它不会遮挡 MetaHuman 的脸。
        /// </para>
        /// <para>
        /// 类型是 <c>FlaxEngine.Model</c>（静态网格、**无骨架无蒙皮**，源 FBX 里 Skin=0、Deformer=0），
        /// 因此预览里要用 <c>StaticModel</c> 承载，不能塞进 AnimatedModel。
        /// </para>
        /// <para>
        /// 2026-10-19：原 <c>body.flax</c>（来自已不存在的 FBX 源）在 12:30 的重导后变成不可用，
        /// 加载即报 "Unsupported mesh version 0"，预览的肩颈其实来自头部资产自身。
        /// 现改指向 <c>TemplateBody4.flax</c>（由 <c>Output/mhbaked/Ada_BodyMesh4.glb</c> 以 Type=Model 静态导入）。
        /// 回退：改回 <c>body.flax</c> 即可。
        /// </para>
        /// </summary>
        public const string TemplateBodyModelPath = "";

        /// <summary>
        /// MetaHuman 基础模板**头部**（与 <see cref="TemplateBodyModelPath"/> 同代、同度量系）。
        /// <para>
        /// 它现在的用途只是**参照物**：预览真正用的头是 <see cref="HeadModelPath"/>
        /// （那具的形状就是从这里逐点搬过去的）。留着这具是因为它是"无缝"的唯一判据来源
        /// —— 与身体同族同次导出，颈圈天然对得上。
        /// </para>
        /// <para>
        /// <b>别把它当可捏脸的头</b>（2026-10-17 三条实测）：这具是 <c>FlaxEngine.Model</c>，
        /// 源 FBX 里 <c>BlendShape/BlendShapeChannel/Deformer/Skin/Cluster</c> 全 0，
        /// 而 Flax 只有 <c>AnimatedModel.SetBlendShapeWeight</c>（静态 Model 没有运行时形状 API）
        /// ⇒ 重导成任何类型都变不出可写通道，换上去"头部 120 项"必然无效果（方案文档 §172）。
        /// </para>
        /// <para>
        /// 顺带纠正一条旧推断：原先写的"Ada 脸比 v130 矮 12.8cm ⇒ 同一变换即严丝合缝"
        /// 是拿包围盒猜的；逐点 ICP 实测量到的是 <see cref="AdaToTemplateScale"/> 倍加
        /// <see cref="AdaToTemplateOffset"/> 平移（残差中位 0.125cm）。
        /// </para>
        /// </summary>
        public const string TemplateHeadModelPath = "";

        /// <summary>
        /// MetaHuman 身体的**蒙皮版**（Ada_BodyPreview4：32,334 顶点、130.8cm 到颈、躯干齐全）。
        /// <para>
        /// 为什么换掉旧的 Ada_BodyMesh4：UE 里 <c>f_med_nrw_body</c> 只导出了四肢壳（实测顶点全在
        /// |x|&gt;0.05 或 y&lt;0.2，中间没有躯干）；真正的完整身体在
        /// <c>/Game/MetaHumans/Common/Common/f_med_nrw_body_preview</c>，由
        /// <c>Tools/metahuman_body_export_preview.py</c> 导出、<c>Tools/_head_bake4.py</c> 压到 4 路影响。
        /// 骨骼名是 MetaHuman 的 <c>pelvis/spine_01..05/neck_01..02/clavicle_l...</c>，正是身体参数的目标骨。
        /// </para>
        /// </summary>
        // 2026-12-14：改指 bodyShape 系列的默认档（男 B）。
        // 它只作为"没有指定体型档位时"的兜底（世界角色生成、远端占位身体）。
        // 创角预览必须走 GetBodyModelPath(gender, slot)，否则男女会共用一具男体。
        // 填任何新资产进来之前先过骨架门禁：
        // `python Tools/mh_apply_to_flax.py checkskeleton --model <新资产>`
        public const string TemplateSkinnedBodyModelPath = MaleBodyModelPath;

        /// <summary>
        /// 身体页签是否显示**蒙皮**身体。2026-10-19 打开：完整身体 Ada_BodyPreview4 已压到 4 路影响，
        /// 身体 30 项骨骼参数需要它才动得起来（静态模板身体承载 0/598）。
        /// 目视不合格就把这里改回 false（身体页签会退回按性别取的完整角色 Character_1/2），
        /// 只影响身体页签的可见性，不影响写回链路。
        /// </summary>
        public const bool UseSkinnedBodyForPreview = true;

        /// <summary>
        /// 模板自带那颗头的顶点高度（cm）。引擎实测 <c>head.flax</c> bounds.maximum.y = 171.9799。
        /// <para>
        /// 现在只有一个用途：**取景**（<c>CharacterPreview3D.TryAutoFrame</c>）。模板身体只到颈顶 142.35，
        /// 而各页的 <c>FramingHeightFrac</c>（0.78 = 头肩）是按"到**头顶**的整身高"标定的，
        /// 直接拿 142 去算会把取景中心落到胸口、把头顶切掉。
        /// </para>
        /// <para>
        /// 曾经这里还配过一个 <c>AdaFaceCrownY=159.14</c> 与"+12.84cm 顶点对齐"补偿，
        /// 已删 —— 两具资产同在 MetaHuman 度量系里，同一变换即天然同框，那个补偿反而造成了头肩缝隙。
        /// 教训见方案文档 §171.11：**这类快照常数既易随重导失效，也会把一次误判固化成"标定"。**
        /// </para>
        /// </summary>
        public const float TemplateHeadCrownY = 171.98f;

        /// <summary>
        /// Ada 脸 → 模板度量系的**尺度**标定。
        /// <para>
        /// 来源：<c>Tools/_head_align_icp.py</c> 的 ICP（等比缩放 + 平移，逐点最近邻，
        /// 每轮只用最接近的 90% 对应参与拟合）。终值残差中位 <b>0.125cm</b>、
        /// p90 0.370cm、86.4% 的 Ada 顶点落在 0.3cm 内 ⇒ 两具确实是同族同拓扑，
        /// 但**不是同一个尺度**（1.096 倍）。
        /// </para>
        /// <para>
        /// 它推翻了我原先那句"两具同在 MetaHuman 度量系 ⇒ 同一变换即无缝"：
        /// 那是拿"都用厘米、高度都约 170"推断的，而逐点对应才是量尺。
        /// 注意别拿包围盒逐轴比例当证据（实测 x=1.171 / y=1.070 / z=1.198 互不相等），
        /// 因为两具各自包含的部位不同（Ada 脸的网格有 <b>4760 个</b>模板控制点没人认领）。
        /// </para>
        /// </summary>
        public const float AdaToTemplateScale = 1.096062f;

        /// <summary>
        /// Ada 脸 → 模板度量系的**平移**标定（cm，模板头所在的那一侧）。
        /// 与 <see cref="AdaToTemplateScale"/> 同一次 ICP 的产物，只能成对改。
        /// </summary>
        public static readonly Vector3 AdaToTemplateOffset = new Vector3(0.00602f, -2.52212f, 0.54173f);

        /// <summary>
        /// 性别 → 身体模型路径（该性别的默认体型档）。
        /// 约定与 <c>CharacterInfo.Gender</c> 一致：0 = 男，1 = 女。
        /// 需要"该性别第 N 档体型"时用 <see cref="GetBodyModelPath(int, int)"/>。
        /// </summary>
        public static string GetBodyModelPath(int gender)
        {
            return GetBodyModelPath(gender, 0);
        }

        /// <summary>
        /// 按**绝对体型档**（0..3，对应 A/B/C/D）缓存已加载的身体模型。
        /// 不再只用 0/1 两格：男女各两档后，"男·第 2 档"和"女·第 2 档"是两具不同资产，
        /// 按性别分格会让两者互相覆盖，表现为切换档位时身体闪回上一具。
        /// </summary>
        private static readonly SkinnedModel[] BodyModelCache = new SkinnedModel[4];

        /// <summary>按资产路径缓存外观装备的全身模型（外观换装与性别无关，按路径复用）。</summary>
        private static readonly Dictionary<string, SkinnedModel> AppearanceBodyModelCache =
            new Dictionary<string, SkinnedModel>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 非阻塞请求任意路径的身体模型：已缓存则复用同一个句柄，未缓存则发起一次异步加载。
        /// 外观装备的模型不走性别缓存，避免"男/女共用同一条路径"时互相覆盖。
        /// </summary>
        public static SkinnedModel RequestBodyModelByPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;

            if (AppearanceBodyModelCache.TryGetValue(path, out var cached) && cached != null && !cached.LastLoadFailed)
                return cached;

            var asset = Content.LoadAsync<SkinnedModel>(MetaHuman.Runtime.MetaHumanAssetUtil.ResolveProjectPath(path));
            if (asset == null)
            {
                Debug.LogError($"[EquipmentDatabase] 外观身体模型请求失败: {path}");
                return null;
            }

            AppearanceBodyModelCache[path] = asset;
            return asset;
        }

        /// <summary>
        /// 阻塞获取任意路径的身体模型（最长等待 <paramref name="timeoutMs"/> 毫秒）。
        /// 只应在"换装必须立刻生效"的路径调用；UI 交互请先 <see cref="RequestBodyModelByPath"/> 预加载。
        /// </summary>
        public static SkinnedModel GetBodyModelByPath(string path, double timeoutMs = 5000.0)
        {
            var asset = RequestBodyModelByPath(path);
            if (asset == null) return null;

            if (!asset.IsLoaded)
                asset.WaitForLoaded(timeoutMs);

            if (!asset.IsLoaded)
            {
                Debug.LogError($"[EquipmentDatabase] 外观身体模型加载失败或超时: {path}");
                return null;
            }

            return asset;
        }

        /// <summary>
        /// 按需加载并缓存指定性别的身体模型：**只按路径**。
        /// <para>
        /// <b>会阻塞游戏线程</b>（<c>WaitForLoaded</c> 最长 30 秒），只适合"进世界前必须拿到资产"
        /// 的一次性路径。UI 交互里（选角列表换人）请改用 <see cref="RequestBodyModel"/>，
        /// 否则一次点击就把主线程钉住，同时资产与渲染在同帧交错，表现是模型发糊并叠出虚影。
        /// </para>
        /// </summary>
        /// <param name="gender">0 = 男，1 = 女</param>
        public static SkinnedModel GetBodyModel(int gender)
        {
            return GetBodyModel(gender, 0);
        }

        /// <summary>
        /// 按"性别 + 该性别内的第几档"加载身体模型（阻塞版，语义同 <see cref="GetBodyModel(int)"/>）。
        /// </summary>
        public static SkinnedModel GetBodyModel(int gender, int slotInGender)
        {
            int[] slots = GetBodyShapeSlots(gender);
            int shapeSlot = slotInGender < 0 || slotInGender >= slots.Length ? slots[0] : slots[slotInGender];

            var cached = BodyModelCache[shapeSlot];
            if (cached != null)
            {
                if (cached.IsLoaded) return cached;
                cached.WaitForLoaded(30000.0);
                if (cached.IsLoaded) return cached;
            }

            var path = GetBodyShapeModelPath(shapeSlot);
            // 角色资产被清空期间路径为空串：安静返回 null，不要把空路径送进 Content.Load（会刷 "Cannot find asset"）。
            if (string.IsNullOrEmpty(path)) return null;

            var asset = Content.LoadAsync<SkinnedModel>(MetaHuman.Runtime.MetaHumanAssetUtil.ResolveProjectPath(path));
            if (asset != null && asset.WaitForLoaded(30000.0) && asset.IsLoaded)
            {
                BodyModelCache[shapeSlot] = asset;
                return asset;
            }

            // 不再按 GUID 兜底：GUID 会随重导入变掉，而注册表里的旧 ID 会让引擎去开这个文件、
            // 发现头对不上后报 "Cannot find asset"，白等一次超时（2026-10-16 实测）。
            Debug.LogError($"[EquipmentDatabase] 无法加载身体模型（性别 {gender} 第 {slotInGender} 档）: {path}");
            return null;
        }

        /// <summary>
        /// 非阻塞请求身体模型：已加载就直接返回；未加载则发起一次异步加载并立刻返回句柄，
        /// 由调用方自行轮询 <see cref="Asset.IsLoaded"/>。
        /// <para>
        /// 幂等要点：同一性别最多只有一个在途请求——重复调用只会拿到<b>同一个</b>句柄，
        /// 不会再发第二次 <c>LoadAsync</c>。缺了这条，快速连点选角列表就会并发多个加载，
        /// 资产/骨骼数据在各帧分别就绪，渲染端表现为叠出虚影 + 停在低 mip 的糊面。
        /// </para>
        /// </summary>
        public static SkinnedModel RequestBodyModel(int gender)
        {
            return RequestBodyModel(gender, 0);
        }

        /// <summary>
        /// 按"性别 + 该性别内的第几档"非阻塞请求身体模型。
        /// 幂等范围是**绝对体型档**（A/B/C/D）：同档重复调用只复用同一个在途句柄。
        /// </summary>
        public static SkinnedModel RequestBodyModel(int gender, int slotInGender)
        {
            int[] slots = GetBodyShapeSlots(gender);
            int shapeSlot = slotInGender < 0 || slotInGender >= slots.Length ? slots[0] : slots[slotInGender];

            var cached = BodyModelCache[shapeSlot];
            if (cached != null && !cached.LastLoadFailed)
                return cached; // 已加载或仍在途，都复用同一个请求

            var path = GetBodyShapeModelPath(shapeSlot);
            // 同上：路径为空 = 资产还没重新导入，不发请求也不报错。
            if (string.IsNullOrEmpty(path)) return null;

            var asset = Content.LoadAsync<SkinnedModel>(MetaHuman.Runtime.MetaHumanAssetUtil.ResolveProjectPath(path));

            if (asset == null)
            {
                Debug.LogError($"[EquipmentDatabase] 身体模型请求失败（性别 {gender} 第 {slotInGender} 档）: {path}");
                return null;
            }

            BodyModelCache[shapeSlot] = asset;
            return asset;
        }

        /// <summary>
        /// 加载并缓存默认（男性）身体模型。
        /// </summary>
        public static SkinnedModel GetDefaultBodyModel()
        {
            return GetBodyModel(0);
        }

        /// <summary>
        /// 默认衣服
        /// </summary>
        public static readonly EquipmentData DefaultBody = new EquipmentData
        {
            Id = 10001,
            Name = "默认衣服",
            IconPath = "Content/Icons/Equipment/DefaultBody.flax",
            Type = EquipmentType.Body,
            Slot = EquipmentSlot.Body,
            // BodyModel 延迟加载：避免在类型静态初始化时访问 Content 系统
            BodyModel = null,
            // 首版 3D 换装：穿上身体装备即切换为 Soldier_Outfit 全身护甲外观。
            BodyModelPath = EquipOutfitModelPath,
            BodyScale = EquipOutfitScale,
            AttachmentBoneName = null,
            Description = "新手初始衣物，提供基础防护。",
            Quality = 1,
            ItemLevel = 5
        };

        /// <summary>
        /// 默认长剑
        /// </summary>
        public static readonly EquipmentData DefaultLongsword = new EquipmentData
        {
            Id = 20001,
            Name = "默认长剑",
            IconPath = "Content/Icons/Equipment/DefaultLongsword.flax",
            Type = EquipmentType.Weapon,
            Slot = EquipmentSlot.RightHand,
            StaticMesh = null,
            AttachmentBoneName = "RightHand",
            Description = "新手练习用长剑，锋锐不足但足以防身。",
            Quality = 2,
            ItemLevel = 8
        };

        /// <summary>
        /// 默认头巾
        /// </summary>
        public static readonly EquipmentData DefaultHeadScarf = new EquipmentData
        {
            Id = 30001,
            Name = "默认头巾",
            IconPath = "Content/Icons/Equipment/DefaultHeadScarf.flax",
            Type = EquipmentType.Accessory,
            Slot = EquipmentSlot.Head,
            StaticMesh = null,
            // 首版 3D 换装：头部装备挂 Soldier_Helmet 蒙皮模型并跟随头/颈骨。
            AttachedSkinnedModelPath = EquipHelmetModelPath,
            AttachmentBoneName = "head",
            Description = "朴素头巾，可略微提升内力恢复。",
            Quality = 1,
            ItemLevel = 5
        };

        /// <summary>
        /// 默认项链
        /// </summary>
        public static readonly EquipmentData DefaultNecklace = new EquipmentData
        {
            Id = 10002,
            Name = "新手项链",
            IconPath = "Content/Icons/Equipment/DefaultNecklace.flax",
            Type = EquipmentType.Accessory,
            Slot = EquipmentSlot.Neck,
            StaticMesh = null,
            AttachmentBoneName = null,
            Description = "朴素的木质项链，可略微提升内力恢复。",
            Quality = 1,
            ItemLevel = 5
        };

        /// <summary>
        /// 默认护肩
        /// </summary>
        public static readonly EquipmentData DefaultShoulderGuard = new EquipmentData
        {
            Id = 10003,
            Name = "新手护肩",
            IconPath = "Content/Icons/Equipment/DefaultShoulderGuard.flax",
            Type = EquipmentType.Accessory,
            Slot = EquipmentSlot.Shoulder,
            StaticMesh = null,
            AttachmentBoneName = null,
            Description = "皮质护肩，能缓冲部分冲击。",
            Quality = 1,
            ItemLevel = 5
        };

        /// <summary>
        /// 默认披风
        /// </summary>
        public static readonly EquipmentData DefaultCloak = new EquipmentData
        {
            Id = 10004,
            Name = "新手披风",
            IconPath = "Content/Icons/Equipment/DefaultCloak.flax",
            Type = EquipmentType.Accessory,
            Slot = EquipmentSlot.Back,
            StaticMesh = null,
            AttachmentBoneName = null,
            Description = "粗糙的亚麻披风，可遮挡风尘。",
            Quality = 1,
            ItemLevel = 5
        };

        /// <summary>
        /// 默认腰带
        /// </summary>
        public static readonly EquipmentData DefaultBelt = new EquipmentData
        {
            Id = 10005,
            Name = "新手腰带",
            IconPath = "Content/Icons/Equipment/DefaultBelt.flax",
            Type = EquipmentType.Accessory,
            Slot = EquipmentSlot.Waist,
            StaticMesh = null,
            AttachmentBoneName = null,
            Description = "结实的布腰带，可悬挂随身物品。",
            Quality = 1,
            ItemLevel = 5
        };

        /// <summary>
        /// 默认长裤
        /// </summary>
        public static readonly EquipmentData DefaultLeggings = new EquipmentData
        {
            Id = 10006,
            Name = "新手长裤",
            IconPath = "Content/Icons/Equipment/DefaultLeggings.flax",
            Type = EquipmentType.Body,
            Slot = EquipmentSlot.Legs,
            BodyModel = null,
            AttachmentBoneName = null,
            Description = "耐穿的布裤，适合长途跋涉。",
            Quality = 1,
            ItemLevel = 5
        };

        /// <summary>
        /// 默认布鞋
        /// </summary>
        public static readonly EquipmentData DefaultShoes = new EquipmentData
        {
            Id = 10007,
            Name = "新手布鞋",
            IconPath = "Content/Icons/Equipment/DefaultShoes.flax",
            Type = EquipmentType.Body,
            Slot = EquipmentSlot.Feet,
            BodyModel = null,
            AttachmentBoneName = null,
            Description = "轻便的布鞋，行走时悄无声息。",
            Quality = 1,
            ItemLevel = 5
        };

        /// <summary>
        /// 默认短剑
        /// </summary>
        public static readonly EquipmentData DefaultDagger = new EquipmentData
        {
            Id = 10008,
            Name = "新手短剑",
            IconPath = "Content/Icons/Equipment/DefaultDagger.flax",
            Type = EquipmentType.Weapon,
            Slot = EquipmentSlot.LeftHand,
            StaticMesh = null,
            AttachmentBoneName = "LeftHand",
            Description = "新手练习用短剑，灵活轻巧。",
            Quality = 2,
            ItemLevel = 8
        };

        /// <summary>
        /// 默认右戒指
        /// </summary>
        public static readonly EquipmentData DefaultRightRing = new EquipmentData
        {
            Id = 10009,
            Name = "新手右戒指",
            IconPath = "Content/Icons/Equipment/DefaultRightRing.flax",
            Type = EquipmentType.Accessory,
            Slot = EquipmentSlot.RightRing,
            StaticMesh = null,
            AttachmentBoneName = null,
            Description = "铁环戒指，微微提升力量。",
            Quality = 1,
            ItemLevel = 5
        };

        /// <summary>
        /// 默认左戒指
        /// </summary>
        public static readonly EquipmentData DefaultLeftRing = new EquipmentData
        {
            Id = 10010,
            Name = "新手左戒指",
            IconPath = "Content/Icons/Equipment/DefaultLeftRing.flax",
            Type = EquipmentType.Accessory,
            Slot = EquipmentSlot.LeftRing,
            StaticMesh = null,
            AttachmentBoneName = null,
            Description = "木质戒指，蕴含一丝自然灵气。",
            Quality = 1,
            ItemLevel = 5
        };

        /// <summary>
        /// 默认右手腕
        /// </summary>
        public static readonly EquipmentData DefaultRightWrist = new EquipmentData
        {
            Id = 10011,
            Name = "新手右手腕",
            IconPath = "Content/Icons/Equipment/DefaultRightWrist.flax",
            Type = EquipmentType.Accessory,
            Slot = EquipmentSlot.RightWrist,
            StaticMesh = null,
            AttachmentBoneName = null,
            Description = "皮质护腕，保护右手腕关节。",
            Quality = 1,
            ItemLevel = 5
        };

        /// <summary>
        /// 默认左手腕
        /// </summary>
        public static readonly EquipmentData DefaultLeftWrist = new EquipmentData
        {
            Id = 10012,
            Name = "新手左手腕",
            IconPath = "Content/Icons/Equipment/DefaultLeftWrist.flax",
            Type = EquipmentType.Accessory,
            Slot = EquipmentSlot.LeftWrist,
            StaticMesh = null,
            AttachmentBoneName = null,
            Description = "布质护腕，便于左手灵活施法。",
            Quality = 1,
            ItemLevel = 5
        };

        /// <summary>
        /// 默认面具
        /// </summary>
        public static readonly EquipmentData DefaultMask = new EquipmentData
        {
            Id = 10013,
            Name = "新手面具",
            IconPath = "Content/Icons/Equipment/DefaultMask.flax",
            Type = EquipmentType.Accessory,
            Slot = EquipmentSlot.Face,
            StaticMesh = null,
            AttachmentBoneName = "head",
            Description = "木制面具，可威慑弱小的野兽。",
            Quality = 1,
            ItemLevel = 5
        };

        /// <summary>
        /// 粗布小包
        /// </summary>
        public static readonly EquipmentData SmallClothBag = new EquipmentData
        {
            Id = 2001,
            Name = "粗布小包",
            IconPath = "Content/Icons/Equipment/SmallClothBag.flax",
            Type = EquipmentType.Bag,
            Slot = EquipmentSlot.Back,
            StaticMesh = null,
            AttachmentBoneName = null,
            Description = "粗布缝制的小型背包，可扩展 6 个格子。",
            Quality = 0,
            ItemLevel = 5,
            ExtraSlots = 6
        };

        /// <summary>
        /// 皮革中包
        /// </summary>
        public static readonly EquipmentData MediumLeatherBag = new EquipmentData
        {
            Id = 2002,
            Name = "皮革中包",
            IconPath = "Content/Icons/Equipment/MediumLeatherBag.flax",
            Type = EquipmentType.Bag,
            Slot = EquipmentSlot.Back,
            StaticMesh = null,
            AttachmentBoneName = null,
            Description = "坚韧皮革缝制的中型背包，可扩展 12 个格子。",
            Quality = 1,
            ItemLevel = 15,
            ExtraSlots = 12
        };

        /// <summary>
        /// 丝绸大包
        /// </summary>
        public static readonly EquipmentData LargeSilkBag = new EquipmentData
        {
            Id = 2003,
            Name = "丝绸大包",
            IconPath = "Content/Icons/Equipment/LargeSilkBag.flax",
            Type = EquipmentType.Bag,
            Slot = EquipmentSlot.Back,
            StaticMesh = null,
            AttachmentBoneName = null,
            Description = "丝绸织就的大型背包，轻便而结实，可扩展 18 个格子。",
            Quality = 2,
            ItemLevel = 35,
            ExtraSlots = 18
        };

        /// <summary>
        /// 龙皮巨包
        /// </summary>
        public static readonly EquipmentData HugeDragonBag = new EquipmentData
        {
            Id = 2004,
            Name = "龙皮巨包",
            IconPath = "Content/Icons/Equipment/HugeDragonBag.flax",
            Type = EquipmentType.Bag,
            Slot = EquipmentSlot.Back,
            StaticMesh = null,
            AttachmentBoneName = null,
            Description = "以龙皮缝制的巨型背包，蕴含龙气，可扩展 20 个格子。",
            Quality = 4,
            ItemLevel = 60,
            ExtraSlots = 20
        };

        /// <summary>
        /// 男性外观「玄墨劲装」：收窄身形，表现轻装。
        /// <para>
        /// 外观装备独立占用 <see cref="EquipmentSlot.Appearance"/>，与战斗装备（身体/配饰/武器）
        /// 互不挤占；穿上后由 <c>CharacterEquipmentManager</c> 按
        /// <see cref="EquipmentData.BodyScale"/> 重设整套身形，脱下则恢复默认比例。
        /// </para>
        /// </summary>
        public static readonly EquipmentData AppearanceXuanmo = new EquipmentData
        {
            Id = 91001,
            Name = "玄墨劲装",
            IconPath = "Content/Icons/Equipment/DefaultBody.flax",
            Type = EquipmentType.Appearance,
            Slot = EquipmentSlot.Appearance,
            RequiredGender = 0,
            BodyScale = new Vector3(0.94f, 0.99f, 0.94f),
            Description = "整套外观：玄墨劲装，身形轻盈利落。仅改变角色外形，不提供战斗属性。",
            Quality = 2,
            ItemLevel = 1
        };

        /// <summary>男性外观「玄铁重铠」：放大身形，表现重甲。</summary>
        public static readonly EquipmentData AppearanceXuantie = new EquipmentData
        {
            Id = 91002,
            Name = "玄铁重铠",
            IconPath = "Content/Icons/Equipment/DefaultBody.flax",
            Type = EquipmentType.Appearance,
            Slot = EquipmentSlot.Appearance,
            RequiredGender = 0,
            BodyScale = new Vector3(1.12f, 1.04f, 1.12f),
            Description = "整套外观：玄铁重铠，身披重甲格外魁梧。仅改变角色外形，不提供战斗属性。",
            Quality = 4,
            ItemLevel = 1
        };

        /// <summary>女性外观「流云霓裳」，规则同 <see cref="AppearanceXuanmo"/>。</summary>
        public static readonly EquipmentData AppearanceLiuyun = new EquipmentData
        {
            Id = 91003,
            Name = "流云霓裳",
            IconPath = "Content/Icons/Equipment/DefaultBody.flax",
            Type = EquipmentType.Appearance,
            Slot = EquipmentSlot.Appearance,
            RequiredGender = 1,
            BodyScale = new Vector3(0.95f, 0.98f, 0.95f),
            Description = "整套外观：流云霓裳，衣袂随身形轻展。仅改变角色外形，不提供战斗属性。",
            Quality = 2,
            ItemLevel = 1
        };

        /// <summary>女性外观「素雪罗裙」：略高挑的裙装轮廓。</summary>
        public static readonly EquipmentData AppearanceSuxue = new EquipmentData
        {
            Id = 91004,
            Name = "素雪罗裙",
            IconPath = "Content/Icons/Equipment/DefaultBody.flax",
            Type = EquipmentType.Appearance,
            Slot = EquipmentSlot.Appearance,
            RequiredGender = 1,
            BodyScale = new Vector3(1.06f, 1.03f, 1.06f),
            Description = "整套外观：素雪罗裙，身形高挑。仅改变角色外形，不提供战斗属性。",
            Quality = 4,
            ItemLevel = 1
        };

        /// <summary>所有外观装备（性别过滤由调用方按 <see cref="EquipmentData.RequiredGender"/> 处理）。</summary>
        private static readonly EquipmentData[] AppearanceEquipments =
        {
            AppearanceXuanmo, AppearanceXuantie, AppearanceLiuyun, AppearanceSuxue
        };

        /// <summary>
        /// 获取指定性别可用的外观装备。<paramref name="gender"/> 为 -1 时返回全部。
        /// </summary>
        public static List<EquipmentData> GetAppearanceEquipments(int gender = -1)
        {
            var result = new List<EquipmentData>();
            foreach (var item in AppearanceEquipments)
            {
                if (gender >= 0 && item.RequiredGender >= 0 && item.RequiredGender != gender)
                    continue;
                result.Add(item);
            }
            return result;
        }

        /// <summary>
        /// 根据装备ID获取装备数据
        /// </summary>
        /// <param name="id">装备ID</param>
        /// <returns>装备数据，未找到则返回 null</returns>
        public static EquipmentData GetEquipment(int id)
        {
            return id switch
            {
                10001 => DefaultBody,
                10002 => DefaultNecklace,
                10003 => DefaultShoulderGuard,
                10004 => DefaultCloak,
                10005 => DefaultBelt,
                10006 => DefaultLeggings,
                10007 => DefaultShoes,
                10008 => DefaultDagger,
                10009 => DefaultRightRing,
                10010 => DefaultLeftRing,
                10011 => DefaultRightWrist,
                10012 => DefaultLeftWrist,
                10013 => DefaultMask,
                2001 => SmallClothBag,
                2002 => MediumLeatherBag,
                2003 => LargeSilkBag,
                2004 => HugeDragonBag,
                20001 => DefaultLongsword,
                30001 => DefaultHeadScarf,
                91001 => AppearanceXuanmo,
                91002 => AppearanceXuantie,
                91003 => AppearanceLiuyun,
                91004 => AppearanceSuxue,
                _ => null
            };
        }

        /// <summary>
        /// 按槽位解析"穿在身上的装备"对应的外观数据：已知装备直接返回；10101..10180 等
        /// 服务端新装备号段未在本地硬编码表登记时，按槽位映射到首版护甲模型，保证 3D 换装
        /// 不依赖逐件补表即可生效。
        /// </summary>
        /// <summary>
        /// 按槽位给出"没有正式美术资产时"的程序化外观挂载定义（首版占位外观，覆盖头/衣之外的全部战斗槽：
        /// 链/肩/面/披/腰/腿/脚/主手/副手/双腕/双戒；头与衣仍走蒙皮模型）。
        /// 未配置的槽（外观槽等）返回空数组，调用方安全跳过。
        /// </summary>
        public static EquipAttachmentSpec[] GetAttachmentSpecs(EquipmentSlot slot)
        {
            switch (slot)
            {
                case EquipmentSlot.Neck:
                    return new[] { ActorSpec("neck_01", EquipProcShape.Necklace, new Vector3(0f, -6.5f, 1.5f)) };
                case EquipmentSlot.Shoulder:
                    return new[] { ActorSpec("spine_05", EquipProcShape.ShoulderPads, new Vector3(0f, 10.5f, 0f)) };
                case EquipmentSlot.Back:
                    return new[] { ActorSpec("spine_04", EquipProcShape.Cloak, new Vector3(0f, 2f, -11.5f)) };
                case EquipmentSlot.Waist:
                    return new[] { ActorSpec("spine_03", EquipProcShape.Belt, new Vector3(0f, -3f, 0f)) };
                case EquipmentSlot.Legs:
                    return new[] { ActorSpec("pelvis", EquipProcShape.Leggings, new Vector3(0f, -12f, 0f)) };
                case EquipmentSlot.Feet:
                    return new[]
                    {
                        BoneSpec("foot_l", EquipProcShape.Boots, Vector3.Zero),
                        BoneSpec("foot_r", EquipProcShape.Boots, Vector3.Zero),
                    };
                case EquipmentSlot.RightHand:
                    return new[] { ActorSpec("hand_r", EquipProcShape.Sword, new Vector3(0f, -2f, 5f)) };
                case EquipmentSlot.LeftHand:
                    return new[] { ActorSpec("hand_l", EquipProcShape.Shield, new Vector3(0f, 2f, 8f)) };
                case EquipmentSlot.RightRing:
                    return new[] { BoneSpec("hand_r", EquipProcShape.Ring, new Vector3(10f, 0f, 0f)) };
                case EquipmentSlot.LeftRing:
                    return new[] { BoneSpec("hand_l", EquipProcShape.Ring, new Vector3(10f, 0f, 0f)) };
                case EquipmentSlot.RightWrist:
                    return new[] { BoneSpec("lowerarm_r", EquipProcShape.Bracer, new Vector3(6f, 0f, 0f)) };
                case EquipmentSlot.LeftWrist:
                    return new[] { BoneSpec("lowerarm_l", EquipProcShape.Bracer, new Vector3(6f, 0f, 0f)) };
                case EquipmentSlot.Face:
                    return new[] { ActorSpec("head", EquipProcShape.FaceMask, new Vector3(0f, 8f, 10.5f)) };
                default:
                    return Array.Empty<EquipAttachmentSpec>();
            }
        }

        private static EquipAttachmentSpec ActorSpec(string bone, EquipProcShape shape, Vector3 actorOffset)
        {
            return new EquipAttachmentSpec
            {
                Shape = shape,
                BoneName = bone,
                Space = EquipAttachSpace.Actor,
                Offset = actorOffset,
            };
        }

        private static EquipAttachmentSpec BoneSpec(string bone, EquipProcShape shape, Vector3 boneLocalOffset)
        {
            return new EquipAttachmentSpec
            {
                Shape = shape,
                BoneName = bone,
                Space = EquipAttachSpace.BoneLocal,
                Offset = boneLocalOffset,
            };
        }

        public static EquipmentData ResolveEquippedVisual(int equipmentId, EquipmentSlot slot)
        {
            if (equipmentId <= 0) return null;

            var known = GetEquipment(equipmentId);
            if (known != null)
            {
                // 已知装备若槽位不符，仍以调用方槽位为准决定是否有挂载模型（例如 30001 是 Head）。
                // 武器类若物品内容表里有 modelPath（如 10016 龙泉 → normalSword），按模型路径挂静态网格。
                return ApplyItemModelPath(known, slot);
            }

            // 套装「五行朝元」10201..10215：模板号与槽位号一一对应（10201=Head .. 10215=Face）。
            // 外观使用仓库里带贴图的 IdaFaber 护甲蒙皮模型（逐槽部件配方见 GetWuxingSetPieces），
            // 身体槽不再整模替换成士兵工装，而是保留基础身体 + 叠穿胸甲等蒙皮件。
            if (equipmentId >= WuxingSetFirstTemplateId && equipmentId <= WuxingSetLastTemplateId
                && (int)slot == equipmentId - WuxingSetFirstTemplateId)
            {
                return BuildWuxingSetData(equipmentId, slot);
            }

            // 未登记的武器：物品内容表有 modelPath 时直接按带贴图的静态网格挂载。
            if (slot == EquipmentSlot.RightHand || slot == EquipmentSlot.LeftHand)
            {
                var weaponModel = GetItemModelPath(equipmentId);
                if (!string.IsNullOrEmpty(weaponModel))
                {
                    var weaponData = new EquipmentData
                    {
                        Id = equipmentId,
                        Name = "装备#" + equipmentId,
                        Type = EquipmentType.Weapon,
                        Slot = slot,
                        StaticMeshPath = weaponModel,
                    };
                    ApplyWeaponAttachment(weaponData, slot);
                    return weaponData;
                }
            }

            if (slot == EquipmentSlot.Body)
            {
                return new EquipmentData
                {
                    Id = equipmentId,
                    Name = "装备#" + equipmentId,
                    Type = EquipmentType.Body,
                    Slot = EquipmentSlot.Body,
                    BodyModelPath = EquipOutfitModelPath,
                    BodyScale = EquipOutfitScale,
                };
            }

            if (slot == EquipmentSlot.Head)
            {
                return new EquipmentData
                {
                    Id = equipmentId,
                    Name = "装备#" + equipmentId,
                    Type = EquipmentType.Accessory,
                    Slot = EquipmentSlot.Head,
                    AttachedSkinnedModelPath = EquipHelmetModelPath,
                    AttachmentBoneName = "head",
                };
            }

            return null;
        }

        // ====================================================================
        // 套装「五行朝元」：带贴图的 3D 护甲模型（IdaFaber Advanced 男款）
        // ====================================================================

        public const int WuxingSetFirstTemplateId = 10201;
        public const int WuxingSetLastTemplateId = 10215;

        /// <summary>套装护甲贴图材质（BaseColorTex ← T_AM_Advanced_Clothes_BaseColor_01）。</summary>
        public const string WuxingArmorMaterialPath = "Content/Models/Items/Equipments/WuxingChaoyuan/M_WuxingArmor.flax";

        // 副手盾 / 戒指 / 面饰：自己建模 + 贴图的小件（GLB 导入，材质 BaseColorTex）。
        public const string WuxingAccessoryDir = "Content/Models/Items/Equipments/WuxingChaoyuan/";
        public const string WuxingShieldModelPath = WuxingAccessoryDir + "Models/shield.flax";
        public const string WuxingShieldMaterialPath = WuxingAccessoryDir + "M_WuxingShield.flax";
        public const string WuxingRingModelPath = WuxingAccessoryDir + "Models/ring.flax";
        public const string WuxingRingMaterialPath = WuxingAccessoryDir + "M_WuxingRing.flax";
        public const string WuxingFaceMaskModelPath = WuxingAccessoryDir + "Models/facemask.flax";
        public const string WuxingFaceMaskMaterialPath = WuxingAccessoryDir + "M_WuxingFaceMask.flax";

        // ------------------------------------------------------------------
        // 武器静态网格挂载参数（骨骼本地；按主骨架绑定姿势的手骨坐标系推导）
        //
        // 手骨坐标语义（bodyShape 等 MetaHuman 身体，由绑定姿势手指骨位置实测）：
        //   hand_r（右手）：+X 指向肘（-X 指向手指）、-Y 掌心外法线、-Z 指向拇指侧（pinky→index）。
        //   hand_l（左手）：+X 指向手指、-Y 掌心外法线、+Z 指向拇指侧（pinky→index）。
        //
        // 剑 normalSword（包围盒 y∈[-50,50]，全长 100cm）：刀身 +Y、刀宽 +X、刀面法线 +Z。
        //   按实机预览截图量取：剑首 y∈[-50,-35.5]、蓝色握柄 y∈[-35.5,-21.5]（中心约 y=-28.5）、
        //   护手 y∈[-21.5,0]、刀身 y∈[0,50]。
        //   → 刀身对拇指侧（握柄轴）、刀面对掌心外法线、刀宽对指/腕方向；
        //     偏移把握柄中心（模型 y=-28.5）放到掌心（骨本地 (-7.5, -1.5, 0)，略出掌心 1.5cm 防穿模）。
        //     注意：模型 +Y 映射到骨本地 -Z，所以偏移 z 取握柄中心 y 的负值（-28.5）。
        // 盾 shield：盾面法线 +Z、盾高 +Y、盾宽 +X；缩放 0.01 后几何中心在模型 (0, 0, -7.9)cm。
        //   → 盾面对掌心外法线、盾高对小臂方向（-X）、盾宽对拇指侧（+Z）；
        //     偏移让盾背贴在左掌外侧（盾背 z=-13cm 映射到骨本地 Y=-1cm）。
        // ------------------------------------------------------------------
        public static readonly Quaternion SwordHandAttachmentRotation = new Quaternion(0f, 0.70710678f, -0.70710678f, 0f);
        public static readonly Vector3 SwordHandAttachmentOffset = new Vector3(-7.5f, -1.5f, -28.5f);
        public static readonly Quaternion ShieldHandAttachmentRotation = new Quaternion(0.5f, -0.5f, 0.5f, 0.5f);
        public static readonly Vector3 ShieldHandAttachmentOffset = new Vector3(7.5f, -14f, 0f);

        /// <summary>
        /// 按武器模型路径套用统一的骨骼 / 旋转 / 偏移 / 缩放（剑 = 右手握柄、盾 = 左手盾面）。
        /// </summary>
        public static void ApplyWeaponAttachment(EquipmentData data, EquipmentSlot slot)
        {
            if (data == null || string.IsNullOrEmpty(data.StaticMeshPath)) return;
            bool isShield = data.StaticMeshPath.IndexOf("shield", StringComparison.OrdinalIgnoreCase) >= 0;
            data.AttachmentBoneName = slot == EquipmentSlot.RightHand ? "hand_r" : "hand_l";
            if (isShield)
            {
                data.AttachmentRotation = ShieldHandAttachmentRotation;
                data.AttachmentOffset = ShieldHandAttachmentOffset;
                // GLB 按米导入后编辑器会换算成厘米，这里统一缩回 0.01（1 米 = 100 厘米）。
                data.AttachmentScale = new Vector3(0.01f);
            }
            else
            {
                data.AttachmentRotation = SwordHandAttachmentRotation;
                data.AttachmentOffset = SwordHandAttachmentOffset;
                data.AttachmentScale = Vector3.One;
            }
        }

        private const string WuxingArmorDir = "Content/UEImported/IdaFaber/Meshes/Boy/Separated/";
        private const string WuxingMeshDir = "Content/UEImported/IdaFaber/Meshes/";

        private static readonly Dictionary<string, MaterialBase> MaterialByPathCache =
            new Dictionary<string, MaterialBase>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Model> StaticModelByPathCache =
            new Dictionary<string, Model>(StringComparer.OrdinalIgnoreCase);

        /// <summary>按路径加载（缓存）材质；失败返回 null。</summary>
        public static MaterialBase GetMaterialByPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (MaterialByPathCache.TryGetValue(path, out var cached) && cached != null && cached.IsLoaded)
                return cached;
            var asset = Content.Load<MaterialBase>(MetaHuman.Runtime.MetaHumanAssetUtil.ResolveProjectPath(path), 10000.0);
            if (asset == null)
            {
                Debug.LogError($"[EquipmentDatabase] 材质加载失败: {path}");
                return null;
            }
            MaterialByPathCache[path] = asset;
            return asset;
        }

        /// <summary>
        /// 非阻塞请求材质：已缓存则复用同一句柄，未缓存则发起异步加载并立即返回。
        /// 预览换装路径用它替代 <see cref="GetMaterialByPath"/>，避免首次加载时把主线程钉住。
        /// </summary>
        public static MaterialBase RequestMaterialByPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (MaterialByPathCache.TryGetValue(path, out var cached) && cached != null && !cached.LastLoadFailed)
                return cached;
            try
            {
                var asset = Content.LoadAsync<MaterialBase>(MetaHuman.Runtime.MetaHumanAssetUtil.ResolveProjectPath(path));
                if (asset == null) return null;
                MaterialByPathCache[path] = asset;
                return asset;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[EquipmentDatabase] 材质请求失败: {path} ({ex.Message})");
                return null;
            }
        }

        /// <summary>
        /// 给武器类装备补上物品内容表里的模型路径（表里 modelPath 非空时才补），
        /// 并把挂载骨骼统一成角色骨架名（hand_r/hand_l）。
        /// </summary>
        public static EquipmentData ApplyItemModelPath(EquipmentData data, EquipmentSlot slot)
        {
            if (data == null || data.Id <= 0) return data;
            if (slot != EquipmentSlot.RightHand && slot != EquipmentSlot.LeftHand) return data;
            if (string.IsNullOrEmpty(data.StaticMeshPath))
            {
                var path = GetItemModelPath(data.Id);
                if (!string.IsNullOrEmpty(path)) data.StaticMeshPath = path;
            }
            if (!string.IsNullOrEmpty(data.StaticMeshPath))
            {
                ApplyWeaponAttachment(data, slot);
            }
            return data;
        }

        private static Dictionary<int, string> _itemModelPathById;

        /// <summary>
        /// 物品内容表（<c>Data/Items/client_items.json</c>）里的模型路径：templateId → modelPath。
        /// 只读一次；表缺失或解析失败时返回空表（外观退回硬编码表）。
        /// </summary>
        public static string GetItemModelPath(int templateId)
        {
            if (_itemModelPathById == null)
            {
                _itemModelPathById = new Dictionary<int, string>();
                try
                {
                    var file = System.IO.Path.Combine(Globals.ProjectFolder, "Data", "Items", "client_items.json");
                    if (System.IO.File.Exists(file))
                    {
                        using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(file));
                        // 导出表根节点是对象（clientKeys/itemCount/items），兼容直接是数组的旧格式。
                        var root = doc.RootElement;
                        if (root.ValueKind == System.Text.Json.JsonValueKind.Object
                            && root.TryGetProperty("items", out var itemsEl))
                            root = itemsEl;
                        if (root.ValueKind == System.Text.Json.JsonValueKind.Array)
                        {
                            foreach (var el in root.EnumerateArray())
                            {
                                if (!el.TryGetProperty("templateId", out var idEl) || !el.TryGetProperty("modelPath", out var pathEl)) continue;
                                if (!idEl.TryGetInt32(out int id)) continue;
                                var path = pathEl.GetString();
                                if (string.IsNullOrWhiteSpace(path)) continue;
                                path = path.Replace('\\', '/').TrimStart('/');
                                _itemModelPathById[id] = path;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[EquipmentDatabase] 读取 client_items.json 模型路径失败: " + ex.Message);
                }
            }
            return _itemModelPathById.TryGetValue(templateId, out var found) ? found : null;
        }

        /// <summary>按路径加载（缓存）静态网格模型；失败返回 null。</summary>
        public static Model GetStaticModelByPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (StaticModelByPathCache.TryGetValue(path, out var cached) && cached != null && cached.IsLoaded)
                return cached;
            var full = MetaHuman.Runtime.MetaHumanAssetUtil.ResolveProjectPath(path);
            Model asset = null;
            try
            {
                asset = Content.Load<Model>(full, 10000.0);
                if (asset == null || !asset.IsLoaded)
                {
                    var async = Content.LoadAsync<Model>(full);
                    if (async != null && async.WaitForLoaded(10000.0) && async.IsLoaded) asset = async;
                }
            }
            catch (Exception ex)
            {
            }
            if (asset == null || !asset.IsLoaded)
            {
                Debug.LogError($"[EquipmentDatabase] 静态模型加载失败: {path}");
                return null;
            }
            StaticModelByPathCache[path] = asset;
            return asset;
        }

        /// <summary>
        /// 非阻塞请求静态网格模型：已缓存则复用同一句柄，未缓存则发起异步加载并立即返回。
        /// 预览换装路径用它替代会 <c>WaitForLoaded</c> 最长 10~20 秒的
        /// <see cref="GetStaticModelByPath"/>，避免切换角色佩戴不同武器时卡顿。
        /// </summary>
        public static Model RequestStaticModelByPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (StaticModelByPathCache.TryGetValue(path, out var cached) && cached != null && !cached.LastLoadFailed)
                return cached;
            try
            {
                var asset = Content.LoadAsync<Model>(MetaHuman.Runtime.MetaHumanAssetUtil.ResolveProjectPath(path));
                if (asset == null) return null;
                StaticModelByPathCache[path] = asset;
                return asset;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[EquipmentDatabase] 静态模型请求失败: {path} ({ex.Message})");
                return null;
            }
        }

        /// <summary>槽位对应的套装护甲蒙皮件配方（每槽可多件叠加；无外观的槽返回空数组）。</summary>
        public static SkinnedEquipPiece[] GetWuxingSetPieces(EquipmentSlot slot)
        {
            switch (slot)
            {
                case EquipmentSlot.Neck:
                    return new[] { Piece(WuxingArmorDir + "SK_MMO_AC_M_COLLAR.flax") };
                case EquipmentSlot.Shoulder:
                    return new[] { Piece(WuxingArmorDir + "SK_MMO_AC_M_SHOURLDERPADS.flax") };
                case EquipmentSlot.Back:
                    return new[]
                    {
                        Piece(WuxingArmorDir + "SK_MMO_AC_M_CLOAK_L.flax"),
                        Piece(WuxingArmorDir + "SK_MMO_AC_M_CLOAK_R.flax"),
                    };
                case EquipmentSlot.Body:
                    return new[]
                    {
                        Piece(WuxingArmorDir + "SK_MMO_AC_M_CHESTPLATE.flax"),
                        Piece(WuxingArmorDir + "SK_MMO_AC_M_SHIRT.flax"),
                    };
                case EquipmentSlot.Waist:
                    return new[]
                    {
                        Piece(WuxingArmorDir + "SK_MMO_AC_M_BELT.flax"),
                        Piece(WuxingArmorDir + "SK_MMO_AC_M_BELT_ACS_01.flax"),
                        Piece(WuxingArmorDir + "SK_MMO_AC_M_BELT_ACS_02.flax"),
                    };
                case EquipmentSlot.Legs:
                    return new[]
                    {
                        Piece(WuxingArmorDir + "SK_MMO_AC_M_PANTS.flax"),
                        Piece(WuxingArmorDir + "SK_MMO_AC_M_CHAPS.flax"),
                        Piece(WuxingArmorDir + "SK_MMO_AC_M_KNEEARMOR.flax"),
                        Piece(WuxingArmorDir + "SK_MMO_AC_M_CLOTH.flax"),
                    };
                case EquipmentSlot.Feet:
                    return new[] { Piece(WuxingArmorDir + "SK_MMO_AC_M_SHOES.flax") };
                case EquipmentSlot.LeftHand:
                    // 副手玄盾走静态网格（BuildWuxingSetData 里直接给 StaticMeshPath）。
                    return Array.Empty<SkinnedEquipPiece>();
                case EquipmentSlot.RightWrist:
                    return new[] { Piece(WuxingArmorDir + "SK_MMO_AC_M_WRAPS.flax") };
                case EquipmentSlot.LeftWrist:
                    return new[] { Piece(WuxingArmorDir + "SK_MMO_AC_M_GLOVES.flax") };
                default:
                    return Array.Empty<SkinnedEquipPiece>();
            }
        }

        private static SkinnedEquipPiece Piece(string path, string rigidBone = null, Vector3? fitScale = null)
        {
            return new SkinnedEquipPiece { ModelPath = path, RigidBone = rigidBone, FitScale = fitScale ?? Vector3.One };
        }

        /// <summary>
        /// 五行朝元发型件贴合缩放（主 head 骨局部轴：X=上下、Y=前后、Z=左右）。
        /// IdaFaber 头部比 bodyShape 身体头窄（x -7.0..12.8 / z ±8.6 vs 身体 x -7.7..14.3 / z ±9.3），
        /// 只对齐 head 骨后刘海/发顶整体嵌进头皮；1.10 等比仍只留 ~1cm 余量、观感偏紧。
        /// 现在上下 1.12、前后 1.26、左右 1.16：发壳前缘外扩约 2.3~3.9cm、侧向约 1.5~5.0cm
        /// （y168 前向 +2.5 / y171 侧向 +2.2 / y174 顶侧 +1.5），发顶约 180.2 高出颅顶 ~3.8cm；
        /// 前后向单独加厚而不大幅撑宽，避免两侧鬓发被甩离脸颊，同时不拉长马尾（下沿约 76.9）。
        /// </summary>
        public static readonly Vector3 WuxingHairFitScale = new Vector3(1.12f, 1.26f, 1.16f);

        private static EquipmentData BuildWuxingSetData(int equipmentId, EquipmentSlot slot)
        {
            var pieces = GetWuxingSetPieces(slot);
            var data = new EquipmentData
            {
                Id = equipmentId,
                Name = "五行朝元·" + slot,
                Slot = slot,
                Quality = 2,
                ItemLevel = 30,
                SkinnedMaterialPath = WuxingArmorMaterialPath,
            };
            if (slot == EquipmentSlot.Head)
            {
                // 头部：套装同系发型（带贴图蒙皮件），不再叠戴士兵头盔。
                data.Type = EquipmentType.Accessory;
                data.SkinnedPieces = new[]
                {
                    Piece(WuxingArmorDir + "SK_MMO_AC_M_HAIR_02.flax", null, WuxingHairFitScale),
                    Piece(WuxingArmorDir + "SK_MMO_AC_M_HAIR_02_BANGS.flax", null, WuxingHairFitScale),
                };
            }
            else if (slot == EquipmentSlot.Body)
            {
                data.Type = EquipmentType.Body;
                data.SkinnedPieces = pieces;
            }
            else if (slot == EquipmentSlot.RightHand)
            {
                // 主手：带贴图的 normalSword 静态剑模型（BaseColor/Normal/Emission 三张贴图）。
                data.Type = EquipmentType.Weapon;
                data.StaticMeshPath = "Content/Models/Items/Swords/normalSword.flax";
                ApplyWeaponAttachment(data, slot);
            }
            else if (slot == EquipmentSlot.LeftHand)
            {
                // 副手：玄盾（自建 GLB + 贴图）。盾面法线为模型 +Z，贴着左掌外侧。
                data.Type = EquipmentType.Weapon;
                data.StaticMeshPath = WuxingShieldModelPath;
                data.StaticMaterialPath = WuxingShieldMaterialPath;
                ApplyWeaponAttachment(data, slot);
            }
            else if (slot == EquipmentSlot.RightRing || slot == EquipmentSlot.LeftRing)
            {
                // 戒指：小圆环，套在手指根（骨本地 +X 方向偏移，与旧占位件同一挂法）。
                data.Type = EquipmentType.Accessory;
                data.StaticMeshPath = WuxingRingModelPath;
                data.StaticMaterialPath = WuxingRingMaterialPath;
                data.AttachmentBoneName = slot == EquipmentSlot.RightRing ? "hand_r" : "hand_l";
                data.AttachmentOffset = new Vector3(10f, 0f, 0f);
                data.AttachmentScale = new Vector3(0.01f);
                // 环孔轴为模型 +Y，手指方向是骨 +X：绕 Z 转 90° 把孔轴对上手指。
                data.AttachmentRotation = Quaternion.RotationZ(90f);
            }
            else if (slot == EquipmentSlot.Face)
            {
                // 面饰：贴脸半面护罩。网格顶点自带 (0,6,~8)cm 的前/上偏移，按角色空间建模。
                // 必须走 Actor 空间解算抵消 head 骨骼朝向，否则网格前方会被头骨本地轴转到侧面（右耳）——
                // 与程序化面具 GetAttachmentSpecs(Face) 走 EquipAttachSpace.Actor 是同一口径。
                // 另外 facemask.flax 由 OBJ 导入时 Z 轴翻转（包围盒 z∈[-11.1,-4.7]cm，面朝 -Z），
                // 而程序化面具面朝 +Z；用绕 Y 180° 把 -Z 前方翻回 +Z，最终才对齐角色前方。
                data.Type = EquipmentType.Accessory;
                data.StaticMeshPath = WuxingFaceMaskModelPath;
                data.StaticMaterialPath = WuxingFaceMaskMaterialPath;
                data.AttachmentBoneName = "head";
                data.AttachmentScale = new Vector3(0.01f);
                data.AttachmentOffset = new Vector3(0f, 0f, 0f);
                data.AttachmentSpace = EquipAttachSpace.Actor;
                data.AttachmentRotation = new Quaternion(0f, 1f, 0f, 0f); // 绕 Y 180°：网格 -Z → +Z
            }
            else
            {
                data.Type = (slot == EquipmentSlot.LeftHand) ? EquipmentType.Weapon : EquipmentType.Accessory;
                data.SkinnedPieces = pieces;
            }
            return data;
        }

        /// <summary>在 SkinnedModel 节点里按名字（忽略大小写）查找真实节点名；不存在返回 null。</summary>
        public static string FindSkinnedNodeName(SkinnedModel model, string candidate)
        {
            var nodes = model?.Nodes;
            if (nodes == null || string.IsNullOrEmpty(candidate)) return null;
            for (int i = 0; i < nodes.Length; i++)
            {
                if (string.Equals(nodes[i].Name, candidate, StringComparison.OrdinalIgnoreCase))
                    return nodes[i].Name;
            }
            return null;
        }

        /// <summary>
        /// 按"颈到头的绑定段长度"比计算主身体与头部护甲模型的骨架缩放比：
        /// bodyShape 高约 175cm、Soldier 护甲模型约 199cm，直接复用主模型缩放会让头盔偏大。
        /// </summary>
        public static float ComputeNeckHeadScaleRatio(SkinnedModel mainModel, SkinnedModel helmetModel)
        {
            if (!TryGetBindNodeTransformation(mainModel, "neck_01", out var mainNeckM) ||
                !TryGetBindNodeTransformation(mainModel, "head", out var mainHeadM) ||
                !TryGetBindNodeTransformation(helmetModel, "neck_01", out var helmNeckM) ||
                !TryGetBindNodeTransformation(helmetModel, "head", out var helmHeadM))
                return 1f;

            float mainLen = (mainHeadM.TranslationVector - mainNeckM.TranslationVector).Length;
            float helmLen = (helmHeadM.TranslationVector - helmNeckM.TranslationVector).Length;
            if (mainLen < 0.001f || helmLen < 0.001f) return 1f;
            float ratio = mainLen / helmLen;
            return ratio > 0.5f && ratio < 1.5f ? ratio : 1f;
        }

        /// <summary>
        /// 按父链累加绑定姿势局部变换，得到骨骼在模型空间中的绑定矩阵。
        /// 与引擎 <c>PreInitSkinningData</c> 的合成顺序一致：<c>pose[node] = local[node] * pose[parent]</c>。
        /// </summary>
        public static bool TryGetBindNodeTransformation(SkinnedModel model, string boneName, out Matrix transform)
        {
            transform = Matrix.Identity;
            var nodes = model?.Nodes;
            if (nodes == null || nodes.Length == 0 || string.IsNullOrEmpty(boneName)) return false;

            int index = -1;
            for (int i = 0; i < nodes.Length; i++)
            {
                if (string.Equals(nodes[i].Name, boneName, StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                    break;
                }
            }
            if (index < 0) return false;

            Matrix result = Matrix.Identity;
            int guard = 0;
            while (index >= 0 && index < nodes.Length && guard++ < nodes.Length)
            {
                Matrix local = nodes[index].LocalTransform.GetWorld();
                result = result * local;
                index = nodes[index].ParentIndex;
            }
            if (!float.IsFinite(result.M11) || !float.IsFinite(result.TranslationVector.X))
                return false;
            transform = result;
            return true;
        }

        /// <summary>
        /// 获取所有装备数据
        /// </summary>
        /// <returns>所有装备列表</returns>
        public static List<EquipmentData> GetAllEquipments()
        {
            return new List<EquipmentData>
            {
                DefaultBody,
                DefaultNecklace,
                DefaultShoulderGuard,
                DefaultCloak,
                DefaultBelt,
                DefaultLeggings,
                DefaultShoes,
                DefaultDagger,
                DefaultRightRing,
                DefaultLeftRing,
                DefaultRightWrist,
                DefaultLeftWrist,
                DefaultMask,
                DefaultLongsword,
                DefaultHeadScarf,
                SmallClothBag,
                MediumLeatherBag,
                LargeSilkBag,
                HugeDragonBag,
                AppearanceXuanmo,
                AppearanceXuantie,
                AppearanceLiuyun,
                AppearanceSuxue
            };
        }

        /// <summary>
        /// 根据装备槽位获取装备数据
        /// </summary>
        /// <param name="slot">装备槽位</param>
        /// <returns>该槽位下的装备列表</returns>
        public static List<EquipmentData> GetEquipmentsBySlot(EquipmentSlot slot)
        {
            return GetAllEquipments().Where(e => e.Slot == slot).ToList();
        }
    }
}
