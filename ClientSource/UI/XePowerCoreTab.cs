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
        private bool xeNodesExpanded;

        // Trend Graph UI
        private GUITextBlock? trendStatusLabel;
        private GUICustomComponent? trendLegendComp;
        private GUICustomComponent? trendGraphComp;
        private XeSubPowerBalance lastPowerBalance;
        private float lastTier0W;
        private float lastTier1W;
        private float lastTier2W;
        private bool hasPowerBalanceSnapshot;
        public bool DebugForceShowBreakdownCard { get; set; }
        public bool DebugForceShiftExpandBreakdown { get; set; }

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
            public GUIButton CritBtn = null!;
            public GUIButton StdBtn = null!;
            public GUIButton LowBtn = null!;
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
            BuildGridPickerOverlay(root);
            BuildPermissionModalOverlay(root);
        }

        public void Cleanup()
        {
            InvalidateBreakdownCardCache();
            roomPickerMap?.Cleanup();
            roomPickerMap = null;
            roomPickerPopover = null;
            bulkActionPopover = null;
            coreSettingsBackdrop = null;
            gridPickerBackdrop = null;
        }

        public void OnTabActivated()
        {
            ClosePermissionPicker();
            CloseCoreSettingsOverlay();
            CloseGridPickerOverlay();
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

            // 1) Compact Energy Matrix Summary Header (0.075 — top header already hosts the live kJ bar)
            var matrixFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.075f), leftCol.RectTransform), "InnerFrameDark");
            var matrixHdr = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.80f), matrixFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.24f, 1f), matrixHdr.RectTransform), TextManager.Get("xe.power.matrix").Fallback("XE Energy Matrix"), Color.LightGreen, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                ToolTip = TextManager.Get("xe.tip.matrix"),
                AutoScaleHorizontal = true
            };
            matrixSummaryLabel = new GUITextBlock(new RectTransform(new Vector2(0.68f, 1f), matrixHdr.RectTransform), string.Empty, GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                ToolTip = TextManager.Get("xe.tip.matrix"),
                AutoScaleHorizontal = true
            };
            locateMatrixBtn = XeUiKit.IconButton(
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

            // 2) Native 90s 3-Curve Trend Chart (0.445 — reclaimed height from removed duplicate energy bar)
            var trendFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.445f), leftCol.RectTransform), "InnerFrameDark");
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
                CanBeFocused = true,
                HoverCursor = CursorState.Default
            };

            trendGraphComp = new GUICustomComponent(new RectTransform(new Vector2(1f, 0.84f), trendCol.RectTransform), DrawTrendGraph, null)
            {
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
            locateCtrlBtn = XeUiKit.IconButton(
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
            ctrlUpsLabel = new GUITextBlock(new RectTransform(new Vector2(0.40f, 1f), ctrlSubHdr.RectTransform), string.Empty, XeUiPalette.TextDim, GUIStyle.SmallFont, Alignment.CenterRight)
            {
                Padding = Vector4.Zero,
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var coreBody = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.72f), ctrlCol.RectTransform), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.022f
            };

            // Row A: Energy Modes (3-way primary control)
            var modeRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.165f), coreBody.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            hubModeXeBtn = MakeHubModeBtn(modeRow, XePowerHubMode.XeOnly, XeUiIcon.PowerXeOnly, "xe.powerhub.mode.xeonly", "XE Only", "xe.tip.powermode.onlyxe", out hubModeXeIcon, out hubModeXeLabel);
            hubModePeakBtn = MakeHubModeBtn(modeRow, XePowerHubMode.PeakShave, XeUiIcon.PowerPeakShave, "xe.powerhub.mode.peakshave", "Peak Shave", "xe.tip.powermode.peakshave", out hubModePeakIcon, out hubModePeakLabel);
            hubModeFullBtn = MakeHubModeBtn(modeRow, XePowerHubMode.FullEmergency, XeUiIcon.PowerFullBackup, "xe.powerhub.mode.fullemergency", "Full Backup", "xe.tip.powermode.emergency", out hubModeFullIcon, out hubModeFullLabel);

            BuildPowerGridRow(coreBody);

            // Row B: Compact Core Parameters Summary + Settings Modal Button
            var paramRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.145f), coreBody.RectTransform), isHorizontal: true, Anchor.CenterLeft)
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
            coreSettingsBtn = XeUiKit.IconButton(
                new RectTransform(new Vector2(0.96f, 0.96f), paramRow.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetSettingsGearSprite(),
                $"{TextManager.Get("xe.power.coresettings.btn").Fallback("Settings").Value}\n{TextManager.Get("xe.power.coreparams.tip").Value}",
                OpenCoreSettingsOverlay,
                out _,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.74f);

            // Row C: Storage Access Permission Summary + Visual Picker Button
            var storageRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.145f), coreBody.RectTransform), isHorizontal: true, Anchor.CenterLeft)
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
            storagePermEditBtn = XeUiKit.IconButton(
                new RectTransform(new Vector2(0.96f, 0.96f), storageRow.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetEditPencilSprite(),
                $"{TextManager.Get("xe.perm.btn").Fallback("Permissions").Value}\n{TextManager.Get("xe.tip.perms").Value}",
                () => OpenPermissionPicker(3),
                out _,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.72f);

            // Row D: Admin Permission Summary + Visual Picker Button
            var adminRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.145f), coreBody.RectTransform), isHorizontal: true, Anchor.CenterLeft)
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
            adminPermEditBtn = XeUiKit.IconButton(
                new RectTransform(new Vector2(0.96f, 0.96f), adminRow.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetEditPencilSprite(),
                $"{TextManager.Get("xe.perm.btn").Fallback("Permissions").Value}\n{TextManager.Get("xe.tip.perms").Value}",
                () => OpenPermissionPicker(1),
                out _,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.72f);

            // Row E: Craft Permission Summary + Visual Picker Button
            var craftRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.145f), coreBody.RectTransform), isHorizontal: true, Anchor.CenterLeft)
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
            craftPermEditBtn = XeUiKit.IconButton(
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
            XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(0.84f, 0.84f), hdr.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight), string.Empty, Alignment.Center, "GUICancelButton"), _w =>
            {
                _w.ToolTip = TextManager.Get("xe.perm.close").Fallback("Close");
                _w.OnClicked = (_, _) =>
                {
                    CloseCoreSettingsOverlay();
                    return true;
                };
            });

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
            hubGridChargeToggleBtn = XeUiKit.IconButton(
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
            CloseGridPickerOverlay();
            CloseRoomPickerPopover();
            CloseBulkActionPopover();
            if (coreSettingsBackdrop != null)
            {
                coreSettingsBackdrop.Visible = true;
                RefreshLive(forceSyncControls: true);
                XeUiKit.FlushLayout(coreSettingsBackdrop, commitVisible: true);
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
            permOpenAllTick = XeUiKit.Init(XeUiKit.CreateTickBox(new RectTransform(new Vector2(0.36f, 1f), hdr.RectTransform), TextManager.Get("xe.perm.all").Fallback("Everyone"), GUIStyle.SmallFont), _w =>
            {
                _w.OnSelected = _ =>
                {
                    SetActiveSlotTags(string.Empty);
                    SyncPermissionPickerButtons();
                    return true;
                };
            });
            permOpenAllTick.TextBlock.AutoScaleHorizontal = true;
            XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(0.84f, 0.84f), hdr.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight), string.Empty, Alignment.Center, "GUICancelButton"), _w =>
            {
                _w.ToolTip = TextManager.Get("xe.perm.close").Fallback("Close");
                _w.OnClicked = (_, _) =>
                {
                    ClosePermissionPicker();
                    return true;
                };
            });

            // Dynamic scrollable Job chips (3 cols per row, auto-discovers all vanilla + modded JobPrefabs)
            new GUITextBlock(new RectTransform(new Vector2(1f, 0.06f), pickerCol.RectTransform) { MinSize = new Point(0, 20) }, TextManager.Get("xe.perm.jobs").Fallback("By Job:"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            var jobListHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.25f), pickerCol.RectTransform), "InnerFrameDark");
            jobListBox = XeUiKit.Init(XeUiKit.CreateListBox(new RectTransform(new Vector2(0.98f, 0.92f), jobListHost.RectTransform, Anchor.Center), isHorizontal: false), _w =>
            {
                _w.ScrollBarVisible = true;
                _w.KeepSpaceForScrollBar = true;
                _w.Spacing = 4;
            });
            RebuildJobChipsIfChanged();

            // Living crew scrollable list
            new GUITextBlock(new RectTransform(new Vector2(1f, 0.06f), pickerCol.RectTransform) { MinSize = new Point(0, 20) }, TextManager.Get("xe.perm.crew").Fallback("Active Crew:"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            var crewListHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.37f), pickerCol.RectTransform), "InnerFrameDark");
            crewListBox = XeUiKit.Init(XeUiKit.CreateListBox(new RectTransform(new Vector2(0.98f, 0.94f), crewListHost.RectTransform, Anchor.Center), isHorizontal: false), _w =>
            {
                _w.ScrollBarVisible = true;
                _w.Spacing = 3;
            });
            crewEmptyLabel = new GUITextBlock(
                new RectTransform(new Vector2(0.90f, 0.40f), crewListHost.RectTransform, Anchor.Center),
                TextManager.Get("xe.perm.crew.empty").Fallback("No active crew aboard"),
                XeUiPalette.TextMutedGray,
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
            customPermBox = XeUiKit.Init(XeUiKit.CreateTextBox(new RectTransform(new Vector2(0.46f, 1f), botRow.RectTransform), string.Empty, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true), _w =>
            {
                _w.OverflowClip = true;
            });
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

            var applyBtn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(0.22f, 1f), botRow.RectTransform), TextManager.Get("xe.perm.apply").Fallback("Apply"), Alignment.Center, "GUIButtonSmall"), _w =>
            {
                _w.OnClicked = (_, _) =>
                {
                    if (customPermBox != null)
                    {
                        SetActiveSlotTags(customPermBox.Text ?? string.Empty);
                    }
                    isEditingTags = false;
                    SendControllerConfigUpdate();
                    ClosePermissionPicker();
                    return true;
                };
            });
            applyBtn.TextBlock.AutoScaleHorizontal = true;
            XeUiKit.ApplyPrimaryButtonStyle(applyBtn);
        }
    }
}
#endif
