# XenoEnergistics Roadmap & Engineering Decisions

> Single source of truth for **what is done**, **what was explicitly rejected/deferred**, and **what comes next**.
> Read this file first before proposing or implementing any new feature.

---

## 1. Non-Negotiable Engineering & Security Invariants

1. **Zero `<Override>` Vanilla XML Modifications**: All items in `Content/Items/XeItems.xml` must remain purely additive (`OVERRIDE_COUNT = 0`). Never overwrite vanilla items, submarines, or third-party mods.
2. **100% Real Item & State Conservation**: Never spawn/delete-and-recreate items or fixtures by prefab ID alone. Preserve condition, quality, tags, scale, flip state, sprite color, and nested container payloads (`XeVaultSerializer`).
3. **Strict Security & Privacy Boundaries**: Zero external network I/O (`System.Net` / `HttpClient` / `Socket`), zero host disk I/O (`File` / `Directory` / `Registry`), zero `DllImport` / `unsafe` / `Process.Start`, and zero telemetry/personal IDs (`SteamID` / `IPAddress`). Never commit `.dll` / `.pdb` binaries or machine-specific local paths.
4. **Client/Server Split & Bilingual Parity**:
   - `XenoEnergistics.Server.dll` must compile with **0 warnings / 0 errors** and contain zero Client-only TypeRefs (only `Barotrauma.Camera` from `ItemComponent.Update`).
   - `Content/Texts/ChineseSimplified.xml` and `Content/Texts/English.xml` must keep 100% key parity (`KEY_DIFF = 0`).

---

## 2. Completed Baseline (`v0.1.0`)

- **Core ME Storage & Automation (`Stage A`)**: `xe_controller_1/2/3`, `xe_terminal`, `xe_wireless_terminal`, `xe_wireless_ap`, `xe_wireless_bridge`, `xe_drive`, `xe_cell_1k/4k/16k/64k`, `xe_armory_cell`, `xe_storage_bus` (`Storage` / `BufferIn` / `PickupOut`, quotas, auto-zone), `xe_auto_assembler`, vanilla Fabricator/Deconstructor bridge, AI crew requisition, PinIn full/initials/polyphone Pinyin & `& | !` boolean tag search, ghost tag picker, item pinning (`*`), double-click & both-hands deposit.
- **Modular Wall Displays & Vanilla Display Binding (`Stage B`)**: Multi-tile auto-merging `xe_display_panel` (9 widget types, interactive WYSIWYG drag/resize canvas) and wireless binding for vanilla `textdisplay` / `numberdisplay`.
- **Pooled Energy Matrix & Anti-Deadlock Backup (`Stage C`)**: `xe_energy_cell_1/2` pooled energy matrix (`XeEnergyPoolService`), unified controller (`xe_controller_1/2/3`) bidirectional `power_out` grid tie (`1.05 / 0.98` hysteresis deadband) & tiered wireless capacity (`3 kW / 8 kW / 20 kW`), 1-slot generic `mobilebattery` UPS, `RestartDelaySeconds` (0–30s) staggered recovery, and terminal **Emergency Cold-Start** survival extraction.
- **Wireless Ship Power & Zero-Override Structural Refit (`Stage D`)**:
  - `D1`: Enroll vanilla `Powered` ship consumers via `xe_linker` (`LMB` / `Shift+LMB` room / `RMB` tier) or `Enroll Whole Sub`, with `Critical > Standard > Low` priority shedding once physical wires are disconnected and `Wired (Unplug)` clarity badges.
  - `D2`: `xe_relocator` + `xe_packed_fixture` to dismantle/relocate empty, unwired vanilla cabinets, racks, diving lockers, junction boxes, and relays (`4px` grid-snapped wall preview + `RMB` flip + recycle to `2x steel`).
- **Energy & Logistics Deep Refinement & Cockpit UI (`Stage D+` / `D++`)**:
  - Zero-GC cached hot path + `5s / 30s` rolling EMA demand telemetry + 4 Power Profiles (`Normal`, `SilentRunning`, `Combat`, `EmergencyBattery`).
  - Unified Controller `ReserveRatio` (`0%–80%`), `ChargeRateLimitRatio` (`10%–100%`), Visual Crew & Job Permissions picker (`char:<Name>` + vanilla jobs), Submarine Spatial Radar minimap, Hold-to-Pan camera locate, and `Grid Shedding` fault alerts on `xe_display_panel`.
  - `Shift + LMB` on `xe_relocator` safely vacuums cabinet contents into the online ME network before packing (aborting cleanly with zero item loss if any item cannot fit).
  - Terminal upgraded to 4 tabs (**Storage**, **Crafting**, **Drives & Buses**, **Power & Core**), persistent header Energy Pool bar, and a native **90s 3-curve oscilloscope trend graph** (Charge %, Supply/Shore kW, Wireless Load kW, Reserve floor, Shedding bands, hover crosshair).
