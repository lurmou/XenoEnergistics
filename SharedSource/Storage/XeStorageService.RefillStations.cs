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
        private void ProcessRefillStationsTick()
        {
            if (_boundNetwork == null) { return; }

            var grids = _boundNetwork.GetAllGrids();
            if (grids.Count == 0) { return; }

            int moved = 0;
            var dirtyCells = new HashSet<MountedCell>();
            EnterMountsScope();
            try
            {
                for (int g = 0; g < grids.Count && moved < MaxRefillStationMovesPerTick; g++)
                {
                    var grid = grids[g];
                    if (!grid.IsOnline) { continue; }

                    var oxygenStations = new List<MountedContainer>();
                    var batteryStations = new List<MountedContainer>();
                    var gloopStations = new List<MountedContainer>();
                    var seenStations = new HashSet<ushort>();

                    void ConsiderStation(ushort containerId)
                    {
                        if (!seenStations.Add(containerId)) { return; }
                        if (!_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { return; }
                        if (mc.Container.Inventory == null) { return; }
                        if (IsContainerSelectedByAnyCharacter(mc.Item)) { return; }
                        if (!IsStationPowered(mc.Item)) { return; }

                        if (IsOxygenRefillStation(mc.Item))
                        {
                            oxygenStations.Add(mc);
                        }
                        if (IsBatteryRechargeStation(mc.Item))
                        {
                            batteryStations.Add(mc);
                        }
                        if (IsGloopRechargeStation(mc.Item))
                        {
                            gloopStations.Add(mc);
                        }
                    }

                    if (_gridLinkedCabinets(grid.GridId) is List<ushort> linkedCabinets)
                    {
                        for (int c = 0; c < linkedCabinets.Count; c++)
                        {
                            ushort cabinetId = linkedCabinets[c];
                            if (!ResolveCabinetHostAndConfig(cabinetId, out _, out var cfg) ||
                                cfg.Role != XeBusRole.Storage ||
                                cfg.AccessMode == XeAccessMode.ReadOnly)
                            {
                                continue;
                            }
                            ConsiderStation(cabinetId);
                        }
                    }

                    if (_debugVirtualContainersByGrid.TryGetValue(grid.GridId, out var virtualContIds))
                    {
                        for (int c = 0; c < virtualContIds.Count; c++)
                        {
                            ConsiderStation(virtualContIds[c]);
                        }
                    }

                    if (oxygenStations.Count > 0 && moved < MaxRefillStationMovesPerTick)
                    {
                        CycleRefillStations(grid.GridId, oxygenStations, RefillableOxygenTag, stationKind: 0, dirtyCells, ref moved);
                    }
                    if (batteryStations.Count > 0 && moved < MaxRefillStationMovesPerTick)
                    {
                        CycleRefillStations(grid.GridId, batteryStations, MobileBatteryTag, stationKind: 1, dirtyCells, ref moved);
                    }
                    if (gloopStations.Count > 0 && moved < MaxRefillStationMovesPerTick)
                    {
                        CycleRefillStations(grid.GridId, gloopStations, RechargeableGloopTag, stationKind: 2, dirtyCells, ref moved);
                    }
                }

                foreach (var dirtyCell in dirtyCells)
                {
                    MarkCellDirtyForSync(dirtyCell);
                }
            }
            finally
            {
                ExitMountsScope();
            }
        }

        private bool GetGridAutoRefillEnabled(ushort gridId)
        {
            var grid = _boundNetwork?.GetGridById(gridId);
            if (grid != null && grid.ControllerId != 0 &&
                Entity.FindEntityByID(grid.ControllerId) is Item ctrlItem &&
                !ctrlItem.Removed &&
                ctrlItem.GetComponent<XeControllerComponent>() is { } ctrl)
            {
                return ctrl.AutoRefillEmpty;
            }
            return true;
        }

        private float GetGridRefillCutoffPct(ushort gridId)
        {
            var grid = _boundNetwork?.GetGridById(gridId);
            int pct = 99;
            if (grid != null && grid.ControllerId != 0 &&
                Entity.FindEntityByID(grid.ControllerId) is Item ctrlItem &&
                !ctrlItem.Removed &&
                ctrlItem.GetComponent<XeControllerComponent>() is { } ctrl)
            {
                pct = ctrl.AutoRefillThresholdPct;
            }
            return Math.Max(0.5f, Math.Clamp(pct, 0, 99));
        }

        private void CycleRefillStations(
            ushort gridId,
            List<MountedContainer> stations,
            Identifier itemTag,
            int stationKind,
            HashSet<MountedCell> dirtyCells,
            ref int moved)
        {
            // xe-physical-only: powered refillers/chargers operate strictly on individual physical tank/battery/gloop entities.
            if (!GetGridAutoRefillEnabled(gridId)) { return; }
            float refillCutoffPct = GetGridRefillCutoffPct(gridId);
            var waiting = new List<(float CondPct, Item? PhysicalItem, MountedCell? CellMc, XeItemKey VirtualKey)>();
            var seenItemIds = new HashSet<ushort>();

            bool MatchesSameStationKind(Item it) => stationKind switch
            {
                0 => IsOxygenRefillStation(it),
                1 => IsBatteryRechargeStation(it),
                2 => IsGloopRechargeStation(it),
                _ => false
            };

            void CollectFromContainer(ushort contId, bool allowLocked = false)
            {
                if (!_mountedContainers.TryGetValue(contId, out var mc) || mc.Item.Removed) { return; }
                bool samePoweredStation = MatchesSameStationKind(mc.Item) && IsStationPowered(mc.Item);
                if (samePoweredStation) { return; }
                if (IsContainerSelectedByAnyCharacter(mc.Item)) { return; }
                if (!XePermissionGuard.CanAccessContainer(mc.Container, null, allowLocked)) { return; }

                var inv = mc.Container.Inventory;
                if (inv == null || inv.IsEmpty()) { return; }

                for (int slot = 0; slot < inv.Capacity; slot++)
                {
                    using var refillSlotSnap = XeInventorySnapshot.SnapshotSlot(inv, slot);
                    for (int rsi = 0; rsi < refillSlotSnap.Count; rsi++)
                    {
                        var it = refillSlotSnap[rsi];
                        if (it.MaxCondition <= 0f || it.ConditionPercentage >= refillCutoffPct) { continue; }
                        if (!it.HasTag(itemTag)) { continue; }
                        if (!XeItemPolicy.CanMoveAutomatedItem(
                                it,
                                _pendingVirtualRemoveIds,
                                respectAiLock: true,
                                isKeyAiLocked: x => IsKeyAiLocked(gridId, XeItemVariantHelper.BuildItemKey(x, out _))))
                        {
                            continue;
                        }
                        if (!seenItemIds.Add(it.ID)) { continue; }
                        waiting.Add((it.ConditionPercentage, it, null, default));
                    }
                }
            }

            if (_gridLinkedCabinets(gridId) is List<ushort> linkedCabinets)
            {
                for (int c = 0; c < linkedCabinets.Count; c++)
                {
                    ushort cabinetId = linkedCabinets[c];
                    if (!ResolveCabinetHostAndConfig(cabinetId, out _, out var cfg) ||
                        cfg.Role != XeBusRole.Storage ||
                        cfg.AccessMode == XeAccessMode.WriteOnly)
                    {
                        continue;
                    }
                    CollectFromContainer(cabinetId, cfg.AllowLockedAutomation);
                }
            }

            if (_debugVirtualContainersByGrid.TryGetValue(gridId, out var virtualContIds))
            {
                for (int c = 0; c < virtualContIds.Count; c++)
                {
                    CollectFromContainer(virtualContIds[c]);
                }
            }

            if (_gridDrives(gridId) is List<ushort> driveIds)
            {
                var cellKeys = new List<XeItemKey>();
                for (int d = 0; d < driveIds.Count; d++)
                {
                    ushort driveId = driveIds[d];
                    var drive = FindDriveComponent(driveId);
                    if (drive == null || drive.AccessMode == XeAccessMode.WriteOnly) { continue; }
                    if (!_driveToCells.TryGetValue(driveId, out var cellIds)) { continue; }

                    for (int c = 0; c < cellIds.Count; c++)
                    {
                        ushort cellId = cellIds[c];
                        if (!_mountedCells.TryGetValue(cellId, out var cellMc) || cellMc.Item.Removed) { continue; }

                        cellMc.Cell.Store.CollectAllKeys(cellKeys);
                        for (int k = 0; k < cellKeys.Count; k++)
                        {
                            var key = cellKeys[k];
                            if (IsKeyAiLocked(gridId, key)) { continue; }
                            if (!ItemPrefab.Prefabs.TryGet(key.Identifier, out var prefab) || prefab == null || prefab.Health <= 0f) { continue; }
                            if (!prefab.Tags.Contains(itemTag)) { continue; }

                            var buckets = cellMc.Cell.Store.PeekExtractOrder(key);
                            for (int bk = 0; bk < buckets.Count; bk++)
                            {
                                var (condPct, bucketCount) = buckets[bk];
                                if (condPct >= refillCutoffPct) { continue; }
                                int take = Math.Min(bucketCount, MaxRefillStationMovesPerTick);
                                for (int t = 0; t < take; t++)
                                {
                                    waiting.Add((condPct, null, cellMc, key));
                                }
                            }
                        }
                    }
                }
            }

            if (waiting.Count == 0) { return; }

            waiting.Sort(static (a, b) => a.CondPct.CompareTo(b.CondPct));
            var consumed = new bool[waiting.Count];

            for (int s = 0; s < stations.Count && moved < MaxRefillStationMovesPerTick; s++)
            {
                var stationMc = stations[s];
                var destInv = stationMc.Container.Inventory;
                if (destInv == null) { continue; }

                bool CanAnyCandidateFitNow()
                {
                    int freeSlotsNow = CountEmptySlots(destInv);
                    for (int wi = 0; wi < waiting.Count; wi++)
                    {
                        if (consumed[wi]) { continue; }
                        var cand = waiting[wi];
                        if (cand.PhysicalItem is { } srcItem)
                        {
                            if (srcItem.Removed) { continue; }
                            if (stationMc.Container.CanBeContained(srcItem) && destInv.FindAllowedSlot(srcItem) >= 0)
                            {
                                return true;
                            }
                        }
                        else if (cand.CellMc != null &&
                                 ItemPrefab.Prefabs.TryGet(cand.VirtualKey.Identifier, out var prefab) &&
                                 prefab != null)
                        {
                            float? spawnCond = prefab.Health > 0f ? prefab.Health * (cand.CondPct / 100f) : null;
                            if (freeSlotsNow > 0 && destInv.HowManyCanBePut(prefab, spawnCond) > 0)
                            {
                                return true;
                            }
                        }
                    }
                    return false;
                }

                // Evict one already-full item matching this station's tag if no waiting item can currently fit
                // (covers both full stations and multi-slot stations like descendantchargingdock where battery slots are full while gloop slot is empty).
                if (!CanAnyCandidateFitNow())
                {
                    Item? fullItem = null;
                    using var evictSnap = XeInventorySnapshot.SnapshotAll(destInv);
                    for (int ei = 0; ei < evictSnap.Count; ei++)
                    {
                        var it = evictSnap[ei];
                        if (it.HasTag(itemTag) && it.MaxCondition > 0f && it.ConditionPercentage >= 99.9f &&
                            XeItemPolicy.CanMoveAutomatedItem(
                                it,
                                _pendingVirtualRemoveIds,
                                respectAiLock: true,
                                isKeyAiLocked: x => IsKeyAiLocked(gridId, XeItemVariantHelper.BuildItemKey(x, out _))))
                        {
                            fullItem = it;
                            break;
                        }
                    }

                    if (fullItem != null &&
                        TryInsertItemIntoGrid(gridId, fullItem, actor: null, excludeContainerId: stationMc.ContainerId, out _, excludeRefillStations: true))
                    {
                        moved++;
                        if (moved >= MaxRefillStationMovesPerTick) { break; }
                    }
                }

                int freeSlotsRemaining = CountEmptySlots(destInv);
                if (freeSlotsRemaining <= 0 || destInv.IsFull(takeStacksIntoAccount: true)) { continue; }

                for (int wi = 0; wi < waiting.Count && moved < MaxRefillStationMovesPerTick && freeSlotsRemaining > 0 && !destInv.IsFull(takeStacksIntoAccount: true); wi++)
                {
                    if (consumed[wi]) { continue; }
                    var cand = waiting[wi];
                    if (cand.PhysicalItem is { } srcItem)
                    {
                        if (srcItem.Removed) { consumed[wi] = true; continue; }
                        if (!stationMc.Container.CanBeContained(srcItem)) { continue; }
                        if (destInv.FindAllowedSlot(srcItem) < 0) { continue; }

                        var srcInv = srcItem.ParentInventory;
                        if (destInv.TryPutItem(srcItem, user: null, allowedSlots: null, createNetworkEvent: true))
                        {
                            consumed[wi] = true;
                            SyncSourceInventoryInMp(srcInv, destInv);
                            freeSlotsRemaining = CountEmptySlots(destInv);
                            moved++;
                        }
                    }
                    else if (cand.CellMc is { } cellMc)
                    {
                        if (Entity.Spawner == null ||
                            !ItemPrefab.Prefabs.TryGet(cand.VirtualKey.Identifier, out var prefab) ||
                            prefab == null)
                        {
                            consumed[wi] = true;
                            continue;
                        }

                        float actualPct = cand.CondPct;
                        float? spawnCond = prefab.Health > 0f ? prefab.Health * (actualPct / 100f) : null;
                        if (destInv.HowManyCanBePut(prefab, spawnCond) <= 0) { continue; }
                        if (freeSlotsRemaining <= 0) { continue; }
                        if (!cellMc.Cell.Store.TryExtractBucket(cand.VirtualKey, actualPct)) { consumed[wi] = true; continue; }

                        consumed[wi] = true;
                        freeSlotsRemaining--;
                        dirtyCells.Add(cellMc);
                        moved++;

                        int quality = cand.VirtualKey.Quality;
                        Entity.Spawner.AddItemToSpawnQueue(
                            prefab,
                            destInv,
                            condition: spawnCond,
                            quality: quality,
                            onSpawned: spawned =>
                            {
                                if (spawned != null && !spawned.Removed && spawned.MaxCondition > 0f)
                                {
                                    spawned.Condition = MathHelper.Clamp(spawned.MaxCondition * (actualPct / 100f), 0f, spawned.MaxCondition);
                                }
                            },
                            spawnIfInventoryFull: true);
                    }
                }
            }
        }
    }
}
