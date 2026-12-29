#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using XenoEnergistics.Core;
using XenoEnergistics.Power;

namespace XenoEnergistics.UI
{
    public sealed partial class XePowerCoreTab
    {
        private readonly struct ConsumerRow
        {
            public readonly string Label;
            public readonly float Kw;
            public readonly Color Swatch;
            public readonly string Tag;

            public ConsumerRow(string label, float kw, Color swatch, string tag)
            {
                Label = label;
                Kw = kw;
                Swatch = swatch;
                Tag = tag;
            }
        }

        private readonly List<(ushort EntityId, float Watts)> directWiredScratch = new();
        private readonly List<ConsumerRow> consumerRowsScratch = new(32);

        private void CollectAllActiveConsumers(
            int subId,
            float otherWiredKw,
            bool showCharge,
            float chargeKw,
            string chargeLbl,
            Color cCrit,
            Color cStd,
            Color cLow,
            Color cOtherWired,
            Color cXe,
            Color cCharge)
        {
            consumerRowsScratch.Clear();
            string tagWireless = TextManager.Get("xe.power.card.tag.wireless").Fallback("WL").Value;
            string tagDirect = TextManager.Get("xe.power.card.tag.direct").Fallback("Wired").Value;
            string tagXe = "XE";

            if (subId != 0)
            {
                var enrolled = XeWirelessPowerGridService.GetEnrolledForSubmarine(subId);
                for (int i = 0; i < enrolled.Count; i++)
                {
                    var e = enrolled[i];
                    var dev = Entity.FindEntityByID(e.EntityId) as Item;
                    if (dev == null || dev.Removed) { continue; }
                    float kw = XeWirelessPowerGridService.GetItemInstantWatts(dev);
                    if (kw <= 0.5f) { continue; }
                    string room = GetRoomName(e.EntityId);
                    string lbl = string.IsNullOrEmpty(room) || room == "-" ? dev.Name : $"{dev.Name} ({room})";
                    Color sw = e.Tier switch
                    {
                        XePowerPriorityTier.Critical => cCrit,
                        XePowerPriorityTier.Low => cLow,
                        _ => cStd
                    };
                    consumerRowsScratch.Add(new ConsumerRow(lbl, kw, sw, tagWireless));
                }

                float listedDirectKw = 0f;
                if (Authority.IsClientOnly && XePowerTelemetrySync.TryGetSyncedSnapshot(subId, out var auth))
                {
                    var entries = auth.DirectWiredEntries;
                    if (entries != null)
                    {
                        for (int i = 0; i < entries.Length; i++)
                        {
                            var entry = entries[i];
                            if (entry.Watts <= 0.5f) { continue; }
                            listedDirectKw += entry.Watts;
                            consumerRowsScratch.Add(new ConsumerRow(FormatDeviceLabel(entry.EntityId), entry.Watts, cOtherWired, tagDirect));
                        }
                    }
                }
                else
                {
                    XePowerTelemetry.CollectDirectWiredLoads(subId, directWiredScratch, XePowerTelemetry.MaxDirectWiredEntries);
                    for (int i = 0; i < directWiredScratch.Count; i++)
                    {
                        var entry = directWiredScratch[i];
                        if (entry.Watts <= 0.5f) { continue; }
                        listedDirectKw += entry.Watts;
                        consumerRowsScratch.Add(new ConsumerRow(FormatDeviceLabel(entry.EntityId), entry.Watts, cOtherWired, tagDirect));
                    }
                }

                float residualDirectKw = otherWiredKw - listedDirectKw;
                if (residualDirectKw > 2f)
                {
                    string otherLbl = TextManager.Get("xe.power.card.otherdirect").Fallback("Other Direct Load").Value;
                    consumerRowsScratch.Add(new ConsumerRow(otherLbl, residualDirectKw, cOtherWired, tagDirect));
                }

                var allNodes = XenoEnergistics.Network.XeNodeRegistry.GetNodes();
                for (int i = 0; i < allNodes.Count; i++)
                {
                    var node = allNodes[i];
                    if (node == null || node.Removed || node.ParentInventory != null || node.Submarine?.ID != subId) { continue; }
                    if (!XePowerTelemetry.IsFixedPoweredXeNode(node)) { continue; }
                    float kw = XePowerTelemetry.GetActiveXeNodeWatts(node, out _, out _);
                    if (kw <= 0.5f) { continue; }
                    string room = GetRoomName(node.ID);
                    string lbl = string.IsNullOrEmpty(room) || room == "-" ? node.Name : $"{node.Name} ({room})";
                    consumerRowsScratch.Add(new ConsumerRow(lbl, kw, cXe, tagXe));
                }
            }

            if (showCharge)
            {
                consumerRowsScratch.Add(new ConsumerRow(chargeLbl, chargeKw, cCharge, string.Empty));
            }

            consumerRowsScratch.Sort(static (a, b2) => b2.Kw.CompareTo(a.Kw));
        }

