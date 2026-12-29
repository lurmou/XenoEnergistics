#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using XenoEnergistics.Display;
using XenoEnergistics.Rendering;

using XenoEnergistics.UI;
namespace XenoEnergistics.HudOverlay
{
    /// <summary>
    /// Screen-space Barotrauma-styled HUD card renderer (strictly NO left vertical highlight bars).
    /// </summary>
    public static class XeHudOverlayRenderer
    {
        private static readonly Color BaseBg = XeUiPalette.WithAlpha(XeUiPalette.PanelScreen, 255);
        private static readonly Color HeaderBg = XeUiPalette.WithAlpha(XeUiPalette.PanelCard, 255);
        private static readonly Color BorderColor = XeUiPalette.WithAlpha(XeUiPalette.DividerFaint, 210);
        private static readonly Color SelectedBorderColor = XeUiPalette.WithAlpha(XeUiPalette.StatusAmber, 245);
        private static readonly Color TextPrimary = XeUiPalette.WithAlpha(XeUiPalette.TextSecondary, 255);
        private static readonly Color TextMuted = XeUiPalette.WithAlpha(XeUiPalette.TextSubtle, 255);
        private static readonly Color AccentCyan = XeUiPalette.AccentTeal;
        private static readonly Color StatusGreen = XeUiPalette.StatusGreenBright;
        private static readonly Color StatusYellow = XeUiPalette.StatusAmber;
        private static readonly Color StatusRed = XeUiPalette.WithAlpha(XeUiPalette.StatusRedBorder, 255);
        private static readonly Color TrackBg = XeUiPalette.WithAlpha(XeUiPalette.PanelDeep, 225);

        public static bool ShouldRenderCard(XeHudCardConfig card, XeDisplayTelemetrySnapshot? snap, bool isEditMode)
        {
            if (isEditMode) { return true; }
            if (!card.AutoHideWhenEmpty) { return true; }

            return card.Kind switch
            {
                XeHudCardKind.FaultAlerts => snap?.Faults != null && snap.Faults.Count > 0,
                XeHudCardKind.CraftJobs => (snap?.ActiveCraftJobs ?? 0) > 0,
                _ => true
            };
        }

