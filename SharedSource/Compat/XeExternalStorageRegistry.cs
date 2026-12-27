using System;
using System.Collections.Generic;
using Barotrauma;

namespace XenoEnergistics.Compat
{
    /// <summary>
    /// Single entry point for all third-party external virtual/overflow storage compatibility.
    /// Registering a new IXeExternalStorageAdapter automatically integrates it with accounting,
    /// extraction, deposit, crafting, sorting/import guards, relocator guards, refill guards, and xe_where.
    /// </summary>
    public static class XeExternalStorageRegistry
    {
        private static readonly Identifier ConditionStorageTag = new("conditionstorage");
        private static readonly Identifier ItemIoTag = new("itemio");
        private static readonly Identifier MaterialIoTag = new("materialio");
        private static readonly Identifier IoStorageTag = new("iostorage");
        private static readonly Identifier IoBoxTag = new("io_box");
        private static readonly Identifier DataCardTag = new("data_card");
        private static readonly Identifier DisposableDataCardTag = new("disposable_data_card");
        private static readonly Identifier ItemStorageBoxTag = new("item_storage_box");

        private static readonly string[] AllExternalStorageTagValues =
        {
            ConditionStorageTag.Value,
            ItemIoTag.Value,
            MaterialIoTag.Value,
            IoStorageTag.Value,
            IoBoxTag.Value,
            DataCardTag.Value,
            DisposableDataCardTag.Value,
            ItemStorageBoxTag.Value
        };

