#if CLIENT
using System;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

using XenoEnergistics.UI;
namespace XenoEnergistics.Rendering
{
    /// <summary>
    /// Shared world-space highlight and cursor hint-pill renderer.
    /// Uses interpolated DrawPosition + Item.RotationRad so rotated/flipped cabinets
    /// and moving submarines align accurately without mutating vanilla ExternalHighlight.
    /// </summary>
    public static class XeWorldOverlayHelper
    {
        public static Rectangle DrawItemWorldHighlight(
            SpriteBatch spriteBatch,
            Camera cam,
            Item item,
            Color color,
            float thickness = 2.5f,
            bool cornerBrackets = true,
            float fillAlpha = 0.08f)
        {
            if (spriteBatch == null || cam == null || item == null || item.Removed)
            {
                return Rectangle.Empty;
            }

            float halfW = item.Rect.Width > 4 ? item.Rect.Width * 0.5f : 24f;
            float halfH = item.Rect.Height > 4 ? item.Rect.Height * 0.5f : 24f;
            Vector2 center = item.DrawPosition;
            float angle = -item.RotationRad;
            float cos = MathF.Cos(angle);
            float sin = MathF.Sin(angle);

            Vector2 Rotate(float lx, float ly) => new(
                center.X + lx * cos - ly * sin,
                center.Y + lx * sin + ly * cos);

            Vector2 s0 = cam.WorldToScreen(Rotate(-halfW, halfH));
            Vector2 s1 = cam.WorldToScreen(Rotate(halfW, halfH));
            Vector2 s2 = cam.WorldToScreen(Rotate(halfW, -halfH));
            Vector2 s3 = cam.WorldToScreen(Rotate(-halfW, -halfH));

            float minX = MathF.Min(MathF.Min(s0.X, s1.X), MathF.Min(s2.X, s3.X));
            float maxX = MathF.Max(MathF.Max(s0.X, s1.X), MathF.Max(s2.X, s3.X));
            float minY = MathF.Min(MathF.Min(s0.Y, s1.Y), MathF.Min(s2.Y, s3.Y));
            float maxY = MathF.Max(MathF.Max(s0.Y, s1.Y), MathF.Max(s2.Y, s3.Y));
            var screenBounds = new Rectangle(
                (int)MathF.Floor(minX),
                (int)MathF.Floor(minY),
                Math.Max(8, (int)MathF.Ceiling(maxX - minX)),
                Math.Max(8, (int)MathF.Ceiling(maxY - minY)));

            if (fillAlpha > 0.001f && MathF.Abs(item.RotationRad) < 0.01f)
            {
                GUI.DrawRectangle(spriteBatch, screenBounds, color * fillAlpha, isFilled: true);
            }

            if (cornerBrackets)
            {
                DrawCornerBracket(spriteBatch, s0, s1, s3, color, thickness);
                DrawCornerBracket(spriteBatch, s1, s0, s2, color, thickness);
                DrawCornerBracket(spriteBatch, s2, s1, s3, color, thickness);
                DrawCornerBracket(spriteBatch, s3, s2, s0, color, thickness);
            }
            else
            {
                GUI.DrawLine(spriteBatch, s0, s1, color, width: thickness);
                GUI.DrawLine(spriteBatch, s1, s2, color, width: thickness);
                GUI.DrawLine(spriteBatch, s2, s3, color, width: thickness);
                GUI.DrawLine(spriteBatch, s3, s0, color, width: thickness);
            }

            return screenBounds;
        }

        private static void DrawCornerBracket(
            SpriteBatch sb,
            Vector2 corner,
            Vector2 adjA,
            Vector2 adjB,
            Color color,
            float thickness)
        {
            Vector2 dA = adjA - corner;
            Vector2 dB = adjB - corner;
            float lenA = dA.Length();
            float lenB = dB.Length();
            if (lenA < 1f || lenB < 1f) { return; }

            float segA = Math.Clamp(lenA * 0.28f, 6f, 22f);
            float segB = Math.Clamp(lenB * 0.28f, 6f, 22f);
            GUI.DrawLine(sb, corner, corner + (dA / lenA) * segA, color, width: thickness);
            GUI.DrawLine(sb, corner, corner + (dB / lenB) * segB, color, width: thickness);
        }

        public static void DrawWorldRect(
            SpriteBatch spriteBatch,
            Camera cam,
            Rectangle worldRect,
            Color borderColor,
            float thickness = 2f,
            Color? fillColor = null)
        {
            if (spriteBatch == null || cam == null || worldRect.Width <= 0 || worldRect.Height <= 0)
            {
                return;
            }
            Vector2 tl = cam.WorldToScreen(new Vector2(worldRect.X, worldRect.Y));
            Vector2 br = cam.WorldToScreen(new Vector2(worldRect.Right, worldRect.Y - worldRect.Height));
            var r = new Rectangle(
                (int)MathF.Floor(MathF.Min(tl.X, br.X)),
                (int)MathF.Floor(MathF.Min(tl.Y, br.Y)),
                Math.Max(2, (int)MathF.Ceiling(MathF.Abs(br.X - tl.X))),
                Math.Max(2, (int)MathF.Ceiling(MathF.Abs(br.Y - tl.Y))));
            if (fillColor.HasValue)
            {
                GUI.DrawRectangle(spriteBatch, r, fillColor.Value, isFilled: true);
            }
            GUI.DrawRectangle(spriteBatch, r, borderColor, isFilled: false, thickness: thickness);
        }

        public static void DrawCursorHintPill(
            SpriteBatch spriteBatch,
            Vector2 cursorScreen,
            string text,
            Color textColor,
            Color? borderColor = null)
        {
            if (spriteBatch == null || string.IsNullOrEmpty(text)) { return; }
            var font = GUIStyle.SmallFont ?? GUIStyle.Font;
            if (font == null) { return; }

            Vector2 size = font.MeasureString(text);
            int padX = 8;
            int padY = 4;
            int pillW = (int)MathF.Ceiling(size.X) + padX * 2;
            int pillH = (int)MathF.Ceiling(size.Y) + padY * 2;
            int sw = Math.Max(100, GameMain.GraphicsWidth);
            int sh = Math.Max(100, GameMain.GraphicsHeight);

            float x = cursorScreen.X + 18f;
            float y = cursorScreen.Y + 18f;
            if (x + pillW + 8f > sw) { x = Math.Max(8f, cursorScreen.X - pillW - 14f); }
            if (y + pillH + 8f > sh) { y = Math.Max(8f, cursorScreen.Y - pillH - 14f); }
            x = Math.Clamp(x, 8f, Math.Max(8f, sw - pillW - 8f));
            y = Math.Clamp(y, 8f, Math.Max(8f, sh - pillH - 8f));

            var pill = new Rectangle((int)MathF.Round(x), (int)MathF.Round(y), pillW, pillH);
            GUI.DrawRectangle(spriteBatch, pill, XeUiPalette.WithAlpha(XeUiPalette.PanelScreen, 228), isFilled: true);
            GUI.DrawRectangle(spriteBatch, pill, (borderColor ?? textColor) * 0.72f, isFilled: false, thickness: 1f);
            font.DrawString(spriteBatch, text, new Vector2(pill.X + padX, pill.Y + padY), textColor);
        }
    }
}
#endif
