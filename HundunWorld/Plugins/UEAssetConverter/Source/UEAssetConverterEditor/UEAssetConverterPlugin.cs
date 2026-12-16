using System;
using FlaxEditor;
using FlaxEngine;

namespace UEAssetConverterEditor
{
    /// <summary>
    /// 编辑器入口：Tools 菜单挂「UE 资产转换器」。
    /// 菜单按钮带重试添加 —— 编辑器 UI 在 InitializeEditor 阶段可能还没建好，
    /// 只加一次会在部分启动路径上静默消失（PCG / MetaHuman 两个插件踩过同一坑）。
    /// </summary>
    public sealed class UEAssetConverterPlugin : EditorPlugin
    {
        private bool _menuAdded;

        public UEAssetConverterPlugin()
        {
            _description = new PluginDescription
            {
                Name = "UE 资产转换器",
                Category = "Pipeline",
                Author = "HundunWorld",
                Description = "把 UE 的 .uasset（贴图 / 静态网格 / 骨骼网格 / 动画）转换成 Flax 的 .flax 资产",
                Version = new Version(1, 0),
                IsAlpha = true,
            };
        }

        public override void InitializeEditor()
        {
            base.InitializeEditor();

            TryAddMenuButton();

            if (Editor != null)
                Editor.EditorUpdate += OnEditorUpdateForAutomation;

            if (!_menuAdded && Editor != null)
                Editor.EditorUpdate += OnEditorUpdateForMenu;
        }

        private void OnEditorUpdateForMenu()
        {
            TryAddMenuButton();

            if (_menuAdded && Editor != null)
                Editor.EditorUpdate -= OnEditorUpdateForMenu;
        }

        private void OnEditorUpdateForAutomation()
        {
            UeAutomation.OnEditorUpdate();
        }

        private void TryAddMenuButton()
        {
            if (_menuAdded)
                return;

            try
            {
                if (Editor?.UI == null)
                    return;

                Editor.UI.AddMenuButton("Tools", "UE 资产转换器", OpenTool);
                _menuAdded = true;
            }
            catch (Exception ex)
            {
                Debug.Log("[UEAssetConverter] 菜单按钮添加失败，稍后重试：" + ex.Message);
            }
        }

        private void OpenTool()
        {
            if (Editor == null)
            {
                Debug.Log("[UEAssetConverter] 编辑器尚未就绪，请稍后再试。");
                return;
            }

            UeAssetConverterWindow.ShowFor(Editor);
        }

        public override void DeinitializeEditor()
        {
            try
            {
                if (Editor != null)
                {
                    Editor.EditorUpdate -= OnEditorUpdateForMenu;
                    Editor.EditorUpdate -= OnEditorUpdateForAutomation;
                }
            }
            catch (Exception)
            {
                // 编辑器可能已经在拆事件源
            }

            _menuAdded = false;
            base.DeinitializeEditor();
        }
    }
}
