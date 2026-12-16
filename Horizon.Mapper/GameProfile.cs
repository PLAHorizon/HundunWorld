using AutoMapper;
using Horizon.Game.Message;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Model;
using Horizon.Model.Article;
using Horizon.Model.GameModel;
using Horizon.Share.Dtos.Articles;
using Horizon.Share.Dtos.Games;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace Horizon.Mapper
{
    public class GameProfile : Profile
    {
        public GameProfile()
        {
            // 角色相关映射
            CreateMap<CreateCharacterRequest, CharacterEntity>()
                .ForMember(dest => dest.Id, opt => opt.Ignore()) // ID由数据库生成
                .ForMember(dest => dest.CreateTime, opt => opt.Ignore()) // 在业务逻辑中设置
                .ForMember(dest => dest.LastLoginTime, opt => opt.MapFrom(src => DateTime.UtcNow))
                .ForMember(dest => dest.IsValid, opt => opt.MapFrom(src => true))
                .ForMember(dest => dest.IsDeleted, opt => opt.MapFrom(src => false))
                .ForMember(dest => dest.Profession, opt => opt.MapFrom(src => (int)src.Profession))
                .ForMember(dest => dest.HairModel, opt => opt.MapFrom(src => src.Appearance.HairModel))
                .ForMember(dest => dest.HairColor, opt => opt.MapFrom(src => src.Appearance.HairColor))
                .ForMember(dest => dest.FaceModel, opt => opt.MapFrom(src => src.Appearance.FaceModel))
                .ForMember(dest => dest.SkinColor, opt => opt.MapFrom(src => src.Appearance.SkinColor))
                .ForMember(dest => dest.EyeColor, opt => opt.MapFrom(src => src.Appearance.EyeColor))
                // 体型档位从建号请求落到角色表（该性别内 0=甲 / 1=乙瘦）。
                .ForMember(dest => dest.BodyShape, opt => opt.MapFrom(src => src.BodyShape));

            CreateMap<CharacterEntity, CharacterInfo>()
                .BeforeMap((c1, c2) => c2.CharacterId = (ulong)c1.Id)
                .ForMember(dest => dest.CurrentHealth, opt => opt.MapFrom(src => src.Health))
                .ForMember(dest => dest.Position, opt => opt.MapFrom(src => new Position 
                { 
                    X = src.PositionX, 
                    Y = src.PositionY, 
                    Z = src.PositionZ 
                }))
                .ForMember(dest => dest.Appearance, opt => opt.MapFrom(src => new AppearanceInfo
                {
                    HairModel = src.HairModel,
                    HairColor = src.HairColor,
                    FaceModel = src.FaceModel,
                    SkinColor = src.SkinColor,
                    EyeColor = src.EyeColor,
                    Clothing = 0 // 默认值
                }))
                .ForMember(dest => dest.Profession, opt => opt.MapFrom(src => (Profession)src.Profession))
                // 体型档位随角色列表下发：客户端据此选身体网格，不再读本机 bodyshape.json。
                .ForMember(dest => dest.BodyShape, opt => opt.MapFrom(src => src.BodyShape))
                .ForMember(dest => dest.LastLoginTime, opt => opt.MapFrom(src => src.LastLoginTime.HasValue ? src.LastLoginTime.Value : DateTime.MinValue))
                // 库里存的是原始 blob，目标是负载对象：按名自动匹配会因为类型不同而抛 Missing type map，必须显式组装。
                // 口径与 CharacterGrain.GetAppearanceAsync 的 SQL 补水一致；blob 为空表示从未自定义过，留 null 让客户端回落模板默认脸。
                .ForMember(dest => dest.MetaHumanLook, opt => opt.MapFrom(src =>
                    src.MetaHumanLook == null || src.MetaHumanLook.Length == 0
                        ? null
                        : new MetaHumanLookPayload
                        {
                            TemplateId = src.MetaHumanTemplateId ?? "",
                            Blob = src.MetaHumanLook,
                            BlobChecksum = unchecked((uint)(src.MetaHumanChecksum ?? 0)),
                            Published = src.MetaHumanPublished,
                        }));

            // 服务器相关映射
            CreateMap<ServerEntity, ServerInfo>()
                .ForMember(dest => dest.Status, opt => opt.MapFrom(src => src.IsValid ? 1 : 0));

            // 用户相关映射
            CreateMap<UserEntity, CharacterInfo>()
                .ForMember(dest => dest.CharacterId, opt => opt.MapFrom(src => (ulong)src.Id))
                .ForMember(dest => dest.CharacterName, opt => opt.MapFrom(src => src.AccountName))
                .ForMember(dest => dest.Level, opt => opt.MapFrom(src => 1)) // 默认等级
                .ForMember(dest => dest.LastLoginTime, opt => opt.MapFrom(src => src.LastLoginTime.HasValue ? src.LastLoginTime.Value : DateTime.MinValue));

            // 游戏查询相关映射
            CreateMap<GameQueryDto, CharacterEntity>()
                .ForMember(dest => dest.UserId, opt => opt.MapFrom(src => src.GameUserId))
                .ForMember(dest => dest.GameId, opt => opt.MapFrom(src => src.GameId));

            // 位置信息映射已通过其他方式处理
            // 注意: 元组映射不能用于表达式树，已移除

            // 外观信息映射
            CreateMap<AppearanceInfo, CharacterEntity>()
                .ForMember(dest => dest.HairModel, opt => opt.MapFrom(src => src.HairModel))
                .ForMember(dest => dest.HairColor, opt => opt.MapFrom(src => src.HairColor))
                .ForMember(dest => dest.FaceModel, opt => opt.MapFrom(src => src.FaceModel))
                .ForMember(dest => dest.SkinColor, opt => opt.MapFrom(src => src.SkinColor))
                .ForMember(dest => dest.EyeColor, opt => opt.MapFrom(src => src.EyeColor));

            //CreateMap<EquipmentAttachAttribut, EquipmnetSlotDto>();
        }
    }
}
