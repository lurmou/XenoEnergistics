#if CLIENT
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using XenoEnergistics.Core;
using XenoEnergistics.Network;
using XenoEnergistics.Power;
using XenoEnergistics.Protocol;
using XenoEnergistics.Rendering;
using XenoEnergistics.Storage;

namespace XenoEnergistics.UI
{
    /// <summary>
    /// Redesigned terminal tab for ME Drives and Linked Storage Buses / IO Boxes.
    /// Features grouped navigation, one-click ship container linking/unlinking,
    /// instant-apply rules with focus-loss auto-commit, visual cell gauges,
    /// and live cabinet item inspection.
    /// </summary>
    public sealed class XeNetworkManagerTab
    {
        private enum SourceKind
        {
            None,
            Drive,
            Bus,
            Virtual,
            WirelessAp,
            WirelessBridge
        }

        private enum LeftFilterMode
        {
            All,
            Drives,
            Cabinets
        }

        private readonly struct SourceSelection
        {
            public readonly SourceKind Kind;
            public readonly ushort EntityId;

            public SourceSelection(SourceKind kind, ushort entityId)
            {
                Kind = kind;
                EntityId = entityId;
            }
        }

        private sealed class ChipControl
        {
            public readonly XeRuleIconHelper.CategoryIconDef Def;
            public readonly GUIFrame Frame;
            public readonly GUIButton Button;
            public readonly GUIImage Icon;

            public ChipControl(XeRuleIconHelper.CategoryIconDef def, GUIFrame frame, GUIButton button, GUIImage icon)
            {
                Def = def;
                Frame = frame;
                Button = button;
                Icon = icon;
            }
        }

        private static readonly Color ChipAllowColor = XeRuleIconHelper.AllowColor;
        private static readonly Color ChipDenyColor = XeRuleIconHelper.DenyColor;
        private static readonly Color HeaderAccentColor = new(135, 220, 235);
        private static readonly Color DimHintColor = new(150, 175, 185);
        private static readonly Color UnlinkTextColor = new(255, 145, 130);

        private static Sprite? cachedLockSprite;
        private static Sprite? cachedFilterTagSprite;
        private static Sprite? cachedVirtualCrateSprite;
        private static bool styleSpritesLoaded;

        private readonly ushort terminalId;
        private readonly List<ChipControl> driveChips = new();
        private readonly List<ChipControl> busChips = new();

        private sealed class LeftCardRefs
        {
            public GUIFrame RowFrame = null!;
            public GUIProgressBar? Bar;
            public GUITextBlock? CountLabel;
        }

        private sealed class DriveCellRowRefs
        {
            public bool IsEnergy;
            public GUITextBlock? MetaLabel;
            public GUIProgressBar Bar = null!;
            public GUITextBlock BarLabel = null!;
        }

        private sealed class BusItemRowRefs
        {
            public bool IsIoOverflow;
            public GUITextBlock? OverflowText;
            public GUITextBlock? CountLabel;
        }

        private XeNetGridDirectorySync? currentDirectory;
        private bool directoryRequested;
        private double nextAutoRefreshTime;
        private double nextLiveDetailsPollTime;
        private string lastLeftListSignature = string.Empty;
        private string lastLeftStructureSignature = string.Empty;
        private string lastDetailsSignature = string.Empty;
        private string lastDetailsStructureSignature = string.Empty;
        private string lastAppliedControlSignature = string.Empty;
        private string lastDetailsTargetKey = string.Empty;
        private readonly Dictionary<(SourceKind Kind, ushort EntityId), LeftCardRefs> leftCardRefs = new();
        private readonly List<DriveCellRowRefs> driveCellRowCache = new();
        private readonly List<BusItemRowRefs> busItemRowCache = new();
        private bool? lastShowMinimap;
        private bool selectFirstBusOnNextDirectory;

        private SourceKind selectedKind = SourceKind.None;
        private ushort selectedEntityId;
        private LeftFilterMode leftFilterMode = LeftFilterMode.All;
        private string leftSearchQuery = string.Empty;
        private string leftRoomFilter = string.Empty;
        private bool roomPopoverJustOpened;
        private bool suppressControlEvents;
        private bool rawExprExpanded;
        private bool tagSwapJustOpened;
        private bool radarExpanded;
        private string lastDriveChipSig = string.Empty;
        private string lastBusChipSig = string.Empty;
        private string lastBusContextChipSig = string.Empty;
        private string lastBusKeepChipSig = string.Empty;

        private XeDriveConfig workingDrive = new();
        private XeDriveConfig committedDrive = new();
        private XeBusConfig workingBus = new();
        private XeBusConfig committedBus = new();
        private int workingBridgeChannel = 1;

        // Left column widgets
        private GUIListBox? sourceListBox;
        private GUIButton? refreshBtn;
        private GUITextBox? leftSearchBox;
        private GUILayoutGroup? roomFilterHost;
        private GUIButton? roomFilterBtn;
        private GUIButton? roomFilterClearBtn;
        private GUIButton? filterAllBtn;
        private GUIButton? filterDrivesBtn;
        private GUIButton? filterCabinetsBtn;
        private GUIImage? filterAllIcon;
        private GUIImage? filterDrivesIcon;
        private GUIImage? filterCabinetsIcon;
        private GUITextBlock? filterAllLabel;
        private GUITextBlock? filterDrivesLabel;
        private GUITextBlock? filterCabinetsLabel;
        private GUIButton? linkAllBtn;
        private GUIButton? unlinkAllBtn;
        private GUIButton? importAllBtn;
        private GUIImage? roomFilterIcon;

        // Side room-picker popover (anchored beside left Room Filter button)
        private GUIFrame? roomPickerPopover;
        private XeSubmarineMinimapWidget? roomPickerMap;

        // Floating tag-swap popover (Ctrl+Click on exact-item chip)
        private GUIFrame? tabRootFrame;
        private GUIFrame? tagSwapPopover;
        private GUIListBox? tagSwapList;

        // Right header widgets
        private GUIImage? selectedIconImage;
        private GUITextBlock? selectedTitleLabel;
        private GUILayoutGroup? hdrActionsLayout;
        private GUIButton? radarToggleBtn;
        private GUIImage? radarToggleIcon;
        private GUIButton? headerLocateBtn;
        private GUIButton? headerAutoZoneBtn;
        private GUIButton? headerUnlinkBtn;

        // Right config drawer & details widgets
        private bool configDrawerExpanded;
        private GUILayoutGroup? rightColLayout;
        private GUIFrame? configDrawerFrame;
        private GUITextBlock? emptyPromptLabel;
        private GUILayoutGroup? activeConfigCol;
        private GUIFrame? configSummaryStrip;
        private GUITextBlock? configSummaryLabel;
        private GUIButton? configDrawerToggleBtn;
        private GUIImage? configDrawerToggleIcon;
        private GUIFrame? configEditorHost;
        private GUIFrame? detailSectionFrame;
        private GUILayoutGroup? detailSectionCol;
        private GUIFrame? detailSectionBodyHost;

        // Drive editor group
        private GUILayoutGroup? driveConfigGroup;
        private GUIButton? driveLockersFirstBtn;
        private GUIButton? driveBalancedBtn;
        private GUIButton? driveDisksFirstBtn;
        private GUIImage? driveLockersFirstIcon;
        private GUIImage? driveBalancedIcon;
        private GUIImage? driveDisksFirstIcon;
        private GUITextBlock? drivePriorityLabel;
        private GUIButton? driveRwBtn;
        private GUIButton? driveRoBtn;
        private GUIImage? driveRwIcon;
        private GUIImage? driveRoIcon;
        private GUIButton? driveRawToggleBtn;
        private GUILayoutGroup? driveRawExprRow;
        private GUITextBox? driveAllowBox;
        private GUITextBox? driveDenyBox;
        private GUIFrame? driveGhostZone;
        private GUIListBox? driveChipStrip;
        private GUITextBlock? driveDropHintLabel;

        // Bus editor group
        private GUILayoutGroup? busConfigGroup;
        private GUIButton? busRoleStorageBtn;
        private GUIButton? busRoleBufferBtn;
        private GUIButton? busRolePickupBtn;
        private GUIImage? busRoleStorageIcon;
        private GUIImage? busRoleBufferIcon;
        private GUIImage? busRolePickupIcon;
        private GUITextBlock? busPriorityLabel;
        private GUIButton? busRwBtn;
        private GUIButton? busRoBtn;
        private GUIButton? busWoBtn;
        private GUIImage? busRwIcon;
        private GUIImage? busRoIcon;
        private GUIImage? busWoIcon;
        private GUILayoutGroup? busPickupFlagsRow;
        private GUITickBox? busAutoReclaimTick;
        private GUITickBox? busReclaimUnlistedTick;
        private GUIButton? busRawToggleBtn;
        private GUILayoutGroup? busRawExprRow;
        private GUITextBox? busAllowBox;
        private GUITextBox? busDenyBox;
        private GUIFrame? busContextHost;
        private GUILayoutGroup? busPickupRow;
        private GUIListBox? busContextChipStrip;
        private GUITextBlock? busQuotaHintLabel;
        private GUITextBox? busStockQuotaBox;
        private GUITickBox? busAutoCraftTick;
        private GUITickBox? busCellsOnlyTick;
        private GUILayoutGroup? busNonPickupHintRow;
        private GUIListBox? busKeepChipStrip;
        private GUITextBlock? busKeepHintLabel;
        private GUITextBox? busKeepListBox;
        private GUITickBox? busInvertKeepTick;
        private GUIFrame? busGhostZone;
        private GUIListBox? busChipStrip;
        private GUITextBlock? busDropHintLabel;

        // Bridge editor group
        private GUILayoutGroup? bridgeConfigGroup;
        private GUITextBlock? bridgeChannelLabel;

        // Bottom telemetry / details pane
        private GUITextBlock? detailsHeaderLabel;
        private XeSubmarineMinimapWidget? minimapWidget;
        private GUIListBox? detailsListBox;

        public XeNetworkManagerTab(ushort terminalId)
        {
            this.terminalId = terminalId;
        }

        public void Build(GUIFrame root)
        {
            leftCardRefs.Clear();
            driveCellRowCache.Clear();
            busItemRowCache.Clear();
            lastLeftListSignature = string.Empty;
            lastLeftStructureSignature = string.Empty;
            lastDetailsSignature = string.Empty;
            lastDetailsStructureSignature = string.Empty;
            lastDriveChipSig = string.Empty;
            lastBusChipSig = string.Empty;
            lastBusContextChipSig = string.Empty;
            lastBusKeepChipSig = string.Empty;
            tabRootFrame = root;

            var mainRow = new GUILayoutGroup(new RectTransform(Vector2.One, root.RectTransform), isHorizontal: true, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.014f
            };

            BuildLeftPanel(mainRow);
            BuildRightPanel(mainRow);
            BuildRoomPickerPopover(root);
            BuildTagSwapPopover(root);
            SyncEditorVisibility();
        }

        private void BuildLeftPanel(GUILayoutGroup mainRow)
        {
            var leftCard = new GUIFrame(new RectTransform(new Vector2(0.36f, 1f), mainRow.RectTransform), "InnerFrameDark");
            var leftCol = new GUILayoutGroup(new RectTransform(new Vector2(0.95f, 0.96f), leftCard.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };

            // 1) Header row: title + vanilla circular refresh icon button
            var hdrFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.056f), leftCol.RectTransform), null)
            {
                CanBeFocused = false
            };
            new GUITextBlock(
                new RectTransform(new Vector2(0.84f, 1f), hdrFrame.RectTransform, Anchor.CenterLeft),
                TextManager.Get("xe.tab.network").Fallback("Drives & Cabinets"),
                HeaderAccentColor,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            refreshBtn = new GUIButton(
                new RectTransform(new Vector2(0.90f, 0.90f), hdrFrame.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                string.Empty,
                Alignment.Center,
                "GUIButtonRefresh")
            {
                ToolTip = TextManager.Get("xe.ui.refresh").Fallback("Refresh"),
                OnClicked = (_, _) =>
                {
                    RequestDirectory();
                    return true;
                }
            };

            // 2) Live search box + Room map filter trigger
            var searchRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.058f), leftCol.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.018f
            };
            leftSearchBox = new GUITextBox(
                new RectTransform(new Vector2(0.86f, 1f), searchRow.RectTransform),
                string.Empty,
                null,
                null,
                Alignment.Left,
                wrap: false,
                "",
                null,
                createClearButton: true)
            {
                OverflowClip = true,
                ToolTip = TextManager.Get("xe.net.search.tip").Fallback("Filter by device name, room, or tags...")
            };
            leftSearchBox.OnTextChanged += (_, text) =>
            {
                string next = (text ?? string.Empty).Trim();
                if (!string.Equals(next, leftSearchQuery, StringComparison.Ordinal))
                {
                    leftSearchQuery = next;
                    RebuildLeftList(force: true);
                }
                return true;
            };

