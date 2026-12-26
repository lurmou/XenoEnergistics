using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using FarseerPhysics;
using Microsoft.Xna.Framework;

namespace XenoEnergistics.Storage
{
    /// <summary>
    /// Lossless L2 Stateful Vault serializer using Barotrauma native Item.Save / Item.Load XML serialization
    /// with recursive contained-item capture, AE2-style anti-nesting validation, and GZip+Base64 compression.
    /// </summary>
    public static class XeVaultSerializer
    {
        private const int MaxContainerNestingDepth = 2;
        public const int MaxDecompressedXmlBytes = 4 * 1024 * 1024;
        private const int MaxRestoreRecursionDepth = MaxContainerNestingDepth + 2;

        private static readonly Identifier CellTag = new("xe_storage_cell");
        private static readonly Identifier ArtifactTag = new("alienartifact");
        private static readonly Identifier GeneticTag = new("geneticmaterial");
        private static readonly Identifier DontTakeTag = new("donttakeitems");
        private static readonly Identifier IdCardTag = new("idcard");
        private static readonly Identifier TerminalCompName = new("Terminal");
        private static readonly Identifier ItemLabelCompName = new("ItemLabel");
        private static readonly Identifier CustomInterfaceCompName = new("CustomInterface");
        private static readonly Identifier GeneticMaterialCompName = new("GeneticMaterial");
        private static readonly Identifier MemoryCompName = new("MemoryComponent");
        private static readonly Identifier ConditionStorageCompName = new("ConditionStorage");
        private static readonly Identifier ConditionStorageTag = new("conditionstorage");
        private static readonly Identifier ItemIoTag = new("itemio");
        private static readonly Identifier MaterialIoTag = new("materialio");
        private static readonly Identifier IoStorageTag = new("iostorage");
        private static readonly Identifier IoBoxTag = new("io_box");
        private static readonly Identifier DataCardTag = new("data_card");
        private static readonly Identifier DisposableDataCardTag = new("disposable_data_card");
        private static readonly Identifier ItemStorageBoxTag = new("item_storage_box");
        private static readonly Identifier AllowCleanupTag = new("allowcleanup");
        private static readonly Assembly BarotraumaAssembly = typeof(Item).Assembly;
        private static readonly Assembly XeAssembly = typeof(XeVaultSerializer).Assembly;
        private static readonly Dictionary<Type, bool> ThirdPartySaveableComponentCache = new();
        private static readonly object ThirdPartyCompCacheLock = new();

