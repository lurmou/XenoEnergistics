#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using XenoEnergistics.Api;
using XenoEnergistics.Automation;
using XenoEnergistics.Core;
using XenoEnergistics.Protocol;
using XenoEnergistics.Storage;

namespace XenoEnergistics.UI
{
    public static partial class XeFabricatorBridge
    {
        private static void RefreshStockSnapshot(Fabricator fab, OverlayState state)
        {
            state.UsableStock.Clear();
            state.TotalStock.Clear();
            state.SupportedMachines.Clear();

            if (Authority.IsServerAuthority && state.CachedGridId != 0 && XeServices.Storage != null)
            {
                var usable = XeServices.Storage.GetUsableItemCountsByIdentifier(state.CachedGridId, excludeAiLocked: false);
                foreach (var kv in usable) { state.UsableStock[kv.Key] = kv.Value; }
                var total = XeServices.Storage.GetTotalItemCountsByIdentifier(state.CachedGridId, excludeAiLocked: false);
                foreach (var kv in total) { state.TotalStock[kv.Key] = kv.Value; }
                if (XeServices.Automation != null)
                {
                    foreach (var m in XeServices.Automation.GetGridSupportedFabricatorIds(state.CachedGridId))
                    {
                        state.SupportedMachines.Add(m);
                    }
                }
                return;
            }

            if (Authority.IsClientOnly)
            {
                if (XeApi.ActiveTerminalId != 0 && TerminalViewModel.TryGetSession(XeApi.ActiveTerminalId, out var vm))
                {
                    vm.GetUsableCountsByIdentifier(state.UsableStock, excludeAiLocked: false);
                    vm.GetTotalCountsByIdentifier(state.TotalStock, excludeAiLocked: false);
                }
                if (state.TotalStock.Count == 0)
                {
                    var synced = XeApi.GetPlayerAccessibleItemCounts();
                    for (int i = 0; i < synced.Count; i++)
                    {
                        var e = synced[i];
                        state.TotalStock[e.Identifier] = e.TotalCount;
                        state.UsableStock[e.Identifier] = e.UsableCount;
                    }
                    XeApi.RequestClientAccessibleStockRefresh();
                }
                if (!fab.Item.Prefab.Identifier.IsEmpty)
                {
                    state.SupportedMachines.Add(fab.Item.Prefab.Identifier);
                }
            }
        }

        private static XeNetAutoRuleEntry? FindMaintainStockRule(OverlayState state, Identifier targetId)
        {
            if (targetId.IsEmpty || state.AutoRules.Length == 0) { return null; }
            for (int i = 0; i < state.AutoRules.Length; i++)
            {
                var r = state.AutoRules[i];
                if (r.Kind == XeAutoRuleKind.MaintainStock && r.TargetIdentifier == targetId)
                {
                    return r;
                }
            }
            return null;
        }