            roomFilterHost = new GUILayoutGroup(new RectTransform(new Vector2(0.12f, 1f), searchRow.RectTransform, Anchor.CenterRight), isHorizontal: true, Anchor.CenterRight)
            {
                Stretch = false,
                RelativeSpacing = 0.04f
            };
            roomFilterBtn = new GUIButton(
                new RectTransform(new Vector2(0.96f, 0.96f), roomFilterHost.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                string.Empty,
                Alignment.Center,
                "GUIButtonSmallFreeScale")
            {
                ToolTip = TextManager.Get("xe.net.room.btn.tip").Fallback("Open submarine room map and click a room to filter containers"),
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

            // 3) Category filter bar: icon + count segmented tabs
            var filterRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.048f), leftCol.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            filterAllBtn = XeUiChromeHelper.CreateIconLabelButton(
                new RectTransform(new Vector2(0.32f, 1f), filterRow.RectTransform),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ViewGrid),
                "0",
                TextManager.GetWithVariable("xe.net.filter.all", "%1", "").Fallback("All"),
                () => SetLeftFilterMode(LeftFilterMode.All),
                out filterAllIcon,
                out filterAllLabel,
                iconRatio: 0.34f,
                iconScale: 0.74f);
            filterDrivesBtn = XeUiChromeHelper.CreateIconLabelButton(
                new RectTransform(new Vector2(0.34f, 1f), filterRow.RectTransform),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.TabDrives),
                "0",
                TextManager.GetWithVariable("xe.net.filter.drives", "%1", "").Fallback("Drives"),
                () => SetLeftFilterMode(LeftFilterMode.Drives),
                out filterDrivesIcon,
                out filterDrivesLabel,
                iconRatio: 0.34f,
                iconScale: 0.74f);
            filterCabinetsBtn = XeUiChromeHelper.CreateIconLabelButton(
                new RectTransform(new Vector2(0.34f, 1f), filterRow.RectTransform),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.TabStorage),
                "0",
                TextManager.GetWithVariable("xe.net.filter.cabinets", "%1", "").Fallback("Cabinets"),
                () => SetLeftFilterMode(LeftFilterMode.Cabinets),
                out filterCabinetsIcon,
                out filterCabinetsLabel,
                iconRatio: 0.34f,
                iconScale: 0.74f);
            SyncLeftFilterButtons(0, 0, 0);

            // 4) Rich vanilla ListBoxElement device/cabinet list
            var listHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.662f), leftCol.RectTransform), "InnerFrameDark");
            sourceListBox = new GUIListBox(new RectTransform(new Vector2(0.98f, 0.97f), listHost.RectTransform, Anchor.Center), isHorizontal: false)
            {
                ScrollBarVisible = true,
                AutoHideScrollBar = false,
                KeepSpaceForScrollBar = true,
                Spacing = 4,
                OnSelected = (component, userData) =>
                {
                    if (userData is not SourceSelection sel || sel.Kind == SourceKind.None)
                    {
                        return false;
                    }
                    SelectSource(sel.Kind, sel.EntityId);
                    return true;
                }
            };

            // 5) Bottom bulk operations (2 rows)
            var bulkCol = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.124f), leftCol.RectTransform), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.08f
            };

            var linkRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.46f), bulkCol.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            linkAllBtn = XeUiChromeHelper.CreateIconLabelButton(
                new RectTransform(new Vector2(0.61f, 0.90f), linkRow.RectTransform),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ActionLink),
                TextManager.Get("xe.net.linkallcabs").Fallback("Link All Containers"),
                TextManager.Get("xe.net.linkallcabs.tip"),
                () =>
                {
                    CommitPendingTextEdits();
                    leftFilterMode = LeftFilterMode.All;
                    selectFirstBusOnNextDirectory = true;
                    XeCommandBus.RequestBulkContainerLink(terminalId, true, Character.Controlled);
                },
                out _,
                out _,
                iconTint: new Color(235, 255, 250, 255),
                textColor: new Color(240, 255, 252, 255),
                iconRatio: 0.18f,
                iconScale: 0.72f);
            XeUiChromeHelper.ApplyPrimaryButtonStyle(linkAllBtn);

            unlinkAllBtn = XeUiChromeHelper.CreateIconLabelButton(
                new RectTransform(new Vector2(0.37f, 0.90f), linkRow.RectTransform),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.UnlinkChain),
                TextManager.Get("xe.net.unlinkallcabs").Fallback("Unlink All"),
                TextManager.Get("xe.net.unlinkallcabs.tip"),
                () =>
                {
                    CommitPendingTextEdits();
                    XeCommandBus.RequestBulkContainerLink(terminalId, false, Character.Controlled);
                },
                out _,
                out _,
                iconTint: new Color(255, 198, 190, 255),
                textColor: new Color(255, 198, 190, 255),
                iconRatio: 0.24f,
                iconScale: 0.70f);
            XeUiChromeHelper.ApplyDangerButtonStyle(unlinkAllBtn);

            importAllBtn = XeUiChromeHelper.CreateIconLabelButton(
                new RectTransform(new Vector2(1f, 0.44f), bulkCol.RectTransform),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.QuickDeposit),
                TextManager.Get("xe.ui.importtodrives").Fallback("Import Sub Containers to Drives"),
                TextManager.Get("xe.ui.importtodrives.tip"),
                () =>
                {
                    CommitPendingTextEdits();
                    XeCommandBus.RequestImportCabinetsToDrives(terminalId, Character.Controlled);
                },
                out _,
                out _,
                iconTint: XeRuleIconHelper.CyanActive,
                iconRatio: 0.12f,
                iconScale: 0.76f);
        }

        private void BuildRightPanel(GUILayoutGroup mainRow)
        {
            rightColLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.625f, 1f), mainRow.RectTransform), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.014f
            };
            var rightCol = rightColLayout;

            // 1) Top selected entity header bar (0.068f)
            var hdrFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.068f), rightCol.RectTransform), "InnerFrameDark");
            var hdrRow = new GUILayoutGroup(new RectTransform(new Vector2(0.97f, 0.78f), hdrFrame.RectTransform, Anchor.Center, Pivot.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            hdrRow.RectTransform.RelativeOffset = new Vector2(0f, 0.03f);

            selectedIconImage = new GUIImage(new RectTransform(new Vector2(0.042f, 0.88f), hdrRow.RectTransform), (Sprite?)null, scaleToFit: true)
            {
                CanBeFocused = false,
                Visible = false
            };

            selectedTitleLabel = new GUITextBlock(
                new RectTransform(new Vector2(0.64f, 1f), hdrRow.RectTransform),
                TextManager.Get("xe.bus.title").Fallback("Storage & Drives"),
                HeaderAccentColor,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                Padding = new Vector4(2, 0, 4, 0),
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            hdrActionsLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.30f, 1f), hdrRow.RectTransform, Anchor.CenterRight), isHorizontal: true, Anchor.CenterRight)
            {
                Stretch = false,
                AbsoluteSpacing = 5
            };

            radarToggleBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.92f, 0.92f), hdrActionsLayout.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.RadarMap),
                TextManager.Get("xe.minimap.title"),
                () =>
                {
                    radarExpanded = !radarExpanded;
                    SyncBottomDetailsLayout(force: true);
                },
                out radarToggleIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.76f);

            headerLocateBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.92f, 0.92f), hdrActionsLayout.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.LocateTarget),
                TextManager.Get("xe.tip.locate"),
                LocateSelectedEntity,
                out _,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.76f);
            XeCabinetLocatorOverlay.AttachHoldPan(
                headerLocateBtn,
                () => selectedKind == SourceKind.Drive || selectedKind == SourceKind.Bus || selectedKind == SourceKind.WirelessAp || selectedKind == SourceKind.WirelessBridge ? selectedEntityId : (ushort)0,
                () => selectedTitleLabel?.Text.SanitizedValue ?? string.Empty);

            headerAutoZoneBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.92f, 0.92f), hdrActionsLayout.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.AutoZone),
                TextManager.Get("xe.bus.autozone"),
                () =>
                {
                    if (selectedKind == SourceKind.Bus && selectedEntityId != 0)
                    {
                        CommitPendingTextEdits();
                        XeCommandBus.RequestAutoZoneBus(selectedEntityId, Character.Controlled, terminalId);
                    }
                },
                out _,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.76f);

            headerUnlinkBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.92f, 0.92f), hdrActionsLayout.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.UnlinkChain),
                TextManager.Get("xe.net.unlinkcabinet"),
                UnlinkSelectedBus,
                out _,
                XeRuleIconHelper.DangerIconTint,
                iconScale: 0.76f);

            XeUiChromeHelper.PopulateToolbarExtras(hdrActionsLayout, "network.header.actions", 0.92f);

            // 2) Collapsible inspector rule configuration drawer (default collapsed: 0.072f -> expands to 0.425f)
            configDrawerFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.072f), rightCol.RectTransform), "InnerFrameDark");

            emptyPromptLabel = new GUITextBlock(
                new RectTransform(new Vector2(0.94f, 0.84f), configDrawerFrame.RectTransform, Anchor.Center),
                TextManager.Get("xe.ui.selectbusprompt").Fallback("Select an ME Drive or Linked Container on the left to configure."),
                DimHintColor,
                GUIStyle.SmallFont,
                Alignment.Center,
                wrap: false)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            activeConfigCol = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.82f), configDrawerFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f,
                Visible = false,
                IgnoreLayoutGroups = true
            };

            configSummaryStrip = new GUIFrame(new RectTransform(new Vector2(1f, 1f), activeConfigCol.RectTransform), null)
            {
                Color = new Color(14, 24, 28, 190),
                OutlineColor = new Color(55, 95, 108, 140),
                CanBeFocused = false
            };
            var summaryRow = new GUILayoutGroup(new RectTransform(new Vector2(0.98f, 0.90f), configSummaryStrip.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            configSummaryLabel = new GUITextBlock(
                new RectTransform(new Vector2(0.91f, 1f), summaryRow.RectTransform),
                string.Empty,
                GUIStyle.TextColorBright,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                Padding = new Vector4(4, 0, 4, 0),
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            configDrawerToggleBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.90f, 0.90f), summaryRow.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ChevronDown),
                TextManager.Get("xe.net.drawer.tip").Fallback("Expand or collapse priority, access mode, and tag filter rules"),
                ToggleConfigDrawer,
                out configDrawerToggleIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.68f);

            configEditorHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.89f), activeConfigCol.RectTransform), null)
            {
                CanBeFocused = false,
                Visible = false,
                IgnoreLayoutGroups = true
            };
            BuildDriveEditor(configEditorHost);
            BuildBusEditor(configEditorHost);
            BuildBridgeEditor(configEditorHost);

            // 3) Bottom detail gauge / live contents card (0.832f when drawer collapsed, 0.479f when expanded)
            detailSectionFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.832f), rightCol.RectTransform), "InnerFrameDark");
            detailSectionCol = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.95f), detailSectionFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.014f
            };

            detailsHeaderLabel = new GUITextBlock(
                new RectTransform(new Vector2(1f, 0.056f), detailSectionCol.RectTransform),
                TextManager.Get("xe.ui.networkhint").Fallback("Real-Time Storage Details"),
                HeaderAccentColor,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            detailSectionBodyHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.926f), detailSectionCol.RectTransform), null)
            {
                CanBeFocused = false
            };

            minimapWidget = new XeSubmarineMinimapWidget(terminalId);
            minimapWidget.OnBeaconClicked = entityId => LocateEntityById(entityId);
            minimapWidget.OnRoomClicked = roomName => ApplyRoomFilter(roomName, closePopover: false);
            minimapWidget.Build(detailSectionBodyHost, 0.48f);
            minimapWidget.Visible = false;

            var detailListHost = new GUIFrame(new RectTransform(Vector2.One, detailSectionBodyHost.RectTransform, Anchor.BottomCenter), null)
            {
                Color = new Color(10, 16, 20, 160),
                CanBeFocused = false
            };
            detailsListBox = new GUIListBox(new RectTransform(new Vector2(0.99f, 0.98f), detailListHost.RectTransform, Anchor.Center), isHorizontal: false)
            {
                ScrollBarVisible = true,
                AutoHideScrollBar = true,
                KeepSpaceForScrollBar = true,
                Spacing = 4
            };
        }

        private void BuildRoomPickerPopover(GUIFrame root)
        {
            roomPickerPopover = new GUIFrame(new RectTransform(new Vector2(0.618f, 0.68f), root.RectTransform, Anchor.TopLeft), "GUIFrame")
            {
                Visible = false,
                IgnoreLayoutGroups = true,
                CanBeFocused = true
            };
            roomPickerPopover.RectTransform.RelativeOffset = new Vector2(0.368f, 0.025f);

            // Solid dark matte plate inside vanilla GUIFrame bezel to prevent underlying controls from bleeding through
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
                TextManager.Get("xe.net.room.title").Fallback("Filter Containers by Room"),
                HeaderAccentColor,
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
                TextManager.Get("xe.net.room.hint").Fallback("Click any room to filter & auto-close · Cyan = has storage · Gold = active"),
                DimHintColor,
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
                roomPickerPopover.Visible = true;
                roomPopoverJustOpened = true;
                UpdateMinimapBeacons();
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
                string.Equals(leftRoomFilter, normalized, StringComparison.OrdinalIgnoreCase))
            {
                // Clicking the already-filtered room toggles it off cleanly
                leftRoomFilter = string.Empty;
            }
            else
            {
                leftRoomFilter = normalized;
            }

            if (roomPickerMap != null)
            {
                roomPickerMap.SelectedRoomName = leftRoomFilter;
            }
            if (minimapWidget != null)
            {
                minimapWidget.SelectedRoomName = leftRoomFilter;
            }

            // If user picked a room while filtered to a category with 0 entries in that room, switch to All
            if (!string.IsNullOrEmpty(leftRoomFilter) && leftFilterMode != LeftFilterMode.All && currentDirectory.HasValue)
            {
                CountNodesInActiveRoom(currentDirectory.Value, out int drvCnt, out int busCnt, out _);
                if ((leftFilterMode == LeftFilterMode.Drives && drvCnt == 0 && busCnt > 0) ||
                    (leftFilterMode == LeftFilterMode.Cabinets && busCnt == 0 && drvCnt > 0))
                {
                    leftFilterMode = LeftFilterMode.All;
                }
            }

            if (closePopover)
            {
                CloseRoomPickerPopover();
            }
            else
            {
                SyncRoomFilterButtonVisual();
            }

            RebuildLeftList(force: true);
        }

        private void SyncRoomFilterButtonVisual()
        {
            bool hasRoom = !string.IsNullOrEmpty(leftRoomFilter);
            bool popoverOpen = roomPickerPopover?.Visible ?? false;

            if (roomFilterBtn != null)
            {
                roomFilterBtn.Text = hasRoom ? leftRoomFilter : string.Empty;
                roomFilterBtn.Selected = hasRoom || popoverOpen;
                roomFilterBtn.TextColor = hasRoom
                    ? Color.LightGoldenrodYellow
                    : (popoverOpen ? HeaderAccentColor : GUIStyle.TextColorNormal);
                roomFilterBtn.ToolTip = hasRoom
                    ? $"{leftRoomFilter}\n{TextManager.Get("xe.net.room.btn.tip").Fallback("Click to change room filter").Value}"
                    : TextManager.Get("xe.net.room.btn.tip").Fallback("Open submarine room map and click a room to filter containers");
            }
            if (roomFilterIcon != null)
            {
                roomFilterIcon.Visible = !hasRoom;
                roomFilterIcon.Color = popoverOpen ? XeRuleIconHelper.CyanActive : XeRuleIconHelper.VanillaFramedIconNormal;
            }
            if (roomFilterBtn != null && leftSearchBox != null && roomFilterHost != null)
            {
                leftSearchBox.RectTransform.RelativeSize = new Vector2(hasRoom ? 0.62f : 0.86f, 1f);
                roomFilterHost.RectTransform.RelativeSize = new Vector2(hasRoom ? 0.36f : 0.12f, 1f);
                roomFilterBtn.RectTransform.ScaleBasis = hasRoom ? ScaleBasis.Normal : ScaleBasis.BothHeight;
                roomFilterBtn.RectTransform.RelativeSize = hasRoom ? new Vector2(0.76f, 0.96f) : new Vector2(0.96f, 0.96f);
            }
            if (roomFilterClearBtn != null)
            {
                roomFilterClearBtn.Visible = hasRoom;
                roomFilterClearBtn.IgnoreLayoutGroups = !hasRoom;
            }
            roomFilterHost?.Recalculate();
        }

        private void BuildDriveEditor(GUIFrame parent)
        {
            driveConfigGroup = new GUILayoutGroup(new RectTransform(Vector2.One, parent.RectTransform), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.04f,
                Visible = false,
                IgnoreLayoutGroups = true
            };

            // Row 1: Compact AE2-style icon policy presets | Access icons | Priority stepper
            var row1 = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.21f), driveConfigGroup.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = false,
                AbsoluteSpacing = 5
            };
            CreateRowLabel(row1, 0.10f, "xe.net.drive.presets", "Policy");

            driveLockersFirstBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.92f, 0.92f), row1.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.RoleStorage),
                TextManager.Get("xe.drive.preset.lockersfirst").Fallback("Lockers First"),
                () =>
                {
                    workingDrive.Priority = -1;
                    workingDrive.AccessMode = XeAccessMode.ReadWrite;
                    CommitDriveConfig();
                },
                out driveLockersFirstIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.74f);
            driveBalancedBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.92f, 0.92f), row1.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.RoleBalanced),
                TextManager.Get("xe.drive.preset.balanced").Fallback("Balanced"),
                () =>
                {
                    workingDrive.Priority = 0;
                    workingDrive.AccessMode = XeAccessMode.ReadWrite;
                    CommitDriveConfig();
                },
                out driveBalancedIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.74f);
            driveDisksFirstBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.92f, 0.92f), row1.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.RoleDriveFirst),
                TextManager.Get("xe.drive.preset.disksfirst").Fallback("Disks First"),
                () =>
                {
                    workingDrive.Priority = 1;
                    workingDrive.AccessMode = XeAccessMode.ReadWrite;
                    CommitDriveConfig();
                },
                out driveDisksFirstIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.74f);

            new GUIFrame(new RectTransform(new Point(2, 22), row1.RectTransform, isFixedSize: true), style: null)
            {
                Color = new Color(108, 158, 152, 180),
                OutlineColor = Color.Transparent,
                CanBeFocused = false
            };

            driveRwBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.92f, 0.92f), row1.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.AccessReadWrite),
                TextManager.Get("xe.bus.access.rw").Fallback("Read/Write"),
                () =>
                {
                    workingDrive.AccessMode = XeAccessMode.ReadWrite;
                    CommitDriveConfig();
                },
                out driveRwIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.76f);
            driveRoBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.92f, 0.92f), row1.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.AccessReadOnly),
                TextManager.Get("xe.bus.access.ro").Fallback("Read-Only"),
                () =>
                {
                    workingDrive.AccessMode = XeAccessMode.ReadOnly;
                    CommitDriveConfig();
                },
                out driveRoIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.76f);

            new GUIFrame(new RectTransform(new Point(2, 22), row1.RectTransform, isFixedSize: true), style: null)
            {
                Color = new Color(108, 158, 152, 180),
                OutlineColor = Color.Transparent,
                CanBeFocused = false
            };

            CreateCompactButton(row1, 0.055f, "", "-", () => AdjustDrivePriority(-1));
            drivePriorityLabel = new GUITextBlock(new RectTransform(new Vector2(0.115f, 1f), row1.RectTransform), FormatPriorityBadge(0), GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            CreateCompactButton(row1, 0.055f, "", "+", () => AdjustDrivePriority(1));

            // Row 2: 3-state native icon category bar + pencil raw-expr toggle + clear
            driveRawToggleBtn = BuildCategoryChipsRow(driveConfigGroup, 0.24f, driveChips, isBus: false);

            // Row 3: Visual icon chip strip & exact-item drag-drop zone
            driveGhostZone = BuildVisualFilterStrip(driveConfigGroup, 0.46f, out driveChipStrip, out driveDropHintLabel);

            // Row 4: Collapsed raw boolean expression editors (toggled via pencil icon)
            driveRawExprRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.18f), driveConfigGroup.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.008f,
                Visible = rawExprExpanded,
                IgnoreLayoutGroups = !rawExprExpanded
            };
            CreateRowLabel(driveRawExprRow, 0.115f, "xe.bus.allowtags", "Allow");
            driveAllowBox = CreateAutoCommitTextBox(driveRawExprRow, 0.31f, "xe.bus.tagexpr.tip", text =>
            {
                if (suppressControlEvents) { return; }
                workingDrive.AllowTags = text;
                CommitDriveConfig();
            });
            CreateRowLabel(driveRawExprRow, 0.115f, "xe.bus.denytags", "Deny");
            driveDenyBox = CreateAutoCommitTextBox(driveRawExprRow, 0.31f, "xe.bus.tagexpr.tip", text =>
            {
                if (suppressControlEvents) { return; }
                workingDrive.DenyTags = text;
                CommitDriveConfig();
            });
            CreateCompactButton(driveRawExprRow, 0.105f, "xe.net.applyshort", "OK", () =>
            {
                if (driveAllowBox != null) { workingDrive.AllowTags = driveAllowBox.Text ?? string.Empty; }
                if (driveDenyBox != null) { workingDrive.DenyTags = driveDenyBox.Text ?? string.Empty; }
                CommitDriveConfig();
            });
        }

        private void BuildBusEditor(GUIFrame parent)
        {
            busConfigGroup = new GUILayoutGroup(new RectTransform(Vector2.One, parent.RectTransform), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f,
                Visible = false,
                IgnoreLayoutGroups = true
            };

            // Row 1: Unified AE2-style icon segmented row — Role icons | Access icons | Priority stepper
            var row1 = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.17f), busConfigGroup.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = false,
                AbsoluteSpacing = 5
            };
            CreateRowLabel(row1, 0.082f, "xe.bus.role", "Role");
            busRoleStorageBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.92f, 0.92f), row1.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.RoleStorage),
                TextManager.Get("xe.bus.role.storage").Fallback("Storage"),
                () => SetBusRole(XeBusRole.Storage),
                out busRoleStorageIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.74f);
            busRoleBufferBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.92f, 0.92f), row1.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.RoleBufferIn),
                TextManager.Get("xe.bus.role.bufferin").Fallback("Auto-Sort"),
                () => SetBusRole(XeBusRole.BufferIn),
                out busRoleBufferIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.74f);
            busRolePickupBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.92f, 0.92f), row1.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.RolePickupOut),
                TextManager.Get("xe.bus.role.pickupout").Fallback("Restock"),
                () => SetBusRole(XeBusRole.PickupOut),
                out busRolePickupIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.74f);

            new GUIFrame(new RectTransform(new Point(2, 22), row1.RectTransform, isFixedSize: true), style: null)
            {
                Color = new Color(108, 158, 152, 180),
                OutlineColor = Color.Transparent,
                CanBeFocused = false
            };

            CreateRowLabel(row1, 0.082f, "xe.bus.access", "Access");
            busRwBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.92f, 0.92f), row1.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.AccessReadWrite),
                TextManager.Get("xe.bus.access.rw").Fallback("Read/Write"),
                () => SetBusAccess(XeAccessMode.ReadWrite),
                out busRwIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.76f);
            busRoBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.92f, 0.92f), row1.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.AccessReadOnly),
                TextManager.Get("xe.bus.access.ro").Fallback("Read-Only"),
                () => SetBusAccess(XeAccessMode.ReadOnly),
                out busRoIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.76f);
            busWoBtn = XeUiChromeHelper.CreateFramedIconButton(
                new RectTransform(new Vector2(0.92f, 0.92f), row1.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.AccessWriteOnly),
                TextManager.Get("xe.bus.access.wo").Fallback("Write-Only"),
                () => SetBusAccess(XeAccessMode.WriteOnly),
                out busWoIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.76f);

            new GUIFrame(new RectTransform(new Point(2, 22), row1.RectTransform, isFixedSize: true), style: null)
            {
                Color = new Color(108, 158, 152, 180),
                OutlineColor = Color.Transparent,
                CanBeFocused = false
            };

            CreateCompactButton(row1, 0.055f, "", "-", () => AdjustBusPriority(-1));
            busPriorityLabel = new GUITextBlock(new RectTransform(new Vector2(0.115f, 1f), row1.RectTransform), FormatPriorityBadge(0), GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            CreateCompactButton(row1, 0.055f, "", "+", () => AdjustBusPriority(1));

            // Conditional PickupOut flags strip (hidden for Storage / BufferIn to reclaim vertical height)
            busPickupFlagsRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.115f), busConfigGroup.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = false,
                RelativeSpacing = 0.025f,
                Visible = false,
                IgnoreLayoutGroups = true
            };

            busAutoReclaimTick = new GUITickBox(
                new RectTransform(new Vector2(0.28f, 1f), busPickupFlagsRow.RectTransform),
                TextManager.Get("xe.bus.autoreclaim.short").Fallback("Reclaim Excess"),
                GUIStyle.SmallFont)
            {
                ToolTip = TextManager.Get("xe.bus.autoreclaim.tip").Fallback("Automatically reclaim excess listed quota items back to the network"),
                OnSelected = tb =>
                {
                    if (suppressControlEvents) { return true; }
                    workingBus.AutoReclaimExcess = tb.Selected;
                    CommitBusConfig();
                    return true;
                }
            };
            busAutoReclaimTick.TextBlock.AutoScaleHorizontal = true;

            busReclaimUnlistedTick = new GUITickBox(
                new RectTransform(new Vector2(0.28f, 1f), busPickupFlagsRow.RectTransform),
                TextManager.Get("xe.bus.reclaimunlisted.short").Fallback("Clear Junk"),
                GUIStyle.SmallFont)
            {
                ToolTip = TextManager.Get("xe.bus.reclaimunlisted.tip").Fallback("Also reclaim items not in the quota list (off by default)"),
                OnSelected = tb =>
                {
                    if (suppressControlEvents) { return true; }
                    workingBus.ReclaimUnlisted = tb.Selected;
                    CommitBusConfig();
                    return true;
                }
            };
            busReclaimUnlistedTick.TextBlock.AutoScaleHorizontal = true;

            // Row 2: 3-state native icon category bar + pencil raw-expr toggle + clear
            busRawToggleBtn = BuildCategoryChipsRow(busConfigGroup, 0.18f, busChips, isBus: true);

            // Row 3: Labeled visual filter icon chip strip + exact-item drag-drop zone
            busGhostZone = BuildVisualFilterStrip(busConfigGroup, 0.30f, out busChipStrip, out busDropHintLabel);

            // Row 4: Labeled host for Quota / Keep icon chip strips + balance button
            busContextHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.30f), busConfigGroup.RectTransform), null)
            {
                CanBeFocused = false
            };

            busPickupRow = new GUILayoutGroup(new RectTransform(Vector2.One, busContextHost.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.006f,
                Visible = false,
                IgnoreLayoutGroups = true
            };
            CreateRowLabel(busPickupRow, 0.125f, "xe.ui.cabxe.mode.quota", "Stock Quota");
            var quotaDropHost = new GUIFrame(new RectTransform(new Vector2(0.425f, 0.96f), busPickupRow.RectTransform), "InnerFrameDark")
            {
                OutlineColor = new Color(75, 160, 185, 160),
                CanBeFocused = false
            };
            busContextChipStrip = new GUIListBox(new RectTransform(new Vector2(0.98f, 0.92f), quotaDropHost.RectTransform, Anchor.Center), isHorizontal: true);
            XeRuleChipStrip.ConfigureHorizontalChipStrip(busContextChipStrip, spacing: 5);
            busQuotaHintLabel = new GUITextBlock(
                new RectTransform(new Vector2(0.94f, 0.90f), quotaDropHost.RectTransform, Anchor.Center),
                TextManager.Get("xe.bus.quota.drophint").Fallback("Drop item or click [+Quota] below"),
                DimHintColor,
                GUIStyle.SmallFont,
                Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var copyQuotaBtn = CreateCompactButton(busPickupRow, 0.095f, "xe.bus.copyquota", "From Cab", CopyQuotaFromSelectedBus);
            copyQuotaBtn.ToolTip = TextManager.Get("xe.bus.copyquota.tip");

            var balanceQuotaBtn = CreateIconActionButton(busPickupRow, 0.055f, XeRuleIconHelper.GetBalanceIconSprite(),
                TextManager.Get("xe.bus.rebalance.tip").Fallback("Rebalance cabinet now").Value, () =>
                {
                    if (selectedKind == SourceKind.Bus && selectedEntityId != 0)
                    {
                        XeCommandBus.RequestRebalanceBus(selectedEntityId, Character.Controlled, terminalId);
                    }
                });
            _ = balanceQuotaBtn;

            busCellsOnlyTick = new GUITickBox(
                new RectTransform(new Vector2(0.135f, 1f), busPickupRow.RectTransform),
                TextManager.Get("xe.bus.cellsonly.short").Fallback("Cells Only"),
                GUIStyle.SmallFont)
            {
                ToolTip = TextManager.Get("xe.bus.cellsonly.tip").Fallback("Restock only from ME virtual storage cells without pulling from other physical cabinets"),
                OnSelected = tb =>
                {
                    if (suppressControlEvents) { return true; }
                    workingBus.RestockFromCellsOnly = tb.Selected;
                    CommitBusConfig();
                    return true;
                }
            };
            busCellsOnlyTick.TextBlock.AutoScaleHorizontal = true;

            busAutoCraftTick = new GUITickBox(
                new RectTransform(new Vector2(0.135f, 1f), busPickupRow.RectTransform),
                TextManager.Get("xe.bus.autocraftmissing.label").Fallback("Auto-Craft"),
                GUIStyle.SmallFont)
            {
                ToolTip = TextManager.Get("xe.bus.autocraftmissing.tip"),
                OnSelected = tb =>
                {
                    if (suppressControlEvents) { return true; }
                    workingBus.AutoCraftMissing = tb.Selected;
                    CommitBusConfig();
                    return true;
                }
            };
            busAutoCraftTick.TextBlock.AutoScaleHorizontal = true;

            busNonPickupHintRow = new GUILayoutGroup(new RectTransform(Vector2.One, busContextHost.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.006f,
                Visible = true,
                IgnoreLayoutGroups = false
            };
            CreateRowLabel(busNonPickupHintRow, 0.125f, "xe.bus.keeplist", "Keep List");
            var keepDropHost = new GUIFrame(new RectTransform(new Vector2(0.615f, 0.96f), busNonPickupHintRow.RectTransform), "InnerFrameDark")
            {
                OutlineColor = new Color(185, 155, 80, 160),
                CanBeFocused = false
            };
            busKeepChipStrip = new GUIListBox(new RectTransform(new Vector2(0.98f, 0.92f), keepDropHost.RectTransform, Anchor.Center), isHorizontal: true);
            XeRuleChipStrip.ConfigureHorizontalChipStrip(busKeepChipStrip, spacing: 5);
            busKeepHintLabel = new GUITextBlock(
                new RectTransform(new Vector2(0.94f, 0.90f), keepDropHost.RectTransform, Anchor.Center),
                TextManager.Get("xe.bus.keep.drophint").Fallback("Drop item or click [+Keep] below"),
                DimHintColor,
                GUIStyle.SmallFont,
                Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var balanceKeepBtn = CreateIconActionButton(busNonPickupHintRow, 0.055f, XeRuleIconHelper.GetBalanceIconSprite(),
                TextManager.Get("xe.bus.rebalance.tip").Fallback("Rebalance cabinet now").Value, () =>
                {
                    if (selectedKind == SourceKind.Bus && selectedEntityId != 0)
                    {
                        XeCommandBus.RequestRebalanceBus(selectedEntityId, Character.Controlled, terminalId);
                    }
                });
            _ = balanceKeepBtn;

            busInvertKeepTick = new GUITickBox(
                new RectTransform(new Vector2(0.18f, 1f), busNonPickupHintRow.RectTransform),
                TextManager.Get("xe.bus.invertkeep").Fallback("Invert"),
                GUIStyle.SmallFont)
            {
                ToolTip = TextManager.Get("xe.bus.invertkeep.tip"),
                OnSelected = tb =>
                {
                    if (suppressControlEvents) { return true; }
                    workingBus.InvertKeepList = tb.Selected;
                    CommitBusConfig();
                    return true;
                }
            };
            busInvertKeepTick.TextBlock.AutoScaleHorizontal = true;

            // Row 6: Collapsed raw expression boxes (toggled via pencil icon)
            busRawExprRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.14f), busConfigGroup.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.005f,
                Visible = rawExprExpanded,
                IgnoreLayoutGroups = !rawExprExpanded
            };
            busAllowBox = CreateAutoCommitTextBox(busRawExprRow, 0.22f, "xe.bus.allowtags", text =>
            {
                if (suppressControlEvents) { return; }
                workingBus.AllowTags = text;
                CommitBusConfig();
            });
            busAllowBox.ToolTip = TextManager.Get("xe.bus.allowtags").Fallback("Allow") + " — " + TextManager.Get("xe.bus.tagexpr.tip").Fallback("");
            busDenyBox = CreateAutoCommitTextBox(busRawExprRow, 0.22f, "xe.bus.denytags", text =>
            {
                if (suppressControlEvents) { return; }
                workingBus.DenyTags = text;
                CommitBusConfig();
            });
            busDenyBox.ToolTip = TextManager.Get("xe.bus.denytags").Fallback("Deny") + " — " + TextManager.Get("xe.bus.tagexpr.tip").Fallback("");
            busStockQuotaBox = CreateAutoCommitTextBox(busRawExprRow, 0.22f, "xe.bus.stockquota", text =>
            {
                if (suppressControlEvents) { return; }
                workingBus.StockQuota = text;
                CommitBusConfig();
            });
            busStockQuotaBox.ToolTip = TextManager.Get("xe.bus.stockquota").Fallback("Quota");
            busKeepListBox = CreateAutoCommitTextBox(busRawExprRow, 0.22f, "xe.bus.keeplist", text =>
            {
                if (suppressControlEvents) { return; }
                workingBus.KeepList = text;
                CommitBusConfig();
            });
            busKeepListBox.ToolTip = TextManager.Get("xe.bus.keeplist.tip");
            CreateCompactButton(busRawExprRow, 0.085f, "xe.net.applyshort", "OK", () =>
            {
                if (busAllowBox != null) { workingBus.AllowTags = busAllowBox.Text ?? string.Empty; }
                if (busDenyBox != null) { workingBus.DenyTags = busDenyBox.Text ?? string.Empty; }
                if (busStockQuotaBox != null) { workingBus.StockQuota = busStockQuotaBox.Text ?? string.Empty; }
                if (busKeepListBox != null) { workingBus.KeepList = busKeepListBox.Text ?? string.Empty; }
                CommitBusConfig();
            });
        }

        private void BuildBridgeEditor(GUIFrame parent)
        {
            bridgeConfigGroup = new GUILayoutGroup(new RectTransform(Vector2.One, parent.RectTransform), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.04f,
                Visible = false,
                IgnoreLayoutGroups = true
            };

            var chRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.24f), bridgeConfigGroup.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            CreateRowLabel(chRow, 0.20f, "xe.bridge.channel", "Channel");
            CreateCompactButton(chRow, 0.12f, "", "-10", () => AdjustBridgeChannel(-10));
            CreateCompactButton(chRow, 0.11f, "", "-1", () => AdjustBridgeChannel(-1));
            bridgeChannelLabel = new GUITextBlock(new RectTransform(new Vector2(0.18f, 1f), chRow.RectTransform), FormatChannel(1), Color.LightCyan, GUIStyle.SmallFont, Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            CreateCompactButton(chRow, 0.11f, "", "+1", () => AdjustBridgeChannel(1));
            CreateCompactButton(chRow, 0.12f, "", "+10", () => AdjustBridgeChannel(10));
        }

        private GUIButton BuildCategoryChipsRow(GUILayoutGroup parent, float heightRatio, List<ChipControl> chipList, bool isBus)
        {
            chipList.Clear();
            var row = new GUILayoutGroup(new RectTransform(new Vector2(1f, heightRatio), parent.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.008f
            };

            var defs = XeRuleIconHelper.QuickCategories;
            float iconSlotW = 0.78f / defs.Length;
            for (int i = 0; i < defs.Length; i++)
            {
                var def = defs[i];
                string tagVal = def.Tag;

                var frame = new GUIFrame(new RectTransform(new Vector2(iconSlotW, 0.94f), row.RectTransform), "InnerFrameDark")
                {
                    OutlineColor = Color.Transparent
                };
                var sprite = XeRuleIconHelper.ResolveCategorySprite(def, out Color tint);
                var icon = new GUIImage(new RectTransform(new Vector2(0.80f, 0.80f), frame.RectTransform, Anchor.Center), sprite, scaleToFit: true)
                {
                    Color = tint,
                    CanBeFocused = false
                };
                var btn = new GUIButton(new RectTransform(Vector2.One, frame.RectTransform), string.Empty, style: null)
                {
                    ToolTip = XeRuleIconHelper.FormatCategoryTooltip(def, 0),
                    OnClicked = (_, _) =>
                    {
                        ToggleQuickCategoryTag(tagVal, isBus);
                        return true;
                    }
                };
                chipList.Add(new ChipControl(def, frame, btn, icon));
            }

            var pencilBtn = CreateIconActionButton(row, 0.095f, XeRuleIconHelper.GetEditPencilSprite(),
                TextManager.Get("xe.ui.rawexpr.toggle.tip").Fallback("Toggle raw text expressions").Value,
                () =>
                {
                    rawExprExpanded = !rawExprExpanded;
                    if (driveRawExprRow != null)
                    {
                        driveRawExprRow.Visible = rawExprExpanded;
                        driveRawExprRow.IgnoreLayoutGroups = !rawExprExpanded;
                    }
                    if (busRawExprRow != null)
                    {
                        busRawExprRow.Visible = rawExprExpanded;
                        busRawExprRow.IgnoreLayoutGroups = !rawExprExpanded;
                    }
                    if (driveRawToggleBtn != null) { driveRawToggleBtn.Selected = rawExprExpanded; }
                    if (busRawToggleBtn != null) { busRawToggleBtn.Selected = rawExprExpanded; }
                    if (driveConfigGroup != null) { XeUiChromeHelper.FlushLayout(driveConfigGroup, commitVisible: true); }
                    if (busConfigGroup != null) { XeUiChromeHelper.FlushLayout(busConfigGroup, commitVisible: true); }
                    lastDriveChipSig = string.Empty;
                    lastBusChipSig = string.Empty;
                    lastBusContextChipSig = string.Empty;
                    lastBusKeepChipSig = string.Empty;
                    if (selectedKind == SourceKind.Drive) { SyncDriveUiFromWorking(); }
                    else if (selectedKind == SourceKind.Bus) { SyncBusUiFromWorking(); }
                });
            pencilBtn.Selected = rawExprExpanded;

            var clearBtn = CreateCompactButton(row, 0.095f, "", "×", () =>
            {
                if (isBus)
                {
                    workingBus.AllowTags = string.Empty;
                    workingBus.DenyTags = string.Empty;
                    CommitBusConfig();
                }
                else
                {
                    workingDrive.AllowTags = string.Empty;
                    workingDrive.DenyTags = string.Empty;
                    CommitDriveConfig();
                }
            });
            clearBtn.ToolTip = TextManager.Get("xe.net.tags.clear.tip");

            return pencilBtn;
        }

        private static GUIButton CreateIconActionButton(GUILayoutGroup parent, float widthRatio, Sprite? sprite, string tooltip, Action onClick)
        {
            var btn = new GUIButton(new RectTransform(new Vector2(widthRatio, 0.94f), parent.RectTransform), string.Empty, Alignment.Center, "GUIButtonSmallFreeScale")
            {
                ToolTip = tooltip,
                OnClicked = (_, _) =>
                {
                    onClick();
                    return true;
                }
            };
            if (sprite != null)
            {
                new GUIImage(new RectTransform(new Vector2(0.76f, 0.76f), btn.RectTransform, Anchor.Center), sprite, scaleToFit: true)
                {
                    CanBeFocused = false
                };
            }
            else
            {
                btn.Text = "≡";
            }
            return btn;
        }

        private static GUIFrame BuildVisualFilterStrip(GUILayoutGroup parent, float heightRatio, out GUIListBox chipStrip, out GUITextBlock hintLabel)
        {
            var stripRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, heightRatio), parent.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.006f
            };
            CreateRowLabel(stripRow, 0.125f, "xe.bus.filterstrip.label", "Filter");
            var frame = new GUIFrame(new RectTransform(new Vector2(0.869f, 0.96f), stripRow.RectTransform), "InnerFrameDark")
            {
                OutlineColor = new Color(70, 130, 145, 160),
                CanBeFocused = false
            };
            chipStrip = new GUIListBox(new RectTransform(new Vector2(0.98f, 0.92f), frame.RectTransform, Anchor.Center), isHorizontal: true);
            XeRuleChipStrip.ConfigureHorizontalChipStrip(chipStrip, spacing: 5);
            hintLabel = new GUITextBlock(
                new RectTransform(new Vector2(0.96f, 0.88f), frame.RectTransform, Anchor.Center),
                TextManager.Get("xe.bus.ghostexact.hint").Fallback("Drop item or click [+Filter] below"),
                DimHintColor,
                GUIStyle.SmallFont,
                Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            return frame;
        }

        private void BuildTagSwapPopover(GUIFrame root)
        {
            tagSwapPopover = new GUIFrame(new RectTransform(new Point(GUI.IntScale(190f), GUI.IntScale(180f)), root.RectTransform), "GUIFrame")
            {
                IgnoreLayoutGroups = true,
                Visible = false,
                CanBeFocused = true
            };
            tagSwapList = new GUIListBox(new RectTransform(new Vector2(0.92f, 0.90f), tagSwapPopover.RectTransform, Anchor.Center))
            {
                Spacing = 3
            };
        }

        private void OpenTagSwapPopover(string exactItemId, bool isBus, bool isDeny, Vector2 anchorPos)
        {
            if (tagSwapPopover == null || tagSwapList == null || tabRootFrame == null) { return; }
            if (!ItemPrefab.Prefabs.TryGet(exactItemId.ToIdentifier(), out var prefab) || prefab == null) { return; }

            var tags = XeRuleIconHelper.CollectUsefulTags(prefab);
            if (tags.Count == 0)
            {
                RemoveFilterToken(exactItemId, isBus, isDeny);
                return;
            }

            tagSwapList.ClearChildren();
            int rowH = GUI.IntScale(26f);
            for (int i = 0; i < tags.Count; i++)
            {
                string pickedTag = tags[i];
                var btn = new GUIButton(new RectTransform(new Point(tagSwapList.Content.Rect.Width - 6, rowH), tagSwapList.Content.RectTransform, isFixedSize: true),
                    XeRuleIconHelper.ResolveTokenDisplayName(pickedTag) + (string.Equals(XeRuleIconHelper.ResolveTokenDisplayName(pickedTag), pickedTag, StringComparison.OrdinalIgnoreCase) ? "" : $" ({pickedTag})"),
                    Alignment.CenterLeft,
                    "GUIButtonSmallFreeScale")
                {
                    OnClicked = (_, _) =>
                    {
                        ReplaceFilterToken(exactItemId, pickedTag, isBus, isDeny);
                        tagSwapPopover.Visible = false;
                        return true;
                    }
                };
                btn.TextBlock.AutoScaleHorizontal = true;
            }

            var delBtn = new GUIButton(new RectTransform(new Point(tagSwapList.Content.Rect.Width - 6, rowH), tagSwapList.Content.RectTransform, isFixedSize: true),
                TextManager.Get("xe.ui.chip.remove").Fallback("Remove"),
                Alignment.CenterLeft,
                "GUIButtonSmallFreeScale")
            {
                TextColor = UnlinkTextColor,
                OnClicked = (_, _) =>
                {
                    RemoveFilterToken(exactItemId, isBus, isDeny);
                    tagSwapPopover.Visible = false;
                    return true;
                }
            };
            _ = delBtn;

            int height = Math.Min(GUI.IntScale(220f), Math.Max(GUI.IntScale(64f), (tags.Count + 1) * (rowH + 3) + GUI.IntScale(18f)));
            tagSwapPopover.RectTransform.NonScaledSize = new Point(GUI.IntScale(210f), height);
            int relX = Math.Clamp((int)anchorPos.X - tabRootFrame.Rect.X, 4, Math.Max(4, tabRootFrame.Rect.Width - GUI.IntScale(216f)));
            int relY = Math.Clamp((int)anchorPos.Y - tabRootFrame.Rect.Y - height - 6, 4, Math.Max(4, tabRootFrame.Rect.Height - height - 4));
            tagSwapPopover.RectTransform.AbsoluteOffset = new Point(relX, relY);
            tagSwapPopover.Visible = true;
            tagSwapJustOpened = true;
            XeUiChromeHelper.FlushLayout(tagSwapPopover, commitVisible: true);
        }

        public void OnTabActivated()
        {
            CloseRoomPickerPopover();
            if (tagSwapPopover != null) { tagSwapPopover.Visible = false; }
            if (!directoryRequested)
            {
                RequestDirectory();
            }
            nextAutoRefreshTime = Timing.TotalTime + 0.5;
            nextLiveDetailsPollTime = 0.0;
        }

        public void Cleanup()
        {
            minimapWidget?.Cleanup();
            roomPickerMap?.Cleanup();
        }

        public void ApplyDirectory(XeNetGridDirectorySync directory)
        {
            currentDirectory = directory;
            var prevKind = selectedKind;
            var prevId = selectedEntityId;
            if (selectFirstBusOnNextDirectory)
            {
                selectFirstBusOnNextDirectory = false;
                if (directory.Buses != null && directory.Buses.Length > 0 && selectedKind != SourceKind.Bus)
                {
                    selectedKind = SourceKind.Bus;
                    selectedEntityId = directory.Buses[0].BusId;
                    lastAppliedControlSignature = string.Empty;
                    lastDetailsSignature = string.Empty;
                }
            }
            EnsureValidSelection(directory);
            bool selectionChanged = prevKind != selectedKind || prevId != selectedEntityId;
            RebuildLeftList(force: false);
            if (selectionChanged)
            {
                SyncLeftListSelectionHighlight();
            }
            LoadSelectedControlsFromDirectory(force: selectionChanged);
            RebuildDetailsPane(force: selectionChanged);
        }

        public void RefreshIfNeeded()
        {
            if (roomPickerPopover != null && roomPickerPopover.Visible)
            {
                if (roomPopoverJustOpened)
                {
                    roomPopoverJustOpened = false;
                }
                else if (PlayerInput.PrimaryMouseButtonClicked())
                {
                    Vector2 mouse = PlayerInput.MousePosition;
                    bool insidePopover = roomPickerPopover.Rect.Contains(mouse);
                    bool insideTrigger = roomFilterHost != null && roomFilterHost.Rect.Contains(mouse);
                    if (!insidePopover && !insideTrigger)
                    {
                        CloseRoomPickerPopover();
                    }
                }
            }

            if (tagSwapPopover != null && tagSwapPopover.Visible)
            {
                if (tagSwapJustOpened)
                {
                    tagSwapJustOpened = false;
                }
                else if (PlayerInput.PrimaryMouseButtonClicked() && !tagSwapPopover.Rect.Contains(PlayerInput.MousePosition))
                {
                    tagSwapPopover.Visible = false;
                }
            }

            if (XeDragDropBridge.IsDraggingValidItem && configDrawerExpanded && configEditorHost != null && configEditorHost.Visible)
            {
                Vector2 mouse = PlayerInput.MousePosition;
                if (selectedKind == SourceKind.Drive && driveGhostZone != null && driveGhostZone.Visible && driveGhostZone.Rect.Width > 0)
                {
                    XeDragDropBridge.SetActiveGhostDropZone(driveGhostZone.Rect, OnItemDroppedToTagPicker);
                }
                else if (selectedKind == SourceKind.Bus)
                {
                    if (busContextHost != null && busContextHost.Visible && busContextHost.Rect.Width > 0 && busContextHost.Rect.Contains(mouse))
                    {
                        XeDragDropBridge.SetActiveGhostDropZone(busContextHost.Rect, OnItemDroppedToContextStrip);
                    }
                    else if (busGhostZone != null && busGhostZone.Visible && busGhostZone.Rect.Width > 0)
                    {
                        XeDragDropBridge.SetActiveGhostDropZone(busGhostZone.Rect, OnItemDroppedToTagPicker);
                    }
                }
            }

            if (configDrawerExpanded && selectedKind == SourceKind.Bus && PlayerInput.ScrollWheelSpeed != 0)
            {
                GUIListBox? activeCountStrip = busPickupRow is { Visible: true }
                    ? busContextChipStrip
                    : (busNonPickupHintRow is { Visible: true } ? busKeepChipStrip : null);
                if (activeCountStrip != null)
                {
                    bool isQuotaStrip = ReferenceEquals(activeCountStrip, busContextChipStrip);
                    Vector2 wheelMouse = PlayerInput.MousePosition;
                    foreach (var btn in activeCountStrip.Content.GetAllChildren<GUIButton>())
                    {
                        if (btn != null && btn.Visible && btn.UserData is string tok && btn.Rect.Contains(wheelMouse))
                        {
                            AdjustContextCount(tok, PlayerInput.ScrollWheelSpeed > 0 ? 1 : -1, isQuotaStrip, remove: false);
                            break;
                        }
                    }
                }
            }

            if (terminalId == 0) { return; }

            double now = Timing.TotalTime;
            if (!directoryRequested || now >= nextAutoRefreshTime)
            {
                nextAutoRefreshTime = now + 2.0;
                if (Authority.IsServerAuthority)
                {
                    var latest = XeCommandBus.BuildGridDirectory(terminalId);
                    ApplyDirectory(latest);
                    directoryRequested = true;
                }
                else
                {
                    RequestDirectory();
                }
                return;
            }

            if (now >= nextLiveDetailsPollTime)
            {
                nextLiveDetailsPollTime = now + 0.45;
                RebuildLeftList(force: false);
                if (selectedKind == SourceKind.Bus || selectedKind == SourceKind.Drive)
                {
                    RebuildDetailsPane(force: false);
                }
            }
        }

        private void RequestDirectory()
        {
            directoryRequested = true;
            nextAutoRefreshTime = Timing.TotalTime + 1.5;
            XeCommandBus.RequestGridDirectory(terminalId);
        }

        private void EnsureValidSelection(XeNetGridDirectorySync dir)
        {
            if (selectedKind != SourceKind.None && SelectionExistsInDirectory(dir, selectedKind, selectedEntityId))
            {
                return;
            }

            if (dir.Drives != null && dir.Drives.Length > 0)
            {
                selectedKind = SourceKind.Drive;
                selectedEntityId = dir.Drives[0].DriveId;
                return;
            }

            if (dir.Buses != null && dir.Buses.Length > 0)
            {
                selectedKind = SourceKind.Bus;
                selectedEntityId = dir.Buses[0].BusId;
                return;
            }

            if (dir.WirelessBridges != null && dir.WirelessBridges.Length > 0)
            {
                selectedKind = SourceKind.WirelessBridge;
                selectedEntityId = dir.WirelessBridges[0].BridgeId;
                return;
            }

            if (dir.VirtualContainerIds != null && dir.VirtualContainerIds.Length > 0)
            {
                selectedKind = SourceKind.Virtual;
                selectedEntityId = 0;
                return;
            }

            selectedKind = SourceKind.None;
            selectedEntityId = 0;
        }

        private static bool SelectionExistsInDirectory(XeNetGridDirectorySync dir, SourceKind kind, ushort id)
        {
            switch (kind)
            {
                case SourceKind.Drive:
                    if (dir.Drives != null)
                    {
                        for (int i = 0; i < dir.Drives.Length; i++)
                        {
                            if (dir.Drives[i].DriveId == id) { return true; }
                        }
                    }
                    return false;
                case SourceKind.Bus:
                    if (dir.Buses != null)
                    {
                        for (int i = 0; i < dir.Buses.Length; i++)
                        {
                            if (dir.Buses[i].BusId == id) { return true; }
                        }
                    }
                    return false;
                case SourceKind.WirelessBridge:
                    if (dir.WirelessBridges != null)
                    {
                        for (int i = 0; i < dir.WirelessBridges.Length; i++)
                        {
                            if (dir.WirelessBridges[i].BridgeId == id) { return true; }
                        }
                    }
                    return false;
                case SourceKind.WirelessAp:
                    if (dir.WirelessApIds != null)
                    {
                        for (int i = 0; i < dir.WirelessApIds.Length; i++)
                        {
                            if (dir.WirelessApIds[i] == id) { return true; }
                        }
                    }
                    return false;
                case SourceKind.Virtual:
                    return dir.VirtualContainerIds != null && dir.VirtualContainerIds.Length > 0;
                default:
                    return false;
            }
        }

        private void SelectSource(SourceKind kind, ushort entityId)
        {
            if (selectedKind == kind && selectedEntityId == entityId) { return; }
            CommitPendingTextEdits();
            selectedKind = kind;
            selectedEntityId = entityId;
            lastAppliedControlSignature = string.Empty;
            LoadSelectedControlsFromDirectory(force: true);
            RebuildDetailsPane(force: true);
        }

        private void CommitPendingTextEdits()
        {
            if (selectedKind == SourceKind.Drive && selectedEntityId != 0)
            {
                string allow = driveAllowBox?.Text ?? workingDrive.AllowTags;
                string deny = driveDenyBox?.Text ?? workingDrive.DenyTags;
                if (!string.Equals(allow, committedDrive.AllowTags, StringComparison.Ordinal) ||
                    !string.Equals(deny, committedDrive.DenyTags, StringComparison.Ordinal))
                {
                    workingDrive.AllowTags = allow;
                    workingDrive.DenyTags = deny;
                    CommitDriveConfig();
                }
            }
            else if (selectedKind == SourceKind.Bus && selectedEntityId != 0)
            {
                string allow = busAllowBox?.Text ?? workingBus.AllowTags;
                string deny = busDenyBox?.Text ?? workingBus.DenyTags;
                string quota = busStockQuotaBox?.Text ?? workingBus.StockQuota;
                string keep = busKeepListBox?.Text ?? workingBus.KeepList;
                if (!string.Equals(allow, committedBus.AllowTags, StringComparison.Ordinal) ||
                    !string.Equals(deny, committedBus.DenyTags, StringComparison.Ordinal) ||
                    !string.Equals(quota, committedBus.StockQuota, StringComparison.Ordinal) ||
                    !string.Equals(keep, committedBus.KeepList, StringComparison.Ordinal))
                {
                    workingBus.AllowTags = allow;
                    workingBus.DenyTags = deny;
                    workingBus.StockQuota = quota;
                    workingBus.KeepList = keep;
                    CommitBusConfig();
                }
            }
        }

        private void RebuildLeftList(bool force)
        {
            if (sourceListBox == null || !currentDirectory.HasValue) { return; }
            var dir = currentDirectory.Value;

            int listWidth = Math.Max(180, sourceListBox.Content.Rect.Width - 10);
            var sb = new StringBuilder(256);
            var structSb = new StringBuilder(256);
            structSb.Append(listWidth).Append('|');

            var drives = dir.Drives ?? Array.Empty<XeNetDriveDirectoryEntry>();
            for (int i = 0; i < drives.Length; i++)
            {
                var d = drives[i];
                GetDriveSlotUsage(d, out int occupied, out int cap);
                bool hasFilter = !string.IsNullOrWhiteSpace(d.AllowTags) || !string.IsNullOrWhiteSpace(d.DenyTags);
                structSb.Append('D').Append(d.DriveId).Append(':').Append(d.Priority).Append(':').Append((int)d.AccessMode)
                        .Append(':').Append(hasFilter ? '1' : '0').Append(':').Append(cap > 0 ? '1' : '0').Append(';');
                sb.Append('D').Append(d.DriveId).Append(':').Append(d.Priority).Append(':').Append((int)d.AccessMode)
                  .Append(':').Append(hasFilter ? '1' : '0').Append(':').Append(occupied).Append('/').Append(cap).Append(';');
            }

            var buses = dir.Buses ?? Array.Empty<XeNetBusDirectoryEntry>();
            for (int i = 0; i < buses.Length; i++)
            {
                var b = buses[i];
                GetBusSlotSummary(b, out int usedSlots, out int totalSlots);
                bool hasFilter = !string.IsNullOrWhiteSpace(b.Rule.AllowTags) || !string.IsNullOrWhiteSpace(b.Rule.DenyTags);
                structSb.Append('B').Append(b.BusId).Append(':').Append(b.Rule.Priority).Append(':').Append((int)b.Rule.Role)
                        .Append(':').Append((int)b.Rule.AccessMode).Append(':').Append(hasFilter ? '1' : '0')
                        .Append(':').Append(totalSlots > 0 ? '1' : '0').Append(';');
                sb.Append('B').Append(b.BusId).Append(':').Append(b.Rule.Priority).Append(':').Append((int)b.Rule.Role)
                  .Append(':').Append((int)b.Rule.AccessMode).Append(':').Append(hasFilter ? '1' : '0')
                  .Append(':').Append(usedSlots).Append('/').Append(totalSlots).Append(';');
            }

            var virt = dir.VirtualContainerIds ?? Array.Empty<ushort>();
            var aps = dir.WirelessApIds ?? Array.Empty<ushort>();
            var bridges = dir.WirelessBridges ?? Array.Empty<XeNetWirelessBridgeEntry>();
            string tailSig = $"V{virt.Length}A{aps.Length}R{bridges.Length}|F{(int)leftFilterMode}|{leftSearchQuery}|{leftRoomFilter}";
            structSb.Append(tailSig);
            sb.Append(tailSig);

            CountNodesInActiveRoom(dir, out int roomDriveCount, out int roomBusCount, out int roomOtherCount);
            SyncLeftFilterButtons(roomDriveCount + roomBusCount + roomOtherCount, roomDriveCount, roomBusCount);
            SyncRoomFilterButtonVisual();

            string sig = sb.ToString();
            if (!force && string.Equals(sig, lastLeftListSignature, StringComparison.Ordinal))
            {
                return;
            }
            lastLeftListSignature = sig;

            if (unlinkAllBtn != null)
            {
                unlinkAllBtn.Enabled = buses.Length > 0;
                unlinkAllBtn.TextColor = buses.Length > 0 ? ChipDenyColor : DimHintColor;
            }

            string structSig = structSb.ToString();
            if (!force &&
                string.Equals(structSig, lastLeftStructureSignature, StringComparison.Ordinal) &&
                leftCardRefs.Count > 0)
            {
                for (int i = 0; i < drives.Length; i++)
                {
                    var d = drives[i];
                    if (leftCardRefs.TryGetValue((SourceKind.Drive, d.DriveId), out var refs))
                    {
                        GetDriveSlotUsage(d, out int occupied, out int cap);
                        UpdateLeftCardUsageInPlace(
                            refs,
                            occupied,
                            cap,
                            BuildNodeTooltip(GetEntityName(d.DriveId, "XE ME Drive"), GetRoomName(d.DriveId), FormatAccessBadge(d.AccessMode), string.Empty, d.Priority, d.AllowTags, d.DenyTags, occupied, cap));
                    }
                }
                for (int i = 0; i < buses.Length; i++)
                {
                    var b = buses[i];
                    if (leftCardRefs.TryGetValue((SourceKind.Bus, b.BusId), out var refs))
                    {
                        GetBusSlotSummary(b, out int usedSlots, out int totalSlots);
                        UpdateLeftCardUsageInPlace(
                            refs,
                            usedSlots,
                            totalSlots,
                            BuildNodeTooltip(GetBusDisplayName(b), GetRoomName(b.BusId), FormatAccessBadge(b.Rule.AccessMode), FormatBusRoleBadge(b), b.Rule.Priority, b.Rule.AllowTags, b.Rule.DenyTags, usedSlots, totalSlots));
                    }
                }
                SyncLeftListSelectionHighlight();
                return;
            }
            lastLeftStructureSignature = structSig;

            float prevScroll = sourceListBox.BarScroll;
            sourceListBox.ClearChildren();
            leftCardRefs.Clear();
            GUIComponent? toSelect = null;
            int renderedCards = 0;

            bool showDrives = leftFilterMode != LeftFilterMode.Cabinets;
            bool showCabinets = leftFilterMode != LeftFilterMode.Drives;
            bool showOther = leftFilterMode == LeftFilterMode.All;
            bool hasQuery = !string.IsNullOrEmpty(leftSearchQuery) || !string.IsNullOrEmpty(leftRoomFilter);

            // Section 1: ME Drives
            if (showDrives && drives.Length > 0)
            {
                var matchedDrives = new List<XeNetDriveDirectoryEntry>(drives.Length);
                for (int i = 0; i < drives.Length; i++)
                {
                    var d = drives[i];
                    if (MatchesLeftQuery(GetEntityName(d.DriveId, "XE ME Drive"), GetRoomName(d.DriveId), d.AllowTags, d.DenyTags))
                    {
                        matchedDrives.Add(d);
                    }
                }

                if (matchedDrives.Count > 0)
                {
                    if (leftFilterMode == LeftFilterMode.All)
                    {
                        AddLeftSectionHeader(
                            TextManager.Get("xe.net.sec.drives").Fallback("ME Drives").Value,
                            matchedDrives.Count,
                            listWidth);
                    }

                    for (int i = 0; i < matchedDrives.Count; i++)
                    {
                        var d = matchedDrives[i];
                        string devName = GetEntityName(d.DriveId, "XE ME Drive");
                        string room = GetRoomName(d.DriveId);
                        GetDriveSlotUsage(d, out int occupied, out int cap);
                        bool hasFilter = !string.IsNullOrWhiteSpace(d.AllowTags) || !string.IsNullOrWhiteSpace(d.DenyTags);
                        bool isReadOnly = d.AccessMode == XeAccessMode.ReadOnly;
                        string priText = d.Priority != 0 ? FormatPriorityBadge(d.Priority) : string.Empty;
                        Color nameColor = isReadOnly
                            ? ChipDenyColor
                            : (d.Priority > 0 ? Color.LightGoldenrodYellow : Color.LightCyan);
                        var prefab = ResolveEntityPrefab(d.DriveId, "xe_drive");
                        string tip = BuildNodeTooltip(devName, room, FormatAccessBadge(d.AccessMode), string.Empty, d.Priority, d.AllowTags, d.DenyTags, occupied, cap);

                        var card = AddLeftRichCard(
                            listWidth,
                            prefab,
                            fallbackSprite: null,
                            title: devName,
                            titleColor: nameColor,
                            subtitle: room,
                            usedSlots: occupied,
                            totalSlots: cap,
                            rightMetaText: string.Empty,
                            showLockIcon: isReadOnly,
                            showFilterIcon: hasFilter,
                            roleBadge: string.Empty,
                            roleBadgeColor: Color.White,
                            priorityText: priText,
                            priorityColor: d.Priority > 0 ? Color.LightGoldenrodYellow : DimHintColor,
                            tooltip: tip,
                            sel: new SourceSelection(SourceKind.Drive, d.DriveId),
                            isSelected: selectedKind == SourceKind.Drive && selectedEntityId == d.DriveId);
                        renderedCards++;
                        if (selectedKind == SourceKind.Drive && selectedEntityId == d.DriveId)
                        {
                            toSelect = card;
                        }
                    }
                }
            }

            // Section 2: Linked Containers / Buses
            if (showCabinets)
            {
                if (buses.Length == 0 && !hasQuery)
                {
                    if (leftFilterMode == LeftFilterMode.All)
                    {
                        AddLeftSectionHeader(
                            TextManager.Get("xe.net.sec.cabinets").Fallback("Linked Containers").Value,
                            0,
                            listWidth);
                    }
                    var emptyRow = new GUITextBlock(
                        new RectTransform(new Point(listWidth, 42), sourceListBox.Content.RectTransform, isFixedSize: true),
                        TextManager.Get("xe.ui.nobuses").Fallback("No linked cabinets yet. Click Link All Containers below."),
                        DimHintColor,
                        GUIStyle.SmallFont,
                        Alignment.CenterLeft,
                        wrap: true)
                    {
                        CanBeFocused = false,
                        Padding = new Vector4(6, 2, 6, 2),
                        UserData = null
                    };
                }
                else
                {
                    var matchedBuses = new List<XeNetBusDirectoryEntry>(buses.Length);
                    for (int i = 0; i < buses.Length; i++)
                    {
                        var b = buses[i];
                        if (MatchesLeftQuery(GetBusDisplayName(b), GetRoomName(b.BusId), b.Rule.AllowTags, b.Rule.DenyTags))
                        {
                            matchedBuses.Add(b);
                        }
                    }

                    if (matchedBuses.Count > 0)
                    {
                        if (leftFilterMode == LeftFilterMode.All)
                        {
                            AddLeftSectionHeader(
                                TextManager.Get("xe.net.sec.cabinets").Fallback("Linked Containers").Value,
                                matchedBuses.Count,
                                listWidth);
                        }

                        for (int i = 0; i < matchedBuses.Count; i++)
                        {
                            var b = matchedBuses[i];
                            string cabName = GetBusDisplayName(b);
                            string room = GetRoomName(b.BusId);
                            bool hasFilter = !string.IsNullOrWhiteSpace(b.Rule.AllowTags) || !string.IsNullOrWhiteSpace(b.Rule.DenyTags);
                            bool isReadOnly = b.Rule.AccessMode == XeAccessMode.ReadOnly;
                            bool isWriteOnly = b.Rule.AccessMode == XeAccessMode.WriteOnly;
                            GetBusSlotSummary(b, out int usedSlots, out int totalSlots);

                            string roleBadge = b.Rule.Role switch
                            {
                                XeBusRole.BufferIn => TextManager.Get("xe.net.badge.buffer").Fallback("Buffer").Value,
                                XeBusRole.PickupOut => TextManager.Get("xe.net.badge.pickup").Fallback("Restock").Value,
                                _ => isWriteOnly ? TextManager.Get("xe.net.badge.wo").Fallback("Write").Value : string.Empty
                            };
                            Color roleBadgeColor = b.Rule.Role switch
                            {
                                XeBusRole.BufferIn => Color.LightGoldenrodYellow,
                                XeBusRole.PickupOut => ChipAllowColor,
                                _ => ChipDenyColor
                            };
                            string priText = b.Rule.Priority != 0 ? FormatPriorityBadge(b.Rule.Priority) : string.Empty;
                            Color nameColor = b.Rule.Role switch
                            {
                                XeBusRole.BufferIn => Color.LightGoldenrodYellow,
                                XeBusRole.PickupOut => Color.LightGreen,
                                _ => hasFilter ? new Color(175, 230, 248) : GUIStyle.TextColorNormal
                            };
                            var prefab = ResolveBusVisualPrefab(b);
                            string tip = BuildNodeTooltip(cabName, room, FormatAccessBadge(b.Rule.AccessMode), FormatBusRoleBadge(b), b.Rule.Priority, b.Rule.AllowTags, b.Rule.DenyTags, usedSlots, totalSlots);

                            var card = AddLeftRichCard(
                                listWidth,
                                prefab,
                                fallbackSprite: null,
                                title: cabName,
                                titleColor: nameColor,
                                subtitle: room,
                                usedSlots: usedSlots,
                                totalSlots: totalSlots,
                                rightMetaText: string.Empty,
                                showLockIcon: isReadOnly,
                                showFilterIcon: hasFilter,
                                roleBadge: roleBadge,
                                roleBadgeColor: roleBadgeColor,
                                priorityText: priText,
                                priorityColor: b.Rule.Priority > 0 ? Color.LightGoldenrodYellow : DimHintColor,
                                tooltip: tip,
                                sel: new SourceSelection(SourceKind.Bus, b.BusId),
                                isSelected: selectedKind == SourceKind.Bus && selectedEntityId == b.BusId);
                            renderedCards++;
                            if (selectedKind == SourceKind.Bus && selectedEntityId == b.BusId)
                            {
                                toSelect = card;
                            }
                        }
                    }
                }
            }

            // Section 3: Virtual / AP / Bridges (shown in All mode when present)
            if (showOther && (virt.Length > 0 || aps.Length > 0 || bridges.Length > 0))
            {
                bool showVirt = virt.Length > 0 &&
                                MatchesVirtualRoomFilter(virt) &&
                                MatchesTextQuery(TextManager.Get("xe.ui.virtualcabs").Fallback("Auto-Mounted").Value, string.Empty, null, null);
                var matchedAps = new List<ushort>(aps.Length);
                for (int i = 0; i < aps.Length; i++)
                {
                    if (MatchesLeftQuery(GetEntityName(aps[i], "Wireless AP"), GetRoomName(aps[i]), null, null))
                    {
                        matchedAps.Add(aps[i]);
                    }
                }
                var matchedBridges = new List<XeNetWirelessBridgeEntry>(bridges.Length);
                for (int i = 0; i < bridges.Length; i++)
                {
                    if (MatchesLeftQuery(GetEntityName(bridges[i].BridgeId, "Wireless Bridge"), GetRoomName(bridges[i].BridgeId), null, null))
                    {
                        matchedBridges.Add(bridges[i]);
                    }
                }

                int matchedOther = (showVirt ? 1 : 0) + matchedAps.Count + matchedBridges.Count;
                if (matchedOther > 0)
                {
                    AddLeftSectionHeader(
                        TextManager.Get("xe.net.sec.virtual").Fallback("Other Nodes").Value,
                        matchedOther,
                        listWidth);

                    EnsureVanillaStyleSprites();
                    if (showVirt)
                    {
                        string vLabel = TextManager.Get("xe.ui.virtualcabs").Fallback("Auto-Mounted").Value;
                        var card = AddLeftRichCard(
                            listWidth,
                            prefab: null,
                            fallbackSprite: cachedVirtualCrateSprite,
                            title: vLabel,
                            titleColor: new Color(175, 215, 230),
                            subtitle: TextManager.Get("xe.net.sec.virtual").Fallback("Other Nodes").Value,
                            usedSlots: 0,
                            totalSlots: 0,
                            rightMetaText: $"×{virt.Length}",
                            showLockIcon: false,
                            showFilterIcon: false,
                            roleBadge: string.Empty,
                            roleBadgeColor: Color.White,
                            priorityText: string.Empty,
                            priorityColor: DimHintColor,
                            tooltip: $"{vLabel} ({virt.Length})",
                            sel: new SourceSelection(SourceKind.Virtual, 0),
                            isSelected: selectedKind == SourceKind.Virtual);
                        renderedCards++;
                        if (selectedKind == SourceKind.Virtual) { toSelect = card; }
                    }

                    for (int i = 0; i < matchedAps.Count; i++)
                    {
                        ushort apId = matchedAps[i];
                        string apName = GetEntityName(apId, "Wireless AP");
                        string room = GetRoomName(apId);
                        var card = AddLeftRichCard(
                            listWidth,
                            ResolveEntityPrefab(apId, "xe_wireless_ap"),
                            fallbackSprite: null,
                            title: apName,
                            titleColor: Color.Cyan,
                            subtitle: room,
                            usedSlots: 0,
                            totalSlots: 0,
                            rightMetaText: TextManager.Get("xe.status.online").Fallback("Online").Value,
                            showLockIcon: false,
                            showFilterIcon: false,
                            roleBadge: string.Empty,
                            roleBadgeColor: Color.White,
                            priorityText: string.Empty,
                            priorityColor: DimHintColor,
                            tooltip: $"{apName} · {room}",
                            sel: new SourceSelection(SourceKind.WirelessAp, apId),
                            isSelected: selectedKind == SourceKind.WirelessAp && selectedEntityId == apId);
                        renderedCards++;
                        if (selectedKind == SourceKind.WirelessAp && selectedEntityId == apId) { toSelect = card; }
                    }

                    for (int i = 0; i < matchedBridges.Count; i++)
                    {
                        var br = matchedBridges[i];
                        string brName = GetEntityName(br.BridgeId, "Wireless Bridge");
                        string room = GetRoomName(br.BridgeId);
                        string ch = FormatChannel(br.Channel);
                        var card = AddLeftRichCard(
                            listWidth,
                            ResolveEntityPrefab(br.BridgeId, "xe_wireless_bridge"),
                            fallbackSprite: null,
                            title: brName,
                            titleColor: Color.Gold,
                            subtitle: room,
                            usedSlots: 0,
                            totalSlots: 0,
                            rightMetaText: ch,
                            showLockIcon: false,
                            showFilterIcon: false,
                            roleBadge: string.Empty,
                            roleBadgeColor: Color.White,
                            priorityText: string.Empty,
                            priorityColor: DimHintColor,
                            tooltip: $"{brName} · {room} ({ch})",
                            sel: new SourceSelection(SourceKind.WirelessBridge, br.BridgeId),
                            isSelected: selectedKind == SourceKind.WirelessBridge && selectedEntityId == br.BridgeId);
                        renderedCards++;
                        if (selectedKind == SourceKind.WirelessBridge && selectedEntityId == br.BridgeId) { toSelect = card; }
                    }
                }
            }

            if (renderedCards == 0 && (hasQuery || leftFilterMode != LeftFilterMode.All))
            {
                new GUITextBlock(
                    new RectTransform(new Point(listWidth, 42), sourceListBox.Content.RectTransform, isFixedSize: true),
                    TextManager.Get("xe.net.search.empty").Fallback("No matching drives or containers"),
                    DimHintColor,
                    GUIStyle.SmallFont,
                    Alignment.Center,
                    wrap: true)
                {
                    CanBeFocused = false,
                    UserData = null
                };
            }

            if (toSelect != null)
            {
                sourceListBox.Select(toSelect, GUIListBox.Force.Yes);
            }
            XeUiChromeHelper.FlushListBox(sourceListBox, prevScroll);
        }

        private static void UpdateLeftCardUsageInPlace(LeftCardRefs refs, int usedSlots, int totalSlots, string tooltip)
        {
            refs.RowFrame.ToolTip = tooltip;
            if (totalSlots <= 0) { return; }
            float ratio = Math.Clamp((float)usedSlots / totalSlots, 0f, 1f);
            if (refs.Bar != null)
            {
                refs.Bar.BarSize = ratio;
                refs.Bar.Color = GetUtilizationColor(ratio);
            }
            if (refs.CountLabel != null)
            {
                refs.CountLabel.Text = $"{usedSlots}/{totalSlots}";
                refs.CountLabel.TextColor = ratio >= 0.90f
                    ? GUIStyle.Red
                    : (ratio >= 0.75f ? ChipDenyColor : new Color(195, 225, 232));
            }
        }

        private void SetLeftFilterMode(LeftFilterMode mode)
        {
            if (leftFilterMode == mode) { return; }
            leftFilterMode = mode;
            RebuildLeftList(force: true);
        }

        private void SyncLeftFilterButtons(int totalCount, int driveCount, int cabinetCount)
        {
            if (filterAllLabel != null)
            {
                filterAllLabel.Text = totalCount.ToString(CultureInfo.InvariantCulture);
            }
            if (filterAllBtn != null)
            {
                filterAllBtn.ToolTip = TextManager.GetWithVariable("xe.net.filter.all", "%1", totalCount.ToString(CultureInfo.InvariantCulture))
                    .Fallback($"All ({totalCount})");
            }
            XeUiChromeHelper.SetIconLabelButtonColors(filterAllBtn, filterAllIcon, filterAllLabel, leftFilterMode == LeftFilterMode.All, HeaderAccentColor, DimHintColor);

            if (filterDrivesLabel != null)
            {
                filterDrivesLabel.Text = driveCount.ToString(CultureInfo.InvariantCulture);
            }
            if (filterDrivesBtn != null)
            {
                filterDrivesBtn.ToolTip = TextManager.GetWithVariable("xe.net.filter.drives", "%1", driveCount.ToString(CultureInfo.InvariantCulture))
                    .Fallback($"Drives ({driveCount})");
            }
            XeUiChromeHelper.SetIconLabelButtonColors(filterDrivesBtn, filterDrivesIcon, filterDrivesLabel, leftFilterMode == LeftFilterMode.Drives, HeaderAccentColor, DimHintColor);

            if (filterCabinetsLabel != null)
            {
                filterCabinetsLabel.Text = cabinetCount.ToString(CultureInfo.InvariantCulture);
            }
            if (filterCabinetsBtn != null)
            {
                filterCabinetsBtn.ToolTip = TextManager.GetWithVariable("xe.net.filter.cabinets", "%1", cabinetCount.ToString(CultureInfo.InvariantCulture))
                    .Fallback($"Cabinets ({cabinetCount})");
            }
            XeUiChromeHelper.SetIconLabelButtonColors(filterCabinetsBtn, filterCabinetsIcon, filterCabinetsLabel, leftFilterMode == LeftFilterMode.Cabinets, HeaderAccentColor, DimHintColor);
        }

        private bool MatchesRoomFilter(string room)
        {
            if (string.IsNullOrEmpty(leftRoomFilter)) { return true; }
            return string.Equals(room, leftRoomFilter, StringComparison.OrdinalIgnoreCase);
        }

        private bool MatchesVirtualRoomFilter(ushort[] virt)
        {
            if (string.IsNullOrEmpty(leftRoomFilter)) { return true; }
            for (int i = 0; i < virt.Length; i++)
            {
                if (MatchesRoomFilter(GetRoomName(virt[i]))) { return true; }
            }
            return false;
        }

        private bool MatchesTextQuery(string name, string room, string? allowTags, string? denyTags)
        {
            if (string.IsNullOrEmpty(leftSearchQuery)) { return true; }
            string combinedName = string.IsNullOrEmpty(room) ? name : $"{name} {room}";
            string? combinedTags = string.IsNullOrEmpty(allowTags)
                ? denyTags
                : (string.IsNullOrEmpty(denyTags) ? allowTags : $"{allowTags},{denyTags}");
            return XeSearchMatcher.Matches(leftSearchQuery, combinedName, room, combinedTags);
        }

        private bool MatchesLeftQuery(string name, string room, string? allowTags, string? denyTags)
        {
            return MatchesRoomFilter(room) && MatchesTextQuery(name, room, allowTags, denyTags);
        }

        private void CountNodesInActiveRoom(XeNetGridDirectorySync dir, out int driveCount, out int busCount, out int otherCount)
        {
            var drives = dir.Drives ?? Array.Empty<XeNetDriveDirectoryEntry>();
            var buses = dir.Buses ?? Array.Empty<XeNetBusDirectoryEntry>();
            var virt = dir.VirtualContainerIds ?? Array.Empty<ushort>();
            var aps = dir.WirelessApIds ?? Array.Empty<ushort>();
            var bridges = dir.WirelessBridges ?? Array.Empty<XeNetWirelessBridgeEntry>();

            if (string.IsNullOrEmpty(leftRoomFilter))
            {
                driveCount = drives.Length;
                busCount = buses.Length;
                otherCount = (virt.Length > 0 ? 1 : 0) + aps.Length + bridges.Length;
                return;
            }

            driveCount = 0;
            for (int i = 0; i < drives.Length; i++)
            {
                if (MatchesRoomFilter(GetRoomName(drives[i].DriveId))) { driveCount++; }
            }
            busCount = 0;
            for (int i = 0; i < buses.Length; i++)
            {
                if (MatchesRoomFilter(GetRoomName(buses[i].BusId))) { busCount++; }
            }
            otherCount = (virt.Length > 0 && MatchesVirtualRoomFilter(virt)) ? 1 : 0;
            for (int i = 0; i < aps.Length; i++)
            {
                if (MatchesRoomFilter(GetRoomName(aps[i]))) { otherCount++; }
            }
            for (int i = 0; i < bridges.Length; i++)
            {
                if (MatchesRoomFilter(GetRoomName(bridges[i].BridgeId))) { otherCount++; }
            }
        }

        public static void ResetStaticCache()
        {
            cachedLockSprite = null;
            cachedFilterTagSprite = null;
            cachedVirtualCrateSprite = null;
            styleSpritesLoaded = false;
        }

        private static void EnsureVanillaStyleSprites()
        {
            if (styleSpritesLoaded &&
                (cachedLockSprite == null || XeRuleIconHelper.IsSpriteDrawable(cachedLockSprite)) &&
                (cachedFilterTagSprite == null || XeRuleIconHelper.IsSpriteDrawable(cachedFilterTagSprite)) &&
                (cachedVirtualCrateSprite == null || XeRuleIconHelper.IsSpriteDrawable(cachedVirtualCrateSprite)))
            {
                return;
            }
            styleSpritesLoaded = true;
            cachedLockSprite = GUIStyle.GetComponentStyle("LockIcon")?.GetDefaultSprite();
            cachedFilterTagSprite = GUIStyle.GetComponentStyle("EditContainerTagsButton")?.GetDefaultSprite();
            cachedVirtualCrateSprite = GUIStyle.GetComponentStyle("StoreShoppingCrateIcon")?.GetDefaultSprite()
                ?? GUIStyle.GetComponentStyle("CategoryButton.Equipment")?.GetDefaultSprite();
        }

        private static ItemPrefab? ResolveEntityPrefab(ushort entityId, string? fallbackPrefabId = null)
        {
            if (entityId != 0 && Entity.FindEntityByID(entityId) is Item item && !item.Removed && item.Prefab != null)
            {
                return item.Prefab;
            }
            if (!string.IsNullOrEmpty(fallbackPrefabId) && ItemPrefab.Prefabs.TryGet(new Identifier(fallbackPrefabId), out var prefab))
            {
                return prefab;
            }
            return null;
        }

        private static ItemPrefab? ResolveBusVisualPrefab(XeNetBusDirectoryEntry bus)
        {
            if (bus.LinkedContainerIds != null && bus.LinkedContainerIds.Length > 0)
            {
                for (int i = 0; i < bus.LinkedContainerIds.Length; i++)
                {
                    var linkedPrefab = ResolveEntityPrefab(bus.LinkedContainerIds[i]);
                    if (linkedPrefab != null) { return linkedPrefab; }
                }
            }
            return ResolveEntityPrefab(bus.BusId, "xe_storage_bus");
        }

        private static string BuildNodeTooltip(
            string name,
            string room,
            string accessText,
            string roleText,
            int priority,
            string? allowTags,
            string? denyTags,
            int usedSlots,
            int totalSlots)
        {
            var sb = new StringBuilder(128);
            sb.Append(name).Append(" (").Append(room).Append(')');
            sb.Append('\n').Append(accessText);
            if (!string.IsNullOrEmpty(roleText)) { sb.Append(", ").Append(roleText); }
            if (priority != 0) { sb.Append(", ").Append(FormatPriorityBadge(priority)); }
            if (totalSlots > 0) { sb.Append(", ").Append(usedSlots).Append('/').Append(totalSlots); }
            if (!string.IsNullOrWhiteSpace(allowTags)) { sb.Append("\n+ ").Append(allowTags.Trim()); }
            if (!string.IsNullOrWhiteSpace(denyTags)) { sb.Append("\n- ").Append(denyTags.Trim()); }
            return sb.ToString();
        }

        private void SyncLeftListSelectionHighlight()
        {
            if (sourceListBox == null) { return; }
            foreach (var child in sourceListBox.Content.Children)
            {
                if (child.UserData is SourceSelection sel &&
                    sel.Kind == selectedKind &&
                    sel.EntityId == selectedEntityId)
                {
                    if (!ReferenceEquals(sourceListBox.SelectedComponent, child))
                    {
                        sourceListBox.Select(child, GUIListBox.Force.Yes);
                    }
                    return;
                }
            }
        }

        private void AddLeftSectionHeader(string title, int count, int width)
        {
            if (sourceListBox == null) { return; }
            var hdrBar = new GUIFrame(new RectTransform(new Point(width, 22), sourceListBox.Content.RectTransform, isFixedSize: true), null)
            {
                Color = new Color(18, 32, 38, 175),
                CanBeFocused = false,
                UserData = null
            };
            var row = new GUILayoutGroup(new RectTransform(new Vector2(0.94f, 0.90f), hdrBar.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.025f,
                CanBeFocused = false
            };
            new GUITextBlock(
                new RectTransform(new Vector2(0.54f, 1f), row.RectTransform),
                title,
                HeaderAccentColor,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                Padding = Vector4.Zero,
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            new GUIFrame(new RectTransform(new Vector2(0.32f, 0.14f), row.RectTransform, Anchor.CenterLeft), "HorizontalLine")
            {
                Color = new Color(135, 205, 220, 165),
                CanBeFocused = false
            };
            new GUITextBlock(
                new RectTransform(new Vector2(0.10f, 1f), row.RectTransform),
                count.ToString(CultureInfo.InvariantCulture),
                DimHintColor,
                GUIStyle.SmallFont,
                Alignment.CenterRight)
            {
                Padding = Vector4.Zero,
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
        }

        private GUIFrame AddLeftRichCard(
            int width,
            ItemPrefab? prefab,
            Sprite? fallbackSprite,
            string title,
            Color titleColor,
            string subtitle,
            int usedSlots,
            int totalSlots,
            string rightMetaText,
            bool showLockIcon,
            bool showFilterIcon,
            string roleBadge,
            Color roleBadgeColor,
            string priorityText,
            Color priorityColor,
            string tooltip,
            SourceSelection sel,
            bool isSelected)
        {
            EnsureVanillaStyleSprites();

            var rowFrame = new GUIFrame(new RectTransform(new Point(width, 58), sourceListBox!.Content.RectTransform, isFixedSize: true), "ListBoxElement")
            {
                Color = new Color(210, 235, 240, 125),
                UserData = sel,
                Selected = isSelected,
                ToolTip = tooltip
            };

            var outer = new GUILayoutGroup(new RectTransform(new Vector2(0.94f, 0.78f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.028f,
                CanBeFocused = false
            };

            // Left frameless real item icon (matching vanilla Fabricator/Store list rows)
            var sprite = prefab?.InventoryIcon ?? prefab?.Sprite ?? fallbackSprite;
            Color spriteColor = prefab != null
                ? (prefab.InventoryIcon != null ? prefab.InventoryIconColor : prefab.SpriteColor)
                : HeaderAccentColor;
            if (sprite != null)
            {
                new GUIImage(new RectTransform(new Vector2(0.145f, 0.92f), outer.RectTransform, Anchor.CenterLeft), sprite, scaleToFit: true)
                {
                    Color = spriteColor,
                    CanBeFocused = false
                };
            }
            else
            {
                new GUIFrame(new RectTransform(new Vector2(0.145f, 0.92f), outer.RectTransform, Anchor.CenterLeft), null)
                {
                    Color = Color.Transparent,
                    CanBeFocused = false
                };
            }

            // Right two-row information column (TopLeft childAnchor so rows stay symmetrically centered inside outer)
            var infoCol = new GUILayoutGroup(new RectTransform(new Vector2(0.825f, 1f), outer.RectTransform), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.08f,
                CanBeFocused = false
            };

            // Top row: Name + compact visual badges (icons + optional role/priority)
            var topRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.48f), infoCol.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.018f,
                CanBeFocused = false
            };

            float badgeWidth = 0f;
            bool hasFilterSprite = showFilterIcon && XeRuleIconHelper.IsSpriteDrawable(cachedFilterTagSprite);
            bool hasLockSprite = showLockIcon && XeRuleIconHelper.IsSpriteDrawable(cachedLockSprite);
            bool hasRoleText = !string.IsNullOrEmpty(roleBadge);
            bool hasPriText = !string.IsNullOrEmpty(priorityText);
            if (hasFilterSprite) { badgeWidth += 0.08f; }
            if (hasLockSprite) { badgeWidth += 0.08f; }
            if (hasRoleText) { badgeWidth += 0.18f; }
            if (hasPriText) { badgeWidth += 0.21f; }

            float titleWidth = Math.Max(0.42f, 1f - badgeWidth - (badgeWidth > 0f ? 0.02f : 0f));
            new GUITextBlock(new RectTransform(new Vector2(titleWidth, 1f), topRow.RectTransform), title, titleColor, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                Padding = Vector4.Zero,
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            if (hasFilterSprite)
            {
                new GUIImage(new RectTransform(new Vector2(0.075f, 0.68f), topRow.RectTransform, Anchor.CenterRight), cachedFilterTagSprite, scaleToFit: true)
                {
                    Color = HeaderAccentColor,
                    CanBeFocused = false
                };
            }
            if (hasLockSprite)
            {
                new GUIImage(new RectTransform(new Vector2(0.075f, 0.72f), topRow.RectTransform, Anchor.CenterRight), cachedLockSprite, scaleToFit: true)
                {
                    Color = ChipDenyColor,
                    CanBeFocused = false
                };
            }
            if (hasRoleText)
            {
                new GUITextBlock(new RectTransform(new Vector2(0.17f, 1f), topRow.RectTransform), roleBadge, roleBadgeColor, GUIStyle.SmallFont, Alignment.CenterRight)
                {
                    Padding = Vector4.Zero,
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
            }
            if (hasPriText)
            {
                new GUITextBlock(new RectTransform(new Vector2(0.205f, 1f), topRow.RectTransform), priorityText, priorityColor, GUIStyle.SmallFont, Alignment.CenterRight)
                {
                    Padding = Vector4.Zero,
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
            }

            // Bottom row: Room subtitle + vanilla GUIProgressBar utilization gauge + count
            var botRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.44f), infoCol.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.024f,
                CanBeFocused = false
            };

            if (totalSlots > 0)
            {
                float ratio = Math.Clamp((float)usedSlots / totalSlots, 0f, 1f);
                new GUITextBlock(new RectTransform(new Vector2(0.36f, 1f), botRow.RectTransform), subtitle, DimHintColor, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    Padding = Vector4.Zero,
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
                var bar = new GUIProgressBar(new RectTransform(new Vector2(0.40f, 0.62f), botRow.RectTransform, Anchor.CenterLeft), ratio, GetUtilizationColor(ratio))
                {
                    CanBeFocused = false
                };
                Color countColor = ratio >= 0.90f
                    ? GUIStyle.Red
                    : (ratio >= 0.75f ? ChipDenyColor : new Color(195, 225, 232));
                var countLbl = new GUITextBlock(
                    new RectTransform(new Vector2(0.20f, 1f), botRow.RectTransform),
                    $"{usedSlots}/{totalSlots}",
                    countColor,
                    GUIStyle.SmallFont,
                    Alignment.CenterRight)
                {
                    Padding = Vector4.Zero,
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
                leftCardRefs[(sel.Kind, sel.EntityId)] = new LeftCardRefs
                {
                    RowFrame = rowFrame,
                    Bar = bar,
                    CountLabel = countLbl
                };
            }
            else
            {
                leftCardRefs[(sel.Kind, sel.EntityId)] = new LeftCardRefs
                {
                    RowFrame = rowFrame
                };
                new GUITextBlock(new RectTransform(new Vector2(0.66f, 1f), botRow.RectTransform), subtitle, DimHintColor, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    Padding = Vector4.Zero,
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
                new GUITextBlock(new RectTransform(new Vector2(0.31f, 1f), botRow.RectTransform), rightMetaText, HeaderAccentColor, GUIStyle.SmallFont, Alignment.CenterRight)
                {
                    Padding = Vector4.Zero,
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
            }

            return rowFrame;
        }

        private void SetSelectedHeaderIcon(ItemPrefab? prefab, Sprite? fallbackSprite = null)
        {
            if (selectedIconImage == null) { return; }
            var sprite = prefab?.InventoryIcon ?? prefab?.Sprite ?? fallbackSprite;
            selectedIconImage.Sprite = sprite;
            selectedIconImage.Color = prefab != null
                ? (prefab.InventoryIcon != null ? prefab.InventoryIconColor : prefab.SpriteColor)
                : HeaderAccentColor;
            selectedIconImage.Visible = sprite != null;
            (selectedIconImage.Parent as GUILayoutGroup)?.Recalculate();
        }

        private void LoadSelectedControlsFromDirectory(bool force = false)
        {
            if (!currentDirectory.HasValue)
            {
                SyncEditorVisibility();
                return;
            }
            var dir = currentDirectory.Value;

            string controlSig = BuildSelectedControlSignature(dir);
            if (!force && string.Equals(controlSig, lastAppliedControlSignature, StringComparison.Ordinal))
            {
                return;
            }
            lastAppliedControlSignature = controlSig;

            SyncEditorVisibility();

            if (selectedKind == SourceKind.Drive && FindDriveEntry(dir, selectedEntityId, out var drive))
            {
                workingDrive = new XeDriveConfig
                {
                    Priority = drive.Priority,
                    AccessMode = drive.AccessMode == XeAccessMode.WriteOnly ? XeAccessMode.ReadWrite : drive.AccessMode,
                    AllowTags = drive.AllowTags ?? string.Empty,
                    DenyTags = drive.DenyTags ?? string.Empty
                };
                committedDrive = workingDrive.Clone();

                SetSelectedHeaderIcon(ResolveEntityPrefab(drive.DriveId, "xe_drive"));
                if (selectedTitleLabel != null)
                {
                    selectedTitleLabel.Text = $"{GetEntityName(drive.DriveId, "XE ME Drive")} · {GetRoomName(drive.DriveId)}";
                }
                SyncDriveUiFromWorking();
            }
            else if (selectedKind == SourceKind.Bus && FindBusEntry(dir, selectedEntityId, out var bus))
            {
                workingBus = bus.Rule.ToConfig();
                committedBus = workingBus.Clone();

                SetSelectedHeaderIcon(ResolveBusVisualPrefab(bus));
                if (selectedTitleLabel != null)
                {
                    selectedTitleLabel.Text = $"{GetBusDisplayName(bus)} · {GetRoomName(bus.BusId)}";
                }
                SyncBusUiFromWorking();
            }
            else if (selectedKind == SourceKind.WirelessBridge && FindBridgeEntry(dir, selectedEntityId, out var bridge))
            {
                workingBridgeChannel = Math.Clamp(bridge.Channel, 1, 99);
                string chText = FormatChannel(workingBridgeChannel);
                SetSelectedHeaderIcon(ResolveEntityPrefab(bridge.BridgeId, "xe_wireless_bridge"));
                if (selectedTitleLabel != null)
                {
                    selectedTitleLabel.Text = $"{GetEntityName(bridge.BridgeId, "Wireless Bridge")} · {GetRoomName(bridge.BridgeId)}";
                }
                if (bridgeChannelLabel != null)
                {
                    bridgeChannelLabel.Text = chText;
                }
                if (configSummaryLabel != null)
                {
                    configSummaryLabel.SetRichText(chText);
                }
            }
            else if (selectedKind == SourceKind.WirelessAp)
            {
                SetSelectedHeaderIcon(ResolveEntityPrefab(selectedEntityId, "xe_wireless_ap"));
                if (selectedTitleLabel != null)
                {
                    selectedTitleLabel.Text = $"{GetEntityName(selectedEntityId, "Wireless AP")} · {GetRoomName(selectedEntityId)}";
                }
                if (configSummaryLabel != null)
                {
                    configSummaryLabel.SetRichText(GetRoomName(selectedEntityId));
                }
            }
            else if (selectedKind == SourceKind.Virtual)
            {
                EnsureVanillaStyleSprites();
                SetSelectedHeaderIcon(null, cachedVirtualCrateSprite);
                int count = dir.VirtualContainerIds?.Length ?? 0;
                if (selectedTitleLabel != null)
                {
                    selectedTitleLabel.Text = $"{TextManager.Get("xe.ui.virtualcabs").Fallback("Auto-Mounted")} ({count})";
                }
                if (configSummaryLabel != null)
                {
                    configSummaryLabel.SetRichText($"{count}");
                }
            }
            else if (selectedTitleLabel != null)
            {
                SetSelectedHeaderIcon(null);
                selectedTitleLabel.Text = TextManager.Get("xe.bus.title").Fallback("Storage & Drives");
            }
        }

        private string BuildSelectedControlSignature(XeNetGridDirectorySync dir)
        {
            if (selectedKind == SourceKind.Drive && FindDriveEntry(dir, selectedEntityId, out var drive))
            {
                return $"D:{drive.DriveId}:{drive.Priority}:{(int)drive.AccessMode}:{drive.AllowTags ?? ""}|{drive.DenyTags ?? ""}";
            }
            if (selectedKind == SourceKind.Bus && FindBusEntry(dir, selectedEntityId, out var bus))
            {
                return $"B:{bus.BusId}:{bus.Rule.ToSignature()}";
            }
            if (selectedKind == SourceKind.WirelessBridge && FindBridgeEntry(dir, selectedEntityId, out var bridge))
            {
                return $"R:{bridge.BridgeId}:{bridge.Channel}";
            }
            if (selectedKind == SourceKind.WirelessAp)
            {
                return $"A:{selectedEntityId}";
            }
            if (selectedKind == SourceKind.Virtual)
            {
                return $"V:{dir.VirtualContainerIds?.Length ?? 0}";
            }
            return "NONE";
        }

        private void SyncEditorVisibility()
        {
            bool hasSelection = selectedKind != SourceKind.None;
            if (emptyPromptLabel != null) { emptyPromptLabel.Visible = !hasSelection; }
            if (activeConfigCol != null) { activeConfigCol.Visible = hasSelection; }

            if (driveConfigGroup != null) { driveConfigGroup.Visible = selectedKind == SourceKind.Drive; }
            if (busConfigGroup != null) { busConfigGroup.Visible = selectedKind == SourceKind.Bus; }
            if (bridgeConfigGroup != null) { bridgeConfigGroup.Visible = selectedKind == SourceKind.WirelessBridge; }

            bool canLocate = selectedKind == SourceKind.Drive || selectedKind == SourceKind.Bus ||
                             selectedKind == SourceKind.WirelessAp || selectedKind == SourceKind.WirelessBridge ||
                             selectedKind == SourceKind.Virtual;
            if (headerLocateBtn != null) { headerLocateBtn.Visible = canLocate; }
            if (headerAutoZoneBtn != null) { headerAutoZoneBtn.Visible = selectedKind == SourceKind.Bus; }
            if (headerUnlinkBtn != null) { headerUnlinkBtn.Visible = selectedKind == SourceKind.Bus; }

            SyncHeaderActionsLayout(canLocate);
            SyncConfigDrawerLayout();
            SyncBottomDetailsLayout();
        }

        private void ToggleConfigDrawer()
        {
            configDrawerExpanded = !configDrawerExpanded;
            SyncConfigDrawerLayout();
            lastDetailsSignature = string.Empty;
            RebuildDetailsPane(force: true);
        }

        private void SyncConfigDrawerLayout()
        {
            bool canEditRules = selectedKind == SourceKind.Drive ||
                                selectedKind == SourceKind.Bus ||
                                selectedKind == SourceKind.WirelessBridge;
            bool expanded = canEditRules && configDrawerExpanded;

            if (configDrawerToggleBtn != null)
            {
                configDrawerToggleBtn.Visible = canEditRules;
                configDrawerToggleBtn.IgnoreLayoutGroups = !canEditRules;
                configDrawerToggleBtn.Selected = expanded;
                configDrawerToggleBtn.ToolTip = expanded
                    ? TextManager.Get("xe.net.drawer.collapse").Fallback("Collapse Rules")
                    : TextManager.Get("xe.net.drawer.expand").Fallback("Expand Rules");
            }
            if (configDrawerToggleIcon != null)
            {
                configDrawerToggleIcon.Sprite = XeRuleIconHelper.GetUiIconSprite(expanded ? XeUiIcon.ChevronUp : XeUiIcon.ChevronDown);
                configDrawerToggleIcon.Color = expanded ? HeaderAccentColor : XeRuleIconHelper.VanillaFramedIconNormal;
            }
            if (configSummaryLabel != null)
            {
                configSummaryLabel.RectTransform.RelativeSize = new Vector2(canEditRules ? 0.91f : 1f, 1f);
            }
            bool isPickupExpanded = expanded && selectedKind == SourceKind.Bus && workingBus.Role == XeBusRole.PickupOut;
            if (configDrawerFrame != null)
            {
                configDrawerFrame.RectTransform.RelativeSize = new Vector2(1f, expanded ? (isPickupExpanded ? 0.56f : 0.49f) : 0.072f);
            }
            if (activeConfigCol != null)
            {
                activeConfigCol.RectTransform.RelativeSize = expanded ? new Vector2(0.97f, 0.93f) : new Vector2(0.96f, 0.80f);
            }
            if (configSummaryStrip != null)
            {
                configSummaryStrip.RectTransform.RelativeSize = new Vector2(1f, expanded ? 0.11f : 1f);
            }
            if (configEditorHost != null)
            {
                configEditorHost.RectTransform.RelativeSize = new Vector2(1f, 0.87f);
                configEditorHost.Visible = expanded;
                configEditorHost.IgnoreLayoutGroups = !expanded;
            }
            if (detailSectionFrame != null)
            {
                detailSectionFrame.RectTransform.RelativeSize = new Vector2(1f, expanded ? 0.294f : 0.832f);
            }
            if (detailsHeaderLabel != null)
            {
                detailsHeaderLabel.RectTransform.RelativeSize = new Vector2(1f, expanded ? 0.145f : 0.056f);
            }
            if (detailSectionBodyHost != null)
            {
                detailSectionBodyHost.RectTransform.RelativeSize = new Vector2(1f, expanded ? 0.835f : 0.926f);
            }

            XeUiChromeHelper.FlushLayout(rightColLayout, commitVisible: true);
            if (expanded)
            {
                lastDriveChipSig = string.Empty;
                lastBusChipSig = string.Empty;
                lastBusContextChipSig = string.Empty;
                lastBusKeepChipSig = string.Empty;
                if (selectedKind == SourceKind.Drive) { SyncDriveUiFromWorking(); }
                else if (selectedKind == SourceKind.Bus) { SyncBusUiFromWorking(); }
            }
        }

        private void SyncHeaderActionsLayout(bool canLocate)
        {
            bool isBus = selectedKind == SourceKind.Bus;
            if (headerLocateBtn != null)
            {
                headerLocateBtn.Visible = canLocate;
                headerLocateBtn.IgnoreLayoutGroups = !canLocate;
            }
            if (headerAutoZoneBtn != null)
            {
                headerAutoZoneBtn.Visible = isBus;
                headerAutoZoneBtn.IgnoreLayoutGroups = !isBus;
            }
            if (headerUnlinkBtn != null)
            {
                headerUnlinkBtn.Visible = isBus;
                headerUnlinkBtn.IgnoreLayoutGroups = !isBus;
            }
            hdrActionsLayout?.Recalculate();
        }

        private void SyncBottomDetailsLayout(bool force = false)
        {
            bool showMinimap = radarExpanded || selectedKind == SourceKind.Virtual || selectedKind == SourceKind.WirelessAp;
            bool layoutChanged = force || !lastShowMinimap.HasValue || lastShowMinimap.Value != showMinimap;
            lastShowMinimap = showMinimap;

            if (minimapWidget != null)
            {
                minimapWidget.Visible = showMinimap;
                if (showMinimap)
                {
                    UpdateMinimapBeacons();
                }
            }

            if (radarToggleBtn != null)
            {
                radarToggleBtn.Selected = radarExpanded;
            }
            if (radarToggleIcon != null)
            {
                radarToggleIcon.Color = radarExpanded ? XeRuleIconHelper.CyanActive : XeRuleIconHelper.VanillaFramedIconNormal;
            }

            if (layoutChanged && detailsListBox?.Parent is { } host)
            {
                host.RectTransform.RelativeSize = showMinimap
                    ? new Vector2(1f, 0.50f)
                    : Vector2.One;
                XeUiChromeHelper.FlushLayout(detailSectionFrame, commitVisible: true);
                if (force)
                {
                    lastDetailsSignature = string.Empty;
                    lastDetailsStructureSignature = string.Empty;
                    RebuildDetailsPane(force: true);
                }
            }
        }

        private void SyncDriveUiFromWorking()
        {
            suppressControlEvents = true;
            try
            {
                if (drivePriorityLabel != null)
                {
                    drivePriorityLabel.Text = FormatPriorityBadge(workingDrive.Priority);
                }

                XeUiChromeHelper.SetIconButtonState(driveLockersFirstBtn, driveLockersFirstIcon, workingDrive.Priority < 0 && workingDrive.AccessMode == XeAccessMode.ReadWrite, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaFramedIconNormal);
                XeUiChromeHelper.SetIconButtonState(driveBalancedBtn, driveBalancedIcon, workingDrive.Priority == 0 && workingDrive.AccessMode == XeAccessMode.ReadWrite, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaFramedIconNormal);
                XeUiChromeHelper.SetIconButtonState(driveDisksFirstBtn, driveDisksFirstIcon, workingDrive.Priority > 0 && workingDrive.AccessMode == XeAccessMode.ReadWrite, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaFramedIconNormal);

                XeUiChromeHelper.SetIconButtonState(driveRwBtn, driveRwIcon, workingDrive.AccessMode != XeAccessMode.ReadOnly, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaFramedIconNormal);
                XeUiChromeHelper.SetIconButtonState(driveRoBtn, driveRoIcon, workingDrive.AccessMode == XeAccessMode.ReadOnly, XeRuleIconHelper.GoldActive, XeRuleIconHelper.VanillaFramedIconNormal);

                if (driveAllowBox != null && !driveAllowBox.Selected)
                {
                    driveAllowBox.Text = workingDrive.AllowTags ?? string.Empty;
                }
                if (driveDenyBox != null && !driveDenyBox.Selected)
                {
                    driveDenyBox.Text = workingDrive.DenyTags ?? string.Empty;
                }

                UpdateChipHighlights(driveChips, workingDrive.AllowTags, workingDrive.DenyTags);
                RebuildFilterChipStrip(driveChipStrip, driveDropHintLabel, workingDrive.AllowTags, workingDrive.DenyTags, isBus: false, ref lastDriveChipSig);
                if (configSummaryLabel != null)
                {
                    configSummaryLabel.SetRichText(BuildDriveSummaryText(workingDrive));
                }
            }
            finally
            {
                suppressControlEvents = false;
            }
        }

        private void SyncBusUiFromWorking()
        {
            suppressControlEvents = true;
            try
            {
                XeUiChromeHelper.SetIconButtonState(busRoleStorageBtn, busRoleStorageIcon, workingBus.Role == XeBusRole.Storage, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaFramedIconNormal);
                XeUiChromeHelper.SetIconButtonState(busRoleBufferBtn, busRoleBufferIcon, workingBus.Role == XeBusRole.BufferIn, XeRuleIconHelper.AllowColor, XeRuleIconHelper.VanillaFramedIconNormal);
                XeUiChromeHelper.SetIconButtonState(busRolePickupBtn, busRolePickupIcon, workingBus.Role == XeBusRole.PickupOut, XeRuleIconHelper.QuotaColor, XeRuleIconHelper.VanillaFramedIconNormal);

                if (busPriorityLabel != null)
                {
                    busPriorityLabel.Text = FormatPriorityBadge(workingBus.Priority);
                }

                XeUiChromeHelper.SetIconButtonState(busRwBtn, busRwIcon, workingBus.AccessMode == XeAccessMode.ReadWrite, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaFramedIconNormal);
                XeUiChromeHelper.SetIconButtonState(busRoBtn, busRoIcon, workingBus.AccessMode == XeAccessMode.ReadOnly, XeRuleIconHelper.GoldActive, XeRuleIconHelper.VanillaFramedIconNormal);
                XeUiChromeHelper.SetIconButtonState(busWoBtn, busWoIcon, workingBus.AccessMode == XeAccessMode.WriteOnly, XeRuleIconHelper.AllowColor, XeRuleIconHelper.VanillaFramedIconNormal);
                if (busAutoReclaimTick != null) { busAutoReclaimTick.Selected = workingBus.AutoReclaimExcess; }
                if (busReclaimUnlistedTick != null) { busReclaimUnlistedTick.Selected = workingBus.ReclaimUnlisted; }
                if (busCellsOnlyTick != null) { busCellsOnlyTick.Selected = workingBus.RestockFromCellsOnly; }
                if (busAutoCraftTick != null) { busAutoCraftTick.Selected = workingBus.AutoCraftMissing; }

                bool isPickup = workingBus.Role == XeBusRole.PickupOut;
                if (busPickupFlagsRow != null)
                {
                    busPickupFlagsRow.Visible = isPickup;
                    busPickupFlagsRow.IgnoreLayoutGroups = !isPickup;
                }
                if (busAutoReclaimTick != null)
                {
                    busAutoReclaimTick.Enabled = isPickup;
                    busAutoReclaimTick.Visible = isPickup;
                    busAutoReclaimTick.IgnoreLayoutGroups = !isPickup;
                }
                if (busReclaimUnlistedTick != null)
                {
                    busReclaimUnlistedTick.Enabled = isPickup;
                    busReclaimUnlistedTick.Visible = isPickup;
                    busReclaimUnlistedTick.IgnoreLayoutGroups = !isPickup;
                }
                if (busCellsOnlyTick != null) { busCellsOnlyTick.Enabled = isPickup; }
                if (busPickupRow != null)
                {
                    busPickupRow.Visible = isPickup;
                    busPickupRow.IgnoreLayoutGroups = !isPickup;
                }
                if (busNonPickupHintRow != null)
                {
                    busNonPickupHintRow.Visible = !isPickup;
                    busNonPickupHintRow.IgnoreLayoutGroups = isPickup;
                }

                if (busAllowBox != null && !busAllowBox.Selected)
                {
                    busAllowBox.Text = workingBus.AllowTags ?? string.Empty;
                }
                if (busDenyBox != null && !busDenyBox.Selected)
                {
                    busDenyBox.Text = workingBus.DenyTags ?? string.Empty;
                }
                if (busStockQuotaBox != null && !busStockQuotaBox.Selected)
                {
                    busStockQuotaBox.Text = workingBus.StockQuota ?? string.Empty;
                }
                if (busKeepListBox != null && !busKeepListBox.Selected)
                {
                    busKeepListBox.Text = workingBus.KeepList ?? string.Empty;
                }
                if (busInvertKeepTick != null)
                {
                    busInvertKeepTick.Selected = workingBus.InvertKeepList;
                }

                UpdateChipHighlights(busChips, workingBus.AllowTags, workingBus.DenyTags);
                RebuildFilterChipStrip(busChipStrip, busDropHintLabel, workingBus.AllowTags, workingBus.DenyTags, isBus: true, ref lastBusChipSig);
                RebuildQuotaChipStrip(busContextChipStrip, busQuotaHintLabel, workingBus.StockQuota, ref lastBusContextChipSig);
                RebuildKeepChipStrip(busKeepChipStrip, busKeepHintLabel, workingBus.KeepList, ref lastBusKeepChipSig);
                if (configSummaryLabel != null)
                {
                    configSummaryLabel.SetRichText(BuildBusSummaryText(workingBus));
                }
            }
            finally
            {
                suppressControlEvents = false;
            }
        }

        private static void UpdateChipHighlights(List<ChipControl> chips, string? allowRaw, string? denyRaw)
        {
            var allowSet = new HashSet<string>(XeTagFilter.ParseTokens(allowRaw), StringComparer.OrdinalIgnoreCase);
            var denySet = new HashSet<string>(XeTagFilter.ParseTokens(denyRaw), StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < chips.Count; i++)
            {
                var chip = chips[i];
                bool inAllow = allowSet.Contains(chip.Def.Tag);
                bool inDeny = denySet.Contains(chip.Def.Tag);
                int state = inDeny ? 2 : (inAllow ? 1 : 0);

                chip.Button.ToolTip = XeRuleIconHelper.FormatCategoryTooltip(chip.Def, state);
                if (state == 1)
                {
                    chip.Frame.OutlineColor = ChipAllowColor;
                    chip.Frame.Color = new Color(36, 82, 54, 210);
                    chip.Icon.Color = Color.White;
                }
                else if (state == 2)
                {
                    chip.Frame.OutlineColor = ChipDenyColor;
                    chip.Frame.Color = new Color(88, 38, 32, 210);
                    chip.Icon.Color = new Color(255, 190, 175);
                }
                else
                {
                    chip.Frame.OutlineColor = new Color(80, 95, 100, 90);
                    chip.Frame.Color = new Color(22, 28, 30, 160);
                    chip.Icon.Color = XeRuleIconHelper.NeutralDim;
                }
            }
        }

        private void RebuildFilterChipStrip(GUIListBox? strip, GUITextBlock? hintLabel, string? allowRaw, string? denyRaw, bool isBus, ref string lastSig)
        {
            if (strip == null) { return; }
            string sig = $"{isBus}|{allowRaw ?? ""}|{denyRaw ?? ""}";
            if (string.Equals(sig, lastSig, StringComparison.Ordinal)) { return; }
            lastSig = sig;

            strip.ClearChildren();
            var allowTokens = XeTagFilter.ParseTokens(allowRaw);
            var denyTokens = XeTagFilter.ParseTokens(denyRaw);
            bool empty = allowTokens.Length == 0 && denyTokens.Length == 0;
            if (hintLabel != null) { hintLabel.Visible = empty; }
            if (empty) { return; }

            strip.UpdateDimensions();
            int size = XeRuleChipStrip.ComputeChipSize(strip, minPx: 32, maxPx: 44, verticalInsetPx: 6);
            for (int i = 0; i < allowTokens.Length; i++)
            {
                AddFilterChip(strip, size, allowTokens[i], isDeny: false, isBus);
            }
            for (int i = 0; i < denyTokens.Length; i++)
            {
                AddFilterChip(strip, size, denyTokens[i], isDeny: true, isBus);
            }
            XeUiChromeHelper.FlushListBox(strip, 0f);
        }

        private void AddFilterChip(GUIListBox strip, int size, string token, bool isDeny, bool isBus)
        {
            XeRuleChipStrip.AddFilterChip(
                strip,
                size,
                token,
                isDeny,
                isDeny ? ChipDenyColor : ChipAllowColor,
                onPrimaryClick: isExactPrefab =>
                {
                    if (PlayerInput.IsShiftDown())
                    {
                        RemoveFilterToken(token, isBus, isDeny);
                    }
                    else if (PlayerInput.IsCtrlDown())
                    {
                        if (isExactPrefab)
                        {
                            OpenTagSwapPopover(token, isBus, isDeny, PlayerInput.MousePosition);
                        }
                        else
                        {
                            RemoveFilterToken(token, isBus, isDeny);
                        }
                    }
                    else
                    {
                        FlipFilterToken(token, isBus, isDeny);
                    }
                });
        }

        private void RebuildQuotaChipStrip(GUIListBox? strip, GUITextBlock? hintLabel, string? quotaRaw, ref string lastSig)
        {
            if (strip == null) { return; }
            string sig = quotaRaw ?? string.Empty;
            if (string.Equals(sig, lastSig, StringComparison.Ordinal)) { return; }
            lastSig = sig;

            strip.ClearChildren();
            var parsed = XeTagFilter.ParseStockQuota(quotaRaw);
            bool empty = parsed.Length == 0;
            if (hintLabel != null) { hintLabel.Visible = empty; }
            if (empty) { return; }

            strip.UpdateDimensions();
            int size = XeRuleChipStrip.ComputeChipSize(strip, minPx: 32, maxPx: 44, verticalInsetPx: 6);
            for (int i = 0; i < parsed.Length; i++)
            {
                string id = parsed[i].Identifier.Value;
                int count = parsed[i].TargetCount;
                AddCountChip(strip, size, id, count, isQuota: true);
            }
            XeUiChromeHelper.FlushListBox(strip, 0f);
        }

        private void RebuildKeepChipStrip(GUIListBox? strip, GUITextBlock? hintLabel, string? keepRaw, ref string lastSig)
        {
            if (strip == null) { return; }
            string sig = keepRaw ?? string.Empty;
            if (string.Equals(sig, lastSig, StringComparison.Ordinal)) { return; }
            lastSig = sig;

            strip.ClearChildren();
            var parsed = XeTagFilter.ParseKeepList(keepRaw);
            bool empty = parsed.Length == 0;
            if (hintLabel != null) { hintLabel.Visible = empty; }
            if (empty) { return; }

            strip.UpdateDimensions();
            int size = XeRuleChipStrip.ComputeChipSize(strip, minPx: 32, maxPx: 44, verticalInsetPx: 6);
            for (int i = 0; i < parsed.Length; i++)
            {
                string token = parsed[i].Token;
                int maxCount = parsed[i].MaxCount;
                AddCountChip(strip, size, token, maxCount, isQuota: false);
            }
            XeUiChromeHelper.FlushListBox(strip, 0f);
        }

        private void AddCountChip(GUIListBox strip, int size, string token, int count, bool isQuota)
        {
            XeRuleChipStrip.AddCountChip(
                strip,
                size,
                token,
                count,
                isQuota,
                onPrimaryClick: () =>
                {
                    if (PlayerInput.IsShiftDown())
                    {
                        AdjustContextCount(token, 0, isQuota, remove: true);
                    }
                    else if (PlayerInput.IsCtrlDown())
                    {
                        AdjustContextCount(token, -1, isQuota, remove: false);
                    }
                    else
                    {
                        AdjustContextCount(token, 1, isQuota, remove: false);
                    }
                });
        }

        private void AdjustContextCount(string token, int delta, bool isQuota, bool remove)
        {
            if (selectedKind != SourceKind.Bus || selectedEntityId == 0) { return; }
            if (isQuota)
            {
                int cur = 0;
                var parsed = XeTagFilter.ParseStockQuota(workingBus.StockQuota);
                for (int i = 0; i < parsed.Length; i++)
                {
                    if (string.Equals(parsed[i].Identifier.Value, token, StringComparison.OrdinalIgnoreCase)) { cur = parsed[i].TargetCount; break; }
                }
                int next = remove ? 0 : Math.Max(0, cur + delta);
                workingBus.StockQuota = XeTagFilter.SetQuotaCount(workingBus.StockQuota, token, next);
            }
            else
            {
                int cur = 1;
                var parsed = XeTagFilter.ParseKeepList(workingBus.KeepList);
                for (int i = 0; i < parsed.Length; i++)
                {
                    if (string.Equals(parsed[i].Token, token, StringComparison.OrdinalIgnoreCase)) { cur = parsed[i].MaxCount; break; }
                }
                int next = remove ? 0 : (cur == int.MaxValue ? (delta < 0 ? 1 : int.MaxValue) : Math.Max(0, cur + delta));
                workingBus.KeepList = XeTagFilter.SetKeepRuleCount(workingBus.KeepList, token, next);
            }
            CommitBusConfig();
        }

        private void ToggleQuickCategoryTag(string tag, bool isBus)
        {
            if (string.IsNullOrWhiteSpace(tag)) { return; }
            if (isBus)
            {
                XeTagFilter.CycleTokenThreeState(workingBus.AllowTags, workingBus.DenyTags, tag, out string newAllow, out string newDeny);
                workingBus.AllowTags = newAllow;
                workingBus.DenyTags = newDeny;
                CommitBusConfig();
            }
            else
            {
                XeTagFilter.CycleTokenThreeState(workingDrive.AllowTags, workingDrive.DenyTags, tag, out string newAllow, out string newDeny);
                workingDrive.AllowTags = newAllow;
                workingDrive.DenyTags = newDeny;
                CommitDriveConfig();
            }
        }

        private void FlipFilterToken(string token, bool isBus, bool currentlyDeny)
        {
            var allowList = new List<string>(XeTagFilter.ParseTokens(isBus ? workingBus.AllowTags : workingDrive.AllowTags));
            var denyList = new List<string>(XeTagFilter.ParseTokens(isBus ? workingBus.DenyTags : workingDrive.DenyTags));
            ApplyTagToggle(token, addToDeny: !currentlyDeny, allowList, denyList);
            if (isBus)
            {
                workingBus.AllowTags = string.Join(", ", allowList);
                workingBus.DenyTags = string.Join(", ", denyList);
                CommitBusConfig();
            }
            else
            {
                workingDrive.AllowTags = string.Join(", ", allowList);
                workingDrive.DenyTags = string.Join(", ", denyList);
                CommitDriveConfig();
            }
        }

        private void RemoveFilterToken(string token, bool isBus, bool fromDeny)
        {
            var list = new List<string>(XeTagFilter.ParseTokens(isBus ? (fromDeny ? workingBus.DenyTags : workingBus.AllowTags) : (fromDeny ? workingDrive.DenyTags : workingDrive.AllowTags)));
            int idx = FindTokenIndex(list, token);
            if (idx >= 0) { list.RemoveAt(idx); }
            string updated = string.Join(", ", list);
            if (isBus)
            {
                if (fromDeny) { workingBus.DenyTags = updated; } else { workingBus.AllowTags = updated; }
                CommitBusConfig();
            }
            else
            {
                if (fromDeny) { workingDrive.DenyTags = updated; } else { workingDrive.AllowTags = updated; }
                CommitDriveConfig();
            }
        }

        private void ReplaceFilterToken(string oldToken, string newToken, bool isBus, bool inDeny)
        {
            var list = new List<string>(XeTagFilter.ParseTokens(isBus ? (inDeny ? workingBus.DenyTags : workingBus.AllowTags) : (inDeny ? workingDrive.DenyTags : workingDrive.AllowTags)));
            int idx = FindTokenIndex(list, oldToken);
            if (idx >= 0) { list.RemoveAt(idx); }
            if (FindTokenIndex(list, newToken) < 0) { list.Add(newToken); }
            string updated = string.Join(", ", list);
            if (isBus)
            {
                if (inDeny) { workingBus.DenyTags = updated; } else { workingBus.AllowTags = updated; }
                CommitBusConfig();
            }
            else
            {
                if (inDeny) { workingDrive.DenyTags = updated; } else { workingDrive.AllowTags = updated; }
                CommitDriveConfig();
            }
        }

        private static void ApplyTagToggle(string tag, bool addToDeny, List<string> allowList, List<string> denyList)
        {
            var target = addToDeny ? denyList : allowList;
            var opposite = addToDeny ? allowList : denyList;

            int idx = FindTokenIndex(target, tag);
            if (idx >= 0)
            {
                target.RemoveAt(idx);
                return;
            }

            int oppIdx = FindTokenIndex(opposite, tag);
            if (oppIdx >= 0)
            {
                opposite.RemoveAt(oppIdx);
            }
            target.Add(tag);
        }

        private static int FindTokenIndex(List<string> tokens, string tag)
        {
            for (int i = 0; i < tokens.Count; i++)
            {
                if (string.Equals(tokens[i], tag, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
            return -1;
        }

        private void OnItemDroppedToTagPicker(Identifier itemId)
        {
            if (itemId.IsEmpty || !ItemPrefab.Prefabs.TryGet(itemId, out var prefab) || prefab == null)
            {
                return;
            }

            // Default to exact item ID match (user can Ctrl+Click chip anytime to swap to a broad tag)
            string exactId = prefab.Identifier.Value;
            if (selectedKind == SourceKind.Drive && selectedEntityId != 0)
            {
                var allowList = new List<string>(XeTagFilter.ParseTokens(workingDrive.AllowTags));
                var denyList = new List<string>(XeTagFilter.ParseTokens(workingDrive.DenyTags));
                int denyIdx = FindTokenIndex(denyList, exactId);
                if (denyIdx >= 0) { denyList.RemoveAt(denyIdx); }
                if (FindTokenIndex(allowList, exactId) < 0) { allowList.Add(exactId); }
                workingDrive.AllowTags = string.Join(", ", allowList);
                workingDrive.DenyTags = string.Join(", ", denyList);
                CommitDriveConfig();
            }
            else if (selectedKind == SourceKind.Bus && selectedEntityId != 0)
            {
                var allowList = new List<string>(XeTagFilter.ParseTokens(workingBus.AllowTags));
                var denyList = new List<string>(XeTagFilter.ParseTokens(workingBus.DenyTags));
                int denyIdx = FindTokenIndex(denyList, exactId);
                if (denyIdx >= 0) { denyList.RemoveAt(denyIdx); }
                if (FindTokenIndex(allowList, exactId) < 0) { allowList.Add(exactId); }
                workingBus.AllowTags = string.Join(", ", allowList);
                workingBus.DenyTags = string.Join(", ", denyList);
                CommitBusConfig();
            }
        }

        private void OnItemDroppedToContextStrip(Identifier itemId)
        {
            if (selectedKind != SourceKind.Bus || selectedEntityId == 0 || itemId.IsEmpty) { return; }
            string exactId = itemId.Value;
            if (workingBus.Role == XeBusRole.PickupOut)
            {
                int cur = 0;
                var parsed = XeTagFilter.ParseStockQuota(workingBus.StockQuota);
                for (int i = 0; i < parsed.Length; i++)
                {
                    if (string.Equals(parsed[i].Identifier.Value, exactId, StringComparison.OrdinalIgnoreCase)) { cur = parsed[i].TargetCount; break; }
                }
                workingBus.StockQuota = XeTagFilter.SetQuotaCount(workingBus.StockQuota, exactId, cur + 1);
            }
            else
            {
                int cur = 0;
                var parsed = XeTagFilter.ParseKeepList(workingBus.KeepList);
                for (int i = 0; i < parsed.Length; i++)
                {
                    if (string.Equals(parsed[i].Token, exactId, StringComparison.OrdinalIgnoreCase)) { cur = parsed[i].MaxCount == int.MaxValue ? 1 : parsed[i].MaxCount; break; }
                }
                workingBus.KeepList = XeTagFilter.SetKeepRuleCount(workingBus.KeepList, exactId, cur + 1);
            }
            CommitBusConfig();
        }

        private void AdjustDrivePriority(int delta)
        {
            workingDrive.Priority = Math.Clamp(workingDrive.Priority + delta, -99, 99);
            CommitDriveConfig();
        }

        private void AdjustBusPriority(int delta)
        {
            workingBus.Priority = Math.Clamp(workingBus.Priority + delta, -99, 99);
            CommitBusConfig();
        }

        private void SetBusRole(XeBusRole role)
        {
            workingBus.Role = role;
            CommitBusConfig();
            if (configDrawerExpanded)
            {
                lastDetailsSignature = string.Empty;
                RebuildDetailsPane(force: true);
            }
        }

        private void SetBusAccess(XeAccessMode mode)
        {
            workingBus.AccessMode = mode;
            CommitBusConfig();
        }

        private void AdjustBridgeChannel(int delta)
        {
            if (selectedKind != SourceKind.WirelessBridge || selectedEntityId == 0) { return; }
            workingBridgeChannel = Math.Clamp(workingBridgeChannel + delta, 1, 99);
            if (bridgeChannelLabel != null) { bridgeChannelLabel.Text = FormatChannel(workingBridgeChannel); }
            XeCommandBus.RequestUpdateWirelessBridgeConfig(selectedEntityId, workingBridgeChannel, Character.Controlled, terminalId);
        }

        private void CommitDriveConfig()
        {
            if (selectedKind != SourceKind.Drive || selectedEntityId == 0) { return; }
            SyncDriveUiFromWorking();
            committedDrive = workingDrive.Clone();
            XeCommandBus.RequestUpdateDriveConfig(selectedEntityId, committedDrive, Character.Controlled, terminalId);
            RebuildLeftList(force: false);
        }

        private void CommitBusConfig()
        {
            if (selectedKind != SourceKind.Bus || selectedEntityId == 0) { return; }
            SyncBusUiFromWorking();
            committedBus = workingBus.Clone();
            XeCommandBus.RequestUpdateBusConfig(selectedEntityId, committedBus, Character.Controlled, terminalId);
            RebuildLeftList(force: false);
        }

        private void CopyQuotaFromSelectedBus()
        {
            if (selectedKind != SourceKind.Bus || selectedEntityId == 0 || !currentDirectory.HasValue) { return; }
            if (!FindBusEntry(currentDirectory.Value, selectedEntityId, out var bus)) { return; }
            ushort[] ids = bus.LinkedContainerIds != null && bus.LinkedContainerIds.Length > 0
                ? bus.LinkedContainerIds
                : new[] { bus.BusId };
            string quota = XeTagFilter.BuildQuotaFromContainers(ids);
            workingBus.StockQuota = quota;
            if (busStockQuotaBox != null)
            {
                suppressControlEvents = true;
                busStockQuotaBox.Text = quota;
                suppressControlEvents = false;
            }
            CommitBusConfig();
        }

        private void UnlinkSelectedBus()
        {
            if (selectedKind != SourceKind.Bus || selectedEntityId == 0) { return; }
            ushort hostId = 0;
            var hosts = XeServices.Network?.GetBusesForContainer(selectedEntityId);
            if (hosts != null && hosts.Count > 0) { hostId = hosts[0]; }
            if (hostId == 0 && currentDirectory.HasValue && currentDirectory.Value.Controllers != null && currentDirectory.Value.Controllers.Length > 0)
            {
                hostId = currentDirectory.Value.Controllers[0].ControllerId;
            }
            if (hostId == 0) { return; }

            XeCommandBus.RequestUnlinkBus(hostId, selectedEntityId, Character.Controlled);
            selectedKind = SourceKind.None;
            selectedEntityId = 0;
            lastAppliedControlSignature = string.Empty;
            SyncEditorVisibility();
            RebuildDetailsPane(force: true);
        }

        private void LocateSelectedEntity()
        {
            if (selectedKind == SourceKind.Virtual && currentDirectory.HasValue)
            {
                var ids = currentDirectory.Value.VirtualContainerIds;
                if (ids != null && ids.Length > 0)
                {
                    int take = Math.Min(ids.Length, 16);
                    var subset = new ushort[take];
                    Array.Copy(ids, subset, take);
                    XeCabinetLocatorOverlay.Highlight(subset, TextManager.Get("xe.ui.virtualcabs").Fallback("Auto-Mounted").Value);
                    XeCabinetLocatorOverlay.CloseActiveTerminalForLocate(terminalId);
                }
                return;
            }

            if (selectedEntityId != 0)
            {
                LocateEntityById(selectedEntityId);
            }
        }

        private void LocateEntityById(ushort entityId)
        {
            if (entityId == 0) { return; }
            string label = $"{GetEntityName(entityId, "Device")} ({GetRoomName(entityId)})";
            XeCabinetLocatorOverlay.Highlight(new[] { entityId }, label);
            XeCabinetLocatorOverlay.CloseActiveTerminalForLocate(terminalId);
            TerminalViewModel.Instance.SetFeedback(terminalId, XeCommandResult.Ok(1, "xe.msg.located"));
        }

        private void RebuildDetailsPane(bool force)
        {
            if (detailsListBox == null || !currentDirectory.HasValue) { return; }
            var dir = currentDirectory.Value;

            if (selectedKind == SourceKind.Drive && FindDriveEntry(dir, selectedEntityId, out var drive))
            {
                RebuildDriveDetails(drive, force);
            }
            else if (selectedKind == SourceKind.Bus && FindBusEntry(dir, selectedEntityId, out var bus))
            {
                RebuildBusDetails(bus, force);
            }
            else if (selectedKind == SourceKind.Virtual)
            {
                RebuildVirtualDetails(dir, force);
            }
            else
            {
                if (!force && lastDetailsSignature == "NONE") { return; }
                lastDetailsSignature = "NONE";
                lastDetailsStructureSignature = string.Empty;
                driveCellRowCache.Clear();
                busItemRowCache.Clear();
                if (detailsHeaderLabel != null)
                {
                    detailsHeaderLabel.Text = TextManager.Get("xe.ui.networkhint").Fallback("Real-Time Storage Details");
                }
                detailsListBox.ClearChildren();
            }
        }

        private void RebuildDriveDetails(XeNetDriveDirectoryEntry drive, bool force)
        {
            var cells = drive.Cells ?? Array.Empty<XeNetCellSummary>();
            var driveItem = Entity.FindEntityByID(drive.DriveId) as Item;
            var driveInv = driveItem != null && !driveItem.Removed ? driveItem.GetComponent<ItemContainer>()?.Inventory : null;
            int totalSlots = driveInv?.Capacity ?? 10;
            int width = Math.Max(220, detailsListBox!.Content.Rect.Width - 10);

            var summaryLookup = new Dictionary<ushort, XeNetCellSummary>();
            for (int i = 0; i < cells.Length; i++)
            {
                if (cells[i].CellId != 0) { summaryLookup[cells[i].CellId] = cells[i]; }
            }

            var rowModels = new List<(bool IsEnergy, int SlotNum, ushort CellId, string Name, ItemPrefab? Prefab, XeNetCellSummary Summary, float ChargeRatio, float StoredWMin, float CapWMin)>();
            int emptySlots = 0;

            var sigSb = new StringBuilder(128);
            var structSb = new StringBuilder(128);
            structSb.Append("DRV:").Append(drive.DriveId).Append(':').Append(totalSlots).Append(':').Append(width).Append('|');
            sigSb.Append("DRV:").Append(drive.DriveId).Append(':').Append(totalSlots).Append('|');

            if (driveInv != null)
            {
                for (int s = 0; s < driveInv.Capacity; s++)
                {
                    var item = driveInv.GetItemAt(s);
                    if (item == null || item.Removed)
                    {
                        emptySlots++;
                        sigSb.Append("E;");
                        structSb.Append("E;");
                        continue;
                    }
                    if (item.GetComponent<XeEnergyCellComponent>() is { } eCell)
                    {
                        sigSb.Append("P").Append(item.ID).Append(':').Append((int)MathF.Round(eCell.ChargeRatio * 100f)).Append(';');
                        structSb.Append("P").Append(item.ID).Append(';');
                        rowModels.Add((true, s + 1, item.ID, item.Name, item.Prefab, default, eCell.ChargeRatio, eCell.StoredWMin, eCell.CapacityWMin));
                    }
                    else if (summaryLookup.TryGetValue(item.ID, out var sum))
                    {
                        sigSb.Append("S").Append(sum.CellId).Append(':').Append(sum.UsedBytes).Append('/').Append(sum.MaxBytes).Append(':').Append(sum.StoredItemCount).Append(';');
                        structSb.Append("S").Append(sum.CellId).Append(';');
                        rowModels.Add((false, s + 1, item.ID, item.Name, item.Prefab, sum, 0f, 0f, 0f));
                    }
                    else if (item.GetComponent<XeStorageCellComponent>() is { } sCell)
                    {
                        var fallbackSum = new XeNetCellSummary
                        {
                            CellId = item.ID,
                            PrefabId = item.Prefab.Identifier,
                            UsedBytes = sCell.UsedBytes,
                            MaxBytes = sCell.MaxBytes,
                            UsedTypes = sCell.UsedTypes,
                            MaxTypes = sCell.MaxTypes,
                            StoredItemCount = sCell.StoredItemCount
                        };
                        sigSb.Append("S").Append(fallbackSum.CellId).Append(':').Append(fallbackSum.UsedBytes).Append('/').Append(fallbackSum.MaxBytes).Append(':').Append(fallbackSum.StoredItemCount).Append(';');
                        structSb.Append("S").Append(fallbackSum.CellId).Append(';');
                        rowModels.Add((false, s + 1, item.ID, item.Name, item.Prefab, fallbackSum, 0f, 0f, 0f));
                    }
                    else
                    {
                        sigSb.Append("U").Append(item.ID).Append(';');
                        structSb.Append("U").Append(item.ID).Append(';');
                    }
                }
            }
            else
            {
                for (int i = 0; i < cells.Length; i++)
                {
                    var sum = cells[i];
                    ItemPrefab? cellPrefab = !sum.PrefabId.IsEmpty && ItemPrefab.Prefabs.TryGet(sum.PrefabId, out var prefab)
                        ? prefab
                        : null;
                    string name = cellPrefab != null ? cellPrefab.Name.Value : sum.PrefabId.Value;
                    if (sum.MaxBytes <= 0 && IsEnergyCellSummary(sum))
                    {
                        float ratio;
                        float storedWMin;
                        float capWMin;
                        string displayName = name;
                        ItemPrefab? displayPrefab = cellPrefab;
                        if (Entity.FindEntityByID(sum.CellId) is Item eItem && !eItem.Removed && eItem.GetComponent<XeEnergyCellComponent>() is { } eCell)
                        {
                            displayName = eItem.Name;
                            displayPrefab = eItem.Prefab;
                            ratio = eCell.ChargeRatio;
                            storedWMin = eCell.StoredWMin;
                            capWMin = eCell.CapacityWMin;
                        }
                        else
                        {
                            capWMin = ResolveEnergyCellCapacityWMin(sum.PrefabId);
                            var poolSnap = XeEnergyPoolService.GetSnapshot(GetTerminalSubmarineId());
                            ratio = poolSnap.CapacityWMin > 0.01f ? Math.Clamp(poolSnap.ChargeRatio, 0f, 1f) : 0f;
                            storedWMin = capWMin * ratio;
                        }
                        sigSb.Append("P").Append(sum.CellId).Append(':').Append((int)MathF.Round(ratio * 100f)).Append(';');
                        structSb.Append("P").Append(sum.CellId).Append(';');
                        rowModels.Add((true, i + 1, sum.CellId, displayName, displayPrefab, sum, ratio, storedWMin, capWMin));
                    }
                    else
                    {
                        sigSb.Append("C").Append(sum.CellId).Append(':').Append(sum.UsedBytes).Append('/').Append(sum.MaxBytes).Append(':').Append(sum.StoredItemCount).Append(';');
                        structSb.Append("C").Append(sum.CellId).Append(';');
                        rowModels.Add((false, i + 1, sum.CellId, name, cellPrefab, sum, 0f, 0f, 0f));
                    }
                }
                emptySlots = Math.Max(0, totalSlots - cells.Length);
            }

            string sig = sigSb.ToString();
            if (!force && string.Equals(sig, lastDetailsSignature, StringComparison.Ordinal)) { return; }
            lastDetailsSignature = sig;

            GetDriveSlotUsage(drive, out int occupiedCount, out _);
            if (detailsHeaderLabel != null)
            {
                detailsHeaderLabel.Text = TextManager.GetWithVariables(
                    "xe.net.drivecells.header",
                    ("%1", occupiedCount.ToString(CultureInfo.InvariantCulture)),
                    ("%2", totalSlots.ToString(CultureInfo.InvariantCulture)))
                    .Fallback($"Inserted Cell Utilization ({occupiedCount} / {totalSlots} slots)");
            }

            string targetKey = $"DRV:{drive.DriveId}";
            bool sameTarget = string.Equals(targetKey, lastDetailsTargetKey, StringComparison.Ordinal);
            lastDetailsTargetKey = targetKey;

            string structSig = structSb.Append("|O").Append(occupiedCount).Append("|E").Append(emptySlots).ToString();
            if (!force &&
                sameTarget &&
                string.Equals(structSig, lastDetailsStructureSignature, StringComparison.Ordinal) &&
                driveCellRowCache.Count == rowModels.Count)
            {
                string typeTag = TextManager.Get("xe.ui.types").Fallback("Types").Value;
                for (int i = 0; i < rowModels.Count; i++)
                {
                    var rm = rowModels[i];
                    var rowRef = driveCellRowCache[i];
                    if (rm.IsEnergy)
                    {
                        Color barColor = rm.ChargeRatio > 0.25f ? GUIStyle.Green : GUIStyle.Orange;
                        rowRef.Bar.BarSize = Math.Clamp(rm.ChargeRatio, 0f, 1f);
                        rowRef.Bar.Color = barColor;
                        int pct = (int)MathF.Round(rm.ChargeRatio * 100f);
                        rowRef.BarLabel.Text = $"{rm.StoredWMin * 0.06f:0.#} / {rm.CapWMin * 0.06f:0.#} kJ ({pct}%)";
                    }
                    else
                    {
                        var sum = rm.Summary;
                        if (rowRef.MetaLabel != null)
                        {
                            rowRef.MetaLabel.Text = $"{typeTag} {sum.UsedTypes}/{sum.MaxTypes}, ×{sum.StoredItemCount}";
                        }
                        float ratio = sum.MaxBytes > 0 ? Math.Clamp((float)sum.UsedBytes / sum.MaxBytes, 0f, 1f) : 0f;
                        rowRef.Bar.BarSize = ratio;
                        rowRef.Bar.Color = GetUtilizationColor(ratio);
                        int pct = (int)MathF.Round(ratio * 100f);
                        rowRef.BarLabel.Text = $"{sum.UsedBytes:N0} / {sum.MaxBytes:N0} B ({pct}%)";
                    }
                }
                return;
            }

            float prevScroll = sameTarget ? detailsListBox!.BarScroll : 0f;
            lastDetailsStructureSignature = structSig;
            detailsListBox!.ClearChildren();
            driveCellRowCache.Clear();
            busItemRowCache.Clear();

            for (int i = 0; i < rowModels.Count; i++)
            {
                var rm = rowModels[i];
                if (rm.IsEnergy)
                {
                    AddEnergyCellGaugeRow(rm.SlotNum, rm.Name, rm.Prefab, rm.ChargeRatio, rm.StoredWMin, rm.CapWMin, width);
                }
                else
                {
                    AddStorageCellGaugeRow(rm.SlotNum, rm.Name, rm.Prefab, rm.Summary, width);
                }
            }

            if (occupiedCount == 0)
            {
                new GUITextBlock(
                    new RectTransform(new Point(width, 32), detailsListBox.Content.RectTransform, isFixedSize: true),
                    TextManager.Get("xe.net.drivecells.empty").Fallback("No ME storage cells inserted in this drive"),
                    DimHintColor,
                    GUIStyle.SmallFont,
                    Alignment.CenterLeft)
                {
                    CanBeFocused = false
                };
            }

            if (emptySlots > 0)
            {
                int firstEmpty = Math.Max(1, totalSlots - emptySlots + 1);
                string rangeText = emptySlots == 1 ? $"{firstEmpty}" : $"{firstEmpty}–{totalSlots} (×{emptySlots})";
                new GUITextBlock(
                    new RectTransform(new Point(width, 26), detailsListBox.Content.RectTransform, isFixedSize: true),
                    TextManager.GetWithVariable("xe.net.cell.emptyname", "%1", rangeText)
                        .Fallback($"Empty Cell Slot(s): {emptySlots}"),
                    DimHintColor,
                    GUIStyle.SmallFont,
                    Alignment.CenterLeft)
                {
                    CanBeFocused = false
                };
            }

            XeUiChromeHelper.FlushListBox(detailsListBox, prevScroll);
        }

        private void AddStorageCellGaugeRow(int slotNum, string cellName, ItemPrefab? prefab, XeNetCellSummary sum, int width)
        {
            if (detailsListBox == null) { return; }
            var card = new GUIFrame(new RectTransform(new Point(width, 46), detailsListBox.Content.RectTransform, isFixedSize: true) { MinSize = new Point(0, 46), MaxSize = new Point(int.MaxValue, 46) }, "ListBoxElement")
            {
                CanBeFocused = false
            };

            var row = new GUILayoutGroup(new RectTransform(new Vector2(0.97f, 0.86f), card.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f,
                CanBeFocused = false
            };

            var sprite = prefab?.InventoryIcon ?? prefab?.Sprite;
            if (sprite != null)
            {
                new GUIImage(new RectTransform(new Vector2(0.08f, 0.90f), row.RectTransform, Anchor.CenterLeft), sprite, scaleToFit: true)
                {
                    Color = prefab!.InventoryIcon != null ? prefab.InventoryIconColor : prefab.SpriteColor,
                    CanBeFocused = false
                };
            }
            else
            {
                new GUIFrame(new RectTransform(new Vector2(0.08f, 0.90f), row.RectTransform, Anchor.CenterLeft), null)
                {
                    Color = Color.Transparent,
                    CanBeFocused = false
                };
            }

            var col = new GUILayoutGroup(new RectTransform(new Vector2(0.90f, 1f), row.RectTransform), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.08f,
                CanBeFocused = false
            };

            var topRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.44f), col.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                CanBeFocused = false
            };
            new GUITextBlock(
                new RectTransform(new Vector2(0.58f, 1f), topRow.RectTransform),
                $"#{slotNum} {cellName}",
                Color.LightCyan,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            string typeTag = TextManager.Get("xe.ui.types").Fallback("Types").Value;
            string metaText = $"{typeTag} {sum.UsedTypes}/{sum.MaxTypes}, ×{sum.StoredItemCount}";
            var metaLbl = new GUITextBlock(
                new RectTransform(new Vector2(0.42f, 1f), topRow.RectTransform),
                metaText,
                DimHintColor,
                GUIStyle.SmallFont,
                Alignment.CenterRight)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            float ratio = sum.MaxBytes > 0 ? Math.Clamp((float)sum.UsedBytes / sum.MaxBytes, 0f, 1f) : 0f;
            Color barColor = GetUtilizationColor(ratio);
            var bar = new GUIProgressBar(new RectTransform(new Vector2(1f, 0.48f), col.RectTransform), ratio, barColor)
            {
                CanBeFocused = false
            };
            new GUIFrame(new RectTransform(new Vector2(0.98f, 0.84f), bar.RectTransform, Anchor.Center), style: null)
            {
                Color = new Color(8, 14, 16, 118),
                CanBeFocused = false
            };

            int pct = (int)MathF.Round(ratio * 100f);
            var barLbl = new GUITextBlock(
                new RectTransform(Vector2.One, bar.RectTransform, Anchor.Center),
                $"{sum.UsedBytes:N0} / {sum.MaxBytes:N0} B ({pct}%)",
                new Color(242, 252, 250, 255),
                GUIStyle.SmallFont,
                Alignment.Center)
            {
                Shadow = true,
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            driveCellRowCache.Add(new DriveCellRowRefs
            {
                IsEnergy = false,
                MetaLabel = metaLbl,
                Bar = bar,
                BarLabel = barLbl
            });
        }

        private void AddEnergyCellGaugeRow(int slotNum, string cellName, ItemPrefab? prefab, float chargeRatio, float storedWMin, float capWMin, int width)
        {
            if (detailsListBox == null) { return; }
            var card = new GUIFrame(new RectTransform(new Point(width, 46), detailsListBox.Content.RectTransform, isFixedSize: true) { MinSize = new Point(0, 46), MaxSize = new Point(int.MaxValue, 46) }, "ListBoxElement")
            {
                CanBeFocused = false
            };

            var row = new GUILayoutGroup(new RectTransform(new Vector2(0.97f, 0.86f), card.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f,
                CanBeFocused = false
            };

            var sprite = prefab?.InventoryIcon ?? prefab?.Sprite;
            if (sprite != null)
            {
                new GUIImage(new RectTransform(new Vector2(0.08f, 0.90f), row.RectTransform, Anchor.CenterLeft), sprite, scaleToFit: true)
                {
                    Color = prefab!.InventoryIcon != null ? prefab.InventoryIconColor : prefab.SpriteColor,
                    CanBeFocused = false
                };
            }
            else
            {
                new GUIFrame(new RectTransform(new Vector2(0.08f, 0.90f), row.RectTransform, Anchor.CenterLeft), null)
                {
                    Color = Color.Transparent,
                    CanBeFocused = false
                };
            }

            var col = new GUILayoutGroup(new RectTransform(new Vector2(0.90f, 1f), row.RectTransform), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.08f,
                CanBeFocused = false
            };

            new GUITextBlock(
                new RectTransform(new Vector2(1f, 0.44f), col.RectTransform),
                $"#{slotNum} {cellName}",
                Color.LightGreen,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            Color barColor = chargeRatio > 0.25f ? GUIStyle.Green : GUIStyle.Orange;
            var bar = new GUIProgressBar(new RectTransform(new Vector2(1f, 0.48f), col.RectTransform), chargeRatio, barColor)
            {
                CanBeFocused = false
            };
            new GUIFrame(new RectTransform(new Vector2(0.98f, 0.84f), bar.RectTransform, Anchor.Center), style: null)
            {
                Color = new Color(8, 14, 16, 118),
                CanBeFocused = false
            };
            int pct = (int)MathF.Round(chargeRatio * 100f);
            float storedKj = storedWMin * 0.06f;
            float capKj = capWMin * 0.06f;
            var barLbl = new GUITextBlock(
                new RectTransform(Vector2.One, bar.RectTransform, Anchor.Center),
                $"{storedKj:0.#} / {capKj:0.#} kJ ({pct}%)",
                new Color(242, 252, 250, 255),
                GUIStyle.SmallFont,
                Alignment.Center)
            {
                Shadow = true,
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            driveCellRowCache.Add(new DriveCellRowRefs
            {
                IsEnergy = true,
                Bar = bar,
                BarLabel = barLbl
            });
        }

        private void RebuildBusDetails(XeNetBusDirectoryEntry bus, bool force)
        {
            ushort[] cabIds = bus.LinkedContainerIds != null && bus.LinkedContainerIds.Length > 0
                ? bus.LinkedContainerIds
                : new[] { bus.BusId };

            int usedSlots;
            int totalSlots;
            int extraTypes;
            bool containerReachable;
            XeNetBusItemSummary[] items;

            bool hasServerSnapshot = bus.TotalSlots > 0 || (bus.PreviewItems != null && bus.PreviewItems.Length > 0);
            if (!Authority.IsServerAuthority && hasServerSnapshot)
            {
                usedSlots = bus.UsedSlots;
                totalSlots = bus.TotalSlots;
                extraTypes = Math.Max(0, bus.ExtraItemTypeCount);
                items = bus.PreviewItems ?? Array.Empty<XeNetBusItemSummary>();
                containerReachable = true;
            }
            else
            {
                items = CollectLocalBusPreview(cabIds, out usedSlots, out totalSlots, out extraTypes, out int validCabs);
                containerReachable = validCabs > 0;
                if ((!containerReachable || (items.Length == 0 && totalSlots == 0)) && hasServerSnapshot)
                {
                    usedSlots = bus.UsedSlots;
                    totalSlots = bus.TotalSlots;
                    extraTypes = Math.Max(0, bus.ExtraItemTypeCount);
                    items = bus.PreviewItems ?? Array.Empty<XeNetBusItemSummary>();
                    containerReachable = true;
                }
            }

            int width = Math.Max(220, detailsListBox!.Content.Rect.Width - 10);
            bool showQuickAdd = configDrawerExpanded;
            bool isQuotaRole = workingBus.Role == XeBusRole.PickupOut;
            var sigSb = new StringBuilder(160);
            var structSb = new StringBuilder(160);
            structSb.Append("BUS:").Append(bus.BusId).Append(':').Append(containerReachable ? '1' : '0')
                    .Append(':').Append(showQuickAdd ? 'Q' : 'N').Append(isQuotaRole ? 'P' : 'K')
                    .Append(':').Append(items.Length).Append(':').Append(extraTypes).Append(':').Append(width).Append('|');
            sigSb.Append("BUS:").Append(bus.BusId).Append(':').Append(containerReachable ? '1' : '0')
                 .Append(':').Append(showQuickAdd ? 'Q' : 'N').Append(isQuotaRole ? 'P' : 'K')
                 .Append(':').Append(usedSlots).Append('/').Append(totalSlots)
                 .Append(':').Append(extraTypes).Append('|');

            for (int i = 0; i < items.Length; i++)
            {
                var it = items[i];
                structSb.Append(it.PrefabId.Value).Append(':').Append(it.Flags).Append(';');
                sigSb.Append(it.PrefabId.Value).Append(':').Append(it.Flags).Append(':').Append(it.Count).Append(';');
            }

            string sig = sigSb.ToString();
            if (!force && string.Equals(sig, lastDetailsSignature, StringComparison.Ordinal)) { return; }
            lastDetailsSignature = sig;

            if (detailsHeaderLabel != null)
            {
                detailsHeaderLabel.Text = containerReachable
                    ? TextManager.GetWithVariables(
                        "xe.net.cabcontents.header",
                        ("%1", usedSlots.ToString(CultureInfo.InvariantCulture)),
                        ("%2", totalSlots.ToString(CultureInfo.InvariantCulture)))
                        .Fallback($"Live Container Contents ({usedSlots} / {totalSlots} slots)")
                    : TextManager.Get("xe.bus.linkedcabinets").Fallback("Linked Containers");
            }

            string targetKey = $"BUS:{bus.BusId}";
            bool sameTarget = string.Equals(targetKey, lastDetailsTargetKey, StringComparison.Ordinal);
            lastDetailsTargetKey = targetKey;

            string structSig = structSb.ToString();
            if (!force &&
                sameTarget &&
                containerReachable &&
                items.Length > 0 &&
                string.Equals(structSig, lastDetailsStructureSignature, StringComparison.Ordinal) &&
                busItemRowCache.Count == items.Length)
            {
                for (int i = 0; i < items.Length; i++)
                {
                    var entry = items[i];
                    var rowRef = busItemRowCache[i];
                    if (rowRef.IsIoOverflow && rowRef.OverflowText != null)
                    {
                        string itemName = ResolvePrefabDisplayName(entry.PrefabId);
                        string msg = TextManager.GetWithVariables(
                            "xe.net.cabcontents.iooverflow",
                            ("%1", entry.Count.ToString(CultureInfo.InvariantCulture)),
                            ("%2", itemName))
                            .Fallback($"[IO Overflow] +{entry.Count} stacked: {itemName}").Value;
                        rowRef.OverflowText.SetRichText(msg);
                    }
                    else if (rowRef.CountLabel != null)
                    {
                        rowRef.CountLabel.Text = $"×{entry.Count}";
                    }
                }
                return;
            }

            float prevScroll = sameTarget ? detailsListBox.BarScroll : 0f;
            lastDetailsStructureSignature = structSig;
            detailsListBox.ClearChildren();
            driveCellRowCache.Clear();
            busItemRowCache.Clear();

            if (!containerReachable)
            {
                new GUITextBlock(
                    new RectTransform(new Point(width, 32), detailsListBox.Content.RectTransform, isFixedSize: true),
                    TextManager.Get("xe.net.cabcontents.offline").Fallback("(Container instance unavailable or unloaded)"),
                    DimHintColor,
                    GUIStyle.SmallFont,
                    Alignment.CenterLeft)
                {
                    CanBeFocused = false
                };
                XeUiChromeHelper.FlushListBox(detailsListBox, 0f);
                return;
            }

            if (items.Length == 0)
            {
                new GUITextBlock(
                    new RectTransform(new Point(width, 32), detailsListBox.Content.RectTransform, isFixedSize: true),
                    TextManager.Get("xe.net.cabcontents.empty").Fallback("(Container is currently empty)"),
                    DimHintColor,
                    GUIStyle.SmallFont,
                    Alignment.CenterLeft)
                {
                    CanBeFocused = false
                };
                XeUiChromeHelper.FlushListBox(detailsListBox, 0f);
                return;
            }

            string degradedTag = TextManager.Get("xe.ui.degraded").Fallback("Low").Value;
            string nestedTag = TextManager.Get("xe.net.cabcontents.nested").Fallback("Inside").Value;
            int rowIdx = 0;

            for (int i = 0; i < items.Length; i++)
            {
                var entry = items[i];
                string itemName = ResolvePrefabDisplayName(entry.PrefabId);
                bool isIoOverflow = (entry.Flags & XeNetBusItemFlags.IoOverflow) != 0;
                bool isNested = (entry.Flags & XeNetBusItemFlags.Nested) != 0;
                bool isDegraded = (entry.Flags & XeNetBusItemFlags.Degraded) != 0;

                if (isIoOverflow)
                {
                    var tb = new GUITextBlock(
                        new RectTransform(new Point(width, 28), detailsListBox.Content.RectTransform, isFixedSize: true),
                        string.Empty,
                        GUIStyle.Orange,
                        GUIStyle.SmallFont,
                        Alignment.CenterLeft)
                    {
                        AutoScaleHorizontal = true,
                        CanBeFocused = false
                    };
                    string msg = TextManager.GetWithVariables(
                        "xe.net.cabcontents.iooverflow",
                        ("%1", entry.Count.ToString(CultureInfo.InvariantCulture)),
                        ("%2", itemName))
                        .Fallback($"[IO Overflow] +{entry.Count} stacked: {itemName}").Value;
                    tb.SetRichText(msg);
                    busItemRowCache.Add(new BusItemRowRefs { IsIoOverflow = true, OverflowText = tb });
                    continue;
                }

                var rowFrame = new GUIFrame(new RectTransform(new Point(width, 28), detailsListBox.Content.RectTransform, isFixedSize: true), "ListBoxElement")
                {
                    CanBeFocused = false
                };
                rowIdx++;
                var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.86f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.018f,
                    CanBeFocused = false
                };

                ItemPrefab? itemPrefab = !entry.PrefabId.IsEmpty && ItemPrefab.Prefabs.TryGet(entry.PrefabId, out var resolvedPrefab)
                    ? resolvedPrefab
                    : null;
                var itemSprite = itemPrefab?.InventoryIcon ?? itemPrefab?.Sprite;
                if (itemSprite != null)
                {
                    new GUIImage(new RectTransform(new Vector2(0.065f, 0.92f), rowLayout.RectTransform, Anchor.CenterLeft), itemSprite, scaleToFit: true)
                    {
                        Color = itemPrefab!.InventoryIcon != null ? itemPrefab.InventoryIconColor : itemPrefab.SpriteColor,
                        CanBeFocused = false
                    };
                }

                string itemLabel = isNested ? $"  · {itemName} ({nestedTag})" : itemName;
                if (isDegraded)
                {
                    itemLabel = $"{itemLabel} ({degradedTag})";
                }
                Color itemColor = isDegraded
                    ? ChipDenyColor
                    : (isNested ? new Color(165, 205, 215) : GUIStyle.TextColorNormal);

                bool rowQuickAdd = showQuickAdd && !entry.PrefabId.IsEmpty;
                float nameRelW = rowQuickAdd
                    ? (itemSprite != null ? 0.64f : 0.70f)
                    : (itemSprite != null ? 0.72f : 0.78f);
                float countRelW = rowQuickAdd ? 0.14f : 0.19f;

                new GUITextBlock(new RectTransform(new Vector2(nameRelW, 1f), rowLayout.RectTransform), itemLabel, itemColor, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
                var countLbl = new GUITextBlock(new RectTransform(new Vector2(countRelW, 1f), rowLayout.RectTransform), $"×{entry.Count}", isNested ? new Color(155, 210, 220) : Color.LightCyan, GUIStyle.SmallFont, Alignment.CenterRight)
                {
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
                if (rowQuickAdd)
                {
                    Identifier capturedId = entry.PrefabId;
                    XeUiChromeHelper.CreateFramedIconButton(
                        new RectTransform(new Vector2(0.88f, 0.88f), rowLayout.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                        XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ActionFilter),
                        TextManager.Get("xe.net.quickadd.filter.tip").Fallback("Add to storage filter above"),
                        () => OnItemDroppedToTagPicker(capturedId),
                        out _,
                        ChipAllowColor,
                        iconScale: 0.72f);

                    string ctxTipKey = isQuotaRole ? "xe.net.quickadd.quota.tip" : "xe.net.quickadd.keep.tip";
                    string ctxTipFallback = isQuotaRole ? "Add to stock quota above (+1)" : "Add to keep list above (+1)";
                    Color ctxColor = isQuotaRole ? XeRuleIconHelper.QuotaColor : XeRuleIconHelper.KeepColor;
                    XeUiChromeHelper.CreateFramedIconButton(
                        new RectTransform(new Vector2(0.88f, 0.88f), rowLayout.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                        XeRuleIconHelper.GetUiIconSprite(isQuotaRole ? XeUiIcon.ActionQuota : XeUiIcon.PinCorner),
                        TextManager.Get(ctxTipKey).Fallback(ctxTipFallback),
                        () => OnItemDroppedToContextStrip(capturedId),
                        out _,
                        ctxColor,
                        iconScale: 0.72f);
                }
                busItemRowCache.Add(new BusItemRowRefs { IsIoOverflow = false, CountLabel = countLbl });
            }

            if (extraTypes > 0)
            {
                new GUITextBlock(
                    new RectTransform(new Point(width, 26), detailsListBox.Content.RectTransform, isFixedSize: true),
                    TextManager.GetWithVariable("xe.net.cabcontents.more", "%1", extraTypes.ToString(CultureInfo.InvariantCulture))
                        .Fallback($"... +{extraTypes} more item type(s)"),
                    DimHintColor,
                    GUIStyle.SmallFont,
                    Alignment.CenterLeft)
                {
                    CanBeFocused = false
                };
            }

            XeUiChromeHelper.FlushListBox(detailsListBox, prevScroll);
        }

        private static XeNetBusItemSummary[] CollectLocalBusPreview(
            ushort[] cabIds,
            out int usedSlots,
            out int totalSlots,
            out int extraTypes,
            out int validCabs)
        {
            usedSlots = 0;
            totalSlots = 0;
            extraTypes = 0;
            validCabs = 0;

            if (cabIds.Length == 1)
            {
                if (Entity.FindEntityByID(cabIds[0]) is Item singleCab && !singleCab.Removed)
                {
                    validCabs = 1;
                    return XeCommandBus.BuildBusContentPreview(singleCab, out usedSlots, out totalSlots, out extraTypes, maxPreviewEntries: 40);
                }
                return Array.Empty<XeNetBusItemSummary>();
            }

            var merged = new Dictionary<(Identifier PrefabId, byte Flags), int>();
            for (int c = 0; c < cabIds.Length; c++)
            {
                if (Entity.FindEntityByID(cabIds[c]) is not Item cabItem || cabItem.Removed) { continue; }
                validCabs++;
                var part = XeCommandBus.BuildBusContentPreview(cabItem, out int u, out int t, out _, maxPreviewEntries: 128);
                usedSlots += u;
                totalSlots += t;
                for (int i = 0; i < part.Length; i++)
                {
                    var key = (part[i].PrefabId, part[i].Flags);
                    merged.TryGetValue(key, out int prev);
                    merged[key] = prev + part[i].Count;
                }
            }

            if (merged.Count == 0) { return Array.Empty<XeNetBusItemSummary>(); }

            var list = new List<XeNetBusItemSummary>(merged.Count);
            foreach (var kv in merged)
            {
                list.Add(new XeNetBusItemSummary { PrefabId = kv.Key.PrefabId, Flags = kv.Key.Flags, Count = kv.Value });
            }
            list.Sort((a, b) =>
            {
                static int Rank(byte f) => (f & XeNetBusItemFlags.IoOverflow) != 0 ? 0 : ((f & XeNetBusItemFlags.Nested) != 0 ? 2 : 1);
                int rCmp = Rank(a.Flags).CompareTo(Rank(b.Flags));
                if (rCmp != 0) { return rCmp; }
                int cCmp = b.Count.CompareTo(a.Count);
                return cCmp != 0 ? cCmp : string.Compare(a.PrefabId.Value, b.PrefabId.Value, StringComparison.OrdinalIgnoreCase);
            });

            if (list.Count <= 40) { return list.ToArray(); }
            extraTypes = list.Count - 40;
            return list.GetRange(0, 40).ToArray();
        }

        private static string ResolvePrefabDisplayName(Identifier prefabId)
        {
            if (!prefabId.IsEmpty && ItemPrefab.Prefabs.TryGet(prefabId, out var prefab) && !string.IsNullOrEmpty(prefab.Name?.Value))
            {
                return prefab.Name.Value;
            }
            return prefabId.Value;
        }

        private void RebuildVirtualDetails(XeNetGridDirectorySync dir, bool force)
        {
            var virt = dir.VirtualContainerIds ?? Array.Empty<ushort>();
            string sig = $"VIRT:{virt.Length}";
            if (!force && string.Equals(sig, lastDetailsSignature, StringComparison.Ordinal)) { return; }
            lastDetailsSignature = sig;

            if (detailsHeaderLabel != null)
            {
                detailsHeaderLabel.Text = $"{TextManager.Get("xe.ui.virtualcabs").Fallback("Auto-Mounted")} ({virt.Length})";
            }

            string targetKey = "VIRT";
            bool sameTarget = string.Equals(targetKey, lastDetailsTargetKey, StringComparison.Ordinal);
            float prevScroll = sameTarget ? detailsListBox!.BarScroll : 0f;
            lastDetailsTargetKey = targetKey;
            lastDetailsStructureSignature = string.Empty;

            detailsListBox!.ClearChildren();
            driveCellRowCache.Clear();
            busItemRowCache.Clear();
            int width = Math.Max(220, detailsListBox.Content.Rect.Width - 10);
            int limit = Math.Min(virt.Length, 48);
            for (int i = 0; i < limit; i++)
            {
                ushort cabId = virt[i];
                var row = new GUILayoutGroup(new RectTransform(new Point(width, 28), detailsListBox.Content.RectTransform, isFixedSize: true), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true
                };
                string label = $"[{GetRoomName(cabId)}] {GetEntityName(cabId, "Container")}";
                new GUITextBlock(new RectTransform(new Vector2(0.76f, 1f), row.RectTransform), label, GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
                var locBtn = new GUIButton(new RectTransform(new Vector2(0.24f, 0.88f), row.RectTransform), TextManager.Get("xe.ui.locate").Fallback("Locate"), Alignment.Center, "GUIButtonSmallFreeScale")
                {
                    OnClicked = (_, _) =>
                    {
                        LocateEntityById(cabId);
                        return true;
                    }
                };
                locBtn.TextBlock.AutoScaleHorizontal = true;
                XeCabinetLocatorOverlay.AttachHoldPan(locBtn, () => cabId, () => label);
            }

            XeUiChromeHelper.FlushListBox(detailsListBox, prevScroll);
        }

        private void UpdateMinimapBeacons()
        {
            bool radarVisible = minimapWidget != null && minimapWidget.Visible;
            bool pickerVisible = roomPickerPopover != null && roomPickerPopover.Visible && roomPickerMap != null;
            if ((!radarVisible && !pickerVisible) || !currentDirectory.HasValue) { return; }
            var dir = currentDirectory.Value;
            var beacons = new List<XeMinimapBeacon>();

            if (dir.Drives != null)
            {
                for (int i = 0; i < dir.Drives.Length; i++)
                {
                    var d = dir.Drives[i];
                    beacons.Add(new XeMinimapBeacon
                    {
                        EntityId = d.DriveId,
                        Color = Color.Cyan,
                        Label = GetEntityName(d.DriveId, "Drive"),
                        FillRatio = 0.5f
                    });
                }
            }

            if (dir.Buses != null)
            {
                for (int i = 0; i < dir.Buses.Length; i++)
                {
                    var b = dir.Buses[i];
                    GetBusSlotSummary(b, out int used, out int cap);
                    beacons.Add(new XeMinimapBeacon
                    {
                        EntityId = b.BusId,
                        Color = b.Rule.Role == XeBusRole.PickupOut ? Color.LightGreen : (b.Rule.Role == XeBusRole.BufferIn ? Color.Yellow : Color.LightBlue),
                        Label = GetBusDisplayName(b),
                        FillRatio = cap > 0 ? Math.Clamp((float)used / cap, 0f, 1f) : 0f
                    });
                }
            }

            if (radarVisible)
            {
                minimapWidget!.SelectedRoomName = leftRoomFilter;
                minimapWidget.SetBeacons(beacons, selectedEntityId);
            }
            if (pickerVisible)
            {
                roomPickerMap!.SelectedRoomName = leftRoomFilter;
                roomPickerMap.SetBeacons(beacons, selectedEntityId);
            }
        }

        // Helpers

        private int GetTerminalSubmarineId()
        {
            return Entity.FindEntityByID(terminalId) is Item item && !item.Removed
                ? item.Submarine?.ID ?? 0
                : 0;
        }

        private static bool IsEnergyCellSummary(XeNetCellSummary sum)
        {
            return !sum.PrefabId.IsEmpty &&
                   sum.PrefabId.Value.Contains("energy", StringComparison.OrdinalIgnoreCase);
        }

        private static float ResolveEnergyCellCapacityWMin(Identifier prefabId)
        {
            if (!prefabId.IsEmpty && ItemPrefab.Prefabs.TryGet(prefabId, out var prefab) && prefab?.ConfigElement != null)
            {
                foreach (var child in prefab.ConfigElement.Elements())
                {
                    if (string.Equals(child.Name.LocalName, "XeEnergyCellComponent", StringComparison.OrdinalIgnoreCase))
                    {
                        return child.GetAttributeFloat("CapacityWMin", 2500f);
                    }
                }
            }
            return 2500f;
        }

        private static Color GetUtilizationColor(float ratio)
        {
            if (ratio >= 0.90f) { return new Color(225, 85, 70); }
            if (ratio >= 0.70f) { return new Color(230, 175, 65); }
            return new Color(75, 195, 130);
        }

        private static void GetDriveSlotUsage(XeNetDriveDirectoryEntry drive, out int occupied, out int cap)
        {
            if (Entity.FindEntityByID(drive.DriveId) is Item driveItem && !driveItem.Removed &&
                driveItem.GetComponent<ItemContainer>()?.Inventory is { } inv)
            {
                cap = inv.Capacity;
                occupied = 0;
                for (int i = 0; i < inv.Capacity; i++)
                {
                    var it = inv.GetItemAt(i);
                    if (it != null && !it.Removed) { occupied++; }
                }
                return;
            }

            cap = 10;
            occupied = drive.Cells?.Length ?? 0;
        }

        private static void GetBusSlotSummary(XeNetBusDirectoryEntry bus, out int usedSlots, out int totalSlots)
        {
            if (!Authority.IsServerAuthority && (bus.TotalSlots > 0 || bus.UsedSlots > 0))
            {
                usedSlots = bus.UsedSlots;
                totalSlots = bus.TotalSlots;
                return;
            }

            usedSlots = 0;
            totalSlots = 0;
            ushort[] ids = bus.LinkedContainerIds != null && bus.LinkedContainerIds.Length > 0
                ? bus.LinkedContainerIds
                : new[] { bus.BusId };

            for (int i = 0; i < ids.Length; i++)
            {
                if (Entity.FindEntityByID(ids[i]) is not Item item || item.Removed) { continue; }
                foreach (var ic in item.GetComponents<ItemContainer>())
                {
                    var inv = ic?.Inventory;
                    if (inv == null) { continue; }
                    totalSlots += inv.Capacity;
                    for (int s = 0; s < inv.Capacity; s++)
                    {
                        if (inv.GetItemAt(s) != null) { usedSlots++; }
                    }
                }
            }

            if (totalSlots == 0 && (bus.TotalSlots > 0 || bus.UsedSlots > 0))
            {
                usedSlots = bus.UsedSlots;
                totalSlots = bus.TotalSlots;
            }
        }

        private static string GetBusDisplayName(XeNetBusDirectoryEntry bus)
        {
            if (bus.LinkedContainerIds != null && bus.LinkedContainerIds.Length > 1)
            {
                return $"{GetEntityName(bus.BusId, "Bus")} ({bus.LinkedContainerIds.Length})";
            }
            return GetEntityName(bus.BusId, "Cabinet");
        }

        private static string GetEntityName(ushort entityId, string fallback)
        {
            if (entityId != 0 && Entity.FindEntityByID(entityId) is Item item && !item.Removed)
            {
                return item.Name;
            }
            return fallback;
        }

        private static string GetRoomName(ushort entityId)
        {
            if (Entity.FindEntityByID(entityId) is Item item && !item.Removed)
            {
                string resolved = XeSubmarineMinimapWidget.ResolveHullRoomName(item.CurrentHull);
                if (!string.IsNullOrEmpty(resolved))
                {
                    return resolved;
                }
            }
            return TextManager.Get("xe.ui.roomunknown").Fallback("Unknown Room").Value;
        }

        private static string FormatSignedPriority(int priority)
        {
            return priority > 0 ? $"+{priority}" : priority.ToString(CultureInfo.InvariantCulture);
        }

        private static string FormatPriorityBadge(int priority)
        {
            string val = FormatSignedPriority(priority);
            return TextManager.GetWithVariable("xe.net.priorityval", "%1", val).Fallback($"Pri {val}").Value;
        }

        private static string FormatAccessBadge(XeAccessMode mode)
        {
            return mode switch
            {
                XeAccessMode.ReadOnly => TextManager.Get("xe.net.badge.ro").Fallback("Read").Value,
                XeAccessMode.WriteOnly => TextManager.Get("xe.net.badge.wo").Fallback("Write").Value,
                _ => TextManager.Get("xe.net.badge.rw").Fallback("R/W").Value
            };
        }

        private static string FormatBusRoleBadge(XeNetBusDirectoryEntry bus)
        {
            return bus.Rule.Role switch
            {
                XeBusRole.BufferIn => TextManager.Get("xe.net.badge.buffer").Fallback("Buffer").Value,
                XeBusRole.PickupOut => TextManager.Get("xe.net.badge.pickup").Fallback("Restock").Value,
                _ => !string.IsNullOrWhiteSpace(bus.Rule.AllowTags) || !string.IsNullOrWhiteSpace(bus.Rule.DenyTags)
                    ? TextManager.Get("xe.net.badge.filtered").Fallback("Filter").Value
                    : TextManager.Get("xe.net.badge.storage").Fallback("Store").Value
            };
        }

        private static string FormatChannel(int channel)
        {
            string num = Math.Clamp(channel, 1, 99).ToString("D2", CultureInfo.InvariantCulture);
            return TextManager.GetWithVariable("xe.net.channel", "%1", num).Fallback($"CH {num}").Value;
        }

        private static string BuildDriveSummaryText(XeDriveConfig cfg)
        {
            if (cfg.AccessMode == XeAccessMode.ReadOnly)
            {
                return TextManager.Get("xe.drive.summary.ro").Value;
            }
            string priStr = FormatSignedPriority(cfg.Priority);
            if (cfg.Priority < 0)
            {
                return TextManager.GetWithVariable("xe.drive.summary.lockersfirst", "%1", priStr).Value;
            }
            if (cfg.Priority > 0)
            {
                return TextManager.GetWithVariable("xe.drive.summary.disksfirst", "%1", priStr).Value;
            }
            return TextManager.Get("xe.drive.summary.default").Value;
        }

        private static string BuildBusSummaryText(XeBusConfig cfg)
        {
            string priStr = FormatSignedPriority(cfg.Priority);
            if (cfg.Role == XeBusRole.BufferIn)
            {
                return TextManager.GetWithVariable("xe.bus.summary.bufferin", "%1", priStr).Value;
            }
            if (cfg.Role == XeBusRole.PickupOut)
            {
                return TextManager.GetWithVariable("xe.bus.summary.pickupout", "%1", priStr).Value;
            }

            string acc = FormatAccessBadge(cfg.AccessMode);
            bool hasFilter = !string.IsNullOrWhiteSpace(cfg.AllowTags) || !string.IsNullOrWhiteSpace(cfg.DenyTags);
            string key = hasFilter ? "xe.bus.summary.storagefiltered" : "xe.bus.summary.storage";
            return TextManager.GetWithVariables(key, ("%1", priStr), ("%2", acc)).Value;
        }

        private static bool FindDriveEntry(XeNetGridDirectorySync dir, ushort driveId, out XeNetDriveDirectoryEntry entry)
        {
            var arr = dir.Drives;
            if (arr != null)
            {
                for (int i = 0; i < arr.Length; i++)
                {
                    if (arr[i].DriveId == driveId)
                    {
                        entry = arr[i];
                        return true;
                    }
                }
            }
            entry = default;
            return false;
        }

        private static bool FindBusEntry(XeNetGridDirectorySync dir, ushort busId, out XeNetBusDirectoryEntry entry)
        {
            var arr = dir.Buses;
            if (arr != null)
            {
                for (int i = 0; i < arr.Length; i++)
                {
                    if (arr[i].BusId == busId)
                    {
                        entry = arr[i];
                        return true;
                    }
                }
            }
            entry = default;
            return false;
        }

        private static bool FindBridgeEntry(XeNetGridDirectorySync dir, ushort bridgeId, out XeNetWirelessBridgeEntry entry)
        {
            var arr = dir.WirelessBridges;
            if (arr != null)
            {
                for (int i = 0; i < arr.Length; i++)
                {
                    if (arr[i].BridgeId == bridgeId)
                    {
                        entry = arr[i];
                        return true;
                    }
                }
            }
            entry = default;
            return false;
        }

        private static void CreateRowLabel(GUILayoutGroup parent, float widthRatio, string key, string fallback)
        {
            new GUITextBlock(
                new RectTransform(new Vector2(widthRatio, 1f), parent.RectTransform),
                string.IsNullOrEmpty(key) ? fallback : TextManager.Get(key).Fallback(fallback),
                DimHintColor,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                Padding = new Vector4(2, 0, 2, 0),
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
        }

        private static GUIButton CreateCompactButton(GUILayoutGroup parent, float widthRatio, string key, string fallback, Action onClick)
        {
            var text = string.IsNullOrEmpty(key) ? (LocalizedString)fallback : TextManager.Get(key).Fallback(fallback);
            var btn = new GUIButton(new RectTransform(new Vector2(widthRatio, 0.88f), parent.RectTransform), text, Alignment.Center, "GUIButtonSmallFreeScale")
            {
                OnClicked = (_, _) =>
                {
                    onClick();
                    return true;
                }
            };
            btn.TextBlock.Padding = new Vector4(3, 0, 3, 0);
            btn.TextBlock.AutoScaleHorizontal = true;
            return btn;
        }

        private GUITextBox CreateAutoCommitTextBox(GUILayoutGroup parent, float widthRatio, string tipKey, Action<string> onCommit)
        {
            var box = new GUITextBox(
                new RectTransform(new Vector2(widthRatio, 1f), parent.RectTransform),
                string.Empty,
                null,
                null,
                Alignment.Left,
                wrap: false,
                "",
                null,
                createClearButton: true)
            {
                OverflowClip = true,
                ToolTip = string.IsNullOrEmpty(tipKey) ? string.Empty : TextManager.Get(tipKey)
            };
            box.OnEnterPressed += (_, text) =>
            {
                onCommit(text ?? string.Empty);
                return true;
            };
            box.OnTextChanged += (_, text) =>
            {
                if (!suppressControlEvents && string.IsNullOrEmpty(text))
                {
                    onCommit(string.Empty);
                }
                return true;
            };
            box.OnDeselected += (_, _) =>
            {
                if (!suppressControlEvents)
                {
                    onCommit(box.Text ?? string.Empty);
                }
            };
            return box;
        }
    }
}
#endif