        private string FormatDeviceLabel(ushort entityId)
        {
            if (Entity.FindEntityByID(entityId) is Item dev && !dev.Removed)
            {
                string room = GetRoomName(entityId);
                return string.IsNullOrEmpty(room) || room == "-" ? dev.Name : $"{dev.Name} ({room})";
            }
            return $"#{entityId}";
        }

        public void DrawHoveredTooltip(SpriteBatch sb)
        {
            if (!hasPowerBalanceSnapshot) { return; }
            if (bulkActionPopover != null && bulkActionPopover.Visible) { return; }
            if (roomPickerPopover != null && roomPickerPopover.Visible) { return; }
            if (permOverlayBackdrop != null && permOverlayBackdrop.Visible) { return; }
            if (coreSettingsBackdrop != null && coreSettingsBackdrop.Visible) { return; }

            Vector2 mouse = PlayerInput.MousePosition;
            bool hoverTrend = (trendGraphComp != null && trendGraphComp.Rect.Contains(mouse)) ||
                              (trendLegendComp != null && trendLegendComp.Rect.Contains(mouse));
            bool hoverEma = wirelessEmaLabel != null && wirelessEmaLabel.Rect.Contains(mouse);
            if (!DebugForceShowBreakdownCard && !hoverTrend && !hoverEma) { return; }

            var b = lastPowerBalance;
            float t0Kw = Math.Max(0f, lastTier0W);
            float t1Kw = Math.Max(0f, lastTier1W);
            float t2Kw = Math.Max(0f, lastTier2W);
            float wirelessKw = Math.Max(0f, b.WirelessW);
            float otherWiredKw = Math.Max(0f, b.OtherWiredLoadW);
            float ctrlKw = Math.Max(0f, b.CtrlW);
            float driveKw = Math.Max(0f, b.DriveW);
            float machKw = Math.Max(0f, b.MachW);
            float dispKw = Math.Max(0f, b.DispW + b.AccessPanelW);
            float xeKw = ctrlKw + driveKw + machKw + dispKw;
            float chargeKw = Math.Max(0f, b.ChargeW);
            float supplyKw = Math.Max(0f, b.SupplyW);
            float shipBatKw = Math.Max(0f, b.VanillaBatteryW);
            float dischargeKw = Math.Max(0f, b.DischargeW);
            float totalSupplyKw = supplyKw + shipBatKw + dischargeKw;
            float totalLoadKw = wirelessKw + otherWiredKw + xeKw + chargeKw;
            float balanceKw = b.BalanceW;
            bool isDeficit = b.BalanceW < -5f;

            var titleFont = GUIStyle.Font;
            var font = GUIStyle.SmallFont;
            float scale = Math.Max(0.85f, GUI.Scale);
            float padX = MathF.Round(12f * scale);
            float padY = MathF.Round(10f * scale);
            float summaryW = MathF.Round(376f * scale);
            float barH = MathF.Round(12f * scale);
            float lineH = Math.Max(17f, font.LineHeight + 2f);
            float titleH = Math.Max(20f, titleFont.LineHeight + 2f);
            float gapSm = MathF.Round(4f * scale);
            float gapMd = MathF.Round(8f * scale);
            float innerSummaryW = summaryW - padX * 2f;

            Color bgClr = XeUiPalette.WithAlpha(XeUiPalette.PanelDark, 245);
            Color borderClr = isDeficit ? XeUiPalette.StatusRedBorder : XeUiPalette.WithAlpha(XeUiPalette.PrimaryBtnPressed, 230);
            Color dividerClr = XeUiPalette.Divider;
            Color cCrit = XeUiPalette.TierCritical;
            Color cStd = XeUiPalette.TierStandard;
            Color cLow = XeUiPalette.TierLow;
            Color cWireless = XeUiPalette.ChartWireless;
            Color cOtherWired = XeUiPalette.ChartOtherWired;
            Color cTotalLoad = XeUiPalette.ChartLoad;
            Color cXe = XeUiPalette.ChartXeLoad;
            Color cCharge = XeUiPalette.ChartCharge;
            Color cMargin = XeUiPalette.StatusGreenMuted;
            Color cDeficit = XeUiPalette.ChartShed;
            Color cSupply = XeUiPalette.ChartSupply;
            Color cDim = XeUiPalette.WithAlpha(XeUiPalette.TextDim, 235);
            Color cMuted = XeUiPalette.WithAlpha(XeUiPalette.TextMutedGray, 220);

            string hdrTitle = TextManager.Get("xe.power.card.title").Fallback("Power Breakdown").Value;
            string supplyTotalLbl = TextManager.Get("xe.power.card.supplytotal").Fallback("Total Supply").Value;
            string loadTotalLbl = TextManager.Get("xe.power.card.loadtotal").Fallback("Total Load").Value;
            string mainSupplyLbl = b.IsShorePower
                ? TextManager.Get("xe.power.shore").Fallback("Shore Power").Value
                : TextManager.Get("xe.power.reactor").Fallback("Reactor").Value;
            string shipBatLbl = TextManager.Get("xe.power.breakdown.shipbat.short").Fallback("Ship Battery").Value;
            string dischargeLbl = TextManager.Get("xe.power.breakdown.discharge.short").Fallback("Matrix Discharge").Value;
            string wirelessLbl = TextManager.Get("xe.power.legend.load").Fallback("Wireless").Value;
            string otherWiredLbl = TextManager.Get("xe.power.breakdown.otherwired.short").Fallback("Direct Wired").Value;
            string tCritLbl = TextManager.Get("xe.wpower.tier.critical").Fallback("CRIT").Value;
            string tStdLbl = TextManager.Get("xe.wpower.tier.standard").Fallback("STD").Value;
            string tLowLbl = TextManager.Get("xe.wpower.tier.low").Fallback("LOW").Value;
            string xeLbl = TextManager.Get("xe.power.breakdown.xeheader.short").Fallback("XE Devices").Value;
            string chargeLbl = TextManager.Get("xe.power.breakdown.charge.short").Fallback("Matrix Charge").Value;
            string balanceLbl = isDeficit
                ? TextManager.Get("xe.power.card.deficit").Fallback("Deficit").Value
                : TextManager.Get("xe.power.card.margin").Fallback("Margin").Value;
            string balanceVal = isDeficit ? $"{balanceKw:0} kW" : $"+{Math.Max(0f, balanceKw):0} kW";
            Color balanceClr = isDeficit ? cDeficit : cCharge;

            var xeParts = new List<string>(4);
            if (ctrlKw > 0.5f) { xeParts.Add($"{TextManager.Get("xe.power.node.host").Fallback("Host").Value} {ctrlKw:0}"); }
            if (driveKw > 0.5f) { xeParts.Add($"{TextManager.Get("xe.power.node.drive").Fallback("Drives").Value} {driveKw:0}"); }
            if (machKw > 0.5f) { xeParts.Add($"{TextManager.Get("xe.power.node.machine").Fallback("Machines").Value} {machKw:0}"); }
            if (dispKw > 0.5f) { xeParts.Add($"{TextManager.Get("xe.power.node.display").Fallback("Displays").Value} {dispKw:0}"); }
            bool showShipBat = b.VanillaBatteryW > 1f;
            bool showOtherWired = otherWiredKw >= 1f;
            bool showDischarge = b.DischargeW >= XePowerTelemetry.FlowIdleDeadbandWatts;
            bool showCharge = b.ChargeW >= XePowerTelemetry.FlowIdleDeadbandWatts;
            bool showLegend = DebugForceShowBreakdownCard || hoverTrend;

            CollectAllActiveConsumers(GetTerminalSubmarineId(), otherWiredKw, showCharge, chargeKw, chargeLbl, cCrit, cStd, cLow, cOtherWired, cXe, cCharge);

            bool shiftExpanded = (DebugForceShiftExpandBreakdown || PlayerInput.IsShiftDown()) && consumerRowsScratch.Count > 0;
            const int maxCompactTop = 5;
            int shownCompactTop = shiftExpanded ? 0 : Math.Min(maxCompactTop, consumerRowsScratch.Count);
            int extraCompactCount = shiftExpanded ? 0 : Math.Max(0, consumerRowsScratch.Count - shownCompactTop);
            bool showShiftHint = !shiftExpanded && consumerRowsScratch.Count > maxCompactTop;
            string topHeaderLbl = TextManager.Get("xe.power.card.top").Fallback("Top Consumers").Value;
            string shiftHintLbl = TextManager.Get("xe.power.card.shifthint").Fallback("[Shift] Full details").Value;

            // Left summary height
            float leftH = padY;
            leftH += titleH + gapSm;
            leftH += barH + gapMd;
            leftH += lineH + gapSm * 0.5f;
            leftH += lineH;
            if (showShipBat) { leftH += lineH; }
            if (showDischarge) { leftH += lineH; }
            leftH += gapMd;
            leftH += lineH + gapSm * 0.5f;
            leftH += lineH;
            leftH += lineH;
            if (showOtherWired) { leftH += lineH; }
            leftH += lineH;
            if (xeParts.Count > 0) { leftH += lineH; }
            if (showCharge) { leftH += lineH; }
            if (shownCompactTop > 0)
            {
                leftH += gapSm + 1f + gapSm;
                leftH += lineH;
                leftH += shownCompactTop * lineH;
                if (extraCompactCount > 0) { leftH += lineH; }
            }
            leftH += gapSm + 1f + gapSm;
            leftH += lineH + 2f;
            if (showLegend) { leftH += gapSm + lineH; }
            if (showShiftHint) { leftH += gapSm * 0.5f + lineH; }
            leftH += padY;

            // Right multi-column device list metrics when holding Shift
            float colGap = MathF.Round(16f * scale);
            float sectionGap = MathF.Round(14f * scale);
            int numCols = 0;
            int rowsPerCol = 0;
            float devColW = MathF.Round(292f * scale);
            float cardW = summaryW;
            float cardH = leftH;
            int hiddenOverflowCount = 0;

            if (shiftExpanded)
            {
                float maxCardH = Math.Max(leftH, GameMain.GraphicsHeight - 28f);
                float rightHdrH = titleH + gapSm + 1f + gapSm;
                int maxRowsPerCol = Math.Max(8, (int)MathF.Floor((maxCardH - padY * 2f - rightHdrH) / lineH));
                int targetRowsPerCol = Math.Max(8, (int)MathF.Floor((Math.Max(leftH, Math.Min(maxCardH, 460f * scale)) - padY * 2f - rightHdrH) / lineH));
                int total = consumerRowsScratch.Count;

                numCols = Math.Clamp((total + targetRowsPerCol - 1) / targetRowsPerCol, 1, 3);
                rowsPerCol = Math.Min(maxRowsPerCol, (total + numCols - 1) / numCols);
                while (numCols < 3 && total > numCols * rowsPerCol)
                {
                    numCols++;
                    rowsPerCol = Math.Min(maxRowsPerCol, (total + numCols - 1) / numCols);
                }

                float maxRightW = GameMain.GraphicsWidth - 20f - summaryW - sectionGap - padX;
                float neededDevColW = (maxRightW - colGap * Math.Max(0, numCols - 1)) / Math.Max(1, numCols);
                devColW = Math.Clamp(Math.Min(devColW, neededDevColW), 190f, 320f * scale);

                int capacity = numCols * rowsPerCol;
                if (total > capacity)
                {
                    hiddenOverflowCount = total - (capacity - 1);
                }
                int usedRows = Math.Min(rowsPerCol, (total + numCols - 1) / numCols);
                float rightH = padY * 2f + rightHdrH + usedRows * lineH;
                cardW = summaryW + sectionGap + numCols * devColW + Math.Max(0, numCols - 1) * colGap + padX;
                cardH = Math.Max(leftH, rightH);
            }

            float anchorX;
            float anchorY;
            if (DebugForceShowBreakdownCard && trendGraphComp != null)
            {
                anchorX = trendGraphComp.Rect.X + 18f * scale;
                anchorY = trendGraphComp.Rect.Bottom - 8f * scale;
            }
            else if (hoverEma && wirelessEmaLabel != null)
            {
                anchorX = wirelessEmaLabel.Rect.X;
                anchorY = wirelessEmaLabel.Rect.Bottom + 6f;
            }
            else
            {
                anchorX = mouse.X + 14f;
                anchorY = mouse.Y + 18f;
            }
            float cardX = Math.Clamp(anchorX, 10f, Math.Max(10f, GameMain.GraphicsWidth - cardW - 10f));
            float cardY = Math.Clamp(anchorY, 10f, Math.Max(10f, GameMain.GraphicsHeight - cardH - 10f));
            var cardRect = new Rectangle((int)MathF.Round(cardX), (int)MathF.Round(cardY), (int)MathF.Round(cardW), (int)MathF.Round(cardH));

            GUI.DrawRectangle(sb, new Rectangle(cardRect.X + 2, cardRect.Y + 3, cardRect.Width, cardRect.Height), Color.Black * 0.50f, isFilled: true);
            GUI.DrawRectangle(sb, cardRect, bgClr, isFilled: true);
            GUI.DrawRectangle(sb, cardRect, borderClr, isFilled: false);

            float x = cardRect.X + padX;
            float y = cardRect.Y + padY;

            void DrawLedgerRow(float rowX, float rowW, float rowY, string left, string right, Color leftClr, Color rightClr, GUIFont useFont, float indent = 0f, Color? swatch = null)
            {
                float lx = rowX + indent;
                if (swatch.HasValue)
                {
                    int sq = Math.Max(6, (int)MathF.Round(7f * scale));
                    GUI.DrawRectangle(sb, new Rectangle((int)MathF.Round(lx), (int)MathF.Round(rowY + (lineH - sq) * 0.5f), sq, sq), swatch.Value, isFilled: true);
                    lx += sq + 6f;
                }
                useFont.DrawString(sb, left, new Vector2(MathF.Round(lx), MathF.Round(rowY + (lineH - useFont.LineHeight) * 0.5f)), leftClr);
                float rw = useFont.MeasureString(right).X;
                useFont.DrawString(sb, right, new Vector2(MathF.Round(rowX + rowW - rw), MathF.Round(rowY + (lineH - useFont.LineHeight) * 0.5f)), rightClr);
            }

            void DrawConsumerItem(float rowX, float rowW, float rowY, in ConsumerRow tc, float shareDenom, bool showTag)
            {
                int pct = Math.Clamp((int)MathF.Round(tc.Kw / shareDenom * 100f), 0, 100);
                string rightStr = $"{tc.Kw:0} kW  {pct,2}%";
                float rw = font.MeasureString(rightStr).X;
                string tagPrefix = showTag && !string.IsNullOrEmpty(tc.Tag) ? $"[{tc.Tag}] " : string.Empty;
                float prefixW = tagPrefix.Length > 0 ? font.MeasureString(tagPrefix).X : 0f;
                float maxNameW = Math.Max(60f, rowW - 22f * scale - prefixW - rw - 8f * scale);
                string displayLbl = font.MeasureString(tc.Label).X > maxNameW
                    ? ToolBox.LimitString((LocalizedString)tc.Label, font, (int)MathF.Floor(maxNameW)).Value
                    : tc.Label;
                DrawLedgerRow(rowX, rowW, rowY, tagPrefix + displayLbl, rightStr, cDim, tc.Swatch, font, indent: 8f * scale, swatch: tc.Swatch);
            }

            // 1) Header
            titleFont.DrawString(sb, hdrTitle, new Vector2(MathF.Round(x), MathF.Round(y)), Color.WhiteSmoke);
            float bw = font.MeasureString(balanceVal).X;
            font.DrawString(sb, balanceVal, new Vector2(MathF.Round(x + innerSummaryW - bw), MathF.Round(y + (titleH - font.LineHeight) * 0.5f)), balanceClr);
            y += titleH + gapSm;

            // 2) Stacked Allocation Bar
            var barRect = new Rectangle((int)MathF.Round(x), (int)MathF.Round(y), (int)MathF.Round(innerSummaryW), (int)MathF.Round(barH));
            GUI.DrawRectangle(sb, barRect, XeUiPalette.WithAlpha(XeUiPalette.PanelCardAlt, 255), isFilled: true);
            float denom = Math.Max(0.05f, Math.Max(totalSupplyKw, totalLoadKw));
            float bx = barRect.X;
            void DrawBarSeg(float kw, Color clr)
            {
                if (kw <= 0.001f) { return; }
                float sw = innerSummaryW * (kw / denom);
                int ix = (int)MathF.Round(bx);
                int iw = Math.Max(2, (int)MathF.Round(Math.Min(barRect.Right - ix, sw)));
                if (iw <= 0 || ix >= barRect.Right) { return; }
                GUI.DrawRectangle(sb, new Rectangle(ix, barRect.Y + 1, iw, barRect.Height - 2), clr, isFilled: true);
                bx += sw;
            }
            DrawBarSeg(t0Kw, cCrit);
            DrawBarSeg(t1Kw, cStd);
            DrawBarSeg(t2Kw, cLow);
            DrawBarSeg(otherWiredKw, cOtherWired);
            DrawBarSeg(xeKw, cXe);
            DrawBarSeg(chargeKw, cCharge);
            if (!isDeficit && balanceKw > 0.005f) { DrawBarSeg(balanceKw, cMargin); }
            float supX = barRect.X + innerSummaryW * Math.Clamp(totalSupplyKw / denom, 0f, 1f);
            GUI.DrawLine(sb, new Vector2(supX, barRect.Y - 1), new Vector2(supX, barRect.Bottom + 1), isDeficit ? cDeficit : cSupply, width: 2f);
            GUI.DrawRectangle(sb, barRect, XeUiPalette.WithAlpha(XeUiPalette.Divider, 180), isFilled: false);
            y += barH + gapMd;

            // 3) Supply section
            DrawLedgerRow(x, innerSummaryW, y, supplyTotalLbl, $"{totalSupplyKw:0} kW", Color.WhiteSmoke, cSupply, font);
            y += lineH + gapSm * 0.5f;
            DrawLedgerRow(x, innerSummaryW, y, mainSupplyLbl, $"{supplyKw:0} kW", cDim, cSupply * 0.9f, font, indent: 10f * scale, swatch: cSupply);
            y += lineH;
            if (showShipBat)
            {
                DrawLedgerRow(x, innerSummaryW, y, shipBatLbl, $"{shipBatKw:0} kW", cDim, cCrit, font, indent: 10f * scale, swatch: cCrit);
                y += lineH;
            }
            if (showDischarge)
            {
                DrawLedgerRow(x, innerSummaryW, y, dischargeLbl, $"{dischargeKw:0} kW", cDim, cCharge, font, indent: 10f * scale, swatch: cCharge);
                y += lineH;
            }
            y += gapMd;

            // 4) Load section
            DrawLedgerRow(x, innerSummaryW, y, loadTotalLbl, $"{totalLoadKw:0} kW", Color.WhiteSmoke, cTotalLoad, font);
            y += lineH + gapSm * 0.5f;
            DrawLedgerRow(x, innerSummaryW, y, wirelessLbl, $"{wirelessKw:0} kW", cDim, cWireless, font, indent: 10f * scale, swatch: cWireless);
            y += lineH;

            float cx = x + 22f * scale;
            void DrawChip(string lbl, float kw, Color clr)
            {
                int sq = Math.Max(5, (int)MathF.Round(6f * scale));
                GUI.DrawRectangle(sb, new Rectangle((int)MathF.Round(cx), (int)MathF.Round(y + (lineH - sq) * 0.5f), sq, sq), clr, isFilled: true);
                cx += sq + 4f;
                string txt = $"{lbl} {kw:0}";
                font.DrawString(sb, txt, new Vector2(MathF.Round(cx), MathF.Round(y + (lineH - font.LineHeight) * 0.5f)), cDim);
                cx += font.MeasureString(txt).X + 12f * scale;
            }
            DrawChip(tCritLbl, t0Kw, cCrit);
            DrawChip(tStdLbl, t1Kw, cStd);
            DrawChip(tLowLbl, t2Kw, cLow);
            y += lineH;

            if (showOtherWired)
            {
                DrawLedgerRow(x, innerSummaryW, y, otherWiredLbl, $"{otherWiredKw:0} kW", cDim, cOtherWired, font, indent: 10f * scale, swatch: cOtherWired);
                y += lineH;
            }
            DrawLedgerRow(x, innerSummaryW, y, xeLbl, $"{xeKw:0} kW", cDim, cXe, font, indent: 10f * scale, swatch: cXe);
            y += lineH;
            if (xeParts.Count > 0)
            {
                font.DrawString(sb, string.Join("   ", xeParts), new Vector2(MathF.Round(x + 22f * scale), MathF.Round(y + (lineH - font.LineHeight) * 0.5f)), cMuted);
                y += lineH;
            }
            if (showCharge)
            {
                DrawLedgerRow(x, innerSummaryW, y, chargeLbl, $"{chargeKw:0} kW", cDim, cCharge, font, indent: 10f * scale, swatch: cCharge);
                y += lineH;
            }

            float shareDenom = Math.Max(1f, totalLoadKw);
            if (shownCompactTop > 0)
            {
                y += gapSm;
                GUI.DrawLine(sb, new Vector2(x, y), new Vector2(x + innerSummaryW, y), dividerClr, width: 1f);
                y += 1f + gapSm;
                font.DrawString(sb, topHeaderLbl, new Vector2(MathF.Round(x), MathF.Round(y + (lineH - font.LineHeight) * 0.5f)), Color.WhiteSmoke);
                y += lineH;
                for (int i = 0; i < shownCompactTop; i++)
                {
                    DrawConsumerItem(x, innerSummaryW, y, consumerRowsScratch[i], shareDenom, showTag: true);
                    y += lineH;
                }
                if (extraCompactCount > 0)
                {
                    string moreTxt = TextManager.GetWithVariable("xe.power.card.topmore", "%1", extraCompactCount.ToString())
                        .Fallback($"+{extraCompactCount} more active devices").Value;
                    font.DrawString(sb, moreTxt, new Vector2(MathF.Round(x + 22f * scale), MathF.Round(y + (lineH - font.LineHeight) * 0.5f)), cMuted);
                    y += lineH;
                }
            }

            // 5) Divider + Balance
            y += gapSm;
            GUI.DrawLine(sb, new Vector2(x, y), new Vector2(x + innerSummaryW, y), dividerClr, width: 1f);
            y += 1f + gapSm;
            DrawLedgerRow(x, innerSummaryW, y, balanceLbl, balanceVal, balanceClr, balanceClr, font);
            y += lineH + 2f;

            if (showLegend)
            {
                y += gapSm;
                float lx = x;
                void DrawLegendSwatch(Color clr, string txt)
                {
                    int sq = Math.Max(5, (int)MathF.Round(6f * scale));
                    GUI.DrawRectangle(sb, new Rectangle((int)MathF.Round(lx), (int)MathF.Round(y + (lineH - sq) * 0.5f), sq, sq), clr, isFilled: true);
                    lx += sq + 4f;
                    font.DrawString(sb, txt, new Vector2(MathF.Round(lx), MathF.Round(y + (lineH - font.LineHeight) * 0.5f)), cMuted);
                    lx += font.MeasureString(txt).X + 12f * scale;
                }
                DrawLegendSwatch(cCharge, TextManager.Get("xe.power.legend.charge").Fallback("Charge").Value + "%");
                DrawLegendSwatch(cSupply, TextManager.Get("xe.power.legend.gen").Fallback("Total").Value);
                DrawLegendSwatch(cTotalLoad, loadTotalLbl);
                DrawLegendSwatch(XeUiPalette.WithAlpha(XeUiPalette.StatusRedBorder, 220), TextManager.Get("xe.power.card.shed").Fallback("Shedding").Value);
                y += lineH;
            }
            if (showShiftHint)
            {
                y += gapSm * 0.5f;
                font.DrawString(sb, shiftHintLbl, new Vector2(MathF.Round(x), MathF.Round(y + (lineH - font.LineHeight) * 0.5f)), cMuted);
            }

            // 6) Shift-expanded multi-column consumer directory
            if (shiftExpanded)
            {
                float sepX = MathF.Round(cardRect.X + summaryW);
                GUI.DrawLine(sb, new Vector2(sepX, cardRect.Y + padY), new Vector2(sepX, cardRect.Bottom - padY), dividerClr, width: 1f);

                float rightX = sepX + sectionGap;
                float rightTotalW = numCols * devColW + Math.Max(0, numCols - 1) * colGap;
                float ry = cardRect.Y + padY;
                string allHdr = TextManager.GetWithVariable("xe.power.card.allconsumers", "%1", consumerRowsScratch.Count.ToString())
                    .Fallback($"All Consumers ({consumerRowsScratch.Count})").Value;
                titleFont.DrawString(sb, allHdr, new Vector2(MathF.Round(rightX), MathF.Round(ry)), Color.WhiteSmoke);
                ry += titleH + gapSm;
                GUI.DrawLine(sb, new Vector2(rightX, ry), new Vector2(rightX + rightTotalW, ry), dividerClr, width: 1f);
                ry += 1f + gapSm;

                int maxShown = hiddenOverflowCount > 0 ? numCols * rowsPerCol - 1 : consumerRowsScratch.Count;
                for (int i = 0; i < maxShown; i++)
                {
                    int col = i / rowsPerCol;
                    int row = i % rowsPerCol;
                    float rx = rightX + col * (devColW + colGap);
                    float itemY = ry + row * lineH;
                    DrawConsumerItem(rx, devColW, itemY, consumerRowsScratch[i], shareDenom, showTag: true);
                }
                if (hiddenOverflowCount > 0)
                {
                    int lastCol = numCols - 1;
                    int lastRow = rowsPerCol - 1;
                    string moreTxt = TextManager.GetWithVariable("xe.power.card.topmore", "%1", hiddenOverflowCount.ToString())
                        .Fallback($"+{hiddenOverflowCount} more active devices").Value;
                    float rx = rightX + lastCol * (devColW + colGap) + 20f * scale;
                    float itemY = ry + lastRow * lineH;
                    font.DrawString(sb, moreTxt, new Vector2(MathF.Round(rx), MathF.Round(itemY + (lineH - font.LineHeight) * 0.5f)), cMuted);
                }
            }
        }
    }
}
#endif
