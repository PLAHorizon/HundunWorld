using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System.IdentityModel.Tokens.Jwt;
using System.IdentityModel.Tokens;
using Microsoft.Extensions.Options;
using Horizon.Core.Options;
using Orleans;
using Orleans.Configuration;
using Microsoft.Extensions.Logging;
using System.Threading;
using IdentityModel.Client;
using Horizon.Share.Dtos;
using Horizon.Share.Dtos.User;
using System.Net.Http;
using IdentityModel.Client;
using Horizon.WebApi.Identity;
using Microsoft.AspNetCore.Authorization;
using Horizon.Share.VMs;
using Horizon.Core.Abstract;
using Horizon.Core.Abstract.Enums;
using Horizon.Core;
using Horizon.WebApi.Configs;
using Horizon.Orleans.Interface;
using Horizon.Orleans.Interface.World;
using Horizon.Game.Message.Network;
using Horizon.Core.Security;

namespace Horizon.WebApi.Controllers
{
    /// <summary>
    /// 通行证
    /// </summary>
    [ApiGroup(ApiGroupName.Basic)]
    [ApiController]
    [Route("[controller]")]
    public class AccountController : OrleansControllerBase
    {
        private readonly ILogger<AccountController> _logger;
        private readonly IPassportCurrentUser _passportCurrent;
        private readonly UserAuthTokenProvider _authTokenProvider;
        private readonly Horizon.WebApi.Security.PassportImTokenStore _imTokenStore;

        public AccountController(IOptions<AdoNetOptions> options,
                                IOptions<ClusterOptions> clusterOptions,
                                ILogger<AccountController> logger,
                                IPassportCurrentUser passportCurrent,
                                IClusterClient clusterClient,
                                UserAuthTokenProvider authTokenProvider,
                                Horizon.WebApi.Security.PassportImTokenStore imTokenStore)
                                : base(options, clusterOptions, logger, clusterClient)
        {
            _logger = logger;
            _passportCurrent = passportCurrent;
            _authTokenProvider = authTokenProvider;
            _imTokenStore = imTokenStore;
        }

