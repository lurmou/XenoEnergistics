#if CLIENT
using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace XenoEnergistics.UI.Chrome
{
    public enum XeIconId : byte
    {
        None = 0,
        Check = 1,
        Cross = 2,
        Plus = 3,
        Minus = 4,
        Bolt = 5,
        Warn = 6,
        Gear = 7,
        Eye = 8,
        Star = 9,
        Lock = 10,
        Unlock = 11,
        Disc = 12,
        Wifi = 13,
        Shield = 14,
        Box = 15,
        Wrench = 16,
        Refresh = 17,
        Pause = 18,
        Info = 19,
        Grid = 20,
        List = 21
    }

    /// <summary>
    /// Procedural SDF-antialiased 32x32 UI vector icon atlas &amp; 9-slice rounded chrome generator.
    /// Generates straight-alpha Texture2Ds lazily on GraphicsDevice with 4x4 MSAA supersampling
    /// so every frame draws with zero allocations and zero external PNG asset dependencies.
    /// </summary>
    public static class XeUiIcons
    {
        private const int IconSize = 32;
        private const int ChromeSize = 24;
        private const int MsaaSamples = 4;

        private static GraphicsDevice? _device;
        private static Texture2D? _pixel;
        private static Texture2D? _roundFill;
        private static Texture2D? _roundBorder;
        private static Texture2D? _circle;
        private static Texture2D? _circleRing;
        private static readonly Dictionary<XeIconId, Texture2D> Icons = new();

        public static Texture2D Pixel => _pixel!;
        public static Texture2D RoundFill => _roundFill!;
        public static Texture2D RoundBorder => _roundBorder!;
        public static Texture2D Circle => _circle!;
        public static Texture2D CircleRing => _circleRing!;

        public static void EnsureInitialized(SpriteBatch sb)
        {
            var gd = sb?.GraphicsDevice;
            if (gd == null) { return; }

            if (_device == gd && _pixel != null && !_pixel.IsDisposed && _roundFill != null && !_roundFill.IsDisposed)
            {
                return;
            }

            DisposeTextures();
            _device = gd;

            _pixel = new Texture2D(gd, 1, 1);
            _pixel.SetData(new[] { Color.White });

            _roundFill = BuildSdfTexture(gd, ChromeSize, (x, y) => SdRoundedBox(x - 12f, y - 12f, 11.2f, 11.2f, 5.5f));
            _roundBorder = BuildSdfTexture(gd, ChromeSize, (x, y) => MathF.Abs(SdRoundedBox(x - 12f, y - 12f, 10.6f, 10.6f, 5.1f)) - 0.85f);
            _circle = BuildSdfTexture(gd, IconSize, (x, y) => SdCircle(x, y, 16f, 16f, 14.0f));
            _circleRing = BuildSdfTexture(gd, IconSize, (x, y) => MathF.Abs(SdCircle(x, y, 16f, 16f, 12.2f)) - 1.5f);

            for (int i = 1; i <= (int)XeIconId.List; i++)
            {
                var id = (XeIconId)i;
                Icons[id] = BuildSdfTexture(gd, IconSize, (x, y) => EvaluateIconSdf(id, x, y));
            }
        }

        public static Texture2D? GetIcon(XeIconId id)
        {
            if (id == XeIconId.None) { return null; }
            return Icons.TryGetValue(id, out var tex) && !tex.IsDisposed ? tex : null;
        }

        private static void DisposeTextures()
        {
            _pixel?.Dispose();
            _roundFill?.Dispose();
            _roundBorder?.Dispose();
            _circle?.Dispose();
            _circleRing?.Dispose();
            foreach (var kv in Icons)
            {
                kv.Value?.Dispose();
            }
            Icons.Clear();
            _pixel = null;
            _roundFill = null;
            _roundBorder = null;
            _circle = null;
            _circleRing = null;
        }

        private static Texture2D BuildSdfTexture(GraphicsDevice gd, int size, Func<float, float, float> sdf)
        {
            var pixels = new Color[size * size];
            const float invSamples = 1f / (MsaaSamples * MsaaSamples);
            const float step = 1f / MsaaSamples;

            for (int py = 0; py < size; py++)
            {
                for (int px = 0; px < size; px++)
                {
                    float cov = 0f;
                    for (int sy = 0; sy < MsaaSamples; sy++)
                    {
                        float fy = py + (sy + 0.5f) * step;
                        for (int sx = 0; sx < MsaaSamples; sx++)
                        {
                            float fx = px + (sx + 0.5f) * step;
                            float d = sdf(fx, fy);
                            cov += Math.Clamp(0.5f - d, 0f, 1f);
                        }
                    }
                    float alpha = Math.Clamp(cov * invSamples, 0f, 1f);
                    byte a = (byte)Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255);
                    // Straight (non-premultiplied) alpha required by Barotrauma's SpriteBatch default BlendState.NonPremultiplied
                    pixels[py * size + px] = new Color((byte)255, (byte)255, (byte)255, a);
                }
            }

            var tex = new Texture2D(gd, size, size);
            tex.SetData(pixels);
            return tex;
        }

        private static float EvaluateIconSdf(XeIconId id, float x, float y) => id switch
        {
            XeIconId.Check => MathF.Min(
                SdSegment(x, y, 7.0f, 16.5f, 13.2f, 22.8f, 2.25f),
                SdSegment(x, y, 13.2f, 22.8f, 25.2f, 9.2f, 2.25f)),

            XeIconId.Cross => MathF.Min(
                SdSegment(x, y, 8.2f, 8.2f, 23.8f, 23.8f, 2.2f),
                SdSegment(x, y, 23.8f, 8.2f, 8.2f, 23.8f, 2.2f)),

            XeIconId.Plus => MathF.Min(
                SdSegment(x, y, 7.0f, 16.0f, 25.0f, 16.0f, 2.2f),
                SdSegment(x, y, 16.0f, 7.0f, 16.0f, 25.0f, 2.2f)),

            XeIconId.Minus => SdSegment(x, y, 7.0f, 16.0f, 25.0f, 16.0f, 2.2f),

            XeIconId.Bolt => MathF.Min(
                SdTriangle(x, y, new Vector2(18.5f, 4.0f), new Vector2(8.2f, 17.4f), new Vector2(16.8f, 17.4f)),
                SdTriangle(x, y, new Vector2(15.2f, 14.6f), new Vector2(23.8f, 14.6f), new Vector2(13.5f, 28.0f))) - 0.55f,

            XeIconId.Warn => MathF.Min(
                MathF.Abs(SdTriangle(x, y, new Vector2(16f, 5.0f), new Vector2(27.2f, 25.8f), new Vector2(4.8f, 25.8f))) - 1.55f,
                MathF.Min(
                    SdSegment(x, y, 16f, 12.0f, 16f, 18.6f, 1.55f),
                    SdCircle(x, y, 16f, 22.4f, 1.65f))),

            XeIconId.Gear => EvaluateGearSdf(x, y),
            XeIconId.Eye => EvaluateEyeSdf(x, y),
            XeIconId.Star => EvaluateStarSdf(x, y),
            XeIconId.Lock => EvaluateLockSdf(x, y, unlocked: false),
            XeIconId.Unlock => EvaluateLockSdf(x, y, unlocked: true),
            XeIconId.Disc => EvaluateDiscSdf(x, y),
            XeIconId.Wifi => EvaluateWifiSdf(x, y),
            XeIconId.Shield => EvaluateShieldSdf(x, y),
            XeIconId.Box => EvaluateBoxSdf(x, y),
            XeIconId.Wrench => EvaluateWrenchSdf(x, y),
            XeIconId.Refresh => EvaluateRefreshSdf(x, y),

            XeIconId.Pause => MathF.Min(
                SdRoundedBox(x - 11.2f, y - 16f, 2.6f, 8.6f, 1.3f),
                SdRoundedBox(x - 20.8f, y - 16f, 2.6f, 8.6f, 1.3f)),

            XeIconId.Info => MathF.Min(
                MathF.Abs(SdCircle(x, y, 16f, 16f, 11.2f)) - 1.65f,
                MathF.Min(
                    SdCircle(x, y, 16f, 10.6f, 1.7f),
                    SdSegment(x, y, 16f, 14.6f, 16f, 22.2f, 1.7f))),

            XeIconId.Grid => MathF.Min(
                MathF.Min(
                    SdRoundedBox(x - 10.5f, y - 10.5f, 4.0f, 4.0f, 1.2f),
                    SdRoundedBox(x - 21.5f, y - 10.5f, 4.0f, 4.0f, 1.2f)),
                MathF.Min(
                    SdRoundedBox(x - 10.5f, y - 21.5f, 4.0f, 4.0f, 1.2f),
                    SdRoundedBox(x - 21.5f, y - 21.5f, 4.0f, 4.0f, 1.2f))),

            XeIconId.List => MathF.Min(
                MathF.Min(
                    MathF.Min(SdCircle(x, y, 7.8f, 9.0f, 1.9f), SdSegment(x, y, 13.0f, 9.0f, 25.0f, 9.0f, 1.6f)),
                    MathF.Min(SdCircle(x, y, 7.8f, 16.0f, 1.9f), SdSegment(x, y, 13.0f, 16.0f, 25.0f, 16.0f, 1.6f))),
                MathF.Min(SdCircle(x, y, 7.8f, 23.0f, 1.9f), SdSegment(x, y, 13.0f, 23.0f, 25.0f, 23.0f, 1.6f))),

            _ => 10f
        };

        private static float EvaluateGearSdf(float x, float y)
        {
            float ring = MathF.Max(SdCircle(x, y, 16f, 16f, 8.6f), -SdCircle(x, y, 16f, 16f, 4.0f));
            float teeth = 10f;
            for (int i = 0; i < 8; i++)
            {
                float ang = i * (MathF.PI * 0.25f);
                float c = MathF.Cos(ang);
                float s = MathF.Sin(ang);
                float tx1 = 16f + c * 7.8f;
                float ty1 = 16f + s * 7.8f;
                float tx2 = 16f + c * 11.4f;
                float ty2 = 16f + s * 11.4f;
                teeth = MathF.Min(teeth, SdSegment(x, y, tx1, ty1, tx2, ty2, 1.8f));
            }
            return MathF.Min(ring, teeth);
        }

        private static float EvaluateEyeSdf(float x, float y)
        {
            // Upper & lower almond arcs formed by intersection of two large circles
            float cTop = SdCircle(x, y, 16f, 25.5f, 16.0f);
            float cBot = SdCircle(x, y, 16f, 6.5f, 16.0f);
            float almond = MathF.Max(cTop, cBot);
            float outline = MathF.Abs(almond) - 1.55f;
            float pupil = SdCircle(x, y, 16f, 16f, 3.8f);
            return MathF.Min(outline, pupil);
        }

        private static float EvaluateStarSdf(float x, float y)
        {
            // 5-pointed star via 5 triangle spikes
            float d = 10f;
            for (int i = 0; i < 5; i++)
            {
                float a0 = -MathF.PI * 0.5f + i * (MathF.Tau / 5f);
                float a1 = a0 - MathF.Tau / 10f;
                float a2 = a0 + MathF.Tau / 10f;
                var tip = new Vector2(16f + MathF.Cos(a0) * 12.2f, 16f + MathF.Sin(a0) * 12.2f);
                var l = new Vector2(16f + MathF.Cos(a1) * 5.0f, 16f + MathF.Sin(a1) * 5.0f);
                var r = new Vector2(16f + MathF.Cos(a2) * 5.0f, 16f + MathF.Sin(a2) * 5.0f);
                d = MathF.Min(d, SdTriangle(x, y, tip, l, r));
            }
            d = MathF.Min(d, SdCircle(x, y, 16f, 16f, 5.1f));
            return d;
        }

        private static float EvaluateLockSdf(float x, float y, bool unlocked)
        {
            float body = SdRoundedBox(x - 16f, y - 20.2f, 8.0f, 6.2f, 2.0f);
            float keyhole = SdCircle(x, y, 16f, 20.2f, 1.85f);
            float bodyHollow = MathF.Max(body, -keyhole);

            float sx = unlocked ? 19.6f : 16f;
            float shackleArc = MathF.Abs(SdCircle(x, y, sx, 12.0f, 4.8f)) - 1.55f;
            // Clip shackle to top half (y <= 14.5)
            float shackle = MathF.Max(shackleArc, y - 14.5f);
            if (!unlocked)
            {
                shackle = MathF.Min(shackle, MathF.Min(
                    SdSegment(x, y, 11.2f, 12.0f, 11.2f, 15.0f, 1.55f),
                    SdSegment(x, y, 20.8f, 12.0f, 20.8f, 15.0f, 1.55f)));
            }
            else
            {
                shackle = MathF.Min(shackle, SdSegment(x, y, 14.8f, 12.0f, 14.8f, 15.0f, 1.55f));
            }
            return MathF.Min(bodyHollow, shackle);
        }

        private static float EvaluateDiscSdf(float x, float y)
        {
            float outer = SdCircle(x, y, 16f, 16f, 11.5f);
            float innerHole = SdCircle(x, y, 16f, 16f, 4.4f);
            float platter = MathF.Max(outer, -innerHole);
            float hub = SdCircle(x, y, 16f, 16f, 1.8f);
            float groove = MathF.Abs(SdCircle(x, y, 16f, 16f, 8.1f)) - 0.55f;
            return MathF.Min(MathF.Max(platter, -groove), hub);
        }

        private static float EvaluateWifiSdf(float x, float y)
        {
            float cy = 24.0f;
            float dot = SdCircle(x, y, 16f, cy, 2.0f);
            float cone = MathF.Abs(x - 16f) - (cy - y) * 1.05f;
            float a1 = MathF.Max(MathF.Abs(SdCircle(x, y, 16f, cy, 7.2f)) - 1.55f, cone);
            float a2 = MathF.Max(MathF.Abs(SdCircle(x, y, 16f, cy, 12.4f)) - 1.55f, cone);
            return MathF.Min(dot, MathF.Min(a1, a2));
        }

        private static float EvaluateShieldSdf(float x, float y)
        {
            float top = SdTriangle(x, y, new Vector2(16f, 4.8f), new Vector2(25.2f, 9.2f), new Vector2(6.8f, 9.2f));
            float mid = SdRoundedBox(x - 16f, y - 13.5f, 9.2f, 4.5f, 0.8f);
            float bot = SdTriangle(x, y, new Vector2(6.8f, 17.5f), new Vector2(25.2f, 17.5f), new Vector2(16f, 27.2f));
            float solid = MathF.Min(top, MathF.Min(mid, bot));
            return MathF.Abs(solid) - 1.55f;
        }

        private static float EvaluateBoxSdf(float x, float y)
        {
            float outer = MathF.Abs(SdRoundedBox(x - 16f, y - 16f, 9.6f, 9.0f, 1.8f)) - 1.45f;
            float lidLine = SdSegment(x, y, 6.8f, 12.0f, 25.2f, 12.0f, 1.25f);
            float handle = SdSegment(x, y, 13.2f, 16.5f, 18.8f, 16.5f, 1.4f);
            return MathF.Min(outer, MathF.Min(lidLine, handle));
        }

        private static float EvaluateWrenchSdf(float x, float y)
        {
            float shaft = SdSegment(x, y, 9.2f, 22.8f, 21.0f, 11.0f, 2.0f);
            float headRing = SdCircle(x, y, 22.2f, 9.8f, 4.8f);
            float jawCut = SdSegment(x, y, 22.6f, 9.4f, 28.0f, 4.0f, 2.15f);
            float head = MathF.Max(headRing, -jawCut);
            float tail = SdCircle(x, y, 8.8f, 23.2f, 2.4f);
            return MathF.Min(MathF.Min(shaft, head), tail);
        }

        private static float EvaluateRefreshSdf(float x, float y)
        {
            float ring = MathF.Abs(SdCircle(x, y, 16f, 16f, 9.6f)) - 1.65f;
            float gapCut = SdCircle(x, y, 24.8f, 19.0f, 4.4f);
            float arc = MathF.Max(ring, -gapCut);
            float arrow = SdTriangle(x, y, new Vector2(25.8f, 14.2f), new Vector2(20.4f, 11.4f), new Vector2(26.4f, 8.6f)) - 0.35f;
            return MathF.Min(arc, arrow);
        }

        private static float SdCircle(float x, float y, float cx, float cy, float r)
        {
            float dx = x - cx;
            float dy = y - cy;
            return MathF.Sqrt(dx * dx + dy * dy) - r;
        }

        private static float SdRoundedBox(float dx, float dy, float halfW, float halfH, float radius)
        {
            float qx = MathF.Abs(dx) - halfW + radius;
            float qy = MathF.Abs(dy) - halfH + radius;
            float outDist = MathF.Sqrt(MathF.Max(qx, 0f) * MathF.Max(qx, 0f) + MathF.Max(qy, 0f) * MathF.Max(qy, 0f));
            float inDist = MathF.Min(MathF.Max(qx, qy), 0f);
            return outDist + inDist - radius;
        }

        private static float SdSegment(float px, float py, float ax, float ay, float bx, float by, float radius)
        {
            float pax = px - ax;
            float pay = py - ay;
            float bax = bx - ax;
            float bay = by - ay;
            float denom = bax * bax + bay * bay;
            float h = denom > 1e-5f ? Math.Clamp((pax * bax + pay * bay) / denom, 0f, 1f) : 0f;
            float dx = pax - bax * h;
            float dy = pay - bay * h;
            return MathF.Sqrt(dx * dx + dy * dy) - radius;
        }

        private static float SdTriangle(float px, float py, Vector2 a, Vector2 b, Vector2 c)
        {
            Vector2 p = new(px, py);
            Vector2 e0 = b - a, e1 = c - b, e2 = a - c;
            Vector2 v0 = p - a, v1 = p - b, v2 = p - c;
            Vector2 pq0 = v0 - e0 * Math.Clamp(Vector2.Dot(v0, e0) / Math.Max(1e-5f, Vector2.Dot(e0, e0)), 0f, 1f);
            Vector2 pq1 = v1 - e1 * Math.Clamp(Vector2.Dot(v1, e1) / Math.Max(1e-5f, Vector2.Dot(e1, e1)), 0f, 1f);
            Vector2 pq2 = v2 - e2 * Math.Clamp(Vector2.Dot(v2, e2) / Math.Max(1e-5f, Vector2.Dot(e2, e2)), 0f, 1f);
            float s = MathF.Sign(e0.X * e2.Y - e0.Y * e2.X);
            float d0 = Vector2.Dot(pq0, pq0);
            float d1 = Vector2.Dot(pq1, pq1);
            float d2 = Vector2.Dot(pq2, pq2);
            float s0 = s * (v0.X * e0.Y - v0.Y * e0.X);
            float s1 = s * (v1.X * e1.Y - v1.Y * e1.X);
            float s2 = s * (v2.X * e2.Y - v2.Y * e2.X);
            float minDist = MathF.Min(d0, MathF.Min(d1, d2));
            float minSide = MathF.Min(s0, MathF.Min(s1, s2));
            return -MathF.Sqrt(minDist) * MathF.Sign(minSide);
        }
    }
}
#endif
