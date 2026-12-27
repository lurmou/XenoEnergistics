#if CLIENT
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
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
    public sealed partial class XeNetworkManagerTab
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
            public GUITextBlock? CountLabel;
        }

        private XeNetGridDirectorySync? currentDirectory;
        private bool directoryRequested;
        private double nextAutoRefreshTime;
        private double nextLiveDetailsPollTime;
        private string lastLeftListSignature = string.Empty;
        private string lastLeftStructureSignature = string.Empty;
        private readonly XeCollapsibleState leftSectionCollapsed = new();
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
        private readonly Dictionary<string, bool> nestedExpandOverrides = new();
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
        private GUITextBlock? busTagSourceLabel;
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
        private GUILayoutGroup? busRoleRow;
        private GUIFrame? busAccessDivider;
        private GUITextBlock? busAccessLabel;
        private string lastDrawerLayoutKey = string.Empty;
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
        private GUIFrame? busQuotaDropHost;
        private GUIFrame? busKeepDropHost;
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
            leftSearchBox = XeUiKit.CreateSearchBox(
                new RectTransform(new Vector2(0.86f, 1f), searchRow.RectTransform),
                string.Empty,
                TextManager.Get("xe.net.search.tip").Fallback("Filter by device name, room, or tags..."),
                text =>
                {
                    string next = text.Trim();
                    if (!string.Equals(next, leftSearchQuery, StringComparison.Ordinal))
                    {
                        leftSearchQuery = next;
                        RebuildLeftList(force: true);
                    }
                });

            var roomFilterHostWidth = XeUiKit.BtnMd * 2 + XeUiKit.GapXs;
            roomFilterHost = new GUILayoutGroup(
                new RectTransform(new Point(roomFilterHostWidth, XeUiKit.BtnMd), searchRow.RectTransform, Anchor.CenterRight, isFixedSize: true),
                isHorizontal: true,
                Anchor.CenterRight)
            {
                Stretch = false,
                AbsoluteSpacing = XeUiKit.GapXs
            };
            roomFilterBtn = XeUiKit.SquareIconButton(
                roomFilterHost.RectTransform,
                XeUiKit.BtnMd,
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.RadarMap),
                TextManager.Get("xe.minimap.title"),
                () =>
                {
                    radarExpanded = !radarExpanded;
                    if (radarExpanded && configDrawerExpanded)
                    {
                        configDrawerExpanded = false;
                        SyncConfigDrawerLayout();
                    }
                    SyncRoomFilterButtonVisual();
                    SyncBottomDetailsLayout(force: true);
                },
                out roomFilterIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.72f,
                anchor: Anchor.CenterRight);

            roomFilterClearBtn = new GUIButton(
                new RectTransform(new Point(XeUiKit.BtnSm, XeUiKit.BtnSm), roomFilterHost.RectTransform, Anchor.CenterRight, isFixedSize: true),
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
            filterAllBtn = XeUiKit.CreateIconLabelButton(
                new RectTransform(new Vector2(0.32f, 1f), filterRow.RectTransform),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ViewGrid),
                "0",
                TextManager.GetWithVariable("xe.net.filter.all", "%1", "").Fallback("All"),
                () => SetLeftFilterMode(LeftFilterMode.All),
                out filterAllIcon,
                out filterAllLabel,
                iconRatio: 0.34f,
                iconScale: 0.74f);
            filterDrivesBtn = XeUiKit.CreateIconLabelButton(
                new RectTransform(new Vector2(0.34f, 1f), filterRow.RectTransform),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.TabDrives),
                "0",
                TextManager.GetWithVariable("xe.net.filter.drives", "%1", "").Fallback("Drives"),
                () => SetLeftFilterMode(LeftFilterMode.Drives),
                out filterDrivesIcon,
                out filterDrivesLabel,
                iconRatio: 0.34f,
                iconScale: 0.74f);
            filterCabinetsBtn = XeUiKit.CreateIconLabelButton(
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
            linkAllBtn = XeUiKit.CreateIconLabelButton(
                new RectTransform(new Vector2(0.56f, 0.90f), linkRow.RectTransform),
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
                textColor: XeUiPalette.TextIceBright,
                iconRatio: 0.16f,
                iconScale: 0.68f);
            XeUiKit.ApplyPrimaryButtonStyle(linkAllBtn);

            unlinkAllBtn = XeUiKit.CreateIconLabelButton(
                new RectTransform(new Vector2(0.42f, 0.90f), linkRow.RectTransform),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.UnlinkChain),
                TextManager.Get("xe.net.unlinkallcabs").Fallback("Unlink All"),
                TextManager.Get("xe.net.unlinkallcabs.tip"),
                () =>
                {
                    CommitPendingTextEdits();
                    List<(ushort HostId, ushort BusId, XeBusConfig Config)>? undoSnapshot = null;
                    if (currentDirectory.HasValue && currentDirectory.Value.Buses != null && currentDirectory.Value.Buses.Length > 0)
                    {
                        var buses = currentDirectory.Value.Buses;
                        ushort fallbackHost = currentDirectory.Value.Controllers != null && currentDirectory.Value.Controllers.Length > 0
                            ? currentDirectory.Value.Controllers[0].ControllerId
                            : (ushort)0;
                        undoSnapshot = new List<(ushort, ushort, XeBusConfig)>(buses.Length);
                        for (int i = 0; i < buses.Length; i++)
                        {
                            ushort hId = 0;
                            if (XeServices.Network != null && XeServices.Network.TryGetPrimaryHostForContainer(buses[i].BusId, out ushort ph))
                            {
                                hId = ph;
                            }
                            if (hId == 0) { hId = fallbackHost; }
                            if (hId == 0) { continue; }
                            undoSnapshot.Add((hId, buses[i].BusId, buses[i].Rule.ToConfig()));
                        }
                    }
                    XeCommandBus.RequestBulkContainerLink(terminalId, false, Character.Controlled);
                    if (undoSnapshot != null && undoSnapshot.Count > 0)
                    {
                        XeToastOverlay.SuppressNextServerOkEcho();
                        var snap = undoSnapshot;
                        XeToastOverlay.Show(
                            TextManager.GetWithVariable("xe.net.unlinkall.toast", "%1", snap.Count.ToString())
                                .Fallback($"Unlinked {snap.Count} containers").Value,
                            XeToastTone.Undoable,
                            () =>
                            {
                                for (int i = 0; i < snap.Count; i++)
                                {
                                    var e = snap[i];
                                    XeCommandBus.RequestLinkBus(e.HostId, e.BusId, Character.Controlled, terminalId);
                                    XeCommandBus.RequestUpdateBusConfig(e.BusId, e.Config.Clone(), Character.Controlled, terminalId);
                                }
                                RequestDirectory();
                            });
                    }
                },
                out _,
                out _,
                iconTint: XeUiPalette.TextDangerSoft,
                textColor: XeUiPalette.TextDangerSoft,
                iconRatio: 0.20f,
                iconScale: 0.64f);
            XeUiKit.ApplyDangerButtonStyle(unlinkAllBtn);

            var importRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.44f), bulkCol.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            importAllBtn = XeUiKit.CreateIconLabelButton(
                new RectTransform(new Vector2(0.58f, 1f), importRow.RectTransform),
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
                iconRatio: 0.16f,
                iconScale: 0.72f);

            XeUiKit.CreateIconLabelButton(
                new RectTransform(new Vector2(0.40f, 1f), importRow.RectTransform),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.AutoZone),
                TextManager.Get("xe.net.autozoneall").Fallback("Auto-Zone Empty"),
                TextManager.Get("xe.net.autozoneall.tip"),
                () =>
                {
                    CommitPendingTextEdits();
                    XeCommandBus.RequestBulkAutoZone(terminalId, Character.Controlled);
                },
                out _,
                out _,
                iconTint: XeRuleIconHelper.AllowColor,
                iconRatio: 0.20f,
                iconScale: 0.70f);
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

            hdrActionsLayout = new GUILayoutGroup(
                new RectTransform(new Point(XeUiKit.BtnMd * 4 + XeUiKit.GapXs * 3, XeUiKit.BtnMd), hdrRow.RectTransform, Anchor.CenterRight, isFixedSize: true),
                isHorizontal: true,
                Anchor.CenterRight)
            {
                Stretch = false,
                AbsoluteSpacing = XeUiKit.GapXs
            };

            radarToggleBtn = null;
            radarToggleIcon = null;

            headerLocateBtn = XeUiKit.SquareIconButton(
                hdrActionsLayout.RectTransform,
                XeUiKit.BtnMd,
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.LocateTarget),
                TextManager.Get("xe.tip.locate"),
                LocateSelectedEntity,
                out _,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.72f,
                anchor: Anchor.CenterRight);
            XeCabinetLocatorOverlay.AttachHoldPan(
                headerLocateBtn,
                () => selectedKind == SourceKind.Drive || selectedKind == SourceKind.Bus || selectedKind == SourceKind.WirelessAp || selectedKind == SourceKind.WirelessBridge ? selectedEntityId : (ushort)0,
                () => selectedTitleLabel?.Text.SanitizedValue ?? string.Empty);

            headerAutoZoneBtn = XeUiKit.SquareIconButton(
                hdrActionsLayout.RectTransform,
                XeUiKit.BtnMd,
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
                iconScale: 0.72f,
                anchor: Anchor.CenterRight);

            headerUnlinkBtn = XeUiKit.SquareIconButton(
                hdrActionsLayout.RectTransform,
                XeUiKit.BtnMd,
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.UnlinkChain),
                TextManager.Get("xe.net.unlinkcabinet"),
                UnlinkSelectedBus,
                out _,
                XeRuleIconHelper.DangerIconTint,
                iconScale: 0.72f,
                anchor: Anchor.CenterRight);

            XeUiKit.PopulateToolbarExtras(hdrActionsLayout, "network.header.actions", 0.92f);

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
                new RectTransform(new Vector2(0.73f, 1f), summaryRow.RectTransform),
                string.Empty,
                GUIStyle.TextColorBright,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                Padding = new Vector4(4, 0, 4, 0),
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            busTagSourceLabel = new GUITextBlock(
                new RectTransform(new Vector2(0.18f, 1f), summaryRow.RectTransform),
                string.Empty,
                GUIStyle.TextColorDim,
                GUIStyle.SmallFont,
                Alignment.CenterRight)
            {
                Padding = new Vector4(2, 0, 6, 0),
                AutoScaleHorizontal = true,
                Visible = false,
                IgnoreLayoutGroups = true,
                CanBeFocused = true
            };
            configDrawerToggleBtn = XeUiKit.SquareIconButton(
                summaryRow.RectTransform,
                XeUiKit.BtnSm,
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ChevronDown),
                TextManager.Get("xe.net.drawer.tip").Fallback("Expand or collapse priority, access mode, and tag filter rules"),
                ToggleConfigDrawer,
                out configDrawerToggleIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.68f,
                anchor: Anchor.CenterRight);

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
                TextManager.Get("xe.net.room.hint").Fallback("Click any room to filter & auto-close  Cyan = has storage  Gold = active"),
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
                XeUiKit.FlushLayout(roomPickerPopover, commitVisible: true);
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
            bool popoverOpen = radarExpanded;

            if (roomFilterBtn != null)
            {
                roomFilterBtn.Text = string.Empty;
                roomFilterBtn.Selected = hasRoom || popoverOpen;
                roomFilterBtn.ToolTip = hasRoom
                    ? RichString.Rich($"‖color:#f2c44d‖{leftRoomFilter}‖color:end‖\n{TextManager.Get("xe.minimap.title").Value}")
                    : TextManager.Get("xe.minimap.title");
            }
            if (roomFilterIcon != null)
            {
                roomFilterIcon.Visible = true;
                roomFilterIcon.Color = hasRoom
                    ? Color.LightGoldenrodYellow
                    : (popoverOpen ? XeRuleIconHelper.CyanActive : XeRuleIconHelper.VanillaFramedIconNormal);
            }
            if (roomFilterBtn != null && leftSearchBox != null && roomFilterHost != null)
            {
                int hostW = hasRoom ? (XeUiKit.BtnMd + XeUiKit.BtnSm + XeUiKit.GapXs) : XeUiKit.BtnMd;
                roomFilterHost.RectTransform.NonScaledSize = new Point(hostW, XeUiKit.BtnMd);
            }
            if (roomFilterClearBtn != null)
            {
                roomFilterClearBtn.Visible = hasRoom;
                roomFilterClearBtn.IgnoreLayoutGroups = !hasRoom;
            }
            (leftSearchBox?.Parent as GUILayoutGroup)?.Recalculate();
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
            int r1Btn = Math.Max(26, GUI.IntScale(36f));
            int r1Gap = XeUiKit.GapXs;
            var row1 = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.19f), driveConfigGroup.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = false,
                AbsoluteSpacing = r1Gap
            };
            XeUiKit.FixedRowLabel(row1, XeUiKit.LabelColPx, r1Btn, "xe.net.drive.presets", "Policy");

            driveLockersFirstBtn = XeUiKit.SquareIconButton(row1.RectTransform, r1Btn,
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
                iconScale: 0.72f);
            driveBalancedBtn = XeUiKit.SquareIconButton(row1.RectTransform, r1Btn,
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
                iconScale: 0.72f);
            driveDisksFirstBtn = XeUiKit.SquareIconButton(row1.RectTransform, r1Btn,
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
                iconScale: 0.72f);

            XeUiKit.VDivider(row1.RectTransform);

            driveRwBtn = XeUiKit.SquareIconButton(row1.RectTransform, r1Btn,
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.AccessReadWrite),
                TextManager.Get("xe.bus.access.rw").Fallback("Read/Write"),
                () =>
                {
                    workingDrive.AccessMode = XeAccessMode.ReadWrite;
                    CommitDriveConfig();
                },
                out driveRwIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.74f);
            driveRoBtn = XeUiKit.SquareIconButton(row1.RectTransform, r1Btn,
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.AccessReadOnly),
                TextManager.Get("xe.bus.access.ro").Fallback("Read-Only"),
                () =>
                {
                    workingDrive.AccessMode = XeAccessMode.ReadOnly;
                    CommitDriveConfig();
                },
                out driveRoIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.74f);

            XeUiKit.VDivider(row1.RectTransform);

            XeUiKit.Stepper(row1.RectTransform, FormatPriorityBadge(0), r1Btn, Math.Max(68, GUI.IntScale(88f)),
                () => AdjustDrivePriority(-1),
                () => AdjustDrivePriority(1),
                out drivePriorityLabel);

            // Row 2: 3-state native icon category bar + pencil raw-expr toggle + clear
            driveRawToggleBtn = BuildCategoryChipsRow(driveConfigGroup, 0.22f, driveChips, isBus: false);

            // Row 3: Visual icon chip strip & exact-item drag-drop zone
            driveGhostZone = BuildVisualFilterStrip(driveConfigGroup, 0.32f, out driveChipStrip, out driveDropHintLabel);
            AttachDropZoneHighlight(driveGhostZone, ChipAllowColor);

            // Row 4: Collapsed raw boolean expression editors (toggled via pencil icon)
            driveRawExprRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.15f), driveConfigGroup.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.008f,
                Visible = rawExprExpanded,
                IgnoreLayoutGroups = !rawExprExpanded
            };
            XeUiKit.RowLabel(driveRawExprRow, 0.115f, "xe.bus.allowtags", "Allow");
            driveAllowBox = CreateAutoCommitTextBox(driveRawExprRow, 0.31f, "xe.bus.tagexpr.tip", text =>
            {
                if (suppressControlEvents) { return; }
                workingDrive.AllowTags = text;
                CommitDriveConfig();
            });
            XeUiKit.RowLabel(driveRawExprRow, 0.115f, "xe.bus.denytags", "Deny");
            driveDenyBox = CreateAutoCommitTextBox(driveRawExprRow, 0.31f, "xe.bus.tagexpr.tip", text =>
            {
                if (suppressControlEvents) { return; }
                workingDrive.DenyTags = text;
                CommitDriveConfig();
            });
            XeUiKit.SmallButton(driveRawExprRow, 0.105f, TextManager.Get("xe.net.applyshort").Fallback("OK"), () =>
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
            int b1Btn = Math.Max(26, GUI.IntScale(36f));
            int b1Gap = XeUiKit.GapXs;
            busRoleRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.17f), busConfigGroup.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = false,
                AbsoluteSpacing = b1Gap
            };
            var row1 = busRoleRow;
            XeUiKit.FixedRowLabel(row1, XeUiKit.LabelColPx, b1Btn, "xe.bus.role", "Role");
            busRoleStorageBtn = XeUiKit.SquareIconButton(row1.RectTransform, b1Btn,
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.RoleStorage),
                TextManager.Get("xe.bus.role.storage").Fallback("Storage"),
                () => SetBusRole(XeBusRole.Storage),
                out busRoleStorageIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.72f);
            busRoleBufferBtn = XeUiKit.SquareIconButton(row1.RectTransform, b1Btn,
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.RoleBufferIn),
                TextManager.Get("xe.bus.role.bufferin").Fallback("Auto-Sort"),
                () => SetBusRole(XeBusRole.BufferIn),
                out busRoleBufferIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.72f);
            busRolePickupBtn = XeUiKit.SquareIconButton(row1.RectTransform, b1Btn,
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.RolePickupOut),
                TextManager.Get("xe.bus.role.pickupout").Fallback("Restock"),
                () => SetBusRole(XeBusRole.PickupOut),
                out busRolePickupIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.72f);

            busAccessDivider = XeUiKit.VDivider(row1.RectTransform);

            busAccessLabel = XeUiKit.FixedRowLabel(row1, Math.Max(50, GUI.IntScale(60f)), b1Btn, "xe.bus.access", "Access");
            busRwBtn = XeUiKit.SquareIconButton(row1.RectTransform, b1Btn,
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.AccessReadWrite),
                TextManager.Get("xe.bus.access.rw").Fallback("Read/Write"),
                () => SetBusAccess(XeAccessMode.ReadWrite),
                out busRwIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.74f);
            busRoBtn = XeUiKit.SquareIconButton(row1.RectTransform, b1Btn,
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.AccessReadOnly),
                TextManager.Get("xe.bus.access.ro").Fallback("Read-Only"),
                () => SetBusAccess(XeAccessMode.ReadOnly),
                out busRoIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.74f);
            busWoBtn = XeUiKit.SquareIconButton(row1.RectTransform, b1Btn,
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.AccessWriteOnly),
                TextManager.Get("xe.bus.access.wo").Fallback("Write-Only"),
                () => SetBusAccess(XeAccessMode.WriteOnly),
                out busWoIcon,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.74f);

            XeUiKit.VDivider(row1.RectTransform);

            XeUiKit.Stepper(row1.RectTransform, FormatPriorityBadge(0), b1Btn, Math.Max(68, GUI.IntScale(88f)),
                () => AdjustBusPriority(-1),
                () => AdjustBusPriority(1),
                out busPriorityLabel);

            // Conditional PickupOut flags strip (hidden for Storage / BufferIn to reclaim vertical height)
            busPickupFlagsRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.115f), busConfigGroup.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = false,
                AbsoluteSpacing = XeUiKit.GapMd,
                Visible = false,
                IgnoreLayoutGroups = true
            };
            new GUIFrame(new RectTransform(new Point(XeUiKit.LabelColPx, 1), busPickupFlagsRow.RectTransform, isFixedSize: true), style: null)
            {
                Color = Color.Transparent,
                CanBeFocused = false
            };

            busAutoReclaimTick = new GUITickBox(
                new RectTransform(new Point(Math.Max(92, GUI.IntScale(112f)), XeUiKit.BtnSm), busPickupFlagsRow.RectTransform, Anchor.CenterLeft, isFixedSize: true),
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
                new RectTransform(new Point(Math.Max(92, GUI.IntScale(112f)), XeUiKit.BtnSm), busPickupFlagsRow.RectTransform, Anchor.CenterLeft, isFixedSize: true),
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
            AttachDropZoneHighlight(busGhostZone, ChipAllowColor);

            // Row 4: Labeled host for Quota / Keep icon chip strips + fixed-square balance button
            busContextHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.30f), busConfigGroup.RectTransform), null)
            {
                CanBeFocused = false
            };

            int rowActionSz = XeUiKit.BtnMd;
            int quotaCopyW = Math.Max(56, GUI.IntScale(66f));
            int tickCompactW = Math.Max(68, GUI.IntScale(82f));

            busPickupRow = new GUILayoutGroup(new RectTransform(Vector2.One, busContextHost.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                AbsoluteSpacing = XeUiKit.GapSm,
                Visible = false,
                IgnoreLayoutGroups = true
            };
            XeUiKit.FixedRowLabel(busPickupRow, XeUiKit.LabelColPx, rowActionSz, "xe.ui.cabxe.mode.quota", "Stock Quota");
            busQuotaDropHost = new GUIFrame(new RectTransform(new Vector2(0.55f, 0.96f), busPickupRow.RectTransform), "InnerFrameDark")
            {
                OutlineColor = new Color(75, 160, 185, 160),
                CanBeFocused = false
            };
            busContextChipStrip = new GUIListBox(new RectTransform(new Vector2(0.98f, 0.92f), busQuotaDropHost.RectTransform, Anchor.Center), isHorizontal: true);
            XeRuleChipStrip.ConfigureHorizontalChipStrip(busContextChipStrip, spacing: 5);
            busQuotaHintLabel = new GUITextBlock(
                new RectTransform(new Vector2(0.94f, 0.90f), busQuotaDropHost.RectTransform, Anchor.Center),
                TextManager.Get("xe.bus.quota.drophint").Fallback("Drop item or click [+Quota] below"),
                DimHintColor,
                GUIStyle.SmallFont,
                Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            AttachDropZoneHighlight(busQuotaDropHost, XeRuleIconHelper.QuotaColor);

            var copyQuotaBtn = new GUIButton(
                new RectTransform(new Point(quotaCopyW, rowActionSz), busPickupRow.RectTransform, Anchor.CenterLeft, isFixedSize: true),
                TextManager.Get("xe.bus.copyquota").Fallback("From Cab"),
                Alignment.Center,
                "GUIButtonSmallFreeScale")
            {
                ToolTip = TextManager.Get("xe.bus.copyquota.tip"),
                OnClicked = (_, _) => { CopyQuotaFromSelectedBus(); return true; }
            };
            copyQuotaBtn.TextBlock.Padding = new Vector4(3, 0, 3, 0);
            copyQuotaBtn.TextBlock.AutoScaleHorizontal = true;

            XeUiKit.SquareIconButton(busPickupRow.RectTransform, rowActionSz, XeRuleIconHelper.GetBalanceIconSprite(),
                TextManager.Get("xe.bus.rebalance.tip").Fallback("Rebalance cabinet now"),
                () =>
                {
                    if (selectedKind == SourceKind.Bus && selectedEntityId != 0)
                    {
                        XeCommandBus.RequestRebalanceBus(selectedEntityId, Character.Controlled, terminalId);
                    }
                },
                out _,
                Color.White,
                iconScale: 0.72f);

            busCellsOnlyTick = new GUITickBox(
                new RectTransform(new Point(tickCompactW, XeUiKit.BtnSm), busPickupRow.RectTransform, Anchor.CenterLeft, isFixedSize: true),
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
                new RectTransform(new Point(tickCompactW, XeUiKit.BtnSm), busPickupRow.RectTransform, Anchor.CenterLeft, isFixedSize: true),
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
                AbsoluteSpacing = XeUiKit.GapSm,
                Visible = true,
                IgnoreLayoutGroups = false
            };
            XeUiKit.FixedRowLabel(busNonPickupHintRow, XeUiKit.LabelColPx, rowActionSz, "xe.bus.keeplist", "Keep List");
            busKeepDropHost = new GUIFrame(new RectTransform(new Vector2(0.73f, 0.96f), busNonPickupHintRow.RectTransform), "InnerFrameDark")
            {
                OutlineColor = new Color(185, 155, 80, 160),
                CanBeFocused = false
            };
            busKeepChipStrip = new GUIListBox(new RectTransform(new Vector2(0.98f, 0.94f), busKeepDropHost.RectTransform, Anchor.Center), isHorizontal: true);
            XeRuleChipStrip.ConfigureHorizontalChipStrip(busKeepChipStrip, spacing: 5);
            busKeepHintLabel = new GUITextBlock(
                new RectTransform(new Vector2(0.94f, 0.90f), busKeepDropHost.RectTransform, Anchor.Center),
                TextManager.Get("xe.bus.keep.drophint").Fallback("Drop item or click [+Keep] below"),
                DimHintColor,
                GUIStyle.SmallFont,
                Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            AttachDropZoneHighlight(busKeepDropHost, XeRuleIconHelper.KeepColor);

            XeUiKit.SquareIconButton(busNonPickupHintRow.RectTransform, rowActionSz, XeRuleIconHelper.GetBalanceIconSprite(),
                TextManager.Get("xe.bus.rebalance.tip").Fallback("Rebalance cabinet now"),
                () =>
                {
                    if (selectedKind == SourceKind.Bus && selectedEntityId != 0)
                    {
                        XeCommandBus.RequestRebalanceBus(selectedEntityId, Character.Controlled, terminalId);
                    }
                },
                out _,
                Color.White,
                iconScale: 0.72f);

            busInvertKeepTick = new GUITickBox(
                new RectTransform(new Point(Math.Max(74, GUI.IntScale(86f)), XeUiKit.BtnSm), busNonPickupHintRow.RectTransform, Anchor.CenterLeft, isFixedSize: true),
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
            XeUiKit.SmallButton(busRawExprRow, 0.085f, TextManager.Get("xe.net.applyshort").Fallback("OK"), () =>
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
            XeUiKit.RowLabel(chRow, 0.20f, "xe.bridge.channel", "Channel");
            XeUiKit.SmallButton(chRow, 0.12f, "-10", () => AdjustBridgeChannel(-10));
            XeUiKit.SmallButton(chRow, 0.11f, "-1", () => AdjustBridgeChannel(-1));
            bridgeChannelLabel = new GUITextBlock(new RectTransform(new Vector2(0.18f, 1f), chRow.RectTransform), FormatChannel(1), Color.LightCyan, GUIStyle.SmallFont, Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            XeUiKit.SmallButton(chRow, 0.11f, "+1", () => AdjustBridgeChannel(1));
            XeUiKit.SmallButton(chRow, 0.12f, "+10", () => AdjustBridgeChannel(10));
        }

        private GUIButton BuildCategoryChipsRow(GUILayoutGroup parent, float heightRatio, List<ChipControl> chipList, bool isBus)
        {
            chipList.Clear();
            int chipSz = Math.Max(26, GUI.IntScale(36f));
            var row = new GUILayoutGroup(new RectTransform(new Vector2(1f, heightRatio), parent.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = false,
                AbsoluteSpacing = XeUiKit.GapXs
            };

            // Replace blank spacer with crisp row label aligned with Policy / Role / Filter Rules.
            XeUiKit.FixedRowLabel(row, XeUiKit.LabelColPx, chipSz, "xe.ui.cats.short", "Categories");

            var defs = XeRuleIconHelper.QuickCategories;
            for (int i = 0; i < defs.Length; i++)
            {
                var def = defs[i];
                string tagVal = def.Tag;
                var sprite = XeRuleIconHelper.ResolveCategorySprite(def, out Color tint);
                var (frame, btn, icon) = XeUiKit.CategoryIconSlot(
                    row.RectTransform,
                    chipSz,
                    sprite,
                    tint,
                    XeRuleIconHelper.FormatCategoryTooltip(def, 0),
                    () => ToggleQuickCategoryTag(tagVal, isBus),
                    iconScale: 0.78f);
                chipList.Add(new ChipControl(def, frame, btn, icon));
            }

            XeUiKit.VDivider(row.RectTransform);

            var pencilBtn = XeUiKit.SquareIconButton(
                row.RectTransform,
                chipSz,
                XeRuleIconHelper.GetEditPencilSprite(),
                TextManager.Get("xe.ui.rawexpr.toggle.tip").Fallback("Toggle raw text expressions"),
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
                    NormalizeConfigGroupRowSizes(selectedKind == SourceKind.Bus && workingBus.Role == XeBusRole.PickupOut);
                    SyncConfigDrawerLayout();
                    lastDriveChipSig = string.Empty;
                    lastBusChipSig = string.Empty;
                    lastBusContextChipSig = string.Empty;
                    lastBusKeepChipSig = string.Empty;
                    if (selectedKind == SourceKind.Drive) { SyncDriveUiFromWorking(); }
                    else if (selectedKind == SourceKind.Bus) { SyncBusUiFromWorking(); }
                },
                out _,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.68f);
            pencilBtn.Selected = rawExprExpanded;

            XeUiKit.SquareTextButton(
                row.RectTransform,
                chipSz,
                "×",
                TextManager.Get("xe.net.tags.clear.tip"),
                () =>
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

            return pencilBtn;
        }

        private void NormalizeConfigGroupRowSizes(bool isPickup)
        {
            if (driveConfigGroup != null && driveConfigGroup.CountChildren >= 4)
            {
                if (rawExprExpanded)
                {
                    XeUiKit.NormalizeStretchWeights(
                        driveConfigGroup,
                        0.88f,
                        (driveConfigGroup.GetChild(0), 0.19f),
                        (driveConfigGroup.GetChild(1), 0.22f),
                        (driveConfigGroup.GetChild(2), 0.32f),
                        (driveConfigGroup.GetChild(3), 0.15f));
                }
                else
                {
                    XeUiKit.NormalizeStretchWeights(
                        driveConfigGroup,
                        0.96f,
                        (driveConfigGroup.GetChild(0), 0.20f),
                        (driveConfigGroup.GetChild(1), 0.26f),
                        (driveConfigGroup.GetChild(2), 0.46f),
                        (driveConfigGroup.GetChild(3), 0.15f));
                }
            }

            if (busConfigGroup != null && busConfigGroup.CountChildren >= 6)
            {
                if (isPickup && rawExprExpanded)
                {
                    XeUiKit.NormalizeStretchWeights(
                        busConfigGroup,
                        0.90f,
                        (busConfigGroup.GetChild(0), 0.13f),
                        (busConfigGroup.GetChild(1), 0.09f),
                        (busConfigGroup.GetChild(2), 0.14f),
                        (busConfigGroup.GetChild(3), 0.20f),
                        (busConfigGroup.GetChild(4), 0.20f),
                        (busConfigGroup.GetChild(5), 0.14f));
                }
                else if (isPickup)
                {
                    XeUiKit.NormalizeStretchWeights(
                        busConfigGroup,
                        0.96f,
                        (busConfigGroup.GetChild(0), 0.14f),
                        (busConfigGroup.GetChild(1), 0.10f),
                        (busConfigGroup.GetChild(2), 0.16f),
                        (busConfigGroup.GetChild(3), 0.26f),
                        (busConfigGroup.GetChild(4), 0.26f),
                        (busConfigGroup.GetChild(5), 0.14f));
                }
                else if (rawExprExpanded)
                {
                    XeUiKit.NormalizeStretchWeights(
                        busConfigGroup,
                        0.92f,
                        (busConfigGroup.GetChild(0), 0.14f),
                        (busConfigGroup.GetChild(1), 0.10f),
                        (busConfigGroup.GetChild(2), 0.15f),
                        (busConfigGroup.GetChild(3), 0.25f),
                        (busConfigGroup.GetChild(4), 0.25f),
                        (busConfigGroup.GetChild(5), 0.13f));
                }
                else
                {
                    XeUiKit.NormalizeStretchWeights(
                        busConfigGroup,
                        0.96f,
                        (busConfigGroup.GetChild(0), 0.14f),
                        (busConfigGroup.GetChild(1), 0.10f),
                        (busConfigGroup.GetChild(2), 0.16f),
                        (busConfigGroup.GetChild(3), 0.31f),
                        (busConfigGroup.GetChild(4), 0.33f),
                        (busConfigGroup.GetChild(5), 0.14f));
                }
            }
        }


        private static void AttachDropZoneHighlight(GUIFrame frame, Color accent)
        {
            if (frame == null) { return; }
            new GUICustomComponent(new RectTransform(Vector2.One, frame.RectTransform), (sb, comp) =>
            {
                if (!XeDragDropBridge.IsDraggingValidItem || comp.Rect.Width <= 8 || comp.Rect.Height <= 8) { return; }
                bool hovered = comp.Rect.Contains(PlayerInput.MousePosition);
                var rect = new Rectangle(comp.Rect.X + 1, comp.Rect.Y + 1, Math.Max(2, comp.Rect.Width - 2), Math.Max(2, comp.Rect.Height - 2));
                GUI.DrawRectangle(sb, rect, accent * (hovered ? 0.22f : 0.06f), isFilled: true);
                GUI.DrawRectangle(sb, rect, accent * (hovered ? 0.95f : 0.45f), isFilled: false, thickness: hovered ? 2.5f : 1.5f);
                if (hovered && GUIStyle.SmallFont != null)
                {
                    string hint = TextManager.Get("xe.display.picker.ghostrelease").Fallback("Release to add item").Value;
                    Vector2 sz = GUIStyle.SmallFont.MeasureString(hint);
                    int pw = (int)sz.X + 16;
                    int ph = (int)sz.Y + 6;
                    var pill = new Rectangle(rect.Center.X - pw / 2, rect.Center.Y - ph / 2, pw, ph);
                    GUI.DrawRectangle(sb, pill, new Color(14, 20, 22, 232), isFilled: true);
                    GUI.DrawRectangle(sb, pill, accent * 0.85f, isFilled: false, thickness: 1f);
                    GUIStyle.SmallFont.DrawString(sb, hint, new Vector2(pill.X + 8, pill.Y + 3), Color.White);
                }
            })
            {
                CanBeFocused = false,
                IgnoreLayoutGroups = true
            };
        }

        private static GUIFrame BuildVisualFilterStrip(GUILayoutGroup parent, float heightRatio, out GUIListBox chipStrip, out GUITextBlock hintLabel)
        {
            var stripRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, heightRatio), parent.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                AbsoluteSpacing = XeUiKit.GapSm
            };
            XeUiKit.FixedRowLabel(stripRow, XeUiKit.LabelColPx, XeUiKit.BtnMd, "xe.bus.filterstrip.label", "Filter");
            var frame = new GUIFrame(new RectTransform(new Vector2(0.86f, 0.96f), stripRow.RectTransform), "InnerFrameDark")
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
            XeUiKit.FlushLayout(tagSwapPopover, commitVisible: true);
        }
    }
}
#endif