        /// <summary>
        /// 登录
        /// </summary>
        /// <param name="discoverCache"></param>
        /// <param name="httpClientFactory"></param>
        /// <param name="dto"></param>
        /// <returns></returns>
        [AllowAnonymous]
        [HttpPost("signin")]
        public async Task<ResultVM<LoginResultDto>> LoginAsync([FromServices] IDiscoveryCache discoverCache, [FromServices] IHttpClientFactory httpClientFactory, [FromBody] LoginDto dto)
        {
            ResultVM<LoginResultDto> result = new ResultVM<LoginResultDto>();

            if (string.IsNullOrWhiteSpace(dto.PassportId))
            {
                result.IsSuccess = false;
                result.ErrorMessage = "通行证号不能为空";
                return result;
            }

            var httpClient = httpClientFactory.CreateClient(StartupExtenstion.InternalHttpClientName);

            var disco = await discoverCache.GetAsync();
            var discoError = ResolveDiscoveryError(disco);
            if (discoError != null)
            {
                result.IsSuccess = false;
                result.ErrorMessage = discoError;
                return result;
            }

            var tokenResponse = await httpClient.RequestPasswordTokenAsync(new PasswordTokenRequest
            {
                Address = disco.TokenEndpoint,
                ClientId = Config.ClientId,
                ClientSecret = Config.ClientSecret,
                UserName = dto.PassportId,
                Password = dto.Password,
                // IdentityModel 4.x 起 ProtocolRequest.Parameters 的类型由 IDictionary<string,string>
                // 改为 IdentityModel.Client.Parameters，普通字典需显式包装后才能赋值。
                Parameters = new Parameters(new Dictionary<string, string>
                {
                    ["appId"] = $"{dto.AppId}",
                    ["appType"] = $"{(int)dto.AppType}",
                    ["passportType"] = $"{(int)dto.PassportType}",
                    ["verifyCode"] = $"{dto.VerifyCode}",
                    ["phone"] = $"{dto.Phone}",
                    ["email"] = $"{dto.Email}",
                }),
                Scope = $"{Config.OfflineAccess} {Config.Scope}"
            });

            // 有错误：IdentityModel 可能仅返回 Error，或者 ErrorDescription 为空；
            // 需要兼容这类情况，避免客户端收到空错误消息后兜底成“服务端未返回有效登录信息”。
            if (tokenResponse.IsError)
            {
                result.ErrorMessage = tokenResponse.ErrorDescription
                    ?? tokenResponse.Error
                    ?? tokenResponse.Exception?.Message
                    ?? "认证失败，用户名或密码错误";
                result.IsSuccess = false;
            }
            else
            {
                // 通行证级共享 IM 令牌：多端（PC/移动）复用同一令牌；machineId 仅登记会话
                var machineId = dto.MachineId ?? string.Empty;
                var imAuthToken = await TryGetSharedImAuthTokenAsync(dto.PassportId, machineId);

                // 获取用户ID（用于后续角色列表等操作）
                ulong userId = 0;
                // 账号能力位（中性标记）：只决定客户端是否显示管理侧入口，不参与鉴权。
                int accountFlags = 0;
                try
                {
                    var orleansClient = await OrleansConnectClient();
                    var passportGrain = orleansClient.GetGrain<IPassportGrain>(Guid.NewGuid());
                    var auth = await passportGrain.AuthenticateAsync(new LoginDto
                    {
                        PassportId = dto.PassportId,
                        Password = Convert.ToBase64String(Encoding.UTF8.GetBytes(dto.Password ?? string.Empty)),
                        AppId = dto.AppId,
                        AppType = dto.AppType,
                        PassportType = dto.PassportType,
                        VerifyCode = dto.VerifyCode ?? string.Empty,
                        Phone = dto.Phone ?? string.Empty,
                        Email = dto.Email ?? string.Empty,
                    });

                    if (auth != null && auth.IsSuccess)
                    {
                        // AppType 非游戏端时服务端本来就没有 UserId（返回 0），属正常情况
                        userId = (ulong)(auth.PassportInfo?.UserId ?? 0);

                        // 读取通行证能力（走 GM Grain 的只读缓存，不新增鉴权路径）；
                        // 查询失败按无特权处理，登录本身不因此失败。
                        try
                        {
                            var gmGrain = orleansClient.GetGrain<IGmCommandGrain>(0L);
                            var gmStatus = await gmGrain.GetPassportGmStatusAsync(dto.PassportId);
                            if (gmStatus != null && gmStatus.IsGm && !gmStatus.IsRevoked)
                                accountFlags |= LoginResponse.FlagElevated;
                        }
                        catch (Exception gmEx)
                        {
                            _logger.LogWarning(gmEx, "读取账号能力位失败（按无特权处理）: PassportId={PassportId}", dto.PassportId);
                        }
                    }
                    else
                    {
                        // 令牌已签发但取不到用户信息：这是服务端故障（账号记录缺失/数据库异常），
                        // 不能假装成功返回 userId=0，否则客户端会拿着 0 继续跑并报更难懂的错。
                        _logger.LogError("登录已签发令牌但获取用户信息失败: PassportId={PassportId}, ErrorCode={ErrorCode}, Detail={Detail}",
                            dto.PassportId, auth?.ErrorCode, auth?.ErrorDetail);
                        result.IsSuccess = false;
                        result.ErrorMessage = auth?.ErrorMessage ?? "服务端获取用户信息失败，请稍后重试";
                        return result;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "登录时获取用户信息异常: PassportId={PassportId}", dto.PassportId);
                    result.IsSuccess = false;
                    result.ErrorMessage = "服务端获取用户信息失败，请稍后重试（详见服务端日志）";
                    return result;
                }

                result.Data = new LoginResultDto
                {
                    AccessToken = tokenResponse.AccessToken,
                    RefreshToken = tokenResponse.RefreshToken,
                    ExpiresIn = tokenResponse.ExpiresIn,
                    ExpiresTime = DateTime.Now.AddSeconds(tokenResponse.ExpiresIn),
                    ImAuthToken = imAuthToken,
                    UserId = userId,
                    PassportId = dto.PassportId,
                    AccountFlags = accountFlags,
                };
                result.IsSuccess = true;
            }
            return result;
        }


