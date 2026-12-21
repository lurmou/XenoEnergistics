# 异星应用能源 — XenoEnergistics

[English](README.md) | [简体中文](README_ZH.md)

**异星应用能源（XenoEnergistics / XE）** 是一款面向《潜渊症（Barotrauma）》（`1.15.40.0`）的开源 **.NET 8 `IBarotraumaPlugin`** C# 模组。模组提供了全船统一存储、高性能虚拟 ME 磁盘、自动制造与库存维护、1×1 磁吸拼接墙面监控大屏、玩家屏幕自由 HUD 画布（`Alt+H`）、**IO Storage / IO 钢柜** 与 Item IO Framework 深度兼容、前哨站商店一键送入 XE 网络、双向储能与全船无线配电，以及潜艇设施拆装搬迁功能，坚持 **100% 真实原件守恒** 与 **零 `<Override>` 原版 XML 修改**。

---

## 架构与设计原则

- **零原版 `<Override>` 覆写（`0` 个 Override）**：`Content/Items/XeItems.xml` 内全部 `23` 种物品（配套潜艇原版风格贴图与 UI 图标集 `Content/Items/XeSprites.png`）均为纯增量定义，绝不覆盖原版预设、潜艇存档或第三方模组。
- **100% 真实原件守恒与 30 万级统一存储引擎**：无论是物理接入的船柜，还是写入统一虚拟 ME 磁盘（`1k / 4k / 16k / 64k` 与 `256` 容量 1:1 计件 `Armory` 军械盘）的物品，均通过内存状态序列化（`XeVaultSerializer`，内存级 GZip + Base64）无损保留耐久、品质、内含子物品及元件数据，绝不按类型凭空刷物。
- **第三方存储模组深度兼容**：通过 `IoStorageSlotStackAdapter` 与 `XeConditionStorageBridge` 深度兼容 **IO Storage / IO Storage - Cabinets**（`SlotStackManager`）与 **Item IO Framework / IO 箱**（`<ConditionStorage />`），支持虚拟优先的读取、提取、存入、配额回收与搬迁吸空。
- **单人 / 联机一致架构**：明确划分 `XenoEnergistics.Client.dll` 与 `XenoEnergistics.Server.dll`，全部联机同步走《潜渊症》原生 `IPluginGameNetwork` 并由服务端权威裁决、差量推包；`XenoEnergistics.Server.dll` 经过 TypeRef 静态审计，零 UI/图形/输入等客户端类型泄漏。
- **完整 13 语官方本地化对齐**：全部 `13` 种《潜渊症》官方语言（`Content/Texts/*.xml`）保持 `813` 条词条 100% 同步（`KEY_DIFF = 0`、`PLACEHOLDER_DIFF = 0`）。

---

## 核心功能一览

### 1. 一体化物流主机终端（`xe_terminal` & `xe_wireless_terminal`）
- **主机终端合一**：`xe_terminal` 集成了网络核心控制器、交互终端、内置驱动器槽位、核心升级槽（`xe_core_module_2` / `xe_core_module_3`）、功能扩展槽（`xe_module_wireless_power` / `xe_module_wireless_ap` / `xe_module_wireless_bridge`）与 `mobilebattery` 应急备电槽，大幅精简布线与墙面占用。
- **顶栏常驻监控**：显示网络在线状态（在线 / 未通电 / 带宽不足 / 无信号 / 应急冷启动）、存储槽位与字节条、**全页签常驻能源池电量条**（电量 %、平滑净充放 kW 与琥珀色保留底线刻度），以及原版风格图标 `HUD` 自由画布按钮。
- **4 个职责分明的一级页签（潜渊症风格全图标工具栏）**：
  1. **存储终端**：虚拟化零闪烁网格/列表视图（`XeStorageGridView`）、全拼/首字母/多音字/混拼中文检索、布尔标签表达式（`&`、`|`、`!` 与括号）+ 拖放幽灵标签选择器、武器/工具/容器装填分格与原版风格底部余量条（悬停 `[Shift]` 展开真图标明细）、**启动默认视图下拉选择菜单**（记忆上次 / 全部 / 白名单 / 8 大分类）、无边框白名单星标（`K`）、锁定排序挂锁（按住 `Ctrl` 临时锁定）、物品 AI 锁定（`L`，同步原版 `OrderedToBeIgnored`）、置顶（`P`）、定位所在柜（`F`）、无线终端开关（`O`）、拖拽直存、`Shift+滚轮` 单件微操提取，以及页脚统一图标快捷按钮（整理 / 存入双手 / 一键存入）。
  2. **自动制造**：配方检索、微型自动装配机 / 医疗装配机 / 自动分解机与原版加工台/分解机队列联动，以及 `MaintainStock / AutoRefill / AutoDeconstruct` 自动化库存规则。
  3. **磁盘与储物柜**：支持「**一键接入容器 / 全部断开**」（自动扫描当前潜艇与对接艇上的储物柜与 IO 箱，跳过防拿取与炮塔供弹柜）、差量无闪烁刷新与**服务端同步容器实时内容**（含 IO 溢流盒与潜水服/工具箱等嵌套物品明细）、优先级、访问模式（可读写 / 仅读取 / 仅写入）、柜体角色（常规存储 / 缓冲回收 / 补给输出）、分类快捷标签片、配额补货、空罐回收、缺料自动制造、自动分区、**原版容器分类标签自动同步**、储物柜原生页头 **`[XE]` 快捷规则浮窗**、全船吸入磁盘、交互式**全船空间雷达微缩图**与按住定位镜头平移，以及无线网桥频道配置。
  4. **能源与核心**：独立的电力与核心控制驾驶舱，定位准星、设置齿轮与权限铅笔均统一为原版风格图标。
