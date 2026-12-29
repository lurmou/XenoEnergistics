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
            float cardW = MathF.Round(376f * scale);
            float barH = MathF.Round(12f * scale);
            float lineH = Math.Max(17f, font.LineHeight + 2f);
            float titleH = Math.Max(20f, titleFont.LineHeight + 2f);
            float gapSm = MathF.Round(4f * scale);
            float gapMd = MathF.Round(8f * scale);
            float innerW = cardW - padX * 2f;

            // Colors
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

            // Localized labels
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

            // Optional sub-rows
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

            // Top active power consumers on this submarine (wireless devices + built-in XE nodes + matrix charging)
            var topConsumers = new List<(string Label, float Kw, Color Swatch)>(16);
            int subId = GetTerminalSubmarineId();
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
                    topConsumers.Add((lbl, kw, sw));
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
                    topConsumers.Add((lbl, kw, cXe));
                }
            }
            if (showCharge)
            {
                topConsumers.Add((chargeLbl, chargeKw, cCharge));
            }
            topConsumers.Sort(static (a, b2) => b2.Kw.CompareTo(a.Kw));
            const int maxTopConsumers = 5;
            int shownTopCount = Math.Min(maxTopConsumers, topConsumers.Count);
            int extraConsumerCount = Math.Max(0, topConsumers.Count - shownTopCount);
            string topHeaderLbl = TextManager.Get("xe.power.card.top").Fallback("Top Consumers").Value;

            // Precompute exact card height
            float cardH = padY;
            cardH += titleH + gapSm;             // Header
            cardH += barH + gapMd;               // Stacked bar
            cardH += lineH + gapSm * 0.5f;       // Supply total
            cardH += lineH;                      // Main supply
            if (showShipBat) { cardH += lineH; }
            if (showDischarge) { cardH += lineH; }
            cardH += gapMd;
            cardH += lineH + gapSm * 0.5f;       // Load total
            cardH += lineH;                      // Wireless total
            cardH += lineH;                      // Wireless tier chips
            if (showOtherWired) { cardH += lineH; }
            cardH += lineH;                      // XE devices total
            if (xeParts.Count > 0) { cardH += lineH; }
            if (showCharge) { cardH += lineH; }
            if (shownTopCount > 0)
            {
                cardH += gapSm + 1f + gapSm;     // Divider before top consumers
                cardH += lineH;                  // Section header
                cardH += shownTopCount * lineH;
                if (extraConsumerCount > 0) { cardH += lineH; }
            }
            cardH += gapSm + 1f + gapSm;         // Divider
            cardH += lineH + 2f;                 // Balance row
            if (showLegend) { cardH += gapSm + lineH; }
            cardH += padY;

            // Anchor card cleanly over the trend graph or cursor, clamped to viewport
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

            // Frame + shadow
            GUI.DrawRectangle(sb, new Rectangle(cardRect.X + 2, cardRect.Y + 3, cardRect.Width, cardRect.Height), Color.Black * 0.50f, isFilled: true);
            GUI.DrawRectangle(sb, cardRect, bgClr, isFilled: true);
            GUI.DrawRectangle(sb, cardRect, borderClr, isFilled: false);

            float x = cardRect.X + padX;
            float y = cardRect.Y + padY;

            void DrawLedgerRow(string left, string right, Color leftClr, Color rightClr, GUIFont useFont, float indent = 0f, Color? swatch = null)
            {
                float lx = x + indent;
                if (swatch.HasValue)
                {
                    int sq = Math.Max(6, (int)MathF.Round(7f * scale));
                    GUI.DrawRectangle(sb, new Rectangle((int)MathF.Round(lx), (int)MathF.Round(y + (lineH - sq) * 0.5f), sq, sq), swatch.Value, isFilled: true);
                    lx += sq + 6f;
                }
                useFont.DrawString(sb, left, new Vector2(MathF.Round(lx), MathF.Round(y + (lineH - useFont.LineHeight) * 0.5f)), leftClr);
                float rw = useFont.MeasureString(right).X;
                useFont.DrawString(sb, right, new Vector2(MathF.Round(x + innerW - rw), MathF.Round(y + (lineH - useFont.LineHeight) * 0.5f)), rightClr);
            }

            // 1) Header
            titleFont.DrawString(sb, hdrTitle, new Vector2(MathF.Round(x), MathF.Round(y)), Color.WhiteSmoke);
            float bw = font.MeasureString(balanceVal).X;
            font.DrawString(sb, balanceVal, new Vector2(MathF.Round(x + innerW - bw), MathF.Round(y + (titleH - font.LineHeight) * 0.5f)), balanceClr);
            y += titleH + gapSm;

            // 2) Stacked Allocation Bar
            var barRect = new Rectangle((int)MathF.Round(x), (int)MathF.Round(y), (int)MathF.Round(innerW), (int)MathF.Round(barH));
            GUI.DrawRectangle(sb, barRect, XeUiPalette.WithAlpha(XeUiPalette.PanelCardAlt, 255), isFilled: true);
            float denom = Math.Max(0.05f, Math.Max(totalSupplyKw, totalLoadKw));
            float bx = barRect.X;
            void DrawBarSeg(float kw, Color clr)
            {
                if (kw <= 0.001f) { return; }
                float sw = innerW * (kw / denom);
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
            if (!isDeficit && balanceKw > 0.005f)
            {
                DrawBarSeg(balanceKw, cMargin);
            }
            float supX = barRect.X + innerW * Math.Clamp(totalSupplyKw / denom, 0f, 1f);
            GUI.DrawLine(sb, new Vector2(supX, barRect.Y - 1), new Vector2(supX, barRect.Bottom + 1), isDeficit ? cDeficit : cSupply, width: 2f);
            GUI.DrawRectangle(sb, barRect, XeUiPalette.WithAlpha(XeUiPalette.Divider, 180), isFilled: false);
            y += barH + gapMd;

            // 3) Supply section
            DrawLedgerRow(supplyTotalLbl, $"{totalSupplyKw:0} kW", Color.WhiteSmoke, cSupply, font);
            y += lineH + gapSm * 0.5f;
            DrawLedgerRow(mainSupplyLbl, $"{supplyKw:0} kW", cDim, cSupply * 0.9f, font, indent: 10f * scale, swatch: cSupply);
            y += lineH;
            if (showShipBat)
            {
                DrawLedgerRow(shipBatLbl, $"{shipBatKw:0} kW", cDim, cCrit, font, indent: 10f * scale, swatch: cCrit);
                y += lineH;
            }
            if (showDischarge)
            {
                DrawLedgerRow(dischargeLbl, $"{dischargeKw:0} kW", cDim, cCharge, font, indent: 10f * scale, swatch: cCharge);
                y += lineH;
            }
            y += gapMd;

            // 4) Load section
            DrawLedgerRow(loadTotalLbl, $"{totalLoadKw:0} kW", Color.WhiteSmoke, cTotalLoad, font);
            y += lineH + gapSm * 0.5f;
            DrawLedgerRow(wirelessLbl, $"{wirelessKw:0} kW", cDim, cWireless, font, indent: 10f * scale, swatch: cWireless);
            y += lineH;

            // Compact inline tier chips with swatches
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
                DrawLedgerRow(otherWiredLbl, $"{otherWiredKw:0} kW", cDim, cOtherWired, font, indent: 10f * scale, swatch: cOtherWired);
                y += lineH;
            }

            DrawLedgerRow(xeLbl, $"{xeKw:0} kW", cDim, cXe, font, indent: 10f * scale, swatch: cXe);
            y += lineH;
            if (xeParts.Count > 0)
            {
                font.DrawString(sb, string.Join("   ", xeParts), new Vector2(MathF.Round(x + 22f * scale), MathF.Round(y + (lineH - font.LineHeight) * 0.5f)), XeUiPalette.WithAlpha(XeUiPalette.TextMutedGray, 225));
                y += lineH;
            }
            if (showCharge)
            {
                DrawLedgerRow(chargeLbl, $"{chargeKw:0} kW", cDim, cCharge, font, indent: 10f * scale, swatch: cCharge);
                y += lineH;
            }

            // 4b) Top Consumers
            if (shownTopCount > 0)
            {
                y += gapSm;
                GUI.DrawLine(sb, new Vector2(x, y), new Vector2(x + innerW, y), dividerClr, width: 1f);
                y += 1f + gapSm;
                font.DrawString(sb, topHeaderLbl, new Vector2(MathF.Round(x), MathF.Round(y + (lineH - font.LineHeight) * 0.5f)), Color.WhiteSmoke);
                y += lineH;

                float shareDenom = Math.Max(1f, totalLoadKw);
                for (int i = 0; i < shownTopCount; i++)
                {
                    var tc = topConsumers[i];
                    int pct = Math.Clamp((int)MathF.Round(tc.Kw / shareDenom * 100f), 0, 100);
                    string rightStr = $"{tc.Kw:0} kW  {pct,2}%";
                    float rw = font.MeasureString(rightStr).X;
                    float maxNameW = Math.Max(80f, innerW - 24f * scale - rw - 8f * scale);
                    string displayLbl = font.MeasureString(tc.Label).X > maxNameW
                        ? ToolBox.LimitString((LocalizedString)tc.Label, font, (int)MathF.Floor(maxNameW)).Value
                        : tc.Label;
                    DrawLedgerRow(displayLbl, rightStr, cDim, tc.Swatch, font, indent: 10f * scale, swatch: tc.Swatch);
                    y += lineH;
                }
                if (extraConsumerCount > 0)
                {
                    string moreTxt = TextManager.GetWithVariable("xe.power.card.topmore", "%1", extraConsumerCount.ToString())
                        .Fallback($"+{extraConsumerCount} more active devices").Value;
                    font.DrawString(sb, moreTxt, new Vector2(MathF.Round(x + 22f * scale), MathF.Round(y + (lineH - font.LineHeight) * 0.5f)), XeUiPalette.WithAlpha(XeUiPalette.TextMutedGray, 215));
                    y += lineH;
                }
            }

            // 5) Divider + Balance
            y += gapSm;
            GUI.DrawLine(sb, new Vector2(x, y), new Vector2(x + innerW, y), dividerClr, width: 1f);
            y += 1f + gapSm;
            DrawLedgerRow(balanceLbl, balanceVal, balanceClr, balanceClr, font);
            y += lineH + 2f;

            // 6) Legend swatches (only for trend graph/legend)
            if (showLegend)
            {
                y += gapSm;
                float lx = x;
                void DrawLegendSwatch(Color clr, string txt)
                {
                    int sq = Math.Max(5, (int)MathF.Round(6f * scale));
                    GUI.DrawRectangle(sb, new Rectangle((int)MathF.Round(lx), (int)MathF.Round(y + (lineH - sq) * 0.5f), sq, sq), clr, isFilled: true);
                    lx += sq + 4f;
                    font.DrawString(sb, txt, new Vector2(MathF.Round(lx), MathF.Round(y + (lineH - font.LineHeight) * 0.5f)), XeUiPalette.WithAlpha(XeUiPalette.TextMutedGray, 225));
                    lx += font.MeasureString(txt).X + 12f * scale;
                }
                DrawLegendSwatch(cCharge, TextManager.Get("xe.power.legend.charge").Fallback("Charge").Value + "%");
                DrawLegendSwatch(cSupply, TextManager.Get("xe.power.legend.gen").Fallback("Total").Value);
                DrawLegendSwatch(cTotalLoad, loadTotalLbl);
                DrawLegendSwatch(XeUiPalette.WithAlpha(XeUiPalette.StatusRedBorder, 220), TextManager.Get("xe.power.card.shed").Fallback("Shedding").Value);
            }
        }

        private void DrawTrendLegend(SpriteBatch sb, GUICustomComponent component)
        {
            var r = component.Rect;
            if (r.Width <= 40 || r.Height <= 8) { return; }

            var font = GUIStyle.SmallFont;
            string chargeBase = TextManager.Get("xe.power.legend.charge").Fallback("Charge").Value;
            string genBase = TextManager.Get("xe.power.legend.gen").Fallback("Total").Value;
            string loadBase = TextManager.Get("xe.power.card.loadtotal").Fallback("Total Load").Value;

            bool hasLatest = XePowerTrendHistory.TryGetLatest(GetTerminalSubmarineId(), out var latest);
            float latestLoadW = latest.TotalLoadWatts > 0f ? latest.TotalLoadWatts : latest.WirelessLoadWatts;
            string l1 = hasLatest ? $"{chargeBase} {latest.EnergyRatio * 100f:0}%" : chargeBase;
            string l2 = hasLatest ? $"{genBase} {latest.ReactorOutputWatts:0}kW" : genBase;
            string l3 = hasLatest ? $"{loadBase} {latestLoadW:0}kW" : loadBase;

            Color c1 = XeUiPalette.ChartCharge;
            Color c2 = XeUiPalette.ChartSupply;
            Color c3 = XeUiPalette.ChartLoad;

            const float swatchW = 10f;
            const float gapAfterSwatch = 4f;
            const float gapBetween = 10f;
            float w1 = font.MeasureString(l1).X;
            float w2 = font.MeasureString(l2).X;
            float w3 = font.MeasureString(l3).X;
            float totalW = (swatchW + gapAfterSwatch) * 3f + w1 + w2 + w3 + gapBetween * 2f;
            float scale = totalW > r.Width ? Math.Max(0.60f, r.Width / totalW) : 1f;
            float x = Math.Max(r.X, r.Right - totalW * scale);
            float cy = r.Y + r.Height * 0.5f;

            void DrawItem(Color c, string text, float textW)
            {
                int sw = Math.Max(4, (int)MathF.Round(swatchW * scale));
                int sy = (int)MathF.Round(cy - 2f);
                GUI.DrawRectangle(sb, new Rectangle((int)MathF.Round(x), sy, sw, 4), c, isFilled: true);
                x += (swatchW + gapAfterSwatch) * scale;
                font.DrawString(sb, text, new Vector2(MathF.Round(x), MathF.Round(cy - font.LineHeight * scale * 0.5f)), GUIStyle.TextColorDim, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
                x += (textW + gapBetween) * scale;
            }

            DrawItem(c1, l1, w1);
            DrawItem(c2, l2, w2);
            DrawItem(c3, l3, w3);
        }

        private void DrawTrendGraph(SpriteBatch sb, GUICustomComponent component)
        {
            var outer = component.Rect;
            if (outer.Width <= 20 || outer.Height <= 20) { return; }

            GUI.DrawRectangle(sb, new Vector2(outer.X, outer.Y), new Vector2(outer.Width, outer.Height), XeUiPalette.WithAlpha(XeUiPalette.BackdropDim, 245), isFilled: true);

            var font = GUIStyle.SmallFont;
            int subId = GetTerminalSubmarineId();
            int count = XePowerTrendHistory.CopySamples(subId, trendBuffer);

            float peakWatts = 1000f;
            for (int i = 0; i < count; i++)
            {
                if (trendBuffer[i].ReactorOutputWatts > peakWatts) { peakWatts = trendBuffer[i].ReactorOutputWatts; }
                float lw = trendBuffer[i].TotalLoadWatts > 0f ? trendBuffer[i].TotalLoadWatts : trendBuffer[i].WirelessLoadWatts;
                if (lw > peakWatts) { peakWatts = lw; }
            }
            float maxKw = XePowerTrendHistory.ComputeNicePowerCeilingKw(peakWatts);
            float maxWatts = maxKw * 1000f;
            string topKwLbl = $"{maxWatts:0}kW";
            string midKwLbl = $"{maxWatts * 0.5f:0}kW";

            float padL = 36f;
            float maxRightLblW = Math.Max(font.MeasureString(topKwLbl).X, font.MeasureString(midKwLbl).X);
            float padR = Math.Max(44f, maxRightLblW + 10f);
            float padT = 22f;
            float padB = 18f;
            Vector2 plotPos = new Vector2(outer.X + padL, outer.Y + padT);
            Vector2 plotSize = new Vector2(Math.Max(24f, outer.Width - padL - padR), Math.Max(24f, outer.Height - padT - padB));

            const float axisTitleScale = 0.85f;
            string leftAxisTitle = TextManager.Get("xe.power.axis.charge").Fallback("Charge%").Value;
            string rightAxisTitle = TextManager.Get("xe.power.axis.power").Fallback("Power kW").Value;
            font.DrawString(sb, leftAxisTitle, new Vector2(outer.X + 3f, outer.Y + 2f), XeUiPalette.WithAlpha(XeUiPalette.StatusGreen, 235), 0f, Vector2.Zero, axisTitleScale, SpriteEffects.None, 0f);
            float rightTitleW = font.MeasureString(rightAxisTitle).X * axisTitleScale;
            font.DrawString(sb, rightAxisTitle, new Vector2(Math.Max(plotPos.X, outer.Right - rightTitleW - 3f), outer.Y + 2f), XeUiPalette.WithAlpha(XeUiPalette.StatusGold, 235), 0f, Vector2.Zero, axisTitleScale, SpriteEffects.None, 0f);

            for (int g = 0; g <= 4; g++)
            {
                float frac = g / 4f;
                float gy = plotPos.Y + plotSize.Y * (1f - frac);
                GUI.DrawLine(sb, new Vector2(plotPos.X, gy), new Vector2(plotPos.X + plotSize.X, gy), XeUiPalette.WithAlpha(XeUiPalette.NeutralBtnHover, 140), width: 1f);
            }
            GUI.DrawRectangle(sb, plotPos, plotSize, XeUiPalette.WithAlpha(XeUiPalette.StatusGreenMuted, 180), isFilled: false);

            GUI.DrawString(sb, new Vector2(outer.X + 3f, plotPos.Y - 4f), "100%", XeUiPalette.WithAlpha(XeUiPalette.StatusGreen, 220), font: font);
            GUI.DrawString(sb, new Vector2(outer.X + 6f, plotPos.Y + plotSize.Y * 0.5f - 7f), "50%", GUIStyle.TextColorDim, font: font);
            GUI.DrawString(sb, new Vector2(outer.X + 10f, plotPos.Y + plotSize.Y - 12f), "0%", GUIStyle.TextColorDim, font: font);

            float xLblY = plotPos.Y + plotSize.Y + 2f;
            const float xTickScale = 0.85f;
            string nowLabel = TextManager.Get("xe.power.axis.now").Fallback("Now").Value;
            font.DrawString(sb, "-90s", new Vector2(plotPos.X, xLblY), GUIStyle.TextColorDim, 0f, Vector2.Zero, xTickScale, SpriteEffects.None, 0f);
            float midW = font.MeasureString("-45s").X * xTickScale;
            font.DrawString(sb, "-45s", new Vector2(plotPos.X + (plotSize.X - midW) * 0.5f, xLblY), GUIStyle.TextColorDim, 0f, Vector2.Zero, xTickScale, SpriteEffects.None, 0f);
            float nowW = font.MeasureString(nowLabel).X * xTickScale;
            font.DrawString(sb, nowLabel, new Vector2(plotPos.X + plotSize.X - nowW, xLblY), GUIStyle.TextColorDim, 0f, Vector2.Zero, xTickScale, SpriteEffects.None, 0f);

            GUI.DrawString(sb, new Vector2(plotPos.X + plotSize.X + 4f, plotPos.Y - 4f), topKwLbl, XeUiPalette.WithAlpha(XeUiPalette.StatusGold, 220), font: font);
            GUI.DrawString(sb, new Vector2(plotPos.X + plotSize.X + 4f, plotPos.Y + plotSize.Y * 0.5f - 7f), midKwLbl, GUIStyle.TextColorDim, font: font);
            GUI.DrawString(sb, new Vector2(plotPos.X + plotSize.X + 4f, plotPos.Y + plotSize.Y - 12f), "0kW", GUIStyle.TextColorDim, font: font);

            if (count == 0)
            {
                string emptyMsg = TextManager.Get("xe.power.trend.empty").Fallback("Collecting power telemetry...").Value;
                Vector2 sz = GUIStyle.SmallFont.MeasureString(emptyMsg);
                GUI.DrawString(sb, new Vector2(plotPos.X + (plotSize.X - sz.X) * 0.5f, plotPos.Y + (plotSize.Y - sz.Y) * 0.5f), emptyMsg, GUIStyle.TextColorDim, font: GUIStyle.SmallFont);
                return;
            }

            float stepX = count > 1 ? plotSize.X / (count - 1) : plotSize.X;

            for (int i = 0; i < count; i++)
            {
                var s = trendBuffer[i];
                float x = count > 1 ? plotPos.X + i * stepX : plotPos.X + plotSize.X * 0.5f;
                float bw = Math.Max(2f, stepX + 0.5f);
                if (s.IsShedding)
                {
                    GUI.DrawRectangle(sb, new Vector2(x - bw * 0.5f, plotPos.Y), new Vector2(bw, plotSize.Y), XeUiPalette.WithAlpha(XeUiPalette.StatusRedDeep, 55), isFilled: true);
                }

                float eRatio = Math.Clamp(s.EnergyRatio, 0f, 1f);
                if (eRatio > 0.005f)
                {
                    float barH = plotSize.Y * eRatio;
                    GUI.DrawRectangle(sb, new Vector2(x - bw * 0.5f, plotPos.Y + plotSize.Y - barH), new Vector2(bw, barH), XeUiPalette.WithAlpha(XeUiPalette.StatusGreenBright, 32), isFilled: true);
                }
            }

            Color energyClr = XeUiPalette.ChartCharge;
            Color reactorClr = XeUiPalette.ChartSupply;
            Color totalLoadClr = XeUiPalette.ChartLoad;

            for (int i = 1; i < count; i++)
            {
                var prev = trendBuffer[i - 1];
                var curr = trendBuffer[i];
                float x0 = plotPos.X + (i - 1) * stepX;
                float x1 = plotPos.X + i * stepX;

                float ey0 = plotPos.Y + plotSize.Y * (1f - Math.Clamp(prev.EnergyRatio, 0f, 1f));
                float ey1 = plotPos.Y + plotSize.Y * (1f - Math.Clamp(curr.EnergyRatio, 0f, 1f));
                GUI.DrawLine(sb, new Vector2(x0, ey0), new Vector2(x1, ey1), energyClr, width: 2f);

                float ry0 = plotPos.Y + plotSize.Y * (1f - Math.Clamp(prev.ReactorOutputWatts / maxWatts, 0f, 1f));
                float ry1 = plotPos.Y + plotSize.Y * (1f - Math.Clamp(curr.ReactorOutputWatts / maxWatts, 0f, 1f));
                GUI.DrawLine(sb, new Vector2(x0, ry0), new Vector2(x1, ry1), reactorClr, width: 1.8f);

                float prevLoadW = prev.TotalLoadWatts > 0f ? prev.TotalLoadWatts : prev.WirelessLoadWatts;
                float currLoadW = curr.TotalLoadWatts > 0f ? curr.TotalLoadWatts : curr.WirelessLoadWatts;
                float wy0 = plotPos.Y + plotSize.Y * (1f - Math.Clamp(prevLoadW / maxWatts, 0f, 1f));
                float wy1 = plotPos.Y + plotSize.Y * (1f - Math.Clamp(currLoadW / maxWatts, 0f, 1f));
                GUI.DrawLine(sb, new Vector2(x0, wy0), new Vector2(x1, wy1), totalLoadClr, width: 1.8f);
            }

            Vector2 mouse = PlayerInput.MousePosition;
            if (mouse.X >= plotPos.X && mouse.X <= plotPos.X + plotSize.X &&
                mouse.Y >= plotPos.Y && mouse.Y <= plotPos.Y + plotSize.Y)
            {
                int idx = count <= 1
                    ? 0
                    : Math.Clamp((int)MathF.Round((mouse.X - plotPos.X) / Math.Max(1f, stepX)), 0, count - 1);
                var hs = trendBuffer[idx];
                float hx = count <= 1 ? plotPos.X + plotSize.X * 0.5f : plotPos.X + idx * stepX;
                GUI.DrawLine(sb, new Vector2(hx, plotPos.Y), new Vector2(hx, plotPos.Y + plotSize.Y), Color.White * 0.65f, width: 1f);

                int secAgo = count - 1 - idx;
                float hsLoadW = hs.TotalLoadWatts > 0f ? hs.TotalLoadWatts : hs.WirelessLoadWatts;
                string batSeg = hs.VanillaBatteryWatts > 10f ? $"  B:{hs.VanillaBatteryWatts:0}kW" : string.Empty;
                string readout = $"[-{secAgo}s] E:{hs.EnergyRatio * 100f:0}%  G:{hs.ReactorOutputWatts:0}kW{batSeg}  L:{hsLoadW:0}kW  {hs.NetFlowWatts:+0;-0;0}kW";
                float rW = font.MeasureString(readout).X;
                float rx = plotPos.X + Math.Max(0f, (plotSize.X - rW) * 0.5f);
                GUI.DrawString(sb, new Vector2(rx, outer.Y + 2f), readout, Color.WhiteSmoke, XeUiPalette.WithAlpha(XeUiPalette.BackdropDim, 235), 2, font);
            }
        }
    }
}
#endif
