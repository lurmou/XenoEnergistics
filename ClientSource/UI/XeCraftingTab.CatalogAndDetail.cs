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
    /// <summary>
    /// AE2-inspired Crafting & Deconstruction Terminal tab for XeTerminalComponent:
    /// - Left: categorized, sortable & searchable Craftable Recipe catalog, Deconstructable Storage items & Auto Rules
    /// - Top-Right: recipe header, description, skills, recursive ingredient tree inspector, quantity stepper & dispatch button (0 XP, fixed Q0)
    /// - Bottom-Right: compact production monitor strip & full-width machine/job queue view
    /// </summary>
    public sealed partial class XeCraftingTab
    {

        private void RefreshAll(bool force)
        {
            lastCatalogViewVersion = viewModel.Version;
            viewModel.GetUsableCountsByIdentifier(stockByIdentifier);
            viewModel.GetTotalCountsByIdentifier(totalStockByIdentifier);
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
                new Color(16, 28, 34, 155));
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
                var rows = new List<(XeRecipeSpec Spec, ItemPrefab Prefab, string Name, int Tier, int StockCount, bool IsFav, bool IsUnlocked, int CatOrder, MapEntityCategory Cat)>();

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
                    rows.Add((spec, prefab, name, tier, stockCount, isFav, unlocked, catOrder, primaryCat));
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
                        Color = new Color(125, 150, 160),
                        Visible = hasStock,
                        IgnoreLayoutGroups = !hasStock
                    };
                    var stockLbl = new GUITextBlock(new RectTransform(new Vector2(0.08f, 1f), rowLayout.RectTransform), hasStock ? r.StockCount.ToString() : string.Empty, new Color(145, 174, 184), GUIStyle.SmallFont, Alignment.CenterRight)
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
                            _ => TextManager.GetWithVariables("xe.craft.autorule.deconsummary", ("%1", rule.CurrentCount.ToString()), ("%2", rule.TargetCount.ToString()))
                                .Fallback($"Stock {rule.CurrentCount} / Keep {rule.TargetCount}").Value
                        };
                        cached.LeftLabel.Text = $"{kindTag}  {itemName} ({countStr})";
                        var (statusText, statusColor) = FormatAutoRuleStatus(rule.Status);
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
                        _ => TextManager.GetWithVariables("xe.craft.autorule.deconsummary", ("%1", rule.CurrentCount.ToString()), ("%2", rule.TargetCount.ToString()))
                            .Fallback($"Stock {rule.CurrentCount} / Keep {rule.TargetCount}").Value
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

                    var (statusText, statusColor) = FormatAutoRuleStatus(rule.Status);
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
                            new Color(175, 200, 205)));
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
                                new Color(150, 232, 185)));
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
                    var (statusText, statusColor) = FormatAutoRuleStatus(selectedRule.Status);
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
                        string pendingColorHex = XMLExtensions.ToStringHex(excess > 0 ? GUIStyle.Orange : GUIStyle.Green);
                        desiredRows.Add(new DetailRowSpec(
                            DetailRowKind.ItemCard,
                            selectedRule.TargetIdentifier,
                            itemName,
                            GUIStyle.TextColorBright,
                            TextManager.GetWithVariables("xe.craft.autorule.deconsummary", ("%1", selectedRule.CurrentCount.ToString()), ("%2", selectedRule.TargetCount.ToString()))
                                .Fallback($"Stock {selectedRule.CurrentCount} / Keep {selectedRule.TargetCount}").Value,
                            excess > 0 ? GUIStyle.Orange : GUIStyle.Green));
                        string pendingText = TextManager.GetWithVariables(
                            "xe.craft.autorule.pendingdecon",
                            ("%1", selectedRule.InFlightCount.ToString()),
                            ("%2", excess.ToString()))
                            .Fallback($"Active: {selectedRule.InFlightCount}   Queued / Pending: {excess}").Value;
                        desiredRows.Add(new DetailRowSpec(
                            DetailRowKind.TextLine,
                            Identifier.Empty,
                            $"‖color:{pendingColorHex}‖{pendingText}‖color:end‖",
                            excess > 0 ? GUIStyle.Orange : GUIStyle.Green));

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
                    ? new Color(255, 204, 52, 255)
                    : new Color(120, 138, 140, 105);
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
