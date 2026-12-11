using Horizon.Core;
using Horizon.Core.Abstract;
using Horizon.Core.Abstract.Enums;
using Horizon.Entities;
using Horizon.Game.Message;
using Horizon.Game.Message.Network;
using Horizon.Model;
using Horizon.Model.Basic;
using Horizon.Model.GameModel;
using Horizon.Orleans.Interface;
using Horizon.Orleans.Interface.World;
using Horizon.Share.Commones;
using Horizon.Share.Dtos.User;
using MemoryPack;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Orleans;
using Orleans.Runtime;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Polly;
using Polly.Timeout;

namespace Horizon.Orleans.Grains
{
    /// <summary>
    /// 会话信息的内部数据结构
    /// </summary>
    public class SessionInfo
    {
        public string? SessionId { get; set; }
        public Guid UserId { get; set; }
        public string? PassportId { get; set; }
        public long AppId { get; set; }
        public AppType AppType { get; set; }
        public DateTime CreateTime { get; set; }
        public DateTime LastActiveTime { get; set; }
        public bool IsActive { get; set; }
        public string? ClientIP { get; set; }
        public string? PlatformId { get; set; }
        public string? DeviceId { get; set; }
    }
    public class PassportGrain : Grain, IPassportGrain
    {
        private readonly string _passportCreating = nameof(_passportCreating);
        private readonly IDataContext<BasicEntityContext, Passport, string> _dataContext;
        private readonly IDataContext<BasicEntityContext, PassportIds, string> _contextPassportIds;
        private readonly IDataContext<BasicEntityContext, User, Guid> _userdataContext;
        private readonly IDataContext<BasicEntityContext, PassportFlag, int> _creating;
        private readonly IDataContext<GameEntityContext, UserEntity, long> _gameUserContext;
        private readonly ILogger<PassportGrain> _logger;
        private readonly SessionManager _sessionManager;

        // 登录尝试限制相关
        private readonly Dictionary<string, DateTime> _loginAttempts = new();
        private const int MaxLoginAttempts = 5;
        private const int LoginAttemptsWindowMinutes = 15;



        public PassportGrain(IClusterClient client,
            IDataContext<BasicEntityContext, Passport, string> dataContext,
            IDataContext<BasicEntityContext, PassportIds, string> contextPassportIds,
            IDataContext<BasicEntityContext, User, Guid> userdataContext,
            IDataContext<BasicEntityContext, PassportFlag, int> creating,
            IDataContext<GameEntityContext, UserEntity, long> gameUserContext,
            ILogger<PassportGrain> logger
            )
        {
            _dataContext = dataContext;
            _contextPassportIds = contextPassportIds;
            _userdataContext = userdataContext;
            _creating = creating;
            _gameUserContext = gameUserContext;
            _logger = logger;
            _sessionManager = new SessionManager(logger);
        }

        /// <summary>
        /// 兼容旧调用方：失败一律返回 null。需要区分失败原因请用 <see cref="AuthenticateAsync"/>。
        /// </summary>
        public async Task<PassportInfoDto> AuthenticationAsync(LoginDto loginDto)
        {
            var result = await AuthenticateAsync(loginDto);
            return result != null && result.IsSuccess ? result.PassportInfo : null;
        }