        /// <summary>
        /// 通过refresh-token获取新的令牌
        /// </summary>
        /// <param name="discoverCache"></param>
        /// <param name="httpClientFactory"></param>
        /// <param name="refreshToken"></param>
        /// <param name="expiredImAuthToken">客户端已过期的ImAuthToken（可选），用于提取machineId以签发新令牌</param>
        /// <returns></returns>
        [HttpPost("GetRefreshTokenAsync")]
        public async Task<ResultVM<LoginResultDto>> GetRefreshTokenAsync([FromServices] IDiscoveryCache discoverCache, [FromServices] IHttpClientFactory httpClientFactory, [FromBody] string refreshToken, [FromQuery] string expiredImAuthToken = null)
        {
            ResultVM<LoginResultDto> result = new ResultVM<LoginResultDto>();

            var httpClient = httpClientFactory.CreateClient(StartupExtenstion.InternalHttpClientName);

            var disco = await discoverCache.GetAsync();
            var discoError = ResolveDiscoveryError(disco);
            if (discoError != null)
            {
                result.IsSuccess = false;
                result.ErrorMessage = discoError;
                return result;
            }
            var tokenResponse = await httpClient.RequestRefreshTokenAsync(new RefreshTokenRequest
            {
                Address = disco.TokenEndpoint,
                ClientId = Config.ClientId,
                ClientSecret = Config.ClientSecret,
                RefreshToken = refreshToken
            });

            //有错误
            if (tokenResponse.IsError)
            {
                // 认证失败一律返回 IsSuccess=false；协议错误（如密码错误）不能标记为成功，
                // 否则客户端会因 Data 为空而落到「服务端未返回有效登录信息」的兜底文案。
                result.IsSuccess = false;
                result.ErrorMessage = ResolveTokenErrorMessage(tokenResponse, "认证失败");
            }
            else
            {
                result.Data = new LoginResultDto
                {
                    AccessToken = tokenResponse.AccessToken,
                    RefreshToken = tokenResponse.RefreshToken,
                    ExpiresIn = tokenResponse.ExpiresIn,
                    ExpiresTime = DateTime.Now.AddSeconds(tokenResponse.ExpiresIn)
                };

                // 如果客户端提供了过期的ImAuthToken，解密提取身份后复用/签发通行证级共享令牌
                if (_authTokenProvider != null && !string.IsNullOrWhiteSpace(expiredImAuthToken))
                {
                    try
                    {
                        var validation = _authTokenProvider.ValidateTokenWithoutExpiryCheck(expiredImAuthToken);
                        if (validation.IsValid && validation.TokenData != null)
                        {
                            result.Data.ImAuthToken = await TryGetSharedImAuthTokenAsync(
                                validation.TokenData.PassportId,
                                validation.TokenData.MachineId ?? string.Empty);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "刷新令牌时重新生成ImAuthToken失败，客户端需要重新登录");
                    }
                }
            }
            return result;
        }
        /// <summary>
        /// 注册
        /// </summary>
        /// <param name="discoverCache"></param>
        /// <param name="httpClientFactory"></param>
        /// <param name="registerDto"></param>
        /// <returns></returns>
        [HttpPost("register")]
        public async Task<ResultVM<LoginResultDto>> RegisterAsync([FromServices] IDiscoveryCache discoverCache, [FromServices] IHttpClientFactory httpClientFactory, [FromBody] RegisterDto registerDto)
        {
            if (registerDto == null) throw new ArgumentNullException(nameof(registerDto));
            if (string.IsNullOrWhiteSpace(registerDto.Email) &&
                string.IsNullOrWhiteSpace(registerDto.Phone))
                throw new ArgumentNullException($"{nameof(registerDto.Phone)}或{nameof(registerDto.Email)}");
            ResultVM<LoginResultDto> result = new ResultVM<LoginResultDto>();
            PassportInfoDto passportInfoDto = null;
            var client = await OrleansConnectClient();
            {
                IPassportGrain passport = client.GetGrain<IPassportGrain>(Guid.NewGuid());
                passportInfoDto = await passport.RegisterAsync(registerDto);

            }

            if (passportInfoDto == null)
            {
                result.ErrorMessage = "注册失败，请稍后重试";
                return result;
            }

            var httpClient = httpClientFactory.CreateClient(StartupExtenstion.InternalHttpClientName);

            var disco = await discoverCache.GetAsync();
            var discoError = ResolveDiscoveryError(disco);
            if (discoError != null)
            {
                result.IsSuccess = false;
                result.ErrorMessage = discoError;
                return result;
            }

            var tokenResponse = await httpClient.RequestPasswordTokenAsync(new PasswordTokenRequest
            {
                Address = disco.TokenEndpoint,
                ClientId = Config.ClientId,
                ClientSecret = Config.ClientSecret,
                UserName = passportInfoDto.PassportId,
                Password = registerDto.Password,
                // 同 Login：Parameters 需为 IdentityModel.Client.Parameters 类型
                Parameters = new Parameters(new Dictionary<string, string>
                {
                    ["appId"] = $"{registerDto.AppId}",
                    ["appType"] = $"{(int)registerDto.AppType}",
                    ["passportType"] = $"{(int)registerDto.PassportType}",
                    ["verifyCode"] = "-",
                    ["phone"] = $"{registerDto.Phone}",
                    ["email"] = $"{registerDto.Email}",
                }),
                Scope = $"{Config.OfflineAccess} {Config.Scope}"
            });

            //有错误
            if (tokenResponse.IsError)
            {
                // 认证失败一律返回 IsSuccess=false；协议错误（如密码错误）不能标记为成功，
                // 否则客户端会因 Data 为空而落到「服务端未返回有效登录信息」的兜底文案。
                result.IsSuccess = false;
                result.ErrorMessage = ResolveTokenErrorMessage(tokenResponse, "认证失败");
            }
            else
            {
                // 使用客户端上传的机器ID生成鉴权令牌（与Login对齐）
                var regMachineId = registerDto.MachineId ?? string.Empty;
                var regImAuthToken = await TryGetSharedImAuthTokenAsync(passportInfoDto.PassportId, regMachineId);

                result.Data = new LoginResultDto
                {
                    AccessToken = tokenResponse.AccessToken,
                    RefreshToken = tokenResponse.RefreshToken,
                    ExpiresIn = tokenResponse.ExpiresIn,
                    ExpiresTime = DateTime.Now.AddSeconds(tokenResponse.ExpiresIn),
                    ImAuthToken = regImAuthToken,
                    UserId = (ulong)passportInfoDto.UserId,
                    PassportId = passportInfoDto.PassportId
                };
                result.IsSuccess = true;
            }
            return result;
        }

