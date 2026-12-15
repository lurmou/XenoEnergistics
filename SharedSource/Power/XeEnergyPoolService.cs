using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using XenoEnergistics.Network;

namespace XenoEnergistics.Power
{
    public enum XePowerHubMode
    {
        XeOnly = 0,
        PeakShave = 1,
        FullEmergency = 2
    }

    public readonly struct XeEnergyDispatchDecision
    {
        public readonly float ChargeWatts;
        public readonly float DischargeWatts;

        public XeEnergyDispatchDecision(float chargeWatts, float dischargeWatts)
        {
            ChargeWatts = chargeWatts;
            DischargeWatts = dischargeWatts;
        }
    }

    public sealed class XeGridEnergySnapshot
    {
        public int SubmarineId { get; init; }
        public float StoredWMin { get; init; }
        public float CapacityWMin { get; init; }
        public float MaxTransferWatts { get; init; }
        public float NetFlowWatts { get; init; }
        public float EtaSeconds { get; init; }
        public float EmaNetFlowWatts { get; init; }
        public float ReserveRatio { get; init; }
        public float ChargeRateLimitRatio { get; init; }
        public int MountedEnergyCellCount { get; init; }
        public XePowerHubMode Mode { get; init; }
        public float ChargeRatio => CapacityWMin > 0.001f ? Math.Clamp(StoredWMin / CapacityWMin, 0f, 1f) : 0f;
    }

    /// <summary>
    /// O(1) aggregated XE energy storage pool per submarine backed by XeEnergyCellComponent drives.
    /// Uses GTO-inspired hysteresis deadband (no self-charge oscillation), strict mode control,
    /// EMA flow smoothing, and 1.0s batched writeback to physical item.Condition.
    /// </summary>
    public static class XeEnergyPoolService
    {
        public const float SurplusChargeRatio = 1.05f;
        public const float DeficitDischargeRatio = 0.98f;
        public const float DefaultXeReserveRatio = 0.15f;
        public const float EmaFlowTauSeconds = 5.0f;
        private const float SyncBatchIntervalSeconds = 1.0f;

        private sealed class SubEnergyPool
        {
            public int SubmarineId;
            public readonly List<XeEnergyCellComponent> Cells = new();
            public float TotalStoredWMin;
            public float TotalCapacityWMin;
            public float MaxTransferWatts;
            public float LastNetFlowWatts;
            public float EmaNetFlowWatts;
            public bool EmaSeeded;
            public bool ConditionDirty;
        }

        private static readonly Dictionary<int, SubEnergyPool> PoolsBySub = new();
        private static bool _dirty = true;
        private static float _writebackAccum;

        public static void MarkDirty()
        {
            _dirty = true;
        }

        public static XeEnergyDispatchDecision ComputeBidirectionalDispatch(
            float gridPowerWatts,
            float gridLoadWatts,
            float storedWMin,
            float capacityWMin,
            float maxChargeWatts,
            float maxDischargeWatts,
            XePowerHubMode mode,
            float reserveRatio = DefaultXeReserveRatio)
        {
            if (capacityWMin <= 0.01f)
            {
                return default;
            }

            float safePower = Math.Max(0f, gridPowerWatts);
            float safeLoad = Math.Max(0f, gridLoadWatts);
            float safeStored = Math.Clamp(storedWMin, 0f, capacityWMin);

            // Hysteresis upper threshold: absorb surplus only when grid clearly overproduces
            if (safePower > Math.Max(1f, safeLoad) * SurplusChargeRatio && safeStored < capacityWMin - 0.01f && maxChargeWatts > 0.01f)
            {
                float surplus = Math.Max(0f, safePower - safeLoad);
                float charge = Math.Min(maxChargeWatts, surplus);
                return new XeEnergyDispatchDecision(charge, 0f);
            }

            // Hysteresis lower threshold: supply ship deficit unless XeOnly
            if (mode != XePowerHubMode.XeOnly && safeLoad > Math.Max(0.1f, safePower) / 1.0f && safePower < safeLoad * DeficitDischargeRatio && maxDischargeWatts > 0.01f)
            {
                float floorWMin = mode == XePowerHubMode.FullEmergency
                    ? 0f
                    : capacityWMin * Math.Clamp(reserveRatio, 0f, 0.90f);
                if (safeStored > floorWMin + 0.01f)
                {
                    float deficit = Math.Max(0f, safeLoad - safePower);
                    float discharge = Math.Min(maxDischargeWatts, deficit);
                    return new XeEnergyDispatchDecision(0f, discharge);
                }
            }

            return default;
        }

