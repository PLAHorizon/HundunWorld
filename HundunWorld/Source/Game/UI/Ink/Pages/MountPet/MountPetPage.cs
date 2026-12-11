using System;
using System.Collections.Generic;
using System.Linq;
using FlaxEngine;
using FlaxEngine.GUI;
using Game.Character.Attributes;
using Horizon.Game.Message.Network;
using HundunWorld.Game.Network;
using HundunWorld.Game.UI.Ink.ActionBar;
using HundunWorld.Game.UI.Ink.Components;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Ink.Pages.MountPet
{
    public class MountPetPage : ContainerControl, IInkPage, IInkNavigationSource
    {
        private const float DesignWidth = 1920f;
        private const float DesignHeight = 1080f;
        private static readonly Float2 DesignSize = new Float2(DesignWidth, DesignHeight);
        private static readonly Rectangle ListPanel = new Rectangle(64f, 184f, 370f, 804f);
        private static readonly Rectangle Preview = new Rectangle(470f, 190f, 900f, 490f);
        private static readonly Rectangle RightPanel = new Rectangle(1404f, 184f, 452f, 804f);
        private static readonly Rectangle PrimaryButton = new Rectangle(1428f, 858f, 404f, 58f);
        private static readonly Rectangle Footer = new Rectangle(64f, 1014f, 1792f, 38f);

        // 奇珍阁同一套墨金配色：深墨底 + 鎏金强调 + 春青仅用于成功/已获得状态。
        private static readonly Color Background = new Color(7f / 255f, 9f / 255f, 13f / 255f, 0.10f);
        private static readonly Color Panel = new Color(18f / 255f, 23f / 255f, 31f / 255f, 0.88f);
        private static readonly Color PanelDark = new Color(8f / 255f, 11f / 255f, 16f / 255f, 0.94f);
        private static readonly Color PanelSelected = new Color(38f / 255f, 35f / 255f, 28f / 255f, 0.92f);
        private static readonly Color Border = new Color(200f / 255f, 168f / 255f, 88f / 255f, 0.22f);
        private static readonly Color Gold = InkWashTheme.GoldBright;
        private static readonly Color GoldDim = InkWashTheme.TextTertiary;
        private static readonly Color Jade = InkWashTheme.JadePrimary;
        private static readonly Color Text = InkWashTheme.PaperBright;
        private static readonly Color Muted = InkWashTheme.TextSecondary;
        private static readonly Color Locked = new Color(118f / 255f, 112f / 255f, 102f / 255f, 1f);
        private static readonly Color Danger = InkWashTheme.VermilionBright;

        private readonly MountCanvas _canvas;
        private MountSnapshotData _snapshot = new();
        private List<MountEntryData> _mounts = new();
        private MountEntryData _selected = new();
        private int _selectedId;
        private int _tab;
        private int _lastRevision = -1;
        private float _rotation;
        private float _zoom = 1f;
        private float _nextRequest;
        private bool _dragging;
        private float _lastPointerX;
        private bool _hoverPrimary;

        public event Action<string> NavigationRequested;
        public InkParticleSystem ParticleSystem { get; set; }
        private CharacterAttributesComponent _boundCharacter;

        public MountPetPage()
        {
            AnchorPreset = AnchorPresets.StretchAll;
            Offsets = Margin.Zero;
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;
            _canvas = new MountCanvas(this)
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = Float2.Zero,
                Size = DesignSize,
                BackgroundColor = Color.Transparent,
                AutoFocus = true,
            };
            AddChild(_canvas);
            MountClientService.Instance.EnsureAttached();
            MountClientService.Instance.RequestSnapshot();
            _nextRequest = Time.TimeSinceStartup + 4f;
            RefreshLayout();
        }

        public void BindCharacter(CharacterAttributesComponent component) => _boundCharacter = component;

        public void RefreshLayout()
        {
            if (Width <= 0f || Height <= 0f) return;
            float scale = Mathf.Min(Width / DesignWidth, Height / DesignHeight);
            _canvas.Scale = new Float2(scale, scale);
            _canvas.Location = new Float2((Width - DesignWidth * scale) * 0.5f, (Height - DesignHeight * scale) * 0.5f);
        }

        public override void OnParentResized()
        {
            base.OnParentResized();
            RefreshLayout();
        }

        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);
            var service = MountClientService.Instance;
            int revision = service.Revision;
            if (revision != _lastRevision)
            {
                _lastRevision = revision;
                if (service.HasSnapshot)
                {
                    _snapshot = service.Snapshot;
                    SyncSelection();
                }
            }
            if (!service.HasSnapshot && !service.Pending && HundunWorldGame.Instance?.PlayerId > 0 && Time.TimeSinceStartup >= _nextRequest)
            {
                service.RequestSnapshot();
                _nextRequest = Time.TimeSinceStartup + 4f;
            }
        }

        private void SyncSelection()
        {
            _mounts = _snapshot?.Mounts?.ToList() ?? new List<MountEntryData>();
            if (_mounts.Count == 0)
            {
                _selected = null;
                return;
            }
            var selected = _mounts.FirstOrDefault(x => x.TemplateId == _selectedId);
            if (selected == null)
                selected = _mounts.FirstOrDefault(x => x.Active) ?? _mounts.FirstOrDefault(x => x.Owned) ?? _mounts[0];
            _selectedId = selected.TemplateId;
            _selected = selected;
        }

        private void SelectMount(int templateId)
        {
            _selectedId = templateId;
            _rotation = 0f;
            _zoom = 1f;
            SyncSelection();
        }

        private void CycleMount(int direction)
        {
            if (_mounts.Count == 0) return;
            int index = _mounts.FindIndex(x => x.TemplateId == _selectedId);
            index = (index + direction + _mounts.Count) % _mounts.Count;
            SelectMount(_mounts[index].TemplateId);
        }

        private void ToggleRide()
        {
            if (_selected == null || !_selected.Owned || MountClientService.Instance.Pending) return;
            if (_selected.Active) MountClientService.Instance.Dismount();
            else MountClientService.Instance.Ride(_selected.TemplateId);
        }

        private void DrawPage()
        {
            // 不再铺不透明青绿实底：外壳的奇珍阁活水墨背景需要透上来。
            if (Background.A > 0f)
                Render2D.FillRectangle(new Rectangle(Float2.Zero, DesignSize), Background);
            DrawBackdrop();
            DrawHeader();
            DrawList();
            DrawPreview();
            DrawDetails();
            DrawAttributes();
            DrawFooter();
        }

        private void DrawBackdrop()
        {
            Render2D.FillRectangle(new Rectangle(0f, 0f, DesignWidth, 8f), new Color(0.35f, 0.48f, 0.42f, 0.16f));
            for (int i = 0; i < 7; i++)
            {
                float y = 110f + i * 118f;
                Render2D.DrawLine(new Float2(0f, y), new Float2(1920f, y - 90f), new Color(0.22f, 0.38f, 0.36f, 0.045f), 1f);
            }
            InkRenderHelper.FillRadialGradient(new Float2(920f, 438f), 520f, new Color(0.30f, 0.25f, 0.16f, 0.13f), Color.Transparent, 18);
        }

        private void DrawHeader()
        {
            // 奇珍阁式：46px 宋体标题 + 疏排副题 + 朱印 + 渐隐金线。
            DrawText("坐骑", 46f, "坐骑", new Rectangle(64f, 34f, 420f, 62f), Gold, InkWashTheme.FontRole.Display, TextAlignment.Near);
            DrawText("MOUNT ／ 踏雪寻梅，驰骋四时", 14f, "MOUNT ／ 踏雪寻梅，驰骋四时", new Rectangle(68f, 96f, 660f, 26f), GoldDim, InkWashTheme.FontRole.Body, TextAlignment.Near);

            float lineStart = 360f;
            float lineEnd = 1788f;
            for (int i = 0; i < 3; i++)
            {
                var lineColor = new Color(Gold.R, Gold.G, Gold.B, 0.22f - i * 0.07f);
                float seg = (lineEnd - lineStart) / 3f;
                Render2D.FillRectangle(new Rectangle(lineStart + i * seg, 132f, seg + 0.5f, 1f), lineColor);
            }

            // 朱印「骑」
            var sealRect = new Rectangle(1804f, 46f, 52f, 52f);
            InkRenderHelper.FillRoundedRectangle(sealRect, 4f, new Color(InkWashTheme.VermilionPrimary.R,
                InkWashTheme.VermilionPrimary.G, InkWashTheme.VermilionPrimary.B, 0.10f));
            InkRenderHelper.DrawRoundedRectangle(sealRect, 4f, new Color(InkWashTheme.VermilionPrimary.R,
                InkWashTheme.VermilionPrimary.G, InkWashTheme.VermilionPrimary.B, 0.72f), 2f);
            DrawText("骑", 25f, "骑", sealRect, InkWashTheme.VermilionBright, InkWashTheme.FontRole.Display, TextAlignment.Center);

            DrawText("当前乘骑", 14f, "当前乘骑", new Rectangle(1252f, 54f, 94f, 26f), Muted, InkWashTheme.FontRole.Body, TextAlignment.Far);
            string activeName = string.IsNullOrEmpty(_snapshot?.ActiveMountName) ? "未乘骑" : _snapshot.ActiveMountName;
            DrawText(activeName, 25f, activeName, new Rectangle(1480f, 44f, 250f, 42f), Gold, InkWashTheme.FontRole.Display, TextAlignment.Near);
            DrawText($"坐骑 {_snapshot?.OwnedCount ?? 0} 匹", 14f, $"坐骑 {_snapshot?.OwnedCount ?? 0} 匹", new Rectangle(1718f, 54f, 138f, 26f), Muted, InkWashTheme.FontRole.Body, TextAlignment.Far);
        }

        private void DrawList()
        {
            PanelRect(ListPanel);
            DrawText("我的坐骑", 22f, "我的坐骑", new Rectangle(88f, 204f, 210f, 40f), Text, InkWashTheme.FontRole.Display, TextAlignment.Near);
            DrawText($"{_snapshot?.OwnedCount ?? 0} / {_mounts.Count}", 13f, $"{_snapshot?.OwnedCount ?? 0} / {_mounts.Count}", new Rectangle(320f, 208f, 88f, 30f), Muted, InkWashTheme.FontRole.Body, TextAlignment.Far);
            if (_mounts.Count == 0)
            {
                DrawText(MountClientService.Instance.Pending ? "正在同步坐骑…" : "暂无坐骑数据", 16f,
                    MountClientService.Instance.Pending ? "正在同步坐骑…" : "暂无坐骑数据",
                    new Rectangle(88f, 310f, 320f, 60f), Muted, InkWashTheme.FontRole.Body, TextAlignment.Center);
                return;
            }
            for (int i = 0; i < _mounts.Count; i++)
            {
                var mount = _mounts[i];
                var row = new Rectangle(76f, 258f + i * 108f, 346f, 96f);
                bool selected = mount.TemplateId == _selectedId;
                if (selected) InkRenderHelper.FillRoundedRectangle(row, 5f, PanelSelected);
                if (selected) Render2D.FillRectangle(new Rectangle(row.X, row.Y + 10f, 3f, row.Height - 20f), Gold);
                InkRenderHelper.DrawRoundedRectangle(row, 5f, selected ? GoldDim : new Color(0.25f, 0.4f, 0.38f, 0.18f), 1f);
                string initial = string.IsNullOrEmpty(mount.Name) ? "骑" : mount.Name.Substring(0, 1);
                DrawText(initial, 27f, initial, new Rectangle(row.X + 16f, row.Y + 18f, 54f, 56f),
                    mount.Owned ? Jade : Locked, InkWashTheme.FontRole.Display, TextAlignment.Center);
                DrawText(mount.Name, 19f, mount.Name, new Rectangle(row.X + 80f, row.Y + 13f, 190f, 31f),
                    mount.Owned ? Text : Locked, InkWashTheme.FontRole.Display, TextAlignment.Near);
                string badge = mount.Active ? "乘骑中" : mount.Owned ? $"{mount.Grade} · 速度 +{mount.SpeedBonusBps / 100f:0}%" : "未获得";
                DrawText(badge, 13f, badge, new Rectangle(row.X + 80f, row.Y + 49f, 238f, 26f),
                    mount.Active ? Gold : mount.Owned ? Muted : Locked, InkWashTheme.FontRole.Body, TextAlignment.Near);
            }
        }

        private void DrawPreview()
        {
            PanelRect(Preview);
            DrawMountainLines();
            DrawMountIllustration();
            string state = _selected == null ? "等待坐骑数据" : !_selected.Owned ? "尚未获得" : _selected.Active ? "乘骑中" : "已获得";
            var stateRect = new Rectangle(Preview.X + 24f, Preview.Y + 22f, 96f, 30f);
            InkRenderHelper.FillRoundedRectangle(stateRect, 15f, new Color(0.04f, 0.12f, 0.13f, 0.86f));
            InkRenderHelper.DrawRoundedRectangle(stateRect, 15f, _selected?.Active == true ? GoldDim : Border, 1f);
            DrawText(state, 12f, state, stateRect, _selected?.Active == true ? Gold : Muted, InkWashTheme.FontRole.Body, TextAlignment.Center);
            DrawText("拖动旋转 · 滚轮缩放", 12f, "拖动旋转 · 滚轮缩放", new Rectangle(Preview.Right - 250f, Preview.Y + 24f, 226f, 26f), Muted, InkWashTheme.FontRole.Body, TextAlignment.Far);
        }

        private void DrawMountainLines()
        {
            var ink = new Color(0.27f, 0.47f, 0.43f, 0.16f);
            float baseY = Preview.Bottom - 58f;
            var points = new[]
            {
                new Float2(Preview.X, baseY), new Float2(Preview.X + 110f, baseY - 92f),
                new Float2(Preview.X + 205f, baseY - 32f), new Float2(Preview.X + 322f, baseY - 174f),
                new Float2(Preview.X + 470f, baseY - 68f), new Float2(Preview.X + 610f, baseY - 132f),
                new Float2(Preview.X + 760f, baseY - 48f), new Float2(Preview.Right, baseY - 105f),
            };
            for (int i = 1; i < points.Length; i++) Render2D.DrawLine(points[i - 1], points[i], ink, 1.5f);
            Render2D.DrawLine(new Float2(Preview.X, baseY), new Float2(Preview.Right, baseY), ink, 1f);
            for (int i = 0; i < 38; i++)
            {
                float x = Preview.X + 30f + (i * 173f) % 840f;
                float y = Preview.Y + 58f + (i * 97f) % 310f;
                InkRenderHelper.FillCircle(new Float2(x, y), 1f + i % 2, new Color(0.65f, 0.76f, 0.67f, 0.16f));
            }
        }

        private void DrawMountIllustration()
        {
            if (_selected == null) return;
            var appearance = _selected.Appearances?.FirstOrDefault(x => x.Id == _selected.AppearanceId) ?? _selected.Appearances?.FirstOrDefault();
            Color accent = ParseColor(appearance?.Color, Jade);
            accent.A = _selected.Owned ? 0.88f : 0.34f;
            var center = new Float2(Preview.Center.X, Preview.Y + 255f);
            float scale = 1.08f * _zoom;
            float yaw = _rotation;
            float squeeze = 0.62f + Mathf.Abs(Mathf.Cos(yaw)) * 0.38f;
            Float2 P(float x, float y) => center + new Float2(x * scale * squeeze, y * scale + x * scale * Mathf.Sin(yaw) * 0.12f);
            void Poly(Float2[] points, Color fill, Color line)
            {
                var vertices = new Float2[points.Length * 3];
                for (int i = 1; i < points.Length - 1; i++)
                {
                    int offset = (i - 1) * 3;
                    vertices[offset] = P(points[0].X, points[0].Y);
                    vertices[offset + 1] = P(points[i].X, points[i].Y);
                    vertices[offset + 2] = P(points[i + 1].X, points[i + 1].Y);
                }
                Render2D.FillTriangles(vertices, fill);
                for (int i = 0; i < points.Length; i++)
                    Render2D.DrawLine(P(points[i].X, points[i].Y), P(points[(i + 1) % points.Length].X, points[(i + 1) % points.Length].Y), line, 1.5f);
            }
            void Line(float x1, float y1, float x2, float y2, Color color, float width = 1.5f) => Render2D.DrawLine(P(x1, y1), P(x2, y2), color, width);

            var bodyFill = new Color(0.07f, 0.18f, 0.18f, _selected.Owned ? 0.96f : 0.62f);
            var lineColor = accent;
            InkRenderHelper.FillRadialGradient(new Float2(center.X, Preview.Bottom - 54f), 180f * scale, new Color(0.18f, 0.37f, 0.32f, 0.24f), Color.Transparent, 14);
            Render2D.DrawLine(P(-185f, 122f), P(190f, 122f), new Color(0.4f, 0.57f, 0.48f, 0.25f), 1f);

            Poly(new[] { new Float2(-126f, -42f), new Float2(-73f, -79f), new Float2(58f, -72f), new Float2(119f, -35f), new Float2(100f, 31f), new Float2(12f, 58f), new Float2(-100f, 28f) }, bodyFill, lineColor);
            Poly(new[] { new Float2(74f, -60f), new Float2(117f, -134f), new Float2(157f, -150f), new Float2(180f, -127f), new Float2(146f, -83f), new Float2(116f, -25f) }, bodyFill, lineColor);
            Poly(new[] { new Float2(126f, -142f), new Float2(157f, -166f), new Float2(218f, -154f), new Float2(234f, -129f), new Float2(202f, -112f), new Float2(152f, -112f) }, bodyFill, lineColor);
            Poly(new[] { new Float2(151f, -160f), new Float2(145f, -191f), new Float2(164f, -174f), new Float2(178f, -198f), new Float2(181f, -157f) }, bodyFill, lineColor);
            Poly(new[] { new Float2(190f, -154f), new Float2(196f, -183f), new Float2(207f, -160f), new Float2(218f, -178f), new Float2(220f, -148f) }, bodyFill, lineColor);
            Line(-111f, -33f, -151f, -86f, lineColor, 3f);
            Line(-151f, -86f, -172f, -65f, lineColor, 3f);
            Line(-165f, -70f, -185f, -91f, lineColor, 2f);
            Line(-94f, 29f, -105f, 105f, lineColor, 5f);
            Line(-105f, 105f, -127f, 121f, lineColor, 4f);
            Line(-65f, 40f, -56f, 104f, lineColor, 4f);
            Line(-56f, 104f, -38f, 120f, lineColor, 3f);
            Line(62f, 37f, 82f, 103f, lineColor, 5f);
            Line(82f, 103f, 63f, 122f, lineColor, 4f);
            Line(95f, 25f, 128f, 93f, lineColor, 4f);
            Line(128f, 93f, 149f, 112f, lineColor, 3f);
            Line(-88f, -52f, 72f, -50f, new Color(lineColor.R, lineColor.G, lineColor.B, 0.34f), 1f);
            Line(-73f, 35f, 77f, 34f, new Color(lineColor.R, lineColor.G, lineColor.B, 0.24f), 1f);
            Line(175f, -137f, 201f, -134f, Gold, 2f);
            InkRenderHelper.FillCircle(P(201f, -134f), 2.2f * scale, Gold);
            Line(126f, -106f, 186f, -112f, GoldDim, 2f);
            Line(70f, -67f, 111f, -111f, GoldDim, 2f);
            Line(86f, -77f, 126f, -109f, GoldDim, 1f);
            Line(-45f, 57f, 49f, 53f, GoldDim, 2f);

            if (_selected.CanFly || _selected.Name.Contains("鹿") || _selected.Name.Contains("牛"))
            {
                if (_selected.CanFly)
                {
                    Poly(new[] { new Float2(-35f, -45f), new Float2(-120f, -120f), new Float2(-12f, -88f), new Float2(74f, -48f) }, bodyFill, lineColor);
                    Poly(new[] { new Float2(8f, -48f), new Float2(98f, -114f), new Float2(90f, -55f), new Float2(43f, -26f) }, bodyFill, lineColor);
                }
                else if (_selected.Name.Contains("鹿"))
                {
                    Line(137f, -164f, 112f, -215f, lineColor, 2f);
                    Line(137f, -164f, 165f, -218f, lineColor, 2f);
                    Line(112f, -215f, 89f, -230f, lineColor, 2f);
                    Line(165f, -218f, 187f, -232f, lineColor, 2f);
                }
                else
                {
                    Line(146f, -163f, 119f, -198f, lineColor, 3f);
                    Line(177f, -161f, 208f, -193f, lineColor, 3f);
                }
            }
        }

        private void DrawDetails()
        {
            string[] tabs = { "外观", "马具装备", "坐骑技能" };
            for (int i = 0; i < tabs.Length; i++)
            {
                var rect = new Rectangle(492f + i * 170f, 704f, 148f, 44f);
                if (i == _tab)
                {
                    InkRenderHelper.FillRoundedRectangle(rect, 4f, PanelSelected);
                    Render2D.FillRectangle(new Rectangle(rect.X + 22f, rect.Bottom - 2f, rect.Width - 44f, 2f), Gold);
                }
                DrawText(tabs[i], 17f, tabs[i], rect, i == _tab ? Gold : Muted, InkWashTheme.FontRole.Display, TextAlignment.Center);
            }
            if (_selected == null) return;
            if (_tab == 0)
            {
                DrawText("外观 · 染色", 17f, "外观 · 染色", new Rectangle(492f, 770f, 300f, 32f), Text, InkWashTheme.FontRole.Display, TextAlignment.Near);
                var appearances = _selected.Appearances ?? new List<MountAppearanceData>();
                for (int i = 0; i < appearances.Count; i++)
                {
                    var appearance = appearances[i];
                    var rect = new Rectangle(492f + i * 196f, 816f, 176f, 108f);
                    bool active = appearance.Id == _selected.AppearanceId;
                    InkRenderHelper.FillRoundedRectangle(rect, 5f, active ? PanelSelected : PanelDark);
                    InkRenderHelper.DrawRoundedRectangle(rect, 5f, active ? Gold : Border, 1f);
                    InkRenderHelper.FillCircle(new Float2(rect.Center.X, rect.Y + 38f), 17f, ParseColor(appearance.Color, Jade));
                    DrawText(appearance.Name, 14f, appearance.Name, new Rectangle(rect.X, rect.Y + 66f, rect.Width, 28f), active ? Gold : Muted, InkWashTheme.FontRole.Body, TextAlignment.Center);
                }
                DrawText(_selected.Lore, 14f, _selected.Lore, new Rectangle(492f, 944f, 856f, 34f), Muted, InkWashTheme.FontRole.Body, TextAlignment.Near);
            }
            else if (_tab == 1)
            {
                DrawText("马具装备", 17f, "马具装备", new Rectangle(492f, 770f, 300f, 32f), Text, InkWashTheme.FontRole.Display, TextAlignment.Near);
                for (int i = 0; i < 3; i++)
                {
                    var rect = new Rectangle(492f + i * 204f, 814f, 184f, 112f);
                    InkRenderHelper.FillRoundedRectangle(rect, 5f, PanelDark);
                    InkRenderHelper.DrawRoundedRectangle(rect, 5f, Border, 1f);
                    DrawText(new[] { "鞍", "辔", "蹄" }[i], 27f, new[] { "鞍", "辔", "蹄" }[i], new Rectangle(rect.X, rect.Y + 17f, rect.Width, 45f), Locked, InkWashTheme.FontRole.Display, TextAlignment.Center);
                    DrawText("空置", 12f, "空置", new Rectangle(rect.X, rect.Y + 70f, rect.Width, 26f), Muted, InkWashTheme.FontRole.Body, TextAlignment.Center);
                }
                DrawText("马具系统尚未开放，当前不显示虚构装备。", 14f, "马具系统尚未开放，当前不显示虚构装备。", new Rectangle(492f, 944f, 856f, 34f), Muted, InkWashTheme.FontRole.Body, TextAlignment.Near);
            }
            else
            {
                DrawText("坐骑技能", 17f, "坐骑技能", new Rectangle(492f, 770f, 300f, 32f), Text, InkWashTheme.FontRole.Display, TextAlignment.Near);
                var rect = new Rectangle(492f, 814f, 856f, 112f);
                InkRenderHelper.FillRoundedRectangle(rect, 5f, PanelDark);
                InkRenderHelper.DrawRoundedRectangle(rect, 5f, Border, 1f);
                DrawText(_selected.SkillName, 20f, _selected.SkillName, new Rectangle(rect.X + 24f, rect.Y + 18f, 260f, 34f), Gold, InkWashTheme.FontRole.Display, TextAlignment.Near);
                DrawText(_selected.SkillDescription, 14f, _selected.SkillDescription, new Rectangle(rect.X + 24f, rect.Y + 56f, 804f, 38f), Muted, InkWashTheme.FontRole.Body, TextAlignment.Near);
                DrawText("技能效果由坐骑模板定义。", 13f, "技能效果由坐骑模板定义。", new Rectangle(492f, 944f, 856f, 34f), Muted, InkWashTheme.FontRole.Body, TextAlignment.Near);
            }
        }

        private void DrawAttributes()
        {
            PanelRect(RightPanel);
            if (_selected == null) return;
            DrawText("坐骑属性", 22f, "坐骑属性", new Rectangle(1428f, 208f, 300f, 38f), Text, InkWashTheme.FontRole.Display, TextAlignment.Near);
            DrawText($"{_selected.Grade} · {_selected.Category}", 14f, $"{_selected.Grade} · {_selected.Category}", new Rectangle(1428f, 256f, 220f, 30f), Gold, InkWashTheme.FontRole.Body, TextAlignment.Near);
            DrawText($"Lv.{_selected.Level} / {_selected.MaxLevel}", 13f, $"Lv.{_selected.Level} / {_selected.MaxLevel}", new Rectangle(1678f, 256f, 154f, 30f), Muted, InkWashTheme.FontRole.Body, TextAlignment.Far);
            Render2D.DrawLine(new Float2(1428f, 306f), new Float2(1832f, 306f), Border, 1f);
            Property("移动速度", $"+{_selected.SpeedBonusBps / 100f:0}%", Jade, 340f);
            Property("气血上限", $"+{_selected.HealthBonusBps / 100f:0}%", Text, 410f);
            Property("闪避", $"+{_selected.EvasionBonus}", Text, 480f);
            Render2D.DrawLine(new Float2(1428f, 550f), new Float2(1832f, 550f), Border, 1f);
            DrawText("获取方式", 14f, "获取方式", new Rectangle(1428f, 580f, 300f, 28f), GoldDim, InkWashTheme.FontRole.Display, TextAlignment.Near);
            DrawText(_selected.Acquisition, 16f, _selected.Acquisition, new Rectangle(1428f, 616f, 404f, 38f), _selected.Owned ? Text : Locked, InkWashTheme.FontRole.Body, TextAlignment.Near);
            DrawText(_selected.Lore, 14f, _selected.Lore, new Rectangle(1428f, 674f, 404f, 74f), Muted, InkWashTheme.FontRole.Body, TextAlignment.Near, wrapping: TextWrapping.WrapWords);
            var service = MountClientService.Instance;
            bool enabled = _selected.Owned && !service.Pending;
            var fill = !enabled ? new Color(0.15f, 0.22f, 0.21f, 0.9f) : _hoverPrimary ? new Color(0.36f, 0.42f, 0.31f, 1f) : new Color(0.28f, 0.35f, 0.26f, 1f);
            InkRenderHelper.FillRoundedRectangle(PrimaryButton, 5f, fill);
            InkRenderHelper.DrawRoundedRectangle(PrimaryButton, 5f, enabled ? Gold : Border, 1f);
            string action = service.Pending ? "等待服务端确认…" : !_selected.Owned ? "尚未获得" : _selected.Active ? "收回坐骑" : "乘骑";
            DrawText(action, 20f, action, PrimaryButton, enabled ? Gold : Locked, InkWashTheme.FontRole.Display, TextAlignment.Center);
            string status = service.LastMessage;
            if (!string.IsNullOrEmpty(status) && (!service.LastSuccess || service.Pending))
                DrawText(status, 12f, status, new Rectangle(1428f, 930f, 404f, 34f), Danger, InkWashTheme.FontRole.Body, TextAlignment.Center);
        }

        private void Property(string label, string value, Color valueColor, float y)
        {
            DrawText(label, 15f, label, new Rectangle(1428f, y, 240f, 34f), Muted, InkWashTheme.FontRole.Body, TextAlignment.Near);
            DrawText(value, 22f, value, new Rectangle(1668f, y - 2f, 164f, 38f), valueColor, InkWashTheme.FontRole.Number, TextAlignment.Far);
        }

        private void DrawFooter()
        {
            Render2D.DrawLine(new Float2(64f, Footer.Y), new Float2(1856f, Footer.Y), new Color(0.3f, 0.44f, 0.4f, 0.3f), 1f);
            DrawText("Tab 切换坐骑   ·   左右方向键旋转   ·   Enter 乘骑/收回   ·   Esc 返回", 13f,
                "Tab 切换坐骑   ·   左右方向键旋转   ·   Enter 乘骑/收回   ·   Esc 返回",
                Footer, Muted, InkWashTheme.FontRole.Body, TextAlignment.Center);
        }

        private static void PanelRect(Rectangle rect)
        {
            InkRenderHelper.FillRoundedRectangle(new Rectangle(rect.X + 4f, rect.Y + 7f, rect.Width, rect.Height), 7f, new Color(0f, 0f, 0f, 0.22f));
            // 奇珍阁式纵向墨色玻璃渐变 + 顶部一线高光，替代旧纯青块。
            InkGradientPainter.FillRoundedVertical(rect, 7f,
                new Color(30f / 255f, 36f / 255f, 45f / 255f, 0.90f),
                new Color(7f / 255f, 9f / 255f, 13f / 255f, 0.95f));
            Render2D.FillRectangle(new Rectangle(rect.X + 8f, rect.Y + 1f, Mathf.Max(0f, rect.Width - 16f), 1f),
                new Color(1f, 1f, 1f, 0.04f));
            InkRenderHelper.DrawRoundedRectangle(rect, 7f, Border, 1f);
        }

        private static void DrawText(string text, float size, string value, Rectangle rect, Color color,
            InkWashTheme.FontRole role = InkWashTheme.FontRole.Body, TextAlignment horizontal = TextAlignment.Near,
            TextAlignment vertical = TextAlignment.Center, TextWrapping wrapping = TextWrapping.NoWrap)
        {
            var font = InkRenderHelper.GetFontRef(role, size).GetFont();
            if (font != null && !string.IsNullOrEmpty(value)) Render2D.DrawText(font, value, rect, color, horizontal, vertical, wrapping);
        }

        private static Color ParseColor(string value, Color fallback)
        {
            if (string.IsNullOrEmpty(value) || !value.StartsWith("#") || value.Length != 7) return fallback;
            try
            {
                return new Color(Convert.ToByte(value.Substring(1, 2), 16) / 255f,
                    Convert.ToByte(value.Substring(3, 2), 16) / 255f,
                    Convert.ToByte(value.Substring(5, 2), 16) / 255f, 1f);
            }
            catch (FormatException) { return fallback; }
        }

        private bool HitList(Float2 point, out int templateId)
        {
            templateId = 0;
            if (!ListPanel.Contains(point)) return false;
            int index = (int)((point.Y - 258f) / 108f);
            if (index < 0 || index >= _mounts.Count) return false;
            var row = new Rectangle(76f, 258f + index * 108f, 346f, 96f);
            if (!row.Contains(point)) return false;
            templateId = _mounts[index].TemplateId;
            return true;
        }

        private int HitTab(Float2 point)
        {
            for (int i = 0; i < 3; i++)
                if (new Rectangle(492f + i * 170f, 704f, 148f, 44f).Contains(point)) return i;
            return -1;
        }

        private int HitAppearance(Float2 point)
        {
            if (_tab != 0 || _selected == null) return -1;
            var appearances = _selected.Appearances ?? new List<MountAppearanceData>();
            for (int i = 0; i < appearances.Count; i++)
                if (new Rectangle(492f + i * 196f, 816f, 176f, 108f).Contains(point)) return i;
            return -1;
        }

        private sealed class MountCanvas : Control
        {
            private readonly MountPetPage _page;
            public MountCanvas(MountPetPage page) => _page = page;

            public override void Draw() => _page.DrawPage();

            public override bool OnMouseDown(Float2 location, MouseButton button)
            {
                if (button != MouseButton.Left) return base.OnMouseDown(location, button);
                Focus();
                if (_page.HitList(location, out int templateId)) { _page.SelectMount(templateId); return true; }
                int tab = _page.HitTab(location);
                if (tab >= 0) { _page._tab = tab; return true; }
                int appearance = _page.HitAppearance(location);
                if (appearance >= 0 && _page._selected?.Owned == true)
                {
                    MountClientService.Instance.SelectAppearance(_page._selected.TemplateId, _page._selected.Appearances[appearance].Id);
                    return true;
                }
                if (PrimaryButton.Contains(location)) { _page.ToggleRide(); return true; }
                if (Preview.Contains(location))
                {
                    _page._dragging = true;
                    _page._lastPointerX = location.X;
                    return true;
                }
                return base.OnMouseDown(location, button);
            }

            public override void OnMouseMove(Float2 location)
            {
                base.OnMouseMove(location);
                _page._hoverPrimary = PrimaryButton.Contains(location);
                if (_page._dragging && Preview.Contains(location))
                {
                    _page._rotation += (location.X - _page._lastPointerX) * 0.012f;
                    _page._lastPointerX = location.X;
                }
            }

            public override bool OnMouseUp(Float2 location, MouseButton button)
            {
                _page._dragging = false;
                return base.OnMouseUp(location, button);
            }

            public override void OnMouseLeave()
            {
                _page._dragging = false;
                _page._hoverPrimary = false;
                base.OnMouseLeave();
            }

            public override bool OnMouseWheel(Float2 location, float deltaTime)
            {
                if (!Preview.Contains(location)) return base.OnMouseWheel(location, deltaTime);
                _page._zoom = Mathf.Clamp(_page._zoom + (deltaTime > 0f ? 0.08f : -0.08f), 0.72f, 1.35f);
                return true;
            }

            public override bool OnKeyDown(KeyboardKeys key)
            {
                if (ActionBarInputGate.IsTextEntryFocused()) return base.OnKeyDown(key);
                if (key == KeyboardKeys.Tab) { _page.CycleMount(Input.GetKey(KeyboardKeys.Shift) ? -1 : 1); return true; }
                if (key == KeyboardKeys.ArrowLeft) { _page._rotation -= 0.18f; return true; }
                if (key == KeyboardKeys.ArrowRight) { _page._rotation += 0.18f; return true; }
                if (key == KeyboardKeys.Return) { _page.ToggleRide(); return true; }
                // Esc 不在这里处理：由 MainUIManager 的中央链路统一"退回游戏"。
                return base.OnKeyDown(key);
            }
        }
    }
}