- **AI 船员兼容**：船上 AI 机器人可通过 `XeAiRequisitionBridge` 自动从 ME 磁盘与无线终端检索并领取所需工具、弹药或医疗物资。

### 2. 双向能源矩阵、UPS 备电与防死锁机制
- **异星能量磁盘（`xe_energy_cell_1` / `xe_energy_cell_2`）**：插入 `xe_terminal` 内置槽或任意 `xe_drive` 即可在同潜艇内 O(1) 聚合成全船 XE 能源池（`XeEnergyPoolService`）。
- **核心模块升级与单口双向并网（`power`，限 1 根线）**：基础主机搭配 `xe_core_module_2 / xe_core_module_3` 可将网络带宽扩展至 `16 / 32 / 64` 通道、全船无线配电额度扩展至 `3 kW / 8 kW / 18 kW`。只需**一根电线**将主机单口 `power` 接到主干接线盒（限 1 根线，不担当接线盒分线职责）：主机同线并发承担取电/无线配电/平滑充电与 Battery 优先级反向放电，绝不偷吸船载蓄电池或造成主网甩负荷过载。
- **终端策略调控与三级可视化权限**：所有电力输入/输出策略均在终端内一键管理——支持 `仅 XE / 削峰填谷 / 全力备电` 三模式切换、一键**暂停/恢复电网充电**、可调 `保留比例（0%–80%）` 与 `充电限流倍率（0%–100%）`，并可在面板中按职业（兼容 Mod 新增职业）或当前在舰船员（`char:<Name>`）可视化点选**存取 / 管理 / 制造**三级权限，严格隔离乘客、囚犯、被铐/失能角色与非己方阵营。
- **UPS 备电、顺次复电与应急冷启动**：
  - 主机内置 `mobilebattery` 应急电池槽，停电时自动切换 UPS 维持核心终端与存储在线（复电后缓慢回充）。
  - 可调 `复电重设备延迟（RestartDelaySeconds 0–30s）`：恢复供电时终端/驱动器 0 秒上线，自动装配机等重负载错峰延迟复电。
  - **应急冷启动**：即使反应堆、UPS 与能量盘全部耗尽，终端仍可进入应急冷启动状态，单向取出燃料棒、氧气罐、电池与医疗品，杜绝黑船死锁。

### 3. 零覆写全船无线配电与 90 秒三曲线趋势图
- **拔线无缝接管**：安装 `xe_module_wireless_power` 后，通过连接器（`xe_linker`：左键单台、`Shift+左键` 整舱、右键切优先级）或「一键接入全船设备」将原版用电设备（引擎、水泵、制氧、炮台/超级电容、加工台、灯具等；自动排除反应堆与接线盒）纳入 XE 无线配电。有物理线时仍由电线主导，**拔掉电线后自动转由无线供电**，零重复计费。
- **优先分级与四大情景**：
  - 三级优先度：`关键 > 标准 > 低优`，缺电时按 `低优 → 标准 → 关键` 顺次降压卸荷。
  - 四种情景（`XePowerGridProfile`）：`常规（Normal）`、`静默（SilentRunning）`、`战备（Combat）`、`应急（EmergencyBattery）`。
