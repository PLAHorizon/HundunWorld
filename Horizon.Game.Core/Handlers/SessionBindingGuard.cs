using Horizon.Game.Core.Interfaces;

namespace Horizon.Game.Core.Handlers;

/// <summary>区域/天气上行统一的角色—连接绑定判据。</summary>
internal static class SessionBindingGuard
{
    /// <summary>
    /// 显式关闭灰度开关时保留旧兼容行为；校验器缺失属于注册缺陷，fail-closed。
    /// 一旦启用，空连接号、异常或绑定不符一律拒绝，绝不在“判不了”时放行。
    /// </summary>
    public static bool IsBound(ISessionBindingValidator? validator, string? connectionId, long characterId)
    {
        if (characterId <= 0 || validator is null) return false;
        if (!validator.IsEnabled)
        {
            // 只有显式 legacy 风险接受才允许关闭；配置缺省、校验器异常或空连接均不得放行。
            return validator.AllowLegacyDisabled;
        }
        if (string.IsNullOrWhiteSpace(connectionId)) return false;

        try
        {
            return validator.IsCharacterBoundToConnection(connectionId, characterId);
        }
        catch
        {
            return false;
        }
    }
}
