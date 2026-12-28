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
        public void Reset()
        {
            FlushDirtyCellPayloads();

            if (_boundNetwork != null)
            {
                _boundNetwork.OnGridTopologyChanged -= HandleGridTopologyChanged;
                _boundNetwork.OnDynamicLinkChanged -= HandleDynamicLinkChanged;
                _boundNetwork = null;
            }

            foreach (var mc in _mountedContainers.Values)
            {
                mc.Container?.OnContainedItemsChanged.TryDeregister(StorageChangedListenerId);
            }

            _mountedContainers.Clear();
            _cabinetToHost.Clear();
            _cabinetToGrid.Clear();
            _gridToLinkedCabinets.Clear();
            _debugVirtualContainersByGrid.Clear();
            _driveToGrid.Clear();
            _gridToDrives.Clear();
            _driveToCells.Clear();
            _mountedCells.Clear();
            VirtualStorageEpoch++;
            _pendingVirtualRemoveIds.Clear();
            _pendingUnmountContainerIds.Clear();
            _pendingUnmountCellIds.Clear();
            _migratedArmoryCellIds.Clear();
            _pendingActorSpawns.Clear();
            _inTransferOp = false;
            _dirtyDrainBuffer.Clear();
            _queuedOperations.Clear();
            _cachedBufferInCabinets.Clear();
            _cachedPickupOutCabinets.Clear();
            _bufferCabinetsScratch.Clear();
            _bufferExtSlotsScratch.Clear();
            _bufferStackItemsScratch.Clear();
            _pickupCabinetsScratch.Clear();
            _pickupDirtyCellsScratch.Clear();
            _pickupDestSlotTrackersScratch.Clear();
            _parsedQuotaCache.Clear();
            _dirtyPayloadCells.Clear();
            _payloadFlushBuffer.Clear();
            _dirtyAccountingCellIds.Clear();
            _dirtyCellDrainBuffer.Clear();
            _gridInventoryVersions.Clear();
            _pickupOutBackoff.Clear();
            _pendingFabPullUntil.Clear();
            _pendingManualFabStarts.Clear();
            _dirtyQueue.Clear();
            _accounting.Clear();
            _interestTracker.Clear();
            _deferredMpSyncInventories.Clear();
            _deferredMpSyncFlushBuffer.Clear();
            _mountsInUse = 0;
            _reconcileQueued = false;
            _automationBusAccum = 0f;
            _refillStationAccum = 0f;
            _cellPayloadFlushAccum = 0f;
        }

        private void HandleGridTopologyChanged(ushort gridId)
        {
            ReconcileMountsSafe();
            _interestTracker.MarkAllViewersNeedSnapshot();
        }

        private void HandleDynamicLinkChanged(ushort busId, ushort containerItemId, bool isLinked)
        {
            ReconcileMountsSafe();
            _interestTracker.MarkAllViewersNeedSnapshot();
        }

        private void ReconcileMountsSafe()
        {
            if (_mountsInUse > 0)
            {
                _reconcileQueued = true;
                return;
            }
            ReconcileMountsInternal();
        }

        private void ProcessQueuedMountOperations()
        {
            while (_queuedOperations.Count > 0)
            {
                var op = _queuedOperations.Dequeue();
                switch (op.Kind)
                {
                    case MountOpKind.UnmountContainer:
                        UnmountContainerInternal(op.ContainerId);
                        break;
                    case MountOpKind.ReconcileAll:
                        _reconcileQueued = true;
                        break;
                }
            }

            if (_reconcileQueued)
            {
                _reconcileQueued = false;
                ReconcileMountsInternal();
            }
        }

        private void EnterMountsScope()
        {
            _mountsInUse++;
        }

        private void ExitMountsScope()
        {
            _mountsInUse--;
            if (_mountsInUse == 0)
            {
                FlushDeferredMpInventorySyncs();
                if (_reconcileQueued || _queuedOperations.Count > 0)
                {
                    ProcessQueuedMountOperations();
                    FlushDeferredMpInventorySyncs();
                }
            }
        }

        private void ReconcileMountsInternal()
        {
            if (_boundNetwork == null) { return; }

            var desiredCabinetToHost = new Dictionary<ushort, ushort>();
            var desiredCabinetToGrid = new Dictionary<ushort, ushort>();
            var desiredGridCabinets = new Dictionary<ushort, List<ushort>>();
            var desiredContainerGrid = new Dictionary<ushort, ushort>();
            var desiredDebugVirtualContainers = new Dictionary<ushort, List<ushort>>();
            var desiredDriveToGrid = new Dictionary<ushort, ushort>();
            var desiredDriveCells = new Dictionary<ushort, List<ushort>>();
            var desiredCellMeta = new Dictionary<ushort, (ushort DriveId, ushort GridId, Item Item, XeStorageCellComponent Cell, XeDriveComponent Drive, bool Accounted)>();
            var desiredAccounted = new HashSet<ushort>();
            var desiredBufferInCabinets = new List<(ushort GridId, ushort CabinetId)>();
            var desiredPickupOutCabinets = new List<(ushort GridId, ushort CabinetId)>();

            var grids = _boundNetwork.GetAllGrids();
            for (int g = 0; g < grids.Count; g++)
            {
                var grid = grids[g];
                if (!grid.IsOnline) { continue; }

                var gridCabinets = new List<ushort>();
                for (int h = 0; h < grid.OnlineControllerIds.Count; h++)
                {
                    ushort hostId = grid.OnlineControllerIds[h];
                    var hostItem = Entity.FindEntityByID(hostId) as Item;
                    var hostCtrl = hostItem != null && !hostItem.Removed
                        ? hostItem.GetComponent<XeControllerComponent>()
                        : null;
                    if (hostCtrl == null) { continue; }

                    var linked = _boundNetwork.GetLinkedContainers(hostId);
                    if (linked.Count == 0) { continue; }

                    for (int c = 0; c < linked.Count; c++)
                    {
                        ushort containerId = linked[c];
                        if (desiredCabinetToHost.ContainsKey(containerId)) { continue; }
                        var container = FindItemContainer(containerId);
                        if (container == null || container.Item.Removed || XeLinkerComponent.IsAutomationMachine(container.Item)) { continue; }

                        var cfg = hostCtrl.GetCabinetConfig(containerId);
                        desiredCabinetToHost[containerId] = hostId;
                        desiredCabinetToGrid[containerId] = grid.GridId;
                        gridCabinets.Add(containerId);
                        desiredContainerGrid[containerId] = grid.GridId;

                        if (cfg.Role == XeBusRole.BufferIn && cfg.AccessMode != XeAccessMode.WriteOnly)
                        {
                            desiredBufferInCabinets.Add((grid.GridId, containerId));
                        }
                        else if (cfg.Role == XeBusRole.PickupOut &&
                                 cfg.AccessMode != XeAccessMode.ReadOnly &&
                                 (!string.IsNullOrWhiteSpace(cfg.AllowTags) ||
                                  !string.IsNullOrWhiteSpace(cfg.StockQuota) ||
                                  (cfg.AutoReclaimExcess && cfg.ReclaimUnlisted)))
                        {
                            desiredPickupOutCabinets.Add((grid.GridId, containerId));
                        }

                        if (cfg.Role != XeBusRole.BufferIn && cfg.AccessMode != XeAccessMode.WriteOnly)
                        {
                            desiredAccounted.Add(containerId);
                        }
                    }
                }

                if (gridCabinets.Count > 0)
                {
                    gridCabinets.Sort();
                    desiredGridCabinets[grid.GridId] = gridCabinets;
                }

                for (int d = 0; d < grid.OnlineDriveIds.Count; d++)
                {
                    ushort driveId = grid.OnlineDriveIds[d];
                    var drive = FindDriveComponent(driveId);
                    if (drive == null) { continue; }

                    desiredDriveToGrid[driveId] = grid.GridId;
                    var cellItems = drive.GetPluggedCellItems();
                    if (cellItems.Count == 0) { continue; }

                    var cellIds = new List<ushort>(cellItems.Count);
                    bool shouldAccount = drive.AccessMode != XeAccessMode.WriteOnly;
                    for (int c = 0; c < cellItems.Count; c++)
                    {
                        var ci = cellItems[c];
                        var cellComp = ci.GetComponent<XeStorageCellComponent>();
                        if (cellComp == null || ci.Removed) { continue; }

                        cellIds.Add(ci.ID);
                        desiredCellMeta[ci.ID] = (driveId, grid.GridId, ci, cellComp, drive, shouldAccount);
                    }

                    if (cellIds.Count > 0)
                    {
                        desiredDriveCells[driveId] = cellIds;
                    }
                }

                if (grid.IsDebugGrid && grid.LinkedContainerIds.Count > 0)
                {
                    var virtualList = new List<ushort>(grid.LinkedContainerIds.Count);
                    for (int c = 0; c < grid.LinkedContainerIds.Count; c++)
                    {
                        ushort containerId = grid.LinkedContainerIds[c];
                        if (desiredContainerGrid.ContainsKey(containerId)) { continue; }

                        var container = FindItemContainer(containerId);
                        if (container == null || container.Item.Removed || XeLinkerComponent.IsAutomationMachine(container.Item)) { continue; }

                        desiredContainerGrid[containerId] = grid.GridId;
                        desiredAccounted.Add(containerId);
                        virtualList.Add(containerId);
                    }

                    if (virtualList.Count > 0)
                    {
                        desiredDebugVirtualContainers[grid.GridId] = virtualList;
                    }
                }
            }

            // Unmount physical containers no longer linked to any online Host
            var toUnmount = new List<ushort>();
            foreach (ushort existingId in _mountedContainers.Keys)
            {
                if (!desiredContainerGrid.ContainsKey(existingId))
                {
                    toUnmount.Add(existingId);
                }
            }
            for (int i = 0; i < toUnmount.Count; i++)
            {
                UnmountContainerInternal(toUnmount[i]);
            }

            // Unmount virtual cells no longer inserted into any online drive
            var cellsToUnmount = new List<ushort>();
            foreach (ushort existingCellId in _mountedCells.Keys)
            {
                if (!desiredCellMeta.ContainsKey(existingCellId))
                {
                    cellsToUnmount.Add(existingCellId);
                }
            }
            for (int i = 0; i < cellsToUnmount.Count; i++)
            {
                UnmountCellInternal(cellsToUnmount[i]);
            }

            // Replace routing tables
            _cabinetToHost.Clear();
            foreach (var kvp in desiredCabinetToHost) { _cabinetToHost[kvp.Key] = kvp.Value; }

            _cabinetToGrid.Clear();
            foreach (var kvp in desiredCabinetToGrid) { _cabinetToGrid[kvp.Key] = kvp.Value; }

            _gridToLinkedCabinets.Clear();
            foreach (var kvp in desiredGridCabinets) { _gridToLinkedCabinets[kvp.Key] = kvp.Value; }

            _debugVirtualContainersByGrid.Clear();
            foreach (var kvp in desiredDebugVirtualContainers) { _debugVirtualContainersByGrid[kvp.Key] = kvp.Value; }

            _driveToGrid.Clear();
            _gridToDrives.Clear();
            foreach (var kvp in desiredDriveToGrid)
            {
                _driveToGrid[kvp.Key] = kvp.Value;
                if (kvp.Value != 0)
                {
                    if (!_gridToDrives.TryGetValue(kvp.Value, out var dList))
                    {
                        dList = new List<ushort>();
                        _gridToDrives[kvp.Value] = dList;
                    }
                    dList.Add(kvp.Key);
                }
            }

            _driveToCells.Clear();
            foreach (var kvp in desiredDriveCells) { _driveToCells[kvp.Key] = kvp.Value; }

            _cachedBufferInCabinets.Clear();
            _cachedBufferInCabinets.AddRange(desiredBufferInCabinets);

            _cachedPickupOutCabinets.Clear();
            _cachedPickupOutCabinets.AddRange(desiredPickupOutCabinets);

            // Mount new containers & update accounting visibility / grid assignment
            foreach (var kvp in desiredContainerGrid)
            {
                ushort containerId = kvp.Key;
                ushort newGridId = kvp.Value;
                bool shouldAccount = desiredAccounted.Contains(containerId);

                if (_mountedContainers.TryGetValue(containerId, out var mc))
                {
                    bool wasAccounted = mc.AccountedInTerminal;
                    ushort oldGridId = mc.GridId;
                    mc.GridId = newGridId;
                    mc.AccountedInTerminal = shouldAccount;

                    if (wasAccounted && !shouldAccount)
                    {
                        _accounting.UnmountContainer(containerId);
                        BumpGridInventoryVersion(oldGridId);
                    }
                    else if (!wasAccounted && shouldAccount)
                    {
                        UpdateAccountingForContainer(mc);
                        BumpGridInventoryVersion(newGridId);
                    }
                    else if (shouldAccount && oldGridId != newGridId)
                    {
                        _accounting.ReassignContainerGrid(containerId, newGridId);
                        BumpGridInventoryVersion(oldGridId);
                        BumpGridInventoryVersion(newGridId);
                    }
                }
                else
                {
                    var container = FindItemContainer(containerId);
                    if (container == null || container.Item.Removed) { continue; }

                    mc = new MountedContainer
                    {
                        ContainerId = containerId,
                        Item = container.Item,
                        Container = container,
                        GridId = newGridId,
                        AccountedInTerminal = shouldAccount,
                        HasPoweredHost = container.Item.GetComponent<Powered>() != null,
                        LastTagsVersion = container.Item.TagsVersion,
                        LastVanillaDerivedTags = AutoZoningService.ComputeTagsFromVanillaContainerTags(container)
                    };
                    _mountedContainers[containerId] = mc;
                    container.OnContainedItemsChanged.RegisterOverwriteExisting(StorageChangedListenerId, OnMountedContainerChanged);

                    if (shouldAccount)
                    {
                        UpdateAccountingForContainer(mc);
                        BumpGridInventoryVersion(newGridId);
                    }
                    UpdateRechargingFlag(mc);
                }
            }

            foreach (var kvp in desiredCellMeta)
            {
                ushort cellId = kvp.Key;
                var meta = kvp.Value;
                if (_mountedCells.TryGetValue(cellId, out var existingCell))
                {
                    bool wasAccounted = existingCell.AccountedInTerminal;
                    ushort oldGridId = existingCell.GridId;
                    existingCell.DriveId = meta.DriveId;
                    existingCell.GridId = meta.GridId;
                    existingCell.Drive = meta.Drive;
                    existingCell.AccountedInTerminal = meta.Accounted;

                    if (wasAccounted && !meta.Accounted)
                    {
                        _accounting.UnmountContainer(cellId);
                    }
                    else if (!wasAccounted && meta.Accounted)
                    {
                        UpdateAccountingForCell(existingCell);
                    }
                    else if (meta.Accounted && oldGridId != meta.GridId)
                    {
                        _accounting.ReassignContainerGrid(cellId, meta.GridId);
                    }
                }
                else
                {
                    var mc = new MountedCell
                    {
                        CellId = cellId,
                        DriveId = meta.DriveId,
                        GridId = meta.GridId,
                        Item = meta.Item,
                        Cell = meta.Cell,
                        Drive = meta.Drive,
                        AccountedInTerminal = meta.Accounted
                    };
                    _mountedCells[cellId] = mc;
                    if (!meta.Cell.IsArmoryCell)
                    {
                        _migratedArmoryCellIds.Clear();
                    }
                    if (meta.Accounted)
                    {
                        UpdateAccountingForCell(mc);
                    }
                }
            }

            if (Authority.IsServerAuthority)
            {
                MigrateMisclassifiedArmoryItemsToStandardCells();
            }
        }

        private void MigrateMisclassifiedArmoryItemsToStandardCells()
        {
            if (_mountedCells.Count < 2) { return; }

            string? currentLevelSeed = GameMain.GameSession?.LevelData?.Seed;
            var armoryCells = new List<MountedCell>();
            foreach (var mc in _mountedCells.Values)
            {
                if (mc.Item == null || mc.Item.Removed) { continue; }
                if (mc.Cell.IsArmoryCell && mc.Cell.Store.VaultItemCount > 0 && !_migratedArmoryCellIds.Contains(mc.CellId))
                {
                    armoryCells.Add(mc);
                }
            }
            if (armoryCells.Count == 0) { return; }

            var modifiedStdCells = new HashSet<MountedCell>();
            for (int a = 0; a < armoryCells.Count; a++)
            {
                var src = armoryCells[a];
                var stdCells = new List<MountedCell>();
                foreach (var other in _mountedCells.Values)
                {
                    if (other.Item == null || other.Item.Removed) { continue; }
                    if (other.GridId == src.GridId && !other.Cell.IsArmoryCell && other.Drive != null && other.Drive.AccessMode != XeAccessMode.ReadOnly)
                    {
                        stdCells.Add(other);
                    }
                }
                if (stdCells.Count == 0)
                {
                    continue;
                }

                stdCells.Sort(static (x, y) =>
                {
                    int p = y.Drive.Priority.CompareTo(x.Drive.Priority);
                    return p != 0 ? p : x.CellId.CompareTo(y.CellId);
                });

                int moved = src.Cell.Store.ExtractMigratableVaultRecords(currentLevelSeed, rec => TryPlaceMigratedL1(stdCells, rec, modifiedStdCells));
                if (moved > 0)
                {
                    MarkCellDirtyForSync(src);
                    src.Cell.SyncPayloadFromStore(force: true);
                }
                _migratedArmoryCellIds.Add(src.CellId);
            }

            foreach (var std in modifiedStdCells)
            {
                MarkCellDirtyForSync(std);
                std.Cell.SyncPayloadFromStore(force: true);
            }
        }

        private static bool TryPlaceMigratedL1(
            List<MountedCell> stdCells,
            XeVaultRecord rec,
            HashSet<MountedCell> modifiedStdCells)
        {
            var l1Key = new XeItemKey(rec.Key.Identifier, rec.Key.Quality);
            bool hasPrefab = ItemPrefab.Prefabs.TryGet(rec.Key.Identifier, out var prefab) && prefab != null;
            string catStr = hasPrefab ? prefab!.Category.ToString() : string.Empty;
            var tags = hasPrefab ? prefab!.Tags : null;

            for (int i = 0; i < stdCells.Count; i++)
            {
                var target = stdCells[i];
                if (hasPrefab && !XeTagFilter.MatchesExpressions(prefab!.Identifier.Value, catStr, tags, target.Drive.AllowTags, target.Drive.DenyTags))
                {
                    continue;
                }
                if (!target.Cell.Store.CanInsert(l1Key, 1))
                {
                    continue;
                }
                if (target.Cell.Store.TryInsert(l1Key, rec.ConditionPercentage, 1))
                {
                    modifiedStdCells.Add(target);
                    return true;
                }
            }
            return false;
        }

        private void UnmountCellInternal(ushort cellId)
        {
            if (_mountedCells.TryGetValue(cellId, out var mc))
            {
                if (mc.Cell.Item != null && !mc.Cell.Item.Removed)
                {
                    mc.Cell.SyncPayloadFromStore(force: false);
                }
                _dirtyPayloadCells.Remove(mc.Cell);
                _dirtyAccountingCellIds.Remove(cellId);
                BumpGridInventoryVersion(mc.GridId);
            }
            _mountedCells.Remove(cellId);
            _pendingUnmountCellIds.Remove(cellId);
            _migratedArmoryCellIds.Remove(cellId);
            _accounting.UnmountContainer(cellId);
        }

        private void UpdateAccountingForCell(MountedCell mc)
        {
            var items = mc.Cell.Store.BuildItemSnapshots(static id =>
                ItemPrefab.Prefabs.TryGet(id, out var prefab) ? Math.Max(1, prefab.MaxStackSize) : 1);

            _accounting.UpdateContainer(new ContainerSnapshot(
                mc.CellId,
                mc.GridId,
                usedSlots: 0,
                totalSlots: 0,
                items: items,
                isVirtualCell: true,
                usedBytes: mc.Cell.Store.UsedBytes,
                totalBytes: mc.Cell.Store.MaxBytes));
        }

        private void UnmountContainerInternal(ushort containerId)
        {
            if (_mountedContainers.TryGetValue(containerId, out var mc))
            {
                mc.Container?.OnContainedItemsChanged.TryDeregister(StorageChangedListenerId);
                BumpGridInventoryVersion(mc.GridId);
                _mountedContainers.Remove(containerId);
            }

            _cabinetToHost.Remove(containerId);
            _cabinetToGrid.Remove(containerId);
            _pendingUnmountContainerIds.Remove(containerId);
            _dirtyQueue.RemoveContainer(containerId);
            _accounting.UnmountContainer(containerId);
        }

        private void OnMountedContainerChanged(ItemContainer container)
        {
            if (!Authority.IsServerAuthority) { return; }
            if (!XeRuntime.IsMainThread || !XeRuntime.IsActiveGameplayContext()) { return; }
            if (container?.Item == null || container.Item.Removed) { return; }
            ushort id = container.Item.ID;
            if (_mountedContainers.ContainsKey(id))
            {
                _dirtyQueue.Enqueue(id);
            }
        }

        private void SyncChangedVanillaContainerTags()
        {
            foreach (var mc in _mountedContainers.Values)
            {
                if (mc.Item == null || mc.Item.Removed) { continue; }
                int ver = mc.Item.TagsVersion;
                if (ver == mc.LastTagsVersion) { continue; }
                mc.LastTagsVersion = ver;

                if (!ResolveCabinetHostAndConfig(mc.ContainerId, out var hostCtrl, out var cfg) || hostCtrl == null) { continue; }
                string syncedTags = AutoZoningService.ComputeTagsFromVanillaContainerTags(mc.Container);
                if (string.Equals(syncedTags, mc.LastVanillaDerivedTags, StringComparison.Ordinal)) { continue; }
                string prevDerived = mc.LastVanillaDerivedTags;
                mc.LastVanillaDerivedTags = syncedTags;
                // Only auto-follow vanilla container tag edits when the cabinet's AllowTags has NOT been
                // customized in XE (matches the previously derived vanilla tags, or both empty).
                // Use the Auto-Zone button to explicitly re-sync and resume following vanilla tags.
                bool isFollowingVanilla = string.IsNullOrWhiteSpace(prevDerived)
                    ? string.IsNullOrWhiteSpace(cfg.AllowTags)
                    : string.Equals(cfg.AllowTags.Trim(), prevDerived.Trim(), StringComparison.Ordinal);
                if (!isFollowingVanilla) { continue; }
                if (!string.Equals(cfg.AllowTags, syncedTags, StringComparison.Ordinal))
                {
                    cfg.AllowTags = syncedTags;
                    hostCtrl.SetCabinetConfig(mc.ContainerId, cfg);
                    _pickupOutBackoff.Remove(mc.ContainerId);
                    ReconcileMountsSafe();
                    OnBusConfigSynced?.Invoke(mc.ContainerId, hostCtrl.GetCabinetConfig(mc.ContainerId), new[] { mc.ContainerId });
                }
            }
        }

        private void FlushDirtyCellAccounting()
        {
            if (_dirtyAccountingCellIds.Count == 0) { return; }

            _dirtyCellDrainBuffer.Clear();
            foreach (ushort cellId in _dirtyAccountingCellIds)
            {
                _dirtyCellDrainBuffer.Add(cellId);
            }
            _dirtyAccountingCellIds.Clear();

            for (int i = 0; i < _dirtyCellDrainBuffer.Count; i++)
            {
                ushort cellId = _dirtyCellDrainBuffer[i];
                if (_mountedCells.TryGetValue(cellId, out var mc) &&
                    mc.AccountedInTerminal &&
                    mc.Cell.Item != null &&
                    !mc.Cell.Item.Removed)
                {
                    UpdateAccountingForCell(mc);
                }
            }
        }

        private void FlushDirtyContainers()
        {
            FlushDirtyCellAccounting();
            if (_dirtyQueue.PendingCount == 0) { return; }

            _dirtyDrainBuffer.Clear();
            _dirtyQueue.Drain(_dirtyDrainBuffer);

            for (int i = 0; i < _dirtyDrainBuffer.Count; i++)
            {
                ushort containerId = _dirtyDrainBuffer[i];
                if (!_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item == null || mc.Item.Removed)
                {
                    UnmountContainerInternal(containerId);
                    continue;
                }

                if (mc.AccountedInTerminal)
                {
                    UpdateAccountingForContainer(mc);
                }
                BumpGridInventoryVersion(mc.GridId);
                UpdateRechargingFlag(mc);
            }
        }

        private void UpdateAccountingForContainer(MountedContainer mc)
        {
            var inv = mc.Container.Inventory;
            if (inv == null)
            {
                _accounting.UpdateContainer(new ContainerSnapshot(mc.ContainerId, mc.GridId, 0, 0, Array.Empty<ItemSnapshot>()));
                return;
            }

            int usedSlots = 0;
            bool hasIo = false;
            var items = new List<ItemSnapshot>();

            using var extSlotsLease = XeInventorySnapshot.SnapshotExternalSlots(mc.Item);
            var extSlotsBuf = extSlotsLease.Slots;
            var seenInnerSlots = RentIntSet();
            try
            {
            if (extSlotsBuf.Count > 0 || XeExternalStorageRegistry.IsExternalStorageItem(mc.Item))
            {
                hasIo = true;
                for (int s = 0; s < extSlotsBuf.Count; s++)
                {
                    var selfIo = extSlotsBuf[s];
                    if (selfIo.CurrentCount > 0 && selfIo.ItemPrefab != null)
                    {
                        items.Add(new ItemSnapshot(
                            selfIo.Key,
                            selfIo.ConditionPercentage,
                            Math.Max(1, selfIo.ItemPrefab.MaxStackSize),
                            count: selfIo.CurrentCount));
                    }
                }
            }

            for (int slot = 0; slot < inv.Capacity; slot++)
            {
                bool slotOccupied = false;
                // Snapshot live List<Item> via pooled re-entrancy-safe lease before invoking external mod adapters
                // (Material IO / IO Storage) so recursive or re-entrant mutations never throw or clobber state.
                using var slotItemsSnapshot = XeInventorySnapshot.SnapshotSlot(inv, slot);

                for (int idx = 0; idx < slotItemsSnapshot.Count; idx++)
                {
                    var it = slotItemsSnapshot[idx];
                    if (it.Removed) { continue; }
                    slotOccupied = true;

                    XeExternalStorageRegistry.CollectSlots(it, extSlotsBuf);
                    if (extSlotsBuf.Count > 0)
                    {
                        hasIo = true;
                        seenInnerSlots.Clear();
                        for (int s = 0; s < extSlotsBuf.Count; s++)
                        {
                            var nestedIo = extSlotsBuf[s];
                            if (it.OwnInventory is { } ioInv &&
                                nestedIo.PhysicalSlotIndex >= 0 &&
                                nestedIo.PhysicalSlotIndex < ioInv.Capacity &&
                                seenInnerSlots.Add(nestedIo.PhysicalSlotIndex))
                            {
                                using var innerItemsSnapshot = XeInventorySnapshot.SnapshotSlot(ioInv, nestedIo.PhysicalSlotIndex);
                                for (int ii = 0; ii < innerItemsSnapshot.Count; ii++)
                                {
                                    var inner = innerItemsSnapshot[ii];
                                    if (inner.Removed) { continue; }
                                    int innerMaxStack = Math.Min(inner.Prefab.GetMaxStackSize(ioInv), nestedIo.MaxCount);
                                    items.Add(new ItemSnapshot(
                                        XeItemVariantHelper.BuildItemKey(inner, out _),
                                        GetSafeConditionPercentage(inner),
                                        Math.Max(1, innerMaxStack)));
                                }
                            }

                            if (nestedIo.CurrentCount > 0 && nestedIo.ItemPrefab != null)
                            {
                                items.Add(new ItemSnapshot(
                                    nestedIo.Key,
                                    nestedIo.ConditionPercentage,
                                    Math.Max(1, nestedIo.ItemPrefab.MaxStackSize),
                                    count: nestedIo.CurrentCount));
                            }
                        }
                        continue;
                    }

                    if (!XeExternalStorageRegistry.CanTransferPhysicallyInTerminal(it))
                    {
                        continue;
                    }
                    int maxStack = Math.Min(it.Prefab.GetMaxStackSize(inv), mc.Container.GetMaxStackSize(slot));
                    var itemKey = XeItemVariantHelper.BuildItemKey(it, out var variantInfo);
                    items.Add(new ItemSnapshot(
                        itemKey,
                        GetSafeConditionPercentage(it),
                        Math.Max(1, maxStack),
                        count: 1,
                        variantItemId: variantInfo.VariantItemId,
                        ammoCount: variantInfo.AmmoCount,
                        ammoCapacity: variantInfo.AmmoCapacity,
                        ammoFillPct: variantInfo.AmmoFillPct,
                        payloadSummary: variantInfo.PayloadSummary));
                }
                if (slotOccupied)
                {
                    usedSlots++;
                }
            }
            }
            finally
            {
                ReturnIntSet(seenInnerSlots);
            }
            mc.HasConditionStorage = hasIo;

            _accounting.UpdateContainer(new ContainerSnapshot(
                mc.ContainerId,
                mc.GridId,
                usedSlots,
                inv.Capacity,
                items));
        }

        private void UpdateRechargingFlag(MountedContainer mc)
        {
            if (mc.HasConditionStorage)
            {
                _dirtyQueue.SetRecharging(mc.ContainerId, true);
                return;
            }

            bool hasRecharging = false;
            var inv = mc.Container.Inventory;
            if (inv != null && (mc.HasPoweredHost || mc.Container.IsActive))
            {
                using var rechargingSnapshot = XeInventorySnapshot.SnapshotAll(inv);
                for (int i = 0; i < rechargingSnapshot.Count; i++)
                {
                    var it = rechargingSnapshot[i];
                    if (it.Removed) { continue; }
                    if (it.Condition < it.MaxCondition)
                    {
                        hasRecharging = true;
                        break;
                    }
                    var pc = it.GetComponent<PowerContainer>();
                    if (pc != null && pc.Charge < pc.Capacity)
                    {
                        hasRecharging = true;
                        break;
                    }
                }
            }

            _dirtyQueue.SetRecharging(mc.ContainerId, hasRecharging);
        }
    }
}
