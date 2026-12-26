#if CLIENT
using System;
using Barotrauma;
using XenoEnergistics.Core;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Client-only ghost wall-placement preview renderer for XePackedFixtureComponent.
    /// </summary>
    public partial class XePackedFixtureComponent
    {
        public override void OnItemLoaded()
        {
            base.OnItemLoaded();
            DrawHudWhenEquipped = true;
            if (item != null && XenoEnergistics.Net.ClientMessenger.TryTakePendingPackedFixtureSync(item.ID, out var pending))
            {
                TargetPrefabId = pending.TargetPrefabId ?? string.Empty;
                TargetDisplayName = pending.TargetDisplayName ?? string.Empty;
                SavedConditionPct = pending.SavedConditionPct;
                SavedQuality = pending.SavedQuality;
                SavedScale = pending.SavedScale;
                SavedFlippedX = pending.SavedFlippedX;
                SavedTags = pending.SavedTags ?? string.Empty;
                SavedColorRgba = pending.SavedColorRgba ?? string.Empty;
                SavedOverrideName = pending.SavedOverrideName ?? string.Empty;
                SavedDescription = pending.SavedDescription ?? string.Empty;
                SavedDisplaySideBySide = pending.SavedDisplaySideBySide;
                SavedVanillaLinksJson = pending.SavedVanillaLinksJson ?? string.Empty;
                _flipInitialized = false;
            }
        }

        public override void Equip(Character character)
        {
            base.Equip(character);
            DrawHudWhenEquipped = true;
            if (!_flipInitialized)
            {
                _previewFlippedX = SavedFlippedX;
                _flipInitialized = true;
            }
        }

        public override void DrawHUD(SpriteBatch spriteBatch, Character character)
        {
            base.DrawHUD(spriteBatch, character);
            if (character == null || character != Character.Controlled || string.IsNullOrWhiteSpace(TargetPrefabId))
            {
                return;
            }

            Camera? cam = Screen.Selected?.Cam;
            if (cam == null) { return; }

            if (!_flipInitialized)
            {
                _previewFlippedX = SavedFlippedX;
                _flipInitialized = true;
            }

            if (!ItemPrefab.Prefabs.TryGet(new Identifier(TargetPrefabId), out ItemPrefab? prefab) || prefab == null)
            {
                return;
            }

            if (GUI.KeyboardDispatcher.Subscriber == null && PlayerInput.KeyHit(Keys.R))
            {
                TogglePreviewFlip();
            }

            Vector2 cursorWorld = character.CursorWorldPosition;
            var eval = XeFixtureRelocatorService.EvaluateDeployPlacement(character, prefab, SavedScale, cursorWorld, item?.ID ?? 0);
            Vector2 snappedWorld = eval.SnappedWorldPosition;
            bool validPlacement = eval.IsValid;

            if (!validPlacement && eval.BlockerWorldRect is { } blk)
            {
                Vector2 tl = cam.WorldToScreen(new Vector2(blk.X, blk.Y));
                Vector2 br = cam.WorldToScreen(new Vector2(blk.Right, blk.Y - blk.Height));
                int sx = (int)MathF.Round(Math.Min(tl.X, br.X));
                int sy = (int)MathF.Round(Math.Min(tl.Y, br.Y));
                int sw = Math.Max(4, (int)MathF.Round(Math.Abs(br.X - tl.X)));
                int sh = Math.Max(4, (int)MathF.Round(Math.Abs(br.Y - tl.Y)));
                var blkScreenRect = new Rectangle(sx, sy, sw, sh);
                GUI.DrawRectangle(spriteBatch, blkScreenRect, new Color(255, 65, 65, 55), isFilled: true);
                GUI.DrawRectangle(spriteBatch, blkScreenRect, new Color(255, 85, 85, 220), isFilled: false, thickness: 2);
            }

            Color ghostClr = validPlacement ? new Color(85, 240, 175, 165) : new Color(255, 95, 95, 165);
            Sprite? spr = prefab.Sprite;
            if (XenoEnergistics.UI.XeRuleIconHelper.IsSpriteDrawable(spr))
            {
                float scale = (SavedScale > 0.05f ? SavedScale : prefab.Scale) * cam.Zoom;
                Vector2 screenPos = cam.WorldToScreen(snappedWorld);
                SpriteEffects fx = _previewFlippedX ? SpriteEffects.FlipHorizontally : SpriteEffects.None;
                spr!.Draw(spriteBatch, screenPos, ghostClr, spr.Origin, rotate: 0f, scale: scale, spriteEffect: fx);
            }

            string title = !string.IsNullOrWhiteSpace(TargetDisplayName)
                ? TargetDisplayName
                : (prefab.Name?.Value ?? TargetPrefabId);
            string hint;
            if (validPlacement)
            {
                hint = TextManager.GetWithVariable("xe.relocator.deploy.hint", "%1", title)
                    .Fallback($"{title} | Aim+LMB: Place | R: Flip").Value;
            }
            else if (!string.IsNullOrEmpty(eval.BlockerName))
            {
                hint = TextManager.GetWithVariables("xe.relocator.blockeditem.hint", ("%1", title), ("%2", eval.BlockerName))
                    .Fallback($"{title} (Overlaps: {eval.BlockerName})").Value;
            }
            else if (!string.IsNullOrEmpty(eval.FailReasonKey))
            {
                string reason = TextManager.Get(eval.FailReasonKey).Fallback(eval.FailReasonKey).Value;
                hint = $"{title} ({reason})";
            }
            else
            {
                hint = TextManager.GetWithVariable("xe.relocator.deploy.invalid", "%1", title)
                    .Fallback($"{title} (Move inside player sub & closer)").Value;
            }
            GUI.DrawString(spriteBatch, PlayerInput.MousePosition + new Vector2(18f, 18f), hint, validPlacement ? GUIStyle.Green : GUIStyle.Red, Color.Black * 0.8f, 3, GUIStyle.SmallFont);
        }
    }
}
#endif
