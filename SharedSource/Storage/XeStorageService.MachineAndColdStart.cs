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
                        if (!XeDebugMode.Enabled && !mc.Container.HasRequiredItems(null, addMessage: false)) { continue; }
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
                        if (!XeDebugMode.Enabled && !mc.Container.HasRequiredItems(null, addMessage: false)) { continue; }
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
                if (!XeDebugMode.Enabled && !mc.Container.HasRequiredItems(null, addMessage: false)) { continue; }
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

        public bool TryPullItemsForMachine(
            ushort gridId,
            IReadOnlyList<XeMachinePullRequest> requests,
            Inventory targetInventory,
            out int immediateMoved,
            out int pendingVirtualSpawns,
            Func<bool>? isStillValid = null,
            Character? actor = null,
            bool respectAiLock = true)
        {
            immediateMoved = 0;
            pendingVirtualSpawns = 0;
            LastPullFailureReason = null;

            if (gridId == 0 || requests == null || requests.Count == 0 || targetInventory == null)
            {
                LastPullFailureReason = $"invalid args (gridId={gridId}, reqCount={requests?.Count ?? -1}, targetInvNull={targetInventory == null})";
                return false;
            }

            if (_inTransferOp)
            {
                LastPullFailureReason = "re-entrant storage transfer blocked";
                return false;
            }

            EnsureNetworkBound();
            _inTransferOp = true;
            EnterMountsScope();
            try
            {
                var grid = _boundNetwork?.GetGridById(gridId);
                if (grid == null || !grid.IsOnline)
                {
                    LastPullFailureReason = $"grid #{gridId} offline/missing (status={grid?.Status.ToString() ?? "null"})";
                    return false;
                }

                var reservedPhysicalIds = new HashSet<ushort>();
                var reservedIoCounts = new Dictionary<XeExternalStorageSlotKey, int>();
                var reservedVirtualBuckets = new Dictionary<(ushort CellId, XeItemKey Key, int Cond10), int>();
                var reservedVaultCounts = new Dictionary<(ushort CellId, XeItemKey Key), int>();
                var queuedSpawnCounts = new Dictionary<(Identifier Id, int Quality), int>();
                int simulatedFreeSlots = CountEmptySlots(targetInventory);
                var simulatedStackSpace = new Dictionary<(Identifier Id, int Quality, int Cond10), int>();
                var chosenPicks = new List<(ExtractSource Source, XeItemKey VirtualKey)>();
                var consumedMissionIds = XeMissionBridge.HasActiveMineralMissions ? new HashSet<Identifier>() : null;
                var matchedCellKeys = new List<XeItemKey>();
                var linkedCabinets = _gridLinkedCabinets(gridId);
                var gridDrives = _gridDrives(gridId);
                _debugVirtualContainersByGrid.TryGetValue(gridId, out var virtualContainers);

                for (int r = 0; r < requests.Count; r++)
                {
                    var req = requests[r];
                    if (req == null || req.Amount <= 0 || req.AcceptedIdentifiers.Count == 0)
                    {
                        continue;
                    }

                    float minPct = Math.Clamp(req.MinCondition * 100f, 0f, 100f);
                    float maxPct = Math.Clamp(req.MaxCondition * 100f, 0f, 100f);
                    var candidates = new List<ExtractCandidate<(ExtractSource Source, XeItemKey VirtualKey)>>();
                    int scannedBusConts = 0;
                    int scannedVirtConts = 0;
                    int scannedCells = 0;
                    int diagMatchedId = 0;
                    int diagRejectedUnsafe = 0;
                    int diagRejectedCond = 0;
                    float diagSampleRejectedCond = -1f;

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
                            if (!XeDebugMode.Enabled && !mc.Container.HasRequiredItems(actor, addMessage: false)) { continue; }
                            var inv = mc.Container.Inventory;
                            if (inv == null) { continue; }
                            scannedBusConts++;

                            CollectPhysicalMachinePullCandidates(
                                inv, containerId, containerId, cfg.Priority,
                                req, minPct, maxPct, reservedPhysicalIds, reservedIoCounts, candidates,
                                ref diagMatchedId, ref diagRejectedUnsafe, ref diagRejectedCond, ref diagSampleRejectedCond);
                        }
                    }

                    if (virtualContainers != null)
                    {
                        for (int c = 0; c < virtualContainers.Count; c++)
                        {
                            ushort containerId = virtualContainers[c];
                            if (_pendingUnmountContainerIds.Contains(containerId) || !_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { continue; }
                            var inv = mc.Container.Inventory;
                            if (inv == null) { continue; }
                            scannedVirtConts++;

                            CollectPhysicalMachinePullCandidates(
                                inv, containerId, busId: 0, busPriority: 0,
                                req, minPct, maxPct, reservedPhysicalIds, reservedIoCounts, candidates,
                                ref diagMatchedId, ref diagRejectedUnsafe, ref diagRejectedCond, ref diagSampleRejectedCond);
                        }
                    }

                    if (gridDrives != null)
                    {
                        for (int d = 0; d < gridDrives.Count; d++)
                        {
                            ushort driveId = gridDrives[d];
                            var drive = FindDriveComponent(driveId);
                            if (drive == null || drive.AccessMode == XeAccessMode.WriteOnly) { continue; }
                            if (!_driveToCells.TryGetValue(driveId, out var cellIds)) { continue; }

                            for (int c = 0; c < cellIds.Count; c++)
                            {
                                ushort cellId = cellIds[c];
                                if (_pendingUnmountCellIds.Contains(cellId) || !_mountedCells.TryGetValue(cellId, out var mc) || mc.Item.Removed) { continue; }
                                scannedCells++;

                                mc.Cell.Store.CollectMatchingKeys(req.AcceptedIdentifiers, req.ExactQuality, matchedCellKeys);
                                for (int k = 0; k < matchedCellKeys.Count; k++)
                                {
                                    var key = matchedCellKeys[k];
                                    if (req.ExactVariantKey != null && key.NormalizedVariantKey != req.ExactVariantKey) { continue; }
                                    if (respectAiLock && IsKeyAiLocked(gridId, key)) { continue; }
                                    var buckets = mc.Cell.Store.PeekExtractOrder(key);
                                    int remainingNeed = req.Amount;
                                    for (int bk = 0; bk < buckets.Count && remainingNeed > 0; bk++)
                                    {
                                        var (condPct, bucketCount) = buckets[bk];
                                        diagMatchedId += bucketCount;
                                        if (condPct + 0.05f < minPct || condPct - 0.05f > maxPct)
                                        {
                                            diagRejectedCond += bucketCount;
                                            if (diagSampleRejectedCond < 0f) { diagSampleRejectedCond = condPct; }
                                            continue;
                                        }

                                        int cond10 = XeVirtualCellStore.QuantizeCondition(condPct);
                                        var bucketKey = (cellId, key, cond10);
                                        reservedVirtualBuckets.TryGetValue(bucketKey, out int reserved);
                                        int available = Math.Max(0, bucketCount - reserved);
                                        int take = Math.Min(remainingNeed, available);
                                        for (int t = 0; t < take; t++)
                                        {
                                            candidates.Add(new ExtractCandidate<(ExtractSource, XeItemKey)>(
                                                (new ExtractSource(mc, condPct), key),
                                                drive.Priority,
                                                driveId,
                                                cellId,
                                                slotIndex: 0,
                                                itemId: cellId,
                                                conditionPercentage: condPct));
                                        }
                                        remainingNeed -= take;
                                    }

                                    // Safe empty L2 Vault items (SubItemCount == 0 && !IsIgnoredByAi), e.g., empty diving masks/suits in ArmoryCell
                                    if (remainingNeed > 0)
                                    {
                                        var vaultList = mc.Cell.Store.PeekVaultExtractOrder(key, skipIgnoredByAi: respectAiLock);
                                        int vaultReservedKey = reservedVaultCounts.TryGetValue((cellId, key), out int vr) ? vr : 0;
                                        int vaultSkipped = 0;
                                        for (int vk = 0; vk < vaultList.Count && remainingNeed > 0; vk++)
                                        {
                                            var (condPct, subCount) = vaultList[vk];
                                            if (subCount != 0) { continue; }
                                            if (vaultSkipped < vaultReservedKey)
                                            {
                                                vaultSkipped++;
                                                continue;
                                            }
                                            diagMatchedId++;
                                            if (condPct + 0.05f < minPct || condPct - 0.05f > maxPct)
                                            {
                                                diagRejectedCond++;
                                                if (diagSampleRejectedCond < 0f) { diagSampleRejectedCond = condPct; }
                                                continue;
                                            }

                                            candidates.Add(new ExtractCandidate<(ExtractSource, XeItemKey)>(
                                                (new ExtractSource(mc, condPct, isVaultRecord: true), key),
                                                drive.Priority,
                                                driveId,
                                                cellId,
                                                slotIndex: 0,
                                                itemId: cellId,
                                                conditionPercentage: condPct));
                                            remainingNeed--;
                                        }
                                    }
                                }
                            }
                        }
                    }

                    var ordered = SmartItemPicker.OrderExtractCandidates(candidates);
                    if (ordered.Count > 1 && (req.AcceptedIdentifiers.Count > 1 || req.PreferLowestCondition))
                    {
                        var preferredId = req.PreferredIdentifier;
                        bool multiId = req.AcceptedIdentifiers.Count > 1;
                        bool preferLowestCond = req.PreferLowestCondition;
                        var ranked = new List<(int OrigIdx, int PrefRank, int PriceRank, float CondPct, ExtractCandidate<(ExtractSource Source, XeItemKey VirtualKey)> Cand)>(ordered.Count);
                        for (int oi = 0; oi < ordered.Count; oi++)
                        {
                            var cand = ordered[oi];
                            Identifier id = cand.Item.Source.PhysicalItem?.Prefab.Identifier ?? cand.Item.VirtualKey.Identifier;
                            int prefRank = (!preferredId.IsEmpty && id == preferredId) ? 0 : 1;
                            int priceRank = 0;
                            if (multiId)
                            {
                                priceRank = (ItemPrefab.Prefabs.TryGet(id, out var pf) && pf?.DefaultPrice != null)
                                    ? pf.DefaultPrice.Price
                                    : int.MaxValue;
                            }
                            ranked.Add((oi, prefRank, priceRank, cand.ConditionPercentage, cand));
                        }
                        ranked.Sort((a, b) =>
                        {
                            int p = a.PrefRank.CompareTo(b.PrefRank);
                            if (p != 0) { return p; }
                            if (multiId)
                            {
                                int pr = a.PriceRank.CompareTo(b.PriceRank);
                                if (pr != 0) { return pr; }
                            }
                            if (preferLowestCond)
                            {
                                int cc = a.CondPct.CompareTo(b.CondPct);
                                if (cc != 0) { return cc; }
                            }
                            return a.OrigIdx.CompareTo(b.OrigIdx);
                        });
                        var reordered = new List<ExtractCandidate<(ExtractSource Source, XeItemKey VirtualKey)>>(ranked.Count);
                        for (int oi = 0; oi < ranked.Count; oi++)
                        {
                            reordered.Add(ranked[oi].Cand);
                        }
                        ordered = reordered;
                    }
                    int pulledForReq = 0;
                    int diagRejectedCanBePut = 0;
                    int diagRejectedHowMany = 0;
                    int diagRejectedReserve = 0;
                    for (int i = 0; i < ordered.Count && pulledForReq < req.Amount; i++)
                    {
                        var cand = ordered[i].Item;
                        if (cand.Source.PhysicalItem is { } phys)
                        {
                            if (phys.Removed || phys.IsInRemoveQueue || _pendingVirtualRemoveIds.Contains(phys.ID) || reservedPhysicalIds.Contains(phys.ID)) { continue; }
                            if (respectAiLock && IsKeyAiLocked(gridId, XeItemVariantHelper.BuildItemKey(phys, out _))) { continue; }
                            if (!targetInventory.CanBePut(phys))
                            {
                                diagRejectedCanBePut++;
                                continue;
                            }
                            int cond10 = XeVirtualCellStore.QuantizeCondition(GetSafeConditionPercentage(phys));
                            if (!TryReserveTargetSlot(targetInventory, phys.Prefab, phys.Quality, cond10, ref simulatedFreeSlots, simulatedStackSpace))
                            {
                                diagRejectedReserve++;
                                continue;
                            }
                            reservedPhysicalIds.Add(phys.ID);
                            chosenPicks.Add(cand);
                            pulledForReq++;
                        }
                        else if (cand.Source.HasExternalSlot)
                        {
                            var extSlot = cand.Source.ExternalSlot;
                            if (!extSlot.IsValid || extSlot.HostItem.IsInRemoveQueue || (respectAiLock && IsKeyAiLocked(gridId, cand.VirtualKey))) { continue; }
                            if (!ItemPrefab.Prefabs.TryGet(cand.VirtualKey.Identifier, out var prefab) || prefab == null) { continue; }
                            float? checkCond = prefab.Health > 0f ? prefab.Health * (cand.Source.ConditionPercentage / 100f) : null;
                            var spawnKey = (cand.VirtualKey.Identifier, cand.VirtualKey.Quality);
                            queuedSpawnCounts.TryGetValue(spawnKey, out int alreadyQueued);
                            if (targetInventory.HowManyCanBePut(prefab, checkCond) - alreadyQueued <= 0)
                            {
                                diagRejectedHowMany++;
                                continue;
                            }

                            int cond10 = XeVirtualCellStore.QuantizeCondition(cand.Source.ConditionPercentage);
                            if (!TryReserveTargetSlot(targetInventory, prefab, cand.VirtualKey.Quality, cond10, ref simulatedFreeSlots, simulatedStackSpace))
                            {
                                diagRejectedReserve++;
                                continue;
                            }

                            var slotKey = extSlot.SlotKey;
                            reservedIoCounts[slotKey] = reservedIoCounts.TryGetValue(slotKey, out int ioRes) ? ioRes + 1 : 1;
                            queuedSpawnCounts[spawnKey] = alreadyQueued + 1;
                            chosenPicks.Add(cand);
                            pulledForReq++;
                        }
                        else if (cand.Source.VirtualCell is { } vaultCellMc && cand.Source.IsVaultRecord)
                        {
                            if (!ItemPrefab.Prefabs.TryGet(cand.VirtualKey.Identifier, out var prefab) || prefab == null) { continue; }
                            float? checkCond = prefab.Health > 0f ? prefab.Health * (cand.Source.ConditionPercentage / 100f) : null;
                            var spawnKey = (cand.VirtualKey.Identifier, cand.VirtualKey.Quality);
                            queuedSpawnCounts.TryGetValue(spawnKey, out int alreadyQueued);
                            if (targetInventory.HowManyCanBePut(prefab, checkCond) - alreadyQueued <= 0)
                            {
                                diagRejectedHowMany++;
                                continue;
                            }

                            int cond10 = XeVirtualCellStore.QuantizeCondition(cand.Source.ConditionPercentage);
                            if (!TryReserveTargetSlot(targetInventory, prefab, cand.VirtualKey.Quality, cond10, ref simulatedFreeSlots, simulatedStackSpace))
                            {
                                diagRejectedReserve++;
                                continue;
                            }

                            var vKey = (vaultCellMc.CellId, cand.VirtualKey);
                            reservedVaultCounts[vKey] = reservedVaultCounts.TryGetValue(vKey, out int vRes) ? vRes + 1 : 1;
                            queuedSpawnCounts[spawnKey] = alreadyQueued + 1;
                            chosenPicks.Add(cand);
                            pulledForReq++;
                        }
                        else if (cand.Source.VirtualCell is { } cellMc)
                        {
                            if (!ItemPrefab.Prefabs.TryGet(cand.VirtualKey.Identifier, out var prefab) || prefab == null) { continue; }
                            float? checkCond = prefab.Health > 0f ? prefab.Health * (cand.Source.ConditionPercentage / 100f) : null;
                            var spawnKey = (cand.VirtualKey.Identifier, cand.VirtualKey.Quality);
                            queuedSpawnCounts.TryGetValue(spawnKey, out int alreadyQueued);
                            if (targetInventory.HowManyCanBePut(prefab, checkCond) - alreadyQueued <= 0)
                            {
                                diagRejectedHowMany++;
                                continue;
                            }

                            int cond10 = XeVirtualCellStore.QuantizeCondition(cand.Source.ConditionPercentage);
                            if (!TryReserveTargetSlot(targetInventory, prefab, cand.VirtualKey.Quality, cond10, ref simulatedFreeSlots, simulatedStackSpace))
                            {
                                diagRejectedReserve++;
                                continue;
                            }

                            var bucketKey = (cellMc.CellId, cand.VirtualKey, cond10);
                            reservedVirtualBuckets[bucketKey] = reservedVirtualBuckets.TryGetValue(bucketKey, out int resCnt) ? resCnt + 1 : 1;
                            queuedSpawnCounts[spawnKey] = alreadyQueued + 1;
                            chosenPicks.Add(cand);
                            pulledForReq++;
                        }
                    }

                    if (pulledForReq < req.Amount)
                    {
                        string reqId = req.AcceptedIdentifiers[0].Value;
                        int trueFree = CountEmptySlots(targetInventory);
                        string invInfo = targetInventory is ItemInventory ii && ii.Container != null
                            ? $"cap={targetInventory.Capacity},free={trueFree},locked={targetInventory.Locked},dropAcc={ii.Container.AllowAccessWhenDropped},bodyEn={ii.Container.Item?.body?.Enabled}"
                            : $"cap={targetInventory.Capacity},free={trueFree},locked={targetInventory.Locked}";
                        string sampleStr = diagSampleRejectedCond >= 0f ? $",sampleCond={diagSampleRejectedCond:0.#}%" : string.Empty;
                        LastPullFailureReason =
                            $"req[{r}]={reqId} need={req.Amount} got={pulledForReq} cond=[{minPct:0.#}%..{maxPct:0.#}%] | " +
                            $"scan(busC={scannedBusConts},virtC={scannedVirtConts},cells={scannedCells}) | " +
                            $"matched={diagMatchedId},unsafe={diagRejectedUnsafe},condFail={diagRejectedCond}{sampleStr},cands={ordered.Count} | " +
                            $"canBePutFail={diagRejectedCanBePut},howManyFail={diagRejectedHowMany},reserveFail={diagRejectedReserve} | target({invInfo})";
                        return false;
                    }
                }

                // Phase 2: All requests validated — execute real transfers atomically.
                // Drain ConditionStorage overflow BEFORE extracting physical items from slotIndex.
                var dirtyCells = new HashSet<MountedCell>();
                int tryPutFailed = 0;
                int virtualExtractFailed = 0;
                for (int pass = 0; pass < 2; pass++)
                {
                    bool ioPass = pass == 0;
                    for (int i = 0; i < chosenPicks.Count; i++)
                    {
                        var pick = chosenPicks[i];
                        bool isIo = pick.Source.HasExternalSlot;
                        if (isIo != ioPass) { continue; }

                        if (pick.Source.HasExternalSlot)
                        {
                            if (Entity.Spawner == null ||
                                !ItemPrefab.Prefabs.TryGet(pick.VirtualKey.Identifier, out var prefab) ||
                                prefab == null)
                            {
                                virtualExtractFailed++;
                                continue;
                            }

                            if (!XeExternalStorageRegistry.TryRefreshSlot(pick.Source.ExternalSlot, out var liveIo) ||
                                liveIo.ItemPrefab == null ||
                                liveIo.Key != pick.VirtualKey ||
                                XeExternalStorageRegistry.TryConsume(liveIo, 1) <= 0)
                            {
                                virtualExtractFailed++;
                                continue;
                            }

                            var ioBox = liveIo.HostItem;
                            _dirtyQueue.Enqueue(ioBox.ID);
                            if (ioBox.ParentInventory?.Owner is Item parentCabinet && !parentCabinet.Removed)
                            {
                                _dirtyQueue.Enqueue(parentCabinet.ID);
                            }

                            pendingVirtualSpawns++;
                            float actualPct = liveIo.ConditionPercentage;
                            float? spawnCond = liveIo.ConditionRaw;
                            int quality = pick.VirtualKey.Quality;

                            Entity.Spawner.AddItemToSpawnQueue(
                                prefab,
                                targetInventory,
                                condition: spawnCond,
                                quality: quality,
                                onSpawned: spawned =>
                                {
                                    if (spawned != null && !spawned.Removed && spawned.MaxCondition > 0f)
                                    {
                                        spawned.Condition = MathHelper.Clamp(spawned.MaxCondition * (actualPct / 100f), 0f, spawned.MaxCondition);
                                    }
                                    if (isStillValid != null && !isStillValid() && spawned != null && !spawned.Removed)
                                    {
                                        TryDepositMachineOutput(gridId, spawned, out _);
                                    }
                                },
                                spawnIfInventoryFull: true);
                        }
                        else if (pick.Source.PhysicalItem is { } itemToMove)
                        {
                            if (itemToMove.Removed) { continue; }
                            var sourceInv = itemToMove.ParentInventory;
                            if (targetInventory.TryPutItem(itemToMove, user: null, allowedSlots: null, createNetworkEvent: true))
                            {
                                SyncSourceInventoryInMp(sourceInv, targetInventory);
                                immediateMoved++;
                            }
                            else
                            {
                                tryPutFailed++;
                            }
                        }
                        else if (pick.Source.VirtualCell is { } vaultCellMc && pick.Source.IsVaultRecord)
                        {
                            if (!vaultCellMc.Cell.Store.TryExtractSafeEmptyVault(pick.VirtualKey, out var vaultRecord))
                            {
                                virtualExtractFailed++;
                                continue;
                            }

                            Item? restored = null;
                            try
                            {
                                var targetItem = targetInventory.Owner as Item;
                                restored = XeVaultSerializer.Restore(vaultRecord, targetItem?.Submarine, targetItem?.WorldPosition ?? Vector2.Zero);
                            }
                            catch (System.IO.InvalidDataException ex)
                            {
                                XeLog.InvalidData("Vault machine pull restore", ex);
                                restored = null;
                            }

                            if (restored == null || restored.Removed ||
                                !targetInventory.TryPutItem(restored, user: null, allowedSlots: null, createNetworkEvent: true))
                            {
                                if (!vaultCellMc.Cell.Store.TryInsertVault(vaultRecord))
                                {
                                    XeLog.Error($"Vault machine pull rollback failed (cell={vaultCellMc.CellId}, key={vaultRecord.Key.Identifier}).");
                                }
                                if (restored != null) { RemoveItemTree(restored); }
                                virtualExtractFailed++;
                                continue;
                            }

                            consumedMissionIds?.Add(pick.VirtualKey.Identifier);
                            dirtyCells.Add(vaultCellMc);
                            immediateMoved++;
                        }
                        else if (pick.Source.VirtualCell is { } cellMc)
                        {
                            if (Entity.Spawner == null ||
                                !ItemPrefab.Prefabs.TryGet(pick.VirtualKey.Identifier, out var prefab) ||
                                prefab == null)
                            {
                                virtualExtractFailed++;
                                continue;
                            }

                            if (!cellMc.Cell.Store.TryExtractBucket(pick.VirtualKey, pick.Source.ConditionPercentage))
                            {
                                virtualExtractFailed++;
                                continue;
                            }

                            consumedMissionIds?.Add(pick.VirtualKey.Identifier);

                            dirtyCells.Add(cellMc);
                            pendingVirtualSpawns++;

                            float actualPct = pick.Source.ConditionPercentage;
                            int quality = pick.VirtualKey.Quality;
                            float? spawnCond = prefab.Health > 0f ? prefab.Health * (actualPct / 100f) : null;

                            Entity.Spawner.AddItemToSpawnQueue(
                                prefab,
                                targetInventory,
                                condition: spawnCond,
                                quality: quality,
                                onSpawned: spawned =>
                                {
                                    if (spawned != null && !spawned.Removed && spawned.MaxCondition > 0f)
                                    {
                                        spawned.Condition = MathHelper.Clamp(spawned.MaxCondition * (actualPct / 100f), 0f, spawned.MaxCondition);
                                    }
                                    if (isStillValid != null && !isStillValid() && spawned != null && !spawned.Removed)
                                    {
                                        TryDepositMachineOutput(gridId, spawned, out _);
                                    }
                                },
                                spawnIfInventoryFull: true);
                        }
                    }
                }

                foreach (var dirtyCell in dirtyCells)
                {
                    MarkCellDirtyForSync(dirtyCell);
                }

                if (consumedMissionIds != null && consumedMissionIds.Count > 0)
                {
                    XeMissionBridge.NotifyVirtualItemsConsumedByMachine(consumedMissionIds);
                }

                if (immediateMoved + pendingVirtualSpawns <= 0)
                {
                    LastPullFailureReason = $"phase2 moved 0 items (picks={chosenPicks.Count}, tryPutFailed={tryPutFailed}, virtualExtractFailed={virtualExtractFailed}, locked={targetInventory.Locked})";
                    return false;
                }

                return true;
            }
            finally
            {
                _inTransferOp = false;
                ExitMountsScope();
            }
        }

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

        private static bool TryReserveTargetSlot(
            Inventory targetInventory,
            ItemPrefab prefab,
            int quality,
            int cond10,
            ref int freeSlots,
            Dictionary<(Identifier Id, int Quality, int Cond10), int> stackSpace)
        {
            // xe-physical-only: reserves physical target Inventory slot stack space before spawning.
            int maxStack = Math.Max(1, prefab.GetMaxStackSize(targetInventory));
            if (targetInventory is ItemInventory itemInv && itemInv.Container != null)
            {
                int containerMax = int.MaxValue;
                for (int s = 0; s < targetInventory.Capacity; s++)
                {
                    int slotMax = itemInv.Container.GetMaxStackSize(s);
                    if (slotMax > 0 && slotMax < containerMax) { containerMax = slotMax; }
                }
                if (containerMax != int.MaxValue)
                {
                    maxStack = Math.Min(maxStack, Math.Max(1, containerMax));
                }
            }
            // Vanilla Inventory.CanBePut only stacks full-condition (1000) or empty (0) items; partial-condition items never stack.
            bool canStackCondition = cond10 <= 0 || cond10 >= 1000;
            if (!canStackCondition)
            {
                maxStack = 1;
            }
            var stackKey = (prefab.Identifier, quality, cond10);

            if (maxStack > 1)
            {
                if (stackSpace.TryGetValue(stackKey, out int rem) && rem > 0)
                {
                    stackSpace[stackKey] = rem - 1;
                    return true;
                }

                // Check if an existing partial stack in targetInventory already has space we haven't accounted for yet
                if (!stackSpace.ContainsKey(stackKey))
                {
                    int existingFree = 0;
                    for (int s = 0; s < targetInventory.Capacity; s++)
                    {
                        int slotMax = maxStack;
                        if (targetInventory is ItemInventory slotItemInv && slotItemInv.Container != null)
                        {
                            slotMax = Math.Min(Math.Max(1, prefab.GetMaxStackSize(targetInventory)), Math.Max(1, slotItemInv.Container.GetMaxStackSize(s)));
                        }
                        var itemsAtSlot = targetInventory.GetItemsAt(s);
                        bool hasMatch = false;
                        int slotCount = 0;
                        foreach (var it in itemsAtSlot)
                        {
                            if (it == null || it.Removed) { continue; }
                            slotCount++;
                            if (it.Prefab == prefab &&
                                it.Quality == quality &&
                                XeVirtualCellStore.QuantizeCondition(GetSafeConditionPercentage(it)) == cond10)
                            {
                                hasMatch = true;
                            }
                        }
                        if (hasMatch && slotCount < slotMax)
                        {
                            existingFree += slotMax - slotCount;
                        }
                    }

                    if (existingFree > 0)
                    {
                        stackSpace[stackKey] = existingFree - 1;
                        return true;
                    }
                }
            }

            if (freeSlots <= 0)
            {
                return false;
            }

            freeSlots--;
            if (maxStack > 1)
            {
                stackSpace[stackKey] = maxStack - 1;
            }
            return true;
        }

        private static void CollectPhysicalMachinePullCandidates(
            Inventory inv,
            ushort containerId,
            ushort busId,
            int busPriority,
            XeMachinePullRequest req,
            float minPct,
            float maxPct,
            HashSet<ushort> reservedPhysicalIds,
            Dictionary<XeExternalStorageSlotKey, int> reservedIoCounts,
            List<ExtractCandidate<(ExtractSource Source, XeItemKey VirtualKey)>> candidates,
            ref int diagMatchedId,
            ref int diagRejectedUnsafe,
            ref int diagRejectedCond,
            ref float diagSampleRejectedCond)
        {
            static bool MatchesRequestId(Identifier id, XeMachinePullRequest r)
            {
                for (int a = 0; a < r.AcceptedIdentifiers.Count; a++)
                {
                    if (id == r.AcceptedIdentifiers[a])
                    {
                        return true;
                    }
                }
                return false;
            }

            void TryCollectIoOverflow(
                in XeExternalStorageSlot ioInfo,
                ref int mId,
                ref int rejCond,
                ref float sampleCond)
            {
                if (!ioInfo.IsValid || ioInfo.ItemPrefab == null || ioInfo.CurrentCount <= 0 || Entity.Spawner == null)
                {
                    return;
                }
                if (req.ExactQuality.HasValue && ioInfo.Key.Quality != req.ExactQuality.Value) { return; }
                if (req.ExactVariantKey != null && ioInfo.Key.NormalizedVariantKey != req.ExactVariantKey) { return; }
                if (!MatchesRequestId(ioInfo.Key.Identifier, req)) { return; }

                reservedIoCounts.TryGetValue(ioInfo.SlotKey, out int alreadyReserved);
                int available = Math.Max(0, ioInfo.CurrentCount - alreadyReserved);
                if (available <= 0) { return; }

                mId += available;
                if (ioInfo.ConditionPercentage + 0.05f < minPct || ioInfo.ConditionPercentage - 0.05f > maxPct)
                {
                    rejCond += available;
                    if (sampleCond < 0f) { sampleCond = ioInfo.ConditionPercentage; }
                    return;
                }

                int take = Math.Min(req.Amount, available);
                for (int t = 0; t < take; t++)
                {
                    candidates.Add(new ExtractCandidate<(ExtractSource, XeItemKey)>(
                        (new ExtractSource(in ioInfo), ioInfo.Key),
                        busPriority,
                        busId,
                        containerId,
                        slotIndex: -1,
                        itemId: ioInfo.HostItem.ID,
                        conditionPercentage: ioInfo.ConditionPercentage));
                }
            }

            void TryCollectPhysical(
                Item item,
                int slot,
                ref int mId,
                ref int rejUnsafe,
                ref int rejCond,
                ref float sampleCond)
            {
                if (item == null || item.Removed || item.IsInRemoveQueue || reservedPhysicalIds.Contains(item.ID)) { return; }
                if (req.ExactQuality.HasValue && item.Quality != req.ExactQuality.Value) { return; }
                if (req.ExactVariantKey != null && XeItemVariantHelper.BuildItemKey(item, out _).NormalizedVariantKey != req.ExactVariantKey) { return; }
                if (!MatchesRequestId(item.Prefab.Identifier, req)) { return; }

                mId++;
                if (!IsSafeForMachineConsumption(item))
                {
                    rejUnsafe++;
                    return;
                }

                float condPct = GetSafeConditionPercentage(item);
                if (condPct + 0.05f < minPct || condPct - 0.05f > maxPct)
                {
                    rejCond++;
                    if (sampleCond < 0f) { sampleCond = condPct; }
                    return;
                }

                candidates.Add(new ExtractCandidate<(ExtractSource, XeItemKey)>(
                    (new ExtractSource(item), default),
                    busPriority,
                    busId,
                    containerId,
                    slot,
                    item.ID,
                    condPct));
            }

            var extSlots = new List<XeExternalStorageSlot>();
            var seenInnerSlots = new HashSet<int>();
            if (inv.Owner is Item ownerItem)
            {
                XeExternalStorageRegistry.CollectSlots(ownerItem, extSlots);
                for (int s = 0; s < extSlots.Count; s++)
                {
                    var selfIo = extSlots[s];
                    TryCollectIoOverflow(in selfIo, ref diagMatchedId, ref diagRejectedCond, ref diagSampleRejectedCond);
                }
            }

            for (int slot = 0; slot < inv.Capacity; slot++)
            {
                using var slotSnap3 = XeInventorySnapshot.SnapshotSlot(inv, slot);
                for (int si = 0; si < slotSnap3.Count; si++)
                {
                    var item = slotSnap3[si];
                    if (item.Removed) { continue; }

                    XeExternalStorageRegistry.CollectSlots(item, extSlots);
                    if (extSlots.Count > 0)
                    {
                        seenInnerSlots.Clear();
                        for (int s = 0; s < extSlots.Count; s++)
                        {
                            var nestedIo = extSlots[s];
                            TryCollectIoOverflow(in nestedIo, ref diagMatchedId, ref diagRejectedCond, ref diagSampleRejectedCond);
                            if (item.OwnInventory is { } ioInv &&
                                nestedIo.PhysicalSlotIndex >= 0 &&
                                nestedIo.PhysicalSlotIndex < ioInv.Capacity &&
                                seenInnerSlots.Add(nestedIo.PhysicalSlotIndex))
                            {
                                using var innerSnap3 = XeInventorySnapshot.SnapshotSlot(ioInv, nestedIo.PhysicalSlotIndex);
                                for (int ii = 0; ii < innerSnap3.Count; ii++)
                                {
                                    TryCollectPhysical(innerSnap3[ii], nestedIo.PhysicalSlotIndex, ref diagMatchedId, ref diagRejectedUnsafe, ref diagRejectedCond, ref diagSampleRejectedCond);
                                }
                            }
                        }
                        continue;
                    }

                    if (!XeExternalStorageRegistry.CanTransferPhysicallyInTerminal(item)) { continue; }
                    TryCollectPhysical(item, slot, ref diagMatchedId, ref diagRejectedUnsafe, ref diagRejectedCond, ref diagSampleRejectedCond);
                }
            }
        }

        private static XeCommandResult FailFromCode(XeResultCode code) => code switch
        {
            XeResultCode.Unauthorized => XeCommandResult.Fail(code, "xe.result.unauthorized"),
            XeResultCode.OutOfRange => XeCommandResult.Fail(code, "xe.result.outofrange"),
            XeResultCode.NetworkOffline => XeCommandResult.Fail(code, "xe.result.networkoffline"),
            XeResultCode.NoPower => XeCommandResult.Fail(code, "xe.result.nopower"),
            XeResultCode.NoBandwidth => XeCommandResult.Fail(code, "xe.result.nobandwidth"),
            XeResultCode.ContainerFull => XeCommandResult.Fail(code, "xe.result.containerfull"),
            XeResultCode.ItemNotFound => XeCommandResult.Fail(code, "xe.result.itemnotfound"),
            XeResultCode.AccessDenied => XeCommandResult.Fail(code, "xe.result.accessdenied"),
            XeResultCode.CharacterIncapacitated => XeCommandResult.Fail(code, "xe.result.characterincapacitated"),
            XeResultCode.InvalidTarget => XeCommandResult.Fail(code, "xe.result.invalidtarget"),
            XeResultCode.CellCannotStoreItem => XeCommandResult.Fail(code, "xe.result.cellcannotstoreitem"),
            XeResultCode.NoCompatibleMachine => XeCommandResult.Fail(code, "xe.result.nocompatiblemachine"),
            XeResultCode.MissingIngredients => XeCommandResult.Fail(code, "xe.result.missingingredients"),
            XeResultCode.QueueFull => XeCommandResult.Fail(code, "xe.result.queuefull"),
            XeResultCode.RecipeLocked => XeCommandResult.Fail(code, "xe.result.recipelocked"),
            XeResultCode.NotDeconstructable => XeCommandResult.Fail(code, "xe.result.notdeconstructable"),
            XeResultCode.OutOfWirelessRange => XeCommandResult.Fail(code, "xe.result.outofwirelessrange"),
            XeResultCode.PermissionDenied => XeCommandResult.Fail(code, "xe.result.permissiondenied"),
            XeResultCode.ItemNotEmpty => XeCommandResult.Fail(code, "xe.result.itemnotempty"),
            _ => XeCommandResult.Fail(XeResultCode.NoMatchingBus, "xe.result.nomatchingbus")
        };

        public static bool IsEmergencySurvivalItem(ItemPrefab? prefab)
        {
            if (prefab?.Tags == null) { return false; }
            foreach (var tag in prefab.Tags)
            {
                if (tag == ReactorFuelTag ||
                    tag == MobileBatteryTag ||
                    tag == OxygenSourceTag ||
                    tag == WeldingFuelTag)
                {
                    return true;
                }
            }
            return false;
        }

        private void CollectColdStartNodes(
            Item terminalItem,
            XeGridSnapshot? grid,
            List<ushort> readableCabinetIds,
            List<(ushort DriveId, Barotrauma.Items.Components.XeDriveComponent Drive)> drives)
        {
            var seenCabinets = new HashSet<ushort>();
            var nodes = XenoEnergistics.Network.XeNodeRegistry.GetNodes();
            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                if (node == null || node.Removed || node.ParentInventory != null || node.Submarine != terminalItem.Submarine)
                {
                    continue;
                }

                if (grid != null && _boundNetwork != null)
                {
                    var nodeGrid = _boundNetwork.GetGridForEntity(node.ID);
                    if (nodeGrid != null && nodeGrid.GridId != grid.GridId)
                    {
                        continue;
                    }
                }

                if (node.GetComponent<Barotrauma.Items.Components.XeControllerComponent>() is { } hostCtrl)
                {
                    var linked = _boundNetwork?.GetLinkedContainers(node.ID);
                    if (linked != null)
                    {
                        for (int c = 0; c < linked.Count; c++)
                        {
                            ushort cid = linked[c];
                            var cfg = hostCtrl.GetCabinetConfig(cid);
                            if (cfg.Role != XeBusRole.BufferIn &&
                                cfg.AccessMode != XeAccessMode.WriteOnly &&
                                seenCabinets.Add(cid))
                            {
                                readableCabinetIds.Add(cid);
                            }
                        }
                    }
                }

                if (node.GetComponent<Barotrauma.Items.Components.XeDriveComponent>() is { } drive)
                {
                    if (drive.AccessMode != XeAccessMode.WriteOnly)
                    {
                        drives.Add((node.ID, drive));
                    }
                }
            }
        }

        public IReadOnlyList<XeAggregatedEntry> GetEmergencyColdStartEntries(ushort terminalId)
        {
            EnsureNetworkBound();
            var terminalItem = Entity.FindEntityByID(terminalId) as Item;
            if (terminalItem == null || terminalItem.Removed || terminalItem.Submarine == null)
            {
                return Array.Empty<XeAggregatedEntry>();
            }
            if (terminalItem.GetComponent<Barotrauma.Items.Components.XeTerminalComponent>()?.IsWireless == true)
            {
                return Array.Empty<XeAggregatedEntry>();
            }

            var grid = _boundNetwork?.GetGridForEntity(terminalId);
            var readableCabinets = new List<ushort>();
            var drives = new List<(ushort DriveId, Barotrauma.Items.Components.XeDriveComponent Drive)>();
            CollectColdStartNodes(terminalItem, grid, readableCabinets, drives);

            var aggregated = new Dictionary<XeItemKey, (int Usable, int Degraded, int MaxStack)>();
            var visitedContainers = new HashSet<ushort>();

            static void AddCount(
                Dictionary<XeItemKey, (int Usable, int Degraded, int MaxStack)> map,
                XeItemKey k,
                bool isUsable,
                int count,
                int maxStack)
            {
                if (count <= 0) { return; }
                map.TryGetValue(k, out var cur);
                int maxS = Math.Max(1, Math.Max(cur.MaxStack, maxStack));
                map[k] = isUsable
                    ? (cur.Usable + count, cur.Degraded, maxS)
                    : (cur.Usable, cur.Degraded + count, maxS);
            }

            for (int c = 0; c < readableCabinets.Count; c++)
            {
                ushort cid = readableCabinets[c];
                if (!visitedContainers.Add(cid)) { continue; }
                if (Entity.FindEntityByID(cid) is not Item cItem || cItem.Removed || XeLinkerComponent.IsAutomationMachine(cItem)) { continue; }
                if (cItem.HasTag(DontTakeTag)) { continue; }
                var inv = cItem.GetComponent<ItemContainer>()?.Inventory;
                if (inv == null) { continue; }

                var coldIoSlots = new List<XeExternalStorageSlot>();
                XeExternalStorageRegistry.CollectSlots(cItem, coldIoSlots);
                for (int s = 0; s < coldIoSlots.Count; s++)
                {
                    var selfIo = coldIoSlots[s];
                    if (selfIo.CurrentCount > 0 && selfIo.ItemPrefab != null && IsEmergencySurvivalItem(selfIo.ItemPrefab))
                    {
                        AddCount(aggregated, selfIo.Key, selfIo.ConditionPercentage >= 10f, selfIo.CurrentCount, selfIo.ItemPrefab.MaxStackSize);
                    }
                }

                for (int slot = 0; slot < inv.Capacity; slot++)
                {
                    using var coldSlotSnap = XeInventorySnapshot.SnapshotSlot(inv, slot);
                    for (int ci = 0; ci < coldSlotSnap.Count; ci++)
                    {
                        var candidate = coldSlotSnap[ci];
                        if (candidate.Removed) { continue; }
                        XeExternalStorageRegistry.CollectSlots(candidate, coldIoSlots);
                        if (coldIoSlots.Count > 0)
                        {
                            for (int s = 0; s < coldIoSlots.Count; s++)
                            {
                                var nestedIo = coldIoSlots[s];
                                if (nestedIo.CurrentCount > 0 && nestedIo.ItemPrefab != null && IsEmergencySurvivalItem(nestedIo.ItemPrefab))
                                {
                                    AddCount(aggregated, nestedIo.Key, nestedIo.ConditionPercentage >= 10f, nestedIo.CurrentCount, nestedIo.ItemPrefab.MaxStackSize);
                                }
                            }
                            continue;
                        }
                        if (!IsEmergencySurvivalItem(candidate.Prefab)) { continue; }
                        var key = XeItemVariantHelper.BuildItemKey(candidate, out _);
                        bool usable = GetSafeConditionPercentage(candidate) >= 10f;
                        AddCount(aggregated, key, usable, 1, candidate.Prefab.MaxStackSize);
                    }
                }
            }

            for (int d = 0; d < drives.Count; d++)
            {
                var cellItems = drives[d].Drive.GetPluggedCellItems();
                for (int c = 0; c < cellItems.Count; c++)
                {
                    var cellComp = cellItems[c]?.GetComponent<Barotrauma.Items.Components.XeStorageCellComponent>();
                    if (cellComp == null) { continue; }
                    var snaps = cellComp.Store.BuildItemSnapshots(static id =>
                        ItemPrefab.Prefabs.TryGet(id, out var pf) ? Math.Max(1, pf.MaxStackSize) : 1);
                    for (int s = 0; s < snaps.Count; s++)
                    {
                        var sn = snaps[s];
                        if (!ItemPrefab.Prefabs.TryGet(sn.Key.Identifier, out var pf) || !IsEmergencySurvivalItem(pf))
                        {
                            continue;
                        }
                        AddCount(aggregated, sn.Key, sn.ConditionPercentage >= 10f, sn.Count, sn.MaxStackSize);
                    }
                }
            }

            if (aggregated.Count == 0)
            {
                return Array.Empty<XeAggregatedEntry>();
            }

            var list = new List<XeAggregatedEntry>(aggregated.Count);
            foreach (var kv in aggregated)
            {
                list.Add(new XeAggregatedEntry(kv.Key, kv.Value.Usable, kv.Value.Degraded, kv.Value.MaxStack));
            }
            list.Sort(static (a, b) =>
            {
                int cntCmp = b.TotalCount.CompareTo(a.TotalCount);
                if (cntCmp != 0) { return cntCmp; }
                return string.Compare(a.Key.Identifier.Value, b.Key.Identifier.Value, StringComparison.OrdinalIgnoreCase);
            });
            return list;
        }

        private XeCommandResult ExecuteEmergencyColdStartExtract(
            Character? actor,
            Item terminalItem,
            XeGridSnapshot? grid,
            XeItemKey key)
        {
            // xe-physical-only: unpowered cold-start survival extraction takes only real physical items.
            if (actor == null || actor.Inventory == null)
            {
                return XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated");
            }
            if (!ValidateActorReachAndTeam(actor, terminalItem, out var reachFail))
            {
                return reachFail;
            }
            if (key.Identifier.IsEmpty || !ItemPrefab.Prefabs.TryGet(key.Identifier, out ItemPrefab? prefab) || !IsEmergencySurvivalItem(prefab))
            {
                return XeCommandResult.Fail(XeResultCode.NoPower, "xe.result.nopower");
            }

            var readableCabinets = new List<ushort>();
            var drives = new List<(ushort DriveId, Barotrauma.Items.Components.XeDriveComponent Drive)>();
            CollectColdStartNodes(terminalItem, grid, readableCabinets, drives);

            bool sawLockedMatch = false;
            Item? bestPhysical = null;
            float bestCond = -1f;
            XeExternalStorageSlot bestIoSlot = default;
            float bestIoCond = -1f;
            var visitedContainers = new HashSet<ushort>();
            var coldIoSlots = new List<XeExternalStorageSlot>();

            for (int c = 0; c < readableCabinets.Count; c++)
            {
                ushort cid = readableCabinets[c];
                if (!visitedContainers.Add(cid)) { continue; }
                if (Entity.FindEntityByID(cid) is not Item cItem || cItem.Removed || XeLinkerComponent.IsAutomationMachine(cItem)) { continue; }
                if (cItem.HasTag(DontTakeTag)) { continue; }
                var mcCont = cItem.GetComponent<ItemContainer>();
                var inv = mcCont?.Inventory;
                if (mcCont == null || inv == null) { continue; }

                if (!XeDebugMode.Enabled && !mcCont.HasRequiredItems(actor, addMessage: false))
                {
                    if (ContainerContainsKey(inv, key)) { sawLockedMatch = true; }
                    continue;
                }

                XeExternalStorageRegistry.CollectSlots(cItem, coldIoSlots);
                for (int s = 0; s < coldIoSlots.Count; s++)
                {
                    var selfIo = coldIoSlots[s];
                    if (selfIo.CurrentCount > 0 && selfIo.ItemPrefab != null && selfIo.Key == key && selfIo.ConditionPercentage > bestIoCond)
                    {
                        bestIoCond = selfIo.ConditionPercentage;
                        bestIoSlot = selfIo;
                    }
                }

                for (int slot = 0; slot < inv.Capacity; slot++)
                {
                    using var coldExtSnap = XeInventorySnapshot.SnapshotSlot(inv, slot);
                    for (int ci = 0; ci < coldExtSnap.Count; ci++)
                    {
                        var candidate = coldExtSnap[ci];
                        if (candidate.Removed) { continue; }
                        XeExternalStorageRegistry.CollectSlots(candidate, coldIoSlots);
                        if (coldIoSlots.Count > 0)
                        {
                            for (int s = 0; s < coldIoSlots.Count; s++)
                            {
                                var nestedIo = coldIoSlots[s];
                                if (nestedIo.CurrentCount > 0 && nestedIo.ItemPrefab != null && nestedIo.Key == key && nestedIo.ConditionPercentage > bestIoCond)
                                {
                                    bestIoCond = nestedIo.ConditionPercentage;
                                    bestIoSlot = nestedIo;
                                }
                            }
                            continue;
                        }
                        if (candidate.Prefab.Identifier != key.Identifier || candidate.Quality != key.Quality) { continue; }
                        if (XeItemVariantHelper.BuildItemKey(candidate, out _) != key) { continue; }
                        float condPct = GetSafeConditionPercentage(candidate);
                        if (condPct > bestCond)
                        {
                            bestCond = condPct;
                            bestPhysical = candidate;
                        }
                    }
                }
            }

            if (bestIoSlot.IsValid && (bestPhysical == null || bestIoCond > bestCond) && Entity.Spawner != null)
            {
                if (XeExternalStorageRegistry.TryRefreshSlot(bestIoSlot, out var liveIo) &&
                    liveIo.ItemPrefab != null &&
                    liveIo.Key == key &&
                    liveIo.CurrentCount > 0)
                {
                    var (allowsAny, isDivingSuit) = GetPrefabSlotProfile(prefab);
                    float? checkCond = liveIo.ConditionRaw;
                    Inventory spawnTargetInv = actor.Inventory;
                    if (!isDivingSuit && allowsAny)
                    {
                        if (!ResolveExtractTargetInventory(actor, prefab, checkCond, Timing.TotalTime, out var resolvedInv, out _, out _, key.Quality) || resolvedInv == null)
                        {
                            return XeCommandResult.Fail(XeResultCode.ContainerFull, "xe.result.containerfull");
                        }
                        spawnTargetInv = resolvedInv;
                    }

                    if (XeExternalStorageRegistry.TryConsume(liveIo, 1) > 0)
                    {
                        var ioBox = liveIo.HostItem;
                        _dirtyQueue.Enqueue(ioBox.ID);
                        if (ioBox.ParentInventory?.Owner is Item parentCabinet && !parentCabinet.Removed)
                        {
                            _dirtyQueue.Enqueue(parentCabinet.ID);
                        }

                        float actualPct = liveIo.ConditionPercentage;
                        if (isDivingSuit)
                        {
                            Vector2 spawnPos = actor.Submarine != null ? actor.Position : actor.WorldPosition;
                            Entity.Spawner.AddItemToSpawnQueue(
                                prefab,
                                spawnPos,
                                actor.Submarine,
                                condition: checkCond,
                                quality: key.Quality,
                                onSpawned: spawned =>
                                {
                                    if (spawned != null && !spawned.Removed && spawned.MaxCondition > 0f)
                                    {
                                        spawned.Condition = MathHelper.Clamp(spawned.MaxCondition * (actualPct / 100f), 0f, spawned.MaxCondition);
                                    }
                                    XeMissionBridge.NotifyVirtualItemExtractedToWorld(spawned, actor.Submarine, actor);
                                });
                        }
                        else
                        {
                            Entity.Spawner.AddItemToSpawnQueue(
                                prefab,
                                spawnTargetInv,
                                condition: checkCond,
                                quality: key.Quality,
                                onSpawned: spawned =>
                                {
                                    if (spawned != null && !spawned.Removed && spawned.MaxCondition > 0f)
                                    {
                                        spawned.Condition = MathHelper.Clamp(spawned.MaxCondition * (actualPct / 100f), 0f, spawned.MaxCondition);
                                    }
                                    XeMissionBridge.NotifyVirtualItemExtractedToWorld(spawned, actor.Submarine, actor);
                                },
                                spawnIfInventoryFull: true);
                        }
                        FlushDirtyContainers();
                        _interestTracker.MarkAllViewersNeedSnapshot();
                        return XeCommandResult.Ok(1, "xe.msg.coldstartextracted");
                    }
                }
            }

            if (bestPhysical != null && !bestPhysical.Removed)
            {
                var sourceInv = bestPhysical.ParentInventory;
                if (!TryPutIntoCharacterInventory(actor, bestPhysical))
                {
                    if (!AllowsAnySlot(bestPhysical))
                    {
                        DropItemAtActorFeet(bestPhysical, actor);
                        SyncSourceInventoryInMp(sourceInv, null);
                        if (sourceInv?.Owner is Item srcOwner && !srcOwner.Removed) { _dirtyQueue.Enqueue(srcOwner.ID); }
                        FlushDirtyContainers();
                        _interestTracker.MarkAllViewersNeedSnapshot();
                        return XeCommandResult.Ok(1, "xe.msg.coldstartextracted");
                    }
                    return XeCommandResult.Fail(XeResultCode.ContainerFull, "xe.result.containerfull");
                }
                SyncSourceInventoryInMp(sourceInv, actor.Inventory);
                if (sourceInv?.Owner is Item srcOwner2 && !srcOwner2.Removed) { _dirtyQueue.Enqueue(srcOwner2.ID); }
                FlushDirtyContainers();
                _interestTracker.MarkAllViewersNeedSnapshot();
                return XeCommandResult.Ok(1, "xe.msg.coldstartextracted");
            }

            for (int d = 0; d < drives.Count; d++)
            {
                var cellItems = drives[d].Drive.GetPluggedCellItems();
                for (int c = 0; c < cellItems.Count; c++)
                {
                    var cellComp = cellItems[c]?.GetComponent<Barotrauma.Items.Components.XeStorageCellComponent>();
                    if (cellComp == null) { continue; }

                    var vaultOrder = cellComp.Store.PeekVaultExtractOrder(key);
                    if (vaultOrder.Count > 0 && cellComp.Store.TryExtractVault(key, out var vaultRecord))
                    {
                        Item? restored = null;
                        try
                        {
                            restored = XeVaultSerializer.Restore(vaultRecord, actor.Submarine, actor.WorldPosition);
                        }
                        catch (System.IO.InvalidDataException ex)
                        {
                            XeLog.InvalidData("Vault cold-start restore", ex);
                            restored = null;
                        }
                        if (restored != null && !restored.Removed)
                        {
                            if (!TryPutIntoCharacterInventory(actor, restored))
                            {
                                if (!AllowsAnySlot(restored))
                                {
                                    DropItemAtActorFeet(restored, actor);
                                }
                                else
                                {
                                    if (!cellComp.Store.TryInsertVault(vaultRecord))
                                    {
                                        XeLog.Error($"Vault cold-start rollback failed after inventory full (cell={cellComp.Item?.ID ?? 0}, key={vaultRecord.Key.Identifier}).");
                                    }
                                    RemoveItemTree(restored);
                                    return XeCommandResult.Fail(XeResultCode.ContainerFull, "xe.result.containerfull");
                                }
                            }
                            XeMissionBridge.NotifyVirtualItemExtractedToWorld(restored, actor.Submarine, actor);
                            cellComp.MarkPayloadDirty();
                            cellComp.SyncPayloadFromStore(force: true);
                            _dirtyPayloadCells.Add(cellComp);
                            FlushDirtyContainers();
                            _interestTracker.MarkAllViewersNeedSnapshot();
                            return XeCommandResult.Ok(1, "xe.msg.coldstartextracted");
                        }
                        if (!cellComp.Store.TryInsertVault(vaultRecord))
                        {
                            XeLog.Error($"Vault cold-start rollback failed after restore error (cell={cellComp.Item?.ID ?? 0}, key={vaultRecord.Key.Identifier}).");
                        }
                    }

                    var buckets = cellComp.Store.PeekExtractOrder(key);
                    if (buckets.Count > 0)
                    {
                        var extractedBuckets = new List<(float ConditionPercentage, int Count)>(1);
                        int extracted = cellComp.Store.Extract(key, 1, extractedBuckets);
                        if (extracted > 0 && extractedBuckets.Count > 0)
                        {
                            float actualPct = extractedBuckets[0].ConditionPercentage;
                            float? spawnCond = prefab!.Health > 0f
                                ? prefab.Health * (actualPct / 100f)
                                : null;
                            var (allowsAny, isDivingSuit) = GetPrefabSlotProfile(prefab);
                            Inventory spawnTargetInv = actor.Inventory;
                            if (!isDivingSuit && allowsAny)
                            {
                                if (!ResolveExtractTargetInventory(actor, prefab, spawnCond, Timing.TotalTime, out var resolvedInv, out _, out _, key.Quality) || resolvedInv == null)
                                {
                                    cellComp.Store.TryInsert(key, actualPct, 1);
                                    return XeCommandResult.Fail(XeResultCode.ContainerFull, "xe.result.containerfull");
                                }
                                spawnTargetInv = resolvedInv;
                            }

                            cellComp.MarkPayloadDirty();
                            cellComp.SyncPayloadFromStore(force: true);
                            _dirtyPayloadCells.Add(cellComp);

                            if (Entity.Spawner == null)
                            {
                                cellComp.Store.TryInsert(key, actualPct, 1);
                                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
                            }

                            if (isDivingSuit)
                            {
                                Vector2 spawnPos = actor.Submarine != null ? actor.Position : actor.WorldPosition;
                                Entity.Spawner.AddItemToSpawnQueue(
                                    prefab,
                                    spawnPos,
                                    actor.Submarine,
                                    condition: spawnCond,
                                    quality: key.Quality,
                                    onSpawned: spawned =>
                                    {
                                        if (spawned != null && !spawned.Removed && spawned.MaxCondition > 0f)
                                        {
                                            spawned.Condition = MathHelper.Clamp(spawned.MaxCondition * (actualPct / 100f), 0f, spawned.MaxCondition);
                                        }
                                        XeMissionBridge.NotifyVirtualItemExtractedToWorld(spawned, actor.Submarine, actor);
                                    });
                            }
                            else
                            {
                                Entity.Spawner.AddItemToSpawnQueue(
                                    prefab,
                                    spawnTargetInv,
                                    condition: spawnCond,
                                    quality: key.Quality,
                                    onSpawned: spawned =>
                                    {
                                        if (spawned != null && !spawned.Removed && spawned.MaxCondition > 0f)
                                        {
                                            spawned.Condition = MathHelper.Clamp(spawned.MaxCondition * (actualPct / 100f), 0f, spawned.MaxCondition);
                                        }
                                        XeMissionBridge.NotifyVirtualItemExtractedToWorld(spawned, actor.Submarine, actor);
                                    },
                                    spawnIfInventoryFull: true);
                            }
                            FlushDirtyContainers();
                            _interestTracker.MarkAllViewersNeedSnapshot();
                            return XeCommandResult.Ok(1, "xe.msg.coldstartextracted");
                        }
                    }
                }
            }

            return sawLockedMatch
                ? XeCommandResult.Fail(XeResultCode.AccessDenied, "xe.result.accessdenied")
                : XeCommandResult.Fail(XeResultCode.ItemNotFound, "xe.result.itemnotfound");
        }
    }
}
