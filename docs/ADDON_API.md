# XenoEnergistics Addon & Extension API

> Applies to `XenoEnergistics` `v0.4.x` (Barotrauma `1.15.40.0`, native `.NET 8` plugin, zero LuaCs dependency).
> Addons compile against `XenoEnergistics.Client.dll` / `XenoEnergistics.Server.dll` as `<Private>false</Private>`.

---

## Stability Policy (Read First)

### Frozen Public API (Safe to Depend On — Additive Changes Only)
Locked by automated contract tests (`Tests/Core/XePublicApiContractTests.cs`):
- **`XenoEnergistics.Api.XeApi`** (`ApiVersion = 1`) & **`XeItemStockSummary`**
  - Shared (Client & Server): `IsReady`, `TryGetGridIdForTerminal`, `GetItemCount`, `GetAllItemCounts`, `TryRequestCraft`
  - Shared additive helpers (v1-compatible): `TryGetPlayerAccessibleItemCount`, `GetPlayerAccessibleItemCounts`, `TryExtractAccessibleItemToInventory`, `TryRequestExtractAccessibleItem`, `RequestClientAccessibleStockRefresh`, `OnClientAccessibleStockSynced` *(all keep `ApiVersion = 1` strictly additive; use these instead of reflecting internal `_mountedCells`, `_mountedContainers`, or `TryPullItemsForMachine`!)*
  - Client-only (`XenoEnergistics.Client.dll`): `ActiveTerminalId`, `TryGetActiveTerminalItemCount`, `SearchInActiveTerminal`, `OpenCraftingForItem`
- **`XenoEnergistics.Compat.XeExternalStorageRegistry`** (`Register`, `Unregister`, `GetAdapters`) & **`IXeExternalStorageAdapter`**
- **`XenoEnergistics.UI.XeUiKit.XeUiToolbarRegistry`** (`Register`, `Unregister`, `Get`) & **`XeUiToolbarButtonSpec`** (slot `"terminal.header.actions"`)
- **`XenoEnergistics.Core.XeSessionLifecycle.RegisterRoundReset(name, callback)`**

### Internal / Non-Frozen (Do Not Depend On Directly)
May change signature or move between releases without notice:
- `XeServices.*` (now `internal set` to prevent accidental mutation), `IStorageService`, `IAutomationService`, `INetworkService`
- `TerminalViewModel`, `XeTerminalUiBuilder`, `XeCraftingTab`, `XeUiKit` layout helpers, internal Harmony patches

---

## Load Order, Collectible Assemblies & MP Boundaries

1. **Do not cache availability in `Init()`**: Barotrauma runs `Init()` and `OnContentLoaded()` per content package in load order. Another mod may initialize before or after XE. Check `XeApi.IsReady` dynamically at call time.
2. **Collectible `PluginLoadContext`**: Always unregister toolbar buttons, external storage adapters, and event handlers in your `Dispose()` / round-reset hook so reloads do not leak old assembly references.
3. **Singleplayer / Listen Host / DedicatedServer / Pure Client**:
   - Server-authority stock queries (`TryGetGridIdForTerminal`, `GetItemCount`, `GetAllItemCounts`) return `false` / `0` / empty on pure MP clients.
   - Pure MP client UIs (such as JEI hover tooltips and jump-to-recipe buttons) can use either the active-terminal helpers (`ActiveTerminalId`, `TryGetActiveTerminalItemCount`, `SearchInActiveTerminal`, `OpenCraftingForItem`) or the synced accessible-stock cache (`TryGetPlayerAccessibleItemCount`, `GetPlayerAccessibleItemCounts`, `RequestClientAccessibleStockRefresh`, `OnClientAccessibleStockSynced` — reusing `StoreVirtualStockRequest/Sync` with a 1.0 s client cooldown).
   - `TryRequestExtractAccessibleItem(itemId, count, targetContainerId, actor, respectAiLock)` works uniformly in SP, listen host, dedicated server, and pure MP clients (routes over `XeNetHeader.ApiExtractItemRequest = 68` with server-side actor/team/range/interactability validation, `MaxExtractBatch` clamping, 0.15 s rate limiting, and proactive `StoreVirtualStockSync` refresh on success).
   - `TryRequestCraft` routes through XE's authoritative command bus with full permission checks and rate limiting in both SP and MP.

---

## 1. JEI / Recipe Viewer Integration (`XenoEnergistics.Api.XeApi`)

