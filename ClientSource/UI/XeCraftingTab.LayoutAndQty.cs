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
        private static string GetCraftSortLabel(CraftSortMode sort) => sort switch
        {
            CraftSortMode.Category => TextManager.Get("xe.craft.sort.category").Fallback("Category").Value,
            CraftSortMode.Name => TextManager.Get("xe.craft.sort.name").Fallback("Name").Value,
            CraftSortMode.Stock => TextManager.Get("xe.craft.sort.stock").Fallback("Stock").Value,
            CraftSortMode.Skill => TextManager.Get("xe.craft.sort.skill").Fallback("Skill Requirement").Value,
            CraftSortMode.Price => TextManager.Get("xe.craft.sort.price").Fallback("Price").Value,
            _ => TextManager.Get("xe.craft.sort.craftable").Fallback("Craftable First").Value
        };

        private static string GetDeconSortLabel(DeconSortMode sort) => sort switch
        {
            DeconSortMode.NameAsc => TextManager.Get("xe.craft.sort.name").Fallback("Name").Value,
            DeconSortMode.Category => TextManager.Get("xe.craft.sort.category").Fallback("Category").Value,
            _ => TextManager.Get("xe.craft.sort.stock").Fallback("Stock").Value
        };

        private GUIDropDown CreateCraftSortDropDown(RectTransform parent, float widthFrac)
        {
            var dd = XeUiKit.CreateDropDown(
                new RectTransform(new Vector2(widthFrac, 0.96f), parent, Anchor.CenterLeft),
                elementCount: 6,
                buttonToolTip: GetCraftSortLabel(craftSortMode),
                minListWidthPx: GUI.IntScale(190f));
            foreach (var sort in new[] { CraftSortMode.CraftableFirst, CraftSortMode.Category, CraftSortMode.Name, CraftSortMode.Stock, CraftSortMode.Skill, CraftSortMode.Price })
            {
                string lbl = GetCraftSortLabel(sort);
                if (dd.AddItem(lbl, userData: sort) is GUITextBlock tb) { tb.AutoScaleHorizontal = true; tb.ToolTip = lbl; }
            }
            dd.SelectItem(craftSortMode);
            dd.OnSelected = (_, obj) =>
            {
                if (syncingSortDropDown || obj is not CraftSortMode next || next == craftSortMode) { return true; }
                craftSortMode = next;
                catalogScrollRow = 0;
                UpdateFilterAndSortButtons();
                RefreshCatalog(force: true);
                return true;
            };
            return dd;
        }

        private GUIDropDown CreateDeconSortDropDown(RectTransform parent, float widthFrac)
        {
            var dd = XeUiKit.CreateDropDown(
                new RectTransform(new Vector2(widthFrac, 0.96f), parent, Anchor.CenterLeft),
                elementCount: 3,
                buttonToolTip: GetDeconSortLabel(deconSortMode),
                minListWidthPx: GUI.IntScale(155f));
            foreach (var sort in new[] { DeconSortMode.CountDesc, DeconSortMode.NameAsc, DeconSortMode.Category })
            {
                string lbl = GetDeconSortLabel(sort);
                if (dd.AddItem(lbl, userData: sort) is GUITextBlock tb) { tb.AutoScaleHorizontal = true; tb.ToolTip = lbl; }
            }
            dd.SelectItem(deconSortMode);
            dd.OnSelected = (_, obj) =>
            {
                if (syncingSortDropDown || obj is not DeconSortMode next || next == deconSortMode) { return true; }
                deconSortMode = next;
                catalogScrollRow = 0;
                UpdateFilterAndSortButtons();
                RefreshCatalog(force: true);
                return true;
            };
            return dd;
        }

        private static string GetMachineFilterDisplayName(string filterId)
        {
            if (string.IsNullOrEmpty(filterId))
            {
                return TextManager.Get("xe.craft.machinefilter.all").Fallback("All Machines").Value;
            }
            if (filterId.Equals("fabricator", StringComparison.OrdinalIgnoreCase))
            {
                return TextManager.Get("xe.craft.machinefilter.fab").Fallback("Fabricator").Value;
            }
            if (filterId.Equals("medicalfabricator", StringComparison.OrdinalIgnoreCase))
            {
                return TextManager.Get("xe.craft.machinefilter.med").Fallback("Medical Fabricator").Value;
            }
            if (ItemPrefab.Prefabs.TryGet(filterId.ToIdentifier(), out var prefab) && prefab != null && !string.IsNullOrEmpty(prefab.Name.Value))
            {
                return prefab.Name.Value;
            }
            if (MachineTagDisplayNameCache.TryGetValue(filterId, out var cachedName) && _cachedMachineNameLang == GameSettings.CurrentConfig.Language)
            {
                return cachedName;
            }
            if (_cachedMachineNameLang != GameSettings.CurrentConfig.Language)
            {
                _cachedMachineNameLang = GameSettings.CurrentConfig.Language;
                MachineTagDisplayNameCache.Clear();
            }
            var tagId = filterId.ToIdentifier();
            foreach (var p in ItemPrefab.Prefabs)
            {
                if (p != null && p.Tags.Contains(tagId) && !string.IsNullOrEmpty(p.Name.Value))
                {
                    MachineTagDisplayNameCache[filterId] = p.Name.Value;
                    return p.Name.Value;
                }
            }
            MachineTagDisplayNameCache[filterId] = filterId;
            return filterId;
        }

        private static Sprite? GetMachineFilterSprite(string filterId)
        {
            if (string.IsNullOrEmpty(filterId))
            {
                return XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ViewGrid);
            }
            if (filterId.Equals("fabricator", StringComparison.OrdinalIgnoreCase))
            {
                return XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ModeCraft);
            }
            if (filterId.Equals("medicalfabricator", StringComparison.OrdinalIgnoreCase))
            {
                return XeRuleIconHelper.GetCategoryStyleSprite("Medical") ?? XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ActionPlusRule);
            }
            if (ItemPrefab.Prefabs.TryGet(filterId.ToIdentifier(), out var prefab) && prefab != null)
            {
                return prefab.InventoryIcon ?? prefab.Sprite ?? XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ActionMenu);
            }
            return XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ActionMenu);
        }

        private void UpdateCraftableOnlyButtonVisual()
        {
            if (craftableOnlyBorder != null)
            {
                craftableOnlyBorder.Color = craftableOnly ? XeRuleIconHelper.AllowColor : XeUiPalette.WithAlpha(XeUiPalette.BorderMuted, 200);
            }
            if (craftableOnlyBtn != null)
            {
                craftableOnlyBtn.Selected = craftableOnly;
                craftableOnlyBtn.Color = craftableOnly ? XeUiPalette.WithAlpha(XeUiPalette.SuccessBgDark, 245) : XeUiPalette.WithAlpha(XeUiPalette.PanelCardAlt, 240);
                craftableOnlyBtn.HoverColor = craftableOnly ? XeUiPalette.WithAlpha(XeUiPalette.DividerFaint, 250) : XeUiPalette.WithAlpha(XeUiPalette.ChartGrid, 245);
                craftableOnlyBtn.SelectedColor = XeUiPalette.WithAlpha(XeUiPalette.SuccessBgDark, 245);
                craftableOnlyBtn.OutlineColor = Color.Transparent;
                string title = TextManager.Get("xe.craft.craftableonly").Fallback("Craftable").Value;
                string tip = TextManager.Get("fabricator.onlyshowavailable.tooltip").Value;
                string header = craftableOnly
                    ? $"‖color:#6ee898‖{title}‖color:end‖"
                    : title;
                craftableOnlyBtn.ToolTip = RichString.Rich(string.IsNullOrEmpty(tip) ? header : $"{header}\n{tip}");
            }
            if (craftableOnlyIcon != null)
            {
                craftableOnlyIcon.Color = craftableOnly ? XeUiPalette.TextMintBright : XeUiPalette.WithAlpha(XeUiPalette.BorderMuted, 255);
            }
            if (craftableOnlyCheckIcon != null)
            {
                craftableOnlyCheckIcon.Visible = craftableOnly;
            }
        }

        private void UpdateFilterAndSortButtons()
        {
            for (int i = 0; i < categoryButtons.Count; i++)
            {
                var b = categoryButtons[i];
                MapEntityCategory? bCat = b.UserData is MapEntityCategory c2 ? c2 : null;
                b.Selected = !favoritesOnlyFilter && bCat == categoryFilter;
            }
            if (favFilterBtn != null)
            {
                favFilterBtn.Selected = favoritesOnlyFilter;
            }
            if (favFilterIcon != null)
            {
                favFilterIcon.Color = favoritesOnlyFilter
                    ? XeUiPalette.StatusGold
                    : XeUiPalette.WithAlpha(XeUiPalette.TextSubtle, 155);
            }

            if (machineFilterDropDown != null)
            {
                string mfLabel = GetMachineFilterDisplayName(machineFilterId);
                XeUiKit.SetDropDownToolTip(
                    machineFilterDropDown,
                    TextManager.GetWithVariable("xe.craft.machinefilter.tip", "%1", mfLabel)
                        .Fallback($"Machine filter: {mfLabel}"));
                if (!machineFilterDropDown.Dropped && !Equals(machineFilterDropDown.SelectedData, machineFilterId))
                {
                    syncingMachineDropDown = true;
                    try { machineFilterDropDown.SelectItem(machineFilterId); }
                    finally { syncingMachineDropDown = false; }
                }
            }

            if (craftSortDropDown != null)
            {
                XeUiKit.SetDropDownToolTip(craftSortDropDown, GetCraftSortLabel(craftSortMode));
                if (!craftSortDropDown.Dropped && !Equals(craftSortDropDown.SelectedData, craftSortMode))
                {
                    syncingSortDropDown = true;
                    try { craftSortDropDown.SelectItem(craftSortMode); }
                    finally { syncingSortDropDown = false; }
                }
            }

            if (deconSortDropDown != null)
            {
                XeUiKit.SetDropDownToolTip(deconSortDropDown, GetDeconSortLabel(deconSortMode));
                if (!deconSortDropDown.Dropped && !Equals(deconSortDropDown.SelectedData, deconSortMode))
                {
                    syncingSortDropDown = true;
                    try { deconSortDropDown.SelectItem(deconSortMode); }
                    finally { syncingSortDropDown = false; }
                }
            }
        }

        private void BuildRightInspectorColumn(GUILayoutGroup split)
        {
            var rightCol = new GUILayoutGroup(new RectTransform(new Vector2(0.58f, 1f), split.RectTransform), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = false,
                RelativeSpacing = 0.015f
            };

            // Main Area (~90% height): Spacious Recipe / Deconstruct / Auto-Rule Inspector + Dispatch Controls
            var topFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.896f), rightCol.RectTransform), "InnerFrameDark");
            topLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.955f, 0.95f), topFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = false,
                RelativeSpacing = 0.014f
            };

            // Fixed-height 2-line Inspector Header (0.118f)
            var selHdrHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.118f), topLayout.RectTransform), style: null)
            {
                Color = XeUiPalette.WithAlpha(XeUiPalette.PanelOverlay, 160),
                OutlineColor = XeUiPalette.WithAlpha(XeUiPalette.StatusGreenMuted, 95),
                CanBeFocused = false
            };
            var selHdrRow = new GUILayoutGroup(new RectTransform(new Vector2(0.975f, 0.86f), selHdrHost.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.014f
            };
            selectedIconFrame = new GUIFrame(new RectTransform(new Vector2(0.94f, 0.94f), selHdrRow.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), "ListBoxElement")
            {
                Color = XeUiPalette.WithAlpha(XeUiPalette.TextSecondary, 95),
                CanBeFocused = false
            };
            selectedItemIcon = new GUIImage(new RectTransform(new Vector2(0.82f, 0.82f), selectedIconFrame.RectTransform, Anchor.Center), (Sprite?)null, scaleToFit: true)
            {
                CanBeFocused = false,
                Visible = false
            };
            var selTitleStack = new GUILayoutGroup(new RectTransform(new Vector2(0.76f, 1f), selHdrRow.RectTransform), isHorizontal: false, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f,
                CanBeFocused = false
            };
            selectedTitleLabel = new GUITextBlock(new RectTransform(new Vector2(1f, 0.54f), selTitleStack.RectTransform), "\u2014", GUIStyle.TextColorBright, GUIStyle.SubHeadingFont, Alignment.CenterLeft)
            {
                Padding = new Vector4(2, 0, 4, 0),
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            selectedMetaLabel = new GUITextBlock(new RectTransform(new Vector2(1f, 0.44f), selTitleStack.RectTransform), string.Empty, XeUiPalette.TextSlateCyan, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                Padding = new Vector4(2, 0, 4, 0),
                AutoScaleHorizontal = true,
                CanBeFocused = true,
                HoverCursor = CursorState.Default
            };

            var hdrToolsRow = new GUILayoutGroup(new RectTransform(new Vector2(0.12f, 1f), selHdrRow.RectTransform, Anchor.CenterRight), isHorizontal: true, Anchor.CenterRight)
            {
                Stretch = false,
                AbsoluteSpacing = 4
            };
            navBackBtn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(0.62f, 0.62f), hdrToolsRow.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight), "\u2190", Alignment.Center, "GUIButtonSmall"), _w =>
            {
                _w.Visible = false;
                _w.Enabled = false;
                _w.OnClicked = (_, _) =>
                {
                    NavigateRecipeBack();
                    return true;
                };
            });
            navBackBtn.TextBlock.AutoScaleHorizontal = true;

            selectedFavBtn = XeUiKit.IconButton(
                new RectTransform(new Vector2(0.64f, 0.64f), hdrToolsRow.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetStarIconSprite(),
                TextManager.Get("xe.craft.favbtn.tip").Fallback("Toggle favorite (pin to top)"),
                ToggleSelectedFavorite,
                out selectedFavIcon,
                XeUiPalette.BorderMuted,
                iconScale: 0.84f,
                framed: false);
            selectedFavBtn.HoverColor = XeUiPalette.WithAlpha(XeUiPalette.StatusGold, 30);
            selectedFavBtn.SelectedColor = Color.Transparent;
            selectedFavBtn.PressedColor = XeUiPalette.WithAlpha(XeUiPalette.StatusGold, 55);
            selectedFavBtn.Visible = false;

            detailListBox = XeUiKit.Init(XeUiKit.CreateListBox(new RectTransform(new Vector2(1f, 0.674f), topLayout.RectTransform), isHorizontal: false), _w =>
            {
                _w.Spacing = 5;
            });

            var qtyHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.080f), topLayout.RectTransform), style: null);
            qtyRow = new GUILayoutGroup(new RectTransform(Vector2.One, qtyHost.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.008f
            };

            MakeQtyAdjustButton(qtyRow, 0.10f, "\u00f72", () =>
            {
                int unit = GetCraftStepUnit();
                int curCycles = Math.Max(1, orderQuantity / unit);
                int maxCycles = Math.Max(1, GetMaxOrderQuantity() / unit);
                SetQuantity(XeGridLayoutMath.ComputeStepMultiply(curCycles, multiply: false, 1, maxCycles) * unit);
            });
            MakeQtyAdjustButton(qtyRow, 0.11f, "-10", () => AdjustQuantity(-10 * GetCraftStepUnit()));
            MakeQtyAdjustButton(qtyRow, 0.10f, "-1", () => AdjustQuantity(-GetCraftStepUnit()));

            qtyInputBox = XeUiKit.Init(XeUiKit.CreateTextBox(new RectTransform(new Vector2(0.20f, 1f), qtyRow.RectTransform), orderQuantity.ToString(), null, null, Alignment.Center, wrap: false, "", null, createClearButton: false), _w =>
            {
                _w.OverflowClip = true;
                _w.ToolTip = TextManager.Get("xe.craft.qtytip");
            });
            qtyInputBox.OnTextChanged += (_, text) =>
            {
                if (updatingQtyBox) { return true; }
                if (string.IsNullOrWhiteSpace(text)) { return true; }
                if (XeQuantityParser.TryEvaluate(text, out int evaluated, out bool isTargetEq))
                {
                    int currentUsable = GetCurrentUsableForSelection();
                    int resolved = XeQuantityParser.ResolveOrderQuantity(
                        evaluated,
                        isTargetEq,
                        currentUsable,
                        GetCraftStepUnit(),
                        GetMinOrderQuantity(),
                        GetMaxOrderQuantity());
                    if (resolved >= GetMinOrderQuantity() && orderQuantity != resolved)
                    {
                        orderQuantity = resolved;
                        RefreshDetail(force: false);
                    }
                }
                return true;
            };
            qtyInputBox.OnEnterPressed += (_, text) =>
            {
                int currentUsable = GetCurrentUsableForSelection();
                if (XeQuantityParser.TryEvaluate(text, out int evaluated, out bool isTargetEq))
                {
                    int resolved = XeQuantityParser.ResolveOrderQuantity(
                        evaluated,
                        isTargetEq,
                        currentUsable,
                        GetCraftStepUnit(),
                        GetMinOrderQuantity(),
                        GetMaxOrderQuantity());
                    if (isTargetEq && resolved <= 0)
                    {
                        return true;
                    }
                    SetQuantity(resolved, syncTextBox: true);
                }
                else
                {
                    SyncQtyInputBoxText();
                }

                if (mode == CraftingMode.AutoRules)
                {
                    SaveSelectedRuleTarget();
                }
                else if (orderQuantity >= Math.Max(1, GetMinOrderQuantity()))
                {
                    SubmitCurrentOrder();
                }
                return true;
            };
            qtyInputBox.OnDeselected += (_, _) =>
            {
                SyncQtyInputBoxText();
            };

            MakeQtyAdjustButton(qtyRow, 0.10f, "+1", () => SetQuantity(XeQuantityParser.ComputeStepAdd(orderQuantity, 1, GetCraftStepUnit())));
            MakeQtyAdjustButton(qtyRow, 0.11f, "+10", () => SetQuantity(XeQuantityParser.ComputeStepAdd(orderQuantity, 10, GetCraftStepUnit())));
            MakeQtyAdjustButton(qtyRow, 0.10f, "\u00d72", () =>
            {
                int unit = GetCraftStepUnit();
                int curCycles = Math.Max(1, orderQuantity / unit);
                int maxCycles = Math.Max(1, GetMaxOrderQuantity() / unit);
                SetQuantity(XeGridLayoutMath.ComputeStepMultiply(curCycles, multiply: true, 1, maxCycles) * unit);
            });

            maxQtyBtn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(0.18f, 1f), qtyRow.RectTransform), TextManager.Get("xe.craft.max").Fallback("Max"), Alignment.Center, "GUIButtonSmall"), _w =>
            {
                _w.TextColor = XeRuleIconHelper.CyanActive;
                _w.OnClicked = (_, _) =>
                {
                    ApplyMaxQuantity();
                    return true;
                };
            });
            maxQtyBtn.TextBlock.AutoScaleHorizontal = true;

            actionHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.086f), topLayout.RectTransform), null);

            orderActionRow = new GUILayoutGroup(new RectTransform(Vector2.One, actionHost.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f,
                Visible = mode != CraftingMode.AutoRules
            };
            queueOrderBtn = XeUiKit.CreateIconLabelButton(
                new RectTransform(new Vector2(0.58f, 0.96f), orderActionRow.RectTransform),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ModeCraft),
                TextManager.Get("xe.craft.queuecraft").Fallback("Queue Craft"),
                TextManager.Get("xe.craft.queuecraft").Fallback("Queue Craft"),
                SubmitCurrentOrder,
                out queueOrderIcon,
                out queueOrderLabel,
                iconTint: XeUiPalette.TextIceBright,
                textColor: XeUiPalette.TextIceBright,
                style: "GUIButtonSmall",
                iconRatio: 0.16f,
                iconScale: 0.72f);
            XeUiKit.ApplyPrimaryButtonStyle(queueOrderBtn);

            addAutoRuleBtn = XeUiKit.CreateIconLabelButton(
                new RectTransform(new Vector2(0.405f, 0.96f), orderActionRow.RectTransform),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ActionPlusRule),
                TextManager.Get("xe.craft.autorule.addcraft").Fallback("+Auto-Stock"),
                TextManager.Get("xe.craft.autorule.addcraft").Fallback("+Auto-Stock"),
                AddRuleFromCurrentSelection,
                out _,
                out addAutoRuleLabel,
                iconTint: XeRuleIconHelper.CyanActive,
                style: "GUIButtonSmall",
                iconRatio: 0.19f,
                iconScale: 0.72f);

            ruleActionRow = new GUILayoutGroup(new RectTransform(Vector2.One, actionHost.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f,
                Visible = mode == CraftingMode.AutoRules
            };
            saveRuleBtn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(0.40f, 1f), ruleActionRow.RectTransform), TextManager.Get("xe.craft.autorule.save").Fallback("Save Target"), Alignment.Center, "GUIButtonSmall"), _w =>
            {
                _w.OnClicked = (_, _) =>
                {
                    SaveSelectedRuleTarget();
                    return true;
                };
            });
            saveRuleBtn.TextBlock.AutoScaleHorizontal = true;
            XeUiKit.ApplyPrimaryButtonStyle(saveRuleBtn);

            toggleRuleBtn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(0.32f, 1f), ruleActionRow.RectTransform), TextManager.Get("xe.craft.autorule.toggle").Fallback("Enable/Disable"), Alignment.Center, "GUIButtonSmall"), _w =>
            {
                _w.OnClicked = (_, _) =>
                {
                    if (selectedRuleId > 0)
                    {
                        XeCommandBus.RequestAutoRuleUpdate(new XeNetAutoRuleUpdateRequest
                        {
                            TerminalId = terminalId,
                            Action = XeAutoRuleAction.ToggleEnabled,
                            RuleId = selectedRuleId
                        }, Character.Controlled);
                    }
                    return true;
                };
            });
            toggleRuleBtn.TextBlock.AutoScaleHorizontal = true;

            deleteRuleBtn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(0.28f, 1f), ruleActionRow.RectTransform), TextManager.Get("xe.craft.autorule.delete").Fallback("Delete"), Alignment.Center, "GUIButtonSmall"), _w =>
            {
                _w.OnClicked = (_, _) =>
                {
                    if (selectedRuleId > 0)
                    {
                        bool hadRule = TryGetSelectedAutoRule(out var snapshot);
                        ushort capturedTerminalId = terminalId;
                        XeCommandBus.RequestAutoRuleUpdate(new XeNetAutoRuleUpdateRequest
                        {
                            TerminalId = capturedTerminalId,
                            Action = XeAutoRuleAction.Remove,
                            RuleId = selectedRuleId
                        }, Character.Controlled);
                        selectedRuleId = 0;
                        if (hadRule)
                        {
                            XeToastOverlay.SuppressNextServerOkEcho();
                            XeToastOverlay.Show(
                                TextManager.Get("xe.craft.autorule.deleted").Fallback("Auto rule removed").Value,
                                XeToastTone.Undoable,
                                () =>
                                {
                                    XeCommandBus.RequestAutoRuleUpdate(new XeNetAutoRuleUpdateRequest
                                    {
                                        TerminalId = capturedTerminalId,
                                        Action = XeAutoRuleAction.Upsert,
                                        RuleId = 0,
                                        Kind = snapshot.Kind,
                                        TargetIdentifier = snapshot.TargetIdentifier,
                                        RecipeHash = snapshot.RecipeHash,
                                        TargetCount = snapshot.TargetCount,
                                        TriggerBelow = snapshot.TriggerBelow,
                                        Enabled = snapshot.Enabled
                                    }, Character.Controlled);
                                });
                        }
                    }
                    return true;
                };
            });
            deleteRuleBtn.TextBlock.AutoScaleHorizontal = true;
            XeUiKit.ApplyDangerButtonStyle(deleteRuleBtn);

            // Bottom Compact 1-Line Live Production Status Strip + AE2-style Queue Monitor Button
            var monitorBarFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.089f), rightCol.RectTransform), "InnerFrameDark");
            monitorBarLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.965f, 0.78f), monitorBarFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };

            monitorStripClickArea = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(0.775f, 1f), monitorBarLayout.RectTransform), string.Empty, Alignment.CenterLeft, style: null), _w =>
            {
                _w.Color = Color.Transparent;
                _w.HoverColor = XeUiPalette.WithAlpha(XeUiPalette.NeutralBtnHover, 75);
                _w.PressedColor = XeUiPalette.WithAlpha(XeUiPalette.TealBgDark, 120);
                _w.OnClicked = (_, _) =>
                {
                    SetMonitorViewOpen(true);
                    return true;
                };
            });
            monitorStripRow = new GUILayoutGroup(new RectTransform(new Vector2(0.985f, 0.90f), monitorStripClickArea.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.016f,
                CanBeFocused = false
            };

            monitorStripLamp = XeUiKit.Init(XeUiKit.CreateTickBox(new RectTransform(new Vector2(0.74f, 0.74f), monitorStripRow.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), string.Empty, GUIStyle.SmallFont, "IndicatorLightGreen"), _w =>
            {
                _w.CanBeFocused = false;
            });
            XeUiKit.ApplyLampStyle(monitorStripLamp, "IndicatorLightGreen", lit: false);

            monitorStripSummaryLabel = new GUITextBlock(new RectTransform(new Vector2(0.62f, 1f), monitorStripRow.RectTransform), TextManager.Get("xe.craft.monitor.strip.nomachines").Fallback("No Production Machines Online"), GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                Padding = Vector4.Zero,
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            monitorStripBarHost = new GUIFrame(new RectTransform(new Vector2(0.32f, 0.80f), monitorStripRow.RectTransform, Anchor.CenterRight), style: null)
            {
                CanBeFocused = false,
                Visible = false,
                IgnoreLayoutGroups = true
            };
            monitorStripProgressBar = new GUIProgressBar(new RectTransform(Vector2.One, monitorStripBarHost.RectTransform), 0f, GUIStyle.ColorInventoryFull)
            {
                CanBeFocused = false
            };
            monitorStripPctLabel = new GUITextBlock(new RectTransform(Vector2.One, monitorStripProgressBar.RectTransform, Anchor.Center), "0%", Color.White, GUIStyle.SmallFont, Alignment.Center)
            {
                Padding = Vector4.Zero,
                AutoScaleHorizontal = true,
                Shadow = true,
                CanBeFocused = false
            };

            monitorStripEjectBtn = XeUiKit.IconButton(
                new RectTransform(new Vector2(0.92f, 0.92f), monitorBarLayout.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ActionEject),
                TextManager.Get("xe.craft.eject.tip").Fallback("Eject finished outputs waiting for storage space beside this terminal"),
                () => XeCommandBus.RequestEjectJobOutput(terminalId, 0, Character.Controlled),
                out _,
                GUIStyle.Orange,
                iconScale: 0.70f);
            monitorStripEjectBtn.Visible = false;
            monitorStripEjectBtn.IgnoreLayoutGroups = true;

            openMonitorBtn = XeUiKit.CreateIconLabelButton(
                new RectTransform(new Vector2(0.145f, 0.92f), monitorBarLayout.RectTransform, Anchor.CenterRight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ActionQueue),
                "0",
                TextManager.GetWithVariable("xe.craft.monitor.btn", "%1", "0").Fallback("Queue (0)"),
                () => SetMonitorViewOpen(true),
                out openMonitorIcon,
                out openMonitorLabel,
                style: "GUIButtonSmall",
                iconRatio: 0.42f,
                iconScale: 0.72f);
        }

        private void BuildFullProductionMonitor(GUIFrame host)
        {
            var outerFrame = new GUIFrame(new RectTransform(Vector2.One, host.RectTransform), "InnerFrameDark");
            var outerLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.97f, 0.95f), outerFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.016f
            };

            var topBar = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.074f), outerLayout.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = false,
                RelativeSpacing = 0.012f
            };
            monitorViewTitleLabel = new GUITextBlock(
                new RectTransform(new Vector2(0.84f, 1f), topBar.RectTransform),
                TextManager.GetWithVariables("xe.craft.monitor.title", ("%1", "0"), ("%2", "0")).Fallback("Production Monitor  0 Machines  0 Jobs"),
                Color.LightCyan,
                GUIStyle.Font,
                Alignment.CenterLeft)
            {
                Padding = new Vector4(2, 0, 4, 0),
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            var monitorActions = new GUILayoutGroup(new RectTransform(new Vector2(0.145f, 1f), topBar.RectTransform, Anchor.CenterRight), isHorizontal: true, Anchor.CenterRight)
            {
                Stretch = false,
                AbsoluteSpacing = 6
            };
            XeUiKit.PopulateToolbarExtras(monitorActions, "crafting.monitor.actions", 0.90f);

            clearQueueBtn = XeUiKit.IconButton(
                new RectTransform(new Vector2(0.90f, 0.90f), monitorActions.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ActionTrash),
                TextManager.Get("xe.craft.clearqueue.tip").Fallback("Cancel all queued and running automation jobs and return staged ingredients"),
                () => XeCommandBus.RequestCancelAllJobs(terminalId, Character.Controlled),
                out _,
                XeRuleIconHelper.DangerIconTint,
                iconScale: 0.72f);
            clearQueueBtn.Enabled = false;
            XeUiKit.ApplyDangerButtonStyle(clearQueueBtn);

            backToOrderBtn = XeUiKit.IconButton(
                new RectTransform(new Vector2(0.90f, 0.90f), monitorActions.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ActionBack),
                TextManager.Get("xe.craft.monitor.back").Fallback("Back to Craft"),
                () => SetMonitorViewOpen(false),
                out _,
                XeRuleIconHelper.CyanActive,
                iconScale: 0.72f);

            var monitorSplit = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.910f), outerLayout.RectTransform), isHorizontal: true, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.016f
            };

            var machinesCol = new GUILayoutGroup(new RectTransform(new Vector2(0.36f, 1f), monitorSplit.RectTransform), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };
            machinesHeaderLabel = new GUITextBlock(
                new RectTransform(new Vector2(1f, 0.056f), machinesCol.RectTransform),
                TextManager.GetWithVariable("xe.craft.machinesheader", "%1", "0").Fallback("Online Machines (0)"),
                GUIStyle.TextColorNormal,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            machineListBox = XeUiKit.Init(XeUiKit.CreateListBox(new RectTransform(new Vector2(1f, 0.932f), machinesCol.RectTransform), isHorizontal: false), _w =>
            {
                _w.Spacing = 2;
                _w.PlaySoundOnSelect = true;
                _w.OnSelected = (_, userData) =>
                {
                    ushort nextFilter = userData is ushort id ? id : (ushort)0;
                    if (selectedMachineFilterId != nextFilter)
                    {
                        selectedMachineFilterId = nextFilter;
                        RefreshMachinesAndJobs(force: true);
                    }
                    return true;
                };
            });

            var jobsCol = new GUILayoutGroup(new RectTransform(new Vector2(0.64f, 1f), monitorSplit.RectTransform), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };
            queueHeaderLabel = new GUITextBlock(
                new RectTransform(new Vector2(1f, 0.056f), jobsCol.RectTransform),
                TextManager.GetWithVariable("xe.craft.queueheader", "%1", "0").Fallback("Job Progress (0)"),
                GUIStyle.TextColorNormal,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            jobListBox = XeUiKit.Init(XeUiKit.CreateListBox(new RectTransform(new Vector2(1f, 0.932f), jobsCol.RectTransform), isHorizontal: false), _w =>
            {
                _w.Spacing = 2;
            });
        }

        private void MakeQtyAdjustButton(GUILayoutGroup row, float widthFrac, string text, Action action)
        {
            var btn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(widthFrac, 1f), row.RectTransform), text, Alignment.Center, "GUIButtonSmall"), _w =>
            {
                _w.OnClicked = (_, _) =>
                {
                    action();
                    return true;
                };
            });
            btn.TextBlock.AutoScaleHorizontal = true;
        }

        private int GetCraftStepUnit()
        {
            if (mode == CraftingMode.Craft &&
                selectedRecipeHash != 0 &&
                XeRecipeCatalog.TryGetSpec(selectedRecipeHash, out var spec))
            {
                return Math.Max(1, spec.OutputAmount);
            }
            return 1;
        }

        private int GetMaxOrderQuantity()
        {
            if (mode == CraftingMode.Deconstruct)
            {
                return Math.Max(1, GetSelectedDeconstructStock());
            }
            if (mode == CraftingMode.Craft)
            {
                return XeAutomationService.MaxCraftOrderCount;
            }
            return 9999;
        }

        private int GetMinOrderQuantity()
        {
            if (mode == CraftingMode.Craft)
            {
                return GetCraftStepUnit();
            }
            if (mode == CraftingMode.AutoRules &&
                TryGetSelectedAutoRule(out var rule) &&
                rule.Kind != XeAutoRuleKind.MaintainStock)
            {
                return 0;
            }
            return 1;
        }

        private void SyncQtyInputBoxText()
        {
            if (qtyInputBox == null) { return; }
            string target = orderQuantity.ToString();
            if (string.Equals(qtyInputBox.Text, target, StringComparison.Ordinal)) { return; }
            updatingQtyBox = true;
            try
            {
                qtyInputBox.Text = target;
            }
            finally
            {
                updatingQtyBox = false;
            }
        }

        private void AdjustQuantity(int delta)
        {
            SetQuantity(orderQuantity + delta);
        }

        private void SetQuantity(int next, bool syncTextBox = true)
        {
            if (mode == CraftingMode.Craft)
            {
                orderQuantity = XeCraftingPlanner.AlignCraftQuantity(next, GetCraftStepUnit(), GetMaxOrderQuantity());
            }
            else
            {
                orderQuantity = Math.Clamp(next, GetMinOrderQuantity(), GetMaxOrderQuantity());
            }
            if (syncTextBox)
            {
                SyncQtyInputBoxText();
            }
            RefreshDetail(force: false);
        }

        private void ApplyMaxQuantity()
        {
            if (mode == CraftingMode.Deconstruct)
            {
                if (!selectedDeconstructKey.Identifier.IsEmpty)
                {
                    SetQuantity(Math.Max(1, GetSelectedDeconstructStock()));
                }
                return;
            }

            if (mode == CraftingMode.AutoRules)
            {
                if (TryGetSelectedAutoRule(out var rule) && rule.Kind == XeAutoRuleKind.AutoDeconstruct)
                {
                    SetQuantity(0);
                    return;
                }
                if (TryGetSelectedAutoRule(out var rule2) &&
                    rule2.Kind == XeAutoRuleKind.MaintainStock &&
                    XeRecipeCatalog.GetSpecsForTarget(rule2.TargetIdentifier) is { Count: > 0 } ruleSpecs)
                {
                    var spec2 = rule2.RecipeHash != 0 && XeRecipeCatalog.TryGetSpec(rule2.RecipeHash, out var exact2)
                        ? exact2
                        : ruleSpecs[0];
                    int maxOut2 = XeCraftingPlanner.ComputeMaxCraftableOutput(
                        spec2,
                        XeRecipeCatalog.GetSpecsByTarget(),
                        totalStockByIdentifier,
                        supportedMachineIds,
                        maxCyclesCap: 999,
                        isRecipeUnlocked: IsSpecUnlocked,
                        usableOnlyStock: stockByIdentifier,
                        conditionStock: conditionStock);
                    if (maxOut2 > 0) { SetQuantity(maxOut2); }
                }
                return;
            }

            if (selectedRecipeHash != 0 && XeRecipeCatalog.TryGetSpec(selectedRecipeHash, out var spec))
            {
                int maxOut = XeCraftingPlanner.ComputeMaxCraftableOutput(
                    spec,
                    XeRecipeCatalog.GetSpecsByTarget(),
                    totalStockByIdentifier,
                    supportedMachineIds,
                    maxCyclesCap: 999,
                    isRecipeUnlocked: IsSpecUnlocked,
                    usableOnlyStock: stockByIdentifier,
                    conditionStock: conditionStock);
                SetQuantity(maxOut > 0 ? maxOut : Math.Max(1, spec.OutputAmount));
            }
        }

        private void UpdateModeButtons()
        {
            XeUiKit.SetIconLabelButtonColors(modeCraftBtn, modeCraftIcon, modeCraftLabel, mode == CraftingMode.Craft, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaIconNormal);
            XeUiKit.SetIconLabelButtonColors(modeDeconstructBtn, modeDeconstructIcon, modeDeconstructLabel, mode == CraftingMode.Deconstruct, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaIconNormal);
            XeUiKit.SetIconLabelButtonColors(modeAutoRulesBtn, modeAutoRulesIcon, modeAutoRulesLabel, mode == CraftingMode.AutoRules, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaIconNormal);
            if (craftSubBar != null) craftSubBar.Visible = mode == CraftingMode.Craft;
            if (deconSubBar != null) deconSubBar.Visible = mode == CraftingMode.Deconstruct;
            if (autoRulesSubBar != null) autoRulesSubBar.Visible = mode == CraftingMode.AutoRules;
            if (autoRefillTick != null)
            {
                bool refillOn = currentState?.AutoRefillEmptyEnabled ?? true;
                int pctForTip = currentState?.AutoRefillThresholdPct ?? 99;
                autoRefillTick.SetSelected(refillOn, callOnSelected: false);
                autoRefillTick.ToolTip = $"[≤{pctForTip}%] {TextManager.Get("xe.craft.autorefillglobal.tip").Value}";
            }
            if (autoRefillThresholdBtn != null)
            {
                int pct = currentState?.AutoRefillThresholdPct ?? 99;
                autoRefillThresholdBtn.Text = $"≤{pct}%";
                autoRefillThresholdBtn.Enabled = currentState?.AutoRefillEmptyEnabled ?? true;
            }
            if (craftableOnlyBtn != null)
            {
                UpdateCraftableOnlyButtonVisual();
            }
            if (orderActionRow != null) orderActionRow.Visible = mode != CraftingMode.AutoRules;
            if (ruleActionRow != null) ruleActionRow.Visible = mode == CraftingMode.AutoRules;
            if (queueOrderIcon != null)
            {
                queueOrderIcon.Sprite = XeRuleIconHelper.GetUiIconSprite(mode == CraftingMode.Craft ? XeUiIcon.ModeCraft : XeUiIcon.ModeDeconstruct);
            }
            if (addAutoRuleLabel != null)
            {
                var ruleBtnText = mode == CraftingMode.Craft
                    ? TextManager.Get("xe.craft.autorule.addcraft").Fallback("+Auto-Stock")
                    : TextManager.Get("xe.craft.autorule.adddecon").Fallback("+Auto-Decon");
                addAutoRuleLabel.Text = ruleBtnText;
                if (addAutoRuleBtn != null)
                {
                    addAutoRuleBtn.ToolTip = ruleBtnText;
                }
            }
            SyncQtyInputBoxText();
        }
    }
}
#endif
