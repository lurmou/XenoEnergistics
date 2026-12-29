using System;
using Barotrauma;
using Microsoft.Xna.Framework;
using XenoEnergistics;
using XenoEnergistics.Core;
using XenoEnergistics.Network;
using XenoEnergistics.Power;

namespace Barotrauma.Items.Components
{
    public sealed partial class XeControllerComponent
    {
        public float GetExternalGridInputWatts()
        {
            var grid = powerIn?.Grid;
            if (grid == null)
            {
                return 0f;
            }
            if (_lastGridBreakdown.UpstreamGeneratorWatts > 0.01f || _lastGridBreakdown.VanillaBatteryOutputWatts > 0.01f)
            {
                return _lastGridBreakdown.UpstreamGeneratorWatts;
            }
            return XeGridPowerAnalyzer.AnalyzeGrid(grid).UpstreamGeneratorWatts;
        }

        public override float GetCurrentPowerConsumption(Connection? connection = null)
        {
            if (!IsHealthy || item?.Submarine == null)
            {
                _desiredChargeWatts = 0f;
                _appliedChargeWatts = 0f;
                _appliedDischargeWatts = 0f;
                return 0f;
            }

            if (connection != powerIn || !HasWiredPowerInput)
            {
                if (!HasWiredPowerInput)
                {
                    _desiredChargeWatts = 0f;
                    _appliedChargeWatts = 0f;
                    _appliedDischargeWatts = 0f;
                }
                return 0f;
            }

            // On single-port <input name="power" maxwires="1" />, XeControllerComponent ALWAYS reports
            // positive load (self + wireless + smooth charging). Reverse discharge at Battery priority
            // is registered concurrently by sibling XePowerBusEmitterComponent on the same wire.
            currPowerConsumption = PowerConsumption + Math.Max(0f, WirelessLoadWatts);
            if (_desiredChargeWatts > 0.5f)
            {
                _appliedChargeWatts = _desiredChargeWatts;
                currPowerConsumption += _desiredChargeWatts;
            }
            else
            {
                _appliedChargeWatts = 0f;
            }

            item.GetComponent<Repairable>()?.AdjustPowerConsumption(ref currPowerConsumption);
            return currPowerConsumption;
        }

        public override PowerRange MinMaxPowerOut(Connection conn, float load = 0f)
        {
            // Reverse discharge is emitted exclusively by companion XePowerBusEmitterComponent
            // so load and Battery-priority discharge coexist cleanly on the single power wire.
            return PowerRange.Zero;
        }

        public override float GetConnectionPowerOut(Connection conn, float power, PowerRange minMaxPower, float load)
        {
            return 0f;
        }

        internal bool ShouldRegisterPowerBusEmitter()
        {
            if (!IsHealthy || item?.Submarine == null || !HasWiredPowerInput || HubMode == XePowerHubMode.XeOnly)
            {
                _appliedDischargeWatts = 0f;
                return false;
            }

            var snap = XeEnergyPoolService.GetSnapshot(item.Submarine.ID);
            if (snap.CapacityWMin <= 0.01f)
            {
                _appliedDischargeWatts = 0f;
                return false;
            }

            return true;
        }

        internal PowerRange ComputeEmitterMinMaxPowerOut(Connection conn, float load = 0f)
        {
            if (!IsHealthy || conn != powerIn || !HasWiredPowerInput || item?.Submarine == null || HubMode == XePowerHubMode.XeOnly)
            {
                return PowerRange.Zero;
            }

            var snap = XeEnergyPoolService.GetSnapshot(item.Submarine.ID);
            float maxOut = XeEnergyPoolService.ComputeEffectiveDischargeMaxWatts(
                snap.StoredWMin,
                snap.CapacityWMin,
                ReserveRatio,
                snap.MaxTransferWatts,
                HubMode,
                PhysicsTickStep);
            return maxOut > 0.5f ? new PowerRange(0f, maxOut) : PowerRange.Zero;
        }

