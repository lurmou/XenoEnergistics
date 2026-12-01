using System;
using XenoEnergistics;
using XenoEnergistics.Core;

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Wall-mounted XE Wireless Network Bridge that merges wire graphs of online bridges
    /// sharing the same channel within range and on the same/docked friendly submarine.
    /// </summary>
    public sealed class XeWirelessBridgeComponent : ItemComponent
    {
        private int _channel = 1;
        private float _bridgeRange = 3000f;

        [Serialize(1, IsPropertySaveable.Yes, description: "Wireless bridge channel (1-99). Online bridges on the same channel and team merge their XE wire graphs."), Editable(1, 99)]
        public int Channel
        {
            get => _channel;
            set
            {
                int clamped = Math.Clamp(value, 1, 99);
                if (_channel != clamped)
                {
                    _channel = clamped;
                    if (Authority.IsServerAuthority && item != null && !item.Removed)
                    {
                        XeServices.Network?.MarkTopologyDirty(item.ID);
                    }
                }
            }
        }

        [Serialize(3000f, IsPropertySaveable.Yes, description: "Maximum wireless bridge link range in pixels."), Editable(300f, 12000f, 0)]
        public float BridgeRange
        {
            get => _bridgeRange;
            set
            {
                float clamped = Math.Clamp(value, 300f, 12000f);
                if (MathF.Abs(_bridgeRange - clamped) > 0.01f)
                {
                    _bridgeRange = clamped;
                    if (Authority.IsServerAuthority && item != null && !item.Removed)
                    {
                        XeServices.Network?.MarkTopologyDirty(item.ID);
                    }
                }
            }
        }

        public XeWirelessBridgeComponent(Item item, ContentXElement element)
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
