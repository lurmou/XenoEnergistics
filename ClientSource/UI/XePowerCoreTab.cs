#if CLIENT
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using XenoEnergistics.Power;
using XenoEnergistics.Protocol;
using XenoEnergistics.Rendering;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace XenoEnergistics.UI
{
    /// <summary>
    /// Dedicated terminal tab ("Power &amp; Core") combining:
    /// - Energy Matrix gauge &amp; drive-containing-cell locator (Click + Hold-to-Pan)
    /// - Native 90s 3-curve oscilloscope trend graph with status headline
    /// - Unified Core &amp; Wireless Power Card (Mk tier, wireless load/cap, UPS, mode/reserve/charge/delay, visual Crew &amp; Job permissions)
    /// - Filterable Wireless Ship Power Grid device manager with wired-pending detection &amp; Hold-to-Pan locate
    /// </summary>
    public sealed class XePowerCoreTab
    {
        private static readonly string[] PreferredVanillaJobOrder =
        {
            "captain",
            "engineer",
            "mechanic",
            "medicaldoctor",
            "securityofficer",
            "assistant"
        };

        private readonly ushort terminalId;
        private readonly List<XePowerTrendSample> trendBuffer = new(XePowerTrendHistory.MaxSamples);
        private readonly List<(GUIButton Button, ushort EntityId)> locateButtons = new();
        private readonly List<ushort> energyCellDriveIds = new();

        private XeNetGridDirectorySync? currentDirectory;
        private bool directoryRequested;
        private double nextLiveRefreshTime;
        private int tierFilter = -1; // -1=All, 0=Critical, 1=Standard, 2=Low
        private string deviceSearchQuery = string.Empty;
        private string deviceRoomFilter = string.Empty;
        private bool roomPopoverJustOpened;
        private bool bulkPopoverJustOpened;
        private bool isEditingTags;
        private bool isSyncingDropdowns;
        private ushort loadedCtrlId;
        private float workingRestartDelay = 5f;
        private string workingStorageTags = string.Empty;
        private string workingAdminTags = string.Empty;
        private string workingCraftTags = string.Empty;
        private string lastDeviceListSignature = string.Empty;

        // Visual Permission Picker state: 0 = closed, 1 = admin tags, 2 = craft tags, 3 = storage access tags
        private int activePermSlot;
        private string lastCrewSignature = string.Empty;
        private string lastJobsSignature = string.Empty;

        // Summary & Matrix UI
        private GUITextBlock? matrixSummaryLabel;
        private GUIButton? locateMatrixBtn;
        private GUIProgressBar? matrixBar;
        private GUITextBlock? matrixBarLabel;

        // Trend Graph UI
        private GUITextBlock? trendStatusLabel;
        private GUICustomComponent? trendLegendComp;
        private GUICustomComponent? trendGraphComp;

        // Unified Core & Wireless Power Card UI
        private GUITextBlock? ctrlTitleLabel;
        private GUITextBlock? ctrlWirelessCapLabel;
        private GUITextBlock? ctrlUpsLabel;
        private GUIButton? locateCtrlBtn;
        private GUIButton? hubModeXeBtn;
        private GUIButton? hubModePeakBtn;
        private GUIButton? hubModeFullBtn;
        private GUIImage? hubModeXeIcon;
        private GUIImage? hubModePeakIcon;
        private GUIImage? hubModeFullIcon;
        private GUITextBlock? hubModeXeLabel;
        private GUITextBlock? hubModePeakLabel;
        private GUITextBlock? hubModeFullLabel;
        private GUITextBlock? coreParamsSummaryLabel;
        private GUIButton? coreSettingsBtn;
        private GUIFrame? coreSettingsBackdrop;
        private GUITextBlock? hubReserveValueLabel;
        private GUIScrollBar? hubReserveSlider;
        private GUIButton? hubGridChargeToggleBtn;
        private GUIImage? hubGridChargeToggleIcon;
        private GUITextBlock? hubChargeCapValueLabel;
        private GUIScrollBar? hubChargeCapSlider;
        private float lastNonZeroChargeCap = 1.0f;
        private GUITextBlock? ctrlDelayValueLabel;
        private GUIScrollBar? ctrlDelaySlider;
        private bool isSyncingSliders;

        private GUITextBlock? storagePermSummaryLabel;
        private GUITextBlock? adminPermSummaryLabel;
        private GUITextBlock? craftPermSummaryLabel;
        private GUIButton? storagePermEditBtn;
        private GUIButton? adminPermEditBtn;
        private GUIButton? craftPermEditBtn;

        private GUIFrame? permOverlayBackdrop;
        private GUITextBlock? permPickerTitleLabel;
        private GUITickBox? permOpenAllTick;
        private GUIListBox? jobListBox;
        private readonly List<(string JobId, GUITickBox Tick)> jobChipTicks = new();
        private GUIListBox? crewListBox;
        private GUITextBlock? crewEmptyLabel;
        private GUITextBox? customPermBox;

        // Wireless Power Grid UI
        private GUIFrame? wirelessLampHoverHost;
        private GUITickBox? wirelessLamp;
        private GUITextBlock? wirelessEmaLabel;
        private GUIDropDown? profileDropDown;
        private GUIDropDown? tierFilterDropDown;
        private GUIButton? bulkActionBtn;
        private GUIFrame? bulkActionPopover;
        private GUITextBox? deviceSearchBox;
        private GUILayoutGroup? roomFilterHost;
        private GUIButton? roomFilterBtn;
        private GUIImage? roomFilterIcon;
        private GUIButton? roomFilterClearBtn;
        private GUIFrame? roomPickerPopover;
        private XeSubmarineMinimapWidget? roomPickerMap;
        private sealed class DeviceRowRefs
        {
            public ushort EntityId;
            public GUITickBox Lamp = null!;
            public GUITextBlock TitleBlock = null!;
            public GUITextBlock SubBlock = null!;
            public GUIButton TierBtn = null!;
            public XePowerPriorityTier CurrentTier;
        }

        private readonly List<DeviceRowRefs> deviceRowCache = new();
        private string lastDeviceStructureSignature = string.Empty;
        private GUIListBox? deviceListBox;
        private GUITextBlock? emptyDeviceLabel;

        public XePowerCoreTab(ushort terminalId)
        {
            this.terminalId = terminalId;
        }

        public void Build(GUIFrame root)
        {
            Cleanup();
            root.ClearChildren();
            locateButtons.Clear();
            deviceRowCache.Clear();
            jobChipTicks.Clear();
            lastDeviceListSignature = string.Empty;
            lastDeviceStructureSignature = string.Empty;
            lastCrewSignature = string.Empty;
            lastJobsSignature = string.Empty;
            activePermSlot = 0;
            roomPopoverJustOpened = false;
            bulkPopoverJustOpened = false;
            nextLiveRefreshTime = 0;

            var split = new GUILayoutGroup(new RectTransform(Vector2.One, root.RectTransform), isHorizontal: true, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };

            BuildLeftColumn(split);
            BuildRightColumn(split);
            BuildBulkActionPopover(root);
            BuildRoomPickerPopover(root);
            BuildCoreSettingsOverlay(root);
            BuildPermissionModalOverlay(root);
        }

        public void Cleanup()
        {
            roomPickerMap?.Cleanup();
            roomPickerMap = null;
            roomPickerPopover = null;
            bulkActionPopover = null;
            coreSettingsBackdrop = null;
        }

        public void OnTabActivated()
        {
            ClosePermissionPicker();
            CloseCoreSettingsOverlay();
            CloseRoomPickerPopover();
            CloseBulkActionPopover();
            bool firstOpen = !directoryRequested;
            directoryRequested = true;
            nextLiveRefreshTime = 0;
            if (firstOpen)
            {
                lastDeviceListSignature = string.Empty;
            }
            XeCommandBus.RequestGridDirectory(terminalId);
            RefreshLive(forceSyncControls: firstOpen);
        }

        public void ApplyDirectory(XeNetGridDirectorySync sync)
        {
            if (sync.TerminalId != terminalId) { return; }
            currentDirectory = sync;
            RefreshLive(forceSyncControls: !isEditingTags && activePermSlot == 0);
        }

        public void RefreshIfNeeded()
        {
            if (bulkActionPopover != null && bulkActionPopover.Visible)
            {
                if (bulkPopoverJustOpened)
                {
                    bulkPopoverJustOpened = false;
                }
                else if (PlayerInput.PrimaryMouseButtonClicked() || PlayerInput.SecondaryMouseButtonClicked())
                {
                    Vector2 mouse = PlayerInput.MousePosition;
                    bool insidePopover = bulkActionPopover.Rect.Contains(mouse);
                    bool insideButton = bulkActionBtn != null && bulkActionBtn.Rect.Contains(mouse);
                    if (!insidePopover && !insideButton)
                    {
                        CloseBulkActionPopover();
                    }
                }
            }

            if (roomPickerPopover != null && roomPickerPopover.Visible)
            {
                if (roomPopoverJustOpened)
                {
                    roomPopoverJustOpened = false;
                }
                else if (PlayerInput.PrimaryMouseButtonClicked() || PlayerInput.SecondaryMouseButtonClicked())
                {
                    Vector2 mouse = PlayerInput.MousePosition;
                    bool insidePopover = roomPickerPopover.Rect.Contains(mouse);
                    bool insideButton = roomFilterHost != null && roomFilterHost.Rect.Contains(mouse);
                    if (!insidePopover && !insideButton)
                    {
                        CloseRoomPickerPopover();
                    }
                }
            }

            if (!directoryRequested)
            {
                OnTabActivated();
                return;
            }

            double now = Timing.TotalTime;
            if (now >= nextLiveRefreshTime)
            {
                nextLiveRefreshTime = now + 0.35;
                if (Authority.IsServerAuthority)
                {
                    currentDirectory = XeCommandBus.BuildGridDirectory(terminalId);
                }
                RefreshLive(forceSyncControls: !isEditingTags && activePermSlot == 0);
            }
        }

        private void BuildLeftColumn(GUILayoutGroup split)
        {
            var leftFrame = new GUIFrame(new RectTransform(new Vector2(0.55f, 1f), split.RectTransform), "InnerFrameDark");
            var leftCol = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.96f), leftFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };

            // 1) Energy Matrix Card (0.14)
            var matrixFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.14f), leftCol.RectTransform), "InnerFrameDark");
            var matrixCol = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.88f), matrixFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.08f
            };

            var matrixHdr = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.48f), matrixCol.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.22f, 1f), matrixHdr.RectTransform), TextManager.Get("xe.power.matrix").Fallback("XE Energy Matrix"), Color.LightGreen, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                ToolTip = TextManager.Get("xe.tip.matrix"),
                AutoScaleHorizontal = true
            };
            matrixSummaryLabel = new GUITextBlock(new RectTransform(new Vector2(0.70f, 1f), matrixHdr.RectTransform), string.Empty, GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                ToolTip = TextManager.Get("xe.tip.matrix"),
                AutoScaleHorizontal = true
            };
            locateMatrixBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.96f, 0.96f), matrixHdr.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.LocateTarget),
                TextManager.Get("xe.tip.locate"),
                LocateEnergyCellDrives,
                out _,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.76f);
            XeCabinetLocatorOverlay.AttachHoldPanMulti(
                locateMatrixBtn,
                FindEnergyCellDriveIds,
                () => TextManager.Get("xe.power.matrix").Fallback("XE Energy Matrix").Value);

            matrixBar = new GUIProgressBar(new RectTransform(new Vector2(1f, 0.44f), matrixCol.RectTransform), 0f, GUIStyle.ColorInventoryFull);
            matrixBarLabel = new GUITextBlock(new RectTransform(Vector2.One, matrixBar.RectTransform, Anchor.Center), string.Empty, Color.White, GUIStyle.SmallFont, Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            // 2) Native 90s 3-Curve Trend Chart (0.38)
            var trendFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.38f), leftCol.RectTransform), "InnerFrameDark");
            var trendCol = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.94f), trendFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.03f
            };
            var trendTop = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.14f), trendCol.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.32f, 1f), trendTop.RectTransform), TextManager.Get("xe.power.trend.title").Fallback("90s Power Trend"), GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            trendStatusLabel = new GUITextBlock(new RectTransform(new Vector2(0.22f, 1f), trendTop.RectTransform), string.Empty, GUIStyle.Green, GUIStyle.SmallFont, Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            trendLegendComp = new GUICustomComponent(new RectTransform(new Vector2(0.46f, 1f), trendTop.RectTransform), DrawTrendLegend, null)
            {
                ToolTip = TextManager.Get("xe.power.trend.legend"),
                CanBeFocused = true,
                HoverCursor = CursorState.Default
            };

            trendGraphComp = new GUICustomComponent(new RectTransform(new Vector2(1f, 0.84f), trendCol.RectTransform), DrawTrendGraph, null)
            {
                ToolTip = TextManager.Get("xe.power.trend.legend"),
                CanBeFocused = true,
                HoverCursor = CursorState.Default
            };

            // 3) Unified Core & Wireless Power Card (0.46)
            var ctrlFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.46f), leftCol.RectTransform), "InnerFrameDark");
            var ctrlCol = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.94f), ctrlFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.024f
            };

            // Header Row 1: Controller Mk.I/II/III (Room) · Modules | Locate
            var ctrlHdr = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.135f), ctrlCol.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            ctrlTitleLabel = new GUITextBlock(new RectTransform(new Vector2(0.90f, 1f), ctrlHdr.RectTransform), TextManager.Get("xe.power.nocontroller").Fallback("No Controller"), Color.LightGoldenrodYellow, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                Padding = Vector4.Zero,
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            locateCtrlBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.96f, 0.96f), ctrlHdr.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.LocateTarget),
                TextManager.Get("xe.tip.locate"),
                () =>
                {
                    var ctrl = FindPrimaryController();
                    if (ctrl?.Item != null && !ctrl.Item.Removed)
                    {
                        LocateEntity(ctrl.Item.ID);
                    }
                },
                out _,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.76f);
            XeCabinetLocatorOverlay.AttachHoldPan(
                locateCtrlBtn,
                () => FindPrimaryController()?.Item?.ID ?? 0,
                () =>
                {
                    var ctrl = FindPrimaryController();
                    return ctrl?.Item != null ? $"{ctrl.Item.Name} ({GetRoomName(ctrl.Item.ID)})" : string.Empty;
                });

            // Header Row 2: Wireless Capacity | UPS Battery Status
            var ctrlSubHdr = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.115f), ctrlCol.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            ctrlWirelessCapLabel = new GUITextBlock(new RectTransform(new Vector2(0.58f, 1f), ctrlSubHdr.RectTransform), string.Empty, Color.LightCyan, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                Padding = Vector4.Zero,
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            ctrlUpsLabel = new GUITextBlock(new RectTransform(new Vector2(0.40f, 1f), ctrlSubHdr.RectTransform), string.Empty, new Color(165, 182, 188, 255), GUIStyle.SmallFont, Alignment.CenterRight)
            {
                Padding = Vector4.Zero,
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var coreBody = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.72f), ctrlCol.RectTransform), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.032f
            };

            // Row A: Energy Modes (3-way primary control)
            var modeRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.19f), coreBody.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            hubModeXeBtn = MakeHubModeBtn(modeRow, XePowerHubMode.XeOnly, XeUiIcon.PowerXeOnly, "xe.powerhub.mode.xeonly", "XE Only", "xe.tip.powermode.onlyxe", out hubModeXeIcon, out hubModeXeLabel);
            hubModePeakBtn = MakeHubModeBtn(modeRow, XePowerHubMode.PeakShave, XeUiIcon.PowerPeakShave, "xe.powerhub.mode.peakshave", "Peak Shave", "xe.tip.powermode.peakshave", out hubModePeakIcon, out hubModePeakLabel);
            hubModeFullBtn = MakeHubModeBtn(modeRow, XePowerHubMode.FullEmergency, XeUiIcon.PowerFullBackup, "xe.powerhub.mode.fullemergency", "Full Backup", "xe.tip.powermode.emergency", out hubModeFullIcon, out hubModeFullLabel);

            // Row B: Compact Core Parameters Summary + Settings Modal Button
            var paramRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.18f), coreBody.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.24f, 1f), paramRow.RectTransform), TextManager.Get("xe.power.coreparams").Fallback("Core Params"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                ToolTip = TextManager.Get("xe.power.coreparams.tip"),
                AutoScaleHorizontal = true
            };
            coreParamsSummaryLabel = new GUITextBlock(new RectTransform(new Vector2(0.66f, 1f), paramRow.RectTransform), "15% · 100% · 5s", GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                ToolTip = TextManager.Get("xe.power.coreparams.tip"),
                AutoScaleHorizontal = true
            };
            coreSettingsBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.96f, 0.96f), paramRow.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetSettingsGearSprite(),
                $"{TextManager.Get("xe.power.coresettings.btn").Fallback("Settings").Value}\n{TextManager.Get("xe.power.coreparams.tip").Value}",
                OpenCoreSettingsOverlay,
                out _,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.74f);

            // Row C: Storage Access Permission Summary + Visual Picker Button
            var storageRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.18f), coreBody.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.24f, 1f), storageRow.RectTransform), TextManager.Get("xe.ui.controller.storagetags").Fallback("Storage Auth"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                ToolTip = TextManager.Get("xe.tip.perms"),
                AutoScaleHorizontal = true
            };
            storagePermSummaryLabel = new GUITextBlock(new RectTransform(new Vector2(0.66f, 1f), storageRow.RectTransform), string.Empty, Color.LightCyan, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            storagePermEditBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.96f, 0.96f), storageRow.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetEditPencilSprite(),
                $"{TextManager.Get("xe.perm.btn").Fallback("Permissions").Value}\n{TextManager.Get("xe.tip.perms").Value}",
                () => OpenPermissionPicker(3),
                out _,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.72f);

            // Row D: Admin Permission Summary + Visual Picker Button
            var adminRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.18f), coreBody.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.24f, 1f), adminRow.RectTransform), TextManager.Get("xe.ui.controller.admintags").Fallback("Manage Auth"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                ToolTip = TextManager.Get("xe.tip.perms"),
                AutoScaleHorizontal = true
            };
            adminPermSummaryLabel = new GUITextBlock(new RectTransform(new Vector2(0.66f, 1f), adminRow.RectTransform), string.Empty, Color.LightCyan, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            adminPermEditBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.96f, 0.96f), adminRow.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetEditPencilSprite(),
                $"{TextManager.Get("xe.perm.btn").Fallback("Permissions").Value}\n{TextManager.Get("xe.tip.perms").Value}",
                () => OpenPermissionPicker(1),
                out _,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.72f);

            // Row E: Craft Permission Summary + Visual Picker Button
            var craftRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.18f), coreBody.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.24f, 1f), craftRow.RectTransform), TextManager.Get("xe.ui.controller.crafttags").Fallback("Craft Auth"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                ToolTip = TextManager.Get("xe.tip.perms"),
                AutoScaleHorizontal = true
            };
            craftPermSummaryLabel = new GUITextBlock(new RectTransform(new Vector2(0.66f, 1f), craftRow.RectTransform), string.Empty, Color.LightCyan, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            craftPermEditBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.96f, 0.96f), craftRow.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetEditPencilSprite(),
                $"{TextManager.Get("xe.perm.btn").Fallback("Permissions").Value}\n{TextManager.Get("xe.tip.perms").Value}",
                () => OpenPermissionPicker(2),
                out _,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.72f);
        }

        private void BuildCoreSettingsOverlay(GUIFrame root)
        {
            coreSettingsBackdrop = new GUIFrame(new RectTransform(Vector2.One, root.RectTransform), style: null, color: Color.Black * 0.65f)
            {
                Visible = false,
                IgnoreLayoutGroups = true,
                CanBeFocused = true
            };

            var modal = new GUIFrame(new RectTransform(new Vector2(0.58f, 0.44f), coreSettingsBackdrop.RectTransform, Anchor.Center), "GUIFrame")
            {
                CanBeFocused = true
            };
            new GUIFrame(new RectTransform(new Vector2(0.984f, 0.968f), modal.RectTransform, Anchor.Center), null)
            {
                Color = new Color(11, 18, 22, 250),
                CanBeFocused = false
            };

            var col = new GUILayoutGroup(new RectTransform(new Vector2(0.93f, 0.88f), modal.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.055f
            };

            var hdr = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.18f), col.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.86f, 1f), hdr.RectTransform), TextManager.Get("xe.power.coresettings.title").Fallback("Core Energy & Restart Parameters"), Color.LightGoldenrodYellow, GUIStyle.SubHeadingFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            new GUIButton(new RectTransform(new Vector2(0.84f, 0.84f), hdr.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight), string.Empty, Alignment.Center, "GUICancelButton")
            {
                ToolTip = TextManager.Get("xe.perm.close").Fallback("Close"),
                OnClicked = (_, _) =>
                {
                    CloseCoreSettingsOverlay();
                    return true;
                }
            };

            // Row 1: Reserve %
            var resRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.21f), col.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.26f, 1f), resRow.RectTransform), TextManager.Get("xe.powerhub.reserve").Fallback("Reserve"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                ToolTip = TextManager.Get("xe.tip.reserve"),
                AutoScaleHorizontal = true
            };
            hubReserveSlider = new GUIScrollBar(new RectTransform(new Vector2(0.56f, 0.56f), resRow.RectTransform, Anchor.CenterLeft), 0.12f, null, "GUISlider")
            {
                Range = new Vector2(0f, 80f),
                Step = 5f / 80f,
                ToolTip = TextManager.Get("xe.tip.reserve"),
                OnMoved = (sb, _) =>
                {
                    if (isSyncingSliders) { return true; }
                    int pct = Math.Clamp((int)MathF.Round(sb.BarScrollValue / 5f) * 5, 0, 80);
                    if (hubReserveValueLabel != null) { hubReserveValueLabel.Text = $"{pct}%"; }
                    var ctrl = FindPrimaryController();
                    if (ctrl?.Item != null && Math.Abs(ctrl.ReserveRatio - pct / 100f) > 0.004f)
                    {
                        XeCommandBus.RequestUpdatePowerHubMode(ctrl.Item.ID, ctrl.HubMode, Character.Controlled, terminalId, pct / 100f, ctrl.ChargeRateLimitRatio);
                    }
                    return true;
                }
            };
            hubReserveValueLabel = new GUITextBlock(new RectTransform(new Vector2(0.15f, 1f), resRow.RectTransform), "15%", GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.CenterRight)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            // Row 2: Grid Charge Policy (Pause/Resume + Cap 0%..100%)
            var capRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.21f), col.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.26f, 1f), capRow.RectTransform), TextManager.Get("xe.powerhub.chargecap").Fallback("Chg Cap"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                ToolTip = TextManager.Get("xe.tip.chargecap"),
                AutoScaleHorizontal = true
            };
            hubGridChargeToggleBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.62f, 0.62f), capRow.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ActionPause),
                TextManager.Get("xe.tip.chargepause"),
                () =>
                {
                    var ctrl = FindPrimaryController();
                    if (ctrl?.Item == null) { return; }
                    float nextCap;
                    if (ctrl.ChargeRateLimitRatio > 0.001f)
                    {
                        lastNonZeroChargeCap = Math.Clamp(ctrl.ChargeRateLimitRatio, 0.10f, 1.0f);
                        nextCap = 0f;
                    }
                    else
                    {
                        nextCap = Math.Clamp(lastNonZeroChargeCap, 0.10f, 1.0f);
                    }
                    XeCommandBus.RequestUpdatePowerHubMode(ctrl.Item.ID, ctrl.HubMode, Character.Controlled, terminalId, ctrl.ReserveRatio, nextCap);
                    RefreshLive(forceSyncControls: false);
                },
                out hubGridChargeToggleIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.62f);
            hubChargeCapSlider = new GUIScrollBar(new RectTransform(new Vector2(0.365f, 0.56f), capRow.RectTransform, Anchor.CenterLeft), 0.12f, null, "GUISlider")
            {
                Range = new Vector2(0f, 100f),
                Step = 10f / 100f,
                ToolTip = TextManager.Get("xe.tip.chargecap"),
                OnMoved = (sb, _) =>
                {
                    if (isSyncingSliders) { return true; }
                    int pct = Math.Clamp((int)MathF.Round(sb.BarScrollValue / 10f) * 10, 0, 100);
                    if (pct > 0) { lastNonZeroChargeCap = pct / 100f; }
                    if (hubChargeCapValueLabel != null)
                    {
                        hubChargeCapValueLabel.Text = pct == 0
                            ? TextManager.Get("xe.powerhub.chargeoff").Fallback("Off").Value
                            : $"{pct}%";
                        hubChargeCapValueLabel.TextColor = pct == 0 ? GUIStyle.Orange : GUIStyle.TextColorBright;
                    }
                    var ctrl = FindPrimaryController();
                    if (ctrl?.Item != null && Math.Abs(ctrl.ChargeRateLimitRatio - pct / 100f) > 0.004f)
                    {
                        XeCommandBus.RequestUpdatePowerHubMode(ctrl.Item.ID, ctrl.HubMode, Character.Controlled, terminalId, ctrl.ReserveRatio, pct / 100f);
                    }
                    return true;
                }
            };
            hubChargeCapValueLabel = new GUITextBlock(new RectTransform(new Vector2(0.15f, 1f), capRow.RectTransform), "100%", GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.CenterRight)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            // Row 3: Restart Delay
            var delayRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.21f), col.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.26f, 1f), delayRow.RectTransform), TextManager.Get("xe.ui.controller.restartdelay").Fallback("Heavy Restart Delay"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                ToolTip = TextManager.Get("xe.tip.restartdelay"),
                AutoScaleHorizontal = true
            };
            ctrlDelaySlider = new GUIScrollBar(new RectTransform(new Vector2(0.56f, 0.56f), delayRow.RectTransform, Anchor.CenterLeft), 0.12f, null, "GUISlider")
            {
                Range = new Vector2(0f, 30f),
                Step = 1f / 30f,
                ToolTip = TextManager.Get("xe.tip.restartdelay"),
                OnMoved = (sb, _) =>
                {
                    if (isSyncingSliders) { return true; }
                    float sec = Math.Clamp(MathF.Round(sb.BarScrollValue), 0f, 30f);
                    if (Math.Abs(workingRestartDelay - sec) > 0.1f)
                    {
                        workingRestartDelay = sec;
                        if (ctrlDelayValueLabel != null) { ctrlDelayValueLabel.Text = $"{workingRestartDelay:0}s"; }
                        SendControllerConfigUpdate();
                    }
                    return true;
                }
            };
            ctrlDelayValueLabel = new GUITextBlock(new RectTransform(new Vector2(0.15f, 1f), delayRow.RectTransform), "5s", GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.CenterRight)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
        }

        private void OpenCoreSettingsOverlay()
        {
            ClosePermissionPicker();
            CloseRoomPickerPopover();
            CloseBulkActionPopover();
            if (coreSettingsBackdrop != null)
            {
                coreSettingsBackdrop.Visible = true;
                RefreshLive(forceSyncControls: true);
                XeUiChromeHelper.FlushLayout(coreSettingsBackdrop, commitVisible: true);
            }
        }

        private void CloseCoreSettingsOverlay()
        {
            if (coreSettingsBackdrop != null)
            {
                coreSettingsBackdrop.Visible = false;
            }
        }

        private void BuildPermissionModalOverlay(GUIFrame root)
        {
            permOverlayBackdrop = new GUIFrame(new RectTransform(Vector2.One, root.RectTransform), style: null, color: Color.Black * 0.65f)
            {
                Visible = false,
                IgnoreLayoutGroups = true,
                CanBeFocused = true
            };

            var modal = new GUIFrame(new RectTransform(new Vector2(0.68f, 0.78f), permOverlayBackdrop.RectTransform, Anchor.Center), "GUIFrame")
            {
                CanBeFocused = true
            };
            // Solid dark matte backing plate inside vanilla GUIFrame bezel so underlying graphs do not bleed through
            new GUIFrame(new RectTransform(new Vector2(0.984f, 0.972f), modal.RectTransform, Anchor.Center), null)
            {
                Color = new Color(11, 18, 22, 250),
                CanBeFocused = false
            };

            var pickerCol = new GUILayoutGroup(new RectTransform(new Vector2(0.94f, 0.92f), modal.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };

            // Header row
            var hdr = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.10f), pickerCol.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            permPickerTitleLabel = new GUITextBlock(new RectTransform(new Vector2(0.54f, 1f), hdr.RectTransform), string.Empty, Color.LightGoldenrodYellow, GUIStyle.SubHeadingFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            permOpenAllTick = new GUITickBox(new RectTransform(new Vector2(0.36f, 1f), hdr.RectTransform), TextManager.Get("xe.perm.all").Fallback("Everyone"), GUIStyle.SmallFont)
            {
                OnSelected = _ =>
                {
                    SetActiveSlotTags(string.Empty);
                    SyncPermissionPickerButtons();
                    return true;
                }
            };
            permOpenAllTick.TextBlock.AutoScaleHorizontal = true;
            new GUIButton(new RectTransform(new Vector2(0.84f, 0.84f), hdr.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight), string.Empty, Alignment.Center, "GUICancelButton")
            {
                ToolTip = TextManager.Get("xe.perm.close").Fallback("Close"),
                OnClicked = (_, _) =>
                {
                    ClosePermissionPicker();
                    return true;
                }
            };

            // Dynamic scrollable Job chips (3 cols per row, auto-discovers all vanilla + modded JobPrefabs)
            new GUITextBlock(new RectTransform(new Vector2(1f, 0.06f), pickerCol.RectTransform) { MinSize = new Point(0, 20) }, TextManager.Get("xe.perm.jobs").Fallback("By Job:"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            var jobListHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.25f), pickerCol.RectTransform), "InnerFrameDark");
            jobListBox = new GUIListBox(new RectTransform(new Vector2(0.98f, 0.92f), jobListHost.RectTransform, Anchor.Center), isHorizontal: false)
            {
                ScrollBarVisible = true,
                KeepSpaceForScrollBar = true,
                Spacing = 4
            };
            RebuildJobChipsIfChanged();

            // Living crew scrollable list
            new GUITextBlock(new RectTransform(new Vector2(1f, 0.06f), pickerCol.RectTransform) { MinSize = new Point(0, 20) }, TextManager.Get("xe.perm.crew").Fallback("Active Crew:"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            var crewListHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.37f), pickerCol.RectTransform), "InnerFrameDark");
            crewListBox = new GUIListBox(new RectTransform(new Vector2(0.98f, 0.94f), crewListHost.RectTransform, Anchor.Center), isHorizontal: false)
            {
                ScrollBarVisible = true,
                Spacing = 3
            };
            crewEmptyLabel = new GUITextBlock(
                new RectTransform(new Vector2(0.90f, 0.40f), crewListHost.RectTransform, Anchor.Center),
                TextManager.Get("xe.perm.crew.empty").Fallback("No active crew aboard"),
                new Color(156, 174, 180, 255),
                GUIStyle.SmallFont,
                Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false,
                Visible = false
            };

            // Custom ID tag textbox + Apply
            var botRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.11f), pickerCol.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.32f, 1f), botRow.RectTransform), TextManager.Get("xe.perm.custom").Fallback("Custom ID Tags:"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            customPermBox = new GUITextBox(new RectTransform(new Vector2(0.46f, 1f), botRow.RectTransform), string.Empty, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true)
            {
                OverflowClip = true
            };
            customPermBox.OnTextChanged += (_, text) =>
            {
                isEditingTags = true;
                SetActiveSlotTags(text ?? string.Empty);
                SyncPermissionPickerButtons(skipTextbox: true);
                return true;
            };
            customPermBox.OnEnterPressed += (_, text) =>
            {
                SetActiveSlotTags(text ?? string.Empty);
                isEditingTags = false;
                SendControllerConfigUpdate();
                ClosePermissionPicker();
                return true;
            };

            var applyBtn = new GUIButton(new RectTransform(new Vector2(0.22f, 1f), botRow.RectTransform), TextManager.Get("xe.perm.apply").Fallback("Apply"), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    if (customPermBox != null)
                    {
                        SetActiveSlotTags(customPermBox.Text ?? string.Empty);
                    }
                    isEditingTags = false;
                    SendControllerConfigUpdate();
                    ClosePermissionPicker();
                    return true;
                }
            };
            applyBtn.TextBlock.AutoScaleHorizontal = true;
            XeUiChromeHelper.ApplyPrimaryButtonStyle(applyBtn);
        }

        private void BuildRightColumn(GUILayoutGroup split)
        {
            var rightFrame = new GUIFrame(new RectTransform(new Vector2(0.45f, 1f), split.RectTransform), "InnerFrameDark");
            var rightCol = new GUILayoutGroup(new RectTransform(new Vector2(0.95f, 0.96f), rightFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.010f
            };

            var topBox = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.23f), rightCol.RectTransform), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.035f
            };

            wirelessLampHoverHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.22f), topBox.RectTransform), style: null)
            {
                Color = Color.Transparent,
                OutlineColor = Color.Transparent,
                CanBeFocused = true,
                HoverCursor = CursorState.Default
            };
            wirelessLamp = new GUITickBox(new RectTransform(Vector2.One, wirelessLampHoverHost.RectTransform, Anchor.CenterLeft), string.Empty, GUIStyle.SmallFont, "IndicatorLightGreen")
            {
                Selected = true
            };
            wirelessLamp.TextBlock.AutoScaleHorizontal = true;
            XeUiChromeHelper.MakeReadOnlyLamp(wirelessLamp);

            wirelessEmaLabel = new GUITextBlock(new RectTransform(new Vector2(1f, 0.18f), topBox.RectTransform), string.Empty, GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = true,
                HoverCursor = CursorState.Default
            };

            // Row 1: Compact Profile Dropdown + Priority Filter Dropdown + Bulk Actions Popover Trigger
            var controlsRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.27f), topBox.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            profileDropDown = new GUIDropDown(new RectTransform(new Vector2(0.35f, 1f), controlsRow.RectTransform), elementCount: 4)
            {
                ToolTip = TextManager.Get("xe.power.profile.tip").Fallback("Select active wireless power load-shedding profile")
            };
            profileDropDown.AddItem(TextManager.Get("xe.wpower.profile.normal").Fallback("Normal"), XePowerGridProfile.Normal);
            profileDropDown.AddItem(TextManager.Get("xe.wpower.profile.silent").Fallback("Silent"), XePowerGridProfile.SilentRunning);
            profileDropDown.AddItem(TextManager.Get("xe.wpower.profile.combat").Fallback("Combat"), XePowerGridProfile.Combat);
            profileDropDown.AddItem(TextManager.Get("xe.wpower.profile.eco").Fallback("Eco"), XePowerGridProfile.EmergencyBattery);
            profileDropDown.SelectItem(XePowerGridProfile.Normal);
            profileDropDown.OnSelected = (_, userData) =>
            {
                if (isSyncingDropdowns) { return true; }
                if (userData is XePowerGridProfile profile)
                {
                    XeCommandBus.RequestSetWirelessPowerProfile(ResolveCommandSourceEntityId(), profile, Character.Controlled, terminalId);
                    lastDeviceListSignature = string.Empty;
                    RefreshLive(forceSyncControls: false);
                }
                return true;
            };

            tierFilterDropDown = new GUIDropDown(new RectTransform(new Vector2(0.33f, 1f), controlsRow.RectTransform), elementCount: 4)
            {
                ToolTip = TextManager.Get("xe.power.tierfilter.tip").Fallback("Filter wireless devices by priority tier")
            };
            tierFilterDropDown.AddItem(TextManager.Get("xe.power.filter.all").Fallback("All"), -1);
            tierFilterDropDown.AddItem(TextManager.Get("xe.wpower.tier.critical").Fallback("CRIT"), 0);
            tierFilterDropDown.AddItem(TextManager.Get("xe.wpower.tier.standard").Fallback("STD"), 1);
            tierFilterDropDown.AddItem(TextManager.Get("xe.wpower.tier.low").Fallback("LOW"), 2);
            tierFilterDropDown.SelectItem(tierFilter);
            tierFilterDropDown.OnSelected = (_, userData) =>
            {
                if (isSyncingDropdowns) { return true; }
                if (userData is int nextTier && nextTier != tierFilter)
                {
                    tierFilter = nextTier;
                    lastDeviceListSignature = string.Empty;
                    RefreshLive(forceSyncControls: false);
                }
                return true;
            };

            bulkActionBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.92f, 0.92f), controlsRow.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ActionMenu),
                TextManager.Get("xe.power.bulk.tip").Fallback("Enroll all submarine devices or clear all wireless power links"),
                ToggleBulkActionPopover,
                out _,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.72f);

            XeUiChromeHelper.PopulateToolbarExtras(controlsRow, "power.header.actions", 0.92f);

            // Row 2: Search + Compact Room Map Icon Button
            var searchRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.27f), topBox.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            deviceSearchBox = new GUITextBox(
                new RectTransform(new Vector2(0.88f, 1f), searchRow.RectTransform),
                deviceSearchQuery,
                null,
                null,
                Alignment.Left,
                wrap: false,
                "",
                null,
                createClearButton: true)
            {
                OverflowClip = true,
                ToolTip = TextManager.Get("xe.power.search.tip").Fallback("Filter wireless devices by name or room...")
            };
            deviceSearchBox.OnTextChanged += (_, text) =>
            {
                string next = (text ?? string.Empty).Trim();
                if (!string.Equals(next, deviceSearchQuery, StringComparison.Ordinal))
                {
                    deviceSearchQuery = next;
                    lastDeviceListSignature = string.Empty;
                    RefreshLive(forceSyncControls: false);
                }
                return true;
            };

            roomFilterHost = new GUILayoutGroup(new RectTransform(new Vector2(0.105f, 1f), searchRow.RectTransform, Anchor.CenterRight), isHorizontal: true, Anchor.CenterRight)
            {
                Stretch = false,
                RelativeSpacing = 0.03f
            };
            roomFilterBtn = new GUIButton(
                new RectTransform(new Vector2(0.96f, 0.96f), roomFilterHost.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                string.Empty,
                Alignment.Center,
                "GUIButtonSmallFreeScale")
            {
                ToolTip = TextManager.Get("xe.power.room.btn.tip").Fallback("Open submarine room map and click a room to filter wireless devices"),
                OnClicked = (_, _) =>
                {
                    ToggleRoomPickerPopover();
                    return true;
                }
            };
            roomFilterBtn.TextBlock.AutoScaleHorizontal = true;
            roomFilterIcon = new GUIImage(new RectTransform(new Vector2(0.76f, 0.76f), roomFilterBtn.RectTransform, Anchor.Center), XeRuleIconHelper.GetUiIconSprite(XeUiIcon.RadarMap), scaleToFit: true)
            {
                CanBeFocused = false,
                Color = XeRuleIconHelper.VanillaFramedIconNormal
            };

            roomFilterClearBtn = new GUIButton(
                new RectTransform(new Vector2(0.84f, 0.84f), roomFilterHost.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                string.Empty,
                Alignment.Center,
                "GUICancelButton")
            {
                Visible = false,
                IgnoreLayoutGroups = true,
                ToolTip = TextManager.Get("xe.net.room.clear.tip").Fallback("Clear room filter and show all rooms"),
                OnClicked = (_, _) =>
                {
                    ApplyRoomFilter(string.Empty, closePopover: true);
                    return true;
                }
            };
            SyncRoomFilterButtonVisual();

            var listHolder = new GUIFrame(new RectTransform(new Vector2(1f, 0.76f), rightCol.RectTransform), "InnerFrameDark");
            deviceListBox = new GUIListBox(new RectTransform(new Vector2(0.98f, 0.96f), listHolder.RectTransform, Anchor.Center), isHorizontal: false)
            {
                ScrollBarVisible = true,
                KeepSpaceForScrollBar = true,
                Spacing = 3
            };
            emptyDeviceLabel = new GUITextBlock(new RectTransform(new Vector2(0.9f, 0.4f), listHolder.RectTransform, Anchor.Center), TextManager.Get("xe.ui.bus.nolinks").Fallback("None"), GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.Center, wrap: true)
            {
                CanBeFocused = false,
                Visible = false
            };
        }

        private void BuildBulkActionPopover(GUIFrame root)
        {
            bulkActionPopover = new GUIFrame(new RectTransform(new Vector2(0.24f, 0.155f), root.RectTransform, Anchor.TopRight), "GUIFrame")
            {
                Visible = false,
                IgnoreLayoutGroups = true,
                CanBeFocused = true
            };
            bulkActionPopover.RectTransform.RelativeOffset = new Vector2(0.014f, 0.185f);

            new GUIFrame(new RectTransform(new Vector2(0.96f, 0.92f), bulkActionPopover.RectTransform, Anchor.Center), null)
            {
                Color = new Color(11, 18, 22, 250),
                CanBeFocused = false
            };

            var col = new GUILayoutGroup(new RectTransform(new Vector2(0.88f, 0.80f), bulkActionPopover.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.12f
            };

            var enrollAllBtn = new GUIButton(new RectTransform(new Vector2(1f, 0.44f), col.RectTransform), TextManager.Get("xe.wpower.enrollsub").Fallback("Enroll Whole Sub"), Alignment.Center, "GUIButtonSmall")
            {
                ToolTip = TextManager.Get("xe.tip.enrollall"),
                OnClicked = (_, _) =>
                {
                    ushort srcId = ResolveCommandSourceEntityId();
                    XeCommandBus.RequestWirelessPowerAction(srcId, 0, XeWirelessPowerAction.EnrollSubmarine, XePowerPriorityTier.Standard, Character.Controlled, terminalId);
                    CloseBulkActionPopover();
                    return true;
                }
            };
            enrollAllBtn.TextBlock.AutoScaleHorizontal = true;

            var clearAllBtn = new GUIButton(new RectTransform(new Vector2(1f, 0.44f), col.RectTransform), TextManager.Get("xe.wpower.unenrollall").Fallback("Clear All"), Alignment.Center, "GUIButtonSmall")
            {
                ToolTip = TextManager.Get("xe.tip.removeall"),
                TextColor = GUIStyle.Orange,
                OnClicked = (_, _) =>
                {
                    ushort srcId = ResolveCommandSourceEntityId();
                    XeCommandBus.RequestWirelessPowerAction(srcId, 0, XeWirelessPowerAction.UnenrollAll, XePowerPriorityTier.Standard, Character.Controlled, terminalId);
                    CloseBulkActionPopover();
                    return true;
                }
            };
            clearAllBtn.TextBlock.AutoScaleHorizontal = true;
            XeUiChromeHelper.ApplyDangerButtonStyle(clearAllBtn);
        }

        private void ToggleBulkActionPopover()
        {
            if (bulkActionPopover == null) { return; }
            if (bulkActionPopover.Visible)
            {
                CloseBulkActionPopover();
            }
            else
            {
                CloseRoomPickerPopover();
                ClosePermissionPicker();
                CloseCoreSettingsOverlay();
                bulkActionPopover.Visible = true;
                bulkPopoverJustOpened = true;
                if (bulkActionBtn != null) { bulkActionBtn.Selected = true; }
                XeUiChromeHelper.FlushLayout(bulkActionPopover, commitVisible: true);
            }
        }

        private void CloseBulkActionPopover()
        {
            if (bulkActionPopover != null)
            {
                bulkActionPopover.Visible = false;
            }
            bulkPopoverJustOpened = false;
            if (bulkActionBtn != null) { bulkActionBtn.Selected = false; }
        }

        private void BuildRoomPickerPopover(GUIFrame root)
        {
            roomPickerPopover = new GUIFrame(new RectTransform(new Vector2(0.545f, 0.68f), root.RectTransform, Anchor.TopLeft), "GUIFrame")
            {
                Visible = false,
                IgnoreLayoutGroups = true,
                CanBeFocused = true
            };
            roomPickerPopover.RectTransform.RelativeOffset = new Vector2(0.008f, 0.06f);

            // Solid dark matte backing plate inside vanilla GUIFrame bezel to prevent underlying graphs from bleeding through
            new GUIFrame(new RectTransform(new Vector2(0.984f, 0.972f), roomPickerPopover.RectTransform, Anchor.Center), null)
            {
                Color = new Color(11, 18, 22, 250),
                CanBeFocused = false
            };

            var layout = new GUILayoutGroup(new RectTransform(new Vector2(0.95f, 0.93f), roomPickerPopover.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.024f
            };

            var hdr = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.105f), layout.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            new GUITextBlock(
                new RectTransform(new Vector2(0.61f, 1f), hdr.RectTransform),
                TextManager.Get("xe.power.room.title").Fallback("Filter Wireless Devices by Room"),
                Color.LightCyan,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            var allRoomsBtn = new GUIButton(
                new RectTransform(new Vector2(0.27f, 0.88f), hdr.RectTransform),
                TextManager.Get("xe.net.room.all").Fallback("All Rooms"),
                Alignment.Center,
                "GUIButtonSmallFreeScale")
            {
                OnClicked = (_, _) =>
                {
                    ApplyRoomFilter(string.Empty, closePopover: true);
                    return true;
                }
            };
            allRoomsBtn.TextBlock.AutoScaleHorizontal = true;

            new GUIButton(
                new RectTransform(new Vector2(0.84f, 0.84f), hdr.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                string.Empty,
                Alignment.Center,
                "GUICancelButton")
            {
                OnClicked = (_, _) =>
                {
                    CloseRoomPickerPopover();
                    return true;
                }
            };

            new GUITextBlock(
                new RectTransform(new Vector2(1f, 0.07f), layout.RectTransform),
                TextManager.Get("xe.power.room.hint").Fallback("Click any room to filter & auto-close · Cyan = has devices · Gold = active"),
                GUIStyle.TextColorDim,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var mapHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.78f), layout.RectTransform), null)
            {
                CanBeFocused = false
            };
            roomPickerMap = new XeSubmarineMinimapWidget(terminalId)
            {
                RoomSelectionMode = true,
                TooltipWithNodesKey = "xe.power.room.tipnodes",
                TooltipEmptyKey = "xe.power.room.tipempty",
                OnRoomClicked = roomName => ApplyRoomFilter(roomName, closePopover: true)
            };
            roomPickerMap.Build(mapHost, 1f, showHeader: false);
        }

        private void ToggleRoomPickerPopover()
        {
            if (roomPickerPopover == null) { return; }
            if (roomPickerPopover.Visible)
            {
                CloseRoomPickerPopover();
            }
            else
            {
                ClosePermissionPicker();
                CloseCoreSettingsOverlay();
                CloseBulkActionPopover();
                roomPickerPopover.Visible = true;
                roomPopoverJustOpened = true;
                UpdateRoomPickerBeacons(GetTerminalSubmarineId());
                SyncRoomFilterButtonVisual();
                XeUiChromeHelper.FlushLayout(roomPickerPopover, commitVisible: true);
            }
        }

        private void CloseRoomPickerPopover()
        {
            if (roomPickerPopover != null)
            {
                roomPickerPopover.Visible = false;
            }
            roomPopoverJustOpened = false;
            SyncRoomFilterButtonVisual();
        }

        private void ApplyRoomFilter(string roomName, bool closePopover)
        {
            string normalized = (roomName ?? string.Empty).Trim();
            if (!string.IsNullOrEmpty(normalized) &&
                string.Equals(deviceRoomFilter, normalized, StringComparison.OrdinalIgnoreCase))
            {
                deviceRoomFilter = string.Empty;
            }
            else
            {
                deviceRoomFilter = normalized;
            }

            if (roomPickerMap != null)
            {
                roomPickerMap.SelectedRoomName = deviceRoomFilter;
            }

            if (closePopover)
            {
                CloseRoomPickerPopover();
            }
            else
            {
                SyncRoomFilterButtonVisual();
            }

            lastDeviceListSignature = string.Empty;
            RefreshLive(forceSyncControls: false);
        }

        private void SyncRoomFilterButtonVisual()
        {
            bool hasRoom = !string.IsNullOrEmpty(deviceRoomFilter);
            bool popoverOpen = roomPickerPopover?.Visible ?? false;

            if (roomFilterBtn != null)
            {
                roomFilterBtn.Text = hasRoom ? deviceRoomFilter : string.Empty;
                roomFilterBtn.Selected = hasRoom || popoverOpen;
                roomFilterBtn.TextColor = hasRoom
                    ? Color.LightGoldenrodYellow
                    : (popoverOpen ? Color.LightCyan : GUIStyle.TextColorNormal);
                roomFilterBtn.ToolTip = hasRoom
                    ? $"{deviceRoomFilter}\n{TextManager.Get("xe.power.room.btn.tip").Fallback("Click to change room filter").Value}"
                    : TextManager.Get("xe.power.room.btn.tip").Fallback("Open submarine room map and click a room to filter wireless devices");
            }
            if (roomFilterIcon != null)
            {
                roomFilterIcon.Visible = !hasRoom;
                roomFilterIcon.Color = popoverOpen ? XeRuleIconHelper.CyanActive : XeRuleIconHelper.VanillaFramedIconNormal;
            }
            if (roomFilterBtn != null && deviceSearchBox != null && roomFilterHost != null)
            {
                deviceSearchBox.RectTransform.RelativeSize = new Vector2(hasRoom ? 0.66f : 0.88f, 1f);
                roomFilterHost.RectTransform.RelativeSize = new Vector2(hasRoom ? 0.325f : 0.105f, 1f);
                roomFilterBtn.RectTransform.ScaleBasis = hasRoom ? ScaleBasis.Normal : ScaleBasis.BothHeight;
                roomFilterBtn.RectTransform.RelativeSize = hasRoom ? new Vector2(0.78f, 0.96f) : new Vector2(0.96f, 0.96f);
            }
            if (roomFilterClearBtn != null)
            {
                roomFilterClearBtn.Visible = hasRoom;
                roomFilterClearBtn.IgnoreLayoutGroups = !hasRoom;
            }
            roomFilterHost?.Recalculate();
        }

        private void UpdateRoomPickerBeacons(int subId)
        {
            if (roomPickerPopover == null || !roomPickerPopover.Visible || roomPickerMap == null) { return; }
            var enrolled = XeWirelessPowerGridService.GetEnrolledForSubmarine(subId);
            var beacons = new List<XeMinimapBeacon>(enrolled.Count);
            for (int i = 0; i < enrolled.Count; i++)
            {
                var entry = enrolled[i];
                var dev = Entity.FindEntityByID(entry.EntityId) as Item;
                if (dev == null || dev.Removed) { continue; }
                bool unwired = XeWirelessPowerGridService.HasUnwiredSupply(dev);
                float kw = XeWirelessPowerGridService.GetItemInstantWatts(dev) / 1000f;
                Color beaconClr = !unwired
                    ? GUIStyle.Orange
                    : (kw > 0.01f ? Color.LightCyan : GUIStyle.TextColorDim);
                beacons.Add(new XeMinimapBeacon
                {
                    EntityId = entry.EntityId,
                    Color = beaconClr,
                    Label = dev.Name,
                    FillRatio = kw > 0.01f ? 1f : 0.25f
                });
            }
            roomPickerMap.SelectedRoomName = deviceRoomFilter;
            roomPickerMap.SetBeacons(beacons, 0);
        }

        private void RefreshLive(bool forceSyncControls)
        {
            int subId = GetTerminalSubmarineId();
            var poolSnap = XeEnergyPoolService.GetSnapshot(subId);
            var wpSnap = XeWirelessPowerGridService.GetSnapshot(subId);
            var ctrl = FindPrimaryController();

            if (matrixSummaryLabel != null)
            {
                float pct = poolSnap.CapacityWMin > 0.01f ? poolSnap.ChargeRatio * 100f : 0f;
                float flowW = Math.Abs(poolSnap.EmaNetFlowWatts) > 0.5f ? poolSnap.EmaNetFlowWatts : poolSnap.NetFlowWatts;
                string flowKwAbs = $"{Math.Abs(flowW) / 1000f:0.0}";
                string etaText;
                if (poolSnap.CapacityWMin <= 0.01f)
                {
                    etaText = TextManager.Get("xe.power.matrix.balanced").Fallback("Standby").Value;
                }
                else if (Math.Abs(flowW) >= 20f && XeEnergyPoolService.DecomposeEta(poolSnap.EtaSeconds, out bool isCharging, out int etaMin, out int etaSec))
                {
                    string durStr = etaMin > 0
                        ? TextManager.GetWithVariables("xe.power.dur.ms", ("%1", etaMin.ToString()), ("%2", $"{etaSec:D2}"))
                            .Fallback($"{etaMin}m {etaSec:D2}s").Value
                        : TextManager.GetWithVariable("xe.power.dur.s", "%1", etaSec.ToString())
                            .Fallback($"{etaSec}s").Value;
                    etaText = isCharging
                        ? TextManager.GetWithVariables("xe.power.matrix.charging", ("%1", flowKwAbs), ("%2", durStr))
                            .Fallback($"Charging {flowKwAbs} kW · full in ~{durStr}").Value
                        : TextManager.GetWithVariables("xe.power.matrix.discharging", ("%1", flowKwAbs), ("%2", durStr))
                            .Fallback($"Discharging {flowKwAbs} kW · empty in ~{durStr}").Value;
                }
                else if (poolSnap.ChargeRatio >= 0.995f)
                {
                    etaText = TextManager.Get("xe.power.matrix.full").Fallback("Fully charged").Value;
                }
                else
                {
                    etaText = TextManager.Get("xe.power.matrix.balanced").Fallback("Balanced").Value;
                }
                string cellStr = TextManager.GetWithVariable("xe.power.cellcount", "%1", poolSnap.MountedEnergyCellCount.ToString())
                    .Fallback($"{poolSnap.MountedEnergyCellCount} cell(s)").Value;
                float storedKj = poolSnap.StoredWMin * 0.06f;
                float capKj = poolSnap.CapacityWMin * 0.06f;
                float resRatio = Math.Clamp(poolSnap.ReserveRatio, 0f, 0.80f);
                bool matrixLow = poolSnap.CapacityWMin > 0.01f && poolSnap.ChargeRatio < Math.Max(0.16f, resRatio);
                bool matrixMid = poolSnap.CapacityWMin > 0.01f && !matrixLow && poolSnap.ChargeRatio < 0.35f;
                Color chargeClr = poolSnap.CapacityWMin <= 0.01f
                    ? GUIStyle.TextColorDim
                    : (matrixLow ? GUIStyle.Red : (matrixMid ? GUIStyle.Orange : GUIStyle.Green));
                Color etaClr = flowW > 20f
                    ? Color.LightCyan
                    : (flowW < -20f ? GUIStyle.Orange : GUIStyle.TextColorNormal);
                string chargeHex = XMLExtensions.ToStringHex(chargeClr);
                string etaHex = XMLExtensions.ToStringHex(etaClr);
                string dimHex = XMLExtensions.ToStringHex(GUIStyle.TextColorDim);

                matrixSummaryLabel.TextColor = chargeClr;
                if (poolSnap.CapacityWMin > 0.01f)
                {
                    matrixSummaryLabel.SetRichText(
                        $"‖color:{chargeHex}‖{storedKj:0}/{capKj:0} kJ ({pct:0}%)‖color:end‖ · ‖color:{etaHex}‖{etaText}‖color:end‖ · ‖color:{dimHex}‖{cellStr}‖color:end‖");
                }
                else
                {
                    matrixSummaryLabel.SetRichText(
                        $"‖color:{dimHex}‖{etaText} · {cellStr}‖color:end‖");
                }
            }

            if (matrixBar != null)
            {
                float ratio = poolSnap.CapacityWMin > 0.01f ? Math.Clamp(poolSnap.ChargeRatio, 0f, 1f) : 0f;
                float resRatio = Math.Clamp(poolSnap.ReserveRatio, 0f, 0.80f);
                bool lowWarn = poolSnap.CapacityWMin > 0.01f && ratio < Math.Max(0.16f, resRatio);
                bool midWarn = poolSnap.CapacityWMin > 0.01f && !lowWarn && ratio < 0.35f;
                matrixBar.BarSize = ratio;
                matrixBar.Color = lowWarn
                    ? GUIStyle.Red
                    : (midWarn ? GUIStyle.Orange : GUIStyle.ColorInventoryFull);
                if (matrixBarLabel != null)
                {
                    float storedKj = poolSnap.StoredWMin * 0.06f;
                    float capKj = poolSnap.CapacityWMin * 0.06f;
                    matrixBarLabel.Text = poolSnap.CapacityWMin > 0.01f
                        ? $"{storedKj:0} / {capKj:0} kJ ({ratio * 100f:0.0}%)"
                        : TextManager.Get("xe.header.energyempty").Fallback("Energy: No Cells").Value;
                    matrixBarLabel.TextColor = poolSnap.CapacityWMin > 0.01f ? Color.White : GUIStyle.TextColorDim;
                }
            }

            if (trendStatusLabel != null)
            {
                bool docked = IsSubmarineDocked(subId);
                float netW = Math.Abs(poolSnap.EmaNetFlowWatts) > 0.5f ? poolSnap.EmaNetFlowWatts : poolSnap.NetFlowWatts;
                bool hasLatestTrend = XePowerTrendHistory.TryGetLatest(subId, out var latestTrend);
                float genW = hasLatestTrend ? latestTrend.ReactorOutputWatts : 0f;
                float shipBatW = hasLatestTrend ? latestTrend.VanillaBatteryWatts : 0f;
                float gridV = hasLatestTrend ? latestTrend.GridVoltage : (ctrl?.Voltage ?? 0f);

                if (wpSnap.IsShedding)
                {
                    trendStatusLabel.Text = TextManager.Get("xe.power.status.shedding").Fallback("Wireless Shedding").Value;
                    trendStatusLabel.TextColor = GUIStyle.Red;
                }
                else if (netW < -35f)
                {
                    trendStatusLabel.Text = TextManager.Get("xe.power.status.discharging").Fallback("Matrix Assisting").Value;
                    trendStatusLabel.TextColor = GUIStyle.Orange;
                }
                else if (docked && genW > 10f)
                {
                    trendStatusLabel.Text = TextManager.Get("xe.power.status.shore").Fallback("Shore Power").Value;
                    trendStatusLabel.TextColor = Color.LightCyan;
                }
                else if (genW <= 10f && shipBatW > 10f)
                {
                    trendStatusLabel.Text = TextManager.Get("xe.power.status.shipbattery").Fallback("Ship Battery").Value;
                    trendStatusLabel.TextColor = GUIStyle.Yellow;
                }
                else if (hasLatestTrend && genW <= 10f && shipBatW <= 10f && gridV < 0.5f)
                {
                    trendStatusLabel.Text = TextManager.Get("xe.power.status.gridoffline").Fallback("Grid Offline").Value;
                    trendStatusLabel.TextColor = GUIStyle.Orange;
                }
                else if (docked)
                {
                    trendStatusLabel.Text = TextManager.Get("xe.power.status.shore").Fallback("Shore Power").Value;
                    trendStatusLabel.TextColor = Color.LightCyan;
                }
                else
                {
                    trendStatusLabel.Text = TextManager.Get("xe.power.status.surplus").Fallback("Surplus Power").Value;
                    trendStatusLabel.TextColor = Color.LightGreen;
                }
            }

            var activeHubMode = ctrl != null ? ctrl.HubMode : poolSnap.Mode;
            XeUiChromeHelper.SetIconLabelButtonColors(hubModeXeBtn, hubModeXeIcon, hubModeXeLabel, activeHubMode == XePowerHubMode.XeOnly, new Color(225, 255, 248, 255), new Color(165, 182, 186, 255), alsoStyleBg: true);
            XeUiChromeHelper.SetIconLabelButtonColors(hubModePeakBtn, hubModePeakIcon, hubModePeakLabel, activeHubMode == XePowerHubMode.PeakShave, new Color(225, 255, 248, 255), new Color(165, 182, 186, 255), alsoStyleBg: true);
            XeUiChromeHelper.SetIconLabelButtonColors(hubModeFullBtn, hubModeFullIcon, hubModeFullLabel, activeHubMode == XePowerHubMode.FullEmergency, new Color(225, 255, 248, 255), new Color(165, 182, 186, 255), alsoStyleBg: true);

            float curRes = ctrl != null ? Math.Clamp(ctrl.ReserveRatio, 0f, 0.80f) : poolSnap.ReserveRatio;
            float curCap = ctrl != null ? Math.Clamp(ctrl.ChargeRateLimitRatio, 0.0f, 1.0f) : Math.Clamp(poolSnap.ChargeRateLimitRatio, 0.0f, 1.0f);
            bool chargePaused = curCap <= 0.001f;
            if (!chargePaused)
            {
                lastNonZeroChargeCap = Math.Clamp(curCap, 0.10f, 1.0f);
            }
            if (hubReserveValueLabel != null) { hubReserveValueLabel.Text = $"{curRes * 100f:0}%"; }
            if (hubChargeCapValueLabel != null)
            {
                hubChargeCapValueLabel.Text = chargePaused
                    ? TextManager.Get("xe.powerhub.chargeoff").Fallback("Off").Value
                    : $"{curCap * 100f:0}%";
                hubChargeCapValueLabel.TextColor = chargePaused ? GUIStyle.Orange : GUIStyle.TextColorBright;
            }
            isSyncingSliders = true;
            try
            {
                if (hubReserveSlider != null) { hubReserveSlider.BarScrollValue = curRes * 100f; }
                if (hubChargeCapSlider != null) { hubChargeCapSlider.BarScrollValue = curCap * 100f; }
                if (ctrlDelaySlider != null) { ctrlDelaySlider.BarScrollValue = workingRestartDelay; }
            }
            finally
            {
                isSyncingSliders = false;
            }
            if (hubGridChargeToggleBtn != null)
            {
                hubGridChargeToggleBtn.ToolTip = chargePaused
                    ? TextManager.Get("xe.powerhub.chargeresume").Fallback("Resume")
                    : TextManager.Get("xe.powerhub.chargepause").Fallback("Pause");
                hubGridChargeToggleBtn.Selected = chargePaused;
            }
            if (hubGridChargeToggleIcon != null)
            {
                hubGridChargeToggleIcon.Sprite = XeRuleIconHelper.GetUiIconSprite(chargePaused ? XeUiIcon.ActionPlay : XeUiIcon.ActionPause);
                hubGridChargeToggleIcon.Color = chargePaused ? GUIStyle.Orange : XeRuleIconHelper.VanillaFramedIconNormal;
            }

            RefreshControllerSection(ctrl, wpSnap, forceSyncControls);

            if (coreParamsSummaryLabel != null)
            {
                if (chargePaused)
                {
                    coreParamsSummaryLabel.Text = TextManager.GetWithVariables(
                        "xe.power.coreparams.summary.paused",
                        ("%1", $"{curRes * 100f:0}"),
                        ("%2", $"{workingRestartDelay:0}"))
                        .Fallback($"Res {curRes * 100f:0}% · Chg Off · Delay {workingRestartDelay:0}s").Value;
                    coreParamsSummaryLabel.TextColor = GUIStyle.Orange;
                }
                else
                {
                    coreParamsSummaryLabel.Text = TextManager.GetWithVariables(
                        "xe.power.coreparams.summary",
                        ("%1", $"{curRes * 100f:0}"),
                        ("%2", $"{curCap * 100f:0}"),
                        ("%3", $"{workingRestartDelay:0}"))
                        .Fallback($"Reserve {curRes * 100f:0}% · Cap {curCap * 100f:0}% · Delay {workingRestartDelay:0}s").Value;
                    coreParamsSummaryLabel.TextColor = GUIStyle.TextColorBright;
                }
            }

            if (wirelessLamp != null)
            {
                string profName = wpSnap.ActiveProfile switch
                {
                    XePowerGridProfile.SilentRunning => TextManager.Get("xe.wpower.profile.silent").Fallback("Silent").Value,
                    XePowerGridProfile.Combat => TextManager.Get("xe.wpower.profile.combat").Fallback("Combat").Value,
                    XePowerGridProfile.EmergencyBattery => TextManager.Get("xe.wpower.profile.eco").Fallback("Eco").Value,
                    _ => TextManager.Get("xe.wpower.profile.normal").Fallback("Normal").Value
                };

                string healthText;
                Color healthColor;
                string lampStyle;
                if (wpSnap.EnrolledCount == 0)
                {
                    bool wirelessUnlocked = ctrl == null || ctrl.IsWirelessPowerUnlocked;
                    healthText = wirelessUnlocked
                        ? TextManager.Get("xe.power.health.empty").Fallback("No Devices").Value
                        : TextManager.Get("xe.power.modules.powermissing").Fallback("Power Card Missing (XE-only)").Value;
                    healthColor = wirelessUnlocked ? GUIStyle.TextColorDim : GUIStyle.Orange;
                    lampStyle = "IndicatorLightYellow";
                }
                else if (wpSnap.Tier0Voltage <= 0.05f && wpSnap.TotalDemandWatts > 1f)
                {
                    healthText = TextManager.Get("xe.power.health.offline").Fallback("Power Offline").Value;
                    healthColor = GUIStyle.Red;
                    lampStyle = "IndicatorLightRed";
                }
                else if (wpSnap.IsShedding)
                {
                    healthText = TextManager.Get("xe.power.health.shedding").Fallback("Overload Shedding").Value;
                    healthColor = GUIStyle.Orange;
                    lampStyle = "IndicatorLightYellow";
                }
                else if (wpSnap.ActiveProfile == XePowerGridProfile.SilentRunning)
                {
                    healthText = TextManager.Get("xe.power.health.silent").Fallback("Silent Running").Value;
                    healthColor = GUIStyle.Blue;
                    lampStyle = "IndicatorLightGreen";
                }
                else if (wpSnap.ActiveProfile == XePowerGridProfile.EmergencyBattery)
                {
                    healthText = TextManager.Get("xe.power.health.criticalonly").Fallback("Critical Only").Value;
                    healthColor = GUIStyle.Blue;
                    lampStyle = "IndicatorLightGreen";
                }
                else
                {
                    healthText = TextManager.Get("xe.power.health.healthy").Fallback("Power Healthy").Value;
                    healthColor = GUIStyle.Green;
                    lampStyle = "IndicatorLightGreen";
                }

                string summary = TextManager.GetWithVariables(
                    "xe.wpower.summary",
                    ("%1", wpSnap.EnrolledCount.ToString()),
                    ("%2", $"{wpSnap.TotalDemandWatts / 1000f:0.0}"),
                    ("%3", healthText))
                    .Fallback($"Wireless: {wpSnap.EnrolledCount} dev · {wpSnap.TotalDemandWatts / 1000f:0.0} kW · {healthText}").Value;
                XeUiChromeHelper.ApplyLampStyle(wirelessLamp, lampStyle, wpSnap.EnrolledCount > 0);
                wirelessLamp.Text = $"{summary} · {profName}";
                wirelessLamp.TextBlock.OverrideTextColor(healthColor);
                if (wirelessLampHoverHost != null)
                {
                    wirelessLampHoverHost.ToolTip = TextManager.GetWithVariables(
                        "xe.power.health.tip",
                        ("%1", $"{wpSnap.Tier0Voltage * 100f:0}"),
                        ("%2", $"{wpSnap.Tier1Voltage * 100f:0}"),
                        ("%3", $"{wpSnap.Tier2Voltage * 100f:0}"))
                        .Fallback($"Tier Power Delivery:\nCritical: {wpSnap.Tier0Voltage * 100f:0}% · Standard: {wpSnap.Tier1Voltage * 100f:0}% · Low: {wpSnap.Tier2Voltage * 100f:0}%");
                }
            }

            if (wirelessEmaLabel != null)
            {
                string emaTxt = TextManager.GetWithVariables(
                    "xe.wpower.ema",
                    ("%1", $"{wpSnap.Ema5sDemandWatts / 1000f:0.0}"),
                    ("%2", $"{wpSnap.Ema30sDemandWatts / 1000f:0.0}"))
                    .Fallback($"5s:{wpSnap.Ema5sDemandWatts / 1000f:0.0} / 30s:{wpSnap.Ema30sDemandWatts / 1000f:0.0}kW").Value;
                float supplyW = XePowerTrendHistory.TryGetLatest(subId, out var latest) ? Math.Max(0f, latest.ReactorOutputWatts) : 0f;
                float supplyKw = supplyW / 1000f;
                string supplyKey = IsSubmarineDocked(subId) ? "xe.power.dockedline" : "xe.power.reactorline";
                string supplyTxt = TextManager.GetWithVariable(supplyKey, "%1", $"{supplyKw:0.0}")
                    .Fallback($"Supply: {supplyKw:0.0} kW").Value;
                wirelessEmaLabel.Text = $"{emaTxt}  ·  {supplyTxt}";

                string breakdownTip = BuildPowerBreakdownTooltip(subId, poolSnap, wpSnap, supplyW);
                wirelessEmaLabel.ToolTip = breakdownTip;
                string legendFooter = TextManager.Get("xe.power.trend.legend").Value;
                string trendTip = string.IsNullOrEmpty(legendFooter) ? breakdownTip : $"{breakdownTip}\n\n{legendFooter}";
                if (trendLegendComp != null) { trendLegendComp.ToolTip = trendTip; }
                if (trendGraphComp != null) { trendGraphComp.ToolTip = trendTip; }
            }

            isSyncingDropdowns = true;
            try
            {
                if (profileDropDown != null && !profileDropDown.Dropped && !Equals(profileDropDown.SelectedData, wpSnap.ActiveProfile))
                {
                    profileDropDown.SelectItem(wpSnap.ActiveProfile);
                }
                if (tierFilterDropDown != null && !tierFilterDropDown.Dropped && !Equals(tierFilterDropDown.SelectedData, tierFilter))
                {
                    tierFilterDropDown.SelectItem(tierFilter);
                }
            }
            finally
            {
                isSyncingDropdowns = false;
            }

            RebuildDeviceListIfChanged(subId, wpSnap);
        }

        private void RefreshControllerSection(XeControllerComponent? ctrl, XeSubPowerGridSnapshot wpSnap, bool forceSyncControls)
        {
            if (ctrl?.Item == null || ctrl.Item.Removed)
            {
                loadedCtrlId = 0;
                if (ctrlTitleLabel != null)
                {
                    ctrlTitleLabel.Text = TextManager.Get("xe.power.nocontroller").Fallback("No Controller").Value;
                    ctrlTitleLabel.TextColor = GUIStyle.TextColorDim;
                }
                if (ctrlWirelessCapLabel != null) { ctrlWirelessCapLabel.Text = string.Empty; }
                if (ctrlUpsLabel != null) { ctrlUpsLabel.Text = string.Empty; }
                return;
            }

            ushort ctrlId = ctrl.Item.ID;
            if (ctrlTitleLabel != null)
            {
                string tierText = TextManager.GetWithVariable("xe.power.tier", "%1", ctrl.EffectiveCoreTier.ToString())
                    .Fallback($"Core Mk.{ctrl.EffectiveCoreTier}").Value;
                var modules = new System.Collections.Generic.List<string>(3);
                if (ctrl.HasWirelessPowerModule) { modules.Add(TextManager.Get("xe.power.modules.power").Fallback("Power Card").Value); }
                if (ctrl.HasWirelessApModule) { modules.Add(TextManager.Get("xe.power.modules.ap").Fallback("Access Card").Value); }
                if (ctrl.HasWirelessBridgeModule) { modules.Add(TextManager.Get("xe.power.modules.bridge").Fallback("Bridge Card").Value); }
                string modBadge = modules.Count > 0 ? $" · {string.Join("/", modules)}" : string.Empty;
                ctrlTitleLabel.Text = $"{tierText} ({GetRoomName(ctrlId)}){modBadge}";
                ctrlTitleLabel.TextColor = Color.LightGoldenrodYellow;
            }

            if (ctrlWirelessCapLabel != null)
            {
                if (!ctrl.IsWirelessPowerUnlocked)
                {
                    ctrlWirelessCapLabel.Text = TextManager.Get("xe.power.modules.powermissing").Fallback("Power Card Missing (XE-only)").Value;
                    ctrlWirelessCapLabel.TextColor = GUIStyle.Orange;
                    ctrlWirelessCapLabel.ToolTip = TextManager.Get("xe.msg.needwirelesspowercard");
                }
                else
                {
                    float capKw = (wpSnap.WirelessCapacityWatts > 0f ? wpSnap.WirelessCapacityWatts : ctrl.EffectiveMaxWirelessWatts) / 1000f;
                    float loadKw = wpSnap.TotalDemandWatts / 1000f;
                    ctrlWirelessCapLabel.Text = TextManager.GetWithVariables("xe.power.wirelesscap", ("%1", $"{loadKw:0.0}"), ("%2", $"{capKw:0.0}"))
                        .Fallback($"Wireless: {loadKw:0.0}/{capKw:0.0} kW").Value;
                    ctrlWirelessCapLabel.TextColor = (capKw > 0f && loadKw > capKw) ? GUIStyle.Orange : Color.LightCyan;
                    ctrlWirelessCapLabel.ToolTip = string.Empty;
                }
            }

            if (ctrlUpsLabel != null)
            {
                Item? bat = FindControllerBattery(ctrl.Item);
                if (bat == null)
                {
                    ctrlUpsLabel.Text = TextManager.Get("xe.power.ups.none").Fallback("No UPS Battery").Value;
                    ctrlUpsLabel.TextColor = new Color(165, 182, 188, 255);
                }
                else
                {
                    string pct = $"{Math.Clamp(bat.ConditionPercentage, 0f, 100f):0}";
                    if (ctrl.IsOnEmergencyUps)
                    {
                        ctrlUpsLabel.Text = TextManager.GetWithVariable("xe.power.ups.active", "%1", pct).Fallback($"UPS ACTIVE ({pct}%)").Value;
                        ctrlUpsLabel.TextColor = GUIStyle.Orange;
                    }
                    else
                    {
                        ctrlUpsLabel.Text = TextManager.GetWithVariable("xe.power.ups.ready", "%1", pct).Fallback($"UPS Ready ({pct}%)").Value;
                        ctrlUpsLabel.TextColor = GUIStyle.Green;
                    }
                }
            }

            bool ctrlChanged = loadedCtrlId != ctrlId;
            if (ctrlChanged || forceSyncControls)
            {
                loadedCtrlId = ctrlId;
                workingRestartDelay = Math.Clamp(ctrl.RestartDelaySeconds, 0f, 30f);
                workingStorageTags = ctrl.StorageIdTags ?? string.Empty;
                workingAdminTags = ctrl.AdminIdTags ?? string.Empty;
                workingCraftTags = ctrl.CraftIdTags ?? string.Empty;

                if (currentDirectory.HasValue && currentDirectory.Value.Controllers != null)
                {
                    for (int i = 0; i < currentDirectory.Value.Controllers.Length; i++)
                    {
                        if (currentDirectory.Value.Controllers[i].ControllerId == ctrlId)
                        {
                            var dirEntry = currentDirectory.Value.Controllers[i];
                            workingRestartDelay = Math.Clamp(dirEntry.RestartDelaySeconds, 0f, 30f);
                            workingStorageTags = dirEntry.StorageIdTags ?? string.Empty;
                            workingAdminTags = dirEntry.AdminIdTags ?? string.Empty;
                            workingCraftTags = dirEntry.CraftIdTags ?? string.Empty;
                            break;
                        }
                    }
                }

                if (ctrlDelayValueLabel != null)
                {
                    ctrlDelayValueLabel.Text = $"{workingRestartDelay:0}s";
                }
            }

            if (storagePermSummaryLabel != null)
            {
                storagePermSummaryLabel.Text = FormatPermissionSummary(workingStorageTags);
                storagePermSummaryLabel.TextColor = string.IsNullOrWhiteSpace(workingStorageTags) ? new Color(162, 178, 184, 255) : Color.LightCyan;
            }
            if (adminPermSummaryLabel != null)
            {
                adminPermSummaryLabel.Text = FormatPermissionSummary(workingAdminTags);
                adminPermSummaryLabel.TextColor = string.IsNullOrWhiteSpace(workingAdminTags) ? new Color(162, 178, 184, 255) : Color.LightCyan;
            }
            if (craftPermSummaryLabel != null)
            {
                craftPermSummaryLabel.Text = FormatPermissionSummary(workingCraftTags);
                craftPermSummaryLabel.TextColor = string.IsNullOrWhiteSpace(workingCraftTags) ? new Color(162, 178, 184, 255) : Color.LightCyan;
            }

            if (activePermSlot != 0)
            {
                RebuildCrewChipsIfChanged();
                SyncPermissionPickerButtons(skipTextbox: isEditingTags);
            }
        }

        private string FormatPermissionSummary(string? csv)
        {
            var tokens = XePermissionGuard.ParseTagCsv(csv);
            if (tokens.Length == 0)
            {
                return TextManager.Get("xe.perm.summary.all").Fallback("All Crew").Value;
            }

            var display = new List<string>(tokens.Length);
            for (int i = 0; i < tokens.Length; i++)
            {
                string t = tokens[i];
                if (t.StartsWith(XePermissionGuard.CharacterTokenPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    display.Add(t.Substring(XePermissionGuard.CharacterTokenPrefix.Length));
                }
                else
                {
                    display.Add(ResolveJobDisplayName(t));
                }
            }
            return string.Join(", ", display);
        }

        private static string ResolveJobDisplayName(string jobId)
        {
            if (string.IsNullOrWhiteSpace(jobId)) { return string.Empty; }
            if (JobPrefab.Prefabs.TryGet(new Identifier(jobId), out var jp) && !string.IsNullOrWhiteSpace(jp.Name.Value))
            {
                return jp.Name.Value;
            }
            string jobKey = "jobname." + jobId.ToLowerInvariant();
            string localized = TextManager.Get(jobKey).Value;
            return !string.IsNullOrWhiteSpace(localized) && localized != jobKey ? localized : jobId;
        }

        private void RebuildJobChipsIfChanged()
        {
            if (jobListBox == null) { return; }

            var discovered = new List<(string JobId, JobPrefab? Prefab, string DisplayName)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Canonical vanilla 6 jobs first
            for (int i = 0; i < PreferredVanillaJobOrder.Length; i++)
            {
                string id = PreferredVanillaJobOrder[i];
                if (JobPrefab.Prefabs.TryGet(new Identifier(id), out var jp))
                {
                    if (seen.Add(jp.Identifier.Value))
                    {
                        discovered.Add((jp.Identifier.Value, jp, ResolveJobDisplayName(jp.Identifier.Value)));
                    }
                }
                else if (seen.Add(id))
                {
                    discovered.Add((id, null, ResolveJobDisplayName(id)));
                }
            }

            // 2. All non-hidden modded jobs registered in JobPrefab.Prefabs
            var extraJobs = new List<(string JobId, JobPrefab Prefab, string DisplayName)>();
            foreach (var jp in JobPrefab.Prefabs)
            {
                if (jp == null || jp.Identifier.IsEmpty || jp.HiddenJob) { continue; }
                string id = jp.Identifier.Value;
                if (seen.Add(id))
                {
                    extraJobs.Add((id, jp, ResolveJobDisplayName(id)));
                }
            }
            extraJobs.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
            for (int i = 0; i < extraJobs.Count; i++)
            {
                discovered.Add(extraJobs[i]);
            }

            // 3. Any live player-team crew job (even if marked hidden by a custom mod), excluding outpost/NPC jobs
            if (Character.CharacterList != null)
            {
                foreach (var c in Character.CharacterList)
                {
                    if (c == null || c.Removed || !c.IsOnPlayerTeam || c.TeamID == CharacterTeamType.FriendlyNPC) { continue; }
                    var jp = c.Info?.Job?.Prefab;
                    if (jp == null || jp.Identifier.IsEmpty) { continue; }
                    if (seen.Add(jp.Identifier.Value))
                    {
                        discovered.Add((jp.Identifier.Value, jp, ResolveJobDisplayName(jp.Identifier.Value)));
                    }
                }
            }

            var sigSb = new StringBuilder(discovered.Count * 16);
            for (int i = 0; i < discovered.Count; i++)
            {
                sigSb.Append(discovered[i].JobId).Append('|');
            }
            string sig = sigSb.ToString();
            if (string.Equals(sig, lastJobsSignature, StringComparison.Ordinal)) { return; }
            lastJobsSignature = sig;

            jobListBox.ClearChildren();
            jobChipTicks.Clear();

            int rowW = Math.Max(180, jobListBox.Content.Rect.Width - 2);
            int rowH = Math.Max(32, GUI.IntScale(34f));
            const int cols = 3;
            for (int rowStart = 0; rowStart < discovered.Count; rowStart += cols)
            {
                var rowGroup = new GUILayoutGroup(new RectTransform(new Point(rowW, rowH), jobListBox.Content.RectTransform, isFixedSize: true), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.015f
                };
                for (int col = 0; col < cols; col++)
                {
                    int idx = rowStart + col;
                    if (idx >= discovered.Count)
                    {
                        new GUIFrame(new RectTransform(new Vector2(1f / cols, 1f), rowGroup.RectTransform), style: null)
                        {
                            Color = Color.Transparent,
                            CanBeFocused = false
                        };
                        continue;
                    }

                    var (jobId, jobPrefab, displayName) = discovered[idx];
                    var chipCard = new GUIFrame(new RectTransform(new Vector2(1f / cols, 1f), rowGroup.RectTransform), "ListBoxElement")
                    {
                        Color = new Color(210, 235, 240, 110),
                        CanBeFocused = false
                    };
                    var chipLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.92f, 0.84f), chipCard.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                    {
                        Stretch = true,
                        RelativeSpacing = 0.04f
                    };
                    var jobSprite = jobPrefab?.Icon ?? jobPrefab?.IconSmall;
                    if (jobSprite != null)
                    {
                        new GUIImage(new RectTransform(new Vector2(0.82f, 0.82f), chipLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), jobSprite, scaleToFit: true)
                        {
                            Color = jobPrefab!.UIColor,
                            CanBeFocused = false
                        };
                    }
                    var jTick = new GUITickBox(new RectTransform(new Vector2(0.80f, 1f), chipLayout.RectTransform), displayName, GUIStyle.SmallFont)
                    {
                        OnSelected = _ =>
                        {
                            ToggleTokenInActiveSlot(jobId);
                            SyncPermissionPickerButtons();
                            return true;
                        }
                    };
                    jTick.TextBlock.AutoScaleHorizontal = true;
                    jobChipTicks.Add((jobId, jTick));
                }
            }
            XeUiChromeHelper.FlushListBox(jobListBox, 0f);
        }

        private void OpenPermissionPicker(int slot)
        {
            CloseRoomPickerPopover();
            CloseCoreSettingsOverlay();
            CloseBulkActionPopover();
            activePermSlot = slot;
            isEditingTags = false;
            if (permOverlayBackdrop != null) { permOverlayBackdrop.Visible = true; }
            if (permPickerTitleLabel != null)
            {
                permPickerTitleLabel.Text = slot switch
                {
                    1 => TextManager.Get("xe.ui.controller.admintags").Fallback("Manage Auth"),
                    3 => TextManager.Get("xe.ui.controller.storagetags").Fallback("Storage Auth"),
                    _ => TextManager.Get("xe.ui.controller.crafttags").Fallback("Craft Auth")
                };
            }
            lastJobsSignature = string.Empty;
            lastCrewSignature = string.Empty;
            RebuildJobChipsIfChanged();
            RebuildCrewChipsIfChanged();
            SyncPermissionPickerButtons(skipTextbox: false);
            XeUiChromeHelper.FlushLayout(permOverlayBackdrop, commitVisible: true);
        }

        private void ClosePermissionPicker()
        {
            activePermSlot = 0;
            isEditingTags = false;
            if (permOverlayBackdrop != null) { permOverlayBackdrop.Visible = false; }
            RefreshLive(forceSyncControls: false);
        }

        private string GetActiveSlotTags() => activePermSlot switch
        {
            1 => workingAdminTags,
            3 => workingStorageTags,
            _ => workingCraftTags
        };

        private void SetActiveSlotTags(string value)
        {
            if (activePermSlot == 1)
            {
                workingAdminTags = value ?? string.Empty;
            }
            else if (activePermSlot == 2)
            {
                workingCraftTags = value ?? string.Empty;
            }
            else if (activePermSlot == 3)
            {
                workingStorageTags = value ?? string.Empty;
            }
        }

        private void ToggleTokenInActiveSlot(string token)
        {
            if (string.IsNullOrWhiteSpace(token)) { return; }
            var current = XePermissionGuard.ParseTagCsv(GetActiveSlotTags()).ToList();
            int existingIdx = current.FindIndex(t => string.Equals(t, token, StringComparison.OrdinalIgnoreCase));
            if (existingIdx >= 0)
            {
                current.RemoveAt(existingIdx);
            }
            else
            {
                current.Add(token);
            }
            SetActiveSlotTags(string.Join(", ", current));
        }

        private void RebuildCrewChipsIfChanged()
        {
            if (crewListBox == null) { return; }
            int subId = GetTerminalSubmarineId();
            CharacterTeamType team = Character.Controlled?.TeamID ?? CharacterTeamType.Team1;

            var crew = new List<Character>();
            if (Character.CharacterList != null)
            {
                foreach (var c in Character.CharacterList)
                {
                    if (c == null || c.Removed || c.IsDead || c.IsIncapacitated || !c.IsHuman) { continue; }
                    if (c.TeamID != CharacterTeamType.None && team != CharacterTeamType.None && c.TeamID != team) { continue; }
                    if (subId != 0 && c.Submarine != null && c.Submarine.ID != subId && c.TeamID != team) { continue; }
                    if (string.IsNullOrWhiteSpace(c.Name)) { continue; }
                    crew.Add(c);
                }
            }

            var sb = new StringBuilder();
            for (int i = 0; i < crew.Count; i++)
            {
                sb.Append(crew[i].Name).Append(':').Append(crew[i].Info?.Job?.Prefab?.Identifier.Value ?? string.Empty).Append('|');
            }
            string sig = crew.Count == 0 ? "__EMPTY__" : sb.ToString();
            if (string.Equals(sig, lastCrewSignature, StringComparison.Ordinal)) { return; }
            lastCrewSignature = sig;

            crewListBox.ClearChildren();
            if (crewEmptyLabel != null)
            {
                crewEmptyLabel.Visible = crew.Count == 0;
            }
            if (crew.Count == 0)
            {
                return;
            }

            int rowH = Math.Max(30, GUI.IntScale(32f));
            for (int i = 0; i < crew.Count; i++)
            {
                var member = crew[i];
                string charToken = XePermissionGuard.FormatCharacterToken(member.Name);
                var jobPrefab = member.Info?.Job?.Prefab;
                string jobId = jobPrefab?.Identifier.Value ?? string.Empty;
                string jobName = ResolveJobDisplayName(jobId);
                string baseLabel = string.IsNullOrWhiteSpace(jobName) ? member.Name : $"{member.Name} ({jobName})";

                var crewRow = new GUIFrame(new RectTransform(new Point(Math.Max(140, crewListBox.Content.Rect.Width), rowH), crewListBox.Content.RectTransform, isFixedSize: true), "ListBoxElement")
                {
                    Color = new Color(210, 235, 240, 110),
                    UserData = charToken,
                    CanBeFocused = false
                };
                var crewLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.84f), crewRow.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.025f
                };
                var jobSprite = jobPrefab?.Icon ?? jobPrefab?.IconSmall;
                if (jobSprite != null)
                {
                    new GUIImage(new RectTransform(new Vector2(0.82f, 0.82f), crewLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), jobSprite, scaleToFit: true)
                    {
                        Color = jobPrefab!.UIColor,
                        CanBeFocused = false
                    };
                }
                var cTick = new GUITickBox(new RectTransform(new Vector2(0.90f, 1f), crewLayout.RectTransform), baseLabel, GUIStyle.SmallFont)
                {
                    UserData = charToken,
                    OnSelected = _ =>
                    {
                        ToggleTokenInActiveSlot(charToken);
                        SyncPermissionPickerButtons();
                        return true;
                    }
                };
                cTick.TextBlock.AutoScaleHorizontal = true;
            }
            XeUiChromeHelper.FlushListBox(crewListBox, 0f);
        }

        private void SyncPermissionPickerButtons(bool skipTextbox = false)
        {
            string csv = GetActiveSlotTags();
            var parsed = XePermissionGuard.ParseTagCsv(csv);
            bool isOpenAll = parsed.Length == 0;
            if (permOpenAllTick != null)
            {
                permOpenAllTick.SetSelected(isOpenAll, callOnSelected: false);
                permOpenAllTick.TextBlock.OverrideTextColor(isOpenAll ? GUIStyle.Green : GUIStyle.TextColorNormal);
            }

            for (int i = 0; i < jobChipTicks.Count; i++)
            {
                var (jobId, tick) = jobChipTicks[i];
                bool selected = parsed.Any(t => string.Equals(t, jobId, StringComparison.OrdinalIgnoreCase));
                tick.SetSelected(selected, callOnSelected: false);
                tick.TextBlock.OverrideTextColor(selected ? GUIStyle.Green : GUIStyle.TextColorNormal);
            }

            if (crewListBox != null)
            {
                foreach (var child in crewListBox.Content.Children)
                {
                    GUITickBox? cTick = child as GUITickBox
                        ?? child.FindChild(c => c is GUITickBox, recursive: true) as GUITickBox;
                    if (cTick != null && cTick.UserData is string charToken)
                    {
                        bool selected = parsed.Any(t => string.Equals(t, charToken, StringComparison.OrdinalIgnoreCase));
                        cTick.SetSelected(selected, callOnSelected: false);
                        cTick.TextBlock.OverrideTextColor(selected ? GUIStyle.Green : GUIStyle.TextColorNormal);
                    }
                }
            }

            if (!skipTextbox && customPermBox != null && !string.Equals(customPermBox.Text, csv, StringComparison.Ordinal))
            {
                customPermBox.Text = csv;
            }
        }

        private void RebuildDeviceListIfChanged(int subId, XeSubPowerGridSnapshot wpSnap)
        {
            if (deviceListBox == null) { return; }
            UpdateRoomPickerBeacons(subId);

            var enrolled = XeWirelessPowerGridService.GetEnrolledForSubmarine(subId);
            var filtered = new List<(XeWirelessPowerEntry Entry, Item? DevItem, string RoomName, float Kw, bool Unwired)>(enrolled.Count);

            bool hasQuery = !string.IsNullOrEmpty(deviceSearchQuery);
            bool hasRoomFilter = !string.IsNullOrEmpty(deviceRoomFilter);

            for (int i = 0; i < enrolled.Count; i++)
            {
                var entry = enrolled[i];
                if (tierFilter >= 0 && (int)entry.Tier != tierFilter) { continue; }
                var dev = Entity.FindEntityByID(entry.EntityId) as Item;
                string roomName = GetRoomName(entry.EntityId);
                if (hasRoomFilter && !string.Equals(roomName, deviceRoomFilter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (hasQuery)
                {
                    string name = dev != null && !dev.Removed ? dev.Name : string.Empty;
                    string idStr = dev?.Prefab?.Identifier.Value ?? string.Empty;
                    string combinedName = string.IsNullOrEmpty(roomName) ? name : $"{name} {roomName}";
                    bool matches = XeSearchMatcher.Matches(deviceSearchQuery, combinedName, idStr);
                    if (!matches) { continue; }
                }
                float kw = XeWirelessPowerGridService.GetItemInstantWatts(dev) / 1000f;
                bool unwired = XeWirelessPowerGridService.HasUnwiredSupply(dev);
                filtered.Add((entry, dev, roomName, kw, unwired));
            }

            // Stable sort: unwired (wireless active/standby) > still wired directly, then tier, then EntityId.
            // Keeps rows stationary even when pumps/engines toggle on and off so hover & clicks never jump.
            filtered.Sort((a, b) =>
            {
                int unwiredCmp = (a.Unwired ? 0 : 1).CompareTo(b.Unwired ? 0 : 1);
                if (unwiredCmp != 0) { return unwiredCmp; }
                int tierCmp = ((int)a.Entry.Tier).CompareTo((int)b.Entry.Tier);
                if (tierCmp != 0) { return tierCmp; }
                return a.Entry.EntityId.CompareTo(b.Entry.EntityId);
            });

            int rowW = Math.Max(180, deviceListBox.Content.Rect.Width - 2);
            var structSb = new StringBuilder(filtered.Count * 10 + 32);
            structSb.Append(subId).Append('|').Append(tierFilter)
                    .Append('|').Append(deviceSearchQuery)
                    .Append('|').Append(deviceRoomFilter)
                    .Append('|').Append(rowW).Append('|');

            var sigSb = new StringBuilder(filtered.Count * 16 + 32);
            sigSb.Append(structSb);
            for (int i = 0; i < filtered.Count; i++)
            {
                var r = filtered[i];
                structSb.Append(r.Entry.EntityId).Append(':').Append((int)r.Entry.Tier).Append(';');
                sigSb.Append(r.Entry.EntityId).Append(':').Append((int)r.Entry.Tier)
                     .Append(':').Append(r.Kw.ToString("0.0"))
                     .Append(':').Append(r.Unwired ? 'U' : 'W').Append(';');
            }

            string sig = sigSb.ToString();
            if (string.Equals(sig, lastDeviceListSignature, StringComparison.Ordinal)) { return; }
            lastDeviceListSignature = sig;

            if (emptyDeviceLabel != null)
            {
                emptyDeviceLabel.Visible = filtered.Count == 0;
            }

            string structSig = structSb.ToString();
            if (string.Equals(structSig, lastDeviceStructureSignature, StringComparison.Ordinal) &&
                deviceRowCache.Count == filtered.Count)
            {
                for (int i = 0; i < filtered.Count; i++)
                {
                    var (entry, _, room, kw, unwired) = filtered[i];
                    var row = deviceRowCache[i];
                    ResolveDeviceRowVisuals(entry, room, kw, unwired, out string statusText, out Color nameColor, out Color subColor, out LocalizedString? rowTooltip, out string lampStyle, out bool lampLit, out string tierLbl, out Color tierClr);
                    row.CurrentTier = entry.Tier;
                    XeUiChromeHelper.ApplyLampStyle(row.Lamp, lampStyle, lampLit);
                    row.TitleBlock.TextColor = nameColor;
                    row.SubBlock.Text = $"{room} · {statusText}";
                    row.SubBlock.TextColor = subColor;
                    row.TitleBlock.ToolTip = rowTooltip ?? string.Empty;
                    row.SubBlock.ToolTip = rowTooltip ?? string.Empty;
                    row.Lamp.ToolTip = rowTooltip ?? string.Empty;
                    row.TierBtn.Text = tierLbl;
                    row.TierBtn.TextColor = tierClr;
                }
                return;
            }

            lastDeviceStructureSignature = structSig;
            float prevScroll = deviceListBox.BarScroll;
            deviceListBox.ClearChildren();
            deviceRowCache.Clear();
            locateButtons.Clear();
            if (filtered.Count == 0) { return; }

            int rowH = Math.Max(36, GUI.IntScale(38f));
            for (int i = 0; i < filtered.Count; i++)
            {
                var (entry, devItem, room, kw, unwired) = filtered[i];
                ushort devId = entry.EntityId;
                string devName = devItem != null && !devItem.Removed
                    ? devItem.Name
                    : TextManager.Get("xe.ui.unknownitem").Fallback("Device").Value;

                ResolveDeviceRowVisuals(entry, room, kw, unwired, out string statusText, out Color nameColor, out Color subColor, out LocalizedString? rowTooltip, out string devLampStyle, out bool lampLit, out string tierLbl, out Color tierClr);

                var rowFrame = new GUIFrame(new RectTransform(new Point(rowW, rowH), deviceListBox.Content.RectTransform, isFixedSize: true), "ListBoxElement")
                {
                    Color = new Color(210, 235, 240, 120)
                };
                var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.965f, 0.80f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.014f
                };

                var devLamp = new GUITickBox(new RectTransform(new Vector2(0.56f, 0.56f), rowLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), string.Empty, GUIStyle.SmallFont, devLampStyle)
                {
                    Selected = lampLit
                };
                XeUiChromeHelper.MakeReadOnlyLamp(devLamp);

                var devSprite = devItem?.Prefab?.InventoryIcon ?? devItem?.Prefab?.Sprite;
                if (devSprite != null)
                {
                    Color spriteClr = devItem!.Prefab.InventoryIcon != null
                        ? devItem.Prefab.InventoryIconColor
                        : devItem.Prefab.SpriteColor;
                    new GUIImage(new RectTransform(new Vector2(0.84f, 0.84f), rowLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), devSprite, scaleToFit: true)
                    {
                        Color = spriteClr,
                        CanBeFocused = false
                    };
                }

                var infoCol = new GUILayoutGroup(new RectTransform(new Vector2(0.53f, 1f), rowLayout.RectTransform), isHorizontal: false, Anchor.TopLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.02f
                };
                var titleBlock = new GUITextBlock(new RectTransform(new Vector2(1f, 0.54f), infoCol.RectTransform), devName, nameColor, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    Padding = Vector4.Zero,
                    AutoScaleHorizontal = true
                };
                var subBlock = new GUITextBlock(new RectTransform(new Vector2(1f, 0.44f), infoCol.RectTransform), $"{room} · {statusText}", subColor, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    Padding = Vector4.Zero,
                    AutoScaleHorizontal = true
                };
                if (rowTooltip != null)
                {
                    titleBlock.ToolTip = rowTooltip;
                    subBlock.ToolTip = rowTooltip;
                    devLamp.ToolTip = rowTooltip;
                }

                var rowRefs = new DeviceRowRefs
                {
                    EntityId = devId,
                    Lamp = devLamp,
                    TitleBlock = titleBlock,
                    SubBlock = subBlock,
                    CurrentTier = entry.Tier
                };

                var tierBtn = new GUIButton(new RectTransform(new Vector2(0.13f, 0.80f), rowLayout.RectTransform), tierLbl, Alignment.Center, "GUIButtonSmallFreeScale")
                {
                    TextColor = tierClr,
                    OnClicked = (_, _) =>
                    {
                        var next = (XePowerPriorityTier)(((int)rowRefs.CurrentTier + 1) % 3);
                        XeCommandBus.RequestWirelessPowerAction(ResolveCommandSourceEntityId(), devId, XeWirelessPowerAction.CycleTier, next, Character.Controlled, terminalId);
                        lastDeviceListSignature = string.Empty;
                        return true;
                    }
                };
                tierBtn.TextBlock.AutoScaleHorizontal = true;
                rowRefs.TierBtn = tierBtn;
                deviceRowCache.Add(rowRefs);

                var locateBtn = XeUiChromeHelper.CreateFramedIconButton(
                    new RectTransform(new Vector2(0.84f, 0.84f), rowLayout.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                    XeRuleIconHelper.GetUiIconSprite(XeUiIcon.LocateTarget),
                    TextManager.Get("xe.tip.locate"),
                    () => LocateEntity(devId),
                    out _,
                    XeRuleIconHelper.VanillaIconNormal,
                    iconScale: 0.76f);
                XeCabinetLocatorOverlay.AttachHoldPan(locateBtn, () => devId, () => $"{devName} ({room})");
                locateButtons.Add((locateBtn, devId));

                new GUIButton(new RectTransform(new Vector2(0.68f, 0.68f), rowLayout.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight), Alignment.Center, "GUICancelButton")
                {
                    OnClicked = (_, _) =>
                    {
                        XeCommandBus.RequestWirelessPowerAction(ResolveCommandSourceEntityId(), devId, XeWirelessPowerAction.UnenrollDevice, rowRefs.CurrentTier, Character.Controlled, terminalId);
                        lastDeviceListSignature = string.Empty;
                        return true;
                    }
                };
            }

            XeUiChromeHelper.FlushListBox(deviceListBox, prevScroll);
        }

        private static void ResolveDeviceRowVisuals(
            XeWirelessPowerEntry entry,
            string room,
            float kw,
            bool unwired,
            out string statusText,
            out Color nameColor,
            out Color subColor,
            out LocalizedString? rowTooltip,
            out string lampStyle,
            out bool lampLit,
            out string tierLbl,
            out Color tierClr)
        {
            rowTooltip = null;
            if (!unwired)
            {
                statusText = TextManager.Get("xe.power.dev.wiredpending").Fallback("Wired (Unplug)").Value;
                nameColor = GUIStyle.Orange;
                subColor = GUIStyle.Orange;
                rowTooltip = TextManager.Get("xe.power.dev.wiredpending.tip");
                lampStyle = "IndicatorLightYellow";
                lampLit = true;
            }
            else if (kw > 0.01f)
            {
                statusText = $"{kw:0.0}kW";
                nameColor = entry.Tier switch
                {
                    XePowerPriorityTier.Critical => GUIStyle.Yellow,
                    XePowerPriorityTier.Low => new Color(130, 180, 255, 255),
                    _ => Color.LightCyan
                };
                subColor = GUIStyle.TextColorDim;
                lampStyle = "IndicatorLightGreen";
                lampLit = true;
            }
            else
            {
                statusText = TextManager.Get("xe.power.dev.standby").Fallback("Standby").Value;
                nameColor = GUIStyle.TextColorNormal;
                subColor = GUIStyle.TextColorDim;
                lampStyle = "IndicatorLightYellow";
                lampLit = false;
            }

            tierClr = entry.Tier switch
            {
                XePowerPriorityTier.Critical => GUIStyle.Yellow,
                XePowerPriorityTier.Low => GUIStyle.Blue,
                _ => GUIStyle.TextColorBright
            };
            tierLbl = entry.Tier switch
            {
                XePowerPriorityTier.Critical => TextManager.Get("xe.wpower.tier.critical").Fallback("CRIT").Value,
                XePowerPriorityTier.Low => TextManager.Get("xe.wpower.tier.low").Fallback("LOW").Value,
                _ => TextManager.Get("xe.wpower.tier.standard").Fallback("STD").Value
            };
        }

        private static float ComputeSubXeSystemWatts(int subId)
        {
            if (subId == 0) { return 0f; }
            float totalW = 0f;
            var nodes = XenoEnergistics.Network.XeNodeRegistry.GetNodes();
            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                if (node == null || node.Removed || node.ParentInventory != null || node.Submarine?.ID != subId)
                {
                    continue;
                }
                XenoEnergistics.Network.XeNodeRegistry.GetCachedPowerComponents(node, out var controller, out var powered);
                if (controller != null)
                {
                    if (controller.IsHealthy)
                    {
                        totalW += Math.Max(0f, controller.PowerConsumption);
                    }
                }
                else if (powered != null && node.ConditionPercentage > 0.01f)
                {
                    totalW += Math.Max(0f, powered.PowerConsumption);
                }
            }
            return totalW;
        }

        private static string BuildPowerBreakdownTooltip(
            int subId,
            XeGridEnergySnapshot poolSnap,
            XeSubPowerGridSnapshot wpSnap,
            float supplyWatts)
        {
            float safeSupplyW = Math.Max(0f, supplyWatts);
            float wirelessW = Math.Max(0f, wpSnap.TotalDemandWatts);
            float xeSelfW = ComputeSubXeSystemWatts(subId);
            float chargeW = Math.Max(0f, poolSnap.NetFlowWatts);
            float otherWiredW = Math.Max(0f, safeSupplyW - wirelessW - xeSelfW - chargeW);

            return TextManager.GetWithVariables(
                "xe.power.breakdown.tip",
                ("%1", $"{safeSupplyW / 1000f:0.00}"),
                ("%2", $"{wirelessW / 1000f:0.00}"),
                ("%3", $"{xeSelfW / 1000f:0.00}"),
                ("%4", $"{chargeW / 1000f:0.00}"),
                ("%5", $"{otherWiredW / 1000f:0.00}"))
                .Fallback(
                    $"Ship Power Breakdown ({safeSupplyW / 1000f:0.00} kW):\n" +
                    $"· Ship Wireless: {wirelessW / 1000f:0.00} kW\n" +
                    $"· XE System Self: {xeSelfW / 1000f:0.00} kW (Host/Drives/Machines/Panels)\n" +
                    $"· Matrix Charging: {chargeW / 1000f:0.00} kW\n" +
                    $"· Other Wired Grid: {otherWiredW / 1000f:0.00} kW (Unenrolled lights/doors/relays)").Value;
        }

        private void DrawTrendLegend(SpriteBatch sb, GUICustomComponent component)
        {
            var r = component.Rect;
            if (r.Width <= 40 || r.Height <= 8) { return; }

            var font = GUIStyle.SmallFont;
            string chargeBase = TextManager.Get("xe.power.legend.charge").Fallback("Charge").Value;
            string genBase = TextManager.Get("xe.power.legend.gen").Fallback("Total").Value;
            string loadBase = TextManager.Get("xe.power.legend.load").Fallback("Wireless").Value;

            bool hasLatest = XePowerTrendHistory.TryGetLatest(GetTerminalSubmarineId(), out var latest);
            string l1 = hasLatest ? $"{chargeBase} {latest.EnergyRatio * 100f:0}%" : chargeBase;
            string l2 = hasLatest ? $"{genBase} {latest.ReactorOutputWatts / 1000f:0.0}kW" : genBase;
            string l3 = hasLatest ? $"{loadBase} {latest.WirelessLoadWatts / 1000f:0.0}kW" : loadBase;

            Color c1 = new(85, 235, 155, 255);
            Color c2 = new(255, 210, 85, 255);
            Color c3 = new(80, 225, 255, 255);

            const float swatchW = 10f;
            const float gapAfterSwatch = 4f;
            const float gapBetween = 10f;
            float w1 = font.MeasureString(l1).X;
            float w2 = font.MeasureString(l2).X;
            float w3 = font.MeasureString(l3).X;
            float totalW = (swatchW + gapAfterSwatch) * 3f + w1 + w2 + w3 + gapBetween * 2f;
            float scale = totalW > r.Width ? Math.Max(0.60f, r.Width / totalW) : 1f;
            float x = Math.Max(r.X, r.Right - totalW * scale);
            float cy = r.Y + r.Height * 0.5f;

            void DrawItem(Color c, string text, float textW)
            {
                int sw = Math.Max(4, (int)MathF.Round(swatchW * scale));
                int sy = (int)MathF.Round(cy - 2f);
                GUI.DrawRectangle(sb, new Rectangle((int)MathF.Round(x), sy, sw, 4), c, isFilled: true);
                x += (swatchW + gapAfterSwatch) * scale;
                font.DrawString(sb, text, new Vector2(MathF.Round(x), MathF.Round(cy - font.LineHeight * scale * 0.5f)), GUIStyle.TextColorDim, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
                x += (textW + gapBetween) * scale;
            }

            DrawItem(c1, l1, w1);
            DrawItem(c2, l2, w2);
            DrawItem(c3, l3, w3);
        }

        private void DrawTrendGraph(SpriteBatch sb, GUICustomComponent component)
        {
            var outer = component.Rect;
            if (outer.Width <= 20 || outer.Height <= 20) { return; }

            GUI.DrawRectangle(sb, new Vector2(outer.X, outer.Y), new Vector2(outer.Width, outer.Height), new Color(8, 13, 19, 245), isFilled: true);

            var font = GUIStyle.SmallFont;
            int subId = GetTerminalSubmarineId();
            int count = XePowerTrendHistory.CopySamples(subId, trendBuffer);

            float peakWatts = 1000f;
            for (int i = 0; i < count; i++)
            {
                if (trendBuffer[i].ReactorOutputWatts > peakWatts) { peakWatts = trendBuffer[i].ReactorOutputWatts; }
                if (trendBuffer[i].WirelessLoadWatts > peakWatts) { peakWatts = trendBuffer[i].WirelessLoadWatts; }
            }
            float maxKw = XePowerTrendHistory.ComputeNicePowerCeilingKw(peakWatts);
            float maxWatts = maxKw * 1000f;
            string topKwLbl = $"{maxKw:0}kW";
            string midKwLbl = $"{maxKw * 0.5f:0.#}kW";

            float padL = 36f;
            float maxRightLblW = Math.Max(font.MeasureString(topKwLbl).X, font.MeasureString(midKwLbl).X);
            float padR = Math.Max(44f, maxRightLblW + 10f);
            float padT = 22f;
            float padB = 18f;
            Vector2 plotPos = new Vector2(outer.X + padL, outer.Y + padT);
            Vector2 plotSize = new Vector2(Math.Max(24f, outer.Width - padL - padR), Math.Max(24f, outer.Height - padT - padB));

            const float axisTitleScale = 0.85f;
            string leftAxisTitle = TextManager.Get("xe.power.axis.charge").Fallback("Charge%").Value;
            string rightAxisTitle = TextManager.Get("xe.power.axis.power").Fallback("Power kW").Value;
            font.DrawString(sb, leftAxisTitle, new Vector2(outer.X + 3f, outer.Y + 2f), new Color(110, 225, 165, 235), 0f, Vector2.Zero, axisTitleScale, SpriteEffects.None, 0f);
            float rightTitleW = font.MeasureString(rightAxisTitle).X * axisTitleScale;
            font.DrawString(sb, rightAxisTitle, new Vector2(Math.Max(plotPos.X, outer.Right - rightTitleW - 3f), outer.Y + 2f), new Color(255, 210, 90, 235), 0f, Vector2.Zero, axisTitleScale, SpriteEffects.None, 0f);

            for (int g = 0; g <= 4; g++)
            {
                float frac = g / 4f;
                float gy = plotPos.Y + plotSize.Y * (1f - frac);
                GUI.DrawLine(sb, new Vector2(plotPos.X, gy), new Vector2(plotPos.X + plotSize.X, gy), new Color(45, 65, 80, 140), width: 1f);
            }
            GUI.DrawRectangle(sb, plotPos, plotSize, new Color(75, 100, 120, 180), isFilled: false);

            GUI.DrawString(sb, new Vector2(outer.X + 3f, plotPos.Y - 4f), "100%", new Color(110, 225, 165, 220), font: font);
            GUI.DrawString(sb, new Vector2(outer.X + 6f, plotPos.Y + plotSize.Y * 0.5f - 7f), "50%", GUIStyle.TextColorDim, font: font);
            GUI.DrawString(sb, new Vector2(outer.X + 10f, plotPos.Y + plotSize.Y - 12f), "0%", GUIStyle.TextColorDim, font: font);

            float xLblY = plotPos.Y + plotSize.Y + 2f;
            const float xTickScale = 0.85f;
            string nowLabel = TextManager.Get("xe.power.axis.now").Fallback("Now").Value;
            font.DrawString(sb, "-90s", new Vector2(plotPos.X, xLblY), GUIStyle.TextColorDim, 0f, Vector2.Zero, xTickScale, SpriteEffects.None, 0f);
            float midW = font.MeasureString("-45s").X * xTickScale;
            font.DrawString(sb, "-45s", new Vector2(plotPos.X + (plotSize.X - midW) * 0.5f, xLblY), GUIStyle.TextColorDim, 0f, Vector2.Zero, xTickScale, SpriteEffects.None, 0f);
            float nowW = font.MeasureString(nowLabel).X * xTickScale;
            font.DrawString(sb, nowLabel, new Vector2(plotPos.X + plotSize.X - nowW, xLblY), GUIStyle.TextColorDim, 0f, Vector2.Zero, xTickScale, SpriteEffects.None, 0f);

            GUI.DrawString(sb, new Vector2(plotPos.X + plotSize.X + 4f, plotPos.Y - 4f), topKwLbl, new Color(255, 210, 90, 220), font: font);
            GUI.DrawString(sb, new Vector2(plotPos.X + plotSize.X + 4f, plotPos.Y + plotSize.Y * 0.5f - 7f), midKwLbl, GUIStyle.TextColorDim, font: font);
            GUI.DrawString(sb, new Vector2(plotPos.X + plotSize.X + 4f, plotPos.Y + plotSize.Y - 12f), "0kW", GUIStyle.TextColorDim, font: font);

            if (count == 0)
            {
                string emptyMsg = TextManager.Get("xe.power.trend.empty").Fallback("Collecting power telemetry...").Value;
                Vector2 sz = GUIStyle.SmallFont.MeasureString(emptyMsg);
                GUI.DrawString(sb, new Vector2(plotPos.X + (plotSize.X - sz.X) * 0.5f, plotPos.Y + (plotSize.Y - sz.Y) * 0.5f), emptyMsg, GUIStyle.TextColorDim, font: GUIStyle.SmallFont);
                return;
            }

            float stepX = count > 1 ? plotSize.X / (count - 1) : plotSize.X;

            for (int i = 0; i < count; i++)
            {
                var s = trendBuffer[i];
                float x = count > 1 ? plotPos.X + i * stepX : plotPos.X + plotSize.X * 0.5f;
                float bw = Math.Max(2f, stepX + 0.5f);
                if (s.IsShedding)
                {
                    GUI.DrawRectangle(sb, new Vector2(x - bw * 0.5f, plotPos.Y), new Vector2(bw, plotSize.Y), new Color(215, 50, 45, 55), isFilled: true);
                }

                float eRatio = Math.Clamp(s.EnergyRatio, 0f, 1f);
                if (eRatio > 0.005f)
                {
                    float barH = plotSize.Y * eRatio;
                    GUI.DrawRectangle(sb, new Vector2(x - bw * 0.5f, plotPos.Y + plotSize.Y - barH), new Vector2(bw, barH), new Color(65, 210, 135, 32), isFilled: true);
                }
            }

            Color energyClr = new Color(85, 235, 155, 255);
            Color reactorClr = new Color(255, 210, 85, 255);
            Color wirelessClr = new Color(80, 225, 255, 255);

            for (int i = 1; i < count; i++)
            {
                var prev = trendBuffer[i - 1];
                var curr = trendBuffer[i];
                float x0 = plotPos.X + (i - 1) * stepX;
                float x1 = plotPos.X + i * stepX;

                float ey0 = plotPos.Y + plotSize.Y * (1f - Math.Clamp(prev.EnergyRatio, 0f, 1f));
                float ey1 = plotPos.Y + plotSize.Y * (1f - Math.Clamp(curr.EnergyRatio, 0f, 1f));
                GUI.DrawLine(sb, new Vector2(x0, ey0), new Vector2(x1, ey1), energyClr, width: 2f);

                float ry0 = plotPos.Y + plotSize.Y * (1f - Math.Clamp(prev.ReactorOutputWatts / maxWatts, 0f, 1f));
                float ry1 = plotPos.Y + plotSize.Y * (1f - Math.Clamp(curr.ReactorOutputWatts / maxWatts, 0f, 1f));
                GUI.DrawLine(sb, new Vector2(x0, ry0), new Vector2(x1, ry1), reactorClr, width: 1.8f);

                float wy0 = plotPos.Y + plotSize.Y * (1f - Math.Clamp(prev.WirelessLoadWatts / maxWatts, 0f, 1f));
                float wy1 = plotPos.Y + plotSize.Y * (1f - Math.Clamp(curr.WirelessLoadWatts / maxWatts, 0f, 1f));
                GUI.DrawLine(sb, new Vector2(x0, wy0), new Vector2(x1, wy1), wirelessClr, width: 1.8f);
            }

            Vector2 mouse = PlayerInput.MousePosition;
            if (mouse.X >= plotPos.X && mouse.X <= plotPos.X + plotSize.X &&
                mouse.Y >= plotPos.Y && mouse.Y <= plotPos.Y + plotSize.Y)
            {
                int idx = count <= 1
                    ? 0
                    : Math.Clamp((int)MathF.Round((mouse.X - plotPos.X) / Math.Max(1f, stepX)), 0, count - 1);
                var hs = trendBuffer[idx];
                float hx = count <= 1 ? plotPos.X + plotSize.X * 0.5f : plotPos.X + idx * stepX;
                GUI.DrawLine(sb, new Vector2(hx, plotPos.Y), new Vector2(hx, plotPos.Y + plotSize.Y), Color.White * 0.65f, width: 1f);

                int secAgo = count - 1 - idx;
                string batSeg = hs.VanillaBatteryWatts > 10f ? $"  B:{hs.VanillaBatteryWatts / 1000f:0.0}kW" : string.Empty;
                string readout = $"[-{secAgo}s] E:{hs.EnergyRatio * 100f:0}%  G:{hs.ReactorOutputWatts / 1000f:0.0}kW{batSeg}  W:{hs.WirelessLoadWatts / 1000f:0.0}kW  {hs.NetFlowWatts / 1000f:+0.0;-0.0;0.0}kW";
                float rW = font.MeasureString(readout).X;
                float rx = plotPos.X + Math.Max(0f, (plotSize.X - rW) * 0.5f);
                GUI.DrawString(sb, new Vector2(rx, outer.Y + 2f), readout, Color.WhiteSmoke, new Color(8, 14, 20, 235), 2, font);
            }
        }

        private GUIButton MakeHubModeBtn(GUILayoutGroup row, XePowerHubMode mode, XeUiIcon icon, string key, string fallback, string tipKey, out GUIImage iconImg, out GUITextBlock textBlock)
        {
            return XeUiChromeHelper.CreateIconLabelButton(
                new RectTransform(new Vector2(0.325f, 1f), row.RectTransform),
                XeRuleIconHelper.GetUiIconSprite(icon),
                TextManager.Get(key).Fallback(fallback),
                TextManager.Get(tipKey),
                () =>
                {
                    var ctrl = FindPrimaryController();
                    if (ctrl?.Item == null) { return; }
                    XeCommandBus.RequestUpdatePowerHubMode(ctrl.Item.ID, mode, Character.Controlled, terminalId);
                    RefreshLive(forceSyncControls: false);
                },
                out iconImg,
                out textBlock,
                style: "GUIButtonSmall",
                iconRatio: 0.25f,
                iconScale: 0.78f);
        }

        private void SendControllerConfigUpdate()
        {
            var ctrl = FindPrimaryController();
            if (ctrl?.Item == null || ctrl.Item.Removed) { return; }

            XeCommandBus.RequestUpdateControllerConfig(
                ctrl.Item.ID,
                new XeControllerConfig
                {
                    StorageIdTags = workingStorageTags ?? string.Empty,
                    AdminIdTags = workingAdminTags ?? string.Empty,
                    CraftIdTags = workingCraftTags ?? string.Empty,
                    RestartDelaySeconds = Math.Clamp(workingRestartDelay, 0f, 30f)
                },
                Character.Controlled,
                terminalId);
        }

        private int GetTerminalSubmarineId()
        {
            var termItem = Entity.FindEntityByID(terminalId) as Item;
            return termItem?.Submarine?.ID ?? 0;
        }

        private static bool IsSubmarineDocked(int subId)
        {
            if (subId == 0 || Submarine.Loaded == null) { return false; }
            foreach (var s in Submarine.Loaded)
            {
                if (s != null && s.ID == subId && s.DockedTo != null)
                {
                    foreach (var _ in s.DockedTo)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private ushort ResolveCommandSourceEntityId()
        {
            var ctrl = FindPrimaryController();
            if (ctrl?.Item != null && !ctrl.Item.Removed) { return ctrl.Item.ID; }
            return terminalId;
        }

        private XeControllerComponent? FindPrimaryController()
        {
            int subId = GetTerminalSubmarineId();
            if (subId == 0) { return null; }
            var nodes = XenoEnergistics.Network.XeNodeRegistry.GetNodes();
            XeControllerComponent? best = null;
            for (int i = 0; i < nodes.Count; i++)
            {
                var n = nodes[i];
                if (n == null || n.Removed || n.ParentInventory != null || n.Submarine?.ID != subId) { continue; }
                var ctrl = n.GetComponent<XeControllerComponent>();
                if (ctrl == null) { continue; }
                if (best == null || n.ID < best.Item.ID)
                {
                    best = ctrl;
                }
            }
            return best;
        }

        private IReadOnlyList<ushort> FindEnergyCellDriveIds()
        {
            energyCellDriveIds.Clear();
            int subId = GetTerminalSubmarineId();

            if (currentDirectory.HasValue && currentDirectory.Value.Drives != null)
            {
                var drives = currentDirectory.Value.Drives;
                for (int i = 0; i < drives.Length; i++)
                {
                    if (DriveContainsEnergyCell(drives[i].DriveId))
                    {
                        energyCellDriveIds.Add(drives[i].DriveId);
                    }
                }
            }

            if (energyCellDriveIds.Count == 0 && subId != 0)
            {
                var nodes = XenoEnergistics.Network.XeNodeRegistry.GetNodes();
                for (int i = 0; i < nodes.Count; i++)
                {
                    var n = nodes[i];
                    if (n == null || n.Removed || n.ParentInventory != null || n.Submarine?.ID != subId) { continue; }
                    if (n.GetComponent<XeDriveComponent>() != null && DriveContainsEnergyCell(n.ID))
                    {
                        energyCellDriveIds.Add(n.ID);
                    }
                }
            }

            return energyCellDriveIds;
        }

        private static bool DriveContainsEnergyCell(ushort driveId)
        {
            if (Entity.FindEntityByID(driveId) is not Item driveItem || driveItem.Removed) { return false; }
            var inv = driveItem.GetComponent<ItemContainer>()?.Inventory;
            if (inv == null) { return false; }
            for (int s = 0; s < inv.Capacity; s++)
            {
                foreach (var it in inv.GetItemsAt(s))
                {
                    if (it != null && !it.Removed && it.GetComponent<XeEnergyCellComponent>() != null)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private void LocateEnergyCellDrives()
        {
            var ids = FindEnergyCellDriveIds();
            if (ids.Count == 0)
            {
                TerminalViewModel.Instance.SetFeedback(terminalId, XeCommandResult.Fail(XeResultCode.ItemNotFound, "xe.power.matrix.nocells"));
                return;
            }
            string label = TextManager.Get("xe.power.matrix").Fallback("XE Energy Matrix").Value;
            XeCabinetLocatorOverlay.Highlight(ids, label);
            XeCabinetLocatorOverlay.CloseActiveTerminalForLocate(terminalId);
            TerminalViewModel.Instance.SetFeedback(terminalId, XeCommandResult.Ok(ids.Count, "xe.msg.located"));
        }

        private static readonly Identifier MobileBatteryTag = new("mobilebattery");

        private static Item? FindControllerBattery(Item controllerItem)
        {
            var inv = controllerItem.GetComponent<ItemContainer>()?.Inventory;
            if (inv == null) { return null; }
            for (int i = 0; i < inv.Capacity; i++)
            {
                foreach (var it in inv.GetItemsAt(i))
                {
                    if (it != null && !it.Removed && it.HasTag(MobileBatteryTag)) { return it; }
                }
            }
            return null;
        }

        private void LocateEntity(ushort entityId)
        {
            if (entityId == 0) { return; }
            string label = Entity.FindEntityByID(entityId) is Item item && !item.Removed
                ? $"{item.Name} ({GetRoomName(entityId)})"
                : GetRoomName(entityId);
            XeCabinetLocatorOverlay.Highlight(new[] { entityId }, label);
            XeCabinetLocatorOverlay.CloseActiveTerminalForLocate(terminalId);
            TerminalViewModel.Instance.SetFeedback(terminalId, XeCommandResult.Ok(1, "xe.msg.located"));
        }

        private void OpenOrLocateDevice(ushort devId)
        {
            if (Entity.FindEntityByID(devId) is Item targetItem && !targetItem.Removed &&
                Character.Controlled is { } actor && !actor.Removed)
            {
                if (actor.CanInteractWith(targetItem))
                {
                    actor.SelectedItem = targetItem;
                    return;
                }
            }
            LocateEntity(devId);
        }

        private static string GetRoomName(ushort entityId)
        {
            if (Entity.FindEntityByID(entityId) is Item item && !item.Removed && item.CurrentHull != null)
            {
                string resolved = XeSubmarineMinimapWidget.ResolveHullRoomName(item.CurrentHull);
                if (!string.IsNullOrWhiteSpace(resolved))
                {
                    return resolved;
                }
            }
            return TextManager.Get("xe.ui.roomunknown").Fallback("Unknown Room").Value;
        }
    }
}
#endif