        /// <summary>
        /// 退出登录
        /// </summary>
        /// <param name="machineId">客户端机器ID（可选；传入则注销该端的共享IM令牌会话，该通行证全端退出后令牌失效）</param>
        /// <returns></returns>
        [Authorize]
        [HttpPost("signout")]
        public async Task<ResultVM<bool>> SignOutAsync([FromQuery] string machineId = null)
        {
            bool resutl = false;
            LoginDto dto = new LoginDto
            {
                AppId = _passportCurrent.AppId,
                AppType = _passportCurrent.AppType,
                PassportType = _passportCurrent.PassportType,
                PassportId = _passportCurrent.PassportId,
            };
            var client = await OrleansConnectClient();
            {
                IPassportGrain passport = client.GetGrain<IPassportGrain>(Guid.NewGuid());
                resutl = await passport.SignOutAsync(dto);

            }

            // 注销该端的共享IM令牌会话；通行证全端退出后共享令牌失效
            if (_imTokenStore != null && !string.IsNullOrWhiteSpace(_passportCurrent.PassportId))
            {
                await _imTokenStore.ReleaseAsync(_passportCurrent.PassportId, machineId ?? string.Empty);
            }

            return new ResultVM<bool> { Data = resutl, ErrorMessage = null };
        }

        /// <summary>
        /// 修改密码
        /// </summary>
        ///<param name="cdto"></param>
        /// <returns></returns>
        [Authorize]
        [HttpPost("changepassword")]
        public async Task<ResultVM<bool>> ChangePasswordAsync([FromBody] ChangePasswordDto cdto)
        {
            bool resutl = false;
            ChangePasswordDto dto = new ChangePasswordDto
            {
                AppId = _passportCurrent.AppId,
                AppType = _passportCurrent.AppType,
                PassportType = _passportCurrent.PassportType,
                PassportId = _passportCurrent.PassportId,
                OldPassword = PassportHelper.SetPasportPassword(_passportCurrent.PassportId, cdto.OldPassword),
                NewPassword = PassportHelper.SetPasportPassword(_passportCurrent.PassportId, cdto.NewPassword),
            };
            var client = await OrleansConnectClient();
            {
                IPassportGrain passport = client.GetGrain<IPassportGrain>(Guid.NewGuid());
                resutl = await passport.ChangePasswordAsync(dto);

            }
            return new ResultVM<bool> { Data = resutl, ErrorMessage = null };
        }

