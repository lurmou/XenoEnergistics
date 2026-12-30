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
        public bool LastPullFailedDueToTargetSpace { get; private set; }
        public bool LastPullFailedDueToLockedContainer { get; private set; }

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
            LastPullFailedDueToTargetSpace = false;
            LastPullFailedDueToLockedContainer = false;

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
                    int diagLockedMatch = 0;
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
                            var inv = mc.Container.Inventory;
                            if (inv == null) { continue; }
                            if (!XePermissionGuard.CanAccessContainer(mc.Container, actor, cfg.AllowLockedAutomation))
                            {
                                using var lockedSnap = XeInventorySnapshot.SnapshotAll(inv);
                                for (int li = 0; li < lockedSnap.Count; li++)
                                {
                                    var lit = lockedSnap[li];
                                    if (lit?.Prefab == null || lit.Removed) { continue; }
                                    for (int ai = 0; ai < req.AcceptedIdentifiers.Count; ai++)
                                    {
                                        if (lit.Prefab.Identifier == req.AcceptedIdentifiers[ai]) { diagLockedMatch++; break; }
                                    }
                                }
                                continue;
                            }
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
                        int spaceRejected = diagRejectedCanBePut + diagRejectedHowMany + diagRejectedReserve;
                        LastPullFailedDueToTargetSpace = spaceRejected > 0 && (pulledForReq + spaceRejected) >= req.Amount;
                        LastPullFailedDueToLockedContainer = diagLockedMatch > 0 && (pulledForReq + diagLockedMatch) >= req.Amount;
                        string reqId = req.AcceptedIdentifiers[0].Value;
                        int trueFree = CountEmptySlots(targetInventory);
                        string invInfo = targetInventory is ItemInventory ii && ii.Container != null
                            ? $"cap={targetInventory.Capacity},free={trueFree},locked={targetInventory.Locked},dropAcc={ii.Container.AllowAccessWhenDropped},bodyEn={ii.Container.Item?.body?.Enabled}"
                            : $"cap={targetInventory.Capacity},free={trueFree},locked={targetInventory.Locked}";
                        string sampleStr = diagSampleRejectedCond >= 0f ? $",sampleCond={diagSampleRejectedCond:0.#}%" : string.Empty;
                        LastPullFailureReason =
                            $"req[{r}]={reqId} need={req.Amount} got={pulledForReq} cond=[{minPct:0.#}%..{maxPct:0.#}%] | " +
                            $"scan(busC={scannedBusConts},virtC={scannedVirtConts},cells={scannedCells}) | " +
                            $"matched={diagMatchedId},locked={diagLockedMatch},unsafe={diagRejectedUnsafe},condFail={diagRejectedCond}{sampleStr},cands={ordered.Count} | " +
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
    }
}
