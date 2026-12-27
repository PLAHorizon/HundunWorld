using FlaxEngine;

namespace HundunWorld.Game.Equipment
{
    /// <summary>
    /// 装备类型
    /// </summary>
    public enum EquipmentType
    {
        /// <summary>身体装备</summary>
        Body,

        /// <summary>配饰</summary>
        Accessory,

        /// <summary>武器</summary>
        Weapon,

        /// <summary>背包，用于扩展背包格子数</summary>
        Bag,

        /// <summary>外观装备：不提供战斗属性，只改变角色整体外形</summary>
        Appearance
    }

    /// <summary>
    /// 装备槽位
    /// </summary>
    /// <summary>一件跟随角色骨架的蒙皮装备件定义。</summary>
    public sealed class SkinnedEquipPiece
    {
        /// <summary>SkinnedModel 资产路径（相对项目 Content）。</summary>
        public string ModelPath;

        /// <summary>
        /// 刚性跟随骨骼名（null = 按同名骨骼逐骨蒙皮复制主角色姿态）。
        /// 非空时整件模型按该骨骼的绑定→当前姿态刚性跟随（用于武器/手持物等非角色骨架蒙皮件）。
        /// </summary>
        public string RigidBone;

        /// <summary>刚性模式下相对骨骼绑定位置的角色轴偏移（cm）。</summary>
        public Vector3 Offset = Vector3.Zero;

        /// <summary>刚性模式下相对骨骼绑定位置的角色轴旋转。</summary>
        public Quaternion Rotation = Quaternion.Identity;

        /// <summary>
        /// 贴合缩放（默认 1 = 不缩放）。非刚性件围绕所映射主骨原点按主骨局部轴缩放，用于头发等
        /// 贴体装饰补偿装备骨架与主身体骨架的尺寸差（避免发丝埋进头皮）。
        /// </summary>
        public Vector3 FitScale = Vector3.One;

        /// <summary>件专属材质路径（null 用 <see cref="EquipmentData.SkinnedMaterialPath"/>）。</summary>
        public string MaterialPath;
    }

    public enum EquipmentSlot
    {
        /// <summary>头部</summary>
        Head,

        /// <summary>颈部</summary>
        Neck,

        /// <summary>肩部</summary>
        Shoulder,

        /// <summary>背部</summary>
        Back,

        /// <summary>身体</summary>
        Body,

        /// <summary>腰部</summary>
        Waist,

        /// <summary>腿部</summary>
        Legs,

        /// <summary>脚部</summary>
        Feet,

        /// <summary>右手</summary>
        RightHand,

        /// <summary>左手</summary>
        LeftHand,

        /// <summary>右戒指</summary>
        RightRing,

        /// <summary>左戒指</summary>
        LeftRing,

        /// <summary>右手腕</summary>
        RightWrist,

        /// <summary>左手腕</summary>
        LeftWrist,

        /// <summary>面部</summary>
        Face,

        /// <summary>外观：独立于战斗装备的整体外形层</summary>
        Appearance
    }

    /// <summary>
    /// 装备/配饰/武器数据模型
    /// </summary>
    public class EquipmentData
    {
        /// <summary>装备ID</summary>
        public int Id;

        /// <summary>装备名称</summary>
        public string Name;

        /// <summary>图标路径</summary>
        public string IconPath;

        /// <summary>装备类型</summary>
        public EquipmentType Type;

        /// <summary>装备槽位</summary>
        public EquipmentSlot Slot;

        /// <summary>身体装备模型（身体装备用）</summary>
        public SkinnedModel BodyModel;

        /// <summary>覆盖材质（仅切换材质时用）</summary>
        public MaterialBase OverrideMaterial;

        /// <summary>静态网格模型资产（配饰/武器用）</summary>
        public Model StaticMesh;

        /// <summary>物品预制体（配饰/武器用，优先于 StaticMesh）</summary>
        public Prefab ItemPrefab;

