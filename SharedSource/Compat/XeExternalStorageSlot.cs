using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Barotrauma;
using XenoEnergistics.Core;

namespace XenoEnergistics.Compat
{
    /// <summary>
    /// Zero-collision reservation key identifying a specific virtual/overflow slot
    /// on a single host container (supports multi-slot cabinets with N slot components).
    /// </summary>
    public readonly struct XeExternalStorageSlotKey : IEquatable<XeExternalStorageSlotKey>
    {
        public ushort HostItemId { get; }
        public object? SlotHandle { get; }
        public int PhysicalSlotIndex { get; }

        public XeExternalStorageSlotKey(ushort hostItemId, object? slotHandle, int physicalSlotIndex)
        {
            HostItemId = hostItemId;
            SlotHandle = slotHandle;
            PhysicalSlotIndex = physicalSlotIndex;
        }

        public bool Equals(XeExternalStorageSlotKey other)
        {
            return HostItemId == other.HostItemId &&
                   PhysicalSlotIndex == other.PhysicalSlotIndex &&
                   ReferenceEquals(SlotHandle, other.SlotHandle);
        }

        public override bool Equals(object? obj) => obj is XeExternalStorageSlotKey other && Equals(other);

        public override int GetHashCode()
        {
            int handleHash = SlotHandle != null ? RuntimeHelpers.GetHashCode(SlotHandle) : 0;
            return HashCode.Combine(HostItemId, handleHash, PhysicalSlotIndex);
        }

        public static bool operator ==(XeExternalStorageSlotKey left, XeExternalStorageSlotKey right) => left.Equals(right);
        public static bool operator !=(XeExternalStorageSlotKey left, XeExternalStorageSlotKey right) => !left.Equals(right);
    }

    /// <summary>
    /// Unified representation of a single overflow/virtual slot inside any third-party
    /// storage container mod (e.g., Item IO Framework ConditionStorage, drawer mods).
    /// </summary>
    public readonly struct XeExternalStorageSlot
    {
        public IXeExternalStorageAdapter Adapter { get; }
        public Item HostItem { get; }
        public object? SlotHandle { get; }
        public int PhysicalSlotIndex { get; }
        public int MaxCount { get; }
        public int CurrentCount { get; }
        public ItemPrefab? ItemPrefab { get; }
        public XeItemKey Key { get; }
        public float ConditionPercentage { get; }
        public float? ConditionRaw { get; }

        public string AdapterName => Adapter?.ModKey ?? string.Empty;
        public bool IsValid => Adapter != null && HostItem != null && !HostItem.Removed && MaxCount > 0;
        public XeExternalStorageSlotKey SlotKey => new(HostItem?.ID ?? 0, SlotHandle, PhysicalSlotIndex);

        public XeExternalStorageSlot(
            IXeExternalStorageAdapter adapter,
            Item hostItem,
            object? slotHandle,
            int physicalSlotIndex,
            int maxCount,
            int currentCount,
            ItemPrefab? itemPrefab,
            XeItemKey key,
            float conditionPercentage,
            float? conditionRaw)
        {
            Adapter = adapter;
            HostItem = hostItem;
            SlotHandle = slotHandle;
            PhysicalSlotIndex = physicalSlotIndex;
            MaxCount = maxCount;
            CurrentCount = currentCount;
            ItemPrefab = itemPrefab;
            Key = key;
            ConditionPercentage = conditionPercentage;
            ConditionRaw = conditionRaw;
        }
    }

    /// <summary>
    /// Minimal capability contract for integrating third-party virtual/overflow storage mods
    /// without coupling XE's storage, crafting, sorting, or relocator code to any mod internals.
    /// </summary>
    public interface IXeExternalStorageAdapter
    {
        string ModKey { get; }
        bool IsExternalStorageItem(Item item);
        void CollectSlots(Item hostItem, List<XeExternalStorageSlot> outSlots);
        bool TryRefreshSlot(in XeExternalStorageSlot slot, out XeExternalStorageSlot liveSlot);
        bool CanAcceptDeposit(in XeExternalStorageSlot slot, Item incomingItem);
        bool TryDeposit(in XeExternalStorageSlot slot, Item incomingItem);
        int TryConsume(in XeExternalStorageSlot slot, int requestedCount);
        bool IsAdaptedHostComponent(Type componentType) => false;
        bool HasLockedOrUncertainStorage(Item hostItem) => false;
    }
}
