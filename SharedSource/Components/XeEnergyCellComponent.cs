using System;
using Barotrauma;
using XenoEnergistics.Power;
#if CLIENT
using Microsoft.Xna.Framework;
#endif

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

        [Serialize(1500f, IsPropertySaveable.Yes, description: "Maximum discharge transfer rate in Watts (vanilla battery = 1000)."), Editable(100f, 50000f)]
        public float MaxTransferWatts { get; set; } = 1500f;

        [Serialize(0f, IsPropertySaveable.Yes, description: "Maximum charge rate in Watts (0 = auto-derived safe charge rate from MaxTransferWatts)."), Editable(0f, 50000f)]
        public float MaxChargeWatts { get; set; } = 0f;

        public float EffectiveMaxDischargeWatts => Math.Max(0f, MaxTransferWatts);

        public float EffectiveMaxChargeWatts => MaxChargeWatts > 0.5f
            ? MaxChargeWatts
            : Math.Clamp(Math.Max(0f, MaxTransferWatts) * 0.30f, 300f, 1200f);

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
            if (item == null || item.Removed || item.MaxCondition <= 0f || CapacityWMin <= 0.001f || !float.IsFinite(wMin)) { return; }
            float ratio = Math.Clamp(wMin / CapacityWMin, 0f, 1f);
            item.Condition = ratio * item.MaxCondition;
        }

        public override void Load(ContentXElement componentElement, bool usePrefabValues, IdRemap idRemap, bool isItemSwap)
        {
            base.Load(componentElement, usePrefabValues, idRemap, isItemSwap);
            XeEnergyPoolService.MarkDirty();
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

#if CLIENT
        public override void AddTooltipInfo(ref LocalizedString name, ref LocalizedString description)
        {
            int pct = Math.Clamp((int)MathF.Round(ChargeRatio * 100f), 0, 100);
            Color clr = pct < 20
                ? GUIStyle.Red
                : (pct < 40 ? GUIStyle.Orange : GUIStyle.Green);
            string hex = XMLExtensions.ToStringHex(clr);
            string cyanHex = XMLExtensions.ToStringHex(Color.LightCyan);
            float storedKj = StoredWMin * 0.06f;
            float capKj = Math.Max(0f, CapacityWMin) * 0.06f;

            name = $"{name} ‖color:{hex}‖[{pct}%]‖color:end‖";

            string ratePair = $"{EffectiveMaxChargeWatts / 1000f:0.0}/{EffectiveMaxDischargeWatts / 1000f:0.0}";
            string statusLine = TextManager.GetWithVariables(
                "xe.ecell.tooltip.status",
                ("%1", storedKj.ToString("0")),
                ("%2", capKj.ToString("0")),
                ("%3", $"{pct}%"),
                ("%4", ratePair),
                ("%5", hex),
                ("%6", cyanHex))
                .Fallback($"Charge: ‖color:{hex}‖{storedKj:0} / {capKj:0} kJ ({pct}%)‖color:end‖ | Chg/Dis ‖color:{cyanHex}‖{ratePair} kW‖color:end‖").Value;

            description = string.IsNullOrEmpty(description?.Value)
                ? statusLine
                : $"{statusLine}\n{description}";
        }
#endif
    }
}
