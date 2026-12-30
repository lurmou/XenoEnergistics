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
        private static readonly Color HeaderAccentColor = XeUiPalette.TextCyan;
        private static readonly Color DimHintColor = XeUiPalette.TextMutedGray;
        private static readonly Color UnlinkTextColor = XeUiPalette.WithAlpha(XeUiPalette.StatusOrange, 255);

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
        private GUIButton? busAllowLockedBtn;
        private GUIImage? busAllowLockedIcon;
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
            refreshBtn = XeUiKit.Init(XeUiKit.CreateButton(
                new RectTransform(new Vector2(0.90f, 0.90f), hdrFrame.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                string.Empty,
                Alignment.Center,
                "GUIButtonRefresh"), _w =>
            {
                _w.ToolTip = TextManager.Get("xe.ui.refresh").Fallback("Refresh");
                _w.OnClicked = (_, _) =>
                {
                    RequestDirectory();
                    return true;
                };
            });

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

            roomFilterClearBtn = XeUiKit.Init(XeUiKit.CreateButton(
                new RectTransform(new Point(XeUiKit.BtnSm, XeUiKit.BtnSm), roomFilterHost.RectTransform, Anchor.CenterRight, isFixedSize: true),
                string.Empty,
                Alignment.Center,
                "GUICancelButton"), _w =>
            {
                _w.Visible = false;
                _w.IgnoreLayoutGroups = true;
                _w.ToolTip = TextManager.Get("xe.net.room.clear.tip").Fallback("Clear room filter and show all rooms");
                _w.OnClicked = (_, _) =>
                {
                    ApplyRoomFilter(string.Empty, closePopover: true);
                    return true;
                };
            });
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
            sourceListBox = XeUiKit.Init(XeUiKit.CreateListBox(new RectTransform(new Vector2(0.98f, 0.97f), listHost.RectTransform, Anchor.Center), isHorizontal: false), _w =>
            {
                _w.ScrollBarVisible = true;
                _w.AutoHideScrollBar = false;
                _w.KeepSpaceForScrollBar = true;
                _w.Spacing = 4;
                _w.OnSelected = (component, userData) =>
                {
                    if (userData is not SourceSelection sel || sel.Kind == SourceKind.None)
                    {
                        return false;
                    }
                    SelectSource(sel.Kind, sel.EntityId);
                    return true;
                };
            });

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
                iconTint: XeUiPalette.TextIceBright,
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
                Color = XeUiPalette.WithAlpha(XeUiPalette.PanelOverlay, 190),
                OutlineColor = XeUiPalette.WithAlpha(XeUiPalette.Divider, 140),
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
                Color = XeUiPalette.WithAlpha(XeUiPalette.PanelDark, 160),
                CanBeFocused = false
            };
            detailsListBox = XeUiKit.Init(XeUiKit.CreateListBox(new RectTransform(new Vector2(0.99f, 0.98f), detailListHost.RectTransform, Anchor.Center), isHorizontal: false), _w =>
            {
                _w.ScrollBarVisible = true;
                _w.AutoHideScrollBar = true;
                _w.KeepSpaceForScrollBar = true;
                _w.Spacing = 4;
            });
        }
    }
}
#endif
