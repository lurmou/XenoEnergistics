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
    public sealed class XeCraftingTab
    {
        private enum CraftingMode
        {
            Craft = 0,
            Deconstruct = 1,
            AutoRules = 2
        }

        private enum CraftMachineFilter
        {
            All = 0,
            Fabricator = 1,
            Medical = 2
        }

        private enum CraftSortMode
        {
            CraftableFirst = 0,
            Category = 1,
            Name = 2,
            Stock = 3
        }

        private enum DeconSortMode
        {
            CountDesc = 0,
            NameAsc = 1,
            Category = 2
        }

        private static readonly MapEntityCategory[] FilterCategories =
        {
            MapEntityCategory.Material,
            MapEntityCategory.Medical,
            MapEntityCategory.Weapon,
            MapEntityCategory.Diving,
            MapEntityCategory.Equipment,
            MapEntityCategory.Fuel,
            MapEntityCategory.Electrical,
            MapEntityCategory.Misc
        };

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
        private GUIImage? modeCraftIcon;
        private GUIImage? modeDeconstructIcon;
        private GUIImage? modeAutoRulesIcon;
        private GUITextBlock? modeCraftLabel;
        private GUITextBlock? modeDeconstructLabel;
        private GUITextBlock? modeAutoRulesLabel;
        private GUIFrame? craftSubBar;
        private GUIFrame? deconSubBar;
        private GUIFrame? autoRulesSubBar;
        private GUITickBox? autoRefillTick;
        private GUIButton? autoRefillThresholdBtn;
        private GUITextBox? craftSearchBox;
        private GUITextBox? deconSearchBox;
        private GUITextBox? autoSearchBox;
        private GUIButton? craftableOnlyBtn;
        private GUIButton? machineFilterBtn;
        private GUIImage? machineFilterIcon;
        private GUIButton? craftSortBtn;
        private GUIImage? craftSortIcon;
        private GUIButton? deconSortBtn;
        private GUIImage? deconSortIcon;
        private readonly List<GUIButton> categoryButtons = new();
        private GUIButton? favFilterBtn;
        private GUIImage? favFilterIcon;
        private GUIListBox? catalogListBox;

        private GUILayoutGroup? topLayout;
        private GUIFrame? selectedIconFrame;
        private GUIImage? selectedItemIcon;
        private GUITextBlock? selectedTitleLabel;
        private GUITextBlock? selectedMetaLabel;
        private GUIButton? navBackBtn;
        private GUIButton? selectedFavBtn;
        private GUIImage? selectedFavIcon;
        private GUIListBox? detailListBox;
        private GUILayoutGroup? qtyRow;
        private GUIFrame? actionHost;
        private GUITextBox? qtyInputBox;
        private GUIButton? maxQtyBtn;
        private GUILayoutGroup? orderActionRow;
        private GUILayoutGroup? ruleActionRow;
        private GUIButton? queueOrderBtn;
        private GUIImage? queueOrderIcon;
        private GUITextBlock? queueOrderLabel;
        private GUIButton? addAutoRuleBtn;
        private GUITextBlock? addAutoRuleLabel;
        private GUIButton? saveRuleBtn;
        private GUIButton? toggleRuleBtn;
        private GUIButton? deleteRuleBtn;
        private bool updatingQtyBox;
        private bool updatingSearchBoxes;

        private bool monitorViewOpen;
        private GUIFrame? orderViewHost;
        private GUIFrame? monitorViewHost;
        private GUILayoutGroup? monitorStripRow;
        private GUIButton? monitorStripClickArea;
        private GUITickBox? monitorStripLamp;
        private GUITextBlock? monitorStripSummaryLabel;
        private GUIFrame? monitorStripBarHost;
        private GUIProgressBar? monitorStripProgressBar;
        private GUITextBlock? monitorStripPctLabel;
        private GUILayoutGroup? monitorBarLayout;
        private GUIButton? monitorStripEjectBtn;
        private GUIButton? openMonitorBtn;
        private GUIImage? openMonitorIcon;
        private GUITextBlock? openMonitorLabel;
        private GUITextBlock? monitorViewTitleLabel;
        private GUIButton? clearQueueBtn;
        private GUIButton? backToOrderBtn;

        private GUITextBlock? machinesHeaderLabel;
        private GUIListBox? machineListBox;
        private GUITextBlock? queueHeaderLabel;
        private GUIListBox? jobListBox;

        private CraftingMode mode = CraftingMode.Craft;
        private bool craftableOnly = false;
        private MapEntityCategory? categoryFilter;
        private bool favoritesOnlyFilter;
        private CraftMachineFilter machineFilter = CraftMachineFilter.All;
        private CraftSortMode craftSortMode = CraftSortMode.CraftableFirst;
        private DeconSortMode deconSortMode = DeconSortMode.CountDesc;
        private readonly Stack<uint> recipeNavHistory = new();
        private string searchQuery = string.Empty;
        private uint selectedRecipeHash;
        private Identifier selectedTargetId = Identifier.Empty;
        private XeItemKey selectedDeconstructKey;
        private int selectedRuleId;
        private ushort selectedMachineFilterId;
        private int orderQuantity = 1;

        private XeNetAutomationStateSync? currentState;
        private double nextRefreshTime;
        private double nextCatalogRebuildTime;
        private bool catalogPendingRebuild;
        private int lastCatalogViewVersion = -1;
        private int conditionStockVersion = 0;
        private string lastCatalogSig = string.Empty;
        private string lastCatalogStructureSig = string.Empty;
        private string lastDetailSig = string.Empty;
        private string lastDetailStructureSig = string.Empty;
        private string lastMachinesSig = string.Empty;
        private string lastMachinesStructureSig = string.Empty;
        private string lastJobsSig = string.Empty;
        private string lastJobsStructureSig = string.Empty;
        private string lastMonitorStripSig = string.Empty;
        private int lastMachinesRowWidth;
        private int lastJobsRowWidth;
        private bool stateRequested;

        private enum DetailRowKind
        {
            SectionHeader,
            ItemCard,
            TextLine,
            DescriptionBlock
        }

        private readonly struct DetailRowSpec
        {
            public readonly DetailRowKind Kind;
            public readonly Identifier ItemId;
            public readonly LocalizedString LeftText;
            public readonly Color LeftColor;
            public readonly string RightText;
            public readonly Color RightColor;
            public readonly bool JumpToRecipe;

            public DetailRowSpec(
                DetailRowKind kind,
                Identifier itemId,
                LocalizedString leftText,
                Color leftColor,
                string rightText = "",
                Color? rightColor = null,
                bool jumpToRecipe = false)
            {
                Kind = kind;
                ItemId = itemId;
                LeftText = leftText;
                LeftColor = leftColor;
                RightText = rightText;
                RightColor = rightColor ?? leftColor;
                JumpToRecipe = jumpToRecipe;
            }
        }

        private readonly List<(GUIFrame Frame, GUIImage StarIcon, GUITextBlock LeftLabel, GUITextBlock StockLabel, GUIFrame StatusDot, GUITextBlock RightLabel)> catalogRowCache = new();
        private readonly List<(DetailRowKind Kind, GUITextBlock? LeftLabel, GUITextBlock? RightLabel, GUIComponent? Tile)> detailSlotCache = new();
        private readonly List<(ushort EntityId, GUIFrame Frame, GUITickBox? Lamp, GUITextBlock? TitleLabel, GUITextBlock? StatusLabel)> machineRowCache = new();
        private readonly List<(GUITextBlock TitleLabel, GUITextBlock StatusLabel, GUIProgressBar Bar, GUITextBlock PctLabel)> jobRowCache = new();

        public XeCraftingTab(ushort terminalId, TerminalViewModel viewModel)
        {
            this.terminalId = terminalId;
            this.viewModel = viewModel;
        }

        public void Build(GUIFrame root)
        {
            root.ClearChildren();
            monitorViewOpen = false;
            lastCatalogViewVersion = -1;
            conditionStockVersion = 0;
            conditionStock.Clear();
            lastCatalogSig = string.Empty;
            lastCatalogStructureSig = string.Empty;
            lastDetailSig = string.Empty;
            lastDetailStructureSig = string.Empty;
            lastMachinesSig = string.Empty;
            lastMachinesStructureSig = string.Empty;
            lastJobsSig = string.Empty;
            lastJobsStructureSig = string.Empty;
            lastMonitorStripSig = string.Empty;
            lastMachinesRowWidth = 0;
            lastJobsRowWidth = 0;
            catalogRowCache.Clear();
            categoryButtons.Clear();
            recipeNavHistory.Clear();
            detailSlotCache.Clear();
            machineRowCache.Clear();
            jobRowCache.Clear();
            stateRequested = false;
            nextRefreshTime = 0;
            nextCatalogRebuildTime = 0;
            catalogPendingRebuild = false;

            orderViewHost = new GUIFrame(new RectTransform(Vector2.One, root.RectTransform), style: null)
            {
                Visible = true
            };
            var split = new GUILayoutGroup(new RectTransform(Vector2.One, orderViewHost.RectTransform), isHorizontal: true, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.014f
            };

            BuildLeftCatalogColumn(split);
            BuildRightInspectorColumn(split);

            monitorViewHost = new GUIFrame(new RectTransform(Vector2.One, root.RectTransform), style: null)
            {
                Visible = false,
                IgnoreLayoutGroups = true
            };
            BuildFullProductionMonitor(monitorViewHost);

            XeUiChromeHelper.FlushLayout(root);
        }

        private void SetMonitorViewOpen(bool open)
        {
            if (monitorViewOpen == open &&
                orderViewHost != null && orderViewHost.Visible == !open &&
                monitorViewHost != null && monitorViewHost.Visible == open)
            {
                return;
            }

            monitorViewOpen = open;
            if (orderViewHost != null) { orderViewHost.Visible = !open; }
            if (monitorViewHost != null) { monitorViewHost.Visible = open; }

            if (open)
            {
                XeUiChromeHelper.FlushLayout(monitorViewHost);
                RefreshMachinesAndJobs(force: true);
                XeUiChromeHelper.FlushLayout(monitorViewHost, commitVisible: true);
            }
            else
            {
                XeUiChromeHelper.FlushLayout(orderViewHost);
                RefreshDetail(force: false);
                RefreshMachinesAndJobs(force: false);
                XeUiChromeHelper.FlushLayout(orderViewHost, commitVisible: true);
            }
        }

        public void OnTabActivated()
        {
            bool firstOpen = !stateRequested || string.IsNullOrEmpty(lastCatalogSig);
            bool versionChanged = lastCatalogViewVersion != viewModel.Version;
            stateRequested = true;
            nextRefreshTime = Timing.TotalTime + 0.35;
            XeCommandBus.RequestAutomationState(terminalId, forceFull: firstOpen);
            RefreshAll(force: firstOpen || versionChanged);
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

        private GUITextBox? GetActiveSearchBox() => mode switch
        {
            CraftingMode.Deconstruct => deconSearchBox,
            CraftingMode.AutoRules => autoSearchBox,
            _ => craftSearchBox
        };

        private void SyncSearchBoxTexts(string value)
        {
            updatingSearchBoxes = true;
            try
            {
                if (craftSearchBox != null && !string.Equals(craftSearchBox.Text, value, StringComparison.Ordinal))
                {
                    craftSearchBox.Text = value;
                }
                if (deconSearchBox != null && !string.Equals(deconSearchBox.Text, value, StringComparison.Ordinal))
                {
                    deconSearchBox.Text = value;
                }
                if (autoSearchBox != null && !string.Equals(autoSearchBox.Text, value, StringComparison.Ordinal))
                {
                    autoSearchBox.Text = value;
                }
            }
            finally
            {
                updatingSearchBoxes = false;
            }
        }

        private void SwitchCraftingMode(CraftingMode nextMode)
        {
            if (mode == nextMode) { return; }
            mode = nextMode;
            orderQuantity = 1;
            searchQuery = string.Empty;
            SyncSearchBoxTexts(string.Empty);
            UpdateModeButtons();
            RefreshAll(force: true);
        }

        public void RefreshIfNeeded()
        {
            double now = Timing.TotalTime;

            var activeSearch = GetActiveSearchBox();
            if (activeSearch != null && activeSearch.Selected)
            {
                if (PlayerInput.KeyHit(Keys.Escape))
                {
                    activeSearch.Deselect();
                }
                else if (PlayerInput.PrimaryMouseButtonClicked() && !activeSearch.Rect.Contains(PlayerInput.MousePosition))
                {
                    activeSearch.Deselect();
                }
            }

            if (!monitorViewOpen &&
                GUI.KeyboardDispatcher.Subscriber == null &&
                PlayerInput.KeyHit(Keys.P) &&
                catalogListBox != null &&
                GUI.IsMouseOn(catalogListBox))
            {
                foreach (var child in catalogListBox.Content.Children)
                {
                    if (child.UserData == null || !GUI.IsMouseOn(child)) { continue; }
                    Identifier favId = child.UserData switch
                    {
                        XeRecipeSpec sp => sp.TargetIdentifier,
                        XeItemKey k => k.Identifier,
                        XeNetAutoRuleEntry r => r.TargetIdentifier,
                        _ => Identifier.Empty
                    };
                    if (!favId.IsEmpty)
                    {
                        bool nowFav = viewModel.ToggleItemFavorite(terminalId, favId);
                        UpdateFilterAndSortButtons();
                        if (favId == GetSelectedFavoriteIdentifier())
                        {
                            UpdateSelectedHeaderControls(favId, nowFav);
                        }
                        RefreshCatalog(force: true);
                    }
                    break;
                }
            }

            if (!stateRequested)
            {
                OnTabActivated();
                return;
            }

            if (now >= nextRefreshTime)
            {
                if (Authority.IsServerAuthority && XeServices.Automation != null)
                {
                    nextRefreshTime = now + 0.25;
                    ApplyAutomationState(XeServices.Automation.BuildAutomationState(terminalId));
                }
                else
                {
                    bool hasJobs = currentState.HasValue && currentState.Value.Jobs != null && currentState.Value.Jobs.Length > 0;
                    nextRefreshTime = now + (hasJobs ? 0.5 : 1.5);
                    XeCommandBus.RequestAutomationState(terminalId, forceFull: false);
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
            categoryFilter = null;
            favoritesOnlyFilter = false;
            machineFilter = CraftMachineFilter.All;
            recipeNavHistory.Clear();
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

            string targetName = viewModel.GetLocalizedName(targetId);
            searchQuery = targetName;
            SyncSearchBoxTexts(targetName);

            if (monitorViewOpen)
            {
                SetMonitorViewOpen(false);
            }

            OnTabActivated();
            SyncQtyInputBoxText();
            qtyInputBox?.Select();
            qtyInputBox?.SelectAll();
        }

        private void BuildLeftCatalogColumn(GUILayoutGroup split)
        {
            var leftFrame = new GUIFrame(new RectTransform(new Vector2(0.42f, 1f), split.RectTransform), "InnerFrameDark");
            leftLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.955f, 0.96f), leftFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = false,
                RelativeSpacing = 0.010f
            };
            var layout = leftLayout;

            // Row 1 (0.072f): Compact AE2-style Icon+Label Mode Tabs
            var modeRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.072f), layout.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };

            modeCraftBtn = XeUiChromeHelper.CreateIconLabelButton(
                new RectTransform(new Vector2(0.32f, 1f), modeRow.RectTransform),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ModeCraft),
                TextManager.Get("xe.craft.mode.craft").Fallback("Craft"),
                TextManager.Get("xe.craft.mode.craft").Fallback("Craft"),
                () => SwitchCraftingMode(CraftingMode.Craft),
                out modeCraftIcon,
                out modeCraftLabel,
                style: "GUIButtonSmall",
                iconRatio: 0.25f,
                iconScale: 0.78f);

            modeDeconstructBtn = XeUiChromeHelper.CreateIconLabelButton(
                new RectTransform(new Vector2(0.32f, 1f), modeRow.RectTransform),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ModeDeconstruct),
                TextManager.Get("xe.craft.mode.deconstruct").Fallback("Deconstruct"),
                TextManager.Get("xe.craft.mode.deconstruct").Fallback("Deconstruct"),
                () => SwitchCraftingMode(CraftingMode.Deconstruct),
                out modeDeconstructIcon,
                out modeDeconstructLabel,
                style: "GUIButtonSmall",
                iconRatio: 0.25f,
                iconScale: 0.78f);

            modeAutoRulesBtn = XeUiChromeHelper.CreateIconLabelButton(
                new RectTransform(new Vector2(0.36f, 1f), modeRow.RectTransform),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ModeAutoRules),
                TextManager.Get("xe.craft.mode.autorules").Fallback("Auto Rules"),
                TextManager.Get("xe.craft.mode.autorules").Fallback("Auto Rules"),
                () => SwitchCraftingMode(CraftingMode.AutoRules),
                out modeAutoRulesIcon,
                out modeAutoRulesLabel,
                style: "GUIButtonSmall",
                iconRatio: 0.22f,
                iconScale: 0.78f);

            // Row 2 (0.072f): Fixed-height sub-bar host prevents left column jitter when switching tabs
            var subBarHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.072f), layout.RectTransform), style: null);

            craftSubBar = new GUIFrame(new RectTransform(Vector2.One, subBarHost.RectTransform), style: null)
            {
                Visible = mode == CraftingMode.Craft
            };
            var craftSubRow = new GUILayoutGroup(new RectTransform(Vector2.One, craftSubBar.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };
            craftSearchBox = CreateModeSearchBox(craftSubRow.RectTransform, 0.54f);
            craftableOnlyBtn = new GUIButton(new RectTransform(new Vector2(0.22f, 1f), craftSubRow.RectTransform), TextManager.Get("xe.craft.craftableonly").Fallback("Craftable"), Alignment.Center, "GUIButtonSmall")
            {
                Selected = craftableOnly,
                ToolTip = TextManager.Get("fabricator.onlyshowavailable.tooltip"),
                OnClicked = (btn, _) =>
                {
                    craftableOnly = !craftableOnly;
                    btn.Selected = craftableOnly;
                    RefreshCatalog(force: true);
                    return true;
                }
            };
            craftableOnlyBtn.TextBlock.AutoScaleHorizontal = true;

            machineFilterBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.68f, 0.68f), craftSubRow.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight),
                GetMachineFilterSprite(machineFilter),
                string.Empty,
                CycleMachineFilter,
                out machineFilterIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.72f);

            craftSortBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.68f, 0.68f), craftSubRow.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight),
                GetCraftSortSprite(craftSortMode),
                string.Empty,
                CycleCraftSort,
                out craftSortIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.72f);

            deconSubBar = new GUIFrame(new RectTransform(Vector2.One, subBarHost.RectTransform), style: null)
            {
                Visible = mode == CraftingMode.Deconstruct
            };
            var deconSubRow = new GUILayoutGroup(new RectTransform(Vector2.One, deconSubBar.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };
            deconSearchBox = CreateModeSearchBox(deconSubRow.RectTransform, 0.88f);
            deconSortBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.68f, 0.68f), deconSubRow.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight),
                GetDeconSortSprite(deconSortMode),
                string.Empty,
                CycleDeconSort,
                out deconSortIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.72f);

            autoRulesSubBar = new GUIFrame(new RectTransform(Vector2.One, subBarHost.RectTransform), style: null)
            {
                Visible = mode == CraftingMode.AutoRules
            };
            var autoSubRow = new GUILayoutGroup(new RectTransform(Vector2.One, autoRulesSubBar.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            autoSearchBox = CreateModeSearchBox(autoSubRow.RectTransform, 0.44f);
            var refillFrame = new GUIFrame(new RectTransform(new Vector2(0.36f, 1f), autoSubRow.RectTransform), "ListBoxElement");
            autoRefillTick = new GUITickBox(new RectTransform(new Vector2(0.94f, 0.90f), refillFrame.RectTransform, Anchor.Center), TextManager.Get("xe.craft.autorefillshort").Fallback("Auto-Refill"), GUIStyle.SmallFont)
            {
                Selected = currentState?.AutoRefillEmptyEnabled ?? true,
                ToolTip = TextManager.Get("xe.craft.autorefillglobal.tip"),
                OnSelected = box =>
                {
                    XeCommandBus.RequestAutoRuleUpdate(new XeNetAutoRuleUpdateRequest
                    {
                        TerminalId = terminalId,
                        Action = XeAutoRuleAction.SetAutoRefillEmpty,
                        Enabled = box.Selected
                    }, Character.Controlled);
                    return true;
                }
            };
            autoRefillTick.TextBlock.AutoScaleHorizontal = true;
            int initPct = currentState?.AutoRefillThresholdPct ?? 99;
            autoRefillThresholdBtn = new GUIButton(new RectTransform(new Vector2(0.18f, 1f), autoSubRow.RectTransform), $"≤{initPct}%", style: "GUIButtonSmall")
            {
                ToolTip = TextManager.Get("xe.craft.autorefillthreshold.tip"),
                OnClicked = (_, _) =>
                {
                    int curPct = currentState?.AutoRefillThresholdPct ?? 99;
                    int nextPct = XenoEnergistics.Automation.XeAutomationService.NextAutoRefillThresholdPreset(curPct);
                    XeCommandBus.RequestAutoRuleUpdate(new XeNetAutoRuleUpdateRequest
                    {
                        TerminalId = terminalId,
                        Action = XeAutoRuleAction.SetAutoRefillThreshold,
                        TargetCount = nextPct
                    }, Character.Controlled);
                    return true;
                }
            };

            // Row 3 (0.064f): Always-visible Vanilla Category Icons + Favorites Star (zero jitter across all 3 modes)
            var categoryBarFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.064f), layout.RectTransform), style: null)
            {
                Color = Color.Transparent,
                OutlineColor = Color.Transparent,
                CanBeFocused = false
            };
            var catIconsRow = new GUILayoutGroup(new RectTransform(Vector2.One, categoryBarFrame.RectTransform, Anchor.CenterLeft), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = false,
                AbsoluteSpacing = 3
            };

            var allBtn = new GUIButton(new RectTransform(new Vector2(0.92f, 0.92f), catIconsRow.RectTransform, Anchor.CenterLeft, null, null, null, ScaleBasis.BothHeight), Alignment.Center, "CategoryButton.All")
            {
                ToolTip = TextManager.Get("MapEntityCategory.All"),
                Selected = !categoryFilter.HasValue && !favoritesOnlyFilter,
                UserData = null,
                OnClicked = OnCategoryClicked
            };
            categoryButtons.Add(allBtn);

            for (int i = 0; i < FilterCategories.Length; i++)
            {
                var cat = FilterCategories[i];
                var catBtn = new GUIButton(new RectTransform(new Vector2(0.92f, 0.92f), catIconsRow.RectTransform, Anchor.CenterLeft, null, null, null, ScaleBasis.BothHeight), Alignment.Center, "CategoryButton." + cat)
                {
                    ToolTip = TextManager.Get("MapEntityCategory." + cat),
                    Selected = categoryFilter == cat && !favoritesOnlyFilter,
                    UserData = cat,
                    OnClicked = OnCategoryClicked
                };
                categoryButtons.Add(catBtn);
            }

            new GUIFrame(new RectTransform(new Point(2, Math.Max(14, GUI.IntScale(16f))), catIconsRow.RectTransform, Anchor.CenterLeft, isFixedSize: true), style: null)
            {
                Color = new Color(90, 125, 120, 140),
                OutlineColor = Color.Transparent,
                CanBeFocused = false
            };

            favFilterBtn = XeUiChromeHelper.CreateFramelessIconButton(
                new RectTransform(new Vector2(0.92f, 0.92f), catIconsRow.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetStarIconSprite(),
                TextManager.Get("xe.craft.favfilter.tip").Fallback("Favorites only (hover + P to pin)"),
                () =>
                {
                    GetActiveSearchBox()?.Deselect();
                    favoritesOnlyFilter = !favoritesOnlyFilter;
                    if (favoritesOnlyFilter)
                    {
                        categoryFilter = null;
                    }
                    UpdateFilterAndSortButtons();
                    RefreshCatalog(force: true);
                },
                out favFilterIcon,
                XeRuleIconHelper.VanillaIconNormal,
                iconScale: 0.84f);

            // Row 4 (0.762f): Catalog List
            catalogListBox = new GUIListBox(new RectTransform(new Vector2(1f, 0.762f), layout.RectTransform), isHorizontal: false)
            {
                Spacing = 2,
                PlaySoundOnSelect = true,
                OnSelected = OnCatalogRowSelected
            };

            UpdateFilterAndSortButtons();
        }

        private GUITextBox CreateModeSearchBox(RectTransform parent, float widthFrac)
        {
            var box = new GUITextBox(new RectTransform(new Vector2(widthFrac, 1f), parent), searchQuery, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true)
            {
                OverflowClip = true
            };
            box.OnTextChanged += (_, text) =>
            {
                if (updatingSearchBoxes) { return true; }
                searchQuery = text ?? string.Empty;
                catalogPendingRebuild = true;
                nextCatalogRebuildTime = Timing.TotalTime + 0.12;
                return true;
            };
            box.OnEnterPressed += (tb, _) =>
            {
                tb.Deselect();
                return true;
            };
            return box;
        }

        private bool OnCategoryClicked(GUIButton button, object userData)
        {
            GetActiveSearchBox()?.Deselect();
            MapEntityCategory? chosen = userData is MapEntityCategory c ? c : null;
            if (chosen.HasValue && categoryFilter == chosen && !favoritesOnlyFilter)
            {
                chosen = null;
            }
            favoritesOnlyFilter = false;
            categoryFilter = chosen;
            UpdateFilterAndSortButtons();
            RefreshCatalog(force: true);
            return true;
        }

        private void CycleMachineFilter()
        {
            machineFilter = (CraftMachineFilter)(((int)machineFilter + 1) % 3);
            UpdateFilterAndSortButtons();
            RefreshCatalog(force: true);
        }

        private void CycleCraftSort()
        {
            craftSortMode = (CraftSortMode)(((int)craftSortMode + 1) % 4);
            UpdateFilterAndSortButtons();
            RefreshCatalog(force: true);
        }

        private void CycleDeconSort()
        {
            deconSortMode = (DeconSortMode)(((int)deconSortMode + 1) % 3);
            UpdateFilterAndSortButtons();
            RefreshCatalog(force: true);
        }

        private static Sprite? GetMachineFilterSprite(CraftMachineFilter filter)
        {
            if (filter == CraftMachineFilter.Medical &&
                ItemPrefab.Prefabs.TryGet("medicalfabricator".ToIdentifier(), out var medPrefab))
            {
                return medPrefab.InventoryIcon ?? medPrefab.Sprite;
            }
            if (ItemPrefab.Prefabs.TryGet("fabricator".ToIdentifier(), out var fabPrefab))
            {
                return fabPrefab.InventoryIcon ?? fabPrefab.Sprite;
            }
            return XeRuleIconHelper.GetMiscFallbackSprite();
        }

        private static Sprite? GetCraftSortSprite(CraftSortMode sort) => sort switch
        {
            CraftSortMode.Category => XeRuleIconHelper.GetCategoryStyleSprite("All") ?? XeRuleIconHelper.GetUiIconSprite(XeUiIcon.SortCount),
            CraftSortMode.Name => XeRuleIconHelper.GetSortNameIconSprite(),
            CraftSortMode.Stock => XeRuleIconHelper.GetBalanceIconSprite(),
            _ => XeRuleIconHelper.GetUiIconSprite(XeUiIcon.SortCount)
        };

        private static Sprite? GetDeconSortSprite(DeconSortMode sort) => sort switch
        {
            DeconSortMode.NameAsc => XeRuleIconHelper.GetSortNameIconSprite(),
            DeconSortMode.Category => XeRuleIconHelper.GetCategoryStyleSprite("All") ?? XeRuleIconHelper.GetUiIconSprite(XeUiIcon.SortCount),
            _ => XeRuleIconHelper.GetUiIconSprite(XeUiIcon.SortCount)
        };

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
                    ? new Color(255, 204, 52, 255)
                    : new Color(130, 148, 150, 155);
            }

            if (machineFilterBtn != null)
            {
                string mfLabel = machineFilter switch
                {
                    CraftMachineFilter.Fabricator => TextManager.Get("xe.craft.machinefilter.fab").Fallback("Fabricator").Value,
                    CraftMachineFilter.Medical => TextManager.Get("xe.craft.machinefilter.med").Fallback("Medical Fabricator").Value,
                    _ => TextManager.Get("xe.craft.machinefilter.all").Fallback("All Machines").Value
                };
                machineFilterBtn.Selected = machineFilter != CraftMachineFilter.All;
                machineFilterBtn.ToolTip = TextManager.GetWithVariable("xe.craft.machinefilter.tip", "%1", mfLabel)
                    .Fallback($"Machine filter: {mfLabel}");
            }
            if (machineFilterIcon != null)
            {
                machineFilterIcon.Sprite = GetMachineFilterSprite(machineFilter);
                machineFilterIcon.Color = machineFilter != CraftMachineFilter.All
                    ? XeRuleIconHelper.CyanActive
                    : new Color(145, 168, 172);
            }

            if (craftSortBtn != null)
            {
                string csLabel = craftSortMode switch
                {
                    CraftSortMode.Category => TextManager.Get("xe.craft.sort.category").Fallback("Category").Value,
                    CraftSortMode.Name => TextManager.Get("xe.craft.sort.name").Fallback("Name").Value,
                    CraftSortMode.Stock => TextManager.Get("xe.craft.sort.stock").Fallback("Stock").Value,
                    _ => TextManager.Get("xe.craft.sort.craftable").Fallback("Craftable First").Value
                };
                craftSortBtn.ToolTip = TextManager.GetWithVariable("xe.craft.sort.tip", "%1", csLabel)
                    .Fallback($"Sort: {csLabel}");
            }
            if (craftSortIcon != null)
            {
                craftSortIcon.Sprite = GetCraftSortSprite(craftSortMode);
                craftSortIcon.Color = XeRuleIconHelper.VanillaFramedIconNormal;
            }

            if (deconSortBtn != null)
            {
                string dsLabel = deconSortMode switch
                {
                    DeconSortMode.NameAsc => TextManager.Get("xe.craft.sort.name").Fallback("Name").Value,
                    DeconSortMode.Category => TextManager.Get("xe.craft.sort.category").Fallback("Category").Value,
                    _ => TextManager.Get("xe.craft.sort.stock").Fallback("Stock").Value
                };
                deconSortBtn.ToolTip = TextManager.GetWithVariable("xe.craft.sort.tip", "%1", dsLabel)
                    .Fallback($"Sort: {dsLabel}");
            }
            if (deconSortIcon != null)
            {
                deconSortIcon.Sprite = GetDeconSortSprite(deconSortMode);
                deconSortIcon.Color = XeRuleIconHelper.VanillaFramedIconNormal;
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
                Color = new Color(14, 24, 28, 160),
                OutlineColor = new Color(70, 110, 112, 95),
                CanBeFocused = false
            };
            var selHdrRow = new GUILayoutGroup(new RectTransform(new Vector2(0.975f, 0.86f), selHdrHost.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.014f
            };
            selectedIconFrame = new GUIFrame(new RectTransform(new Vector2(0.94f, 0.94f), selHdrRow.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), "ListBoxElement")
            {
                Color = new Color(195, 225, 230, 95),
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
            selectedMetaLabel = new GUITextBlock(new RectTransform(new Vector2(1f, 0.44f), selTitleStack.RectTransform), string.Empty, new Color(168, 204, 210), GUIStyle.SmallFont, Alignment.CenterLeft)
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
            navBackBtn = new GUIButton(new RectTransform(new Vector2(0.62f, 0.62f), hdrToolsRow.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight), "\u2190", Alignment.Center, "GUIButtonSmall")
            {
                Visible = false,
                Enabled = false,
                OnClicked = (_, _) =>
                {
                    NavigateRecipeBack();
                    return true;
                }
            };
            navBackBtn.TextBlock.AutoScaleHorizontal = true;

            selectedFavBtn = XeUiChromeHelper.CreateFramelessIconButton(
                new RectTransform(new Vector2(0.64f, 0.64f), hdrToolsRow.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetStarIconSprite(),
                TextManager.Get("xe.craft.favbtn.tip").Fallback("Toggle favorite (pin to top)"),
                ToggleSelectedFavorite,
                out selectedFavIcon,
                new Color(120, 138, 140, 105),
                iconScale: 0.88f);
            selectedFavBtn.HoverColor = new Color(255, 204, 52, 30);
            selectedFavBtn.SelectedColor = Color.Transparent;
            selectedFavBtn.PressedColor = new Color(255, 204, 52, 55);
            selectedFavBtn.Visible = false;

            detailListBox = new GUIListBox(new RectTransform(new Vector2(1f, 0.674f), topLayout.RectTransform), isHorizontal: false)
            {
                Spacing = 5
            };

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
                TextColor = XeRuleIconHelper.CyanActive,
                OnClicked = (_, _) =>
                {
                    ApplyMaxQuantity();
                    return true;
                }
            };
            maxQtyBtn.TextBlock.AutoScaleHorizontal = true;

            actionHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.086f), topLayout.RectTransform), null);

            orderActionRow = new GUILayoutGroup(new RectTransform(Vector2.One, actionHost.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f,
                Visible = mode != CraftingMode.AutoRules
            };
            queueOrderBtn = XeUiChromeHelper.CreateIconLabelButton(
                new RectTransform(new Vector2(0.58f, 0.96f), orderActionRow.RectTransform),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ModeCraft),
                TextManager.Get("xe.craft.queuecraft").Fallback("Queue Craft"),
                TextManager.Get("xe.craft.queuecraft").Fallback("Queue Craft"),
                SubmitCurrentOrder,
                out queueOrderIcon,
                out queueOrderLabel,
                iconTint: new Color(235, 255, 250, 255),
                textColor: new Color(240, 255, 252, 255),
                style: "GUIButtonSmall",
                iconRatio: 0.16f,
                iconScale: 0.72f);
            XeUiChromeHelper.ApplyPrimaryButtonStyle(queueOrderBtn);

            addAutoRuleBtn = XeUiChromeHelper.CreateIconLabelButton(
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
            saveRuleBtn = new GUIButton(new RectTransform(new Vector2(0.40f, 1f), ruleActionRow.RectTransform), TextManager.Get("xe.craft.autorule.save").Fallback("Save Target"), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    SaveSelectedRuleTarget();
                    return true;
                }
            };
            saveRuleBtn.TextBlock.AutoScaleHorizontal = true;
            XeUiChromeHelper.ApplyPrimaryButtonStyle(saveRuleBtn);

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
            XeUiChromeHelper.ApplyDangerButtonStyle(deleteRuleBtn);

            // Bottom Compact 1-Line Live Production Status Strip + AE2-style Queue Monitor Button
            var monitorBarFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.089f), rightCol.RectTransform), "InnerFrameDark");
            monitorBarLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.965f, 0.78f), monitorBarFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };

            monitorStripClickArea = new GUIButton(new RectTransform(new Vector2(0.775f, 1f), monitorBarLayout.RectTransform), string.Empty, Alignment.CenterLeft, style: null)
            {
                Color = Color.Transparent,
                HoverColor = new Color(40, 72, 86, 75),
                PressedColor = new Color(26, 52, 64, 120),
                OnClicked = (_, _) =>
                {
                    SetMonitorViewOpen(true);
                    return true;
                }
            };
            monitorStripRow = new GUILayoutGroup(new RectTransform(new Vector2(0.985f, 0.90f), monitorStripClickArea.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.016f,
                CanBeFocused = false
            };

            monitorStripLamp = new GUITickBox(new RectTransform(new Vector2(0.74f, 0.74f), monitorStripRow.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), string.Empty, GUIStyle.SmallFont, "IndicatorLightGreen")
            {
                CanBeFocused = false
            };
            XeUiChromeHelper.ApplyLampStyle(monitorStripLamp, "IndicatorLightGreen", lit: false);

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

            monitorStripEjectBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.92f, 0.92f), monitorBarLayout.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ActionEject),
                TextManager.Get("xe.craft.eject.tip").Fallback("Eject finished outputs waiting for storage space beside this terminal"),
                () => XeCommandBus.RequestEjectJobOutput(terminalId, 0, Character.Controlled),
                out _,
                GUIStyle.Orange,
                iconScale: 0.70f);
            monitorStripEjectBtn.Visible = false;
            monitorStripEjectBtn.IgnoreLayoutGroups = true;

            openMonitorBtn = XeUiChromeHelper.CreateIconLabelButton(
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
                TextManager.GetWithVariables("xe.craft.monitor.title", ("%1", "0"), ("%2", "0")).Fallback("Production Monitor · 0 Machines · 0 Jobs"),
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
            XeUiChromeHelper.PopulateToolbarExtras(monitorActions, "crafting.monitor.actions", 0.90f);

            clearQueueBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.90f, 0.90f), monitorActions.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ActionTrash),
                TextManager.Get("xe.craft.clearqueue.tip").Fallback("Cancel all queued and running automation jobs and return staged ingredients"),
                () => XeCommandBus.RequestCancelAllJobs(terminalId, Character.Controlled),
                out _,
                XeRuleIconHelper.DangerIconTint,
                iconScale: 0.72f);
            clearQueueBtn.Enabled = false;
            XeUiChromeHelper.ApplyDangerButtonStyle(clearQueueBtn);

            backToOrderBtn = XeUiChromeHelper.CreateFramedIconButton(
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
            machineListBox = new GUIListBox(new RectTransform(new Vector2(1f, 0.932f), machinesCol.RectTransform), isHorizontal: false)
            {
                Spacing = 2,
                PlaySoundOnSelect = true,
                OnSelected = (_, userData) =>
                {
                    ushort nextFilter = userData is ushort id ? id : (ushort)0;
                    if (selectedMachineFilterId != nextFilter)
                    {
                        selectedMachineFilterId = nextFilter;
                        RefreshMachinesAndJobs(force: true);
                    }
                    return true;
                }
            };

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
            jobListBox = new GUIListBox(new RectTransform(new Vector2(1f, 0.932f), jobsCol.RectTransform), isHorizontal: false)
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
            XeUiChromeHelper.SetIconLabelButtonColors(modeCraftBtn, modeCraftIcon, modeCraftLabel, mode == CraftingMode.Craft, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaIconNormal);
            XeUiChromeHelper.SetIconLabelButtonColors(modeDeconstructBtn, modeDeconstructIcon, modeDeconstructLabel, mode == CraftingMode.Deconstruct, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaIconNormal);
            XeUiChromeHelper.SetIconLabelButtonColors(modeAutoRulesBtn, modeAutoRulesIcon, modeAutoRulesLabel, mode == CraftingMode.AutoRules, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaIconNormal);
            if (craftSubBar != null) craftSubBar.Visible = mode == CraftingMode.Craft;
            if (deconSubBar != null) deconSubBar.Visible = mode == CraftingMode.Deconstruct;
            if (autoRulesSubBar != null) autoRulesSubBar.Visible = mode == CraftingMode.AutoRules;
            if (autoRefillTick != null)
            {
                bool refillOn = currentState?.AutoRefillEmptyEnabled ?? true;
                autoRefillTick.SetSelected(refillOn, callOnSelected: false);
            }
            if (autoRefillThresholdBtn != null)
            {
                int pct = currentState?.AutoRefillThresholdPct ?? 99;
                autoRefillThresholdBtn.Text = $"≤{pct}%";
                autoRefillThresholdBtn.Enabled = currentState?.AutoRefillEmptyEnabled ?? true;
            }
            if (craftableOnlyBtn != null)
            {
                craftableOnlyBtn.Selected = craftableOnly;
            }
            if (orderActionRow != null) orderActionRow.Visible = mode != CraftingMode.AutoRules;
            if (ruleActionRow != null) ruleActionRow.Visible = mode == CraftingMode.AutoRules;
            if (queueOrderLabel != null)
            {
                queueOrderLabel.Text = mode == CraftingMode.Craft
                    ? TextManager.Get("xe.craft.queuecraft").Fallback("Queue Craft")
                    : TextManager.Get("xe.craft.queuedeconstruct").Fallback("Queue Deconstruct");
            }
            if (queueOrderIcon != null)
            {
                queueOrderIcon.Sprite = XeRuleIconHelper.GetUiIconSprite(mode == CraftingMode.Craft ? XeUiIcon.ModeCraft : XeUiIcon.ModeDeconstruct);
            }
            if (addAutoRuleLabel != null)
            {
                addAutoRuleLabel.Text = mode == CraftingMode.Craft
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
            if (machineFilter == CraftMachineFilter.All) { return true; }
            bool hasMed = false;
            bool hasFab = false;
            for (int i = 0; i < spec.SuitableFabricators.Count; i++)
            {
                string v = spec.SuitableFabricators[i].Value;
                if (v.Equals("medicalfabricator", StringComparison.OrdinalIgnoreCase)) { hasMed = true; }
                else if (v.Equals("fabricator", StringComparison.OrdinalIgnoreCase)) { hasFab = true; }
            }
            if (machineFilter == CraftMachineFilter.Medical) { return hasMed; }
            return hasFab || !hasMed;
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

        private void AddCatalogCategoryHeader(int rowW, int headerH, LocalizedString text, Color color)
        {
            var bar = new GUIFrame(new RectTransform(new Point(rowW, headerH), catalogListBox!.Content.RectTransform, isFixedSize: true), style: null)
            {
                Color = new Color(16, 28, 34, 155),
                CanBeFocused = false,
                UserData = null
            };
            var row = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.90f), bar.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f,
                CanBeFocused = false
            };
            new GUITextBlock(new RectTransform(new Vector2(0.70f, 1f), row.RectTransform), text, color, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                Padding = Vector4.Zero,
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            new GUIFrame(new RectTransform(new Vector2(0.28f, 0.14f), row.RectTransform, Anchor.CenterLeft), "HorizontalLine")
            {
                Color = color * 0.55f,
                CanBeFocused = false
            };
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

                var structSb = new StringBuilder(rows.Count * 12 + 36);
                structSb.Append("CRAFT|").Append(rowW).Append('|').Append((int)activeSort).Append('|').Append(showCatHeaders ? 'H' : 'N').Append('|');
                for (int i = 0; i < rows.Count; i++)
                {
                    structSb.Append(rows[i].Spec.RecipeHash).Append(':').Append(rows[i].IsFav ? '1' : '0').Append(rows[i].Tier == -2 ? 'L' : 'U').Append(';');
                }
                string structSig = structSb.ToString();

                if (rows.Count > 0 &&
                    string.Equals(structSig, lastCatalogStructureSig, StringComparison.Ordinal) &&
                    catalogRowCache.Count == rows.Count)
                {
                    for (int i = 0; i < rows.Count; i++)
                    {
                        var r = rows[i];
                        var cached = catalogRowCache[i];
                        cached.Frame.UserData = r.Spec;
                        cached.Frame.Selected = selectedRecipeHash == r.Spec.RecipeHash;
                        XeUiChromeHelper.SetClippedRowToolTip(cached.Frame, catalogListBox, BuildCatalogRowTooltip(r.Prefab, r.Spec, r.IsUnlocked, r.StockCount));
                        cached.StarIcon.Visible = r.IsFav;
                        cached.StarIcon.IgnoreLayoutGroups = !r.IsFav;
                        string label = r.Spec.OutputAmount > 1 ? $"{r.Name} \u00d7{r.Spec.OutputAmount}" : r.Name;
                        cached.LeftLabel.Text = label;
                        cached.LeftLabel.TextColor = r.Tier == -2 ? GUIStyle.TextColorDim : GUIStyle.TextColorNormal;
                        cached.StockLabel.Text = r.StockCount > 0 ? $"\u00d7{r.StockCount}" : string.Empty;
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

                for (int i = 0; i < rows.Count; i++)
                {
                    var r = rows[i];
                    if (r.Tier == -2 && !insertedLockedHeader)
                    {
                        insertedLockedHeader = true;
                        AddCatalogCategoryHeader(rowW, catHdrH, TextManager.Get("fabricatorrequiresrecipe").Fallback("Requires recipe"), GUIStyle.Red);
                    }
                    else if (r.Tier != -2 && showCatHeaders && !r.IsFav)
                    {
                        if (prevFavGroup || prevCatHeader != r.Cat)
                        {
                            prevCatHeader = r.Cat;
                            AddCatalogCategoryHeader(rowW, catHdrH, TextManager.Get("MapEntityCategory." + r.Cat).Fallback(r.Cat.ToString()), new Color(135, 220, 235));
                        }
                    }
                    prevFavGroup = r.IsFav && r.Tier != -2;

                    var rowFrame = new GUIFrame(new RectTransform(new Point(rowW, rowH), catalogListBox.Content.RectTransform, isFixedSize: true), "ListBoxElement")
                    {
                        UserData = r.Spec,
                        Selected = selectedRecipeHash == r.Spec.RecipeHash
                    };
                    XeUiChromeHelper.SetClippedRowToolTip(rowFrame, catalogListBox, BuildCatalogRowTooltip(r.Prefab, r.Spec, r.IsUnlocked, r.StockCount));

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

                    var stockLbl = new GUITextBlock(new RectTransform(new Vector2(0.11f, 1f), rowLayout.RectTransform), r.StockCount > 0 ? $"\u00d7{r.StockCount}" : string.Empty, Color.LightCyan, GUIStyle.SmallFont, Alignment.CenterRight)
                    {
                        Padding = Vector4.Zero,
                        AutoScaleHorizontal = true,
                        CanBeFocused = false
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
                    catalogRowCache.Add((rowFrame, starImg, leftLbl, stockLbl, statusDot, rightLbl));
                }

                if (rows.Count == 0)
                {
                    new GUITextBlock(new RectTransform(new Point(rowW, rowH * 2), catalogListBox.Content.RectTransform, isFixedSize: true), TextManager.Get("noitemsheader").Fallback("No items"), GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.Center)
                    {
                        CanBeFocused = false
                    };
                }

                XeUiChromeHelper.FlushListBox(catalogListBox, prevScroll);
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
                    if (!ItemPrefab.Prefabs.TryGet(entry.Key.Identifier, out var prefab) || prefab == null) { continue; }
                    if (!prefab.AllowDeconstruct || prefab.DeconstructItems.IsEmpty) { continue; }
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

                var structSb = new StringBuilder(rows.Count * 16 + 32);
                structSb.Append("DECON|").Append(rowW).Append('|').Append((int)dSort).Append('|').Append(showCatHeaders ? 'H' : 'N').Append('|');
                for (int i = 0; i < rows.Count; i++)
                {
                    structSb.Append(rows[i].Entry.Key.Identifier.Value).Append(':').Append(rows[i].Entry.Key.Quality).Append(':').Append(rows[i].IsFav ? '1' : '0').Append(';');
                }
                string structSig = structSb.ToString();

                if (rows.Count > 0 &&
                    string.Equals(structSig, lastCatalogStructureSig, StringComparison.Ordinal) &&
                    catalogRowCache.Count == rows.Count)
                {
                    for (int i = 0; i < rows.Count; i++)
                    {
                        var r = rows[i];
                        var cached = catalogRowCache[i];
                        cached.Frame.UserData = r.Entry.Key;
                        cached.Frame.Selected = selectedDeconstructKey == r.Entry.Key;
                        XeUiChromeHelper.SetClippedRowToolTip(cached.Frame, catalogListBox, BuildCatalogRowTooltip(r.Prefab, null, true, r.Entry.TotalCount));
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

                for (int i = 0; i < rows.Count; i++)
                {
                    var r = rows[i];
                    if (showCatHeaders && !r.IsFav && (prevFavGroup || prevCatHeader != r.Cat))
                    {
                        prevCatHeader = r.Cat;
                        AddCatalogCategoryHeader(rowW, catHdrH, TextManager.Get("MapEntityCategory." + r.Cat).Fallback(r.Cat.ToString()), new Color(135, 220, 235));
                    }
                    prevFavGroup = r.IsFav;

                    var rowFrame = new GUIFrame(new RectTransform(new Point(rowW, rowH), catalogListBox.Content.RectTransform, isFixedSize: true), "ListBoxElement")
                    {
                        UserData = r.Entry.Key,
                        Selected = selectedDeconstructKey == r.Entry.Key
                    };
                    XeUiChromeHelper.SetClippedRowToolTip(rowFrame, catalogListBox, BuildCatalogRowTooltip(r.Prefab, null, true, r.Entry.TotalCount));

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
                    var leftLbl = new GUITextBlock(new RectTransform(new Vector2(0.66f, 1f), rowLayout.RectTransform), $"{r.Name}{qSuffix}", GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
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
                    catalogRowCache.Add((rowFrame, starImg, leftLbl, stockLbl, dummyDot, rightLbl));
                }

                if (rows.Count == 0)
                {
                    new GUITextBlock(new RectTransform(new Point(rowW, rowH * 2), catalogListBox.Content.RectTransform, isFixedSize: true), TextManager.Get("noitemsheader").Fallback("No items"), GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.Center)
                    {
                        CanBeFocused = false
                    };
                }

                XeUiChromeHelper.FlushListBox(catalogListBox, prevScroll);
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
                            XeAutoRuleKind.AutoRefill => $"0%:{rule.CurrentCount}",
                            _ => $"{rule.CurrentCount}->{rule.TargetCount}"
                        };
                        cached.LeftLabel.Text = $"{kindTag} \u00b7 {itemName} ({countStr})";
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
                        XeAutoRuleKind.AutoRefill => $"0%:{rule.CurrentCount}",
                        _ => $"{rule.CurrentCount}->{rule.TargetCount}"
                    };
                    var leftLbl = new GUITextBlock(new RectTransform(new Vector2(0.64f, 1f), rowLayout.RectTransform), $"{kindTag} \u00b7 {itemName} ({countStr})", GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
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
                    catalogRowCache.Add((rowFrame, starImg, leftLbl, stockLbl, statusDot, rightLbl));
                }

                if (matchedRules.Count == 0)
                {
                    new GUITextBlock(new RectTransform(new Point(rowW, rowH * 2), catalogListBox.Content.RectTransform, isFixedSize: true), TextManager.Get("xe.craft.autorule.emptyshort").Fallback("No custom rules"), GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.Center)
                    {
                        CanBeFocused = false
                    };
                }

                XeUiChromeHelper.FlushListBox(catalogListBox, prevScroll);
            }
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
            string sig = $"{(int)mode}:{selectedRecipeHash}:{selectedDeconstructKey.Identifier}:{selectedDeconstructKey.Quality}:{selectedRuleId}:{orderQuantity}:{lastCatalogViewVersion}:{conditionStockVersion}:{supportedMachineIds.Count}:{autoRefillEnabled}:{autoRefillThresholdPct}:{detailContentW}:{activeIsFav}:{recipeNavHistory.Count}:{ComputeAutoRulesSignature(currentState?.AutoRules)}:{ComputeDeficitSignature(currentState?.DeficitSummary)}";
            if (!force && string.Equals(sig, lastDetailSig, StringComparison.Ordinal))
            {
                return;
            }
            lastDetailSig = sig;

            var desiredRows = new List<DetailRowSpec>(14);
            ItemPrefab? headerPrefab = null;
            string metaText = string.Empty;
            LocalizedString metaTooltip = string.Empty;
            Color metaColor = new Color(168, 204, 210);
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
                        ? " \u00b7 " + TextManager.GetWithVariable("xe.craft.percycle", "%1", spec.OutputAmount.ToString()).Fallback($"x{spec.OutputAmount}/cycle").Value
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
                    metaText = $"{GetRecipeMachineTag(spec)} \u00b7 {estTimeText}{perCyclePart} \u00b7 {stockText} \u00b7 {fixedQualText}";
                    metaTooltip = $"{TextManager.GetWithVariable("xe.craft.meta.cycletime", "%1", $"{spec.RequiredTime:0.#}").Fallback($"{spec.RequiredTime:0.#}s").Value}\n{TextManager.Get("xe.craft.qualitynote.tip").Value}";
                    metaColor = isUnlocked ? new Color(168, 204, 210) : GUIStyle.Orange;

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
                            if (k > 0) { skillSb.Append(" \u00b7 "); }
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
                        new Color(135, 220, 235)));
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
                    selectedTitleLabel.Text = $"{itemName}{qSuffix}";

                    string deconTag = TextManager.Get("xe.machine.deconstructor").Fallback("Deconstructor").Value;
                    string dTime = TextManager.GetWithVariable("xe.craft.meta.decontime", "%1", $"{prefab.DeconstructTime:0.#}")
                        .Fallback($"{prefab.DeconstructTime:0.#}s").Value;
                    string stockText = TextManager.GetWithVariable("xe.craft.meta.stock", "%1", stockCount.ToString())
                        .Fallback($"Stock: {stockCount}").Value;
                    metaText = $"{deconTag} \u00b7 {dTime} \u00b7 {stockText}";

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
                        new Color(135, 220, 235)));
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
                    selectedTitleLabel.Text = $"{kindTag} \u00b7 {itemName}";
                    metaText = $"{TextManager.Get("xe.craft.autorule.status").Fallback("Rule Status").Value}: {statusText}";
                    metaColor = statusColor;

                    desiredRows.Add(new DetailRowSpec(
                        DetailRowKind.TextLine,
                        Identifier.Empty,
                        $"‖color:{dimHex}‖{TextManager.Get("xe.craft.autorule.status").Fallback("Rule Status").Value}:‖color:end‖ ‖color:{statusHex}‖{statusText}‖color:end‖",
                        statusColor));
                    if (selectedRule.Kind == XeAutoRuleKind.MaintainStock)
                    {
                        desiredRows.Add(new DetailRowSpec(
                            DetailRowKind.TextLine,
                            Identifier.Empty,
                            $"‖color:{dimHex}‖{TextManager.Get("xe.craft.autorule.stockline").Fallback("Usable / Target / In-Flight").Value}:‖color:end‖ ‖color:{brightHex}‖{selectedRule.CurrentCount} / {selectedRule.TargetCount}‖color:end‖ ‖color:{cyanHex}‖(+{selectedRule.InFlightCount})‖color:end‖",
                            GUIStyle.TextColorNormal));
                    }
                    else if (selectedRule.Kind == XeAutoRuleKind.AutoRefill)
                    {
                        desiredRows.Add(new DetailRowSpec(
                            DetailRowKind.TextLine,
                            Identifier.Empty,
                            $"‖color:{dimHex}‖{TextManager.Get("xe.craft.autorule.refillline").Fallback("0% Empty / In-Flight").Value}:‖color:end‖ ‖color:{brightHex}‖{selectedRule.CurrentCount}‖color:end‖ / ‖color:{cyanHex}‖+{selectedRule.InFlightCount}‖color:end‖",
                            Color.LightCyan));
                    }
                    else
                    {
                        desiredRows.Add(new DetailRowSpec(
                            DetailRowKind.TextLine,
                            Identifier.Empty,
                            $"‖color:{dimHex}‖{TextManager.Get("xe.craft.autorule.deconline").Fallback("Stock / Keep Target / In-Flight").Value}:‖color:end‖ ‖color:{brightHex}‖{selectedRule.CurrentCount} / {selectedRule.TargetCount}‖color:end‖ ‖color:{cyanHex}‖(-{selectedRule.InFlightCount})‖color:end‖",
                            Color.LightCyan));
                    }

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

            if (selectedMetaLabel != null)
            {
                selectedMetaLabel.Text = metaText;
                selectedMetaLabel.TextColor = metaColor;
                selectedMetaLabel.ToolTip = metaTooltip;
            }
            UpdateSelectedHeaderControls(activeFavId, activeIsFav);
            SetSelectedHeaderIcon(headerPrefab);

            int rowW = detailContentW;
            int headerH = Math.Max(20, GUI.IntScale(22f));
            int tileH = Math.Max(42, GUI.IntScale(44f));
            int textH = Math.Max(22, GUI.IntScale(24f));
            int cols = rowW >= 580 ? 3 : 2;

            var detailStructSb = new StringBuilder(desiredRows.Count * 20 + 24);
            detailStructSb.Append(rowW).Append('|').Append(cols).Append('|');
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

            if (string.Equals(detailStructSig, lastDetailStructureSig, StringComparison.Ordinal) &&
                detailSlotCache.Count == desiredRows.Count)
            {
                for (int i = 0; i < desiredRows.Count; i++)
                {
                    var r = desiredRows[i];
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
                        if (slot.Tile != null)
                        {
                            slot.Tile.ToolTip = string.IsNullOrEmpty(r.RightText)
                                ? r.LeftText.Value
                                : $"{r.LeftText.Value} ({r.RightText})";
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

            for (int i = 0; i < desiredRows.Count; )
            {
                var r = desiredRows[i];
                if (r.Kind == DetailRowKind.ItemCard)
                {
                    int groupEnd = i + 1;
                    while (groupEnd < desiredRows.Count && desiredRows[groupEnd].Kind == DetailRowKind.ItemCard)
                    {
                        groupEnd++;
                    }
                    for (int rowStart = i; rowStart < groupEnd; rowStart += cols)
                    {
                        int count = Math.Min(cols, groupEnd - rowStart);
                        AddDetailItemCardRow(rowW, tileH, cols, desiredRows, rowStart, count);
                    }
                    i = groupEnd;
                }
                else if (r.Kind == DetailRowKind.SectionHeader)
                {
                    AddDetailSectionHeader(rowW, headerH, r.LeftText, r.LeftColor);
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

            XeUiChromeHelper.FlushListBox(detailListBox, prevScroll);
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

        private void NavigateRecipeBack()
        {
            while (recipeNavHistory.Count > 0)
            {
                uint prevHash = recipeNavHistory.Pop();
                if (!XeRecipeCatalog.TryGetSpec(prevHash, out var prevSpec)) { continue; }
                mode = CraftingMode.Craft;
                selectedRecipeHash = prevSpec.RecipeHash;
                selectedTargetId = prevSpec.TargetIdentifier;
                orderQuantity = Math.Max(1, prevSpec.OutputAmount);
                SyncQtyInputBoxText();
                RefreshCatalog(force: true);
                RefreshDetail(force: true);
                return;
            }
            RefreshDetail(force: true);
        }

        private void SetSelectedHeaderIcon(ItemPrefab? prefab)
        {
            if (selectedItemIcon == null) { return; }
            var sprite = prefab?.InventoryIcon ?? prefab?.Sprite;
            selectedItemIcon.Sprite = sprite;
            selectedItemIcon.Color = prefab != null
                ? (prefab.InventoryIcon != null ? prefab.InventoryIconColor : prefab.SpriteColor)
                : Color.White;
            selectedItemIcon.Visible = sprite != null;
            if (selectedIconFrame != null)
            {
                selectedIconFrame.Visible = sprite != null;
                selectedIconFrame.IgnoreLayoutGroups = sprite == null;
            }
            (selectedIconFrame?.Parent as GUILayoutGroup)?.Recalculate();
        }

        private bool HasCraftableRecipeForItem(Identifier itemId)
        {
            if (itemId.IsEmpty) { return false; }
            var specs = XeRecipeCatalog.GetSpecsForTarget(itemId);
            for (int i = 0; i < specs.Count; i++)
            {
                var s = specs[i];
                if (!s.HideForNonTraitors && s.RequiredMoney <= 0 && IsSpecUnlocked(s))
                {
                    return true;
                }
            }
            return false;
        }

        private void JumpToCraftRecipe(Identifier itemId)
        {
            if (itemId.IsEmpty) { return; }
            var specs = XeRecipeCatalog.GetSpecsForTarget(itemId);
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
            if (chosen == null) { return; }
            if (mode == CraftingMode.Craft && selectedRecipeHash != 0 && selectedRecipeHash != chosen.RecipeHash)
            {
                if (recipeNavHistory.Count == 0 || recipeNavHistory.Peek() != selectedRecipeHash)
                {
                    recipeNavHistory.Push(selectedRecipeHash);
                }
            }
            mode = CraftingMode.Craft;
            selectedRecipeHash = chosen.RecipeHash;
            selectedTargetId = chosen.TargetIdentifier;
            orderQuantity = Math.Max(1, chosen.OutputAmount);
            SyncQtyInputBoxText();
            UpdateModeButtons();
            RefreshCatalog(force: true);
            RefreshDetail(force: true);
        }

        private void AddDetailDescriptionBlock(int width, LocalizedString text, Color color)
        {
            int maxHeight = Math.Max(88, GUI.IntScale(120f));
            RichString richFull = RichString.Rich(text.Value);
            var host = new GUIFrame(new RectTransform(new Point(width, maxHeight), detailListBox!.Content.RectTransform, isFixedSize: true), style: null)
            {
                Color = new Color(14, 22, 26, 120),
                CanBeFocused = false,
                HoverCursor = CursorState.Default,
                UserData = null
            };
            var tb = new GUITextBlock(new RectTransform(new Point(Math.Max(120, width - 12), maxHeight - 4), host.RectTransform, Anchor.Center, isFixedSize: true), richFull, color, GUIStyle.SmallFont, Alignment.CenterLeft, wrap: true)
            {
                Padding = new Vector4(4, 2, 4, 2),
                CanBeFocused = false
            };
            tb.CalculateHeightFromText();
            bool truncated = tb.Rect.Height > maxHeight - 4;
            if (truncated)
            {
                host.CanBeFocused = true;
                host.ToolTip = richFull;
                tb.RectTransform.NonScaledSize = new Point(Math.Max(120, width - 12), maxHeight - 4);
            }
            else
            {
                tb.RectTransform.NonScaledSize = new Point(Math.Max(120, width - 12), tb.Rect.Height);
            }
            int finalH = Math.Clamp(tb.Rect.Height + 6, Math.Max(22, GUI.IntScale(24f)), maxHeight);
            host.RectTransform.NonScaledSize = new Point(width, finalH);
            detailSlotCache.Add((DetailRowKind.DescriptionBlock, tb, null, host));
        }

        private void AddDetailSectionHeader(int width, int height, LocalizedString text, Color color)
        {
            var bar = new GUIFrame(new RectTransform(new Point(width, height), detailListBox!.Content.RectTransform, isFixedSize: true), null)
            {
                Color = new Color(16, 28, 34, 145),
                CanBeFocused = false,
                UserData = null
            };
            var row = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.90f), bar.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f,
                CanBeFocused = false
            };
            var hdrLbl = new GUITextBlock(new RectTransform(new Vector2(0.62f, 1f), row.RectTransform), text, color, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                Padding = Vector4.Zero,
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            new GUIFrame(new RectTransform(new Vector2(0.36f, 0.14f), row.RectTransform, Anchor.CenterLeft), "HorizontalLine")
            {
                Color = color * 0.65f,
                CanBeFocused = false
            };
            detailSlotCache.Add((DetailRowKind.SectionHeader, hdrLbl, null, bar));
        }

        private void AddDetailItemCardRow(
            int rowW,
            int tileH,
            int cols,
            List<DetailRowSpec> specs,
            int startIdx,
            int count)
        {
            int gap = Math.Max(4, GUI.IntScale(5f));
            int tileW = Math.Max(100, (rowW - gap * (cols - 1)) / cols);

            var rowHost = new GUIFrame(new RectTransform(new Point(rowW, tileH), detailListBox!.Content.RectTransform, isFixedSize: true), style: null)
            {
                CanBeFocused = false,
                UserData = null
            };

            for (int c = 0; c < count; c++)
            {
                var spec = specs[startIdx + c];
                var tileRect = new RectTransform(new Point(tileW, tileH), rowHost.RectTransform, Anchor.TopLeft, isFixedSize: true)
                {
                    AbsoluteOffset = new Point(c * (tileW + gap), 0)
                };

                string tipText = string.IsNullOrEmpty(spec.RightText)
                    ? spec.LeftText.Value
                    : $"{spec.LeftText.Value} ({spec.RightText})";

                GUIComponent tile;
                if (spec.JumpToRecipe && !spec.ItemId.IsEmpty)
                {
                    Identifier capturedId = spec.ItemId;
                    tile = new GUIButton(tileRect, string.Empty, Alignment.Center, "ListBoxElement")
                    {
                        Color = new Color(210, 235, 240, 128),
                        HoverColor = new Color(120, 200, 220, 195),
                        PressedColor = new Color(85, 165, 185, 225),
                        ToolTip = tipText,
                        OnClicked = (_, _) =>
                        {
                            JumpToCraftRecipe(capturedId);
                            return true;
                        }
                    };
                }
                else
                {
                    var staticColor = new Color(210, 235, 240, 108);
                    tile = new GUIFrame(tileRect, "ListBoxElement")
                    {
                        Color = staticColor,
                        HoverColor = staticColor,
                        SelectedColor = staticColor,
                        CanBeFocused = true,
                        ToolTip = tipText,
                        UserData = null
                    };
                }

                var inner = new GUILayoutGroup(new RectTransform(new Vector2(0.92f, 0.82f), tile.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.045f,
                    CanBeFocused = false
                };

                ItemPrefab? prefab = !spec.ItemId.IsEmpty && ItemPrefab.Prefabs.TryGet(spec.ItemId, out var p) ? p : null;
                var sprite = prefab?.InventoryIcon ?? prefab?.Sprite;
                if (sprite != null)
                {
                    new GUIImage(new RectTransform(new Vector2(0.88f, 0.88f), inner.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), sprite, scaleToFit: true)
                    {
                        Color = prefab!.InventoryIcon != null ? prefab.InventoryIconColor : prefab.SpriteColor,
                        CanBeFocused = false
                    };
                }

                var textStack = new GUILayoutGroup(new RectTransform(new Vector2(sprite != null ? 0.76f : 1f, 1f), inner.RectTransform), isHorizontal: false, Anchor.TopLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.04f,
                    CanBeFocused = false
                };

                var leftLbl = new GUITextBlock(new RectTransform(new Vector2(1f, 0.54f), textStack.RectTransform), spec.LeftText, spec.LeftColor, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    Padding = Vector4.Zero,
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };

                var rightLbl = new GUITextBlock(new RectTransform(new Vector2(1f, 0.42f), textStack.RectTransform), spec.RightText, spec.RightColor, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    Padding = Vector4.Zero,
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
                detailSlotCache.Add((DetailRowKind.ItemCard, leftLbl, rightLbl, tile));
            }
        }

        private GUITextBlock AddDetailTextLine(int width, int height, LocalizedString text, Color color)
        {
            var tb = new GUITextBlock(new RectTransform(new Point(width, height), detailListBox!.Content.RectTransform, isFixedSize: true), string.Empty, color, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                Padding = new Vector4(4, 0, 4, 0),
                AutoScaleHorizontal = true,
                CanBeFocused = false,
                UserData = null
            };
            tb.SetRichText(text);
            detailSlotCache.Add((DetailRowKind.TextLine, tb, null, tb));
            return tb;
        }

        private void RefreshMachinesAndJobs(bool force)
        {
            if (machineListBox == null || jobListBox == null || machinesHeaderLabel == null || queueHeaderLabel == null)
            {
                return;
            }

            var machines = currentState?.Machines ?? Array.Empty<XeNetMachineSummary>();
            var jobs = currentState?.Jobs ?? Array.Empty<XeNetJobSummary>();

            XeNetMachineSummary? selectedMachine = null;
            if (selectedMachineFilterId != 0)
            {
                for (int i = 0; i < machines.Length; i++)
                {
                    if (machines[i].EntityId == selectedMachineFilterId)
                    {
                        selectedMachine = machines[i];
                        break;
                    }
                }
                if (!selectedMachine.HasValue)
                {
                    selectedMachineFilterId = 0;
                }
            }

            var machineNames = BuildMachineDisplayNames(machines);

            UpdateMonitorStrip(machines, jobs, machineNames, force);

            if (monitorViewTitleLabel != null)
            {
                monitorViewTitleLabel.Text = TextManager.GetWithVariables(
                    "xe.craft.monitor.title",
                    ("%1", machines.Length.ToString()),
                    ("%2", jobs.Length.ToString()))
                    .Fallback($"Production Monitor \u00b7 {machines.Length} Machines \u00b7 {jobs.Length} Jobs");
            }

            machinesHeaderLabel.Text = TextManager.GetWithVariable("xe.craft.machinesheader", "%1", machines.Length.ToString())
                .Fallback($"Online Machines ({machines.Length})");

            int machineRowW = Math.Max(140, machineListBox.Content.Rect.Width - 6);
            string mSig = $"{selectedMachineFilterId}|{machineRowW}|{ComputeMachinesSignature(machines)}";
            if (force || !string.Equals(mSig, lastMachinesSig, StringComparison.Ordinal))
            {
                lastMachinesSig = mSig;
                string mStructSig = ComputeMachinesStructureSignature(machines);
                int expectedRows = machines.Length == 0 ? 0 : machines.Length + 1;
                bool canPatchMachines =
                    machines.Length > 0 &&
                    lastMachinesRowWidth == machineRowW &&
                    machineRowCache.Count == expectedRows &&
                    machineListBox.Content.CountChildren == machineRowCache.Count &&
                    string.Equals(mStructSig, lastMachinesStructureSig, StringComparison.Ordinal);

                if (canPatchMachines)
                {
                    var allCache = machineRowCache[0];
                    allCache.Frame.Selected = selectedMachineFilterId == 0;
                    if (allCache.TitleLabel != null)
                    {
                        allCache.TitleLabel.Text = TextManager.GetWithVariable("xe.craft.allmachines", "%1", machines.Length.ToString())
                            .Fallback($"All Machines ({machines.Length})");
                    }

                    for (int i = 0; i < machines.Length; i++)
                    {
                        var m = machines[i];
                        var (titleText, subText, color, lampStyle, lampLit) = FormatMachineRow(m, machineNames);
                        var entry = machineRowCache[i + 1];
                        entry.Frame.Selected = selectedMachineFilterId == m.EntityId;
                        if (entry.Lamp != null)
                        {
                            XeUiChromeHelper.ApplyLampStyle(entry.Lamp, lampStyle, lampLit);
                        }
                        if (entry.TitleLabel != null)
                        {
                            entry.TitleLabel.Text = titleText;
                        }
                        if (entry.StatusLabel != null)
                        {
                            entry.StatusLabel.Text = subText;
                            entry.StatusLabel.TextColor = color;
                        }
                    }
                }
                else
                {
                    lastMachinesStructureSig = mStructSig;
                    lastMachinesRowWidth = machineRowW;
                    machineRowCache.Clear();
                    float prevScroll = machineListBox.BarScroll;
                    machineListBox.ClearChildren();
                    int rowW = machineRowW;
                    int allRowH = Math.Max(26, GUI.IntScale(28f));
                    int rowH = Math.Max(38, GUI.IntScale(40f));

                    if (machines.Length == 0)
                    {
                        new GUITextBlock(new RectTransform(new Point(rowW, allRowH * 2), machineListBox.Content.RectTransform, isFixedSize: true), TextManager.Get("xe.craft.nomachines").Fallback("No assemblers, fabricators, or deconstructors online"), GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.Center, wrap: true)
                        {
                            CanBeFocused = false
                        };
                    }
                    else
                    {
                        var allFrame = new GUIFrame(new RectTransform(new Point(rowW, allRowH), machineListBox.Content.RectTransform, isFixedSize: true), "ListBoxElement")
                        {
                            Color = new Color(210, 235, 240, 120),
                            UserData = (ushort)0,
                            Selected = selectedMachineFilterId == 0
                        };
                        var allTb = new GUITextBlock(new RectTransform(new Vector2(0.92f, 0.90f), allFrame.RectTransform, Anchor.Center), TextManager.GetWithVariable("xe.craft.allmachines", "%1", machines.Length.ToString()).Fallback($"All Machines ({machines.Length})"), Color.LightCyan, GUIStyle.SmallFont, Alignment.CenterLeft)
                        {
                            Padding = Vector4.Zero,
                            AutoScaleHorizontal = true,
                            CanBeFocused = false
                        };
                        machineRowCache.Add((0, allFrame, null, allTb, null));

                        for (int i = 0; i < machines.Length; i++)
                        {
                            var m = machines[i];
                            var (titleText, subText, color, lampStyle, lampLit) = FormatMachineRow(m, machineNames);
                            var rowFrame = new GUIFrame(new RectTransform(new Point(rowW, rowH), machineListBox.Content.RectTransform, isFixedSize: true), "ListBoxElement")
                            {
                                Color = new Color(210, 235, 240, 120),
                                UserData = m.EntityId,
                                Selected = selectedMachineFilterId == m.EntityId,
                                ToolTip = $"{titleText} · {subText}"
                            };
                            var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.95f, 0.80f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                            {
                                Stretch = true,
                                RelativeSpacing = 0.025f,
                                CanBeFocused = false
                            };

                            var lamp = new GUITickBox(new RectTransform(new Vector2(0.66f, 0.66f), rowLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), string.Empty, GUIStyle.SmallFont, lampStyle)
                            {
                                CanBeFocused = false
                            };
                            XeUiChromeHelper.ApplyLampStyle(lamp, lampStyle, lampLit);

                            var mPrefab = ResolveMachinePrefab(m);
                            var mSprite = mPrefab?.InventoryIcon ?? mPrefab?.Sprite;
                            if (mSprite != null)
                            {
                                new GUIImage(new RectTransform(new Vector2(0.86f, 0.86f), rowLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), mSprite, scaleToFit: true)
                                {
                                    Color = mPrefab!.InventoryIcon != null ? mPrefab.InventoryIconColor : mPrefab.SpriteColor,
                                    CanBeFocused = false
                                };
                            }

                            var textCol = new GUILayoutGroup(new RectTransform(new Vector2(mSprite != null ? 0.76f : 0.88f, 1f), rowLayout.RectTransform), isHorizontal: false, Anchor.TopLeft)
                            {
                                Stretch = true,
                                CanBeFocused = false
                            };
                            var titleTb = new GUITextBlock(new RectTransform(new Vector2(1f, 0.54f), textCol.RectTransform), titleText, GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.CenterLeft)
                            {
                                Padding = Vector4.Zero,
                                AutoScaleHorizontal = true,
                                CanBeFocused = false
                            };
                            var statusTb = new GUITextBlock(new RectTransform(new Vector2(1f, 0.46f), textCol.RectTransform), subText, color, GUIStyle.SmallFont, Alignment.CenterLeft)
                            {
                                Padding = Vector4.Zero,
                                AutoScaleHorizontal = true,
                                CanBeFocused = false
                            };
                            machineRowCache.Add((m.EntityId, rowFrame, lamp, titleTb, statusTb));
                        }
                    }
                    XeUiChromeHelper.FlushListBox(machineListBox, prevScroll);
                }
            }

            var filteredJobs = new List<XeNetJobSummary>(jobs.Length);
            if (selectedMachineFilterId == 0)
            {
                filteredJobs.AddRange(jobs);
            }
            else
            {
                int activeJobId = selectedMachine?.ActiveJobId ?? 0;
                for (int i = 0; i < jobs.Length; i++)
                {
                    var j = jobs[i];
                    if (j.AssignedMachineId == selectedMachineFilterId || (activeJobId > 0 && j.JobId == activeJobId))
                    {
                        filteredJobs.Add(j);
                    }
                }
            }

            // Order into clean OrderGroup dependency tree: root target first, its prerequisites indented right below
            if (filteredJobs.Count > 1)
            {
                filteredJobs.Sort(static (a, b) =>
                {
                    int ga = a.OrderGroupId > 0 ? a.OrderGroupId : a.JobId;
                    int gb = b.OrderGroupId > 0 ? b.OrderGroupId : b.JobId;
                    int gCmp = ga.CompareTo(gb);
                    if (gCmp != 0) { return gCmp; }
                    int pCmp = a.IsPrerequisite.CompareTo(b.IsPrerequisite);
                    if (pCmp != 0) { return pCmp; }
                    return a.JobId.CompareTo(b.JobId);
                });
            }

            if (clearQueueBtn != null)
            {
                clearQueueBtn.Enabled = jobs.Length > 0;
            }

            if (selectedMachineFilterId == 0)
            {
                queueHeaderLabel.Text = TextManager.GetWithVariable("xe.craft.queueheader", "%1", filteredJobs.Count.ToString())
                    .Fallback($"Production Progress ({filteredJobs.Count})");
            }
            else
            {
                string mLabel = machineNames.TryGetValue(selectedMachineFilterId, out var mn) ? mn : $"#{selectedMachineFilterId}";
                queueHeaderLabel.Text = TextManager.GetWithVariables("xe.craft.queueheader.filtered", ("%1", mLabel), ("%2", filteredJobs.Count.ToString()))
                    .Fallback($"Progress · {mLabel} ({filteredJobs.Count})");
            }

            int jobRowW = Math.Max(180, jobListBox.Content.Rect.Width - 2);
            string jSig = $"{selectedMachineFilterId}|{jobRowW}|{ComputeJobsSignature(filteredJobs)}";
            if (force || !string.Equals(jSig, lastJobsSig, StringComparison.Ordinal))
            {
                lastJobsSig = jSig;
                string jStructSig = $"{selectedMachineFilterId}|{ComputeJobsStructureSignature(filteredJobs)}";
                bool canPatchJobs =
                    filteredJobs.Count > 0 &&
                    lastJobsRowWidth == jobRowW &&
                    jobRowCache.Count == filteredJobs.Count &&
                    jobListBox.Content.CountChildren == jobRowCache.Count &&
                    string.Equals(jStructSig, lastJobsStructureSig, StringComparison.Ordinal);

                if (canPatchJobs)
                {
                    for (int i = 0; i < filteredJobs.Count; i++)
                    {
                        var (titleText, statusText, color, progressRatio, barColor, pctText) = FormatJobRow(filteredJobs[i], machineNames);
                        var (titleTb, statusTb, bar, pctTb) = jobRowCache[i];
                        titleTb.Text = titleText;
                        statusTb.Text = statusText;
                        statusTb.TextColor = color;
                        bar.BarSize = progressRatio;
                        bar.Color = barColor;
                        pctTb.Text = pctText;
                    }
                }
                else
                {
                    lastJobsStructureSig = jStructSig;
                    lastJobsRowWidth = jobRowW;
                    jobRowCache.Clear();
                    float prevScroll = jobListBox.BarScroll;
                    jobListBox.ClearChildren();
                    int rowW = jobRowW;
                    int rowH = Math.Max(52, GUI.IntScale(54f));

                    if (filteredJobs.Count == 0)
                    {
                        LocalizedString emptyMsg = selectedMachineFilterId == 0
                            ? TextManager.Get("xe.craft.nojobs").Fallback("No active automation jobs")
                            : TextManager.Get("xe.craft.nomachinejobs").Fallback("No active jobs on this machine");
                        new GUITextBlock(new RectTransform(new Point(rowW, rowH), jobListBox.Content.RectTransform, isFixedSize: true), emptyMsg, GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.Center)
                        {
                            CanBeFocused = false
                        };
                    }
                    else
                    {
                        for (int i = 0; i < filteredJobs.Count; i++)
                        {
                            var j = filteredJobs[i];
                            bool isSub = j.IsPrerequisite;
                            bool isWaitingStorage = j.State == XeJobState.WaitingStorage;
                            int rowIndent = isSub ? Math.Max(14, GUI.IntScale(16f)) : 0;

                            var rowHost = new GUIFrame(new RectTransform(new Point(rowW, rowH), jobListBox.Content.RectTransform, isFixedSize: true), style: null)
                            {
                                Color = Color.Transparent,
                                CanBeFocused = false
                            };
                            if (isSub)
                            {
                                // Subtle cyan tree branch guide bar on left edge for prerequisite sub-craft steps
                                new GUIFrame(new RectTransform(new Point(2, Math.Max(16, rowH - 8)), rowHost.RectTransform, Anchor.CenterLeft, isFixedSize: true)
                                {
                                    AbsoluteOffset = new Point(Math.Max(4, rowIndent / 2 - 2), 0)
                                }, null)
                                {
                                    Color = Color.Cyan * 0.55f,
                                    CanBeFocused = false
                                };
                            }

                            var rowFrame = new GUIFrame(new RectTransform(new Point(Math.Max(120, rowW - rowIndent), rowH), rowHost.RectTransform, Anchor.CenterRight, isFixedSize: true), "ListBoxElement")
                            {
                                Color = isSub ? new Color(185, 225, 235, 100) : new Color(210, 235, 240, 120)
                            };
                            var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.965f, 0.84f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                            {
                                Stretch = true,
                                RelativeSpacing = 0.02f
                            };

                            if (ItemPrefab.Prefabs.TryGet(j.TargetIdentifier, out var prefab) && prefab != null)
                            {
                                var sprite = prefab.InventoryIcon ?? prefab.Sprite;
                                if (sprite != null)
                                {
                                    new GUIImage(new RectTransform(new Vector2(0.84f, 0.84f), rowLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), sprite, scaleToFit: true)
                                    {
                                        CanBeFocused = false,
                                        Color = prefab.InventoryIcon != null ? prefab.InventoryIconColor : prefab.SpriteColor
                                    };
                                }
                            }

                            var (titleText, statusText, stateColor, progressRatio, barColor, pctText) = FormatJobRow(j, machineNames);
                            var rightStack = new GUILayoutGroup(new RectTransform(new Vector2(0.90f, 1f), rowLayout.RectTransform), isHorizontal: false, Anchor.TopLeft)
                            {
                                Stretch = true,
                                RelativeSpacing = 0.06f
                            };

                            var topLine = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.46f), rightStack.RectTransform), isHorizontal: true, Anchor.CenterLeft)
                            {
                                Stretch = true,
                                RelativeSpacing = 0.015f
                            };
                            var titleTb = new GUITextBlock(new RectTransform(new Vector2(isWaitingStorage ? 0.68f : 0.92f, 1f), topLine.RectTransform), titleText, isSub ? Color.LightCyan : GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.CenterLeft)
                            {
                                Padding = Vector4.Zero,
                                AutoScaleHorizontal = true,
                                CanBeFocused = false
                            };
                            int capturedJobId = j.JobId;
                            if (isWaitingStorage)
                            {
                                XeUiChromeHelper.CreateFramedIconButton(
                                    new RectTransform(new Vector2(0.92f, 0.92f), topLine.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                                    XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ActionEject),
                                    TextManager.Get("xe.craft.eject.tip").Fallback("Eject finished outputs waiting for storage space beside this terminal"),
                                    () => XeCommandBus.RequestEjectJobOutput(terminalId, capturedJobId, Character.Controlled),
                                    out _,
                                    GUIStyle.Orange,
                                    iconScale: 0.70f);
                            }
                            new GUIButton(new RectTransform(new Vector2(0.92f, 0.92f), topLine.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight), Alignment.Center, "GUICancelButton")
                            {
                                ToolTip = TextManager.Get("xe.craft.cancel").Fallback("Cancel"),
                                OnClicked = (_, _) =>
                                {
                                    XeCommandBus.RequestCancelJob(terminalId, capturedJobId, Character.Controlled);
                                    return true;
                                }
                            };

                            var bottomLine = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.48f), rightStack.RectTransform), isHorizontal: true, Anchor.CenterLeft)
                            {
                                Stretch = true,
                                RelativeSpacing = 0.02f
                            };
                            var statusTb = new GUITextBlock(new RectTransform(new Vector2(0.56f, 1f), bottomLine.RectTransform), statusText, stateColor, GUIStyle.SmallFont, Alignment.CenterLeft)
                            {
                                Padding = Vector4.Zero,
                                AutoScaleHorizontal = true,
                                CanBeFocused = false
                            };
                            var bar = new GUIProgressBar(new RectTransform(new Vector2(0.42f, 0.94f), bottomLine.RectTransform, Anchor.CenterRight), progressRatio, barColor);
                            var pctTb = new GUITextBlock(new RectTransform(Vector2.One, bar.RectTransform, Anchor.Center), pctText, Color.White, GUIStyle.SmallFont, Alignment.Center)
                            {
                                Padding = Vector4.Zero,
                                AutoScaleHorizontal = true,
                                Shadow = true,
                                CanBeFocused = false
                            };
                            jobRowCache.Add((titleTb, statusTb, bar, pctTb));
                        }
                    }
                    XeUiChromeHelper.FlushListBox(jobListBox, prevScroll);
                }
            }
        }

        private void UpdateMonitorStrip(
            XeNetMachineSummary[] machines,
            XeNetJobSummary[] jobs,
            IReadOnlyDictionary<ushort, string> machineNames,
            bool force)
        {
            if (monitorStripSummaryLabel == null || openMonitorBtn == null || monitorStripLamp == null)
            {
                return;
            }

            string stripSig = $"{machines.Length}|{ComputeMachinesSignature(machines)}|{ComputeJobsSignature(jobs)}";
            if (!force && string.Equals(stripSig, lastMonitorStripSig, StringComparison.Ordinal))
            {
                return;
            }
            lastMonitorStripSig = stripSig;

            if (openMonitorLabel != null)
            {
                openMonitorLabel.Text = jobs.Length.ToString();
            }
            XeUiChromeHelper.SetIconLabelButtonColors(openMonitorBtn, openMonitorIcon, openMonitorLabel, jobs.Length > 0, Color.LightCyan, XeRuleIconHelper.VanillaIconNormal);

            bool anyNoPowerMachine = false;
            int busyMachineCount = 0;
            int idleMachineCount = 0;
            for (int i = 0; i < machines.Length; i++)
            {
                if (!machines[i].HasPower) { anyNoPowerMachine = true; }
                else if (machines[i].IsBusy) { busyMachineCount++; }
                else { idleMachineCount++; }
            }

            bool showBar = jobs.Length > 0;
            if (showBar)
            {
                // Pick the most informative representative job (running first, else stalled warning, else first queued)
                XeNetJobSummary primary = jobs[0];
                int bestRank = -1;
                for (int i = 0; i < jobs.Length; i++)
                {
                    var j = jobs[i];
                    int rank = j.State switch
                    {
                        XeJobState.Running or XeJobState.Collecting => 3,
                        XeJobState.WaitingPower or XeJobState.WaitingStorage => 2,
                        XeJobState.Queued when j.StatusKey is "xe.job.waitingmaterials" or "xe.job.waitingpower" or "xe.job.machineoccupied" => 2,
                        _ => 1
                    };
                    if (rank > bestRank)
                    {
                        bestRank = rank;
                        primary = j;
                    }
                }

                var (titleText, _, stateColor, progressRatio, barColor, pctText) = FormatJobRow(primary, machineNames);
                string stateText = TextManager.Get(primary.StatusKey).Fallback(primary.State.ToString()).Value;
                string moreSuffix = jobs.Length > 1 ? $"  +{jobs.Length - 1}" : string.Empty;
                monitorStripSummaryLabel.Text = $"{stateText}: {titleText}{moreSuffix}";
                monitorStripSummaryLabel.TextColor = stateColor == GUIStyle.Orange ? GUIStyle.Orange : GUIStyle.TextColorBright;

                bool isWarn = stateColor == GUIStyle.Orange;
                XeUiChromeHelper.ApplyLampStyle(
                    monitorStripLamp,
                    isWarn ? "IndicatorLightRed" : "IndicatorLightGreen",
                    lit: true);

                if (monitorStripProgressBar != null)
                {
                    monitorStripProgressBar.BarSize = progressRatio;
                    monitorStripProgressBar.Color = barColor;
                }
                if (monitorStripPctLabel != null)
                {
                    monitorStripPctLabel.Text = pctText;
                }
            }
            else if (machines.Length == 0)
            {
                monitorStripSummaryLabel.Text = TextManager.Get("xe.craft.monitor.strip.nomachines").Fallback("No Production Machines Online");
                monitorStripSummaryLabel.TextColor = GUIStyle.TextColorDim;
                XeUiChromeHelper.ApplyLampStyle(monitorStripLamp, "IndicatorLightRed", lit: false);
            }
            else
            {
                monitorStripSummaryLabel.Text = TextManager.GetWithVariable("xe.craft.monitor.strip.idle", "%1", machines.Length.ToString())
                    .Fallback($"{machines.Length} Machines Online \u00b7 Idle");
                monitorStripSummaryLabel.TextColor = anyNoPowerMachine ? GUIStyle.Orange : GUIStyle.TextColorNormal;
                XeUiChromeHelper.ApplyLampStyle(
                    monitorStripLamp,
                    anyNoPowerMachine ? "IndicatorLightRed" : "IndicatorLightGreen",
                    lit: anyNoPowerMachine);
            }

            bool anyWaitingStorage = false;
            for (int i = 0; i < jobs.Length; i++)
            {
                if (jobs[i].State == XeJobState.WaitingStorage)
                {
                    anyWaitingStorage = true;
                    break;
                }
            }
            if (monitorStripEjectBtn != null)
            {
                bool ejectVisChanged = monitorStripEjectBtn.Visible != anyWaitingStorage;
                monitorStripEjectBtn.Visible = anyWaitingStorage;
                monitorStripEjectBtn.IgnoreLayoutGroups = !anyWaitingStorage;
                if (monitorStripClickArea != null)
                {
                    monitorStripClickArea.RectTransform.RelativeSize = new Vector2(anyWaitingStorage ? 0.74f : 0.83f, 1f);
                }
                if (ejectVisChanged && monitorBarLayout != null)
                {
                    XeUiChromeHelper.FlushLayout(monitorBarLayout, commitVisible: true);
                }
            }

            if (monitorStripBarHost != null)
            {
                bool barVisibilityChanged = monitorStripBarHost.Visible != showBar;
                monitorStripBarHost.Visible = showBar;
                monitorStripBarHost.IgnoreLayoutGroups = !showBar;
                if (barVisibilityChanged && monitorStripRow != null)
                {
                    XeUiChromeHelper.FlushLayout(monitorStripRow, commitVisible: true);
                }
            }

            string tip = BuildMonitorStripTooltip(machines.Length, busyMachineCount, idleMachineCount, jobs, machineNames);
            if (monitorStripClickArea != null) { monitorStripClickArea.ToolTip = tip; }
            openMonitorBtn.ToolTip = tip;
        }

        private string BuildMonitorStripTooltip(
            int totalMachines,
            int busyMachines,
            int idleMachines,
            XeNetJobSummary[] jobs,
            IReadOnlyDictionary<ushort, string> machineNames)
        {
            var sb = new StringBuilder(192);
            sb.Append(TextManager.GetWithVariables(
                "xe.craft.monitor.strip.tipheader",
                ("%1", totalMachines.ToString()),
                ("%2", busyMachines.ToString()),
                ("%3", idleMachines.ToString()))
                .Fallback($"Machines Online: {totalMachines} ({busyMachines} Active / {idleMachines} Idle)").Value);

            if (jobs.Length == 0)
            {
                sb.Append('\n').Append(TextManager.Get("xe.craft.nojobs").Fallback("No active automation jobs").Value);
            }
            else
            {
                int shown = Math.Min(6, jobs.Length);
                for (int i = 0; i < shown; i++)
                {
                    var (titleText, statusText, _, _, _, pctText) = FormatJobRow(jobs[i], machineNames);
                    sb.Append("\n- ").Append(titleText).Append(" - ").Append(pctText).Append(" (").Append(statusText).Append(')');
                }
                if (jobs.Length > shown)
                {
                    sb.Append('\n').Append(TextManager.GetWithVariable("xe.craft.monitor.strip.tipmore", "%1", (jobs.Length - shown).ToString())
                        .Fallback($"... and {jobs.Length - shown} more jobs").Value);
                }
            }

            sb.Append('\n').Append(TextManager.Get("xe.craft.monitor.strip.tiphint").Fallback("Click to open full Production Monitor").Value);
            return sb.ToString();
        }

        private static Dictionary<ushort, string> BuildMachineDisplayNames(XeNetMachineSummary[] machines)
        {
            static string ResolveMachineKindLabel(XeNetMachineSummary m)
            {
                if (m.Kind == XeMachineKind.AutoDeconstructor)
                {
                    return TextManager.Get("xe.machine.autodeconstructor").Fallback("Auto-Deconstructor").Value;
                }
                if (m.Kind == XeMachineKind.AutoAssembler)
                {
                    if (m.PrefabId == "xe_auto_medical_assembler")
                    {
                        return TextManager.Get("xe.machine.medassembler").Fallback("Medical Assembler").Value;
                    }
                    return TextManager.Get("xe.machine.assembler").Fallback("Assembler").Value;
                }
                if (m.Kind == XeMachineKind.VanillaDeconstructor)
                {
                    return TextManager.Get("xe.machine.deconstructor").Fallback("Deconstructor").Value;
                }
                return TextManager.Get("xe.machine.fabricator").Fallback("Fabricator").Value;
            }

            var totals = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < machines.Length; i++)
            {
                string lbl = ResolveMachineKindLabel(machines[i]);
                totals[lbl] = totals.GetValueOrDefault(lbl) + 1;
            }

            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            var names = new Dictionary<ushort, string>(machines.Length);
            for (int i = 0; i < machines.Length; i++)
            {
                var m = machines[i];
                string kindText = ResolveMachineKindLabel(m);
                int idx = seen.GetValueOrDefault(kindText) + 1;
                seen[kindText] = idx;
                names[m.EntityId] = totals[kindText] > 1 ? $"{kindText} #{idx}" : kindText;
            }
            return names;
        }

        private static ItemPrefab? ResolveMachinePrefab(XeNetMachineSummary m)
        {
            if (m.EntityId != 0 && Entity.FindEntityByID(m.EntityId) is Item item && !item.Removed && item.Prefab != null)
            {
                return item.Prefab;
            }
            if (!m.PrefabId.IsEmpty && ItemPrefab.Prefabs.TryGet(m.PrefabId, out var byId) && byId != null)
            {
                return byId;
            }
            string fallbackId = m.Kind switch
            {
                XeMachineKind.AutoAssembler => "xe_auto_assembler",
                XeMachineKind.AutoDeconstructor => "xe_auto_deconstructor",
                XeMachineKind.VanillaDeconstructor => "deconstructor",
                _ => "fabricator"
            };
            return ItemPrefab.Prefabs.TryGet(new Identifier(fallbackId), out var prefab) ? prefab : null;
        }

        private static (string Title, string SubText, Color Color, string LampStyle, bool LampLit) FormatMachineRow(
            XeNetMachineSummary m,
            IReadOnlyDictionary<ushort, string> machineNames)
        {
            string name = machineNames.TryGetValue(m.EntityId, out var dn) ? dn : $"#{m.EntityId}";
            string room = string.Empty;
            if (m.EntityId != 0 && Entity.FindEntityByID(m.EntityId) is Item item && !item.Removed)
            {
                room = XeSubmarineMinimapWidget.ResolveHullRoomName(item.CurrentHull);
            }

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
                statusText = TextManager.Get("xe.machine.busy").Fallback("Active").Value;
                color = GUIStyle.Green;
                lampStyle = "IndicatorLightGreen";
                lampLit = true;
            }
            else
            {
                statusText = TextManager.Get("xe.machine.idle").Fallback("Idle").Value;
                color = new Color(156, 174, 180, 255);
                lampStyle = "IndicatorLightGreen";
                lampLit = false;
            }

            string subText = string.IsNullOrEmpty(room) ? statusText : $"{room} · {statusText}";
            return (name, subText, color, lampStyle, lampLit);
        }

        private (string TitleText, string StatusText, Color Color, float Progress, Color BarColor, string PctText) FormatJobRow(
            XeNetJobSummary j,
            IReadOnlyDictionary<ushort, string> machineNames)
        {
            string autoPrefix = j.IsAutoRule
                ? TextManager.Get("xe.craft.badge.auto").Fallback("Auto").Value + " · "
                : string.Empty;
            string subPrefix = j.IsPrerequisite
                ? TextManager.Get("xe.craft.badge.prereq").Fallback("Sub").Value + " · "
                : string.Empty;
            string targetName = viewModel.GetLocalizedName(j.TargetIdentifier);
            string stateText = TextManager.Get(j.StatusKey).Fallback(j.State.ToString()).Value;
            string machinePart = j.AssignedMachineId != 0 && machineNames.TryGetValue(j.AssignedMachineId, out var mn)
                ? $" · {mn}"
                : string.Empty;
            string workersPart = j.ActiveWorkerCount > 1 ? $" ×{j.ActiveWorkerCount}" : string.Empty;
            string etaPart = j.EstimatedRemainingSeconds >= 1f && j.State != XeJobState.WaitingStorage
                ? " · " + TextManager.GetWithVariable("xe.craft.remtime", "%1", $"{MathF.Ceiling(j.EstimatedRemainingSeconds):0}").Fallback($"{MathF.Ceiling(j.EstimatedRemainingSeconds):0}s left").Value
                : string.Empty;
            float progressRatio = j.TotalCycles > 0
                ? Math.Clamp((j.CompletedCycles + Math.Clamp(j.Progress, 0f, 1f)) / j.TotalCycles, 0f, 1f)
                : Math.Clamp(j.Progress, 0f, 1f);
            int pct = Math.Clamp((int)MathF.Round(progressRatio * 100f), 0, 100);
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
            return ($"{subPrefix}{autoPrefix}{targetName} ({j.CompletedCycles}/{j.TotalCycles})", $"{stateText}{machinePart}{workersPart}{etaPart}", stateColor, progressRatio, barColor, $"{pct}%");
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
                if ((machines[i].Kind == XeMachineKind.VanillaDeconstructor || machines[i].Kind == XeMachineKind.AutoDeconstructor) && machines[i].HasPower)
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
              .Append((int)machineFilter).Append('|')
              .Append((int)craftSortMode).Append('|')
              .Append((int)deconSortMode).Append('|')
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