        public static void ClearStaticCaches()
        {
            lock (ThirdPartyCompCacheLock)
            {
                ThirdPartySaveableComponentCache.Clear();
            }
        }
        private static readonly PropertyInfo? MemoryValueProp =
            typeof(ItemComponent).Assembly.GetType("Barotrauma.Items.Components.MemoryComponent")
                ?.GetProperty("Value", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

        public static bool HasRestrictedOriginOrStealingFlags(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            return item.Illegitimate ||
                   (!item.AllowStealing && item.SpawnedInNonPlayerOutpostOrSubmarine) ||
                   (item.SpawnedInNonPlayerOutpostOrSubmarine && !item.AllowSellingIfSpawnedInCurrentOutpost);
        }

        /// <summary>
        /// UI display predicate matching vanilla Inventory.DrawSlot (Item.Illegitimate).
        /// Never treats standalone StolenDuringRound as stolen because vanilla HumanAIController.ItemTaken
        /// sets StolenDuringRound=true on every player-picked item regardless of legitimacy.
        /// </summary>
        public static bool HasStolenDisplayBadge(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            return item.Illegitimate;
        }

        public static bool ShouldRestoreOutpostRoundFlags(string? savedSeed, string? currentSeed)
        {
            if (string.IsNullOrWhiteSpace(savedSeed) || string.IsNullOrWhiteSpace(currentSeed))
            {
                return true;
            }
            return string.Equals(savedSeed.Trim(), currentSeed.Trim(), StringComparison.Ordinal);
        }

        public static void CaptureOriginAndStealingAttributes(
            XElement vaultNode,
            bool allowStealing,
            bool spawnedInNonPlayerOutpostOrSubmarine,
            bool stolenDuringRound,
            bool allowSellingIfSpawnedInCurrentOutpost,
            string? originalLocationSeed)
        {
            if (vaultNode == null) { return; }
            if (!allowStealing)
            {
                vaultNode.SetAttributeValue("xe_allowsteal", "0");
            }
            if (spawnedInNonPlayerOutpostOrSubmarine)
            {
                vaultNode.SetAttributeValue("xe_nonplayer", "1");
            }
            if (stolenDuringRound)
            {
                vaultNode.SetAttributeValue("xe_stolen", "1");
            }
            if (allowSellingIfSpawnedInCurrentOutpost)
            {
                vaultNode.SetAttributeValue("xe_allowsell", "1");
            }
            if (!string.IsNullOrEmpty(originalLocationSeed))
            {
                vaultNode.SetAttributeValue("xe_locseed", originalLocationSeed);
            }
        }

        public static void ReadOriginAndStealingMetadata(
            XElement? vaultNode,
            out bool allowStealing,
            out bool spawnedInNonPlayer,
            out bool stolenDuringRound,
            out bool allowSellingInCurrentOutpost,
            out string? savedLocationSeed)
        {
            allowStealing = true;
            spawnedInNonPlayer = false;
            stolenDuringRound = false;
            allowSellingInCurrentOutpost = false;
            savedLocationSeed = null;

            if (vaultNode == null) { return; }

            if (string.Equals(vaultNode.Attribute("xe_allowsteal")?.Value, "0", StringComparison.Ordinal))
            {
                allowStealing = false;
            }
            else if (vaultNode.Element("Item") is { } itemEl)
            {
                foreach (var attr in itemEl.Attributes())
                {
                    if (attr.Name.LocalName.Equals("allowStealing", StringComparison.OrdinalIgnoreCase) &&
                        bool.TryParse(attr.Value?.Trim(), out bool parsed) &&
                        !parsed)
                    {
                        allowStealing = false;
                        break;
                    }
                }
            }

            spawnedInNonPlayer = string.Equals(vaultNode.Attribute("xe_nonplayer")?.Value, "1", StringComparison.Ordinal);
            stolenDuringRound = string.Equals(vaultNode.Attribute("xe_stolen")?.Value, "1", StringComparison.Ordinal);
            allowSellingInCurrentOutpost = string.Equals(vaultNode.Attribute("xe_allowsell")?.Value, "1", StringComparison.Ordinal);

            savedLocationSeed = vaultNode.Attribute("xe_locseed")?.Value;
            if (string.IsNullOrWhiteSpace(savedLocationSeed) && vaultNode.Element("Item") is { } itemElForSeed)
            {
                foreach (var attr in itemElForSeed.Attributes())
                {
                    if (attr.Name.LocalName.Equals("originallocationseed", StringComparison.OrdinalIgnoreCase))
                    {
                        savedLocationSeed = attr.Value;
                        break;
                    }
                }
            }
        }

        public static bool IsVaultNodeIllicit(XElement? vaultNode)
        {
            if (vaultNode == null) { return false; }
            ReadOriginAndStealingMetadata(
                vaultNode,
                out bool allowStealing,
                out bool spawnedInNonPlayer,
                out _,
                out bool allowSellingInCurrentOutpost,
                out _);
            return (!allowStealing && spawnedInNonPlayer) ||
                   (spawnedInNonPlayer && !allowSellingInCurrentOutpost);
        }

        /// <summary>
        /// UI display predicate for a captured L2 vault node matching vanilla Item.Illegitimate,
        /// and respecting round-seed expiration so items from earlier outposts never display stale stolen badges.
        /// </summary>
        public static bool IsVaultNodeStolenDisplay(
            XElement? vaultNode,
            string? currentLevelSeed,
            bool isLoadedTeam1Outpost = false)
        {
            if (vaultNode == null) { return false; }
            ReadOriginAndStealingMetadata(
                vaultNode,
                out bool allowStealing,
                out bool spawnedInNonPlayer,
                out _,
                out _,
                out string? savedLocationSeed);
            if (!ShouldRestoreOutpostRoundFlags(savedLocationSeed, currentLevelSeed))
            {
                return false;
            }
            return !allowStealing && spawnedInNonPlayer && !isLoadedTeam1Outpost;
        }

        private static readonly HashSet<string> VaultRequiredComponentNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "IdCard",
            "PowerContainer",
            "XePackedFixtureComponent",
            "Terminal",
            "ItemLabel",
            "CustomInterface",
            "GeneticMaterial",
            "CircuitBox",
            "ConditionStorage",
            "SlotStackManager",
            "XeStorageCellComponent",
            "XeDriveComponent",
            "XeControllerComponent",
            "XeAutoAssemblerComponent",
            "XeTerminalComponent",
            "XeDisplayPanelComponent",
            "XeEnergyCellComponent"
        };

        private static readonly HashSet<string> VaultRequiredTagNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "alienartifact",
            "geneticmaterial",
            "idcard",
            "donttakeitems",
            "xe_storage_cell",
            "conditionstorage",
            "itemio",
            "materialio",
            "iostorage",
            "io_box",
            "data_card",
            "disposable_data_card",
            "item_storage_box"
        };

        public static bool CanAutoMigrateVaultPayloadToL1(
            string? payloadBase64,
            Identifier rootIdentifier,
            string? currentLevelSeed)
        {
            if (string.IsNullOrWhiteSpace(payloadBase64) || rootIdentifier.IsEmpty) { return false; }
            try
            {
                string? xml = TryDecodePayloadToXml(payloadBase64);
                if (string.IsNullOrWhiteSpace(xml)) { return false; }
                var rootNode = XElement.Parse(xml, LoadOptions.None);
                return CanAutoMigrateVaultNodeToL1(rootNode, rootIdentifier, currentLevelSeed);
            }
            catch
            {
                return false;
            }
        }

