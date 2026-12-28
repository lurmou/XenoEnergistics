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
                                _ => hasFilter ? XeUiPalette.WithAlpha(XeUiPalette.BorderSubtle, 255) : GUIStyle.TextColorNormal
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
                            titleColor: XeUiPalette.ChartXeLoad,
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
                    : (ratio >= 0.75f ? ChipDenyColor : XeUiPalette.WithAlpha(XeUiPalette.BorderSubtle, 255));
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
                XeUiPalette.WithAlpha(XeUiPalette.PanelChip, 175));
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
                Color = XeUiPalette.WithAlpha(XeUiPalette.BorderSubtle, 125),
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
                    : (ratio >= 0.75f ? ChipDenyColor : XeUiPalette.WithAlpha(XeUiPalette.BorderSubtle, 255));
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
    }
}
#endif
