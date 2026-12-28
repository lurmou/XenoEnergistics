# XenoEnergistics Feature Matrix (Lite-RTM)

> **Purpose**: Lightweight, executable contract map between player-visible behavior, authoritative code ownership, automated verification, and remaining manual spot-checks.
> Intentionally **omits line numbers** so refactors do not rot this file. Anchored paths and test names are checked automatically by `tools/audit-static.py` (`FEATURE_MATRIX_ANCHORS`).

| Capability | Authoritative Entrypoints (SSOT) | Automated Guard / Coverage | Manual Spot-Check Only |
|---|---|---|---|
| **Storage Terminal & Virtual Grid** | `ClientSource/UI/XeStorageGridView.cs`, `SharedSource/Core/XeGridLayoutMath.cs`, `ClientSource/UI/XeTerminalUiBuilder.cs` | `GridLayoutMathTests`, `01_terminal_storage.png` | Multi-page bottom-row fit & Shift+Scroll extract |
| **ME Drives, Virtual Cells & Conservation** | `SharedSource/Storage/XeVirtualCellStore.cs`, `SharedSource/Storage/XeVaultSerializer.cs`, `SharedSource/Storage/XeStorageService.VirtualCells.cs` | `PlaytestBatchFixesTests`, `NO_SILENT_CELL_CLEAR`, DedicatedServer E2E | Round-transition cell persistence |
| **Cabinets, Routing & Quick-Rules** | `SharedSource/Storage/XeStorageService.PickupRestock.cs`, `ClientSource/UI/XeCabinetQuickRuleOverlay.cs`, `SharedSource/Network/SubmarineBoundaryGuard.cs` | `XeArchitectureGuardTests`, `09_cabinet_quickrule_1item.png`, DedicatedServer E2E | Side-by-side linked cabinet `[XE]` popup & remote save |
| **Vanilla Fabricator Integration (1..99 Stepper)** | `ClientSource/UI/XeFabricatorBridge.cs`, `ClientSource/UI/XeFabricatorBridge.Ui.cs`, `ClientSource/UI/XeFabricatorBridge.StockAndOverlay.cs`, `SharedSource/Storage/XeStorageService.Sorting.cs`, `SharedSource/Storage/XeStorageService.MachinePull.cs` | `FabricatorAndDeconTests`, `11_vanilla_fabricator_xe.png`, `11b_vanilla_fabricator_autorule.png` | Drag vanilla slider to N, verify `[↓]` pull, input-full toast & `Create (N)` |
| **Vanilla Deconstructor Integration** | `ClientSource/UI/XeDeconstructorBridge.cs`, `SharedSource/Storage/XeStorageService.Sorting.cs`, `ClientSource/UI/XeVanillaMachineUiHelper.cs` | `FabricatorAndDeconTests`, `12_vanilla_deconstructor_xe.png`, `NO_RAW_DECONSTRUCTOR_QUALIFY` | Hover & click `[XE]`/`[⟳]`/`[⇓]` tooltips & auto-return |
| **Auto-Crafting & MaintainStock** | `SharedSource/Automation/XeAutomationService.cs`, `SharedSource/Automation/XeCraftingPlanner.cs`, `ClientSource/UI/XeCraftingTab.cs` | `02_terminal_crafting_craft.png`, `03_terminal_crafting_autorules.png`, DedicatedServer E2E | Recursive craft & auto-rule trigger in campaign |
| **Wireless Power & Energy Matrix** | `SharedSource/Power/XeWirelessPowerGridService.cs`, `SharedSource/Power/XeEnergyPoolService.cs`, `ClientSource/UI/XePowerCoreTab.cs` | `EnergyPoolAndStageCTests`, `05_terminal_powercore.png`, DedicatedServer E2E | Blackout / cold-start & round-transition cell hydration |
| **Wall Displays & HUD Canvas** | `ClientSource/Rendering/XeDisplayWorldRenderer.cs`, `ClientSource/HudOverlay/XeHudCanvasEditor.cs`, `ClientSource/HudOverlay/XeHudOverlayRenderer.cs` | `07_display_editor.png`, `08_world_monitor.png`, `NO_RENDER_HOT_LOCALIZATION` | Alt+H HUD drag, far-from-sub status, access-panel single tab |
| **Multi-Sub, Docking & Home & Harbor DLC** | `SharedSource/Network/SubmarineBoundaryGuard.cs`, `SharedSource/Network/XeNetworkService.cs`, `SharedSource/Compat/` | `MultiplayerNetworkOptimizationTests`, `ALLOW_DIFFERENT_TYPE`, `NO_RAW_SUBTYPE_PLAYER` | Dock/undock + shuttle + outpost transitions |
| **Multiplayer Auth, AI Crew & Mod Compat** | `ServerSource/Net/ServerMessenger.cs`, `SharedSource/Core/XeVanillaIntegrationBridge.cs`, `SharedSource/Api/XeApi.cs` | `XePublicApiContractTests`, `SERVER_HANDLER_GUARD`, `SERVER_IL_CLEAN`, HarmonyX Overlap Audit | DedicatedServer ClientOnly + IO Storage coexistence |

## Vanilla-First Pre-Flight Checklist

Before adding or modifying any integration with a vanilla Barotrauma window or mechanic, inspect `D:/Project/BarotraumaSource/{Client,Server}` first and verify:

1. **Reuse vanilla controls & limits**: Match existing sliders, steppers, buttons, and caps (e.g. `Fabricator.MaxAmountToFabricate = 99`, `DisplaySideBySideWhenLinked`) instead of inventing competing shortcuts or panels.
2. **Sibling Z-order & rebuild lifecycle**: Check `ClearChildren()` / `SetAsLastChild()` / overlapping `1f x 1f` siblings so injected icons and tooltips cannot be wiped or occluded.
3. **Distinct failure feedback**: Separate container-full (`ContainerFull`), missing-stock (`ItemNotFound`/`MissingIngredients`), offline (`NetworkOffline`), and permission/range failures instead of collapsing them into one generic message.
