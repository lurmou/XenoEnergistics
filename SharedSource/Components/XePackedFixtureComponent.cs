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
            return base.SecondaryUse(deltaTime, character);
        }

#if CLIENT
        internal void TogglePreviewFlip()
        {
            long now = Environment.TickCount64;
            if (now - _lastFlipTickMs < UseDebounceMs) { return; }
            _lastFlipTickMs = now;

            if (!_flipInitialized)
            {
                _previewFlippedX = SavedFlippedX;
                _flipInitialized = true;
            }
            _previewFlippedX = !_previewFlippedX;
        }

        public override void AddTooltipInfo(ref LocalizedString name, ref LocalizedString description)
        {
            if (string.IsNullOrWhiteSpace(TargetPrefabId))
            {
                return;
            }

            string targetName = !string.IsNullOrWhiteSpace(TargetDisplayName)
                ? TargetDisplayName
                : (ItemPrefab.Prefabs.TryGet(new Identifier(TargetPrefabId), out var prefab) && prefab != null
                    ? (prefab.Name?.Value ?? TargetPrefabId)
                    : TargetPrefabId);

            string cyanHex = XMLExtensions.ToStringHex(Color.LightCyan);
            name = $"{name} ‖color:{cyanHex}‖[{targetName}]‖color:end‖";

            int condPct = Math.Clamp((int)MathF.Round(SavedConditionPct), 0, 100);
            Color condClr = condPct < 35 ? GUIStyle.Red : (condPct < 70 ? GUIStyle.Orange : GUIStyle.Green);
            string condHex = XMLExtensions.ToStringHex(condClr);
            string qSuffix = SavedQuality > 0
                ? $" | ‖color:{GetQualityHex(SavedQuality)}‖Q{SavedQuality}‖color:end‖"
                : string.Empty;
            string detailLine = TextManager.GetWithVariables(
                "xe.packed.tooltip.detail",
                ("%1", $"‖color:{cyanHex}‖{targetName}‖color:end‖"),
                ("%2", $"‖color:{condHex}‖{condPct}%‖color:end‖"),
                ("%3", qSuffix))
                .Fallback($"Packed Fixture: ‖color:{cyanHex}‖{targetName}‖color:end‖ (‖color:{condHex}‖{condPct}%‖color:end‖{qSuffix})").Value;

            description = string.IsNullOrEmpty(description?.Value)
                ? detailLine
                : $"{detailLine}\n{description}";
        }

        private static string GetQualityHex(int quality) => quality switch
        {
            1 => "#78E08F",
            2 => "#64B5F6",
            _ => "#FFD54F"
        };
#endif
    }
}
