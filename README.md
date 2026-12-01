# XenoEnergistics

[English](README.md) | [简体中文](README_ZH.md)

**XenoEnergistics (XE)** is an open-source **.NET 8 `IBarotraumaPlugin`** C# mod for **Barotrauma** (`1.15.33.2`), inspired by *Applied Energistics 2 (AE2)* and *GTO (GregTech Odyssey)*. It delivers unified submarine storage, virtual ME drives, automated crafting & stock maintenance, modular wall telemetry displays, GTO-style bidirectional ship energy storage & wireless power distribution, and zero-override structural cabinet/junction refitting—built from the ground up with **100% real item conservation** and **zero vanilla `<Override>` XML edits**.

---

## Core Architecture & Design Guarantees

- **Zero Vanilla `<Override>` Tags (`0` Overrides)**: All 23 XE items (`Content/Items/XeItems.xml`) are purely additive. Vanilla prefabs, submarines, and third-party mods are never overwritten.
- **100% Real Item Conservation**: Items stored in physical linked cabinets or virtual ME drive cells (`1k / 4k / 16k / 64k / Armory`) retain their real Barotrauma prefab, stack/condition/quality state, contained sub-items, and serialized component metadata (`XeVaultSerializer`, GZip + Base64 in memory).
- **Singleplayer & Multiplayer Parity**: Clean Client/Server split (`XenoEnergistics.Client.dll` + `XenoEnergistics.Server.dll`) over Barotrauma's `IPluginGameNetwork` with server-authoritative mutation and server-only TypeRef isolation (0 UI/Graphics/Input client types leaked into `XenoEnergistics.Server.dll`).
- **Full Localization Parity**: `432` paired English (`Content/Texts/English.xml`) and Simplified Chinese (`Content/Texts/ChineseSimplified.xml`) string keys (`KEY_DIFF = 0`).

---

## Key Features

### 1. Unified Logistics Terminal (`xe_terminal` & `xe_wireless_terminal`)
- **Persistent Header Telemetry**: Live network status (`Online / No Power / No Bandwidth / No Signal / Emergency Cold-Start`), slot & byte capacity bar, and an always-visible **Energy Pool gauge** (charge %, net flow kW, and amber reserve threshold marker).
- **4 Dedicated Tabs**:
  1. **Storage**: Virtualized zero-flicker Grid/List view (`XeStorageGridView`), English & PinIn full/initials/polyphone Chinese Pinyin search, AE2-style boolean tag expressions (`&`, `|`, `!`, parentheses) + Ghost Tag Picker, manual item pinning (`*`), direct drag-and-drop, double-click & both-hands deposit, and `Shift`-freeze layout during extraction.
  2. **Crafting**: Recipe search & queue management for `xe_auto_assembler` and vanilla `Fabricator` / `Deconstructor` bridges, plus automated rules (`MaintainStock`, `AutoRefill`, `AutoDeconstruct`).
  3. **Drives & Buses**: Priority (`P0+`), Access Mode (`RW / RO / WO`), Role (`Storage / BufferIn / PickupOut`), category quick-tag chips, supply quotas (`From Cab` + `Auto-Craft Missing` + `Evict 0% Empty`), Auto-Zone, full-sub `Import -> Drives`, interactive **Submarine Spatial Radar** minimap with **Hold-to-Pan** camera locate, and Wireless AP/Bridge channel management.
  4. **Power & Core**: Dedicated energy & ship power cockpit (detailed below).
- **AI Crew Integration**: Submarine bots automatically query and requisition needed items from mounted virtual ME drives and wireless terminals via `XeAiRequisitionBridge`.

### 2. GTO Energy Matrix, UPS & Anti-Deadlock Protection
- **Alien Energy Cells (`xe_energy_cell_1`, `xe_energy_cell_2`)**: Insert into any `xe_drive` slot to form an O(1)-aggregated submarine energy pool (`XeEnergyPoolService`).
- **Unified Logistics & Wireless Power Controller (`xe_controller_1/2/3` `power_in` + `power_out`)**: Single controller unifies ME bandwidth (`16 / 32 / 64`), tiered wireless ship power capacity (`3 kW / 8 kW / 20 kW`), supercapacitor coupling, and single-wire bidirectional grid tie—absorbing surplus above `1.05x` load and discharging back below `0.98x` load with zero oscillation deadband, 5-second EMA flow/ETA smoothing, and `1.0s` batched condition writeback.
- **Core Tuning & Visual Crew Permissions**: Switch between `XE Only`, `Peak Shave` (configurable `ReserveRatio` 0%–80%), and `Full Backup`, adjust `ChargeRateLimitRatio` (10%–100%), and configure Manage/Craft permissions visually by vanilla job or living crew member (`char:<Name>`).
- **Controller UPS & Staggered Recovery (`xe_controller_1/2/3`)**:
  - 1-slot generic `mobilebattery` emergency UPS keeps core terminals/drives online during ship blackouts (slowly recharges when main power returns).
  - Configurable `RestartDelaySeconds` (0–30s) delays heavy nodes (such as auto-assemblers) after power restoration while bringing terminals/drives online immediately at 0s.
  - **Emergency Cold-Start**: If both ship power and UPS/energy cells are depleted, terminals drop into read-only survival Cold-Start mode so fuel rods, oxygen tanks, batteries, and medical supplies are never locked inside the network.

