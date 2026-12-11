using Game.Character.Attributes;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using HundunWorld.Game.Network.Handlers;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ManagedHundunWorld.Network.Handlers
{
    /// <summary>
    /// 进入游戏响应消息处理器
    /// 处理服务端返回的进入游戏响应
    /// </summary>
    public class EnterGameHandler : BaseMessageHandler
    {
        public override List<MessageType> MessageTypes => 
            new List<MessageType> { MessageType.EnterGame };

        public override ServiceType ServiceType => ServiceType.Game;

        public event Action<EnterGameResponse> EnterGameSuccess;
        public event Action<string> EnterGameFailed;
       
        public EnterGameHandler() : base(MessageType.EnterGame)
        {
        }

        public override async Task HandleAsync(HorizonMessagePacket message)
        {
            try
            {
                if (message.Body is EnterGameResponse response)
                {
                    FlaxEngine.Debug.Log($"收到进入游戏响应: Success={response.Success}, Message={response.Message}");
                    
                    // 安全地在 UI 线程执行更新
                    FlaxEngine.Scripting.InvokeOnUpdate(() => {
                        if (response.Success)
                        {
                            // 服务端在进场响应里下发角色级鉴权令牌（含 CharacterId），必须在这里替换登录令牌：
                            // 后续逐包鉴权（同步握手、聊天「系统」频道的 /gm 指令）都读 NetworkManager.AuthToken。
                            // 不替换的话网关看到的是 CharacterId=0 的登录令牌，GM 指令会被按
                            // "令牌缺少 PassportId/CharacterId" 静默吞没（客户端连回执都收不到）。
                            var tokenManager = HundunWorld.Game.HundunWorldGame.Instance?.NetworkManager;
                            if (tokenManager != null && !string.IsNullOrEmpty(response.AuthToken))
                            {
                                tokenManager.AuthToken = response.AuthToken;
                                FlaxEngine.Debug.Log("[EnterGameHandler] 已替换为角色级鉴权令牌（含 CharacterId）");
                            }

                            // 触发成功事件
                            EnterGameSuccess?.Invoke(response);

                            // 设置本地玩家 ID，使 SnapshotApplySystem 能区分本地玩家和远程玩家
                            var gameInstance = HundunWorld.Game.HundunWorldGame.Instance;
                            // 修复（角色无法真正移动）：将初始位置和地面对齐后的 Y 提升到外层作用域，
                            // 供后续握手包使用。
                            float initX = 0f, initY = 0f, initZ = 0f;
                            float groundAlignedY = 0f;
                            if (gameInstance != null && response.CharacterInfo != null)
                            {
                                gameInstance.SetPlayerId(response.CharacterInfo.CharacterId);
                                HundunWorld.Game.Network.MountClientService.Instance.RequestSnapshot();
                                FlaxEngine.Debug.Log($"[EnterGameHandler] 已设置本地玩家ID: {response.CharacterInfo.CharacterId}");

                                // 创建本地玩家 ECS 实体（服务端不发送本地玩家的 Spawn delta，由客户端自行创建）。
                                // 初始位置优先从 EnterGameResponse.CharacterInfo.Position 获取，否则默认 (0,0,0)。
                                var pos = response.CharacterInfo?.Position;
                                // 优先使用服务端持久化的上次真实位置（离线后回到上次所在点，而非固定起点）。
                                // 仅当没有有效持久化位置（新角色，服务端默认 (0,0,0)）或显式强制新手村
                                // （SpawnAtFlaxOrigin=true，用于测试/重置）时，才出生在
                                // 成都平原·新都斑竹园镇新手村（Flax 原点 + SpawnOffsetCm）。
                                // 竖直方向（Y）始终由下方 CreateLocalPlayerEntity 做地面对齐，
                                // 因此即便持久化高度是悬空值也不会半空出生。
                                bool hasSavedPosition = pos != null && (pos.X != 0f || pos.Y != 0f || pos.Z != 0f);
                                if (hasSavedPosition && !HundunWorld.Game.HundunWorldGame.SpawnAtFlaxOrigin)
                                {
                                    initX = pos.X;
                                    initY = pos.Y;
                                    initZ = pos.Z;
                                }
                                else
                                {
                                    // 成都平原·新都斑竹园镇新手村：区域中心（Flax 原点）+ 水平偏移
                                    initX = HundunWorld.Game.HundunWorldGame.SpawnOffsetCm;
                                    initZ = HundunWorld.Game.HundunWorldGame.SpawnOffsetCm;
                                }
                                // 修复（角色无法真正移动）：CreateLocalPlayerEntity 内部会做地面对齐，
                                // 返回地面对齐后的 Flax Y（上下）坐标。握手包必须使用此值，
                                // 确保服务端 RegisterEntityAsync 的初始位置与客户端 PredictedTransformComponent 一致，
                                // 避免首帧 drift 超阈值触发 Correction 风暴。
                                float groundAlignedYLocal = gameInstance.CreateLocalPlayerEntity(response.CharacterInfo.CharacterId, initX, initY, initZ);
                                groundAlignedY = groundAlignedYLocal;
                                FlaxEngine.Debug.Log($"[EnterGameHandler] 已创建本地玩家 ECS 实体: CharacterId={response.CharacterInfo.CharacterId}, Pos=({initX},{initY},{initZ}), GroundAlignedY={groundAlignedY:F3}");

                                // 缓存本地玩家 Actor 创建请求，待场景切换到 GameWorld 完成后再创建。
                                // 若在场景切换前创建，Actor 会被旧场景卸载时销毁。
                                gameInstance.RequestCreateLocalPlayerActor(response.CharacterInfo.CharacterId, initX, initY, initZ);

                                // 回填角色属性组件（供主UI与角色属性页绑定使用）。
                                // 注意：RequestCreateLocalPlayerActor 可能为异步（场景切换中），LocalPlayerActor 可能尚未创建，
                                // ApplyLocalPlayerAttributes 会处理两种情况：已创建则立即回填，未创建则缓存待 Actor 创建后回填。
                                try
                                {
                                    if (response?.CharacterInfo != null)
                                    {
                                        var nickname = response.CharacterInfo.CharacterName;
                                        var level = response.CharacterInfo.Level;
                                        var stage = DeriveStageFromLevel(level);
                                        gameInstance.ApplyLocalPlayerAttributes(nickname, level, stage);
                                        FlaxEngine.Debug.Log($"[EnterGameHandler] 已请求回填角色属性: Nickname={nickname}, Level={level}, Stage={stage}");
                                    }
                                    else
                                    {
                                        FlaxEngine.Debug.LogWarning("[EnterGameHandler] 回填失败: response.CharacterInfo 为 null");
                                    }
                                }
                                catch (Exception ex)
                                {
                                    FlaxEngine.Debug.LogError($"[EnterGameHandler] 回填角色属性失败: {ex.Message}");
                                }
                            }

                            FlaxEngine.Debug.Log($"角色 [{response.CharacterInfo?.CharacterName}] 成功进入游戏世界");

                            // 属性加点随 CharacterInfo 一并下发（服务端权威）。此处只缓存快照：
                            // 本地玩家 Actor 通常还没随场景创建出来，灌进组件由 MainUIManager 在玩家就绪时补做。
                            if (response.CharacterInfo != null)
                            {
                                HundunWorld.Game.Services.AttributeAllocationService.Instance
                                    .ApplyFromCharacterInfo(response.CharacterInfo.Allocation, response.CharacterInfo.Level);
                            }
                            
                            // 更新 UIStateManager 的选中角色信息
                            var stateManager = HundunWorld.Game.UI.UIStateManager.Instance;
                            if (stateManager != null)
                            {
                                // [修复] 使用 SetSelectedCharacter() 更新选中角色并触发 SelectedCharacterChanged 事件，
                                // 而非直接修改 UIState 副本（副本修改不会更新 _selectedCharacter 字段，也不触发事件），
                                // 导致 GameMainUI 无法收到通知更新角色名字。
                                stateManager.SetSelectedCharacter(response.CharacterInfo);

                                // 场景切换由 CharacterManager.EnterGameAsync 或 CharacterSelectionUI 降级路径统一负责，
                                // 此处不再调用 TransitionToScene，避免与 GameSceneManager.TransitionTo 职责重叠。
                                FlaxEngine.Debug.Log("已更新 UI 选中角色信息");
                            }
                            
                            // 发送同步握手包（握手完成后才能发送 InputPacket）
                            var networkManager = HundunWorld.Game.HundunWorldGame.Instance?.NetworkManager;
                            if (networkManager != null && response.CharacterInfo != null)
                            {
                                // 修复（角色无法真正移动）：使用地面对齐后的 Y 坐标发送握手，
                                // 确保服务端初始位置与客户端一致。
                                _ = networkManager.SendSyncHandshakeAsync(
                                    response.CharacterInfo.CharacterId,
                                    initX,
                                    groundAlignedY,
                                    initZ);
                                FlaxEngine.Debug.Log($"[EnterGameHandler] 已发起同步握手: CharacterId={response.CharacterInfo.CharacterId}, Pos=({initX},{groundAlignedY},{initZ})");
                            }
                            else
                            {
                                FlaxEngine.Debug.LogWarning("[EnterGameHandler] 无法发送同步握手：NetworkManager或CharacterInfo为空");
                            }
                            
                            // 显示成功提示
                            HundunWorld.Game.UI.UIHelper.ShowSuccess("欢迎进入游戏世界！");
                        }
                        else
                        {
                            // 触发失败事件
                            EnterGameFailed?.Invoke(response.Message ?? "进入游戏失败");
                            
                            // 显示错误提示
                            FlaxEngine.Debug.LogWarning($"进入游戏失败: {response.Message}");
                            HundunWorld.Game.UI.UIHelper.ShowError(response.Message ?? "进入游戏失败，请稍后重试");

                            // 入口已作废：撤销本地兜底并退回角色选择，避免停在"空壳角色"的玩法世界里。
                            HundunWorld.Game.HundunWorldGame.Instance?.NotifyEnterWorldRejected(
                                response.Message ?? "进入游戏失败");
                        }
                    });
                }
                else
                {
                    FlaxEngine.Debug.LogError($"收到无效的进入游戏响应消息，Body类型: {message.Body?.GetType().Name ?? "null"}");
                    
                    FlaxEngine.Scripting.InvokeOnUpdate(() => {
                        EnterGameFailed?.Invoke("收到无效的进入游戏响应");
                    });
                }
            }
            catch (Exception ex)
            {
                FlaxEngine.Debug.LogException(ex);
                FlaxEngine.Debug.LogError($"处理进入游戏消息时发生异常: {ex.Message}");
                
                FlaxEngine.Scripting.InvokeOnUpdate(() => {
                    EnterGameFailed?.Invoke($"系统异常: {ex.Message}");
                });
            }

            await Task.CompletedTask;
        }

        /// <summary>
        /// 根据角色等级推算成长阶段。
        /// 规则：Level 1-49 → 武侠(Wuxia)，Level 50-149 → 仙侠(Xianxia)，Level 150+ → 玄幻(Xuanhuan)。
        /// 服务端协议暂无 Stage 字段，客户端按 Level 推算。
        /// </summary>
        /// <param name="level">角色等级</param>
        /// <returns>对应的成长阶段枚举</returns>
        private static CharacterStage DeriveStageFromLevel(int level)
        {
            if (level < 50)
                return CharacterStage.Wuxia;
            if (level < 150)
                return CharacterStage.Xianxia;
            return CharacterStage.Xuanhuan;
        }
    }
}
