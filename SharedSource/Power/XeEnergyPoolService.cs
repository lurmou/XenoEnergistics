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
        public float MaxChargeWatts { get; init; }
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
    /// Uses reactor-inertia-friendly slew-rate limited charging, linear end-of-charge tapering,
    /// upstream-only charge gating (never drains ship vanilla batteries), EMA flow smoothing,
    /// and 1.0s batched writeback to physical item.Condition.
    /// </summary>
    public static class XeEnergyPoolService
    {
        public const float SurplusChargeRatio = 1.10f;
        public const float DeficitDischargeRatio = 0.92f;
        public const float DefaultXeReserveRatio = 0.15f;
        public const float EmaFlowTauSeconds = 5.0f;
        public const float DischargeToChargeCooldownSeconds = 1.5f;

        // Reactor-friendly slew-rate limits (Barotrauma AutoTemp reactor tracks ~350-600 W/s comfortably)
        public const float MaxChargeRampUpWattsPerSec = 160f;
        public const float MaxChargeRampDownWattsPerSec = 260f;
        public const float MaxBrownoutRampDownWattsPerSec = 420f;
        public const float OvervoltageAbsorbRampUpWattsPerSec = 1800f;
        public const float EndOfChargeTaperSeconds = 4.0f;
        public const float MinTaperWindowWMin = 10.0f;
        public const float FullChargeSnapRemainingWMin = 1.0f;
        public const float MinFinishChargeWatts = 20.0f;

        // Low-charge smooth discharge taper threshold (matches vanilla PowerContainer.cs:480-483)
        public const float LowChargeDischargeTaperThreshold = 0.10f;

        /// <summary>
        /// Computes the instantaneous maximum safe discharge wattage for the XE Energy Pool
        /// at Battery priority, enforcing HubMode/ReserveRatio floor and vanilla PowerContainer's
        /// linear &lt;10% low-charge output taper so discharge never cliff-drops when nearing empty/reserve.
        /// </summary>
        public static float ComputeEffectiveDischargeMaxWatts(
            float storedWMin,
            float capacityWMin,
            float reserveRatio,
            float maxTransferWatts,
            XePowerHubMode mode,
            float tickSeconds = 1f / 60f)
        {
            if (capacityWMin <= 0.01f || maxTransferWatts <= 0.01f || mode == XePowerHubMode.XeOnly)
            {
                return 0f;
            }

            float floor = mode == XePowerHubMode.FullEmergency
                ? 0f
                : capacityWMin * Math.Clamp(reserveRatio, 0f, 0.90f);
            float usableWMin = Math.Max(0f, storedWMin - floor);
            if (usableWMin <= 0.01f)
            {
                return 0f;
            }

            float usableCapWMin = Math.Max(0.01f, capacityWMin - floor);
            float usableRatio = Math.Clamp(usableWMin / usableCapWMin, 0f, 1f);
            float lowChargeScale = usableRatio < LowChargeDischargeTaperThreshold
                ? Math.Clamp(usableRatio / LowChargeDischargeTaperThreshold, 0f, 1f)
                : 1f;

            float dt = Math.Clamp(tickSeconds, 0.001f, 0.25f);
            float maxAvailFromStored = usableWMin * 60f / dt;
            float maxOut = Math.Min(maxTransferWatts * lowChargeScale, maxAvailFromStored);
            return maxOut > 0.5f ? maxOut : 0f;
        }

        // Smooth in-line wireless brownout assist slew rates (retained for pure unit tests)
        public const float MaxWirelessAssistRampUpWattsPerSec = 420f;
        public const float MaxWirelessAssistRampDownWattsPerSec = 200f;

        private const float SyncBatchIntervalSeconds = 1.0f;

        private sealed class SubEnergyPool
        {
            public int SubmarineId;
            public readonly List<XeEnergyCellComponent> Cells = new();
            public readonly List<float> CellStoredWMin = new();
            public float TotalStoredWMin;
            public float TotalCapacityWMin;
            public float MaxChargeWatts;
            public float MaxTransferWatts;
            public float LastNetFlowWatts;
            public float EmaNetFlowWatts;
            public bool EmaSeeded;
            public bool ConditionDirty;
        }

        private static bool IsCellStillPluggedOnSub(XeEnergyCellComponent? cell, int subId)
        {
            return cell?.Item is { Removed: false } ci &&
                   ci.ParentInventory?.Owner is Item owner &&
                   !owner.Removed &&
                   owner.Submarine?.ID == subId &&
                   owner.GetComponent<XeDriveComponent>() != null;
        }

        private static void ApplyDeltaToPoolCells(SubEnergyPool pool, float deltaWMin)
        {
            int count = Math.Min(pool.Cells.Count, pool.CellStoredWMin.Count);
            if (count == 0 || Math.Abs(deltaWMin) <= 0.00001f || !float.IsFinite(deltaWMin))
            {
                return;
            }

            if (deltaWMin > 0f)
            {
                float totalHeadroom = 0f;
                for (int i = 0; i < count; i++)
                {
                    if (!IsCellStillPluggedOnSub(pool.Cells[i], pool.SubmarineId)) { continue; }
                    float cap = Math.Max(0f, pool.Cells[i].CapacityWMin);
                    totalHeadroom += Math.Max(0f, cap - pool.CellStoredWMin[i]);
                }
                if (totalHeadroom > 0.00001f)
                {
                    float toAdd = Math.Min(deltaWMin, totalHeadroom);
                    for (int i = 0; i < count; i++)
                    {
                        if (!IsCellStillPluggedOnSub(pool.Cells[i], pool.SubmarineId)) { continue; }
                        float cap = Math.Max(0f, pool.Cells[i].CapacityWMin);
                        float headroom = Math.Max(0f, cap - pool.CellStoredWMin[i]);
                        if (headroom > 0f)
                        {
                            pool.CellStoredWMin[i] = Math.Clamp(pool.CellStoredWMin[i] + toAdd * (headroom / totalHeadroom), 0f, cap);
                        }
                    }
                }
            }
            else
            {
                float totalAvail = 0f;
                for (int i = 0; i < count; i++)
                {
                    if (!IsCellStillPluggedOnSub(pool.Cells[i], pool.SubmarineId)) { continue; }
                    totalAvail += Math.Max(0f, pool.CellStoredWMin[i]);
                }
                if (totalAvail > 0.00001f)
                {
                    float toDrain = Math.Min(-deltaWMin, totalAvail);
                    for (int i = 0; i < count; i++)
                    {
                        if (!IsCellStillPluggedOnSub(pool.Cells[i], pool.SubmarineId)) { continue; }
                        float stored = Math.Max(0f, pool.CellStoredWMin[i]);
                        if (stored > 0f)
                        {
                            float cap = Math.Max(0f, pool.Cells[i].CapacityWMin);
                            pool.CellStoredWMin[i] = Math.Clamp(stored - toDrain * (stored / totalAvail), 0f, cap);
                        }
                    }
                }
            }

            float newTotal = 0f;
            for (int i = 0; i < count; i++)
            {
                if (!IsCellStillPluggedOnSub(pool.Cells[i], pool.SubmarineId)) { continue; }
                newTotal += pool.CellStoredWMin[i];
            }
            pool.TotalStoredWMin = Math.Clamp(newTotal, 0f, pool.TotalCapacityWMin);
        }

        private static readonly Dictionary<int, SubEnergyPool> PoolsBySub = new();
        private static bool _dirty = true;
        private static float _writebackAccum;
        private static float _emptyRescanAccum;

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
            if (mode != XePowerHubMode.XeOnly && safeLoad > Math.Max(0.1f, safePower) && safePower < safeLoad * DeficitDischargeRatio && maxDischargeWatts > 0.01f)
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

        /// <summary>
        /// Reactor-inertia-friendly slew-rate limited charging controller:
        /// - Never cliff-drops active charge to 0W on a live grid (eliminates >2.0V junction box overvoltage spikes &amp; sawtooth oscillation).
        /// - Smoothly tapers charging down to 0W across the final ~15 seconds of capacity (matching vanilla PowerContainer).
        /// - Strictly blocks charging when no real upstream generator (Reactor/Outpost) is active or when ship vanilla batteries are discharging.
        /// - Actively absorbs sudden overvoltage spikes (V &gt; 1.25V) and eases back down gently afterward.
        /// </summary>
        public static float ComputeSmoothChargeWatts(
            float currentChargeWatts,
            float gridVoltage,
            float rawPowerWatts,
            float rawLoadWatts,
            float upstreamGeneratorWatts,
            float vanillaBatteryOutputWatts,
            float storedWMin,
            float capacityWMin,
            float maxChargeWatts,
            bool isDischarging,
            float dischargeCooldownSeconds = 0f,
            float tickSeconds = 1f / 60f)
        {
            float dt = Math.Clamp(tickSeconds, 0.001f, 0.25f);
            float cur = Math.Max(0f, currentChargeWatts);

            // Dead grid or empty pool: immediate zero is safe because Grid.Power ~ 0 cannot cause overvoltage.
            if (capacityWMin <= 0.01f || gridVoltage < 0.50f || rawPowerWatts < 5f)
            {
                return 0f;
            }

            float remainingWMin = Math.Max(0f, capacityWMin - storedWMin);
            if (remainingWMin <= FullChargeSnapRemainingWMin)
            {
                // Clean finite-time cutoff (matching vanilla PowerContainer's 1 W*min end window): zero eternal 2-3kW trickle.
                if (cur <= MinFinishChargeWatts + 1f) { return 0f; }
                float down = Math.Max(0f, cur - MaxChargeRampDownWattsPerSec * dt);
                return down <= MinFinishChargeWatts + 1f ? 0f : down;
            }

            float safeMaxChg = Math.Max(0f, maxChargeWatts);
            float maxToFull = remainingWMin * 60f / dt;
            float taperWindow = Math.Max(MinTaperWindowWMin, safeMaxChg * (EndOfChargeTaperSeconds / 60f));
            float taperFactor = Math.Clamp(remainingWMin / taperWindow, 0f, 1f);
            float finishFloorW = Math.Min(safeMaxChg, MinFinishChargeWatts);
            float effectiveCapW = Math.Min(Math.Max(finishFloorW, safeMaxChg * taperFactor), maxToFull);

            float maxRampUp = MaxChargeRampUpWattsPerSec * dt;
            float maxRampDown = MaxChargeRampDownWattsPerSec * dt;

            // Strict upstream generation gate: never steal power from ship vanilla batteries or charge during discharge/cooldown.
            bool upstreamCanCharge =
                !isDischarging &&
                dischargeCooldownSeconds <= 0.001f &&
                upstreamGeneratorWatts > 10f &&
                vanillaBatteryOutputWatts <= 10f &&
                effectiveCapW > 0.5f;

            if (!upstreamCanCharge)
            {
                if (isDischarging && gridVoltage < 0.90f)
                {
                    // Already in deficit: ramp down slightly faster so Battery-priority discharge takes over cleanly without spiking.
                    return Math.Max(0f, cur - MaxBrownoutRampDownWattsPerSec * dt);
                }
                return Math.Max(0f, cur - maxRampDown);
            }

            // If user lowered the charge cap or cell entered end-of-charge taper, ease smoothly down instead of cliff-dropping.
            if (cur > effectiveCapW)
            {
                float targetDown = Math.Max(effectiveCapW, cur - maxRampDown);
                return Math.Min(targetDown, maxToFull);
            }

            // Active overvoltage surge cushion (e.g., Captain abruptly cuts 2000W engine -> V spikes > 1.25V):
            // quickly absorb real upstream surplus into remaining battery headroom to protect junction boxes.
            if (gridVoltage > 1.25f && upstreamGeneratorWatts > Math.Max(1f, rawLoadWatts) * SurplusChargeRatio)
            {
                float surplus = Math.Max(0f, upstreamGeneratorWatts - rawLoadWatts) * 0.85f;
                float absorbTarget = Math.Min(effectiveCapW, Math.Max(cur, surplus));
                float fastStep = OvervoltageAbsorbRampUpWattsPerSec * dt;
                return Math.Min(absorbTarget, cur + fastStep);
            }

            // Healthy steady grid / docked outpost (0.97V..1.25V): smooth reactor-friendly ramp up toward effectiveCapW.
            if (gridVoltage >= 0.97f)
            {
                return Math.Min(effectiveCapW, cur + maxRampUp);
            }

            // Hold deadband (0.92V..0.97V): reactor is near steady-state limit -> hold exact headroom with zero oscillation.
            if (gridVoltage >= 0.92f)
            {
                return Math.Min(cur, effectiveCapW);
            }

            // Brownout / heavy ship maneuver (0.50V..0.92V): smooth proportional backoff (never cliff-drop to 0W).
            float severity = Math.Clamp((0.92f - gridVoltage) / 0.30f, 0.35f, 1.0f);
            float brownoutStep = (MaxChargeRampDownWattsPerSec + (MaxBrownoutRampDownWattsPerSec - MaxChargeRampDownWattsPerSec) * severity) * dt;
            return Math.Max(0f, cur - brownoutStep);
        }

        /// <summary>
        /// Smooth in-line wireless load assist for single-wire (power_in) hubs:
        /// gently offloads wireless demand onto the XE Energy Matrix when main grid sags below 0.90V,
        /// holds steady in [0.90V, 0.97V], and gently hands load back to the reactor above 0.97V.
        /// </summary>
        public static float ComputeSmoothWirelessAssistWatts(
            float currentAssistWatts,
            float gridVoltage,
            float wirelessDemandWatts,
            float maxDischargeWatts,
            bool canDrawFromPool,
            float tickSeconds = 1f / 60f)
        {
            float dt = Math.Clamp(tickSeconds, 0.001f, 0.25f);
            float cur = Math.Max(0f, currentAssistWatts);
            float maxAllowed = canDrawFromPool
                ? Math.Min(Math.Max(0f, wirelessDemandWatts), Math.Max(0f, maxDischargeWatts))
                : 0f;

            if (!canDrawFromPool || maxAllowed <= 0.5f)
            {
                // Pool empty or XeOnly: cannot assist anymore
                return 0f;
            }

            if (cur > maxAllowed)
            {
                cur = maxAllowed;
            }

            if (gridVoltage < 0.90f)
            {
                float stepUp = MaxWirelessAssistRampUpWattsPerSec * dt;
                return Math.Min(maxAllowed, cur + stepUp);
            }

            if (gridVoltage < 0.97f)
            {
                return cur;
            }

            float stepDown = MaxWirelessAssistRampDownWattsPerSec * dt;
            float next = Math.Max(0f, cur - stepDown);
            return next < 1f ? 0f : next;
        }

        public static float UpdateEma(float current, float sample, float deltaTimeSeconds, float tauSeconds, bool seeded) =>
            XeMath.UpdateEma(current, sample, deltaTimeSeconds, tauSeconds, seeded);

        public static float ComputeEtaSeconds(
            float storedWMin,
            float capacityWMin,
            float netFlowWatts,
            XePowerHubMode mode = XePowerHubMode.FullEmergency,
            float reserveRatio = 0f)
        {
            if (!float.IsFinite(storedWMin) || !float.IsFinite(capacityWMin) || !float.IsFinite(netFlowWatts))
            {
                return 0f;
            }
            if (capacityWMin <= 0.01f) { return 0f; }
            if (netFlowWatts > XePowerTelemetry.FlowIdleDeadbandWatts)
            {
                float remaining = Math.Max(0f, capacityWMin - storedWMin);
                return (remaining / netFlowWatts) * 60f;
            }
            if (netFlowWatts < -XePowerTelemetry.FlowIdleDeadbandWatts)
            {
                float floor = mode == XePowerHubMode.PeakShave
                    ? capacityWMin * Math.Clamp(reserveRatio, 0f, 0.90f)
                    : 0f;
                float avail = Math.Max(0f, storedWMin - floor);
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

            // Single authoritative source on ClientOnly: never differentiate quantized Item.Condition.
            if (Authority.IsClientOnly && XePowerTelemetrySync.TryGetSyncedSnapshot(submarineId, out var synced))
            {
                float syncedEta = ComputeEtaSeconds(
                    synced.StoredWMin,
                    synced.CapacityWMin,
                    XePowerTelemetry.ResolveFlowForEta(synced.NetFlowWatts, synced.EmaNetFlowWatts),
                    hubMode,
                    reserveRatio);
                return new XeGridEnergySnapshot
                {
                    SubmarineId = submarineId,
                    StoredWMin = synced.StoredWMin,
                    CapacityWMin = synced.CapacityWMin,
                    MaxChargeWatts = synced.MaxChargeWatts,
                    MaxTransferWatts = synced.MaxTransferWatts,
                    NetFlowWatts = synced.NetFlowWatts,
                    EmaNetFlowWatts = synced.EmaNetFlowWatts,
                    EtaSeconds = syncedEta,
                    ReserveRatio = reserveRatio,
                    ChargeRateLimitRatio = chargeLimitRatio,
                    MountedEnergyCellCount = synced.MountedEnergyCellCount,
                    Mode = hubMode
                };
            }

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

            float liveStoredWMin = pool.TotalStoredWMin;
            int mountedCount = pool.Cells.Count;
            if (!Authority.IsServerAuthority)
            {
                float sumStored = 0f, sumCap = 0f, sumMaxChg = 0f, sumMaxDis = 0f;
                int liveCount = 0;
                for (int i = 0; i < pool.Cells.Count; i++)
                {
                    var cell = pool.Cells[i];
                    if (!IsCellStillPluggedOnSub(cell, submarineId)) { continue; }
                    sumStored += cell.StoredWMin;
                    sumCap += Math.Max(0f, cell.CapacityWMin);
                    sumMaxChg += cell.EffectiveMaxChargeWatts;
                    sumMaxDis += cell.EffectiveMaxDischargeWatts;
                    liveCount++;
                }
                liveStoredWMin = sumStored;
                pool.TotalStoredWMin = sumStored;
                pool.TotalCapacityWMin = sumCap;
                pool.MaxChargeWatts = sumMaxChg;
                pool.MaxTransferWatts = sumMaxDis;
                mountedCount = liveCount;
            }

            float flowForEta = XePowerTelemetry.ResolveFlowForEta(pool.LastNetFlowWatts, pool.EmaSeeded ? pool.EmaNetFlowWatts : pool.LastNetFlowWatts);
            float eta = ComputeEtaSeconds(liveStoredWMin, pool.TotalCapacityWMin, flowForEta, hubMode, reserveRatio);
            return new XeGridEnergySnapshot
            {
                SubmarineId = submarineId,
                StoredWMin = liveStoredWMin,
                CapacityWMin = pool.TotalCapacityWMin,
                MaxChargeWatts = pool.MaxChargeWatts,
                MaxTransferWatts = pool.MaxTransferWatts,
                NetFlowWatts = pool.LastNetFlowWatts,
                EmaNetFlowWatts = pool.EmaSeeded ? pool.EmaNetFlowWatts : pool.LastNetFlowWatts,
                EtaSeconds = eta,
                ReserveRatio = reserveRatio,
                ChargeRateLimitRatio = chargeLimitRatio,
                MountedEnergyCellCount = mountedCount,
                Mode = hubMode
            };
        }

        public static void SetAuthoritativeFlow(int submarineId, float instantNetFlowWatts, float emaNetFlowWatts)
        {
            if (submarineId == 0 || !float.IsFinite(instantNetFlowWatts) || !float.IsFinite(emaNetFlowWatts)) { return; }
            if (PoolsBySub.TryGetValue(submarineId, out var pool))
            {
                pool.LastNetFlowWatts = instantNetFlowWatts;
                pool.EmaNetFlowWatts = emaNetFlowWatts;
                pool.EmaSeeded = true;
            }
        }

        public static void ApplyEnergyDeltaWatts(int submarineId, float netChargeWatts, float deltaTimeSeconds)
        {
            if (submarineId == 0 || deltaTimeSeconds <= 0f || !float.IsFinite(netChargeWatts) || !float.IsFinite(deltaTimeSeconds)) { return; }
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
            float prev = pool.TotalStoredWMin;
            ApplyDeltaToPoolCells(pool, deltaWMin);
            if (Math.Abs(pool.TotalStoredWMin - prev) > 0.0001f)
            {
                pool.ConditionDirty = true;
            }
        }

        public static bool TryConsumeKilojoules(int submarineId, float kilojoules)
        {
            if (!float.IsFinite(kilojoules)) { return false; }
            if (kilojoules <= 0f) { return true; }
            if (submarineId == 0) { return false; }
            EnsureFresh();
            if (!PoolsBySub.TryGetValue(submarineId, out var pool) || pool.TotalCapacityWMin <= 0.01f)
            {
                return false;
            }

            float needWMin = kilojoules * (1000f / 60f);
            if (pool.TotalStoredWMin + 0.001f < needWMin)
            {
                return false;
            }

            ApplyDeltaToPoolCells(pool, -needWMin);
            pool.ConditionDirty = true;
            return true;
        }

        public static void ClearNetFlow(int submarineId, float deltaTimeSeconds = 1f / 60f)
        {
            if (submarineId == 0) { return; }
            if (PoolsBySub.TryGetValue(submarineId, out var pool))
            {
                pool.LastNetFlowWatts = 0f;
                pool.EmaNetFlowWatts = UpdateEma(pool.EmaNetFlowWatts, 0f, Math.Clamp(deltaTimeSeconds, 0.001f, 0.25f), EmaFlowTauSeconds, pool.EmaSeeded);
                if (Math.Abs(pool.EmaNetFlowWatts) < XePowerTelemetry.FlowIdleDeadbandWatts * 0.5f)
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
            if (submarineId == 0 ||
                !float.IsFinite(watts) || !float.IsFinite(deltaTimeSeconds) || !float.IsFinite(floorWMin) ||
                watts <= 0f || deltaTimeSeconds <= 0f)
            {
                return false;
            }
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

            float actualDrain = Math.Min(drainWMin, avail);
            ApplyDeltaToPoolCells(pool, -actualDrain);
            pool.LastNetFlowWatts = -watts;
            pool.EmaNetFlowWatts = UpdateEma(pool.EmaNetFlowWatts, -watts, deltaTimeSeconds, EmaFlowTauSeconds, pool.EmaSeeded);
            pool.EmaSeeded = true;
            pool.ConditionDirty = true;
            return true;
        }

        public static void Tick(float deltaTime)
        {
            if (!Authority.IsServerAuthority || !XeRuntime.IsActiveGameplayContext()) { return; }
            EnsureFresh();

            // Lightweight multi-sub/outpost late-load detector: rebuild if a loaded drive on an untracked sub holds energy cells.
            _emptyRescanAccum += Math.Max(0f, deltaTime);
            if (_emptyRescanAccum >= (PoolsBySub.Count == 0 ? 1.0f : 2.0f))
            {
                _emptyRescanAccum = 0f;
                if (HasUntrackedSubmarineWithEnergyCells())
                {
                    RebuildPools();
                }
            }

            _writebackAccum += Math.Max(0f, deltaTime);
            if (_writebackAccum < SyncBatchIntervalSeconds)
            {
                return;
            }
            _writebackAccum = 0f;
            FlushDirtyPoolsToItems();
        }

        private static bool HasUntrackedSubmarineWithEnergyCells()
        {
            var nodes = XeNodeRegistry.GetNodes();
            for (int i = 0; i < nodes.Count; i++)
            {
                var driveItem = nodes[i];
                if (driveItem == null || driveItem.Removed || driveItem.ParentInventory != null || driveItem.Submarine == null)
                {
                    continue;
                }
                if (PoolsBySub.ContainsKey(driveItem.Submarine.ID)) { continue; }
                if (driveItem.ConditionPercentage < XeGridBuilder.MinConditionPercentage) { continue; }
                var driveComp = driveItem.GetComponent<XeDriveComponent>();
                if (driveComp != null && driveComp.GetPluggedEnergyCellItems().Count > 0)
                {
                    return true;
                }
            }
            return false;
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

        public static XeControllerComponent? ResolvePrimaryController(int submarineId)
        {
            if (submarineId == 0) { return null; }

            var controllers = XeNodeRegistry.GetControllers();
            XeControllerComponent? best = null;
            bool bestHealthy = false;
            ushort bestId = ushort.MaxValue;
            for (int i = 0; i < controllers.Count; i++)
            {
                var c = controllers[i];
                if (c != null && !c.Removed && c.ParentInventory == null && c.Submarine?.ID == submarineId)
                {
                    var comp = c.GetComponent<XeControllerComponent>();
                    if (comp == null) { continue; }
                    bool healthy = comp.IsHealthy;
                    bool better = best == null ||
                                  (healthy && !bestHealthy) ||
                                  (healthy == bestHealthy && c.ID < bestId);
                    if (better)
                    {
                        best = comp;
                        bestHealthy = healthy;
                        bestId = c.ID;
                    }
                }
            }
            return best;
        }

        public static void ResolveSubHubTuning(int submarineId, out XePowerHubMode mode, out float reserveRatio, out float chargeRateLimitRatio)
        {
            mode = XePowerHubMode.PeakShave;
            reserveRatio = DefaultXeReserveRatio;
            chargeRateLimitRatio = 1.0f;
            var best = ResolvePrimaryController(submarineId);
            if (best != null)
            {
                mode = best.HubMode;
                reserveRatio = Math.Clamp(best.ReserveRatio, 0f, 0.80f);
                chargeRateLimitRatio = Math.Clamp(best.ChargeRateLimitRatio, 0.0f, 1.0f);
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
            if (!XeSessionLifecycle.CanCommitCacheFresh)
            {
                _dirty = true;
                return;
            }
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
                    float cap = Math.Max(0f, cellComp.CapacityWMin);
                    float stored = Math.Clamp(cellComp.StoredWMin, 0f, cap);
                    pool.Cells.Add(cellComp);
                    pool.CellStoredWMin.Add(stored);
                    pool.TotalCapacityWMin += cap;
                    pool.TotalStoredWMin += stored;
                    pool.MaxChargeWatts += cellComp.EffectiveMaxChargeWatts;
                    pool.MaxTransferWatts += cellComp.EffectiveMaxDischargeWatts;
                }
            }
        }

        public static void FlushDirtyPools() => FlushDirtyPoolsToItems();

        private static void FlushDirtyPoolsToItems()
        {
            if (!Authority.IsServerAuthority || !XeSessionLifecycle.CanTouchWorldEntities) { return; }
            foreach (var pool in PoolsBySub.Values)
            {
                if (!pool.ConditionDirty || pool.TotalCapacityWMin <= 0.01f) { continue; }
                pool.ConditionDirty = false;
                int count = Math.Min(pool.Cells.Count, pool.CellStoredWMin.Count);
                for (int i = 0; i < count; i++)
                {
                    var cell = pool.Cells[i];
                    if (!IsCellStillPluggedOnSub(cell, pool.SubmarineId)) { continue; }
                    cell.SetStoredWMin(pool.CellStoredWMin[i]);
                }
            }
        }

        public static void Reset()
        {
            PoolsBySub.Clear();
            _dirty = true;
            _writebackAccum = 0f;
            _emptyRescanAccum = 0f;
        }
    }
}
