# 异星应用能源 — XenoEnergistics

[English](README.md) | [简体中文](README_ZH.md)

**异星应用能源（XenoEnergistics / XE）** 是一款面向《潜渊症（Barotrauma）》（`1.15.33.2`）的开源 **.NET 8 `IBarotraumaPlugin`** C# 模组，设计灵感源自 *Applied Energistics 2 (AE2)* 与 *GTO（GregTech Odyssey）*。模组从零构建了全船统一存储、虚拟 ME 磁盘、自动制造与库存维护、模块化墙面大屏、GTO 双向储能与无线全船配电以及潜艇设施拆装搬迁功能，严格坚持 **100% 真实原件守恒** 与 **零 `<Override>` 原版 XML 修改**。

---

## 架构与设计原则

- **零原版 `<Override>` 覆写（`0` 个 Override）**：`Content/Items/XeItems.xml` 内全部 23 种物品均为纯增量定义，绝不覆盖原版预设、潜艇存档或第三方模组。
- **100% 真实原件守恒**：无论是物理存储总线挂载的船柜，还是写入虚拟 ME 磁盘（`1k / 4k / 16k / 64k / Armory`）的物品，均通过内存状态序列化（`XeVaultSerializer`，内存级 GZip + Base64）无损保留耐久、品质、内含子物品及元件数据，绝不按类型凭空刷物。
- **单人 / 联机一致架构**：明确划分 `XenoEnergistics.Client.dll` 与 `XenoEnergistics.Server.dll`，全部联机同步走《潜渊症》原生 `IPluginGameNetwork` 并由服务端权威裁决；`XenoEnergistics.Server.dll` 经过 TypeRef 静态审计，零 UI/图形/输入等客户端类型泄漏。
- **完整中英双语同步**：`Content/Texts/ChineseSimplified.xml` 与 `Content/Texts/English.xml` 保持 `432` 条词条 100% 成对对齐（`KEY_DIFF = 0`）。

---

## 核心功能一览

### 1. 统一物流终端（`xe_terminal` & `xe_wireless_terminal`）
- **顶栏常驻监控**：显示网络在线状态（在线 / 未通电 / 带宽不足 / 无信号 / 应急冷启动）、存储槽位与字节条，以及**全页签常驻能源池电量条**（电量 %、平滑净充放 kW 与琥珀色保留底线刻度）。
- **4 个职责分明的一级页签**：
  1. **存储终端**：虚拟化零闪烁网格/列表视图（`XeStorageGridView`）、PinIn 风格全拼/首字母/多音字/混拼检索、AE2 布尔标签表达式（`&`、`|`、`!` 与括号）+ 拖放幽灵标签选择器、右上角 `*` 置顶、拖拽/双击/双手直存及提取时按 `Shift` 冻结布局。
  2. **自动制造**：配方检索、自动装配机与原版加工台/分解机队列联动，以及 `MaintainStock / AutoRefill / AutoDeconstruct` 自动化库存规则。
  3. **存储与总线**：集中管理 ME 驱动器、存储总线（优先级、`RW/RO/WO`、角色 `Storage / BufferIn / PickupOut`、中文分类快捷标签片、配额补货、空罐回收、缺料自动制造、一键分区、全船吸入磁盘）、全船空间雷达微缩图与按住定位镜头平移，以及无线 AP/网桥频道。
  4. **能源与核心**：独立的电力与核心控制驾驶舱（详见下文）。
- **AI 船员兼容**：船上 AI 机器人可通过 `XeAiRequisitionBridge` 自动从 ME 磁盘与无线终端检索并领取所需工具、弹药或医疗物资。

### 2. GTO 能源矩阵、UPS 备电与防死锁机制
- **异星能量磁盘（`xe_energy_cell_1` / `xe_energy_cell_2`）**：插入任意 `xe_drive` 即可在同潜艇内 O(1) 聚合成全船 XE 能源池（`XeEnergyPoolService`）。
- **核心控制器统筹供能与双向并网（`xe_controller_1/2/3` `power_in` + `power_out`）**：按型号提供 `16 / 32 / 64` 网络带宽与 `3 kW / 8 kW / 20 kW` 分级全船无线供能额度，并支持超容耦合与单线双向并网——主网富余超过 `1.05x` 负载时自动吸能充电，低于 `0.98x` 负载时自动向潜艇反供电（带迟滞死区防震荡与 5 秒 EMA 流量平滑）。
- **精细调控与可视化权限**：支持 `仅 XE / 削峰填谷 / 全力备电` 三模式切换，可调 `保留比例（0%–80%）` 与 `充电限流倍率（10%–100%）`，并可在面板中按原版职业或当前在舰船员（`char:<Name>`）可视化点选管理/制造权限。
- **核心控制器 UPS 与顺次复电（`xe_controller_1/2/3`）**：
  - 内置 1 格通用 `mobilebattery` 应急电池槽，停电时自动切换 UPS 维持核心终端与存储在线（复电后缓慢回充）。
  - 可调 `复电重设备延迟（RestartDelaySeconds 0–30s）`：恢复供电时终端/驱动器 0 秒上线，自动装配机等重负载延迟错峰复电。
  - **应急冷启动**：即使反应堆、UPS 与能量盘全部耗尽，终端仍可进入应急冷启动状态，单向取出燃料棒、氧气罐、电池与医疗品，彻底杜绝黑船死锁。

