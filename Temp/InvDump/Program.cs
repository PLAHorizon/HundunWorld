using System.Text;
using Horizon.Game.Message.Network;
using MemoryPack;

Console.OutputEncoding = Encoding.UTF8;
var bytes = File.ReadAllBytes(args[0]);
var state = MemoryPackSerializer.Deserialize<InventoryState>(bytes);
Console.WriteLine($"Capacity={state!.Capacity} NextItemId={state.NextItemId} EquipVersion={state.EquipVersion} Items={state.Items.Count} Equipped={state.EquippedItems.Count}");
foreach (var kv in state.Items.OrderBy(k => k.Key))
{
    var i = kv.Value;
    Console.WriteLine($"id={kv.Key} tpl={i.TemplateId} count={i.Count} q={i.Quality} type={i.ItemType} bound={i.IsBound} name={i.Name} lvl={i.ItemLevel} set={i.SetId} ench={i.EnhanceLevel}");
}
foreach (var kv in state.EquippedItems)
{
    state.EquippedItemDetails.TryGetValue(kv.Key, out var d);
    Console.WriteLine($"SLOT {kv.Key} -> id={kv.Value} tpl={d?.TemplateId} count={d?.Count} name={d?.Name}");
}
