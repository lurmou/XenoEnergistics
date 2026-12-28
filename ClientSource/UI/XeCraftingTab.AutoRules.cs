#if CLIENT
using System;
using System.Collections.Generic;
using System.Text;
using Barotrauma;
using XenoEnergistics.Automation;
using XenoEnergistics.Core;
using XenoEnergistics.Protocol;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace XenoEnergistics.UI
{
    public sealed partial class XeCraftingTab
    {
        private static string ComputeMachinesStructureSignature(XeNetMachineSummary[] machines)
        {
            if (machines.Length == 0) { return "EMPTY"; }
            var sb = new StringBuilder(machines.Length * 8);
            for (int i = 0; i < machines.Length; i++)
            {
                if (i > 0) { sb.Append(','); }
                sb.Append(machines[i].EntityId);
            }
            return sb.ToString();
        }

        private static string ComputeJobsStructureSignature(List<XeNetJobSummary> jobs)
        {
            if (jobs.Count == 0) { return "EMPTY"; }
            var sb = new StringBuilder(jobs.Count * 14);
            for (int i = 0; i < jobs.Count; i++)
            {
                if (i > 0) { sb.Append(','); }
                sb.Append(jobs[i].JobId)
                  .Append(':').Append(jobs[i].TargetIdentifier.Value)
                  .Append(':').Append(jobs[i].OrderGroupId)
                  .Append(':').Append(jobs[i].IsPrerequisite ? 'P' : 'R')
                  .Append(':').Append(jobs[i].State == XeJobState.WaitingStorage ? 'W' : 'N');
            }
            return sb.ToString();
        }

        private void AddRuleFromCurrentSelection()
        {
            if (mode == CraftingMode.Craft)
            {
                if (selectedRecipeHash == 0 || !XeRecipeCatalog.TryGetSpec(selectedRecipeHash, out var spec)) { return; }
                bool isRecycle = XeCraftingPlanner.IsRecycleOrSelfReferencingRecipe(spec);
                int target = Math.Max(1, orderQuantity);
                XeCommandBus.RequestAutoRuleUpdate(new XeNetAutoRuleUpdateRequest
                {
                    TerminalId = terminalId,
                    Action = XeAutoRuleAction.Upsert,
                    Kind = isRecycle ? XeAutoRuleKind.AutoRefill : XeAutoRuleKind.MaintainStock,
                    TargetIdentifier = spec.TargetIdentifier,
                    RecipeHash = spec.RecipeHash,
                    TargetCount = isRecycle ? 0 : target,
                    TriggerBelow = isRecycle ? 0 : target,
                    Enabled = true
                }, Character.Controlled);
            }
            else if (mode == CraftingMode.Deconstruct)
            {
                if (selectedDeconstructKey.Identifier.IsEmpty) { return; }
                // Safe non-destructive default: pass -1 sentinel so the server locks keep count to its exact safe deconstructable stock.
                XeCommandBus.RequestAutoRuleUpdate(new XeNetAutoRuleUpdateRequest
                {
                    TerminalId = terminalId,
                    Action = XeAutoRuleAction.Upsert,
                    Kind = XeAutoRuleKind.AutoDeconstruct,
                    TargetIdentifier = selectedDeconstructKey.Identifier,
                    RecipeHash = 0,
                    TargetCount = -1,
                    TriggerBelow = -1,
                    Enabled = true
                }, Character.Controlled);
            }
        }

        private void SaveSelectedRuleTarget()
        {
            if (!TryGetSelectedAutoRule(out var rule) || rule.Kind == XeAutoRuleKind.AutoRefill) { return; }
            int minTarget = rule.Kind == XeAutoRuleKind.MaintainStock ? 1 : 0;
            int target = Math.Clamp(orderQuantity, minTarget, 9999);
            XeCommandBus.RequestAutoRuleUpdate(new XeNetAutoRuleUpdateRequest
            {
                TerminalId = terminalId,
                Action = XeAutoRuleAction.Upsert,
                RuleId = rule.RuleId,
                Kind = rule.Kind,
                TargetIdentifier = rule.TargetIdentifier,
                RecipeHash = rule.RecipeHash,
                TargetCount = target,
                TriggerBelow = rule.Kind == XeAutoRuleKind.MaintainStock ? target : 0,
                Enabled = rule.Enabled
            }, Character.Controlled);
        }

        private bool TryGetSelectedAutoRule(out XeNetAutoRuleEntry rule)
        {
            var rules = currentState?.AutoRules;
            if (selectedRuleId > 0 && rules != null)
            {
                for (int i = 0; i < rules.Length; i++)
                {
                    if (rules[i].RuleId == selectedRuleId)
                    {
                        rule = rules[i];
                        return true;
                    }
                }
            }
            rule = default;
            return false;
        }

        private static string FormatAutoRuleKindTag(XeAutoRuleKind kind) => kind switch
        {
            XeAutoRuleKind.MaintainStock => TextManager.Get("xe.craft.badge.stock").Fallback("Stock").Value,
            XeAutoRuleKind.AutoRefill => TextManager.Get("xe.craft.badge.refill").Fallback("Refill").Value,
            _ => TextManager.Get("xe.craft.badge.decon").Fallback("Decon").Value
        };

        private static (string Text, Color Color) FormatAutoRuleStatus(XeAutoRuleStatus status, XeAutoRuleKind kind = XeAutoRuleKind.MaintainStock) => status switch
        {
            XeAutoRuleStatus.Satisfied when kind == XeAutoRuleKind.AutoDeconstruct =>
                (TextManager.Get("xe.craft.autorule.status.standby").Fallback("Standby").Value, GUIStyle.TextColorDim),
            XeAutoRuleStatus.Satisfied => (TextManager.Get("xe.craft.autorule.status.satisfied").Fallback("OK").Value, GUIStyle.Green),
            XeAutoRuleStatus.Active => (TextManager.Get("xe.craft.autorule.status.active").Fallback("Active").Value, Color.Cyan),
            XeAutoRuleStatus.MissingMaterials => (TextManager.Get("xe.craft.autorule.status.missing").Fallback("Missing").Value, GUIStyle.Orange),
            XeAutoRuleStatus.NoMachine => (TextManager.Get("xe.craft.autorule.status.nomachine").Fallback("No Machine").Value, GUIStyle.Red),
            XeAutoRuleStatus.Conflict => (TextManager.Get("xe.craft.autorule.status.conflict").Fallback("Conflict").Value, GUIStyle.Red),
            _ => (TextManager.Get("xe.craft.autorule.status.disabled").Fallback("Disabled").Value, GUIStyle.TextColorDim)
        };

        private static string ComputeAutoRulesSignature(XeNetAutoRuleEntry[]? rules)
        {
            if (rules == null || rules.Length == 0) { return "0"; }
            var sb = new StringBuilder(rules.Length * 24);
            sb.Append(rules.Length);
            for (int i = 0; i < rules.Length; i++)
            {
                var r = rules[i];
                sb.Append(';').Append(r.RuleId).Append(':').Append((int)r.Kind)
                  .Append(':').Append(r.TargetCount).Append(':').Append(r.Enabled)
                  .Append(':').Append(r.CurrentCount).Append(':').Append(r.InFlightCount)
                  .Append(':').Append((int)r.Status);
            }
            return sb.ToString();
        }

        private static string ComputeDeficitSignature(XeNetMissingMaterialSummary[]? deficits)
        {
            if (deficits == null || deficits.Length == 0) { return "0"; }
            var sb = new StringBuilder(deficits.Length * 16);
            sb.Append(deficits.Length);
            for (int i = 0; i < deficits.Length; i++)
            {
                sb.Append(';').Append(deficits[i].Identifier.Value).Append(':').Append(deficits[i].MissingCount);
            }
            return sb.ToString();
        }

        private int GetCurrentUsableForSelection()
        {
            if (mode == CraftingMode.Craft && !selectedTargetId.IsEmpty)
            {
                return stockByIdentifier.TryGetValue(selectedTargetId, out int u) ? u : 0;
            }
            if (mode == CraftingMode.Deconstruct && !selectedDeconstructKey.Identifier.IsEmpty)
            {
                return GetSelectedDeconstructStock();
            }
            if (mode == CraftingMode.AutoRules && TryGetSelectedAutoRule(out var rule))
            {
                return stockByIdentifier.TryGetValue(rule.TargetIdentifier, out int u) ? u : 0;
            }
            return 0;
        }

        private void SubmitCurrentOrder()
        {
            if (mode == CraftingMode.Craft)
            {
                if (selectedRecipeHash == 0) { return; }
                viewModel.PinRecentlyOrdered(selectedTargetId);
                XeCommandBus.RequestCraftOrder(
                    terminalId,
                    selectedRecipeHash,
                    selectedTargetId,
                    Math.Max(1, orderQuantity),
                    autoCraftSubItems: true,
                    Character.Controlled);
            }
            else
            {
                if (selectedDeconstructKey.Identifier.IsEmpty) { return; }
                XeCommandBus.RequestDeconstructOrder(
                    terminalId,
                    selectedDeconstructKey,
                    Math.Max(1, orderQuantity),
                    Character.Controlled);
            }
        }

        private int GetSelectedDeconstructStock()
        {
            viewModel.GetAllEntries(allEntriesBuffer);
            for (int i = 0; i < allEntriesBuffer.Count; i++)
            {
                if (allEntriesBuffer[i].Key == selectedDeconstructKey)
                {
                    return allEntriesBuffer[i].TotalCount;
                }
            }
            return 0;
        }

        private bool HasOnlineDeconstructor()
        {
            if (!currentState.HasValue || currentState.Value.Machines == null) { return false; }
            var machines = currentState.Value.Machines;
            for (int i = 0; i < machines.Length; i++)
            {
                if ((machines[i].Kind == XeMachineKind.VanillaDeconstructor || machines[i].Kind == XeMachineKind.AutoDeconstructor) && machines[i].HasPower)
                {
                    return true;
                }
            }
            return false;
        }

        private static string GetRecipeMachineTag(XeRecipeSpec spec)
        {
            string firstOtherId = string.Empty;
            bool hasMed = false;
            for (int i = 0; i < spec.SuitableFabricators.Count; i++)
            {
                string val = spec.SuitableFabricators[i].Value;
                if (val.Equals("medicalfabricator", StringComparison.OrdinalIgnoreCase))
                {
                    hasMed = true;
                }
                else if (val.Equals("fabricator", StringComparison.OrdinalIgnoreCase))
                {
                    return TextManager.Get("xe.craft.badge.fab").Fallback("Fabricator").Value;
                }
                else if (string.IsNullOrEmpty(firstOtherId) && !string.IsNullOrWhiteSpace(val))
                {
                    firstOtherId = val;
                }
            }

            if (hasMed)
            {
                return TextManager.Get("xe.craft.badge.med").Fallback("Medical").Value;
            }
            if (!string.IsNullOrEmpty(firstOtherId))
            {
                return GetMachineFilterDisplayName(firstOtherId);
            }
            return TextManager.Get("xe.craft.badge.asm").Fallback("Assembler").Value;
        }

        private static bool IsSpecUnlocked(XeRecipeSpec spec)
        {
            if (!spec.RequiresRecipe) { return true; }
            return ItemPrefab.Prefabs.TryGet(spec.TargetIdentifier, out var prefab) &&
                   prefab != null &&
                   VanillaFabricatorAdapter.AnyCrewHasRecipe(Character.Controlled, prefab);
        }

        private string GetRecipeDisplayName(XeRecipeSpec spec, ItemPrefab? prefab)
        {
            if (XeRecipeCatalog.TryGetVanillaRecipe(spec.RecipeHash, out var vanilla) &&
                !string.IsNullOrWhiteSpace(vanilla.DisplayName?.Value))
            {
                return vanilla.DisplayName.Value;
            }
            if (!string.IsNullOrWhiteSpace(spec.DisplayName))
            {
                return spec.DisplayName;
            }
            return viewModel.GetLocalizedName(spec.TargetIdentifier, prefab);
        }

        private int GetDisplayedIngredientCount(XeRecipeIngredient ing)
        {
            bool useCond = ing.HasConditionConstraint && (!ing.IsDefaultFullCondition || conditionStock.Count > 0);
            int Lookup(Identifier id)
            {
                if (id.IsEmpty) { return 0; }
                if (useCond)
                {
                    return conditionStock.TryGetValue((id, ing.MinCondPermille, ing.MaxCondPermille), out int c) ? c : 0;
                }
                if (ing.MinCondition > 0.0001f)
                {
                    return stockByIdentifier.TryGetValue(id, out int u) ? u : 0;
                }
                return totalStockByIdentifier.TryGetValue(id, out int t) ? t : 0;
            }

            int have = 0;
            if (!ing.DefaultItem.IsEmpty)
            {
                have += Lookup(ing.DefaultItem);
            }
            for (int a = 0; a < ing.AcceptedIdentifiers.Count; a++)
            {
                var alt = ing.AcceptedIdentifiers[a];
                if (alt.IsEmpty || alt == ing.DefaultItem) { continue; }
                have += Lookup(alt);
            }
            return have;
        }

        private static string FormatIngredientConditionHint(XeRecipeIngredient ing)
        {
            if (!ing.HasConditionConstraint || (ing.MinCondition >= 0.9999f && ing.MaxCondition >= 0.9999f))
            {
                return string.Empty;
            }

            float minPct = MathF.Round(Math.Clamp(ing.MinCondition, 0f, 1f) * 100f);
            float maxPct = MathF.Round(Math.Clamp(ing.MaxCondition, 0f, 1f) * 100f);

            if (ing.MinCondition <= 0.0001f && ing.MaxCondition <= 0.0001f)
            {
                return " (0%)";
            }
            if (ing.MinCondition <= 0.0001f && ing.MaxCondition < 0.9999f)
            {
                return $" (\u2264{maxPct:0}%)";
            }
            if (ing.MinCondition > 0.0001f && ing.MaxCondition >= 0.9999f)
            {
                return $" (\u2265{minPct:0}%)";
            }
            return $" ({minPct:0}%-{maxPct:0}%)";
        }

        private void UpdateConditionStock(XeNetConditionStockEntry[]? entries)
        {
            int incomingCount = 0;
            if (entries != null)
            {
                for (int i = 0; i < entries.Length; i++)
                {
                    if (!entries[i].Identifier.IsEmpty && entries[i].Count > 0)
                    {
                        incomingCount++;
                    }
                }
            }

            bool same = incomingCount == conditionStock.Count;
            if (same && entries != null)
            {
                for (int i = 0; i < entries.Length; i++)
                {
                    var e = entries[i];
                    if (e.Identifier.IsEmpty || e.Count <= 0) { continue; }
                    if (!conditionStock.TryGetValue((e.Identifier, e.MinCondPermille, e.MaxCondPermille), out int cur) || cur != e.Count)
                    {
                        same = false;
                        break;
                    }
                }
            }

            if (same) { return; }

            conditionStock.Clear();
            if (entries != null)
            {
                for (int i = 0; i < entries.Length; i++)
                {
                    var e = entries[i];
                    if (!e.Identifier.IsEmpty && e.Count > 0)
                    {
                        conditionStock[(e.Identifier, e.MinCondPermille, e.MaxCondPermille)] = e.Count;
                    }
                }
            }
            conditionStockVersion++;
        }

        private string ComputeCatalogSignature()
        {
            var sb = new StringBuilder(96);
            sb.Append((int)mode).Append('|')
              .Append(craftableOnly).Append('|')
              .Append(categoryFilter.HasValue ? categoryFilter.Value.ToString() : "ALL").Append('|')
              .Append(favoritesOnlyFilter).Append('|')
              .Append(machineFilterId).Append('|')
              .Append((int)craftSortMode).Append('|')
              .Append((int)deconSortMode).Append('|')
              .Append(searchQuery).Append('|')
              .Append(lastCatalogViewVersion).Append('|')
              .Append(conditionStockVersion).Append('|');
            catalogCollapsed.AppendSignature(sb);

            foreach (var id in supportedMachineIds)
            {
                sb.Append(id.Value).Append(',');
            }
            if (mode == CraftingMode.AutoRules)
            {
                sb.Append('|').Append(ComputeAutoRulesSignature(currentState?.AutoRules));
            }
            return sb.ToString();
        }

        private static string ComputeMachinesSignature(XeNetMachineSummary[] machines)
        {
            var sb = new StringBuilder(128);
            sb.Append(machines.Length);
            for (int i = 0; i < machines.Length; i++)
            {
                var m = machines[i];
                int pct = Math.Clamp((int)MathF.Round(m.Progress * 100f), 0, 100);
                sb.Append(';').Append(m.EntityId).Append(':').Append((int)m.Kind)
                  .Append(':').Append(m.HasPower).Append(':').Append(m.IsBusy)
                  .Append(':').Append(m.ActiveJobId).Append(':').Append(pct)
                  .Append(':').Append(m.ActiveTargetId.Value);
            }
            return sb.ToString();
        }

        private static string ComputeJobsSignature(IReadOnlyList<XeNetJobSummary> jobs)
        {
            var sb = new StringBuilder(128);
            sb.Append(jobs.Count);
            for (int i = 0; i < jobs.Count; i++)
            {
                var j = jobs[i];
                int pct = Math.Clamp((int)MathF.Round(j.Progress * 100f), 0, 100);
                sb.Append(';').Append(j.JobId).Append(':').Append((int)j.State)
                  .Append(':').Append(j.AssignedMachineId)
                  .Append(':').Append(j.CompletedCycles).Append('/').Append(j.TotalCycles)
                  .Append(':').Append(j.ActiveWorkerCount)
                  .Append(':').Append(pct).Append(':').Append(j.StatusKey)
                  .Append(':').Append(j.OrderGroupId).Append(':').Append(j.IsPrerequisite ? 'P' : 'R')
                  .Append(':').Append((int)MathF.Ceiling(j.EstimatedRemainingSeconds));
            }
            return sb.ToString();
        }
    }
}
#endif
