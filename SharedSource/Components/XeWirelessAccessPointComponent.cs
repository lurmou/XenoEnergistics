using System;
using XenoEnergistics;
using XenoEnergistics.Core;

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Wall-mounted XE Wireless Access Point that serves handheld XE Wireless Terminals within range.
    /// </summary>
    public sealed class XeWirelessAccessPointComponent : ItemComponent
    {
        [Serialize(2500f, IsPropertySaveable.Yes, description: "Wireless signal radius in pixels for handheld XE terminals."), Editable(300f, 10000f, 0)]
        public float WirelessRange { get; set; } = 2500f;

        public XeWirelessAccessPointComponent(Item item, ContentXElement element)
            : base(item, element)
        {
        }

        public override void OnItemLoaded()
        {
            base.OnItemLoaded();
            XenoEnergistics.Network.XeNodeRegistry.Register(item);
            if (Authority.IsServerAuthority && !item.Removed)
            {
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
        }

        public override void OnMapLoaded()
        {
            base.OnMapLoaded();
            XenoEnergistics.Network.XeNodeRegistry.Register(item);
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
            base.RemoveComponentSpecific();
            if (Authority.IsServerAuthority && item != null)
            {
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
        }
    }
}
