using System;
using System.Collections.Generic;
using System.Globalization;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;

namespace XenoEnergistics.Storage
{
    /// <summary>
    /// Computes deterministic stateful variant keys and ammo/fill telemetry for weapons, tools,
    /// diving suits, ID cards, packed fixtures, and non-empty containers so items with different
    /// loaded payloads occupy separate terminal grid slots while identical states still merge.
    /// Ordinary bulk/unloaded items return an empty VariantKey with zero allocation.
    /// </summary>
    public readonly struct XePayloadSummaryEntry
    {
        public readonly Identifier ItemId;
        public readonly int Count;
        public readonly int AvgConditionPct;

        public XePayloadSummaryEntry(Identifier itemId, int count, int avgConditionPct)
        {
            ItemId = itemId;
            Count = count;
            AvgConditionPct = avgConditionPct;
        }
    }

    public readonly struct XeItemVariantInfo
    {
        public string VariantKey { get; init; }
        public Identifier VariantItemId { get; init; }
        public int AmmoCount { get; init; }
        public int AmmoCapacity { get; init; }
        public float AmmoFillPct { get; init; }
        public string PayloadSummary { get; init; }

        public static XeItemVariantInfo Empty => new()
        {
            VariantKey = string.Empty,
            VariantItemId = Identifier.Empty,
            AmmoCount = -1,
            AmmoCapacity = 0,
            AmmoFillPct = -1f,
            PayloadSummary = string.Empty
        };

        public bool HasVariant => !string.IsNullOrEmpty(VariantKey);
        public bool HasAmmoTelemetry => AmmoCapacity > 0 || AmmoFillPct >= 0f;
    }

    public static class XeItemVariantHelper
    {
        private static readonly Dictionary<Identifier, bool> HiddenSyntheticPrefabCache = new();
        private static readonly object HiddenSyntheticCacheLock = new();

        public static void ClearStaticCaches()
        {
            lock (HiddenSyntheticCacheLock)
            {
                HiddenSyntheticPrefabCache.Clear();
            }
        }

        /// <summary>
        /// Pure XML check for Barotrauma's hidden engine-managed internal ammo/projectile chambers
        /// (e.g. fuel rods spawning hidden nucleargunbolt, magazines spawning smground/hmground,
        /// turret ammo boxes spawning coilgunbolt). Distinguishes them from player-editable hidden
        /// containers like circuit boxes which do not set removecontaineditemsondeconstruct or
        /// ShowConditionInContainedStateIndicator.
        /// </summary>
        public static bool IsHiddenSyntheticContainerXml(XElement? itemConfigElement)
        {
            if (itemConfigElement == null) { return false; }

            bool sawContainer = false;
            foreach (var child in itemConfigElement.Elements())
            {
                if (!child.Name.LocalName.Equals("ItemContainer", StringComparison.OrdinalIgnoreCase)) { continue; }
                sawContainer = true;

                bool drawInventory = ReadBoolAttribute(child, "drawinventory", defaultValue: true);
                bool removeOnDecon = ReadBoolAttribute(child, "removecontaineditemsondeconstruct", defaultValue: false);
                bool showCondInIndicator = ReadBoolAttribute(child, "showconditionincontainedstateindicator", defaultValue: false);
                bool hasSpawnWithId = HasNonEmptyAttribute(child, "spawnwithid");

                if (drawInventory || (!removeOnDecon && !showCondInIndicator && !hasSpawnWithId))
                {
                    return false;
                }
            }

            return sawContainer;
        }

        private static bool HasNonEmptyAttribute(XElement element, string name)
        {
            foreach (var attr in element.Attributes())
            {
                if (attr.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    return !string.IsNullOrWhiteSpace(attr.Value);
                }
            }
            return false;
        }

        public static bool IsHiddenSyntheticContainerPrefab(Identifier prefabId)
        {
            if (prefabId.IsEmpty) { return false; }
            lock (HiddenSyntheticCacheLock)
            {
                if (HiddenSyntheticPrefabCache.TryGetValue(prefabId, out bool cached))
                {
                    return cached;
                }
            }

            if (!ItemPrefab.Prefabs.TryGet(prefabId, out var prefab) || prefab?.ConfigElement == null)
            {
                return false;
            }

            bool isHidden = IsHiddenSyntheticContainerXml(prefab.ConfigElement);
            lock (HiddenSyntheticCacheLock)
            {
                HiddenSyntheticPrefabCache[prefabId] = isHidden;
            }
            return isHidden;
        }

        public static bool IsHiddenSyntheticContainer(Item? item)
        {
            if (item == null || item.Removed || item.Prefab == null) { return false; }
            if (IsHiddenSyntheticContainerPrefab(item.Prefab.Identifier)) { return true; }
            return item.Prefab.ConfigElement != null && IsHiddenSyntheticContainerXml(item.Prefab.ConfigElement);
        }

