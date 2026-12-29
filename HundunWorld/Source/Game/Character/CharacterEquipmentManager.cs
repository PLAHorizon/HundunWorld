using System;
using System.Collections.Generic;
using FlaxEngine;
using HundunWorld.Game;
using HundunWorld.Game.Equipment;

namespace HundunWorld.Game.Character
{
    /// <summary>
    /// 角色装备管理器，负责身体装备、配饰与武器的挂载与卸载。
    /// </summary>
    public class CharacterEquipmentManager : Script
    {
        private AnimatedModel _animatedModel;
        private int _currentBodyEquipmentId;
        private int _currentAppearanceId;
        private int _gender;
        private bool _genderResolved;
        private Dictionary<EquipmentSlot, int> _currentWeapons = new Dictionary<EquipmentSlot, int>();
        private Dictionary<EquipmentSlot, int> _currentAccessories = new Dictionary<EquipmentSlot, int>();
        private List<CharacterAttachmentSlot> _attachmentSlots = new List<CharacterAttachmentSlot>();
        private readonly List<SkinnedAttachment> _skinnedAttachments = new List<SkinnedAttachment>();
        private SkinnedModel _attachmentsResolvedModel;
        private bool _suppressAppearanceChanged;

        /// <summary>给 3D 预览镜像用的蒙皮装备件视图（模型 + 材质 + 刚性骨骼名）。</summary>
        public readonly struct EquipmentSkinnedView
        {
            public readonly SkinnedModel Model;
            public readonly MaterialBase Material;
            public readonly string RigidBone;
            public readonly Vector3 FitScale;

            public EquipmentSkinnedView(SkinnedModel model, MaterialBase material, string rigidBone, Vector3? fitScale = null)
            {
                Model = model;
                Material = material;
                RigidBone = rigidBone;
                FitScale = fitScale ?? Vector3.One;
            }
        }

        /// <summary>给 3D 预览镜像用的挂件视图（只含程序化外观：模型 + 骨骼本地偏移/旋转/缩放）。</summary>
        public readonly struct EquipmentAttachmentView
        {
            public readonly Model Model;
            public readonly MaterialBase Material;
            public readonly string BoneName;
            public readonly Vector3 LocalOffset;
            public readonly Quaternion LocalRotation;
            public readonly Vector3 LocalScale;

            public EquipmentAttachmentView(Model model, MaterialBase material, string boneName, Vector3 localOffset, Quaternion localRotation, Vector3 localScale)
            {
                Model = model;
                Material = material;
                BoneName = boneName;
                LocalOffset = localOffset;
                LocalRotation = localRotation;
                LocalScale = localScale;
            }
        }

        /// <summary>整体外形（外观装备）变化后触发，供 3D 预览等 UI 重新读取角色模型。</summary>
        public static event Action AppearanceChanged;

        /// <summary>
        /// 服务端下发的角色性别（0 男 / 1 女；-1 = 未指定，沿用从身体模型推断的结果）。
        /// 远端角色没有本机存档，性别与体型档必须由服务端下发，不能让"没有装备时回退默认身体"
        /// 落到本机玩家的档位上。
        /// </summary>
        public int OverrideGender { get; set; } = -1;

        /// <summary>服务端下发的体型档位（该性别内 0/1；-1 = 未指定，沿用本机 存档）。</summary>
        public int OverrideBodyShapeSlot { get; set; } = -1;

        /// <summary>当前穿戴的外观装备 ID（0 = 未穿外观）。</summary>
        public int CurrentAppearanceId => _currentAppearanceId;

        /// <summary>当前角色性别（0 = 男，1 = 女），由进场时的身体模型路径推断。</summary>
        public int CurrentGender => _gender;

        /// <summary>
        /// 初始化角色装备，会先清空当前所有装备再重新挂载。
        /// </summary>
        public void Initialize(int bodyEquipmentId, List<int> accessoryIds, List<int> weaponIds,
            int appearanceEquipmentId = 0, int headEquipmentId = 0)
        {
            var pieces = new List<EquippedSlotVisualEntry>();
            if (weaponIds != null)
            {
                foreach (var id in weaponIds)
                {
                    var data = EquipmentDatabase.GetEquipment(id);
                    if (data != null) pieces.Add(new EquippedSlotVisualEntry(data.Slot, id));
                }
            }
            if (accessoryIds != null)
            {
                foreach (var id in accessoryIds)
                {
                    var data = EquipmentDatabase.GetEquipment(id);
                    if (data != null && data.Slot != EquipmentSlot.Head)
                        pieces.Add(new EquippedSlotVisualEntry(data.Slot, id));
                }
            }
            InitializeCore(bodyEquipmentId, headEquipmentId, appearanceEquipmentId, pieces);
        }

        /// <summary>服务端权威快照入口：按槽位逐件挂载（未在客户端硬编码表登记的装备号段走程序化外观）。</summary>
        public void InitializeWithSlots(int bodyEquipmentId, List<EquippedSlotVisualEntry> pieces,
            int appearanceEquipmentId = 0, int headEquipmentId = 0)
        {
            InitializeCore(bodyEquipmentId, headEquipmentId, appearanceEquipmentId, pieces);
        }

