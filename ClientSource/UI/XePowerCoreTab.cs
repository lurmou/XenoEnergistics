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
    public sealed partial class XePowerCoreTab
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
            coreParamsSummaryLabel = new GUITextBlock(new RectTransform(new Vector2(0.66f, 1f), paramRow.RectTransform), "15%  100%  5s", GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.CenterLeft)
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
                Color = XeUiPalette.PanelDark,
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
                Color = XeUiPalette.PanelDark,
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
                Color = XeUiPalette.PanelDark,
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
                Color = XeUiPalette.PanelDark,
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
                TextManager.Get("xe.power.room.hint").Fallback("Click any room to filter & auto-close  Cyan = has devices  Gold = active"),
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
                            .Fallback($"Charging {flowKwAbs} kW  full in ~{durStr}").Value
                        : TextManager.GetWithVariables("xe.power.matrix.discharging", ("%1", flowKwAbs), ("%2", durStr))
                            .Fallback($"Discharging {flowKwAbs} kW  empty in ~{durStr}").Value;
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
                    matrixSummaryLabel.SetRichText(XeUiPalette.JoinMetrics(
                        $"‖color:{chargeHex}‖{storedKj:0}/{capKj:0} kJ ({pct:0}%)‖color:end‖",
                        $"‖color:{etaHex}‖{etaText}‖color:end‖",
                        $"‖color:{dimHex}‖{cellStr}‖color:end‖"));
                }
                else
                {
                    matrixSummaryLabel.SetRichText(XeUiPalette.JoinMetrics(
                        $"‖color:{dimHex}‖{etaText}‖color:end‖",
                        $"‖color:{dimHex}‖{cellStr}‖color:end‖"));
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
            XeUiChromeHelper.SetIconLabelButtonColors(hubModeXeBtn, hubModeXeIcon, hubModeXeLabel, activeHubMode == XePowerHubMode.XeOnly, XeUiPalette.TextMintBright, new Color(165, 182, 186, 255), alsoStyleBg: true);
            XeUiChromeHelper.SetIconLabelButtonColors(hubModePeakBtn, hubModePeakIcon, hubModePeakLabel, activeHubMode == XePowerHubMode.PeakShave, XeUiPalette.TextMintBright, new Color(165, 182, 186, 255), alsoStyleBg: true);
            XeUiChromeHelper.SetIconLabelButtonColors(hubModeFullBtn, hubModeFullIcon, hubModeFullLabel, activeHubMode == XePowerHubMode.FullEmergency, XeUiPalette.TextMintBright, new Color(165, 182, 186, 255), alsoStyleBg: true);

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
                if (hubReserveSlider != null && GUIScrollBar.DraggingBar != hubReserveSlider)
                {
                    hubReserveSlider.BarScrollValue = curRes * 100f;
                }
                if (hubChargeCapSlider != null && GUIScrollBar.DraggingBar != hubChargeCapSlider)
                {
                    hubChargeCapSlider.BarScrollValue = curCap * 100f;
                }
                if (ctrlDelaySlider != null && GUIScrollBar.DraggingBar != ctrlDelaySlider)
                {
                    ctrlDelaySlider.BarScrollValue = workingRestartDelay;
                }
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
                        .Fallback($"Res {curRes * 100f:0}%  Chg Off  Delay {workingRestartDelay:0}s").Value;
                    coreParamsSummaryLabel.TextColor = GUIStyle.Orange;
                }
                else
                {
                    coreParamsSummaryLabel.Text = TextManager.GetWithVariables(
                        "xe.power.coreparams.summary",
                        ("%1", $"{curRes * 100f:0}"),
                        ("%2", $"{curCap * 100f:0}"),
                        ("%3", $"{workingRestartDelay:0}"))
                        .Fallback($"Reserve {curRes * 100f:0}%  Cap {curCap * 100f:0}%  Delay {workingRestartDelay:0}s").Value;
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
                    .Fallback($"Wireless: {wpSnap.EnrolledCount} dev  {wpSnap.TotalDemandWatts / 1000f:0.0} kW  {healthText}").Value;
                XeUiChromeHelper.ApplyLampStyle(wirelessLamp, lampStyle, wpSnap.EnrolledCount > 0);
                wirelessLamp.TextBlock.SetRichText(XeUiPalette.JoinMetrics(
                    $"‖color:{XMLExtensions.ToStringHex(healthColor)}‖{summary}‖color:end‖",
                    $"‖color:#c8d6dc‖{profName}‖color:end‖"));
                if (wirelessLampHoverHost != null)
                {
                    wirelessLampHoverHost.ToolTip = RichString.Rich(TextManager.GetWithVariables(
                        "xe.power.health.tip",
                        ("%1", $"{wpSnap.Tier0Voltage * 100f:0}"),
                        ("%2", $"{wpSnap.Tier1Voltage * 100f:0}"),
                        ("%3", $"{wpSnap.Tier2Voltage * 100f:0}"))
                        .Fallback($"Tier Power Delivery:\n‖color:#f2c44d‖Critical {wpSnap.Tier0Voltage * 100f:0}%‖color:end‖   ‖color:#c8d6dc‖Standard {wpSnap.Tier1Voltage * 100f:0}%‖color:end‖   ‖color:#8da2ad‖Low {wpSnap.Tier2Voltage * 100f:0}%‖color:end‖"));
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
                wirelessEmaLabel.SetRichText(XeUiPalette.JoinMetrics(
                    $"‖color:#c8d6dc‖{emaTxt}‖color:end‖",
                    $"‖color:#ebf4f6‖{supplyTxt}‖color:end‖"));

                string breakdownTip = BuildPowerBreakdownTooltip(subId, poolSnap, wpSnap, supplyW);
                wirelessEmaLabel.ToolTip = RichString.Rich(breakdownTip);
                string legendFooter = TextManager.Get("xe.power.trend.legend").Value;
                string trendTip = string.IsNullOrEmpty(legendFooter) ? breakdownTip : $"{breakdownTip}\n\n{legendFooter}";
                RichString richTrendTip = RichString.Rich(trendTip);
                if (trendLegendComp != null) { trendLegendComp.ToolTip = richTrendTip; }
                if (trendGraphComp != null) { trendGraphComp.ToolTip = richTrendTip; }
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
    }
}
#endif
