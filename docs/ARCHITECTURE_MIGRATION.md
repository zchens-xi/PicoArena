# PicoArena 架构解耦迁移方案与进度文档

> **分支**：`refactor/decoupled-architecture`（基于 GitHub `main` `9a0ddf2a` 渐进式演进）  
> **迁移策略**：Strangler Fig（绞杀者模式）——每一步保持 **100% 行为零回归、双平台编译 0 错误、全部单元测试与双目录校验全绿**，不推倒重写，分阶段把“外松内紧”的原型架构演进为编译期可强制守卫的分层架构。

---

## 一、迁移背景与现状诊断

在 `main`（以及 Gitee `master` 主线）上，PicoArena 已形成一套功能完备的原型，但随着 MR 领域展开、3v3 联机、FPV 图传、PC AR 导播、程序化 3D 建模与 48 kHz 空间音效持续叠加，两处核心耦合点已成为后续维护与协作的主要瓶颈：

| 维度 | 迁移前现状（`main` 基线） | 主要架构痛点 |
|---|---|---|
| **Unity 运行时程序集** | 16 个运行时 `.cs`（~13,567 行）全部平铺在 `PicoArena/Assets/Scripts/`，编译在单一 `PicoArena.asmdef` 下并直接引用 `Unity.XR.PICO` | 任何辅助模块都可以不受限制地反向引用业务上帝类或厂商 SDK；无编译期分层边界；`PicoArena.Spatializer` 被迫引用整个 `PicoArena` 程序集 |
| **Unity 核心业务类** | `ArenaPractice` 通过 6 个 `partial class` 文件拆分（`ArenaPractice.cs` / `.Flow.cs` / `.Pve.cs` / `.Multiplayer.cs` / `.HadoJuice.cs` / `.Desktop.cs`，合计 ~5,323 行、150+ 实例字段） | 属于“物理拆文件、逻辑未解耦”的上帝类，状态机、PvE AI、联机、特效、桌面输入网状互读互写私有字段 |
| **关键跨模块硬耦合** | `HoldDeployTracker` 内嵌在依赖 `PXR_MixedReality` 的 `ArenaProbe.cs`；`PracticeStage.cs` 直接调用 `ArenaAudio.Active`；`ArenaAudio.cs` 直接 `FindObjectOfType<ArenaProbe>()`；8 个领域枚举散落在 5 个业务文件中 | 无法脱离 PICO SDK 单独复用或单测视觉、音频、网络或状态机逻辑 |
| **Python 服务端** | `server/arena_server.py` 单文件 2,725 行（且需与 `PicoArena/Server/` 镜像同步） | 单文件混装协议常量/结构体、3D 数学、LAN 网卡枚举、数据模型、房间状态机、Bot AI/弹道物理、UDP 收发、HTTP/SSE/MJPEG 控制台与 CLI |

---

## 二、目标分层架构蓝图

### 2.1 Unity 客户端目标程序集 DAG（无环单向依赖）

```mermaid
flowchart TD
    Core["PicoArena.Core\n(纯数学 / 领域枚举 / 状态机 / 契约接口与事件总线)\n[ZERO PICO SDK]"]
    Audio["PicoArena.Audio\n(48kHz 程序化合成 / 3D 空间混音)\n[ZERO PICO SDK]"]
    Visuals["PicoArena.Visuals\n(程序化 3D 网格 / 场景与护盾呈现)\n[ZERO PICO SDK]"]
    Network["PicoArena.Network\n(UDP/HTTP V2+ 同步 / FPV 图传采集)\n[ZERO PICO SDK]"]
    Spatializer["PicoArena.Spatializer\n(Android-only PICO Audio 桥接)\n[Pico.Spatializer]"]

    Gameplay["PicoArena.Gameplay (Phase 3 目标)\n(MatchFlow / Combat / PveDirector / HadoJuice / InputAdapter)"]
    Director["PicoArena.Director (Phase 4 目标)\n(PC AR 导播寻像监控台)"]
    Platform["PicoArena / Platform Shell\n(ArenaProbe MR 锚点壳 + 场景绑定入口)\n[Unity.XR.PICO]"]

    Audio --> Core
    Visuals --> Core
    Network --> Core
    Spatializer --> Audio

    Gameplay --> Core
    Gameplay --> Audio
    Gameplay --> Visuals
    Gameplay --> Network

    Director --> Core
    Director --> Visuals
    Director --> Network

    Platform --> Core
    Platform --> Audio
    Platform --> Visuals
    Platform --> Network
    Platform --> Gameplay
    Platform --> Director
```

