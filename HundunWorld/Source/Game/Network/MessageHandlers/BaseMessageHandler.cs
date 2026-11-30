using FlaxEngine;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using HundunWorld.Game.Network;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace HundunWorld.Game.Network.Handlers
{
    /// <summary>
    /// 基础消息处理器
    /// </summary>
    public abstract class BaseMessageHandler : IMessageHandler
    {
        private readonly MessageType _messageType;
        public abstract List<MessageType> MessageTypes { get; }

        public abstract ServiceType ServiceType { get; }
        public BaseMessageHandler() { }
        protected BaseMessageHandler(MessageType messageType)
        {
            _messageType = messageType;
        }

        /// <summary>
        /// 是否能处理指定类型的消息。
        /// <para>
        /// 以 <see cref="MessageTypes"/> 为准，而不是构造函数传入的那一个类型：
        /// 同一个处理器经常要接收多种消息（好友处理器要收 Friend / FriendList / FriendOperation /
        /// FriendStatusUpdate / FriendRequestNotify，聊天处理器要收 Chat / ChatNotify 等），
        /// 旧实现只比对构造参数，导致注册表里按类型选中的处理器在第二道校验时被判定为"不处理"，
        /// 消息被静默丢弃——好友申请推送就是这样收不到的。
        /// </para>
        /// </summary>
        public virtual bool CanHandle(MessageType messageType)
        {
            var types = MessageTypes;
            if (types != null && types.Count > 0)
                return types.Contains(messageType);
            return messageType == _messageType;
        }

        public abstract Task HandleAsync(HorizonMessagePacket message);
        /// <summary>
        /// 验证消息
        /// </summary>
        public virtual bool ValidateMessage(HorizonMessagePacket message)
        {
            if (message == null)
            {
                FlaxEngine.Debug.LogError("Message is null");
                return false;
            }

            if (!MessageTypes.Contains(message.Header.MessageType))
            {
                Debug.LogError($"Invalid message type. Expected: [{string.Join(", ", MessageTypes)}], Actual: {message.Header.MessageType}");
                return false;
            }

            if (message.ServiceType != ServiceType)
            {
                Debug.LogError($"Invalid service type. Expected: {ServiceType}, Actual: {message.ServiceType}");
                return false;
            }

            return true;
        }
    }
}