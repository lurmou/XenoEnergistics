using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Storage;

namespace XenoEnergistics.Compat
{
    /// <summary>
    /// Adapter for Item IO Framework (&lt;ConditionStorage /&gt;) single-slot IO boxes
    /// and multi-slot IO steel cabinets.
    /// </summary>
    public sealed class ItemIoConditionStorageAdapter : IXeExternalStorageAdapter
    {
        public static readonly ItemIoConditionStorageAdapter Instance = new();

        public string ModKey => "item_io_framework";

        private ItemIoConditionStorageAdapter()
        {
        }

        public bool IsExternalStorageItem(Item item)
        {
            return XeConditionStorageBridge.HasAnyConditionStorageComponent(item);
        }

        public void CollectSlots(Item hostItem, List<XeExternalStorageSlot> outSlots)
        {
            if (hostItem == null || hostItem.Removed)
            {
                return;
            }

            var infos = new List<XeConditionStorageInfo>();
            XeConditionStorageBridge.TryInspectAll(hostItem, infos);
            for (int i = 0; i < infos.Count; i++)
            {
                var curInfo = infos[i];
                outSlots.Add(ToSlot(in curInfo));
            }
        }

        public bool TryRefreshSlot(in XeExternalStorageSlot slot, out XeExternalStorageSlot liveSlot)
        {
            if (slot.HostItem != null &&
                slot.SlotHandle is ItemComponent comp &&
                XeConditionStorageBridge.TryInspectComponent(slot.HostItem, comp, out var info))
            {
                liveSlot = ToSlot(in info);
                return true;
            }
            liveSlot = default;
            return false;
        }

        public bool CanAcceptDeposit(in XeExternalStorageSlot slot, Item incomingItem)
        {
            if (!TryToInfo(in slot, out var info))
            {
                return false;
            }
            return XeConditionStorageBridge.CanAcceptDeposit(in info, incomingItem);
        }

        public bool TryDeposit(in XeExternalStorageSlot slot, Item incomingItem)
        {
            if (!TryToInfo(in slot, out var info))
            {
                return false;
            }
            return XeConditionStorageBridge.TryDepositItem(in info, incomingItem);
        }

        public int TryConsume(in XeExternalStorageSlot slot, int requestedCount)
        {
            if (!TryToInfo(in slot, out var info))
            {
                return 0;
            }
            return XeConditionStorageBridge.TryConsumeOverflow(in info, requestedCount);
        }

        private XeExternalStorageSlot ToSlot(in XeConditionStorageInfo info)
        {
            return new XeExternalStorageSlot(
                this,
                info.IoItem,
                info.Component,
                info.SlotIndex,
                info.MaxItemCount,
                info.CurrentItemCount,
                info.ItemPrefab,
                info.Key,
                info.ConditionPercentage,
                info.ConditionRaw);
        }

        private static bool TryToInfo(in XeExternalStorageSlot slot, out XeConditionStorageInfo info)
        {
            if (slot.HostItem != null &&
                !slot.HostItem.Removed &&
                slot.SlotHandle is ItemComponent comp)
            {
                info = new XeConditionStorageInfo(
                    slot.HostItem,
                    comp,
                    slot.PhysicalSlotIndex,
                    slot.MaxCount,
                    slot.CurrentCount,
                    slot.ItemPrefab,
                    slot.Key,
                    slot.ConditionPercentage,
                    slot.ConditionRaw);
                return info.IsValid;
            }
            info = default;
            return false;
        }
    }
}