        public static void DrawCard(
            SpriteBatch sb,
            XeHudCardConfig card,
            XeHudRect rect,
            XeDisplayTelemetrySnapshot? snap,
            IXeHudDataProvider data,
            bool isEditMode,
            bool isSelected,
            bool isHovered)
        {
            if (sb == null || card == null || rect.Width < 20f || rect.Height < 16f) { return; }
            XenoEnergistics.Rendering.XeRenderLabels.EnsureFresh();

            bool outOfRange = snap == null;
            bool online = snap?.GridOnline ?? false;
            float alpha = isEditMode ? Math.Max(0.45f, card.BgAlpha) : card.BgAlpha;
            Color bg = BaseBg * alpha;
            Color hdrBg = HeaderBg * Math.Min(0.95f, alpha + 0.08f);
            Color border = isSelected
                ? SelectedBorderColor
                : (isEditMode && isHovered ? AccentCyan : BorderColor * (isEditMode ? 1f : Math.Max(0.42f, alpha + 0.15f)));

            Vector2 pos = new Vector2(rect.X, rect.Y);
            Vector2 sz = new Vector2(rect.Width, rect.Height);
            XeDisplayChrome.DrawRect(sb, pos, sz, bg, 0.09f);
            XeDisplayChrome.DrawRectBorder(sb, pos, sz, border, isSelected ? 2f : 1f, 0.085f);

            float pad = card.Compact ? 4f : 6f;
            float topY = pos.Y + pad;

            if (card.ShowHeader)
            {
                float hdrH = card.Compact ? 17f : 21f;
                XeDisplayChrome.DrawHeaderBand(sb, new Vector2(pos.X + 1f, pos.Y + 1f), Math.Max(4f, sz.X - 2f), hdrH, hdrBg, BorderColor * 0.55f, 0.082f);

                Color lampClr = outOfRange ? StatusYellow : (online ? StatusGreen : StatusRed);
                XeDisplayChrome.DrawIndicatorDot(sb, new Vector2(pos.X + 10f, pos.Y + 1f + hdrH * 0.5f), 2.8f, lampClr, 0.078f);

                string title = !string.IsNullOrWhiteSpace(card.Title) ? card.Title : GetDefaultCardTitle(card.Kind);
                float rightReserve = (card.Locked && isEditMode ? 18f : 0f) + (isEditMode && card.AutoHideWhenEmpty ? 52f : 4f);
                DrawSingleLine(sb, title, new Vector2(pos.X + 18f, pos.Y + 1f), new Vector2(MathF.Max(12f, sz.X - 20f - rightReserve), hdrH), TextPrimary, 0.076f, maxScale: 0.78f);

                if (isEditMode && card.AutoHideWhenEmpty)
                {
                    string autoTag = XenoEnergistics.Rendering.XeRenderLabels.HudAutoTag;
                    DrawSingleLine(sb, autoTag, new Vector2(pos.X + sz.X - rightReserve, pos.Y + 1f), new Vector2(46f, hdrH), StatusYellow * 0.85f, 0.076f, Alignment.CenterRight, 0.65f);
                }

                topY = pos.Y + hdrH + pad * 0.8f;
            }

            Vector2 bodyPos = new Vector2(pos.X + pad, topY);
            Vector2 bodySize = new Vector2(MathF.Max(10f, sz.X - pad * 2f), MathF.Max(8f, (pos.Y + sz.Y - pad) - topY));

            switch (card.Kind)
            {
                case XeHudCardKind.StockList:
                    DrawStockListBody(sb, card, bodyPos, bodySize, snap, online, data);
                    break;
                case XeHudCardKind.EnergyPool:
                    DrawEnergyBody(sb, card, bodyPos, bodySize, snap);
                    break;
                case XeHudCardKind.FaultAlerts:
                    DrawFaultsBody(sb, card, bodyPos, bodySize, snap, isEditMode);
                    break;
                case XeHudCardKind.CraftJobs:
                    DrawCraftJobsBody(sb, card, bodyPos, bodySize, snap, isEditMode);
                    break;
                case XeHudCardKind.NetworkSummary:
                    DrawNetworkBody(sb, bodyPos, bodySize, snap, online);
                    break;
                case XeHudCardKind.TextNote:
                    DrawTextNoteBody(sb, card, bodyPos, bodySize);
                    break;
            }

            if (isEditMode)
            {
                if (card.Locked)
                {
                    string lockTxt = XenoEnergistics.Rendering.XeRenderLabels.HudLockedTag;
                    DrawSingleLine(sb, lockTxt, new Vector2(pos.X + sz.X - 42f, pos.Y + 2f), new Vector2(36f, 14f), StatusYellow, 0.072f, Alignment.CenterRight, 0.62f);
                }

                // Clear bottom-right resize triangle handle
                if (!card.Locked)
                {
                    Color gripClr = isSelected ? SelectedBorderColor : AccentCyan * 0.78f;
                    Vector2 br = new Vector2(pos.X + sz.X - 2f, pos.Y + sz.Y - 2f);
                    GUI.DrawLine(sb, new Vector2(br.X - 11f, br.Y), new Vector2(br.X, br.Y - 11f), gripClr, width: 2f);
                    GUI.DrawLine(sb, new Vector2(br.X - 6f, br.Y), new Vector2(br.X, br.Y - 6f), gripClr, width: 2f);
                }
            }
        }

