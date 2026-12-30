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
        private void BuildRoomPickerPopover(GUIFrame root)
        {
            (roomPickerPopover, roomPickerMap) = XeRoomFilterPopover.Build(root, new XeRoomFilterPopover.Config
            {
                TerminalId = terminalId,
                Size = new Vector2(0.618f, 0.68f),
                Offset = new Vector2(0.368f, 0.025f),
                Title = TextManager.Get("xe.net.room.title").Fallback("Filter Containers by Room"),
                TitleColor = HeaderAccentColor,
                Hint = TextManager.Get("xe.net.room.hint").Fallback("Click any room to filter & auto-close  Cyan = has storage  Gold = active"),
                HintColor = DimHintColor,
                OnRoomClicked = roomName => ApplyRoomFilter(roomName, closePopover: true),
                OnClearAllClicked = () => ApplyRoomFilter(string.Empty, closePopover: true),
                OnCloseClicked = CloseRoomPickerPopover
            });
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
            int r1Btn = Math.Max(24, GUI.IntScale(32f));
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
            int b1Btn = Math.Max(24, GUI.IntScale(32f));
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

            busAllowLockedBtn = XeUiKit.SquareIconButton(row1.RectTransform, b1Btn,
                XeRuleIconHelper.GetLockIconSprite(locked: true),
                TextManager.Get("xe.bus.allowlocked.tip").Fallback("Multiplayer only: allow automation on this job-locked cabinet"),
                () =>
                {
                    if (suppressControlEvents) { return; }
                    workingBus.AllowLockedAutomation = !workingBus.AllowLockedAutomation;
                    CommitBusConfig();
                },
                out busAllowLockedIcon,
                XeUiPalette.StatusOrange,
                iconScale: 0.72f);
            busAllowLockedBtn.Visible = false;
            busAllowLockedBtn.IgnoreLayoutGroups = true;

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

            busAutoReclaimTick = XeUiKit.Init(XeUiKit.CreateTickBox(
                new RectTransform(new Point(Math.Max(92, GUI.IntScale(112f)), XeUiKit.BtnSm), busPickupFlagsRow.RectTransform, Anchor.CenterLeft, isFixedSize: true),
                TextManager.Get("xe.bus.autoreclaim.short").Fallback("Reclaim Excess"),
                GUIStyle.SmallFont), _w =>
            {
                _w.ToolTip = TextManager.Get("xe.bus.autoreclaim.tip").Fallback("Automatically reclaim excess listed quota items back to the network");
                _w.OnSelected = tb =>
                {
                    if (suppressControlEvents) { return true; }
                    workingBus.AutoReclaimExcess = tb.Selected;
                    CommitBusConfig();
                    return true;
                };
            });
            busAutoReclaimTick.TextBlock.AutoScaleHorizontal = true;

            busReclaimUnlistedTick = XeUiKit.Init(XeUiKit.CreateTickBox(
                new RectTransform(new Point(Math.Max(92, GUI.IntScale(112f)), XeUiKit.BtnSm), busPickupFlagsRow.RectTransform, Anchor.CenterLeft, isFixedSize: true),
                TextManager.Get("xe.bus.reclaimunlisted.short").Fallback("Clear Junk"),
                GUIStyle.SmallFont), _w =>
            {
                _w.ToolTip = TextManager.Get("xe.bus.reclaimunlisted.tip").Fallback("Also reclaim items not in the quota list (off by default)");
                _w.OnSelected = tb =>
                {
                    if (suppressControlEvents) { return true; }
                    workingBus.ReclaimUnlisted = tb.Selected;
                    CommitBusConfig();
                    return true;
                };
            });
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
                OutlineColor = XeUiPalette.WithAlpha(XeUiPalette.BorderTeal, 160),
                CanBeFocused = false
            };
            busContextChipStrip = XeUiKit.CreateListBox(new RectTransform(new Vector2(0.98f, 0.92f), busQuotaDropHost.RectTransform, Anchor.Center), isHorizontal: true);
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

            var copyQuotaBtn = XeUiKit.Init(XeUiKit.CreateButton(
                new RectTransform(new Point(quotaCopyW, rowActionSz), busPickupRow.RectTransform, Anchor.CenterLeft, isFixedSize: true),
                TextManager.Get("xe.bus.copyquota").Fallback("From Cab"),
                Alignment.Center,
                "GUIButtonSmallFreeScale"), _w =>
            {
                _w.ToolTip = TextManager.Get("xe.bus.copyquota.tip");
                _w.OnClicked = (_, _) => { CopyQuotaFromSelectedBus(); return true; };
            });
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

            busCellsOnlyTick = XeUiKit.Init(XeUiKit.CreateTickBox(
                new RectTransform(new Point(tickCompactW, XeUiKit.BtnSm), busPickupRow.RectTransform, Anchor.CenterLeft, isFixedSize: true),
                TextManager.Get("xe.bus.cellsonly.short").Fallback("Cells Only"),
                GUIStyle.SmallFont), _w =>
            {
                _w.ToolTip = TextManager.Get("xe.bus.cellsonly.tip").Fallback("Restock only from ME virtual storage cells without pulling from other physical cabinets");
                _w.OnSelected = tb =>
                {
                    if (suppressControlEvents) { return true; }
                    workingBus.RestockFromCellsOnly = tb.Selected;
                    CommitBusConfig();
                    return true;
                };
            });
            busCellsOnlyTick.TextBlock.AutoScaleHorizontal = true;

            busAutoCraftTick = XeUiKit.Init(XeUiKit.CreateTickBox(
                new RectTransform(new Point(tickCompactW, XeUiKit.BtnSm), busPickupRow.RectTransform, Anchor.CenterLeft, isFixedSize: true),
                TextManager.Get("xe.bus.autocraftmissing.label").Fallback("Auto-Craft"),
                GUIStyle.SmallFont), _w =>
            {
                _w.ToolTip = TextManager.Get("xe.bus.autocraftmissing.tip");
                _w.OnSelected = tb =>
                {
                    if (suppressControlEvents) { return true; }
                    workingBus.AutoCraftMissing = tb.Selected;
                    CommitBusConfig();
                    return true;
                };
            });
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
                OutlineColor = XeUiPalette.WithAlpha(XeUiPalette.StatusOrange, 160),
                CanBeFocused = false
            };
            busKeepChipStrip = XeUiKit.CreateListBox(new RectTransform(new Vector2(0.98f, 0.94f), busKeepDropHost.RectTransform, Anchor.Center), isHorizontal: true);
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

            busInvertKeepTick = XeUiKit.Init(XeUiKit.CreateTickBox(
                new RectTransform(new Point(Math.Max(74, GUI.IntScale(86f)), XeUiKit.BtnSm), busNonPickupHintRow.RectTransform, Anchor.CenterLeft, isFixedSize: true),
                TextManager.Get("xe.bus.invertkeep").Fallback("Invert"),
                GUIStyle.SmallFont), _w =>
            {
                _w.ToolTip = TextManager.Get("xe.bus.invertkeep.tip");
                _w.OnSelected = tb =>
                {
                    if (suppressControlEvents) { return true; }
                    workingBus.InvertKeepList = tb.Selected;
                    CommitBusConfig();
                    return true;
                };
            });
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
            int chipSz = Math.Max(24, GUI.IntScale(32f));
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
                        (driveConfigGroup.GetChild(0), 0.21f),
                        (driveConfigGroup.GetChild(1), 0.23f),
                        (driveConfigGroup.GetChild(2), 0.29f),
                        (driveConfigGroup.GetChild(3), 0.15f));
                }
                else
                {
                    XeUiKit.NormalizeStretchWeights(
                        driveConfigGroup,
                        0.96f,
                        (driveConfigGroup.GetChild(0), 0.24f),
                        (driveConfigGroup.GetChild(1), 0.26f),
                        (driveConfigGroup.GetChild(2), 0.42f),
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
                        (busConfigGroup.GetChild(0), 0.16f),
                        (busConfigGroup.GetChild(1), 0.10f),
                        (busConfigGroup.GetChild(2), 0.16f),
                        (busConfigGroup.GetChild(3), 0.18f),
                        (busConfigGroup.GetChild(4), 0.18f),
                        (busConfigGroup.GetChild(5), 0.13f));
                }
                else if (isPickup)
                {
                    XeUiKit.NormalizeStretchWeights(
                        busConfigGroup,
                        0.96f,
                        (busConfigGroup.GetChild(0), 0.17f),
                        (busConfigGroup.GetChild(1), 0.10f),
                        (busConfigGroup.GetChild(2), 0.17f),
                        (busConfigGroup.GetChild(3), 0.25f),
                        (busConfigGroup.GetChild(4), 0.25f),
                        (busConfigGroup.GetChild(5), 0.13f));
                }
                else if (rawExprExpanded)
                {
                    XeUiKit.NormalizeStretchWeights(
                        busConfigGroup,
                        0.92f,
                        (busConfigGroup.GetChild(0), 0.17f),
                        (busConfigGroup.GetChild(1), 0.10f),
                        (busConfigGroup.GetChild(2), 0.17f),
                        (busConfigGroup.GetChild(3), 0.23f),
                        (busConfigGroup.GetChild(4), 0.23f),
                        (busConfigGroup.GetChild(5), 0.13f));
                }
                else
                {
                    XeUiKit.NormalizeStretchWeights(
                        busConfigGroup,
                        0.96f,
                        (busConfigGroup.GetChild(0), 0.19f),
                        (busConfigGroup.GetChild(1), 0.10f),
                        (busConfigGroup.GetChild(2), 0.19f),
                        (busConfigGroup.GetChild(3), 0.28f),
                        (busConfigGroup.GetChild(4), 0.28f),
                        (busConfigGroup.GetChild(5), 0.13f));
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
                    GUI.DrawRectangle(sb, pill, XeUiPalette.WithAlpha(XeUiPalette.ChartBg, 232), isFilled: true);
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
                OutlineColor = XeUiPalette.WithAlpha(XeUiPalette.AccentBlueMuted, 160),
                CanBeFocused = false
            };
            chipStrip = XeUiKit.CreateListBox(new RectTransform(new Vector2(0.98f, 0.92f), frame.RectTransform, Anchor.Center), isHorizontal: true);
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
            tagSwapList = XeUiKit.Init(XeUiKit.CreateListBox(new RectTransform(new Vector2(0.92f, 0.90f), tagSwapPopover.RectTransform, Anchor.Center)), _w =>
            {
                _w.Spacing = 3;
            });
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
                var btn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Point(tagSwapList.Content.Rect.Width - 6, rowH), tagSwapList.Content.RectTransform, isFixedSize: true),
                    XeRuleIconHelper.ResolveTokenDisplayName(pickedTag) + (string.Equals(XeRuleIconHelper.ResolveTokenDisplayName(pickedTag), pickedTag, StringComparison.OrdinalIgnoreCase) ? "" : $" ({pickedTag})"),
                    Alignment.CenterLeft,
                    "GUIButtonSmallFreeScale"), _w =>
                {
                    _w.OnClicked = (_, _) =>
                    {
                        ReplaceFilterToken(exactItemId, pickedTag, isBus, isDeny);
                        tagSwapPopover.Visible = false;
                        return true;
                    };
                });
                btn.TextBlock.AutoScaleHorizontal = true;
            }

            var delBtn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Point(tagSwapList.Content.Rect.Width - 6, rowH), tagSwapList.Content.RectTransform, isFixedSize: true),
                TextManager.Get("xe.ui.chip.remove").Fallback("Remove"),
                Alignment.CenterLeft,
                "GUIButtonSmallFreeScale"), _w =>
            {
                _w.TextColor = UnlinkTextColor;
                _w.OnClicked = (_, _) =>
                {
                    RemoveFilterToken(exactItemId, isBus, isDeny);
                    tagSwapPopover.Visible = false;
                    return true;
                };
            });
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