        private void InitializeCore(int bodyEquipmentId, int headEquipmentId, int appearanceEquipmentId,
            List<EquippedSlotVisualEntry> pieces)
        {
            // 先清空配饰和武器（含蒙皮装备件）
            ClearSkinnedAttachments();
            _attachmentsResolvedModel = null;
            _suppressAppearanceChanged = true;
            var accessorySlots = new List<EquipmentSlot>(_currentAccessories.Keys);
            foreach (var slot in accessorySlots)
            {
                UnequipAccessory(slot);
            }

            var weaponSlots = new List<EquipmentSlot>(_currentWeapons.Keys);
            foreach (var slot in weaponSlots)
            {
                UnequipWeapon(slot);
            }

            var animatedModel = FindAnimatedModel();
            // 只在第一具真实身体模型上判定性别：后续 Initialize 时模型可能已经被外观换成
            // 中性傀儡资产，再按路径推断会把女性角色误判成男性（卸下外观后换回男体）。
            // 服务端下发了性别（远端角色）时以服务端为准：模型路径推不出性别。
            if (OverrideGender >= 0)
            {
                _gender = OverrideGender == 1 ? 1 : 0;
                _genderResolved = true;
            }
            else if (!_genderResolved && animatedModel != null && animatedModel.SkinnedModel != null)
            {
                _gender = DetectGender(animatedModel);
                _genderResolved = true;
            }

            // 预加载全部外观模型与首版护甲模型：换装发生在 UI 点击回调里，不应该在那里阻塞等资产。
            EquipmentDatabase.RequestBodyModelByPath(EquipmentDatabase.EquipOutfitModelPath);
            EquipmentDatabase.RequestBodyModelByPath(EquipmentDatabase.EquipHelmetModelPath);
            foreach (var appearance in EquipmentDatabase.GetAppearanceEquipments())
            {
                if (!string.IsNullOrEmpty(appearance.BodyModelPath))
                    EquipmentDatabase.RequestBodyModelByPath(appearance.BodyModelPath);
            }
            PreloadWuxingSetAssets();

            // 身体槽：有穿戴则解析护甲模型（含 10101..10180 未登记号段的新装备）；
            // 没有穿戴则回到"外观 > 性别默认身体"的基础模型，避免服务端卸下后仍保留旧护甲。
            if (bodyEquipmentId > 0)
            {
                EquipBody(bodyEquipmentId);
                // 套装「五行朝元」身体槽不换整模，而是保留基础身体 + 叠穿胸甲等蒙皮件。
                var bodyData = ResolvePieceVisual(bodyEquipmentId, EquipmentSlot.Body);
                if (bodyData != null && bodyData.SkinnedPieces != null && bodyData.SkinnedPieces.Length > 0)
                {
                    UnequipAccessory(EquipmentSlot.Body);
                    AttachItem(bodyData, EquipmentSlot.Body);
                    _currentAccessories[EquipmentSlot.Body] = bodyData.Id;
                }
            }
            else
            {
                _currentBodyEquipmentId = 0;
                ApplyVisualBody();
            }

            // 头部单独解析（头盔蒙皮模型跟随骨）；其余槽位按槽位解析：已登记装备用其配置，
            // 未登记号段（10101..10180 / 10201..10215 等）走程序化占位外观挂到对应骨骼。
            _currentHeadEquipmentId = headEquipmentId;
            ApplyHeadVisual();
            if (headEquipmentId > 0)
            {
                var headData = ResolvePieceVisual(headEquipmentId, EquipmentSlot.Head);
                if (headData != null && headData.SkinnedPieces != null && headData.SkinnedPieces.Length > 0)
                {
                    DestroySkinnedAttachments(EquipmentSlot.Head);
                    AttachItem(headData, EquipmentSlot.Head);
                    _currentAccessories[EquipmentSlot.Head] = headData.Id;
                }
            }

            if (pieces != null)
            {
                foreach (var piece in pieces)
                {
                    if (piece.TemplateId <= 0) continue;
                    if (piece.Slot == EquipmentSlot.Head || piece.Slot == EquipmentSlot.Body || piece.Slot == EquipmentSlot.Appearance)
                        continue;
                    var data = ResolvePieceVisual(piece.TemplateId, piece.Slot);
                    if (data != null) EquipResolved(data, piece.Slot);
                }
            }

            // 外观最后应用：它以"覆盖层"的身份决定最终整套外形。
            if (appearanceEquipmentId > 0)
            {
                EquipAppearance(appearanceEquipmentId);
            }
            else if (_currentAppearanceId != 0)
            {
                // 服务端确认"没有外观"而本地还挂着上一件时，必须真的把模型换回来；
                // 只清 ID 会让角色继续显示旧外观（例如跨设备卸下后重登）。
                _currentAppearanceId = 0;
                ApplyVisualBody();
            }

            _suppressAppearanceChanged = false;
            AppearanceChanged?.Invoke();
        }

        /// <summary>
        /// 按当前装备状态重算并重新应用整套外形（不改变已记录的装备槽位）。
        /// 远端角色收到服务端下发的性别/体型后用它在"基础身体"与"装备/外观模型"之间重新取舍。
        /// </summary>
        public void RefreshVisualBody()
        {
            ApplyVisualBody();
        }

        /// <summary>从当前身体模型路径推断性别（Character_2 = 女，其余按男处理）。</summary>
        private static int DetectGender(AnimatedModel animatedModel)
        {
            var path = animatedModel?.SkinnedModel?.Path;
            return !string.IsNullOrEmpty(path) &&
                   path.IndexOf("Character_2", StringComparison.OrdinalIgnoreCase) >= 0
                ? 1
                : 0;
        }

        /// <summary>
        /// 装备外观：把角色整套 SkinnedModel 换成外观配置的模型。外观独立于战斗装备槽位，
        /// 不占身体/配饰/武器槽，也不提供战斗属性。
        /// </summary>
        public void EquipAppearance(int equipmentId)
        {
            var data = EquipmentDatabase.GetEquipment(equipmentId);
            if (data == null)
            {
                Debug.LogError($"[CharacterEquipmentManager] EquipAppearance 找不到装备 ID: {equipmentId}");
                return;
            }

            if (data.Type != EquipmentType.Appearance)
            {
                Debug.LogError($"[CharacterEquipmentManager] EquipAppearance 装备类型错误，期望 Appearance，实际 {data.Type}，ID: {equipmentId}");
                return;
            }

            _currentAppearanceId = equipmentId;
            ApplyVisualBody();
            Debug.Log($"[CharacterEquipmentManager] 装备外观: {data.Name} (ID: {equipmentId}, 身形比例={(data.BodyModelPath != null ? "自带网格" : "叠在身体上")} {data.BodyScale.X:F2}/{data.BodyScale.Y:F2}/{data.BodyScale.Z:F2})");
        }

        /// <summary>卸下外观，恢复当前身体装备（无身体装备则恢复性别默认身体模型）。</summary>
        public void UnequipAppearance()
        {
            if (_currentAppearanceId == 0)
                return;

            int previous = _currentAppearanceId;
            _currentAppearanceId = 0;
            ApplyVisualBody();
            Debug.Log($"[CharacterEquipmentManager] 卸下外观: ID={previous}，恢复默认身体");
        }

