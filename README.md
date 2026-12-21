# XenoEnergistics

[English](README.md) | [简体中文](README_ZH.md)

**XenoEnergistics (XE)** is an open-source **.NET 8 `IBarotraumaPlugin`** C# mod for **Barotrauma** (`1.15.40.0`). It delivers unified submarine storage, high-scale virtual ME drives, automated crafting & stock maintenance, 1×1 auto-merging wall telemetry displays, a free-layout player HUD canvas (`Alt+H`), **IO Storage / IO Storage - Cabinets** & Item IO Framework compatibility, outpost store XE delivery, bidirectional ship energy storage & wireless power distribution, and zero-override structural cabinet/junction refitting—built with **100% real item conservation** and **zero vanilla `<Override>` XML edits**.

---

## Core Architecture & Design Guarantees

- **Zero Vanilla `<Override>` Tags (`0` Overrides)**: All `23` XE items (`Content/Items/XeItems.xml`, with custom submarine-native sprite & UI icon atlas `Content/Items/XeSprites.png`) are purely additive. Vanilla prefabs, submarines, and third-party mods are never overwritten.
- **100% Real Item Conservation & 300k-Scale Unified Engine**: Items stored in physical linked cabinets or unified virtual ME drive cells (`1k / 4k / 16k / 64k` + `256`-capacity 1:1 `Armory` cell) retain their real Barotrauma prefab, stack/condition/quality state, contained sub-items, and serialized component metadata (`XeVaultSerializer`, GZip + Base64 in memory).
- **Third-Party Storage Compatibility**: Compatible with **IO Storage / IO Storage - Cabinets** (`SlotStackManager`) and **Item IO Framework / IO Boxes** (`<ConditionStorage />`) via `IoStorageSlotStackAdapter` & `XeConditionStorageBridge`—supporting virtual-first accounting, extraction, deposit, reclaim, quotas, and relocator vacuum without emptying boxes.
- **Singleplayer & Multiplayer Parity**: Clean Client/Server split (`XenoEnergistics.Client.dll` + `XenoEnergistics.Server.dll`) over Barotrauma's `IPluginGameNetwork` with server-authoritative mutation, compressed delta/snapshot sync, and server-only TypeRef isolation (`0` UI/Graphics/Input client types leaked into `XenoEnergistics.Server.dll`).
- **Full 13-Language Localization Parity**: `813` synchronized keys across all `13` official Barotrauma language packs (`Content/Texts/*.xml`, `KEY_DIFF = 0`, `PLACEHOLDER_DIFF = 0`).

---

## Key Features

### 1. All-in-One Host Terminal (`xe_terminal` & `xe_wireless_terminal`)
- **Unified Host Hardware**: `xe_terminal` combines the network controller, terminal interface, built-in ME drive bay, core tier upgrade slot (`xe_core_module_2` / `xe_core_module_3`), modular expansion slots (`xe_module_wireless_power`, `xe_module_wireless_ap`, `xe_module_wireless_bridge`), and an integrated `mobilebattery` emergency UPS slot into one compact wall unit.
- **Persistent Header Telemetry**: Live network status (`Online / No Power / No Bandwidth / No Signal / Emergency Cold-Start`), slot & byte capacity bar, **Energy Pool gauge** (charge %, net flow kW, amber reserve floor), and an icon-first `HUD` editor shortcut.
- **4 Dedicated Tabs (Barotrauma-Style Icon Toolbar)**:
  1. **Storage**: Virtualized zero-flicker Grid/List view (`XeStorageGridView`), English & PinIn-style full/initials/polyphone Chinese Pinyin search, boolean tag expressions (`&`, `|`, `!`, parentheses) + Ghost Tag Picker, weapon/tool/container loadout separation with vanilla-style bottom fill bars & `[Shift]` full-sprite payload tooltips, **selectable Default-Open View dropdown menu** (`Remember Last / All / Whitelist / 8 categories`), frameless whitelist star (`K`), padlock Order Lock (`Hold Ctrl` temporarily), AI Item Lock (`L`, synced with vanilla `OrderedToBeIgnored`), manual item pinning (`P`), container locate (`F`), wireless toggle (`O`), direct drag-and-drop deposit, `Shift+Wheel` single-item extraction, and icon-only footer actions (Sort / Deposit Held / Quick Deposit).
  2. **Crafting**: Recipe search & queue management for `xe_auto_assembler`, `xe_auto_medical_assembler`, `xe_auto_deconstructor`, and vanilla `Fabricator` / `Deconstructor` bridges, plus automated rules (`MaintainStock`, `AutoRefill`, `AutoDeconstruct`).
  3. **Drives & Containers**: One-click **Link All Containers / Unlink All** for the entire submarine (and docked vessels, skipping crew-locked & turret-ammo cabinets), zero-flicker differential refresh with **server-synced live container contents** (including IO box overflow & nested sub-container preview), Priority, Access Mode (`Read/Write`, `Read-Only`, `Write-Only`), Role (`Storage`, `Buffer-In`, `Restock`), category quick-tag chips, supply quotas (`From Cab` + `Auto-Craft Missing` + `Evict 0% Empty`), Auto-Zone, **vanilla container tag auto-sync**, in-cabinet **`[XE]` quick rule popover**, full-sub `Import -> Drives`, interactive **Submarine Spatial Radar** minimap with **Hold-to-Pan** camera locate, and Wireless Bridge channel tuning.
  4. **Power & Core**: Dedicated energy & ship power cockpit with uniform Barotrauma-style icon actions (locate reticles, gear settings, pencil permissions).
