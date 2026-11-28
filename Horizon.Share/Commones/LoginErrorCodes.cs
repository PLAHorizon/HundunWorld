using System;
using System.Collections.Generic;
using System.Text;

namespace Horizon.Share.Commones
{
    /// <summary>
    /// 错误码
    /// </summary>
    public class ErrorCodes
    {
        /// <summary>
        /// 无效用户
        /// </summary>
        public const string INVALID_USER = "401";
        /// <summary>
        /// 受限用户
        /// </summary>
        public const string LIMITED_USER = "301";
        /// <summary>
        /// 时限受限用户
        /// </summary>
        public const string TIMELIMITED_USER = "302";
        /// <summary>
        /// 账号被禁用/注销（凭据可能正确，但账号不可用）
        /// </summary>
        public const string ACCOUNT_DISABLED = "403";
        /// <summary>
        /// 登录失败次数过多，被限流
        /// </summary>
        public const string TOO_MANY_ATTEMPTS = "429";
        /// <summary>
        /// 服务端内部错误（与密码无关）
        /// </summary>
        public const string SERVER_ERROR = "500";
    }
}