        private static void ComputeRecipeStatus(
            Fabricator fab,
            OverlayState state,
            FabricationRecipe recipe,
            int requestedCycles,
            out int directCycles,
            out bool subCraftable,
            out bool canPullForBatch,
            out bool inputFitsFullBatch,
            out string statusMsg,
            out Color statusClr,
            out string statusHex,
            out int targetStock)
        {
            targetStock = state.TotalStock.TryGetValue(recipe.TargetIdentifierOrEmpty(), out int ts) ? ts : 0;
            directCycles = 0;
            subCraftable = false;
            string firstMissing = string.Empty;

            if (XeRecipeCatalog.TryGetSpec(recipe.RecipeHash, out var spec))
            {
                directCycles = XeCraftingPlanner.ComputeDirectCraftableCycles(spec, state.TotalStock, state.UsableStock, maxCycles: Math.Max(1, requestedCycles));
                if (directCycles <= 0)
                {
                    var byTarget = XeRecipeCatalog.GetSpecsByTarget();
                    if (XeCraftingPlanner.CanAnyMissingIngredientBeSubCrafted(spec, byTarget, state.TotalStock, state.SupportedMachines, state.UsableStock))
                    {
                        var plan = XeCraftingPlanner.PlanCraft(spec, requestedCycles, byTarget, state.TotalStock, state.SupportedMachines, usableOnlyStock: state.UsableStock);
                        subCraftable = plan.CanCraft;
                    }
                    firstMissing = FormatFirstMissingSummary(spec, requestedCycles, state.UsableStock);
                }
            }

            EvaluateBatchPullState(
                fab,
                recipe,
                requestedCycles,
                state.UsableStock,
                out bool needsPullForBatch,
                out bool xeCanSupplyNextCycle,
                out inputFitsFullBatch);

            canPullForBatch = !fab.IsActive && needsPullForBatch && xeCanSupplyNextCycle;

            if (directCycles >= requestedCycles || (!needsPullForBatch && state.VanillaCanCraftSelected) || canPullForBatch)
            {
                statusMsg = TextManager.Get("xe.ui.fab.status.ready").Fallback("Ready").Value;
                statusClr = XeUiPalette.StatusGreen;
                statusHex = "#6ee8a5";
            }
            else if (subCraftable)
            {
                statusMsg = TextManager.Get("xe.ui.fab.status.subcraft").Fallback("Sub-craft Ready").Value;
                statusClr = XeUiPalette.AccentCyanBright;
                statusHex = "#4cd4f0";
            }
            else
            {
                statusMsg = string.IsNullOrEmpty(firstMissing)
                    ? TextManager.Get("xe.ui.fab.status.select").Fallback("Select a recipe to view XE stock").Value
                    : TextManager.GetWithVariable("xe.ui.fab.status.missing", "%1", firstMissing).Fallback($"Short: {firstMissing}").Value;
                statusClr = directCycles > 0 ? XeUiPalette.StatusAmber : XeUiPalette.StatusCoral;
                statusHex = directCycles > 0 ? "#f2c44d" : "#f07660";
            }
        }

