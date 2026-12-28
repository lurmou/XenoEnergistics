using System;
using System.Collections.Generic;
using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using XenoEnergistics.Protocol;
using XenoEnergistics.Storage;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace XenoEnergistics.Automation
{
    /// <summary>
    /// Server-authoritative XE crafting & deconstruction automation engine.
    /// Executes real jobs on connected XeAutoAssemblerComponent, vanilla Fabricator,
    /// and vanilla Deconstructor machines (0 XP, fixed Q0 quality, zero void crafting).
    /// </summary>
    public sealed partial class XeAutomationService : IAutomationService
    {
        public const int MaxActiveJobsPerGrid = 24;
        public const int MaxAutoRuleJobsPerGrid = 4;
        public const int MaxCraftOrderCount = 999;
        private const float DispatchIntervalSeconds = 0.15f;
        private const float StagingTimeoutSeconds = 3.0f;
        private const float OrphanSweepIntervalSeconds = 1.0f;
        private const float AutoRuleSweepIntervalSeconds = 2.5f;
        private const int GlobalAutoRefillRuleId = -1;
        private const int BusAutoCraftRuleId = -2;

        private static readonly FieldInfo? DeconProgressField = AccessTools.Field(typeof(Deconstructor), "progressState");

        private readonly List<XeAutomationJob> _jobs = new();
        private readonly Dictionary<int, float> _retryCooldowns = new();
        private readonly Dictionary<ushort, List<XeAutoRule>> _debugRulesByGrid = new();
        private readonly Dictionary<ushort, int> _debugRuleRevByGrid = new();
        public static readonly int[] AutoRefillThresholdPresets = { 0, 20, 50, 99 };

        public static int NormalizeAutoRefillThresholdPct(int pct)
        {
            return Math.Clamp(pct, 0, 99);
        }

        public static int NextAutoRefillThresholdPreset(int currentPct)
        {
            for (int i = 0; i < AutoRefillThresholdPresets.Length; i++)
            {
                if (currentPct < AutoRefillThresholdPresets[i])
                {
                    return AutoRefillThresholdPresets[i];
                }
            }
            return AutoRefillThresholdPresets[0];
        }

        private readonly Dictionary<ushort, bool> _debugAutoRefillEmptyByGrid = new();
        private readonly Dictionary<ushort, int> _debugAutoRefillThresholdByGrid = new();
        private readonly Dictionary<(ushort GridId, int RuleId), (double RetryAfter, float Delay)> _autoRuleBackoff = new();
        private readonly Dictionary<(ushort GridId, Identifier Id, int SourceKind), (double RetryAfter, float Delay)> _dynamicAutoBackoff = new();
        private readonly Dictionary<(ushort GridId, int RuleId), (XeAutoRuleStatus Status, List<XeMissingMaterial> Missing)> _autoRuleEval = new();
        private readonly Dictionary<ushort, List<XeMissingMaterial>> _dynamicAutoDeficits = new();
        private readonly Dictionary<ushort, (int InvVersion, string RulesSig, bool AutoRefillEmpty, int AutoRefillThresholdPct, bool HasDecon, int ActiveTotal, int ActiveAuto, int FabCount, double NextWakeTime)> _lastSweepSigByGrid = new();

        private int _nextJobId = 1;
        private int _nextGroupId = 1;
        private float _dispatchAccum;
        private float _orphanSweepAccum;
        private float _autoRuleSweepAccum;

        public event Action<ushort, bool>? OnAssemblerActiveChanged;

        public static int ComputeBalancedBatchSize(int remainingItems, int idleMachineCount, int machineCapacity)
        {
            if (remainingItems <= 0 || machineCapacity <= 0) { return 0; }
            int machines = Math.Max(1, idleMachineCount);
            int balanced = (int)Math.Ceiling((double)remainingItems / machines);
            return Math.Clamp(balanced, 1, Math.Min(remainingItems, machineCapacity));
        }

        public void Reset()
        {
            // AE2 PatternProvider / CraftingCPU invariant:
            // Never transfer machine items back into virtual cells during RoundEnd/Reset.
            // Barotrauma's GameSession.EndRound() flushes Entity.Spawner.ProcessAll() BEFORE firing
            // PluginRoundEndedDelegate, so moving items into virtual cells here would leave unremoved
            // physical entities on the submarine at SaveGame time (duplicating items).
            // Instead, release & unlock machines without cross-storage mutation so vanilla submarine
            // persistence saves all WorkChamber / Input / Output items losslessly, and
            // SweepStrandedAssemblers() re-ingests them automatically once the grid boots next round.
            for (int i = 0; i < _jobs.Count; i++)
            {
                ReleaseAllWorkers(_jobs[i], attemptReturnItems: false);
            }

            _jobs.Clear();
            _retryCooldowns.Clear();
            _debugRulesByGrid.Clear();
            _debugRuleRevByGrid.Clear();
            _debugAutoRefillEmptyByGrid.Clear();
            _debugAutoRefillThresholdByGrid.Clear();
            _autoRuleBackoff.Clear();
            _dynamicAutoBackoff.Clear();
            _autoRuleEval.Clear();
            _dynamicAutoDeficits.Clear();
            _lastSweepSigByGrid.Clear();
            _nextJobId = 1;
            _nextGroupId = 1;
            _dispatchAccum = 0f;
            _orphanSweepAccum = 0f;
            _autoRuleSweepAccum = 0f;
            XeRecipeCatalog.Invalidate();
        }

        public void OnItemRemoved(Item item)
        {
            if (item == null || item.ID == 0 || _jobs.Count == 0) { return; }

            ushort id = item.ID;
            for (int i = _jobs.Count - 1; i >= 0; i--)
            {
                var job = _jobs[i];
                bool removedAny = false;
                for (int w = job.Workers.Count - 1; w >= 0; w--)
                {
                    if (job.Workers[w].MachineId == id)
                    {
                        job.Workers.RemoveAt(w);
                        removedAny = true;
                    }
                }

                if (removedAny)
                {
                    SyncJobAggregateState(job);
                    _dispatchAccum = DispatchIntervalSeconds;
                }
            }
        }

        public bool IsMachineBusyByAutomation(ushort machineId)
        {
            if (machineId == 0 || _jobs.Count == 0) { return false; }
            for (int i = 0; i < _jobs.Count; i++)
            {
                var workers = _jobs[i].Workers;
                for (int w = 0; w < workers.Count; w++)
                {
                    if (workers[w].MachineId == machineId) { return true; }
                }
            }
            return false;
        }

        public int GetActiveJobCount(ushort gridId)
        {
            if (gridId == 0) { return 0; }
            int count = 0;
            for (int i = 0; i < _jobs.Count; i++)
            {
                if (_jobs[i].GridId == gridId) { count++; }
            }
            return count;
        }

        public IReadOnlyList<string> GetActiveJobBriefs(ushort gridId, int maxEntries = 5)
        {
            if (gridId == 0 || _jobs.Count == 0 || maxEntries <= 0) { return Array.Empty<string>(); }
            var list = new List<string>(Math.Min(maxEntries, _jobs.Count));
            for (int i = 0; i < _jobs.Count && list.Count < maxEntries; i++)
            {
                var j = _jobs[i];
                if (j.GridId != gridId) { continue; }
                string name = ItemPrefab.Prefabs != null && ItemPrefab.Prefabs.TryGet(j.TargetIdentifier, out var prefab) && !string.IsNullOrWhiteSpace(prefab.Name?.Value)
                    ? prefab.Name.Value
                    : j.TargetIdentifier.Value;
                int pct = (int)MathF.Round(Math.Clamp(j.Progress, 0f, 1f) * 100f);
                string tag = j.TotalCycles > 1 ? $"{j.CompletedCycles}/{j.TotalCycles}" : $"{pct}%";
                list.Add($"{name} ({tag})");
            }
            return list;
        }

        public IReadOnlyList<string> GetActiveJobDiagnostics(ushort gridId)
        {
            if (gridId == 0 || _jobs.Count == 0) { return Array.Empty<string>(); }
            var list = new List<string>();
            for (int i = 0; i < _jobs.Count; i++)
            {
                var j = _jobs[i];
                if (j.GridId != gridId) { continue; }
                string diagPart = string.IsNullOrWhiteSpace(j.LastDiagnostic) ? string.Empty : $" | {j.LastDiagnostic}";
                list.Add($"Job #{j.JobId} [{j.Kind}] {j.TargetIdentifier} ({j.CompletedCycles}/{j.TotalCycles}) State={j.State} Key={j.StatusKey} Workers={j.Workers.Count} Mach=#{j.AssignedMachineId}{diagPart}");
            }
            return list;
        }

        private static void RecordJobDiagnostic(XeAutomationJob job, string diagnostic)
        {
            if (string.Equals(job.LastDiagnostic, diagnostic, StringComparison.Ordinal))
            {
                return;
            }
            job.LastDiagnostic = diagnostic;
            if (!string.IsNullOrWhiteSpace(diagnostic))
            {
                XeConsoleCommands.LogDiagnostic(
                    $"[XE-AUTO] Job #{job.JobId} ({job.TargetIdentifier}, Grid #{job.GridId}): {diagnostic}",
                    Color.Yellow);
            }
        }

        private static bool HasCompatibleDeconstructEntry(XeGridSnapshot grid, ItemPrefab prefab)
        {
            foreach (var entry in prefab.DeconstructItems)
            {
                if (entry.RequiredOtherItem is { Length: > 0 }) { continue; }
                if (entry.RequiredDeconstructor.Length == 0) { return true; }
                for (int i = 0; i < grid.OnlineDeconstructorIds.Count; i++)
                {
                    if (Entity.FindEntityByID(grid.OnlineDeconstructorIds[i]) is Item deconItem &&
                        XeLinkerComponent.IsVanillaDeconstructor(deconItem) &&
                        XeLinkerComponent.MatchesDeconstructRequirement(deconItem, entry))
                    {
                        return true;
                    }
                }
                for (int i = 0; i < grid.OnlineAssemblerIds.Count; i++)
                {
                    if (Entity.FindEntityByID(grid.OnlineAssemblerIds[i]) is Item asmItem &&
                        !asmItem.Removed &&
                        asmItem.GetComponent<XeAutoAssemblerComponent>() is { SupportsDeconstruct: true } &&
                        XeLinkerComponent.MatchesDeconstructRequirement(asmItem, entry))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        public IReadOnlySet<Identifier> GetGridSupportedFabricatorIds(ushort gridId)
        {
            var result = new HashSet<Identifier>();
            var grid = XeServices.Network?.GetGridById(gridId);
            if (grid == null || !grid.IsOnline)
            {
                return result;
            }

            for (int i = 0; i < grid.OnlineAssemblerIds.Count; i++)
            {
                var item = Entity.FindEntityByID(grid.OnlineAssemblerIds[i]) as Item;
                var assembler = item != null && !item.Removed ? item.GetComponent<XeAutoAssemblerComponent>() : null;
                if (assembler == null || (!XeDebugMode.Enabled && !assembler.HasEffectivePower)) { continue; }
                var supported = assembler.GetSupportedFabricatorIdentifiers();
                for (int j = 0; j < supported.Count; j++)
                {
                    result.Add(supported[j]);
                }
            }

            for (int i = 0; i < grid.OnlineFabricatorIds.Count; i++)
            {
                var item = Entity.FindEntityByID(grid.OnlineFabricatorIds[i]) as Item;
                var fab = item != null && !item.Removed ? item.GetComponent<Fabricator>() : null;
                if (fab == null || !fab.HasPower) { continue; }
                XeLinkerComponent.CollectFabricatorMatchKeys(item, result);
            }

            return result;
        }

        public XeCommandResult ExecuteCraftOrder(
            Character? actor,
            ushort terminalId,
            uint recipeHash,
            Identifier targetId,
            int count,
            bool autoCraftSubItems)
        {
            if (!ValidateTerminalGrid(actor, terminalId, out var grid, out var fail))
            {
                return fail;
            }

            if (actor != null && !(XeServices.Network?.HasCraftPermission(actor, grid!.GridId) ?? true))
            {
                return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
            }

            if (count <= 0 || count > MaxCraftOrderCount)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            XeRecipeSpec? spec = null;
            if (recipeHash != 0 && XeRecipeCatalog.TryGetSpec(recipeHash, out var byHash))
            {
                spec = byHash;
            }
            else if (!targetId.IsEmpty)
            {
                var list = XeRecipeCatalog.GetSpecsForTarget(targetId);
                if (list.Count > 0) { spec = list[0]; }
            }

            if (spec == null || !ItemPrefab.Prefabs.TryGet(spec.TargetIdentifier, out var targetPrefab) || targetPrefab == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            if (spec.RequiresRecipe && !VanillaFabricatorAdapter.AnyCrewHasRecipe(actor, targetPrefab))
            {
                return XeCommandResult.Fail(XeResultCode.RecipeLocked, "xe.result.recipelocked");
            }

            var supportedTypes = GetGridSupportedFabricatorIds(grid!.GridId);
            if (!XeCraftingPlanner.IsRecipeSupported(spec, supportedTypes))
            {
                return XeCommandResult.Fail(XeResultCode.NoCompatibleMachine, "xe.result.nocompatiblemachine");
            }

            var storage = XeServices.Storage;
            if (storage == null)
            {
                return XeCommandResult.Fail(XeResultCode.NetworkOffline, "xe.result.networkoffline");
            }

            int activeOnGrid = GetActiveJobCount(grid.GridId);

            if (autoCraftSubItems)
            {
                var usableStock = storage.GetUsableItemCountsByIdentifier(grid.GridId, excludeAiLocked: true);
                var totalStock = storage.GetTotalItemCountsByIdentifier(grid.GridId, excludeAiLocked: true);
                var conditionStock = BuildConditionStockMap(grid.GridId, storage, totalStock);
                bool IsUnlocked(XeRecipeSpec s) =>
                    !s.RequiresRecipe ||
                    (ItemPrefab.Prefabs.TryGet(s.TargetIdentifier, out var p) &&
                     p != null &&
                     VanillaFabricatorAdapter.AnyCrewHasRecipe(actor, p));

                var plan = XeCraftingPlanner.PlanCraft(
                    spec,
                    count,
                    XeRecipeCatalog.GetSpecsByTarget(),
                    totalStock,
                    supportedTypes,
                    isRecipeUnlocked: IsUnlocked,
                    usableOnlyStock: usableStock,
                    conditionStock: conditionStock);

                if (!plan.CanCraft)
                {
                    bool missingUnlockedSubRecipe = plan.Missing.Count > 0 && XeRecipeCatalog.GetSpecsForTarget(plan.Missing[0].Identifier) is { Count: > 0 } lockedCands && lockedCands[0].RequiresRecipe && !IsUnlocked(lockedCands[0]);
                    return missingUnlockedSubRecipe
                        ? XeCommandResult.Fail(XeResultCode.RecipeLocked, "xe.result.recipelocked")
                        : XeCommandResult.Fail(XeResultCode.MissingIngredients, "xe.result.missingingredients");
                }

                if (activeOnGrid + plan.Steps.Count > MaxActiveJobsPerGrid)
                {
                    return XeCommandResult.Fail(XeResultCode.QueueFull, "xe.result.queuefull");
                }

                int groupId = _nextGroupId++;
                var stepJobsByTarget = new Dictionary<Identifier, List<int>>();
                for (int i = 0; i < plan.Steps.Count; i++)
                {
                    var step = plan.Steps[i];
                    var stepJob = new XeAutomationJob
                    {
                        JobId = _nextJobId++,
                        OrderGroupId = groupId,
                        GridId = grid.GridId,
                        SourceTerminalId = terminalId,
                        Kind = XeJobKind.Craft,
                        State = XeJobState.Queued,
                        RecipeHash = step.RecipeHash,
                        TargetIdentifier = step.TargetIdentifier,
                        TotalCycles = step.CraftCycles,
                        StatusKey = "xe.job.queued"
                    };

                    if (XeRecipeCatalog.TryGetSpec(step.RecipeHash, out var stepSpec))
                    {
                        for (int k = 0; k < stepSpec.Ingredients.Count; k++)
                        {
                            var ing = stepSpec.Ingredients[k];
                            AddPrerequisiteTargetJobs(ing.DefaultItem, stepJobsByTarget, stepJob.PrerequisiteJobIds);
                            for (int a = 0; a < ing.AcceptedIdentifiers.Count; a++)
                            {
                                AddPrerequisiteTargetJobs(ing.AcceptedIdentifiers[a], stepJobsByTarget, stepJob.PrerequisiteJobIds);
                            }
                        }
                    }

                    _jobs.Add(stepJob);
                    if (!stepJobsByTarget.TryGetValue(step.TargetIdentifier, out var list))
                    {
                        list = new List<int>(2);
                        stepJobsByTarget[step.TargetIdentifier] = list;
                    }
                    list.Add(stepJob.JobId);
                }

                _dispatchAccum = DispatchIntervalSeconds;
                return XeCommandResult.Ok(plan.Steps.Count, "xe.msg.craftqueued");
            }
            else
            {
                int cycles = (int)Math.Ceiling((double)count / spec.OutputAmount);
                if (activeOnGrid + 1 > MaxActiveJobsPerGrid)
                {
                    return XeCommandResult.Fail(XeResultCode.QueueFull, "xe.result.queuefull");
                }

                _jobs.Add(new XeAutomationJob
                {
                    JobId = _nextJobId++,
                    OrderGroupId = _nextGroupId++,
                    GridId = grid.GridId,
                    SourceTerminalId = terminalId,
                    Kind = XeJobKind.Craft,
                    State = XeJobState.Queued,
                    RecipeHash = spec.RecipeHash,
                    TargetIdentifier = spec.TargetIdentifier,
                    TotalCycles = cycles,
                    StatusKey = "xe.job.queued"
                });

                _dispatchAccum = DispatchIntervalSeconds;
                return XeCommandResult.Ok(cycles, "xe.msg.craftqueued");
            }
        }

        public XeCommandResult ExecuteDeconstructOrder(
            Character? actor,
            ushort terminalId,
            XeItemKey key,
            int count)
        {
            if (!ValidateTerminalGrid(actor, terminalId, out var grid, out var fail))
            {
                return fail;
            }

            if (actor != null && !(XeServices.Network?.HasCraftPermission(actor, grid!.GridId) ?? true))
            {
                return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
            }

            if (count <= 0 || key.Identifier.IsEmpty)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            bool anyDecon = grid!.OnlineDeconstructorIds.Count > 0 || HasAnyAutoDeconstructor(grid);
            if (!anyDecon)
            {
                return XeCommandResult.Fail(XeResultCode.NoCompatibleMachine, "xe.result.nocompatiblemachine");
            }

            if (!HasPoweredDeconstructor(grid))
            {
                return XeCommandResult.Fail(XeResultCode.NoPower, "xe.result.nopower");
            }

            if (!ItemPrefab.Prefabs.TryGet(key.Identifier, out var prefab) ||
                prefab == null ||
                !prefab.AllowDeconstruct ||
                prefab.DeconstructItems.IsEmpty ||
                !HasCompatibleDeconstructEntry(grid, prefab))
            {
                return XeCommandResult.Fail(XeResultCode.NotDeconstructable, "xe.result.notdeconstructable");
            }

            if (GetActiveJobCount(grid.GridId) >= MaxActiveJobsPerGrid)
            {
                return XeCommandResult.Fail(XeResultCode.QueueFull, "xe.result.queuefull");
            }

            var storage = XeServices.Storage;
            if (storage == null)
            {
                return XeCommandResult.Fail(XeResultCode.NetworkOffline, "xe.result.networkoffline");
            }

            int available = storage.GetSafeDeconstructableCount(grid.GridId, key);
            if (available <= 0)
            {
                if (storage.IsKeyAiLocked(grid.GridId, key))
                {
                    return XeCommandResult.Fail(XeResultCode.AccessDenied, "xe.result.accessdenied");
                }
                int rawTotal = 0;
                var entries = storage.GetAggregatedEntries(grid.GridId);
                for (int i = 0; i < entries.Count; i++)
                {
                    if (entries[i].Key == key)
                    {
                        rawTotal = entries[i].TotalCount;
                        break;
                    }
                }
                return rawTotal > 0
                    ? XeCommandResult.Fail(XeResultCode.ItemNotEmpty, "xe.result.itemnotempty")
                    : XeCommandResult.Fail(XeResultCode.ItemNotFound, "xe.result.itemnotfound");
            }

            int targetCount = Math.Min(count, available);
            _jobs.Add(new XeAutomationJob
            {
                JobId = _nextJobId++,
                OrderGroupId = _nextGroupId++,
                GridId = grid.GridId,
                SourceTerminalId = terminalId,
                Kind = XeJobKind.Deconstruct,
                State = XeJobState.Queued,
                DeconstructKey = key,
                TargetIdentifier = key.Identifier,
                TotalCycles = targetCount,
                StatusKey = "xe.job.queued"
            });

            _dispatchAccum = DispatchIntervalSeconds;
            return XeCommandResult.Ok(targetCount, "xe.msg.deconstructqueued");
        }

        public XeCommandResult ExecuteCancelJob(Character? actor, ushort terminalId, int jobId)
        {
            if (!ValidateTerminalGrid(actor, terminalId, out var grid, out var fail))
            {
                return fail;
            }

            if (actor != null && !(XeServices.Network?.HasCraftPermission(actor, grid!.GridId) ?? true))
            {
                return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
            }

            var toCancel = new HashSet<int>();
            for (int i = 0; i < _jobs.Count; i++)
            {
                if (_jobs[i].JobId == jobId && _jobs[i].GridId == grid!.GridId)
                {
                    toCancel.Add(jobId);
                    break;
                }
            }

            if (toCancel.Count == 0)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            bool added;
            do
            {
                added = false;
                for (int i = 0; i < _jobs.Count; i++)
                {
                    var j = _jobs[i];
                    if (j.GridId != grid!.GridId || j.PrerequisiteJobIds.Count == 0) { continue; }
                    for (int p = 0; p < j.PrerequisiteJobIds.Count; p++)
                    {
                        if (toCancel.Contains(j.PrerequisiteJobIds[p]))
                        {
                            if (toCancel.Add(j.JobId))
                            {
                                added = true;
                            }
                            break;
                        }
                    }
                }
            } while (added);

            for (int i = _jobs.Count - 1; i >= 0; i--)
            {
                var j = _jobs[i];
                if (!toCancel.Contains(j.JobId)) { continue; }
                ReleaseAllWorkers(j, attemptReturnItems: true);
                RemoveJobAt(i);
            }

            return XeCommandResult.Ok(toCancel.Count, "xe.msg.jobcancelled");
        }

        public XeCommandResult ExecuteCancelAllJobs(Character? actor, ushort terminalId)
        {
            if (!ValidateTerminalGrid(actor, terminalId, out var grid, out var fail))
            {
                return fail;
            }

            if (actor != null && !(XeServices.Network?.HasCraftPermission(actor, grid!.GridId) ?? true))
            {
                return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
            }

            int cancelled = 0;
            for (int i = _jobs.Count - 1; i >= 0; i--)
            {
                var j = _jobs[i];
                if (j.GridId != grid!.GridId) { continue; }
                ReleaseAllWorkers(j, attemptReturnItems: true);
                RemoveJobAt(i);
                cancelled++;
            }

            return cancelled > 0
                ? XeCommandResult.Ok(cancelled, "xe.msg.queuecleared")
                : XeCommandResult.Ok(0, "xe.msg.queuecleared");
        }

        public XeCommandResult ExecuteEjectJobOutput(Character? actor, ushort terminalId, int jobId)
        {
            if (!ValidateTerminalGrid(actor, terminalId, out var grid, out var fail))
            {
                return fail;
            }

            if (actor != null && !(XeServices.Network?.HasCraftPermission(actor, grid!.GridId) ?? true))
            {
                return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
            }

            int ejectedTotal = 0;
            for (int i = _jobs.Count - 1; i >= 0; i--)
            {
                var job = _jobs[i];
                if (job.GridId != grid!.GridId) { continue; }
                if (jobId > 0 && job.JobId != jobId) { continue; }

                bool modified = false;
                for (int w = job.Workers.Count - 1; w >= 0; w--)
                {
                    var worker = job.Workers[w];
                    if (worker.State != XeJobState.WaitingStorage && worker.State != XeJobState.Collecting) { continue; }
                    if (Entity.FindEntityByID(worker.MachineId) is not Item machineItem || machineItem.Removed) { continue; }

                    int ejectedHere = 0;
                    switch (worker.MachineKind)
                    {
                        case XeMachineKind.AutoAssembler:
                        case XeMachineKind.AutoDeconstructor:
                        {
                            var asm = machineItem.GetComponent<XeAutoAssemblerComponent>();
                            if (asm?.WorkChamber?.Inventory is { } chamberInv)
                            {
                                chamberInv.Locked = false;
                                ejectedHere += EjectAllItemsFromInventory(chamberInv, terminalId, machineItem, actor);
                                if (chamberInv.IsEmpty())
                                {
                                    asm.EndJob();
                                    OnAssemblerActiveChanged?.Invoke(machineItem.ID, false);
                                    job.CompletedCycles += Math.Max(1, worker.BatchCycles);
                                    job.Workers.RemoveAt(w);
                                    modified = true;
                                }
                            }
                            break;
                        }
                        case XeMachineKind.VanillaFabricator:
                        {
                            var fab = machineItem.GetComponent<Fabricator>();
                            if (fab?.OutputContainer?.Inventory is { } outInv)
                            {
                                ejectedHere += EjectAllItemsFromInventory(outInv, terminalId, machineItem, actor);
                            }
                            if (fab?.InputContainer?.Inventory is { } inInv)
                            {
                                DepositAllFromInventory(job.GridId, inInv);
                                ejectedHere += EjectAllItemsFromInventory(inInv, terminalId, machineItem, actor);
                            }
                            if ((fab?.OutputContainer?.Inventory?.IsEmpty() ?? true) && (fab?.InputContainer?.Inventory?.IsEmpty() ?? true))
                            {
                                job.CompletedCycles += Math.Max(1, worker.BatchCycles);
                                job.Workers.RemoveAt(w);
                                modified = true;
                            }
                            break;
                        }
                        case XeMachineKind.VanillaDeconstructor:
                        {
                            var decon = machineItem.GetComponent<Deconstructor>();
                            if (decon?.OutputContainer?.Inventory is { } outInv)
                            {
                                ejectedHere += EjectAllItemsFromInventory(outInv, terminalId, machineItem, actor);
                            }
                            if (decon?.OutputContainer?.Inventory?.IsEmpty() ?? true)
                            {
                                job.CompletedCycles += Math.Max(1, worker.BatchCycles);
                                job.Workers.RemoveAt(w);
                                modified = true;
                            }
                            break;
                        }
                    }
                    ejectedTotal += ejectedHere;
                }

                if (modified)
                {
                    if (job.CompletedCycles >= job.TotalCycles && job.Workers.Count == 0)
                    {
                        job.State = XeJobState.Completed;
                        RemoveJobAt(i);
                    }
                    else
                    {
                        SyncJobAggregateState(job);
                    }
                }
            }

            _dispatchAccum = DispatchIntervalSeconds;
            return ejectedTotal > 0
                ? XeCommandResult.Ok(ejectedTotal, "xe.msg.outputejected")
                : XeCommandResult.Fail(XeResultCode.ItemNotFound, "xe.result.itemnotfound");
        }

        public XeNetAutomationStateSync BuildAutomationState(ushort terminalId)
        {
            var net = XeServices.Network;
            var grid = net?.ResolveGridForTerminal(terminalId);
            if (grid == null || !grid.IsOnline)
            {
                var offlineSync = new XeNetAutomationStateSync
                {
                    TerminalId = terminalId,
                    GridId = grid?.GridId ?? 0,
                    Machines = Array.Empty<XeNetMachineSummary>(),
                    Jobs = Array.Empty<XeNetJobSummary>(),
                    ConditionStocks = Array.Empty<XeNetConditionStockEntry>(),
                    AutoRules = Array.Empty<XeNetAutoRuleEntry>(),
                    DeficitSummary = Array.Empty<XeNetMissingMaterialSummary>()
                };
                offlineSync.StateHash = ComputeAutomationStateHash(offlineSync);
                return offlineSync;
            }

            var workerByMachine = new Dictionary<ushort, (XeAutomationJob Job, XeMachineWorker Worker)>();
            var prerequisiteJobIds = new HashSet<int>();
            for (int i = 0; i < _jobs.Count; i++)
            {
                var j = _jobs[i];
                for (int p = 0; p < j.PrerequisiteJobIds.Count; p++)
                {
                    prerequisiteJobIds.Add(j.PrerequisiteJobIds[p]);
                }
            }

            var jobSummaries = new List<XeNetJobSummary>();
            for (int i = 0; i < _jobs.Count; i++)
            {
                var job = _jobs[i];
                if (job.GridId != grid.GridId)
                {
                    if (job.SourceTerminalId != 0 &&
                        net != null &&
                        net.GetGridById(job.GridId) == null &&
                        net.ResolveGridForTerminal(job.SourceTerminalId)?.GridId == grid.GridId)
                    {
                        job.GridId = grid.GridId;
                    }
                    else
                    {
                        continue;
                    }
                }
                for (int w = 0; w < job.Workers.Count; w++)
                {
                    var worker = job.Workers[w];
                    if (worker.MachineId != 0)
                    {
                        workerByMachine[worker.MachineId] = (job, worker);
                    }
                }

                jobSummaries.Add(new XeNetJobSummary
                {
                    JobId = job.JobId,
                    Kind = job.Kind,
                    State = job.State,
                    TargetIdentifier = job.TargetIdentifier,
                    TargetQuality = job.Kind == XeJobKind.Deconstruct ? job.DeconstructKey.Quality : 0,
                    CompletedCycles = job.CompletedCycles,
                    TotalCycles = job.TotalCycles,
                    AssignedMachineId = job.AssignedMachineId,
                    Progress = Math.Clamp(job.Progress, 0f, 1f),
                    ActiveWorkerCount = job.Workers.Count,
                    IsAutoRule = job.IsAutoRuleJob,
                    StatusKey = job.StatusKey ?? string.Empty,
                    OrderGroupId = job.OrderGroupId,
                    IsPrerequisite = prerequisiteJobIds.Contains(job.JobId),
                    EstimatedRemainingSeconds = EstimateJobRemainingSeconds(job)
                });
            }

            var machines = new List<XeNetMachineSummary>();

            for (int i = 0; i < grid.OnlineAssemblerIds.Count; i++)
            {
                ushort id = grid.OnlineAssemblerIds[i];
                var item = Entity.FindEntityByID(id) as Item;
                var comp = item != null && !item.Removed ? item.GetComponent<XeAutoAssemblerComponent>() : null;
                if (item == null || comp == null) { continue; }

                bool hasWorker = workerByMachine.TryGetValue(id, out var mw);
                machines.Add(new XeNetMachineSummary
                {
                    EntityId = id,
                    PrefabId = item.Prefab.Identifier,
                    Kind = comp.SupportsDeconstruct ? XeMachineKind.AutoDeconstructor : XeMachineKind.AutoAssembler,
                    HasPower = comp.HasEffectivePower || XeDebugMode.Enabled,
                    IsBusy = comp.IsCrafting || hasWorker,
                    ActiveJobId = hasWorker ? mw.Job.JobId : comp.ActiveJobId,
                    Progress = hasWorker ? Math.Clamp(mw.Worker.Progress, 0f, 1f) : comp.Progress,
                    ActiveTargetId = hasWorker ? mw.Job.TargetIdentifier : comp.ActiveTargetId,
                    SupportedFabricators = comp.SupportsDeconstruct ? "deconstructor" : (comp.SupportedFabricators ?? "fabricator")
                });
            }

            for (int i = 0; i < grid.OnlineFabricatorIds.Count; i++)
            {
                ushort id = grid.OnlineFabricatorIds[i];
                var item = Entity.FindEntityByID(id) as Item;
                var fab = item != null && !item.Removed ? item.GetComponent<Fabricator>() : null;
                if (item == null || fab == null) { continue; }

                bool hasWorker = workerByMachine.TryGetValue(id, out var mw);
                var supportedFabIds = new HashSet<Identifier>();
                XeLinkerComponent.CollectFabricatorMatchKeys(item, supportedFabIds);
                machines.Add(new XeNetMachineSummary
                {
                    EntityId = id,
                    PrefabId = item.Prefab.Identifier,
                    Kind = XeMachineKind.VanillaFabricator,
                    HasPower = fab.HasPower,
                    IsBusy = VanillaFabricatorAdapter.IsBusy(fab) || hasWorker,
                    ActiveJobId = hasWorker ? mw.Job.JobId : 0,
                    Progress = hasWorker ? Math.Clamp(mw.Worker.Progress, 0f, 1f) : VanillaFabricatorAdapter.GetProgress(fab),
                    ActiveTargetId = hasWorker ? mw.Job.TargetIdentifier : VanillaFabricatorAdapter.GetActiveTargetIdentifier(fab),
                    SupportedFabricators = string.Join(",", supportedFabIds)
                });
            }

            for (int i = 0; i < grid.OnlineDeconstructorIds.Count; i++)
            {
                ushort id = grid.OnlineDeconstructorIds[i];
                var item = Entity.FindEntityByID(id) as Item;
                var decon = item != null && !item.Removed ? item.GetComponent<Deconstructor>() : null;
                if (item == null || decon == null) { continue; }

                bool hasWorker = workerByMachine.TryGetValue(id, out var mw);
                machines.Add(new XeNetMachineSummary
                {
                    EntityId = id,
                    PrefabId = item.Prefab.Identifier,
                    Kind = XeMachineKind.VanillaDeconstructor,
                    HasPower = decon.HasPower,
                    IsBusy = decon.IsActive || hasWorker || !(decon.InputContainer?.Inventory?.IsEmpty() ?? true),
                    ActiveJobId = hasWorker ? mw.Job.JobId : 0,
                    Progress = hasWorker ? Math.Clamp(mw.Worker.Progress, 0f, 1f) : GetDeconstructorProgress(decon),
                    ActiveTargetId = hasWorker ? mw.Job.TargetIdentifier : Identifier.Empty,
                    SupportedFabricators = string.Empty
                });
            }

            List<XeNetConditionStockEntry>? wireConditionEntries = null;
            var storage = XeServices.Storage;
            Dictionary<Identifier, int>? usableStock = null;
            Dictionary<Identifier, int>? totalStock = null;
            if (storage != null)
            {
                usableStock = storage.GetUsableItemCountsByIdentifier(grid.GridId, excludeAiLocked: true);
                totalStock = storage.GetTotalItemCountsByIdentifier(grid.GridId, excludeAiLocked: true);
                wireConditionEntries = new List<XeNetConditionStockEntry>();
                BuildConditionStockMap(grid.GridId, storage, totalStock, wireConditionEntries);
            }

            var autoRuleEntries = BuildAutoRuleEntries(grid, storage, usableStock);
            var deficitSummary = BuildDeficitSummary(grid.GridId, autoRuleEntries);

            var sync = new XeNetAutomationStateSync
            {
                TerminalId = terminalId,
                GridId = grid.GridId,
                Machines = XeNetLimits.ClampArray(machines.ToArray(), XeNetLimits.MaxDirectoryEntries),
                Jobs = XeNetLimits.ClampArray(jobSummaries.ToArray(), XeNetLimits.MaxDirectoryEntries),
                ConditionStocks = wireConditionEntries != null && wireConditionEntries.Count > 0
                    ? XeNetLimits.ClampArray(wireConditionEntries.ToArray(), XeNetLimits.MaxDirectoryEntries)
                    : Array.Empty<XeNetConditionStockEntry>(),
                AutoRules = XeNetLimits.ClampArray(autoRuleEntries, XeNetLimits.MaxDirectoryEntries),
                DeficitSummary = XeNetLimits.ClampArray(deficitSummary, XeNetLimits.MaxDirectoryEntries),
                AutoRefillEmptyEnabled = GetAutoRefillEmptyEnabled(grid),
                AutoRefillThresholdPct = GetAutoRefillThresholdPct(grid)
            };
            sync.StateHash = ComputeAutomationStateHash(sync);
            return sync;
        }

        public static ulong ComputeAutomationStateHash(in XeNetAutomationStateSync state)
        {
            const ulong fnvOffset = 14695981039346656037UL;
            const ulong fnvPrime = 1099511628211UL;

            static ulong MixByte(ulong h, byte b) => (h ^ b) * fnvPrime;
            static ulong MixInt(ulong h, int v)
            {
                uint u = unchecked((uint)v);
                h = MixByte(h, (byte)(u & 0xFF));
                h = MixByte(h, (byte)((u >> 8) & 0xFF));
                h = MixByte(h, (byte)((u >> 16) & 0xFF));
                return MixByte(h, (byte)((u >> 24) & 0xFF));
            }
            static ulong MixStr(ulong h, string? s)
            {
                if (string.IsNullOrEmpty(s))
                {
                    return MixByte(h, 0);
                }
                h = MixInt(h, s.Length);
                for (int i = 0; i < s.Length; i++)
                {
                    char c = s[i];
                    h = MixByte(h, (byte)(c & 0xFF));
                    h = MixByte(h, (byte)((c >> 8) & 0xFF));
                }
                return h;
            }

            ulong h = fnvOffset;
            h = MixInt(h, state.GridId);
            h = MixByte(h, state.AutoRefillEmptyEnabled ? (byte)1 : (byte)0);
            h = MixInt(h, state.AutoRefillThresholdPct);

            var machines = state.Machines;
            h = MixInt(h, machines?.Length ?? 0);
            if (machines != null)
            {
                for (int i = 0; i < machines.Length; i++)
                {
                    ref readonly var m = ref machines[i];
                    h = MixInt(h, m.EntityId);
                    h = MixStr(h, m.PrefabId.Value);
                    h = MixInt(h, (int)m.Kind);
                    h = MixByte(h, m.HasPower ? (byte)1 : (byte)0);
                    h = MixByte(h, m.IsBusy ? (byte)1 : (byte)0);
                    h = MixInt(h, m.ActiveJobId);
                    h = MixInt(h, (int)MathF.Round(m.Progress * 100f));
                    h = MixStr(h, m.ActiveTargetId.Value);
                    h = MixStr(h, m.SupportedFabricators);
                }
            }

            var jobs = state.Jobs;
            h = MixInt(h, jobs?.Length ?? 0);
            if (jobs != null)
            {
                for (int i = 0; i < jobs.Length; i++)
                {
                    ref readonly var j = ref jobs[i];
                    h = MixInt(h, j.JobId);
                    h = MixInt(h, (int)j.Kind);
                    h = MixInt(h, (int)j.State);
                    h = MixStr(h, j.TargetIdentifier.Value);
                    h = MixInt(h, j.TargetQuality);
                    h = MixInt(h, j.CompletedCycles);
                    h = MixInt(h, j.TotalCycles);
                    h = MixInt(h, j.AssignedMachineId);
                    h = MixInt(h, (int)MathF.Round(j.Progress * 100f));
                    h = MixInt(h, j.ActiveWorkerCount);
                    h = MixByte(h, j.IsAutoRule ? (byte)1 : (byte)0);
                    h = MixStr(h, j.StatusKey);
                    h = MixInt(h, j.OrderGroupId);
                    h = MixByte(h, j.IsPrerequisite ? (byte)1 : (byte)0);
                    h = MixInt(h, (int)MathF.Round(j.EstimatedRemainingSeconds));
                }
            }

            var conds = state.ConditionStocks;
            h = MixInt(h, conds?.Length ?? 0);
            if (conds != null)
            {
                for (int i = 0; i < conds.Length; i++)
                {
                    ref readonly var c = ref conds[i];
                    h = MixStr(h, c.Identifier.Value);
                    h = MixInt(h, c.MinCondPermille);
                    h = MixInt(h, c.MaxCondPermille);
                    h = MixInt(h, c.Count);
                }
            }

            var rules = state.AutoRules;
            h = MixInt(h, rules?.Length ?? 0);
            if (rules != null)
            {
                for (int i = 0; i < rules.Length; i++)
                {
                    ref readonly var r = ref rules[i];
                    h = MixInt(h, r.RuleId);
                    h = MixInt(h, (int)r.Kind);
                    h = MixStr(h, r.TargetIdentifier.Value);
                    h = MixInt(h, unchecked((int)r.RecipeHash));
                    h = MixInt(h, r.TargetCount);
                    h = MixInt(h, r.TriggerBelow);
                    h = MixByte(h, r.Enabled ? (byte)1 : (byte)0);
                    h = MixInt(h, r.CurrentCount);
                    h = MixInt(h, r.InFlightCount);
                    h = MixInt(h, (int)r.Status);
                }
            }

            var deficits = state.DeficitSummary;
            h = MixInt(h, deficits?.Length ?? 0);
            if (deficits != null)
            {
                for (int i = 0; i < deficits.Length; i++)
                {
                    ref readonly var d = ref deficits[i];
                    h = MixStr(h, d.Identifier.Value);
                    h = MixInt(h, d.MissingCount);
                }
            }

            return h == 0UL ? 1UL : h;
        }
    }
}
