using FlaxEngine;

namespace HundunWorld.Game.UI.Authentication
{
    /// <summary>
    /// 登录页动态背景的 3D 场景入口（现已停用场景内 3D 摆件）。
    /// <para>
    /// 早期原型在 Login.scene 相机前用程序化网格摆了天幕、山脊与云海，但受场景
    /// 自动曝光/电影色调映射影响，浅色水墨配色被压成中灰、层次发闷，且与登录页
    /// 的青绿画卷风格差距明显。动态水墨背景已重构到纯 2D 表现层
    /// <see cref="LoginBackdropLayer"/>（分层画卷 + 流动云海 + 灵光笔触 + 飞鸟花叶），
    /// 色彩所见即所得、不受相机后处理影响。
    /// </para>
    /// <para>
    /// 保留此脚本是为了兼容 <c>AuthenticationController.OnStart</c> 的既有挂载逻辑
    /// （不改动登录/认证相关代码），运行期不创建任何 3D 物体。
    /// </para>
    /// </summary>
    public class LoginBackground3D : Script
    {
    }
}