- **AI Crew Integration**: Submarine bots automatically query and requisition needed items from mounted virtual ME drives and wireless terminals via `XeAiRequisitionBridge`.

### 2. Bidirectional Energy Matrix, UPS & Anti-Deadlock Protection
- **Alien Energy Cells (`xe_energy_cell_1`, `xe_energy_cell_2`)**: Insert into `xe_terminal` built-in slots or any `xe_drive` to form an O(1)-aggregated submarine energy pool (`XeEnergyPoolService`).
- **Tiered Core Upgrades & Single-Port Bidirectional Grid Tie (`power`, `maxwires="1"`)**: Base `xe_terminal` plus `xe_core_module_2 / xe_core_module_3` scales network bandwidth (`16 / 32 / 64` channels) and wireless ship power capacity (`3 kW / 8 kW / 18 kW`). Connect **a single wire** from the terminal's `power` port to a main ship junction box (strictly `maxwires="1"`, never acting as a junction box): `XeControllerComponent` handles intake/wireless/smooth charging while its companion Battery-priority emitter backfeeds deficits and blackouts over that same wire—never draining ship batteries or causing reactor overvoltage spikes.
- **Core Tuning & 3-Tier Visual Crew Permissions**: Manage all input/output policies directly in the terminal—switch between `XE Only`, `Peak Shave` (configurable `ReserveRatio` 0%–80%), and `Full Backup`, pause/resume grid charging or tune `ChargeRateLimitRatio` (0%–100%), and configure `Storage`, `Admin`, and `Craft` permissions visually by job (including modded jobs) or living crew member (`char:<Name>`), while strictly blocking passengers, prisoners, handcuffed/incapacitated actors, and non-allied teams.
- **UPS, Staggered Recovery & Emergency Cold-Start**:
  - Built-in `mobilebattery` emergency UPS keeps core terminals/drives online during ship blackouts.
  - Configurable `RestartDelaySeconds` (0–30s) delays heavy nodes (such as auto-assemblers) after power restoration while restoring storage immediately at 0s.
  - **Emergency Cold-Start**: If ship power, UPS, and energy cells are all exhausted, terminals drop into read-only survival Cold-Start mode so fuel rods, oxygen tanks, batteries, and medical supplies are never locked inside.

### 3. Zero-Override Wireless Ship Power Distribution & 90s 3-Curve Trend Graph
- **Seamless Wire-Optional Takeover**: With `xe_module_wireless_power` installed, enroll any vanilla `Powered` consumer (engines, pumps, oxygen generators, turrets/supercapacitors, fabricators, lights; excluding reactors & junction boxes) via `xe_linker` (`LMB` single, `Shift+LMB` whole room, `RMB` cycle tier) or `Enroll Whole Sub`. Physically wired devices stay under grid wires; disconnecting wires automatically shifts them to XE wireless supply with **zero double-counting**.
- **Priority Load-Shedding & Power Profiles**:
  - Tiers: `Critical > Standard > Low`. Under power deficit, voltage degrades sequentially from `Low -> Standard -> Critical`.
  - 4 Presets (`XePowerGridProfile`): `Normal`, `SilentRunning`, `Combat`, and `EmergencyBattery`.