        private static void EvaluateBatchPullState(
            Fabricator fab,
            FabricationRecipe recipe,
            int requestedCycles,
            IReadOnlyDictionary<Identifier, int> usableStock,
            out bool needsPullForBatch,
            out bool xeCanSupplyNextCycle,
            out bool inputFitsFullBatch)
        {
            needsPullForBatch = false;
            xeCanSupplyNextCycle = false;
            inputFitsFullBatch = true;

            var inv = fab.InputContainer?.Inventory;
            if (inv == null || recipe.RequiredItems.Length == 0) { return; }
            if (recipe.RequiresRecipe && recipe.TargetItem != null &&
                !VanillaFabricatorAdapter.AnyCrewHasRecipe(Character.Controlled, recipe.TargetItem))
            {
                return;
            }

            int safeReq = Math.Clamp(requestedCycles, 1, 99);
            int currentCompleteCycles = safeReq;
            int freeSlots = 0;
            for (int s = 0; s < inv.Capacity; s++)
            {
                if (inv.GetItemAt(s) == null) { freeSlots++; }
            }

            for (int r = 0; r < recipe.RequiredItems.Length; r++)
            {
                var req = recipe.RequiredItems[r];
                TmpCondsBuffer.Clear();
                for (int s = 0; s < inv.Capacity; s++)
                {
                    foreach (var it in inv.GetItemsAt(s))
                    {
                        if (it != null && !it.Removed && req.MatchesItem(it))
                        {
                            TmpCondsBuffer.Add(it.ConditionPercentage);
                        }
                    }
                }

                int missingForBatch = XeStorageService.ComputeMissingFabricatorIngredientCount(
                    req.Amount,
                    safeReq,
                    req.MinCondition,
                    req.UseCondition,
                    TmpCondsBuffer);
                if (missingForBatch > 0)
                {
                    needsPullForBatch = true;
                    int satisfiedCycles = Math.Max(0, (req.Amount * safeReq - missingForBatch) / Math.Max(1, req.Amount));
                    if (satisfiedCycles < currentCompleteCycles) { currentCompleteCycles = satisfiedCycles; }

                    int maxStack = 1;
                    foreach (var pf in req.ItemPrefabs)
                    {
                        if (pf == null) { continue; }
                        int ms = Math.Max(1, pf.GetMaxStackSize(inv));
                        if (ms > maxStack) { maxStack = ms; }
                    }

                    int rem = missingForBatch;
                    for (int s = 0; s < inv.Capacity && rem > 0; s++)
                    {
                        var atSlot = inv.GetItemsAt(s);
                        int count = 0;
                        Item? sample = null;
                        foreach (var it in atSlot)
                        {
                            if (it != null && !it.Removed)
                            {
                                count++;
                                sample ??= it;
                            }
                        }
                        if (sample != null && req.MatchesItem(sample))
                        {
                            int slotMax = Math.Max(1, sample.Prefab.GetMaxStackSize(inv));
                            rem -= Math.Max(0, slotMax - count);
                        }
                    }
                    if (rem > 0)
                    {
                        freeSlots -= (int)Math.Ceiling(rem / (double)maxStack);
                        if (freeSlots < 0)
                        {
                            inputFitsFullBatch = false;
                        }
                    }
                }
            }

            if (!needsPullForBatch) { return; }

            int nextTargetCycles = Math.Min(safeReq, currentCompleteCycles + 1);
            xeCanSupplyNextCycle = true;
            for (int r = 0; r < recipe.RequiredItems.Length; r++)
            {
                var req = recipe.RequiredItems[r];
                TmpCondsBuffer.Clear();
                for (int s = 0; s < inv.Capacity; s++)
                {
                    foreach (var it in inv.GetItemsAt(s))
                    {
                        if (it != null && !it.Removed && req.MatchesItem(it))
                        {
                            TmpCondsBuffer.Add(it.ConditionPercentage);
                        }
                    }
                }

                int missingForNext = XeStorageService.ComputeMissingFabricatorIngredientCount(
                    req.Amount,
                    nextTargetCycles,
                    req.MinCondition,
                    req.UseCondition,
                    TmpCondsBuffer);
                if (missingForNext <= 0) { continue; }

                int haveInXe = 0;
                foreach (var pf in req.ItemPrefabs)
                {
                    if (pf != null && usableStock.TryGetValue(pf.Identifier, out int c))
                    {
                        haveInXe += c;
                    }
                }
                if (haveInXe < missingForNext)
                {
                    xeCanSupplyNextCycle = false;
                    break;
                }
            }
        }

        private static Identifier TargetIdentifierOrEmpty(this FabricationRecipe recipe)
            => recipe.TargetItem?.Identifier ?? Identifier.Empty;

        private static string FormatFirstMissingSummary(XeRecipeSpec spec, int cycles, IReadOnlyDictionary<Identifier, int> usable)
        {
            for (int i = 0; i < spec.Ingredients.Count; i++)
            {
                var ing = spec.Ingredients[i];
                int have = 0;
                for (int a = 0; a < ing.AcceptedIdentifiers.Count; a++)
                {
                    if (usable.TryGetValue(ing.AcceptedIdentifiers[a], out int c)) { have += c; }
                }
                int need = ing.Amount * cycles;
                if (have < need)
                {
                    Identifier id = !ing.DefaultItem.IsEmpty ? ing.DefaultItem : (ing.AcceptedIdentifiers.Count > 0 ? ing.AcceptedIdentifiers[0] : Identifier.Empty);
                    string name = !id.IsEmpty && ItemPrefab.Prefabs.TryGet(id, out var pf) && pf != null ? pf.Name.Value : id.Value;
                    return $"{name} x{need - have}";
                }
            }
            return string.Empty;
        }

