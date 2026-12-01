using System;
using ELN;
using ELN.Core;

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Wall-mounted ELN Wireless Access Point that serves handheld ELN Wireless Terminals within range.
    /// </summary>
    public sealed class ElnWirelessAccessPointComponent : ItemComponent
    {
        [Serialize(2500f, IsPropertySaveable.Yes, description: "Wireless signal radius in pixels for handheld ELN terminals."), Editable(300f, 10000f, 0)]
        public float WirelessRange { get; set; } = 2500f;

        public ElnWirelessAccessPointComponent(Item item, ContentXElement element)
            : base(item, element)
        {
        }

        public override void OnItemLoaded()
        {
            base.OnItemLoaded();
            ELN.Network.ElnNodeRegistry.Register(item);
            if (Authority.IsServerAuthority && !item.Removed)
            {
                ElnServices.Network?.MarkTopologyDirty(item.ID);
            }
        }

        public override void OnMapLoaded()
        {
            base.OnMapLoaded();
            ELN.Network.ElnNodeRegistry.Register(item);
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
            base.RemoveComponentSpecific();
            if (Authority.IsServerAuthority && item != null)
            {
                ElnServices.Network?.MarkTopologyDirty(item.ID);
            }
        }
    }
}