- **原生 90 秒三曲线示波图（`XePowerCoreTab`）**：`GUICustomComponent` 实时绘制 **能量池电量 %（绿线）**、**全船反应堆输出 kW（金线）**、**无线配电总负载 kW（青线）**、**保留底线（琥珀水平线）** 与 **减载告警时段（红底带）**，支持鼠标悬停显示精确数值读数。

### 4. 1×1 磁吸拼接墙面大屏、原版屏接入与 HUD 自由画布
- **`xe_display_panel`**：紧凑 1×1 墙面监视屏，安装时自动显示相邻虚线磁吸槽位（按住 `Shift` 可自由放置），同合并组相邻屏幕自动无缝拼接为 `2×1`、`2×2` 或更大矩形大屏，内置存量、进度条、曲线、设备状态、故障列表、远程开关、网络诊断、能源池与自定义文本组件。
- **玩家屏幕 HUD 自由画布（`Alt+H` 编辑 / `Alt+J` 显隐）**：可将墙面监控项直接固定到玩家屏幕，或在画布中自由拖拽缩放物资监视、能源池、潜艇故障、自动制造进度、网络状态与文本备注卡片，带边缘吸附、原版 HUD 避让安全区提示与本地布局保存。
- **原版 `textdisplay` / `numberdisplay` 无线接入**：用 `xe_linker` 无线绑定库存文本与预警色，无需跨舱室拉信号线。

### 5. 零覆写结构搬迁钳（`xe_relocator` & `xe_packed_fixture`）
- 可将玩家潜艇上已拔线的静态储物柜、弹药架、潜服柜与接线盒/继电器安全打包为便携箱（无损保留 Prefab ID、耐久%、品质、缩放、水平翻转 `FlippedX`、标签与颜色），多余箱子投入分解机可回收 `2x steel`。
- **`Shift + 左键` 一键吸入 ME 并拆柜**：对准有物品的柜子按住 `Shift + 左键`，先将柜内物品安全吸入在线 ME 网络（严格排除自身回流）再拆柜打包；若网盘已满或过滤不匹配导致仍有残留，自动中止拆柜，保证零吞物。
- **墙面网格吸附重装**：手持打包箱按住右键瞄准墙面显示 `4px` 网格吸附半透明预览，右键翻转朝向，左键装回墙面。

---

## 安全、隐私与源码透明度声明

由于《潜渊症》C# 插件拥有完整 .NET 运行时权限，本仓库坚持**完全开源、零混淆、零预编译二进制入库**（`.dll` 与 `.pdb` 已加入 `.gitignore`，所有二进制均由读者从源码自行编译验证）。

### 可验证的安全承诺
1. **零外部网络行为**：全仓库没有任何 `System.Net`、`HttpClient`、`WebClient`、`WebRequest`、`Socket`、`Dns` 或外部 URL 请求。联机同步完全经由《潜渊症》官方 `IPluginGameNetwork` 接口完成（`ClientMessenger` / `ServerMessenger`）。
2. **严格受限的本地文件读写**：不访问 Windows 注册表，不删除文件，不扫描磁盘。全仓库仅以下两处明确限定于《潜渊症》本地数据目录的读写：
   - `ClientSource/HudOverlay/XeHudLayoutStore.cs`：将玩家的 HUD 自由画布布局 JSON 读写至 `%LOCALAPPDATA%\Daedalic Entertainment GmbH\Barotrauma\ModSettings\XenoEnergistics_HudLayout.json`。
   - `SharedSource/Core/XeConsoleCommands.cs`：仅当用户主动在控制台执行 `xe_power_diag` 诊断指令时，向 `%LOCALAPPDATA%\Daedalic Entertainment GmbH\Barotrauma\ModData\XenoEnergistics\power_diag.log` 追加电力诊断文本。
   - `SharedSource/Storage/XeVaultSerializer.cs` 仅操作纯内存 `MemoryStream` + `GZipStream` 流。
3. **零原生非托管代码与外部进程调用**：没有任何 `DllImport`、`LibraryImport`、`Marshal`、`unsafe` 指针或 `Process.Start` / 命令行执行代码。
4. **零隐私采集与遥测**：绝不读取 SteamID、IP 地址、硬件指纹或任何个人标识。`Authority.GetClientKey` 仅读取当前回合内存态的 `Client.SessionId` 整数用于管理联机界面的订阅状态。
5. **完整 Harmony 补丁清单（`SharedSource/Core/XeHarmonyPatches.cs` — 共 `22` 处方法注入 / `23` 个钩子）**：

