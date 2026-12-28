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
        private readonly struct SortableContainerEntry
        {
            public MountedContainer Mounted { get; }
            public XeBusConfig? Config { get; }
            public ushort BusId { get; }
            public int Priority { get; }

            public SortableContainerEntry(MountedContainer mounted, XeBusConfig? config, ushort busId, int priority)
            {
                Mounted = mounted;
                Config = config;
                BusId = busId;
                Priority = priority;
            }
        }

        private List<SortableContainerEntry> CollectSortableStorageContainers(
            ushort gridId,
            Character? actor,
            bool skipSuitLockers,
            bool excludeExternalStorage = true)
        {
            var byContainerId = new Dictionary<ushort, SortableContainerEntry>();

            var cabinetIds = _gridLinkedCabinets(gridId);
            if (cabinetIds != null)
            {
                for (int c = 0; c < cabinetIds.Count; c++)
                {
                    ushort containerId = cabinetIds[c];
                    if (!ResolveCabinetHostAndConfig(containerId, out _, out var cfg) ||
                        cfg.Role != XeBusRole.Storage ||
                        cfg.AccessMode != XeAccessMode.ReadWrite)
                    {
                        continue;
                    }

                    if (!_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { continue; }
                    if (mc.Container.Inventory == null) { continue; }
                    if (IsAnyRefillStation(mc.Item) || mc.Item.HasTag(DontTakeTag)) { continue; }
                    if (excludeExternalStorage && XeExternalStorageRegistry.IsExternalStorageItem(mc.Item)) { continue; }
                    if (skipSuitLockers && IsDivingSuitLocker(mc.Item)) { continue; }
                    if (!XeDebugMode.Enabled && actor != null && !mc.Container.HasRequiredItems(actor, addMessage: false)) { continue; }
                    if (IsContainerSelectedByAnyCharacter(mc.Item)) { continue; }

                    if (!byContainerId.TryGetValue(containerId, out var existing) || cfg.Priority > existing.Priority)
                    {
                        byContainerId[containerId] = new SortableContainerEntry(mc, cfg, containerId, cfg.Priority);
                    }
                }
            }

            if (_debugVirtualContainersByGrid.TryGetValue(gridId, out var virtualIds))
            {
                for (int c = 0; c < virtualIds.Count; c++)
                {
                    ushort containerId = virtualIds[c];
                    if (byContainerId.ContainsKey(containerId)) { continue; }
                    if (!_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { continue; }
                    if (mc.Container.Inventory == null) { continue; }
                    if (IsAnyRefillStation(mc.Item) || mc.Item.HasTag(DontTakeTag)) { continue; }
                    if (excludeExternalStorage && XeExternalStorageRegistry.IsExternalStorageItem(mc.Item)) { continue; }
                    if (skipSuitLockers && IsDivingSuitLocker(mc.Item)) { continue; }
                    if (!XeDebugMode.Enabled && actor != null && !mc.Container.HasRequiredItems(actor, addMessage: false)) { continue; }
                    if (IsContainerSelectedByAnyCharacter(mc.Item)) { continue; }

                    byContainerId[containerId] = new SortableContainerEntry(mc, config: null, busId: 0, priority: 0);
                }
            }

            var result = new List<SortableContainerEntry>(byContainerId.Values);
            result.Sort(static (a, b) => a.Mounted.ContainerId.CompareTo(b.Mounted.ContainerId));
            return result;
        }

        public XeCommandResult ExecuteSortContainers(Character? actor, ushort terminalId)
        {
            // xe-physical-only: cabinet-to-cabinet physical sorting explicitly skips external overflow containers (IoBox/ItemStorageBox).
            EnsureNetworkBound();
            if (!ValidateTerminalInteraction(actor, terminalId, out _, out var grid, out var fail))
            {
                return fail;
            }

            var containers = CollectSortableStorageContainers(grid!.GridId, actor, skipSuitLockers: false);
            if (containers.Count <= 1)
            {
                return XeCommandResult.Ok(0, "xe.msg.alreadysorted");
            }

            const int maxSortMoves = 256;
            int moved = 0;

            EnterMountsScope();
            try
            {
                for (int s = 0; s < containers.Count && moved < maxSortMoves; s++)
                {
                    var src = containers[s];
                    if (src.Mounted.Item.HasTag(Tags.DontSellItems)) { continue; }
                    if (XeExternalStorageRegistry.HasLockedOrUncertainStorage(src.Mounted.Item)) { continue; }
                    var srcInv = src.Mounted.Container.Inventory;
                    if (srcInv == null || srcInv.IsEmpty()) { continue; }

                    var items = SnapshotInventoryItems(srcInv);
                    var keepRules = src.Config != null ? XeTagFilter.ParseKeepList(src.Config.KeepList) : Array.Empty<XeTagFilter.XeKeepRule>();
                    bool invertKeep = src.Config?.InvertKeepList == true;
                    var keepSeen = keepRules.Length > 0 ? new Dictionary<Identifier, int>() : null;
                    for (int i = 0; i < items.Count && moved < maxSortMoves; i++)
                    {
                        var item = items[i];
                        if (!XeItemPolicy.CanMoveAutomatedItem(
                                item,
                                _pendingVirtualRemoveIds,
                                respectAiLock: true,
                                allowExternalStorage: false,
                                isKeyAiLocked: it => IsKeyAiLocked(grid.GridId, XeItemVariantHelper.BuildItemKey(it, out _))))
                        {
                            continue;
                        }
                        if (keepSeen != null && item.Prefab != null &&
                            XeTagFilter.ShouldKeepInCabinet(keepRules, invertKeep, item.Prefab.Identifier, item.Prefab.Category, item.Prefab.Tags, keepSeen))
                        {
                            continue;
                        }

                        int currentTier = ComputeContainerPreferenceTier(src.Config, src.Mounted.Container, item);
                        int currentPriority = src.Priority;

                        var destCandidates = new List<(int Tier, int Priority, ushort ContainerId, MountedContainer DestMc)>();
                        for (int d = 0; d < containers.Count; d++)
                        {
                            var dst = containers[d];
                            if (dst.Mounted.ContainerId == src.Mounted.ContainerId) { continue; }
                            if (dst.Config != null && !CabinetMatchesItem(dst.Config, item)) { continue; }
                            if (!dst.Mounted.Container.CanBeContained(item)) { continue; }

                            int destTier = ComputeContainerPreferenceTier(dst.Config, dst.Mounted.Container, item);
                            int destPriority = dst.Priority;
                            bool strictlyBetter = destTier > currentTier ||
                                                  (destTier == currentTier && destPriority > currentPriority);
                            if (strictlyBetter)
                            {
                                destCandidates.Add((destTier, destPriority, dst.Mounted.ContainerId, dst.Mounted));
                            }
                        }

                        if (destCandidates.Count == 0) { continue; }

                        destCandidates.Sort(static (a, b) =>
                        {
                            int tierCmp = b.Tier.CompareTo(a.Tier);
                            if (tierCmp != 0) { return tierCmp; }
                            int prioCmp = b.Priority.CompareTo(a.Priority);
                            if (prioCmp != 0) { return prioCmp; }
                            return a.ContainerId.CompareTo(b.ContainerId);
                        });

                        for (int k = 0; k < destCandidates.Count; k++)
                        {
                            var destInv = destCandidates[k].DestMc.Container.Inventory;
                            if (destInv == null || ReferenceEquals(destInv, srcInv)) { continue; }

                            if (destInv.TryPutItem(item, actor, allowedSlots: null, createNetworkEvent: true))
                            {
                                SyncSourceInventoryInMp(srcInv, destInv);
                                moved++;
                                break;
                            }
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
                return XeCommandResult.Ok(moved, "xe.msg.sorted");
            }

            return XeCommandResult.Ok(0, "xe.msg.alreadysorted");
        }

        public XeCommandResult ExecuteImportCabinetsToDrives(Character? actor, ushort terminalId)
        {
            EnsureNetworkBound();
            if (!ValidateTerminalInteraction(actor, terminalId, out _, out var grid, out var fail))
            {
                return fail;
            }

            var driveIds = _gridDrives(grid!.GridId);
            var writableDrives = new List<(ushort DriveId, XeDriveComponent Drive, List<ushort> CellIds)>();
            if (driveIds != null)
            {
                for (int d = 0; d < driveIds.Count; d++)
                {
                    ushort driveId = driveIds[d];
                    var drive = FindDriveComponent(driveId);
                    if (drive == null || drive.AccessMode == XeAccessMode.ReadOnly) { continue; }
                    if (!_driveToCells.TryGetValue(driveId, out var cellIds) || cellIds.Count == 0) { continue; }
                    writableDrives.Add((driveId, drive, cellIds));
                }
            }

            if (writableDrives.Count == 0)
            {
                return XeCommandResult.Fail(XeResultCode.NoMatchingBus, "xe.msg.nodrives");
            }

            var containers = CollectSortableStorageContainers(grid.GridId, actor, skipSuitLockers: true, excludeExternalStorage: false);
            if (containers.Count == 0)
            {
                return XeCommandResult.Ok(0, "xe.msg.nothingtoimport");
            }

            const int maxImportItems = 512;
            int moved = 0;
            bool sawFull = false;

            EnterMountsScope();
            try
            {
                for (int s = 0; s < containers.Count && moved < maxImportItems; s++)
                {
                    var src = containers[s];
                    if (src.Mounted.Item.HasTag(Tags.DontSellItems)) { continue; }
                    if (XeExternalStorageRegistry.HasLockedOrUncertainStorage(src.Mounted.Item)) { continue; }
                    var srcInv = src.Mounted.Container.Inventory;
                    if (srcInv == null) { continue; }

                    var extSlots = new List<XeExternalStorageSlot>();
                    XeExternalStorageRegistry.CollectSlots(src.Mounted.Item, extSlots);
                    if (srcInv.IsEmpty() && extSlots.Count == 0) { continue; }

                    var keepRules = src.Config != null ? XeTagFilter.ParseKeepList(src.Config.KeepList) : Array.Empty<XeTagFilter.XeKeepRule>();
                    bool invertKeep = src.Config?.InvertKeepList == true;
                    var keepSeen = keepRules.Length > 0 ? new Dictionary<Identifier, int>() : null;
                    var items = SnapshotInventoryItems(srcInv);
                    var keepPhysical = new HashSet<ushort>();
                    if (keepSeen != null)
                    {
                        for (int i = 0; i < items.Count; i++)
                        {
                            var item = items[i];
                            if (!XeItemPolicy.CanMoveAutomatedItem(
                                    item,
                                    _pendingVirtualRemoveIds,
                                    respectAiLock: true,
                                    allowExternalStorage: false,
                                    isKeyAiLocked: it => IsKeyAiLocked(grid.GridId, XeItemVariantHelper.BuildItemKey(it, out _))))
                            {
                                continue;
                            }
                            if (XeTagFilter.ShouldKeepInCabinet(keepRules, invertKeep, item.Prefab.Identifier, item.Prefab.Category, item.Prefab.Tags, keepSeen))
                            {
                                keepPhysical.Add(item.ID);
                            }
                        }
                    }

                    var remainingVirtualBySlot = BuildVirtualCountBySlot(extSlots);
                    // Step 1: Bulk-import non-kept external virtual overflow directly into ME cells first.
                    for (int e = 0; e < extSlots.Count && moved < maxImportItems; e++)
                    {
                        var ext = extSlots[e];
                        if (ext.CurrentCount <= 0 || ext.ItemPrefab == null) { continue; }
                        int allowedKeepVirtual = 0;
                        if (keepSeen != null)
                        {
                            for (int u = 0; u < ext.CurrentCount; u++)
                            {
                                if (XeTagFilter.ShouldKeepInCabinet(keepRules, invertKeep, ext.ItemPrefab.Identifier, ext.ItemPrefab.Category, ext.ItemPrefab.Tags, keepSeen))
                                {
                                    allowedKeepVirtual++;
                                }
                            }
                        }
                        int takeCount = Math.Min(ext.CurrentCount - allowedKeepVirtual, maxImportItems - moved);
                        if (takeCount <= 0) { continue; }
                        int drained = TryTransferExternalSlotUnitsToGrid(grid.GridId, src.Mounted.ContainerId, ext, takeCount, dirtyCells: null, cellsOnly: true);
                        if (drained > 0)
                        {
                            DecrementVirtualCountBySlot(remainingVirtualBySlot, ext.PhysicalSlotIndex, drained);
                            moved += drained;
                        }
                        else if (CanStorePrefabInVirtualCell(ext.ItemPrefab))
                        {
                            sawFull = true;
                        }
                    }

                    // Step 2: Import physical items only when their slot has zero remaining external virtual overflow.
                    for (int i = 0; i < items.Count && moved < maxImportItems; i++)
                    {
                        var item = items[i];
                        if (!XeItemPolicy.CanMoveAutomatedItem(
                                item,
                                _pendingVirtualRemoveIds,
                                respectAiLock: true,
                                allowExternalStorage: false,
                                isKeyAiLocked: it => IsKeyAiLocked(grid.GridId, XeItemVariantHelper.BuildItemKey(it, out _))))
                        {
                            continue;
                        }
                        if (!XeExternalStorageRegistry.CanMutatePhysicalSlot(src.Mounted.Item, srcInv.FindIndex(item), remainingVirtualBySlot))
                        {
                            continue;
                        }
                        if (keepPhysical.Contains(item.ID))
                        {
                            continue;
                        }
                        if (!CanStoreInAnyVirtualCell(item, out bool requiresVault, out int vaultSubCount)) { continue; }

                        var key = requiresVault
                            ? XeItemVariantHelper.BuildItemKey(item, out _)
                            : new XeItemKey(item.Prefab.Identifier, item.Quality);
                        var cellCandidates = new List<InsertBusSlotCandidate<InsertDestination>>();
                        bool sawMatchedDrive = CollectVirtualCellInsertCandidates(
                            writableDrives,
                            item,
                            key,
                            requiresVault,
                            vaultSubCount,
                            cellCandidates);

                        if (cellCandidates.Count == 0)
                        {
                            if (sawMatchedDrive) { sawFull = true; }
                            continue;
                        }

                        var ordered = SmartItemPicker.OrderInsertCandidates(cellCandidates);
                        for (int k = 0; k < ordered.Count; k++)
                        {
                            if (ordered[k].Container.VirtualCell is { } cellMc &&
                                TryInsertItemIntoVirtualCell(cellMc, item, key, requiresVault))
                            {
                                moved++;
                                break;
                            }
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
                return XeCommandResult.Ok(moved, sawFull ? "xe.msg.importedpartial" : "xe.msg.importedtodrives");
            }

            if (sawFull)
            {
                return XeCommandResult.Fail(XeResultCode.ContainerFull, "xe.result.containerfull");
            }

            return XeCommandResult.Ok(0, "xe.msg.nothingtoimport");
        }

        private static readonly Identifier CrateTag = new("crate");
        private static readonly Identifier CargoContainerTag = new("cargocontainer");

        public static bool IsSafeAutoUnpackCrateFlags(
            bool hasCrateOrCargoTag,
            bool hasDontTakeTag,
            bool isConditionStorage,
            bool isProtectedMissionItem,
            bool isHiddenSynthetic,
            bool isIgnoredByAi)
        {
            return hasCrateOrCargoTag &&
                   !hasDontTakeTag &&
                   !isConditionStorage &&
                   !isProtectedMissionItem &&
                   !isHiddenSynthetic &&
                   !isIgnoredByAi;
        }

        public static bool IsSafeAutoUnpackCrate(Item? item)
        {
            if (item == null || item.Removed || item.IsInRemoveQueue) { return false; }
            if (XeVaultSerializer.HasRestrictedOriginOrStealingFlags(item)) { return false; }
            return IsSafeAutoUnpackCrateFlags(
                hasCrateOrCargoTag: item.HasTag(CrateTag) || item.HasTag(CargoContainerTag),
                hasDontTakeTag: item.HasTag(DontTakeTag),
                isConditionStorage: XeVaultSerializer.IsExternalVirtualStorageItem(item),
                isProtectedMissionItem: XeMissionBridge.IsProtectedMissionItem(item),
                isHiddenSynthetic: XeItemVariantHelper.IsHiddenSyntheticContainer(item),
                isIgnoredByAi: item.OrderedToBeIgnored || item.HasTag(Tags.IgnoredByAI));
        }

        public XeCommandResult ExecuteUnpackContainers(Character? actor, ushort terminalId, IReadOnlyList<ushort> containerItemIds)
        {
            // xe-physical-only: unpacking mobile cargo crates operates on their physical nested sub-inventories.
            EnsureNetworkBound();
            if (!ValidateTerminalInteraction(actor, terminalId, out _, out var grid, out var fail))
            {
                return fail;
            }

            if (containerItemIds == null || containerItemIds.Count == 0)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            int limit = Math.Min(containerItemIds.Count, 32);
            var seen = new HashSet<ushort>(limit);
            int moved = 0;
            bool sawNonEmpty = false;
            XeResultCode lastFail = XeResultCode.ItemNotFound;

            EnterMountsScope();
            try
            {
                for (int i = 0; i < limit; i++)
                {
                    ushort containerItemId = containerItemIds[i];
                    if (containerItemId == 0 || containerItemId == terminalId || !seen.Add(containerItemId))
                    {
                        continue;
                    }

                    if (Entity.FindEntityByID(containerItemId) is not Item containerItem || containerItem.Removed || containerItem.IsInRemoveQueue || _pendingVirtualRemoveIds.Contains(containerItem.ID))
                    {
                        continue;
                    }

                    if (!IsActorAllowedToDepositItem(actor!, containerItem))
                    {
                        lastFail = XeResultCode.Unauthorized;
                        continue;
                    }

                    if (containerItem.OwnInventory is not { } own || own.IsEmpty() ||
                        XeItemVariantHelper.IsHiddenSyntheticContainer(containerItem))
                    {
                        continue;
                    }

                    sawNonEmpty = true;
                    var childItems = SnapshotInventoryItems(own);
                    for (int c = 0; c < childItems.Count; c++)
                    {
                        var child = childItems[c];
                        if (!XeItemPolicy.CanMoveAutomatedItem(child, _pendingVirtualRemoveIds, respectAiLock: true, allowExternalStorage: false) ||
                            !IsActorAllowedToDepositItem(actor!, child) ||
                            XeItemPolicy.IsProtectedQuickDepositItem(child) ||
                            child.ID == terminalId || ItemTreeContainsEntityId(child, terminalId) ||
                            child.HasTag(IdCardTag) || child.GetComponent<IdCard>() != null || child.GetComponent<XeTerminalComponent>() != null)
                        {
                            continue;
                        }

                        // Safe 2-level unpack for nested cargo crates (e.g. unitloaddevice -> metalcrate -> supplies).
                        if (IsSafeAutoUnpackCrate(child) && child.OwnInventory is { } nestedOwn && !nestedOwn.IsEmpty())
                        {
                            var nestedItems = SnapshotInventoryItems(nestedOwn);
                            for (int n = 0; n < nestedItems.Count; n++)
                            {
                                var inner = nestedItems[n];
                                if (!XeItemPolicy.CanMoveAutomatedItem(inner, _pendingVirtualRemoveIds, respectAiLock: true, allowExternalStorage: false) ||
                                    !IsActorAllowedToDepositItem(actor!, inner) ||
                                    XeItemPolicy.IsProtectedQuickDepositItem(inner) ||
                                    inner.ID == terminalId || ItemTreeContainsEntityId(inner, terminalId) ||
                                    inner.HasTag(IdCardTag) || inner.GetComponent<IdCard>() != null || inner.GetComponent<XeTerminalComponent>() != null)
                                {
                                    continue;
                                }
                                if (TryInsertItemIntoGrid(grid!.GridId, inner, actor, excludeContainerId: terminalId, out var innerCode))
                                {
                                    moved++;
                                }
                                else
                                {
                                    lastFail = innerCode;
                                }
                            }
                            continue;
                        }

                        if (TryInsertItemIntoGrid(grid!.GridId, child, actor, excludeContainerId: terminalId, out var code))
                        {
                            moved++;
                        }
                        else
                        {
                            lastFail = code;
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
                return XeCommandResult.Ok(moved, "xe.msg.unpacked");
            }

            if (!sawNonEmpty)
            {
                return XeCommandResult.Ok(0, "xe.msg.nothingtounpack");
            }

            return FailFromCode(lastFail);
        }

        private sealed class PendingManualFabStart
        {
            public ushort FabricatorId;
            public uint RecipeHash;
            public ushort ActorId;
            public int Cycles;
            public double ExpiresAt;
        }

        private readonly Dictionary<ushort, double> _pendingFabPullUntil = new();
        private readonly Dictionary<ushort, PendingManualFabStart> _pendingManualFabStarts = new();
        private readonly List<ushort> _pendingManualFabRemoveBuffer = new();

        public XeCommandResult ExecutePullFabricatorIngredients(Character? actor, ushort fabricatorItemId, uint recipeHash, int cycles, bool autoStart = false)
        {
            EnsureNetworkBound();
            if (!ValidateActorBase(actor, out var fail))
            {
                return fail;
            }

            if (recipeHash == 0 ||
                Entity.FindEntityByID(fabricatorItemId) is not Item fabItem ||
                fabItem.Removed ||
                fabItem.GetComponent<Fabricator>() is not { } fab ||
                fab.InputContainer?.Inventory == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }
            if (fab.IsActive || XeServices.Automation?.IsMachineBusyByAutomation(fabricatorItemId) == true)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.msg.deconbusy");
            }
            double now = Timing.TotalTime;
            if (!autoStart && _pendingFabPullUntil.TryGetValue(fabricatorItemId, out double pendingUntil) && now < pendingUntil)
            {
                return XeCommandResult.Ok(0, "xe.msg.fabpulled");
            }

            if (!ValidateActorReachAndTeam(actor!, fabItem, out fail))
            {
                return fail;
            }

            var grid = ResolveOnlineGridForFabricator(fabItem, actor!.TeamID);
            if (grid == null)
            {
                return XeCommandResult.Fail(XeResultCode.NetworkOffline, "xe.result.networkoffline");
            }
            if (_boundNetwork != null && !_boundNetwork.HasStoragePermission(actor!, grid.GridId))
            {
                return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
            }

            if (!VanillaFabricatorAdapter.TryGetRecipe(fab, recipeHash, out var recipe) ||
                recipe == null ||
                recipe.RequiredItems.Length == 0)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            if (autoStart &&
                (fab.OutputContainer?.Inventory == null ||
                 !fab.OutputContainer.Inventory.CanProbablyBePut(recipe.TargetItem, recipe.OutCondition * recipe.TargetItem.Health)))
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            var inputInv = fab.InputContainer.Inventory;
            int targetCycles = Math.Clamp(cycles, 1, 99);
            int actualCycles = targetCycles;
            bool pulled = false;
            bool targetBlockedBySpace = false;
            bool targetBlockedByStock = false;
            int immediateMoved = 0;
            int pendingVirtualSpawns = 0;

            for (int attempt = targetCycles; attempt >= 1; attempt--)
            {
                var pullRequests = BuildMissingFabricatorPullRequests(recipe, inputInv, attempt, out int missingForAttempt);
                if (missingForAttempt == 0)
                {
                    if (attempt == targetCycles)
                    {
                        if (autoStart && VanillaFabricatorAdapter.TryStartManualCycle(fab, recipe, actor, attempt))
                        {
                            return XeCommandResult.Ok(0, string.Empty);
                        }
                        return XeCommandResult.Ok(0, "xe.msg.fabready");
                    }

                    if (autoStart && VanillaFabricatorAdapter.TryStartManualCycle(fab, recipe, actor, attempt))
                    {
                        return targetBlockedBySpace
                            ? XeCommandResult.Ok(attempt, "xe.msg.fabpulledpartialspace")
                            : XeCommandResult.Ok(0, string.Empty);
                    }
                    if (!autoStart)
                    {
                        return targetBlockedBySpace
                            ? XeCommandResult.Fail(XeResultCode.ContainerFull, "xe.msg.fabinputfull")
                            : XeCommandResult.Fail(XeResultCode.MissingIngredients, "xe.msg.fabmissing");
                    }
                    break;
                }

                if (TryPullItemsForMachine(
                        grid.GridId,
                        pullRequests,
                        inputInv,
                        out immediateMoved,
                        out pendingVirtualSpawns,
                        isStillValid: null,
                        actor: actor,
                        respectAiLock: false))
                {
                    pulled = true;
                    actualCycles = attempt;
                    break;
                }

                if (attempt == targetCycles || (!targetBlockedBySpace && !targetBlockedByStock))
                {
                    if (LastPullFailedDueToTargetSpace)
                    {
                        targetBlockedBySpace = true;
                    }
                    else
                    {
                        targetBlockedByStock = true;
                    }
                }
            }

            if (pulled && immediateMoved + pendingVirtualSpawns > 0)
            {
                if (pendingVirtualSpawns > 0)
                {
                    _pendingFabPullUntil[fabricatorItemId] = now + 1.0;
                }
                FlushDirtyContainers();
                if (autoStart)
                {
                    if (pendingVirtualSpawns == 0)
                    {
                        VanillaFabricatorAdapter.TryStartManualCycle(fab, recipe, actor, actualCycles);
                        return (actualCycles < targetCycles && targetBlockedBySpace)
                            ? XeCommandResult.Ok(actualCycles, "xe.msg.fabpulledpartialspace")
                            : XeCommandResult.Ok(immediateMoved, string.Empty);
                    }

                    _pendingManualFabStarts[fabricatorItemId] = new PendingManualFabStart
                    {
                        FabricatorId = fabricatorItemId,
                        RecipeHash = recipeHash,
                        ActorId = actor?.ID ?? 0,
                        Cycles = actualCycles,
                        ExpiresAt = now + 2.0
                    };
                    return (actualCycles < targetCycles && targetBlockedBySpace)
                        ? XeCommandResult.Ok(actualCycles, "xe.msg.fabpulledpartialspace")
                        : XeCommandResult.Ok(immediateMoved + pendingVirtualSpawns, string.Empty);
                }

                if (actualCycles < targetCycles && targetBlockedBySpace)
                {
                    return XeCommandResult.Ok(actualCycles, "xe.msg.fabpulledpartialspace");
                }
                if (actualCycles < targetCycles && targetBlockedByStock)
                {
                    return XeCommandResult.Ok(actualCycles, "xe.msg.fabpulledpartialstock");
                }
                return XeCommandResult.Ok(immediateMoved + pendingVirtualSpawns, "xe.msg.fabpulled");
            }

            return (targetBlockedBySpace || LastPullFailedDueToTargetSpace)
                ? XeCommandResult.Fail(XeResultCode.ContainerFull, "xe.msg.fabinputfull")
                : XeCommandResult.Fail(XeResultCode.ItemNotFound, "xe.msg.fabmissing");
        }

        private void ProcessPendingManualFabricatorStarts()
        {
            if (_pendingManualFabStarts.Count == 0) { return; }
            double now = Timing.TotalTime;
            _pendingManualFabRemoveBuffer.Clear();

            foreach (var kv in _pendingManualFabStarts)
            {
                var entry = kv.Value;
                if (now >= entry.ExpiresAt ||
                    Entity.FindEntityByID(entry.FabricatorId) is not Item fabItem ||
                    fabItem.Removed ||
                    fabItem.GetComponent<Fabricator>() is not { } fab ||
                    fab.InputContainer?.Inventory == null ||
                    fab.IsActive ||
                    !VanillaFabricatorAdapter.TryGetRecipe(fab, entry.RecipeHash, out var recipe) ||
                    recipe == null)
                {
                    _pendingManualFabRemoveBuffer.Add(kv.Key);
                    continue;
                }

                Character? actor = null;
                if (entry.ActorId != 0)
                {
                    if (Entity.FindEntityByID(entry.ActorId) is not Character c || c.Removed || c.IsDead)
                    {
                        _pendingManualFabRemoveBuffer.Add(kv.Key);
                        continue;
                    }
                    actor = c;
                }

                BuildMissingFabricatorPullRequests(recipe, fab.InputContainer.Inventory, 1, out int missingForOne);
                if (missingForOne == 0)
                {
                    VanillaFabricatorAdapter.TryStartManualCycle(fab, recipe, actor, entry.Cycles);
                    _pendingManualFabRemoveBuffer.Add(kv.Key);
                }
            }

            for (int i = 0; i < _pendingManualFabRemoveBuffer.Count; i++)
            {
                _pendingManualFabStarts.Remove(_pendingManualFabRemoveBuffer[i]);
            }
        }

        public static int ResolveMaxAttemptableCycles(int requestedCycles, Func<int, bool> canAttempt)
        {
            int max = Math.Clamp(requestedCycles, 1, 99);
            for (int attempt = max; attempt >= 1; attempt--)
            {
                if (canAttempt(attempt)) { return attempt; }
            }
            return 0;
        }

        public XeCommandResult ExecuteReturnDeconstructorOutput(Character? actor, ushort deconstructorId)
        {
            // xe-physical-only: scans vanilla Deconstructor OutputContainer physical slots only (allowExternalStorage: false).
            if (deconstructorId == 0)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            if (Entity.FindEntityByID(deconstructorId) is not Item deconItem ||
                deconItem.Removed ||
                !XeLinkerComponent.TryGetVanillaDeconstructor(deconItem, out var deconComp) ||
                deconComp is not { OutputContainer.Inventory: { } outInv })
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            return ExecuteReturnMachineContainerItems(
                actor,
                deconstructorId,
                deconItem,
                outInv,
                isBusy: XeServices.Automation?.IsMachineBusyByAutomation(deconstructorId) == true);
        }

        public XeCommandResult ExecuteReturnFabricatorInput(Character? actor, ushort fabricatorId)
        {
            // xe-physical-only: scans vanilla Fabricator InputContainer physical slots only (allowExternalStorage: false).
            if (fabricatorId == 0)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            if (Entity.FindEntityByID(fabricatorId) is not Item fabItem ||
                fabItem.Removed ||
                !XeLinkerComponent.IsVanillaFabricator(fabItem) ||
                fabItem.GetComponent<Fabricator>() is not { InputContainer.Inventory: { } inInv } fab)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            return ExecuteReturnMachineContainerItems(
                actor,
                fabricatorId,
                fabItem,
                inInv,
                isBusy: fab.IsActive || XeServices.Automation?.IsMachineBusyByAutomation(fabricatorId) == true);
        }

        private XeCommandResult ExecuteReturnMachineContainerItems(
            Character? actor,
            ushort machineId,
            Item machineItem,
            Inventory containerInv,
            bool isBusy)
        {
            // xe-physical-only: scans vanilla machine container physical slots only (allowExternalStorage: false).
            if (actor != null && !ValidateActorReachAndTeam(actor, machineItem, out var fail))
            {
                return fail;
            }

            EnsureNetworkBound();
            var grid = _boundNetwork?.ResolveGridForTerminal(machineId, actor);
            if (grid == null || !grid.IsOnline)
            {
                return XeCommandResult.Fail(XeResultCode.NetworkOffline, "xe.result.networkoffline");
            }
            if (actor != null && _boundNetwork != null && !_boundNetwork.HasStoragePermission(actor, grid.GridId))
            {
                return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
            }
            if (isBusy)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.msg.deconbusy");
            }
            if (containerInv.IsEmpty())
            {
                return XeCommandResult.Ok(0, "xe.msg.deconempty");
            }

            int moved = 0;
            int attempted = 0;
            EnterMountsScope();
            try
            {
                using var snap = XeInventorySnapshot.SnapshotAll(containerInv);
                for (int i = 0; i < snap.Count; i++)
                {
                    var it = snap[i];
                    if (!XeItemPolicy.CanMoveAutomatedItem(
                            it,
                            _pendingVirtualRemoveIds,
                            respectAiLock: false,
                            allowExternalStorage: false))
                    {
                        continue;
                    }
                    attempted++;
                    if (TryInsertItemIntoGrid(grid.GridId, it, actor: actor, excludeContainerId: machineId, out _))
                    {
                        moved++;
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
                return XeCommandResult.Ok(moved, "xe.msg.deconreturned");
            }
            return attempted > 0
                ? XeCommandResult.Fail(XeResultCode.ContainerFull, "xe.result.containerfull")
                : XeCommandResult.Ok(0, "xe.msg.deconempty");
        }

        private XeGridSnapshot? ResolveOnlineGridForFabricator(Item fabItem, CharacterTeamType playerTeam = CharacterTeamType.None)
        {
            if (_boundNetwork == null || fabItem == null || fabItem.Removed || !XeLinkerComponent.IsVanillaFabricator(fabItem)) { return null; }

            var resolved = _boundNetwork.ResolveGridForTerminal(fabItem.ID, actor: null);
            if (resolved != null && resolved.IsOnline)
            {
                return resolved;
            }

            var grids = _boundNetwork.GetAllGrids();
            var fabSub = fabItem.Submarine;
            if (!XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(fabSub, playerTeam)) { return null; }

            for (int i = 0; i < grids.Count; i++)
            {
                var g = grids[i];
                if (!g.IsOnline) { continue; }
                if (g.ControllerId != 0 &&
                    Entity.FindEntityByID(g.ControllerId) is Item ctrlItem &&
                    !ctrlItem.Removed &&
                    XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(ctrlItem.Submarine, playerTeam) &&
                    (ReferenceEquals(fabSub, ctrlItem.Submarine) || XenoEnergistics.Network.SubmarineBoundaryGuard.AreSubmarinesConnected(fabSub, ctrlItem.Submarine)))
                {
                    return g;
                }
            }

            return null;
        }

        public static int ComputeMissingFabricatorIngredientCount(
            int requiredAmount,
            int cycles,
            float minCondition,
            bool useCondition,
            IReadOnlyList<float>? existingSuitableConditionPercentages)
        {
            int safeAmount = Math.Max(0, requiredAmount);
            int safeCycles = Math.Max(1, cycles);
            if (safeAmount == 0) { return 0; }

            int neededTotal = safeAmount * safeCycles;
            int existingCount = existingSuitableConditionPercentages?.Count ?? 0;
            bool isPartialConditionConsume = useCondition && minCondition > 0.0001f && minCondition < 0.9999f;

            if (!isPartialConditionConsume)
            {
                return Math.Max(0, neededTotal - existingCount);
            }

            float minPct = minCondition * 100f;
            int existingUses = 0;
            for (int k = 0; k < existingCount; k++)
            {
                existingUses += Math.Max(1, (int)Math.Floor((existingSuitableConditionPercentages![k] + 0.05f) / minPct));
            }
            int missingForDistinct = Math.Max(0, safeAmount - existingCount);
            int missingUses = Math.Max(0, neededTotal - existingUses);
            int usesPerFullItem = Math.Max(1, (int)Math.Floor((100f + 0.05f) / minPct));
            int missingForUses = missingUses <= 0 ? 0 : (missingUses + usesPerFullItem - 1) / usesPerFullItem;
            return Math.Max(missingForDistinct, missingForUses);
        }

        private static List<XeMachinePullRequest> BuildMissingFabricatorPullRequests(
            FabricationRecipe recipe,
            Inventory inputInv,
            int cycles,
            out int totalMissing)
        {
            // xe-physical-only: inspects vanilla Fabricator input chamber slots directly.
            totalMissing = 0;
            var requests = new List<XeMachinePullRequest>(recipe.RequiredItems.Length);
            var consumedItemIds = new HashSet<ushort>();
            var existingCondPcts = new List<float>(8);

            for (int i = 0; i < recipe.RequiredItems.Length; i++)
            {
                var req = recipe.RequiredItems[i];
                var accepted = new List<Identifier>();
                foreach (var p in req.ItemPrefabs)
                {
                    if (p != null && !p.Identifier.IsEmpty)
                    {
                        accepted.Add(p.Identifier);
                    }
                }
                if (accepted.Count == 0 && !req.DefaultItem.IsEmpty)
                {
                    accepted.Add(req.DefaultItem);
                }
                if (accepted.Count == 0 || req.Amount <= 0) { continue; }

                int needed = req.Amount * cycles;
                bool checkCond = req.MinCondition > 0f || req.MaxCondition < 1f;
                float minPct = Math.Clamp(req.MinCondition * 100f, 0f, 100f);
                float maxPct = Math.Clamp(req.MaxCondition * 100f, 0f, 100f);
                bool isPartial = req.UseCondition && req.MinCondition > 0.0001f && req.MinCondition < 0.9999f;
                int existingUses = 0;
                existingCondPcts.Clear();

                using var inputSnap = XeInventorySnapshot.SnapshotAll(inputInv);
                for (int ii = 0; ii < inputSnap.Count; ii++)
                {
                    var it = inputSnap[ii];
                    if (it.Removed || consumedItemIds.Contains(it.ID)) { continue; }
                    bool idMatch = false;
                    for (int a = 0; a < accepted.Count; a++)
                    {
                        if (it.Prefab.Identifier == accepted[a])
                        {
                            idMatch = true;
                            break;
                        }
                    }
                    if (!idMatch) { continue; }

                    float condPct = it.MaxCondition <= 0f ? 100f : it.ConditionPercentage;
                    if (checkCond && (condPct + 0.05f < minPct || condPct - 0.05f > maxPct))
                    {
                        continue;
                    }

                    consumedItemIds.Add(it.ID);
                    existingCondPcts.Add(condPct);
                    if (isPartial)
                    {
                        existingUses += Math.Max(1, (int)Math.Floor((condPct + 0.05f) / Math.Max(0.01f, minPct)));
                        if (existingCondPcts.Count >= req.Amount && existingUses >= needed) { break; }
                    }
                    else if (existingCondPcts.Count >= needed)
                    {
                        break;
                    }
                }

                int missing = ComputeMissingFabricatorIngredientCount(
                    req.Amount,
                    cycles,
                    req.MinCondition,
                    req.UseCondition,
                    existingCondPcts);
                if (missing > 0)
                {
                    totalMissing += missing;
                    requests.Add(new XeMachinePullRequest
                    {
                        AcceptedIdentifiers = accepted,
                        Amount = missing,
                        MinCondition = req.MinCondition,
                        MaxCondition = req.MaxCondition,
                        ExactQuality = null,
                        PreferredIdentifier = req.DefaultItem,
                        PreferLowestCondition = req.MaxCondition < 0.9999f
                    });
                }
            }

            return requests;
        }

    }
}
