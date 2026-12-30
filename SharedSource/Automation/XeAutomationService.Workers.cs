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
                    if (!CompleteAssemblerCycle(job, worker, assembler, chamberInv))
                    {
                        DepositAllFromInventory(job.GridId, chamberInv);
                        assembler.EndJob();
                        OnAssemblerActiveChanged?.Invoke(machineItem.ID, false);
                        _retryCooldowns[job.JobId] = 0.75f;
                        removeWorker = true;
                    }
                }
                return;
            }

            if (worker.State == XeJobState.Collecting || worker.State == XeJobState.WaitingStorage)
            {
                worker.CollectGraceTimer = Math.Max(0f, worker.CollectGraceTimer - deltaTime);
                if (worker.PendingOutputSpawns > 0)
                {
                    worker.PendingOutputSpawnTimer += deltaTime;
                    if (worker.PendingOutputSpawnTimer >= 10f)
                    {
                        XeLog.Error($"Auto-assembler output spawn timed out ({worker.PendingOutputSpawns} pending, job={job.JobId}, machine={machineItem.ID}).");
                        worker.PendingOutputSpawns = 0;
                        worker.PendingOutputSpawnTimer = 0f;
                    }
                }
                else
                {
                    worker.PendingOutputSpawnTimer = 0f;
                }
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

        private bool CompleteAssemblerCycle(XeAutomationJob job, XeMachineWorker worker, XeAutoAssemblerComponent assembler, Inventory chamberInv)
        {
            if (XeRecipeCatalog.TryGetVanillaRecipe(job.RecipeHash, out var vanillaRecipe) &&
                vanillaRecipe.TargetItem != null)
            {
                var used = new HashSet<ushort>();
                var planned = new List<(Item Item, bool Partial, float MinCondition)>();
                bool foundAll = true;
                foreach (var req in vanillaRecipe.RequiredItems)
                {
                    for (int n = 0; n < req.Amount; n++)
                    {
                        Item? matched = null;
                        foreach (var candidate in chamberInv.AllItemsMod)
                        {
                            if (candidate == null || candidate.Removed || used.Contains(candidate.ID)) { continue; }
                            if (!req.MatchesItem(candidate)) { continue; }
                            matched = candidate;
                            break;
                        }
                        if (matched == null)
                        {
                            foundAll = false;
                            break;
                        }
                        used.Add(matched.ID);
                        bool partial = ShouldConsumePartialCondition(req.UseCondition, req.MinCondition, matched.ConditionPercentage);
                        planned.Add((matched, partial, req.MinCondition));
                    }
                    if (!foundAll) { break; }
                }

                if (!foundAll || Entity.Spawner == null)
                {
                    return false;
                }

                var provenance = XeItemPolicy.ProvenanceAccumulator.Create();
                for (int p = 0; p < planned.Count; p++)
                {
                    var (candidate, partial, minCond) = planned[p];
                    // Match vanilla Fabricator.cs:1800-1804 — propagate theft & outpost origin flags from consumed ingredients
                    provenance.Include(candidate);

                    if (partial)
                    {
                        float maxCond = candidate.MaxCondition > 0f ? candidate.MaxCondition : candidate.Prefab.Health;
                        if (maxCond > 0f)
                        {
                            candidate.Condition = Math.Max(0.01f, candidate.Condition - maxCond * minCond);
                        }
                        continue;
                    }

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
                                    provenance.ApplyTo(spawned);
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
            worker.PendingOutputSpawnTimer = 0f;
            worker.StatusKey = "xe.job.collecting";
            return true;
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
                worker.PeakProgress = 0f;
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
                worker.PeakProgress = Math.Max(worker.PeakProgress, worker.Progress);

                if (!VanillaFabricatorAdapter.IsBusy(fab))
                {
                    if (!outputInv.IsEmpty() || worker.PeakProgress >= 0.85f)
                    {
                        worker.State = XeJobState.Collecting;
                        worker.Progress = 1f;
                        worker.CollectGraceTimer = 0.30f;
                        worker.StatusKey = "xe.job.collecting";
                    }
                    else
                    {
                        // Machine was manually cancelled/cleared mid-cycle with zero output — retry cleanly without false completion.
                        DepositAllFromInventory(job.GridId, outputInv);
                        DepositAllFromInventory(job.GridId, inputInv);
                        _retryCooldowns[job.JobId] = 0.75f;
                        removeWorker = true;
                    }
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
                worker.PeakProgress = 0f;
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
                if (worker.Progress > worker.PeakProgress)
                {
                    worker.PeakProgress = worker.Progress;
                }

                if (inputInv.IsEmpty() && !decon.IsActive)
                {
                    if (!outputInv.IsEmpty() || worker.PeakProgress >= 0.85f)
                    {
                        worker.State = XeJobState.Collecting;
                        worker.Progress = 1f;
                        worker.CollectGraceTimer = 0.35f;
                        worker.StatusKey = "xe.job.collecting";
                    }
                    else
                    {
                        // Input was pulled out prematurely before finishing; do not credit CompletedCycles.
                        removeWorker = true;
                    }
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
                if (FindFirstLiveItem(chamberInv) == null)
                {
                    assembler.EndJob();
                    OnAssemblerActiveChanged?.Invoke(machineItem.ID, false);
                    _retryCooldowns[job.JobId] = 0.75f;
                    removeWorker = true;
                    return;
                }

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

                if (assembler.IsReadyToComplete && !CompleteAutoDeconstructorCycle(job, worker, assembler, chamberInv))
                {
                    assembler.EndJob();
                    OnAssemblerActiveChanged?.Invoke(machineItem.ID, false);
                    _retryCooldowns[job.JobId] = 0.75f;
                    removeWorker = true;
                }
                return;
            }

            if (worker.State == XeJobState.Collecting || worker.State == XeJobState.WaitingStorage)
            {
                worker.CollectGraceTimer = Math.Max(0f, worker.CollectGraceTimer - deltaTime);
                if (worker.PendingOutputSpawns > 0)
                {
                    worker.PendingOutputSpawnTimer += deltaTime;
                    if (worker.PendingOutputSpawnTimer >= 10f)
                    {
                        XeLog.Error($"Auto-assembler output spawn timed out ({worker.PendingOutputSpawns} pending, job={job.JobId}, machine={machineItem.ID}).");
                        worker.PendingOutputSpawns = 0;
                        worker.PendingOutputSpawnTimer = 0f;
                    }
                }
                else
                {
                    worker.PendingOutputSpawnTimer = 0f;
                }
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

        private static Item? FindFirstLiveItem(Inventory inv)
        {
            foreach (var it in inv.AllItemsMod)
            {
                if (it != null && !it.Removed)
                {
                    return it;
                }
            }
            return null;
        }

        private bool CompleteAutoDeconstructorCycle(
            XeAutomationJob job,
            XeMachineWorker worker,
            XeAutoAssemblerComponent assembler,
            Inventory chamberInv)
        {
            Item? targetItem = FindFirstLiveItem(chamberInv);
            if (targetItem == null || targetItem.Prefab == null || Entity.Spawner == null)
            {
                return false;
            }

            {
                float condRatio = targetItem.MaxCondition > 0f
                    ? Math.Clamp(targetItem.Condition / targetItem.MaxCondition, 0f, 1f)
                    : 1f;
                var provenance = XeItemPolicy.ProvenanceAccumulator.Create();
                provenance.Include(targetItem);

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
                    if (!XeLinkerComponent.MatchesDeconstructRequirement(assembler.Item, deconstructItem))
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
                            // Match vanilla Deconstructor.cs:306: num3 * itemPrefab.Health * deconstructProduct.OutConditionMax
                            outCondRatio = condRatio * deconstructItem.OutConditionMax;
                        }
                        else if (deconstructItem.OutConditionMax > deconstructItem.OutConditionMin)
                        {
                            outCondRatio = MathHelper.Lerp(deconstructItem.OutConditionMin, deconstructItem.OutConditionMax, Rand.Value());
                        }
                        else
                        {
                            outCondRatio = deconstructItem.OutConditionMax;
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
                                    // Match vanilla Deconstructor.cs:795-799 — preserve provenance & stolen flags via SSOT accumulator
                                    provenance.ApplyTo(spawned);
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
            worker.PendingOutputSpawnTimer = 0f;
            worker.StatusKey = "xe.job.collecting";
            return true;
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
                        ExactQuality = null,
                        PreferredIdentifier = ing.DefaultItem,
                        PreferLowestCondition = ing.MaxCondition < 0.9999f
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
                                job.StatusKey = storage.LastPullFailedDueToLockedContainer ? "xe.job.waitinglocked" : "xe.job.waitingmaterials";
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

                ItemPrefab.Prefabs.TryGet(job.DeconstructKey.Identifier, out var jobPrefab);

                for (int i = 0; i < grid.OnlineAssemblerIds.Count; i++)
                {
                    ushort id = grid.OnlineAssemblerIds[i];
                    if (Entity.FindEntityByID(id) is not Item item || item.Removed) { continue; }
                    var assembler = item.GetComponent<XeAutoAssemblerComponent>();
                    var chamberInv = assembler?.WorkChamber?.Inventory;
                    if (assembler == null || !assembler.SupportsDeconstruct || chamberInv == null) { continue; }
                    if (jobPrefab != null && !CanMachineDeconstructPrefab(item, jobPrefab)) { continue; }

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
                    if (jobPrefab != null && !CanMachineDeconstructPrefab(item, jobPrefab)) { continue; }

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
                                ExactQuality = job.DeconstructKey.Quality,
                                ExactVariantKey = job.DeconstructKey.NormalizedVariantKey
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
                            job.StatusKey = storage.LastPullFailedDueToLockedContainer ? "xe.job.waitinglocked" : "xe.job.waitingmaterials";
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

        private static bool CanMachineDeconstructPrefab(Item machineItem, ItemPrefab prefab)
        {
            if (prefab.DeconstructItems.IsEmpty) { return false; }
            foreach (var entry in prefab.DeconstructItems)
            {
                if (entry.RequiredOtherItem is { Length: > 0 }) { continue; }
                if (XeLinkerComponent.MatchesDeconstructRequirement(machineItem, entry))
                {
                    return true;
                }
            }
            return false;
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
            var result = storage.CountItemsMatchingConditionsBatch(gridId, queries, totalStock, excludeAiLocked: true);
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
                    if (Authority.IsMultiplayer)
                    {
                        inv.CreateNetworkEvent();
                    }
                    items[i].Drop(dropper: null, createNetworkEvent: Authority.IsMultiplayer, setTransform: true);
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

        public static float GetDeconstructorProgress(Deconstructor decon)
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
            bool isManagedMachine = termItem != null && !termItem.Removed &&
                (XeLinkerComponent.IsVanillaFabricator(termItem) || XeLinkerComponent.IsVanillaDeconstructor(termItem));
            bool isWireless = termComp?.IsWireless == true;

            if (actor != null)
            {
                if (!XePermissionGuard.IsCharacterInteractionEligible(actor))
                {
                    failResult = XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated");
                    return false;
                }

                if (termItem == null || termItem.Removed || (termComp == null && !isManagedMachine))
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
    }
}
