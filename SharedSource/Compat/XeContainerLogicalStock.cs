using System;
using System.Collections.Generic;
using Barotrauma;
using XenoEnergistics.Core;

namespace XenoEnergistics.Compat
{
    /// <summary>
    /// Virtual-first, physical-last excess reclaim split for a single item identifier
    /// inside a container that may combine physical inventory items with third-party
    /// virtual/overflow storage slots (e.g. IO Storage SlotStackManager).
    /// </summary>
    public readonly struct XeExcessReclaimPlan
    {
        public int VirtualToReclaim { get; }
        public int PhysicalToReclaim { get; }
        public int TotalToReclaim => VirtualToReclaim + PhysicalToReclaim;

        public XeExcessReclaimPlan(int virtualToReclaim, int physicalToReclaim)
        {
            VirtualToReclaim = Math.Max(0, virtualToReclaim);
            PhysicalToReclaim = Math.Max(0, physicalToReclaim);
        }
    }

    public readonly struct XePickupOutItemPolicy
    {
        /// <summary>True if this item belongs in the PickupOut cabinet (never reclaimed as "unlisted" junk).</summary>
        public bool IsListed { get; }
        /// <summary>True if Pass 3 is permitted to pull/restock this item into the PickupOut cabinet.</summary>
        public bool CanRestock { get; }
        /// <summary>True if Pass 2 may reclaim this item as unlisted junk when <c>reclaimUnlisted</c> is enabled.</summary>
        public bool CanReclaimAsUnlisted => !IsListed && _reclaimUnlisted;

        private readonly bool _reclaimUnlisted;

        public XePickupOutItemPolicy(bool isListed, bool canRestock, bool reclaimUnlisted)
        {
            IsListed = isListed;
            CanRestock = canRestock;
            _reclaimUnlisted = reclaimUnlisted;
        }
    }

    /// <summary>
    /// Single consumer-side helper for reading logical container stock (physical items +
    /// registered external virtual/overflow slots) and planning virtual-first reclamation.
    /// Prevents storage routines from accidentally blind-scanning only Inventory.AllItems.
    /// </summary>
    public static class XeContainerLogicalStock
    {
        /// <summary>
        /// Single source of truth shared by PickupOut Pass 2 (reclaim) and Pass 3 (restock) so the
        /// same item can never be simultaneously treated as unlisted junk and restocked back in.
        /// </summary>
        public static XePickupOutItemPolicy EvaluatePickupOutItemPolicy(
            bool hasQuota,
            bool inQuota,
            bool hasFilter,
            bool matchesFilter,
            bool reclaimUnlisted)
        {
            if (hasQuota)
            {
                return new XePickupOutItemPolicy(
                    isListed: inQuota,
                    canRestock: inQuota,
                    reclaimUnlisted: reclaimUnlisted);
            }

            if (hasFilter)
            {
                return new XePickupOutItemPolicy(
                    isListed: matchesFilter,
                    canRestock: matchesFilter,
                    reclaimUnlisted: reclaimUnlisted);
            }

            return new XePickupOutItemPolicy(
                isListed: !reclaimUnlisted,
                canRestock: false,
                reclaimUnlisted: reclaimUnlisted);
        }

        public static XeExcessReclaimPlan PlanExcessReclaim(
            int physicalUsable,
            int externalVirtual,
            int targetQuota,
            bool isListed,
            bool reclaimUnlisted)
        {
            int phys = Math.Max(0, physicalUsable);
            int virt = Math.Max(0, externalVirtual);
            int target = Math.Max(0, targetQuota);

            if (!isListed)
            {
                return reclaimUnlisted
                    ? new XeExcessReclaimPlan(virt, phys)
                    : default;
            }

            int excess = Math.Max(0, (phys + virt) - target);
            if (excess <= 0)
            {
                return default;
            }

            // Always drain external virtual overflow first so virtual count reaches 0
            // before any physical anchor item is removed (avoids PendingRemove lock/respawn).
            int virtTake = Math.Min(virt, excess);
            int physTake = Math.Min(phys, excess - virtTake);
            return new XeExcessReclaimPlan(virtTake, physTake);
        }

