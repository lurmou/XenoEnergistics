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
    /// <summary>
    /// AE2-inspired Crafting & Deconstruction Terminal tab for XeTerminalComponent:
    /// - Left: searchable Craftable Recipe catalog & Deconstructable Storage items with live plan badges
    /// - Top-Right: recursive ingredient tree inspector, quantity stepper, and dispatch button (0 XP, fixed Q0)
    /// - Bottom-Right: live online machines (Auto-Assemblers / Fabricators / Deconstructors) & cancellable job queue
    /// </summary>
    public sealed class XeCraftingTab
    {
        private enum CraftingMode
        {
            Craft = 0,
            Deconstruct = 1,
            AutoRules = 2
        }

        private readonly ushort terminalId;
        private readonly TerminalViewModel viewModel;

        private readonly Dictionary<Identifier, int> stockByIdentifier = new();
        private readonly Dictionary<Identifier, int> totalStockByIdentifier = new();
        private readonly Dictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int> conditionStock = new();
        private readonly List<XeAggregatedEntry> allEntriesBuffer = new();
        private readonly HashSet<Identifier> supportedMachineIds = new();

        private GUILayoutGroup? leftLayout;
        private GUIButton? modeCraftBtn;
        private GUIButton? modeDeconstructBtn;
        private GUIButton? modeAutoRulesBtn;
        private GUIButton? fourthModeBtn;
        private GUITextBox? searchBox;
        private GUIListBox? catalogListBox;

        private GUITextBlock? selectedTitleLabel;
        private GUITextBlock? qualityNoteLabel;
        private GUIListBox? detailListBox;
        private GUITextBox? qtyInputBox;
        private GUIButton? maxQtyBtn;
        private GUILayoutGroup? orderActionRow;
        private GUILayoutGroup? ruleActionRow;
        private GUIButton? queueOrderBtn;
        private GUIButton? addAutoRuleBtn;
        private GUIButton? saveRuleBtn;
        private GUIButton? toggleRuleBtn;
        private GUIButton? deleteRuleBtn;
        private bool updatingQtyBox;

        private GUITextBlock? machinesHeaderLabel;
        private GUIListBox? machineListBox;
        private GUITextBlock? queueHeaderLabel;
        private GUIListBox? jobListBox;

        private CraftingMode mode = CraftingMode.Craft;
        private bool craftableOnly = false;
        private string searchQuery = string.Empty;
        private uint selectedRecipeHash;
        private Identifier selectedTargetId = Identifier.Empty;
        private XeItemKey selectedDeconstructKey;
        private int selectedRuleId;
        private int orderQuantity = 1;

        private XeNetAutomationStateSync? currentState;
        private double nextRefreshTime;
        private double nextCatalogRebuildTime;
        private bool catalogPendingRebuild;
        private int lastCatalogViewVersion = -1;
        private int conditionStockVersion = 0;
        private string lastCatalogSig = string.Empty;
        private string lastDetailSig = string.Empty;
        private string lastMachinesSig = string.Empty;
        private string lastMachinesStructureSig = string.Empty;
        private string lastJobsSig = string.Empty;
        private string lastJobsStructureSig = string.Empty;
        private bool stateRequested;

        private readonly List<GUITextBlock> detailRowCache = new();
        private readonly List<(GUIFrame Lamp, GUITextBlock Label)> machineRowCache = new();
        private readonly List<(GUITextBlock Label, GUIProgressBar Bar)> jobRowCache = new();

        public XeCraftingTab(ushort terminalId, TerminalViewModel viewModel)
        {
            this.terminalId = terminalId;
            this.viewModel = viewModel;
        }

        public void Build(GUIFrame root)
        {
            root.ClearChildren();
            lastCatalogViewVersion = -1;
            conditionStockVersion = 0;
            conditionStock.Clear();
            lastCatalogSig = string.Empty;
            lastDetailSig = string.Empty;
            lastMachinesSig = string.Empty;
            lastMachinesStructureSig = string.Empty;
            lastJobsSig = string.Empty;
            lastJobsStructureSig = string.Empty;
            detailRowCache.Clear();
            machineRowCache.Clear();
            jobRowCache.Clear();
            stateRequested = false;
            nextRefreshTime = 0;
            nextCatalogRebuildTime = 0;
            catalogPendingRebuild = false;

            var split = new GUILayoutGroup(new RectTransform(Vector2.One, root.RectTransform), isHorizontal: true, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.014f
            };

            BuildLeftCatalogColumn(split);
            BuildRightInspectorAndQueueColumn(split);
        }

        public void OnTabActivated()
        {
            stateRequested = true;
            nextRefreshTime = Timing.TotalTime + 0.35;
            XeCommandBus.RequestAutomationState(terminalId);
            RefreshAll(force: true);
        }

        public void ApplyAutomationState(XeNetAutomationStateSync state)
        {
            if (state.TerminalId != terminalId)
            {
                return;
            }
            currentState = state;
            UpdateConditionStock(state.ConditionStocks);
            RebuildSupportedMachineSet();
            RefreshAll(force: false);
        }

        public void RefreshIfNeeded()
        {
            double now = Timing.TotalTime;
            if (searchBox != null &&
                searchBox.Rect.Contains(PlayerInput.MousePosition) &&
                PlayerInput.SecondaryMouseButtonClicked())
            {
                if (!string.IsNullOrEmpty(searchBox.Text))
                {
                    searchBox.Text = string.Empty;
                }
                searchQuery = string.Empty;
                catalogPendingRebuild = true;
                nextCatalogRebuildTime = 0;
                searchBox.Select();
            }

            if (!stateRequested)
            {
                OnTabActivated();
                return;
            }

            if (now >= nextRefreshTime)
            {
                nextRefreshTime = Authority.IsServerAuthority ? now + 0.25 : now + 0.45;
                if (Authority.IsServerAuthority && XeServices.Automation != null)
                {
                    ApplyAutomationState(XeServices.Automation.BuildAutomationState(terminalId));
                }
                else
                {
                    XeCommandBus.RequestAutomationState(terminalId);
                }
            }

            if (lastCatalogViewVersion != viewModel.Version)
            {
                lastCatalogViewVersion = viewModel.Version;
                viewModel.GetUsableCountsByIdentifier(stockByIdentifier);
                viewModel.GetTotalCountsByIdentifier(totalStockByIdentifier);
                RefreshDetail(force: false);
                catalogPendingRebuild = true;
                double targetTime = now + 0.35;
                if (nextCatalogRebuildTime <= 0 || targetTime < nextCatalogRebuildTime)
                {
                    nextCatalogRebuildTime = targetTime;
                }
            }

            if (catalogPendingRebuild && now >= nextCatalogRebuildTime)
            {
                catalogPendingRebuild = false;
                nextCatalogRebuildTime = 0;
                RefreshCatalog(force: false);
            }
        }

        public void OpenRecipeForItem(Identifier targetId)
        {
            if (targetId.IsEmpty) { return; }
            mode = CraftingMode.Craft;
            craftableOnly = false;
            viewModel.GetUsableCountsByIdentifier(stockByIdentifier);
            viewModel.GetTotalCountsByIdentifier(totalStockByIdentifier);

            var specs = XeRecipeCatalog.GetSpecsForTarget(targetId);
            XeRecipeSpec? chosen = null;
            for (int i = 0; i < specs.Count; i++)
            {
                var s = specs[i];
                if (s.HideForNonTraitors || s.RequiredMoney > 0 || !IsSpecUnlocked(s)) { continue; }
                if (!XeCraftingPlanner.IsRecycleOrSelfReferencingRecipe(s))
                {
                    chosen = s;
                    break;
                }
                chosen ??= s;
            }

            if (chosen != null)
            {
                selectedRecipeHash = chosen.RecipeHash;
                selectedTargetId = chosen.TargetIdentifier;
                orderQuantity = Math.Max(1, chosen.OutputAmount);
            }
            else
            {
                selectedTargetId = targetId;
                orderQuantity = 1;
            }

            if (searchBox != null)
            {
                string targetName = viewModel.GetLocalizedName(targetId);
                searchQuery = targetName;
                searchBox.Text = targetName;
            }

            OnTabActivated();
            SyncQtyInputBoxText();
            qtyInputBox?.Select();
            qtyInputBox?.SelectAll();
        }

        private void BuildLeftCatalogColumn(GUILayoutGroup split)
        {
            var leftFrame = new GUIFrame(new RectTransform(new Vector2(0.40f, 1f), split.RectTransform), "InnerFrameDark");
            leftLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.95f, 0.96f), leftFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };
            var layout = leftLayout;

            var modeRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.075f), layout.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };

            modeCraftBtn = new GUIButton(new RectTransform(new Vector2(0.25f, 1f), modeRow.RectTransform), TextManager.Get("xe.craft.mode.craft").Fallback("Recipes"), Alignment.Center, "GUIButtonSmall")
            {
                Selected = mode == CraftingMode.Craft,
                OnClicked = (_, _) =>
                {
                    if (mode == CraftingMode.Craft) { return true; }
                    mode = CraftingMode.Craft;
                    orderQuantity = 1;
                    UpdateModeButtons();
                    RefreshAll(force: true);
                    return true;
                }
            };
            modeCraftBtn.TextBlock.AutoScaleHorizontal = true;

            modeDeconstructBtn = new GUIButton(new RectTransform(new Vector2(0.25f, 1f), modeRow.RectTransform), TextManager.Get("xe.craft.mode.deconstruct").Fallback("Deconstruct"), Alignment.Center, "GUIButtonSmall")
            {
                Selected = mode == CraftingMode.Deconstruct,
                OnClicked = (_, _) =>
                {
                    if (mode == CraftingMode.Deconstruct) { return true; }
                    mode = CraftingMode.Deconstruct;
                    orderQuantity = 1;
                    UpdateModeButtons();
                    RefreshAll(force: true);
                    return true;
                }
            };
            modeDeconstructBtn.TextBlock.AutoScaleHorizontal = true;

            modeAutoRulesBtn = new GUIButton(new RectTransform(new Vector2(0.25f, 1f), modeRow.RectTransform), TextManager.Get("xe.craft.mode.autorules").Fallback("Auto-Stock"), Alignment.Center, "GUIButtonSmall")
            {
                Selected = mode == CraftingMode.AutoRules,
                OnClicked = (_, _) =>
                {
                    if (mode == CraftingMode.AutoRules) { return true; }
                    mode = CraftingMode.AutoRules;
                    orderQuantity = 1;
                    UpdateModeButtons();
                    RefreshAll(force: true);
                    return true;
                }
            };
            modeAutoRulesBtn.TextBlock.AutoScaleHorizontal = true;

            fourthModeBtn = new GUIButton(new RectTransform(new Vector2(0.25f, 1f), modeRow.RectTransform), TextManager.Get("xe.craft.craftableonly").Fallback("Craftable"), Alignment.Center, "GUIButtonSmall")
            {
                Selected = craftableOnly,
                OnClicked = (_, _) =>
                {
                    if (mode == CraftingMode.Craft)
                    {
                        craftableOnly = !craftableOnly;
                        if (fourthModeBtn != null) { fourthModeBtn.Selected = craftableOnly; }
                        RefreshCatalog(force: true);
                    }
                    else if (mode == CraftingMode.AutoRules)
                    {
                        bool nextEnabled = !(currentState?.AutoRefillEmptyEnabled ?? true);
                        XeCommandBus.RequestAutoRuleUpdate(new XeNetAutoRuleUpdateRequest
                        {
                            TerminalId = terminalId,
                            Action = XeAutoRuleAction.SetAutoRefillEmpty,
                            Enabled = nextEnabled
                        }, Character.Controlled);
                    }
                    return true;
                }
            };
            fourthModeBtn.TextBlock.AutoScaleHorizontal = true;

            searchBox = new GUITextBox(new RectTransform(new Vector2(1f, 0.075f), layout.RectTransform), searchQuery, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true)
            {
                OverflowClip = true,
                ToolTip = TextManager.Get("xe.ui.searchtip")
            };
            searchBox.OnTextChanged += (_, text) =>
            {
                searchQuery = text ?? string.Empty;
                catalogPendingRebuild = true;
                nextCatalogRebuildTime = Timing.TotalTime + 0.12;
                return true;
            };

            catalogListBox = new GUIListBox(new RectTransform(new Vector2(1f, 0.85f), layout.RectTransform), isHorizontal: false)
            {
                Spacing = 2,
                PlaySoundOnSelect = true,
                OnSelected = OnCatalogRowSelected
            };
        }

        private void BuildRightInspectorAndQueueColumn(GUILayoutGroup split)
        {
            var rightCol = new GUILayoutGroup(new RectTransform(new Vector2(0.60f, 1f), split.RectTransform), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.014f
            };

            // Top Half: Recipe / Deconstruct Inspector + Dispatch Controls
            var topFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.43f), rightCol.RectTransform), "InnerFrameDark");
            var topLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.95f, 0.94f), topFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };

            selectedTitleLabel = new GUITextBlock(new RectTransform(new Vector2(1f, 0.12f), topLayout.RectTransform), TextManager.Get("xe.craft.selecthint").Fallback("Select a recipe or stored item on the left"), GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            qualityNoteLabel = new GUITextBlock(new RectTransform(new Vector2(1f, 0.10f), topLayout.RectTransform), TextManager.Get("xe.craft.qualitynote").Fallback("Automated crafting: 0 skill XP | Fixed normal quality"), Color.LightGray, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            detailListBox = new GUIListBox(new RectTransform(new Vector2(1f, 0.44f), topLayout.RectTransform), isHorizontal: false)
            {
                Spacing = 2
            };

            var qtyRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.16f), topLayout.RectTransform), isHorizontal: true, Anchor.CenterLeft)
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

            qtyInputBox = new GUITextBox(new RectTransform(new Vector2(0.20f, 1f), qtyRow.RectTransform), orderQuantity.ToString(), null, null, Alignment.Center, wrap: false, "", null, createClearButton: false)
            {
                OverflowClip = true,
                ToolTip = TextManager.Get("xe.craft.qtytip")
            };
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
                    if (resolved >= GetMinOrderQuantity() && resolved > 0 && orderQuantity != resolved)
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

            maxQtyBtn = new GUIButton(new RectTransform(new Vector2(0.18f, 1f), qtyRow.RectTransform), TextManager.Get("xe.craft.max").Fallback("Max"), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    ApplyMaxQuantity();
                    return true;
                }
            };
            maxQtyBtn.TextBlock.AutoScaleHorizontal = true;

            var actionHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.18f), topLayout.RectTransform), null);

            orderActionRow = new GUILayoutGroup(new RectTransform(Vector2.One, actionHost.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f,
                Visible = mode != CraftingMode.AutoRules
            };
            queueOrderBtn = new GUIButton(new RectTransform(new Vector2(0.62f, 1f), orderActionRow.RectTransform), TextManager.Get("xe.craft.queuecraft").Fallback("Queue Craft"), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    SubmitCurrentOrder();
                    return true;
                }
            };
            queueOrderBtn.TextBlock.AutoScaleHorizontal = true;

            addAutoRuleBtn = new GUIButton(new RectTransform(new Vector2(0.38f, 1f), orderActionRow.RectTransform), TextManager.Get("xe.craft.autorule.addcraft").Fallback("+Auto-Stock"), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    AddRuleFromCurrentSelection();
                    return true;
                }
            };
            addAutoRuleBtn.TextBlock.AutoScaleHorizontal = true;

            ruleActionRow = new GUILayoutGroup(new RectTransform(Vector2.One, actionHost.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f,
                Visible = mode == CraftingMode.AutoRules
            };
            saveRuleBtn = new GUIButton(new RectTransform(new Vector2(0.40f, 1f), ruleActionRow.RectTransform), TextManager.Get("xe.craft.autorule.save").Fallback("Save Target"), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    SaveSelectedRuleTarget();
                    return true;
                }
            };
            saveRuleBtn.TextBlock.AutoScaleHorizontal = true;

            toggleRuleBtn = new GUIButton(new RectTransform(new Vector2(0.32f, 1f), ruleActionRow.RectTransform), TextManager.Get("xe.craft.autorule.toggle").Fallback("Enable/Disable"), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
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
                }
            };
            toggleRuleBtn.TextBlock.AutoScaleHorizontal = true;

            deleteRuleBtn = new GUIButton(new RectTransform(new Vector2(0.28f, 1f), ruleActionRow.RectTransform), TextManager.Get("xe.craft.autorule.delete").Fallback("Delete"), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    if (selectedRuleId > 0)
                    {
                        XeCommandBus.RequestAutoRuleUpdate(new XeNetAutoRuleUpdateRequest
                        {
                            TerminalId = terminalId,
                            Action = XeAutoRuleAction.Remove,
                            RuleId = selectedRuleId
                        }, Character.Controlled);
                        selectedRuleId = 0;
                    }
                    return true;
                }
            };
            deleteRuleBtn.TextBlock.AutoScaleHorizontal = true;

            // Bottom Half: Online Machines + Job Queue
            var bottomFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.57f), rightCol.RectTransform), "InnerFrameDark");
            var bottomLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.95f, 0.94f), bottomFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.014f
            };

            machinesHeaderLabel = new GUITextBlock(new RectTransform(new Vector2(1f, 0.09f), bottomLayout.RectTransform), TextManager.GetWithVariable("xe.craft.machinesheader", "%1", "0").Fallback("Online Machines (0)"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            machineListBox = new GUIListBox(new RectTransform(new Vector2(1f, 0.43f), bottomLayout.RectTransform), isHorizontal: false)
            {
                Spacing = 2
            };

            queueHeaderLabel = new GUITextBlock(new RectTransform(new Vector2(1f, 0.09f), bottomLayout.RectTransform), TextManager.GetWithVariable("xe.craft.queueheader", "%1", "0").Fallback("Active Job Queue (0)"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            jobListBox = new GUIListBox(new RectTransform(new Vector2(1f, 0.39f), bottomLayout.RectTransform), isHorizontal: false)
            {
                Spacing = 2
            };
        }

        private void MakeQtyAdjustButton(GUILayoutGroup row, float widthFrac, string text, Action action)
        {
            var btn = new GUIButton(new RectTransform(new Vector2(widthFrac, 1f), row.RectTransform), text, Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    action();
                    return true;
                }
            };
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
            if (modeCraftBtn != null) modeCraftBtn.Selected = mode == CraftingMode.Craft;
            if (modeDeconstructBtn != null) modeDeconstructBtn.Selected = mode == CraftingMode.Deconstruct;
            if (modeAutoRulesBtn != null) modeAutoRulesBtn.Selected = mode == CraftingMode.AutoRules;
            if (fourthModeBtn != null)
            {
                fourthModeBtn.Visible = true;
                if (mode == CraftingMode.Craft)
                {
                    fourthModeBtn.Enabled = true;
                    fourthModeBtn.Text = TextManager.Get("xe.craft.craftableonly").Fallback("Craftable");
                    fourthModeBtn.Selected = craftableOnly;
                    fourthModeBtn.ToolTip = string.Empty;
                }
                else if (mode == CraftingMode.AutoRules)
                {
                    bool refillOn = currentState?.AutoRefillEmptyEnabled ?? true;
                    fourthModeBtn.Enabled = true;
                    fourthModeBtn.Selected = refillOn;
                    fourthModeBtn.Text = refillOn
                        ? TextManager.Get("xe.craft.autorefillshort.on").Fallback("Refill: ON")
                        : TextManager.Get("xe.craft.autorefillshort.off").Fallback("Refill: OFF");
                    fourthModeBtn.ToolTip = TextManager.Get("xe.craft.autorefillglobal.tip");
                }
                else
                {
                    fourthModeBtn.Enabled = false;
                    fourthModeBtn.Selected = false;
                    fourthModeBtn.Text = "-";
                    fourthModeBtn.ToolTip = string.Empty;
                }
            }
            if (qualityNoteLabel != null)
            {
                qualityNoteLabel.Visible = true;
                qualityNoteLabel.Text = mode switch
                {
                    CraftingMode.Deconstruct => TextManager.Get("xe.craft.deconstructnote").Fallback("Auto-deconstruct: sends selected items to deconstructors for raw materials"),
                    CraftingMode.AutoRules => TextManager.Get("xe.craft.autorulenote").Fallback("Auto-rules: maintains target stock levels or recycles surplus items"),
                    _ => TextManager.Get("xe.craft.qualitynote").Fallback("Automated crafting: 0 skill XP | Fixed normal quality")
                };
            }
            if (orderActionRow != null) orderActionRow.Visible = mode != CraftingMode.AutoRules;
            if (ruleActionRow != null) ruleActionRow.Visible = mode == CraftingMode.AutoRules;
            if (queueOrderBtn != null)
            {
                queueOrderBtn.Text = mode == CraftingMode.Craft
                    ? TextManager.Get("xe.craft.queuecraft").Fallback("Queue Craft")
                    : TextManager.Get("xe.craft.queuedeconstruct").Fallback("Queue Deconstruct");
            }
            if (addAutoRuleBtn != null)
            {
                addAutoRuleBtn.Text = mode == CraftingMode.Craft
                    ? TextManager.Get("xe.craft.autorule.addcraft").Fallback("+Auto-Stock")
                    : TextManager.Get("xe.craft.autorule.adddecon").Fallback("+Auto-Decon");
            }
            SyncQtyInputBoxText();
        }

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
                if (m.Kind == XeMachineKind.VanillaDeconstructor) { continue; }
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

        private void RefreshCatalog(bool force)
        {
            if (catalogListBox == null) { return; }

            string sig = ComputeCatalogSignature();
            if (!force && string.Equals(sig, lastCatalogSig, StringComparison.Ordinal))
            {
                return;
            }
            lastCatalogSig = sig;

            float prevScroll = catalogListBox.BarScroll;
            catalogListBox.ClearChildren();

            string query = searchQuery.Trim();
            bool hasQuery = query.Length > 0;
            int rowW = Math.Max(140, catalogListBox.Content.Rect.Width);
            int rowH = Math.Max(30, GUI.IntScale(34f));

            if (mode == CraftingMode.Craft)
            {
                var specs = XeRecipeCatalog.GetAllSpecs();
                var byTarget = XeRecipeCatalog.GetSpecsByTarget();
                var rows = new List<(XeRecipeSpec Spec, ItemPrefab Prefab, string Name, int Tier, int DirectCycles, string FabTag)>();

                for (int i = 0; i < specs.Count; i++)
                {
                    var spec = specs[i];
                    if (!ItemPrefab.Prefabs.TryGet(spec.TargetIdentifier, out var prefab) || prefab == null) { continue; }
                    if (spec.RequiresRecipe && !VanillaFabricatorAdapter.AnyCrewHasRecipe(Character.Controlled, prefab)) { continue; }

                    string name = GetRecipeDisplayName(spec, prefab);
                    if (hasQuery && !XeSearchMatcher.Matches(query, name, spec.TargetIdentifier.Value, prefab.Description?.Value, prefab.Tags))
                    {
                        continue;
                    }

                    int directCycles = XeCraftingPlanner.ComputeDirectCraftableCycles(spec, totalStockByIdentifier, stockByIdentifier, conditionStock);
                    bool supported = XeCraftingPlanner.IsRecipeSupported(spec, supportedMachineIds);
                    int tier;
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

                    if (craftableOnly && tier <= 0)
                    {
                        continue;
                    }

                    string fabTag = GetRecipeMachineTag(spec);
                    rows.Add((spec, prefab, name, tier, directCycles, fabTag));
                }

                rows.Sort(static (a, b) =>
                {
                    int tierCmp = b.Tier.CompareTo(a.Tier);
                    if (tierCmp != 0) { return tierCmp; }
                    return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                });

                for (int i = 0; i < rows.Count; i++)
                {
                    var r = rows[i];
                    var rowFrame = new GUIFrame(new RectTransform(new Point(rowW, rowH), catalogListBox.Content.RectTransform), "ListBoxElement")
                    {
                        UserData = r.Spec,
                        Selected = selectedRecipeHash == r.Spec.RecipeHash
                    };

                    var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.88f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                    {
                        Stretch = true,
                        RelativeSpacing = 0.02f
                    };

                    var sprite = r.Prefab.InventoryIcon ?? r.Prefab.Sprite;
                    new GUIImage(new RectTransform(new Vector2(0.11f, 1f), rowLayout.RectTransform), sprite, scaleToFit: true)
                    {
                        CanBeFocused = false,
                        Color = r.Prefab.InventoryIcon != null ? r.Prefab.InventoryIconColor : r.Prefab.SpriteColor
                    };

                    string label = r.Spec.OutputAmount > 1
                        ? $"{r.Name} x{r.Spec.OutputAmount} · {r.FabTag}"
                        : $"{r.Name} · {r.FabTag}";
                    new GUITextBlock(new RectTransform(new Vector2(0.64f, 1f), rowLayout.RectTransform), label, GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
                    {
                        AutoScaleHorizontal = true,
                        CanBeFocused = false
                    };

                    string badgeText;
                    Color badgeColor;
                    if (r.Tier == 2)
                    {
                        badgeText = TextManager.Get("xe.craft.badge.ready").Fallback("Ready").Value;
                        badgeColor = GUIStyle.Green;
                    }
                    else if (r.Tier == 1)
                    {
                        badgeText = TextManager.Get("xe.craft.badge.subcraft").Fallback("Sub-Craft").Value;
                        badgeColor = Color.Cyan;
                    }
                    else if (r.Tier == 0)
                    {
                        badgeText = TextManager.Get("xe.craft.badge.missing").Fallback("Missing").Value;
                        badgeColor = GUIStyle.TextColorDim;
                    }
                    else
                    {
                        badgeText = TextManager.Get("xe.craft.badge.nomachine").Fallback("No Machine").Value;
                        badgeColor = GUIStyle.Orange;
                    }

                    new GUITextBlock(new RectTransform(new Vector2(0.25f, 1f), rowLayout.RectTransform), badgeText, badgeColor, GUIStyle.SmallFont, Alignment.CenterRight)
                    {
                        AutoScaleHorizontal = true,
                        CanBeFocused = false
                    };
                }
            }
            else if (mode == CraftingMode.Deconstruct)
            {
                viewModel.GetAllEntries(allEntriesBuffer);
                var rows = new List<(XeAggregatedEntry Entry, ItemPrefab Prefab, string Name)>();
                for (int i = 0; i < allEntriesBuffer.Count; i++)
                {
                    var entry = allEntriesBuffer[i];
                    if (entry.TotalCount <= 0) { continue; }
                    if (!ItemPrefab.Prefabs.TryGet(entry.Key.Identifier, out var prefab) || prefab == null) { continue; }
                    if (!prefab.AllowDeconstruct || prefab.DeconstructItems.IsEmpty) { continue; }

                    string name = viewModel.GetLocalizedName(entry.Key.Identifier, prefab);
                    if (hasQuery && !XeSearchMatcher.Matches(query, name, entry.Key.Identifier.Value, prefab.Description?.Value, prefab.Tags))
                    {
                        continue;
                    }

                    rows.Add((entry, prefab, name));
                }

                rows.Sort(static (a, b) =>
                {
                    int cCmp = b.Entry.TotalCount.CompareTo(a.Entry.TotalCount);
                    if (cCmp != 0) { return cCmp; }
                    return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                });

                for (int i = 0; i < rows.Count; i++)
                {
                    var r = rows[i];
                    var rowFrame = new GUIFrame(new RectTransform(new Point(rowW, rowH), catalogListBox.Content.RectTransform), "ListBoxElement")
                    {
                        UserData = r.Entry.Key,
                        Selected = selectedDeconstructKey == r.Entry.Key
                    };

                    var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.88f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                    {
                        Stretch = true,
                        RelativeSpacing = 0.02f
                    };

                    var sprite = r.Prefab.InventoryIcon ?? r.Prefab.Sprite;
                    new GUIImage(new RectTransform(new Vector2(0.11f, 1f), rowLayout.RectTransform), sprite, scaleToFit: true)
                    {
                        CanBeFocused = false,
                        Color = r.Prefab.InventoryIcon != null ? r.Prefab.InventoryIconColor : r.Prefab.SpriteColor
                    };

                    string qSuffix = r.Entry.Key.Quality > 0 ? $" Q{r.Entry.Key.Quality}" : string.Empty;
                    new GUITextBlock(new RectTransform(new Vector2(0.64f, 1f), rowLayout.RectTransform), $"{r.Name}{qSuffix}", GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
                    {
                        AutoScaleHorizontal = true,
                        CanBeFocused = false
                    };

                    new GUITextBlock(new RectTransform(new Vector2(0.25f, 1f), rowLayout.RectTransform), $"x{r.Entry.TotalCount}", Color.LightCyan, GUIStyle.SmallFont, Alignment.CenterRight)
                    {
                        AutoScaleHorizontal = true,
                        CanBeFocused = false
                    };
                }
            }
            else
            {
                var rules = currentState?.AutoRules ?? Array.Empty<XeNetAutoRuleEntry>();
                int added = 0;
                for (int i = 0; i < rules.Length; i++)
                {
                    var rule = rules[i];
                    ItemPrefab.Prefabs.TryGet(rule.TargetIdentifier, out var prefab);
                    string itemName = viewModel.GetLocalizedName(rule.TargetIdentifier, prefab);
                    string kindTag = FormatAutoRuleKindTag(rule.Kind);

                    if (hasQuery && !XeSearchMatcher.Matches(query, itemName, rule.TargetIdentifier.Value, prefab?.Description?.Value, prefab?.Tags))
                    {
                        continue;
                    }

                    added++;
                    var rowFrame = new GUIFrame(new RectTransform(new Point(rowW, rowH), catalogListBox.Content.RectTransform), "ListBoxElement")
                    {
                        UserData = rule,
                        Selected = selectedRuleId == rule.RuleId
                    };

                    var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.88f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                    {
                        Stretch = true,
                        RelativeSpacing = 0.02f
                    };

                    var sprite = prefab?.InventoryIcon ?? prefab?.Sprite;
                    if (sprite != null && prefab != null)
                    {
                        new GUIImage(new RectTransform(new Vector2(0.11f, 1f), rowLayout.RectTransform), sprite, scaleToFit: true)
                        {
                            CanBeFocused = false,
                            Color = prefab.InventoryIcon != null ? prefab.InventoryIconColor : prefab.SpriteColor
                        };
                    }

                    string countStr = rule.Kind switch
                    {
                        XeAutoRuleKind.MaintainStock => $"{rule.CurrentCount}/{rule.TargetCount}",
                        XeAutoRuleKind.AutoRefill => $"0%:{rule.CurrentCount}",
                        _ => $"{rule.CurrentCount}->{rule.TargetCount}"
                    };
                    new GUITextBlock(new RectTransform(new Vector2(0.62f, 1f), rowLayout.RectTransform), $"{kindTag} · {itemName} ({countStr})", GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
                    {
                        AutoScaleHorizontal = true,
                        CanBeFocused = false
                    };

                    var (statusText, statusColor) = FormatAutoRuleStatus(rule.Status);
                    new GUITextBlock(new RectTransform(new Vector2(0.27f, 1f), rowLayout.RectTransform), statusText, statusColor, GUIStyle.SmallFont, Alignment.CenterRight)
                    {
                        AutoScaleHorizontal = true,
                        CanBeFocused = false
                    };
                }

                if (added == 0)
                {
                    new GUITextBlock(new RectTransform(new Point(rowW, rowH * 2), catalogListBox.Content.RectTransform), TextManager.Get("xe.craft.autorule.empty").Fallback("No custom rules. 0% consumables auto-refill globally when enabled above; select any recipe/item to add +Auto-Stock / +Auto-Decon."), GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.Center, wrap: true)
                    {
                        CanBeFocused = false
                    };
                }
            }

            catalogListBox.BarScroll = prevScroll;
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

        private void RefreshDetail(bool force)
        {
            if (detailListBox == null || selectedTitleLabel == null) { return; }

            string sig = $"{(int)mode}:{selectedRecipeHash}:{selectedDeconstructKey.Identifier}:{selectedDeconstructKey.Quality}:{selectedRuleId}:{orderQuantity}:{lastCatalogViewVersion}:{conditionStockVersion}:{supportedMachineIds.Count}:{ComputeAutoRulesSignature(currentState?.AutoRules)}:{ComputeDeficitSignature(currentState?.DeficitSummary)}";
            if (!force && string.Equals(sig, lastDetailSig, StringComparison.Ordinal))
            {
                return;
            }
            lastDetailSig = sig;

            var desiredRows = new List<(LocalizedString Text, Color Color)>(12);

            if (mode == CraftingMode.Craft)
            {
                if (selectedRecipeHash == 0 || !XeRecipeCatalog.TryGetSpec(selectedRecipeHash, out var spec))
                {
                    selectedTitleLabel.Text = TextManager.Get("xe.craft.selecthint").Fallback("Select a recipe or stored item on the left");
                    if (queueOrderBtn != null) queueOrderBtn.Enabled = false;
                    if (addAutoRuleBtn != null) addAutoRuleBtn.Enabled = false;
                }
                else
                {
                    string itemName = GetRecipeDisplayName(spec, null);
                    int cycles = (int)Math.Ceiling((double)Math.Max(1, orderQuantity) / spec.OutputAmount);
                    int produced = cycles * spec.OutputAmount;
                    string perCyclePart = spec.OutputAmount > 1
                        ? " | " + TextManager.GetWithVariable("xe.craft.percycle", "%1", spec.OutputAmount.ToString()).Fallback($"x{spec.OutputAmount}/cycle").Value
                        : string.Empty;
                    selectedTitleLabel.Text = $"{itemName} (x{produced}{perCyclePart}) · {GetRecipeMachineTag(spec)}";

                    var plan = XeCraftingPlanner.PlanCraft(
                        spec,
                        orderQuantity,
                        XeRecipeCatalog.GetSpecsByTarget(),
                        totalStockByIdentifier,
                        supportedMachineIds,
                        isRecipeUnlocked: IsSpecUnlocked,
                        usableOnlyStock: stockByIdentifier,
                        conditionStock: conditionStock);
                    bool hasMachine = XeCraftingPlanner.IsRecipeSupported(spec, supportedMachineIds);
                    if (queueOrderBtn != null) queueOrderBtn.Enabled = plan.CanCraft && hasMachine;
                    if (addAutoRuleBtn != null) addAutoRuleBtn.Enabled = true;

                    desiredRows.Add((TextManager.Get("xe.craft.ingredients").Fallback("Required Ingredients (Stock / Needed):"), GUIStyle.TextColorNormal));
                    for (int i = 0; i < spec.Ingredients.Count; i++)
                    {
                        var ing = spec.Ingredients[i];
                        int need = ing.Amount * cycles;
                        int have = GetDisplayedIngredientCount(ing);
                        string ingName = viewModel.GetLocalizedName(ing.DefaultItem);
                        string condHint = FormatIngredientConditionHint(ing);
                        Color color = have >= need ? GUIStyle.Green : GUIStyle.Orange;
                        desiredRows.Add(($"  {ingName}{condHint}: {have} / {need}", color));
                    }

                    if (plan.Steps.Count > 1)
                    {
                        desiredRows.Add((TextManager.Get("xe.craft.substeps").Fallback("Auto Sub-Crafting Steps:"), Color.Cyan));
                        for (int i = 0; i < plan.Steps.Count - 1; i++)
                        {
                            var st = plan.Steps[i];
                            desiredRows.Add(($"  {viewModel.GetLocalizedName(st.TargetIdentifier)} x{st.TotalOutputAmount}", Color.LightCyan));
                        }
                    }

                    if (!hasMachine)
                    {
                        desiredRows.Add((TextManager.Get("xe.result.nocompatiblemachine").Fallback("No compatible machine online"), GUIStyle.Red));
                    }
                    else if (plan.Missing.Count > 0)
                    {
                        desiredRows.Add((TextManager.Get("xe.craft.missing").Fallback("Missing Base Materials:"), GUIStyle.Red));
                        for (int i = 0; i < plan.Missing.Count; i++)
                        {
                            var m = plan.Missing[i];
                            desiredRows.Add(($"  {viewModel.GetLocalizedName(m.Identifier)} x{m.MissingCount}", GUIStyle.Red));
                        }
                    }
                }
            }
            else if (mode == CraftingMode.Deconstruct)
            {
                if (selectedDeconstructKey.Identifier.IsEmpty ||
                    !ItemPrefab.Prefabs.TryGet(selectedDeconstructKey.Identifier, out var prefab) ||
                    prefab == null)
                {
                    selectedTitleLabel.Text = TextManager.Get("xe.craft.selecthint").Fallback("Select a recipe or stored item on the left");
                    if (queueOrderBtn != null) queueOrderBtn.Enabled = false;
                    if (addAutoRuleBtn != null) addAutoRuleBtn.Enabled = false;
                }
                else
                {
                    int stockCount = GetSelectedDeconstructStock();
                    string itemName = viewModel.GetLocalizedName(selectedDeconstructKey.Identifier, prefab);
                    string qSuffix = selectedDeconstructKey.Quality > 0 ? $" Q{selectedDeconstructKey.Quality}" : string.Empty;
                    selectedTitleLabel.Text = $"{itemName}{qSuffix} ({stockCount})";

                    bool hasDecon = HasOnlineDeconstructor();
                    if (queueOrderBtn != null) queueOrderBtn.Enabled = hasDecon && stockCount > 0;
                    if (addAutoRuleBtn != null) addAutoRuleBtn.Enabled = true;

                    desiredRows.Add((TextManager.Get("xe.craft.outputs").Fallback("Deconstruction Outputs:"), GUIStyle.TextColorNormal));
                    foreach (var outItem in prefab.DeconstructItems)
                    {
                        string outName = viewModel.GetLocalizedName(outItem.ItemIdentifier);
                        int totalOut = outItem.Amount * Math.Clamp(orderQuantity, 1, Math.Max(1, stockCount));
                        desiredRows.Add(($"  {outName} x{totalOut}", Color.LightCyan));
                    }

                    if (!hasDecon)
                    {
                        desiredRows.Add((TextManager.Get("xe.result.nocompatiblemachine").Fallback("No deconstructor online"), GUIStyle.Red));
                    }
                }
            }
            else
            {
                bool hasRule = TryGetSelectedAutoRule(out var selectedRule);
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

                if (!hasRule)
                {
                    selectedTitleLabel.Text = TextManager.Get("xe.craft.autorule.title").Fallback("Auto-Stock & Outpost Deficit Overview");
                }
                else
                {
                    ItemPrefab.Prefabs.TryGet(selectedRule.TargetIdentifier, out var rPrefab);
                    string itemName = viewModel.GetLocalizedName(selectedRule.TargetIdentifier, rPrefab);
                    string kindTag = FormatAutoRuleKindTag(selectedRule.Kind);
                    var (statusText, statusColor) = FormatAutoRuleStatus(selectedRule.Status);
                    selectedTitleLabel.Text = $"{kindTag} · {itemName}";

                    desiredRows.Add(($"{TextManager.Get("xe.craft.autorule.status").Fallback("Rule Status").Value}: {statusText}", statusColor));
                    if (selectedRule.Kind == XeAutoRuleKind.MaintainStock)
                    {
                        desiredRows.Add(($"{TextManager.Get("xe.craft.autorule.stockline").Fallback("Usable / Target / In-Flight").Value}: {selectedRule.CurrentCount} / {selectedRule.TargetCount} (+{selectedRule.InFlightCount})", GUIStyle.TextColorNormal));
                    }
                    else if (selectedRule.Kind == XeAutoRuleKind.AutoRefill)
                    {
                        desiredRows.Add(($"{TextManager.Get("xe.craft.autorule.refillline").Fallback("0% Empty / In-Flight").Value}: {selectedRule.CurrentCount} / +{selectedRule.InFlightCount}", Color.LightCyan));
                    }
                    else
                    {
                        desiredRows.Add(($"{TextManager.Get("xe.craft.autorule.deconline").Fallback("Stock / Keep Target / In-Flight").Value}: {selectedRule.CurrentCount} / {selectedRule.TargetCount} / -{selectedRule.InFlightCount}", Color.LightCyan));
                    }
                }

                var deficits = currentState?.DeficitSummary ?? Array.Empty<XeNetMissingMaterialSummary>();
                if (deficits.Length > 0)
                {
                    desiredRows.Add((TextManager.Get("xe.craft.deficitheader").Fallback("Outpost Shopping Deficit Summary:"), GUIStyle.Orange));
                    for (int i = 0; i < deficits.Length; i++)
                    {
                        var d = deficits[i];
                        desiredRows.Add(($"  {viewModel.GetLocalizedName(d.Identifier)} x{d.MissingCount}", GUIStyle.Yellow));
                    }
                }
                else if (hasRule)
                {
                    desiredRows.Add((TextManager.Get("xe.craft.nodeficit").Fallback("All active rules have sufficient base materials"), GUIStyle.Green));
                }
            }

            if (detailListBox.Content.CountChildren != detailRowCache.Count)
            {
                detailRowCache.Clear();
                detailListBox.ClearChildren();
            }

            int commonCount = Math.Min(detailRowCache.Count, desiredRows.Count);
            for (int i = 0; i < commonCount; i++)
            {
                var tb = detailRowCache[i];
                var row = desiredRows[i];
                tb.Text = row.Text;
                tb.TextColor = row.Color;
            }

            if (desiredRows.Count > detailRowCache.Count)
            {
                int rowW = Math.Max(120, detailListBox.Content.Rect.Width);
                int rowH = Math.Max(22, GUI.IntScale(24f));
                for (int i = detailRowCache.Count; i < desiredRows.Count; i++)
                {
                    detailRowCache.Add(AddDetailHeader(rowW, rowH, desiredRows[i].Text, desiredRows[i].Color));
                }
                detailListBox.UpdateScrollBarSize();
            }
            else if (detailRowCache.Count > desiredRows.Count)
            {
                for (int i = detailRowCache.Count - 1; i >= desiredRows.Count; i--)
                {
                    detailListBox.Content.RemoveChild(detailRowCache[i]);
                    detailRowCache.RemoveAt(i);
                }
                detailListBox.UpdateScrollBarSize();
            }
        }

        private GUITextBlock AddDetailHeader(int width, int height, LocalizedString text, Color color)
        {
            return new GUITextBlock(new RectTransform(new Point(width, height), detailListBox!.Content.RectTransform), text, color, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
        }

        private void RefreshMachinesAndJobs(bool force)
        {
            if (machineListBox == null || jobListBox == null || machinesHeaderLabel == null || queueHeaderLabel == null)
            {
                return;
            }

            var machines = currentState?.Machines ?? Array.Empty<XeNetMachineSummary>();
            var jobs = currentState?.Jobs ?? Array.Empty<XeNetJobSummary>();

            machinesHeaderLabel.Text = TextManager.GetWithVariable("xe.craft.machinesheader", "%1", machines.Length.ToString())
                .Fallback($"Online Machines ({machines.Length})");
            queueHeaderLabel.Text = TextManager.GetWithVariable("xe.craft.queueheader", "%1", jobs.Length.ToString())
                .Fallback($"Active Job Queue ({jobs.Length})");

            string mSig = ComputeMachinesSignature(machines);
            if (force || !string.Equals(mSig, lastMachinesSig, StringComparison.Ordinal))
            {
                lastMachinesSig = mSig;
                string mStructSig = ComputeMachinesStructureSignature(machines);
                bool canPatchMachines =
                    machines.Length > 0 &&
                    machineRowCache.Count == machines.Length &&
                    machineListBox.Content.CountChildren == machineRowCache.Count &&
                    string.Equals(mStructSig, lastMachinesStructureSig, StringComparison.Ordinal);

                if (canPatchMachines)
                {
                    for (int i = 0; i < machines.Length; i++)
                    {
                        var (text, color, lampStyle, lampLit) = FormatMachineRow(machines[i]);
                        var (lamp, tb) = machineRowCache[i];
                        XeUiChromeHelper.ApplyLampFrameStyle(lamp, lampStyle);
                        lamp.Selected = lampLit;
                        tb.Text = text;
                        tb.TextColor = color;
                    }
                }
                else
                {
                    lastMachinesStructureSig = mStructSig;
                    machineRowCache.Clear();
                    float prevScroll = machineListBox.BarScroll;
                    machineListBox.ClearChildren();
                    int rowW = Math.Max(120, machineListBox.Content.Rect.Width);
                    int rowH = Math.Max(22, GUI.IntScale(24f));

                    if (machines.Length == 0)
                    {
                        new GUITextBlock(new RectTransform(new Point(rowW, rowH), machineListBox.Content.RectTransform), TextManager.Get("xe.craft.nomachines").Fallback("No assemblers, fabricators, or deconstructors online"), GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.Center, wrap: true)
                        {
                            CanBeFocused = false
                        };
                    }
                    else
                    {
                        for (int i = 0; i < machines.Length; i++)
                        {
                            var (text, color, lampStyle, lampLit) = FormatMachineRow(machines[i]);
                            var mRow = new GUILayoutGroup(new RectTransform(new Point(rowW, rowH), machineListBox.Content.RectTransform), isHorizontal: true, Anchor.CenterLeft)
                            {
                                Stretch = true,
                                RelativeSpacing = 0.015f
                            };
                            var lamp = new GUIFrame(new RectTransform(new Vector2(0.75f, 0.75f), mRow.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), lampStyle)
                            {
                                CanBeFocused = false,
                                Selected = lampLit
                            };
                            var tb = new GUITextBlock(new RectTransform(new Vector2(0.92f, 1f), mRow.RectTransform), text, color, GUIStyle.SmallFont, Alignment.CenterLeft)
                            {
                                AutoScaleHorizontal = true,
                                CanBeFocused = false
                            };
                            machineRowCache.Add((lamp, tb));
                        }
                    }
                    machineListBox.BarScroll = prevScroll;
                }
            }

            string jSig = ComputeJobsSignature(jobs);
            if (force || !string.Equals(jSig, lastJobsSig, StringComparison.Ordinal))
            {
                lastJobsSig = jSig;
                string jStructSig = ComputeJobsStructureSignature(jobs);
                bool canPatchJobs =
                    jobs.Length > 0 &&
                    jobRowCache.Count == jobs.Length &&
                    jobListBox.Content.CountChildren == jobRowCache.Count &&
                    string.Equals(jStructSig, lastJobsStructureSig, StringComparison.Ordinal);

                if (canPatchJobs)
                {
                    for (int i = 0; i < jobs.Length; i++)
                    {
                        var (text, color, progressRatio, barColor) = FormatJobRow(jobs[i]);
                        var (tb, bar) = jobRowCache[i];
                        tb.Text = text;
                        tb.TextColor = color;
                        bar.BarSize = progressRatio;
                        bar.Color = barColor;
                    }
                }
                else
                {
                    lastJobsStructureSig = jStructSig;
                    jobRowCache.Clear();
                    float prevScroll = jobListBox.BarScroll;
                    jobListBox.ClearChildren();
                    int rowW = Math.Max(120, jobListBox.Content.Rect.Width);
                    int rowH = Math.Max(26, GUI.IntScale(29f));

                    if (jobs.Length == 0)
                    {
                        new GUITextBlock(new RectTransform(new Point(rowW, rowH), jobListBox.Content.RectTransform), TextManager.Get("xe.craft.nojobs").Fallback("No active automation jobs"), GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.Center)
                        {
                            CanBeFocused = false
                        };
                    }
                    else
                    {
                        for (int i = 0; i < jobs.Length; i++)
                        {
                            var j = jobs[i];
                            var rowFrame = new GUIFrame(new RectTransform(new Point(rowW, rowH), jobListBox.Content.RectTransform), "ListBoxElement");
                            var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.97f, 0.88f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                            {
                                Stretch = true,
                                RelativeSpacing = 0.015f
                            };

                            var (text, stateColor, progressRatio, barColor) = FormatJobRow(j);
                            var tb = new GUITextBlock(new RectTransform(new Vector2(0.68f, 1f), rowLayout.RectTransform), text, stateColor, GUIStyle.SmallFont, Alignment.CenterLeft)
                            {
                                AutoScaleHorizontal = true,
                                CanBeFocused = false
                            };
                            var bar = new GUIProgressBar(new RectTransform(new Vector2(0.22f, 0.65f), rowLayout.RectTransform, Anchor.Center), progressRatio, barColor);
                            jobRowCache.Add((tb, bar));

                            int capturedJobId = j.JobId;
                            new GUIButton(new RectTransform(new Vector2(0.82f, 0.82f), rowLayout.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight), Alignment.Center, "GUICancelButton")
                            {
                                ToolTip = TextManager.Get("xe.craft.cancel").Fallback("Cancel"),
                                OnClicked = (_, _) =>
                                {
                                    XeCommandBus.RequestCancelJob(terminalId, capturedJobId, Character.Controlled);
                                    return true;
                                }
                            };
                        }
                    }
                    jobListBox.BarScroll = prevScroll;
                }
            }
        }

        private (string Text, Color Color, string LampStyle, bool LampLit) FormatMachineRow(XeNetMachineSummary m)
        {
            string kindText = m.Kind switch
            {
                XeMachineKind.AutoAssembler => TextManager.Get("xe.machine.assembler").Fallback("Assembler").Value,
                XeMachineKind.VanillaDeconstructor => TextManager.Get("xe.machine.deconstructor").Fallback("Deconstructor").Value,
                _ => TextManager.Get("xe.machine.fabricator").Fallback("Fabricator").Value
            };
            string statusText;
            Color color;
            string lampStyle;
            bool lampLit;
            if (!m.HasPower)
            {
                statusText = TextManager.Get("xe.machine.nopower").Fallback("No Power").Value;
                color = GUIStyle.Orange;
                lampStyle = "IndicatorLightRed";
                lampLit = true;
            }
            else if (m.IsBusy)
            {
                int pct = Math.Clamp((int)MathF.Round(m.Progress * 100f), 0, 100);
                string targetName = m.ActiveTargetId.IsEmpty ? string.Empty : $" {viewModel.GetLocalizedName(m.ActiveTargetId)}";
                statusText = $"{TextManager.Get("xe.machine.busy").Fallback("Active").Value}{targetName} {pct}%";
                color = GUIStyle.Green;
                lampStyle = "IndicatorLightGreen";
                lampLit = true;
            }
            else
            {
                statusText = TextManager.Get("xe.machine.idle").Fallback("Idle").Value;
                color = GUIStyle.TextColorNormal;
                lampStyle = "IndicatorLightGreen";
                lampLit = false;
            }

            return ($"{kindText}: {statusText}", color, lampStyle, lampLit);
        }

        private (string Text, Color Color, float Progress, Color BarColor) FormatJobRow(XeNetJobSummary j)
        {
            string autoPrefix = j.IsAutoRule
                ? TextManager.Get("xe.craft.badge.auto").Fallback("Auto").Value + " · "
                : string.Empty;
            string targetName = viewModel.GetLocalizedName(j.TargetIdentifier);
            string stateText = TextManager.Get(j.StatusKey).Fallback(j.State.ToString()).Value;
            string workersPart = j.ActiveWorkerCount > 1 ? $" ×{j.ActiveWorkerCount}" : string.Empty;
            float progressRatio = j.TotalCycles > 0
                ? Math.Clamp((j.CompletedCycles + Math.Clamp(j.Progress, 0f, 1f)) / j.TotalCycles, 0f, 1f)
                : Math.Clamp(j.Progress, 0f, 1f);
            Color stateColor = j.State switch
            {
                XeJobState.WaitingPower or XeJobState.WaitingStorage => GUIStyle.Orange,
                XeJobState.Queued when j.StatusKey is "xe.job.waitingmaterials" or "xe.job.waitingpower" or "xe.job.machineoccupied" => GUIStyle.Orange,
                XeJobState.Running or XeJobState.Collecting => GUIStyle.Green,
                _ => GUIStyle.TextColorNormal
            };
            Color barColor = j.State switch
            {
                XeJobState.WaitingPower or XeJobState.WaitingStorage => GUIStyle.Orange,
                XeJobState.Queued when j.StatusKey is "xe.job.waitingmaterials" or "xe.job.waitingpower" or "xe.job.machineoccupied" => GUIStyle.Orange,
                XeJobState.Running or XeJobState.Collecting => GUIStyle.ColorInventoryFull,
                _ => GUIStyle.Blue
            };
            return ($"{autoPrefix}{targetName} ({j.CompletedCycles}/{j.TotalCycles}) {stateText}{workersPart}", stateColor, progressRatio, barColor);
        }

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

        private static string ComputeJobsStructureSignature(XeNetJobSummary[] jobs)
        {
            if (jobs.Length == 0) { return "EMPTY"; }
            var sb = new StringBuilder(jobs.Length * 8);
            for (int i = 0; i < jobs.Length; i++)
            {
                if (i > 0) { sb.Append(','); }
                sb.Append(jobs[i].JobId);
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
                XeCommandBus.RequestAutoRuleUpdate(new XeNetAutoRuleUpdateRequest
                {
                    TerminalId = terminalId,
                    Action = XeAutoRuleAction.Upsert,
                    Kind = XeAutoRuleKind.AutoDeconstruct,
                    TargetIdentifier = selectedDeconstructKey.Identifier,
                    RecipeHash = 0,
                    TargetCount = 0,
                    TriggerBelow = 0,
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

        private static (string Text, Color Color) FormatAutoRuleStatus(XeAutoRuleStatus status) => status switch
        {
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
                if (machines[i].Kind == XeMachineKind.VanillaDeconstructor && machines[i].HasPower)
                {
                    return true;
                }
            }
            return false;
        }

        private static string GetRecipeMachineTag(XeRecipeSpec spec)
        {
            bool hasMed = false;
            for (int i = 0; i < spec.SuitableFabricators.Count; i++)
            {
                if (spec.SuitableFabricators[i].Value.Equals("medicalfabricator", StringComparison.OrdinalIgnoreCase))
                {
                    hasMed = true;
                }
                if (spec.SuitableFabricators[i].Value.Equals("fabricator", StringComparison.OrdinalIgnoreCase))
                {
                    return TextManager.Get("xe.craft.badge.fab").Fallback("Fabricator").Value;
                }
            }

            return hasMed
                ? TextManager.Get("xe.craft.badge.med").Fallback("Medical").Value
                : TextManager.Get("xe.craft.badge.asm").Fallback("Assembler").Value;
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
            bool useCond = ing.HasConditionConstraint;
            int Lookup(Identifier id)
            {
                if (id.IsEmpty) { return 0; }
                if (useCond)
                {
                    return conditionStock.TryGetValue((id, ing.MinCondPermille, ing.MaxCondPermille), out int c) ? c : 0;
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
            var sb = new StringBuilder(64);
            sb.Append((int)mode).Append('|')
              .Append(craftableOnly).Append('|')
              .Append(searchQuery).Append('|')
              .Append(lastCatalogViewVersion).Append('|')
              .Append(conditionStockVersion).Append('|');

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

        private static string ComputeJobsSignature(XeNetJobSummary[] jobs)
        {
            var sb = new StringBuilder(128);
            sb.Append(jobs.Length);
            for (int i = 0; i < jobs.Length; i++)
            {
                var j = jobs[i];
                int pct = Math.Clamp((int)MathF.Round(j.Progress * 100f), 0, 100);
                sb.Append(';').Append(j.JobId).Append(':').Append((int)j.State)
                  .Append(':').Append(j.CompletedCycles).Append('/').Append(j.TotalCycles)
                  .Append(':').Append(j.ActiveWorkerCount)
                  .Append(':').Append(pct).Append(':').Append(j.StatusKey);
            }
            return sb.ToString();
        }
    }
}
#endif
