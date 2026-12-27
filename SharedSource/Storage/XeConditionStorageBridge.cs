using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;

namespace XenoEnergistics.Storage
{
    public readonly struct XeConditionStorageInfo
    {
        public Item IoItem { get; }
        public ItemComponent Component { get; }
        public int SlotIndex { get; }
        public int MaxItemCount { get; }
        public int CurrentItemCount { get; }
        public ItemPrefab? ItemPrefab { get; }
        public XeItemKey Key { get; }
        public float ConditionPercentage { get; }
        public float? ConditionRaw { get; }
        public bool IsValid => IoItem != null && !IoItem.Removed && Component != null && MaxItemCount > 0;

        public XeConditionStorageInfo(
            Item ioItem,
            ItemComponent component,
            int slotIndex,
            int maxItemCount,
            int currentItemCount,
            ItemPrefab? itemPrefab,
            XeItemKey key,
            float conditionPercentage,
            float? conditionRaw)
        {
            IoItem = ioItem;
            Component = component;
            SlotIndex = slotIndex;
            MaxItemCount = maxItemCount;
            CurrentItemCount = currentItemCount;
            ItemPrefab = itemPrefab;
            Key = key;
            ConditionPercentage = conditionPercentage;
            ConditionRaw = conditionRaw;
        }
    }

    /// <summary>
    /// Zero-dependency reflection bridge for external Item IO Framework (&lt;ConditionStorage /&gt;) containers.
    /// Supports both single-slot IO boxes and multi-slot IO steel cabinets (multiple ConditionStorage components
    /// on one Item), with case-insensitive property/field accessors cached per component Type.
    /// </summary>
    public static class XeConditionStorageBridge
    {
        private readonly struct MemberSlot
        {
            private readonly PropertyInfo? _prop;
            private readonly FieldInfo? _field;

            public MemberSlot(PropertyInfo? prop, FieldInfo? field)
            {
                _prop = prop;
                _field = field;
            }

            public bool Exists => _prop != null || _field != null;
            public bool CanRead => _prop != null ? _prop.CanRead : _field != null;
            public bool CanWrite => _prop != null ? _prop.CanWrite : (_field != null && !_field.IsInitOnly);

            public object? GetValue(object target)
            {
                if (_prop != null) { return _prop.GetValue(target); }
                if (_field != null) { return _field.GetValue(target); }
                return null;
            }

            public void SetValue(object target, object? value)
            {
                if (_prop != null) { _prop.SetValue(target, value); }
                else if (_field != null) { _field.SetValue(target, value); }
            }
        }

        private sealed class MemberAccessors
        {
            public readonly MemberSlot SlotIndex;
            public readonly MemberSlot MaxItemCount;
            public readonly MemberSlot CurrentItemCount;
            public readonly MemberSlot ItemIdentifier;
            public readonly MemberSlot QualityStacked;
            public readonly MemberSlot ConditionStacked;
            public readonly MemberSlot ItemType;
            public readonly MemberSlot FlagRemoveNoSpawn;
            public readonly MethodInfo? SyncItemCountMethod;
#if SERVER
            public readonly MethodInfo? CreateServerEventMethod;
#endif
            public readonly bool HasRequiredMembers;

            public MemberAccessors(Type type)
            {
                SlotIndex = FindMember(type, "slotIndex");
                MaxItemCount = FindMember(type, "maxItemCount");
                CurrentItemCount = FindMember(type, "currentItemCount");
                ItemIdentifier = FindMember(type, "ItemIdentifier");
                QualityStacked = FindMember(type, "QualityStacked");
                ConditionStacked = FindMember(type, "ConditionStacked");
                ItemType = FindMember(type, "itemType");
                FlagRemoveNoSpawn = FindMember(type, "flag_remove_no_spawn");
                SyncItemCountMethod = type.GetMethod(
                    "SyncItemCount",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.IgnoreCase,
                    null,
                    Type.EmptyTypes,
                    null);
#if SERVER
                if (typeof(ItemComponent).IsAssignableFrom(type) &&
                    typeof(Barotrauma.Networking.IServerSerializable).IsAssignableFrom(type))
                {
                    var openMethod = typeof(Item).GetMethods(BindingFlags.Public | BindingFlags.Instance)
                        .FirstOrDefault(m => m.Name == "CreateServerEvent" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1);
                    if (openMethod != null)
                    {
                        try { CreateServerEventMethod = openMethod.MakeGenericMethod(type); }
                        catch { CreateServerEventMethod = null; }
                    }
                }
#endif
                HasRequiredMembers =
                    SlotIndex.CanRead &&
                    MaxItemCount.CanRead &&
                    CurrentItemCount.CanRead &&
                    CurrentItemCount.CanWrite;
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
        }

