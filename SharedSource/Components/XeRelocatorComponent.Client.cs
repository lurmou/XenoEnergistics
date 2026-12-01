#if CLIENT
using System;
using Barotrauma;
using XenoEnergistics.Core;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Client-only world-space highlight overlay for XeRelocatorComponent.
    /// </summary>
    public partial class XeRelocatorComponent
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
        }

        public override void DrawHUD(SpriteBatch spriteBatch, Character character)
        {
            base.DrawHUD(spriteBatch, character);
            if (character == null || character != Character.Controlled)
            {
                return;
            }

            Camera? cam = Screen.Selected?.Cam;
            if (cam == null) { return; }

            var hovered = FindBestPackCandidateAt(character.CursorWorldPosition);
            if (hovered == null || hovered.Removed) { return; }

            bool shiftHeld = PlayerInput.KeyDown(Microsoft.Xna.Framework.Input.Keys.LeftShift) ||
                             PlayerInput.KeyDown(Microsoft.Xna.Framework.Input.Keys.RightShift);
            bool ok = XeFixtureRelocatorService.EvaluatePackTarget(character, hovered, out string reasonKey, allowVacuumToMe: false);
            bool vacuumReady = false;
            if (!ok && reasonKey == "xe.relocator.notempty")
            {
                vacuumReady = XeFixtureRelocatorService.EvaluatePackTarget(character, hovered, out _, allowVacuumToMe: true);
            }

            Color clr = ok ? GUIStyle.Green : (vacuumReady ? (shiftHeld ? GUIStyle.Green : Color.Cyan) : GUIStyle.Orange);

            Rectangle worldRect = hovered.WorldRect;
            if (worldRect.Width <= 0 || worldRect.Height <= 0)
            {
                Vector2 c = cam.WorldToScreen(hovered.WorldPosition);
                GUI.DrawRectangle(spriteBatch, new Rectangle((int)c.X - 24, (int)c.Y - 24, 48, 48), clr, isFilled: false, thickness: 2.5f);
            }
            else
            {
                Vector2 tl = cam.WorldToScreen(new Vector2(worldRect.X, worldRect.Y));
                Vector2 br = cam.WorldToScreen(new Vector2(worldRect.Right, worldRect.Y - worldRect.Height));
                int x = (int)MathF.Min(tl.X, br.X);
                int y = (int)MathF.Min(tl.Y, br.Y);
                int w = Math.Max(8, (int)MathF.Abs(br.X - tl.X));
                int h = Math.Max(8, (int)MathF.Abs(br.Y - tl.Y));
                GUI.DrawRectangle(spriteBatch, new Rectangle(x, y, w, h), clr, isFilled: false, thickness: 2.5f);
            }

            string targetName = hovered.Name ?? hovered.Prefab.Identifier.Value;
            string hint = ok
                ? TextManager.GetWithVariable("xe.relocator.pack.ready", "%1", targetName)
                    .Fallback($"LMB: Pack {hovered.Name}").Value
                : (vacuumReady
                    ? TextManager.GetWithVariable("xe.relocator.pack.vacuumready", "%1", targetName)
                        .Fallback($"Shift+LMB: Vacuum to ME & Pack {targetName}").Value
                    : TextManager.Get(reasonKey).Fallback(reasonKey).Value);

            GUI.DrawString(spriteBatch, PlayerInput.MousePosition + new Vector2(18f, 18f), hint, clr, Color.Black * 0.8f, 3, GUIStyle.SmallFont);
        }
    }
}
#endif
