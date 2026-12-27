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
        internal void ApplySyncedState(XenoEnergistics.Protocol.XeNetPackedFixtureSync pending)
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

        public override void OnItemLoaded()
        {
            base.OnItemLoaded();
            DrawHudWhenEquipped = true;
            if (item != null && XenoEnergistics.Net.ClientMessenger.TryTakePendingPackedFixtureSync(item.ID, out var pending))
            {
                ApplySyncedState(pending);
            }
        }

        internal void ApplySyncedFlip(bool savedFlippedX)
        {
            SavedFlippedX = savedFlippedX;
            _previewFlippedX = savedFlippedX;
            _flipInitialized = !string.IsNullOrWhiteSpace(TargetPrefabId);
        }

        public override void Equip(Character character)
        {
            base.Equip(character);
            DrawHudWhenEquipped = true;
            if (!_flipInitialized && !string.IsNullOrWhiteSpace(TargetPrefabId))
            {
                _previewFlippedX = SavedFlippedX;
                _flipInitialized = true;
            }
        }

        private double _nextDeployEvalTime;
        private Vector2 _lastDeployCursorWorld;
        private bool _hasCachedDeployEval;
        private XeFixtureRelocatorService.XeDeployValidationResult _cachedDeployEval;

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
                _hasCachedDeployEval = false;
            }

            Vector2 cursorWorld = character.CursorWorldPosition;
            double now = Timing.TotalTime;
            if (!_hasCachedDeployEval ||
                now >= _nextDeployEvalTime ||
                Vector2.DistanceSquared(cursorWorld, _lastDeployCursorWorld) > 16f)
            {
                _nextDeployEvalTime = now + 0.08;
                _lastDeployCursorWorld = cursorWorld;
                _cachedDeployEval = XeFixtureRelocatorService.EvaluateDeployPlacement(character, prefab, SavedScale, cursorWorld, item?.ID ?? 0);
                _hasCachedDeployEval = true;
            }
            var eval = _cachedDeployEval;
            Vector2 snappedWorld = eval.SnappedWorldPosition;
            bool validPlacement = eval.IsValid;

            if (!validPlacement && eval.BlockerWorldRect is { } blk)
            {
                XenoEnergistics.Rendering.XeWorldOverlayHelper.DrawWorldRect(
                    spriteBatch,
                    cam,
                    blk,
                    new Color(255, 85, 85, 220),
                    thickness: 2f,
                    fillColor: new Color(255, 65, 65, 55));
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
            XenoEnergistics.Rendering.XeWorldOverlayHelper.DrawCursorHintPill(spriteBatch, PlayerInput.MousePosition, hint, validPlacement ? GUIStyle.Green : GUIStyle.Red);
        }
    }
}
#endif
