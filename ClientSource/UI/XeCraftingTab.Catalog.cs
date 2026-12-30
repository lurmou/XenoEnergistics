#if CLIENT
using System;
using System.Collections.Generic;
using System.Text;
using Barotrauma;
using XenoEnergistics.Automation;
using XenoEnergistics.Core;
using XenoEnergistics.Protocol;
using Microsoft.Xna.Framework;

namespace XenoEnergistics.UI
{
    public sealed partial class XeCraftingTab
    {
        private void RefreshAll(bool force)
        {
            lastCatalogViewVersion = viewModel.Version;
            viewModel.GetUsableCountsByIdentifier(stockByIdentifier, excludeAiLocked: true);
            viewModel.GetTotalCountsByIdentifier(totalStockByIdentifier, excludeAiLocked: true);
            UpdateModeButtons();
            if (force)
            {
                catalogPendingRebuild = false;
                nextCatalogRebuildTime = 0;
                RefreshCatalog(force: true);
            }
            else
            {
                string sig = ComputeCatalogSignature();
                if (!string.Equals(sig, lastCatalogSig, StringComparison.Ordinal))
                {
                    catalogPendingRebuild = true;
                    if (nextCatalogRebuildTime <= 0)
                    {
                        nextCatalogRebuildTime = Timing.TotalTime + 0.25;
                    }
                }
            }
            RefreshDetail(force);
            RefreshMachinesAndJobs(force);
        }

        private void RebuildSupportedMachineSet()
        {
            supportedMachineIds.Clear();
            if (!currentState.HasValue || currentState.Value.Machines == null) { return; }

            var machines = currentState.Value.Machines;
            for (int i = 0; i < machines.Length; i++)
            {
                var m = machines[i];
                if (m.Kind == XeMachineKind.VanillaDeconstructor || m.Kind == XeMachineKind.AutoDeconstructor) { continue; }
                if (!m.HasPower) { continue; }

                if (!string.IsNullOrWhiteSpace(m.SupportedFabricators))
                {
                    var parts = m.SupportedFabricators.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    for (int p = 0; p < parts.Length; p++)
                    {
                        supportedMachineIds.Add(new Identifier(parts[p]));
                    }
                }
            }
        }

        private static bool MatchesCategoryFilter(ItemPrefab? prefab, MapEntityCategory? filter)
        {
            if (!filter.HasValue) { return true; }
            if (prefab == null) { return false; }
            if (prefab.Category.HasFlag(filter.Value)) { return true; }
            if (filter.Value == MapEntityCategory.Misc)
            {
                for (int i = 0; i < FilterCategories.Length; i++)
                {
                    var cat = FilterCategories[i];
                    if (cat == MapEntityCategory.Misc) { continue; }
                    if (prefab.Category.HasFlag(cat)) { return false; }
                }
                return true;
            }
            return false;
        }

        private static int ResolvePrimaryCategoryOrder(ItemPrefab? prefab, out MapEntityCategory category)
        {
            if (prefab != null)
            {
                for (int i = 0; i < FilterCategories.Length; i++)
                {
                    var cat = FilterCategories[i];
                    if (prefab.Category.HasFlag(cat))
                    {
                        category = cat;
                        return i;
                    }
                }
            }
            category = MapEntityCategory.Misc;
            return FilterCategories.Length - 1;
        }

