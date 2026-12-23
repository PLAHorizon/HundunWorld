using System;
using FlaxEngine;
using FlaxEngine.GUI;

namespace Weather.Runtime;

/// <summary>
/// 全屏雪粒覆盖层：挂在独立的低优先级 <see cref="UICanvas"/> 下（低于水墨主 UI 的 1300），
/// 位于 3D 场景之上、HUD 与界面之下；不接收鼠标事件，只负责把 <see cref="SnowParticleField"/>
/// 的三维投影结果用 Render2D 一次批量画出。UI 走伽马后处理之后，纯白雪晶不会被色调映射压成灰色。
/// </summary>
public sealed class SnowOverlay : ContainerControl
{
    public SnowParticleField Field;

    public SnowOverlay()
    {
        AnchorPreset = AnchorPresets.StretchAll;
        Offsets = Margin.Zero;
        BackgroundColor = Color.Transparent;
        ClipChildren = false;
        AutoFocus = false;
        Enabled = false;
    }

    public override bool ContainsPoint(ref Float2 location, bool precise = false) => false;

    public override void Draw()
    {
        base.Draw();
        try
        {
            var field = Field;
            if (field == null || !field.HasContent) return;
            var camera = Camera.MainCamera;
            if (camera == null) return;
            Float2 size = Size;
            if (size.X < 2f || size.Y < 2f) return;
            var atlas = field.EnsureAtlas();
            if (atlas == null) return;
            field.DrawSnow(atlas, size, camera);
        }
        catch (Exception ex)
        {
            FlaxEngine.Debug.LogWarning($"[WorldWeather] 雪粒绘制异常：{ex.Message}");
        }
    }

    public override void OnDestroy()
    {
        Field = null;
        base.OnDestroy();
    }
}
