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
        private bool IsCellEligibleForVanillaQuery(
            MountedCell cellMc,
            CharacterTeamType playerTeam,
            bool excludeOutposts,
            Character? actor)
        {
            if (cellMc.Item == null || cellMc.Item.Removed || !cellMc.AccountedInTerminal) { return false; }
            var sub = cellMc.Item.Submarine;
            if (!XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(sub, playerTeam)) { return false; }
            bool isPlayerSellableOutpost = sub != null && sub.AllowSellingItems;
            if (excludeOutposts && sub?.Info != null &&
                (sub.Info.Type == SubmarineType.Outpost || sub.Info.Type == SubmarineType.OutpostModule) &&
                !isPlayerSellableOutpost)
            {
                return false;
            }
            Submarine? anchorSub = actor?.Submarine ?? Submarine.MainSub;
            if (excludeOutposts && !isPlayerSellableOutpost && anchorSub != null && sub != anchorSub &&
                !sub!.IsConnectedTo(anchorSub) &&
                (playerTeam == CharacterTeamType.None || sub.TeamID != playerTeam))
            {
                return false;
            }
            if (actor != null && _boundNetwork != null && !_boundNetwork.HasStoragePermission(actor, cellMc.GridId))
            {
                return false;
            }
            return true;
        }

        private bool IsContainerEligibleForUpgradeQuery(
            MountedContainer mc,
            CharacterTeamType playerTeam,
            Character? actor)
        {
            if (mc.Item == null || mc.Item.Removed || !mc.AccountedInTerminal) { return false; }
            var sub = mc.Item.Submarine;
            if (!XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(sub, playerTeam)) { return false; }
            bool isPlayerSellableOutpost = sub != null && sub.AllowSellingItems;
            if (!isPlayerSellableOutpost && sub?.Info != null &&
                (sub.Info.Type == SubmarineType.Outpost || sub.Info.Type == SubmarineType.OutpostModule))
            {
                return false;
            }
            Submarine? anchorSub = actor?.Submarine ?? Submarine.MainSub;
            if (!isPlayerSellableOutpost && anchorSub != null && sub != anchorSub &&
                !sub!.IsConnectedTo(anchorSub) &&
                (playerTeam == CharacterTeamType.None || sub.TeamID != playerTeam))
            {
                return false;
            }
            if (actor != null && _boundNetwork != null && !_boundNetwork.HasStoragePermission(actor, mc.GridId))
            {
                return false;
            }
            if (actor != null && !XeDebugMode.Enabled && !mc.Container.HasRequiredItems(actor, addMessage: false))
            {
                return false;
            }
            return true;
        }

        public int CountPlayerSubVirtualStock(
            Identifier itemIdentifier,
            CharacterTeamType playerTeam = CharacterTeamType.None,
            bool excludeOutposts = true)
        {
            if (itemIdentifier.IsEmpty) { return 0; }
            EnsureNetworkBound();
            EnterMountsScope();
            try
            {
                int total = 0;
                foreach (var cellMc in _mountedCells.Values)
                {
                    if (!IsCellEligibleForVanillaQuery(cellMc, playerTeam, excludeOutposts, actor: null)) { continue; }
                    ushort gid = cellMc.GridId;
                    total += cellMc.Cell.Store.CountTotalItemsForIdentifier(
                        itemIdentifier,
                        includeNestedVault: false,
                        isKeyAllowed: k => !IsKeyAiLocked(gid, k),
                        emptyVaultOnly: true);
                }
                return total;
            }
            finally
            {
                ExitMountsScope();
            }
        }

        public int TryConsumeVirtualForMission(
            Identifier itemIdentifier,
            int requestedCount,
            CharacterTeamType playerTeam = CharacterTeamType.None,
            bool excludeOutposts = true)
        {
            if (itemIdentifier.IsEmpty || requestedCount <= 0) { return 0; }
            EnsureNetworkBound();
            EnterMountsScope();
            try
            {
                int remaining = requestedCount;
                var modifiedCells = new List<MountedCell>();
                foreach (var cellMc in _mountedCells.Values)
                {
                    if (remaining <= 0) { break; }
                    if (!IsCellEligibleForVanillaQuery(cellMc, playerTeam, excludeOutposts, actor: null)) { continue; }
                    ushort gid = cellMc.GridId;

                    int took = cellMc.Cell.Store.TryConsumeForMission(
                        itemIdentifier,
                        remaining,
                        isKeyAllowed: k => !IsKeyAiLocked(gid, k));
                    if (took > 0)
                    {
                        remaining -= took;
                        modifiedCells.Add(cellMc);
                    }
                }

                for (int i = 0; i < modifiedCells.Count; i++)
                {
                    var cellMc = modifiedCells[i];
                    MarkCellDirtyForSync(cellMc);
                    cellMc.Cell.SyncPayloadFromStore(force: true);
                }

                return requestedCount - remaining;
            }
            finally
            {
                ExitMountsScope();
            }
        }

        public void AccumulatePlayerSubVirtualOwnedCounts(
            Dictionary<Identifier, (int NonEmpty, int Total)> dest,
            CharacterTeamType playerTeam = CharacterTeamType.None,
            bool excludeOutposts = true,
            Character? actor = null)
        {
            if (dest == null) { return; }
            EnsureNetworkBound();
            EnterMountsScope();
            try
            {
                foreach (var cellMc in _mountedCells.Values)
                {
                    if (!IsCellEligibleForVanillaQuery(cellMc, playerTeam, excludeOutposts, actor)) { continue; }
                    cellMc.Cell.Store.AccumulateOwnedCounts(dest);
                }
            }
            finally
            {
                ExitMountsScope();
            }
        }

        /// <summary>
        /// Unified upgrade/colony-build stock query covering ME L1, clean stateless Armory Vault items,
        /// and active external IO Storage / Item IO Framework overflow slots on player subs &amp; player outposts.
        /// </summary>
        public void CollectPlayerSubUpgradeEligibleCounts(
            Dictionary<Identifier, int> dest,
            CharacterTeamType playerTeam = CharacterTeamType.None,
            Character? actor = null)
        {
            if (dest == null) { return; }
            EnsureNetworkBound();
            EnterMountsScope();
            try
            {
                string? currentLevelSeed = GameMain.GameSession?.LevelData?.Seed;
                foreach (var cellMc in _mountedCells.Values)
                {
                    if (!IsCellEligibleForVanillaQuery(cellMc, playerTeam, excludeOutposts: true, actor)) { continue; }
                    ushort gid = cellMc.GridId;
                    Func<XeItemKey, bool> predicate = k => !IsKeyAiLocked(gid, k);
                    cellMc.Cell.Store.CollectL1CountsByIdentifier(dest, predicate, usableOnly: true);
                    cellMc.Cell.Store.CollectSellableStatelessVaultCounts(dest, predicate, static _ => 0, currentLevelSeed);
                }

                var extSlots = new List<XeExternalStorageSlot>();
                foreach (var mc in _mountedContainers.Values)
                {
                    if (!IsContainerEligibleForUpgradeQuery(mc, playerTeam, actor)) { continue; }
                    ushort gid = mc.GridId;
                    extSlots.Clear();
                    XeExternalStorageRegistry.CollectSlots(mc.Item, extSlots);
                    for (int s = 0; s < extSlots.Count; s++)
                    {
                        var slot = extSlots[s];
                        if (!slot.IsValid || slot.CurrentCount <= 0 || slot.ItemPrefab == null) { continue; }
                        if (IsKeyAiLocked(gid, slot.Key)) { continue; }
                        if (slot.ItemPrefab.Health > 0f && slot.ConditionPercentage <= 0.01f) { continue; }
                        var id = slot.ItemPrefab.Identifier;
                        dest.TryGetValue(id, out int prev);
                        dest[id] = prev + slot.CurrentCount;
                    }
                    if (mc.Container.Inventory is { } inv && !inv.IsEmpty())
                    {
                        using var snap = XeInventorySnapshot.SnapshotAll(inv);
                        for (int i = 0; i < snap.Count; i++)
                        {
                            var child = snap[i];
                            if (child == null || child.Removed || child.IsInRemoveQueue) { continue; }
                            extSlots.Clear();
                            XeExternalStorageRegistry.CollectSlots(child, extSlots);
                            for (int s = 0; s < extSlots.Count; s++)
                            {
                                var slot = extSlots[s];
                                if (!slot.IsValid || slot.CurrentCount <= 0 || slot.ItemPrefab == null) { continue; }
                                if (IsKeyAiLocked(gid, slot.Key)) { continue; }
                                if (slot.ItemPrefab.Health > 0f && slot.ConditionPercentage <= 0.01f) { continue; }
                                var id = slot.ItemPrefab.Identifier;
                                dest.TryGetValue(id, out int prev);
                                dest[id] = prev + slot.CurrentCount;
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

        public int TryConsumePlayerSubUpgradeEligibleMatching(
            Func<ItemPrefab, bool> prefabPredicate,
            int requestedCount,
            CharacterTeamType playerTeam = CharacterTeamType.None,
            Character? actor = null)
        {
            if (prefabPredicate == null || requestedCount <= 0) { return 0; }
            EnsureNetworkBound();
            EnterMountsScope();
            try
            {
                int remaining = requestedCount;
                var modifiedCells = new HashSet<MountedCell>();
                string? currentLevelSeed = GameMain.GameSession?.LevelData?.Seed;

                // Pass 1: ME L1
                foreach (var cellMc in _mountedCells.Values)
                {
                    if (remaining <= 0) { break; }
                    if (!IsCellEligibleForVanillaQuery(cellMc, playerTeam, excludeOutposts: true, actor)) { continue; }
                    ushort gid = cellMc.GridId;
                    int took = cellMc.Cell.Store.TryConsumeL1Matching(k =>
                    {
                        if (IsKeyAiLocked(gid, k)) { return false; }
                        return ItemPrefab.Prefabs.TryGet(k.Identifier, out var pf) && pf != null && prefabPredicate(pf);
                    }, remaining, usableOnly: true);
                    if (took > 0)
                    {
                        remaining -= took;
                        modifiedCells.Add(cellMc);
                    }
                }

                // Pass 2: clean stateless Armory Vault items
                if (remaining > 0)
                {
                    foreach (var cellMc in _mountedCells.Values)
                    {
                        if (remaining <= 0) { break; }
                        if (!IsCellEligibleForVanillaQuery(cellMc, playerTeam, excludeOutposts: true, actor)) { continue; }
                        ushort gid = cellMc.GridId;
                        int took = cellMc.Cell.Store.TryConsumeSellableStatelessVaultMatching(k =>
                        {
                            if (IsKeyAiLocked(gid, k)) { return false; }
                            return ItemPrefab.Prefabs.TryGet(k.Identifier, out var pf) && pf != null && prefabPredicate(pf);
                        }, remaining, static _ => 0, currentLevelSeed);
                        if (took > 0)
                        {
                            remaining -= took;
                            modifiedCells.Add(cellMc);
                        }
                    }
                }

                // Pass 3: active external IO Storage / Item IO Framework overflow slots on eligible cabinets
                if (remaining > 0)
                {
                    var extSlots = new List<XeExternalStorageSlot>();
                    foreach (var mc in _mountedContainers.Values)
                    {
                        if (remaining <= 0) { break; }
                        if (!IsContainerEligibleForUpgradeQuery(mc, playerTeam, actor)) { continue; }
                        ushort gid = mc.GridId;
                        extSlots.Clear();
                        XeExternalStorageRegistry.CollectSlots(mc.Item, extSlots);
                        for (int s = 0; s < extSlots.Count && remaining > 0; s++)
                        {
                            var slot = extSlots[s];
                            if (!slot.IsValid || slot.CurrentCount <= 0 || slot.ItemPrefab == null) { continue; }
                            if (IsKeyAiLocked(gid, slot.Key) || !prefabPredicate(slot.ItemPrefab)) { continue; }
                            if (slot.ItemPrefab.Health > 0f && slot.ConditionPercentage <= 0.01f) { continue; }
                            int consumed = XeExternalStorageRegistry.TryConsume(in slot, remaining);
                            if (consumed > 0)
                            {
                                remaining -= consumed;
                                _dirtyQueue.Enqueue(mc.ContainerId);
                            }
                        }

                        if (remaining > 0 && mc.Container.Inventory is { } inv && !inv.IsEmpty())
                        {
                            using var snap = XeInventorySnapshot.SnapshotAll(inv);
                            for (int i = 0; i < snap.Count && remaining > 0; i++)
                            {
                                var child = snap[i];
                                if (child == null || child.Removed || child.IsInRemoveQueue) { continue; }
                                extSlots.Clear();
                                XeExternalStorageRegistry.CollectSlots(child, extSlots);
                                for (int s = 0; s < extSlots.Count && remaining > 0; s++)
                                {
                                    var slot = extSlots[s];
                                    if (!slot.IsValid || slot.CurrentCount <= 0 || slot.ItemPrefab == null) { continue; }
                                    if (IsKeyAiLocked(gid, slot.Key) || !prefabPredicate(slot.ItemPrefab)) { continue; }
                                    if (slot.ItemPrefab.Health > 0f && slot.ConditionPercentage <= 0.01f) { continue; }
                                    int consumed = XeExternalStorageRegistry.TryConsume(in slot, remaining);
                                    if (consumed > 0)
                                    {
                                        remaining -= consumed;
                                        _dirtyQueue.Enqueue(mc.ContainerId);
                                        _dirtyQueue.Enqueue(child.ID);
                                    }
                                }
                            }
                        }
                    }
                }

                foreach (var cellMc in modifiedCells)
                {
                    MarkCellDirtyForSync(cellMc);
                    cellMc.Cell.SyncPayloadFromStore(force: true);
                }

                return requestedCount - remaining;
            }
            finally
            {
                ExitMountsScope();
            }
        }

        public void CollectPlayerSubVirtualL1Counts(
            Dictionary<Identifier, int> dest,
            bool excludeAiLocked = true,
            bool usableOnly = true,
            CharacterTeamType playerTeam = CharacterTeamType.None,
            bool excludeOutposts = true,
            Character? actor = null)
        {
            if (dest == null) { return; }
            EnsureNetworkBound();
            EnterMountsScope();
            try
            {
                foreach (var cellMc in _mountedCells.Values)
                {
                    if (!IsCellEligibleForVanillaQuery(cellMc, playerTeam, excludeOutposts, actor)) { continue; }
                    ushort gid = cellMc.GridId;
                    cellMc.Cell.Store.CollectL1CountsByIdentifier(
                        dest,
                        excludeAiLocked ? k => !IsKeyAiLocked(gid, k) : null,
                        usableOnly);
                }
            }
            finally
            {
                ExitMountsScope();
            }
        }

        public int CountPlayerSubVirtualL1Matching(
            Func<ItemPrefab, bool> prefabPredicate,
            bool excludeAiLocked = true,
            bool usableOnly = true,
            CharacterTeamType playerTeam = CharacterTeamType.None,
            bool excludeOutposts = true)
        {
            if (prefabPredicate == null) { return 0; }
            EnsureNetworkBound();
            EnterMountsScope();
            try
            {
                int total = 0;
                foreach (var cellMc in _mountedCells.Values)
                {
                    if (!IsCellEligibleForVanillaQuery(cellMc, playerTeam, excludeOutposts, actor: null)) { continue; }
                    ushort gid = cellMc.GridId;
                    total += cellMc.Cell.Store.CountL1Matching(k =>
                    {
                        if (excludeAiLocked && IsKeyAiLocked(gid, k)) { return false; }
                        return ItemPrefab.Prefabs.TryGet(k.Identifier, out var pf) && pf != null && prefabPredicate(pf);
                    }, usableOnly);
                }
                return total;
            }
            finally
            {
                ExitMountsScope();
            }
        }

        private static int GetMinSellCondition10(Identifier id)
        {
            return ItemPrefab.Prefabs.TryGet(id, out var pf) && pf != null && pf.AllowSellingWhenBroken ? 0 : 900;
        }

        public void CollectPlayerSubVirtualSellableCounts(
            Dictionary<Identifier, int> dest,
            CharacterTeamType playerTeam = CharacterTeamType.None,
            bool excludeOutposts = true,
            Character? actor = null)
        {
            if (dest == null) { return; }
            EnsureNetworkBound();
            EnterMountsScope();
            try
            {
                string? currentLevelSeed = GameMain.GameSession?.LevelData?.Seed;
                foreach (var cellMc in _mountedCells.Values)
                {
                    if (!IsCellEligibleForVanillaQuery(cellMc, playerTeam, excludeOutposts, actor)) { continue; }
                    ushort gid = cellMc.GridId;
                    Func<XeItemKey, bool> predicate = k => !IsKeyAiLocked(gid, k);
                    cellMc.Cell.Store.CollectL1CountsByIdentifier(
                        dest,
                        predicate,
                        usableOnly: true,
                        minCondition10ById: GetMinSellCondition10);
                    cellMc.Cell.Store.CollectSellableStatelessVaultCounts(
                        dest,
                        predicate,
                        GetMinSellCondition10,
                        currentLevelSeed);
                }
            }
            finally
            {
                ExitMountsScope();
            }
        }

        public int TryConsumePlayerSubVirtualSellableMatching(
            Func<ItemPrefab, bool> prefabPredicate,
            int requestedCount,
            CharacterTeamType playerTeam = CharacterTeamType.None,
            bool excludeOutposts = true,
            Character? actor = null)
        {
            if (prefabPredicate == null || requestedCount <= 0) { return 0; }
            EnsureNetworkBound();
            EnterMountsScope();
            try
            {
                int remaining = requestedCount;
                var modifiedCells = new HashSet<MountedCell>();
                string? currentLevelSeed = GameMain.GameSession?.LevelData?.Seed;

                // Pass 1: consume L1 bulk items first (lower quality first inside each cell).
                foreach (var cellMc in _mountedCells.Values)
                {
                    if (remaining <= 0) { break; }
                    if (!IsCellEligibleForVanillaQuery(cellMc, playerTeam, excludeOutposts, actor)) { continue; }
                    ushort gid = cellMc.GridId;
                    int took = cellMc.Cell.Store.TryConsumeL1Matching(k =>
                    {
                        if (IsKeyAiLocked(gid, k)) { return false; }
                        return ItemPrefab.Prefabs.TryGet(k.Identifier, out var pf) && pf != null && prefabPredicate(pf);
                    }, remaining, usableOnly: true, minCondition10ById: GetMinSellCondition10);
                    if (took > 0)
                    {
                        remaining -= took;
                        modifiedCells.Add(cellMc);
                    }
                }

                // Pass 2: fallback for clean stateless items still sitting in ArmoryCells.
                if (remaining > 0)
                {
                    foreach (var cellMc in _mountedCells.Values)
                    {
                        if (remaining <= 0) { break; }
                        if (!IsCellEligibleForVanillaQuery(cellMc, playerTeam, excludeOutposts, actor)) { continue; }
                        ushort gid = cellMc.GridId;
                        int took = cellMc.Cell.Store.TryConsumeSellableStatelessVaultMatching(k =>
                        {
                            if (IsKeyAiLocked(gid, k)) { return false; }
                            return ItemPrefab.Prefabs.TryGet(k.Identifier, out var pf) && pf != null && prefabPredicate(pf);
                        }, remaining, GetMinSellCondition10, currentLevelSeed);
                        if (took > 0)
                        {
                            remaining -= took;
                            modifiedCells.Add(cellMc);
                        }
                    }
                }

                foreach (var cellMc in modifiedCells)
                {
                    MarkCellDirtyForSync(cellMc);
                    cellMc.Cell.SyncPayloadFromStore(force: true);
                }

                return requestedCount - remaining;
            }
            finally
            {
                ExitMountsScope();
            }
        }

        public int TryConsumePlayerSubVirtualL1Matching(
            Func<ItemPrefab, bool> prefabPredicate,
            int requestedCount,
            bool excludeAiLocked = true,
            bool usableOnly = true,
            CharacterTeamType playerTeam = CharacterTeamType.None,
            bool excludeOutposts = true,
            Character? actor = null)
        {
            if (prefabPredicate == null || requestedCount <= 0) { return 0; }
            EnsureNetworkBound();
            EnterMountsScope();
            try
            {
                int remaining = requestedCount;
                var modifiedCells = new List<MountedCell>();
                foreach (var cellMc in _mountedCells.Values)
                {
                    if (remaining <= 0) { break; }
                    if (!IsCellEligibleForVanillaQuery(cellMc, playerTeam, excludeOutposts, actor)) { continue; }
                    ushort gid = cellMc.GridId;
                    int took = cellMc.Cell.Store.TryConsumeL1Matching(k =>
                    {
                        if (excludeAiLocked && IsKeyAiLocked(gid, k)) { return false; }
                        return ItemPrefab.Prefabs.TryGet(k.Identifier, out var pf) && pf != null && prefabPredicate(pf);
                    }, remaining, usableOnly);
                    if (took > 0)
                    {
                        remaining -= took;
                        modifiedCells.Add(cellMc);
                    }
                }

                for (int i = 0; i < modifiedCells.Count; i++)
                {
                    var cellMc = modifiedCells[i];
                    MarkCellDirtyForSync(cellMc);
                    cellMc.Cell.SyncPayloadFromStore(force: true);
                }

                return requestedCount - remaining;
            }
            finally
            {
                ExitMountsScope();
            }
        }

        public bool HasNeedyConfiguredCabinetForItem(ushort gridId, Item? item, Character? actor = null)
        {
            if (gridId == 0 || item == null || item.Removed || item.Prefab == null) { return false; }
            EnsureNetworkBound();
            var cabinetIds = _gridLinkedCabinets(gridId);
            if (cabinetIds == null || cabinetIds.Count == 0) { return false; }

            Identifier itemId = item.Prefab.Identifier;
            string itemIdStr = itemId.Value;

            for (int i = 0; i < cabinetIds.Count; i++)
            {
                ushort containerId = cabinetIds[i];
                if (!ResolveCabinetHostAndConfig(containerId, out _, out var cfg)) { continue; }
                if (cfg.AccessMode == XeAccessMode.ReadOnly) { continue; }
                if (!_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { continue; }
                var inv = mc.Container.Inventory;
                if (inv == null || !mc.Container.CanBeContained(item) || !inv.CanBePut(item)) { continue; }
                if (actor != null && !XeDebugMode.Enabled && !mc.Container.HasRequiredItems(actor, addMessage: false)) { continue; }

                if (cfg.Role == XeBusRole.PickupOut)
                {
                    if (!string.IsNullOrWhiteSpace(cfg.StockQuota))
                    {
                        var quotas = XeTagFilter.ParseStockQuota(cfg.StockQuota);
                        var allLogical = new Dictionary<Identifier, int>();
                        var usableLogical = new Dictionary<Identifier, int>();
                        XeContainerLogicalStock.AccumulateLogicalCounts(mc.Item, inv, usableLogical, allLogical);
                        for (int q = 0; q < quotas.Length; q++)
                        {
                            if (quotas[q].Identifier != itemId || quotas[q].TargetCount <= 0) { continue; }
                            allLogical.TryGetValue(itemId, out int current);
                            if (current < quotas[q].TargetCount)
                            {
                                return true;
                            }
                        }
                    }
                    continue;
                }

                if (cfg.Role == XeBusRole.Storage)
                {
                    if (!string.IsNullOrWhiteSpace(cfg.AllowTags) && CabinetMatchesItem(cfg, item))
                    {
                        var tokens = XeTagFilter.ParseTokens(cfg.AllowTags);
                        for (int t = 0; t < tokens.Length; t++)
                        {
                            if (string.Equals(tokens[t], itemIdStr, StringComparison.OrdinalIgnoreCase))
                            {
                                return true;
                            }
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(cfg.KeepList))
                    {
                        var keeps = XeTagFilter.ParseKeepList(cfg.KeepList);
                        var allLogical = new Dictionary<Identifier, int>();
                        var usableLogical = new Dictionary<Identifier, int>();
                        XeContainerLogicalStock.AccumulateLogicalCounts(mc.Item, inv, usableLogical, allLogical);
                        for (int k = 0; k < keeps.Length; k++)
                        {
                            if (string.Equals(keeps[k].Token, itemIdStr, StringComparison.OrdinalIgnoreCase))
                            {
                                allLogical.TryGetValue(itemId, out int curKeep);
                                if (keeps[k].MaxCount == int.MaxValue || curKeep < keeps[k].MaxCount)
                                {
                                    return true;
                                }
                            }
                        }
                    }
                }
            }

            return false;
        }

        public bool CanAcceptCleanupItem(ushort gridId, Item? item)
        {
            if (gridId == 0 || item == null || item.Removed || item.Prefab == null) { return false; }
            EnsureNetworkBound();
            var driveIds = _gridDrives(gridId);
            var cabinetIds = _gridLinkedCabinets(gridId);
            bool hasDrives = driveIds != null && driveIds.Count > 0;
            bool hasCabinets = cabinetIds != null && cabinetIds.Count > 0;
            if (!hasDrives && !hasCabinets) { return false; }

            var key = XeItemVariantHelper.BuildItemKey(item, out _);
            if (IsKeyAiLocked(gridId, key)) { return false; }

            EnterMountsScope();
            try
            {
                // 1) Check writable linked physical Storage cabinets (excluding portable allowcleanup crates).
                if (hasCabinets)
                {
                    for (int c = 0; c < cabinetIds!.Count; c++)
                    {
                        ushort containerId = cabinetIds[c];
                        if (!ResolveCabinetHostAndConfig(containerId, out _, out var cfg) ||
                            cfg.Role != XeBusRole.Storage ||
                            cfg.AccessMode == XeAccessMode.ReadOnly)
                        {
                            continue;
                        }
                        if (!CabinetMatchesItem(cfg, item)) { continue; }
                        if (!_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { continue; }
                        if (mc.Item.HasTag(Tags.AllowCleanup)) { continue; }
                        if (mc.Container.Inventory == null) { continue; }
                        if (!XeDebugMode.Enabled && !mc.Container.HasRequiredItems(null, addMessage: false)) { continue; }
                        if (mc.Container.CanBeContained(item) && mc.Container.Inventory.CanBePut(item))
                        {
                            return true;
                        }
                    }
                }

                // 2) Check writable virtual cells.
                if (!hasDrives) { return false; }
                if (!CanStoreInAnyVirtualCell(item, out bool requiresVault, out int vaultSubCount))
                {
                    return false;
                }
                if (!requiresVault)
                {
                    key = new XeItemKey(item.Prefab.Identifier, item.Quality);
                }

                var writableDrives = new List<(ushort DriveId, XeDriveComponent Drive, List<ushort> CellIds)>(driveIds!.Count);
                for (int d = 0; d < driveIds.Count; d++)
                {
                    ushort driveId = driveIds[d];
                    var drive = FindDriveComponent(driveId);
                    if (drive == null || drive.AccessMode == XeAccessMode.ReadOnly) { continue; }
                    if (!_driveToCells.TryGetValue(driveId, out var cellIds)) { continue; }
                    writableDrives.Add((driveId, drive, cellIds));
                }
                if (writableDrives.Count == 0) { return false; }

                var candidates = new List<InsertBusSlotCandidate<InsertDestination>>(4);
                CollectVirtualCellInsertCandidates(writableDrives, item, key, requiresVault, vaultSubCount, candidates);
                return candidates.Count > 0;
            }
            finally
            {
                ExitMountsScope();
            }
        }

        private void MarkCellDirtyForSync(MountedCell mc)
        {
            mc.Cell.MarkPayloadDirty();
            _dirtyPayloadCells.Add(mc.Cell);
            if (mc.AccountedInTerminal)
            {
                _dirtyAccountingCellIds.Add(mc.CellId);
            }
            BumpGridInventoryVersion(mc.GridId);
        }

        public void FlushDirtyCellPayloads()
        {
            if (_dirtyPayloadCells.Count == 0) { return; }

            // Use a local snapshot so re-entrant event listeners (e.g., OnCellProtectStateChanged)
            // can never clear the buffer currently being iterated.
            var snapshot = new List<XeStorageCellComponent>(_dirtyPayloadCells);
            _dirtyPayloadCells.Clear();

            for (int i = 0; i < snapshot.Count; i++)
            {
                var cell = snapshot[i];
                if (cell.Item != null && !cell.Item.Removed)
                {
                    cell.SyncPayloadFromStore(force: false);
                }
            }
        }

    }
}
