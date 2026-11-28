using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Horizon.Game.Core.Map;
using Horizon.Game.Message;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Logging;

namespace Horizon.Game.Core.Handlers
{
    /// <summary>
    /// 玩家自建地图标记的读写处理器（三种操作同一个消息类型，回执恒为全量列表）。
    /// <para>
    /// 存储落在 Redis（<see cref="IMapMarkerStore"/>）：角色维度、永久保存、无 TTL。
    /// 这里只做三件事：认包/认身份、调存储、把权威列表原样回给客户端。
    /// 标记是纯客户端表现数据，不经过 Grain、不参与权威模拟——权威模拟那一侧（DS/ZoneShard）
    /// 完全感知不到它，这也正是它能"随时改、随时删"的原因。
    /// </para>
    /// </summary>
    public class MapMarkerHandler : MessageHandlerBase
    {
        /// <summary>
        /// 标记存储（Redis）。可为 null：<c>UseDS</c>/Redis 未配置时容器里可能没有，
        /// 此时如实回"标记服务不可用"，而不是假装成功（客户端会一直显示旧数据）。
        /// </summary>
        private readonly IMapMarkerStore? _store;

        public MapMarkerHandler(
            ILogger<MessageHandlerBase> logger,
            IClusterClient clusterClient,
            HorizonMessageAdapter adapter,
            IMapMarkerStore? store = null) : base(logger, clusterClient, adapter)
        {
            _store = store;
        }

        public override List<MessageType> MessageTypes { get; } = new List<MessageType>
        {
            MessageType.MapMarkerSync,
        };

        public override ServiceType ServiceType => ServiceType.Game;

        public override async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> RouteHandlerAsync(HorizonMessagePacket message)
        {
            if (message.Body is not MapMarkerSyncMessage request || request.CharacterId == 0)
            {
                return (false, CreateHorizonMessage(new ErrorMessage
                {
                    ErrorCode = 400,
                    Message = "无效的地图标记请求",
                }));
            }

            // 身份校验与 PlayerSettingsHandler 同一条判据：包体自报的角色必须与连接上记的一致。
            if (message.Header.CharacterId != 0 && message.Header.CharacterId != request.CharacterId)
            {
                return (true, CreateHorizonMessage(Fail(request, "角色身份不匹配")));
            }

            if (_store == null)
            {
                Logger.LogWarning("地图标记请求被拒：IMapMarkerStore 未注册（Redis 存储不可用）。CharacterId={CharacterId}",
                    request.CharacterId);
                return (true, CreateHorizonMessage(Fail(request, "标记服务暂不可用，请稍后重试")));
            }

            var characterId = (long)request.CharacterId;
            var response = new MapMarkerSyncMessage
            {
                CharacterId = request.CharacterId,
                Op = request.Op,
                Success = true,
            };

            try
            {
                switch (request.Op)
                {
                    case MapMarkerOp.Snapshot:
                        break;

                    case MapMarkerOp.Upsert:
                        {
                            if (request.Marker == null)
                            {
                                return (true, CreateHorizonMessage(Fail(request, "标记内容为空")));
                            }

                            var write = await _store.UpsertAsync(characterId, ToRecord(request.Marker));
                            if (!write.Success || write.Marker == null)
                            {
                                return (true, CreateHorizonMessage(Fail(request, write.Error ?? "标记保存失败")));
                            }

                            Logger.LogInformation(
                                "地图标记已保存。CharacterId={CharacterId}, MarkerId={MarkerId}, Name={Name}, Pos=({X:F1},{Y:F1},{Z:F1})",
                                characterId, write.Marker.MarkerId, write.Marker.Name,
                                write.Marker.X, write.Marker.Y, write.Marker.Z);
                            break;
                        }

                    case MapMarkerOp.Delete:
                        {
                            if (!await _store.DeleteAsync(characterId, request.MarkerId))
                            {
                                return (true, CreateHorizonMessage(Fail(request, "标记删除失败，请稍后重试")));
                            }

                            Logger.LogInformation("地图标记已删除。CharacterId={CharacterId}, MarkerId={MarkerId}",
                                characterId, request.MarkerId);
                            break;
                        }

                    default:
                        return (true, CreateHorizonMessage(Fail(request, "未知的标记操作")));
                }

                // 三种操作都回全量列表：客户端"以服务端为真相"，不需要本地增量合并。
                var markers = await _store.GetMarkersAsync(characterId);
                foreach (var marker in markers)
                {
                    response.Markers.Add(ToDto(marker));
                }

                return (true, CreateHorizonMessage(response));
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "地图标记处理失败。CharacterId={CharacterId}, Op={Op}", characterId, request.Op);
                return (true, CreateHorizonMessage(Fail(request, "标记同步失败，请稍后重试")));
            }
        }

        /// <summary>失败回执：带上请求里已经知道的那部分上下文，客户端据此定位是哪个操作失败。</summary>
        private static MapMarkerSyncMessage Fail(MapMarkerSyncMessage request, string reason) => new()
        {
            CharacterId = request.CharacterId,
            Op = request.Op,
            Success = false,
            Message = reason,
        };

        private static MapMarkerRecord ToRecord(CharacterMapMarker dto) => new(
            dto.MarkerId ?? string.Empty,
            dto.Name ?? string.Empty,
            dto.Description ?? string.Empty,
            dto.RegionId,
            dto.X,
            dto.Y,
            dto.Z,
            dto.Yaw,
            0);

        private static CharacterMapMarker ToDto(MapMarkerRecord record) => new()
        {
            MarkerId = record.MarkerId,
            Name = record.Name,
            Description = record.Description ?? string.Empty,
            RegionId = record.RegionId,
            X = record.X,
            Y = record.Y,
            Z = record.Z,
            Yaw = record.Yaw,
            UpdatedAtTicks = record.UpdatedAtTicks,
        };
    }
}
