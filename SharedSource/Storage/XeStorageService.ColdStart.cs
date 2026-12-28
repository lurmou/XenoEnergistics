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
