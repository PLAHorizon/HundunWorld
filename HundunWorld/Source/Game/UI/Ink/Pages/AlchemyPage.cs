using System;
using System.Collections.Generic;
using System.Text;
using FlaxEngine;
using FlaxEngine.GUI;
using Horizon.Game.Message.Network;
using HundunWorld.Game.Network;
using HundunWorld.Game.UI.Ink.ActionBar;
using HundunWorld.Game.UI.Ink.Components;
using HundunWorld.Game.UI.StyleSystem;
using Horizon.Game.Sim.Items;

namespace HundunWorld.Game.UI.Ink.Pages
{
    /// <summary>
    /// 界面稿 T「炼丹 · 百草炉（横屏）」落地页。
    /// 所有丹方、药材库存、成丹率、消耗与结算回执均来自 <see cref="AlchemyClientService"/>，
    /// 页面只做呈现与输入，不自行判定期望的成功率或发货结果。
    /// </summary>
    public class AlchemyPage : ContainerControl, IInkPage, IInkNavigationSource
    {
        private const float DesignWidth = 1920f;
        private const float DesignHeight = 1080f;
        private const float PanelY = 136f;
        private const float PanelHeight = 884f;
        private const float LeftX = 60f;
        private const float LeftWidth = 380f;
        private const float CenterX = 494f;
        private const float CenterWidth = 972f;
        private const float RightX = 1508f;
        private const float RightWidth = 352f;

        public event Action<string> NavigationRequested;
        public InkParticleSystem ParticleSystem { get; set; }

        private readonly AlchemyCanvas _canvas;
        private readonly ContainerControl _recipeHost;
        private readonly ContainerControl _materialHost;
        private readonly ContainerControl _formulaHost;
        private readonly Label _headerStatus;
        private readonly Label _rateTitle;
        private readonly Label _rateValue;
        private readonly ContainerControl _rateFill;
        private readonly Label _detailName;
        private readonly Label _detailMeta;
        private readonly Label _detailDescription;
        private readonly Label _effectText;
        private readonly Label _costText;
        private readonly Label _noticeText;
        private readonly Label _historyText;
        private readonly Label _statusText;
        private readonly InkButton _learnButton;
        private readonly InkButton _craftButton;
        private readonly List<AlchemyRecipe> _recipes = new();
        private readonly List<int> _learnedIds = new();
        private AlchemyRecipe _selected;
        private ulong _stationEntityId;
        private int _lastRevision = -1;
        private float _animationTime;

        public AlchemyPage()
        {
            AnchorPreset = AnchorPresets.StretchAll;
            Offsets = Margin.Zero;
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;

            _canvas = new AlchemyCanvas(this)
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = Float2.Zero,
                Size = new Float2(DesignWidth, DesignHeight),
                BackgroundColor = Color.Transparent,
                AutoFocus = true,
            };
            AddChild(_canvas);

            // 顶栏：奇珍阁式标题/副题/朱印 + 右侧炉火/草药实时状态。
            var pageHeader = new InkPageHeader
            {
                Title = "炼丹 · 百草炉",
                Subtitle = "ALCHEMY ／ 采四时百草，炼一味长生",
                SealText = "丹",
                Padding = LeftX,
                Location = new Float2(0f, 18f),
                Size = new Float2(DesignWidth, 120f),
            };
            pageHeader.TitleFontSize = 40f;
            _canvas.AddChild(pageHeader);

            _headerStatus = MakeLabel("", 1180f, 46f, 680f, 28f, 14f,
                InkWashTheme.SpringGreenPrimary, InkWashTheme.FontRole.Body, TextAlignment.Far);
            _canvas.AddChild(_headerStatus);

            // 左：丹方目录。
            var left = MakePanel(LeftX, PanelY, LeftWidth, PanelHeight);
            _canvas.AddChild(left);
            left.AddChild(MakeLabel("丹方", 24f, 18f, 200f, 36f, 22f,
                InkWashTheme.PaperBright, InkWashTheme.FontRole.Heading));
            left.AddChild(MakeDivider(24f, 62f, LeftWidth - 48f, InkWashTheme.JadeDim, 0.28f));
            _recipeHost = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(20f, 78f),
                Size = new Float2(LeftWidth - 40f, 700f),
                BackgroundColor = Color.Transparent,
                AutoFocus = false,
            };
            left.AddChild(_recipeHost);
            left.AddChild(MakeLabel("丹方由游方医仙传授，习得后可在百草炉开炼", 24f, 796f, LeftWidth - 48f, 28f, 12f,
                InkWashTheme.TextTertiary, InkWashTheme.FontRole.Body));
            _learnButton = MakeButton("请教习得", 24f, 828f, LeftWidth - 48f, 42f, InkButtonVariant.Secondary);
            _learnButton.ButtonClicked += _ => LearnSelected();
            left.AddChild(_learnButton);