        /// <summary>
        /// 跟随角色骨骼的蒙皮模型路径（如头盔）。与 <see cref="StaticMesh"/> 不同，
        /// 这类模型自身带骨骼（头/颈），由 <c>CharacterEquipmentManager</c> 创建子 AnimatedModel
        /// 并逐帧同步主角色骨骼变换，保证低头/转身时装备跟着动。
        /// </summary>
        public string AttachedSkinnedModelPath;

        /// <summary>
        /// 跟随角色骨架的蒙皮装备件清单（如整套护甲的胸甲/护肩/披风等）。
        /// 每件创建独立 AnimatedModel，逐帧把主角色骨骼姿态按同名骨骼复制过去，
        /// 模型自带贴图材质（见 <see cref="SkinnedMaterialPath"/>）。
        /// </summary>
        public SkinnedEquipPiece[] SkinnedPieces;

        /// <summary>蒙皮装备件默认使用的材质路径（件自身未指定时）。</summary>
        public string SkinnedMaterialPath;

        /// <summary>静态网格模型路径（配饰/武器用，优先于程序化外观；延迟加载）。</summary>
        public string StaticMeshPath;

        /// <summary>静态网格（<see cref="StaticMeshPath"/>）的材质路径；空则用模型资产自带材质。</summary>
        public string StaticMaterialPath;

        /// <summary>挂载骨骼名，如 "RightHand"、"Head"</summary>
        public string AttachmentBoneName;

        /// <summary>挂载位置偏移</summary>
        public Vector3 AttachmentOffset = Vector3.Zero;

        /// <summary>挂载旋转偏移</summary>
        public Quaternion AttachmentRotation = Quaternion.Identity;

        /// <summary>挂载缩放</summary>
        public Vector3 AttachmentScale = Vector3.One;

        /// <summary>
        /// 静态网格挂点的坐标空间。
        /// <para>
        /// BoneLocal（默认）：偏移/旋转直接按骨骼本地轴解释，跟随骨骼朝向（剑/盾/戒指等按骨本地建模的件）。
        /// Actor：偏移/旋转按角色轴解释，挂载时按当前骨架绑定姿态反算到骨骼本地，
        ///        从而抵消挂载骨骼自身的朝向 —— 用于「按角色空间摆好」的网格（如面饰 facemask.flax，
        ///        顶点自带 (0,6,~8)cm 的前/上偏移、面朝 +Z），否则会被头骨本地轴转到侧面（右耳）。
        /// </para>
        /// </summary>
        public EquipAttachSpace AttachmentSpace = EquipAttachSpace.BoneLocal;

        /// <summary>
        /// 装备描述。
        /// <para>
        /// E5 去数值化：本表只承载表现资产（模型/挂点/外观/名称/品质显示），
        /// 战斗数值（攻击/防御/五行/门槛）唯一来源为服务端权威汇总与 <c>client_items.json</c>。
        /// </para>
        /// </summary>
        public string Description;

        /// <summary>装备品质，0=白,1=绿,2=蓝,3=紫,4=橙,5=红（展示用）</summary>
        public int Quality;

        /// <summary>物品等级（装等）</summary>
        public int ItemLevel;

        /// <summary>背包扩展格子数（仅对 EquipmentType.Bag 有效，其他类型为 0）</summary>
        public int ExtraSlots = 0;

        /// <summary>
        /// 外观装备使用的全身模型路径（仅 <see cref="EquipmentType.Appearance"/> 使用）。
        /// 与 <see cref="BodyModel"/> 二选一：字段留空时按路径延迟加载，
        /// 避免静态初始化阶段访问 Content 系统。
        /// </summary>
        public string BodyModelPath;

        /// <summary>限定性别：-1 = 不限，0 = 男，1 = 女（仅外观装备使用）。</summary>
        public int RequiredGender = -1;

        /// <summary>
        /// 外观装备对整套模型的缩放（仅 <see cref="EquipmentType.Appearance"/> 使用）。
        /// 模型原点在脚底，因此按比例放大/收窄不会让角色悬空；
        /// 这是当前没有正式时装网格时的"整体外形"载体，接入新资产后可改回 1。
        /// </summary>
        public Vector3 BodyScale = Vector3.One;
    }
}
