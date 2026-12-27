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

            XenoEnergistics.Rendering.XeWorldOverlayHelper.DrawItemWorldHighlight(spriteBatch, cam, hovered, clr, thickness: 2.5f, cornerBrackets: true, fillAlpha: 0.08f);

            string targetName = hovered.Name ?? hovered.Prefab.Identifier.Value;
            string hint = ok
                ? TextManager.GetWithVariable("xe.relocator.pack.ready", "%1", targetName)
                    .Fallback($"LMB: Pack {hovered.Name}").Value
                : (vacuumReady
                    ? TextManager.GetWithVariable("xe.relocator.pack.vacuumready", "%1", targetName)
                        .Fallback($"Shift+LMB: Vacuum to ME & Pack {targetName}").Value
                    : TextManager.Get(reasonKey).Fallback(reasonKey).Value);

            XenoEnergistics.Rendering.XeWorldOverlayHelper.DrawCursorHintPill(spriteBatch, PlayerInput.MousePosition, hint, clr);
        }
    }
}
#endif
