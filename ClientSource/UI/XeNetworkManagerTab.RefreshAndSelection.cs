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
                    SourceKind.Drive => showRaw ? 0.39f : 0.32f,
                    SourceKind.WirelessBridge => 0.20f,
                    _ => isPickupExpanded ? (showRaw ? 0.57f : 0.50f) : (showRaw ? 0.48f : 0.41f)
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
    }
}
#endif
