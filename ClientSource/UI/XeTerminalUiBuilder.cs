#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using XenoEnergistics.Net;
using XenoEnergistics.Power;
using XenoEnergistics.Protocol;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace XenoEnergistics.UI
{
    /// <summary>
    /// Multi-tab AE2-inspired Barotrauma GUI builder for XeTerminalComponent:
    /// - Persistent Header (Status, Debug indicator, Cabinets, Bandwidth, Slots bar)
    /// - Tab Bar (Storage Grid vs Bus & Cabinet Manager)
    /// - Zero-flicker virtualized Storage Grid / List view with direct Inventory drag-and-drop deposit
    /// - Slim Footer (command feedback + Deposit Held / Quick Deposit buttons)
    /// </summary>
    public sealed class XeTerminalUiBuilder
    {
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
        internal TerminalViewModel ViewModel => viewModel;
        private readonly bool? explicitIsAccessPanel;
        private readonly List<XeTerminalGridItem> filteredGridItems = new List<XeTerminalGridItem>();
        private readonly List<GUIButton> categoryButtons = new List<GUIButton>();
        private readonly XeStorageGridView storageGridView;
        private readonly XeCraftingTab craftingTab;
        private readonly XeNetworkManagerTab networkManagerTab;
        private readonly XePowerCoreTab powerCoreTab;

        private GUITextBlock? titleLabel;
        private GUIFrame? statusLampHoverHost;
        private GUITickBox? statusLamp;
        private GUITextBlock? wirelessTagLabel;
        private GUITextBlock? debugTagLabel;
        private GUITextBlock? cabinetLabel;
        private GUITextBlock? bandwidthLabel;
        private GUITextBlock? slotsLabel;
        private GUIProgressBar? slotsBar;
        private GUITextBlock? slotsBarLabel;
        private GUITextBlock? energyLabel;
        private GUIProgressBar? energyBar;
        private GUITextBlock? energyBarLabel;

        private GUIButton? storageTabButton;
        private GUIButton? craftingTabButton;
        private GUIButton? networkTabButton;
        private GUIButton? powerCoreTabButton;
        private GUIImage? storageTabIcon;
        private GUIImage? craftingTabIcon;
        private GUIImage? networkTabIcon;
        private GUIImage? powerCoreTabIcon;
        private GUITextBlock? storageTabLabel;
        private GUITextBlock? craftingTabLabel;
        private GUITextBlock? networkTabLabel;
        private GUITextBlock? powerCoreTabLabel;
        private GUIFrame? storageTabRoot;
        private GUIFrame? craftingTabRoot;
        private GUIFrame? networkTabRoot;
        private GUIFrame? powerCoreTabRoot;

        private GUITextBox? searchBox;
        private GUIDropDown? contentFilterDropDown;
        private GUIButton? viewModeButton;
        private GUIImage? viewModeButtonIcon;
        private GUIDropDown? statusFilterDropDown;
        private GUIButton? sortButton;
        private GUIImage? sortButtonIcon;
        private GUIButton? whitelistFilterButton;
        private GUIImage? whitelistIcon;
        private GUIButton? defaultPresetButton;
        private GUIImage? defaultPresetIcon;
        private GUIImage? defaultPresetPinBadge;
        private GUIFrame? terminalRootFrame;
        private GUIFrame? defaultPresetPopover;
        private readonly List<(string Key, GUIButton Btn, GUITickBox Check)> defaultPresetRows = new();
        private bool presetPopoverJustOpened;
        private GUIButton? freezeLayoutButton;
        private GUIImage? freezeLayoutIcon;
        private GUILayoutGroup? rootLayout;
        private GUIFrame? bodyHost;
        private GUIFrame? footerFrame;
        private GUITextBlock? feedbackBanner;
        private GUIButton? footerSortBtn;
        private GUIButton? footerDepositHeldBtn;
        private GUIButton? footerQuickDepositBtn;

        private int lastHeaderVersion = -1;
        private int lastListVersion = -1;
        private int lastFeedbackVersion = -1;
        private int lastHudVersion = -1;
        private double nextStorageAutomationPollTime;
        private double nextEnergyHeaderRefreshTime;
        private double nextToolbarExtrasRefreshTime;
        private GUILayoutGroup? tabExtrasHost;
        private readonly List<(GUIButton Button, XeUiKit.XeUiToolbarButtonSpec Spec)> dynamicToolbarExtras = new();
        private bool wasShiftFrozen;
        private bool lastDebugMode;
        private bool lastProtocolMismatch;
        private bool lastHasServerHeader;
        private bool filterDirty = true;
        private TerminalTab lastRenderedTab = TerminalTab.Storage;

        private static readonly Dictionary<ushort, WeakReference<XeTerminalUiBuilder>> OpenBuilders = new();

        static XeTerminalUiBuilder()
        {
            XeSessionLifecycle.RegisterRoundReset("XeTerminalUiBuilder.OpenBuilders", static () =>
            {
                foreach (var weak in OpenBuilders.Values)
                {
                    if (weak.TryGetTarget(out var target))
                    {
                        try { target.Cleanup(); } catch { }
                    }
                }
                OpenBuilders.Clear();
            });
        }

        internal static bool TryGetOpenBuilder(ushort terminalId, out XeTerminalUiBuilder builder)
        {
            builder = null!;
            if (terminalId == 0 || !OpenBuilders.TryGetValue(terminalId, out var weak))
            {
                return false;
            }
            if (!weak.TryGetTarget(out var target) || target.terminalRootFrame == null)
            {
                OpenBuilders.Remove(terminalId);
                return false;
            }
            builder = target;
            return true;
        }

        internal bool ApplyExternalSearch(string query)
        {
            if (terminalRootFrame == null) { return false; }
            string normalized = query ?? string.Empty;
            SwitchTab(TerminalTab.Storage);
            viewModel.SearchQuery = normalized;
            if (searchBox != null && !string.Equals(searchBox.Text, normalized, StringComparison.Ordinal))
            {
                searchBox.Text = normalized;
            }
            storageGridView.ResetScroll();
            filterDirty = true;
            Refresh(force: true);
            return true;
        }

        internal bool TryOpenCraftingForItem(Identifier targetId)
        {
            if (terminalRootFrame == null || targetId.IsEmpty || IsAccessPanelTerminal())
            {
                return false;
            }
            OpenCraftForItem(targetId);
            return true;
        }

        private bool IsAccessPanelTerminal() =>
            explicitIsAccessPanel ??
            ((Entity.FindEntityByID(terminalId) as Item)?.GetComponent<Barotrauma.Items.Components.XeTerminalComponent>()?.IsAccessPanel == true);

        public XeTerminalUiBuilder(ushort terminalId, TerminalViewModel? viewModel = null, bool? isAccessPanel = null)
        {
            this.terminalId = terminalId;
            this.explicitIsAccessPanel = isAccessPanel;
            this.viewModel = viewModel ?? TerminalViewModel.Instance;
            storageGridView = new XeStorageGridView(terminalId, this.viewModel);
            craftingTab = new XeCraftingTab(terminalId, this.viewModel);
            networkManagerTab = new XeNetworkManagerTab(terminalId);
            powerCoreTab = new XePowerCoreTab(terminalId);
            storageGridView.OnRequestCraftItem = OpenCraftForItem;
        }

        public void Build(GUIFrame rootFrame)
        {
            CloseDefaultPresetPopover();
            defaultPresetPopover = null;
            defaultPresetRows.Clear();
            terminalRootFrame = rootFrame;
            networkManagerTab.Cleanup();
            powerCoreTab.Cleanup();
            XeUiKit.ClearContentPreservingDragHandle(rootFrame);
            categoryButtons.Clear();
            filteredGridItems.Clear();
            lastHeaderVersion = -1;
            lastListVersion = -1;
            lastFeedbackVersion = -1;
            lastHudVersion = -1;
            nextStorageAutomationPollTime = 0;
            nextEnergyHeaderRefreshTime = 0;
            nextToolbarExtrasRefreshTime = 0;
            dynamicToolbarExtras.Clear();
            tabExtrasHost = null;
            wasShiftFrozen = false;
            filterDirty = true;

            var outer = XeUiKit.CreateVanillaPaddedBody(rootFrame, 0.01f);
            rootLayout = outer;

            BuildHeader(outer);
            BuildTabBar(outer);
            BuildTabBody(outer);
            BuildSlimFooter(outer);
            BuildDefaultPresetPopover(rootFrame);

            new GUICustomComponent(new RectTransform(Vector2.One, rootFrame.RectTransform), (spriteBatch, _) =>
            {
                if (viewModel.ActiveTab == TerminalTab.Storage)
                {
                    storageGridView.DrawHoveredTooltip(spriteBatch);
                }
                else if (viewModel.ActiveTab == TerminalTab.PowerCore)
                {
                    powerCoreTab.DrawHoveredTooltip(spriteBatch);
                }
                else if (viewModel.ActiveTab == TerminalTab.Crafting)
                {
                    craftingTab.DrawHoveredTooltip(spriteBatch);
                }
            })
            {
                CanBeFocused = false
            };

            bool isAccessPanel = IsAccessPanelTerminal();
            if (isAccessPanel)
            {
                viewModel.ActiveTab = TerminalTab.Storage;
            }
            SwitchTab(isAccessPanel ? TerminalTab.Storage : viewModel.ActiveTab);
            if (rootLayout != null)
            {
                XeUiKit.FlushLayout(rootLayout, commitVisible: true);
            }
            XeCommandBus.OnTerminalPresetSynced -= HandleTerminalPresetSynced;
            XeCommandBus.OnTerminalPresetSynced += HandleTerminalPresetSynced;
            if (terminalId != 0)
            {
                OpenBuilders[terminalId] = new WeakReference<XeTerminalUiBuilder>(this);
            }
            Refresh(force: true);
        }

        public void Cleanup()
        {
            if (terminalId != 0 &&
                OpenBuilders.TryGetValue(terminalId, out var weak) &&
                (!weak.TryGetTarget(out var existing) || ReferenceEquals(existing, this)))
            {
                OpenBuilders.Remove(terminalId);
            }
            XeCommandBus.OnTerminalPresetSynced -= HandleTerminalPresetSynced;
            CloseDefaultPresetPopover();
            networkManagerTab.Cleanup();
            powerCoreTab.Cleanup();
        }

        private void HandleTerminalPresetSynced(ushort syncedTerminalId, string defaultOpenFilter, string pinnedFilterIds)
        {
            _ = defaultOpenFilter;
            _ = pinnedFilterIds;
            if (syncedTerminalId != terminalId) { return; }
            viewModel.InvalidateTerminalFavoritesCache();
            UpdateFilterPresetButtons();
            filterDirty = true;
        }

        public void ApplyGridDirectory(XeNetGridDirectorySync directory)
        {
            networkManagerTab.ApplyDirectory(directory);
            powerCoreTab.ApplyDirectory(directory);
        }

        public void ApplyAutomationState(XeNetAutomationStateSync state)
        {
            viewModel.ApplyAutomationHud(state);
            craftingTab.ApplyAutomationState(state);
        }

        private void OpenCraftForItem(Identifier targetId)
        {
            if (targetId.IsEmpty || IsAccessPanelTerminal()) { return; }
            SwitchTab(TerminalTab.Crafting);
            craftingTab.OpenRecipeForItem(targetId);
        }

        private void BuildHeader(GUILayoutGroup parent)
        {
            var headerFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.105f), parent.RectTransform), "InnerFrameDark")
            {
                CanBeFocused = false
            };

            var headerRows = new GUILayoutGroup(new RectTransform(new Vector2(0.97f, 0.88f), headerFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.06f
            };

            var topRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.52f), headerRows.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };

            titleLabel = new GUITextBlock(new RectTransform(new Vector2(0.22f, 1f), topRow.RectTransform), TextManager.Get("entityname.xe_terminal").Fallback("Logistics Terminal"), null, GUIStyle.SubHeadingFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var statusGroup = new GUILayoutGroup(new RectTransform(new Vector2(0.27f, 1f), topRow.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = false,
                RelativeSpacing = 0.02f
            };
            statusLampHoverHost = new GUIFrame(new RectTransform(new Vector2(0.56f, 0.92f), statusGroup.RectTransform, Anchor.CenterLeft), style: null)
            {
                Color = Color.Transparent,
                OutlineColor = Color.Transparent,
                CanBeFocused = true,
                HoverCursor = CursorState.Default
            };
            statusLamp = XeUiKit.Init(XeUiKit.CreateTickBox(new RectTransform(Vector2.One, statusLampHoverHost.RectTransform, Anchor.CenterLeft), string.Empty, GUIStyle.SmallFont, "IndicatorLightGreen"), _w =>
            {
                _w.Selected = true;
            });
            statusLamp.TextBlock.AutoScaleHorizontal = true;
            XeUiKit.MakeReadOnlyLamp(statusLamp);

            wirelessTagLabel = new GUITextBlock(new RectTransform(new Vector2(0.24f, 1f), statusGroup.RectTransform), TextManager.Get("xe.status.wireless").Fallback("Wireless"), GUIStyle.Blue, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false,
                Visible = false
            };

            debugTagLabel = new GUITextBlock(new RectTransform(new Vector2(0.20f, 1f), statusGroup.RectTransform), TextManager.Get("xe.status.debug").Fallback("DEBUG"), GUIStyle.Orange, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false,
                Visible = false
            };

            cabinetLabel = new GUITextBlock(new RectTransform(new Vector2(0.19f, 1f), topRow.RectTransform), string.Empty, GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            bandwidthLabel = new GUITextBlock(new RectTransform(new Vector2(0.19f, 1f), topRow.RectTransform), string.Empty, GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterRight)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var hudSlot = new GUIFrame(new RectTransform(new Vector2(0.05f, 1f), topRow.RectTransform), style: null)
            {
                Color = Color.Transparent,
                OutlineColor = Color.Transparent,
                CanBeFocused = false
            };
            XeUiKit.IconButton(
                new RectTransform(new Vector2(0.88f, 0.88f), hudSlot.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.HudOverlay),
                TextManager.Get("xe.hud.btn.tooltip").Fallback("Open Player Screen HUD Free Canvas (Alt+H)"),
                () => XenoEnergistics.HudOverlay.XeHudOverlayController.OpenEditMode(),
                out _,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.78f);

            var slotRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.48f), headerRows.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };

            slotsLabel = new GUITextBlock(new RectTransform(new Vector2(0.10f, 1f), slotRow.RectTransform), TextManager.Get("xe.ui.storagecap").Fallback("Storage"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterRight)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            slotsBar = new GUIProgressBar(new RectTransform(new Vector2(0.36f, 0.78f), slotRow.RectTransform, Anchor.Center), 0f, GUIStyle.Green);
            new GUIFrame(new RectTransform(new Vector2(0.98f, 0.84f), slotsBar.RectTransform, Anchor.Center), style: null)
            {
                Color = XeUiPalette.BackdropDim,
                CanBeFocused = false
            };
            slotsBarLabel = new GUITextBlock(new RectTransform(Vector2.One, slotsBar.RectTransform, Anchor.Center), string.Empty, XeUiPalette.TextPanelLight, GUIStyle.SmallFont, Alignment.Center)
            {
                Shadow = true,
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            energyLabel = new GUITextBlock(new RectTransform(new Vector2(0.14f, 1f), slotRow.RectTransform), string.Empty, GUIStyle.Green, GUIStyle.SmallFont, Alignment.CenterRight)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            energyBar = new GUIProgressBar(new RectTransform(new Vector2(0.36f, 0.78f), slotRow.RectTransform, Anchor.Center), 0f, GUIStyle.ColorInventoryFull);
            new GUIFrame(new RectTransform(new Vector2(0.98f, 0.84f), energyBar.RectTransform, Anchor.Center), style: null)
            {
                Color = XeUiPalette.BackdropDim,
                CanBeFocused = false
            };
            energyBarLabel = new GUITextBlock(new RectTransform(Vector2.One, energyBar.RectTransform, Anchor.Center), string.Empty, XeUiPalette.TextPanelLight, GUIStyle.SmallFont, Alignment.Center)
            {
                Shadow = true,
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
        }

        private void BuildTabBar(GUILayoutGroup parent)
        {
            var tabRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.046f), parent.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = false,
                RelativeSpacing = 0.010f
            };

            storageTabButton = XeUiKit.CreateIconLabelButton(
                new RectTransform(new Vector2(0.18f, 1f), tabRow.RectTransform),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.TabStorage),
                TextManager.Get("xe.tab.storage").Fallback("Storage"),
                TextManager.Get("xe.tab.storage").Fallback("Storage"),
                () => SwitchTab(TerminalTab.Storage),
                out storageTabIcon,
                out storageTabLabel,
                style: "GUITabButton",
                iconRatio: 0.24f,
                iconScale: 0.80f);

            craftingTabButton = XeUiKit.CreateIconLabelButton(
                new RectTransform(new Vector2(0.19f, 1f), tabRow.RectTransform),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ModeCraft),
                TextManager.Get("xe.tab.crafting").Fallback("Crafting"),
                TextManager.Get("xe.tab.crafting").Fallback("Crafting"),
                () => SwitchTab(TerminalTab.Crafting),
                out craftingTabIcon,
                out craftingTabLabel,
                style: "GUITabButton",
                iconRatio: 0.24f,
                iconScale: 0.80f);

            networkTabButton = XeUiKit.CreateIconLabelButton(
                new RectTransform(new Vector2(0.20f, 1f), tabRow.RectTransform),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.TabDrives),
                TextManager.Get("xe.tab.network").Fallback("Drives & Buses"),
                TextManager.Get("xe.tab.network").Fallback("Drives & Buses"),
                () => SwitchTab(TerminalTab.Network),
                out networkTabIcon,
                out networkTabLabel,
                style: "GUITabButton",
                iconRatio: 0.22f,
                iconScale: 0.80f);

            powerCoreTabButton = XeUiKit.CreateIconLabelButton(
                new RectTransform(new Vector2(0.19f, 1f), tabRow.RectTransform),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.TabPower),
                TextManager.Get("xe.tab.powercore").Fallback("Power & Core"),
                TextManager.Get("xe.tab.powercore").Fallback("Power & Core"),
                () => SwitchTab(TerminalTab.PowerCore),
                out powerCoreTabIcon,
                out powerCoreTabLabel,
                style: "GUITabButton",
                iconRatio: 0.24f,
                iconScale: 0.80f);

            // Extensible right-side slot for future terminal header/tab actions (dynamically toggled in Refresh)
            tabExtrasHost = new GUILayoutGroup(new RectTransform(new Vector2(0.20f, 1f), tabRow.RectTransform, Anchor.CenterRight), isHorizontal: true, Anchor.CenterRight)
            {
                Stretch = false,
                AbsoluteSpacing = 5
            };
            dynamicToolbarExtras.Clear();
            dynamicToolbarExtras.AddRange(XeUiKit.PopulateToolbarExtras(tabExtrasHost, "terminal.header.actions", 0.88f, terminalId));

            SyncAccessPanelTabVisibility();
        }

        private void SyncAccessPanelTabVisibility()
        {
            bool isAccessPanel = IsAccessPanelTerminal();
            if (isAccessPanel)
            {
                if (craftingTabButton != null)
                {
                    craftingTabButton.Visible = false;
                    craftingTabButton.IgnoreLayoutGroups = true;
                }
                if (networkTabButton != null)
                {
                    networkTabButton.Visible = false;
                    networkTabButton.IgnoreLayoutGroups = true;
                }
                if (powerCoreTabButton != null)
                {
                    powerCoreTabButton.Visible = false;
                    powerCoreTabButton.IgnoreLayoutGroups = true;
                }
                if (storageTabButton != null)
                {
                    storageTabButton.RectTransform.RelativeSize = new Vector2(0.26f, 1f);
                }
            }
        }

        private void BuildTabBody(GUILayoutGroup parent)
        {
            bodyHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.76f), parent.RectTransform), null);

            storageTabRoot = new GUIFrame(new RectTransform(Vector2.One, bodyHost.RectTransform), null);
            BuildStorageTab(storageTabRoot);

            craftingTabRoot = new GUIFrame(new RectTransform(Vector2.One, bodyHost.RectTransform), null)
            {
                Visible = false,
                IgnoreLayoutGroups = true
            };
            craftingTab.Build(craftingTabRoot);

            networkTabRoot = new GUIFrame(new RectTransform(Vector2.One, bodyHost.RectTransform), null)
            {
                Visible = false,
                IgnoreLayoutGroups = true
            };
            networkManagerTab.Build(networkTabRoot);

            powerCoreTabRoot = new GUIFrame(new RectTransform(Vector2.One, bodyHost.RectTransform), null)
            {
                Visible = false,
                IgnoreLayoutGroups = true
            };
            powerCoreTab.Build(powerCoreTabRoot);
        }

        private void BuildStorageTab(GUIFrame root)
        {
            var layout = new GUILayoutGroup(new RectTransform(Vector2.One, root.RectTransform), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };

            var topBar = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.145f), layout.RectTransform), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.08f
            };

            var searchRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.52f), topBar.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                AbsoluteSpacing = XeUiKit.GapXs
            };

            searchBox = XeUiKit.Init(XeUiKit.CreateTextBox(new RectTransform(new Vector2(0.46f, 1f), searchRow.RectTransform), viewModel.SearchQuery, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true), _w =>
            {
                _w.OverflowClip = true;
                _w.ToolTip = TextManager.Get("xe.ui.searchtip");
            });
            searchBox.OnTextChanged += (_, text) =>
            {
                viewModel.SearchQuery = text ?? string.Empty;
                storageGridView.ResetScroll();
                filterDirty = true;
                return true;
            };
            searchBox.OnEnterPressed += (tb, _) =>
            {
                tb.Deselect();
                return true;
            };

            contentFilterDropDown = XeUiKit.CreateDropDown(
                new RectTransform(new Vector2(0.28f, 1f), searchRow.RectTransform),
                elementCount: 3,
                buttonToolTip: TextManager.Get("xe.tip.contentfilter"));
            contentFilterDropDown.AddItem(TextManager.Get("xe.ui.content.stored").Fallback("Stored"), TerminalContentFilter.StoredOnly);
            contentFilterDropDown.AddItem(TextManager.Get("xe.ui.content.all").Fallback("All+Craft"), TerminalContentFilter.StoredAndCraftable);
            contentFilterDropDown.AddItem(TextManager.Get("xe.ui.content.craftable").Fallback("Craftable"), TerminalContentFilter.CraftableOnly);
            contentFilterDropDown.SelectItem(viewModel.ContentFilter);
            contentFilterDropDown.OnSelected = (_, userData) =>
            {
                if (userData is TerminalContentFilter next && next != viewModel.ContentFilter)
                {
                    viewModel.ContentFilter = next;
                    storageGridView.ResetScroll();
                    filterDirty = true;
                }
                return true;
            };

            statusFilterDropDown = XeUiKit.CreateDropDown(
                new RectTransform(new Vector2(0.24f, 1f), searchRow.RectTransform),
                elementCount: 3,
                buttonToolTip: TextManager.Get("xe.tip.statusfilter"));
            statusFilterDropDown.AddItem(TextManager.Get("xe.ui.filter.all").Fallback("All"), TerminalStatusFilter.All);
            statusFilterDropDown.AddItem(TextManager.Get("xe.ui.filter.usable").Fallback("Usable"), TerminalStatusFilter.UsableOnly);
            statusFilterDropDown.AddItem(TextManager.Get("xe.ui.filter.degraded").Fallback("Degraded"), TerminalStatusFilter.DegradedOnly);
            statusFilterDropDown.SelectItem(viewModel.StatusFilter);
            statusFilterDropDown.OnSelected = (_, userData) =>
            {
                if (userData is TerminalStatusFilter next && next != viewModel.StatusFilter)
                {
                    viewModel.StatusFilter = next;
                    storageGridView.ResetScroll();
                    filterDirty = true;
                }
                return true;
            };

            int toolBtnSz = XeUiKit.BtnMd;
            int toolGap = XeUiKit.GapXs;
            int toolClusterW = toolBtnSz * 2 + toolGap;

            var rightSearchTools = new GUILayoutGroup(
                new RectTransform(new Point(toolClusterW, toolBtnSz), searchRow.RectTransform, Anchor.CenterRight, isFixedSize: true),
                isHorizontal: true,
                Anchor.CenterRight)
            {
                Stretch = false,
                AbsoluteSpacing = toolGap,
                CanBeFocused = false
            };

            viewModeButton = XeUiKit.SquareIconButton(
                rightSearchTools.RectTransform,
                toolBtnSz,
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ViewGrid),
                TextManager.Get("xe.tip.viewmode"),
                () =>
                {
                    viewModel.ViewMode = viewModel.ViewMode == TerminalViewMode.Grid
                        ? TerminalViewMode.List
                        : TerminalViewMode.Grid;
                    UpdateSortAndViewButtons();
                    storageGridView.ResetScroll();
                    storageGridView.SetItems(filteredGridItems);
                },
                out viewModeButtonIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.72f,
                anchor: Anchor.CenterRight);

            sortButton = XeUiKit.SquareIconButton(
                rightSearchTools.RectTransform,
                toolBtnSz,
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.SortCount),
                TextManager.Get("xe.tip.sortmode"),
                () =>
                {
                    viewModel.SortMode = viewModel.SortMode == TerminalSortMode.CountDesc
                        ? TerminalSortMode.NameAsc
                        : TerminalSortMode.CountDesc;
                    UpdateSortAndViewButtons();
                    storageGridView.ResetScroll();
                    filterDirty = true;
                },
                out sortButtonIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.72f,
                anchor: Anchor.CenterRight);
            UpdateSortAndViewButtons();

            var catRow = new GUIFrame(new RectTransform(new Vector2(1f, 0.48f), topBar.RectTransform), style: null)
            {
                Color = Color.Transparent,
                OutlineColor = Color.Transparent,
                CanBeFocused = false
            };

            int catBtnSz = Math.Clamp(GUI.IntScale(38f), 32, 44);
            var catIconsRow = new GUILayoutGroup(new RectTransform(new Vector2(0.80f, 1f), catRow.RectTransform, Anchor.CenterLeft), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = false,
                AbsoluteSpacing = Math.Max(2, GUI.IntScale(3f))
            };

            var allBtn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Point(catBtnSz, catBtnSz), catIconsRow.RectTransform, Anchor.CenterLeft, isFixedSize: true), Alignment.Center, "CategoryButton.All"), _w =>
            {
                _w.ToolTip = TextManager.Get("MapEntityCategory.All");
                _w.Selected = !viewModel.CategoryFilter.HasValue && !viewModel.WhitelistOnlyFilter;
                _w.UserData = null;
                _w.OnClicked = OnCategoryClicked;
            });
            categoryButtons.Add(allBtn);

            for (int i = 0; i < FilterCategories.Length; i++)
            {
                var cat = FilterCategories[i];
                var catBtn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Point(catBtnSz, catBtnSz), catIconsRow.RectTransform, Anchor.CenterLeft, isFixedSize: true), Alignment.Center, "CategoryButton." + cat), _w =>
                {
                    _w.ToolTip = TextManager.Get("MapEntityCategory." + cat);
                    _w.Selected = viewModel.CategoryFilter == cat && !viewModel.WhitelistOnlyFilter;
                    _w.UserData = cat;
                    _w.OnClicked = OnCategoryClicked;
                });
                categoryButtons.Add(catBtn);
            }

            // Subtle vertical divider between vanilla category filters and personal whitelist star
            XeUiKit.VDivider(catIconsRow.RectTransform, heightPx: XeUiKit.DividerH, color: XeUiPalette.WithAlpha(XeUiPalette.BorderTealStrong, 140));

            // Vanilla CategoryButton.* glyphs fill ~62% of their 64x64 canvas (centerY=0.504);
            // GUIStarIconBright fills 84.4% of its 45x45 canvas (centerY=0.556) — match visually & lift by 1-2px.
            whitelistFilterButton = XeUiKit.SquareIconButton(
                catIconsRow.RectTransform,
                catBtnSz,
                XeRuleIconHelper.GetStarIconSprite(),
                TextManager.Get("xe.ui.whitelist.tip"),
                () =>
                {
                    searchBox?.Deselect();
                    viewModel.WhitelistOnlyFilter = !viewModel.WhitelistOnlyFilter;
                    if (viewModel.WhitelistOnlyFilter)
                    {
                        viewModel.CategoryFilter = null;
                    }
                    UpdateFilterPresetButtons();
                    storageGridView.ResetScroll();
                    filterDirty = true;
                },
                out whitelistIcon,
                XeRuleIconHelper.VanillaIconNormal,
                iconScale: 0.73f,
                style: null,
                anchor: Anchor.CenterLeft);
            whitelistIcon.RectTransform.AbsoluteOffset = new Point(0, -Math.Max(1, GUI.IntScale(1.5f)));

            var rightToolsRow = new GUILayoutGroup(
                new RectTransform(new Point(toolClusterW, toolBtnSz), catRow.RectTransform, Anchor.CenterRight, isFixedSize: true),
                isHorizontal: true,
                Anchor.CenterRight)
            {
                Stretch = false,
                AbsoluteSpacing = toolGap
            };

            freezeLayoutButton = XeUiKit.SquareIconButton(
                rightToolsRow.RectTransform,
                toolBtnSz,
                XeRuleIconHelper.GetLockIconSprite(viewModel.IsLayoutFrozen),
                TextManager.Get("xe.ui.freezelayout.tip"),
                () =>
                {
                    viewModel.IsLayoutFrozen = !viewModel.IsLayoutFrozen;
                    UpdateFreezeLayoutButton();
                    if (!viewModel.IsLayoutFrozen)
                    {
                        filterDirty = true;
                    }
                },
                out freezeLayoutIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.72f,
                anchor: Anchor.CenterRight);

            defaultPresetButton = XeUiKit.SquareIconButton(
                rightToolsRow.RectTransform,
                toolBtnSz,
                XeRuleIconHelper.GetRecentlyUsedIconSprite(),
                TextManager.Get("xe.ui.defaultpreset.tip"),
                ToggleDefaultPresetPopover,
                out defaultPresetIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.72f,
                anchor: Anchor.CenterRight);
            defaultPresetPinBadge = new GUIImage(new RectTransform(new Vector2(0.38f, 0.38f), defaultPresetButton.RectTransform, Anchor.TopRight), XeRuleIconHelper.GetUiIconSprite(XeUiIcon.PinCorner), scaleToFit: true)
            {
                CanBeFocused = false,
                Color = XeRuleIconHelper.GoldActive,
                Visible = false
            };
            UpdateFreezeLayoutButton();
            UpdateFilterPresetButtons();

            var gridHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.843f), layout.RectTransform), null);
            storageGridView.Build(gridHost);
        }

        private void BuildSlimFooter(GUILayoutGroup parent)
        {
            footerFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.068f), parent.RectTransform), "InnerFrameDark")
            {
                CanBeFocused = false
            };

            var row = new GUIFrame(new RectTransform(new Vector2(0.97f, 0.80f), footerFrame.RectTransform, Anchor.Center), style: null)
            {
                Color = Color.Transparent,
                OutlineColor = Color.Transparent,
                CanBeFocused = false
            };

            feedbackBanner = new GUITextBlock(new RectTransform(new Vector2(0.76f, 1f), row.RectTransform, Anchor.CenterLeft), string.Empty, GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            int footerBtnSz = XeUiKit.BtnMd;
            var footerActions = new GUILayoutGroup(
                new RectTransform(new Point(footerBtnSz * 3 + XeUiKit.GapSm * 2, footerBtnSz), row.RectTransform, Anchor.CenterRight, isFixedSize: true),
                isHorizontal: true,
                Anchor.CenterRight)
            {
                Stretch = false,
                AbsoluteSpacing = XeUiKit.GapSm
            };

            string sortName = TextManager.Get("xe.ui.sort").Fallback("Sort").Value;
            string sortTip = TextManager.Get("xe.ui.sort.tip").Value;
            footerSortBtn = XeUiKit.SquareIconButton(
                footerActions.RectTransform,
                footerBtnSz,
                XeRuleIconHelper.GetBalanceIconSprite(),
                $"{sortName}\n{sortTip}",
                () => XeCommandBus.RequestSortContainers(terminalId, Character.Controlled),
                out _,
                Color.White,
                iconScale: 0.72f,
                anchor: Anchor.CenterRight);

            string heldName = TextManager.Get("xe.ui.depositheld").Fallback("Deposit Held").Value;
            string heldTip = TextManager.Get("xe.tip.depositheld").Value;
            footerDepositHeldBtn = XeUiKit.SquareIconButton(
                footerActions.RectTransform,
                footerBtnSz,
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.DepositHeld),
                $"{heldName}\n{heldTip}",
                () => XeCommandBus.RequestDepositHeldItem(terminalId, Character.Controlled),
                out _,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.76f,
                anchor: Anchor.CenterRight);

            string quickName = TextManager.Get("xe.ui.quickdeposit").Fallback("Quick Deposit").Value;
            string quickTip = TextManager.Get("xe.tip.quickdeposit").Value;
            footerQuickDepositBtn = XeUiKit.SquareIconButton(
                footerActions.RectTransform,
                footerBtnSz,
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.QuickDeposit),
                $"{quickName}\n{quickTip}",
                () => XeCommandBus.RequestQuickDeposit(terminalId, Character.Controlled),
                out _,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.76f,
                anchor: Anchor.CenterRight);
        }

        private void BuildDefaultPresetPopover(GUIFrame rootFrame)
        {
            var cycle = Barotrauma.Items.Components.XeTerminalComponent.DefaultFilterCycle;
            float scale = Math.Max(0.75f, GUI.Scale);
            int popW = (int)MathF.Round(205f * scale);
            int rowH = (int)MathF.Round(24f * scale);
            int headerH = (int)MathF.Round(24f * scale);
            int popH = Math.Min(rootFrame.Rect.Height > 120 ? rootFrame.Rect.Height - 24 : 360, headerH + cycle.Length * (rowH + 2) + 14);

            defaultPresetPopover = new GUIFrame(new RectTransform(new Point(popW, popH), rootFrame.RectTransform, Anchor.TopLeft, isFixedSize: true), "GUIFrame")
            {
                Visible = false,
                IgnoreLayoutGroups = true,
                CanBeFocused = true
            };

            var inner = new GUIFrame(new RectTransform(new Vector2(0.96f, 0.96f), defaultPresetPopover.RectTransform, Anchor.Center), style: null)
            {
                Color = XeUiPalette.WithAlpha(XeUiPalette.ChartBg, 248),
                OutlineColor = XeUiPalette.WithAlpha(XeUiPalette.PrimaryBtnPressed, 175),
                CanBeFocused = true
            };

            var col = new GUILayoutGroup(new RectTransform(new Vector2(0.94f, 0.96f), inner.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = false,
                AbsoluteSpacing = 2
            };

            new GUITextBlock(
                new RectTransform(new Point((int)(popW * 0.88f), headerH), col.RectTransform, isFixedSize: true),
                TextManager.Get("xe.ui.defaultpreset.title").Fallback("Default Open View"),
                XeRuleIconHelper.CyanActive,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                Padding = new Vector4(4, 0, 0, 0),
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            for (int i = 0; i < cycle.Length; i++)
            {
                string key = cycle[i];
                var (label, sprite, tint) = ResolveDefaultPresetVisual(key);
                var rowBtn = XeUiKit.Init(XeUiKit.CreateButton(
                    new RectTransform(new Point((int)(popW * 0.90f), rowH), col.RectTransform, isFixedSize: true),
                    string.Empty,
                    style: null), _w =>
                {
                    _w.Color = Color.Transparent;
                    _w.HoverColor = XeUiPalette.WithAlpha(XeUiPalette.TextSage, 45);
                    _w.SelectedColor = XeUiPalette.WithAlpha(XeUiPalette.AccentTealBright, 40);
                    _w.PressedColor = XeUiPalette.WithAlpha(XeUiPalette.TextSage, 75);
                    _w.OutlineColor = Color.Transparent;
                    _w.OnClicked = (_, _) =>
                    {
                        ApplyDefaultOpenPreset(key);
                        return true;
                    };
                });

                var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.88f), rowBtn.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.04f,
                    CanBeFocused = false
                };

                new GUIImage(new RectTransform(new Vector2(0.92f, 0.92f), rowLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), sprite, scaleToFit: true)
                {
                    Color = tint,
                    CanBeFocused = false
                };

                new GUITextBlock(new RectTransform(new Vector2(0.68f, 1f), rowLayout.RectTransform), label, GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    Padding = Vector4.Zero,
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };

                var check = XeUiKit.Init(XeUiKit.CreateTickBox(new RectTransform(new Vector2(0.56f, 0.56f), rowLayout.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight), string.Empty, GUIStyle.SmallFont, "IndicatorLightGreen"), _w =>
                {
                    _w.Selected = true;
                    _w.Visible = false;
                });
                XeUiKit.MakeReadOnlyLamp(check);

                defaultPresetRows.Add((key, rowBtn, check));
            }
        }

        private static (string Label, Sprite? Sprite, Color Tint) ResolveDefaultPresetVisual(string normKey)
        {
            return normKey switch
            {
                "" => (
                    TextManager.Get("xe.ui.defaultpreset.opt.auto").Fallback("Remember Last").Value,
                    XeRuleIconHelper.GetRecentlyUsedIconSprite(),
                    XeRuleIconHelper.VanillaFramedIconNormal),
                "all" => (
                    TextManager.Get("MapEntityCategory.All").Fallback("All").Value,
                    XeRuleIconHelper.GetCategoryStyleSprite("All"),
                    XeRuleIconHelper.CyanActive),
                "whitelist" => (
                    TextManager.Get("xe.ui.whitelist.btn").Fallback("Whitelist").Value,
                    XeRuleIconHelper.GetStarIconSprite(),
                    XeRuleIconHelper.GoldActive),
                _ => (
                    TextManager.Get("MapEntityCategory." + normKey).Fallback(normKey).Value,
                    XeRuleIconHelper.GetCategoryStyleSprite(normKey) ?? XeRuleIconHelper.GetMiscFallbackSprite(),
                    XeRuleIconHelper.CyanActive)
            };
        }

        private void ToggleDefaultPresetPopover()
        {
            if (defaultPresetPopover == null) { return; }
            if (defaultPresetPopover.Visible)
            {
                CloseDefaultPresetPopover();
                return;
            }
            if (defaultPresetButton == null || terminalRootFrame == null) { return; }

            UpdateFilterPresetButtons();

            Rectangle rootRect = terminalRootFrame.Rect;
            Rectangle btnRect = defaultPresetButton.Rect;
            int popW = defaultPresetPopover.RectTransform.NonScaledSize.X;
            int popH = defaultPresetPopover.RectTransform.NonScaledSize.Y;

            int relX = btnRect.Right - rootRect.X - popW;
            int relY = btnRect.Bottom - rootRect.Y + 4;
            int maxX = Math.Max(8, rootRect.Width - popW - 8);
            int maxY = Math.Max(8, rootRect.Height - popH - 8);
            relX = Math.Clamp(relX, 8, maxX);
            relY = Math.Clamp(relY, 8, maxY);

            defaultPresetPopover.RectTransform.AbsoluteOffset = new Point(relX, relY);
            defaultPresetPopover.Visible = true;
            defaultPresetPopover.RectTransform.SetAsLastChild();
            presetPopoverJustOpened = true;
            XeUiKit.FlushLayout(defaultPresetPopover, commitVisible: true);
        }

        private void CloseDefaultPresetPopover()
        {
            if (defaultPresetPopover != null)
            {
                defaultPresetPopover.Visible = false;
            }
            presetPopoverJustOpened = false;
        }

        private void ApplyDefaultOpenPreset(string nextKey)
        {
            string norm = Barotrauma.Items.Components.XeTerminalComponent.NormalizeDefaultOpenFilter(nextKey);
            string pinned = XenoEnergistics.Net.XeReadView.Current.TryGetTerminalPreset(terminalId, out _, out string p)
                ? p
                : string.Empty;
            XeCommandBus.RequestUpdateTerminalPreset(terminalId, norm, pinned, Character.Controlled);
            UpdateFilterPresetButtons();
            CloseDefaultPresetPopover();
        }

        private void SwitchTab(TerminalTab tab)
        {
            SyncAccessPanelTabVisibility();
            if (IsAccessPanelTerminal())
            {
                tab = TerminalTab.Storage;
            }
            searchBox?.Deselect();
            CloseDefaultPresetPopover();
            viewModel.ActiveTab = tab;
            lastRenderedTab = tab;
            XeUiKit.SetIconLabelButtonColors(storageTabButton, storageTabIcon, storageTabLabel, tab == TerminalTab.Storage, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaIconNormal);
            XeUiKit.SetIconLabelButtonColors(craftingTabButton, craftingTabIcon, craftingTabLabel, tab == TerminalTab.Crafting, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaIconNormal);
            XeUiKit.SetIconLabelButtonColors(networkTabButton, networkTabIcon, networkTabLabel, tab == TerminalTab.Network, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaIconNormal);
            XeUiKit.SetIconLabelButtonColors(powerCoreTabButton, powerCoreTabIcon, powerCoreTabLabel, tab == TerminalTab.PowerCore, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaIconNormal);
            if (storageTabRoot != null) storageTabRoot.Visible = tab == TerminalTab.Storage;
            if (craftingTabRoot != null) craftingTabRoot.Visible = tab == TerminalTab.Crafting;
            if (networkTabRoot != null) networkTabRoot.Visible = tab == TerminalTab.Network;
            if (powerCoreTabRoot != null) powerCoreTabRoot.Visible = tab == TerminalTab.PowerCore;

            bool showStorageFooter = tab == TerminalTab.Storage;
            if (footerSortBtn != null) footerSortBtn.Visible = showStorageFooter;
            if (footerDepositHeldBtn != null) footerDepositHeldBtn.Visible = showStorageFooter;
            if (footerQuickDepositBtn != null) footerQuickDepositBtn.Visible = showStorageFooter;

            if (tab == TerminalTab.Storage)
            {
                // Storage grid is already built and stays live in memory
            }
            else if (tab == TerminalTab.Crafting)
            {
                XeDragDropBridge.Clear();
                craftingTab.OnTabActivated();
            }
            else if (tab == TerminalTab.Network)
            {
                XeDragDropBridge.Clear();
                networkManagerTab.OnTabActivated();
            }
            else if (tab == TerminalTab.PowerCore)
            {
                XeDragDropBridge.Clear();
                powerCoreTab.OnTabActivated();
            }

            bool footerChanged = UpdateFooterChrome(flush: false);
            if (footerChanged && rootLayout != null)
            {
                XeUiKit.FlushLayout(rootLayout, commitVisible: true);
            }
            else
            {
                GUIComponent? activeRoot = tab switch
                {
                    TerminalTab.Storage => storageTabRoot,
                    TerminalTab.Crafting => craftingTabRoot,
                    TerminalTab.Network => networkTabRoot,
                    TerminalTab.PowerCore => powerCoreTabRoot,
                    _ => null
                };
                XeUiKit.FlushLayout(activeRoot, commitVisible: true);
            }

            if (showStorageFooter)
            {
                XeUiKit.CommitVisibleNow(footerSortBtn);
                XeUiKit.CommitVisibleNow(footerDepositHeldBtn);
                XeUiKit.CommitVisibleNow(footerQuickDepositBtn);
            }

            RefreshFeedbackBanner();
        }

        private void UpdateSortAndViewButtons()
        {
            if (sortButton != null)
            {
                string modeLabel = GetSortButtonText();
                string modeTip = TextManager.Get("xe.tip.sortmode").Value;
                sortButton.ToolTip = $"{modeLabel}\n{modeTip}";
                if (sortButtonIcon != null)
                {
                    sortButtonIcon.Sprite = viewModel.SortMode == TerminalSortMode.CountDesc
                        ? XeRuleIconHelper.GetUiIconSprite(XeUiIcon.SortCount)
                        : XeRuleIconHelper.GetSortNameIconSprite();
                    sortButtonIcon.Color = XeRuleIconHelper.VanillaFramedIconNormal;
                }
            }
            if (viewModeButton != null)
            {
                string viewLabel = GetViewModeText();
                string viewTip = TextManager.Get("xe.tip.viewmode").Value;
                viewModeButton.ToolTip = $"{viewLabel}\n{viewTip}";
                if (viewModeButtonIcon != null)
                {
                    viewModeButtonIcon.Sprite = viewModel.ViewMode == TerminalViewMode.Grid
                        ? XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ViewGrid)
                        : XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ViewList);
                    viewModeButtonIcon.Color = XeRuleIconHelper.VanillaFramedIconNormal;
                }
            }
        }

        private void UpdateFreezeLayoutButton()
        {
            bool locked = viewModel.IsLayoutFrozen;
            if (freezeLayoutButton != null)
            {
                freezeLayoutButton.Selected = locked;
                string stateLabel = locked
                    ? TextManager.Get("xe.ui.freezelayout.state.locked").Fallback("Order Lock: Locked").Value
                    : TextManager.Get("xe.ui.freezelayout.state.unlocked").Fallback("Order Lock: Unlocked").Value;
                freezeLayoutButton.ToolTip = $"{stateLabel}\n{TextManager.Get("xe.ui.freezelayout.tip").Value}";
            }
            if (freezeLayoutIcon != null)
            {
                freezeLayoutIcon.Sprite = XeRuleIconHelper.GetLockIconSprite(locked);
                freezeLayoutIcon.Color = locked ? XeRuleIconHelper.GoldActive : XeRuleIconHelper.VanillaFramedIconNormal;
            }
        }

        private void UpdateFilterPresetButtons()
        {
            for (int i = 0; i < categoryButtons.Count; i++)
            {
                var b = categoryButtons[i];
                MapEntityCategory? bCat = b.UserData is MapEntityCategory c2 ? c2 : null;
                b.Selected = !viewModel.WhitelistOnlyFilter && bCat == viewModel.CategoryFilter;
            }
            if (whitelistFilterButton != null)
            {
                whitelistFilterButton.Selected = viewModel.WhitelistOnlyFilter;
            }
            if (whitelistIcon != null)
            {
                whitelistIcon.Color = viewModel.WhitelistOnlyFilter
                    ? XeRuleIconHelper.GoldActive
                    : XeRuleIconHelper.VanillaIconNormal;
            }

            string rawPreset = (Entity.FindEntityByID(terminalId) as Item)?.GetComponent<Barotrauma.Items.Components.XeTerminalComponent>()?.DefaultOpenFilter ?? string.Empty;
            string norm = Barotrauma.Items.Components.XeTerminalComponent.NormalizeDefaultOpenFilter(rawPreset);
            if (defaultPresetButton != null)
            {
                string label = norm switch
                {
                    "" => TextManager.Get("xe.ui.defaultpreset.auto").Fallback("Open: Auto").Value,
                    "all" => TextManager.Get("xe.ui.defaultpreset.all").Fallback("Open: All").Value,
                    "whitelist" => TextManager.Get("xe.ui.defaultpreset.whitelist").Fallback("Open: List").Value,
                    _ => TextManager.GetWithVariable("xe.ui.defaultpreset.cat", "%1", TextManager.Get("MapEntityCategory." + norm).Fallback(norm)).Fallback("Open: " + norm).Value
                };
                defaultPresetButton.ToolTip = $"{label}\n{TextManager.Get("xe.ui.defaultpreset.tip").Value}";
                defaultPresetButton.Selected = norm.Length > 0;
            }
            if (defaultPresetIcon != null)
            {
                var (_, sprite, tint) = ResolveDefaultPresetVisual(norm);
                defaultPresetIcon.Sprite = sprite;
                defaultPresetIcon.Color = tint;
            }
            if (defaultPresetPinBadge != null)
            {
                defaultPresetPinBadge.Visible = norm.Length > 0;
            }
            for (int i = 0; i < defaultPresetRows.Count; i++)
            {
                var row = defaultPresetRows[i];
                bool isActive = string.Equals(row.Key, norm, StringComparison.OrdinalIgnoreCase);
                row.Btn.Selected = isActive;
                row.Check.Visible = isActive;
            }
        }

        private bool OnCategoryClicked(GUIButton button, object userData)
        {
            searchBox?.Deselect();
            MapEntityCategory? chosen = userData is MapEntityCategory c ? c : null;
            if (chosen.HasValue && viewModel.CategoryFilter == chosen && !viewModel.WhitelistOnlyFilter)
            {
                chosen = null;
            }
            viewModel.WhitelistOnlyFilter = false;
            viewModel.CategoryFilter = chosen;

            UpdateFilterPresetButtons();

            storageGridView.ResetScroll();
            filterDirty = true;
            return true;
        }

        public void Refresh(bool force = false)
        {
            if (searchBox != null && searchBox.Selected && PlayerInput.KeyHit(Microsoft.Xna.Framework.Input.Keys.Escape))
            {
                searchBox.Deselect();
            }

            viewModel.ClearExpiredFeedback();

            if (defaultPresetPopover != null && defaultPresetPopover.Visible)
            {
                if (presetPopoverJustOpened)
                {
                    presetPopoverJustOpened = false;
                }
                else if (PlayerInput.PrimaryMouseButtonClicked())
                {
                    Vector2 mouse = PlayerInput.MousePosition;
                    bool inPop = defaultPresetPopover.Rect.Contains(mouse);
                    bool inBtn = defaultPresetButton != null && defaultPresetButton.Rect.Contains(mouse);
                    if (!inPop && !inBtn)
                    {
                        CloseDefaultPresetPopover();
                    }
                }
            }

            // Lightweight background automation HUD poll so Storage tab sees craftable recipes, pinned active jobs & badge count
            if (viewModel.ActiveTab == TerminalTab.Storage && Timing.TotalTime >= nextStorageAutomationPollTime)
            {
                if (Authority.IsServerAuthority && XeServices.Automation != null)
                {
                    nextStorageAutomationPollTime = Timing.TotalTime + 0.65;
                    viewModel.ApplyAutomationHud(XeServices.Automation.BuildAutomationState(terminalId));
                }
                else
                {
                    nextStorageAutomationPollTime = Timing.TotalTime + (viewModel.ActiveJobCount > 0 ? 1.0 : 2.5);
                    XeCommandBus.RequestAutomationState(terminalId, forceFull: false);
                }
            }

            XeDragDropBridge.SetTerminalOpen(terminalId);

            if (force || lastHudVersion != viewModel.AutomationHudVersion)
            {
                lastHudVersion = viewModel.AutomationHudVersion;
                if (craftingTabLabel != null)
                {
                    string baseTitle = TextManager.Get("xe.tab.crafting").Fallback("Crafting").Value;
                    craftingTabLabel.Text = viewModel.ActiveJobCount > 0
                        ? $"{baseTitle} ({viewModel.ActiveJobCount})"
                        : baseTitle;
                }
            }

            bool debugNow = viewModel.Header.IsDebugMode || XeDebugMode.Enabled;
            if (force || Timing.TotalTime >= nextToolbarExtrasRefreshTime)
            {
                nextToolbarExtrasRefreshTime = Timing.TotalTime + 0.4;
                RefreshToolbarExtras();
            }

            bool mismatchNow = Authority.IsClientOnly && ClientMessenger.ProtocolMismatchDetected;
            bool hasHeaderNow = viewModel.HasReceivedServerHeader;
            if (force || lastHeaderVersion != viewModel.HeaderVersion || lastDebugMode != debugNow ||
                lastProtocolMismatch != mismatchNow || lastHasServerHeader != hasHeaderNow ||
                (!hasHeaderNow && lastFeedbackVersion != viewModel.FeedbackVersion))
            {
                RefreshHeader();
                RefreshEnergyHeader();
                UpdateFilterPresetButtons();
                lastHeaderVersion = viewModel.HeaderVersion;
                lastDebugMode = debugNow;
                lastProtocolMismatch = mismatchNow;
                lastHasServerHeader = hasHeaderNow;
            }
            else if (Timing.TotalTime >= nextEnergyHeaderRefreshTime)
            {
                nextEnergyHeaderRefreshTime = Timing.TotalTime + 0.35;
                RefreshEnergyHeader();
            }

            bool isFrozen = viewModel.ActiveTab == TerminalTab.Storage &&
                            (viewModel.IsLayoutFrozen || PlayerInput.IsCtrlDown()) &&
                            filteredGridItems.Count > 0;
            if (wasShiftFrozen && !isFrozen)
            {
                filterDirty = true;
            }
            wasShiftFrozen = isFrozen;

            if (force || filterDirty || lastListVersion != viewModel.Version)
            {
                viewModel.GetFilteredGridItems(filteredGridItems, freezeLayout: isFrozen && !filterDirty);
                storageGridView.SetItems(filteredGridItems);
                lastListVersion = viewModel.Version;
                filterDirty = false;
            }

            if (viewModel.ActiveTab != lastRenderedTab)
            {
                SwitchTab(IsAccessPanelTerminal() ? TerminalTab.Storage : viewModel.ActiveTab);
            }

            if (viewModel.ActiveTab == TerminalTab.Crafting)
            {
                craftingTab.RefreshIfNeeded();
            }
            else if (viewModel.ActiveTab == TerminalTab.Network)
            {
                networkManagerTab.RefreshIfNeeded();
            }
            else if (viewModel.ActiveTab == TerminalTab.PowerCore)
            {
                powerCoreTab.RefreshIfNeeded();
            }

            if (force || lastFeedbackVersion != viewModel.FeedbackVersion)
            {
                RefreshFeedbackBanner();
                lastFeedbackVersion = viewModel.FeedbackVersion;
            }
        }

        private void RefreshToolbarExtras()
        {
            if (dynamicToolbarExtras.Count == 0 || tabExtrasHost == null) { return; }
            bool changed = false;
            for (int i = 0; i < dynamicToolbarExtras.Count; i++)
            {
                var (btn, spec) = dynamicToolbarExtras[i];
                bool shouldShow = (spec.IsVisible == null || spec.IsVisible()) &&
                                  (spec.IsVisibleForTerminal == null || spec.IsVisibleForTerminal(terminalId));
                if (btn.Visible != shouldShow)
                {
                    btn.Visible = shouldShow;
                    btn.IgnoreLayoutGroups = !shouldShow;
                    changed = true;
                }
            }
            if (changed)
            {
                tabExtrasHost.Recalculate();
            }
        }

        private void RefreshHeader()
        {
            var h = viewModel.Header;
            bool debugNow = h.IsDebugMode || XeDebugMode.Enabled;
            if (titleLabel != null)
            {
                titleLabel.Text = IsAccessPanelTerminal()
                    ? TextManager.Get("entityname.xe_access_panel").Fallback("Access Panel")
                    : h.IsWireless
                        ? TextManager.Get("entityname.xe_wireless_terminal").Fallback("Wireless Terminal")
                        : TextManager.Get("entityname.xe_terminal").Fallback("Logistics Terminal");
            }
            if (statusLamp != null)
            {
                var (statusText, lampStyle, textColor) = h.Status switch
                {
                    XeNetworkStatus.Online => (TextManager.Get("xe.status.online").Fallback("Online").Value, "IndicatorLightGreen", debugNow ? GUIStyle.Blue : GUIStyle.Green),
                    XeNetworkStatus.NoPower => (TextManager.Get("xe.status.nopower").Fallback("No Power").Value, "IndicatorLightYellow", GUIStyle.Orange),
                    XeNetworkStatus.NoBandwidth => (TextManager.Get("xe.status.nobandwidth").Fallback("No Bandwidth").Value, "IndicatorLightYellow", GUIStyle.Orange),
                    XeNetworkStatus.OutOfRange => (TextManager.Get("xe.status.outofrange").Fallback("No Signal").Value, "IndicatorLightYellow", GUIStyle.Orange),
                    _ => (TextManager.Get("xe.status.offline").Fallback("Offline").Value, "IndicatorLightRed", GUIStyle.Red)
                };
                string lampTip = string.Empty;
                if (Authority.IsClientOnly && ClientMessenger.ProtocolMismatchDetected)
                {
                    statusText = TextManager.Get("xe.status.versionmismatch").Fallback("Version Mismatch").Value;
                    lampStyle = "IndicatorLightRed";
                    textColor = GUIStyle.Red;
                    lampTip = TextManager.Get("xe.result.protocolmismatch").Fallback("XE protocol mismatch between client and server; update both").Value;
                }
                else if (Authority.IsClientOnly && !viewModel.HasReceivedServerHeader)
                {
                    bool rejected = viewModel.FeedbackIsError && !string.IsNullOrEmpty(viewModel.FeedbackText);
                    statusText = TextManager.Get(rejected ? "xe.status.offline" : "xe.status.connecting").Fallback(rejected ? "Offline" : "Connecting...").Value;
                    lampStyle = rejected ? "IndicatorLightRed" : "IndicatorLightYellow";
                    textColor = rejected ? GUIStyle.Red : GUIStyle.Orange;
                    lampTip = rejected ? viewModel.FeedbackText : TextManager.Get("xe.status.connecting.tip").Fallback("Waiting for server terminal snapshot...").Value;
                }
                else if (h.IsEmergencyColdStart)
                {
                    statusText = TextManager.Get("xe.status.emergencycoldstart").Fallback("Cold-Start").Value;
                    lampStyle = "IndicatorLightYellow";
                    textColor = GUIStyle.Orange;
                    lampTip = TextManager.Get("xe.status.emergencycoldstart.tip").Fallback("Blackout Cold-Start: survival extraction only.").Value;
                }
                if (statusLampHoverHost != null) { statusLampHoverHost.ToolTip = lampTip; }
                XeUiKit.ApplyLampStyle(statusLamp, lampStyle, true);
                statusLamp.Text = statusText;
                statusLamp.TextBlock.OverrideTextColor(textColor);
            }
            if (wirelessTagLabel != null)
            {
                wirelessTagLabel.Visible = h.IsWireless;
            }
            if (debugTagLabel != null)
            {
                debugTagLabel.Visible = debugNow;
            }

            if (cabinetLabel != null)
            {
                string cabFmt = TextManager.Get("xe.ui.cabinets").Fallback("Cabinets").Value;
                if (h.MountedCellCount > 0)
                {
                    string cellFmt = TextManager.Get("xe.ui.cells").Fallback("Cells").Value;
                    cabinetLabel.SetRichText(XeUiPalette.JoinMetrics(
                        XeUiPalette.FormatMetric(cabFmt, h.LinkedCabinetCount.ToString(), "#f0e7be"),
                        XeUiPalette.FormatMetric(cellFmt, h.MountedCellCount.ToString(), "#f0e7be")));
                }
                else
                {
                    cabinetLabel.SetRichText(XeUiPalette.FormatMetric(cabFmt, h.LinkedCabinetCount.ToString(), "#f0e7be"));
                }
            }

            if (bandwidthLabel != null)
            {
                string bwFmt = TextManager.Get("xe.ui.bandwidth").Fallback("BW").Value;
                if (debugNow)
                {
                    string infText = TextManager.Get("xe.ui.unlimited").Fallback("INF").Value;
                    bandwidthLabel.Text = $"{bwFmt}: {h.BandwidthUsed}/{infText}";
                    bandwidthLabel.TextColor = Color.Cyan;
                }
                else
                {
                    bandwidthLabel.Text = $"{bwFmt}: {h.BandwidthUsed}/{h.BandwidthMax}";
                    bandwidthLabel.TextColor = h.BandwidthUsed > h.BandwidthMax ? GUIStyle.Red : GUIStyle.TextColorNormal;
                }
            }

            string slotFmt = TextManager.Get("xe.ui.slots").Fallback("Slots").Value;
            string byteFmt = TextManager.Get("xe.ui.bytes").Fallback("Bytes").Value;
            string usedB = XeGridLayoutMath.FormatCompactCount(h.UsedBytes);
            string totalB = XeGridLayoutMath.FormatCompactCount(h.TotalBytes);

            float slotRatio = h.TotalSlots > 0 ? (float)h.UsedSlots / h.TotalSlots : 0f;
            float byteRatio = h.TotalBytes > 0 ? (float)h.UsedBytes / h.TotalBytes : 0f;
            float primaryRatio = h.TotalSlots > 0 ? MathHelper.Clamp(slotRatio, 0f, 1f) : MathHelper.Clamp(byteRatio, 0f, 1f);
            float warnRatio = Math.Max(h.TotalSlots > 0 ? slotRatio : 0f, h.TotalBytes > 0 ? byteRatio : 0f);

            if (slotsLabel != null)
            {
                slotsLabel.Text = h.TotalSlots > 0 && h.TotalBytes > 0
                    ? TextManager.Get("xe.ui.storagecap").Fallback("Storage").Value
                    : (h.TotalSlots > 0 || h.TotalBytes == 0 ? slotFmt : byteFmt);
            }

            if (slotsBar != null)
            {
                slotsBar.BarSize = primaryRatio;
                slotsBar.Color = warnRatio >= 0.95f ? GUIStyle.Red : (warnRatio >= 0.8f ? GUIStyle.Orange : GUIStyle.Green);
                slotsBar.ToolTip = h.TotalSlots > 0 && h.TotalBytes > 0
                    ? RichString.Rich(XeUiPalette.JoinMetrics(
                        XeUiPalette.FormatMetric(slotFmt, $"{h.UsedSlots}/{h.TotalSlots}"),
                        XeUiPalette.FormatMetric(byteFmt, $"{usedB}/{totalB}")))
                    : (h.TotalBytes > 0 ? $"{byteFmt}: {usedB}/{totalB}" : $"{slotFmt}: {h.UsedSlots}/{h.TotalSlots}");
            }

            if (slotsBarLabel != null)
            {
                if (h.TotalSlots > 0 && h.TotalBytes > 0)
                {
                    slotsBarLabel.SetRichText(XeUiPalette.JoinMetrics(
                        $"‖color:#ebf4f6‖{h.UsedSlots}/{h.TotalSlots}‖color:end‖",
                        $"‖color:#d8eaef‖{usedB}/{totalB}‖color:end‖"));
                }
                else if (h.TotalBytes > 0)
                {
                    slotsBarLabel.Text = $"{usedB}/{totalB} ({byteRatio * 100f:0}%)";
                }
                else
                {
                    slotsBarLabel.Text = h.TotalSlots > 0 ? $"{h.UsedSlots}/{h.TotalSlots} ({slotRatio * 100f:0}%)" : "0/0";
                }
            }
        }

        internal static Submarine? ResolveTerminalSubmarine(ushort terminalId)
        {
            CharacterTeamType team = Character.Controlled?.TeamID ?? CharacterTeamType.None;
            return XeGridAnchor.ResolveForTerminal(terminalId, team).ControllerSubmarine;
        }

        private void RefreshEnergyHeader()
        {
            int subId = ResolveTerminalSubmarine(terminalId)?.ID ?? 0;
            var pool = XeEnergyPoolService.GetSnapshot(subId);
            var wp = XeWirelessPowerGridService.GetSnapshot(subId);

            float ratio = pool.CapacityWMin > 0.01f ? Math.Clamp(pool.ChargeRatio, 0f, 1f) : 0f;
            float reserveRatio = Math.Clamp(pool.ReserveRatio, 0f, 0.80f);
            float flowW = XePowerTelemetry.ResolveFlowForDisplay(in pool);
            float idleBand = XePowerTelemetry.FlowIdleDeadbandWatts;
            bool lowWarn = pool.CapacityWMin > 0.01f && ratio < Math.Max(0.16f, reserveRatio);
            bool midWarn = pool.CapacityWMin > 0.01f && !lowWarn && ratio < 0.35f;

            bool hasPool = pool.CapacityWMin > 0.01f;
            float storedKj = pool.StoredWMin * 0.06f;
            float capKj = pool.CapacityWMin * 0.06f;
            string rateText;
            if (hasPool)
            {
                if (flowW >= idleBand)
                {
                    string absKw = $"{flowW:0}";
                    rateText = TextManager.GetWithVariable("xe.header.energycharge", "%1", absKw)
                        .Fallback($"Chg {absKw}kW").Value;
                }
                else if (flowW <= -idleBand)
                {
                    string absKw = $"{-flowW:0}";
                    rateText = TextManager.GetWithVariable("xe.header.energydrain", "%1", absKw)
                        .Fallback($"Disch {absKw}kW").Value;
                }
                else
                {
                    rateText = TextManager.Get("xe.header.energyidle").Fallback("Energy").Value;
                }
            }
            else
            {
                rateText = TextManager.Get("xe.header.energyidle").Fallback("Energy").Value;
            }

            if (energyLabel != null)
            {
                if (hasPool)
                {
                    energyLabel.Text = rateText;
                    if (Math.Abs(flowW) >= idleBand)
                    {
                        energyLabel.TextColor = lowWarn
                            ? GUIStyle.Red
                            : (flowW <= -idleBand ? GUIStyle.Orange : GUIStyle.Green);
                    }
                    else
                    {
                        energyLabel.TextColor = lowWarn
                            ? GUIStyle.Red
                            : (midWarn ? GUIStyle.Orange : GUIStyle.TextColorBright);
                    }
                }
                else
                {
                    energyLabel.Text = rateText;
                    energyLabel.TextColor = wp.IsShedding ? GUIStyle.Red : GUIStyle.TextColorDim;
                }
            }

            if (energyBar != null)
            {
                energyBar.BarSize = ratio;
                energyBar.Color = lowWarn
                    ? GUIStyle.Red
                    : (midWarn ? GUIStyle.Orange : GUIStyle.ColorInventoryFull);
                if (hasPool)
                {
                    string rateTip = Math.Abs(flowW) >= idleBand
                        ? rateText
                        : TextManager.GetWithVariable("xe.header.energyflow", "%1", "0").Fallback("Net 0kW").Value;
                    energyBar.ToolTip = TextManager.GetWithVariables(
                        "xe.header.energytip",
                        ("%1", $"{storedKj:0}"),
                        ("%2", $"{capKj:0}"),
                        ("%3", $"{ratio * 100f:0}"),
                        ("%4", rateTip))
                        .Fallback($"Stored: {storedKj:0} / {capKj:0} kJ ({ratio * 100f:0}%)\nNet Rate: {rateTip}").Value;
                }
                else
                {
                    energyBar.ToolTip = TextManager.Get("xe.header.energyempty").Fallback("Energy: No Cells").Value;
                }
            }

            if (energyBarLabel != null)
            {
                energyBarLabel.Text = hasPool
                    ? $"{storedKj:0}/{capKj:0} kJ ({ratio * 100f:0}%)"
                    : TextManager.Get("xe.header.nocells").Fallback("No Cells").Value;
                energyBarLabel.TextColor = hasPool ? Color.White : (wp.IsShedding ? GUIStyle.Red : GUIStyle.TextColorDim);
            }

            if (powerCoreTabButton != null && powerCoreTabLabel != null)
            {
                string baseTitle = TextManager.Get("xe.tab.powercore").Fallback("Power & Core").Value;
                powerCoreTabLabel.Text = baseTitle;
                bool wasShed = string.Equals(powerCoreTabButton.UserData as string, "shed", StringComparison.Ordinal);
                if (wp.IsShedding != wasShed)
                {
                    powerCoreTabButton.UserData = wp.IsShedding ? "shed" : "norm";
                    Color fg = wp.IsShedding
                        ? GUIStyle.Red
                        : (viewModel.ActiveTab == TerminalTab.PowerCore ? XeRuleIconHelper.CyanActive : XeRuleIconHelper.VanillaIconNormal);
                    powerCoreTabLabel.OverrideTextColor(fg);
                    if (powerCoreTabIcon != null) { powerCoreTabIcon.Color = fg; }
                }
            }
        }

        private bool ShouldShowFeedbackBanner()
        {
            if (string.IsNullOrEmpty(viewModel.FeedbackText)) { return false; }
            if (!viewModel.FeedbackIsError &&
                viewModel.ActiveTab == TerminalTab.Crafting &&
                string.Equals(viewModel.FeedbackMessageKey, "xe.msg.craftqueued", StringComparison.Ordinal))
            {
                return false;
            }
            return true;
        }

        private int lastToastFeedbackVersion = -1;

        private void RefreshFeedbackBanner()
        {
            if (feedbackBanner != null)
            {
                // Keep static storage footer clean; route transient feedback to the non-shifting floating toast card.
                feedbackBanner.Text = string.Empty;
            }

            if (ShouldShowFeedbackBanner() && lastToastFeedbackVersion != viewModel.FeedbackVersion)
            {
                lastToastFeedbackVersion = viewModel.FeedbackVersion;
                if (viewModel.FeedbackIsError || !XeToastOverlay.ShouldSuppressServerOkEcho)
                {
                    XeToastOverlay.Show(
                        viewModel.FeedbackText,
                        viewModel.FeedbackIsError ? XeToastTone.Error : XeToastTone.Ok);
                }
            }
            else if (!ShouldShowFeedbackBanner())
            {
                lastToastFeedbackVersion = viewModel.FeedbackVersion;
            }

            UpdateFooterChrome();
        }

        private bool UpdateFooterChrome(bool flush = true)
        {
            if (footerFrame == null || bodyHost == null) { return false; }
            // Never resize bodyHost on transient feedback messages — prevents UI jump/deformation.
            // Keep nominal RelativeSize sums <= 1.0f (accounting for outer RelativeSpacing = 0.01f)
            // so GUILayoutGroup.Stretch never drifts across repeated tab toggles.
            bool showFooter = viewModel.ActiveTab == TerminalTab.Storage;
            bool changed = footerFrame.Visible != showFooter || footerFrame.IgnoreLayoutGroups == showFooter;
            footerFrame.Visible = showFooter;
            footerFrame.IgnoreLayoutGroups = !showFooter;
            if (showFooter)
            {
                XeUiKit.NormalizeStretchWeights(
                    rootLayout,
                    0.97f,
                    (rootLayout?.GetChild(0), 0.105f),
                    (rootLayout?.GetChild(1), 0.046f),
                    (bodyHost, 0.751f),
                    (footerFrame, 0.068f));
            }
            else
            {
                footerFrame.RectTransform.RelativeSize = new Vector2(1f, 0.068f);
                XeUiKit.NormalizeStretchWeights(
                    rootLayout,
                    0.98f,
                    (rootLayout?.GetChild(0), 0.105f),
                    (rootLayout?.GetChild(1), 0.046f),
                    (bodyHost, 0.829f));
            }
            if (flush && changed && rootLayout != null)
            {
                XeUiKit.FlushLayout(rootLayout, commitVisible: true);
            }
            return changed;
        }

        private string GetViewModeText()
        {
            return viewModel.ViewMode == TerminalViewMode.Grid
                ? TextManager.Get("xe.ui.view.grid").Fallback("Grid").Value
                : TextManager.Get("xe.ui.view.list").Fallback("List").Value;
        }

        private string GetSortButtonText()
        {
            return viewModel.SortMode == TerminalSortMode.CountDesc
                ? TextManager.Get("xe.ui.sort.count").Fallback("Sort: Count").Value
                : TextManager.Get("xe.ui.sort.name").Fallback("Sort: Name").Value;
        }
    }
}
#endif
