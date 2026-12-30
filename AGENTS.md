# XenoEnergistics Contributor & AI Agent Guide

Before designing, modifying, or reviewing any code in this repository:

1. **Read [docs/ROADMAP.md](docs/ROADMAP.md) and [docs/FEATURE_MATRIX.md](docs/FEATURE_MATRIX.md) first** to understand completed stages (`v0.1.0`), active milestones (`Gate 1`, `Stage E`, `Stage F`, `Stage G`), core behavior SSOT ownership, and **Explicitly Rejected / Deferred Decisions** (do not re-introduce rejected features like `stock_sense` or custom emergency-only batteries).
2. **Zero `<Override>` Rule**: Never add `<Override>` tags to `Content/` XML files; all mod content is additive.
3. **Zero Leaks / Strictly Safe .NET Plugin Rules**:
   - Never add external network calls, host disk/filesystem reads/writes, `DllImport` / `unsafe`, `Process.Start`, registry access, or personal identifiers (`SteamID`, `IPAddress`, local machine paths). **Explicit whitelist exemption**: [ClientSource/HudOverlay/XeHudLayoutStore.cs](ClientSource/HudOverlay/XeHudLayoutStore.cs) is permitted to persist client-only HUD canvas layout JSON (`XenoEnergistics_HudLayout.json`) under `%LOCALAPPDATA%\Daedalic Entertainment GmbH\Barotrauma\ModSettings\` (with temp-dir fallback) so layouts persist across campaigns without touching server or save state. No other file may perform host disk I/O.
   - Never commit `bin/`, `obj/`, `.dll`, or `.pdb` build artifacts to Git.
4. **Mandatory Verification Before Finishing Any Change**:
   - Confirm `Barotrauma.exe` is not running, then run `./build.ps1` (builds Client + Server and executes all `XenoEnergistics.Tests` xUnit tests).
   - Verify 100% key parity between `Content/Texts/ChineseSimplified.xml` and `Content/Texts/English.xml` (`KEY_DIFF = 0`).
   - Verify `Content/` contains zero `<Override` tags (`OVERRIDE_COUNT = 0`).
   - Verify `bin/Server/XenoEnergistics.Server.dll` TypeRefs contain zero Client-only UI/Graphics/Input types (only `Barotrauma.Camera` from `ItemComponent.Update`).
   - **Mandatory UX / Aesthetics / Icon-First Gate (Always Review & Remind)**: Before finalizing any player-facing feature or UI change, explicitly evaluate usability, visual polish, and compactness — **prefer native Barotrauma icons (`CategoryButton.<Cat>`, `ItemPrefab.InventoryIcon`, status lamps) over text labels/buttons, move detailed instructions/IDs/rules into hover tooltips, avoid forcing players to memorize or copy-paste raw English identifiers/tags (support direct item icons, pickers, and drag-to-match exact item OR category), and proactively remind the user of any remaining UX friction or rough spots before shipping.**
5. **Mandatory SSOT Foundation Primitives (Enforced by `tools/audit-static.py` & `XeArchitectureGuardTests`)**:
   - Prefab IDs & shared tags: **`XeIds` / `XeTags`** (`SharedSource/Core/XeIds.cs`) — never duplicate `new("donttakeitems")` or scatter raw `"xe_*"` IDs.
   - Logging: **`XeLog`** (`SharedSource/Core/XeLog.cs`) — use `XeLog.InvalidData` / `XeLog.Error` instead of copy-pasting `PluginServiceProvider.GetService<IDebugConsole>()?.ThrowError(...)`.
   - Authority & team/vessel guards: **`Authority`** (`SharedSource/Authority.cs`) and **`SubmarineBoundaryGuard.ResolveEffectivePlayerTeam`** — never check `GameMain.NetworkMember` / `GameMain.IsSingleplayer` directly outside `Authority.cs`.
   - Container access & ID-lock policy: **`XePermissionGuard.CanAccessContainer`** (`SharedSource/Core/XePermissionGuard.cs`) — locked by `NO_RAW_CONTAINER_HAS_REQUIRED`; never scatter raw `ItemContainer.HasRequiredItems(...)` calls. Whenever you wrap or replace a vanilla guard/predicate (`HasRequiredItems`, `IsAccessible`, `CanInteract`, `StolenDuringRound`, etc.), **proactively grep all call sites across `SharedSource`/`ClientSource`/`ServerSource` and add a matching `tools/audit-static.py` gate in the same change** instead of waiting for review.
   - Item protection & provenance: **`XeItemPolicy.CanMoveAutomatedItem` / `ContainsProtectedNestedItem` / `ProvenanceAccumulator`** and **`XeVaultSerializer.HasRestrictedOriginOrStealingFlags`** — never gate on standalone `StolenDuringRound`.
   - World removal & controller blobs: **`XeSessionLifecycle.NotifyItemRemovedFromWorld`** / **`CanTouchWorldEntities`** / **`IsUnloadingOrRoundEnding`** and **`XeControllerBlobStore`**.
   - JSON options: **`XePersistentJson.DefaultOptions`** / **`IndentedDefaultOptions`** (`SharedSource/Core/XeEntityAnchor.cs`) — never allocate raw `new JsonSerializerOptions`.
   - Shared submarine entity index & cadence: **`SubmarineEntityIndex`** (`SharedSource/Network/SubmarineEntityIndex.cs`) and **`XeTickCadence`** (`SharedSource/Core/XeTickCadence.cs`) — do not add new 15s `Item.ItemList` scanners.
   - Hot-path renderer localization: **`XeRenderLabels`** (`ClientSource/Rendering/XeRenderLabels.cs`) — never call `TextManager.Get*` per frame inside `ClientSource/Rendering/*.cs` or `XeHudOverlayRenderer`.
   - Extensibility catalogs: **`XeModuleCatalog`** (`SharedSource/Core/XeModuleCatalog.cs`) and **`XeDisplayWidgetRegistry`** (`SharedSource/Display/XeDisplayWidgetRegistry.cs`).
   - UI design tokens & widget factories: **`XeUiPalette`** (`ClientSource/UI/XeUiPalette.cs`) and **`XeUiKit`** (`ClientSource/UI/XeUiKit.cs`) — locked by `NO_RAW_UI_COLOR` and `NO_RAW_UI_WIDGET_CTOR` gates (annotate deliberate non-palette dynamic colors with `// xe-color-ok: <reason>`).
   - Vanilla machine bridge helper: **`XeVanillaMachineUiHelper`** (`ClientSource/UI/XeVanillaMachineUiHelper.cs`) — locked by `NO_DUPLICATE_MACHINE_BRIDGE_RESOLVER`, alongside `FILE_LINE_RATCHET` (650-line default cap for new files) and `FEATURE_MATRIX_ANCHORS`.
   - Client pure-logic tests: **`Tests.Client/XenoEnergistics.ClientTests.csproj`** (runs automatically inside `./build.ps1` alongside `Tests/XenoEnergistics.Tests.csproj`).
   - Build integration: `./build.ps1` automatically runs `tools/audit-static.py` (pass `-SkipAudit` only when running `tools/release-check.ps1` Stage 0).
6. **Vanilla-First Full-Chain Audit Before Coding**: Before adding or modifying any integration with a vanilla Barotrauma window or mechanic, inspect `D:/Project/BarotraumaSource/{Client,Server}` first and confirm: (a) reusable vanilla controls & limits (never invent competing steppers, caps, or shortcuts), (b) sibling Z-order & `ClearChildren`/`SetAsLastChild` lifecycle, and (c) distinct player feedback for container-full vs missing-stock vs offline vs unauthorized.

## Code Intelligence Workflow (Serena + rg/ast-grep + Stop Gate)

The efficiency discipline for this repository is three tracked pieces working
together; use them instead of reading files wholesale or guessing engine APIs:

1. **Own code, symbol-level (Serena MCP, Roslyn `csharp` on .NET 10+ runtime):**
   activate the `XenoEnergistics` project first. For files over ~300 lines, call
   `get_symbols_overview` with `depth=2` (depth 1 stops at `Namespace -> Types`),
   then extract the target method via `find_symbol` — do not read whole files in
   slices. Verified C# `name_path` form is `<Namespace>/<Class>/<Member>` (suffix
   `Class/Member` and leading `/` work identically in `find_referencing_symbols`).
   **Shared-project caveat:** `SharedSource/**/*.Client.cs` files guarded by
   `#if CLIENT` return `{}` in Roslyn symbol overviews because shared files resolve
   under a non-`CLIENT` linked project context (`ClientSource/` files parse fully,
   and references to non-`#if CLIENT` symbols span Client/Shared/Tests); inspect
   `#if CLIENT` blocks with `rg`/`read_file` and verify both Client and Server
   builds via `./build.ps1`. After editing C#, run `get_diagnostics_for_file`.
