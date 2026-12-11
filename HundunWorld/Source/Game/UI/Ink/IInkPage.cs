using System;

namespace HundunWorld.Game.UI.Ink
{
    /// <summary>
    /// 水墨页面接口。
    /// 所有 Ink 页面应实现此接口，供 <see cref="InkPageShell"/> 在页面挂载后
    /// 与父容器尺寸变化时统一调用 <see cref="RefreshLayout"/> 刷新布局。
    /// </summary>
    public interface IInkPage
    {
        /// <summary>
        /// 基于当前控件实际尺寸刷新子控件布局。
        /// 应在页面挂载到父容器后调用，以及父容器尺寸变化时调用。
        /// 实现应使用 <c>this.Width</c>/<c>this.Height</c> 而非 <c>Screen.Size</c> 计算布局。
        /// </summary>
        void RefreshLayout();
    }

    /// <summary>
    /// 自行注入了 <see cref="Components.InkLivingBackdrop"/> 的页面标记。
    /// 外壳检测到该标记后不再叠加共享活水墨层，避免两层远山/月轮重复绘制。
    /// </summary>
    public interface IInkOwnLivingBackdrop
    {
    }

    /// <summary>
    /// 需要周期刷新的 Ink 页面。由 <c>MainUIManager</c> 对当前活动页每帧调用，
    /// 页面自行按累计时间节流，避免在静态页上做逐帧布局。
    /// </summary>
    public interface IInkPageTick
    {
        /// <summary>当前页面处于活动状态时每帧调用。</summary>
        void Tick(float deltaTime);
    }

    /// <summary>
    /// 页面内子弹层的 Esc 归属：页面自己先看一眼，吃掉就返回 true。
    /// <para>
    /// Esc 语义已收口到中央（<c>MainUIManager</c>）：任意页面按 Esc 一律"退回游戏"。
    /// 但页面内部还有更小的弹层（交易行挂单面板、同游礼物面板…），此时 Esc 应先关这一层，
    /// 而不是把整个页面连同弹层一起退回世界。页面实现本接口即可插在中央链路里，
    /// 位于"关 Modal 弹层"之后、"退回游戏"之前。
    /// </para>
    /// <para>
    /// 除实现本接口外，页面**不得**再自行轮询 <c>KeyboardKeys.Escape</c>——
    /// 那会和中央链路同帧各处理一次，表现为"按一下退两层"。
    /// </para>
    /// </summary>
    public interface IInkEscapeInterceptor
    {
        /// <summary>尝试消费本次 Esc。返回 true 表示页面内弹层已关闭，中央不再退回游戏。</summary>
        bool TryConsumeEscape();
    }

    /// <summary>
    /// 会发起页面跳转的 Ink 页面。页面声明 <see cref="NavigationRequested"/> 后必须实现本接口，
    /// <c>MainUIManager</c> 才能以**编译期**订阅把它接到路由器上。
    /// <para>
    /// 取代此前用反射按名字找 <c>"NavigationRequested"</c> 事件的写法：那种做法在事件改名、
    /// 页面漏订时会**静默**失效（按钮点了没反应，日志里什么都没有），编译器管不住。
    /// </para>
    /// </summary>
    public interface IInkNavigationSource
    {
        /// <summary>页面请求跳转（参数为目标 dom-id，取值见 <c>InkPageDomIds</c>）。</summary>
        event Action<string> NavigationRequested;
    }
}
