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
    /// Keeps IO box entities intact in-place while allowing XE networks to read, deposit into, and extract/craft from them.
    /// </summary>
    public static class XeConditionStorageBridge
    {
        private sealed class MemberAccessors
        {
            public readonly PropertyInfo? SlotIndexProp;
            public readonly PropertyInfo? MaxItemCountProp;
            public readonly PropertyInfo? CurrentItemCountProp;
            public readonly PropertyInfo? ItemIdentifierProp;
            public readonly PropertyInfo? QualityStackedProp;
            public readonly PropertyInfo? ConditionStackedProp;
            public readonly FieldInfo? ItemTypeField;
            public readonly FieldInfo? FlagRemoveNoSpawnField;
#if SERVER
            public readonly MethodInfo? CreateServerEventMethod;
#endif
            public readonly bool HasRequiredMembers;

            public MemberAccessors(Type type)
            {
                const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                SlotIndexProp = type.GetProperty("slotIndex", flags);
                MaxItemCountProp = type.GetProperty("maxItemCount", flags);
                CurrentItemCountProp = type.GetProperty("currentItemCount", flags);
                ItemIdentifierProp = type.GetProperty("ItemIdentifier", flags);
                QualityStackedProp = type.GetProperty("QualityStacked", flags);
                ConditionStackedProp = type.GetProperty("ConditionStacked", flags);
                ItemTypeField = type.GetField("itemType", flags);
                FlagRemoveNoSpawnField = type.GetField("flag_remove_no_spawn", flags);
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
                    SlotIndexProp != null &&
                    MaxItemCountProp != null &&
                    CurrentItemCountProp != null &&
                    CurrentItemCountProp.CanRead &&
                    CurrentItemCountProp.CanWrite;
            }
        }

        private static readonly Identifier ConditionStorageCompName = new("ConditionStorage");
        private static readonly Dictionary<Type, MemberAccessors> AccessorCache = new();
        private static readonly object CacheLock = new();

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
                    if (comp != null && string.Equals(comp.GetType().Name, ConditionStorageCompName.Value, StringComparison.Ordinal))
                    {
                        return comp;
                    }
                }
            }

            return null;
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
                slotIndex = Convert.ToInt32(acc.SlotIndexProp!.GetValue(comp));
                maxItemCount = Math.Max(0, Convert.ToInt32(acc.MaxItemCountProp!.GetValue(comp)));
                currentItemCount = Math.Max(0, Convert.ToInt32(acc.CurrentItemCountProp!.GetValue(comp)));

                if (acc.ItemIdentifierProp?.GetValue(comp) is Identifier idVal)
                {
                    itemIdentifier = idVal;
                }
                else if (acc.ItemIdentifierProp?.GetValue(comp) is string strId && !string.IsNullOrWhiteSpace(strId))
                {
                    itemIdentifier = new Identifier(strId);
                }
                else if (acc.ItemTypeField?.GetValue(comp) is ItemPrefab prefabVal)
                {
                    itemIdentifier = prefabVal.Identifier;
                }

                if (acc.QualityStackedProp != null)
                {
                    quality = Math.Max(0, Convert.ToInt32(acc.QualityStackedProp.GetValue(comp)));
                }

                if (acc.ConditionStackedProp != null &&
                    acc.ConditionStackedProp.GetValue(comp) is float condFloat)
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
                int maxCount = Math.Max(0, Convert.ToInt32(acc.MaxItemCountProp!.GetValue(comp)));
                int clamped = Math.Clamp(newCount, 0, maxCount);
                acc.CurrentItemCountProp!.SetValue(comp, clamped);
#if SERVER
                if (GameMain.NetworkMember is { IsServer: true } &&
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
#endif
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool TryInspect(Item? ioItem, out XeConditionStorageInfo info)
        {
            info = default;
            var comp = FindConditionStorageComponent(ioItem);
            if (ioItem == null || comp == null)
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
            if (prefab == null &&
                ioItem.OwnInventory is { } ownInv &&
                slotIndex >= 0 &&
                slotIndex < ownInv.Capacity)
            {
                foreach (var slotItem in ownInv.GetItemsAt(slotIndex))
                {
                    if (slotItem == null || slotItem.Removed) { continue; }
                    prefab = slotItem.Prefab;
                    quality = slotItem.Quality;
                    condStacked = slotItem.Condition;
                    break;
                }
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

        public static bool CanAcceptDeposit(in XeConditionStorageInfo info, Item? incomingItem)
        {
            if (!info.IsValid || info.ItemPrefab == null || incomingItem == null || incomingItem.Removed)
            {
                return false;
            }

            if (ReferenceEquals(info.IoItem, incomingItem) || info.IoItem.ID == incomingItem.ID)
            {
                return false;
            }

            if (XeVaultSerializer.IsExternalVirtualStorageItem(incomingItem) ||
                XeVaultSerializer.RequiresVaultStorage(incomingItem))
            {
                return false;
            }

            if (incomingItem.Prefab.Identifier != info.Key.Identifier ||
                incomingItem.Quality != info.Key.Quality)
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

            if (!TryReadComponentState(info.Component, out _, out int maxCount, out int liveCount, out _, out _, out _))
            {
                return false;
            }

            if (liveCount >= maxCount)
            {
                return false;
            }

            // 1. Prefer putting directly into slotIndex so Item IO Framework's PutItemPatch handles preserve-count & MP sync natively.
            if (info.IoItem.OwnInventory is { } ioInv &&
                info.SlotIndex >= 0 &&
                info.SlotIndex < ioInv.Capacity)
            {
                if (ioInv.TryPutItem(incomingItem, info.SlotIndex, allowSwapping: false, allowCombine: true, user: null, createNetworkEvent: true))
                {
                    return true;
                }
            }

            // 2. Slot already holds its preserve count: absorb overflow straight into currentItemCount and remove physical entity.
            if (Entity.Spawner == null)
            {
                return false;
            }

            var sourceInv = incomingItem.ParentInventory;
            if (!TrySetComponentCount(info.Component, liveCount + 1))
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
