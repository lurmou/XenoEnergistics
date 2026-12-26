using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Barotrauma;
using HarmonyLib;

namespace XenoEnergistics.Core
{
    public readonly struct XeMineralHandoverPlan
    {
        public readonly int TotalEffectiveCollected;
        public readonly int TotalHandoverTarget;
        public readonly int VanillaAlreadyRemoving;
        public readonly int ExtraToRemove;

        public XeMineralHandoverPlan(
            int totalEffectiveCollected,
            int totalHandoverTarget,
            int vanillaAlreadyRemoving,
            int extraToRemove)
        {
            TotalEffectiveCollected = totalEffectiveCollected;
            TotalHandoverTarget = totalHandoverTarget;
            VanillaAlreadyRemoving = vanillaAlreadyRemoving;
            ExtraToRemove = extraToRemove;
        }
    }

    /// <summary>
    /// Bridges Barotrauma missions cleanly with XE virtual storage:
    /// 1) Protects entity-identity mission items (Salvage / Cargo) from being destroyed into virtual cells or machine inputs.
    /// 2) Tracks MineralMission cave-spawned ores deposited into player-sub virtual ME cells (and reclaimed back out),
    ///    so MineralMission completion, sonar labels, and resource handover percentages work seamlessly without ore-duping cheese.
    /// </summary>
    public static class XeMissionBridge
    {
        private sealed class MissionMineralLedger
        {
            public readonly Dictionary<Identifier, int> HarvestedToVirtualCount = new();
            public readonly Dictionary<Identifier, HashSet<Item>> ReclaimedPhysicalItems = new();
            public readonly HashSet<Item> RecordedOriginalItems = new();

            public bool HasAnyVirtualHarvest
            {
                get
                {
                    foreach (var kvp in HarvestedToVirtualCount)
                    {
                        if (kvp.Value > 0) { return true; }
                    }
                    return false;
                }
            }

            public bool HasAnyTrackedState => HasAnyVirtualHarvest || ReclaimedPhysicalItems.Count > 0;
        }

        private static readonly Type? MineralMissionType =
            AccessTools.TypeByName("Barotrauma.MineralMission");
        private static readonly FieldInfo? ResourceAmountsField =
            MineralMissionType != null ? AccessTools.Field(MineralMissionType, "resourceAmounts") : null;
        private static readonly FieldInfo? RelevantLevelResourcesField =
            MineralMissionType != null ? AccessTools.Field(MineralMissionType, "relevantLevelResources") : null;
        private static readonly FieldInfo? ResourceHandoverAmountField =
            MineralMissionType != null ? AccessTools.Field(MineralMissionType, "resourceHandoverAmount") : null;
        private static readonly MethodInfo? HasBeenCollectedMethod =
            MineralMissionType != null ? AccessTools.Method(MineralMissionType, "HasBeenCollected", new[] { typeof(Item) }) : null;

        private static readonly Dictionary<Mission, MissionMineralLedger> Ledgers = new();
        private static readonly Dictionary<Identifier, int> VirtualStockCache = new();
        private static readonly object[] ReusableItemArg = new object[1];
        private static int _cachedVirtualEpoch = -1;

        public static bool HasActiveMineralMissions
        {
            get
            {
                if (Authority.IsClientOnly || MineralMissionType == null) { return false; }
                var missions = GameMain.GameSession?.Missions;
                if (missions == null) { return false; }
                foreach (var m in missions)
                {
                    if (m != null && MineralMissionType.IsInstanceOfType(m)) { return true; }
                }
                return false;
            }
        }

        /// <summary>
        /// Pure test-friendly predicate for vanilla mission item protection flags.
        /// SalvageMission sets IsSalvageMissionItem; CargoMission tags items with Tags.CargoMissionItem ("cargomission").
        /// </summary>
        public static bool IsProtectedMissionItemFlags(bool isSalvageMissionItem, bool hasCargoMissionTag)
        {
            return isSalvageMissionItem || hasCargoMissionTag;
        }

        public static bool IsProtectedMissionItem(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            return IsProtectedMissionItemFlags(item.IsSalvageMissionItem, item.HasTag(Tags.CargoMissionItem));
        }

