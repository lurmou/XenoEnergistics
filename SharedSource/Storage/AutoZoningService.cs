using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;

namespace XenoEnergistics.Storage
{
    public sealed class AutoZoneItemSample
    {
        public string Identifier { get; }
        public string Category { get; }
        public IReadOnlyList<string> Tags { get; }

        public AutoZoneItemSample(string identifier, string category, IReadOnlyList<string> tags)
        {
            Identifier = identifier ?? string.Empty;
            Category = category ?? string.Empty;
            Tags = tags ?? Array.Empty<string>();
        }
    }

    public sealed class AutoZoneContainerInput
    {
        public string ContainerIdentifier { get; }
        public string ContainerCategory { get; }
        public IReadOnlyList<string> ContainerTags { get; }
        public IReadOnlyList<string> ContainableIdentifiers { get; }
        public IReadOnlyList<AutoZoneItemSample> ContainedItems { get; }

        public AutoZoneContainerInput(
            string containerIdentifier,
            string containerCategory,
            IReadOnlyList<string> containerTags,
            IReadOnlyList<string> containableIdentifiers,
            IReadOnlyList<AutoZoneItemSample> containedItems)
        {
            ContainerIdentifier = containerIdentifier ?? string.Empty;
            ContainerCategory = containerCategory ?? string.Empty;
            ContainerTags = containerTags ?? Array.Empty<string>();
            ContainableIdentifiers = containableIdentifiers ?? Array.Empty<string>();
            ContainedItems = containedItems ?? Array.Empty<AutoZoneItemSample>();
        }
    }

    public sealed class AutoZonePrefabHint
    {
        public string ItemIdentifier { get; }
        public string Category { get; }
        public IReadOnlyList<string> PrimaryContainerIdsOrTags { get; }
        public IReadOnlyList<string> Tags { get; }

        public AutoZonePrefabHint(
            string itemIdentifier,
            string category,
            IReadOnlyList<string> primaryContainerIdsOrTags,
            IReadOnlyList<string> tags)
        {
            ItemIdentifier = itemIdentifier ?? string.Empty;
            Category = category ?? string.Empty;
            PrimaryContainerIdsOrTags = primaryContainerIdsOrTags ?? Array.Empty<string>();
            Tags = tags ?? Array.Empty<string>();
        }
    }

    /// <summary>
    /// Derives AllowTags for a storage bus using the 3-tier fallback cascade:
    /// 1. ContainerTags / explicit container restrictions (medcontainer, railgunammocontainer, Diving category, etc.)
    /// 2. ItemPrefab.PreferredContainers primary matches
    /// 3. Existing contained items vote (dominant category / tags / identifiers)
    /// </summary>
    public static class AutoZoningService
    {
        private static readonly HashSet<string> GenericContainerTags = new(StringComparer.OrdinalIgnoreCase)
        {
            "container",
            "locker",
            "smallitem",
            "mediumitem",
            "largeitem",
            "mobilecontainer",
            "securecontainer",
            "linkable",
            "crewcab",
            "storagecab",
            "supplycab",
            "steelcabinet",
            "mediumsteelcabinet",
            "securesteelcabinet",
            "cabinet"
        };

