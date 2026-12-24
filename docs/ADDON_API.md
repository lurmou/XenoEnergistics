# XenoEnergistics Addon & Extension API

> Applies to `XenoEnergistics` `v0.3.2+` (Barotrauma `1.15.40.0`, native `.NET 8` plugin, zero LuaCs dependency).
> Source namespaces remain stable; addons compile against `XenoEnergistics.Client.dll` / `XenoEnergistics.Server.dll` as `<Private>false</Private>`.

---

## 1. External Virtual Storage Adapter (`XeExternalStorageRegistry`)

Integrate custom stacked/virtual storage mods (e.g., Material IO, custom crates) so XE counts, routes, crafts, deposits, and withdraws directly from them without duplicating items.

- **Location**: `SharedSource/Compat/XeExternalStorageRegistry.cs`
- **Core types**: `XeExternalStorageSlot`, `IXeExternalStorageAdapter`
- **Registration**:
  ```csharp
  XeExternalStorageRegistry.RegisterAdapter(myAdapter);
  ```
- **Contract**:
  - `IsExternalStorageItem(Item item)` identifies virtual-storage items (also protects them from being scooped or corrupted by quick deposit / floor collection).
  - `TryRefreshSlot(...)`, `TryDeposit(...)`, `TryConsume(...)` mutate real underlying storage atomically; never fabricate phantom counts.
  - All 4 built-in compatibility methods are audited by the `EXTERNAL_STORAGE_COVERAGE` gate in `tools/audit-static.py`.

---

## 2. Terminal Header Toolbar (`XeUiChromeHelper.XeUiToolbarRegistry`)

Add icon actions to the XE terminal header without modifying `XeTerminalUiBuilder.cs` or giant tab files.

- **Slot name**: `"terminal.header.actions"`
- **Spec**: `XeUiChromeHelper.XeUiToolbarButtonSpec`
  - `Id`: unique button identifier
  - `IconProvider`: `Func<Sprite?>` (prefer `XeRuleIconHelper.GetUiIconSprite(...)`)
  - `Tooltip`: `LocalizedString`
  - `Order`: sort order (built-in overlays use `50` Floor Collector, `55` Docked Sync)
  - `NormalTint`: `Color`
  - `IsVisibleForTerminal`: `Func<ushort, bool>` (controls per-terminal dynamic visibility)
  - `OnClickWithTerminal`: `Action<ushort>` (receives active terminal entity ID)
- **Reference implementations**:
  - `ClientSource/UI/XeFloorCollectorOverlay.cs`
  - `ClientSource/UI/XeDockTransferOverlay.cs`

---

## 3. Core Services, Command Bus & Lifecycle

| Type | Location | Purpose |
| --- | --- | --- |
| `XeServices` | `SharedSource/Core/XeContracts.cs` | Static references to `Network`, `Storage`, `Automation` |
| `XeCommandBus` | `SharedSource/Core/XeContracts.cs` | Singleplayer-direct / MP-transport command routing & UI events |
| `XeSessionLifecycle` | `SharedSource/Core/XeSessionLifecycle.cs` | `RegisterRoundReset(name, action)` for automatic round-end cache cleanup |
| `XeItemPolicy` | `SharedSource/Storage/XeItemPolicy.cs` | Shared diving-suit, locker, and protected quick-deposit predicates |
| `SubmarineBoundaryGuard` | `SharedSource/Network/SubmarineBoundaryGuard.cs` | `IsPlayerManagedSubmarine(sub, team)` (allows player subs & player-owned outposts; blocks NPC outposts, wrecks, ruins, enemies) |
| `XeUiPalette` | `ClientSource/UI/XeUiPalette.cs` | Shared terminal colors, `GetRoomName`, `GetEntityName`, scroll helpers |

---

## 4. Non-Negotiable Repo Invariants

Before shipping any addon patch or PR against this repo, run:

```powershell
.\tools\release-check.ps1
```

Key enforced static gates (`tools/audit-static.py`):
- **`ZERO_OVERRIDE`**: Never ship `<Override>` XML definitions.
- **`SERVER_IL_CLEAN`**: `Server.dll` must not reference client-only GUI/rendering types.
- **`SERVER_HANDLER_GUARD`**: Every server net handler validates actor + rate limit bucket.
- **`SAFE_SPRITE_SLICE`**: Every `new Sprite(...)` wrapping a shared texture passes `path:` so Barotrauma's `textureRefCounts` never disposes live atlases.
- **`NO_RAW_SUBTYPE_PLAYER`**: Use `SubmarineBoundaryGuard.IsPlayerManagedSubmarine(...)` instead of raw `SubmarineType.Player` comparisons.
- **`NO_PERSISTENT_NONINTERACTABLE`**: Never mutate save-persistent `Item.NonInteractable` at runtime.
- **13-language parity**: Keep `Content/Texts/*.xml` keys and `%1..%9` placeholders 100% synchronized (`%%` for literal percent).

---

## 5. Folder Organization

- `SharedSource/Diagnostics/` isolates `XeConsoleCommands.SelfTest.cs`, `XePowerSimHarness.cs`, and `XeStressFloodService.cs` from production core/power folders (exact namespaces preserved so DedicatedServer E2E commands continue to work unchanged).
