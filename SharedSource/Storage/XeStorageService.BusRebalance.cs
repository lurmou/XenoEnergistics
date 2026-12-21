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
            if (appliedCfg.Role == XeBusRole.PickupOut && hostGrid != null)
            {
                int moved = RebalanceCabinetOnGrid(hostGrid.GridId, busId, appliedCfg, maxMoves: 16, respectSelection: true);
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

        private int RebalanceCabinetOnGrid(ushort gridId, ushort busId, XeBusConfig cfg, int maxMoves, bool respectSelection = false)
        {
            if (maxMoves <= 0) { return 0; }
            if (!_mountedContainers.TryGetValue(busId, out var destMc) || destMc.Item.Removed)
            {
                if (Entity.FindEntityByID(busId) is not Item cabItem || cabItem.Removed ||
                    cabItem.GetComponent<ItemContainer>() is not { } fbCont || fbCont.Inventory == null)
                {
                    return 0;
                }
                return RebalanceCabinetCore(gridId, busId, fbCont, fbCont.Inventory, cfg, maxMoves, respectSelection);
            }
            var container = destMc.Container;
            var destInv = container?.Inventory;
            if (container == null || destInv == null) { return 0; }
            if (!XeDebugMode.Enabled && !container.HasRequiredItems(null, addMessage: false)) { return 0; }
            return RebalanceCabinetCore(gridId, busId, container, destInv, cfg, maxMoves, respectSelection);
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
                    var items = SnapshotInventoryItems(destInv);
                    var keepRules = XeTagFilter.ParseKeepList(cfg.KeepList);
                    var keepSeen = keepRules.Length > 0 ? new Dictionary<Identifier, int>() : null;
                    items.Sort(static (a, b) => b.ConditionPercentage.CompareTo(a.ConditionPercentage));
                    for (int i = 0; i < items.Count && moved < maxMoves; i++)
                    {
                        var it = items[i];
                        if (it == null || it.Removed || it.IsInRemoveQueue || it.Prefab == null) { continue; }
                        if (it.HasTag(DontTakeTag) || it.OrderedToBeIgnored || it.HasTag(Tags.IgnoredByAI) || _pendingVirtualRemoveIds.Contains(it.ID) || XeMissionBridge.IsProtectedMissionItem(it) || XeExternalStorageRegistry.IsExternalStorageItem(it)) { continue; }
                        if (keepSeen != null && XeTagFilter.ShouldKeepInCabinet(keepRules, cfg.InvertKeepList, it.Prefab.Identifier, it.Prefab.Category, it.Prefab.Tags, keepSeen))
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
            var parsedQuota = XeTagFilter.ParseStockQuota(cfg.StockQuota);
            bool hasAllow = !string.IsNullOrWhiteSpace(cfg.AllowTags);
            bool hasQuota = parsedQuota.Length > 0;

            // Pass 1a: evict 0% empty depletable items back to main storage whenever quota or EvictEmptyItems is active
            if ((hasQuota || cfg.EvictEmptyItems) && !destInv.IsEmpty())
            {
                var toEvict = new List<Item>();
                foreach (var it in destInv.AllItems)
                {
                    if (IsEmptyDepletableItem(it) &&
                        !it.HasTag(DontTakeTag) &&
                        !it.OrderedToBeIgnored &&
                        !it.HasTag(Tags.IgnoredByAI) &&
                        !_pendingVirtualRemoveIds.Contains(it.ID) &&
                        !XeMissionBridge.IsProtectedMissionItem(it) &&
                        !XeExternalStorageRegistry.IsExternalStorageItem(it))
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
            if (hasQuota && !isSelected && moved < maxMoves && !destInv.IsEmpty())
            {
                float refillCutoffPct = GetGridRefillCutoffPct(gridId);
                var quotaIds = new HashSet<Identifier>();
                for (int q = 0; q < parsedQuota.Length; q++)
                {
                    quotaIds.Add(parsedQuota[q].Identifier);
                }

                var snapshot = SnapshotInventoryItems(destInv);
                var singleDeficit = new Dictionary<Identifier, int>(1);
                for (int s = 0; s < snapshot.Count && moved < maxMoves; s++)
                {
                    var it = snapshot[s];
                    if (it == null || it.Removed || it.IsInRemoveQueue || it.Prefab == null) { continue; }
                    if (it.MaxCondition <= 0f || it.ConditionPercentage >= refillCutoffPct) { continue; }
                    if (!quotaIds.Contains(it.Prefab.Identifier)) { continue; }
                    if (it.HasTag(DontTakeTag) || it.OrderedToBeIgnored || it.HasTag(Tags.IgnoredByAI) ||
                        _pendingVirtualRemoveIds.Contains(it.ID) || XeMissionBridge.IsProtectedMissionItem(it) ||
                        XeExternalStorageRegistry.IsExternalStorageItem(it))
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

            // Pass 2: auto-reclaim excess/unlisted items only when cabinet is not open
            if (!isSelected && cfg.AutoReclaimExcess && moved < maxMoves && !destInv.IsEmpty() && (hasQuota || cfg.ReclaimUnlisted))
            {
                moved += ReclaimExcessItemsFromCabinet(gridId, destId, destInv, parsedQuota, cfg.ReclaimUnlisted, maxMoves - moved);
            }

            // Pass 3: restock deficits regardless of whether the cabinet is open
            if (moved < maxMoves &&
                !destInv.IsFull(takeStacksIntoAccount: true) &&
                (hasAllow || hasQuota))
            {
                Dictionary<Identifier, int>? quotaDeficit = null;
                if (hasQuota)
                {
                    quotaDeficit = new Dictionary<Identifier, int>(parsedQuota.Length);
                    AccumulatePickupOutQuotaDeficits(destInv, parsedQuota, quotaDeficit);
                }

                if (quotaDeficit == null || quotaDeficit.Count > 0)
                {
                    bool requireUsable = hasQuota || cfg.EvictEmptyItems;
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
                                    spawnIfInventoryFull: false);
                            }
                        }

                        destSlotTrackers[destId] = slotTracker;
                    }
                }
            }

            return moved;
        }

        private int ReclaimExcessItemsFromCabinet(
            ushort gridId,
            ushort destId,
            Inventory destInv,
            (Identifier Identifier, int TargetCount)[] parsedQuota,
            bool reclaimUnlisted,
            int budget)
        {
            if (budget <= 0 || destInv.IsEmpty()) { return 0; }
            var quotaMap = new Dictionary<Identifier, int>(parsedQuota.Length);
            for (int q = 0; q < parsedQuota.Length; q++)
            {
                quotaMap[parsedQuota[q].Identifier] = parsedQuota[q].TargetCount;
            }

            var items = SnapshotInventoryItems(destInv);
            // Sort highest condition first so fullest items are kept within quota and depleted extras are reclaimed first.
            items.Sort(static (a, b) => b.ConditionPercentage.CompareTo(a.ConditionPercentage));

            var keptUsableById = new Dictionary<Identifier, int>();
            var toReclaim = new List<Item>();
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                if (it == null || it.Removed || it.IsInRemoveQueue || it.Prefab == null) { continue; }
                if (it.HasTag(DontTakeTag) || it.OrderedToBeIgnored || it.HasTag(Tags.IgnoredByAI) || _pendingVirtualRemoveIds.Contains(it.ID) || XeMissionBridge.IsProtectedMissionItem(it) || XeExternalStorageRegistry.IsExternalStorageItem(it))
                {
                    continue;
                }
                if (XeTagFilter.ShouldReclaimExcess(quotaMap, reclaimUnlisted, it.Prefab.Identifier, IsEmptyDepletableItem(it), keptUsableById))
                {
                    toReclaim.Add(it);
                    if (toReclaim.Count >= budget) { break; }
                }
            }

            int moved = 0;
            for (int i = 0; i < toReclaim.Count && moved < budget; i++)
            {
                if (TryInsertItemIntoGrid(gridId, toReclaim[i], actor: null, excludeContainerId: destId, out _))
                {
                    moved++;
                }
            }
            return moved;
        }

        private void ProcessBufferInTick()
        {
            if (_cachedBufferInCabinets.Count == 0) { return; }

            var bufferCabinets = new List<(int Priority, ushort CabinetId, ushort GridId, XeBusConfig Config)>(_cachedBufferInCabinets.Count);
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
                    if (IsContainerSelectedByAnyCharacter(mc.Item)) { continue; }

                    var inv = mc.Container.Inventory;
                    if (inv == null || inv.IsEmpty()) { continue; }

                    for (int slot = 0; slot < inv.Capacity && stacksMoved < MaxBufferInStacksPerTick; slot++)
                    {
                        if (inv.IsSlotEmpty(slot)) { continue; }

                        var stackItems = new List<Item>();
                        foreach (var it in inv.GetItemsAt(slot))
                        {
                            if (it != null && !it.Removed && !it.IsInRemoveQueue && !it.OrderedToBeIgnored && !it.HasTag(Tags.IgnoredByAI) && !XeVaultSerializer.IsExternalVirtualStorageItem(it) && CabinetMatchesItem(cfg, it))
                            {
                                stackItems.Add(it);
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
                                    if (child.Removed || child.IsInRemoveQueue || child.OrderedToBeIgnored || child.HasTag(Tags.IgnoredByAI) || child.HasTag(DontTakeTag) || XeVaultSerializer.IsExternalVirtualStorageItem(child))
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

            var pickupCabinets = new List<(int Priority, ushort CabinetId, ushort GridId, XeBusConfig Config)>(_cachedPickupOutCabinets.Count);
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
                if (!hasAllow && !hasQuota && !cfg.EvictEmptyItems && !hasReclaim) { continue; }
                pickupCabinets.Add((cfg.Priority, cabinetId, gridId, cfg));
            }

            if (pickupCabinets.Count == 0) { return; }

            pickupCabinets.Sort(static (a, b) =>
            {
                int prioCmp = b.Priority.CompareTo(a.Priority);
                return prioCmp != 0 ? prioCmp : a.CabinetId.CompareTo(b.CabinetId);
            });

            int moved = 0;
            var dirtyCells = new HashSet<MountedCell>();
            var destSlotTrackers = new Dictionary<ushort, (int FreeSlots, Dictionary<(Identifier Id, int Quality, int Cond10), int> StackSpace)>();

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

                    var quotas = XeTagFilter.ParseStockQuota(cfg.StockQuota);
                    if (quotas.Length == 0) { continue; }

                    if (!_mountedContainers.TryGetValue(cabinetId, out var destMc) || destMc.Item.Removed) { continue; }
                    var destInv = destMc.Container.Inventory;
                    if (destInv == null) { continue; }
                    if (!XeDebugMode.Enabled && !destMc.Container.HasRequiredItems(null, addMessage: false)) { continue; }
                    AccumulatePickupOutQuotaDeficits(destInv, quotas, result);
                }
            }
            finally
            {
                ExitMountsScope();
            }

            return result;
        }

        private static void AccumulatePickupOutQuotaDeficits(
            Inventory destInv,
            IReadOnlyList<(Identifier Identifier, int TargetCount)> quotas,
            Dictionary<Identifier, int> destination)
        {
            if (quotas.Count == 0) { return; }

            var currentUsable = new Dictionary<Identifier, int>();
            foreach (var it in destInv.AllItems)
            {
                if (it == null || it.Removed || IsEmptyDepletableItem(it)) { continue; }
                var id = it.Prefab.Identifier;
                currentUsable.TryGetValue(id, out int cur);
                currentUsable[id] = cur + 1;
            }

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
                    if (srcInv == null || srcInv.IsEmpty()) { continue; }

                    for (int slot = 0; slot < srcInv.Capacity; slot++)
                    {
                        foreach (var item in srcInv.GetItemsAt(slot))
                        {
                            if (item == null || item.Removed || XeExternalStorageRegistry.IsExternalStorageItem(item)) { continue; }
                            if (requireUsable && IsEmptyDepletableItem(item)) { continue; }
                            if (quotaDeficit != null
                                ? (!quotaDeficit.TryGetValue(item.Prefab.Identifier, out int need) || need <= 0)
                                : !CabinetMatchesItem(pickupConfig, item))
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
                    if (srcInv == null || srcInv.IsEmpty()) { continue; }

                    for (int slot = 0; slot < srcInv.Capacity; slot++)
                    {
                        foreach (var item in srcInv.GetItemsAt(slot))
                        {
                            if (item == null || item.Removed || XeExternalStorageRegistry.IsExternalStorageItem(item)) { continue; }
                            if (requireUsable && IsEmptyDepletableItem(item)) { continue; }
                            if (quotaDeficit != null
                                ? (!quotaDeficit.TryGetValue(item.Prefab.Identifier, out int need) || need <= 0)
                                : !CabinetMatchesItem(pickupConfig, item))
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
                            if (!ItemPrefab.Prefabs.TryGet(key.Identifier, out var prefab) || prefab == null) { continue; }
                            if (quotaDeficit != null
                                ? (!quotaDeficit.TryGetValue(key.Identifier, out int need) || need <= 0)
                                : !CabinetMatchesPrefab(pickupConfig, prefab))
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
                        else if (IsBatteryRechargeStation(mc.Item))
                        {
                            batteryStations.Add(mc);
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
                        CycleRefillStations(grid.GridId, oxygenStations, RefillableOxygenTag, isOxygenStation: true, dirtyCells, ref moved);
                    }
                    if (batteryStations.Count > 0 && moved < MaxRefillStationMovesPerTick)
                    {
                        CycleRefillStations(grid.GridId, batteryStations, MobileBatteryTag, isOxygenStation: false, dirtyCells, ref moved);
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
            bool isOxygenStation,
            HashSet<MountedCell> dirtyCells,
            ref int moved)
        {
            if (!GetGridAutoRefillEnabled(gridId)) { return; }
            float refillCutoffPct = GetGridRefillCutoffPct(gridId);
            var waiting = new List<(float CondPct, Item? PhysicalItem, MountedCell? CellMc, XeItemKey VirtualKey)>();
            var seenItemIds = new HashSet<ushort>();

            void CollectFromContainer(ushort contId)
            {
                if (!_mountedContainers.TryGetValue(contId, out var mc) || mc.Item.Removed) { return; }
                bool samePoweredStation = (isOxygenStation ? IsOxygenRefillStation(mc.Item) : IsBatteryRechargeStation(mc.Item))
                                          && IsStationPowered(mc.Item);
                if (samePoweredStation) { return; }
                if (IsContainerSelectedByAnyCharacter(mc.Item)) { return; }

                var inv = mc.Container.Inventory;
                if (inv == null || inv.IsEmpty()) { return; }

                for (int slot = 0; slot < inv.Capacity; slot++)
                {
                    foreach (var it in inv.GetItemsAt(slot))
                    {
                        if (it == null || it.Removed || it.MaxCondition <= 0f || it.ConditionPercentage >= refillCutoffPct) { continue; }
                        if (XeExternalStorageRegistry.IsExternalStorageItem(it)) { continue; }
                        if (!it.HasTag(itemTag)) { continue; }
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
            int waitIdx = 0;

            for (int s = 0; s < stations.Count && waitIdx < waiting.Count && moved < MaxRefillStationMovesPerTick; s++)
            {
                var stationMc = stations[s];
                var destInv = stationMc.Container.Inventory;
                if (destInv == null) { continue; }

                // Evict one already-full item if the station is full and waiting items need charging/refilling
                if (destInv.IsFull(takeStacksIntoAccount: true))
                {
                    Item? fullItem = null;
                    foreach (var it in destInv.AllItems)
                    {
                        if (it != null && !it.Removed && it.MaxCondition > 0f && it.ConditionPercentage >= 99.9f)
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

                if (destInv.IsFull(takeStacksIntoAccount: true)) { continue; }

                while (waitIdx < waiting.Count && moved < MaxRefillStationMovesPerTick && !destInv.IsFull(takeStacksIntoAccount: true))
                {
                    var cand = waiting[waitIdx++];
                    if (cand.PhysicalItem is { } srcItem)
                    {
                        if (srcItem.Removed) { continue; }
                        if (!stationMc.Container.CanBeContained(srcItem)) { continue; }
                        if (destInv.FindAllowedSlot(srcItem) < 0) { continue; }

                        var srcInv = srcItem.ParentInventory;
                        if (destInv.TryPutItem(srcItem, user: null, allowedSlots: null, createNetworkEvent: true))
                        {
                            SyncSourceInventoryInMp(srcInv, destInv);
                            moved++;
                        }
                    }
                    else if (cand.CellMc is { } cellMc)
                    {
                        if (Entity.Spawner == null ||
                            !ItemPrefab.Prefabs.TryGet(cand.VirtualKey.Identifier, out var prefab) ||
                            prefab == null)
                        {
                            continue;
                        }

                        float actualPct = cand.CondPct;
                        float? spawnCond = prefab.Health > 0f ? prefab.Health * (actualPct / 100f) : null;
                        if (destInv.HowManyCanBePut(prefab, spawnCond) <= 0) { continue; }
                        if (CountEmptySlots(destInv) <= 0) { continue; }
                        if (!cellMc.Cell.Store.TryExtractBucket(cand.VirtualKey, actualPct)) { continue; }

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
                            spawnIfInventoryFull: false);
                    }
                }
            }
        }

    }
}
