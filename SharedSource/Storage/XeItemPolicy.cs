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
        private static readonly Identifier DontTakeTag = XeTags.DontTakeItems;
        private static readonly Identifier IdCardTag = XeTags.IdCard;
        private static readonly Identifier XeLinkerTag = XeTags.XeLinker;
        private static readonly Identifier CellTag = XeTags.XeStorageCell;
        private static readonly Identifier WirelessTerminalTag = XeTags.XeWirelessTerminal;

        private static readonly HashSet<Identifier> DepletableSupplyTags = new()
        {
            new("oxygensource"),
            new("refillableoxygensource"),
            new("weldingfuel"),
            new("weldingtoolfuel"),
            new("reactorfuel"),
            new("mobilebattery"),
            new("rechargeablegloop"),
            new("ammobox"),
            new("magazine"),
            new("munition"),
            new("coilgunammo"),
            new("chaingunammo"),
            new("pulselaserammo"),
            new("flakcannonammo"),
            new("depthchargeammo"),
            new("railgunammo"),
            new("medical"),
            new("chem"),
            new("flare"),
            new("extinguisher"),
            new("consumable"),
            new("fuel"),
            new("batterycell"),
            new("xe_energy_cell")
        };

        public static bool IsDepletableSupplyPrefab(ItemPrefab? prefab)
        {
            if (prefab == null) { return false; }
            if (prefab.Category.HasFlag(MapEntityCategory.Medical)) { return true; }
            foreach (var tag in prefab.Tags)
            {
                if (DepletableSupplyTags.Contains(tag))
                {
                    return true;
                }
            }
            return false;
        }

        private static readonly Dictionary<Identifier, (bool AllowsAny, bool IsDivingSuit)> PrefabSlotProfileCache = new();
        private static readonly Dictionary<Identifier, InvSlotType[]> PrefabAllowedSlotsCache = new();

        private static void EnsureResetRegistered()
        {
            XeSessionLifecycle.RegisterRoundReset("XeItemPolicy", ClearCaches);
        }

        public static void ClearCaches()
        {
            PrefabSlotProfileCache.Clear();
            PrefabAllowedSlotsCache.Clear();
        }

        public static InvSlotType[] ParseAllowedSlotCombinations(string? slotsAttr)
        {
            if (string.IsNullOrWhiteSpace(slotsAttr))
            {
                return Array.Empty<InvSlotType>();
            }

            var combos = new List<InvSlotType>();
            var parts = slotsAttr.Split(',', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i].Trim();
                if (part.Length == 0) { continue; }
                InvSlotType combined = InvSlotType.None;
                var tokens = part.Split(new[] { '+', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                for (int t = 0; t < tokens.Length; t++)
                {
                    string tok = tokens[t].Trim();
                    if (tok.Length == 0) { continue; }
                    if (string.Equals(tok, "bothhands", StringComparison.OrdinalIgnoreCase))
                    {
                        combined |= InvSlotType.LeftHand | InvSlotType.RightHand;
                    }
                    else if (Enum.TryParse<InvSlotType>(tok, ignoreCase: true, out var st) && st != InvSlotType.None)
                    {
                        combined |= st;
                    }
                }
                if (combined != InvSlotType.None && !combos.Contains(combined))
                {
                    combos.Add(combined);
                }
            }
            return combos.Count > 0 ? combos.ToArray() : Array.Empty<InvSlotType>();
        }

        public static InvSlotType[] GetPrefabAllowedSlots(ItemPrefab? prefab)
        {
            if (prefab == null) { return new[] { InvSlotType.Any }; }
            EnsureResetRegistered();
            if (PrefabAllowedSlotsCache.TryGetValue(prefab.Identifier, out var cached))
            {
                return cached;
            }

            var list = new List<InvSlotType>();
            if (prefab.ConfigElement != null)
            {
                foreach (var elem in prefab.ConfigElement.Elements())
                {
                    string slotsStr = elem.GetAttributeString("slots", string.Empty);
                    if (string.IsNullOrWhiteSpace(slotsStr)) { continue; }
                    var parsed = ParseAllowedSlotCombinations(slotsStr);
                    for (int i = 0; i < parsed.Length; i++)
                    {
                        if (!list.Contains(parsed[i]))
                        {
                            list.Add(parsed[i]);
                        }
                    }
                }
            }

            var result = list.Count > 0 ? list.ToArray() : new[] { InvSlotType.Any };
            PrefabAllowedSlotsCache[prefab.Identifier] = result;
            return result;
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

        /// <summary>
        /// Single source of truth for whether an automated storage/bus/refill/deconstruct path may move or consume a physical item.
        /// Keeps donttakeitems, external virtual storage, mission protection, pending virtual removals, and AI locks consistent everywhere.
        /// </summary>
        public static bool CanMoveAutomatedItem(
            Item? item,
            IReadOnlySet<ushort>? pendingVirtualRemoveIds = null,
            bool respectAiLock = true,
            bool allowExternalStorage = false,
            Func<Item, bool>? isKeyAiLocked = null)
        {
            if (item == null || item.Removed || item.IsInRemoveQueue || item.Prefab == null) { return false; }
            if (item.HasTag(DontTakeTag)) { return false; }
            if (!allowExternalStorage && XeExternalStorageRegistry.IsExternalStorageItem(item)) { return false; }
            if (pendingVirtualRemoveIds != null && pendingVirtualRemoveIds.Contains(item.ID)) { return false; }
            if (XeMissionBridge.IsProtectedMissionItem(item)) { return false; }
            if (respectAiLock)
            {
                if (item.OrderedToBeIgnored || item.HasTag(Tags.IgnoredByAI)) { return false; }
                if (isKeyAiLocked != null && isKeyAiLocked(item)) { return false; }
            }
            return true;
        }

        public static bool CanAccessContainer(Barotrauma.Items.Components.ItemContainer? cont, Character? actor)
        {
            if (cont == null || cont.Inventory == null) { return false; }
            if (cont.Inventory.Locked) { return false; }
            if (!XeDebugMode.Enabled && actor != null && !cont.HasRequiredItems(actor, addMessage: false)) { return false; }
            return true;
        }

        public struct ProvenanceAccumulator
        {
            public bool StolenDuringRound;
            public bool AllowStealing;
            public bool SpawnedInNonPlayerOutpost;
            public bool AllowSellingIfSpawnedInCurrentOutpost;
            public string? OriginalLocationSeed;

            public static ProvenanceAccumulator Create() => new() { AllowStealing = true };

            public void Include(Item? candidate)
            {
                if (candidate == null) { return; }
                StolenDuringRound |= candidate.StolenDuringRound;
                if (!candidate.AllowStealing) { AllowStealing = false; }
                if (candidate.SpawnedInNonPlayerOutpostOrSubmarine) { SpawnedInNonPlayerOutpost = true; }
                if (candidate.AllowSellingIfSpawnedInCurrentOutpost) { AllowSellingIfSpawnedInCurrentOutpost = true; }
                if (string.IsNullOrEmpty(OriginalLocationSeed) && !string.IsNullOrEmpty(candidate.OriginalLocationSeed))
                {
                    OriginalLocationSeed = candidate.OriginalLocationSeed;
                }
            }

            public readonly void ApplyTo(Item? dest)
            {
                if (dest == null || dest.Removed) { return; }
                dest.StolenDuringRound = StolenDuringRound;
                dest.AllowStealing = AllowStealing;
                dest.SpawnedInNonPlayerOutpostOrSubmarine = SpawnedInNonPlayerOutpost;
                dest.AllowSellingIfSpawnedInCurrentOutpost = AllowSellingIfSpawnedInCurrentOutpost;
                if (!string.IsNullOrEmpty(OriginalLocationSeed))
                {
                    dest.OriginalLocationSeed = OriginalLocationSeed;
                }
            }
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

        /// <summary>
        /// Single source of truth for recursive nested-item protection (used by Floor Collector,
        /// AI Cleanup, and container movers). Fail-closed at <paramref name="maxDepth"/>.
        /// </summary>
        public static bool ContainsProtectedNestedItem(Item? root, int maxDepth = 4, int depth = 0)
        {
            if (depth >= maxDepth) { return true; }
            if (root?.OwnInventory == null || root.OwnInventory.IsEmpty()) { return false; }
            using var childrenSnap = XeInventorySnapshot.SnapshotAll(root.OwnInventory);
            for (int i = 0; i < childrenSnap.Count; i++)
            {
                var child = childrenSnap[i];
                if (child == null || child.Removed || child.IsInRemoveQueue) { continue; }
                if (child.HasTag(XeTags.DontTakeItems) ||
                    child.OrderedToBeIgnored ||
                    child.HasTag(XeTags.IgnoredByAI) ||
                    XeVaultSerializer.HasRestrictedOriginOrStealingFlags(child) ||
                    IsProtectedQuickDepositItem(child) ||
                    XeMissionBridge.IsProtectedMissionItem(child) ||
                    HomeAndHarborCompat.IsTrackedColonyResourceItem(child) ||
                    XeExternalStorageRegistry.IsExternalStorageItem(child) ||
                    child.GetComponent<XeEnergyCellComponent>() != null ||
                    child.GetComponent<XeRelocatorComponent>() != null ||
                    child.GetComponent<XePackedFixtureComponent>() != null)
                {
                    return true;
                }
                if (child.OwnInventory != null && ContainsProtectedNestedItem(child, maxDepth, depth + 1))
                {
                    return true;
                }
            }
            return false;
        }
    }
}
