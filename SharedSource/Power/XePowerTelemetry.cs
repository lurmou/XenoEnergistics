using System;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Network;

namespace XenoEnergistics.Power
{
    public readonly struct XeSubPowerBalance
    {
        public float TotalDemandW { get; init; }
        public float SupplyW { get; init; }
        public float VanillaBatteryW { get; init; }
        public float DischargeW { get; init; }
        public float ChargeW { get; init; }
        public float WirelessW { get; init; }
        public float XeSelfW { get; init; }
        public float CtrlW { get; init; }
        public float DriveW { get; init; }
        public float MachW { get; init; }
        public float DispW { get; init; }
        public float AccessPanelW { get; init; }
        public float BalanceW { get; init; }
        public bool IsShorePower { get; init; }
    }

    public enum XeChargeBand : byte
    {
        Healthy = 0,
        Warning = 1,
        Critical = 2
    }

    /// <summary>
    /// Single source of truth for fixed XE node power draw, energy pool flow smoothing,
    /// outpost shore-power detection, charge warning bands, and submarine power balance.
    /// Shared across XeNetworkService simulation and all Client UI/Display/HUD renderers.
    /// </summary>
    public static class XePowerTelemetry
    {
        public const float FlowIdleDeadbandWatts = 20f;
        public const float ChargeWarningThreshold = 0.35f;
        public const float ChargeCriticalMinThreshold = 0.16f;

        /// <summary>
        /// True only for fixed wall-mounted/installed XE powered nodes on a submarine.
        /// Explicitly excludes handheld tools (e.g. xe_wireless_terminal) and items inside inventories.
        /// </summary>
        public static bool IsFixedPoweredXeNode(Item? item)
        {
            if (item == null || item.Removed || item.ParentInventory != null)
            {
                return false;
            }
            XeNodeRegistry.GetCachedPowerComponents(item, out var controller, out var powered);
            return controller != null || powered != null;
        }

        /// <summary>
        /// Computes live active wattage for a fixed XE node.
        /// Matches simulation rules: damaged nodes below MinConditionPercentage draw 0 W,
        /// unhealthy controllers draw 0 W, and idle auto-assemblers/deconstructors draw 0 W.
        /// </summary>
        public static float GetActiveXeNodeWatts(
            Item? item,
            out XeControllerComponent? controller,
            out Powered? powered)
        {
            controller = null;
            powered = null;
            if (item == null || item.Removed || item.ParentInventory != null)
            {
                return 0f;
            }

            XeNodeRegistry.GetCachedPowerComponents(item, out controller, out powered);
            if (item.ConditionPercentage < XeGridBuilder.MinConditionPercentage)
            {
                return 0f;
            }

            if (controller != null)
            {
                return controller.IsHealthy ? Math.Max(0f, controller.PowerConsumption) : 0f;
            }

            if (powered == null)
            {
                return 0f;
            }

            if (powered is XeAutoAssemblerComponent asm)
            {
                return asm.IsCrafting ? Math.Max(0f, asm.PowerConsumption) : 0f;
            }

            return Math.Max(0f, powered.PowerConsumption);
        }

        public static void ComputeSubFixedXeNodeBreakdown(
            int subId,
            out float ctrlW,
            out float driveW,
            out float machW,
            out float dispW,
            out float accessPanelW,
            out int count)
        {
            ctrlW = 0f;
            driveW = 0f;
            machW = 0f;
            dispW = 0f;
            accessPanelW = 0f;
            count = 0;

            if (subId == 0) { return; }

            var nodes = XeNodeRegistry.GetNodes();
            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                if (node == null || node.Removed || node.ParentInventory != null || node.Submarine?.ID != subId)
                {
                    continue;
                }
                if (!IsFixedPoweredXeNode(node))
                {
                    continue;
                }

                count++;
                float w = GetActiveXeNodeWatts(node, out var controller, out var powered);
                if (controller != null)
                {
                    ctrlW += w;
                }
                else if (powered != null)
                {
                    if (node.GetComponent<XeDriveComponent>() != null) { driveW += w; }
                    else if (powered is XeAutoAssemblerComponent) { machW += w; }
                    else if (XeNodeRegistry.IsDisplayPanel(node.ID)) { dispW += w; }
                    else { accessPanelW += w; }
                }
            }
        }