        /// <summary>
        /// Pure calculation of effective collected count combining physical collected items and virtual credits
        /// capped to both the actual virtual stock currently on player submarines and level-relevant mineral count.
        /// </summary>
        public static int ComputeEffectiveCollectedCount(
            int physicalCollected,
            int harvestedToVirtual,
            int virtualStockAvailable,
            int totalLevelRelevant)
        {
            int safePhysical = Math.Max(0, physicalCollected);
            int safeVirtual = Math.Min(Math.Max(0, harvestedToVirtual), Math.Max(0, virtualStockAvailable));
            int cap = Math.Max(0, totalLevelRelevant);
            return Math.Min(cap, safePhysical + safeVirtual);
        }

        /// <summary>
        /// Pure calculation of how many extra handover ores XE must consume at round end
        /// after vanilla MineralMission removes its own share of relevantLevelResources.
        /// </summary>
        public static XeMineralHandoverPlan ComputeMineralHandoverPlan(
            float resourceHandoverAmount,
            int vanillaPhysicalCount,
            int reclaimedPhysicalCount,
            int virtualCreditCount,
            int totalLevelRelevant)
        {
            float clampedHandover = Math.Clamp(resourceHandoverAmount, 0f, 1f);
            int safeVanilla = Math.Max(0, vanillaPhysicalCount);
            int safeReclaimed = Math.Max(0, reclaimedPhysicalCount);
            int safeVirtual = Math.Max(0, virtualCreditCount);
            int cap = Math.Max(0, totalLevelRelevant);

            int totalEffective = Math.Min(cap, safeVanilla + safeReclaimed + safeVirtual);
            int totalTarget = (int)MathF.Round(clampedHandover * totalEffective);
            int vanillaTarget = Math.Min(safeVanilla, (int)MathF.Round(clampedHandover * safeVanilla));
            int extra = Math.Max(0, totalTarget - vanillaTarget);

            return new XeMineralHandoverPlan(totalEffective, totalTarget, vanillaTarget, extra);
        }

        public static void Reset()
        {
            Ledgers.Clear();
            VirtualStockCache.Clear();
            _cachedVirtualEpoch = -1;
        }

        /// <summary>
        /// Called right before physical items are removed into a virtual cell on <paramref name="hostSubmarine"/>.
        /// </summary>
        public static void NotifyItemTreeDepositedToVirtualCell(Submarine? hostSubmarine, Item rootItem, IReadOnlyList<Item> subItems)
        {
            if (Authority.IsClientOnly || MineralMissionType == null || !XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(hostSubmarine)) { return; }
            var missions = GameMain.GameSession?.Missions;
            if (missions == null) { return; }

            List<Mission>? mineralMissions = null;
            foreach (var mission in missions)
            {
                if (mission != null && MineralMissionType.IsInstanceOfType(mission))
                {
                    mineralMissions ??= new List<Mission>(2);
                    mineralMissions.Add(mission);
                }
            }
            if (mineralMissions == null || mineralMissions.Count == 0) { return; }

            for (int i = 0; i < subItems.Count; i++)
            {
                RecordSingleItemDeposited(mineralMissions, subItems[i]);
            }
            RecordSingleItemDeposited(mineralMissions, rootItem);
        }

        /// <summary>
        /// Called when a virtual item is extracted back into a player submarine or crew inventory (not into machines).
        /// Converts 1 tracked virtual mineral credit back to a tracked physical item so withdrawing ores before docking keeps completion intact.
        /// </summary>
        public static void NotifyVirtualItemExtractedToWorld(Item? spawnedItem, Submarine? targetSubmarine, Character? actor)
        {
            if (Authority.IsClientOnly || spawnedItem == null || spawnedItem.Removed || spawnedItem.Prefab == null) { return; }
            if (!IsPlayerSubOrCrew(targetSubmarine, spawnedItem, actor)) { return; }
            if (Ledgers.Count == 0) { return; }

            PromoteExtractedItemRecursive(spawnedItem);
        }

