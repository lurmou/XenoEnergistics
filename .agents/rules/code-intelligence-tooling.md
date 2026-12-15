---
trigger: always_on
description: 代码智能与源码检索分工规范：自有仓优先 Serena LSP，原版大仓用 ripgrep + ast-grep，固化避坑铁律（迁移自 EmberRoutesV2，C# 潜渊症适配）
---

# 代码智能与源码检索分工规范

## 1. 自有业务仓（`XenoEnergistics`）：优先 Serena MCP

- **激活项目**：首次调用 Serena 时，先调 `initial_instructions` 获取 `session`，再传入 `session` 调用 `activate_project("XenoEnergistics")`。
- **大文件读法**：300 行以上的 C# 文件，先调 `get_symbols_overview` 获取类/方法目录，再通过 `find_symbol(..., include_body=True)` 精准摘取目标方法，**禁止无脑整文件分片 `read_file`**。
- **即时语义校验**：修改 C# 文件后，调用 `get_diagnostics_for_file` 检查编译错误与 Barotrauma 程序集（`Barotrauma.dll` / `DedicatedServer.dll`，路径由 csproj 的 `BarotraumaDir` 属性决定）类型签名，不等全量 `./build.ps1` 才暴露类型错误。注意 Client/Server 双工程：`ClientSource` 与 `ServerSource` 引用的程序集不同，`SharedSource` 改动要在两端语境下都过诊断。
- **Serena 避坑铁律**：
  1. **严禁对原版反编译目录启用 Serena**：不要把 Serena 指向潜渊症反编译源码目录（无标准构建工程且会卡顿报错）；原版检索走第 2 节的 rg + ast-grep。
  2. **C# 符号路径待实测补充**：Ember 的 Java 规则（查引用带前导 `/`）是 Java 专属，**不要照搬到 C#**。C# 下 `find_symbol` / `find_referencing_symbols` 的 `name_path` 形态（命名空间、嵌套类、partial 类、重载区分）首次使用时实测验证，把实测结论补记到本节，禁止凭印象写铁律。
  3. **partial 类与 .Client.cs 分部文件**：查引用时确认 Serena 是否合并分部声明；若只返回单文件结果，需对 `*.Client.cs` 与主文件分别查并合并，结论实测后补记。

## 2. 原版大仓（潜渊症反编译源码 / 原版 Content XML）：`rg` + `ast-grep`

- **全文检索一律用 `rg`**：严禁再用 PowerShell `Get-ChildItem | Select-String` 扫原版数千文件（`rg` 更快，默认大小写敏感、自动跳过二进制与 `.gitignore`）。
- **结构化审计用 `ast-grep`（MCP 或 CLI）**：
  - 查方法调用（跨行参数）、Harmony patch 目标方法、子类继承关系时优先使用 `ast-grep` 跳过注释与字符串干扰。
  - **C# 规则避坑**：C# 存在特性（`[HarmonyPatch]` 等）、`async`/`override`/`sealed` 修饰符组合与跨行签名时，裸内联模式 `-p` 易漏检；优先用 `ast-grep scan --inline-rules`（或 MCP `find_code_by_rule`）编写 `kind: method_declaration` / `kind: class_declaration` 的 YAML 规则。Harmony patch 目标以字符串/typeof 声明，结构化检索要同时覆盖特性参数与 `TargetMethod` 返回值两种形态。
  - **禁止直接回吐大体积 JSON**：CLI 传 `--json` 时必须在脚本侧提取 `file` / `range.start.line` 等摘要字段，严禁将数百 KB 原始 JSON 灌入上下文。

## 3. 项目专属提效工具

- **全量构建与测试（`./build.ps1`）**：构建 Client/Server 双工程并跑 `Tests/` 测试；改动 SharedSource 后交付前必跑。可用 `-SkipTests` 只构建、`-BarotraumaDir` 指定游戏目录。
- **双语文本（`Content/Texts/ChineseSimplified.xml` / `English.xml`）**：两文件键集必须一致，由 stop gate 自动校验（见下）；build.ps1 目前不查本地化 parity，hook 是唯一自动防线，不要绕过。
- **建议新建（尚不存在，勿当已有工具调用）**：原版程序集速查索引（类比 Ember 的 `pz_index.py`，查 Barotrauma 继承链与 Harmony patch 目标重载）；实机日志提纯脚本（提取最后一次启动的去重错误栈，禁止整文件读日志）。
- **自动轻门禁（`.agents/hooks.json`）**：`Stop` 阶段由 `tools/stop_gate_hook.py` 自动按脏文件触发本地化键 parity 与 XML 良构检查。全量构建与测试仍走 `./build.ps1`，hook 只做秒级轻检查。
