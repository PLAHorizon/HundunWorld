using Horizon.Core;
using Horizon.Core.Abstract;
using Horizon.Core.Abstract.Enums;
using Horizon.Core.Options;
using Horizon.Orleans.Interface;
using Horizon.Share.Commones;
using Horizon.Share.Dtos.User;
using Horizon.WebApi.Identity.Users;
using IdentityServer4.Validation;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Orleans;
using Orleans.Configuration;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Security.Claims;
using System.Threading.Tasks;

namespace Horizon.WebApi.Identity
{
    public class ResourceOwnerPasswordValidator : OrleansControllerBase, IResourceOwnerPasswordValidator
    {
        private readonly ILogger<ResourceOwnerPasswordValidator> _logger;
        private readonly PassportSecurityOptions _security;
        public ResourceOwnerPasswordValidator(IOptions<AdoNetOptions> options,
                                IOptions<ClusterOptions> clusterOptions,
                                IOptions<PassportSecurityOptions> security,
                                ILogger<ResourceOwnerPasswordValidator> logger,
                                IClusterClient clusterClient)
                                : base(options, clusterOptions, logger, clusterClient)
        {
            _logger = logger;
            _security = security.Value;
        }

        public async Task ValidateAsync(ResourceOwnerPasswordValidationContext context)
        {
            AuthenticationResultDto auth = null;
            Exception authException = null;
            try
            {
                var client = await OrleansConnectClient();
                IPassportGrain passport = client.GetGrain<IPassportGrain>(Guid.NewGuid());
                auth = await passport.AuthenticateAsync(new LoginDto
                {
                    PassportId = context.UserName,
                    Password = Convert.ToBase64String(Encoding.UTF8.GetBytes(context.Password)),
                    // 修复：Raw 是参数集合，必须按参数名读取。
                    // 原实现 Get(0..5) 按顺序取值，第 0 位实际是 grant_type（值为 password），
                    // 导致 long.Parse("password") 抛 FormatException，登录被误报为用户名或密码错误。
                    AppId = ParseLong(context.Request.Raw.Get("appId"), 1),
                    AppType = (AppType)ParseInt(context.Request.Raw.Get("appType"), 0),
                    PassportType = (PassportType)ParseInt(context.Request.Raw.Get("passportType"), 0),
                    VerifyCode = context.Request.Raw.Get("verifyCode") ?? string.Empty,
                    Phone = context.Request.Raw.Get("phone") ?? string.Empty,
                    Email = context.Request.Raw.Get("email") ?? string.Empty,
                });
            }
            catch (Exception ex)
            {
                // 拿到 Grain 结果之外的故障（集群/网络/序列化），单独记为服务端异常，
                // 不再伪装成「用户名或密码错误」。
                authException = ex;
                _logger.LogError(ex, "Passport 认证调用异常: PassportId={PassportId}", context.UserName);
            }

            if (auth != null && auth.IsSuccess && auth.PassportInfo != null)
            {
                context.Result = new GrantValidationResult(
                                         subject: auth.PassportInfo.PassportId,
                                         authenticationMethod: "custom",
                                         claims: GetClaims(auth.PassportInfo));
                return;
            }

            var (error, message) = ResolveFailure(auth, authException);
            _logger.LogWarning("登录失败: PassportId={PassportId}, ErrorCode={ErrorCode}, Error={Error}, Message={Message}, Detail={Detail}",
                context.UserName, auth?.ErrorCode, error, message, auth?.ErrorDetail);
            context.Result = new CustomGrantValidationResult(error, message);
        }

        /// <summary>
        /// 把认证失败原因映射成对外的错误码与提示文案。
        /// 只有 <see cref="AuthenticationErrorCodes.InvalidCredentials"/> 才允许提示「用户名或密码错误」。
        /// </summary>
        private static (string error, string message) ResolveFailure(AuthenticationResultDto auth, Exception exception)
        {
            if (auth != null && !auth.IsSuccess)
            {
                switch (auth.ErrorCode)
                {
                    case AuthenticationErrorCodes.AccountDisabled:
                        return (ErrorCodes.ACCOUNT_DISABLED, auth.ErrorMessage ?? "账号已被禁用，请联系客服");
                    case AuthenticationErrorCodes.TooManyAttempts:
                        return (ErrorCodes.TOO_MANY_ATTEMPTS, auth.ErrorMessage ?? "登录失败次数过多，请稍后再试");
                    case AuthenticationErrorCodes.ServerError:
                        return (ErrorCodes.SERVER_ERROR, auth.ErrorMessage ?? "服务端处理登录失败，请稍后重试");
                    case AuthenticationErrorCodes.InvalidCredentials:
                    default:
                        return (ErrorCodes.INVALID_USER, auth.ErrorMessage ?? "用户名或密码错误");
                }
            }

            if (exception != null)
                return (ErrorCodes.SERVER_ERROR, "服务端认证服务调用失败，请稍后重试（详见服务端日志）");

            return (ErrorCodes.SERVER_ERROR, "服务端未返回有效认证结果，请稍后重试（详见服务端日志）");
        }

        private static long ParseLong(string value, long fallback)
        {
            return long.TryParse(value, out var parsed) ? parsed : fallback;
        }

        private static int ParseInt(string value, int fallback)
        {
            return int.TryParse(value, out var parsed) ? parsed : fallback;
        }

        private IEnumerable<Claim> GetClaims(PassportInfoDto dto)
        {
            return new[]
            {
                new Claim(PassportClaimTypes.PassportId, dto.PassportId),
                new Claim(PassportClaimTypes.UserId, dto.PUId.ToString()),
                new Claim(PassportClaimTypes.Name, dto.Name??"-"),
                new Claim(PassportClaimTypes.Avatar, dto.Avatar??"-"),
                new Claim(PassportClaimTypes.AppId, dto.AppId.ToString()),
                new Claim(PassportClaimTypes.AppType, ((int)dto.AppType).ToString()),
                new Claim(PassportClaimTypes.Phone, dto.Phone??"-"),
                new Claim(PassportClaimTypes.Email, dto.Email??"-"),
                new Claim(PassportClaimTypes.PassportType, ((int)dto.PassportType).ToString()),
                new Claim(PassportClaimTypes.OrganizationId, dto.OrganizationId.ToString())
            };
        }

        public class CustomGrantValidationResult : GrantValidationResult
        {
            public CustomGrantValidationResult(string code, string message)
            {
                Error = code;
                ErrorDescription = message;
                IsError = true;
            }
        }
    }
}
