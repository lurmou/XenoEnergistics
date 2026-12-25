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
        private const double HoldPanActivationDelaySeconds = 0.16;

        private static readonly List<ushort> TargetIds = new List<ushort>();
        private static string activeLabel = string.Empty;
        private static double startedAt;
        private static double expiresAt;

        private static ushort holdPanEntityId;
        private static Vector2 holdPanFallbackWorldPos;
        private static string holdPanLabel = string.Empty;
        private static double holdPanStartedAt;
        private static bool isHoldPanning;
        private static bool holdPanActivatedThisPress;
        private static double suppressClickUntilTime;

        public static bool IsHoldPanActive
        {
            get
            {
                if (!isHoldPanning)
                {
                    return false;
                }
                if (!PlayerInput.PrimaryMouseButtonHeld() ||
                    Character.Controlled == null ||
                    Character.Controlled.Removed)
                {
                    EndHoldPan();
                    return false;
                }
                if ((Timing.TotalTime - holdPanStartedAt) >= HoldPanActivationDelaySeconds)
                {
                    holdPanActivatedThisPress = true;
                    return true;
                }
                return false;
            }
        }

        public static bool ConsumeSuppressedClick()
        {
            if (isHoldPanning)
            {
                bool activated = holdPanActivatedThisPress || (Timing.TotalTime - holdPanStartedAt) >= HoldPanActivationDelaySeconds;
                if (activated)
                {
                    EndHoldPan();
                    suppressClickUntilTime = 0;
                    return true;
                }
                if (!PlayerInput.PrimaryMouseButtonHeld())
                {
                    EndHoldPan();
                }
            }
            if (Timing.TotalTime <= suppressClickUntilTime)
            {
                suppressClickUntilTime = 0;
                return true;
            }
            return false;
        }

        public static void CloseActiveTerminalForLocate(ushort terminalId)
        {
            if (terminalId == 0) { return; }
            if (XenoEnergistics.UI.XeWirelessHotkeyController.ActiveTerminalId == terminalId)
            {
                XenoEnergistics.UI.XeWirelessHotkeyController.Close();
            }
            if (Character.Controlled?.SelectedItem?.ID == terminalId)
            {
                Character.Controlled.SelectedItem = null;
            }
            if (Character.Controlled != null &&
                Entity.FindEntityByID(terminalId) is Item tItem &&
                Character.Controlled.HasEquippedItem(tItem))
            {
                XenoEnergistics.UI.XeWirelessHotkeyController.SuppressWhileEquipped();
            }
        }

        public static void BeginHoldPan(ushort entityId, string label)
        {
            if (entityId == 0) { return; }
            if (Entity.FindEntityByID(entityId) is not Item target || target.Removed) { return; }

            // Guard against re-entry for the same entity while the button is still held down so
            // holdPanStartedAt is never reset mid-hold.
            if (isHoldPanning && holdPanEntityId == entityId)
            {
                return;
            }

            holdPanEntityId = entityId;
            holdPanFallbackWorldPos = target.WorldPosition;
            holdPanLabel = !string.IsNullOrWhiteSpace(label) ? label : (target.Name ?? string.Empty);
            holdPanStartedAt = Timing.TotalTime;
            holdPanActivatedThisPress = false;
            isHoldPanning = true;

            Highlight(new[] { entityId }, holdPanLabel, 12.0);
        }

        public static void EndHoldPan()
        {
            if (holdPanActivatedThisPress)
            {
                // Suppress the release OnClicked event after a hold-to-pan preview so the terminal stays open.
                suppressClickUntilTime = Timing.TotalTime + 0.22;
            }
            isHoldPanning = false;
            holdPanActivatedThisPress = false;
            holdPanStartedAt = 0;
            holdPanEntityId = 0;
            holdPanFallbackWorldPos = Vector2.Zero;
            holdPanLabel = string.Empty;
        }

        public static bool TryGetHoldPanTarget(out Vector2 worldTarget)
        {
            if (!IsHoldPanActive)
            {
                worldTarget = Vector2.Zero;
                return false;
            }

            if (holdPanEntityId != 0 && Entity.FindEntityByID(holdPanEntityId) is Item target && !target.Removed)
            {
                holdPanFallbackWorldPos = target.WorldPosition;
            }

            worldTarget = holdPanFallbackWorldPos;
            return true;
        }

        public static void AttachHoldPan(GUIButton btn, Func<ushort> getEntityId, Func<string> getLabel)
        {
            if (btn == null) { return; }
            // Bind OnButtonDown (fires ONCE on press), NOT OnPressed (which fires every frame while held!).
            btn.OnButtonDown = () =>
            {
                ushort id = getEntityId();
                if (id != 0)
                {
                    BeginHoldPan(id, getLabel());
                }
                return true;
            };
            WrapClickToRespectHoldPan(btn);
        }

        public static void AttachHoldPanMulti(GUIButton btn, Func<IReadOnlyList<ushort>> getEntityIds, Func<string> getLabel)
        {
            if (btn == null) { return; }
            btn.OnButtonDown = () =>
            {
                var ids = getEntityIds();
                if (ids != null && ids.Count > 0)
                {
                    string lbl = getLabel();
                    BeginHoldPan(ids[0], lbl);
                    Highlight(ids, lbl, 12.0);
                }
                return true;
            };
            WrapClickToRespectHoldPan(btn);
        }

        private static void WrapClickToRespectHoldPan(GUIButton btn)
        {
            var innerClick = btn.OnClicked;
            if (innerClick == null) { return; }
            btn.OnClicked = (b, u) =>
            {
                if (ConsumeSuppressedClick())
                {
                    return true;
                }
                return innerClick(b, u);
            };
        }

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
            EndHoldPan();
            suppressClickUntilTime = 0;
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

            if (TryGetHoldPanTarget(out _))
            {
                string panBanner = TextManager.GetWithVariable("xe.locate.holdpan", "%1", holdPanLabel)
                    .Fallback($"Viewing: {holdPanLabel} (Release LMB to return)").Value;
                Vector2 panSize = GUIStyle.Font.MeasureString(panBanner);
                Vector2 panPos = new Vector2((GameMain.GraphicsWidth - panSize.X) * 0.5f, 54f);
                var bgRect = new Rectangle((int)panPos.X - 14, (int)panPos.Y - 6, (int)panSize.X + 28, (int)panSize.Y + 12);
                GUI.DrawRectangle(spriteBatch, bgRect, new Color(10, 22, 34, 220), isFilled: true);
                GUI.DrawRectangle(spriteBatch, bgRect, Color.Cyan * 0.85f, isFilled: false, thickness: 1.5f);
                GUIStyle.Font.DrawString(spriteBatch, panBanner, panPos, Color.Cyan);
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
                    ? $"{target.Name} ({distM:0.0}m)"
                    : $"{activeLabel} ({distM:0.0}m)";

                // Use interpolated DrawPosition (matching Barotrauma's sprite rendering & Camera.UpdateTransform)
                // so the highlight box and label stay rock-steady on moving/drifting submarines.
                Vector2 targetDrawPos = target.DrawPosition;
                Vector2 screenPos = cam.WorldToScreen(targetDrawPos);
                bool onScreen = screenPos.X >= 16 && screenPos.X <= viewW - 16 &&
                                screenPos.Y >= 16 && screenPos.Y <= viewH - 16;

                if (onScreen)
                {
                    Rectangle boxRect = DrawWorldBox(spriteBatch, cam, target, beaconColor, 3f);
                    Vector2 tagSize = GUIStyle.SmallFont.MeasureString(tag);
                    float tx = MathHelper.Clamp(boxRect.Center.X - tagSize.X * 0.5f, 8f, Math.Max(8f, viewW - tagSize.X - 8f));
                    float ty = Math.Max(12f, boxRect.Top - tagSize.Y - 6f);
                    GUI.DrawString(spriteBatch, new Vector2(MathF.Round(tx), MathF.Round(ty)), tag, Color.Cyan, Color.Black * 0.8f, 3, GUIStyle.SmallFont);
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

        private static Rectangle DrawWorldBox(SpriteBatch spriteBatch, Camera cam, Item item, Color color, float thickness)
        {
            Vector2 drawCenter = item.DrawPosition;
            Rectangle localRect = item.Rect;
            if (localRect.Width <= 0 || localRect.Height <= 0)
            {
                Vector2 center = cam.WorldToScreen(drawCenter);
                var fallback = new Rectangle((int)MathF.Round(center.X) - 24, (int)MathF.Round(center.Y) - 24, 48, 48);
                GUI.DrawRectangle(spriteBatch, fallback, color, isFilled: false, thickness: thickness);
                return fallback;
            }

            float halfW = localRect.Width * 0.5f;
            float halfH = localRect.Height * 0.5f;
            Vector2 topLeft = cam.WorldToScreen(new Vector2(drawCenter.X - halfW, drawCenter.Y + halfH));
            Vector2 bottomRight = cam.WorldToScreen(new Vector2(drawCenter.X + halfW, drawCenter.Y - halfH));
            int x = (int)MathF.Round(MathF.Min(topLeft.X, bottomRight.X));
            int y = (int)MathF.Round(MathF.Min(topLeft.Y, bottomRight.Y));
            int w = Math.Max(8, (int)MathF.Round(MathF.Abs(bottomRight.X - topLeft.X)));
            int h = Math.Max(8, (int)MathF.Round(MathF.Abs(bottomRight.Y - topLeft.Y)));

            var box = new Rectangle(x, y, w, h);
            GUI.DrawRectangle(spriteBatch, box, color, isFilled: false, thickness: thickness);
            return box;
        }
    }
}
#endif