        public static float ComputeAdaptiveChargeWatts(
            float currentChargeWatts,
            float gridVoltage,
            float rawPowerWatts,
            float rawLoadWatts,
            float storedWMin,
            float capacityWMin,
            float maxChargeWatts,
            bool isDischarging,
            float tickSeconds = 1f / 60f)
        {
            if (isDischarging || capacityWMin <= 0.01f || storedWMin >= capacityWMin - 0.05f || maxChargeWatts <= 0.5f || rawPowerWatts < 0.5f)
            {
                return 0f;
            }

            float maxToFull = Math.Max(0f, (capacityWMin - storedWMin) * 60f / Math.Max(0.001f, tickSeconds));
            float capW = Math.Min(maxChargeWatts, maxToFull);
            if (capW <= 0.5f)
            {
                return 0f;
            }

            float cur = Math.Clamp(currentChargeWatts, 0f, capW);

            // Immediate surplus absorption when raw power clearly exceeds raw load
            if (rawPowerWatts > Math.Max(1f, rawLoadWatts) * SurplusChargeRatio)
            {
                float surplus = Math.Min(capW, Math.Max(0f, rawPowerWatts - rawLoadWatts));
                return Math.Max(cur, surplus);
            }

            // Severe sag abort: yield immediately so PeakShave/FullEmergency can discharge on next tick
            if (gridVoltage < 0.88f)
            {
                return 0f;
            }

            // Mild sag backoff: ramp down fast to preserve reactor headroom
            if (gridVoltage < 0.94f)
            {
                float stepDown = Math.Max(40f, capW * 0.08f);
                return Math.Max(0f, cur - stepDown);
            }

            // Steady hold deadband: lock onto exact reactor/outpost headroom without oscillation
            if (gridVoltage < 0.99f)
            {
                return cur;
            }

            // Healthy steady grid / docked outpost (>= 0.99V): ramp up smoothly toward capW
            float stepUp = Math.Max(15f, capW * 0.02f);
            return Math.Min(capW, cur + stepUp);
        }

        public static float UpdateEma(float current, float sample, float deltaTimeSeconds, float tauSeconds, bool seeded)
        {
            if (!seeded || tauSeconds <= 0.01f)
            {
                return sample;
            }
            float dt = Math.Max(0f, deltaTimeSeconds);
            if (dt <= 0f) { return current; }
            float alpha = 1f - MathF.Exp(-dt / tauSeconds);
            return current + (sample - current) * Math.Clamp(alpha, 0f, 1f);
        }

        public static float ComputeEtaSeconds(float storedWMin, float capacityWMin, float netFlowWatts)
        {
            if (capacityWMin <= 0.01f) { return 0f; }
            if (netFlowWatts > 15f)
            {
                float remaining = Math.Max(0f, capacityWMin - storedWMin);
                return (remaining / netFlowWatts) * 60f;
            }
            if (netFlowWatts < -15f)
            {
                float avail = Math.Max(0f, storedWMin);
                return -(avail / Math.Abs(netFlowWatts)) * 60f;
            }
            return 0f;
        }

        public static string FormatEtaLabel(float etaSeconds)
        {
            if (Math.Abs(etaSeconds) < 0.5f) { return "--"; }
            float abs = Math.Min(Math.Abs(etaSeconds), 35999f);
            int mins = (int)(abs / 60f);
            int secs = (int)(abs % 60f);
            string prefix = etaSeconds > 0f ? "+" : "-";
            return mins > 0 ? $"{prefix}{mins}m{secs:D2}s" : $"{prefix}{secs}s";
        }

        public static bool DecomposeEta(float etaSeconds, out bool isCharging, out int minutes, out int seconds)
        {
            if (Math.Abs(etaSeconds) < 0.5f)
            {
                isCharging = false;
                minutes = 0;
                seconds = 0;
                return false;
            }
            isCharging = etaSeconds > 0f;
            float abs = Math.Min(Math.Abs(etaSeconds), 35999f);
            minutes = (int)(abs / 60f);
            seconds = (int)(abs % 60f);
            return true;
        }

        public static XeGridEnergySnapshot GetSnapshot(int submarineId)
        {
            EnsureFresh();
            ResolveSubHubTuning(submarineId, out var hubMode, out float reserveRatio, out float chargeLimitRatio);
            if (submarineId == 0 || !PoolsBySub.TryGetValue(submarineId, out var pool))
            {
                return new XeGridEnergySnapshot
                {
                    SubmarineId = submarineId,
                    ReserveRatio = reserveRatio,
                    ChargeRateLimitRatio = chargeLimitRatio,
                    Mode = hubMode
                };
            }

            float flowForEta = pool.EmaSeeded ? pool.EmaNetFlowWatts : pool.LastNetFlowWatts;
            if (Math.Abs(flowForEta) < 1f && Math.Abs(pool.LastNetFlowWatts) >= 1f)
            {
                flowForEta = pool.LastNetFlowWatts;
            }
            float eta = ComputeEtaSeconds(pool.TotalStoredWMin, pool.TotalCapacityWMin, flowForEta);
            return new XeGridEnergySnapshot
            {
                SubmarineId = submarineId,
                StoredWMin = pool.TotalStoredWMin,
                CapacityWMin = pool.TotalCapacityWMin,
                MaxTransferWatts = pool.MaxTransferWatts,
                NetFlowWatts = pool.LastNetFlowWatts,
                EmaNetFlowWatts = pool.EmaSeeded ? pool.EmaNetFlowWatts : pool.LastNetFlowWatts,
                EtaSeconds = eta,
                ReserveRatio = reserveRatio,
                ChargeRateLimitRatio = chargeLimitRatio,
                MountedEnergyCellCount = pool.Cells.Count,
                Mode = hubMode
            };
        }

