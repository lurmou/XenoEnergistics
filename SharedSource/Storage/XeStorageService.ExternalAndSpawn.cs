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
        public bool TryDepositMachineOutput(ushort gridId, Item item, out XeResultCode failCode)
        {
            failCode = XeResultCode.InvalidTarget;
            if (gridId == 0 || item == null || item.Removed)
            {
                return false;
            }

            EnsureNetworkBound();
            EnterMountsScope();
            try
            {
                return TryInsertItemIntoGrid(gridId, item, actor: null, excludeContainerId: 0, out failCode);
            }
            finally
            {
                ExitMountsScope();
            }
        }

        public bool CanGridPotentiallyStoreItem(ushort gridId, Item item)
        {
            if (gridId == 0 || item == null || item.Removed) { return false; }

            EnsureNetworkBound();
            EnterMountsScope();
            try
            {
                // 1. Check linked writable physical cabinets (ignoring current fullness!)
                var cabinetIds = _gridLinkedCabinets(gridId);
                if (cabinetIds != null)
                {
                    for (int c = 0; c < cabinetIds.Count; c++)
                    {
                        ushort containerId = cabinetIds[c];
                        if (!ResolveCabinetHostAndConfig(containerId, out _, out var cfg) ||
                            cfg.Role != XeBusRole.Storage ||
                            cfg.AccessMode == XeAccessMode.ReadOnly)
                        {
                            continue;
                        }
                        if (!CabinetMatchesItem(cfg, item)) { continue; }
                        if (_pendingUnmountContainerIds.Contains(containerId) || !_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { continue; }
                        if (IsAnyRefillStation(mc.Item) || mc.Container.Inventory == null) { continue; }
                        if (mc.Container.CanBeContained(item))
                        {
                            return true;
                        }
                    }
                }

                if (_debugVirtualContainersByGrid.TryGetValue(gridId, out var virtualContainers) && virtualContainers.Count > 0)
                {
                    for (int c = 0; c < virtualContainers.Count; c++)
                    {
                        if (_mountedContainers.TryGetValue(virtualContainers[c], out var mc) &&
                            !mc.Item.Removed &&
                            !IsAnyRefillStation(mc.Item) &&
                            mc.Container.Inventory != null &&
                            mc.Container.CanBeContained(item))
                        {
                            return true;
                        }
                    }
                }

                // 2. Check mounted writable virtual ME cells
                var driveIds = _gridDrives(gridId);
                if (driveIds != null && driveIds.Count > 0 &&
                    CanStoreInAnyVirtualCell(item, out bool requiresVault, out _))
                {
                    for (int d = 0; d < driveIds.Count; d++)
                    {
                        ushort driveId = driveIds[d];
                        var drive = FindDriveComponent(driveId);
                        if (drive == null || drive.AccessMode == XeAccessMode.ReadOnly || !drive.MatchesItem(item)) { continue; }
                        if (!_driveToCells.TryGetValue(driveId, out var cellIds)) { continue; }
                        for (int c = 0; c < cellIds.Count; c++)
                        {
                            if (_mountedCells.TryGetValue(cellIds[c], out var cellMc) &&
                                !cellMc.Item.Removed &&
                                (requiresVault || !cellMc.Cell.IsArmoryCell))
                            {
                                return true;
                            }
                        }
                    }
                }

                return false;
            }
            finally
            {
                ExitMountsScope();
            }
        }

        public bool CanGridPotentiallyStorePrefab(ushort gridId, ItemPrefab prefab)
        {
            if (gridId == 0 || prefab == null) { return false; }

            EnsureNetworkBound();
            EnterMountsScope();
            try
            {
                var cabinetIds = _gridLinkedCabinets(gridId);
                if (cabinetIds != null)
                {
                    for (int c = 0; c < cabinetIds.Count; c++)
                    {
                        ushort containerId = cabinetIds[c];
                        if (!ResolveCabinetHostAndConfig(containerId, out _, out var cfg) ||
                            cfg.Role != XeBusRole.Storage ||
                            cfg.AccessMode == XeAccessMode.ReadOnly)
                        {
                            continue;
                        }
                        if (!CabinetMatchesPrefab(cfg, prefab)) { continue; }
                        if (_pendingUnmountContainerIds.Contains(containerId) || !_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { continue; }
                        if (IsAnyRefillStation(mc.Item) || mc.Container.Inventory == null) { continue; }
                        if (mc.Container.CanBeContained(prefab))
                        {
                            return true;
                        }
                    }
                }

                if (_debugVirtualContainersByGrid.TryGetValue(gridId, out var virtualContainers) && virtualContainers.Count > 0)
                {
                    for (int c = 0; c < virtualContainers.Count; c++)
                    {
                        if (_mountedContainers.TryGetValue(virtualContainers[c], out var mc) &&
                            !mc.Item.Removed &&
                            !IsAnyRefillStation(mc.Item) &&
                            mc.Container.Inventory != null &&
                            mc.Container.CanBeContained(prefab))
                        {
                            return true;
                        }
                    }
                }

                bool prefabForbiddenInCell = !CanStorePrefabInVirtualCell(prefab);

                if (!prefabForbiddenInCell)
                {
                    var driveIds = _gridDrives(gridId);
                    if (driveIds != null && driveIds.Count > 0)
                    {
                        for (int d = 0; d < driveIds.Count; d++)
                        {
                            ushort driveId = driveIds[d];
                            var drive = FindDriveComponent(driveId);
                            if (drive == null || drive.AccessMode == XeAccessMode.ReadOnly) { continue; }
                            if (!string.IsNullOrWhiteSpace(drive.AllowTags) || !string.IsNullOrWhiteSpace(drive.DenyTags))
                            {
                                if (!XeTagFilter.MatchesExpressions(
                                    prefab.Identifier.Value,
                                    prefab.Category.ToString(),
                                    prefab.Tags,
                                    drive.AllowTags,
                                    drive.DenyTags))
                                {
                                    continue;
                                }
                            }
                            if (!_driveToCells.TryGetValue(driveId, out var cellIds)) { continue; }
                            for (int c = 0; c < cellIds.Count; c++)
                            {
                                if (_mountedCells.TryGetValue(cellIds[c], out var cellMc) &&
                                    !cellMc.Item.Removed &&
                                    !cellMc.Cell.IsArmoryCell)
                                {
                                    return true;
                                }
                            }
                        }
                    }
                }

                return false;
            }
            finally
            {
                ExitMountsScope();
            }
        }

        public bool TryExtractOneForBenchmark(
            ushort gridId,
            XeItemKey key,
            Submarine? sub,
            Vector2 worldPos,
            out Item? extractedItem,
            out bool fromVault)
        {
            extractedItem = null;
            fromVault = false;
            if (gridId == 0 || key.Identifier.IsEmpty)
            {
                return false;
            }

            EnsureNetworkBound();
            EnterMountsScope();
            try
            {
                // 1. Virtual cells first (Vault L2, then Bulk L1)
                if (_gridDrives(gridId) is List<ushort> driveIds)
                {
                    for (int d = 0; d < driveIds.Count; d++)
                    {
                        ushort driveId = driveIds[d];
                        var drive = FindDriveComponent(driveId);
                        if (drive == null || drive.AccessMode == XeAccessMode.WriteOnly) { continue; }
                        if (!_driveToCells.TryGetValue(driveId, out var cellIds)) { continue; }

                        for (int c = 0; c < cellIds.Count; c++)
                        {
                            if (!_mountedCells.TryGetValue(cellIds[c], out var cellMc) || cellMc.Item.Removed) { continue; }
                            if (!cellMc.Cell.Store.HasKey(key)) { continue; }

                            if (cellMc.Cell.Store.TryExtractVault(key, out var vaultRecord))
                            {
                                Item? restored = null;
                                try
                                {
                                    restored = XeVaultSerializer.Restore(vaultRecord, sub, worldPos);
                                }
                                catch (System.IO.InvalidDataException ex)
                                {
                                    XeLog.InvalidData("Vault restore (oversized/corrupt)", ex);
                                    restored = null;
                                }
                                if (restored != null && !restored.Removed)
                                {
                                    MarkCellDirtyForSync(cellMc);
                                    extractedItem = restored;
                                    fromVault = true;
                                    return true;
                                }
                                if (!cellMc.Cell.Store.TryInsertVault(vaultRecord))
                                {
                                    XeLog.Error($"Vault extract rollback failed (cell={cellMc.CellId}, key={vaultRecord.Key.Identifier}).");
                                }
                            }

                            var buckets = cellMc.Cell.Store.PeekExtractOrder(key);
                            if (buckets.Count > 0 &&
                                ItemPrefab.Prefabs.TryGet(key.Identifier, out var prefab) &&
                                prefab != null &&
                                cellMc.Cell.Store.TryExtractBucket(key, buckets[0].ConditionPercentage))
                            {
                                Vector2 localPos = sub != null ? (worldPos - sub.Position) : worldPos;
                                var spawned = new Item(prefab, localPos, sub);
                                if (spawned.MaxCondition > 0f)
                                {
                                    spawned.Condition = MathHelper.Clamp(spawned.MaxCondition * (buckets[0].ConditionPercentage / 100f), 0f, spawned.MaxCondition);
                                }
                                spawned.Quality = key.Quality;
                                MarkCellDirtyForSync(cellMc);
                                extractedItem = spawned;
                                fromVault = false;
                                return true;
                            }
                        }
                    }
                }

                // 2. Linked physical cabinets fallback
                var cabIds = _gridLinkedCabinets(gridId);
                if (cabIds != null)
                {
                    for (int i = 0; i < cabIds.Count; i++)
                    {
                        if (!_mountedContainers.TryGetValue(cabIds[i], out var mc) || mc.Item.Removed) { continue; }
                        var inv = mc.Container.Inventory;
                        if (inv == null) { continue; }

                        // xe-physical-only: benchmark helper removes a single physical entity from a linked cabinet.
                        Item? matched = null;
                        using var candSnap = XeInventorySnapshot.SnapshotAll(inv);
                        for (int ci = 0; ci < candSnap.Count; ci++)
                        {
                            var candidate = candSnap[ci];
                            if (candidate.Removed) { continue; }
                            if (candidate.Prefab.Identifier == key.Identifier && candidate.Quality == key.Quality)
                            {
                                matched = candidate;
                                break;
                            }
                        }
                        if (matched != null)
                        {
                            inv.RemoveItem(matched);
                            SyncSourceInventoryInMp(inv, null);
                            _dirtyQueue.Enqueue(mc.ContainerId);
                            extractedItem = matched;
                            fromVault = XeVaultSerializer.RequiresVaultStorage(matched);
                            return true;
                        }
                    }
                }

                return false;
            }
            finally
            {
                ExitMountsScope();
            }
        }

        public int VacuumContainerIntoGrid(
            ushort gridId,
            Item sourceContainer,
            Character? actor,
            out int remainingCount,
            out XeResultCode lastFailCode)
        {
            remainingCount = 0;
            lastFailCode = XeResultCode.InvalidTarget;
            if (gridId == 0 || sourceContainer == null || sourceContainer.Removed)
            {
                return 0;
            }

            var containers = sourceContainer.GetComponents<ItemContainer>();
            var inventories = new List<Inventory>();
            foreach (var ic in containers)
            {
                if (ic?.Inventory == null) { continue; }
                if (!XeDebugMode.Enabled && actor != null && !ic.HasRequiredItems(actor, addMessage: false))
                {
                    lastFailCode = XeResultCode.AccessDenied;
                    return 0;
                }
                inventories.Add(ic.Inventory);
            }
            if (inventories.Count == 0 || XeExternalStorageRegistry.HasLockedOrUncertainStorage(sourceContainer))
            {
                return 0;
            }

            var extSlots = new List<XeExternalStorageSlot>();
            XeExternalStorageRegistry.CollectSlots(sourceContainer, extSlots);
            bool anyPhysicalNonEmpty = false;
            for (int k = 0; k < inventories.Count; k++)
            {
                if (!inventories[k].IsEmpty())
                {
                    anyPhysicalNonEmpty = true;
                    break;
                }
            }
            if (!anyPhysicalNonEmpty && extSlots.Count == 0)
            {
                return 0;
            }

            EnsureNetworkBound();
            int moved = 0;
            var remainingVirtualBySlot = BuildVirtualCountBySlot(extSlots);
            EnterMountsScope();
            try
            {
                    // Step 1: Drain external virtual overflow slots first so VirtualCount hits 0 before physical anchors move.
                for (int s = 0; s < extSlots.Count; s++)
                {
                    var ext = extSlots[s];
                    if (ext.CurrentCount <= 0) { continue; }
                    int drained = TryTransferExternalSlotUnitsToGrid(gridId, sourceContainer.ID, ext, ext.CurrentCount, dirtyCells: null, cellsOnly: false);
                    if (drained > 0)
                    {
                        DecrementVirtualCountBySlot(remainingVirtualBySlot, ext.PhysicalSlotIndex, drained);
                        moved += drained;
                    }
                    else
                    {
                        lastFailCode = XeResultCode.ContainerFull;
                    }
                }

                for (int k = 0; k < inventories.Count; k++)
                {
                    var own = inventories[k];
                    var items = SnapshotInventoryItems(own);
                    for (int i = 0; i < items.Count; i++)
                    {
                        var child = items[i];
                        if (!XeItemPolicy.CanMoveAutomatedItem(child, _pendingVirtualRemoveIds, respectAiLock: true, allowExternalStorage: false, isKeyAiLocked: x => IsKeyAiLocked(gridId, XeItemVariantHelper.BuildItemKey(x, out _))))
                        {
                            continue;
                        }
                        if (k == 0 && !XeExternalStorageRegistry.CanMutatePhysicalSlot(sourceContainer, own.FindIndex(child), remainingVirtualBySlot))
                        {
                            continue;
                        }

                        if (TryInsertItemIntoGrid(gridId, child, actor, excludeContainerId: sourceContainer.ID, out var code))
                        {
                            moved++;
                        }
                        else
                        {
                            lastFailCode = code;
                        }
                    }
                }
            }
            finally
            {
                ExitMountsScope();
            }

            if (moved > 0)
            {
                FlushDirtyContainers();
            }

            int remainingExternal = 0;
            var afterExt = new List<XeExternalStorageSlot>();
            XeExternalStorageRegistry.CollectSlots(sourceContainer, afterExt);
            for (int s = 0; s < afterExt.Count; s++)
            {
                if (afterExt[s].CurrentCount > 0)
                {
                    remainingExternal += afterExt[s].CurrentCount;
                }
            }
            int remainingPhysical = 0;
            for (int k = 0; k < inventories.Count; k++)
            {
                remainingPhysical += SnapshotInventoryItems(inventories[k]).Count;
            }
            remainingCount = remainingPhysical + remainingExternal;
            if (remainingCount == 0)
            {
                lastFailCode = XeResultCode.Ok;
            }
            return moved;
        }

        /// <summary>
        /// Counts truly empty inventory slots directly via GetItemsAt(slot).
        /// Avoids Barotrauma's vanilla Inventory.EmptySlotCount bug (which evaluates !s.Empty()).
        /// </summary>
        public static int CountEmptySlots(Inventory? inv)
        {
            // xe-physical-only: counts empty physical Inventory slots directly.
            if (inv == null || inv.Capacity <= 0) { return 0; }
            int empty = 0;
            for (int s = 0; s < inv.Capacity; s++)
            {
                bool hasItem = false;
                using var emptyCheckSnap = XeInventorySnapshot.SnapshotSlot(inv, s);
                for (int ei = 0; ei < emptyCheckSnap.Count; ei++)
                {
                    if (!emptyCheckSnap[ei].Removed)
                    {
                        hasItem = true;
                        break;
                    }
                }
                if (!hasItem) { empty++; }
            }
            return empty;
        }

        public static int CountUsedSlots(Inventory? inv)
        {
            if (inv == null || inv.Capacity <= 0) { return 0; }
            return Math.Max(0, inv.Capacity - CountEmptySlots(inv));
        }
    }
}
