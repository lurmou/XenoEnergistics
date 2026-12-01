using System;
using Barotrauma;
using XenoEnergistics;
using XenoEnergistics.Core;
using XenoEnergistics.Power;

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Logistics network controller providing bandwidth capacity along xe_data wire graphs,
    /// optional native ID card tag permissions, 1-slot emergency UPS battery support (any mobilebattery),
    /// and staggered recovery delay (0..30s) for heavy nodes after blackout.
    /// </summary>
    public sealed class XeControllerComponent : ItemComponent
    {
        private static readonly Identifier MobileBatteryTag = new("mobilebattery");

        private float _recoveryElapsed;
        private bool _wasMainPowered = true;

        [Serialize(16, IsPropertySaveable.Yes, description: "Maximum number of XE nodes supported by this controller."), Editable(1, 256)]
        public int MaxBandwidth { get; set; } = 16;

        [Serialize("", IsPropertySaveable.Yes, description: "Comma-separated ID card tags allowed to edit XE bus/drive/network settings (empty = all crew)."), Editable]
        public string AdminIdTags { get; set; } = string.Empty;

        [Serialize("", IsPropertySaveable.Yes, description: "Comma-separated ID card tags allowed to queue XE craft/deconstruct orders (empty = all crew)."), Editable]
        public string CraftIdTags { get; set; } = string.Empty;

        [Serialize("", IsPropertySaveable.Yes, description: "Serialized XE automated stock-maintenance, refill, and deconstruction rules.")]
        public string AutoRulesBlob { get; set; } = string.Empty;

        [Serialize("", IsPropertySaveable.Yes, description: "Serialized XE wireless bindings for vanilla textdisplay/numberdisplay items.")]
        public string VanillaDisplayBindingsBlob { get; set; } = string.Empty;

        [Serialize("", IsPropertySaveable.Yes, description: "Serialized XE wireless ship power device enrollments.")]
        public string WirelessPowerDevicesBlob { get; set; } = string.Empty;

        [Serialize(0, IsPropertySaveable.Yes, description: "Active XE wireless power distribution profile (0=Normal, 1=SilentRunning, 2=Combat, 3=EmergencyBattery).")]
        public int WirelessPowerProfile { get; set; } = 0;

        [Serialize(true, IsPropertySaveable.Yes, description: "Automatically refill any 0% depletable item in the grid that has a fabricator refill recipe.")]
        public bool AutoRefillEmpty { get; set; } = true;

        [Serialize(5f, IsPropertySaveable.Yes, description: "Delay (0-30s) before heavy XE nodes resume after power loss recovery (core stays 0s)."), Editable(0f, 30f)]
        public float RestartDelaySeconds { get; set; } = 5f;

        public bool IsOnEmergencyUps { get; private set; }
        public bool CanRunHeavyNodes { get; private set; } = true;

        public XeControllerComponent(Item item, ContentXElement element)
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

        public XeControllerConfig GetConfig()
        {
            return new XeControllerConfig
            {
                AdminIdTags = AdminIdTags ?? string.Empty,
                CraftIdTags = CraftIdTags ?? string.Empty,
                RestartDelaySeconds = Math.Clamp(RestartDelaySeconds, 0f, 30f)
            };
        }

        public void ApplyConfig(XeControllerConfig config)
        {
            AdminIdTags = config?.AdminIdTags?.Trim() ?? string.Empty;
            CraftIdTags = config?.CraftIdTags?.Trim() ?? string.Empty;
            if (config != null)
            {
                RestartDelaySeconds = Math.Clamp(config.RestartDelaySeconds, 0f, 30f);
            }
            if (Authority.IsServerAuthority && item != null && !item.Removed)
            {
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
        }

        public bool TickEmergencyUps(float deltaTime, bool hasGridOrHubPower)
        {
            if (item == null || item.Removed || item.ParentInventory != null || deltaTime < 0f)
            {
                IsOnEmergencyUps = false;
                CanRunHeavyNodes = false;
                return false;
            }

            float dt = Math.Max(0f, deltaTime);
            Item? upsBattery = FindEmergencyBattery();

            if (hasGridOrHubPower)
            {
                IsOnEmergencyUps = false;
                if (upsBattery != null && upsBattery.Condition < upsBattery.MaxCondition)
                {
                    upsBattery.Condition = Math.Min(upsBattery.MaxCondition, upsBattery.Condition + 2.5f * dt);
                }

                if (!_wasMainPowered)
                {
                    _recoveryElapsed = 0f;
                }
                else
                {
                    _recoveryElapsed += dt;
                }
                _wasMainPowered = true;

                float delay = Math.Clamp(RestartDelaySeconds, 0f, 30f);
                CanRunHeavyNodes = _recoveryElapsed >= delay;
                return true;
            }

            _wasMainPowered = false;
            _recoveryElapsed = 0f;
            CanRunHeavyNodes = false;

            // Core-only UPS preservation: drain inserted mobilebattery gently (~2.7 min on 100% battery)
            if (upsBattery != null && upsBattery.Condition > 0.25f)
            {
                upsBattery.Condition = Math.Max(0f, upsBattery.Condition - 0.6f * dt);
                IsOnEmergencyUps = upsBattery.Condition > 0.05f;
                return IsOnEmergencyUps;
            }

            // Secondary UPS backup from XE drive Energy Cells on same submarine
            if (item.Submarine != null && XeEnergyPoolService.TryDrawEmergencyWatts(item.Submarine.ID, 120f, dt))
            {
                IsOnEmergencyUps = true;
                return true;
            }

            IsOnEmergencyUps = false;
            return false;
        }

        private Item? FindEmergencyBattery()
        {
            var inv = item?.GetComponent<ItemContainer>()?.Inventory;
            if (inv == null) { return null; }
            for (int i = 0; i < inv.Capacity; i++)
            {
                foreach (var it in inv.GetItemsAt(i))
                {
                    if (it != null && !it.Removed && (it.HasTag(MobileBatteryTag) || it.Prefab.Identifier == "batterycell" || it.Prefab.Identifier == "fulguriumbatterycell"))
                    {
                        return it;
                    }
                }
            }
            return null;
        }
    }
}
