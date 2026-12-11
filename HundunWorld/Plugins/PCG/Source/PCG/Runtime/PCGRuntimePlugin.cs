// PCG Plugin - Runtime plugin entry point

using System;
using FlaxEngine;

namespace PCG.Runtime
{
    /// <summary>
    /// Runtime entry point for the PCG plugin.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Responsibility is deliberately small: register the node types, and drop every piece of cached state
    /// when scripts reload. Everything else lives in the components and nodes so it can be unit tested
    /// without an engine running.
    /// </para>
    /// <para>
    /// <b>Script reload.</b> Flax destroys all script instances on reload and unloads the assembly. Static
    /// tables that hold delegates into that assembly must be cleared, or the next call would be into types
    /// that no longer exist. The runtime side listens to <c>Level.ScriptsReload</c>; the editor side has its
    /// own richer set of events and is handled by <c>PCGEditorPlugin</c>.
    /// </para>
    /// </remarks>
    public class PCGRuntimePlugin : GamePlugin
    {
        private static PCGRuntimePlugin _instance;

        /// <summary>The active plugin instance, or null when the plugin is not loaded.</summary>
        public static PCGRuntimePlugin Instance => _instance;

        /// <summary>Creates the plugin and its description.</summary>
        public PCGRuntimePlugin()
        {
            _description = new PluginDescription
            {
                Name = "PCG",
                Category = "Procedural",
                Author = "HundunWorld",
                Description = "PCG - procedural content generation: point-based graph evaluation over terrain",
                Version = new Version(1, 0),
                IsAlpha = true,
                IsBeta = false,
            };
        }

        /// <inheritdoc />
        public override void Initialize()
        {
            _instance = this;

            // Register unconditionally: a player build and a headless server both need the node table so a
            // PCGVolume can run at runtime.
            int count = PCGNodeRegistration.RegisterAll();
            Debug.Log($"[PCG] runtime plugin initialized with {count} node type(s).");

            // 打包后图/场景文档都是裸文件，包体里是否有它们决定"区域内容能不能落地"。
            // 开机把内容根与图目录打一行，客户端渲染不出 PCG 改动时第一眼看这里。
            LogContentRoots();

#if FLAX_EDITOR
            // Level.ScriptsReload / ScriptsReloaded 是编辑器专属事件（未导出到非编辑器目标），
            // 而脚本重载本身也只发生在编辑器，故整段订阅只在编辑器编译。
            Level.ScriptsReload += OnScriptsReload;
            Level.ScriptsReloaded += OnScriptsReloaded;
#endif

            base.Initialize();
        }

        /// <inheritdoc />
        public override void Deinitialize()
        {
#if FLAX_EDITOR
            Level.ScriptsReload -= OnScriptsReload;
            Level.ScriptsReloaded -= OnScriptsReloaded;
#endif

            ClearCachedState();

            _instance = null;
            Debug.Log("[PCG] runtime plugin unloaded.");
            base.Deinitialize();
        }

        /// <summary>
        /// 打印内容根与图文件的可读情况。
        /// </summary>
        /// <remarks>
        /// 发布版最容易坏的一环不在代码里：图和场景文档是 <c>Content/PCG</c> 下的裸 JSON，
        /// 打包器只带烤过的资产。少了它们，区域文档会在预检阶段被整份拒掉，
        /// 玩家看到的就是"别人的世界被 PCG 改过、我这台没改"。
        /// 开机打一行"找到几张图"，比事后从一堆"图找不到"的警告里倒推要快得多。
        /// </remarks>
        private static void LogContentRoots()
        {
            try
            {
                var roots = PCGContentSearch.Roots();
                int graphs = PCGGraphFile.ListGraphs().Length;

                Debug.Log($"[PCG] 内容根 {roots.Count} 个：{string.Join(" | ", roots)}；" +
                          $"图目录 {PCGGraphFile.DefaultFolder()}（{graphs} 张图）。");

                if (graphs == 0 && !Engine.IsEditor)
                {
                    Debug.LogWarning(
                        "[PCG] 发布版里一张图都没读到：区域图层/散布会在预检阶段被整份拒掉。" +
                        "请把 Content/PCG/{Graphs,Scenes,Specs} 随包发布（可镜像到 <GameDir>/Data/PCG 下），" +
                        "见 scripts/copy-pcg-content.ps1。");
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PCG] 内容根自检失败：{ex.GetType().Name}: {ex.Message}");
            }
        }

#if FLAX_EDITOR
        private void OnScriptsReload()
        {
            // Runs before the assembly is swapped, so release everything holding references into it.
            Debug.Log("[PCG] scripts reload starting: clearing cached state.");
            ClearCachedState();
        }

        private void OnScriptsReloaded()
        {
            // Runs after the new assembly is live, so the node table can be rebuilt against it.
            int count = PCGNodeRegistration.RegisterAll();
            Debug.Log($"[PCG] scripts reloaded: re-registered {count} node type(s).");
        }
#endif

        /// <summary>
        /// Releases every piece of plugin static state.
        /// </summary>
        /// <remarks>
        /// Keep this exhaustive. Anything static that survives a reload while holding a type, delegate or
        /// asset reference is a latent failure that shows up later as a missing-method or stale-asset error
        /// far from its cause.
        /// </remarks>
        public static void ClearCachedState()
        {
            PCGNodeRegistration.UnregisterAll();
            TerrainSampling.PCGTerrainCalibrationStore.Clear();
        }
    }
}