        private const string ConditionStorageName = "ConditionStorage";
        private static readonly Identifier ConditionStorageCompName = new(ConditionStorageName);
        private static readonly Dictionary<Type, MemberAccessors> AccessorCache = new();
        private static readonly object CacheLock = new();

        public static void ClearStaticCaches()
        {
            lock (CacheLock)
            {
                AccessorCache.Clear();
            }
        }

        private static MemberAccessors GetAccessors(Type type)
        {
            lock (CacheLock)
            {
                if (!AccessorCache.TryGetValue(type, out var acc))
                {
                    acc = new MemberAccessors(type);
                    AccessorCache[type] = acc;
                }
                return acc;
            }
        }

        public static bool IsConditionStorageComponent(ItemComponent? comp)
        {
            if (comp == null) { return false; }
            for (Type? cur = comp.GetType(); cur != null && cur != typeof(ItemComponent) && cur != typeof(object); cur = cur.BaseType)
            {
                if (string.Equals(cur.Name, ConditionStorageName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        public static bool HasAnyConditionStorageComponent(Item? item)
        {
            if (item == null || item.Removed)
            {
                return false;
            }

            var comps = item.Components;
            if (comps != null)
            {
                for (int i = 0; i < comps.Count; i++)
                {
                    if (IsConditionStorageComponent(comps[i]))
                    {
                        return true;
                    }
                }
            }

            return item.GetComponentByName(ConditionStorageCompName) != null;
        }

        public static ItemComponent? FindConditionStorageComponent(Item? item)
        {
            if (item == null || item.Removed)
            {
                return null;
            }

            if (item.GetComponentByName(ConditionStorageCompName) is { } direct)
            {
                return direct;
            }

            var comps = item.Components;
            if (comps != null)
            {
                for (int i = 0; i < comps.Count; i++)
                {
                    var comp = comps[i];
                    if (IsConditionStorageComponent(comp))
                    {
                        return comp;
                    }
                }
            }

            return null;
        }

        public static void FindConditionStorageComponents(Item? item, List<ItemComponent> outComponents)
        {
            outComponents.Clear();
            if (item == null || item.Removed)
            {
                return;
            }

            var comps = item.Components;
            if (comps != null)
            {
                for (int i = 0; i < comps.Count; i++)
                {
                    var comp = comps[i];
                    if (IsConditionStorageComponent(comp))
                    {
                        outComponents.Add(comp);
                    }
                }
            }

            if (outComponents.Count == 0 && item.GetComponentByName(ConditionStorageCompName) is { } direct)
            {
                outComponents.Add(direct);
            }
        }

        public static bool TryReadComponentState(
            object? comp,
            out int slotIndex,
            out int maxItemCount,
            out int currentItemCount,
            out Identifier itemIdentifier,
            out int quality,
            out float conditionStacked)
        {
            slotIndex = 0;
            maxItemCount = 0;
            currentItemCount = 0;
            itemIdentifier = Identifier.Empty;
            quality = 0;
            conditionStacked = float.NaN;

            if (comp == null)
            {
                return false;
            }

            var acc = GetAccessors(comp.GetType());
            if (!acc.HasRequiredMembers)
            {
                return false;
            }

            try
            {
                slotIndex = Convert.ToInt32(acc.SlotIndex.GetValue(comp));
                maxItemCount = Math.Max(0, Convert.ToInt32(acc.MaxItemCount.GetValue(comp)));
                currentItemCount = Math.Max(0, Convert.ToInt32(acc.CurrentItemCount.GetValue(comp)));

                if (acc.ItemIdentifier.CanRead)
                {
                    object? rawId = acc.ItemIdentifier.GetValue(comp);
                    if (rawId is Identifier idVal && !idVal.IsEmpty)
                    {
                        itemIdentifier = idVal;
                    }
                    else if (rawId is string strId && !string.IsNullOrWhiteSpace(strId))
                    {
                        itemIdentifier = new Identifier(strId);
                    }
                }

                if (itemIdentifier.IsEmpty && acc.ItemType.CanRead)
                {
                    object? rawType = acc.ItemType.GetValue(comp);
                    if (rawType is ItemPrefab prefabVal)
                    {
                        itemIdentifier = prefabVal.Identifier;
                    }
                    else if (rawType is Identifier typeIdVal && !typeIdVal.IsEmpty)
                    {
                        itemIdentifier = typeIdVal;
                    }
                    else if (rawType is string typeStr && !string.IsNullOrWhiteSpace(typeStr))
                    {
                        itemIdentifier = new Identifier(typeStr);
                    }
                }

                if (acc.QualityStacked.CanRead)
                {
                    object? rawQual = acc.QualityStacked.GetValue(comp);
                    if (rawQual != null)
                    {
                        quality = Math.Max(0, Convert.ToInt32(rawQual));
                    }
                }

                if (acc.ConditionStacked.CanRead &&
                    acc.ConditionStacked.GetValue(comp) is float condFloat)
                {
                    conditionStacked = condFloat;
                }

                return maxItemCount > 0;
            }
            catch
            {
                return false;
            }
        }

        public static bool TryInvokeSyncItemCount(object? comp)
        {
            if (comp == null)
            {
                return false;
            }

            var acc = GetAccessors(comp.GetType());
            if (acc.SyncItemCountMethod == null)
            {
                return false;
            }

            try
            {
                acc.SyncItemCountMethod.Invoke(comp, null);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool TrySetComponentCount(object? comp, int newCount)
        {
            if (comp == null)
            {
                return false;
            }

            var acc = GetAccessors(comp.GetType());
            if (!acc.HasRequiredMembers)
            {
                return false;
            }

            try
            {
                int maxCount = Math.Max(0, Convert.ToInt32(acc.MaxItemCount.GetValue(comp)));
                int clamped = Math.Clamp(newCount, 0, maxCount);
                acc.CurrentItemCount.SetValue(comp, clamped);
#if SERVER
                if (Authority.IsMultiplayerServer)
                {
                    if (!TryInvokeSyncItemCount(comp) &&
                        acc.CreateServerEventMethod != null &&
                        comp is ItemComponent ic &&
                        ic.Item != null &&
                        !ic.Item.Removed)
                    {
                        try
                        {
                            acc.CreateServerEventMethod.Invoke(ic.Item, new object[] { ic });
                        }
                        catch
                        {
                            // Best-effort MP sync if third-party ConditionStorage handles networking separately
                        }
                    }
                }
#endif
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static ItemInventory? ResolveTargetInventoryForSlot(Item ioItem, int slotIndex)
        {
            if (slotIndex < 0)
            {
                return null;
            }

            if (ioItem.OwnInventory is { } primary && slotIndex < primary.Capacity)
            {
                return primary;
            }

            foreach (var ic in ioItem.GetComponents<ItemContainer>())
            {
                if (ic?.Inventory is { } inv && slotIndex < inv.Capacity)
                {
                    return inv;
                }
            }

            return null;
        }

        private static Item? FindFirstPhysicalItemAtSlot(Item ioItem, int slotIndex)
        {
            if (slotIndex < 0)
            {
                return null;
            }

            if (ioItem.OwnInventory is { } primary && slotIndex < primary.Capacity)
            {
                using var primarySnap = XeInventorySnapshot.SnapshotSlot(primary, slotIndex);
                for (int i = 0; i < primarySnap.Count; i++)
                {
                    var slotItem = primarySnap[i];
                    if (!slotItem.Removed)
                    {
                        return slotItem;
                    }
                }
            }

            foreach (var ic in ioItem.GetComponents<ItemContainer>())
            {
                var inv = ic?.Inventory;
                if (inv == null || ReferenceEquals(inv, ioItem.OwnInventory) || slotIndex >= inv.Capacity)
                {
                    continue;
                }
                using var invSnap = XeInventorySnapshot.SnapshotSlot(inv, slotIndex);
                for (int i = 0; i < invSnap.Count; i++)
                {
                    var slotItem = invSnap[i];
                    if (!slotItem.Removed)
                    {
                        return slotItem;
                    }
                }
            }

            return null;
        }

        public static bool TryInspectComponent(Item? ioItem, ItemComponent? comp, out XeConditionStorageInfo info)
        {
            info = default;
            if (ioItem == null || ioItem.Removed || comp == null)
            {
                return false;
            }

            if (!TryReadComponentState(
                    comp,
                    out int slotIndex,
                    out int maxItemCount,
                    out int currentItemCount,
                    out Identifier itemId,
                    out int quality,
                    out float condStacked))
            {
                return false;
            }

            ItemPrefab? prefab = null;
            if (!itemId.IsEmpty)
            {
                ItemPrefab.Prefabs.TryGet(itemId, out prefab);
            }

            // Fallback: when itemType hasn't been persisted until first overflow, infer from physical slot item.
            if (prefab == null && FindFirstPhysicalItemAtSlot(ioItem, slotIndex) is { } slotItem)
            {
                prefab = slotItem.Prefab;
                quality = slotItem.Quality;
                condStacked = slotItem.Condition;
            }

            float condPct = 100f;
            float? condRaw = null;
            if (prefab != null)
            {
                if (!float.IsNaN(condStacked) && !float.IsInfinity(condStacked) && prefab.Health > 0f)
                {
                    condRaw = Math.Clamp(condStacked, 0f, prefab.Health);
                    condPct = Math.Clamp((condRaw.Value / prefab.Health) * 100f, 0f, 100f);
                }
                else if (prefab.Health > 0f)
                {
                    condRaw = prefab.Health;
                }
            }

            var key = prefab != null ? new XeItemKey(prefab.Identifier, quality) : default;
            info = new XeConditionStorageInfo(
                ioItem,
                comp,
                slotIndex,
                maxItemCount,
                currentItemCount,
                prefab,
                key,
                condPct,
                condRaw);
            return info.IsValid;
        }

        public static bool TryInspect(Item? ioItem, out XeConditionStorageInfo info)
        {
            var comp = FindConditionStorageComponent(ioItem);
            return TryInspectComponent(ioItem, comp, out info);
        }

        public static void TryInspectAll(Item? ioItem, List<XeConditionStorageInfo> outInfos)
        {
            outInfos.Clear();
            if (ioItem == null || ioItem.Removed)
            {
                return;
            }

            var comps = ioItem.Components;
            if (comps != null)
            {
                for (int i = 0; i < comps.Count; i++)
                {
                    var comp = comps[i];
                    if (IsConditionStorageComponent(comp) &&
                        TryInspectComponent(ioItem, comp, out var info))
                    {
                        outInfos.Add(info);
                    }
                }
            }

            if (outInfos.Count == 0 &&
                ioItem.GetComponentByName(ConditionStorageCompName) is { } direct &&
                TryInspectComponent(ioItem, direct, out var fallbackInfo))
            {
                outInfos.Add(fallbackInfo);
            }
        }

        public static bool CanAcceptDeposit(in XeConditionStorageInfo info, Item? incomingItem)
        {
            if (!info.IsValid || info.ItemPrefab == null || incomingItem == null || incomingItem.Removed || incomingItem.IsInRemoveQueue)
            {
                return false;
            }
            if (!XeItemPolicy.CanMoveAutomatedItem(incomingItem, respectAiLock: false, allowExternalStorage: false) ||
                XeVaultSerializer.HasRestrictedOriginOrStealingFlags(incomingItem) ||
                XenoEnergistics.Compat.HomeAndHarborCompat.IsTrackedColonyResourceItem(incomingItem))
            {
                return false;
            }

            if (ReferenceEquals(info.IoItem, incomingItem) || info.IoItem.ID == incomingItem.ID)
            {
                return false;
            }

            if (XeVaultSerializer.IsExternalVirtualStorageItem(incomingItem) ||
                XeVaultSerializer.RequiresVaultStorage(incomingItem) ||
                XeMissionBridge.IsProtectedMissionItem(incomingItem))
            {
                return false;
            }

            if (incomingItem.Prefab == null ||
                incomingItem.Prefab.Identifier != info.Key.Identifier ||
                incomingItem.Quality != info.Key.Quality)
            {
                return false;
            }

            if (info.IoItem.GetComponent<ItemContainer>() is not { } hostCont || !hostCont.CanBeContained(incomingItem))
            {
                return false;
            }

            if (info.CurrentItemCount >= info.MaxItemCount)
            {
                return false;
            }

            float incomingPct = incomingItem.MaxCondition <= 0f
                ? 100f
                : Math.Clamp(incomingItem.ConditionPercentage, 0f, 100f);
            return Math.Abs(incomingPct - info.ConditionPercentage) <= 1.5f;
        }

        public static bool TryDepositItem(in XeConditionStorageInfo info, Item incomingItem)
        {
            if (!CanAcceptDeposit(info, incomingItem))
            {
                return false;
            }

            if (!TryInspectComponent(info.IoItem, info.Component, out var liveInfo) ||
                !liveInfo.IsValid ||
                liveInfo.Key != info.Key ||
                liveInfo.CurrentItemCount >= liveInfo.MaxItemCount ||
                !CanAcceptDeposit(liveInfo, incomingItem))
            {
                return false;
            }

            if (!TryReadComponentState(info.Component, out _, out int maxCount, out int liveCount, out _, out _, out _))
            {
                return false;
            }

            if (liveCount >= maxCount)
            {
                return false;
            }

            // 1. Prefer putting directly into slotIndex only after CanBePutInSlot passes,
            // so vanilla Inventory.TryPutItem never flashes the slot border red on rejection.
            if (ResolveTargetInventoryForSlot(info.IoItem, info.SlotIndex) is { } ioInv &&
                ioInv.CanBePutInSlot(incomingItem, info.SlotIndex) &&
                ioInv.TryPutItem(incomingItem, info.SlotIndex, allowSwapping: false, allowCombine: true, user: null, createNetworkEvent: true))
            {
                return true;
            }

            // 2. Slot already holds its preserve count: absorb overflow straight into currentItemCount and remove physical entity.
            if (Entity.Spawner == null)
            {
                return false;
            }

            var sourceInv = incomingItem.ParentInventory;
            if (Entity.Spawner == null || !TrySetComponentCount(info.Component, liveCount + 1))
            {
                return false;
            }

            sourceInv?.RemoveItem(incomingItem);
            if (Authority.IsMultiplayerServer && sourceInv != null)
            {
                sourceInv.CreateNetworkEvent();
            }
            Entity.Spawner.AddItemToRemoveQueue(incomingItem);
            return true;
        }

        public static int TryConsumeOverflow(in XeConditionStorageInfo info, int requestedCount)
        {
            if (!info.IsValid || requestedCount <= 0)
            {
                return 0;
            }

            if (!TryReadComponentState(info.Component, out _, out _, out int liveCount, out _, out _, out _))
            {
                return 0;
            }

            if (liveCount <= 0)
            {
                return 0;
            }

            int take = Math.Min(requestedCount, liveCount);
            if (!TrySetComponentCount(info.Component, liveCount - take))
            {
                return 0;
            }

            return take;
        }
    }
}
