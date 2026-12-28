#if CLIENT
using System;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace XenoEnergistics.UI
{
    public static partial class XeFabricatorBridge
    {
        /// <summary>
        /// Pure reusable builder for the compact 5-element Fabricator Input header strip:
        /// [XE] [↓] [⇓] [★] [⚙]. Called by both live injection and XeUiPreview.
        /// </summary>
        public static InputBarRefs BuildInputBar(
            RectTransform hostParent,
            Action onPull,
            Action onReturnInput,
            Action onToggleFav,
            Action onToggleAutoPopover,
            int hostHeightPx = 0,
            int rightInsetPx = 0,
            bool anchoredToTitleRow = true)
        {
            XeVanillaMachineUiHelper.ComputeTitleStripMetrics(
                hostHeightPx,
                GUI.Scale,
                buttonCount: 4,
                out int btnSz,
                out int iconSz,
                out int gap,
                out int totalW);

            var strip = new GUILayoutGroup(
                new RectTransform(
                    new Point(totalW, btnSz),
                    hostParent,
                    anchoredToTitleRow ? Anchor.CenterRight : Anchor.TopRight,
                    isFixedSize: true)
                {
                    AbsoluteOffset = anchoredToTitleRow
                        ? new Point(rightInsetPx, 0)
                        : new Point(GUI.IntScale(14f), GUI.IntScale(28f))
                },
                isHorizontal: true,
                Anchor.CenterLeft)
            {
                Stretch = false,
                AbsoluteSpacing = gap,
                IgnoreLayoutGroups = true,
                CanBeFocused = true
            };

            var xeIcon = new GUIImage(
                new RectTransform(new Point(iconSz, iconSz), strip.RectTransform, Anchor.CenterLeft, isFixedSize: true),
                XeRuleIconHelper.GetXeHeaderIconSprite(),
                scaleToFit: true)
            {
                Color = XeUiPalette.AccentTeal,
                CanBeFocused = true,
                ClampMouseRectToParent = false
            };

            var pullBtn = XeUiKit.SquareIconButton(
                strip.RectTransform,
                btnSz,
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.RoleBufferIn),
                string.Empty,
                onPull,
                out var pullIcon,
                normalTint: XeUiPalette.TextIceBright,
                iconScale: 0.78f);
            pullBtn.ClampMouseRectToParent = false;
            XeUiKit.ApplyPrimaryButtonStyle(pullBtn);

            var returnInputBtn = XeUiKit.SquareIconButton(
                strip.RectTransform,
                btnSz,
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.QuickDeposit),
                string.Empty,
                onReturnInput,
                out var returnInputIcon,
                normalTint: XeUiPalette.TextDim,
                iconScale: 0.78f);
            returnInputBtn.ClampMouseRectToParent = false;
            XeUiKit.ApplyAccentToggleStyle(returnInputBtn, active: false);

            var favBtn = XeUiKit.SquareIconButton(
                strip.RectTransform,
                btnSz,
                XeRuleIconHelper.GetStarIconSprite(),
                string.Empty,
                onToggleFav,
                out var favIcon,
                normalTint: XeUiPalette.TextDim,
                iconScale: 0.74f);
            favBtn.ClampMouseRectToParent = false;
            XeUiKit.ApplyAccentToggleStyle(favBtn, active: false);

            var autoBtn = XeUiKit.SquareIconButton(
                strip.RectTransform,
                btnSz,
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ModeAutoRules),
                string.Empty,
                onToggleAutoPopover,
                out var autoIcon,
                normalTint: XeUiPalette.TextDim,
                iconScale: 0.78f);
            autoBtn.ClampMouseRectToParent = false;
            XeUiKit.ApplyAccentToggleStyle(autoBtn, active: false);

            var autoBadge = new GUITextBlock(
                new RectTransform(new Point(Math.Max(12, (int)MathF.Round(btnSz * 0.60f)), Math.Max(9, (int)MathF.Round(btnSz * 0.42f))), autoBtn.RectTransform, Anchor.BottomRight, isFixedSize: true)
                {
                    AbsoluteOffset = new Point(2, 1)
                },
                string.Empty,
                XeUiPalette.TextMintBright,
                GUIStyle.SmallFont,
                Alignment.BottomRight)
            {
                Padding = Vector4.Zero,
                TextScale = 0.70f,
                IgnoreLayoutGroups = true,
                CanBeFocused = false,
                Visible = false
            };

            return new InputBarRefs
            {
                Root = strip,
                XeIcon = xeIcon,
                PullButton = pullBtn,
                PullIcon = pullIcon,
                ReturnInputButton = returnInputBtn,
                ReturnInputIcon = returnInputIcon,
                FavButton = favBtn,
                FavIcon = favIcon,
                AutoButton = autoBtn,
                AutoIcon = autoIcon,
                AutoBadge = autoBadge
            };
        }

        /// <summary>
        /// Pure reusable builder for the single-purpose Auto-Restock Popover,
        /// side-docked outside fab.GuiFrame on GUI.Canvas (mirrors XeCabinetQuickRuleOverlay).
        /// Called by both live gameplay and XeUiPreview offline screenshots.
        /// </summary>
        public static PopoverRefs BuildPopover(
            RectTransform canvasParent,
            Action<int> onAdjustQty,
            Action<string> onSetQtyText,
            Action onSaveRule,
            Action onDeleteRule,
            Action onClosePopover)
        {
            int popW = Math.Max(296, GUI.IntScale(316f));
            int popH = Math.Max(144, GUI.IntScale(154f));
            var popover = new GUIFrame(
                new RectTransform(new Point(popW, popH), canvasParent, isFixedSize: true),
                "GUIFrame")
            {
                CanBeFocused = true
            };

            var body = new GUILayoutGroup(
                new RectTransform(new Vector2(0.93f, 0.87f), popover.RectTransform, Anchor.Center),
                isHorizontal: false,
                Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.045f
            };

            // Row 1: Single clean header ([⟳] Auto-Restock) + square riveted × close button
            var headerRow = new GUILayoutGroup(
                new RectTransform(new Vector2(1f, 0.22f), body.RectTransform),
                isHorizontal: true,
                Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            int titleIconSz = Math.Max(15, GUI.IntScale(16f));
            new GUIImage(
                new RectTransform(new Point(titleIconSz, titleIconSz), headerRow.RectTransform, Anchor.CenterLeft, isFixedSize: true),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ModeAutoRules),
                scaleToFit: true)
            {
                Color = XeUiPalette.AccentTeal,
                CanBeFocused = false
            };
            new GUITextBlock(
                new RectTransform(new Vector2(0.76f, 1f), headerRow.RectTransform),
                TextManager.Get("xe.ui.fab.autorule.title").Fallback("Auto-Restock"),
                XeUiPalette.TextCyan,
                GUIStyle.SubHeadingFont,
                Alignment.CenterLeft)
            {
                Padding = Vector4.Zero,
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            var closeBtn = XeUiKit.Init(XeUiKit.CreateButton(
                new RectTransform(new Vector2(0.11f, 1f), headerRow.RectTransform),
                "×",
                Alignment.Center,
                "GUIButtonSmallFreeScale"), _w =>
            {
                _w.OnClicked = (_, _) => { onClosePopover(); return true; };
            });
            closeBtn.TextBlock.Padding = Vector4.Zero;

            // Row 2: InnerFrameDark card with status line + unified -10 / -1 / [Qty] / +1 / +10 bar
            var card = new GUIFrame(
                new RectTransform(new Vector2(1f, 0.49f), body.RectTransform),
                "InnerFrameDark")
            {
                OutlineColor = XeUiPalette.WithAlpha(XeUiPalette.BorderTeal, 170),
                CanBeFocused = false
            };

            var cardCol = new GUILayoutGroup(
                new RectTransform(new Vector2(0.94f, 0.84f), card.RectTransform, Anchor.Center),
                isHorizontal: false,
                Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.12f
            };

            var statusRow = new GUILayoutGroup(
                new RectTransform(new Vector2(1f, 0.38f), cardCol.RectTransform),
                isHorizontal: true,
                Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            int hdrIconSz = Math.Max(14, GUI.IntScale(15f));
            var popXeIcon = new GUIImage(
                new RectTransform(new Point(hdrIconSz, hdrIconSz), statusRow.RectTransform, Anchor.CenterLeft, isFixedSize: true),
                XeRuleIconHelper.GetXeHeaderIconSprite(),
                scaleToFit: true)
            {
                Color = XeUiPalette.AccentTeal,
                CanBeFocused = false
            };
            var popStatusText = new GUITextBlock(
                new RectTransform(new Vector2(0.68f, 1f), statusRow.RectTransform),
                TextManager.Get("xe.ui.fab.status.select").Fallback("Select a recipe to view XE stock"),
                XeUiPalette.TextSecondary,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                Padding = Vector4.Zero,
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            var popStockText = new GUITextBlock(
                new RectTransform(new Vector2(0.25f, 1f), statusRow.RectTransform),
                string.Empty,
                XeUiPalette.TextCyan,
                GUIStyle.SmallFont,
                Alignment.CenterRight)
            {
                Padding = Vector4.Zero,
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            XeUiKit.CreateQtyStepperBar(
                cardCol.RectTransform,
                "4",
                onAdjustQty,
                onSetQtyText,
                out var qtyBox);

            // Row 3: Flush Save / Delete footer
            var ruleFooterRow = new GUILayoutGroup(
                new RectTransform(new Vector2(1f, 0.22f), body.RectTransform),
                isHorizontal: true,
                Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            var saveBtn = XeUiKit.Init(XeUiKit.CreateButton(
                new RectTransform(new Vector2(0.66f, 1f), ruleFooterRow.RectTransform),
                TextManager.Get("xe.ui.fab.autorule.save").Fallback("Save"),
                Alignment.Center,
                "GUIButtonSmallFreeScale"), _w =>
            {
                _w.OnClicked = (_, _) => { onSaveRule(); return true; };
            });
            saveBtn.TextBlock.Padding = Vector4.Zero;
            saveBtn.TextBlock.AutoScaleHorizontal = true;
            XeUiKit.ApplyPrimaryButtonStyle(saveBtn);

            var delBtn = XeUiKit.Init(XeUiKit.CreateButton(
                new RectTransform(new Vector2(0.32f, 1f), ruleFooterRow.RectTransform),
                TextManager.Get("xe.ui.fab.autorule.delete").Fallback("Delete"),
                Alignment.Center,
                "GUIButtonSmallFreeScale"), _w =>
            {
                _w.OnClicked = (_, _) => { onDeleteRule(); return true; };
            });
            delBtn.TextBlock.Padding = Vector4.Zero;
            delBtn.TextBlock.AutoScaleHorizontal = true;
            XeUiKit.ApplyDangerButtonStyle(delBtn);

            return new PopoverRefs
            {
                Frame = popover,
                PopXeIcon = popXeIcon,
                PopStatusText = popStatusText,
                PopStockText = popStockText,
                QtyTextBox = qtyBox,
                RuleSaveButton = saveBtn,
                RuleDeleteButton = delBtn
            };
        }

        private static void PositionPopoverNearFabricator(Fabricator fab, InputBarRefs bar, GUIFrame popover)
        {
            int w = popover.RectTransform.NonScaledSize.X;
            int h = popover.RectTransform.NonScaledSize.Y;
            int gap = GUI.IntScale(8f);
            int screenW = GameMain.GraphicsWidth;
            int screenH = GameMain.GraphicsHeight;

            int anchorTop = bar.Root.Rect.Height > 0
                ? bar.Root.Rect.Top
                : (fab.GuiFrame?.Rect.Top ?? 8);

            if (fab.GuiFrame is { Rect: var r } && r.Width > 0)
            {
                if (r.Right + gap + w <= screenW - 8)
                {
                    int x = r.Right + gap;
                    int y = Math.Clamp(anchorTop, 8, Math.Max(8, screenH - h - 8));
                    popover.RectTransform.AbsoluteOffset = new Point(x, y);
                    return;
                }
                if (r.Left - gap - w >= 8)
                {
                    int x = r.Left - gap - w;
                    int y = Math.Clamp(anchorTop, 8, Math.Max(8, screenH - h - 8));
                    popover.RectTransform.AbsoluteOffset = new Point(x, y);
                    return;
                }
            }

            if (bar.Root.Rect.Width > 0)
            {
                // On narrow screens where both left and right are tight, dock right-aligned BELOW the top-right title strip.
                int x = Math.Clamp(bar.Root.Rect.Right - w, 8, Math.Max(8, screenW - w - 8));
                int y = Math.Clamp(bar.Root.Rect.Bottom + gap, 8, Math.Max(8, screenH - h - 8));
                popover.RectTransform.AbsoluteOffset = new Point(x, y);
            }
            else
            {
                XeVanillaMachineUiHelper.PositionPopoverNearRect(popover, fab.GuiFrame?.Rect ?? Rectangle.Empty, alignBottom: false);
            }
        }

        private static void ToggleAutoRulePopover(Fabricator fab, OverlayState state)
        {
            if (ReferenceEquals(activePopoverFab, fab) && activePopover != null)
            {
                ClosePopover();
                SyncBarVisuals(fab, state);
                return;
            }
            if (state.Bar == null) { return; }
            if (SelectedItemField?.GetValue(fab) is not FabricationRecipe recipe || recipe.TargetItem == null) { return; }

            ClosePopover();
            var existing = FindMaintainStockRule(state, recipe.TargetItem.Identifier);
            state.EditTargetCount = existing?.TargetCount ?? Math.Max(1, recipe.Amount * Math.Clamp(fab.AmountToFabricate, 1, 99));

            activePopoverFab = fab;
            activePopover = BuildPopover(
                GUI.Canvas,
                onAdjustQty: delta =>
                {
                    state.EditTargetCount = Math.Clamp(state.EditTargetCount + delta, 1, 9999);
                    if (activePopover != null) { SyncPopoverVisuals(fab, state, activePopover); }
                },
                onSetQtyText: raw =>
                {
                    if (int.TryParse(raw.Trim(), out int parsed))
                    {
                        state.EditTargetCount = Math.Clamp(parsed, 1, 9999);
                    }
                    if (activePopover != null) { SyncPopoverVisuals(fab, state, activePopover); }
                },
                onSaveRule: () => SaveAutoRule(fab, state),
                onDeleteRule: () => DeleteAutoRule(fab, state),
                onClosePopover: () =>
                {
                    ClosePopover();
                    SyncBarVisuals(fab, state);
                });

            PositionPopoverNearFabricator(fab, state.Bar, activePopover.Frame);
            SyncPopoverVisuals(fab, state, activePopover);
            popoverJustOpened = true;
            SyncBarVisuals(fab, state);
        }

        private static void SyncBarVisuals(Fabricator fab, OverlayState state)
        {
            var bar = state.Bar;
            if (bar == null) { return; }

            bool popoverOpenForThis = ReferenceEquals(activePopoverFab, fab) && activePopover != null;

            if (!state.CachedOnline)
            {
                string offline = TextManager.Get("xe.ui.fab.status.offline").Fallback("Offline").Value;
                bar.XeIcon.Color = XeUiPalette.StatusRed;
                state.XeCanPullForBatch = false;
                XeVanillaMachineUiHelper.ApplyIconButtonState(bar.PullButton, bar.PullIcon, enabled: false, primary: true);
                XeVanillaMachineUiHelper.ApplyIconButtonState(bar.ReturnInputButton, bar.ReturnInputIcon, enabled: false, primary: false);
                XeVanillaMachineUiHelper.ApplyIconButtonState(bar.FavButton, bar.FavIcon, enabled: false, primary: false);
                bar.AutoButton.Enabled = false;
                bar.AutoBadge.Visible = false;
                bar.AutoIcon.Color = XeUiPalette.TextDim;
                ClearActivateTooltipIfApplied(fab, state);
                if (!string.Equals(state.LastTipSig, "OFFLINE", StringComparison.Ordinal))
                {
                    state.LastTipSig = "OFFLINE";
                    var tip = RichString.Rich($"{XeUiPalette.FormatTitle("XE")}{XeUiPalette.MetricSep}‖color:#ff7a5c‖{offline}‖color:end‖");
                    bar.XeIcon.ToolTip = tip;
                    bar.PullButton.ToolTip = tip;
                    bar.ReturnInputButton.ToolTip = tip;
                    bar.AutoButton.ToolTip = tip;
                }
                return;
            }

            var recipe = SelectedItemField?.GetValue(fab) as FabricationRecipe;
            bool hasInputItems = fab.InputContainer?.Inventory != null && !fab.InputContainer.Inventory.IsEmpty();
            bool canReturnInput = !fab.IsActive && hasInputItems;
            XeVanillaMachineUiHelper.ApplyIconButtonState(bar.ReturnInputButton, bar.ReturnInputIcon, enabled: canReturnInput, primary: false, activeTint: XeUiPalette.TextCyan);

            if (recipe == null || recipe.RecipeHash == 0 || recipe.TargetItem == null)
            {
                string selectMsg = TextManager.Get("xe.ui.fab.status.select").Fallback("Select a recipe to view XE stock").Value;
                bar.XeIcon.Color = XeUiPalette.TextMutedGray;
                state.XeCanPullForBatch = false;
                XeVanillaMachineUiHelper.ApplyIconButtonState(bar.PullButton, bar.PullIcon, enabled: false, primary: true);
                XeVanillaMachineUiHelper.ApplyIconButtonState(bar.FavButton, bar.FavIcon, enabled: false, primary: false);
                bar.AutoButton.Enabled = false;
                bar.AutoBadge.Visible = false;
                bar.AutoIcon.Color = XeUiPalette.TextDim;
                ClearActivateTooltipIfApplied(fab, state);
                string selSig = $"NONE|{canReturnInput}";
                if (!string.Equals(state.LastTipSig, selSig, StringComparison.Ordinal))
                {
                    state.LastTipSig = selSig;
                    var tip = RichString.Rich($"{XeUiPalette.FormatTitle("XE")}\n‖color:#a5b6ba‖{selectMsg}‖color:end‖");
                    bar.XeIcon.ToolTip = tip;
                    bar.PullButton.ToolTip = tip;
                    bar.AutoButton.ToolTip = tip;
                    bar.FavButton.ToolTip = tip;
                    bar.ReturnInputButton.ToolTip = RichString.Rich(
                        $"{XeUiPalette.FormatTitle(TextManager.Get("xe.ui.fab.returninput").Fallback("Return Input").Value)}\n" +
                        $"‖color:#c8d6dc‖{TextManager.Get("xe.ui.fab.returninput.tip").Fallback("Return all safe items in input slots to the online XE network").Value}‖color:end‖");
                }
                return;
            }

            int desiredCycles = Math.Clamp(fab.AmountToFabricate, 1, 99);
            ComputeRecipeStatus(fab, state, recipe, desiredCycles,
                out _, out bool subCraftable, out bool canPullForBatch, out bool inputFitsFullBatch,
                out string statusMsg, out Color statusClr, out string statusHex, out int targetStock);

            state.XeCanPullForBatch = canPullForBatch;
            state.XeSubCraftableSelected = !canPullForBatch && subCraftable;
            bar.XeIcon.Color = statusClr;
            XeVanillaMachineUiHelper.ApplyIconButtonState(bar.PullButton, bar.PullIcon, enabled: canPullForBatch, primary: true);

            // Make vanilla Create (N) button directly clickable for BOTH XE direct pull-and-craft
            // AND XE recursive sub-crafting (using vanilla AmountToFabricate stepper!)
            if (fab.ActivateButton != null)
            {
                if (!fab.IsActive && !state.VanillaCanCraftSelected && (canPullForBatch || state.XeSubCraftableSelected))
                {
                    fab.ActivateButton.Enabled = true;
                    state.AppliedActivateTooltip = true;
                }
                else
                {
                    ClearActivateTooltipIfApplied(fab, state);
                }
            }

            // Quick Favorite star synced with XE Terminal PinnedFilterIds
            ushort favTermId = ResolveFavoriteTerminalId(fab);
            bool isFav = IsTargetFavorited(favTermId, recipe.TargetItem.Identifier);
            bar.FavButton.Enabled = favTermId != 0;
            XeUiKit.ApplyAccentToggleStyle(bar.FavButton, active: isFav);
            bar.FavIcon.Color = isFav ? XeRuleIconHelper.GoldActive : (favTermId != 0 ? XeUiPalette.TextDim : XeUiPalette.WithAlpha(XeUiPalette.TextMutedGray, 110));

            // Automation popover button
            bar.AutoButton.Enabled = true;
            var rule = FindMaintainStockRule(state, recipe.TargetItem.Identifier);
            bool hasRule = rule.HasValue;
            bool highlightAuto = (hasRule && rule!.Value.Enabled) || popoverOpenForThis;
            XeUiKit.ApplyAccentToggleStyle(bar.AutoButton, active: highlightAuto);
            bar.AutoIcon.Color = highlightAuto ? XeUiPalette.TextMintBright : XeUiPalette.TextDim;
            if (hasRule)
            {
                bar.AutoBadge.Text = rule!.Value.TargetCount > 99 ? "99+" : rule.Value.TargetCount.ToString();
                bar.AutoBadge.Visible = true;
            }
            else
            {
                bar.AutoBadge.Visible = false;
            }

            // Signature-cached RichString.Rich tooltips (zero per-frame allocations)
            string tipSig = $"{recipe.RecipeHash}|{statusMsg}|{targetStock}|{canPullForBatch}|{inputFitsFullBatch}|{state.XeSubCraftableSelected}|{desiredCycles}|{canReturnInput}|{favTermId}|{isFav}|{hasRule}|{(hasRule ? rule!.Value.TargetCount : 0)}|{popoverOpenForThis}";
            if (!string.Equals(state.LastTipSig, tipSig, StringComparison.Ordinal))
            {
                state.LastTipSig = tipSig;
                string stockLbl = TextManager.GetWithVariable("xe.ui.fab.stock", "%1", targetStock.ToString()).Fallback($"Stock {targetStock}").Value;
                string metricLine = $"‖color:{statusHex}‖{statusMsg}‖color:end‖{XeUiPalette.MetricSep}‖color:#87dceb‖{stockLbl}‖color:end‖";

                bar.XeIcon.ToolTip = RichString.Rich($"{XeUiPalette.FormatTitle("XE")}\n{metricLine}");

                string pullTitle = TextManager.Get("xe.ui.fabpull").Fallback("XE Pull").Value;
                string pullHint = TextManager.GetWithVariable("xe.ui.fab.pull.hint", "%1", desiredCycles.ToString())
                    .Fallback($"Click: pull {desiredCycles}x ingredients into input slots").Value;
                string directHint = TextManager.Get("xe.ui.fab.direct.hint").Fallback("Click Create below to pull from XE & craft directly").Value;
                string spaceLine = (canPullForBatch && !inputFitsFullBatch)
                    ? $"\n‖color:#f2c44d‖{TextManager.Get("xe.msg.fabinputfull").Fallback("Input slots full — cannot fit ingredients").Value}‖color:end‖"
                    : string.Empty;
                bar.PullButton.ToolTip = RichString.Rich(
                    $"{XeUiPalette.FormatTitle(pullTitle)}\n{metricLine}\n" +
                    $"‖color:#c8d6dc‖{pullHint}‖color:end‖{spaceLine}\n" +
                    $"‖color:#8ba3ad‖{directHint}‖color:end‖");

                if (state.AppliedActivateTooltip && fab.ActivateButton != null)
                {
                    if (state.XeSubCraftableSelected)
                    {
                        string subHint = TextManager.GetWithVariable("xe.ui.fab.craft.tip", "%1", desiredCycles.ToString())
                            .Fallback($"Queue {desiredCycles}x recursive craft via XE automation").Value;
                        fab.ActivateButton.ToolTip = RichString.Rich($"{XeUiPalette.FormatTitle("XE")}\n{metricLine}\n‖color:#4cd4f0‖{subHint}‖color:end‖");
                    }
                    else
                    {
                        fab.ActivateButton.ToolTip = RichString.Rich($"{XeUiPalette.FormatTitle("XE")}\n{metricLine}\n‖color:#8ba3ad‖{directHint}‖color:end‖");
                    }
                }

                string retTitle = TextManager.Get("xe.ui.fab.returninput").Fallback("Return Input").Value;
                string retDesc = TextManager.Get("xe.ui.fab.returninput.tip").Fallback("Return all safe items in input slots to the online XE network").Value;
                bar.ReturnInputButton.ToolTip = RichString.Rich($"{XeUiPalette.FormatTitle(retTitle)}\n‖color:#c8d6dc‖{retDesc}‖color:end‖");

                string favTitle = TextManager.Get("xe.ui.fab.fav.title").Fallback("Quick Favorite").Value;
                string favState = isFav
                    ? $"‖color:#ebd080‖★ {TextManager.Get("xe.ui.fab.fav.on").Fallback("Favorited (synced with XE Terminal)").Value}‖color:end‖"
                    : $"‖color:#a5b6ba‖{TextManager.Get("xe.ui.fab.fav.off").Fallback("Not favorited (click to pin in XE Terminal)").Value}‖color:end‖";
                bar.FavButton.ToolTip = RichString.Rich($"{XeUiPalette.FormatTitle(favTitle)}\n{favState}");

                string autoTitle = TextManager.Get("xe.ui.fab.autorule.title").Fallback("Auto-Restock").Value;
                string autoHint = TextManager.Get("xe.ui.fab.auto.hint").Fallback("Click to open auto-restock settings").Value;
                string ruleLine = hasRule
                    ? $"\n{XeUiPalette.FormatMetric(autoTitle, rule!.Value.TargetCount.ToString(), "#6ee8a5")}"
                    : string.Empty;
                bar.AutoButton.ToolTip = RichString.Rich($"{XeUiPalette.FormatTitle(autoTitle)}{ruleLine}\n‖color:#c8d6dc‖{autoHint}‖color:end‖");
            }
        }

        private static void SyncPopoverVisuals(Fabricator fab, OverlayState state, PopoverRefs pop)
        {
            if (!pop.QtyTextBox.Selected)
            {
                string txt = state.EditTargetCount.ToString();
                if (!string.Equals(pop.QtyTextBox.Text, txt, StringComparison.Ordinal))
                {
                    pop.QtyTextBox.Text = txt;
                }
            }

            var recipe = SelectedItemField?.GetValue(fab) as FabricationRecipe;
            if (!state.CachedOnline || recipe == null || recipe.RecipeHash == 0 || recipe.TargetItem == null)
            {
                pop.RuleSaveButton.Enabled = false;
                pop.RuleDeleteButton.Enabled = false;
                return;
            }

            int desiredCycles = Math.Clamp(fab.AmountToFabricate, 1, 99);
            ComputeRecipeStatus(fab, state, recipe, desiredCycles,
                out _, out _, out _, out _,
                out string statusMsg, out Color statusClr, out _, out int targetStock);

            pop.PopXeIcon.Color = statusClr;
            pop.PopStatusText.Text = statusMsg;
            pop.PopStatusText.TextColor = statusClr;
            pop.PopStockText.Text = TextManager.GetWithVariable("xe.ui.fab.stock", "%1", targetStock.ToString()).Fallback($"Stock {targetStock}").Value;

            pop.RuleSaveButton.Enabled = true;
            pop.RuleDeleteButton.Enabled = FindMaintainStockRule(state, recipe.TargetItem.Identifier).HasValue;
        }

        private static void ClearActivateTooltipIfApplied(Fabricator fab, OverlayState state)
        {
            if (state.AppliedActivateTooltip && fab.ActivateButton != null)
            {
                fab.ActivateButton.ToolTip = string.Empty;
                state.AppliedActivateTooltip = false;
            }
        }
    }
}
#endif