        public static void ApplyEnergyDeltaWatts(int submarineId, float netChargeWatts, float deltaTimeSeconds)
        {
            if (submarineId == 0 || deltaTimeSeconds <= 0f) { return; }
            EnsureFresh();
            if (!PoolsBySub.TryGetValue(submarineId, out var pool) || pool.TotalCapacityWMin <= 0.01f)
            {
                return;
            }

            pool.LastNetFlowWatts = netChargeWatts;
            pool.EmaNetFlowWatts = UpdateEma(pool.EmaNetFlowWatts, netChargeWatts, deltaTimeSeconds, EmaFlowTauSeconds, pool.EmaSeeded);
            pool.EmaSeeded = true;
            if (Math.Abs(netChargeWatts) <= 0.01f) { return; }

            float deltaWMin = netChargeWatts * (deltaTimeSeconds / 60f);
            float next = Math.Clamp(pool.TotalStoredWMin + deltaWMin, 0f, pool.TotalCapacityWMin);
            if (Math.Abs(next - pool.TotalStoredWMin) > 0.0001f)
            {
                pool.TotalStoredWMin = next;
                pool.ConditionDirty = true;
            }
        }

        public static void ClearNetFlow(int submarineId)
        {
            if (submarineId == 0) { return; }
            if (PoolsBySub.TryGetValue(submarineId, out var pool))
            {
                pool.LastNetFlowWatts = 0f;
                pool.EmaNetFlowWatts = UpdateEma(pool.EmaNetFlowWatts, 0f, 1f / 60f, EmaFlowTauSeconds, pool.EmaSeeded);
                if (Math.Abs(pool.EmaNetFlowWatts) < 5f)
                {
                    pool.EmaNetFlowWatts = 0f;
                }
            }
        }

        public static bool CanSupplyShipWirelessFromPool(
            float storedWMin,
            float capacityWMin,
            XePowerHubMode mode,
            float reserveRatio = DefaultXeReserveRatio)
        {
            if (capacityWMin <= 0.01f || mode == XePowerHubMode.XeOnly)
            {
                return false;
            }
            float floor = ComputeAllowedEmergencyFloorWMin(capacityWMin, mode, reserveRatio, forShipWireless: true);
            return storedWMin > floor + 0.05f;
        }

        public static float ComputeAllowedEmergencyFloorWMin(
            float capacityWMin,
            XePowerHubMode mode,
            float reserveRatio = DefaultXeReserveRatio,
            bool forShipWireless = true)
        {
            if (capacityWMin <= 0.01f)
            {
                return 0f;
            }
            if (!forShipWireless)
            {
                return 0f;
            }
            if (mode == XePowerHubMode.XeOnly)
            {
                return capacityWMin;
            }
            if (mode == XePowerHubMode.PeakShave)
            {
                return capacityWMin * Math.Clamp(reserveRatio, 0f, 0.90f);
            }
            return 0f;
        }

        public static bool TryDrawEmergencyWatts(int submarineId, float watts, float deltaTimeSeconds)
        {
            return TryDrawWattsAboveFloor(submarineId, watts, deltaTimeSeconds, 0f);
        }

        public static bool TryDrawWattsAboveFloor(int submarineId, float watts, float deltaTimeSeconds, float floorWMin)
        {
            if (submarineId == 0 || watts <= 0f || deltaTimeSeconds <= 0f) { return false; }
            EnsureFresh();
            if (!PoolsBySub.TryGetValue(submarineId, out var pool) || pool.TotalCapacityWMin <= 0.01f)
            {
                return false;
            }

            float safeFloor = Math.Clamp(floorWMin, 0f, pool.TotalCapacityWMin);
            float avail = pool.TotalStoredWMin - safeFloor;
            float drainWMin = watts * (deltaTimeSeconds / 60f);
            if (avail <= 0.05f || avail < drainWMin * 0.25f)
            {
                return false;
            }

            pool.TotalStoredWMin = Math.Max(safeFloor, pool.TotalStoredWMin - drainWMin);
            pool.LastNetFlowWatts = -watts;
            pool.EmaNetFlowWatts = UpdateEma(pool.EmaNetFlowWatts, -watts, deltaTimeSeconds, EmaFlowTauSeconds, pool.EmaSeeded);
            pool.EmaSeeded = true;
            pool.ConditionDirty = true;
            return true;
        }

