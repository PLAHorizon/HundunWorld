using System;
using FlaxEngine;
using FlaxEditor;

namespace PlanetRegionEditorEditor
{
    /// <summary>
    /// 星球地图区域编辑器插件入口：在 Flax 编辑器的 Tools 菜单里挂一个"星球地图区域编辑器"窗口。
    /// <para>在现有超大星球地形底图上用曲线划分地图区域（相邻区域共用曲线边界），
    /// 为区域命名、配色、标注城市/界碑/NPC/野怪出没点等标识，内容保存到
    /// <c>Data/PlanetMap/regions.json</c>，客户端小地图与天下舆图读取同一份文件。</para>
    /// </summary>
    public class PlanetRegionEditorPlugin : EditorPlugin
    {
        private bool _menuAdded;

        public PlanetRegionEditorPlugin()
        {
            _description = new PluginDescription
            {
                Name = "PlanetRegionEditor",
                Category = "Editor",
                Author = "HundunWorld",
                Description = "超大星球地形底图区域编辑器：曲线划分地图区域（共用边界）、区域命名配色、城市/界碑/NPC/野怪出没点等标识标注",
                Version = new Version(1, 0),
                IsAlpha = false,
                IsBeta = false,
            };
        }

        /// <inheritdoc />
        public override void InitializeEditor()
        {
            base.InitializeEditor();

            TryAddMenuButton();
            if (!_menuAdded && Editor != null)
                Editor.EditorUpdate += OnEditorUpdateForMenu;
        }

        private void OnEditorUpdateForMenu()
        {
            TryAddMenuButton();
            if (_menuAdded && Editor != null)
                Editor.EditorUpdate -= OnEditorUpdateForMenu;
        }

        private void TryAddMenuButton()
        {
            if (_menuAdded)
                return;

            try
            {
                if (Editor?.UI == null)
                    return;

                Editor.UI.AddMenuButton("Tools", "星球地图区域编辑器", () => PlanetRegionEditorWindow.ShowWindow());
                _menuAdded = true;
                Debug.Log("[PlanetRegionEditor] 菜单按钮已添加: Tools → 星球地图区域编辑器");
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[PlanetRegionEditor] 菜单按钮添加失败: " + ex.Message);
            }
        }

        /// <inheritdoc />
        public override void DeinitializeEditor()
        {
            try
            {
                if (Editor != null)
                    Editor.EditorUpdate -= OnEditorUpdateForMenu;
            }
            catch
            {
                // 卸载阶段的菜单解绑失败没有可操作意义。
            }

            base.DeinitializeEditor();
        }
    }
}
