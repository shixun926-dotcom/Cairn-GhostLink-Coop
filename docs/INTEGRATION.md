# 接入指南

目标：把 GhostLink 接到一款 Unity 单机游戏（本文以《孤山独影》/ Cairn 为例）上，只读位置、只画占位体、不改游戏逻辑。

---

## 1. 编译

核心库 `GhostLink.Core` 只依赖 netstandard2.1 BCL，`dotnet build` 即可（已验证：0 警告 0 错误）。难点在 `GhostLink.Unity`，它需要 Unity 与 BepInEx 的程序集引用。

### 1.1 独立 csproj（推荐）

在 `GhostLink.Unity` 同目录放一个 csproj，用 MSBuild 变量指向游戏目录：

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>netstandard2.1</TargetFramework>
    <LangVersion>9.0</LangVersion>
    <AssemblyName>GhostLink.Unity</AssemblyName>
    <GameDir>C:\Program Files (x86)\Steam\steamapps\common\Cairn</GameDir>
    <ManagedDir>$(GameDir)\Cairn_Data\Managed</ManagedDir>
    <BepInExDir>$(GameDir)\BepInEx</BepInExDir>
  </PropertyGroup>

  <ItemGroup>
    <ProjectReference Include="..\GhostLink.Core\GhostLink.Core.csproj" />
  </ItemGroup>

  <ItemGroup>
    <Reference Include="BepInEx"><HintPath>$(BepInExDir)\core\BepInEx.dll</HintPath><Private>false</Private></Reference>
    <Reference Include="UnityEngine"><HintPath>$(ManagedDir)\UnityEngine.dll</HintPath><Private>false</Private></Reference>
    <Reference Include="UnityEngine.CoreModule"><HintPath>$(ManagedDir)\UnityEngine.CoreModule.dll</HintPath><Private>false</Private></Reference>
    <Reference Include="UnityEngine.IMGUIModule"><HintPath>$(ManagedDir)\UnityEngine.IMGUIModule.dll</HintPath><Private>false</Private></Reference>
    <Reference Include="UnityEngine.PhysicsModule"><HintPath>$(ManagedDir)\UnityEngine.PhysicsModule.dll</HintPath><Private>false</Private></Reference>
  </ItemGroup>
</Project>
```

`Private=false` 很关键：Unity 与 BepInEx 的程序集**不能**复制进插件目录，否则会加载出第二份 UnityEngine 导致整个游戏崩。

把 `GhostLink.Core.dll` 与 `GhostLink.Unity.dll` 一起放进 `BepInEx/plugins/GhostLink/`。

### 1.2 直接放进 Unity 工程

若不打算用 BepInEx，而是做一个独立的 Unity 演示工程：把 `GhostLink.Core` 的源码与 `GhostLink.Unity` 的源码一起放进 `Assets/`，并在任意启动脚本里调用 `GhostLinkRuntime.Install(path, info, warn)`。此时 `GhostLinkPlugin.cs` 会因为缺少 BepInEx 而编译失败，排除它即可。

### 1.3 IL2CPP

IL2CPP 构建同样可用，但需要 BepInEx 6（Il2CppInterop）而不是 BepInEx 5，引用换成 `BepInEx.Unity.IL2CPP.dll`。代码不需要改动，但两点要实测：`FindObjectsOfType` 的可见性、以及 IMGUI 名牌在 IL2CPP 下的渲染开销。

---

## 2. 三个接入点

整个接入只有三处，且都是替换实现而非改核心：

| 接入点 | 接口 | 默认实现 | 何时需要换 |
|---|---|---|---|
| 位置来源 | `ILocalPlayerSource` | `LocalPlayerBinder`（CharacterController / Player 标签） | 玩家对象既不挂 CharacterController 也没标签 |
| 场景标识 | `ISceneProvider`（可选） | `LocalPlayerBinder` 已实现（场景名哈希 + visit） | 换用自定义位置来源后需要一并实现，否则跨区会错位 |
| 呈现方式 | `IGhostSink` | `GhostViewManager`（胶囊 + 名牌） | 想换成游戏内角色模型或骨骼同步 |
| 同步字段 | 状态包 TLV 扩展块 | 只用 type 4（场景标签） | 要加四肢、装备、体力等 |

### 2.1 位置来源

`LocalPlayerBinder` 的三级策略：

1. `bindMode = "ByName"` 且 `localPlayerNameHint` 非空 → 按对象名片段匹配
2. 场景内**唯一** `CharacterController` → 直接用
3. 多个候选 → 取距主相机最近、且 60m 内的那个
4. 兜底 → `Player` 标签对象
5. 都失败 → 每 1.5 秒重试（通常是因为还没进游戏场景）

按 F9 可随时强制改绑"距相机最近的角色控制器"。绑定成功会打印对象的层级路径，**用它核对绑错没绑错**——绑到 NPC 上会导致幽灵位置跟着 NPC 跑，这是最常见的"看起来在工作其实错了"的情形。

若目标游戏用自定义角色控制器，写一个实现即可（约 20 行）：

```csharp
public sealed class CairnPlayerSource : ILocalPlayerSource
{
    private Transform _player;

