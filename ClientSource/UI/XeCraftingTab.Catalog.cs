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

        private static LocalizedString BuildCatalogRowTooltip(ItemPrefab? prefab, XeRecipeSpec? spec, bool isUnlocked, int stockCount)
        {
            // Lightweight tooltip avoids running RichString.Rich() on hundreds of catalog rows every rebuild
            var sb = new StringBuilder(96);
            if (spec != null)
            {
                string fabTag = GetRecipeMachineTag(spec);
                string stockPart = TextManager.GetWithVariable("xe.craft.meta.stock", "%1", stockCount.ToString())
                    .Fallback($"Stock: {stockCount}").Value;
                string timePart = TextManager.GetWithVariable("xe.craft.meta.cycletime", "%1", $"{spec.RequiredTime:0.#}")
                    .Fallback($"{spec.RequiredTime:0.#}s").Value;
                sb.Append(fabTag).Append("  ").Append(timePart).Append("  ").Append(stockPart);
                if (spec.RequiresRecipe)
                {
                    string stateText = isUnlocked
                        ? TextManager.Get("unlockedrecipe.true").Fallback("Recipe unlocked.").Value
                        : TextManager.Get("unlockedrecipe.false").Fallback("Recipe not unlocked.").Value;
                    sb.Append('\n').Append(stateText);
                }
            }
            else if (stockCount > 0)
            {
                sb.Append(TextManager.GetWithVariable("xe.craft.meta.stock", "%1", stockCount.ToString())
                    .Fallback($"Stock: {stockCount}").Value);
            }
            return sb.ToString();
        }

        private void AddCatalogCategoryHeader(string key, int rowW, int headerH, LocalizedString text, int count, Color color, bool isCollapsed, bool forceExpanded)
        {
            XeCollapsibleSection.AddHeader(
                catalogListBox!,
                key,
                text,
                count,
                color,
                rowW,
                headerH,
                isCollapsed,
                forceExpanded
                    ? null
                    : (Action)(() =>
                    {
                        catalogCollapsed.Toggle(key);
                        RefreshCatalog(force: true);
                    }),
                XeUiPalette.WithAlpha(XeUiPalette.PanelCard, 155));
        }

        private void RefreshCatalog(bool force)
        {
            if (catalogListBox == null) { return; }

            string sig = ComputeCatalogSignature();
            if (!force && string.Equals(sig, lastCatalogSig, StringComparison.Ordinal))
            {
                return;
            }
            lastCatalogSig = sig;

            string query = searchQuery.Trim();
            bool hasQuery = query.Length > 0;
            int rowW = Math.Max(140, catalogListBox.Content.Rect.Width);
            int rowH = Math.Max(30, GUI.IntScale(33f));
            int catHdrH = Math.Max(20, GUI.IntScale(22f));

            if (mode == CraftingMode.Craft)
            {
                RefreshAvailableMachineFilters();
                var specs = XeRecipeCatalog.GetAllSpecs();
                var byTarget = XeRecipeCatalog.GetSpecsByTarget();
                var rows = new List<(XeRecipeSpec Spec, ItemPrefab Prefab, string Name, int Tier, int StockCount, bool IsFav, bool IsUnlocked, int CatOrder, MapEntityCategory Cat, float SkillSum, int Price)>();

                for (int i = 0; i < specs.Count; i++)
                {
                    var spec = specs[i];
                    if (!ItemPrefab.Prefabs.TryGet(spec.TargetIdentifier, out var prefab) || prefab == null) { continue; }
                    if (!MatchesMachineFilter(spec)) { continue; }
                    if (!MatchesCategoryFilter(prefab, categoryFilter)) { continue; }
                    bool isFav = viewModel.IsItemFavorited(spec.TargetIdentifier);
                    if (favoritesOnlyFilter && !isFav) { continue; }

                    XeRecipeCatalog.TryGetVanillaRecipe(spec.RecipeHash, out var vanillaRecipe);
                    bool unlocked = IsSpecUnlocked(spec);
                    if (spec.RequiresRecipe && !unlocked)
                    {
                        if (vanillaRecipe?.HideIfNoRecipe == true || craftableOnly)
                        {
                            continue;
                        }
                    }

                    string name = GetRecipeDisplayName(spec, prefab);
                    if (hasQuery && !XeSearchMatcher.Matches(query, name, spec.TargetIdentifier.Value, prefab.Description?.Value, prefab.Tags))
                    {
                        continue;
                    }

                    int stockCount = totalStockByIdentifier.TryGetValue(spec.TargetIdentifier, out int s) ? s : 0;
                    int tier;
                    if (spec.RequiresRecipe && !unlocked)
                    {
                        tier = -2; // Locked recipe (shown at bottom under red header, matching vanilla Fabricator)
                    }
                    else
                    {
                        int directCycles = XeCraftingPlanner.ComputeDirectCraftableCycles(spec, totalStockByIdentifier, stockByIdentifier, conditionStock);
                        bool supported = XeCraftingPlanner.IsRecipeSupported(spec, supportedMachineIds);
                        if (!supported)
                        {
                            tier = -1; // No compatible machine online
                        }
                        else if (directCycles > 0)
                        {
                            tier = 2; // Directly craftable with existing stock
                        }
                        else if (!XeCraftingPlanner.CanAnyMissingIngredientBeSubCrafted(spec, byTarget, totalStockByIdentifier, supportedMachineIds, stockByIdentifier, conditionStock))
                        {
                            tier = 0;
                        }
                        else
                        {
                            var checkPlan = XeCraftingPlanner.PlanCraft(spec, 1, byTarget, totalStockByIdentifier, supportedMachineIds, isRecipeUnlocked: IsSpecUnlocked, usableOnlyStock: stockByIdentifier, conditionStock: conditionStock);
                            tier = checkPlan.CanCraft ? 1 : 0; // 1 = recursive sub-craftable, 0 = missing mats
                        }
                    }

                    if (craftableOnly && tier <= 0)
                    {
                        continue;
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
                    rows.Add((spec, prefab, name, tier, stockCount, isFav, unlocked, catOrder, primaryCat, skillSum, price));
                }

                CraftSortMode activeSort = craftSortMode;
                rows.Sort((a, b) =>
                {
                    // Locked recipes always sink to the bottom, matching vanilla Fabricator
                    bool aLocked = a.Tier == -2;
                    bool bLocked = b.Tier == -2;
                    if (aLocked != bLocked) { return aLocked.CompareTo(bLocked); }

                    if (a.IsFav != b.IsFav) { return b.IsFav.CompareTo(a.IsFav); }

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

                var structSb = new StringBuilder(rows.Count * 12 + 48);
                structSb.Append("CRAFT|").Append(rowW).Append('|').Append((int)activeSort).Append('|').Append(showCatHeaders ? 'H' : 'N').Append('|').Append(hasQuery ? 'Q' : 'n').Append('|');
                catalogCollapsed.AppendSignature(structSb);
                for (int i = 0; i < rows.Count; i++)
                {
                    structSb.Append(rows[i].Spec.RecipeHash).Append(':').Append(rows[i].IsFav ? '1' : '0').Append(rows[i].Tier == -2 ? 'L' : 'U').Append(';');
                }
                string structSig = structSb.ToString();

                var renderedCraftRows = new List<int>(rows.Count);
                if (showCatHeaders || rows.Exists(x => x.Tier == -2))
                {
                    MapEntityCategory? scanCat = null;
                    bool scanLocked = false;
                    bool scanPrevFav = false;
                    bool scanGroupCollapsed = false;
                    for (int i = 0; i < rows.Count; i++)
                    {
                        var r = rows[i];
                        if (r.Tier == -2)
                        {
                            if (!scanLocked)
                            {
                                scanLocked = true;
                                scanGroupCollapsed = catalogCollapsed.IsCollapsed("craft:locked", forceExpanded: hasQuery);
                            }
                        }
                        else if (showCatHeaders && !r.IsFav)
                        {
                            if (scanPrevFav || scanCat != r.Cat)
                            {
                                scanCat = r.Cat;
                                scanGroupCollapsed = catalogCollapsed.IsCollapsed($"craft:cat:{r.Cat}", forceExpanded: hasQuery);
                            }
                        }
                        else
                        {
                            scanGroupCollapsed = false;
                        }
                        scanPrevFav = r.IsFav && r.Tier != -2;
                        if (!scanGroupCollapsed) { renderedCraftRows.Add(i); }
                    }
                }
                else
                {
                    for (int i = 0; i < rows.Count; i++) { renderedCraftRows.Add(i); }
                }

                if (rows.Count > 0 &&
                    string.Equals(structSig, lastCatalogStructureSig, StringComparison.Ordinal) &&
                    catalogRowCache.Count == renderedCraftRows.Count)
                {
                    for (int ci = 0; ci < renderedCraftRows.Count; ci++)
                    {
                        var r = rows[renderedCraftRows[ci]];
                        var cached = catalogRowCache[ci];
                        cached.Frame.UserData = r.Spec;
                        cached.Frame.Selected = selectedRecipeHash == r.Spec.RecipeHash;
                        XeUiKit.SetClippedRowToolTip(cached.Frame, catalogListBox, BuildCatalogRowTooltip(r.Prefab, r.Spec, r.IsUnlocked, r.StockCount));
                        cached.StarIcon.Visible = r.IsFav;
                        cached.StarIcon.IgnoreLayoutGroups = !r.IsFav;
                        string label = r.Spec.OutputAmount > 1 ? $"{r.Name} \u00d7{r.Spec.OutputAmount}" : r.Name;
                        cached.LeftLabel.Text = label;
                        cached.LeftLabel.TextColor = r.Tier == -2 ? GUIStyle.TextColorDim : GUIStyle.TextColorNormal;
                        bool hasStock = r.StockCount > 0;
                        if (cached.StockIcon != null)
                        {
                            cached.StockIcon.Visible = hasStock;
                            cached.StockIcon.IgnoreLayoutGroups = !hasStock;
                        }
                        cached.StockLabel.Text = hasStock ? r.StockCount.ToString() : string.Empty;
                        cached.StockLabel.IgnoreLayoutGroups = !hasStock;
                        ResolveCraftTierBadge(r.Tier, out string badgeText, out Color badgeColor);
                        cached.StatusDot.Color = badgeColor;
                        // Keep Ready rows noise-free (dot + stock only); show short text only when attention is needed
                        bool showBadgeText = r.Tier != 2;
                        cached.RightLabel.Text = showBadgeText ? badgeText : string.Empty;
                        cached.RightLabel.TextColor = badgeColor;
                    }
                    return;
                }

                float prevScroll = catalogListBox.BarScroll;
                lastCatalogStructureSig = structSig;
                catalogListBox.ClearChildren();
                catalogRowCache.Clear();

                MapEntityCategory? prevCatHeader = null;
                bool insertedLockedHeader = false;
                bool prevFavGroup = false;
                bool activeGroupCollapsed = false;

                for (int i = 0; i < rows.Count; i++)
                {
                    var r = rows[i];
                    if (r.Tier == -2)
                    {
                        if (!insertedLockedHeader)
                        {
                            insertedLockedHeader = true;
                            int grpCount = 0;
                            for (int g = i; g < rows.Count && rows[g].Tier == -2; g++) { grpCount++; }
                            activeGroupCollapsed = catalogCollapsed.IsCollapsed("craft:locked", forceExpanded: hasQuery);
                            AddCatalogCategoryHeader(
                                "craft:locked",
                                rowW,
                                catHdrH,
                                TextManager.Get("fabricatorrequiresrecipe").Fallback("Requires recipe"),
                                grpCount,
                                GUIStyle.Red,
                                activeGroupCollapsed,
                                hasQuery);
                        }
                    }
                    else if (showCatHeaders && !r.IsFav)
                    {
                        if (prevFavGroup || prevCatHeader != r.Cat)
                        {
                            prevCatHeader = r.Cat;
                            int grpCount = 0;
                            for (int g = i; g < rows.Count && rows[g].Tier != -2 && !rows[g].IsFav && rows[g].Cat == r.Cat; g++) { grpCount++; }
                            string gKey = $"craft:cat:{r.Cat}";
                            activeGroupCollapsed = catalogCollapsed.IsCollapsed(gKey, forceExpanded: hasQuery);
                            AddCatalogCategoryHeader(
                                gKey,
                                rowW,
                                catHdrH,
                                TextManager.Get("MapEntityCategory." + r.Cat).Fallback(r.Cat.ToString()),
                                grpCount,
                                XeUiPalette.TextCyan,
                                activeGroupCollapsed,
                                hasQuery);
                        }
                    }
                    else
                    {
                        activeGroupCollapsed = false;
                    }
                    prevFavGroup = r.IsFav && r.Tier != -2;
                    if (activeGroupCollapsed) { continue; }

                    var rowFrame = new GUIFrame(new RectTransform(new Point(rowW, rowH), catalogListBox.Content.RectTransform, isFixedSize: true), "ListBoxElement")
                    {
                        UserData = r.Spec,
                        Selected = selectedRecipeHash == r.Spec.RecipeHash
                    };
                    XeUiKit.SetClippedRowToolTip(rowFrame, catalogListBox, BuildCatalogRowTooltip(r.Prefab, r.Spec, r.IsUnlocked, r.StockCount));

                    var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.965f, 0.86f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                    {
                        Stretch = true,
                        RelativeSpacing = 0.015f,
                        CanBeFocused = false
                    };

                    var sprite = r.Prefab.InventoryIcon ?? r.Prefab.Sprite;
                    new GUIImage(new RectTransform(new Vector2(0.90f, 0.90f), rowLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), sprite, scaleToFit: true)
                    {
                        CanBeFocused = false,
                        Color = r.Prefab.InventoryIcon != null ? r.Prefab.InventoryIconColor : r.Prefab.SpriteColor
                    };

                    var starImg = new GUIImage(new RectTransform(new Vector2(0.56f, 0.56f), rowLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), XeRuleIconHelper.GetStarIconSprite(), scaleToFit: true)
                    {
                        CanBeFocused = false,
                        Color = XeRuleIconHelper.GoldActive,
                        Visible = r.IsFav,
                        IgnoreLayoutGroups = !r.IsFav
                    };

                    string label = r.Spec.OutputAmount > 1 ? $"{r.Name} \u00d7{r.Spec.OutputAmount}" : r.Name;
                    var leftLbl = new GUITextBlock(new RectTransform(new Vector2(0.60f, 1f), rowLayout.RectTransform), label, r.Tier == -2 ? GUIStyle.TextColorDim : GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
                    {
                        Padding = Vector4.Zero,
                        AutoScaleHorizontal = true,
                        CanBeFocused = false
                    };

                    bool hasStock = r.StockCount > 0;
                    var stockIcon = new GUIImage(
                        new RectTransform(new Vector2(0.46f, 0.46f), rowLayout.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                        XeRuleIconHelper.GetUiIconSprite(XeUiIcon.RoleStorage),
                        scaleToFit: true)
                    {
                        CanBeFocused = false,
                        Color = XeUiPalette.WithAlpha(XeUiPalette.TextSubtle, 255),
                        Visible = hasStock,
                        IgnoreLayoutGroups = !hasStock
                    };
                    var stockLbl = new GUITextBlock(new RectTransform(new Vector2(0.08f, 1f), rowLayout.RectTransform), hasStock ? r.StockCount.ToString() : string.Empty, XeUiPalette.TextMutedGray, GUIStyle.SmallFont, Alignment.CenterRight)
                    {
                        Padding = Vector4.Zero,
                        AutoScaleHorizontal = true,
                        CanBeFocused = false,
                        IgnoreLayoutGroups = !hasStock
                    };

                    ResolveCraftTierBadge(r.Tier, out string badgeText, out Color badgeColor);
                    bool showBadgeText = r.Tier != 2;
                    var rightLbl = new GUITextBlock(new RectTransform(new Vector2(0.14f, 1f), rowLayout.RectTransform), showBadgeText ? badgeText : string.Empty, badgeColor, GUIStyle.SmallFont, Alignment.CenterRight)
                    {
                        Padding = Vector4.Zero,
                        AutoScaleHorizontal = true,
                        CanBeFocused = false
                    };
                    int dotSize = Math.Max(7, GUI.IntScale(8f));
                    var statusDot = new GUIFrame(new RectTransform(new Point(dotSize, dotSize), rowLayout.RectTransform, Anchor.CenterRight, isFixedSize: true), style: null)
                    {
                        Color = badgeColor,
                        CanBeFocused = false
                    };
                    catalogRowCache.Add((rowFrame, starImg, leftLbl, stockIcon, stockLbl, statusDot, rightLbl));
                }

                if (rows.Count == 0)
                {
                    new GUITextBlock(new RectTransform(new Point(rowW, rowH * 2), catalogListBox.Content.RectTransform, isFixedSize: true), TextManager.Get("noitemsheader").Fallback("No items"), GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.Center)
                    {
                        CanBeFocused = false
                    };
                }

                XeUiKit.FlushListBox(catalogListBox, prevScroll);
                return;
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

                var structSb = new StringBuilder(rows.Count * 16 + 48);
                structSb.Append("DECON|").Append(rowW).Append('|').Append((int)dSort).Append('|').Append(showCatHeaders ? 'H' : 'N').Append('|').Append(hasQuery ? 'Q' : 'n').Append('|');
                catalogCollapsed.AppendSignature(structSb);
                for (int i = 0; i < rows.Count; i++)
                {
                    structSb.Append(rows[i].Entry.Key.Identifier.Value).Append(':').Append(rows[i].Entry.Key.Quality).Append(':').Append(rows[i].Entry.Key.NormalizedVariantKey).Append(':').Append(rows[i].IsFav ? '1' : '0').Append(';');
                }
                string structSig = structSb.ToString();

                var renderedDeconRows = new List<int>(rows.Count);
                if (showCatHeaders)
                {
                    MapEntityCategory? scanCat = null;
                    bool scanPrevFav = false;
                    bool scanCollapsed = false;
                    for (int i = 0; i < rows.Count; i++)
                    {
                        var r = rows[i];
                        if (!r.IsFav)
                        {
                            if (scanPrevFav || scanCat != r.Cat)
                            {
                                scanCat = r.Cat;
                                scanCollapsed = catalogCollapsed.IsCollapsed($"decon:cat:{r.Cat}", forceExpanded: hasQuery);
                            }
                        }
                        else
                        {
                            scanCollapsed = false;
                        }
                        scanPrevFav = r.IsFav;
                        if (!scanCollapsed) { renderedDeconRows.Add(i); }
                    }
                }
                else
                {
                    for (int i = 0; i < rows.Count; i++) { renderedDeconRows.Add(i); }
                }

                if (rows.Count > 0 &&
                    string.Equals(structSig, lastCatalogStructureSig, StringComparison.Ordinal) &&
                    catalogRowCache.Count == renderedDeconRows.Count)
                {
                    for (int ci = 0; ci < renderedDeconRows.Count; ci++)
                    {
                        var r = rows[renderedDeconRows[ci]];
                        var cached = catalogRowCache[ci];
                        cached.Frame.UserData = r.Entry.Key;
                        cached.Frame.Selected = selectedDeconstructKey == r.Entry.Key;
                        XeUiKit.SetClippedRowToolTip(cached.Frame, catalogListBox, BuildCatalogRowTooltip(r.Prefab, null, true, r.Entry.TotalCount));
                        cached.StarIcon.Visible = r.IsFav;
                        cached.StarIcon.IgnoreLayoutGroups = !r.IsFav;
                        cached.RightLabel.Text = $"\u00d7{r.Entry.TotalCount}";
                    }
                    return;
                }

                float prevScroll = catalogListBox.BarScroll;
                lastCatalogStructureSig = structSig;
                catalogListBox.ClearChildren();
                catalogRowCache.Clear();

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
                            AddCatalogCategoryHeader(
                                dKey,
                                rowW,
                                catHdrH,
                                TextManager.Get("MapEntityCategory." + r.Cat).Fallback(r.Cat.ToString()),
                                grpCount,
                                XeUiPalette.TextCyan,
                                activeDeconCollapsed,
                                hasQuery);
                        }
                    }
                    else
                    {
                        activeDeconCollapsed = false;
                    }
                    prevFavGroup = r.IsFav;
                    if (activeDeconCollapsed) { continue; }

                    var rowFrame = new GUIFrame(new RectTransform(new Point(rowW, rowH), catalogListBox.Content.RectTransform, isFixedSize: true), "ListBoxElement")
                    {
                        UserData = r.Entry.Key,
                        Selected = selectedDeconstructKey == r.Entry.Key
                    };
                    XeUiKit.SetClippedRowToolTip(rowFrame, catalogListBox, BuildCatalogRowTooltip(r.Prefab, null, true, r.Entry.TotalCount));

                    var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.965f, 0.86f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                    {
                        Stretch = true,
                        RelativeSpacing = 0.015f,
                        CanBeFocused = false
                    };

                    var sprite = r.Prefab.InventoryIcon ?? r.Prefab.Sprite;
                    new GUIImage(new RectTransform(new Vector2(0.90f, 0.90f), rowLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), sprite, scaleToFit: true)
                    {
                        CanBeFocused = false,
                        Color = r.Prefab.InventoryIcon != null ? r.Prefab.InventoryIconColor : r.Prefab.SpriteColor
                    };

                    var starImg = new GUIImage(new RectTransform(new Vector2(0.56f, 0.56f), rowLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), XeRuleIconHelper.GetStarIconSprite(), scaleToFit: true)
                    {
                        CanBeFocused = false,
                        Color = XeRuleIconHelper.GoldActive,
                        Visible = r.IsFav,
                        IgnoreLayoutGroups = !r.IsFav
                    };

                    string qSuffix = r.Entry.Key.Quality > 0 ? $" Q{r.Entry.Key.Quality}" : string.Empty;
                    string vSuffix = r.Entry.Key.HasVariant ? " *" : string.Empty;
                    var leftLbl = new GUITextBlock(new RectTransform(new Vector2(0.66f, 1f), rowLayout.RectTransform), $"{r.Name}{qSuffix}{vSuffix}", GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
                    {
                        Padding = Vector4.Zero,
                        AutoScaleHorizontal = true,
                        CanBeFocused = false
                    };

                    var stockLbl = new GUITextBlock(new RectTransform(new Vector2(0.02f, 1f), rowLayout.RectTransform), string.Empty, GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.CenterRight)
                    {
                        Padding = Vector4.Zero,
                        CanBeFocused = false
                    };

                    var rightLbl = new GUITextBlock(new RectTransform(new Vector2(0.22f, 1f), rowLayout.RectTransform), $"\u00d7{r.Entry.TotalCount}", Color.LightCyan, GUIStyle.SmallFont, Alignment.CenterRight)
                    {
                        Padding = Vector4.Zero,
                        AutoScaleHorizontal = true,
                        CanBeFocused = false
                    };
                    var dummyDot = new GUIFrame(new RectTransform(Point.Zero, rowLayout.RectTransform, isFixedSize: true), style: null)
                    {
                        Visible = false,
                        IgnoreLayoutGroups = true,
                        CanBeFocused = false
                    };
                    catalogRowCache.Add((rowFrame, starImg, leftLbl, null, stockLbl, dummyDot, rightLbl));
                }

                if (rows.Count == 0)
                {
                    new GUITextBlock(new RectTransform(new Point(rowW, rowH * 2), catalogListBox.Content.RectTransform, isFixedSize: true), TextManager.Get("noitemsheader").Fallback("No items"), GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.Center)
                    {
                        CanBeFocused = false
                    };
                }

                XeUiKit.FlushListBox(catalogListBox, prevScroll);
                return;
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

                var structSb = new StringBuilder(matchedRules.Count * 16 + 24);
                structSb.Append("RULES|").Append(rowW).Append('|');
                for (int i = 0; i < matchedRules.Count; i++)
                {
                    structSb.Append(matchedRules[i].Rule.RuleId).Append(':').Append(matchedRules[i].Rule.TargetIdentifier.Value).Append(':').Append(matchedRules[i].IsFav ? '1' : '0').Append(';');
                }
                string structSig = structSb.ToString();

                if (matchedRules.Count > 0 &&
                    string.Equals(structSig, lastCatalogStructureSig, StringComparison.Ordinal) &&
                    catalogRowCache.Count == matchedRules.Count)
                {
                    for (int i = 0; i < matchedRules.Count; i++)
                    {
                        var (rule, _, itemName, kindTag, isFav) = matchedRules[i];
                        var cached = catalogRowCache[i];
                        cached.Frame.UserData = rule;
                        cached.Frame.Selected = selectedRuleId == rule.RuleId;
                        cached.StarIcon.Visible = isFav;
                        cached.StarIcon.IgnoreLayoutGroups = !isFav;
                        string countStr = rule.Kind switch
                        {
                            XeAutoRuleKind.MaintainStock => $"{rule.CurrentCount}/{rule.TargetCount}",
                            XeAutoRuleKind.AutoRefill => $"≤{currentState?.AutoRefillThresholdPct ?? 99}%:{rule.CurrentCount}",
                            _ => $"{rule.CurrentCount}/{rule.TargetCount}"
                        };
                        cached.LeftLabel.Text = $"{kindTag}  {itemName} ({countStr})";
                        var (statusText, statusColor) = FormatAutoRuleStatus(rule.Status, rule.Kind);
                        cached.RightLabel.Text = statusText;
                        cached.RightLabel.TextColor = statusColor;
                    }
                    return;
                }

                float prevScroll = catalogListBox.BarScroll;
                lastCatalogStructureSig = structSig;
                catalogListBox.ClearChildren();
                catalogRowCache.Clear();

                for (int i = 0; i < matchedRules.Count; i++)
                {
                    var (rule, prefab, itemName, kindTag, isFav) = matchedRules[i];
                    var rowFrame = new GUIFrame(new RectTransform(new Point(rowW, rowH), catalogListBox.Content.RectTransform, isFixedSize: true), "ListBoxElement")
                    {
                        UserData = rule,
                        Selected = selectedRuleId == rule.RuleId
                    };

                    var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.965f, 0.86f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                    {
                        Stretch = true,
                        RelativeSpacing = 0.015f,
                        CanBeFocused = false
                    };

                    var sprite = prefab?.InventoryIcon ?? prefab?.Sprite;
                    if (sprite != null && prefab != null)
                    {
                        new GUIImage(new RectTransform(new Vector2(0.90f, 0.90f), rowLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), sprite, scaleToFit: true)
                        {
                            CanBeFocused = false,
                            Color = prefab.InventoryIcon != null ? prefab.InventoryIconColor : prefab.SpriteColor
                        };
                    }

                    var starImg = new GUIImage(new RectTransform(new Vector2(0.56f, 0.56f), rowLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), XeRuleIconHelper.GetStarIconSprite(), scaleToFit: true)
                    {
                        CanBeFocused = false,
                        Color = XeRuleIconHelper.GoldActive,
                        Visible = isFav,
                        IgnoreLayoutGroups = !isFav
                    };

                    string countStr = rule.Kind switch
                    {
                        XeAutoRuleKind.MaintainStock => $"{rule.CurrentCount}/{rule.TargetCount}",
                        XeAutoRuleKind.AutoRefill => $"≤{currentState?.AutoRefillThresholdPct ?? 99}%:{rule.CurrentCount}",
                        _ => $"{rule.CurrentCount}/{rule.TargetCount}"
                    };
                    var leftLbl = new GUITextBlock(new RectTransform(new Vector2(0.64f, 1f), rowLayout.RectTransform), $"{kindTag}  {itemName} ({countStr})", GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
                    {
                        Padding = Vector4.Zero,
                        AutoScaleHorizontal = true,
                        CanBeFocused = false
                    };

                    var stockLbl = new GUITextBlock(new RectTransform(new Vector2(0.02f, 1f), rowLayout.RectTransform), string.Empty, GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.CenterRight)
                    {
                        Padding = Vector4.Zero,
                        CanBeFocused = false
                    };

                    var (statusText, statusColor) = FormatAutoRuleStatus(rule.Status, rule.Kind);
                    var rightLbl = new GUITextBlock(new RectTransform(new Vector2(0.20f, 1f), rowLayout.RectTransform), statusText, statusColor, GUIStyle.SmallFont, Alignment.CenterRight)
                    {
                        Padding = Vector4.Zero,
                        AutoScaleHorizontal = true,
                        CanBeFocused = false
                    };
                    int rDotSize = Math.Max(7, GUI.IntScale(8f));
                    var statusDot = new GUIFrame(new RectTransform(new Point(rDotSize, rDotSize), rowLayout.RectTransform, Anchor.CenterRight, isFixedSize: true), style: null)
                    {
                        Color = statusColor,
                        CanBeFocused = false
                    };
                    catalogRowCache.Add((rowFrame, starImg, leftLbl, null, stockLbl, statusDot, rightLbl));
                }

                if (matchedRules.Count == 0)
                {
                    new GUITextBlock(new RectTransform(new Point(rowW, rowH * 2), catalogListBox.Content.RectTransform, isFixedSize: true), TextManager.Get("xe.craft.autorule.emptyshort").Fallback("No custom rules"), GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.Center)
                    {
                        CanBeFocused = false
                    };
                }

                XeUiKit.FlushListBox(catalogListBox, prevScroll);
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