        private static readonly Dictionary<string, string[]> KnownContainerTagMap = new(StringComparer.OrdinalIgnoreCase)
        {
            ["medcontainer"] = new[] { "Medical", "geneticdevice", "prosthetic", "healthscanner" },
            ["medcabinet"] = new[] { "Medical", "geneticdevice", "prosthetic", "healthscanner" },
            ["medcab"] = new[] { "Medical", "geneticdevice", "prosthetic", "healthscanner" },
            ["medfabcab"] = new[] { "Medical", "Material" },
            ["toxcontainer"] = new[] { "poison", "huskeggs", "huskeggsbasic", "europabrew", "sulphuricacidsyringe" },
            ["toxcabinet"] = new[] { "poison", "huskeggs", "huskeggsbasic", "europabrew", "sulphuricacidsyringe" },
            ["toxcab"] = new[] { "poison", "huskeggs", "huskeggsbasic", "europabrew", "sulphuricacidsyringe" },
            ["railgunammocontainer"] = new[] { "railgunammo" },
            ["railgunshellrack"] = new[] { "railgunammo" },
            ["ammoboxcontainer"] = new[] { "ammobox", "coilgunammo", "depthchargeammo" },
            ["coilgunammoshelf"] = new[] { "ammobox", "coilgunammo", "depthchargeammo" },
            ["suppliescontainer"] = new[] { "Equipment", "Material" },
            ["oxygentankshelf"] = new[] { "oxygensource", "weldingfuel" },
            ["oxygentankshelf2"] = new[] { "oxygensource", "weldingfuel" },
            ["oxygentankcontainer"] = new[] { "oxygensource", "weldingfuel" },
            ["extinguisherbracket"] = new[] { "extinguisher" },
            ["extinguisherholder"] = new[] { "extinguisher" },
            ["divingsuitlocker"] = new[] { "Diving" },
            ["divinggear"] = new[] { "Diving" },
            ["divingcab"] = new[] { "Diving" },
            ["divingsuitcontainer"] = new[] { "Diving" },
            ["engcab"] = new[] { "Electrical", "tool", "weldingfuel" },
            ["reactorcab"] = new[] { "Fuel", "fuelrod" },
            ["weaponholder"] = new[] { "Weapon" },
            ["gunrack"] = new[] { "Weapon" },
            ["armcab"] = new[] { "Weapon", "ammobox", "armor", "helmet", "defensiveitem", "handlocker", "defensebotammo" },
            ["secarmcab"] = new[] { "Weapon", "ammobox", "armor", "helmet", "defensiveitem", "handlocker", "defensebotammo" },
            ["mineralcab"] = new[] { "Material", "ore" },
            ["plantcontainer"] = new[] { "plantitem", "seed", "fertilizer" },
            ["foodcontainer"] = new[] { "vanillafooditem", "monsterfood", "edibleplantitem" },
            ["fishcontainer"] = new[]
            {
                "hammerheadribs",
                "mudraptorexhausttubes",
                "mantisroe",
                "molochmilk",
                "endwormparasites",
                "crawlertorso",
                "tigerthresherbreastfillet",
                "hammerheadspawnmeat"
            }
        };

        private static readonly HashSet<string> GenericItemTags = new(StringComparer.OrdinalIgnoreCase)
        {
            "smallitem",
            "mediumitem",
            "largeitem",
            "mobilecontainer",
            "allowcleanup",
            "despawn",
            "cargocontainer",
            "hidden",
            "noninteractable"
        };

        public static string ComputeAllowTags(IEnumerable<ItemContainer> linkedContainers)
        {
            if (linkedContainers == null) { return string.Empty; }

            var inputs = new List<AutoZoneContainerInput>();
            foreach (var container in linkedContainers)
            {
                var item = container?.Item;
                if (item == null || item.Removed) { continue; }

                var containerTags = new List<string>();
                foreach (var t in item.GetTags())
                {
                    if (!t.IsEmpty) { containerTags.Add(t.Value); }
                }

                var containableIds = new List<string>();
                if (container!.ContainableItemIdentifiers != null)
                {
                    foreach (var cid in container.ContainableItemIdentifiers)
                    {
                        if (!cid.IsEmpty) { containableIds.Add(cid.Value); }
                    }
                }

                var containedSamples = new List<AutoZoneItemSample>();
                if (container.Inventory != null)
                {
                    using var containedSnap = XeInventorySnapshot.SnapshotAll(container.Inventory);
                    for (int ci = 0; ci < containedSnap.Count; ci++)
                    {
                        var contained = containedSnap[ci];
                        if (contained.Removed) { continue; }
                        var itemTags = new List<string>();
                        foreach (var t in contained.GetTags())
                        {
                            if (!t.IsEmpty) { itemTags.Add(t.Value); }
                        }
                        containedSamples.Add(new AutoZoneItemSample(
                            contained.Prefab.Identifier.Value,
                            contained.Prefab.Category.ToString(),
                            itemTags));
                    }
                }

                inputs.Add(new AutoZoneContainerInput(
                    item.Prefab.Identifier.Value,
                    item.Prefab.Category.ToString(),
                    containerTags,
                    containableIds,
                    containedSamples));
            }

            if (inputs.Count == 0) { return string.Empty; }

            var prefabHints = BuildPrefabHintsForContainers(inputs);
            return ComputeTags(inputs, prefabHints);
        }

