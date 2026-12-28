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
            Stock = 3,
            Skill = 4,
            Price = 5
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
            craftableOnlyBtn = XeUiKit.Init(XeUiKit.CreateButton(
                new RectTransform(new Vector2(0.92f, 0.92f), craftableOnlyBorder.RectTransform, Anchor.Center),
                string.Empty,
                style: null), _w =>
            {
                _w.OnClicked = (_, _) =>
                {
                    craftableOnly = !craftableOnly;
                    UpdateCraftableOnlyButtonVisual();
                    RefreshCatalog(force: true);
                    return true;
                };
            });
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
            autoRefillTick = XeUiKit.Init(XeUiKit.CreateTickBox(new RectTransform(new Vector2(0.94f, 0.90f), refillFrame.RectTransform, Anchor.Center), TextManager.Get("xe.craft.autorefillshort").Fallback("Auto-Refill"), GUIStyle.SmallFont), _w =>
            {
                _w.Selected = currentState?.AutoRefillEmptyEnabled ?? true;
                _w.ToolTip = TextManager.Get("xe.craft.autorefillglobal.tip");
                _w.OnSelected = box =>
                {
                    XeCommandBus.RequestAutoRuleUpdate(new XeNetAutoRuleUpdateRequest
                    {
                        TerminalId = terminalId,
                        Action = XeAutoRuleAction.SetAutoRefillEmpty,
                        Enabled = box.Selected
                    }, Character.Controlled);
                    return true;
                };
            });
            autoRefillTick.TextBlock.AutoScaleHorizontal = true;
            int initPct = currentState?.AutoRefillThresholdPct ?? 99;
            autoRefillThresholdBtn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(0.18f, 1f), autoSubRow.RectTransform), $"≤{initPct}%", style: "GUIButtonSmall"), _w =>
            {
                _w.ToolTip = TextManager.Get("xe.craft.autorefillthreshold.tip");
                _w.OnClicked = (_, _) =>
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
                };
            });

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

            var allBtn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(0.92f, 0.92f), catIconsRow.RectTransform, Anchor.CenterLeft, null, null, null, ScaleBasis.BothHeight), Alignment.Center, "CategoryButton.All"), _w =>
            {
                _w.ToolTip = TextManager.Get("MapEntityCategory.All");
                _w.Selected = !categoryFilter.HasValue && !favoritesOnlyFilter;
                _w.UserData = null;
                _w.OnClicked = OnCategoryClicked;
            });
            categoryButtons.Add(allBtn);

            for (int i = 0; i < FilterCategories.Length; i++)
            {
                var cat = FilterCategories[i];
                var catBtn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(0.92f, 0.92f), catIconsRow.RectTransform, Anchor.CenterLeft, null, null, null, ScaleBasis.BothHeight), Alignment.Center, "CategoryButton." + cat), _w =>
                {
                    _w.ToolTip = TextManager.Get("MapEntityCategory." + cat);
                    _w.Selected = categoryFilter == cat && !favoritesOnlyFilter;
                    _w.UserData = cat;
                    _w.OnClicked = OnCategoryClicked;
                });
                categoryButtons.Add(catBtn);
            }

            new GUIFrame(new RectTransform(new Point(2, Math.Max(14, GUI.IntScale(16f))), catIconsRow.RectTransform, Anchor.CenterLeft, isFixedSize: true), style: null)
            {
                Color = XeUiPalette.WithAlpha(XeUiPalette.BorderTealStrong, 140),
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
            catalogListBox = XeUiKit.Init(XeUiKit.CreateListBox(new RectTransform(new Vector2(1f, 0.762f), layout.RectTransform), isHorizontal: false), _w =>
            {
                _w.Spacing = 2;
                _w.PlaySoundOnSelect = true;
                _w.OnSelected = OnCatalogRowSelected;
            });

            UpdateFilterAndSortButtons();
        }

        private GUITextBox CreateModeSearchBox(RectTransform parent, float widthFrac)
        {
            var box = XeUiKit.Init(XeUiKit.CreateTextBox(new RectTransform(new Vector2(widthFrac, 1f), parent), searchQuery, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true), _w =>
            {
                _w.OverflowClip = true;
            });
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
    }
}
#endif
