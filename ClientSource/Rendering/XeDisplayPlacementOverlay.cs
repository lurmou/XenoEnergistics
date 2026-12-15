#if CLIENT
using System;
using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using XenoEnergistics.Display;

namespace XenoEnergistics.Rendering
{
    /// <summary>
    /// World-space HUD placement guide while holding an unmounted 1x1 xe_display_panel:
    /// reveals open adjacent snap slots around existing displays, highlights merged bounds,
    /// and explains merge/group/standalone status in real time.
    /// </summary>
    public static class XeDisplayPlacementOverlay
    {
        private static readonly Color SlotHintColor = new(96, 178, 174, 150);
        private static readonly Color MergeColor = new(82, 232, 168, 225);
        private static readonly Color RectHintColor = new(236, 186, 72, 225);
        private static readonly Color BlockedColor = new(228, 86, 80, 215);

        private static bool _attachPosResolved;
        private static Func<Holdable, Character, bool, Vector2>? _getAttachPosDelegate;

        private static Vector2 QueryAttachPositionLocal(Holdable holdable, Character character)
        {
            if (!_attachPosResolved)
            {
                _attachPosResolved = true;
                var mi = typeof(Holdable).GetMethod(
                    "GetAttachPosition",
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
                    null,
                    new[] { typeof(Character), typeof(bool) },
                    null);
                if (mi != null)
                {
                    _getAttachPosDelegate = (Func<Holdable, Character, bool, Vector2>)Delegate.CreateDelegate(
                        typeof(Func<Holdable, Character, bool, Vector2>),
                        mi);
                }
            }

            if (_getAttachPosDelegate != null)
            {
                return _getAttachPosDelegate(holdable, character, false);
            }

            return character.Submarine != null
                ? character.CursorWorldPosition - character.Submarine.Position
                : character.CursorWorldPosition;
        }

        public static void DrawForHeldDisplay(SpriteBatch sb, Character? character)
        {
            if (sb == null ||
                character == null ||
                character != Character.Controlled ||
                character.Removed ||
                character.IsDead ||
                GUI.PauseMenuOpen ||
                GUI.DisableHUD ||
                CharacterHUD.IsCampaignInterfaceOpen ||
                XenoEnergistics.HudOverlay.XeHudOverlayController.IsEditing)
            {
                return;
            }

            if (character.HeldItems == null) { return; }
            foreach (var held in character.HeldItems)
            {
                if (held == null || held.Removed) { continue; }
                if (held.GetComponent<XeDisplayPanelComponent>() is { } comp && !comp.IsMountedFast)
                {
                    Draw(sb, character, held, comp);
                    return;
                }
            }
        }