### 3. 零覆写全船无线配电与 90 秒三曲线趋势图
- **拔线无缝接管**：通过连接器（`xe_linker`：左键单台、`Shift+左键` 整舱、右键切优先级）或「一键接入全船设备」将原版用电设备（引擎、水泵、制氧、炮台/超级电容、加工台、灯具等；自动排除反应堆与接线盒）纳入 XE 无线配电。有物理线时仍由电线主导，**拔掉电线后自动转由无线供电**，零重复计费。
- **优先分级与四大情景**：
  - 三级优先度：`关键 > 标准 > 低优`，缺电时按 `低优 → 标准 → 关键` 顺次降压卸荷。
  - 四种情景（`XePowerGridProfile`）：`常规（Normal）`、`静默（SilentRunning，主动切低优且不误报减载）`、`战备（Combat，切低优并将炮台/电容升权至关键）`、`应急（EmergencyBattery，仅保关键设备）`。
- **热路径零 GC 与滑动负荷**：扁平缓存设备表实现零帧内 GC 分配，实时计算 `5秒 / 30秒` EMA 负荷。
- **原生 90 秒三曲线示波图（`XePowerCoreTab`）**：`GUICustomComponent` 实时绘制 **能量池电量 %（绿线）**、**全船反应堆输出 kW（金线）**、**无线配电总负载 kW（青线）**、**保留底线（琥珀水平线）** 与 **减载告警时段（红底带）**，支持鼠标悬停显示精确数值读数。

### 4. 模块化墙面监视屏与原版屏无线接入
- **`xe_display_panel`**：同潜艇同合并组相邻屏幕自动无缝拼接成任意矩形大屏，内置库存、进度条、历史趋势、机器状态、故障列表、远程信号开关、网络性能与能源池监控控件；发生无线减载时自动在故障列表高亮告警。
- **原版 `textdisplay` / `numberdisplay` 无线接入**：用 `xe_linker` 无痛无线绑定库存文本与预警色，无需跨舱室拉信号线。

### 5. 零覆写结构搬迁钳（`xe_relocator` & `xe_packed_fixture`）
- 可将玩家潜艇上已拔线的静态储物柜、弹药架、潜服柜与接线盒/继电器安全打包为便携箱（无损保留 Prefab ID、耐久%、品质、缩放、水平翻转 `FlippedX`、标签与颜色），多余箱子投入分解机可回收 `2x steel`。
- **`Shift + 左键` 一键吸入 ME 并拆柜**：对准有物品的柜子按住 `Shift + 左键`，先将柜内物品安全吸入在线 ME 网络（严格排除自身回流）再拆柜打包；若网盘已满或过滤不匹配导致仍有残留，自动中止拆柜，保证零吞物。
- **墙面网格吸附重装**：手持打包箱按住右键瞄准墙面显示 `4px` 网格吸附半透明预览，右键翻转朝向，左键装回墙面。

---

## 安全、隐私与源码透明度声明

由于《潜渊症》C# 插件拥有完整 .NET 运行时权限，本仓库坚持**完全开源、零混淆、零预编译二进制入库**（`.dll` 与 `.pdb` 已加入 `.gitignore`，所有二进制均由读者从源码自行编译验证）。

### 可验证的安全承诺
1. **零外部网络行为**：全仓库没有任何 `System.Net`、`HttpClient`、`WebClient`、`WebRequest`、`Socket`、`Dns` 或外部 URL 请求。联机同步完全经由《潜渊症》官方 `IPluginGameNetwork` 接口完成（`ClientMessenger` / `ServerMessenger`）。
2. **零本机磁盘读写与注册表访问**：不读取、不写入、不删除用户磁盘文件，也不访问 Windows 注册表或环境变量/用户名。全代码唯一的 `System.IO` / `System.IO.Compression` 引用（`SharedSource/Storage/XeVaultSerializer.cs`）仅使用内存流 `MemoryStream` + `GZipStream` 压缩存储于游戏存档实体属性中的物品 XML。
3. **零原生非托管代码与外部进程调用**：没有任何 `DllImport`、`LibraryImport`、`Marshal`、`unsafe` 指针或 `Process.Start` / 命令行执行代码。
4. **零隐私采集与遥测**：绝不读取 SteamID、IP 地址、硬件指纹或任何个人标识。`Authority.GetClientKey` 仅读取当前回合内存态的 `Client.SessionId` 整数用于联机关闭界面时清理订阅表。
5. **完整 Harmony 补丁清单（`SharedSource/Core/XeHarmonyPatches.cs`）**：