        private static void DrawStockListBody(
            SpriteBatch sb,
            XeHudCardConfig card,
            Vector2 pos,
            Vector2 size,
            XeDisplayTelemetrySnapshot? snap,
            bool online,
            IXeHudDataProvider data)
        {
            if (snap == null)
            {
                DrawSingleLine(sb, XenoEnergistics.Rendering.XeRenderLabels.HudOutOfRange, pos, size, StatusYellow, 0.075f, Alignment.Center, 0.76f);
                return;
            }
            var rules = card.StockItems;
            if (rules == null || rules.Count == 0)
            {
                DrawSingleLine(sb, XenoEnergistics.Rendering.XeRenderLabels.HudStockEmpty, pos, size, TextMuted, 0.076f, Alignment.Center, 0.72f);
                return;
            }

            if (card.HorizontalLayout)
            {
                int cols = Math.Max(1, Math.Min(rules.Count, (int)MathF.Max(1f, MathF.Floor(size.X / 54f))));
                float cellW = size.X / cols;
                for (int i = 0; i < cols; i++)
                {
                    var rule = rules[i];
                    int count = LookupItemCount(snap, rule.ItemId, rule.UsableOnly);
                    Color numClr = ResolveStockNumberColor(online, count, rule.Threshold);
                    Vector2 cPos = pos + new Vector2(i * cellW, 0f);
                    float iconSz = Math.Clamp(MathF.Min(cellW * 0.45f, size.Y * 0.56f), 14f, 28f);
                    DrawItemIcon(sb, rule.ItemId, new Vector2(cPos.X + cellW * 0.5f, cPos.Y + iconSz * 0.52f), iconSz, online);
                    string valStr = online ? count.ToString() : "--";
                    DrawSingleLine(sb, valStr, new Vector2(cPos.X + 2f, cPos.Y + iconSz + 2f), new Vector2(MathF.Max(8f, cellW - 4f), MathF.Max(12f, size.Y - iconSz - 2f)), numClr, 0.075f, Alignment.Center, 0.88f, crispShadow: true);
                }
                return;
            }

            float rowTargetH = card.Compact ? 18f : 22f;
            int maxRows = Math.Clamp((int)MathF.Floor(size.Y / rowTargetH), 1, 8);
            int show = Math.Min(maxRows, rules.Count);
            float rowH = size.Y / show;

            for (int i = 0; i < show; i++)
            {
                var rule = rules[i];
                int count = LookupItemCount(snap, rule.ItemId, rule.UsableOnly);
                Color numClr = ResolveStockNumberColor(online, count, rule.Threshold);
                Vector2 rPos = pos + new Vector2(0f, i * rowH);

                if ((i & 1) == 1)
                {
                    XeDisplayChrome.DrawRect(sb, rPos, new Vector2(size.X, rowH - 1f), XeUiPalette.WithAlpha(XeUiPalette.ScrimSubtle, 65), 0.084f);
                }

                float iconSz = Math.Clamp(rowH - 4f, 12f, 20f);
                DrawItemIcon(sb, rule.ItemId, new Vector2(rPos.X + iconSz * 0.5f + 2f, rPos.Y + rowH * 0.5f), iconSz, online);

                float numW = 46f;
                string name = data.ResolveItemName(rule.ItemId);
                float textX = rPos.X + iconSz + 6f;
                DrawSingleLine(sb, name, new Vector2(textX, rPos.Y), new Vector2(MathF.Max(10f, size.X - (textX - rPos.X) - numW - 4f), rowH), TextPrimary, 0.075f, Alignment.CenterLeft, 0.76f);

                string valStr = online ? count.ToString() : "--";
                DrawSingleLine(sb, valStr, new Vector2(rPos.X + size.X - numW, rPos.Y), new Vector2(numW - 2f, rowH), numClr, 0.075f, Alignment.CenterRight, 0.84f, crispShadow: true);
            }
        }

