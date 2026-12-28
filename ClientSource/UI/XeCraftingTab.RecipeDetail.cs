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
        private bool OnCatalogRowSelected(GUIComponent comp, object userData)
        {
            if (userData is XeRecipeSpec spec)
            {
                selectedRecipeHash = spec.RecipeHash;
                selectedTargetId = spec.TargetIdentifier;
                orderQuantity = Math.Max(1, spec.OutputAmount);
                SyncQtyInputBoxText();
                RefreshDetail(force: false);
                return true;
            }

            if (userData is XeItemKey key)
            {
                selectedDeconstructKey = key;
                orderQuantity = 1;
                SyncQtyInputBoxText();
                RefreshDetail(force: false);
                return true;
            }

            if (userData is XeNetAutoRuleEntry rule)
            {
                selectedRuleId = rule.RuleId;
                orderQuantity = rule.Kind == XeAutoRuleKind.AutoDeconstruct
                    ? Math.Max(0, rule.TargetCount)
                    : Math.Max(1, rule.TargetCount);
                SyncQtyInputBoxText();
                RefreshDetail(force: false);
                return true;
            }

            return false;
        }

        private void UpdateInspectorLayoutVisibility(bool showQty, bool showActions)
        {
            // Toggle children inside fixed-height hosts so parent Stretch layout never recalculates or jitters.
            if (qtyRow != null) qtyRow.Visible = showQty;
            if (orderActionRow != null) orderActionRow.Visible = showActions && mode != CraftingMode.AutoRules;
            if (ruleActionRow != null) ruleActionRow.Visible = showActions && mode == CraftingMode.AutoRules;
        }

        private void RefreshDetail(bool force)
        {
            if (detailListBox == null || selectedTitleLabel == null) { return; }

            bool autoRefillEnabled = currentState?.AutoRefillEmptyEnabled ?? true;
            int autoRefillThresholdPct = currentState?.AutoRefillThresholdPct ?? 99;
            int detailContentW = Math.Max(180, detailListBox.Content.Rect.Width - 2);
            Identifier activeFavId = GetSelectedFavoriteIdentifier();
            bool activeIsFav = !activeFavId.IsEmpty && viewModel.IsItemFavorited(activeFavId);
            string sig = $"{(int)mode}:{selectedRecipeHash}:{selectedDeconstructKey.Identifier}:{selectedDeconstructKey.Quality}:{selectedDeconstructKey.NormalizedVariantKey}:{selectedRuleId}:{orderQuantity}:{lastCatalogViewVersion}:{conditionStockVersion}:{supportedMachineIds.Count}:{autoRefillEnabled}:{autoRefillThresholdPct}:{detailContentW}:{activeIsFav}:{recipeNavHistory.Count}:{ComputeAutoRulesSignature(currentState?.AutoRules)}:{ComputeDeficitSignature(currentState?.DeficitSummary)}";
            if (!force && string.Equals(sig, lastDetailSig, StringComparison.Ordinal))
            {
                return;
            }
            lastDetailSig = sig;

            var desiredRows = new List<DetailRowSpec>(14);
            ItemPrefab? headerPrefab = null;
            string metaText = string.Empty;
            LocalizedString metaTooltip = string.Empty;
            Color metaColor = XeUiPalette.TextSlateCyan;
            string baseCraftBtnText = TextManager.Get("xe.craft.queuecraft").Fallback("Queue Craft").Value;
            string baseDeconBtnText = TextManager.Get("xe.craft.queuedeconstruct").Fallback("Queue Deconstruct").Value;

            if (mode == CraftingMode.Craft)
            {
                UpdateInspectorLayoutVisibility(showQty: true, showActions: true);
                if (selectedRecipeHash == 0 || !XeRecipeCatalog.TryGetSpec(selectedRecipeHash, out var spec))
                {
                    selectedTitleLabel.Text = "\u2014";
                    if (queueOrderLabel != null) { queueOrderLabel.Text = baseCraftBtnText; }
                    if (queueOrderBtn != null)
                    {
                        queueOrderBtn.ToolTip = string.Empty;
                        queueOrderBtn.Enabled = false;
                    }
                    if (addAutoRuleBtn != null) addAutoRuleBtn.Enabled = false;
                }
                else
                {
                    ItemPrefab.Prefabs.TryGet(spec.TargetIdentifier, out headerPrefab);
                    XeRecipeCatalog.TryGetVanillaRecipe(spec.RecipeHash, out var vanillaRecipe);
                    string itemName = GetRecipeDisplayName(spec, headerPrefab);
                    int cycles = (int)Math.Ceiling((double)Math.Max(1, orderQuantity) / spec.OutputAmount);
                    int produced = cycles * spec.OutputAmount;
                    int curStock = totalStockByIdentifier.TryGetValue(spec.TargetIdentifier, out int ts) ? ts : 0;
                    bool isUnlocked = IsSpecUnlocked(spec);
                    string perCyclePart = spec.OutputAmount > 1
                        ? "  " + TextManager.GetWithVariable("xe.craft.percycle", "%1", spec.OutputAmount.ToString()).Fallback($"x{spec.OutputAmount}/cycle").Value
                        : string.Empty;
                    var plan = XeCraftingPlanner.PlanCraft(
                        spec,
                        orderQuantity,
                        XeRecipeCatalog.GetSpecsByTarget(),
                        totalStockByIdentifier,
                        supportedMachineIds,
                        isRecipeUnlocked: IsSpecUnlocked,
                        usableOnlyStock: stockByIdentifier,
                        conditionStock: conditionStock);

                    float totalEstSec = 0f;
                    for (int s = 0; s < plan.Steps.Count; s++)
                    {
                        var st = plan.Steps[s];
                        float reqT = XeRecipeCatalog.TryGetSpec(st.RecipeHash, out var stSpec) ? stSpec.RequiredTime : spec.RequiredTime;
                        totalEstSec += Math.Max(0.5f, reqT) * Math.Max(1, st.CraftCycles);
                    }
                    if (totalEstSec <= 0f)
                    {
                        totalEstSec = Math.Max(0.5f, spec.RequiredTime) * Math.Max(1, cycles);
                    }
                    string estTimeText = TextManager.GetWithVariable("xe.craft.esttime", "%1", $"{MathF.Ceiling(totalEstSec):0}")
                        .Fallback($"~{MathF.Ceiling(totalEstSec):0}s").Value;
                    string stockText = TextManager.GetWithVariable("xe.craft.meta.stock", "%1", curStock.ToString())
                        .Fallback($"Stock: {curStock}").Value;
                    string fixedQualText = TextManager.Get("xe.craft.meta.fixedquality").Fallback("Normal Quality").Value;

                    selectedTitleLabel.Text = spec.OutputAmount > 1 ? $"{itemName} (\u00d7{produced})" : (produced > 1 ? $"{itemName} (\u00d7{produced})" : itemName);
                    metaText = $"{GetRecipeMachineTag(spec)}   {estTimeText}{perCyclePart}   {stockText}";
                    metaTooltip = $"{TextManager.GetWithVariable("xe.craft.meta.cycletime", "%1", $"{spec.RequiredTime:0.#}").Fallback($"{spec.RequiredTime:0.#}s").Value}\n‖color:#9fb6c0‖{fixedQualText}‖color:end‖\n{TextManager.Get("xe.craft.qualitynote.tip").Value}";
                    metaColor = isUnlocked ? XeUiPalette.TextSlateCyan : GUIStyle.Orange;

                    bool hasMachine = XeCraftingPlanner.IsRecipeSupported(spec, supportedMachineIds);
                    if (queueOrderLabel != null) { queueOrderLabel.Text = $"{baseCraftBtnText} (\u00d7{produced})"; }
                    if (queueOrderBtn != null)
                    {
                        queueOrderBtn.Enabled = isUnlocked && plan.CanCraft && hasMachine;
                        if (!isUnlocked)
                        {
                            queueOrderBtn.ToolTip = TextManager.Get("fabricatorrequiresrecipe").Fallback("Requires recipe");
                        }
                        else if (!hasMachine)
                        {
                            queueOrderBtn.ToolTip = TextManager.Get("xe.result.nocompatiblemachine").Fallback("No compatible machine online");
                        }
                        else if (!plan.CanCraft)
                        {
                            queueOrderBtn.ToolTip = TextManager.Get("xe.result.missingingredients").Fallback("Missing required crafting materials");
                        }
                        else
                        {
                            queueOrderBtn.ToolTip = string.Empty;
                        }
                    }
                    if (addAutoRuleBtn != null) addAutoRuleBtn.Enabled = isUnlocked;

                    if (headerPrefab != null && !string.IsNullOrWhiteSpace(headerPrefab.Description?.Value))
                    {
                        desiredRows.Add(new DetailRowSpec(
                            DetailRowKind.DescriptionBlock,
                            Identifier.Empty,
                            headerPrefab.Description.Value.Trim(),
                            GUIStyle.TextColorNormal));
                    }

                    if (vanillaRecipe != null && vanillaRecipe.RequiredSkills.Length > 0)
                    {
                        var skillSb = new StringBuilder(64);
                        for (int k = 0; k < vanillaRecipe.RequiredSkills.Length; k++)
                        {
                            if (k > 0) { skillSb.Append("  "); }
                            var sk = vanillaRecipe.RequiredSkills[k];
                            string skName = TextManager.Get("SkillName." + sk.Identifier).Fallback(sk.Identifier.Value).Value;
                            skillSb.Append(skName).Append(' ').Append(Math.Round(sk.Level));
                        }
                        string skLine = TextManager.GetWithVariable("xe.craft.meta.skills", "%1", skillSb.ToString())
                            .Fallback($"Skills (ref): {skillSb}").Value;
                        desiredRows.Add(new DetailRowSpec(
                            DetailRowKind.TextLine,
                            Identifier.Empty,
                            skLine,
                            XeUiPalette.TextSlateCyan));
                    }

                    if (!isUnlocked)
                    {
                        desiredRows.Add(new DetailRowSpec(
                            DetailRowKind.TextLine,
                            Identifier.Empty,
                            TextManager.Get("fabricatorrequiresrecipe").Fallback("Requires recipe"),
                            GUIStyle.Red));
                    }

                    desiredRows.Add(new DetailRowSpec(
                        DetailRowKind.SectionHeader,
                        Identifier.Empty,
                        TextManager.Get("xe.craft.ingredients").Fallback("Required Ingredients (Stock / Needed):"),
                        XeUiPalette.TextCyan));
                    for (int i = 0; i < spec.Ingredients.Count; i++)
                    {
                        var ing = spec.Ingredients[i];
                        int need = ing.Amount * cycles;
                        int have = GetDisplayedIngredientCount(ing);
                        string ingName = viewModel.GetLocalizedName(ing.DefaultItem);
                        string condHint = FormatIngredientConditionHint(ing);
                        string leftLabel = string.IsNullOrEmpty(condHint) ? ingName : $"{ingName} {condHint.TrimStart()}";
                        bool enough = have >= need;
                        bool canJump = HasCraftableRecipeForItem(ing.DefaultItem) && ing.DefaultItem != spec.TargetIdentifier;
                        desiredRows.Add(new DetailRowSpec(
                            DetailRowKind.ItemCard,
                            ing.DefaultItem,
                            leftLabel,
                            enough ? GUIStyle.TextColorBright : GUIStyle.TextColorNormal,
                            $"{have} / {need}",
                            enough ? GUIStyle.Green : GUIStyle.Orange,
                            jumpToRecipe: canJump));
                    }

                    if (plan.Steps.Count > 1)
                    {
                        desiredRows.Add(new DetailRowSpec(
                            DetailRowKind.SectionHeader,
                            Identifier.Empty,
                            TextManager.Get("xe.craft.substeps").Fallback("Auto Sub-Crafting Steps:"),
                            Color.Cyan));
                        var mergedStepOrder = new List<Identifier>(plan.Steps.Count - 1);
                        var mergedStepQty = new Dictionary<Identifier, int>(plan.Steps.Count - 1);
                        for (int i = 0; i < plan.Steps.Count - 1; i++)
                        {
                            var st = plan.Steps[i];
                            if (mergedStepQty.TryGetValue(st.TargetIdentifier, out int prevQty))
                            {
                                mergedStepQty[st.TargetIdentifier] = prevQty + st.TotalOutputAmount;
                            }
                            else
                            {
                                mergedStepOrder.Add(st.TargetIdentifier);
                                mergedStepQty[st.TargetIdentifier] = st.TotalOutputAmount;
                            }
                        }
                        for (int i = 0; i < mergedStepOrder.Count; i++)
                        {
                            var stepId = mergedStepOrder[i];
                            desiredRows.Add(new DetailRowSpec(
                                DetailRowKind.ItemCard,
                                stepId,
                                viewModel.GetLocalizedName(stepId),
                                Color.LightCyan,
                                $"\u00d7{mergedStepQty[stepId]}",
                                Color.Cyan,
                                jumpToRecipe: true));
                        }

                        // Total base materials required across the entire recursive sub-crafting tree
                        var baseTotals = new Dictionary<Identifier, int>();
                        var baseMissing = new Dictionary<Identifier, int>();
                        foreach (var kvp in plan.ConsumedStock)
                        {
                            if (kvp.Value <= 0) { continue; }
                            baseTotals.TryGetValue(kvp.Key, out int prev);
                            baseTotals[kvp.Key] = prev + kvp.Value;
                        }
                        for (int i = 0; i < plan.Missing.Count; i++)
                        {
                            var m = plan.Missing[i];
                            if (m.MissingCount <= 0) { continue; }
                            baseTotals.TryGetValue(m.Identifier, out int prev);
                            baseTotals[m.Identifier] = prev + m.MissingCount;
                            baseMissing.TryGetValue(m.Identifier, out int prevMiss);
                            baseMissing[m.Identifier] = prevMiss + m.MissingCount;
                        }

                        if (baseTotals.Count > 0)
                        {
                            desiredRows.Add(new DetailRowSpec(
                                DetailRowKind.SectionHeader,
                                Identifier.Empty,
                                TextManager.Get("xe.craft.basematerials").Fallback("Base Raw Materials Total (Stock / Needed):"),
                                XeUiPalette.WithAlpha(XeUiPalette.StatusGreenSoft, 255)));
                            var sortedBase = new List<Identifier>(baseTotals.Keys);
                            sortedBase.Sort((a, b) => string.Compare(viewModel.GetLocalizedName(a), viewModel.GetLocalizedName(b), StringComparison.OrdinalIgnoreCase));
                            for (int i = 0; i < sortedBase.Count; i++)
                            {
                                var baseId = sortedBase[i];
                                int need = baseTotals[baseId];
                                bool lacksAny = baseMissing.TryGetValue(baseId, out int miss) && miss > 0;
                                int have = lacksAny
                                    ? Math.Max(0, need - miss)
                                    : (totalStockByIdentifier.TryGetValue(baseId, out int s) ? s : 0);
                                desiredRows.Add(new DetailRowSpec(
                                    DetailRowKind.ItemCard,
                                    baseId,
                                    viewModel.GetLocalizedName(baseId),
                                    lacksAny ? GUIStyle.TextColorNormal : GUIStyle.TextColorBright,
                                    $"{have} / {need}",
                                    lacksAny ? GUIStyle.Red : GUIStyle.Green,
                                    jumpToRecipe: HasCraftableRecipeForItem(baseId) && baseId != spec.TargetIdentifier));
                            }
                        }
                    }

                    if (!hasMachine)
                    {
                        desiredRows.Add(new DetailRowSpec(
                            DetailRowKind.TextLine,
                            Identifier.Empty,
                            TextManager.Get("xe.result.nocompatiblemachine").Fallback("No compatible machine online"),
                            GUIStyle.Red));
                    }
                    else if (plan.Missing.Count > 0 && plan.Steps.Count <= 1)
                    {
                        desiredRows.Add(new DetailRowSpec(
                            DetailRowKind.SectionHeader,
                            Identifier.Empty,
                            TextManager.Get("xe.craft.missing").Fallback("Missing Base Materials:"),
                            GUIStyle.Red));
                        for (int i = 0; i < plan.Missing.Count; i++)
                        {
                            var m = plan.Missing[i];
                            desiredRows.Add(new DetailRowSpec(
                                DetailRowKind.ItemCard,
                                m.Identifier,
                                viewModel.GetLocalizedName(m.Identifier),
                                GUIStyle.TextColorNormal,
                                $"\u00d7{m.MissingCount}",
                                GUIStyle.Red));
                        }
                    }
                    else if (plan.Missing.Count == 0 &&
                             Authority.IsServerAuthority &&
                             headerPrefab != null &&
                             currentState.HasValue &&
                             currentState.Value.GridId != 0 &&
                             XeServices.Storage != null &&
                             !XeServices.Storage.CanGridPotentiallyStorePrefab(currentState.Value.GridId, headerPrefab))
                    {
                        desiredRows.Add(new DetailRowSpec(
                            DetailRowKind.TextLine,
                            Identifier.Empty,
                            TextManager.Get("xe.craft.autoeject.hint").Fallback("No matching network storage for output; finished item will auto-eject beside terminal."),
                            Color.LightCyan));
                    }
                }
            }
            else if (mode == CraftingMode.Deconstruct)
            {
                UpdateInspectorLayoutVisibility(showQty: true, showActions: true);
                if (selectedDeconstructKey.Identifier.IsEmpty ||
                    !ItemPrefab.Prefabs.TryGet(selectedDeconstructKey.Identifier, out var prefab) ||
                    prefab == null)
                {
                    selectedTitleLabel.Text = "\u2014";
                    if (queueOrderLabel != null) { queueOrderLabel.Text = baseDeconBtnText; }
                    if (queueOrderBtn != null)
                    {
                        queueOrderBtn.ToolTip = string.Empty;
                        queueOrderBtn.Enabled = false;
                    }
                    if (addAutoRuleBtn != null) addAutoRuleBtn.Enabled = false;
                }
                else
                {
                    headerPrefab = prefab;
                    int stockCount = GetSelectedDeconstructStock();
                    int deconBatch = Math.Clamp(orderQuantity, 1, Math.Max(1, stockCount));
                    string itemName = viewModel.GetLocalizedName(selectedDeconstructKey.Identifier, prefab);
                    string qSuffix = selectedDeconstructKey.Quality > 0 ? $" Q{selectedDeconstructKey.Quality}" : string.Empty;
                    string vSuffix = selectedDeconstructKey.HasVariant ? " *" : string.Empty;
                    selectedTitleLabel.Text = $"{itemName}{qSuffix}{vSuffix}";

                    string deconTag = TextManager.Get("xe.machine.deconstructor").Fallback("Deconstructor").Value;
                    string dTime = TextManager.GetWithVariable("xe.craft.meta.decontime", "%1", $"{prefab.DeconstructTime:0.#}")
                        .Fallback($"{prefab.DeconstructTime:0.#}s").Value;
                    string stockText = TextManager.GetWithVariable("xe.craft.meta.stock", "%1", stockCount.ToString())
                        .Fallback($"Stock: {stockCount}").Value;
                    metaText = $"{deconTag}   {dTime}   {stockText}";

                    bool hasDecon = HasOnlineDeconstructor();
                    if (queueOrderLabel != null) { queueOrderLabel.Text = $"{baseDeconBtnText} (\u00d7{deconBatch})"; }
                    if (queueOrderBtn != null)
                    {
                        queueOrderBtn.Enabled = hasDecon && stockCount > 0;
                        queueOrderBtn.ToolTip = hasDecon ? string.Empty : TextManager.Get("xe.result.nocompatiblemachine").Fallback("No deconstructor online");
                    }
                    if (addAutoRuleBtn != null) addAutoRuleBtn.Enabled = true;

                    if (!string.IsNullOrWhiteSpace(prefab.Description?.Value))
                    {
                        desiredRows.Add(new DetailRowSpec(
                            DetailRowKind.DescriptionBlock,
                            Identifier.Empty,
                            prefab.Description.Value.Trim(),
                            GUIStyle.TextColorNormal));
                    }

                    desiredRows.Add(new DetailRowSpec(
                        DetailRowKind.SectionHeader,
                        Identifier.Empty,
                        TextManager.Get("xe.craft.outputs").Fallback("Deconstruction Outputs:"),
                        XeUiPalette.TextCyan));
                    var mergedOutOrder = new List<Identifier>();
                    var mergedOutQty = new Dictionary<Identifier, int>();
                    foreach (var outItem in prefab.DeconstructItems)
                    {
                        int addOut = outItem.Amount * deconBatch;
                        if (mergedOutQty.TryGetValue(outItem.ItemIdentifier, out int prevOut))
                        {
                            mergedOutQty[outItem.ItemIdentifier] = prevOut + addOut;
                        }
                        else
                        {
                            mergedOutOrder.Add(outItem.ItemIdentifier);
                            mergedOutQty[outItem.ItemIdentifier] = addOut;
                        }
                    }
                    for (int i = 0; i < mergedOutOrder.Count; i++)
                    {
                        var outId = mergedOutOrder[i];
                        desiredRows.Add(new DetailRowSpec(
                            DetailRowKind.ItemCard,
                            outId,
                            viewModel.GetLocalizedName(outId),
                            GUIStyle.TextColorBright,
                            $"\u00d7{mergedOutQty[outId]}",
                            Color.LightCyan,
                            jumpToRecipe: HasCraftableRecipeForItem(outId)));
                    }

                    if (!hasDecon)
                    {
                        desiredRows.Add(new DetailRowSpec(
                            DetailRowKind.TextLine,
                            Identifier.Empty,
                            TextManager.Get("xe.result.nocompatiblemachine").Fallback("No deconstructor online"),
                            GUIStyle.Red));
                    }
                }
            }
            else
            {
                bool hasRule = TryGetSelectedAutoRule(out var selectedRule);
                UpdateInspectorLayoutVisibility(
                    showQty: hasRule && selectedRule.Kind != XeAutoRuleKind.AutoRefill,
                    showActions: hasRule);

                if (saveRuleBtn != null) saveRuleBtn.Enabled = hasRule && selectedRule.Kind != XeAutoRuleKind.AutoRefill;
                if (toggleRuleBtn != null)
                {
                    toggleRuleBtn.Enabled = hasRule;
                    if (hasRule)
                    {
                        toggleRuleBtn.Text = selectedRule.Enabled
                            ? TextManager.Get("xe.craft.autorule.disable").Fallback("Disable")
                            : TextManager.Get("xe.craft.autorule.enable").Fallback("Enable");
                    }
                }
                if (deleteRuleBtn != null) deleteRuleBtn.Enabled = hasRule;

                var deficits = currentState?.DeficitSummary ?? Array.Empty<XeNetMissingMaterialSummary>();
                string dimHex = XMLExtensions.ToStringHex(GUIStyle.TextColorDim);
                string brightHex = XMLExtensions.ToStringHex(GUIStyle.TextColorBright);
                string cyanHex = XMLExtensions.ToStringHex(Color.LightCyan);
                if (!hasRule)
                {
                    selectedTitleLabel.Text = TextManager.Get("xe.craft.autorule.title").Fallback("Auto-Maintenance Overview");
                    int ruleCount = currentState?.AutoRules?.Length ?? 0;
                    metaText = TextManager.GetWithVariable("xe.craft.autorule.countsummary", "%1", ruleCount.ToString())
                        .Fallback($"Active custom rules: {ruleCount}").Value;
                    string refillState = autoRefillEnabled
                        ? TextManager.Get("xe.state.on").Fallback("ON").Value
                        : TextManager.Get("xe.state.off").Fallback("OFF").Value;
                    Color refillClr = autoRefillEnabled ? GUIStyle.Green : GUIStyle.TextColorDim;
                    string refillHex = XMLExtensions.ToStringHex(refillClr);
                    desiredRows.Add(new DetailRowSpec(
                        DetailRowKind.TextLine,
                        Identifier.Empty,
                        $"‖color:{dimHex}‖{TextManager.Get("xe.craft.autorefillglobal").Fallback("Auto-Refill Consumables").Value} (\u2264{autoRefillThresholdPct}%):‖color:end‖ ‖color:{refillHex}‖{refillState}‖color:end‖",
                        refillClr));

                    if (deficits.Length > 0)
                    {
                        desiredRows.Add(new DetailRowSpec(
                            DetailRowKind.SectionHeader,
                            Identifier.Empty,
                            TextManager.Get("xe.craft.deficitheader").Fallback("Outpost Shopping Deficit Summary:"),
                            GUIStyle.Orange));
                        for (int i = 0; i < deficits.Length; i++)
                        {
                            var d = deficits[i];
                            desiredRows.Add(new DetailRowSpec(
                                DetailRowKind.ItemCard,
                                d.Identifier,
                                viewModel.GetLocalizedName(d.Identifier),
                                GUIStyle.TextColorBright,
                                $"\u00d7{d.MissingCount}",
                                GUIStyle.Yellow));
                        }
                    }
                    else
                    {
                        desiredRows.Add(new DetailRowSpec(
                            DetailRowKind.TextLine,
                            Identifier.Empty,
                            TextManager.Get("xe.craft.nodeficit").Fallback("All active rules have sufficient base materials"),
                            GUIStyle.Green));
                    }
                }
                else
                {
                    ItemPrefab.Prefabs.TryGet(selectedRule.TargetIdentifier, out var rPrefab);
                    headerPrefab = rPrefab;
                    string itemName = viewModel.GetLocalizedName(selectedRule.TargetIdentifier, rPrefab);
                    string kindTag = FormatAutoRuleKindTag(selectedRule.Kind);
                    var (statusText, statusColor) = FormatAutoRuleStatus(selectedRule.Status, selectedRule.Kind);
                    string statusHex = XMLExtensions.ToStringHex(statusColor);
                    selectedTitleLabel.Text = $"{kindTag}  {itemName}";
                    metaText = $"{TextManager.Get("xe.craft.autorule.status").Fallback("Rule Status").Value}: {statusText}";
                    metaColor = statusColor;

                    if (selectedRule.Kind == XeAutoRuleKind.MaintainStock)
                    {
                        int missing = Math.Max(0, selectedRule.TargetCount - selectedRule.CurrentCount - selectedRule.InFlightCount);
                        desiredRows.Add(new DetailRowSpec(
                            DetailRowKind.ItemCard,
                            selectedRule.TargetIdentifier,
                            itemName,
                            GUIStyle.TextColorBright,
                            $"{selectedRule.CurrentCount} / {selectedRule.TargetCount}",
                            selectedRule.CurrentCount >= selectedRule.TargetCount ? GUIStyle.Green : GUIStyle.Yellow));
                        desiredRows.Add(new DetailRowSpec(
                            DetailRowKind.TextLine,
                            Identifier.Empty,
                            $"‖color:{dimHex}‖{TextManager.Get("xe.craft.autorule.stockline").Fallback("Usable / Target / In-Flight").Value}:‖color:end‖ ‖color:{brightHex}‖{selectedRule.CurrentCount} / {selectedRule.TargetCount}‖color:end‖   ‖color:{cyanHex}‖+{selectedRule.InFlightCount}‖color:end‖   ({missing})",
                            GUIStyle.TextColorNormal));
                    }
                    else if (selectedRule.Kind == XeAutoRuleKind.AutoRefill)
                    {
                        desiredRows.Add(new DetailRowSpec(
                            DetailRowKind.ItemCard,
                            selectedRule.TargetIdentifier,
                            itemName,
                            GUIStyle.TextColorBright,
                            $"≤{autoRefillThresholdPct}%: {selectedRule.CurrentCount}",
                            selectedRule.CurrentCount > 0 ? GUIStyle.Orange : GUIStyle.Green));
                        desiredRows.Add(new DetailRowSpec(
                            DetailRowKind.TextLine,
                            Identifier.Empty,
                            $"‖color:{dimHex}‖{TextManager.Get("xe.craft.autorule.refillline").Fallback("Threshold / In-Flight").Value}:‖color:end‖ ‖color:{brightHex}‖{selectedRule.CurrentCount}‖color:end‖   ‖color:{cyanHex}‖+{selectedRule.InFlightCount}‖color:end‖",
                            Color.LightCyan));
                    }
                    else
                    {
                        int excess = Math.Max(0, selectedRule.CurrentCount - selectedRule.TargetCount - selectedRule.InFlightCount);
                        string pendingColorHex = XMLExtensions.ToStringHex(excess > 0 ? GUIStyle.Orange : GUIStyle.TextColorDim);
                        desiredRows.Add(new DetailRowSpec(
                            DetailRowKind.ItemCard,
                            selectedRule.TargetIdentifier,
                            itemName,
                            GUIStyle.TextColorBright,
                            excess > 0 ? $"+{excess}" : statusText,
                            excess > 0 ? GUIStyle.Orange : statusColor));
                        string summaryLine = TextManager.GetWithVariables(
                            "xe.craft.autorule.deconsummaryline",
                            ("%1", selectedRule.CurrentCount.ToString()),
                            ("%2", selectedRule.TargetCount.ToString()),
                            ("%3", excess.ToString()),
                            ("%4", selectedRule.InFlightCount.ToString()))
                            .Fallback($"Stock {selectedRule.CurrentCount}   Keep {selectedRule.TargetCount}   Pending {excess}   Active {selectedRule.InFlightCount}").Value;
                        desiredRows.Add(new DetailRowSpec(
                            DetailRowKind.TextLine,
                            Identifier.Empty,
                            $"‖color:{pendingColorHex}‖{summaryLine}‖color:end‖",
                            excess > 0 ? GUIStyle.Orange : GUIStyle.TextColorDim));

                        if (rPrefab != null && rPrefab.DeconstructItems.Length > 0)
                        {
                            if (!string.IsNullOrWhiteSpace(rPrefab.Description?.Value))
                            {
                                desiredRows.Add(new DetailRowSpec(
                                    DetailRowKind.DescriptionBlock,
                                    Identifier.Empty,
                                    rPrefab.Description.Value.Trim(),
                                    GUIStyle.TextColorDim));
                            }
                            desiredRows.Add(new DetailRowSpec(
                                DetailRowKind.SectionHeader,
                                Identifier.Empty,
                                TextManager.Get("xe.craft.outputs").Fallback("Deconstruction Outputs:"),
                                XeUiPalette.TextCyan));
                            var outOrder = new List<Identifier>();
                            var outQty = new Dictionary<Identifier, int>();
                            foreach (var outItem in rPrefab.DeconstructItems)
                            {
                                if (outQty.TryGetValue(outItem.ItemIdentifier, out int prev))
                                {
                                    outQty[outItem.ItemIdentifier] = prev + outItem.Amount;
                                }
                                else
                                {
                                    outOrder.Add(outItem.ItemIdentifier);
                                    outQty[outItem.ItemIdentifier] = outItem.Amount;
                                }
                            }
                            for (int oi = 0; oi < outOrder.Count; oi++)
                            {
                                var oid = outOrder[oi];
                                desiredRows.Add(new DetailRowSpec(
                                    DetailRowKind.ItemCard,
                                    oid,
                                    viewModel.GetLocalizedName(oid),
                                    GUIStyle.TextColorBright,
                                    $"\u00d7{outQty[oid]}",
                                    GUIStyle.TextColorNormal));
                            }
                        }
                    }

                    // Crafting material deficits only apply to MaintainStock / AutoRefill rules, not AutoDeconstruct.
                    if (selectedRule.Kind != XeAutoRuleKind.AutoDeconstruct)
                    {
                        if (deficits.Length > 0)
                        {
                            desiredRows.Add(new DetailRowSpec(
                                DetailRowKind.SectionHeader,
                                Identifier.Empty,
                                TextManager.Get("xe.craft.deficitheader").Fallback("Outpost Shopping Deficit Summary:"),
                                GUIStyle.Orange));
                            for (int i = 0; i < deficits.Length; i++)
                            {
                                var d = deficits[i];
                                desiredRows.Add(new DetailRowSpec(
                                    DetailRowKind.ItemCard,
                                    d.Identifier,
                                    viewModel.GetLocalizedName(d.Identifier),
                                    GUIStyle.TextColorBright,
                                    $"\u00d7{d.MissingCount}",
                                    GUIStyle.Yellow));
                            }
                        }
                        else
                        {
                            desiredRows.Add(new DetailRowSpec(
                                DetailRowKind.TextLine,
                                Identifier.Empty,
                                TextManager.Get("xe.craft.nodeficit").Fallback("All active rules have sufficient base materials"),
                                GUIStyle.Green));
                        }
                    }
                }
            }

            if (selectedMetaLabel != null)
            {
                selectedMetaLabel.Text = metaText;
                selectedMetaLabel.TextColor = metaColor;
                selectedMetaLabel.ToolTip = RichString.Rich(metaTooltip);
            }
            UpdateSelectedHeaderControls(activeFavId, activeIsFav);
            SetSelectedHeaderIcon(headerPrefab);

            int rowW = detailContentW;
            int headerH = Math.Max(20, GUI.IntScale(22f));
            int tileH = Math.Max(42, GUI.IntScale(44f));
            int textH = Math.Max(22, GUI.IntScale(24f));
            int cols = rowW >= 580 ? 3 : 2;

            var detailStructSb = new StringBuilder(desiredRows.Count * 20 + 48);
            detailStructSb.Append(rowW).Append('|').Append(cols).Append('|');
            detailCollapsed.AppendSignature(detailStructSb);
            for (int i = 0; i < desiredRows.Count; i++)
            {
                var r = desiredRows[i];
                detailStructSb.Append((int)r.Kind).Append(':').Append(r.ItemId.Value).Append(':').Append(r.JumpToRecipe ? '1' : '0');
                if (r.Kind == DetailRowKind.SectionHeader)
                {
                    detailStructSb.Append(':').Append(r.LeftText.Value);
                }
                else if (r.Kind == DetailRowKind.DescriptionBlock)
                {
                    detailStructSb.Append(':').Append(r.LeftText.Value.Length);
                }
                detailStructSb.Append(';');
            }
            string detailStructSig = detailStructSb.ToString();

            var visibleDetailRows = new List<DetailRowSpec>(desiredRows.Count);
            bool skipUntilNextHeader = false;
            for (int i = 0; i < desiredRows.Count; i++)
            {
                var r = desiredRows[i];
                if (r.Kind == DetailRowKind.SectionHeader)
                {
                    skipUntilNextHeader = detailCollapsed.IsCollapsed($"detail:{r.LeftText.Value}");
                    visibleDetailRows.Add(r);
                }
                else if (!skipUntilNextHeader)
                {
                    visibleDetailRows.Add(r);
                }
            }

            if (string.Equals(detailStructSig, lastDetailStructureSig, StringComparison.Ordinal) &&
                detailSlotCache.Count == visibleDetailRows.Count)
            {
                for (int i = 0; i < visibleDetailRows.Count; i++)
                {
                    var r = visibleDetailRows[i];
                    var slot = detailSlotCache[i];
                    if (r.Kind == DetailRowKind.ItemCard)
                    {
                        if (slot.LeftLabel != null)
                        {
                            slot.LeftLabel.Text = r.LeftText;
                            slot.LeftLabel.TextColor = r.LeftColor;
                        }
                        if (slot.RightLabel != null)
                        {
                            slot.RightLabel.Text = r.RightText;
                            slot.RightLabel.TextColor = r.RightColor;
                        }
                        if (slot.Tile != null && detailListBox != null)
                        {
                            string tileTip = string.IsNullOrEmpty(r.RightText)
                                ? r.LeftText.Value
                                : $"{r.LeftText.Value} ({r.RightText})";
                            XeUiKit.SetClippedRowToolTip(slot.Tile, detailListBox, tileTip);
                        }
                    }
                    else if (r.Kind == DetailRowKind.TextLine && slot.LeftLabel != null)
                    {
                        slot.LeftLabel.TextColor = r.LeftColor;
                        slot.LeftLabel.SetRichText(r.LeftText);
                    }
                    else if (r.Kind == DetailRowKind.SectionHeader && slot.LeftLabel != null)
                    {
                        slot.LeftLabel.TextColor = r.LeftColor;
                    }
                }
                return;
            }

            float prevScroll = detailListBox.BarScroll;
            lastDetailStructureSig = detailStructSig;
            detailListBox.ClearChildren();
            detailSlotCache.Clear();

            for (int i = 0; i < visibleDetailRows.Count; )
            {
                var r = visibleDetailRows[i];
                if (r.Kind == DetailRowKind.ItemCard)
                {
                    int groupEnd = i + 1;
                    while (groupEnd < visibleDetailRows.Count && visibleDetailRows[groupEnd].Kind == DetailRowKind.ItemCard)
                    {
                        groupEnd++;
                    }
                    for (int rowStart = i; rowStart < groupEnd; rowStart += cols)
                    {
                        int count = Math.Min(cols, groupEnd - rowStart);
                        AddDetailItemCardRow(rowW, tileH, cols, visibleDetailRows, rowStart, count);
                    }
                    i = groupEnd;
                }
                else if (r.Kind == DetailRowKind.SectionHeader)
                {
                    string hKey = $"detail:{r.LeftText.Value}";
                    AddDetailSectionHeader(hKey, rowW, headerH, r.LeftText, r.LeftColor, detailCollapsed.IsCollapsed(hKey));
                    i++;
                }
                else if (r.Kind == DetailRowKind.DescriptionBlock)
                {
                    AddDetailDescriptionBlock(rowW, r.LeftText, r.LeftColor);
                    i++;
                }
                else
                {
                    AddDetailTextLine(rowW, textH, r.LeftText, r.LeftColor);
                    i++;
                }
            }

            XeUiKit.FlushListBox(detailListBox, prevScroll);
        }

        private Identifier GetSelectedFavoriteIdentifier()
        {
            if (mode == CraftingMode.Craft) { return selectedTargetId; }
            if (mode == CraftingMode.Deconstruct) { return selectedDeconstructKey.Identifier; }
            return TryGetSelectedAutoRule(out var rule) ? rule.TargetIdentifier : Identifier.Empty;
        }

        private void ToggleSelectedFavorite()
        {
            Identifier favId = GetSelectedFavoriteIdentifier();
            if (favId.IsEmpty) { return; }
            bool nowFav = viewModel.ToggleItemFavorite(terminalId, favId);
            UpdateFilterAndSortButtons();
            UpdateSelectedHeaderControls(favId, nowFav);
            RefreshCatalog(force: true);
        }

        private void UpdateSelectedHeaderControls(Identifier favId, bool isFav)
        {
            if (selectedFavBtn != null)
            {
                bool showFav = !favId.IsEmpty;
                selectedFavBtn.Visible = showFav;
                selectedFavBtn.Selected = isFav;
                selectedFavBtn.ToolTip = isFav
                    ? TextManager.Get("xe.craft.favbtn.remove.tip").Fallback("Favorited — click to unpin")
                    : TextManager.Get("xe.craft.favbtn.tip").Fallback("Click to favorite (pin to top)");
            }
            if (selectedFavIcon != null)
            {
                selectedFavIcon.Color = isFav
                    ? XeUiPalette.StatusGold
                    : XeUiPalette.BorderMuted;
            }
            if (navBackBtn != null)
            {
                bool showBack = mode == CraftingMode.Craft && recipeNavHistory.Count > 0;
                navBackBtn.Visible = showBack;
                navBackBtn.Enabled = showBack;
                if (showBack && XeRecipeCatalog.TryGetSpec(recipeNavHistory.Peek(), out var prevSpec))
                {
                    ItemPrefab.Prefabs.TryGet(prevSpec.TargetIdentifier, out var prevPrefab);
                    string prevName = GetRecipeDisplayName(prevSpec, prevPrefab);
                    navBackBtn.ToolTip = TextManager.GetWithVariable("xe.craft.back.tip", "%1", prevName)
                        .Fallback($"Back to {prevName}");
                }
            }
        }
    }
}
#endif
