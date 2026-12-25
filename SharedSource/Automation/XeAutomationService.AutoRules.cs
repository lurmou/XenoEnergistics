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

                    int targetCount;
                    if (req.Kind == XeAutoRuleKind.AutoDeconstruct && req.TargetCount < 0)
                    {
                        targetCount = XeServices.Storage != null
                            ? GetSafeDeconstructableAllQualities(XeServices.Storage, grid!.GridId, req.TargetIdentifier, out _, out _)
                            : 0;
                    }
                    else
                    {
                        int minTarget = req.Kind == XeAutoRuleKind.MaintainStock ? 1 : 0;
                        targetCount = Math.Clamp(req.TargetCount, minTarget, 9999);
                    }
                    int triggerBelow = req.Kind == XeAutoRuleKind.MaintainStock
                        ? Math.Clamp(req.TriggerBelow <= 0 ? targetCount : req.TriggerBelow, 1, targetCount)
                        : 0;

                    if (req.Kind == XeAutoRuleKind.AutoDeconstruct)
                    {
                        if (!ItemPrefab.Prefabs.TryGet(req.TargetIdentifier, out var deconPrefab) ||
                            deconPrefab == null ||
                            !deconPrefab.AllowDeconstruct ||
                            deconPrefab.DeconstructItems.IsEmpty ||
                            !HasCompatibleDeconstructEntry(grid!, deconPrefab))
                        {
                            return XeCommandResult.Fail(XeResultCode.NotDeconstructable, "xe.result.notdeconstructable");
                        }
                    }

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
                var usableStock = storage.GetUsableItemCountsByIdentifier(grid.GridId, excludeAiLocked: true);
                var totalStock = storage.GetTotalItemCountsByIdentifier(grid.GridId, excludeAiLocked: true);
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
                        var spec = PickMaintainStockSpec(rule.TargetIdentifier, rule.RecipeHash, supportedTypes, IsUnlocked);
                        int currentStockForMaintain = (spec != null && spec.OutCondition < 0.2f)
                            ? (totalStock.TryGetValue(rule.TargetIdentifier, out int totM) ? totM : 0)
                            : (usableStock.TryGetValue(rule.TargetIdentifier, out int u) ? u : 0);
                        int needed = XeAutoRuleCodec.ComputeMaintainStockOrderCount(currentStockForMaintain, inFlight, rule.TargetCount, rule.TriggerBelow);
                        if (needed <= 0)
                        {
                            _autoRuleBackoff.Remove(evalKey);
                            _autoRuleEval[evalKey] = (inFlight > 0 ? XeAutoRuleStatus.Active : XeAutoRuleStatus.Satisfied, new List<XeMissingMaterial>(0));
                            continue;
                        }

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
                        int emptyCount = storage.CountItemsMatchingCondition(grid.GridId, rule.TargetIdentifier, minCond, maxCond, excludeAiLocked: true);
                        int needed = XeAutoRuleCodec.ComputeAutoRefillOrderCount(emptyCount, inFlight);
                        if (needed <= 0)
                        {
                            _autoRuleBackoff.Remove(evalKey);
                            _autoRuleEval[evalKey] = (inFlight > 0 ? XeAutoRuleStatus.Active : XeAutoRuleStatus.Satisfied, new List<XeMissingMaterial>(0));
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

                        if (!hasPoweredDecon ||
                            !ItemPrefab.Prefabs.TryGet(rule.TargetIdentifier, out var ruleDeconPrefab) ||
                            ruleDeconPrefab == null ||
                            !HasCompatibleDeconstructEntry(grid, ruleDeconPrefab))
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
                        if ((autoRefillThresholdPct < 20 && agg.DegradedCount <= 0) || agg.Key.Identifier.IsEmpty) { continue; }
                        var id = agg.Key.Identifier;
                        if (!scannedIds.Add(id)) { continue; }
                        if (explicitAutoRefillTargets.Contains(id) || explicitAutoDeconTargets.Contains(id)) { continue; }

                        var spec = PickAutoRefillSpec(id, 0);
                        if (spec == null || !XeCraftingPlanner.IsRecipeSupported(spec, supportedTypes) || !IsUnlocked(spec)) { continue; }

                        GetEmptyRangeForRefillSpec(spec, id, autoRefillThresholdPct, out float minCond, out float maxCond);
                        int emptyCount = storage.CountItemsMatchingCondition(grid.GridId, id, minCond, maxCond, excludeAiLocked: true);
                        int inFlight = GetInFlightRecycleCraftCycles(grid.GridId, id);
                        int needed = XeAutoRuleCodec.ComputeAutoRefillOrderCount(emptyCount, inFlight);
                        if (needed <= 0)
                        {
                            _dynamicAutoBackoff.Remove((grid.GridId, id, 1));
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

                        var spec = PickMaintainStockSpec(id, 0, supportedTypes, IsUnlocked);
                        int stockInGrid = (spec != null && spec.OutCondition < 0.2f)
                            ? (totalStock.TryGetValue(id, out int totB) ? totB : 0)
                            : (usableStock.TryGetValue(id, out int u) ? u : 0);
                        int inFlight = GetInFlightCraftOutputForTarget(grid.GridId, id);
                        int toCraft = containerNeed - stockInGrid - inFlight;
                        if (toCraft <= 0)
                        {
                            _dynamicAutoBackoff.Remove((grid.GridId, id, 2));
                            continue;
                        }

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
                        current = storage.CountItemsMatchingCondition(grid.GridId, r.TargetIdentifier, minCond, maxCond, excludeAiLocked: true);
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
                int outPerCycle = Math.Max(1, js.OutputAmount);
                sum += remCycles * outPerCycle;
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
                        sum += remCycles * Math.Max(1, js.OutputAmount);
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
                    XeLinkerComponent.IsVanillaDeconstructor(deconItem) &&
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
                maxCond = Math.Min(Math.Clamp(recipeMaxCond, 0f, 1f), userMax);
                // When userMax < recipeMinCond, keep minCond > maxCond so callers treat the range as empty (0 matches).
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
                    if (ing.MaxCondition < 0.9999f && IngredientMatchesTarget(ing, targetId))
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
