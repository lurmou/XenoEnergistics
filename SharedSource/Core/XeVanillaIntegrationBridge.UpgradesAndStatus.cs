using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Networking;
using HarmonyLib;
using Microsoft.Xna.Framework;
#if CLIENT
using XenoEnergistics.Net;
using XenoEnergistics.UI;
#endif
using XenoEnergistics.Storage;

namespace XenoEnergistics.Core
{
    public static partial class XeVanillaIntegrationBridge
    {
        private static void PatchAiReportMethod(Harmony harmony, string ownerTypeName, string namePart, string prefixName)
        {
            var t = AccessTools.TypeByName(ownerTypeName);
            if (t == null) { return; }
            var method = t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
                .FirstOrDefault(m => m.Name.Contains(namePart, StringComparison.Ordinal));
            if (method != null)
            {
                TryPatch(harmony, method, prefix: new HarmonyMethod(typeof(XeVanillaIntegrationBridge), prefixName));
            }
        }

        private static void PatchAiReportNestedMethod(Harmony harmony, string ownerTypeName, string namePart, string prefixName)
        {
            var t = AccessTools.TypeByName(ownerTypeName);
            if (t == null) { return; }
            foreach (var nt in t.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
            {
                var method = nt.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
                    .FirstOrDefault(m => m.Name.Contains(namePart, StringComparison.Ordinal));
                if (method != null)
                {
                    TryPatch(harmony, method, prefix: new HarmonyMethod(typeof(XeVanillaIntegrationBridge), prefixName));
                    return;
                }
            }
        }

#if CLIENT
        private static void OnUpgradeCreateMaterialCostsElementPostfix(
            GUIListBox list,
            IEnumerable<UpgradeResourceCost> resourceCosts,
            int? targetLevel,
            bool clearList)
        {
            if (list?.Content == null || resourceCosts == null) { return; }
            var costs = resourceCosts.Where(c => AppliesForLevel(c, targetLevel)).ToList();
            if (costs.Count == 0) { return; }

            var character = Character.Controlled;
            List<Item> physItems;
            try
            {
                physItems = (FindAllAllowedSubItemsMethod?.Invoke(null, new object?[] { character }) as IEnumerable<Item>)
                    ?.Where(it => it != null && !it.Removed && !it.IsInRemoveQueue).ToList()
                    ?? new List<Item>();
            }
            catch
            {
                physItems = new List<Item>();
            }

            var virtualCounts = new Dictionary<Identifier, int>();
            if (Authority.IsServerAuthority && XeServices.Storage is XeStorageService storage)
            {
                CharacterTeamType team = XenoEnergistics.Network.SubmarineBoundaryGuard.ResolveEffectivePlayerTeam(character);
                storage.CollectPlayerSubUpgradeEligibleCounts(virtualCounts, playerTeam: team, actor: character);
            }
            else if (Authority.IsClientOnly)
            {
                RequestClientVirtualStockIfStale(includeSellable: false);
                foreach (var kv in ClientVirtualUpgradeL1Cache)
                {
                    virtualCounts[kv.Key] = kv.Value;
                }
            }

            var children = list.Content.Children.ToList();
            int startIdx = clearList ? 0 : Math.Max(0, children.Count - costs.Count);
            int ci = 0;
            for (int i = startIdx; i < children.Count && ci < costs.Count; i++)
            {
                var child = children[i];
                if (child.FindChild("itemcounttext", recursive: true) is not GUITextBlock countText) { continue; }
                var cost = costs[ci++];
                int req = GetUpgradeCostAmount(cost);
                int avail = 0;
                for (int p = 0; p < physItems.Count; p++)
                {
                    if (CostMatchesItem(cost, physItems[p])) { avail++; }
                }
                foreach (var kv in virtualCounts)
                {
                    if (kv.Value <= 0) { continue; }
                    if (!ItemPrefab.Prefabs.TryGet(kv.Key, out var pf) || pf == null || !IsSafeVirtualUpgradePrefab(pf)) { continue; }
                    if (CostMatchesPrefab(cost, pf))
                    {
                        avail += kv.Value;
                    }
                }
                bool enough = req <= avail;
                countText.TextColor = enough ? GUIStyle.TextColorBright : GUIStyle.Red;
            }
        }
#endif

        private static bool HasVirtualUsableWithTag(Identifier tag, CharacterTeamType? overrideTeam = null)
        {
            if (XeServices.Storage is not XeStorageService storage) { return false; }
            CharacterTeamType team = overrideTeam ?? XenoEnergistics.Network.SubmarineBoundaryGuard.ResolveEffectivePlayerTeam();
            return storage.CountPlayerSubVirtualL1Matching(pf => pf.Tags.Contains(tag), excludeAiLocked: true, usableOnly: true, playerTeam: team) > 0;
        }

        private static void OnSubmarineCheckFuelPostfix(Submarine __instance, ref bool __result)
        {
            if (__result || __instance == null || !XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(__instance)) { return; }
            if (!Authority.IsServerAuthority) { return; }
            CharacterTeamType team = XenoEnergistics.Network.SubmarineBoundaryGuard.ResolveEffectivePlayerTeam(anchorSub: __instance);
            if (HasVirtualUsableWithTag(ReactorFuelTag, team))
            {
                __result = true;
            }
        }

        private static bool OnReportOxygenTankCountPrefix(ref int __result)
        {
            if (!Authority.IsServerAuthority || XeServices.Storage is not XeStorageService storage) { return true; }
            CharacterTeamType team = XenoEnergistics.Network.SubmarineBoundaryGuard.ResolveEffectivePlayerTeam();
            int count = storage.CountPlayerSubVirtualL1Matching(pf => pf.Tags.Contains(OxygenSourceTag), excludeAiLocked: true, usableOnly: true, playerTeam: team);
            if (count > 0)
            {
                __result = count;
                return false;
            }
            return true;
        }

        private static bool OnReportWeldingFuelPrefix()
        {
            if (!Authority.IsServerAuthority) { return true; }
            return !HasVirtualUsableWithTag(WeldingFuelTag);
        }

        private static bool OnReportFuelRodPrefix()
        {
            if (!Authority.IsServerAuthority) { return true; }
            return !HasVirtualUsableWithTag(ReactorFuelTag);
        }

        private static bool OnCheckRemainingAmmoPrefix(object? __instance)
        {
            if (!Authority.IsServerAuthority) { return true; }
            Identifier ammoTag = AmmoBoxTag;
            CharacterTeamType? overrideTeam = null;
            if (__instance != null)
            {
                if (__instance is ItemComponent ic && ic.Item?.Submarine?.TeamID is { } t && t != CharacterTeamType.None)
                {
                    overrideTeam = t;
                }
                var containerField = GetContainerField(__instance.GetType());
                if (containerField?.GetValue(__instance) is ItemContainer cont &&
                    cont.ContainableItemIdentifiers != null)
                {
                    var firstId = cont.ContainableItemIdentifiers.FirstOrDefault();
                    if (!firstId.IsEmpty)
                    {
                        ammoTag = firstId;
                    }
                }
            }
            return !HasVirtualUsableWithTagOrIdentifier(ammoTag, overrideTeam);
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Type, FieldInfo?> TurretContainerFieldCache = new();

        private static FieldInfo? GetContainerField(Type type)
        {
            if (TurretContainerFieldCache.TryGetValue(type, out var cached))
            {
                return cached;
            }
            var found = type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(f => typeof(ItemContainer).IsAssignableFrom(f.FieldType));
            TurretContainerFieldCache.AddOrUpdate(type, found);
            return found;
        }

        private static bool HasVirtualUsableWithTagOrIdentifier(Identifier tagOrId, CharacterTeamType? overrideTeam = null)
        {
            if (XeServices.Storage is not XeStorageService storage) { return false; }
            CharacterTeamType team = overrideTeam ?? XenoEnergistics.Network.SubmarineBoundaryGuard.ResolveEffectivePlayerTeam(null, Submarine.MainSub);
            return storage.CountPlayerSubVirtualL1Matching(
                pf => pf.Identifier == tagOrId || pf.Tags.Contains(tagOrId),
                excludeAiLocked: true,
                usableOnly: true,
                playerTeam: team) > 0;
        }

        private static void OnUpgradeHasResourcesPostfix(
            IEnumerable<UpgradeResourceCost>? resourceCosts,
            Character? character,
            int? currentLevel,
            IEnumerable<Item>? availableResources,
            ref bool __result)
        {
            if (__result || resourceCosts == null) { return; }

            var costs = resourceCosts.Where(c => AppliesForLevel(c, currentLevel)).ToList();
            if (costs.Count == 0) { return; }

            List<Item> physItems;
            if (availableResources != null)
            {
                physItems = availableResources.Where(it => it != null && !it.Removed && !it.IsInRemoveQueue).ToList();
            }
            else
            {
                try
                {
                    physItems = (FindAllAllowedSubItemsMethod?.Invoke(null, new object?[] { character }) as IEnumerable<Item>)
                        ?.Where(it => it != null && !it.Removed && !it.IsInRemoveQueue).ToList()
                        ?? new List<Item>();
                }
                catch
                {
                    physItems = new List<Item>();
                }
            }
            var usedPhys = new HashSet<ushort>();
            var virtualCounts = new Dictionary<Identifier, int>();
            if (Authority.IsServerAuthority && XeServices.Storage is XeStorageService storage)
            {
                CharacterTeamType team = XenoEnergistics.Network.SubmarineBoundaryGuard.ResolveEffectivePlayerTeam(character);
                storage.CollectPlayerSubUpgradeEligibleCounts(virtualCounts, playerTeam: team, actor: character);
            }
            else if (Authority.IsClientOnly)
            {
                RequestClientVirtualStockIfStale(includeSellable: false);
                foreach (var kv in ClientVirtualUpgradeL1Cache)
                {
                    virtualCounts[kv.Key] = kv.Value;
                }
            }
            if (virtualCounts.Count == 0) { return; }

            for (int c = 0; c < costs.Count; c++)
            {
                var cost = costs[c];
                int req = GetUpgradeCostAmount(cost);
                if (req <= 0) { continue; }

                int satisfied = 0;
                for (int i = 0; i < physItems.Count && satisfied < req; i++)
                {
                    var it = physItems[i];
                    if (usedPhys.Contains(it.ID)) { continue; }
                    if (CostMatchesItem(cost, it))
                    {
                        usedPhys.Add(it.ID);
                        satisfied++;
                    }
                }

                if (satisfied < req)
                {
                    foreach (var keyId in virtualCounts.Keys.ToList())
                    {
                        if (satisfied >= req) { break; }
                        int avail = virtualCounts[keyId];
                        if (avail <= 0) { continue; }
                        if (!ItemPrefab.Prefabs.TryGet(keyId, out var pf) || pf == null || !IsSafeVirtualUpgradePrefab(pf)) { continue; }
                        if (!CostMatchesPrefab(cost, pf)) { continue; }
                        int take = Math.Min(req - satisfied, avail);
                        virtualCounts[keyId] = avail - take;
                        satisfied += take;
                    }
                }

                if (satisfied < req)
                {
                    return;
                }
            }

            __result = true;
        }

        private static bool OnUpgradeTryTakeResourcesPrefix(
            IEnumerable<UpgradeResourceCost>? resourceCosts,
            Character? character,
            ref IReadOnlyList<ItemPrefab> resourcesTaken,
            int? currentLevel,
            ref bool __result,
            bool __runOriginal)
        {
            // If an earlier prefix (e.g. IO Storage) already succeeded and consumed resources, never double-consume.
            // If an earlier prefix skipped original with __result == false (e.g. its own storage missed), recover below.
            if (!__runOriginal && __result)
            {
                return true;
            }
            if (!Authority.IsServerAuthority || resourceCosts == null || XeServices.Storage is not XeStorageService storage)
            {
                return true;
            }

            var costs = resourceCosts.Where(c => AppliesForLevel(c, currentLevel)).ToList();
            if (costs.Count == 0) { return true; }

            List<Item> physItems;
            try
            {
                physItems = (FindAllAllowedSubItemsMethod?.Invoke(null, new object?[] { character }) as IEnumerable<Item>)
                    ?.Where(it => it != null && !it.Removed && !it.IsInRemoveQueue).ToList()
                    ?? new List<Item>();
            }
            catch
            {
                physItems = new List<Item>();
            }

            // Fast check: if physical items alone cover all costs, let vanilla handle completely untouched.
            var checkPhysUsed = new HashSet<ushort>();
            bool physicalCoversAll = true;
            for (int c = 0; c < costs.Count; c++)
            {
                var cost = costs[c];
                int req = GetUpgradeCostAmount(cost);
                int got = 0;
                for (int i = 0; i < physItems.Count && got < req; i++)
                {
                    if (!checkPhysUsed.Contains(physItems[i].ID) && CostMatchesItem(cost, physItems[i]))
                    {
                        checkPhysUsed.Add(physItems[i].ID);
                        got++;
                    }
                }
                if (got < req)
                {
                    physicalCoversAll = false;
                    break;
                }
            }
            if (physicalCoversAll && __runOriginal)
            {
                return true;
            }

            // Verify physical + virtual L1 covers every cost atomically before consuming anything.
            CharacterTeamType team = XenoEnergistics.Network.SubmarineBoundaryGuard.ResolveEffectivePlayerTeam(character);
            var virtualCounts = new Dictionary<Identifier, int>();
            storage.CollectPlayerSubUpgradeEligibleCounts(virtualCounts, playerTeam: team, actor: character);
            if (virtualCounts.Count == 0 && !physicalCoversAll) { return true; }

            var physToConsume = new List<Item>();
            var physUsed = new HashSet<ushort>();
            var virtualToConsume = new List<(Identifier Id, int Count)>();

            for (int c = 0; c < costs.Count; c++)
            {
                var cost = costs[c];
                int req = GetUpgradeCostAmount(cost);
                int got = 0;

                for (int i = 0; i < physItems.Count && got < req; i++)
                {
                    var it = physItems[i];
                    if (physUsed.Contains(it.ID)) { continue; }
                    if (CostMatchesItem(cost, it))
                    {
                        physUsed.Add(it.ID);
                        physToConsume.Add(it);
                        got++;
                    }
                }

                if (got < req)
                {
                    foreach (var keyId in virtualCounts.Keys.ToList())
                    {
                        if (got >= req) { break; }
                        int avail = virtualCounts[keyId];
                        if (avail <= 0) { continue; }
                        if (!ItemPrefab.Prefabs.TryGet(keyId, out var pf) || pf == null || !IsSafeVirtualUpgradePrefab(pf)) { continue; }
                        if (!CostMatchesPrefab(cost, pf)) { continue; }
                        int take = Math.Min(req - got, avail);
                        virtualCounts[keyId] = avail - take;
                        virtualToConsume.Add((keyId, take));
                        got += take;
                    }
                }

                if (got < req)
                {
                    return true;
                }
            }

            // Pre-resolve every virtual prefab before consuming anything so missing prefabs never leave partial deductions.
            var resolvedVirtual = new List<(Identifier Id, ItemPrefab Prefab, int Count)>(virtualToConsume.Count);
            for (int i = 0; i < virtualToConsume.Count; i++)
            {
                var (id, cnt) = virtualToConsume[i];
                if (!ItemPrefab.Prefabs.TryGet(id, out var pf) || pf == null) { return true; }
                resolvedVirtual.Add((id, pf, cnt));
            }

            var takenPrefabs = new List<ItemPrefab>(physToConsume.Count + resolvedVirtual.Count);
            // Consume virtual/external resources first and verify full fulfillment before queueing physical removals.
            for (int i = 0; i < resolvedVirtual.Count; i++)
            {
                var (id, pf, cnt) = resolvedVirtual[i];
                int consumed = storage.TryConsumePlayerSubUpgradeEligibleMatching(
                    p => p.Identifier.Equals(id),
                    cnt,
                    playerTeam: team,
                    actor: character);
                for (int n = 0; n < consumed; n++)
                {
                    takenPrefabs.Add(pf);
                }
                if (consumed < cnt)
                {
                    // Mid-call stock drift prevented full virtual fulfillment; never fall through to vanilla
                    // after partial virtual consumption (prevents silent double-deduction).
                    if (takenPrefabs.Count > 0)
                    {
                        resourcesTaken = takenPrefabs;
                        __result = false;
                        return false;
                    }
                    return true;
                }
            }

            for (int i = 0; i < physToConsume.Count; i++)
            {
                var it = physToConsume[i];
                if (it.Prefab != null) { takenPrefabs.Add(it.Prefab); }
                if (Entity.Spawner != null)
                {
                    Entity.Spawner.AddItemToRemoveQueue(it);
                }
                else
                {
                    it.Remove();
                }
            }
#if SERVER
            if (Authority.IsMultiplayerServer)
            {
                character?.Inventory?.CreateNetworkEvent();
            }
#endif

            resourcesTaken = takenPrefabs;
            __result = true;
            return false;
        }

        private static bool AppliesForLevel(UpgradeResourceCost cost, int? level)
        {
            if (!level.HasValue || UpgradeGetAppliesMethod == null) { return true; }
            return UpgradeGetAppliesMethod.Invoke(cost, new object[] { level.Value }) is true;
        }

        private static int GetUpgradeCostAmount(UpgradeResourceCost cost)
        {
            object? val = UpgradeAmountField?.GetValue(cost);
            return val is int i ? i : 0;
        }

        private static bool CostMatchesItem(UpgradeResourceCost cost, Item item)
        {
            if (UpgradeMatchesItemMethod == null) { return false; }
            return UpgradeMatchesItemMethod.Invoke(cost, new object?[] { item }) is true;
        }

        private static bool CostMatchesPrefab(UpgradeResourceCost cost, ItemPrefab prefab)
        {
            if (UpgradeMatchesPrefabMethod == null) { return false; }
            return UpgradeMatchesPrefabMethod.Invoke(cost, new object?[] { prefab }) is true;
        }

    }
}
