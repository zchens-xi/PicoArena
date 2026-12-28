# PicoArena — PICO 4 Ultra 多人 MR 能量对战工程

当前工作区（`/home/zchen/Projects/PICO_game`）唯一对应 **PicoArena** 项目（HADO 风格 MR 空间锚点能量弹射击 + 护盾格挡 + PvE 假人训练 + 3v3 联机与 Web 第一视角赛事控台）。

## 目录结构

- `PicoArena/`（软链至 `repo/PICO开发/PicoArena`）：Git 跟踪的主源码目录（同步 Gitee `walker_zjl/working-directory` `dev` 分支）
  - `Assets/Scripts/ArenaProbe.cs`：PICO 4 Ultra 视频透视（VST）与空间锚点校准
  - `Assets/Scripts/ArenaSpace.cs`：共享空间锚点与对战场地坐标系
  - `Assets/Scripts/ArenaPractice*.cs`：核心能量球发射、护盾（`shieldHp`）、花瓣血量、PvE 假人布阵/AI 对战、3v3 联机与桌面预览输入
  - `Assets/Editor/PicoArenaSetup.cs`：场景自动配置与 Android / Linux / Windows 命令行构建入口
- `server/`：3v3 局域网/云端房间控制服务器与 Web 第一视角实时监控面板（`arena_server.py`、`dashboard.html`）
- `PicoArenaProj/`：Android 构建工作区（保留独立预热 `Library/` 缓存与已安装的 `Packages/com.unity.xr.picoxr` SDK 3.1.0，输出 `Builds/PicoArena-MR.apk`）
- `PicoArenaLinux/`：Linux 桌面端预览工作区（保留独立预热 `Library/` 缓存，输出 `Builds/Linux/PicoArena.x86_64`）
- `repo/PICO开发/文档/`：HADO MR 官方资料索引与开发技术文档
- `unity/2022.3.62f1/`：Unity 2022.3.62f1 Linux Editor + Android Build Support（OpenJDK 11 + NDK r23b + SDK API 34）
- `tools/`：命令行构建、双端代码同步、真机烧录与 Fedora 兼容脚本

共享空间锚点已接入 PICO Unity Integration SDK 3.1.0（包版本 3.1.2），代码路径已就绪，`PXR_ProjectSetting.sharedAnchor` 保持开启，**待两台 PICO 4 真机验证**。验证完成前，现场定位继续推荐已验证的离线 ArUco 标定码方案。

## 常用命令

```bash
cd ~/Projects/PICO_game

# 1) 修改 PicoArena/Assets 后，增量构建 Linux 桌面预览版
./tools/build_linux.sh

# 2) 启动桌面端预览（WASD 移动 + 鼠标瞄准/左键发射 + 右键护盾）
./play_lan_pc.sh

# 3) 启动 3v3 控制服务器与 Web 监控面板
./server/start_server.sh

# 4) 增量构建 PICO 4 Ultra 真机 MR 安装包（Builds/PicoArena-MR.apk）
./tools/build_android.sh

# 5) 通过 USB / 无线 ADB 安装并启动到 PICO 4 Ultra 头显
./tools/deploy_pico.sh
```

## GitHub Actions CI 与 Unity 许可配置

本仓库 `.github/workflows/ci.yml` 按严格串行顺序执行 4 个 CI Job，避免并发占用单个 Unity Personal 席位：

1. `python-tests`：`server/test_server.py` 与 `server/` / `PicoArena/Server/` 一致性校验
2. `unity-editmode-tests`（`needs: [python-tests]`）：Unity `2022.3.62f1` EditMode 单元测试
3. `linux-build-and-e2e`（`needs: [python-tests, unity-editmode-tests]`）：Linux Standalone 构建与 Xvfb 多实例联机验收
4. `android-pico-build`（`needs: [python-tests, linux-build-and-e2e]`）：Android ARM64 PICO SDK 3.1.0 APK 构建与清单校验

### Unity Personal 云端激活说明（GameCI 原生 `personal` 模式）

Unity 已停止对 Personal 免费账号提供离线手动激活，请勿使用离线激活文件流程；在仓库 **Settings → Secrets and variables → Actions** 中配置：

- `UNITY_EMAIL`：用于 CI 的 Unity ID 邮箱（需关闭两步验证 2FA，且为账号密码登录而非第三方社交登录）
- `UNITY_PASSWORD`：对应的 Unity ID 密码（当该 Secret 非空且未设置 `UNITY_SERIAL` 时，工作流自动通过 `UNITY_LICENSING_METHOD=personal` 激活，并在每个 Job 结束时自动归还席位；同时会忽略 `UNITY_LICENSE` 以防覆盖 `personal` 模式）
- 可选付费席位：`UNITY_SERIAL`（Pro/Plus 序列号）或 `UNITY_LICENSE`（仅适用于 Enterprise/Industry 席位，仅在 `UNITY_PASSWORD` 为空时生效）