| # | 注入目标 | 类型 | 生效端 | 用途说明 |
|---|---|---|---|---|
| 1 | `Wire.Connect` | Postfix | 双端 | 连接 `xe_data` 线缆时刷新网络拓扑 |
| 2 | `Wire.RemoveConnection(Item)` | Postfix | 双端 | 从节点拆除 `xe_data` 线缆时刷新网络拓扑 |
| 3 | `Wire.RemoveConnection(Connection)` | Postfix | 双端 | 断开 `xe_data` 接线端时刷新网络拓扑 |
| 4 | `Item.Remove` | Postfix | 双端 | 实体移除时清理总线、监视屏与无线配电绑定 |
| 5 | `AIObjectiveGetItem.HandlePotentialItems` | Prefix | 双端 | 允许 AI 船员从 ME 驱动器与无线终端领取物资 |
| 6 | `Powered.UpdatePower` | Postfix | 双端 | 向已拔线并纳入 XE 无线配电的船体设备注入分级电压 |
| 7 | `Powered.ValidPowerConnection` | Prefix | 双端 | 允许 XE 主机双向并网端口建立合规电力连接 |
| 8 | `Powered.UpdateGrids` | Postfix | 双端 | 潜艇电网拓扑重建时同步更新 XE 电力与无线配电状态 |
| 9 | `Holdable.GetAttachPosition` | Postfix | 双端 | 实现 1×1 `xe_display_panel` 相邻墙面磁吸对齐 |
| 10 | `Holdable.CanBeAttached` | Postfix | 双端 | 允许相邻 `xe_display_panel` 无缝贴边拼接安装 |
| 11 | `Inventory.UpdateDragging` | Prefix | 客户端 | 支持拖拽物品到虚拟化终端界面直接存入网络 |
| 12 | `CharacterHUD.Draw` | Postfix | 客户端 | 绘制连接器连线、高亮信标、搬迁预览、墙面屏与 HUD 卡片 |
| 13 | `CharacterHUD.Update` | Postfix | 客户端 | 处理 `Alt+H`/`Alt+J`、墙面屏点击与无线终端快捷键 |
| 14 | `CharacterHUD.AddToGUIUpdateList` | Postfix | 客户端 | 将活跃的 XE 客户端界面与 HUD 编辑器加入原版 HUD 更新队列 |
| 15 | `Fabricator.CreateGUI` | Postfix | 客户端 | 在原版加工台界面注入「从 XE 拉取材料」按钮 |
| 16 | `Fabricator.UpdateHUDComponentSpecific` | Postfix | 客户端 | 刷新加工台 XE 联动按钮状态 |
| 17 | `MiniMap.CreateGUI` | Postfix | 客户端 | 在原版状态监控小地图接入 XE 定位联动 |
| 18 | `MiniMap.SearchItems` | Postfix | 客户端 | 让原版状态监控物搜结果包含 ME 磁盘内的虚拟物品 |
| 19 | `CharacterInventory.GetQuickUseAction` | Prefix + Postfix | 客户端 | 防止手持 XE 墙面监控屏准备安装时误触发打开编辑界面 |
| 20 | `Item.TryInteract` | Prefix | 客户端 | 手持连接器/搬迁钳点击世界容器时拦截默认开柜，执行绑定或拆装 |
| 21 | `Camera.MoveCamera` | Prefix | 客户端 | 支持在终端中按住定位按钮平移镜头聚焦到对应储物柜或设备 |
| 22 | `GUI.Update` | Postfix | 客户端 | 当帧提交新显示的 XE 页签、抽屉与重建属性栏到 `GUI.updateList`，消除切换 1 帧闪烁 |

### 独立复核命令
任何玩家或安全审计者均可直接运行以下命令独立核验上述声明：

```powershell
# 1. 运行全套单元测试
dotnet test Tests/XenoEnergistics.Tests.csproj -c Release

# 2. 扫描全部源码中的网络、文件系统、进程、非托管代码及隐私标识 API
rg -n -g '!**/bin/**' -g '!**/obj/**' `
  "System\.Net|HttpClient|WebClient|Socket|Process\.Start|DllImport|Registry|Environment\.GetEnvironmentVariable|File\.|Directory\.|unsafe\b|SteamID|IPAddress" .

