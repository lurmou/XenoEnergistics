#if CLIENT
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using XenoEnergistics.Core;
using XenoEnergistics.Net;
using XenoEnergistics.Storage;

namespace XenoEnergistics.UI
{
    /// <summary>
    /// Lazily injects a custom crisp monochrome [XE] icon into vanilla ItemContainer.CreateGUI's
    /// header buttonContainer ONLY when opened and managed by the XE network (O(1) check).
    /// Popover shows a single rule-chip drop zone (no redundant cabinet-contents strip).
    /// </summary>
    public static class XeCabinetQuickRuleOverlay
    {
        private static readonly Color VanillaIconTint = XeUiPalette.TextSage;
        private static readonly Color VanillaIconHoverTint = XeUiPalette.WithAlpha(XeUiPalette.TextSecondary, 255);

        private sealed class HeaderState
        {
            public GUIFrame? BoundFrame;
            public GUIButton? XeButton;
            public GUILayoutGroup? ButtonLayout;
            public GUIImage? IconImage;
            public GUITextBlock? BadgeText;
            public int LastBadgeCount = -1;
            public bool LastIsPickup;
            public bool LastHasRule;
        }

        private static readonly ConditionalWeakTable<ItemContainer, HeaderState> HeaderStates = new();

        private static ushort activeCabinetId;
        private static ItemContainer? activeContainer;
        private static GUIFrame? popoverFrame;
        private static GUIListBox? ruleChipList;
        private static GUITextBlock? emptyRuleHint;
        private static GUIButton? modeKeepBtn;
        private static GUIButton? modeQuotaBtn;
        private static GUILayoutGroup? quotaTicksRow;
        private static GUITickBox? reclaimUnlistedTick;
        private static GUITickBox? restockFromCellsOnlyTick;
        private static GUITickBox? invertKeepTick;
        private static GUIButton? allowLockedBtn;
        private static GUIImage? allowLockedIcon;
        private static GUITextBlock? feedbackLabel;
        private static double feedbackUntil;
        private static XeBusConfig workingConfig = new();
        private static string lastRuleSig = string.Empty;
        private static string hoveredRuleToken = string.Empty;
        private static bool popoverJustOpened;
        private static bool subscribed;
        private static XeBusConfig? lastCommittedConfig;

        public static bool IsOpen => activeCabinetId != 0 && popoverFrame != null;

        public static void Reset()
        {
            ClosePopup();
            XeRuleIconHelper.ResetCache();
            if (subscribed)
            {
                XeCommandBus.OnCommandFeedback -= OnCommandFeedback;
                ClientMessenger.OnBusConfigSynced -= OnRemoteBusConfigSynced;
                subscribed = false;
            }
        }

        public static void ClosePopup()
        {
            activeCabinetId = 0;
            activeContainer = null;
            lastCommittedConfig = null;
            if (popoverFrame != null)
            {
                popoverFrame.Visible = false;
                popoverFrame.Parent?.RemoveChild(popoverFrame);
                popoverFrame = null;
            }
            ruleChipList = null;
            emptyRuleHint = null;
            modeKeepBtn = null;
            modeQuotaBtn = null;
            quotaTicksRow = null;
            reclaimUnlistedTick = null;
            restockFromCellsOnlyTick = null;
            invertKeepTick = null;
            allowLockedBtn = null;
            allowLockedIcon = null;
            feedbackLabel = null;
            lastRuleSig = string.Empty;
            hoveredRuleToken = string.Empty;
        }

        public static void OnSelectPostfix(ItemContainer __instance, Character character)
        {
            if (character != Character.Controlled) { return; }
            if (__instance == null || __instance.Item == null || __instance.Item.Removed) { return; }
            EnsureOrUpdateHeaderButton(__instance);
        }

        public static void OnUpdateHudPostfix(ItemContainer __instance, Character character, float deltaTime, Camera cam)
        {
            if (character != Character.Controlled) { return; }
            if (__instance == null || __instance.Item == null || __instance.Item.Removed) { return; }
            EnsureOrUpdateHeaderButton(__instance);
        }

        private static bool IsCabinetManaged(ushort cabinetId)
        {
            return XeReadView.Current.IsContainerManaged(cabinetId);
        }

