# 🏔️ Cairn GhostLink — 《孤山独影》局域网多人联机 Mod

> **不再独自攀登神山！** 为原生纯单机攀岩游戏《孤山独影 (Cairn)》打造的**纯局域网 UDP 联机 Mod**。  
> **真实游戏 3D 人物模型实时渲染 · 15 关节点攀爬动作同步 · 开放世界跨区共享 · 一键传送队友汇合 · 无需 Steam，纯离线可用！**

[![Version](https://img.shields.io/badge/Release-v0.5.0-brightgreen.svg)](https://github.com/shixun926-dotcom/Cairn-GhostLink-Coop/releases)
[![Game](https://img.shields.io/badge/Game-Cairn%20(%E5%AD%A4%E5%B1%B1%E7%8B%AC%E5%BD%B1)-blue.svg)](#)
[![Engine](https://img.shields.io/badge/Unity%206-IL2CPP%20%2B%20BepInEx%206-orange.svg)](#)
[![Network](https://img.shields.io/badge/Network-LAN%20UDP%20%7C%20Radmin%20%7C%20ZeroTier-purple.svg)](#)
[![License](https://img.shields.io/badge/License-MIT-lightgrey.svg)](LICENSE)

---

## ✨ 核心亮点

| 特性 | 说明 |
| :--- | :--- |
| 🧗 **原生 3D 角色模型实时渲染** | 直接从游戏主角纯视觉克隆 `SkinnedMeshRenderer` 与附着装备（身体、服装、头发、登山包、攀岩护具），零脚本、零碰撞体、零物理干扰，完美融入游戏原生 URP 光影。 |
| 🦴 **15 关节点全姿态同步** | 实时提取骨盆、胸、头、左右肩/肘/手、左右髋/膝/脚共 15 处骨骼坐标，以毫米级精度压缩至 100 字节 TLV 扩展包，真实还原队友的**贴墙攀爬、抓点、踩点、绳降、坠落与行走**动作。 |
| 🌍 **开放世界跨区域无缝共享** | 深度接入游戏原生 `CairnSceneManager`，将同一开放世界（如 Kami 山）的流式子区域统一映射为同一坐标系，跨区不消失、不闪烁；并支持手动开启“跨场景强制显示”。 |
| 📡 **纯局域网 UDP，完全无需 Steam** | 独立自研低延迟 UDP 同步协议（自适应 10–30Hz 发送速率 + 平滑插值），支持同路由器自动发现，以及 **Radmin LAN / ZeroTier / 蒲公英** 异地组网直连 IP（自带一键粘贴）。 |
| 🧭 **常驻队友状态 HUD + 一键传送** | 屏幕右上角常驻精简状态栏（实时显示队友距离、延迟与 `[攀爬·抓点 / 行走 / 绳降 / 坠落 / 休整]` 状态），头顶 3D 名牌清晰可见；支持在面板中**一键传送到队友身边**快速汇合。 |
| 💾 **100% 存档安全** | 仅同步角色外观、姿态与位置，各自存档进度、体力、岩钉与背包完全独立，绝不破坏或覆盖本地存档。 |

---

## 🚀 30 秒快速上手（玩家版）

### 1. 下载并安装
前往右侧 **[Releases 页面](https://github.com/shixun926-dotcom/Cairn-GhostLink-Coop/releases)** 下载最新压缩包：

- **小白 / 首次安装（推荐）**：下载完整离线直覆包 `孤山独影-局域网联机补丁-GhostLink-v0.5.0.zip`（内置 BepInEx 6 与 Unity 基础库 `unity-libs`，**无需联网下载**）。  
  👉 直接将压缩包内全部文件解压/复制到游戏根目录（与 `Cairn.exe` 同级），提示重复时点**替换**即可！
- **已装 BepInEx 6 的玩家**：下载轻量插件包 `GhostLink-v0.5.0-PluginOnly.zip`，解压到游戏目录 `BepInEx\plugins\GhostLink\` 即可。

### 2. 启动游戏并创建/加入房间
1. 确保两位或多位玩家在同一局域网（同一路由器，或使用 **Radmin LAN / ZeroTier / 蒲公英** 虚拟局域网）。
2. 双击 `Cairn.exe` 启动游戏（首次初始化 BepInEx 约 20–40 秒，若弹出 Windows 防火墙请点**允许访问**，放行 UDP `47770`）。
3. 进游戏后按 **`F6`** 打开/收起联机面板：
   - **设置昵称**：顶部输入昵称点**保存**。
   - **房主**：输入房间名点**创建房间**，把面板顶部自动显示的**本机 IP（优先显示 Radmin `26.x.x.x`）**发给队友。
   - **队友**：在局域网列表中直接点**加入**；若异地组网未自动刷出，点击下方 IP 输入框（或点**粘贴**）填入房主 IP，点**搜索此 IP**，刷出房间后点**加入**。

### 3. 进档同屏与一键汇合
- 双方各自在主菜单点击**继续游戏**或**新游戏**进入同一世界（如 Kami 山），即可立刻看到对方的真实 3D 攀岩角色与右上角实时状态栏。
- 若两人距离较远，按 `F6` 打开面板，在队友右侧点击 **“传送到TA”** 即可瞬间汇合一起爬山！

---

## 🎮 快捷键一览

| 按键 | 功能 |
| :---: | :--- |
| **`F6`** | 打开 / 收起联机控制面板 |
| **`F8`** | 隐藏 / 显示队友 3D 模型 |
| **`F9`** | 异常时手动重新绑定本地角色 |
| **`F7`** | 将当前联机与骨骼诊断信息输出到 `BepInEx\LogOutput.log` |

---

## 🏗️ 技术架构

本项目采用**核心网络层与 Unity 渲染层完全解耦**的架构设计，可直接在无引擎环境下进行多端仿真与自动化回归测试：

```mermaid
flowchart LR
    subgraph Local["本地玩家 (Cairn IL2CPP)"]
        PM["PawnManager / Animator<br/>15 关节点 + 状态位"] --> CB["CairnBridge"]
        CSM["CairnSceneManager<br/>World / Zone / Standalone"] --> CB
        CB --> LPB["LocalPlayerBinder"]
    end

    subgraph Core["GhostLink.Core (纯 .NET Standard 2.1)"]
        LPB --> NS["NetworkSession<br/>UDP Mesh + 房间大厅 + 自适应速率"]
        NS <-->|"GHLK v2 协议<br/>SceneTag(6B) + 15骨骼TLV(94B)"| UDP(("LAN / Radmin<br/>UDP 47770"))
        NS --> SB["SnapshotBuffer<br/>延迟插值与外推"]
    end

    subgraph Remote["远端队友呈现 (GhostViewManager)"]
        SB --> Clone["纯视觉克隆 SkinnedMeshRenderer<br/>+ 15 骨骼链 3D 实时驱动"]
        SB --> HUD["右上角常驻实时状态 HUD<br/>+ 3D 头顶名牌"]
    end
```

### 关键工程难题与解决方案
1. **IL2CPP 代码裁剪导致 IMGUI 输入框崩溃**：《孤山独影》发行版裁剪了 `UnityEngine.GUI.DoTextField` 与 `Toggle`，我们用纯 `GUI.Button + Event.current` 实现了零裁剪依赖的输入与剪贴板粘贴组件。
2. **攀爬与行走模式切换导致绑定丢失**：放弃通用 `CharacterController` 探测，直接桥接游戏原生 `PawnManager.Instance` 与 `PawnControllerSwitcher`，在行走、攀爬、悬垂、绳降、坠落、休整全模式下稳定提取骨骼与真实速度。
3. **纯视觉安全克隆**：不直接 `Instantiate` 主角节点（避免触发 `Obi` / `MagicaClothV2` / `Wwise` / 玩法控制器冲突），而是重建纯 `Transform` 骨骼树并重绑定 `SkinnedMeshRenderer.bones` 与 `MeshRenderer` 装备，既保留原生画质，又绝对零崩溃、零物理干扰。
4. **国内离线开箱即用**：完整发行包内置 `BepInEx\unity-libs`，彻底解决国内直连 `unity.bepinex.dev` 下载超时问题。

---

## 🛠️ 源码结构与自行编译（开发者）

```text
GhostLink/
├── src/
│   ├── GhostLink.Core/    # 纯 .NET 网络核心（UDP 协议 v2、房间大厅、15骨骼 TLV、自适应速率、快照插值）
│   ├── GhostLink.Unity/   # BepInEx 6 IL2CPP 插件（CairnBridge、原生模型克隆驱动、无裁剪 UI 面板）
│   └── GhostLink.Sim/     # 脱离游戏的自动化测试与多端仿真工具（selftest / networktest / roomtest）
├── config/                # 默认联机配置 ghostlink.json
├── docs/                  # 协议规范与集成文档
└── release/               # 构建、安装与发布脚本
```

### 编译要求
- [.NET SDK 8.0+](https://dotnet.microsoft.com/download)
- 已安装 BepInEx 6 (IL2CPP) 并生成 `BepInEx\interop` 的《孤山独影》游戏目录

### 编译命令
```bash
# 编译 IL2CPP Release 插件
dotnet build src/GhostLink.Unity/GhostLink.Unity.csproj -c Release \
  -p:Il2Cpp=true \
  -p:GameDir="E:\gsdy\GAME13253" \
  -p:ManagedDir="E:\gsdy\GAME13253\BepInEx\interop" \
  -p:BepInExDir="E:\gsdy\GAME13253\BepInEx"

# 运行核心协议与房间回归测试
dotnet build src/GhostLink.Sim/GhostLink.Sim.csproj -c Release
./src/GhostLink.Sim/bin/Release/net10.0/GhostLink.Sim.exe selftest
./src/GhostLink.Sim/bin/Release/net10.0/GhostLink.Sim.exe networktest
./src/GhostLink.Sim/bin/Release/net10.0/GhostLink.Sim.exe roomtest
```

---

## 🤝 参与贡献 & 免责声明
- 欢迎提交 Issue 与 Pull Request，一起完善更多联机体验（如共享岩钉标记、绳索视觉同步、表情互动等）。
- 本项目为开源非商业性质的玩家联机 Mod，不包含任何游戏本体文件，请支持《孤山独影 (Cairn)》原作开发团队 The Game Bakers。
- 基于 [MIT License](LICENSE) 开源。
