using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.Character;
using HundunWorld.Game.Naming;
using HundunWorld.Game.UI.Ink;
using HundunWorld.Game.UI.StyleSystem;
using MetaHuman;
using MetaHuman.Runtime;
using System;
using System.Collections.Generic;
using System.Linq;

namespace HundunWorld.Game.UI.Ink.Pages.CharacterCreation
{

    /// <summary>
    /// 分类标题（参考图 图片/2.png「写实 ◅」/ 图片/3.png「◆ 风雅」）：
    /// 一次只显示当前分类，点标题或箭头翻到另一类，标题下方一条细横线。
    /// </summary>
    internal class CcCategoryTitle : ContainerControl
    {
        private const float FontSize = 22f;
        private bool _pressed;

        /// <summary>当前分类名。</summary>
        public string Title = string.Empty;

        /// <summary>箭头在标题右侧（◅）还是左侧（◆）。</summary>
        public bool ArrowOnRight = true;

        /// <summary>点击切换分类。</summary>
        public event Action Activated;

        public CcCategoryTitle()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            Size = new Float2(200f, 40f);
        }

        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            if (button != MouseButton.Left)
                return false;
            _pressed = true;
            return true;
        }

        public override bool OnMouseUp(Float2 location, MouseButton button)
        {
            if (!_pressed)
                return false;
            _pressed = false;
            Activated?.Invoke();
            return true;
        }

        public override void Draw()
        {
            if (Width > 0f)
            {
                float titleW = CcDraw.MeasureText(Title, FontSize);
                float titleX = ArrowOnRight ? 0f : 26f;

                CcDraw.Text(Title, new Rectangle(titleX, 0f, titleW + 10f, Height - 8f), InkWashTheme.FontRole.Display, FontSize, CcPalette.InkText);
                CcDraw.Text(ArrowOnRight ? "◅" : "◆", new Rectangle(ArrowOnRight ? titleX + titleW + 6f : 0f, 0f, 22f, Height - 8f),
                    InkWashTheme.FontRole.Body, 14f, CcPalette.InkIdle);

                Render2D.DrawLine(new Float2(0f, Height - 6f), new Float2(Width, Height - 6f),
                    new Color(CcPalette.InkText.R, CcPalette.InkText.G, CcPalette.InkText.B, 0.25f), 1f);
            }

            base.Draw();
        }
    }

    /// <summary>
    /// 创角第一步：性别（参考图 图片/6.png、7.png）。
    /// 左侧一条水墨笔触双档开关选「男 / 女」，右侧全身立绘，右下角「Space 下一步」。
    /// </summary>
    public class CcGenderPage : CcStagePage
    {
        private CcBrushToggle _toggle;

        /// <summary>体型两档（男女各两档：甲 / 乙），只换网格不换骨。</summary>
        private CcBrushToggle _shapeToggle;

        public CcGenderPage()
        {
            _toggle = new CcBrushToggle
            {
                Parent = this,
            };
            _toggle.Selected = CcSession.Current.Gender;
            _toggle.SelectedChanged += index =>
            {
                CcSession.Current.Gender = index;

                // 男/女是两套可选体型（男女各两档），切性别就把当前档位夹回该性别的合法范围，
                // 否则"女·第 2 档"切到男时会指到不存在的档位，预览按夹取规则静默回退到第 1 档。
                CcSession.Current.BodyShapeSlot = 0;
                if (_shapeToggle != null)
                    _shapeToggle.Selected = 0;

                ApplyPreviewGender(index);

                FlaxEngine.Debug.Log($"[CcGenderPage] 性别 -> {(index == 1 ? "女" : "男")}");
            };

            _shapeToggle = new CcBrushToggle
            {
                LeftLabel = "甲",
                RightLabel = "乙",
                Parent = this,
            };
            _shapeToggle.Selected = CcSession.Current.BodyShapeSlot;
            _shapeToggle.SelectedChanged += slot =>
            {
                ApplyPreviewBodyShape(slot);
                FlaxEngine.Debug.Log($"[CcGenderPage] 体型 -> 第 {slot + 1} 档");
            };
        }

        protected override string ConfirmText => "下一步";

        public override void RefreshLayout()
        {
            base.RefreshLayout();

            if (_toggle == null || Width <= 0f)
                return;

            // 实测参考图（图片/6、7.png）：笔触整体从 x≈75 延伸到 x≈846（两段各约 371，中缝 28），
            // 腹部中心在屏幕高约 43% 处——按此定位，而不是凭眼估。
            _toggle.Size = new Float2(770f, 120f);
            _toggle.Location = new Float2(75f, Height * 0.368f);

            // 体型档位条压在性别笔触下方：同一列、更窄（两档各自更短），避免和立绘抢视觉重心。
            if (_shapeToggle != null)
            {
                _shapeToggle.Size = new Float2(560f, 88f);
                _shapeToggle.Location = new Float2(75f, Height * 0.368f + 140f);
            }
        }
    }

    /// <summary>
    /// 创角第二步：面容风格预设（参考图 图片/2.png、3.png）。
    /// 左上「风雅 / 写实」分类标题，下方一排竖版水墨卡，选中卡打朱红印章。
    /// </summary>
    public class CcFacePresetPage : CcStagePage
    {
        private const float CardW = 165f;
        private const float CardH = 500f;   // 实测参考图 图片/2、3.png 竖卡约 195~700
        private const float CardGap = 20f;   // 4 张卡右边缘 855，留出预览区（860 起）的余量
        private const float CardsTop = 200f;

        private readonly List<CcPresetCard> _cards = new List<CcPresetCard>();

        private CcCategoryTitle _title;

        public CcFacePresetPage()
        {
            _title = new CcCategoryTitle
            {
                Parent = this,
            };
            _title.Activated += FlipCategory;

            RebuildCards();
        }

        protected override string ConfirmText => "下一步";

        /// <summary>这一步看的是脸：相机推近并对准头肩（参考图 图片/2、3.png）。</summary>
        protected override float PreviewFramingScale => 0.55f;
        protected override float PreviewFramingHeight => 0.78f;

        /// <summary>看脸的页必须用**脖子以下**的模板身体：按性别的身体自带脑袋，会把脸罩住。</summary>
        protected override bool PreviewUsesTemplateBody => true;

        /// <summary>Q/E 或 Z/C 翻分类，与点标题箭头等效。</summary>
        protected override void HandleShortcuts()
        {
            if (Input.GetKeyDown(KeyboardKeys.Q) || Input.GetKeyDown(KeyboardKeys.E) ||
                Input.GetKeyDown(KeyboardKeys.Z) || Input.GetKeyDown(KeyboardKeys.C))
                FlipCategory();
        }

        private void FlipCategory()
        {
            CcSession.Current.StyleCategory = CcSession.Current.StyleCategory == 0 ? 1 : 0;
            RebuildCards();
        }

        /// <summary>按当前分类重建卡面（分类切换 / 首次进入）。</summary>
        private void RebuildCards()
        {
            int category = CcSession.Current.StyleCategory;

            _title.Title = CcFacePresets.Categories[category];
            // 参考图：选「写实」时箭头在右（◅），选「风雅」时箭头在左（◆）
            _title.ArrowOnRight = category == 1;

            foreach (var card in _cards)
                card.Dispose();
            _cards.Clear();

            foreach (var preset in CcFacePresets.GetByCategory(CcSession.Current.Gender, category))
            {
                int index = preset.Index;
                var card = new CcPresetCard
                {
                    Name = preset.Name,
                    PresetIndex = preset.Index,
                    Selected = CcSession.Current.FacePresetIndex == preset.Index,
                    Size = new Float2(CardW, CardH),
                    Parent = this,
                };
                card.Activated += () => SelectPreset(index);
                _cards.Add(card);
            }
        }

        private void SelectPreset(int index)
        {
            CcSession.Current.FacePresetIndex = index;
            foreach (var card in _cards)
                card.Selected = card.PresetIndex == index;
        }

        public override void RefreshLayout()
        {
            base.RefreshLayout();

            if (Width <= 0f)
                return;

            _title.Size = new Float2(220f, 40f);
            _title.Location = new Float2(RailX + 55f, 130f);

            for (int i = 0; i < _cards.Count; i++)
            {
                _cards[i].Size = new Float2(CardW, CardH);
                _cards[i].Location = new Float2(RailX + 55f + i * (CardW + CardGap), CardsTop);
            }
        }
    }

    /// <summary>
    /// 创角第三步：捏脸（参考图 图片/4.png、5.png）。
    /// <para>
    /// 旧版把「万相集 / 分享 / 发型 / 姿势 / 导入」画成圆钮却只记日志，是假入口；
    /// 现在整块左栏换成 <see cref="CcSculptPanel"/>，真实驱动 MetaHumanCharacter：
    /// 三级导航、0–100 滑杆、左右三态联动、档位卡、色板、回溯抽屉、捏脸码。
    /// </para>
    /// </summary>
    public class CcFaceSculptPage : CcStagePage
    {
        /// <summary>
        /// 三级目录面板（面容 / 妆容 / 发型 / 体态 → 部位 → 分组），版式对齐原型
        /// <c>character-creation-v2/index.html</c>。旧的一页平铺面板已删除，不再有回退开关。
        /// </summary>
        private CcSculptPanel _v2;

        /// <summary>本页要驱动的那一具捏脸角色（归 <see cref="CcSession"/>，本页只是取用）。</summary>
        private MetaHumanCharacter _character;

        /// <summary>已经交给面板的那一具；与 <see cref="_character"/> 不同才需要重新 Bind。</summary>
        private MetaHumanCharacter _boundCharacter;

        /// <summary>
        /// 已经做过「默认只留 Ada 脸」可见性设置的那一具预览实例。
        /// <para>
        /// <see cref="AttachSculpt"/> 会被 <see cref="RefreshLayout"/> 每帧叫到，原先它在每次调用里都
        /// 重设 <c>SetSkinnedBodyVisible(false)</c> + <c>SetMetaHumanHeadVisible(true)</c>，
        /// 于是玩家在「体态」页一拖身体滑杆（面板重建 ⇒ 布局刷新）身体就被踢掉、只剩一颗头
        /// —— 用户实测"调整体型时躯干消失换成了头"。日志取证：同一秒内反复出现
        /// 「自动取景完成：身高=171.98」（头的口径）就是这条在把可见身体打回头页签模式。
        /// ⇒ 默认可见性只在**换了预览实例**时做一次。
        /// </para>
        /// </summary>
        private HundunWorld.Game.UI.Ink.Components.CharacterPreview3D _defaultedPreview;

        public CcFaceSculptPage()
        {
            BuildSculptV2();
        }

        /// <summary>
        /// 换可见身体（头 / 蒙皮身体 / 按性别身体），并立刻把当前解算结果写上去。
        /// 旧面板与三级目录面板共用这一处：两边的身体页签必须长得一样，不能各写一份。
        /// </summary>
        private void ApplyBodyMode(bool body)
        {
                if (Preview != null)
                {
                    // 2026-10-19：模板身体（body.flax）在 12:30 的重导后不可用，替换件也只有两只手；
                    // 身体页签优先用 MetaHuman 蒙皮身体（Ada_BodyPreview4，躯干齐全、可被身体参数驱动），
                    // 它没就绪时退回按性别取的完整角色 Character_1/2。头页签只留 Ada 脸（头资产自带肩颈）。
                    bool useSkinnedBody = body
                                          && HundunWorld.Game.Equipment.EquipmentDatabase.UseSkinnedBodyForPreview;
                    // 头页签只留 Ada 脸（按头自己的包围盒取景）；身体页签用蒙皮身体或按性别取的完整角色。
                    Preview.SetTemplateBodyVisible(false);
                    Preview.SetSkinnedBodyVisible(useSkinnedBody);
                    Preview.SetAnimatedBodyVisible(body && !useSkinnedBody);
                    Preview.SetMetaHumanHeadVisible(!body);
                    if (body)
                    {
                        Preview.FocusOn("whole");
                    }
                    else
                    {
                        Preview.Reframe();
                    }
                }

                // 刚露出来的身体要立刻带上当前解算结果，否则要等玩家再动一次滑杆才看得到。
                // 目标必须**现收**：页签切换会换可见身体（头 / 蒙皮身体 / 按性别身体），
                // 拿进入页面时缓存的 _writtenTargets 重指会把新身体排除在外（实测身体滑杆零像素）。
                if (!ReferenceEquals(_character, null) && _character && Preview != null)
                {
                    List<AnimatedModel> models = new List<AnimatedModel>();
                    Preview.CollectSkinnedModels(models);
                    if (models.Count > 0)
                    {
                        _character.RetargetModels(models.ToArray());
                        RememberTargets(models);
                    }
                }
        }

        /// <summary>
        /// 三级目录面板：写回目标、发型、镜头、身体模式全在这条链上，
        /// 控件按「一级 → 二级部位 → 三级分组」摆（原型 §6）。
        /// 旧的一页平铺面板已删除（2026-12-12），不再留回退开关。
        /// </summary>
        private void BuildSculptV2()
        {
            _v2 = new CcSculptPanel
            {
                Parent = this,
            };

            AttachSculpt();
            _v2.EnsureWriteTarget = AttachSculpt;

            _v2.HairColorChanged = idx => Preview?.SetHairColorIndex(idx);
            Preview?.SetHairColorIndex(CcSession.Current.HairColorIndex);

            _v2.BodyModeRequested = ApplyBodyMode;

            // 定妆：金块与面板走同一处提交（CommitPendingLook 不封存），点了立刻有回执。
            Confirm.Activated += () => _v2?.OnConfirmLook();

            // 点二级部位 → 镜头平滑过渡（头型/眉眼/鼻/唇/颈，躯干/四肢）。
            _v2.ShowSection = sectionId => Preview?.FocusOn(sectionId);

            // 上一步选的面容预设：id/名字由宿主注入（面板不认识 CcFacePresets）。
            int presetIndex = CcSession.Current.FacePresetIndex;
            _v2.IncomingPresetId = CcFacePresets.PresetIdOf(presetIndex);
            _v2.IncomingPresetName = CcFacePresets.PresetNameOf(presetIndex);

            _boundCharacter = _character;
            _v2.Bind(_character);
            _v2.ScreenshotRequested = CaptureSculptShot;
            WireServerSeal(_v2);
        }

        /// <summary>
        /// 右轨「留影」：把当前预览帧存成 PNG，落到 <c>Saved/MetaHuman/shots</c>。
        /// <para>
        /// 用预览自己的渲染任务截图，而不是整屏抓图：整屏会把左侧滑杆与右轨一起拍进去，
        /// 而留影的用途是"看这张脸"，画面上多出一排 UI 就报废了。
        /// 文件名带毫秒，连续点不会互相覆盖（旧实现按秒命名时连点两次只剩一张）。
        /// </para>
        /// </summary>
        private void CaptureSculptShot()
        {
            if (_v2 == null)
                return;

            if (Preview == null || Preview.PreviewRenderTask == null)
            {
                _v2.ReportScreenshot("留影失败：预览尚未就绪", true);
                return;
            }

            try
            {
                string dir = System.IO.Path.Combine(
                    FlaxEngine.Globals.ProjectFolder, "Saved", "MetaHuman", "shots");
                System.IO.Directory.CreateDirectory(dir);

                string name = $"cc_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png";
                string path = System.IO.Path.Combine(dir, name);
                FlaxEngine.Screenshot.Capture(Preview.PreviewRenderTask, path);
                _v2.ReportScreenshot($"已留影：{name}", false);
                FlaxEngine.Debug.Log($"[CcFaceSculptPage] 留影 -> {path}");
            }
            catch (Exception ex)
            {
                _v2.ReportScreenshot($"留影失败：{ex.Message}", true);
                FlaxEngine.Debug.LogWarning($"[CcFaceSculptPage] 留影失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 下一步/建号前把当前捏脸快照交给创建流程（不封存）。
        /// 否则未点「发布」时，捏脸值在建号那一步会被丢弃（2026-10-22 实机复现）。
        /// </summary>
        public void CommitPendingLook()
        {
            _v2?.CommitPendingLook();
        }

        /// <summary>
        /// 服务端"已发布"事件 ⇒ 通知当前活着的那块捏脸面板。
        /// <para>
        /// 只订阅一次、并按静态引用转给当前面板：页面每次导航都会新建，
        /// 若每个面板都往服务事件上挂一份，旧面板会被事件持有而永不释放，还会各自重复封存日志。
        /// </para>
        /// </summary>
        private static CcSculptPanel _sealTarget;

        private static bool _sealWired;

        private static void WireServerSeal(CcSculptPanel panel)
        {
            _sealTarget = panel;
            if (_sealWired)
            {
                return;
            }

            HundunWorld.Game.Services.MetaHumanAppearanceService.Instance.OnServerSealed += () =>
            {
                _sealTarget?.OnServerSealedByService();
            };
            _sealWired = true;
        }

        /// <summary>原型第③屏右下金块是「Space 定妆」：定妆＝把这张脸交给下一步（命名），不封存。</summary>
        protected override string ConfirmText => "定妆";

        /// <summary>捏脸同样是头肩特写（参考图 图片/4、5.png）。</summary>
        protected override float PreviewFramingScale => 0.55f;
        protected override float PreviewFramingHeight => 0.78f;

        /// <summary>
        /// 捏脸页看的就是 MetaHuman 的脸 ⇒ 不用按性别取的完整角色身体（它自带的头会遮挡）。
        /// 也不用静态模板身体：模板身体已损坏、替换件只剩手；头资产自带肩颈，足够撑起头肩特写。
        /// </summary>
        protected override bool PreviewUsesTemplateBody => false;

        /// <summary>
        /// 取（或建）整段创角共用的那一具 <see cref="MetaHumanCharacter"/>，并把它的写回目标
        /// 指到**这一页当前真正被渲染的**那颗头（预览控件没公开它的 Actor，按名字在场景里找回来）。
        /// <para>
        /// 为什么要拆成"复用对象 + 重指目标"：页面每次导航都会新建，预览的 AnimatedModel 是新一具，
        /// 而数值会话与可回溯历史必须留着。2026-10-18 实测旧做法（每次在预览的叶子 Actor 上 AddScript）
        /// 造成两件事：① 面板 #1/#2/#3 各绑一具全新对象 ⇒ 来回导航后"数据无保留"；
        /// ② 同一页内预览一旦重建 Actor，组件就成了孤儿（Flax 的 <c>Object.==</c> 比原生指针，
        /// 面板里 <c>_character == null</c> 随即为真）⇒ 拖动改值、写回一次不跑、界面一句不响。
        /// </para>
        /// <para>
        /// 反过来也不能用 <c>Load()</c> 换目标：它会连 <c>Session</c> 一起重建，等于把玩家调好的脸清空。
        /// </para>
        /// </summary>
        private void AttachSculpt()
        {
            try
            {
                CcSession session = CcSession.Current;
                AnimatedModel head = FindPreviewModelActor();

                // 写回目标由预览组件发布（它自己建的头/身体），不在场景里按名字搜 —— 搜出来的可能已销毁、
                // 属于别的页面、甚至没有骨架（2026-10-19 实测四具里两具死的、一具骨架对不上）。
                List<AnimatedModel> models = new List<AnimatedModel>();
                if (Preview != null)
                {
                    Preview.CollectSkinnedModels(models);

                    // 进页默认是头页签：只留 Ada 脸（头资产自带肩颈），取景按头自己的包围盒算。
                    // 只在**换了预览实例**时设一次：每帧重设会把「体态」页选中的身体踢回头（见 _defaultedPreview）。
                    if (!ReferenceEquals(_defaultedPreview, Preview))
                    {
                        _defaultedPreview = Preview;
                        Preview.SetTemplateBodyVisible(false);
                        Preview.SetSkinnedBodyVisible(false);
                        Preview.SetAnimatedBodyVisible(false);
                        Preview.SetMetaHumanHeadVisible(true);
                        Preview.Reframe();
                    }
                }

                if (models.Count == 0 && head != null)
                {
                    models.Add(head); // 兜底：预览还没建好时，至少别让写回目标为空
                }

                MetaHumanCharacter reuse = session.Sculpt;
                // 判活要用 Flax 的语义：托管引用还在、原生对象已销毁时按"没有"算（隐式 bool 比原生指针）。
                bool alive = !ReferenceEquals(reuse, null) && reuse;
                if (alive)
                {
                    if (models.Count > 0 && !SameTargets(models))
                    {
                        reuse.RetargetModels(models.ToArray());
                        RememberTargets(models);
                    }

                    _character = reuse;
                    HookHairStyle();
                    FlaxEngine.Debug.Log("[CcFaceSculptPage] 重绑 alive: targets=" + models.Count
                        + " head=" + (head != null ? head.Name : "<无>")
                        + " headModel=" + (head != null && head.SkinnedModel != null ? head.SkinnedModel.Path : "<无>")
                        + " servable=" + reuse.ServableHeadParameterCount + "/" + reuse.HeadParameterCount);
                    return;
                }

                Actor host = session.SculptHost;
                if (ReferenceEquals(host, null) || !host)
                {
                    host = CreateHostActor();
                    session.SculptHost = host;
                }

                if (host == null)
                {
                    FlaxEngine.Debug.LogWarning("[CcFaceSculptPage] 无可用 Actor 承载 MetaHumanCharacter");
                    _character = null;
                    return;
                }

                MetaHumanCharacter character = host.GetScript<MetaHumanCharacter>();
                if (character == null)
                {
                    character = host.AddScript<MetaHumanCharacter>();
                }

                if (character == null)
                {
                    _character = null;
                    return;
                }

                character.TemplateIds = new[] { "metahuman.face_archetype", "metahuman.body_base" };
                // 身份必须是"编辑/预览"档：LOD 政策里 `AlwaysShapeRoles = {local, editing, preview}`
                // 才会**无条件保形状**。默认值是 "remote"，而预览那具头挂在舞台上
                // （世界 y=-100000，离主相机约 1000m），距离分档直接判"超出形状档 ⇒ 整体不写形状"
                // ⇒ 滑杆就算落地也会被压掉（2026-10-17 与"Adjust 不落地"叠在一起，症状是零反应）。
                character.CharacterRole = "editing";
                if (models.Count > 0)
                {
                    // 组件在常驻宿主上，所以写回目标必须点名 —— 宿主自己那棵树里没有头也没有身体。
                    character.TargetModels = models.ToArray();
                    RememberTargets(models);
                }

                character.Load();

                session.Sculpt = character;
                _character = character;
                HookHairStyle();

                // #57 定罪用：绑到谁身上、写回目标有几具、头里有多少个形状通道。
                // 只打"成功"没用的——历史上这一路径静默绑到了身体（Character_1），捏脸照样"全绿但无效果"。
                var asset = head != null ? head.SkinnedModel : null;
                FlaxEngine.Debug.Log(
                    "[CcFaceSculptPage] 宿主=" + (host != null ? host.Name : "<null>")
                    + " | 写回目标数=" + models.Count
                    + " | 头=" + (head != null ? head.Name : "<无>")
                    + " | 资产=" + (asset != null ? asset.Path : "<无>")
                    + " | 形状通道=" + (asset != null && asset.BlendShapes != null ? asset.BlendShapes.Length.ToString() : "0")
                    + $" | 承载参数 {character.ServableHeadParameterCount}/{character.HeadParameterCount}");
            }
            catch (Exception ex)
            {
                FlaxEngine.Debug.LogError($"[CcFaceSculptPage] 绑定 MetaHumanCharacter 失败: {ex}");
                _character = null;
            }
        }

        /// <summary>
        /// 发型（hair.style）→ 预览换模。角色挂在常驻宿主上、不在预览父级链里，所以这里主动推；
        /// 订阅 OnApplied 覆盖滑杆/回溯/载入 look 三条来路。
        /// </summary>
        private void HookHairStyle()
        {
            if (_character == null)
            {
                return;
            }

            _character.OnApplied -= OnCharacterApplied;
            _character.OnApplied += OnCharacterApplied;
            Preview?.SetHairStyle(_character.HairStyle);
        }

        private void OnCharacterApplied(MetaHuman.MetaHumanSolution solution, bool full)
        {
            Preview?.SetHairStyle(_character != null ? _character.HairStyle : 0);
        }

        /// <summary>在已加载场景里找预览那具 AnimatedModel（父级名含 CharacterPreview3D 者优先）。</summary>
        private static AnimatedModel FindPreviewModelActor()
        {
            AnimatedModel fallback = null;
            for (int i = 0; i < Level.ScenesCount; i++)
            {
                // 必须写全限定名：本文件在 HundunWorld.Game.UI.* 命名空间下，
                // 简单名 Scene 会先撞上兄弟命名空间 HundunWorld.Game.Scene（CS0118）。
                FlaxEngine.Scene scene = Level.GetScene(i);
                if (scene == null || scene.Name == "TransitionScene")
                    continue;

                // **优先找"预览里的头"**：MetaHumanCharacter 的 morph 只能写在 MetaHuman 头上，
                // 而身体（Character_1/2）是另一套骨架、写了也看不出变化。
                // 这具头由 CharacterPreview3D 创建，名字固定含 CharacterPreview3D_Head（见 §170）。
                AnimatedModel head = FindModelIn(scene, false, "CharacterPreview3D_Head");
                if (head != null)
                    return head;

                AnimatedModel preview = FindModelIn(scene, true, null);
                if (preview != null)
                    return preview;

                if (fallback == null)
                    fallback = FindModelIn(scene, false, null);
            }
            return fallback;
        }


        /// <summary>上一次点名给组件的那批写回目标（判"要不要重指点"用，按引用比）。</summary>
        private readonly List<AnimatedModel> _writtenTargets = new List<AnimatedModel>();

        private bool SameTargets(List<AnimatedModel> models)
        {
            if (_writtenTargets.Count != models.Count)
            {
                return false;
            }

            for (int i = 0; i < models.Count; i++)
            {
                if (!ReferenceEquals(_writtenTargets[i], models[i]))
                {
                    return false;
                }
            }

            return true;
        }

        private void RememberTargets(List<AnimatedModel> models)
        {
            _writtenTargets.Clear();
            for (int i = 0; i < models.Count; i++)
            {
                _writtenTargets.Add(models[i]);
            }
        }

        private static AnimatedModel FindModelIn(Actor root, bool onlyPreview, string nameContains = null)
        {
            if (root == null)
                return null;

            AnimatedModel model = root as AnimatedModel;
            if (model != null)
            {
                bool nameOk = string.IsNullOrEmpty(nameContains)
                              || (model.Name != null && model.Name.Contains(nameContains));
                if (nameOk)
                {
                    if (!onlyPreview)
                        return model;

                    Actor parent = model.Parent;
                    if (parent != null && parent.Name != null && parent.Name.Contains("CharacterPreview3D"))
                        return model;
                }
            }

            Actor[] children = root.Children;
            if (children != null)
            {
                for (int i = 0; i < children.Length; i++)
                {
                    AnimatedModel found = FindModelIn(children[i], onlyPreview, nameContains);
                    if (found != null)
                        return found;
                }
            }

            return null;
        }

        private static Actor CreateHostActor()
        {
            FlaxEngine.Scene target = null;
            for (int i = 0; i < Level.ScenesCount; i++)
            {
                FlaxEngine.Scene scene = Level.GetScene(i);
                if (scene != null && scene.Name != "TransitionScene")
                {
                    target = scene;
                    break;
                }
            }

            EmptyActor host = new EmptyActor { Name = "MetaHumanSculptHost" };
            if (target != null)
                Level.SpawnActor(host, target);
            return host;
        }

        public override void RefreshLayout()
        {
            base.RefreshLayout();

            if (Width <= 0f || _v2 == null)
                return;

            // 预览那颗头可能是晚一步才随页面建出来的，所以每次布局都再确认一次写回目标；
            // 只有换成了另一具角色才重绑面板（Bind 会整表重建，不能每帧做）。
            AttachSculpt();
            if (!ReferenceEquals(_character, _boundCharacter))
            {
                _boundCharacter = _character;
                _v2.Bind(_character);
            }

            // 三级面板不是一块灰板：左栏浮在人物旁边、右轨贴屏幕右边、底部条压在画面下沿，
            // 所以它要铺满整页自己排（原型 §2 的版式），而不是缩在 PreviewX 左边那一块。
            _v2.Bounds = new Rectangle(0f, 0f, Mathf.Max(Width, 1f), Mathf.Max(Height, 1f));
            _v2.RefreshLayout();
        }
    }

    /// <summary>
    /// 创角最后一步：命名（沿用同一舞台版式）。
    /// <para>
    /// 参考图未给出命名页，故只沿用其舞台语言（雾白底 / 左侧留白 / 右下确认块），
    /// 并且**不再提供门派选择**：出身门派由角色进入游戏后自行创建或加入时才显示。
    /// </para>
    /// </summary>
    public class CcNamePage : CcStagePage
    {
        private const float FieldW = 420f;

        private Label _titleLabel;
        private Panel _fieldWrap;
        private TextBox _nameInput;
        private Label _countLabel;
        private Label _hintLabel;
        private CcHint _randomHint;
        private CcNamingOptionRow _styleRow;
        private CcNamingOptionRow _lengthRow;
        private CcNameCandidateCard[] _candidateCards;
        private Label _meaningLabel;
        private Label _sourceLabel;
        private CcHint _refreshHint;
        private CcNameCandidate[] _candidates;
        private int _selectedCandidate = -1;
        private bool _suppressNameChanged;

        /// <summary>
        /// 定妆摘要的标题与取值（原型 .sum）。四行：性别 / 体型 / 面容 / 发型。
        /// 体型是 2026-12-14 新增的一档（男女各两档），所以这里从三行扩成四行；
        /// 妆容仍不写死——底妆与唇色还没合成一条可读的文案，编一句"底妆 12"就是假数据。
        /// </summary>
        private readonly Label[] _sumCaptions = new Label[4];
        private readonly Label[] _sumValues = new Label[4];

        /// <summary>定妆屏的两个真实动作（不是占位）：复刻码进剪贴板、留影落盘到 Saved/MetaHuman/shots。</summary>
        private CcHint _copyCodeHint;
        private CcHint _shootHint;
        private Label _actionStatus;

        /// <summary>当前输入的角色名。</summary>
        public string CharacterName => _nameInput != null ? _nameInput.Text : CcSession.Current.CharacterName;

        public CcNamePage()
        {
            _titleLabel = NewLabel("姓 名", InkWashTheme.FontRole.Heading, 20f, CcPalette.InkText);

            _fieldWrap = new Panel
            {
                BackgroundColor = new Color(1f, 1f, 1f, 0.55f),
                Parent = this,
            };

            _nameInput = new TextBox
            {
                Text = CcSession.Current.CharacterName,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 22f),
                TextColor = CcPalette.InkText,
                BackgroundColor = Color.Transparent,
                MaxLength = 6,
                Parent = _fieldWrap,
            };
            _nameInput.TextChanged += () =>
            {
                if (_suppressNameChanged)
                    return;
                OnManualNameChanged();
            };

            _countLabel = new Label
            {
                Text = $"{_nameInput.Text.Length}/6",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, 13f),
                TextColor = CcPalette.InkIdle,
                Parent = _fieldWrap,
            };

            _hintLabel = NewLabel("汉字二至六字；亦兼容字母与数字，最终名以服务器创建结果为准", InkWashTheme.FontRole.Body, 12f, CcPalette.InkIdle);

            // 定妆屏摘要（原型第④屏 .sum）：性别 / 体型 / 面容 / 发型。
            string[] captions = { "性 别", "体 型", "面 容", "发 型" };
            for (int i = 0; i < captions.Length; i++)
            {
                _sumCaptions[i] = NewLabel(captions[i], InkWashTheme.FontRole.Body, 13f, CcPalette.InkIdle);
                _sumValues[i] = NewLabel(string.Empty, InkWashTheme.FontRole.Heading, 13f, CcPalette.InkText);
            }

            _copyCodeHint = new CcHint
            {
                Text = "复刻码",
                Key = "V",
                TextColor = CcPalette.TextGold,
                Parent = this,
            };
            _copyCodeHint.Activated += CopyFaceCode;

            _shootHint = new CcHint
            {
                Text = "留影",
                Key = "P",
                TextColor = CcPalette.InkText,
                Parent = this,
            };
            _shootHint.Activated += CaptureShot;

            _actionStatus = NewLabel(string.Empty, InkWashTheme.FontRole.Body, 12f, CcPalette.InkIdle);

            _styleRow = new CcNamingOptionRow(new[] { "风雅", "英武", "清远" });
            _styleRow.Parent = this;
            _styleRow.SelectedChanged += _ => GenerateCandidates();

            _lengthRow = new CcNamingOptionRow(new[] { "不限", "单名", "双名" });
            _lengthRow.Parent = this;
            _lengthRow.SelectedChanged += _ => GenerateCandidates();

            _candidateCards = new CcNameCandidateCard[3];
            for (int i = 0; i < _candidateCards.Length; i++)
            {
                var card = new CcNameCandidateCard { Parent = this };
                int index = i;
                card.Chosen += chosen => SelectCandidate(Array.IndexOf(_candidateCards, chosen));
                _candidateCards[i] = card;
            }

            _meaningLabel = NewLabel(string.Empty, InkWashTheme.FontRole.Body, 12f, CcPalette.InkText);
            _sourceLabel = NewLabel(string.Empty, InkWashTheme.FontRole.Body, 11f, CcPalette.InkIdle);

            _randomHint = new CcHint
            {
                Text = "天机赐名",
                Key = "R",
                TextColor = CcPalette.TextGold,
                Parent = this,
            };
            _randomHint.Activated += GenerateCandidates;

            _refreshHint = new CcHint
            {
                Text = "换一批",
                TextColor = CcPalette.InkText,
                Parent = this,
            };
            _refreshHint.Activated += GenerateCandidates;

            GenerateCandidates();
            ApplyValidation(ChineseNaming.Validate(_nameInput.Text));
        }

        /// <summary>命名页关闭基类空格确认；输入框聚焦时不把空格当作「下一步」。</summary>
        protected override bool ConfirmOnSpace => false;

        protected override string ConfirmText => "踏入江湖";

        private Label NewLabel(string text, InkWashTheme.FontRole role, float fontSize, Color color)
        {
            return new Label
            {
                Text = text,
                Font = InkRenderHelper.GetFontRef(role, fontSize),
                TextColor = color,
                Parent = this,
            };
        }

        protected override bool CanConfirm()
        {
            var validation = ChineseNaming.Validate(_nameInput.Text);
            ApplyValidation(validation);
            if (!validation.IsValid)
                return false;

            CcSession.Current.CharacterName = validation.NormalizedName;
            if (!string.Equals(_nameInput.Text, validation.NormalizedName, StringComparison.Ordinal))
                SetNameText(validation.NormalizedName);
            return true;
        }

        protected override void HandleShortcuts()
        {
            base.HandleShortcuts();

            // 基类已关闭空格确认；仅在输入框未聚焦时把空格作为“踏入江湖”快捷键。
            if (!(_nameInput != null && _nameInput.IsFocused) && Input.GetKeyDown(KeyboardKeys.Spacebar))
            {
                RequestConfirm();
                return;
            }

            // 正在输入名字时，R 是正文；Enter 只在格式通过时提交，不抢输入法/编辑键。
            if (_nameInput != null && _nameInput.IsFocused)
            {
                if (Input.GetKeyDown(KeyboardKeys.Return) && Confirm != null)
                {
                    var validation = ChineseNaming.Validate(_nameInput.Text);
                    if (validation.IsValid)
                        RequestConfirm();
                    else
                        ApplyValidation(validation);
                }
                return;
            }

            if (Input.GetKeyDown(KeyboardKeys.R))
                GenerateCandidates();
            for (int i = 0; i < 3; i++)
            {
                if (Input.GetKeyDown(KeyboardKeys.Alpha1 + i))
                    SelectCandidate(i);
            }

            // 定妆动作的键位提示与真实响应必须成对：只画键帽不响应等于假入口。
            if (Input.GetKeyDown(KeyboardKeys.V))
                CopyFaceCode();
            if (Input.GetKeyDown(KeyboardKeys.P))
                CaptureShot();
        }

        private void GenerateCandidates()
        {
            if (_candidateCards == null || _styleRow == null || _lengthRow == null)
                return;

            var options = new CcNamingOptions
            {
                Gender = CcSession.Current.Gender,
                Style = (CcNamingStyle)_styleRow.Selected,
                Length = (CcGivenNameLength)_lengthRow.Selected,
                AllowCompoundSurnames = true,
            };

            var previous = new List<string>();
            if (_candidates != null)
            {
                foreach (var candidate in _candidates)
                {
                    if (candidate != null)
                        previous.Add(candidate.FullName);
                }
            }

            _candidates = ChineseNaming.GenerateCandidates(options, 3, Random.Shared, previous).ToArray();
            _selectedCandidate = -1;
            for (int i = 0; i < _candidateCards.Length; i++)
                _candidateCards[i].Bind(i < _candidates.Length ? _candidates[i] : null, false);

            _meaningLabel.Text = "点击候选名落笔；也可直接在题名栏手写";
            _sourceLabel.Text = $"百家姓与 {ChineseNaming.CommonCharacterCount} 通用字为底 · 精选 {ChineseNaming.NamingCharacterCount} 个名字字";
            if (_meaningLabel.Font != null)
                _meaningLabel.Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f, _meaningLabel.Text);
            if (_sourceLabel.Font != null)
                _sourceLabel.Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f, _sourceLabel.Text);
        }

        private void SelectCandidate(int index)
        {
            if (_candidates == null || index < 0 || index >= _candidates.Length || _candidates[index] == null)
                return;

            _selectedCandidate = index;
            for (int i = 0; i < _candidateCards.Length; i++)
            {
                if (_candidateCards[i].Candidate != null)
                    _candidateCards[i].Selected = i == index;
            }

            var candidate = _candidates[index];
            SetNameText(candidate.FullName);
            _meaningLabel.Text = candidate.Meaning;
            _sourceLabel.Text = candidate.Source;
            _meaningLabel.Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f, candidate.Meaning);
            _sourceLabel.Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f, candidate.Source);
        }

        private void OnManualNameChanged()
        {
            _selectedCandidate = -1;
            if (_candidateCards != null)
            {
                foreach (var card in _candidateCards)
                    card.Selected = false;
            }

            string name = _nameInput.Text ?? string.Empty;
            CcSession.Current.CharacterName = name;
            ApplyValidation(ChineseNaming.Validate(name));

            if (_meaningLabel != null)
            {
                _meaningLabel.Text = "手写题名 · 可继续修改，或点上方候选直接采用";
                _sourceLabel.Text = "格式校验不代表已查重；创建时由服务器判定重名与敏感词";
                _meaningLabel.Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f, _meaningLabel.Text);
                _sourceLabel.Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f, _sourceLabel.Text);
            }
        }

        private void SetNameText(string name)
        {
            _suppressNameChanged = true;
            try
            {
                _nameInput.Text = name;
            }
            finally
            {
                _suppressNameChanged = false;
            }

            CcSession.Current.CharacterName = name;
            ApplyValidation(ChineseNaming.Validate(name));
        }

        private void ApplyValidation(CcNameValidationResult validation)
        {
            if (_countLabel != null)
            {
                int length = (_nameInput.Text ?? string.Empty).Length;
                _countLabel.Text = $"{length}/{CcNameDataLength}";
                _countLabel.Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, 13f, _countLabel.Text);
            }

            if (_hintLabel != null && validation != null)
            {
                _hintLabel.Text = validation.Message;
                _hintLabel.TextColor = !string.IsNullOrEmpty(validation.NormalizedName) && !validation.IsValid
                    ? CcPalette.SealRed
                    : validation.ContainsOutsideCommonTable ? CcPalette.TextGold
                    : validation.IsValid ? new Color(0.55f, 0.76f, 0.61f) : CcPalette.InkIdle;
                _hintLabel.Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f, _hintLabel.Text);
            }
        }

        private const int CcNameDataLength = 6;

        /// <summary>把性别 / 体型 / 面容 / 发型四行摘要刷新成当前会话值（值不来自界面控件的残留状态）。</summary>
        private void RefreshSummary()
        {
            CcSession session = CcSession.Current;
            _sumValues[0].Text = session.Gender == 1 ? "女" : "男";

            // 体型档位：男女各两档，界面标签是"甲/乙"（不用身高当标签——两档的身高差只有 1cm 级，
            // 真正不同的是围度，拿身高命名会误导）。
            string[] shapeLabels = { "甲", "乙" };
            int slot = Mathf.Clamp(session.BodyShapeSlot, 0, shapeLabels.Length - 1);
            _sumValues[1].Text = shapeLabels[slot];

            int category = Mathf.Clamp(session.StyleCategory, 0, CcFacePresets.Categories.Length - 1);
            string presetName = session.FacePresetIndex >= 0
                ? CcFacePresets.PresetNameOf(session.FacePresetIndex)
                : "未选（保持中性）";
            _sumValues[2].Text = CcFacePresets.Categories[category] + " · " + presetName;

            _sumValues[3].Text = HairStyleCatalog.NameFor(HairStyleCatalog.Clamp(session.HairStyleIndex));
        }

        /// <summary>
        /// 复刻码：把这一整段创角调出来的脸编成 <c>MHF1-</c> 串放进剪贴板。
        /// 与捏脸页「复刻码」同一条导出链（角色层 ExportFaceCode），不另写一套编码。
        /// </summary>
        private void CopyFaceCode()
        {
            var character = CcSession.Current.Sculpt;
            if (character == null)
            {
                SetActionStatus("复刻码不可用：本次创角还没有可导出的捏脸会话", true);
                return;
            }

            try
            {
                string code = character.ExportFaceCode();
                if (string.IsNullOrEmpty(code))
                {
                    SetActionStatus("复刻码导出失败：会话里没有可编码的差量", true);
                    return;
                }

                Clipboard.Text = code;
                SetActionStatus($"复刻码已复制（{code.Length} 字符）", false);
            }
            catch (Exception ex)
            {
                SetActionStatus("写剪贴板失败：" + ex.Message, true);
            }
        }

        /// <summary>定妆留影：与捏脸页同一处落盘目录，命名前缀区分（定妆屏用 <c>confirm_</c>）。</summary>
        private void CaptureShot()
        {
            if (Preview == null || Preview.PreviewRenderTask == null)
            {
                SetActionStatus("留影失败：预览尚未就绪", true);
                return;
            }

            try
            {
                string dir = System.IO.Path.Combine(FlaxEngine.Globals.ProjectFolder, "Saved", "MetaHuman", "shots");
                System.IO.Directory.CreateDirectory(dir);

                string name = $"confirm_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png";
                FlaxEngine.Screenshot.Capture(Preview.PreviewRenderTask, System.IO.Path.Combine(dir, name));
                SetActionStatus($"已留影：{name}", false);
            }
            catch (Exception ex)
            {
                SetActionStatus("留影失败：" + ex.Message, true);
            }
        }

        private void SetActionStatus(string text, bool warn)
        {
            if (_actionStatus == null)
                return;

            _actionStatus.Text = text;
            _actionStatus.TextColor = warn ? CcPalette.SealRed : CcPalette.InkIdle;
        }

        public override void RefreshLayout()
        {
            base.RefreshLayout();

            if (Width <= 0f)
                return;

            RefreshSummary();

            float x = RailX + 55f;
            float compact = Height < 820f ? -28f : 0f;
            float y = Mathf.Max(92f, Height * 0.205f + compact);
            float panelW = Mathf.Min(620f, Width - x - 330f);
            if (panelW < FieldW)
                panelW = FieldW;

            _titleLabel.Location = new Float2(x, y);
            _titleLabel.Size = new Float2(panelW, 26f);

            // 蓝框姓名区：标题、输入框与计数都留出更舒展的纵向空间。
            _fieldWrap.Location = new Float2(x, y + 36f);
            _fieldWrap.Size = new Float2(panelW, 62f);

            _nameInput.Location = new Float2(14f, 15f);
            _nameInput.Size = new Float2(panelW - 80f, 32f);
            _countLabel.Location = new Float2(panelW - 60f, 24f);
            _countLabel.Size = new Float2(50f, 18f);

            _hintLabel.Location = new Float2(x, y + 104f);
            _hintLabel.Size = new Float2(panelW, 30f);

            float optionsTop = y + 140f;
            _styleRow.Location = new Float2(x, optionsTop);
            _styleRow.Size = new Float2(_styleRow.PreferredWidth, 28f);
            _lengthRow.Location = new Float2(x + _styleRow.PreferredWidth + 24f, optionsTop);
            _lengthRow.Size = new Float2(_lengthRow.PreferredWidth, 28f);

            float cardsTop = optionsTop + 40f;
            float gap = 10f;
            float cardW = (panelW - gap * 2f) / 3f;
            for (int i = 0; i < _candidateCards.Length; i++)
            {
                _candidateCards[i].Location = new Float2(x + i * (cardW + gap), cardsTop);
                _candidateCards[i].Size = new Float2(cardW, 68f);
            }

            _randomHint.Location = new Float2(x, cardsTop + 80f);
            _randomHint.ApplyWidth();
            _refreshHint.Location = new Float2(x + 132f, cardsTop + 80f);
            _refreshHint.ApplyWidth();

            _meaningLabel.Location = new Float2(x, cardsTop + 108f);
            _meaningLabel.Size = new Float2(panelW, 20f);
            _sourceLabel.Location = new Float2(x, cardsTop + 130f);
            _sourceLabel.Size = new Float2(panelW, 18f);

            // 蓝框定妆摘要：每一行加高，避免四行文字挤在一起。
            const float summaryRowHeight = 34f;
            float sumTop = cardsTop + 172f;
            bool showSummary = Height >= 800f;
            for (int i = 0; i < _sumCaptions.Length; i++)
            {
                _sumCaptions[i].Visible = showSummary;
                _sumValues[i].Visible = showSummary;
                _sumCaptions[i].Location = new Float2(x, sumTop + i * summaryRowHeight);
                _sumCaptions[i].Size = new Float2(60f, 26f);
                _sumValues[i].Location = new Float2(x + 72f, sumTop + i * summaryRowHeight);
                _sumValues[i].Size = new Float2(panelW, 26f);
            }

            // 定妆动作条（复刻码 / 留影）与回执：贴在摘要下方。
            // 高度不足时跟着摘要一起收起，而不是叠在候选卡上。
            float actionTop = sumTop + _sumCaptions.Length * summaryRowHeight + 6f;
            if (_copyCodeHint != null)
            {
                _copyCodeHint.Visible = showSummary;
                _copyCodeHint.Location = new Float2(x, actionTop);
                _copyCodeHint.ApplyWidth();
            }

            if (_shootHint != null)
            {
                _shootHint.Visible = showSummary;
                _shootHint.Location = new Float2(x + 118f, actionTop);
                _shootHint.ApplyWidth();
            }

            if (_actionStatus != null)
            {
                _actionStatus.Visible = showSummary;
                _actionStatus.Location = new Float2(x, actionTop + 26f);
                _actionStatus.Size = new Float2(panelW, 20f);
            }
        }
    }
}
