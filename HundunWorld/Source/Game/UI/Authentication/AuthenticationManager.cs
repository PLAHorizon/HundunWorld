using Horizon.Game.Message.Network;
using System;
using System.Text;
using System.Threading.Tasks;
using FlaxEngine;
using HundunWorld.Game.Services;
using HundunWorld.Game.UI.ErrorHandling;
using HundunWorld.Game.UI.Events;
using HundunWorld.Game.UI.Controllers;
using HundunWorld.Game.UI.States;
using Horizon.Game.Message.Enums;
using Game.Database;
using Game.Security;
using HundunWorld.Game.Network;
using Horizon.Game.Message;

namespace HundunWorld.Game.UI.Authentication
{
    /// <summary>
    /// 认证管理器 - 重构版本
    /// 专注于认证业务逻辑，与新架构集成
    /// 遵循单一职责原则，简化职责范围
    /// </summary>
    public class AuthenticationManager
    {
        private static AuthenticationManager _instance;
        public static AuthenticationManager Instance => _instance ??= new AuthenticationManager();

        public static bool IsLaunchedFromGengDi => HorizonGameIniReader.TryRead()?.IsValid == true;

        /// <summary>
        /// 重置单例实例 - 在编辑器Stop/Play之间调用，防止事件订阅和状态残留
        /// </summary>
        public static void ResetInstance()
        {
            if (_instance != null)
            {
                // 先取消UIEventBus订阅，防止事件处理器累积
                _instance._eventBus?.UnsubscribeAll("AuthenticationManager");

                _instance.LoginResponseReceived = null;
                _instance.RegisterResponseReceived = null;
                _instance.AuthenticationStateChanged = null;
                _instance._loginTcs?.TrySetCanceled();
                _instance._loginTcs = null;
                _instance._isAuthenticating = false;
                _instance._autoLoginAttempted = false;
                _instance._authToken = "";
            }
            _instance = null;
        }

        public LiteDataContext.PassportInfo Passport { get; internal set; }

        public string AuthToken => _authToken;
        
        /// <summary>
        /// 游戏ID
        /// </summary>
        public uint GameId { get; set; } = 1;
        
        /// <summary>
        /// 区域ID
        /// </summary>
        public uint AreaId { get; set; } = 1;
        
        /// <summary>
        /// 服务器ID
        /// </summary>
        public uint ServerId { get; set; } = 1;
        
        /// <summary>
        /// 区域ID
        /// </summary>
        public uint ZoneId { get; set; } = 1;
        private string _authToken = "";

        // 核心管理器
        private UIStateManager _stateManager;
        private UIEventBus _eventBus;
        private ErrorHandler _errorHandler;
        private AnimationController _animationController;

        // 认证状态
        private bool _isAuthenticating = false;

        /// <summary>
        /// 自动登录单飞标志：进程生命周期内最多真正触发一次自动登录，避免登录页与控制器重复调用。
        /// </summary>
        private bool _autoLoginAttempted = false;

        /// <summary>
        /// 登录后续流程（FinalizeLoginAsync）最近一次开始执行的时间。
        /// 该流程会「发角色列表请求 + 切换场景」，被重复触发会导致重复请求与重复场景切换
        /// （日志特征：两次「用户会话已更新」、两次「准备查询角色列表」、两次 TransitionTo，
        ///  且场景被反复加载/卸载）。此处用短时间窗做重入保护。
        /// </summary>
        private DateTime _lastFinalizeLoginUtc = DateTime.MinValue;
        private static readonly TimeSpan FinalizeLoginReentryWindow = TimeSpan.FromSeconds(3);

        /// <summary>
        /// 「切换到角色选择场景」是否已受理（受理到切换完成之间为 true）。
        /// 登录收尾会在极短时间内多次触达切换入口，重复受理会堆积完成回调并触发多余的强制复位。
        /// </summary>
        private bool _ccTransitionPending = false;
        private string _currentUsername = "";
        private bool _rememberPassword = false;
        private TaskCompletionSource<LoginResponse> _loginTcs;

        /// <summary>
        /// 启动期登录页预填任务的单飞句柄：<see cref="AuthenticationUI"/> 与 <see cref="AuthenticationController"/>
        /// 都会在 OnStart 里请求一次，共享同一次数据库读取。
        /// </summary>
        private Task<AuthenticationResult> _prepareLoginTask;

        // 事件
        public event Action<LoginResponse> LoginResponseReceived;
        public event Action<RegisterResponse> RegisterResponseReceived;
        public event Action<bool> AuthenticationStateChanged;

        private AuthenticationManager()
        {
            InitializeManagers();
        }

        /// <summary>
        /// 初始化管理器
        /// </summary>
        private void InitializeManagers()
        {
            _stateManager = UIStateManager.Instance;
            _eventBus = UIEventBus.Instance;
            _errorHandler = ErrorHandler.Instance;
            _animationController = AnimationController.Instance;
            
            // 订阅事件
            _eventBus.Subscribe<ErrorOccurredEvent>(OnErrorOccurred, subscriberName: "AuthenticationManager");
            _eventBus.Subscribe<NetworkStateChangedEvent>(OnNetworkStateChanged, subscriberName: "AuthenticationManager");
        }

