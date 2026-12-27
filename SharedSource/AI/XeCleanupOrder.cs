using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;
using XenoEnergistics.Core;

namespace XenoEnergistics.AI
{
    /// <summary>
    /// Seamless integration into vanilla Barotrauma's <see cref="AIObjectiveCleanupItem"/>.
    /// Keeps 100% of vanilla AIObjectiveCleanupItems behavior (multi-bot coordination, manual order priority,
    /// inventory-full checks, whole-stack hauling, two-handed equipping, fire/enemy avoidance, cargo unloading),
    /// while routing general loose items to the nearest online XE Terminal when no strict vanilla container
    /// (e.g. diving suit locker, ammo loader/rack) or needy XE configured cabinet wants the item.
    /// </summary>
    public static class XeCleanupBridge
    {
        private static readonly FieldInfo? IgnoredContainersField =
            AccessTools.Field(typeof(AIObjectiveCleanupItem), "ignoredContainers");
        private static readonly FieldInfo? SubObjectivesField =
            AccessTools.Field(typeof(AIObjective), "subObjectives");
        private static readonly MethodInfo? IsCompletedSetter =
            AccessTools.PropertySetter(typeof(AIObjective), "IsCompleted");
        private sealed class BatchScoopState
        {
            public Item? SourceCrate;
            public readonly List<ushort> ExtraItemIds = new();
        }
        private static readonly ConditionalWeakTable<AIObjectiveCleanupItem, BatchScoopState> BatchStates = new();
        private const int MaxExtraBatchItems = 8;
        private const int ReservedAnySlotsForAiEmergency = 2;

        public static void DropExtraBatchItems(AIObjectiveCleanupItem? instance)
        {
            if (instance == null || !BatchStates.TryGetValue(instance, out var state)) { return; }
            Character? actor = instance.character;
            if (actor != null && !actor.Removed && state.ExtraItemIds.Count > 0)
            {
                for (int i = 0; i < state.ExtraItemIds.Count; i++)
                {
                    if (Entity.FindEntityByID(state.ExtraItemIds[i]) is Item extra &&
                        !extra.Removed &&
                        actor.HasItem(extra))
                    {
                        extra.Drop(actor, createNetworkEvent: Authority.IsMultiplayerServer);
                    }
                }
            }
            BatchStates.Remove(instance);
        }

        public static void ClearExtraBatchItems(AIObjectiveCleanupItem? instance)
        {
            if (instance == null) { return; }
            BatchStates.Remove(instance);
        }

        public static IReadOnlyList<string> ValidateReflectionBindings()
        {
            var errors = new List<string>();
            if (IgnoredContainersField == null)
            {
                errors.Add("Missing reflection target: AIObjectiveCleanupItem.ignoredContainers");
            }
            else if (IgnoredContainersField.IsStatic)
            {
                errors.Add("Static mismatch on AIObjectiveCleanupItem.ignoredContainers: expected instance");
            }

            if (SubObjectivesField == null)
            {
                errors.Add("Missing reflection target: AIObjective.subObjectives");
            }
            else if (SubObjectivesField.IsStatic)
            {
                errors.Add("Static mismatch on AIObjective.subObjectives: expected instance");
            }

            if (IsCompletedSetter == null)
            {
                errors.Add("Missing reflection target: AIObjective.set_IsCompleted");
            }
            else if (IsCompletedSetter.IsStatic)
            {
                errors.Add("Static mismatch on AIObjective.set_IsCompleted: expected instance");
            }

            return errors;
        }