2. **Vanilla Barotrauma tree, text + structure (`rg` + `ast-grep`):** search
   decompiled sources and vanilla Content XML with `rg`; audit method calls,
   Harmony patch targets, and subclass relationships with `ast-grep` YAML
   `kind:` rules (bare inline patterns miss attribute-decorated, multi-line
   C# signatures; this repo registers patches programmatically via
   `harmony.Patch(...)` in `XeHarmonyPatches.cs` as well as possible
   attribute/`TargetMethod` forms — cover `invocation_expression` too). Never
   point Serena at the decompiled vanilla tree, and for large `class_declaration`
   scans prefer CLI `--json` summarised in the shell instead of dumping bodies.
3. **Stop gate (`tools/stop_gate_hook.py`):** on dirty files it runs the
   second-scale checks — localisation key parity, XML well-formedness, zero
   `<Override>` — before an agent may stop. It complements, never replaces,
   `./build.ps1`. The `.agents/` directory is local tooling configuration and
   intentionally untracked in this repository; the tracked contract is this
   file plus the gate script, so do not cite `.agents/` paths as if cloners
   receive them.

For client UI changes, prefer the offline preview loop when a sibling
`BaroUiPreview` checkout is available: render the panel in English and
Chinese (plus 1280x720 for dense panels), inspect the PNGs directly for
clipping, unlit indicator lamps, and raw localisation keys, and keep preview
harnesses and images outside the shipped mod folder.

