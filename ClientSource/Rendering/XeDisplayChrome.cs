#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

using XenoEnergistics.UI;
namespace XenoEnergistics.Rendering
{
    /// <summary>
    /// Zero-GC vanilla Barotrauma-style display drawing primitives (matte steel bezels,
    /// flat 1px borders, solid beveled progress bars, smooth round indicator LEDs, and sharp charts).
    /// </summary>
    internal static class XeDisplayChrome
    {
        private const int CircleTexSize = 24;
        private const int BevelTexHeight = 16;

        private static GraphicsDevice? _device;
        private static Texture2D? _pixel;
        private static Texture2D? _circle;
        private static Texture2D? _vBevel;

        private static float ClampDepth(float depth) => Math.Clamp(depth, 0.001f, 0.999f);

        private static bool EnsureTextures(SpriteBatch sb)
        {
            var dev = sb.GraphicsDevice;
            if (dev == null || dev.IsDisposed)
            {
                return false;
            }

            if (ReferenceEquals(_device, dev) &&
                _pixel != null && !_pixel.IsDisposed &&
                _circle != null && !_circle.IsDisposed &&
                _vBevel != null && !_vBevel.IsDisposed)
            {
                return true;
            }

            DisposeTextures();
            _device = dev;

            try
            {
                _pixel = CreateSolidPixel(dev);
                _circle = CreateCircle(dev, CircleTexSize);
                _vBevel = CreateVerticalBevel(dev, BevelTexHeight);
                return true;
            }
            catch
            {
                DisposeTextures();
                return false;
            }
        }

        public static void Reset()
        {
            DisposeTextures();
        }

        private static void DisposeTextures()
        {
            _pixel?.Dispose();
            _circle?.Dispose();
            _vBevel?.Dispose();

            _pixel = null;
            _circle = null;
            _vBevel = null;
            _device = null;
        }

        private static Color PremulWhite(float alpha)
        {
            byte v = (byte)Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255);
            return new Color(v, v, v, v); // xe-color-ok: premultiplied white alpha scalar
        }

        private static Texture2D CreateSolidPixel(GraphicsDevice dev)
        {
            var tex = new Texture2D(dev, 1, 1);
            tex.SetData(new[] { Color.White });
            return tex;
        }

