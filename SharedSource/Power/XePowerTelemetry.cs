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
        public float OtherWiredLoadW { get; init; }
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
        public const float FlowIdleDeadbandWatts = 10f;
        public const float ChargeWarningThreshold = 0.35f;
        public const float ChargeCriticalMinThreshold = 0.16f;

        private static readonly System.Collections.Generic.HashSet<int> VisitedMetricGridIds = new();
        private static readonly System.Collections.Generic.Dictionary<int, float> AccountedLoadByGridId = new();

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

            return powered.IsActive ? Math.Max(0f, powered.PowerConsumption) : 0f;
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
            return ResolveFlowForDisplay(in pool);
        }

        /// <summary>
        /// Instantaneous authoritative flow for live power displays so header, matrix summary,
        /// trend status, and breakdown tooltip never disagree in sign or magnitude.
        /// </summary>
        public static float ResolveFlowForDisplay(in XeGridEnergySnapshot pool)
        {
            return Math.Abs(pool.NetFlowWatts) >= FlowIdleDeadbandWatts
                ? pool.NetFlowWatts
                : (Math.Abs(pool.NetFlowWatts) < 0.5f && Math.Abs(pool.EmaNetFlowWatts) >= FlowIdleDeadbandWatts
                    ? 0f
                    : pool.NetFlowWatts);
        }

        /// <summary>
        /// Uses smoothed EMA flow for steady ETA estimates, falling back immediately to instantaneous
        /// flow whenever direction flips or EMA lags near zero.
        /// </summary>
        public static float ResolveFlowForEta(float instantFlowW, float emaFlowW)
        {
            if (Math.Abs(instantFlowW) < FlowIdleDeadbandWatts)
            {
                return 0f;
            }
            if (Math.Abs(emaFlowW) >= FlowIdleDeadbandWatts && Math.Sign(emaFlowW) == Math.Sign(instantFlowW))
            {
                return emaFlowW;
            }
            return instantFlowW;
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
            bool isShorePower,
            float otherWiredLoadW = 0f)
        {
            float safeSupplyW = Math.Max(0f, supplyWatts);
            float safeBatW = Math.Max(0f, vanillaBatteryWatts);
            float dischargeW = Math.Max(0f, -effectiveNetFlowWatts);
            float chargeW = Math.Max(0f, effectiveNetFlowWatts);
            float wirelessW = Math.Max(0f, wirelessDemandWatts);
            float safeOtherWiredW = Math.Max(0f, otherWiredLoadW);
            float xeSelfW = ctrlW + driveW + machW + dispW + accessPanelW;
            float totalDemandW = wirelessW + safeOtherWiredW + xeSelfW + chargeW;
            float balanceW = safeSupplyW + safeBatW + dischargeW - totalDemandW;

            return new XeSubPowerBalance
            {
                TotalDemandW = totalDemandW,
                SupplyW = safeSupplyW,
                VanillaBatteryW = safeBatW,
                DischargeW = dischargeW,
                ChargeW = chargeW,
                WirelessW = wirelessW,
                OtherWiredLoadW = safeOtherWiredW,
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

        /// <summary>
        /// Computes deduplicated per-grid supply, vanilla battery output, peak voltage, and
        /// non-XE / non-enrolled physically wired load (OtherWiredLoadW = grid.Load - wiredXeAndHostAndCharge)
        /// so total demand reconciles directly against total supply without phantom +1000 kW margin.
        /// </summary>
        public static void ComputeSubGridMetrics(
            int subId,
            out float supplyWatts,
            out float vanillaBatteryWatts,
            out float gridVoltage,
            out float otherWiredLoadWatts)
        {
            supplyWatts = 0f;
            vanillaBatteryWatts = 0f;
            gridVoltage = 0f;
            otherWiredLoadWatts = 0f;
            if (subId == 0) { return; }

            VisitedMetricGridIds.Clear();
            AccountedLoadByGridId.Clear();

            var ctrls = XeNodeRegistry.GetControllers();
            bool hasWiredControllerGrid = false;
            float totalDistinctGridLoadW = 0f;
            for (int i = 0; i < ctrls.Count; i++)
            {
                var c = ctrls[i];
                if (c == null || c.Removed || c.ParentInventory != null || c.Submarine?.ID != subId) { continue; }
                var comp = c.GetComponent<XeControllerComponent>();
                if (comp == null || !comp.IsHealthy) { continue; }

                var grid = comp.PowerInConn?.Grid ?? comp.PowerBusConn?.Grid;
                if (grid != null)
                {
                    hasWiredControllerGrid = true;
                    AccountedLoadByGridId.TryGetValue(grid.ID, out float acc);
                    AccountedLoadByGridId[grid.ID] = acc + Math.Max(0f, comp.CurrPowerConsumption);

                    if (VisitedMetricGridIds.Add(grid.ID))
                    {
                        var breakdown = XeGridPowerAnalyzer.AnalyzeGrid(grid);
                        supplyWatts += breakdown.UpstreamGeneratorWatts;
                        vanillaBatteryWatts += breakdown.VanillaBatteryOutputWatts;
                        if (breakdown.GridVoltage > gridVoltage) { gridVoltage = breakdown.GridVoltage; }
                        totalDistinctGridLoadW += Math.Max(0f, grid.Load);
                    }
                }
            }

            if (hasWiredControllerGrid)
            {
                var nodes = XeNodeRegistry.GetNodes();
                for (int i = 0; i < nodes.Count; i++)
                {
                    var node = nodes[i];
                    if (node == null || node.Removed || node.ParentInventory != null || node.Submarine?.ID != subId) { continue; }
                    XeNodeRegistry.GetCachedPowerComponents(node, out var nCtrl, out var nPow);
                    if (nCtrl != null || nPow == null) { continue; }
                    var nGrid = XeWirelessPowerGridService.GetPowerIn(nPow)?.Grid;
                    if (nGrid != null && VisitedMetricGridIds.Contains(nGrid.ID))
                    {
                        AccountedLoadByGridId.TryGetValue(nGrid.ID, out float acc);
                        AccountedLoadByGridId[nGrid.ID] = acc + Math.Max(0f, nPow.CurrPowerConsumption);
                    }
                }

                float totalAccountedW = 0f;
                foreach (var v in AccountedLoadByGridId.Values)
                {
                    totalAccountedW += v;
                }
                otherWiredLoadWatts = Math.Max(0f, totalDistinctGridLoadW - totalAccountedW);
                return;
            }

            // Fallback when submarine has no wired controller grid: read only THIS submarine's reactors (never connected outpost/shuttle).
            if (Submarine.Loaded != null)
            {
                for (int i = 0; i < Submarine.Loaded.Count; i++)
                {
                    var s = Submarine.Loaded[i];
                    if (s == null || s.ID != subId) { continue; }
                    var reactors = SubmarineEntityIndex.GetSnapshot(s).Reactors;
                    for (int r = 0; r < reactors.Count; r++)
                    {
                        var reactor = reactors[r].Reactor;
                        float outW = Math.Max(0f, -reactor.CurrPowerConsumption);
                        if (outW <= 0.1f && reactor.PowerOn && reactor.TurbineOutput > 0.5f && reactor.MaxPowerOutput > 0.1f)
                        {
                            outW = reactor.MaxPowerOutput * Math.Clamp(reactor.TurbineOutput / 100f, 0f, 1f);
                        }
                        supplyWatts += outW;
                    }
                    break;
                }
            }
        }

        public static void SumSubmarineWiredHubDispatch(
            int subId,
            out float unwiredXeWatts,
            out float appliedChargeWatts,
            out float appliedDischargeWatts)
        {
            unwiredXeWatts = 0f;
            appliedChargeWatts = 0f;
            appliedDischargeWatts = 0f;
            if (subId == 0) { return; }
            var ctrls = XeNodeRegistry.GetControllers();
            for (int i = 0; i < ctrls.Count; i++)
            {
                var c = ctrls[i];
                if (c == null || c.Removed || c.ParentInventory != null || c.Submarine?.ID != subId) { continue; }
                var hc = c.GetComponent<XeControllerComponent>();
                if (hc == null || !hc.IsHealthy) { continue; }
                unwiredXeWatts += Math.Max(0f, hc.WirelessLoadWatts - hc.ShipWirelessLoadWatts);
                if (hc.HasWiredPowerInput)
                {
                    appliedChargeWatts += Math.Max(0f, hc.AppliedChargeWatts);
                    appliedDischargeWatts += Math.Max(0f, hc.AppliedDischargeWatts);
                }
            }
        }

        public static XeSubPowerBalance ComputeSubPowerBalance(
            int subId,
            in XeGridEnergySnapshot poolSnap,
            in XeSubPowerGridSnapshot wpSnap,
            float supplyWatts,
            float vanillaBatteryWatts,
            float otherWiredLoadWatts = 0f)
        {
            ComputeSubFixedXeNodeBreakdown(
                subId,
                out float ctrlW,
                out float driveW,
                out float machW,
                out float dispW,
                out float accessPanelW,
                out _);

            if (Authority.IsClientOnly && XePowerTelemetrySync.TryGetSyncedSnapshot(subId, out var auth))
            {
                float authFlowW = (auth.AppliedChargeWatts > 0.5f || auth.AppliedDischargeWatts > 0.5f)
                    ? (auth.AppliedChargeWatts - auth.AppliedDischargeWatts)
                    : auth.NetFlowWatts;
                return ComputeBalancePure(
                    auth.SupplyWatts,
                    auth.VanillaBatteryWatts,
                    authFlowW,
                    auth.WirelessTotalDemandWatts,
                    ctrlW,
                    driveW,
                    machW,
                    dispW,
                    accessPanelW,
                    auth.IsShorePower,
                    auth.OtherWiredLoadWatts);
            }

            float flowWatts;
            if (wpSnap.HasSyncedHubDispatch)
            {
                flowWatts = wpSnap.AppliedChargeWatts - wpSnap.AppliedDischargeWatts;
            }
            else
            {
                SumSubmarineWiredHubDispatch(subId, out _, out float liveChgW, out float liveDisW);
                flowWatts = (liveChgW > 0.5f || liveDisW > 0.5f)
                    ? liveChgW - liveDisW
                    : ResolveFlowForDisplay(in poolSnap);
            }
            return ComputeBalancePure(
                supplyWatts,
                vanillaBatteryWatts,
                flowWatts,
                wpSnap.TotalDemandWatts,
                ctrlW,
                driveW,
                machW,
                dispW,
                accessPanelW,
                IsDockedToOutpost(subId),
                otherWiredLoadWatts);
        }
    }
}