## Steam Workshop Changelog Format (Mandatory)

Write **pure player-facing** plain Chinese + English only — **never** include class/method names, internal identifiers, file paths, or build/test metrics (`0w/0e`, test counts, audit counts). Omit `新增与优化` / `Features & QoL` or `修复与兼容` / `Fixes & Compatibility` if empty (e.g., hotfixes keep only Fixes). Always separate Chinese and English with exactly 10 hyphens (`----------`):

```text
vX.Y.Z — 一句话概括本次更新重点

新增与优化
- 一行一件事，写清楚玩家能感知到的变化（需要按键/操作时顺手带括号，如：支持 Alt+H 拖动）
- ...

修复与兼容
- 修复 [什么场景] 下 [什么问题]
- ...

----------

vX.Y.Z — Short Summary of This Release

Features & QoL
- One change per line, focused on player-visible improvements
- ...

Fixes & Compatibility
- Fixed [issue] when [condition]
- ...
```

Rules:
1. Title must be `vX.Y.Z — 标题` / `vX.Y.Z — Short Summary` — no mod name prefix, no `[ZH / 中文]`, no `更新内容`.
2. One item per line starting with `- ` — never pack multiple changes into one line with semicolons.
3. Omit empty sections, and keep exactly 10 hyphens (`----------`) between Chinese and English.