        internal float ComputeEmitterPowerOut(Connection conn, float power, PowerRange minMaxPower, float load)
        {
            if (!IsHealthy || conn != powerIn || !HasWiredPowerInput || item?.Submarine == null || minMaxPower.Max <= 0.01f || HubMode == XePowerHubMode.XeOnly)
            {
                _appliedDischargeWatts = 0f;
                return 0f;
            }

            // Only discharge when higher-priority sources (Reactor/Relays) fail to cover real non-charging ship load.
            // Deficit is strictly (nonChargeLoad - power) so the matrix NEVER discharges to feed its own charging ramp.
            float nonChargeLoad = Math.Max(0f, load - _appliedChargeWatts);
            if (nonChargeLoad <= 0.1f || power >= nonChargeLoad * XeEnergyPoolService.DeficitDischargeRatio - 0.1f)
            {
                _appliedDischargeWatts = 0f;
                return 0f;
            }

            float maxOut = ComputeEmitterMinMaxPowerOut(conn, load).Max;
            if (maxOut <= 0.01f)
            {
                _appliedDischargeWatts = 0f;
                return 0f;
            }

            float deficit = Math.Max(0f, nonChargeLoad - power);
            float exported = MathHelper.Clamp(deficit / minMaxPower.Max, 0f, 1f) * maxOut;
            _appliedDischargeWatts = exported;
            return exported;
        }

        public override void GridResolved(Connection conn)
        {
            if (!IsHealthy || item?.Submarine == null || conn != powerIn || !HasWiredPowerInput || conn?.Grid == null)
            {
                return;
            }

            int subId = item.Submarine.ID;
            var grid = conn.Grid;
            _lastGridBreakdown = XeGridPowerAnalyzer.AnalyzeGrid(grid);

            var snap = XeEnergyPoolService.GetSnapshot(subId);
            if (snap.CapacityWMin <= 0.01f)
            {
                _desiredChargeWatts = 0f;
                _appliedChargeWatts = 0f;
                _appliedDischargeWatts = 0f;
                _dischargeCooldownSeconds = 0f;
                _internalWirelessAssistWatts = 0f;
                return;
            }

            if (HubMode == XePowerHubMode.XeOnly)
            {
                _appliedDischargeWatts = 0f;
            }

            if (Authority.IsClientOnly)
            {
                // Preserve server-synced charge/discharge/wireless loads instead of running local
                // charge-ramp / brownout controllers against drifted client voltage snapshots.
                return;
            }

            if (Authority.IsServerAuthority)
            {
                // Strict energy conservation: cap effective charge efficiency at 1.0V (no free energy on overvoltage spikes)
                // and subtract every watt emitted onto the grid by sibling XePowerBusEmitterComponent.
                float effectiveChargeW = (_appliedChargeWatts > 0.5f && grid.Voltage >= MinVoltage)
                    ? _appliedChargeWatts * Math.Clamp(grid.Voltage, 0.5f, 1.0f)
                    : 0f;
                float effectiveDischargeW = _appliedDischargeWatts > 0.5f ? _appliedDischargeWatts : 0f;
                float netGridFlowW = effectiveChargeW - effectiveDischargeW;
                if (Math.Abs(netGridFlowW) > 0.5f)
                {
                    XeEnergyPoolService.ApplyEnergyDeltaWatts(subId, netGridFlowW, PhysicsTickStep);
                }
            }

            bool isDischarging = _appliedDischargeWatts > 0.5f;
            if (isDischarging)
            {
                // Zero charge intent immediately on discharge so the next tick never charges and discharges simultaneously.
                _desiredChargeWatts = 0f;
                _dischargeCooldownSeconds = XeEnergyPoolService.DischargeToChargeCooldownSeconds;
            }
            else if (_dischargeCooldownSeconds > 0f)
            {
                _dischargeCooldownSeconds = Math.Max(0f, _dischargeCooldownSeconds - PhysicsTickStep);
            }

            float rawChargePower = Math.Max(0f, grid.Power - _appliedDischargeWatts);
            float rawChargeLoad = Math.Max(0f, grid.Load - _appliedChargeWatts);
            int wiredHubShareDiv = Math.Max(1, XeWirelessPowerGridService.CountActiveWiredControllersOnGrid(subId, grid));
            float chargeLimitWatts = (snap.MaxChargeWatts / wiredHubShareDiv) * Math.Clamp(ChargeRateLimitRatio, 0.0f, 1.0f);

            _desiredChargeWatts = isDischarging
                ? 0f
                : XeEnergyPoolService.ComputeSmoothChargeWatts(
                    _desiredChargeWatts,
                    grid.Voltage,
                    rawChargePower,
                    rawChargeLoad,
                    _lastGridBreakdown.UpstreamGeneratorWatts,
                    _lastGridBreakdown.VanillaBatteryOutputWatts,
                    snap.StoredWMin,
                    snap.CapacityWMin,
                    chargeLimitWatts,
                    isDischarging: false,
                    dischargeCooldownSeconds: _dischargeCooldownSeconds,
                    tickSeconds: PhysicsTickStep);

            if (Authority.IsServerAuthority &&
                _appliedChargeWatts <= 0.5f &&
                _appliedDischargeWatts <= 0.5f &&
                _desiredChargeWatts <= 0.5f)
            {
                XePowerTelemetry.SumSubmarineWiredHubDispatch(subId, out _, out float anyChgW, out float anyDisW);
                if (anyChgW <= 0.5f && anyDisW <= 0.5f)
                {
                    XeEnergyPoolService.ClearNetFlow(subId, PhysicsTickStep);
                }
            }
        }