### 3. Zero-Override Wireless Ship Power Distribution & 90s 3-Curve Trend Graph
- **Seamless Wire-Optional Takeover**: Enroll any vanilla `Powered` consumer (engines, pumps, oxygen generators, turrets/supercapacitors, fabricators, lights; excluding reactors & junction boxes) via `xe_linker` (`LMB` single, `Shift+LMB` whole room, `RMB` cycle tier) or `Enroll Whole Sub`. Physically wired devices stay under grid wires; disconnecting wires automatically shifts them to XE wireless supply with **zero double-counting**.
- **Priority Load-Shedding & Power Profiles**:
  - Tiers: `Critical > Standard > Low`. Under power deficit, voltage degrades sequentially from `Low -> Standard -> Critical`.
  - 4 Presets (`XePowerGridProfile`): `Normal`, `SilentRunning` (cuts `Low` without false shedding alerts), `Combat` (promotes turrets & `PowerContainer`s to `Critical`), and `EmergencyBattery` (`Critical` only).
- **Zero-GC Hot Path & Rolling EMA**: Flat cached consumer table (`CachedConsumer`) avoids per-frame allocations/reflection and computes `5s` & `30s` EMA demand.
- **Native 90s 3-Curve Oscilloscope (`XePowerCoreTab`)**: Real-time `GUICustomComponent` graph plotting Energy Pool `%` (green), Submarine Reactor Output `kW` (gold), Wireless Grid Load `kW` (cyan), Reserve Floor (amber line), and Load-Shedding windows (red bands) with interactive mouse-hover readouts.

### 4. Modular Wall Displays & Vanilla Display Binding
- **`xe_display_panel`**: Adjacent wall panels on matching `MergeGroup` auto-merge into seamless multi-tile dashboards (`ItemStock`, `ProgressBar`, `StockChart`, `MachineStatus`, `FaultList`, `RemoteSwitch`, `NetworkPerf`, `EnergyPool`) with Reserve tick, Profile badge, Wireless EMA readout, and automated `Grid Shedding` fault alerts.
- **Vanilla `textdisplay` / `numberdisplay` Wireless Binding**: Bind stock counts & alerts wirelessly via `xe_linker` without dragging data cables across walls.

### 5. Zero-Override Structural Relocator (`xe_relocator` & `xe_packed_fixture`)
- Safely dismantles empty, unwired vanilla static wall cabinets, ammo racks, diving lockers, and junction boxes/relays into portable `xe_packed_fixture` crates (preserving prefab ID, condition %, quality, scale, `FlippedX`, tags, and `SpriteColor`), and deconstructs unneeded crates into `2x steel`.
- **AE2-Style `Shift + LMB` Vacuum-to-ME & Pack**: Holding `Shift + LMB` vacuums all items in the target cabinet into the online XE network (with self-insertion exclusion) before dismantling; if storage/filter capacity is insufficient and any item remains, dismantling aborts safely with zero item loss.
- **Snap Deployment**: Holding `xe_packed_fixture` renders a `4px` grid-snapped translucent wall preview inside player submarine hulls (`RMB` to flip horizontally, `Aim + LMB` to place).

---

## Security, Privacy & Open-Source Audit Statement

Because Barotrauma C# plugins execute with full .NET runtime capabilities, this repository is **100% open-source** with **no obfuscation** and **no compiled binaries tracked in Git** (`.dll` / `.pdb` artifacts are excluded via `.gitignore` and built reproducibly from source).

### Verifiable Code Guarantees
1. **Zero External Network Access**: No references to `System.Net`, `HttpClient`, `WebClient`, `WebRequest`, `Socket`, `Dns`, or external endpoints. All multiplayer packets strictly pass through Barotrauma's built-in `IPluginGameNetwork` (`ClientMessenger` / `ServerMessenger`).
2. **Zero Host Filesystem Reads/Writes**: No disk file creation, reading, deletion, or registry access anywhere in the codebase. The only `System.IO` / `System.IO.Compression` usage (`SharedSource/Storage/XeVaultSerializer.cs`) operates strictly on in-memory `MemoryStream` + `GZipStream` buffers to compress/decompress item XML stored in Barotrauma component save fields.
3. **Zero Native P/Invoke, Unsafe Code, or Process Spawning**: Zero occurrences of `DllImport`, `LibraryImport`, `Marshal`, `unsafe`, `Process.Start`, or shell invocations.
4. **Zero Personal Identifiers or Telemetry**: No SteamID, IP address, hardware ID, OS username, environment variable, or analytics collection. `Authority.GetClientKey` uses only Barotrauma's ephemeral per-session `Client.SessionId` integer (`ushort/ulong`) solely to clean up UI snapshot subscriptions when a player disconnects.
5. **Complete Harmony Patch Inventory (`SharedSource/Core/XeHarmonyPatches.cs`)**:

