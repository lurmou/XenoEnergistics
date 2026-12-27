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
    public sealed partial class XeNetworkManagerTab
    {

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
                    GUIFrame? activeCtxHost = busPickupRow is { Visible: true }
                        ? busQuotaDropHost
                        : (busNonPickupHintRow is { Visible: true } ? busKeepDropHost : null);
                    if (activeCtxHost != null && activeCtxHost.Rect.Width > 0 && activeCtxHost.Rect.Contains(mouse))
                    {
                        XeDragDropBridge.SetActiveGhostDropZone(activeCtxHost.Rect, OnItemDroppedToContextStrip);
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

            if (dir.WirelessApIds != null && dir.WirelessApIds.Length > 0)
            {
                var driveIds = BuildDriveIdSet(dir.Drives);
                for (int i = 0; i < dir.WirelessApIds.Length; i++)
                {
                    if (!driveIds.Contains(dir.WirelessApIds[i]))
                    {
                        selectedKind = SourceKind.WirelessAp;
                        selectedEntityId = dir.WirelessApIds[i];
                        return;
                    }
                }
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
            string tailSig = $"V{virt.Length}A{aps.Length}R{bridges.Length}|F{(int)leftFilterMode}|{leftSearchQuery}|{leftRoomFilter}|";
            structSb.Append(tailSig);
            sb.Append(tailSig);
            leftSectionCollapsed.AppendSignature(structSb);
            leftSectionCollapsed.AppendSignature(sb);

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
                    bool drivesCollapsed = leftFilterMode == LeftFilterMode.All &&
                                           leftSectionCollapsed.IsCollapsed("sec:drives", forceExpanded: hasQuery);
                    if (leftFilterMode == LeftFilterMode.All)
                    {
                        AddLeftSectionHeader(
                            "sec:drives",
                            TextManager.Get("xe.net.sec.drives").Fallback("ME Drives").Value,
                            matchedDrives.Count,
                            listWidth,
                            drivesCollapsed,
                            hasQuery);
                    }

                    for (int i = 0; !drivesCollapsed && i < matchedDrives.Count; i++)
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
                    bool cabsCollapsed = leftFilterMode == LeftFilterMode.All &&
                                         leftSectionCollapsed.IsCollapsed("sec:cabinets", forceExpanded: false);
                    if (leftFilterMode == LeftFilterMode.All)
                    {
                        AddLeftSectionHeader(
                            "sec:cabinets",
                            TextManager.Get("xe.net.sec.cabinets").Fallback("Linked Containers").Value,
                            0,
                            listWidth,
                            cabsCollapsed,
                            forceExpanded: false);
                    }
                    if (!cabsCollapsed)
                    {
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
                        bool cabsCollapsed = leftFilterMode == LeftFilterMode.All &&
                                             leftSectionCollapsed.IsCollapsed("sec:cabinets", forceExpanded: hasQuery);
                        if (leftFilterMode == LeftFilterMode.All)
                        {
                            AddLeftSectionHeader(
                                "sec:cabinets",
                                TextManager.Get("xe.net.sec.cabinets").Fallback("Linked Containers").Value,
                                matchedBuses.Count,
                                listWidth,
                                cabsCollapsed,
                                hasQuery);
                        }

                        for (int i = 0; !cabsCollapsed && i < matchedBuses.Count; i++)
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
                var driveIdsForOther = BuildDriveIdSet(drives);
                var matchedAps = new List<ushort>(aps.Length);
                for (int i = 0; i < aps.Length; i++)
                {
                    if (driveIdsForOther.Contains(aps[i])) { continue; }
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
                    bool otherCollapsed = leftSectionCollapsed.IsCollapsed("sec:other", forceExpanded: hasQuery);
                    AddLeftSectionHeader(
                        "sec:other",
                        TextManager.Get("xe.net.sec.virtual").Fallback("Other Nodes").Value,
                        matchedOther,
                        listWidth,
                        otherCollapsed,
                        hasQuery);

                    EnsureVanillaStyleSprites();
                    if (!otherCollapsed && showVirt)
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

                    for (int i = 0; !otherCollapsed && i < matchedAps.Count; i++)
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
                            tooltip: $"{apName}  {room}",
                            sel: new SourceSelection(SourceKind.WirelessAp, apId),
                            isSelected: selectedKind == SourceKind.WirelessAp && selectedEntityId == apId);
                        renderedCards++;
                        if (selectedKind == SourceKind.WirelessAp && selectedEntityId == apId) { toSelect = card; }
                    }

                    for (int i = 0; !otherCollapsed && i < matchedBridges.Count; i++)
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
                            tooltip: $"{brName}  {room} ({ch})",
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
            XeUiKit.FlushListBox(sourceListBox, prevScroll);
        }

        private void UpdateLeftCardUsageInPlace(LeftCardRefs refs, int usedSlots, int totalSlots, string tooltip)
        {
            if (sourceListBox != null)
            {
                XeUiKit.SetClippedRowToolTip(refs.RowFrame, sourceListBox, tooltip);
            }
            else
            {
                refs.RowFrame.ToolTip = tooltip;
            }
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
            XeUiKit.SetIconLabelButtonColors(filterAllBtn, filterAllIcon, filterAllLabel, leftFilterMode == LeftFilterMode.All, HeaderAccentColor, DimHintColor);

            if (filterDrivesLabel != null)
            {
                filterDrivesLabel.Text = driveCount.ToString(CultureInfo.InvariantCulture);
            }
            if (filterDrivesBtn != null)
            {
                filterDrivesBtn.ToolTip = TextManager.GetWithVariable("xe.net.filter.drives", "%1", driveCount.ToString(CultureInfo.InvariantCulture))
                    .Fallback($"Drives ({driveCount})");
            }
            XeUiKit.SetIconLabelButtonColors(filterDrivesBtn, filterDrivesIcon, filterDrivesLabel, leftFilterMode == LeftFilterMode.Drives, HeaderAccentColor, DimHintColor);

            if (filterCabinetsLabel != null)
            {
                filterCabinetsLabel.Text = cabinetCount.ToString(CultureInfo.InvariantCulture);
            }
            if (filterCabinetsBtn != null)
            {
                filterCabinetsBtn.ToolTip = TextManager.GetWithVariable("xe.net.filter.cabinets", "%1", cabinetCount.ToString(CultureInfo.InvariantCulture))
                    .Fallback($"Cabinets ({cabinetCount})");
            }
            XeUiKit.SetIconLabelButtonColors(filterCabinetsBtn, filterCabinetsIcon, filterCabinetsLabel, leftFilterMode == LeftFilterMode.Cabinets, HeaderAccentColor, DimHintColor);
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

        private static HashSet<ushort> BuildDriveIdSet(XeNetDriveDirectoryEntry[]? drives)
        {
            var set = new HashSet<ushort>();
            if (drives != null)
            {
                for (int i = 0; i < drives.Length; i++)
                {
                    set.Add(drives[i].DriveId);
                }
            }
            return set;
        }

        private void CountNodesInActiveRoom(XeNetGridDirectorySync dir, out int driveCount, out int busCount, out int otherCount)
        {
            var drives = dir.Drives ?? Array.Empty<XeNetDriveDirectoryEntry>();
            var buses = dir.Buses ?? Array.Empty<XeNetBusDirectoryEntry>();
            var virt = dir.VirtualContainerIds ?? Array.Empty<ushort>();
            var aps = dir.WirelessApIds ?? Array.Empty<ushort>();
            var bridges = dir.WirelessBridges ?? Array.Empty<XeNetWirelessBridgeEntry>();
            var driveIds = BuildDriveIdSet(drives);

            if (string.IsNullOrEmpty(leftRoomFilter))
            {
                driveCount = drives.Length;
                busCount = buses.Length;
                int uniqueAps = 0;
                for (int i = 0; i < aps.Length; i++)
                {
                    if (!driveIds.Contains(aps[i])) { uniqueAps++; }
                }
                otherCount = (virt.Length > 0 ? 1 : 0) + uniqueAps + bridges.Length;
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
                if (driveIds.Contains(aps[i])) { continue; }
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
            // Only show tooltips with information NOT already visible on the list row (localized allow/deny rules).
            string allowText = XeRuleIconHelper.FormatTokenListLocalized(allowTags);
            string denyText = XeRuleIconHelper.FormatTokenListLocalized(denyTags);
            bool hasAllow = allowText.Length > 0;
            bool hasDeny = denyText.Length > 0;
            if (!hasAllow && !hasDeny) { return string.Empty; }
            var sb = new StringBuilder(64);
            if (hasAllow) { sb.Append("+ ").Append(allowText); }
            if (hasDeny)
            {
                if (sb.Length > 0) { sb.Append('\n'); }
                sb.Append("- ").Append(denyText);
            }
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

        private void AddLeftSectionHeader(string key, string title, int count, int width, bool isCollapsed, bool forceExpanded)
        {
            if (sourceListBox == null) { return; }
            XeCollapsibleSection.AddHeader(
                sourceListBox,
                key,
                title,
                count,
                HeaderAccentColor,
                width,
                22,
                isCollapsed,
                forceExpanded
                    ? null
                    : (Action)(() =>
                    {
                        leftSectionCollapsed.Toggle(key);
                        RebuildLeftList(force: true);
                    }),
                new Color(18, 32, 38, 175));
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
                Selected = isSelected
            };
            XeUiKit.SetClippedRowToolTip(rowFrame, sourceListBox, tooltip);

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

                SyncEditorVisibility();
                SetSelectedHeaderIcon(ResolveEntityPrefab(drive.DriveId, "xe_drive"));
                if (selectedTitleLabel != null)
                {
                    selectedTitleLabel.Text = $"{GetEntityName(drive.DriveId, "XE ME Drive")}  {GetRoomName(drive.DriveId)}";
                }
                SyncDriveUiFromWorking();
            }
            else if (selectedKind == SourceKind.Bus && FindBusEntry(dir, selectedEntityId, out var bus))
            {
                workingBus = bus.Rule.ToConfig();
                committedBus = workingBus.Clone();

                SyncEditorVisibility();
                SetSelectedHeaderIcon(ResolveBusVisualPrefab(bus));
                if (selectedTitleLabel != null)
                {
                    selectedTitleLabel.Text = $"{GetBusDisplayName(bus)}  {GetRoomName(bus.BusId)}";
                }
                SyncBusUiFromWorking();
            }
            else if (selectedKind == SourceKind.WirelessBridge && FindBridgeEntry(dir, selectedEntityId, out var bridge))
            {
                workingBridgeChannel = Math.Clamp(bridge.Channel, 1, 99);
                string chText = FormatChannel(workingBridgeChannel);
                SyncEditorVisibility();
                SetSelectedHeaderIcon(ResolveEntityPrefab(bridge.BridgeId, "xe_wireless_bridge"));
                if (selectedTitleLabel != null)
                {
                    selectedTitleLabel.Text = $"{GetEntityName(bridge.BridgeId, "Wireless Bridge")}  {GetRoomName(bridge.BridgeId)}";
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
                SyncEditorVisibility();
                SetSelectedHeaderIcon(ResolveEntityPrefab(selectedEntityId, "xe_wireless_ap"));
                if (selectedTitleLabel != null)
                {
                    selectedTitleLabel.Text = $"{GetEntityName(selectedEntityId, "Wireless AP")}  {GetRoomName(selectedEntityId)}";
                }
                if (configSummaryLabel != null)
                {
                    configSummaryLabel.SetRichText(GetRoomName(selectedEntityId));
                }
            }
            else if (selectedKind == SourceKind.Virtual)
            {
                SyncEditorVisibility();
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
                SyncEditorVisibility();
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
            if (configDrawerExpanded && radarExpanded)
            {
                radarExpanded = false;
            }
            SyncConfigDrawerLayout();
            SyncRoomFilterButtonVisual();
            SyncBottomDetailsLayout();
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
            bool showTagSource = selectedKind == SourceKind.Bus && busTagSourceLabel != null;
            if (busTagSourceLabel != null)
            {
                busTagSourceLabel.Visible = showTagSource;
                busTagSourceLabel.IgnoreLayoutGroups = !showTagSource;
            }
            if (configSummaryLabel != null)
            {
                float summaryW = canEditRules ? (showTagSource ? 0.73f : 0.91f) : 1f;
                configSummaryLabel.RectTransform.RelativeSize = new Vector2(summaryW, 1f);
            }
            bool isPickupExpanded = expanded && selectedKind == SourceKind.Bus && workingBus.Role == XeBusRole.PickupOut;
            bool showRaw = expanded && rawExprExpanded;
            string layoutKey = $"{(int)selectedKind}|{expanded}|{isPickupExpanded}|{showRaw}";
            bool drawerGeometryChanged = !string.Equals(layoutKey, lastDrawerLayoutKey, StringComparison.Ordinal);
            lastDrawerLayoutKey = layoutKey;

            float drawerH = !expanded
                ? 0.072f
                : selectedKind switch
                {
                    SourceKind.Drive => showRaw ? 0.37f : 0.30f,
                    SourceKind.WirelessBridge => 0.20f,
                    _ => isPickupExpanded ? (showRaw ? 0.54f : 0.47f) : (showRaw ? 0.45f : 0.38f)
                };
            float detailH = expanded ? Math.Max(0.24f, 0.904f - drawerH) : 0.832f;

            if (configDrawerFrame != null)
            {
                configDrawerFrame.RectTransform.RelativeSize = new Vector2(1f, drawerH);
            }
            if (activeConfigCol != null)
            {
                activeConfigCol.RectTransform.RelativeSize = expanded ? new Vector2(0.97f, 0.92f) : new Vector2(0.96f, 0.80f);
            }
            if (configSummaryStrip != null)
            {
                configSummaryStrip.RectTransform.RelativeSize = new Vector2(1f, expanded ? Math.Clamp(0.056f / drawerH, 0.11f, 0.26f) : 1f);
            }
            if (configEditorHost != null)
            {
                float summaryFrac = Math.Clamp(0.056f / drawerH, 0.11f, 0.26f);
                configEditorHost.RectTransform.RelativeSize = new Vector2(1f, Math.Max(0.70f, 0.98f - summaryFrac));
                configEditorHost.Visible = expanded;
                configEditorHost.IgnoreLayoutGroups = !expanded;
            }
            if (detailSectionFrame != null)
            {
                detailSectionFrame.RectTransform.RelativeSize = new Vector2(1f, detailH);
            }
            if (detailsHeaderLabel != null)
            {
                detailsHeaderLabel.RectTransform.RelativeSize = new Vector2(1f, expanded ? Math.Clamp(0.044f / detailH, 0.07f, 0.16f) : 0.056f);
            }
            if (detailSectionBodyHost != null)
            {
                float hdrFrac = Math.Clamp(0.044f / detailH, 0.07f, 0.16f);
                detailSectionBodyHost.RectTransform.RelativeSize = new Vector2(1f, expanded ? Math.Max(0.80f, 0.98f - hdrFrac) : 0.926f);
            }

            if (drawerGeometryChanged)
            {
                XeUiKit.FlushLayout(rightColLayout, commitVisible: true);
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
            bool showMinimap = !configDrawerExpanded && (radarExpanded || selectedKind == SourceKind.Virtual || selectedKind == SourceKind.WirelessAp);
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
                XeUiKit.FlushLayout(detailSectionFrame, commitVisible: true);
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

                XeUiKit.SetIconButtonState(driveLockersFirstBtn, driveLockersFirstIcon, workingDrive.Priority < 0 && workingDrive.AccessMode == XeAccessMode.ReadWrite, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaFramedIconNormal);
                XeUiKit.SetIconButtonState(driveBalancedBtn, driveBalancedIcon, workingDrive.Priority == 0 && workingDrive.AccessMode == XeAccessMode.ReadWrite, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaFramedIconNormal);
                XeUiKit.SetIconButtonState(driveDisksFirstBtn, driveDisksFirstIcon, workingDrive.Priority > 0 && workingDrive.AccessMode == XeAccessMode.ReadWrite, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaFramedIconNormal);

                XeUiKit.SetIconButtonState(driveRwBtn, driveRwIcon, workingDrive.AccessMode != XeAccessMode.ReadOnly, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaFramedIconNormal);
                XeUiKit.SetIconButtonState(driveRoBtn, driveRoIcon, workingDrive.AccessMode == XeAccessMode.ReadOnly, XeRuleIconHelper.GoldActive, XeRuleIconHelper.VanillaFramedIconNormal);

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
                XeUiKit.SetIconButtonState(busRoleStorageBtn, busRoleStorageIcon, workingBus.Role == XeBusRole.Storage, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaFramedIconNormal);
                XeUiKit.SetIconButtonState(busRoleBufferBtn, busRoleBufferIcon, workingBus.Role == XeBusRole.BufferIn, XeRuleIconHelper.AllowColor, XeRuleIconHelper.VanillaFramedIconNormal);
                XeUiKit.SetIconButtonState(busRolePickupBtn, busRolePickupIcon, workingBus.Role == XeBusRole.PickupOut, XeRuleIconHelper.QuotaColor, XeRuleIconHelper.VanillaFramedIconNormal);

                if (busPriorityLabel != null)
                {
                    busPriorityLabel.Text = FormatPriorityBadge(workingBus.Priority);
                }

                bool showAccess = workingBus.Role == XeBusRole.Storage;
                if (busAccessDivider != null) { busAccessDivider.Visible = showAccess; busAccessDivider.IgnoreLayoutGroups = !showAccess; }
                if (busAccessLabel != null) { busAccessLabel.Visible = showAccess; busAccessLabel.IgnoreLayoutGroups = !showAccess; }
                if (busRwBtn != null) { busRwBtn.Visible = showAccess; busRwBtn.IgnoreLayoutGroups = !showAccess; }
                if (busRoBtn != null) { busRoBtn.Visible = showAccess; busRoBtn.IgnoreLayoutGroups = !showAccess; }
                if (busWoBtn != null) { busWoBtn.Visible = showAccess; busWoBtn.IgnoreLayoutGroups = !showAccess; }
                busRoleRow?.Recalculate();

                XeUiKit.SetIconButtonState(busRwBtn, busRwIcon, workingBus.AccessMode == XeAccessMode.ReadWrite, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaFramedIconNormal);
                XeUiKit.SetIconButtonState(busRoBtn, busRoIcon, workingBus.AccessMode == XeAccessMode.ReadOnly, XeRuleIconHelper.GoldActive, XeRuleIconHelper.VanillaFramedIconNormal);
                XeUiKit.SetIconButtonState(busWoBtn, busWoIcon, workingBus.AccessMode == XeAccessMode.WriteOnly, XeRuleIconHelper.AllowColor, XeRuleIconHelper.VanillaFramedIconNormal);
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
                NormalizeConfigGroupRowSizes(isPickup);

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
                UpdateBusTagSourceBadge();
            }
            finally
            {
                suppressControlEvents = false;
            }
        }

        private void UpdateBusTagSourceBadge()
        {
            if (busTagSourceLabel == null) { return; }
            if (selectedKind != SourceKind.Bus || selectedEntityId == 0)
            {
                busTagSourceLabel.Visible = false;
                busTagSourceLabel.IgnoreLayoutGroups = true;
                return;
            }

            string derived = string.Empty;
            if (Entity.FindEntityByID(selectedEntityId) is Item cabItem &&
                !cabItem.Removed &&
                cabItem.GetComponent<Barotrauma.Items.Components.ItemContainer>() is { } cont)
            {
                derived = AutoZoningService.ComputeTagsFromVanillaContainerTags(cont);
            }

            string allowTrim = (workingBus.AllowTags ?? string.Empty).Trim();
            string denyTrim = (workingBus.DenyTags ?? string.Empty).Trim();
            bool hasDerived = !string.IsNullOrWhiteSpace(derived);
            bool hasCustomFilter = !string.IsNullOrEmpty(allowTrim) || !string.IsNullOrEmpty(denyTrim);

            if (hasDerived && string.IsNullOrEmpty(denyTrim) &&
                string.Equals(allowTrim, derived.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                busTagSourceLabel.Text = TextManager.Get("xe.bus.tagsrc.vanilla").Fallback("Vanilla").Value;
                busTagSourceLabel.TextColor = new Color(126, 214, 198, 235);
                busTagSourceLabel.ToolTip = TextManager.GetWithVariable("xe.bus.tagsrc.tip", "%1", derived)
                    .Fallback($"Vanilla tags: {derived}");
            }
            else if (hasCustomFilter)
            {
                busTagSourceLabel.Text = TextManager.Get("xe.bus.tagsrc.custom").Fallback("Custom").Value;
                busTagSourceLabel.TextColor = XeRuleIconHelper.GoldActive;
                busTagSourceLabel.ToolTip = hasDerived
                    ? TextManager.GetWithVariable("xe.bus.tagsrc.tip", "%1", derived).Fallback($"Vanilla tags: {derived}")
                    : string.Empty;
            }
            else
            {
                busTagSourceLabel.Text = TextManager.Get("xe.bus.tagsrc.any").Fallback("Accept All").Value;
                busTagSourceLabel.TextColor = GUIStyle.TextColorDim;
                busTagSourceLabel.ToolTip = hasDerived
                    ? TextManager.GetWithVariable("xe.bus.tagsrc.tip", "%1", derived).Fallback($"Vanilla tags: {derived}")
                    : string.Empty;
            }

            busTagSourceLabel.Visible = true;
            busTagSourceLabel.IgnoreLayoutGroups = false;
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
                    chip.Frame.Color = new Color(32, 84, 54, 238);
                    chip.Icon.Color = Color.White;
                }
                else if (state == 2)
                {
                    chip.Frame.OutlineColor = ChipDenyColor;
                    chip.Frame.Color = new Color(94, 36, 32, 238);
                    chip.Icon.Color = new Color(255, 198, 184);
                }
                else
                {
                    chip.Frame.OutlineColor = new Color(96, 134, 132, 185);
                    chip.Frame.Color = new Color(28, 40, 44, 240);
                    chip.Icon.Color = new Color(196, 218, 214, 232);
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
            XeUiKit.FlushListBox(strip, 0f);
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
            XeUiKit.FlushListBox(strip, 0f);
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
            XeUiKit.FlushListBox(strip, 0f);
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
                SyncConfigDrawerLayout();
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

        private void CommitDriveConfig(bool allowUndoToast = true)
        {
            if (selectedKind != SourceKind.Drive || selectedEntityId == 0) { return; }
            ushort targetDriveId = selectedEntityId;
            var prevDrive = committedDrive.Clone();
            SyncDriveUiFromWorking();
            committedDrive = workingDrive.Clone();
            XeCommandBus.RequestUpdateDriveConfig(targetDriveId, committedDrive, Character.Controlled, terminalId);
            RebuildLeftList(force: false);

            if (allowUndoToast && !string.Equals(prevDrive.ToSignature(), committedDrive.ToSignature(), StringComparison.Ordinal))
            {
                XeToastOverlay.Show(
                    TextManager.Get("xe.msg.driveupdated").Fallback("Drive rule updated").Value,
                    XeToastTone.Undoable,
                    undoAction: () =>
                    {
                        XeCommandBus.RequestUpdateDriveConfig(targetDriveId, prevDrive.Clone(), Character.Controlled, terminalId);
                        if (selectedKind == SourceKind.Drive && selectedEntityId == targetDriveId)
                        {
                            workingDrive = prevDrive.Clone();
                            committedDrive = prevDrive.Clone();
                            SyncDriveUiFromWorking();
                            RebuildLeftList(force: false);
                        }
                    });
            }
        }

        private void CommitBusConfig(bool allowUndoToast = true)
        {
            if (selectedKind != SourceKind.Bus || selectedEntityId == 0) { return; }
            ushort targetBusId = selectedEntityId;
            var prevBus = committedBus.Clone();
            SyncBusUiFromWorking();
            committedBus = workingBus.Clone();
            XeCommandBus.RequestUpdateBusConfig(targetBusId, committedBus, Character.Controlled, terminalId);
            RebuildLeftList(force: false);

            if (allowUndoToast && !string.Equals(prevBus.ToSignature(), committedBus.ToSignature(), StringComparison.Ordinal))
            {
                XeToastOverlay.Show(
                    TextManager.Get("xe.msg.busupdated").Fallback("Container rule updated").Value,
                    XeToastTone.Undoable,
                    undoAction: () =>
                    {
                        XeCommandBus.RequestUpdateBusConfig(targetBusId, prevBus.Clone(), Character.Controlled, terminalId);
                        if (selectedKind == SourceKind.Bus && selectedEntityId == targetBusId)
                        {
                            workingBus = prevBus.Clone();
                            committedBus = prevBus.Clone();
                            SyncBusUiFromWorking();
                            SyncConfigDrawerLayout();
                            RebuildLeftList(force: false);
                        }
                    });
            }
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
            if (Authority.IsServerAuthority && XeServices.Network != null && XeServices.Network.TryGetPrimaryHostForContainer(selectedEntityId, out ushort primaryHost))
            {
                hostId = primaryHost;
            }
            if (hostId == 0 && Authority.IsServerAuthority)
            {
                var hosts = XeServices.Network?.GetBusesForContainer(selectedEntityId);
                if (hosts != null && hosts.Count > 0) { hostId = hosts[0]; }
            }
            if (hostId == 0 && currentDirectory.HasValue && currentDirectory.Value.Controllers != null && currentDirectory.Value.Controllers.Length == 1)
            {
                hostId = currentDirectory.Value.Controllers[0].ControllerId;
            }
            if (hostId == 0) { return; }

            ushort unlinkedBusId = selectedEntityId;
            ushort capturedHostId = hostId;
            var prevBusCfg = committedBus.Clone();
            XeCommandBus.RequestUnlinkBus(capturedHostId, unlinkedBusId, Character.Controlled, terminalId);
            selectedKind = SourceKind.None;
            selectedEntityId = 0;
            lastAppliedControlSignature = string.Empty;
            SyncEditorVisibility();
            RebuildDetailsPane(force: true);
            RequestDirectory();

            XeToastOverlay.Show(
                TextManager.Get("xe.msg.unlinked").Fallback("Container unlinked").Value,
                XeToastTone.Undoable,
                undoAction: () =>
                {
                    XeCommandBus.RequestLinkBus(capturedHostId, unlinkedBusId, Character.Controlled, terminalId);
                    XeCommandBus.RequestUpdateBusConfig(unlinkedBusId, prevBusCfg.Clone(), Character.Controlled, terminalId);
                    RequestDirectory();
                });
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
    }
}
#endif
