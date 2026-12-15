using XenoEnergistics;
using XenoEnergistics.Core;

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Shared/server logic for the XE All-in-One Logistics Host Terminal (or handheld Wireless Terminal).
    /// </summary>
    public partial class XeTerminalComponent : ItemComponent
    {
        [Serialize(false, IsPropertySaveable.No, description: "If true, this terminal acts as a handheld wireless terminal connecting via Host AP modules.")]
        public bool IsWireless { get; set; }

        public XeTerminalComponent(Item item, ContentXElement element)
            : base(item, element)
        {
            OnClientInit();
        }

        partial void OnClientInit();
        partial void OnClientRemoved();

        public override void OnItemLoaded()
        {
            base.OnItemLoaded();
            XenoEnergistics.Network.XeNodeRegistry.Register(item);

            if (Authority.IsServerAuthority && !item.Removed && !IsWireless)
            {
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
        }

        public override void OnMapLoaded()
        {
            base.OnMapLoaded();
            XenoEnergistics.Network.XeNodeRegistry.Register(item);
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
            if (Authority.IsServerAuthority && item != null && !IsWireless)
            {
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
            OnClientRemoved();
            base.RemoveComponentSpecific();
        }
    }
}