        private static void DrawEnergyBody(SpriteBatch sb, XeHudCardConfig card, Vector2 pos, Vector2 size, XeDisplayTelemetrySnapshot? snap)
        {
            if (snap == null)
            {
                DrawSingleLine(sb, XenoEnergistics.Rendering.XeRenderLabels.HudOutOfRange, pos, size, StatusYellow, 0.075f, Alignment.Center, 0.78f);
                return;
            }
            float stored = snap.EnergyStoredWMin;
            float cap = snap?.EnergyCapacityWMin ?? 0f;
            float flowW = snap?.EnergyNetFlowWatts ?? 0f;
            float etaSec = snap?.EnergyEtaSeconds ?? 0f;
            int cells = snap?.EnergyCellCount ?? 0;
            bool wpShed = snap?.WirelessShedding ?? false;
            float ratio = cap > 0.01f ? Math.Clamp(stored / cap, 0f, 1f) : 0f;

            float reserveRatio = Math.Clamp(snap?.EnergyReserveRatio ?? 0.15f, 0f, 0.80f);
            bool atReserve = reserveRatio > 0.005f && ratio <= reserveRatio;
            Color barClr = wpShed || (cells > 0 && ratio <= 0.005f)
                ? StatusRed
                : (atReserve ? StatusYellow : StatusGreen);

            float barH = Math.Clamp(size.Y * 0.34f, 11f, 18f);
            XeDisplayChrome.DrawVanillaBar(sb, pos, new Vector2(size.X, barH), ratio, barClr, TrackBg, BorderColor, 0.078f);

            string barText = cells > 0
                ? $"{ratio * 100f:0}%  ({stored * 0.06f:0}/{cap * 0.06f:0} kJ)"
                : XenoEnergistics.Rendering.XeRenderLabels.EnergyEmpty;
            DrawSingleLine(sb, barText, pos, new Vector2(size.X, barH), Color.White, 0.074f, Alignment.Center, 0.72f, crispShadow: true);

            float botH = MathF.Max(12f, size.Y - barH - 4f);
            float botY = pos.Y + barH + 4f;
            float flowBand = XenoEnergistics.Power.XePowerTelemetry.FlowIdleDeadbandWatts;
            string rateStr = flowW >= flowBand
                ? $"+{flowW:0}kW"
                : (flowW <= -flowBand ? $"{flowW:0}kW" : "0kW");
            string eta = XenoEnergistics.Power.XeEnergyPoolService.FormatEtaLabel(etaSec);
            Color rateClr = wpShed ? StatusRed : (flowW >= flowBand ? StatusGreen : (flowW <= -flowBand ? StatusYellow : AccentCyan));
            string botText = wpShed
                ? $"{rateStr}  {XenoEnergistics.Rendering.XeRenderLabels.Shedding}"
                : $"{rateStr}  {eta}";
            DrawSingleLine(sb, botText, new Vector2(pos.X, botY), new Vector2(size.X, botH), rateClr, 0.075f, Alignment.CenterLeft, 0.76f);
        }

        private static void DrawFaultsBody(SpriteBatch sb, XeHudCardConfig card, Vector2 pos, Vector2 size, XeDisplayTelemetrySnapshot? snap, bool isEditMode)
        {
            if (snap == null)
            {
                DrawSingleLine(sb, XenoEnergistics.Rendering.XeRenderLabels.HudOutOfRange, pos, size, StatusYellow, 0.075f, Alignment.Center, 0.76f);
                return;
            }
            var faults = snap.Faults;
            if (faults == null || faults.Count == 0)
            {
                DrawSingleLine(sb, XenoEnergistics.Rendering.XeRenderLabels.FaultsOk, pos, size, StatusGreen * (isEditMode ? 0.85f : 1f), 0.076f, Alignment.Center, 0.74f);
                return;
            }

            int maxRows = Math.Clamp((int)MathF.Floor(size.Y / (card.Compact ? 17f : 21f)), 1, 5);
            int show = Math.Min(maxRows, faults.Count);
            float rowH = size.Y / show;
            for (int i = 0; i < show; i++)
            {
                var f = faults[i];
                Color clr = f.IsCritical ? StatusRed : StatusYellow;
                Vector2 rPos = pos + new Vector2(0f, i * rowH);
                XeDisplayChrome.DrawIndicatorDot(sb, new Vector2(rPos.X + 5f, rPos.Y + rowH * 0.5f), 2.5f, clr, 0.078f);

                string label = string.IsNullOrWhiteSpace(f.RoomName) ? f.Name : $"{f.Name}  {f.RoomName}";
                float pctW = 38f;
                DrawSingleLine(sb, label, new Vector2(rPos.X + 12f, rPos.Y), new Vector2(MathF.Max(10f, size.X - pctW - 14f), rowH), TextPrimary, 0.075f, Alignment.CenterLeft, 0.74f);
                DrawSingleLine(sb, $"{f.ConditionPct:0}%", new Vector2(rPos.X + size.X - pctW, rPos.Y), new Vector2(pctW - 2f, rowH), clr, 0.075f, Alignment.CenterRight, 0.78f);
            }
        }

