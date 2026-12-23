using FlaxEngine;
using FlaxEngine.GUI;
using Game.UI.Character;
using HundunWorld.Game.Services;
using HundunWorld.Game.UI.StyleSystem;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using System;
using System.Collections.Generic;

namespace HundunWorld.Game.UI.Ink.Pages.CharacterCreation
{
    /// <summary>
    /// 门派显示名。
    /// 创角阶段**不再选择门派**，因此新建角色的 <see cref="Profession"/> 恒为
    /// <see cref="Profession.None"/>，此时选角行不显示门派一行；
    /// 待角色进入游戏、创建或加入门派后，这里提供名字用于展示。
    /// </summary>
    public static class CcSectNames
    {
        /// <summary>
        /// 门派/职业字段是否是「没有门派」的占位：空串、<c>None</c>、<c>Null</c>、<c>0</c>。
        /// 服务端把枚举直接序列化进字符串字段时，未入门派就会带出这些字面量。
        /// </summary>
        public static bool IsUnknown(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return true;

            string text = raw.Trim();
            return string.Equals(text, "None", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(text, "Null", StringComparison.OrdinalIgnoreCase)
                   || text == "0";
        }

        /// <summary>
        /// 界面展示用的门派名清洗：未入门派（含服务端带出的 <c>None</c>）统一显示为破折号「—」，
        /// 避免界面上出现中英混杂的占位词。调用方若要别的空态文案，先用 <see cref="IsUnknown"/> 判断。
        /// </summary>
        public static string Display(string raw)
        {
            return IsUnknown(raw) ? "—" : raw.Trim();
        }

        /// <summary>取门派名；无门派返回空串（调用方据此决定是否显示）。</summary>
        public static string Get(Profession profession)
        {
            return profession switch
            {
                Profession.None => string.Empty,
                Profession.Shaolin => "少林寺",
                Profession.Wudang => "武当派",
                Profession.Emei => "峨眉派",
                Profession.Huashan => "华山派",
                Profession.Xiaoyao => "逍遥派",
                Profession.Gaibang => "丐帮",
                Profession.Mingjiao => "明教",
                Profession.Tangmen => "唐门",
                Profession.Wudu => "五毒教",
                Profession.Tianshan => "天山派",
                Profession.Murong => "慕容世家",
                Profession.Duan => "段氏皇族",
                Profession.Xingxiu => "星宿派",
                Profession.Lingjiu => "灵鹫宫",
                Profession.Riyue => "日月神教",
                _ => string.Empty,
            };
        }
    }

    /// <summary>
    /// 选角页的一行角色：首字圆章 + 名字 + 等级，已入门派者再补一行门派。
    /// </summary>
    internal class CcRoleRow : ContainerControl
    {
        private const float NameFontSize = 22f;
        private const float SubFontSize = 13f;
        private bool _pressed;

        /// <summary>本行对应的角色数据。</summary>
        public CharacterInfo Role;

        /// <summary>角色名。</summary>
        public string RoleName = string.Empty;

        /// <summary>等级。</summary>
        public int Level;

        /// <summary>门派名；空串表示尚未入门派，不显示该行。</summary>
        public string SectName = string.Empty;

        /// <summary>是否选中。</summary>
        public bool Selected;

        /// <summary>点击本行。</summary>
        public event Action Activated;

        public CcRoleRow()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            Size = new Float2(420f, 84f);
        }

        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            if (button != MouseButton.Left)
                return false;

            // 必须先走 base：Flax 靠它建立鼠标捕获。不调 base 时 down 会到本行、
            // up 却派发给外层（页面/压暗层），_pressed 永远悬着，点击等于没反应。
            base.OnMouseDown(location, button);
            _pressed = true;

            // 按下即选中：捕获仍可能被上层抢走，不能把选择押在 up 上。
            Activated?.Invoke();
            return true;
        }

