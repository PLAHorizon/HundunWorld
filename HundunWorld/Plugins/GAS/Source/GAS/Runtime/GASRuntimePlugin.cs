using System;
using FlaxEngine;

namespace HundunWorld.GAS.Runtime
{
    /// <summary>GAS 能力插件运行时入口：加载轻量能力系统与 GASP 动作运行时。</summary>
    public sealed class GASRuntimePlugin : GamePlugin
    {
        public static GASRuntimePlugin Instance { get; private set; }

        public GASRuntimePlugin()
        {
            _description = new PluginDescription
            {
                Name = "GAS",
                Category = "Gameplay",
                Author = "HundunWorld",
                Description = "Gameplay Ability System capability plugin hosting the refactored GASP motion and traversal runtime.",
                Version = new Version(1, 0),
            };
        }

        public override void Initialize()
        {
            Instance = this;
            Debug.Log("[GAS] 能力插件已初始化");
            base.Initialize();
        }

        public override void Deinitialize()
        {
            Instance = null;
            base.Deinitialize();
        }
    }
}