        /// <summary>
        /// Derives AllowTags strictly from a container's vanilla ContainerTagPrefab tags,
        /// ContainableItemIdentifiers, and Tier 2 PreferredContainers (ignoring current contained items).
        /// </summary>
        public static string ComputeTagsFromVanillaContainerTags(ItemContainer? container)
        {
            var item = container?.Item;
            if (container == null || item == null || item.Removed) { return string.Empty; }

            var containerTags = new List<string>();
            foreach (var t in item.GetTags())
            {
                if (!t.IsEmpty) { containerTags.Add(t.Value); }
            }

            var containableIds = new List<string>();
            if (container.ContainableItemIdentifiers != null)
            {
                foreach (var cid in container.ContainableItemIdentifiers)
                {
                    if (!cid.IsEmpty) { containableIds.Add(cid.Value); }
                }
            }

            var inputs = new List<AutoZoneContainerInput>(1)
            {
                new AutoZoneContainerInput(
                    item.Prefab.Identifier.Value,
                    item.Prefab.Category.ToString(),
                    containerTags,
                    containableIds,
                    Array.Empty<AutoZoneItemSample>())
            };

            var prefabHints = BuildPrefabHintsForContainers(inputs);
            return ComputeTags(inputs, prefabHints);
        }

        public static string ComputeTags(
            IReadOnlyList<AutoZoneContainerInput> containers,
            IReadOnlyList<AutoZonePrefabHint>? preferredPrefabHints = null)
        {
            if (containers == null || containers.Count == 0) { return string.Empty; }

            // Tier 1: ContainerTags / explicit container restrictions / container category
            var tier1 = ResolveFromContainerTags(containers);
            if (tier1.Count > 0)
            {
                return JoinTags(tier1);
            }

            // Tier 2: ItemPrefab.PreferredContainers primary matches
            if (preferredPrefabHints != null && preferredPrefabHints.Count > 0)
            {
                var tier2 = ResolveFromPreferredContainers(containers, preferredPrefabHints);
                if (tier2.Count > 0)
                {
                    return JoinTags(tier2);
                }
            }

            // Tier 3: Existing items vote
            var tier3 = ResolveFromExistingItemsVote(containers);
            return JoinTags(tier3);
        }

        private static List<string> ResolveFromContainerTags(IReadOnlyList<AutoZoneContainerInput> containers)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < containers.Count; i++)
            {
                var c = containers[i];

                if (!string.IsNullOrWhiteSpace(c.ContainerIdentifier) &&
                    KnownContainerTagMap.TryGetValue(c.ContainerIdentifier, out var mappedById))
                {
                    AddAll(result, mappedById);
                }

                foreach (string tag in c.ContainerTags)
                {
                    if (string.IsNullOrWhiteSpace(tag) || GenericContainerTags.Contains(tag)) { continue; }
                    if (KnownContainerTagMap.TryGetValue(tag, out var mapped))
                    {
                        AddAll(result, mapped);
                    }
                }

                foreach (string cid in c.ContainableIdentifiers)
                {
                    if (string.IsNullOrWhiteSpace(cid) || GenericContainerTags.Contains(cid)) { continue; }
                    result.Add(cid.Trim());
                }

                if (!string.IsNullOrWhiteSpace(c.ContainerCategory))
                {
                    foreach (string cat in SplitTokens(c.ContainerCategory))
                    {
                        if (!IsGenericCategory(cat))
                        {
                            result.Add(cat);
                        }
                    }
                }
            }

