using System;
using System.Collections.Generic;
using System.Reflection;
using Barotrauma.Plugins;
using HarmonyLib;

namespace XenoEnergistics.Core
{
    public enum XeHarmonyPatchScope
    {
        Shared = 0,
        ClientOnly = 1,
        ServerOnly = 2
    }

    public enum XeHarmonyPatchKind
    {
        Prefix = 0,
        Postfix = 1,
        Finalizer = 2
    }

    public sealed record XeHarmonyPatchSpec(
        string PatchOwnerType,
        string PatchMethodName,
        XeHarmonyPatchKind Kind,
        string TargetTypeName,
        string TargetMethodName,
        int? TargetParamCount,
        XeHarmonyPatchScope Scope,
        bool TargetMethodNameContains = false,
        bool SearchNestedTypes = false);

    /// <summary>
    /// Single source of truth for all Harmony patches applied by XenoEnergistics.
    /// Runtime code routes every patch through <see cref="TryPatch"/>, and
    /// ReflectionContractTests enumerates <see cref="AllSpecs"/> + checks completeness
    /// against compiled Client/Server DLLs so no new patch can ever bypass contract verification.
    /// </summary>
    public static class XeHarmonyPatchRegistry
    {
        public static readonly IReadOnlyList<XeHarmonyPatchSpec> AllSpecs = new XeHarmonyPatchSpec[]
        {
            // --- XeHarmonyPatches (Shared) ---
            new("XeHarmonyPatches", "OnWireConnectedPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.Items.Components.Wire", "Connect", 4, XeHarmonyPatchScope.Shared),
            new("XeHarmonyPatches", "OnWireRemovedByItemPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.Items.Components.Wire", "RemoveConnection", 1, XeHarmonyPatchScope.Shared),
            new("XeHarmonyPatches", "OnWireRemovedByConnPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.Items.Components.Wire", "RemoveConnection", 1, XeHarmonyPatchScope.Shared),
            new("XeHarmonyPatches", "OnItemRemovedPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.Item", "Remove", 0, XeHarmonyPatchScope.Shared),
            new("XeHarmonyPatches", "OnAiGetItemHandlePotentialItemsPrefix", XeHarmonyPatchKind.Prefix, "Barotrauma.AIObjectiveGetItem", "HandlePotentialItems", 1, XeHarmonyPatchScope.Shared),
            new("XeHarmonyPatches", "OnCleanupItemActPrefix", XeHarmonyPatchKind.Prefix, "Barotrauma.AIObjectiveCleanupItem", "Act", 1, XeHarmonyPatchScope.Shared),
            new("XeHarmonyPatches", "OnCleanupItemDropTargetPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.AIObjectiveCleanupItem", "DropTarget", 0, XeHarmonyPatchScope.Shared),
            new("XeHarmonyPatches", "OnCleanupItemResetPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.AIObjectiveCleanupItem", "Reset", 0, XeHarmonyPatchScope.Shared),
            new("XeHarmonyPatches", "OnPoweredUpdatePowerPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.Items.Components.Powered", "UpdatePower", 1, XeHarmonyPatchScope.Shared),
            new("XeHarmonyPatches", "OnValidPowerConnectionPrefix", XeHarmonyPatchKind.Prefix, "Barotrauma.Items.Components.Powered", "ValidPowerConnection", 2, XeHarmonyPatchScope.Shared),
            new("XeHarmonyPatches", "OnPoweredUpdateGridsPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.Items.Components.Powered", "UpdateGrids", 1, XeHarmonyPatchScope.Shared),
            new("XeHarmonyPatches", "OnCampaignSwitchSubsPrefix", XeHarmonyPatchKind.Prefix, "Barotrauma.CampaignMode", "SwitchSubs", 0, XeHarmonyPatchScope.Shared),
            new("XeHarmonyPatches", "OnHoldableGetAttachPositionPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.Items.Components.Holdable", "GetAttachPosition", 2, XeHarmonyPatchScope.Shared),
            new("XeHarmonyPatches", "OnHoldableCanBeAttachedPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.Items.Components.Holdable", "CanBeAttached", 3, XeHarmonyPatchScope.Shared),
            new("XeHarmonyPatches", "OnMineralEnoughCollectedPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.MineralMission", "EnoughHaveBeenCollected", 0, XeHarmonyPatchScope.Shared),
            new("XeHarmonyPatches", "OnMineralAnyUncollectedPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.MineralMission", "AnyAreUncollected", 1, XeHarmonyPatchScope.Shared),
            new("XeHarmonyPatches", "OnMineralEndSpecificPrefix", XeHarmonyPatchKind.Prefix, "Barotrauma.MineralMission", "EndMissionSpecific", 1, XeHarmonyPatchScope.Shared),
            new("XeHarmonyPatches", "OnMineralEndSpecificPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.MineralMission", "EndMissionSpecific", 1, XeHarmonyPatchScope.Shared),

            // --- XeHarmonyPatches (ClientOnly) ---
            new("XeHarmonyPatches", "OnUpdateDraggingPrefix", XeHarmonyPatchKind.Prefix, "Barotrauma.Inventory", "UpdateDragging", 0, XeHarmonyPatchScope.ClientOnly),
            new("XeHarmonyPatches", "OnCharacterHudDrawPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.CharacterHUD", "Draw", 3, XeHarmonyPatchScope.ClientOnly),
            new("XeHarmonyPatches", "OnCharacterHudUpdatePostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.CharacterHUD", "Update", 3, XeHarmonyPatchScope.ClientOnly),
            new("XeHarmonyPatches", "OnCharacterHudAddToGUIUpdateListPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.CharacterHUD", "AddToGUIUpdateList", 1, XeHarmonyPatchScope.ClientOnly),
            new("XeHarmonyPatches", "OnFabricatorSelectPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.Items.Components.Fabricator", "Select", 1, XeHarmonyPatchScope.ClientOnly),
            new("XeHarmonyPatches", "OnFabricatorUpdateHudPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.Items.Components.Fabricator", "UpdateHUDComponentSpecific", 3, XeHarmonyPatchScope.ClientOnly),
            new("XeHarmonyPatches", "OnDeconstructorSelectPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.Items.Components.Deconstructor", "Select", 1, XeHarmonyPatchScope.ClientOnly),
            new("XeHarmonyPatches", "OnDeconstructorUpdateHudPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.Items.Components.Deconstructor", "UpdateHUDComponentSpecific", 3, XeHarmonyPatchScope.ClientOnly),
            new("XeHarmonyPatches", "OnItemContainerSelectPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.Items.Components.ItemContainer", "Select", 1, XeHarmonyPatchScope.ClientOnly),
            new("XeHarmonyPatches", "OnItemContainerUpdateHudPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.Items.Components.ItemContainer", "UpdateHUDComponentSpecific", 3, XeHarmonyPatchScope.ClientOnly),
            new("XeHarmonyPatches", "OnMiniMapCreateGuiPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.Items.Components.MiniMap", "CreateGUI", 0, XeHarmonyPatchScope.ClientOnly),
            new("XeHarmonyPatches", "OnMiniMapSearchItemsPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.Items.Components.MiniMap", "SearchItems", 1, XeHarmonyPatchScope.ClientOnly),
            new("XeHarmonyPatches", "OnGetQuickUseActionPrefix", XeHarmonyPatchKind.Prefix, "Barotrauma.CharacterInventory", "GetQuickUseAction", 4, XeHarmonyPatchScope.ClientOnly),
            new("XeHarmonyPatches", "OnGetQuickUseActionPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.CharacterInventory", "GetQuickUseAction", 4, XeHarmonyPatchScope.ClientOnly),
            new("XeHarmonyPatches", "OnItemTryInteractPrefix", XeHarmonyPatchKind.Prefix, "Barotrauma.Item", "TryInteract", 4, XeHarmonyPatchScope.ClientOnly),
            new("XeHarmonyPatches", "OnCameraMovePrefix", XeHarmonyPatchKind.Prefix, "Barotrauma.Camera", "MoveCamera", 5, XeHarmonyPatchScope.ClientOnly),
            new("XeHarmonyPatches", "OnGuiUpdatePostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.GUI", "Update", 1, XeHarmonyPatchScope.ClientOnly),

            // --- XeVanillaIntegrationBridge (Shared) ---
            new("XeVanillaIntegrationBridge", "OnSubmarineCheckFuelPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.Submarine", "CheckFuel", 0, XeHarmonyPatchScope.Shared),
            new("XeVanillaIntegrationBridge", "OnUpgradeHasResourcesPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.UpgradeResourceCost", "HasResources", 4, XeHarmonyPatchScope.Shared),
            new("XeVanillaIntegrationBridge", "OnUpgradeTryTakeResourcesPrefix", XeHarmonyPatchKind.Prefix, "Barotrauma.UpgradeResourceCost", "TryTakeResources", 4, XeHarmonyPatchScope.Shared),
            new("XeVanillaIntegrationBridge", "OnReportOxygenTankCountPrefix", XeHarmonyPatchKind.Prefix, "Barotrauma.AIObjectiveFindDivingGear", "ReportOxygenTankCount", null, XeHarmonyPatchScope.Shared, TargetMethodNameContains: true),
            new("XeVanillaIntegrationBridge", "OnReportWeldingFuelPrefix", XeHarmonyPatchKind.Prefix, "Barotrauma.AIObjectiveFixLeak", "ReportWeldingFuelTankCount", null, XeHarmonyPatchScope.Shared, TargetMethodNameContains: true, SearchNestedTypes: true),
            new("XeVanillaIntegrationBridge", "OnReportFuelRodPrefix", XeHarmonyPatchKind.Prefix, "Barotrauma.Items.Components.ReactorBase", "ReportFuelRodCount", null, XeHarmonyPatchScope.Shared, TargetMethodNameContains: true, SearchNestedTypes: true),
            new("XeVanillaIntegrationBridge", "OnCheckRemainingAmmoPrefix", XeHarmonyPatchKind.Prefix, "Barotrauma.Items.Components.Turret", "CheckRemainingAmmo", null, XeHarmonyPatchScope.Shared, TargetMethodNameContains: true, SearchNestedTypes: true),
            new("XeVanillaIntegrationBridge", "OnServerSellItemsPrefix", XeHarmonyPatchKind.Prefix, "Barotrauma.CargoManager", "SellItems", 3, XeHarmonyPatchScope.ServerOnly),
            new("XeVanillaIntegrationBridge", "OnCargoPurchaseItemsPrefix", XeHarmonyPatchKind.Prefix, "Barotrauma.CargoManager", "PurchaseItems", 4, XeHarmonyPatchScope.Shared),
            new("XeVanillaIntegrationBridge", "OnCargoPurchaseItemsFinalizer", XeHarmonyPatchKind.Finalizer, "Barotrauma.CargoManager", "PurchaseItems", 4, XeHarmonyPatchScope.Shared),
            new("XeVanillaIntegrationBridge", "OnDeliverItemsToCharacterPrefix", XeHarmonyPatchKind.Prefix, "Barotrauma.CargoManager", "DeliverItemsToCharacter", 3, XeHarmonyPatchScope.Shared),

            // --- XeVanillaIntegrationBridge (ClientOnly) ---
            new("XeVanillaIntegrationBridge", "OnStoreUpdateOwnedItemsPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.Store", "UpdateOwnedItems", 0, XeHarmonyPatchScope.ClientOnly),
            new("XeVanillaIntegrationBridge", "OnStoreRefreshItemsToSellFromSubPrefix", XeHarmonyPatchKind.Prefix, "Barotrauma.Store", "RefreshItemsToSellFromSub", 0, XeHarmonyPatchScope.ClientOnly),
            new("XeVanillaIntegrationBridge", "OnStoreRefreshItemsToSellFromSubPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.Store", "RefreshItemsToSellFromSub", 0, XeHarmonyPatchScope.ClientOnly),
            new("XeVanillaIntegrationBridge", "OnStoreBuyItemsPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.Store", "BuyItems", 0, XeHarmonyPatchScope.ClientOnly),
            new("XeVanillaIntegrationBridge", "OnClientSellItemsPrefix", XeHarmonyPatchKind.Prefix, "Barotrauma.CargoManager", "SellItems", 3, XeHarmonyPatchScope.ClientOnly),
            new("XeVanillaIntegrationBridge", "OnUpgradeCreateMaterialCostsElementPostfix", XeHarmonyPatchKind.Postfix, "Barotrauma.UpgradeStore", "CreateMaterialCostsElement", 4, XeHarmonyPatchScope.ClientOnly),
        };
    }

    /// <summary>
    /// Centralized safe Harmony patch applier so individual hook incompatibilities
    /// log a diagnostic instead of aborting plugin initialization.
    /// </summary>
    public static class XeHarmonyPatchRunner
    {
        public static bool TryPatch(
            Harmony harmony,
            MethodBase? original,
            HarmonyMethod? prefix = null,
            HarmonyMethod? postfix = null,
            HarmonyMethod? finalizer = null)
        {
            if (harmony == null || original == null) { return false; }
            try
            {
                harmony.Patch(original, prefix: prefix, postfix: postfix, finalizer: finalizer);
                return true;
            }
            catch (Exception ex)
            {
                XeLog.Error($"Harmony patch failed for {original.DeclaringType?.FullName}.{original.Name}", ex);
                return false;
            }
        }
    }
}