        public static void Draw(
            SpriteBatch sb,
            Character character,
            Item heldItem,
            XeDisplayPanelComponent panelComp)
        {
            if (sb == null || character == null || heldItem == null || panelComp == null) { return; }
            if (panelComp.IsMountedFast || character.Submarine == null) { return; }

            Camera? cam = Screen.Selected?.Cam;
            if (cam == null) { return; }

            var holdable = heldItem.GetComponent<Holdable>();
            if (holdable == null || !holdable.Attachable) { return; }

            int subId = character.Submarine.ID;
            var existing = XeDisplayClusterManager.GetMountedTileInputs(subId, heldItem.ID);
            if (existing.Count == 0) { return; }

            float tileW = heldItem.RectWidth > 4 ? heldItem.RectWidth : XeDisplaySnapSolver.DefaultTileSizePx;
            float tileH = heldItem.RectHeight > 4 ? heldItem.RectHeight : XeDisplaySnapSolver.DefaultTileSizePx;

            // Show nearby open orthogonal snap slots within 440px of character
            Vector2 charLocal = character.Position;
            var slots = XeDisplaySnapSolver.ListCandidateSlots(existing, subId, tileW, tileH);
            int visibleSlots = 0;
            for (int i = 0; i < slots.Count; i++)
            {
                var slot = slots[i];
                if (Vector2.DistanceSquared(slot.LocalPos, charLocal) > 440f * 440f) { continue; }
                visibleSlots++;

                Color c = slot.AnchorStandalone
                    ? BlockedColor * 0.45f
                    : (slot.AnchorGroup != panelComp.MergeGroup && !panelComp.Standalone ? RectHintColor * 0.48f : SlotHintColor);
                DrawLocalBox(sb, cam, character.Submarine, slot.LocalPos, slot.TileWidth, slot.TileHeight, c, dashed: true, thickness: 1.5f);
            }

            if (visibleSlots == 0) { return; }

            // Query Holdable attach position (which applies magnetic snap automatically via Harmony postfix unless Shift held)
            Vector2 attachLocal = QueryAttachPositionLocal(holdable, character);
            bool shiftBypass = PlayerInput.KeyDown(Keys.LeftShift) || PlayerInput.KeyDown(Keys.RightShift);

            var eval = XeDisplaySnapSolver.EvaluatePlacementSnap(
                existing,
                subId,
                attachLocal,
                tileW,
                tileH,
                panelComp.MergeGroup,
                panelComp.Standalone);

            string? label = null;
            Color labelClr = SlotHintColor;

            if (!shiftBypass && eval.Status == XeDisplaySnapStatus.WillMerge)
            {
                Vector2 worldCenter = (new Vector2(eval.PreviewMinLocalX + eval.PreviewMaxLocalX, eval.PreviewMinLocalY + eval.PreviewMaxLocalY) * 0.5f);
                float spanW = MathF.Max(tileW, eval.PreviewMaxLocalX - eval.PreviewMinLocalX);
                float spanH = MathF.Max(tileH, eval.PreviewMaxLocalY - eval.PreviewMinLocalY);

                DrawLocalBox(sb, cam, character.Submarine, worldCenter, spanW, spanH, MergeColor, dashed: false, thickness: 2.5f);
                DrawLocalBox(sb, cam, character.Submarine, eval.SnappedLocalPos, tileW, tileH, MergeColor * 0.85f, dashed: false, thickness: 1.5f, fillAlpha: 0.14f);

                string sizeText = $"{eval.ResultTilesWide}x{eval.ResultTilesHigh}";
                label = TextManager.GetWithVariable("xe.display.snap.merge", "%1", sizeText)
                    .Fallback($"Auto-Merge -> {sizeText}").Value;
                labelClr = MergeColor;
            }
            else if (!shiftBypass && eval.Status == XeDisplaySnapStatus.NeedsRectCompletion)
            {
                DrawLocalBox(sb, cam, character.Submarine, eval.SnappedLocalPos, tileW, tileH, RectHintColor, dashed: false, thickness: 2.2f, fillAlpha: 0.14f);
                for (int i = 0; i < eval.MissingCornerSlots.Count; i++)
                {
                    DrawLocalBox(sb, cam, character.Submarine, eval.MissingCornerSlots[i], tileW, tileH, RectHintColor * 0.90f, dashed: true, thickness: 2.0f, fillAlpha: 0.08f);
                }

                label = TextManager.Get("xe.display.snap.rect")
                    .Fallback("Fill dashed corner to complete rectangle").Value;
                labelClr = RectHintColor;
            }
            else if (eval.Status == XeDisplaySnapStatus.BlockedStandalone)
            {
                DrawLocalBox(sb, cam, character.Submarine, attachLocal, tileW, tileH, BlockedColor, dashed: false, thickness: 2.0f, fillAlpha: 0.12f);
                label = TextManager.Get("xe.display.snap.standalone")
                    .Fallback("Standalone mode blocks merging").Value;
                labelClr = BlockedColor;
            }
            else if (eval.Status == XeDisplaySnapStatus.BlockedGroupMismatch)
            {
                DrawLocalBox(sb, cam, character.Submarine, attachLocal, tileW, tileH, BlockedColor, dashed: false, thickness: 2.0f, fillAlpha: 0.12f);
                label = TextManager.GetWithVariables(
                        "xe.display.snap.groupmismatch",
                        ("%1", panelComp.MergeGroup.ToString()),
                        ("%2", eval.BlockingNeighborGroup.ToString()))
                    .Fallback($"Group mismatch ({panelComp.MergeGroup} vs {eval.BlockingNeighborGroup})").Value;
                labelClr = BlockedColor;
            }
            else if (shiftBypass)
            {
                label = TextManager.Get("xe.display.snap.shiftfree")
                    .Fallback("Shift held: snap disabled").Value;
                labelClr = RectHintColor;
            }
            else
            {
                label = TextManager.Get("xe.display.snap.hint")
                    .Fallback("Snap near dashed slot to merge (Hold Shift for free)").Value;
                labelClr = SlotHintColor * 1.25f;
            }

            if (!string.IsNullOrEmpty(label) && GUIStyle.SmallFont != null)
            {
                Vector2 mPos = PlayerInput.MousePosition + new Vector2(18f, 20f);
                Vector2 tSz = GUIStyle.SmallFont.MeasureString(label);
                var pill = new Rectangle((int)mPos.X - 6, (int)mPos.Y - 3, (int)tSz.X + 12, (int)tSz.Y + 6);
                GUI.DrawRectangle(sb, pill, new Color(10, 14, 15, 215), isFilled: true);
                GUI.DrawRectangle(sb, pill, labelClr * 0.85f, isFilled: false, thickness: 1f);
                GUIStyle.SmallFont.DrawString(sb, label, mPos, labelClr);
            }
        }

