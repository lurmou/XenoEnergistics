#if CLIENT
using System;
using System.Collections.Generic;
using System.Text;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using XenoEnergistics.Core;
using XenoEnergistics.Power;
using XenoEnergistics.Rendering;

namespace XenoEnergistics.UI
{
    public sealed partial class XePowerCoreTab
    {
        private int workingPowerGridAnchorId;
        private GUITextBlock? powerGridSummaryLabel;
        private GUIButton? powerGridSelectBtn;
        private GUIFrame? gridPickerBackdrop;
        private GUITextBlock? gridPickerBannerLabel;
        private GUIListBox? gridPickerListBox;
        private string lastGridPickerSignature = string.Empty;
        private readonly List<XeSubPowerGridOption> gridOptionsScratch = new();

        public IReadOnlyList<XeSubPowerGridOption>? DebugGridOptionsOverride { get; set; }
        public void DebugOpenGridPicker() => OpenGridPickerOverlay();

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
                    RestartDelaySeconds = Math.Clamp(workingRestartDelay, 0f, 30f),
                    AutoReturnDeconOutput = ctrl.AutoReturnDeconOutput,
                    PowerGridAnchorId = workingPowerGridAnchorId
                },
                Character.Controlled,
                terminalId);
        }

        private void BuildPowerGridRow(GUILayoutGroup coreBody)
        {
            var gridRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.145f), coreBody.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.24f, 1f), gridRow.RectTransform), TextManager.Get("xe.power.grid.label").Fallback("Power Grid"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                ToolTip = TextManager.Get("xe.power.grid.tip"),
                AutoScaleHorizontal = true
            };
            powerGridSummaryLabel = new GUITextBlock(new RectTransform(new Vector2(0.66f, 1f), gridRow.RectTransform), string.Empty, XeUiPalette.TextCyan, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                ToolTip = TextManager.Get("xe.power.grid.tip"),
                AutoScaleHorizontal = true
            };
            powerGridSelectBtn = XeUiKit.IconButton(
                new RectTransform(new Vector2(0.96f, 0.96f), gridRow.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.TabPower),
                $"{TextManager.Get("xe.power.grid.select.btn").Fallback("Select Power Grid").Value}\n{TextManager.Get("xe.power.grid.tip").Value}",
                OpenGridPickerOverlay,
                out _,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.74f);
        }

        private void BuildGridPickerOverlay(GUIFrame root)
        {
            gridPickerBackdrop = new GUIFrame(new RectTransform(Vector2.One, root.RectTransform), style: null, color: XeUiPalette.BackdropHeavy)
            {
                Visible = false,
                IgnoreLayoutGroups = true,
                CanBeFocused = true
            };

            var modal = new GUIFrame(new RectTransform(new Vector2(0.66f, 0.74f), gridPickerBackdrop.RectTransform, Anchor.Center), "GUIFrame")
            {
                CanBeFocused = true
            };
            new GUIFrame(new RectTransform(new Vector2(0.984f, 0.972f), modal.RectTransform, Anchor.Center), null)
            {
                Color = XeUiPalette.PanelDark,
                CanBeFocused = false
            };

            var col = new GUILayoutGroup(new RectTransform(new Vector2(0.94f, 0.92f), modal.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };

            var hdr = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.10f), col.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.86f, 1f), hdr.RectTransform), TextManager.Get("xe.power.grid.picker.title").Fallback("Select Host Power Grid"), XeUiPalette.StatusGold, GUIStyle.SubHeadingFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(0.84f, 0.84f), hdr.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight), string.Empty, Alignment.Center, "GUICancelButton"), _w =>
            {
                _w.ToolTip = TextManager.Get("xe.perm.close").Fallback("Close");
                _w.OnClicked = (_, _) =>
                {
                    CloseGridPickerOverlay();
                    return true;
                };
            });

            gridPickerBannerLabel = new GUITextBlock(new RectTransform(new Vector2(1f, 0.09f), col.RectTransform), TextManager.Get("xe.power.grid.picker.hint").Fallback("Choose which ship grid this host connects to automatically without a copper wire."), XeUiPalette.TextDim, GUIStyle.SmallFont, Alignment.CenterLeft, wrap: true)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var listHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.77f), col.RectTransform), "InnerFrameDark");
            gridPickerListBox = XeUiKit.Init(XeUiKit.CreateListBox(new RectTransform(new Vector2(0.98f, 0.96f), listHost.RectTransform, Anchor.Center), isHorizontal: false), _w =>
            {
                _w.ScrollBarVisible = true;
                _w.KeepSpaceForScrollBar = true;
                _w.Spacing = 4;
            });
        }

        private void OpenGridPickerOverlay()
        {
            ClosePermissionPicker();
            CloseCoreSettingsOverlay();
            CloseRoomPickerPopover();
            CloseBulkActionPopover();
            if (gridPickerBackdrop == null) { return; }

            var ctrl = FindPrimaryController();
            if (ctrl != null)
            {
                workingPowerGridAnchorId = ctrl.PowerGridAnchorId;
            }
            lastGridPickerSignature = string.Empty;
            gridPickerBackdrop.Visible = true;
            RebuildGridPickerList(ctrl, force: true);
            XeUiKit.FlushLayout(gridPickerBackdrop, commitVisible: true);
        }

        private void CloseGridPickerOverlay()
        {
            if (gridPickerBackdrop != null)
            {
                gridPickerBackdrop.Visible = false;
            }
            lastGridPickerSignature = string.Empty;
        }

        private void ApplyPowerGridSelection(int nextAnchorId)
        {
            workingPowerGridAnchorId = nextAnchorId;
            SendControllerConfigUpdate();
            CloseGridPickerOverlay();
            RefreshLive(forceSyncControls: false);
        }

        private void RefreshPowerGridRow(XeControllerComponent? ctrl)
        {
            if (powerGridSummaryLabel != null)
            {
                if (ctrl?.Item == null || ctrl.Item.Removed)
                {
                    powerGridSummaryLabel.Text = string.Empty;
                    powerGridSummaryLabel.TextColor = XeUiPalette.TextDim;
                }
                else if (ctrl.HasPhysicalPowerWire)
                {
                    powerGridSummaryLabel.Text = TextManager.Get("xe.power.grid.physical").Fallback("Physical Wire (Priority)").Value;
                    powerGridSummaryLabel.TextColor = XeUiPalette.TextCyan;
                    powerGridSummaryLabel.ToolTip = TextManager.Get("xe.power.grid.picker.wireoverride");
                }
                else if (ctrl.PowerGridAnchorId == XeVirtualPowerGridService.AnchorPhysicalWireOnly)
                {
                    powerGridSummaryLabel.Text = TextManager.Get("xe.power.grid.manualonly").Fallback("Physical Wire Only").Value;
                    powerGridSummaryLabel.TextColor = XeUiPalette.StatusOrange;
                    powerGridSummaryLabel.ToolTip = TextManager.Get("xe.power.grid.tip");
                }
                else if (ctrl.PowerGridAnchorId > 0 && ctrl.PowerGridAnchorId <= ushort.MaxValue)
                {
                    ushort pinnedId = (ushort)ctrl.PowerGridAnchorId;
                    if (ctrl.IsAutoGridTied && ctrl.ActiveAutoGridAnchorId == pinnedId)
                    {
                        string anchorText = FormatAnchorLabel(pinnedId);
                        powerGridSummaryLabel.Text = TextManager.GetWithVariable("xe.power.grid.pinned.active", "%1", anchorText)
                            .Fallback($"Pinned  {anchorText}").Value;
                        powerGridSummaryLabel.TextColor = XeUiPalette.StatusGreen;
                        powerGridSummaryLabel.ToolTip = TextManager.Get("xe.power.grid.tip");
                    }
                    else if (ctrl.IsAutoGridTied && ctrl.ActiveAutoGridAnchorId != 0)
                    {
                        string anchorText = FormatAnchorLabel(ctrl.ActiveAutoGridAnchorId);
                        powerGridSummaryLabel.Text = TextManager.GetWithVariable("xe.power.grid.pinned.fallback", "%1", anchorText)
                            .Fallback($"Auto (Fallback)  {anchorText}").Value;
                        powerGridSummaryLabel.TextColor = XeUiPalette.StatusAmber;
                        powerGridSummaryLabel.ToolTip = TextManager.Get("xe.power.grid.pinned.fallback.tip");
                    }
                    else
                    {
                        powerGridSummaryLabel.Text = TextManager.Get("xe.power.grid.pinned.offline").Fallback("Pinned  Offline").Value;
                        powerGridSummaryLabel.TextColor = XeUiPalette.StatusRed;
                        powerGridSummaryLabel.ToolTip = TextManager.Get("xe.power.grid.pinned.offline.tip");
                    }
                }
                else
                {
                    if (ctrl.IsAutoGridTied && ctrl.ActiveAutoGridAnchorId != 0)
                    {
                        string anchorText = FormatAnchorLabel(ctrl.ActiveAutoGridAnchorId);
                        powerGridSummaryLabel.Text = TextManager.GetWithVariable("xe.power.grid.auto.active", "%1", anchorText)
                            .Fallback($"Auto  {anchorText}").Value;
                        powerGridSummaryLabel.TextColor = XeUiPalette.StatusGreen;
                        powerGridSummaryLabel.ToolTip = TextManager.Get("xe.power.grid.tip");
                    }
                    else
                    {
                        powerGridSummaryLabel.Text = TextManager.Get("xe.power.grid.auto.none").Fallback("Auto  No Grid").Value;
                        powerGridSummaryLabel.TextColor = XeUiPalette.StatusOrange;
                        powerGridSummaryLabel.ToolTip = TextManager.Get("xe.power.grid.tip");
                    }
                }
            }

            if (powerGridSelectBtn != null)
            {
                powerGridSelectBtn.Enabled = ctrl?.Item != null && !ctrl.Item.Removed;
            }

            if (gridPickerBackdrop != null && gridPickerBackdrop.Visible)
            {
                RebuildGridPickerList(ctrl, force: false);
            }
        }

        private void RebuildGridPickerList(XeControllerComponent? ctrl, bool force)
        {
            if (gridPickerListBox == null) { return; }

            bool hasWire = ctrl != null && ctrl.HasPhysicalPowerWire;
            if (gridPickerBannerLabel != null)
            {
                if (hasWire)
                {
                    gridPickerBannerLabel.Text = TextManager.Get("xe.power.grid.picker.wireoverride")
                        .Fallback("Physical copper wire is connected and takes priority. Selection below applies after unplugging.").Value;
                    gridPickerBannerLabel.TextColor = XeUiPalette.StatusOrange;
                }
                else
                {
                    gridPickerBannerLabel.Text = TextManager.Get("xe.power.grid.picker.hint")
                        .Fallback("Choose which ship grid this host connects to automatically without a copper wire.").Value;
                    gridPickerBannerLabel.TextColor = XeUiPalette.TextDim;
                }
            }

            int subId = GetTerminalSubmarineId();
            if (DebugGridOptionsOverride != null)
            {
                gridOptionsScratch.Clear();
                for (int i = 0; i < DebugGridOptionsOverride.Count; i++)
                {
                    gridOptionsScratch.Add(DebugGridOptionsOverride[i]);
                }
            }
            else
            {
                XeVirtualPowerGridService.EnumerateSubmarinePowerGrids(subId, gridOptionsScratch);
            }

            int configuredAnchor = ctrl?.PowerGridAnchorId ?? workingPowerGridAnchorId;
            ushort activeAnchor = ctrl != null && ctrl.IsAutoGridTied ? ctrl.ActiveAutoGridAnchorId : (ushort)0;
            int rowW = Math.Max(220, gridPickerListBox.Content.Rect.Width - 2);

            var sigSb = new StringBuilder(gridOptionsScratch.Count * 24 + 48);
            sigSb.Append(subId).Append('|').Append(configuredAnchor).Append('|').Append(activeAnchor)
                 .Append('|').Append(hasWire ? 'W' : 'V').Append('|').Append(rowW).Append('|');
            for (int i = 0; i < gridOptionsScratch.Count; i++)
            {
                var o = gridOptionsScratch[i];
                sigSb.Append(o.AnchorEntityId).Append(':').Append((int)o.Kind)
                     .Append(':').Append(o.JunctionBoxCount).Append(':').Append((int)(o.Voltage * 100f))
                     .Append(':').Append((int)o.LoadWatts).Append(':').Append(o.IsRelayOff ? 'O' : 'I')
                     .Append(':').Append((int)(o.BatteryChargeRatio * 100f)).Append(';');
            }
            string sig = sigSb.ToString();
            if (!force && string.Equals(sig, lastGridPickerSignature, StringComparison.Ordinal)) { return; }
            lastGridPickerSignature = sig;

            float prevScroll = gridPickerListBox.BarScroll;
            gridPickerListBox.ClearChildren();
            int rowH = Math.Max(46, GUI.IntScale(48f));

            // Row 0: Auto (Main Grid)
            bool autoSelected = configuredAnchor == XeVirtualPowerGridService.AnchorAuto;
            string autoSub = activeAnchor != 0 && autoSelected && !hasWire
                ? TextManager.GetWithVariable("xe.power.grid.auto.active", "%1", FormatAnchorLabel(activeAnchor))
                    .Fallback($"Auto  {FormatAnchorLabel(activeAnchor)}").Value
                : TextManager.Get("xe.power.grid.opt.auto.desc")
                    .Fallback("Automatically connects to this submarine's main Reactor/JunctionBox grid").Value;
            AddGridOptionCard(
                rowW,
                rowH,
                lampStyle: autoSelected && activeAnchor != 0 ? "IndicatorLightGreen" : "IndicatorLightYellow",
                lampLit: autoSelected && activeAnchor != 0,
                iconItem: null,
                title: TextManager.Get("xe.power.grid.opt.auto").Fallback("Auto (Main Grid)").Value,
                subtitle: autoSub,
                subColor: autoSelected ? XeUiPalette.TextSlateCyan : XeUiPalette.TextMutedGray,
                tooltip: TextManager.Get("xe.power.grid.opt.auto.desc"),
                isSelected: autoSelected,
                locateEntityId: 0,
                onSelect: () => ApplyPowerGridSelection(XeVirtualPowerGridService.AnchorAuto));

            // Rows 1..N: All discovered real GridInfo buses on this submarine
            for (int i = 0; i < gridOptionsScratch.Count; i++)
            {
                var opt = gridOptionsScratch[i];
                bool isPinned = configuredAnchor > 0 && configuredAnchor == opt.AnchorEntityId;
                bool isCurrentlyTied = !hasWire && activeAnchor == opt.AnchorEntityId;
                bool isBatteryEmpty = opt.IsBatteryOutput && opt.BatteryChargeRatio >= 0f && opt.BatteryChargeRatio <= 0.001f;
                bool isIdle = opt.LoadWatts <= 0.5f;
                string lampStyle;
                bool lampLit;
                if (opt.IsRelayOff || isBatteryEmpty)
                {
                    lampStyle = "IndicatorLightRed";
                    lampLit = false;
                }
                else if (isIdle && opt.Voltage <= 0.05f)
                {
                    lampStyle = "IndicatorLightYellow";
                    lampLit = false;
                }
                else if (opt.Voltage >= 0.5f)
                {
                    lampStyle = "IndicatorLightGreen";
                    lampLit = true;
                }
                else
                {
                    lampStyle = "IndicatorLightYellow";
                    lampLit = true;
                }

                string kindBadge = opt.Kind switch
                {
                    XeSubPowerGridKind.MainReactor => TextManager.Get("xe.power.grid.kind.reactor").Fallback("Main").Value,
                    XeSubPowerGridKind.MainBus => TextManager.Get("xe.power.grid.kind.bus").Fallback("Bus").Value,
                    XeSubPowerGridKind.RelaySubgrid => TextManager.Get("xe.power.grid.kind.relay").Fallback("Relay").Value,
                    XeSubPowerGridKind.BatterySubgrid => TextManager.Get("xe.power.grid.kind.battery").Fallback("Battery").Value,
                    _ => TextManager.Get("xe.power.grid.kind.other").Fallback("Subgrid").Value
                };
                string room = GetRoomName(opt.AnchorEntityId);
                if (string.IsNullOrEmpty(room)) { room = opt.RoomName; }
                string title = string.IsNullOrEmpty(room)
                    ? $"[{kindBadge}] {opt.AnchorName}"
                    : $"[{kindBadge}] {opt.AnchorName} ({room})";
                if (isCurrentlyTied)
                {
                    string tag = TextManager.Get("xe.power.grid.badge.active").Fallback("Connected").Value;
                    title = $"{title}  [{tag}]";
                }

                string subtitle;
                string tipText;
                Color subColor;
                if (opt.IsRelayLimited)
                {
                    string capStr = $"{opt.RelayMaxPowerWatts:0}";
                    if (opt.IsRelayOff)
                    {
                        subtitle = TextManager.GetWithVariable("xe.power.grid.metrics.relay.off", "%1", capStr)
                            .Fallback($"Relay Off  Cap {capStr} kW").Value;
                        subColor = XeUiPalette.StatusRed;
                    }
                    else if (!isIdle)
                    {
                        subtitle = TextManager.GetWithVariables(
                            "xe.power.grid.metrics.relay",
                            ("%1", $"{opt.LoadWatts:0}"),
                            ("%2", capStr),
                            ("%3", $"{opt.Voltage * 100f:0}"))
                            .Fallback($"Load {opt.LoadWatts:0} / {capStr} kW  {opt.Voltage * 100f:0}%").Value;
                        subColor = opt.LoadWatts > opt.RelayMaxPowerWatts + 0.5f ? XeUiPalette.StatusOrange : XeUiPalette.StatusAmber;
                    }
                    else
                    {
                        subtitle = TextManager.GetWithVariable("xe.power.grid.metrics.relay.idle", "%1", capStr)
                            .Fallback($"Idle  Cap {capStr} kW").Value;
                        subColor = XeUiPalette.StatusAmber;
                    }
                    string relayTip = TextManager.GetWithVariable("xe.power.grid.tip.relay", "%1", capStr)
                        .Fallback($"Relay branch capped at {capStr} kW; higher loads draw from XE Energy Matrix or brown out.").Value;
                    tipText = $"{subtitle}\n{relayTip}";
                }
                else if (opt.IsBatteryOutput)
                {
                    int chargePct = opt.BatteryChargeRatio >= 0f ? (int)MathF.Round(Math.Clamp(opt.BatteryChargeRatio, 0f, 1f) * 100f) : 0;
                    if (!isIdle)
                    {
                        subtitle = TextManager.GetWithVariables(
                            "xe.power.grid.metrics.battery",
                            ("%1", chargePct.ToString()),
                            ("%2", $"{opt.LoadWatts:0}"))
                            .Fallback($"Charge {chargePct}%  Load {opt.LoadWatts:0} kW  Battery Bus").Value;
                    }
                    else
                    {
                        subtitle = TextManager.GetWithVariable("xe.power.grid.metrics.battery.idle", "%1", chargePct.ToString())
                            .Fallback($"Charge {chargePct}%  Idle  Battery Bus").Value;
                    }
                    subColor = isBatteryEmpty ? XeUiPalette.StatusRed : XeUiPalette.StatusAmber;
                    string batTip = TextManager.Get("xe.power.grid.warn.battery")
                        .Fallback("Battery discharge bus: does not charge directly from reactor").Value;
                    tipText = $"{subtitle}\n{batTip}";
                }
                else if (!isIdle)
                {
                    subtitle = TextManager.GetWithVariables(
                        "xe.power.grid.metrics.main",
                        ("%1", opt.JunctionBoxCount.ToString()),
                        ("%2", $"{opt.LoadWatts:0}"),
                        ("%3", $"{opt.Voltage * 100f:0}"))
                        .Fallback($"{opt.JunctionBoxCount} JB  Load {opt.LoadWatts:0} kW  {opt.Voltage * 100f:0}%").Value;
                    subColor = opt.Voltage < 0.5f ? XeUiPalette.StatusRed : XeUiPalette.TextSlateCyan;
                    tipText = subtitle;
                }
                else
                {
                    subtitle = TextManager.GetWithVariable("xe.power.grid.metrics.idle", "%1", opt.JunctionBoxCount.ToString())
                        .Fallback($"{opt.JunctionBoxCount} JB  Idle").Value;
                    subColor = XeUiPalette.TextMutedGray;
                    tipText = subtitle;
                }

                Item? anchorItem = Entity.FindEntityByID(opt.AnchorEntityId) as Item;
                ushort targetId = opt.AnchorEntityId;

                AddGridOptionCard(
                    rowW,
                    rowH,
                    lampStyle: lampStyle,
                    lampLit: lampLit,
                    iconItem: anchorItem,
                    title: title,
                    subtitle: subtitle,
                    subColor: subColor,
                    tooltip: tipText,
                    isSelected: isPinned,
                    locateEntityId: targetId,
                    onSelect: () => ApplyPowerGridSelection(targetId));
            }

            // Final Row: Physical Wire Only
            bool manualSelected = configuredAnchor == XeVirtualPowerGridService.AnchorPhysicalWireOnly;
            AddGridOptionCard(
                rowW,
                rowH,
                lampStyle: hasWire ? "IndicatorLightGreen" : "IndicatorLightYellow",
                lampLit: hasWire,
                iconItem: null,
                title: TextManager.Get("xe.power.grid.opt.manual").Fallback("Physical Wire Only").Value,
                subtitle: TextManager.Get("xe.power.grid.opt.manual.desc").Fallback("Disable automatic virtual tie; requires a copper wire to the power port").Value,
                subColor: manualSelected ? XeUiPalette.StatusOrange : XeUiPalette.TextMutedGray,
                tooltip: TextManager.Get("xe.power.grid.opt.manual.desc"),
                isSelected: manualSelected,
                locateEntityId: 0,
                onSelect: () => ApplyPowerGridSelection(XeVirtualPowerGridService.AnchorPhysicalWireOnly));

            XeUiKit.FlushListBox(gridPickerListBox, prevScroll);
        }

        private void AddGridOptionCard(
            int rowW,
            int rowH,
            string lampStyle,
            bool lampLit,
            Item? iconItem,
            string title,
            string subtitle,
            Color subColor,
            LocalizedString tooltip,
            bool isSelected,
            ushort locateEntityId,
            Action onSelect)
        {
            if (gridPickerListBox == null) { return; }
            var rowFrame = new GUIFrame(new RectTransform(new Point(rowW, rowH), gridPickerListBox.Content.RectTransform, isFixedSize: true), "ListBoxElement")
            {
                Color = isSelected ? XeUiPalette.TealBgDark : XeUiPalette.BorderSubtle
            };
            var layout = new GUILayoutGroup(new RectTransform(new Vector2(0.965f, 0.80f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.014f
            };

            var lamp = XeUiKit.Init(XeUiKit.CreateTickBox(
                new RectTransform(new Vector2(0.54f, 0.54f), layout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight),
                string.Empty,
                GUIStyle.SmallFont,
                lampStyle), _w => _w.Selected = lampLit);
            XeUiKit.MakeReadOnlyLamp(lamp);

            var sprite = iconItem?.Prefab?.InventoryIcon ?? iconItem?.Prefab?.Sprite;
            if (sprite != null && XeRuleIconHelper.IsSpriteDrawable(sprite))
            {
                new GUIImage(new RectTransform(new Vector2(0.82f, 0.82f), layout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), sprite, scaleToFit: true)
                {
                    Color = iconItem!.Prefab.InventoryIcon != null ? iconItem.Prefab.InventoryIconColor : iconItem.Prefab.SpriteColor,
                    CanBeFocused = false
                };
            }
            else if (locateEntityId != 0)
            {
                new GUIFrame(new RectTransform(new Vector2(0.82f, 0.82f), layout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), style: null)
                {
                    Color = Color.Transparent,
                    CanBeFocused = false
                };
            }

            var infoCol = new GUILayoutGroup(new RectTransform(new Vector2(1f, 1f), layout.RectTransform), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            var titleBlock = new GUITextBlock(new RectTransform(new Vector2(1f, 0.54f), infoCol.RectTransform), title, isSelected ? XeUiPalette.TextMintBright : GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                Padding = Vector4.Zero,
                AutoScaleHorizontal = true
            };
            var subBlock = new GUITextBlock(new RectTransform(new Vector2(1f, 0.44f), infoCol.RectTransform), subtitle, subColor, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                Padding = Vector4.Zero,
                AutoScaleHorizontal = true
            };
            XeUiKit.SetClippedRowToolTip(titleBlock, gridPickerListBox, tooltip);
            XeUiKit.SetClippedRowToolTip(subBlock, gridPickerListBox, tooltip);

            int innerH = Math.Max(28, (int)(rowH * 0.80f));
            int locSize = Math.Max(24, (int)(innerH * 0.82f));
            int btnW = Math.Max(84, GUI.IntScale(104f));
            int rightGap = Math.Max(6, GUI.IntScale(8f));
            int rightW = locSize + rightGap + btnW;

            var rightGroup = new GUILayoutGroup(new RectTransform(new Point(rightW, innerH), layout.RectTransform, Anchor.CenterRight, isFixedSize: true), isHorizontal: true, Anchor.CenterRight)
            {
                Stretch = false,
                AbsoluteSpacing = rightGap
            };

            if (locateEntityId != 0)
            {
                ushort targetId = locateEntityId;
                var locBtn = XeUiKit.IconButton(
                    new RectTransform(new Point(locSize, locSize), rightGroup.RectTransform, Anchor.CenterLeft, isFixedSize: true),
                    XeRuleIconHelper.GetUiIconSprite(XeUiIcon.LocateTarget),
                    TextManager.Get("xe.tip.locate"),
                    () => LocateEntity(targetId),
                    out _,
                    XeRuleIconHelper.VanillaFramedIconNormal,
                    iconScale: 0.74f);
                XeCabinetLocatorOverlay.AttachHoldPan(locBtn, () => targetId, () => FormatAnchorLabel(targetId));
            }
            else
            {
                new GUIFrame(new RectTransform(new Point(locSize, locSize), rightGroup.RectTransform, Anchor.CenterLeft, isFixedSize: true), style: null)
                {
                    Color = Color.Transparent,
                    CanBeFocused = false
                };
            }

            string btnLbl = isSelected
                ? TextManager.Get("xe.power.grid.btn.selected").Fallback("Selected").Value
                : TextManager.Get("xe.power.grid.btn.select").Fallback("Use").Value;
            var selectBtn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Point(btnW, Math.Max(24, (int)(innerH * 0.84f))), rightGroup.RectTransform, Anchor.CenterRight, isFixedSize: true), btnLbl, Alignment.Center, "GUIButtonSmall"), _w =>
            {
                _w.Enabled = !isSelected;
                _w.OnClicked = (_, _) =>
                {
                    onSelect();
                    return true;
                };
            });
            selectBtn.TextBlock.AutoScaleHorizontal = true;
            if (isSelected)
            {
                XeUiKit.ApplyPrimaryButtonStyle(selectBtn);
            }
        }

        private static string FormatAnchorLabel(ushort entityId)
        {
            if (entityId == 0) { return string.Empty; }
            string room = GetRoomName(entityId);
            if (Entity.FindEntityByID(entityId) is Item item && !item.Removed)
            {
                return string.IsNullOrEmpty(room) ? item.Name : $"{item.Name} ({room})";
            }
            return string.IsNullOrEmpty(room) ? $"#{entityId}" : room;
        }
    }
}
#endif