        private static void DrawCraftJobsBody(SpriteBatch sb, XeHudCardConfig card, Vector2 pos, Vector2 size, XeDisplayTelemetrySnapshot? snap, bool isEditMode)
        {
            if (snap == null)
            {
                DrawSingleLine(sb, XenoEnergistics.Rendering.XeRenderLabels.HudOutOfRange, pos, size, StatusYellow, 0.075f, Alignment.Center, 0.76f);
                return;
            }
            var summaries = snap.CraftSummaries;
            if (summaries == null || summaries.Count == 0)
            {
                DrawSingleLine(sb, XenoEnergistics.Rendering.XeRenderLabels.HudCraftIdle, pos, size, TextMuted, 0.076f, Alignment.Center, 0.74f);
                return;
            }

            int maxRows = Math.Clamp((int)MathF.Floor(size.Y / 18f), 1, 5);
            int show = Math.Min(maxRows, summaries.Count);
            float rowH = size.Y / show;
            for (int i = 0; i < show; i++)
            {
                Vector2 rPos = pos + new Vector2(0f, i * rowH);
                DrawSingleLine(sb, summaries[i], rPos, new Vector2(size.X, rowH), AccentCyan, 0.075f, Alignment.CenterLeft, 0.76f);
            }
        }

        private static void DrawNetworkBody(SpriteBatch sb, Vector2 pos, Vector2 size, XeDisplayTelemetrySnapshot? snap, bool online)
        {
            if (snap == null)
            {
                DrawSingleLine(sb, XenoEnergistics.Rendering.XeRenderLabels.HudOutOfRange, pos, size, StatusYellow, 0.075f, Alignment.Center, 0.76f);
                return;
            }

            string st = online
                ? XenoEnergistics.Rendering.XeRenderLabels.Online
                : XenoEnergistics.Rendering.XeRenderLabels.Offline;
            string line = $"{st}  BW {snap.BandwidthUsed}/{snap.BandwidthMax}  Slots {snap.UsedSlots}/{snap.TotalSlots}";
            DrawSingleLine(sb, line, pos, size, online ? AccentCyan : StatusRed, 0.075f, Alignment.Center, 0.76f);
        }

        private static void DrawTextNoteBody(SpriteBatch sb, XeHudCardConfig card, Vector2 pos, Vector2 size)
        {
            string txt = string.IsNullOrWhiteSpace(card.Text) ? "XE NOTE" : card.Text;
            DrawSingleLine(sb, txt, pos, size, TextPrimary, 0.075f, Alignment.Center, 0.85f, crispShadow: true);
        }

        public static string GetDefaultCardTitle(XeHudCardKind kind)
        {
            XenoEnergistics.Rendering.XeRenderLabels.EnsureFresh();
            return kind switch
            {
                XeHudCardKind.StockList => XenoEnergistics.Rendering.XeRenderLabels.HudCardStock,
                XeHudCardKind.EnergyPool => XenoEnergistics.Rendering.XeRenderLabels.HudCardEnergy,
                XeHudCardKind.FaultAlerts => XenoEnergistics.Rendering.XeRenderLabels.HudCardFaults,
                XeHudCardKind.CraftJobs => XenoEnergistics.Rendering.XeRenderLabels.HudCardCraft,
                XeHudCardKind.NetworkSummary => XenoEnergistics.Rendering.XeRenderLabels.HudCardNetwork,
                XeHudCardKind.TextNote => XenoEnergistics.Rendering.XeRenderLabels.HudCardNote,
                _ => kind.ToString()
            };
        }