        private static void DrawLocalBox(
            SpriteBatch sb,
            Camera cam,
            Submarine sub,
            Vector2 localCenter,
            float w,
            float h,
            Color color,
            bool dashed,
            float thickness,
            float fillAlpha = 0f)
        {
            Vector2 worldCenter = sub.Position + localCenter;
            Vector2 tl = cam.WorldToScreen(new Vector2(worldCenter.X - w * 0.5f, worldCenter.Y + h * 0.5f));
            Vector2 br = cam.WorldToScreen(new Vector2(worldCenter.X + w * 0.5f, worldCenter.Y - h * 0.5f));

            float x = MathF.Min(tl.X, br.X);
            float y = MathF.Min(tl.Y, br.Y);
            float sw = MathF.Max(4f, MathF.Abs(br.X - tl.X));
            float sh = MathF.Max(4f, MathF.Abs(br.Y - tl.Y));

            if (fillAlpha > 0.005f)
            {
                GUI.DrawRectangle(sb, new Rectangle((int)x, (int)y, (int)sw, (int)sh), color * fillAlpha, isFilled: true);
            }

            if (!dashed)
            {
                GUI.DrawRectangle(sb, new Rectangle((int)x, (int)y, (int)sw, (int)sh), color, isFilled: false, thickness: thickness);
                return;
            }

            Vector2 p00 = new Vector2(x, y);
            Vector2 p10 = new Vector2(x + sw, y);
            Vector2 p11 = new Vector2(x + sw, y + sh);
            Vector2 p01 = new Vector2(x, y + sh);
            DrawScreenDashedLine(sb, p00, p10, color, thickness);
            DrawScreenDashedLine(sb, p10, p11, color, thickness);
            DrawScreenDashedLine(sb, p11, p01, color, thickness);
            DrawScreenDashedLine(sb, p01, p00, color, thickness);
        }

        private static void DrawScreenDashedLine(SpriteBatch sb, Vector2 a, Vector2 b, Color color, float thickness)
        {
            Vector2 d = b - a;
            float len = d.Length();
            if (len < 2f) { return; }
            Vector2 dir = d / len;
            const float dash = 6f;
            const float step = 11f;
            for (float t = 0f; t < len; t += step)
            {
                float endT = MathF.Min(len, t + dash);
                GUI.DrawLine(sb, a + dir * t, a + dir * endT, color, width: thickness);
            }
        }
    }
}
#endif