        private bool MatchesMachineFilter(XeRecipeSpec spec)
        {
            if (string.IsNullOrEmpty(machineFilterId)) { return true; }
            for (int i = 0; i < spec.SuitableFabricators.Count; i++)
            {
                if (spec.SuitableFabricators[i].Value.Equals(machineFilterId, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static LocalizedString BuildCatalogRowTooltip(ItemPrefab? prefab, XeRecipeSpec? spec, bool isUnlocked)
        {
            // Evaluated lazily on hover only; omit stock because the row already displays it on the right.
            if (spec == null) { return LocalizedString.EmptyString; }
            var sb = new StringBuilder(64);
            string fabTag = GetRecipeMachineTag(spec);
            string timePart = TextManager.GetWithVariable("xe.craft.meta.cycletime", "%1", $"{spec.RequiredTime:0.#}")
                .Fallback($"{spec.RequiredTime:0.#}s").Value;
            sb.Append(fabTag).Append("  ").Append(timePart);
            if (spec.RequiresRecipe)
            {
                string stateText = isUnlocked
                    ? TextManager.Get("unlockedrecipe.true").Fallback("Recipe unlocked.").Value
                    : TextManager.Get("unlockedrecipe.false").Fallback("Recipe not unlocked.").Value;
                sb.Append('\n').Append(stateText);
            }
            return sb.ToString();
        }

        private void EnsureCraftSpecCache(IReadOnlyList<XeRecipeSpec> specs)
        {
            var sb = new StringBuilder(64);
            sb.Append(lastCatalogViewVersion).Append('|')
              .Append(conditionStockVersion).Append('|')
              .Append(specs.Count).Append('|')
              .Append(GameSettings.CurrentConfig.Language.Value).Append('|');
            foreach (var id in supportedMachineIds)
            {
                sb.Append(id.Value).Append(',');
            }
            string cacheKey = sb.ToString();
            if (string.Equals(cacheKey, lastCraftTierCacheKey, StringComparison.Ordinal) && cachedCraftSpecs.Count > 0)
            {
                return;
            }
            lastCraftTierCacheKey = cacheKey;
            cachedCraftSpecs.Clear();
            if (cachedCraftSpecs.Capacity < specs.Count)
            {
                cachedCraftSpecs.Capacity = specs.Count;
            }

            var byTarget = XeRecipeCatalog.GetSpecsByTarget();
            // Resolve the 5 tier badges once per cache refresh rather than once per recipe or frame.
            var badgeTextByTier = new string[5];
            var badgeColorByTier = new Color[5];
            for (int t = -2; t <= 2; t++)
            {
                ResolveCraftTierBadge(t, out badgeTextByTier[t + 2], out badgeColorByTier[t + 2]);
            }

            for (int i = 0; i < specs.Count; i++)
            {
                var spec = specs[i];
                if (!ItemPrefab.Prefabs.TryGet(spec.TargetIdentifier, out var prefab) || prefab == null) { continue; }
                XeRecipeCatalog.TryGetVanillaRecipe(spec.RecipeHash, out var vanillaRecipe);
                bool unlocked = IsSpecUnlocked(spec);
                if (spec.RequiresRecipe && !unlocked && vanillaRecipe?.HideIfNoRecipe == true)
                {
                    continue;
                }

                string name = GetRecipeDisplayName(spec, prefab);
                int stockCount = totalStockByIdentifier.TryGetValue(spec.TargetIdentifier, out int s) ? s : 0;
                int tier;
                if (spec.RequiresRecipe && !unlocked)
                {
                    tier = -2;
                }
                else
                {
                    bool supported = XeCraftingPlanner.IsRecipeSupported(spec, supportedMachineIds);
                    if (!supported)
                    {
                        tier = -1;
                    }
                    else if (XeCraftingPlanner.ComputeDirectCraftableCycles(spec, totalStockByIdentifier, stockByIdentifier, conditionStock, maxCycles: 1) > 0)
                    {
                        tier = 2;
                    }
                    else if (!XeCraftingPlanner.CanAnyMissingIngredientBeSubCrafted(spec, byTarget, totalStockByIdentifier, supportedMachineIds, stockByIdentifier, conditionStock))
                    {
                        tier = 0;
                    }
                    else
                    {
                        var checkPlan = XeCraftingPlanner.PlanCraft(spec, 1, byTarget, totalStockByIdentifier, supportedMachineIds, isRecipeUnlocked: IsSpecUnlocked, usableOnlyStock: stockByIdentifier, conditionStock: conditionStock);
                        tier = checkPlan.CanCraft ? 1 : 0;
                    }
                }

                int catOrder = ResolvePrimaryCategoryOrder(prefab, out var primaryCat);
                float skillSum = 0f;
                if (vanillaRecipe != null)
                {
                    for (int sk = 0; sk < vanillaRecipe.RequiredSkills.Length; sk++)
                    {
                        skillSum += vanillaRecipe.RequiredSkills[sk].Level;
                    }
                }
                int price = prefab.DefaultPrice?.Price ?? 0;
                string label = spec.OutputAmount > 1 ? $"{name} \u00d7{spec.OutputAmount}" : name;
                int bIdx = Math.Clamp(tier + 2, 0, 4);
                cachedCraftSpecs.Add(new CachedCraftSpec(
                    spec, prefab, name, label, tier, stockCount, unlocked,
                    catOrder, primaryCat, skillSum, price, badgeTextByTier[bIdx], badgeColorByTier[bIdx]));
            }
        }

        private void RefreshCatalog(bool force)
        {
            if (catalogCanvas == null) { return; }

            string sig = ComputeCatalogSignature();
            if (!force && string.Equals(sig, lastCatalogSig, StringComparison.Ordinal))
            {
                return;
            }
            lastCatalogSig = sig;
            cachedEmptyNoItemsText = TextManager.Get("noitemsheader").Fallback("No items").Value;
            cachedEmptyRulesText = TextManager.Get("xe.craft.autorule.emptyshort").Fallback("No custom rules").Value;

            if (pendingCatalogResetScroll)
            {
                pendingCatalogResetScroll = false;
                catalogScrollRow = 0;
            }

            string query = searchQuery.Trim();
            bool hasQuery = query.Length > 0;
            catalogRows.Clear();

            if (mode == CraftingMode.Craft)
            {
                RefreshAvailableMachineFilters();
                var specs = XeRecipeCatalog.GetAllSpecs();
                EnsureCraftSpecCache(specs);

                filteredCraftIndices.Clear();
                for (int i = 0; i < cachedCraftSpecs.Count; i++)
                {
                    var c = cachedCraftSpecs[i];
                    if (!MatchesMachineFilter(c.Spec)) { continue; }
                    if (!MatchesCategoryFilter(c.Prefab, categoryFilter)) { continue; }
                    bool isFav = viewModel.IsItemFavorited(c.Spec.TargetIdentifier);
                    if (favoritesOnlyFilter && !isFav) { continue; }
                    if (craftableOnly && c.Tier <= 0) { continue; }
                    if (hasQuery && !XeSearchMatcher.Matches(query, c.Name, c.Spec.TargetIdentifier.Value, c.Prefab.Description?.Value, c.Prefab.Tags))
                    {
                        continue;
                    }
                    filteredCraftIndices.Add(i);
                }

                CraftSortMode activeSort = craftSortMode;
                filteredCraftIndices.Sort((ia, ib) =>
                {
                    var a = cachedCraftSpecs[ia];
                    var b = cachedCraftSpecs[ib];
                    bool aLocked = a.Tier == -2;
                    bool bLocked = b.Tier == -2;
                    if (aLocked != bLocked) { return aLocked.CompareTo(bLocked); }

                    bool aFav = viewModel.IsItemFavorited(a.Spec.TargetIdentifier);
                    bool bFav = viewModel.IsItemFavorited(b.Spec.TargetIdentifier);
                    if (aFav != bFav) { return bFav.CompareTo(aFav); }

                    if (activeSort == CraftSortMode.Category)
                    {
                        int catCmp = a.CatOrder.CompareTo(b.CatOrder);
                        if (catCmp != 0) { return catCmp; }
                        int tCmp = b.Tier.CompareTo(a.Tier);
                        if (tCmp != 0) { return tCmp; }
                        return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                    }
                    if (activeSort == CraftSortMode.Name)
                    {
                        return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                    }
                    if (activeSort == CraftSortMode.Stock)
                    {
                        int stCmp = b.StockCount.CompareTo(a.StockCount);
                        if (stCmp != 0) { return stCmp; }
                        int tCmp = b.Tier.CompareTo(a.Tier);
                        if (tCmp != 0) { return tCmp; }
                        return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                    }
                    if (activeSort == CraftSortMode.Skill)
                    {
                        int skCmp = a.SkillSum.CompareTo(b.SkillSum);
                        if (skCmp != 0) { return skCmp; }
                        return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                    }
                    if (activeSort == CraftSortMode.Price)
                    {
                        int prCmp = b.Price.CompareTo(a.Price);
                        if (prCmp != 0) { return prCmp; }
                        return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                    }
                    int tierCmp = b.Tier.CompareTo(a.Tier);
                    if (tierCmp != 0) { return tierCmp; }
                    return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                });

                bool showCatHeaders = activeSort == CraftSortMode.Category && !categoryFilter.HasValue && !favoritesOnlyFilter;
                string lockedTitle = TextManager.Get("fabricatorrequiresrecipe").Fallback("Requires recipe").Value;
                MapEntityCategory? prevCatHeader = null;
                bool insertedLockedHeader = false;
                bool prevFavGroup = false;
                bool activeGroupCollapsed = false;

                for (int i = 0; i < filteredCraftIndices.Count; i++)
                {
                    int idx = filteredCraftIndices[i];
                    var c = cachedCraftSpecs[idx];
                    bool isFav = viewModel.IsItemFavorited(c.Spec.TargetIdentifier);

                    if (c.Tier == -2)
                    {
                        if (!insertedLockedHeader)
                        {
                            insertedLockedHeader = true;
                            int grpCount = 0;
                            for (int g = i; g < filteredCraftIndices.Count && cachedCraftSpecs[filteredCraftIndices[g]].Tier == -2; g++) { grpCount++; }
                            activeGroupCollapsed = catalogCollapsed.IsCollapsed("craft:locked", forceExpanded: hasQuery);
                            catalogRows.Add(CatalogRow.Header("craft:locked", lockedTitle, grpCount, GUIStyle.Red, activeGroupCollapsed, hasQuery));
                        }
                    }
                    else if (showCatHeaders && !isFav)
                    {
                        if (prevFavGroup || prevCatHeader != c.Cat)
                        {
                            prevCatHeader = c.Cat;
                            int grpCount = 0;
                            for (int g = i; g < filteredCraftIndices.Count; g++)
                            {
                                var gc = cachedCraftSpecs[filteredCraftIndices[g]];
                                if (gc.Tier == -2 || viewModel.IsItemFavorited(gc.Spec.TargetIdentifier) || gc.Cat != c.Cat) { break; }
                                grpCount++;
                            }
                            string gKey = $"craft:cat:{c.Cat}";
                            activeGroupCollapsed = catalogCollapsed.IsCollapsed(gKey, forceExpanded: hasQuery);
                            string catTitle = TextManager.Get("MapEntityCategory." + c.Cat).Fallback(c.Cat.ToString()).Value;
                            catalogRows.Add(CatalogRow.Header(gKey, catTitle, grpCount, XeUiPalette.TextCyan, activeGroupCollapsed, hasQuery));
                        }
                    }
                    else
                    {
                        activeGroupCollapsed = false;
                    }
                    prevFavGroup = isFav && c.Tier != -2;
                    if (!activeGroupCollapsed)
                    {
                        catalogRows.Add(CatalogRow.Craft(idx, isFav));
                    }
                }
            }
            else if (mode == CraftingMode.Deconstruct)
            {
                viewModel.GetAllEntries(allEntriesBuffer);
                var rows = new List<(XeAggregatedEntry Entry, ItemPrefab Prefab, string Name, bool IsFav, int CatOrder, MapEntityCategory Cat)>();
                for (int i = 0; i < allEntriesBuffer.Count; i++)
                {
                    var entry = allEntriesBuffer[i];
                    if (entry.TotalCount <= 0) { continue; }
                    string vk = entry.Key.NormalizedVariantKey;
                    if (vk.StartsWith("load:", StringComparison.OrdinalIgnoreCase) ||
                        vk.StartsWith("pack:", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (!ItemPrefab.Prefabs.TryGet(entry.Key.Identifier, out var prefab) || prefab == null) { continue; }
                    if (!IsDeconstructCatalogEligible(prefab)) { continue; }
                    if (!MatchesCategoryFilter(prefab, categoryFilter)) { continue; }
                    bool isFav = viewModel.IsItemFavorited(entry.Key.Identifier);
                    if (favoritesOnlyFilter && !isFav) { continue; }

                    string name = viewModel.GetLocalizedName(entry.Key.Identifier, prefab);
                    if (hasQuery && !XeSearchMatcher.Matches(query, name, entry.Key.Identifier.Value, prefab.Description?.Value, prefab.Tags))
                    {
                        continue;
                    }

                    int catOrder = ResolvePrimaryCategoryOrder(prefab, out var primaryCat);
                    rows.Add((entry, prefab, name, isFav, catOrder, primaryCat));
                }

                DeconSortMode dSort = deconSortMode;
                rows.Sort((a, b) =>
                {
                    if (a.IsFav != b.IsFav) { return b.IsFav.CompareTo(a.IsFav); }
                    if (dSort == DeconSortMode.NameAsc)
                    {
                        return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                    }
                    if (dSort == DeconSortMode.Category)
                    {
                        int catCmp = a.CatOrder.CompareTo(b.CatOrder);
                        if (catCmp != 0) { return catCmp; }
                        return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                    }
                    int cCmp = b.Entry.TotalCount.CompareTo(a.Entry.TotalCount);
                    if (cCmp != 0) { return cCmp; }
                    return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                });

                bool showCatHeaders = dSort == DeconSortMode.Category && !categoryFilter.HasValue && !favoritesOnlyFilter;
                MapEntityCategory? prevCatHeader = null;
                bool prevFavGroup = false;
                bool activeDeconCollapsed = false;
                for (int i = 0; i < rows.Count; i++)
                {
                    var r = rows[i];
                    if (showCatHeaders && !r.IsFav)
                    {
                        if (prevFavGroup || prevCatHeader != r.Cat)
                        {
                            prevCatHeader = r.Cat;
                            int grpCount = 0;
                            for (int g = i; g < rows.Count && !rows[g].IsFav && rows[g].Cat == r.Cat; g++) { grpCount++; }
                            string dKey = $"decon:cat:{r.Cat}";
                            activeDeconCollapsed = catalogCollapsed.IsCollapsed(dKey, forceExpanded: hasQuery);
                            string catTitle = TextManager.Get("MapEntityCategory." + r.Cat).Fallback(r.Cat.ToString()).Value;
                            catalogRows.Add(CatalogRow.Header(dKey, catTitle, grpCount, XeUiPalette.TextCyan, activeDeconCollapsed, hasQuery));
                        }
                    }
                    else
                    {
                        activeDeconCollapsed = false;
                    }
                    prevFavGroup = r.IsFav;
                    if (!activeDeconCollapsed)
                    {
                        string qSuffix = r.Entry.Key.Quality > 0 ? $" Q{r.Entry.Key.Quality}" : string.Empty;
                        string vSuffix = r.Entry.Key.HasVariant ? " *" : string.Empty;
                        catalogRows.Add(CatalogRow.Decon(r.Entry, r.Prefab, $"{r.Name}{qSuffix}{vSuffix}", r.IsFav));
                    }
                }
            }
            else
            {
                var rules = currentState?.AutoRules ?? Array.Empty<XeNetAutoRuleEntry>();
                var matchedRules = new List<(XeNetAutoRuleEntry Rule, ItemPrefab? Prefab, string ItemName, string KindTag, bool IsFav)>(rules.Length);
                for (int i = 0; i < rules.Length; i++)
                {
                    var rule = rules[i];
                    ItemPrefab.Prefabs.TryGet(rule.TargetIdentifier, out var prefab);
                    if (!MatchesCategoryFilter(prefab, categoryFilter)) { continue; }
                    bool isFav = viewModel.IsItemFavorited(rule.TargetIdentifier);
                    if (favoritesOnlyFilter && !isFav) { continue; }
                    string itemName = viewModel.GetLocalizedName(rule.TargetIdentifier, prefab);
                    string kindTag = FormatAutoRuleKindTag(rule.Kind);
                    if (hasQuery && !XeSearchMatcher.Matches(query, itemName, rule.TargetIdentifier.Value, prefab?.Description?.Value, prefab?.Tags))
                    {
                        continue;
                    }
                    matchedRules.Add((rule, prefab, itemName, kindTag, isFav));
                }

                matchedRules.Sort((a, b) =>
                {
                    if (a.IsFav != b.IsFav) { return b.IsFav.CompareTo(a.IsFav); }
                    return string.Compare(a.ItemName, b.ItemName, StringComparison.OrdinalIgnoreCase);
                });

                for (int i = 0; i < matchedRules.Count; i++)
                {
                    var (rule, prefab, itemName, kindTag, isFav) = matchedRules[i];
                    string countStr = rule.Kind switch
                    {
                        XeAutoRuleKind.MaintainStock => $"{rule.CurrentCount}/{rule.TargetCount}",
                        XeAutoRuleKind.AutoRefill => $"\u2264{currentState?.AutoRefillThresholdPct ?? 99}%:{rule.CurrentCount}",
                        _ => $"{rule.CurrentCount}/{rule.TargetCount}"
                    };
                    var (statusText, statusColor) = FormatAutoRuleStatus(rule.Status, rule.Kind);
                    catalogRows.Add(CatalogRow.Rule(rule, prefab, $"{kindTag}  {itemName} ({countStr})", isFav, statusText, statusColor));
                }
            }

            catalogRevision++;
            lastTooltipCatalogIndex = -1;
            if (catalogCanvas != null)
            {
                var rect = catalogCanvas.Rect;
                if (rect.Width > 10 && rect.Height > 10)
                {
                    GetCatalogMetrics(rect, out _, out _, out _, out int visibleRows);
                    SyncCatalogScrollBar(visibleRows);
                }
            }
        }

        private bool IsDeconstructCatalogEligible(ItemPrefab prefab)
        {
            if (prefab == null || !prefab.AllowDeconstruct || prefab.DeconstructItems.IsEmpty)
            {
                return false;
            }
            foreach (var entry in prefab.DeconstructItems)
            {
                if (entry.RequiredOtherItem is { Length: > 0 }) { continue; }
                if (entry.RequiredDeconstructor.Length == 0) { return true; }
                for (int i = 0; i < entry.RequiredDeconstructor.Length; i++)
                {
                    var req = entry.RequiredDeconstructor[i];
                    if (req == "deconstructor" || supportedMachineIds.Contains(req))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static void ResolveCraftTierBadge(int tier, out string badgeText, out Color badgeColor)
        {
            if (tier == 2)
            {
                badgeText = TextManager.Get("xe.craft.badge.ready").Fallback("Ready").Value;
                badgeColor = GUIStyle.Green;
            }
            else if (tier == 1)
            {
                badgeText = TextManager.Get("xe.craft.badge.subcraft").Fallback("Sub-Craft").Value;
                badgeColor = Color.Cyan;
            }
            else if (tier == 0)
            {
                badgeText = TextManager.Get("xe.craft.badge.missing").Fallback("Missing").Value;
                badgeColor = GUIStyle.TextColorDim;
            }
            else if (tier == -1)
            {
                badgeText = TextManager.Get("xe.craft.badge.nomachine").Fallback("No Machine").Value;
                badgeColor = GUIStyle.Orange;
            }
            else
            {
                badgeText = TextManager.Get("xe.craft.badge.locked").Fallback("Locked").Value;
                badgeColor = GUIStyle.Red;
            }
        }
    }
}
#endif
