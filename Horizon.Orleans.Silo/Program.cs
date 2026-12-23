using AutoMapper;
using Horizon.Core;
using Horizon.Core.Abstract;
using Horizon.Core.Options;
using Horizon.Entities;
using Horizon.Strategy.Storage.Redis;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Orleans.Core;
using Orleans.Configuration;
using Orleans.Hosting;
using Orleans.Serialization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading.Tasks;
using System.Threading;
using Horizon.Game.Message;
using Horizon.Orleans.Interface;
using Horizon.Orleans.Silo.Configuration;
using Horizon.Orleans.Silo.Extensions;
using Horizon.Orleans.Silo.Diagnostics;
using Horizon.Orleans.Silo.Services;
using Horizon.Orleans.Silo.Filters;
using ClientConnectionOptions = Horizon.Orleans.Silo.Services.ClientConnectionOptions;
using Horizon.Orleans.Silo.Tasks;
using Horizon.Game.Message.Network;
using Horizon.IM.Message.Network;
using Horizon.Orleans.Silo.Monitoring;
using Horizon.Core.Monitoring;
using Horizon.Orleans.Grains;
using Horizon.Orleans.Grains.Payment;
using Horizon.IoT.MQTT;
using StackExchange.Redis;

namespace Horizon.Orleans.Silo
{
    class Program
    {
        private static ILogger<Program>? _logger;
        private static IConfiguration? _config;
        private static DatabaseOptions? _database;
        private static HorizonTimeoutConfiguration? _timeoutConfig;

        /// <summary>
        /// 解析支付宝密钥：支持 "base64:..." 前缀（PEM 多行经 base64 单行存储，防 .env 按行解析损坏），否则原样返回。
        /// </summary>
        private static string DecodeKey(string value)
        {
            if (!string.IsNullOrEmpty(value) && value.StartsWith("base64:", StringComparison.Ordinal))
            {
                try
                {
                    return System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(value.Substring("base64:".Length)));
                }
                catch (FormatException)
                {
                    // base64 解码失败时退回原始值，后续由 SDK 签名阶段报出明确错误
                    return value;
                }
            }
            return value;
        }

