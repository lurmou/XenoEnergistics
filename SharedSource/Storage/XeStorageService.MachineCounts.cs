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
        public Dictionary<Identifier, int> GetUsableItemCountsByIdentifier(ushort gridId, bool excludeAiLocked = false)
        {
            var counts = new Dictionary<Identifier, int>();
            if (gridId == 0) { return counts; }

            var entries = _accounting.GetAggregatedEntries(gridId);
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (entry.UsableCount <= 0 || entry.Key.Identifier.IsEmpty) { continue; }
                if (excludeAiLocked && IsKeyAiLocked(gridId, entry.Key)) { continue; }
                counts.TryGetValue(entry.Key.Identifier, out int existing);
                counts[entry.Key.Identifier] = existing + entry.UsableCount;
            }
            return counts;
        }

        public Dictionary<Identifier, int> GetTotalItemCountsByIdentifier(ushort gridId, bool excludeAiLocked = false)
        {
            var counts = new Dictionary<Identifier, int>();
            if (gridId == 0) { return counts; }

            var entries = _accounting.GetAggregatedEntries(gridId);
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (entry.TotalCount <= 0 || entry.Key.Identifier.IsEmpty) { continue; }
                if (excludeAiLocked && IsKeyAiLocked(gridId, entry.Key)) { continue; }
                counts.TryGetValue(entry.Key.Identifier, out int existing);
                counts[entry.Key.Identifier] = existing + entry.TotalCount;
            }
            return counts;
        }

        public int CountItemsMatchingCondition(ushort gridId, Identifier identifier, float minCondition, float maxCondition, bool excludeAiLocked = false)
        {
            if (gridId == 0 || identifier.IsEmpty || minCondition > maxCondition) { return 0; }

            float minPct = Math.Clamp(minCondition * 100f, 0f, 100f);
            float maxPct = Math.Clamp(maxCondition * 100f, 0f, 100f);

            EnsureNetworkBound();
            EnterMountsScope();
            try
            {
                var grid = _boundNetwork?.GetGridById(gridId);
                if (grid == null || !grid.IsOnline)
                {
                    return 0;
                }

                int total = 0;
                var countedPhysicalIds = new HashSet<ushort>();
                var linkedCabinets = _gridLinkedCabinets(gridId);
                if (linkedCabinets != null)
                {
                    for (int c = 0; c < linkedCabinets.Count; c++)
                    {
                        ushort containerId = linkedCabinets[c];
                        if (!ResolveCabinetHostAndConfig(containerId, out _, out var cfg) ||
                            cfg.Role == XeBusRole.BufferIn ||
                            cfg.AccessMode == XeAccessMode.WriteOnly)
                        {
                            continue;
                        }
                        if (_pendingUnmountContainerIds.Contains(containerId) || !_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { continue; }
                        if (!XePermissionGuard.CanAccessContainer(mc.Container, null, cfg.AllowLockedAutomation)) { continue; }
                        var inv = mc.Container.Inventory;
                        if (inv == null) { continue; }

                        total += CountMatchingPhysicalItemsInInventory(inv, identifier, minPct, maxPct, countedPhysicalIds, gridId, excludeAiLocked);
                    }
                }

                if (_debugVirtualContainersByGrid.TryGetValue(gridId, out var virtualContainers))
                {
                    for (int c = 0; c < virtualContainers.Count; c++)
                    {
                        ushort containerId = virtualContainers[c];
                        if (_pendingUnmountContainerIds.Contains(containerId) || !_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { continue; }
                        var inv = mc.Container.Inventory;
                        if (inv == null) { continue; }

                        total += CountMatchingPhysicalItemsInInventory(inv, identifier, minPct, maxPct, countedPhysicalIds, gridId, excludeAiLocked);
                    }
                }

                var gridDrives = _gridDrives(gridId);
                if (gridDrives != null)
                {
                    var acceptedIds = new[] { identifier };
                    var matchedCellKeys = new List<XeItemKey>();
                    for (int d = 0; d < gridDrives.Count; d++)
                    {
                        ushort driveId = gridDrives[d];
                        var drive = FindDriveComponent(driveId);
                        if (drive == null || drive.AccessMode == XeAccessMode.WriteOnly) { continue; }
                        if (!_driveToCells.TryGetValue(driveId, out var cellIds)) { continue; }

                        for (int c = 0; c < cellIds.Count; c++)
                        {
                            ushort cellId = cellIds[c];
                            if (!_mountedCells.TryGetValue(cellId, out var mc) || mc.Item.Removed) { continue; }

                            mc.Cell.Store.CollectMatchingKeys(acceptedIds, exactQuality: null, matchedCellKeys);
                            for (int k = 0; k < matchedCellKeys.Count; k++)
                            {
                                if (excludeAiLocked && IsKeyAiLocked(gridId, matchedCellKeys[k])) { continue; }
                                var buckets = mc.Cell.Store.PeekExtractOrder(matchedCellKeys[k]);
                                for (int bk = 0; bk < buckets.Count; bk++)
                                {
                                    var (condPct, bucketCount) = buckets[bk];
                                    if (condPct + 0.05f >= minPct && condPct - 0.05f <= maxPct)
                                    {
                                        total += bucketCount;
                                    }
                                }
                                var vaultBuckets = mc.Cell.Store.PeekVaultExtractOrder(matchedCellKeys[k], skipIgnoredByAi: excludeAiLocked);
                                for (int vk = 0; vk < vaultBuckets.Count; vk++)
                                {
                                    var (condPct, subCount) = vaultBuckets[vk];
                                    if (subCount == 0 && condPct + 0.05f >= minPct && condPct - 0.05f <= maxPct)
                                    {
                                        total++;
                                    }
                                }
                            }
                        }
                    }
                }

                return total;
            }
            finally
            {
                ExitMountsScope();
            }
        }

        public Dictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int> CountItemsMatchingConditionsBatch(
            ushort gridId,
            IReadOnlyList<(Identifier Id, float MinCondition, float MaxCondition, int MinCondPermille, int MaxCondPermille)> queries,
            IReadOnlyDictionary<Identifier, int> totalStock,
            bool excludeAiLocked = false)
        {
            var result = new Dictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int>();
            if (gridId == 0 || queries == null || queries.Count == 0 || totalStock == null || totalStock.Count == 0)
            {
                return result;
            }

            Dictionary<Identifier, List<(float MinPct, float MaxPct, (Identifier Id, int MinP, int MaxP) Key)>>? queriesById = null;
            List<Identifier>? activeIds = null;
            for (int i = 0; i < queries.Count; i++)
            {
                var q = queries[i];
                if (q.Id.IsEmpty || !totalStock.TryGetValue(q.Id, out int stockCount) || stockCount <= 0)
                {
                    continue;
                }

                queriesById ??= new Dictionary<Identifier, List<(float, float, (Identifier, int, int))>>();
                if (!queriesById.TryGetValue(q.Id, out var qList))
                {
                    qList = new List<(float, float, (Identifier, int, int))>(1);
                    queriesById[q.Id] = qList;
                    activeIds ??= new List<Identifier>();
                    activeIds.Add(q.Id);
                }

                float minPct = Math.Clamp(q.MinCondition * 100f, 0f, 100f);
                float maxPct = Math.Clamp(q.MaxCondition * 100f, 0f, 100f);
                qList.Add((minPct, maxPct, (q.Id, q.MinCondPermille, q.MaxCondPermille)));
            }

            if (queriesById == null || activeIds == null || activeIds.Count == 0)
            {
                return result;
            }

            EnsureNetworkBound();
            EnterMountsScope();
            try
            {
                var grid = _boundNetwork?.GetGridById(gridId);
                if (grid == null || !grid.IsOnline)
                {
                    return result;
                }

                static void AccumulateBucket(
                    Dictionary<Identifier, List<(float MinPct, float MaxPct, (Identifier Id, int MinP, int MaxP) Key)>> byId,
                    Identifier id,
                    float condPct,
                    int addCount,
                    Dictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int> outTotals)
                {
                    if (addCount <= 0 || !byId.TryGetValue(id, out var list))
                    {
                        return;
                    }

                    for (int i = 0; i < list.Count; i++)
                    {
                        var (minPct, maxPct, key) = list[i];
                        if (condPct + 0.05f >= minPct && condPct - 0.05f <= maxPct)
                        {
                            outTotals[key] = outTotals.TryGetValue(key, out int prev) ? prev + addCount : addCount;
                        }
                    }
                }

                void ScanInventory(
                    Inventory inv,
                    Dictionary<Identifier, List<(float MinPct, float MaxPct, (Identifier Id, int MinP, int MaxP) Key)>> byId,
                    HashSet<ushort> countedIds,
                    Dictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int> outTotals)
                {
                    var extSlots = new List<XeExternalStorageSlot>();
                    var seenInnerSlots = new HashSet<int>();
                    if (inv.Owner is Item ownerItem)
                    {
                        XeExternalStorageRegistry.CollectSlots(ownerItem, extSlots);
                        for (int s = 0; s < extSlots.Count; s++)
                        {
                            var selfIo = extSlots[s];
                            if (selfIo.ItemPrefab != null && selfIo.CurrentCount > 0)
                            {
                                if (excludeAiLocked && IsKeyAiLocked(gridId, selfIo.Key)) { continue; }
                                AccumulateBucket(byId, selfIo.ItemPrefab.Identifier, selfIo.ConditionPercentage, selfIo.CurrentCount, outTotals);
                            }
                        }
                    }

                    for (int slot = 0; slot < inv.Capacity; slot++)
                    {
                        using var slotSnap = XeInventorySnapshot.SnapshotSlot(inv, slot);
                        for (int si = 0; si < slotSnap.Count; si++)
                        {
                            var item = slotSnap[si];
                            if (item.Removed) { continue; }

                            XeExternalStorageRegistry.CollectSlots(item, extSlots);
                            if (extSlots.Count > 0)
                            {
                                seenInnerSlots.Clear();
                                for (int s = 0; s < extSlots.Count; s++)
                                {
                                    var nestedIo = extSlots[s];
                                    if (nestedIo.ItemPrefab != null && byId.ContainsKey(nestedIo.ItemPrefab.Identifier))
                                    {
                                        if (nestedIo.CurrentCount > 0 && !(excludeAiLocked && IsKeyAiLocked(gridId, nestedIo.Key)))
                                        {
                                            AccumulateBucket(byId, nestedIo.ItemPrefab.Identifier, nestedIo.ConditionPercentage, nestedIo.CurrentCount, outTotals);
                                        }

                                        if (item.OwnInventory is { } ioInv &&
                                            nestedIo.PhysicalSlotIndex >= 0 &&
                                            nestedIo.PhysicalSlotIndex < ioInv.Capacity &&
                                            seenInnerSlots.Add(nestedIo.PhysicalSlotIndex))
                                        {
                                            using var innerSnap = XeInventorySnapshot.SnapshotSlot(ioInv, nestedIo.PhysicalSlotIndex);
                                            for (int ii = 0; ii < innerSnap.Count; ii++)
                                            {
                                                var inner = innerSnap[ii];
                                                if (inner.Removed || !byId.ContainsKey(inner.Prefab.Identifier)) { continue; }
                                                if (!IsSafeForMachineConsumption(inner)) { continue; }
                                                if (excludeAiLocked && IsKeyAiLocked(gridId, XeItemVariantHelper.BuildItemKey(inner, out _))) { continue; }
                                                if (countedIds.Add(inner.ID))
                                                {
                                                    AccumulateBucket(byId, inner.Prefab.Identifier, GetSafeConditionPercentage(inner), 1, outTotals);
                                                }
                                            }
                                        }
                                    }
                                }
                                continue;
                            }

                            if (!byId.ContainsKey(item.Prefab.Identifier) || !IsSafeForMachineConsumption(item)) { continue; }
                            if (excludeAiLocked && IsKeyAiLocked(gridId, XeItemVariantHelper.BuildItemKey(item, out _))) { continue; }
                            if (countedIds.Add(item.ID))
                            {
                                AccumulateBucket(byId, item.Prefab.Identifier, GetSafeConditionPercentage(item), 1, outTotals);
                            }
                        }
                    }
                }

                var countedPhysicalIds = new HashSet<ushort>();
                var linkedCabinets = _gridLinkedCabinets(gridId);
                if (linkedCabinets != null)
                {
                    for (int c = 0; c < linkedCabinets.Count; c++)
                    {
                        ushort containerId = linkedCabinets[c];
                        if (!ResolveCabinetHostAndConfig(containerId, out _, out var cfg) ||
                            cfg.Role == XeBusRole.BufferIn ||
                            cfg.AccessMode == XeAccessMode.WriteOnly)
                        {
                            continue;
                        }
                        if (_pendingUnmountContainerIds.Contains(containerId) || !_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { continue; }
                        if (!XePermissionGuard.CanAccessContainer(mc.Container, null, cfg.AllowLockedAutomation)) { continue; }
                        var inv = mc.Container.Inventory;
                        if (inv == null) { continue; }

                        ScanInventory(inv, queriesById, countedPhysicalIds, result);
                    }
                }

                if (_debugVirtualContainersByGrid.TryGetValue(gridId, out var virtualContainers))
                {
                    for (int c = 0; c < virtualContainers.Count; c++)
                    {
                        ushort containerId = virtualContainers[c];
                        if (_pendingUnmountContainerIds.Contains(containerId) || !_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { continue; }
                        var inv = mc.Container.Inventory;
                        if (inv == null) { continue; }

                        ScanInventory(inv, queriesById, countedPhysicalIds, result);
                    }
                }

                var gridDrives = _gridDrives(gridId);
                if (gridDrives != null)
                {
                    var matchedCellKeys = new List<XeItemKey>();
                    for (int d = 0; d < gridDrives.Count; d++)
                    {
                        ushort driveId = gridDrives[d];
                        var drive = FindDriveComponent(driveId);
                        if (drive == null || drive.AccessMode == XeAccessMode.WriteOnly) { continue; }
                        if (!_driveToCells.TryGetValue(driveId, out var cellIds)) { continue; }

                        for (int c = 0; c < cellIds.Count; c++)
                        {
                            ushort cellId = cellIds[c];
                            if (!_mountedCells.TryGetValue(cellId, out var mc) || mc.Item.Removed) { continue; }

                            mc.Cell.Store.CollectMatchingKeys(activeIds, exactQuality: null, matchedCellKeys);
                            for (int k = 0; k < matchedCellKeys.Count; k++)
                            {
                                var key = matchedCellKeys[k];
                                if (excludeAiLocked && IsKeyAiLocked(gridId, key)) { continue; }
                                var buckets = mc.Cell.Store.PeekExtractOrder(key);
                                for (int bk = 0; bk < buckets.Count; bk++)
                                {
                                    var (condPct, bucketCount) = buckets[bk];
                                    AccumulateBucket(queriesById, key.Identifier, condPct, bucketCount, result);
                                }
                                var vaultBuckets = mc.Cell.Store.PeekVaultExtractOrder(key, skipIgnoredByAi: excludeAiLocked);
                                for (int vk = 0; vk < vaultBuckets.Count; vk++)
                                {
                                    var (condPct, subCount) = vaultBuckets[vk];
                                    if (subCount == 0)
                                    {
                                        AccumulateBucket(queriesById, key.Identifier, condPct, 1, result);
                                    }
                                }
                            }
                        }
                    }
                }

                return result;
            }
            finally
            {
                ExitMountsScope();
            }
        }

        private int CountMatchingPhysicalItemsInInventory(
            Inventory inv,
            Identifier identifier,
            float minPct,
            float maxPct,
            HashSet<ushort> countedPhysicalIds,
            ushort gridId,
            bool excludeAiLocked)
        {
            int count = 0;
            var extSlots = new List<XeExternalStorageSlot>();
            var seenInnerSlots = new HashSet<int>();
            if (inv.Owner is Item ownerItem)
            {
                XeExternalStorageRegistry.CollectSlots(ownerItem, extSlots);
                for (int s = 0; s < extSlots.Count; s++)
                {
                    var selfIo = extSlots[s];
                    if (selfIo.ItemPrefab != null &&
                        selfIo.ItemPrefab.Identifier == identifier &&
                        selfIo.CurrentCount > 0 &&
                        selfIo.ConditionPercentage + 0.05f >= minPct &&
                        selfIo.ConditionPercentage - 0.05f <= maxPct)
                    {
                        if (excludeAiLocked && IsKeyAiLocked(gridId, selfIo.Key)) { continue; }
                        count += selfIo.CurrentCount;
                    }
                }
            }

            for (int slot = 0; slot < inv.Capacity; slot++)
            {
                using var slotSnap2 = XeInventorySnapshot.SnapshotSlot(inv, slot);
                for (int si = 0; si < slotSnap2.Count; si++)
                {
                    var item = slotSnap2[si];
                    if (item.Removed) { continue; }

                    XeExternalStorageRegistry.CollectSlots(item, extSlots);
                    if (extSlots.Count > 0)
                    {
                        seenInnerSlots.Clear();
                        for (int s = 0; s < extSlots.Count; s++)
                        {
                            var nestedIo = extSlots[s];
                            if (nestedIo.ItemPrefab != null && nestedIo.ItemPrefab.Identifier == identifier)
                            {
                                if (nestedIo.CurrentCount > 0 &&
                                    nestedIo.ConditionPercentage + 0.05f >= minPct &&
                                    nestedIo.ConditionPercentage - 0.05f <= maxPct &&
                                    !(excludeAiLocked && IsKeyAiLocked(gridId, nestedIo.Key)))
                                {
                                    count += nestedIo.CurrentCount;
                                }

                                if (item.OwnInventory is { } ioInv &&
                                    nestedIo.PhysicalSlotIndex >= 0 &&
                                    nestedIo.PhysicalSlotIndex < ioInv.Capacity &&
                                    seenInnerSlots.Add(nestedIo.PhysicalSlotIndex))
                                {
                                    using var innerSnap2 = XeInventorySnapshot.SnapshotSlot(ioInv, nestedIo.PhysicalSlotIndex);
                                    for (int ii = 0; ii < innerSnap2.Count; ii++)
                                    {
                                        var inner = innerSnap2[ii];
                                        if (inner.Removed || inner.Prefab.Identifier != identifier) { continue; }
                                        if (!IsSafeForMachineConsumption(inner)) { continue; }
                                        if (excludeAiLocked && IsKeyAiLocked(gridId, XeItemVariantHelper.BuildItemKey(inner, out _))) { continue; }
                                        float innerPct = GetSafeConditionPercentage(inner);
                                        if (innerPct + 0.05f < minPct || innerPct - 0.05f > maxPct) { continue; }
                                        if (countedPhysicalIds.Add(inner.ID))
                                        {
                                            count++;
                                        }
                                    }
                                }
                            }
                        }
                        continue;
                    }

                    if (item.Prefab.Identifier != identifier) { continue; }
                    if (!IsSafeForMachineConsumption(item)) { continue; }
                    if (excludeAiLocked && IsKeyAiLocked(gridId, XeItemVariantHelper.BuildItemKey(item, out _))) { continue; }

                    float condPct = GetSafeConditionPercentage(item);
                    if (condPct + 0.05f < minPct || condPct - 0.05f > maxPct) { continue; }
                    if (countedPhysicalIds.Add(item.ID))
                    {
                        count++;
                    }
                }
            }
            return count;
        }

        public int GetSafeDeconstructableCount(ushort gridId, XeItemKey key)
        {
            // xe-physical-only: auto-deconstruct safety count inspects real physical items plus L1/empty-L2 cell stock.
            if (gridId == 0 || key.Identifier.IsEmpty) { return 0; }
            if (IsKeyAiLocked(gridId, key)) { return 0; }

            int total = 0;
            var extSlots = new List<XeExternalStorageSlot>();
            foreach (var mc in _mountedContainers.Values)
            {
                if (mc.GridId != gridId || !mc.AccountedInTerminal || mc.Item.Removed) { continue; }
                bool allowLocked = ResolveCabinetHostAndConfig(mc.ContainerId, out _, out var mcCfg) && mcCfg.AllowLockedAutomation;
                if (!XePermissionGuard.CanAccessContainer(mc.Container, null, allowLocked)) { continue; }
                var inv = mc.Container.Inventory;
                if (inv != null && !inv.IsEmpty())
                {
                    using var deconSnap = XeInventorySnapshot.SnapshotAll(inv);
                    for (int di = 0; di < deconSnap.Count; di++)
                    {
                        var it = deconSnap[di];
                        if (it.Removed) { continue; }
                        extSlots.Clear();
                        XeExternalStorageRegistry.CollectSlots(it, extSlots);
                        if (extSlots.Count > 0)
                        {
                            var seenInner = new HashSet<int>();
                            for (int s = 0; s < extSlots.Count; s++)
                            {
                                var nested = extSlots[s];
                                if (nested.CurrentCount > 0 && nested.IsValid && nested.Key == key &&
                                    nested.HostItem != null && !nested.HostItem.Removed && !nested.HostItem.IsInRemoveQueue &&
                                    !IsKeyAiLocked(gridId, nested.Key))
                                {
                                    total += nested.CurrentCount;
                                }
                                if (it.OwnInventory is { } ioInv &&
                                    nested.PhysicalSlotIndex >= 0 &&
                                    nested.PhysicalSlotIndex < ioInv.Capacity &&
                                    seenInner.Add(nested.PhysicalSlotIndex))
                                {
                                    using var innerSnap = XeInventorySnapshot.SnapshotSlot(ioInv, nested.PhysicalSlotIndex);
                                    for (int ii = 0; ii < innerSnap.Count; ii++)
                                    {
                                        var inner = innerSnap[ii];
                                        if (!inner.Removed &&
                                            inner.Prefab.Identifier == key.Identifier &&
                                            inner.Quality == key.Quality &&
                                            IsSafeForMachineConsumption(inner) &&
                                            XeItemVariantHelper.BuildItemKey(inner, out _) == key)
                                        {
                                            total++;
                                        }
                                    }
                                }
                            }
                            continue;
                        }
                        if (!XeExternalStorageRegistry.CanTransferPhysicallyInTerminal(it)) { continue; }
                        if (it.Prefab.Identifier == key.Identifier &&
                            it.Quality == key.Quality &&
                            IsSafeForMachineConsumption(it) &&
                            XeItemVariantHelper.BuildItemKey(it, out _) == key)
                        {
                            total++;
                        }
                    }
                }

                extSlots.Clear();
                XeExternalStorageRegistry.CollectSlots(mc.Item, extSlots);
                for (int s = 0; s < extSlots.Count; s++)
                {
                    var slot = extSlots[s];
                    if (slot.CurrentCount <= 0 || !slot.IsValid || slot.Key != key) { continue; }
                    if (slot.HostItem == null || slot.HostItem.Removed || slot.HostItem.IsInRemoveQueue) { continue; }
                    if (IsKeyAiLocked(gridId, slot.Key)) { continue; }
                    total += slot.CurrentCount;
                }
            }

            foreach (var cellMc in _mountedCells.Values)
            {
                if (cellMc.GridId != gridId || !cellMc.AccountedInTerminal || cellMc.Item.Removed) { continue; }
                total += cellMc.Cell.Store.PeekL1AvailableCount(key);
                total += cellMc.Cell.Store.PeekSafeEmptyVaultCount(key);
            }

            return total;
        }

        public string? LastPullFailureReason { get; private set; }
    }
}
