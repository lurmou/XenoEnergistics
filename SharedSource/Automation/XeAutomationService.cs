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
    public sealed class XeAutomationService : IAutomationService
    {
        public const int MaxActiveJobsPerGrid = 24;
        public const int MaxAutoRuleJobsPerGrid = 4;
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
                if (!item!.Prefab.Identifier.IsEmpty)
                {
                    result.Add(item.Prefab.Identifier);
                }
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

            if (count <= 0)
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
                var usableStock = storage.GetUsableItemCountsByIdentifier(grid.GridId);
                var totalStock = storage.GetTotalItemCountsByIdentifier(grid.GridId);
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
                prefab.DeconstructItems.IsEmpty)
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
                    SupportedFabricators = item.Prefab.Identifier.Value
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
                usableStock = storage.GetUsableItemCountsByIdentifier(grid.GridId);
                totalStock = storage.GetTotalItemCountsByIdentifier(grid.GridId);
                wireConditionEntries = new List<XeNetConditionStockEntry>();
                BuildConditionStockMap(grid.GridId, storage, totalStock, wireConditionEntries);
            }

            var autoRuleEntries = BuildAutoRuleEntries(grid, storage, usableStock);
            var deficitSummary = BuildDeficitSummary(grid.GridId, autoRuleEntries);

            var sync = new XeNetAutomationStateSync
            {
                TerminalId = terminalId,
                GridId = grid.GridId,
                Machines = machines.ToArray(),
                Jobs = jobSummaries.ToArray(),
                ConditionStocks = wireConditionEntries != null && wireConditionEntries.Count > 0
                    ? wireConditionEntries.ToArray()
                    : Array.Empty<XeNetConditionStockEntry>(),
                AutoRules = autoRuleEntries,
                DeficitSummary = deficitSummary,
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

        public void FlushTick(float deltaTime)
        {
            if (!Authority.IsServerAuthority)
            {
                return;
            }

            _orphanSweepAccum += Math.Max(0f, deltaTime);
            if (_orphanSweepAccum >= OrphanSweepIntervalSeconds)
            {
                _orphanSweepAccum = 0f;
                SweepStrandedAssemblers();
            }

            _autoRuleSweepAccum += Math.Max(0f, deltaTime);
            if (_autoRuleSweepAccum >= AutoRuleSweepIntervalSeconds)
            {
                _autoRuleSweepAccum = 0f;
                SweepAutoRules();
            }

            if (_jobs.Count == 0)
            {
                return;
            }

            bool triggerImmediateDispatch = false;

            // 1. Advance active workers across all jobs (reverse loops allow clean removal on completion/failure)
            for (int i = _jobs.Count - 1; i >= 0; i--)
            {
                var job = _jobs[i];
                if (_retryCooldowns.TryGetValue(job.JobId, out float cd))
                {
                    cd -= deltaTime;
                    if (cd <= 0f) { _retryCooldowns.Remove(job.JobId); }
                    else { _retryCooldowns[job.JobId] = cd; }
                }

                for (int w = job.Workers.Count - 1; w >= 0; w--)
                {
                    var worker = job.Workers[w];
                    UpdateWorker(job, worker, deltaTime, out bool finishedCycle, out bool removeWorker);
                    if (removeWorker)
                    {
                        if (finishedCycle)
                        {
                            job.CompletedCycles = Math.Min(job.TotalCycles, job.CompletedCycles + Math.Max(1, worker.BatchCycles));
                            triggerImmediateDispatch = true;
                        }
                        job.Workers.RemoveAt(w);
                    }
                }

                if (job.CompletedCycles >= job.TotalCycles && job.Workers.Count == 0)
                {
                    job.State = XeJobState.Completed;
                    RemoveJobAt(i);
                    triggerImmediateDispatch = true;
                    continue;
                }

                SyncJobAggregateState(job);
            }

            // 2. Dispatch remaining cycles across ALL idle compatible online machines (AE2 co-processor + streaming pipelining)
            _dispatchAccum += deltaTime;
            if (!triggerImmediateDispatch && _dispatchAccum < DispatchIntervalSeconds)
            {
                return;
            }
            _dispatchAccum = 0f;

            var occupiedMachines = new HashSet<ushort>();
            var activeJobIds = new HashSet<int>(_jobs.Count);
            for (int i = 0; i < _jobs.Count; i++)
            {
                var j = _jobs[i];
                activeJobIds.Add(j.JobId);
                for (int w = 0; w < j.Workers.Count; w++)
                {
                    if (j.Workers[w].MachineId != 0)
                    {
                        occupiedMachines.Add(j.Workers[w].MachineId);
                    }
                }
            }

            // Pass 1: manual player orders claim idle compatible machines first
            for (int i = 0; i < _jobs.Count; i++)
            {
                var job = _jobs[i];
                if (job.IsAutoRuleJob || job.RemainingUnassignedCycles <= 0) { continue; }
                if (_retryCooldowns.ContainsKey(job.JobId)) { continue; }

                bool prereqPending = HasPendingPrerequisites(job, activeJobIds);
                TryDispatchJobWorkers(job, occupiedMachines, prereqPending);
                SyncJobAggregateState(job);
            }

            // Pass 2: automated stock/refill/deconstruct rules use remaining idle capacity
            for (int i = 0; i < _jobs.Count; i++)
            {
                var job = _jobs[i];
                if (!job.IsAutoRuleJob || job.RemainingUnassignedCycles <= 0) { continue; }
                if (_retryCooldowns.ContainsKey(job.JobId)) { continue; }

                bool prereqPending = HasPendingPrerequisites(job, activeJobIds);
                TryDispatchJobWorkers(job, occupiedMachines, prereqPending);
                SyncJobAggregateState(job);
            }
        }

        private static bool HasPendingPrerequisites(XeAutomationJob job, HashSet<int> activeJobIds)
        {
            for (int p = 0; p < job.PrerequisiteJobIds.Count; p++)
            {
                if (activeJobIds.Contains(job.PrerequisiteJobIds[p]))
                {
                    return true;
                }
            }
            return false;
        }

        private void UpdateWorker(
            XeAutomationJob job,
            XeMachineWorker worker,
            float deltaTime,
            out bool finishedCycle,
            out bool removeWorker)
        {
            finishedCycle = false;
            removeWorker = false;

            if (worker.MachineId == 0 ||
                Entity.FindEntityByID(worker.MachineId) is not Item machineItem ||
                machineItem.Removed)
            {
                removeWorker = true;
                return;
            }

            switch (job.Kind)
            {
                case XeJobKind.Craft when worker.MachineKind == XeMachineKind.AutoAssembler:
                    UpdateAutoAssemblerWorker(job, worker, machineItem, deltaTime, out finishedCycle, out removeWorker);
                    break;

                case XeJobKind.Craft when worker.MachineKind == XeMachineKind.VanillaFabricator:
                    UpdateVanillaFabricatorWorker(job, worker, machineItem, deltaTime, out finishedCycle, out removeWorker);
                    break;

                case XeJobKind.Deconstruct when worker.MachineKind == XeMachineKind.VanillaDeconstructor:
                    UpdateDeconstructorWorker(job, worker, machineItem, deltaTime, out finishedCycle, out removeWorker);
                    break;

                case XeJobKind.Deconstruct when worker.MachineKind == XeMachineKind.AutoDeconstructor:
                    UpdateAutoDeconstructorWorker(job, worker, machineItem, deltaTime, out finishedCycle, out removeWorker);
                    break;

                default:
                    removeWorker = true;
                    break;
            }
        }

        private void UpdateAutoAssemblerWorker(
            XeAutomationJob job,
            XeMachineWorker worker,
            Item machineItem,
            float deltaTime,
            out bool finishedCycle,
            out bool removeWorker)
        {
            finishedCycle = false;
            removeWorker = false;
            var assembler = machineItem.GetComponent<XeAutoAssemblerComponent>();
            var chamberInv = assembler?.WorkChamber?.Inventory;
            if (assembler == null || chamberInv == null)
            {
                removeWorker = true;
                return;
            }

            if (worker.State == XeJobState.Staging)
            {
                if (!AdvanceWorkerStagingWait(worker, chamberInv, deltaTime, out bool timedOut))
                {
                    if (timedOut)
                    {
                        RecordJobDiagnostic(job, $"Assembler #{machineItem.ID} staging timed out ({CountInventoryItems(chamberInv)}/{worker.ExpectedStageCount} items)");
                        DepositAllFromInventory(job.GridId, chamberInv);
                        _retryCooldowns[job.JobId] = 0.75f;
                        removeWorker = true;
                    }
                    return;
                }

                if (!XeRecipeCatalog.TryGetSpec(job.RecipeHash, out var spec))
                {
                    DepositAllFromInventory(job.GridId, chamberInv);
                    removeWorker = true;
                    return;
                }

                float speed = GetAssemblerEffectiveSpeed(machineItem, assembler);
                float cleanTime = Math.Max(0.5f, spec.RequiredTime / Math.Max(0.1f, speed));

                assembler.BeginJob(job.JobId, spec.TargetIdentifier, cleanTime);
                OnAssemblerActiveChanged?.Invoke(machineItem.ID, true);
                job.LastDiagnostic = string.Empty;
                worker.State = XeJobState.Running;
                worker.Progress = 0f;
                worker.StatusKey = "xe.job.running";
                return;
            }

            if (worker.State == XeJobState.Running || worker.State == XeJobState.WaitingPower)
            {
                bool advanced = assembler.AdvanceWork(deltaTime, XeDebugMode.Enabled);
                if (!advanced && assembler.IsCrafting)
                {
                    worker.State = XeJobState.WaitingPower;
                    worker.StatusKey = "xe.job.waitingpower";
                    return;
                }

                worker.State = XeJobState.Running;
                worker.StatusKey = "xe.job.running";
                worker.Progress = assembler.Progress;

                if (assembler.IsReadyToComplete)
                {
                    CompleteAssemblerCycle(job, worker, assembler, chamberInv);
                }
                return;
            }

            if (worker.State == XeJobState.Collecting || worker.State == XeJobState.WaitingStorage)
            {
                worker.CollectGraceTimer = Math.Max(0f, worker.CollectGraceTimer - deltaTime);
                DepositAllFromInventory(job.GridId, chamberInv);

                if (worker.PendingOutputSpawns > 0 || worker.CollectGraceTimer > 0f)
                {
                    return;
                }

                if (!chamberInv.IsEmpty())
                {
                    EjectUnstorableItemsFromInventory(job.GridId, chamberInv, job.SourceTerminalId, machineItem);
                }

                if (!chamberInv.IsEmpty())
                {
                    worker.State = XeJobState.WaitingStorage;
                    worker.StatusKey = "xe.job.waitingstorage";
                    return;
                }

                assembler.EndJob();
                OnAssemblerActiveChanged?.Invoke(machineItem.ID, false);
                finishedCycle = true;
                removeWorker = true;
            }
        }

        public static bool ShouldConsumePartialCondition(bool useCondition, float minCondition, float itemConditionPercentage)
        {
            return useCondition &&
                   minCondition > 0f &&
                   (itemConditionPercentage - minCondition * 100f) > 0.01f;
        }

        private void CompleteAssemblerCycle(XeAutomationJob job, XeMachineWorker worker, XeAutoAssemblerComponent assembler, Inventory chamberInv)
        {
            if (XeRecipeCatalog.TryGetVanillaRecipe(job.RecipeHash, out var vanillaRecipe) &&
                vanillaRecipe.TargetItem != null)
            {
                var used = new HashSet<ushort>();
                bool ingredientsStolen = false;
                bool ingredientsAllowStealing = true;
                foreach (var req in vanillaRecipe.RequiredItems)
                {
                    for (int n = 0; n < req.Amount; n++)
                    {
                        foreach (var candidate in chamberInv.AllItemsMod)
                        {
                            if (candidate == null || candidate.Removed || used.Contains(candidate.ID)) { continue; }
                            if (!req.MatchesItem(candidate)) { continue; }

                            // Match vanilla Fabricator.cs:1800-1804 — propagate theft flags from consumed ingredients
                            ingredientsStolen |= candidate.StolenDuringRound;
                            if (!candidate.AllowStealing)
                            {
                                ingredientsAllowStealing = false;
                            }

                            if (ShouldConsumePartialCondition(req.UseCondition, req.MinCondition, candidate.ConditionPercentage))
                            {
                                float maxCond = candidate.MaxCondition > 0f ? candidate.MaxCondition : candidate.Prefab.Health;
                                if (maxCond > 0f)
                                {
                                    candidate.Condition = Math.Max(0.01f, candidate.Condition - maxCond * req.MinCondition);
                                }
                                used.Add(candidate.ID);
                                break;
                            }

                            used.Add(candidate.ID);
                            if (candidate.OwnInventory != null)
                            {
                                bool removeContained = candidate.GetComponent<ItemContainer>()?.RemoveContainedItemsOnDeconstruct == true;
                                foreach (var subItem in candidate.OwnInventory.AllItemsMod)
                                {
                                    if (subItem == null || subItem.Removed) { continue; }
                                    if (removeContained)
                                    {
                                        Entity.Spawner?.AddItemToRemoveQueue(subItem);
                                    }
                                    else
                                    {
                                        subItem.Drop(dropper: null);
                                    }
                                }
                            }
                            chamberInv.RemoveItem(candidate);
                            Entity.Spawner?.AddItemToRemoveQueue(candidate);
                            break;
                        }
                    }
                }

                float outCondRatio = Math.Clamp(vanillaRecipe.OutCondition, 0f, 1f);
                float? spawnCond = vanillaRecipe.TargetItem.Health > 0f
                    ? vanillaRecipe.TargetItem.Health * outCondRatio
                    : null;
                int quality = vanillaRecipe.Quality ?? 0;
                int amount = Math.Max(1, vanillaRecipe.Amount);

                worker.PendingOutputSpawns = amount;
                if (Entity.Spawner != null)
                {
                    for (int n = 0; n < amount; n++)
                    {
                        Entity.Spawner.AddItemToSpawnQueue(
                            vanillaRecipe.TargetItem,
                            chamberInv,
                            condition: spawnCond,
                            quality: quality,
                            onSpawned: spawned =>
                            {
                                if (spawned != null && !spawned.Removed)
                                {
                                    spawned.Quality = quality;
                                    spawned.StolenDuringRound = ingredientsStolen;
                                    spawned.AllowStealing = ingredientsAllowStealing;
                                    if (spawned.MaxCondition > 0f)
                                    {
                                        spawned.Condition = MathHelper.Clamp(spawned.MaxCondition * outCondRatio, 0f, spawned.MaxCondition);
                                    }
                                    if (assembler.Item?.Submarine != null)
                                    {
                                        foreach (var wifi in spawned.GetComponents<WifiComponent>())
                                        {
                                            wifi.TeamID = assembler.Item.Submarine.TeamID;
                                        }
                                    }
                                }

                                worker.PendingOutputSpawns = Math.Max(0, worker.PendingOutputSpawns - 1);
                            },
                            spawnIfInventoryFull: true);
                    }
                }
                else
                {
                    worker.PendingOutputSpawns = 0;
                }
            }

            worker.State = XeJobState.Collecting;
            worker.Progress = 1f;
            worker.CollectGraceTimer = 0.25f;
            worker.StatusKey = "xe.job.collecting";
        }

        private void UpdateVanillaFabricatorWorker(
            XeAutomationJob job,
            XeMachineWorker worker,
            Item machineItem,
            float deltaTime,
            out bool finishedCycle,
            out bool removeWorker)
        {
            finishedCycle = false;
            removeWorker = false;
            var fab = machineItem.GetComponent<Fabricator>();
            var inputInv = fab?.InputContainer?.Inventory;
            var outputInv = fab?.OutputContainer?.Inventory;
            if (fab == null || inputInv == null || outputInv == null)
            {
                removeWorker = true;
                return;
            }

            if (worker.State == XeJobState.Staging)
            {
                if (!AdvanceWorkerStagingWait(worker, inputInv, deltaTime, out bool timedOut))
                {
                    if (timedOut)
                    {
                        RecordJobDiagnostic(job, $"Fabricator #{machineItem.ID} staging timed out ({CountInventoryItems(inputInv)}/{worker.ExpectedStageCount} items)");
                        DepositAllFromInventory(job.GridId, inputInv);
                        _retryCooldowns[job.JobId] = 0.75f;
                        removeWorker = true;
                    }
                    return;
                }

                if (!XeRecipeCatalog.TryGetVanillaRecipe(job.RecipeHash, out var vanillaRecipe) ||
                    !VanillaFabricatorAdapter.TryStartAutomatedCycle(fab, vanillaRecipe))
                {
                    RecordJobDiagnostic(job, $"Fabricator #{machineItem.ID} StartAutomatedCycle failed: {VanillaFabricatorAdapter.LastStartFailureReason ?? "recipe missing"}");
                    DepositAllFromInventory(job.GridId, inputInv);
                    if (job.Workers.Count <= 1)
                    {
                        job.StatusKey = !fab.HasPower ? "xe.job.waitingpower" : "xe.job.waitingmaterials";
                    }
                    _retryCooldowns[job.JobId] = 0.75f;
                    removeWorker = true;
                    return;
                }

                job.LastDiagnostic = string.Empty;
                worker.State = XeJobState.Running;
                worker.Progress = 0f;
                worker.StatusKey = "xe.job.running";
                return;
            }

            if (worker.State == XeJobState.Running || worker.State == XeJobState.WaitingPower)
            {
                if (!fab.HasPower)
                {
                    worker.State = XeJobState.WaitingPower;
                    worker.StatusKey = "xe.job.waitingpower";
                    return;
                }

                worker.State = XeJobState.Running;
                worker.StatusKey = "xe.job.running";
                worker.Progress = VanillaFabricatorAdapter.GetProgress(fab);

                if (!VanillaFabricatorAdapter.IsBusy(fab))
                {
                    worker.State = XeJobState.Collecting;
                    worker.Progress = 1f;
                    worker.CollectGraceTimer = 0.30f;
                    worker.StatusKey = "xe.job.collecting";
                }
                return;
            }

            if (worker.State == XeJobState.Collecting || worker.State == XeJobState.WaitingStorage)
            {
                worker.CollectGraceTimer = Math.Max(0f, worker.CollectGraceTimer - deltaTime);
                DepositAllFromInventory(job.GridId, outputInv);
                DepositAllFromInventory(job.GridId, inputInv);

                if (worker.CollectGraceTimer > 0f)
                {
                    return;
                }

                if (!outputInv.IsEmpty() || !inputInv.IsEmpty())
                {
                    EjectUnstorableItemsFromInventory(job.GridId, outputInv, job.SourceTerminalId, machineItem);
                    EjectUnstorableItemsFromInventory(job.GridId, inputInv, job.SourceTerminalId, machineItem);
                }

                if (!outputInv.IsEmpty() || !inputInv.IsEmpty())
                {
                    worker.State = XeJobState.WaitingStorage;
                    worker.StatusKey = "xe.job.waitingstorage";
                    return;
                }

                finishedCycle = true;
                removeWorker = true;
            }
        }

        private void UpdateDeconstructorWorker(
            XeAutomationJob job,
            XeMachineWorker worker,
            Item machineItem,
            float deltaTime,
            out bool finishedCycle,
            out bool removeWorker)
        {
            finishedCycle = false;
            removeWorker = false;
            var decon = machineItem.GetComponent<Deconstructor>();
            var inputInv = decon?.InputContainer?.Inventory;
            var outputInv = decon?.OutputContainer?.Inventory;
            if (decon == null || inputInv == null || outputInv == null)
            {
                removeWorker = true;
                return;
            }

            if (worker.State == XeJobState.Staging)
            {
                if (!AdvanceWorkerStagingWait(worker, inputInv, deltaTime, out bool timedOut))
                {
                    if (timedOut)
                    {
                        RecordJobDiagnostic(job, $"Deconstructor #{machineItem.ID} staging timed out ({CountInventoryItems(inputInv)}/{worker.ExpectedStageCount} items)");
                        DepositAllFromInventory(job.GridId, inputInv);
                        _retryCooldowns[job.JobId] = 0.75f;
                        removeWorker = true;
                    }
                    return;
                }

                decon.SetActive(true, user: null, createNetworkEvent: Authority.IsMultiplayerServer);
                job.LastDiagnostic = string.Empty;
                worker.State = XeJobState.Running;
                worker.Progress = 0f;
                worker.StatusKey = "xe.job.running";
                return;
            }

            if (worker.State == XeJobState.Running || worker.State == XeJobState.WaitingPower)
            {
                // Keep sweeping output container during batch runs so 5 output slots never overflow onto the floor
                DepositAllFromInventory(job.GridId, outputInv);

                if (!decon.HasPower)
                {
                    worker.State = XeJobState.WaitingPower;
                    worker.StatusKey = "xe.job.waitingpower";
                    return;
                }

                if (!decon.IsActive && !inputInv.IsEmpty())
                {
                    decon.SetActive(true, user: null, createNetworkEvent: Authority.IsMultiplayerServer);
                }

                worker.State = XeJobState.Running;
                worker.StatusKey = "xe.job.running";
                worker.Progress = GetDeconstructorProgress(decon);

                if (inputInv.IsEmpty() && !decon.IsActive)
                {
                    worker.State = XeJobState.Collecting;
                    worker.Progress = 1f;
                    worker.CollectGraceTimer = 0.35f;
                    worker.StatusKey = "xe.job.collecting";
                }
                return;
            }

            if (worker.State == XeJobState.Collecting || worker.State == XeJobState.WaitingStorage)
            {
                worker.CollectGraceTimer = Math.Max(0f, worker.CollectGraceTimer - deltaTime);
                DepositAllFromInventory(job.GridId, outputInv);

                if (worker.CollectGraceTimer > 0f)
                {
                    return;
                }

                if (!outputInv.IsEmpty())
                {
                    EjectUnstorableItemsFromInventory(job.GridId, outputInv, job.SourceTerminalId, machineItem);
                }

                if (!outputInv.IsEmpty())
                {
                    worker.State = XeJobState.WaitingStorage;
                    worker.StatusKey = "xe.job.waitingstorage";
                    return;
                }

                finishedCycle = true;
                removeWorker = true;
            }
        }

        private void UpdateAutoDeconstructorWorker(
            XeAutomationJob job,
            XeMachineWorker worker,
            Item machineItem,
            float deltaTime,
            out bool finishedCycle,
            out bool removeWorker)
        {
            finishedCycle = false;
            removeWorker = false;
            var assembler = machineItem.GetComponent<XeAutoAssemblerComponent>();
            var chamberInv = assembler?.WorkChamber?.Inventory;
            if (assembler == null || !assembler.SupportsDeconstruct || chamberInv == null)
            {
                removeWorker = true;
                return;
            }

            if (worker.State == XeJobState.Staging)
            {
                if (!AdvanceWorkerStagingWait(worker, chamberInv, deltaTime, out bool timedOut))
                {
                    if (timedOut)
                    {
                        RecordJobDiagnostic(job, $"AutoDeconstructor #{machineItem.ID} staging timed out ({CountInventoryItems(chamberInv)}/{worker.ExpectedStageCount} items)");
                        DepositAllFromInventory(job.GridId, chamberInv);
                        _retryCooldowns[job.JobId] = 0.75f;
                        removeWorker = true;
                    }
                    return;
                }

                Item? firstTarget = null;
                foreach (var candidate in chamberInv.AllItems)
                {
                    if (candidate != null && !candidate.Removed)
                    {
                        firstTarget = candidate;
                        break;
                    }
                }
                if (firstTarget == null || !firstTarget.Prefab.AllowDeconstruct || firstTarget.Prefab.DeconstructItems.IsEmpty)
                {
                    DepositAllFromInventory(job.GridId, chamberInv);
                    removeWorker = true;
                    return;
                }

                float speed = GetAssemblerEffectiveSpeed(machineItem, assembler);
                float baseTime = firstTarget.Prefab.DeconstructTime > 0f ? firstTarget.Prefab.DeconstructTime : 5f;
                float cleanTime = Math.Max(0.5f, baseTime / Math.Max(0.1f, speed));

                assembler.BeginJob(job.JobId, firstTarget.Prefab.Identifier, cleanTime);
                OnAssemblerActiveChanged?.Invoke(machineItem.ID, true);
                job.LastDiagnostic = string.Empty;
                worker.State = XeJobState.Running;
                worker.Progress = 0f;
                worker.StatusKey = "xe.job.running";
                return;
            }

            if (worker.State == XeJobState.Running || worker.State == XeJobState.WaitingPower)
            {
                bool advanced = assembler.AdvanceWork(deltaTime, XeDebugMode.Enabled);
                if (!advanced && assembler.IsCrafting)
                {
                    worker.State = XeJobState.WaitingPower;
                    worker.StatusKey = "xe.job.waitingpower";
                    return;
                }

                worker.State = XeJobState.Running;
                worker.StatusKey = "xe.job.running";
                worker.Progress = assembler.Progress;

                if (assembler.IsReadyToComplete)
                {
                    CompleteAutoDeconstructorCycle(job, worker, assembler, chamberInv);
                }
                return;
            }

            if (worker.State == XeJobState.Collecting || worker.State == XeJobState.WaitingStorage)
            {
                worker.CollectGraceTimer = Math.Max(0f, worker.CollectGraceTimer - deltaTime);
                DepositAllFromInventory(job.GridId, chamberInv);

                if (worker.PendingOutputSpawns > 0 || worker.CollectGraceTimer > 0f)
                {
                    return;
                }

                if (!chamberInv.IsEmpty())
                {
                    EjectUnstorableItemsFromInventory(job.GridId, chamberInv, job.SourceTerminalId, machineItem);
                }

                if (!chamberInv.IsEmpty())
                {
                    worker.State = XeJobState.WaitingStorage;
                    worker.StatusKey = "xe.job.waitingstorage";
                    return;
                }

                assembler.EndJob();
                OnAssemblerActiveChanged?.Invoke(machineItem.ID, false);
                finishedCycle = true;
                removeWorker = true;
            }
        }

        private void CompleteAutoDeconstructorCycle(
            XeAutomationJob job,
            XeMachineWorker worker,
            XeAutoAssemblerComponent assembler,
            Inventory chamberInv)
        {
            Item? targetItem = null;
            foreach (var it in chamberInv.AllItemsMod)
            {
                if (it != null && !it.Removed)
                {
                    targetItem = it;
                    break;
                }
            }

            if (targetItem != null && targetItem.Prefab != null)
            {
                float condRatio = targetItem.MaxCondition > 0f
                    ? Math.Clamp(targetItem.Condition / targetItem.MaxCondition, 0f, 1f)
                    : 1f;
                bool targetStolen = targetItem.StolenDuringRound;
                bool targetAllowStealing = targetItem.AllowStealing;
                string targetOriginSeed = targetItem.OriginalLocationSeed;
                bool targetNonPlayerSpawn = targetItem.SpawnedInNonPlayerOutpostOrSubmarine;
                bool targetAllowSellOutpost = targetItem.AllowSellingIfSpawnedInCurrentOutpost;

                var validDeconstructItems = new List<DeconstructItem>();
                foreach (var deconstructItem in targetItem.Prefab.DeconstructItems)
                {
                    if (condRatio < deconstructItem.MinCondition || condRatio > deconstructItem.MaxCondition)
                    {
                        continue;
                    }
                    if (deconstructItem.RequiredOtherItem is { Length: > 0 })
                    {
                        continue;
                    }
                    validDeconstructItems.Add(deconstructItem);
                }

                // Match vanilla Deconstructor.cs:670-703: when RandomDeconstructionOutput is true,
                // pick up to RandomDeconstructionOutputAmount unique products via weighted random Commonness.
                List<DeconstructItem> selectedDeconstructItems;
                if (targetItem.Prefab.RandomDeconstructionOutput && validDeconstructItems.Count > 0)
                {
                    int targetCount = Math.Max(1, targetItem.Prefab.RandomDeconstructionOutputAmount);
                    var indices = new List<int>(validDeconstructItems.Count);
                    var weights = new List<float>(validDeconstructItems.Count);
                    for (int i = 0; i < validDeconstructItems.Count; i++)
                    {
                        indices.Add(i);
                        weights.Add(validDeconstructItems[i].Commonness);
                    }
                    selectedDeconstructItems = new List<DeconstructItem>(Math.Min(targetCount, validDeconstructItems.Count));
                    for (int pick = 0; pick < targetCount && indices.Count > 0; pick++)
                    {
                        int chosenIdx = ToolBox.SelectWeightedRandom(indices, weights, Rand.RandSync.Unsynced);
                        selectedDeconstructItems.Add(validDeconstructItems[chosenIdx]);
                        int listPos = indices.IndexOf(chosenIdx);
                        if (listPos >= 0)
                        {
                            indices.RemoveAt(listPos);
                            weights.RemoveAt(listPos);
                        }
                    }
                }
                else
                {
                    selectedDeconstructItems = validDeconstructItems;
                }

                var outputsToSpawn = new List<(ItemPrefab Prefab, float? Condition)>();
                foreach (var deconstructItem in selectedDeconstructItems)
                {
                    if (!ItemPrefab.Prefabs.TryGet(deconstructItem.ItemIdentifier, out var outPrefab) || outPrefab == null)
                    {
                        continue;
                    }

                    int outAmount = Math.Max(1, deconstructItem.Amount);
                    for (int n = 0; n < outAmount; n++)
                    {
                        float outCondRatio;
                        if (deconstructItem.CopyCondition)
                        {
                            // Match vanilla Deconstructor.cs:754: num3 * itemPrefab.Health * deconstructProduct.OutConditionMax
                            float outMaxScale = deconstructItem.OutConditionMax > 0f ? deconstructItem.OutConditionMax : 1f;
                            outCondRatio = condRatio * outMaxScale;
                        }
                        else if (deconstructItem.OutConditionMax > deconstructItem.OutConditionMin)
                        {
                            outCondRatio = MathHelper.Lerp(deconstructItem.OutConditionMin, deconstructItem.OutConditionMax, Rand.Value());
                        }
                        else
                        {
                            outCondRatio = deconstructItem.OutConditionMax > 0f ? deconstructItem.OutConditionMax : 1f;
                        }
                        outCondRatio = Math.Clamp(outCondRatio, 0f, 1f);
                        float? spawnCond = outPrefab.Health > 0f ? outPrefab.Health * outCondRatio : null;
                        outputsToSpawn.Add((outPrefab, spawnCond));
                    }
                }

                if (targetItem.OwnInventory != null)
                {
                    bool removeContained = targetItem.GetComponent<ItemContainer>()?.RemoveContainedItemsOnDeconstruct == true;
                    foreach (var subItem in targetItem.OwnInventory.AllItemsMod)
                    {
                        if (subItem == null || subItem.Removed) { continue; }
                        if (removeContained)
                        {
                            Entity.Spawner?.AddItemToRemoveQueue(subItem);
                        }
                        else
                        {
                            subItem.Drop(dropper: null);
                        }
                    }
                }

                chamberInv.RemoveItem(targetItem);
                Entity.Spawner?.AddItemToRemoveQueue(targetItem);

                worker.PendingOutputSpawns = outputsToSpawn.Count;
                if (Entity.Spawner != null && outputsToSpawn.Count > 0)
                {
                    for (int i = 0; i < outputsToSpawn.Count; i++)
                    {
                        var (outPrefab, spawnCond) = outputsToSpawn[i];
                        Entity.Spawner.AddItemToSpawnQueue(
                            outPrefab,
                            chamberInv,
                            condition: spawnCond,
                            quality: 0,
                            onSpawned: spawned =>
                            {
                                if (spawned != null && !spawned.Removed)
                                {
                                    // Match vanilla Deconstructor.cs:795-799 — preserve provenance & stolen flags
                                    spawned.StolenDuringRound = targetStolen;
                                    spawned.AllowStealing = targetAllowStealing;
                                    spawned.OriginalLocationSeed = targetOriginSeed;
                                    spawned.SpawnedInNonPlayerOutpostOrSubmarine = targetNonPlayerSpawn;
                                    spawned.AllowSellingIfSpawnedInCurrentOutpost = targetAllowSellOutpost;
                                    if (assembler.Item?.Submarine != null)
                                    {
                                        foreach (var wifi in spawned.GetComponents<WifiComponent>())
                                        {
                                            wifi.TeamID = assembler.Item.Submarine.TeamID;
                                        }
                                    }
                                }
                                worker.PendingOutputSpawns = Math.Max(0, worker.PendingOutputSpawns - 1);
                            },
                            spawnIfInventoryFull: true);
                    }
                }
                else
                {
                    worker.PendingOutputSpawns = 0;
                }
            }

            worker.State = XeJobState.Collecting;
            worker.Progress = 1f;
            worker.CollectGraceTimer = 0.25f;
            worker.StatusKey = "xe.job.collecting";
        }

        private static bool AdvanceWorkerStagingWait(XeMachineWorker worker, Inventory targetInv, float deltaTime, out bool timedOut)
        {
            timedOut = false;
            if (CountInventoryItems(targetInv) >= worker.ExpectedStageCount)
            {
                return true;
            }

            worker.StageTimer += deltaTime;
            if (worker.StageTimer >= StagingTimeoutSeconds)
            {
                timedOut = true;
            }
            return false;
        }

        private readonly struct MachineCandidate
        {
            public ushort MachineId { get; }
            public XeMachineKind Kind { get; }
            public Inventory TargetInv { get; }
            public float EffectiveSpeed { get; }

            public MachineCandidate(ushort machineId, XeMachineKind kind, Inventory targetInv, float effectiveSpeed)
            {
                MachineId = machineId;
                Kind = kind;
                TargetInv = targetInv;
                EffectiveSpeed = effectiveSpeed;
            }
        }

        private void TryDispatchJobWorkers(XeAutomationJob job, HashSet<ushort> occupiedMachines, bool prereqPending)
        {
            var net = XeServices.Network;
            var storage = XeServices.Storage;
            if (net == null || storage == null) { return; }

            var grid = net.GetGridById(job.GridId);
            if ((grid == null || !grid.IsOnline) && job.SourceTerminalId != 0)
            {
                var rebound = net.ResolveGridForTerminal(job.SourceTerminalId);
                if (rebound != null && rebound.IsOnline)
                {
                    job.GridId = rebound.GridId;
                    grid = rebound;
                }
            }
            if (grid == null || !grid.IsOnline) { return; }

            if (job.Kind == XeJobKind.Craft)
            {
                if (!XeRecipeCatalog.TryGetSpec(job.RecipeHash, out var spec)) { return; }

                bool sawBusy = false;
                bool sawNoPower = false;
                bool sawNotEmpty = false;
                var candidates = new List<MachineCandidate>();

                for (int i = 0; i < grid.OnlineAssemblerIds.Count; i++)
                {
                    ushort id = grid.OnlineAssemblerIds[i];
                    if (Entity.FindEntityByID(id) is not Item item || item.Removed) { continue; }
                    var assembler = item.GetComponent<XeAutoAssemblerComponent>();
                    var chamberInv = assembler?.WorkChamber?.Inventory;
                    if (assembler == null || chamberInv == null) { continue; }

                    bool supports = false;
                    for (int f = 0; f < spec.SuitableFabricators.Count; f++)
                    {
                        if (assembler.SupportsFabricatorIdentifier(spec.SuitableFabricators[f]))
                        {
                            supports = true;
                            break;
                        }
                    }
                    if (!supports) { continue; }

                    if (occupiedMachines.Contains(id) || assembler.IsCrafting)
                    {
                        sawBusy = true;
                        continue;
                    }
                    if (!XeDebugMode.Enabled && !assembler.HasEffectivePower)
                    {
                        sawNoPower = true;
                        continue;
                    }
                    if (!chamberInv.IsEmpty())
                    {
                        sawNotEmpty = true;
                        continue;
                    }

                    candidates.Add(new MachineCandidate(id, XeMachineKind.AutoAssembler, chamberInv, GetAssemblerEffectiveSpeed(item, assembler)));
                }

                for (int i = 0; i < grid.OnlineFabricatorIds.Count; i++)
                {
                    ushort id = grid.OnlineFabricatorIds[i];
                    if (Entity.FindEntityByID(id) is not Item item || item.Removed) { continue; }
                    var fab = item.GetComponent<Fabricator>();
                    var inInv = fab?.InputContainer?.Inventory;
                    var outInv = fab?.OutputContainer?.Inventory;
                    if (fab == null || inInv == null || outInv == null) { continue; }
                    if (!VanillaFabricatorAdapter.HasRecipe(fab, job.RecipeHash)) { continue; }

                    if (occupiedMachines.Contains(id) || VanillaFabricatorAdapter.IsBusy(fab))
                    {
                        sawBusy = true;
                        continue;
                    }
                    if (!fab.HasPower)
                    {
                        sawNoPower = true;
                        continue;
                    }
                    if (!inInv.IsEmpty() || !outInv.IsEmpty())
                    {
                        sawNotEmpty = true;
                        continue;
                    }

                    candidates.Add(new MachineCandidate(id, XeMachineKind.VanillaFabricator, inInv, GetFabricatorEffectiveSpeed(item, fab)));
                }

                if (candidates.Count == 0)
                {
                    if (job.Workers.Count == 0)
                    {
                        job.StatusKey = !sawBusy && sawNotEmpty
                            ? "xe.job.machineoccupied"
                            : (!sawBusy && sawNoPower ? "xe.job.waitingpower" : "xe.job.queued");
                        if (!sawBusy)
                        {
                            RecordJobDiagnostic(job, $"No available machine (assemblers={grid.OnlineAssemblerIds.Count}, fabs={grid.OnlineFabricatorIds.Count}, sawNoPower={sawNoPower}, sawNotEmpty={sawNotEmpty})");
                        }
                    }
                    return;
                }

                // Prefer fastest idle machine first, then compact AutoAssemblers over VanillaFabricators
                candidates.Sort(static (a, b) =>
                {
                    int spd = b.EffectiveSpeed.CompareTo(a.EffectiveSpeed);
                    if (spd != 0) { return spd; }
                    int kindCmp = ((int)a.Kind).CompareTo((int)b.Kind);
                    if (kindCmp != 0) { return kindCmp; }
                    return a.MachineId.CompareTo(b.MachineId);
                });

                var requests = new List<XeMachinePullRequest>(spec.Ingredients.Count);
                for (int i = 0; i < spec.Ingredients.Count; i++)
                {
                    var ing = spec.Ingredients[i];
                    requests.Add(new XeMachinePullRequest
                    {
                        AcceptedIdentifiers = ing.AcceptedIdentifiers.Count > 0 ? ing.AcceptedIdentifiers : new[] { ing.DefaultItem },
                        Amount = ing.Amount,
                        MinCondition = ing.MinCondition,
                        MaxCondition = ing.MaxCondition,
                        ExactQuality = null
                    });
                }

                for (int c = 0; c < candidates.Count && job.RemainingUnassignedCycles > 0; c++)
                {
                    var cand = candidates[c];
                    var worker = new XeMachineWorker
                    {
                        MachineId = cand.MachineId,
                        MachineKind = cand.Kind,
                        BatchCycles = 1,
                        State = XeJobState.Staging,
                        StatusKey = "xe.job.staging"
                    };

                    if (!storage.TryPullItemsForMachine(
                        job.GridId,
                        requests,
                        cand.TargetInv,
                        out int immediate,
                        out int pending,
                        isStillValid: () => worker.State == XeJobState.Staging && job.Workers.Contains(worker) && _jobs.Contains(job)))
                    {
                        if (job.Workers.Count == 0)
                        {
                            if (prereqPending)
                            {
                                job.StatusKey = "xe.job.queued";
                            }
                            else
                            {
                                job.StatusKey = "xe.job.waitingmaterials";
                                RecordJobDiagnostic(job, $"Machine #{cand.MachineId} ({cand.Kind}) pull failed: {storage.LastPullFailureReason ?? "unknown"}");
                                _retryCooldowns[job.JobId] = 0.75f;
                            }
                        }
                        break;
                    }

                    job.LastDiagnostic = string.Empty;
                    worker.PendingVirtualSpawns = pending;
                    worker.ExpectedStageCount = immediate + pending;
                    job.Workers.Add(worker);
                    occupiedMachines.Add(cand.MachineId);
                }
            }
            else if (job.Kind == XeJobKind.Deconstruct)
            {
                bool sawBusy = false;
                bool sawNoPower = false;
                bool sawNotEmpty = false;
                var candidates = new List<MachineCandidate>();

                for (int i = 0; i < grid.OnlineAssemblerIds.Count; i++)
                {
                    ushort id = grid.OnlineAssemblerIds[i];
                    if (Entity.FindEntityByID(id) is not Item item || item.Removed) { continue; }
                    var assembler = item.GetComponent<XeAutoAssemblerComponent>();
                    var chamberInv = assembler?.WorkChamber?.Inventory;
                    if (assembler == null || !assembler.SupportsDeconstruct || chamberInv == null) { continue; }

                    if (occupiedMachines.Contains(id) || assembler.IsCrafting)
                    {
                        sawBusy = true;
                        continue;
                    }
                    if (!XeDebugMode.Enabled && !assembler.HasEffectivePower)
                    {
                        sawNoPower = true;
                        continue;
                    }
                    if (!chamberInv.IsEmpty())
                    {
                        sawNotEmpty = true;
                        continue;
                    }

                    candidates.Add(new MachineCandidate(id, XeMachineKind.AutoDeconstructor, chamberInv, GetAssemblerEffectiveSpeed(item, assembler)));
                }

                for (int i = 0; i < grid.OnlineDeconstructorIds.Count; i++)
                {
                    ushort id = grid.OnlineDeconstructorIds[i];
                    if (Entity.FindEntityByID(id) is not Item item || item.Removed) { continue; }
                    var decon = item.GetComponent<Deconstructor>();
                    var inInv = decon?.InputContainer?.Inventory;
                    var outInv = decon?.OutputContainer?.Inventory;
                    if (decon == null || inInv == null || outInv == null) { continue; }

                    if (occupiedMachines.Contains(id) || decon.IsActive)
                    {
                        sawBusy = true;
                        continue;
                    }
                    if (!decon.HasPower)
                    {
                        sawNoPower = true;
                        continue;
                    }
                    if (!inInv.IsEmpty() || !outInv.IsEmpty())
                    {
                        sawNotEmpty = true;
                        continue;
                    }

                    candidates.Add(new MachineCandidate(id, XeMachineKind.VanillaDeconstructor, inInv, GetDeconstructorEffectiveSpeed(item, decon)));
                }

                if (candidates.Count == 0)
                {
                    if (job.Workers.Count == 0)
                    {
                        job.StatusKey = !sawBusy && sawNotEmpty
                            ? "xe.job.machineoccupied"
                            : (!sawBusy && sawNoPower ? "xe.job.waitingpower" : "xe.job.queued");
                        if (!sawBusy)
                        {
                            RecordJobDiagnostic(job, $"No available deconstructor (decons={grid.OnlineDeconstructorIds.Count}, sawNoPower={sawNoPower}, sawNotEmpty={sawNotEmpty})");
                        }
                    }
                    return;
                }

                candidates.Sort(static (a, b) =>
                {
                    int spd = b.EffectiveSpeed.CompareTo(a.EffectiveSpeed);
                    if (spd != 0) { return spd; }
                    return a.MachineId.CompareTo(b.MachineId);
                });

                for (int c = 0; c < candidates.Count && job.RemainingUnassignedCycles > 0; c++)
                {
                    var cand = candidates[c];
                    int remaining = job.RemainingUnassignedCycles;
                    int maxBatch = cand.Kind == XeMachineKind.AutoDeconstructor
                        ? 1
                        : ComputeBalancedBatchSize(remaining, candidates.Count - c, cand.TargetInv.Capacity);
                    if (maxBatch <= 0) { continue; }

                    var worker = new XeMachineWorker
                    {
                        MachineId = cand.MachineId,
                        MachineKind = cand.Kind,
                        State = XeJobState.Staging,
                        StatusKey = "xe.job.staging"
                    };

                    int pulledBatch = 0;
                    int immediate = 0;
                    int pending = 0;
                    for (int tryBatch = maxBatch; tryBatch >= 1; tryBatch--)
                    {
                        var reqs = new[]
                        {
                            new XeMachinePullRequest
                            {
                                AcceptedIdentifiers = new[] { job.DeconstructKey.Identifier },
                                Amount = tryBatch,
                                MinCondition = 0f,
                                MaxCondition = 1f,
                                ExactQuality = job.DeconstructKey.Quality
                            }
                        };

                        if (storage.TryPullItemsForMachine(
                            job.GridId,
                            reqs,
                            cand.TargetInv,
                            out immediate,
                            out pending,
                            isStillValid: () => worker.State == XeJobState.Staging && job.Workers.Contains(worker) && _jobs.Contains(job)))
                        {
                            pulledBatch = tryBatch;
                            break;
                        }
                    }

                    if (pulledBatch <= 0)
                    {
                        if (job.Workers.Count == 0)
                        {
                            job.StatusKey = "xe.job.waitingmaterials";
                            RecordJobDiagnostic(job, $"Deconstructor #{cand.MachineId} pull failed: {storage.LastPullFailureReason ?? "unknown"}");
                            _retryCooldowns[job.JobId] = 0.75f;
                        }
                        break;
                    }

                    job.LastDiagnostic = string.Empty;
                    worker.BatchCycles = pulledBatch;
                    worker.PendingVirtualSpawns = pending;
                    worker.ExpectedStageCount = immediate + pending;
                    job.Workers.Add(worker);
                    occupiedMachines.Add(cand.MachineId);
                }
            }
        }

        private static void SyncJobAggregateState(XeAutomationJob job)
        {
            if (job.Workers.Count == 0)
            {
                job.AssignedMachineId = 0;
                job.Progress = 0f;
                job.State = XeJobState.Queued;
                if (string.IsNullOrEmpty(job.StatusKey) ||
                    job.StatusKey is "xe.job.staging" or "xe.job.running" or "xe.job.collecting" or "xe.job.waitingstorage")
                {
                    job.StatusKey = "xe.job.queued";
                }
                return;
            }

            job.AssignedMachineId = job.Workers[0].MachineId;
            job.AssignedMachineKind = job.Workers[0].MachineKind;

            float bestProgress = 0f;
            int bestPriority = -1;
            XeJobState bestState = job.Workers[0].State;
            string bestKey = job.Workers[0].StatusKey;

            for (int i = 0; i < job.Workers.Count; i++)
            {
                var w = job.Workers[i];
                if (w.Progress > bestProgress)
                {
                    bestProgress = w.Progress;
                }
                int prio = w.State switch
                {
                    XeJobState.Running => 5,
                    XeJobState.Staging => 4,
                    XeJobState.Collecting => 3,
                    XeJobState.WaitingStorage => 2,
                    XeJobState.WaitingPower => 1,
                    _ => 0
                };
                if (prio > bestPriority)
                {
                    bestPriority = prio;
                    bestState = w.State;
                    bestKey = w.StatusKey;
                }
            }

            job.Progress = Math.Clamp(bestProgress, 0f, 1f);
            job.State = bestState;
            job.StatusKey = bestKey;
        }

        private static float GetAssemblerEffectiveSpeed(Item item, XeAutoAssemblerComponent assembler)
        {
            return item.StatManager != null
                ? item.StatManager.GetAdjustedValueMultiplicative(ItemTalentStats.FabricationSpeed, assembler.SpeedMultiplier)
                : assembler.SpeedMultiplier;
        }

        private static float GetFabricatorEffectiveSpeed(Item item, Fabricator fab)
        {
            return item.StatManager != null
                ? item.StatManager.GetAdjustedValueMultiplicative(ItemTalentStats.FabricationSpeed, fab.FabricationSpeed)
                : fab.FabricationSpeed;
        }

        private static float GetDeconstructorEffectiveSpeed(Item item, Deconstructor decon)
        {
            return item.StatManager != null
                ? item.StatManager.GetAdjustedValueMultiplicative(ItemTalentStats.DeconstructorSpeed, decon.DeconstructionSpeed)
                : decon.DeconstructionSpeed;
        }

        private static Dictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int> BuildConditionStockMap(
            ushort gridId,
            IStorageService storage,
            IReadOnlyDictionary<Identifier, int> totalStock,
            List<XeNetConditionStockEntry>? wireEntries = null)
        {
            var queries = XeRecipeCatalog.GetConditionalIngredientQueries();
            var result = storage.CountItemsMatchingConditionsBatch(gridId, queries, totalStock);
            if (wireEntries != null && result.Count > 0)
            {
                foreach (var kvp in result)
                {
                    wireEntries.Add(new XeNetConditionStockEntry
                    {
                        Identifier = kvp.Key.Id,
                        MinCondPermille = kvp.Key.MinCondPermille,
                        MaxCondPermille = kvp.Key.MaxCondPermille,
                        Count = kvp.Value
                    });
                }
            }
            return result;
        }

        private void ReleaseAllWorkers(XeAutomationJob job, bool attemptReturnItems)
        {
            for (int w = job.Workers.Count - 1; w >= 0; w--)
            {
                ReleaseSingleWorker(job, job.Workers[w], attemptReturnItems);
            }
            job.Workers.Clear();
            job.AssignedMachineId = 0;
        }

        private void ReleaseSingleWorker(XeAutomationJob job, XeMachineWorker worker, bool attemptReturnItems)
        {
            if (worker.MachineId == 0) { return; }
            var machineItem = Entity.FindEntityByID(worker.MachineId) as Item;
            if (machineItem == null || machineItem.Removed) { return; }

            switch (worker.MachineKind)
            {
                case XeMachineKind.AutoAssembler:
                case XeMachineKind.AutoDeconstructor:
                {
                    var assembler = machineItem.GetComponent<XeAutoAssemblerComponent>();
                    assembler?.EndJob();
                    OnAssemblerActiveChanged?.Invoke(machineItem.ID, false);
                    if (attemptReturnItems && assembler?.WorkChamber?.Inventory is { } inv)
                    {
                        DepositAllFromInventory(job.GridId, inv);
                    }
                    break;
                }
                case XeMachineKind.VanillaFabricator:
                {
                    var fab = machineItem.GetComponent<Fabricator>();
                    VanillaFabricatorAdapter.CancelAutomated(fab);
                    if (attemptReturnItems && fab != null)
                    {
                        if (fab.InputContainer?.Inventory is { } inInv) { DepositAllFromInventory(job.GridId, inInv); }
                        if (fab.OutputContainer?.Inventory is { } outInv) { DepositAllFromInventory(job.GridId, outInv); }
                    }
                    break;
                }
                case XeMachineKind.VanillaDeconstructor:
                {
                    var decon = machineItem.GetComponent<Deconstructor>();
                    decon?.SetActive(false, user: null, createNetworkEvent: Authority.IsMultiplayerServer);
                    if (attemptReturnItems && decon != null)
                    {
                        if (decon.InputContainer?.Inventory is { } inInv) { DepositAllFromInventory(job.GridId, inInv); }
                        if (decon.OutputContainer?.Inventory is { } outInv) { DepositAllFromInventory(job.GridId, outInv); }
                    }
                    break;
                }
            }
        }

        private void SweepStrandedAssemblers()
        {
            var net = XeServices.Network;
            var storage = XeServices.Storage;
            if (net == null || storage == null) { return; }

            var grids = net.GetAllGrids();
            for (int g = 0; g < grids.Count; g++)
            {
                var grid = grids[g];
                if (!grid.IsOnline || grid.OnlineAssemblerIds.Count == 0) { continue; }

                for (int i = 0; i < grid.OnlineAssemblerIds.Count; i++)
                {
                    ushort id = grid.OnlineAssemblerIds[i];
                    if (IsMachineOwnedByAnyJob(id)) { continue; }

                    if (Entity.FindEntityByID(id) is not Item machineItem || machineItem.Removed) { continue; }
                    var assembler = machineItem.GetComponent<XeAutoAssemblerComponent>();
                    var chamberInv = assembler?.WorkChamber?.Inventory;
                    if (assembler == null || chamberInv == null || assembler.IsCrafting || chamberInv.IsEmpty())
                    {
                        continue;
                    }

                    chamberInv.Locked = false;
                    DepositAllFromInventory(grid.GridId, chamberInv, dropRemainingIfFull: true);
                }
            }
        }

        private bool IsMachineOwnedByAnyJob(ushort machineId)
        {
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

        private static void AddPrerequisiteTargetJobs(
            Identifier targetId,
            Dictionary<Identifier, List<int>> stepJobsByTarget,
            List<int> destPrereqs)
        {
            if (targetId.IsEmpty || !stepJobsByTarget.TryGetValue(targetId, out var jobIds)) { return; }
            for (int i = 0; i < jobIds.Count; i++)
            {
                int id = jobIds[i];
                if (!destPrereqs.Contains(id))
                {
                    destPrereqs.Add(id);
                }
            }
        }

        private void DepositAllFromInventory(ushort gridId, Inventory inv, bool dropRemainingIfFull = false)
        {
            var storage = XeServices.Storage;
            if (storage == null || gridId == 0 || inv == null || inv.IsEmpty()) { return; }

            var items = new List<Item>();
            foreach (var it in inv.AllItems)
            {
                if (it != null && !it.Removed)
                {
                    items.Add(it);
                }
            }

            for (int i = 0; i < items.Count; i++)
            {
                if (!storage.TryDepositMachineOutput(gridId, items[i], out _) &&
                    dropRemainingIfFull &&
                    !items[i].Removed &&
                    items[i].ParentInventory == inv)
                {
                    inv.RemoveItem(items[i]);
                    items[i].Drop(dropper: null);
                }
            }
        }

        private int EjectUnstorableItemsFromInventory(ushort gridId, Inventory inv, ushort sourceTerminalId, Item machineItem)
        {
            var storage = XeServices.Storage;
            if (storage == null || gridId == 0 || inv == null || inv.IsEmpty()) { return 0; }

            var items = new List<Item>();
            foreach (var it in inv.AllItems)
            {
                if (it != null && !it.Removed)
                {
                    items.Add(it);
                }
            }

            int ejected = 0;
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item.Removed || item.ParentInventory != inv) { continue; }
                if (storage.CanGridPotentiallyStoreItem(gridId, item)) { continue; }

                EjectItemToTerminalOrMachine(item, inv, sourceTerminalId, machineItem, actor: null);
                ejected++;
            }
            return ejected;
        }

        private static int EjectAllItemsFromInventory(Inventory inv, ushort sourceTerminalId, Item machineItem, Character? actor)
        {
            if (inv == null || inv.IsEmpty()) { return 0; }

            var items = new List<Item>();
            foreach (var it in inv.AllItems)
            {
                if (it != null && !it.Removed)
                {
                    items.Add(it);
                }
            }

            int ejected = 0;
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item.Removed || item.ParentInventory != inv) { continue; }
                EjectItemToTerminalOrMachine(item, inv, sourceTerminalId, machineItem, actor);
                ejected++;
            }
            return ejected;
        }

        private static void EjectItemToTerminalOrMachine(Item item, Inventory sourceInv, ushort sourceTerminalId, Item machineItem, Character? actor)
        {
            item.Drop(dropper: actor, createNetworkEvent: true, setTransform: true);
            if (item.ParentInventory == sourceInv)
            {
                sourceInv.RemoveItem(item);
                if (Authority.IsMultiplayer)
                {
                    sourceInv.CreateNetworkEvent();
                }
            }

            Submarine? targetSub = machineItem.Submarine;
            Vector2? targetSimPos = machineItem.SimPosition;

            if (sourceTerminalId != 0 &&
                Entity.FindEntityByID(sourceTerminalId) is Item termItem &&
                !termItem.Removed &&
                termItem.ParentInventory == null &&
                (targetSub == null || termItem.Submarine == targetSub))
            {
                targetSub = termItem.Submarine;
                targetSimPos = termItem.SimPosition;
            }
            else if (actor != null && !actor.Removed && (targetSub == null || actor.Submarine == targetSub))
            {
                targetSub = actor.Submarine;
                targetSimPos = actor.SimPosition;
            }

            if (targetSimPos.HasValue)
            {
                item.SetTransform(targetSimPos.Value, 0f, findNewHull: true, setPrevTransform: true, forceSubmarine: targetSub);
                if (item.body?.FarseerBody != null)
                {
                    item.body.FarseerBody.LinearVelocity = Vector2.Zero;
                    item.body.FarseerBody.AngularVelocity = 0f;
                }
            }
        }

        private static float EstimateJobRemainingSeconds(XeAutomationJob job)
        {
            float baseCycleSec = 5f;
            if (job.Kind == XeJobKind.Craft)
            {
                if (XeRecipeCatalog.TryGetSpec(job.RecipeHash, out var spec) && spec.RequiredTime > 0f)
                {
                    baseCycleSec = Math.Max(0.5f, spec.RequiredTime);
                }
            }
            else if (ItemPrefab.Prefabs.TryGet(job.TargetIdentifier, out var dp) && dp != null && dp.DeconstructTime > 0f)
            {
                baseCycleSec = Math.Max(0.5f, dp.DeconstructTime);
            }

            float runningRemain = 0f;
            int activeWorkers = Math.Max(1, job.Workers.Count);
            for (int w = 0; w < job.Workers.Count; w++)
            {
                var wk = job.Workers[w];
                float wkRem = (1f - Math.Clamp(wk.Progress, 0f, 1f)) * baseCycleSec * Math.Max(1, wk.BatchCycles);
                if (wkRem > runningRemain)
                {
                    runningRemain = wkRem;
                }
            }

            float queuedRemain = job.RemainingUnassignedCycles * baseCycleSec / activeWorkers;
            return Math.Max(0f, runningRemain + queuedRemain);
        }

        private void RemoveJobAt(int index)
        {
            var job = _jobs[index];
            _retryCooldowns.Remove(job.JobId);
            _lastSweepSigByGrid.Remove(job.GridId);
            _jobs.RemoveAt(index);
        }

        private static int CountInventoryItems(Inventory inv)
        {
            int count = 0;
            foreach (var it in inv.AllItems)
            {
                if (it != null && !it.Removed) { count++; }
            }
            return count;
        }

        private static float GetDeconstructorProgress(Deconstructor decon)
        {
            if (DeconProgressField == null) { return 0f; }
            return DeconProgressField.GetValue(decon) is float f ? Math.Clamp(f, 0f, 1f) : 0f;
        }

        private static bool ValidateTerminalGrid(
            Character? actor,
            ushort terminalId,
            out XeGridSnapshot? grid,
            out XeCommandResult failResult)
        {
            grid = null;
            var net = XeServices.Network;
            if (net == null)
            {
                failResult = XeCommandResult.Fail(XeResultCode.NetworkOffline, "xe.result.networkoffline");
                return false;
            }

            var termItem = Entity.FindEntityByID(terminalId) as Item;
            var termComp = termItem?.GetComponent<XeTerminalComponent>();
            bool isWireless = termComp?.IsWireless == true;

            if (actor != null)
            {
                if (actor.Removed || actor.IsDead || actor.IsUnconscious || actor.IsIncapacitated)
                {
                    failResult = XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated");
                    return false;
                }

                if (termItem == null || termItem.Removed || termComp == null)
                {
                    failResult = XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
                    return false;
                }

                if (isWireless)
                {
                    if (!XeDebugMode.Enabled && !ReferenceEquals(termItem.GetRootInventoryOwner(), actor))
                    {
                        failResult = XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.result.unauthorized");
                        return false;
                    }
                }
                else
                {
                    if (!XeDebugMode.Enabled && !net.CanInteractWithEntity(actor, terminalId))
                    {
                        failResult = XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.result.unauthorized");
                        return false;
                    }

                    if (!XeDebugMode.Enabled &&
                        actor.SelectedItem != termItem &&
                        actor.SelectedSecondaryItem != termItem &&
                        Vector2.Distance(actor.WorldPosition, termItem.WorldPosition) > XeStorageService.MaxFallbackInteractDistance &&
                        !actor.CanInteractWith(termItem, checkLinked: false))
                    {
                        failResult = XeCommandResult.Fail(XeResultCode.OutOfRange, "xe.result.outofrange");
                        return false;
                    }
                }
            }

            if (XeDebugMode.Enabled)
            {
                net.MarkTopologyDirty();
                net.FlushTopologyIfDirty();
            }

            grid = net.ResolveGridForTerminal(terminalId, actor);
            if (grid == null)
            {
                failResult = isWireless
                    ? XeCommandResult.Fail(XeResultCode.OutOfWirelessRange, "xe.result.outofwirelessrange")
                    : XeCommandResult.Fail(XeResultCode.NetworkOffline, "xe.result.networkoffline");
                return false;
            }

            if (!grid.IsOnline)
            {
                failResult = grid.Status switch
                {
                    XeNetworkStatus.NoPower => XeCommandResult.Fail(XeResultCode.NoPower, "xe.result.nopower"),
                    XeNetworkStatus.NoBandwidth => XeCommandResult.Fail(XeResultCode.NoBandwidth, "xe.result.nobandwidth"),
                    XeNetworkStatus.OutOfRange => XeCommandResult.Fail(XeResultCode.OutOfWirelessRange, "xe.result.outofwirelessrange"),
                    _ => XeCommandResult.Fail(XeResultCode.NetworkOffline, "xe.result.networkoffline")
                };
                return false;
            }

            failResult = default;
            return true;
        }

        public XeCommandResult ExecuteAutoRuleUpdate(Character? actor, XeNetAutoRuleUpdateRequest req)
        {
            if (!ValidateTerminalGrid(actor, req.TerminalId, out var grid, out var fail))
            {
                return fail;
            }

            if (actor != null && !(XeServices.Network?.HasCraftPermission(actor, grid!.GridId) ?? true))
            {
                return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
            }

            var rules = LoadRulesForGrid(grid!);
            int affectedCount = 1;

            switch (req.Action)
            {
                case XeAutoRuleAction.Upsert:
                {
                    if (req.TargetIdentifier.IsEmpty)
                    {
                        return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
                    }

                    int minTarget = req.Kind == XeAutoRuleKind.MaintainStock ? 1 : 0;
                    int targetCount = Math.Clamp(req.TargetCount, minTarget, 9999);
                    int triggerBelow = req.Kind == XeAutoRuleKind.MaintainStock
                        ? Math.Clamp(req.TriggerBelow <= 0 ? targetCount : req.TriggerBelow, 1, targetCount)
                        : 0;

                    XeAutoRule? existing = null;
                    if (req.RuleId > 0)
                    {
                        for (int i = 0; i < rules.Count; i++)
                        {
                            if (rules[i].RuleId == req.RuleId) { existing = rules[i]; break; }
                        }
                    }
                    else
                    {
                        for (int i = 0; i < rules.Count; i++)
                        {
                            var r = rules[i];
                            if (r.Kind == req.Kind && r.TargetIdentifier == req.TargetIdentifier && r.RecipeHash == req.RecipeHash)
                            {
                                existing = r;
                                break;
                            }
                        }
                    }

                    if (existing != null)
                    {
                        var candidate = new XeAutoRule
                        {
                            RuleId = existing.RuleId,
                            Kind = req.Kind,
                            TargetIdentifier = req.TargetIdentifier,
                            RecipeHash = req.RecipeHash,
                            TargetCount = targetCount,
                            TriggerBelow = triggerBelow,
                            Enabled = req.Enabled
                        };
                        if (XeAutoRuleCodec.HasConflict(rules, candidate))
                        {
                            return XeCommandResult.Fail(XeResultCode.RuleConflict, "xe.result.ruleconflict");
                        }

                        existing.Kind = candidate.Kind;
                        existing.TargetIdentifier = candidate.TargetIdentifier;
                        existing.RecipeHash = candidate.RecipeHash;
                        existing.TargetCount = candidate.TargetCount;
                        existing.TriggerBelow = candidate.TriggerBelow;
                        existing.Enabled = candidate.Enabled;
                        _autoRuleBackoff.Remove((grid!.GridId, existing.RuleId));
                        if (!existing.Enabled)
                        {
                            CancelQueuedAutoRuleJobs(grid.GridId, existing.RuleId);
                        }
                    }
                    else
                    {
                        if (rules.Count >= XeAutoRuleCodec.MaxAutoRulesPerGrid)
                        {
                            return XeCommandResult.Fail(XeResultCode.RuleLimitReached, "xe.result.rulelimitreached");
                        }

                        int nextId = 1;
                        for (int i = 0; i < rules.Count; i++)
                        {
                            if (rules[i].RuleId >= nextId) { nextId = rules[i].RuleId + 1; }
                        }

                        var candidate = new XeAutoRule
                        {
                            RuleId = nextId,
                            Kind = req.Kind,
                            TargetIdentifier = req.TargetIdentifier,
                            RecipeHash = req.RecipeHash,
                            TargetCount = targetCount,
                            TriggerBelow = triggerBelow,
                            Enabled = req.Enabled
                        };
                        if (XeAutoRuleCodec.HasConflict(rules, candidate))
                        {
                            return XeCommandResult.Fail(XeResultCode.RuleConflict, "xe.result.ruleconflict");
                        }

                        rules.Add(candidate);
                        _autoRuleBackoff.Remove((grid!.GridId, candidate.RuleId));
                    }
                    break;
                }

                case XeAutoRuleAction.Remove:
                {
                    int idx = rules.FindIndex(r => r.RuleId == req.RuleId);
                    if (idx < 0)
                    {
                        return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
                    }
                    rules.RemoveAt(idx);
                    _autoRuleBackoff.Remove((grid!.GridId, req.RuleId));
                    _autoRuleEval.Remove((grid.GridId, req.RuleId));
                    CancelQueuedAutoRuleJobs(grid.GridId, req.RuleId);
                    break;
                }

                case XeAutoRuleAction.ToggleEnabled:
                {
                    XeAutoRule? target = null;
                    for (int i = 0; i < rules.Count; i++)
                    {
                        if (rules[i].RuleId == req.RuleId) { target = rules[i]; break; }
                    }
                    if (target == null)
                    {
                        return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
                    }

                    bool nextEnabled = !target.Enabled;
                    if (nextEnabled)
                    {
                        var probe = new XeAutoRule
                        {
                            RuleId = target.RuleId,
                            Kind = target.Kind,
                            TargetIdentifier = target.TargetIdentifier,
                            RecipeHash = target.RecipeHash,
                            TargetCount = target.TargetCount,
                            TriggerBelow = target.TriggerBelow,
                            Enabled = true
                        };
                        if (XeAutoRuleCodec.HasConflict(rules, probe))
                        {
                            return XeCommandResult.Fail(XeResultCode.RuleConflict, "xe.result.ruleconflict");
                        }
                    }

                    target.Enabled = nextEnabled;
                    _autoRuleBackoff.Remove((grid!.GridId, target.RuleId));
                    if (!target.Enabled)
                    {
                        CancelQueuedAutoRuleJobs(grid.GridId, target.RuleId);
                    }
                    break;
                }

                case XeAutoRuleAction.SetAutoRefillEmpty:
                {
                    SetAutoRefillEmptyEnabled(grid!, req.Enabled);
                    if (!req.Enabled)
                    {
                        CancelQueuedAutoRuleJobs(grid!.GridId, GlobalAutoRefillRuleId);
                    }
                    _autoRuleSweepAccum = AutoRuleSweepIntervalSeconds;
                    SweepAutoRules();
                    return XeCommandResult.Ok(
                        req.Enabled ? 1 : 0,
                        req.Enabled ? "xe.msg.autorefillon" : "xe.msg.autorefilloff");
                }

                case XeAutoRuleAction.SetAutoRefillThreshold:
                {
                    int pct = NormalizeAutoRefillThresholdPct(req.TargetCount);
                    SetAutoRefillThresholdPct(grid!, pct);
                    _autoRuleSweepAccum = AutoRuleSweepIntervalSeconds;
                    SweepAutoRules();
                    return XeCommandResult.Ok(pct, "xe.msg.autorefillthreshold");
                }

                default:
                    return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            SaveRulesForGrid(grid!, rules);
            _autoRuleSweepAccum = AutoRuleSweepIntervalSeconds;
            SweepAutoRules();
            return XeCommandResult.Ok(affectedCount, "xe.msg.autorulesaved");
        }

        private bool GetAutoRefillEmptyEnabled(XeGridSnapshot grid)
        {
            if (grid.ControllerId != 0 &&
                Entity.FindEntityByID(grid.ControllerId) is Item ctrlItem &&
                !ctrlItem.Removed &&
                ctrlItem.GetComponent<XeControllerComponent>() is { } ctrl)
            {
                return ctrl.AutoRefillEmpty;
            }

            return !_debugAutoRefillEmptyByGrid.TryGetValue(grid.GridId, out bool enabled) || enabled;
        }

        private void SetAutoRefillEmptyEnabled(XeGridSnapshot grid, bool enabled)
        {
            _lastSweepSigByGrid.Remove(grid.GridId);
            if (grid.ControllerId != 0 &&
                Entity.FindEntityByID(grid.ControllerId) is Item ctrlItem &&
                !ctrlItem.Removed &&
                ctrlItem.GetComponent<XeControllerComponent>() is { } ctrl)
            {
                ctrl.AutoRefillEmpty = enabled;
                return;
            }

            _debugAutoRefillEmptyByGrid[grid.GridId] = enabled;
        }

        private int GetAutoRefillThresholdPct(XeGridSnapshot grid)
        {
            if (grid.ControllerId != 0 &&
                Entity.FindEntityByID(grid.ControllerId) is Item ctrlItem &&
                !ctrlItem.Removed &&
                ctrlItem.GetComponent<XeControllerComponent>() is { } ctrl)
            {
                return ctrl.AutoRefillThresholdPct;
            }

            return _debugAutoRefillThresholdByGrid.TryGetValue(grid.GridId, out int pct) ? pct : 99;
        }

        private void SetAutoRefillThresholdPct(XeGridSnapshot grid, int thresholdPct)
        {
            int clamped = NormalizeAutoRefillThresholdPct(thresholdPct);
            _lastSweepSigByGrid.Remove(grid.GridId);
            if (grid.ControllerId != 0 &&
                Entity.FindEntityByID(grid.ControllerId) is Item ctrlItem &&
                !ctrlItem.Removed &&
                ctrlItem.GetComponent<XeControllerComponent>() is { } ctrl)
            {
                ctrl.AutoRefillThresholdPct = clamped;
                return;
            }

            _debugAutoRefillThresholdByGrid[grid.GridId] = clamped;
        }

        private string GetRawRulesSignature(XeGridSnapshot grid)
        {
            if (grid.ControllerId != 0 &&
                Entity.FindEntityByID(grid.ControllerId) is Item ctrlItem &&
                !ctrlItem.Removed &&
                ctrlItem.GetComponent<XeControllerComponent>() is { } ctrl)
            {
                return ctrl.AutoRulesBlob ?? string.Empty;
            }

            return _debugRuleRevByGrid.TryGetValue(grid.GridId, out int rev)
                ? $"dbg:{rev}"
                : "dbg:0";
        }

        private List<XeAutoRule> LoadRulesForGrid(XeGridSnapshot grid)
        {
            if (grid.ControllerId != 0 &&
                Entity.FindEntityByID(grid.ControllerId) is Item ctrlItem &&
                !ctrlItem.Removed &&
                ctrlItem.GetComponent<XeControllerComponent>() is { } ctrl)
            {
                return XeAutoRuleCodec.Deserialize(ctrl.AutoRulesBlob);
            }

            return _debugRulesByGrid.TryGetValue(grid.GridId, out var list)
                ? new List<XeAutoRule>(list)
                : new List<XeAutoRule>();
        }

        private void SaveRulesForGrid(XeGridSnapshot grid, List<XeAutoRule> rules)
        {
            _lastSweepSigByGrid.Remove(grid.GridId);
            if (grid.ControllerId != 0 &&
                Entity.FindEntityByID(grid.ControllerId) is Item ctrlItem &&
                !ctrlItem.Removed &&
                ctrlItem.GetComponent<XeControllerComponent>() is { } ctrl)
            {
                ctrl.AutoRulesBlob = XeAutoRuleCodec.Serialize(rules);
                return;
            }

            _debugRulesByGrid[grid.GridId] = new List<XeAutoRule>(rules);
            _debugRuleRevByGrid[grid.GridId] = _debugRuleRevByGrid.TryGetValue(grid.GridId, out int prev) ? prev + 1 : 1;
        }

        private void CancelQueuedAutoRuleJobs(ushort gridId, int ruleId)
        {
            for (int i = _jobs.Count - 1; i >= 0; i--)
            {
                var j = _jobs[i];
                if (j.GridId == gridId && j.IsAutoRuleJob && j.AutoRuleId == ruleId && !j.HasActiveWorkers)
                {
                    RemoveJobAt(i);
                }
            }
        }

        private void ApplyDynamicBackoff(ushort gridId, Identifier targetId, int sourceKind)
        {
            var key = (gridId, targetId, sourceKind);
            float nextDelay = 5f;
            if (_dynamicAutoBackoff.TryGetValue(key, out var existing))
            {
                nextDelay = existing.Delay switch
                {
                    < 10f => 15f,
                    _ => 30f
                };
            }
            _dynamicAutoBackoff[key] = (Timing.TotalTime + nextDelay, nextDelay);
        }

        private void ApplyRuleBackoff(ushort gridId, int ruleId)
        {
            float nextDelay = 5f;
            if (_autoRuleBackoff.TryGetValue((gridId, ruleId), out var existing))
            {
                nextDelay = existing.Delay switch
                {
                    < 10f => 15f,
                    < 25f => 30f,
                    _ => 30f
                };
            }
            _autoRuleBackoff[(gridId, ruleId)] = (Timing.TotalTime + nextDelay, nextDelay);
        }

        private void SweepAutoRules()
        {
            var net = XeServices.Network;
            var storage = XeServices.Storage;
            if (net == null || storage == null) { return; }

            double now = Timing.TotalTime;
            var grids = net.GetAllGrids();
            var recipesByTarget = XeRecipeCatalog.GetSpecsByTarget();
            bool IsUnlocked(XeRecipeSpec s) =>
                !s.RequiresRecipe ||
                (ItemPrefab.Prefabs.TryGet(s.TargetIdentifier, out var p) &&
                 p != null &&
                 VanillaFabricatorAdapter.AnyCrewHasRecipe(null, p));

            for (int g = 0; g < grids.Count; g++)
            {
                var grid = grids[g];
                if (!grid.IsOnline)
                {
                    _lastSweepSigByGrid.Remove(grid.GridId);
                    continue;
                }

                int invVer = storage.GetGridInventoryVersion(grid.GridId);
                string rulesSig = GetRawRulesSignature(grid);
                bool autoRefillEmpty = GetAutoRefillEmptyEnabled(grid);
                int autoRefillThresholdPct = GetAutoRefillThresholdPct(grid);
                bool hasPoweredDecon = HasPoweredDeconstructor(grid);
                int fabCount = grid.OnlineAssemblerIds.Count + grid.OnlineFabricatorIds.Count + grid.OnlineDeconstructorIds.Count;

                int activeTotal = 0;
                int activeAuto = 0;
                for (int i = 0; i < _jobs.Count; i++)
                {
                    if (_jobs[i].GridId == grid.GridId)
                    {
                        activeTotal++;
                        if (_jobs[i].IsAutoRuleJob) { activeAuto++; }
                    }
                }

                if (_lastSweepSigByGrid.TryGetValue(grid.GridId, out var prevSig) &&
                    prevSig.InvVersion == invVer &&
                    string.Equals(prevSig.RulesSig, rulesSig, StringComparison.Ordinal) &&
                    prevSig.AutoRefillEmpty == autoRefillEmpty &&
                    prevSig.AutoRefillThresholdPct == autoRefillThresholdPct &&
                    prevSig.HasDecon == hasPoweredDecon &&
                    prevSig.ActiveTotal == activeTotal &&
                    prevSig.ActiveAuto == activeAuto &&
                    prevSig.FabCount == fabCount &&
                    now < prevSig.NextWakeTime)
                {
                    continue;
                }

                _dynamicAutoDeficits.Remove(grid.GridId);

                var rules = LoadRulesForGrid(grid);
                var usableStock = storage.GetUsableItemCountsByIdentifier(grid.GridId);
                var totalStock = storage.GetTotalItemCountsByIdentifier(grid.GridId);
                var conditionStock = BuildConditionStockMap(grid.GridId, storage, totalStock);
                var supportedTypes = GetGridSupportedFabricatorIds(grid.GridId);

                var explicitAutoRefillTargets = new HashSet<Identifier>();
                var explicitAutoDeconTargets = new HashSet<Identifier>();
                for (int rIdx = 0; rIdx < rules.Count; rIdx++)
                {
                    var r = rules[rIdx];
                    if (!r.Enabled) { continue; }
                    if (r.Kind == XeAutoRuleKind.AutoRefill) { explicitAutoRefillTargets.Add(r.TargetIdentifier); }
                    else if (r.Kind == XeAutoRuleKind.AutoDeconstruct) { explicitAutoDeconTargets.Add(r.TargetIdentifier); }
                }

                for (int rIdx = 0; rIdx < rules.Count; rIdx++)
                {
                    var rule = rules[rIdx];
                    var evalKey = (grid.GridId, rule.RuleId);

                    if (!rule.Enabled)
                    {
                        _autoRuleEval[evalKey] = (XeAutoRuleStatus.Disabled, new List<XeMissingMaterial>(0));
                        continue;
                    }

                    if (XeAutoRuleCodec.HasConflict(rules, rule))
                    {
                        _autoRuleEval[evalKey] = (XeAutoRuleStatus.Conflict, new List<XeMissingMaterial>(0));
                        continue;
                    }

                    int inFlight = GetInFlightCountForRule(grid.GridId, rule);
                    bool backedOff = _autoRuleBackoff.TryGetValue(evalKey, out var bInfo) && now < bInfo.RetryAfter;

                    if (rule.Kind == XeAutoRuleKind.MaintainStock)
                    {
                        int usable = usableStock.TryGetValue(rule.TargetIdentifier, out int u) ? u : 0;
                        int needed = XeAutoRuleCodec.ComputeMaintainStockOrderCount(usable, inFlight, rule.TargetCount, rule.TriggerBelow);
                        if (needed <= 0)
                        {
                            _autoRuleBackoff.Remove(evalKey);
                            _autoRuleEval[evalKey] = (inFlight > 0 ? XeAutoRuleStatus.Active : XeAutoRuleStatus.Satisfied, new List<XeMissingMaterial>(0));
                            continue;
                        }

                        var spec = PickMaintainStockSpec(rule.TargetIdentifier, rule.RecipeHash, supportedTypes, IsUnlocked);
                        if (spec == null || !XeCraftingPlanner.IsRecipeSupported(spec, supportedTypes))
                        {
                            ApplyRuleBackoff(grid.GridId, rule.RuleId);
                            _autoRuleEval[evalKey] = (XeAutoRuleStatus.NoMachine, new List<XeMissingMaterial>(0));
                            continue;
                        }

                        var plan = PlanCraftWithPartialFallback(
                            spec,
                            needed,
                            recipesByTarget,
                            totalStock,
                            supportedTypes,
                            IsUnlocked,
                            usableStock,
                            conditionStock,
                            out var fullMissing);

                        if (!plan.CanCraft)
                        {
                            ApplyRuleBackoff(grid.GridId, rule.RuleId);
                            _autoRuleEval[evalKey] = (XeAutoRuleStatus.MissingMaterials, fullMissing);
                            continue;
                        }

                        if (inFlight > 0)
                        {
                            _autoRuleEval[evalKey] = (XeAutoRuleStatus.Active, new List<XeMissingMaterial>(0));
                            continue;
                        }

                        if (backedOff || activeAuto >= MaxAutoRuleJobsPerGrid || activeTotal + plan.Steps.Count > MaxActiveJobsPerGrid)
                        {
                            _autoRuleEval[evalKey] = (XeAutoRuleStatus.Active, new List<XeMissingMaterial>(0));
                            continue;
                        }

                        EnqueueAutoCraftPlan(grid, rule.RuleId, plan.Steps);
                        activeAuto += plan.Steps.Count;
                        activeTotal += plan.Steps.Count;
                        _autoRuleBackoff.Remove(evalKey);
                        _autoRuleEval[evalKey] = (XeAutoRuleStatus.Active, new List<XeMissingMaterial>(0));
                        _dispatchAccum = DispatchIntervalSeconds;
                    }
                    else if (rule.Kind == XeAutoRuleKind.AutoRefill)
                    {
                        var spec = PickAutoRefillSpec(rule.TargetIdentifier, rule.RecipeHash);
                        if (spec == null || !XeCraftingPlanner.IsRecipeSupported(spec, supportedTypes) || !IsUnlocked(spec))
                        {
                            ApplyRuleBackoff(grid.GridId, rule.RuleId);
                            _autoRuleEval[evalKey] = (XeAutoRuleStatus.NoMachine, new List<XeMissingMaterial>(0));
                            continue;
                        }

                        GetEmptyRangeForRefillSpec(spec, rule.TargetIdentifier, autoRefillThresholdPct, out float minCond, out float maxCond);
                        int emptyCount = storage.CountItemsMatchingCondition(grid.GridId, rule.TargetIdentifier, minCond, maxCond);
                        int needed = XeAutoRuleCodec.ComputeAutoRefillOrderCount(emptyCount, inFlight);
                        if (needed <= 0)
                        {
                            _autoRuleBackoff.Remove(evalKey);
                            _autoRuleEval[evalKey] = (inFlight > 0 ? XeAutoRuleStatus.Active : XeAutoRuleStatus.Satisfied, new List<XeMissingMaterial>(0));
                            continue;
                        }

                        var plan = PlanCraftWithPartialFallback(
                            spec,
                            needed * spec.OutputAmount,
                            recipesByTarget,
                            totalStock,
                            supportedTypes,
                            IsUnlocked,
                            usableStock,
                            conditionStock,
                            out var fullMissing);

                        if (!plan.CanCraft)
                        {
                            ApplyRuleBackoff(grid.GridId, rule.RuleId);
                            _autoRuleEval[evalKey] = (XeAutoRuleStatus.MissingMaterials, fullMissing);
                            continue;
                        }

                        if (inFlight > 0)
                        {
                            _autoRuleEval[evalKey] = (XeAutoRuleStatus.Active, new List<XeMissingMaterial>(0));
                            continue;
                        }

                        if (backedOff || activeAuto >= MaxAutoRuleJobsPerGrid || activeTotal + plan.Steps.Count > MaxActiveJobsPerGrid)
                        {
                            _autoRuleEval[evalKey] = (XeAutoRuleStatus.Active, new List<XeMissingMaterial>(0));
                            continue;
                        }

                        EnqueueAutoCraftPlan(grid, rule.RuleId, plan.Steps);
                        activeAuto += plan.Steps.Count;
                        activeTotal += plan.Steps.Count;
                        _autoRuleBackoff.Remove(evalKey);
                        _autoRuleEval[evalKey] = (XeAutoRuleStatus.Active, new List<XeMissingMaterial>(0));
                        _dispatchAccum = DispatchIntervalSeconds;
                    }
                    else
                    {
                        int totalSafe = GetSafeDeconstructableAllQualities(storage, grid.GridId, rule.TargetIdentifier, out int firstQuality, out int firstQualityCount);
                        int needed = XeAutoRuleCodec.ComputeAutoDeconstructOrderCount(totalSafe, inFlight, rule.TargetCount);
                        if (needed <= 0)
                        {
                            _autoRuleBackoff.Remove(evalKey);
                            _autoRuleEval[evalKey] = (inFlight > 0 ? XeAutoRuleStatus.Active : XeAutoRuleStatus.Satisfied, new List<XeMissingMaterial>(0));
                            continue;
                        }

                        if (!hasPoweredDecon)
                        {
                            ApplyRuleBackoff(grid.GridId, rule.RuleId);
                            _autoRuleEval[evalKey] = (XeAutoRuleStatus.NoMachine, new List<XeMissingMaterial>(0));
                            continue;
                        }

                        if (inFlight > 0 || backedOff || activeAuto >= MaxAutoRuleJobsPerGrid || activeTotal >= MaxActiveJobsPerGrid)
                        {
                            _autoRuleEval[evalKey] = (XeAutoRuleStatus.Active, new List<XeMissingMaterial>(0));
                            continue;
                        }

                        if (firstQuality >= 0 && firstQualityCount > 0)
                        {
                            int countToQueue = Math.Min(Math.Min(needed, firstQualityCount), 16);
                            _jobs.Add(new XeAutomationJob
                            {
                                JobId = _nextJobId++,
                                OrderGroupId = _nextGroupId++,
                                GridId = grid.GridId,
                                SourceTerminalId = 0,
                                Kind = XeJobKind.Deconstruct,
                                State = XeJobState.Queued,
                                DeconstructKey = new XeItemKey(rule.TargetIdentifier, firstQuality),
                                TargetIdentifier = rule.TargetIdentifier,
                                TotalCycles = countToQueue,
                                StatusKey = "xe.job.queued",
                                IsAutoRuleJob = true,
                                AutoRuleId = rule.RuleId
                            });
                            activeAuto++;
                            activeTotal++;
                            _autoRuleBackoff.Remove(evalKey);
                            _autoRuleEval[evalKey] = (XeAutoRuleStatus.Active, new List<XeMissingMaterial>(0));
                            _dispatchAccum = DispatchIntervalSeconds;
                        }
                    }
                }

                // Dynamic zero-config 0% Auto-Refill policy across ALL depletable items with a fabricator recycle recipe
                if (autoRefillEmpty)
                {
                    var aggEntries = storage.GetAggregatedEntries(grid.GridId);
                    var scannedIds = new HashSet<Identifier>();
                    for (int e = 0; e < aggEntries.Count; e++)
                    {
                        var agg = aggEntries[e];
                        if (agg.DegradedCount <= 0 || agg.Key.Identifier.IsEmpty) { continue; }
                        var id = agg.Key.Identifier;
                        if (!scannedIds.Add(id)) { continue; }
                        if (explicitAutoRefillTargets.Contains(id) || explicitAutoDeconTargets.Contains(id)) { continue; }

                        var spec = PickAutoRefillSpec(id, 0);
                        if (spec == null || !XeCraftingPlanner.IsRecipeSupported(spec, supportedTypes) || !IsUnlocked(spec)) { continue; }

                        GetEmptyRangeForRefillSpec(spec, id, autoRefillThresholdPct, out float minCond, out float maxCond);
                        int emptyCount = storage.CountItemsMatchingCondition(grid.GridId, id, minCond, maxCond);
                        int inFlight = GetInFlightRecycleCraftCycles(grid.GridId, id);
                        int needed = XeAutoRuleCodec.ComputeAutoRefillOrderCount(emptyCount, inFlight);
                        if (needed <= 0)
                        {
                            _dynamicAutoBackoff.Remove((grid.GridId, id, 1));
                            continue;
                        }

                        var plan = PlanCraftWithPartialFallback(
                            spec,
                            needed * spec.OutputAmount,
                            recipesByTarget,
                            totalStock,
                            supportedTypes,
                            IsUnlocked,
                            usableStock,
                            conditionStock,
                            out var fullMissing);

                        if (!plan.CanCraft)
                        {
                            ApplyDynamicBackoff(grid.GridId, id, 1);
                            RecordDynamicDeficit(grid.GridId, fullMissing);
                            continue;
                        }

                        bool backedOff = _dynamicAutoBackoff.TryGetValue((grid.GridId, id, 1), out var db) && now < db.RetryAfter;
                        if (inFlight > 0 || backedOff || activeAuto >= MaxAutoRuleJobsPerGrid || activeTotal + plan.Steps.Count > MaxActiveJobsPerGrid)
                        {
                            continue;
                        }

                        EnqueueAutoCraftPlan(grid, GlobalAutoRefillRuleId, plan.Steps);
                        activeAuto += plan.Steps.Count;
                        activeTotal += plan.Steps.Count;
                        _dynamicAutoBackoff.Remove((grid.GridId, id, 1));
                        _dispatchAccum = DispatchIntervalSeconds;
                    }
                }

                // AE2 Export-Bus Crafting Card: PickupOut buses with AutoCraftMissing + StockQuota
                var busDeficits = storage.GetPickupOutAutoCraftDeficits(grid.GridId);
                if (busDeficits.Count > 0)
                {
                    foreach (var kvp in busDeficits)
                    {
                        var id = kvp.Key;
                        int containerNeed = kvp.Value;
                        if (containerNeed <= 0 || id.IsEmpty || explicitAutoDeconTargets.Contains(id)) { continue; }

                        int usableInGrid = usableStock.TryGetValue(id, out int u) ? u : 0;
                        int inFlight = GetInFlightCraftOutputForTarget(grid.GridId, id);
                        int toCraft = containerNeed - usableInGrid - inFlight;
                        if (toCraft <= 0)
                        {
                            _dynamicAutoBackoff.Remove((grid.GridId, id, 2));
                            continue;
                        }

                        var spec = PickMaintainStockSpec(id, 0, supportedTypes, IsUnlocked);
                        if (spec == null || !XeCraftingPlanner.IsRecipeSupported(spec, supportedTypes)) { continue; }

                        var plan = PlanCraftWithPartialFallback(
                            spec,
                            toCraft,
                            recipesByTarget,
                            totalStock,
                            supportedTypes,
                            IsUnlocked,
                            usableStock,
                            conditionStock,
                            out var fullMissing);

                        if (!plan.CanCraft)
                        {
                            ApplyDynamicBackoff(grid.GridId, id, 2);
                            RecordDynamicDeficit(grid.GridId, fullMissing);
                            continue;
                        }

                        bool backedOff = _dynamicAutoBackoff.TryGetValue((grid.GridId, id, 2), out var db) && now < db.RetryAfter;
                        if (inFlight > 0 || backedOff || activeAuto >= MaxAutoRuleJobsPerGrid || activeTotal + plan.Steps.Count > MaxActiveJobsPerGrid)
                        {
                            continue;
                        }

                        EnqueueAutoCraftPlan(grid, BusAutoCraftRuleId, plan.Steps);
                        activeAuto += plan.Steps.Count;
                        activeTotal += plan.Steps.Count;
                        _dynamicAutoBackoff.Remove((grid.GridId, id, 2));
                        _dispatchAccum = DispatchIntervalSeconds;
                    }
                }

                double nextWake = double.PositiveInfinity;
                foreach (var kvp in _autoRuleBackoff)
                {
                    if (kvp.Key.GridId == grid.GridId && kvp.Value.RetryAfter > now && kvp.Value.RetryAfter < nextWake)
                    {
                        nextWake = kvp.Value.RetryAfter;
                    }
                }
                foreach (var kvp in _dynamicAutoBackoff)
                {
                    if (kvp.Key.GridId == grid.GridId && kvp.Value.RetryAfter > now && kvp.Value.RetryAfter < nextWake)
                    {
                        nextWake = kvp.Value.RetryAfter;
                    }
                }
                if (activeTotal > 0 ||
                    busDeficits.Count > 0 ||
                    (_dynamicAutoDeficits.TryGetValue(grid.GridId, out var remDeficits) && remDeficits.Count > 0))
                {
                    nextWake = Math.Min(nextWake, now + 10.0);
                }

                _lastSweepSigByGrid[grid.GridId] = (invVer, rulesSig, autoRefillEmpty, autoRefillThresholdPct, hasPoweredDecon, activeTotal, activeAuto, fabCount, nextWake);
            }
        }

        private void EnqueueAutoCraftPlan(XeGridSnapshot grid, int ruleId, IReadOnlyList<XeCraftPlanStep> steps)
        {
            int groupId = _nextGroupId++;
            var stepJobsByTarget = new Dictionary<Identifier, List<int>>();
            for (int i = 0; i < steps.Count; i++)
            {
                var step = steps[i];
                var stepJob = new XeAutomationJob
                {
                    JobId = _nextJobId++,
                    OrderGroupId = groupId,
                    GridId = grid.GridId,
                    SourceTerminalId = 0,
                    Kind = XeJobKind.Craft,
                    State = XeJobState.Queued,
                    RecipeHash = step.RecipeHash,
                    TargetIdentifier = step.TargetIdentifier,
                    TotalCycles = step.CraftCycles,
                    StatusKey = "xe.job.queued",
                    IsAutoRuleJob = true,
                    AutoRuleId = ruleId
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
        }

        private XeNetAutoRuleEntry[] BuildAutoRuleEntries(
            XeGridSnapshot grid,
            IStorageService? storage,
            Dictionary<Identifier, int>? usableStock)
        {
            var rules = LoadRulesForGrid(grid);
            if (rules.Count == 0)
            {
                return Array.Empty<XeNetAutoRuleEntry>();
            }

            var result = new XeNetAutoRuleEntry[rules.Count];
            for (int i = 0; i < rules.Count; i++)
            {
                var r = rules[i];
                int current = 0;
                if (r.Kind == XeAutoRuleKind.MaintainStock)
                {
                    if (usableStock != null)
                    {
                        usableStock.TryGetValue(r.TargetIdentifier, out current);
                    }
                }
                else if (r.Kind == XeAutoRuleKind.AutoRefill)
                {
                    if (storage != null)
                    {
                        var refillSpec = PickAutoRefillSpec(r.TargetIdentifier, r.RecipeHash);
                        GetEmptyRangeForRefillSpec(refillSpec, r.TargetIdentifier, GetAutoRefillThresholdPct(grid), out float minCond, out float maxCond);
                        current = storage.CountItemsMatchingCondition(grid.GridId, r.TargetIdentifier, minCond, maxCond);
                    }
                }
                else
                {
                    if (storage != null)
                    {
                        current = GetSafeDeconstructableAllQualities(storage, grid.GridId, r.TargetIdentifier, out _, out _);
                    }
                }

                int inFlight = GetInFlightCountForRule(grid.GridId, r);
                XeAutoRuleStatus status;
                if (!r.Enabled)
                {
                    status = XeAutoRuleStatus.Disabled;
                }
                else if (XeAutoRuleCodec.HasConflict(rules, r))
                {
                    status = XeAutoRuleStatus.Conflict;
                }
                else if (_autoRuleEval.TryGetValue((grid.GridId, r.RuleId), out var eval))
                {
                    status = eval.Status;
                }
                else
                {
                    status = inFlight > 0 ? XeAutoRuleStatus.Active : XeAutoRuleStatus.Satisfied;
                }

                result[i] = new XeNetAutoRuleEntry
                {
                    RuleId = r.RuleId,
                    Kind = r.Kind,
                    TargetIdentifier = r.TargetIdentifier,
                    RecipeHash = r.RecipeHash,
                    TargetCount = r.TargetCount,
                    TriggerBelow = r.TriggerBelow,
                    Enabled = r.Enabled,
                    CurrentCount = current,
                    InFlightCount = inFlight,
                    Status = status
                };
            }

            return result;
        }

        private XeNetMissingMaterialSummary[] BuildDeficitSummary(ushort gridId, XeNetAutoRuleEntry[] ruleEntries)
        {
            var totals = new Dictionary<Identifier, int>();
            for (int i = 0; i < ruleEntries.Length; i++)
            {
                var r = ruleEntries[i];
                if (!r.Enabled || r.Status != XeAutoRuleStatus.MissingMaterials) { continue; }
                if (!_autoRuleEval.TryGetValue((gridId, r.RuleId), out var eval) || eval.Missing.Count == 0) { continue; }

                for (int m = 0; m < eval.Missing.Count; m++)
                {
                    var miss = eval.Missing[m];
                    if (miss.MissingCount <= 0 || miss.Identifier.IsEmpty) { continue; }
                    totals.TryGetValue(miss.Identifier, out int existing);
                    totals[miss.Identifier] = existing + miss.MissingCount;
                }
            }

            if (_dynamicAutoDeficits.TryGetValue(gridId, out var dynMissing))
            {
                for (int m = 0; m < dynMissing.Count; m++)
                {
                    var miss = dynMissing[m];
                    if (miss.MissingCount <= 0 || miss.Identifier.IsEmpty) { continue; }
                    totals.TryGetValue(miss.Identifier, out int existing);
                    totals[miss.Identifier] = existing + miss.MissingCount;
                }
            }

            if (totals.Count == 0)
            {
                return Array.Empty<XeNetMissingMaterialSummary>();
            }

            var list = new List<XeNetMissingMaterialSummary>(totals.Count);
            foreach (var kvp in totals)
            {
                list.Add(new XeNetMissingMaterialSummary
                {
                    Identifier = kvp.Key,
                    MissingCount = kvp.Value
                });
            }
            list.Sort(static (a, b) =>
            {
                int cmp = b.MissingCount.CompareTo(a.MissingCount);
                return cmp != 0 ? cmp : string.Compare(a.Identifier.Value, b.Identifier.Value, StringComparison.OrdinalIgnoreCase);
            });
            return list.ToArray();
        }

        private static XeCraftPlan PlanCraftWithPartialFallback(
            XeRecipeSpec spec,
            int desiredOutputAmount,
            IReadOnlyDictionary<Identifier, IReadOnlyList<XeRecipeSpec>> recipesByTarget,
            IReadOnlyDictionary<Identifier, int> totalStock,
            IReadOnlySet<Identifier> supportedTypes,
            Func<XeRecipeSpec, bool> isUnlocked,
            IReadOnlyDictionary<Identifier, int> usableOnlyStock,
            IReadOnlyDictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int> conditionStock,
            out List<XeMissingMaterial> missingForFullDemand)
        {
            var plan = XeCraftingPlanner.PlanCraft(
                spec,
                desiredOutputAmount,
                recipesByTarget,
                totalStock,
                supportedTypes,
                isRecipeUnlocked: isUnlocked,
                usableOnlyStock: usableOnlyStock,
                conditionStock: conditionStock);

            if (plan.CanCraft)
            {
                missingForFullDemand = new List<XeMissingMaterial>(0);
                return plan;
            }

            missingForFullDemand = new List<XeMissingMaterial>(plan.Missing);
            int outPerCycle = Math.Max(1, spec.OutputAmount);
            int maxCycles = Math.Max(1, (desiredOutputAmount + outPerCycle - 1) / outPerCycle);
            int maxOut = XeCraftingPlanner.ComputeMaxCraftableOutput(
                spec,
                recipesByTarget,
                totalStock,
                supportedTypes,
                maxCyclesCap: maxCycles,
                isRecipeUnlocked: isUnlocked,
                usableOnlyStock: usableOnlyStock,
                conditionStock: conditionStock);

            if (maxOut <= 0)
            {
                return plan;
            }

            return XeCraftingPlanner.PlanCraft(
                spec,
                maxOut,
                recipesByTarget,
                totalStock,
                supportedTypes,
                isRecipeUnlocked: isUnlocked,
                usableOnlyStock: usableOnlyStock,
                conditionStock: conditionStock);
        }

        private void RecordDynamicDeficit(ushort gridId, List<XeMissingMaterial> missing)
        {
            if (missing == null || missing.Count == 0) { return; }
            if (!_dynamicAutoDeficits.TryGetValue(gridId, out var list))
            {
                list = new List<XeMissingMaterial>(missing.Count);
                _dynamicAutoDeficits[gridId] = list;
            }
            list.AddRange(missing);
        }

        private int GetInFlightRecycleCraftCycles(ushort gridId, Identifier targetId)
        {
            int sum = 0;
            for (int i = 0; i < _jobs.Count; i++)
            {
                var j = _jobs[i];
                if (j.GridId != gridId || j.Kind != XeJobKind.Craft || j.TargetIdentifier != targetId) { continue; }
                int remCycles = Math.Max(0, j.TotalCycles - j.CompletedCycles);
                if (remCycles <= 0) { continue; }
                if (!XeRecipeCatalog.TryGetSpec(j.RecipeHash, out var js) || !XeCraftingPlanner.IsRecycleOrSelfReferencingRecipe(js))
                {
                    continue;
                }
                sum += remCycles;
            }
            return sum;
        }

        private int GetInFlightCraftOutputForTarget(ushort gridId, Identifier targetId)
        {
            int sum = 0;
            for (int i = 0; i < _jobs.Count; i++)
            {
                var j = _jobs[i];
                if (j.GridId != gridId || j.Kind != XeJobKind.Craft || j.TargetIdentifier != targetId) { continue; }
                int remCycles = Math.Max(0, j.TotalCycles - j.CompletedCycles);
                if (remCycles <= 0) { continue; }
                int outPerCycle = XeRecipeCatalog.TryGetSpec(j.RecipeHash, out var js) ? Math.Max(1, js.OutputAmount) : 1;
                sum += remCycles * outPerCycle;
            }
            return sum;
        }

        private int GetInFlightCountForRule(ushort gridId, XeAutoRule rule)
        {
            int sum = 0;
            for (int i = 0; i < _jobs.Count; i++)
            {
                var j = _jobs[i];
                if (j.GridId != gridId || j.TargetIdentifier != rule.TargetIdentifier) { continue; }
                int remCycles = Math.Max(0, j.TotalCycles - j.CompletedCycles);
                if (remCycles <= 0) { continue; }

                if (rule.Kind == XeAutoRuleKind.AutoDeconstruct)
                {
                    if (j.Kind == XeJobKind.Deconstruct)
                    {
                        sum += remCycles;
                    }
                }
                else if (j.Kind == XeJobKind.Craft)
                {
                    if (rule.Kind == XeAutoRuleKind.AutoRefill)
                    {
                        if (!XeRecipeCatalog.TryGetSpec(j.RecipeHash, out var js) || !XeCraftingPlanner.IsRecycleOrSelfReferencingRecipe(js))
                        {
                            continue;
                        }
                        sum += remCycles;
                    }
                    else
                    {
                        int outPerCycle = XeRecipeCatalog.TryGetSpec(j.RecipeHash, out var js) ? Math.Max(1, js.OutputAmount) : 1;
                        sum += remCycles * outPerCycle;
                    }
                }
            }
            return sum;
        }

        private static bool HasAnyAutoDeconstructor(XeGridSnapshot grid)
        {
            for (int i = 0; i < grid.OnlineAssemblerIds.Count; i++)
            {
                if (Entity.FindEntityByID(grid.OnlineAssemblerIds[i]) is Item item &&
                    !item.Removed &&
                    item.GetComponent<XeAutoAssemblerComponent>() is { SupportsDeconstruct: true })
                {
                    return true;
                }
            }
            return false;
        }

        private static bool HasPoweredDeconstructor(XeGridSnapshot grid)
        {
            for (int i = 0; i < grid.OnlineDeconstructorIds.Count; i++)
            {
                if (Entity.FindEntityByID(grid.OnlineDeconstructorIds[i]) is Item deconItem &&
                    !deconItem.Removed &&
                    deconItem.GetComponent<Deconstructor>() is { HasPower: true })
                {
                    return true;
                }
            }
            for (int i = 0; i < grid.OnlineAssemblerIds.Count; i++)
            {
                if (Entity.FindEntityByID(grid.OnlineAssemblerIds[i]) is Item asmItem &&
                    !asmItem.Removed &&
                    asmItem.GetComponent<XeAutoAssemblerComponent>() is { SupportsDeconstruct: true } comp &&
                    (XeDebugMode.Enabled || comp.HasEffectivePower))
                {
                    return true;
                }
            }
            return false;
        }

        private static XeRecipeSpec? PickMaintainStockSpec(
            Identifier targetId,
            uint preferredHash,
            IReadOnlySet<Identifier> supportedTypes,
            Func<XeRecipeSpec, bool> isUnlocked)
        {
            if (preferredHash != 0 && XeRecipeCatalog.TryGetSpec(preferredHash, out var exact) && exact.TargetIdentifier == targetId)
            {
                return exact;
            }

            var specs = XeRecipeCatalog.GetSpecsForTarget(targetId);
            XeRecipeSpec? fallback = null;
            for (int i = 0; i < specs.Count; i++)
            {
                var s = specs[i];
                if (s.HideForNonTraitors || s.RequiredMoney > 0) { continue; }
                if (!XeCraftingPlanner.IsRecipeSupported(s, supportedTypes) || !isUnlocked(s)) { continue; }
                if (!XeCraftingPlanner.IsRecycleOrSelfReferencingRecipe(s))
                {
                    return s;
                }
                fallback ??= s;
            }
            return fallback;
        }

        private static bool IngredientMatchesTarget(XeRecipeIngredient ing, Identifier targetId)
        {
            if (ing.DefaultItem == targetId) { return true; }
            for (int a = 0; a < ing.AcceptedIdentifiers.Count; a++)
            {
                if (ing.AcceptedIdentifiers[a] == targetId) { return true; }
            }
            return false;
        }

        private static XeRecipeSpec? PickAutoRefillSpec(Identifier targetId, uint preferredHash)
        {
            if (preferredHash != 0 && XeRecipeCatalog.TryGetSpec(preferredHash, out var exact) && exact.TargetIdentifier == targetId)
            {
                return exact;
            }

            var specs = XeRecipeCatalog.GetSpecsForTarget(targetId);
            for (int i = 0; i < specs.Count; i++)
            {
                var s = specs[i];
                if (s.HideForNonTraitors || s.RequiredMoney > 0) { continue; }
                for (int k = 0; k < s.Ingredients.Count; k++)
                {
                    var ing = s.Ingredients[k];
                    if (ing.MaxCondition <= 0.1f && IngredientMatchesTarget(ing, targetId))
                    {
                        return s;
                    }
                }
            }
            return null;
        }

        public static void ComputeEffectiveRefillRange(
            float recipeMinCond,
            float recipeMaxCond,
            bool hasStrictEmptyRecipeCap,
            int userThresholdPct,
            out float minCond,
            out float maxCond)
        {
            float userMax = Math.Clamp(userThresholdPct / 100f, 0.01f, 0.99f);
            if (hasStrictEmptyRecipeCap)
            {
                minCond = Math.Clamp(recipeMinCond, 0f, 1f);
                maxCond = Math.Min(Math.Clamp(recipeMaxCond, 0.01f, 1f), userMax);
                if (maxCond < minCond) { maxCond = minCond; }
                return;
            }

            minCond = 0f;
            maxCond = Math.Min(0.10f, userMax);
        }

        private static void GetEmptyRangeForRefillSpec(XeRecipeSpec? spec, Identifier targetId, int userThresholdPct, out float minCond, out float maxCond)
        {
            if (spec != null)
            {
                for (int i = 0; i < spec.Ingredients.Count; i++)
                {
                    var ing = spec.Ingredients[i];
                    if (ing.MaxCondition <= 0.1f && IngredientMatchesTarget(ing, targetId))
                    {
                        ComputeEffectiveRefillRange(ing.MinCondition, ing.MaxCondition, hasStrictEmptyRecipeCap: true, userThresholdPct, out minCond, out maxCond);
                        return;
                    }
                }
            }

            ComputeEffectiveRefillRange(0f, 0.01f, hasStrictEmptyRecipeCap: false, userThresholdPct, out minCond, out maxCond);
        }

        private static int GetSafeDeconstructableAllQualities(
            IStorageService storage,
            ushort gridId,
            Identifier targetId,
            out int firstQuality,
            out int firstQualityCount)
        {
            firstQuality = -1;
            firstQualityCount = 0;
            int total = 0;
            for (int q = 0; q <= 3; q++)
            {
                int c = storage.GetSafeDeconstructableCount(gridId, new XeItemKey(targetId, q));
                if (c > 0)
                {
                    if (firstQuality < 0)
                    {
                        firstQuality = q;
                        firstQualityCount = c;
                    }
                    total += c;
                }
            }
            return total;
        }
    }
}