        public PowerContainer? ResolveCoupledPowerContainer()
        {
            if (item == null || item.Removed || item.ParentInventory != null)
            {
                return null;
            }

            if (LinkedPowerContainerId > 0 && LinkedPowerContainerId <= ushort.MaxValue)
            {
                var explicitItem = Entity.FindEntityByID((ushort)LinkedPowerContainerId) as Item;
                var explicitPc = TryAsValidContainer(explicitItem);
                if (explicitPc != null)
                {
                    return explicitPc;
                }
            }

            if (item.linkedTo != null && item.linkedTo.Count > 0)
            {
                for (int i = 0; i < item.linkedTo.Count; i++)
                {
                    var linkedPc = TryAsValidContainer(item.linkedTo[i] as Item);
                    if (linkedPc != null)
                    {
                        return linkedPc;
                    }
                }
            }

            if (AutoCoupleRadius <= 1f)
            {
                return null;
            }

            float maxDistSq = AutoCoupleRadius * AutoCoupleRadius;
            double now = Timing.TotalTime;
            if ((now - _lastAutoCoupleScanTime) < XeTickCadence.PowerContainerAutoCoupleSeconds)
            {
                if (_cachedAutoCoupledPc != null)
                {
                    var cachedItem = _cachedAutoCoupledPc.Item;
                    if (TryAsValidContainer(cachedItem) != null &&
                        Vector2.DistanceSquared(item.WorldPosition, cachedItem!.WorldPosition) <= maxDistSq)
                    {
                        return _cachedAutoCoupledPc;
                    }
                    _cachedAutoCoupledPc = null;
                }
                else
                {
                    return null;
                }
            }

            var hostSub = item.Submarine;
            if (hostSub == null)
            {
                return null;
            }

            float bestDistSq = maxDistSq;
            PowerContainer? best = null;
            var hostPos = item.WorldPosition;
            var containers = SubmarineEntityIndex.GetSnapshot(hostSub).PowerContainers;
            for (int i = 0; i < containers.Count; i++)
            {
                var pcCand = containers[i];
                var candidate = pcCand?.Item;
                if (candidate == null || candidate.Removed || candidate.ParentInventory != null || candidate.Submarine != hostSub)
                {
                    continue;
                }

                float distSq = Vector2.DistanceSquared(hostPos, candidate.WorldPosition);
                if (distSq > bestDistSq)
                {
                    continue;
                }

                var pc = TryAsValidContainer(candidate);
                if (pc == null) { continue; }

                bestDistSq = distSq;
                best = pc;
            }

            _cachedAutoCoupledPc = best;
            _lastAutoCoupleScanTime = now;
            return best;
        }

        public void SetExplicitCoupledContainer(ushort containerId)
        {
            LinkedPowerContainerId = containerId;
            _cachedAutoCoupledPc = null;
            _lastAutoCoupleScanTime = double.NegativeInfinity;
            if (item == null || item.Removed) { return; }

            if (item.linkedTo != null)
            {
                for (int i = item.linkedTo.Count - 1; i >= 0; i--)
                {
                    if (item.linkedTo[i] is Item oldTarget && oldTarget.GetComponent<PowerContainer>() != null)
                    {
                        item.RemoveLinked(oldTarget);
                    }
                }
            }

            if (containerId != 0 &&
                Entity.FindEntityByID(containerId) is Item newTarget &&
                !newTarget.Removed &&
                newTarget.GetComponent<PowerContainer>() != null &&
                item.linkedTo != null &&
                !item.linkedTo.Contains(newTarget))
            {
                item.linkedTo.Add(newTarget);
            }
            if (item.Submarine != null)
            {
                XeWirelessPowerGridService.MarkSubmarineEnrolledConnectionsDirty(item.Submarine.ID);
            }
        }

