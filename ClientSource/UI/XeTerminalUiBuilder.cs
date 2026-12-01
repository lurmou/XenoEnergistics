#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using XenoEnergistics.Power;
using XenoEnergistics.Protocol;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace XenoEnergistics.UI
{
    internal static class XeUiChromeHelper
    {
        public static void ClearContentPreservingDragHandle(GUIFrame rootFrame)
        {
            if (rootFrame?.RectTransform == null) { return; }

            var toDetach = new List<RectTransform>();
            foreach (var child in rootFrame.RectTransform.Children)
            {
                if (child?.GUIComponent is GUIDragHandle)
                {
                    continue;
                }
                if (child != null)
                {
                    toDetach.Add(child);
                }
            }

            for (int i = 0; i < toDetach.Count; i++)
            {
                toDetach[i].Parent = null;
            }
        }
    }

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
        private readonly List<XeTerminalGridItem> filteredGridItems = new List<XeTerminalGridItem>();
        private readonly List<GUIButton> categoryButtons = new List<GUIButton>();
        private readonly XeStorageGridView storageGridView;
        private readonly XeCraftingTab craftingTab;
        private readonly XeNetworkManagerTab networkManagerTab;
        private readonly XePowerCoreTab powerCoreTab;

        private GUITextBlock? titleLabel;
        private GUITextBlock? statusLabel;
        private GUITextBlock? cabinetLabel;
        private GUITextBlock? bandwidthLabel;
        private GUITextBlock? slotsLabel;
        private GUIProgressBar? slotsBar;
        private GUITextBlock? energyLabel;
        private GUICustomComponent? energyBarCanvas;

        private GUIButton? storageTabButton;
        private GUIButton? craftingTabButton;
        private GUIButton? networkTabButton;
        private GUIButton? powerCoreTabButton;
        private GUIFrame? storageTabRoot;
        private GUIFrame? craftingTabRoot;
        private GUIFrame? networkTabRoot;
        private GUIFrame? powerCoreTabRoot;

        private GUITextBox? searchBox;
        private GUIButton? contentFilterButton;
        private GUIButton? viewModeButton;
        private GUIButton? statusFilterButton;
        private GUIButton? sortButton;
        private GUIButton? freezeLayoutButton;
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
        private bool wasShiftFrozen;
        private bool lastDebugMode;
        private bool filterDirty = true;

        public XeTerminalUiBuilder(ushort terminalId, TerminalViewModel? viewModel = null)
        {
            this.terminalId = terminalId;
            this.viewModel = viewModel ?? TerminalViewModel.Instance;
            storageGridView = new XeStorageGridView(terminalId, this.viewModel);
            craftingTab = new XeCraftingTab(terminalId, this.viewModel);
            networkManagerTab = new XeNetworkManagerTab(terminalId);
            powerCoreTab = new XePowerCoreTab(terminalId);
            storageGridView.OnRequestCraftItem = OpenCraftForItem;
        }

        public void Build(GUIFrame rootFrame, ItemContainer? depositContainer)
        {
            XeUiChromeHelper.ClearContentPreservingDragHandle(rootFrame);
            categoryButtons.Clear();
            filteredGridItems.Clear();
            lastHeaderVersion = -1;
            lastListVersion = -1;
            lastFeedbackVersion = -1;
            lastHudVersion = -1;
            nextStorageAutomationPollTime = 0;
            nextEnergyHeaderRefreshTime = 0;
            wasShiftFrozen = false;
            filterDirty = true;

            var outer = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.915f), rootFrame.RectTransform, Anchor.BottomCenter) { RelativeOffset = new Vector2(0f, 0.025f) }, isHorizontal: false, Anchor.TopCenter)
            {
                Stretch = true,
                RelativeSpacing = 0.01f
            };

            BuildHeader(outer);
            BuildTabBar(outer);
            BuildTabBody(outer);
            BuildSlimFooter(outer);

            new GUICustomComponent(new RectTransform(Vector2.One, rootFrame.RectTransform), (spriteBatch, _) =>
            {
                if (viewModel.ActiveTab == TerminalTab.Storage)
                {
                    storageGridView.DrawHoveredTooltip(spriteBatch);
                }
            })
            {
                CanBeFocused = false
            };

            SwitchTab(viewModel.ActiveTab);
            Refresh(force: true);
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
            if (targetId.IsEmpty) { return; }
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

            titleLabel = new GUITextBlock(new RectTransform(new Vector2(0.32f, 1f), topRow.RectTransform), TextManager.Get("entityname.xe_terminal").Fallback("Logistics Terminal"), null, GUIStyle.SubHeadingFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            statusLabel = new GUITextBlock(new RectTransform(new Vector2(0.24f, 1f), topRow.RectTransform), string.Empty, GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            cabinetLabel = new GUITextBlock(new RectTransform(new Vector2(0.22f, 1f), topRow.RectTransform), string.Empty, GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            bandwidthLabel = new GUITextBlock(new RectTransform(new Vector2(0.22f, 1f), topRow.RectTransform), string.Empty, GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterRight)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var slotRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.48f), headerRows.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };

            slotsLabel = new GUITextBlock(new RectTransform(new Vector2(0.24f, 1f), slotRow.RectTransform), string.Empty, GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            slotsBar = new GUIProgressBar(new RectTransform(new Vector2(0.25f, 0.72f), slotRow.RectTransform, Anchor.Center), 0f, GUIStyle.Green);

            energyLabel = new GUITextBlock(new RectTransform(new Vector2(0.26f, 1f), slotRow.RectTransform), string.Empty, Color.LightGreen, GUIStyle.SmallFont, Alignment.CenterRight)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            energyBarCanvas = new GUICustomComponent(new RectTransform(new Vector2(0.25f, 0.72f), slotRow.RectTransform, Anchor.Center), DrawHeaderEnergyBar, null)
            {
                CanBeFocused = false
            };
        }

        private void BuildTabBar(GUILayoutGroup parent)
        {
            var tabRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.055f), parent.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };

            storageTabButton = new GUIButton(new RectTransform(new Vector2(0.25f, 1f), tabRow.RectTransform), TextManager.Get("xe.tab.storage").Fallback("Storage"), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    SwitchTab(TerminalTab.Storage);
                    return true;
                }
            };
            storageTabButton.TextBlock.AutoScaleHorizontal = true;

            craftingTabButton = new GUIButton(new RectTransform(new Vector2(0.25f, 1f), tabRow.RectTransform), TextManager.Get("xe.tab.crafting").Fallback("Crafting"), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    SwitchTab(TerminalTab.Crafting);
                    return true;
                }
            };
            craftingTabButton.TextBlock.AutoScaleHorizontal = true;

            networkTabButton = new GUIButton(new RectTransform(new Vector2(0.25f, 1f), tabRow.RectTransform), TextManager.Get("xe.tab.network").Fallback("Drives & Buses"), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    SwitchTab(TerminalTab.Network);
                    return true;
                }
            };
            networkTabButton.TextBlock.AutoScaleHorizontal = true;

            powerCoreTabButton = new GUIButton(new RectTransform(new Vector2(0.25f, 1f), tabRow.RectTransform), TextManager.Get("xe.tab.powercore").Fallback("Power & Core"), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    SwitchTab(TerminalTab.PowerCore);
                    return true;
                }
            };
            powerCoreTabButton.TextBlock.AutoScaleHorizontal = true;
        }

        private void BuildTabBody(GUILayoutGroup parent)
        {
            var bodyHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.76f), parent.RectTransform), null);

            storageTabRoot = new GUIFrame(new RectTransform(Vector2.One, bodyHost.RectTransform), null);
            BuildStorageTab(storageTabRoot);

            craftingTabRoot = new GUIFrame(new RectTransform(Vector2.One, bodyHost.RectTransform), null)
            {
                Visible = false
            };
            craftingTab.Build(craftingTabRoot);

            networkTabRoot = new GUIFrame(new RectTransform(Vector2.One, bodyHost.RectTransform), null)
            {
                Visible = false
            };
            networkManagerTab.Build(networkTabRoot);

            powerCoreTabRoot = new GUIFrame(new RectTransform(Vector2.One, bodyHost.RectTransform), null)
            {
                Visible = false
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
                RelativeSpacing = 0.01f
            };

            searchBox = new GUITextBox(new RectTransform(new Vector2(0.34f, 1f), searchRow.RectTransform), viewModel.SearchQuery, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true)
            {
                OverflowClip = true,
                ToolTip = TextManager.Get("xe.ui.searchtip")
            };
            searchBox.OnTextChanged += (_, text) =>
            {
                viewModel.SearchQuery = text ?? string.Empty;
                storageGridView.ResetScroll();
                filterDirty = true;
                return true;
            };

            contentFilterButton = new GUIButton(new RectTransform(new Vector2(0.19f, 1f), searchRow.RectTransform), GetContentFilterText(), Alignment.Center, "GUIButtonSmall")
            {
                ToolTip = TextManager.Get("xe.tip.contentfilter"),
                OnClicked = (_, _) =>
                {
                    viewModel.ContentFilter = viewModel.ContentFilter switch
                    {
                        TerminalContentFilter.StoredAndCraftable => TerminalContentFilter.StoredOnly,
                        TerminalContentFilter.StoredOnly => TerminalContentFilter.CraftableOnly,
                        _ => TerminalContentFilter.StoredAndCraftable
                    };
                    if (contentFilterButton != null)
                    {
                        contentFilterButton.Text = GetContentFilterText();
                    }
                    storageGridView.ResetScroll();
                    filterDirty = true;
                    return true;
                }
            };
            contentFilterButton.TextBlock.AutoScaleHorizontal = true;

            statusFilterButton = new GUIButton(new RectTransform(new Vector2(0.15f, 1f), searchRow.RectTransform), GetStatusFilterText(), Alignment.Center, "GUIButtonSmall")
            {
                ToolTip = TextManager.Get("xe.tip.statusfilter"),
                OnClicked = (_, _) =>
                {
                    viewModel.StatusFilter = viewModel.StatusFilter switch
                    {
                        TerminalStatusFilter.All => TerminalStatusFilter.UsableOnly,
                        TerminalStatusFilter.UsableOnly => TerminalStatusFilter.DegradedOnly,
                        _ => TerminalStatusFilter.All
                    };
                    if (statusFilterButton != null)
                    {
                        statusFilterButton.Text = GetStatusFilterText();
                    }
                    storageGridView.ResetScroll();
                    filterDirty = true;
                    return true;
                }
            };
            statusFilterButton.TextBlock.AutoScaleHorizontal = true;

            sortButton = new GUIButton(new RectTransform(new Vector2(0.18f, 1f), searchRow.RectTransform), GetSortButtonText(), Alignment.Center, "GUIButtonSmall")
            {
                ToolTip = TextManager.Get("xe.tip.sortmode"),
                OnClicked = (_, _) =>
                {
                    viewModel.SortMode = viewModel.SortMode == TerminalSortMode.CountDesc
                        ? TerminalSortMode.NameAsc
                        : TerminalSortMode.CountDesc;
                    if (sortButton != null)
                    {
                        sortButton.Text = GetSortButtonText();
                    }
                    storageGridView.ResetScroll();
                    filterDirty = true;
                    return true;
                }
            };
            sortButton.TextBlock.AutoScaleHorizontal = true;

            viewModeButton = new GUIButton(new RectTransform(new Vector2(0.14f, 1f), searchRow.RectTransform), GetViewModeText(), Alignment.Center, "GUIButtonSmall")
            {
                ToolTip = TextManager.Get("xe.tip.viewmode"),
                OnClicked = (_, _) =>
                {
                    viewModel.ViewMode = viewModel.ViewMode == TerminalViewMode.Grid
                        ? TerminalViewMode.List
                        : TerminalViewMode.Grid;
                    if (viewModeButton != null)
                    {
                        viewModeButton.Text = GetViewModeText();
                    }
                    storageGridView.ResetScroll();
                    storageGridView.SetItems(filteredGridItems);
                    return true;
                }
            };
            viewModeButton.TextBlock.AutoScaleHorizontal = true;

            var catRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.48f), topBar.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.01f
            };

            var catIconsRow = new GUILayoutGroup(new RectTransform(new Vector2(0.82f, 1f), catRow.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                RelativeSpacing = 0.01f
            };

            var allBtn = new GUIButton(new RectTransform(Vector2.One, catIconsRow.RectTransform, Anchor.CenterLeft, null, null, null, ScaleBasis.BothHeight), Alignment.Center, "CategoryButton.All")
            {
                ToolTip = TextManager.Get("MapEntityCategory.All"),
                Selected = !viewModel.CategoryFilter.HasValue,
                UserData = null,
                OnClicked = OnCategoryClicked
            };
            categoryButtons.Add(allBtn);

            for (int i = 0; i < FilterCategories.Length; i++)
            {
                var cat = FilterCategories[i];
                var catBtn = new GUIButton(new RectTransform(Vector2.One, catIconsRow.RectTransform, Anchor.CenterLeft, null, null, null, ScaleBasis.BothHeight), Alignment.Center, "CategoryButton." + cat)
                {
                    ToolTip = TextManager.Get("MapEntityCategory." + cat),
                    Selected = viewModel.CategoryFilter == cat,
                    UserData = cat,
                    OnClicked = OnCategoryClicked
                };
                categoryButtons.Add(catBtn);
            }

            freezeLayoutButton = new GUIButton(new RectTransform(new Vector2(0.18f, 1f), catRow.RectTransform), GetFreezeButtonText(), Alignment.Center, "GUIButtonSmall")
            {
                Selected = viewModel.IsLayoutFrozen,
                ToolTip = TextManager.Get("xe.ui.freezelayout.tip"),
                OnClicked = (_, _) =>
                {
                    viewModel.IsLayoutFrozen = !viewModel.IsLayoutFrozen;
                    if (freezeLayoutButton != null)
                    {
                        freezeLayoutButton.Selected = viewModel.IsLayoutFrozen;
                        freezeLayoutButton.Text = GetFreezeButtonText();
                    }
                    if (!viewModel.IsLayoutFrozen)
                    {
                        filterDirty = true;
                    }
                    return true;
                }
            };
            freezeLayoutButton.TextBlock.AutoScaleHorizontal = true;

            var gridHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.855f), layout.RectTransform), null);
            storageGridView.Build(gridHost);
        }

        private void BuildSlimFooter(GUILayoutGroup parent)
        {
            var footer = new GUIFrame(new RectTransform(new Vector2(1f, 0.08f), parent.RectTransform), "InnerFrameDark")
            {
                CanBeFocused = false
            };

            var row = new GUILayoutGroup(new RectTransform(new Vector2(0.97f, 0.80f), footer.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };

            feedbackBanner = new GUITextBlock(new RectTransform(new Vector2(0.46f, 1f), row.RectTransform), string.Empty, GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            footerSortBtn = new GUIButton(new RectTransform(new Vector2(0.16f, 1f), row.RectTransform), TextManager.Get("xe.ui.sort").Fallback("Sort"), Alignment.Center, "GUIButtonSmall")
            {
                ToolTip = TextManager.Get("xe.ui.sort.tip"),
                OnClicked = (_, _) =>
                {
                    XeCommandBus.RequestSortContainers(terminalId, Character.Controlled);
                    return true;
                }
            };
            footerSortBtn.TextBlock.AutoScaleHorizontal = true;

            footerDepositHeldBtn = new GUIButton(new RectTransform(new Vector2(0.19f, 1f), row.RectTransform), TextManager.Get("xe.ui.depositheld").Fallback("Deposit Held"), Alignment.Center, "GUIButtonSmall")
            {
                ToolTip = TextManager.Get("xe.tip.depositheld"),
                OnClicked = (_, _) =>
                {
                    XeCommandBus.RequestDepositHeldItem(terminalId, Character.Controlled);
                    return true;
                }
            };
            footerDepositHeldBtn.TextBlock.AutoScaleHorizontal = true;

            footerQuickDepositBtn = new GUIButton(new RectTransform(new Vector2(0.19f, 1f), row.RectTransform), TextManager.Get("xe.ui.quickdeposit").Fallback("Quick Deposit"), Alignment.Center, "GUIButtonSmall")
            {
                ToolTip = TextManager.Get("xe.tip.quickdeposit"),
                OnClicked = (_, _) =>
                {
                    XeCommandBus.RequestQuickDeposit(terminalId, Character.Controlled);
                    return true;
                }
            };
            footerQuickDepositBtn.TextBlock.AutoScaleHorizontal = true;
        }

        private void SwitchTab(TerminalTab tab)
        {
            viewModel.ActiveTab = tab;
            if (storageTabButton != null) storageTabButton.Selected = tab == TerminalTab.Storage;
            if (craftingTabButton != null) craftingTabButton.Selected = tab == TerminalTab.Crafting;
            if (networkTabButton != null) networkTabButton.Selected = tab == TerminalTab.Network;
            if (powerCoreTabButton != null) powerCoreTabButton.Selected = tab == TerminalTab.PowerCore;
            if (storageTabRoot != null) storageTabRoot.Visible = tab == TerminalTab.Storage;
            if (craftingTabRoot != null) craftingTabRoot.Visible = tab == TerminalTab.Crafting;
            if (networkTabRoot != null) networkTabRoot.Visible = tab == TerminalTab.Network;
            if (powerCoreTabRoot != null) powerCoreTabRoot.Visible = tab == TerminalTab.PowerCore;

            bool showStorageFooter = tab != TerminalTab.PowerCore;
            if (footerSortBtn != null) footerSortBtn.Visible = showStorageFooter;
            if (footerDepositHeldBtn != null) footerDepositHeldBtn.Visible = showStorageFooter;
            if (footerQuickDepositBtn != null) footerQuickDepositBtn.Visible = showStorageFooter;

            if (tab == TerminalTab.Crafting)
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

            RefreshFeedbackBanner();
        }

        private bool OnCategoryClicked(GUIButton button, object userData)
        {
            MapEntityCategory? chosen = userData is MapEntityCategory c ? c : null;
            if (chosen.HasValue && viewModel.CategoryFilter == chosen)
            {
                chosen = null;
            }
            viewModel.CategoryFilter = chosen;

            for (int i = 0; i < categoryButtons.Count; i++)
            {
                var b = categoryButtons[i];
                MapEntityCategory? bCat = b.UserData is MapEntityCategory c2 ? c2 : null;
                b.Selected = bCat == chosen;
            }

            storageGridView.ResetScroll();
            filterDirty = true;
            return true;
        }

        public void Refresh(bool force = false)
        {
            viewModel.ClearExpiredFeedback();

            // AE2 right-click on search box clears & focuses it immediately
            if (viewModel.ActiveTab == TerminalTab.Storage &&
                searchBox != null &&
                searchBox.Rect.Contains(PlayerInput.MousePosition) &&
                PlayerInput.SecondaryMouseButtonClicked())
            {
                if (!string.IsNullOrEmpty(searchBox.Text))
                {
                    searchBox.Text = string.Empty;
                }
                viewModel.SearchQuery = string.Empty;
                storageGridView.ResetScroll();
                filterDirty = true;
                searchBox.Select();
            }

            // Lightweight background automation HUD poll so Storage tab sees craftable recipes, pinned active jobs & badge count
            if (viewModel.ActiveTab == TerminalTab.Storage && Timing.TotalTime >= nextStorageAutomationPollTime)
            {
                nextStorageAutomationPollTime = Timing.TotalTime + (Authority.IsServerAuthority ? 0.65 : 1.0);
                if (Authority.IsServerAuthority && XeServices.Automation != null)
                {
                    viewModel.ApplyAutomationHud(XeServices.Automation.BuildAutomationState(terminalId));
                }
                else
                {
                    XeCommandBus.RequestAutomationState(terminalId);
                }
            }

            XeDragDropBridge.SetTerminalOpen(terminalId);

            if (force || lastHudVersion != viewModel.AutomationHudVersion)
            {
                lastHudVersion = viewModel.AutomationHudVersion;
                if (craftingTabButton != null)
                {
                    string baseTitle = TextManager.Get("xe.tab.crafting").Fallback("Crafting").Value;
                    craftingTabButton.Text = viewModel.ActiveJobCount > 0
                        ? $"{baseTitle} ({viewModel.ActiveJobCount})"
                        : baseTitle;
                }
            }

            bool debugNow = viewModel.Header.IsDebugMode || XeDebugMode.Enabled;
            if (force || lastHeaderVersion != viewModel.HeaderVersion || lastDebugMode != debugNow)
            {
                RefreshHeader();
                RefreshEnergyHeader();
                lastHeaderVersion = viewModel.HeaderVersion;
                lastDebugMode = debugNow;
            }
            else if (Timing.TotalTime >= nextEnergyHeaderRefreshTime)
            {
                nextEnergyHeaderRefreshTime = Timing.TotalTime + 0.35;
                RefreshEnergyHeader();
            }

            bool isFrozen = viewModel.ActiveTab == TerminalTab.Storage &&
                            (viewModel.IsLayoutFrozen || PlayerInput.IsShiftDown()) &&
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

        private void RefreshHeader()
        {
            var h = viewModel.Header;
            bool debugNow = h.IsDebugMode || XeDebugMode.Enabled;
            if (titleLabel != null)
            {
                titleLabel.Text = h.IsWireless
                    ? TextManager.Get("entityname.xe_wireless_terminal").Fallback("Wireless Terminal")
                    : TextManager.Get("entityname.xe_terminal").Fallback("Logistics Terminal");
            }
            if (statusLabel != null)
            {
                var (statusText, statusColor) = h.Status switch
                {
                    XeNetworkStatus.Online => (TextManager.Get("xe.status.online").Fallback("Online").Value, debugNow ? Color.Cyan : GUIStyle.Green),
                    XeNetworkStatus.NoPower => (TextManager.Get("xe.status.nopower").Fallback("No Power").Value, GUIStyle.Orange),
                    XeNetworkStatus.NoBandwidth => (TextManager.Get("xe.status.nobandwidth").Fallback("No Bandwidth").Value, GUIStyle.Orange),
                    XeNetworkStatus.OutOfRange => (TextManager.Get("xe.status.outofrange").Fallback("No Signal").Value, GUIStyle.Orange),
                    _ => (TextManager.Get("xe.status.offline").Fallback("Offline").Value, GUIStyle.Red)
                };
                if (h.IsEmergencyColdStart)
                {
                    statusText = TextManager.Get("xe.status.emergencycoldstart").Fallback("COLD-START (Survival Only)").Value;
                    statusColor = GUIStyle.Orange;
                }
                string suffix = string.Empty;
                if (h.IsWireless)
                {
                    suffix += $" [{TextManager.Get("xe.status.wireless").Fallback("Wireless").Value}]";
                }
                if (debugNow)
                {
                    suffix += $" [{TextManager.Get("xe.status.debug").Fallback("DEBUG").Value}]";
                }
                statusLabel.Text = statusText + suffix;
                statusLabel.TextColor = statusColor;
            }

            if (cabinetLabel != null)
            {
                string cabFmt = TextManager.Get("xe.ui.cabinets").Fallback("Cabinets").Value;
                if (h.MountedCellCount > 0)
                {
                    string cellFmt = TextManager.Get("xe.ui.cells").Fallback("Cells").Value;
                    cabinetLabel.Text = $"{cabFmt}:{h.LinkedCabinetCount}  {cellFmt}:{h.MountedCellCount}";
                }
                else
                {
                    cabinetLabel.Text = $"{cabFmt}: {h.LinkedCabinetCount}";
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

            if (slotsLabel != null)
            {
                string slotFmt = TextManager.Get("xe.ui.slots").Fallback("Slots").Value;
                if (h.TotalBytes > 0)
                {
                    string byteFmt = TextManager.Get("xe.ui.bytes").Fallback("Bytes").Value;
                    string usedB = XeGridLayoutMath.FormatCompactCount(h.UsedBytes);
                    string totalB = XeGridLayoutMath.FormatCompactCount(h.TotalBytes);
                    slotsLabel.Text = h.TotalSlots > 0
                        ? $"{slotFmt}:{h.UsedSlots}/{h.TotalSlots} {byteFmt}:{usedB}/{totalB}"
                        : $"{byteFmt}: {usedB}/{totalB}";
                }
                else
                {
                    slotsLabel.Text = $"{slotFmt}: {h.UsedSlots}/{h.TotalSlots}";
                }
            }

            if (slotsBar != null)
            {
                long usedTotal = (long)h.UsedSlots + h.UsedBytes;
                long capTotal = (long)h.TotalSlots + h.TotalBytes;
                float ratio = capTotal > 0 ? MathHelper.Clamp((float)((double)usedTotal / capTotal), 0f, 1f) : 0f;
                slotsBar.BarSize = ratio;
                slotsBar.Color = ratio >= 0.95f ? GUIStyle.Red : (ratio >= 0.8f ? GUIStyle.Orange : GUIStyle.Green);
            }
        }

        private void RefreshEnergyHeader()
        {
            var termItem = Entity.FindEntityByID(terminalId) as Item;
            int subId = termItem?.Submarine?.ID ?? 0;
            var pool = XeEnergyPoolService.GetSnapshot(subId);
            var wp = XeWirelessPowerGridService.GetSnapshot(subId);

            if (energyLabel != null)
            {
                if (pool.CapacityWMin > 0.01f)
                {
                    float pct = pool.ChargeRatio * 100f;
                    float flowW = Math.Abs(pool.EmaNetFlowWatts) > 0.5f ? pool.EmaNetFlowWatts : pool.NetFlowWatts;
                    string flowStr = $"{flowW / 1000f:+0.0;-0.0;0.0}";
                    energyLabel.Text = TextManager.GetWithVariables("xe.header.energy", ("%1", $"{pct:0}"), ("%2", flowStr))
                        .Fallback($"Energy:{pct:0}% {flowStr}kW").Value;
                    energyLabel.TextColor = wp.IsShedding
                        ? GUIStyle.Red
                        : (flowW < -5f ? GUIStyle.Orange : Color.LightGreen);
                }
                else
                {
                    energyLabel.Text = TextManager.Get("xe.header.energyempty").Fallback("Energy: No Cells").Value;
                    energyLabel.TextColor = wp.IsShedding ? GUIStyle.Red : GUIStyle.TextColorDim;
                }
            }

            if (powerCoreTabButton != null)
            {
                string baseTitle = TextManager.Get("xe.tab.powercore").Fallback("Power & Core").Value;
                powerCoreTabButton.Text = wp.IsShedding ? $"{baseTitle} [!]" : baseTitle;
                powerCoreTabButton.TextColor = wp.IsShedding ? GUIStyle.Orange : GUIStyle.TextColorNormal;
            }
        }

        private void DrawHeaderEnergyBar(SpriteBatch sb, GUICustomComponent component)
        {
            var rect = component.Rect;
            if (rect.Width <= 4 || rect.Height <= 4) { return; }

            var termItem = Entity.FindEntityByID(terminalId) as Item;
            int subId = termItem?.Submarine?.ID ?? 0;
            var pool = XeEnergyPoolService.GetSnapshot(subId);
            float ratio = pool.CapacityWMin > 0.01f ? pool.ChargeRatio : 0f;
            float reserveRatio = Math.Clamp(pool.ReserveRatio, 0f, 0.80f);

            GUI.DrawRectangle(sb, new Vector2(rect.X, rect.Y), new Vector2(rect.Width, rect.Height), new Color(10, 14, 20, 235), isFilled: true);
            GUI.DrawRectangle(sb, new Vector2(rect.X, rect.Y), new Vector2(rect.Width, rect.Height), new Color(65, 85, 100, 200), isFilled: false);

            if (ratio > 0.001f)
            {
                Color clr = ratio < Math.Max(0.16f, reserveRatio)
                    ? GUIStyle.Red
                    : (pool.EmaNetFlowWatts < -5f ? GUIStyle.Orange : GUIStyle.Green);
                GUI.DrawRectangle(sb, new Vector2(rect.X + 1f, rect.Y + 1f), new Vector2(Math.Max(2f, (rect.Width - 2f) * ratio), Math.Max(2f, rect.Height - 2f)), clr, isFilled: true);
            }

            if (pool.Mode == XePowerHubMode.PeakShave && reserveRatio > 0.01f)
            {
                float tickX = rect.X + (rect.Width - 2f) * reserveRatio;
                GUI.DrawRectangle(sb, new Vector2(tickX, rect.Y), new Vector2(2f, rect.Height), new Color(255, 205, 70, 245), isFilled: true);
            }
        }

        private void RefreshFeedbackBanner()
        {
            if (feedbackBanner == null)
            {
                return;
            }

            if (string.IsNullOrEmpty(viewModel.FeedbackText))
            {
                feedbackBanner.Text = viewModel.ActiveTab switch
                {
                    TerminalTab.Crafting => TextManager.Get("xe.ui.crafthint").Fallback("Select a recipe or item on the left to queue; monitor machines & jobs on the right").Value,
                    TerminalTab.Network => TextManager.Get("xe.ui.networkhint").Fallback("Select a drive, bus, or cabinet on the left to configure or locate").Value,
                    TerminalTab.PowerCore => TextManager.Get("xe.ui.powercorehint").Fallback("Monitor energy pool & power trends; tune power hub, restart delay & wireless ship grid").Value,
                    _ => TextManager.Get("xe.ui.gridhint").Fallback("LClick: x1 | RClick/Shift: Stack | Drag here: Deposit | Ctrl+LClick: Locate").Value
                };
                feedbackBanner.TextColor = GUIStyle.TextColorDim;
            }
            else
            {
                feedbackBanner.Text = viewModel.FeedbackText;
                feedbackBanner.TextColor = viewModel.FeedbackIsError ? GUIStyle.Red : GUIStyle.Green;
            }
        }

        private string GetContentFilterText()
        {
            return viewModel.ContentFilter switch
            {
                TerminalContentFilter.StoredOnly => TextManager.Get("xe.ui.content.stored").Fallback("Stored").Value,
                TerminalContentFilter.CraftableOnly => TextManager.Get("xe.ui.content.craftable").Fallback("Craftable").Value,
                _ => TextManager.Get("xe.ui.content.all").Fallback("All+Craft").Value
            };
        }

        private string GetViewModeText()
        {
            return viewModel.ViewMode == TerminalViewMode.Grid
                ? TextManager.Get("xe.ui.view.grid").Fallback("Grid").Value
                : TextManager.Get("xe.ui.view.list").Fallback("List").Value;
        }

        private string GetStatusFilterText()
        {
            return viewModel.StatusFilter switch
            {
                TerminalStatusFilter.UsableOnly => TextManager.Get("xe.ui.filter.usable").Fallback("Usable").Value,
                TerminalStatusFilter.DegradedOnly => TextManager.Get("xe.ui.filter.degraded").Fallback("Degraded").Value,
                _ => TextManager.Get("xe.ui.filter.all").Fallback("All").Value
            };
        }

        private string GetSortButtonText()
        {
            return viewModel.SortMode == TerminalSortMode.CountDesc
                ? TextManager.Get("xe.ui.sort.count").Fallback("Sort: Count").Value
                : TextManager.Get("xe.ui.sort.name").Fallback("Sort: Name").Value;
        }

        private string GetFreezeButtonText()
        {
            return viewModel.IsLayoutFrozen
                ? TextManager.Get("xe.ui.freezelayout.on").Fallback("Freeze: ON").Value
                : TextManager.Get("xe.ui.freezelayout.off").Fallback("Freeze: OFF").Value;
        }
    }
}
#endif