        /// <summary>
        /// Called when crafting or deconstruction consumes virtual items from player-sub cells.
        /// Clamps HarvestedToVirtualCount down to remaining virtual stock on player submarines.
        /// </summary>
        public static void NotifyVirtualItemsConsumedByMachine(IEnumerable<Identifier> consumedIdentifiers)
        {
            if (Authority.IsClientOnly || consumedIdentifiers == null || Ledgers.Count == 0) { return; }

            foreach (var id in consumedIdentifiers)
            {
                if (id.IsEmpty) { continue; }
                int stock = GetCachedVirtualStockOnPlayerSubs(id);
                foreach (var ledger in Ledgers.Values)
                {
                    if (ledger.HarvestedToVirtualCount.TryGetValue(id, out int count) && count > stock)
                    {
                        ledger.HarvestedToVirtualCount[id] = Math.Max(0, stock);
                    }
                }
            }
        }

        public static void OnEnoughHaveBeenCollectedPostfix(Mission __instance, ref bool __result)
        {
            if (__instance == null || Authority.IsClientOnly) { return; }
            if (__result) { return; }
            if (!Ledgers.TryGetValue(__instance, out var ledger) || !ledger.HasAnyTrackedState) { return; }

            if (EvaluateEnoughCollectedWithVirtual(__instance, ledger))
            {
                __result = true;
            }
        }

        public static void OnAnyAreUncollectedPostfix(Mission __instance, IEnumerable<Item>? items, ref bool __result)
        {
            if (__instance == null || !__result || items == null || Authority.IsClientOnly) { return; }
            if (!Ledgers.TryGetValue(__instance, out var ledger) || !ledger.HasAnyVirtualHarvest) { return; }
            if (HasBeenCollectedMethod == null) { return; }

            foreach (var item in items)
            {
                if (item == null) { continue; }
                if (InvokeHasBeenCollected(__instance, item)) { continue; }

                if (item.Removed &&
                    item.Prefab != null &&
                    ledger.RecordedOriginalItems.Contains(item) &&
                    GetVirtualCreditForIdentifier(ledger, item.Prefab.Identifier) > 0)
                {
                    continue;
                }

                // Still at least one genuinely uncollected mineral in this cluster.
                return;
            }

            __result = false;
        }

        public static void OnEndMissionSpecificPrefix(
            Mission __instance,
            bool completed,
            out Dictionary<Identifier, int>? __state)
        {
            __state = null;
            if (__instance == null || !completed || Authority.IsClientOnly) { return; }
            if (!Ledgers.TryGetValue(__instance, out var ledger) || !ledger.HasAnyTrackedState) { return; }

            var relevant = GetRelevantLevelResources(__instance);
            if (relevant == null || relevant.Count == 0 || HasBeenCollectedMethod == null) { return; }

            float handoverRatio = GetResourceHandoverAmount(__instance);
            if (handoverRatio <= 0f) { return; }

            var extraDeficits = new Dictionary<Identifier, int>();
            foreach (var kvp in relevant)
            {
                Identifier id = kvp.Key;
                Item[] levelArr = kvp.Value;
                if (levelArr == null || levelArr.Length == 0) { continue; }

                int vanillaPhys = 0;
                for (int i = 0; i < levelArr.Length; i++)
                {
                    if (InvokeHasBeenCollected(__instance, levelArr[i]))
                    {
                        vanillaPhys++;
                    }
                }

                int reclaimedPhys = CountCollectedReclaimed(__instance, ledger, id);
                int virtualCredit = GetVirtualCreditForIdentifier(ledger, id);
                var plan = ComputeMineralHandoverPlan(handoverRatio, vanillaPhys, reclaimedPhys, virtualCredit, levelArr.Length);
                if (plan.ExtraToRemove > 0)
                {
                    extraDeficits[id] = plan.ExtraToRemove;
                }
            }

            if (extraDeficits.Count > 0)
            {
                __state = extraDeficits;
            }
        }

