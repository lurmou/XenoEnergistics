#if CLIENT
using System;
using Barotrauma;
using XenoEnergistics.Core;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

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

            Vector2 cursorWorld = character.CursorWorldPosition;
            Submarine? sub = character.Submarine;
            Vector2 snappedWorld = cursorWorld;
            bool validPlacement = false;

            if (sub != null && (XeDebugMode.Enabled || sub.Info?.Type == SubmarineType.Player))
            {
                Vector2 localSnapped = XeFixtureRelocatorService.SnapLocalPositionToGrid(cursorWorld - sub.Position, 4f);
                snappedWorld = sub.Position + localSnapped;
                bool inReach = Vector2.Distance(character.WorldPosition, snappedWorld) <= XeFixtureRelocatorService.MaxDeployDistance;
                var hull = Hull.FindHull(snappedWorld, character.CurrentHull);
                validPlacement = inReach && hull != null && hull.Submarine == sub;
            }

            Color ghostClr = validPlacement ? new Color(85, 240, 175, 165) : new Color(255, 95, 95, 165);
            Sprite? spr = prefab.Sprite;
            if (spr != null)
            {
                float scale = (SavedScale > 0.05f ? SavedScale : prefab.Scale) * cam.Zoom;
                Vector2 screenPos = cam.WorldToScreen(snappedWorld);
                SpriteEffects fx = _previewFlippedX ? SpriteEffects.FlipHorizontally : SpriteEffects.None;
                spr.Draw(spriteBatch, screenPos, ghostClr, spr.Origin, rotate: 0f, scale: scale, spriteEffect: fx);
            }

            string title = !string.IsNullOrWhiteSpace(TargetDisplayName)
                ? TargetDisplayName
                : (prefab.Name?.Value ?? TargetPrefabId);
            string hintKey = validPlacement ? "xe.relocator.deploy.hint" : "xe.relocator.deploy.invalid";
            string hint = TextManager.GetWithVariable(hintKey, "%1", title)
                .Fallback(validPlacement
                    ? $"{title} | Aim+LMB: Place | RMB: Flip"
                    : $"{title} (Move inside player sub & closer)")
                .Value;
            GUI.DrawString(spriteBatch, PlayerInput.MousePosition + new Vector2(18f, 18f), hint, validPlacement ? GUIStyle.Green : GUIStyle.Red, Color.Black * 0.8f, 3, GUIStyle.SmallFont);
        }
    }
}
#endif
