using System;
using Barotrauma;
using XenoEnergistics.Core;
using Microsoft.Xna.Framework;

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Handheld XE Structural Relocator tool (D2): dismantles empty/unwired vanilla ship cabinets,
    /// storage racks, and junction boxes/relays into portable crates without modifying any vanilla XML.
    /// </summary>
    public partial class XeRelocatorComponent : ItemComponent
    {
#if CLIENT
        private const long UseDebounceMs = 300;
        private long _lastUseTickMs;
#endif

        public XeRelocatorComponent(Item item, ContentXElement element)
            : base(item, element)
        {
        }

        public static Item? FindBestPackCandidateAt(Vector2 worldPos, float maxPickRadius = 56f)
        {
            if (Item.ItemList == null) { return null; }

            Item? best = null;
            float bestDistSq = maxPickRadius * maxPickRadius;
            float broadSq = 240f * 240f;

            for (int i = 0; i < Item.ItemList.Count; i++)
            {
                var candidate = Item.ItemList[i];
                if (!XenoEnergistics.Storage.XeItemPolicy.IsWorldEntityInteractable(candidate) || candidate!.ParentInventory != null || candidate.body != null)
                {
                    continue;
                }
                float distSq = Vector2.DistanceSquared(candidate.WorldPosition, worldPos);
                if (distSq > broadSq) { continue; }
                if (!XeFixtureRelocatorService.IsPackableFixtureKind(candidate)) { continue; }

                if (candidate.IsMouseOn(worldPos))
                {
                    return candidate;
                }
                if (distSq <= bestDistSq)
                {
                    bestDistSq = distSq;
                    best = candidate;
                }
            }
            return best;
        }

        public override bool Use(float deltaTime, Character character)
        {
            if (character == null || character.Removed || character.IsDead || character.IsIncapacitated)
            {
                return false;
            }

#if CLIENT
            if (character == Character.Controlled)
            {
                long now = Environment.TickCount64;
                if (now - _lastUseTickMs < UseDebounceMs) { return true; }
                _lastUseTickMs = now;

                var target = FindBestPackCandidateAt(character.CursorWorldPosition);
                if (target != null)
                {
                    bool shiftHeld = PlayerInput.KeyDown(Microsoft.Xna.Framework.Input.Keys.LeftShift) ||
                                     PlayerInput.KeyDown(Microsoft.Xna.Framework.Input.Keys.RightShift);
                    XeCommandBus.RequestPackFixture(target.ID, character, vacuumToMe: shiftHeld);
                    return true;
                }
            }
#endif
            return base.Use(deltaTime, character);
        }
    }
}
