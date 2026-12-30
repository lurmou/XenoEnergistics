using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Automation;
using XenoEnergistics.Compat;
using XenoEnergistics.Core;
using XenoEnergistics.Network;
using XenoEnergistics.Protocol;
using Microsoft.Xna.Framework;

namespace XenoEnergistics.Storage
{
    /// <summary>
    /// Authoritative event-driven storage engine implementing AE2 NetworkStorage semantics,
    /// 100% real Item conservation, priority/2-pass routing, deposit tray absorption,
    /// BUFFER_IN auto-sort, PICKUP_OUT restocking, and throttled terminal delta pushes.
    /// </summary>
    public sealed partial class XeStorageService : IStorageService
    {

        private static bool IsSpecializedContainer(ItemContainer container)
        {
            if (container?.Item == null || container.Item.Removed) { return false; }

            if (container.ContainableItemIdentifiers != null)
            {
                foreach (var id in container.ContainableItemIdentifiers)
                {
                    if (!id.IsEmpty)
                    {
                        return true;
                    }
                }
            }

            if (SpecializedContainerTags.Contains(container.Item.Prefab.Identifier.Value))
            {
                return true;
            }

            foreach (var tag in container.Item.GetTags())
            {
                if (!tag.IsEmpty && SpecializedContainerTags.Contains(tag.Value))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsDivingSuitLocker(Item? item) => XeItemPolicy.IsDivingSuitLocker(item);

        private static int ComputeContainerPreferenceTier(XeBusConfig? config, ItemContainer container, Item item)
        {
            // Tier 10: Degraded O2/battery matching a powered refill/recharge station
            if (NeedsRefillOrRecharge(item, out bool isOxy, out bool isBat))
            {
                bool matchingStation = (isOxy && IsOxygenRefillStation(container.Item)) ||
                                       (isBat && IsBatteryRechargeStation(container.Item));
                if (matchingStation && IsStationPowered(container.Item))
                {
                    return 10;
                }
            }

            // Tier 8: Linked cabinet with explicit user-defined AllowTags
            if (config != null && !string.IsNullOrWhiteSpace(config.AllowTags))
            {
                return 8;
            }

            // Tier 4 & 3: Vanilla PreferredContainers & ShouldBeContained restrictions (supports edited container tags!)
            bool primaryVanilla = item.Prefab.IsContainerPreferred(item, container, out bool isPrefDefined, out bool isSecondary);
            bool explicitRestriction = container.ShouldBeContained(item, out bool hasRestrictions) && hasRestrictions;

            if ((primaryVanilla && isPrefDefined && !isSecondary) || explicitRestriction)
            {
                return 4;
            }

            if (primaryVanilla && isPrefDefined && isSecondary)
            {
                return 3;
            }

            // Tier 2 & 1: Generic / unspecialized cabinets (stack same-item first, avoid polluting wrong specialized cabinets)
            if (!IsSpecializedContainer(container))
            {
                return container.ContainsItemsWithSameIdentifier(item) ? 2 : 1;
            }

            // Tier 0: Specialized cabinet of an unrelated category (strictly overflow fallback)
            return 0;
        }

        private List<ushort>? _gridLinkedCabinets(ushort gridId)
        {
            if (gridId == 0) { return null; }
            return _gridToLinkedCabinets.TryGetValue(gridId, out var list) ? list : null;
        }

        private XeGridSnapshot? ResolveGridForTerminal(ushort terminalId)
        {
            if (terminalId == 0 || _boundNetwork == null) { return null; }
            return _boundNetwork.ResolveGridForTerminal(terminalId);
        }

        private bool ValidateTerminalInteraction(
            Character? actor,
            ushort terminalId,
            out Item? terminalItem,
            out XeGridSnapshot? grid,
            out XeCommandResult failResult)
        {
            terminalItem = null;
            grid = null;

            if (!ValidateActorBase(actor, out failResult))
            {
                return false;
            }

            terminalItem = Entity.FindEntityByID(terminalId) as Item;
            var termComp = terminalItem?.GetComponent<XeTerminalComponent>();
            if (terminalItem == null || terminalItem.Removed || termComp == null)
            {
                failResult = XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
                return false;
            }

            if (termComp.IsWireless)
            {
                if (!XeDebugMode.Enabled && !ReferenceEquals(terminalItem.GetRootInventoryOwner(), actor))
                {
                    failResult = XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.result.unauthorized");
                    return false;
                }

                grid = _boundNetwork?.ResolveGridForTerminal(terminalId, actor);
                if (grid == null && XeDebugMode.Enabled && _boundNetwork != null)
                {
                    _boundNetwork.MarkTopologyDirty();
                    _boundNetwork.FlushTopologyIfDirty();
                    ReconcileMountsSafe();
                    grid = _boundNetwork.ResolveGridForTerminal(terminalId, actor);
                }

                if (grid == null)
                {
                    failResult = XeCommandResult.Fail(XeResultCode.OutOfWirelessRange, "xe.result.outofwirelessrange");
                    return false;
                }

                if (!grid.IsOnline)
                {
                    failResult = FailFromNetworkStatus(grid.Status);
                    return false;
                }

                if (!XeDebugMode.Enabled &&
                    grid.TeamId != CharacterTeamType.None &&
                    actor!.TeamID != grid.TeamId)
                {
                    failResult = XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.result.unauthorized");
                    return false;
                }

                if (!XeDebugMode.Enabled && _boundNetwork != null && !_boundNetwork.HasStoragePermission(actor, grid.GridId))
                {
                    failResult = XeCommandResult.Fail(XeResultCode.AccessDenied, "xe.result.accessdenied");
                    return false;
                }

                failResult = default;
                return true;
            }

            if (!ValidateActorReachAndTeam(actor!, terminalItem, out failResult))
            {
                return false;
            }

            grid = ResolveGridForTerminal(terminalId);
            if ((grid == null || !grid.IsOnline) && XeDebugMode.Enabled && _boundNetwork != null)
            {
                _boundNetwork.MarkTopologyDirty();
                _boundNetwork.FlushTopologyIfDirty();
                ReconcileMountsSafe();
                grid = ResolveGridForTerminal(terminalId);
            }
            if (grid == null)
            {
                failResult = XeCommandResult.Fail(XeResultCode.NetworkOffline, "xe.result.networkoffline");
                return false;
            }

            if (!grid.IsOnline)
            {
                failResult = FailFromNetworkStatus(grid.Status);
                return false;
            }

            if (!XeDebugMode.Enabled && _boundNetwork != null && !_boundNetwork.HasStoragePermission(actor, grid.GridId))
            {
                failResult = XeCommandResult.Fail(XeResultCode.AccessDenied, "xe.result.accessdenied");
                return false;
            }

            failResult = default;
            return true;
        }

        private bool ValidateCabinetRuleInteraction(
            Character? actor,
            ushort cabinetId,
            out XeControllerComponent? hostCtrl,
            out Item? cabinetItem,
            out XeCommandResult failResult)
        {
            hostCtrl = null;
            cabinetItem = Entity.FindEntityByID(cabinetId) as Item;
            if (cabinetItem == null || cabinetItem.Removed || cabinetItem.GetComponent<ItemContainer>() == null)
            {
                failResult = XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
                return false;
            }

            if (!ResolveCabinetHostAndConfig(cabinetId, out hostCtrl, out _) || hostCtrl == null)
            {
                failResult = XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
                return false;
            }

            if (actor != null)
            {
                if (!ValidateActorBase(actor, out failResult))
                {
                    return false;
                }
                if (!ValidateActorReachAndTeam(actor, cabinetItem, out failResult) &&
                    !ValidateActorReachAndTeam(actor, hostCtrl.Item, out _) &&
                    !CanActorAccessEntityViaTerminal(actor, hostCtrl.Item.ID) &&
                    !CanActorAccessEntityViaTerminal(actor, cabinetId))
                {
                    return false;
                }
            }

            failResult = default;
            return true;
        }

        private static bool ValidateActorBase(Character? actor, out XeCommandResult failResult)
        {
            if (actor == null || actor.Removed || actor.IsDead || actor.IsUnconscious || actor.IsIncapacitated)
            {
                failResult = XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated");
                return false;
            }

            if (actor.IsHandcuffed || actor.LockHands || !actor.CanInteract || actor.IsPrisoner || actor.IsEscorted)
            {
                failResult = XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.result.unauthorized");
                return false;
            }

            failResult = default;
            return true;
        }

        private bool ValidateActorReachAndTeam(Character actor, Item targetItem, out XeCommandResult failResult)
        {
            if (XeDebugMode.Enabled)
            {
                failResult = default;
                return true;
            }

            if (targetItem.Submarine != null &&
                !XePermissionGuard.IsSameTeamForSubmarineAccess(
                    actor.TeamID,
                    targetItem.Submarine.TeamID,
                    targetItem.Submarine.Info?.IsOutpost == true))
            {
                failResult = XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.result.unauthorized");
                return false;
            }

            if (_boundNetwork != null)
            {
                if (!_boundNetwork.CanInteractWithEntity(actor, targetItem.ID))
                {
                    float maxDist = Math.Max(SubmarineBoundaryGuard.MaxInteractionDistance, targetItem.InteractDistance);
                    float distSq = Vector2.DistanceSquared(actor.WorldPosition, targetItem.WorldPosition);
                    failResult = (!float.IsFinite(distSq) || distSq > maxDist * maxDist) &&
                                 !SubmarineBoundaryGuard.IsLinkedSideBySideOpen(actor, targetItem)
                        ? XeCommandResult.Fail(XeResultCode.OutOfRange, "xe.result.outofrange")
                        : XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.result.unauthorized");
                    return false;
                }
                failResult = default;
                return true;
            }

            bool isSelected = actor.SelectedItem == targetItem ||
                              actor.SelectedSecondaryItem == targetItem ||
                              SubmarineBoundaryGuard.IsLinkedSideBySideOpen(actor, targetItem);
            float dist = Vector2.Distance(actor.WorldPosition, targetItem.WorldPosition);
            if (dist > MaxFallbackInteractDistance && !isSelected)
            {
                failResult = XeCommandResult.Fail(XeResultCode.OutOfRange, "xe.result.outofrange");
                return false;
            }

            failResult = default;
            return true;
        }

        private static readonly InvSlotType[] WornOverflowSlots =
        {
            InvSlotType.Bag,
            InvSlotType.OuterClothes,
            InvSlotType.InnerClothes
        };

        private static void CollectWornStorageContainers(Character actor, List<ItemContainer> buffer)
        {
            buffer.Clear();
            var inv = actor.Inventory;
            if (inv == null) { return; }

            var seen = new HashSet<ushort>();
            for (int s = 0; s < WornOverflowSlots.Length; s++)
            {
                var worn = inv.GetItemInLimbSlot(WornOverflowSlots[s]);
                if (worn == null || worn.Removed || worn.IsInRemoveQueue || !seen.Add(worn.ID)) { continue; }
                if (IsDivingSuitItem(worn)) { continue; }

                foreach (var cont in worn.GetComponents<ItemContainer>())
                {
                    if (cont?.Inventory == null || !cont.DrawInventory || cont.HideItems) { continue; }
                    buffer.Add(cont);
                }
            }
        }

        internal static int CountCharacterInventoryPrefabCapacity(
            CharacterInventory inv,
            ItemPrefab prefab,
            float? checkCond,
            int quality)
        {
            if (inv == null || prefab == null) { return 0; }
            var (allowsAny, _) = XeItemPolicy.GetPrefabSlotProfile(prefab);
            int maxStack = Math.Max(1, prefab.GetMaxStackSize(inv));

            if (allowsAny)
            {
                int cap = 0;
                for (int i = 0; i < inv.Capacity; i++)
                {
                    if (inv.SlotTypes[i] != InvSlotType.Any) { continue; }
                    var slotItems = inv.GetItemsAt(i);
                    int count = 0;
                    bool stackable = true;
                    foreach (var existing in slotItems)
                    {
                        if (existing == null || existing.Removed) { continue; }
                        count++;
                        if (existing.Prefab.Identifier != prefab.Identifier || existing.Quality != quality)
                        {
                            stackable = false;
                            break;
                        }
                        if (prefab.Health > 0f && checkCond.HasValue && Math.Abs(existing.Condition - checkCond.Value) >= 0.01f)
                        {
                            stackable = false;
                            break;
                        }
                    }

                    if (count == 0)
                    {
                        cap += maxStack;
                    }
                    else if (stackable && count < maxStack)
                    {
                        cap += maxStack - count;
                    }
                }
                return cap;
            }

            var combos = XeItemPolicy.GetPrefabAllowedSlots(prefab);
            var usedSlots = new HashSet<int>();
            for (int c = 0; c < combos.Length; c++)
            {
                var combo = combos[c];
                if (combo == InvSlotType.None || combo == InvSlotType.HealthInterface) { continue; }

                usedSlots.Clear();
                bool satisfied = true;
                bool isSingleSlot = false;
                int matchedFlags = 0;

                foreach (InvSlotType flag in Enum.GetValues(typeof(InvSlotType)))
                {
                    if (flag == InvSlotType.None || flag == InvSlotType.Any || flag == InvSlotType.HealthInterface) { continue; }
                    if (((int)flag & ((int)flag - 1)) != 0) { continue; } // skip combined flags
                    if (!combo.HasFlag(flag)) { continue; }

                    matchedFlags++;
                    int foundSlot = -1;
                    for (int i = 0; i < inv.Capacity; i++)
                    {
                        if (usedSlots.Contains(i)) { continue; }
                        if (!inv.SlotTypes[i].HasFlag(flag) || inv.SlotTypes[i] == InvSlotType.HealthInterface) { continue; }
                        bool empty = true;
                        using var emptySnap = XeInventorySnapshot.SnapshotSlot(inv, i);
                        for (int ei = 0; ei < emptySnap.Count; ei++)
                        {
                            if (!emptySnap[ei].Removed) { empty = false; break; }
                        }
                        if (empty)
                        {
                            foundSlot = i;
                            break;
                        }
                    }

                    if (foundSlot < 0)
                    {
                        satisfied = false;
                        break;
                    }
                    usedSlots.Add(foundSlot);
                }

                if (satisfied && matchedFlags > 0)
                {
                    isSingleSlot = matchedFlags == 1;
                    return isSingleSlot && maxStack > 1 ? maxStack : 1;
                }
            }

            return 0;
        }

        private bool ResolveExtractTargetInventory(
            Character actor,
            ItemPrefab prefab,
            float? checkCond,
            double nowTime,
            out Inventory? targetInv,
            out ushort pendingOwnerId,
            out bool isBackpack,
            int quality = 0)
        {
            targetInv = null;
            pendingOwnerId = 0;
            isBackpack = false;
            if (actor.Inventory == null) { return false; }

            int mainCap = CountCharacterInventoryPrefabCapacity(actor.Inventory, prefab, checkCond, quality);
            int mainPending = _pendingActorSpawns.GetReserved(actor.ID, prefab.Identifier, nowTime);
            if (mainCap - mainPending > 0)
            {
                targetInv = actor.Inventory;
                pendingOwnerId = actor.ID;
                isBackpack = false;
                return true;
            }

            var wornContainers = new List<ItemContainer>();
            CollectWornStorageContainers(actor, wornContainers);
            for (int i = 0; i < wornContainers.Count; i++)
            {
                var cont = wornContainers[i];
                if (cont.Inventory == null || !cont.CanBeContained(prefab)) { continue; }
                int bagCap = cont.Inventory.HowManyCanBePut(prefab, checkCond);
                int bagPending = _pendingActorSpawns.GetReserved(cont.Item.ID, prefab.Identifier, nowTime);
                if (bagCap - bagPending > 0)
                {
                    targetInv = cont.Inventory;
                    pendingOwnerId = cont.Item.ID;
                    isBackpack = true;
                    return true;
                }
            }

            return false;
        }

        private static bool CanActorHoldAnyMore(Character actor, ItemPrefab prefab, float? checkCond, int alreadyPendingMain, XePendingSpawnTracker pendingTracker, double nowTime, int quality = 0)
        {
            if (actor.Inventory == null) { return false; }
            if (CountCharacterInventoryPrefabCapacity(actor.Inventory, prefab, checkCond, quality) - alreadyPendingMain > 0) { return true; }

            var wornContainers = new List<ItemContainer>();
            CollectWornStorageContainers(actor, wornContainers);
            for (int i = 0; i < wornContainers.Count; i++)
            {
                var cont = wornContainers[i];
                if (cont.Inventory == null || !cont.CanBeContained(prefab)) { continue; }
                int bagPending = pendingTracker.GetReserved(cont.Item.ID, prefab.Identifier, nowTime);
                if (cont.Inventory.HowManyCanBePut(prefab, checkCond) - bagPending > 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool TryPutIntoCharacterInventory(Character actor, Item item)
        {
            return TryPutIntoCharacterInventory(actor, item, out _);
        }

        private static bool TryPutIntoCharacterInventory(Character actor, Item item, out bool placedInBackpack)
        {
            placedInBackpack = false;
            var inv = actor.Inventory;
            if (inv == null || item == null || item.Removed) { return false; }

            if (inv.TryPutItem(item, actor, allowedSlots: CharacterInventory.AnySlot, createNetworkEvent: true))
            {
                return true;
            }

            if (HasAnyAllowedSlot(item) &&
                inv.TryPutItem(item, actor, allowedSlots: item.AllowedSlots, createNetworkEvent: true))
            {
                return true;
            }

            var wornContainers = new List<ItemContainer>();
            CollectWornStorageContainers(actor, wornContainers);
            for (int i = 0; i < wornContainers.Count; i++)
            {
                var cont = wornContainers[i];
                if (cont.Inventory == null) { continue; }
                if (cont.Inventory.TryPutItem(item, actor, allowedSlots: null, createNetworkEvent: true))
                {
                    placedInBackpack = true;
                    return true;
                }
            }

            return false;
        }

        private static bool AllowsAnySlot(Item item)
        {
            if (item?.AllowedSlots == null) { return false; }
            foreach (var slot in item.AllowedSlots)
            {
                if (slot.HasFlag(InvSlotType.Any))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool HasAnyAllowedSlot(Item item)
        {
            if (item?.AllowedSlots == null) { return false; }
            foreach (var _ in item.AllowedSlots)
            {
                return true;
            }
            return false;
        }

        private static (bool AllowsAny, bool IsDivingSuit) GetPrefabSlotProfile(ItemPrefab prefab)
            => XeItemPolicy.GetPrefabSlotProfile(prefab);

        private static bool IsDivingSuitItem(Item item)
            => XeItemPolicy.IsDivingSuitItem(item);

        private static void DropItemAtActorFeet(Item item, Character actor)
        {
            if (item == null || item.Removed || actor == null) { return; }
            item.Drop(actor, createNetworkEvent: true, setTransform: true);
            item.SetTransform(actor.SimPosition, 0f, findNewHull: true, setPrevTransform: true, forceSubmarine: actor.Submarine);
        }

        private void SyncSourceInventoryInMp(Inventory? sourceInv, Inventory? destInv)
        {
            if (!Authority.IsMultiplayer || sourceInv == null || ReferenceEquals(sourceInv, destInv))
            {
                return;
            }
            if (_mountsInUse > 0)
            {
                _deferredMpSyncInventories.Add(sourceInv);
                return;
            }
            sourceInv.CreateNetworkEvent();
        }

        private void FlushDeferredMpInventorySyncs()
        {
            if (_deferredMpSyncInventories.Count == 0)
            {
                return;
            }

            _deferredMpSyncFlushBuffer.Clear();
            foreach (var inv in _deferredMpSyncInventories)
            {
                _deferredMpSyncFlushBuffer.Add(inv);
            }
            _deferredMpSyncInventories.Clear();

            for (int i = 0; i < _deferredMpSyncFlushBuffer.Count; i++)
            {
                var inv = _deferredMpSyncFlushBuffer[i];
                if (inv == null) { continue; }
                if (inv.Owner is Item ownerItem && ownerItem.Removed) { continue; }
                if (inv.Owner is Character ownerChar && ownerChar.Removed) { continue; }
                inv.CreateNetworkEvent();
            }
            _deferredMpSyncFlushBuffer.Clear();
        }

        private static bool IsContainerSelectedByAnyCharacter(Item containerItem)
        {
            foreach (var c in Character.CharacterList)
            {
                if (c == null || c.Removed || c.IsDead) { continue; }
                if (c.SelectedItem == containerItem || c.SelectedSecondaryItem == containerItem)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsProtectedQuickDepositItem(Item item)
            => XeItemPolicy.IsProtectedQuickDepositItem(item);

        private static bool IsActorAllowedToDepositItem(Character actor, Item item)
        {
            if (XeDebugMode.Enabled)
            {
                return true;
            }
            if (actor == null || item == null || item.Removed || item.IsInRemoveQueue)
            {
                return false;
            }
            if (item.HasTag(DontTakeTag) || XeMissionBridge.IsProtectedMissionItem(item))
            {
                return false;
            }
            if (item.GetComponent<Pickable>() == null || item.GetComponent<Holdable>() is { Attached: true })
            {
                return false;
            }
            if (XeVaultSerializer.HasRestrictedOriginOrStealingFlags(item))
            {
                return false;
            }
            if (!item.IsInteractable(actor))
            {
                return false;
            }

            var inv = item.ParentInventory;
            if (inv == null)
            {
                if (item.Submarine != null &&
                    !XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(item.Submarine, actor.TeamID) &&
                    !item.AllowStealing)
                {
                    return false;
                }
                return Vector2.DistanceSquared(actor.WorldPosition, item.WorldPosition) <=
                       MaxFallbackInteractDistance * MaxFallbackInteractDistance;
            }

            for (int depth = 0; depth < 8 && inv != null; depth++)
            {
                if (ReferenceEquals(inv.Owner, actor))
                {
                    return true;
                }
                if (inv.Owner is Character)
                {
                    return false;
                }
                if (inv.Owner is Item ownerItem)
                {
                    if (ownerItem.Removed || ownerItem.IsInRemoveQueue) { return false; }
                    if (ownerItem.GetComponent<ItemContainer>() is { } cont)
                    {
                        if (cont.Inventory?.Locked == true || !XePermissionGuard.CanAccessContainer(cont, actor))
                        {
                            return false;
                        }
                    }
                    if (XeVaultSerializer.HasRestrictedOriginOrStealingFlags(ownerItem))
                    {
                        return false;
                    }
                    if (actor.SelectedSecondaryItem != null && ReferenceEquals(ownerItem, actor.SelectedSecondaryItem))
                    {
                        return true;
                    }
                    inv = ownerItem.ParentInventory;
                }
                else
                {
                    break;
                }
            }

            return false;
        }

        private static bool ItemTreeContainsEntityId(Item? root, ushort targetId)
        {
            if (root == null || targetId == 0) { return false; }
            var stack = new Stack<Item>();
            var seen = new HashSet<ushort>();
            stack.Push(root);
            while (stack.Count > 0 && seen.Count < 128)
            {
                var cur = stack.Pop();
                if (cur == null || !seen.Add(cur.ID)) { continue; }
                if (cur.ID == targetId) { return true; }
                var own = cur.OwnInventory;
                if (own == null) { continue; }
                using var childSnap = XeInventorySnapshot.SnapshotAll(own);
                for (int ci = 0; ci < childSnap.Count; ci++)
                {
                    var child = childSnap[ci];
                    if (!child.Removed && !seen.Contains(child.ID))
                    {
                        stack.Push(child);
                    }
                }
            }
            return false;
        }

        private static bool ContainerContainsKey(Inventory inv, XeItemKey key)
        {
            var extSlots = new List<XeExternalStorageSlot>();
            if (inv.Owner is Item ownerItem)
            {
                XeExternalStorageRegistry.CollectSlots(ownerItem, extSlots);
                for (int s = 0; s < extSlots.Count; s++)
                {
                    var slot = extSlots[s];
                    if (slot.CurrentCount > 0 && slot.ItemPrefab != null && slot.Key == key)
                    {
                        return true;
                    }
                }
            }

            using var allSnap = XeInventorySnapshot.SnapshotAll(inv);
            for (int ai = 0; ai < allSnap.Count; ai++)
            {
                var item = allSnap[ai];
                if (item.Removed) { continue; }
                XeExternalStorageRegistry.CollectSlots(item, extSlots);
                if (extSlots.Count > 0)
                {
                    for (int s = 0; s < extSlots.Count; s++)
                    {
                        var slot = extSlots[s];
                        if (slot.CurrentCount > 0 && slot.ItemPrefab != null && slot.Key == key)
                        {
                            return true;
                        }
                        if (item.OwnInventory is { } ioInv &&
                            slot.PhysicalSlotIndex >= 0 &&
                            slot.PhysicalSlotIndex < ioInv.Capacity)
                        {
                            using var innerSnap = XeInventorySnapshot.SnapshotSlot(ioInv, slot.PhysicalSlotIndex);
                            for (int ii = 0; ii < innerSnap.Count; ii++)
                            {
                                var inner = innerSnap[ii];
                                if (!inner.Removed &&
                                    inner.Prefab.Identifier == key.Identifier &&
                                    inner.Quality == key.Quality &&
                                    XeItemVariantHelper.BuildItemKey(inner, out _) == key)
                                {
                                    return true;
                                }
                            }
                        }
                    }
                    continue;
                }

                if (!XeExternalStorageRegistry.CanTransferPhysicallyInTerminal(item)) { continue; }
                if (item.Prefab.Identifier == key.Identifier &&
                    item.Quality == key.Quality &&
                    XeItemVariantHelper.BuildItemKey(item, out _) == key)
                {
                    return true;
                }
            }
            return false;
        }

        private static List<Item> SnapshotInventoryItems(Inventory inv)
        {
            using var snap = XeInventorySnapshot.SnapshotAll(inv);
            var list = new List<Item>(snap.Count);
            for (int i = 0; i < snap.Count; i++)
            {
                var item = snap[i];
                if (!item.Removed)
                {
                    list.Add(item);
                }
            }
            return list;
        }

        private static float GetSafeConditionPercentage(Item item)
        {
            return item.MaxCondition <= 0f ? 100f : item.ConditionPercentage;
        }

        private static bool CabinetMatchesItem(XeBusConfig config, Item candidate)
        {
            if (candidate == null || candidate.Removed || candidate.Prefab == null) { return false; }
            if (string.IsNullOrWhiteSpace(config.AllowTags) && string.IsNullOrWhiteSpace(config.DenyTags))
            {
                return true;
            }

            return XeTagFilter.MatchesExpressions(
                candidate.Prefab.Identifier.Value,
                candidate.Prefab.Category.ToString(),
                candidate.GetTags(),
                config.AllowTags,
                config.DenyTags);
        }

        private static bool CabinetMatchesPrefab(XeBusConfig config, ItemPrefab prefab)
        {
            if (prefab == null) { return false; }
            if (string.IsNullOrWhiteSpace(config.AllowTags) && string.IsNullOrWhiteSpace(config.DenyTags))
            {
                return true;
            }

            return XeTagFilter.MatchesExpressions(
                prefab.Identifier.Value,
                prefab.Category.ToString(),
                prefab.Tags,
                config.AllowTags,
                config.DenyTags);
        }

        private bool ResolveCabinetHostAndConfig(
            ushort cabinetId,
            out XeControllerComponent? hostCtrl,
            out XeBusConfig config)
        {
            hostCtrl = null;
            config = new XeBusConfig();
            if (cabinetId == 0) { return false; }

            ushort hostId = 0;
            if (!_cabinetToHost.TryGetValue(cabinetId, out hostId) || hostId == 0)
            {
                var hosts = _boundNetwork?.GetBusesForContainer(cabinetId);
                if (hosts != null && hosts.Count > 0)
                {
                    hostId = hosts[0];
                }
            }

            if (hostId == 0 || Entity.FindEntityByID(hostId) is not Item hostItem || hostItem.Removed)
            {
                return false;
            }

            hostCtrl = hostItem.GetComponent<XeControllerComponent>();
            if (hostCtrl == null)
            {
                return false;
            }

            config = hostCtrl.GetCabinetConfig(cabinetId);
            return true;
        }

        private static XeDriveComponent? FindDriveComponent(ushort driveId)
        {
            return Entity.FindEntityByID(driveId) is Item item && !item.Removed
                ? item.GetComponent<XeDriveComponent>()
                : null;
        }

        private static ItemContainer? FindItemContainer(ushort containerItemId)
        {
            return Entity.FindEntityByID(containerItemId) is Item item && !item.Removed
                ? item.GetComponent<ItemContainer>()
                : null;
        }

        private void EmitSnapshot(ulong clientKey, XeNetTerminalSnapshot snapshot)
        {
            OnTerminalSnapshotReady?.Invoke(clientKey, snapshot);
        }

        private void EmitDelta(ulong clientKey, XeNetTerminalDelta delta)
        {
            OnTerminalDeltaReady?.Invoke(clientKey, delta);
        }

        private static XeCommandResult FailFromNetworkStatus(XeNetworkStatus status) => status switch
        {
            XeNetworkStatus.NoPower => XeCommandResult.Fail(XeResultCode.NoPower, "xe.result.nopower"),
            XeNetworkStatus.NoBandwidth => XeCommandResult.Fail(XeResultCode.NoBandwidth, "xe.result.nobandwidth"),
            XeNetworkStatus.OutOfRange => XeCommandResult.Fail(XeResultCode.OutOfWirelessRange, "xe.result.outofwirelessrange"),
            _ => XeCommandResult.Fail(XeResultCode.NetworkOffline, "xe.result.networkoffline")
        };

    }
}