| # | 注入目标 | 类型 | 生效端 | 用途说明 |
|---|---|---|---|---|
| 1 | `Wire.Connect` | Postfix | 双端 | 连接 `xe_data` 线缆时刷新网络拓扑 |
| 2 | `Wire.RemoveConnection(Item)` | Postfix | 双端 | 从节点拆除 `xe_data` 线缆时刷新网络拓扑 |
| 3 | `Wire.RemoveConnection(Connection)` | Postfix | 双端 | 断开 `xe_data` 接线端时刷新网络拓扑 |
| 4 | `Item.Remove` | Postfix | 双端 | 实体移除时清理总线、监视屏与无线配电绑定 |
| 5 | `AIObjectiveGetItem.HandlePotentialItems` | Prefix | 双端 | 允许 AI 船员从 ME 驱动器与无线终端领取物资 |
| 6 | `Powered.UpdatePower` | Postfix | 双端 | 向已拔线并纳入 XE 无线配电的船体设备注入分级电压 |
| 7 | `Inventory.UpdateDragging` | Prefix | 客户端 | 支持拖拽物品到虚拟化终端界面直接存入网络 |
| 8 | `CharacterHUD.Draw` | Postfix | 客户端 | 绘制连接器连线、高亮信标、搬迁预览与墙面监视屏内容 |
| 9 | `CharacterHUD.Update` | Postfix | 客户端 | 处理 XE 墙面屏点击与无线终端快捷键 |
| 10 | `CharacterHUD.AddToGUIUpdateList` | Postfix | 客户端 | 将活跃的 XE 客户端界面加入原版 HUD 更新队列 |
| 11 | `Fabricator.CreateGUI` | Postfix | 客户端 | 在原版加工台界面注入「从 XE 拉取材料」按钮 |
| 12 | `Fabricator.UpdateHUDComponentSpecific` | Postfix | 客户端 | 刷新加工台 XE 联动按钮状态 |
| 13 | `MiniMap.CreateGUI` | Postfix | 客户端 | 在原版状态监控小地图接入 XE 定位联动 |
| 14 | `MiniMap.SearchItems` | Postfix | 客户端 | 让原版状态监控物搜结果包含 ME 磁盘内的虚拟物品 |

### 独立复核命令
任何玩家或安全审计者均可直接运行以下命令独立核验上述声明：

```powershell
# 1. 运行全套单元测试
dotnet test Tests/XenoEnergistics.Tests.csproj -c Release

# 2. 扫描全部源码中的网络、文件系统、进程、非托管代码及隐私路径关键字
rg -n -g '!**/bin/**' -g '!**/obj/**' `
  "System\.Net|HttpClient|WebClient|Socket|Process\.Start|DllImport|Registry|Environment\.GetEnvironmentVariable|File\.|Directory\.|unsafe\b|SteamID|IPAddress" .

# 3. 验证零原版 XML 覆写
rg -n "<Override" Content/
```

---

## 从源码构建与安装

### 环境依赖
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- 本地已安装《潜渊症（Barotrauma）》（`1.15.33.2`）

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
构建将输出 `bin/Client/XenoEnergistics.Client.dll`、`bin/Server/XenoEnergistics.Server.dll` 并执行 `XenoEnergistics.Tests` 全部 `99` 项单元测试。完成后在《潜渊症》模组列表启用 **XenoEnergistics** 即可。

---

## 常用测试控制台指令（游戏内按 `F3`）

| 指令 | 说明 |
|---|---|
| `xe_debug [on\|off\|toggle]` | 切换无条件调试模式（跳过供电、带宽与权限校验） |
| `xe_kit` | 生成全套测试硬件与材料包（控制器、终端、驱动器、装配机、存储/能量磁盘、墙面监视屏、总线、连接器、搬迁钳、线缆与工具） |
| `xe_quick` | 开启调试模式并在角色当前位置生成墙面终端 |
| `xe_drive` | 生成预装 `1k / 4k / 16k / 64k / 军械` 磁盘的驱动器 |
| `xe_assembler` | 生成自动装配机 |
| `xe_wireless` | 生成无线基站与手持无线终端 |
| `xe_linkall` | 将当前潜艇容器自动挂载到已有存储总线 |
| `xe_status` | 打印所有网络、驱动器、磁盘、机器与离线原因诊断 |

---

## 目录结构

```text
XenoEnergistics/
├── ClientSource/          # 客户端网络收发、世界/HUD 渲染与终端/大屏编辑 UI
├── ServerSource/          # 服务端权威网络收发与多人状态广播
├── SharedSource/          # 核心运行时、Harmony 补丁、存储、合成、能源/配电、大屏、AI 桥接
├── Tests/                 # 独立 xUnit 单元测试工程（XenoEnergistics.Tests.csproj）
├── Content/               # 纯增量物品 XML（XeItems.xml）与中英双语文本
├── docs/ROADMAP.md        # 公开开发路线图、已完成里程碑与设计决策记录
├── AGENTS.md              # 贡献者与 AI 协作工程规范清单
├── XenoEnergistics.sln    # .NET 解决方案文件
├── PluginInfo.xml         # Barotrauma IBarotraumaPlugin 程序集声明
├── filelist.xml           # Barotrauma 内容包清单
├── build.ps1              # 通用 Release 构建与测试脚本
└── LICENSE                # MIT 开源许可证
```

---

## 开源协议

基于 [MIT License](LICENSE) 开源。