            // 中：百草炉、投入药材、成丹率、开炉。
            var center = MakePanel(CenterX, PanelY, CenterWidth, PanelHeight);
            _canvas.AddChild(center);
            center.AddChild(_canvas.CreateCauldronLayer());
            center.AddChild(MakeLabel("百草炉 · 文火慢煎", 300f, 494f, 372f, 34f, 17f,
                InkWashTheme.PaperBright, InkWashTheme.FontRole.Body, TextAlignment.Center));
            center.AddChild(MakeLabel("投入药材", 28f, 592f, 220f, 32f, 19f,
                InkWashTheme.PaperBright, InkWashTheme.FontRole.Heading));
            _materialHost = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(28f, 632f),
                Size = new Float2(360f, 108f),
                BackgroundColor = Color.Transparent,
                AutoFocus = false,
            };
            center.AddChild(_materialHost);

            var ratePanel = MakePanel(420f, 596f, 364f, 116f);
            ratePanel.BackgroundColor = new Color(10f / 255f, 28f / 255f, 32f / 255f, 0.72f);
            center.AddChild(ratePanel);
            _rateTitle = MakeLabel("成丹率 · 未选丹方", 16f, 10f, 332f, 24f, 13f,
                InkWashTheme.TextSecondary, InkWashTheme.FontRole.Body);
            ratePanel.AddChild(_rateTitle);
            _rateValue = MakeLabel("--", 16f, 36f, 332f, 52f, 38f,
                InkWashTheme.SpringGreenPrimary, InkWashTheme.FontRole.Number);
            ratePanel.AddChild(_rateValue);
            ratePanel.AddChild(new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(16f, 94f),
                Size = new Float2(332f, 6f),
                BackgroundColor = new Color(6f / 255f, 18f / 255f, 20f / 255f, 0.95f),
                AutoFocus = false,
            });
            _rateFill = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(16f, 94f),
                Size = new Float2(0f, 6f),
                BackgroundColor = InkWashTheme.SpringGreenPrimary,
                AutoFocus = false,
            };
            ratePanel.AddChild(_rateFill);

            _craftButton = MakeButton("开炉炼丹", 420f, 732f, 236f, 52f, InkButtonVariant.Primary);
            _craftButton.ButtonClicked += _ => CraftSelected();
            center.AddChild(_craftButton);
            _costText = MakeLabel("消耗由服务端结算", 674f, 740f, 276f, 36f, 12f,
                InkWashTheme.JadePrimary, InkWashTheme.FontRole.Body);
            center.AddChild(_costText);
            _noticeText = MakeLabel("开炉后在此查看服务端结算回执。", 28f, 802f, 360f, 68f, 13f,
                InkWashTheme.JadePrimary, InkWashTheme.FontRole.Body);
            _noticeText.Wrapping = TextWrapping.WrapWords;
            _noticeText.VerticalAlignment = TextAlignment.Near;
            center.AddChild(_noticeText);

            // 右：丹药详情 / 丹方配方 / 服用功效。
            var right = MakePanel(RightX, PanelY, RightWidth, PanelHeight);
            _canvas.AddChild(right);
            right.AddChild(MakeLabel("丹药详情", 24f, 18f, 240f, 36f, 22f,
                InkWashTheme.PaperBright, InkWashTheme.FontRole.Heading));
            right.AddChild(MakeDivider(24f, 62f, RightWidth - 48f, InkWashTheme.JadeDim, 0.28f));
            var pill = new AlchemyPillIcon
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2((RightWidth - 112f) * 0.5f, 86f),
                Size = new Float2(112f, 112f),
                BackgroundColor = Color.Transparent,
                AutoFocus = false,
            };
            right.AddChild(pill);
            _detailName = MakeLabel("尚未选择丹方", 0f, 210f, RightWidth, 38f, 25f,
                InkWashTheme.PaperBright, InkWashTheme.FontRole.Heading, TextAlignment.Center);
            right.AddChild(_detailName);
            _detailMeta = MakeLabel("", 0f, 248f, RightWidth, 30f, 14f,
                InkWashTheme.GoldPrimary, InkWashTheme.FontRole.Body, TextAlignment.Center);
            right.AddChild(_detailMeta);
            _detailDescription = MakeLabel("丹方详情由百草炉提供。", 24f, 292f, RightWidth - 48f, 122f, 13f,
                InkWashTheme.TextSecondary, InkWashTheme.FontRole.Body);
            _detailDescription.Wrapping = TextWrapping.WrapWords;
            _detailDescription.VerticalAlignment = TextAlignment.Near;
            right.AddChild(_detailDescription);
            right.AddChild(MakeDivider(24f, 424f, RightWidth - 48f, InkWashTheme.JadeDim, 0.28f));
            right.AddChild(MakeLabel("丹方配方", 24f, 440f, 240f, 30f, 17f,
                InkWashTheme.PaperBright, InkWashTheme.FontRole.Heading));
            _formulaHost = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(24f, 480f),
                Size = new Float2(RightWidth - 48f, 148f),
                BackgroundColor = Color.Transparent,
                AutoFocus = false,
            };
            right.AddChild(_formulaHost);
            var effectBox = MakePanel(24f, 640f, RightWidth - 48f, 156f);
            effectBox.BackgroundColor = new Color(46f / 255f, 58f / 255f, 40f / 255f, 0.34f);
            right.AddChild(effectBox);
            effectBox.AddChild(MakeLabel("服用功效", 14f, 10f, 240f, 28f, 16f,
                InkWashTheme.PaperBright, InkWashTheme.FontRole.Heading));
            _effectText = MakeLabel("暂无", 14f, 42f, RightWidth - 76f, 102f, 13f,
                InkWashTheme.JadePrimary, InkWashTheme.FontRole.Body);
            _effectText.Wrapping = TextWrapping.WrapWords;
            _effectText.VerticalAlignment = TextAlignment.Near;
            effectBox.AddChild(_effectText);
            _historyText = MakeLabel("近炉：尚无炼丹记录", 24f, 810f, RightWidth - 48f, 48f, 11f,
                InkWashTheme.TextTertiary, InkWashTheme.FontRole.Body);
            _historyText.Wrapping = TextWrapping.WrapWords;
            right.AddChild(_historyText);

            // 底部：连接状态与快捷键。
            _statusText = MakeLabel("", LeftX, 1000f, 1800f, 26f, 12f,
                InkWashTheme.TextTertiary, InkWashTheme.FontRole.Body);
            _canvas.AddChild(_statusText);
            _canvas.AddChild(MakeLabel("Tab 切换丹方   ·   点击药材查看存量   ·   Space 核对药材   ·   Enter 开炉炼丹   ·   Esc 返回",
                LeftX, 1034f, 1800f, 24f, 12f, InkWashTheme.TextTertiary, InkWashTheme.FontRole.Body));

            AlchemyClientService.Instance.EnsureAttached();
            RefreshLayout();
        }

        private static ContainerControl MakePanel(float x, float y, float width, float height)
        {
            return new InkPanel
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(x, y),
                Size = new Float2(width, height),
            };
        }

        private static ContainerControl MakeDivider(float x, float y, float width, Color color, float alpha)
        {
            return new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(x, y),
                Size = new Float2(width, 1f),
                BackgroundColor = new Color(color.R, color.G, color.B, alpha),
                AutoFocus = false,
            };
        }

        private static Label MakeLabel(string text, float x, float y, float width, float height,
            float size, Color color, InkWashTheme.FontRole role, TextAlignment alignment = TextAlignment.Near)
        {
            return new Label
            {
                Text = text,
                Font = InkRenderHelper.GetFontRef(role, size),
                TextColor = color,
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(x, y),
                Size = new Float2(width, height),
                HorizontalAlignment = alignment,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
            };
        }

        private static InkButton MakeButton(string text, float x, float y, float width, float height,
            InkButtonVariant variant)
        {
            return new InkButton
            {
                Text = text,
                Variant = variant,
                ButtonSize = InkButtonSize.Lg,
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(x, y),
                Size = new Float2(width, height),
                AutoFocus = false,
            };
        }

        public void RefreshLayout()
        {
            float sx = Width > 0f ? Width / DesignWidth : 1f;
            float sy = Height > 0f ? Height / DesignHeight : 1f;
            var scale = Math.Min(sx, sy);
            _canvas.Location = new Float2((Width - DesignWidth * scale) * 0.5f,
                (Height - DesignHeight * scale) * 0.5f);
            _canvas.Scale = new Float2(scale);
        }

        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);
            _animationTime += deltaTime;
            var service = AlchemyClientService.Instance;
            service.EnsureAttached();
            var handoff = service.TakeRequestedStation();
            if (handoff > 0)
            {
                _stationEntityId = handoff;
                _selected = null;
                _lastRevision = -1;
            }

            var revision = service.Revision;
            if (revision != _lastRevision)
            {
                var notice = service.LastNotice;
                _lastRevision = revision;
                RefreshData();
                if (_stationEntityId > 0 && !string.IsNullOrEmpty(notice))
                    UIHelper.ShowToast(notice, ToastType.Info);
            }

            _craftButton.Enabled = _stationEntityId > 0 && IsLearned(_selected) && !service.Pending;
            _learnButton.Enabled = _stationEntityId > 0 && _selected != null && !IsLearned(_selected) && !service.Pending;
            _craftButton.Text = service.Pending ? "炉火结算中…" : "开炉炼丹";
            _statusText.Text = _stationEntityId == 0
                ? "请找到游方医仙或百草炉，按 G 选择「借用百草炉」。功能总览入口不会绕过设施与距离校验。"
                : $"已连接百草炉  ·  炼丹熟练度 {service.Proficiency:0.0}  ·  草药 {service.HerbCount}  ·  {service.LastNotice}";

            if (ActionBarInputGate.IsTextEntryFocused()) return;
            if (Input.GetKeyDown(KeyboardKeys.Tab)) CycleRecipe(Input.GetKey(KeyboardKeys.Shift) ? -1 : 1);
            else if (Input.GetKeyDown(KeyboardKeys.Spacebar)) RefreshMaterials();
            else if (Input.GetKeyDown(KeyboardKeys.Return)) CraftSelected();
            // Esc 不在这里处理：由 MainUIManager 的中央链路统一"退回游戏"。
        }

        private void RefreshData()
        {
            var service = AlchemyClientService.Instance;
            _recipes.Clear();
            _recipes.AddRange(service.Recipes);
            _learnedIds.Clear();
            foreach (var recipe in service.LearnedRecipes) _learnedIds.Add(recipe.RecipeId);
            if (_selected != null)
            {
                var current = _recipes.Find(r => r.RecipeId == _selected.RecipeId);
                _selected = current;
            }
            if (_selected == null && _recipes.Count > 0)
                _selected = _recipes.Find(IsLearned) ?? _recipes[0];

            RebuildRecipes();
            RefreshSelected();
            RefreshHeader();

            var history = service.History;
            if (history.Length == 0)
            {
                _historyText.Text = "近炉：尚无炼丹记录";
            }
            else
            {
                var latest = history[0];
                var name = string.IsNullOrEmpty(latest.RecipeName) ? "丹方 " + latest.RecipeId : latest.RecipeName;
                _historyText.Text = $"近炉：{latest.Timestamp:MM-dd HH:mm}  {name}  ·  {(latest.Success ? "成丹" : "未成")}";
            }

            var result = service.Result;
            _noticeText.Text = result != null ? result.Message : "开炉后在此查看服务端结算回执。";
            if (result != null && result.Success)
            {
                _noticeText.Text = $"{result.Message}\n成丹：{QualityName(result.Quality)}  ·  熟练度 +{result.ProficiencyGain:0.00}  ·  实例 #{result.InstanceItemId}";
            }
        }

        private void RebuildRecipes()
        {
            _recipeHost.DisposeChildren();
            for (var i = 0; i < _recipes.Count; i++)
            {
                var recipe = _recipes[i];
                var row = new AlchemyRecipeRow(
                    recipe.Name,
                    IsLearned(recipe) ? $"{Grade(recipe)}  ·  {Subtitle(recipe)}" : $"{Grade(recipe)}  ·  尚未习得",
                    ReferenceEquals(recipe, _selected),
                    () => SelectRecipe(recipe))
                {
                    AnchorPreset = AnchorPresets.TopLeft,
                    Location = new Float2(0f, i * 136f),
                    Size = new Float2(_recipeHost.Width, 128f),
                    AutoFocus = false,
                };
                _recipeHost.AddChild(row);
            }
            if (_recipes.Count == 0)
                _recipeHost.AddChild(MakeLabel(_stationEntityId == 0 ? "尚未连接百草炉" : "服务端未提供丹方",
                    0f, 0f, _recipeHost.Width, 60f, 13f, InkWashTheme.TextTertiary, InkWashTheme.FontRole.Body));
        }

        private void SelectRecipe(AlchemyRecipe recipe)
        {
            _selected = recipe;
            RebuildRecipes();
            RefreshSelected();
            RefreshHeader();
        }

        private void CycleRecipe(int direction)
        {
            if (_recipes.Count == 0) return;
            var index = _selected == null ? 0 : _recipes.FindIndex(r => r.RecipeId == _selected.RecipeId);
            index = (index + direction + _recipes.Count) % _recipes.Count;
            SelectRecipe(_recipes[index]);
        }

        private void RefreshSelected()
        {
            _materialHost.DisposeChildren();
            _formulaHost.DisposeChildren();
            if (_selected == null)
            {
                _detailName.Text = "尚未选择丹方";
                _detailMeta.Text = "";
                _detailDescription.Text = "丹方详情由百草炉提供。";
                _effectText.Text = "暂无";
                _costText.Text = "消耗由服务端结算";
                _rateTitle.Text = "成丹率 · 未选丹方";
                _rateValue.Text = "--";
                _rateFill.Size = new Float2(0f, 6f);
                return;
            }

            _detailName.Text = _selected.Name;
            _detailMeta.Text = $"{Grade(_selected)}  ·  {(_selected.Tier.Length == 0 ? "未标注阶位" : _selected.Tier)}";
            _detailDescription.Text = string.IsNullOrEmpty(_selected.Description)
                ? "服务端未提供丹方说明。"
                : _selected.Description;
            _effectText.Text = BuildEffectText(_selected);
            _costText.Text = $"消耗 纹银 × {_selected.CostGold}  ·  火候 × {FuelCount(_selected)}";
            _rateTitle.Text = $"成丹率 · {(_selected.Tier.Length == 0 ? "当前丹方" : _selected.Tier)}";
            var rate = Math.Clamp(_selected.PreviewSuccessRate, 0f, 1f);
            _rateValue.Text = IsLearned(_selected) ? $"{rate * 100f:0}%" : "--";
            _rateFill.Size = new Float2(332f * rate, 6f);

            var materials = _selected.RequiredMaterials;
            for (var i = 0; i < materials.Count && i < 3; i++)
            {
                _materialHost.AddChild(new AlchemyMaterialCard(materials[i])
                {
                    AnchorPreset = AnchorPresets.TopLeft,
                    Location = new Float2(i * 120f, 0f),
                    Size = new Float2(108f, 108f),
                    AutoFocus = false,
                });
            }
            for (var i = 0; i < materials.Count && i < 4; i++)
            {
                var material = materials[i];
                var season = material.Season.Length == 0 ? "" : $"（{material.Season}）";
                _formulaHost.AddChild(MakeLabel($"◇  {MaterialName(material)}   × {material.Count}{season}",
                    0f, i * 36f, _formulaHost.Width, 32f, 13f,
                    material.IsFuel ? InkWashTheme.GoldPrimary : InkWashTheme.JadePrimary,
                    InkWashTheme.FontRole.Body));
            }
        }

        private void RefreshHeader()
        {
            var service = AlchemyClientService.Instance;
            var fuel = _selected == null ? 0 : FuelCount(_selected);
            _headerStatus.Text = $"炉火 · {(_selected == null ? "上品" : Grade(_selected))}  ·  草药 {service.HerbCount}  ·  火候 × {fuel}";
        }

        private bool IsLearned(AlchemyRecipe recipe) => recipe != null && _learnedIds.Contains(recipe.RecipeId);

        private void LearnSelected()
        {
            if (_stationEntityId == 0 || _selected == null || AlchemyClientService.Instance.Pending) return;
            AlchemyClientService.Instance.Learn(_stationEntityId, _selected.RecipeId);
        }

        private void CraftSelected()
        {
            if (_stationEntityId == 0 || _selected == null || !IsLearned(_selected) || AlchemyClientService.Instance.Pending) return;
            AlchemyClientService.Instance.Craft(_stationEntityId, _selected);
        }

        private void RefreshMaterials()
        {
            if (_stationEntityId > 0 && !AlchemyClientService.Instance.Pending)
                AlchemyClientService.Instance.RequestList(_stationEntityId);
        }

        private static int FuelCount(AlchemyRecipe recipe)
        {
            if (recipe == null) return 0;
            foreach (var material in recipe.RequiredMaterials)
                if (material.IsFuel) return material.Held;
            return 0;
        }

        private static string MaterialName(AlchemyMaterial material) =>
            string.IsNullOrEmpty(material.Name) ? "药材 " + material.ItemId : material.Name;

        private static string Grade(AlchemyRecipe recipe)
        {
            var rate = Math.Clamp(recipe.BaseSuccessRate, 0f, 1f);
            return rate >= 0.8f ? "上品" : rate >= 0.7f ? "中品" : "下品";
        }

        private static string Subtitle(AlchemyRecipe recipe)
        {
            if (recipe.EffectLines.Count > 0 && !string.IsNullOrEmpty(recipe.EffectLines[0]))
                return recipe.EffectLines[0];
            return "未标注功效";
        }

        private static string BuildEffectText(AlchemyRecipe recipe)
        {
            if (recipe.EffectLines.Count == 0) return "服务端未提供功效说明。";
            var text = new StringBuilder();
            for (var i = 0; i < recipe.EffectLines.Count; i++)
            {
                if (i > 0) text.Append(i == 2 ? '\n' : ' ');
                text.Append(recipe.EffectLines[i]);
            }
            return text.ToString();
        }

        private static string QualityName(int quality) => ItemQualityChain.Display(quality);

        /// <summary>丹方条目：左侧圆形丹纹 + 丹名 + 阶位/功效摘要。</summary>
        private sealed class AlchemyRecipeRow : ContainerControl
        {
            private readonly bool _selected;
            private readonly Action _onSelect;
            private bool _hover;

            public AlchemyRecipeRow(string name, string subtitle, bool selected, Action onSelect)
            {
                _selected = selected;
                _onSelect = onSelect;
                AddChild(MakeLabel(name, 84f, 26f, 340f, 36f, 21f,
                    InkWashTheme.PaperBright, InkWashTheme.FontRole.Heading));
                AddChild(MakeLabel(subtitle, 84f, 68f, 340f, 28f, 14f,
                    selected ? InkWashTheme.SpringGreenPrimary : InkWashTheme.JadeDim,
                    InkWashTheme.FontRole.Body));
            }

            public override void DrawSelf()
            {
                base.DrawSelf();
                var rect = new Rectangle(0f, 0f, Size.X, Size.Y);
                var fill = _selected
                    ? new Color(InkWashTheme.JadePrimary.R, InkWashTheme.JadePrimary.G, InkWashTheme.JadePrimary.B, _hover ? 0.24f : 0.18f)
                    : new Color(8f / 255f, 24f / 255f, 28f / 255f, _hover ? 0.62f : 0.46f);
                InkRenderHelper.FillRoundedRectangle(rect, 8f, fill);
                InkRenderHelper.DrawRoundedRectangle(rect, 8f,
                    _selected ? InkWashTheme.GoldPrimary : new Color(InkWashTheme.JadeDim.R, InkWashTheme.JadeDim.G, InkWashTheme.JadeDim.B, 0.35f),
                    _selected ? 2f : 1f);
                var center = new Float2(48f, 64f);
                InkRenderHelper.FillCircle(center, 24f, new Color(InkWashTheme.JadeDeep.R, InkWashTheme.JadeDeep.G, InkWashTheme.JadeDeep.B, 0.9f));
                InkRenderHelper.DrawCircle(center, 24f, InkWashTheme.GoldPrimary, 2f);
                InkRenderHelper.FillCircle(center, 14f, InkWashTheme.SpringGreenPrimary);
                Render2D.DrawLine(center + new Float2(-6f, -2f), center + new Float2(0f, 4f), InkWashTheme.PaperBright, 2f);
                Render2D.DrawLine(center + new Float2(0f, 4f), center + new Float2(6f, -2f), InkWashTheme.PaperBright, 2f);
            }

            public override void OnMouseEnter(Float2 location)
            {
                _hover = true;
                base.OnMouseEnter(location);
            }

            public override void OnMouseLeave()
            {
                _hover = false;
                base.OnMouseLeave();
            }

            public override bool OnMouseDown(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left)
                {
                    _onSelect?.Invoke();
                    return true;
                }
                return base.OnMouseDown(location, button);
            }
        }

        /// <summary>投入药材卡片：服务端下发的持有量/需求量与季节。</summary>
        private sealed class AlchemyMaterialCard : ContainerControl
        {
            private readonly AlchemyMaterial _material;

            public AlchemyMaterialCard(AlchemyMaterial material)
            {
                _material = material;
                AddChild(MakeLabel(MaterialName(material), 0f, 60f, 108f, 24f, 14f,
                    InkWashTheme.PaperBright, InkWashTheme.FontRole.Body, TextAlignment.Center));
                AddChild(MakeLabel($"{material.Held}/{material.Count}", 0f, 82f, 108f, 22f, 13f,
                    material.Held >= material.Count ? InkWashTheme.GoldPrimary : InkWashTheme.TextTertiary,
                    InkWashTheme.FontRole.Number, TextAlignment.Center));
            }

            public override void DrawSelf()
            {
                base.DrawSelf();
                var rect = new Rectangle(0f, 0f, Size.X, Size.Y);
                InkRenderHelper.FillRoundedRectangle(rect, 8f, new Color(8f / 255f, 32f / 255f, 34f / 255f, 0.72f));
                InkRenderHelper.DrawRoundedRectangle(rect, 8f, InkWashTheme.JadeDim, 1f);
                var center = new Float2(54f, 34f);
                var name = _material.Name;
                if (name.Contains("梅"))
                {
                    InkRenderHelper.FillCircle(center, 13f, InkWashTheme.SpringGreenPrimary);
                    Render2D.DrawLine(center, center + new Float2(4f, -12f), InkWashTheme.BronzePrimary, 2f);
                }
                else if (name.Contains("荷"))
                {
                    InkRenderHelper.FillCircle(center, 13f, new Color(InkWashTheme.JadePrimary.R, InkWashTheme.JadePrimary.G, InkWashTheme.JadePrimary.B, 0.85f));
                    Render2D.DrawLine(center + new Float2(-11f, 0f), center + new Float2(11f, 0f), InkWashTheme.JadeDeep, 2f);
                    Render2D.DrawLine(center, center + new Float2(0f, -12f), InkWashTheme.JadeDeep, 2f);
                }
                else if (name.Contains("莲"))
                {
                    Render2D.DrawLine(center, center + new Float2(0f, 16f), InkWashTheme.JadePrimary, 2f);
                    for (var i = 0; i < 5; i++)
                    {
                        var angle = (i / 5f) * Mathf.TwoPi;
                        var tip = center + new Float2(Mathf.Cos(angle) * 13f, Mathf.Sin(angle) * 13f - 3f);
                        Render2D.DrawLine(center + new Float2(0f, -3f), tip, InkWashTheme.PaperBright, 2f);
                    }
                }
                else
                {
                    InkRenderHelper.FillCircle(center, 11f, new Color(InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G, InkWashTheme.GoldPrimary.B, 0.7f));
                    InkRenderHelper.FillCircle(center + new Float2(0f, 2f), 6f, InkWashTheme.SpringGreenBright);
                }
            }
        }

        /// <summary>右侧丹药徽记。</summary>
        private sealed class AlchemyPillIcon : ContainerControl
        {
            public override void DrawSelf()
            {
                base.DrawSelf();
                var c = new Float2(Size.X * 0.5f, Size.Y * 0.5f);
                InkRenderHelper.FillRadialGradient(c, Size.X * 0.5f,
                    new Color(InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G, InkWashTheme.GoldPrimary.B, 0.14f),
                    Color.Transparent, 8);
                InkRenderHelper.DrawCircle(c, Size.X * 0.5f - 4f, InkWashTheme.GoldPrimary, 1.5f);
                var r = Size.X * 0.26f;
                InkRenderHelper.FillCircle(c, r, new Color(0.42f, 0.71f, 0.62f, 0.92f));
                InkRenderHelper.DrawCircle(c, r, InkWashTheme.PaperBright, 2f);
                Render2D.DrawLine(c + new Float2(-r * 0.5f, -r * 0.15f), c + new Float2(0f, r * 0.35f), InkWashTheme.PaperBright, 2.5f);
                Render2D.DrawLine(c + new Float2(0f, r * 0.35f), c + new Float2(r * 0.5f, -r * 0.15f), InkWashTheme.PaperBright, 2.5f);
                InkRenderHelper.FillCircle(c + new Float2(r * 0.42f, r * 0.42f), 4f, InkWashTheme.PaperBright);
            }
        }

        /// <summary>中心百草炉与底部水墨波线。</summary>
        private sealed class AlchemyCanvas : ContainerControl
        {
            private readonly AlchemyPage _page;

            public AlchemyCanvas(AlchemyPage page)
            {
                _page = page;
            }

            public ContainerControl CreateCauldronLayer()
            {
                return new AlchemyCauldron(_page)
                {
                    AnchorPreset = AnchorPresets.TopLeft,
                    Location = Float2.Zero,
                    Size = new Float2(CenterWidth, PanelHeight),
                    BackgroundColor = Color.Transparent,
                    AutoFocus = false,
                };
            }

            public override void Draw()
            {
                base.Draw();
                DrawWave(new Float2(0f, 812f), DesignWidth, 34f, new Color(11f / 255f, 47f / 255f, 55f / 255f, 0.72f));
                DrawWave(new Float2(0f, 846f), DesignWidth, 26f, new Color(7f / 255f, 33f / 255f, 41f / 255f, 0.86f));
            }

            private static void DrawWave(Float2 origin, float width, float amplitude, Color color)
            {
                var previous = origin;
                for (var x = 24f; x <= width; x += 24f)
                {
                    var current = new Float2(origin.X + x, origin.Y + Mathf.Sin(x * 0.009f) * amplitude);
                    Render2D.DrawLine(previous, current, color, 22f);
                    previous = current;
                }
            }
        }

        private sealed class AlchemyCauldron : ContainerControl
        {
            private readonly AlchemyPage _page;

            public AlchemyCauldron(AlchemyPage page)
            {
                _page = page;
            }

            public override void Draw()
            {
                base.Draw();
                var t = _page._animationTime;
                var center = new Float2(486f, 292f);
                InkRenderHelper.FillRadialGradient(center, 268f,
                    new Color(InkWashTheme.SpringGreenPrimary.R, InkWashTheme.SpringGreenPrimary.G,
                        InkWashTheme.SpringGreenPrimary.B, 0.16f + 0.05f * Mathf.Sin(t * 1.7f)),
                    Color.Transparent, 18);
                InkRenderHelper.FillCircle(new Float2(486f, 408f), 132f,
                    new Color(InkWashTheme.JadeDeep.R, InkWashTheme.JadeDeep.G, InkWashTheme.JadeDeep.B, 0.34f));

                // 提梁：半圆折线。
                var prev = new Float2(440f, 214f);
                for (var i = 1; i <= 12; i++)
                {
                    var a = Mathf.Pi - (i / 12f) * Mathf.Pi;
                    var next = new Float2(486f + Mathf.Cos(a) * 46f, 214f - Mathf.Sin(a) * 46f);
                    Render2D.DrawLine(prev, next, InkWashTheme.GoldPrimary, 4f);
                    prev = next;
                }

                // 炉身与炉口。
                var body = new Rectangle(422f, 214f, 128f, 118f);
                InkRenderHelper.FillRoundedRectangle(body, 10f, InkWashTheme.JadeDeep);
                InkRenderHelper.DrawRoundedRectangle(body, 10f, InkWashTheme.GoldPrimary, 2f);
                var rim = new Rectangle(414f, 200f, 144f, 32f);
                InkRenderHelper.FillRoundedRectangle(rim, 14f, new Color(12f / 255f, 38f / 255f, 40f / 255f, 0.96f));
                InkRenderHelper.DrawRoundedRectangle(rim, 14f, InkWashTheme.GoldPrimary, 2f);
                Render2D.DrawLine(new Float2(444f, 330f), new Float2(428f, 378f), InkWashTheme.BronzePrimary, 8f);
                Render2D.DrawLine(new Float2(528f, 330f), new Float2(544f, 378f), InkWashTheme.BronzePrimary, 8f);

                // 炉火。
                var flame = new Float2(486f + Mathf.Sin(t * 2.1f) * 5f, 292f - Mathf.Abs(Mathf.Sin(t * 3f)) * 10f);
                InkRenderHelper.FillCircle(flame, 19f, InkWashTheme.SpringGreenGlow);
                InkRenderHelper.FillCircle(flame, 9f, InkWashTheme.SpringGreenBright);
                Render2D.DrawLine(flame + new Float2(-9f, -3f), flame + new Float2(0f, 5f), InkWashTheme.PaperBright, 2f);
                Render2D.DrawLine(flame + new Float2(0f, 5f), flame + new Float2(9f, -3f), InkWashTheme.PaperBright, 2f);
            }
        }
    }
}