        private static void EnsureOrUpdateHeaderButton(ItemContainer ic)
        {
            if (ic == null || ic.Item == null || ic.Item.Removed || ic.Item.ParentInventory != null) { return; }
            var guiFrame = ic.GuiFrame;
            if (guiFrame == null) { return; }

            bool managed = IsCabinetManaged(ic.Item.ID);
            if (!managed)
            {
                if (HeaderStates.TryGetValue(ic, out var existing) && existing.XeButton != null)
                {
                    if (existing.XeButton.Visible)
                    {
                        existing.XeButton.Visible = false;
                        existing.XeButton.IgnoreLayoutGroups = true;
                        existing.ButtonLayout?.Recalculate();
                    }
                    if (activeCabinetId == ic.Item.ID)
                    {
                        ClosePopup();
                    }
                }
                return;
            }

            var state = HeaderStates.GetOrCreateValue(ic);
            if (state.XeButton == null || !ReferenceEquals(state.BoundFrame, guiFrame))
            {
                if (state.XeButton != null)
                {
                    state.XeButton.Parent?.RemoveChild(state.XeButton);
                    state.XeButton = null;
                }

                GUILayoutGroup? buttonLayout = FindVanillaHeaderButtonLayout(guiFrame);
                state.BoundFrame = guiFrame;
                state.ButtonLayout = buttonLayout;

                Sprite? iconSprite = XeRuleIconHelper.GetXeHeaderIconSprite();

                GUIButton btn;
                if (buttonLayout != null)
                {
                    btn = XeUiKit.Init(XeUiKit.CreateButton(
                        new RectTransform(Vector2.One, buttonLayout.RectTransform, scaleBasis: ScaleBasis.Smallest),
                        string.Empty,
                        style: null), _w =>
                    {
                        _w.Color = Color.Transparent;
                        _w.HoverColor = Color.Transparent;
                        _w.PressedColor = Color.Transparent;
                        _w.SelectedColor = Color.Transparent;
                        _w.IgnoreLayoutGroups = false;
                        _w.Visible = true;
                        _w.OnClicked = (_, _) =>
                        {
                            TogglePopup(ic);
                            return true;
                        };
                    });
                }
                else
                {
                    int fallbackSize = GUI.IntScale(24f);
                    btn = XeUiKit.Init(XeUiKit.CreateButton(
                        new RectTransform(new Point(fallbackSize, fallbackSize), guiFrame.RectTransform, Anchor.TopRight, isFixedSize: true)
                        {
                            AbsoluteOffset = new Point(GUI.IntScale(12f), GUIStyle.ItemFrameTopBarHeight + GUI.IntScale(8f))
                        },
                        string.Empty,
                        style: null), _w =>
                    {
                        _w.Color = Color.Transparent;
                        _w.HoverColor = Color.Transparent;
                        _w.PressedColor = Color.Transparent;
                        _w.SelectedColor = Color.Transparent;
                        _w.IgnoreLayoutGroups = true;
                        _w.Visible = true;
                        _w.OnClicked = (_, _) =>
                        {
                            TogglePopup(ic);
                            return true;
                        };
                    });
                }

                GUIImage? iconImg = null;
                if (iconSprite != null)
                {
                    iconImg = new GUIImage(
                        new RectTransform(Vector2.One, btn.RectTransform, Anchor.Center),
                        iconSprite,
                        scaleToFit: true)
                    {
                        Color = VanillaIconTint,
                        HoverColor = VanillaIconHoverTint,
                        CanBeFocused = false
                    };
                }
                else
                {
                    btn.Text = "XE";
                    btn.TextColor = VanillaIconTint;
                    btn.TextBlock.AutoScaleHorizontal = true;
                }

                var badgeText = new GUITextBlock(
                    new RectTransform(new Vector2(0.55f, 0.50f), btn.RectTransform, Anchor.BottomRight),
                    string.Empty,
                    Color.White,
                    GUIStyle.SmallFont,
                    Alignment.BottomRight)
                {
                    AutoScaleHorizontal = true,
                    Shadow = true,
                    CanBeFocused = false,
                    Visible = false
                };

                state.XeButton = btn;
                state.IconImage = iconImg;
                state.BadgeText = badgeText;
                state.LastBadgeCount = -1;
                state.LastHasRule = false;
                buttonLayout?.Recalculate();
            }
            else if (!state.XeButton.Visible)
            {
                state.XeButton.Visible = true;
                state.XeButton.IgnoreLayoutGroups = state.ButtonLayout == null;
                state.ButtonLayout?.Recalculate();
            }

            if (!TryResolveLinkedConfig(ic.Item.ID, out var cfg)) { return; }

            bool isPickup = cfg.Role == XeBusRole.PickupOut;
            int ruleCount = isPickup
                ? XeTagFilter.ParseStockQuota(cfg.StockQuota).Length
                : XeTagFilter.ParseKeepList(cfg.KeepList).Length;
            bool hasAnyRule = !XeCabinetRuleCodec.IsDefaultConfig(cfg);
            bool isOpen = activeCabinetId == ic.Item.ID;

            Color activeTint = hasAnyRule
                ? (isPickup ? XeRuleIconHelper.QuotaColor : XeRuleIconHelper.KeepColor)
                : VanillaIconTint;

            if (state.IconImage != null)
            {
                state.IconImage.Color = isOpen
                    ? Color.White
                    : (state.XeButton.State == GUIComponent.ComponentState.Hover ? VanillaIconHoverTint : activeTint);
            }
            else
            {
                state.XeButton.TextColor = isOpen ? Color.White : activeTint;
            }

            if (state.LastBadgeCount != ruleCount || state.LastIsPickup != isPickup || state.LastHasRule != hasAnyRule)
            {
                state.LastBadgeCount = ruleCount;
                state.LastIsPickup = isPickup;
                state.LastHasRule = hasAnyRule;
                if (state.BadgeText != null)
                {
                    state.BadgeText.Visible = ruleCount > 0;
                    state.BadgeText.Text = ruleCount > 9 ? "9+" : ruleCount.ToString();
                    state.BadgeText.TextColor = isPickup ? XeRuleIconHelper.QuotaColor : XeRuleIconHelper.KeepColor;
                }
                string modeName = isPickup
                    ? TextManager.Get("xe.bus.role.pickupout").Fallback("Restock").Value
                    : TextManager.Get("xe.ui.cabxe.mode.keep").Fallback("Keep Only").Value;
                state.XeButton.ToolTip = TextManager.GetWithVariable("xe.ui.cabxe.tip", "%1", $"{modeName} ({ruleCount})")
                    .Fallback($"XE Quick Rules: {modeName} ({ruleCount})\nClick to configure Keep Only / Stock Quota").Value;
            }
            state.XeButton.Selected = isOpen;
        }