        private static void RefreshAvailableOnlyVisibility(Fabricator fab, OverlayState state)
        {
            if (ItemListField?.GetValue(fab) is not GUIListBox itemList || itemList.Content == null)
            {
                return;
            }
            bool availableOnly = (AvailableOnlyTickBoxField?.GetValue(fab) as GUITickBox)?.Selected ?? false;
            if (!availableOnly) { return; }

            string filter = (ItemFilterBoxField?.GetValue(fab) as GUITextBox)?.Text ?? string.Empty;
            MapEntityCategory? category = SelectedItemCategoryField?.GetValue(fab) as MapEntityCategory?;
            bool visibilityChanged = false;

            foreach (var child in itemList.Content.Children)
            {
                if (child.Visible || child.UserData is not FabricationRecipe recipe || recipe.TargetItem == null) { continue; }
                bool matchesFilter = (string.IsNullOrWhiteSpace(filter) || recipe.DisplayName.Contains(filter, StringComparison.OrdinalIgnoreCase)) &&
                                     (!category.HasValue || recipe.TargetItem.Category.HasFlag(category.Value));
                if (!matchesFilter) { continue; }
                if (IsRecipeXeDirectReady(recipe, state))
                {
                    child.Visible = true;
                    visibilityChanged = true;
                }
            }

            if (visibilityChanged)
            {
                itemList.RecalculateChildren();
                itemList.UpdateScrollBarSize();
            }
        }

        private static bool IsRecipeXeDirectReady(FabricationRecipe recipe, OverlayState state)
        {
            if (!state.CachedOnline || recipe.TargetItem == null) { return false; }
            if (recipe.RequiresRecipe && !VanillaFabricatorAdapter.AnyCrewHasRecipe(Character.Controlled, recipe.TargetItem))
            {
                return false;
            }
            return XeRecipeCatalog.TryGetSpec(recipe.RecipeHash, out var spec) &&
                   XeCraftingPlanner.ComputeDirectCraftableCycles(spec, state.TotalStock, state.UsableStock) > 0;
        }

        private static void ApplyVisibleRowXeStyling(Fabricator fab, OverlayState state)
        {
            if (ItemListField?.GetValue(fab) is not GUIListBox itemList || itemList.Content == null)
            {
                return;
            }
            var selectedRecipe = SelectedItemField?.GetValue(fab) as FabricationRecipe;

            foreach (var child in itemList.Content.Children)
            {
                if (!child.Visible || child.UserData is not FabricationRecipe recipe || recipe.TargetItem == null) { continue; }
                if (child.Rect.Bottom < itemList.Rect.Top || child.Rect.Top > itemList.Rect.Bottom) { continue; }

                bool xeReady = IsRecipeXeDirectReady(recipe, state);
                var layout = child.GetChild<GUILayoutGroup>();
                var nameBlock = layout?.GetChild<GUITextBlock>();
                var iconImg = layout?.GetChild<GUIImage>();

                bool vanillaEnabled = nameBlock != null && nameBlock.TextColor.A > 200;
                bool showBadge = xeReady && (recipe == selectedRecipe || !vanillaEnabled);

                if (xeReady && !vanillaEnabled && nameBlock != null)
                {
                    nameBlock.TextColor = XeUiPalette.AccentTeal;
                    if (iconImg != null)
                    {
                        var prefab = recipe.TargetItem;
                        iconImg.Color = iconImg.Sprite == prefab.Sprite ? prefab.SpriteColor : prefab.InventoryIconColor;
                    }
                }

                if (!RowXeBadges.TryGetValue(child, out var badge))
                {
                    if (!showBadge) { continue; }
                    badge = new GUITextBlock(
                        new RectTransform(new Point(GUI.IntScale(24f), GUI.IntScale(16f)), child.RectTransform, Anchor.CenterRight, isFixedSize: true)
                        {
                            AbsoluteOffset = new Point(GUI.IntScale(6f), 0)
                        },
                        "XE",
                        XeUiPalette.AccentCyanBright,
                        GUIStyle.SmallFont,
                        Alignment.CenterRight)
                    {
                        Padding = Vector4.Zero,
                        AutoScaleHorizontal = true,
                        CanBeFocused = false,
                        IgnoreLayoutGroups = true
                    };
                    RowXeBadges.Add(child, badge);
                }
                badge.Visible = showBadge;
            }
        }