        public static bool CanAutoMigrateVaultNodeToL1(
            XElement? rootVaultNode,
            Identifier rootIdentifier,
            string? currentLevelSeed,
            bool treatRootAsHiddenSynthetic = false)
        {
            if (rootVaultNode == null || rootIdentifier.IsEmpty) { return false; }
            var itemEl = rootVaultNode.Element("Item");
            if (itemEl == null) { return false; }

            if (string.Equals(rootVaultNode.Attribute("xe_ignored")?.Value, "1", StringComparison.Ordinal))
            {
                return false;
            }

            ReadOriginAndStealingMetadata(
                rootVaultNode,
                out bool allowStealing,
                out bool spawnedInNonPlayer,
                out _,
                out _,
                out string? savedLocationSeed);
            if (!allowStealing) { return false; }
            if (spawnedInNonPlayer)
            {
                bool roundExpired = !string.IsNullOrWhiteSpace(savedLocationSeed) &&
                                    !string.IsNullOrWhiteSpace(currentLevelSeed) &&
                                    !ShouldRestoreOutpostRoundFlags(savedLocationSeed, currentLevelSeed);
                if (!roundExpired)
                {
                    return false;
                }
            }

            if (!string.IsNullOrWhiteSpace(itemEl.Attribute("name")?.Value))
            {
                return false;
            }

            if (string.Equals(rootVaultNode.Attribute("xe_custom_meta")?.Value, "1", StringComparison.Ordinal) ||
                !string.IsNullOrEmpty(rootVaultNode.Attribute("xe_desc")?.Value) ||
                !string.IsNullOrEmpty(rootVaultNode.Attribute("xe_override_name")?.Value) ||
                !string.IsNullOrEmpty(rootVaultNode.Attribute("xe_override_desc")?.Value))
            {
                return false;
            }

            foreach (var attr in itemEl.Attributes())
            {
                string attrName = attr.Name.LocalName;
                if (attrName.Equals("descriptiontag", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrEmpty(attr.Value))
                {
                    return false;
                }
                if (attrName.Equals("pendingswap", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrEmpty(attr.Value))
                {
                    return false;
                }
                if (attrName.Equals("healthmultiplier", StringComparison.OrdinalIgnoreCase) &&
                    float.TryParse(attr.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float hm) &&
                    MathF.Abs(hm - 1.0f) > 0.001f)
                {
                    return false;
                }
            }

            foreach (var compEl in itemEl.Elements())
            {
                string localName = compEl.Name.LocalName;
                if (localName.Equals("Upgrade", StringComparison.OrdinalIgnoreCase) ||
                    VaultRequiredComponentNames.Contains(localName))
                {
                    return false;
                }
                if (localName.Equals("MemoryComponent", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var attr in compEl.Attributes())
                    {
                        if (attr.Name.LocalName.Equals("Value", StringComparison.OrdinalIgnoreCase) &&
                            !string.IsNullOrEmpty(attr.Value))
                        {
                            return false;
                        }
                    }
                }
            }

            string? tagsRaw = null;
            foreach (var attr in itemEl.Attributes())
            {
                if (attr.Name.LocalName.Equals("Tags", StringComparison.OrdinalIgnoreCase))
                {
                    tagsRaw = attr.Value;
                    break;
                }
            }
            if (!string.IsNullOrWhiteSpace(tagsRaw))
            {
                var tags = tagsRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                for (int i = 0; i < tags.Length; i++)
                {
                    if (VaultRequiredTagNames.Contains(tags[i]))
                    {
                        return false;
                    }
                }
            }

            if (ItemPrefab.Prefabs.TryGet(rootIdentifier, out var pf) && pf?.Tags != null)
            {
                foreach (var tag in pf.Tags)
                {
                    if (!tag.IsEmpty && VaultRequiredTagNames.Contains(tag.Value))
                    {
                        return false;
                    }
                }

                if (!string.IsNullOrWhiteSpace(tagsRaw))
                {
                    var tags = tagsRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    var parsedIds = new List<Identifier>(tags.Length);
                    for (int i = 0; i < tags.Length; i++)
                    {
                        parsedIds.Add(tags[i].ToIdentifier());
                    }
                    if (HasExtraRuntimeTags(parsedIds, pf.Tags))
                    {
                        return false;
                    }
                }
            }

            bool hasSub = rootVaultNode.Element("Sub") != null || System.Linq.Enumerable.Any(rootVaultNode.Descendants("Sub"));
            if (hasSub)
            {
                bool isSynthetic = treatRootAsHiddenSynthetic || XeItemVariantHelper.IsHiddenSyntheticContainerPrefab(rootIdentifier);
                if (!isSynthetic)
                {
                    return false;
                }
            }

            return true;
        }

        public static Dictionary<Identifier, int>? ExtractSubItemCounts(string? payload)
        {
            if (string.IsNullOrWhiteSpace(payload)) { return null; }
            try
            {
                string? xml = TryDecodePayloadToXml(payload);
                if (string.IsNullOrWhiteSpace(xml)) { return null; }

                var rootNode = XElement.Parse(xml, LoadOptions.None);
                Dictionary<Identifier, int>? counts = null;
                foreach (var sub in rootNode.Descendants("Sub"))
                {
                    var childV = sub.Element("V");
                    var childItem = childV?.Element("Item");
                    string? idStr = childItem?.Attribute("identifier")?.Value;
                    if (string.IsNullOrEmpty(idStr)) { continue; }
                    var subId = idStr.ToIdentifier();
                    counts ??= new Dictionary<Identifier, int>();
                    counts.TryGetValue(subId, out int prev);
                    counts[subId] = prev + 1;
                }
                return counts;
            }
            catch
            {
                return null;
            }
        }

        public static int CountSubItemsMatchingIdentifier(string? payloadBase64, Identifier targetId)
        {
            if (string.IsNullOrWhiteSpace(payloadBase64) || targetId.IsEmpty) { return 0; }
            var counts = ExtractSubItemCounts(payloadBase64);
            return counts != null && counts.TryGetValue(targetId, out int qty) ? qty : 0;
        }

        public static void NormalizeElementRectToOrigin(XElement itemElement)
        {
            var rectAttr = itemElement.Attribute("rect");
            if (rectAttr == null) { return; }
            string raw = rectAttr.Value;
            if (string.IsNullOrWhiteSpace(raw)) { return; }

            var parts = raw.Split(',');
            if (parts.Length != 4) { return; }
            if (!int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) { return; }
            if (!int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) { return; }
            if (!int.TryParse(parts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int w)) { return; }
            if (!int.TryParse(parts[3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int h)) { return; }

            rectAttr.Value = $"0,0,{w.ToString(CultureInfo.InvariantCulture)},{h.ToString(CultureInfo.InvariantCulture)}";
        }

        public static bool HasExtraRuntimeTags(IEnumerable<Identifier>? instanceTags, IReadOnlySet<Identifier>? prefabTags)
        {
            if (instanceTags == null) { return false; }
            foreach (var tag in instanceTags)
            {
                if (tag.IsEmpty || tag == AllowCleanupTag || tag == Tags.IgnoredByAI)
                {
                    continue;
                }
                if (prefabTags == null || !prefabTags.Contains(tag))
                {
                    return true;
                }
            }
            return false;
        }

        public static bool HasCustomRuntimeText(
            string? descriptionTag,
            string? overrideName,
            string? overrideDescription,
            string? instanceDescription,
            string? prefabDescription)
        {
            if (!string.IsNullOrEmpty(descriptionTag) ||
                !string.IsNullOrEmpty(overrideName) ||
                !string.IsNullOrEmpty(overrideDescription))
            {
                return true;
            }
            return !string.IsNullOrEmpty(instanceDescription) &&
                   !string.Equals(instanceDescription, prefabDescription ?? string.Empty, StringComparison.Ordinal);
        }

        public static bool HasSaveableSerializedProperties(Type? componentType)
        {
            if (componentType == null) { return false; }
            lock (ThirdPartyCompCacheLock)
            {
                if (ThirdPartySaveableComponentCache.TryGetValue(componentType, out bool cached))
                {
                    return cached;
                }
            }

            bool found = false;
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            for (Type? cur = componentType; cur != null && cur != typeof(ItemComponent) && cur != typeof(object); cur = cur.BaseType)
            {
                foreach (var prop in cur.GetProperties(flags))
                {
                    if (Attribute.GetCustomAttribute(prop, typeof(Serialize), inherit: false) is Serialize ser &&
                        ser.IsSaveable == IsPropertySaveable.Yes)
                    {
                        found = true;
                        break;
                    }
                }
                if (found) { break; }
            }

            lock (ThirdPartyCompCacheLock)
            {
                ThirdPartySaveableComponentCache[componentType] = found;
            }
            return found;
        }

        public static bool HasSaveableThirdPartyComponent(Item? item)
        {
            return HasSaveableThirdPartyComponent(item, excludeAdaptedHostComponents: false);
        }

        public static bool HasSaveableThirdPartyComponent(Item? item, bool excludeAdaptedHostComponents)
        {
            var comps = item?.Components;
            if (comps == null) { return false; }
            for (int i = 0; i < comps.Count; i++)
            {
                var comp = comps[i];
                if (comp == null) { continue; }
                var compType = comp.GetType();
                var asm = compType.Assembly;
                if (asm == BarotraumaAssembly || asm == XeAssembly)
                {
                    continue;
                }
                if (excludeAdaptedHostComponents &&
                    XenoEnergistics.Compat.XeExternalStorageRegistry.IsAdaptedHostComponent(compType))
                {
                    continue;
                }
                if (HasSaveableSerializedProperties(compType))
                {
                    return true;
                }
            }
            return false;
        }

        public static bool HasCustomRuntimeMetadata(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            if (HasExtraRuntimeTags(item.GetTags(), item.Prefab?.Tags)) { return true; }
            if (HasCustomRuntimeText(
                    item.DescriptionTag,
                    item.OverrideName?.Value,
                    item.OverrideDescription?.Value,
                    item.Description,
                    item.Prefab?.Description.Value))
            {
                return true;
            }
            if (HasSaveableThirdPartyComponent(item)) { return true; }
            if (MathF.Abs(item.HealthMultiplier - 1.0f) > 0.001f) { return true; }
            if (item.PendingItemSwap != null) { return true; }
            if (item.GetUpgrades() is { Count: > 0 }) { return true; }
            return false;
        }

        public static bool RequiresVaultStorage(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            if (HasRestrictedOriginOrStealingFlags(item)) { return true; }
            if (item.OwnInventory is { } own && !own.IsEmpty() && !XeItemVariantHelper.IsHiddenSyntheticContainer(item)) { return true; }
            if (item.HasTag(ArtifactTag) || item.HasTag(GeneticTag) || item.HasTag(IdCardTag)) { return true; }
            if (item.GetComponent<IdCard>() != null || item.GetComponent<PowerContainer>() != null || item.GetComponent<XePackedFixtureComponent>() != null) { return true; }
            if (item.GetComponentByName(TerminalCompName) != null ||
                item.GetComponentByName(ItemLabelCompName) != null ||
                item.GetComponentByName(CustomInterfaceCompName) != null ||
                item.GetComponentByName(GeneticMaterialCompName) != null)
            {
                return true;
            }
            if (item.GetComponentByName(MemoryCompName) is { } memComp &&
                MemoryValueProp?.GetValue(memComp) is string memVal &&
                !string.IsNullOrEmpty(memVal))
            {
                return true;
            }
            if (HasCustomRuntimeMetadata(item))
            {
                return true;
            }
            return false;
        }

        public static bool CanStoreInVault(Item? item, out int totalSubItems)
        {
            totalSubItems = 0;
            if (item == null || item.Removed) { return false; }
            if (IsHardForbiddenRootOrChild(item, isRoot: true)) { return false; }

            if (item.OwnInventory is { } own && !own.IsEmpty())
            {
                return ValidateSubItemsRecursive(own, depth: 1, ref totalSubItems);
            }

            return true;
        }

        private static bool ValidateSubItemsRecursive(Inventory inv, int depth, ref int totalSubItems)
        {
            using var childSnap = XeInventorySnapshot.SnapshotAll(inv);
            for (int ci = 0; ci < childSnap.Count; ci++)
            {
                var child = childSnap[ci];
                if (child.Removed) { continue; }
                if (IsHardForbiddenRootOrChild(child, isRoot: false)) { return false; }

                totalSubItems++;
                if (totalSubItems > 256) { return false; }

                if (child.OwnInventory is { } childOwn && !childOwn.IsEmpty())
                {
                    if (depth >= MaxContainerNestingDepth)
                    {
                        return false;
                    }
                    if (!ValidateSubItemsRecursive(childOwn, depth + 1, ref totalSubItems))
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        private static bool IsHardForbiddenRootOrChild(Item item, bool isRoot)
        {
            if (item.HasTag(DontTakeTag)) { return true; }
            if (item.GetComponent<Pickable>() == null || item.GetComponent<Holdable>() is { Attached: true }) { return true; }
            if (XeMissionBridge.IsProtectedMissionItem(item)) { return true; }

            // AE2 anti-nesting rule: never store any cell at root, and never allow a non-empty cell inside a container.
            if (item.GetComponent<XeStorageCellComponent>() is { } cell)
            {
                if (isRoot || !cell.IsCellEmpty) { return true; }
            }
            if (isRoot && item.HasTag(CellTag)) { return true; }

            if (item.GetComponent<XeDriveComponent>() != null ||
                item.GetComponent<XeControllerComponent>() != null ||
                item.GetComponent<XeAutoAssemblerComponent>() != null ||
                item.GetComponent<XeTerminalComponent>() != null ||
                item.GetComponent<XeDisplayPanelComponent>() != null ||
                item.GetComponent<XeEnergyCellComponent>() != null)
            {
                return true;
            }

            if (IsExternalVirtualStorageItem(item))
            {
                return true;
            }

            return false;
        }

        public static bool IsExternalVirtualStorageSignature(bool hasConditionStorageComponent, IEnumerable<string>? tags)
        {
            if (hasConditionStorageComponent)
            {
                return true;
            }

            if (tags != null)
            {
                foreach (var tag in tags)
                {
                    if (string.IsNullOrWhiteSpace(tag)) { continue; }
                    if (string.Equals(tag, ConditionStorageTag.Value, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(tag, ItemIoTag.Value, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(tag, MaterialIoTag.Value, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(tag, IoStorageTag.Value, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(tag, IoBoxTag.Value, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(tag, DataCardTag.Value, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(tag, DisposableDataCardTag.Value, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(tag, ItemStorageBoxTag.Value, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        public static bool IsExternalVirtualStorageItem(Item? item)
        {
            return XenoEnergistics.Compat.XeExternalStorageRegistry.IsExternalStorageItem(item);
        }

        public static bool IsWithinPayloadSizeLimit(string? payload)
        {
            if (string.IsNullOrEmpty(payload)) { return false; }
            // UTF-8 byte count never exceeds MaxDecompressedXmlBytes for any admitted L2 record.
            return Encoding.UTF8.GetByteCount(payload) <= MaxDecompressedXmlBytes;
        }

        public static XeVaultRecord Capture(Item rootItem)
        {
            int subCount = 0;
            XElement vaultNode = CaptureNode(rootItem, ref subCount, isRoot: true);
            string canonicalXml = vaultNode.ToString(SaveOptions.DisableFormatting);
            float condPct = rootItem.MaxCondition <= 0f ? 100f : Math.Clamp(rootItem.ConditionPercentage, 0f, 100f);
            var key = XeItemVariantHelper.BuildItemKey(rootItem, out var variantInfo);
            return new XeVaultRecord(
                key,
                condPct,
                subCount,
                canonicalXml,
                variantInfo.VariantItemId,
                variantInfo.AmmoCount,
                variantInfo.AmmoCapacity,
                variantInfo.AmmoFillPct,
                variantInfo.PayloadSummary,
                isIgnoredByAi: rootItem.OrderedToBeIgnored);
        }

        public static bool TryInspectPayloadVariant(string? payloadBase64, Identifier rootIdentifier, out XeItemVariantInfo variantInfo)
        {
            return TryInspectPayloadMetadata(payloadBase64, rootIdentifier, out variantInfo, out _);
        }

        public static bool TryInspectPayloadMetadata(
            string? payloadBase64,
            Identifier rootIdentifier,
            out XeItemVariantInfo variantInfo,
            out bool isIgnoredByAi)
        {
            variantInfo = XeItemVariantInfo.Empty;
            isIgnoredByAi = false;
            if (string.IsNullOrWhiteSpace(payloadBase64)) { return false; }
            try
            {
                string? xml = TryDecodePayloadToXml(payloadBase64);
                if (string.IsNullOrWhiteSpace(xml)) { return false; }
                var rootNode = XElement.Parse(xml, LoadOptions.None);
                isIgnoredByAi = string.Equals(rootNode.Attribute("xe_ignored")?.Value, "1", StringComparison.Ordinal);
                string? currentLevelSeed = GameMain.GameSession?.LevelData?.Seed;
                bool isTeam1Outpost = Level.IsLoadedTeam1Outpost;
                variantInfo = XeItemVariantHelper.InspectVaultXml(rootNode, rootIdentifier, currentLevelSeed, isTeam1Outpost);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static XElement CaptureNode(Item item, ref int subCount, bool isRoot)
        {
            var tempParent = new XElement("V");
            if (item.OrderedToBeIgnored)
            {
                tempParent.SetAttributeValue("xe_ignored", "1");
            }
            if (HasCustomRuntimeMetadata(item))
            {
                tempParent.SetAttributeValue("xe_custom_meta", "1");
            }
            if (item.OverrideName != null && !string.IsNullOrEmpty(item.OverrideName.Value))
            {
                tempParent.SetAttributeValue("xe_override_name", item.OverrideName.Value);
            }
            if (item.OverrideDescription != null && !string.IsNullOrEmpty(item.OverrideDescription.Value))
            {
                tempParent.SetAttributeValue("xe_override_desc", item.OverrideDescription.Value);
            }
            else if (string.IsNullOrEmpty(item.DescriptionTag) &&
                     !string.IsNullOrEmpty(item.Description) &&
                     !string.Equals(item.Description, item.Prefab?.Description.Value ?? string.Empty, StringComparison.Ordinal))
            {
                tempParent.SetAttributeValue("xe_desc", item.Description);
            }
            CaptureOriginAndStealingAttributes(
                tempParent,
                item.AllowStealing,
                item.SpawnedInNonPlayerOutpostOrSubmarine,
                stolenDuringRound: item.StolenDuringRound && (!item.AllowStealing || item.SpawnedInNonPlayerOutpostOrSubmarine),
                item.AllowSellingIfSpawnedInCurrentOutpost,
                item.OriginalLocationSeed);
            XElement savedItem = item.Save(tempParent);

            savedItem.Attribute("ID")?.Remove();
            savedItem.Attribute("linked")?.Remove();
            NormalizeElementRectToOrigin(savedItem);

            foreach (var child in savedItem.Elements())
            {
                if (child.Name.LocalName.Equals("ItemContainer", StringComparison.OrdinalIgnoreCase))
                {
                    child.Attribute("contained")?.Remove();
                }
            }

            if (item.OwnInventory is { } own && !own.IsEmpty())
            {
                for (int slot = 0; slot < own.Capacity; slot++)
                {
                    using var slotSnap = XeInventorySnapshot.SnapshotSlot(own, slot);
                    for (int si = 0; si < slotSnap.Count; si++)
                    {
                        var child = slotSnap[si];
                        if (child.Removed) { continue; }
                        subCount++;
                        var subWrapper = new XElement("Sub",
                            new XAttribute("slot", slot.ToString(CultureInfo.InvariantCulture)),
                            CaptureNode(child, ref subCount, isRoot: false));
                        tempParent.Add(subWrapper);
                    }
                }
            }

            if (!isRoot)
            {
                // Non-root count already incremented by caller; nothing extra needed.
            }

            return tempParent;
        }

        public static Item? Restore(XeVaultRecord record, Submarine? targetSubmarine, Vector2 fallbackWorldPos)
        {
            if (string.IsNullOrWhiteSpace(record.PayloadBase64)) { return null; }

            try
            {
                string? xml = TryDecodePayloadToXml(record.PayloadBase64);
                if (string.IsNullOrWhiteSpace(xml)) { return null; }

                var rootNode = XElement.Parse(xml, LoadOptions.None);
                return RestoreNode(rootNode, targetSubmarine, fallbackWorldPos, parentOwnInv: null, parentSlot: -1, depth: 0);
            }
            catch (InvalidDataException)
            {
                // Preserve explicit decompression-limit rejection contract for security tests and callers
                throw;
            }
            catch (Exception ex)
            {
                try
                {
                    Barotrauma.Plugins.PluginServiceProvider.GetService<Barotrauma.Plugins.IDebugConsole>()?.ThrowError(
                        $"[XenoEnergistics] Failed to restore vault record '{record.Key.Identifier}': {ex.Message}",
                        ex);
                }
                catch
                {
                    // Ignore logging failures outside a live plugin host (e.g. unit tests)
                }
                return null;
            }
        }

        private static Item? RestoreNode(
            XElement vaultNode,
            Submarine? targetSubmarine,
            Vector2 fallbackWorldPos,
            Inventory? parentOwnInv,
            int parentSlot,
            int depth)
        {
            if (depth > MaxRestoreRecursionDepth)
            {
                try
                {
                    Barotrauma.Plugins.PluginServiceProvider.GetService<Barotrauma.Plugins.IDebugConsole>()?.ThrowError(
                        $"[XenoEnergistics] Vault restore skipped nested child beyond depth {MaxRestoreRecursionDepth}.");
                }
                catch { }
                return null;
            }
            var itemEl = vaultNode.Element("Item");
            if (itemEl == null) { return null; }

            itemEl.Attribute("ID")?.Remove();
            itemEl.Attribute("linked")?.Remove();

            var contentEl = new ContentXElement(null, itemEl);
            bool isMpServer = false;
#if SERVER
            isMpServer = GameMain.NetworkMember is { IsServer: true };
#endif
            Item? restored = Item.Load(contentEl, targetSubmarine, IdRemap.DiscardId, deferPropertyEvents: isMpServer);
            if (restored == null || restored.Removed) { return null; }

            if (string.Equals(vaultNode.Attribute("xe_ignored")?.Value, "1", StringComparison.Ordinal))
            {
                restored.OrderedToBeIgnored = true;
            }
            if (vaultNode.Attribute("xe_override_name")?.Value is { Length: > 0 } ovNameVal)
            {
                restored.OverrideName = (LocalizedString)ovNameVal;
            }
            if (vaultNode.Attribute("xe_override_desc")?.Value is { Length: > 0 } ovDescVal)
            {
                restored.OverrideDescription = (LocalizedString)ovDescVal;
            }
            if (vaultNode.Attribute("xe_desc")?.Value is { Length: > 0 } customDescVal)
            {
                restored.Description = customDescVal;
            }

            ReadOriginAndStealingMetadata(
                vaultNode,
                out bool allowStealing,
                out bool spawnedInNonPlayer,
                out bool stolenDuringRound,
                out bool allowSellingInCurrentOutpost,
                out string? savedLocationSeed);
            if (!allowStealing)
            {
                restored.AllowStealing = false;
            }

            string? currentLevelSeed = GameMain.GameSession?.LevelData?.Seed;
            if (ShouldRestoreOutpostRoundFlags(savedLocationSeed, currentLevelSeed))
            {
                if (spawnedInNonPlayer)
                {
                    restored.SpawnedInNonPlayerOutpostOrSubmarine = true;
                }
                if (!string.IsNullOrEmpty(savedLocationSeed))
                {
                    restored.OriginalLocationSeed = savedLocationSeed;
                }
                if (stolenDuringRound)
                {
                    restored.StolenDuringRound = true;
                }
                if (allowSellingInCurrentOutpost)
                {
                    restored.AllowSellingIfSpawnedInCurrentOutpost = true;
                }
            }

            if (targetSubmarine != null)
            {
                restored.Submarine = targetSubmarine;
            }

            Vector2 localDisplay = targetSubmarine != null
                ? fallbackWorldPos - targetSubmarine.Position
                : fallbackWorldPos;
            restored.SetTransform(ConvertUnits.ToSimUnits(localDisplay), 0f, findNewHull: false);

            if (parentOwnInv != null)
            {
                // Place inside parent BEFORE SpawnEntity so SpawnEntity's WriteSpawnData carries exact InventoryID/SlotIndex.
                bool placed = parentSlot >= 0 && parentSlot < parentOwnInv.Capacity &&
                              parentOwnInv.TryPutItem(restored, parentSlot, allowSwapping: false, allowCombine: false, null, createNetworkEvent: false, ignoreCondition: true);
                if (!placed)
                {
                    bool fallbackPlaced = parentOwnInv.TryPutItem(restored, null, createNetworkEvent: false);
                    if (!fallbackPlaced)
                    {
                        try
                        {
                            Barotrauma.Plugins.PluginServiceProvider.GetService<Barotrauma.Plugins.IDebugConsole>()?.ThrowError(
                                $"[XenoEnergistics] Vault restore could not re-insert child '{restored.Prefab?.Identifier}' into parent inventory; left at fallback position.");
                        }
                        catch { }
                    }
                }
            }

            SyncRestoredItemToClientsIfServer(restored);

            var targetOwnInv = restored.OwnInventory;
            foreach (var subWrapper in vaultNode.Elements("Sub"))
            {
                var childVault = subWrapper.Element("V");
                if (childVault == null) { continue; }

                int slot = subWrapper.GetAttributeInt("slot", -1);
                _ = RestoreNode(childVault, targetSubmarine, fallbackWorldPos, targetOwnInv, slot, depth + 1);
            }

            return restored;
        }

        private static void SyncRestoredItemToClientsIfServer(Item restored)
        {
#if SERVER
            if (GameMain.NetworkMember is not { IsServer: true })
            {
                restored.FlushPendingLoadedPropertyEvents(createNetworkEvent: false);
                return;
            }

            if (Entity.Spawner != null)
            {
                Entity.Spawner.CreateNetworkEvent(new EntitySpawner.SpawnEntity(restored));
            }

            restored.FlushPendingLoadedPropertyEvents(createNetworkEvent: true);
            restored.CreateStatusEvent(loadingRound: false);

            if (restored.GetComponent<PowerContainer>() is { } pc)
            {
                restored.CreateServerEvent(pc);
            }

            if (restored.GetComponent<XePackedFixtureComponent>() is { } packed)
            {
                XeFixtureRelocatorService.NotifyPackedFixtureSynced(restored.ID, packed);
            }
#endif
        }

        public static void CollectSubItemsPostOrder(Item rootItem, List<Item> outSubItems)
        {
            outSubItems.Clear();
            if (rootItem?.OwnInventory is not { } own || own.IsEmpty()) { return; }
            CollectRecursive(own, outSubItems);
        }

        private static void CollectRecursive(Inventory inv, List<Item> outSubItems)
        {
            using var childSnap = XeInventorySnapshot.SnapshotAll(inv);
            for (int ci = 0; ci < childSnap.Count; ci++)
            {
                var child = childSnap[ci];
                if (child.Removed) { continue; }
                if (child.OwnInventory is { } childOwn && !childOwn.IsEmpty())
                {
                    CollectRecursive(childOwn, outSubItems);
                }
                outSubItems.Add(child);
            }
        }

        private static string CompressToBase64(string text)
        {
            byte[] raw = Encoding.UTF8.GetBytes(text);
            using var ms = new MemoryStream();
            using (var gzip = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
            {
                gzip.Write(raw, 0, raw.Length);
            }
            return Convert.ToBase64String(ms.ToArray());
        }

        private static string? TryDecodePayloadToXml(string? payload)
        {
            if (string.IsNullOrWhiteSpace(payload)) { return null; }
            string trimmed = payload.TrimStart();
            if (trimmed.Length == 0) { return null; }
            if (trimmed[0] == '<')
            {
                return trimmed;
            }
            return DecompressFromBase64(payload);
        }

        internal static void CopyBounded(Stream source, MemoryStream destination, int maxBytes, string payloadName = "Vault payload")
        {
            byte[] buffer = new byte[8192];
            int totalRead = 0;
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                totalRead += read;
                if (totalRead > maxBytes)
                {
                    throw new InvalidDataException($"{payloadName} exceeds maximum allowed size of {maxBytes} bytes.");
                }
                destination.Write(buffer, 0, read);
            }
        }

        private static string DecompressFromBase64(string base64)
        {
            byte[] compressed = Convert.FromBase64String(base64);
            using var inMs = new MemoryStream(compressed);
            using var gzip = new GZipStream(inMs, CompressionMode.Decompress);
            using var outMs = new MemoryStream();
            CopyBounded(gzip, outMs, MaxDecompressedXmlBytes);
            return Encoding.UTF8.GetString(outMs.ToArray());
        }
    }
}
