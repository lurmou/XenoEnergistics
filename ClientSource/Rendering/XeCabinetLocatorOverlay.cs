#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace XenoEnergistics.Rendering
{
    /// <summary>
    /// Draws pulsing world-space & offscreen HUD beacons pointing to located XE cabinets or buses.
    /// </summary>
    public static class XeCabinetLocatorOverlay
    {
        private static readonly List<ushort> TargetIds = new List<ushort>();
        private static string activeLabel = string.Empty;
        private static double startedAt;
        private static double expiresAt;

        public static void Highlight(IReadOnlyList<ushort>? entityIds, string label, double durationSeconds = 12.0)
        {
            TargetIds.Clear();
            if (entityIds == null || entityIds.Count == 0)
            {
                activeLabel = string.Empty;
                expiresAt = 0;
                return;
            }

            for (int i = 0; i < entityIds.Count; i++)
            {
                if (entityIds[i] != 0 && !TargetIds.Contains(entityIds[i]))
                {
                    TargetIds.Add(entityIds[i]);
                }
            }

            activeLabel = label ?? string.Empty;
            startedAt = Timing.TotalTime;
            expiresAt = startedAt + Math.Max(1.0, durationSeconds);
        }

        public static void Clear()
        {
            TargetIds.Clear();
            activeLabel = string.Empty;
            startedAt = 0;
            expiresAt = 0;
        }

        public static void Draw(SpriteBatch spriteBatch, Character? character, Camera? cam)
        {
            if (TargetIds.Count == 0 || character == null || character != Character.Controlled || cam == null)
            {
                return;
            }

            if (Timing.TotalTime >= expiresAt)
            {
                Clear();
                return;
            }

            float pulse = 0.6f + 0.4f * MathF.Sin((float)Timing.TotalTime * 6f);
            Color beaconColor = Color.Cyan * pulse;
            int viewW = GameMain.GraphicsWidth;
            int viewH = GameMain.GraphicsHeight;

            for (int i = 0; i < TargetIds.Count; i++)
            {
                if (Entity.FindEntityByID(TargetIds[i]) is not Item target || target.Removed)
                {
                    continue;
                }

                float distPx = Vector2.Distance(character.WorldPosition, target.WorldPosition);
                if (TargetIds.Count == 1 && (Timing.TotalTime - startedAt) > 1.5 && distPx < 110f)
                {
                    Clear();
                    return;
                }

                float distM = distPx / 100f;
                string tag = string.IsNullOrEmpty(activeLabel)
                    ? $"{target.Name} ({distM:0.#}m)"
                    : $"{activeLabel} ({distM:0.#}m)";

                Vector2 screenPos = cam.WorldToScreen(target.WorldPosition);
                bool onScreen = screenPos.X >= 16 && screenPos.X <= viewW - 16 &&
                                screenPos.Y >= 16 && screenPos.Y <= viewH - 16;

                if (onScreen)
                {
                    DrawWorldBox(spriteBatch, cam, target, beaconColor, 3f);
                    Vector2 textPos = new Vector2(screenPos.X - 40f, Math.Max(12f, screenPos.Y - 42f));
                    GUI.DrawString(spriteBatch, textPos, tag, Color.Cyan, Color.Black * 0.8f, 3, GUIStyle.SmallFont);
                }
                else
                {
                    const float margin = 54f;
                    float cx = MathHelper.Clamp(screenPos.X, margin, Math.Max(margin, viewW - margin));
                    float cy = MathHelper.Clamp(screenPos.Y, margin, Math.Max(margin, viewH - margin));
                    var marker = new Rectangle((int)cx - 10, (int)cy - 10, 20, 20);
                    GUI.DrawRectangle(spriteBatch, marker, beaconColor, isFilled: false, thickness: 2.5f);

                    Vector2 dir = screenPos - new Vector2(cx, cy);
                    if (dir.LengthSquared() > 1f)
                    {
                        dir.Normalize();
                        GUI.DrawLine(spriteBatch, new Vector2(cx, cy), new Vector2(cx, cy) + dir * 20f, beaconColor, width: 2.5f);
                    }

                    Vector2 labelPos = new Vector2(Math.Min(viewW - 180f, cx + 14f), Math.Max(12f, cy - 8f));
                    GUI.DrawString(spriteBatch, labelPos, tag, Color.Cyan, Color.Black * 0.8f, 3, GUIStyle.SmallFont);
                }
            }
        }

        private static void DrawWorldBox(SpriteBatch spriteBatch, Camera cam, Item item, Color color, float thickness)
        {
            Rectangle worldRect = item.WorldRect;
            if (worldRect.Width <= 0 || worldRect.Height <= 0)
            {
                Vector2 center = cam.WorldToScreen(item.WorldPosition);
                GUI.DrawRectangle(spriteBatch, new Rectangle((int)center.X - 24, (int)center.Y - 24, 48, 48), color, isFilled: false, thickness: thickness);
                return;
            }

            Vector2 topLeft = cam.WorldToScreen(new Vector2(worldRect.X, worldRect.Y));
            Vector2 bottomRight = cam.WorldToScreen(new Vector2(worldRect.Right, worldRect.Bottom));
            int x = (int)MathF.Min(topLeft.X, bottomRight.X);
            int y = (int)MathF.Min(topLeft.Y, bottomRight.Y);
            int w = Math.Max(8, (int)MathF.Abs(bottomRight.X - topLeft.X));
            int h = Math.Max(8, (int)MathF.Abs(bottomRight.Y - topLeft.Y));

            GUI.DrawRectangle(spriteBatch, new Rectangle(x, y, w, h), color, isFilled: false, thickness: thickness);
        }
    }
}
#endif
