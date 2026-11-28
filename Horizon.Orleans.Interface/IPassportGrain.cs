using Horizon.Share.Dtos.User;
using Orleans;
using System;
using System.Threading.Tasks;
using Horizon.Game.Message.Network;

namespace Horizon.Orleans.Interface
{
    /// <summary>
    /// 通行证 Grain 接口，负责用户账户的认证和管理。
    /// Grain ID 为用户唯一标识符 (Guid)。
    /// </summary>
    [global::Orleans.CodeGeneration.Version(1)]
    public interface IPassportGrain : IGrainWithGuidKey
    {
        /// <summary>
        /// 用户登录认证。
        /// <para>
        /// 兼容保留：失败一律返回 null，无法区分「密码错误」与「服务端异常」。
        /// 需要区分失败原因（尤其要给人看提示）的新代码请用 <see cref="AuthenticateAsync"/>。
        /// </para>
        /// </summary>
        /// <param name="loginDto">包含登录凭据的数据传输对象。</param>
        /// <returns>认证成功返回通行证信息，失败返回 null。</returns>
        Task<PassportInfoDto> AuthenticationAsync(LoginDto loginDto);

        /// <summary>
        /// 用户登录认证（带失败原因）。
        /// </summary>
        /// <param name="loginDto">包含登录凭据的数据传输对象。</param>
        /// <returns>
        /// 认证结果：成功时 <c>IsSuccess=true</c> 且带通行证信息；失败时带
        /// <c>ErrorCode</c>（见 Horizon.Share.Commones.AuthenticationErrorCodes）
        /// 与可直接展示的 <c>ErrorMessage</c>。
        /// </returns>
        Task<AuthenticationResultDto> AuthenticateAsync(LoginDto loginDto);

        /// <summary>
        /// 微信用户登录认证。
        /// </summary>
        /// <param name="loginDto">包含微信登录凭据的数据传输对象。</param>
        /// <returns>认证成功则返回通行证信息，否则根据具体实现可能抛出异常或返回特定错误代码的对象。</returns>
        Task<PassportInfoDto> WxUserAuthenticationAsync(WxLoginDto loginDto);

        /// <summary>
        /// 用户退出登录。
        /// </summary>
        /// <param name="loginDto">包含用户标识信息的登录数据对象，用于确认退出哪个账户。</param>
        /// <returns>操作成功返回 true，失败返回 false。</returns>
        Task<bool> SignOutAsync(LoginDto loginDto);

        /// <summary>
        /// 修改用户密码。
        /// </summary>
        /// <param name="changePasswordDto">包含旧密码和新密码的数据传输对象。</param>
        /// <returns>密码修改成功返回 true，失败返回 false。</returns>
        Task<bool> ChangePasswordAsync(ChangePasswordDto changePasswordDto);

        /// <summary>
        /// 用户注册新账户。
        /// </summary>
        /// <param name="loginDto">包含注册信息的数据传输对象。</param>
        /// <returns>注册成功则返回新的通行证信息，否则根据具体实现可能抛出异常或返回特定错误代码的对象。</returns>
        Task<PassportInfoDto> RegisterAsync(RegisterDto loginDto);

        /// <summary>
        /// (管理功能) 创建指定数量的通行证ID。
        /// 此方法可能用于批量生成测试账户或预注册账户。
        /// </summary>
        /// <param name="count">要创建的通行证ID数量。</param>
        /// <returns>表示异步操作的任务。</returns>
        Task CreatePassportIdAsync(int count);

        /// <summary>
        /// (管理功能) 取消正在进行的创建通行证ID的操作。
        /// </summary>
        /// <returns>表示异步操作的任务。</returns>
        Task CancelCreatePassportIdAsync();

        /// <summary>
        /// 注销用户账户。
        /// </summary>
        /// <param name="passportId">要注销的通行证ID。</param>
        /// <returns>操作成功返回 true，失败返回 false。</returns>
        Task<bool> CancelPassportAsync(string passportId);

        /// <summary>
        /// 更新用户会话信息
        /// </summary>
        /// <param name="sessionInfo">会话信息</param>
        /// <returns>操作成功返回 true，失败返回 false。</returns>
        Task<bool> UpdateSessionInfoAsync(SessionInfoMessage sessionInfo);

        /// <summary>
        /// 获取所有角色信息
        /// </summary>
        /// <param name="gameQueryDto">游戏查询数据传输对象</param>
        /// <returns>角色信息列表</returns>
        Task<List<CharacterInfo>> GetAllCharactersAsync(Share.Dtos.Games.GameQueryDto gameQueryDto);

        /// <summary>
        /// 验证用户鉴权令牌的合法性
        /// 在Grain层进行二次验证，检查令牌中的PassportId和登录时间是否与会话记录一致
        /// </summary>
        /// <param name="passportId">通行证ID</param>
        /// <param name="loginTime">令牌中的登录时间（UTC Unix毫秒）</param>
        /// <param name="clientIP">令牌中的客户端IP</param>
        /// <returns>验证通过返回 true，失败返回 false</returns>
        Task<bool> ValidateUserAuthTokenAsync(string passportId, long loginTime, string clientIP);

        /// <summary>
        /// 确保用户有活跃会话。若会话已过期或不存在则创建新会话（自愈机制），
        /// 若会话仍有效则刷新其TTL。
        /// 用于Token登录路径中Grain层二次验证失败时的会话恢复。
        /// </summary>
        /// <param name="passportId">通行证ID</param>
        /// <param name="machineId">客户端机器唯一标识符</param>
        /// <returns>操作成功返回 true，失败返回 false</returns>
        Task<bool> EnsureUserSessionAsync(string passportId, string machineId);

        /// <summary>
        /// 为指定通行证用户构建游戏内用户记录。
        /// 若记录已存在则直接返回其ID；不存在则创建并返回新分配的游戏用户ID。
        /// </summary>
        /// <param name="passportId">通行证ID</param>
        /// <param name="gameId">游戏ID</param>
        /// <param name="areaId">区域ID</param>
        /// <param name="serverId">服务器ID</param>
        /// <returns>游戏用户ID，失败时返回 0</returns>
        Task<long> BuildGameUserAsync(string passportId, int gameId, int areaId, int serverId);

        /// <summary>
        /// 按通行证 + 游戏 ID <b>只读</b>查询已存在的游戏用户 ID。
        /// 不存在或仓储不可用时返回 0；<b>不会创建</b>任何记录。
        /// 用于网关在进游戏时把令牌中的 PassportId 换算成角色归属校验所需的游戏用户 ID。
        /// </summary>
        Task<long> GetGameUserIdAsync(string passportId, int gameId);
    }
}