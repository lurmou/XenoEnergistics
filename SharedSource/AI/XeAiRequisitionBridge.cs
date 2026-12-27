using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma;
using XenoEnergistics.Core;
using HarmonyLib;

namespace XenoEnergistics.AI
{
    /// <summary>
    /// Allows crew AI bots (AIObjectiveGetItem) to discover and requisition matching items stored
    /// in online XE ME Drive virtual storage (L1 & L2) when physical cabinets have no reachable match.
    /// Bots use an equipped/carried wireless terminal directly if available, or walk to the nearest
    /// reachable wired XE terminal before extracting into their inventory.
    /// </summary>
    public static class XeAiRequisitionBridge
    {
        private sealed class RequisitionState
        {
            public bool PendingSpawn;
            public double PendingSpawnSince;
            public AIObjectiveGoTo? GoToTerminal;
            public Item? TargetTerminal;
            public ushort TargetGridId;
            public XeItemKey TargetKey;
            public bool IsWireless;
            public double NextQueryTime;
            public int Attempts;
            public readonly HashSet<ushort> UnreachableTerminals = new HashSet<ushort>();
            public readonly HashSet<XeItemKey> RejectedKeys = new HashSet<XeItemKey>();
        }

        private static readonly FieldInfo? TargetItemField = AccessTools.Field(typeof(AIObjectiveGetItem), "targetItem");
        private static readonly FieldInfo? MoveToTargetField = AccessTools.Field(typeof(AIObjectiveGetItem), "moveToTarget");
        private static readonly FieldInfo? SpawnItemIfNotFoundField = AccessTools.Field(typeof(AIObjectiveGetItem), "spawnItemIfNotFound");
        private static readonly FieldInfo? ItemCandidatesField = AccessTools.Field(typeof(AIObjectiveGetItem), "itemCandidates");
        private static readonly FieldInfo? AbandonDelayField = AccessTools.Field(typeof(AIObjectiveGetItem), "abandonDelayIfItemNotFound");
        private static readonly MethodInfo? CheckItemMethod = AccessTools.Method(typeof(AIObjectiveGetItem), "CheckItem", new[] { typeof(Item) });

        private static readonly ConditionalWeakTable<AIObjectiveGetItem, RequisitionState> States =
            new ConditionalWeakTable<AIObjectiveGetItem, RequisitionState>();

        public static void Reset()
        {
            // Per-objective states are weakly keyed and naturally collected on round end;
            // nothing static persists across rounds.
        }