### 2.2 Python 服务端目标分层包结构

```mermaid
flowchart LR
    Protocol["protocol.py\n协议常量/结构体/清洗"]
    Math3D["math3d.py\n左手 Y-up 四元数/向量"]
    Models["models.py\nRoomRules/Player/Orb/Device"]
    Room["room.py\nArenaRoom 权威状态机"]
    Sim["simulation.py\nDemo Bot AI + 弹道碰撞"]
    Net["network.py\nLAN 网卡与广播发现"]

    Transport["Phase 4 目标:\nudp_transport.py\nhttp_api.py\nfpv_relay.py\ndevice_registry.py"]
    Entry["arena_server.py\nCLI 入口与向后兼容门面"]

    Math3D --> Protocol
    Models --> Protocol
    Models --> Math3D
    Room --> Protocol
    Room --> Models
    Sim --> Protocol
    Sim --> Math3D
    Sim --> Models
    Sim --> Room

    Transport --> Room
    Transport --> Sim
    Transport --> Net
    Entry --> Transport
```

---

## 三、本分支已完成迁移清单（Phase 1 & Phase 2）

本分支已落地**编译期程序集边界**与**服务端核心领域抽离**，且全部通过本地与跨平台编译校验：

### 3.1 Unity 侧已迁出 4 个零 SDK 依赖的独立程序集

| 程序集（`.asmdef`） | 目录 | 包含文件 | 依赖项 | 已切断的耦合 |
|---|---|---|---|---|
| **`PicoArena.Core`** | `PicoArena/Assets/Scripts/Core/` | `ArenaSpace.cs`、`HoldDeployTracker.cs`、`ArenaDomainTypes.cs`、`ArenaContracts.cs`、`AssemblyInfo.cs` | **无**（零 PICO SDK） | 将 `HoldDeployTracker` 从依赖 `PXR_MixedReality` 的 `ArenaProbe.cs` 抽离；将散落于 5 个文件的 8 个领域枚举统一收口；定义 `IArenaAnchorProvider`、`ArenaDomainRegistry` 与 `ArenaAudioEvents` 契约 |
| **`PicoArena.Audio`** | `PicoArena/Assets/Scripts/Audio/` | `ArenaAudio.cs`、`AssemblyInfo.cs` | `PicoArena.Core`（零 PICO SDK） | 移除 `ArenaAudio` 对 `ArenaProbe` 的直接依赖与 `FindObjectOfType<ArenaProbe>()`，改为通过 `IArenaAnchorProvider` / `ArenaDomainRegistry` 订阅；同时注册 `ArenaAudioEvents.OrbFlightWhoosh` |
| **`PicoArena.Visuals`** | `PicoArena/Assets/Scripts/Visuals/` | `HadoMeshFactory.cs`、`PracticeStage.cs`、`AssemblyInfo.cs` | `PicoArena.Core`（零 PICO SDK / 零 Audio） | 将 `PracticeStage.cs` 中唯一对 `ArenaAudio.Active?.PlayOrbFlightWhoosh(...)` 的耦合替换为 `ArenaAudioEvents.RaiseOrbFlightWhoosh(...)` |
| **`PicoArena.Network`** | `PicoArena/Assets/Scripts/Network/` | `ArenaLanSync.cs`、`ArenaFpvCapture.cs`、`AssemblyInfo.cs` | `PicoArena.Core`（零 PICO SDK / 零 Visuals） | 协议与图传采集完全独立于玩法与平台 SDK |
| **`PicoArena.Spatializer`**（收窄依赖） | `PicoArena/Assets/Scripts/Spatializer/` | `PicoAndroidSpatializerBridge.cs` | `PicoArena.Audio` + `Pico.Spatializer` | **不再引用整个 `PicoArena` 主程序集**，仅桥接音频层与 Android PICO Spatializer |