- **Native 90s 3-Curve Oscilloscope (`XePowerCoreTab`)**: Real-time `GUICustomComponent` graph plotting Energy Pool `%` (green), Submarine Reactor Output `kW` (gold), Wireless Grid Load `kW` (cyan), Reserve Floor (amber line), and Load-Shedding windows (red bands) with hover readouts.

### 4. Auto-Merging 1×1 Wall Displays, Vanilla Display Binding & Free HUD Canvas
- **`xe_display_panel`**: Compact 1×1 wall panels with magnetic snap preview (`Hold Shift` for free placement) automatically merge with adjacent matching-group panels into seamless `2×1`, `2×2`, or larger multi-tile dashboards (`ItemStock`, `ProgressBar`, `StockChart`, `MachineStatus`, `FaultList`, `RemoteSwitch`, `NetworkPerf`, `EnergyPool`, `CustomText`).
- **Player Screen HUD Free Canvas (`Alt+H` editor / `Alt+J` toggle)**: Pin wall display cards or build custom floating HUD overlays (item stock, energy pool, submarine faults, auto-craft progress, network status, notes) with free drag-and-resize, snap alignment, vanilla HUD safe-zone guides, and local layout persistence.
- **Vanilla `textdisplay` / `numberdisplay` Wireless Binding**: Bind stock counts & alerts wirelessly via `xe_linker` without running extra data wires.

### 5. Zero-Override Structural Relocator (`xe_relocator` & `xe_packed_fixture`)
- Safely dismantles empty, unwired vanilla static wall cabinets, ammo racks, diving lockers, and junction boxes/relays into portable `xe_packed_fixture` crates (preserving prefab ID, condition %, quality, scale, `FlippedX`, tags, and `SpriteColor`), and deconstructs unneeded crates into `2x steel`.
- **`Shift + LMB` Vacuum-to-ME & Pack**: Vacuums all items in the target cabinet into the online XE network before dismantling; if capacity/filter rules prevent emptying it, dismantling aborts safely with zero item loss.
- **Snap Deployment**: Holding `xe_packed_fixture` renders a `4px` grid-snapped translucent wall preview inside player submarine hulls (`RMB` to flip horizontally, `Aim + LMB` to place).

---

## Security, Privacy & Open-Source Audit Statement

Because Barotrauma C# plugins execute with full .NET runtime capabilities, this repository is **100% open-source** with **no obfuscation** and **no compiled binaries tracked in Git** (`.dll` / `.pdb` artifacts are excluded via `.gitignore` and built reproducibly from source).

### Verifiable Code Guarantees
1. **Zero External Network Access**: No references to `System.Net`, `HttpClient`, `WebClient`, `WebRequest`, `Socket`, `Dns`, or external endpoints. All multiplayer packets strictly pass through Barotrauma's built-in `IPluginGameNetwork` (`ClientMessenger` / `ServerMessenger`).
2. **Strictly Scoped Local Filesystem Usage**: No registry access, no file deletion, and no arbitrary filesystem scanning. Only two explicit, user-scoped paths touch disk:
   - `ClientSource/HudOverlay/XeHudLayoutStore.cs`: saves/loads the player's HUD card layout JSON to `%LOCALAPPDATA%\Daedalic Entertainment GmbH\Barotrauma\ModSettings\XenoEnergistics_HudLayout.json`.
   - `SharedSource/Core/XeConsoleCommands.cs`: optional `xe_power_diag` developer command appends diagnostic text to `%LOCALAPPDATA%\Daedalic Entertainment GmbH\Barotrauma\ModData\XenoEnergistics\power_diag.log` (only when explicitly invoked via console).
   - `SharedSource/Storage/XeVaultSerializer.cs` operates purely on in-memory `MemoryStream` + `GZipStream` buffers.