        private static Texture2D CreateCircle(GraphicsDevice dev, int size)
        {
            var tex = new Texture2D(dev, size, size);
            var pixels = new Color[size * size];
            float half = size * 0.5f;
            float radius = half - 1.0f;
            const int samples = 4;
            const float invSamples = 1f / samples;
            const float invTotal = 1f / (samples * samples);

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float accum = 0f;
                    for (int sy = 0; sy < samples; sy++)
                    {
                        float py = (y + (sy + 0.5f) * invSamples) - half;
                        for (int sx = 0; sx < samples; sx++)
                        {
                            float px = (x + (sx + 0.5f) * invSamples) - half;
                            if (px * px + py * py <= radius * radius)
                            {
                                accum += 1f;
                            }
                        }
                    }
                    pixels[y * size + x] = PremulWhite(accum * invTotal);
                }
            }

            tex.SetData(pixels);
            return tex;
        }

        private static Texture2D CreateVerticalBevel(GraphicsDevice dev, int height)
        {
            var tex = new Texture2D(dev, 1, height);
            var pixels = new Color[height];
            for (int y = 0; y < height; y++)
            {
                float t = 1f - (y / (float)Math.Max(1, height - 1));
                pixels[y] = PremulWhite(0.22f * t);
            }
            tex.SetData(pixels);
            return tex;
        }

        private static void DrawTexRect(SpriteBatch sb, Texture2D tex, Vector2 pos, Vector2 size, Color color, float depth)
        {
            DrawTexRect(sb, tex, null, pos, size, color, depth);
        }

        private static void DrawTexRect(SpriteBatch sb, Texture2D tex, Rectangle? srcRect, Vector2 pos, Vector2 size, Color color, float depth)
        {
            if (tex == null || tex.IsDisposed || size.X <= 0.05f || size.Y <= 0.05f || tex.Width <= 0 || tex.Height <= 0) { return; }
            int sw = srcRect?.Width ?? tex.Width;
            int sh = srcRect?.Height ?? tex.Height;
            if (sw <= 0 || sh <= 0) { return; }
            sb.Draw(
                tex,
                pos,
                srcRect,
                color,
                0f,
                Vector2.Zero,
                new Vector2(size.X / sw, size.Y / sh),
                SpriteEffects.None,
                ClampDepth(depth));
        }

        public static bool TryResolveDisplayPanelSprite(out Texture2D? texture, out Rectangle sourceRect)
        {
            texture = null;
            sourceRect = Rectangle.Empty;
            if (ItemPrefab.Prefabs == null ||
                !ItemPrefab.Prefabs.TryGet("xe_display_panel".ToIdentifier(), out ItemPrefab? prefab) ||
                !XenoEnergistics.UI.XeRuleIconHelper.IsSpriteDrawable(prefab?.Sprite))
            {
                return false;
            }

            Texture2D? tex = prefab!.Sprite!.Texture;
            if (tex == null || tex.IsDisposed) { return false; }

            texture = tex;
            sourceRect = prefab.Sprite.SourceRect;
            return sourceRect.Width >= 24 && sourceRect.Height >= 24;
        }

        /// <summary>
        /// Renders the 1x1 mitered dark-gunmetal monitor bezel from XeSprites.png as a seamless 9-slice shell,
        /// preserving crisp 1:1 corner bevels for both 1x1 units and merged WxH walls.
        /// </summary>
        public static void DrawSpriteNineSliceBezel(
            SpriteBatch sb,
            Texture2D tex,
            Rectangle src,
            Vector2 pos,
            Vector2 size,
            Color screenBg,
            Color tint,
            int borderSrcPx,
            float borderDstPx,
            float depth)
        {
            if (tex == null || tex.IsDisposed || size.X <= 8f || size.Y <= 8f) { return; }

            int bSrcX = Math.Clamp(borderSrcPx, 2, src.Width / 3);
            int bSrcY = Math.Clamp(borderSrcPx, 2, src.Height / 3);
            int midSrcW = Math.Max(1, src.Width - bSrcX * 2);
            int midSrcH = Math.Max(1, src.Height - bSrcY * 2);

            float bDst = Math.Clamp(borderDstPx, 3f, MathF.Min(size.X, size.Y) * 0.35f);
            float midDstW = MathF.Max(1f, size.X - bDst * 2f);
            float midDstH = MathF.Max(1f, size.Y - bDst * 2f);

            float outerDepth = depth + 0.0005f;
            float innerDepth = depth + 0.00025f;

            // 4 corners (no stretch on corner bevel proportions)
            DrawTexRect(sb, tex, new Rectangle(src.X, src.Y, bSrcX, bSrcY), pos, new Vector2(bDst, bDst), tint, outerDepth);
            DrawTexRect(sb, tex, new Rectangle(src.Right - bSrcX, src.Y, bSrcX, bSrcY), new Vector2(pos.X + size.X - bDst, pos.Y), new Vector2(bDst, bDst), tint, outerDepth);
            DrawTexRect(sb, tex, new Rectangle(src.X, src.Bottom - bSrcY, bSrcX, bSrcY), new Vector2(pos.X, pos.Y + size.Y - bDst), new Vector2(bDst, bDst), tint, outerDepth);
            DrawTexRect(sb, tex, new Rectangle(src.Right - bSrcX, src.Bottom - bSrcY, bSrcX, bSrcY), new Vector2(pos.X + size.X - bDst, pos.Y + size.Y - bDst), new Vector2(bDst, bDst), tint, outerDepth);

            // 4 edges (stretched along 1 axis with tiny overlap to avoid subpixel seams)
            DrawTexRect(sb, tex, new Rectangle(src.X + bSrcX, src.Y, midSrcW, bSrcY), new Vector2(pos.X + bDst - 0.2f, pos.Y), new Vector2(midDstW + 0.4f, bDst), tint, outerDepth);
            DrawTexRect(sb, tex, new Rectangle(src.X + bSrcX, src.Bottom - bSrcY, midSrcW, bSrcY), new Vector2(pos.X + bDst - 0.2f, pos.Y + size.Y - bDst), new Vector2(midDstW + 0.4f, bDst), tint, outerDepth);
            DrawTexRect(sb, tex, new Rectangle(src.X, src.Y + bSrcY, bSrcX, midSrcH), new Vector2(pos.X, pos.Y + bDst - 0.2f), new Vector2(bDst, midDstH + 0.4f), tint, outerDepth);
            DrawTexRect(sb, tex, new Rectangle(src.Right - bSrcX, src.Y + bSrcY, bSrcX, midSrcH), new Vector2(pos.X + size.X - bDst, pos.Y + bDst - 0.2f), new Vector2(bDst, midDstH + 0.4f), tint, outerDepth);

            // Recessed inner screen glass cavity
            Vector2 innerPos = pos + new Vector2(bDst, bDst);
            Vector2 innerSize = new Vector2(midDstW, midDstH);
            DrawRect(sb, innerPos, innerSize, screenBg, innerDepth);
        }

        public static void DrawRect(SpriteBatch sb, Vector2 pos, Vector2 size, Color color, float depth)
        {
            if (size.X <= 0.05f || size.Y <= 0.05f || color.A == 0) { return; }
            if (EnsureTextures(sb) && _pixel != null)
            {
                DrawTexRect(sb, _pixel, pos, size, color, depth);
            }
            else
            {
                GUI.DrawRectangle(sb, pos, size, color, isFilled: true, depth: ClampDepth(depth));
            }
        }

        public static void DrawRectBorder(SpriteBatch sb, Vector2 pos, Vector2 size, Color color, float thickness, float depth)
        {
            if (size.X <= 0.5f || size.Y <= 0.5f || thickness <= 0.1f || color.A == 0) { return; }
            if (!EnsureTextures(sb) || _pixel == null)
            {
                GUI.DrawRectangle(sb, pos, size, color, isFilled: false, depth: ClampDepth(depth), thickness: thickness);
                return;
            }

            float t = MathF.Min(thickness, MathF.Min(size.X, size.Y) * 0.45f);
            float midH = MathF.Max(0f, size.Y - t * 2f);
            DrawTexRect(sb, _pixel, pos, new Vector2(size.X, t), color, depth);
            DrawTexRect(sb, _pixel, new Vector2(pos.X, pos.Y + size.Y - t), new Vector2(size.X, t), color, depth);
            if (midH > 0.05f)
            {
                DrawTexRect(sb, _pixel, new Vector2(pos.X, pos.Y + t), new Vector2(t, midH), color, depth);
                DrawTexRect(sb, _pixel, new Vector2(pos.X + size.X - t, pos.Y + t), new Vector2(t, midH), color, depth);
            }
        }

        public static void DrawMonitorBezel(
            SpriteBatch sb,
            Vector2 pos,
            Vector2 size,
            Color bezelBg,
            Color screenBg,
            Color borderClr,
            float pad,
            float depth)
        {
            if (size.X <= 4f || size.Y <= 4f) { return; }

            // Outer matte steel bezel
            DrawRect(sb, pos, size, bezelBg, depth + 0.0006f);
            DrawRect(sb, pos + new Vector2(1f, 1f), new Vector2(MathF.Max(1f, size.X - 2f), 1f), Color.White * 0.07f, depth + 0.0005f);
            DrawRect(sb, pos + new Vector2(1f, 1f), new Vector2(1f, MathF.Max(1f, size.Y - 2f)), Color.White * 0.07f, depth + 0.0005f);
            DrawRect(sb, new Vector2(pos.X + 1f, pos.Y + size.Y - 2f), new Vector2(MathF.Max(1f, size.X - 2f), 1f), Color.Black * 0.55f, depth + 0.0005f);
            DrawRect(sb, new Vector2(pos.X + size.X - 2f, pos.Y + 1f), new Vector2(1f, MathF.Max(1f, size.Y - 2f)), Color.Black * 0.55f, depth + 0.0005f);
            DrawRectBorder(sb, pos, size, borderClr * 0.85f, 1f, depth + 0.0004f);

            // Recessed inner screen cavity
            float innerW = size.X - pad * 2f;
            float innerH = size.Y - pad * 2f;
            if (innerW > 2f && innerH > 2f)
            {
                Vector2 scrPos = pos + new Vector2(pad, pad);
                Vector2 scrSize = new Vector2(innerW, innerH);
                DrawRect(sb, scrPos, scrSize, screenBg, depth + 0.0003f);
                DrawRect(sb, scrPos, new Vector2(scrSize.X, 1f), Color.Black * 0.72f, depth + 0.0002f);
                DrawRect(sb, scrPos, new Vector2(1f, scrSize.Y), Color.Black * 0.72f, depth + 0.0002f);
                DrawRect(sb, new Vector2(scrPos.X, scrPos.Y + scrSize.Y - 1f), new Vector2(scrSize.X, 1f), borderClr * 0.35f, depth + 0.0002f);
                DrawRect(sb, new Vector2(scrPos.X + scrSize.X - 1f, scrPos.Y), new Vector2(1f, scrSize.Y), borderClr * 0.35f, depth + 0.0002f);
            }
        }

        public static void DrawCellPanel(SpriteBatch sb, Vector2 pos, Vector2 size, Color bgClr, Color borderClr, float depth)
        {
            if (size.X <= 1f || size.Y <= 1f) { return; }
            DrawRect(sb, pos, size, bgClr, depth + 0.0002f);
            DrawRectBorder(sb, pos, size, borderClr, 1f, depth + 0.0001f);
        }

        public static void DrawHeaderBand(SpriteBatch sb, Vector2 pos, float width, float height, Color bgClr, Color dividerClr, float depth)
        {
            if (width <= 2f || height <= 2f) { return; }
            DrawRect(sb, pos, new Vector2(width, height), bgClr, depth + 0.0002f);
            DrawRect(sb, new Vector2(pos.X, pos.Y + height - 1f), new Vector2(width, 1f), dividerClr, depth + 0.0001f);
        }

        public static void DrawFlatBadge(SpriteBatch sb, Vector2 pos, Vector2 size, Color bgClr, Color borderClr, float depth)
        {
            if (size.X <= 1f || size.Y <= 1f) { return; }
            DrawRect(sb, pos, size, bgClr, depth + 0.0002f);
            DrawRectBorder(sb, pos, size, borderClr, 1f, depth + 0.0001f);
        }

        public static void DrawIndicatorDot(SpriteBatch sb, Vector2 center, float radius, Color color, float depth)
        {
            if (radius <= 0.4f) { return; }
            if (EnsureTextures(sb) && _circle != null)
            {
                float rimR = radius + 0.9f;
                DrawTexRect(sb, _circle, center - new Vector2(rimR), new Vector2(rimR * 2f), Color.Black * 0.72f, depth + 0.0002f);
                DrawTexRect(sb, _circle, center - new Vector2(radius), new Vector2(radius * 2f), color, depth + 0.0001f);
                float glintR = MathF.Max(0.75f, radius * 0.38f);
                Vector2 glintCenter = center - new Vector2(radius * 0.28f, radius * 0.28f);
                DrawTexRect(sb, _circle, glintCenter - new Vector2(glintR), new Vector2(glintR * 2f), Color.White * 0.32f, depth);
            }
            else
            {
                DrawRect(sb, center - new Vector2(radius), new Vector2(radius * 2f), color, depth);
            }
        }

        public static void DrawVanillaBar(
            SpriteBatch sb,
            Vector2 pos,
            Vector2 size,
            float ratio,
            Color fillClr,
            Color trackBg,
            Color borderClr,
            float depth)
        {
            if (size.X <= 4f || size.Y <= 1.5f) { return; }
            float clampedRatio = Math.Clamp(ratio, 0f, 1f);
            bool ready = EnsureTextures(sb);

            DrawRect(sb, pos, size, trackBg, depth + 0.0004f);
            DrawRectBorder(sb, pos, size, borderClr * 0.70f, 1f, depth + 0.0003f);

            float inset = size.Y >= 5f ? 1f : 0.5f;
            float innerX = pos.X + inset;
            float innerY = pos.Y + inset;
            float innerW = MathF.Max(1f, size.X - inset * 2f);
            float innerH = MathF.Max(1f, size.Y - inset * 2f);
            float fillW = innerW * clampedRatio;

            if (fillW > 0.5f)
            {
                DrawRect(sb, new Vector2(innerX, innerY), new Vector2(fillW, innerH), fillClr, depth + 0.0002f);
                if (ready && _vBevel != null && innerH >= 3f)
                {
                    DrawTexRect(sb, _vBevel, new Vector2(innerX, innerY), new Vector2(fillW, innerH * 0.55f), Color.White * 0.14f, depth + 0.0001f);
                }
            }
        }

        public static void DrawVanillaChart(
            SpriteBatch sb,
            Vector2 plotPos,
            Vector2 plotSize,
            IReadOnlyList<int>? hist,
            Color lineClr,
            Color borderClr,
            float depth)
        {
            if (plotSize.X <= 4f || plotSize.Y <= 4f) { return; }
            bool ready = EnsureTextures(sb);

            DrawRect(sb, plotPos, plotSize, XeUiPalette.PanelDeep, depth + 0.00045f);
            DrawRectBorder(sb, plotPos, plotSize, borderClr * 0.65f, 1f, depth + 0.00035f);

            if (ready && _pixel != null && plotSize.X >= 18f && plotSize.Y >= 14f)
            {
                Color gridClr = XeUiPalette.ChartGrid;
                for (int g = 1; g <= 3; g++)
                {
                    float gy = plotPos.Y + plotSize.Y * (g / 4f);
                    DrawTexRect(sb, _pixel, new Vector2(plotPos.X + 1f, gy), new Vector2(plotSize.X - 2f, 1f), gridClr, depth + 0.0003f);
                }
                for (int g = 1; g <= 4; g++)
                {
                    float gx = plotPos.X + plotSize.X * (g / 5f);
                    DrawTexRect(sb, _pixel, new Vector2(gx, plotPos.Y + 1f), new Vector2(1f, plotSize.Y - 2f), gridClr, depth + 0.0003f);
                }
            }

            if (hist == null || hist.Count < 2) { return; }

            int minV = int.MaxValue;
            int maxV = int.MinValue;
            for (int i = 0; i < hist.Count; i++)
            {
                if (hist[i] < minV) minV = hist[i];
                if (hist[i] > maxV) maxV = hist[i];
            }

            int span = Math.Max(1, maxV - minV);
            const float padX = 3f;
            const float padY = 3f;
            float innerW = MathF.Max(2f, plotSize.X - padX * 2f);
            float innerH = MathF.Max(2f, plotSize.Y - padY * 2f);
            float stepX = innerW / Math.Max(1, hist.Count - 1);
            float bottomY = plotPos.Y + plotSize.Y - 1f;
            float lineW = plotSize.Y >= 50f ? 2.0f : 1.5f;

            Vector2 lastPt = Vector2.Zero;
            for (int i = 1; i < hist.Count; i++)
            {
                float x0 = plotPos.X + padX + (i - 1) * stepX;
                float x1 = plotPos.X + padX + i * stepX;
                float y0 = plotPos.Y + padY + innerH - ((hist[i - 1] - minV) / (float)span) * innerH;
                float y1 = plotPos.Y + padY + innerH - ((hist[i] - minV) / (float)span) * innerH;

                if (ready && _pixel != null)
                {
                    float midY = (y0 + y1) * 0.5f;
                    float fillH = MathF.Max(0f, bottomY - midY);
                    if (fillH > 0.5f)
                    {
                        DrawTexRect(sb, _pixel, new Vector2(x0, midY), new Vector2(stepX + 0.5f, fillH), lineClr * 0.12f, depth + 0.00022f);
                    }
                }

                Vector2 p0 = new Vector2(x0, y0);
                Vector2 p1 = new Vector2(x1, y1);
                GUI.DrawLine(sb, p0, p1, lineClr, depth: ClampDepth(depth + 0.0001f), width: lineW);
                lastPt = p1;
            }

            if (lastPt != Vector2.Zero && plotSize.Y >= 12f)
            {
                DrawIndicatorDot(sb, lastPt, plotSize.Y >= 40f ? 2.8f : 2.0f, lineClr, depth);
            }
        }
    }
}
#endif
