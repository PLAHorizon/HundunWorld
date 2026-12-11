// PCG 插件 - 画布：节点读数叠加与 UE5 式右键命令
// 属于 FlaxEngine PCG 插件。见 docs/PCG_PLUGIN_DESIGN.md §6.2。

using System;
using System.Collections.Generic;
using FlaxEditor;
using FlaxEditor.GUI.ContextMenu;
using FlaxEditor.Surface;
using FlaxEngine;
using FlaxEngine.GUI;

namespace PCGEditor
{
    /// <summary>一个节点在画布上的调试读数：一段文字加一个颜色。</summary>
    internal readonly struct PCGNodeBadge
    {
        /// <summary>显示在节点右上角的短文本（例如「1.2k 点」「错误」「未运行」）。</summary>
        public readonly string Text;

        /// <summary>文字与边框的颜色；调用方已经按状态选好。</summary>
        public readonly Color Color;

        public PCGNodeBadge(string text, Color color)
        {
            Text = text;
            Color = color;
        }
    }

    /// <summary>画布可以发给窗口的命令。</summary>
    internal enum PCGSurfaceCommand
    {
        FrameAll,
        FrameSelection,
        FormatGraph,
        ToggleGridSnapping,
        CommentSelection,
        DryRun,
        ToggleNodeBadges,
    }

    /// <summary>
    /// 画布要向窗口要的两样东西：每个节点的读数，以及执行视图/编辑命令的去处。
    /// </summary>
    /// <remarks>
    /// 画布不自己算读数：读数来自执行侧（试跑记录）与编译侧（诊断），两者都在窗口手里。
    /// 把它们放进画布会让画布依赖执行器，而画布本该只负责画。
    /// </remarks>
    internal interface IPCGSurfaceHost
    {
        /// <summary>当前是否应该画节点读数（窗口的开关与「有没有数据」的合取）。</summary>
        bool ShowNodeBadges { get; }

        /// <summary>取某个画布节点的读数；没有可说的东西时返回 false。</summary>
        bool TryGetNodeBadge(uint nodeId, out PCGNodeBadge badge);

        /// <summary>执行一条来自画布右键菜单的命令。</summary>
        void OnSurfaceCommand(PCGSurfaceCommand command);
    }

    /// <summary>
    /// PCG 的 Visject 画布：在引擎画完节点之后，把每个节点的执行读数画在节点上，
    /// 并往右键菜单里补上视图/编辑命令。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 读数叠加对应 UE5 PCG Graph 里「每个节点显示产出点数」的那一档体验：设计师不必
    /// 逐个点节点、看状态栏，而是**一眼**看出"哪个采样器吐了一万点、哪个过滤器一个都没留下、
    /// 哪个节点根本没跑"。这三件事在屏幕上长得完全不同，而在试跑报告里都只是数字。
    /// </para>
    /// <para>
    /// 叠加画在 <see cref="VisjectSurface.DrawContents"/> 的 base 调用**之后**：那一句正是
    /// 引擎把节点画完的地方，于是读数在最上层，且坐标是画布本地坐标（引擎只在画连线时
    /// 推视图变换）。节点矩形在根控件空间里，所以用 <c>SurfaceRoot.PointToParent</c> 换算，
    /// 与引擎自己画输入括号时用的是同一条换算。
    /// </para>
    /// </remarks>
    internal sealed class PCGSurface : VisjectSurface
    {
        private readonly IPCGSurfaceHost _host;

        public PCGSurface(
            IVisjectSurfaceOwner owner, Action onSave, Undo undo, SurfaceStyle style,
            List<GroupArchetype> groups, bool supportsDebugging, IPCGSurfaceHost host)
            : base(owner, onSave, undo, style, groups, supportsDebugging)
        {
            _host = host;
        }

        /// <inheritdoc />
        protected override void DrawContents()
        {
            // 引擎在这里把节点、连线与注释画完。
            base.DrawContents();

            DrawNodeBadges();
        }