        /// <summary>
        /// Harmony prefix for <see cref="AIObjectiveCleanupItem.Act(float)"/>.
        /// Returns true to fall through to vanilla container routing, false when handled via XE Terminal.
        /// </summary>
        public static bool TryHandleCleanupItemAct(AIObjectiveCleanupItem? instance)
        {
            if (instance == null || !Authority.IsServerAuthority) { return true; }
            if (XeServices.Network == null || XeServices.Storage is not XenoEnergistics.Storage.XeStorageService storage)
            {
                return true;
            }

            var subObjectives = SubObjectivesField?.GetValue(instance) as List<AIObjective>;
            if (subObjectives == null || subObjectives.Count > 0) { return true; }

            if (instance.PreferredContainer != null) { return true; }

            Character? actor = instance.character;
            Item? targetItem = instance.item;
            if (actor == null || actor.Removed || actor.Inventory == null || !actor.IsOnPlayerTeam ||
                !XenoEnergistics.Core.XePermissionGuard.IsCharacterInteractionEligible(actor))
            {
                return true;
            }
            if (targetItem == null || targetItem.Removed || targetItem.Prefab == null)
            {
                return true;
            }
            if (!IsEligibleForXeCleanupDeposit(targetItem))
            {
                return true;
            }

            var ignoredContainers = IgnoredContainersField?.GetValue(instance) as List<Item>;

            // Priority 1: strict vanilla restricted containers (diving suit locker, oxygen shelf, ammo rack/loader, etc.).
            if (HasStrictVanillaContainer(actor, targetItem, ignoredContainers))
            {
                return true;
            }

            // Priority 2/3: find nearest online XE Terminal on connected player subs that can accept this item
            // (and skip XE routing if a linked physical cabinet with Export/Quota/Keep/exact-item rules currently needs it).
            Item? terminal = FindBestOnlineTerminalForItem(actor, targetItem, ignoredContainers, storage, out bool cabinetNeedsItem);
            if (cabinetNeedsItem || terminal == null)
            {
                return true;
            }

            // Phase 1: Pick up the item using vanilla AIObjectiveGetItem (identical equip/whole-stack rules to AIObjectiveCleanupItem).
            if (!actor.HasItem(targetItem))
            {
                // Remember the portable allowcleanup crate (e.g. mediccrate/metalcrate) so we can scoop extra siblings
                // into free Any slots on the same trip instead of running back and forth one item at a time.
                if (targetItem.Container != null && targetItem.Container.HasTag(Tags.AllowCleanup))
                {
                    var state = BatchStates.GetOrCreateValue(instance);
                    state.SourceCrate = targetItem.Container;
                }
                bool equip = ShouldEquipForHaul(targetItem);
                var getItemObj = new AIObjectiveGetItem(actor, targetItem, instance.objectiveManager, equip: equip, priorityModifier: instance.PriorityModifier)
                {
                    TakeWholeStack = true,
                    SpeakIfFails = false
                };
                getItemObj.Abandoned += () =>
                {
                    if (equip)
                    {
                        (actor.AIController as HumanAIController)?.ReequipUnequipped();
                    }
                    BatchStates.Remove(instance);
                    instance.Abandon = true;
                };
                instance.AddSubObjective(getItemObj);
                return false;
            }

            // Right after picking up targetItem from an allowcleanup crate, scoop additional eligible small items
            // from that same crate into free Any slots before walking to the terminal.
            BatchScoopState? batchState = null;
            if (BatchStates.TryGetValue(instance, out batchState) && batchState.SourceCrate != null && batchState.ExtraItemIds.Count == 0)
            {
                var crate = batchState.SourceCrate;
                batchState.SourceCrate = null;
                var grid = XeServices.Network.ResolveGridForTerminal(terminal.ID);
                if (grid is { IsOnline: true } &&
                    !crate.Removed &&
                    crate.OwnInventory != null &&
                    crate.HasTag(Tags.AllowCleanup) &&
                    actor.CanInteractWith(crate, checkLinked: false))
                {
                    ScoopExtraItemsFromCrate(actor, crate, grid.GridId, storage, ignoredContainers, batchState.ExtraItemIds);
                }
            }

            // Phase 2: Actor already holds the item -> deposit whole stack (+ batch siblings) at the terminal, or walk to it first.
            if (actor.CanInteractWith(terminal, checkLinked: false))
            {
                var idsToDeposit = CollectHeldStackIds(actor, targetItem);
                if (batchState != null && batchState.ExtraItemIds.Count > 0)
                {
                    for (int i = 0; i < batchState.ExtraItemIds.Count; i++)
                    {
                        ushort extraId = batchState.ExtraItemIds[i];
                        if (Entity.FindEntityByID(extraId) is Item extraIt &&
                            !extraIt.Removed &&
                            actor.HasItem(extraIt) &&
                            !idsToDeposit.Contains(extraId))
                        {
                            idsToDeposit.Add(extraId);
                        }
                    }
                }
                var res = storage.ExecuteCleanupDepositItems(actor, terminal.ID, idsToDeposit);
                (actor.AIController as HumanAIController)?.ReequipUnequipped();
                bool targetMoved = !actor.HasItem(targetItem) || targetItem.Removed;
                if (res.Success && res.MovedCount > 0 && targetMoved)
                {
                    BatchStates.Remove(instance);
                    IsCompletedSetter?.Invoke(instance, new object[] { true });
                }
                else
                {
                    ignoredContainers?.Add(terminal);
                }
                return false;
            }

            var goToObj = new AIObjectiveGoTo(
                terminal,
                actor,
                instance.objectiveManager,
                repeat: false,
                getDivingGearIfNeeded: false,
                priorityModifier: instance.PriorityModifier,
                minimumCloseEnoughDistance: 100f)
            {
                endNodeFilter = AIObjectiveGetItem.CreateEndNodeFilter(terminal)
            };
            goToObj.Abandoned += () =>
            {
                ignoredContainers?.Add(terminal);
            };
            instance.AddSubObjective(goToObj);
            return false;
        }

