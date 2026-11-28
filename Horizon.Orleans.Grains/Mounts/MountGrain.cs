using Horizon.Core.Abstract;
using Horizon.Entities;
using Horizon.Game.Message.Network;
using Horizon.Model.GameModel;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Logging;
using Orleans;
using Orleans.Runtime;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace Horizon.Orleans.Grains.Mounts
{
    public sealed class MountGrain : Grain, IMountGrain
    {
        private readonly ILogger<MountGrain> _logger;
        private readonly IDataContext<GameEntityContext, MountTemplateEntity, int> _templates;
        private readonly IDataContext<GameEntityContext, MountRosterEntity, long> _rosters;

        public MountGrain(
            ILogger<MountGrain> logger,
            IDataContext<GameEntityContext, MountTemplateEntity, int> templates,
            IDataContext<GameEntityContext, MountRosterEntity, long> rosters)
        {
            _logger = logger;
            _templates = templates;
            _rosters = rosters;
        }

        public async Task<MountSyncMessage> ExecuteAsync(MountOperation operation, int mountTemplateId = 0, string appearanceId = "", long requestId = 0)
        {
            var owner = this.GetPrimaryKeyLong();
            var response = Receipt(owner, operation);
            response.RequestId = requestId;
            if (owner <= 0 || operation is not (MountOperation.Snapshot or MountOperation.Ride or MountOperation.Dismount or MountOperation.SelectAppearance))
                return Reject(response, "坐骑请求无效");

            try
            {
                var catalog = await LoadCatalogAsync();
                var roster = await LoadOrCreateRosterAsync(owner, catalog);
                var owned = ParseOwned(roster.OwnedTemplateIdsCsv);
                var selected = ParseSelected(roster.SelectedAppearancesJson);
                var previousActiveTemplateId = roster.ActiveTemplateId;
                var previousSelectedAppearancesJson = roster.SelectedAppearancesJson;
                var previousRevision = roster.Revision;
                // 只有“原本有正在乘骑的坐骑，但该坐骑已不在名下”才需要清理；
                // 新建名册的 ActiveTemplateId=0 属于合法空态，不该白涨一个修订号。
                bool changed = roster.ActiveTemplateId != 0 && !owned.Contains(roster.ActiveTemplateId);
                if (changed) roster.ActiveTemplateId = 0;

                if (operation == MountOperation.Ride)
                {
                    if (!catalog.TryGetValue(mountTemplateId, out var mount) || !mount.IsValid)
                        return Reject(response, "坐骑不存在", catalog, roster, owned, selected);
                    if (!owned.Contains(mountTemplateId))
                        return Reject(response, "尚未获得这匹坐骑", catalog, roster, owned, selected);
                    if (roster.ActiveTemplateId != mountTemplateId)
                    {
                        roster.ActiveTemplateId = mountTemplateId;
                        changed = true;
                    }
                }
                else if (operation == MountOperation.Dismount)
                {
                    if (roster.ActiveTemplateId != 0)
                    {
                        roster.ActiveTemplateId = 0;
                        changed = true;
                    }
                }
                else if (operation == MountOperation.SelectAppearance)
                {
                    if (!owned.Contains(mountTemplateId) || !catalog.TryGetValue(mountTemplateId, out var mount))
                        return Reject(response, "只能为已获得的坐骑选择外观", catalog, roster, owned, selected);
                    var appearances = ParseAppearances(mount.AppearancesJson);
                    if (appearanceId.Length == 0 || !appearances.Any(a => a.Id == appearanceId))
                        return Reject(response, "外观不属于该坐骑", catalog, roster, owned, selected);
                    if (!selected.TryGetValue(mountTemplateId, out var current) || current != appearanceId)
                    {
                        selected[mountTemplateId] = appearanceId;
                        roster.SelectedAppearancesJson = JsonSerializer.Serialize(selected);
                        changed = true;
                    }
                }

                if (changed)
                {
                    roster.Revision = checked(roster.Revision + 1);
                    if (!await _rosters.UpdateAsync(roster, owner))
                    {
                        roster.ActiveTemplateId = previousActiveTemplateId;
                        roster.SelectedAppearancesJson = previousSelectedAppearancesJson;
                        roster.Revision = previousRevision;
                        selected = ParseSelected(previousSelectedAppearancesJson);
                        return Reject(response, "坐骑状态写入失败", catalog, roster, owned, selected);
                    }
                }

                response = Receipt(owner, operation, catalog, roster, owned, selected);
                response.RequestId = requestId;
                response.Success = true;
                response.Message = operation switch
                {
                    MountOperation.Ride => "乘骑成功",
                    MountOperation.Dismount => "已收回坐骑",
                    MountOperation.SelectAppearance => "外观已切换",
                    _ => "坐骑快照已同步",
                };
                return response;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "MountGrain {Owner} 执行 {Operation} 失败", owner, operation);
                response.Success = false;
                response.Message = "坐骑服务暂时不可用";
                return response;
            }
        }

        private async Task<Dictionary<int, MountTemplateEntity>> LoadCatalogAsync()
        {
            var rows = await _templates.QueryAsync(x => x.IsValid);
            return rows
                .Where(x => x.Enabled)
                .GroupBy(x => x.Id)
                .ToDictionary(g => g.Key, g => g.First());
        }

        private async Task<MountRosterEntity> LoadOrCreateRosterAsync(long owner, Dictionary<int, MountTemplateEntity> catalog)
        {
            var roster = await _rosters.QueryFirstOrDefaultAsync(x => x.OwnerCharacterId == owner);
            if (roster != null) return roster;

            var starters = catalog.Values.Where(x => x.StarterGrant).Select(x => x.Id).OrderBy(x => x).ToList();
            roster = new MountRosterEntity
            {
                Id = owner,
                OwnerCharacterId = owner,
                OwnedTemplateIdsCsv = string.Join(',', starters),
                Revision = 1,
                IsValid = true,
            };
            await _rosters.AddAsync(roster);
            return roster;
        }

        private static MountSyncMessage Receipt(
            long owner,
            MountOperation operation,
            Dictionary<int, MountTemplateEntity>? catalog = null,
            MountRosterEntity? roster = null,
            HashSet<int>? owned = null,
            Dictionary<int, string>? selected = null)
        {
            var response = new MountSyncMessage
            {
                CharacterId = (ulong)owner,
                Operation = operation,
                MountTemplateId = 0,
                Success = false,
            };
            if (catalog == null || roster == null) return response;

            owned ??= ParseOwned(roster.OwnedTemplateIdsCsv);
            selected ??= ParseSelected(roster.SelectedAppearancesJson);
            var mounts = catalog.Values.OrderBy(x => x.SortOrder).ThenBy(x => x.Id).Select(template =>
            {
                var appearances = ParseAppearances(template.AppearancesJson);
                var defaultAppearance = appearances.FirstOrDefault() ?? new MountAppearanceData { Id = "default", Name = "原色" };
                var appearanceId = selected.TryGetValue(template.Id, out var chosen) && appearances.Any(a => a.Id == chosen)
                    ? chosen : defaultAppearance.Id;
                return new MountEntryData
                {
                    TemplateId = template.Id,
                    Name = template.Name,
                    Grade = template.Grade,
                    Category = template.Category,
                    Level = template.Level,
                    MaxLevel = template.MaxLevel,
                    SpeedBonusBps = Math.Clamp(template.SpeedBonusBps, 0, 10000),
                    HealthBonusBps = template.HealthBonusBps,
                    EvasionBonus = template.EvasionBonus,
                    CanFly = template.CanFly,
                    Owned = owned.Contains(template.Id),
                    Active = template.Id == roster.ActiveTemplateId,
                    Lore = template.Lore,
                    Acquisition = template.Acquisition,
                    SkillName = template.SkillName,
                    SkillDescription = template.SkillDescription,
                    AppearanceId = appearanceId,
                    Appearances = appearances.Count == 0 ? new List<MountAppearanceData> { defaultAppearance } : appearances,
                };
            }).ToList();

            var active = mounts.FirstOrDefault(x => x.Active);
            response.Snapshot = new MountSnapshotData
            {
                Revision = roster.Revision,
                OwnedCount = mounts.Count(x => x.Owned),
                ActiveMountTemplateId = active?.TemplateId ?? 0,
                ActiveMountName = active?.Name ?? string.Empty,
                SpeedBonusBps = active?.SpeedBonusBps ?? 0,
                Mounts = mounts,
            };
            return response;
        }

        private static MountSyncMessage Reject(
            MountSyncMessage response,
            string message,
            Dictionary<int, MountTemplateEntity>? catalog = null,
            MountRosterEntity? roster = null,
            HashSet<int>? owned = null,
            Dictionary<int, string>? selected = null)
        {
            var snapshot = Receipt((long)response.CharacterId, response.Operation, catalog, roster, owned, selected).Snapshot;
            response.Snapshot = snapshot;
            response.Message = message;
            return response;
        }

        private static HashSet<int> ParseOwned(string csv) => csv
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => int.TryParse(x, out var id) ? id : 0)
            .Where(x => x > 0)
            .ToHashSet();

        private static Dictionary<int, string> ParseSelected(string json)
        {
            try
            {
                return JsonSerializer.Deserialize<Dictionary<int, string>>(json) ?? new Dictionary<int, string>();
            }
            catch (JsonException)
            {
                return new Dictionary<int, string>();
            }
        }

        private static List<MountAppearanceData> ParseAppearances(string json)
        {
            try
            {
                return JsonSerializer.Deserialize<List<MountAppearanceData>>(json) ?? new List<MountAppearanceData>();
            }
            catch (JsonException)
            {
                return new List<MountAppearanceData>();
            }
        }
    }
}