        public static bool HasExternalStorageTag(string? tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) { return false; }
            for (int i = 0; i < AllExternalStorageTagValues.Length; i++)
            {
                if (string.Equals(tag, AllExternalStorageTagValues[i], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        public static bool HasAnyExternalStorageTag(IEnumerable<string>? tags)
        {
            if (tags == null) { return false; }
            foreach (var tag in tags)
            {
                if (HasExternalStorageTag(tag)) { return true; }
            }
            return false;
        }

        /// <summary>
        /// True for portable opaque carrier items (e.g. IO Storage DataCard / DisposableDataCard)
        /// that hold an external storageId reference without exposing live CollectSlots virtual stacks.
        /// These must never be serialized into ME virtual cells, but may be physically stored/retrieved
        /// between linked physical cabinets in the terminal.
        /// </summary>
        public static bool IsOpaqueExternalMediaPrefab(ItemPrefab? prefab)
        {
            if (prefab == null) { return false; }
            return prefab.Tags.Contains(DataCardTag) || prefab.Tags.Contains(DisposableDataCardTag);
        }

        public static bool IsOpaqueExternalMedia(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            return IsOpaqueExternalMediaPrefab(item.Prefab) ||
                   item.HasTag(DataCardTag) ||
                   item.HasTag(DisposableDataCardTag);
        }

        /// <summary>
        /// True when an item currently exposes live external virtual/overflow slots via a registered adapter.
        /// </summary>
        public static bool HasActiveExternalSlots(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            var buf = new List<XeExternalStorageSlot>();
            CollectSlots(item, buf);
            return buf.Count > 0;
        }

        /// <summary>
        /// Single SSOT gate shared by Terminal Indexing, Extract, and Locate:
        /// returns true when an item with NO live CollectSlots may be physically handled as a normal item
        /// between linked physical cabinets (including DataCard / DisposableDataCard / empty ItemStorageBox),
        /// while still blocking active slot-stack hosts whose contents are exposed as virtual slots.
        /// Note: ME virtual cells ALWAYS forbid IsExternalStorageItem regardless of this helper.
        /// </summary>
        public static bool CanTransferPhysicallyInTerminal(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            if (HasLockedOrUncertainStorage(item)) { return false; }
            if (IsOpaqueExternalMedia(item)) { return true; }
            if (!IsExternalStorageItem(item)) { return true; }
            // Empty external storage box/container with zero live virtual slots and no children may be physically moved.
            if (item.OwnInventory != null && !item.OwnInventory.IsEmpty()) { return false; }
            return !HasActiveExternalSlots(item);
        }

        /// <summary>
        /// True when an automated mover (Sort, Import, Rebalance, PickupOut, Restock, Vacuum) may safely
        /// extract or relocate a physical anchor item from <paramref name="hostItem"/> at <paramref name="slotIndex"/>.
        /// Blocks conversion-locked / uncertain external storage and any slot with remaining virtual overflow.
        /// </summary>
        public static bool CanMutatePhysicalSlot(
            Item? hostItem,
            int slotIndex,
            IReadOnlyDictionary<int, int>? virtualCountBySlot = null)
        {
            if (hostItem == null || hostItem.Removed) { return false; }
            if (HasLockedOrUncertainStorage(hostItem)) { return false; }
            if (virtualCountBySlot != null && virtualCountBySlot.TryGetValue(slotIndex, out int virt) && virt > 0)
            {
                return false;
            }
            return true;
        }

        private static readonly object RegistryLock = new();
        private static IXeExternalStorageAdapter[] _adapters =
        {
            ItemIoConditionStorageAdapter.Instance,
            IoStorageSlotStackAdapter.Instance
        };

        public static IReadOnlyList<IXeExternalStorageAdapter> GetAdapters() => _adapters;

        public static void Register(IXeExternalStorageAdapter adapter)
        {
            if (adapter == null || string.IsNullOrWhiteSpace(adapter.ModKey)) { return; }
            lock (RegistryLock)
            {
                var cur = _adapters;
                for (int i = 0; i < cur.Length; i++)
                {
                    if (string.Equals(cur[i].ModKey, adapter.ModKey, StringComparison.OrdinalIgnoreCase))
                    {
                        var replaced = new IXeExternalStorageAdapter[cur.Length];
                        Array.Copy(cur, replaced, cur.Length);
                        replaced[i] = adapter;
                        _adapters = replaced;
                        return;
                    }
                }

                var next = new IXeExternalStorageAdapter[cur.Length + 1];
                Array.Copy(cur, next, cur.Length);
                next[cur.Length] = adapter;
                _adapters = next;
            }
        }

        public static bool Unregister(string modKey)
        {
            if (string.IsNullOrWhiteSpace(modKey)) { return false; }
            lock (RegistryLock)
            {
                var cur = _adapters;
                int idx = -1;
                for (int i = 0; i < cur.Length; i++)
                {
                    if (string.Equals(cur[i].ModKey, modKey, StringComparison.OrdinalIgnoreCase))
                    {
                        idx = i;
                        break;
                    }
                }
                if (idx < 0) { return false; }

                var next = new IXeExternalStorageAdapter[cur.Length - 1];
                if (idx > 0) { Array.Copy(cur, 0, next, 0, idx); }
                if (idx < cur.Length - 1) { Array.Copy(cur, idx + 1, next, idx, cur.Length - idx - 1); }
                _adapters = next;
                return true;
            }
        }

        public static bool IsAdaptedHostComponent(Type? componentType)
        {
            if (componentType == null)
            {
                return false;
            }
            var adapters = _adapters;
            for (int i = 0; i < adapters.Length; i++)
            {
                if (adapters[i].IsAdaptedHostComponent(componentType))
                {
                    return true;
                }
            }
            return false;
        }

        public static bool HasLockedOrUncertainStorage(Item? hostItem)
        {
            if (hostItem == null || hostItem.Removed)
            {
                return false;
            }
            var adapters = _adapters;
            for (int i = 0; i < adapters.Length; i++)
            {
                if (adapters[i].HasLockedOrUncertainStorage(hostItem))
                {
                    return true;
                }
            }
            return false;
        }

        public static bool IsExternalStorageItem(Item? item)
        {
            if (item == null || item.Removed)
            {
                return false;
            }

            var adapters = _adapters;
            for (int i = 0; i < adapters.Length; i++)
            {
                if (adapters[i].IsExternalStorageItem(item))
                {
                    return true;
                }
            }

            return item.HasTag(ConditionStorageTag) ||
                   item.HasTag(ItemIoTag) ||
                   item.HasTag(MaterialIoTag) ||
                   item.HasTag(IoStorageTag) ||
                   item.HasTag(IoBoxTag) ||
                   item.HasTag(DataCardTag) ||
                   item.HasTag(DisposableDataCardTag) ||
                   item.HasTag(ItemStorageBoxTag);
        }

        /// <summary>
        /// Clears <paramref name="outSlots"/> and collects all external virtual/overflow slots
        /// reported by every registered adapter on <paramref name="hostItem"/>.
        /// </summary>
        public static void CollectSlots(Item? hostItem, List<XeExternalStorageSlot> outSlots)
        {
            outSlots.Clear();
            if (hostItem == null || hostItem.Removed)
            {
                return;
            }

            var adapters = _adapters;
            if (adapters.Length == 1)
            {
                adapters[0].CollectSlots(hostItem, outSlots);
                return;
            }

            var scratch = new List<XeExternalStorageSlot>();
            for (int i = 0; i < adapters.Length; i++)
            {
                scratch.Clear();
                adapters[i].CollectSlots(hostItem, scratch);
                if (scratch.Count > 0)
                {
                    outSlots.AddRange(scratch);
                }
            }
        }

        public static bool TryRefreshSlot(in XeExternalStorageSlot slot, out XeExternalStorageSlot liveSlot)
        {
            if (slot.Adapter == null || slot.HostItem == null || slot.HostItem.Removed)
            {
                liveSlot = default;
                return false;
            }
            return slot.Adapter.TryRefreshSlot(in slot, out liveSlot);
        }

        public static bool CanAcceptDeposit(in XeExternalStorageSlot slot, Item? incomingItem)
        {
            if (slot.Adapter == null || incomingItem == null || incomingItem.Removed)
            {
                return false;
            }
            return slot.Adapter.CanAcceptDeposit(in slot, incomingItem);
        }

        public static bool TryDeposit(in XeExternalStorageSlot slot, Item? incomingItem)
        {
            if (slot.Adapter == null || incomingItem == null || incomingItem.Removed)
            {
                return false;
            }
            return slot.Adapter.TryDeposit(in slot, incomingItem);
        }

        public static int TryConsume(in XeExternalStorageSlot slot, int requestedCount)
        {
            if (slot.Adapter == null || requestedCount <= 0)
            {
                return 0;
            }
            return slot.Adapter.TryConsume(in slot, requestedCount);
        }
    }
}