        public static async Task<int> Main(string[] args)
        {
            try
            {                // Configure logging first
                using var loggerFactory = LoggerFactory.Create(builder =>
                    builder.AddConsole().SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Information));
                _logger = loggerFactory.CreateLogger<Program>();

                _logger.LogInformation("混沌世界Orleans Silo正在启动...");                // Load configuration
                _config = await SiloStartupExtension.GetConfiguration();
                if (_config == null)
                {
                    _logger.LogError("加载配置失败");
                    return 1;
                }

                // Load timeout configuration
                _timeoutConfig = HorizonTimeoutConfigurationExtensions.CreateFromConfiguration(_config);
                _logger.LogInformation("Horizon Orleans超时配置已加载");

                Log.LogConfig();

                // Start the silo
                var host = await StartSilo();
                if (host == null)
                {
                    if (IsEfDesignTimeInvocation())
                    {
                        _logger.LogInformation("检测到 EF 设计时启动探测，已跳过 Orleans Silo 运行时启动。");
                        return 0;
                    }

                    _logger.LogError("Silo主机启动失败");
                    return 1;
                }

                _logger.LogInformation("混沌世界Orleans Silo启动成功");
                _logger.LogInformation("按Ctrl+C可优雅地关闭服务器...");

                // Wait for cancellation
                var cancellationToken = new CancellationTokenSource();
                Console.CancelKeyPress += (sender, e) =>
                {
                    e.Cancel = true;
                    cancellationToken.Cancel();
                    _logger.LogInformation("正在请求关闭服务器...");
                };

                await Task.Delay(-1, cancellationToken.Token);

                _logger.LogInformation("正在停止Orleans Silo...");
                await host.StopAsync();
                _logger.LogInformation("Orleans Silo已成功停止");

                return 0;
            }
            catch (OperationCanceledException)
            {
                _logger?.LogInformation("Orleans Silo关闭完成");
                return 0;
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Orleans Silo运行过程中发生致命错误");
                return 1;
            }
        }
        private static async Task<IHost?> StartSilo()
        {
            try
            {
                var startTime = DateTime.Now;

                // 强制加载所有 grain 实现程序集，确保 Orleans 10 运行时在构建 Silo 主机之前
                // 能扫描到 [assembly: Orleans.ApplicationPart] 标记并发现所有 grain 实现。
                // .NET 默认按需加载程序集，若不强制加载，GetGrain<T> 会报 "Could not find an implementation"。
                _ = typeof(Horizon.Orleans.Grains.World.ZoneShardGrain).Assembly;
                _ = typeof(Horizon.Orleans.Grains.CharacterGrain).Assembly;
                _ = typeof(Horizon.Orleans.Grains.PassportGrain).Assembly;

                _logger?.LogInformation("正在配置Orleans Silo...");

                var oco = _config?.GetSection("ClusteringSiloOptions").Get<OrleansClusteringDbOptions>();
                var sql = oco?.SqlServer;
                _database = _config?.GetSection("DatabaseOptions").Get<DatabaseOptions>();
                
                // 调试：检查数据库配置是否加载成功
                if (_database == null)
                {
                    _logger?.LogWarning("从配置文件加载DatabaseOptions失败，请检查appsettings.json结构。");
                }
                else
                {
                    _logger?.LogInformation("DatabaseOptions加载成功");
                    LogDatabaseConfiguration(_database);
                }

                // 并行获取可用端口，减少启动时间
                var portTasks = new[]
                {
                    Task.Run(() => SiloStartupExtension.GetAvailablePort(11111, 11119)),
                    Task.Run(() => SiloStartupExtension.GetAvailablePort(30000, 30009)),
                    Task.Run(() => SiloStartupExtension.GetAvailablePort(8880, 8889))
                };
                
                var ports = await Task.WhenAll(portTasks);
                var siloPort = ports[0];
                var gatewayPort = ports[1];
                var healthCheckPort = ports[2];

                _logger?.LogInformation("端口配置完成 - Silo端口: {SiloPort}, 网关端口: {GatewayPort}, 健康检查端口: {HealthCheckPort}",
                    siloPort, gatewayPort, healthCheckPort);
                    
                var builder = Host.CreateDefaultBuilder()
                    .ConfigureAppConfiguration((context, config) =>
                    {
                        // Host 默认只读 appsettings.json 原文，不会展开 ${VAR} 占位符；
                        // 这里把已解析占位符的 _config 叠加到宿主配置最上层，确保各 HostedService / 工厂
                        // 读取的 context.Configuration 拿到真实值（否则 Redis 等连接串会保留 ${...} 字面量）。
                        if (_config != null)
                            config.AddConfiguration(_config);
                    })
                    .UseOrleans(siloBuilder =>
                    {
                        ConfigureOrleansCluster(siloBuilder, sql, oco, siloPort, gatewayPort);
                        ConfigureOrleansStorage(siloBuilder, sql);
                        ConfigureOrleansServices(siloBuilder, healthCheckPort);
                        
                        // 应用启动优化
                        siloBuilder.ApplyStartupOptimizations();

                        // 应用Horizon超时配置
                        if (_timeoutConfig != null)
                        {
                            siloBuilder.ApplyHorizonTimeoutConfiguration(_timeoutConfig);
                            siloBuilder.ValidateAndLogTimeoutConfiguration(_timeoutConfig, _logger!);
                            
                            var advertisedIP = IPAddress.Loopback;
                            if (oco != null && !string.IsNullOrEmpty(oco.OrleansSiloHost) &&
                                oco.OrleansSiloHost != "localhost")
                            {
                                // 容错：ORLEANS_SILO_HOST 环境变量缺失时，EnvironmentPlaceholderResolver
                                // 会保留 "${ORLEANS_SILO_HOST}" 字面量（而非替换为空），导致 IPAddress.TryParse
                                // 失败并误报"不是有效的 IP 地址"。此处兜底直接从环境变量解析占位符。
                                var siloHost = oco.OrleansSiloHost;
                                if (siloHost.StartsWith("${", StringComparison.Ordinal) &&
                                    siloHost.EndsWith("}", StringComparison.Ordinal))
                                {
                                    var varName = siloHost.Substring(2, siloHost.Length - 3);
                                    var envValue = Environment.GetEnvironmentVariable(varName);
                                    if (string.IsNullOrWhiteSpace(envValue))
                                    {
                                        _logger?.LogInformation(
                                            "环境变量 {VarName} 未设置（配置值为占位符 {Placeholder}），Silo 广播地址回退使用 IPAddress.Loopback。",
                                            varName, siloHost);
                                    }
                                    else
                                    {
                                        siloHost = envValue;
                                        _logger?.LogInformation("已从环境变量 {VarName} 解析 Silo 广播地址: {SiloHost}", varName, siloHost);
                                    }
                                }

                                if (siloHost != "localhost" && IPAddress.TryParse(siloHost, out var parsedIP))
                                {
                                    advertisedIP = parsedIP;
                                }
                                else if (!siloHost.StartsWith("${", StringComparison.Ordinal) && siloHost != "localhost")
                                {
                                    _logger?.LogWarning(
                                        "配置 ClusteringSiloOptions:OrleansSiloHost 值 '{SiloHost}' 不是有效的 IP 地址，已回退使用 IPAddress.Loopback。请将环境变量 ORLEANS_SILO_HOST 设置为有效的 IP 地址。",
                                        siloHost);
                                }
                            }

                            siloBuilder.ApplyOptimizedEndpointConfiguration(_timeoutConfig, siloPort, gatewayPort, advertisedIP);
                            siloBuilder.ApplyPerformanceOptimizations(_timeoutConfig);
                        }
                    })
                    .ConfigureServices((context, services) =>
                    {
                        // 延迟初始化非关键服务
                        var startupConfig = context.Configuration.GetSection("StartupOptimization");
                        var enableOptimization = startupConfig.GetValue<bool>("EnableParallelInitialization", true);
                        
                        if (enableOptimization)
                        {
                            // 关键服务立即注册
                            ConfigureApplicationServices(services);

                            // 非关键服务延迟注册
                            services.AddHostedService<DelayedServiceInitializer>();
                        }
                        else
                        {
                            ConfigureApplicationServices(services);
                        }

                        // PCG 场景文档签名选项：私钥只从配置 / 环境变量 / 仓库外的本机文件来。
                        // 这里只把配置读进来；真正的优先级与兜底在 PcgSceneGrain.ResolveSigningKeyPem 里，
                        // 缺密钥时 Grain 会 fail-closed 拒绝所有提交（不会推出一版没人能证明来源的文档）。
                        var pcgSceneSection = context.Configuration.GetSection(
                            Horizon.Orleans.Interface.World.PcgSceneOptions.SectionName);

                        services.AddSingleton(new Horizon.Orleans.Interface.World.PcgSceneOptions
                        {
                            SigningKeyPem = pcgSceneSection["SigningKeyPem"] ?? string.Empty,
                            SigningKeyFile = pcgSceneSection["SigningKeyFile"] ?? string.Empty,
                        });

                        var weatherSection = context.Configuration.GetSection(
                            Horizon.Orleans.Interface.World.WorldWeatherOptions.SectionName);
                        var weatherOptions = new Horizon.Orleans.Interface.World.WorldWeatherOptions();
                        weatherSection.Bind(weatherOptions);
                        weatherOptions.Validate();
                        services.AddSingleton(weatherOptions);

                        // 区域内容通道的图白名单（可选）。为空表示开发期不校验；
                        // 配了就按 "graphId@version" 逐条比对，版本不一致的区域文档直接拒绝。
                        var pcgRegionSection = context.Configuration.GetSection(
                            Horizon.Orleans.Interface.World.PcgRegionOptions.SectionName);

                        services.AddSingleton(new Horizon.Orleans.Interface.World.PcgRegionOptions
                        {
                            AllowedGraphs = pcgRegionSection.GetSection("AllowedGraphs").Get<string[]>()
                                            ?? Array.Empty<string>(),

                            // 生态栅格（M4）：默认开。算失败只记日志、提交照常受理，
                            // 所以这里即使配错也不会让"改地形"这件事整体不可用。
                            EcologyEnabled = pcgRegionSection.GetValue("EcologyEnabled", true),
                            EcologyGridCells = pcgRegionSection.GetValue("EcologyGridCells", 24),
                            EcologyMaxAnchors = pcgRegionSection.GetValue("EcologyMaxAnchors", 24),
                            EcologyTemplates = pcgRegionSection.GetSection("EcologyTemplates").Get<string[]>()
                                               ?? Array.Empty<string>(),

                            // 坐标映射：默认关。星球区域坐标 → DS 平面世界坐标必须显式给原点，
                            // 默认按 0 刷会把怪刷到世界角落（宁可不刷，也不猜）。
                            EcologyMapEnabled = pcgRegionSection.GetValue("EcologyMapEnabled", false),
                            EcologyMapOriginX = pcgRegionSection.GetValue("EcologyMapOriginX", 0f),
                            EcologyMapOriginY = pcgRegionSection.GetValue("EcologyMapOriginY", 0f),

                            // POI（M4）：默认开；坐标映射与生态共用同一组 EcologyMap* 配置，
                            // 保证"城市挪动 → 传送点/NPC 跟着走"与生态刷怪落在同一个世界坐标系。
                            PoiEnabled = pcgRegionSection.GetValue("PoiEnabled", true),
                            PoiTemplates = pcgRegionSection.GetSection("PoiTemplates").Get<string[]>()
                                            ?? Array.Empty<string>(),

                            // 每 GM 每日提交配额（M5）：次数 + 字节双闸。0 表示不限；
                            // 默认值给得足够宽松（200 次 / 64 MiB），正常运营碰不到，
                            // 但能挡住"脚本循环每 100ms 提交一次"这种事故。
                            DailyCommitLimit = pcgRegionSection.GetValue("DailyCommitLimit", 200),
                            DailyCommitBytes = pcgRegionSection.GetValue("DailyCommitBytes", 64L * 1024 * 1024),
                        });

                        // 区域历史（回滚）：不配就用主库连接串；两者都空时这个服务不注册，
                        // Grain 侧拿到 null，回滚接口明确回"未启用"，而不是假装成功。
                        string? historyConnection = pcgRegionSection["HistoryConnectionString"];

                        if (string.IsNullOrWhiteSpace(historyConnection))
                            historyConnection = _database?.Game?.ConnectionString;

                        if (!string.IsNullOrWhiteSpace(historyConnection))
                        {
                            services.AddSingleton(sp =>
                                new Horizon.Orleans.Grains.World.PcgRegionHistoryStore(
                                    historyConnection,
                                    sp.GetService<Microsoft.Extensions.Logging.ILogger<
                                        Horizon.Orleans.Grains.World.PcgRegionHistoryStore>>()));
                        }

                        // 注册诊断和测试服务
                        if (_timeoutConfig != null)
                        {
                            services.AddSingleton(_timeoutConfig);
                            services.AddSingleton<HorizonGatewayDiagnostic>();
                        }

                        // 注册任务状态监控服务（必须在其他服务之前注册）
                        services.AddSingleton<ITaskStatusMonitor, TaskStatusMonitor>();
                        services.AddHostedService<TaskStatusReporterService>();

                        // 注册客户端连接跟踪服务
                        services.AddSingleton<IClientConnectionTracker, ClientConnectionTracker>();
                        services.AddHostedService<ClientConnectionMonitorService>();
                        
                        // 注册生命周期日志记录器
                        services.AddHostedService<SiloLifecycleLogger>();
                        
                        // 根据环境配置客户端连接日志选项
                        var environment = context.HostingEnvironment;
                        services.Configure<ClientConnectionOptions>(options =>
                        {
                            options.EnableDetailedLogging = environment.IsDevelopment();
                            options.LogConnectionDetails = environment.IsDevelopment();
                            options.LogInterval = TimeSpan.FromMinutes(environment.IsDevelopment() ? 1 : 5);
                        });
                        
                        // 注册启动报告服务
                        services.AddHostedService<StartupReportService>();

                        // 注册花卉用户数据同步服务
                        services.AddSingleton<FlowerUserDataSyncService>();
                        services.AddHostedService<FlowerUserSyncStartupService>();

                        // §14.2 产出侧：把物品模板表灌成按五行域的掉落表（初级书/灵材/信物靠刷怪）。
                        // 装配失败只记日志，不阻断启动。
                        services.AddHostedService<Startup.WuxingLootTableSeedService>();

                        // 注册OpenTelemetry监控（APM + Prometheus指标导出 + OTLP 推送）
                        // 阶段 6.3 P2⑩+：配置 Monitoring:Otlp:Endpoint 时，horizon.sync.corrections / input.lag
                        // 等同步指标经 OTLP/HTTP 推送到 collector，与网关 horizon.sync.gray.window.* 汇入同一
                        // 时序库（跨进程对比面板数据闭环）；未配置零行为变化（仅 Prometheus scrape）。
                        var prometheusPort = context.Configuration.GetValue<int>("Monitoring:PrometheusPort", 9464);
                        var otlpEndpoint = context.Configuration.GetValue<string>("Monitoring:Otlp:Endpoint");
                        var otlpInterval = context.Configuration.GetValue<int>("Monitoring:Otlp:ExportIntervalSeconds", 60);
                        services.AddHorizonOpenTelemetry(
                            prometheusPort: prometheusPort,
                            otlpEndpoint: otlpEndpoint,
                            otlpExportIntervalSeconds: otlpInterval);

                        services.Configure<MqttBrokerOptions>(context.Configuration.GetSection(MqttBrokerOptions.SectionName));

                        // 脚本化世界生成授权：Silo 侧 GmCommandGrain 据此裁决并签发令牌（与网关/DS 同密钥）。
                        // 工厂注册顺带在启动时打印有效配置与密钥指纹：本进程是唯一的签发方，
                        // 开关缺失=全部指令被拒，密钥与 DS 不同=全部令牌验签失败，两者都必须在启动日志里自证。
                        services.AddSingleton(sp =>
                        {
                            var scripted = Horizon.Game.Core.Security.ScriptedSpawnConfiguration.Bind(
                                context.Configuration, out _);
                            Horizon.Game.Core.Security.ScriptedSpawnDiagnostics.LogStartup(
                                sp.GetService<ILoggerFactory>()?.CreateLogger("Horizon.ScriptedSpawn"),
                                "Grain(签发)", scripted);
                            return scripted;
                        });
                        services.AddSingleton<MqttConnectionValidator>();
                        services.AddSingleton<MqttTopicAuthorizer>();
                        services.AddHostedService<MqttBrokerService>();
                        services.AddHostedService<MqttBridgeHostedService>();
                        services.AddSingleton<IMqttClientProvider, MqttClientProvider>();

                        services.AddHostedService<PaymentCompensationService>();

                        // 注册订单超时定时任务激活服务
                        services.AddHostedService<OrderTimeoutStartupService>();

                        // 角色位置归档：Redis 热缓存超过 24h 无新位置更新 → 落库 SQL Server 并清除缓存，
                        // 进场读路径为 Redis 命中优先、未命中回退 SQL（CharacterGrain.GetLastPositionAsync）。
                        services.AddHostedService<Services.CharacterPositionArchiveService>();

                        // 经济周期快照（P1）：每 15 分钟把金币总供给/累计收支/账不平行数落一行，
                        // 供 EconomyCli 算通胀。首拍延后 1 分钟等存储就绪。
                        services.AddHostedService<Services.EconomySnapshotService>();

                        // 阶段 6.3 P2：修正计数跨进程汇聚（Silo→Redis→网关自动回滚门修正率信号）。
                        // 与 Clustering/存储共用同一 Redis 实例（Redis:ConnectionString）；
                        // 未配置连接串则跳过（修正率信号缺位，网关侧以回退率+延迟双信号运行）。
                        var correctionsRedis = context.Configuration.GetSection("Redis:ConnectionString").Value;
                        if (!string.IsNullOrWhiteSpace(correctionsRedis))
                        {
                            var clusterId = context.Configuration.GetValue("ClusterOptions:ClusterId", "dev");
                            services.AddSingleton<Horizon.Game.Core.Observability.ICorrectionCounterStore>(_ =>
                                new Horizon.Strategy.Storage.Redis.RedisCorrectionCounterStore(correctionsRedis, clusterId));
                            services.AddHostedService<Services.CorrectionPublisherHostedService>();

                            // 时辰存活心跳：多 Silo 共用一个 Redis 存活集合。全体服务端停止后心跳过期，
                            // WorldWeatherGrain 在恢复时把时辰冻结在最后一拍，停机时长不计入游戏时间。
                            services.AddSingleton<Horizon.Orleans.Grains.World.IWorldClockLiveness>(sp =>
                                new Horizon.Orleans.Grains.World.RedisWorldClockLiveness(
                                    correctionsRedis,
                                    clusterId,
                                    sp.GetService<ILogger<Horizon.Orleans.Grains.World.RedisWorldClockLiveness>>()));
                            services.AddHostedService<Services.WorldClockHeartbeatService>();
                        }
                    })
                    .ConfigureLogging((context, logging) =>
                    {
                        logging.ClearProviders();
                        logging.AddConfiguration(context.Configuration.GetSection("Logging"));
                        
                        logging.AddConsole();
                        logging.AddJsonConsole(options =>
                        {
                            options.IncludeScopes = true;
                            options.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
                            options.UseUtcTimestamp = true;
                            options.JsonWriterOptions = new System.Text.Json.JsonWriterOptions
                            {
                                Indented = false
                            };
                        });

                        // 减少框架底层的冗余日志
                        logging.AddFilter("Orleans", Microsoft.Extensions.Logging.LogLevel.Warning);
                        logging.AddFilter("Runtime", Microsoft.Extensions.Logging.LogLevel.Warning);
                        logging.AddFilter("Microsoft", Microsoft.Extensions.Logging.LogLevel.Warning);
                        logging.AddFilter("Microsoft.Hosting.Lifetime", Microsoft.Extensions.Logging.LogLevel.Information);

                        // 开发环境启用Seq日志聚合（Phase 2.2）
                        logging.AddSeqIfEnabled(context.Configuration, "HundunWorld.Silo");
                    });

                var siloHost = builder.Build();

                // Set the mapper instance for the application
                var mapper = siloHost.Services.GetService<IMapper>();
                if (mapper != null)
                {
                    MapperInstance.Current = mapper;
                }
                
                _logger?.LogInformation("正在启动Orleans Silo...");
                var siloStartTime = DateTime.Now;
                await siloHost.StartAsync();
                
                var siloStartDuration = DateTime.Now - siloStartTime;
                _logger?.LogInformation("Orleans Silo启动成功，耗时 {Duration}ms", siloStartDuration.TotalMilliseconds);

                // 将诊断移到后台执行，不阻塞启动
                _ = Task.Run(async () => await RunPostStartupDiagnosticsAsync(siloHost));

                var totalDuration = DateTime.Now - startTime;
                _logger?.LogInformation("Silo总启动时间: {Duration}ms", totalDuration.TotalMilliseconds);

                return siloHost;
            }
            catch (HostAbortedException) when (IsEfDesignTimeInvocation())
            {
                _logger?.LogInformation("检测到 EF 设计时主机构建中止，忽略该异常并交由 EF 工具继续处理。");
                return null;
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Orleans Silo启动失败");
                return null;
            }
        }

        private static bool IsEfDesignTimeInvocation()
        {
            return DesignTimeContextChecker.IsDesignTime()
                || (AppDomain.CurrentDomain.FriendlyName?.Contains("ef", StringComparison.OrdinalIgnoreCase) ?? false)
                || Environment.GetCommandLineArgs().Any(arg => arg.Contains("ef", StringComparison.OrdinalIgnoreCase));
        }

        private static void ConfigureOrleansCluster(ISiloBuilder siloBuilder, DbInfo? sql, OrleansClusteringDbOptions? oco, int siloPort, int gatewayPort)
        {
            // ===== Redis 集群配置（主方案） =====
            // 阶段 0.1：配置必需——删除 127.0.0.1 本地默认回退，缺失抛清晰错误。
            var redisConnectionStr = Horizon.Game.Message.Configuration.ConnectionStrings.Require(
                _config?.GetSection("Redis:ConnectionString").Value,
                "Redis:ConnectionString", "Orleans Silo Redis 集群", "SILO_REDIS_CONNECTION_STRING");
            var redisConfigOptions = StackExchange.Redis.ConfigurationOptions.Parse(redisConnectionStr);
            _logger?.LogInformation("使用 Redis 集群存储: {Endpoint}", redisConfigOptions.ToString());
            siloBuilder.UseRedisClustering(options =>
            {
                options.ConfigurationOptions = redisConfigOptions;
            });

            // ===== 原 SQL Server 集群配置（备份方案，Redis 故障时取消注释上方 Redis 配置块并启用下方代码） =====
            // if (sql != null)
            // {
            //     siloBuilder.UseAdoNetClustering(options =>
            //     {
            //         options.ConnectionString = sql.ConnectionString;
            //         options.Invariant = sql.Invariant;
            //     });
            // }
            // else
            // {
            //     _logger?.LogWarning("未找到SQL配置，使用本地集群");
            //     siloBuilder.UseLocalhostClustering();
            // }

            // Configure cluster options
            siloBuilder.Configure<ClusterOptions>(options =>
            {
                var clusterOptions = _config?.GetSection("ClusterOptions").Get<ClusterOptions>();
                options.ClusterId = clusterOptions?.ClusterId ?? "dev";
                options.ServiceId = clusterOptions?.ServiceId ?? "BaseService";
            });

            // 配置Grain接口版本管理策略（支持滚动升级）
            siloBuilder.Configure<GrainVersioningOptions>(options =>
            {
                options.DefaultCompatibilityStrategy = "BackwardCompatible";
                options.DefaultVersionSelectorStrategy = "AllCompatibleVersions";
            });

            // 注意：超时配置现在通过HorizonTimeoutConfigurationExtensions处理
            _logger?.LogInformation("Orleans集群配置完成 - Silo端口: {SiloPort}, 网关端口: {GatewayPort}", siloPort, gatewayPort);
        }
        private static void ConfigureOrleansStorage(ISiloBuilder siloBuilder, DbInfo? sql)
        {
            // 配置Orleans Memory Stream Provider（事件驱动架构）
            siloBuilder.AddMemoryStreams(OrleansConst.CommonMessageStreamProvider);

            // ===== Redis 存储配置（主方案） =====
            // 阶段 0.1：配置必需——删除 127.0.0.1 本地默认回退，缺失抛清晰错误。
            var redisConnectionStr = Horizon.Game.Message.Configuration.ConnectionStrings.Require(
                _config?.GetSection("Redis:ConnectionString").Value,
                "Redis:ConnectionString", "Orleans Silo Reminders/GrainStorage Redis", "SILO_REDIS_CONNECTION_STRING");
            var redisConfigOptions = StackExchange.Redis.ConfigurationOptions.Parse(redisConnectionStr);
            _logger?.LogInformation("使用 Redis 存储（Reminders + GrainStorage）: {Endpoint}", redisConfigOptions.ToString());

            // Configure reminders (Redis)
            siloBuilder.UseRedisReminderService(options =>
            {
                options.ConfigurationOptions = redisConfigOptions;
            });

            // Configure grain storage (Redis)
            siloBuilder.AddRedisGrainStorage(OrleansConst.PubSubStore, options =>
            {
                options.ConfigurationOptions = redisConfigOptions;
            });
            siloBuilder.AddRedisGrainStorageAsDefault(options =>
            {
                options.ConfigurationOptions = redisConfigOptions;
            });
            siloBuilder.AddRedisGrainStorage(OrleansConst.GameStore, options =>
            {
                options.ConfigurationOptions = redisConfigOptions;
                // 保留自定义序列化器（与原 SQL Server 配置一致，确保 grain 状态序列化兼容）
                options.GrainStorageSerializer = new CustomGrainStorageSerializer();
            });
            siloBuilder.AddRedisGrainStorage(OrleansConst.PassportStore, options =>
            {
                options.ConfigurationOptions = redisConfigOptions;
                options.GrainStorageSerializer = new CustomGrainStorageSerializer();
            });
            // P4-a：世界状态持久化（WorldChunkCellGrain / WorldDiffLogGrain）。
            // 切换到 Redis 后通过 [PersistentState("chunk"/"difflog", OrleansConst.WorldSqlStore)] 使用。
            siloBuilder.AddRedisGrainStorage(OrleansConst.WorldSqlStore, options =>
            {
                options.ConfigurationOptions = redisConfigOptions;
                options.GrainStorageSerializer = new CustomGrainStorageSerializer();
            });
            siloBuilder.AddRedisGrainStorage(OrleansConst.FlowerStore, options =>
            {
                options.ConfigurationOptions = redisConfigOptions;
                options.GrainStorageSerializer = new CustomGrainStorageSerializer();
            });
            siloBuilder.AddRedisGrainStorage(OrleansConst.AIStore, options =>
            {
                options.ConfigurationOptions = redisConfigOptions;
                options.GrainStorageSerializer = new CustomGrainStorageSerializer();
            });

            // ===== 原 SQL Server 存储配置（备份方案，Redis 故障时取消注释上方 Redis 配置块并启用下方代码） =====
            // if (sql != null)
            // {
            //     siloBuilder.UseAdoNetReminderService(options =>
            //     {
            //         options.ConnectionString = sql.ConnectionString;
            //         options.Invariant = sql.Invariant;
            //     });
            //     siloBuilder.AddAdoNetGrainStorage(OrleansConst.PubSubStore, options =>
            //     {
            //         options.ConnectionString = sql.ConnectionString;
            //         options.Invariant = sql.Invariant;
            //     });
            //     siloBuilder.AddAdoNetGrainStorageAsDefault(options =>
            //     {
            //         options.ConnectionString = sql.ConnectionString;
            //         options.Invariant = sql.Invariant;
            //     });
            //     siloBuilder.AddAdoNetGrainStorage(OrleansConst.GameStore, options =>
            //     {
            //         options.ConnectionString = sql.ConnectionString;
            //         options.Invariant = sql.Invariant;
            //         options.GrainStorageSerializer = new CustomGrainStorageSerializer();
            //     });
            //     siloBuilder.AddAdoNetGrainStorage(OrleansConst.PassportStore, options =>
            //     {
            //         options.ConnectionString = sql.ConnectionString;
            //         options.Invariant = sql.Invariant;
            //         options.GrainStorageSerializer = new CustomGrainStorageSerializer();
            //     });
            //     siloBuilder.AddAdoNetGrainStorage(OrleansConst.WorldSqlStore, options =>
            //     {
            //         options.ConnectionString = sql.ConnectionString;
            //         options.Invariant = sql.Invariant;
            //         options.GrainStorageSerializer = new CustomGrainStorageSerializer();
            //     });
            //     siloBuilder.AddAdoNetGrainStorage(OrleansConst.FlowerStore, options =>
            //     {
            //         options.ConnectionString = sql.ConnectionString;
            //         options.Invariant = sql.Invariant;
            //         options.GrainStorageSerializer = new CustomGrainStorageSerializer();
            //     });
            //     siloBuilder.AddAdoNetGrainStorage(OrleansConst.AIStore, options =>
            //     {
            //         options.ConnectionString = sql.ConnectionString;
            //         options.Invariant = sql.Invariant;
            //         options.GrainStorageSerializer = new CustomGrainStorageSerializer();
            //     });
            // }
        }

        private static void ConfigureOrleansServices(ISiloBuilder siloBuilder, int healthCheckPort)
        {
            // Configure serialization
            siloBuilder.ConfigureServices(services =>
            {
                services.AddSerializer(serializerBuilder =>
                {
                    serializerBuilder.AddAssembly(typeof(HorizonMessagePacket).Assembly);
                    serializerBuilder.AddAssembly(typeof(IMGroupChatNotifyMessage).Assembly);
                    serializerBuilder.AddAssembly(typeof(Horizon.Share.VMs.ResultVM<>).Assembly);
                    serializerBuilder.AddNewtonsoftJsonSerializer(
                        isSupported: type => type.Namespace != null && type.Namespace.StartsWith("Horizon.Share"));
                });

                // Configure health checks
                services.AddHealthChecks();
                services.AddSingleton<IHealthCheckPublisher, LoggingHealthCheckPublisher>()
                    .Configure<HealthCheckPublisherOptions>(options =>
                    {
                        options.Period = TimeSpan.FromSeconds(60); // 增加健康检查间隔
                        options.Delay = TimeSpan.FromSeconds(30);  // 延迟首次健康检查
                    });

                // Configure console lifetime
                services.Configure<ConsoleLifetimeOptions>(options =>
                {
                    options.SuppressStatusMessages = true;
                });

                services.Configure<HealthCheckHostedServiceOptions>(options =>
                {
                    options.Port = healthCheckPort;
                    options.PathString = "/health";
                });
                
                // 注册启动任务
                services.AddSingleton<StartupDiagnosticsTask>();
                services.AddSingleton<ClientConnectionStartupTask>();
                
                // 注册生命周期日志记录器
                services.AddSingleton<SiloLifecycleLogger>();
            });

            // Configure retries
            siloBuilder.AddIncomingGrainCallFilter<RetryFilter>();
            
            // 添加CorrelationId过滤器（分布式追踪）
            siloBuilder.AddIncomingGrainCallFilter<CorrelationIdFilter>();
            
            // 添加统一异常处理过滤器（架构改进）
            siloBuilder.AddIncomingGrainCallFilter<GrainExceptionFilter>();
            
            // 添加请求参数验证过滤器（架构改进）
            siloBuilder.AddIncomingGrainCallFilter<GrainCallValidationFilter>();
            
            // 添加客户端连接跟踪过滤器
            siloBuilder.AddIncomingGrainCallFilter<ClientConnectionTrackingFilter>();
            
            // 添加启动任务 - 使用优先级
            siloBuilder.AddStartupTask(async (provider, token) =>
            {
                var diagnosticsTask = provider.GetService<StartupDiagnosticsTask>();
                if (diagnosticsTask != null)
                {
                    await diagnosticsTask.Execute(token);
                }
            }, 1000); // 低优先级
            
            siloBuilder.AddStartupTask(async (provider, token) =>
            {
                var connectionTask = provider.GetService<ClientConnectionStartupTask>();
                if (connectionTask != null)
                {
                    await connectionTask.Execute(token);
                }
            }, 2000); // 更低优先级
            
            // 注释掉 Dashboard 配置，因为我们不再使用 OrleansDashboard
            /*
            // Configure dashboard
            siloBuilder.UseDashboard(options =>
            {
                var dashboard = _config?.GetSection("DashboardOptions").Get<OrleansDashboard.DashboardOptions>();
                options.Host = dashboard?.Host ?? "*";
                options.Port = dashboard?.Port ?? 8080;
                options.Username = dashboard?.Username ?? "admin";
                options.Password = dashboard?.Password ?? "admin";
            });
            */
        }

        private static void ConfigureApplicationServices(IServiceCollection services)
        {
            // Configure Entity Framework contexts
            ConfigureDbContexts(services);

            // Configure repositories and services
            services.AddDataServiceProvider();

            // Configure Redis
            services.AddRedisServiceProvider();

            // ===== 角色在线状态 Redis 存储（双轨制架构） =====
            // 注册 RedisConnection 单例，供 RedisCharacterPresenceStore / 后续心跳监控服务复用。
            // 连接字符串优先从 Redis:ConnectionString 读取，回退到 DataBase:RedisMasters[0]。
            services.AddSingleton<RedisConnection>(provider =>
            {
                var connStr = _config?.GetSection("Redis:ConnectionString").Value;
                if (string.IsNullOrWhiteSpace(connStr))
                {
                    // 回退：从 DataBase:RedisMasters[0] 拼接连接字符串
                    var redisMaster = _config?.GetSection("DataBase:RedisMasters").GetChildren().FirstOrDefault();
                    var host = redisMaster?["Host"] ?? "127.0.0.1";
                    var port = redisMaster?["Port"] ?? "9379";
                    var password = redisMaster?["Password"] ?? Environment.GetEnvironmentVariable("REDIS_PASSWORD") ?? string.Empty;
                    // StackExchange.Redis 标准格式：端点在前，password 作为 key-value 参数
                    connStr = $"{host}:{port},password={password},abortConnect=false,syncTimeout=5000,asyncTimeout=10000";
                }
                return new RedisConnection(connStr);
            });
            services.AddSingleton<Horizon.Game.Core.Sim.Server.ICharacterPresenceStore>(provider =>
            {
                var redisConnection = provider.GetRequiredService<RedisConnection>();
                var logger = provider.GetService<ILogger<RedisCharacterPresenceStore>>();
                return new RedisCharacterPresenceStore(redisConnection, logger);
            });

            // ===== 角色位置 Redis 永久存储（双轨制架构） =====
            // 使用独立 Redis Key 永久存储角色最后位置（无 TTL），服务器重启激活 Grain 时从此处恢复。
            // Key: character:position:{characterId} → Hash { x, y, z, yaw, updatedAt }
            services.AddSingleton<Horizon.Game.Core.Sim.Server.ICharacterPositionStore>(provider =>
            {
                var redisConnection = provider.GetRequiredService<RedisConnection>();
                var logger = provider.GetService<ILogger<RedisCharacterPositionStore>>();
                return new RedisCharacterPositionStore(redisConnection, logger);
            });

            // ===== Shard 路由（GmCommandGrain 的 spawn / tp 依赖）=====
            // 修复 BUG：此前只有网关注册了 IShardRouter，Silo 侧没注册。GmCommandGrain 的构造参数是可选的，
            // 于是它静默拿到 null，`/gm spawn mob ...` 与 `/gm tp ...` 一律失败（"ShardRouter 未注入"），
            // 却不影响 Silo 启动——只在 GM 审计表里留一行 Result=4，非常难发现。
            // 解析口径必须与网关一致：ShardCount 默认 1（单分片 → shardId=0，与 DS 默认 ShardIds=[0] 对齐）。
            // 调高分片数时网关与 Silo 必须同时改，否则 GM 刷的怪会落到没人承载的分片上。
            services.AddSingleton<Horizon.Game.Core.World.IShardRouter>(_ =>
                new Horizon.Game.Core.World.ZoneBasedShardRouter(
                    _config?.GetValue<int?>("ShardConfiguration:ShardCount")
                    ?? _config?.GetValue<int?>("Gateway:ShardCount")
                    ?? 1));

            // ===== 宠物反哺读数门 =====
            // CharacterGrain 的构造参数是可选的（null = 宠物栏不取数），所以这里漏注册不会编译失败、
            // 也不会报错，只会让面板那几列静默恒 0 —— 与"玩家没有出战宠"同形。
            // 因此这一行必须在，且 CharacterGrain 未注入时要把原因写进 PetBonusIssues。
            services.AddSingleton<Horizon.Orleans.Interface.IPetBonusReader, Horizon.Orleans.Grains.Pets.PetBonusReader>();

            // ===== 星球口径闸门（§6.2：terrainSeed/terrainVersion 不匹配就拒绝进入世界）=====
            // 与上面宠物读数同一类风险：PlanetRegionGrain 的这个构造参数是可选的，漏注册不会编译失败、
            // 也不会报错，只会让那条闸门静默不生效——而"静默不生效"正是它当初存在的形式（库里有判定、
            // 服务端没人调用）。所以这里<em>无条件注册</em>：目录没配时来源自己回"取不出口径"，
            // grain 在激活日志里把"闸门开着还是关着"写出来，而不是让它成为一个看不见的差别。
            // 目录的取法只有这一处：口径来源与地面来源各读一遍键，就会有一个"环境变量只覆盖了一半"的
            // 中间态——那等于两边挂的是不同的数据，而握手照过（口径来自 A）地面判定却来自 B。
            Func<IServiceProvider, string?> demRootOf = sp =>
            {
                var configuredRoot = Environment.GetEnvironmentVariable("PLANET_DEM_ROOT")
                    ?? sp.GetRequiredService<IConfiguration>()["Planet:DemRoot"];

                // 未显式配置时与 DS 共用同一套目录探测（仓库 Data/GEBCO_2026/derived），
                // 避免"Orleans 回退路径没地形、DS 路径有地形"两套口径。
                return Horizon.Game.Core.Sim.Server.DsPlanetGroundLoader.ResolveRoot(configuredRoot, out _);
            };
            services.AddSingleton<Horizon.Planet.IPlanetCaliberSource>(sp =>
                new Horizon.Planet.DemPlanetCaliberSource(demRootOf(sp)));

            // ===== 星球地面约束（§6.1：服务端高度调用共享采样，与客户端同一 terrainVersion）=====
            // 同一份"可选注入 ⇒ 漏注册就静默不判"的风险，所以同样无条件注册；
            // 装配顺序（manifest → grid → profile → hybrid → sampler）收在 PlanetHeightField 里，
            // 客户端近景驱动走的是同一个入口——两边各拼一遍迟早差一步，而那表现为玩家站在地面下面。
            services.AddSingleton<Horizon.Planet.IPlanetGroundSource>(sp =>
                new Horizon.Planet.DemPlanetGroundSource(demRootOf(sp)));

            // 注册角色指纹服务（Silo 端，复用 RedisConnection 单例）。
            // 修复 BUG：CharacterGrain.GoOfflineAsync 需要清理 character:fingerprint:{id} key（TTL 5min），
            // 否则角色离线后 Redis 中仍残留 fingerprint key，外部观察"角色在线信息未及时更新"。
            // Silo 端的 ZoneShardGrain.TryGoOfflineAsync 兜底路径不经过网关的 PlayerDespawnScheduler，
            // 因此 GoOfflineAsync 本身必须能清理 fingerprint。
            services.AddSingleton<Horizon.Game.Core.Interfaces.ICharacterFingerprintService>(provider =>
            {
                var redisConnection = provider.GetRequiredService<RedisConnection>();
                var logger = provider.GetService<ILogger<Horizon.Strategy.Storage.Redis.RedisCharacterFingerprintStore>>();
                return new Horizon.Strategy.Storage.Redis.RedisCharacterFingerprintStore(redisConnection, logger);
            });

            // Configure event publisher (Orleans Stream事件驱动架构)
            services.AddSingleton<IGameEventPublisher, GameEventPublisher>();

            // Configure options
            services.ConfigureOptions();

            // Configure AutoMapper
            services.AddMappingProfiles();

            // Configure payment settings
            services.AddSingleton(sp =>
            {
                var config = sp.GetRequiredService<IConfiguration>();
                var section = config.GetSection("AlipaySettings");
                // ALIPAY_PRIVATE_KEY/ALIPAY_PUBLIC_KEY 支持 base64: 前缀（多行 PEM 经 .env 按行解析会损坏，故 base64 单行存储后此处还原）
                var privKey = Environment.GetEnvironmentVariable("ALIPAY_PRIVATE_KEY") ?? section["PrivateKey"] ?? "";
                var pubKey = Environment.GetEnvironmentVariable("ALIPAY_PUBLIC_KEY") ?? section["AlipayPublicKey"] ?? "";
                return new AlipaySettings
                {
                    AppId = Environment.GetEnvironmentVariable("ALIPAY_APP_ID") ?? section["AppId"] ?? "",
                    PrivateKey = DecodeKey(privKey),
                    AlipayPublicKey = DecodeKey(pubKey),
                    NotifyUrl = Environment.GetEnvironmentVariable("ALIPAY_NOTIFY_URL") ?? section["NotifyUrl"] ?? "",
                    ReturnUrl = Environment.GetEnvironmentVariable("ALIPAY_RETURN_URL") ?? section["ReturnUrl"] ?? "",
                    IsSandbox = section.GetValue<bool>("IsSandbox", true)
                };
            });
            services.AddSingleton(sp =>
            {
                var config = sp.GetRequiredService<IConfiguration>();
                var section = config.GetSection("WechatPaySettings");
                return new WechatPaySettings
                {
                    MerchantId = Environment.GetEnvironmentVariable("WECHAT_MERCHANT_ID") ?? section["MerchantId"] ?? "",
                    AppId = Environment.GetEnvironmentVariable("WECHAT_APP_ID") ?? section["AppId"] ?? "",
                    MerchantV3Secret = Environment.GetEnvironmentVariable("WECHAT_V3_SECRET") ?? section["MerchantV3Secret"] ?? "",
                    CertSerialNumber = Environment.GetEnvironmentVariable("WECHAT_CERT_SERIAL") ?? section["CertSerialNumber"] ?? "",
                    PrivateKey = Environment.GetEnvironmentVariable("WECHAT_PRIVATE_KEY") ?? section["PrivateKey"] ?? "",
                    NotifyUrl = Environment.GetEnvironmentVariable("WECHAT_NOTIFY_URL") ?? section["NotifyUrl"] ?? "",
                    IsSandbox = section.GetValue<bool>("IsSandbox", true)
                };
            });
            services.AddSingleton<WechatPaymentChannel>(sp =>
            {
                var loggerFactory = sp.GetRequiredService<ILoggerFactory>();
                var settings = sp.GetRequiredService<WechatPaySettings>();
                return new WechatPaymentChannel(
                    loggerFactory.CreateLogger<WechatPaymentChannel>(),
                    settings.MerchantId,
                    settings.MerchantV3Secret,
                    settings.CertSerialNumber,
                    settings.PrivateKey,
                    settings.NotifyUrl,
                    settings.IsSandbox,
                    settings.AppId);
            });
            services.AddSingleton<AlipayChannel>(sp =>
            {
                var loggerFactory = sp.GetRequiredService<ILoggerFactory>();
                var settings = sp.GetRequiredService<AlipaySettings>();
                return new AlipayChannel(
                    loggerFactory.CreateLogger<AlipayChannel>(),
                    settings.AppId,
                    settings.PrivateKey,
                    settings.AlipayPublicKey,
                    settings.NotifyUrl,
                    settings.ReturnUrl,
                    settings.IsSandbox);
            });
            services.AddScoped<FlowerPaymentCallbackService>();
            services.AddHttpClient();
            services.AddSingleton<KdniaoApiClient>();
        }

        private static void ConfigureDbContexts(IServiceCollection services)
        {
            if (_database?.Basic == null || _database?.Game == null || _database?.Article == null || _database?.Support == null || _database?.Xingguang == null || _database?.Flower == null)
            {
                _logger?.LogError("未找到数据库配置或配置不完整，请检查appsettings.json文件。");
                _logger?.LogError("Basic: {Basic}, Game: {Game}, Article: {Article}, Support: {Support}, Xingguang: {Xingguang}, Flower: {Flower}", 
                    _database?.Basic, _database?.Game, _database?.Article, _database?.Support, _database?.Xingguang, _database?.Flower);
                throw new InvalidOperationException("数据库配置缺失或不完整，请检查appsettings.json文件。");
            }

            services.AddDbContextPool<BasicEntityContext>((provider, options) =>
            {
                options.SetDbContext(_database.Basic);
            });

            services.AddDbContextPool<GameEntityContext>((provider, options) =>
            {
                options.SetDbContext(_database.Game);
            });

            services.AddDbContextPool<ArticleEntityContext>((provider, options) =>
            {
                options.SetDbContext(_database.Article);
            });

            services.AddDbContextPool<SupportsEntityContext>((provider, options) =>
            {
                options.SetDbContext(_database.Support);
            });
            
            services.AddDbContextPool<XingguangEntityContext>((provider, options) =>
            {
                options.SetDbContext(_database.Xingguang);
            });

            services.AddDbContextPool<FlowerEntityContext>((provider, options) =>
            {
                options.SetDbContext(_database.Flower);
            });
        }

        /// <summary>
        /// 记录数据库配置信息用于调试
        /// </summary>
        private static void LogDatabaseConfiguration(DatabaseOptions database)
        {
            if (database == null)
            {
                _logger?.LogWarning("DatabaseOptions为空");
                return;
            }

            _logger?.LogInformation("数据库配置信息:");
            LogDatabaseInfo("Basic", database.Basic);
            LogDatabaseInfo("Game", database.Game);
            LogDatabaseInfo("Article", database.Article);
            LogDatabaseInfo("Support", database.Support);
            LogDatabaseInfo("Xingguang", database.Xingguang);
            LogDatabaseInfo("Flower", database.Flower);
        }

        private static void LogDatabaseInfo(string name, DatabaseInfo? info)
        {
            if (info == null)
            {
                _logger?.LogWarning("{Name}: 为空", name);
                return;
            }

            _logger?.LogInformation("{Name}: 类型={Type}, 连接字符串={ConnectionString}", 
                name, info.Type, string.IsNullOrEmpty(info.ConnectionString) ? "空/未配置" : "***");
        }

        /// <summary>
        /// 启动后运行诊断和测试
        /// </summary>
        private static async Task RunPostStartupDiagnosticsAsync(IHost siloHost)
        {
            try
            {
                _logger?.LogInformation("🔍 开始运行启动后诊断...");

                // 获取诊断服务
                var diagnostic = siloHost.Services.GetService<HorizonGatewayDiagnostic>();
                if (diagnostic != null)
                {
                    _logger?.LogInformation("正在运行网关连接诊断...");

                    // 添加超时控制，避免无限等待
                    var diagnosticTask = diagnostic.RunCompleteDiagnosticAsync();
                    var timeoutTask = Task.Delay(TimeSpan.FromSeconds(15));

                    var completedTask = await Task.WhenAny(diagnosticTask, timeoutTask);

                    if (completedTask == diagnosticTask)
                    {
                        var diagnosticResult = await diagnosticTask;
                        if (diagnosticResult.IsHealthy)
                        {
                            _logger?.LogInformation("✅ 网关诊断通过 - 系统健康");
                        }
                        else
                        {
                            _logger?.LogInformation("⚠️ 网关诊断发现问题 - 这是正常的，网关服务尚未启动");
                        }
                    }
                    else
                    {
                        _logger?.LogWarning("⏰ 网关诊断超时 (15秒) - 继续启动");
                    }
                }

                _logger?.LogInformation("🏁 启动后诊断完成");
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "启动后诊断过程中发生错误");
                // 不抛出异常，避免影响Silo启动
            }
        }


    }

    internal class PaymentCompensationService : IHostedService, IDisposable
    {
        private readonly IServiceProvider _serviceProvider;
        private readonly ILogger<PaymentCompensationService> _logger;
        private Timer _timer;

        public PaymentCompensationService(
            IServiceProvider serviceProvider,
            ILogger<PaymentCompensationService> logger)
        {
            _serviceProvider = serviceProvider;
            _logger = logger;
        }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            _timer = new Timer(DoCompensationQuery, null, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));
            _logger.LogInformation("支付补偿查询服务已启动，间隔5分钟");
            return Task.CompletedTask;
        }

        private void DoCompensationQuery(object state)
        {
            _ = ExecuteCompensationAsync();
        }

        private async Task ExecuteCompensationAsync()
        {
            try
            {
                using var scope = _serviceProvider.CreateScope();
                var callbackService = scope.ServiceProvider.GetService<FlowerPaymentCallbackService>();
                if (callbackService != null)
                {
                    await callbackService.CompensatePendingTransactionsAsync();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "支付补偿查询执行失败");
            }
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            _timer?.Change(Timeout.Infinite, 0);
            _logger.LogInformation("支付补偿查询服务已停止");
            return Task.CompletedTask;
        }

        public void Dispose()
        {
            _timer?.Dispose();
        }
    }
}
