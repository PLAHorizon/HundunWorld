using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Horizon.Orleans.Interface.World;
using Horizon.QuestCli;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Orleans;
using Orleans.Configuration;
using StackExchange.Redis;

namespace Horizon.MonsterCli;

/// <summary>运行期刷怪点（GM 常驻 / PCG 生态群落），只读展示给编辑器。</summary>
public sealed class RuntimeSpawnRow
{
    public int MonsterId { get; set; }
    public string Source { get; set; } = string.Empty;
    public int SpawnPointId { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public bool Enabled { get; set; }
    public int MaxAlive { get; set; }
    public int Level { get; set; }
    public string Note { get; set; } = string.Empty;
}

/// <summary>读取 PCG 生物群落系统实时生效的刷怪锚点（Orleans 集群中的 PcgRegionDocGrain）。</summary>
public static class RuntimeSpawnReader
{
    public static (List<RuntimeSpawnRow> Rows, string Note) ReadPcgAnchors()
    {
        var rows = new List<RuntimeSpawnRow>();
        try
        {
            var redis = ConnectionConfig.RedisCandidates().Select(c => c.ConnectionString).FirstOrDefault();
            if (string.IsNullOrWhiteSpace(redis))
                return (rows, "未找到 Orleans Redis 连接串，跳过 PCG 群落刷怪点。");

            var task = ReadPcgAnchorsAsync(redis!);
            if (!task.Wait(TimeSpan.FromMilliseconds(2500)))
                return (rows, "连接 Orleans 集群超时，跳过 PCG 群落刷怪点（GM 点仍已读取）。");
            var (result, note) = task.Result;
            return (result, note);
        }
        catch (Exception ex)
        {
            return (rows, "读取 PCG 群落刷怪点失败（已跳过）：" + ex.GetBaseException().Message);
        }
    }

    private static async Task<(List<RuntimeSpawnRow> Rows, string Note)> ReadPcgAnchorsAsync(string redis)
    {
        var rows = new List<RuntimeSpawnRow>();
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.None);
        builder.UseOrleansClient(client =>
        {
            client.UseRedisClustering(o => o.ConfigurationOptions = ConfigurationOptions.Parse(redis));
            client.Configure<ClusterOptions>(o =>
            {
                o.ClusterId = Environment.GetEnvironmentVariable("HORIZON_ORLEANS_CLUSTER_ID") ?? "dev";
                o.ServiceId = Environment.GetEnvironmentVariable("HORIZON_ORLEANS_SERVICE_ID") ?? "BaseService";
            });
        });

        using var host = builder.Build();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(2000));
        await host.StartAsync(cts.Token).ConfigureAwait(false);
        try
        {
            var client = host.Services.GetRequiredService<IClusterClient>();
            var manifest = await client.GetGrain<IPcgWorldIndexGrain>(0L).GetManifestAsync().ConfigureAwait(false);
            var entries = manifest?.Regions ?? Array.Empty<PcgRegionIndexEntry>();
            foreach (var entry in entries)
            {
                if (entry == null || entry.RegionId <= 0) continue;
                var ecology = await client.GetGrain<IPcgRegionDocGrain>(entry.RegionId)
                    .GetEcologyAsync().ConfigureAwait(false);
                if (ecology?.Anchors == null) continue;
                foreach (var anchor in ecology.Anchors)
                {
                    if (anchor == null || !anchor.Mapped || anchor.TemplateId <= 0) continue;
                    rows.Add(new RuntimeSpawnRow
                    {
                        MonsterId = anchor.TemplateId,
                        Source = "pcg",
                        SpawnPointId = 0,
                        X = anchor.WorldX,
                        Y = anchor.WorldY,
                        Z = anchor.WorldZ,
                        Enabled = true,
                        MaxAlive = 1,
                        Level = 0,
                        Note = "PCG区域 " + ecology.RegionId + " 群落 " + anchor.Biome,
                    });
                }
            }
            return (rows, rows.Count > 0 ? $"已读取 PCG 群落刷怪锚点 {rows.Count} 个。" : "PCG 群落当前没有可用的刷怪锚点。");
        }
        finally
        {
            await host.StopAsync().ConfigureAwait(false);
        }
    }
}
