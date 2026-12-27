using System;
using System.Collections.Generic;
using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using XenoEnergistics.Storage;

namespace XenoEnergistics.Compat
{
    /// <summary>
    /// Zero-dependency reflection adapter for IO Storage (Workshop 3646358075) and
    /// IO Storage - Cabinets (Workshop 3691830232), which attach &lt;SlotStackManager /&gt;
    /// to steel cabinets, StackBoxRefined, and ItemStorageBox.
    /// Reports only the overflow VirtualCount so XE never double-counts physical anchor items.
    /// </summary>
    public sealed class IoStorageSlotStackAdapter : IXeExternalStorageAdapter
    {
        public static readonly IoStorageSlotStackAdapter Instance = new();

        public string ModKey => "io_storage_slot_stack";

        private const string SlotStackManagerName = "SlotStackManager";
        private static readonly Identifier SlotStackManagerCompName = new(SlotStackManagerName);
        private static readonly string CallerName = "XenoEnergistics";
        private static readonly string CallerFile = "IoStorageSlotStackAdapter.cs";

        private readonly struct MemberSlot
        {
            private readonly PropertyInfo? _prop;
            private readonly FieldInfo? _field;

            public MemberSlot(PropertyInfo? prop, FieldInfo? field)
            {
                _prop = prop;
                _field = field;
            }

            public bool CanRead => _prop != null ? _prop.CanRead : _field != null;

            public object? GetValue(object target)
            {
                if (_prop != null) { return _prop.GetValue(target); }
                if (_field != null) { return _field.GetValue(target); }
                return null;
            }
        }

        private sealed class ManagerAccessors
        {
            public readonly MemberSlot Capacity;
            public readonly MemberSlot MaxPerSlot;
            public readonly MemberSlot IsConversionLocked;
            public readonly MethodInfo? BuildLogicalSlotSnapshot;
            public readonly MethodInfo? TryConsumeVirtualCount;
            public readonly MethodInfo? TryRestoreVirtualCount;
            public readonly MethodInfo? HasHighRiskInFlightAtSlot;
            public readonly MethodInfo? FinalizeSharedResourceBridgeMutation;
            public readonly MethodInfo? SyncAllDirty;
            public readonly bool HasRequiredMembers;

            public ManagerAccessors(Type type)
            {
                const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.IgnoreCase;
                Capacity = FindMember(type, "Capacity");
                MaxPerSlot = FindMember(type, "MaxPerSlot");
                IsConversionLocked = FindMember(type, "IsConversionLocked");

                BuildLogicalSlotSnapshot = type.GetMethod("BuildLogicalSlotSnapshot", flags, null, new[] { typeof(int) }, null);
                TryConsumeVirtualCount = type.GetMethod(
                    "TryConsumeVirtualCount",
                    flags,
                    null,
                    new[] { typeof(int), typeof(int), typeof(Identifier), typeof(string), typeof(string) },
                    null);
                TryRestoreVirtualCount = type.GetMethod(
                    "TryRestoreVirtualCount",
                    flags,
                    null,
                    new[] { typeof(int), typeof(int), typeof(Identifier), typeof(float), typeof(int), typeof(string), typeof(string) },
                    null);
                HasHighRiskInFlightAtSlot = type.GetMethod("HasHighRiskInFlightAtSlot", flags, null, new[] { typeof(int) }, null);
                FinalizeSharedResourceBridgeMutation = type.GetMethod(
                    "FinalizeSharedResourceBridgeMutation",
                    flags,
                    null,
                    new[] { typeof(IReadOnlyCollection<int>), typeof(string) },
                    null);
                SyncAllDirty = type.GetMethod("SyncAllDirty", flags, null, new[] { typeof(bool) }, null);

                HasRequiredMembers =
                    Capacity.CanRead &&
                    MaxPerSlot.CanRead &&
                    BuildLogicalSlotSnapshot != null &&
                    TryConsumeVirtualCount != null;
            }
        }

        private sealed class SnapshotAccessors
        {
            public readonly MemberSlot SlotIndex;
            public readonly MemberSlot PhysicalCount;
            public readonly MemberSlot VirtualCount;
            public readonly MemberSlot ItemType;
            public readonly MemberSlot RepresentativeItem;
            public readonly MemberSlot Condition;
            public readonly MemberSlot Quality;
            public readonly bool HasRequiredMembers;

