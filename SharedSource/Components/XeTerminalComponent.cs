using XenoEnergistics;
using XenoEnergistics.Core;
using XenoEnergistics.Storage;

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Shared/server logic for the XE Logistics Terminal.
    /// Binds to the terminal's native 4-slot deposit tray ItemContainer and triggers automatic
    /// storage absorption on OnContainedItemsChanged without losing unmatched/full/locked items.
    /// </summary>
    public partial class XeTerminalComponent : ItemComponent
    {
        private static readonly Identifier TrayChangedListenerId = new("XE_Terminal_TrayChanged");

        private bool _isAbsorbingTray;
        private Character? _lastSelector;

        [Serialize(false, IsPropertySaveable.No, description: "If true, this terminal acts as a handheld wireless terminal connecting via XE Wireless Access Points.")]
        public bool IsWireless { get; set; }

        public ItemContainer? DepositTray { get; private set; }

        public XeTerminalComponent(Item item, ContentXElement element)
            : base(item, element)
        {
            DepositTray = IsWireless ? null : item.GetComponent<ItemContainer>();
            OnClientInit();
        }

        partial void OnClientInit();
        partial void OnClientRemoved();

        public override void OnItemLoaded()
        {
            base.OnItemLoaded();
            XenoEnergistics.Network.XeNodeRegistry.Register(item);
            DepositTray = IsWireless ? null : item.GetComponent<ItemContainer>();

            if (Authority.IsServerAuthority && !item.Removed && !IsWireless)
            {
                DepositTray?.OnContainedItemsChanged.RegisterOverwriteExisting(TrayChangedListenerId, OnDepositTrayChanged);
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
        }

        public override void OnMapLoaded()
        {
            base.OnMapLoaded();
            XenoEnergistics.Network.XeNodeRegistry.Register(item);
        }

        public override bool Select(Character character)
        {
            _lastSelector = character;
            return base.Select(character);
        }

        public XeGridSnapshot? GetGridSnapshot()
        {
            return XeServices.Network?.ResolveGridForTerminal(item.ID);
        }

        protected override void RemoveComponentSpecific()
        {
            if (item != null)
            {
                XenoEnergistics.Network.XeNodeRegistry.Unregister(item.ID);
            }
            if (DepositTray != null)
            {
                DepositTray.OnContainedItemsChanged.TryDeregister(TrayChangedListenerId);
            }
            if (Authority.IsServerAuthority && item != null && !IsWireless)
            {
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
            _lastSelector = null;
            OnClientRemoved();
            base.RemoveComponentSpecific();
        }

        private void OnDepositTrayChanged(ItemContainer tray)
        {
            if (!Authority.IsServerAuthority || _isAbsorbingTray) { return; }
            if (item == null || item.Removed) { return; }
            if (item.Submarine?.Loading == true) { return; }
            if (tray?.Inventory == null || tray.Inventory.IsEmpty()) { return; }
            if (XeServices.Storage is not XeStorageService storageService) { return; }

            var actor = ResolveActiveActor();
            _isAbsorbingTray = true;
            try
            {
                var result = storageService.AbsorbDepositTray(item, tray, actor);
                if (!result.Success || result.MovedCount > 0)
                {
                    if (Authority.IsSingleplayer)
                    {
                        XeCommandBus.NotifyFeedback(item.ID, result);
                    }
                }
            }
            finally
            {
                _isAbsorbingTray = false;
            }
        }

        private Character? ResolveActiveActor()
        {
            if (_lastSelector != null &&
                !_lastSelector.Removed &&
                !_lastSelector.IsDead &&
                !_lastSelector.IsIncapacitated &&
                _lastSelector.SelectedItem == item)
            {
                return _lastSelector;
            }

            foreach (var c in Character.CharacterList)
            {
                if (c != null && !c.Removed && !c.IsDead && !c.IsIncapacitated && c.SelectedItem == item)
                {
                    return c;
                }
            }

            return null;
        }
    }
}
