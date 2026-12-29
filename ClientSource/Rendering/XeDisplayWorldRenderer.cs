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

        private static readonly Identifier WrenchTag = "wrench".ToIdentifier();
        private static readonly Identifier DeattachToolTag = "deattachtool".ToIdentifier();
        private static readonly Identifier ScrewdriverTag = "screwdriver".ToIdentifier();

        private static readonly List<SwitchHitBox> ActiveSwitchHits = new();
        private static double _lastSwitchClickTime;
        private static ushort _hoveredSwitchMasterId;
        private static int _hoveredSwitchChannel;
        private static double _lastTelemetryRefreshTime;
        private static readonly Dictionary<ushort, XeDisplayTelemetrySnapshot> SpTelemetryCache = new();
        private static readonly Dictionary<string, string> ItemDisplayNameCache = new(StringComparer.OrdinalIgnoreCase);
        private static LanguageIdentifier _cachedNameLang;

        public static void ClearCaches()
        {
            ActiveSwitchHits.Clear();
            SpTelemetryCache.Clear();
            ItemDisplayNameCache.Clear();
            _lastSwitchClickTime = 0;
            _hoveredSwitchMasterId = 0;
            _hoveredSwitchChannel = 0;
            _lastTelemetryRefreshTime = 0;
        }

        private static bool IsBlockingSwitchToolHeld(Character character)
        {
            if (character.HeldItems == null) { return false; }
            foreach (var held in character.HeldItems)
            {
                if (held == null || held.Removed) { continue; }
                if (held.GetComponent<XeLinkerComponent>() != null ||
                    held.GetComponent<Wire>() != null ||
                    held.GetComponent<Holdable>() is { Attachable: true, Attached: false } ||
                    held.HasTag(WrenchTag) ||
                    held.HasTag(DeattachToolTag) ||
                    held.HasTag(ScrewdriverTag))
                {
                    return true;
                }
            }
            return false;
        }

        public static void HandleWorldClick(Character? character, Camera? cam)
        {
            _hoveredSwitchMasterId = 0;
            _hoveredSwitchChannel = 0;

            if (character == null || character != Character.Controlled || cam == null || ActiveSwitchHits.Count == 0)
            {
                return;
            }

            if (character.IsIncapacitated || character.Stun > 0f || character.SelectedItem != null || character.IsKeyDown(InputType.Aim))
            {
                return;
            }

            if (GUI.MouseOn != null || XeVanillaDisplayUiBuilder.IsOpen || IsBlockingSwitchToolHeld(character))
            {
                return;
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
                    Vector2 hitCenterWorld = new Vector2(
                        hit.WorldMin.X + hit.WorldSize.X * 0.5f,
                        -(hit.WorldMin.Y + hit.WorldSize.Y * 0.5f));
                    if (Entity.FindEntityByID(hit.MasterPanelId) is Item masterItem &&
                        !masterItem.Removed &&
                        masterItem.GetComponent<XeDisplayPanelComponent>() is { IsMountedFast: true } &&
                        XeDisplayClusterManager.IsMasterPanel(hit.MasterPanelId) &&
                        Vector2.Distance(character.WorldPosition, hitCenterWorld) <= 320f)
                    {
                        _hoveredSwitchMasterId = hit.MasterPanelId;
                        _hoveredSwitchChannel = hit.Channel;

                        double now = Timing.TotalTime;
                        if (PlayerInput.PrimaryMouseButtonClicked() && (now - _lastSwitchClickTime) >= 0.22)
                        {
                            _lastSwitchClickTime = now;
                            SoundPlayer.PlayUISound(GUISoundType.UISwitch);
                            XeCommandBus.RequestToggleDisplaySwitch(hit.MasterPanelId, hit.Channel, null, character);
                        }
                    }
                    return;
                }
            }
        }

        private static readonly HashSet<ushort> AliveMastersScratch = new();
        private static readonly List<ushort> StaleIdsScratch = new();

        public static void DrawPanel(
            SpriteBatch spriteBatch,
            XeDisplayPanelComponent panelComp,
            Item panelItem,
            float itemDepth)
        {
            if (spriteBatch == null || panelComp == null || !panelComp.IsMountedFast)
            {
                return;
            }
            XeRenderLabels.EnsureFresh();

            var cluster = XeDisplayClusterManager.GetClusterForPanel(panelItem.ID);
            if (cluster != null && cluster.MasterEntityId != panelItem.ID)
            {
                return;
            }

            // Refresh SP telemetry lazily once per second — never mutate pools/clusters in SubEditorScreen or teardown.
            if (Authority.IsServerAuthority &&
                XeRuntime.IsActiveGameplayContext() &&
                Screen.Selected != GameMain.SubEditorScreen &&
                (Timing.TotalTime - _lastTelemetryRefreshTime) >= 1.0)
            {
                _lastTelemetryRefreshTime = Timing.TotalTime;
                var allClusters = XeDisplayClusterManager.GetAllClusters();
                AliveMastersScratch.Clear();
                for (int i = 0; i < allClusters.Count; i++)
                {
                    if (Entity.FindEntityByID(allClusters[i].MasterEntityId) is Item m && !m.Removed)
                    {
                        AliveMastersScratch.Add(m.ID);
                        SpTelemetryCache[m.ID] = XeDisplayTelemetryService.BuildSnapshotForMasterPanel(m);
                    }
                }
                if (SpTelemetryCache.Count > AliveMastersScratch.Count)
                {
                    StaleIdsScratch.Clear();
                    foreach (var mid in SpTelemetryCache.Keys)
                    {
                        if (!AliveMastersScratch.Contains(mid)) { StaleIdsScratch.Add(mid); }
                    }
                    for (int i = 0; i < StaleIdsScratch.Count; i++)
                    {
                        SpTelemetryCache.Remove(StaleIdsScratch[i]);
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

            Vector2 drawPos = panelItem.DrawPosition;
            float fallbackHalfW = Math.Max(32f, panelItem.RectWidth > 4 ? panelItem.RectWidth * 0.5f : XeDisplaySnapSolver.DefaultTileSizePx * 0.5f);
            float fallbackHalfH = Math.Max(32f, panelItem.RectHeight > 4 ? panelItem.RectHeight * 0.5f : XeDisplaySnapSolver.DefaultTileSizePx * 0.5f);
            float minX = drawPos.X + (cluster != null ? cluster.MinRelX : -fallbackHalfW);
            float maxX = drawPos.X + (cluster != null ? cluster.MaxRelX : fallbackHalfW);
            float minY = drawPos.Y + (cluster != null ? cluster.MinRelY : -fallbackHalfH);
            float maxY = drawPos.Y + (cluster != null ? cluster.MaxRelY : fallbackHalfH);

            // In Barotrauma SpriteBatch world draw coordinates, Y is negated.
            Vector2 topLeft = new Vector2(minX, -maxY);
            Vector2 totalSize = new Vector2(Math.Max(24f, maxX - minX), Math.Max(24f, maxY - minY));

            float bgDepth = Math.Max(0.01f, itemDepth - 0.01f);
            float fgDepth = Math.Max(0.005f, itemDepth - 0.02f);

            var cfg = panelComp.CachedConfig;
            var snap = GetTelemetry(panelItem.ID);
            bool online = snap?.GridOnline ?? (Authority.IsServerAuthority && (XeDisplayTelemetryService.ResolveGridForPanel(panelItem)?.IsOnline ?? false));
            int tilesWide = cluster?.TilesWide ?? 1;
            int tilesHigh = cluster?.TilesHigh ?? 1;
            int cols = cluster?.LogicalCols ?? 1;
            int rows = cluster?.LogicalRows ?? 1;

            DrawPanelPreview(spriteBatch, panelItem.ID, cfg, snap, online, topLeft, totalSize, tilesWide, tilesHigh, cols, rows, bgDepth, fgDepth, recordSwitchHits: true);
        }

        private static readonly Color TextPrimary = XeUiPalette.WithAlpha(XeUiPalette.TextSecondary, 255);
        private static readonly Color TextMuted = XeUiPalette.WithAlpha(XeUiPalette.TextSubtle, 255);
        private static readonly Color StatusGreen = XeUiPalette.StatusGreenBright;
        private static readonly Color StatusYellow = XeUiPalette.StatusAmber;
        private static readonly Color StatusRed = XeUiPalette.WithAlpha(XeUiPalette.StatusRedBorder, 255);
        private static readonly Color TrackBg = XeUiPalette.WithAlpha(XeUiPalette.PanelScreen, 235);

        public static void DrawPanelPreview(
            SpriteBatch spriteBatch,
            ushort masterId,
            XeDisplayConfig cfg,
            XeDisplayTelemetrySnapshot? snap,
            bool online,
            Vector2 topLeft,
            Vector2 totalSize,
            int tilesWide = 1,
            int tilesHigh = 1,
            int cols = 1,
            int rows = 1,
            float bgDepth = 0.08f,
            float fgDepth = 0.05f,
            bool recordSwitchHits = false)
        {
            if (spriteBatch == null || cfg == null) { return; }
            XeRenderLabels.EnsureFresh();
            GetThemeColors(cfg.Theme, out _, out _, out Color borderClr, out Color accentClr);

            string title = (cfg.DisplayName ?? string.Empty).Trim();
            string sizeBadge = $"{tilesWide}x{tilesHigh}";

            DrawMonitorShell(
                spriteBatch,
                topLeft,
                totalSize,
                title,
                sizeBadge,
                online,
                cfg.Theme,
                bgDepth,
                fgDepth,
                out Vector2 innerPos,
                out Vector2 innerSize,
                isEditor: false,
                tilesWide: tilesWide,
                tilesHigh: tilesHigh,
                showTileSeams: false);

            float cellW = innerSize.X / Math.Max(1, cols);
            float cellH = innerSize.Y / Math.Max(1, rows);

            bool hasActiveWidget = false;
            for (int i = 0; i < cfg.Widgets.Count; i++)
            {
                var w = cfg.Widgets[i];
                if (w != null && !w.Staged && w.Col < cols && w.Row < rows)
                {
                    hasActiveWidget = true;
                    break;
                }
            }

            if (!hasActiveWidget)
            {
                string emptyMsg = online ? "XE [E]" : "OFFLINE";
                DrawFittedText(spriteBatch, emptyMsg, innerPos + new Vector2(2f, 2f), innerSize - new Vector2(4f, 4f), online ? accentClr * 0.80f : StatusRed, fgDepth, maxScale: 0.65f, Alignment.Center);
                return;
            }

            for (int i = 0; i < cfg.Widgets.Count; i++)
            {
                var w = cfg.Widgets[i];
                if (w == null || w.Staged) { continue; }
                if (w.Col >= cols || w.Row >= rows) { continue; }

                int cSpan = Math.Min(w.ColSpan, cols - w.Col);
                int rSpan = Math.Min(w.RowSpan, rows - w.Row);
                Vector2 wPos = innerPos + new Vector2(w.Col * cellW + 1f, w.Row * cellH + 1f);
                Vector2 wSize = new Vector2(Math.Max(6f, cSpan * cellW - 2f), Math.Max(6f, rSpan * cellH - 2f));

                DrawWidget(spriteBatch, masterId, w, wPos, wSize, snap, online, accentClr, borderClr, fgDepth, recordSwitchHits: recordSwitchHits);
            }
        }

        public static void DrawMonitorShell(
            SpriteBatch sb,
            Vector2 topLeft,
            Vector2 totalSize,
            string title,
            string sizeBadge,
            bool online,
            XeDisplayTheme theme,
            float bgDepth,
            float fgDepth,
            out Vector2 innerPos,
            out Vector2 innerSize,
            bool isEditor = false,
            int tilesWide = 1,
            int tilesHigh = 1,
            bool showTileSeams = false)
        {
            GetThemeColors(theme, out Color frameBg, out Color innerBg, out Color borderClr, out Color accentClr);

            bool hasHeader = !string.IsNullOrWhiteSpace(title);
            bool hasSpriteBezel = XeDisplayChrome.TryResolveDisplayPanelSprite(out Texture2D? bezelTex, out Rectangle bezelSrc) && bezelTex != null;
            float pad = isEditor
                ? Math.Clamp(MathF.Min(totalSize.X, totalSize.Y) * 0.045f, 8f, 12f)
                : (hasSpriteBezel ? 7.5f : 2f);
            float headerH = hasHeader
                ? (isEditor ? 22f : Math.Clamp(totalSize.Y * 0.14f, 10f, 13f))
                : 0f;

            innerPos = topLeft + new Vector2(pad, pad + headerH);
            innerSize = new Vector2(Math.Max(10f, totalSize.X - pad * 2f), Math.Max(8f, totalSize.Y - pad * 2f - headerH));

            if (hasSpriteBezel && bezelTex != null)
            {
                // Always render the exact dark-gunmetal mitered frame from XeSprites.png so mounted and unmounted hardware look identical
                XeDisplayChrome.DrawSpriteNineSliceBezel(
                    sb,
                    bezelTex,
                    bezelSrc,
                    topLeft,
                    totalSize,
                    innerBg,
                    Color.White,
                    borderSrcPx: 10,
                    borderDstPx: pad,
                    bgDepth + 0.0012f);
            }
            else
            {
                XeDisplayChrome.DrawMonitorBezel(sb, topLeft, totalSize, frameBg, innerBg, borderClr, pad, bgDepth + 0.0012f);
            }

            // Subtle physical module joint ticks along the outer metal bezel rim for merged WxH panels
            if (tilesWide > 1 || tilesHigh > 1)
            {
                Color notchClr = XeUiPalette.WithAlpha(XeUiPalette.PanelOverlay, 210);
                Color seamClr = XeUiPalette.WithAlpha(XeUiPalette.StatusGreenMuted, 72);
                for (int c = 1; c < tilesWide; c++)
                {
                    float sx = topLeft.X + totalSize.X * (c / (float)tilesWide);
                    XeDisplayChrome.DrawRect(sb, new Vector2(sx - 0.5f, topLeft.Y + 1f), new Vector2(1.5f, MathF.Max(2f, pad - 2f)), notchClr, bgDepth + 0.0004f);
                    XeDisplayChrome.DrawRect(sb, new Vector2(sx - 0.5f, topLeft.Y + totalSize.Y - pad + 1f), new Vector2(1.5f, MathF.Max(2f, pad - 2f)), notchClr, bgDepth + 0.0004f);
                    if (showTileSeams)
                    {
                        DrawDashedLine(sb, new Vector2(sx, innerPos.Y), new Vector2(sx, innerPos.Y + innerSize.Y), seamClr, 5f, 4f, fgDepth + 0.0004f);
                    }
                }
                for (int r = 1; r < tilesHigh; r++)
                {
                    float sy = topLeft.Y + totalSize.Y * (r / (float)tilesHigh);
                    XeDisplayChrome.DrawRect(sb, new Vector2(topLeft.X + 1f, sy - 0.5f), new Vector2(MathF.Max(2f, pad - 2f), 1.5f), notchClr, bgDepth + 0.0004f);
                    XeDisplayChrome.DrawRect(sb, new Vector2(topLeft.X + totalSize.X - pad + 1f, sy - 0.5f), new Vector2(MathF.Max(2f, pad - 2f), 1.5f), notchClr, bgDepth + 0.0004f);
                    if (showTileSeams)
                    {
                        DrawDashedLine(sb, new Vector2(innerPos.X, sy), new Vector2(innerPos.X + innerSize.X, sy), seamClr, 5f, 4f, fgDepth + 0.0004f);
                    }
                }
            }

            Color dotColor = online ? StatusGreen : StatusRed;
            if (!hasHeader)
            {
                // Keep 100% of the inner glass cavity for widgets when DisplayName is blank;
                // draw only a compact status LED dot on the top-left metal bezel corner.
                float cornerDotR = isEditor ? 2.8f : 1.9f;
                Vector2 cornerDotPos = topLeft + new Vector2(MathF.Max(3.5f, pad * 0.52f), MathF.Max(3.5f, pad * 0.52f));
                XeDisplayChrome.DrawIndicatorDot(sb, cornerDotPos, cornerDotR, dotColor, fgDepth);
                return;
            }

            Vector2 hdrPos = topLeft + new Vector2(pad, pad);
            Vector2 hdrSize = new Vector2(innerSize.X, headerH);
            Color hdrBg = Color.Lerp(innerBg, frameBg, 0.48f);
            XeDisplayChrome.DrawHeaderBand(sb, hdrPos, hdrSize.X, hdrSize.Y, hdrBg, borderClr * 0.65f, bgDepth + 0.0003f);

            float dotR = isEditor ? 3.8f : Math.Clamp(headerH * 0.23f, 2.0f, 3.0f);
            float dotPad = isEditor ? 11f : MathF.Max(5f, dotR + 2.5f);
            XeDisplayChrome.DrawIndicatorDot(sb, new Vector2(hdrPos.X + dotPad, hdrPos.Y + hdrSize.Y * 0.5f), dotR, dotColor, fgDepth);

            float rightReserved = isEditor ? 4f : 3f;
            if (isEditor)
            {
                float badgeW = 34f;
                float badgeH = MathF.Max(8f, headerH - 6f);
                Vector2 badgePos = new Vector2(hdrPos.X + hdrSize.X - badgeW - 5f, hdrPos.Y + (hdrSize.Y - badgeH) * 0.5f);
                XeDisplayChrome.DrawFlatBadge(sb, badgePos, new Vector2(badgeW, badgeH), innerBg, borderClr * 0.85f, fgDepth + 0.0002f);
                DrawFittedText(sb, sizeBadge, badgePos, new Vector2(badgeW, badgeH), TextMuted, fgDepth, maxScale: 0.72f, Alignment.Center);
                rightReserved = badgeW + 9f;
            }
            else if (totalSize.X >= 140f)
            {
                float badgeW = 24f;
                Vector2 badgePos = new Vector2(hdrPos.X + hdrSize.X - badgeW - 4f, hdrPos.Y);
                DrawFittedText(sb, sizeBadge, badgePos, new Vector2(badgeW, hdrSize.Y), TextMuted, fgDepth, maxScale: 0.65f, Alignment.CenterRight);
                rightReserved = badgeW + 8f;
            }

            float titleX = hdrPos.X + dotPad + dotR + (isEditor ? 7f : 4f);
            float titleW = MathF.Max(10f, hdrSize.X - (titleX - hdrPos.X) - rightReserved);
            Color titleClr = Color.Lerp(TextPrimary, accentClr, 0.20f);
            DrawFittedText(sb, title, new Vector2(titleX, hdrPos.Y), new Vector2(titleW, hdrSize.Y - 1f), titleClr, fgDepth, maxScale: isEditor ? 0.88f : 0.76f);
        }

        private static void DrawDashedLine(SpriteBatch sb, Vector2 start, Vector2 end, Color clr, float dashLen, float gapLen, float depth)
        {
            Vector2 delta = end - start;
            float len = delta.Length();
            if (len < 2f) { return; }
            Vector2 dir = delta / len;
            float step = MathF.Max(2f, dashLen + gapLen);
            for (float d = 0f; d < len; d += step)
            {
                float segEnd = MathF.Min(len, d + dashLen);
                GUI.DrawLine(sb, start + dir * d, start + dir * segEnd, clr, depth: depth, width: 1f);
            }
        }

        public static void DrawWidgetPreview(
            SpriteBatch sb,
            ushort masterId,
            XeDisplayWidgetConfig w,
            Vector2 pos,
            Vector2 size,
            XeDisplayTelemetrySnapshot? snap,
            bool online,
            XeDisplayTheme theme,
            float depth = 0.05f)
        {
            XeRenderLabels.EnsureFresh();
            GetThemeColors(theme, out _, out _, out Color borderClr, out Color accentClr);
            float uiScale = Math.Clamp(MathF.Min(size.X / 72f, size.Y / 56f), 1.0f, 1.85f);
            DrawWidget(sb, masterId, w, pos, size, snap, online, accentClr, borderClr, depth, uiScale);
        }

        private static void DrawItemIcon(SpriteBatch sb, string targetItemId, Vector2 center, float maxIconSize, bool online, float depth)
        {
            if (maxIconSize <= 2f || string.IsNullOrWhiteSpace(targetItemId)) { return; }
            if (ItemPrefab.Prefabs == null ||
                !ItemPrefab.Prefabs.TryGet(new Identifier(targetItemId.Trim()), out ItemPrefab? prefab) ||
                prefab == null)
            {
                return;
            }

            Sprite? icon = prefab.InventoryIcon ?? prefab.Sprite;
            if (!XenoEnergistics.UI.XeRuleIconHelper.IsSpriteDrawable(icon)) { return; }

            float scale = MathF.Min(maxIconSize / icon!.size.X, maxIconSize / icon.size.Y);
            Color iconClr = ReferenceEquals(icon, prefab.InventoryIcon) ? prefab.InventoryIconColor : prefab.SpriteColor;
            if (!online) { iconClr *= 0.60f; }
            icon.Draw(sb, center, iconClr, icon.Origin, rotate: 0f, scale: scale, depth: depth);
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
            float depth,
            float uiScale = 1.0f,
            bool recordSwitchHits = false)
        {
            Color cellBg = Color.Lerp(XeUiPalette.ChartBg, borderClr, 0.05f);
            XeDisplayChrome.DrawCellPanel(sb, pos, size, cellBg, borderClr * 0.55f, depth + 0.002f);

            bool isExpanded = size.X >= 140f && size.Y >= 120f;
            bool isWideCompact = !isExpanded && size.X >= 115f && (size.X / MathF.Max(1f, size.Y)) >= 1.55f;
            float pX = isExpanded ? 6f : 3f;
            float pY = isExpanded ? 5f : 2f;

            Vector2 innerPos = pos + new Vector2(pX, pY);
            Vector2 innerSize = new Vector2(MathF.Max(4f, size.X - pX * 2f), MathF.Max(4f, size.Y - pY * 2f));
            Color subHdrBg = Color.Lerp(cellBg, borderClr, 0.14f);

            switch (w.Type)
            {
                case XeDisplayWidgetType.ItemStock:
                {
                    int count = ResolveItemCount(snap, w.TargetItemId, w.OnlyCountUsable);
                    string itemName = ResolveItemDisplayName(w.TargetItemId);
                    bool hasSignal = w.SignalOutputChannel > 0;
                    string sigOut = hasSignal && online
                        ? XeDisplayPanelComponent.EvaluateStockSignal(count, w.Threshold, w.SignalOutputMode)
                        : "0";
                    bool sigTriggered = hasSignal && online && w.SignalOutputMode != XeEmitterOutputMode.ExactCount && sigOut == "1";

                    Color valClr;
                    if (!online || count <= 0)
                    {
                        valClr = StatusRed;
                    }
                    else if (hasSignal && w.SignalOutputMode == XeEmitterOutputMode.BelowThreshold)
                    {
                        valClr = sigTriggered ? StatusYellow : StatusGreen;
                    }
                    else if (!hasSignal && w.Threshold > 0 && count <= w.Threshold)
                    {
                        valClr = StatusYellow;
                    }
                    else
                    {
                        valClr = StatusGreen;
                    }

                    string valText = online ? count.ToString() : "OFF";
                    Color sigClr = w.SignalOutputChannel == 1 ? StatusYellow : accentClr;
                    string ruleOp = w.SignalOutputMode switch
                    {
                        XeEmitterOutputMode.AboveOrEqual => $">={w.Threshold}",
                        XeEmitterOutputMode.ExactCount => $"#{w.Threshold}",
                        _ => $"<{w.Threshold}"
                    };

                    if (isWideCompact)
                    {
                        float wellSz = MathF.Min(innerSize.Y - 2f, innerSize.X * 0.30f);
                        Vector2 wellPos = new Vector2(innerPos.X, innerPos.Y + (innerSize.Y - wellSz) * 0.5f);
                        DrawItemIcon(sb, w.TargetItemId, wellPos + new Vector2(wellSz * 0.5f), wellSz * 0.86f, online, depth + 0.0004f);

                        float numW = MathF.Min(innerSize.X * 0.32f, 60f);
                        Vector2 numPos = new Vector2(innerPos.X + innerSize.X - numW, innerPos.Y);
                        DrawFittedText(sb, valText, numPos, new Vector2(numW, innerSize.Y), valClr, depth, maxScale: 1.45f, Alignment.CenterRight, preferLargeFont: innerSize.Y >= 36f, crispShadow: true);

                        float midX = innerPos.X + wellSz + 6f;
                        float midW = MathF.Max(16f, innerSize.X - wellSz - numW - 12f);
                        if (hasSignal)
                        {
                            float topH = innerSize.Y * 0.54f;
                            DrawFittedText(sb, itemName, new Vector2(midX, innerPos.Y), new Vector2(midW, topH), TextPrimary, depth, maxScale: 0.90f);
                            DrawFittedText(sb, $"S{w.SignalOutputChannel} {ruleOp} ({sigOut})", new Vector2(midX, innerPos.Y + topH), new Vector2(midW, innerSize.Y - topH), sigTriggered ? sigClr : TextMuted, depth, maxScale: 0.78f);
                        }
                        else
                        {
                            DrawFittedText(sb, itemName, new Vector2(midX, innerPos.Y), new Vector2(midW, innerSize.Y), TextPrimary, depth, maxScale: 0.95f);
                        }
                    }
                    else if (isExpanded)
                    {
                        float topH = Math.Clamp(innerSize.Y * 0.105f, 20f, 26f);
                        XeDisplayChrome.DrawHeaderBand(sb, innerPos, innerSize.X, topH, subHdrBg, borderClr * 0.50f, depth + 0.0012f);

                        string warnLbl = XeRenderLabels.Warn;
                        float rightHdrW = hasSignal
                            ? Math.Clamp(innerSize.X * 0.26f, 44f, 66f)
                            : (w.Threshold > 0 ? Math.Clamp(innerSize.X * 0.34f, 44f, 80f) : 0f);
                        DrawFittedText(sb, itemName, new Vector2(innerPos.X + 4f, innerPos.Y), new Vector2(MathF.Max(12f, innerSize.X - rightHdrW - 10f), topH - 1f), TextPrimary, depth, maxScale: 0.86f);

                        if (hasSignal)
                        {
                            float bH = MathF.Max(12f, topH - 6f);
                            Vector2 bPos = new Vector2(innerPos.X + innerSize.X - rightHdrW - 2f, innerPos.Y + (topH - 1f - bH) * 0.5f);
                            XeDisplayChrome.DrawFlatBadge(sb, bPos, new Vector2(rightHdrW, bH), sigTriggered ? sigClr * 0.28f : sigClr * 0.12f, sigTriggered ? sigClr : sigClr * 0.65f, depth + 0.0005f);
                            DrawFittedText(sb, $"S{w.SignalOutputChannel} {ruleOp}", bPos, new Vector2(rightHdrW, bH), sigClr, depth, maxScale: 0.70f, Alignment.Center);
                        }
                        else if (w.Threshold > 0)
                        {
                            DrawFittedText(sb, $"{warnLbl} <= {w.Threshold}", new Vector2(innerPos.X + innerSize.X - rightHdrW - 4f, innerPos.Y), new Vector2(rightHdrW, topH - 1f), TextMuted, depth, maxScale: 0.72f, Alignment.CenterRight);
                        }

                        float heroTop = innerPos.Y + topH + 8f;
                        float heroH = MathF.Max(44f, innerSize.Y - topH - 14f);

                        float wellSz = Math.Clamp(MathF.Min(heroH * 0.44f, innerSize.X * 0.38f), 42f, 92f);
                        float wellX = innerPos.X + (innerSize.X - wellSz) * 0.5f;
                        float wellY = heroTop + heroH * 0.04f;
                        DrawItemIcon(sb, w.TargetItemId, new Vector2(wellX + wellSz * 0.5f, wellY + wellSz * 0.5f), wellSz * 0.84f, online, depth + 0.0004f);

                        float numY = wellY + wellSz + MathF.Max(6f, heroH * 0.04f);
                        float numH = MathF.Max(28f, heroH * 0.34f);
                        float numMaxScale = Math.Clamp(numH / 26f, 1.0f, 2.3f);
                        DrawFittedText(sb, valText, new Vector2(innerPos.X, numY), new Vector2(innerSize.X, numH), valClr, depth, maxScale: numMaxScale, Alignment.Center, preferLargeFont: true, crispShadow: true);

                        float subY = numY + numH + 4f;
                        float subH = MathF.Min(20f, MathF.Max(12f, (heroTop + heroH) - subY));
                        if (subH >= 10f)
                        {
                            string scopeLbl = w.OnlyCountUsable
                                ? XeRenderLabels.UsableOnly
                                : XeRenderLabels.AllItems;
                            string subLine;
                            Color subClr;
                            if (hasSignal)
                            {
                                subLine = innerSize.X >= 175f
                                    ? $"S{w.SignalOutputChannel} {ruleOp} -> {sigOut} | {scopeLbl}"
                                    : $"S{w.SignalOutputChannel} {ruleOp} -> {sigOut}";
                                subClr = sigTriggered ? sigClr : TextMuted;
                            }
                            else if (w.Threshold > 0)
                            {
                                subLine = innerSize.X >= 175f
                                    ? $"{warnLbl} <= {w.Threshold} | {scopeLbl}"
                                    : $"{warnLbl} <= {w.Threshold}";
                                subClr = TextMuted;
                            }
                            else
                            {
                                subLine = scopeLbl;
                                subClr = TextMuted;
                            }
                            DrawFittedText(sb, subLine, new Vector2(innerPos.X, subY), new Vector2(innerSize.X, subH), subClr, depth, maxScale: 0.72f, Alignment.Center);
                        }
                    }
                    else
                    {
                        float topH = Math.Clamp(innerSize.Y * 0.25f, 11f, 15f);
                        float sigW = hasSignal ? MathF.Min(20f, innerSize.X * 0.28f) : 0f;
                        DrawFittedText(sb, itemName, new Vector2(innerPos.X + 1f, innerPos.Y), new Vector2(MathF.Max(8f, innerSize.X - sigW - 2f), topH - 1f), TextPrimary, depth, maxScale: 0.85f);
                        if (hasSignal)
                        {
                            DrawFittedText(sb, $"S{w.SignalOutputChannel}", new Vector2(innerPos.X + innerSize.X - sigW, innerPos.Y), new Vector2(sigW, topH - 1f), sigTriggered ? sigClr : sigClr * 0.80f, depth, maxScale: 0.72f, Alignment.CenterRight);
                        }
                        XeDisplayChrome.DrawRect(sb, new Vector2(innerPos.X, innerPos.Y + topH - 1f), new Vector2(innerSize.X, 1f), borderClr * 0.35f, depth + 0.001f);

                        float bodyY = innerPos.Y + topH + 2f;
                        float bodyH = MathF.Max(16f, innerSize.Y - topH - 3f);
                        float leftW = innerSize.X * 0.46f;
                        float maxIcon = MathF.Min(bodyH * 0.88f, leftW);
                        DrawItemIcon(sb, w.TargetItemId, new Vector2(innerPos.X + leftW * 0.5f, bodyY + bodyH * 0.5f), maxIcon, online, depth + 0.0004f);

                        float rightX = innerPos.X + leftW + 2f;
                        float rightW = MathF.Max(8f, innerSize.X - leftW - 2f);
                        DrawFittedText(sb, valText, new Vector2(rightX, bodyY), new Vector2(rightW, bodyH), valClr, depth, maxScale: 1.38f, Alignment.CenterRight, preferLargeFont: bodyH >= 28f, crispShadow: true);
                    }
                    break;
                }
                case XeDisplayWidgetType.ProgressBar:
                {
                    ResolveProgressValues(w, snap, out string label, out int cur, out int max);
                    float ratio = max > 0 ? Math.Clamp((float)cur / max, 0f, 1f) : 0f;
                    Color fillClr = ratio < 0.25f ? StatusRed : (ratio < 0.6f ? StatusYellow : StatusGreen);

                    float hdrH = isExpanded ? Math.Clamp(innerSize.Y * 0.12f, 20f, 26f) : MathF.Min(innerSize.Y * 0.42f, 16f);
                    XeDisplayChrome.DrawHeaderBand(sb, innerPos, innerSize.X, hdrH, subHdrBg, borderClr * 0.50f, depth + 0.0012f);

                    bool showSig = w.SignalOutputChannel > 0 && w.ProgressMode == XeProgressMode.ItemTarget;
                    float sigW = showSig ? MathF.Min(innerSize.X * 0.22f, isExpanded ? 34f : 22f) : 0f;
                    float valW = MathF.Min(innerSize.X * 0.36f, isExpanded ? 84f : 50f);
                    DrawFittedText(sb, label, innerPos + new Vector2(4f, 0f), new Vector2(MathF.Max(8f, innerSize.X - sigW - valW - 10f), hdrH - 1f), TextPrimary, depth, maxScale: isExpanded ? 0.84f : 0.78f);
                    DrawFittedText(sb, $"{cur}/{max}", new Vector2(innerPos.X + innerSize.X - sigW - valW - (sigW > 0f ? 4f : 2f), innerPos.Y), new Vector2(valW, hdrH - 1f), fillClr, depth, maxScale: isExpanded ? 0.84f : 0.78f, Alignment.CenterRight);
                    if (showSig)
                    {
                        Color sigClr = w.SignalOutputChannel == 1 ? StatusYellow : accentClr;
                        float sigH = MathF.Max(8f, hdrH - (isExpanded ? 6f : 3f));
                        Vector2 sigPos = innerPos + new Vector2(innerSize.X - sigW - 1f, (hdrH - 1f - sigH) * 0.5f);
                        XeDisplayChrome.DrawFlatBadge(sb, sigPos, new Vector2(sigW, sigH), sigClr * 0.14f, sigClr * 0.70f, depth + 0.0005f);
                        DrawFittedText(sb, $"S{w.SignalOutputChannel}", sigPos, new Vector2(sigW, sigH), sigClr, depth, maxScale: isExpanded ? 0.70f : 0.65f, Alignment.Center);
                    }

                    float bodyH = MathF.Max(6f, innerSize.Y - hdrH - 4f);
                    float barH = isExpanded ? Math.Clamp(bodyH * 0.34f, 16f, 24f) : Math.Clamp(bodyH * 0.56f, 13f, 20f);
                    Vector2 barPos = new Vector2(innerPos.X + 2f, innerPos.Y + hdrH + 4f + (bodyH - barH) * 0.5f);
                    float barW = MathF.Max(8f, innerSize.X - 4f);
                    XeDisplayChrome.DrawVanillaBar(sb, barPos, new Vector2(barW, barH), ratio, fillClr, TrackBg, borderClr, depth);
                    DrawFittedText(sb, $"{ratio * 100f:0}%", barPos, new Vector2(barW, barH), Color.White, depth - 0.0005f, maxScale: isExpanded ? 0.78f : 0.72f, Alignment.Center, crispShadow: true);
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

                    float hdrH = isExpanded ? Math.Clamp(innerSize.Y * 0.12f, 20f, 26f) : Math.Clamp(innerSize.Y * 0.26f, 11f, 16f);
                    XeDisplayChrome.DrawHeaderBand(sb, innerPos, innerSize.X, hdrH, subHdrBg, borderClr * 0.50f, depth + 0.0012f);

                    float statW = MathF.Min(innerSize.X * 0.36f, isExpanded ? 78f : 44f);
                    DrawFittedText(sb, itemName, innerPos + new Vector2(4f, 0f), new Vector2(MathF.Max(8f, innerSize.X - statW - 8f), hdrH - 1f), TextPrimary, depth, maxScale: isExpanded ? 0.84f : 0.76f);
                    DrawFittedText(sb, stat, innerPos + new Vector2(innerSize.X - statW - 2f, 0f), new Vector2(statW, hdrH - 1f), accentClr, depth, maxScale: isExpanded ? 0.84f : 0.76f, Alignment.CenterRight);

                    Vector2 plotPos = innerPos + new Vector2(0f, hdrH + 3f);
                    Vector2 plotSize = new Vector2(innerSize.X, Math.Max(4f, innerSize.Y - hdrH - 3f));
                    XeDisplayChrome.DrawVanillaChart(sb, plotPos, plotSize, itemTel?.History, accentClr, borderClr, depth);
                    break;
                }
                case XeDisplayWidgetType.MachineStatus:
                {
                    var m = FindMachineSummary(snap, w.TargetMachineId);
                    Color stClr = m == null ? TextMuted : (m.IsHealthy ? StatusGreen : StatusYellow);
                    string title = m?.Name ?? XeRenderLabels.AutoReactor;
                    string detail = m?.Detail ?? (online ? "..." : "OFF");

                    float hdrH = isExpanded ? Math.Clamp(innerSize.Y * 0.12f, 20f, 26f) : MathF.Min(innerSize.Y * 0.42f, 18f);
                    XeDisplayChrome.DrawHeaderBand(sb, innerPos, innerSize.X, hdrH, subHdrBg, borderClr * 0.50f, depth + 0.0012f);
                    float dotR = isExpanded ? 3.5f : 2.3f;
                    XeDisplayChrome.DrawIndicatorDot(sb, new Vector2(innerPos.X + 7f, innerPos.Y + (hdrH - 1f) * 0.5f), dotR, stClr, depth + 0.0005f);
                    DrawFittedText(sb, title, innerPos + new Vector2(14f, 0f), new Vector2(MathF.Max(8f, innerSize.X - 16f), hdrH - 1f), TextPrimary, depth, maxScale: isExpanded ? 0.84f : 0.76f);
                    DrawFittedText(sb, detail, innerPos + new Vector2(4f, hdrH + 2f), new Vector2(MathF.Max(8f, innerSize.X - 8f), MathF.Max(6f, innerSize.Y - hdrH - 2f)), stClr, depth, maxScale: isExpanded ? 0.86f : 0.78f);
                    break;
                }
                case XeDisplayWidgetType.FaultList:
                {
                    var faults = snap?.Faults;
                    bool hasFaults = faults != null && faults.Count > 0;
                    bool hasCritical = false;
                    float minCond = 100f;
                    if (hasFaults)
                    {
                        for (int i = 0; i < faults!.Count; i++)
                        {
                            if (faults[i].IsCritical) { hasCritical = true; }
                            if (faults[i].ConditionPct < minCond) { minCond = faults[i].ConditionPct; }
                        }
                    }

                    Color hdrAccent = !hasFaults ? StatusGreen : (hasCritical ? StatusRed : StatusYellow);

                    if (isExpanded)
                    {
                        float hdrH = Math.Clamp(innerSize.Y * 0.105f, 20f, 26f);
                        XeDisplayChrome.DrawHeaderBand(sb, innerPos, innerSize.X, hdrH, subHdrBg, borderClr * 0.50f, depth + 0.0012f);
                        string hdrTitle = XeRenderLabels.FaultsTitle;
                        float countW = 42f;
                        DrawFittedText(sb, hdrTitle, innerPos + new Vector2(4f, 0f), new Vector2(MathF.Max(12f, innerSize.X - countW - 8f), hdrH - 1f), TextPrimary, depth, maxScale: 0.86f);
                        string countStr = hasFaults ? faults!.Count.ToString("D2") : "OK";
                        DrawFittedText(sb, countStr, new Vector2(innerPos.X + innerSize.X - countW - 3f, innerPos.Y), new Vector2(countW, hdrH - 1f), hdrAccent, depth, maxScale: 0.86f, Alignment.CenterRight);

                        Vector2 listPos = innerPos + new Vector2(0f, hdrH + 4f);
                        Vector2 listSize = new Vector2(innerSize.X, MathF.Max(8f, innerSize.Y - hdrH - 4f));

                        if (!hasFaults)
                        {
                            XeDisplayChrome.DrawIndicatorDot(sb, listPos + new Vector2(listSize.X * 0.5f, listSize.Y * 0.36f), 6f, StatusGreen, depth + 0.0005f);
                            DrawFittedText(sb, XeRenderLabels.FaultsOk, new Vector2(listPos.X + 8f, listPos.Y + listSize.Y * 0.52f), new Vector2(MathF.Max(12f, listSize.X - 16f), 24f), StatusGreen, depth, maxScale: 0.84f, Alignment.Center);
                        }
                        else
                        {
                            float summaryH = listSize.Y >= 64f ? 22f : 0f;
                            float rowsAvailH = MathF.Max(10f, listSize.Y - (summaryH > 0f ? summaryH + 6f : 0f));
                            int maxRows = Math.Clamp((int)MathF.Floor(rowsAvailH / 32f), 1, 5);
                            int showCount = Math.Min(maxRows, faults!.Count);
                            float gap = MathF.Min(3f, rowsAvailH * 0.02f);
                            float rowH = MathF.Min(48f, (rowsAvailH - gap * Math.Max(0, showCount - 1)) / showCount);

                            for (int i = 0; i < showCount; i++)
                            {
                                var f = faults[i];
                                Color fClr = f.IsCritical ? StatusRed : StatusYellow;
                                Vector2 rPos = listPos + new Vector2(0f, i * (rowH + gap));
                                Vector2 rSize = new Vector2(listSize.X, MathF.Max(12f, rowH));

                                if ((i & 1) == 0)
                                {
                                    XeDisplayChrome.DrawRect(sb, rPos, rSize, XeUiPalette.WithAlpha(XeUiPalette.ScrimSubtle, 95), depth + 0.001f);
                                }
                                XeDisplayChrome.DrawRect(sb, new Vector2(rPos.X, rPos.Y + rSize.Y - 1f), new Vector2(rSize.X, 1f), borderClr * 0.22f, depth + 0.0008f);

                                float condBarH = 6.5f;
                                float topRowH = MathF.Max(10f, rSize.Y - condBarH - 6f);
                                float pctW = MathF.Min(rSize.X * 0.28f, 44f);
                                string rowTitle = !string.IsNullOrWhiteSpace(f.RoomName) && innerSize.X >= 185f
                                    ? $"{f.Name} ({f.RoomName})"
                                    : f.Name;

                                XeDisplayChrome.DrawIndicatorDot(sb, new Vector2(rPos.X + 7f, rPos.Y + 1f + topRowH * 0.5f), 3.0f, fClr, depth + 0.0005f);
                                DrawFittedText(sb, rowTitle, new Vector2(rPos.X + 15f, rPos.Y + 1f), new Vector2(MathF.Max(8f, rSize.X - pctW - 18f), topRowH), TextPrimary, depth, maxScale: 0.80f);
                                DrawFittedText(sb, $"{f.ConditionPct:0}%", new Vector2(rPos.X + rSize.X - pctW - 3f, rPos.Y + 1f), new Vector2(pctW, topRowH), fClr, depth, maxScale: 0.82f, Alignment.CenterRight);

                                Vector2 cBarPos = new Vector2(rPos.X + 4f, rPos.Y + rSize.Y - condBarH - 3f);
                                XeDisplayChrome.DrawVanillaBar(sb, cBarPos, new Vector2(MathF.Max(8f, rSize.X - 8f), condBarH), f.ConditionPct / 100f, fClr, TrackBg, borderClr * 0.65f, depth);
                            }

                            if (summaryH > 0f)
                            {
                                Vector2 sumPos = new Vector2(listPos.X, listPos.Y + listSize.Y - summaryH);
                                Vector2 sumSize = new Vector2(listSize.X, summaryH);
                                XeDisplayChrome.DrawRect(sb, sumPos, new Vector2(sumSize.X, 1f), borderClr * 0.45f, depth + 0.0005f);

                                const float lblW = 30f;
                                const float pctW = 38f;
                                string minLbl = XeRenderLabels.FaultsMin;
                                DrawFittedText(sb, minLbl, sumPos + new Vector2(4f, 2f), new Vector2(lblW, sumSize.Y - 2f), TextMuted, depth, maxScale: 0.74f, Alignment.CenterLeft);
                                float meterX = sumPos.X + lblW + 6f;
                                float meterW = MathF.Max(16f, sumSize.X - lblW - pctW - 14f);
                                XeDisplayChrome.DrawVanillaBar(sb, new Vector2(meterX, sumPos.Y + 2f + (sumSize.Y - 11f) * 0.5f), new Vector2(meterW, 9f), minCond / 100f, hdrAccent, TrackBg, borderClr, depth);
                                DrawFittedText(sb, $"{minCond:0}%", new Vector2(sumPos.X + sumSize.X - pctW - 3f, sumPos.Y + 2f), new Vector2(pctW, sumSize.Y - 2f), hdrAccent, depth, maxScale: 0.76f, Alignment.CenterRight);
                            }
                        }
                    }
                    else
                    {
                        if (!hasFaults)
                        {
                            DrawFittedText(sb, "OK", innerPos, innerSize, StatusGreen, depth, maxScale: 0.90f, Alignment.Center);
                        }
                        else if (innerSize.X < 105f)
                        {
                            // Narrow 1x1 compact panel: show crisp count badge + worst condition bar instead of crushed names
                            float splitY = innerSize.Y * 0.56f;
                            string countStr = faults!.Count.ToString("D2");
                            DrawFittedText(sb, countStr, innerPos, new Vector2(innerSize.X, splitY), hdrAccent, depth, maxScale: 1.35f, Alignment.Center);

                            float barH = Math.Clamp(innerSize.Y * 0.14f, 5f, 7f);
                            float labelH = MathF.Max(10f, innerSize.Y - splitY - barH - 4f);
                            DrawFittedText(sb, $"{minCond:0}%", new Vector2(innerPos.X, innerPos.Y + splitY), new Vector2(innerSize.X, labelH), hdrAccent, depth, maxScale: 0.78f, Alignment.Center);
                            XeDisplayChrome.DrawVanillaBar(sb, new Vector2(innerPos.X + 4f, innerPos.Y + innerSize.Y - barH - 2f), new Vector2(MathF.Max(8f, innerSize.X - 8f), barH), minCond / 100f, hdrAccent, TrackBg, borderClr * 0.7f, depth);
                        }
                        else
                        {
                            int maxRows = Math.Clamp((int)MathF.Floor(innerSize.Y / 20f), 1, 3);
                            int showCount = Math.Min(maxRows, faults!.Count);
                            float rowH = innerSize.Y / showCount;

                            for (int i = 0; i < showCount; i++)
                            {
                                var f = faults[i];
                                Color fClr = f.IsCritical ? StatusRed : StatusYellow;
                                Vector2 rPos = innerPos + new Vector2(0f, i * rowH);
                                Vector2 rSize = new Vector2(innerSize.X, rowH);

                                if ((i & 1) == 0)
                                {
                                    XeDisplayChrome.DrawRect(sb, rPos, rSize, XeUiPalette.WithAlpha(XeUiPalette.ScrimSubtle, 90), depth + 0.001f);
                                }
                                if (i > 0)
                                {
                                    XeDisplayChrome.DrawRect(sb, rPos, new Vector2(rSize.X, 1f), borderClr * 0.22f, depth + 0.0008f);
                                }

                                float pctW = MathF.Min(rSize.X * 0.34f, 32f * uiScale);
                                XeDisplayChrome.DrawIndicatorDot(sb, new Vector2(rPos.X + 4f, rPos.Y + rSize.Y * 0.5f), 2.2f, fClr, depth + 0.0005f);
                                DrawFittedText(sb, f.Name, new Vector2(rPos.X + 9f, rPos.Y), new Vector2(MathF.Max(8f, rSize.X - pctW - 11f), rSize.Y), TextPrimary, depth, maxScale: 0.80f);
                                DrawFittedText(sb, $"{f.ConditionPct:0}%", new Vector2(rPos.X + rSize.X - pctW, rPos.Y), new Vector2(pctW - 1f, rSize.Y), fClr, depth, maxScale: 0.85f, Alignment.CenterRight);
                            }
                        }
                    }
                    break;
                }
                case XeDisplayWidgetType.RemoteSwitch:
                {
                    int ch = w.SwitchChannel == 2 ? 2 : 1;
                    bool isHovered = recordSwitchHits && _hoveredSwitchMasterId == masterId && _hoveredSwitchChannel == ch;
                    bool on = w.SwitchState;
                    string lbl = string.IsNullOrWhiteSpace(w.Text) ? $"SIG {ch}" : w.Text;
                    Color stateClr = on ? StatusGreen : TextMuted;
                    float hdrH = isExpanded ? Math.Clamp(innerSize.Y * 0.12f, 20f, 26f) : MathF.Min(innerSize.Y * 0.42f, 17f);
                    XeDisplayChrome.DrawHeaderBand(sb, innerPos, innerSize.X, hdrH, subHdrBg, borderClr * 0.50f, depth + 0.0012f);
                    XeDisplayChrome.DrawIndicatorDot(sb, new Vector2(innerPos.X + 7f, innerPos.Y + (hdrH - 1f) * 0.5f), isExpanded ? 3.5f : 2.3f, stateClr, depth + 0.0005f);
                    DrawFittedText(sb, lbl, innerPos + new Vector2(14f, 0f), new Vector2(MathF.Max(8f, innerSize.X - 16f), hdrH - 1f), TextPrimary, depth, maxScale: isExpanded ? 0.84f : 0.78f, Alignment.Center);

                    float btnH = Math.Clamp(innerSize.Y - hdrH - 6f, 12f, 28f);
                    Vector2 btnPos = new Vector2(innerPos.X + innerSize.X * 0.16f, innerPos.Y + hdrH + (innerSize.Y - hdrH - btnH) * 0.5f);
                    Vector2 btnSize = new Vector2(innerSize.X * 0.68f, btnH);
                    Color btnFill = on
                        ? (isHovered ? stateClr * 0.28f : stateClr * 0.16f)
                        : (isHovered ? Color.Lerp(TrackBg, accentClr, 0.22f) : TrackBg);
                    Color btnBorder = isHovered
                        ? Color.Lerp(on ? stateClr : borderClr, accentClr, 0.65f)
                        : (on ? stateClr * 0.85f : borderClr * 0.70f);
                    Color btnText = isHovered ? Color.White : (on ? StatusGreen : TextPrimary);
                    XeDisplayChrome.DrawFlatBadge(sb, btnPos, btnSize, btnFill, btnBorder, depth + 0.0005f);
                    DrawFittedText(sb, on ? "ON" : "OFF", btnPos, btnSize, btnText, depth, maxScale: isExpanded ? 0.90f : 0.78f, Alignment.Center);
                    if (recordSwitchHits)
                    {
                        ActiveSwitchHits.Add(new SwitchHitBox(masterId, ch, pos, size));
                    }
                    break;
                }
                case XeDisplayWidgetType.TextLabel:
                {
                    Color txtClr = GetPresetColor(w.ColorPreset, accentClr);
                    float maxScale = (w.TextSize switch { 0 => 0.68f, 2 => 1.15f, _ => 0.88f }) * uiScale;
                    string txt = string.IsNullOrWhiteSpace(w.Text) ? "TEXT" : w.Text;
                    DrawFittedText(sb, txt, innerPos, innerSize, txtClr, depth, maxScale: maxScale, Alignment.Center, crispShadow: true);
                    break;
                }
                case XeDisplayWidgetType.NetworkPerf:
                {
                    double us = snap?.AvgTickMicros ?? (Authority.IsServerAuthority ? (XeServices.Network?.AverageTickMicros ?? 0.0) : 0.0);
                    int bwUsed = snap?.BandwidthUsed ?? 0;
                    int bwMax = snap?.BandwidthMax ?? 0;
                    int jobs = snap?.ActiveCraftJobs ?? 0;

                    float hdrH = isExpanded ? Math.Clamp(innerSize.Y * 0.12f, 20f, 26f) : MathF.Min(innerSize.Y * 0.42f, 17f);
                    XeDisplayChrome.DrawHeaderBand(sb, innerPos, innerSize.X, hdrH, subHdrBg, borderClr * 0.50f, depth + 0.0012f);
                    DrawFittedText(sb, $"BW {bwUsed}/{bwMax}  J:{jobs}", innerPos + new Vector2(4f, 0f), new Vector2(MathF.Max(8f, innerSize.X - 8f), hdrH - 1f), TextPrimary, depth, maxScale: isExpanded ? 0.82f : 0.76f);
                    float bwRatio = bwMax > 0 ? (float)bwUsed / bwMax : 0f;
                    float barH = isExpanded ? 10f : 6f;
                    float botH = MathF.Max(6f, innerSize.Y - hdrH - barH - 6f);
                    DrawFittedText(sb, $"CPU {us:0.0} us", innerPos + new Vector2(4f, hdrH + 2f), new Vector2(MathF.Max(8f, innerSize.X - 8f), botH), accentClr, depth, maxScale: isExpanded ? 0.84f : 0.76f);
                    XeDisplayChrome.DrawVanillaBar(sb, new Vector2(innerPos.X, innerPos.Y + innerSize.Y - barH), new Vector2(innerSize.X, barH), bwRatio, accentClr, TrackBg, borderClr, depth);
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
                        0 => XeRenderLabels.PowerModeXe,
                        2 => XeRenderLabels.PowerModeFull,
                        _ => XeRenderLabels.PowerModePeak
                    };
                    string profileBadge = wpShed
                        ? XeRenderLabels.SheddingPipe
                        : wpProfile switch
                        {
                            1 => XeRenderLabels.ProfileSilentPipe,
                            2 => XeRenderLabels.ProfileCombatPipe,
                            3 => XeRenderLabels.ProfileEcoPipe,
                            _ => string.Empty
                        };
                    string ePrefix = XeRenderLabels.EnergyLabel;
                    bool atReserve = reserveRatio > 0.005f && ratio <= reserveRatio;
                    Color barClr = wpShed || ratio <= 0.005f
                        ? StatusRed
                        : (atReserve ? StatusYellow : StatusGreen);
                    float flowBand = XenoEnergistics.Power.XePowerTelemetry.FlowIdleDeadbandWatts;
                    string flowKw = Math.Abs(flowW) < flowBand
                        ? "0kW"
                        : (flowW > 0f ? $"+{flowW:0}kW" : $"{flowW:0}kW");
                    string etaTxt = XenoEnergistics.Power.XeEnergyPoolService.FormatEtaLabel(etaSec);
                    Color flowClr = wpShed
                        ? StatusRed
                        : (flowW >= flowBand ? StatusGreen : (flowW <= -flowBand ? StatusYellow : accentClr));

                    float hdrH = isExpanded ? Math.Clamp(innerSize.Y * 0.12f, 20f, 26f) : Math.Clamp(innerSize.Y * 0.28f, 11f, 16f);
                    XeDisplayChrome.DrawHeaderBand(sb, innerPos, innerSize.X, hdrH, subHdrBg, borderClr * 0.50f, depth + 0.0012f);

                    string hdrLeft = snap == null
                        ? XeRenderLabels.Offline
                        : (cells > 0
                            ? $"{ePrefix} {ratio * 100f:0}%"
                            : XeRenderLabels.EnergyEmpty);
                    string hdrRight = $"{modeTag}{profileBadge}";
                    float rightW = MathF.Min(innerSize.X * 0.48f, isExpanded ? 110f : 68f);
                    DrawFittedText(sb, hdrLeft, innerPos + new Vector2(4f, 0f), new Vector2(MathF.Max(10f, innerSize.X - rightW - 8f), hdrH - 1f), wpShed ? StatusRed : TextPrimary, depth, maxScale: isExpanded ? 0.84f : 0.76f);
                    if (cells > 0)
                    {
                        DrawFittedText(sb, hdrRight, new Vector2(innerPos.X + innerSize.X - rightW - 2f, innerPos.Y), new Vector2(rightW, hdrH - 1f), wpShed ? StatusRed : TextMuted, depth, maxScale: isExpanded ? 0.76f : 0.70f, Alignment.CenterRight);
                    }

                    float barH = isExpanded ? Math.Clamp(innerSize.Y * 0.18f, 14f, 20f) : Math.Clamp(innerSize.Y * 0.28f, 11f, 15f);
                    float botTextReserve = isExpanded ? 24f : 14f;
                    float barY = innerPos.Y + hdrH + Math.Max(3f, (innerSize.Y - hdrH - barH - botTextReserve) * 0.45f);
                    XeDisplayChrome.DrawVanillaBar(sb, new Vector2(innerPos.X, barY), new Vector2(innerSize.X, barH), ratio, barClr, TrackBg, borderClr, depth);

                    float botY = (barY - innerPos.Y) + barH + 3f;
                    float botH = Math.Max(6f, innerSize.Y - botY);
                    string leftBot = $"{flowKw} {etaTxt}";
                    if (wpDevices > 0)
                    {
                        float emaW = MathF.Min(innerSize.X * 0.42f, isExpanded ? 74f : 52f);
                        DrawFittedText(sb, leftBot, innerPos + new Vector2(3f, botY), new Vector2(MathF.Max(8f, innerSize.X - emaW - 8f), botH), flowClr, depth, maxScale: isExpanded ? 0.80f : 0.76f);
                        DrawFittedText(sb, $"{wpEma5:0}kW", new Vector2(innerPos.X + innerSize.X - emaW - 2f, innerPos.Y + botY), new Vector2(emaW, botH), TextMuted, depth, maxScale: isExpanded ? 0.76f : 0.72f, Alignment.CenterRight);
                    }
                    else
                    {
                        DrawFittedText(sb, leftBot, innerPos + new Vector2(3f, botY), new Vector2(MathF.Max(8f, innerSize.X - 6f), botH), flowClr, depth, maxScale: isExpanded ? 0.80f : 0.76f);
                    }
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
                    label = XeRenderLabels.SlotsUpper;
                    cur = snap?.UsedSlots ?? 0;
                    max = Math.Max(1, snap?.TotalSlots ?? 1);
                    break;
                case XeProgressMode.VirtualDriveUsage:
                    label = XeRenderLabels.CellsUpper;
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
            return null;
        }

        private static string ResolveItemDisplayName(string itemId)
        {
            if (string.IsNullOrWhiteSpace(itemId)) { return "-"; }
            var lang = GameSettings.CurrentConfig.Language;
            if (_cachedNameLang != lang)
            {
                _cachedNameLang = lang;
                ItemDisplayNameCache.Clear();
            }
            string trimmed = itemId.Trim();
            if (ItemDisplayNameCache.TryGetValue(trimmed, out var cached))
            {
                return cached;
            }

            string resolved = ItemPrefab.Prefabs.TryGet(new Identifier(trimmed), out var prefab) && !string.IsNullOrWhiteSpace(prefab.Name?.Value)
                ? prefab.Name.Value
                : trimmed;

            if (ItemDisplayNameCache.Count < 512)
            {
                ItemDisplayNameCache[trimmed] = resolved;
            }
            return resolved;
        }

        private static void DrawFittedText(
            SpriteBatch sb,
            string text,
            Vector2 pos,
            Vector2 box,
            Color color,
            float depth,
            float maxScale = 0.78f,
            Alignment align = Alignment.CenterLeft,
            bool preferLargeFont = false,
            bool crispShadow = false)
        {
            if (string.IsNullOrEmpty(text) || box.X < 1f || box.Y < 1f) { return; }

            GUIFont? font;
            if (preferLargeFont && box.Y >= 28f && GUIStyle.LargeFont != null)
            {
                font = GUIStyle.LargeFont;
            }
            else if (!preferLargeFont && box.Y < 19f && GUIStyle.SmallFont != null)
            {
                font = GUIStyle.SmallFont;
            }
            else
            {
                font = GUIStyle.Font ?? GUIStyle.SmallFont;
            }

            if (font == null) { return; }

            Vector2 measured = font.MeasureString(text, removeExtraSpacing: false);
            if (measured.X < 1f || measured.Y < 1f) { return; }

            float fitH = MathF.Max(measured.Y, font.MeasureString("M", removeExtraSpacing: false).Y);
            float availW = MathF.Max(2f, box.X - 2f);
            float availH = MathF.Max(2f, box.Y - 1f);
            float scale = MathF.Min(maxScale, MathF.Min(availW / measured.X, availH / fitH));
            if (scale < 0.08f) { scale = 0.08f; }

            Vector2 drawnSize = new Vector2(measured.X * scale, fitH * scale);
            float drawX = align switch
            {
                Alignment.Center => pos.X + (box.X - drawnSize.X) * 0.5f,
                Alignment.CenterRight => pos.X + (box.X - drawnSize.X),
                _ => pos.X
            };
            float drawY = pos.Y + (box.Y - drawnSize.Y) * 0.5f;

            if (scale >= 0.45f)
            {
                drawX = MathF.Round(drawX);
                drawY = MathF.Round(drawY);
            }

            if (crispShadow && color.A > 0)
            {
                float shadowDepth = Math.Min(0.999f, depth + 0.0002f);
                font.DrawString(sb, text, new Vector2(drawX + 1f, drawY + 1f), Color.Black * 0.55f, 0f, Vector2.Zero, scale, SpriteEffects.None, shadowDepth, Alignment.TopLeft, ForceUpperCase.No, null);
            }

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

        public static void GetThemeColors(XeDisplayTheme theme, out Color frameBg, out Color innerBg, out Color border, out Color accent)
        {
            switch (theme)
            {
                case XeDisplayTheme.Midnight:
                    frameBg = XeUiPalette.WithAlpha(XeUiPalette.PanelCardAlt, 255);
                    innerBg = XeUiPalette.WithAlpha(XeUiPalette.PanelDark, 252);
                    border = XeUiPalette.WithAlpha(XeUiPalette.Divider, 255);
                    accent = XeUiPalette.TextSlateCyan;
                    break;
                case XeDisplayTheme.AmberTac:
                    frameBg = XeUiPalette.WithAlpha(XeUiPalette.WarnBgDark, 255);
                    innerBg = XeUiPalette.WithAlpha(XeUiPalette.PanelDeep, 252);
                    border = XeUiPalette.WithAlpha(XeUiPalette.DangerBtn, 255);
                    accent = XeUiPalette.StatusAmber;
                    break;
                default:
                    frameBg = XeUiPalette.WithAlpha(XeUiPalette.ScrimSubtle, 255);
                    innerBg = XeUiPalette.WithAlpha(XeUiPalette.PanelScreen, 252);
                    border = XeUiPalette.WithAlpha(XeUiPalette.Divider, 255);
                    accent = XeUiPalette.AccentTeal;
                    break;
            }
        }

        private static Color GetPresetColor(int preset, Color defaultAccent) => preset switch
        {
            1 => TextPrimary,
            2 => StatusGreen,
            3 => StatusYellow,
            4 => StatusRed,
            _ => defaultAccent
        };
    }
}
#endif
