namespace Horizon.Game.Core.Interfaces;

/// <summary>
/// 会话绑定校验器：验证指定连接是否绑定了指定角色 ID。<br/>
/// 由 Gateway 层实现（基于 ConnectionManager 的 characterId↔connectionId 映射），
/// 用于防止身份伪造（恶意客户端在包中填入他人 characterId）。<br/>
/// 开关 <c>GatewayOptions.EnableSessionBindingValidation</c> 默认启用；
/// 关闭时还必须显式接受 <c>AllowLegacySessionBindingDisabled</c> 风险，否则统一拒绝。
/// </summary>
public interface ISessionBindingValidator
{
    /// <summary>
    /// 校验功能是否已启用。默认实现应启用；关闭还必须满足显式的 legacy 风险接受开关。
    /// </summary>
    bool IsEnabled { get; }

    /// <summary>
    /// 是否显式接受“关闭校验即放行”的旧兼容风险。默认 false；不得由缺失配置隐式开启。
    /// </summary>
    bool AllowLegacyDisabled => false;

    /// <summary>
    /// 验证指定连接是否绑定了指定角色 ID。
    /// </summary>
    /// <param name="connectionId">TCP 连接 ID。</param>
    /// <param name="characterId">待验证的角色 ID。</param>
    /// <returns>true 表示该连接确实绑定了该角色；false 表示未绑定或连接不存在。</returns>
    bool IsCharacterBoundToConnection(string connectionId, long characterId);
}