        public async Task<AuthenticationResult> LoginAsync(string username, string password, bool rememberPassword = false, bool autoLogin = false)
        {
            if (_isAuthenticating) 
                return new AuthenticationResult { IsSuccess = false, ErrorMessage = "正在进行认证操作" };
            
            if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password))
                return new AuthenticationResult { IsSuccess = false, ErrorMessage = "用户名和密码不能为空" };

            _isAuthenticating = true;
            _currentUsername = username;
            _rememberPassword = rememberPassword || autoLogin;
            
            try
            {
                await SetLoadingStateAsync("正在登录...");
                
                var loginResult = await GengDiAuthService.Instance.LoginAsync(username, password);
                
                if (!loginResult.IsSuccess)
                    return new AuthenticationResult { IsSuccess = false, ErrorMessage = loginResult.ErrorMessage ?? "用户名或密码错误" };

                var connectionError = await EnsureNetworkConnectionAsync();
                if (connectionError != null)
                    return connectionError;

                // 服务端已废弃 TCP TokenLoginRequest，改为 WebApi /Account/signin 直接返回 ImAuthToken。
                // 将 ImAuthToken 作为 AuthToken 使用，直接完成登录后续流程。
                var loginResponse = new LoginResponse
                {
                    IsSuccess = true,
                    PassportId = username,
                    UserId = loginResult.UserId,
                    AuthToken = loginResult.ImAuthToken ?? string.Empty,
                    SessionToken = loginResult.ImAuthToken ?? string.Empty,
                    AccountFlags = loginResult.AccountFlags,
                    Message = "WebApi 登录成功"
                };

                Passport = new LiteDataContext.PassportInfo
                {
                    PassportId = username,
                    Password = password,
                    UserId = loginResult.UserId,
                    IsCurrentPassport = true,
                    Token = loginResult.ImAuthToken ?? string.Empty,
                    RememberPassword = rememberPassword || autoLogin,
                    AutoLogin = autoLogin
                };

                // 无条件记录「最后一次登录」：SetPassport 只在落盘副本上加密，不改写 Passport 的明文密码。
                // 持久化失败只记日志，不阻断登录主流程。
                try
                {
                    await DatabaseManager.SetPassport(Passport);
                }
                catch (Exception persistEx)
                {
                    Debug.LogError($"[AuthenticationManager] 保存登录通行证失败: {persistEx.Message}");
                }

                await FinalizeLoginAsync(loginResponse);

                if (rememberPassword || autoLogin)
                    SaveLoginInfo(username, password);

                return new AuthenticationResult { IsSuccess = true };
            }
            catch (Exception ex)
            {
                _loginTcs = null;
                _errorHandler.HandleError(UIErrorType.Network, $"登录过程中发生错误: {ex.Message}", ex, "login_process");
                return new AuthenticationResult { IsSuccess = false, ErrorMessage = ex.Message };
            }
            finally
            {
                _isAuthenticating = false;
                await ClearLoadingStateAsync();
            }
        }

        /// <summary>
        /// 自动登录单飞入口：进程内首次调用且存在待自动登录的通行证时，才真正提交一次登录。
        /// <para>失败时清除本地自动登录标记，避免下次启动再用同一份失效凭据重试。</para>
        /// </summary>
        public async Task<AuthenticationResult> StartAutoLoginIfPendingAsync()
        {
            if (_autoLoginAttempted)
                return new AuthenticationResult { IsSuccess = false, ErrorMessage = "无自动登录任务" };

            var pending = Passport;
            if (pending == null
                || !pending.AutoLogin
                || string.IsNullOrEmpty(pending.PassportId)
                || string.IsNullOrEmpty(pending.Password))
                return new AuthenticationResult { IsSuccess = false, ErrorMessage = "无自动登录任务" };

            _autoLoginAttempted = true;

            var result = await LoginAsync(
                pending.PassportId,
                pending.Password,
                rememberPassword: true,
                autoLogin: true);

            if (!result.IsSuccess)
            {
                try
                {
                    await DatabaseManager.SetPassport(new LiteDataContext.PassportInfo
                    {
                        PassportId = pending.PassportId,
                        Password = pending.Password,
                        UserId = pending.UserId,
                        IsCurrentPassport = true,
                        Token = pending.Token,
                        RememberPassword = true,
                        AutoLogin = false
                    });
                }
                catch (Exception ex)
                {
                    Debug.LogError($"[AuthenticationManager] 自动登录失败后清除自动登录标记出错: {ex.Message}");
                }
            }

            return result;
        }

        /// <summary>
        /// 启动期只做「预填账号」，不再自动提交登录。
        /// <para>
        /// 客户端无法校验 ini / 本机存档里的 Token（也没有服务端签发的可校验会话）。以前拿它伪造一次
        /// "登录成功"会直接跳过登录页，进选角后所有请求才报 1007（2026-10-29 用户报「登录被跳过」）。
        /// 现在启动一定停在登录页：账号尽量预填，密码由玩家输入后走真实登录，成功才切选角。
        /// </para>
        /// </summary>
        public Task<AuthenticationResult> PrepareLoginPageAsync()
        {
            // 只共享「在飞」的那一次；已完成就不再复用，避免登出后重建登录场景时吃旧结果。
            if (_prepareLoginTask == null || _prepareLoginTask.IsCompleted)
                _prepareLoginTask = PrefillLoginAccountAsync();
            return _prepareLoginTask;
        }

        private async Task<AuthenticationResult> PrefillLoginAccountAsync()
        {
            try
            {
                var iniConfig = HorizonGameIniReader.TryRead();
                if (iniConfig != null && iniConfig.IsValid)
                {
                    Passport = new LiteDataContext.PassportInfo
                    {
                        PassportId = iniConfig.User.PassportId,
                        UserId = (ulong)iniConfig.User.UserId,
                        RememberPassword = false
                    };
                    Debug.Log($"[AuthenticationManager] 检测到 HorizonGame.ini，预填账号 {iniConfig.User.PassportId}；需要真实登录");
                }
                else
                {
                    var saved = await DatabaseManager.GetPassport();
                    if (saved != null)
                    {
                        Passport = saved;
                        Debug.Log($"[AuthenticationManager] 预填本机账号 {saved.PassportId}；需要真实登录");
                    }
                    else
                    {
                        Debug.Log("[AuthenticationManager] 没有可预填的账号，等待玩家输入");
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[AuthenticationManager] 预填登录账号失败: {ex.Message}");
            }

            return new AuthenticationResult { IsSuccess = false, ErrorMessage = "请登录后选择角色" };
        }

        /// <summary>
        /// 注册异步方法（重构版本，使用公共方法减少重复代码）
        /// </summary>
        public async Task<AuthenticationResult> RegisterAsync(string username, string password, string email, string phone, string verificationCode)
        {
            if (_isAuthenticating) 
                return new AuthenticationResult { IsSuccess = false, ErrorMessage = "正在进行认证操作" };
            
            if (string.IsNullOrEmpty(email) && string.IsNullOrEmpty(phone))
                return new AuthenticationResult { IsSuccess = false, ErrorMessage = "邮箱和手机号至少填写一个" };

            if (string.IsNullOrEmpty(verificationCode))
                return new AuthenticationResult { IsSuccess = false, ErrorMessage = "请输入验证码" };

            _isAuthenticating = true;
            
            try
            {
                await SetLoadingStateAsync("正在注册...");
                
                var connectionError = await EnsureNetworkConnectionAsync();
                if (connectionError != null)
                    return connectionError;
                
                var registerRequest = new RegisterRequest
                {
                    NickName = username,
                    Password = Base64Encode(password),
                    Email = email,
                    PhoneNumber = phone,
                    VerificationCode = verificationCode,
                    ClientVersion = "1.0.0",
                    PlatformId = "Windows",
                    DeviceId = System.Guid.NewGuid().ToString(),
                    RealName = "",
                    ID = ""
                };

                var messagePacket = CreateAuthMessagePacket(registerRequest, MessageType.RegisterRequest);
                var success = await HundunWorldGame.Instance.NetworkManager.SendMessageAsync(messagePacket);
                
                if (success)
                {
                    AuthenticationStateChanged?.Invoke(true);
                    return new AuthenticationResult { IsSuccess = true };
                }
                else
                {
                    return new AuthenticationResult { IsSuccess = false, ErrorMessage = "注册失败，请稍后重试" };
                }
            }
            catch (Exception ex)
            {
                _errorHandler.HandleError(UIErrorType.Network, $"注册过程中发生错误: {ex.Message}", ex, "register_process");
                return new AuthenticationResult { IsSuccess = false, ErrorMessage = ex.Message };
            }
            finally
            {
                _isAuthenticating = false;
                await ClearLoadingStateAsync();
            }
        }

        /// <summary>
        /// 登出异步方法
        /// </summary>
        public async Task<AuthenticationResult> LogoutAsync()
        {
            try
            {
                // 清除用户会话
                await _stateManager.UpdateUserSessionAsync(new UserSession
                {
                    
                    UserId = 0,
                    Username = "",
                    SessionToken = "",
                    LoginTime = DateTime.MinValue
                });

                AuthenticationStateChanged?.Invoke(false);
                return new AuthenticationResult { IsSuccess = true };
            }
            catch (Exception ex)
            {
                _errorHandler.HandleError(UIErrorType.System, $"登出过程中发生错误: {ex.Message}", ex, "logout_process");
                return new AuthenticationResult { IsSuccess = false, ErrorMessage = ex.Message };
            }
        }

        /// <summary>
        /// 发送验证码（重构版本，使用公共方法减少重复代码）
        /// </summary>
        public async Task<AuthenticationResult> SendVerificationCodeAsync(string email, string phone)
        {
            if (string.IsNullOrEmpty(email) && string.IsNullOrEmpty(phone))
                return new AuthenticationResult { IsSuccess = false, ErrorMessage = "请先填写手机号或邮箱" };

            try
            {
                var connectionError = await EnsureNetworkConnectionAsync();
                if (connectionError != null)
                    return connectionError;
                
                var verificationRequest = new VerificationCodeRequest
                {
                    Email = email,
                    PhoneNumber = phone,
                    Purpose = VerificationPurpose.Register,
                    ClientIP = "127.0.0.1"
                };
                
                var messagePacket = CreateAuthMessagePacket(verificationRequest, MessageType.VerificationCodeRequest);
                var success = await HundunWorldGame.Instance.NetworkManager.SendMessageAsync(messagePacket);
                
                if (success)
                {
                    Debug.Log("验证码请求已发送");
                    return new AuthenticationResult { IsSuccess = true, ErrorMessage = "验证码已发送，请查收" };
                }
                else
                {
                    return new AuthenticationResult { IsSuccess = false, ErrorMessage = "验证码发送失败，请稍后重试" };
                }
            }
            catch (Exception ex)
            {
                _errorHandler.HandleError(UIErrorType.Network, $"发送验证码失败: {ex.Message}", ex, "verification_code");
                return new AuthenticationResult { IsSuccess = false, ErrorMessage = ex.Message };
            }
        }

        public void NotifyLoginResponse(LoginResponse response)
        {
            _loginTcs?.TrySetResult(response);
            FlaxEngine.Debug.Log($"[AuthenticationManager] NotifyLoginResponse: IsSuccess={response.IsSuccess}, _loginTcs存在={_loginTcs != null}");
        }

        /// <summary>
        /// WebApi 登录/Token 登录成功后统一收尾：同步会话、查询角色列表、切换场景。
        /// 替代已废弃的 TCP TokenLoginResponse 处理路径。
        /// </summary>
        private async Task FinalizeLoginAsync(LoginResponse response)
        {
            ApplyAccountFlags(response);

            // 重入保护：本流程会「发角色列表请求 + 切换场景」，被重复触发会造成重复请求与
            // 重复场景切换（场景被反复加载/卸载）。此处按短时间窗拦截重复调用，并打印来源便于定位。
            var now = DateTime.UtcNow;
            var sinceLast = now - _lastFinalizeLoginUtc;
            if (sinceLast < FinalizeLoginReentryWindow)
            {
                FlaxEngine.Debug.LogWarning(
                    $"[AuthenticationManager] 登录后续流程在 {FinalizeLoginReentryWindow.TotalSeconds:0} 秒内被重复调用，跳过本次（距上次 {sinceLast.TotalMilliseconds:0}ms）；" +
                    // 只留单行来源方法名：整段引擎栈会让调试日志窗口的富文本解析死循环（见 NetManager 处注释）。
                    $"来源={new System.Diagnostics.StackTrace(1, false).GetFrame(0)?.GetMethod()?.Name}");
                return;
            }
            _lastFinalizeLoginUtc = now;

            FlaxEngine.Debug.Log($"[AuthenticationManager] 开始完成登录后续流程: UserId={response.UserId}, PassportId={response.PassportId}");

            // 同步到 NetworkManager（供心跳等后台任务使用）
            var networkManager = HundunWorldGame.Instance.NetworkManager;
            if (networkManager != null)
            {
                networkManager.GameId = GameId;
                networkManager.ZoneId = ZoneId;
                networkManager.ServerId = ServerId;
                networkManager.UserId = response.UserId;
                networkManager.AuthToken = response.AuthToken ?? "";
            }

            // 更新本地会话字段
            if (Passport != null)
                Passport.UserId = response.UserId;
            _authToken = response.AuthToken ?? "";

            // 触发登录响应事件（兼容旧订阅者）
            LoginResponseReceived?.Invoke(response);
            AuthenticationStateChanged?.Invoke(true);

            // 在 UI 线程继续：更新状态、查询角色、切换场景
            var tcs = new TaskCompletionSource<bool>();
            FlaxEngine.Scripting.InvokeOnUpdate(async () =>
            {
                try
                {
                    // 1. 更新用户会话状态
                    var stateManager = UIStateManager.Instance;
                    if (stateManager != null)
                    {
                        stateManager.HandleLoginSuccess(
                            response.PassportId,
                            response.UserId,
                            response.SessionToken ?? "",
                            response.AuthToken ?? ""
                        );
                        FlaxEngine.Debug.Log("[AuthenticationManager] 用户会话已更新");
                    }

                    // 2. 发送角色列表查询请求
                    FlaxEngine.Debug.Log("[AuthenticationManager] 准备查询角色列表...");
                    var characterListRequest = new CharacterListRequest
                    {
                        UserId = response.UserId,
                        ServerId = 1
                    };

                    var messagePacket = new HorizonMessagePacket
                    {
                        Header = new MessageHeader
                        {
                            MessageId = Guid.NewGuid().ToString(),
                            MessageType = MessageType.CharacterList,
                            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                            AuthToken = response.AuthToken ?? "",
                            GameId = 1,
                            ServerId = 1,
                            ZoneId = 1,
                            UserId = response.UserId,
                            MachineId = MachineIdentifier.GetMachineGuid()
                        },
                        ServiceType = ServiceType.Game,
                        Body = characterListRequest
                    };

                    // 发送角色列表查询请求（带重试机制，确保请求不会因瞬时状态问题静默丢失）
                    bool sendSuccess = false;
                    int maxRetries = 3;
                    for (int attempt = 1; attempt <= maxRetries; attempt++)
                    {
                        try
                        {
                            var nm = HundunWorldGame.Instance.NetworkManager;
                            if (nm == null)
                            {
                                FlaxEngine.Debug.LogError("[AuthenticationManager] NetworkManager 为空，无法发送角色列表请求");
                                break;
                            }

                            // 确保连接已就绪（ConnectAsync 返回 true 后连接状态可能还未刷新）
                            if (nm.GetConnectionStatus() != ConnectionStatus.Connected)
                            {
                                // ★ 必须**主动建连**，不能只等待（2026-09-20 修复「登录后角色列表恒为空」）：
                                //   重连管理器的 connectFunction **只做可达性探查、不建立真实 TCP 连接**
                                //   （见 NetworkManager 构造函数注释：为避免玩家未进游戏、服务端首包超时反复关闭
                                //   连接而陷入无限重连循环）。因此在登录路径上"等待连接就绪"永远等不到——
                                //   状态机会报 Connected（甚至打印"重连成功"）而 _client 始终为 null，
                                //   客户端日志特征：`[RaiseReconnectionSucceededSafely] _client 为空`。
                                //   登录属于**用户主动触发**的场景，正是 ConnectOnDemandAsync 的设计用途
                                //   （探查 → 真正 ConnectAsync → MarkConnected），故在重试中改用它主动建连。
                                FlaxEngine.Debug.Log($"[AuthenticationManager] 连接尚未就绪，主动建连后重试... (尝试 {attempt}/{maxRetries})");
                                var connectedNow = await nm.ConnectOnDemandAsync();
                                if (!connectedNow)
                                {
                                    // 建连未成功：再短等一下（可能并发的建连路径正在完成），仍失败则退避后重试
                                    var ready = await nm.WaitForConnectionAsync(3000);
                                    if (!ready)
                                    {
                                        FlaxEngine.Debug.LogWarning($"[AuthenticationManager] 建连与等待连接均失败 (尝试 {attempt}/{maxRetries})");
                                        if (attempt < maxRetries) { await Task.Delay(500); continue; }
                                        break;
                                    }
                                }
                            }

                            sendSuccess = await nm.SendMessageAsync(messagePacket);
                            if (sendSuccess)
                            {
                                FlaxEngine.Debug.Log($"[AuthenticationManager] 角色列表查询请求已发送 (尝试 {attempt}/{maxRetries})");
                                break;
                            }

                            FlaxEngine.Debug.LogWarning($"[AuthenticationManager] 发送角色列表请求返回 false (尝试 {attempt}/{maxRetries})");
                            if (attempt < maxRetries) { await Task.Delay(500); }
                        }
                        catch (Exception ex)
                        {
                            FlaxEngine.Debug.LogError($"[AuthenticationManager] 发送角色列表查询请求异常 (尝试 {attempt}/{maxRetries}): {ex.Message}");
                            if (attempt < maxRetries) { await Task.Delay(500); }
                        }
                    }

                    if (!sendSuccess)
                    {
                        FlaxEngine.Debug.LogError("[AuthenticationManager] 角色列表查询请求发送失败，已达到最大重试次数");
                        UIHelper.ShowError("获取角色列表失败，请检查网络后重新登录");
                    }

                    // 3. 切换到角色选择场景
                    // ★ 必须回到主线程执行：上方 await（ConnectOnDemandAsync / SendMessageAsync）
                    //   的续体运行在线程池线程，若 GameSceneManager 恰好在此处被首次创建，
                    //   就会在非主线程执行 SpawnActor —— Flax 禁止该操作
                    //   （日志："Editing scene hierarchy is only allowed on a main thread"），
                    //   结果是实例的 Actor.Scene 为 null、_rootScene 解析失败，
                    //   进而把 RootScene 当作普通子场景卸载，整条切换链路永久卡死。
                    //   这正是「角色列表已拿到但角色选择界面不显示」的根因。
                    FlaxEngine.Scripting.InvokeOnUpdate(StartCharacterSelectionTransition);
                }
                catch (Exception ex)
                {
                    FlaxEngine.Debug.LogException(ex);
                    FlaxEngine.Debug.LogError($"[AuthenticationManager] 完成登录后续流程时发生异常: {ex.Message}");
                }
                finally
                {
                    tcs.TrySetResult(true);
                }
            });

            await tcs.Task;
            FlaxEngine.Debug.Log($"[AuthenticationManager] 登录后续流程完成: {response.PassportId}");
        }

        /// <summary>
        /// 在主线程发起「切换到角色选择场景」。
        /// 内含残留切换状态兜底复位 + 一次重试，避免玩家因上一次未闭环的切换而永久卡在登录界面。
        /// </summary>
        private void StartCharacterSelectionTransition()
        {
            try
            {
                var sceneManager = GameSceneManager.GetOrCreate();
                if (sceneManager == null)
                {
                    FlaxEngine.Debug.LogError("[AuthenticationManager] GameSceneManager未初始化");
                    UIHelper.ShowError("系统错误，请重启游戏");
                    return;
                }

                // 登录收尾存在多条并发路径，本方法会在数百毫秒内被调用多次。
                // 每次都挂一个完成回调会让回调堆积（实测一次登录 6 次"场景切换完成"），
                // 因此这里做一次性受理：已受理过就直接返回，完成/失败时再解除。
                if (_ccTransitionPending)
                {
                    FlaxEngine.Debug.Log("[AuthenticationManager] 角色选择场景切换已受理，忽略重复请求");
                    return;
                }
                _ccTransitionPending = true;

                FlaxEngine.Debug.Log("[AuthenticationManager] 使用GameSceneManager切换场景");

                void OnTransitionCompleted(SceneType from, SceneType to)
                {
                    sceneManager.TransitionCompleted -= OnTransitionCompleted;
                    _ccTransitionPending = false;
                    FlaxEngine.Debug.Log($"[AuthenticationManager] 场景切换完成: {from} -> {to}");

                    var sm = UIStateManager.Instance;
                    if (sm != null && sm.CurrentScene != to)
                    {
                        sm.TransitionToScene(to, false);
                    }
                }

                sceneManager.TransitionCompleted += OnTransitionCompleted;

                if (sceneManager.TransitionTo(SceneType.CharacterSelection))
                {
                    FlaxEngine.Debug.Log("[AuthenticationManager] 场景切换已启动，等待加载完成");
                    return;
                }

                // 首次启动失败：通常是被上一次未闭环切换留下的残留状态拒绝。
                // 强制复位状态机后重试一次，避免玩家卡在登录界面。
                FlaxEngine.Debug.LogWarning("[AuthenticationManager] 场景切换启动失败，强制复位残留切换状态后重试一次");
                sceneManager.ForceResetTransition("登录后切换角色选择场景失败");

                if (sceneManager.TransitionTo(SceneType.CharacterSelection))
                {
                    FlaxEngine.Debug.Log("[AuthenticationManager] 复位后重试成功，场景切换已启动");
                    return;
                }

                sceneManager.TransitionCompleted -= OnTransitionCompleted;
                _ccTransitionPending = false;
                FlaxEngine.Debug.LogError("[AuthenticationManager] 场景切换启动失败（复位重试后仍失败）");
                UIHelper.ShowError("场景切换失败，请重试");
            }
            catch (Exception ex)
            {
                _ccTransitionPending = false;
                FlaxEngine.Debug.LogError($"[AuthenticationManager] 切换角色选择场景异常: {ex.Message}");
                UIHelper.ShowError("场景切换失败，请重试");
            }
        }

        /// <summary>
        /// 把登录响应里的账号能力位交给聊天客户端：只影响本地界面取舍（如隐藏管理入口），不参与鉴权。
        /// </summary>
        private static void ApplyAccountFlags(LoginResponse response)
        {
            try
            {
                HundunWorld.Game.Chat.ChatClient.Instance.SetAccountFlags(response?.AccountFlags ?? 0);
            }
            catch (Exception ex)
            {
                FlaxEngine.Debug.LogWarning($"[AuthenticationManager] 同步账号能力位失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 处理登录响应（主要由旧 TCP 登录路径调用；WebApi 登录路径使用 FinalizeLoginAsync）
        /// </summary>
        public async void HandleLoginResponse(LoginResponse response)
        {
            FlaxEngine.Debug.Log($"[AuthenticationManager] 开始处理登录响应: IsSuccess={response.IsSuccess}, Message={response.Message}");
            ApplyAccountFlags(response);
            try
            {
                if (response.IsSuccess)
                {
                    FlaxEngine.Debug.Log($"[AuthenticationManager] 登录成功: {response.PassportId}");
                    
                    // 同步 GameId/ZoneId/ServerId/UserId/AuthToken 到 NetworkManager（供心跳等后台任务使用）
                    var networkManager = HundunWorldGame.Instance.NetworkManager;
                    if (networkManager != null)
                    {
                        networkManager.GameId = GameId;
                        networkManager.ZoneId = ZoneId;
                        networkManager.ServerId = ServerId;
                        networkManager.UserId = response.UserId;
                        networkManager.AuthToken = response.AuthToken ?? "";
                    }
                    
                    // 更新本地会话字段
                    Passport.UserId = response.UserId;
                    _authToken = response.AuthToken ?? "";
                    
                    // 更新用户会话
                    var userSession = new UserSession
                    {
                        UserId = response.UserId,
                        Username = response.PassportId ?? _currentUsername,
                        SessionToken = response.SessionToken ?? "",
                        LoginTime = DateTime.Now
                    };
                    await _stateManager.UpdateUserSessionAsync(userSession);
                    
                    // 发布事件
                    await _eventBus.PublishAsync(new UserSessionChangedEvent
                    {
                        OldSession = null,
                        NewSession = userSession
                    });
                    
                    // 触发登录响应事件
                    FlaxEngine.Debug.Log($"[AuthenticationManager] 触发 LoginResponseReceived 事件，订阅者数量: {(LoginResponseReceived != null ? LoginResponseReceived.GetInvocationList().Length : 0)}");
                    LoginResponseReceived?.Invoke(response);
                    AuthenticationStateChanged?.Invoke(true);
                    
                    Debug.Log($"[AuthenticationManager] 登录成功处理完成: {response.PassportId}");
                }
                else
                {
                    // 处理登录失败
                    FlaxEngine.Debug.LogWarning($"[AuthenticationManager] 登录失败: {response.Message}");
                    _errorHandler.HandleError(UIErrorType.Authentication, response.Message ?? "登录失败", null, "login_response");
                    LoginResponseReceived?.Invoke(response);
                    AuthenticationStateChanged?.Invoke(false);
                }
            }
            catch (Exception ex)
            {
                FlaxEngine.Debug.LogError($"[AuthenticationManager] 处理登录响应时发生异常: {ex.Message}");
                FlaxEngine.Debug.LogError($"[AuthenticationManager] 异常堆栈: {ex.StackTrace}");
                _errorHandler.HandleError(UIErrorType.System, $"处理登录响应失败: {ex.Message}", ex, "login_response");
            }
        }

        /// <summary>
        /// 处理注册响应（注册成功后切换到登录界面并自动填充）
        /// </summary>
        public async void HandleRegisterResponse(RegisterResponse response)
        {
            try
            {
                if (response.IsSuccess)
                {
                    FlaxEngine.Debug.Log($"[HandleRegisterResponse] 注册成功，PassportId: {response.PassportId}");
                    
                    // 获取已保存的密码
                    string password = Passport?.Password ?? "";
                    
                    // 触发事件
                    RegisterResponseReceived?.Invoke(response);
                    AuthenticationStateChanged?.Invoke(true);
                    
                    // 发布成功事件
                    await _eventBus.PublishAsync(new ConfigurationChangedEvent
                    {
                        Key = "registration_status",
                        OldValue = false,
                        NewValue = true
                    });
                    
                    // 切换到登录界面并自动填充（通过UISwitchController）
                }
                else
                {
                    _errorHandler.HandleError(UIErrorType.Validation, response.ErrorMessage ?? "注册失败", null, "registration");
                    RegisterResponseReceived?.Invoke(response);
                }
            }
            catch (Exception ex)
            {
                FlaxEngine.Debug.LogError($"[HandleRegisterResponse] 处理注册响应异常: {ex.Message}");
                _errorHandler.HandleError(UIErrorType.System, $"处理注册响应失败: {ex.Message}", ex, "register_response");
            }
        }

        #region 辅助方法

        /// <summary>
        /// 保存登录信息
        /// </summary>
        private void SaveLoginInfo(string username, string password)
        {
            try
            {
                // 密码不再以明文 / Base64（等同明文）落盘：
                // 随机盐 + PBKDF2 派生密钥 + AES-GCM 加密，详见 LocalSecretProtector。
                var protectedPassword = LocalSecretProtector.Protect(password);
                
                // 保存到本地存储（使用DatabaseManager替代PlayerPrefs）
                DatabaseManager.SetConfig("SavedUsername", username, "Authentication");
                DatabaseManager.SetConfig("SavedPassword", protectedPassword, "Authentication");
                DatabaseManager.SetConfig("RememberPassword", true, "Authentication");
                
                Debug.Log("登录信息已加密保存");
            }
            catch (Exception ex)
            {
                Debug.LogError($"保存登录信息失败: {ex.Message}");
                // 即使保存失败也不影响登录流程
            }
        }

        /// <summary>
        /// 加载保存的登录信息
        /// </summary>
        public (string username, string password, bool remember) LoadSavedLoginInfo()
        {
            try
            {
                var remember = DatabaseManager.GetConfig("RememberPassword", "Authentication", false);
                if (remember)
                {
                    var username = DatabaseManager.GetConfig("SavedUsername", "Authentication", "");
                    var storedPassword = DatabaseManager.GetConfig("SavedPassword", "Authentication", "");
                    // 解密失败（换机器/存档损坏）会返回空串，界面表现为「请重新输入密码」
                    var password = LocalSecretProtector.UnprotectLegacyBase64(storedPassword);
                    
                    return (username, password, remember);
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"加载登录信息失败: {ex.Message}");
            }
            
            return ("", "", false);
        }

        /// <summary>
        /// 清除保存的登录信息
        /// </summary>
        public void ClearSavedLoginInfo()
        {
            try
            {
                DatabaseManager.SetConfig("SavedUsername", "", "Authentication");
                DatabaseManager.SetConfig("SavedPassword", "", "Authentication");
                DatabaseManager.SetConfig("RememberPassword", false, "Authentication");
                
                Debug.Log("已清除保存的登录信息");
            }
            catch (Exception ex)
            {
                Debug.LogError($"清除登录信息失败: {ex.Message}");
            }
        }

        /// <summary>
        /// Base64解码
        /// </summary>
        private string Base64Decode(string base64Text)
        {
            if (string.IsNullOrEmpty(base64Text)) return string.Empty;
            try
            {
                var bytes = System.Convert.FromBase64String(base64Text);
                return System.Text.Encoding.UTF8.GetString(bytes);
            }
            catch
            {
                return string.Empty;
            }
        }

        /// <summary>
        /// Base64编码
        /// </summary>
        private string Base64Encode(string plainText)
        {
            if (plainText == null) return string.Empty;
            var bytes = System.Text.Encoding.UTF8.GetBytes(plainText);
            return System.Convert.ToBase64String(bytes);
        }

        #endregion

        #region 公共辅助方法

        /// <summary>
        /// 确保网络连接已建立（提取公共方法，避免重复代码）
        /// </summary>
        /// <returns>连接结果</returns>
        private async Task<AuthenticationResult> EnsureNetworkConnectionAsync()
        {
            var networkManager = HundunWorldGame.Instance.NetworkManager;
            var connectionStatus = networkManager.GetConnectionStatus();
            
            if (connectionStatus == ConnectionStatus.Connected)
                return null;

            Debug.Log("网络未连接，尝试建立连接...");

            // [连接精简治理 spec 5.1.1] 经单连接协调器编排登录建连：
            // 返回 false 表示连接已在线被复用或另有路径在建连，直接复用/等待，不再发起第二次 TCP 建连。
            var coordinator = HundunWorldGame.Instance.ConnectionCoordinator;
            if (coordinator != null)
            {
                var acquired = await coordinator.RequestConnectAsync(ClientConnectionRequestKind.Login);
                if (!acquired)
                {
                    // 已由其他路径建连或连接已在线：等待连接就绪后复用。
                    if (networkManager.GetConnectionStatus() != ConnectionStatus.Connected)
                        await networkManager.WaitForConnectionAsync(5000);
                    return networkManager.GetConnectionStatus() == ConnectionStatus.Connected
                        ? null
                        : new AuthenticationResult { IsSuccess = false, ErrorMessage = "无法连接到游戏服务器，请检查网络连接" };
                }
                // 实际执行建连成功：调用方发送登录认证首包。
                if (networkManager.GetConnectionStatus() != ConnectionStatus.Connected)
                    await networkManager.WaitForConnectionAsync(3000);
                coordinator.MarkFirstPacketSent();
                return null;
            }

            var currentGateway = networkManager.GetCurrentGateway();
            if (currentGateway != null)
            {
                var connected = await networkManager.ConnectAsync(currentGateway.IP, currentGateway.Port);
                if (!connected)
                {
                    var waitSuccess = await networkManager.WaitForConnectionAsync(5000);
                    if (!waitSuccess)
                        return new AuthenticationResult { IsSuccess = false, ErrorMessage = "无法连接到游戏服务器，请检查网络连接" };
                }
                else
                {
                    // ConnectAsync 返回 true 后连接状态可能还未刷新到 Connected，
                    // 需等待状态就绪后再返回，避免后续 SendMessageAsync 因状态判断失败而拒绝发送
                    if (networkManager.GetConnectionStatus() != ConnectionStatus.Connected)
                        await networkManager.WaitForConnectionAsync(3000);
                }
                return null;
            }

            var config = NetworkConfigManager.LoadConfig();
            if (config.GatewayList.Count == 0)
                return new AuthenticationResult { IsSuccess = false, ErrorMessage = "未配置游戏服务器信息" };

            var gateway = config.GatewayList[0];
            var fallbackConnected = await networkManager.ConnectAsync(gateway.IP, gateway.Port);

            if (!fallbackConnected)
            {
                var waitSuccess = await networkManager.WaitForConnectionAsync(5000);
                if (!waitSuccess)
                    return new AuthenticationResult { IsSuccess = false, ErrorMessage = "无法连接到游戏服务器，请检查网络连接" };
            }
            else
            {
                // ConnectAsync 返回 true 后连接状态可能还未刷新到 Connected，
                // 需等待状态就绪后再返回，避免后续 SendMessageAsync 因状态判断失败而拒绝发送
                if (networkManager.GetConnectionStatus() != ConnectionStatus.Connected)
                    await networkManager.WaitForConnectionAsync(3000);
            }

            return null;
        }

        /// <summary>
        /// 设置加载状态（提取公共方法）
        /// </summary>
        private async Task SetLoadingStateAsync(string message)
        {
            var currentState = _stateManager.GetCurrentState();
            await _stateManager.UpdateCurrentSceneAsync(new SceneState
            {
                SceneType = currentState.CurrentScene,
                LoadTime = DateTime.Now,
                IsLoading = true,
                LoadingMessage = message
            });
        }

        /// <summary>
        /// 清除加载状态（提取公共方法）
        /// </summary>
        private async Task ClearLoadingStateAsync()
        {
            var currentState = _stateManager.GetCurrentState();
            await _stateManager.UpdateCurrentSceneAsync(new SceneState
            {
                SceneType = currentState.CurrentScene,
                LoadTime = DateTime.Now,
                IsLoading = false
            });
        }

        /// <summary>
        /// 创建认证消息包（提取公共方法）
        /// </summary>
        private HorizonMessagePacket CreateAuthMessagePacket<T>(T body, MessageType messageType) where T :MessageUnion
        {
            return new HorizonMessagePacket(body)
            {
                ServiceType = ServiceType.Account,
                Header = new MessageHeader
                {
                    MessageType = messageType,
                    GameId = GameId,
                    ZoneId = ZoneId,
                    ServerId = ServerId,
                    MachineId = MachineIdentifier.GetMachineGuid(),
                    Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                }
            };
        }

        #endregion

        #region 事件处理

        /// <summary>
        /// 错误事件处理
        /// </summary>
        private void OnErrorOccurred(ErrorOccurredEvent eventData)
        {
            Debug.LogError($"[AuthenticationManager] 错误发生: {eventData.ErrorMessage}");
        }

        /// <summary>
        /// 网络状态变更事件处理
        /// </summary>
        private void OnNetworkStateChanged(NetworkStateChangedEvent eventData)
        {
            Debug.Log($"[AuthenticationManager] 网络状态: {eventData.IsConnected}");
            
            if (!eventData.IsConnected && _isAuthenticating)
            {
                _errorHandler.HandleError(UIErrorType.Network, "网络连接断开", null, "network_disconnected");
            }
        }

        #endregion
    }

    /// <summary>
    /// 认证结果
    /// </summary>
    public class AuthenticationResult
    {
        public bool IsSuccess { get; set; }
        public string ErrorMessage { get; set; }
    }
}