        private static bool ReadBoolAttribute(XElement element, string name, bool defaultValue)
        {
            foreach (var attr in element.Attributes())
            {
                if (attr.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    if (bool.TryParse(attr.Value?.Trim(), out bool parsed))
                    {
                        return parsed;
                    }
                    break;
                }
            }
            return defaultValue;
        }

        public static string NormalizeVariantKey(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) { return string.Empty; }
            string trimmed = raw.Trim();
            if (trimmed.IndexOfAny(new[] { '|', ';', '\r', '\n' }) >= 0)
            {
                trimmed = trimmed.Replace('|', '_').Replace(';', '_').Replace('\r', ' ').Replace('\n', ' ').Trim();
            }
            return trimmed.Length > 96 ? trimmed.Substring(0, 96) : trimmed;
        }

        public static XeItemKey BuildItemKey(Item item, out XeItemVariantInfo variantInfo)
        {
            variantInfo = InspectItem(item);
            return new XeItemKey(item.Prefab.Identifier, item.Quality, variantInfo.VariantKey);
        }

        public static XeItemVariantInfo InspectItem(Item? item)
        {
            if (item == null || item.Removed || item.Prefab == null)
            {
                return XeItemVariantInfo.Empty;
            }

            var baseInfo = InspectItemCore(item);
            bool isIllicit = XeVaultSerializer.HasStolenDisplayBadge(item);
            return ApplyIllicitVariant(baseInfo, isIllicit);
        }

        private static XeItemVariantInfo InspectItemCore(Item item)
        {

            if (item.GetComponent<IdCard>() is { } idCard)
            {
                string owner = NormalizeVariantKey(idCard.OwnerName);
                if (!string.IsNullOrEmpty(owner))
                {
                    return new XeItemVariantInfo
                    {
                        VariantKey = "id:" + owner,
                        VariantItemId = Identifier.Empty,
                        AmmoCount = -1,
                        AmmoCapacity = 0,
                        AmmoFillPct = -1f
                    };
                }
                return XeItemVariantInfo.Empty;
            }

            if (item.GetComponent<XePackedFixtureComponent>() is { } packed && !string.IsNullOrWhiteSpace(packed.TargetPrefabId))
            {
                string packedId = NormalizeVariantKey(packed.TargetPrefabId);
                return new XeItemVariantInfo
                {
                    VariantKey = "fix:" + packedId,
                    VariantItemId = packedId.ToIdentifier(),
                    AmmoCount = -1,
                    AmmoCapacity = 0,
                    AmmoFillPct = -1f
                };
            }

            var ownInv = item.OwnInventory;
            if (ownInv == null || ownInv.IsEmpty())
            {
                return XeItemVariantInfo.Empty;
            }

            // Fuel rods, magazines, and turret ammo boxes contain hidden engine-spawned projectiles
            // (e.g. fuelrod -> nucleargunbolt, smgmagazine -> smground). Never expose them as containers.
            if (IsHiddenSyntheticContainer(item))
            {
                return XeItemVariantInfo.Empty;
            }

            using var directChildrenLease = XeInventorySnapshot.SnapshotAll(ownInv);
            var directChildren = new List<Item>(directChildrenLease.Count);
            for (int di = 0; di < directChildrenLease.Count; di++)
            {
                var child = directChildrenLease[di];
                if (!child.Removed && child.Prefab != null)
                {
                    directChildren.Add(child);
                }
            }
            if (directChildren.Count == 0)
            {
                return XeItemVariantInfo.Empty;
            }

            bool isGearOrWeapon =
                item.GetComponent<RangedWeapon>() != null ||
                item.GetComponent<RepairTool>() != null ||
                item.GetComponentByName("MeleeWeapon".ToIdentifier()) != null ||
                item.GetComponent<Wearable>() != null ||
                item.GetComponent<LightComponent>() != null ||
                item.GetComponentByName("Sprayer".ToIdentifier()) != null ||
                item.HasTag("weapon".ToIdentifier()) ||
                item.HasTag("tool".ToIdentifier()) ||
                item.HasTag("diving".ToIdentifier());

            var container = item.GetComponent<ItemContainer>();
            int totalItemCap = ComputeTotalItemCapacity(container, ownInv);

            // Magazine-fed weapon (e.g. SMG / Assault Rifle holding a single magazine/clip that itself has an OwnInventory or condition)
            if (isGearOrWeapon && directChildren.Count == 1)
            {
                var single = directChildren[0];
                var singleId = single.Prefab.Identifier;
                var magInv = single.OwnInventory;
                var magCont = single.GetComponent<ItemContainer>();
                bool singleIsHiddenSynthetic = IsHiddenSyntheticContainer(single);

                if (!singleIsHiddenSynthetic && magInv != null && magCont != null && ComputeTotalItemCapacity(magCont, magInv) > 0)
                {
                    int magCap = ComputeTotalItemCapacity(magCont, magInv);
                    int magCount = 0;
                    using var magSnap = XeInventorySnapshot.SnapshotAll(magInv);
                    for (int bi = 0; bi < magSnap.Count; bi++)
                    {
                        if (!magSnap[bi].Removed) { magCount++; }
                    }
                    float fillPct = Math.Clamp(magCount / (float)Math.Max(1, magCap), 0f, 1f);
                    string vKey = magCount <= 0
                        ? $"load:{singleId.Value}:empty"
                        : $"load:{singleId.Value}";
                    return new XeItemVariantInfo
                    {
                        VariantKey = NormalizeVariantKey(vKey),
                        VariantItemId = singleId,
                        AmmoCount = magCount,
                        AmmoCapacity = magCap,
                        AmmoFillPct = fillPct,
                        PayloadSummary = BuildMagazinePayloadSummary(singleId.Value, magInv, fillPct)
                    };
                }

                // Single fuel tank / oxygen tank / battery / condition-based magazine (smgmagazine, hmgmagazine, fuelrod, etc.)
                bool singleSlotTankOrCell =
                    singleIsHiddenSynthetic ||
                    (totalItemCap <= 1 &&
                     single.MaxCondition > 0f &&
                     (single.HasTag("oxygensource".ToIdentifier()) ||
                      single.HasTag("weldingfuel".ToIdentifier()) ||
                      single.HasTag("mobilebattery".ToIdentifier()) ||
                      single.HasTag("reactorfuel".ToIdentifier()) ||
                      single.HasTag("ammobox".ToIdentifier()) ||
                      single.HasTag("flamerammo".ToIdentifier()) ||
                      single.HasTag("smgammo".ToIdentifier()) ||
                      single.HasTag("assaultrifleammo".ToIdentifier()) ||
                      single.HasTag("hmgammo".ToIdentifier()) ||
                      single.HasTag("coilgunammo".ToIdentifier()) ||
                      single.Prefab.MaxStackSize <= 1));

                if (singleSlotTankOrCell && !IsDiscreteSingleShotRound(single))
                {
                    float pct = Math.Clamp(single.ConditionPercentage / 100f, 0f, 1f);
                    string vKey = single.ConditionPercentage <= 0.5f
                        ? $"load:{singleId.Value}:empty"
                        : $"load:{singleId.Value}";
                    return new XeItemVariantInfo
                    {
                        VariantKey = NormalizeVariantKey(vKey),
                        VariantItemId = singleId,
                        AmmoCount = -1,
                        AmmoCapacity = 0,
                        AmmoFillPct = pct,
                        PayloadSummary = BuildPayloadSummaryFromItems(directChildren)
                    };
                }
            }

            // Direct-loaded weapons (shotgun, revolver, harpoon gun, stun gun, grenade launcher, handcannon, etc.)
            // OR multi-slot equipment/containers
            var distinctIds = new List<string>(directChildren.Count);
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < directChildren.Count; i++)
            {
                string cid = directChildren[i].Prefab.Identifier.Value;
                if (seenIds.Add(cid))
                {
                    distinctIds.Add(cid);
                }
            }
            distinctIds.Sort(StringComparer.OrdinalIgnoreCase);

