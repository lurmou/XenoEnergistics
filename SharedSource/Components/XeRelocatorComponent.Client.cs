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
        private double _nextPackScanTime;
        private Vector2 _lastPackCursorWorld;
        private Item? _cachedPackTarget;
        private bool _cachedPackOk;
        private bool _cachedPackVacuumReady;
        private string _cachedPackReasonKey = string.Empty;

        public override void OnItemLoaded()
        {
            base.OnItemLoaded();
            DrawHudWhenEquipped = true;
            _cachedPackTarget = null;
            _nextPackScanTime = 0;
        }

        public override void Equip(Character character)
        {
            base.Equip(character);
            DrawHudWhenEquipped = true;
            _cachedPackTarget = null;
            _nextPackScanTime = 0;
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

            Vector2 cursorWorld = character.CursorWorldPosition;
            double now = Timing.TotalTime;
            if (now >= _nextPackScanTime ||
                Vector2.DistanceSquared(cursorWorld, _lastPackCursorWorld) > 16f ||
                (_cachedPackTarget != null && _cachedPackTarget.Removed))
            {
                _nextPackScanTime = now + 0.08;
                _lastPackCursorWorld = cursorWorld;
                _cachedPackTarget = FindBestPackCandidateAt(cursorWorld);
                if (_cachedPackTarget != null && !_cachedPackTarget.Removed)
                {
                    _cachedPackOk = XeFixtureRelocatorService.EvaluatePackTarget(character, _cachedPackTarget, out _cachedPackReasonKey, allowVacuumToMe: false);
                    _cachedPackVacuumReady = !_cachedPackOk &&
                                             _cachedPackReasonKey == "xe.relocator.notempty" &&
                                             XeFixtureRelocatorService.EvaluatePackTarget(character, _cachedPackTarget, out _, allowVacuumToMe: true);
                }
                else
                {
                    _cachedPackOk = false;
                    _cachedPackVacuumReady = false;
                    _cachedPackReasonKey = string.Empty;
                }
            }

            var hovered = _cachedPackTarget;
            if (hovered == null || hovered.Removed) { return; }

            bool shiftHeld = PlayerInput.KeyDown(Microsoft.Xna.Framework.Input.Keys.LeftShift) ||
                             PlayerInput.KeyDown(Microsoft.Xna.Framework.Input.Keys.RightShift);
            bool ok = _cachedPackOk;
            bool vacuumReady = _cachedPackVacuumReady;
            string reasonKey = _cachedPackReasonKey;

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
