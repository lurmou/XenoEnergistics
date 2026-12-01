#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using XenoEnergistics.Display;
using XenoEnergistics.UI;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace XenoEnergistics.Rendering
{
    /// <summary>
    /// Renders unified multi-tile XE modular display surfaces in world space and handles direct
    /// in-world clicks on RemoteSwitch widgets without forcing the editor dialog open.
    /// </summary>
    public static class XeDisplayWorldRenderer
    {
        private readonly struct SwitchHitBox
        {
            public readonly ushort MasterPanelId;
            public readonly int Channel;
            public readonly Vector2 WorldMin; // draw coords X, -WorldMaxY
            public readonly Vector2 WorldSize;

            public SwitchHitBox(ushort masterPanelId, int channel, Vector2 worldMin, Vector2 worldSize)
            {
                MasterPanelId = masterPanelId;
                Channel = channel;
                WorldMin = worldMin;
                WorldSize = worldSize;
            }
        }

        private static readonly List<SwitchHitBox> ActiveSwitchHits = new();
        private static double _lastSwitchClickTime;
        private static double _lastTelemetryRefreshTime;
        private static readonly Dictionary<ushort, XeDisplayTelemetrySnapshot> SpTelemetryCache = new();

        public static void ClearCaches()
        {
            ActiveSwitchHits.Clear();
            SpTelemetryCache.Clear();
            _lastSwitchClickTime = 0;
            _lastTelemetryRefreshTime = 0;
        }

        public static void HandleWorldClick(Character? character, Camera? cam)
        {
            if (character == null || character != Character.Controlled || cam == null || ActiveSwitchHits.Count == 0)
            {
                return;
            }

            if (GUI.MouseOn != null || XeVanillaDisplayUiBuilder.IsOpen)
            {
                return;
            }

            if (!PlayerInput.PrimaryMouseButtonClicked())
            {
                return;
            }

            double now = Timing.TotalTime;
            if ((now - _lastSwitchClickTime) < 0.22)
            {
                return;
            }

            if (character.HeldItems != null)
            {
                foreach (var held in character.HeldItems)
                {
                    if (held != null && held.GetComponent<XeLinkerComponent>() != null)
                    {
                        return;
                    }
                }
            }

            Vector2 cursorWorld = cam.ScreenToWorld(PlayerInput.MousePosition);
            // Convert world cursor to spriteBatch draw Y (-worldY)
            Vector2 cursorDraw = new Vector2(cursorWorld.X, -cursorWorld.Y);

            for (int i = ActiveSwitchHits.Count - 1; i >= 0; i--)
            {
                var hit = ActiveSwitchHits[i];
                if (cursorDraw.X >= hit.WorldMin.X &&
                    cursorDraw.X <= hit.WorldMin.X + hit.WorldSize.X &&
                    cursorDraw.Y >= hit.WorldMin.Y &&
                    cursorDraw.Y <= hit.WorldMin.Y + hit.WorldSize.Y)
                {
                    if (Entity.FindEntityByID(hit.MasterPanelId) is Item masterItem &&
                        Vector2.Distance(character.WorldPosition, masterItem.WorldPosition) <= 320f)
                    {
                        _lastSwitchClickTime = now;
                        XeCommandBus.RequestToggleDisplaySwitch(hit.MasterPanelId, hit.Channel, null, character);
                    }
                    return;
                }
            }
        }

        public static void DrawPanel(
            SpriteBatch spriteBatch,
            XeDisplayPanelComponent panelComp,
            Item panelItem,
            float itemDepth)
        {
            if (spriteBatch == null || panelComp == null || panelItem == null || panelItem.Removed || panelItem.ParentInventory != null)
            {
                return;
            }

            var cluster = XeDisplayClusterManager.GetClusterForPanel(panelItem.ID);
            if (cluster != null && cluster.MasterEntityId != panelItem.ID)
            {
                return;
            }

            // Refresh SP telemetry lazily once per second
            if (Authority.IsServerAuthority && (Timing.TotalTime - _lastTelemetryRefreshTime) >= 1.0)
            {
                _lastTelemetryRefreshTime = Timing.TotalTime;
                var allClusters = XeDisplayClusterManager.GetAllClusters();
                for (int i = 0; i < allClusters.Count; i++)
                {
                    if (Entity.FindEntityByID(allClusters[i].MasterEntityId) is Item m && !m.Removed)
                    {
                        SpTelemetryCache[m.ID] = XeDisplayTelemetryService.BuildSnapshotForMasterPanel(m);
                    }
                }
            }

            // Prune stale switch hitboxes for this master panel
            for (int i = ActiveSwitchHits.Count - 1; i >= 0; i--)
            {
                if (ActiveSwitchHits[i].MasterPanelId == panelItem.ID)
                {
                    ActiveSwitchHits.RemoveAt(i);
                }
            }

            float minX = cluster != null ? cluster.MinWorldX : panelItem.WorldPosition.X - Math.Max(32f, panelItem.RectWidth * 0.5f);
            float maxX = cluster != null ? cluster.MaxWorldX : panelItem.WorldPosition.X + Math.Max(32f, panelItem.RectWidth * 0.5f);
            float minY = cluster != null ? cluster.MinWorldY : panelItem.WorldPosition.Y - Math.Max(18f, panelItem.RectHeight * 0.5f);
            float maxY = cluster != null ? cluster.MaxWorldY : panelItem.WorldPosition.Y + Math.Max(18f, panelItem.RectHeight * 0.5f);

            // In Barotrauma SpriteBatch world draw coordinates, Y is negated.
            Vector2 topLeft = new Vector2(minX, -maxY);
            Vector2 totalSize = new Vector2(Math.Max(24f, maxX - minX), Math.Max(16f, maxY - minY));

            float bgDepth = Math.Max(0.01f, itemDepth - 0.01f);
            float fgDepth = Math.Max(0.005f, itemDepth - 0.02f);

            var cfg = panelComp.CachedConfig;
            GetThemeColors(cfg.Theme, out Color frameBg, out Color innerBg, out Color borderClr, out Color accentClr);

            var snap = GetTelemetry(panelItem.ID);
            bool online = snap?.GridOnline ?? (XeDisplayTelemetryService.ResolveGridForPanel(panelItem)?.IsOnline ?? false);

            // Outer bezel & inner screen
            GUI.DrawRectangle(spriteBatch, topLeft, totalSize, frameBg, isFilled: true, depth: bgDepth);
            GUI.DrawRectangle(spriteBatch, topLeft, totalSize, borderClr, isFilled: false, depth: fgDepth, thickness: 1.5f);

            float pad = 3f;
            float headerH = Math.Clamp(totalSize.Y * 0.16f, 8f, 14f);
            Vector2 innerPos = topLeft + new Vector2(pad, pad + headerH);
            Vector2 innerSize = new Vector2(Math.Max(10f, totalSize.X - pad * 2f), Math.Max(8f, totalSize.Y - pad * 2f - headerH));

            GUI.DrawRectangle(spriteBatch, topLeft + new Vector2(pad, pad), new Vector2(innerSize.X, headerH - 1f), innerBg * 0.9f, isFilled: true, depth: bgDepth - 0.001f);
            GUI.DrawRectangle(spriteBatch, innerPos, innerSize, innerBg, isFilled: true, depth: bgDepth - 0.001f);

            // Header bar: dot + title + WxH badge
            Color dotColor = online ? new Color(70, 230, 140, 255) : new Color(235, 80, 80, 255);
            GUI.DrawRectangle(spriteBatch, topLeft + new Vector2(pad + 2f, pad + headerH * 0.25f), new Vector2(4f, Math.Max(3f, headerH * 0.5f)), dotColor, isFilled: true, depth: fgDepth);

            string title = !string.IsNullOrWhiteSpace(cfg.DisplayName)
                ? cfg.DisplayName
                : TextManager.Get("xe.display.world.title").Fallback("XE MONITOR").Value;
            string sizeBadge = cluster != null ? $"{cluster.TilesWide}x{cluster.TilesHigh}" : "1x1";
            DrawFittedText(spriteBatch, title, topLeft + new Vector2(pad + 8f, pad + 1f), new Vector2(Math.Max(16f, innerSize.X - 32f), headerH - 1f), accentClr, fgDepth, maxScale: 0.56f);
            DrawFittedText(spriteBatch, sizeBadge, topLeft + new Vector2(topLeft.X + totalSize.X - pad - 24f - topLeft.X, pad + 1f), new Vector2(24f, headerH - 1f), borderClr, fgDepth, maxScale: 0.48f, Alignment.CenterRight);

            int cols = cluster?.LogicalCols ?? 2;
            int rows = cluster?.LogicalRows ?? 1;
            float cellW = innerSize.X / Math.Max(1, cols);
            float cellH = innerSize.Y / Math.Max(1, rows);

            if (cfg.Widgets.Count == 0)
            {
                string emptyMsg = online ? "XE READY [E]" : "XE OFFLINE";
                DrawFittedText(spriteBatch, emptyMsg, innerPos + new Vector2(2f, 2f), innerSize - new Vector2(4f, 4f), online ? accentClr * 0.7f : dotColor, fgDepth, maxScale: 0.48f, Alignment.Center);
                return;
            }

            for (int i = 0; i < cfg.Widgets.Count; i++)
            {
                var w = cfg.Widgets[i];
                if (w == null || w.Staged) { continue; }
                if (w.Col >= cols || w.Row >= rows) { continue; }

                int cSpan = Math.Min(w.ColSpan, cols - w.Col);
                int rSpan = Math.Min(w.RowSpan, rows - w.Row);
                Vector2 wPos = innerPos + new Vector2(w.Col * cellW + 1.5f, w.Row * cellH + 1.5f);
                Vector2 wSize = new Vector2(Math.Max(6f, cSpan * cellW - 3f), Math.Max(6f, rSpan * cellH - 3f));

                DrawWidget(spriteBatch, panelItem.ID, w, wPos, wSize, snap, online, accentClr, borderClr, fgDepth);
            }
        }

        private static void DrawWidget(
            SpriteBatch sb,
            ushort masterId,
            XeDisplayWidgetConfig w,
            Vector2 pos,
            Vector2 size,
            XeDisplayTelemetrySnapshot? snap,
            bool online,
            Color accentClr,
            Color borderClr,
            float depth)
        {
            GUI.DrawRectangle(sb, pos, size, new Color(18, 28, 38, 220), isFilled: true, depth: depth + 0.002f);
            GUI.DrawRectangle(sb, pos, size, borderClr * 0.65f, isFilled: false, depth: depth + 0.001f, thickness: 1f);

            Vector2 innerPos = pos + new Vector2(2.5f, 2f);
            Vector2 innerSize = new Vector2(Math.Max(4f, size.X - 5f), Math.Max(4f, size.Y - 4f));

            switch (w.Type)
            {
                case XeDisplayWidgetType.ItemStock:
                {
                    int count = ResolveItemCount(snap, w.TargetItemId, w.OnlyCountUsable);
                    string itemName = ResolveItemDisplayName(w.TargetItemId);
                    Color valClr = !online
                        ? new Color(220, 80, 80, 255)
                        : (count <= 0 ? new Color(255, 90, 90, 255) : (count <= w.Threshold ? new Color(255, 195, 75, 255) : new Color(95, 240, 170, 255)));

                    float topH = innerSize.Y * 0.40f;
                    DrawFittedText(sb, itemName, innerPos, new Vector2(innerSize.X, topH), Color.WhiteSmoke * 0.92f, depth, maxScale: 0.55f);
                    string valText = online ? count.ToString() : "OFF";
                    DrawFittedText(sb, valText, innerPos + new Vector2(0f, topH), new Vector2(innerSize.X, innerSize.Y - topH), valClr, depth, maxScale: 0.92f, Alignment.CenterRight);
                    break;
                }
                case XeDisplayWidgetType.ProgressBar:
                {
                    ResolveProgressValues(w, snap, out string label, out int cur, out int max);
                    float ratio = max > 0 ? Math.Clamp((float)cur / max, 0f, 1f) : 0f;
                    Color fillClr = ratio < 0.25f ? new Color(245, 95, 85, 255) : (ratio < 0.6f ? new Color(245, 195, 75, 255) : accentClr);

                    float lblH = innerSize.Y * 0.48f;
                    DrawFittedText(sb, $"{label} {cur}/{max}", innerPos, new Vector2(innerSize.X, lblH), Color.WhiteSmoke, depth, maxScale: 0.52f);
                    Vector2 barPos = innerPos + new Vector2(0f, lblH + 1f);
                    Vector2 barSize = new Vector2(innerSize.X, Math.Max(3f, innerSize.Y - lblH - 2f));
                    GUI.DrawRectangle(sb, barPos, barSize, new Color(8, 12, 18, 255), isFilled: true, depth: depth + 0.0005f);
                    if (ratio > 0f)
                    {
                        GUI.DrawRectangle(sb, barPos, new Vector2(barSize.X * ratio, barSize.Y), fillClr, isFilled: true, depth: depth);
                    }
                    break;
                }
                case XeDisplayWidgetType.StockChart:
                {
                    var itemTel = FindItemTelemetry(snap, w.TargetItemId);
                    string itemName = ResolveItemDisplayName(w.TargetItemId);
                    string stat = itemTel == null
                        ? (online ? "0" : "OFF")
                        : (w.ChartMode == XeChartMode.ThroughputPerMin
                            ? $"{itemTel.ThroughputPerMin:+0.#;-0.#;0}/m"
                            : ResolveItemCount(snap, w.TargetItemId, w.OnlyCountUsable).ToString());

                    float hdrH = Math.Min(12f, innerSize.Y * 0.36f);
                    DrawFittedText(sb, itemName, innerPos, new Vector2(innerSize.X * 0.62f, hdrH), Color.WhiteSmoke * 0.9f, depth, maxScale: 0.48f);
                    DrawFittedText(sb, stat, innerPos + new Vector2(innerSize.X * 0.62f, 0f), new Vector2(innerSize.X * 0.38f, hdrH), accentClr, depth, maxScale: 0.50f, Alignment.CenterRight);

                    Vector2 plotPos = innerPos + new Vector2(0f, hdrH + 1f);
                    Vector2 plotSize = new Vector2(innerSize.X, Math.Max(4f, innerSize.Y - hdrH - 2f));
                    GUI.DrawRectangle(sb, plotPos, plotSize, new Color(8, 14, 22, 230), isFilled: true, depth: depth + 0.0005f);

                    var hist = itemTel?.History;
                    if (hist != null && hist.Count >= 2)
                    {
                        int minV = int.MaxValue;
                        int maxV = int.MinValue;
                        for (int i = 0; i < hist.Count; i++)
                        {
                            if (hist[i] < minV) minV = hist[i];
                            if (hist[i] > maxV) maxV = hist[i];
                        }
                        int span = Math.Max(1, maxV - minV);
                        float stepX = plotSize.X / Math.Max(1, hist.Count - 1);
                        for (int i = 1; i < hist.Count; i++)
                        {
                            float y0 = plotPos.Y + plotSize.Y - 1f - ((hist[i - 1] - minV) / (float)span) * Math.Max(2f, plotSize.Y - 2f);
                            float y1 = plotPos.Y + plotSize.Y - 1f - ((hist[i] - minV) / (float)span) * Math.Max(2f, plotSize.Y - 2f);
                            GUI.DrawLine(sb, new Vector2(plotPos.X + (i - 1) * stepX, y0), new Vector2(plotPos.X + i * stepX, y1), accentClr, depth: depth, width: 1.2f);
                        }
                    }
                    break;
                }
                case XeDisplayWidgetType.MachineStatus:
                {
                    var m = FindMachineSummary(snap, w.TargetMachineId);
                    Color stClr = m == null ? Color.Gray : (m.IsHealthy ? new Color(90, 235, 160, 255) : new Color(255, 175, 70, 255));
                    string title = m?.Name ?? TextManager.Get("xe.display.machine.autoreactor").Fallback("Reactor").Value;
                    string detail = m?.Detail ?? (online ? "..." : "OFF");
                    DrawFittedText(sb, title, innerPos, new Vector2(innerSize.X, innerSize.Y * 0.46f), stClr, depth, maxScale: 0.52f);
                    DrawFittedText(sb, detail, innerPos + new Vector2(0f, innerSize.Y * 0.48f), new Vector2(innerSize.X, innerSize.Y * 0.50f), Color.WhiteSmoke, depth, maxScale: 0.50f);
                    break;
                }
                case XeDisplayWidgetType.FaultList:
                {
                    var faults = snap?.Faults;
                    if (faults == null || faults.Count == 0)
                    {
                        DrawFittedText(sb, "OK", innerPos, innerSize, new Color(90, 235, 160, 255), depth, maxScale: 0.56f, Alignment.Center);
                    }
                    else
                    {
                        int showCount = Math.Min(3, faults.Count);
                        float rowH = innerSize.Y / showCount;
                        for (int i = 0; i < showCount; i++)
                        {
                            var f = faults[i];
                            Color fClr = f.IsCritical ? new Color(255, 95, 95, 255) : new Color(255, 195, 75, 255);
                            string line = $"! {f.Name} {f.ConditionPct:0}%";
                            DrawFittedText(sb, line, innerPos + new Vector2(0f, i * rowH), new Vector2(innerSize.X, rowH), fClr, depth, maxScale: 0.50f);
                        }
                    }
                    break;
                }
                case XeDisplayWidgetType.RemoteSwitch:
                {
                    bool on = w.SwitchState;
                    int ch = w.SwitchChannel == 2 ? 2 : 1;
                    string lbl = string.IsNullOrWhiteSpace(w.Text) ? $"SIG {ch}" : w.Text;
                    Color pillClr = on ? new Color(55, 190, 120, 255) : new Color(65, 78, 92, 255);
                    GUI.DrawRectangle(sb, pos + new Vector2(1f, 1f), size - new Vector2(2f, 2f), pillClr * 0.45f, isFilled: true, depth: depth + 0.001f);
                    DrawFittedText(sb, lbl, innerPos, new Vector2(innerSize.X, innerSize.Y * 0.48f), Color.WhiteSmoke, depth, maxScale: 0.54f, Alignment.Center);
                    DrawFittedText(sb, on ? "[ ON ]" : "[ OFF ]", innerPos + new Vector2(0f, innerSize.Y * 0.48f), new Vector2(innerSize.X, innerSize.Y * 0.50f), on ? new Color(130, 255, 185, 255) : Color.LightGray, depth, maxScale: 0.60f, Alignment.Center);
                    ActiveSwitchHits.Add(new SwitchHitBox(masterId, ch, pos, size));
                    break;
                }
                case XeDisplayWidgetType.TextLabel:
                {
                    Color txtClr = GetPresetColor(w.ColorPreset, accentClr);
                    float maxScale = w.TextSize switch { 0 => 0.50f, 2 => 1.05f, _ => 0.72f };
                    string txt = string.IsNullOrWhiteSpace(w.Text) ? "TEXT" : w.Text;
                    DrawFittedText(sb, txt, innerPos, innerSize, txtClr, depth, maxScale: maxScale, Alignment.Center);
                    break;
                }
                case XeDisplayWidgetType.NetworkPerf:
                {
                    double us = snap?.AvgTickMicros ?? (XeServices.Network?.AverageTickMicros ?? 0.0);
                    int bwUsed = snap?.BandwidthUsed ?? 0;
                    int bwMax = snap?.BandwidthMax ?? 0;
                    int jobs = snap?.ActiveCraftJobs ?? 0;
                    DrawFittedText(sb, $"BW {bwUsed}/{bwMax} J:{jobs}", innerPos, new Vector2(innerSize.X, innerSize.Y * 0.48f), Color.WhiteSmoke, depth, maxScale: 0.54f);
                    DrawFittedText(sb, $"CPU {us:0.0} us", innerPos + new Vector2(0f, innerSize.Y * 0.50f), new Vector2(innerSize.X, innerSize.Y * 0.48f), accentClr, depth, maxScale: 0.56f);
                    break;
                }
                case XeDisplayWidgetType.EnergyPool:
                {
                    float stored = snap?.EnergyStoredWMin ?? 0f;
                    float cap = snap?.EnergyCapacityWMin ?? 0f;
                    float flowW = snap?.EnergyNetFlowWatts ?? 0f;
                    float etaSec = snap?.EnergyEtaSeconds ?? 0f;
                    int cells = snap?.EnergyCellCount ?? 0;
                    int modeIdx = snap?.PowerHubMode ?? 1;
                    float reserveRatio = MathHelper.Clamp(snap?.EnergyReserveRatio ?? 0.15f, 0f, 0.80f);
                    int wpDevices = snap?.WirelessDeviceCount ?? 0;
                    int wpProfile = snap?.WirelessProfile ?? 0;
                    bool wpShed = snap?.WirelessShedding ?? false;
                    float wpEma5 = snap?.WirelessEma5sWatts ?? 0f;
                    float ratio = cap > 0.01f ? MathHelper.Clamp(stored / cap, 0f, 1f) : 0f;

                    string modeTag = modeIdx switch
                    {
                        0 => TextManager.Get("xe.powerhub.mode.xeonly").Fallback("XE").Value,
                        2 => TextManager.Get("xe.powerhub.mode.fullemergency").Fallback("FULL").Value,
                        _ => TextManager.Get("xe.display.energy.peak").Fallback("PEAK").Value
                    };
                    string profileBadge = wpShed
                        ? $" [{TextManager.Get("xe.wpower.shedding").Fallback("SHED").Value}]"
                        : wpProfile switch
                        {
                            1 => $" [{TextManager.Get("xe.wpower.profile.silent").Fallback("SIL").Value}]",
                            2 => $" [{TextManager.Get("xe.wpower.profile.combat").Fallback("CMB").Value}]",
                            3 => $" [{TextManager.Get("xe.wpower.profile.eco").Fallback("ECO").Value}]",
                            _ => string.Empty
                        };
                    string ePrefix = TextManager.Get("xe.display.energy.label").Fallback("Matrix").Value;
                    string pctText = cells > 0
                        ? $"{ePrefix} {ratio * 100f:0}% [{modeTag}]{profileBadge}"
                        : TextManager.Get("xe.header.energyempty").Fallback("No Cells").Value;
                    Color hdrClr = wpShed ? new Color(255, 110, 90, 255) : Color.WhiteSmoke;
                    string flowKw = Math.Abs(flowW) < 1f
                        ? "0.0kW"
                        : (flowW > 0f ? $"+{flowW / 1000f:0.0}kW" : $"{flowW / 1000f:0.0}kW");
                    string etaTxt = XenoEnergistics.Power.XeEnergyPoolService.FormatEtaLabel(etaSec);
                    Color flowClr = wpShed
                        ? new Color(255, 110, 90, 255)
                        : (flowW > 5f ? new Color(90, 235, 160, 255) : (flowW < -5f ? new Color(255, 195, 75, 255) : accentClr));

                    float hdrH = innerSize.Y * 0.42f;
                    DrawFittedText(sb, pctText, innerPos, new Vector2(innerSize.X, hdrH), hdrClr, depth, maxScale: 0.48f);

                    Vector2 barPos = innerPos + new Vector2(0f, hdrH + 1f);
                    float barH = Math.Max(3f, innerSize.Y * 0.22f);
                    GUI.DrawRectangle(sb, barPos, new Vector2(innerSize.X, barH), new Color(8, 12, 18, 255), isFilled: true, depth: depth + 0.0005f);
                    if (ratio > 0f)
                    {
                        Color barClr = ratio < 0.16f ? new Color(245, 95, 85, 255) : (flowW < -5f ? new Color(245, 195, 75, 255) : new Color(90, 235, 160, 255));
                        GUI.DrawRectangle(sb, barPos, new Vector2(innerSize.X * ratio, barH), barClr, isFilled: true, depth: depth);
                    }
                    if (modeIdx == 1 && reserveRatio > 0.01f)
                    {
                        float tickX = barPos.X + innerSize.X * reserveRatio;
                        GUI.DrawRectangle(sb, new Vector2(tickX, barPos.Y - 1f), new Vector2(2f, barH + 2f), new Color(255, 200, 75, 235), isFilled: true, depth: depth - 0.0005f);
                    }

                    float botY = hdrH + barH + 2f;
                    float botH = Math.Max(4f, innerSize.Y - botY);
                    string botText = wpDevices > 0
                        ? $"{flowKw} {etaTxt} · {wpEma5 / 1000f:0.0}kW"
                        : $"{flowKw} {etaTxt}";
                    DrawFittedText(sb, botText, innerPos + new Vector2(0f, botY), new Vector2(innerSize.X, botH), flowClr, depth, maxScale: 0.48f);
                    break;
                }
            }
        }

        private static XeDisplayTelemetrySnapshot? GetTelemetry(ushort masterId)
        {
            if (Authority.IsClientOnly)
            {
                return XeDisplayTelemetryService.GetCachedTelemetry(masterId);
            }
            return SpTelemetryCache.TryGetValue(masterId, out var snap) ? snap : null;
        }

        private static XeDisplayItemTelemetry? FindItemTelemetry(XeDisplayTelemetrySnapshot? snap, string itemId)
        {
            if (snap == null || string.IsNullOrWhiteSpace(itemId)) { return null; }
            for (int i = 0; i < snap.Items.Count; i++)
            {
                if (string.Equals(snap.Items[i].ItemId, itemId.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return snap.Items[i];
                }
            }
            return null;
        }

        private static int ResolveItemCount(XeDisplayTelemetrySnapshot? snap, string itemId, bool usableOnly)
        {
            var entry = FindItemTelemetry(snap, itemId);
            if (entry == null) { return 0; }
            return usableOnly ? entry.UsableCount : entry.TotalCount;
        }

        private static void ResolveProgressValues(XeDisplayWidgetConfig w, XeDisplayTelemetrySnapshot? snap, out string label, out int cur, out int max)
        {
            switch (w.ProgressMode)
            {
                case XeProgressMode.GridSlotUsage:
                    label = TextManager.Get("xe.ui.slots").Fallback("SLOTS").Value;
                    cur = snap?.UsedSlots ?? 0;
                    max = Math.Max(1, snap?.TotalSlots ?? 1);
                    break;
                case XeProgressMode.VirtualDriveUsage:
                    label = TextManager.Get("xe.ui.cells").Fallback("CELLS").Value;
                    cur = snap?.VirtualUsedBytes ?? 0;
                    max = Math.Max(1, snap?.VirtualMaxBytes ?? 1);
                    break;
                default:
                    label = ResolveItemDisplayName(w.TargetItemId);
                    cur = ResolveItemCount(snap, w.TargetItemId, w.OnlyCountUsable);
                    max = Math.Max(1, w.TargetCount);
                    break;
            }
        }

        private static XeDisplayMachineSummary? FindMachineSummary(XeDisplayTelemetrySnapshot? snap, ushort machineId)
        {
            if (snap == null || snap.Machines.Count == 0) { return null; }
            if (machineId == 0) { return snap.Machines[0]; }
            for (int i = 0; i < snap.Machines.Count; i++)
            {
                if (snap.Machines[i].EntityId == machineId) { return snap.Machines[i]; }
            }
            return snap.Machines[0];
        }

        private static string ResolveItemDisplayName(string itemId)
        {
            if (string.IsNullOrWhiteSpace(itemId)) { return "-"; }
            if (ItemPrefab.Prefabs.TryGet(new Identifier(itemId.Trim()), out var prefab) && !string.IsNullOrWhiteSpace(prefab.Name?.Value))
            {
                return prefab.Name.Value;
            }
            return itemId.Trim();
        }

        private static void DrawFittedText(
            SpriteBatch sb,
            string text,
            Vector2 pos,
            Vector2 box,
            Color color,
            float depth,
            float maxScale = 0.45f,
            Alignment align = Alignment.CenterLeft)
        {
            if (string.IsNullOrEmpty(text) || box.X < 1f || box.Y < 1f) { return; }
            var font = GUIStyle.Font ?? GUIStyle.SmallFont;
            if (font == null) { return; }

            Vector2 measured = font.MeasureString(text, removeExtraSpacing: true);
            if (measured.X < 1f || measured.Y < 1f) { return; }

            float scale = MathF.Min(maxScale, MathF.Min(box.X / measured.X, box.Y / measured.Y));
            if (scale < 0.12f) { scale = 0.12f; }

            Vector2 drawnSize = measured * scale;
            float drawX = align switch
            {
                Alignment.Center => pos.X + (box.X - drawnSize.X) * 0.5f,
                Alignment.CenterRight => pos.X + (box.X - drawnSize.X),
                _ => pos.X
            };
            float drawY = pos.Y + (box.Y - drawnSize.Y) * 0.5f;

            font.DrawString(
                sb,
                text,
                new Vector2(drawX, drawY),
                color,
                0f,
                Vector2.Zero,
                scale,
                SpriteEffects.None,
                depth,
                Alignment.TopLeft,
                ForceUpperCase.No,
                null);
        }

        private static void GetThemeColors(XeDisplayTheme theme, out Color frameBg, out Color innerBg, out Color border, out Color accent)
        {
            switch (theme)
            {
                case XeDisplayTheme.Midnight:
                    frameBg = new Color(18, 22, 36, 245);
                    innerBg = new Color(10, 13, 24, 245);
                    border = new Color(115, 145, 235, 255);
                    accent = new Color(165, 200, 255, 255);
                    break;
                case XeDisplayTheme.AmberTac:
                    frameBg = new Color(28, 24, 16, 245);
                    innerBg = new Color(14, 12, 8, 245);
                    border = new Color(210, 155, 60, 255);
                    accent = new Color(255, 205, 95, 255);
                    break;
                default:
                    frameBg = new Color(14, 26, 34, 245);
                    innerBg = new Color(7, 15, 22, 245);
                    border = new Color(65, 185, 215, 255);
                    accent = new Color(105, 235, 255, 255);
                    break;
            }
        }

        private static Color GetPresetColor(int preset, Color defaultAccent) => preset switch
        {
            1 => Color.WhiteSmoke,
            2 => new Color(90, 235, 160, 255),
            3 => new Color(255, 195, 75, 255),
            4 => new Color(255, 90, 90, 255),
            _ => defaultAccent
        };
    }
}
#endif
