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
        private int RebalanceCabinetOnGrid(ushort gridId, ushort busId, XeBusConfig cfg, int maxMoves, bool respectSelection = false)
        {
            if (maxMoves <= 0) { return 0; }
            if (cfg.Role == XeBusRole.PickupOut && cfg.AccessMode == XeAccessMode.ReadOnly) { return 0; }
            if (cfg.Role != XeBusRole.PickupOut && cfg.AccessMode == XeAccessMode.WriteOnly) { return 0; }
            if (!_mountedContainers.TryGetValue(busId, out var destMc) || destMc.Item.Removed)
            {
                if (Entity.FindEntityByID(busId) is not Item cabItem || cabItem.Removed ||
                    cabItem.GetComponent<ItemContainer>() is not { } fbCont || fbCont.Inventory == null)
                {
                    return 0;
                }
                if (!XePermissionGuard.CanAccessContainer(fbCont, null, cfg.AllowLockedAutomation)) { return 0; }
                return RebalanceCabinetCore(gridId, busId, fbCont, fbCont.Inventory, cfg, maxMoves, respectSelection);
            }
            var container = destMc.Container;
            var destInv = container?.Inventory;
            if (container == null || destInv == null) { return 0; }
            if (!XePermissionGuard.CanAccessContainer(container, null, cfg.AllowLockedAutomation)) { return 0; }
            return RebalanceCabinetCore(gridId, busId, container, destInv, cfg, maxMoves, respectSelection);
        }

        public static bool ShouldReclaimInNonPickupRebalance(
            XeBusConfig cfg,
            bool matchedKeepRule,
            bool matchesCabinetFilter)
        {
            if (cfg == null) { return false; }
            if (matchedKeepRule) { return false; }
            if (cfg.Role == XeBusRole.BufferIn) { return true; }
            if (cfg.Role == XeBusRole.Storage)
            {
                bool hasFilter = !string.IsNullOrWhiteSpace(cfg.AllowTags) || !string.IsNullOrWhiteSpace(cfg.DenyTags);
                if (hasFilter)
                {
                    return !matchesCabinetFilter;
                }
                return !string.IsNullOrWhiteSpace(cfg.KeepList);
            }
            return false;
        }

        private int RebalanceCabinetCore(
            ushort gridId,
            ushort busId,
            ItemContainer container,
            Inventory destInv,
            XeBusConfig cfg,
            int maxMoves,
            bool respectSelection)
        {
            if (container.Item != null && container.Item.HasTag(Tags.DontSellItems))
            {
                return 0;
            }
            int moved = 0;
            var dirtyCells = new HashSet<MountedCell>();
            bool isSelected = respectSelection && container.Item != null && IsContainerSelectedByAnyCharacter(container.Item);

            EnterMountsScope();
            try
            {
                if (cfg.Role == XeBusRole.PickupOut)
                {
                    var destSlotTrackers = new Dictionary<ushort, (int FreeSlots, Dictionary<(Identifier Id, int Quality, int Cond10), int> StackSpace)>();
                    moved = BalancePickupOutCabinet(gridId, busId, container, destInv, cfg, isSelected, maxMoves, dirtyCells, destSlotTrackers);
                }
                else
                {
                    var keepRules = XeTagFilter.ParseKeepList(cfg.KeepList);
                    bool hasKeep = keepRules.Length > 0;
                    bool hasFilter = !string.IsNullOrWhiteSpace(cfg.AllowTags) || !string.IsNullOrWhiteSpace(cfg.DenyTags);
                    if (cfg.Role == XeBusRole.Storage && !hasKeep && !hasFilter)
                    {
                        return 0;
                    }

                    if (XeExternalStorageRegistry.HasLockedOrUncertainStorage(container.Item)) { return 0; }
                    var extSlots = new List<XeExternalStorageSlot>();
                    XeExternalStorageRegistry.CollectSlots(container.Item, extSlots);
                    var remainingVirtualBySlot = BuildVirtualCountBySlot(extSlots);

                    var items = SnapshotInventoryItems(destInv);
                    var keepSeen = hasKeep ? new Dictionary<Identifier, int>() : null;
                    items.Sort(static (a, b) => b.ConditionPercentage.CompareTo(a.ConditionPercentage));

                    // Reserve keep-list slots against physical anchors first (so virtual overflow drains before anchors).
                    var keepPhysical = new HashSet<ushort>();
                    if (keepSeen != null)
                    {
                        for (int i = 0; i < items.Count; i++)
                        {
                            var it = items[i];
                            if (!XeItemPolicy.CanMoveAutomatedItem(it, _pendingVirtualRemoveIds, respectAiLock: true, allowExternalStorage: false, isKeyAiLocked: x => IsKeyAiLocked(gridId, XeItemVariantHelper.BuildItemKey(x, out _)))) { continue; }
                            if (XeTagFilter.ShouldKeepInCabinet(keepRules, cfg.InvertKeepList, it.Prefab.Identifier, it.Prefab.Category, it.Prefab.Tags, keepSeen))
                            {
                                keepPhysical.Add(it.ID);
                            }
                        }
                    }

                    // Step 1: Drain external virtual overflow slots first so VirtualCount hits 0 before physical anchors move.
                    for (int s = 0; s < extSlots.Count && moved < maxMoves; s++)
                    {
                        var ext = extSlots[s];
                        if (ext.CurrentCount <= 0 || ext.ItemPrefab == null) { continue; }
                        bool matchesFilter = !hasFilter || CabinetMatchesPrefab(cfg, ext.ItemPrefab);
                        if (cfg.Role == XeBusRole.BufferIn && !matchesFilter) { continue; }
                        if (cfg.Role == XeBusRole.Storage && !ShouldReclaimInNonPickupRebalance(cfg, matchedKeepRule: false, matchesFilter)) { continue; }

                        int allowedKeepVirtual = 0;
                        if (keepSeen != null)
                        {
                            for (int u = 0; u < ext.CurrentCount; u++)
                            {
                                if (XeTagFilter.ShouldKeepInCabinet(keepRules, cfg.InvertKeepList, ext.ItemPrefab.Identifier, ext.ItemPrefab.Category, ext.ItemPrefab.Tags, keepSeen))
                                {
                                    allowedKeepVirtual++;
                                }
                            }
                        }
                        int virtToDrain = ext.CurrentCount - allowedKeepVirtual;
                        if (virtToDrain <= 0) { continue; }

                        int drained = TryTransferExternalSlotUnitsToGrid(gridId, busId, ext, virtToDrain, dirtyCells, cellsOnly: false);
                        if (drained > 0)
                        {
                            DecrementVirtualCountBySlot(remainingVirtualBySlot, ext.PhysicalSlotIndex, drained);
                            moved += Math.Min(drained, maxMoves - moved);
                        }
                    }

                    // Step 2: Reclaim physical items only when their slot has zero remaining external virtual overflow.
                    for (int i = 0; i < items.Count && moved < maxMoves; i++)
                    {
                        var it = items[i];
                        if (!XeItemPolicy.CanMoveAutomatedItem(it, _pendingVirtualRemoveIds, respectAiLock: true, allowExternalStorage: false, isKeyAiLocked: x => IsKeyAiLocked(gridId, XeItemVariantHelper.BuildItemKey(x, out _)))) { continue; }
                        if (IsDivingSuitLocker(container.Item) && IsDivingSuitItem(it)) { continue; }
                        if (!XeExternalStorageRegistry.CanMutatePhysicalSlot(container.Item, destInv.FindIndex(it), remainingVirtualBySlot)) { continue; }
                        bool matchedKeep = keepPhysical.Contains(it.ID);
                        bool matchesFilter = !hasFilter || CabinetMatchesItem(cfg, it);
                        if (!ShouldReclaimInNonPickupRebalance(cfg, matchedKeep, matchesFilter))
                        {
                            continue;
                        }
                        if (TryInsertItemIntoGrid(gridId, it, actor: null, excludeContainerId: busId, out _))
                        {
                            moved++;
                        }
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

            return moved;
        }

        private static Dictionary<int, int> BuildVirtualCountBySlot(List<XeExternalStorageSlot> extSlots)
        {
            var map = new Dictionary<int, int>();
            for (int i = 0; i < extSlots.Count; i++)
            {
                var s = extSlots[i];
                if (s.CurrentCount <= 0 || s.PhysicalSlotIndex < 0) { continue; }
                map.TryGetValue(s.PhysicalSlotIndex, out int prev);
                map[s.PhysicalSlotIndex] = prev + s.CurrentCount;
            }
            return map;
        }

        private static bool HasRemainingVirtualAtSlot(Dictionary<int, int> map, int slotIndex)
        {
            return slotIndex >= 0 && map.TryGetValue(slotIndex, out int rem) && rem > 0;
        }

        private static void DecrementVirtualCountBySlot(Dictionary<int, int> map, int slotIndex, int amount)
        {
            if (slotIndex < 0 || amount <= 0 || !map.TryGetValue(slotIndex, out int prev)) { return; }
            int next = prev - amount;
            if (next <= 0) { map.Remove(slotIndex); }
            else { map[slotIndex] = next; }
        }

        private int TryTransferExternalSlotUnitsToGrid(
            ushort gridId,
            ushort excludeContainerId,
            XeExternalStorageSlot slot,
            int requestedCount,
            HashSet<MountedCell>? dirtyCells,
            bool cellsOnly = false,
            int maxPhysicalSpawns = 16)
        {
            if (requestedCount <= 0) { return 0; }
            if (!XeExternalStorageRegistry.TryRefreshSlot(in slot, out var liveSlot) ||
                liveSlot.CurrentCount <= 0 ||
                liveSlot.ItemPrefab is not { } prefab)
            {
                return 0;
            }

            int remaining = Math.Min(requestedCount, liveSlot.CurrentCount);
            int totalMoved = 0;
            float condPct = liveSlot.ConditionPercentage;

            // Priority 1: zero-spawn bulk insert into writable non-armory ME virtual cells.
            if (CanStorePrefabInVirtualCell(prefab) && _gridDrives(gridId) is List<ushort> driveIds && driveIds.Count > 0)
            {
                var cellCandidates = new List<(int PrefTier, int Priority, ushort DriveId, ushort CellId, MountedCell CellMc)>();
                for (int d = 0; d < driveIds.Count; d++)
                {
                    ushort driveId = driveIds[d];
                    var drive = FindDriveComponent(driveId);
                    if (drive == null || drive.AccessMode == XeAccessMode.ReadOnly) { continue; }
                    if (!drive.MatchesPrefab(prefab)) { continue; }
                    if (!_driveToCells.TryGetValue(driveId, out var cellIds)) { continue; }

                    for (int c = 0; c < cellIds.Count; c++)
                    {
                        ushort cellId = cellIds[c];
                        if (_pendingUnmountCellIds.Contains(cellId) || !_mountedCells.TryGetValue(cellId, out var cellMc) || cellMc.Item.Removed) { continue; }
                        if (cellMc.Cell.IsArmoryCell) { continue; }
                        int fit = cellMc.Cell.Store.GetMaxInsertableCount(liveSlot.Key);
                        if (fit <= 0) { continue; }
                        int tier = drive.HasExplicitAllowTags ? 8 : (cellMc.Cell.Store.HasKey(liveSlot.Key) ? 6 : 5);
                        cellCandidates.Add((tier, drive.Priority, driveId, cellId, cellMc));
                    }
                }

                cellCandidates.Sort(static (a, b) =>
                {
                    int cmp = b.PrefTier.CompareTo(a.PrefTier);
                    if (cmp != 0) { return cmp; }
                    cmp = b.Priority.CompareTo(a.Priority);
                    if (cmp != 0) { return cmp; }
                    cmp = a.DriveId.CompareTo(b.DriveId);
                    return cmp != 0 ? cmp : a.CellId.CompareTo(b.CellId);
                });

                for (int i = 0; i < cellCandidates.Count && remaining > 0; i++)
                {
                    var cellMc = cellCandidates[i].CellMc;
                    int fit = cellMc.Cell.Store.GetMaxInsertableCount(liveSlot.Key);
                    int batch = Math.Min(remaining, fit);
                    if (batch <= 0 || !cellMc.Cell.Store.CanInsert(liveSlot.Key, batch)) { continue; }

                    int consumed = XeExternalStorageRegistry.TryConsume(liveSlot, batch);
                    if (consumed <= 0) { break; }

                    if (!cellMc.Cell.Store.TryInsert(liveSlot.Key, condPct, consumed))
                    {
                        XeLog.Error($"External storage transfer failed after consume: {liveSlot.Key.Identifier} x{consumed} (cell={cellMc.CellId})");
                        break;
                    }

                    if (dirtyCells != null)
                    {
                        dirtyCells.Add(cellMc);
                    }
                    else
                    {
                        MarkCellDirtyForSync(cellMc);
                    }
                    totalMoved += consumed;
                    remaining -= consumed;
                    if (!XeExternalStorageRegistry.TryRefreshSlot(in slot, out liveSlot) || liveSlot.CurrentCount <= 0)
                    {
                        break;
                    }
                }
            }

            // Priority 2: fallback to other linked Storage cabinets when cells are full/absent.
            if (!cellsOnly && remaining > 0 && Entity.Spawner != null && _gridLinkedCabinets(gridId) is List<ushort> cabinetIds)
            {
                float? spawnCond = prefab.Health > 0f
                    ? (liveSlot.ConditionRaw ?? prefab.Health * (condPct / 100f))
                    : null;
                int quality = liveSlot.Key.Quality;

                var destCabinets = new List<(int Priority, ushort ContainerId, MountedContainer Mc)>();
                for (int c = 0; c < cabinetIds.Count; c++)
                {
                    ushort cid = cabinetIds[c];
                    if (cid == excludeContainerId) { continue; }
                    if (!ResolveCabinetHostAndConfig(cid, out _, out var cfg) ||
                        cfg.Role != XeBusRole.Storage ||
                        cfg.AccessMode == XeAccessMode.ReadOnly)
                    {
                        continue;
                    }
                    if (!CabinetMatchesPrefab(cfg, prefab)) { continue; }
                    if (!_mountedContainers.TryGetValue(cid, out var mc) || mc.Item.Removed || mc.Container.Inventory == null) { continue; }
                    if (!XePermissionGuard.CanAccessContainer(mc.Container, null, cfg.AllowLockedAutomation)) { continue; }
                    destCabinets.Add((cfg.Priority, cid, mc));
                }

                destCabinets.Sort(static (a, b) =>
                {
                    int cmp = b.Priority.CompareTo(a.Priority);
                    return cmp != 0 ? cmp : a.ContainerId.CompareTo(b.ContainerId);
                });

                int spawnedBudget = Math.Max(0, maxPhysicalSpawns);
                for (int i = 0; i < destCabinets.Count && remaining > 0 && spawnedBudget > 0; i++)
                {
                    var destMc = destCabinets[i].Mc;
                    var destInv = destMc.Container.Inventory;
                    if (destInv == null) { continue; }
                    int canPut = destInv.HowManyCanBePut(prefab, spawnCond);
                    int batch = Math.Min(remaining, Math.Min(canPut, spawnedBudget));
                    if (batch <= 0) { continue; }

                    int consumed = XeExternalStorageRegistry.TryConsume(liveSlot, batch);
                    if (consumed <= 0) { break; }

                    for (int u = 0; u < consumed; u++)
                    {
                        Entity.Spawner.AddItemToSpawnQueue(
                            prefab,
                            destInv,
                            condition: spawnCond,
                            quality: quality,
                            onSpawned: spawned =>
                            {
                                if (spawned != null && !spawned.Removed && spawned.MaxCondition > 0f)
                                {
                                    spawned.Condition = MathHelper.Clamp(spawned.MaxCondition * (condPct / 100f), 0f, spawned.MaxCondition);
                                }
                                XeMissionBridge.NotifyVirtualItemExtractedToWorld(spawned, destInv.Owner?.Submarine, null);
                            },
                            spawnIfInventoryFull: true);
                    }
                    _dirtyQueue.Enqueue(destMc.ContainerId);
                    totalMoved += consumed;
                    remaining -= consumed;
                    spawnedBudget -= consumed;
                    if (!XeExternalStorageRegistry.TryRefreshSlot(in slot, out liveSlot) || liveSlot.CurrentCount <= 0)
                    {
                        break;
                    }
                }
            }

            if (totalMoved > 0)
            {
                if (excludeContainerId != 0)
                {
                    _dirtyQueue.Enqueue(excludeContainerId);
                }
                BumpGridInventoryVersion(gridId);
            }
            return totalMoved;
        }

        private int ReclaimExcessItemsFromCabinet(
            ushort gridId,
            ushort destId,
            Item? hostItem,
            Inventory destInv,
            XeBusConfig cfg,
            (Identifier Identifier, int TargetCount)[] parsedQuota,
            bool reclaimUnlisted,
            int budget,
            HashSet<MountedCell>? dirtyCells)
        {
            if (budget <= 0 || XeExternalStorageRegistry.HasLockedOrUncertainStorage(hostItem)) { return 0; }
            var extSlots = new List<XeExternalStorageSlot>();
            XeExternalStorageRegistry.CollectSlots(hostItem, extSlots);
            if (destInv.IsEmpty() && extSlots.Count == 0) { return 0; }

            bool hasQuota = parsedQuota.Length > 0;
            bool hasFilter = !string.IsNullOrWhiteSpace(cfg.AllowTags) || !string.IsNullOrWhiteSpace(cfg.DenyTags);
            var quotaMap = new Dictionary<Identifier, int>(parsedQuota.Length);
            for (int q = 0; q < parsedQuota.Length; q++)
            {
                quotaMap[parsedQuota[q].Identifier] = parsedQuota[q].TargetCount;
            }

            var items = SnapshotInventoryItems(destInv);
            // Sort highest condition first so fullest items are kept within quota and depleted extras are reclaimed first.
            items.Sort(static (a, b) => b.ConditionPercentage.CompareTo(a.ConditionPercentage));

            var physUsableById = new Dictionary<Identifier, int>();
            var candidatePhysical = new List<Item>(items.Count);
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                if (it == null || it.Removed || it.IsInRemoveQueue || it.Prefab == null) { continue; }
                if (IsDivingSuitLocker(hostItem) && IsDivingSuitItem(it)) { continue; }
                if (!XeItemPolicy.CanMoveAutomatedItem(it, _pendingVirtualRemoveIds, respectAiLock: true, allowExternalStorage: false, isKeyAiLocked: x => IsKeyAiLocked(gridId, XeItemVariantHelper.BuildItemKey(x, out _))))
                {
                    continue;
                }
                candidatePhysical.Add(it);
                if (!IsEmptyDepletableItem(it))
                {
                    var id = it.Prefab.Identifier;
                    physUsableById.TryGetValue(id, out int prev);
                    physUsableById[id] = prev + 1;
                }
            }

            var extVirtById = new Dictionary<Identifier, int>();
            for (int s = 0; s < extSlots.Count; s++)
            {
                var slot = extSlots[s];
                if (slot.CurrentCount <= 0 || slot.ItemPrefab == null) { continue; }
                var id = slot.ItemPrefab.Identifier;
                extVirtById.TryGetValue(id, out int prev);
                extVirtById[id] = prev + slot.CurrentCount;
            }

            var allIds = new HashSet<Identifier>(physUsableById.Keys);
            foreach (var k in extVirtById.Keys) { allIds.Add(k); }

            var virtBudgetById = new Dictionary<Identifier, int>();
            var physBudgetById = new Dictionary<Identifier, int>();
            foreach (var id in allIds)
            {
                bool inQuota = quotaMap.TryGetValue(id, out int target);
                bool matchesFilter = !hasQuota && hasFilter &&
                                     ItemPrefab.Prefabs.TryGet(id, out var pf) &&
                                     pf != null &&
                                     CabinetMatchesPrefab(cfg, pf);
                var policy = XeContainerLogicalStock.EvaluatePickupOutItemPolicy(
                    hasQuota,
                    inQuota,
                    hasFilter,
                    matchesFilter,
                    reclaimUnlisted);
                physUsableById.TryGetValue(id, out int physUsable);
                extVirtById.TryGetValue(id, out int extVirt);
                var plan = hasQuota
                    ? XeContainerLogicalStock.PlanExcessReclaim(physUsable, extVirt, target, policy.IsListed, reclaimUnlisted)
                    : (policy.CanReclaimAsUnlisted
                        ? new XeExcessReclaimPlan(extVirt, physUsable)
                        : default);
                if (plan.VirtualToReclaim > 0) { virtBudgetById[id] = plan.VirtualToReclaim; }
                if (plan.PhysicalToReclaim > 0) { physBudgetById[id] = plan.PhysicalToReclaim; }
            }

            var remainingVirtualBySlot = BuildVirtualCountBySlot(extSlots);
            int moved = 0;

            // Step 1 (Virtual-First): drain external virtual overflow before touching any physical anchor.
            const int MaxVirtualDrainPerReclaim = 1024;
            for (int s = 0; s < extSlots.Count && moved < MaxVirtualDrainPerReclaim; s++)
            {
                var slot = extSlots[s];
                if (slot.CurrentCount <= 0 || slot.ItemPrefab == null) { continue; }
                var id = slot.ItemPrefab.Identifier;
                if (!virtBudgetById.TryGetValue(id, out int virtNeed) || virtNeed <= 0) { continue; }

                int take = Math.Min(Math.Min(slot.CurrentCount, virtNeed), MaxVirtualDrainPerReclaim - moved);
                int drained = TryTransferExternalSlotUnitsToGrid(gridId, destId, slot, take, dirtyCells, cellsOnly: false, maxPhysicalSpawns: Math.Max(0, budget));
                if (drained > 0)
                {
                    virtBudgetById[id] = virtNeed - drained;
                    DecrementVirtualCountBySlot(remainingVirtualBySlot, slot.PhysicalSlotIndex, drained);
                    moved += drained;
                }
            }

            // Step 2 (Physical-Last): reclaim excess/depleted physical anchors only when slot virtual count is 0.
            var keptUsableById = new Dictionary<Identifier, int>();
            var toReclaim = new List<Item>();
            int physMoved = 0;
            for (int i = 0; i < candidatePhysical.Count && physMoved < budget; i++)
            {
                var it = candidatePhysical[i];
                if (HasRemainingVirtualAtSlot(remainingVirtualBySlot, destInv.FindIndex(it))) { continue; }
                var id = it.Prefab.Identifier;
                if (IsEmptyDepletableItem(it))
                {
                    bool allowEmptyReclaim = hasQuota
                        ? XeTagFilter.ShouldReclaimExcess(quotaMap, reclaimUnlisted, id, isEmptyDepletable: true, keptUsableById)
                        : (reclaimUnlisted && !CabinetMatchesItem(cfg, it));
                    if (allowEmptyReclaim)
                    {
                        toReclaim.Add(it);
                        physMoved++;
                    }
                    continue;
                }

                if (physBudgetById.TryGetValue(id, out int physNeed) && physNeed > 0)
                {
                    toReclaim.Add(it);
                    physBudgetById[id] = physNeed - 1;
                    physMoved++;
                }
            }

            for (int i = 0; i < toReclaim.Count; i++)
            {
                if (TryInsertItemIntoGrid(gridId, toReclaim[i], actor: null, excludeContainerId: destId, out _))
                {
                    moved++;
                }
            }
            return moved;
        }

        private readonly List<(int Priority, ushort CabinetId, ushort GridId, XeBusConfig Config)> _bufferCabinetsScratch = new();
        private readonly List<XeExternalStorageSlot> _bufferExtSlotsScratch = new();
        private readonly List<Item> _bufferStackItemsScratch = new();
        private readonly List<(int Priority, ushort CabinetId, ushort GridId, XeBusConfig Config)> _pickupCabinetsScratch = new();
        private readonly HashSet<MountedCell> _pickupDirtyCellsScratch = new();
        private readonly Dictionary<ushort, (int FreeSlots, Dictionary<(Identifier Id, int Quality, int Cond10), int> StackSpace)> _pickupDestSlotTrackersScratch = new();
        private readonly Dictionary<string, (Identifier Identifier, int TargetCount)[]> _parsedQuotaCache = new(StringComparer.Ordinal);

        private (Identifier Identifier, int TargetCount)[] GetCachedParsedQuotas(string? rawQuota)
        {
            if (string.IsNullOrWhiteSpace(rawQuota)) { return Array.Empty<(Identifier Identifier, int TargetCount)>(); }
            if (_parsedQuotaCache.TryGetValue(rawQuota, out var cached))
            {
                return cached;
            }
            if (_parsedQuotaCache.Count > 256)
            {
                _parsedQuotaCache.Clear();
            }
            var parsed = XeTagFilter.ParseStockQuota(rawQuota);
            _parsedQuotaCache[rawQuota] = parsed;
            return parsed;
        }

        private void ProcessBufferInTick()
        {
            if (_cachedBufferInCabinets.Count == 0) { return; }

            var bufferCabinets = _bufferCabinetsScratch;
            bufferCabinets.Clear();
            for (int i = 0; i < _cachedBufferInCabinets.Count; i++)
            {
                var (gridId, cabinetId) = _cachedBufferInCabinets[i];
                if (!ResolveCabinetHostAndConfig(cabinetId, out _, out var cfg) ||
                    cfg.Role != XeBusRole.BufferIn ||
                    cfg.AccessMode == XeAccessMode.WriteOnly)
                {
                    continue;
                }
                bufferCabinets.Add((cfg.Priority, cabinetId, gridId, cfg));
            }

            if (bufferCabinets.Count == 0) { return; }

            bufferCabinets.Sort(static (a, b) =>
            {
                int prioCmp = b.Priority.CompareTo(a.Priority);
                return prioCmp != 0 ? prioCmp : a.CabinetId.CompareTo(b.CabinetId);
            });

            int stacksMoved = 0;
            EnterMountsScope();
            try
            {
                for (int b = 0; b < bufferCabinets.Count && stacksMoved < MaxBufferInStacksPerTick; b++)
                {
                    var (_, containerId, gridId, cfg) = bufferCabinets[b];
                    if (!_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { continue; }
                    if (mc.Item.HasTag(Tags.DontSellItems)) { continue; }
                    if (IsContainerSelectedByAnyCharacter(mc.Item)) { continue; }

                    var inv = mc.Container.Inventory;
                    if (inv == null) { continue; }

                    if (XeExternalStorageRegistry.HasLockedOrUncertainStorage(mc.Item)) { continue; }
                    var extSlots = _bufferExtSlotsScratch;
                    extSlots.Clear();
                    XeExternalStorageRegistry.CollectSlots(mc.Item, extSlots);
                    if (inv.IsEmpty() && extSlots.Count == 0) { continue; }
                    var remainingVirtualBySlot = BuildVirtualCountBySlot(extSlots);

                    // Step 1: Drain matching external virtual overflow slots first so VirtualCount hits 0 before physical anchors move.
                    for (int s = 0; s < extSlots.Count && stacksMoved < MaxBufferInStacksPerTick; s++)
                    {
                        var ext = extSlots[s];
                        if (ext.CurrentCount <= 0 || ext.ItemPrefab == null) { continue; }
                        if (!CabinetMatchesPrefab(cfg, ext.ItemPrefab)) { continue; }
                        int drained = TryTransferExternalSlotUnitsToGrid(gridId, containerId, ext, ext.CurrentCount, dirtyCells: null, cellsOnly: false);
                        if (drained > 0)
                        {
                            DecrementVirtualCountBySlot(remainingVirtualBySlot, ext.PhysicalSlotIndex, drained);
                            stacksMoved++;
                        }
                    }

                    for (int slot = 0; slot < inv.Capacity && stacksMoved < MaxBufferInStacksPerTick; slot++)
                    {
                        if (inv.IsSlotEmpty(slot) || !XeExternalStorageRegistry.CanMutatePhysicalSlot(mc.Item, slot, remainingVirtualBySlot)) { continue; }

                        var stackItems = _bufferStackItemsScratch;
                        stackItems.Clear();
                        using (var slotSnap = XeInventorySnapshot.SnapshotSlot(inv, slot))
                        {
                            for (int si = 0; si < slotSnap.Count; si++)
                            {
                                var it = slotSnap[si];
                                if (XeItemPolicy.CanMoveAutomatedItem(it, _pendingVirtualRemoveIds, respectAiLock: true, allowExternalStorage: false, isKeyAiLocked: x => IsKeyAiLocked(gridId, XeItemVariantHelper.BuildItemKey(x, out _))) && CabinetMatchesItem(cfg, it))
                                {
                                    stackItems.Add(it);
                                }
                            }
                        }

                        if (stackItems.Count == 0) { continue; }

                        bool movedAnyFromStack = false;
                        for (int i = 0; i < stackItems.Count; i++)
                        {
                            var it = stackItems[i];
                            if (it.Removed) { continue; }

                            // If a BufferIn container holds a non-empty cargo crate (e.g. unitloaddevice -> metalcrate),
                            // unpack the crate contents directly into the network instead of storing the whole crate into L2 Vault.
                            if (IsSafeAutoUnpackCrate(it) && it.OwnInventory is { } crateInv && !crateInv.IsEmpty())
                            {
                                var crateChildren = SnapshotInventoryItems(crateInv);
                                for (int c = 0; c < crateChildren.Count; c++)
                                {
                                    var child = crateChildren[c];
                                    if (!XeItemPolicy.CanMoveAutomatedItem(child, _pendingVirtualRemoveIds, respectAiLock: true, allowExternalStorage: false, isKeyAiLocked: x => IsKeyAiLocked(gridId, XeItemVariantHelper.BuildItemKey(x, out _))))
                                    {
                                        continue;
                                    }
                                    if (TryInsertItemIntoGrid(gridId, child, actor: null, excludeContainerId: containerId, out _))
                                    {
                                        movedAnyFromStack = true;
                                        stacksMoved++;
                                        if (stacksMoved >= MaxBufferInStacksPerTick) { break; }
                                    }
                                }
                                // Keep the crate itself in BufferIn while it still has items; once empty, leave it to avoid Vault bloat.
                                continue;
                            }

                            if (TryInsertItemIntoGrid(gridId, it, actor: null, excludeContainerId: containerId, out _))
                            {
                                movedAnyFromStack = true;
                            }
                        }

                        if (movedAnyFromStack && stacksMoved < MaxBufferInStacksPerTick)
                        {
                            stacksMoved++;
                        }
                    }
                }
            }
            finally
            {
                ExitMountsScope();
            }
        }

        private void ProcessDeconstructorAutoReturnTick()
        {
            // xe-physical-only: scans vanilla Deconstructor OutputContainer physical slots only (allowExternalStorage: false).
            if (_boundNetwork == null) { return; }
            var grids = _boundNetwork.GetAllGrids();
            if (grids.Count == 0) { return; }

            int stacksMoved = 0;
            EnterMountsScope();
            try
            {
                for (int g = 0; g < grids.Count && stacksMoved < MaxBufferInStacksPerTick; g++)
                {
                    var grid = grids[g];
                    if (!grid.IsOnline || grid.OnlineDeconstructorIds.Count == 0) { continue; }
                    if (!IsDeconstructorAutoReturnEnabledForGrid(grid)) { continue; }

                    for (int d = 0; d < grid.OnlineDeconstructorIds.Count && stacksMoved < MaxBufferInStacksPerTick; d++)
                    {
                        ushort deconId = grid.OnlineDeconstructorIds[d];
                        if (XeServices.Automation?.IsMachineBusyByAutomation(deconId) == true) { continue; }
                        if (Entity.FindEntityByID(deconId) is not Item deconItem || deconItem.Removed) { continue; }
                        if (!XeLinkerComponent.TryGetVanillaDeconstructor(deconItem, out var deconComp) || deconComp is not { OutputContainer.Inventory: { } outInv }) { continue; }
                        if (outInv.IsEmpty()) { continue; }

                        using var snap = XeInventorySnapshot.SnapshotAll(outInv);
                        for (int i = 0; i < snap.Count && stacksMoved < MaxBufferInStacksPerTick; i++)
                        {
                            var it = snap[i];
                            if (!XeItemPolicy.CanMoveAutomatedItem(
                                    it,
                                    _pendingVirtualRemoveIds,
                                    respectAiLock: true,
                                    allowExternalStorage: false,
                                    isKeyAiLocked: x => IsKeyAiLocked(grid.GridId, XeItemVariantHelper.BuildItemKey(x, out _))))
                            {
                                continue;
                            }
                            if (TryInsertItemIntoGrid(grid.GridId, it, actor: null, excludeContainerId: deconId, out _))
                            {
                                stacksMoved++;
                            }
                        }
                    }
                }
            }
            finally
            {
                ExitMountsScope();
            }
        }

        private static bool IsDeconstructorAutoReturnEnabledForGrid(XeGridSnapshot grid)
        {
            if (grid.ControllerId == 0) { return false; }
            if (Entity.FindEntityByID(grid.ControllerId) is Item ctrlItem &&
                !ctrlItem.Removed &&
                ctrlItem.GetComponent<XeControllerComponent>() is { } ctrl)
            {
                return ctrl.AutoReturnDeconOutput;
            }
            return false;
        }
    }
}
