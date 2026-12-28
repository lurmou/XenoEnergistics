#if CLIENT
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using XenoEnergistics.Network;
using XenoEnergistics.Power;
using XenoEnergistics.Protocol;
using XenoEnergistics.Rendering;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace XenoEnergistics.UI
{
    public sealed partial class XePowerCoreTab
    {
        private void RebuildDeviceListIfChanged(int subId, XeSubPowerGridSnapshot wpSnap)
        {
            if (deviceListBox == null) { return; }
            UpdateRoomPickerBeacons(subId);

            var enrolled = XeWirelessPowerGridService.GetEnrolledForSubmarine(subId);
            var filtered = new List<(XeWirelessPowerEntry Entry, Item? DevItem, string RoomName, float Kw, bool Unwired)>(enrolled.Count);

            bool hasQuery = !string.IsNullOrEmpty(deviceSearchQuery);
            bool hasRoomFilter = !string.IsNullOrEmpty(deviceRoomFilter);

            for (int i = 0; i < enrolled.Count; i++)
            {
                var entry = enrolled[i];
                if (tierFilter >= 0 && (int)entry.Tier != tierFilter) { continue; }
                var dev = Entity.FindEntityByID(entry.EntityId) as Item;
                string roomName = GetRoomName(entry.EntityId);
                if (hasRoomFilter && !string.Equals(roomName, deviceRoomFilter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (hasQuery)
                {
                    string name = dev != null && !dev.Removed ? dev.Name : string.Empty;
                    string idStr = dev?.Prefab?.Identifier.Value ?? string.Empty;
                    string combinedName = string.IsNullOrEmpty(roomName) ? name : $"{name} {roomName}";
                    bool matches = XeSearchMatcher.Matches(deviceSearchQuery, combinedName, idStr);
                    if (!matches) { continue; }
                }
                float kw = XeWirelessPowerGridService.GetItemInstantWatts(dev) / 1000f;
                bool unwired = XeWirelessPowerGridService.HasUnwiredSupply(dev);
                filtered.Add((entry, dev, roomName, kw, unwired));
            }

            // Stable sort: unwired (wireless active/standby) > still wired directly, then tier, then EntityId.
            // Keeps rows stationary even when pumps/engines toggle on and off so hover & clicks never jump.
            filtered.Sort((a, b) =>
            {
                int unwiredCmp = (a.Unwired ? 0 : 1).CompareTo(b.Unwired ? 0 : 1);
                if (unwiredCmp != 0) { return unwiredCmp; }
                int tierCmp = ((int)a.Entry.Tier).CompareTo((int)b.Entry.Tier);
                if (tierCmp != 0) { return tierCmp; }
                return a.Entry.EntityId.CompareTo(b.Entry.EntityId);
            });

            int rowW = Math.Max(180, deviceListBox.Content.Rect.Width - 2);
            var structSb = new StringBuilder(filtered.Count * 10 + 32);
            structSb.Append(subId).Append('|').Append(tierFilter)
                    .Append('|').Append(deviceSearchQuery)
                    .Append('|').Append(deviceRoomFilter)
                    .Append('|').Append(rowW).Append('|');

            var sigSb = new StringBuilder(filtered.Count * 16 + 32);
            sigSb.Append(structSb);
            for (int i = 0; i < filtered.Count; i++)
            {
                var r = filtered[i];
                structSb.Append(r.Entry.EntityId).Append(':').Append((int)r.Entry.Tier).Append(';');
                sigSb.Append(r.Entry.EntityId).Append(':').Append((int)r.Entry.Tier)
                     .Append(':').Append(r.Kw.ToString("0.0"))
                     .Append(':').Append(r.Unwired ? 'U' : 'W').Append(';');
            }

            XePowerTelemetry.ComputeSubFixedXeNodeBreakdown(subId, out float cW, out float dW, out float mW, out float dpW, out float apW, out int xeNodeCount);
            float xeTotalW = cW + dW + mW + dpW + apW;
            sigSb.Append("|XN:").Append(xeNodesExpanded ? '1' : '0').Append(':').Append(xeNodeCount).Append(':').Append((int)xeTotalW);
            structSb.Append("|XN:").Append(xeNodesExpanded ? '1' : '0').Append(':').Append(xeNodeCount > 0 ? '1' : '0');
            string sig = sigSb.ToString();
            if (string.Equals(sig, lastDeviceListSignature, StringComparison.Ordinal)) { return; }
            lastDeviceListSignature = sig;

            if (emptyDeviceLabel != null)
            {
                emptyDeviceLabel.Visible = filtered.Count == 0 && xeNodeCount == 0;
            }

            string structSig = structSb.ToString();
            if (string.Equals(structSig, lastDeviceStructureSignature, StringComparison.Ordinal) &&
                deviceRowCache.Count == filtered.Count)
            {
                for (int i = 0; i < filtered.Count; i++)
                {
                    var (entry, _, room, kw, unwired) = filtered[i];
                    var row = deviceRowCache[i];
                    ResolveDeviceRowVisuals(entry, room, kw, unwired, out string statusText, out Color nameColor, out Color subColor, out LocalizedString? rowTooltip, out string lampStyle, out bool lampLit, out string tierLbl, out Color tierClr);
                    row.CurrentTier = entry.Tier;
                    XeUiKit.ApplyLampStyle(row.Lamp, lampStyle, lampLit);
                    row.TitleBlock.TextColor = nameColor;
                    row.SubBlock.Text = $"{room}  {statusText}";
                    row.SubBlock.TextColor = subColor;
                    LocalizedString rowTip = rowTooltip ?? string.Empty;
                    XeUiKit.SetClippedRowToolTip(row.TitleBlock, deviceListBox, rowTip);
                    XeUiKit.SetClippedRowToolTip(row.SubBlock, deviceListBox, rowTip);
                    XeUiKit.SetClippedRowToolTip(row.Lamp, deviceListBox, rowTip);
                    ApplyPrioritySegmentVisuals(row, entry.Tier);
                }
                return;
            }

            lastDeviceStructureSignature = structSig;
            float prevScroll = deviceListBox.BarScroll;
            deviceListBox.ClearChildren();
            deviceRowCache.Clear();
            locateButtons.Clear();

            int rowH = Math.Max(42, GUI.IntScale(44f));
            for (int i = 0; i < filtered.Count; i++)
            {
                var (entry, devItem, room, kw, unwired) = filtered[i];
                ushort devId = entry.EntityId;
                string devName = devItem != null && !devItem.Removed
                    ? devItem.Name
                    : TextManager.Get("xe.ui.unknownitem").Fallback("Device").Value;

                ResolveDeviceRowVisuals(entry, room, kw, unwired, out string statusText, out Color nameColor, out Color subColor, out LocalizedString? rowTooltip, out string devLampStyle, out bool lampLit, out _, out _);

                var rowFrame = new GUIFrame(new RectTransform(new Point(rowW, rowH), deviceListBox.Content.RectTransform, isFixedSize: true), "ListBoxElement")
                {
                    Color = XeUiPalette.BorderSubtle
                };
                var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.965f, 0.80f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.012f
                };

                var devLamp = XeUiKit.Init(XeUiKit.CreateTickBox(new RectTransform(new Vector2(0.56f, 0.56f), rowLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), string.Empty, GUIStyle.SmallFont, devLampStyle), _w =>
                {
                    _w.Selected = lampLit;
                });
                XeUiKit.MakeReadOnlyLamp(devLamp);

                var devSprite = devItem?.Prefab?.InventoryIcon ?? devItem?.Prefab?.Sprite;
                if (devSprite != null && XeRuleIconHelper.IsSpriteDrawable(devSprite))
                {
                    Color spriteClr = devItem!.Prefab.InventoryIcon != null
                        ? devItem.Prefab.InventoryIconColor
                        : devItem.Prefab.SpriteColor;
                    new GUIImage(new RectTransform(new Vector2(0.84f, 0.84f), rowLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), devSprite, scaleToFit: true)
                    {
                        Color = spriteClr,
                        CanBeFocused = false
                    };
                }

                var infoCol = new GUILayoutGroup(new RectTransform(new Vector2(0.39f, 1f), rowLayout.RectTransform), isHorizontal: false, Anchor.TopLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.02f
                };
                var titleBlock = new GUITextBlock(new RectTransform(new Vector2(1f, 0.56f), infoCol.RectTransform), devName, nameColor, GUIStyle.Font, Alignment.CenterLeft)
                {
                    Padding = Vector4.Zero,
                    AutoScaleHorizontal = true
                };
                var subBlock = new GUITextBlock(new RectTransform(new Vector2(1f, 0.42f), infoCol.RectTransform), $"{room}  {statusText}", subColor, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    Padding = Vector4.Zero,
                    AutoScaleHorizontal = true
                };
                if (rowTooltip != null)
                {
                    XeUiKit.SetClippedRowToolTip(titleBlock, deviceListBox, rowTooltip);
                    XeUiKit.SetClippedRowToolTip(subBlock, deviceListBox, rowTooltip);
                    XeUiKit.SetClippedRowToolTip(devLamp, deviceListBox, rowTooltip);
                }

                var rowRefs = new DeviceRowRefs
                {
                    EntityId = devId,
                    Lamp = devLamp,
                    TitleBlock = titleBlock,
                    SubBlock = subBlock,
                    CurrentTier = entry.Tier
                };

                var segGroup = new GUILayoutGroup(new RectTransform(new Vector2(0.30f, 0.78f), rowLayout.RectTransform, Anchor.CenterLeft), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true,
                    AbsoluteSpacing = 2
                };
                rowRefs.CritBtn = CreatePrioritySegmentButton(segGroup, XePowerPriorityTier.Critical, "xe.wpower.tier.critical", "CRIT", "xe.wpower.tier.critical.tip", "Load-sheds LAST", devId, rowRefs);
                rowRefs.StdBtn = CreatePrioritySegmentButton(segGroup, XePowerPriorityTier.Standard, "xe.wpower.tier.standard", "STD", "xe.wpower.tier.standard.tip", "Load-sheds second", devId, rowRefs);
                rowRefs.LowBtn = CreatePrioritySegmentButton(segGroup, XePowerPriorityTier.Low, "xe.wpower.tier.low", "LOW", "xe.wpower.tier.low.tip", "Load-sheds FIRST to save power", devId, rowRefs);
                ApplyPrioritySegmentVisuals(rowRefs, entry.Tier);
                deviceRowCache.Add(rowRefs);

                var locateBtn = XeUiKit.IconButton(
                    new RectTransform(new Vector2(0.84f, 0.84f), rowLayout.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                    XeRuleIconHelper.GetUiIconSprite(XeUiIcon.LocateTarget),
                    TextManager.Get("xe.tip.locate"),
                    () => LocateEntity(devId),
                    out _,
                    XeRuleIconHelper.VanillaIconNormal,
                    iconScale: 0.76f);
                XeCabinetLocatorOverlay.AttachHoldPan(locateBtn, () => devId, () => $"{devName} ({room})");
                locateButtons.Add((locateBtn, devId));

                var unenrollBtn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(0.68f, 0.68f), rowLayout.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight), Alignment.Center, "GUICancelButton"), _w =>
                {
                    _w.OnClicked = (_, _) =>
                    {
                        ushort srcId = ResolveCommandSourceEntityId();
                        XePowerPriorityTier prevTier = rowRefs.CurrentTier;
                        XeCommandBus.RequestWirelessPowerAction(srcId, devId, XeWirelessPowerAction.UnenrollDevice, prevTier, Character.Controlled, terminalId);
                        lastDeviceListSignature = string.Empty;
                        XeToastOverlay.SuppressNextServerOkEcho();
                        XeToastOverlay.Show(
                            TextManager.GetWithVariable("xe.power.dev.unenrolled.toast", "%1", devName)
                                .Fallback($"Removed {devName}").Value,
                            XeToastTone.Undoable,
                            () =>
                            {
                                XeCommandBus.RequestWirelessPowerAction(srcId, devId, XeWirelessPowerAction.EnrollDevice, prevTier, Character.Controlled, terminalId);
                                lastDeviceListSignature = string.Empty;
                            });
                        return true;
                    };
                });
                XeUiKit.SetClippedRowToolTip(unenrollBtn, deviceListBox, TextManager.Get("xe.power.dev.unenroll.tip").Fallback("Remove from wireless power"));
            }

            // Read-only collapsible summary of XE built-in auto-powered nodes (host/drive/machines/displays).
            AppendXeBuiltInNodesSection(subId, rowW, rowH);

            XeUiKit.FlushListBox(deviceListBox, prevScroll);
        }

        private GUIButton CreatePrioritySegmentButton(
            GUILayoutGroup parent,
            XePowerPriorityTier tier,
            string labelKey,
            string labelFallback,
            string tipKey,
            string tipFallback,
            ushort devId,
            DeviceRowRefs rowRefs)
        {
            var btn = XeUiKit.Init(XeUiKit.CreateButton(
                new RectTransform(new Vector2(0.32f, 1f), parent.RectTransform),
                TextManager.Get(labelKey).Fallback(labelFallback),
                Alignment.Center,
                "GUIButtonSmallFreeScale"), _w =>
            {
                _w.OnClicked = (_, _) =>
                {
                    if (rowRefs.CurrentTier == tier) { return true; }
                    rowRefs.CurrentTier = tier;
                    ApplyPrioritySegmentVisuals(rowRefs, tier);
                    XeCommandBus.RequestWirelessPowerAction(ResolveCommandSourceEntityId(), devId, XeWirelessPowerAction.CycleTier, tier, Character.Controlled, terminalId);
                    lastDeviceListSignature = string.Empty;
                    return true;
                };
            });
            btn.TextBlock.AutoScaleHorizontal = true;
            btn.TextBlock.Padding = Vector4.Zero;
            if (deviceListBox != null)
            {
                XeUiKit.SetClippedRowToolTip(btn, deviceListBox, TextManager.Get(tipKey).Fallback(tipFallback));
            }
            return btn;
        }

        private static void ApplyPrioritySegmentVisuals(DeviceRowRefs row, XePowerPriorityTier activeTier)
        {
            SetSegStyle(row.CritBtn, activeTier == XePowerPriorityTier.Critical, XeUiPalette.WithAlpha(XeUiPalette.DangerBtnPressed, 240), GUIStyle.Yellow);
            SetSegStyle(row.StdBtn, activeTier == XePowerPriorityTier.Standard, XeUiPalette.WithAlpha(XeUiPalette.DividerFaint, 240), XeUiPalette.WithAlpha(XeUiPalette.BorderSubtle, 255));
            SetSegStyle(row.LowBtn, activeTier == XePowerPriorityTier.Low, XeUiPalette.NeutralBtnHover, XeUiPalette.TextCyan);
        }

        private static void SetSegStyle(GUIButton btn, bool active, Color activeBg, Color activeFg)
        {
            if (btn == null) { return; }
            btn.Color = active ? activeBg : XeUiPalette.WithAlpha(XeUiPalette.PanelCardAlt, 185);
            btn.HoverColor = active ? activeBg * 1.15f : XeUiPalette.WithAlpha(XeUiPalette.NeutralBtnHover, 225);
            btn.PressedColor = activeBg;
            btn.TextColor = active ? activeFg : XeUiPalette.WithAlpha(XeUiPalette.TextSubtle, 195);
            btn.TextBlock?.OverrideTextColor(btn.TextColor);
        }

        private void AppendXeBuiltInNodesSection(int subId, int rowW, int rowH)
        {
            if (deviceListBox == null || subId == 0) { return; }
            var xeNodes = new List<(Item Item, string Room, float Watts)>();
            float totalW = 0f;
            var allNodes = XenoEnergistics.Network.XeNodeRegistry.GetNodes();
            for (int i = 0; i < allNodes.Count; i++)
            {
                var node = allNodes[i];
                if (node == null || node.Removed || node.ParentInventory != null || node.Submarine?.ID != subId) { continue; }
                if (!XePowerTelemetry.IsFixedPoweredXeNode(node)) { continue; }
                float w = XePowerTelemetry.GetActiveXeNodeWatts(node, out _, out _);
                totalW += w;
                xeNodes.Add((node, XeSubmarineMinimapWidget.ResolveHullRoomName(node.CurrentHull), w));
            }
            if (xeNodes.Count == 0) { return; }

            XeCollapsibleSection.AddHeader(
                deviceListBox,
                "sec:xenodes",
                TextManager.Get("xe.power.nodes.header").Fallback("XE Built-in Nodes (Auto-Powered)").Value,
                null,
                XeUiPalette.AccentTeal,
                rowW,
                Math.Max(24, GUI.IntScale(26f)),
                !xeNodesExpanded,
                () =>
                {
                    xeNodesExpanded = !xeNodesExpanded;
                    lastDeviceListSignature = string.Empty;
                    lastDeviceStructureSignature = string.Empty;
                    RebuildDeviceListIfChanged(subId, default);
                },
                XeUiPalette.WithAlpha(XeUiPalette.PanelChip, 175),
                countTextOverride: $"{xeNodes.Count}  {totalW / 1000f:0.00}kW");

            if (!xeNodesExpanded) { return; }

            string standbyLabel = TextManager.Get("xe.power.dev.standby").Fallback("Standby").Value;
            xeNodes.Sort(static (a, b) => b.Watts.CompareTo(a.Watts));
            for (int i = 0; i < xeNodes.Count; i++)
            {
                var (nodeItem, room, watts) = xeNodes[i];
                ushort nodeId = nodeItem.ID;
                string nodeName = nodeItem.Name;
                bool active = watts > 0.01f;
                var rowFrame = new GUIFrame(new RectTransform(new Point(rowW, rowH), deviceListBox.Content.RectTransform, isFixedSize: true), "ListBoxElement")
                {
                    Color = XeUiPalette.WithAlpha(XeUiPalette.PanelCard, 165)
                };
                var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.965f, 0.80f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.012f
                };
                var lamp = XeUiKit.Init(XeUiKit.CreateTickBox(
                    new RectTransform(new Vector2(0.56f, 0.56f), rowLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight),
                    string.Empty,
                    GUIStyle.SmallFont,
                    active ? "IndicatorLightGreen" : "IndicatorLightYellow"), _w =>
                {
                    _w.Selected = active;
                });
                XeUiKit.MakeReadOnlyLamp(lamp);

                var sp = nodeItem.Prefab?.InventoryIcon ?? nodeItem.Prefab?.Sprite;
                if (sp != null && XeRuleIconHelper.IsSpriteDrawable(sp))
                {
                    new GUIImage(new RectTransform(new Vector2(0.84f, 0.84f), rowLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), sp, scaleToFit: true)
                    {
                        Color = nodeItem.Prefab!.InventoryIcon != null ? nodeItem.Prefab.InventoryIconColor : nodeItem.Prefab.SpriteColor,
                        CanBeFocused = false
                    };
                }

                var infoCol = new GUILayoutGroup(new RectTransform(new Vector2(0.70f, 1f), rowLayout.RectTransform), isHorizontal: false, Anchor.TopLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.02f
                };
                new GUITextBlock(new RectTransform(new Vector2(1f, 0.56f), infoCol.RectTransform), nodeName, active ? Color.LightCyan : GUIStyle.TextColorNormal, GUIStyle.Font, Alignment.CenterLeft)
                {
                    Padding = Vector4.Zero,
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
                new GUITextBlock(new RectTransform(new Vector2(1f, 0.42f), infoCol.RectTransform), active ? $"{room}  {watts:0}W" : $"{room}  {standbyLabel}", XeUiPalette.WithAlpha(XeUiPalette.TextSlateCyan, 235), GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    Padding = Vector4.Zero,
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };

                var locBtn = XeUiKit.IconButton(
                    new RectTransform(new Vector2(0.82f, 0.82f), rowLayout.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                    XeRuleIconHelper.GetUiIconSprite(XeUiIcon.LocateTarget),
                    TextManager.Get("xe.tip.locate"),
                    () => LocateEntity(nodeId),
                    out _,
                    XeRuleIconHelper.VanillaIconNormal,
                    iconScale: 0.74f);
                XeCabinetLocatorOverlay.AttachHoldPan(locBtn, () => nodeId, () => $"{nodeName} ({room})");
                locateButtons.Add((locBtn, nodeId));
            }
        }

        private static void ResolveDeviceRowVisuals(
            XeWirelessPowerEntry entry,
            string room,
            float kw,
            bool unwired,
            out string statusText,
            out Color nameColor,
            out Color subColor,
            out LocalizedString? rowTooltip,
            out string lampStyle,
            out bool lampLit,
            out string tierLbl,
            out Color tierClr)
        {
            rowTooltip = null;
            if (!unwired)
            {
                statusText = TextManager.Get("xe.power.dev.wiredpending").Fallback("Wired (Unplug)").Value;
                nameColor = GUIStyle.Orange;
                subColor = GUIStyle.Orange;
                rowTooltip = TextManager.Get("xe.power.dev.wiredpending.tip");
                lampStyle = "IndicatorLightYellow";
                lampLit = true;
            }
            else if (kw > 0.01f)
            {
                statusText = $"{kw:0.0}kW";
                nameColor = entry.Tier switch
                {
                    XePowerPriorityTier.Critical => GUIStyle.Yellow,
                    XePowerPriorityTier.Low => XeUiPalette.AccentBlue,
                    _ => Color.LightCyan
                };
                subColor = XeUiPalette.WithAlpha(XeUiPalette.TextSlateCyan, 240);
                lampStyle = "IndicatorLightGreen";
                lampLit = true;
            }
            else
            {
                statusText = TextManager.Get("xe.power.dev.standby").Fallback("Standby").Value;
                nameColor = GUIStyle.TextColorBright;
                subColor = XeUiPalette.WithAlpha(XeUiPalette.TextMutedGray, 225);
                lampStyle = "IndicatorLightYellow";
                lampLit = false;
            }

            tierClr = entry.Tier switch
            {
                XePowerPriorityTier.Critical => GUIStyle.Yellow,
                XePowerPriorityTier.Low => GUIStyle.Blue,
                _ => GUIStyle.TextColorBright
            };
            tierLbl = entry.Tier switch
            {
                XePowerPriorityTier.Critical => TextManager.Get("xe.wpower.tier.critical").Fallback("CRIT").Value,
                XePowerPriorityTier.Low => TextManager.Get("xe.wpower.tier.low").Fallback("LOW").Value,
                _ => TextManager.Get("xe.wpower.tier.standard").Fallback("STD").Value
            };
        }

        private GUIButton MakeHubModeBtn(GUILayoutGroup row, XePowerHubMode mode, XeUiIcon icon, string key, string fallback, string tipKey, out GUIImage iconImg, out GUITextBlock textBlock)
        {
            return XeUiKit.CreateIconLabelButton(
                new RectTransform(new Vector2(0.325f, 1f), row.RectTransform),
                XeRuleIconHelper.GetUiIconSprite(icon),
                TextManager.Get(key).Fallback(fallback),
                TextManager.Get(tipKey),
                () =>
                {
                    var ctrl = FindPrimaryController();
                    if (ctrl?.Item == null) { return; }
                    XeCommandBus.RequestUpdatePowerHubMode(ctrl.Item.ID, mode, Character.Controlled, terminalId);
                    RefreshLive(forceSyncControls: false);
                },
                out iconImg,
                out textBlock,
                style: "GUIButtonSmall",
                iconRatio: 0.25f,
                iconScale: 0.78f);
        }

        private void SendControllerConfigUpdate()
        {
            var ctrl = FindPrimaryController();
            if (ctrl?.Item == null || ctrl.Item.Removed) { return; }

            XeCommandBus.RequestUpdateControllerConfig(
                ctrl.Item.ID,
                new XeControllerConfig
                {
                    StorageIdTags = workingStorageTags ?? string.Empty,
                    AdminIdTags = workingAdminTags ?? string.Empty,
                    CraftIdTags = workingCraftTags ?? string.Empty,
                    RestartDelaySeconds = Math.Clamp(workingRestartDelay, 0f, 30f)
                },
                Character.Controlled,
                terminalId);
        }

        private int GetTerminalSubmarineId()
        {
            return XeGridAnchor.ResolveForTerminal(terminalId, Character.Controlled?.TeamID ?? CharacterTeamType.None).ControllerSubmarine?.ID ?? 0;
        }

        private ushort ResolveCommandSourceEntityId()
        {
            var ctrl = FindPrimaryController();
            if (ctrl?.Item != null && !ctrl.Item.Removed) { return ctrl.Item.ID; }
            return terminalId;
        }

        private XeControllerComponent? FindPrimaryController()
        {
            int subId = GetTerminalSubmarineId();
            var primary = XeEnergyPoolService.ResolvePrimaryController(subId);
            if (primary != null)
            {
                return primary;
            }
            if (Authority.IsServerAuthority &&
                terminalId != 0 &&
                XeServices.Network?.ResolveGridForTerminal(terminalId, Character.Controlled) is { ControllerId: > 0 } termGrid &&
                Entity.FindEntityByID(termGrid.ControllerId) is Item gridCtrlItem &&
                !gridCtrlItem.Removed &&
                (subId == 0 || gridCtrlItem.Submarine?.ID == subId) &&
                gridCtrlItem.GetComponent<XeControllerComponent>() is { } gridCtrl)
            {
                return gridCtrl;
            }
            return null;
        }

        private IReadOnlyList<ushort> FindEnergyCellDriveIds()
        {
            energyCellDriveIds.Clear();
            int subId = GetTerminalSubmarineId();

            if (currentDirectory.HasValue && currentDirectory.Value.Drives != null)
            {
                var drives = currentDirectory.Value.Drives;
                for (int i = 0; i < drives.Length; i++)
                {
                    if (DriveContainsEnergyCell(drives[i].DriveId))
                    {
                        energyCellDriveIds.Add(drives[i].DriveId);
                    }
                }
            }

            if (energyCellDriveIds.Count == 0 && subId != 0)
            {
                var nodes = XenoEnergistics.Network.XeNodeRegistry.GetNodes();
                for (int i = 0; i < nodes.Count; i++)
                {
                    var n = nodes[i];
                    if (n == null || n.Removed || n.ParentInventory != null || n.Submarine?.ID != subId) { continue; }
                    if (n.GetComponent<XeDriveComponent>() != null && DriveContainsEnergyCell(n.ID))
                    {
                        energyCellDriveIds.Add(n.ID);
                    }
                }
            }

            return energyCellDriveIds;
        }

        private static bool DriveContainsEnergyCell(ushort driveId)
        {
            if (Entity.FindEntityByID(driveId) is not Item driveItem || driveItem.Removed) { return false; }
            if (driveItem.ConditionPercentage < XeGridBuilder.MinConditionPercentage) { return false; }
            var inv = driveItem.GetComponent<ItemContainer>()?.Inventory;
            if (inv == null) { return false; }
            for (int s = 0; s < inv.Capacity; s++)
            {
                foreach (var it in inv.GetItemsAt(s))
                {
                    if (it != null && !it.Removed && it.GetComponent<XeEnergyCellComponent>() != null)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private void LocateEnergyCellDrives()
        {
            var ids = FindEnergyCellDriveIds();
            if (ids.Count == 0)
            {
                TerminalViewModel.SetFeedbackForTerminal(terminalId, XeCommandResult.Fail(XeResultCode.ItemNotFound, "xe.power.matrix.nocells"));
                return;
            }
            string label = TextManager.Get("xe.power.matrix").Fallback("XE Energy Matrix").Value;
            XeCabinetLocatorOverlay.Highlight(ids, label);
            XeCabinetLocatorOverlay.CloseActiveTerminalForLocate(terminalId);
            TerminalViewModel.SetFeedbackForTerminal(terminalId, XeCommandResult.Ok(ids.Count, "xe.msg.located"));
        }

        private static readonly Identifier MobileBatteryTag = new("mobilebattery");

        private static Item? FindControllerBattery(Item controllerItem)
        {
            var inv = controllerItem.GetComponent<ItemContainer>()?.Inventory;
            if (inv == null) { return null; }
            for (int i = 0; i < inv.Capacity; i++)
            {
                foreach (var it in inv.GetItemsAt(i))
                {
                    if (it != null && !it.Removed && it.HasTag(MobileBatteryTag)) { return it; }
                }
            }
            return null;
        }

        private void LocateEntity(ushort entityId)
        {
            if (entityId == 0) { return; }
            string label = Entity.FindEntityByID(entityId) is Item item && !item.Removed
                ? $"{item.Name} ({GetRoomName(entityId)})"
                : GetRoomName(entityId);
            XeCabinetLocatorOverlay.Highlight(new[] { entityId }, label);
            XeCabinetLocatorOverlay.CloseActiveTerminalForLocate(terminalId);
            TerminalViewModel.SetFeedbackForTerminal(terminalId, XeCommandResult.Ok(1, "xe.msg.located"));
        }

        private void OpenOrLocateDevice(ushort devId)
        {
            if (Entity.FindEntityByID(devId) is Item targetItem && !targetItem.Removed &&
                Character.Controlled is { } actor && !actor.Removed)
            {
                if (actor.CanInteractWith(targetItem))
                {
                    actor.SelectedItem = targetItem;
                    return;
                }
            }
            LocateEntity(devId);
        }

        private static string GetRoomName(ushort entityId) => XeUiPalette.GetRoomName(entityId);
    }
}
#endif
