using System;
using Barotrauma;
using XenoEnergistics.Core;
using Microsoft.Xna.Framework;

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Portable packed vanilla ship fixture / cabinet / junctionbox container carried in inventory or floor
    /// and placed back onto any Player submarine wall via Use (LMB) / SecondaryUse flip (RMB).
    /// </summary>
    public partial class XePackedFixtureComponent : ItemComponent
    {
#if CLIENT
        private const long UseDebounceMs = 260;
        private long _lastUseTickMs;
        private long _lastFlipTickMs;
        private bool _previewFlippedX;
        private bool _flipInitialized;
#endif

        [Serialize("", IsPropertySaveable.Yes, description: "Original vanilla prefab identifier stored in this crate.")]
        public string TargetPrefabId { get; set; } = string.Empty;

        [Serialize("", IsPropertySaveable.Yes, description: "Display name snapshot of the packed fixture.")]
        public string TargetDisplayName { get; set; } = string.Empty;

        [Serialize(100f, IsPropertySaveable.Yes, description: "Condition percentage snapshot (0..100).")]
        public float SavedConditionPct { get; set; } = 100f;

        [Serialize(0, IsPropertySaveable.Yes, description: "Quality level snapshot.")]
        public int SavedQuality { get; set; }

        [Serialize(0.5f, IsPropertySaveable.Yes, description: "Original sprite scale.")]
        public float SavedScale { get; set; } = 0.5f;

        [Serialize(false, IsPropertySaveable.Yes, description: "Original horizontal flip state.")]
        public bool SavedFlippedX { get; set; }

        [Serialize("", IsPropertySaveable.Yes, description: "Comma-separated custom tags on the fixture.")]
        public string SavedTags { get; set; } = string.Empty;

        [Serialize("", IsPropertySaveable.Yes, description: "RGBA color string on the fixture.")]
        public string SavedColorRgba { get; set; } = string.Empty;

        public XePackedFixtureComponent(Item item, ContentXElement element)
            : base(item, element)
        {
        }

        public override bool Use(float deltaTime, Character character)
        {
            if (character == null || character.Removed || character.IsDead || character.IsIncapacitated)
            {
                return false;
            }
            if (string.IsNullOrWhiteSpace(TargetPrefabId))
            {
                return false;
            }

#if CLIENT
            if (character == Character.Controlled)
            {
                if (!character.IsKeyDown(InputType.Aim))
                {
                    return false;
                }
                long now = Environment.TickCount64;
                if (now - _lastUseTickMs < UseDebounceMs) { return true; }
                _lastUseTickMs = now;

                bool flip = _flipInitialized ? _previewFlippedX : SavedFlippedX;
                XeCommandBus.RequestDeployFixture(item.ID, character.CursorWorldPosition, flip, character);
                return true;
            }
#endif
            return base.Use(deltaTime, character);
        }

        public override bool SecondaryUse(float deltaTime, Character character)
        {
            if (character == null || character.Removed || character.IsDead || character.IsIncapacitated)
            {
                return false;
            }

#if CLIENT
            if (character == Character.Controlled)
            {
                long now = Environment.TickCount64;
                if (now - _lastFlipTickMs < UseDebounceMs) { return true; }
                _lastFlipTickMs = now;

                if (!_flipInitialized)
                {
                    _previewFlippedX = SavedFlippedX;
                    _flipInitialized = true;
                }
                _previewFlippedX = !_previewFlippedX;
                return true;
            }
#endif
            return base.SecondaryUse(deltaTime, character);
        }
    }
}
