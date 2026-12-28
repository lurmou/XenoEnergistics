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
        public XeCommandResult ExecuteToggleAiLock(Character? actor, ushort terminalId, XeItemKey key)
        {
            EnsureNetworkBound();
            if (!ValidateTerminalInteraction(actor, terminalId, out _, out var grid, out var fail))
            {
                return fail;
            }
            if (key.Identifier.IsEmpty || grid == null || grid.OnlineControllerIds.Count == 0)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            bool nowLocked = !IsKeyAiLocked(grid.GridId, key);
            bool anyApplied = false;
            for (int i = 0; i < grid.OnlineControllerIds.Count; i++)
            {
                if (Entity.FindEntityByID(grid.OnlineControllerIds[i]) is Item ctrlItem &&
                    !ctrlItem.Removed &&
                    ctrlItem.GetComponent<XeControllerComponent>() is { } ctrl)
                {
                    ctrl.SetKeyAiLocked(key, nowLocked);
                    anyApplied = true;
                }
            }

            if (!anyApplied)
            {
                return XeCommandResult.Fail(XeResultCode.NetworkOffline, "xe.result.networkoffline");
            }

            // Mirror lock state onto matching physical items in linked cabinets so vanilla AIObjectiveGetItem
            // respects OrderedToBeIgnored immediately even for physical wall cabinets.
            if (_gridLinkedCabinets(grid.GridId) is List<ushort> cabinetIds)
            {
                for (int c = 0; c < cabinetIds.Count; c++)
                {
                    if (!_mountedContainers.TryGetValue(cabinetIds[c], out var mc) || mc.Item.Removed) { continue; }
                    var inv = mc.Container.Inventory;
                    if (inv == null) { continue; }
                    using var allSnap = XeInventorySnapshot.SnapshotAll(inv);
                    for (int ai = 0; ai < allSnap.Count; ai++)
                    {
                        var it = allSnap[ai];
                        if (it.Removed || it.IsInRemoveQueue) { continue; }
                        if (it.Prefab.Identifier == key.Identifier &&
                            it.Quality == key.Quality &&
                            XeItemVariantHelper.BuildItemKey(it, out _) == key)
                        {
                            it.OrderedToBeIgnored = nowLocked;
                        }
                    }
                }
            }

            BumpGridInventoryVersion(grid.GridId);
            _interestTracker.MarkAllViewersNeedSnapshot();
            return XeCommandResult.Ok(1, nowLocked ? "xe.msg.ailocked" : "xe.msg.aiunlocked");
        }

        public XeCommandResult ExecutePurgeMissingItem(Character? actor, ushort terminalId, XeItemKey key)
        {
            EnsureNetworkBound();
            if (!ValidateTerminalInteraction(actor, terminalId, out _, out var grid, out var fail))
            {
                return fail;
            }
            if (key.Identifier.IsEmpty || grid == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }
            if (actor != null && _boundNetwork != null && !_boundNetwork.HasAdminPermission(actor, grid.GridId))
            {
                return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
            }
            if (ItemPrefab.Prefabs.ContainsKey(key.Identifier))
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            int purged = 0;
            var dirtyCells = new HashSet<MountedCell>();
            EnterMountsScope();
            try
            {
                if (_gridDrives(grid.GridId) is List<ushort> driveIds)
                {
                    for (int d = 0; d < driveIds.Count; d++)
                    {
                        if (!_driveToCells.TryGetValue(driveIds[d], out var cellIds)) { continue; }
                        for (int c = 0; c < cellIds.Count; c++)
                        {
                            if (!_mountedCells.TryGetValue(cellIds[c], out var mc) || mc.Item.Removed) { continue; }
                            int removed = mc.Cell.Store.TryPurgeKey(key);
                            if (removed > 0)
                            {
                                purged += removed;
                                dirtyCells.Add(mc);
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
                ExitMountsScope();
            }

            if (purged > 0)
            {
                FlushDirtyContainers();
                BumpGridInventoryVersion(grid.GridId);
                _interestTracker.MarkAllViewersNeedSnapshot();
            }
            return XeCommandResult.Ok(purged, "xe.msg.purgedmissing");
        }

        public int PurgeAllMissingPrefabsOnPlayerSub(Submarine? anchorSub = null)
        {
            EnsureNetworkBound();
            int purged = 0;
            var dirtyCells = new HashSet<MountedCell>();
            var touchedGrids = new HashSet<ushort>();
            var seenCellIds = new HashSet<ushort>();
            Submarine? rootSub = anchorSub ?? Submarine.MainSub;
            CharacterTeamType team = rootSub?.TeamID ?? CharacterTeamType.None;
            var allowedSubs = rootSub != null ? new HashSet<Submarine>(rootSub.GetConnectedSubs()) : null;

            EnterMountsScope();
            try
            {
                foreach (var mc in _mountedCells.Values)
                {
                    if (mc.Item == null || mc.Item.Removed) { continue; }
                    if (!XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(mc.Item.Submarine, team)) { continue; }
                    if (allowedSubs != null && !allowedSubs.Contains(mc.Item.Submarine)) { continue; }
                    seenCellIds.Add(mc.CellId);

                    int removed = mc.Cell.Store.PurgeMissingPrefabs(id => ItemPrefab.Prefabs.ContainsKey(id));
                    if (removed > 0)
                    {
                        purged += removed;
                        dirtyCells.Add(mc);
                        if (mc.GridId != 0) { touchedGrids.Add(mc.GridId); }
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

            if (Item.ItemList != null)
            {
                for (int i = 0; i < Item.ItemList.Count; i++)
                {
                    var it = Item.ItemList[i];
                    if (it == null || it.Removed || seenCellIds.Contains(it.ID)) { continue; }
                    if (!XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(it.Submarine, team)) { continue; }
                    if (allowedSubs != null && !allowedSubs.Contains(it.Submarine)) { continue; }
                    if (it.GetComponent<XeStorageCellComponent>() is not { } cellComp) { continue; }
                    int removed = cellComp.Store.PurgeMissingPrefabs(id => ItemPrefab.Prefabs.ContainsKey(id));
                    if (removed > 0)
                    {
                        purged += removed;
                        cellComp.MarkPayloadDirty();
                        _dirtyPayloadCells.Add(cellComp);
                    }
                }
            }

            if (purged > 0)
            {
                FlushDirtyContainers();
                foreach (ushort gid in touchedGrids)
                {
                    BumpGridInventoryVersion(gid);
                }
                _interestTracker.MarkAllViewersNeedSnapshot();
            }
            return purged;
        }

        public IReadOnlyList<ushort> FindDrivesHoldingItem(Submarine? submarine, Identifier itemIdentifier, Character? actor = null)
        {
            if (submarine == null || itemIdentifier.IsEmpty || _boundNetwork == null || _mountedCells.Count == 0)
            {
                return Array.Empty<ushort>();
            }

            var drives = new List<ushort>();
            var seenDrives = new HashSet<ushort>();
            var idFilter = new[] { itemIdentifier };
            var matchedKeys = new List<XeItemKey>();

            foreach (var cellMc in _mountedCells.Values)
            {
                if (cellMc.Item.Removed || !cellMc.AccountedInTerminal) { continue; }
                if (seenDrives.Contains(cellMc.DriveId)) { continue; }

                var grid = _boundNetwork.GetGridById(cellMc.GridId);
                if (grid == null || !grid.IsOnline) { continue; }
                if (actor != null && !XeDebugMode.Enabled && !_boundNetwork.HasStoragePermission(actor, grid.GridId)) { continue; }
                if (!submarine.IsEntityFoundOnThisSub(cellMc.Item, includingConnectedSubs: true, allowDifferentType: true)) { continue; }

                matchedKeys.Clear();
                cellMc.Cell.Store.CollectMatchingKeys(idFilter, exactQuality: null, matchedKeys);
                if (matchedKeys.Count > 0 && seenDrives.Add(cellMc.DriveId))
                {
                    drives.Add(cellMc.DriveId);
                }
            }

            return drives;
        }

        public void CollectVirtualCellItemIdentifiers(Submarine? submarine, HashSet<Identifier> outIdentifiers, Character? actor = null)
        {
            if (submarine == null || outIdentifiers == null || _boundNetwork == null || _mountedCells.Count == 0)
            {
                return;
            }

            var keys = new List<XeItemKey>();
            foreach (var cellMc in _mountedCells.Values)
            {
                if (cellMc.Item.Removed || !cellMc.AccountedInTerminal) { continue; }
                var grid = _boundNetwork.GetGridById(cellMc.GridId);
                if (grid == null || !grid.IsOnline) { continue; }
                if (actor != null && !XeDebugMode.Enabled && !_boundNetwork.HasStoragePermission(actor, grid.GridId)) { continue; }
                if (!submarine.IsEntityFoundOnThisSub(cellMc.Item, includingConnectedSubs: true, allowDifferentType: true)) { continue; }

                keys.Clear();
                cellMc.Cell.Store.CollectAllKeys(keys);
                for (int i = 0; i < keys.Count; i++)
                {
                    if (!keys[i].Identifier.IsEmpty)
                    {
                        outIdentifiers.Add(keys[i].Identifier);
                    }
                }
            }
        }

        public bool TryFindVirtualMatchForAi(
            Submarine submarine,
            Character actor,
            IReadOnlyCollection<Identifier> identifiersOrTags,
            IReadOnlyCollection<Identifier>? ignoredIdentifiersOrTags,
            bool allowVariants,
            float minCondition,
            bool requireNonEmpty,
            IReadOnlySet<XeItemKey>? rejectedKeys,
            IReadOnlySet<ushort>? unreachableTerminalIds,
            out ushort gridId,
            out XeItemKey matchedKey,
            out Item? targetTerminal,
            out bool isWireless)
        {
            gridId = 0;
            matchedKey = default;
            targetTerminal = null;
            isWireless = false;

            if (!Authority.IsServerAuthority ||
                _boundNetwork == null ||
                submarine == null ||
                actor == null ||
                actor.Removed ||
                actor.IsDead ||
                identifiersOrTags == null ||
                identifiersOrTags.Count == 0)
            {
                return false;
            }

            // Collect candidate terminals by grid ID (prefer carried wireless if online on a grid, otherwise closest reachable wall terminal)
            var gridCandidates = new Dictionary<ushort, (Item Terminal, bool Wireless, float DistSq)>();

            if (actor.Inventory != null)
            {
                var wireless = actor.Inventory.FindItem(
                    it => it != null &&
                          !it.Removed &&
                          it.GetComponent<XeTerminalComponent>() is { IsWireless: true } &&
                          _boundNetwork.ResolveGridForTerminal(it.ID, actor) is { IsOnline: true },
                    recursive: true);
                if (wireless != null)
                {
                    var wGrid = _boundNetwork.ResolveGridForTerminal(wireless.ID, actor);
                    if (wGrid != null && wGrid.IsOnline && _boundNetwork.HasStoragePermission(actor, wGrid.GridId))
                    {
                        gridCandidates[wGrid.GridId] = (wireless, true, 0f);
                    }
                }
            }

            Vector2 actorPos = actor.WorldPosition;
            var terminalItems = XenoEnergistics.Network.XeNodeRegistry.GetTerminals();
            for (int i = 0; i < terminalItems.Count; i++)
            {
                var it = terminalItems[i];
                if (it == null || it.Removed || it.ParentInventory != null) { continue; }
                if (unreachableTerminalIds != null && unreachableTerminalIds.Contains(it.ID)) { continue; }

                var term = it.GetComponent<XeTerminalComponent>();
                if (term == null || term.IsWireless) { continue; }
                if (!submarine.IsEntityFoundOnThisSub(it, includingConnectedSubs: true, allowDifferentType: true)) { continue; }
                if (!XePermissionGuard.IsSameTeamForSubmarineAccess(actor, it.Submarine)) { continue; }
                if (!it.HasAccess(actor)) { continue; }

                var grid = _boundNetwork.ResolveGridForTerminal(it.ID);
                if (grid == null || !grid.IsOnline) { continue; }
                if (!_boundNetwork.HasStoragePermission(actor, grid.GridId)) { continue; }

                if (gridCandidates.TryGetValue(grid.GridId, out var existing) && existing.Wireless)
                {
                    continue;
                }

                float dSq = Vector2.DistanceSquared(actorPos, it.WorldPosition);
                if (!gridCandidates.TryGetValue(grid.GridId, out var prev) || dSq < prev.DistSq)
                {
                    gridCandidates[grid.GridId] = (it, false, dSq);
                }
            }

            if (gridCandidates.Count == 0)
            {
                return false;
            }

            float bestScore = float.MinValue;
            var keysBuffer = new List<XeItemKey>(16);

            foreach (var kvp in gridCandidates)
            {
                ushort candGridId = kvp.Key;
                var (candTerminal, candWireless, candDistSq) = kvp.Value;
                if (_gridDrives(candGridId) is not List<ushort> driveIds || driveIds.Count == 0)
                {
                    continue;
                }

                float candDist = MathF.Sqrt(Math.Max(0f, candDistSq));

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

                        mc.Cell.Store.CollectAllKeys(keysBuffer);
                        for (int k = 0; k < keysBuffer.Count; k++)
                        {
                            var key = keysBuffer[k];
                            if (rejectedKeys != null && rejectedKeys.Contains(key)) { continue; }
                            if (IsKeyAiLocked(candGridId, key)) { continue; }
                            if (!ItemPrefab.Prefabs.TryGet(key.Identifier, out ItemPrefab? prefab) || prefab == null) { continue; }
                            if (!PrefabMatchesAiFilter(prefab, identifiersOrTags, ignoredIdentifiersOrTags, allowVariants)) { continue; }

                            float bestPct = FindBestQualifyingConditionPct(mc.Cell.Store, key, prefab, minCondition, requireNonEmpty);
                            if (bestPct < 0f) { continue; }

                            float condRatio = Math.Clamp(bestPct / 100f, 0.05f, 1f);
                            float botPrio = Math.Max(0.1f, prefab.BotPriority);
                            float score = botPrio * condRatio / (1f + candDist * 0.0005f);
                            if (candWireless)
                            {
                                score *= 1.15f;
                            }

                            if (score > bestScore)
                            {
                                bestScore = score;
                                gridId = candGridId;
                                matchedKey = key;
                                targetTerminal = candTerminal;
                                isWireless = candWireless;
                            }
                        }
                    }
                }
            }

            return targetTerminal != null && gridId != 0 && !matchedKey.Identifier.IsEmpty;
        }

        public bool TryExtractVirtualForAi(
            ushort gridId,
            ushort terminalId,
            Character actor,
            XeItemKey key,
            float minCondition,
            bool requireNonEmpty,
            Action<Item?> onSpawned)
        {
            if (!Authority.IsServerAuthority ||
                _boundNetwork == null ||
                gridId == 0 ||
                actor == null ||
                actor.Removed ||
                actor.IsDead ||
                Entity.Spawner == null ||
                key.Identifier.IsEmpty ||
                onSpawned == null)
            {
                return false;
            }

            var grid = _boundNetwork.GetGridById(gridId);
            if (grid == null || !grid.IsOnline)
            {
                return false;
            }
            if (terminalId != 0 && _boundNetwork.GetGridForEntity(terminalId)?.GridId != gridId)
            {
                return false;
            }
            if (!XePermissionGuard.IsCharacterInteractionEligible(actor) || !_boundNetwork.HasStoragePermission(actor, gridId))
            {
                return false;
            }

            if (!ItemPrefab.Prefabs.TryGet(key.Identifier, out ItemPrefab? prefab) || prefab == null)
            {
                return false;
            }

            if (_gridDrives(gridId) is not List<ushort> driveIds || driveIds.Count == 0)
            {
                return false;
            }

            if (_inTransferOp || IsKeyAiLocked(gridId, key))
            {
                return false;
            }

            Item? syncRestoredForCallback = null;
            bool dispatched = false;
            _inTransferOp = true;
            EnterMountsScope();
            try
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

                        var vaultItems = mc.Cell.Store.PeekVaultExtractOrder(key, skipIgnoredByAi: true);
                        for (int v = 0; v < vaultItems.Count; v++)
                        {
                            var (vPct, subCount) = vaultItems[v];
                            if (!MatchesConditionFilter(prefab, vPct, subCount, minCondition, requireNonEmpty)) { continue; }

                            if (!mc.Cell.Store.TryExtractVaultMatching(
                                    key,
                                    r => MatchesConditionFilter(prefab, r.ConditionPercentage, r.SubItemCount, minCondition, requireNonEmpty),
                                    out var vaultRecord,
                                    skipIgnoredByAi: true))
                            {
                                break;
                            }

                            Item? restored = null;
                            try
                            {
                                restored = XeVaultSerializer.Restore(vaultRecord, actor.Submarine, actor.WorldPosition);
                            }
                            catch (System.IO.InvalidDataException ex)
                            {
                                XeLog.InvalidData("Vault AI extract restore", ex);
                                restored = null;
                            }
                            if (restored == null || restored.Removed)
                            {
                                if (!mc.Cell.Store.TryInsertVault(vaultRecord))
                                {
                                    XeLog.Error($"Vault AI rollback failed after restore error (cell={mc.CellId}, key={vaultRecord.Key.Identifier}).");
                                }
                                continue;
                            }

                            // Place inside actor inventory when possible so AIObjectiveGetItem completes cleanly;
                            // otherwise leave spawned on floor at actor.WorldPosition for TakeItem swap/equip.
                            TryPutIntoCharacterInventory(actor, restored);
                            XeMissionBridge.NotifyVirtualItemExtractedToWorld(restored, actor.Submarine, actor);

                            MarkCellDirtyForSync(mc);
                            FlushDirtyContainers();
                            syncRestoredForCallback = restored;
                            dispatched = true;
                            break;
                        }

                        if (dispatched) { break; }

                        var buckets = mc.Cell.Store.PeekExtractOrder(key);
                        for (int b = 0; b < buckets.Count; b++)
                        {
                            var (bPct, bCount) = buckets[b];
                            if (bCount <= 0) { continue; }
                            if (!MatchesConditionFilter(prefab, bPct, subItemCount: 0, minCondition, requireNonEmpty)) { continue; }

                            if (!mc.Cell.Store.TryExtractBucket(key, bPct)) { continue; }

                            MarkCellDirtyForSync(mc);
                            FlushDirtyContainers();

                            float capturedPct = bPct;
                            float? spawnCond = prefab.Health > 0f
                                ? prefab.Health * (capturedPct / 100f)
                                : null;

                            Entity.Spawner.AddItemToSpawnQueue(
                                prefab,
                                actor.Inventory,
                                condition: spawnCond,
                                quality: key.Quality,
                                onSpawned: spawned =>
                                {
                                    if (spawned != null && !spawned.Removed && spawned.MaxCondition > 0f)
                                    {
                                        spawned.Condition = MathHelper.Clamp(spawned.MaxCondition * (capturedPct / 100f), 0f, spawned.MaxCondition);
                                    }
                                    XeMissionBridge.NotifyVirtualItemExtractedToWorld(spawned, actor.Submarine, actor);
                                    onSpawned(spawned);
                                },
                                spawnIfInventoryFull: true);

                            dispatched = true;
                            break;
                        }

                        if (dispatched) { break; }
                    }

                    if (dispatched) { break; }
                }
            }
            finally
            {
                _inTransferOp = false;
                ExitMountsScope();
            }

            if (syncRestoredForCallback != null)
            {
                onSpawned(syncRestoredForCallback);
            }

            return dispatched;
        }

        private static bool PrefabMatchesAiFilter(
            ItemPrefab prefab,
            IReadOnlyCollection<Identifier> identifiersOrTags,
            IReadOnlyCollection<Identifier>? ignoredIdentifiersOrTags,
            bool allowVariants)
        {
            if (ignoredIdentifiersOrTags != null && ignoredIdentifiersOrTags.Count > 0)
            {
                if (ContainsIdentifierOrTag(prefab, ignoredIdentifiersOrTags, allowVariants: false))
                {
                    return false;
                }
            }

            return ContainsIdentifierOrTag(prefab, identifiersOrTags, allowVariants);
        }

        private static bool ContainsIdentifierOrTag(
            ItemPrefab prefab,
            IReadOnlyCollection<Identifier> targets,
            bool allowVariants)
        {
            foreach (var target in targets)
            {
                if (target == prefab.Identifier || prefab.Tags.Contains(target))
                {
                    return true;
                }

                if (allowVariants)
                {
                    var cur = prefab;
                    for (int depth = 0; depth < 8 && !cur.VariantOf.IsEmpty; depth++)
                    {
                        if (target == cur.VariantOf)
                        {
                            return true;
                        }
                        if (!ItemPrefab.Prefabs.TryGet(cur.VariantOf, out var parent) || parent == null || ReferenceEquals(parent, cur))
                        {
                            break;
                        }
                        cur = parent;
                    }
                }
            }

            return false;
        }

        private static float FindBestQualifyingConditionPct(
            XeVirtualCellStore store,
            XeItemKey key,
            ItemPrefab prefab,
            float minCondition,
            bool requireNonEmpty)
        {
            float bestPct = -1f;

            var buckets = store.PeekExtractOrder(key);
            for (int i = 0; i < buckets.Count; i++)
            {
                var (pct, count) = buckets[i];
                if (count > 0 && MatchesConditionFilter(prefab, pct, 0, minCondition, requireNonEmpty) && pct > bestPct)
                {
                    bestPct = pct;
                }
            }

            var vaults = store.PeekVaultExtractOrder(key, skipIgnoredByAi: true);
            for (int i = 0; i < vaults.Count; i++)
            {
                var (pct, subCount) = vaults[i];
                if (MatchesConditionFilter(prefab, pct, subCount, minCondition, requireNonEmpty) && pct > bestPct)
                {
                    bestPct = pct;
                }
            }

            return bestPct;
        }

        private static bool MatchesConditionFilter(
            ItemPrefab prefab,
            float conditionPct,
            int subItemCount,
            float minCondition,
            bool requireNonEmpty)
        {
            if (prefab.Health > 0f && prefab.Health * (conditionPct / 100f) + 0.01f < minCondition)
            {
                return false;
            }

            if (requireNonEmpty && conditionPct <= 0.1f && subItemCount <= 0)
            {
                return false;
            }

            return true;
        }

        public IReadOnlyList<ushort> FindContainersHoldingItem(ushort gridId, XeItemKey key, int maxResults = 8)
        {
            if (gridId == 0 || key.Identifier.IsEmpty || maxResults <= 0)
            {
                return Array.Empty<ushort>();
            }

            var matches = new List<ushort>();
            foreach (var mc in _mountedContainers.Values)
            {
                if (mc.GridId != gridId || !mc.AccountedInTerminal || mc.Item.Removed) { continue; }
                var inv = mc.Container.Inventory;
                if (inv == null) { continue; }
                if (inv.IsEmpty() && !XeExternalStorageRegistry.HasActiveExternalSlots(mc.Item)) { continue; }
                if (ContainerContainsKey(inv, key))
                {
                    matches.Add(mc.ContainerId);
                }
            }

            foreach (var cellMc in _mountedCells.Values)
            {
                if (cellMc.GridId != gridId || !cellMc.AccountedInTerminal || cellMc.Item.Removed) { continue; }
                if (cellMc.Cell.Store.HasKey(key) && !matches.Contains(cellMc.DriveId))
                {
                    matches.Add(cellMc.DriveId);
                }
            }

            matches.Sort();
            if (matches.Count > maxResults)
            {
                matches.RemoveRange(maxResults, matches.Count - maxResults);
            }
            return matches;
        }
    }
}