        public static void OnEndMissionSpecificPostfix(
            Mission __instance,
            bool completed,
            Dictionary<Identifier, int>? __state)
        {
            if (__instance == null || !completed || __state == null || __state.Count == 0 || Authority.IsClientOnly) { return; }
            if (!Ledgers.TryGetValue(__instance, out var ledger)) { return; }

            foreach (var kvp in __state)
            {
                Identifier id = kvp.Key;
                int remaining = kvp.Value;
                if (remaining <= 0) { continue; }

                // 1. First consume from reclaimed physical ores brought back into player sub / crew
                if (ledger.ReclaimedPhysicalItems.TryGetValue(id, out var reclaimedSet) && reclaimedSet.Count > 0 && HasBeenCollectedMethod != null)
                {
                    var toRemove = new List<Item>();
                    foreach (var it in reclaimedSet)
                    {
                        if (remaining <= 0) { break; }
                        if (it != null && !it.Removed && InvokeHasBeenCollected(__instance, it))
                        {
                            toRemove.Add(it);
                            remaining--;
                        }
                    }

                    for (int i = 0; i < toRemove.Count; i++)
                    {
                        reclaimedSet.Remove(toRemove[i]);
                        toRemove[i].Remove();
                    }
                }

                // 2. Consume remaining handover ores directly from player-sub virtual ME cells (syncing payload before SaveGame)
                if (remaining > 0 && XeServices.Storage is Storage.XeStorageService storageService)
                {
                    int consumed = storageService.TryConsumeVirtualForMission(id, remaining);
                    if (consumed > 0 && ledger.HarvestedToVirtualCount.TryGetValue(id, out int tracked))
                    {
                        ledger.HarvestedToVirtualCount[id] = Math.Max(0, tracked - consumed);
                    }
                }
            }
        }

        private static void RecordSingleItemDeposited(List<Mission> mineralMissions, Item? item)
        {
            if (item == null || item.Removed || item.Prefab == null) { return; }
            Identifier id = item.Prefab.Identifier;

            for (int m = 0; m < mineralMissions.Count; m++)
            {
                var mission = mineralMissions[m];
                var relevant = GetRelevantLevelResources(mission);
                if (relevant == null || !relevant.TryGetValue(id, out var levelArr) || levelArr == null || levelArr.Length == 0)
                {
                    continue;
                }

                var ledger = GetOrCreateLedger(mission);
                bool isReclaimed = ledger.ReclaimedPhysicalItems.TryGetValue(id, out var reclaimedSet) && reclaimedSet.Remove(item);
                bool isOriginal = !isReclaimed && ContainsItemReference(levelArr, item) && ledger.RecordedOriginalItems.Add(item);

                if (isReclaimed || isOriginal)
                {
                    ledger.HarvestedToVirtualCount.TryGetValue(id, out int cur);
                    ledger.HarvestedToVirtualCount[id] = Math.Min(levelArr.Length, cur + 1);
                }
            }
        }

        private static void PromoteExtractedItemRecursive(Item item)
        {
            if (item == null || item.Removed || item.Prefab == null) { return; }

            Identifier id = item.Prefab.Identifier;
            foreach (var kvp in Ledgers)
            {
                var ledger = kvp.Value;
                if (!ledger.HarvestedToVirtualCount.TryGetValue(id, out int credit) || credit <= 0)
                {
                    continue;
                }

                ledger.HarvestedToVirtualCount[id] = credit - 1;
                if (!ledger.ReclaimedPhysicalItems.TryGetValue(id, out var set))
                {
                    set = new HashSet<Item>();
                    ledger.ReclaimedPhysicalItems[id] = set;
                }
                set.Add(item);
                // Single-ledger credit: 1 extracted ore maps back to 1 mission ledger only.
                break;
            }

            if (item.OwnInventory is { } own && !own.IsEmpty())
            {
                foreach (var child in own.AllItems)
                {
                    PromoteExtractedItemRecursive(child);
                }
            }
        }

        private static bool EvaluateEnoughCollectedWithVirtual(Mission mission, MissionMineralLedger ledger)
        {
            var amounts = GetResourceAmounts(mission);
            var relevant = GetRelevantLevelResources(mission);
            if (amounts == null || amounts.Count == 0 || relevant == null || HasBeenCollectedMethod == null)
            {
                return false;
            }

            foreach (var req in amounts)
            {
                Identifier id = req.Key;
                if (!relevant.TryGetValue(id, out var levelArr) || levelArr == null)
                {
                    return false;
                }

                int physicalCount = 0;
                for (int i = 0; i < levelArr.Length; i++)
                {
                    if (InvokeHasBeenCollected(mission, levelArr[i]))
                    {
                        physicalCount++;
                    }
                }
                physicalCount += CountCollectedReclaimed(mission, ledger, id);

                int virtualCredit = GetVirtualCreditForIdentifier(ledger, id);
                int effective = Math.Min(levelArr.Length, physicalCount + virtualCredit);
                if (effective < req.Value)
                {
                    return false;
                }
            }

            return true;
        }