            public SnapshotAccessors(Type type)
            {
                SlotIndex = FindMember(type, "SlotIndex");
                PhysicalCount = FindMember(type, "PhysicalCount");
                VirtualCount = FindMember(type, "VirtualCount");
                ItemType = FindMember(type, "ItemType");
                RepresentativeItem = FindMember(type, "RepresentativeItem");
                Condition = FindMember(type, "Condition");
                Quality = FindMember(type, "Quality");

                HasRequiredMembers =
                    PhysicalCount.CanRead &&
                    VirtualCount.CanRead &&
                    ItemType.CanRead;
            }
        }

        private static readonly Dictionary<Type, ManagerAccessors> ManagerCache = new();
        private static readonly Dictionary<Type, SnapshotAccessors> SnapshotCache = new();
        private static readonly object CacheLock = new();

        public static void ClearStaticCaches()
        {
            lock (CacheLock)
            {
                ManagerCache.Clear();
                SnapshotCache.Clear();
            }
        }

        private IoStorageSlotStackAdapter()
        {
        }

        private static MemberSlot FindMember(Type type, string name)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.IgnoreCase;
            for (Type? cur = type; cur != null && cur != typeof(object); cur = cur.BaseType)
            {
                var prop = cur.GetProperty(name, flags | BindingFlags.DeclaredOnly);
                if (prop != null) { return new MemberSlot(prop, null); }
                var field = cur.GetField(name, flags | BindingFlags.DeclaredOnly);
                if (field != null) { return new MemberSlot(null, field); }
            }
            return default;
        }

        private static ManagerAccessors GetManagerAccessors(Type type)
        {
            lock (CacheLock)
            {
                if (!ManagerCache.TryGetValue(type, out var acc))
                {
                    acc = new ManagerAccessors(type);
                    ManagerCache[type] = acc;
                }
                return acc;
            }
        }

        private static SnapshotAccessors GetSnapshotAccessors(Type type)
        {
            lock (CacheLock)
            {
                if (!SnapshotCache.TryGetValue(type, out var acc))
                {
                    acc = new SnapshotAccessors(type);
                    SnapshotCache[type] = acc;
                }
                return acc;
            }
        }