            return LimitTags(result, 8);
        }

        private static List<string> ResolveFromPreferredContainers(
            IReadOnlyList<AutoZoneContainerInput> containers,
            IReadOnlyList<AutoZonePrefabHint> hints)
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < containers.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(containers[i].ContainerIdentifier))
                {
                    keys.Add(containers[i].ContainerIdentifier);
                }
                foreach (string t in containers[i].ContainerTags)
                {
                    if (!string.IsNullOrWhiteSpace(t) && !GenericContainerTags.Contains(t))
                    {
                        keys.Add(t);
                    }
                }
            }

            if (keys.Count == 0) { return new List<string>(); }

            var matched = new List<AutoZonePrefabHint>();
            for (int i = 0; i < hints.Count; i++)
            {
                var h = hints[i];
                bool isMatch = false;
                foreach (string p in h.PrimaryContainerIdsOrTags)
                {
                    if (keys.Contains(p))
                    {
                        isMatch = true;
                        break;
                    }
                }
                if (isMatch)
                {
                    matched.Add(h);
                }
            }

            // Catch-all cabinets (e.g. steelcabinet) match dozens of unrelated items; let Tier 3 vote decide.
            if (matched.Count == 0 || matched.Count > 32)
            {
                return new List<string>();
            }

            var categoryVotes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var tagVotes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var m in matched)
            {
                foreach (string cat in SplitTokens(m.Category))
                {
                    if (!IsGenericCategory(cat))
                    {
                        categoryVotes[cat] = categoryVotes.GetValueOrDefault(cat) + 1;
                    }
                }

                foreach (string tag in m.Tags)
                {
                    if (!string.IsNullOrWhiteSpace(tag) && !GenericItemTags.Contains(tag))
                    {
                        tagVotes[tag] = tagVotes.GetValueOrDefault(tag) + 1;
                    }
                }
            }

            // If small, targeted set of specific items (<= 6), prefer specific item identifiers or top tags.
            if (matched.Count <= 6)
            {
                return matched.Select(m => m.ItemIdentifier).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase).Take(6).ToList();
            }

            var topCategory = categoryVotes.OrderByDescending(k => k.Value).ThenBy(k => k.Key, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            if (!string.IsNullOrEmpty(topCategory.Key) && topCategory.Value >= matched.Count / 2)
            {
                return new List<string> { topCategory.Key };
            }

            return tagVotes.OrderByDescending(k => k.Value).ThenBy(k => k.Key, StringComparer.OrdinalIgnoreCase)
                .Take(4)
                .Select(k => k.Key)
                .ToList();
        }

        private static List<string> ResolveFromExistingItemsVote(IReadOnlyList<AutoZoneContainerInput> containers)
        {
            var samples = new List<AutoZoneItemSample>();
            for (int i = 0; i < containers.Count; i++)
            {
                samples.AddRange(containers[i].ContainedItems);
            }

            if (samples.Count == 0) { return new List<string>(); }

            var categoryVotes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var tagVotes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var idVotes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var sample in samples)
            {
                if (!string.IsNullOrWhiteSpace(sample.Identifier))
                {
                    idVotes[sample.Identifier] = idVotes.GetValueOrDefault(sample.Identifier) + 1;
                }

                foreach (string cat in SplitTokens(sample.Category))
                {
                    if (!IsGenericCategory(cat))
                    {
                        categoryVotes[cat] = categoryVotes.GetValueOrDefault(cat) + 1;
                    }
                }

                foreach (string tag in sample.Tags)
                {
                    if (!string.IsNullOrWhiteSpace(tag) && !GenericItemTags.Contains(tag))
                    {
                        tagVotes[tag] = tagVotes.GetValueOrDefault(tag) + 1;
                    }
                }
            }

            if (categoryVotes.Count > 0)
            {
                var topCat = categoryVotes.OrderByDescending(k => k.Value).ThenBy(k => k.Key, StringComparer.OrdinalIgnoreCase).First();
                if (topCat.Value * 2 >= samples.Count)
                {
                    return new List<string> { topCat.Key };
                }
            }

            if (tagVotes.Count > 0)
            {
                var topTags = tagVotes.OrderByDescending(k => k.Value).ThenBy(k => k.Key, StringComparer.OrdinalIgnoreCase)
                    .Take(3)
                    .Select(k => k.Key)
                    .ToList();
                if (topTags.Count > 0)
                {
                    return topTags;
                }
            }

            return idVotes.OrderByDescending(k => k.Value).ThenBy(k => k.Key, StringComparer.OrdinalIgnoreCase)
                .Take(5)
                .Select(k => k.Key)
                .ToList();
        }

        private static List<AutoZonePrefabHint> BuildPrefabHintsForContainers(IReadOnlyList<AutoZoneContainerInput> containers)
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < containers.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(containers[i].ContainerIdentifier))
                {
                    keys.Add(containers[i].ContainerIdentifier);
                }
                foreach (string tag in containers[i].ContainerTags)
                {
                    if (!string.IsNullOrWhiteSpace(tag) && !GenericContainerTags.Contains(tag))
                    {
                        keys.Add(tag);
                    }
                }
            }

            var hints = new List<AutoZonePrefabHint>();
            if (keys.Count == 0 || ItemPrefab.Prefabs == null) { return hints; }

            foreach (var prefab in ItemPrefab.Prefabs)
            {
                if (prefab == null || prefab.PreferredContainers.IsDefaultOrEmpty) { continue; }

                var primaries = new List<string>();
                foreach (var pc in prefab.PreferredContainers)
                {
                    if (pc.Primary.IsEmpty) { continue; }
                    foreach (var id in pc.Primary)
                    {
                        if (keys.Contains(id.Value))
                        {
                            primaries.Add(id.Value);
                        }
                    }
                }

                if (primaries.Count == 0) { continue; }

                var tags = new List<string>();
                if (!prefab.Tags.IsEmpty)
                {
                    foreach (var t in prefab.Tags)
                    {
                        tags.Add(t.Value);
                    }
                }

                hints.Add(new AutoZonePrefabHint(
                    prefab.Identifier.Value,
                    prefab.Category.ToString(),
                    primaries,
                    tags));
            }

            return hints;
        }

        private static bool IsGenericCategory(string category)
        {
            return string.IsNullOrWhiteSpace(category) ||
                   category.Equals("None", StringComparison.OrdinalIgnoreCase) ||
                   category.Equals("Misc", StringComparison.OrdinalIgnoreCase) ||
                   category.Equals("Decorative", StringComparison.OrdinalIgnoreCase) ||
                   category.Equals("Legacy", StringComparison.OrdinalIgnoreCase) ||
                   category.Equals("Hidden", StringComparison.OrdinalIgnoreCase);
        }

        private static IEnumerable<string> SplitTokens(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) { yield break; }
            var parts = raw.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string trimmed = parts[i].Trim();
                if (!string.IsNullOrEmpty(trimmed))
                {
                    yield return trimmed;
                }
            }
        }

        private static void AddAll(HashSet<string> set, string[] items)
        {
            for (int i = 0; i < items.Length; i++)
            {
                set.Add(items[i]);
            }
        }

        private static List<string> LimitTags(HashSet<string> set, int maxCount)
        {
            return set.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).Take(maxCount).ToList();
        }

        private static string JoinTags(List<string> tags)
        {
            return tags.Count == 0 ? string.Empty : string.Join(",", tags);
        }
    }
}