- **Full Open-Source Rebrand**: Unified repository, assemblies, namespaces, XML identifiers, console commands (`xe_kit`, `xe_status`, etc.), and localization under `XenoEnergistics` (`XE / xe_*`) on GitHub (`v0.1.0` codebase, `99/99` xUnit tests).

---

## 3. Explicitly Rejected or Deferred Decisions (Do Not Re-Propose)

- **No `stock_sense` HUD overlay**: Rejected for cluttering the vanilla UI.
- **No custom emergency-only battery item**: Rejected in favor of reusing any vanilla `mobilebattery` in the Controller's 1-slot UPS bay + `xe_energy_cell_1/2` + Emergency Cold-Start.
- **Deferred — Cross-Zone Wireless Network & IO Mirror Bay**: Deferred until a future major base/outpost expansion (e.g., *Home Harbor* / outpost DLC) where multi-structure/cross-hull distances make wireless mirroring meaningful. Single-submarine logistics already covers all vanilla weapon/ammo sharing natively.
- **No `<Override>` Vanilla Edits**: Never fall back to XML overrides for convenience.

---

## 4. Planned Next Steps

### Gate 1 — `v0.1.0` Real-Game Playtest & First Release (Current Priority)
- [ ] **Fresh-Save Playtest (Singleplayer & Listen/Dedicated MP)**:
  - Verify `xe_kit` / `xe_debug off` full loop: Energy Matrix charge/discharge hysteresis, `Reserve` & `Charge Cap` clamping, Controller UPS + `RestartDelaySeconds`, Emergency Cold-Start, `Silent/Combat/Eco` wireless profiles, 90s 3-curve trend graph accuracy, `xe_display_panel` alerts, and `xe_relocator` `Shift+LMB` vacuum-to-ME packing.
- [ ] **Balance & UX Tuning**:
  - Tune crafting recipes, component prices, skill requirements, wireless power voltage recovery smoothness, and any UI clipping found in 1080p/1440p/4K HUD scaling.
- [ ] **GitHub Release & Steam Workshop Packaging**:
  - Capture showcase screenshots/GIFs, verify mod description/tags, publish GitHub `v0.1.0` Release (or Workshop build instructions).

### Stage E — Circuit & Wall-Screen Tactical Automation (Next Feature Milestone)
- [ ] **Signal-Driven Tactical Mode Switching (`xe_controller_1/2/3`)**:
  - Add optional signal input pins (`set_profile` / `silent_in` / `combat_in` / `eco_in`) and status output pins (`shedding_out`, `energy_pct_out`) on `xe_controller_1/2/3` so bridge levers, navigation terminal custom buttons, or reactor alarms can switch power profiles or trigger sirens without opening a terminal.
- [ ] **Interactive Wall-Screen Profile Widget (`xe_display_panel`)**:
  - Add a clickable widget mode allowing crew to toggle `Normal / Silent / Combat / Eco` directly from bridge wall screens alongside `RemoteSwitch`.
- [ ] **Energy-Aware `xe_level_emitter`**:
  - Extend `xe_level_emitter` beyond item counts to support emitting redstone/Barotrauma signals based on **Energy Pool % thresholds** (e.g. `<= 25%` auto-start backup generator/alarm) and **Wireless Grid Shedding state**.

### Stage F — Expanded Refit Scope & Large-Sub Stress Hardening
- [ ] **Safe Wall-Lamp Relocation (`LightComponent`)**:
  - Evaluate allowing unwired static cabin wall lights (excluding exterior/hull-bound floodlights or mission props) to be packed/relocated via `xe_relocator` + powered wirelessly, enabling full cabin lighting + power-cable refits.
- [ ] **Packed Fixture Tooltip Polish & Deconstruct Preview**:
  - Surface packed item original name, condition %, quality tier, and flip direction cleanly in inventory/HUD hover tooltips.
- [ ] **Large-Submarine & High-Ping MP Stress Audit**:
  - Profile Tier-3 submarine with 100+ enrolled wireless power devices and rapid reactor load swings to ensure sustained zero-GC frame budgets and compact net-sync packet sizes.

### Stage G — Long-Term / DLC-Gated Expansion
- [ ] **Outpost / Cross-Hull Wireless Power & IO Mirror Bay** *(wait for future base-building / outpost DLC)*:
  - Long-range docked-to-outpost wireless network bridging and dedicated remote IO mirror bays for multi-sector permanent bases.