        private static GUILayoutGroup? FindVanillaHeaderButtonLayout(GUIFrame guiFrame)
        {
            GUILayoutGroup? fallbackCandidate = null;
            foreach (var layout in guiFrame.GetAllChildren<GUILayoutGroup>())
            {
                if (layout == null || !layout.IsHorizontal || layout.ChildAnchor != Anchor.TopRight)
                {
                    continue;
                }
                fallbackCandidate ??= layout;
                foreach (var child in layout.Children)
                {
                    if (child is GUIButton b)
                    {
                        string? sName = b.Style?.Name;
                        if (sName is "SortItemsButton" or "MergeStacksButton" or "EditContainerTagsButton")
                        {
                            return layout;
                        }
                    }
                }
            }
            return fallbackCandidate;
        }

        private static bool TryResolveLinkedConfig(ushort cabinetId, out XeBusConfig config)
        {
            return XeReadView.Current.TryGetBusConfig(cabinetId, out config);
        }

        private static void TogglePopup(ItemContainer ic)
        {
            if (ic?.Item == null || ic.Item.Removed) { return; }
            if (activeCabinetId == ic.Item.ID && popoverFrame != null)
            {
                ClosePopup();
                return;
            }

            if (!TryResolveLinkedConfig(ic.Item.ID, out var cfg)) { return; }

            EnsureSubscribed();
            activeCabinetId = ic.Item.ID;
            activeContainer = ic;
            workingConfig = cfg.Clone();
            lastCommittedConfig = cfg.Clone();
            lastRuleSig = string.Empty;
            hoveredRuleToken = string.Empty;
            BuildPopover();
            popoverJustOpened = true;
        }