        /// <summary>
        /// Synchronously updates WirelessLoadWatts right after Powered.UpdateGrids rebuilds grids
        /// (before Powered.UpdatePower evaluates GetCurrentPowerConsumption) without touching ActiveSource
        /// on newly created unsolved GridInfo instances (where Voltage is transiently 0.0V).
        /// Prevents 1-frame 4V+ overvoltage spikes on EnrollSubmarine and 2x load brownouts on UnenrollAll.
        /// </summary>
        public void SyncWirelessLoadImmediate(
            float shipWirelessWatts,
            int activeHubCount,
            bool trustSyncedSource = false,
            float syncedUnwiredXeWatts = -1f,
            float syncedChargeWatts = -1f,
            float syncedDischargeWatts = -1f)
        {
            if (!IsHealthy) { return; }
            EnsureModulesFresh();
            int div = Math.Max(1, activeHubCount);
            float shipShareW = (trustSyncedSource || IsWirelessPowerUnlocked) ? Math.Max(0f, shipWirelessWatts) / div : 0f;
            float xeOnlyW = syncedUnwiredXeWatts >= 0f
                ? syncedUnwiredXeWatts / div
                : Math.Max(0f, WirelessLoadWatts - ShipWirelessLoadWatts);
            ShipWirelessLoadWatts = shipShareW;
            WirelessLoadWatts = xeOnlyW + shipShareW;
            if (syncedChargeWatts >= 0f)
            {
                float chgShare = syncedChargeWatts / div;
                _desiredChargeWatts = chgShare;
                _appliedChargeWatts = chgShare;
            }
            if (syncedDischargeWatts >= 0f)
            {
                _appliedDischargeWatts = syncedDischargeWatts / div;
            }
        }

        public void ApplySyncedRuntimeState(
            XePowerHubSource source,
            bool isOnEmergencyUps,
            bool canRunHeavyNodes,
            int suppliedNodeCount,
            float effectiveWirelessVoltage)
        {
            ActiveSource = source;
            IsOnEmergencyUps = isOnEmergencyUps;
            CanRunHeavyNodes = canRunHeavyNodes;
            SuppliedNodeCount = Math.Max(0, suppliedNodeCount);
            EffectiveWirelessVoltage = Math.Max(0f, effectiveWirelessVoltage);
        }

