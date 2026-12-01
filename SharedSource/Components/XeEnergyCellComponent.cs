using System;
using Barotrauma;
using XenoEnergistics.Power;

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Alien-infused XE energy storage cell inserted into XE ME Drives.
    /// Charge persists directly in Barotrauma's native item.Condition (0..100%) so unplugging
    /// or moving the cell preserves exact charge and renders a native condition/charge bar.
    /// </summary>
    public sealed class XeEnergyCellComponent : ItemComponent
    {
        [Serialize(2500f, IsPropertySaveable.Yes, description: "Energy capacity in Barotrauma watt-minutes (vanilla battery = 2000)."), Editable(100f, 100000f)]
        public float CapacityWMin { get; set; } = 2500f;

        [Serialize(1500f, IsPropertySaveable.Yes, description: "Maximum charge/discharge transfer rate in Watts (vanilla battery = 1000)."), Editable(100f, 50000f)]
        public float MaxTransferWatts { get; set; } = 1500f;

        public float ChargeRatio
        {
            get
            {
                if (item == null || item.MaxCondition <= 0f) { return 0f; }
                return Math.Clamp(item.Condition / item.MaxCondition, 0f, 1f);
            }
        }

        public float StoredWMin => Math.Max(0f, CapacityWMin) * ChargeRatio;

        public XeEnergyCellComponent(Item item, ContentXElement element)
            : base(item, element)
        {
        }

        public void SetStoredWMin(float wMin)
        {
            if (item == null || item.Removed || item.MaxCondition <= 0f) { return; }
            float cap = Math.Max(1f, CapacityWMin);
            float ratio = Math.Clamp(wMin / cap, 0f, 1f);
            item.Condition = ratio * item.MaxCondition;
        }

        public override void OnItemLoaded()
        {
            base.OnItemLoaded();
            XeEnergyPoolService.MarkDirty();
        }

        public override void OnMapLoaded()
        {
            base.OnMapLoaded();
            XeEnergyPoolService.MarkDirty();
        }

        protected override void RemoveComponentSpecific()
        {
            XeEnergyPoolService.MarkDirty();
            base.RemoveComponentSpecific();
        }
    }
}
