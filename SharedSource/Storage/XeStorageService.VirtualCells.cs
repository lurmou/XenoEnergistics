using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Automation;
using XenoEnergistics.Compat;
using XenoEnergistics.Core;
using XenoEnergistics.Protocol;
using Microsoft.Xna.Framework;

namespace XenoEnergistics.Storage
{
    public sealed partial class XeStorageService
    {
        public bool TryInsertLooseItemFromFloor(ushort gridId, Item item, Character? actor, out XeResultCode failCode)
        {
            EnterMountsScope();
            try
            {
                return TryInsertItemIntoGrid(gridId, item, actor, excludeContainerId: 0, out failCode);
            }
            finally
            {
                ExitMountsScope();
            }
        }

        private bool TryInsertItemIntoGrid(
            ushort gridId,
            Item item,
            Character? actor,
            ushort excludeContainerId,
            out XeResultCode failCode,
            bool excludeRefillStations = false,
            bool excludeAllowCleanupCrates = false)
        {
            failCode = XeResultCode.NoMatchingBus;
            if (_inTransferOp || item == null || item.Removed || item.IsInRemoveQueue || _pendingVirtualRemoveIds.Contains(item.ID))
            {
                failCode = XeResultCode.InvalidTarget;
                return false;
            }

            _inTransferOp = true;
            try
            {
                return TryInsertItemIntoGridCore(gridId, item, actor, excludeContainerId, out failCode, excludeRefillStations, excludeAllowCleanupCrates);
            }
            finally
            {
                _inTransferOp = false;
            }
        }