        /// <summary>
        /// 用户登录认证。失败时通过 <see cref="AuthenticationErrorCodes"/> 区分原因，
        /// 只有 InvalidCredentials 才是真正的「用户名或密码错误」。
        /// </summary>
        public async Task<AuthenticationResultDto> AuthenticateAsync(LoginDto loginDto)
        {
            if (loginDto == null || string.IsNullOrWhiteSpace(loginDto.PassportId))
                return AuthenticationResultDto.Fail(AuthenticationErrorCodes.InvalidCredentials, "用户名或密码错误");

            try
            {
                _logger.LogInformation("开始用户认证，PassportId: {PassportId}, AppType: {AppType}",
                    loginDto.PassportId, loginDto.AppType);

                // 1. 登录频率检查
                if (!await CheckLoginAttempts(loginDto.PassportId))
                {
                    _logger.LogWarning("用户 {PassportId} 登录尝试过于频繁", loginDto.PassportId);
                    return AuthenticationResultDto.Fail(AuthenticationErrorCodes.TooManyAttempts,
                        $"登录失败次数过多，请 {LoginAttemptsWindowMinutes} 分钟后再试");
                }

                // 2. 验证用户凭据
                var passport = await _dataContext.QueryFirstOrDefaultAsync(m => m.Id == loginDto.PassportId);

                if (passport == null)
                {
                    _logger.LogWarning("通行证不存在: {PassportId}", loginDto.PassportId);
                    await RecordFailedLoginAttempt(loginDto.PassportId);
                    return AuthenticationResultDto.Fail(AuthenticationErrorCodes.InvalidCredentials, "用户名或密码错误");
                }

                if (!passport.IsValid)
                {
                    _logger.LogWarning("通行证已被禁用: {PassportId}", loginDto.PassportId);
                    await RecordFailedLoginAttempt(loginDto.PassportId);
                    return AuthenticationResultDto.Fail(AuthenticationErrorCodes.AccountDisabled,
                        "账号已被禁用，请联系客服");
                }

                // 3. 验证密码
                // 解码客户端Base64编码的密码
                string decodedPassword;
                try
                {
                    // 验证是否为有效的 Base64 字符串
                    byte[] passwordBytes = Convert.FromBase64String(loginDto.Password);
                    decodedPassword = Encoding.UTF8.GetString(passwordBytes);
                    _logger.LogDebug("密码Base64解码成功: {PassportId}", loginDto.PassportId);
                }
                catch (Exception ex)
                {
                    // 如果解码失败，认为是明文密码（向后兼容）
                    _logger.LogDebug("密码未使用Base64编码，按明文处理: {PassportId}, Error: {Error}",
                        loginDto.PassportId, ex.Message);
                    decodedPassword = loginDto.Password;
                }

                bool isPasswordValid = false;
                bool needsPasswordUpgrade = false;

                // 首先尝试新的安全验证（如果有盐值）
                if (!string.IsNullOrEmpty(passport.PasswordSalt))
                {
                    isPasswordValid = SecurePasswordHasher.VerifyPassword(
                        decodedPassword,
                        passport.Password,
                        passport.PasswordSalt);
                }
                else
                {
                    // 向后兼容：使用旧的密码验证方法
                    _logger.LogInformation("使用旧密码系统验证: {PassportId}", loginDto.PassportId);

                    string oldEncryptedPassword = PassportHelper.SetPasportPassword(passport.Id, decodedPassword);
                    isPasswordValid = (passport.Password == oldEncryptedPassword);
                    needsPasswordUpgrade = isPasswordValid; // 标记需要升级
                }

                if (!isPasswordValid)
                {
                    _logger.LogWarning("密码验证失败: {PassportId}", loginDto.PassportId);
                    await RecordFailedLoginAttempt(loginDto.PassportId);
                    return AuthenticationResultDto.Fail(AuthenticationErrorCodes.InvalidCredentials, "用户名或密码错误");
                }

                // 如果使用旧密码登录成功，立即升级到新的安全系统
                if (needsPasswordUpgrade)
                {
                    try
                    {
                        _logger.LogInformation("自动升级密码到安全哈希系统: {PassportId}", loginDto.PassportId);
                        var (newHash, newSalt) = SecurePasswordHasher.HashPassword(decodedPassword);

                        passport.Password = newHash;
                        passport.PasswordSalt = newSalt;
                        passport.UpdateTime = DateTime.Now;

                        await _dataContext.UpdateAsync(passport, passport.Id);
                        _logger.LogInformation("密码升级成功: {PassportId}", loginDto.PassportId);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "密码升级失败: {PassportId}", loginDto.PassportId);
                        // 继续登录流程，下次登录时再尝试升级
                    }
                }

                // 4. 获取或创建用户信息
                var user = await GetOrCreateUser(passport, loginDto);
                if (user == null)
                {
                    _logger.LogError("用户信息获取失败（非密码问题）: PassportId={PassportId}, AppType={AppType}, AppId={AppId}",
                        loginDto.PassportId, loginDto.AppType, loginDto.AppId);
                    return AuthenticationResultDto.Fail(AuthenticationErrorCodes.ServerError,
                        "账号数据异常：未找到该应用的账号记录，请联系客服",
                        "GetOrCreateUser 返回 null（该 AppId/AppType 下没有 User 记录，且无可克隆的模板账号）");
                }

                // 5. 更新用户登录信息
                await UpdateUserLoginInfo(user);

                // 6. 为游戏类型应用创建游戏用户记录
                var gameUser = await HandleGameUserCreation(user, loginDto);

                // 7. 创建会话
                var sessionToken = await CreateUserSession(user, loginDto);

                // 8. 构建返回结果
                var result = new PassportInfoDto
                {
                    AppId = loginDto.AppId,
                    AppType = loginDto.AppType,
                    Avatar = user?.Avatar,
                    Name = user?.Name,
                    PassportType = user?.PassportType ?? PassportType.Normal,
                    OrganizationId = user?.OrganizationId ?? 0,
                    PassportId = loginDto.PassportId,
                    Phone = user?.Phone,
                    Email = user?.Email,
                    SessionToken = sessionToken,
                    UserId = (gameUser?.Id ?? 0),
                    UserName = user?.NickName,
                    PUId = user.Id
                };

                if (gameUser != null)
                {
                    result.UserId = gameUser.Id;
                }

                _logger.LogInformation("用户认证成功: {PassportId}, UserId: {UserId}",
                    loginDto.PassportId, result.UserId);

                // 清除失败的登录尝试记录
                await ClearFailedLoginAttempts(loginDto.PassportId);

                // 登录即校验该通行证是否具备游戏内 GM 能力，并刷新 Redis 热层缓存（失败不阻断登录）
                if (loginDto.AppType == AppType.Game)
                    await RefreshGmCapabilityAsync(loginDto.PassportId);

                return AuthenticationResultDto.Success(result);
            }
            catch (Exception ex)
            {
                // 关键：这里不能把异常吞成「用户名或密码错误」。
                // 2026-11-27 就是 Game 库缺列在这里被吞掉，导致用户反复输密码。
                var detail = (ex.GetBaseException() ?? ex).Message;
                _logger.LogError(ex, "用户认证过程中发生异常（非密码问题）: PassportId={PassportId}, Detail={Detail}",
                    loginDto?.PassportId, detail);
                return AuthenticationResultDto.Fail(AuthenticationErrorCodes.ServerError,
                    "服务端处理登录失败，请稍后重试；若持续失败请联系客服", detail);
            }
        }

