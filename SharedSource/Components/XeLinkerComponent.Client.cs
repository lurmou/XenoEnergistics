#if CLIENT
using Barotrauma;
using XenoEnergistics.Rendering;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Client-only HUD overlay wiring for XeLinkerComponent.
    /// </summary>
    public partial class XeLinkerComponent
    {
        private double _nextHoverScanTime;
        private Vector2 _lastHoverCursorWorld;
        private bool _lastHoverHadCtrl;
        private Item? _cachedHoveredItem;

        public override void OnItemLoaded()
        {
            base.OnItemLoaded();
            DrawHudWhenEquipped = true;
            _cachedHoveredItem = null;
            _nextHoverScanTime = 0;
        }

        public override void Equip(Character character)
        {
            base.Equip(character);
            DrawHudWhenEquipped = true;
            _cachedHoveredItem = null;
            _nextHoverScanTime = 0;
        }

        public override void DrawHUD(SpriteBatch spriteBatch, Character character)
        {
            base.DrawHUD(spriteBatch, character);
            if (character == null || character != Character.Controlled)
            {
                return;
            }

            Vector2 cursorWorld = character.CursorWorldPosition;
            bool hasCtrl = HasSelectedController;
            double now = Timing.TotalTime;
            if (now >= _nextHoverScanTime ||
                hasCtrl != _lastHoverHadCtrl ||
                Vector2.DistanceSquared(cursorWorld, _lastHoverCursorWorld) > 16f ||
                (_cachedHoveredItem != null && _cachedHoveredItem.Removed))
            {
                _nextHoverScanTime = now + 0.08;
                _lastHoverCursorWorld = cursorWorld;
                _lastHoverHadCtrl = hasCtrl;
                _cachedHoveredItem = FindBestLinkSourceAt(cursorWorld)
                    ?? (hasCtrl
                        ? (FindBestContainerAt(cursorWorld)
                           ?? FindBestPowerContainerAt(cursorWorld)
                           ?? FindBestWirelessPowerConsumerAt(cursorWorld))
                        : null)
                    ?? FindBestDisplayTargetAt(cursorWorld)
                    ?? (character.FocusedItem != null && character.FocusedItem != item ? character.FocusedItem : null);
            }

            XeLinkerOverlay.Draw(spriteBatch, character, SelectedBusId, _cachedHoveredItem, this);
        }
    }
}
#endif
