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

        [Serialize("", IsPropertySaveable.Yes, description: "Original vanilla prefab identifier stored in this crate.", alwaysUseInstanceValues: true)]
        public string TargetPrefabId { get; set; } = string.Empty;

        [Serialize("", IsPropertySaveable.Yes, description: "Display name snapshot of the packed fixture.", alwaysUseInstanceValues: true)]
        public string TargetDisplayName { get; set; } = string.Empty;

        [Serialize(100f, IsPropertySaveable.Yes, description: "Condition percentage snapshot (0..100).", alwaysUseInstanceValues: true)]
        public float SavedConditionPct { get; set; } = 100f;

        [Serialize(0, IsPropertySaveable.Yes, description: "Quality level snapshot.", alwaysUseInstanceValues: true)]
        public int SavedQuality { get; set; }

        [Serialize(0.5f, IsPropertySaveable.Yes, description: "Original sprite scale.", alwaysUseInstanceValues: true)]
        public float SavedScale { get; set; } = 0.5f;

        [Serialize(false, IsPropertySaveable.Yes, description: "Original horizontal flip state.", alwaysUseInstanceValues: true)]
        public bool SavedFlippedX { get; set; }

        [Serialize("", IsPropertySaveable.Yes, description: "Comma-separated custom tags on the fixture.", alwaysUseInstanceValues: true)]
        public string SavedTags { get; set; } = string.Empty;

        [Serialize("", IsPropertySaveable.Yes, description: "RGBA color string on the fixture.", alwaysUseInstanceValues: true)]
        public string SavedColorRgba { get; set; } = string.Empty;

        [Serialize("", IsPropertySaveable.Yes, description: "Custom override name on the fixture.", alwaysUseInstanceValues: true)]
        public string SavedOverrideName { get; set; } = string.Empty;

        [Serialize("", IsPropertySaveable.Yes, description: "Custom description on the fixture.", alwaysUseInstanceValues: true)]
        public string SavedDescription { get; set; } = string.Empty;

        [Serialize(false, IsPropertySaveable.Yes, description: "Original DisplaySideBySideWhenLinked flag on the fixture.", alwaysUseInstanceValues: true)]
        public bool SavedDisplaySideBySide { get; set; }

        [Serialize("", IsPropertySaveable.Yes, description: "Serialized safe vanilla linkedTo machine references.", alwaysUseInstanceValues: true)]
        public string SavedVanillaLinksJson { get; set; } = string.Empty;

        public override void Load(ContentXElement componentElement, bool usePrefabValues, IdRemap idRemap, bool isNetworkMessage)
        {
            base.Load(componentElement, usePrefabValues, idRemap, isNetworkMessage);
            if (!isNetworkMessage && idRemap != null && !ReferenceEquals(idRemap, IdRemap.DiscardId) && !string.IsNullOrWhiteSpace(SavedVanillaLinksJson))
            {
                SavedVanillaLinksJson = XeFixtureRelocatorService.RemapSerializedVanillaLinks(
                    SavedVanillaLinksJson,
                    id => (ushort)Math.Clamp((int)idRemap.GetOffsetId(id), 0, (int)ushort.MaxValue));
            }
        }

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

            if (XeFixtureRelocatorService.TryDeserializeVanillaLinks(SavedVanillaLinksJson, out var savedLinks) && savedLinks.Count > 0)
            {
                var names = new System.Collections.Generic.List<string>(savedLinks.Count);
                var seen = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < savedLinks.Count; i++)
                {
                    var sl = savedLinks[i];
                    string partnerLabel = string.Empty;
                    if (!string.IsNullOrWhiteSpace(sl.PrefabId) &&
                        ItemPrefab.Prefabs.TryGet(new Identifier(sl.PrefabId), out var pPrefab) &&
                        !string.IsNullOrWhiteSpace(pPrefab.Name?.Value))
                    {
                        partnerLabel = pPrefab.Name.Value;
                    }
                    else if (!string.IsNullOrWhiteSpace(sl.DisplayName))
                    {
                        partnerLabel = sl.DisplayName;
                    }
                    else if (!string.IsNullOrWhiteSpace(sl.PrefabId))
                    {
                        partnerLabel = sl.PrefabId;
                    }
                    if (!string.IsNullOrWhiteSpace(partnerLabel) && seen.Add(partnerLabel))
                    {
                        names.Add(partnerLabel);
                    }
                }
                if (names.Count > 0)
                {
                    string linksLine = TextManager.GetWithVariable("xe.packed.tooltip.links", "%1", string.Join(", ", names))
                        .Fallback($"Preserves link: {string.Join(", ", names)}").Value;
                    detailLine = $"{detailLine}\n{linksLine}";
                }
            }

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