        public void UpdateWirelessSupply(
            float deltaTime,
            float unwiredXeWatts,
            int unwiredXeNodeCount,
            float shipWirelessWatts,
            int shipConsumerCount,
            int activeHubCount)
        {
            if (!IsHealthy)
            {
                if (_lastHealthyForWireless && item?.Submarine != null)
                {
                    _lastHealthyForWireless = false;
                    XeWirelessPowerGridService.MarkSubmarineEnrolledConnectionsDirty(item.Submarine.ID);
                }
                ActiveSource = XePowerHubSource.None;
                IsSupplyingShipWireless = false;
                WirelessLoadWatts = 0f;
                ShipWirelessLoadWatts = 0f;
                SuppliedNodeCount = 0;
                CoupledContainerId = 0;
                CoupledChargeRatio = 0f;
                EffectiveWirelessVoltage = 0f;
                _desiredChargeWatts = 0f;
                _appliedChargeWatts = 0f;
                _appliedDischargeWatts = 0f;
                _internalWirelessAssistWatts = 0f;
                return;
            }

            if (!_lastHealthyForWireless)
            {
                _lastHealthyForWireless = true;
                if (item?.Submarine != null)
                {
                    XeWirelessPowerGridService.MarkSubmarineEnrolledConnectionsDirty(item.Submarine.ID);
                }
            }

            bool wiredNow = HasWiredPowerInput;
            if (wiredNow != _lastWiredForWireless)
            {
                _lastWiredForWireless = wiredNow;
                if (item?.Submarine != null)
                {
                    XeWirelessPowerGridService.MarkSubmarineEnrolledConnectionsDirty(item.Submarine.ID);
                }
            }

            if (!wiredNow)
            {
                _desiredChargeWatts = 0f;
                _appliedChargeWatts = 0f;
                _appliedDischargeWatts = 0f;
            }

            EnsureModulesFresh();
            int div = Math.Max(1, activeHubCount);
            float xeShareW = Math.Max(0f, unwiredXeWatts) / div;
            bool wirelessPowerUnlocked = IsWirelessPowerUnlocked;
            float shipShareW = wirelessPowerUnlocked ? Math.Max(0f, shipWirelessWatts) / div : 0f;
            int effectiveShipConsumers = wirelessPowerUnlocked ? shipConsumerCount : 0;

            var pc = ResolveCoupledPowerContainer();
            CoupledContainerId = pc?.Item?.ID ?? 0;
            CoupledChargeRatio = pc != null && pc.Capacity > 0.0001f
                ? Math.Clamp(pc.Charge / pc.Capacity, 0f, 1f)
                : 0f;

            bool wireOnline = HasWiredPowerInput && base.HasPower;

            // Priority 1: Wired grid power via single power port (companion XePowerBusEmitterComponent
            // natively handles Battery-priority grid brownout assist & blackout discharge on the same wire).
            if (wireOnline)
            {
                _internalWirelessAssistWatts = 0f;
                float effectiveV = Math.Clamp(Voltage, 0.5f, 2.0f);
                float totalWirelessDemandW = xeShareW + shipShareW;

                ActiveSource = XePowerHubSource.GridWire;
                IsSupplyingShipWireless = wirelessPowerUnlocked;
                WirelessLoadWatts = totalWirelessDemandW;
                ShipWirelessLoadWatts = shipShareW;
                SuppliedNodeCount = Math.Max(0, unwiredXeNodeCount + effectiveShipConsumers);
                EffectiveWirelessVoltage = effectiveV;
                TouchRepairableIfLoaded();
                return;
            }

            _internalWirelessAssistWatts = 0f;

            // Priority 2: XE Energy Cells in Drives on the same submarine (strictly obey HubMode & ReserveRatio for ship wireless)
            if (item?.Submarine != null)
            {
                int subId = item.Submarine.ID;
                var poolSnap = XeEnergyPoolService.GetSnapshot(subId);
                float selfAndXeWatts = Math.Max(0f, PowerConsumption) + xeShareW;

                if (wirelessPowerUnlocked &&
                    shipShareW > 0.01f &&
                    XeEnergyPoolService.CanSupplyShipWirelessFromPool(poolSnap.StoredWMin, poolSnap.CapacityWMin, HubMode, ReserveRatio))
                {
                    float floor = XeEnergyPoolService.ComputeAllowedEmergencyFloorWMin(poolSnap.CapacityWMin, HubMode, ReserveRatio, forShipWireless: true);
                    if (XeEnergyPoolService.TryDrawWattsAboveFloor(subId, selfAndXeWatts + shipShareW, deltaTime, floor))
                    {
                        ActiveSource = XePowerHubSource.EnergyPool;
                        IsSupplyingShipWireless = true;
                        WirelessLoadWatts = xeShareW + shipShareW;
                        ShipWirelessLoadWatts = shipShareW;
                        SuppliedNodeCount = Math.Max(0, unwiredXeNodeCount + effectiveShipConsumers);
                        EffectiveWirelessVoltage = 1.0f;
                        TouchRepairableIfLoaded();
                        return;
                    }
                }

                // XE-only survival draw (applies in XeOnly mode, when PeakShave hits ReserveRatio floor, or when no ship wireless load)
                if (XeEnergyPoolService.TryDrawWattsAboveFloor(subId, selfAndXeWatts, deltaTime, 0f))
                {
                    ActiveSource = XePowerHubSource.EnergyPool;
                    IsSupplyingShipWireless = false;
                    WirelessLoadWatts = xeShareW;
                    ShipWirelessLoadWatts = 0f;
                    SuppliedNodeCount = Math.Max(0, unwiredXeNodeCount);
                    EffectiveWirelessVoltage = 1.0f;
                    TouchRepairableIfLoaded();
                    return;
                }
            }

            // Priority 3: Coupled vanilla Supercapacitor or Battery (zero-wire or UPS backup)
            if (pc != null && CanDrawFromPowerContainer(pc.Charge, pc.Capacity, ReserveRatio))
            {
                bool allowShip = wirelessPowerUnlocked && HubMode != XePowerHubMode.XeOnly;
                float drawW = Math.Max(0f, PowerConsumption) + xeShareW + (allowShip ? shipShareW : 0f);
                float drain = ComputeChargeDrainKwMin(drawW, deltaTime);
                if (drain > 0f)
                {
                    pc.Charge = ComputeRemainingAfterDrain(pc.Charge, pc.Capacity, ReserveRatio, drain);
                    CoupledChargeRatio = pc.Capacity > 0.0001f
                        ? Math.Clamp(pc.Charge / pc.Capacity, 0f, 1f)
                        : 0f;
                }

                ActiveSource = XePowerHubSource.PowerContainer;
                IsSupplyingShipWireless = allowShip;
                WirelessLoadWatts = xeShareW + (allowShip ? shipShareW : 0f);
                ShipWirelessLoadWatts = allowShip ? shipShareW : 0f;
                SuppliedNodeCount = Math.Max(0, unwiredXeNodeCount + (allowShip ? effectiveShipConsumers : 0));
                EffectiveWirelessVoltage = 1.0f;
                TouchRepairableIfLoaded();
                return;
            }

            ActiveSource = XePowerHubSource.None;
            IsSupplyingShipWireless = false;
            WirelessLoadWatts = 0f;
            ShipWirelessLoadWatts = 0f;
            SuppliedNodeCount = 0;
            EffectiveWirelessVoltage = 0f;
        }
    }
}
