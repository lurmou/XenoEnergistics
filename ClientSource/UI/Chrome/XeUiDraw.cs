#if CLIENT
using System;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace XenoEnergistics.UI.Chrome
{
    /// <summary>
    /// Zero-GC SpriteBatch drawing primitives for Barotrauma-native EmberUI chrome, semantic badges,
    /// capsule toggle switches, stat meters, inline alerts, and fitted vector-aligned labels.
    /// </summary>
    public static class XeUiDraw
    {
        private const int ChromeTexSize = 24;
        private const int ChromeCornerSrc = 7;

        public static void DrawNineSlice(SpriteBatch sb, Texture2D? tex, Rectangle dest, int cornerSrc, int cornerDst, Color color)
        {
            if (tex == null || tex.IsDisposed || dest.Width <= 0 || dest.Height <= 0) { return; }

            int c = Math.Min(cornerDst, Math.Min(dest.Width / 2, dest.Height / 2));
            if (c <= 0)
            {
                sb.Draw(tex, dest, new Rectangle(cornerSrc, cornerSrc, Math.Max(1, tex.Width - cornerSrc * 2), Math.Max(1, tex.Height - cornerSrc * 2)), color);
                return;
            }

            int srcMidW = Math.Max(1, tex.Width - cornerSrc * 2);
            int srcMidH = Math.Max(1, tex.Height - cornerSrc * 2);
            int dstMidW = dest.Width - c * 2;
            int dstMidH = dest.Height - c * 2;
            int rightSrcX = tex.Width - cornerSrc;
            int botSrcY = tex.Height - cornerSrc;
            int rightDstX = dest.X + c + dstMidW;
            int botDstY = dest.Y + c + dstMidH;

            // Corners
            sb.Draw(tex, new Rectangle(dest.X, dest.Y, c, c), new Rectangle(0, 0, cornerSrc, cornerSrc), color);
            sb.Draw(tex, new Rectangle(rightDstX, dest.Y, c, c), new Rectangle(rightSrcX, 0, cornerSrc, cornerSrc), color);
            sb.Draw(tex, new Rectangle(dest.X, botDstY, c, c), new Rectangle(0, botSrcY, cornerSrc, cornerSrc), color);
            sb.Draw(tex, new Rectangle(rightDstX, botDstY, c, c), new Rectangle(rightSrcX, botSrcY, cornerSrc, cornerSrc), color);

            // Top / Bottom edges
            if (dstMidW > 0)
            {
                sb.Draw(tex, new Rectangle(dest.X + c, dest.Y, dstMidW, c), new Rectangle(cornerSrc, 0, srcMidW, cornerSrc), color);
                sb.Draw(tex, new Rectangle(dest.X + c, botDstY, dstMidW, c), new Rectangle(cornerSrc, botSrcY, srcMidW, cornerSrc), color);
            }

            // Left / Right edges
            if (dstMidH > 0)
            {
                sb.Draw(tex, new Rectangle(dest.X, dest.Y + c, c, dstMidH), new Rectangle(0, cornerSrc, cornerSrc, srcMidH), color);
                sb.Draw(tex, new Rectangle(rightDstX, dest.Y + c, c, dstMidH), new Rectangle(rightSrcX, cornerSrc, cornerSrc, srcMidH), color);
            }

            // Center
            if (dstMidW > 0 && dstMidH > 0)
            {
                sb.Draw(tex, new Rectangle(dest.X + c, dest.Y + c, dstMidW, dstMidH), new Rectangle(cornerSrc, cornerSrc, srcMidW, srcMidH), color);
            }
        }

        public static void DrawRoundedRect(SpriteBatch sb, Rectangle rect, Color fill, Color border, int radius = 5)
        {
            if (rect.Width <= 0 || rect.Height <= 0) { return; }
            XeUiIcons.EnsureInitialized(sb);

            int corner = Math.Max(2, radius + 1);
            if (fill.A > 0)
            {
                DrawNineSlice(sb, XeUiIcons.RoundFill, rect, ChromeCornerSrc, corner, fill);
            }
            if (border.A > 0)
            {
                DrawNineSlice(sb, XeUiIcons.RoundBorder, rect, ChromeCornerSrc, corner, border);
            }
        }

        public static void DrawPill(SpriteBatch sb, Rectangle rect, Color fill, Color border)
        {
            int radius = Math.Max(2, Math.Min(rect.Width, rect.Height) / 2);
            DrawRoundedRect(sb, rect, fill, border, radius);
        }

        public static void DrawIcon(SpriteBatch sb, XeIconId icon, Rectangle dest, Color color)
        {
            if (icon == XeIconId.None || dest.Width <= 0 || dest.Height <= 0) { return; }
            XeUiIcons.EnsureInitialized(sb);
            var tex = XeUiIcons.GetIcon(icon);
            if (tex != null)
            {
                sb.Draw(tex, dest, color);
            }
        }

        public static void DrawCircle(SpriteBatch sb, Rectangle dest, Color color)
        {
            if (dest.Width <= 0 || dest.Height <= 0) { return; }
            XeUiIcons.EnsureInitialized(sb);
            if (XeUiIcons.Circle != null && !XeUiIcons.Circle.IsDisposed)
            {
                sb.Draw(XeUiIcons.Circle, dest, color);
            }
        }

        public static void DrawCircleRing(SpriteBatch sb, Rectangle dest, Color color)
        {
            if (dest.Width <= 0 || dest.Height <= 0) { return; }
            XeUiIcons.EnsureInitialized(sb);
            if (XeUiIcons.CircleRing != null && !XeUiIcons.CircleRing.IsDisposed)
            {
                sb.Draw(XeUiIcons.CircleRing, dest, color);
            }
        }

        public static void DrawStatusDot(SpriteBatch sb, Vector2 center, float radius, Color color, bool halo = true)
        {
            if (radius <= 0.5f) { return; }
            XeUiIcons.EnsureInitialized(sb);
            var circle = XeUiIcons.Circle;
            if (circle == null || circle.IsDisposed) { return; }

            if (halo)
            {
                float hr = radius * 1.85f;
                sb.Draw(circle, new Rectangle((int)MathF.Round(center.X - hr), (int)MathF.Round(center.Y - hr), (int)MathF.Round(hr * 2f), (int)MathF.Round(hr * 2f)), XeUiPalette.WithAlpha(color, 0.28f));
            }
            sb.Draw(circle, new Rectangle((int)MathF.Round(center.X - radius), (int)MathF.Round(center.Y - radius), (int)MathF.Round(radius * 2f), (int)MathF.Round(radius * 2f)), color);
        }

        public static void DrawFittedText(
            SpriteBatch sb,
            GUIFont? font,
            string? text,
            Rectangle bounds,
            Color color,
            Alignment alignment = Alignment.CenterLeft,
            bool shadow = false)
        {
            if (font == null || string.IsNullOrEmpty(text) || bounds.Width <= 2 || bounds.Height <= 2)
            {
                return;
            }

            string drawText = text;
            Vector2 measured = font.MeasureString(drawText);
            float scale = 1f;
            if (measured.X > bounds.Width && measured.X > 1f)
            {
                scale = bounds.Width / measured.X;
                if (scale < 0.70f)
                {
                    scale = 0.70f;
                    drawText = TrimToWidth(font, drawText, bounds.Width / scale);
                    measured = font.MeasureString(drawText);
                }
            }

            float textW = measured.X * scale;
            float textH = (measured.Y > 0f ? measured.Y : font.LineHeight) * scale;
            float y = bounds.Y + (bounds.Height - textH) * 0.5f;
            float x;
            if ((alignment & Alignment.Right) != 0)
            {
                x = bounds.Right - textW;
            }
            else if ((alignment & Alignment.CenterX) != 0)
            {
                x = bounds.X + (bounds.Width - textW) * 0.5f;
            }
            else
            {
                x = bounds.X;
            }

            var pos = new Vector2(MathF.Round(x), MathF.Round(y));
            if (shadow)
            {
                font.DrawString(sb, drawText, pos + new Vector2(1f, 1f), Color.Black * 0.75f, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
            }
            font.DrawString(sb, drawText, pos, color, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
        }

        private static string TrimToWidth(GUIFont font, string text, float maxUnscaledWidth)
        {
            if (text.Length <= 2 || maxUnscaledWidth <= 8f) { return text; }
            int lo = 1;
            int hi = text.Length;
            int best = 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                string candidate = string.Concat(text.AsSpan(0, mid), "...");
                if (font.MeasureString(candidate).X <= maxUnscaledWidth)
                {
                    best = mid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }
            return best >= text.Length ? text : string.Concat(text.AsSpan(0, best), "...");
        }

        public static int MeasureBadgeWidth(string? text, bool hasIcon, GUIFont? font = null, int padX = 8, int height = 22)
        {
            var f = font ?? GUIStyle.SmallFont;
            int iconSlot = hasIcon ? Math.Clamp(height - 8, 10, 14) + 5 : 0;
            float textW = !string.IsNullOrEmpty(text) && f != null ? f.MeasureString(text).X : 0f;
            int inner = iconSlot + (int)MathF.Ceiling(textW);
            return Math.Max(height, inner + padX * 2);
        }

        public static void DrawSemanticBadge(
            SpriteBatch sb,
            Rectangle rect,
            XeBadgeTone tone,
            XeIconId icon,
            string? text,
            GUIFont? font = null,
            bool pill = true)
        {
            if (rect.Width <= 4 || rect.Height <= 4) { return; }
            var st = XeUiPalette.GetTone(tone);
            if (pill)
            {
                DrawPill(sb, rect, st.Fill, st.Border);
            }
            else
            {
                DrawRoundedRect(sb, rect, st.Fill, st.Border, 4);
            }

            var f = font ?? GUIStyle.SmallFont;
            int padX = Math.Clamp(rect.Height / 4, 4, 8);
            bool hasIcon = icon != XeIconId.None;
            bool hasText = !string.IsNullOrEmpty(text);

            if (hasIcon && !hasText)
            {
                int sz = Math.Clamp(Math.Min(rect.Width, rect.Height) - 6, 8, 16);
                DrawIcon(sb, icon, new Rectangle(rect.Center.X - sz / 2, rect.Center.Y - sz / 2, sz, sz), st.Icon);
                return;
            }

            if (hasIcon && hasText)
            {
                int iconSz = Math.Clamp(rect.Height - 8, 9, 14);
                int gap = 4;
                float textW = f != null ? f.MeasureString(text!).X : 0f;
                float totalW = iconSz + gap + textW;
                int availW = rect.Width - padX * 2;
                int startX = totalW < availW
                    ? rect.X + (rect.Width - (int)MathF.Round(totalW)) / 2
                    : rect.X + padX;
                int iconY = rect.Y + (rect.Height - iconSz) / 2;
                DrawIcon(sb, icon, new Rectangle(startX, iconY, iconSz, iconSz), st.Icon);
                int tx = startX + iconSz + gap;
                int tw = Math.Max(4, rect.Right - padX - tx);
                DrawFittedText(sb, f, text, new Rectangle(tx, rect.Y, tw, rect.Height), st.Text, Alignment.CenterLeft);
                return;
            }

            if (hasText)
            {
                DrawFittedText(sb, f, text, new Rectangle(rect.X + padX, rect.Y, Math.Max(4, rect.Width - padX * 2), rect.Height), st.Text, Alignment.Center);
            }
        }

        public static void DrawCountPill(SpriteBatch sb, Rectangle rect, string countText, Color bg, Color border, Color fg, GUIFont? font = null)
        {
            if (rect.Width <= 4 || rect.Height <= 4 || string.IsNullOrEmpty(countText)) { return; }
            DrawPill(sb, rect, bg, border);
            DrawFittedText(sb, font ?? GUIStyle.SmallFont, countText, new Rectangle(rect.X + 3, rect.Y, Math.Max(2, rect.Width - 6), rect.Height), fg, Alignment.Center);
        }

        public static void DrawStatMeter(
            SpriteBatch sb,
            Rectangle rect,
            float ratio,
            Color fillColor,
            string? label = null,
            float reserveMarkerRatio = -1f,
            Color? reserveColor = null,
            GUIFont? font = null)
        {
            if (rect.Width <= 4 || rect.Height <= 4) { return; }
            DrawRoundedRect(sb, rect, XeUiPalette.SurfaceWell, XeUiPalette.BorderSubtle, Math.Min(5, rect.Height / 3));

            float clamped = Math.Clamp(ratio, 0f, 1f);
            if (clamped > 0.002f)
            {
                int innerW = Math.Max(4, (int)MathF.Round((rect.Width - 2) * clamped));
                var fillRect = new Rectangle(rect.X + 1, rect.Y + 1, Math.Min(rect.Width - 2, innerW), Math.Max(2, rect.Height - 2));
                DrawRoundedRect(sb, fillRect, fillColor, Color.Transparent, Math.Min(4, fillRect.Height / 3));
            }

            if (reserveMarkerRatio > 0.01f && reserveMarkerRatio < 0.99f)
            {
                XeUiIcons.EnsureInitialized(sb);
                float tickX = rect.X + 1f + (rect.Width - 4f) * Math.Clamp(reserveMarkerRatio, 0f, 1f);
                sb.Draw(XeUiIcons.Pixel, new Rectangle((int)MathF.Round(tickX), rect.Y + 1, 2, Math.Max(2, rect.Height - 2)), reserveColor ?? XeUiPalette.ReserveCoral);
            }

            if (!string.IsNullOrEmpty(label))
            {
                DrawFittedText(sb, font ?? GUIStyle.SmallFont, label, new Rectangle(rect.X + 4, rect.Y, Math.Max(4, rect.Width - 8), rect.Height), XeUiPalette.TextBright, Alignment.Center, shadow: true);
            }
        }

        public static void DrawToggleSwitch(SpriteBatch sb, Rectangle trackRect, bool isOn, bool isHovered, bool isEnabled = true)
        {
            if (trackRect.Width < 12 || trackRect.Height < 8) { return; }
            Color fill = !isEnabled
                ? XeUiPalette.SurfaceDisabled
                : (isOn ? XeUiPalette.SwitchTrackOn : XeUiPalette.SwitchTrackOff);
            Color border = !isEnabled
                ? XeUiPalette.BorderDisabled
                : (isHovered
                    ? XeUiPalette.BorderHover
                    : (isOn ? XeUiPalette.SwitchBorderOn : XeUiPalette.SwitchBorderOff));

            DrawPill(sb, trackRect, fill, border);

            int pad = Math.Max(2, trackRect.Height / 6);
            int knobSize = Math.Max(6, trackRect.Height - pad * 2);
            int knobX = isOn ? (trackRect.Right - pad - knobSize) : (trackRect.X + pad);
            int knobY = trackRect.Y + (trackRect.Height - knobSize) / 2;
            Color knobColor = !isEnabled
                ? XeUiPalette.TextDisabled
                : (isOn ? XeUiPalette.SwitchKnob : XeUiPalette.SwitchKnobOff);
            DrawCircle(sb, new Rectangle(knobX, knobY, knobSize, knobSize), knobColor);
        }

        public static void DrawCheckBox(SpriteBatch sb, Rectangle boxRect, bool isChecked, bool isHovered)
        {
            if (boxRect.Width < 6 || boxRect.Height < 6) { return; }
            if (isChecked)
            {
                var ready = XeUiPalette.GetTone(XeBadgeTone.Ready);
                DrawRoundedRect(sb, boxRect, ready.Fill, isHovered ? XeUiPalette.BorderHover : ready.Border, 3);
                int pad = Math.Max(1, boxRect.Width / 6);
                DrawIcon(sb, XeIconId.Check, new Rectangle(boxRect.X + pad, boxRect.Y + pad, Math.Max(4, boxRect.Width - pad * 2), Math.Max(4, boxRect.Height - pad * 2)), ready.Icon);
            }
            else
            {
                DrawRoundedRect(sb, boxRect, XeUiPalette.SurfaceWell, isHovered ? XeUiPalette.BorderHover : XeUiPalette.BorderDefault, 3);
            }
        }

        public static void DrawInlineAlert(SpriteBatch sb, Rectangle rect, XeBadgeTone tone, XeIconId icon, string? text, GUIFont? font = null)
        {
            if (rect.Width <= 6 || rect.Height <= 4) { return; }
            var st = XeUiPalette.GetTone(tone);
            DrawRoundedRect(sb, rect, XeUiPalette.WithAlpha(st.Fill, 0.72f), XeUiPalette.WithAlpha(st.Border, 0.65f), 4);

            // Crisp left semantic accent bar
            XeUiIcons.EnsureInitialized(sb);
            sb.Draw(XeUiIcons.Pixel, new Rectangle(rect.X + 2, rect.Y + 3, 3, Math.Max(2, rect.Height - 6)), st.Border);

            int textLeft = rect.X + 9;
            if (icon != XeIconId.None)
            {
                int iconSz = Math.Clamp(rect.Height - 8, 10, 15);
                DrawIcon(sb, icon, new Rectangle(textLeft, rect.Y + (rect.Height - iconSz) / 2, iconSz, iconSz), st.Icon);
                textLeft += iconSz + 6;
            }

            if (!string.IsNullOrEmpty(text))
            {
                int textW = Math.Max(4, rect.Right - 6 - textLeft);
                DrawFittedText(sb, font ?? GUIStyle.SmallFont, text, new Rectangle(textLeft, rect.Y, textW, rect.Height), tone == XeBadgeTone.Neutral ? XeUiPalette.TextDim : st.Text, Alignment.CenterLeft);
            }
        }
    }
}
#endif