        public static void Tick(float deltaTime)
        {
            if (!Authority.IsServerAuthority) { return; }
            EnsureFresh();

            _writebackAccum += Math.Max(0f, deltaTime);
            if (_writebackAccum < SyncBatchIntervalSeconds)
            {
                return;
            }
            _writebackAccum = 0f;
            FlushDirtyPoolsToItems();
        }

        public static void FlushAllCellsToItems()
        {
            foreach (var pool in PoolsBySub.Values)
            {
                pool.ConditionDirty = true;
            }
            FlushDirtyPoolsToItems();
        }

        public static XePowerHubMode ResolveSubHubMode(int submarineId)
        {
            ResolveSubHubTuning(submarineId, out var mode, out _, out _);
            return mode;
        }

        public static void ResolveSubHubTuning(int submarineId, out XePowerHubMode mode, out float reserveRatio, out float chargeRateLimitRatio)
        {
            mode = XePowerHubMode.PeakShave;
            reserveRatio = DefaultXeReserveRatio;
            chargeRateLimitRatio = 1.0f;
            if (submarineId == 0) { return; }

            var controllers = XeNodeRegistry.GetControllers();
            for (int i = 0; i < controllers.Count; i++)
            {
                var c = controllers[i];
                if (c != null && !c.Removed && c.ParentInventory == null && c.Submarine?.ID == submarineId)
                {
                    var comp = c.GetComponent<XeControllerComponent>();
                    if (comp != null)
                    {
                        mode = comp.HubMode;
                        reserveRatio = Math.Clamp(comp.ReserveRatio, 0f, 0.80f);
                        chargeRateLimitRatio = Math.Clamp(comp.ChargeRateLimitRatio, 0.10f, 1.0f);
                        return;
                    }
                }
            }
        }

        private static void EnsureFresh()
        {
            if (_dirty)
            {
                RebuildPools();
            }
        }

        private static void RebuildPools()
        {
            // Persist any pending charge before rebuilding cell list
            FlushDirtyPoolsToItems();
            _dirty = false;
            PoolsBySub.Clear();

            var nodes = XeNodeRegistry.GetNodes();
            for (int i = 0; i < nodes.Count; i++)
            {
                var driveItem = nodes[i];
                if (driveItem == null || driveItem.Removed || driveItem.ParentInventory != null || driveItem.Submarine == null)
                {
                    continue;
                }
                if (driveItem.ConditionPercentage < XeGridBuilder.MinConditionPercentage)
                {
                    continue;
                }

                var driveComp = driveItem.GetComponent<XeDriveComponent>();
                if (driveComp == null) { continue; }

                var grid = XeServices.Network?.GetGridForEntity(driveItem.ID);
                if (grid != null && !grid.IsOnline)
                {
                    // Allow energy pool to discharge even if grid is in emergency/UPS, but skip damaged drives
                }

                var energyCells = driveComp.GetPluggedEnergyCellItems();
                if (energyCells.Count == 0) { continue; }

                int subId = driveItem.Submarine.ID;
                if (!PoolsBySub.TryGetValue(subId, out var pool))
                {
                    pool = new SubEnergyPool { SubmarineId = subId };
                    PoolsBySub[subId] = pool;
                }

                for (int c = 0; c < energyCells.Count; c++)
                {
                    var cellComp = energyCells[c].GetComponent<XeEnergyCellComponent>();
                    if (cellComp == null) { continue; }
                    pool.Cells.Add(cellComp);
                    pool.TotalCapacityWMin += Math.Max(0f, cellComp.CapacityWMin);
                    pool.TotalStoredWMin += cellComp.StoredWMin;
                    pool.MaxTransferWatts += Math.Max(0f, cellComp.MaxTransferWatts);
                }
            }
        }

        private static void FlushDirtyPoolsToItems()
        {
            foreach (var pool in PoolsBySub.Values)
            {
                if (!pool.ConditionDirty || pool.TotalCapacityWMin <= 0.01f) { continue; }
                pool.ConditionDirty = false;
                float ratio = Math.Clamp(pool.TotalStoredWMin / pool.TotalCapacityWMin, 0f, 1f);
                for (int i = 0; i < pool.Cells.Count; i++)
                {
                    var cell = pool.Cells[i];
                    if (cell.Item == null || cell.Item.Removed) { continue; }
                    cell.SetStoredWMin(cell.CapacityWMin * ratio);
                }
            }
        }

        public static void Reset()
        {
            FlushDirtyPoolsToItems();
            PoolsBySub.Clear();
            _dirty = true;
            _writebackAccum = 0f;
        }
    }
}
