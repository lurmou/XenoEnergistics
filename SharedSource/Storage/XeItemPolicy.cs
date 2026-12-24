using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Compat;
using XenoEnergistics.Core;

namespace XenoEnergistics.Storage
{
    /// <summary>
    /// Single source of truth for item/container safety policies (diving suits &amp; lockers,
    /// protected quick-deposit items, prefab slot profiles).
    /// </summary>
    public static class XeItemPolicy
    {
        private static readonly Identifier IdCardTag = new("idcard");
        private static readonly Identifier XeLinkerTag = new("xe_linker");
        private static readonly Identifier CellTag = new("xe_storage_cell");
        private static readonly Identifier WirelessTerminalTag = new("xe_wireless_terminal");

        private static readonly Dictionary<Identifier, (bool AllowsAny, bool IsDivingSuit)> PrefabSlotProfileCache = new();
        private static bool _resetRegistered;

        private static void EnsureResetRegistered()
        {
            if (_resetRegistered) { return; }
            _resetRegistered = true;
            XeSessionLifecycle.RegisterRoundReset("XeItemPolicy", ClearCaches);
        }

        public static void ClearCaches()
        {
            PrefabSlotProfileCache.Clear();
        }

        public static (bool AllowsAny, bool IsDivingSuit) GetPrefabSlotProfile(ItemPrefab? prefab)
        {
            if (prefab == null) { return (true, false); }
            EnsureResetRegistered();
            if (PrefabSlotProfileCache.TryGetValue(prefab.Identifier, out var cached))
            {
                return cached;
            }

            bool allowsAny = false;
            bool hasOuterClothes = false;

            if (prefab.ConfigElement != null)
            {
                foreach (var elem in prefab.ConfigElement.Elements())
                {
                    string slotsStr = elem.GetAttributeString("slots", string.Empty);
                    if (string.IsNullOrWhiteSpace(slotsStr)) { continue; }

                    var parts = slotsStr.Split(new[] { ',', '+', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    for (int i = 0; i < parts.Length; i++)
                    {
                        if (string.Equals(parts[i], "Any", StringComparison.OrdinalIgnoreCase))
                        {
                            allowsAny = true;
                        }
                        else if (string.Equals(parts[i], "OuterClothes", StringComparison.OrdinalIgnoreCase))
                        {
                            hasOuterClothes = true;
                        }
                    }
                }
            }

            bool isDivingSuit = hasOuterClothes &&
                !allowsAny &&
                (prefab.Tags.Contains("deepdiving") ||
                 prefab.Tags.Contains("heavydivinggear") ||
                 prefab.Tags.Contains("exosuit") ||
                 prefab.Tags.Contains("diving"));

            var profile = (allowsAny, isDivingSuit);
            PrefabSlotProfileCache[prefab.Identifier] = profile;
            return profile;
        }

        public static bool IsDivingSuitItem(Item? item)
        {
            if (item == null || item.Removed || item.Prefab == null) { return false; }
            return GetPrefabSlotProfile(item.Prefab).IsDivingSuit;
        }

        public static bool IsDivingSuitLocker(Item? item)
        {
            if (item == null || item.Removed || item.Prefab == null) { return false; }
            var cur = item.Prefab;
            for (int depth = 0; cur != null && depth < 8; depth++)
            {
                string id = cur.Identifier.Value;
                if (id.IndexOf("divingsuit", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    id.Equals("divinggear", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
                if (cur.VariantOf.IsEmpty || !ItemPrefab.Prefabs.TryGet(cur.VariantOf, out var parent) || ReferenceEquals(parent, cur))
                {
                    break;
                }
                cur = parent;
            }

            foreach (var tag in item.GetTags())
            {
                if (tag.IsEmpty) { continue; }
                string t = tag.Value;
                if (t.Equals("divingsuitlocker", StringComparison.OrdinalIgnoreCase) ||
                    t.Equals("divinggear", StringComparison.OrdinalIgnoreCase) ||
                    t.Equals("divingsuit", StringComparison.OrdinalIgnoreCase) ||
                    t.Equals("divingsuitcontainer", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        public static bool IsWorldEntityInteractable(Item? item)
        {
            return item != null && !item.Removed && !item.IsInRemoveQueue && item.IsPlayerTeamInteractable && !item.IsHidden;
        }

        public static bool IsProtectedQuickDepositItem(Item? item)
        {
            if (item == null || item.Removed) { return true; }
            return item.GetComponent<IdCard>() != null ||
                   item.GetComponent<XeLinkerComponent>() != null ||
                   item.GetComponent<XeStorageCellComponent>() != null ||
                   item.GetComponent<XeTerminalComponent>() != null ||
                   item.HasTag(IdCardTag) ||
                   item.HasTag(XeLinkerTag) ||
                   item.HasTag(CellTag) ||
                   item.HasTag(WirelessTerminalTag) ||
                   XeVaultSerializer.IsExternalVirtualStorageItem(item);
        }
    }
}
