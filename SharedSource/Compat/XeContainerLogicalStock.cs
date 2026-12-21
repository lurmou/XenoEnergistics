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

    /// <summary>
    /// Single consumer-side helper for reading logical container stock (physical items +
    /// registered external virtual/overflow slots) and planning virtual-first reclamation.
    /// Prevents storage routines from accidentally blind-scanning only Inventory.AllItems.
    /// </summary>
    public static class XeContainerLogicalStock
    {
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
            if (inv != null)
            {
                foreach (var it in inv.AllItems)
                {
                    if (it == null || it.Removed || it.IsInRemoveQueue || it.Prefab == null) { continue; }
                    if (XeExternalStorageRegistry.IsExternalStorageItem(it)) { continue; }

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
                var extSlots = new List<XeExternalStorageSlot>();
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