        /// <summary>
        /// 按"外观 &gt; 身体装备 &gt; 性别默认身体"的优先级重新计算并应用整套外形。
        /// </summary>
        private void ApplyVisualBody()
        {
            var animatedModel = FindAnimatedModel();
            if (animatedModel == null)
            {
                Debug.LogError("[CharacterEquipmentManager] ApplyVisualBody 找不到角色 AnimatedModel");
                return;
            }

            // MetaHuman 承载身体（Ada）不能被"外观/身体装备"的整模替换换回占位人形：
            // 占位壳（Character_1）自己的 retarget 条目指向已失效骨架，Anim Graph 求值不出姿态（T-pose），
            // 画面上就会变成一个白橙人偶（2026-10-25 实测）。身形/五官仍由模板参数驱动，不需要换模型。
            if (animatedModel.SkinnedModel != null
                && animatedModel.SkinnedModel.Path.IndexOf("Ada_BodyPreview", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                Debug.Log("[CharacterEquipmentManager] 当前是 MetaHuman 身体（Ada），跳过整模替换");
                return;
            }

            SkinnedModel targetModel = null;
            MaterialBase overrideMaterial = null;
            Vector3 bodyScale = Vector3.One;
            // 外观没有独立网格时仍要生效的身形比例（穿戴在回退身体的校准比例之上）
            Vector3 appearanceExtraScale = Vector3.One;

            var appearance = _currentAppearanceId > 0 ? EquipmentDatabase.GetEquipment(_currentAppearanceId) : null;
            if (appearance != null)
            {
                targetModel = ResolveBodyModel(appearance);
                if (targetModel != null)
                {
                    // 外观缩放/材质对它自己的网格生效
                    overrideMaterial = appearance.OverrideMaterial;
                    bodyScale = appearance.BodyScale;
                }
                else
                {
                    // 外观页套装（91001~91004 玄墨劲装/玄铁重铠/流云霓裳/素雪罗裙）没有独立网格，
                    // 只靠 BodyScale 重设整套身形。过去只在"外观自带模型"时才取 BodyScale，
                    // 等于穿了外观什么都不变（本地与远端都不变）；这里让它叠到回退身体的比例上。
                    appearanceExtraScale = appearance.BodyScale;
                }
            }

            if (targetModel == null)
            {
                var body = _currentBodyEquipmentId > 0
                    ? EquipmentDatabase.ResolveEquippedVisual(_currentBodyEquipmentId, EquipmentSlot.Body)
                    : null;
                if (body != null)
                {
                    targetModel = ResolveBodyModel(body);
                    // 外观没有独立网格时回退到身体装备模型，此时基准外形参数归身体装备所有
                    //（如 Soldier_Outfit 的 0.88 校准比例），外观的 BodyScale 只作为额外增减叠上去。
                    if (targetModel != null)
                    {
                        overrideMaterial = body.OverrideMaterial;
                        bodyScale = body.BodyScale;
                    }
                }
            }

            if (targetModel == null)
            {
                // 装备/外观都没有可用网格时按"性别 + 创角存下的体型档"取身体。
                // 只传性别会永远拿默认档，换装时体型被打回默认（创角选的第二档丢失）。
                // 远端角色用服务端下发的性别/体型（Override*），不能落到本机玩家的档位。
                int fallbackGender = OverrideGender >= 0 ? (OverrideGender == 1 ? 1 : 0) : _gender;
                int fallbackShape = OverrideBodyShapeSlot >= 0
                    ? OverrideBodyShapeSlot
                    : (HundunWorld.Game.Services.BodyShapeStore.HasCurrentSlot
                        ? HundunWorld.Game.Services.BodyShapeStore.CurrentSlot
                        : 0);
                targetModel = EquipmentDatabase.GetBodyModel(fallbackGender, fallbackShape);
            }

            if (appearanceExtraScale != Vector3.One)
            {
                bodyScale = new Vector3(
                    bodyScale.X * appearanceExtraScale.X,
                    bodyScale.Y * appearanceExtraScale.Y,
                    bodyScale.Z * appearanceExtraScale.Z);
            }

            if (targetModel == null)
            {
                Debug.LogError($"[CharacterEquipmentManager] 无法解析身体模型（外观={_currentAppearanceId}, 身体={_currentBodyEquipmentId}, 性别={_gender}）");
                return;
            }

            if (!targetModel.IsLoaded)
            {
                Debug.Log($"[CharacterEquipmentManager] 身体模型尚未加载，等待加载: {targetModel.Path}");
                if (!targetModel.WaitForLoaded(5000.0) || !targetModel.IsLoaded)
                {
                    Debug.LogError($"[CharacterEquipmentManager][PACKAGE] 身体模型加载失败或超时: {targetModel.Path}");
                    return;
                }
            }

            SwitchBodyModel(animatedModel, targetModel, overrideMaterial, bodyScale);
        }

        /// <summary>解析装备配置的身体模型：优先资产引用，其次延迟加载路径。</summary>
        private static SkinnedModel ResolveBodyModel(EquipmentData data)
        {
            if (data == null) return null;
            if (data.BodyModel != null) return data.BodyModel;
            if (!string.IsNullOrEmpty(data.BodyModelPath))
                return EquipmentDatabase.RequestBodyModelByPath(data.BodyModelPath);
            return null;
        }

        /// <summary>
        /// 竞态安全地切换角色 SkinnedModel（完整保留动画图与激活状态）。
        /// </summary>
        private void SwitchBodyModel(AnimatedModel animatedModel, SkinnedModel bodyModel,
            MaterialBase overrideMaterial, Vector3 bodyScale)
        {
            if (animatedModel == null || bodyModel == null || !bodyModel.IsLoaded)
                return;

            if (ReferenceEquals(animatedModel.SkinnedModel, bodyModel))
            {
                // 模型没变（例如两件外观共用同一具身体资产）：只更新材质覆盖与整体比例。
                if (overrideMaterial != null)
                    SetMaterial(animatedModel, overrideMaterial);
                animatedModel.LocalScale = bodyScale;
                AppearanceChanged?.Invoke();
                return;
            }

            // 先设置 UpdateMode = Never 和 IsActive = false，再清空 AnimationGraph，
            // 使 CanUpdateModel 返回 false，阻止 Job 调用 SetupSkinningData。
            var originalUpdateMode = animatedModel.UpdateMode;
            bool wasActive = animatedModel.IsActive;
            var originalAnimGraph = animatedModel.AnimationGraph;

            animatedModel.UpdateMode = AnimatedModel.AnimationUpdateMode.Never;
            animatedModel.IsActive = false;
            animatedModel.AnimationGraph = null;

            animatedModel.SkinnedModel = bodyModel;
            animatedModel.LocalScale = bodyScale;

            // 换装换了身体资产时同样要摆正朝向（bodyShape 族网格前向是 +X，不修正会侧 90°）。
            HundunWorldGame.ApplyBodyModelYaw(animatedModel);

            if (overrideMaterial != null)
                SetMaterial(animatedModel, overrideMaterial);

            animatedModel.AnimationGraph = originalAnimGraph;

            if (animatedModel.SkinnedModel != null && animatedModel.SkinnedModel.IsLoaded)
            {
                try
                {
                    animatedModel.SetupSkinningData();
                    animatedModel.ResetAnimation();
                    animatedModel.UpdateAnimation();
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[CharacterEquipmentManager] 刷新身体模型失败: {ex.Message}");
                }
            }

            animatedModel.IsActive = wasActive;
            animatedModel.UpdateMode = originalUpdateMode;

            AppearanceChanged?.Invoke();
        }

        /// <summary>
        /// 装备身体模型。
        /// </summary>
        public void EquipBody(int equipmentId)
        {
            var data = EquipmentDatabase.ResolveEquippedVisual(equipmentId, EquipmentSlot.Body);
            if (data == null)
            {
                Debug.LogError($"[CharacterEquipmentManager] EquipBody 找不到装备或外观映射 ID: {equipmentId}");
                return;
            }

            if (data.Type != EquipmentType.Body)
            {
                Debug.LogError($"[CharacterEquipmentManager] EquipBody 装备类型错误，期望 Body，实际 {data.Type}，ID: {equipmentId}");
                return;
            }

            _currentBodyEquipmentId = equipmentId;
            ApplyVisualBody();
            Debug.Log($"[CharacterEquipmentManager] 装备身体: {data.Name} (ID: {equipmentId}, 模型: {data.BodyModelPath ?? "默认身体"})");
        }

        /// <summary>装备头部外观（头盔蒙皮模型）；无模型资产时安全跳过。</summary>
        public void EquipHead(int equipmentId, EquipmentSlot slot = EquipmentSlot.Head)
        {
            DestroySkinnedAttachments(EquipmentSlot.Head);
            _currentAccessories.Remove(EquipmentSlot.Head);
            if (equipmentId <= 0)
            {
                _currentHeadEquipmentId = 0;
                ApplyHeadVisual();
                return;
            }

            _currentHeadEquipmentId = equipmentId;
            ApplyHeadVisual();
            var headData = ResolvePieceVisual(equipmentId, EquipmentSlot.Head);
            if (headData != null && headData.SkinnedPieces != null && headData.SkinnedPieces.Length > 0)
            {
                AttachItem(headData, EquipmentSlot.Head);
                _currentAccessories[EquipmentSlot.Head] = headData.Id;
                if (!_suppressAppearanceChanged) AppearanceChanged?.Invoke();
            }
            Debug.Log($"[CharacterEquipmentManager] 装备头部: ID={equipmentId}, Slot={slot}");
        }

        /// <summary>
        /// 装备配饰到指定槽位。
        /// </summary>
        public void EquipAccessory(int equipmentId, EquipmentSlot slot)
        {
            if (equipmentId <= 0)
            {
                UnequipAccessory(slot);
                return;
            }

            var data = ResolvePieceVisual(equipmentId, slot);
            if (data.Type != EquipmentType.Accessory) data.Type = EquipmentType.Accessory;
            EquipResolved(data, slot);
        }

        /// <summary>按槽位解析一件装备的展示数据：已登记装备直接命中；未登记号段按槽位合成占位外观。</summary>
        private static EquipmentData ResolvePieceVisual(int equipmentId, EquipmentSlot slot)
        {
            var known = EquipmentDatabase.GetEquipment(equipmentId);
            if (known != null) return EquipmentDatabase.ApplyItemModelPath(known, slot);
            var resolved = EquipmentDatabase.ResolveEquippedVisual(equipmentId, slot);
            if (resolved != null) return resolved;
            var fallback = new EquipmentData
            {
                Id = equipmentId,
                Name = "装备#" + equipmentId,
                Slot = slot,
                Type = (slot == EquipmentSlot.RightHand || slot == EquipmentSlot.LeftHand) ? EquipmentType.Weapon : EquipmentType.Accessory,
            };
            return EquipmentDatabase.ApplyItemModelPath(fallback, slot);
        }

        private void EquipResolved(EquipmentData data, EquipmentSlot slot)
        {
            if (data.Type == EquipmentType.Weapon)
            {
                UnequipWeapon(slot);
                AttachItem(data, slot);
                _currentWeapons[slot] = data.Id;
                Debug.Log($"[CharacterEquipmentManager] 装备武器: {data.Name} (ID: {data.Id}, Slot: {slot})");
            }
            else
            {
                UnequipAccessory(slot);
                AttachItem(data, slot);
                _currentAccessories[slot] = data.Id;
                Debug.Log($"[CharacterEquipmentManager] 装备配饰: {data.Name} (ID: {data.Id}, Slot: {slot})");
            }
            // 通知 3D 预览重建程序化挂件镜像（头部/身体模型另由 ApplyHeadVisual/ApplyBodyVisual 自己发）。
            if (!_suppressAppearanceChanged) AppearanceChanged?.Invoke();
        }

        /// <summary>
        /// 装备武器到指定槽位。
        /// </summary>
        public void EquipWeapon(int equipmentId, EquipmentSlot slot)
        {
            if (equipmentId <= 0)
            {
                UnequipWeapon(slot);
                return;
            }

            var data = ResolvePieceVisual(equipmentId, slot);
            if (data.Type != EquipmentType.Weapon) data.Type = EquipmentType.Weapon;
            EquipResolved(data, slot);
        }

        /// <summary>
        /// 卸下身体装备并恢复默认身体模型。
        /// </summary>
        public void UnequipBody()
        {
            _currentBodyEquipmentId = 0;
            DestroySkinnedAttachments(EquipmentSlot.Body);
            _currentAccessories.Remove(EquipmentSlot.Body);
            ApplyVisualBody();
            Debug.Log("[CharacterEquipmentManager] 卸下身体装备");
        }

        /// <summary>
        /// 卸下指定槽位的配饰。
        /// </summary>
        public void UnequipAccessory(EquipmentSlot slot)
        {
            for (int i = _attachmentSlots.Count - 1; i >= 0; i--)
            {
                var info = _attachmentSlots[i];
                if (info.Slot == slot && info.Type == EquipmentType.Accessory)
                {
                    if (info.AttachedActor != null)
                    {
                        info.AttachedActor.Parent = null;
                        Destroy(info.AttachedActor);
                    }
                    _attachmentSlots.RemoveAt(i);
                }
            }

            DestroySkinnedAttachments(slot);
            _currentAccessories.Remove(slot);
            Debug.Log($"[CharacterEquipmentManager] 卸下配饰 Slot: {slot}");
            if (!_suppressAppearanceChanged) AppearanceChanged?.Invoke();
        }

        /// <summary>
        /// 卸下指定槽位的武器。
        /// </summary>
        public void UnequipWeapon(EquipmentSlot slot)
        {
            for (int i = _attachmentSlots.Count - 1; i >= 0; i--)
            {
                var info = _attachmentSlots[i];
                if (info.Slot == slot && info.Type == EquipmentType.Weapon)
                {
                    if (info.AttachedActor != null)
                    {
                        info.AttachedActor.Parent = null;
                        Destroy(info.AttachedActor);
                    }
                    _attachmentSlots.RemoveAt(i);
                }
            }

            DestroySkinnedAttachments(slot);
            _currentWeapons.Remove(slot);
            Debug.Log($"[CharacterEquipmentManager] 卸下武器 Slot: {slot}");
            if (!_suppressAppearanceChanged) AppearanceChanged?.Invoke();
        }

        /// <inheritdoc />
        public override void OnUpdate()
        {
            if (_animatedModel == null)
                FindAnimatedModel();

            ResolveProceduralAttachmentsIfNeeded();

            foreach (var slot in _attachmentSlots)
            {
                slot.SyncToBone(_animatedModel);
            }
        }

        /// <summary>身体模型切换（基础身体 ↔ 护甲）后，按新骨架重算程序化外观的骨骼本地偏移。</summary>
        private void ResolveProceduralAttachmentsIfNeeded()
        {
            if (_attachmentSlots.Count == 0) return;
            var animatedModel = _animatedModel;
            if (animatedModel == null || animatedModel.SkinnedModel == null || !animatedModel.SkinnedModel.IsLoaded)
                return;
            if (ReferenceEquals(_attachmentsResolvedModel, animatedModel.SkinnedModel)) return;
            _attachmentsResolvedModel = animatedModel.SkinnedModel;
            var actorRotation = Actor != null ? Actor.Orientation : Quaternion.Identity;
            for (int i = 0; i < _attachmentSlots.Count; i++)
            {
                var slot = _attachmentSlots[i];
                if (slot.IsProcedural || slot.ResolveActorSpace) slot.ResolveProcedural(animatedModel, actorRotation);
            }
        }

        /// <summary>
        /// 首次挂载时按当前骨架绑定姿态解算 Actor 空间静态挂件（如面饰）的骨骼本地偏移。
        /// 与 <see cref="ResolveProceduralAttachmentsIfNeeded"/> 共用同一套 boneInv 换算口径；
        /// 骨架未就绪时跳过，交由后续帧的批量解算补上。
        /// </summary>
        private void ResolveAttachmentSpaceIfNeeded(CharacterAttachmentSlot slot)
        {
            if (slot == null || !slot.ResolveActorSpace) return;
            var animatedModel = _animatedModel;
            if (animatedModel == null || animatedModel.SkinnedModel == null || !animatedModel.SkinnedModel.IsLoaded) return;
            var actorRotation = Actor != null ? Actor.Orientation : Quaternion.Identity;
            if (slot.ResolveProcedural(animatedModel, actorRotation))
                _attachmentsResolvedModel = animatedModel.SkinnedModel;
        }

        /// <summary>供 3D 预览镜像读取当前程序化外观挂件（模型、材质、骨骼本地偏移）。</summary>
        public List<EquipmentAttachmentView> BuildAttachmentViews()
        {
            var list = new List<EquipmentAttachmentView>();
            for (int i = 0; i < _attachmentSlots.Count; i++)
            {
                var slot = _attachmentSlots[i];
                if (slot.AttachedActor is not StaticModel sm || sm.Model == null) continue;
                MaterialBase material = null;
                try { material = sm.GetMaterial(0); } catch (Exception) { }
                list.Add(new EquipmentAttachmentView(sm.Model, material, slot.BoneName, slot.LocalOffset, slot.LocalRotation, slot.LocalScale));
            }
            return list;
        }

        /// <summary>预加载套装蒙皮件与材质（避免首次换装时同步阻塞）。</summary>
        private static void PreloadWuxingSetAssets()
        {
            EquipmentDatabase.GetMaterialByPath(EquipmentDatabase.WuxingArmorMaterialPath);
            EquipmentDatabase.GetStaticModelByPath("Content/Models/Items/Swords/normalSword.flax");
            EquipmentDatabase.GetStaticModelByPath(EquipmentDatabase.WuxingShieldModelPath);
            EquipmentDatabase.GetStaticModelByPath(EquipmentDatabase.WuxingRingModelPath);
            EquipmentDatabase.GetStaticModelByPath(EquipmentDatabase.WuxingFaceMaskModelPath);
            EquipmentDatabase.GetMaterialByPath(EquipmentDatabase.WuxingShieldMaterialPath);
            EquipmentDatabase.GetMaterialByPath(EquipmentDatabase.WuxingRingMaterialPath);
            EquipmentDatabase.GetMaterialByPath(EquipmentDatabase.WuxingFaceMaskMaterialPath);
            for (int slot = 0; slot <= (int)EquipmentSlot.Face; slot++)
            {
                var pieces = EquipmentDatabase.GetWuxingSetPieces((EquipmentSlot)slot);
                if (pieces == null) continue;
                for (int i = 0; i < pieces.Length; i++)
                {
                    if (!string.IsNullOrEmpty(pieces[i].ModelPath))
                        EquipmentDatabase.RequestBodyModelByPath(pieces[i].ModelPath);
                }
            }
        }

        /// <summary>销毁全部蒙皮装备件。</summary>
        private void ClearSkinnedAttachments()
        {
            for (int i = _skinnedAttachments.Count - 1; i >= 0; i--)
            {
                var att = _skinnedAttachments[i];
                if (att.Actor != null)
                {
                    att.Actor.Parent = null;
                    Destroy(att.Actor);
                }
            }
            _skinnedAttachments.Clear();
        }

        /// <summary>销毁指定槽位的蒙皮装备件。</summary>
        private void DestroySkinnedAttachments(EquipmentSlot slot)
        {
            for (int i = _skinnedAttachments.Count - 1; i >= 0; i--)
            {
                var att = _skinnedAttachments[i];
                if (att.Slot != slot) continue;
                if (att.Actor != null)
                {
                    att.Actor.Parent = null;
                    Destroy(att.Actor);
                }
                _skinnedAttachments.RemoveAt(i);
            }
        }

        /// <summary>供 3D 预览镜像读取当前蒙皮装备件（模型 + 材质 + 刚性骨骼名）。</summary>
        public List<EquipmentSkinnedView> BuildSkinnedAttachmentViews()
        {
            var list = new List<EquipmentSkinnedView>();
            for (int i = 0; i < _skinnedAttachments.Count; i++)
            {
                var att = _skinnedAttachments[i];
                if (att.Model == null) continue;
                bool rigid = att.IsRigid;
                list.Add(new EquipmentSkinnedView(att.Model, att.Material, rigid ? att.RigidBoneName : null, att.FitScale));
            }
            return list;
        }

        /// <inheritdoc />
        public override void OnLateUpdate()
        {
            // 头盔蒙皮模型必须在主角色骨骼姿态写入之后同步（GaspAnimator 在 Update 写姿态），
            // 否则会慢一帧或停在绑定姿态。
            SyncHeadModelPose();
            SyncSkinnedAttachments();
        }

        /// <summary>把套装蒙皮件逐骨跟随到主角色当前姿态（主角色动画更新之后调用）。</summary>
        private void SyncSkinnedAttachments()
        {
            if (_skinnedAttachments.Count == 0) return;
            if (_animatedModel == null)
            {
                FindAnimatedModel();
                if (_animatedModel == null) return;
            }
            for (int i = 0; i < _skinnedAttachments.Count; i++)
                _skinnedAttachments[i].Sync(_animatedModel);
        }

        private int _currentHeadEquipmentId;
        private AnimatedModel _headModel;
        private SkinnedModel _headSyncMainModel;
        private SkinnedModel _headSyncHelmetModel;
        private Matrix _headInvBindHelmetHead;
        private float _headScaleRatio = 1f;

        /// <summary>
        /// 按当前头部装备重建头盔蒙皮挂件：同一模型复用、无装备/无资产则销毁。
        /// </summary>
        private void ApplyHeadVisual()
        {
            bool hadHeadModel = _headModel != null && _headModel;
            if (_currentHeadEquipmentId <= 0)
            {
                if (hadHeadModel)
                {
                    DestroyHeadModel();
                    AppearanceChanged?.Invoke();
                }
                return;
            }

            var data = EquipmentDatabase.ResolveEquippedVisual(_currentHeadEquipmentId, EquipmentSlot.Head);
            var path = data?.AttachedSkinnedModelPath;
            if (string.IsNullOrEmpty(path))
            {
                Debug.Log($"[CharacterEquipmentManager] 头部装备 ID={_currentHeadEquipmentId} 未配置蒙皮模型路径，跳过挂载");
                if (hadHeadModel)
                {
                    DestroyHeadModel();
                    AppearanceChanged?.Invoke();
                }
                return;
            }

            var helmet = EquipmentDatabase.GetBodyModelByPath(path);
            if (helmet == null || !helmet.IsLoaded)
            {
                Debug.LogWarning($"[CharacterEquipmentManager] 头部模型加载失败: {path}");
                if (hadHeadModel)
                {
                    DestroyHeadModel();
                    AppearanceChanged?.Invoke();
                }
                return;
            }

            if (_headModel != null && _headModel && ReferenceEquals(_headModel.SkinnedModel, helmet))
            {
                Debug.Log($"[CharacterEquipmentManager] 头部外观未变化，复用: {data.Name} (ID: {_currentHeadEquipmentId})");
                SyncHeadModelPose();
                return;
            }

            DestroyHeadModel();
            var host = Actor;
            if (host == null)
            {
                Debug.LogWarning("[CharacterEquipmentManager] 角色 Actor 为空，无法挂载头部模型");
                return;
            }

            var created = host.AddChild<AnimatedModel>();
            created.Name = "EquipmentHelmet";
            created.AnimationGraph = null;
            created.UpdateWhenOffscreen = true;
            created.PerBoneMotionBlur = false;
            created.SkinnedModel = helmet;
            try
            {
                created.SetupSkinningData();
                created.ResetAnimation();
                created.UpdateAnimation();
                // 头盔三根骨骼全程保持绑定姿势，由外层 Actor 变换完成贴合；这里触发一次姿态初始化与蒙皮上传。
                created.GetNodeTransformation("head", out Matrix _, false);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[CharacterEquipmentManager] 初始化头部蒙皮失败: {ex.Message}");
            }
            _headModel = created;
            _headSyncMainModel = null;
            _headSyncHelmetModel = null;
            _headScaleRatio = EquipmentDatabase.ComputeNeckHeadScaleRatio(_animatedModel?.SkinnedModel, helmet);
            Debug.Log($"[CharacterEquipmentManager] 已挂载头部外观: {data.Name} (ID={_currentHeadEquipmentId}, 模型={path}, 缩放比={_headScaleRatio:F3})");
            SyncHeadModelPose();
            AppearanceChanged?.Invoke();
        }

        private void DestroyHeadModel()
        {
            if (_headModel != null && _headModel)
            {
                _headModel.Parent = null;
                Destroy(_headModel);
            }
            _headModel = null;
            _headSyncMainModel = null;
            _headSyncHelmetModel = null;
        }

        /// <summary>
        /// 让头盔 Actor 贴合主角色头骨：头盔三根骨骼保持绑定姿势（不覆写蒙皮矩阵），
        /// 用"主头骨绑定→当前姿态增量"驱动外层 Actor 的平移/旋转，并按骨架比例缩放。
        /// 这样基础身体（175cm）与护甲（199cm）之间换模时头盔不会因绑定差异被压进胸腔。
        /// </summary>
        private void SyncHeadModelPose()
        {
            if (_headModel == null || !_headModel) return;
            if (_animatedModel == null || !_animatedModel) return;
            var mainModel = _animatedModel.SkinnedModel;
            var helmetModel = _headModel.SkinnedModel;
            if (mainModel == null || !mainModel.IsLoaded || helmetModel == null || !helmetModel.IsLoaded)
                return;

            if (!ReferenceEquals(_headSyncMainModel, mainModel) || !ReferenceEquals(_headSyncHelmetModel, helmetModel))
            {
                _headSyncMainModel = mainModel;
                _headSyncHelmetModel = helmetModel;
                _headScaleRatio = EquipmentDatabase.ComputeNeckHeadScaleRatio(mainModel, helmetModel);
                if (EquipmentDatabase.TryGetBindNodeTransformation(helmetModel, "head", out var bindHelmetHead))
                    _headInvBindHelmetHead = Matrix.Invert(bindHelmetHead);
            }

            var mainHeadBone = EquipmentDatabase.FindSkinnedNodeName(mainModel, "head");
            if (mainHeadBone == null) return;
            _animatedModel.GetNodeTransformation(mainHeadBone, out Matrix currentMainHead, false);
            if (!float.IsFinite(currentMainHead.M11)) return;

            // p_parent = p_helmet_bind * inv(B_helm_head) * Scale(ratio) * T_main_head_current * M_main_local
            // 先把头盔从其自身模型空间换算到头骨局部空间，再套主头骨当前姿态与主 Actor 局部变换，
            // 这样基础身体与护甲的模型空间朝向/比例差异都能被吸收，且头盔几何保持绑定姿势不变形。
            var scaleMatrix = Matrix.Transformation(new Vector3(_headScaleRatio), Quaternion.Identity, Vector3.Zero);
            var helmetInMainSpace = _headInvBindHelmetHead * scaleMatrix * currentMainHead;
            var mainLocal = Matrix.Transformation(_animatedModel.LocalScale, _animatedModel.LocalOrientation, _animatedModel.LocalPosition);
            var combined = helmetInMainSpace * mainLocal;
            combined.Decompose(out Float3 scale, out Quaternion orientation, out Float3 position);
            _headModel.LocalScale = new Vector3(scale.X, scale.Y, scale.Z);
            _headModel.LocalOrientation = orientation;
            _headModel.LocalPosition = new Vector3(position.X, position.Y, position.Z);
        }

        /// <summary>
        /// 在 Actor 上查找或缓存 AnimatedModel（跳过头部挂件，避免返回错模型）。
        /// </summary>
        private AnimatedModel FindAnimatedModel()
        {
            if (_animatedModel != null)
                return _animatedModel;

            // 跳过头部挂件 EquipmentHelmet：它也是 AnimatedModel，FindActor 在子节点顺序变化时可能抓错。
            if (Actor != null)
            {
                foreach (var child in Actor.Children)
                {
                    if (child is AnimatedModel animated &&
                        !string.Equals(animated.Name, "EquipmentHelmet", StringComparison.OrdinalIgnoreCase))
                    {
                        _animatedModel = animated;
                        return _animatedModel;
                    }
                }
            }
            _animatedModel = Actor?.FindActor<AnimatedModel>();
            if (_animatedModel != null &&
                string.Equals(_animatedModel.Name, "EquipmentHelmet", StringComparison.OrdinalIgnoreCase))
            {
                _animatedModel = null;
            }
            return _animatedModel;
        }

        /// <summary>
        /// 挂载装备到角色上，创建子 Actor 并记录附件信息。
        /// </summary>
        private void AttachItem(EquipmentData data, EquipmentSlot slot)
        {
            Actor spawnedActor = null;

            // 带贴图蒙皮装备件（IdaFaber 护甲套）：每件一个 AnimatedModel，逐骨跟随主角色姿态。
            if (data.SkinnedPieces != null && data.SkinnedPieces.Length > 0)
            {
                for (int i = 0; i < data.SkinnedPieces.Length; i++)
                    AttachSkinnedPiece(data, slot, data.SkinnedPieces[i]);
                return;
            }

            if (data.StaticMesh == null && !string.IsNullOrEmpty(data.StaticMeshPath))
                data.StaticMesh = EquipmentDatabase.GetStaticModelByPath(data.StaticMeshPath);

            if (data.ItemPrefab != null)
            {
                if (!data.ItemPrefab.IsLoaded)
                {
                    Debug.Log($"[CharacterEquipmentManager] ItemPrefab 尚未加载，等待加载: {data.ItemPrefab.Path}");
                    data.ItemPrefab.WaitForLoaded(30000.0);
                }

                if (data.ItemPrefab.IsLoaded)
                {
                    spawnedActor = PrefabManager.SpawnPrefab(data.ItemPrefab);
                }
                else
                {
                    Debug.LogError($"[CharacterEquipmentManager] ItemPrefab 加载失败，跳过挂载: {data.ItemPrefab.Path}");
                }
            }
            else if (data.StaticMesh != null)
            {
                if (!data.StaticMesh.IsLoaded)
                {
                    Debug.Log($"[CharacterEquipmentManager] 静态网格模型尚未加载，等待加载: {data.StaticMesh.Path}");
                    data.StaticMesh.WaitForLoaded(10000.0);
                }

                var staticModel = new StaticModel
                {
                    Name = $"{data.Name}_{slot}"
                };

                staticModel.Model = data.StaticMesh;
                if (!string.IsNullOrEmpty(data.StaticMaterialPath))
                {
                    var staticMaterial = EquipmentDatabase.GetMaterialByPath(data.StaticMaterialPath);
                    if (staticMaterial != null) staticModel.SetMaterial(0, staticMaterial);
                }

                Level.SpawnActor(staticModel, Actor);
                spawnedActor = staticModel;
            }
            else
            {
                // 无预置网格：按槽位取程序化外观定义（首版占位外观，覆盖链/肩/面/披/腰/腿/脚/主副手/双腕/双戒）。
                var specs = EquipmentDatabase.GetAttachmentSpecs(slot);
                if (specs != null && specs.Length > 0)
                {
                    for (int i = 0; i < specs.Length; i++)
                    {
                        AttachProcedural(data, slot, specs[i]);
                    }
                    return;
                }

                Debug.Log($"[CharacterEquipmentManager] 装备 {data.Name} (ID: {data.Id}) 未配置 ItemPrefab/StaticMesh，跳过外观挂载（需补美术资产）");
            }

            if (spawnedActor != null)
            {
                spawnedActor.Parent = Actor;
                spawnedActor.LocalPosition = data.AttachmentOffset;
                spawnedActor.LocalOrientation = data.AttachmentRotation;
                spawnedActor.LocalScale = data.AttachmentScale;
            }

            var attachmentSlot = new CharacterAttachmentSlot(slot, spawnedActor, data.AttachmentBoneName, data.AttachmentOffset, data.AttachmentRotation, data.AttachmentScale)
            {
                Type = data.Type,
                // 静态网格武器按美术原尺度建模，不乘骨骼世界缩放（否则被拉成长条）。
                UseBoneScale = data.StaticMesh == null,
            };
            // 按角色轴建模的静态网格（如面饰）：复用程序化挂件的 boneInv 解算，
            // 把角色轴偏移/旋转换算到骨骼本地，抵消挂载骨骼自身朝向。
            if (data.AttachmentSpace == EquipAttachSpace.Actor && !string.IsNullOrEmpty(data.AttachmentBoneName))
            {
                attachmentSlot.ResolveActorSpace = true;
                attachmentSlot.ProcSpace = EquipAttachSpace.Actor;
                attachmentSlot.SpecOffset = data.AttachmentOffset;
                attachmentSlot.SpecRotation = data.AttachmentRotation;
                attachmentSlot.SpecScale = data.AttachmentScale;
            }
            _attachmentSlots.Add(attachmentSlot);

            if (_animatedModel != null)
            {
                ResolveAttachmentSpaceIfNeeded(attachmentSlot);
                attachmentSlot.SyncToBone(_animatedModel);
            }
        }

        /// <summary>
        /// 挂载一条程序化外观：生成/复用占位网格，挂到骨骼上并按当前骨架绑定姿势解算偏移。
        /// </summary>
        private void AttachProcedural(EquipmentData data, EquipmentSlot slot, EquipAttachmentSpec spec)
        {
            var model = EquipmentProceduralVisuals.GetModel(spec.Shape);
            if (model == null)
            {
                Debug.Log($"[CharacterEquipmentManager] 程序化外观 {spec.Shape} 生成失败，跳过挂载 (ID: {data?.Id}, Slot: {slot})");
                return;
            }

            var staticModel = new StaticModel
            {
                Name = $"EquipAttach_{slot}_{spec.BoneName}",
                HideFlags = HideFlags.DontSave,
            };
            staticModel.Model = model;
            Level.SpawnActor(staticModel, Actor);
            staticModel.Parent = Actor;
            var material = EquipmentProceduralVisuals.GetMaterial(spec.Shape);
            // 材质挂在 actor 的条目上（与 PlanetShellDriver / CharacterPreview3D.ApplySkyMaterial 同法）。
            if (material != null)
            {
                var entries = staticModel.Entries;
                if (entries != null && entries.Length > 0)
                {
                    entries[0].Material = material;
                    staticModel.Entries = entries;
                }
            }

            var entry = new CharacterAttachmentSlot(slot, staticModel, spec.BoneName, spec.Offset, spec.Rotation, spec.Scale)
            {
                Type = data?.Type ?? EquipmentType.Accessory,
                IsProcedural = true,
                ProcShape = spec.Shape,
                ProcSpace = spec.Space,
                SpecOffset = spec.Offset,
                SpecRotation = spec.Rotation,
                SpecScale = spec.Scale,
            };
            _attachmentSlots.Add(entry);

            var animatedModel = FindAnimatedModel();
            if (animatedModel != null && animatedModel.SkinnedModel != null && animatedModel.SkinnedModel.IsLoaded)
            {
                var actorRotation = Actor != null ? Actor.Orientation : Quaternion.Identity;
                if (entry.ResolveProcedural(animatedModel, actorRotation))
                    _attachmentsResolvedModel = animatedModel.SkinnedModel;
            }
            entry.SyncToBone(animatedModel);
        }

        /// <summary>
        /// 挂载一件带贴图的蒙皮装备件：创建独立 AnimatedModel，按配方设为逐骨跟随或刚性跟随。
        /// </summary>
        private void AttachSkinnedPiece(EquipmentData data, EquipmentSlot slot, SkinnedEquipPiece spec)
        {
            if (spec == null || string.IsNullOrEmpty(spec.ModelPath)) return;
            var model = EquipmentDatabase.GetBodyModelByPath(spec.ModelPath, 10000.0);
            if (model == null || !model.IsLoaded)
            {
                Debug.LogWarning($"[CharacterEquipmentManager] 蒙皮装备件加载失败: {spec.ModelPath}");
                return;
            }
            if (Actor == null) return;

            var animated = Actor.AddChild<AnimatedModel>();
            animated.Name = $"EquipSkinned_{slot}_{System.IO.Path.GetFileNameWithoutExtension(spec.ModelPath)}";
            animated.HideFlags = HideFlags.DontSave;
            animated.AnimationGraph = null;
            animated.SkinnedModel = model;
            animated.UpdateWhenOffscreen = true;
            animated.PerBoneMotionBlur = false;
            try
            {
                animated.SetupSkinningData();
                animated.ResetAnimation();
                animated.UpdateAnimation();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[CharacterEquipmentManager] 初始化蒙皮装备件失败: {ex.Message}");
            }

            var matPath = !string.IsNullOrEmpty(spec.MaterialPath) ? spec.MaterialPath : data.SkinnedMaterialPath;
            var mat = EquipmentDatabase.GetMaterialByPath(matPath);
            if (mat != null) animated.SetMaterial(0, mat);

            var att = new SkinnedAttachment
            {
                Slot = slot,
                Actor = animated,
                Model = model,
                Material = mat,
                FitScale = spec.FitScale,
            };
            if (!string.IsNullOrEmpty(spec.RigidBone))
                att.SetRigid(spec.RigidBone, spec.Offset, spec.Rotation);
            _skinnedAttachments.Add(att);

            var main = FindAnimatedModel();
            if (main != null) att.Sync(main);
        }

        /// <summary>
        /// 设置 AnimatedModel 的材质。
        /// </summary>
        private void SetMaterial(AnimatedModel model, MaterialBase material)
        {
            if (model != null && material != null)
            {
                model.SetMaterial(0, material);
            }
        }

    }
}
