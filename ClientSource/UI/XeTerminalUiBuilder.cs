#if CLIENT
using System;
using System.Collections.Generic;
using System.Reflection;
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

        /// <summary>
        /// Mirrors vanilla ItemComponent.CreateGUI() paddedFrame so only the top ItemFrameMargin bezel
        /// exposes the underlying GUIDragHandle, blocking accidental dragging inside blank body areas.
        /// </summary>
        public static GUILayoutGroup CreateVanillaPaddedBody(GUIFrame rootFrame, float relativeSpacing = 0.01f)
        {
            var margin = GUIStyle.ItemFrameMargin;
            RectTransform rectT = (rootFrame.Rect.Width > margin.X + 40 && rootFrame.Rect.Height > margin.Y + 40)
                ? new RectTransform(new Point(rootFrame.Rect.Width - margin.X, rootFrame.Rect.Height - margin.Y), rootFrame.RectTransform, Anchor.Center)
                {
                    AbsoluteOffset = GUIStyle.ItemFrameOffset
                }
                : new RectTransform(new Vector2(0.95f, 0.89f), rootFrame.RectTransform, Anchor.BottomCenter)
                {
                    RelativeOffset = new Vector2(0f, 0.025f)
                };

            return new GUILayoutGroup(rectT, isHorizontal: false, Anchor.TopCenter)
            {
                CanBeFocused = true,
                HoverCursor = CursorState.Default,
                AlwaysOverrideCursor = true,
                Stretch = true,
                RelativeSpacing = relativeSpacing
            };
        }

        public static void MakeReadOnlyLamp(GUITickBox? lamp)
        {
            if (lamp == null) { return; }
            lamp.CanBeFocused = false;
            lamp.OnSelected = null;
            if (lamp.Box != null)
            {
                lamp.Box.CanBeFocused = false;
            }
            if (lamp.TextBlock != null)
            {
                lamp.TextBlock.CanBeFocused = false;
            }
        }

        public static void ApplyLampStyle(GUITickBox lamp, string styleName, bool lit)
        {
            if (!string.Equals(lamp.Box.UserData as string, styleName, StringComparison.Ordinal))
            {
                GUIStyle.Apply(lamp.Box, styleName);
                lamp.Box.UserData = styleName;
            }
            lamp.Selected = lit;
            MakeReadOnlyLamp(lamp);
        }

        public static GUIButton CreateSwitchRow(
            RectTransform rowRect,
            LocalizedString label,
            bool initialState,
            Action<bool> onChanged,
            LocalizedString? toolTip = null)
        {
            var row = new GUILayoutGroup(rowRect, isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };

            var lbl = new GUITextBlock(new RectTransform(new Vector2(0.72f, 1f), row.RectTransform), label, GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var sw = new GUIButton(new RectTransform(new Vector2(0.26f, 0.85f), row.RectTransform, Anchor.CenterRight), string.Empty, Alignment.Center, "SwitchHorizontal")
            {
                Selected = initialState,
                ClickSound = GUISoundType.UISwitch,
                OnClicked = (btn, _) =>
                {
                    btn.Selected = !btn.Selected;
                    onChanged?.Invoke(btn.Selected);
                    return true;
                }
            };
            if (toolTip != null)
            {
                lbl.ToolTip = toolTip;
                sw.ToolTip = toolTip;
            }
            return sw;
        }

        public static GUIFrame CreateItemRow(
            RectTransform parent,
            int rowWidth,
            int rowHeight,
            ItemPrefab? prefab,
            string primaryText,
            Color primaryColor,
            string rightText,
            Color rightColor,
            object? userData,
            bool selected = false)
        {
            var rowFrame = new GUIFrame(new RectTransform(new Point(rowWidth, rowHeight), parent), "ListBoxElement")
            {
                UserData = userData,
                Selected = selected
            };

            var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.88f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };

            var sprite = prefab?.InventoryIcon ?? prefab?.Sprite;
            if (sprite != null)
            {
                new GUIImage(new RectTransform(new Vector2(0.11f, 1f), rowLayout.RectTransform), sprite, scaleToFit: true)
                {
                    CanBeFocused = false,
                    Color = prefab != null && prefab.InventoryIcon != null ? prefab.InventoryIconColor : (prefab?.SpriteColor ?? Color.White)
                };
            }
            else
            {
                new GUIFrame(new RectTransform(new Vector2(0.11f, 1f), rowLayout.RectTransform), style: null)
                {
                    Color = Color.Transparent,
                    OutlineColor = Color.Transparent,
                    CanBeFocused = false
                };
            }

            new GUITextBlock(new RectTransform(new Vector2(0.65f, 1f), rowLayout.RectTransform), primaryText, primaryColor, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            new GUITextBlock(new RectTransform(new Vector2(0.20f, 1f), rowLayout.RectTransform), rightText ?? string.Empty, rightColor, GUIStyle.SmallFont, Alignment.CenterRight)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            return rowFrame;
        }

        private static readonly Action? GuiRefreshUpdateListDelegate = CreateGuiRefreshDelegate();
        private static readonly Action<GUIImage>? GuiImageRecalculateScaleDelegate = CreateGuiImageRecalcDelegate();
        private static readonly FieldInfo? GuiImageScaleToFitField = typeof(GUIImage).GetField("scaleToFit", BindingFlags.Instance | BindingFlags.NonPublic);
        private static bool pendingUpdateListFlush;

        private static Action? CreateGuiRefreshDelegate()
        {
            try
            {
                var m = typeof(GUI).GetMethod("RefreshUpdateList", BindingFlags.Static | BindingFlags.NonPublic);
                return m != null ? (Action)Delegate.CreateDelegate(typeof(Action), m) : null;
            }
            catch
            {
                return null;
            }
        }

        private static Action<GUIImage>? CreateGuiImageRecalcDelegate()
        {
            try
            {
                var m = typeof(GUIImage).GetMethod("RecalculateScale", BindingFlags.Instance | BindingFlags.NonPublic);
                return m != null ? (Action<GUIImage>)Delegate.CreateDelegate(typeof(Action<GUIImage>), m) : null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Enqueues a newly-shown or newly-rebuilt visible component subtree into GUI.additions and
        /// marks the update list for a safe post-GUI.Update flush so Frame 0 draws without a 1-frame blank gap.
        /// </summary>
        public static void CommitVisibleNow(GUIComponent? root)
        {
            if (root == null || !root.Visible) { return; }
            root.AddToGUIUpdateList();
            pendingUpdateListFlush = true;
        }

        /// <summary>
        /// Invoked from GUI.Update Harmony Postfix (after GUI.updateList enumeration ends) so newly shown
        /// tabs, drawers, and rebuilt inspector subtrees enter GUI.updateList before the same frame draws.
        /// </summary>
        public static void FlushPendingUpdateList()
        {
            if (!pendingUpdateListFlush) { return; }
            pendingUpdateListFlush = false;
            try
            {
                GuiRefreshUpdateListDelegate?.Invoke();
            }
            catch
            {
                // Ignore if engine state is tearing down
            }
        }

        /// <summary>
        /// Synchronously runs two layout passes (RectTransform + nested GUILayoutGroup + GUIListBox),
        /// synchronously ensures lazy-loaded GUIImage sprites are ready &amp; scaled, and optionally commits
        /// the visible subtree to GUI.updateList for same-frame rendering without a 1-frame blank flicker.
        /// </summary>
        public static void FlushLayout(GUIComponent? root, bool commitVisible = false)
        {
            if (root == null) { return; }
            FlushLayoutPass(root);
            FlushLayoutPass(root);
            if (commitVisible && root.Visible)
            {
                CommitVisibleNow(root);
            }
        }

        /// <summary>
        /// Finalizes a rebuilt GUIListBox with its preserved scroll position BEFORE Frame 0 renders:
        /// calculates child sizes, updates scrollbar size, applies targetScroll, and repositions children
        /// so scrolled lists never flash at scroll=0 on Frame 0 before snapping back on Frame 1.
        /// </summary>
        public static void FlushListBox(GUIListBox? listBox, float targetScroll)
        {
            if (listBox == null) { return; }
            FlushLayoutPass(listBox);
            listBox.UpdateScrollBarSize();
            listBox.BarScroll = targetScroll;
            FlushLayoutPass(listBox);
            listBox.BarScroll = targetScroll;
            listBox.RecalculateChildren();
        }

        private static void FlushLayoutPass(GUIComponent comp)
        {
            comp.RectTransform.RecalculateChildren(true);
            if (comp is GUIListBox lb)
            {
                lb.RecalculateChildren();
                lb.UpdateScrollBarSize();
            }
            else if (comp is GUILayoutGroup lg)
            {
                lg.Recalculate();
            }
            else if (comp is GUIImage img)
            {
                PrewarmGuiImage(img);
            }

            foreach (var child in comp.Children)
            {
                if (child != null)
                {
                    FlushLayoutPass(child);
                }
            }
        }

        private static void PrewarmGuiImage(GUIImage img)
        {
            img.LoadAsynchronously = false;
            var sp = img.Sprite;
            if (sp == null) { return; }
            if (sp.LazyLoad)
            {
                sp.EnsureLazyLoaded();
            }
            if (GuiImageRecalculateScaleDelegate != null && GuiImageScaleToFitField != null)
            {
                object? modeObj = GuiImageScaleToFitField.GetValue(img);
                if (modeObj is GUIImage.ScalingMode mode && mode != GUIImage.ScalingMode.None)
                {
                    GuiImageRecalculateScaleDelegate(img);
                }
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
        private GUIFrame? storageTabRoot;
        private GUIFrame? craftingTabRoot;
        private GUIFrame? networkTabRoot;
        private GUIFrame? powerCoreTabRoot;

        private GUITextBox? searchBox;
        private GUIDropDown? contentFilterDropDown;
        private GUIButton? viewModeButton;
        private GUIDropDown? statusFilterDropDown;
        private GUIButton? sortButton;
        private GUIButton? whitelistFilterButton;
        private GUIButton? defaultPresetButton;
        private GUITickBox? freezeLayoutTick;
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

        public void Build(GUIFrame rootFrame)
        {
            networkManagerTab.Cleanup();
            powerCoreTab.Cleanup();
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

            var outer = XeUiChromeHelper.CreateVanillaPaddedBody(rootFrame, 0.01f);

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

        public void Cleanup()
        {
            networkManagerTab.Cleanup();
            powerCoreTab.Cleanup();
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

            titleLabel = new GUITextBlock(new RectTransform(new Vector2(0.22f, 1f), topRow.RectTransform), TextManager.Get("entityname.xe_terminal").Fallback("Logistics Terminal"), null, GUIStyle.SubHeadingFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var statusGroup = new GUILayoutGroup(new RectTransform(new Vector2(0.31f, 1f), topRow.RectTransform), isHorizontal: true, Anchor.CenterLeft)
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
            statusLamp = new GUITickBox(new RectTransform(Vector2.One, statusLampHoverHost.RectTransform, Anchor.CenterLeft), string.Empty, GUIStyle.SmallFont, "IndicatorLightGreen")
            {
                Selected = true
            };
            statusLamp.TextBlock.AutoScaleHorizontal = true;
            XeUiChromeHelper.MakeReadOnlyLamp(statusLamp);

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

            cabinetLabel = new GUITextBlock(new RectTransform(new Vector2(0.21f, 1f), topRow.RectTransform), string.Empty, GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            bandwidthLabel = new GUITextBlock(new RectTransform(new Vector2(0.18f, 1f), topRow.RectTransform), string.Empty, GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterRight)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var hudBtn = new GUIButton(new RectTransform(new Vector2(0.08f, 0.86f), topRow.RectTransform, Anchor.CenterRight), TextManager.Get("xe.hud.btn.short").Fallback("HUD"), Alignment.Center, "GUIButtonSmall")
            {
                ToolTip = TextManager.Get("xe.hud.btn.tooltip").Fallback("Open Player Screen HUD Free Canvas (Alt+H)"),
                OnClicked = (_, _) =>
                {
                    XenoEnergistics.HudOverlay.XeHudOverlayController.OpenEditMode();
                    return true;
                }
            };
            hudBtn.TextBlock.AutoScaleHorizontal = true;

            var slotRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.48f), headerRows.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };

            slotsLabel = new GUITextBlock(new RectTransform(new Vector2(0.11f, 1f), slotRow.RectTransform), TextManager.Get("xe.ui.storagecap").Fallback("Storage"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterRight)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            slotsBar = new GUIProgressBar(new RectTransform(new Vector2(0.37f, 0.72f), slotRow.RectTransform, Anchor.Center), 0f, GUIStyle.Green);
            slotsBarLabel = new GUITextBlock(new RectTransform(Vector2.One, slotsBar.RectTransform, Anchor.Center), string.Empty, Color.White, GUIStyle.SmallFont, Alignment.Center)
            {
                Shadow = true,
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            energyLabel = new GUITextBlock(new RectTransform(new Vector2(0.15f, 1f), slotRow.RectTransform), string.Empty, GUIStyle.Green, GUIStyle.SmallFont, Alignment.CenterRight)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            energyBar = new GUIProgressBar(new RectTransform(new Vector2(0.37f, 0.72f), slotRow.RectTransform, Anchor.Center), 0f, GUIStyle.ColorInventoryFull);
            energyBarLabel = new GUITextBlock(new RectTransform(Vector2.One, energyBar.RectTransform, Anchor.Center), string.Empty, Color.White, GUIStyle.SmallFont, Alignment.Center)
            {
                Shadow = true,
                AutoScaleHorizontal = true,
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

            storageTabButton = new GUIButton(new RectTransform(new Vector2(0.25f, 1f), tabRow.RectTransform), TextManager.Get("xe.tab.storage").Fallback("Storage"), Alignment.Center, "GUITabButton")
            {
                OnClicked = (_, _) =>
                {
                    SwitchTab(TerminalTab.Storage);
                    return true;
                }
            };
            storageTabButton.TextBlock.AutoScaleHorizontal = true;

            craftingTabButton = new GUIButton(new RectTransform(new Vector2(0.25f, 1f), tabRow.RectTransform), TextManager.Get("xe.tab.crafting").Fallback("Crafting"), Alignment.Center, "GUITabButton")
            {
                OnClicked = (_, _) =>
                {
                    SwitchTab(TerminalTab.Crafting);
                    return true;
                }
            };
            craftingTabButton.TextBlock.AutoScaleHorizontal = true;

            networkTabButton = new GUIButton(new RectTransform(new Vector2(0.25f, 1f), tabRow.RectTransform), TextManager.Get("xe.tab.network").Fallback("Drives & Buses"), Alignment.Center, "GUITabButton")
            {
                OnClicked = (_, _) =>
                {
                    SwitchTab(TerminalTab.Network);
                    return true;
                }
            };
            networkTabButton.TextBlock.AutoScaleHorizontal = true;

            powerCoreTabButton = new GUIButton(new RectTransform(new Vector2(0.25f, 1f), tabRow.RectTransform), TextManager.Get("xe.tab.powercore").Fallback("Power & Core"), Alignment.Center, "GUITabButton")
            {
                OnClicked = (_, _) =>
                {
                    SwitchTab(TerminalTab.PowerCore);
                    return true;
                }
            };
            powerCoreTabButton.TextBlock.AutoScaleHorizontal = true;

            bool isAccessPanel = (Entity.FindEntityByID(terminalId) as Item)?.GetComponent<Barotrauma.Items.Components.XeTerminalComponent>()?.IsAccessPanel == true;
            if (isAccessPanel)
            {
                craftingTabButton.Visible = false;
                craftingTabButton.IgnoreLayoutGroups = true;
                networkTabButton.Visible = false;
                networkTabButton.IgnoreLayoutGroups = true;
                powerCoreTabButton.Visible = false;
                powerCoreTabButton.IgnoreLayoutGroups = true;
                storageTabButton.RectTransform.RelativeSize = new Vector2(1f, 1f);
            }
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

            searchBox = new GUITextBox(new RectTransform(new Vector2(0.32f, 1f), searchRow.RectTransform), viewModel.SearchQuery, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true)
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

            contentFilterDropDown = new GUIDropDown(new RectTransform(new Vector2(0.22f, 1f), searchRow.RectTransform), elementCount: 3)
            {
                ToolTip = TextManager.Get("xe.tip.contentfilter")
            };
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

            statusFilterDropDown = new GUIDropDown(new RectTransform(new Vector2(0.17f, 1f), searchRow.RectTransform), elementCount: 3)
            {
                ToolTip = TextManager.Get("xe.tip.statusfilter")
            };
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

            sortButton = new GUIButton(new RectTransform(new Vector2(0.16f, 1f), searchRow.RectTransform), GetSortButtonText(), Alignment.Center, "GUIButtonSmall")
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

            viewModeButton = new GUIButton(new RectTransform(new Vector2(0.11f, 1f), searchRow.RectTransform), GetViewModeText(), Alignment.Center, "GUIButtonSmall")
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

            var catIconsRow = new GUILayoutGroup(new RectTransform(new Vector2(0.56f, 1f), catRow.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                RelativeSpacing = 0.01f
            };

            var allBtn = new GUIButton(new RectTransform(Vector2.One, catIconsRow.RectTransform, Anchor.CenterLeft, null, null, null, ScaleBasis.BothHeight), Alignment.Center, "CategoryButton.All")
            {
                ToolTip = TextManager.Get("MapEntityCategory.All"),
                Selected = !viewModel.CategoryFilter.HasValue && !viewModel.WhitelistOnlyFilter,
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
                    Selected = viewModel.CategoryFilter == cat && !viewModel.WhitelistOnlyFilter,
                    UserData = cat,
                    OnClicked = OnCategoryClicked
                };
                categoryButtons.Add(catBtn);
            }

            whitelistFilterButton = new GUIButton(new RectTransform(new Vector2(0.11f, 1f), catRow.RectTransform), TextManager.Get("xe.ui.whitelist.btn").Fallback("Whitelist"), Alignment.Center, "GUIButtonSmall")
            {
                Selected = viewModel.WhitelistOnlyFilter,
                ToolTip = TextManager.Get("xe.ui.whitelist.tip"),
                OnClicked = (_, _) =>
                {
                    viewModel.WhitelistOnlyFilter = !viewModel.WhitelistOnlyFilter;
                    if (viewModel.WhitelistOnlyFilter)
                    {
                        viewModel.CategoryFilter = null;
                    }
                    UpdateFilterPresetButtons();
                    storageGridView.ResetScroll();
                    filterDirty = true;
                    return true;
                }
            };
            whitelistFilterButton.TextBlock.AutoScaleHorizontal = true;

            defaultPresetButton = new GUIButton(new RectTransform(new Vector2(0.15f, 1f), catRow.RectTransform), string.Empty, Alignment.Center, "GUIButtonSmall")
            {
                ToolTip = TextManager.Get("xe.ui.defaultpreset.tip"),
                OnClicked = (_, _) =>
                {
                    if (Entity.FindEntityByID(terminalId) is Item item &&
                        !item.Removed &&
                        item.GetComponent<Barotrauma.Items.Components.XeTerminalComponent>() is { } term)
                    {
                        string next = Barotrauma.Items.Components.XeTerminalComponent.CycleDefaultOpenFilter(term.DefaultOpenFilter);
                        term.DefaultOpenFilter = next;
                        XeCommandBus.RequestUpdateTerminalPreset(terminalId, next, term.PinnedFilterIds);
                        UpdateFilterPresetButtons();
                    }
                    return true;
                }
            };
            defaultPresetButton.TextBlock.AutoScaleHorizontal = true;

            freezeLayoutTick = new GUITickBox(new RectTransform(new Vector2(0.16f, 1f), catRow.RectTransform), TextManager.Get("xe.ui.freezelayout.label").Fallback("Lock Order"), GUIStyle.SmallFont)
            {
                Selected = viewModel.IsLayoutFrozen,
                ToolTip = TextManager.Get("xe.ui.freezelayout.tip"),
                OnSelected = box =>
                {
                    viewModel.IsLayoutFrozen = box.Selected;
                    if (!viewModel.IsLayoutFrozen)
                    {
                        filterDirty = true;
                    }
                    return true;
                }
            };
            freezeLayoutTick.TextBlock.AutoScaleHorizontal = true;
            UpdateFilterPresetButtons();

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

            if (tab == TerminalTab.Storage)
            {
                XeUiChromeHelper.FlushLayout(storageTabRoot, commitVisible: true);
            }
            else if (tab == TerminalTab.Crafting)
            {
                XeDragDropBridge.Clear();
                craftingTab.OnTabActivated();
                XeUiChromeHelper.FlushLayout(craftingTabRoot, commitVisible: true);
            }
            else if (tab == TerminalTab.Network)
            {
                XeDragDropBridge.Clear();
                networkManagerTab.OnTabActivated();
                XeUiChromeHelper.FlushLayout(networkTabRoot, commitVisible: true);
            }
            else if (tab == TerminalTab.PowerCore)
            {
                XeDragDropBridge.Clear();
                powerCoreTab.OnTabActivated();
                XeUiChromeHelper.FlushLayout(powerCoreTabRoot, commitVisible: true);
            }

            if (showStorageFooter)
            {
                XeUiChromeHelper.CommitVisibleNow(footerSortBtn);
                XeUiChromeHelper.CommitVisibleNow(footerDepositHeldBtn);
                XeUiChromeHelper.CommitVisibleNow(footerQuickDepositBtn);
            }

            RefreshFeedbackBanner();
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
            if (defaultPresetButton != null)
            {
                string rawPreset = (Entity.FindEntityByID(terminalId) as Item)?.GetComponent<Barotrauma.Items.Components.XeTerminalComponent>()?.DefaultOpenFilter ?? string.Empty;
                string norm = Barotrauma.Items.Components.XeTerminalComponent.NormalizeDefaultOpenFilter(rawPreset);
                string label = norm switch
                {
                    "" => TextManager.Get("xe.ui.defaultpreset.auto").Fallback("Open: Auto").Value,
                    "all" => TextManager.Get("xe.ui.defaultpreset.all").Fallback("Open: All").Value,
                    "whitelist" => TextManager.Get("xe.ui.defaultpreset.whitelist").Fallback("Open: List").Value,
                    _ => TextManager.GetWithVariable("xe.ui.defaultpreset.cat", "%1", TextManager.Get("MapEntityCategory." + norm).Fallback(norm)).Fallback("Open: " + norm).Value
                };
                defaultPresetButton.Text = label;
            }
        }

        private bool OnCategoryClicked(GUIButton button, object userData)
        {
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
                UpdateFilterPresetButtons();
                lastHeaderVersion = viewModel.HeaderVersion;
                lastDebugMode = debugNow;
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
                if (h.IsEmergencyColdStart)
                {
                    statusText = TextManager.Get("xe.status.emergencycoldstart").Fallback("Cold-Start").Value;
                    lampStyle = "IndicatorLightYellow";
                    textColor = GUIStyle.Orange;
                    if (statusLampHoverHost != null)
                    {
                        statusLampHoverHost.ToolTip = TextManager.Get("xe.status.emergencycoldstart.tip")
                            .Fallback("Blackout Cold-Start: survival extraction only.");
                    }
                }
                else
                {
                    if (statusLampHoverHost != null)
                    {
                        statusLampHoverHost.ToolTip = string.Empty;
                    }
                }
                XeUiChromeHelper.ApplyLampStyle(statusLamp, lampStyle, true);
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
                    cabinetLabel.Text = $"{cabFmt}: {h.LinkedCabinetCount}  ·  {cellFmt}: {h.MountedCellCount}";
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
                    ? $"{slotFmt}: {h.UsedSlots}/{h.TotalSlots}  ·  {byteFmt}: {usedB}/{totalB}"
                    : (h.TotalBytes > 0 ? $"{byteFmt}: {usedB}/{totalB}" : $"{slotFmt}: {h.UsedSlots}/{h.TotalSlots}");
            }

            if (slotsBarLabel != null)
            {
                if (h.TotalSlots > 0 && h.TotalBytes > 0)
                {
                    slotsBarLabel.Text = $"{h.UsedSlots}/{h.TotalSlots} · {usedB}/{totalB}";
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

        private void RefreshEnergyHeader()
        {
            var termItem = Entity.FindEntityByID(terminalId) as Item;
            int subId = termItem?.Submarine?.ID ?? 0;
            var pool = XeEnergyPoolService.GetSnapshot(subId);
            var wp = XeWirelessPowerGridService.GetSnapshot(subId);

            float ratio = pool.CapacityWMin > 0.01f ? Math.Clamp(pool.ChargeRatio, 0f, 1f) : 0f;
            float reserveRatio = Math.Clamp(pool.ReserveRatio, 0f, 0.80f);
            float flowW = Math.Abs(pool.EmaNetFlowWatts) > 0.5f ? pool.EmaNetFlowWatts : pool.NetFlowWatts;
            bool lowWarn = pool.CapacityWMin > 0.01f && ratio < Math.Max(0.16f, reserveRatio);
            bool midWarn = pool.CapacityWMin > 0.01f && !lowWarn && ratio < 0.35f;

            bool hasPool = pool.CapacityWMin > 0.01f;
            float storedKj = pool.StoredWMin * 0.06f;
            float capKj = pool.CapacityWMin * 0.06f;
            string rateText;
            if (hasPool)
            {
                if (flowW >= 20f)
                {
                    string absKw = $"{flowW / 1000f:0.0}";
                    rateText = TextManager.GetWithVariable("xe.header.energycharge", "%1", absKw)
                        .Fallback($"Chg {absKw}kW").Value;
                }
                else if (flowW <= -20f)
                {
                    string absKw = $"{-flowW / 1000f:0.0}";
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
                    if (Math.Abs(flowW) >= 20f)
                    {
                        energyLabel.TextColor = lowWarn
                            ? GUIStyle.Red
                            : (flowW < -20f ? GUIStyle.Orange : GUIStyle.Green);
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
                    string rateTip = Math.Abs(flowW) >= 20f
                        ? rateText
                        : TextManager.GetWithVariable("xe.header.energyflow", "%1", "0.0").Fallback("Net 0.0kW").Value;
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

            if (powerCoreTabButton != null)
            {
                string baseTitle = TextManager.Get("xe.tab.powercore").Fallback("Power & Core").Value;
                powerCoreTabButton.Text = baseTitle;
                bool wasShed = string.Equals(powerCoreTabButton.UserData as string, "shed", StringComparison.Ordinal);
                if (wp.IsShedding != wasShed)
                {
                    powerCoreTabButton.UserData = wp.IsShedding ? "shed" : "norm";
                    if (wp.IsShedding)
                    {
                        powerCoreTabButton.TextBlock.OverrideTextColor(GUIStyle.Red);
                    }
                    else
                    {
                        GUIStyle.Apply(powerCoreTabButton, "GUITabButton");
                    }
                }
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
                feedbackBanner.Text = string.Empty;
            }
            else
            {
                feedbackBanner.Text = viewModel.FeedbackText;
                feedbackBanner.TextColor = viewModel.FeedbackIsError ? GUIStyle.Red : GUIStyle.Green;
            }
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
