namespace Horizon.Share.Commones
{
    /// <summary>
    /// 登录认证失败原因码。
    /// <para>
    /// 约定：<b>只有 <see cref="InvalidCredentials"/> 才是「用户名或密码错误」</b>，
    /// 其余都是服务端/账号状态问题，必须向用户显示不同文案。
    /// 历史上 PassportGrain.AuthenticationAsync 用 null 表示一切失败，导致数据库缺列、
    /// 限流、账号禁用等全部被 WebApi 报成「用户名或密码错误」，误导排查方向。
    /// </para>
    /// </summary>
    public static class AuthenticationErrorCodes
    {
        /// <summary>用户名或密码错误（或通行证不存在）。</summary>
        public const string InvalidCredentials = "invalid_credentials";

        /// <summary>账号存在但已被禁用/注销。</summary>
        public const string AccountDisabled = "account_disabled";

        /// <summary>短时间失败次数过多，被限流。</summary>
        public const string TooManyAttempts = "too_many_attempts";

        /// <summary>服务端内部错误（数据库异常、账号记录缺失等），与密码无关。</summary>
        public const string ServerError = "server_error";
    }
}
