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
        internal readonly struct ConsumerRow
        {
            public readonly string Label;
            public readonly float Kw;
            public readonly Color Swatch;
            public readonly string Tag;
            public readonly int Count;

            public ConsumerRow(string label, float kw, Color swatch, string tag, int count = 1)
            {
                Label = label;
                Kw = kw;
                Swatch = swatch;
                Tag = tag;
                Count = count;
            }
        }

        internal readonly struct RawConsumerInput
        {
            public readonly string BaseName;
            public readonly string Room;
            public readonly float Kw;
            public readonly Color Swatch;
            public readonly string Tag;

            public RawConsumerInput(string baseName, string room, float kw, Color swatch, string tag)
            {
                BaseName = baseName;
                Room = room;
                Kw = kw;
                Swatch = swatch;
                Tag = tag;
            }
        }

        private readonly struct ConsumerGroupKey : IEquatable<ConsumerGroupKey>
        {
            public readonly string Tag;
            public readonly Color Swatch;
            public readonly string BaseName;
            public readonly string Room;

            public ConsumerGroupKey(string tag, Color swatch, string baseName, string room)
            {
                Tag = tag;
                Swatch = swatch;
                BaseName = baseName;
                Room = room;
            }

            public bool Equals(ConsumerGroupKey other) =>
                Swatch == other.Swatch &&
                string.Equals(Tag, other.Tag, StringComparison.Ordinal) &&
                string.Equals(BaseName, other.BaseName, StringComparison.Ordinal) &&
                string.Equals(Room, other.Room, StringComparison.Ordinal);

            public override bool Equals(object? obj) => obj is ConsumerGroupKey other && Equals(other);
            public override int GetHashCode() => HashCode.Combine(Tag, Swatch, BaseName, Room);
        }

        private const double ConsumerCacheIntervalSeconds = 0.25;
        private readonly List<(ushort EntityId, float Watts)> directWiredScratch = new();
        private readonly List<RawConsumerInput> rawConsumersScratch = new(48);
        private readonly List<ConsumerRow> consumerRowsScratch = new(32);
        private double nextConsumerRefreshTime;
        private int cachedConsumerSubId;
        private float cachedConsumerOtherWiredKw = -1f;
        private float cachedConsumerChargeKw = -1f;
        private bool cachedConsumerShowCharge;
        private LanguageIdentifier cachedConsumerLang;
        private int cachedTotalDeviceCount;

        private void InvalidateBreakdownCardCache()
        {
            nextConsumerRefreshTime = 0;
            cachedConsumerSubId = 0;
            cachedConsumerOtherWiredKw = -1f;
            cachedConsumerChargeKw = -1f;
            cachedConsumerShowCharge = false;
            cachedTotalDeviceCount = 0;
            rawConsumersScratch.Clear();
            consumerRowsScratch.Clear();
        }

        internal static int AggregateConsumerGroups(IReadOnlyList<RawConsumerInput> inputs, List<ConsumerRow> destination)
        {
            destination.Clear();
            if (inputs.Count == 0) { return 0; }

            var groups = new Dictionary<ConsumerGroupKey, (float Kw, int Count)>(inputs.Count);
            int totalDevices = 0;
            for (int i = 0; i < inputs.Count; i++)
            {
                var item = inputs[i];
                var key = new ConsumerGroupKey(item.Tag ?? string.Empty, item.Swatch, item.BaseName ?? string.Empty, item.Room ?? string.Empty);
                if (groups.TryGetValue(key, out var existing))
                {
                    groups[key] = (existing.Kw + item.Kw, existing.Count + 1);
                }
                else
                {
                    groups[key] = (item.Kw, 1);
                }
                totalDevices++;
            }

            foreach (var kv in groups)
            {
                var k = kv.Key;
                int cnt = kv.Value.Count;
                bool hasRoom = !string.IsNullOrEmpty(k.Room) && k.Room != "-";
                string label = cnt > 1
                    ? (hasRoom ? $"{k.BaseName} \u00d7{cnt} ({k.Room})" : $"{k.BaseName} \u00d7{cnt}")
                    : (hasRoom ? $"{k.BaseName} ({k.Room})" : k.BaseName);
                destination.Add(new ConsumerRow(label, kv.Value.Kw, k.Swatch, k.Tag, cnt));
            }

            destination.Sort(static (a, b) =>
            {
                int cmp = b.Kw.CompareTo(a.Kw);
                return cmp != 0 ? cmp : string.Compare(a.Label, b.Label, StringComparison.Ordinal);
            });
            return totalDevices;
        }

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
            double now = Timing.TotalTime;
            var curLang = GameSettings.CurrentConfig.Language;
            if (!DebugForceShowBreakdownCard &&
                nextConsumerRefreshTime > 0 &&
                now < nextConsumerRefreshTime &&
                cachedConsumerSubId == subId &&
                cachedConsumerLang == curLang &&
                cachedConsumerShowCharge == showCharge &&
                MathF.Abs(cachedConsumerOtherWiredKw - otherWiredKw) <= 1f &&
                MathF.Abs(cachedConsumerChargeKw - chargeKw) <= 1f)
            {
                return;
            }

            rawConsumersScratch.Clear();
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
                    Color sw = e.Tier switch
                    {
                        XePowerPriorityTier.Critical => cCrit,
                        XePowerPriorityTier.Low => cLow,
                        _ => cStd
                    };
                    rawConsumersScratch.Add(new RawConsumerInput(dev.Name, GetRoomName(e.EntityId), kw, sw, tagWireless));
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
                            ExtractNameAndRoom(entry.EntityId, out string baseName, out string room);
                            rawConsumersScratch.Add(new RawConsumerInput(baseName, room, entry.Watts, cOtherWired, tagDirect));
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
                        ExtractNameAndRoom(entry.EntityId, out string baseName, out string room);
                        rawConsumersScratch.Add(new RawConsumerInput(baseName, room, entry.Watts, cOtherWired, tagDirect));
                    }
                }

                float residualDirectKw = otherWiredKw - listedDirectKw;
                if (residualDirectKw > 2f)
                {
                    string otherLbl = TextManager.Get("xe.power.card.otherdirect").Fallback("Other Direct Load").Value;
                    rawConsumersScratch.Add(new RawConsumerInput(otherLbl, string.Empty, residualDirectKw, cOtherWired, tagDirect));
                }

                var allNodes = XenoEnergistics.Network.XeNodeRegistry.GetNodes();
                for (int i = 0; i < allNodes.Count; i++)
                {
                    var node = allNodes[i];
                    if (node == null || node.Removed || node.ParentInventory != null || node.Submarine?.ID != subId) { continue; }
                    if (!XePowerTelemetry.IsFixedPoweredXeNode(node)) { continue; }
                    float kw = XePowerTelemetry.GetActiveXeNodeWatts(node, out _, out _);
                    if (kw <= 0.5f) { continue; }
                    rawConsumersScratch.Add(new RawConsumerInput(node.Name, GetRoomName(node.ID), kw, cXe, tagXe));
                }
            }

            if (showCharge)
            {
                rawConsumersScratch.Add(new RawConsumerInput(chargeLbl, string.Empty, chargeKw, cCharge, string.Empty));
            }

            cachedTotalDeviceCount = AggregateConsumerGroups(rawConsumersScratch, consumerRowsScratch);
            cachedConsumerSubId = subId;
            cachedConsumerOtherWiredKw = otherWiredKw;
            cachedConsumerChargeKw = chargeKw;
            cachedConsumerShowCharge = showCharge;
            cachedConsumerLang = curLang;
            nextConsumerRefreshTime = now + ConsumerCacheIntervalSeconds;
        }

        private static void ExtractNameAndRoom(ushort entityId, out string baseName, out string room)
        {
            if (Entity.FindEntityByID(entityId) is Item dev && !dev.Removed)
            {
                baseName = dev.Name;
                room = GetRoomName(entityId);
                return;
            }
            baseName = $"#{entityId}";
            room = string.Empty;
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