            Identifier primaryChildId = directChildren[0].Prefab.Identifier;
            int cap = Math.Max(directChildren.Count, totalItemCap);

            string payloadSummary = BuildPayloadSummaryFromItems(directChildren);
            if (isGearOrWeapon)
            {
                string vKey = distinctIds.Count == 1
                    ? $"load:{distinctIds[0]}"
                    : $"load:{string.Join("+", distinctIds.GetRange(0, Math.Min(3, distinctIds.Count)))}";
                return new XeItemVariantInfo
                {
                    VariantKey = NormalizeVariantKey(vKey),
                    VariantItemId = primaryChildId,
                    AmmoCount = directChildren.Count,
                    AmmoCapacity = cap,
                    AmmoFillPct = Math.Clamp(directChildren.Count / (float)Math.Max(1, cap), 0f, 1f),
                    PayloadSummary = payloadSummary
                };
            }

            // Non-empty crate / toolbox / medkit / bag: measure occupied slots vs slot capacity
            // (never multiply by vanilla's uncapped 64 stack size, which made 1-item crates look like 1/768).
            int occupiedSlots = 0;
            for (int s = 0; s < ownInv.Capacity; s++)
            {
                if (ownInv.GetItemAt(s) != null) { occupiedSlots++; }
            }
            int slotCap = Math.Max(occupiedSlots, ownInv.Capacity);
            string packKey = distinctIds.Count == 1
                ? $"pack:{distinctIds[0]}"
                : "pack:mixed";
            return new XeItemVariantInfo
            {
                VariantKey = NormalizeVariantKey(packKey),
                VariantItemId = distinctIds.Count == 1 ? primaryChildId : Identifier.Empty,
                AmmoCount = occupiedSlots,
                AmmoCapacity = slotCap,
                AmmoFillPct = Math.Clamp(occupiedSlots / (float)Math.Max(1, slotCap), 0f, 1f),
                PayloadSummary = payloadSummary
            };
        }

        /// <summary>
        /// Pure helper used by Vault XML deserialization (and unit tests) to reconstruct VariantKey and
        /// ammo telemetry from a captured <see cref="XeVaultSerializer"/> XML node without spawning entities.
        /// </summary>
        public static XeItemVariantInfo InspectVaultXml(
            XElement? rootVaultNode,
            Identifier rootIdentifier,
            string? currentLevelSeed = null,
            bool isLoadedTeam1Outpost = false)
        {
            if (rootVaultNode == null)
            {
                return XeItemVariantInfo.Empty;
            }

            var baseInfo = InspectVaultXmlCore(rootVaultNode, rootIdentifier);
            bool isIllicit = XeVaultSerializer.IsVaultNodeStolenDisplay(rootVaultNode, currentLevelSeed, isLoadedTeam1Outpost);
            return ApplyIllicitVariant(baseInfo, isIllicit);
        }

        public enum XeVariantKind : byte
        {
            None = 0,
            Owner = 1,
            Fixture = 2,
            Load = 3,
            Pack = 4,
            Unknown = 5
        }

        public readonly struct XeParsedVariantKey
        {
            public XeVariantKind Kind { get; init; }
            public string Body { get; init; }
            public bool IsEmptyLoad { get; init; }
            public bool IsMixed { get; init; }
            public bool IsIllicit { get; init; }
            public string[] Parts { get; init; }
        }

        public static XeParsedVariantKey ParseVariantKey(string? rawVariantKey)
        {
            if (string.IsNullOrWhiteSpace(rawVariantKey))
            {
                return new XeParsedVariantKey { Kind = XeVariantKind.None, Body = string.Empty, Parts = Array.Empty<string>() };
            }

            string vk = rawVariantKey.Trim();
            bool isIllicit = false;
            if (string.Equals(vk, "steal:illicit", StringComparison.OrdinalIgnoreCase))
            {
                return new XeParsedVariantKey { Kind = XeVariantKind.None, Body = string.Empty, IsIllicit = true, Parts = Array.Empty<string>() };
            }
            if (vk.EndsWith("+illicit", StringComparison.OrdinalIgnoreCase))
            {
                isIllicit = true;
                vk = vk.Substring(0, vk.Length - "+illicit".Length);
            }

            if (string.IsNullOrEmpty(vk))
            {
                return new XeParsedVariantKey { Kind = XeVariantKind.None, Body = string.Empty, IsIllicit = isIllicit, Parts = Array.Empty<string>() };
            }

            if (vk.StartsWith("id:", StringComparison.Ordinal))
            {
                string body = vk.Substring(3);
                return new XeParsedVariantKey { Kind = XeVariantKind.Owner, Body = body, IsIllicit = isIllicit, Parts = Array.Empty<string>() };
            }

            if (vk.StartsWith("fix:", StringComparison.Ordinal))
            {
                string body = vk.Substring(4);
                return new XeParsedVariantKey { Kind = XeVariantKind.Fixture, Body = body, IsIllicit = isIllicit, Parts = Array.Empty<string>() };
            }

            bool isLoad = vk.StartsWith("load:", StringComparison.Ordinal);
            bool isPack = !isLoad && vk.StartsWith("pack:", StringComparison.Ordinal);
            if (isLoad || isPack)
            {
                string body = vk.Substring(5);
                bool isEmptyLoad = false;
                if (isLoad && body.EndsWith(":empty", StringComparison.OrdinalIgnoreCase))
                {
                    isEmptyLoad = true;
                    body = body.Substring(0, body.Length - 6);
                }

                bool isMixed = string.Equals(body, "mixed", StringComparison.OrdinalIgnoreCase);
                string[] parts = (!string.IsNullOrEmpty(body) && !isMixed)
                    ? body.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    : Array.Empty<string>();

                return new XeParsedVariantKey
                {
                    Kind = isLoad ? XeVariantKind.Load : XeVariantKind.Pack,
                    Body = body,
                    IsEmptyLoad = isEmptyLoad,
                    IsMixed = isMixed,
                    IsIllicit = isIllicit,
                    Parts = parts
                };
            }

            return new XeParsedVariantKey { Kind = XeVariantKind.Unknown, Body = vk, IsIllicit = isIllicit, Parts = Array.Empty<string>() };
        }

        private static XeItemVariantInfo ApplyIllicitVariant(XeItemVariantInfo info, bool isIllicit)
        {
            if (!isIllicit) { return info; }

            string combinedKey = string.IsNullOrEmpty(info.VariantKey)
                ? "steal:illicit"
                : NormalizeVariantKey(info.VariantKey + "+illicit");
            return new XeItemVariantInfo
            {
                VariantKey = combinedKey,
                VariantItemId = info.VariantItemId,
                AmmoCount = info.AmmoCount,
                AmmoCapacity = info.AmmoCapacity,
                AmmoFillPct = info.AmmoFillPct,
                PayloadSummary = info.PayloadSummary
            };
        }

        private static XeItemVariantInfo InspectVaultXmlCore(XElement rootVaultNode, Identifier rootIdentifier)
        {

            var itemEl = rootVaultNode.Element("Item");
            if (itemEl == null)
            {
                return XeItemVariantInfo.Empty;
            }

            // Check IdCard owner
            foreach (var compEl in itemEl.Elements())
            {
                if (compEl.Name.LocalName.Equals("IdCard", StringComparison.OrdinalIgnoreCase))
                {
                    string? owner = compEl.Attribute("ownername")?.Value ?? compEl.Attribute("OwnerName")?.Value;
                    string norm = NormalizeVariantKey(owner);
                    if (!string.IsNullOrEmpty(norm))
                    {
                        return new XeItemVariantInfo
                        {
                            VariantKey = "id:" + norm,
                            VariantItemId = Identifier.Empty,
                            AmmoCount = -1,
                            AmmoCapacity = 0,
                            AmmoFillPct = -1f
                        };
                    }
                    return XeItemVariantInfo.Empty;
                }

                if (compEl.Name.LocalName.Equals("XePackedFixtureComponent", StringComparison.OrdinalIgnoreCase))
                {
                    string? packedId = compEl.Attribute("TargetPrefabId")?.Value ?? compEl.Attribute("targetprefabid")?.Value;
                    string norm = NormalizeVariantKey(packedId);
                    if (!string.IsNullOrEmpty(norm))
                    {
                        return new XeItemVariantInfo
                        {
                            VariantKey = "fix:" + norm,
                            VariantItemId = norm.ToIdentifier(),
                            AmmoCount = -1,
                            AmmoCapacity = 0,
                            AmmoFillPct = -1f
                        };
                    }
                }
            }

            var directSubs = new List<XElement>();
            var occupiedSlotSet = new HashSet<int>();
            int fallbackSlotIndex = 0;
            foreach (var sub in rootVaultNode.Elements("Sub"))
            {
                var childV = sub.Element("V");
                if (childV?.Element("Item") != null)
                {
                    directSubs.Add(childV);
                    if (int.TryParse(sub.Attribute("slot")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int sIdx) && sIdx >= 0)
                    {
                        occupiedSlotSet.Add(sIdx);
                    }
                    else
                    {
                        occupiedSlotSet.Add(10000 + fallbackSlotIndex++);
                    }
                }
            }
            if (directSubs.Count == 0)
            {
                return XeItemVariantInfo.Empty;
            }

            if (IsHiddenSyntheticContainerPrefab(rootIdentifier))
            {
                return XeItemVariantInfo.Empty;
            }

            ItemPrefab? rootPrefab = null;
            if (!rootIdentifier.IsEmpty)
            {
                ItemPrefab.Prefabs.TryGet(rootIdentifier, out rootPrefab);
            }

            bool isGearOrWeapon = rootPrefab != null &&
                (rootPrefab.Tags.Contains("weapon".ToIdentifier()) ||
                 rootPrefab.Tags.Contains("tool".ToIdentifier()) ||
                 rootPrefab.Tags.Contains("diving".ToIdentifier()) ||
                 rootPrefab.Category.HasFlag(MapEntityCategory.Weapon) ||
                 rootPrefab.Category.HasFlag(MapEntityCategory.Diving));

            if (!isGearOrWeapon)
            {
                foreach (var compEl in itemEl.Elements())
                {
                    string n = compEl.Name.LocalName;
                    if (n.Equals("RangedWeapon", StringComparison.OrdinalIgnoreCase) ||
                        n.Equals("RepairTool", StringComparison.OrdinalIgnoreCase) ||
                        n.Equals("MeleeWeapon", StringComparison.OrdinalIgnoreCase) ||
                        n.Equals("Wearable", StringComparison.OrdinalIgnoreCase) ||
                        n.Equals("LightComponent", StringComparison.OrdinalIgnoreCase))
                    {
                        isGearOrWeapon = true;
                        break;
                    }
                }
            }

            if (isGearOrWeapon && directSubs.Count == 1)
            {
                var subV = directSubs[0];
                var subItemEl = subV.Element("Item")!;
                string subIdStr = subItemEl.Attribute("identifier")?.Value ?? string.Empty;
                var subId = subIdStr.ToIdentifier();
                bool subIsHiddenSynthetic = IsHiddenSyntheticContainerPrefab(subId);
                int nestedBulletCount = 0;
                if (!subIsHiddenSynthetic)
                {
                    foreach (var _ in subV.Elements("Sub"))
                    {
                        nestedBulletCount++;
                    }
                }

                if (nestedBulletCount > 0)
                {
                    int magCap = Math.Max(nestedBulletCount, EstimatePrefabContainerCapacity(subId));
                    float fillPct = Math.Clamp(nestedBulletCount / (float)Math.Max(1, magCap), 0f, 1f);
                    return new XeItemVariantInfo
                    {
                        VariantKey = NormalizeVariantKey($"load:{subIdStr}"),
                        VariantItemId = subId,
                        AmmoCount = nestedBulletCount,
                        AmmoCapacity = magCap,
                        AmmoFillPct = fillPct,
                        PayloadSummary = BuildMagazinePayloadSummaryFromVault(subIdStr, subV, fillPct)
                    };
                }

                float condPct = ReadSavedConditionPercentage(subItemEl, subId);
                int rootCap = EstimatePrefabContainerCapacity(rootIdentifier);
                if ((subIsHiddenSynthetic || rootCap <= 1) && !IsDiscreteSingleShotIdentifier(subIdStr))
                {
                    string vKey = condPct <= 0.5f ? $"load:{subIdStr}:empty" : $"load:{subIdStr}";
                    return new XeItemVariantInfo
                    {
                        VariantKey = NormalizeVariantKey(vKey),
                        VariantItemId = subId,
                        AmmoCount = -1,
                        AmmoCapacity = 0,
                        AmmoFillPct = Math.Clamp(condPct / 100f, 0f, 1f),
                        PayloadSummary = BuildPayloadSummaryFromVaultSubs(directSubs)
                    };
                }
            }

            var distinctIds = new List<string>(directSubs.Count);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string firstIdStr = string.Empty;
            for (int i = 0; i < directSubs.Count; i++)
            {
                string idStr = directSubs[i].Element("Item")?.Attribute("identifier")?.Value ?? string.Empty;
                if (string.IsNullOrEmpty(idStr)) { continue; }
                if (string.IsNullOrEmpty(firstIdStr)) { firstIdStr = idStr; }
                if (seen.Add(idStr))
                {
                    distinctIds.Add(idStr);
                }
            }
            distinctIds.Sort(StringComparer.OrdinalIgnoreCase);

            string vaultPayloadSummary = BuildPayloadSummaryFromVaultSubs(directSubs);
            int estCap = Math.Max(directSubs.Count, EstimatePrefabContainerCapacity(rootIdentifier));
            if (isGearOrWeapon && distinctIds.Count > 0)
            {
                string vKey = distinctIds.Count == 1
                    ? $"load:{distinctIds[0]}"
                    : $"load:{string.Join("+", distinctIds.GetRange(0, Math.Min(3, distinctIds.Count)))}";
                return new XeItemVariantInfo
                {
                    VariantKey = NormalizeVariantKey(vKey),
                    VariantItemId = firstIdStr.ToIdentifier(),
                    AmmoCount = directSubs.Count,
                    AmmoCapacity = estCap,
                    AmmoFillPct = Math.Clamp(directSubs.Count / (float)Math.Max(1, estCap), 0f, 1f),
                    PayloadSummary = vaultPayloadSummary
                };
            }

            int usedSlots = Math.Max(1, occupiedSlotSet.Count);
            int slotCap = Math.Max(usedSlots, EstimatePrefabSlotCapacity(rootIdentifier));
            string packKey = distinctIds.Count == 1 ? $"pack:{distinctIds[0]}" : "pack:mixed";
            return new XeItemVariantInfo
            {
                VariantKey = NormalizeVariantKey(packKey),
                VariantItemId = distinctIds.Count == 1 ? firstIdStr.ToIdentifier() : Identifier.Empty,
                AmmoCount = usedSlots,
                AmmoCapacity = slotCap,
                AmmoFillPct = Math.Clamp(usedSlots / (float)Math.Max(1, slotCap), 0f, 1f),
                PayloadSummary = vaultPayloadSummary
            };
        }

        /// <summary>
        /// Pure helper for formatting compact ammo/fill badge text shown on terminal grid tiles.
        /// </summary>
        public static string FormatCompactAmmoBadge(int ammoCount, int ammoCapacity, float ammoFillPct)
        {
            if (ammoCapacity > 0 && ammoCount >= 0)
            {
                return $"{ammoCount}/{ammoCapacity}";
            }
            if (ammoFillPct >= 0f)
            {
                int pct = Math.Clamp((int)MathF.Round(ammoFillPct * 100f), 0, 100);
                return $"{pct}%";
            }
            return string.Empty;
        }

        private const int MaxSummaryTypes = 12;

        /// <summary>
        /// Parses a compact payload summary ("id1:count1:cond1;id2:count2:cond2;+overflow")
        /// into <paramref name="dest"/> without extra list allocations.
        /// </summary>
        public static void ParsePayloadSummary(string? summary, List<XePayloadSummaryEntry> dest, out int overflowCount)
        {
            dest.Clear();
            overflowCount = 0;
            if (string.IsNullOrWhiteSpace(summary)) { return; }

            var segments = summary.Split(';', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < segments.Length; i++)
            {
                string seg = segments[i].Trim();
                if (seg.Length == 0) { continue; }
                if (seg[0] == '+')
                {
                    if (int.TryParse(seg.Substring(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int more) && more > 0)
                    {
                        overflowCount += more;
                    }
                    continue;
                }

                int c1 = seg.IndexOf(':');
                if (c1 <= 0) { continue; }
                string idStr = seg.Substring(0, c1).Trim();
                if (string.IsNullOrEmpty(idStr)) { continue; }

                int count = 1;
                int condPct = 100;
                int c2 = seg.IndexOf(':', c1 + 1);
                if (c2 < 0)
                {
                    if (int.TryParse(seg.Substring(c1 + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedCount))
                    {
                        count = Math.Max(1, parsedCount);
                    }
                }
                else
                {
                    if (int.TryParse(seg.Substring(c1 + 1, c2 - c1 - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedCount))
                    {
                        count = Math.Max(1, parsedCount);
                    }
                    if (int.TryParse(seg.Substring(c2 + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedCond))
                    {
                        condPct = Math.Clamp(parsedCond, 0, 100);
                    }
                }

                dest.Add(new XePayloadSummaryEntry(idStr.ToIdentifier(), count, condPct));
            }
        }

        private static string FormatGroupedPayloadSummary(Dictionary<string, (int Count, float CondSum)> grouped)
        {
            if (grouped.Count == 0) { return string.Empty; }
            var list = new List<(string Id, int Count, int AvgCond)>(grouped.Count);
            foreach (var kv in grouped)
            {
                int cnt = Math.Max(1, kv.Value.Count);
                int avg = Math.Clamp((int)MathF.Round(kv.Value.CondSum / cnt), 0, 100);
                list.Add((kv.Key, cnt, avg));
            }
            list.Sort(static (a, b) =>
            {
                int cCmp = b.Count.CompareTo(a.Count);
                return cCmp != 0 ? cCmp : string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase);
            });

            int shown = Math.Min(MaxSummaryTypes, list.Count);
            var sb = new System.Text.StringBuilder(shown * 24);
            for (int i = 0; i < shown; i++)
            {
                if (i > 0) { sb.Append(';'); }
                var row = list[i];
                sb.Append(row.Id).Append(':').Append(row.Count.ToString(CultureInfo.InvariantCulture))
                  .Append(':').Append(row.AvgCond.ToString(CultureInfo.InvariantCulture));
            }
            int overflow = list.Count - shown;
            if (overflow > 0)
            {
                sb.Append(";+").Append(overflow.ToString(CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        private static string BuildPayloadSummaryFromItems(IReadOnlyList<Item> children)
        {
            if (children == null || children.Count == 0) { return string.Empty; }
            var grouped = new Dictionary<string, (int Count, float CondSum)>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < children.Count; i++)
            {
                var ch = children[i];
                if (ch == null || ch.Removed || ch.Prefab == null) { continue; }
                string cid = ch.Prefab.Identifier.Value;
                if (string.IsNullOrEmpty(cid)) { continue; }
                float pct = ch.MaxCondition > 0f ? Math.Clamp(ch.ConditionPercentage, 0f, 100f) : 100f;
                grouped.TryGetValue(cid, out var acc);
                grouped[cid] = (acc.Count + 1, acc.CondSum + pct);
            }
            return FormatGroupedPayloadSummary(grouped);
        }

        private static string BuildMagazinePayloadSummary(string magId, Inventory magInv, float fillPct)
        {
            int fillInt = Math.Clamp((int)MathF.Round(fillPct * 100f), 0, 100);
            var sb = new System.Text.StringBuilder(64);
            sb.Append(magId).Append(":1:").Append(fillInt.ToString(CultureInfo.InvariantCulture));

            var bullets = new Dictionary<string, (int Count, float CondSum)>(StringComparer.OrdinalIgnoreCase);
            using var magSnap = XeInventorySnapshot.SnapshotAll(magInv);
            for (int bi = 0; bi < magSnap.Count; bi++)
            {
                var b = magSnap[bi];
                if (b.Removed || b.Prefab == null) { continue; }
                string bid = b.Prefab.Identifier.Value;
                if (string.IsNullOrEmpty(bid)) { continue; }
                float pct = b.MaxCondition > 0f ? Math.Clamp(b.ConditionPercentage, 0f, 100f) : 100f;
                bullets.TryGetValue(bid, out var acc);
                bullets[bid] = (acc.Count + 1, acc.CondSum + pct);
            }
            string bulletSummary = FormatGroupedPayloadSummary(bullets);
            if (!string.IsNullOrEmpty(bulletSummary))
            {
                sb.Append(';').Append(bulletSummary);
            }
            return sb.ToString();
        }

        private static string BuildPayloadSummaryFromVaultSubs(IReadOnlyList<XElement> directSubs)
        {
            if (directSubs == null || directSubs.Count == 0) { return string.Empty; }
            var grouped = new Dictionary<string, (int Count, float CondSum)>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < directSubs.Count; i++)
            {
                var subItemEl = directSubs[i].Element("Item");
                string cid = subItemEl?.Attribute("identifier")?.Value ?? string.Empty;
                if (string.IsNullOrEmpty(cid)) { continue; }
                float pct = ReadSavedConditionPercentage(subItemEl!, cid.ToIdentifier());
                grouped.TryGetValue(cid, out var acc);
                grouped[cid] = (acc.Count + 1, acc.CondSum + pct);
            }
            return FormatGroupedPayloadSummary(grouped);
        }

        private static string BuildMagazinePayloadSummaryFromVault(string magId, XElement magVNode, float fillPct)
        {
            int fillInt = Math.Clamp((int)MathF.Round(fillPct * 100f), 0, 100);
            var sb = new System.Text.StringBuilder(64);
            sb.Append(magId).Append(":1:").Append(fillInt.ToString(CultureInfo.InvariantCulture));

            var nestedSubs = new List<XElement>();
            foreach (var sub in magVNode.Elements("Sub"))
            {
                var childV = sub.Element("V");
                if (childV?.Element("Item") != null)
                {
                    nestedSubs.Add(childV);
                }
            }
            string bulletSummary = BuildPayloadSummaryFromVaultSubs(nestedSubs);
            if (!string.IsNullOrEmpty(bulletSummary))
            {
                sb.Append(';').Append(bulletSummary);
            }
            return sb.ToString();
        }

        private static bool IsDiscreteSingleShotRound(Item item)
        {
            return IsDiscreteSingleShotIdentifier(item.Prefab.Identifier.Value);
        }

        private static bool IsDiscreteSingleShotIdentifier(string id)
        {
            if (string.IsNullOrEmpty(id)) { return false; }
            return id.Contains("round", StringComparison.OrdinalIgnoreCase) ||
                   id.Contains("shell", StringComparison.OrdinalIgnoreCase) ||
                   id.Contains("dart", StringComparison.OrdinalIgnoreCase) ||
                   id.Contains("spear", StringComparison.OrdinalIgnoreCase) ||
                   id.Contains("grenade", StringComparison.OrdinalIgnoreCase) ||
                   id.Contains("bolt", StringComparison.OrdinalIgnoreCase) ||
                   id.Contains("harpoon", StringComparison.OrdinalIgnoreCase);
        }

        private static int ComputeTotalItemCapacity(ItemContainer? container, Inventory inv)
        {
            if (container == null || inv == null || inv.Capacity <= 0)
            {
                return inv?.Capacity ?? 0;
            }

            int total = 0;
            for (int s = 0; s < inv.Capacity; s++)
            {
                int slotMax = Math.Max(1, container.GetMaxStackSize(s));
                total += slotMax;
            }
            return Math.Max(inv.Capacity, total);
        }

        private static int EstimatePrefabContainerCapacity(Identifier prefabId)
        {
            if (prefabId.IsEmpty || !ItemPrefab.Prefabs.TryGet(prefabId, out var prefab) || prefab?.ConfigElement == null)
            {
                return 0;
            }

            foreach (var child in prefab.ConfigElement.Elements())
            {
                if (!child.Name.LocalName.Equals("ItemContainer", StringComparison.OrdinalIgnoreCase)) { continue; }
                int cap = child.GetAttributeInt("capacity", 0);
                int maxStack = child.GetAttributeInt("maxstacksize", 1);
                return Math.Max(cap, cap * Math.Max(1, maxStack));
            }
            return 0;
        }

        private static int EstimatePrefabSlotCapacity(Identifier prefabId)
        {
            if (prefabId.IsEmpty || !ItemPrefab.Prefabs.TryGet(prefabId, out var prefab) || prefab?.ConfigElement == null)
            {
                return 0;
            }

            foreach (var child in prefab.ConfigElement.Elements())
            {
                if (!child.Name.LocalName.Equals("ItemContainer", StringComparison.OrdinalIgnoreCase)) { continue; }
                return Math.Max(0, child.GetAttributeInt("capacity", 0));
            }
            return 0;
        }

        private static float ReadSavedConditionPercentage(XElement itemEl, Identifier prefabId)
        {
            string? pctAttr = itemEl.Attribute("conditionpercentage")?.Value;
            if (!string.IsNullOrWhiteSpace(pctAttr) &&
                float.TryParse(pctAttr, NumberStyles.Float, CultureInfo.InvariantCulture, out float pct) &&
                float.IsFinite(pct))
            {
                return Math.Clamp(pct, 0f, 100f);
            }
            string? condAttr = itemEl.Attribute("condition")?.Value;
            if (string.IsNullOrWhiteSpace(condAttr)) { return 100f; }
            if (!float.TryParse(condAttr, NumberStyles.Float, CultureInfo.InvariantCulture, out float cond) || !float.IsFinite(cond)) { return 100f; }
            if (ItemPrefab.Prefabs.TryGet(prefabId, out var prefab) && prefab != null && prefab.Health > 0f)
            {
                return Math.Clamp((cond / prefab.Health) * 100f, 0f, 100f);
            }
            return Math.Clamp(cond, 0f, 100f);
        }
    }
}