        /// <summary>
        /// 生成通行证
        /// </summary>
        /// <param name="count"></param>
        /// <returns></returns>
        [Authorize]
        [HttpPost("creating")]
        public async Task<ResultVM<bool>> CreatingAsync([FromBody] int count = 1000)
        {
            if (_passportCurrent.PassportType == PassportType.System)
            {
                var client = await OrleansConnectClient();
                {
                    IPassportGrain passport = client.GetGrain<IPassportGrain>(Guid.NewGuid());
                    await passport.CreatePassportIdAsync(count);

                }
                return new ResultVM<bool> { Data = true, ErrorMessage = string.Empty };
            }
            return new ResultVM<bool> { Data = false, ErrorMessage = "无权执行此操作！" };
        }
        /// <summary>
        /// 取消生成
        /// </summary>
        /// <returns></returns>
        [Authorize]
        [HttpPost("cancelcreating")]
        public async Task<ResultVM<bool>> CancelCreatingAsync()
        {
            if (_passportCurrent.PassportType == PassportType.System)
            {
                var client = await OrleansConnectClient();
                {
                    IPassportGrain passport = client.GetGrain<IPassportGrain>(Guid.NewGuid());
                    await passport.CancelCreatePassportIdAsync();

                }
                return new ResultVM<bool> { Data = true, ErrorMessage = string.Empty };
            }
            return new ResultVM<bool> { Data = false, ErrorMessage = "无权执行此操作！" };
        }

        /// <summary>
        /// 注销通行证
        /// </summary>
        /// <returns></returns>
        [Authorize]
        [HttpPost("cancel")]
        public async Task<ResultVM<bool>> CancelPassportAsync()
        {
            bool result = false;
            var client = await OrleansConnectClient();
            {
                IPassportGrain passport = client.GetGrain<IPassportGrain>(Guid.NewGuid());
                result = await passport.CancelPassportAsync(_passportCurrent.PassportId);

            }
            return new ResultVM<bool> { Data = result, ErrorMessage = result ? "注销完成" : "注销失败！" };

        }
        [Authorize]
        [HttpPost("user")]
        public async Task<RemoteUserEnvelope> GetUserIdAsync()
        {

            Guid.TryParse(_passportCurrent.UserId, out Guid id);
            return await Task.FromResult( new RemoteUserEnvelope
            {
                PassportId = _passportCurrent.PassportId,
                UserId = id,
                Name = _passportCurrent.Name,
                NickName = _passportCurrent.Name,
                Avatar = _passportCurrent.Avatar,
                Email = _passportCurrent.Email
            });
        }
        public sealed class RemoteUserEnvelope
        {
            public string PassportId { get; set; }
            public Guid UserId { get; set; }
            public string Name { get; set; }
            public string NickName { get; set; }
            public string Avatar { get; set; }
            public string Email { get; set; }
        }
        /// <summary>
        /// 获取通行证级共享 IM 授权令牌（多端复用同一令牌；machineId 仅登记会话，不绑定令牌）。
        /// </summary>
        private async Task<string> TryGetSharedImAuthTokenAsync(string passportId, string machineId)
        {
            if (_imTokenStore == null || string.IsNullOrWhiteSpace(passportId))
            {
                return string.Empty;
            }

            try
            {
                return await _imTokenStore.GetOrCreateAsync(passportId, machineId ?? string.Empty);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "获取共享IM鉴权令牌失败: PassportId={PassportId}", passportId);
                return string.Empty;
            }
        }
        private static string ResolveDiscoveryError(DiscoveryDocumentResponse discovery)
        {
            if (discovery == null)
            {
                return "IdentityServer 发现文档为空";
            }

            if (discovery.IsError)
            {
                var detail = discovery.Error;
                if (string.IsNullOrWhiteSpace(detail) && discovery.Exception != null)
                {
                    detail = discovery.Exception.Message;
                }

                return $"IdentityServer 发现失败：{(string.IsNullOrWhiteSpace(detail) ? "未知错误" : detail)}";
            }

            if (string.IsNullOrWhiteSpace(discovery.TokenEndpoint))
            {
                return "IdentityServer 发现文档缺少 token_endpoint";
            }

            return null;
        }

        private static string ResolveTokenErrorMessage(TokenResponse response, string fallback)
        {
            if (response == null)
            {
                return fallback;
            }

            if (!string.IsNullOrWhiteSpace(response.ErrorDescription))
            {
                return response.ErrorDescription;
            }

            if (response.Error == "invalid_grant")
            {
                return "用户名或密码错误";
            }

            if (!string.IsNullOrWhiteSpace(response.Error))
            {
                return response.Error;
            }

            if (response.Exception != null)
            {
                return "认证服务暂不可用，请检查 IdentityServer 与 Orleans 是否已启动";
            }

            return fallback;
        }
    }
}