        public static bool OnHandlePotentialItemsPrefix(AIObjectiveGetItem __instance, float deltaTime)
        {
            if (!Authority.IsServerAuthority || XeServices.Storage == null || __instance == null)
            {
                return true;
            }

            if (__instance.Abandon || __instance.IsCompleted || __instance.IdentifiersOrTags == null || __instance.IdentifiersOrTags.Count == 0)
            {
                return true;
            }

            if (SpawnItemIfNotFoundField?.GetValue(__instance) is true)
            {
                return true;
            }

            if (TargetItemField?.GetValue(__instance) != null)
            {
                return true;
            }

            if (ItemCandidatesField?.GetValue(__instance) is ICollection candidates && candidates.Count > 0)
            {
                return true;
            }

            var actor = __instance.character;
            if (!XePermissionGuard.IsCharacterInteractionEligible(actor) ||
                !actor!.IsOnPlayerTeam ||
                actor.Submarine == null ||
                actor.AIController is not HumanAIController)
            {
                return true;
            }

            var state = States.GetOrCreateValue(__instance);

            if (state.PendingSpawn)
            {
                if ((Timing.TotalTime - state.PendingSpawnSince) < 5.0)
                {
                    KeepObjectiveAlive(__instance);
                    return false;
                }
                state.PendingSpawn = false;
                state.Attempts++;
                ClearTarget(state);
                state.NextQueryTime = Timing.TotalTime + 1.0;
            }

            if (state.GoToTerminal != null && !state.GoToTerminal.Abandon && !state.GoToTerminal.IsCompleted)
            {
                KeepObjectiveAlive(__instance);
                return false;
            }

            if (state.Attempts >= 3 || Timing.TotalTime < state.NextQueryTime)
            {
                return true;
            }

            if (state.TargetTerminal == null || state.TargetTerminal.Removed || state.TargetGridId == 0)
            {
                if (!XeServices.Storage.TryFindVirtualMatchForAi(
                    actor.Submarine,
                    actor,
                    __instance.IdentifiersOrTags,
                    __instance.ignoredIdentifiersOrTags,
                    __instance.AllowVariants,
                    __instance.TargetCondition,
                    __instance.RequireNonEmpty,
                    state.RejectedKeys,
                    state.UnreachableTerminals,
                    out ushort foundGridId,
                    out XeItemKey foundKey,
                    out Item? foundTerminal,
                    out bool foundWireless))
                {
                    state.NextQueryTime = Timing.TotalTime + 2.0;
                    return true;
                }

                state.TargetGridId = foundGridId;
                state.TargetKey = foundKey;
                state.TargetTerminal = foundTerminal;
                state.IsWireless = foundWireless;
            }

            var terminal = state.TargetTerminal;
            if (terminal == null || terminal.Removed)
            {
                ClearTarget(state);
                state.NextQueryTime = Timing.TotalTime + 1.0;
                return true;
            }

            if (!state.IsWireless && !actor.CanInteractWith(terminal, checkLinked: false))
            {
                var capturedTerminal = terminal;
                var goTo = new AIObjectiveGoTo(
                    capturedTerminal,
                    actor,
                    __instance.objectiveManager,
                    repeat: false,
                    __instance.AllowToFindDivingGear,
                    1f,
                    100f)
                {
                    IsFindDivingGearSubObjective = __instance.IsFindDivingGearSubObjective,
                    SpeakIfFails = false,
                    ForceWalkTemporarily = __instance.ForceWalkTemporarily,
                    ForceWalkPermanently = __instance.ForceWalkPermanently,
                    endNodeFilter = AIObjectiveGetItem.CreateEndNodeFilter(capturedTerminal)
                };

                goTo.Completed += () =>
                {
                    if (ReferenceEquals(state.GoToTerminal, goTo))
                    {
                        state.GoToTerminal = null;
                    }
                };
                goTo.Abandoned += () =>
                {
                    state.UnreachableTerminals.Add(capturedTerminal.ID);
                    if (ReferenceEquals(state.GoToTerminal, goTo))
                    {
                        state.GoToTerminal = null;
                    }
                    ClearTarget(state);
                    state.Attempts++;
                    state.NextQueryTime = Timing.TotalTime + 0.5;
                };

                state.GoToTerminal = goTo;
                __instance.AddSubObjective(goTo, addFirst: true);
                KeepObjectiveAlive(__instance);
                return false;
            }

            // Reached wired terminal or using carried wireless terminal: extract from XE cell
            ushort targetGridId = state.TargetGridId;
            XeItemKey targetKey = state.TargetKey;
            ushort targetTerminalId = terminal.ID;

            state.PendingSpawn = true;
            state.PendingSpawnSince = Timing.TotalTime;
            bool dispatched = XeServices.Storage.TryExtractVirtualForAi(
                targetGridId,
                targetTerminalId,
                actor,
                targetKey,
                __instance.TargetCondition,
                __instance.RequireNonEmpty,
                spawned => OnExtractedItemReady(__instance, state, actor, targetGridId, targetKey, spawned));

            if (!dispatched)
            {
                state.PendingSpawn = false;
                state.Attempts++;
                ClearTarget(state);
                state.NextQueryTime = Timing.TotalTime + 1.5;
                return true;
            }

            KeepObjectiveAlive(__instance);
            return false;
        }

        private static void OnExtractedItemReady(
            AIObjectiveGetItem objective,
            RequisitionState state,
            Character actor,
            ushort gridId,
            XeItemKey key,
            Item? spawned)
        {
            state.PendingSpawn = false;
            ClearTarget(state);

            if (spawned == null || spawned.Removed)
            {
                state.Attempts++;
                state.NextQueryTime = Timing.TotalTime + 1.0;
                return;
            }

            if (objective.Abandon || objective.IsCompleted || actor.Removed || actor.IsDead)
            {
                XeServices.Storage?.TryDepositMachineOutput(gridId, spawned, out _);
                return;
            }

            bool passedCheck = CheckItemMethod?.Invoke(objective, new object[] { spawned }) is bool ok && ok;
            if (!passedCheck)
            {
                state.RejectedKeys.Add(key);
                state.Attempts++;
                state.NextQueryTime = Timing.TotalTime + 0.5;
                XeServices.Storage?.TryDepositMachineOutput(gridId, spawned, out _);
                return;
            }

            // Success: reset failure attempt counter so ItemCount > 1 objectives can request more
            state.Attempts = 0;
            ISpatialEntity moveTarget = spawned.GetRootInventoryOwner() ?? (ISpatialEntity)spawned;
            TargetItemField?.SetValue(objective, spawned);
            MoveToTargetField?.SetValue(objective, moveTarget);
        }

        private static void KeepObjectiveAlive(AIObjectiveGetItem objective)
        {
            AbandonDelayField?.SetValue(objective, 5f);
        }

        private static void ClearTarget(RequisitionState state)
        {
            state.TargetTerminal = null;
            state.TargetGridId = 0;
            state.TargetKey = default;
            state.IsWireless = false;
        }
    }
}