        public async Task<bool> SignOutAsync(LoginDto loginDto)
        {
            try
            {
                var passport = await _dataContext.QueryFirstOrDefaultAsync(m => m.Id == loginDto.PassportId);
                if (passport == null)
                {
                    return false;
                }

                var user = await _userdataContext.QueryFirstOrDefaultAsync(m => m.PassportId == passport.Id &&
                                                                                m.AppId == loginDto.AppId &&
                                                                                m.AppType == loginDto.AppType &&
                                                                                m.PassportType == loginDto.PassportType &&
                                                                                m.IsValid);
                if (user != null)
                {
                    user.Status = UserStatsEnum.SignOut;
                    await _userdataContext.UpdateAsync(user, user.Id);

                    // 终止用户的所有活跃会话
                    await _sessionManager.TerminateUserSessionsAsync(loginDto.PassportId);

                    _logger.LogInformation("用户登出成功: PassportId={PassportId}", loginDto.PassportId);
                    return true;
                }

                return false;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "用户登出失败: PassportId={PassportId}", loginDto.PassportId);
                return false;
            }
        }

        public async Task<bool> ChangePasswordAsync(ChangePasswordDto loginDto)
        {
            try
            {
                _logger.LogInformation("开始修改密码: {PassportId}", loginDto.PassportId);

                // 1. 获取通行证
                var passport = await _dataContext.QueryFirstOrDefaultAsync(
                    m => m.Id == loginDto.PassportId && m.IsValid,
                    isTracking: true);

                if (passport == null)
                {
                    _logger.LogWarning("通行证不存在: {PassportId}", loginDto.PassportId);
                    return false;
                }

                // 2. 解码密码
                string decodedOldPassword;
                string decodedNewPassword;
                try
                {
                    // 验证是否为有效的 Base64 字符串
                    byte[] oldPasswordBytes = Convert.FromBase64String(loginDto.OldPassword);
                    byte[] newPasswordBytes = Convert.FromBase64String(loginDto.NewPassword);

                    decodedOldPassword = Encoding.UTF8.GetString(oldPasswordBytes);
                    decodedNewPassword = Encoding.UTF8.GetString(newPasswordBytes);

                    _logger.LogDebug("密码Base64解码成功: {PassportId}", loginDto.PassportId);
                }
                catch (Exception ex)
                {
                    // 如果解码失败，认为是明文密码（向后兼容）
                    _logger.LogDebug("密码未使用Base64编码，按明文处理: {PassportId}, Error: {Error}",
                        loginDto.PassportId, ex.Message);
                    decodedOldPassword = loginDto.OldPassword;
                    decodedNewPassword = loginDto.NewPassword;
                }

                // 3. 验证旧密码
                bool isOldPasswordValid = SecurePasswordHasher.VerifyPassword(
                    decodedOldPassword,
                    passport.Password,
                    passport.PasswordSalt ?? string.Empty);

                if (!isOldPasswordValid)
                {
                    _logger.LogWarning("旧密码验证失败: {PassportId}", loginDto.PassportId);
                    return false;
                }

                // 4. 验证新密码强度
                if (!SecurePasswordHasher.IsPasswordStrong(decodedNewPassword))
                {
                    _logger.LogWarning("新密码强度不足: {PassportId}", loginDto.PassportId);
                    return false;
                }

                // 5. 生成新密码的哈希和盐值
                var (newHash, newSalt) = SecurePasswordHasher.HashPassword(decodedNewPassword);

                // 6. 更新数据库
                passport.Password = newHash;
                passport.PasswordSalt = newSalt;
                passport.UpdateTime = DateTime.Now;

                await _dataContext.UpdateAsync(passport, passport.Id);

                _logger.LogInformation("密码修改成功: {PassportId}", loginDto.PassportId);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "修改密码过程中发生异常: {PassportId}", loginDto.PassportId);
                return false;
            }
        }
        public async Task<PassportInfoDto> WxUserAuthenticationAsync(WxLoginDto loginDto)
        {
            try
            {
                if (loginDto == null)
                {
                    _logger.LogWarning("微信登录参数为空");
                    return null;
                }

                if (string.IsNullOrEmpty(loginDto.Code))
                {
                    _logger.LogWarning("微信登录Code为空");
                    return null;
                }

                _logger.LogInformation("开始微信用户认证, WxAppId: {WxAppId}", loginDto.WxAppId);

                // 1. 登录频率检查（使用微信Code作为标识）
                var rateLimitKey = $"wx_{loginDto.WxAppId}_{loginDto.Code}";
                if (!await CheckLoginAttempts(rateLimitKey))
                {
                    _logger.LogWarning("微信登录尝试过于频繁, WxAppId: {WxAppId}", loginDto.WxAppId);
                    return null;
                }

                // 2. 查找已绑定的通行证（通过手机号或邮箱匹配）
                Passport passport = null;
                if (!string.IsNullOrEmpty(loginDto.PassportId))
                {
                    passport = await _dataContext.QueryFirstOrDefaultAsync(
                        m => m.Id == loginDto.PassportId && m.IsValid);
                }

                if (passport == null && !string.IsNullOrEmpty(loginDto.Phone))
                {
                    // 通过手机号查找用户，再找到对应的通行证
                    var user = await _userdataContext.QueryFirstOrDefaultAsync(
                        m => m.Phone == loginDto.Phone && m.IsValid);
                    if (user != null)
                    {
                        passport = await _dataContext.QueryFirstOrDefaultAsync(
                            m => m.Id == user.PassportId && m.IsValid);
                    }
                }

                // 3. 如果没有找到通行证，自动创建新账号
                if (passport == null)
                {
                    _logger.LogInformation("微信用户无绑定账号，自动创建新通行证, WxAppId: {WxAppId}", loginDto.WxAppId);

                    // 获取可用的通行证ID
                    var passportIds = await _contextPassportIds.QueryFirstOrDefaultAsync(m => m.IsValid, isTracking: true);
                    if (passportIds == null)
                    {
                        await CreatePassportIdAsync(10);
                        passportIds = await _contextPassportIds.QueryFirstOrDefaultAsync(m => m.IsValid, isTracking: true);
                    }

                    if (passportIds == null)
                    {
                        _logger.LogError("无法生成通行证ID");
                        return null;
                    }

                    // 生成随机密码并创建通行证（使用完整GUID确保足够熵值）
                    var randomPassword = Guid.NewGuid().ToString("N");
                    var (passwordHash, passwordSalt) = SecurePasswordHasher.HashPassword(randomPassword);

                    passport = await _dataContext.AddAsync(new Passport
                    {
                        Id = passportIds.Id,
                        Password = passwordHash,
                        PasswordSalt = passwordSalt,
                        CreateTime = DateTime.Now,
                        UpdateTime = DateTime.Now,
                        IsValid = true
                    });

                    passportIds.ApplyTime = DateTime.Now;
                    passportIds.IsValid = false;
                    await _contextPassportIds.DbCurrent.SaveChangesAsync();

                    _logger.LogInformation("微信用户自动创建通行证成功: PassportId={PassportId}", passport.Id);
                }

                // 4. 获取或创建用户信息
                var wxLoginDto = new LoginDto
                {
                    PassportId = passport.Id,
                    AppId = loginDto.AppId,
                    AppType = loginDto.AppType,
                    Phone = loginDto.Phone,
                    Email = loginDto.Email,
                    GameContext = loginDto.GameContext
                };

                var user2 = await GetOrCreateUser(passport, wxLoginDto);
                if (user2 == null)
                {
                    // 为微信用户创建新用户记录
                    user2 = await _userdataContext.AddAsync(new User
                    {
                        AppId = loginDto.AppId,
                        AppType = loginDto.AppType,
                        PassportId = passport.Id,
                        Phone = loginDto.Phone ?? "",
                        Email = loginDto.Email ?? "",
                        Name = loginDto.PassportId ?? "",
                        PassportType = PassportType.Normal,
                        NickName = loginDto.PassportId ?? $"WxUser_{(passport.Id.Length >= 8 ? passport.Id[..8] : passport.Id)}",
                        Status = UserStatsEnum.Normal
                    });

                    _logger.LogInformation("为微信用户创建用户记录: UserId={UserId}", user2.Id);
                }

                // 5. 更新用户登录信息
                await UpdateUserLoginInfo(user2);

                // 6. 为游戏类型应用创建游戏用户记录
                var gameUser = await HandleGameUserCreation(user2, wxLoginDto);

                // 7. 创建会话
                var sessionToken = await CreateUserSession(user2, wxLoginDto);

                // 8. 构建返回结果
                var result = new PassportInfoDto
                {
                    AppId = loginDto.AppId,
                    AppType = loginDto.AppType,
                    Avatar = user2?.Avatar,
                    Name = user2?.Name,
                    PassportType = user2?.PassportType ?? PassportType.Normal,
                    OrganizationId = user2?.OrganizationId ?? 0,
                    PassportId = passport.Id,
                    Phone = user2?.Phone,
                    Email = user2?.Email,
                    SessionToken = sessionToken,
                    UserId = (gameUser?.Id ?? 0),
                    UserName = user2?.NickName
                };

                if (gameUser != null)
                {
                    result.UserId = gameUser.Id;
                }

                _logger.LogInformation("微信用户认证成功: PassportId={PassportId}, UserId={UserId}",
                    passport.Id, result.UserId);

                // 清除失败的登录尝试记录
                await ClearFailedLoginAttempts(rateLimitKey);

                // 登录即校验该通行证是否具备游戏内 GM 能力，并刷新 Redis 热层缓存（失败不阻断登录）
                if (loginDto.AppType == AppType.Game)
                    await RefreshGmCapabilityAsync(passport.Id);

                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "微信用户认证过程中发生异常, WxAppId: {WxAppId}", loginDto?.WxAppId);
                return null;
            }
        }

        /// <summary>
        /// 注册
        /// </summary>
        /// <param name="registerDto"></param>
        /// <returns></returns>
        public async Task<PassportInfoDto> RegisterAsync(RegisterDto registerDto)
        {
            if (registerDto == null) throw new ArgumentNullException(nameof(registerDto));
            registerDto.Phone = string.IsNullOrWhiteSpace(registerDto.Phone) ? registerDto.ID : registerDto.Phone;
            registerDto.Email = string.IsNullOrWhiteSpace(registerDto.Email) ? registerDto.ID : registerDto.Email;
            string passportId = string.Empty;
            string passwordHash = string.Empty;
            string passwordSalt = string.Empty;
            bool needCreateUser = true;

            using (var plock = await Cache.AcquireLockAsync(CacheConst.PASSPORTREGISTERLOCK, TimeSpan.FromSeconds(3)))
            {
                var id = await _contextPassportIds.QueryFirstOrDefaultAsync(m => m.IsValid, isTracking: true);
                if (id == null)
                {
                    await CreatePassportIdAsync(10);
                    id = await _contextPassportIds.QueryFirstOrDefaultAsync(m => m.IsValid, isTracking: true);
                    if (id == null)
                    {
                        _logger.LogError("无法获取可用的通行证ID，注册失败");
                        return null;
                    }
                }

                var users = await _userdataContext.QueryAsync(m => m.IsValid && (m.Email == registerDto.Email),
                                                                   m => new { m.PassportId, m.AppId, m.AppType, m.PassportType });
                if (users.Count > 0)
                {
                    passportId = users.First().PassportId;
                    var user = users.FirstOrDefault(m => m.AppId == registerDto.AppId && m.AppType == registerDto.AppType && m.PassportType == registerDto.PassportType);
                    if (user != null)
                    {
                        needCreateUser = false;
                    }
                }
                else
                {
                    passportId = id.Id;

                    // 解码Base64编码的密码
                    string decodedPassword;
                    try
                    {
                        // 验证是否为有效的 Base64 字符串
                        byte[] passwordBytes = Convert.FromBase64String(registerDto.Password);
                        decodedPassword = Encoding.UTF8.GetString(passwordBytes);
                        _logger.LogDebug("注册密码Base64解码成功: {PassportId}", passportId);
                    }
                    catch (Exception ex)
                    {
                        // 如果解码失败，认为是明文密码（向后兼容）
                        _logger.LogDebug("注册密码未使用Base64编码，按明文处理: {PassportId}, Error: {Error}",
                            passportId, ex.Message);
                        decodedPassword = registerDto.Password;
                    }

                    // 验证密码强度
                    if (!SecurePasswordHasher.IsPasswordStrong(decodedPassword))
                    {
                        _logger.LogWarning("注册密码强度不足: {PassportId}", passportId);
                        return null;
                    }

                    // 生成安全的密码哈希和盐值
                    (passwordHash, passwordSalt) = SecurePasswordHasher.HashPassword(decodedPassword);

                    var passport = await _dataContext.AddAsync(new Passport
                    {
                        Id = passportId,
                        Password = passwordHash,
                        PasswordSalt = passwordSalt,
                        CreateTime = DateTime.Now,
                        UpdateTime = DateTime.Now,
                        IsValid = true
                    });
                    id.ApplyTime = DateTime.Now;
                    id.IsValid = false;
                    await _contextPassportIds.DbCurrent.SaveChangesAsync();
                }

                if (needCreateUser)
                {
                    var userNew = await _userdataContext.AddAsync(new User
                    {
                        AppId = registerDto.AppId,
                        AppType = registerDto.AppType,
                        PassportId = passportId,
                        Phone = registerDto.Phone,
                        Email = registerDto.Email,
                        IdCard = registerDto.ID,
                        Name = registerDto.RealName,
                        PassportType = PassportType.Normal,
                        NickName = registerDto.NickName,
                        Status = UserStatsEnum.Normal
                    });

                    try
                    {
                        if (registerDto.GameContext != null)
                        {
                            var gameUserEntity = new UserEntity
                            {
                                GameUserId = userNew.Id,
                                GameId = (int)registerDto.AppId,
                                ServerId = 0,
                                AreaId = 0,
                                AccountName = registerDto.NickName,
                                Status = 0,
                                CreateTime = DateTime.Now,
                                Email = registerDto.Email,
                                PasswordHash = passwordHash,
                                PasswordSalt = passwordSalt,
                                LastLoginTime = DateTime.Now,
                                Phone = registerDto.Phone,
                                LastLoginIp = registerDto.GameContext.Ip,
                                PlatformId = registerDto.GameContext.PlatformId,
                                DeviceId = registerDto.GameContext.PlatformId
                            };

                            await _gameUserContext.AddAsync(gameUserEntity);
                            _logger.LogInformation("游戏用户创建成功: {GameUserId}", userNew.Id);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "创建游戏用户失败: {UserId}", userNew.Id);
                        // 不影响注册流程，继续执行
                    }
                }

                return new PassportInfoDto
                {
                    AppId = registerDto.AppId,
                    AppType = registerDto.AppType,
                    PassportType = registerDto.PassportType,
                    PassportId = passportId,
                    Phone = registerDto.Phone,
                    Email = registerDto.Email,
                };
            }
        }

        private string Base64Decode(string base64Text)
        {
            if (string.IsNullOrEmpty(base64Text)) return string.Empty;
            try
            {
                var bytes = System.Convert.FromBase64String(base64Text);
                return System.Text.Encoding.UTF8.GetString(bytes);
            }
            catch (FormatException)
            {
                _logger.LogDebug("Base64Decode: 输入不是有效的 Base64 字符串");
                return string.Empty;
            }
        }
        public async Task CreatePassportIdAsync(int count)
        {
            if (count <= 0)
            {
                _logger.LogWarning("批量生成通行证ID数量无效: Count={Count}", count);
                return;
            }

            _logger.LogInformation("开始批量生成通行证ID: Count={Count}", count);


            await Policy.TimeoutAsync(10, TimeoutStrategy.Optimistic).ExecuteAsync(async () =>
            {
                using (var plock = await Cache.AcquireLockAsync(CacheConst.PASSPORTCREATINGLOCK, TimeSpan.FromSeconds(10)))
                {
                    var flag = await Cache.GetAsync<PassportFlag>(CacheConst.PASSPORTFLAG);
                    if (flag == null)
                    {
                        await Cache.InsertAsync(CacheConst.PASSPORTFLAG, new PassportFlag { Id = 1, IsCreating = false, IsValid = true });
                    }
                    else if (flag.IsCreating)
                    {
                        return;
                    }
                    else
                    {
                        flag.IsCreating = true;
                        await Cache.InsertAsync(CacheConst.PASSPORTFLAG, flag);
                        if (count > 100000) count = 100000;//每次最多允许生成 100000 个新的通行证号
                        int total = 0;
                        while (count > 0)
                        {
                            flag = await Cache.GetAsync<PassportFlag>(CacheConst.PASSPORTFLAG);
                            if (!flag?.IsCreating ?? true) break;
                            string repeat = string.Empty;
                        ID: string id = PassportHelper.GetPassportID(repeat, CacheConst.PassportLengthMin, CacheConst.PassportLengthMax);
                            var passport = await _dataContext.QueryFirstOrDefaultAsync(m => m.Id == id);
                            var item = await _contextPassportIds.QueryFirstOrDefaultAsync(m => m.Id == id && m.IsValid);
                            repeat = id;
                            if (passport != null || item != null)
                            {
                                repeat = id;
                                goto ID;
                            }
                            await _contextPassportIds.AddAsync(new PassportIds { IsValid = true, Id = repeat, CreatingTime = DateTime.Now });
                            count--;
                            total++;
                        }
                        flag.Total += total;
                        flag.IsCreating = false;
                        await Cache.InsertAsync(CacheConst.PASSPORTFLAG, flag);
                    }
                }
            });
            //await _contextPassportIds.AddRangeAsync(passportIds);
            _logger.LogInformation("批量生成通行证ID完成: Count={Count}", count);
        }

        public async Task CancelCreatePassportIdAsync()
        {
            var flag = await Cache.GetAsync<PassportFlag>(CacheConst.PASSPORTFLAG);
            if (flag == null)
            {
                await Cache.InsertAsync(CacheConst.PASSPORTFLAG, new PassportFlag { Id = 1, IsCreating = false, IsValid = true });
                return;
            }
            if (flag.IsCreating) flag.IsCreating = false;
            await Cache.InsertAsync(CacheConst.PASSPORTFLAG, flag);
        }

        /// <summary>
        /// 注销账号
        /// </summary>
        /// <param name="passportId"></param>
        /// <returns></returns>
        public async Task<bool> CancelPassportAsync(string passportId)
        {
            try
            {
                var passport = await _dataContext.QueryFirstOrDefaultAsync(m => m.IsValid && m.Id == passportId, isTracking: true);
                if (passport == null)
                {
                    _logger.LogWarning("注销失败，通行证不存在: PassportId={PassportId}", passportId);
                    return false;
                }
                passport.IsValid = false;
                var users = await _userdataContext.QueryAsync(m => m.IsValid && m.PassportId == passportId, isTracking: true);
                foreach (var item in users)
                {
                    item.IsValid = false;
                }
                await _dataContext.DbCurrent.SaveChangesAsync();
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "注销账号失败: PassportId={PassportId}", passportId);
                return false;
            }
            finally
            {
                _dataContext.DbConnection.Dispose();
            }

        }

        /// <summary>
        /// 更新用户会话信息
        /// </summary>
        /// <param name="sessionInfo">会话信息</param>
        /// <returns>操作成功返回 true，失败返回 false。</returns>
        public async Task<bool> UpdateSessionInfoAsync(SessionInfoMessage sessionInfo)
        {
            try
            {
                if (sessionInfo == null || string.IsNullOrEmpty(sessionInfo.SessionId))
                {
                    return false;
                }

                // 获取现有会话
                var existingSession = await _sessionManager.GetSessionAsync(sessionInfo.SessionId);
                if (existingSession == null)
                {
                    _logger.LogWarning("会话不存在: SessionId={SessionId}", sessionInfo.SessionId);
                    return false;
                }

                // 更新会话信息
                existingSession.LastActiveTime = DateTime.Now;

                return await _sessionManager.UpdateSessionAsync(existingSession);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "更新用户会话信息失败: SessionId={SessionId}", sessionInfo?.SessionId);
                return false;
            }
        }

        /// <summary>
        /// 获取所有角色信息
        /// </summary>
        /// <param name="gameQueryDto">游戏查询数据传输对象</param>
        /// <returns>角色信息列表</returns>
        public async Task<List<CharacterInfo>> GetAllCharactersAsync(Share.Dtos.Games.GameQueryDto gameQueryDto)
        {
            try
            {
                _logger.LogInformation("获取用户角色列表: UserId={UserId}, GameId={GameId}",
                    gameQueryDto.GameUserId, gameQueryDto.GameId);

                // 通过CharacterGrain获取角色列表
                var characterGrain = GrainFactory.GetGrain<ICharacterGrain>(0); // 使用通用的角色查询Grain
                var characters = await characterGrain.GetAllCharactersAsync(gameQueryDto);

                _logger.LogInformation("成功获取到 {Count} 个角色", characters.Count);
                return characters;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "获取角色列表时发生异常: UserId={UserId}", gameQueryDto.GameUserId);
                return new List<CharacterInfo>();
            }
        }

        #region 私有辅助方法

        /// <summary>
        /// 检查登录尝试频率
        /// </summary>
        private async Task<bool> CheckLoginAttempts(string passportId)
        {
            var key = $"login_attempts_{passportId}";
            var attempts = await Cache.GetAsync<int?>(key);

            if (attempts.HasValue && attempts.Value >= MaxLoginAttempts)
            {
                return false;
            }

            return true;
        }

        /// <summary>
        /// 记录失败的登录尝试
        /// </summary>
        private async Task RecordFailedLoginAttempt(string passportId)
        {
            var key = $"login_attempts_{passportId}";
            var attempts = await Cache.GetAsync<int?>(key) ?? 0;
            attempts++;

            await Cache.InsertAsync(key, attempts, LoginAttemptsWindowMinutes);
        }

        /// <summary>
        /// 清除失败的登录尝试记录
        /// </summary>
        private async Task ClearFailedLoginAttempts(string passportId)
        {
            var key = $"login_attempts_{passportId}";
            await Cache.RemoveAsync(key);
        }

        /// <summary>
        /// 登录期校验并刷新通行证的 GM 能力缓存（Redis 热层）。
        /// <para>
        /// GM 标记的权威层是通用用户表 <c>Basic_Sys_User</c>（已从通行证表迁出），
        /// 身份主体仍是通行证——<see cref="IGmCommandGrain"/> 按 PassportId 聚合该通行证下全部用户行。
        /// 这里只做"登录即校验 + 预热缓存"；失败（仓储不可用/集群未就绪）不阻断登录，
        /// GM 指令通道仍会在用到时回库校验。
        /// </para>
        /// </summary>
        private async Task RefreshGmCapabilityAsync(string passportId)
        {
            if (string.IsNullOrWhiteSpace(passportId)) return;

            try
            {
                var gmGrain = GrainFactory.GetGrain<IGmCommandGrain>(0L);
                await gmGrain.RefreshPassportGmCacheAsync(passportId);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "刷新通行证 GM 能力缓存失败（不阻断登录）: PassportId={PassportId}", passportId);
            }
        }

        /// <summary>
        /// 哈希密码
        /// </summary>
        private string HashPassword(string password, string salt)
        {
            if (string.IsNullOrEmpty(password))
                return string.Empty;

            // 解码Base64密码
            var decodedPassword = Base64Decode(password);
            if (string.IsNullOrEmpty(decodedPassword))
                return string.Empty;

            // 使用PassportHelper的现有方法
            return PassportHelper.SetPasportPassword(salt, decodedPassword);
        }

        /// <summary>
        /// 获取或创建用户信息
        /// </summary>
        private async Task<User> GetOrCreateUser(Passport passport, LoginDto loginDto)
        {
            var user = await _userdataContext.QueryFirstOrDefaultAsync(m =>
                m.PassportId == passport.Id &&
                m.AppId == loginDto.AppId &&
                m.AppType == loginDto.AppType &&
                m.PassportType==loginDto.PassportType&&
                m.IsValid);

            if (user != null)
            {
                return user;
            }

            // 查找同一通行证下的其他用户作为模板
            var templateUser = await _userdataContext.QueryFirstOrDefaultAsync(
                m => m.PassportId == passport.Id && m.IsValid);

            if (templateUser != null)
            {
                // 克隆用户信息到新的应用类型
                var cloneUser = templateUser.ObjectTo<User, User>();
                cloneUser.Id = Guid.NewGuid();
                cloneUser.AppId = loginDto.AppId;
                cloneUser.AppType = loginDto.AppType;
                cloneUser.PassportType = PassportType.Normal;
                cloneUser.CreateDate = DateTime.Now;

                return await _userdataContext.AddAsync(cloneUser);
            }

            return null;
        }

        /// <summary>
        /// 更新用户登录信息
        /// </summary>
        private async Task UpdateUserLoginInfo(User user)
        {
            user.LoginNumber++;
            user.LastLoginDate = DateTime.Now;
            user.Status = UserStatsEnum.Signin;
            await _userdataContext.UpdateAsync(user, user.Id);
        }

        /// <summary>
        /// 处理游戏用户创建
        /// </summary>
        private async Task<UserEntity> HandleGameUserCreation(User user, LoginDto loginDto)
        {
            if (loginDto.AppType != AppType.Game || user.PassportId != loginDto.PassportId)
                return null;

            var gameUser = await _gameUserContext.QueryFirstOrDefaultAsync(
                m => m.GameUserId == user.Id &&
                     m.GameId == (int)loginDto.AppId &&
                     m.IsValid && !m.IsDeleted);

            if (gameUser == null)
            {
                // 精确匹配不到时，查找同 PassportId 下已有的有效 GameUser 并复用。
                // 同一 PassportId 在不同 AppType/AppId 下会创建不同的 User 记录（不同 Guid），
                // 导致 GameUserId 不同。若不复用，会创建新的 Game_HunduShijie_User 记录（新 user_id），
                // 使角色数据（按 user_id 关联）与新登录的 user_id 脱节，用户将看不到原有角色。
                var samePassportUsers = await _userdataContext.QueryAsync(
                    m => m.PassportId == user.PassportId && m.IsValid);
                var passportUserIds = samePassportUsers.Select(u => u.Id).ToList();

                if (passportUserIds.Count > 0)
                {
                    var existingGameUser = await _gameUserContext.QueryFirstOrDefaultAsync(
                        m => passportUserIds.Contains(m.GameUserId) &&
                             m.GameId == (int)loginDto.AppId &&
                             m.IsValid && !m.IsDeleted);

                    if (existingGameUser != null)
                    {
                        // 复用已有的 GameUser，将 GameUserId 指向当前 user.Id，
                        // 保证后续角色查询（按 GameUser.Id/user_id）能命中原有角色数据。
                        existingGameUser.GameUserId = user.Id;
                        existingGameUser.LastLoginTime = DateTime.Now;
                        await _gameUserContext.UpdateAsync(existingGameUser, existingGameUser.Id);

                        _logger.LogInformation(
                            "复用同 PassportId 下已有的游戏账户: PassportId={PassportId}, GameUserId={GameUserId}, OriginalGameUserId={OriginalGameUserId}",
                            loginDto.PassportId, existingGameUser.Id, user.Id);
                        return existingGameUser;
                    }
                }

                gameUser = await _gameUserContext.AddAsync(new UserEntity
                {
                    GameUserId = user.Id,
                    GameId = (int)loginDto.AppId,
                    ServerId = 0,
                    AreaId = 0,
                    AccountName = user.NickName ?? user.PassportId,
                    Status = 0,
                    CreateTime = DateTime.Now,
                    Email = user.Email,
                    PasswordHash = HashPassword(loginDto.Password, user.PassportId),
                    PasswordSalt = user.PassportId,
                    LastLoginTime = DateTime.Now,
                    Phone = user.Phone.Substring(0, 10),
                    LastLoginIp = "",
                    PlatformId = "",
                    DeviceId = ""
                });

                _logger.LogInformation("为用户创建游戏账户: PassportId={PassportId}, GameUserId={GameUserId}",
                    loginDto.PassportId, gameUser.Id);
            }
            else
            {
                // 更新最后登录时间
                gameUser.LastLoginTime = DateTime.Now;
                await _gameUserContext.UpdateAsync(gameUser, gameUser.Id);
            }

            return gameUser;
        }

        /// <summary>
        /// 创建用户会话
        /// </summary>
        private async Task<string> CreateUserSession(User user, LoginDto loginDto)
        {
            var sessionInfo = new SessionInfo
            {
                UserId = user.Id,
                PassportId = user.PassportId,
                AppId = loginDto.AppId,
                AppType = loginDto.AppType,
                ClientIP = loginDto.GameContext?.Ip,
                PlatformId = loginDto.GameContext?.PlatformId,
                DeviceId = loginDto.GameContext?.DeviceId
            };

            // 使用SessionManager创建持久化会话
            string sessionId = await _sessionManager.CreateSessionAsync(sessionInfo);

            _logger.LogInformation("创建用户会话: SessionId={SessionId}, UserId={UserId}",
                sessionId, user.Id);

            return sessionId;
        }

        #endregion

        /// <summary>
        /// 验证用户鉴权令牌的合法性
        /// 在Grain层进行二次验证，检查令牌中的PassportId和登录信息是否与会话记录一致
        /// </summary>
        public async Task<bool> ValidateUserAuthTokenAsync(string passportId, long loginTime, string clientIP)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(passportId))
                {
                    _logger.LogWarning("鉴权令牌验证失败：PassportId为空");
                    return false;
                }

                // 1. 验证通行证是否存在且有效
                var passport = await _dataContext.QueryFirstOrDefaultAsync(
                    m => m.Id == passportId && m.IsValid);

                if (passport == null)
                {
                    _logger.LogWarning("鉴权令牌验证失败：通行证不存在或已被禁用: {PassportId}", passportId);
                    return false;
                }

                // 2. 检查用户是否有活跃会话
                var sessions = await _sessionManager.GetUserSessionsAsync(passportId);
                if (sessions == null || sessions.Count == 0)
                {
                    _logger.LogWarning("鉴权令牌验证失败：用户无活跃会话: {PassportId}", passportId);
                    return false;
                }

                // 3. 验证是否存在匹配的会话（ClientIP匹配）
                // 注意：当clientIP为空时跳过IP匹配验证，适用于移动端等IP可能频繁变化的场景
                var matchingSession = sessions.Find(s =>
                    s.IsActive &&
                    (string.IsNullOrEmpty(clientIP) || string.Equals(s.ClientIP, clientIP, StringComparison.Ordinal)));

                if (matchingSession == null)
                {
                    _logger.LogWarning("鉴权令牌验证失败：未找到匹配的活跃会话: PassportId={PassportId}, ClientIP={ClientIP}",
                        passportId, clientIP);
                    return false;
                }

                _logger.LogDebug("鉴权令牌Grain层验证通过: PassportId={PassportId}", passportId);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "鉴权令牌Grain层验证异常: PassportId={PassportId}", passportId);
                return false;
            }
        }

        public async Task<bool> EnsureUserSessionAsync(string passportId, string machineId)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(passportId))
                {
                    _logger.LogWarning("确保用户会话失败：PassportId为空");
                    return false;
                }

                var sessions = await _sessionManager.GetUserSessionsAsync(passportId);
                if (sessions != null && sessions.Count > 0)
                {
                    foreach (var session in sessions)
                    {
                        await _sessionManager.RefreshSessionAsync(session.SessionId);
                    }
                    _logger.LogInformation("用户会话已刷新: PassportId={PassportId}, SessionCount={Count}", passportId, sessions.Count);
                    return true;
                }

                var passport = await _dataContext.QueryFirstOrDefaultAsync(
                    m => m.Id == passportId && m.IsValid);
                if (passport == null)
                {
                    _logger.LogWarning("确保用户会话失败：通行证不存在或已被禁用: {PassportId}", passportId);
                    return false;
                }

                var user = await _userdataContext.QueryFirstOrDefaultAsync(
                    m => m.PassportId == passportId);
                if (user == null)
                {
                    _logger.LogWarning("确保用户会话失败：用户信息不存在: {PassportId}", passportId);
                    return false;
                }

                var sessionInfo = new SessionInfo
                {
                    UserId = user.Id,
                    PassportId = user.PassportId,
                    DeviceId = machineId
                };
                await _sessionManager.CreateSessionAsync(sessionInfo);

                _logger.LogInformation("用户会话已重建: PassportId={PassportId}", passportId);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "确保用户会话异常: PassportId={PassportId}", passportId);
                return false;
            }
        }

        /// <summary>
        /// 为指定通行证用户构建游戏内用户记录。
        /// 若记录已存在则直接返回其ID；不存在则创建并返回新分配的游戏用户ID。
        /// </summary>
        public async Task<long> BuildGameUserAsync(string passportId, int gameId, int areaId, int serverId)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(passportId) || gameId <= 0)
                {
                    _logger.LogWarning("BuildGameUserAsync参数无效: PassportId={PassportId}, GameId={GameId}", passportId, gameId);
                    return 0;
                }

                // 1. 查找通行证对应的用户
                var user = await _userdataContext.QueryFirstOrDefaultAsync(
                    m => m.PassportId == passportId);

                if (user == null)
                {
                    _logger.LogWarning("BuildGameUserAsync：通行证用户不存在: PassportId={PassportId}", passportId);
                    return 0;
                }

                // 2. 检查是否已存在游戏用户记录
                var gameUser = await _gameUserContext.QueryFirstOrDefaultAsync(
                    m => m.GameUserId == user.Id && m.GameId == gameId && !m.IsDeleted);

                if (gameUser != null)
                {
                    gameUser.LastLoginTime = DateTime.Now;
                    await _gameUserContext.UpdateAsync(gameUser, gameUser.Id);
                    _logger.LogInformation("BuildGameUserAsync：已找到游戏用户: PassportId={PassportId}, GameUserId={GameUserId}",
                        passportId, gameUser.Id);
                    return gameUser.Id;
                }

                // 3. 不存在则创建新游戏用户
                var newGameUser = new UserEntity
                {
                    GameUserId = user.Id,
                    GameId = gameId,
                    AreaId = areaId,
                    ServerId = serverId,
                    AccountName = user.NickName ?? passportId,
                    Status = 0,
                    CreateTime = DateTime.Now,
                    LastLoginTime = DateTime.Now,
                    Email = user.Email ?? string.Empty,
                    PasswordHash = user.PassportId,
                    PasswordSalt = user.PassportId,
                    LastLoginIp = string.Empty,
                    PlatformId = string.Empty,
                    DeviceId = string.Empty,
                    Phone = string.IsNullOrWhiteSpace(user.Phone) ? "13999999999" : user.Phone.Length == 11 ? user.Phone : "13999999999",
                    IsDeleted = false
                };

                var created = await _gameUserContext.AddAsync(newGameUser);
                _logger.LogInformation("BuildGameUserAsync：游戏用户创建成功: PassportId={PassportId}, GameUserId={GameUserId}",
                    passportId, created.Id);
                return created.Id;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "BuildGameUserAsync异常: PassportId={PassportId}", passportId);
                return 0;
            }
        }

        /// <summary>
        /// 按通行证 + 游戏 ID <b>只读</b>查询已存在的游戏用户 ID；不存在时返回 0。
        /// 与 <see cref="BuildGameUserAsync"/> 的区别是<b>绝不创建</b>记录，
        /// 供网关在进游戏时校验"角色是否属于令牌身份"。
        /// </summary>
        public async Task<long> GetGameUserIdAsync(string passportId, int gameId)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(passportId) || gameId <= 0)
                    return 0;

                var users = await _userdataContext.QueryAsync(
                    m => m.PassportId == passportId && m.IsValid);
                if (users == null || !users.Any())
                    return 0;

                // 同一个 PassportId 会因 AppType/AppId 不同存在多条 Basic_Sys_User（各自 Guid），
                // 于是也可能对应多条 Game_HunduShijie_User。旧实现拿全部 Guid 直接
                // QueryFirstOrDefault，取到的是"任意一行"（实际是主键最小的历史账户），
                // 与登录路径实际返回/更新的 user_id 不一致 → EnterGame 归属校验把合法角色
                // 判成"角色不属于当前登录账号"（重复通行证账号新建角色后首次进入必现）。
                // 先按登录口径（AppType=Game 且 AppId=gameId）收敛身份，再取最近登录的那行。
                var exactUserIds = users
                    .Where(u => (int)u.AppType == (int)AppType.Game && (long)u.AppId == gameId)
                    .Select(u => u.Id)
                    .ToList();
                if (exactUserIds.Count == 0)
                    exactUserIds = users.Select(u => u.Id).ToList();

                var gameUsers = await _gameUserContext.QueryAsync(
                    m => exactUserIds.Contains(m.GameUserId) && m.GameId == gameId && m.IsValid && !m.IsDeleted);
                if (gameUsers == null || !gameUsers.Any())
                    return 0;

                // 登录流程刚把正确那行 GameUser 的 LastLoginTime 刷新过，取最近使用的一行即可
                // 与 LoginResponse.UserId 对齐；同时间戳再按主键降序兜底，保证结果确定。
                return gameUsers
                    .OrderByDescending(m => m.LastLoginTime)
                    .ThenByDescending(m => m.Id)
                    .First().Id;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "GetGameUserIdAsync异常: PassportId={PassportId}, GameId={GameId}", passportId, gameId);
                return 0;
            }
        }
    }
}