3. **Zero Native P/Invoke, Unsafe Code, or Process Spawning**: Zero occurrences of `DllImport`, `LibraryImport`, `Marshal`, `unsafe`, `Process.Start`, or shell invocations.
4. **Zero Personal Identifiers or Telemetry**: No SteamID, IP address, hardware ID, OS username, or analytics collection. `Authority.GetClientKey` uses only Barotrauma's ephemeral per-session `Client.SessionId` integer (`ushort/ulong`) solely to manage UI snapshot subscriptions.
5. **Complete Harmony Patch Inventory (`SharedSource/Core/XeHarmonyPatches.cs` — `22` patched methods / `23` hooks)**:

| # | Target | Type | Scope | Purpose |
|---|---|---|---|---|
| 1 | `Wire.Connect` | Postfix | Shared | Refresh XE topology when `xe_data` wires are connected |
| 2 | `Wire.RemoveConnection(Item)` | Postfix | Shared | Refresh XE topology when `xe_data` wires are removed from an item |
| 3 | `Wire.RemoveConnection(Connection)` | Postfix | Shared | Refresh XE topology when an `xe_data` wire pin disconnects |
| 4 | `Item.Remove` | Postfix | Shared | Clean up XE node/bus/display/wireless-power bindings on removal |
| 5 | `AIObjectiveGetItem.HandlePotentialItems` | Prefix | Shared | Allow AI crew bots to source tools/ammo/meds from XE ME storage |
| 6 | `Powered.UpdatePower` | Postfix | Shared | Inject tier-allocated voltage into unwired enrolled ship power consumers |
| 7 | `Powered.ValidPowerConnection` | Prefix | Shared | Permit XE host bidirectional power grid coupling on valid connections |
| 8 | `Powered.UpdateGrids` | Postfix | Shared | Keep XE wireless/bidirectional power tracking synchronized on grid rebuild |
| 9 | `Holdable.GetAttachPosition` | Postfix | Shared | Magnetic grid snap alignment for adjacent 1×1 `xe_display_panel` tiles |
| 10 | `Holdable.CanBeAttached` | Postfix | Shared | Allow flush wall attachment for merging `xe_display_panel` clusters |
| 11 | `Inventory.UpdateDragging` | Prefix | Client | Support drag-and-drop insertion into virtualized XE terminal views |
| 12 | `CharacterHUD.Draw` | Postfix | Client | Render world overlays (linker lines, locator beacons, wall displays, HUD overlay) |
| 13 | `CharacterHUD.Update` | Postfix | Client | Handle hotkeys (`Alt+H`/`Alt+J`), click routing for wall displays, and HUD editor |
| 14 | `CharacterHUD.AddToGUIUpdateList` | Postfix | Client | Keep active XE client overlays and HUD editor in Barotrauma's GUI update pass |
| 15 | `Fabricator.CreateGUI` | Postfix | Client | Add XE recipe ingredient pull button onto vanilla Fabricator HUD |
| 16 | `Fabricator.UpdateHUDComponentSpecific` | Postfix | Client | Update Fabricator XE bridge button state |
| 17 | `MiniMap.CreateGUI` | Postfix | Client | Hook XE locator integration on Status Monitor minimap |
| 18 | `MiniMap.SearchItems` | Postfix | Client | Include virtual ME drive items in submarine Status Monitor item search |
| 19 | `CharacterInventory.GetQuickUseAction` | Prefix + Postfix | Client | Guard quick-use interactions when equipping/attaching XE wall display panels |
| 20 | `Item.TryInteract` | Prefix | Client | Route `xe_linker` / `xe_relocator` world clicks without opening target cabinets |
| 21 | `Camera.MoveCamera` | Prefix | Client | Support Hold-to-Pan camera focus onto located cabinets/devices |
| 22 | `GUI.Update` | Postfix | Client | Commit newly shown XE tabs, drawers, and rebuilt inspectors into `GUI.updateList` before Frame 0 draws (zero-flicker UI) |

### Independent Verification Commands
Anyone auditing or building from source can verify these guarantees directly:

```powershell
# 1. Run unit tests
dotnet test Tests/XenoEnergistics.Tests.csproj -c Release

# 2. Scan source files for network, filesystem, process, native code, or personal identifier APIs
rg -n -g '!**/bin/**' -g '!**/obj/**' `
  "System\.Net|HttpClient|WebClient|Socket|Process\.Start|DllImport|Registry|Environment\.GetEnvironmentVariable|File\.|Directory\.|unsafe\b|SteamID|IPAddress" .