        public static void AccumulateLogicalCounts(
            Item? hostItem,
            Inventory? inv,
            Dictionary<Identifier, int> outUsable,
            Dictionary<Identifier, int>? outAll = null)
        {
            var extSlots = new List<XeExternalStorageSlot>();
            if (inv != null)
            {
                using var invSnap = XenoEnergistics.Storage.XeInventorySnapshot.SnapshotAll(inv);
                for (int i = 0; i < invSnap.Count; i++)
                {
                    var it = invSnap[i];
                    if (it == null || it.Removed || it.IsInRemoveQueue || it.Prefab == null) { continue; }
                    if (XeExternalStorageRegistry.IsExternalStorageItem(it))
                    {
                        extSlots.Clear();
                        XeExternalStorageRegistry.CollectSlots(it, extSlots);
                        if (extSlots.Count > 0)
                        {
                            var seenInner = new HashSet<int>();
                            for (int s = 0; s < extSlots.Count; s++)
                            {
                                var nested = extSlots[s];
                                if (it.OwnInventory is { } ioInv &&
                                    nested.PhysicalSlotIndex >= 0 &&
                                    nested.PhysicalSlotIndex < ioInv.Capacity &&
                                    seenInner.Add(nested.PhysicalSlotIndex))
                                {
                                    using var innerSnap = XenoEnergistics.Storage.XeInventorySnapshot.SnapshotSlot(ioInv, nested.PhysicalSlotIndex);
                                    for (int ii = 0; ii < innerSnap.Count; ii++)
                                    {
                                        var inner = innerSnap[ii];
                                        if (inner == null || inner.Removed || inner.IsInRemoveQueue || inner.Prefab == null) { continue; }
                                        var innerId = inner.Prefab.Identifier;
                                        if (outAll != null)
                                        {
                                            outAll.TryGetValue(innerId, out int prevAll);
                                            outAll[innerId] = prevAll + 1;
                                        }
                                        bool innerEmpty = inner.MaxCondition > 0f && inner.ConditionPercentage <= 0.01f;
                                        if (!innerEmpty)
                                        {
                                            outUsable.TryGetValue(innerId, out int prevU);
                                            outUsable[innerId] = prevU + 1;
                                        }
                                    }
                                }
                                if (nested.CurrentCount > 0 && nested.ItemPrefab != null)
                                {
                                    var nid = nested.ItemPrefab.Identifier;
                                    if (outAll != null)
                                    {
                                        outAll.TryGetValue(nid, out int prevAll);
                                        outAll[nid] = prevAll + nested.CurrentCount;
                                    }
                                    bool nestedEmpty = nested.ItemPrefab.Health > 0f && nested.ConditionPercentage <= 0.01f;
                                    if (!nestedEmpty)
                                    {
                                        outUsable.TryGetValue(nid, out int prevU);
                                        outUsable[nid] = prevU + nested.CurrentCount;
                                    }
                                }
                            }
                        }
                        continue;
                    }

                    var id = it.Prefab.Identifier;
                    if (outAll != null)
                    {
                        outAll.TryGetValue(id, out int prevAll);
                        outAll[id] = prevAll + 1;
                    }

                    bool isEmptyDepletable = it.MaxCondition > 0f && it.ConditionPercentage <= 0.01f;
                    if (!isEmptyDepletable)
                    {
                        outUsable.TryGetValue(id, out int prevUsable);
                        outUsable[id] = prevUsable + 1;
                    }
                }
            }

            if (hostItem != null && !hostItem.Removed)
            {
                extSlots.Clear();
                XeExternalStorageRegistry.CollectSlots(hostItem, extSlots);
                for (int i = 0; i < extSlots.Count; i++)
                {
                    var slot = extSlots[i];
                    if (slot.CurrentCount <= 0 || slot.ItemPrefab == null) { continue; }

                    var id = slot.ItemPrefab.Identifier;
                    if (outAll != null)
                    {
                        outAll.TryGetValue(id, out int prevAll);
                        outAll[id] = prevAll + slot.CurrentCount;
                    }

                    bool isEmptyDepletable = slot.ItemPrefab.Health > 0f && slot.ConditionPercentage <= 0.01f;
                    if (!isEmptyDepletable)
                    {
                        outUsable.TryGetValue(id, out int prevUsable);
                        outUsable[id] = prevUsable + slot.CurrentCount;
                    }
                }
            }
        }

        public static bool HasExternalOverflow(Item? hostItem)
        {
            if (hostItem == null || hostItem.Removed)
            {
                return false;
            }

            var extSlots = new List<XeExternalStorageSlot>();
            XeExternalStorageRegistry.CollectSlots(hostItem, extSlots);
            for (int i = 0; i < extSlots.Count; i++)
            {
                if (extSlots[i].CurrentCount > 0)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