> **场景与资产安全保障**：
> - `ArenaProbe.unity` 场景直接绑定的 `ArenaProbe.cs`（GUID `488961aa...`）与 `ArenaPractice.cs`（GUID `1a270c16...`）保持原位、GUID 未改动；
> - 迁入子目录的既有脚本均与对应 `.cs.meta` 成对 `git mv`，保留原有资产 GUID；
> - `ArenaProbe` 已实现 `IArenaAnchorProvider` 并在全平台 `OnEnable` / `OnDisable` 中注册/注销 `ArenaDomainRegistry`。

### 3.2 Python 服务端已抽离 6 个独立模块

- 新增模块化包 `server/picoarena_server/`（同步镜像至 `PicoArena/Server/picoarena_server/`）：
  - `protocol.py`：Wire V2+ 常量、76B/40B/18B 结构体、场地边界与数值清洗
  - `math3d.py`：Unity 左手 Y-up 四元数与向量变换
  - `network.py`：LAN 网卡与广播地址发现（RFC1918 优先排序）
  - `models.py`：`RoomRules`、`PlayerState`、`DeviceInfo`、`FpvSlot`、`EnergyOrb`、`ImpactEffect`、`default_spawn_pose`
  - `room.py`：`ArenaRoom` 3v3 权威房间状态机（零 `socket` / `http` 依赖）
  - `simulation.py`：`tick_demo_bots`、`tick_orbs`（零 `socket` 依赖，通过回调注入广播/中继）
- **`server/arena_server.py` 体积从 `2,725` 行缩减至 `1,649` 行（缩减 ~39.5%）**，并通过门面 re-export 保持 `import arena_server` 与 CLI `python3 server/arena_server.py` **100% 向后兼容**。
- 新增架构边界自动化测试：
  - 服务端：`server/test_modular_arch.py`（含 AST 导入检查，强制保证 `protocol` / `math3d` / `models` / `room` / `simulation` 永不引入 `socket` / `http` / `urllib` / `fcntl`，以及 `server/` ↔ `PicoArena/Server/` 全目录一致校验）
  - Unity：`PicoArena/Assets/Tests/EditMode/ArchitectureBoundaryTests.cs`（通过反射断言 4 个新程序集的引用边界与 `ArenaAudioEvents` / `ArenaDomainRegistry` 契约）
- 更新 `tests/e2e/helpers.py` 支持递归扫描 `Assets/Scripts/` 子目录，更新 `.github/workflows/ci.yml` 增加对 `picoarena_server/` 和 `test_modular_arch.py` 的双目录 parity 校验。

---

## 四、尚未迁移部分与后续分阶段路线图（Phase 3 – Phase 5）

本分支有意停在**地基稳固、零风险边界清晰**的 Phase 2 节点，以下重型业务拆解按优先级留待后续 PR 渐进推进：

### Phase 3：拆解 `ArenaPractice` 上帝类（高收益，建议按子系统逐个 PR 迁移）

当前留在 `PicoArena/Assets/Scripts/` 根目录的 6 个 `ArenaPractice*.cs`（~5,323 行）仍共享单一 `MonoBehaviour` 实例状态。建议拆分为独立组合对象（先在 `PicoArena` 内做组合抽离，稳定后再迁入 `PicoArena.Gameplay.asmdef`）：

| 步骤 | 源 partial 文件 | 目标独立类 | 抽离边界与状态归属 |
|---|---|---|---|
| **3.1** | `ArenaPractice.Desktop.cs`（264 行） | `DesktopInputAdapter : IArenaInputSource` | 将 WASD/Jump/Crouch/鼠标瞄准/快捷键与 VR 手柄输入抽象为统一每帧快照 `ArenaInputFrame`，彻底消除 `isDesktop` 分支散落 |
| **3.2** | `ArenaPractice.HadoJuice.cs`（815 行） | `HadoJuicePresenter` + `HadoBuildConfig` | 持有 `currentBuild`、`ultMeter`、`overclockUntil`、3D 飘字、护腕蓄力视觉与能量道具；仅订阅战斗事件（`OnHit` / `OnShieldBlock` / `OnKo`），不再直接读写 `pveOpponents` 或 `lanSync` |
| **3.3** | `ArenaPractice.Pve.cs`（810 行） | `PvePracticeDirector` | 持有 `pveOpponents`、`savedDummySpots`、假人放置准星与波次状态；依赖 `IArenaAnchorProvider` 与 `PracticeStage`，通过事件通知 `MatchFlowController` 胜负/KO |
| **3.4** | `ArenaPractice.Multiplayer.cs`（790 行） | `MultiplayerMatchCoordinator` | 封装 `ArenaLanSync` 与 `ArenaFpvCapture` 生命周期、远端玩家同步、3v3 房间加入/退房与受击上报；通过只读快照向 HUD/Juice 暴露 `localPetals` 与倒计时 |
| **3.5** | `ArenaPractice.Flow.cs`（1,188 行） + `ArenaPractice.cs`（1,456 行） | `MatchFlowController` + `CombatOrbSystem` + 薄壳 `ArenaPractice` | `ArenaPractice` 最终瘦身为 <300 行的 Unity 场景装配根（Composition Root），仅负责装配各子系统并在 `Update()` 中按序驱动 |