# 3. Verify zero <Override> vanilla XML patches
rg -n "<Override" Content/
```

---

## Building from Source & Installation

### Requirements
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- Barotrauma (`1.15.40.0` or compatible) installed locally

### Automatic Path Resolution
The `.csproj` files automatically resolve `BarotraumaCore.dll` / `Barotrauma.dll` / `DedicatedServer.dll` in order from:
1. Explicit MSBuild `-p:BarotraumaDir="..."` or environment variable `BAROTRAUMA_DIR`
2. Relative installation directory (`..\..\..`, when cloned directly inside `<Barotrauma>/LocalMods/XenoEnergistics`)
3. Default Windows Steam path fallback (`C:\Program Files (x86)\Steam\steamapps\common\Barotrauma`)

### Build & Test
```powershell
git clone https://github.com/lurmou/XenoEnergistics.git
cd XenoEnergistics

# Option A: Cloned inside <Barotrauma>/LocalMods/XenoEnergistics
./build.ps1

# Option B: Cloned elsewhere, pass your Barotrauma install folder
./build.ps1 -BarotraumaDir "D:\SteamLibrary\steamapps\common\Barotrauma"
```
This compiles `bin/Client/XenoEnergistics.Client.dll`, `bin/Server/XenoEnergistics.Server.dll`, and runs the full `XenoEnergistics.Tests` xUnit suite (`209` tests). Enable **XenoEnergistics** in Barotrauma's Mods menu after building.

---

## Quick-Start & Testing Console Commands (`F3`)

Works directly in singleplayer (`enablecheats` not required); in multiplayer, requires server admin `ManageRound` or `ConsoleCommands` permission.

| Command | Description |
|---|---|
| `xe_debug [on\|off\|toggle]` | Toggle unconditional debug mode (bypasses power, bandwidth & permission checks for sandbox testing) |
| `xe_kit` | Spawn a full XE starter kit (host terminal, modules, drive, assembler, storage/energy cells, display panels, linker, relocator, wireless terminal) |
| `xe_quick` | Enable debug mode and spawn a wall-mounted host terminal at player position |
| `xe_drive` | Spawn a preloaded ME Drive with `1k / 4k / 16k / 64k / Armory` cells |
| `xe_assembler` | Spawn a wall-mounted Auto-Assembler |
| `xe_wireless` | Spawn a Wireless AP expansion module and a handheld Wireless Terminal |
| `xe_linkall` | Auto-link submarine containers (including IO boxes) to online host terminals |
| `xe_status` | Print diagnostics for all grids, drives, cells, machines, jobs, and offline reasons |
| `xe_power_diag` | Dump detailed ship power / wireless grid / bidirectional inverter telemetry to log |
| `xe_selftest` | Run in-game automated end-to-end storage, crafting, power, and high-load soak tests |
| `xe_flood [start\|bench\|status\|stop]` | Live random item injector (`rate`, `mixed\|bulk\|weapons`, `duration`, `extract`) & standalone Bulk L1 / Loaded Weapons L2 I/O latency + stutter benchmark |

---

## Repository Structure

```text
XenoEnergistics/
├── ClientSource/          # Client-only net handlers, HUD overlay, world renderers, and terminal/editor UI
├── ServerSource/          # Server-only net handlers and multiplayer broadcast sync
├── SharedSource/          # Core runtime, Harmony patches, storage, IO bridge, crafting, power, display, AI bridge
├── Tests/                 # Standalone xUnit test suite (XenoEnergistics.Tests.csproj)
├── Content/               # Additive XML item definitions (XeItems.xml), custom sprites (XeSprites.png) & EN/CN texts
├── docs/ROADMAP.md        # Public roadmap, completed milestones & engineering decisions
├── AGENTS.md              # Contributor & AI session engineering checklist
├── XenoEnergistics.sln    # Visual Studio / .NET solution
├── PluginInfo.xml         # Barotrauma IBarotraumaPlugin assembly manifest
├── filelist.xml           # Barotrauma content package manifest
├── build.ps1              # Cross-machine Release build & test script
└── LICENSE                # MIT License
```

---

## License

Licensed under the [MIT License](LICENSE).