        /// <summary>把每个节点的读数画在它自己的右上角，并按状态给一圈边框。</summary>
        private void DrawNodeBadges()
        {
            if (_host == null || !_host.ShowNodeBadges)
                return;

            var nodes = Nodes;
            var root = SurfaceRoot;

            if (nodes == null || nodes.Count == 0 || root == null)
                return;

            float scale = Mathf.Abs(root.Scale.X);

            // 缩得太小的时候节点本身都看不清，读数只会糊成一团；边框仍然有用。
            bool drawText = scale >= 0.35f;

            // 裁到画布自己的矩形：这个窗口里画布右边是参数列，而画布的绘制不受子控件边界裁剪，
            // 不裁的话读数会画到参数列上面去。
            var viewRect = new Rectangle(Float2.Zero, Size);
            Render2D.PushClip(ref viewRect);

            // 用引擎的 GUI 样式，而不是本类的 SurfaceStyle 字段（同名字段会遮蔽它）。
            var font = FlaxEngine.GUI.Style.Current.FontSmall;
            float textScale = Mathf.Clamp(scale, 0.65f, 1.1f);

            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];

                if (node == null || !_host.TryGetNodeBadge(node.ID, out var badge))
                    continue;

                var nodeRect = new Rectangle(
                    root.PointToParent(node.Bounds.UpperLeft), node.Bounds.Size * scale);

                if (nodeRect.Width < 2.0f || nodeRect.Height < 2.0f)
                    continue;

                // 状态色边框：即使缩到看不清文字，一眼也能看出哪个节点红了。
                Render2D.DrawRectangle(nodeRect, badge.Color.AlphaMultiplied(0.9f), 1.5f);

                if (!drawText)
                    continue;

                var measured = font.MeasureText(badge.Text);
                float width = measured.X * textScale + 10.0f;
                float height = measured.Y * textScale + 4.0f;

                if (nodeRect.Width < width + 6.0f)
                    continue;

                var badgeRect = new Rectangle(
                    nodeRect.Right - width - 3.0f, nodeRect.Top + 3.0f, width, height);

                Render2D.FillRectangle(badgeRect, new Color(0.03f, 0.03f, 0.04f, 0.82f));
                Render2D.DrawText(
                    font, badge.Text, badgeRect, badge.Color,
                    TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap, 1.0f, textScale);
            }

            Render2D.PopClip();
        }

        /// <inheritdoc />
        /// <remarks>
        /// 引擎在节点上右键时调这个钩子，此时标准项（复制/粘贴/删除/断点）已经加好。
        /// 这里补的是 UE5 里右键节点会有的那几档视图与整理命令——它们不改变图数据，
        /// 所以放在同一个菜单里不会让"删除"这种危险项混进常用项。
        /// </remarks>
        protected override void OnShowSecondaryContextMenu(ContextMenu menu, SurfaceControl controlUnderMouse)
        {
            base.OnShowSecondaryContextMenu(menu, controlUnderMouse);

            if (menu == null || _host == null)
                return;

            menu.AddSeparator();

            menu.AddButton("聚焦选中", "F", () => _host.OnSurfaceCommand(PCGSurfaceCommand.FrameSelection));
            menu.AddButton("全图", "Shift+F", () => _host.OnSurfaceCommand(PCGSurfaceCommand.FrameAll));
            menu.AddButton("整理图布局", () => _host.OnSurfaceCommand(PCGSurfaceCommand.FormatGraph));
            menu.AddButton("注释选中", () => _host.OnSurfaceCommand(PCGSurfaceCommand.CommentSelection));

            var grid = menu.AddButton("网格吸附", () => _host.OnSurfaceCommand(PCGSurfaceCommand.ToggleGridSnapping));
            grid.Checked = GridSnappingEnabled;

            menu.AddSeparator();

            menu.AddButton("试跑本图", () => _host.OnSurfaceCommand(PCGSurfaceCommand.DryRun));

            var badges = menu.AddButton("显示节点读数", () => _host.OnSurfaceCommand(PCGSurfaceCommand.ToggleNodeBadges));
            badges.Checked = _host.ShowNodeBadges;
        }

        /// <inheritdoc />
        /// <remarks>
        /// 引擎已经通过 InputActions 处理了删除/全选/复制/自动排版这些键；这里只补 F——
        /// UE5 里它把视图拉到选中节点（没选中时拉整张图）。先问 base，所以永不抢引擎的键。
        /// </remarks>
        public override bool OnKeyDown(KeyboardKeys key)
        {
            if (base.OnKeyDown(key))
                return true;

            if (key == KeyboardKeys.F)
            {
                FocusSelectionOrWholeGraph();
                return true;
            }

            return false;
        }
    }
}
