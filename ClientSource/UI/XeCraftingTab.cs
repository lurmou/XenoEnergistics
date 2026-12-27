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
        private enum CraftingMode
        {
            Craft = 0,
            Deconstruct = 1,
            AutoRules = 2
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
        private GUIFrame? craftableOnlyBorder;
        private GUIButton? craftableOnlyBtn;
        private GUIImage? craftableOnlyIcon;
        private GUIImage? craftableOnlyCheckIcon;
        private GUIDropDown? machineFilterDropDown;
        private string lastMachineFilterListSig = string.Empty;
        private bool syncingMachineDropDown;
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
        private string machineFilterId = string.Empty;
        private readonly List<string> availableMachineFilters = new();
        private readonly XeCollapsibleState catalogCollapsed = new();
        private readonly XeCollapsibleState detailCollapsed = new();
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

        private readonly List<(GUIFrame Frame, GUIImage StarIcon, GUITextBlock LeftLabel, GUIImage? StockIcon, GUITextBlock StockLabel, GUIFrame StatusDot, GUITextBlock RightLabel)> catalogRowCache = new();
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

            XeUiKit.FlushLayout(root);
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
                XeUiKit.FlushLayout(monitorViewHost);
                RefreshMachinesAndJobs(force: true);
                XeUiKit.FlushLayout(monitorViewHost, commitVisible: true);
            }
            else
            {
                XeUiKit.FlushLayout(orderViewHost);
                RefreshDetail(force: false);
                RefreshMachinesAndJobs(force: false);
                XeUiKit.FlushLayout(orderViewHost, commitVisible: true);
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
                viewModel.GetUsableCountsByIdentifier(stockByIdentifier, excludeAiLocked: true);
                viewModel.GetTotalCountsByIdentifier(totalStockByIdentifier, excludeAiLocked: true);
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
            machineFilterId = string.Empty;
            recipeNavHistory.Clear();
            viewModel.GetUsableCountsByIdentifier(stockByIdentifier, excludeAiLocked: true);
            viewModel.GetTotalCountsByIdentifier(totalStockByIdentifier, excludeAiLocked: true);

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
            UpdateFilterAndSortButtons();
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

            modeCraftBtn = XeUiKit.CreateIconLabelButton(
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

            modeDeconstructBtn = XeUiKit.CreateIconLabelButton(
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

            modeAutoRulesBtn = XeUiKit.CreateIconLabelButton(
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
            craftSearchBox = CreateModeSearchBox(craftSubRow.RectTransform, 0.39f);
            machineFilterDropDown = XeUiKit.CreateDropDown(
                new RectTransform(new Vector2(0.41f, 0.96f), craftSubRow.RectTransform, Anchor.CenterLeft),
                elementCount: 10,
                buttonToolTip: TextManager.Get("xe.craft.machinefilter.all").Fallback("All Machines"),
                minListWidthPx: GUI.IntScale(260f));
            machineFilterDropDown.OnSelected = (_, obj) =>
            {
                if (syncingMachineDropDown) { return true; }
                string nextId = obj as string ?? string.Empty;
                if (!string.Equals(machineFilterId, nextId, StringComparison.OrdinalIgnoreCase))
                {
                    machineFilterId = nextId;
                    UpdateFilterAndSortButtons();
                    RefreshCatalog(force: true);
                }
                return true;
            };
            RefreshAvailableMachineFilters();

            craftableOnlyBorder = new GUIFrame(
                new RectTransform(new Vector2(0.94f, 0.94f), craftSubRow.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight),
                style: null)
            {
                CanBeFocused = false
            };
            craftableOnlyBtn = new GUIButton(
                new RectTransform(new Vector2(0.92f, 0.92f), craftableOnlyBorder.RectTransform, Anchor.Center),
                string.Empty,
                style: null)
            {
                OnClicked = (_, _) =>
                {
                    craftableOnly = !craftableOnly;
                    UpdateCraftableOnlyButtonVisual();
                    RefreshCatalog(force: true);
                    return true;
                }
            };
            craftableOnlyIcon = new GUIImage(
                new RectTransform(new Vector2(0.68f, 0.68f), craftableOnlyBtn.RectTransform, Anchor.Center),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ModeCraft),
                scaleToFit: true)
            {
                CanBeFocused = false
            };
            var tickSprite = GUIStyle.GetComponentStyle("GUITickBox")?.GetSprite(GUIComponent.ComponentState.Selected)
                ?? GUIStyle.GetComponentStyle("GUITickBox")?.GetDefaultSprite();
            craftableOnlyCheckIcon = new GUIImage(
                new RectTransform(new Vector2(0.46f, 0.46f), craftableOnlyBtn.RectTransform, Anchor.TopRight) { RelativeOffset = new Vector2(0.06f, 0.06f) },
                tickSprite,
                scaleToFit: true)
            {
                CanBeFocused = false,
                Color = XeRuleIconHelper.AllowColor,
                Visible = craftableOnly
            };
            UpdateCraftableOnlyButtonVisual();

            craftSortBtn = XeUiKit.IconButton(
                new RectTransform(new Vector2(0.94f, 0.94f), craftSubRow.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight),
                GetCraftSortSprite(craftSortMode),
                string.Empty,
                CycleCraftSort,
                out craftSortIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.78f);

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
            deconSortBtn = XeUiKit.IconButton(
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

            favFilterBtn = XeUiKit.IconButton(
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
                iconScale: 0.72f,
                framed: false);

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

        private static readonly Dictionary<string, string> MachineTagDisplayNameCache = new(StringComparer.OrdinalIgnoreCase);
        private static LanguageIdentifier _cachedMachineNameLang;

        public static void ResetStaticCache()
        {
            MachineTagDisplayNameCache.Clear();
        }

        private void RefreshAvailableMachineFilters()
        {
            availableMachineFilters.Clear();
            availableMachineFilters.Add(string.Empty);
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var seenInSpec = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var specs = XeRecipeCatalog.GetAllSpecs();
            for (int i = 0; i < specs.Count; i++)
            {
                seenInSpec.Clear();
                var fabs = specs[i].SuitableFabricators;
                for (int j = 0; j < fabs.Count; j++)
                {
                    string v = fabs[j].Value;
                    if (!string.IsNullOrWhiteSpace(v) && seenInSpec.Add(v))
                    {
                        counts[v] = counts.TryGetValue(v, out int c) ? c + 1 : 1;
                    }
                }
            }

            if (counts.ContainsKey("fabricator")) { availableMachineFilters.Add("fabricator"); }
            if (counts.ContainsKey("medicalfabricator")) { availableMachineFilters.Add("medicalfabricator"); }
            var extras = new List<string>();
            foreach (var k in counts.Keys)
            {
                if (!k.Equals("fabricator", StringComparison.OrdinalIgnoreCase) &&
                    !k.Equals("medicalfabricator", StringComparison.OrdinalIgnoreCase))
                {
                    extras.Add(k);
                }
            }
            extras.Sort(StringComparer.OrdinalIgnoreCase);
            availableMachineFilters.AddRange(extras);

            if (!string.IsNullOrEmpty(machineFilterId) &&
                !availableMachineFilters.Exists(id => string.Equals(id, machineFilterId, StringComparison.OrdinalIgnoreCase)))
            {
                machineFilterId = string.Empty;
            }

            if (machineFilterDropDown == null) { return; }

            var sigSb = new StringBuilder(128);
            sigSb.Append(specs.Count).Append('|').Append(machineFilterId).Append('|');
            for (int i = 0; i < availableMachineFilters.Count; i++)
            {
                string id = availableMachineFilters[i];
                sigSb.Append(id).Append(':').Append(id.Length == 0 ? specs.Count : (counts.TryGetValue(id, out int cnt) ? cnt : 0)).Append(';');
            }
            string sig = sigSb.ToString();
            if (string.Equals(sig, lastMachineFilterListSig, StringComparison.Ordinal) || machineFilterDropDown.Dropped)
            {
                return;
            }
            lastMachineFilterListSig = sig;

            syncingMachineDropDown = true;
            try
            {
                machineFilterDropDown.ClearChildren();
                for (int i = 0; i < availableMachineFilters.Count; i++)
                {
                    string id = availableMachineFilters[i];
                    int cnt = id.Length == 0 ? specs.Count : (counts.TryGetValue(id, out int c) ? c : 0);
                    string label = $"{GetMachineFilterDisplayName(id)} ({cnt})";
                    var itemComp = machineFilterDropDown.AddItem(label, userData: id);
                    if (itemComp is GUITextBlock tb)
                    {
                        tb.AutoScaleHorizontal = true;
                        tb.ToolTip = label;
                    }
                }
                if (machineFilterDropDown.ListBox != null)
                {
                    machineFilterDropDown.ListBox.RectTransform.MinSize = new Point(GUI.IntScale(260f), 0);
                }
                machineFilterDropDown.SelectItem(machineFilterId);
            }
            finally
            {
                syncingMachineDropDown = false;
            }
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

        private void UpdateCraftableOnlyButtonVisual()
        {
            if (craftableOnlyBorder != null)
            {
                craftableOnlyBorder.Color = craftableOnly ? XeRuleIconHelper.AllowColor : new Color(110, 134, 140, 200);
            }
            if (craftableOnlyBtn != null)
            {
                craftableOnlyBtn.Selected = craftableOnly;
                craftableOnlyBtn.Color = craftableOnly ? new Color(28, 78, 56, 245) : new Color(22, 32, 36, 240);
                craftableOnlyBtn.HoverColor = craftableOnly ? new Color(38, 102, 72, 250) : new Color(40, 56, 64, 245);
                craftableOnlyBtn.SelectedColor = new Color(28, 78, 56, 245);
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
                craftableOnlyIcon.Color = craftableOnly ? new Color(220, 255, 232) : new Color(118, 136, 144);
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
                    ? new Color(255, 204, 52, 255)
                    : new Color(130, 148, 150, 155);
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

            selectedFavBtn = XeUiKit.IconButton(
                new RectTransform(new Vector2(0.64f, 0.64f), hdrToolsRow.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetStarIconSprite(),
                TextManager.Get("xe.craft.favbtn.tip").Fallback("Toggle favorite (pin to top)"),
                ToggleSelectedFavorite,
                out selectedFavIcon,
                new Color(120, 138, 140, 105),
                iconScale: 0.84f,
                framed: false);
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
            queueOrderBtn = XeUiKit.CreateIconLabelButton(
                new RectTransform(new Vector2(0.58f, 0.96f), orderActionRow.RectTransform),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ModeCraft),
                TextManager.Get("xe.craft.queuecraft").Fallback("Queue Craft"),
                TextManager.Get("xe.craft.queuecraft").Fallback("Queue Craft"),
                SubmitCurrentOrder,
                out queueOrderIcon,
                out queueOrderLabel,
                iconTint: new Color(235, 255, 250, 255),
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
            saveRuleBtn = new GUIButton(new RectTransform(new Vector2(0.40f, 1f), ruleActionRow.RectTransform), TextManager.Get("xe.craft.autorule.save").Fallback("Save Target"), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    SaveSelectedRuleTarget();
                    return true;
                }
            };
            saveRuleBtn.TextBlock.AutoScaleHorizontal = true;
            XeUiKit.ApplyPrimaryButtonStyle(saveRuleBtn);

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
                }
            };
            deleteRuleBtn.TextBlock.AutoScaleHorizontal = true;
            XeUiKit.ApplyDangerButtonStyle(deleteRuleBtn);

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
