using System;
using System.Collections.Generic;
using Barotrauma;
using XenoEnergistics.Compat;

namespace XenoEnergistics.Storage
{
    /// <summary>
    /// Zero-GC pooled snapshot lease for Barotrauma <see cref="Inventory"/> item collections.
    /// Always dispose via <c>using var</c> so the backing list is cleared and returned to the pool.
    /// </summary>
    public readonly struct XeItemListLease : IDisposable
    {
        private readonly List<Item> _items;
        private readonly bool _pooled;

        internal XeItemListLease(List<Item> items, bool pooled)
        {
            _items = items;
            _pooled = pooled;
        }

        public List<Item> Items => _items;
        public int Count => _items.Count;
        public Item this[int index] => _items[index];

        public void Dispose()
        {
            if (_pooled)
            {
                XeInventorySnapshot.ReturnItemList(_items);
            }
            else
            {
                _items.Clear();
            }
        }
    }

    /// <summary>
    /// Zero-GC pooled snapshot lease for external storage overflow/virtual slots.
    /// </summary>
    public readonly struct XeExtSlotListLease : IDisposable
    {
        private readonly List<XeExternalStorageSlot> _slots;
        private readonly bool _pooled;

        internal XeExtSlotListLease(List<XeExternalStorageSlot> slots, bool pooled)
        {
            _slots = slots;
            _pooled = pooled;
        }

        public List<XeExternalStorageSlot> Slots => _slots;
        public int Count => _slots.Count;
        public XeExternalStorageSlot this[int index] => _slots[index];

        public void Dispose()
        {
            if (_pooled)
            {
                XeInventorySnapshot.ReturnExtSlotList(_slots);
            }
            else
            {
                _slots.Clear();
            }
        }
    }

    /// <summary>
    /// Single source of truth for re-entrancy-safe snapshots of mutable vanilla inventories
    /// and third-party external storage slots (prevents Collection-was-modified crashes when
    /// external mods mutate lists during inspection/accounting).
    /// </summary>
    public static class XeInventorySnapshot
    {
        private const int MaxPooledLists = 32;
        private const int MaxRetainedCapacity = 512;

        private static readonly object PoolLock = new();
        private static readonly Stack<List<Item>> ItemListPool = new();
        private static readonly Stack<List<XeExternalStorageSlot>> ExtSlotListPool = new();

        public static List<Item> RentItemList()
        {
            lock (PoolLock)
            {
                if (ItemListPool.Count > 0)
                {
                    var list = ItemListPool.Pop();
                    list.Clear();
                    return list;
                }
            }
            return new List<Item>(8);
        }

        internal static void ReturnItemList(List<Item> list)
        {
            list.Clear();
            if (list.Capacity > MaxRetainedCapacity) { return; }
            lock (PoolLock)
            {
                if (ItemListPool.Count < MaxPooledLists)
                {
                    ItemListPool.Push(list);
                }
            }
        }

        public static List<XeExternalStorageSlot> RentExtSlotList()
        {
            lock (PoolLock)
            {
                if (ExtSlotListPool.Count > 0)
                {
                    var list = ExtSlotListPool.Pop();
                    list.Clear();
                    return list;
                }
            }
            return new List<XeExternalStorageSlot>(8);
        }

        internal static void ReturnExtSlotList(List<XeExternalStorageSlot> list)
        {
            list.Clear();
            if (list.Capacity > MaxRetainedCapacity) { return; }
            lock (PoolLock)
            {
                if (ExtSlotListPool.Count < MaxPooledLists)
                {
                    ExtSlotListPool.Push(list);
                }
            }
        }

        public static XeItemListLease SnapshotSlot(Inventory? inv, int slotIndex)
        {
            var buf = RentItemList();
            if (inv != null && slotIndex >= 0 && slotIndex < inv.Capacity)
            {
                foreach (var it in inv.GetItemsAt(slotIndex))
                {
                    if (it != null)
                    {
                        buf.Add(it);
                    }
                }
            }
            return new XeItemListLease(buf, pooled: true);
        }

        public static XeItemListLease SnapshotAll(Inventory? inv)
        {
            var buf = RentItemList();
            if (inv != null)
            {
                foreach (var it in inv.AllItems)
                {
                    if (it != null)
                    {
                        buf.Add(it);
                    }
                }
            }
            return new XeItemListLease(buf, pooled: true);
        }

        public static XeItemListLease SnapshotCollection(IEnumerable<Item>? source)
        {
            var buf = RentItemList();
            if (source != null)
            {
                foreach (var it in source)
                {
                    if (it != null)
                    {
                        buf.Add(it);
                    }
                }
            }
            return new XeItemListLease(buf, pooled: true);
        }

        public static XeExtSlotListLease SnapshotExternalSlots(Item? hostItem)
        {
            var buf = RentExtSlotList();
            if (hostItem != null && !hostItem.Removed)
            {
                XeExternalStorageRegistry.CollectSlots(hostItem, buf);
            }
            return new XeExtSlotListLease(buf, pooled: true);
        }

        public static void ClearPool()
        {
            lock (PoolLock)
            {
                ItemListPool.Clear();
                ExtSlotListPool.Clear();
            }
        }
    }
}