# 3. 验证零原版 XML 覆写
rg -n "<Override" Content/
```

---

## 从源码构建与安装

### 环境依赖
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- 本地已安装《潜渊症（Barotrauma）》（`1.15.40.0`）

### 自动路径解析
各 `.csproj` 已去除本机路径依赖，将按以下顺序自动定位游戏程序集：
1. 手动传入的 MSBuild 参数 `-p:BarotraumaDir="..."` 或环境变量 `BAROTRAUMA_DIR`
2. 相对路径 `..\..\..`（当仓库直接克隆至 `<Barotrauma>/LocalMods/XenoEnergistics` 时自动生效）
3. 默认 Steam 安装路径回退（`C:\Program Files (x86)\Steam\steamapps\common\Barotrauma`）

### 一键编译与测试
```powershell
git clone https://github.com/lurmou/XenoEnergistics.git
cd XenoEnergistics

# 方式 A：直接克隆在 <Barotrauma>/LocalMods/XenoEnergistics 下
./build.ps1

# 方式 B：克隆在其他目录时，显式指定游戏根目录
./build.ps1 -BarotraumaDir "D:\SteamLibrary\steamapps\common\Barotrauma"
```
构建将输出 `bin/Client/XenoEnergistics.Client.dll`、`bin/Server/XenoEnergistics.Server.dll` 并执行 `XenoEnergistics.Tests` 全部 `209` 项单元测试。完成后在《潜渊症》模组列表启用 **XenoEnergistics** 即可。

---

## 快速体验与测试控制台指令（游戏内按 `F3`）

单人模式下可直接输入生效（无需 `enablecheats`）；联机模式下需要服务器管理员 `ManageRound` 或 `ConsoleCommands` 权限。

| 指令 | 说明 |
|---|---|
| `xe_debug [on\|off\|toggle]` | 切换无条件调试模式（跳过供电、带宽与权限校验） |
| `xe_kit` | 生成全套测试硬件与材料包（一体化主机终端、核心/无线模块、驱动器、装配机、存储/能量磁盘、墙面屏、连接器、搬迁钳、手持无线终端） |
| `xe_quick` | 开启调试模式并在角色当前位置生成墙面主机终端 |
| `xe_drive` | 生成预装 `1k / 4k / 16k / 64k / 军械` 磁盘的驱动器 |
| `xe_assembler` | 生成自动装配机 |
| `xe_wireless` | 生成无线基站扩展模块与手持无线终端 |
| `xe_linkall` | 将当前潜艇容器（含 IO 箱）自动接入在线主机 |
| `xe_status` | 打印所有网络、驱动器、磁盘、机器与离线原因诊断 |
| `xe_power_diag` | 输出潜艇主电网、无线配电与双向逆变详细诊断日志 |
| `xe_selftest` | 运行游戏内自动化存储、制造、能源与高压压力测试 |
| `xe_flood [start\|bench\|status\|stop]` | 实时随机物品注入压测（可自定义速率/大宗/武器/时长/取出）与大宗 L1 / 装弹武器 L2 独立 I/O 延迟、卡顿检测 |

---

## 目录结构

```text
XenoEnergistics/
├── ClientSource/          # 客户端网络收发、HUD 自由画布、世界渲染与终端/大屏编辑 UI
├── ServerSource/          # 服务端权威网络收发与多人状态广播
├── SharedSource/          # 核心运行时、Harmony 补丁、存储、IO 兼容桥、合成、能源/配电、大屏、AI 桥接
├── Tests/                 # 独立 xUnit 单元测试工程（XenoEnergistics.Tests.csproj）
├── Content/               # 纯增量物品 XML（XeItems.xml）、专属贴图集（XeSprites.png）与中英双语文本
├── docs/ROADMAP.md        # 公开开发路线图、已完成里程碑与设计决策记录
├── AGENTS.md              # 贡献者与 AI 协作工程规范清单
├── XenoEnergistics.sln    # Visual Studio / .NET 解决方案文件
├── PluginInfo.xml         # Barotrauma IBarotraumaPlugin 程序集声明
├── filelist.xml           # Barotrauma 内容包清单
├── build.ps1              # 通用 Release 构建与测试脚本
└── LICENSE                # MIT 开源许可证
```

---

## 开源协议

基于 [MIT License](LICENSE) 开源。
