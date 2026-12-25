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
                ? new RectTransform(new Point(rootFrame.Rect.Width - margin.X, rootFrame.Rect.Height - margin.Y), rootFrame.RectTransform, Anchor.Center, isFixedSize: true)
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

        public static void ApplyPrimaryButtonStyle(GUIButton? btn)
        {
            if (btn == null) { return; }
            btn.Color = XeUiPalette.PrimaryBtn;
            btn.HoverColor = XeUiPalette.PrimaryBtnHover;
            btn.PressedColor = XeUiPalette.PrimaryBtnPressed;
            btn.SelectedColor = XeUiPalette.PrimaryBtnSelected;
            btn.TextColor = XeUiPalette.TextIceBright;
            btn.TextBlock?.OverrideTextColor(XeUiPalette.TextIceBright);
        }

        public static void ApplyDangerButtonStyle(GUIButton? btn)
        {
            if (btn == null) { return; }
            btn.Color = XeUiPalette.DangerBtn;
            btn.HoverColor = XeUiPalette.DangerBtnHover;
            btn.PressedColor = XeUiPalette.DangerBtnPressed;
            btn.TextColor = XeUiPalette.TextDangerSoft;
            btn.TextBlock?.OverrideTextColor(XeUiPalette.TextDangerSoft);
        }

        public static void ApplyAccentToggleStyle(GUIButton? btn, bool active)
        {
            if (btn == null) { return; }
            btn.Selected = active;
            Color txt = active ? new Color(220, 255, 248, 255) : new Color(165, 182, 186, 255);
            btn.Color = active ? new Color(86, 162, 156, 255) : new Color(160, 175, 172, 200);
            btn.HoverColor = active ? new Color(108, 194, 186, 255) : new Color(195, 212, 208, 230);
            btn.SelectedColor = new Color(86, 162, 156, 255);
            btn.TextColor = txt;
            btn.TextBlock?.OverrideTextColor(txt);
        }

        public sealed class XeUiToolbarButtonSpec
        {
            public string Id { get; init; } = string.Empty;
            public Sprite? Icon { get; init; }
            public Func<Sprite?>? IconProvider { get; init; }
            public LocalizedString? Tooltip { get; init; }
            public int Order { get; init; } = 100;
            public Color? NormalTint { get; init; }
            public Func<bool>? IsVisible { get; init; }
            public Action? OnClick { get; init; }
            public Action<ushort>? OnClickWithTerminal { get; init; }
            public Func<ushort, bool>? IsVisibleForTerminal { get; init; }
        }

        /// <summary>
        /// Extensible slot registry allowing future features or addons to inject extra icon buttons
        /// into named toolbars ("terminal.header.actions", "network.header.actions",
        /// "crafting.monitor.actions", "power.header.actions") without modifying fixed layouts.
        /// </summary>
        public static class XeUiToolbarRegistry
        {
            private static readonly Dictionary<string, List<XeUiToolbarButtonSpec>> Slots =
                new(StringComparer.OrdinalIgnoreCase);

            public static void Clear()
            {
                Slots.Clear();
            }

            public static void Register(string slotId, XeUiToolbarButtonSpec spec)
            {
                if (string.IsNullOrWhiteSpace(slotId) || spec == null || string.IsNullOrWhiteSpace(spec.Id))
                {
                    return;
                }
                if (!Slots.TryGetValue(slotId, out var list))
                {
                    list = new List<XeUiToolbarButtonSpec>();
                    Slots[slotId] = list;
                }
                list.RemoveAll(s => string.Equals(s.Id, spec.Id, StringComparison.OrdinalIgnoreCase));
                list.Add(spec);
                list.Sort((a, b) => a.Order.CompareTo(b.Order));
            }

            public static void Unregister(string slotId, string buttonId)
            {
                if (string.IsNullOrWhiteSpace(slotId) || string.IsNullOrWhiteSpace(buttonId)) { return; }
                if (Slots.TryGetValue(slotId, out var list))
                {
                    list.RemoveAll(s => string.Equals(s.Id, buttonId, StringComparison.OrdinalIgnoreCase));
                }
            }

            public static IReadOnlyList<XeUiToolbarButtonSpec> Get(string slotId)
            {
                if (string.IsNullOrWhiteSpace(slotId) || !Slots.TryGetValue(slotId, out var list))
                {
                    return Array.Empty<XeUiToolbarButtonSpec>();
                }
                return list;
            }
        }

        public static void PopulateToolbarExtras(GUILayoutGroup target, string slotId, float heightScale = 0.88f, ushort terminalId = 0)
        {
            if (target == null) { return; }
            var specs = XeUiToolbarRegistry.Get(slotId);
            for (int i = 0; i < specs.Count; i++)
            {
                var spec = specs[i];
                if (spec.IsVisible != null && !spec.IsVisible()) { continue; }
                if (spec.IsVisibleForTerminal != null && !spec.IsVisibleForTerminal(terminalId)) { continue; }
                var sprite = spec.IconProvider?.Invoke() ?? spec.Icon;
                var captured = spec;
                ushort capturedTermId = terminalId;
                CreateFramedIconButton(
                    new RectTransform(new Vector2(heightScale, heightScale), target.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                    sprite,
                    spec.Tooltip ?? spec.Id,
                    () =>
                    {
                        if (captured.OnClickWithTerminal != null) { captured.OnClickWithTerminal(capturedTermId); }
                        else { captured.OnClick?.Invoke(); }
                    },
                    out _,
                    spec.NormalTint ?? XeRuleIconHelper.VanillaFramedIconNormal,
                    iconScale: 0.74f);
            }
        }

        public static GUIButton CreateIconLabelButton(
            RectTransform rect,
            Sprite? icon,
            LocalizedString label,
            LocalizedString tooltip,
            Action onClick,
            out GUIImage iconImg,
            out GUITextBlock textBlock,
            Color? iconTint = null,
            Color? textColor = null,
            string style = "GUIButtonSmallFreeScale",
            float iconRatio = 0.30f,
            float iconScale = 0.78f)
        {
            _ = iconRatio;
            var btn = new GUIButton(rect, string.Empty, Alignment.Center, style)
            {
                ToolTip = tooltip,
                OnClicked = (_, _) =>
                {
                    onClick();
                    return true;
                }
            };
            var row = new GUILayoutGroup(new RectTransform(new Vector2(0.88f, 0.90f), btn.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = false,
                AbsoluteSpacing = 6,
                CanBeFocused = false
            };
            float sqScale = Math.Clamp(iconScale, 0.62f, 0.88f);
            iconImg = new GUIImage(new RectTransform(new Vector2(sqScale, sqScale), row.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), icon, scaleToFit: true)
            {
                CanBeFocused = false,
                Color = iconTint ?? XeRuleIconHelper.VanillaFramedIconNormal
            };
            textBlock = new GUITextBlock(new RectTransform(new Vector2(0.76f, 1f), row.RectTransform, Anchor.CenterLeft), label, textColor ?? GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.Center)
            {
                Padding = Vector4.Zero,
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            return btn;
        }

        public static void SetIconLabelButtonColors(GUIButton? btn, GUIImage? icon, GUITextBlock? label, bool active, Color activeColor, Color normalColor, bool alsoStyleBg = false)
        {
            if (btn != null)
            {
                btn.Selected = active;
                if (alsoStyleBg)
                {
                    ApplyAccentToggleStyle(btn, active);
                }
            }
            Color fg = active ? activeColor : normalColor;
            if (icon != null) { icon.Color = fg; }
            if (label != null) { label.OverrideTextColor(fg); }
        }

        public static void SetIconButtonState(GUIButton? btn, GUIImage? icon, bool active, Color activeColor, Color normalColor)
        {
            if (btn != null) { btn.Selected = active; }
            if (icon != null) { icon.Color = active ? activeColor : normalColor; }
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

        public static GUIButton CreateFramedIconButton(
            RectTransform rect,
            Sprite? sprite,
            LocalizedString tooltip,
            Action onClick,
            out GUIImage iconImg,
            Color? normalTint = null,
            float iconScale = 0.74f)
        {
            var tint = normalTint ?? XeRuleIconHelper.VanillaFramedIconNormal;
            var btn = new GUIButton(rect, string.Empty, Alignment.Center, "GUIButtonSmallFreeScale")
            {
                ToolTip = tooltip,
                OnClicked = (_, _) =>
                {
                    onClick();
                    return true;
                }
            };
            iconImg = new GUIImage(new RectTransform(new Vector2(iconScale, iconScale), btn.RectTransform, Anchor.Center), sprite, scaleToFit: true)
            {
                CanBeFocused = false,
                Color = tint
            };
            return btn;
        }

        public static GUIButton CreateFramelessIconButton(
            RectTransform rect,
            Sprite? sprite,
            LocalizedString tooltip,
            Action onClick,
            out GUIImage iconImg,
            Color? normalTint = null,
            float iconScale = 0.86f)
        {
            var tint = normalTint ?? XeRuleIconHelper.VanillaIconNormal;
            var btn = new GUIButton(rect, string.Empty, style: null)
            {
                Color = Color.Transparent,
                HoverColor = new Color(169, 212, 187, 45),
                SelectedColor = new Color(255, 216, 105, 38),
                PressedColor = new Color(169, 212, 187, 75),
                OutlineColor = Color.Transparent,
                ToolTip = tooltip,
                OnClicked = (_, _) =>
                {
                    onClick();
                    return true;
                }
            };
            iconImg = new GUIImage(new RectTransform(new Vector2(iconScale, iconScale), btn.RectTransform, Anchor.Center), sprite, scaleToFit: true)
            {
                CanBeFocused = false,
                Color = tint
            };
            return btn;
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
            var rowFrame = new GUIFrame(new RectTransform(new Point(rowWidth, rowHeight), parent, isFixedSize: true), "ListBoxElement")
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
            root.RectTransform.RecalculateChildren(true);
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
        private sealed class ClippedToolTipState
        {
            public LocalizedString Text = string.Empty;
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GUIComponent, ClippedToolTipState> ClippedToolTips = new();

        /// <summary>
        /// Assigns a tooltip to a GUIListBox row that automatically suppresses itself whenever the row
        /// scrolls outside the list viewport (prevents Barotrauma's Rect-anchored tooltip from floating above headers).
        /// </summary>
        public static void SetClippedRowToolTip(GUIComponent row, GUIListBox listBox, LocalizedString tooltip)
        {
            if (row == null || listBox == null) { return; }
            var state = ClippedToolTips.GetOrCreateValue(row);
            state.Text = tooltip;
            row.ToolTip = tooltip;
            row.OnDrawToolTip = comp =>
            {
                if (!ClippedToolTips.TryGetValue(comp, out var s)) { return; }
                var view = listBox.Rect;
                var rowRect = comp.Rect;
                bool outOfView = !view.Contains(PlayerInput.MousePosition) ||
                                 rowRect.Top < view.Top - 2 ||
                                 rowRect.Bottom > view.Bottom + 2;
                comp.ToolTip = outOfView ? string.Empty : s.Text;
            };
        }

        public static void FlushListBox(GUIListBox? listBox, float targetScroll)
        {
            if (listBox == null) { return; }
            listBox.RectTransform.RecalculateChildren(true);
            FlushLayoutPass(listBox);
            listBox.UpdateScrollBarSize();
            listBox.BarScroll = targetScroll;
            listBox.RectTransform.RecalculateChildren(true);
            FlushLayoutPass(listBox);
            listBox.BarScroll = targetScroll;
            listBox.RecalculateChildren();
        }

        private static void FlushLayoutPass(GUIComponent comp)
        {
            if (!comp.Visible) { return; }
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
                if (child != null && child.Visible)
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
            if (!XeRuleIconHelper.IsSpriteDrawable(sp))
            {
                img.Sprite = null;
                return;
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
        private readonly List<(string Key, GUIButton Btn, GUITextBlock Check)> defaultPresetRows = new();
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
        private bool wasShiftFrozen;
        private bool lastDebugMode;
        private bool filterDirty = true;
        private TerminalTab lastRenderedTab = TerminalTab.Storage;

        private bool IsAccessPanelTerminal() =>
            (Entity.FindEntityByID(terminalId) as Item)?.GetComponent<Barotrauma.Items.Components.XeTerminalComponent>()?.IsAccessPanel == true;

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
            CloseDefaultPresetPopover();
            defaultPresetPopover = null;
            defaultPresetRows.Clear();
            terminalRootFrame = rootFrame;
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
            XeCommandBus.OnTerminalPresetSynced -= HandleTerminalPresetSynced;
            XeCommandBus.OnTerminalPresetSynced += HandleTerminalPresetSynced;
            Refresh(force: true);
        }

        public void Cleanup()
        {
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

            bandwidthLabel = new GUITextBlock(new RectTransform(new Vector2(0.21f, 1f), topRow.RectTransform), string.Empty, GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterRight)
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
            XeUiChromeHelper.CreateFramedIconButton(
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

            slotsBar = new GUIProgressBar(new RectTransform(new Vector2(0.39f, 0.78f), slotRow.RectTransform, Anchor.Center), 0f, GUIStyle.Green);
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

            energyBar = new GUIProgressBar(new RectTransform(new Vector2(0.37f, 0.78f), slotRow.RectTransform, Anchor.Center), 0f, GUIStyle.ColorInventoryFull);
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

            storageTabButton = XeUiChromeHelper.CreateIconLabelButton(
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

            craftingTabButton = XeUiChromeHelper.CreateIconLabelButton(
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

            networkTabButton = XeUiChromeHelper.CreateIconLabelButton(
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

            powerCoreTabButton = XeUiChromeHelper.CreateIconLabelButton(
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

            // Extensible right-side slot for future terminal header/tab actions
            var tabExtras = new GUILayoutGroup(new RectTransform(new Vector2(0.20f, 1f), tabRow.RectTransform, Anchor.CenterRight), isHorizontal: true, Anchor.CenterRight)
            {
                Stretch = false,
                AbsoluteSpacing = 5
            };
            XeUiChromeHelper.PopulateToolbarExtras(tabExtras, "terminal.header.actions", 0.88f, terminalId);

            bool isAccessPanel = (Entity.FindEntityByID(terminalId) as Item)?.GetComponent<Barotrauma.Items.Components.XeTerminalComponent>()?.IsAccessPanel == true;
            if (isAccessPanel)
            {
                craftingTabButton.Visible = false;
                craftingTabButton.IgnoreLayoutGroups = true;
                networkTabButton.Visible = false;
                networkTabButton.IgnoreLayoutGroups = true;
                powerCoreTabButton.Visible = false;
                powerCoreTabButton.IgnoreLayoutGroups = true;
                storageTabButton.RectTransform.RelativeSize = new Vector2(0.26f, 1f);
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
                Stretch = false,
                RelativeSpacing = 0.008f
            };

            searchBox = new GUITextBox(new RectTransform(new Vector2(0.42f, 1f), searchRow.RectTransform), viewModel.SearchQuery, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true)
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
            searchBox.OnEnterPressed += (tb, _) =>
            {
                tb.Deselect();
                return true;
            };

            contentFilterDropDown = new GUIDropDown(new RectTransform(new Vector2(0.26f, 1f), searchRow.RectTransform), elementCount: 3)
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

            statusFilterDropDown = new GUIDropDown(new RectTransform(new Vector2(0.22f, 1f), searchRow.RectTransform), elementCount: 3)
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

            sortButton = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.96f, 0.96f), searchRow.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight),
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
                iconScale: 0.72f);

            viewModeButton = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.96f, 0.96f), searchRow.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight),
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
                iconScale: 0.72f);
            UpdateSortAndViewButtons();

            var catRow = new GUIFrame(new RectTransform(new Vector2(1f, 0.48f), topBar.RectTransform), style: null)
            {
                Color = Color.Transparent,
                OutlineColor = Color.Transparent,
                CanBeFocused = false
            };

            var catIconsRow = new GUILayoutGroup(new RectTransform(new Vector2(0.78f, 1f), catRow.RectTransform, Anchor.CenterLeft), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = false,
                AbsoluteSpacing = 4
            };

            var allBtn = new GUIButton(new RectTransform(new Vector2(0.92f, 0.92f), catIconsRow.RectTransform, Anchor.CenterLeft, null, null, null, ScaleBasis.BothHeight), Alignment.Center, "CategoryButton.All")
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
                var catBtn = new GUIButton(new RectTransform(new Vector2(0.92f, 0.92f), catIconsRow.RectTransform, Anchor.CenterLeft, null, null, null, ScaleBasis.BothHeight), Alignment.Center, "CategoryButton." + cat)
                {
                    ToolTip = TextManager.Get("MapEntityCategory." + cat),
                    Selected = viewModel.CategoryFilter == cat && !viewModel.WhitelistOnlyFilter,
                    UserData = cat,
                    OnClicked = OnCategoryClicked
                };
                categoryButtons.Add(catBtn);
            }

            // Subtle vertical divider between vanilla category filters and personal whitelist star
            new GUIFrame(new RectTransform(new Point(2, 18), catIconsRow.RectTransform, Anchor.CenterLeft, isFixedSize: true), style: null)
            {
                Color = new Color(90, 125, 120, 140),
                OutlineColor = Color.Transparent,
                CanBeFocused = false
            };

            whitelistFilterButton = XeUiChromeHelper.CreateFramelessIconButton(
                new RectTransform(new Vector2(0.92f, 0.92f), catIconsRow.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight),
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
                iconScale: 0.84f);

            var rightToolsRow = new GUILayoutGroup(new RectTransform(new Vector2(0.20f, 1f), catRow.RectTransform, Anchor.CenterRight), isHorizontal: true, Anchor.CenterRight)
            {
                Stretch = false,
                AbsoluteSpacing = 6
            };

            defaultPresetButton = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.94f, 0.94f), rightToolsRow.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetRecentlyUsedIconSprite(),
                TextManager.Get("xe.ui.defaultpreset.tip"),
                ToggleDefaultPresetPopover,
                out defaultPresetIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.72f);
            defaultPresetPinBadge = new GUIImage(new RectTransform(new Vector2(0.38f, 0.38f), defaultPresetButton.RectTransform, Anchor.TopRight), XeRuleIconHelper.GetUiIconSprite(XeUiIcon.PinCorner), scaleToFit: true)
            {
                CanBeFocused = false,
                Color = XeRuleIconHelper.GoldActive,
                Visible = false
            };

            freezeLayoutButton = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.94f, 0.94f), rightToolsRow.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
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
                iconScale: 0.72f);
            UpdateFreezeLayoutButton();
            UpdateFilterPresetButtons();

            var gridHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.855f), layout.RectTransform), null);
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

            var footerActions = new GUILayoutGroup(new RectTransform(new Vector2(0.22f, 1f), row.RectTransform, Anchor.CenterRight), isHorizontal: true, Anchor.CenterRight)
            {
                Stretch = false,
                AbsoluteSpacing = 6
            };

            string sortName = TextManager.Get("xe.ui.sort").Fallback("Sort").Value;
            string sortTip = TextManager.Get("xe.ui.sort.tip").Value;
            footerSortBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.92f, 0.92f), footerActions.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetBalanceIconSprite(),
                $"{sortName}\n{sortTip}",
                () => XeCommandBus.RequestSortContainers(terminalId, Character.Controlled),
                out _,
                Color.White,
                iconScale: 0.74f);

            string heldName = TextManager.Get("xe.ui.depositheld").Fallback("Deposit Held").Value;
            string heldTip = TextManager.Get("xe.tip.depositheld").Value;
            footerDepositHeldBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.92f, 0.92f), footerActions.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.DepositHeld),
                $"{heldName}\n{heldTip}",
                () => XeCommandBus.RequestDepositHeldItem(terminalId, Character.Controlled),
                out _,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.78f);

            string quickName = TextManager.Get("xe.ui.quickdeposit").Fallback("Quick Deposit").Value;
            string quickTip = TextManager.Get("xe.tip.quickdeposit").Value;
            footerQuickDepositBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.92f, 0.92f), footerActions.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.QuickDeposit),
                $"{quickName}\n{quickTip}",
                () => XeCommandBus.RequestQuickDeposit(terminalId, Character.Controlled),
                out _,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.78f);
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
                Color = new Color(12, 19, 22, 248),
                OutlineColor = new Color(75, 130, 128, 175),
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
                var rowBtn = new GUIButton(
                    new RectTransform(new Point((int)(popW * 0.90f), rowH), col.RectTransform, isFixedSize: true),
                    string.Empty,
                    style: null)
                {
                    Color = Color.Transparent,
                    HoverColor = new Color(169, 212, 187, 45),
                    SelectedColor = new Color(118, 234, 218, 40),
                    PressedColor = new Color(169, 212, 187, 75),
                    OutlineColor = Color.Transparent,
                    OnClicked = (_, _) =>
                    {
                        ApplyDefaultOpenPreset(key);
                        return true;
                    }
                };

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

                var check = new GUITextBlock(new RectTransform(new Vector2(0.14f, 1f), rowLayout.RectTransform), "✓", key == "whitelist" ? XeRuleIconHelper.GoldActive : XeRuleIconHelper.CyanActive, GUIStyle.SmallFont, Alignment.CenterRight)
                {
                    Padding = Vector4.Zero,
                    CanBeFocused = false,
                    Visible = false
                };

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
            XeUiChromeHelper.FlushLayout(defaultPresetPopover, commitVisible: true);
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
            if (Entity.FindEntityByID(terminalId) is Item item &&
                !item.Removed &&
                item.GetComponent<Barotrauma.Items.Components.XeTerminalComponent>() is { } term)
            {
                string norm = Barotrauma.Items.Components.XeTerminalComponent.NormalizeDefaultOpenFilter(nextKey);
                term.DefaultOpenFilter = norm;
                XeCommandBus.RequestUpdateTerminalPreset(terminalId, norm, term.PinnedFilterIds, Character.Controlled);
                UpdateFilterPresetButtons();
            }
            CloseDefaultPresetPopover();
        }

        private void SwitchTab(TerminalTab tab)
        {
            if (IsAccessPanelTerminal())
            {
                tab = TerminalTab.Storage;
            }
            searchBox?.Deselect();
            CloseDefaultPresetPopover();
            viewModel.ActiveTab = tab;
            lastRenderedTab = tab;
            XeUiChromeHelper.SetIconLabelButtonColors(storageTabButton, storageTabIcon, storageTabLabel, tab == TerminalTab.Storage, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaIconNormal);
            XeUiChromeHelper.SetIconLabelButtonColors(craftingTabButton, craftingTabIcon, craftingTabLabel, tab == TerminalTab.Crafting, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaIconNormal);
            XeUiChromeHelper.SetIconLabelButtonColors(networkTabButton, networkTabIcon, networkTabLabel, tab == TerminalTab.Network, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaIconNormal);
            XeUiChromeHelper.SetIconLabelButtonColors(powerCoreTabButton, powerCoreTabIcon, powerCoreTabLabel, tab == TerminalTab.PowerCore, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaIconNormal);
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
                XeUiChromeHelper.FlushLayout(rootLayout, commitVisible: true);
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
                XeUiChromeHelper.FlushLayout(activeRoot, commitVisible: true);
            }

            if (showStorageFooter)
            {
                XeUiChromeHelper.CommitVisibleNow(footerSortBtn);
                XeUiChromeHelper.CommitVisibleNow(footerDepositHeldBtn);
                XeUiChromeHelper.CommitVisibleNow(footerQuickDepositBtn);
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
            var termItem = Entity.FindEntityByID(terminalId) as Item;
            if (termItem == null || termItem.Removed) { return null; }

            if (Authority.IsServerAuthority && XeServices.Network != null)
            {
                var grid = XeServices.Network.ResolveGridForTerminal(terminalId);
                if (grid != null && grid.ControllerId != 0 &&
                    Entity.FindEntityByID(grid.ControllerId) is Item ctrlItem &&
                    !ctrlItem.Removed &&
                    ctrlItem.Submarine != null)
                {
                    return ctrlItem.Submarine;
                }
            }

            CharacterTeamType team = Character.Controlled?.TeamID ?? CharacterTeamType.None;
            if (termItem.Submarine != null &&
                XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(termItem.Submarine, team))
            {
                return termItem.Submarine;
            }

            var controllers = XenoEnergistics.Network.XeNodeRegistry.GetControllers();
            for (int i = 0; i < controllers.Count; i++)
            {
                var c = controllers[i];
                if (c != null && !c.Removed && c.Submarine != null &&
                    XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(c.Submarine, team))
                {
                    return c.Submarine;
                }
            }

            return termItem.Submarine ?? Character.Controlled?.Submarine ?? Submarine.MainSub;
        }

        private void RefreshEnergyHeader()
        {
            int subId = ResolveTerminalSubmarine(terminalId)?.ID ?? 0;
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

        private void RefreshFeedbackBanner()
        {
            if (feedbackBanner == null)
            {
                return;
            }

            if (!ShouldShowFeedbackBanner())
            {
                feedbackBanner.Text = string.Empty;
            }
            else
            {
                feedbackBanner.Text = viewModel.FeedbackText;
                feedbackBanner.TextColor = viewModel.FeedbackIsError ? GUIStyle.Red : GUIStyle.Green;
            }
            UpdateFooterChrome();
        }

        private bool UpdateFooterChrome(bool flush = true)
        {
            if (footerFrame == null || bodyHost == null) { return false; }
            bool showFooter = viewModel.ActiveTab == TerminalTab.Storage || ShouldShowFeedbackBanner();
            bool changed = footerFrame.Visible != showFooter || footerFrame.IgnoreLayoutGroups == showFooter;
            footerFrame.Visible = showFooter;
            footerFrame.IgnoreLayoutGroups = !showFooter;
            bodyHost.RectTransform.RelativeSize = new Vector2(1f, showFooter ? 0.781f : 0.849f);
            if (flush && changed && rootLayout != null)
            {
                XeUiChromeHelper.FlushLayout(rootLayout, commitVisible: true);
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