    public bool TryGetPose(out Vec3 pos, out Quat rot, out Vec3 vel, out PlayerFlags flags)
    {
        pos = Vec3.Zero; rot = Quat.Identity; vel = Vec3.Zero; flags = PlayerFlags.None;
        if (!TryResolve()) return false;
        Vector3 p = _player.position;
        Quaternion q = _player.rotation;
        pos = new Vec3(p.x, p.y, p.z);
        rot = new Quat(q.x, q.y, q.z, q.w);
        return true;
    }

    private bool TryResolve() { /* 反射或按名字找一次并缓存 */ return _player != null; }
}
```

速度字段可以留零：速度只用于"渲染时刻超前最新快照"时的短距离外推，留零最多让对端在丢包时多停 250ms。

### 2.2 呈现方式

默认占位体刻意不加载游戏角色预制体：跨版本引用极易失效，而验证联机是否打通不需要好看的模型。要换成真实模型时，只需改 `GhostViewManager.CreateVisual` 一处——`IGhostSink` 只约定"给位置就放对象"。

有两点必须保留：

- **不能给幽灵加碰撞体或刚体**。本作的攀爬物理对额外碰撞体极其敏感，一个 CapsuleCollider 就足以把玩家弹飞。代码里已经 `enabled = false` 并 `Destroy`。
- **不能在幽灵上挂游戏自己的逻辑组件**（角色控制器、动画状态机），否则会触发未被初始化的状态。

### 2.3 同步字段

加字段只改 TLV：

```
extLen | {type=1, len=48, 四组手脚坐标} | {type=3, len=8, 体力/体温}
```

接收端 `PeerPose.Ext` 是原始字节，解析放在渲染层。**未知 type 必须跳过**，否则新旧版本混连会互相丢包。

注意 `extLen` 上限 128 字节，而场景标签已占用 6 字节；留给自定义字段约 122 字节。超过这个量级应改走预留的 `Reliable` 通道，而不是塞进状态包。

---

## 3. 坐标与场景

- **单场景游戏**：不实现 `ISceneProvider` 也能正常工作，状态包不带场景标签，行为与 v0.1 完全一致。
- **多场景游戏**：实现 `ISceneProvider`，返回 `(sceneId, visit)`。`sceneId` 必须是**跨机一致的**哈希（用 `StableHash.Fnv1a16(场景名)`，不要用 `string.GetHashCode()`，它每进程随机化）；`visit` 每次进入场景自增，用于区分"重进同一场景"。
- 会话层收到 `visit` 变化会**清空该对端的快照缓冲**，因此位置跳变不会被插值成一条穿越地形的轨迹（自检里可观测：`BufferedSnapshots` 从 N 回落到 1）。
- `sceneId` 与本地不同时，渲染层直接隐藏该幽灵，不做坐标换算。若游戏使用分区局部坐标系，需要在 TLV 里额外携带局部原点并自行换算。
- 幽灵挂在 `DontDestroyOnLoad` 的根下，过场后不会自动消失；位置仍按世界坐标更新，跨场景期间被隐藏。

---

## 4. 排查清单

| 现象 | 首要怀疑 | 处理 |
|---|---|---|
| 日志没有"已绑定本地玩家" | 还在菜单/加载场景；玩家对象不是 CharacterController | 等进场景；F9 手动绑；改 `bindMode=ByName` |
| 双方日志都有绑定，但互相看不见 | 防火墙入站被拦；`manualPeers` 没写对方 | 先用 `Sim link` 模式验证网络；确认规则勾了"公用网络" |
| 只单向可见 | 单向入站被拦，或一方 `playerName` 端口写错 | 两端都检查 `port` 与防火墙 |
| 幽灵在原点不动 | 对端未绑定本地玩家（没采到位置就不发包） | 看对端日志 |
| 幽灵抖动/瞬移 | `interpDelayMs` 过小或 `tickRate` 过低 | 直连 80ms，VPN 120–150ms；开 `adaptiveTick` 或把 tick 提到 25–30 |
| 日志出现"协议版本不匹配" | 两端 dll 版本不一致 | 同步替换 `GhostLink.Core.dll`，版本号见启动日志 |
| 对方明明在线但看不见 | 双方 `sceneId` 不同（跨场景被隐藏） | 按 F7 看 `位置=... scene:xxxx`，核对场景哈希 |
| 幽灵卡住 1 秒以上然后跳 | 丢包 | 正常降级；开 `adaptiveTick` 让速率自适应，或查 VPN 质量 |
| 幽灵显示 `[延迟]` | 超过 `staleMs` 未收到更新 | 查对端是否卡死/断线 |
| 游戏明显掉帧 | `maxPeers` 过大或 IMGUI 名牌过多 | 降到 4；关 `showNameplates` |
| 启动即报"端口被占用" | 同机双开 | 两个实例用不同 `port` |
| F7/F8/F9 无反应 | 游戏使用新输入系统独占 | `enableHotkeys=false`，改配置文件 |

---

## 5. 从"看见"到"交互"：演进路径

当前是无权威的纯呈现层。要加交互，按这个顺序推进会比较稳：

1. **先加状态，不加判定**：把可交互物的状态也做成广播（谁踩了哪块岩壁、哪根岩钉被用了）。此时仍是"各自演各自的"，但已经能暴露一致性问题的严重程度。
2. **引入权威**：选一端当 host（或独立 headless 进程），只有 host 对可交互物做判定，其余端提交意图并接受结果。传输层不用改，只需在 `NetworkSession` 上叠一层 `IReplicationPolicy`：普通对端只发 `State`，host 额外广播裁决结果。
3. **加可靠通道**：交互请求不能丢，此时才启用 `Protocol.BuildReliable` / `ReliableAck`（报文字段已定，需要补发送队列、重传定时器、去重窗口）。当前状态包永远走不可靠通道。
4. **加鉴权**：`Hello` 的 `caps` 位后面可扩共享密钥的 HMAC，防止虚拟局域网里有人乱入。当前实现任何知道端口的人都能加入。

第 2 步是质变：一旦有权威，就要处理"客户端预测错误"（你抓到了岩点但 host 说没抓到）。对本作这类高精度物理操作，这是体验上最贵的一块，建议先用"弱交互"（只有视觉反馈、不参与物理）验证接受度再往下做。

---

## 6. 合规与风险

- 本组件**不包含**任何 DRM 绕过、授权校验改写、游戏资源分发。它只读取内存中的公开对象位置并渲染占位体，前提是玩家持有正版副本。
- 它不接入 Steam 网络，也不使用任何 AppID，因此不涉及 Steamworks 条款下的 AppID 滥用问题。
- 修改运行中的商业游戏仍可能违反游戏 EULA 中关于反向工程/修改的条款。分发此类插件前请自行确认权利人态度；仅自用与私下小范围使用的风险显著低于公开发布。
- 不要把监听端口暴露到公网：无鉴权、无加密，任何知道端口的人都能注入伪造状态。