        /// <summary>
        /// Pure test-friendly helper computing active wattage from raw node state.
        /// </summary>
        public static float ComputeNodeActiveWattsPure(
            bool isFixedPowered,
            float conditionPct,
            bool isController,
            bool isControllerHealthy,
            bool isAutoAssembler,
            bool isCrafting,
            float nominalPowerConsumption)
        {
            if (!isFixedPowered || conditionPct < XeGridBuilder.MinConditionPercentage)
            {
                return 0f;
            }
            if (isController)
            {
                return isControllerHealthy ? Math.Max(0f, nominalPowerConsumption) : 0f;
            }
            if (isAutoAssembler)
            {
                return isCrafting ? Math.Max(0f, nominalPowerConsumption) : 0f;
            }
            return Math.Max(0f, nominalPowerConsumption);
        }

        public static float GetEffectiveNetFlowWatts(in XeGridEnergySnapshot pool)
        {
            return Math.Abs(pool.EmaNetFlowWatts) > 0.5f ? pool.EmaNetFlowWatts : pool.NetFlowWatts;
        }

        public static XeChargeBand ClassifyChargeBand(float chargeRatio, float reserveRatio, bool isShedding = false)
        {
            if (isShedding || chargeRatio < Math.Max(ChargeCriticalMinThreshold, reserveRatio))
            {
                return XeChargeBand.Critical;
            }
            if (chargeRatio < ChargeWarningThreshold)
            {
                return XeChargeBand.Warning;
            }
            return XeChargeBand.Healthy;
        }

        /// <summary>
        /// True only when the submarine is docked to an actual Outpost / OutpostModule,
        /// NOT merely docked to another player shuttle mid-ocean.
        /// </summary>
        public static bool IsDockedToOutpost(int subId)
        {
            if (subId == 0 || Submarine.Loaded == null)
            {
                return false;
            }
            for (int i = 0; i < Submarine.Loaded.Count; i++)
            {
                var s = Submarine.Loaded[i];
                if (s == null || s.ID != subId) { continue; }
                if (s.DockedTo == null || !s.DockedTo.Any()) { return false; }
                foreach (var peer in s.DockedTo)
                {
                    if (peer?.Info != null &&
                        (peer.Info.Type == SubmarineType.Outpost || peer.Info.Type == SubmarineType.OutpostModule))
                    {
                        return true;
                    }
                }
                return false;
            }
            return false;
        }

        public static XeSubPowerBalance ComputeBalancePure(
            float supplyWatts,
            float vanillaBatteryWatts,
            float effectiveNetFlowWatts,
            float wirelessDemandWatts,
            float ctrlW,
            float driveW,
            float machW,
            float dispW,
            float accessPanelW,
            bool isShorePower)
        {
            float safeSupplyW = Math.Max(0f, supplyWatts);
            float safeBatW = Math.Max(0f, vanillaBatteryWatts);
            float dischargeW = Math.Max(0f, -effectiveNetFlowWatts);
            float chargeW = Math.Max(0f, effectiveNetFlowWatts);
            float wirelessW = Math.Max(0f, wirelessDemandWatts);
            float xeSelfW = ctrlW + driveW + machW + dispW + accessPanelW;
            float totalDemandW = wirelessW + xeSelfW + chargeW;
            float balanceW = safeSupplyW + safeBatW + dischargeW - totalDemandW;

            return new XeSubPowerBalance
            {
                TotalDemandW = totalDemandW,
                SupplyW = safeSupplyW,
                VanillaBatteryW = safeBatW,
                DischargeW = dischargeW,
                ChargeW = chargeW,
                WirelessW = wirelessW,
                XeSelfW = xeSelfW,
                CtrlW = ctrlW,
                DriveW = driveW,
                MachW = machW,
                DispW = dispW,
                AccessPanelW = accessPanelW,
                BalanceW = balanceW,
                IsShorePower = isShorePower
            };
        }

        public static XeSubPowerBalance ComputeSubPowerBalance(
            int subId,
            in XeGridEnergySnapshot poolSnap,
            in XeSubPowerGridSnapshot wpSnap,
            float supplyWatts,
            float vanillaBatteryWatts)
        {
            ComputeSubFixedXeNodeBreakdown(
                subId,
                out float ctrlW,
                out float driveW,
                out float machW,
                out float dispW,
                out float accessPanelW,
                out _);
            return ComputeBalancePure(
                supplyWatts,
                vanillaBatteryWatts,
                GetEffectiveNetFlowWatts(in poolSnap),
                wpSnap.TotalDemandWatts,
                ctrlW,
                driveW,
                machW,
                dispW,
                accessPanelW,
                IsDockedToOutpost(subId));
        }
    }
}