Zero reflection, zero invasive Harmony patches, works in SP and pure MP clients:

```csharp
using Barotrauma;
using XenoEnergistics.Api;

// 1) Hover tooltip: zero-allocation stock lookup from the active local terminal
if (XeApi.TryGetActiveTerminalItemCount(new Identifier("steel"), out int total, out int usable))
{
    string badge = $"XE: {usable}/{total}";
}

// 2) Button click: jump straight to the XE Crafting tab with the best recipe selected
if (XeApi.ActiveTerminalId != 0)
{
    XeApi.OpenCraftingForItem(new Identifier("wrench"));
}

// 3) Or jump to Storage tab and filter by search query
XeApi.SearchInActiveTerminal("fuelrod");
```

---

## 2. External Virtual Storage Adapter (`XeExternalStorageRegistry`)

Integrate custom stacked/virtual storage mods (e.g., ConditionStorage, IO boxes) so XE counts, routes, crafts, deposits, and withdraws directly from them without duplicating items:

```csharp
using XenoEnergistics.Compat;

// On plugin load (after XE assembly is loaded):
XeExternalStorageRegistry.Register(myAdapter);

// On plugin Dispose():
XeExternalStorageRegistry.Unregister(myAdapter.ModKey);
```

**Contract (`IXeExternalStorageAdapter`)**:
- `ModKey`: unique identifier string (e.g., `"my_mod"`).
- `IsExternalStorageItem(Item item)`: identifies virtual-storage items (also protects them from being scooped or corrupted by quick deposit / floor collection).
- `CollectSlots(Item hostItem, List<XeExternalStorageSlot> outSlots)`: reports live virtual/overflow slots on the host container.
- `TryRefreshSlot(...)`, `CanAcceptDeposit(...)`, `TryDeposit(...)`, `TryConsume(...)`: mutate real underlying storage atomically; never fabricate phantom counts.
- Optional defaults: `IsAdaptedHostComponent(Type)` and `HasLockedOrUncertainStorage(Item)` (return `true` during conversion/save locks so automated movers leave the container untouched).

---

## 3. Terminal Header Toolbar (`XeUiKit.XeUiToolbarRegistry`)

Add icon actions to the XE terminal header without modifying terminal code:

- **Slot name**: `"terminal.header.actions"`
- **Spec**: `XeUiKit.XeUiToolbarButtonSpec`
  - `Id`: unique button identifier
  - `IconProvider`: `Func<Sprite?>` (always pass `path:` when creating custom `Sprite` slices over shared textures)
  - `Tooltip`: `LocalizedString`
  - `Order`: sort order (built-in overlays use `50` Floor Collector, `55` Docked Sync)
  - `NormalTint`: `Color?`
  - `IsVisibleForTerminal`: `Func<ushort, bool>?`
  - `OnClickWithTerminal`: `Action<ushort>?`

```csharp
XeUiKit.XeUiToolbarRegistry.Register("terminal.header.actions", new XeUiKit.XeUiToolbarButtonSpec
{
    Id = "mymod.jei.open",
    IconProvider = () => mySprite,
    Tooltip = TextManager.Get("mymod.jei.tip"),
    Order = 80,
    OnClickWithTerminal = terminalId => OpenMyOverlay(terminalId)
});
```

---

## 4. Non-Negotiable Repo Invariants (for PRs & Static Gates)

Before shipping any patch or PR against this repo, run `.\build.ps1` and `python tools/audit-static.py`:
- **`ZERO_OVERRIDE`**: Never ship `<Override>` XML definitions.
- **`SERVER_IL_CLEAN`**: `XenoEnergistics.Server.dll` must not reference client-only GUI/rendering types.
- **`SERVER_HANDLER_GUARD`**: Every server net handler validates actor + rate-limit bucket.
- **`SAFE_SPRITE_SLICE`**: Every `new Sprite(...)` wrapping a shared texture passes `path:` so Barotrauma's `textureRefCounts` never disposes live atlases.
- **`NO_RAW_SUBTYPE_PLAYER`**: Use `SubmarineBoundaryGuard.IsPlayerManagedSubmarine(...)` instead of raw `SubmarineType.Player` comparisons.
- **`NO_PERSISTENT_NONINTERACTABLE`**: Never mutate save-persistent `Item.NonInteractable` at runtime.
- **13-language parity**: Keep all 13 `Content/Texts/*.xml` files in 100% key and `%1..%9` placeholder parity (`%%` for literal percent).
