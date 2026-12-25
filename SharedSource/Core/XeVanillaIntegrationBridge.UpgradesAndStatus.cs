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

        private static bool HasVirtualUsableWithTag(Identifier tag)
        {
            if (XeServices.Storage is not XeStorageService storage) { return false; }
            return storage.CountPlayerSubVirtualL1Matching(pf => pf.Tags.Contains(tag), excludeAiLocked: false, usableOnly: true) > 0;
        }

        private static void OnSubmarineCheckFuelPostfix(Submarine __instance, ref bool __result)
        {
            if (__result || __instance == null || !XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(__instance)) { return; }
            if (!Authority.IsServerAuthority) { return; }
            if (HasVirtualUsableWithTag(ReactorFuelTag))
            {
                __result = true;
            }
        }

        private static bool OnReportOxygenTankCountPrefix(ref int __result)
        {
            if (!Authority.IsServerAuthority || XeServices.Storage is not XeStorageService storage) { return true; }
            int count = storage.CountPlayerSubVirtualL1Matching(pf => pf.Tags.Contains(OxygenSourceTag), excludeAiLocked: false, usableOnly: true);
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

        private static bool OnCheckRemainingAmmoPrefix()
        {
            if (!Authority.IsServerAuthority) { return true; }
            return !HasVirtualUsableWithTag(AmmoBoxTag);
        }

        private static void OnUpgradeHasResourcesPostfix(
            IEnumerable<UpgradeResourceCost>? resourceCosts,
            Character? character,
            int? currentLevel,
            IEnumerable<Item>? availableResources,
            ref bool __result)
        {
            if (__result || resourceCosts == null || XeServices.Storage is not XeStorageService storage) { return; }
            if (!Authority.IsServerAuthority) { return; }

            var costs = resourceCosts.Where(c => AppliesForLevel(c, currentLevel)).ToList();
            if (costs.Count == 0) { return; }

            var physItems = availableResources?.Where(it => it != null && !it.Removed && !it.IsInRemoveQueue).ToList() ?? new List<Item>();
            var usedPhys = new HashSet<ushort>();
            var virtualCounts = new Dictionary<Identifier, int>();
            storage.CollectPlayerSubVirtualL1Counts(virtualCounts, excludeAiLocked: true, usableOnly: true);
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
                        if (!ItemPrefab.Prefabs.TryGet(keyId, out var pf) || pf == null || !IsSafeVirtualL1SaleOrUpgradePrefab(pf)) { continue; }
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
            if (!__runOriginal)
            {
                return true;
            }
            if (!Authority.IsServerAuthority || resourceCosts == null || XeServices.Storage is not XeStorageService storage)
            {
                return true;
            }

            var costs = resourceCosts.Where(c => AppliesForLevel(c, currentLevel)).ToList();
            if (costs.Count == 0) { return true; }

            var physItems = (FindAllAllowedSubItemsMethod?.Invoke(null, new object?[] { character }) as IEnumerable<Item>)
                ?.Where(it => it != null && !it.Removed && !it.IsInRemoveQueue).ToList()
                ?? new List<Item>();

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
            if (physicalCoversAll)
            {
                return true;
            }

            // Verify physical + virtual L1 covers every cost atomically before consuming anything.
            var virtualCounts = new Dictionary<Identifier, int>();
            storage.CollectPlayerSubVirtualL1Counts(virtualCounts, excludeAiLocked: true, usableOnly: true);
            if (virtualCounts.Count == 0) { return true; }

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
                        if (!ItemPrefab.Prefabs.TryGet(keyId, out var pf) || pf == null || !IsSafeVirtualL1SaleOrUpgradePrefab(pf)) { continue; }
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

            var takenPrefabs = new List<ItemPrefab>(physToConsume.Count + virtualToConsume.Count);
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

            for (int i = 0; i < virtualToConsume.Count; i++)
            {
                var (id, cnt) = virtualToConsume[i];
                if (!ItemPrefab.Prefabs.TryGet(id, out var pf) || pf == null) { continue; }
                int consumed = storage.TryConsumePlayerSubVirtualL1Matching(
                    p => p.Identifier.Equals(id),
                    cnt,
                    excludeAiLocked: true,
                    usableOnly: true,
                    playerTeam: Submarine.MainSub?.TeamID ?? CharacterTeamType.Team1,
                    excludeOutposts: true);
                for (int n = 0; n < consumed; n++)
                {
                    takenPrefabs.Add(pf);
                }
            }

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
