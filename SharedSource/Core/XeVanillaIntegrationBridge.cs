using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using XenoEnergistics.Storage;

namespace XenoEnergistics.Core
{
    /// <summary>
    /// Lightweight, on-demand hooks bridging vanilla Barotrauma inventory readers with XE virtual ME cells:
    /// - Store "Owned" counts (Client, zero fake items, zero double-count of linked physical cabinets)
    /// - Outpost Mechanic submarine/item upgrades (HasResources + TryTakeResources atomically on SP/Server)
    /// - Submarine.CheckFuel() and AI missing-resource chatter (fuel rods, oxygen tanks, welding fuel, ammo boxes)
    /// Zero per-frame overhead: runs only when those vanilla UI panels, purchases, or rare checks execute.
    /// </summary>
    public static class XeVanillaIntegrationBridge
    {
        private static readonly Identifier ReactorFuelTag = new("reactorfuel");
        private static readonly Identifier OxygenSourceTag = new("oxygensource");
        private static readonly Identifier WeldingFuelTag = new("weldingtoolfuel");
        private static readonly Identifier AmmoBoxTag = new("ammobox");
        private static readonly Identifier XeCellTag = new("xe_storage_cell");

        private static readonly MethodInfo? UpgradeGetAppliesMethod =
            AccessTools.Method(typeof(UpgradeResourceCost), nameof(UpgradeResourceCost.AppliesForLevel), new[] { typeof(int?) });
        private static readonly MethodInfo? UpgradeMatchesItemMethod =
            AccessTools.Method(typeof(UpgradeResourceCost), nameof(UpgradeResourceCost.MatchesItem), new[] { typeof(Item) });
        private static readonly MethodInfo? UpgradeMatchesPrefabMethod =
            AccessTools.Method(typeof(UpgradeResourceCost), nameof(UpgradeResourceCost.MatchesItem), new[] { typeof(ItemPrefab) });
        private static readonly FieldInfo? UpgradeAmountField =
            AccessTools.Field(typeof(UpgradeResourceCost), "Amount");
        private static readonly MethodInfo? FindAllAllowedSubItemsMethod =
            AccessTools.Method(typeof(CargoManager), "FindAllItemsOnPlayerAndAllowedSubs");

#if CLIENT
        private static readonly MethodInfo? StoreGetOwnedItemsMethod =
            AccessTools.PropertyGetter(typeof(Store), "OwnedItems");
        private static readonly Type? StoreItemQuantityType =
            typeof(Store).GetNestedType("ItemQuantity", BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly MethodInfo? ItemQuantityAddMethod =
            StoreItemQuantityType?.GetMethod("Add", new[] { typeof(int), typeof(bool) });
        private static readonly ConstructorInfo? ItemQuantityCtor =
            StoreItemQuantityType?.GetConstructor(new[] { typeof(int), typeof(bool) });
#endif

        public static void ApplyPatches(Harmony harmony)
        {
            if (harmony == null) { return; }

            var checkFuel = AccessTools.Method(typeof(Submarine), nameof(Submarine.CheckFuel), Type.EmptyTypes);
            if (checkFuel != null)
            {
                harmony.Patch(checkFuel, postfix: new HarmonyMethod(typeof(XeVanillaIntegrationBridge), nameof(OnSubmarineCheckFuelPostfix)));
            }

            // Upgrade material checks & atomic deduction (Server + SP; HasResources also runs on Client UI preview)
            var hasRes = AccessTools.Method(
                typeof(UpgradeResourceCost),
                nameof(UpgradeResourceCost.HasResources),
                new[] { typeof(IEnumerable<UpgradeResourceCost>), typeof(Character), typeof(int?), typeof(IEnumerable<Item>) });
            if (hasRes != null)
            {
                harmony.Patch(hasRes, postfix: new HarmonyMethod(typeof(XeVanillaIntegrationBridge), nameof(OnUpgradeHasResourcesPostfix)));
            }

            var tryTake = AccessTools.Method(
                typeof(UpgradeResourceCost),
                nameof(UpgradeResourceCost.TryTakeResources),
                new[]
                {
                    typeof(IEnumerable<UpgradeResourceCost>),
                    typeof(Character),
                    typeof(IReadOnlyList<ItemPrefab>).MakeByRefType(),
                    typeof(int?)
                });
            if (tryTake != null)
            {
                harmony.Patch(tryTake, prefix: new HarmonyMethod(typeof(XeVanillaIntegrationBridge), nameof(OnUpgradeTryTakeResourcesPrefix)));
            }

            // Suppress false AI chatter when virtual ME disks hold ample fuel/oxygen/welding fuel/ammo
            PatchAiReportMethod(harmony, "Barotrauma.AIObjectiveFindDivingGear", "ReportOxygenTankCount", nameof(OnReportOxygenTankCountPrefix));
            PatchAiReportNestedMethod(harmony, "Barotrauma.AIObjectiveFixLeak", "ReportWeldingFuelTankCount", nameof(OnReportWeldingFuelPrefix));
            PatchAiReportNestedMethod(harmony, "Barotrauma.Items.Components.ReactorBase", "ReportFuelRodCount", nameof(OnReportFuelRodPrefix));
            PatchAiReportNestedMethod(harmony, "Barotrauma.Items.Components.Turret", "CheckRemainingAmmo", nameof(OnCheckRemainingAmmoPrefix));

#if CLIENT
            var updateOwned = AccessTools.Method(typeof(Store), "UpdateOwnedItems", Type.EmptyTypes);
            if (updateOwned != null)
            {
                harmony.Patch(updateOwned, postfix: new HarmonyMethod(typeof(XeVanillaIntegrationBridge), nameof(OnStoreUpdateOwnedItemsPostfix)));
            }
#endif
        }

        public static bool IsSafeVirtualL1SaleOrUpgradePrefab(ItemPrefab? prefab)
        {
            if (prefab == null) { return false; }
            if (prefab.Tags.Contains(XeCellTag)) { return false; }
            if (prefab.Identifier.Value.StartsWith("xe_energy_cell", StringComparison.OrdinalIgnoreCase)) { return false; }
            if (prefab.Tags.Contains(Tags.CargoMissionItem)) { return false; }
            return true;
        }

        /// <summary>
        /// Pure test-friendly helper checking whether combined physical + virtual quantities cover a required amount
        /// and returning the exact virtual deficit to deduct.
        /// </summary>
        public static bool ComputeUpgradeVirtualDeficit(int required, int physicalAvailable, int virtualAvailable, out int virtualDeficit)
        {
            virtualDeficit = 0;
            int safeReq = Math.Max(0, required);
            int safePhys = Math.Max(0, physicalAvailable);
            int safeVirt = Math.Max(0, virtualAvailable);
            if (safePhys >= safeReq)
            {
                return true;
            }
            int neededFromVirtual = safeReq - safePhys;
            if (safeVirt < neededFromVirtual)
            {
                return false;
            }
            virtualDeficit = neededFromVirtual;
            return true;
        }

        private static void PatchAiReportMethod(Harmony harmony, string ownerTypeName, string namePart, string prefixName)
        {
            var t = AccessTools.TypeByName(ownerTypeName);
            if (t == null) { return; }
            var method = t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
                .FirstOrDefault(m => m.Name.Contains(namePart, StringComparison.Ordinal));
            if (method != null)
            {
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(XeVanillaIntegrationBridge), prefixName));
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
                    harmony.Patch(method, prefix: new HarmonyMethod(typeof(XeVanillaIntegrationBridge), prefixName));
                    return;
                }
            }
        }

        private static void CollectAvailableVirtualOwnedCounts(Dictionary<Identifier, (int NonEmpty, int Total)> dest)
        {
            dest.Clear();
            if (Authority.IsServerAuthority && XeServices.Storage is XeStorageService storage)
            {
                storage.AccumulatePlayerSubVirtualOwnedCounts(dest);
                return;
            }

            // Pure MP client fallback: read synced cell payloads on MainSub/connected player subs (no double-count of physical lockers)
            if (Submarine.MainSub == null || Item.ItemList == null) { return; }
            var allowedSubs = Submarine.MainSub.GetConnectedSubs();
            for (int i = 0; i < Item.ItemList.Count; i++)
            {
                var it = Item.ItemList[i];
                if (it == null || it.Removed || it.Submarine == null || !allowedSubs.Contains(it.Submarine)) { continue; }
                var cell = it.GetComponent<XeStorageCellComponent>();
                if (cell == null) { continue; }
                cell.Store.AccumulateOwnedCounts(dest);
            }
        }

        private static bool HasVirtualUsableWithTag(Identifier tag)
        {
            if (XeServices.Storage is not XeStorageService storage) { return false; }
            return storage.CountPlayerSubVirtualL1Matching(pf => pf.Tags.Contains(tag), excludeAiLocked: false, usableOnly: true) > 0;
        }

        private static void OnSubmarineCheckFuelPostfix(Submarine __instance, ref bool __result)
        {
            if (__result || __instance == null || __instance.Info?.Type != SubmarineType.Player) { return; }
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

            var physItems = availableResources?.Where(it => it != null && !it.Removed).ToList() ?? new List<Item>();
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
            out IReadOnlyList<ItemPrefab> resourcesTaken,
            int? currentLevel,
            ref bool __result)
        {
            resourcesTaken = Array.Empty<ItemPrefab>();
            if (!Authority.IsServerAuthority || resourceCosts == null || XeServices.Storage is not XeStorageService storage)
            {
                return true;
            }

            var costs = resourceCosts.Where(c => AppliesForLevel(c, currentLevel)).ToList();
            if (costs.Count == 0) { return true; }

            var physItems = (FindAllAllowedSubItemsMethod?.Invoke(null, new object?[] { character }) as IEnumerable<Item>)
                ?.Where(it => it != null && !it.Removed).ToList()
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
                int consumed = storage.TryConsumePlayerSubVirtualL1Matching(p => p.Identifier.Equals(id), cnt, excludeAiLocked: true, usableOnly: true);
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
            if (UpgradeGetAppliesMethod == null) { return true; }
            return UpgradeGetAppliesMethod.Invoke(cost, new object?[] { level }) is true;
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

#if CLIENT
        private static void OnStoreUpdateOwnedItemsPostfix()
        {
            if (StoreGetOwnedItemsMethod?.Invoke(null, null) is not IDictionary ownedDict ||
                StoreItemQuantityType == null ||
                ItemQuantityCtor == null ||
                ItemQuantityAddMethod == null)
            {
                return;
            }

            var virtualCounts = new Dictionary<Identifier, (int NonEmpty, int Total)>();
            CollectAvailableVirtualOwnedCounts(virtualCounts);
            if (virtualCounts.Count == 0) { return; }

            foreach (var kvp in virtualCounts)
            {
                if (!ItemPrefab.Prefabs.TryGet(kvp.Key, out var prefab) || prefab == null) { continue; }
                int empty = Math.Max(0, kvp.Value.Total - kvp.Value.NonEmpty);
                int nonEmpty = kvp.Value.NonEmpty;

                if (ownedDict.Contains(prefab) && ownedDict[prefab] is { } existingQty)
                {
                    if (nonEmpty > 0) { ItemQuantityAddMethod.Invoke(existingQty, new object[] { nonEmpty, true }); }
                    if (empty > 0) { ItemQuantityAddMethod.Invoke(existingQty, new object[] { empty, false }); }
                }
                else
                {
                    object? qtyObj = null;
                    if (nonEmpty > 0)
                    {
                        qtyObj = ItemQuantityCtor.Invoke(new object[] { nonEmpty, true });
                        if (empty > 0) { ItemQuantityAddMethod.Invoke(qtyObj, new object[] { empty, false }); }
                    }
                    else if (empty > 0)
                    {
                        qtyObj = ItemQuantityCtor.Invoke(new object[] { empty, false });
                    }
                    if (qtyObj != null)
                    {
                        ownedDict[prefab] = qtyObj;
                    }
                }
            }
        }
#endif
    }
}