        private static void DrawInputStockBadges(SpriteBatch spriteBatch, Fabricator fab, OverlayState state)
        {
            var recipe = (FabricatedItemField?.GetValue(fab) as FabricationRecipe) ?? (SelectedItemField?.GetValue(fab) as FabricationRecipe);
            var inputCont = fab.InputContainer;
            if (recipe == null || inputCont?.Inventory?.visualSlots == null || !state.CachedOnline) { return; }

            var inv = inputCont.Inventory;
            int needCycles = Math.Clamp(fab.AmountToFabricate, 1, 99);
            int slotIdx = 0;
            for (int r = 0; r < recipe.RequiredItems.Length; r++)
            {
                var req = recipe.RequiredItems[r];
                int existing = 0;
                for (int s = 0; s < inv.Capacity; s++)
                {
                    var itemsAt = inv.GetItemsAt(s);
                    foreach (var it in itemsAt)
                    {
                        if (it != null && !it.Removed && req.MatchesItem(it)) { existing++; }
                    }
                }
                int missing = Math.Max(0, req.Amount - existing);
                if (missing <= 0) { continue; }

                while (slotIdx < inv.Capacity && inv.GetItemAt(slotIdx) != null) { slotIdx++; }
                if (slotIdx >= inv.Capacity) { break; }

                int haveInXe = 0;
                foreach (var prefab in req.ItemPrefabs)
                {
                    if (prefab != null && state.UsableStock.TryGetValue(prefab.Identifier, out int c))
                    {
                        haveInXe += c;
                    }
                }

                var slotRect = inv.visualSlots[slotIdx].Rect;
                int needTotal = Math.Max(req.Amount, req.Amount * needCycles);
                DrawInputStockBadge(spriteBatch, slotRect, haveInXe, needTotal);
                slotIdx++;
            }
        }

        /// <summary>
        /// Renders a crisp top-left XE stock badge pill inside a Fabricator ghost input slot.
        /// Shared by both live gameplay and XeUiPreview offline screenshots.
        /// </summary>
        public static void DrawInputStockBadge(SpriteBatch spriteBatch, Rectangle slotRect, int haveInXe, int needTotal)
        {
            string text = haveInXe > 999 ? "999+" : haveInXe.ToString();
            var font = GUIStyle.SmallFont;
            if (font == null) { return; }
            Vector2 sz = font.MeasureString(text);
            int padX = Math.Max(3, GUI.IntScale(3f));
            int padY = Math.Max(1, GUI.IntScale(1f));
            var pill = new Rectangle(
                slotRect.X + 2,
                slotRect.Y + 2,
                (int)MathF.Ceiling(sz.X) + padX * 2,
                (int)MathF.Ceiling(sz.Y) + padY * 2);

            Color fg = haveInXe >= needTotal
                ? XeUiPalette.StatusGreen
                : (haveInXe > 0 ? XeUiPalette.StatusAmber : XeUiPalette.StatusCoral);
            GUI.DrawRectangle(spriteBatch, pill, XeUiPalette.WithAlpha(XeUiPalette.PanelDeep, 220), isFilled: true);
            GUI.DrawRectangle(spriteBatch, pill, XeUiPalette.WithAlpha(fg, 160), isFilled: false);
            font.DrawString(spriteBatch, text, new Vector2(pill.X + padX, pill.Y + padY), fg);
        }
    }
}
#endif
