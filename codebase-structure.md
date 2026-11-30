# HundunWorld Codebase Document

> 📁 This document is a project overview. Modules with complex directory structures have been split into independent sub-documents — see section notes for details.

## 1. Tech Stack

- **Language / Runtime**: C# on .NET 10.0; SDK 10.0.300 (from README.md and docs/DEVELOPMENT.md)
- **Build tool**: dotnet CLI / MSBuild; central package versions in Directory.Packages.props
- **Core framework**: Microsoft Orleans 10.0.1, TouchSocket 4.1.1, MemoryPack 1.21.4
- **Client**: Flax Engine 1.12 and Avalonia 11.3.13
- **Database / Cache**: SQL Server, EF Core 10.0.2, Redis
- **Testing**: xUnit 2.9.3, Microsoft.NET.Test.Sdk 18.0.1, Moq 4.20.72

## 2. Project Directory Structure

> 💡 Modules that have been split into sub-documents are marked with `📄 See: [path]` in the directory tree and are not expanded here.
> 💡 The tree below records the server, shared-protocol, test, and client boundaries needed to navigate the repository; detailed client asset trees are intentionally not expanded.

```text
HundunWorld/
├── Horizon.Game.Gateway/             # TouchSocket 游戏网关、会话接入与消息分发
├── Horizon.Game.Gateway.Tests/       # 网关、社交、协议一致性及离线仿真测试
├── Horizon.Game.Core/                # 服务端核心消息处理与玩法规则
├── Horizon.Game.Message/             # 客户端与服务端共享的 MemoryPack 消息契约
├── Horizon.Game.Message.Generator/   # 消息 union 注册源生成器
├── Horizon.Game.World/               # 世界、地图与区域逻辑
├── Horizon.Game.World.Contracts/     # 世界服务共享契约
├── Horizon.Game.ECS/                 # ECS 抽象层
├── Horizon.Game.ECS.Arch/            # Arch ECS 实现与同步规则
├── Horizon.Game.Sim/                 # 确定性仿真逻辑
├── Horizon.DsHost/                   # 无头专用服务器宿主与会话编排
├── Horizon.Orleans.Interface/        # Orleans Grain 接口契约
├── Horizon.Orleans.Grains/           # 角色、社交、世界等 Grain 实现
├── Horizon.Orleans.Silo/             # Orleans 集群宿主
├── Horizon.Core/                     # 服务端公共核心能力
├── Horizon.Entities/                 # 持久化实体定义
├── Horizon.WebApi/                   # 登录授权 Web API
├── HundunWorld/                      # Flax 客户端、游戏源码与资产
├── docs/                             # 架构、协议、开发与玩法文档
└── scripts/                          # 构建、验证与运维脚本
```

## 3. Dev Commands (Core)

> ⚠️ All commands are sourced from project documentation. Each command is annotated with its source.

### Build Commands
```bash
# Source: .github/workflows/minimal-ci.yml > Silo 编译；VALID：2026-11-30 实际构建通过（0 错误）。
# 为避免首次验证超时并隔离 Flax 分发，复用既有还原结果且关闭 CopyToFlax。
dotnet build Horizon.Orleans.Silo/Horizon.Orleans.Silo.csproj -p:BaseOutputPath=bin/Verify/ -p:CopyToFlax=false -v:q --nologo --no-restore

# Source: docs/DEVELOPMENT.md > 新增网络消息的标准流程
dotnet build Horizon.Game.Message
```

### Test Commands
```bash
# Source: docs/DEVELOPMENT.md > 测试与压测
dotnet test Horizon.Game.Gateway.Tests

# Source: .github/workflows/minimal-ci.yml > 网关星球判据
dotnet test Horizon.Game.Gateway.Tests/Horizon.Game.Gateway.Tests.csproj -p:BaseOutputPath=bin/Verify/ -v:q --nologo --filter "FullyQualifiedName~PlanetRegion|FullyQualifiedName~PlanetActorPose|FullyQualifiedName~PlanetReceipt|FullyQualifiedName~PlanetSurfaceMotion|FullyQualifiedName~UnionRegistrationParity|FullyQualifiedName~PlanetWire"
```

### Run / Start Commands
```bash
# Source: docs/DEVELOPMENT.md > 构建与运行
dotnet run --project Horizon.Orleans.Silo
dotnet run --project Horizon.Game.Gateway
```

## 4. Dev Environment (Brief)

### Prerequisites

- .NET SDK 10.0.300 or a compatible .NET 10 SDK
- SQL Server 2019+ and Redis 6+ for full distributed runtime integration
- Flax Engine 1.12 only for client/editor workflows; gateway unit tests target net10.0

### Configuration Notes (Optional)

Server startup order is Silo, then Gateway, then client. The gateway test project directly references the gateway, message, world, simulation, DS host, and Orleans projects, so `dotnet test` also compiles those dependencies.