        private static bool IsEligibleForXeCleanupDeposit(Item item)
        {
            if (!XenoEnergistics.Storage.XeItemPolicy.CanMoveAutomatedItem(item, respectAiLock: true, allowExternalStorage: false)) { return false; }
            if (XenoEnergistics.Storage.XeVaultSerializer.HasRestrictedOriginOrStealingFlags(item)) { return false; }
            if (XenoEnergistics.Storage.XeItemPolicy.IsProtectedQuickDepositItem(item)) { return false; }
            if (XenoEnergistics.Compat.HomeAndHarborCompat.IsTrackedColonyResourceItem(item)) { return false; }
            if (item.HasTag(XeTags.DivingSuit)) { return false; }
            if (XeLinkerComponent.IsController(item) ||
                XeLinkerComponent.IsDrive(item) ||
                XeLinkerComponent.IsAutoAssembler(item) ||
                XeLinkerComponent.IsDisplayPanel(item) ||
                item.GetComponent<XeStorageCellComponent>() != null ||
                item.GetComponent<XeEnergyCellComponent>() != null ||
                item.GetComponent<XeRelocatorComponent>() != null ||
                item.GetComponent<XePackedFixtureComponent>() != null)
            {
                return false;
            }
            if (item.OwnInventory != null && XenoEnergistics.Storage.XeItemPolicy.ContainsProtectedNestedItem(item))
            {
                return false;
            }
            return true;
        }

        private static bool ShouldEquipForHaul(Item item)
        {
            if (item.GetComponent<Holdable>() != null) { return true; }
            bool hasNonAny = false;
            foreach (var s in item.AllowedSlots)
            {
                if (s != InvSlotType.Any)
                {
                    hasNonAny = true;
                }
                if (s == InvSlotType.Card ||
                    s == InvSlotType.Head ||
                    s == InvSlotType.Headset ||
                    s == InvSlotType.InnerClothes ||
                    s == InvSlotType.OuterClothes ||
                    (InvSlotType.HealthInterface | InvSlotType.RightHandProsthetic | InvSlotType.LeftHandProsthetic | InvSlotType.RightLegProsthetic | InvSlotType.LeftLegProsthetic).HasFlag(s))
                {
                    return false;
                }
            }
            return hasNonAny;
        }

        private static bool HasStrictVanillaContainer(Character actor, Item containableItem, List<Item>? ignoredContainers)
        {
            Submarine? itemSub = containableItem.Submarine ?? actor.Submarine;
            if (itemSub == null) { return false; }

            foreach (var containerItem in Item.ContainerItems)
            {
                if (!XenoEnergistics.Storage.XeItemPolicy.IsWorldEntityInteractable(containerItem) || containerItem!.Condition <= 0f) { continue; }
                if (containerItem.HasTag(Tags.AllowCleanup)) { continue; }
                if (ignoredContainers != null && ignoredContainers.Contains(containerItem)) { continue; }
                if (containerItem.Submarine == null ||
                    !XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(containerItem.Submarine, actor.TeamID) ||
                    !itemSub.IsEntityFoundOnThisSub(containerItem, includingConnectedSubs: true, allowDifferentType: true))
                {
                    continue;
                }
                if (!containerItem.HasAccess(actor)) { continue; }

                var ic = containerItem.GetComponent<ItemContainer>();
                if (ic == null || ic.Inventory == null) { continue; }
                if (!ic.Inventory.CanBePut(containableItem)) { continue; }

                Item root = ic.Item.RootContainer ?? ic.Item;
                if (root.GetComponent<Fabricator>() != null || root.GetComponent<Deconstructor>() != null) { continue; }

                if (ic.ShouldBeContained(containableItem, out bool isRestrictionsDefined) && isRestrictionsDefined)
                {
                    return true;
                }
            }

            return false;
        }

