using Horizon.Share.Commones;
using Orleans;

namespace Horizon.Share.Dtos.User
{
    /// <summary>
    /// 登录认证结果。相比直接返回 <see cref="PassportInfoDto"/> 或 null，
    /// 该结构能区分「密码错误」与「服务端异常」，避免把所有失败都报成用户名或密码错误。
    /// </summary>
    [GenerateSerializer]
    public class AuthenticationResultDto
    {
        /// <summary>是否认证成功。</summary>
        [Id(0)]
        public bool IsSuccess { get; set; }

        /// <summary>
        /// 失败原因码，取值见 <see cref="AuthenticationErrorCodes"/>。成功时为空。
        /// </summary>
        [Id(1)]
        public string ErrorCode { get; set; }

        /// <summary>可直接展示给用户的失败说明。成功时为空。</summary>
        [Id(2)]
        public string ErrorMessage { get; set; }

        /// <summary>
        /// 供服务端日志使用的诊断信息（如异常消息）。<b>不要透传给客户端</b>，可能含内部细节。
        /// </summary>
        [Id(3)]
        public string ErrorDetail { get; set; }

        /// <summary>认证成功时的通行证信息，失败时为 null。</summary>
        [Id(4)]
        public PassportInfoDto PassportInfo { get; set; }

        public static AuthenticationResultDto Success(PassportInfoDto passportInfo)
        {
            return new AuthenticationResultDto { IsSuccess = true, PassportInfo = passportInfo };
        }

        public static AuthenticationResultDto Fail(string errorCode, string errorMessage, string errorDetail = null)
        {
            return new AuthenticationResultDto
            {
                IsSuccess = false,
                ErrorCode = errorCode,
                ErrorMessage = errorMessage,
                ErrorDetail = errorDetail
            };
        }
    }
}