        private static int CountCollectedReclaimed(Mission mission, MissionMineralLedger ledger, Identifier id)
        {
            if (HasBeenCollectedMethod == null ||
                !ledger.ReclaimedPhysicalItems.TryGetValue(id, out var reclaimedSet) ||
                reclaimedSet.Count == 0)
            {
                return 0;
            }

            int count = 0;
            foreach (var item in reclaimedSet)
            {
                if (item != null && !item.Removed && InvokeHasBeenCollected(mission, item))
                {
                    count++;
                }
            }
            return count;
        }

        private static int GetVirtualCreditForIdentifier(MissionMineralLedger ledger, Identifier id)
        {
            if (!ledger.HarvestedToVirtualCount.TryGetValue(id, out int harvested) || harvested <= 0)
            {
                return 0;
            }

            int stock = GetCachedVirtualStockOnPlayerSubs(id);
            return Math.Min(harvested, stock);
        }

        private static int GetCachedVirtualStockOnPlayerSubs(Identifier id)
        {
            if (XeServices.Storage is not Storage.XeStorageService storageService)
            {
                return 0;
            }

            int epoch = storageService.VirtualStorageEpoch;
            if (_cachedVirtualEpoch != epoch)
            {
                VirtualStockCache.Clear();
                _cachedVirtualEpoch = epoch;
            }

            if (VirtualStockCache.TryGetValue(id, out int cached))
            {
                return cached;
            }

            int liveCount = storageService.CountPlayerSubVirtualStock(id);
            VirtualStockCache[id] = liveCount;
            return liveCount;
        }

        private static MissionMineralLedger GetOrCreateLedger(Mission mission)
        {
            if (!Ledgers.TryGetValue(mission, out var ledger))
            {
                ledger = new MissionMineralLedger();
                Ledgers[mission] = ledger;
            }
            return ledger;
        }

        private static bool ContainsItemReference(Item[] array, Item target)
        {
            for (int i = 0; i < array.Length; i++)
            {
                if (ReferenceEquals(array[i], target)) { return true; }
            }
            return false;
        }

        private static bool IsPlayerSubOrCrew(Submarine? targetSub, Item spawnedItem, Character? actor)
        {
            if (XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(targetSub) ||
                XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(spawnedItem.Submarine) ||
                XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(actor?.Submarine))
            {
                return true;
            }

            CharacterTeamType playerTeam = Submarine.MainSub?.TeamID is { } mainTeam && mainTeam != CharacterTeamType.None
                ? mainTeam
                : CharacterTeamType.Team1;

            if (actor?.TeamID == playerTeam)
            {
                return true;
            }

            return spawnedItem.GetRootInventoryOwner() is Character owner && owner.TeamID == playerTeam;
        }

        private static Dictionary<Identifier, int>? GetResourceAmounts(Mission mission)
        {
            return ResourceAmountsField?.GetValue(mission) as Dictionary<Identifier, int>;
        }

        private static Dictionary<Identifier, Item[]>? GetRelevantLevelResources(Mission mission)
        {
            return RelevantLevelResourcesField?.GetValue(mission) as Dictionary<Identifier, Item[]>;
        }

        private static float GetResourceHandoverAmount(Mission mission)
        {
            object? val = ResourceHandoverAmountField?.GetValue(mission);
            return val is float f ? f : 0f;
        }

        private static bool InvokeHasBeenCollected(Mission mission, Item item)
        {
            if (HasBeenCollectedMethod == null || item == null) { return false; }
            ReusableItemArg[0] = item;
            object? res = HasBeenCollectedMethod.Invoke(mission, ReusableItemArg);
            ReusableItemArg[0] = null!;
            return res is true;
        }
    }
}
