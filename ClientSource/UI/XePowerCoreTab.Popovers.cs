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
            wirelessLamp = XeUiKit.Init(XeUiKit.CreateTickBox(new RectTransform(Vector2.One, wirelessLampHoverHost.RectTransform, Anchor.CenterLeft), string.Empty, GUIStyle.SmallFont, "IndicatorLightGreen"), _w =>
            {
                _w.Selected = true;
            });
            wirelessLamp.TextBlock.AutoScaleHorizontal = true;
            XeUiKit.MakeReadOnlyLamp(wirelessLamp);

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
            profileDropDown = XeUiKit.CreateDropDown(
                new RectTransform(new Vector2(0.35f, 1f), controlsRow.RectTransform),
                elementCount: 4,
                buttonToolTip: TextManager.Get("xe.power.profile.tip").Fallback("Select active wireless power load-shedding profile"));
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

            tierFilterDropDown = XeUiKit.CreateDropDown(
                new RectTransform(new Vector2(0.33f, 1f), controlsRow.RectTransform),
                elementCount: 4,
                buttonToolTip: TextManager.Get("xe.power.tierfilter.tip").Fallback("Filter wireless devices by priority tier"));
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

            bulkActionBtn = XeUiKit.IconButton(
                new RectTransform(new Vector2(0.92f, 0.92f), controlsRow.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ActionMenu),
                TextManager.Get("xe.power.bulk.tip").Fallback("Enroll all submarine devices or clear all wireless power links"),
                ToggleBulkActionPopover,
                out _,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.72f);

            XeUiKit.PopulateToolbarExtras(controlsRow, "power.header.actions", 0.92f);

            // Row 2: Search + Compact Room Map Icon Button
            var searchRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.27f), topBox.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            deviceSearchBox = XeUiKit.CreateSearchBox(
                new RectTransform(new Vector2(0.88f, 1f), searchRow.RectTransform),
                deviceSearchQuery,
                TextManager.Get("xe.power.search.tip").Fallback("Filter wireless devices by name or room..."),
                text =>
                {
                    string next = text.Trim();
                    if (!string.Equals(next, deviceSearchQuery, StringComparison.Ordinal))
                    {
                        deviceSearchQuery = next;
                        lastDeviceListSignature = string.Empty;
                        RefreshLive(forceSyncControls: false);
                    }
                });

            roomFilterHost = new GUILayoutGroup(new RectTransform(new Vector2(0.105f, 1f), searchRow.RectTransform, Anchor.CenterRight), isHorizontal: true, Anchor.CenterRight)
            {
                Stretch = false,
                RelativeSpacing = 0.03f
            };
            roomFilterBtn = XeUiKit.Init(XeUiKit.CreateButton(
                new RectTransform(new Vector2(0.96f, 0.96f), roomFilterHost.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                string.Empty,
                Alignment.Center,
                "GUIButtonSmallFreeScale"), _w =>
            {
                _w.ToolTip = TextManager.Get("xe.power.room.btn.tip").Fallback("Open submarine room map and click a room to filter wireless devices");
                _w.OnClicked = (_, _) =>
                {
                    ToggleRoomPickerPopover();
                    return true;
                };
            });
            roomFilterBtn.TextBlock.AutoScaleHorizontal = true;
            roomFilterIcon = new GUIImage(new RectTransform(new Vector2(0.76f, 0.76f), roomFilterBtn.RectTransform, Anchor.Center), XeRuleIconHelper.GetUiIconSprite(XeUiIcon.RadarMap), scaleToFit: true)
            {
                CanBeFocused = false,
                Color = XeRuleIconHelper.VanillaFramedIconNormal
            };

            roomFilterClearBtn = XeUiKit.Init(XeUiKit.CreateButton(
                new RectTransform(new Vector2(0.84f, 0.84f), roomFilterHost.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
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

            var listHolder = new GUIFrame(new RectTransform(new Vector2(1f, 0.76f), rightCol.RectTransform), "InnerFrameDark");
            deviceListBox = XeUiKit.Init(XeUiKit.CreateListBox(new RectTransform(new Vector2(0.98f, 0.96f), listHolder.RectTransform, Anchor.Center), isHorizontal: false), _w =>
            {
                _w.ScrollBarVisible = true;
                _w.KeepSpaceForScrollBar = true;
                _w.Spacing = 3;
            });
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

            var enrollAllBtn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(1f, 0.44f), col.RectTransform), TextManager.Get("xe.wpower.enrollsub").Fallback("Enroll Whole Sub"), Alignment.Center, "GUIButtonSmall"), _w =>
            {
                _w.ToolTip = TextManager.Get("xe.tip.enrollall");
                _w.OnClicked = (_, _) =>
                {
                    ushort srcId = ResolveCommandSourceEntityId();
                    XeCommandBus.RequestWirelessPowerAction(srcId, 0, XeWirelessPowerAction.EnrollSubmarine, XePowerPriorityTier.Standard, Character.Controlled, terminalId);
                    CloseBulkActionPopover();
                    return true;
                };
            });
            enrollAllBtn.TextBlock.AutoScaleHorizontal = true;

            var clearAllBtn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(1f, 0.44f), col.RectTransform), TextManager.Get("xe.wpower.unenrollall").Fallback("Clear All"), Alignment.Center, "GUIButtonSmall"), _w =>
            {
                _w.ToolTip = TextManager.Get("xe.tip.removeall");
                _w.TextColor = GUIStyle.Orange;
                _w.OnClicked = (_, _) =>
                {
                    ushort srcId = ResolveCommandSourceEntityId();
                    int subId = GetTerminalSubmarineId();
                    var enrolled = XeWirelessPowerGridService.GetEnrolledForSubmarine(subId);
                    var undoSnap = new List<(ushort EntityId, XePowerPriorityTier Tier)>(enrolled.Count);
                    for (int i = 0; i < enrolled.Count; i++)
                    {
                        undoSnap.Add((enrolled[i].EntityId, enrolled[i].Tier));
                    }
                    XeCommandBus.RequestWirelessPowerAction(srcId, 0, XeWirelessPowerAction.UnenrollAll, XePowerPriorityTier.Standard, Character.Controlled, terminalId);
                    CloseBulkActionPopover();
                    if (undoSnap.Count > 0)
                    {
                        XeToastOverlay.SuppressNextServerOkEcho();
                        XeToastOverlay.Show(
                            TextManager.GetWithVariable("xe.wpower.unenrollall.toast", "%1", undoSnap.Count.ToString())
                                .Fallback($"Removed {undoSnap.Count} wireless power devices").Value,
                            XeToastTone.Undoable,
                            () =>
                            {
                                for (int i = 0; i < undoSnap.Count; i++)
                                {
                                    XeCommandBus.RequestWirelessPowerAction(srcId, undoSnap[i].EntityId, XeWirelessPowerAction.EnrollDevice, undoSnap[i].Tier, Character.Controlled, terminalId);
                                }
                                lastDeviceListSignature = string.Empty;
                            });
                    }
                    return true;
                };
            });
            clearAllBtn.TextBlock.AutoScaleHorizontal = true;
            XeUiKit.ApplyDangerButtonStyle(clearAllBtn);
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
                CloseGridPickerOverlay();
                bulkActionPopover.Visible = true;
                bulkPopoverJustOpened = true;
                if (bulkActionBtn != null) { bulkActionBtn.Selected = true; }
                XeUiKit.FlushLayout(bulkActionPopover, commitVisible: true);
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
            (roomPickerPopover, roomPickerMap) = XeRoomFilterPopover.Build(root, new XeRoomFilterPopover.Config
            {
                TerminalId = terminalId,
                Size = new Vector2(0.545f, 0.68f),
                Offset = new Vector2(0.008f, 0.06f),
                Title = TextManager.Get("xe.power.room.title").Fallback("Filter Wireless Devices by Room"),
                TitleColor = Color.LightCyan,
                Hint = TextManager.Get("xe.power.room.hint").Fallback("Click any room to filter & auto-close  Cyan = has devices  Gold = active"),
                HintColor = GUIStyle.TextColorDim,
                TooltipWithNodesKey = "xe.power.room.tipnodes",
                TooltipEmptyKey = "xe.power.room.tipempty",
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
                ClosePermissionPicker();
                CloseCoreSettingsOverlay();
                CloseGridPickerOverlay();
                CloseBulkActionPopover();
                roomPickerPopover.Visible = true;
                roomPopoverJustOpened = true;
                UpdateRoomPickerBeacons(GetTerminalSubmarineId());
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
                float kw = XeWirelessPowerGridService.GetItemInstantWatts(dev);
                Color beaconClr = !unwired
                    ? GUIStyle.Orange
                    : (kw > 1f ? Color.LightCyan : GUIStyle.TextColorDim);
                beacons.Add(new XeMinimapBeacon
                {
                    EntityId = entry.EntityId,
                    Color = beaconClr,
                    Label = dev.Name,
                    FillRatio = kw > 1f ? 1f : 0.25f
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
                float flowW = XePowerTelemetry.ResolveFlowForDisplay(in poolSnap);
                float idleBand = XePowerTelemetry.FlowIdleDeadbandWatts;
                bool isFull = poolSnap.CapacityWMin > 0.01f &&
                              (poolSnap.ChargeRatio >= 0.999f ||
                               (poolSnap.CapacityWMin - poolSnap.StoredWMin) <= XeEnergyPoolService.FullChargeSnapRemainingWMin + 0.05f);
                string flowKwAbs = $"{Math.Abs(flowW):0}";
                string etaText;
                if (poolSnap.CapacityWMin <= 0.01f)
                {
                    etaText = TextManager.Get("xe.power.matrix.balanced").Fallback("Standby").Value;
                }
                else if (Math.Abs(flowW) >= idleBand && XeEnergyPoolService.DecomposeEta(poolSnap.EtaSeconds, out bool isCharging, out int etaMin, out int etaSec))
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
                else if (isFull)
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
                Color chargeClr = poolSnap.CapacityWMin <= 0.01f ? GUIStyle.TextColorDim : (matrixLow ? GUIStyle.Red : (matrixMid ? GUIStyle.Orange : GUIStyle.Green));
                Color etaClr = flowW >= idleBand ? Color.LightCyan : (flowW <= -idleBand ? GUIStyle.Orange : GUIStyle.TextColorNormal);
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

            if (trendStatusLabel != null)
            {
                bool docked = XePowerTelemetry.IsDockedToOutpost(subId);
                float netW = XePowerTelemetry.ResolveFlowForDisplay(in poolSnap);
                bool hasLatestTrend = XePowerTrendHistory.TryGetLatest(subId, out var latestTrend);
                float genW = hasLatestTrend ? latestTrend.ReactorOutputWatts : 0f;
                float shipBatW = hasLatestTrend ? latestTrend.VanillaBatteryWatts : 0f;
                float gridV = hasLatestTrend ? latestTrend.GridVoltage : (ctrl?.Voltage ?? 0f);
                if (Authority.IsClientOnly && XePowerTelemetrySync.TryGetSyncedSnapshot(subId, out var authTrend))
                {
                    docked = authTrend.IsShorePower;
                    genW = authTrend.SupplyWatts;
                    shipBatW = authTrend.VanillaBatteryWatts;
                    gridV = authTrend.GridVoltage;
                    hasLatestTrend = true;
                }

                if (wpSnap.IsShedding)
                {
                    trendStatusLabel.Text = TextManager.Get("xe.power.status.shedding").Fallback("Wireless Shedding").Value;
                    trendStatusLabel.TextColor = GUIStyle.Red;
                }
                else if (netW <= -XePowerTelemetry.FlowIdleDeadbandWatts)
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
            XeUiKit.SetIconLabelButtonColors(hubModeXeBtn, hubModeXeIcon, hubModeXeLabel, activeHubMode == XePowerHubMode.XeOnly, XeUiPalette.TextMintBright, XeUiPalette.TextDim, alsoStyleBg: true);
            XeUiKit.SetIconLabelButtonColors(hubModePeakBtn, hubModePeakIcon, hubModePeakLabel, activeHubMode == XePowerHubMode.PeakShave, XeUiPalette.TextMintBright, XeUiPalette.TextDim, alsoStyleBg: true);
            XeUiKit.SetIconLabelButtonColors(hubModeFullBtn, hubModeFullIcon, hubModeFullLabel, activeHubMode == XePowerHubMode.FullEmergency, XeUiPalette.TextMintBright, XeUiPalette.TextDim, alsoStyleBg: true);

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
                XeUiKit.SyncSliderValue(hubReserveSlider, curRes * 100f);
                XeUiKit.SyncSliderValue(hubChargeCapSlider, curCap * 100f);
                XeUiKit.SyncSliderValue(ctrlDelaySlider, workingRestartDelay);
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
                    ("%2", $"{wpSnap.TotalDemandWatts:0}"),
                    ("%3", healthText))
                    .Fallback($"Wireless: {wpSnap.EnrolledCount} dev  {wpSnap.TotalDemandWatts:0} kW  {healthText}").Value;
                XeUiKit.ApplyLampStyle(wirelessLamp, lampStyle, wpSnap.EnrolledCount > 0);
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
                    ("%1", $"{wpSnap.Ema5sDemandWatts:0}"),
                    ("%2", $"{wpSnap.Ema30sDemandWatts:0}"))
                    .Fallback($"5s:{wpSnap.Ema5sDemandWatts:0} / 30s:{wpSnap.Ema30sDemandWatts:0}kW").Value;
                float supplyW = 0f, shipBatW = 0f, otherWiredW = 0f;
                bool isDocked = XePowerTelemetry.IsDockedToOutpost(subId);
                if (Authority.IsClientOnly && XePowerTelemetrySync.TryGetSyncedSnapshot(subId, out var authBal))
                {
                    supplyW = Math.Max(0f, authBal.SupplyWatts); shipBatW = Math.Max(0f, authBal.VanillaBatteryWatts);
                    otherWiredW = Math.Max(0f, authBal.OtherWiredLoadWatts); isDocked = authBal.IsShorePower;
                    lastTier0W = authBal.Tier0DemandWatts; lastTier1W = authBal.Tier1DemandWatts; lastTier2W = authBal.Tier2DemandWatts;
                }
                else
                {
                    if (XePowerTrendHistory.TryGetLatest(subId, out var latest))
                    {
                        supplyW = Math.Max(0f, latest.ReactorOutputWatts); shipBatW = Math.Max(0f, latest.VanillaBatteryWatts);
                        otherWiredW = Math.Max(0f, latest.OtherWiredLoadWatts);
                    }
                    lastTier0W = wpSnap.Tier0DemandWatts; lastTier1W = wpSnap.Tier1DemandWatts; lastTier2W = wpSnap.Tier2DemandWatts;
                }
                float supplyKw = supplyW + shipBatW;
                string supplyKey = isDocked ? "xe.power.dockedline" : "xe.power.reactorline";
                string supplyTxt = TextManager.GetWithVariable(supplyKey, "%1", $"{supplyKw:0}")
                    .Fallback($"Supply: {supplyKw:0} kW").Value;
                wirelessEmaLabel.SetRichText(XeUiPalette.JoinMetrics(
                    $"‖color:#c8d6dc‖{emaTxt}‖color:end‖",
                    $"‖color:#ebf4f6‖{supplyTxt}‖color:end‖"));

                lastPowerBalance = XePowerTelemetry.ComputeSubPowerBalance(subId, in poolSnap, in wpSnap, supplyW, shipBatW, otherWiredW);
                hasPowerBalanceSnapshot = true;
                wirelessEmaLabel.ToolTip = string.Empty;
                if (trendLegendComp != null) { trendLegendComp.ToolTip = string.Empty; }
                if (trendGraphComp != null) { trendGraphComp.ToolTip = string.Empty; }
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

            RebuildDeviceListIfChanged(subId);
        }
    }
}
#endif
