using System;
using System.Collections.Generic;
using XenoEnergistics;
using XenoEnergistics.Core;
using XenoEnergistics.Storage;

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Wall-mounted 10-bay ME Drive rack that mounts inserted XeStorageCellComponent cells
    /// onto the XE data grid with shared priority, access mode, and tag filters.
    /// </summary>
    public sealed class XeDriveComponent : ItemComponent
    {
        private static readonly Identifier DriveBayChangedListenerId = new("XE_Drive_BayChanged");

        private string _allowTags = string.Empty;
        private string _denyTags = string.Empty;
        private string[]? _parsedAllowTags;
        private string[]? _parsedDenyTags;

        [Serialize(0, IsPropertySaveable.Yes, description: "Routing priority. Higher priority receives inserts first; lower priority is extracted first.", alwaysUseInstanceValues: true)]
        public int Priority { get; set; }

        [Serialize(XeAccessMode.ReadWrite, IsPropertySaveable.Yes, description: "Access mode: ReadWrite, ReadOnly, or WriteOnly.", alwaysUseInstanceValues: true)]
        public XeAccessMode AccessMode { get; set; } = XeAccessMode.ReadWrite;

        [Serialize("", IsPropertySaveable.Yes, description: "Comma-separated allowed item identifiers, tags, or categories.", alwaysUseInstanceValues: true)]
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

        [Serialize("", IsPropertySaveable.Yes, description: "Comma-separated denied item identifiers, tags, or categories.", alwaysUseInstanceValues: true)]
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
        public override bool DisallowSellingItemsFromContainer => true;

        public XeDriveComponent(Item item, ContentXElement element)
            : base(item, element)
        {
        }

        public override void OnItemLoaded()
        {
            base.OnItemLoaded();
            item.AddTag(Tags.DontSellItems);
            item.AddTag(Tags.DontTakeItems);
            XenoEnergistics.Network.XeNodeRegistry.Register(item);
            XenoEnergistics.Power.XeEnergyPoolService.MarkDirty();
            DriveBay = item.GetComponent<ItemContainer>();
            if (item.GetComponent<Powered>() is { } drivePower) { drivePower.IsActive = true; }

            if (Authority.IsServerAuthority && !item.Removed)
            {
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
            DriveBay?.OnContainedItemsChanged.RegisterOverwriteExisting(DriveBayChangedListenerId, OnDriveBayChanged);
        }

        public override void OnMapLoaded()
        {
            base.OnMapLoaded();
            XenoEnergistics.Network.XeNodeRegistry.Register(item);
            XenoEnergistics.Power.XeEnergyPoolService.MarkDirty();
            DriveBay ??= item.GetComponent<ItemContainer>();
            if (item.GetComponent<Powered>() is { } drivePower) { drivePower.IsActive = true; }
            DriveBay?.OnContainedItemsChanged.RegisterOverwriteExisting(DriveBayChangedListenerId, OnDriveBayChanged);
            if (Authority.IsServerAuthority && !item.Removed)
            {
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
        }

        protected override void RemoveComponentSpecific()
        {
            if (item != null)
            {
                XenoEnergistics.Network.XeNodeRegistry.Unregister(item.ID);
            }
            XenoEnergistics.Power.XeEnergyPoolService.MarkDirty();
            (DriveBay ?? item?.GetComponent<ItemContainer>())?.OnContainedItemsChanged.TryDeregister(DriveBayChangedListenerId);
            if (Authority.IsServerAuthority && item != null)
            {
                XeServices.Storage?.OnDriveBayInventoryChanged(item.ID);
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
            base.RemoveComponentSpecific();
        }

        public XeDriveConfig GetConfig()
        {
            return new XeDriveConfig
            {
                Priority = Priority,
                AccessMode = AccessMode,
                AllowTags = _allowTags,
                DenyTags = _denyTags
            };
        }

        public void ApplyConfig(XeDriveConfig config)
        {
            if (config == null) { throw new ArgumentNullException(nameof(config)); }
            const int MaxRuleStringLength = 512;
            Priority = Math.Clamp(config.Priority, -999, 999);
            AccessMode = Enum.IsDefined(typeof(XeAccessMode), config.AccessMode) ? config.AccessMode : XeAccessMode.ReadWrite;
            string allow = config.AllowTags ?? string.Empty;
            string deny = config.DenyTags ?? string.Empty;
            AllowTags = allow.Length <= MaxRuleStringLength ? allow : allow.Substring(0, MaxRuleStringLength);
            DenyTags = deny.Length <= MaxRuleStringLength ? deny : deny.Substring(0, MaxRuleStringLength);
        }

        public IReadOnlyList<string> GetParsedAllowTags()
        {
            return _parsedAllowTags ??= XeTagFilter.ParseTokens(_allowTags);
        }

        public IReadOnlyList<string> GetParsedDenyTags()
        {
            return _parsedDenyTags ??= XeTagFilter.ParseTokens(_denyTags);
        }

        public bool HasExplicitAllowTags => GetParsedAllowTags().Count > 0;

        public bool MatchesItem(Item candidate)
        {
            if (candidate == null || candidate.Removed) { return false; }

            var allow = GetParsedAllowTags();
            var deny = GetParsedDenyTags();
            if (allow.Count == 0 && deny.Count == 0) { return true; }

            return XeTagFilter.MatchesTokens(
                candidate.Prefab.Identifier.Value,
                candidate.Prefab.Category.ToString(),
                candidate.GetTags(),
                allow,
                deny);
        }

        public bool MatchesPrefab(ItemPrefab prefab)
        {
            if (prefab == null) { return false; }

            var allow = GetParsedAllowTags();
            var deny = GetParsedDenyTags();
            if (allow.Count == 0 && deny.Count == 0) { return true; }

            return XeTagFilter.MatchesTokens(
                prefab.Identifier.Value,
                prefab.Category.ToString(),
                prefab.Tags,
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
                using var slotSnap = XenoEnergistics.Storage.XeInventorySnapshot.SnapshotSlot(inv, slot);
                for (int idx = 0; idx < slotSnap.Count; idx++)
                {
                    var it = slotSnap[idx];
                    if (it == null || it.Removed) { continue; }
                    if (it.GetComponent<XeStorageCellComponent>() != null)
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
                using var slotSnap = XenoEnergistics.Storage.XeInventorySnapshot.SnapshotSlot(inv, slot);
                for (int idx = 0; idx < slotSnap.Count; idx++)
                {
                    var it = slotSnap[idx];
                    if (it == null || it.Removed) { continue; }
                    if (it.GetComponent<XeEnergyCellComponent>() != null)
                    {
                        result.Add(it);
                    }
                }
            }
            return result;
        }

        private void OnDriveBayChanged(ItemContainer container)
        {
            XenoEnergistics.Power.XeEnergyPoolService.MarkDirty();
            if (!Authority.IsServerAuthority || item == null || item.Removed) { return; }
            if (!XeRuntime.IsMainThread)
            {
                XeServices.Network?.MarkTopologyDirty();
                return;
            }
            // AE2 AppEngCellInventory pattern: immediately persist & unmount any storage cell that left this drive bay
            // so the cell item carries up-to-date SerializedPayload the instant it enters a player's hands.
            XeServices.Storage?.OnDriveBayInventoryChanged(item.ID);
            XeServices.Network?.MarkTopologyDirty(item.ID);
        }
    }
}