        private static Color ResolveStockNumberColor(bool online, int count, int threshold)
        {
            if (!online || count <= 0) { return StatusRed; }
            if (threshold > 0 && count < threshold) { return StatusYellow; }
            return StatusGreen;
        }

        private static int LookupItemCount(XeDisplayTelemetrySnapshot? snap, string itemId, bool usableOnly)
        {
            if (snap == null || string.IsNullOrWhiteSpace(itemId)) { return 0; }
            string trimmed = itemId.Trim();
            for (int i = 0; i < snap.Items.Count; i++)
            {
                if (string.Equals(snap.Items[i].ItemId, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return usableOnly ? snap.Items[i].UsableCount : snap.Items[i].TotalCount;
                }
            }
            return 0;
        }

        private static void DrawItemIcon(SpriteBatch sb, string itemId, Vector2 center, float maxSz, bool online)
        {
            if (maxSz <= 4f || string.IsNullOrWhiteSpace(itemId) || ItemPrefab.Prefabs == null) { return; }
            if (!ItemPrefab.Prefabs.TryGet(new Identifier(itemId.Trim()), out ItemPrefab? prefab) || prefab == null) { return; }
            Sprite? spr = prefab.InventoryIcon ?? prefab.Sprite;
            if (!XenoEnergistics.UI.XeRuleIconHelper.IsSpriteDrawable(spr)) { return; }
            float scale = MathF.Min(maxSz / spr!.size.X, maxSz / spr.size.Y);
            Color clr = ReferenceEquals(spr, prefab.InventoryIcon) ? prefab.InventoryIconColor : prefab.SpriteColor;
            if (!online) { clr *= 0.65f; }
            spr.Draw(sb, center, clr, spr.Origin, rotate: 0f, scale: scale, depth: 0.075f);
        }

        private static void DrawSingleLine(
            SpriteBatch sb,
            string text,
            Vector2 pos,
            Vector2 box,
            Color color,
            float depth,
            Alignment align = Alignment.CenterLeft,
            float maxScale = 0.80f,
            bool crispShadow = false)
        {
            if (string.IsNullOrEmpty(text) || box.X < 2f || box.Y < 2f) { return; }
            GUIFont? font = (box.Y < 20f ? GUIStyle.SmallFont : GUIStyle.Font) ?? GUIStyle.SmallFont;
            if (font == null) { return; }

            Vector2 measured = font.MeasureString(text, removeExtraSpacing: false);
            if (measured.X < 1f || measured.Y < 1f) { return; }
            float fitH = MathF.Max(measured.Y, font.MeasureString("M", removeExtraSpacing: false).Y);
            float scale = MathF.Min(maxScale, MathF.Min((box.X - 2f) / measured.X, (box.Y - 1f) / fitH));
            scale = Math.Clamp(scale, 0.25f, maxScale);

            float drawW = measured.X * scale;
            float drawH = fitH * scale;
            float drawX = align switch
            {
                Alignment.Center => pos.X + (box.X - drawW) * 0.5f,
                Alignment.CenterRight => pos.X + (box.X - drawW),
                _ => pos.X
            };
            float drawY = pos.Y + (box.Y - drawH) * 0.5f;
            if (scale >= 0.45f)
            {
                drawX = MathF.Round(drawX);
                drawY = MathF.Round(drawY);
            }

            if (crispShadow && color.A > 0)
            {
                font.DrawString(sb, text, new Vector2(drawX + 1f, drawY + 1f), Color.Black * 0.60f, 0f, Vector2.Zero, scale, SpriteEffects.None, Math.Min(0.99f, depth + 0.001f), Alignment.TopLeft, ForceUpperCase.No, null);
            }
            font.DrawString(sb, text, new Vector2(drawX, drawY), color, 0f, Vector2.Zero, scale, SpriteEffects.None, depth, Alignment.TopLeft, ForceUpperCase.No, null);
        }
    }
}
#endif