        public override bool OnMouseUp(Float2 location, MouseButton button)
        {
            base.OnMouseUp(location, button);

            if (!_pressed)
                return false;
            _pressed = false;
            return true;
        }

        public override void Draw()
        {
            if (Width <= 0f || Height <= 0f)
            {
                base.Draw();
                return;
            }

            bool hasSect = !string.IsNullOrEmpty(SectName);
            CcDraw.VerticalColorGradient(Float2.Zero, Width, Height, CcPalette.CardTop, CcPalette.CardBottom, 8);

            var avatarCenter = new Float2(42f, Height * 0.5f);
            InkRenderHelper.FillCircle(avatarCenter, 24f, new Color(0.16f, 0.17f, 0.20f, 0.88f));
            string initial = string.IsNullOrEmpty(RoleName) ? "侠" : RoleName.Substring(0, 1);
            CcDraw.Text(initial, new Rectangle(avatarCenter.X - 24f, avatarCenter.Y - 24f, 48f, 48f),
                InkWashTheme.FontRole.Display, 24f, CcPalette.BrushGold);

            float textX = 80f;
            float nameY = hasSect ? 14f : (Height - NameFontSize) * 0.5f;
            CcDraw.Text(RoleName, new Rectangle(textX, nameY, Width - textX - 20f, 30f),
                InkWashTheme.FontRole.Display, NameFontSize, Selected ? CcPalette.TextGold : CcPalette.InkText, TextAlignment.Near);

            if (hasSect)
                CcDraw.Text(SectName, new Rectangle(textX, 50f, 200f, 20f),
                    InkWashTheme.FontRole.Body, SubFontSize, CcPalette.InkIdle, TextAlignment.Near);

            CcDraw.Text($"Lv.{Level}", new Rectangle(Width - 90f, hasSect ? 50f : Height * 0.5f - 10f, 70f, 20f),
                InkWashTheme.FontRole.Number, SubFontSize, CcPalette.InkIdle, TextAlignment.Far);

            var border = new Rectangle(0f, 0f, Width - 1f, Height - 1f);
            InkRenderHelper.DrawRoundedRectangle(border, InkWashTheme.RadiusMd,
                Selected ? CcPalette.BrushGold : new Color(CcPalette.InkText.R, CcPalette.InkText.G, CcPalette.InkText.B, 0.18f),
                Selected ? 1.8f : 1f);

            if (Selected)
            {
                // 右上角选中标记：青色圆点（原朱红方点）。
                InkRenderHelper.FillCircle(new Float2(Width - 20f, 20f), 7f, InkWashTheme.JadeBright);
            }

            base.Draw();
        }
    }

    /// <summary>
    /// 角色选择页（登录后首屏）：与创角流程同一套雾白舞台语言。
    /// <para>
    /// 只负责呈现与交互，网络动作（拉列表 / 进入游戏 / 删除）由流程宿主订阅本页面事件后代做，
    /// 页面本身只从 <see cref="CharacterManager"/> 读取快照并订阅列表刷新。
    /// </para>
    /// <para>
    /// 「删除」是模态确认：点一次只弹 <see cref="CcConfirmDialog"/>（写明要删哪个角色、不可撤销），
    /// 在弹框里确认才发 <see cref="DeleteRequested"/>。弹框开着时空格（进入游戏）与 N（创建角色）
    /// 都被闸住，Esc 走中央链路先关弹框（<see cref="IInkEscapeInterceptor"/>）。
    /// </para>
    /// </summary>
    public class CcRoleListPage : CcStagePage, IInkEscapeInterceptor
    {
        /// <summary>角色数量上限，与服务端 <c>UserCharacterManagerGrain.MAX_CHARACTER_COUNT</c> 保持一致。</summary>
        public const int MaxRoles = 5;

        /// <summary>
        /// 选角页取景：全身页默认系数 2.0 机位偏远、角色占比偏小（比例不协调），
        /// 这里按"再拉近 30%"收到 1.4（距离 = 自动取景基准 × 1.4）。
        /// </summary>
        protected override float PreviewFramingScale => 1.4f;

        /// <summary>
        /// 取景焦点放到身高的 75%（略高于躯干中央）：全身页默认 1.0 对准头顶，
        /// 放大到 1.4 后脚会出画；0.75 让站位仍偏画面下半，但头顶到脚趾完整入画。
        /// </summary>
        protected override float PreviewFramingHeight => 0.75f;

        private const float RowW = 420f;
        private const float RowH = 84f;
        private const float RowGap = 14f;
        private const float RowsTop = 210f;

        private readonly List<CcRoleRow> _rows = new List<CcRoleRow>();

        private CcHint _createHint;
        private CcHint _deleteHint;
        private CcHint _logoutHint;
        private Label _titleLabel;
        private Label _emptyLabel;
        private CharacterInfo _selected;

        /// <summary>删除确认弹框（常驻一个，打开时抬到最上层）。</summary>
        private CcConfirmDialog _deleteDialog;

        /// <summary>弹框里确认要删的那个角色：弹框打开时锁定，之后选中项再变也不会删错。</summary>
        private CharacterInfo _deleteTarget;

        /// <summary>
        /// 当前正在异步加载装备外观的角色 ID（0 = 没有在途请求）。
        /// 防止"选中角色 A → 立即切换到 B → A 的加载结果迟到并覆盖 B 预览"的竞态。
        /// </summary>
        private ulong _pendingEquipCharacterId;

        /// <summary>点击「创建角色」。</summary>
        public event Action CreateRequested;

        /// <summary>确认进入某个角色。</summary>
        public event Action<CharacterInfo> EnterRequested;

        /// <summary>删除当前选中角色。</summary>
        public event Action<CharacterInfo> DeleteRequested;

        /// <summary>退出登录回到登录页（旧选角界面的「返回登录」，缺了就没有回头路）。</summary>
        public event Action LogoutRequested;

        public CcRoleListPage()
        {
            _titleLabel = new Label
            {
                Text = "行 囊",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 30f),
                TextColor = CcPalette.InkText,
                Parent = this,
            };

            _emptyLabel = new Label
            {
                Text = "尚无侠客，创建一位以入江湖",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 16f),
                TextColor = CcPalette.InkIdle,
                Parent = this,
            };

            _createHint = new CcHint
            {
                Key = "N",
                Text = "创建角色",
                TextColor = CcPalette.TextGold,
                Parent = this,
            };
            _createHint.Activated += () => CreateRequested?.Invoke();

            _deleteHint = new CcHint
            {
                Text = "删除",
                TextColor = CcPalette.InkIdle,
                Parent = this,
            };
            _deleteHint.Activated += OnDeleteClicked;

            _logoutHint = new CcHint
            {
                Text = "退出登录",
                TextColor = CcPalette.InkIdle,
                Parent = this,
            };
            _logoutHint.Activated += () => LogoutRequested?.Invoke();

            // 删除确认弹框：建在页面里（不是外壳叠加层），随页面一起生灭。
            // 注意它是构造期先加的，之后 Rebuild 加的角色行会排在它上面 —— Show 时再抬一次。
            _deleteDialog = new CcConfirmDialog { Parent = this };
            _deleteDialog.Confirmed += OnDeleteConfirmed;
            // 取消只是清掉待删目标：弹框自己已经收起，这里不用再调 Hide。
            _deleteDialog.Cancelled += () => _deleteTarget = null;

            ConfirmRequested += OnConfirm;

            // 订阅装备快照回包：选角页没有 LocalPlayerActor，只能靠这个事件拿到服务端权威装备数据。
            HundunWorld.Game.Network.Handlers.RoleEquipmentSyncHandler.SnapshotReceived += OnEquipmentSnapshotReceived;

            var manager = CharacterManager.Instance;
            if (manager != null)
            {
                // 新建 / 上次进入的角色作为初始高亮；列表里没有该行时回落到第一行。
                _keepSelected = manager.SelectedCharacter;
                manager.CharacterListUpdated += OnListUpdated;
                Rebuild(manager.CharacterList);
            }
        }

        protected override string ConfirmText => "进入游戏";

        /// <summary>选角是这条链的首屏，没有可回退的上一屏，故不画「返回」与「«」。</summary>
        protected override bool NeedsBackHint => false;

        /// <summary>删除确认框开着时，空格（进入游戏）与页面快捷键全部让位。</summary>
        protected override bool IsModalOpen => _deleteDialog != null && _deleteDialog.IsOpen;

        /// <summary>N 创建角色（与「创建角色」提示上的键帽一致）。</summary>
        protected override void HandleShortcuts()
        {
            if (IsModalOpen)
                return;

            if (Input.GetKeyDown(KeyboardKeys.N))
                CreateRequested?.Invoke();
        }

        /// <summary>
        /// 删除确认框开着时吃掉 Esc：它是危险操作框，按 ds-dialog 规范必须显式点按钮才关，
        /// 也不允许被"退回上层"顺手顶掉（吞掉返回 true，中央链路就不再往下走）。
        /// </summary>
        public bool TryConsumeEscape()
        {
            return IsModalOpen;
        }

        private void OnConfirm()
        {
            if (_selected != null)
                EnterRequested?.Invoke(_selected);
            else
                CreateRequested?.Invoke();
        }

        private void OnListUpdated(List<CharacterInfo> roles)
        {
            Rebuild(roles);
        }

        /// <summary>按角色列表重建行控件，并尽量保留原选中项。</summary>
        private void Rebuild(List<CharacterInfo> roles)
        {
            foreach (var row in _rows)
                row.Dispose();
            _rows.Clear();

            int count = roles?.Count ?? 0;
            for (int i = 0; i < count; i++)
            {
                var info = roles[i];
                var row = new CcRoleRow
                {
                    Role = info,
                    RoleName = info.CharacterName,
                    Level = info.Level,
                    SectName = CcSectNames.Get(info.Profession),
                    Parent = this,
                };

                CharacterInfo captured = info;
                row.Activated += () => SelectRow(captured, row);
                _rows.Add(row);
            }

            // 列表刷新后原选中项可能已被删除；回落到第一行。
            _selected = null;
            foreach (var row in _rows)
            {
                row.Selected = _keepSelected != null && ReferenceEquals(row.Role, _keepSelected);
                if (row.Selected)
                    _selected = _keepSelected;
            }

            if (_selected == null && _rows.Count > 0)
            {
                _rows[0].Selected = true;
                _selected = _rows[0].Role;
            }

            _keepSelected = _selected;

            // 首次进页 / 删除后回列表：立绘要对上"当前选中的那一个"，而不是默认身体
            if (_selected != null)
            {
                ApplyPreviewBody(_selected.Gender, ResolveShapeSlot(_selected));
                ApplyPreviewLook(_selected);
                ApplyPreviewEquippedAsync(_selected);
            }

            UpdateIdWatermark();

            if (_emptyLabel != null)
                _emptyLabel.Visible = _rows.Count == 0;

            // 列表刷新（含删除成功回来）后关掉确认框：目标可能已经不在了，留着就会指向一个空壳
            HideDeleteDialog();

            // 满员时把「创建角色」提示改成灰化的已满状态，避免玩家走到命名页才被服务端拒。
            bool canCreate = _rows.Count < MaxRoles;
            _createHint.Text = canCreate ? "创建角色" : $"角色已满 {_rows.Count}/{MaxRoles}";
            _createHint.TextColor = canCreate ? CcPalette.TextGold : CcPalette.InkIdle;
            _createHint.ApplyWidth();

            RefreshLayout();
        }

        private CharacterInfo _keepSelected;

        /// <summary>
        /// 点「删除」：只弹确认框，不直接发请求。<see cref="_deleteTarget"/> 在打开时锁定，
        /// 之后即便列表/选中项变了，确认的也还是玩家看到的那一个。
        /// </summary>
        private void OnDeleteClicked()
        {
            if (_selected == null || IsModalOpen)
                return;

            // 正在发请求 / 上一单还没回执时不再开第二个框，避免重复删除请求。
            var manager = CharacterManager.Instance;
            if (manager != null && manager.IsProcessing)
                return;

            _deleteTarget = _selected;
            _deleteDialog.Show(
                "删除角色",
                $"确定要删除「{_deleteTarget.CharacterName}」吗？",
                $"Lv.{_deleteTarget.Level} 的角色存档将被清空，此操作不可撤销。",
                "确认删除");
        }

        /// <summary>弹框点了「确认删除」：真正发请求（后续列表刷新由服务端回执驱动）。</summary>
        private void OnDeleteConfirmed()
        {
            var target = _deleteTarget;
            _deleteTarget = null;

            if (target != null)
                DeleteRequested?.Invoke(target);
        }

        /// <summary>收起删除确认框并清掉待删目标。</summary>
        private void HideDeleteDialog()
        {
            _deleteTarget = null;
            _deleteDialog?.Hide();
        }

        public override void Update(float dt)
        {
            base.Update(dt);

            // 选角预览的外观是异步回的：拿到缓存就套一次。
            if (_pendingLookId != 0UL
                && MetaHumanAppearanceService.Instance.TryGetCachedLook(_pendingLookId, out MetaHuman.MetaHumanLook look))
            {
                _pendingLookId = 0UL;
                ApplyPreviewLook(look);
            }

            // 头/身模型是异步加载的：就绪前每 0.5s 重试绑定，超时后明确告警（不静默停在半个预览上）。
            if (_pendingBind)
            {
                _applyRetryTimer -= dt;
                if (_applyRetryTimer <= 0f)
                {
                    _applyAttempts++;
                    if (TryBindPreviewMetaHuman(_pendingBindLook))
                    {
                        _pendingBind = false;
                        _pendingBindLook = null;
                    }
                    else if (_applyAttempts >= 20)
                    {
                        FlaxEngine.Debug.LogWarning("[CcRoleListPage] 选角预览绑定外观超时（10s）：头或身体模型未就绪，保留当前显示");
                        _pendingBind = false;
                        _pendingBindLook = null;
                    }
                    else
                    {
                        _applyRetryTimer = 0.5f;
                    }
                }
            }

            // 弹框开着时：回车＝确认删除。Esc 按 ds-dialog 规范**不关**危险确认框（见 TryConsumeEscape），
            // 这里不再处理 Esc，避免"按一下取消、再按一下把页面也退了"。
            if (IsModalOpen && Input.GetKeyDown(KeyboardKeys.Return))
                _deleteDialog.Confirm();
        }

        private void SelectRow(CharacterInfo info, CcRoleRow row)
        {
            _selected = info;
            _keepSelected = info;
            // 选角页的立绘跟着选中角色走：性别与体型档都用**这个角色自己的**，
            // 只换性别会让"同性别不同体型"的两个角色看起来一模一样。
            ApplyPreviewBody(info.Gender, ResolveShapeSlot(info));
            // 有已保存外观时换成该角色的 MetaHuman 脸+身；没有就必须显式回到默认脸。
            ApplyPreviewLook(info);
            // 加载并应用该角色已穿戴的装备外观（异步，防竞态）。
            ApplyPreviewEquippedAsync(info);
            UpdateIdWatermark();
            // 换了选中角色就把确认框收掉（正常路径下压暗层会挡住行点击，这里是兜底）。
            HideDeleteDialog();
            foreach (var other in _rows)
                other.Selected = ReferenceEquals(other, row);
        }

        /// <summary>
        /// 该角色用第几档体型：以服务端 <see cref="CharacterInfo.BodyShape"/> 为准（角色表 body_shape），
        /// 顺手把权威值写回本机缓存，供预览/离线路径复用。空角色取默认档。
        /// </summary>
        private static int ResolveShapeSlot(CharacterInfo info)
        {
            return info == null ? 0 : BodyShapeStore.Resolve((long)info.CharacterId, info.BodyShape);
        }

        private ulong _pendingLookId;

        /// <summary>
        /// 选角页预览用该角色已保存的 MetaHuman look 渲染（6a14）。
        /// <para>
        /// 三条必须做对的事（漏任一条都会表现成"切了角色但模型没变"）：
        /// ① 先把上一位角色的挂起状态清干净 —— 迟到的远端回包不许套到新选中的角色上；
        /// ② 目标角色**没有**自定义外观时，必须显式把脸重置为模板中性脸，
        ///    否则同一个头 Actor 会一直挂着上一位角色的五官；
        /// ③ 列表回执不一定带外观 blob：没有就先向网关要一份，Update 里轮询缓存后再套。
        /// </para>
        /// </summary>
        private void ApplyPreviewLook(CharacterInfo info)
        {
            if (Preview == null || info == null)
                return;

            _pendingLookId = 0UL;
            _pendingBindLook = null;
            _pendingBind = false;
            _applyAttempts = 0;

            byte[] blob = info.MetaHumanLook != null ? info.MetaHumanLook.Blob : null;
            if (blob != null && blob.Length > 0)
            {
                try
                {
                    ApplyPreviewLook(MetaHuman.MetaHumanLook.FromBytes(blob));
                    return;
                }
                catch (Exception ex)
                {
                    FlaxEngine.Debug.LogWarning("[CcRoleListPage] 角色外观解码失败，改为默认脸: " + ex.Message);
                }
            }

            // 没有（可用）外观：先回默认脸，再向服务端要一份覆盖它。
            ApplyPreviewLook((MetaHuman.MetaHumanLook)null);

            if (info.CharacterId <= 0)
                return;

            _pendingLookId = (ulong)info.CharacterId;
            MetaHumanAppearanceService.Instance.RequestRemoteAppearance(_pendingLookId);
        }

        /// <summary>
        /// 把一份外观套到预览的头/身体上；<paramref name="look"/> 为 null 表示"该角色没有自定义外观"，
        /// 此时把脸重置为模板中性脸。头/身模型还没就绪时转成"待重试"，不静默放弃。
        /// </summary>
        private void ApplyPreviewLook(MetaHuman.MetaHumanLook look)
        {
            if (Preview == null)
                return;

            // 先切显示（幂等）：蒙皮身体 + Ada 头同屏（头用 master pose 跟随身体姿态），藏掉占位人形/模板身体。
            Preview.SetTemplateBodyVisible(false);
            Preview.SetAnimatedBodyVisible(false);
            Preview.SetMetaHumanLookMode(true);

            _pendingBind = false;
            _pendingBindLook = null;
            if (TryBindPreviewMetaHuman(look))
                return;

            _pendingBind = true;
            _pendingBindLook = look;
            _applyRetryTimer = 0.4f;
            _applyAttempts = 0;
        }

        /// <summary>待绑定的外观；null 表示待绑定的是"默认脸"。</summary>
        private MetaHuman.MetaHumanLook _pendingBindLook;
        private bool _pendingBind;
        private float _applyRetryTimer;
        private int _applyAttempts;

        /// <summary>
        /// 绑定成功返回 true；头/身模型尚未加载完返回 false（由 Update 重试）。
        /// <paramref name="look"/> 为 null 时把脸还原成模板中性脸。
        /// </summary>
        private bool TryBindPreviewMetaHuman(MetaHuman.MetaHumanLook look)
        {
            AnimatedModel head = Preview.HeadModel;
            if (head == null || head.SkinnedModel == null || !head.SkinnedModel.IsLoaded)
                return false;

            var models = new List<AnimatedModel>();
            Preview.CollectSkinnedModels(models);
            if (models.Count < 2)
                return false;

            var character = head.GetScript<MetaHuman.Runtime.MetaHumanCharacter>();
            if (character == null)
                character = head.AddScript<MetaHuman.Runtime.MetaHumanCharacter>();
            if (character == null)
                return false;

            character.TemplateIds = new[] { "metahuman.face_archetype", "metahuman.body_base" };
            // "preview" 在引擎 LOD 政策的 AlwaysShapeRoles 里：舞台离主相机很远，别的身份档会被判"超出形状档"。
            character.CharacterRole = "preview";
            character.ApplyOnStart = false;
            character.TargetModels = models.ToArray();
            if (!character.IsLoaded)
                character.Load();

            // 有外观就套外观，没有就显式回默认脸 —— 二者都不能跳过，
            // 因为这里复用的是同一个头 Actor，谁都不动就等于把上一位角色的脸留在屏幕上。
            if (look != null)
            {
                if (!character.LoadLook(look))
                    return false;
            }
            else
            {
                if (!character.ResetLook())
                    return false;
            }

            Preview.SetHairStyle(character.HairStyle);
            // 完整外观是全身像：按可见模型重新取景（外观模式下取景高度用到头冠，见 TryAutoFrame）。
            Preview.Reframe();
            FlaxEngine.Debug.Log("[CcRoleListPage] 选角预览已应用外观: targets=" + models.Count
                                 + " head=" + (head.Name ?? "<null>")
                                 + " look=" + (look != null ? "custom" : "default"));
            return true;
        }

        /// <summary>
        /// 左下角 ID 水印显示当前选中角色的 ID：共 11 位，不足左侧补 0。
        /// 无选中（空列表）时不动，保留工厂注入的账号 ID 兜底。
        /// </summary>
        private void UpdateIdWatermark()
        {
            if (_selected != null)
                WatermarkText = $"ID: {_selected.CharacterId:D11}";
        }

        /// <summary>
        /// 向服务端请求选中角色已穿戴的装备快照，并在回包到达后应用到预览立绘。
        /// <para>
        /// 选角界面没有 LocalPlayerActor，<see cref="CharacterPersistenceService"/> 里也可能没有
        /// 该角色的本地缓存（首次登录、跨设备登录等），所以直接走网络：
        /// 发 <see cref="RoleEquipmentSyncMessage"/> 请求，等 <see cref="RoleEquipmentSyncHandler.SnapshotReceived"/>
        /// 事件回调回来时按 CharacterId 匹配套上。
        /// </para>
        /// <para>
        /// <see cref="_pendingEquipCharacterId"/> 用于竞态保护：选中 A → 还没回 → 切到 B，
        /// A 的回包到达时 ID 对不上，直接丢弃。
        /// </para>
        /// </summary>
        private void ApplyPreviewEquippedAsync(CharacterInfo info)
        {
            if (Preview == null || info == null)
                return;

            // 先清掉上一个角色的装备外观（还在显示 A 的装备就切到 B 的话，旧装备不会自动消失）
            Preview.ApplyEquippedVisuals(null);

            _pendingEquipCharacterId = info.CharacterId;
            FlaxEngine.Debug.Log($"[CcRoleListPage] 请求角色 {info.CharacterId} 的装备快照");

            // Fire-and-forget：RequestAsync 内部已经 try/catch，这里不用再 await
            _ = HundunWorld.Game.Network.Handlers.RoleEquipmentSyncHandler.RequestAsync(info.CharacterId);
        }

        /// <summary>
        /// 收到服务端装备快照回包：匹配当前 pending 的角色 ID，
        /// 把 Entries 喂给 <see cref="CharacterPreview3D.ApplyEquippedVisuals"/>。
        /// <para>
        /// 注意：HandleAsync 里 SnapshotReceived.Invoke 是在消息处理线程调的，
        /// 但 CharacterPreview3D.ApplyEquippedVisuals 内部操作 Actor/Model，必须在主线程。
        /// 所以这里用 Scripting.InvokeOnUpdate 切回主线程。
        /// </para>
        /// </summary>
        private void OnEquipmentSnapshotReceived(Horizon.Game.Message.Network.RoleEquipmentSyncMessage response)
        {
            if (response == null || response.CharacterId == 0)
                return;

            // 不是当前选中角色的回包——乱序到达的旧请求，丢弃
            if (response.CharacterId != _pendingEquipCharacterId)
            {
                FlaxEngine.Debug.Log($"[CcRoleListPage] 装备快照过期（请求 {_pendingEquipCharacterId}，" +
                                     $"收到 {response.CharacterId}），丢弃");
                return;
            }

            Scripting.InvokeOnUpdate(() =>
            {
                try
                {
                    // 二次确认：切回主线程后 pending 又变了吗（极少见，但保险）
                    if (response.CharacterId != _pendingEquipCharacterId)
                        return;

                    if (Preview == null)
                        return;

                    if (!response.Success || response.Entries == null || response.Entries.Count == 0)
                    {
                        // 服务端明确说"没装备"或请求失败：保持"已清空"状态，不要光膀子
                        Preview.ApplyEquippedVisuals(null);
                        FlaxEngine.Debug.Log($"[CcRoleListPage] 角色 {response.CharacterId} 无已穿戴装备");
                        return;
                    }

                    Preview.ApplyEquippedVisuals(response.Entries);
                    var pieceLog = new System.Text.StringBuilder();
                    foreach (var e in response.Entries)
                        pieceLog.Append($"[{e.Slot}={e.TemplateId}] ");
                    FlaxEngine.Debug.Log($"[CcRoleListPage] 角色 {response.CharacterId} 已应用 {response.Entries.Count} 件装备："
                                         + pieceLog.ToString());
                }
                catch (System.Exception ex)
                {
                    FlaxEngine.Debug.LogWarning($"[CcRoleListPage] 应用装备预览失败: {ex.Message}");
                }
            });
        }

        public override void RefreshLayout()
        {
            base.RefreshLayout();

            if (Width <= 0f)
                return;

            float x = RailX + 55f;

            _titleLabel.Size = new Float2(200f, 40f);
            _titleLabel.Location = new Float2(x, 130f);

            for (int i = 0; i < _rows.Count; i++)
            {
                _rows[i].Size = new Float2(RowW, RowH);
                _rows[i].Location = new Float2(x, RowsTop + i * (RowH + RowGap));
            }

            _emptyLabel.Size = new Float2(RowW, 26f);
            _emptyLabel.Location = new Float2(x, RowsTop + 10f);

            // 本页没有「返回」提示，底部两个入口直接对齐其它页面返回提示所在的左边界
            _createHint.Location = new Float2(RailX, Height - 72f);
            _createHint.ApplyWidth();

            _deleteHint.Location = new Float2(RailX + _createHint.Width + 40f, Height - 72f);
            _deleteHint.ApplyWidth();

            _logoutHint.Location = new Float2(
                RailX + _createHint.Width + 40f + _deleteHint.Width + 32f, Height - 72f);
            _logoutHint.ApplyWidth();

            // 弹框是 StretchAll 的子控件，跟着页面尺寸重新居中；关着时也算一遍，开销可忽略。
            _deleteDialog?.RefreshLayout();
        }

        /// <summary>页面销毁时解除对单例的事件订阅，避免跨 Play/Stop 周期累积。</summary>
        public override void OnDestroy()
        {
            var manager = CharacterManager.Instance;
            if (manager != null)
                manager.CharacterListUpdated -= OnListUpdated;

            HundunWorld.Game.Network.Handlers.RoleEquipmentSyncHandler.SnapshotReceived -= OnEquipmentSnapshotReceived;

            base.OnDestroy();
        }
    }
}