| # | Target | Type | Scope | Purpose |
|---|---|---|---|---|
| 1 | `Wire.Connect` | Postfix | Shared | Refresh XE topology when `xe_data` wires are connected |
| 2 | `Wire.RemoveConnection(Item)` | Postfix | Shared | Refresh XE topology when `xe_data` wires are removed from an item |
| 3 | `Wire.RemoveConnection(Connection)` | Postfix | Shared | Refresh XE topology when an `xe_data` wire pin disconnects |
| 4 | `Item.Remove` | Postfix | Shared | Clean up XE node/bus/display/wireless-power bindings on removal |
| 5 | `AIObjectiveGetItem.HandlePotentialItems` | Prefix | Shared | Allow AI crew bots to source tools/ammo/meds from XE ME storage |
| 6 | `Powered.UpdatePower` | Postfix | Shared | Inject tier-allocated voltage into unwired enrolled ship power consumers |
| 7 | `Inventory.UpdateDragging` | Prefix | Client | Support drag-and-drop insertion into virtualized XE terminal views |
| 8 | `CharacterHUD.Draw` | Postfix | Client | Render world overlays (linker lines, locator beacons, wall display screens) |
| 9 | `CharacterHUD.Update` | Postfix | Client | Handle hotkeys & click routing for XE world displays and terminal |
| 10 | `CharacterHUD.AddToGUIUpdateList` | Postfix | Client | Keep active XE client overlays in Barotrauma's GUI update pass |
| 11 | `Fabricator.CreateGUI` | Postfix | Client | Add XE recipe ingredient pull button onto vanilla Fabricator HUD |
| 12 | `Fabricator.UpdateHUDComponentSpecific` | Postfix | Client | Update Fabricator XE bridge button state |
| 13 | `MiniMap.CreateGUI` | Postfix | Client | Hook XE locator integration on Status Monitor minimap |
| 14 | `MiniMap.SearchItems` | Postfix | Client | Include virtual ME drive items in submarine Status Monitor item search |

### Independent Verification Commands
Anyone auditing or building from source can verify these guarantees directly:

```powershell
# 1. Run unit tests
dotnet test Tests/XenoEnergistics.Tests.csproj -c Release

# 2. Scan source files for network, filesystem, process, native code, or personal path leaks
rg -n -g '!**/bin/**' -g '!**/obj/**' `
  "System\.Net|HttpClient|WebClient|Socket|Process\.Start|DllImport|Registry|Environment\.GetEnvironmentVariable|File\.|Directory\.|unsafe\b|SteamID|IPAddress" .

# 3. Verify zero <Override> vanilla XML patches
rg -n "<Override" Content/
```

---

## Building from Source & Installation

### Requirements
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- Barotrauma (`1.15.33.2` or compatible) installed locally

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
This compiles `bin/Client/XenoEnergistics.Client.dll`, `bin/Server/XenoEnergistics.Server.dll`, and runs the full `XenoEnergistics.Tests` xUnit suite (`99` tests). Enable **XenoEnergistics** in Barotrauma's Mods menu after building.

---

## Developer / Testing Console Commands (`F3`)

| Command | Description |
|---|---|
| `xe_debug [on\|off\|toggle]` | Toggle unconditional debug mode (bypasses power, bandwidth & permission checks for sandbox testing) |
| `xe_kit` | Spawn a full XE starter kit (controller, terminal, drive, assembler, cells, energy cells, display panels, buses, linker, relocator, wires, tools) |
| `xe_quick` | Enable debug mode and spawn a wall-mounted terminal at player position |
| `xe_drive` | Spawn a preloaded ME Drive with `1k / 4k / 16k / 64k / Armory` cells |
| `xe_assembler` | Spawn a wall-mounted Auto-Assembler |
| `xe_wireless` | Spawn a Wireless AP and a handheld Wireless Terminal |
| `xe_linkall` | Auto-link submarine containers to existing storage buses |
| `xe_status` | Print diagnostics for all grids, drives, cells, machines, jobs, and offline reasons |

---

## Repository Structure

```text
XenoEnergistics/
├── ClientSource/          # Client-only net handlers, world renderers, and terminal/editor UI
├── ServerSource/          # Server-only net handlers and multiplayer broadcast sync
├── SharedSource/          # Core runtime, Harmony patches, storage, crafting, power, display, AI bridge
├── Tests/                 # Standalone xUnit test suite (XenoEnergistics.Tests.csproj)
├── Content/               # Additive XML item definitions (XeItems.xml) & EN/CN localizations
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