### Phase 4：服务端传输层解耦 & 导播端独立程序集

1. **Python 服务端剩余 `ArenaServer`（1,649 行）拆分为 4 个模块**：
   - `picoarena_server/device_registry.py`：LAN 设备在线表与 `0x14 CLIENT_ANNOUNCE` TTL 清理
   - `picoarena_server/fpv_relay.py`：`FpvSlot` 内存帧池、条件变量阻塞等待与 MJPEG/JPEG 编码输出
   - `picoarena_server/udp_transport.py`：UDP 报文分发、1 Hz Discovery Beacon 广播、端口冲突回退绑定
   - `picoarena_server/http_api.py`：HTTP REST 路由表、SSE 推送流与 `dashboard.html` 托管（同时建议将 `dashboard.html` 拆分为 `static/css` + `static/js` 模块或保持零构建内联但模块化分段）
2. **Unity 导播端抽离**：
   - 将 `ArenaDirectorMonitor.cs`（1,945 行）拆分为 `SpectatorDtos.cs`、`DirectorCameraRig.cs`、`DirectorArOverlay.cs`、`DirectorHudPanel.cs`，独立成 `PicoArena.Director.asmdef`（依赖 `Core` / `Visuals` / `Network`，不依赖 `Unity.XR.PICO`）。

### Phase 5：与 Gitee `master` 主线的差异对齐

> 注意：远端 Gitee `master`（截至 `d2419188`）独立演进了若干内容（如 Quaternius `TrainingOpponent.fbx` 模型导入器 `PracticeOpponentImporter.cs`、独立 SQLite 房间号服务 `Server/room_codes.py`、头显授权投屏展示等）。

在向团队 Gitee 主仓回合并前，建议按以下方式分层挑拣而非直接覆盖：
- `TrainingOpponent.fbx` 与 `PracticeOpponentImporter.cs` 可作为可选外部资产接入 `PicoArena.Visuals`（保留程序化 `HadoMeshFactory` 作为兜底）；
- `room_codes.py` 可作为独立微服务保留在 `server/room_codes.py`，不耦合进 `picoarena_server/room.py`。

---

## 五、架构守卫红线与验证命令

后续在任何分支上继续推进迁移时，请遵守以下 4 条硬性约束：

1. **单向依赖红线**：`Core`、`Audio`、`Visuals`、`Network` 严禁引用 `Unity.XR.PICO` 或反向引用 `PicoArena`；`picoarena_server/{protocol,math3d,models,room,simulation}.py` 严禁导入 `socket` / `http` / `urllib` / `fcntl`。
2. **Unity GUID 保护**：任何已挂载在 `ArenaProbe.unity` 场景上的脚本（`ArenaProbe.cs`、`ArenaPractice.cs`）不要更改 `.meta` GUID；移动脚本必须连同 `.cs.meta` 一起 `git mv`。
3. **服务端双目录同步**：修改 `server/` 后务必同步到 `PicoArena/Server/`，CI 与 `test_modular_arch.py` 会强制校验逐字节一致。
4. **本地快速验证命令**：
   ```bash
   # 1. 服务端全量单元测试 + 架构边界测试 + 双目录 parity 检查
   python3 -m unittest discover -s server -p "test_*.py" -v

   # 2. Unity EditMode 单元测试（含 ArchitectureBoundaryTests）
   # （云端由 .github/workflows/ci.yml 自动在 Unity 2022.3.62f1 上运行 EditMode + Linux E2E + Android ARM64）
   ```
