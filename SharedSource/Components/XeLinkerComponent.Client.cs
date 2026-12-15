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

            Vector2 cursorWorld = character.CursorWorldPosition;
            Item? hovered = FindBestLinkSourceAt(cursorWorld)
                ?? (HasSelectedController
                    ? (FindBestContainerAt(cursorWorld)
                       ?? FindBestPowerContainerAt(cursorWorld)
                       ?? FindBestWirelessPowerConsumerAt(cursorWorld))
                    : null)
                ?? FindBestDisplayTargetAt(cursorWorld)
                ?? (character.FocusedItem != null && character.FocusedItem != item ? character.FocusedItem : null);

            XeLinkerOverlay.Draw(spriteBatch, character, SelectedBusId, hovered, this);
        }
    }
}
#endif
