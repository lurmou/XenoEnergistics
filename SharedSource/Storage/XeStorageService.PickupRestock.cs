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
        private int BalancePickupOutCabinet(
            ushort gridId,
            ushort destId,
            ItemContainer destContainer,
            Inventory destInv,
            XeBusConfig cfg,
            bool isSelected,
            int maxMoves,
            HashSet<MountedCell> dirtyCells,
            Dictionary<ushort, (int FreeSlots, Dictionary<(Identifier Id, int Quality, int Cond10), int> StackSpace)> destSlotTrackers)
        {
            if (maxMoves <= 0) { return 0; }
            int moved = 0;
            var parsedQuota = GetCachedParsedQuotas(cfg.StockQuota);
            bool hasAllow = !string.IsNullOrWhiteSpace(cfg.AllowTags);
            bool hasQuota = parsedQuota.Length > 0;

            // Pass 1a: evict 0% empty depletable items back to main storage whenever quota is active
            if (hasQuota && !destInv.IsEmpty() && !XeExternalStorageRegistry.HasLockedOrUncertainStorage(destContainer.Item))
            {
                var destExtSlots = new List<XeExternalStorageSlot>();
                XeExternalStorageRegistry.CollectSlots(destContainer.Item, destExtSlots);
                var destVirtBySlot = BuildVirtualCountBySlot(destExtSlots);

                var toEvict = new List<Item>();
                using var destSnap = XeInventorySnapshot.SnapshotAll(destInv);
                for (int di = 0; di < destSnap.Count; di++)
                {
                    var it = destSnap[di];
                    if (IsEmptyDepletableItem(it) &&
                        !(IsDivingSuitLocker(destContainer.Item) && IsDivingSuitItem(it)) &&
                        XeExternalStorageRegistry.CanMutatePhysicalSlot(destContainer.Item, destInv.FindIndex(it), destVirtBySlot) &&
                        XeItemPolicy.CanMoveAutomatedItem(it, _pendingVirtualRemoveIds, respectAiLock: true, allowExternalStorage: false, isKeyAiLocked: x => IsKeyAiLocked(gridId, XeItemVariantHelper.BuildItemKey(x, out _))))
                    {
                        toEvict.Add(it);
                        if (toEvict.Count >= maxMoves - moved) { break; }
                    }
                }
                for (int e = 0; e < toEvict.Count && moved < maxMoves; e++)
                {
                    if (TryInsertItemIntoGrid(gridId, toEvict[e], actor: null, excludeContainerId: destId, out _))
                    {
                        moved++;
                    }
                }
            }

            // Pass 1b: custom-threshold full-swap honoring the grid's AutoRefillThresholdPct (skipped while cabinet is open)
            if (hasQuota && !isSelected && moved < maxMoves && !destInv.IsEmpty() && !XeExternalStorageRegistry.HasLockedOrUncertainStorage(destContainer.Item))
            {
                float refillCutoffPct = GetGridRefillCutoffPct(gridId);
                var quotaIds = new HashSet<Identifier>();
                for (int q = 0; q < parsedQuota.Length; q++)
                {
                    quotaIds.Add(parsedQuota[q].Identifier);
                }

                var destExtSlots = new List<XeExternalStorageSlot>();
                XeExternalStorageRegistry.CollectSlots(destContainer.Item, destExtSlots);
                var destVirtBySlot = BuildVirtualCountBySlot(destExtSlots);

                var snapshot = SnapshotInventoryItems(destInv);
                var singleDeficit = new Dictionary<Identifier, int>(1);
                for (int s = 0; s < snapshot.Count && moved < maxMoves; s++)
                {
                    var it = snapshot[s];
                    if (it == null || it.Removed || it.IsInRemoveQueue || it.Prefab == null) { continue; }
                    if (it.MaxCondition <= 0f || it.ConditionPercentage >= refillCutoffPct) { continue; }
                    if (!quotaIds.Contains(it.Prefab.Identifier)) { continue; }
                    if (IsDivingSuitLocker(destContainer.Item) && IsDivingSuitItem(it)) { continue; }
                    if (!XeExternalStorageRegistry.CanMutatePhysicalSlot(destContainer.Item, destInv.FindIndex(it), destVirtBySlot)) { continue; }
                    if (!XeItemPolicy.CanMoveAutomatedItem(it, _pendingVirtualRemoveIds, respectAiLock: true, allowExternalStorage: false, isKeyAiLocked: x => IsKeyAiLocked(gridId, XeItemVariantHelper.BuildItemKey(x, out _))))
                    {
                        continue;
                    }

                    singleDeficit.Clear();
                    singleDeficit[it.Prefab.Identifier] = 1;
                    var swapCandidates = CollectRestockCandidates(gridId, cfg, destContainer, destId, singleDeficit, requireUsable: true);
                    float bestPct = it.ConditionPercentage;
                    for (int c = 0; c < swapCandidates.Count; c++)
                    {
                        if (swapCandidates[c].ConditionPercentage > bestPct)
                        {
                            bestPct = swapCandidates[c].ConditionPercentage;
                        }
                    }

                    if (bestPct > it.ConditionPercentage + 5f &&
                        TryInsertItemIntoGrid(gridId, it, actor: null, excludeContainerId: destId, out _))
                    {
                        moved++;
                    }
                }
            }

            // Pass 2: auto-reclaim excess/unlisted items (physical + external virtual overflow) only when cabinet is not open
            if (!isSelected &&
                cfg.AccessMode != XeAccessMode.WriteOnly &&
                cfg.AutoReclaimExcess &&
                moved < maxMoves &&
                (!destInv.IsEmpty() || XeContainerLogicalStock.HasExternalOverflow(destContainer.Item)) &&
                (hasQuota || cfg.ReclaimUnlisted))
            {
                moved += ReclaimExcessItemsFromCabinet(gridId, destId, destContainer.Item, destInv, cfg, parsedQuota, cfg.ReclaimUnlisted, maxMoves - moved, dirtyCells);
            }

            // Pass 3: restock deficits regardless of whether the cabinet is open
            if (moved < maxMoves &&
                (!destInv.IsFull(takeStacksIntoAccount: true) || XeExternalStorageRegistry.IsExternalStorageItem(destContainer.Item)) &&
                (hasAllow || hasQuota))
            {
                Dictionary<Identifier, int>? quotaDeficit = null;
                if (hasQuota)
                {
                    quotaDeficit = new Dictionary<Identifier, int>(parsedQuota.Length);
                    AccumulatePickupOutQuotaDeficits(destContainer.Item, destInv, parsedQuota, quotaDeficit);
                }

                if (quotaDeficit == null || quotaDeficit.Count > 0)
                {
                    bool requireUsable = hasQuota;
                    var sourceCandidates = CollectRestockCandidates(gridId, cfg, destContainer, destId, quotaDeficit, requireUsable);
                    if (sourceCandidates.Count > 0)
                    {
                        if (!destSlotTrackers.TryGetValue(destId, out var slotTracker))
                        {
                            slotTracker = (CountEmptySlots(destInv), new Dictionary<(Identifier, int, int), int>());
                        }

                        var ordered = SmartItemPicker.PickForExtract(sourceCandidates, maxMoves - moved);
                        for (int i = 0; i < ordered.Count && moved < maxMoves; i++)
                        {
                            var src = ordered[i];
                            if (src.PhysicalItem is { } srcItem)
                            {
                                if (srcItem.Removed) { continue; }
                                var id = srcItem.Prefab.Identifier;
                                if (quotaDeficit != null && (!quotaDeficit.TryGetValue(id, out int rem) || rem <= 0)) { continue; }
                                var srcInv = srcItem.ParentInventory;
                                if (destInv.TryPutItem(srcItem, user: null, allowedSlots: null, createNetworkEvent: true))
                                {
                                    SyncSourceInventoryInMp(srcInv, destInv);
                                    slotTracker.FreeSlots = CountEmptySlots(destInv);
                                    moved++;
                                    if (quotaDeficit != null && quotaDeficit.TryGetValue(id, out int prev))
                                    {
                                        quotaDeficit[id] = prev - 1;
                                    }
                                }
                            }
                            else if (src.HasExternalSlot)
                            {
                                var id = src.VirtualKey.Identifier;
                                if (quotaDeficit != null && (!quotaDeficit.TryGetValue(id, out int rem) || rem <= 0)) { continue; }
                                if (Entity.Spawner == null ||
                                    !XeExternalStorageRegistry.TryRefreshSlot(src.ExternalSlot, out var liveExt) ||
                                    liveExt.CurrentCount <= 0 ||
                                    liveExt.ItemPrefab is not { } extPrefab)
                                {
                                    continue;
                                }

                                float actualPct = liveExt.ConditionPercentage;
                                int cond10 = XeVirtualCellStore.QuantizeCondition(actualPct);
                                float? spawnCond = extPrefab.Health > 0f
                                    ? (liveExt.ConditionRaw ?? extPrefab.Health * (actualPct / 100f))
                                    : null;
                                if (destInv.HowManyCanBePut(extPrefab, spawnCond) <= 0) { continue; }

                                int freeSlots = slotTracker.FreeSlots;
                                if (!TryReserveTargetSlot(destInv, extPrefab, liveExt.Key.Quality, cond10, ref freeSlots, slotTracker.StackSpace))
                                {
                                    continue;
                                }

                                if (XeExternalStorageRegistry.TryConsume(liveExt, 1) <= 0)
                                {
                                    continue;
                                }
                                slotTracker.FreeSlots = freeSlots;
                                if (src.SourceContainerId != 0)
                                {
                                    _dirtyQueue.Enqueue(src.SourceContainerId);
                                }
                                moved++;
                                if (quotaDeficit != null && quotaDeficit.TryGetValue(id, out int prev))
                                {
                                    quotaDeficit[id] = prev - 1;
                                }

                                int quality = liveExt.Key.Quality;
                                Entity.Spawner.AddItemToSpawnQueue(
                                    extPrefab,
                                    destInv,
                                    condition: spawnCond,
                                    quality: quality,
                                    onSpawned: spawned =>
                                    {
                                        if (spawned != null && !spawned.Removed && spawned.MaxCondition > 0f)
                                        {
                                            spawned.Condition = MathHelper.Clamp(spawned.MaxCondition * (actualPct / 100f), 0f, spawned.MaxCondition);
                                        }
                                        XeMissionBridge.NotifyVirtualItemExtractedToWorld(spawned, destInv.Owner?.Submarine, null);
                                    },
                                    spawnIfInventoryFull: true);
                            }
                            else if (src.VirtualCell is { } vaultCellMc && src.IsVault)
                            {
                                var id = src.VirtualKey.Identifier;
                                if (quotaDeficit != null && (!quotaDeficit.TryGetValue(id, out int rem) || rem <= 0)) { continue; }
                                if (!ItemPrefab.Prefabs.TryGet(id, out var prefab) || prefab == null) { continue; }

                                float actualPct = src.ConditionPercentage;
                                int cond10 = XeVirtualCellStore.QuantizeCondition(actualPct);
                                float? checkCond = prefab.Health > 0f ? prefab.Health * (actualPct / 100f) : null;
                                if (destInv.HowManyCanBePut(prefab, checkCond) <= 0) { continue; }

                                int freeSlots = slotTracker.FreeSlots;
                                if (!TryReserveTargetSlot(destInv, prefab, src.VirtualKey.Quality, cond10, ref freeSlots, slotTracker.StackSpace))
                                {
                                    continue;
                                }

                                if (!vaultCellMc.Cell.Store.TryExtractVaultMatching(
                                        src.VirtualKey,
                                        r => !requireUsable || prefab.Health <= 0f || r.ConditionPercentage > 0.01f,
                                        out var vaultRecord,
                                        skipIgnoredByAi: true))
                                {
                                    continue;
                                }

                                Item? restored = null;
                                try
                                {
                                    restored = XeVaultSerializer.Restore(vaultRecord, destContainer.Item?.Submarine, destContainer.Item?.WorldPosition ?? Vector2.Zero);
                                }
                                catch (System.IO.InvalidDataException ex)
                                {
                                    XeLog.InvalidData("Vault restock restore", ex);
                                    restored = null;
                                }

                                if (restored == null || restored.Removed ||
                                    !destInv.TryPutItem(restored, user: null, allowedSlots: null, createNetworkEvent: true))
                                {
                                    if (!vaultCellMc.Cell.Store.TryInsertVault(vaultRecord))
                                    {
                                        XeLog.Error($"Vault restock rollback failed (cell={vaultCellMc.CellId}, key={vaultRecord.Key.Identifier}).");
                                    }
                                    if (restored != null) { RemoveItemTree(restored); }
                                    continue;
                                }

                                slotTracker.FreeSlots = CountEmptySlots(destInv);
                                dirtyCells.Add(vaultCellMc);
                                moved++;
                                if (quotaDeficit != null && quotaDeficit.TryGetValue(id, out int prev))
                                {
                                    quotaDeficit[id] = prev - 1;
                                }
                                XeMissionBridge.NotifyVirtualItemExtractedToWorld(restored, destInv.Owner?.Submarine, null);
                            }
                            else if (src.VirtualCell is { } cellMc)
                            {
                                var id = src.VirtualKey.Identifier;
                                if (quotaDeficit != null && (!quotaDeficit.TryGetValue(id, out int rem) || rem <= 0)) { continue; }
                                if (Entity.Spawner == null ||
                                    !ItemPrefab.Prefabs.TryGet(id, out var prefab) ||
                                    prefab == null)
                                {
                                    continue;
                                }

                                float actualPct = src.ConditionPercentage;
                                int cond10 = XeVirtualCellStore.QuantizeCondition(actualPct);
                                float? spawnCond = prefab.Health > 0f ? prefab.Health * (actualPct / 100f) : null;
                                if (destInv.HowManyCanBePut(prefab, spawnCond) <= 0) { continue; }

                                int freeSlots = slotTracker.FreeSlots;
                                if (!TryReserveTargetSlot(destInv, prefab, src.VirtualKey.Quality, cond10, ref freeSlots, slotTracker.StackSpace))
                                {
                                    continue;
                                }
                                slotTracker.FreeSlots = freeSlots;

                                if (!cellMc.Cell.Store.TryExtractBucket(src.VirtualKey, actualPct))
                                {
                                    continue;
                                }

                                dirtyCells.Add(cellMc);
                                moved++;
                                if (quotaDeficit != null && quotaDeficit.TryGetValue(id, out int prev))
                                {
                                    quotaDeficit[id] = prev - 1;
                                }

                                int quality = src.VirtualKey.Quality;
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
                                        XeMissionBridge.NotifyVirtualItemExtractedToWorld(spawned, destInv.Owner?.Submarine, null);
                                    },
                                    spawnIfInventoryFull: true);
                            }
                        }

                        destSlotTrackers[destId] = slotTracker;
                    }
                }
            }

            return moved;
        }

        private void ProcessPickupOutTick()
        {
            if (_cachedPickupOutCabinets.Count == 0) { return; }

            var pickupCabinets = _pickupCabinetsScratch;
            pickupCabinets.Clear();
            for (int i = 0; i < _cachedPickupOutCabinets.Count; i++)
            {
                var (gridId, cabinetId) = _cachedPickupOutCabinets[i];
                if (!ResolveCabinetHostAndConfig(cabinetId, out _, out var cfg) ||
                    cfg.Role != XeBusRole.PickupOut ||
                    cfg.AccessMode == XeAccessMode.ReadOnly)
                {
                    continue;
                }
                bool hasAllow = !string.IsNullOrWhiteSpace(cfg.AllowTags);
                bool hasQuota = !string.IsNullOrWhiteSpace(cfg.StockQuota);
                bool hasReclaim = cfg.AutoReclaimExcess && (hasQuota || cfg.ReclaimUnlisted);
                if (!hasAllow && !hasQuota && !hasReclaim) { continue; }
                pickupCabinets.Add((cfg.Priority, cabinetId, gridId, cfg));
            }

            if (pickupCabinets.Count == 0) { return; }

            pickupCabinets.Sort(static (a, b) =>
            {
                int prioCmp = b.Priority.CompareTo(a.Priority);
                return prioCmp != 0 ? prioCmp : a.CabinetId.CompareTo(b.CabinetId);
            });

            int moved = 0;
            var dirtyCells = _pickupDirtyCellsScratch;
            dirtyCells.Clear();
            var destSlotTrackers = _pickupDestSlotTrackersScratch;
            destSlotTrackers.Clear();

            EnterMountsScope();
            try
            {
                for (int b = 0; b < pickupCabinets.Count && moved < MaxPickupOutMovesPerTick; b++)
                {
                    var (_, destId, gridId, cfg) = pickupCabinets[b];
                    int curGridVer = GetGridInventoryVersion(gridId);
                    if (_pickupOutBackoff.TryGetValue(destId, out var backoff) &&
                        backoff.GridVersion == curGridVer &&
                        Timing.TotalTime < backoff.RetryAfter)
                    {
                        continue;
                    }

                    int busMovesBefore = moved;
                    if (_mountedContainers.TryGetValue(destId, out var destMc) &&
                        !destMc.Item.Removed &&
                        destMc.Container.Inventory is { } destInv &&
                        XePermissionGuard.CanAccessContainer(destMc.Container, null, cfg.AllowLockedAutomation))
                    {
                        bool isSelected = IsContainerSelectedByAnyCharacter(destMc.Item);
                        moved += BalancePickupOutCabinet(
                            gridId,
                            destId,
                            destMc.Container,
                            destInv,
                            cfg,
                            isSelected,
                            MaxPickupOutMovesPerTick - moved,
                            dirtyCells,
                            destSlotTrackers);
                    }

                    if (moved > busMovesBefore)
                    {
                        _pickupOutBackoff.Remove(destId);
                    }
                    else if (moved < MaxPickupOutMovesPerTick)
                    {
                        _pickupOutBackoff[destId] = (curGridVer, Timing.TotalTime + 4.0);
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

        public Dictionary<Identifier, int> GetPickupOutAutoCraftDeficits(ushort gridId)
        {
            var result = new Dictionary<Identifier, int>();
            if (gridId == 0 || _cachedPickupOutCabinets.Count == 0) { return result; }

            EnterMountsScope();
            try
            {
                for (int i = 0; i < _cachedPickupOutCabinets.Count; i++)
                {
                    var (cabGridId, cabinetId) = _cachedPickupOutCabinets[i];
                    if (cabGridId != gridId) { continue; }
                    if (!ResolveCabinetHostAndConfig(cabinetId, out _, out var cfg) ||
                        cfg.Role != XeBusRole.PickupOut ||
                        cfg.AccessMode == XeAccessMode.ReadOnly ||
                        !cfg.AutoCraftMissing)
                    {
                        continue;
                    }

                    var quotas = GetCachedParsedQuotas(cfg.StockQuota);
                    if (quotas.Length == 0) { continue; }

                    if (!_mountedContainers.TryGetValue(cabinetId, out var destMc) || destMc.Item.Removed) { continue; }
                    var destInv = destMc.Container.Inventory;
                    if (destInv == null) { continue; }
                    if (!XePermissionGuard.CanAccessContainer(destMc.Container, null, cfg.AllowLockedAutomation)) { continue; }
                    AccumulatePickupOutQuotaDeficits(destMc.Item, destInv, quotas, result);
                }
            }
            finally
            {
                ExitMountsScope();
            }

            return result;
        }

        private static void AccumulatePickupOutQuotaDeficits(
            Item? hostItem,
            Inventory destInv,
            IReadOnlyList<(Identifier Identifier, int TargetCount)> quotas,
            Dictionary<Identifier, int> destination)
        {
            if (quotas.Count == 0) { return; }

            var currentUsable = new Dictionary<Identifier, int>();
            XeContainerLogicalStock.AccumulateLogicalCounts(hostItem, destInv, currentUsable);

            for (int q = 0; q < quotas.Count; q++)
            {
                var (qId, qTarget) = quotas[q];
                int cur = currentUsable.TryGetValue(qId, out int c) ? c : 0;
                if (qTarget > cur)
                {
                    destination.TryGetValue(qId, out int existing);
                    destination[qId] = existing + (qTarget - cur);
                }
            }
        }

        private static bool IsEmptyDepletableItem(Item? item)
        {
            return item != null && !item.Removed && item.MaxCondition > 0f && item.ConditionPercentage <= 0.01f;
        }

        private List<ExtractCandidate<RestockSource>> CollectRestockCandidates(
            ushort gridId,
            XeBusConfig pickupConfig,
            ItemContainer destContainer,
            ushort destContainerId,
            IReadOnlyDictionary<Identifier, int>? quotaDeficit,
            bool requireUsable)
        {
            var candidates = new List<ExtractCandidate<RestockSource>>();
            if (!pickupConfig.RestockFromCellsOnly && _gridLinkedCabinets(gridId) is List<ushort> cabinetIds)
            {
                for (int c = 0; c < cabinetIds.Count; c++)
                {
                    ushort srcContId = cabinetIds[c];
                    if (srcContId == destContainerId) { continue; }
                    if (!ResolveCabinetHostAndConfig(srcContId, out _, out var srcCfg) ||
                        srcCfg.Role != XeBusRole.Storage ||
                        srcCfg.AccessMode == XeAccessMode.WriteOnly)
                    {
                        continue;
                    }

                    if (!_mountedContainers.TryGetValue(srcContId, out var srcMc) || srcMc.Item.Removed) { continue; }
                    if (!XePermissionGuard.CanAccessContainer(srcMc.Container, null, srcCfg.AllowLockedAutomation)) { continue; }

                    var srcInv = srcMc.Container.Inventory;
                    if (srcInv == null) { continue; }

                    var srcExtSlots = new List<XeExternalStorageSlot>();
                    XeExternalStorageRegistry.CollectSlots(srcMc.Item, srcExtSlots);
                    if (srcInv.IsEmpty() && srcExtSlots.Count == 0) { continue; }

                    for (int s = 0; s < srcExtSlots.Count; s++)
                    {
                        var ext = srcExtSlots[s];
                        if (ext.CurrentCount <= 0 || ext.ItemPrefab is not { } extPrefab) { continue; }
                        if (ext.HostItem == null || ext.HostItem.Removed || ext.HostItem.IsInRemoveQueue ||
                            ext.HostItem.HasTag(DontTakeTag) || ext.HostItem.OrderedToBeIgnored || ext.HostItem.HasTag(Tags.IgnoredByAI) ||
                            XeMissionBridge.IsProtectedMissionItem(ext.HostItem) || IsKeyAiLocked(gridId, ext.Key))
                        {
                            continue;
                        }
                        if (requireUsable && extPrefab.Health > 0f && ext.ConditionPercentage <= 0.01f) { continue; }
                        if (quotaDeficit != null
                            ? (!quotaDeficit.TryGetValue(extPrefab.Identifier, out int needExt) || needExt <= 0)
                            : !XeContainerLogicalStock.EvaluatePickupOutItemPolicy(
                                  hasQuota: false,
                                  inQuota: false,
                                  hasFilter: !string.IsNullOrWhiteSpace(pickupConfig.AllowTags) || !string.IsNullOrWhiteSpace(pickupConfig.DenyTags),
                                  matchesFilter: CabinetMatchesPrefab(pickupConfig, extPrefab),
                                  reclaimUnlisted: pickupConfig.ReclaimUnlisted).CanRestock)
                        {
                            continue;
                        }
                        float? checkCond = extPrefab.Health > 0f
                            ? (ext.ConditionRaw ?? extPrefab.Health * (ext.ConditionPercentage / 100f))
                            : null;
                        if (destContainer.Inventory.HowManyCanBePut(extPrefab, checkCond) <= 0) { continue; }

                        int toAdd = Math.Min(MaxPickupOutMovesPerTick, ext.CurrentCount);
                        for (int t = 0; t < toAdd; t++)
                        {
                            candidates.Add(new ExtractCandidate<RestockSource>(
                                new RestockSource(in ext, srcContId),
                                srcCfg.Priority,
                                srcContId,
                                srcContId,
                                ext.PhysicalSlotIndex,
                                srcMc.Item.ID,
                                ext.ConditionPercentage));
                        }
                    }

                    var srcVirtBySlot = BuildVirtualCountBySlot(srcExtSlots);
                    for (int slot = 0; slot < srcInv.Capacity; slot++)
                    {
                        if (HasRemainingVirtualAtSlot(srcVirtBySlot, slot)) { continue; }
                        using var srcSlotSnap = XeInventorySnapshot.SnapshotSlot(srcInv, slot);
                        for (int si = 0; si < srcSlotSnap.Count; si++)
                        {
                            var item = srcSlotSnap[si];
                            if (!XeItemPolicy.CanMoveAutomatedItem(
                                    item,
                                    _pendingVirtualRemoveIds,
                                    respectAiLock: true,
                                    isKeyAiLocked: it => IsKeyAiLocked(gridId, XeItemVariantHelper.BuildItemKey(it, out _))))
                            {
                                continue;
                            }
                            if (requireUsable && IsEmptyDepletableItem(item)) { continue; }
                            if (quotaDeficit != null
                                ? (!quotaDeficit.TryGetValue(item.Prefab.Identifier, out int need) || need <= 0)
                                : !XeContainerLogicalStock.EvaluatePickupOutItemPolicy(
                                      hasQuota: false,
                                      inQuota: false,
                                      hasFilter: !string.IsNullOrWhiteSpace(pickupConfig.AllowTags) || !string.IsNullOrWhiteSpace(pickupConfig.DenyTags),
                                      matchesFilter: CabinetMatchesItem(pickupConfig, item),
                                      reclaimUnlisted: pickupConfig.ReclaimUnlisted).CanRestock)
                            {
                                continue;
                            }
                            if (!destContainer.CanBeContained(item)) { continue; }
                            if (destContainer.Inventory.FindAllowedSlot(item) < 0) { continue; }

                            candidates.Add(new ExtractCandidate<RestockSource>(
                                new RestockSource(item),
                                srcCfg.Priority,
                                srcContId,
                                srcContId,
                                slot,
                                item.ID,
                                GetSafeConditionPercentage(item)));
                        }
                    }
                }
            }

            if (!pickupConfig.RestockFromCellsOnly && _debugVirtualContainersByGrid.TryGetValue(gridId, out var virtualContIds))
            {
                for (int c = 0; c < virtualContIds.Count; c++)
                {
                    ushort srcContId = virtualContIds[c];
                    if (srcContId == destContainerId) { continue; }
                    if (!_mountedContainers.TryGetValue(srcContId, out var srcMc) || srcMc.Item.Removed) { continue; }

                    var srcInv = srcMc.Container.Inventory;
                    if (srcInv == null) { continue; }

                    var srcExtSlots = new List<XeExternalStorageSlot>();
                    XeExternalStorageRegistry.CollectSlots(srcMc.Item, srcExtSlots);
                    if (srcInv.IsEmpty() && srcExtSlots.Count == 0) { continue; }

                    for (int s = 0; s < srcExtSlots.Count; s++)
                    {
                        var ext = srcExtSlots[s];
                        if (ext.CurrentCount <= 0 || ext.ItemPrefab is not { } extPrefab) { continue; }
                        if (ext.HostItem == null || ext.HostItem.Removed || ext.HostItem.IsInRemoveQueue ||
                            ext.HostItem.HasTag(DontTakeTag) || ext.HostItem.OrderedToBeIgnored || ext.HostItem.HasTag(Tags.IgnoredByAI) ||
                            XeMissionBridge.IsProtectedMissionItem(ext.HostItem) || IsKeyAiLocked(gridId, ext.Key))
                        {
                            continue;
                        }
                        if (requireUsable && extPrefab.Health > 0f && ext.ConditionPercentage <= 0.01f) { continue; }
                        if (quotaDeficit != null
                            ? (!quotaDeficit.TryGetValue(extPrefab.Identifier, out int needExt) || needExt <= 0)
                            : !XeContainerLogicalStock.EvaluatePickupOutItemPolicy(
                                  hasQuota: false,
                                  inQuota: false,
                                  hasFilter: !string.IsNullOrWhiteSpace(pickupConfig.AllowTags) || !string.IsNullOrWhiteSpace(pickupConfig.DenyTags),
                                  matchesFilter: CabinetMatchesPrefab(pickupConfig, extPrefab),
                                  reclaimUnlisted: pickupConfig.ReclaimUnlisted).CanRestock)
                        {
                            continue;
                        }
                        float? checkCond = extPrefab.Health > 0f
                            ? (ext.ConditionRaw ?? extPrefab.Health * (ext.ConditionPercentage / 100f))
                            : null;
                        if (destContainer.Inventory.HowManyCanBePut(extPrefab, checkCond) <= 0) { continue; }

                        int toAdd = Math.Min(MaxPickupOutMovesPerTick, ext.CurrentCount);
                        for (int t = 0; t < toAdd; t++)
                        {
                            candidates.Add(new ExtractCandidate<RestockSource>(
                                new RestockSource(in ext, srcContId),
                                busPriority: 0,
                                busId: 0,
                                srcContId,
                                ext.PhysicalSlotIndex,
                                srcMc.Item.ID,
                                ext.ConditionPercentage));
                        }
                    }

                    var srcVirtBySlot = BuildVirtualCountBySlot(srcExtSlots);
                    for (int slot = 0; slot < srcInv.Capacity; slot++)
                    {
                        if (HasRemainingVirtualAtSlot(srcVirtBySlot, slot)) { continue; }
                        using var srcSlotSnap = XeInventorySnapshot.SnapshotSlot(srcInv, slot);
                        for (int si = 0; si < srcSlotSnap.Count; si++)
                        {
                            var item = srcSlotSnap[si];
                            if (!XeItemPolicy.CanMoveAutomatedItem(
                                    item,
                                    _pendingVirtualRemoveIds,
                                    respectAiLock: true,
                                    isKeyAiLocked: it => IsKeyAiLocked(gridId, XeItemVariantHelper.BuildItemKey(it, out _))))
                            {
                                continue;
                            }
                            if (requireUsable && IsEmptyDepletableItem(item)) { continue; }
                            if (quotaDeficit != null
                                ? (!quotaDeficit.TryGetValue(item.Prefab.Identifier, out int need) || need <= 0)
                                : !XeContainerLogicalStock.EvaluatePickupOutItemPolicy(
                                      hasQuota: false,
                                      inQuota: false,
                                      hasFilter: !string.IsNullOrWhiteSpace(pickupConfig.AllowTags) || !string.IsNullOrWhiteSpace(pickupConfig.DenyTags),
                                      matchesFilter: CabinetMatchesItem(pickupConfig, item),
                                      reclaimUnlisted: pickupConfig.ReclaimUnlisted).CanRestock)
                            {
                                continue;
                            }
                            if (!destContainer.CanBeContained(item)) { continue; }
                            if (destContainer.Inventory.FindAllowedSlot(item) < 0) { continue; }

                            candidates.Add(new ExtractCandidate<RestockSource>(
                                new RestockSource(item),
                                busPriority: 0,
                                busId: 0,
                                srcContId,
                                slot,
                                item.ID,
                                GetSafeConditionPercentage(item)));
                        }
                    }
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
                            if (!ItemPrefab.Prefabs.TryGet(key.Identifier, out var prefab) || prefab == null) { continue; }
                            if (quotaDeficit != null
                                ? (!quotaDeficit.TryGetValue(key.Identifier, out int need) || need <= 0)
                                : !XeContainerLogicalStock.EvaluatePickupOutItemPolicy(
                                      hasQuota: false,
                                      inQuota: false,
                                      hasFilter: !string.IsNullOrWhiteSpace(pickupConfig.AllowTags) || !string.IsNullOrWhiteSpace(pickupConfig.DenyTags),
                                      matchesFilter: CabinetMatchesPrefab(pickupConfig, prefab),
                                      reclaimUnlisted: pickupConfig.ReclaimUnlisted).CanRestock)
                            {
                                continue;
                            }

                            var buckets = cellMc.Cell.Store.PeekExtractOrder(key);
                            for (int bk = 0; bk < buckets.Count; bk++)
                            {
                                var (condPct, bucketCount) = buckets[bk];
                                if (requireUsable && prefab.Health > 0f && condPct <= 0.01f) { continue; }
                                float? checkCond = prefab.Health > 0f ? prefab.Health * (condPct / 100f) : null;
                                int canPut = destContainer.Inventory.HowManyCanBePut(prefab, checkCond);
                                if (canPut <= 0) { continue; }

                                int toAdd = Math.Min(MaxPickupOutMovesPerTick, bucketCount);
                                for (int t = 0; t < toAdd; t++)
                                {
                                    candidates.Add(new ExtractCandidate<RestockSource>(
                                        new RestockSource(cellMc, key, condPct),
                                        drive.Priority,
                                        driveId,
                                        cellId,
                                        slotIndex: 0,
                                        itemId: cellId,
                                        conditionPercentage: condPct));
                                }
                            }

                            var vaultList = cellMc.Cell.Store.PeekVaultExtractOrder(key, skipIgnoredByAi: true);
                            int vaultAdded = 0;
                            for (int vk = 0; vk < vaultList.Count && vaultAdded < MaxPickupOutMovesPerTick; vk++)
                            {
                                var (condPct, _) = vaultList[vk];
                                if (requireUsable && prefab.Health > 0f && condPct <= 0.01f) { continue; }
                                if (!destContainer.CanBeContained(prefab)) { continue; }
                                float? checkCond = prefab.Health > 0f ? prefab.Health * (condPct / 100f) : null;
                                if (destContainer.Inventory.HowManyCanBePut(prefab, checkCond) <= 0) { continue; }

                                candidates.Add(new ExtractCandidate<RestockSource>(
                                    new RestockSource(cellMc, key, condPct, isVault: true),
                                    drive.Priority,
                                    driveId,
                                    cellId,
                                    slotIndex: 0,
                                    itemId: cellId,
                                    conditionPercentage: condPct));
                                vaultAdded++;
                            }
                        }
                    }
                }
            }

            return candidates;
        }
    }
}
