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

        private readonly struct ChipControl
        {
            public readonly string Tag;
            public readonly GUIButton Button;

            public ChipControl(string tag, GUIButton button)
            {
                Tag = tag;
                Button = button;
            }
        }

        private static readonly (string Tag, string Key, string Fallback)[] QuickCategoryDefs =
        {
            ("medical", "xe.cat.medical", "Medical"),
            ("ammobox", "xe.cat.ammobox", "Ammo"),
            ("fuel", "xe.cat.fuel", "Fuel"),
            ("material", "xe.cat.material", "Material"),
            ("diving", "xe.cat.diving", "Diving"),
            ("weapon", "xe.cat.weapon", "Weapon"),
            ("tool", "xe.cat.tool", "Tool"),
            ("electrical", "xe.cat.electrical", "Electrical")
        };

        private static readonly Color ChipAllowColor = new(120, 235, 155);
        private static readonly Color ChipDenyColor = new(245, 175, 85);
        private static readonly Color HeaderAccentColor = new(135, 220, 235);
        private static readonly Color DimHintColor = new(150, 175, 185);
        private static readonly Color UnlinkTextColor = new(255, 145, 130);

        private readonly ushort terminalId;
        private readonly List<ChipControl> driveChips = new();
        private readonly List<ChipControl> busChips = new();

        private XeNetGridDirectorySync? currentDirectory;
        private bool directoryRequested;
        private double nextAutoRefreshTime;
        private double nextLiveDetailsPollTime;
        private string lastLeftListSignature = string.Empty;
        private string lastDetailsSignature = string.Empty;

        private SourceKind selectedKind = SourceKind.None;
        private ushort selectedEntityId;
        private bool suppressControlEvents;
        private bool tagClickAddsToDeny;
        private bool radarExpanded;

        private XeDriveConfig workingDrive = new();
        private XeDriveConfig committedDrive = new();
        private XeBusConfig workingBus = new();
        private XeBusConfig committedBus = new();
        private int workingBridgeChannel = 1;

        // Left column widgets
        private GUIListBox? sourceListBox;
        private GUIButton? refreshBtn;
        private GUIButton? linkAllBtn;
        private GUIButton? unlinkAllBtn;
        private GUIButton? importAllBtn;

        // Right header widgets
        private GUITextBlock? selectedTitleLabel;
        private GUIButton? radarToggleBtn;
        private GUIButton? headerLocateBtn;
        private GUIButton? headerAutoZoneBtn;
        private GUIButton? headerUnlinkBtn;

        // Right config card widgets
        private GUITextBlock? emptyPromptLabel;
        private GUILayoutGroup? activeConfigCol;
        private GUITextBlock? configSummaryLabel;

        // Drive editor group
        private GUILayoutGroup? driveConfigGroup;
        private GUIButton? driveLockersFirstBtn;
        private GUIButton? driveBalancedBtn;
        private GUIButton? driveDisksFirstBtn;
        private GUITextBlock? drivePriorityLabel;
        private GUIButton? driveRwBtn;
        private GUIButton? driveRoBtn;
        private GUIButton? driveTagTargetBtn;
        private GUITextBox? driveAllowBox;
        private GUITextBox? driveDenyBox;
        private GUIFrame? driveGhostZone;

        // Bus editor group
        private GUILayoutGroup? busConfigGroup;
        private GUIButton? busRoleStorageBtn;
        private GUIButton? busRoleBufferBtn;
        private GUIButton? busRolePickupBtn;
        private GUITextBlock? busPriorityLabel;
        private GUIButton? busRwBtn;
        private GUIButton? busRoBtn;
        private GUIButton? busWoBtn;
        private GUITickBox? busEvictEmptyTick;
        private GUIButton? busTagTargetBtn;
        private GUITextBox? busAllowBox;
        private GUITextBox? busDenyBox;
        private GUILayoutGroup? busPickupRow;
        private GUITextBox? busStockQuotaBox;
        private GUITickBox? busAutoCraftTick;
        private GUILayoutGroup? busNonPickupHintRow;
        private GUIFrame? busGhostZone;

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
            var mainRow = new GUILayoutGroup(new RectTransform(Vector2.One, root.RectTransform), isHorizontal: true, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.014f
            };

            BuildLeftPanel(mainRow);
            BuildRightPanel(mainRow);
            SyncEditorVisibility();
        }

        private void BuildLeftPanel(GUILayoutGroup mainRow)
        {
            var leftCard = new GUIFrame(new RectTransform(new Vector2(0.36f, 1f), mainRow.RectTransform), "InnerFrameDark");
            var leftCol = new GUILayoutGroup(new RectTransform(new Vector2(0.95f, 0.96f), leftCard.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };

            // Header row: title + Refresh
            var hdrRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.065f), leftCol.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            new GUITextBlock(
                new RectTransform(new Vector2(0.68f, 1f), hdrRow.RectTransform),
                TextManager.Get("xe.tab.network").Fallback("Drives & Buses"),
                HeaderAccentColor,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            refreshBtn = new GUIButton(
                new RectTransform(new Vector2(0.30f, 1f), hdrRow.RectTransform),
                TextManager.Get("xe.ui.refresh").Fallback("Refresh"),
                Alignment.Center,
                "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    RequestDirectory();
                    return true;
                }
            };
            refreshBtn.TextBlock.AutoScaleHorizontal = true;

            // Grouped source list
            var listHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.78f), leftCol.RectTransform), "InnerFrameDark");
            sourceListBox = new GUIListBox(new RectTransform(new Vector2(0.98f, 0.97f), listHost.RectTransform, Anchor.Center), isHorizontal: false)
            {
                ScrollBarVisible = true,
                AutoHideScrollBar = false,
                KeepSpaceForScrollBar = true,
                Spacing = 2,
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

            // Bottom bulk operations (2 rows)
            var bulkCol = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.125f), leftCol.RectTransform), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.08f
            };

            var linkRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.46f), bulkCol.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            linkAllBtn = new GUIButton(
                new RectTransform(new Vector2(0.61f, 1f), linkRow.RectTransform),
                TextManager.Get("xe.net.linkallcabs").Fallback("Link All Containers"),
                Alignment.Center,
                "GUIButtonSmall")
            {
                TextColor = ChipAllowColor,
                ToolTip = TextManager.Get("xe.net.linkallcabs.tip"),
                OnClicked = (_, _) =>
                {
                    CommitPendingTextEdits();
                    XeCommandBus.RequestBulkContainerLink(terminalId, true, Character.Controlled);
                    return true;
                }
            };
            linkAllBtn.TextBlock.AutoScaleHorizontal = true;

            unlinkAllBtn = new GUIButton(
                new RectTransform(new Vector2(0.37f, 1f), linkRow.RectTransform),
                TextManager.Get("xe.net.unlinkallcabs").Fallback("Unlink All"),
                Alignment.Center,
                "GUIButtonSmall")
            {
                TextColor = ChipDenyColor,
                ToolTip = TextManager.Get("xe.net.unlinkallcabs.tip"),
                OnClicked = (_, _) =>
                {
                    CommitPendingTextEdits();
                    XeCommandBus.RequestBulkContainerLink(terminalId, false, Character.Controlled);
                    return true;
                }
            };
            unlinkAllBtn.TextBlock.AutoScaleHorizontal = true;

            importAllBtn = new GUIButton(
                new RectTransform(new Vector2(1f, 0.46f), bulkCol.RectTransform),
                TextManager.Get("xe.ui.importtodrives").Fallback("Import Sub Containers to Drives"),
                Alignment.Center,
                "GUIButtonSmall")
            {
                ToolTip = TextManager.Get("xe.ui.importtodrives.tip"),
                OnClicked = (_, _) =>
                {
                    CommitPendingTextEdits();
                    XeCommandBus.RequestImportCabinetsToDrives(terminalId, Character.Controlled);
                    return true;
                }
            };
            importAllBtn.TextBlock.AutoScaleHorizontal = true;
        }

        private void BuildRightPanel(GUILayoutGroup mainRow)
        {
            var rightCol = new GUILayoutGroup(new RectTransform(new Vector2(0.625f, 1f), mainRow.RectTransform), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.014f
            };

            // 1) Top selected entity header bar (0.068f)
            var hdrFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.068f), rightCol.RectTransform), "InnerFrameDark");
            var hdrRow = new GUILayoutGroup(new RectTransform(new Vector2(0.97f, 0.86f), hdrFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };

            selectedTitleLabel = new GUITextBlock(
                new RectTransform(new Vector2(0.49f, 1f), hdrRow.RectTransform),
                TextManager.Get("xe.bus.title").Fallback("Storage & Drives"),
                HeaderAccentColor,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var hdrActions = new GUIFrame(new RectTransform(new Vector2(0.495f, 1f), hdrRow.RectTransform), null)
            {
                CanBeFocused = false
            };

            radarToggleBtn = new GUIButton(
                new RectTransform(new Vector2(0.22f, 1f), hdrActions.RectTransform),
                TextManager.Get("xe.net.radar").Fallback("Radar"),
                Alignment.Center,
                "GUIButtonSmall")
            {
                ToolTip = TextManager.Get("xe.minimap.title"),
                OnClicked = (_, _) =>
                {
                    radarExpanded = !radarExpanded;
                    SyncBottomDetailsLayout();
                    return true;
                }
            };
            radarToggleBtn.TextBlock.AutoScaleHorizontal = true;

            headerLocateBtn = new GUIButton(
                new RectTransform(new Vector2(0.22f, 1f), hdrActions.RectTransform),
                TextManager.Get("xe.ui.locate").Fallback("Locate"),
                Alignment.Center,
                "GUIButtonSmall")
            {
                ToolTip = TextManager.Get("xe.tip.locate"),
                OnClicked = (_, _) =>
                {
                    LocateSelectedEntity();
                    return true;
                }
            };
            headerLocateBtn.TextBlock.AutoScaleHorizontal = true;
            XeCabinetLocatorOverlay.AttachHoldPan(
                headerLocateBtn,
                () => selectedKind == SourceKind.Drive || selectedKind == SourceKind.Bus || selectedKind == SourceKind.WirelessAp || selectedKind == SourceKind.WirelessBridge ? selectedEntityId : (ushort)0,
                () => selectedTitleLabel?.Text.SanitizedValue ?? string.Empty);

            headerAutoZoneBtn = new GUIButton(
                new RectTransform(new Vector2(0.31f, 1f), hdrActions.RectTransform),
                TextManager.Get("xe.net.autozone.short").Fallback("Auto-Zone"),
                Alignment.Center,
                "GUIButtonSmall")
            {
                ToolTip = TextManager.Get("xe.bus.autozone"),
                OnClicked = (_, _) =>
                {
                    if (selectedKind == SourceKind.Bus && selectedEntityId != 0)
                    {
                        CommitPendingTextEdits();
                        XeCommandBus.RequestAutoZoneBus(selectedEntityId, Character.Controlled, terminalId);
                    }
                    return true;
                }
            };
            headerAutoZoneBtn.TextBlock.AutoScaleHorizontal = true;

            headerUnlinkBtn = new GUIButton(
                new RectTransform(new Vector2(0.20f, 1f), hdrActions.RectTransform),
                TextManager.Get("xe.net.unlinkshort").Fallback("Unlink"),
                Alignment.Center,
                "GUIButtonSmall")
            {
                TextColor = UnlinkTextColor,
                ToolTip = TextManager.Get("xe.net.unlinkcabinet"),
                OnClicked = (_, _) =>
                {
                    UnlinkSelectedBus();
                    return true;
                }
            };
            headerUnlinkBtn.TextBlock.AutoScaleHorizontal = true;

            // 2) Inspector rule configuration card (0.415f)
            var configFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.415f), rightCol.RectTransform), "InnerFrameDark");

            emptyPromptLabel = new GUITextBlock(
                new RectTransform(new Vector2(0.90f, 0.80f), configFrame.RectTransform, Anchor.Center),
                TextManager.Get("xe.ui.selectbusprompt").Fallback("Select an ME Drive or Linked Container on the left to configure."),
                DimHintColor,
                GUIStyle.SmallFont,
                Alignment.Center,
                wrap: true)
            {
                CanBeFocused = false
            };

            activeConfigCol = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.93f), configFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f,
                Visible = false
            };

            var summaryStrip = new GUIFrame(new RectTransform(new Vector2(1f, 0.125f), activeConfigCol.RectTransform), null)
            {
                Color = new Color(14, 24, 28, 190),
                OutlineColor = new Color(55, 95, 108, 140),
                CanBeFocused = false
            };
            configSummaryLabel = new GUITextBlock(
                new RectTransform(new Vector2(0.97f, 0.92f), summaryStrip.RectTransform, Anchor.Center),
                string.Empty,
                GUIStyle.TextColorBright,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var editorHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.855f), activeConfigCol.RectTransform), null)
            {
                CanBeFocused = false
            };
            BuildDriveEditor(editorHost);
            BuildBusEditor(editorHost);
            BuildBridgeEditor(editorHost);

            // 3) Bottom detail gauge / live contents card (0.489f)
            var detailFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.489f), rightCol.RectTransform), "InnerFrameDark");
            var detailCol = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.94f), detailFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.018f
            };

            detailsHeaderLabel = new GUITextBlock(
                new RectTransform(new Vector2(1f, 0.095f), detailCol.RectTransform),
                TextManager.Get("xe.ui.networkhint").Fallback("Real-Time Storage Details"),
                HeaderAccentColor,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var detailBodyHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.885f), detailCol.RectTransform), null)
            {
                CanBeFocused = false
            };

            minimapWidget = new XeSubmarineMinimapWidget(terminalId);
            minimapWidget.OnBeaconClicked = entityId => LocateEntityById(entityId);
            minimapWidget.Build(detailBodyHost, 0.48f);
            minimapWidget.Visible = false;

            var detailListHost = new GUIFrame(new RectTransform(Vector2.One, detailBodyHost.RectTransform, Anchor.BottomCenter), null)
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

        private void BuildDriveEditor(GUIFrame parent)
        {
            driveConfigGroup = new GUILayoutGroup(new RectTransform(Vector2.One, parent.RectTransform), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.04f,
                Visible = false
            };

            // Row 1: Drive policy presets + priority stepper + RW/RO access
            var row1 = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.22f), driveConfigGroup.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.006f
            };
            CreateRowLabel(row1, 0.115f, "xe.net.drive.presets", "Policy");

            driveLockersFirstBtn = CreateCompactButton(row1, 0.165f, "xe.drive.preset.lockersfirst", "Lockers P-1", () =>
            {
                workingDrive.Priority = -1;
                workingDrive.AccessMode = XeAccessMode.ReadWrite;
                CommitDriveConfig();
            });
            driveBalancedBtn = CreateCompactButton(row1, 0.095f, "", "P0", () =>
            {
                workingDrive.Priority = 0;
                workingDrive.AccessMode = XeAccessMode.ReadWrite;
                CommitDriveConfig();
            });
            driveDisksFirstBtn = CreateCompactButton(row1, 0.165f, "xe.drive.preset.disksfirst", "Disks P+1", () =>
            {
                workingDrive.Priority = 1;
                workingDrive.AccessMode = XeAccessMode.ReadWrite;
                CommitDriveConfig();
            });

            CreateCompactButton(row1, 0.052f, "", "-", () => AdjustDrivePriority(-1));
            drivePriorityLabel = new GUITextBlock(new RectTransform(new Vector2(0.07f, 1f), row1.RectTransform), "P0", GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            CreateCompactButton(row1, 0.052f, "", "+", () => AdjustDrivePriority(1));

            driveRwBtn = CreateCompactButton(row1, 0.118f, "xe.bus.access.rw", "RW", () =>
            {
                workingDrive.AccessMode = XeAccessMode.ReadWrite;
                CommitDriveConfig();
            });
            driveRoBtn = CreateCompactButton(row1, 0.118f, "xe.bus.access.ro", "RO", () =>
            {
                workingDrive.AccessMode = XeAccessMode.ReadOnly;
                CommitDriveConfig();
            });

            // Row 2: Quick category chips + Allow/Deny mode switch + Clear
            driveTagTargetBtn = BuildCategoryChipsRow(driveConfigGroup, 0.22f, driveChips, isBus: false);

            // Row 3: Allow / Deny side-by-side + inline OK
            var row3 = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.22f), driveConfigGroup.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.008f
            };
            CreateRowLabel(row3, 0.09f, "xe.bus.allowtags", "Allow");
            driveAllowBox = CreateAutoCommitTextBox(row3, 0.33f, "xe.bus.tagexpr.tip", text =>
            {
                if (suppressControlEvents) { return; }
                workingDrive.AllowTags = text;
                CommitDriveConfig();
            });
            CreateRowLabel(row3, 0.09f, "xe.bus.denytags", "Deny");
            driveDenyBox = CreateAutoCommitTextBox(row3, 0.33f, "xe.bus.tagexpr.tip", text =>
            {
                if (suppressControlEvents) { return; }
                workingDrive.DenyTags = text;
                CommitDriveConfig();
            });
            CreateCompactButton(row3, 0.105f, "xe.net.applyshort", "OK", () =>
            {
                if (driveAllowBox != null) { workingDrive.AllowTags = driveAllowBox.Text ?? string.Empty; }
                if (driveDenyBox != null) { workingDrive.DenyTags = driveDenyBox.Text ?? string.Empty; }
                CommitDriveConfig();
            });

            // Row 4: Ghost drop zone for dragging any item to pick its tag
            driveGhostZone = BuildGhostDropZone(driveConfigGroup, 0.22f);
        }

        private void BuildBusEditor(GUIFrame parent)
        {
            busConfigGroup = new GUILayoutGroup(new RectTransform(Vector2.One, parent.RectTransform), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f,
                Visible = false
            };

            // Row 1: Role + Priority stepper
            var row1 = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.15f), busConfigGroup.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.008f
            };
            CreateRowLabel(row1, 0.08f, "xe.bus.role", "Role");
            busRoleStorageBtn = CreateCompactButton(row1, 0.18f, "xe.bus.role.storage", "Storage", () => SetBusRole(XeBusRole.Storage));
            busRoleBufferBtn = CreateCompactButton(row1, 0.21f, "xe.bus.role.bufferin", "Auto-Sort", () => SetBusRole(XeBusRole.BufferIn));
            busRolePickupBtn = CreateCompactButton(row1, 0.19f, "xe.bus.role.pickupout", "Pickup Out", () => SetBusRole(XeBusRole.PickupOut));

            CreateRowLabel(row1, 0.085f, "xe.net.priorityshort", "Pri");
            CreateCompactButton(row1, 0.055f, "", "-", () => AdjustBusPriority(-1));
            busPriorityLabel = new GUITextBlock(new RectTransform(new Vector2(0.075f, 1f), row1.RectTransform), "P0", GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            CreateCompactButton(row1, 0.055f, "", "+", () => AdjustBusPriority(1));

            // Row 2: Access mode + Evict 0% empty checkbox
            var row2 = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.15f), busConfigGroup.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.01f
            };
            CreateRowLabel(row2, 0.08f, "xe.bus.access", "Access");
            busRwBtn = CreateCompactButton(row2, 0.165f, "xe.bus.access.rw", "RW", () => SetBusAccess(XeAccessMode.ReadWrite));
            busRoBtn = CreateCompactButton(row2, 0.165f, "xe.bus.access.ro", "RO", () => SetBusAccess(XeAccessMode.ReadOnly));
            busWoBtn = CreateCompactButton(row2, 0.165f, "xe.bus.access.wo", "WO", () => SetBusAccess(XeAccessMode.WriteOnly));

            busEvictEmptyTick = new GUITickBox(
                new RectTransform(new Vector2(0.38f, 1f), row2.RectTransform),
                TextManager.Get("xe.bus.evictempty").Fallback("Evict 0% Empty"),
                GUIStyle.SmallFont)
            {
                OnSelected = tb =>
                {
                    if (suppressControlEvents) { return true; }
                    workingBus.EvictEmptyItems = tb.Selected;
                    CommitBusConfig();
                    return true;
                }
            };
            busEvictEmptyTick.TextBlock.AutoScaleHorizontal = true;

            // Row 3: Quick category chips + Allow/Deny mode switch + Clear
            busTagTargetBtn = BuildCategoryChipsRow(busConfigGroup, 0.15f, busChips, isBus: true);

            // Row 4: Allow / Deny side-by-side + inline OK
            var row4 = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.15f), busConfigGroup.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.008f
            };
            CreateRowLabel(row4, 0.09f, "xe.bus.allowtags", "Allow");
            busAllowBox = CreateAutoCommitTextBox(row4, 0.33f, "xe.bus.tagexpr.tip", text =>
            {
                if (suppressControlEvents) { return; }
                workingBus.AllowTags = text;
                CommitBusConfig();
            });
            CreateRowLabel(row4, 0.09f, "xe.bus.denytags", "Deny");
            busDenyBox = CreateAutoCommitTextBox(row4, 0.33f, "xe.bus.tagexpr.tip", text =>
            {
                if (suppressControlEvents) { return; }
                workingBus.DenyTags = text;
                CommitBusConfig();
            });
            CreateCompactButton(row4, 0.105f, "xe.net.applyshort", "OK", () =>
            {
                if (busAllowBox != null) { workingBus.AllowTags = busAllowBox.Text ?? string.Empty; }
                if (busDenyBox != null) { workingBus.DenyTags = busDenyBox.Text ?? string.Empty; }
                CommitBusConfig();
            });

            // Row 5: Plain host so PickupOut controls & tip never compete in Stretch
            var busContextHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.15f), busConfigGroup.RectTransform), null)
            {
                CanBeFocused = false
            };

            busPickupRow = new GUILayoutGroup(new RectTransform(Vector2.One, busContextHost.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.008f,
                Visible = false
            };
            CreateRowLabel(busPickupRow, 0.08f, "xe.bus.stockquota", "Quota");
            busStockQuotaBox = CreateAutoCommitTextBox(busPickupRow, 0.38f, "xe.bus.stockquota", text =>
            {
                if (suppressControlEvents) { return; }
                workingBus.StockQuota = text;
                CommitBusConfig();
            });
            CreateCompactButton(busPickupRow, 0.085f, "xe.net.applyshort", "OK", () =>
            {
                if (busStockQuotaBox != null) { workingBus.StockQuota = busStockQuotaBox.Text ?? string.Empty; }
                CommitBusConfig();
            });
            var copyQuotaBtn = CreateCompactButton(busPickupRow, 0.165f, "xe.bus.copyquota", "From Cab", CopyQuotaFromSelectedBus);
            copyQuotaBtn.ToolTip = TextManager.Get("xe.bus.copyquota.tip");

            busAutoCraftTick = new GUITickBox(
                new RectTransform(new Vector2(0.25f, 1f), busPickupRow.RectTransform),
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
                Visible = true
            };
            new GUITextBlock(
                new RectTransform(Vector2.One, busNonPickupHintRow.RectTransform),
                TextManager.Get("xe.net.pickuphint").Fallback("Tip: Switch role to Pickup Out to configure supply quotas and auto-crafting"),
                DimHintColor,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            // Row 6: Ghost drop zone
            busGhostZone = BuildGhostDropZone(busConfigGroup, 0.15f);
        }

        private void BuildBridgeEditor(GUIFrame parent)
        {
            bridgeConfigGroup = new GUILayoutGroup(new RectTransform(Vector2.One, parent.RectTransform), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.04f,
                Visible = false
            };

            var chRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.24f), bridgeConfigGroup.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            CreateRowLabel(chRow, 0.20f, "xe.bridge.channel", "Channel");
            CreateCompactButton(chRow, 0.12f, "", "-10", () => AdjustBridgeChannel(-10));
            CreateCompactButton(chRow, 0.11f, "", "-1", () => AdjustBridgeChannel(-1));
            bridgeChannelLabel = new GUITextBlock(new RectTransform(new Vector2(0.18f, 1f), chRow.RectTransform), "CH 01", Color.LightCyan, GUIStyle.SmallFont, Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            CreateCompactButton(chRow, 0.11f, "", "+1", () => AdjustBridgeChannel(1));
            CreateCompactButton(chRow, 0.12f, "", "+10", () => AdjustBridgeChannel(10));
        }

        private GUIButton BuildCategoryChipsRow(GUILayoutGroup parent, float heightRatio, List<ChipControl> chipList, bool isBus)
        {
            var row = new GUILayoutGroup(new RectTransform(new Vector2(1f, heightRatio), parent.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.005f
            };

            var modeBtn = new GUIButton(
                new RectTransform(new Vector2(0.165f, 1f), row.RectTransform),
                TextManager.Get("xe.net.tags.modeallow").Fallback("Click->Allow"),
                Alignment.Center,
                "GUIButtonSmall")
            {
                TextColor = ChipAllowColor,
                OnClicked = (_, _) =>
                {
                    tagClickAddsToDeny = !tagClickAddsToDeny;
                    UpdateTagTargetButtonVisuals();
                    return true;
                }
            };
            modeBtn.TextBlock.AutoScaleHorizontal = true;

            float chipW = 0.704f / QuickCategoryDefs.Length;
            for (int i = 0; i < QuickCategoryDefs.Length; i++)
            {
                var def = QuickCategoryDefs[i];
                string tagVal = def.Tag;
                var chipBtn = CreateCompactButton(row, chipW, def.Key, def.Fallback, () => ToggleQuickCategoryTag(tagVal, isBus));
                chipList.Add(new ChipControl(tagVal, chipBtn));
            }

            var clearBtn = CreateCompactButton(row, 0.085f, "xe.net.tags.clear", "Clear", () =>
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

            return modeBtn;
        }

        private GUIFrame BuildGhostDropZone(GUILayoutGroup parent, float heightRatio)
        {
            var frame = new GUIFrame(new RectTransform(new Vector2(1f, heightRatio), parent.RectTransform), "InnerFrameDark")
            {
                OutlineColor = new Color(70, 130, 145, 160),
                CanBeFocused = false
            };
            new GUITextBlock(
                new RectTransform(new Vector2(0.96f, 0.88f), frame.RectTransform, Anchor.Center),
                TextManager.Get("xe.bus.ghosttags.hint").Fallback("Drop Item -> Pick Tag"),
                DimHintColor,
                GUIStyle.SmallFont,
                Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            return frame;
        }

        public void OnTabActivated()
        {
            if (!directoryRequested)
            {
                RequestDirectory();
            }
            nextAutoRefreshTime = Timing.TotalTime + 0.5;
            nextLiveDetailsPollTime = 0.0;
        }

        public void ApplyDirectory(XeNetGridDirectorySync directory)
        {
            currentDirectory = directory;
            EnsureValidSelection(directory);
            RebuildLeftList(force: true);
            LoadSelectedControlsFromDirectory();
            RebuildDetailsPane(force: true);
        }

        public void RefreshIfNeeded()
        {
            if (XeDragDropBridge.IsDraggingValidItem)
            {
                if (selectedKind == SourceKind.Drive && driveGhostZone != null && driveGhostZone.Visible && driveGhostZone.Rect.Width > 0)
                {
                    XeDragDropBridge.SetActiveGhostDropZone(driveGhostZone.Rect, OnItemDroppedToTagPicker);
                }
                else if (selectedKind == SourceKind.Bus && busGhostZone != null && busGhostZone.Visible && busGhostZone.Rect.Width > 0)
                {
                    XeDragDropBridge.SetActiveGhostDropZone(busGhostZone.Rect, OnItemDroppedToTagPicker);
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
            LoadSelectedControlsFromDirectory();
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
                if (!string.Equals(allow, committedBus.AllowTags, StringComparison.Ordinal) ||
                    !string.Equals(deny, committedBus.DenyTags, StringComparison.Ordinal) ||
                    !string.Equals(quota, committedBus.StockQuota, StringComparison.Ordinal))
                {
                    workingBus.AllowTags = allow;
                    workingBus.DenyTags = deny;
                    workingBus.StockQuota = quota;
                    CommitBusConfig();
                }
            }
        }

        private void RebuildLeftList(bool force)
        {
            if (sourceListBox == null || !currentDirectory.HasValue) { return; }
            var dir = currentDirectory.Value;

            var sb = new StringBuilder(256);
            sb.Append(selectedKind).Append(':').Append(selectedEntityId).Append('|');

            var drives = dir.Drives ?? Array.Empty<XeNetDriveDirectoryEntry>();
            for (int i = 0; i < drives.Length; i++)
            {
                var d = drives[i];
                GetDriveSlotUsage(d, out int occupied, out int cap);
                sb.Append('D').Append(d.DriveId).Append(':').Append(d.Priority).Append(':').Append((int)d.AccessMode)
                  .Append(':').Append(occupied).Append('/').Append(cap).Append(';');
            }

            var buses = dir.Buses ?? Array.Empty<XeNetBusDirectoryEntry>();
            for (int i = 0; i < buses.Length; i++)
            {
                var b = buses[i];
                GetBusSlotSummary(b, out int usedSlots, out int totalSlots);
                sb.Append('B').Append(b.BusId).Append(':').Append(b.Priority).Append(':').Append((int)b.Role)
                  .Append(':').Append((int)b.AccessMode).Append(':').Append(usedSlots).Append('/').Append(totalSlots).Append(';');
            }

            var virt = dir.VirtualContainerIds ?? Array.Empty<ushort>();
            var aps = dir.WirelessApIds ?? Array.Empty<ushort>();
            var bridges = dir.WirelessBridges ?? Array.Empty<XeNetWirelessBridgeEntry>();
            sb.Append('V').Append(virt.Length).Append('A').Append(aps.Length).Append('R').Append(bridges.Length);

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

            sourceListBox.ClearChildren();
            int listWidth = Math.Max(180, sourceListBox.Content.Rect.Width - 8);
            GUIComponent? toSelect = null;

            // Section 1: ME Drives
            AddLeftSectionHeader(
                TextManager.GetWithVariable("xe.net.sec.drives", "%1", drives.Length.ToString(CultureInfo.InvariantCulture))
                    .Fallback($"-- ME Drives ({drives.Length}) --").Value,
                listWidth);

            for (int i = 0; i < drives.Length; i++)
            {
                var d = drives[i];
                string devName = GetEntityName(d.DriveId, "XE ME Drive");
                string room = GetRoomName(d.DriveId);
                GetDriveSlotUsage(d, out int occupied, out int cap);
                string accessStr = d.AccessMode == XeAccessMode.ReadOnly ? "RO" : "RW";
                string label = $"{devName} · {room}  [P{FormatSignedPriority(d.Priority)}·{accessStr} · {occupied}/{cap}]";
                Color rowColor = d.AccessMode == XeAccessMode.ReadOnly
                    ? new Color(235, 185, 110)
                    : (d.Priority > 0 ? Color.LightGoldenrodYellow : Color.LightCyan);

                var btn = AddLeftItemRow(label, rowColor, new SourceSelection(SourceKind.Drive, d.DriveId), listWidth, 34);
                if (selectedKind == SourceKind.Drive && selectedEntityId == d.DriveId)
                {
                    toSelect = btn;
                }
            }

            // Section 2: Linked Containers / Buses
            AddLeftSectionHeader(
                TextManager.GetWithVariable("xe.net.sec.cabinets", "%1", buses.Length.ToString(CultureInfo.InvariantCulture))
                    .Fallback($"-- Linked Containers ({buses.Length}) --").Value,
                listWidth);

            if (buses.Length == 0)
            {
                var emptyRow = new GUITextBlock(
                    new RectTransform(new Point(listWidth, 42), sourceListBox.Content.RectTransform),
                    TextManager.Get("xe.ui.nobuses").Fallback("No linked cabinets yet. Click Link All Containers below."),
                    DimHintColor,
                    GUIStyle.SmallFont,
                    Alignment.CenterLeft,
                    wrap: true)
                {
                    CanBeFocused = false
                };
                emptyRow.UserData = null;
            }
            else
            {
                for (int i = 0; i < buses.Length; i++)
                {
                    var b = buses[i];
                    string cabName = GetBusDisplayName(b);
                    string room = GetRoomName(b.BusId);
                    string roleTag = b.Role switch
                    {
                        XeBusRole.BufferIn => "BUF",
                        XeBusRole.PickupOut => "OUT",
                        _ => !string.IsNullOrWhiteSpace(b.AllowTags) || !string.IsNullOrWhiteSpace(b.DenyTags) ? "TAG" : "STR"
                    };
                    string accTag = b.AccessMode switch
                    {
                        XeAccessMode.ReadOnly => "RO",
                        XeAccessMode.WriteOnly => "WO",
                        _ => "RW"
                    };
                    GetBusSlotSummary(b, out int usedSlots, out int totalSlots);
                    string slotPart = totalSlots > 0 ? $" · {usedSlots}/{totalSlots}" : string.Empty;
                    string label = $"{cabName} · {room}  [{roleTag}·P{FormatSignedPriority(b.Priority)}·{accTag}{slotPart}]";

                    Color rowColor = b.Role switch
                    {
                        XeBusRole.BufferIn => Color.LightGoldenrodYellow,
                        XeBusRole.PickupOut => Color.LightGreen,
                        _ => !string.IsNullOrWhiteSpace(b.AllowTags) || !string.IsNullOrWhiteSpace(b.DenyTags)
                            ? new Color(175, 225, 245)
                            : GUIStyle.TextColorNormal
                    };

                    var btn = AddLeftItemRow(label, rowColor, new SourceSelection(SourceKind.Bus, b.BusId), listWidth, 34);
                    if (selectedKind == SourceKind.Bus && selectedEntityId == b.BusId)
                    {
                        toSelect = btn;
                    }
                }
            }

            // Section 3: Virtual / AP / Bridges (shown only when present)
            if (virt.Length > 0 || aps.Length > 0 || bridges.Length > 0)
            {
                AddLeftSectionHeader(
                    TextManager.Get("xe.net.sec.virtual").Fallback("-- Other Nodes --").Value,
                    listWidth);

                if (virt.Length > 0)
                {
                    string vLabel = $"{TextManager.Get("xe.ui.virtualcabs").Fallback("Auto-Mounted")} ({virt.Length})";
                    var vBtn = AddLeftItemRow(vLabel, new Color(165, 200, 215), new SourceSelection(SourceKind.Virtual, 0), listWidth, 32);
                    if (selectedKind == SourceKind.Virtual) { toSelect = vBtn; }
                }

                for (int i = 0; i < aps.Length; i++)
                {
                    ushort apId = aps[i];
                    string apLabel = $"{GetEntityName(apId, "Wireless AP")} · {GetRoomName(apId)}";
                    var apBtn = AddLeftItemRow(apLabel, Color.Cyan, new SourceSelection(SourceKind.WirelessAp, apId), listWidth, 32);
                    if (selectedKind == SourceKind.WirelessAp && selectedEntityId == apId) { toSelect = apBtn; }
                }

                for (int i = 0; i < bridges.Length; i++)
                {
                    var br = bridges[i];
                    string brLabel = $"{GetEntityName(br.BridgeId, "Wireless Bridge")} · CH {br.Channel:D2}";
                    var brBtn = AddLeftItemRow(brLabel, Color.Gold, new SourceSelection(SourceKind.WirelessBridge, br.BridgeId), listWidth, 32);
                    if (selectedKind == SourceKind.WirelessBridge && selectedEntityId == br.BridgeId) { toSelect = brBtn; }
                }
            }

            if (toSelect != null)
            {
                sourceListBox.Select(toSelect, GUIListBox.Force.Yes);
            }
        }

        private void AddLeftSectionHeader(string title, int width)
        {
            if (sourceListBox == null) { return; }
            var tb = new GUITextBlock(
                new RectTransform(new Point(width, 24), sourceListBox.Content.RectTransform),
                title,
                new Color(125, 195, 210),
                GUIStyle.SmallFont,
                Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false,
                UserData = null
            };
        }

        private GUITextBlock AddLeftItemRow(string text, Color color, SourceSelection sel, int width, int height)
        {
            var tb = new GUITextBlock(
                new RectTransform(new Point(width, height), sourceListBox!.Content.RectTransform),
                text,
                color,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                Padding = new Vector4(6, 2, 6, 2),
                UserData = sel
            };
            return tb;
        }

        private void LoadSelectedControlsFromDirectory()
        {
            SyncEditorVisibility();
            if (!currentDirectory.HasValue) { return; }
            var dir = currentDirectory.Value;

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

                if (selectedTitleLabel != null)
                {
                    selectedTitleLabel.Text = $"{GetEntityName(drive.DriveId, "XE ME Drive")} · {GetRoomName(drive.DriveId)}";
                }
                SyncDriveUiFromWorking();
            }
            else if (selectedKind == SourceKind.Bus && FindBusEntry(dir, selectedEntityId, out var bus))
            {
                workingBus = new XeBusConfig
                {
                    Priority = bus.Priority,
                    Role = bus.Role,
                    AccessMode = bus.AccessMode,
                    AllowTags = bus.AllowTags ?? string.Empty,
                    DenyTags = bus.DenyTags ?? string.Empty,
                    EvictEmptyItems = bus.EvictEmptyItems,
                    AutoCraftMissing = bus.AutoCraftMissing,
                    StockQuota = bus.StockQuota ?? string.Empty
                };
                committedBus = workingBus.Clone();

                if (selectedTitleLabel != null)
                {
                    selectedTitleLabel.Text = $"{GetBusDisplayName(bus)} · {GetRoomName(bus.BusId)}";
                }
                SyncBusUiFromWorking();
            }
            else if (selectedKind == SourceKind.WirelessBridge && FindBridgeEntry(dir, selectedEntityId, out var bridge))
            {
                workingBridgeChannel = Math.Clamp(bridge.Channel, 1, 99);
                if (selectedTitleLabel != null)
                {
                    selectedTitleLabel.Text = $"{GetEntityName(bridge.BridgeId, "Wireless Bridge")} · {GetRoomName(bridge.BridgeId)}";
                }
                if (bridgeChannelLabel != null)
                {
                    bridgeChannelLabel.Text = $"CH {workingBridgeChannel:D2}";
                }
                if (configSummaryLabel != null)
                {
                    configSummaryLabel.SetRichText($"CH {workingBridgeChannel:D2}");
                }
            }
            else if (selectedKind == SourceKind.WirelessAp)
            {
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
                int count = dir.VirtualContainerIds?.Length ?? 0;
                if (selectedTitleLabel != null)
                {
                    selectedTitleLabel.Text = $"{TextManager.Get("xe.ui.virtualcabs").Fallback("Auto-Mounted")} ({count})";
                }
                if (configSummaryLabel != null)
                {
                    configSummaryLabel.SetRichText($"{count} container(s)");
                }
            }
            else if (selectedTitleLabel != null)
            {
                selectedTitleLabel.Text = TextManager.Get("xe.bus.title").Fallback("Storage & Drives");
            }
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
            SyncBottomDetailsLayout();
        }

        private void SyncHeaderActionsLayout(bool canLocate)
        {
            if (selectedKind == SourceKind.Bus)
            {
                SetRelBounds(radarToggleBtn, 0.005f, 0.22f);
                SetRelBounds(headerLocateBtn, 0.24f, 0.22f);
                SetRelBounds(headerAutoZoneBtn, 0.475f, 0.31f);
                SetRelBounds(headerUnlinkBtn, 0.80f, 0.20f);
            }
            else if (canLocate)
            {
                SetRelBounds(radarToggleBtn, 0.525f, 0.22f);
                SetRelBounds(headerLocateBtn, 0.76f, 0.24f);
            }
            else
            {
                SetRelBounds(radarToggleBtn, 0.78f, 0.22f);
            }
        }

        private static void SetRelBounds(GUIComponent? comp, float x, float w)
        {
            if (comp == null) { return; }
            comp.RectTransform.RelativeOffset = new Vector2(x, 0f);
            comp.RectTransform.RelativeSize = new Vector2(w, 1f);
        }

        private void SyncBottomDetailsLayout()
        {
            bool showMinimap = radarExpanded || selectedKind == SourceKind.Virtual || selectedKind == SourceKind.WirelessAp;
            if (minimapWidget != null)
            {
                minimapWidget.Visible = showMinimap;
                UpdateMinimapBeacons();
            }

            if (radarToggleBtn != null)
            {
                radarToggleBtn.Selected = radarExpanded;
                radarToggleBtn.TextColor = radarExpanded ? Color.LightCyan : GUIStyle.TextColorNormal;
            }

            if (detailsListBox?.Parent is { } host)
            {
                host.RectTransform.RelativeSize = showMinimap
                    ? new Vector2(1f, 0.50f)
                    : Vector2.One;
                host.RectTransform.RecalculateChildren(true);
            }
        }

        private void SyncDriveUiFromWorking()
        {
            suppressControlEvents = true;
            try
            {
                if (drivePriorityLabel != null)
                {
                    drivePriorityLabel.Text = $"P{FormatSignedPriority(workingDrive.Priority)}";
                }

                if (driveLockersFirstBtn != null) { driveLockersFirstBtn.Selected = workingDrive.Priority < 0 && workingDrive.AccessMode == XeAccessMode.ReadWrite; }
                if (driveBalancedBtn != null) { driveBalancedBtn.Selected = workingDrive.Priority == 0 && workingDrive.AccessMode == XeAccessMode.ReadWrite; }
                if (driveDisksFirstBtn != null) { driveDisksFirstBtn.Selected = workingDrive.Priority > 0 && workingDrive.AccessMode == XeAccessMode.ReadWrite; }

                if (driveRwBtn != null) { driveRwBtn.Selected = workingDrive.AccessMode != XeAccessMode.ReadOnly; }
                if (driveRoBtn != null) { driveRoBtn.Selected = workingDrive.AccessMode == XeAccessMode.ReadOnly; }

                if (driveAllowBox != null && !driveAllowBox.Selected)
                {
                    driveAllowBox.Text = workingDrive.AllowTags ?? string.Empty;
                }
                if (driveDenyBox != null && !driveDenyBox.Selected)
                {
                    driveDenyBox.Text = workingDrive.DenyTags ?? string.Empty;
                }

                UpdateTagTargetButtonVisuals();
                UpdateChipHighlights(driveChips, workingDrive.AllowTags, workingDrive.DenyTags);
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
                if (busRoleStorageBtn != null) { busRoleStorageBtn.Selected = workingBus.Role == XeBusRole.Storage; }
                if (busRoleBufferBtn != null) { busRoleBufferBtn.Selected = workingBus.Role == XeBusRole.BufferIn; }
                if (busRolePickupBtn != null) { busRolePickupBtn.Selected = workingBus.Role == XeBusRole.PickupOut; }

                if (busPriorityLabel != null)
                {
                    busPriorityLabel.Text = $"P{FormatSignedPriority(workingBus.Priority)}";
                }

                if (busRwBtn != null) { busRwBtn.Selected = workingBus.AccessMode == XeAccessMode.ReadWrite; }
                if (busRoBtn != null) { busRoBtn.Selected = workingBus.AccessMode == XeAccessMode.ReadOnly; }
                if (busWoBtn != null) { busWoBtn.Selected = workingBus.AccessMode == XeAccessMode.WriteOnly; }
                if (busEvictEmptyTick != null) { busEvictEmptyTick.Selected = workingBus.EvictEmptyItems; }
                if (busAutoCraftTick != null) { busAutoCraftTick.Selected = workingBus.AutoCraftMissing; }

                bool isPickup = workingBus.Role == XeBusRole.PickupOut;
                if (busPickupRow != null) { busPickupRow.Visible = isPickup; }
                if (busNonPickupHintRow != null) { busNonPickupHintRow.Visible = !isPickup; }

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

                UpdateTagTargetButtonVisuals();
                UpdateChipHighlights(busChips, workingBus.AllowTags, workingBus.DenyTags);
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

        private void UpdateTagTargetButtonVisuals()
        {
            string key = tagClickAddsToDeny ? "xe.net.tags.modedeny" : "xe.net.tags.modeallow";
            string fallback = tagClickAddsToDeny ? "Click->Deny" : "Click->Allow";
            string text = TextManager.Get(key).Fallback(fallback).Value;
            Color color = tagClickAddsToDeny ? ChipDenyColor : ChipAllowColor;

            if (driveTagTargetBtn != null)
            {
                driveTagTargetBtn.Text = text;
                driveTagTargetBtn.TextColor = color;
            }
            if (busTagTargetBtn != null)
            {
                busTagTargetBtn.Text = text;
                busTagTargetBtn.TextColor = color;
            }
        }

        private static void UpdateChipHighlights(List<ChipControl> chips, string? allowRaw, string? denyRaw)
        {
            var allowSet = new HashSet<string>(XeTagFilter.ParseTokens(allowRaw), StringComparer.OrdinalIgnoreCase);
            var denySet = new HashSet<string>(XeTagFilter.ParseTokens(denyRaw), StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < chips.Count; i++)
            {
                var chip = chips[i];
                bool inAllow = allowSet.Contains(chip.Tag);
                bool inDeny = denySet.Contains(chip.Tag);

                if (inAllow)
                {
                    chip.Button.Selected = true;
                    chip.Button.TextColor = ChipAllowColor;
                    chip.Button.OutlineColor = ChipAllowColor;
                }
                else if (inDeny)
                {
                    chip.Button.Selected = true;
                    chip.Button.TextColor = ChipDenyColor;
                    chip.Button.OutlineColor = ChipDenyColor;
                }
                else
                {
                    chip.Button.Selected = false;
                    chip.Button.TextColor = GUIStyle.TextColorNormal;
                    chip.Button.OutlineColor = Color.Transparent;
                }
            }
        }

        private void ToggleQuickCategoryTag(string tag, bool isBus)
        {
            if (string.IsNullOrWhiteSpace(tag)) { return; }
            if (isBus)
            {
                var allowList = new List<string>(XeTagFilter.ParseTokens(workingBus.AllowTags));
                var denyList = new List<string>(XeTagFilter.ParseTokens(workingBus.DenyTags));
                ApplyTagToggle(tag, tagClickAddsToDeny, allowList, denyList);
                workingBus.AllowTags = string.Join(", ", allowList);
                workingBus.DenyTags = string.Join(", ", denyList);
                CommitBusConfig();
            }
            else
            {
                var allowList = new List<string>(XeTagFilter.ParseTokens(workingDrive.AllowTags));
                var denyList = new List<string>(XeTagFilter.ParseTokens(workingDrive.DenyTags));
                ApplyTagToggle(tag, tagClickAddsToDeny, allowList, denyList);
                workingDrive.AllowTags = string.Join(", ", allowList);
                workingDrive.DenyTags = string.Join(", ", denyList);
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

            string pickedTag = prefab.Identifier.Value;
            foreach (var tag in prefab.Tags)
            {
                if (!tag.IsEmpty &&
                    !string.Equals(tag.Value, "smallitem", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(tag.Value, "mediumitem", StringComparison.OrdinalIgnoreCase))
                {
                    pickedTag = tag.Value;
                    break;
                }
            }

            if (selectedKind == SourceKind.Drive && selectedEntityId != 0)
            {
                var allowList = new List<string>(XeTagFilter.ParseTokens(workingDrive.AllowTags));
                var denyList = new List<string>(XeTagFilter.ParseTokens(workingDrive.DenyTags));
                var target = tagClickAddsToDeny ? denyList : allowList;
                if (FindTokenIndex(target, pickedTag) < 0) { target.Add(pickedTag); }
                workingDrive.AllowTags = string.Join(", ", allowList);
                workingDrive.DenyTags = string.Join(", ", denyList);
                CommitDriveConfig();
            }
            else if (selectedKind == SourceKind.Bus && selectedEntityId != 0)
            {
                var allowList = new List<string>(XeTagFilter.ParseTokens(workingBus.AllowTags));
                var denyList = new List<string>(XeTagFilter.ParseTokens(workingBus.DenyTags));
                var target = tagClickAddsToDeny ? denyList : allowList;
                if (FindTokenIndex(target, pickedTag) < 0) { target.Add(pickedTag); }
                workingBus.AllowTags = string.Join(", ", allowList);
                workingBus.DenyTags = string.Join(", ", denyList);
                CommitBusConfig();
            }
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
            if (bridgeChannelLabel != null) { bridgeChannelLabel.Text = $"CH {workingBridgeChannel:D2}"; }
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

            var summaryLookup = new Dictionary<ushort, XeNetCellSummary>();
            for (int i = 0; i < cells.Length; i++)
            {
                if (cells[i].CellId != 0) { summaryLookup[cells[i].CellId] = cells[i]; }
            }

            var sigSb = new StringBuilder(128);
            sigSb.Append("DRV:").Append(drive.DriveId).Append(':').Append(totalSlots).Append('|');

            if (driveInv != null)
            {
                for (int s = 0; s < driveInv.Capacity; s++)
                {
                    var item = driveInv.GetItemAt(s);
                    if (item == null || item.Removed)
                    {
                        sigSb.Append("E;");
                        continue;
                    }
                    if (summaryLookup.TryGetValue(item.ID, out var sum))
                    {
                        sigSb.Append("S").Append(sum.CellId).Append(':').Append(sum.UsedBytes).Append('/').Append(sum.MaxBytes).Append(':').Append(sum.StoredItemCount).Append(';');
                    }
                    else if (item.GetComponent<XeEnergyCellComponent>() is { } eCell)
                    {
                        sigSb.Append("P").Append(item.ID).Append(':').Append((int)MathF.Round(eCell.ChargeRatio * 100f)).Append(';');
                    }
                    else
                    {
                        sigSb.Append("U").Append(item.ID).Append(';');
                    }
                }
            }
            else
            {
                for (int i = 0; i < cells.Length; i++)
                {
                    var c = cells[i];
                    sigSb.Append("C").Append(c.CellId).Append(':').Append(c.UsedBytes).Append('/').Append(c.MaxBytes).Append(':').Append(c.StoredItemCount).Append(';');
                }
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

            detailsListBox!.ClearChildren();
            int width = Math.Max(220, detailsListBox.Content.Rect.Width - 10);
            int emptySlots = 0;

            if (driveInv != null)
            {
                for (int s = 0; s < driveInv.Capacity; s++)
                {
                    var item = driveInv.GetItemAt(s);
                    if (item == null || item.Removed)
                    {
                        emptySlots++;
                        continue;
                    }

                    if (item.GetComponent<XeEnergyCellComponent>() is { } eCell)
                    {
                        AddEnergyCellGaugeRow(s + 1, item.Name, eCell.ChargeRatio, eCell.StoredWMin, eCell.CapacityWMin, width);
                    }
                    else if (summaryLookup.TryGetValue(item.ID, out var sum))
                    {
                        AddStorageCellGaugeRow(s + 1, item.Name, sum, width);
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
                        AddStorageCellGaugeRow(s + 1, item.Name, fallbackSum, width);
                    }
                }
            }
            else
            {
                for (int i = 0; i < cells.Length; i++)
                {
                    var sum = cells[i];
                    string name = !sum.PrefabId.IsEmpty && ItemPrefab.Prefabs.TryGet(sum.PrefabId, out var prefab)
                        ? prefab.Name.Value
                        : sum.PrefabId.Value;
                    if (sum.MaxBytes <= 0 && IsEnergyCellSummary(sum))
                    {
                        if (Entity.FindEntityByID(sum.CellId) is Item eItem && !eItem.Removed && eItem.GetComponent<XeEnergyCellComponent>() is { } eCell)
                        {
                            AddEnergyCellGaugeRow(i + 1, eItem.Name, eCell.ChargeRatio, eCell.StoredWMin, eCell.CapacityWMin, width);
                        }
                        else
                        {
                            float capWMin = ResolveEnergyCellCapacityWMin(sum.PrefabId);
                            var poolSnap = XeEnergyPoolService.GetSnapshot(GetTerminalSubmarineId());
                            float ratio = poolSnap.CapacityWMin > 0.01f ? Math.Clamp(poolSnap.ChargeRatio, 0f, 1f) : 0f;
                            AddEnergyCellGaugeRow(i + 1, name, ratio, capWMin * ratio, capWMin, width);
                        }
                        continue;
                    }
                    AddStorageCellGaugeRow(i + 1, name, sum, width);
                }
                emptySlots = Math.Max(0, totalSlots - cells.Length);
            }

            if (occupiedCount == 0)
            {
                new GUITextBlock(
                    new RectTransform(new Point(width, 32), detailsListBox.Content.RectTransform),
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
                string rangeText = emptySlots == 1 ? $"{firstEmpty}" : $"{firstEmpty}..{totalSlots} (×{emptySlots})";
                new GUITextBlock(
                    new RectTransform(new Point(width, 26), detailsListBox.Content.RectTransform),
                    TextManager.GetWithVariable("xe.net.cell.emptyname", "%1", rangeText)
                        .Fallback($"Empty Cell Slot(s): {emptySlots}"),
                    DimHintColor,
                    GUIStyle.SmallFont,
                    Alignment.CenterLeft)
                {
                    CanBeFocused = false
                };
            }
        }

        private void AddStorageCellGaugeRow(int slotNum, string cellName, XeNetCellSummary sum, int width)
        {
            if (detailsListBox == null) { return; }
            var card = new GUIFrame(new RectTransform(new Point(width, 44), detailsListBox.Content.RectTransform), null)
            {
                Color = new Color(18, 28, 34, 210),
                OutlineColor = new Color(55, 95, 108, 120),
                CanBeFocused = false
            };

            var col = new GUILayoutGroup(new RectTransform(new Vector2(0.97f, 0.88f), card.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.08f
            };

            var topRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.44f), col.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true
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
            string metaText = $"{typeTag}: {sum.UsedTypes}/{sum.MaxTypes}  ·  ×{sum.StoredItemCount}";
            new GUITextBlock(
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

            int pct = (int)MathF.Round(ratio * 100f);
            new GUITextBlock(
                new RectTransform(Vector2.One, bar.RectTransform, Anchor.Center),
                $"{sum.UsedBytes:N0} / {sum.MaxBytes:N0} B ({pct}%)",
                Color.White,
                GUIStyle.SmallFont,
                Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
        }

        private void AddEnergyCellGaugeRow(int slotNum, string cellName, float chargeRatio, float storedWMin, float capWMin, int width)
        {
            if (detailsListBox == null) { return; }
            var card = new GUIFrame(new RectTransform(new Point(width, 44), detailsListBox.Content.RectTransform), null)
            {
                Color = new Color(18, 30, 26, 210),
                OutlineColor = new Color(75, 160, 120, 140),
                CanBeFocused = false
            };

            var col = new GUILayoutGroup(new RectTransform(new Vector2(0.97f, 0.88f), card.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.08f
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
            int pct = (int)MathF.Round(chargeRatio * 100f);
            float storedKj = storedWMin * 0.06f;
            float capKj = capWMin * 0.06f;
            new GUITextBlock(
                new RectTransform(Vector2.One, bar.RectTransform, Anchor.Center),
                $"{storedKj:0.#} / {capKj:0.#} kJ ({pct}%)",
                Color.White,
                GUIStyle.SmallFont,
                Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
        }

        private void RebuildBusDetails(XeNetBusDirectoryEntry bus, bool force)
        {
            ushort[] cabIds = bus.LinkedContainerIds != null && bus.LinkedContainerIds.Length > 0
                ? bus.LinkedContainerIds
                : new[] { bus.BusId };

            GetBusSlotSummary(bus, out int usedSlots, out int totalSlots);
            var agg = new Dictionary<(string Name, bool Degraded), int>();
            var ioOverflows = new List<(string ItemName, int Count)>();

            var sigSb = new StringBuilder(128);
            sigSb.Append("BUS:").Append(bus.BusId).Append(':').Append(usedSlots).Append('/').Append(totalSlots).Append('|');

            int validCabs = 0;
            for (int c = 0; c < cabIds.Length; c++)
            {
                if (Entity.FindEntityByID(cabIds[c]) is not Item cabItem || cabItem.Removed) { continue; }
                validCabs++;

                if (XeConditionStorageBridge.TryInspect(cabItem, out var selfIo) && selfIo.IsValid && selfIo.CurrentItemCount > 0 && selfIo.ItemPrefab != null)
                {
                    ioOverflows.Add((selfIo.ItemPrefab.Name.Value, selfIo.CurrentItemCount));
                    sigSb.Append("IO:").Append(selfIo.ItemPrefab.Identifier.Value).Append(':').Append(selfIo.CurrentItemCount).Append(';');
                }

                var inv = cabItem.GetComponent<ItemContainer>()?.Inventory;
                if (inv == null) { continue; }
                for (int s = 0; s < inv.Capacity; s++)
                {
                    foreach (var it in inv.GetItemsAt(s))
                    {
                        if (it == null || it.Removed) { continue; }
                        if (XeConditionStorageBridge.TryInspect(it, out var nestedIo) && nestedIo.IsValid && nestedIo.CurrentItemCount > 0 && nestedIo.ItemPrefab != null)
                        {
                            ioOverflows.Add((nestedIo.ItemPrefab.Name.Value, nestedIo.CurrentItemCount));
                            sigSb.Append("NIO:").Append(nestedIo.ItemPrefab.Identifier.Value).Append(':').Append(nestedIo.CurrentItemCount).Append(';');
                        }
                        bool degraded = it.MaxCondition > 0f && it.ConditionPercentage < 99f;
                        var key = (it.Name, degraded);
                        agg.TryGetValue(key, out int prev);
                        agg[key] = prev + 1;
                    }
                }
            }

            var sorted = new List<((string Name, bool Degraded) Key, int Count)>(agg.Count);
            foreach (var kv in agg)
            {
                sorted.Add((kv.Key, kv.Value));
            }
            sorted.Sort((a, b) =>
            {
                int cmp = b.Count.CompareTo(a.Count);
                return cmp != 0 ? cmp : string.Compare(a.Key.Name, b.Key.Name, StringComparison.OrdinalIgnoreCase);
            });

            for (int i = 0; i < Math.Min(sorted.Count, 40); i++)
            {
                sigSb.Append(sorted[i].Key.Name).Append(':').Append(sorted[i].Key.Degraded ? 'D' : 'F').Append(':').Append(sorted[i].Count).Append(';');
            }

            string sig = sigSb.ToString();
            if (!force && string.Equals(sig, lastDetailsSignature, StringComparison.Ordinal)) { return; }
            lastDetailsSignature = sig;

            if (detailsHeaderLabel != null)
            {
                detailsHeaderLabel.Text = validCabs > 0
                    ? TextManager.GetWithVariables(
                        "xe.net.cabcontents.header",
                        ("%1", usedSlots.ToString(CultureInfo.InvariantCulture)),
                        ("%2", totalSlots.ToString(CultureInfo.InvariantCulture)))
                        .Fallback($"Live Container Contents ({usedSlots} / {totalSlots} slots)")
                    : TextManager.Get("xe.bus.linkedcabinets").Fallback("Linked Containers");
            }

            detailsListBox!.ClearChildren();
            int width = Math.Max(220, detailsListBox.Content.Rect.Width - 10);

            if (validCabs == 0)
            {
                new GUITextBlock(
                    new RectTransform(new Point(width, 32), detailsListBox.Content.RectTransform),
                    TextManager.Get("xe.net.cabcontents.offline").Fallback("(Container instance unavailable or unloaded)"),
                    DimHintColor,
                    GUIStyle.SmallFont,
                    Alignment.CenterLeft)
                {
                    CanBeFocused = false
                };
                return;
            }

            // Show IO Overflow entries first
            for (int i = 0; i < ioOverflows.Count; i++)
            {
                var io = ioOverflows[i];
                var tb = new GUITextBlock(
                    new RectTransform(new Point(width, 28), detailsListBox.Content.RectTransform),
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
                    ("%1", io.Count.ToString(CultureInfo.InvariantCulture)),
                    ("%2", io.ItemName))
                    .Fallback($"[IO Overflow] +{io.Count} stacked: {io.ItemName}").Value;
                tb.SetRichText(msg);
            }

            if (sorted.Count == 0 && ioOverflows.Count == 0)
            {
                new GUITextBlock(
                    new RectTransform(new Point(width, 32), detailsListBox.Content.RectTransform),
                    TextManager.Get("xe.net.cabcontents.empty").Fallback("(Container is currently empty)"),
                    DimHintColor,
                    GUIStyle.SmallFont,
                    Alignment.CenterLeft)
                {
                    CanBeFocused = false
                };
                return;
            }

            int showMax = Math.Min(sorted.Count, 40);
            for (int i = 0; i < showMax; i++)
            {
                var entry = sorted[i];
                var rowFrame = new GUIFrame(new RectTransform(new Point(width, 26), detailsListBox.Content.RectTransform), null)
                {
                    Color = i % 2 == 0 ? new Color(16, 24, 28, 175) : new Color(12, 18, 22, 145),
                    CanBeFocused = false
                };
                var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.92f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true
                };

                string itemLabel = entry.Key.Degraded ? $"{entry.Key.Name} ({TextManager.Get("xe.ui.degraded").Fallback("Low").Value})" : entry.Key.Name;
                Color itemColor = entry.Key.Degraded ? ChipDenyColor : GUIStyle.TextColorNormal;

                new GUITextBlock(new RectTransform(new Vector2(0.78f, 1f), rowLayout.RectTransform), itemLabel, itemColor, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
                new GUITextBlock(new RectTransform(new Vector2(0.22f, 1f), rowLayout.RectTransform), $"×{entry.Count}", Color.LightCyan, GUIStyle.SmallFont, Alignment.CenterRight)
                {
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
            }

            if (sorted.Count > showMax)
            {
                int rest = sorted.Count - showMax;
                new GUITextBlock(
                    new RectTransform(new Point(width, 26), detailsListBox.Content.RectTransform),
                    TextManager.GetWithVariable("xe.net.cabcontents.more", "%1", rest.ToString(CultureInfo.InvariantCulture))
                        .Fallback($"... +{rest} more item type(s)"),
                    DimHintColor,
                    GUIStyle.SmallFont,
                    Alignment.CenterLeft)
                {
                    CanBeFocused = false
                };
            }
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

            detailsListBox!.ClearChildren();
            int width = Math.Max(220, detailsListBox.Content.Rect.Width - 10);
            int limit = Math.Min(virt.Length, 48);
            for (int i = 0; i < limit; i++)
            {
                ushort cabId = virt[i];
                var row = new GUILayoutGroup(new RectTransform(new Point(width, 28), detailsListBox.Content.RectTransform), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true
                };
                string label = $"[{GetRoomName(cabId)}] {GetEntityName(cabId, "Container")}";
                new GUITextBlock(new RectTransform(new Vector2(0.76f, 1f), row.RectTransform), label, GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
                var locBtn = new GUIButton(new RectTransform(new Vector2(0.24f, 1f), row.RectTransform), TextManager.Get("xe.ui.locate").Fallback("Locate"), Alignment.Center, "GUIButtonSmall")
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
        }

        private void UpdateMinimapBeacons()
        {
            if (minimapWidget == null || !minimapWidget.Visible || !currentDirectory.HasValue) { return; }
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
                        Color = b.Role == XeBusRole.PickupOut ? Color.LightGreen : (b.Role == XeBusRole.BufferIn ? Color.Yellow : Color.LightBlue),
                        Label = GetBusDisplayName(b),
                        FillRatio = cap > 0 ? Math.Clamp((float)used / cap, 0f, 1f) : 0f
                    });
                }
            }

            minimapWidget.SetBeacons(beacons, selectedEntityId);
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
            usedSlots = 0;
            totalSlots = 0;
            ushort[] ids = bus.LinkedContainerIds != null && bus.LinkedContainerIds.Length > 0
                ? bus.LinkedContainerIds
                : new[] { bus.BusId };

            for (int i = 0; i < ids.Length; i++)
            {
                if (Entity.FindEntityByID(ids[i]) is not Item item || item.Removed) { continue; }
                var inv = item.GetComponent<ItemContainer>()?.Inventory;
                if (inv == null) { continue; }
                totalSlots += inv.Capacity;
                for (int s = 0; s < inv.Capacity; s++)
                {
                    if (inv.GetItemAt(s) != null) { usedSlots++; }
                }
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
            if (Entity.FindEntityByID(entityId) is Item item && !item.Removed && item.CurrentHull?.DisplayName != null)
            {
                return item.CurrentHull.DisplayName.Value;
            }
            return TextManager.Get("xe.ui.roomunknown").Fallback("Unknown Room").Value;
        }

        private static string FormatSignedPriority(int priority)
        {
            return priority > 0 ? $"+{priority}" : priority.ToString(CultureInfo.InvariantCulture);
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

            string acc = cfg.AccessMode switch
            {
                XeAccessMode.ReadOnly => "RO",
                XeAccessMode.WriteOnly => "WO",
                _ => "RW"
            };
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
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
        }

        private static GUIButton CreateCompactButton(GUILayoutGroup parent, float widthRatio, string key, string fallback, Action onClick)
        {
            var text = string.IsNullOrEmpty(key) ? (LocalizedString)fallback : TextManager.Get(key).Fallback(fallback);
            var btn = new GUIButton(new RectTransform(new Vector2(widthRatio, 1f), parent.RectTransform), text, Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    onClick();
                    return true;
                }
            };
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