        private static Item? FindBestOnlineTerminalForItem(
            Character actor,
            Item targetItem,
            List<Item>? ignoredContainers,
            XenoEnergistics.Storage.XeStorageService storage,
            out bool cabinetNeedsItem)
        {
            cabinetNeedsItem = false;
            Submarine? anchorSub = actor.Submarine ?? Submarine.MainSub;
            if (Item.ItemList == null || XeServices.Network == null || anchorSub == null)
            {
                return null;
            }

            var allowedSubs = anchorSub.GetConnectedSubs();
            var checkedGrids = new HashSet<ushort>();
            Item? bestTerminal = null;
            float bestDistSq = float.MaxValue;

            for (int i = 0; i < Item.ItemList.Count; i++)
            {
                var item = Item.ItemList[i];
                if (!XenoEnergistics.Storage.XeItemPolicy.IsWorldEntityInteractable(item)) { continue; }
                if (item.Submarine == null ||
                    !XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(item.Submarine, actor.TeamID) ||
                    !XenoEnergistics.Core.XePermissionGuard.IsSameTeamForSubmarineAccess(actor, item.Submarine) ||
                    !allowedSubs.Contains(item.Submarine))
                {
                    continue;
                }

                var term = item.GetComponent<XeTerminalComponent>();
                if (term == null || term.IsWireless) { continue; }
                if (!item.HasAccess(actor)) { continue; }

                var grid = XeServices.Network.ResolveGridForTerminal(item.ID);
                if (grid is not { IsOnline: true }) { continue; }
                if (!XeServices.Network.HasStoragePermission(actor, grid.GridId)) { continue; }

                if (checkedGrids.Add(grid.GridId))
                {
                    if (storage.HasNeedyConfiguredCabinetForItem(grid.GridId, targetItem, actor))
                    {
                        cabinetNeedsItem = true;
                        return null;
                    }
                }

                if (ignoredContainers != null && ignoredContainers.Contains(item)) { continue; }
                if (!storage.CanAcceptCleanupItem(grid.GridId, targetItem)) { continue; }

                float dSq = Vector2.DistanceSquared(actor.WorldPosition, item.WorldPosition);
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestTerminal = item;
                }
            }

            return bestTerminal;
        }

        private static void ScoopExtraItemsFromCrate(
            Character actor,
            Item crate,
            ushort gridId,
            XenoEnergistics.Storage.XeStorageService storage,
            List<Item>? ignoredContainers,
            List<ushort> outIds)
        {
            if (actor.Inventory == null || crate.OwnInventory == null) { return; }
            int freeAnySlots = 0;
            for (int s = 0; s < actor.Inventory.Capacity; s++)
            {
                if (actor.Inventory.SlotTypes[s] == InvSlotType.Any && actor.Inventory.GetItemAt(s) == null)
                {
                    freeAnySlots++;
                }
            }
            int allowedExtras = Math.Min(MaxExtraBatchItems, freeAnySlots - ReservedAnySlotsForAiEmergency);
            if (allowedExtras <= 0) { return; }

            var anyOnly = new[] { InvSlotType.Any };
            using var crateSnap = XenoEnergistics.Storage.XeInventorySnapshot.SnapshotAll(crate.OwnInventory);
            for (int i = 0; i < crateSnap.Count && outIds.Count < allowedExtras; i++)
            {
                var sibling = crateSnap[i];
                if (sibling == null || sibling.Removed || sibling.Illegitimate) { continue; }
                if (!sibling.AllowedSlots.Contains(InvSlotType.Any)) { continue; }
                if (!IsEligibleForXeCleanupDeposit(sibling)) { continue; }
                if (HasStrictVanillaContainer(actor, sibling, ignoredContainers)) { continue; }
                if (!AIObjectiveCleanupItems.IsValidTarget(sibling, actor, checkInventory: false)) { continue; }
                if (!storage.CanAcceptCleanupItem(gridId, sibling)) { continue; }
                if (actor.Inventory.TryPutItem(sibling, actor, anyOnly, createNetworkEvent: true))
                {
                    outIds.Add(sibling.ID);
                }
            }
        }

        private static List<ushort> CollectHeldStackIds(Character actor, Item primaryItem)
        {
            var ids = new List<ushort>(4) { primaryItem.ID };
            var inv = primaryItem.ParentInventory;
            if (inv == actor.Inventory)
            {
                int slotIdx = inv.FindIndex(primaryItem);
                if (slotIdx >= 0)
                {
                    foreach (var sibling in inv.GetItemsAt(slotIdx))
                    {
                        if (sibling != null && !sibling.Removed && sibling.ID != primaryItem.ID &&
                            sibling.Prefab == primaryItem.Prefab &&
                            IsEligibleForXeCleanupDeposit(sibling))
                        {
                            ids.Add(sibling.ID);
                        }
                    }
                }
            }
            return ids;
        }
    }
}