        private static void BuildPopover()
        {
            int w = GUI.IntScale(368f);
            int h = GUI.IntScale(156f);
            popoverFrame = new GUIFrame(new RectTransform(new Point(w, h), GUI.Canvas), "GUIFrame")
            {
                CanBeFocused = true
            };
            PositionPopoverNearCabinet();

            var body = new GUILayoutGroup(new RectTransform(new Vector2(0.94f, 0.88f), popoverFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.03f
            };

            // Header (0.26f): [Keep Only (0.38)] [Restock/Reclaim (0.42)] [sync icon (0.09)] [x (0.09)]
            var headerRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.26f), body.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.01f
            };
            modeKeepBtn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(0.38f, 0.96f), headerRow.RectTransform),
                TextManager.Get("xe.ui.cabxe.mode.keep").Fallback("Keep Only"), Alignment.Center, "GUIButtonSmallFreeScale"), _w =>
            {
                _w.ToolTip = TextManager.Get("xe.ui.cabxe.mode.keep.tip").Fallback("Keep listed items in cabinet when sorting/importing");
                _w.OnClicked = (_, _) =>
                {
                    SwitchMode(toPickupOut: false);
                    return true;
                };
            });
            modeKeepBtn.TextBlock.AutoScaleHorizontal = true;

            modeQuotaBtn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(0.42f, 0.96f), headerRow.RectTransform),
                TextManager.Get("xe.ui.cabxe.mode.quota").Fallback("Stock Quota"), Alignment.Center, "GUIButtonSmallFreeScale"), _w =>
            {
                _w.ToolTip = TextManager.Get("xe.ui.cabxe.mode.quota.tip").Fallback("Maintain target stock quota: auto-restock deficits and reclaim excess");
                _w.OnClicked = (_, _) =>
                {
                    SwitchMode(toPickupOut: true);
                    return true;
                };
            });
            modeQuotaBtn.TextBlock.AutoScaleHorizontal = true;

            var syncBtn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(0.09f, 0.96f), headerRow.RectTransform), string.Empty, Alignment.Center, "GUIButtonSmallFreeScale"), _w =>
            {
                _w.ToolTip = TextManager.Get("xe.bus.rebalance.tip").Fallback("Immediately reclaim excess and restock deficits");
                _w.OnClicked = (_, _) =>
                {
                    XeCommandBus.RequestRebalanceBus(activeCabinetId, Character.Controlled, sourceTerminalId: 0);
                    return true;
                };
            });
            if (XeRuleIconHelper.GetBalanceIconSprite() is { } syncSprite)
            {
                new GUIImage(new RectTransform(new Vector2(0.76f, 0.76f), syncBtn.RectTransform, Anchor.Center), syncSprite, scaleToFit: true)
                {
                    Color = VanillaIconTint,
                    HoverColor = VanillaIconHoverTint,
                    CanBeFocused = false
                };
            }
            else
            {
                syncBtn.Text = "↻";
            }

            XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(0.09f, 0.96f), headerRow.RectTransform), "×", Alignment.Center, "GUIButtonSmallFreeScale"), _w =>
            {
                _w.OnClicked = (_, _) =>
                {
                    ClosePopup();
                    return true;
                };
            });

            // Single rule-chip drop zone (0.48f) — drag items directly from the open cabinet or inventory
            var ruleHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.48f), body.RectTransform), "InnerFrameDark")
            {
                OutlineColor = XeUiPalette.WithAlpha(XeUiPalette.BorderTeal, 170),
                CanBeFocused = false
            };
            ruleChipList = XeUiKit.CreateListBox(new RectTransform(new Vector2(0.96f, 0.92f), ruleHost.RectTransform, Anchor.Center), isHorizontal: true);
            XeRuleChipStrip.ConfigureHorizontalChipStrip(ruleChipList, spacing: 5);
            emptyRuleHint = new GUITextBlock(new RectTransform(new Vector2(0.92f, 0.88f), ruleHost.RectTransform, Anchor.Center),
                TextManager.Get("xe.ui.cabxe.drophint").Fallback("Drop item here to add rule"),
                XeUiPalette.TextMutedGray,
                GUIStyle.SmallFont,
                Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            // Footer (0.20f): single mode toggle checkbox + feedback label
            var footerRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.20f), body.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            var tickHost = new GUIFrame(new RectTransform(new Vector2(0.62f, 1f), footerRow.RectTransform), null)
            {
                CanBeFocused = false
            };

            invertKeepTick = XeUiKit.Init(XeUiKit.CreateTickBox(new RectTransform(Vector2.One, tickHost.RectTransform),
                TextManager.Get("xe.bus.invertkeep").Fallback("Invert"), GUIStyle.SmallFont), _w =>
            {
                _w.ToolTip = TextManager.Get("xe.bus.invertkeep.tip");
                _w.OnSelected = tb =>
                {
                    workingConfig.InvertKeepList = tb.Selected;
                    CommitConfig();
                    return true;
                };
            });
            invertKeepTick.TextBlock.AutoScaleHorizontal = true;

            quotaTicksRow = new GUILayoutGroup(new RectTransform(Vector2.One, tickHost.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.04f
            };

            reclaimUnlistedTick = XeUiKit.Init(XeUiKit.CreateTickBox(new RectTransform(new Vector2(0.48f, 1f), quotaTicksRow.RectTransform),
                TextManager.Get("xe.bus.reclaimunlisted.short").Fallback("Clear Junk"), GUIStyle.SmallFont), _w =>
            {
                _w.ToolTip = TextManager.Get("xe.bus.reclaimunlisted.tip").Fallback("Also reclaim items not in the quota list (off by default)");
                _w.OnSelected = tb =>
                {
                    workingConfig.ReclaimUnlisted = tb.Selected;
                    CommitConfig();
                    return true;
                };
            });
            reclaimUnlistedTick.TextBlock.AutoScaleHorizontal = true;

            restockFromCellsOnlyTick = XeUiKit.Init(XeUiKit.CreateTickBox(new RectTransform(new Vector2(0.48f, 1f), quotaTicksRow.RectTransform),
                TextManager.Get("xe.bus.cellsonly.short").Fallback("Cells Only"), GUIStyle.SmallFont), _w =>
            {
                _w.ToolTip = TextManager.Get("xe.bus.cellsonly.tip").Fallback("Restock only from ME virtual storage cells without pulling from other physical cabinets");
                _w.OnSelected = tb =>
                {
                    workingConfig.RestockFromCellsOnly = tb.Selected;
                    CommitConfig();
                    return true;
                };
            });
            restockFromCellsOnlyTick.TextBlock.AutoScaleHorizontal = true;

            allowLockedBtn = XeUiKit.SquareIconButton(footerRow.RectTransform, XeUiKit.BtnSm,
                XeRuleIconHelper.GetLockIconSprite(locked: true),
                TextManager.Get("xe.bus.allowlocked.tip").Fallback("Multiplayer only: allow automation on this job-locked cabinet"),
                () => { workingConfig.AllowLockedAutomation = !workingConfig.AllowLockedAutomation; CommitConfig(); },
                out allowLockedIcon,
                XeUiPalette.StatusOrange,
                iconScale: 0.72f);
            allowLockedBtn.Visible = false;
            allowLockedBtn.IgnoreLayoutGroups = true;

            feedbackLabel = new GUITextBlock(new RectTransform(new Vector2(0.36f, 1f), footerRow.RectTransform),
                string.Empty, GUIStyle.Green, GUIStyle.SmallFont, Alignment.CenterRight)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            XeUiKit.FlushLayout(popoverFrame, commitVisible: false);
            SyncPopoverVisuals(forceRebuild: true);
            XeUiKit.FlushLayout(popoverFrame, commitVisible: true);
        }

        private static void SwitchMode(bool toPickupOut)
        {
            if (toPickupOut)
            {
                if (workingConfig.Role == XeBusRole.PickupOut) { return; }
                workingConfig.Role = XeBusRole.PickupOut;
                workingConfig.AutoReclaimExcess = true;
                if (string.IsNullOrWhiteSpace(workingConfig.StockQuota) && !string.IsNullOrWhiteSpace(workingConfig.KeepList))
                {
                    var keep = XeTagFilter.ParseKeepList(workingConfig.KeepList);
                    string migrated = string.Empty;
                    for (int i = 0; i < keep.Length; i++)
                    {
                        string tok = keep[i].Token;
                        if (string.IsNullOrWhiteSpace(tok) || !ItemPrefab.Prefabs.ContainsKey(tok.ToIdentifier()))
                        {
                            continue;
                        }
                        int qty = keep[i].MaxCount == int.MaxValue ? 1 : Math.Max(1, keep[i].MaxCount);
                        migrated = XeTagFilter.SetQuotaCount(migrated, tok, qty);
                    }
                    if (!string.IsNullOrEmpty(migrated))
                    {
                        workingConfig.StockQuota = migrated;
                    }
                }
                CommitConfig();
            }
            else
            {
                if (workingConfig.Role != XeBusRole.PickupOut) { return; }
                workingConfig.Role = XeBusRole.Storage;
                if (string.IsNullOrWhiteSpace(workingConfig.KeepList) && !string.IsNullOrWhiteSpace(workingConfig.StockQuota))
                {
                    var quota = XeTagFilter.ParseStockQuota(workingConfig.StockQuota);
                    string migrated = string.Empty;
                    for (int i = 0; i < quota.Length; i++)
                    {
                        migrated = XeTagFilter.SetKeepRuleCount(migrated, quota[i].Identifier.Value, Math.Max(1, quota[i].TargetCount));
                    }
                    if (!string.IsNullOrEmpty(migrated))
                    {
                        workingConfig.KeepList = migrated;
                    }
                }
                CommitConfig();
            }
        }

        private static void PositionPopoverNearCabinet()
        {
            if (popoverFrame == null) { return; }
            var rect = activeContainer?.GuiFrame?.Rect ?? Rectangle.Empty;
            XeVanillaMachineUiHelper.PositionPopoverNearRect(popoverFrame, rect);
        }

        private static void SyncPopoverVisuals(bool forceRebuild)
        {
            if (popoverFrame == null) { return; }
            bool isPickup = workingConfig.Role == XeBusRole.PickupOut;

            if (modeKeepBtn != null) { modeKeepBtn.Selected = !isPickup; }
            if (modeQuotaBtn != null) { modeQuotaBtn.Selected = isPickup; }
            if (quotaTicksRow != null) { quotaTicksRow.Visible = isPickup; }
            if (reclaimUnlistedTick != null) { reclaimUnlistedTick.Selected = workingConfig.ReclaimUnlisted; }
            if (restockFromCellsOnlyTick != null) { restockFromCellsOnlyTick.Selected = workingConfig.RestockFromCellsOnly; }
            if (invertKeepTick != null) { invertKeepTick.Visible = !isPickup; invertKeepTick.Selected = workingConfig.InvertKeepList; }
            if (allowLockedBtn != null)
            {
                bool showLock = !Authority.IsSingleplayer && activeContainer != null && XePermissionGuard.HasJobOrNonPlainIdCardLock(activeContainer);
                allowLockedBtn.Visible = showLock; allowLockedBtn.IgnoreLayoutGroups = !showLock;
                if (showLock)
                {
                    bool allowed = workingConfig.AllowLockedAutomation, canToggle = XePermissionGuard.CanAccessContainer(activeContainer, Character.Controlled);
                    allowLockedBtn.Enabled = canToggle;
                    if (allowLockedIcon != null) { allowLockedIcon.Sprite = XeRuleIconHelper.GetLockIconSprite(!allowed); }
                    XeUiKit.SetIconButtonState(allowLockedBtn, allowLockedIcon, allowed, XeRuleIconHelper.AllowColor, XeUiPalette.StatusOrange);
                    allowLockedBtn.ToolTip = TextManager.Get(allowed ? "xe.bus.allowlocked.on" : "xe.bus.allowlocked.off").Fallback(allowed ? "Locked Auto: ON" : "Locked Auto: OFF").Value + "\n" + TextManager.Get(canToggle ? "xe.bus.allowlocked.tip" : "xe.bus.allowlocked.denied").Fallback("Requires this cabinet's ID card to change").Value;
                }
            }

            string ruleSig = $"{isPickup}|{workingConfig.StockQuota}|{workingConfig.KeepList}";
            if ((forceRebuild || !string.Equals(ruleSig, lastRuleSig, StringComparison.Ordinal)) && ruleChipList != null)
            {
                lastRuleSig = ruleSig;
                RebuildRuleChipList(isPickup);
            }
        }

        private static void RebuildRuleChipList(bool isPickup)
        {
            if (ruleChipList == null) { return; }
            ruleChipList.ClearChildren();
            ruleChipList.UpdateDimensions();
            int size = XeRuleChipStrip.ComputeChipSize(ruleChipList, minPx: 36, maxPx: 46, verticalInsetPx: 6);

            if (isPickup)
            {
                var parsed = XeTagFilter.ParseStockQuota(workingConfig.StockQuota);
                if (emptyRuleHint != null) { emptyRuleHint.Visible = parsed.Length == 0; }
                for (int i = 0; i < parsed.Length; i++)
                {
                    AddRuleSlot(size, parsed[i].Identifier.Value, parsed[i].TargetCount, isQuota: true);
                }
            }
            else
            {
                var parsed = XeTagFilter.ParseKeepList(workingConfig.KeepList);
                if (emptyRuleHint != null) { emptyRuleHint.Visible = parsed.Length == 0; }
                for (int i = 0; i < parsed.Length; i++)
                {
                    AddRuleSlot(size, parsed[i].Token, parsed[i].MaxCount, isQuota: false);
                }
            }
            XeUiKit.FlushListBox(ruleChipList, 0f);
        }

        private static void AddRuleSlot(int size, string token, int count, bool isQuota)
        {
            if (ruleChipList == null) { return; }
            XeRuleChipStrip.AddCountChip(
                ruleChipList,
                size,
                token,
                count,
                isQuota,
                onPrimaryClick: () =>
                {
                    if (PlayerInput.IsShiftDown())
                    {
                        AdjustRuleCount(token, 0, isQuota, remove: true);
                    }
                    else if (PlayerInput.IsCtrlDown())
                    {
                        AdjustRuleCount(token, -1, isQuota, remove: false);
                    }
                    else
                    {
                        AdjustRuleCount(token, 1, isQuota, remove: false);
                    }
                });
        }

        private static void AdjustRuleCount(string token, int delta, bool isQuota, bool remove)
        {
            if (isQuota)
            {
                int cur = 0;
                var parsed = XeTagFilter.ParseStockQuota(workingConfig.StockQuota);
                for (int i = 0; i < parsed.Length; i++)
                {
                    if (string.Equals(parsed[i].Identifier.Value, token, StringComparison.OrdinalIgnoreCase)) { cur = parsed[i].TargetCount; break; }
                }
                workingConfig.StockQuota = XeTagFilter.SetQuotaCount(workingConfig.StockQuota, token, remove ? 0 : Math.Max(0, cur + delta));
            }
            else
            {
                int cur = 0;
                var parsed = XeTagFilter.ParseKeepList(workingConfig.KeepList);
                for (int i = 0; i < parsed.Length; i++)
                {
                    if (string.Equals(parsed[i].Token, token, StringComparison.OrdinalIgnoreCase)) { cur = parsed[i].MaxCount; break; }
                }
                int next = remove ? 0 : (cur == int.MaxValue ? (delta < 0 ? 1 : int.MaxValue) : Math.Max(0, cur + delta));
                workingConfig.KeepList = XeTagFilter.SetKeepRuleCount(workingConfig.KeepList, token, next);
            }
            CommitConfig();
        }

        private static void OnRemoteBusConfigSynced(ushort busId, XeBusConfig config, ushort[] _)
        {
            if (!IsOpen || busId != activeCabinetId || config == null) { return; }
            workingConfig = config.Clone();
            lastCommittedConfig = config.Clone();
            lastRuleSig = string.Empty;
            SyncPopoverVisuals(forceRebuild: true);
        }

        private static void CommitConfig()
        {
            if (activeCabinetId == 0) { return; }
            ushort cabId = activeCabinetId;
            var prevConfig = lastCommittedConfig?.Clone();
            lastCommittedConfig = workingConfig.Clone();
            XeCommandBus.RequestUpdateBusConfig(cabId, workingConfig.Clone(), Character.Controlled, sourceTerminalId: 0);
            SyncPopoverVisuals(forceRebuild: false);
            if (prevConfig != null)
            {
                XeToastOverlay.SuppressNextServerOkEcho();
                XeToastOverlay.Show(
                    TextManager.Get("xe.rule.saved").Fallback("Cabinet rule updated").Value,
                    XeToastTone.Undoable,
                    () =>
                    {
                        if (activeCabinetId == cabId)
                        {
                            workingConfig = prevConfig.Clone();
                            lastCommittedConfig = prevConfig.Clone();
                            lastRuleSig = string.Empty;
                            SyncPopoverVisuals(forceRebuild: true);
                        }
                        XeCommandBus.RequestUpdateBusConfig(cabId, prevConfig.Clone(), Character.Controlled, sourceTerminalId: 0);
                    });
            }
        }

        private static void OnItemDropped(Identifier itemId)
        {
            if (activeCabinetId == 0 || itemId.IsEmpty) { return; }
            AdjustRuleCount(itemId.Value, 1, workingConfig.Role == XeBusRole.PickupOut, remove: false);
        }

        public static void HandleUpdate(float deltaTime, Character character)
        {
            if (!IsOpen || popoverFrame == null) { return; }

            if (!XeRuntime.IsActiveGameplayContext() ||
                character == null || character != Character.Controlled ||
                character.Removed || character.IsDead ||
                activeContainer?.Item == null || activeContainer.Item.Removed ||
                !(character.SelectedItem == activeContainer.Item ||
                  character.SelectedSecondaryItem == activeContainer.Item ||
                  XenoEnergistics.Network.SubmarineBoundaryGuard.IsLinkedSideBySideOpen(character, activeContainer.Item)) ||
                PlayerInput.KeyHit(Keys.Escape))
            {
                ClosePopup();
                return;
            }

            if (popoverJustOpened)
            {
                popoverJustOpened = false;
            }
            else if (PlayerInput.PrimaryMouseButtonClicked() &&
                     !popoverFrame.Rect.Contains(PlayerInput.MousePosition) &&
                     !(HeaderStates.TryGetValue(activeContainer, out var hs) && hs.XeButton != null && hs.XeButton.Rect.Contains(PlayerInput.MousePosition)))
            {
                ClosePopup();
                return;
            }

            if (XeDragDropBridge.IsDraggingValidItem)
            {
                XeDragDropBridge.SetActiveGhostDropZone(popoverFrame.Rect, OnItemDropped);
            }

            // MouseWheel ±1 over any rule icon chip (only scan child buttons when scrolling)
            hoveredRuleToken = string.Empty;
            if (ruleChipList != null && PlayerInput.ScrollWheelSpeed != 0)
            {
                foreach (var btn in ruleChipList.Content.GetAllChildren<GUIButton>())
                {
                    if (btn != null && btn.Visible && btn.UserData is string tok && btn.Rect.Contains(PlayerInput.MousePosition))
                    {
                        hoveredRuleToken = tok;
                        break;
                    }
                }
                if (!string.IsNullOrEmpty(hoveredRuleToken))
                {
                    int wheelDelta = PlayerInput.ScrollWheelSpeed > 0 ? 1 : -1;
                    AdjustRuleCount(hoveredRuleToken, wheelDelta, workingConfig.Role == XeBusRole.PickupOut, remove: false);
                }
            }

            if (feedbackLabel != null && feedbackUntil > 0 && Timing.TotalTime >= feedbackUntil)
            {
                feedbackLabel.Text = string.Empty;
                feedbackUntil = 0;
            }

            SyncPopoverVisuals(forceRebuild: false);
            popoverFrame.UpdateManually(deltaTime);
        }

        public static void HandleAddToGUIUpdateList(Character character)
        {
            if (!IsOpen || popoverFrame == null) { return; }
            popoverFrame.AddToGUIUpdateList(order: 10);
        }

        public static void HandleDraw(SpriteBatch spriteBatch)
        {
            // Popover Frame + children are drawn atomically by GUI.Draw via AddToGUIUpdateList(order: 10)
            // so the outer frame is never buried behind linked side-by-side item windows.
        }

        private static void EnsureSubscribed()
        {
            if (!subscribed)
            {
                XeCommandBus.OnCommandFeedback -= OnCommandFeedback;
                XeCommandBus.OnCommandFeedback += OnCommandFeedback;
                ClientMessenger.OnBusConfigSynced -= OnRemoteBusConfigSynced;
                ClientMessenger.OnBusConfigSynced += OnRemoteBusConfigSynced;
                subscribed = true;
            }
        }

        private static void OnCommandFeedback(ushort entityId, XeCommandResult result)
        {
            if (entityId != activeCabinetId || feedbackLabel == null) { return; }
            if (!result.Success && activeCabinetId != 0 && TryResolveLinkedConfig(activeCabinetId, out var reverted))
            {
                workingConfig = reverted.Clone();
                lastCommittedConfig = reverted.Clone();
                lastRuleSig = string.Empty;
                SyncPopoverVisuals(forceRebuild: true);
            }
            feedbackLabel.Text = TerminalViewModel.FormatFeedback(result);
            feedbackLabel.TextColor = result.Success ? GUIStyle.Green : GUIStyle.Red;
            feedbackUntil = Timing.TotalTime + 2.5;
        }
    }
}
#endif
