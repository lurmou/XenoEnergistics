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
        public XeCommandResult ExecuteUpdateDriveConfig(Character? actor, ushort driveId, XeDriveConfig config)
        {
            EnsureNetworkBound();
            if (config == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            var driveItem = Entity.FindEntityByID(driveId) as Item;
            var drive = driveItem?.GetComponent<XeDriveComponent>();
            if (driveItem == null || driveItem.Removed || drive == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            if (actor != null)
            {
                if (!ValidateActorBase(actor, out var fail))
                {
                    return fail;
                }
                if (!ValidateActorReachAndTeam(actor, driveItem, out fail) &&
                    !CanActorAccessDriveViaTerminal(actor, driveId))
                {
                    return fail;
                }

                var driveGrid = _boundNetwork?.GetGridForEntity(driveId);
                if (driveGrid != null && !_boundNetwork!.HasAdminPermission(actor, driveGrid.GridId))
                {
                    return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
                }
            }

            drive.ApplyConfig(config);
            ReconcileMountsSafe();
            FlushDirtyContainers();
            _interestTracker.MarkAllViewersNeedSnapshot();
            OnDriveConfigSynced?.Invoke(driveId, drive.GetConfig());

            return XeCommandResult.Ok(0, "xe.msg.driveupdated");
        }

        public XeCommandResult ExecuteUpdateBusConfig(Character? actor, ushort busId, XeBusConfig config)
        {
            EnsureNetworkBound();
            if (config == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            if (!ValidateCabinetRuleInteraction(actor, busId, out var hostCtrl, out _, out var fail))
            {
                return fail;
            }

            var hostGrid = _boundNetwork?.GetGridForEntity(hostCtrl!.Item.ID);
            if (actor != null && hostGrid != null && !_boundNetwork!.HasAdminPermission(actor, hostGrid.GridId))
            {
                return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
            }

            hostCtrl!.SetCabinetConfig(busId, config);
            _pickupOutBackoff.Remove(busId);

            // AccessMode / Role changes can affect which containers are visible in terminal accounting.
            ReconcileMountsSafe();
            var appliedCfg = hostCtrl.GetCabinetConfig(busId);
            if (appliedCfg.Role == XeBusRole.PickupOut && appliedCfg.AccessMode != XeAccessMode.ReadOnly && hostGrid != null)
            {
                // Run immediately including Pass 2 excess reclaim when user actively edits rules in the Quick-Rule popup.
                int moved = RebalanceCabinetOnGrid(hostGrid.GridId, busId, appliedCfg, maxMoves: 16, respectSelection: false);
                if (moved > 0)
                {
                    _interestTracker.MarkAllViewersNeedSnapshot();
                }
            }
            FlushDirtyContainers();

            OnBusConfigSynced?.Invoke(busId, appliedCfg, new[] { busId });

            return XeCommandResult.Ok(0, "xe.msg.busupdated");
        }

        public XeCommandResult ExecuteAutoZoneBus(Character? actor, ushort busId)
        {
            EnsureNetworkBound();
            if (!ValidateCabinetRuleInteraction(actor, busId, out var hostCtrl, out var cabinetItem, out var fail))
            {
                return fail;
            }

            if (actor != null && _boundNetwork?.GetGridForEntity(hostCtrl!.Item.ID) is { } hostGrid && !_boundNetwork.HasAdminPermission(actor, hostGrid.GridId))
            {
                return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
            }

            var container = cabinetItem?.GetComponent<ItemContainer>();
            if (container == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            string computed = AutoZoningService.ComputeAllowTags(new[] { container });
            var updatedCfg = hostCtrl!.GetCabinetConfig(busId);
            if (!string.IsNullOrEmpty(computed))
            {
                updatedCfg.AllowTags = computed;
                hostCtrl.SetCabinetConfig(busId, updatedCfg);
            }

            OnBusConfigSynced?.Invoke(busId, hostCtrl.GetCabinetConfig(busId), new[] { busId });
            return XeCommandResult.Ok(0, "xe.msg.autozoned");
        }

        public XeCommandResult ExecuteBulkAutoZone(Character? actor, ushort terminalId)
        {
            EnsureNetworkBound();
            if (!ValidateTerminalInteraction(actor, terminalId, out _, out var grid, out var fail))
            {
                return fail;
            }
            if (grid == null)
            {
                return XeCommandResult.Fail(XeResultCode.NetworkOffline, "xe.result.networkoffline");
            }
            if (actor != null && _boundNetwork != null && !_boundNetwork.HasAdminPermission(actor, grid.GridId))
            {
                return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
            }

            int updated = 0;
            var linkedIds = _gridLinkedCabinets(grid.GridId);
            if (linkedIds != null)
            {
                for (int i = 0; i < linkedIds.Count; i++)
                {
                    ushort cabId = linkedIds[i];
                    if (!ResolveCabinetHostAndConfig(cabId, out var hostCtrl, out var cfg) || hostCtrl == null) { continue; }
                    // Only fill unconfigured cabinets — never overwrite custom AllowTags/DenyTags.
                    if (!string.IsNullOrWhiteSpace(cfg.AllowTags) || !string.IsNullOrWhiteSpace(cfg.DenyTags)) { continue; }
                    if (Entity.FindEntityByID(cabId) is not Item cabItem || cabItem.Removed) { continue; }
                    if (cabItem.GetComponent<ItemContainer>() is not { } cont) { continue; }

                    string computed = AutoZoningService.ComputeAllowTags(new[] { cont });
                    if (string.IsNullOrWhiteSpace(computed)) { continue; }
                    cfg.AllowTags = computed;
                    hostCtrl.SetCabinetConfig(cabId, cfg);
                    OnBusConfigSynced?.Invoke(cabId, hostCtrl.GetCabinetConfig(cabId), new[] { cabId });
                    updated++;
                }
            }

            if (updated > 0)
            {
                _interestTracker.MarkAllViewersNeedSnapshot();
            }
            return XeCommandResult.Ok(updated, "xe.msg.bulkautozoned");
        }

        public XeCommandResult ExecuteRebalanceCabinet(Character? actor, ushort busId)
        {
            const int MaxRebalanceMoves = 32;
            EnsureNetworkBound();
            if (!ValidateCabinetRuleInteraction(actor, busId, out var hostCtrl, out var cabinetItem, out var fail))
            {
                return fail;
            }

            if (hostCtrl == null || cabinetItem == null || _boundNetwork?.GetGridForEntity(hostCtrl.Item.ID) is not { } hostGrid)
            {
                return XeCommandResult.Fail(XeResultCode.NetworkOffline, "xe.result.networkoffline");
            }

            if (actor != null && !_boundNetwork.HasAdminPermission(actor, hostGrid.GridId))
            {
                return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
            }

            var container = cabinetItem.GetComponent<ItemContainer>();
            var destInv = container?.Inventory;
            if (container == null || destInv == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            var cfg = hostCtrl.GetCabinetConfig(busId);
            int moved = RebalanceCabinetOnGrid(hostGrid.GridId, busId, cfg, maxMoves: MaxRebalanceMoves, respectSelection: false);

            _pickupOutBackoff.Remove(busId);
            FlushDirtyContainers();
            _interestTracker.MarkAllViewersNeedSnapshot();
            return XeCommandResult.Ok(moved, "xe.msg.rebalanced");
        }

        public void GetDockCabinetStats(ushort gridId, out int bufferInCabinets, out int bufferInStacks, out int pickupOutCabinets)
        {
            bufferInCabinets = 0;
            bufferInStacks = 0;
            pickupOutCabinets = 0;

            for (int i = 0; i < _cachedBufferInCabinets.Count; i++)
            {
                var (gId, cabId) = _cachedBufferInCabinets[i];
                if (gId != gridId) { continue; }
                if (!ResolveCabinetHostAndConfig(cabId, out _, out var cfg) || cfg.Role != XeBusRole.BufferIn) { continue; }
                bufferInCabinets++;
                if (_mountedContainers.TryGetValue(cabId, out var mc) && mc.Item != null && !mc.Item.Removed)
                {
                    var inv = mc.Container?.Inventory;
                    if (inv != null)
                    {
                        for (int s = 0; s < inv.Capacity; s++)
                        {
                            var it = inv.GetItemAt(s);
                            if (it != null && !it.Removed) { bufferInStacks++; }
                        }
                    }
                    var extSlots = new List<XeExternalStorageSlot>();
                    XeExternalStorageRegistry.CollectSlots(mc.Item, extSlots);
                    for (int e = 0; e < extSlots.Count; e++)
                    {
                        if (extSlots[e].CurrentCount > 0) { bufferInStacks++; }
                    }
                }
            }

            for (int i = 0; i < _cachedPickupOutCabinets.Count; i++)
            {
                var (gId, cabId) = _cachedPickupOutCabinets[i];
                if (gId != gridId) { continue; }
                if (!ResolveCabinetHostAndConfig(cabId, out _, out var cfg) || cfg.Role != XeBusRole.PickupOut) { continue; }
                pickupOutCabinets++;
            }
        }

        public void ExecuteDockTransferOnGrid(ushort gridId, bool unloadBufferIn, bool refillPickupOut, int maxMoves, out int moved)
        {
            moved = 0;
            if (maxMoves <= 0) { return; }

            var targets = new List<(int Priority, ushort BusId, XeBusConfig Config)>();
            if (unloadBufferIn)
            {
                for (int i = 0; i < _cachedBufferInCabinets.Count; i++)
                {
                    var (gId, cabId) = _cachedBufferInCabinets[i];
                    if (gId != gridId) { continue; }
                    if (!ResolveCabinetHostAndConfig(cabId, out _, out var cfg) ||
                        cfg.Role != XeBusRole.BufferIn ||
                        cfg.AccessMode == XeAccessMode.WriteOnly)
                    {
                        continue;
                    }
                    targets.Add((cfg.Priority, cabId, cfg));
                }
            }
            if (refillPickupOut)
            {
                for (int i = 0; i < _cachedPickupOutCabinets.Count; i++)
                {
                    var (gId, cabId) = _cachedPickupOutCabinets[i];
                    if (gId != gridId) { continue; }
                    if (!ResolveCabinetHostAndConfig(cabId, out _, out var cfg) ||
                        cfg.Role != XeBusRole.PickupOut ||
                        cfg.AccessMode == XeAccessMode.ReadOnly)
                    {
                        continue;
                    }
                    targets.Add((cfg.Priority, cabId, cfg));
                }
            }

            if (targets.Count == 0) { return; }
            targets.Sort(static (a, b) =>
            {
                int cmp = b.Priority.CompareTo(a.Priority);
                return cmp != 0 ? cmp : a.BusId.CompareTo(b.BusId);
            });

            EnterMountsScope();
            try
            {
                for (int i = 0; i < targets.Count && moved < maxMoves; i++)
                {
                    int budget = maxMoves - moved;
                    int delta = RebalanceCabinetOnGrid(gridId, targets[i].BusId, targets[i].Config, maxMoves: budget, respectSelection: false);
                    moved += delta;
                    _pickupOutBackoff.Remove(targets[i].BusId);
                }
            }
            finally
            {
                ExitMountsScope();
            }

            FlushDirtyContainers();
            FlushDirtyCellAccounting();
            _interestTracker.MarkAllViewersNeedSnapshot();
        }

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
                if (!XeDebugMode.Enabled && !fbCont.HasRequiredItems(null, addMessage: false)) { return 0; }
                return RebalanceCabinetCore(gridId, busId, fbCont, fbCont.Inventory, cfg, maxMoves, respectSelection);
            }
            var container = destMc.Container;
            var destInv = container?.Inventory;
            if (container == null || destInv == null) { return 0; }
            if (!XeDebugMode.Enabled && !container.HasRequiredItems(null, addMessage: false)) { return 0; }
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
                    if (!XeDebugMode.Enabled && !mc.Container.HasRequiredItems(null, addMessage: false)) { continue; }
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
                        (XeDebugMode.Enabled || destMc.Container.HasRequiredItems(null, addMessage: false)))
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
                    if (!XeDebugMode.Enabled && !destMc.Container.HasRequiredItems(null, addMessage: false)) { continue; }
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
                    if (!XeDebugMode.Enabled && !srcMc.Container.HasRequiredItems(null, addMessage: false)) { continue; }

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

            void CollectFromContainer(ushort contId)
            {
                if (!_mountedContainers.TryGetValue(contId, out var mc) || mc.Item.Removed) { return; }
                bool samePoweredStation = MatchesSameStationKind(mc.Item) && IsStationPowered(mc.Item);
                if (samePoweredStation) { return; }
                if (IsContainerSelectedByAnyCharacter(mc.Item)) { return; }
                if (!XeDebugMode.Enabled && !mc.Container.HasRequiredItems(null, addMessage: false)) { return; }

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
                    CollectFromContainer(cabinetId);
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
