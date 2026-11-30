using FlaxEngine;
using Game.Database;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using HundunWorld.Game.Network;
using HundunWorld.Game.Network.Handlers;
using HundunWorld.Game.UI;
using HundunWorld.Game.UI.Authentication;
using HundunWorld.Game.UI.Character;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using static Game.Database.LiteDataContext;

namespace ManagedHundunWorld.Network.Handlers
{
    /// <summary>
    /// 登录响应消息处理器
    /// </summary>
    public class LoginResponseHandler : BaseMessageHandler
    {
        public override List<MessageType> MessageTypes => new List<MessageType> { MessageType.LoginResponse, MessageType.TokenLoginResponse, MessageType.Logout };

        public override ServiceType ServiceType => ServiceType.Account;

        public event Action<LoginResponse> LoginSuccess;
        public event Action<string> LoginFailed;

        public LoginResponseHandler() : base(MessageType.LoginResponse)
        {
        }

        public override async Task HandleAsync(HorizonMessagePacket message)
        {
            // 服务端下发"通行证已退回登录界面"（同通行证任一角色登出时通知其它客户端）：
            // 只有**非响应包**才是通知；客户端自己发 Logout 的回执同样带 Logout 头，
            // 把它误当通知会再触发一次回登录（重复清理/清会话）。
            if (message.Header.MessageType == MessageType.Logout && !message.Header.IsResponse)
            {
                FlaxEngine.Debug.LogWarning("[LoginResponseHandler] 收到服务端登出通知，退回登录界面");
                Scripting.InvokeOnUpdate(() =>
                {
                    // notifyServer=true：本客户端也要把自己的角色下线（服务端不会替别的会话销毁角色）。
                    HundunWorld.Game.HundunWorldGame.Instance?.ReturnToLoginScreen("账号已退出登录，请重新登录", notifyServer: true);
                });
                return;
            }

            if (message.Body is LoginResponse loginResponse)
            {
                // 会话失效通知（非响应包）：安全退出世界回登录，避免旧会话继续跑导致 AccessViolation。
                if (!loginResponse.IsSuccess && loginResponse.Code == LoginResponse.SessionInvalidatedCode
                    && !message.Header.IsResponse)
                {
                    FlaxEngine.Debug.LogWarning($"[LoginResponseHandler] 通行证会话结束：{loginResponse.Message}");
                    Scripting.InvokeOnUpdate(() =>
                    {
                        HundunWorld.Game.HundunWorldGame.Instance?.ReturnToLoginScreen(
                            string.IsNullOrEmpty(loginResponse.Message) ? "账号会话已失效，请重新登录" : loginResponse.Message,
                            notifyServer: true);
                    });
                    return;
                }

                if (loginResponse.IsSuccess)
                {
                    FlaxEngine.Debug.Log($"登录成功: UserId={loginResponse.UserId}, PassportId={loginResponse.PassportId}");
                    
                    // 触发登录成功事件
                    LoginSuccess?.Invoke(loginResponse);
                    
                    // 保存会话信息
                    await DatabaseManager.SetPassport(new PassportInfo
                    {
                        PassportId = loginResponse.PassportId,
                        UserId = loginResponse.UserId,
                        IsCurrentPassport = true,
                        Password = AuthenticationManager.Instance.Passport.Password,
                        Token = loginResponse.SessionToken,
                        RememberPassword = AuthenticationManager.Instance.Passport.RememberPassword
                    });
                    
                    // 安全地在 UI 线程执行
                    Scripting.InvokeOnUpdate(() => {
                        // 调用AuthenticationManager处理登录响应（必须在UI线程执行）
                        AuthenticationManager.Instance.HandleLoginResponse(loginResponse);
                        try
                        {
                            // 1. 更新用户会话状态
                            var stateManager = UIStateManager.Instance;
                            if (stateManager != null)
                            {
                                stateManager.HandleLoginSuccess(
                                    loginResponse.PassportId,
                                    loginResponse.UserId,
                                    loginResponse.SessionToken,
                                    loginResponse.AuthToken ?? ""
                                );
                                FlaxEngine.Debug.Log("[LoginResponseHandler] 用户会话已更新");
                            }
                            
                            // 2. 发送角色列表查询请求
                            FlaxEngine.Debug.Log("[LoginResponseHandler] 准备查询角色列表...");
                            var characterListRequest = new CharacterListRequest
                            {
                                UserId = loginResponse.UserId,
                                ServerId = 1 // 默认服务器ID
                            };

                            var messagePacket = new HorizonMessagePacket
                            {
                                Header = new MessageHeader
                                {
                                    MessageId = Guid.NewGuid().ToString(),
                                    MessageType = MessageType.CharacterList,
                                    Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                                    AuthToken = loginResponse.AuthToken ?? "",
                                    GameId = 1,
                                    ServerId = 1,
                                    ZoneId = 1,
                                    UserId = loginResponse.UserId,
                                    MachineId = MachineIdentifier.GetMachineGuid()
                                },
                                ServiceType = ServiceType.Game,
                                Body = characterListRequest
                            };

                            _ = Task.Run(async () =>
                            {
                                try
                                {
                                    await HundunWorld.Game.HundunWorldGame.Instance.NetworkManager.SendMessageAsync(messagePacket);
                                    FlaxEngine.Debug.Log("[LoginResponseHandler] 角色列表查询请求已发送");
                                }
                                catch (Exception ex)
                                {
                                    FlaxEngine.Debug.LogError($"[LoginResponseHandler] 发送角色列表查询请求失败: {ex.Message}");
                                    FlaxEngine.Scripting.InvokeOnUpdate(() =>
                                    {
                                        UIHelper.ShowError("获取角色列表失败，请重试");
                                    });
                                }
                            });
                            
                            // 3. 使用GameSceneManager切换到角色选择场景
                            var sceneManager = GameSceneManager.GetOrCreate();
                            if (sceneManager != null)
                            {
                                FlaxEngine.Debug.Log("[LoginResponseHandler] 使用GameSceneManager切换场景");
                                
                                // 订阅场景切换完成事件，在场景加载完成后同步状态
                                void OnTransitionCompleted(SceneType from, SceneType to)
                                {
                                    sceneManager.TransitionCompleted -= OnTransitionCompleted;
                                    
                                    FlaxEngine.Debug.Log($"[LoginResponseHandler] 场景切换完成: {from} -> {to}");
                                    
                                    // 同步UIStateManager的场景状态（仅在状态不一致时）
                                    var sm = UIStateManager.Instance;
                                    if (sm != null && sm.CurrentScene != to)
                                    {
                                        sm.TransitionToScene(to, false);
                                    }
                                }
                                
                                sceneManager.TransitionCompleted += OnTransitionCompleted;
                                
                                if (!sceneManager.TransitionTo(SceneType.CharacterSelection))
                                {
                                    sceneManager.TransitionCompleted -= OnTransitionCompleted;
                                    FlaxEngine.Debug.LogError("[LoginResponseHandler] 场景切换启动失败");
                                    UIHelper.ShowError("场景切换失败，请重试");
                                }
                                else
                                {
                                    FlaxEngine.Debug.Log("[LoginResponseHandler] 场景切换已启动，等待加载完成");
                                }
                            }
                            else
                            {
                                FlaxEngine.Debug.LogError("[LoginResponseHandler] GameSceneManager未初始化");
                                UIHelper.ShowError("系统错误，请重启游戏");
                            }
                        }
                        catch (Exception ex)
                        {
                            FlaxEngine.Debug.LogException(ex);
                            FlaxEngine.Debug.LogError($"[LoginResponseHandler] 处理登录成功响应时发生异常: {ex.Message}");
                        }
                    });
                }
                else
                {
                    FlaxEngine.Debug.LogWarning($"登录失败: {loginResponse.Message}");
                    
                    Scripting.InvokeOnUpdate(() => {
                        // 调用AuthenticationManager处理登录失败响应，触发LoginResponseReceived事件以更新UI
                        AuthenticationManager.Instance.HandleLoginResponse(loginResponse);
                        
                        var stateManager = UIStateManager.Instance;
                        if (stateManager != null)
                        {
                            stateManager.SetError(loginResponse.Message);
                        }
                        var confirmDialog = UIHelper.CreateConfirmDialog("登录", loginResponse.Message, () => { }, false);
                    });
                    
                    LoginFailed?.Invoke(loginResponse.Message);
                }
            }
            else if (message.Body is TokenLoginResponse tokenLoginResponse)
            {
                 loginResponse = new LoginResponse
                {
                    IsSuccess = tokenLoginResponse.IsSuccess,
                    PassportId = tokenLoginResponse.PassportId,
                    UserId = tokenLoginResponse.UserId,
                    SessionToken = tokenLoginResponse.SessionToken,
                    AuthToken = tokenLoginResponse.AuthToken,
                    Message = tokenLoginResponse.Message ?? (tokenLoginResponse.IsSuccess ? "Token登录成功" : "Token登录失败")
                };

                AuthenticationManager.Instance.NotifyLoginResponse(loginResponse);

                if (tokenLoginResponse.IsSuccess)
                {
                    FlaxEngine.Debug.Log($"Token登录成功: UserId={tokenLoginResponse.UserId}, PassportId={tokenLoginResponse.PassportId}");
                    
                    LoginSuccess?.Invoke(loginResponse);
                    
                    await DatabaseManager.SetPassport(new PassportInfo
                    {
                        PassportId = tokenLoginResponse.PassportId,
                        UserId = tokenLoginResponse.UserId,
                        IsCurrentPassport = true,
                        Password = AuthenticationManager.Instance.Passport?.Password ?? "",
                        Token = tokenLoginResponse.SessionToken,
                        RememberPassword = AuthenticationManager.Instance.Passport?.RememberPassword ?? true
                    });
                    
                    Scripting.InvokeOnUpdate(() => {
                        AuthenticationManager.Instance.HandleLoginResponse(loginResponse);
                        
                        try
                        {
                            var stateManager = UIStateManager.Instance;
                            if (stateManager != null)
                            {
                                stateManager.HandleLoginSuccess(
                                    tokenLoginResponse.PassportId,
                                    tokenLoginResponse.UserId,
                                    tokenLoginResponse.SessionToken,
                                    tokenLoginResponse.AuthToken
                                );
                                FlaxEngine.Debug.Log("[LoginResponseHandler] Token登录用户会话已更新");
                            }
                            
                            FlaxEngine.Debug.Log("[LoginResponseHandler] 准备查询角色列表...");
                            var characterListRequest = new CharacterListRequest
                            {
                                UserId = tokenLoginResponse.UserId,
                                ServerId = 1
                            };

                            var messagePacket = new HorizonMessagePacket
                            {
                                Header = new MessageHeader
                                {
                                    MessageId = Guid.NewGuid().ToString(),
                                    MessageType = MessageType.CharacterList,
                                    Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                                    AuthToken = tokenLoginResponse.AuthToken ?? "",
                                    GameId = 1,
                                    ServerId = 1,
                                    ZoneId = 1,
                                    UserId = tokenLoginResponse.UserId,
                                    MachineId = MachineIdentifier.GetMachineGuid()
                                },
                                ServiceType = ServiceType.Game,
                                Body = characterListRequest
                            };

                            _ = Task.Run(async () =>
                            {
                                try
                                {
                                    await HundunWorld.Game.HundunWorldGame.Instance.NetworkManager.SendMessageAsync(messagePacket);
                                    FlaxEngine.Debug.Log("[LoginResponseHandler] 角色列表查询请求已发送");
                                }
                                catch (Exception ex)
                                {
                                    FlaxEngine.Debug.LogError($"[LoginResponseHandler] 发送角色列表查询请求失败: {ex.Message}");
                                    FlaxEngine.Scripting.InvokeOnUpdate(() =>
                                    {
                                        UIHelper.ShowError("获取角色列表失败，请重试");
                                    });
                                }
                            });
                            
                            var sceneManager = GameSceneManager.GetOrCreate();
                            if (sceneManager != null)
                            {
                                FlaxEngine.Debug.Log("[LoginResponseHandler] 使用GameSceneManager切换场景");
                                
                                void OnTransitionCompleted(SceneType from, SceneType to)
                                {
                                    sceneManager.TransitionCompleted -= OnTransitionCompleted;
                                    FlaxEngine.Debug.Log($"[LoginResponseHandler] 场景切换完成: {from} -> {to}");
                                    var sm = UIStateManager.Instance;
                                    if (sm != null && sm.CurrentScene != to)
                                    {
                                        sm.TransitionToScene(to, false);
                                    }
                                }
                                
                                sceneManager.TransitionCompleted += OnTransitionCompleted;
                                
                                if (!sceneManager.TransitionTo(SceneType.CharacterSelection))
                                {
                                    sceneManager.TransitionCompleted -= OnTransitionCompleted;
                                    FlaxEngine.Debug.LogError("[LoginResponseHandler] 场景切换启动失败");
                                    UIHelper.ShowError("场景切换失败，请重试");
                                }
                                else
                                {
                                    FlaxEngine.Debug.Log("[LoginResponseHandler] 场景切换已启动，等待加载完成");
                                }
                            }
                            else
                            {
                                FlaxEngine.Debug.LogError("[LoginResponseHandler] GameSceneManager未初始化");
                                UIHelper.ShowError("系统错误，请重启游戏");
                            }
                        }
                        catch (Exception ex)
                        {
                            FlaxEngine.Debug.LogException(ex);
                            FlaxEngine.Debug.LogError($"[LoginResponseHandler] 处理Token登录成功响应时发生异常: {ex.Message}");
                        }
                    });
                }
                else
                {
                    FlaxEngine.Debug.LogWarning($"Token登录失败: {tokenLoginResponse.Message}");
                    
                    Scripting.InvokeOnUpdate(() => {
                        AuthenticationManager.Instance.HandleLoginResponse(new LoginResponse
                        {
                            IsSuccess = false,
                            Message = tokenLoginResponse.Message ?? "Token登录失败，请重新登录"
                        });
                        
                        var stateManager = UIStateManager.Instance;
                        if (stateManager != null)
                        {
                            stateManager.SetError(tokenLoginResponse.Message);
                        }
                    });
                    
                    LoginFailed?.Invoke(tokenLoginResponse.Message);
                }
            }
            else
            {
                FlaxEngine.Debug.LogError("收到无效的登录响应消息");
                LoginFailed?.Invoke("收到无效的登录响应消息");
            }

            await Task.CompletedTask;
        }
    }
}