        public static bool IsSlotStackManagerComponent(ItemComponent? comp)
        {
            if (comp == null) { return false; }
            for (Type? cur = comp.GetType(); cur != null && cur != typeof(ItemComponent) && cur != typeof(object); cur = cur.BaseType)
            {
                if (string.Equals(cur.Name, SlotStackManagerName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        public static ItemComponent? FindSlotStackManagerComponent(Item? item)
        {
            if (item == null || item.Removed)
            {
                return null;
            }

            var comps = item.Components;
            if (comps != null)
            {
                for (int i = 0; i < comps.Count; i++)
                {
                    var comp = comps[i];
                    if (IsSlotStackManagerComponent(comp))
                    {
                        return comp;
                    }
                }
            }

            return item.GetComponentByName(SlotStackManagerCompName);
        }

        public bool IsExternalStorageItem(Item item)
        {
            return FindSlotStackManagerComponent(item) != null;
        }

        public bool IsAdaptedHostComponent(Type componentType)
        {
            if (componentType == null) { return false; }
            for (Type? cur = componentType; cur != null && cur != typeof(ItemComponent) && cur != typeof(object); cur = cur.BaseType)
            {
                if (string.Equals(cur.Name, SlotStackManagerName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        public static bool TryReadManagerMetadata(
            object? comp,
            out int capacity,
            out int maxPerSlot,
            out bool isConversionLocked)
        {
            capacity = 0;
            maxPerSlot = 0;
            isConversionLocked = false;

            if (comp == null)
            {
                return false;
            }

            var acc = GetManagerAccessors(comp.GetType());
            if (!acc.HasRequiredMembers)
            {
                return false;
            }

            try
            {
                capacity = Math.Max(0, Convert.ToInt32(acc.Capacity.GetValue(comp)));
                maxPerSlot = Math.Max(0, Convert.ToInt32(acc.MaxPerSlot.GetValue(comp)));
                if (acc.IsConversionLocked.CanRead && acc.IsConversionLocked.GetValue(comp) is bool locked)
                {
                    isConversionLocked = locked;
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool TryReadSlotSnapshot(
            object? comp,
            int slotIndex,
            out int physicalCount,
            out int virtualCount,
            out Identifier itemType,
            out Item? representativeItem,
            out float conditionRaw,
            out int quality,
            out bool hasHighRiskInFlight)
        {
            physicalCount = 0;
            virtualCount = 0;
            itemType = Identifier.Empty;
            representativeItem = null;
            conditionRaw = float.NaN;
            quality = 0;
            hasHighRiskInFlight = false;

            if (comp == null || slotIndex < 0)
            {
                return false;
            }

            var acc = GetManagerAccessors(comp.GetType());
            if (!acc.HasRequiredMembers || acc.BuildLogicalSlotSnapshot == null)
            {
                return false;
            }

            try
            {
                if (acc.HasHighRiskInFlightAtSlot != null &&
                    acc.HasHighRiskInFlightAtSlot.Invoke(comp, new object[] { slotIndex }) is bool inFlight)
                {
                    hasHighRiskInFlight = inFlight;
                }

                object? snapshot = acc.BuildLogicalSlotSnapshot.Invoke(comp, new object[] { slotIndex });
                if (snapshot == null)
                {
                    return false;
                }

                var snapAcc = GetSnapshotAccessors(snapshot.GetType());
                if (!snapAcc.HasRequiredMembers)
                {
                    return false;
                }

                physicalCount = Math.Max(0, Convert.ToInt32(snapAcc.PhysicalCount.GetValue(snapshot)));
                virtualCount = Math.Max(0, Convert.ToInt32(snapAcc.VirtualCount.GetValue(snapshot)));

                object? rawType = snapAcc.ItemType.GetValue(snapshot);
                if (rawType is Identifier idVal && !idVal.IsEmpty)
                {
                    itemType = idVal;
                }
                else if (rawType is string strId && !string.IsNullOrWhiteSpace(strId))
                {
                    itemType = new Identifier(strId);
                }

                if (snapAcc.RepresentativeItem.CanRead && snapAcc.RepresentativeItem.GetValue(snapshot) is Item repItem)
                {
                    representativeItem = repItem;
                }

                if (snapAcc.Condition.CanRead && snapAcc.Condition.GetValue(snapshot) is float condFloat)
                {
                    conditionRaw = condFloat;
                }

                if (snapAcc.Quality.CanRead)
                {
                    object? rawQual = snapAcc.Quality.GetValue(snapshot);
                    if (rawQual != null)
                    {
                        quality = Math.Max(0, Convert.ToInt32(rawQual));
                    }
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool TryInvokeConsumeVirtual(
            object? comp,
            int slotIndex,
            int amount,
            Identifier expectedType)
        {
            if (comp == null || slotIndex < 0 || amount <= 0 || expectedType.IsEmpty)
            {
                return false;
            }

            if (!TryReadManagerMetadata(comp, out int capacity, out _, out bool isLocked) ||
                isLocked ||
                slotIndex >= capacity)
            {
                return false;
            }

            var acc = GetManagerAccessors(comp.GetType());
            if (!acc.HasRequiredMembers || acc.TryConsumeVirtualCount == null)
            {
                return false;
            }

            try
            {
                if (acc.HasHighRiskInFlightAtSlot != null &&
                    acc.HasHighRiskInFlightAtSlot.Invoke(comp, new object[] { slotIndex }) is true)
                {
                    return false;
                }

                bool ok = acc.TryConsumeVirtualCount.Invoke(
                    comp,
                    new object[] { slotIndex, amount, expectedType, CallerName, CallerFile }) is true;
                if (ok)
                {
                    TryNotifyMutationSync(comp, acc, slotIndex, "XenoEnergistics.Consume");
                }
                return ok;
            }
            catch
            {
                return false;
            }
        }

        public static bool TryInvokeRestoreVirtual(
            object? comp,
            int slotIndex,
            int amount,
            Identifier itemType,
            float conditionRaw,
            int quality)
        {
            if (comp == null || slotIndex < 0 || amount <= 0 || itemType.IsEmpty)
            {
                return false;
            }

            if (!TryReadManagerMetadata(comp, out int capacity, out _, out bool isLocked) ||
                isLocked ||
                slotIndex >= capacity)
            {
                return false;
            }

            var acc = GetManagerAccessors(comp.GetType());
            if (acc.TryRestoreVirtualCount == null)
            {
                return false;
            }

            try
            {
                if (acc.HasHighRiskInFlightAtSlot != null &&
                    acc.HasHighRiskInFlightAtSlot.Invoke(comp, new object[] { slotIndex }) is true)
                {
                    return false;
                }

                bool ok = acc.TryRestoreVirtualCount.Invoke(
                    comp,
                    new object[] { slotIndex, amount, itemType, conditionRaw, quality, CallerName, CallerFile }) is true;
                if (ok)
                {
                    TryNotifyMutationSync(comp, acc, slotIndex, "XenoEnergistics.Deposit");
                }
                return ok;
            }
            catch
            {
                return false;
            }
        }

        private static void TryNotifyMutationSync(object comp, ManagerAccessors acc, int slotIndex, string debugTag)
        {
            try
            {
                if (acc.FinalizeSharedResourceBridgeMutation != null)
                {
                    acc.FinalizeSharedResourceBridgeMutation.Invoke(comp, new object[] { new[] { slotIndex }, debugTag });
                }
                else if (acc.SyncAllDirty != null)
                {
                    acc.SyncAllDirty.Invoke(comp, new object[] { true });
                }
            }
            catch
            {
                // Best-effort sync notification; SlotStackManager also marks slot dirty internally.
            }
        }

        public bool HasLockedOrUncertainStorage(Item hostItem)
        {
            if (hostItem == null || hostItem.Removed)
            {
                return false;
            }

            var comp = FindSlotStackManagerComponent(hostItem);
            if (comp == null)
            {
                return false;
            }

            if (!TryReadManagerMetadata(comp, out int capacity, out int maxPerSlot, out bool isLocked) ||
                isLocked ||
                capacity <= 0 ||
                maxPerSlot <= 0)
            {
                return true;
            }

            var acc = GetManagerAccessors(comp.GetType());
            if (acc.HasHighRiskInFlightAtSlot != null)
            {
                for (int slotIndex = 0; slotIndex < capacity; slotIndex++)
                {
                    try
                    {
                        if (acc.HasHighRiskInFlightAtSlot.Invoke(comp, new object[] { slotIndex }) is true)
                        {
                            return true;
                        }
                    }
                    catch
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        public void CollectSlots(Item hostItem, List<XeExternalStorageSlot> outSlots)
        {
            if (hostItem == null || hostItem.Removed)
            {
                return;
            }

            var comp = FindSlotStackManagerComponent(hostItem);
            if (comp == null)
            {
                return;
            }

            if (!TryReadManagerMetadata(comp, out int capacity, out int maxPerSlot, out bool isLocked) ||
                isLocked ||
                capacity <= 0 ||
                maxPerSlot <= 0)
            {
                return;
            }

            for (int slotIndex = 0; slotIndex < capacity; slotIndex++)
            {
                if (TryInspectSlot(hostItem, comp, slotIndex, maxPerSlot, out var slot))
                {
                    outSlots.Add(slot);
                }
            }
        }

        public bool TryRefreshSlot(in XeExternalStorageSlot slot, out XeExternalStorageSlot liveSlot)
        {
            liveSlot = default;
            if (slot.HostItem == null || slot.HostItem.Removed || slot.SlotHandle is not ItemComponent comp)
            {
                return false;
            }

            if (!TryReadManagerMetadata(comp, out int capacity, out int maxPerSlot, out bool isLocked) ||
                isLocked ||
                slot.PhysicalSlotIndex < 0 ||
                slot.PhysicalSlotIndex >= capacity ||
                maxPerSlot <= 0)
            {
                return false;
            }

            return TryInspectSlot(slot.HostItem, comp, slot.PhysicalSlotIndex, maxPerSlot, out liveSlot) &&
                   liveSlot.IsValid &&
                   liveSlot.ItemPrefab != null;
        }

        private bool TryInspectSlot(
            Item hostItem,
            ItemComponent comp,
            int slotIndex,
            int maxPerSlot,
            out XeExternalStorageSlot slot)
        {
            slot = default;
            if (!TryReadSlotSnapshot(
                    comp,
                    slotIndex,
                    out int physicalCount,
                    out int virtualCount,
                    out Identifier itemType,
                    out Item? repItem,
                    out float condVal,
                    out int quality,
                    out _))
            {
                return false;
            }

            if (virtualCount <= 0 && physicalCount <= 0)
            {
                return false;
            }

            if (virtualCount <= 0 &&
                repItem != null &&
                (XeVaultSerializer.IsExternalVirtualStorageItem(repItem) || XeVaultSerializer.RequiresVaultStorage(repItem)))
            {
                return false;
            }

            ItemPrefab? prefab = null;
            if (!itemType.IsEmpty)
            {
                ItemPrefab.Prefabs.TryGet(itemType, out prefab);
            }
            if (prefab == null && repItem != null && !repItem.Removed)
            {
                prefab = repItem.Prefab;
                quality = repItem.Quality;
                condVal = repItem.Condition;
            }
            if (prefab == null)
            {
                return false;
            }

            float condPct = 100f;
            float? condRaw = null;
            if (!float.IsNaN(condVal) && !float.IsInfinity(condVal) && prefab.Health > 0f)
            {
                condRaw = Math.Clamp(condVal, 0f, prefab.Health);
                condPct = Math.Clamp((condRaw.Value / prefab.Health) * 100f, 0f, 100f);
            }
            else if (prefab.Health > 0f)
            {
                condRaw = prefab.Health;
            }

            var key = new XeItemKey(prefab.Identifier, quality);
            // Report ONLY VirtualCount (overflow): XE already counts physical anchor items in Inventory.
            slot = new XeExternalStorageSlot(
                this,
                hostItem,
                comp,
                slotIndex,
                maxPerSlot,
                Math.Max(0, virtualCount),
                prefab,
                key,
                condPct,
                condRaw);
            return slot.IsValid;
        }

        public static bool CanAcceptDepositProfile(
            int prefabMaxStackSize,
            float incomingCondPct,
            float slotCondPct,
            int currentVirtualCount,
            int physicalCount,
            int maxPerSlot,
            bool isLocked,
            bool hasHighRisk)
        {
            if (prefabMaxStackSize <= 1)
            {
                return false;
            }
            if (isLocked || hasHighRisk)
            {
                return false;
            }
            if (maxPerSlot <= 0 || currentVirtualCount + Math.Max(0, physicalCount) >= maxPerSlot)
            {
                return false;
            }

            bool bothFull = incomingCondPct >= 99.9f && slotCondPct >= 99.9f;
            bool bothEmpty = incomingCondPct <= 0.01f && slotCondPct <= 0.01f;
            if (!bothFull && !bothEmpty)
            {
                return false;
            }

            return Math.Abs(incomingCondPct - slotCondPct) <= 0.5f;
        }

        public bool CanAcceptDeposit(in XeExternalStorageSlot slot, Item incomingItem)
        {
            if (!slot.IsValid || slot.ItemPrefab == null || incomingItem == null || incomingItem.Removed)
            {
                return false;
            }

            if (ReferenceEquals(slot.HostItem, incomingItem) || slot.HostItem.ID == incomingItem.ID)
            {
                return false;
            }

            if (XeVaultSerializer.IsExternalVirtualStorageItem(incomingItem) ||
                XeVaultSerializer.RequiresVaultStorage(incomingItem) ||
                XeMissionBridge.IsProtectedMissionItem(incomingItem))
            {
                return false;
            }

            if (incomingItem.Prefab.Identifier != slot.Key.Identifier ||
                incomingItem.Quality != slot.Key.Quality)
            {
                return false;
            }

            var targetInv = XeConditionStorageBridge.ResolveTargetInventoryForSlot(slot.HostItem, slot.PhysicalSlotIndex);
            var targetCont = (targetInv?.Container as ItemContainer) ?? slot.HostItem.GetComponent<ItemContainer>();
            if (targetCont == null || !targetCont.CanBeContained(incomingItem))
            {
                return false;
            }

            float incomingPct = incomingItem.MaxCondition <= 0f
                ? 100f
                : Math.Clamp(incomingItem.ConditionPercentage, 0f, 100f);

            int physicalCount = 0;
            bool isLocked = false;
            bool hasHighRisk = false;
            if (slot.SlotHandle != null)
            {
                if (!TryReadManagerMetadata(slot.SlotHandle, out int capacity, out _, out isLocked) ||
                    slot.PhysicalSlotIndex < 0 ||
                    slot.PhysicalSlotIndex >= capacity)
                {
                    return false;
                }

                if (!TryReadSlotSnapshot(slot.SlotHandle, slot.PhysicalSlotIndex, out physicalCount, out _, out _, out _, out _, out _, out hasHighRisk))
                {
                    return false;
                }
            }

            return CanAcceptDepositProfile(
                slot.ItemPrefab.MaxStackSize,
                incomingPct,
                slot.ConditionPercentage,
                slot.CurrentCount,
                physicalCount,
                slot.MaxCount,
                isLocked,
                hasHighRisk);
        }

        public bool TryDeposit(in XeExternalStorageSlot slot, Item incomingItem)
        {
            if (!TryRefreshSlot(in slot, out var liveSlot) || !CanAcceptDeposit(in liveSlot, incomingItem))
            {
                return false;
            }

            // 1. Prefer putting directly into the matching slot only after CanBePutInSlot passes,
            // so vanilla Inventory.TryPutItem never flashes the slot border red on rejection.
            if (ResolveTargetInventoryForSlot(liveSlot.HostItem, liveSlot.PhysicalSlotIndex) is { } ioInv &&
                ioInv.CanBePutInSlot(incomingItem, liveSlot.PhysicalSlotIndex) &&
                ioInv.TryPutItem(incomingItem, liveSlot.PhysicalSlotIndex, allowSwapping: false, allowCombine: true, user: null, createNetworkEvent: true))
            {
                return true;
            }

            // 2. Fallback: absorb overflow straight into SlotStackManager virtual count when physical anchor slot is full.
            if (Entity.Spawner == null || liveSlot.SlotHandle == null)
            {
                return false;
            }

            var sourceInv = incomingItem.ParentInventory;
            if (!TryInvokeRestoreVirtual(
                    liveSlot.SlotHandle,
                    liveSlot.PhysicalSlotIndex,
                    amount: 1,
                    incomingItem.Prefab.Identifier,
                    incomingItem.Condition,
                    incomingItem.Quality))
            {
                return false;
            }

            sourceInv?.RemoveItem(incomingItem);
            if (GameMain.NetworkMember is { IsServer: true } && sourceInv != null)
            {
                sourceInv.CreateNetworkEvent();
            }
            Entity.Spawner.AddItemToRemoveQueue(incomingItem);
            return true;
        }

        public int TryConsume(in XeExternalStorageSlot slot, int requestedCount)
        {
            if (requestedCount <= 0)
            {
                return 0;
            }

            if (!TryRefreshSlot(in slot, out var liveSlot) || !liveSlot.IsValid || liveSlot.CurrentCount <= 0 || liveSlot.SlotHandle == null)
            {
                return 0;
            }

            int take = Math.Min(requestedCount, liveSlot.CurrentCount);
            if (!TryInvokeConsumeVirtual(liveSlot.SlotHandle, liveSlot.PhysicalSlotIndex, take, liveSlot.Key.Identifier))
            {
                return 0;
            }

            return take;
        }

        private static ItemInventory? ResolveTargetInventoryForSlot(Item hostItem, int slotIndex)
        {
            if (slotIndex < 0)
            {
                return null;
            }

            if (hostItem.OwnInventory is { } primary && slotIndex < primary.Capacity)
            {
                return primary;
            }

            foreach (var ic in hostItem.GetComponents<ItemContainer>())
            {
                if (ic?.Inventory is { } inv && slotIndex < inv.Capacity)
                {
                    return inv;
                }
            }

            return null;
        }
    }
}