        private bool TryInsertItemIntoGridCore(
            ushort gridId,
            Item item,
            Character? actor,
            ushort excludeContainerId,
            out XeResultCode failCode,
            bool excludeRefillStations = false,
            bool excludeAllowCleanupCrates = false)
        {
            failCode = XeResultCode.NoMatchingBus;

            var cabinetIds = _gridLinkedCabinets(gridId);
            var driveIds = _gridDrives(gridId);
            bool hasVirtual = _debugVirtualContainersByGrid.TryGetValue(gridId, out var virtualContainers) && virtualContainers.Count > 0;
            if ((cabinetIds == null || cabinetIds.Count == 0) &&
                (driveIds == null || driveIds.Count == 0) &&
                !hasVirtual)
            {
                return false;
            }

            var candidates = new List<InsertBusSlotCandidate<InsertDestination>>();
            bool sawMatchingBus = false;
            bool sawAccessDenied = false;
            bool sawCellRejectedItem = false;

            if (cabinetIds != null)
            {
                for (int c = 0; c < cabinetIds.Count; c++)
                {
                    ushort containerId = cabinetIds[c];
                    if (containerId == excludeContainerId) { continue; }
                    if (!ResolveCabinetHostAndConfig(containerId, out _, out var cfg) ||
                        cfg.Role != XeBusRole.Storage ||
                        cfg.AccessMode == XeAccessMode.ReadOnly)
                    {
                        continue;
                    }

                    if (!CabinetMatchesItem(cfg, item)) { continue; }
                    sawMatchingBus = true;

                    if (!_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { continue; }
                    if (excludeRefillStations && IsAnyRefillStation(mc.Item)) { continue; }
                    if (excludeAllowCleanupCrates && mc.Item.HasTag(Tags.AllowCleanup)) { continue; }
                    if (mc.Container.Inventory == null) { continue; }

                    if (!XePermissionGuard.CanAccessContainer(mc.Container, actor))
                    {
                        sawAccessDenied = true;
                        continue;
                    }

                    var insertExtSlots = new List<XeExternalStorageSlot>();
                    XeExternalStorageRegistry.CollectSlots(mc.Item, insertExtSlots);
                    bool addedSelfIo = false;
                    for (int s = 0; s < insertExtSlots.Count; s++)
                    {
                        var selfIo = insertExtSlots[s];
                        if (XeExternalStorageRegistry.CanAcceptDeposit(selfIo, item))
                        {
                            candidates.Add(new InsertBusSlotCandidate<InsertDestination>(
                                new InsertDestination(in selfIo, containerId),
                                cfg.Priority,
                                containerId,
                                containerId,
                                preferenceTier: 9));
                            addedSelfIo = true;
                        }
                    }
                    if (!addedSelfIo && mc.HasConditionStorage)
                    {
                        var inv = mc.Container.Inventory;
                        for (int slot = 0; slot < inv.Capacity; slot++)
                        {
                            using var slotSnap = XeInventorySnapshot.SnapshotSlot(inv, slot);
                            for (int ni = 0; ni < slotSnap.Count; ni++)
                            {
                                var nested = slotSnap[ni];
                                if (nested.Removed) { continue; }
                                XeExternalStorageRegistry.CollectSlots(nested, insertExtSlots);
                                for (int s = 0; s < insertExtSlots.Count; s++)
                                {
                                    var nestedIo = insertExtSlots[s];
                                    if (XeExternalStorageRegistry.CanAcceptDeposit(nestedIo, item))
                                    {
                                        candidates.Add(new InsertBusSlotCandidate<InsertDestination>(
                                            new InsertDestination(in nestedIo, containerId),
                                            cfg.Priority,
                                            containerId,
                                            containerId,
                                            preferenceTier: 9));
                                    }
                                }
                            }
                        }
                    }

                    if (!mc.Container.CanBeContained(item)) { continue; }

                    int preferenceTier = ComputeContainerPreferenceTier(cfg, mc.Container, item);
                    candidates.Add(new InsertBusSlotCandidate<InsertDestination>(
                        new InsertDestination(mc),
                        cfg.Priority,
                        containerId,
                        containerId,
                        preferenceTier));
                }
            }

            if (hasVirtual && virtualContainers != null)
            {
                sawMatchingBus = true;
                for (int c = 0; c < virtualContainers.Count; c++)
                {
                    ushort containerId = virtualContainers[c];
                    if (containerId == excludeContainerId) { continue; }
                    if (!_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { continue; }
                    if (excludeRefillStations && IsAnyRefillStation(mc.Item)) { continue; }
                    if (excludeAllowCleanupCrates && mc.Item.HasTag(Tags.AllowCleanup)) { continue; }
                    if (mc.Container.Inventory == null) { continue; }

                    var insertExtSlotsV = new List<XeExternalStorageSlot>();
                    XeExternalStorageRegistry.CollectSlots(mc.Item, insertExtSlotsV);
                    bool addedSelfIoV = false;
                    for (int s = 0; s < insertExtSlotsV.Count; s++)
                    {
                        var selfIo = insertExtSlotsV[s];
                        if (XeExternalStorageRegistry.CanAcceptDeposit(selfIo, item))
                        {
                            candidates.Add(new InsertBusSlotCandidate<InsertDestination>(
                                new InsertDestination(in selfIo, containerId),
                                priority: 0,
                                busId: 0,
                                containerId,
                                preferenceTier: 9));
                            addedSelfIoV = true;
                        }
                    }
                    if (!addedSelfIoV && mc.HasConditionStorage)
                    {
                        var inv = mc.Container.Inventory;
                        for (int slot = 0; slot < inv.Capacity; slot++)
                        {
                            using var slotSnap = XeInventorySnapshot.SnapshotSlot(inv, slot);
                            for (int ni = 0; ni < slotSnap.Count; ni++)
                            {
                                var nested = slotSnap[ni];
                                if (nested.Removed) { continue; }
                                XeExternalStorageRegistry.CollectSlots(nested, insertExtSlotsV);
                                for (int s = 0; s < insertExtSlotsV.Count; s++)
                                {
                                    var nestedIo = insertExtSlotsV[s];
                                    if (XeExternalStorageRegistry.CanAcceptDeposit(nestedIo, item))
                                    {
                                        candidates.Add(new InsertBusSlotCandidate<InsertDestination>(
                                            new InsertDestination(in nestedIo, containerId),
                                            priority: 0,
                                            busId: 0,
                                            containerId,
                                            preferenceTier: 9));
                                    }
                                }
                            }
                        }
                    }

                    if (!mc.Container.CanBeContained(item)) { continue; }

                    int preferenceTier = ComputeContainerPreferenceTier(config: null, mc.Container, item);
                    candidates.Add(new InsertBusSlotCandidate<InsertDestination>(
                        new InsertDestination(mc),
                        priority: 0,
                        busId: 0,
                        containerId,
                        preferenceTier));
                }
            }

            bool requiresVault = false;
            int vaultSubCount = 0;
            if (driveIds != null && driveIds.Count > 0)
            {
                bool canStoreInCell = CanStoreInAnyVirtualCell(item, out requiresVault, out vaultSubCount);
                var key = requiresVault
                    ? XeItemVariantHelper.BuildItemKey(item, out _)
                    : new XeItemKey(item.Prefab.Identifier, item.Quality);
                if (!canStoreInCell)
                {
                    for (int d = 0; d < driveIds.Count; d++)
                    {
                        var drive = FindDriveComponent(driveIds[d]);
                        if (drive != null && drive.AccessMode != XeAccessMode.ReadOnly && drive.MatchesItem(item))
                        {
                            sawCellRejectedItem = true;
                            break;
                        }
                    }
                }
                else
                {
                    var writableDrives = new List<(ushort DriveId, XeDriveComponent Drive, List<ushort> CellIds)>(driveIds.Count);
                    for (int d = 0; d < driveIds.Count; d++)
                    {
                        ushort driveId = driveIds[d];
                        var drive = FindDriveComponent(driveId);
                        if (drive == null || drive.AccessMode == XeAccessMode.ReadOnly) { continue; }
                        if (!_driveToCells.TryGetValue(driveId, out var cellIds)) { continue; }
                        writableDrives.Add((driveId, drive, cellIds));
                    }

                    if (CollectVirtualCellInsertCandidates(writableDrives, item, key, requiresVault, vaultSubCount, candidates))
                    {
                        sawMatchingBus = true;
                    }
                }
            }

            if (candidates.Count == 0)
            {
                if (sawAccessDenied) { failCode = XeResultCode.AccessDenied; }
                else if (sawMatchingBus) { failCode = XeResultCode.ContainerFull; }
                else if (sawCellRejectedItem) { failCode = XeResultCode.CellCannotStoreItem; }
                else { failCode = XeResultCode.NoMatchingBus; }
                return false;
            }

            var ordered = SmartItemPicker.OrderInsertCandidates(candidates);
            for (int i = 0; i < ordered.Count; i++)
            {
                var dest = ordered[i].Container;
                if (dest.Physical is { } mc)
                {
                    var destInv = mc.Container.Inventory;
                    if (destInv == null) { continue; }

                    var sourceInv = item.ParentInventory;
                    if (ReferenceEquals(sourceInv, destInv)) { continue; }

                    if (destInv.TryPutItem(item, actor, allowedSlots: null, createNetworkEvent: true))
                    {
                        if (IsKeyAiLocked(gridId, XeItemVariantHelper.BuildItemKey(item, out _)))
                        {
                            item.OrderedToBeIgnored = true;
                        }
                        SyncSourceInventoryInMp(sourceInv, destInv);
                        failCode = XeResultCode.Ok;
                        return true;
                    }
                }
                else if (dest.VirtualCell is { } cellMc)
                {
                    var key = requiresVault
                        ? XeItemVariantHelper.BuildItemKey(item, out _)
                        : new XeItemKey(item.Prefab.Identifier, item.Quality);
                    if (TryInsertItemIntoVirtualCell(cellMc, item, key, requiresVault))
                    {
                        failCode = XeResultCode.Ok;
                        return true;
                    }
                }
                else if (dest.HasExternalSlot)
                {
                    var sourceInv = item.ParentInventory;
                    if (XeExternalStorageRegistry.TryRefreshSlot(dest.ExternalSlot, out var liveIo) &&
                        XeExternalStorageRegistry.TryDeposit(liveIo, item))
                    {
                        if (dest.ParentContainerId != 0)
                        {
                            _dirtyQueue.Enqueue(dest.ParentContainerId);
                        }
                        SyncSourceInventoryInMp(sourceInv, liveIo.HostItem?.OwnInventory);
                        failCode = XeResultCode.Ok;
                        return true;
                    }
                }
            }

            failCode = sawAccessDenied
                ? XeResultCode.AccessDenied
                : (sawCellRejectedItem && !sawMatchingBus ? XeResultCode.CellCannotStoreItem : XeResultCode.ContainerFull);
            return false;
        }

        private static bool CanStoreInAnyVirtualCell(Item? item, out bool requiresVault, out int vaultSubCount)
        {
            requiresVault = XeVaultSerializer.RequiresVaultStorage(item);
            if (requiresVault)
            {
                return XeVaultSerializer.CanStoreInVault(item, out vaultSubCount);
            }

            vaultSubCount = 0;
            return CanStoreInVirtualCell(item);
        }

        private bool CollectVirtualCellInsertCandidates(
            List<(ushort DriveId, XeDriveComponent Drive, List<ushort> CellIds)> writableDrives,
            Item item,
            XeItemKey key,
            bool requiresVault,
            int vaultSubCount,
            List<InsertBusSlotCandidate<InsertDestination>> outCandidates)
        {
            bool sawMatchedDrive = false;
            for (int d = 0; d < writableDrives.Count; d++)
            {
                var (driveId, drive, cellIds) = writableDrives[d];
                if (!drive.MatchesItem(item)) { continue; }
                sawMatchedDrive = true;

                for (int c = 0; c < cellIds.Count; c++)
                {
                    ushort cellId = cellIds[c];
                    if (_pendingUnmountCellIds.Contains(cellId) || !_mountedCells.TryGetValue(cellId, out var mc) || mc.Item.Removed) { continue; }

                    int preferenceTier;
                    if (requiresVault)
                    {
                        if (!mc.Cell.Store.CanInsertVault(key, vaultSubCount)) { continue; }
                        preferenceTier = mc.Cell.IsArmoryCell
                            ? (drive.HasExplicitAllowTags ? 9 : 7)
                            : (drive.HasExplicitAllowTags ? 8 : (mc.Cell.Store.HasKey(key) ? 6 : 5));
                    }
                    else
                    {
                        if (mc.Cell.IsArmoryCell) { continue; }
                        if (!mc.Cell.Store.CanInsert(key, 1)) { continue; }
                        preferenceTier = drive.HasExplicitAllowTags
                            ? 8
                            : (mc.Cell.Store.HasKey(key) ? 6 : 5);
                    }

                    outCandidates.Add(new InsertBusSlotCandidate<InsertDestination>(
                        new InsertDestination(mc),
                        drive.Priority,
                        driveId,
                        cellId,
                        preferenceTier));
                }
            }
            return sawMatchedDrive;
        }

        private bool TryInsertItemIntoVirtualCell(MountedCell cellMc, Item item, XeItemKey key, bool requiresVault)
        {
            if (requiresVault)
            {
                var record = XeVaultSerializer.Capture(item);
                if (!cellMc.Cell.Store.TryInsertVault(record))
                {
                    return false;
                }
            }
            else
            {
                if (!cellMc.Cell.Store.TryInsert(key, GetSafeConditionPercentage(item), 1))
                {
                    return false;
                }
            }

            if (XeMissionBridge.HasActiveMineralMissions)
            {
                var missionSubItems = new List<Item>();
                XeVaultSerializer.CollectSubItemsPostOrder(item, missionSubItems);
                XeMissionBridge.NotifyItemTreeDepositedToVirtualCell(cellMc.Item.Submarine, item, missionSubItems);
            }

            MarkCellDirtyForSync(cellMc);
            RemoveItemTree(item);
            return true;
        }

        private void RemoveItemTree(Item rootItem)
        {
            var subItems = new List<Item>();
            XeVaultSerializer.CollectSubItemsPostOrder(rootItem, subItems);

            for (int i = 0; i < subItems.Count; i++)
            {
                RemoveSingleItemCleanly(subItems[i]);
            }
            RemoveSingleItemCleanly(rootItem);
        }

        private void RemoveSingleItemCleanly(Item target)
        {
            if (target == null || target.Removed) { return; }

            ushort itemId = target.ID;
            _pendingVirtualRemoveIds.Add(itemId);
            // Never set target.NonInteractable = true: it is save-persistent (IsPropertySaveable.Yes)
            // and poisons the save file if a snapshot/save occurs before deferred removal completes.
            if (target.body != null)
            {
                target.body.Enabled = false;
            }

            var sourceInv = target.ParentInventory;
            sourceInv?.RemoveItem(target);
            SyncSourceInventoryInMp(sourceInv, null);

            // In singleplayer (or during EndRound after ProcessAll), remove synchronously so the item
            // can never linger detached on the submarine across any frame or SaveGame.
            if (Authority.IsMultiplayer && Entity.Spawner != null && !XeSessionLifecycle.IsUnloadingOrRoundEnding)
            {
                Entity.Spawner.AddItemToRemoveQueue(target, _ => _pendingVirtualRemoveIds.Remove(itemId));
            }
            else
            {
                target.Remove();
                _pendingVirtualRemoveIds.Remove(itemId);
            }
        }

        public static bool CanStorePrefabInVirtualCell(ItemPrefab? prefab)
        {
            if (prefab == null || prefab.Identifier.IsEmpty) { return false; }
            lock (PrefabVirtualCellCache)
            {
                if (PrefabVirtualCellCache.TryGetValue(prefab.Identifier, out bool cached))
                {
                    return cached;
                }
            }

            bool allowed = true;
            var tags = prefab.Tags;
            if (tags.Contains(CellTag) ||
                tags.Contains(ArtifactTag) ||
                tags.Contains(GeneticTag) ||
                tags.Contains(DontTakeTag) ||
                tags.Contains(IdCardTag) ||
                XeVaultSerializer.IsExternalVirtualStorageSignature(false, System.Linq.Enumerable.Select(tags, static t => t.Value)))
            {
                allowed = false;
            }
            else if (prefab.ConfigElement != null)
            {
                foreach (var elem in prefab.ConfigElement.Elements())
                {
                    if (BlockedVirtualCellComponentNames.Contains(elem.Name.LocalName))
                    {
                        allowed = false;
                        break;
                    }
                }
            }

            lock (PrefabVirtualCellCache)
            {
                PrefabVirtualCellCache[prefab.Identifier] = allowed;
            }
            return allowed;
        }

        public static bool CanOwnInventoryUseStandardVirtualCell(bool isOwnInventoryEmpty, bool isHiddenSyntheticContainer)
            => isOwnInventoryEmpty || isHiddenSyntheticContainer;

        public static bool CanStoreInVirtualCell(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            if (item.GetComponent<Pickable>() == null || item.GetComponent<Holdable>() is { Attached: true }) { return false; }
            if (XeMissionBridge.IsProtectedMissionItem(item)) { return false; }
            if (item.GetComponent<XeStorageCellComponent>() != null ||
                item.GetComponent<XeEnergyCellComponent>() != null ||
                item.HasTag(CellTag)) { return false; }
            if (item.HasTag(ArtifactTag) || item.HasTag(GeneticTag) || item.HasTag(DontTakeTag)) { return false; }
            if (item.OwnInventory is { } own &&
                !CanOwnInventoryUseStandardVirtualCell(own.IsEmpty(), XeItemVariantHelper.IsHiddenSyntheticContainer(item)))
            {
                return false;
            }
            if (item.GetComponent<IdCard>() != null || item.HasTag(IdCardTag)) { return false; }
            if (item.GetComponent<PowerContainer>() != null) { return false; }
            if (item.GetComponent<XeDriveComponent>() != null ||
                item.GetComponent<XeControllerComponent>() != null ||
                item.GetComponent<XeAutoAssemblerComponent>() != null ||
                item.GetComponent<XeTerminalComponent>() != null ||
                item.GetComponent<XeDisplayPanelComponent>() != null)
            {
                return false;
            }
            if (item.GetComponentByName(TerminalCompName) != null ||
                item.GetComponentByName(ItemLabelCompName) != null ||
                item.GetComponentByName(CustomInterfaceCompName) != null ||
                item.GetComponentByName(GeneticMaterialCompName) != null)
            {
                return false;
            }
            if (XeVaultSerializer.HasNonEmptyMemoryValue(item))
            {
                return false;
            }
            if (XeVaultSerializer.IsExternalVirtualStorageItem(item))
            {
                return false;
            }
            return true;
        }

        public static bool IsSafeForMachineConsumption(Item? item)
        {
            if (!XeItemPolicy.CanMoveAutomatedItem(item, allowExternalStorage: true)) { return false; }
            if (item!.GetComponent<XePackedFixtureComponent>() != null)
            {
                return false;
            }
            if (item.GetComponent<XeStorageCellComponent>() is { } cell && !cell.IsCellEmpty)
            {
                return false;
            }
            if (item.OwnInventory is { } own && !own.IsEmpty() && !XeItemVariantHelper.IsHiddenSyntheticContainer(item))
            {
                return false;
            }
            return true;
        }

        private List<ushort>? _gridDrives(ushort gridId)
        {
            if (gridId == 0 || !_gridToDrives.TryGetValue(gridId, out var list) || list.Count == 0)
            {
                return null;
            }
            return list;
        }

        private static bool IsOxygenRefillStation(Item? item)
        {
            return item != null && !item.Removed && item.HasTag(OxygenTankRefillerTag) && !XeItemPolicy.IsDivingSuitLocker(item);
        }

        private static bool IsBatteryRechargeStation(Item? item)
        {
            return item != null && !item.Removed && (item.HasTag(BatteryRechargerTag) || item.HasTag(ChargingDockTag));
        }

        private static bool IsGloopRechargeStation(Item? item)
        {
            return item != null && !item.Removed && item.HasTag(GloopRechargerTag);
        }

        private static bool IsAnyRefillStation(Item? item)
        {
            return IsOxygenRefillStation(item) || IsBatteryRechargeStation(item) || IsGloopRechargeStation(item);
        }

        private static bool IsStationPowered(Item? item)
        {
            if (item == null || item.Removed || item.Condition <= 0f) { return false; }
            if (item.GetComponent<PowerContainer>() is { } pc)
            {
                return pc.Charge > 0.01f;
            }
            if (item.GetComponent<Vent>() is { } vent)
            {
                return vent.TotalOxygenFlow > 0f && !item.InWater;
            }
            foreach (var p in item.GetComponents<Powered>())
            {
                if (p == null || p is LightComponent) { continue; }
                if (string.Equals(p.GetType().Name, "OxygenGenerator", StringComparison.Ordinal))
                {
                    return p.HasPower || p.PowerConsumption <= 0f;
                }
                if (p.PowerConsumption > 0f && !p.HasPower)
                {
                    return false;
                }
            }
            return true;
        }

        private static bool NeedsRefillOrRecharge(Item? item, out bool isOxygen, out bool isBattery)
        {
            isOxygen = false;
            isBattery = false;
            if (item == null || item.Removed || item.MaxCondition <= 0f || item.ConditionPercentage >= 99.0f)
            {
                return false;
            }
            isOxygen = item.HasTag(RefillableOxygenTag);
            isBattery = !isOxygen && item.HasTag(MobileBatteryTag);
            return isOxygen || isBattery;
        }

        private static readonly HashSet<string> SpecializedContainerTags = new(StringComparer.OrdinalIgnoreCase)
        {
            "medcontainer",
            "medcabinet",
            "medcab",
            "medfabcab",
            "toxcontainer",
            "toxcabinet",
            "toxcab",
            "railgunammocontainer",
            "railgunshellrack",
            "ammoboxcontainer",
            "coilgunammoshelf",
            "oxygentankshelf",
            "divingsuitlocker",
            "divinggear",
            "divingcab",
            "divingsuitcontainer",
            "engcab",
            "reactorcab",
            "weaponholder",
            "gunrack",
            "armcab",
            "secarmcab",
            "mineralcab",
            "plantcontainer",
            "fishcontainer",
            "foodcontainer",
            "outpostarmcab",
            "outpostengcab",
            "outpostmedcab",
            "outpostmedcompartment",
            "outpostsecarmcab",
            "outpostdivingcab",
            "outpostreactorcab",
            "outpostmineralcab"
        };
    }
}
