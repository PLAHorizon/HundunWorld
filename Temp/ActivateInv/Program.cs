using System.Text;
using Horizon.Game.Core.Sim.Server;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Orleans.Hosting;

Console.OutputEncoding = Encoding.UTF8;
var host = Host.CreateDefaultBuilder()
    .UseOrleansClient(client => client.UseLocalhostClustering(gatewayPort: 30000, serviceId: "BaseService", clusterId: "dev"))
    .Build();
await host.StartAsync();
var client = host.Services.GetRequiredService<IClusterClient>();
var key = GrainKeyMapper.ToInventoryKey(81);
var inv = client.GetGrain<IInventoryGrain>(key);
var snapshot = await inv.GetInventoryAsync();
Console.WriteLine($"Capacity={snapshot.Capacity} Items={snapshot.CurrentCount}");
foreach (var i in snapshot.Items.OrderBy(i => i.ItemId))
    Console.WriteLine($"id={i.ItemId} tpl={i.TemplateId} count={i.Count} name={i.Name}");
await host.StopAsync();
