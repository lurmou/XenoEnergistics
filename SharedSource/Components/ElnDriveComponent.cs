using System;
using System.Collections.Generic;
using ELN;
using ELN.Core;

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Wall-mounted 10-bay ME Drive rack that mounts inserted ElnStorageCellComponent cells
    /// onto the ELN data grid with shared priority, access mode, and tag filters.
    /// </summary>
    public sealed class ElnDriveComponent : ItemComponent
    {
        private static readonly Identifier DriveBayChangedListenerId = new("ELN_Drive_BayChanged");

        private string _allowTags = string.Empty;
        private string _denyTags = string.Empty;
        private string[]? _parsedAllowTags;
        private string[]? _parsedDenyTags;

        [Serialize(0, IsPropertySaveable.Yes, description: "Routing priority. Higher priority receives inserts first; lower priority is extracted first.")]
        public int Priority { get; set; }

        [Serialize(ElnAccessMode.ReadWrite, IsPropertySaveable.Yes, description: "Access mode: ReadWrite, ReadOnly, or WriteOnly.")]
        public ElnAccessMode AccessMode { get; set; } = ElnAccessMode.ReadWrite;

        [Serialize("", IsPropertySaveable.Yes, description: "Comma-separated allowed item identifiers, tags, or categories.")]
        public string AllowTags
        {
            get => _allowTags;
            set
            {
                string normalized = value ?? string.Empty;
                if (!string.Equals(_allowTags, normalized, StringComparison.Ordinal))
                {
                    _allowTags = normalized;
                    _parsedAllowTags = null;
                }
            }
        }

        [Serialize("", IsPropertySaveable.Yes, description: "Comma-separated denied item identifiers, tags, or categories.")]
        public string DenyTags
        {
            get => _denyTags;
            set
            {
                string normalized = value ?? string.Empty;
                if (!string.Equals(_denyTags, normalized, StringComparison.Ordinal))
                {
                    _denyTags = normalized;
                    _parsedDenyTags = null;
                }
            }
        }

        public ItemContainer? DriveBay { get; private set; }

        public ElnDriveComponent(Item item, ContentXElement element)
            : base(item, element)
        {
        }

        public override void OnItemLoaded()
        {
            base.OnItemLoaded();
            ELN.Network.ElnNodeRegistry.Register(item);
            ELN.Power.ElnEnergyPoolService.MarkDirty();
            DriveBay = item.GetComponent<ItemContainer>();

            if (Authority.IsServerAuthority && !item.Removed)
            {
                DriveBay?.OnContainedItemsChanged.RegisterOverwriteExisting(DriveBayChangedListenerId, OnDriveBayChanged);
                ElnServices.Network?.MarkTopologyDirty(item.ID);
            }
        }

        public override void OnMapLoaded()
        {
            base.OnMapLoaded();
            ELN.Network.ElnNodeRegistry.Register(item);
            ELN.Power.ElnEnergyPoolService.MarkDirty();
            if (Authority.IsServerAuthority && !item.Removed)
            {
                ElnServices.Network?.MarkTopologyDirty(item.ID);
            }
        }

        protected override void RemoveComponentSpecific()
        {
            if (item != null)
            {
                ELN.Network.ElnNodeRegistry.Unregister(item.ID);
            }
            ELN.Power.ElnEnergyPoolService.MarkDirty();
            if (DriveBay != null)
            {
                DriveBay.OnContainedItemsChanged.TryDeregister(DriveBayChangedListenerId);
            }
            if (Authority.IsServerAuthority && item != null)
            {
                ElnServices.Network?.MarkTopologyDirty(item.ID);
            }
            base.RemoveComponentSpecific();
        }

        public ElnDriveConfig GetConfig()
        {
            return new ElnDriveConfig
            {
                Priority = Priority,
                AccessMode = AccessMode,
                AllowTags = _allowTags,
                DenyTags = _denyTags
            };
        }

        public void ApplyConfig(ElnDriveConfig config)
        {
            if (config == null) { throw new ArgumentNullException(nameof(config)); }
            Priority = config.Priority;
            AccessMode = config.AccessMode;
            AllowTags = config.AllowTags ?? string.Empty;
            DenyTags = config.DenyTags ?? string.Empty;
        }

        public IReadOnlyList<string> GetParsedAllowTags()
        {
            return _parsedAllowTags ??= ElnStorageBusComponent.ParseTokens(_allowTags);
        }

        public IReadOnlyList<string> GetParsedDenyTags()
        {
            return _parsedDenyTags ??= ElnStorageBusComponent.ParseTokens(_denyTags);
        }

        public bool HasExplicitAllowTags => GetParsedAllowTags().Count > 0;

        public bool MatchesItem(Item candidate)
        {
            if (candidate == null || candidate.Removed) { return false; }

            var allow = GetParsedAllowTags();
            var deny = GetParsedDenyTags();
            if (allow.Count == 0 && deny.Count == 0) { return true; }

            return ElnStorageBusComponent.MatchesTokens(
                candidate.Prefab.Identifier.Value,
                candidate.Prefab.Category.ToString(),
                candidate.GetTags(),
                allow,
                deny);
        }

        public List<Item> GetPluggedCellItems()
        {
            var result = new List<Item>();
            var inv = (DriveBay ?? item?.GetComponent<ItemContainer>())?.Inventory;
            if (inv == null) { return result; }

            for (int slot = 0; slot < inv.Capacity; slot++)
            {
                foreach (var it in inv.GetItemsAt(slot))
                {
                    if (it == null || it.Removed) { continue; }
                    if (it.GetComponent<ElnStorageCellComponent>() != null)
                    {
                        result.Add(it);
                    }
                }
            }
            return result;
        }

        public List<Item> GetPluggedEnergyCellItems()
        {
            var result = new List<Item>();
            var inv = (DriveBay ?? item?.GetComponent<ItemContainer>())?.Inventory;
            if (inv == null) { return result; }

            for (int slot = 0; slot < inv.Capacity; slot++)
            {
                foreach (var it in inv.GetItemsAt(slot))
                {
                    if (it == null || it.Removed) { continue; }
                    if (it.GetComponent<ElnEnergyCellComponent>() != null)
                    {
                        result.Add(it);
                    }
                }
            }
            return result;
        }

        private void OnDriveBayChanged(ItemContainer container)
        {
            ELN.Power.ElnEnergyPoolService.MarkDirty();
            if (!Authority.IsServerAuthority || item == null || item.Removed) { return; }
            ElnServices.Network?.MarkTopologyDirty(item.ID);
        }
    }
}
