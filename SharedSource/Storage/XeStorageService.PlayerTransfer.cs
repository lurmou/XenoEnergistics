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
        public XeCommandResult ExecuteExtract(Character? actor, ushort terminalId, XeItemKey key, int count)
        {
            EnsureNetworkBound();
            if (!ValidateTerminalInteraction(actor, terminalId, out var terminalItem, out var grid, out var fail))
            {
                if (terminalItem != null &&
                    !terminalItem.Removed &&
                    terminalItem.GetComponent<Barotrauma.Items.Components.XeTerminalComponent>()?.IsWireless != true &&
                    (fail.Code == XeResultCode.NoPower || fail.Code == XeResultCode.NetworkOffline))
                {
                    return ExecuteEmergencyColdStartExtract(actor, terminalItem, grid, key);
                }
                return fail;
            }

            if (count <= 0 || key.Identifier.IsEmpty)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }
            count = Math.Min(count, MaxExtractBatch);

            if (actor?.Inventory == null)
            {
                return XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated");
            }

            if (_inTransferOp)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            int moved = 0;
            bool sawLockedMatch = false;
            bool sawFullActorInventory = false;
            bool droppedAnyToFloor = false;
            bool placedAnyInBackpack = false;

            _inTransferOp = true;
            EnterMountsScope();
            try
            {
                var candidates = new List<ExtractCandidate<ExtractSource>>();

                var extSlotsBuf = new List<XeExternalStorageSlot>();
                var seenNestedPhysicalSlots = new HashSet<int>();

                void CollectCabinetExtractCandidates(
                    Inventory inv,
                    ushort containerId,
                    ushort busId,
                    int busPriority)
                {
                    if (inv.Owner is Item ownerItem && Entity.Spawner != null)
                    {
                        XeExternalStorageRegistry.CollectSlots(ownerItem, extSlotsBuf);
                        for (int s = 0; s < extSlotsBuf.Count; s++)
                        {
                            var selfIo = extSlotsBuf[s];
                            if (selfIo.ItemPrefab == null || selfIo.Key != key || selfIo.CurrentCount <= 0) { continue; }
                            int overflowAdd = Math.Min(count, selfIo.CurrentCount);
                            for (int k = 0; k < overflowAdd; k++)
                            {
                                candidates.Add(new ExtractCandidate<ExtractSource>(
                                    new ExtractSource(in selfIo),
                                    busPriority,
                                    busId,
                                    containerId,
                                    slotIndex: -1,
                                    itemId: ownerItem.ID,
                                    conditionPercentage: selfIo.ConditionPercentage));
                            }
                        }
                    }

                    for (int slot = 0; slot < inv.Capacity; slot++)
                    {
                        using var slotItems = XeInventorySnapshot.SnapshotSlot(inv, slot);
                        for (int ci = 0; ci < slotItems.Count; ci++)
                        {
                            var candidate = slotItems[ci];
                            if (candidate.Removed || candidate.IsInRemoveQueue || _pendingVirtualRemoveIds.Contains(candidate.ID)) { continue; }

                            XeExternalStorageRegistry.CollectSlots(candidate, extSlotsBuf);
                            if (extSlotsBuf.Count > 0)
                            {
                                seenNestedPhysicalSlots.Clear();
                                for (int s = 0; s < extSlotsBuf.Count; s++)
                                {
                                    var nestedIo = extSlotsBuf[s];
                                    if (nestedIo.ItemPrefab == null || nestedIo.Key != key) { continue; }
                                    if (nestedIo.CurrentCount > 0 && Entity.Spawner != null)
                                    {
                                        int overflowAdd = Math.Min(count, nestedIo.CurrentCount);
                                        for (int k = 0; k < overflowAdd; k++)
                                        {
                                            candidates.Add(new ExtractCandidate<ExtractSource>(
                                                new ExtractSource(in nestedIo),
                                                busPriority,
                                                busId,
                                                containerId,
                                                slotIndex: -1,
                                                itemId: candidate.ID,
                                                conditionPercentage: nestedIo.ConditionPercentage));
                                        }
                                    }

                                    if (candidate.OwnInventory is { } ioInv &&
                                        nestedIo.PhysicalSlotIndex >= 0 &&
                                        nestedIo.PhysicalSlotIndex < ioInv.Capacity &&
                                        seenNestedPhysicalSlots.Add(nestedIo.PhysicalSlotIndex))
                                    {
                                        using var innerItems = XeInventorySnapshot.SnapshotSlot(ioInv, nestedIo.PhysicalSlotIndex);
                                        for (int ii = 0; ii < innerItems.Count; ii++)
                                        {
                                            var inner = innerItems[ii];
                                            if (inner.Removed || inner.IsInRemoveQueue || _pendingVirtualRemoveIds.Contains(inner.ID)) { continue; }
                                            if (inner.Prefab.Identifier != key.Identifier || inner.Quality != key.Quality) { continue; }
                                            if (XeItemVariantHelper.BuildItemKey(inner, out _) != key) { continue; }
                                            candidates.Add(new ExtractCandidate<ExtractSource>(
                                                new ExtractSource(inner),
                                                busPriority,
                                                busId,
                                                containerId,
                                                slotIndex: nestedIo.PhysicalSlotIndex,
                                                itemId: inner.ID,
                                                conditionPercentage: GetSafeConditionPercentage(inner)));
                                        }
                                    }
                                }
                                continue;
                            }

                            if (!XeExternalStorageRegistry.CanTransferPhysicallyInTerminal(candidate)) { continue; }
                            if (candidate.Prefab.Identifier != key.Identifier || candidate.Quality != key.Quality) { continue; }
                            if (XeItemVariantHelper.BuildItemKey(candidate, out _) != key) { continue; }

                            candidates.Add(new ExtractCandidate<ExtractSource>(
                                new ExtractSource(candidate),
                                busPriority,
                                busId,
                                containerId,
                                slot,
                                candidate.ID,
                                GetSafeConditionPercentage(candidate)));
                        }
                    }
                }

                if (_gridLinkedCabinets(grid!.GridId) is List<ushort> cabinetIds)
                {
                    for (int c = 0; c < cabinetIds.Count; c++)
                    {
                        ushort cabinetId = cabinetIds[c];
                        if (!ResolveCabinetHostAndConfig(cabinetId, out _, out var cfg) ||
                            cfg.Role == XeBusRole.BufferIn ||
                            cfg.AccessMode == XeAccessMode.WriteOnly)
                        {
                            continue;
                        }

                        if (_pendingUnmountContainerIds.Contains(cabinetId) || !_mountedContainers.TryGetValue(cabinetId, out var mc) || mc.Item.Removed) { continue; }
                        var inv = mc.Container.Inventory;
                        if (inv == null) { continue; }

                        if (!XeDebugMode.Enabled && !mc.Container.HasRequiredItems(actor, addMessage: false))
                        {
                            if (ContainerContainsKey(inv, key))
                            {
                                sawLockedMatch = true;
                            }
                            continue;
                        }

                        CollectCabinetExtractCandidates(inv, cabinetId, cabinetId, cfg.Priority);
                    }
                }

                if (_debugVirtualContainersByGrid.TryGetValue(grid!.GridId, out var virtualContainers))
                {
                    for (int c = 0; c < virtualContainers.Count; c++)
                    {
                        ushort containerId = virtualContainers[c];
                        if (_pendingUnmountContainerIds.Contains(containerId) || !_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { continue; }
                        var inv = mc.Container.Inventory;
                        if (inv == null) { continue; }

                        CollectCabinetExtractCandidates(inv, containerId, busId: 0, busPriority: 0);
                    }
                }

                if (_gridDrives(grid!.GridId) is List<ushort> driveIds)
                {
                    for (int d = 0; d < driveIds.Count; d++)
                    {
                        ushort driveId = driveIds[d];
                        var drive = FindDriveComponent(driveId);
                        if (drive == null || drive.AccessMode == XeAccessMode.WriteOnly) { continue; }
                        if (!_driveToCells.TryGetValue(driveId, out var cellIds)) { continue; }

                        for (int c = 0; c < cellIds.Count; c++)
                        {
                            ushort cellId = cellIds[c];
                            if (_pendingUnmountCellIds.Contains(cellId) || !_mountedCells.TryGetValue(cellId, out var mc) || mc.Item.Removed) { continue; }
                            var buckets = mc.Cell.Store.PeekExtractOrder(key);
                            var vaultItems = mc.Cell.Store.PeekVaultExtractOrder(key);
                            if (buckets.Count == 0 && vaultItems.Count == 0) { continue; }

                            int addedFromCell = 0;
                            for (int bk = 0; bk < buckets.Count && addedFromCell < count; bk++)
                            {
                                var (condPct, bucketCount) = buckets[bk];
                                int toAdd = Math.Min(count - addedFromCell, bucketCount);
                                for (int k = 0; k < toAdd; k++)
                                {
                                    candidates.Add(new ExtractCandidate<ExtractSource>(
                                        new ExtractSource(mc, condPct, isVaultRecord: false),
                                        drive.Priority,
                                        driveId,
                                        cellId,
                                        slotIndex: 0,
                                        itemId: cellId,
                                        conditionPercentage: condPct));
                                    addedFromCell++;
                                }
                            }

                            for (int vk = 0; vk < vaultItems.Count && addedFromCell < count; vk++)
                            {
                                var (condPct, _) = vaultItems[vk];
                                candidates.Add(new ExtractCandidate<ExtractSource>(
                                    new ExtractSource(mc, condPct, isVaultRecord: true),
                                    drive.Priority,
                                    driveId,
                                    cellId,
                                    slotIndex: 0,
                                    itemId: cellId,
                                    conditionPercentage: condPct));
                                addedFromCell++;
                            }
                        }
                    }
                }

                if (candidates.Count == 0)
                {
                    return sawLockedMatch
                        ? XeCommandResult.Fail(XeResultCode.AccessDenied, "xe.result.accessdenied")
                        : XeCommandResult.Fail(XeResultCode.ItemNotFound, "xe.result.itemnotfound");
                }

                var picked = SmartItemPicker.PickForExtract(candidates, count);
                ItemPrefab.Prefabs.TryGet(key.Identifier, out ItemPrefab? virtualPrefab);
                var dirtyCells = new HashSet<MountedCell>();
                var extractedBuckets = new List<(float ConditionPercentage, int Count)>(2);
                int queuedVirtualSpawns = 0;

                // Pass 1: Drain ConditionStorage overflow BEFORE extracting physical items from slotIndex
                // so Item IO Framework's OnRemoveItemDone hook never respawns overflow duplicates.
                bool stopActorFull = false;
                for (int pass = 0; pass < 2 && !stopActorFull; pass++)
                {
                    bool ioPass = pass == 0;
                    for (int i = 0; i < picked.Count; i++)
                    {
                        var src = picked[i];
                        bool isIo = src.HasExternalSlot;
                        if (isIo != ioPass) { continue; }

                        if (src.HasExternalSlot)
                        {
                            if (virtualPrefab == null || Entity.Spawner == null) { break; }

                            if (!XeExternalStorageRegistry.TryRefreshSlot(src.ExternalSlot, out var liveIo) ||
                                liveIo.ItemPrefab == null ||
                                liveIo.Key != key ||
                                liveIo.CurrentCount <= 0)
                            {
                                continue;
                            }

                            var (allowsAny, isDivingSuit) = GetPrefabSlotProfile(virtualPrefab);
                            float? checkCond = liveIo.ConditionRaw;
                            Identifier spawnedPrefabId = virtualPrefab.Identifier;
                            double nowTime = Timing.TotalTime;
                            Inventory spawnTargetInv = actor.Inventory;
                            ushort pendingOwnerId = actor.ID;
                            bool spawnedToBackpack = false;
                            if (allowsAny)
                            {
                                if (!ResolveExtractTargetInventory(actor, virtualPrefab, checkCond, nowTime, out var resolvedInv, out pendingOwnerId, out spawnedToBackpack, key.Quality) || resolvedInv == null)
                                {
                                    sawFullActorInventory = true;
                                    stopActorFull = true;
                                    break;
                                }
                                spawnTargetInv = resolvedInv;
                            }

                            if (XeExternalStorageRegistry.TryConsume(liveIo, 1) <= 0)
                            {
                                continue;
                            }

                            var ioBox = liveIo.HostItem;
                            _dirtyQueue.Enqueue(ioBox.ID);
                            if (ioBox.ParentInventory?.Owner is Item parentCabinet && !parentCabinet.Removed)
                            {
                                _dirtyQueue.Enqueue(parentCabinet.ID);
                            }

                            float actualPct = liveIo.ConditionPercentage;
                            float? spawnCond = liveIo.ConditionRaw;
                            queuedVirtualSpawns++;
                            moved++;

                            if (isDivingSuit)
                            {
                                droppedAnyToFloor = true;
                                Vector2 spawnPos = actor.Submarine != null ? actor.Position : actor.WorldPosition;
                                Entity.Spawner.AddItemToSpawnQueue(
                                    virtualPrefab,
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
                                    });
                                stopActorFull = true;
                                break;
                            }

                            if (!allowsAny && CountCharacterInventoryPrefabCapacity(actor.Inventory, virtualPrefab, spawnCond, key.Quality) <= 0)
                            {
                                droppedAnyToFloor = true;
                            }

                            if (spawnedToBackpack) { placedAnyInBackpack = true; }
                            _pendingActorSpawns.Reserve(pendingOwnerId, spawnedPrefabId, 1, nowTime);
                            Entity.Spawner.AddItemToSpawnQueue(
                                virtualPrefab,
                                spawnTargetInv,
                                condition: spawnCond,
                                quality: key.Quality,
                                onSpawned: spawned =>
                                {
                                    _pendingActorSpawns.Release(pendingOwnerId, spawnedPrefabId, 1);
                                    if (spawned != null && !spawned.Removed && spawned.MaxCondition > 0f)
                                    {
                                        spawned.Condition = MathHelper.Clamp(spawned.MaxCondition * (actualPct / 100f), 0f, spawned.MaxCondition);
                                    }
                                },
                                spawnIfInventoryFull: true);

                            if (!allowsAny)
                            {
                                stopActorFull = true;
                                break;
                            }
                            continue;
                        }

                        if (src.PhysicalItem != null)
                        {
                            var itemToMove = src.PhysicalItem;
                            if (itemToMove.Removed) { continue; }

                            var sourceInv = itemToMove.ParentInventory;
                            if (IsDivingSuitItem(itemToMove))
                            {
                                DropItemAtActorFeet(itemToMove, actor);
                                SyncSourceInventoryInMp(sourceInv, null);
                                moved++;
                                droppedAnyToFloor = true;
                                stopActorFull = true;
                                break;
                            }

                            if (!TryPutIntoCharacterInventory(actor, itemToMove, out bool placedInBag))
                            {
                                if (!AllowsAnySlot(itemToMove))
                                {
                                    DropItemAtActorFeet(itemToMove, actor);
                                    SyncSourceInventoryInMp(sourceInv, null);
                                    moved++;
                                    droppedAnyToFloor = true;
                                    stopActorFull = true;
                                    break;
                                }

                                sawFullActorInventory = true;
                                stopActorFull = true;
                                break;
                            }

                            if (placedInBag) { placedAnyInBackpack = true; }
                            SyncSourceInventoryInMp(sourceInv, itemToMove.ParentInventory ?? actor.Inventory);
                            moved++;
                        }
                        else if (src.VirtualCell is { } cellMc)
                        {
                            if (src.IsVaultRecord)
                            {
                                if (virtualPrefab == null) { break; }

                                var (allowsAny, isDivingSuit) = GetPrefabSlotProfile(virtualPrefab);
                                if (allowsAny)
                                {
                                    float? checkCond = virtualPrefab.Health > 0f
                                        ? virtualPrefab.Health * (src.ConditionPercentage / 100f)
                                        : null;
                                    double nowVault = Timing.TotalTime;
                                    int pendingVaultMain = _pendingActorSpawns.GetReserved(actor.ID, virtualPrefab.Identifier, nowVault);
                                    if (!CanActorHoldAnyMore(actor, virtualPrefab, checkCond, pendingVaultMain, _pendingActorSpawns, nowVault, key.Quality))
                                    {
                                        sawFullActorInventory = true;
                                        stopActorFull = true;
                                        break;
                                    }
                                }

                                if (!cellMc.Cell.Store.TryExtractVault(key, out var vaultRecord))
                                {
                                    continue;
                                }

                                Item? restored = null;
                                try
                                {
                                    restored = XeVaultSerializer.Restore(vaultRecord, actor.Submarine, actor.WorldPosition);
                                }
                                catch (System.IO.InvalidDataException ex)
                                {
                                    XeLog.InvalidData("Vault extract restore", ex);
                                    restored = null;
                                }
                                if (restored == null || restored.Removed)
                                {
                                    if (!cellMc.Cell.Store.TryInsertVault(vaultRecord))
                                    {
                                        XeLog.Error($"Vault rollback failed after restore error (cell={cellMc.CellId}, key={vaultRecord.Key.Identifier}).");
                                    }
                                    continue;
                                }

                                if (isDivingSuit || IsDivingSuitItem(restored))
                                {
                                    DropItemAtActorFeet(restored, actor);
                                    XeMissionBridge.NotifyVirtualItemExtractedToWorld(restored, actor.Submarine, actor);
                                    dirtyCells.Add(cellMc);
                                    moved++;
                                    droppedAnyToFloor = true;
                                    stopActorFull = true;
                                    break;
                                }

                                if (!TryPutIntoCharacterInventory(actor, restored, out bool restoredInBag))
                                {
                                    if (!AllowsAnySlot(restored))
                                    {
                                        DropItemAtActorFeet(restored, actor);
                                        XeMissionBridge.NotifyVirtualItemExtractedToWorld(restored, actor.Submarine, actor);
                                        dirtyCells.Add(cellMc);
                                        moved++;
                                        droppedAnyToFloor = true;
                                        stopActorFull = true;
                                        break;
                                    }

                                    if (!cellMc.Cell.Store.TryInsertVault(vaultRecord))
                                    {
                                        XeLog.Error($"Vault rollback failed after actor inventory full (cell={cellMc.CellId}, key={vaultRecord.Key.Identifier}).");
                                    }
                                    RemoveItemTree(restored);
                                    sawFullActorInventory = true;
                                    stopActorFull = true;
                                    break;
                                }

                                if (restoredInBag) { placedAnyInBackpack = true; }
                                XeMissionBridge.NotifyVirtualItemExtractedToWorld(restored, actor.Submarine, actor);
                                dirtyCells.Add(cellMc);
                                queuedVirtualSpawns++;
                                moved++;
                            }
                            else
                            {
                                if (virtualPrefab == null || Entity.Spawner == null)
                                {
                                    break;
                                }

                                var (allowsAny, isDivingSuit) = GetPrefabSlotProfile(virtualPrefab);
                                float? checkCond = virtualPrefab.Health > 0f
                                    ? virtualPrefab.Health * (src.ConditionPercentage / 100f)
                                    : null;
                                Identifier spawnedPrefabId = virtualPrefab.Identifier;
                                double nowTime = Timing.TotalTime;
                                Inventory spawnTargetInv = actor.Inventory;
                                ushort pendingOwnerId = actor.ID;
                                bool spawnedToBackpack = false;
                                if (allowsAny)
                                {
                                    if (!ResolveExtractTargetInventory(actor, virtualPrefab, checkCond, nowTime, out var resolvedInv, out pendingOwnerId, out spawnedToBackpack, key.Quality) || resolvedInv == null)
                                    {
                                        sawFullActorInventory = true;
                                        stopActorFull = true;
                                        break;
                                    }
                                    spawnTargetInv = resolvedInv;
                                }

                                if (cellMc.Cell.Store.Extract(key, 1, extractedBuckets) <= 0 || extractedBuckets.Count == 0)
                                {
                                    continue;
                                }

                                float actualPct = extractedBuckets[0].ConditionPercentage;
                                float? spawnCond = virtualPrefab.Health > 0f
                                    ? virtualPrefab.Health * (actualPct / 100f)
                                    : null;

                                dirtyCells.Add(cellMc);
                                queuedVirtualSpawns++;
                                moved++;

                                if (isDivingSuit)
                                {
                                    droppedAnyToFloor = true;
                                    Vector2 spawnPos = actor.Submarine != null ? actor.Position : actor.WorldPosition;
                                    Entity.Spawner.AddItemToSpawnQueue(
                                        virtualPrefab,
                                        spawnPos,
                                        actor.Submarine,
                                        condition: spawnCond,
                                        quality: key.Quality,
                                        onSpawned: spawned =>
                                        {
                                            if (spawned == null || spawned.Removed) { return; }
                                            if (spawned.MaxCondition > 0f)
                                            {
                                                spawned.Condition = MathHelper.Clamp(spawned.MaxCondition * (actualPct / 100f), 0f, spawned.MaxCondition);
                                            }
                                            if (actor != null && !actor.Removed)
                                            {
                                                XeMissionBridge.NotifyVirtualItemExtractedToWorld(spawned, actor.Submarine, actor);
                                            }
                                        });
                                    stopActorFull = true;
                                    break;
                                }

                                if (!allowsAny && CountCharacterInventoryPrefabCapacity(actor.Inventory, virtualPrefab, spawnCond, key.Quality) <= 0)
                                {
                                    droppedAnyToFloor = true;
                                }

                                if (spawnedToBackpack) { placedAnyInBackpack = true; }
                                _pendingActorSpawns.Reserve(pendingOwnerId, spawnedPrefabId, 1, nowTime);
                                Entity.Spawner.AddItemToSpawnQueue(
                                    virtualPrefab,
                                    spawnTargetInv,
                                    condition: spawnCond,
                                    quality: key.Quality,
                                    onSpawned: spawned =>
                                    {
                                        _pendingActorSpawns.Release(pendingOwnerId, spawnedPrefabId, 1);
                                        if (spawned == null || spawned.Removed) { return; }
                                        if (spawned.MaxCondition > 0f)
                                        {
                                            spawned.Condition = MathHelper.Clamp(spawned.MaxCondition * (actualPct / 100f), 0f, spawned.MaxCondition);
                                        }
                                        if (actor != null && !actor.Removed)
                                        {
                                            XeMissionBridge.NotifyVirtualItemExtractedToWorld(spawned, actor.Submarine, actor);
                                        }
                                    },
                                    spawnIfInventoryFull: true);

                                if (!allowsAny)
                                {
                                    stopActorFull = true;
                                    break;
                                }
                            }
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
                _inTransferOp = false;
                ExitMountsScope();
            }

            if (moved > 0)
            {
                FlushDirtyContainers();
                string msgKey = droppedAnyToFloor
                    ? "xe.msg.extractedfloor"
                    : (placedAnyInBackpack ? "xe.msg.extractedbackpack" : "xe.msg.extracted");
                return XeCommandResult.Ok(moved, msgKey);
            }

            if (sawFullActorInventory)
            {
                return XeCommandResult.Fail(XeResultCode.ContainerFull, "xe.result.containerfull");
            }

            return sawLockedMatch
                ? XeCommandResult.Fail(XeResultCode.AccessDenied, "xe.result.accessdenied")
                : XeCommandResult.Fail(XeResultCode.ItemNotFound, "xe.result.itemnotfound");
        }

        public XeCommandResult ExecuteDepositHeldItem(Character? actor, ushort terminalId)
        {
            EnsureNetworkBound();
            if (!ValidateTerminalInteraction(actor, terminalId, out _, out var grid, out var fail))
            {
                return fail;
            }

            if (actor?.Inventory == null)
            {
                return XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated");
            }

            var heldItems = new List<Item>(2);
            void CollectHeld(Item? candidate)
            {
                if (candidate == null || candidate.Removed || candidate.GetComponent<XeTerminalComponent>() != null)
                {
                    return;
                }
                for (int i = 0; i < heldItems.Count; i++)
                {
                    if (ReferenceEquals(heldItems[i], candidate) || heldItems[i].ID == candidate.ID)
                    {
                        return;
                    }
                }
                heldItems.Add(candidate);
            }

            CollectHeld(actor.Inventory.GetItemInLimbSlot(InvSlotType.RightHand));
            CollectHeld(actor.Inventory.GetItemInLimbSlot(InvSlotType.LeftHand));
            if (actor.HeldItems != null)
            {
                foreach (Item extraHeld in actor.HeldItems)
                {
                    CollectHeld(extraHeld);
                }
            }

            if (heldItems.Count == 0)
            {
                return XeCommandResult.Fail(XeResultCode.ItemNotFound, "xe.result.itemnotfound");
            }

            int moved = 0;
            XeResultCode lastFailCode = XeResultCode.ContainerFull;
            EnterMountsScope();
            try
            {
                for (int i = 0; i < heldItems.Count; i++)
                {
                    Item h = heldItems[i];
                    if (h.Removed) { continue; }
                    if (ItemTreeContainsEntityId(h, terminalId))
                    {
                        lastFailCode = XeResultCode.InvalidTarget;
                        continue;
                    }
                    if (!IsActorAllowedToDepositItem(actor!, h))
                    {
                        lastFailCode = XeResultCode.Unauthorized;
                        continue;
                    }
                    if (TryInsertItemIntoGrid(grid!.GridId, h, actor, excludeContainerId: terminalId, out var code))
                    {
                        moved++;
                    }
                    else
                    {
                        lastFailCode = code;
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
                return XeCommandResult.Ok(moved, "xe.msg.deposited");
            }

            return FailFromCode(lastFailCode);
        }

        public XeCommandResult ExecuteQuickDeposit(Character? actor, ushort terminalId)
        {
            EnsureNetworkBound();
            if (!ValidateTerminalInteraction(actor, terminalId, out var terminalItem, out var grid, out var fail))
            {
                return fail;
            }

            if (actor?.Inventory == null)
            {
                return XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated");
            }

            int moved = 0;
            XeResultCode lastFail = XeResultCode.ItemNotFound;

            EnterMountsScope();
            try
            {
                // Deposit items from character's generic InvSlotType.Any slots (preserving worn gear, hands, ID card, XE linker)
                var charInv = actor.Inventory;
                var candidateItems = new List<Item>();
                for (int i = 0; i < charInv.Capacity; i++)
                {
                    if (charInv.SlotTypes[i] != InvSlotType.Any) { continue; }
                    using var charSlotSnap = XeInventorySnapshot.SnapshotSlot(charInv, i);
                    for (int si = 0; si < charSlotSnap.Count; si++)
                    {
                        var it = charSlotSnap[si];
                        if (it.Removed || IsProtectedQuickDepositItem(it)) { continue; }
                        candidateItems.Add(it);
                    }
                }

                for (int i = 0; i < candidateItems.Count; i++)
                {
                    var it = candidateItems[i];
                    if (it.Removed) { continue; }
                    if (ItemTreeContainsEntityId(it, terminalId))
                    {
                        lastFail = XeResultCode.InvalidTarget;
                        continue;
                    }
                    if (!IsActorAllowedToDepositItem(actor!, it))
                    {
                        lastFail = XeResultCode.Unauthorized;
                        continue;
                    }
                    if (TryInsertItemIntoGrid(grid!.GridId, it, actor, excludeContainerId: terminalId, out var code))
                    {
                        moved++;
                    }
                    else
                    {
                        lastFail = code;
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
                return XeCommandResult.Ok(moved, "xe.msg.deposited");
            }

            return FailFromCode(lastFail);
        }

        public XeCommandResult ExecuteDepositItems(Character? actor, ushort terminalId, IReadOnlyList<ushort> itemIds)
            => ExecuteDepositItemsCore(actor, terminalId, itemIds, excludeAllowCleanupCrates: false);

        /// <summary>
        /// Deposit path used by AI cleanup: never routes cleaned items back into portable
        /// <c>allowcleanup</c> crates (e.g. mediccrate / metalcrate), preventing crate &lt;-&gt; terminal loops.
        /// </summary>
        public XeCommandResult ExecuteCleanupDepositItems(Character? actor, ushort terminalId, IReadOnlyList<ushort> itemIds)
            => ExecuteDepositItemsCore(actor, terminalId, itemIds, excludeAllowCleanupCrates: true);

        private XeCommandResult ExecuteDepositItemsCore(
            Character? actor,
            ushort terminalId,
            IReadOnlyList<ushort> itemIds,
            bool excludeAllowCleanupCrates)
        {
            EnsureNetworkBound();
            if (!ValidateTerminalInteraction(actor, terminalId, out _, out var grid, out var fail))
            {
                return fail;
            }

            if (itemIds == null || itemIds.Count == 0)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            int limit = Math.Min(itemIds.Count, 64);
            var seen = new HashSet<ushort>(limit);
            int moved = 0;
            XeResultCode lastFail = XeResultCode.ItemNotFound;

            EnterMountsScope();
            try
            {
                for (int i = 0; i < limit; i++)
                {
                    ushort itemId = itemIds[i];
                    if (itemId == 0 || itemId == terminalId || !seen.Add(itemId))
                    {
                        if (itemId == terminalId)
                        {
                            lastFail = XeResultCode.InvalidTarget;
                        }
                        continue;
                    }
                    if (Entity.FindEntityByID(itemId) is not Item item || item.Removed || item.IsInRemoveQueue || _pendingVirtualRemoveIds.Contains(item.ID)) { continue; }
                    if (ItemTreeContainsEntityId(item, terminalId))
                    {
                        lastFail = XeResultCode.InvalidTarget;
                        continue;
                    }
                    if (!IsActorAllowedToDepositItem(actor!, item))
                    {
                        lastFail = XeResultCode.Unauthorized;
                        continue;
                    }

                    if (TryInsertItemIntoGrid(grid!.GridId, item, actor, excludeContainerId: terminalId, out var code, excludeAllowCleanupCrates: excludeAllowCleanupCrates))
                    {
                        moved++;
                    }
                    else
                    {
                        lastFail = code;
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
                return XeCommandResult.Ok(moved, "xe.msg.deposited");
            }

            return FailFromCode(lastFail);
        }
    }
}
