using System;
using System.Collections.Generic;
using XenoEnergistics;
using XenoEnergistics.Core;
using XenoEnergistics.Network;
using XenoEnergistics.Power;
using Microsoft.Xna.Framework;

namespace Barotrauma.Items.Components
{
    public enum XePowerHubSource
    {
        None = 0,
        GridWire = 1,
        EnergyPool = 2,
        PowerContainer = 3
    }

    /// <summary>
    /// Wall-mounted XE Wireless Power Hub, PowerContainer Coupler, and Single-Wire Bidirectional Grid Tie.
    /// Draws wireless power for unwired XE hardware AND performs hysteresis peak-shaving / blackout backup
    /// across the submarine's electrical grid using mounted XE Energy Cells.
    /// </summary>
    public sealed class XePowerHubComponent : Powered
    {
        private const float PhysicsTickStep = 1f / 60f;

        private float _desiredChargeWatts;
        private float _appliedChargeWatts;
        private float _appliedDischargeWatts;

        [Serialize(140f, IsPropertySaveable.No, description: "Automatic coupling radius in pixels to nearby Supercapacitors or Batteries.")]
        public float AutoCoupleRadius { get; set; } = 140f;

        [Serialize(0.15f, IsPropertySaveable.Yes, description: "Minimum charge fraction reserved on Energy Cells (PeakShave) or coupled Supercapacitor/Battery.")]
        public float ReserveRatio { get; set; } = 0.15f;

        [Serialize(1.0f, IsPropertySaveable.Yes, description: "Max charge rate fraction (0.10-1.00) of Energy Cell transfer limit when charging from ship grid.")]
        public float ChargeRateLimitRatio { get; set; } = 1.0f;

        [Serialize(0, IsPropertySaveable.Yes, description: "Explicitly linked PowerContainer entity ID (0 = auto-couple nearest within AutoCoupleRadius).")]
        public int LinkedPowerContainerId { get; set; }

        [Serialize(XePowerHubMode.PeakShave, IsPropertySaveable.Yes, description: "Energy cell dispatch mode: XeOnly (0), PeakShave (1), FullEmergency (2)."), Editable]
        public XePowerHubMode HubMode { get; set; } = XePowerHubMode.PeakShave;

        public XePowerHubSource ActiveSource { get; private set; }
        public float WirelessLoadWatts { get; private set; }
        public int SuppliedNodeCount { get; private set; }
        public ushort CoupledContainerId { get; private set; }
        public float CoupledChargeRatio { get; private set; }
        public float EffectiveWirelessVoltage { get; private set; }

        public bool IsHealthy =>
            item != null &&
            !item.Removed &&
            item.ParentInventory == null &&
            item.ConditionPercentage >= XeGridBuilder.MinConditionPercentage;

        public bool IsSupplyingWirelessPower => IsHealthy && ActiveSource != XePowerHubSource.None;
        public bool HasWiredPowerInput => powerIn?.Wires != null && powerIn.Wires.Count > 0;
        public Connection? PowerBusConn => powerOuts != null && powerOuts.Count > 0 ? powerOuts[0] : null;
        public bool HasPowerBusWire => PowerBusConn?.Wires != null && PowerBusConn.Wires.Count > 0;

        public XePowerHubComponent(Item item, ContentXElement element)
            : base(item, element)
        {
            IsActive = true;
        }

        public static float ComputeChargeDrainKwMin(float watts, float deltaTimeSeconds)
        {
            return (Math.Max(0f, watts) / 1000f) * (Math.Max(0f, deltaTimeSeconds) / 60f);
        }

        public static bool CanDrawFromPowerContainer(float currentCharge, float capacity, float reserveRatio)
        {
            if (capacity <= 0.0001f) { return false; }
            float safeReserve = Math.Clamp(reserveRatio, 0f, 0.95f);
            return (currentCharge / capacity) > safeReserve;
        }

        public static float ComputeRemainingAfterDrain(float currentCharge, float capacity, float reserveRatio, float drainKwMin)
        {
            float safeCapacity = Math.Max(0f, capacity);
            float floorCharge = safeCapacity * Math.Clamp(reserveRatio, 0f, 0.95f);
            float remaining = Math.Max(0f, currentCharge) - Math.Max(0f, drainKwMin);
            return Math.Max(floorCharge, remaining);
        }

        public override void OnItemLoaded()
        {
            base.OnItemLoaded();
            XenoEnergistics.Network.XeNodeRegistry.Register(item);
            IsActive = true;
            currPowerConsumption = PowerConsumption;
            if (Authority.IsServerAuthority && item != null && !item.Removed)
            {
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
        }

        public override void OnMapLoaded()
        {
            base.OnMapLoaded();
            XenoEnergistics.Network.XeNodeRegistry.Register(item);
            IsActive = true;
            if (Authority.IsServerAuthority && item != null && !item.Removed)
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
            ActiveSource = XePowerHubSource.None;
            WirelessLoadWatts = 0f;
            SuppliedNodeCount = 0;
            EffectiveWirelessVoltage = 0f;
            _desiredChargeWatts = 0f;
            _appliedChargeWatts = 0f;
            _appliedDischargeWatts = 0f;
            if (Authority.IsServerAuthority && item != null && !item.Removed)
            {
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
            base.RemoveComponentSpecific();
        }

        public override float GetCurrentPowerConsumption(Connection? connection = null)
        {
            if (!IsHealthy || item?.Submarine == null)
            {
                return 0f;
            }

            if (connection == PowerBusConn)
            {
                var snap = XeEnergyPoolService.GetSnapshot(item.Submarine.ID);
                if (snap.CapacityWMin > 0.01f && _desiredChargeWatts > 0.5f)
                {
                    float baseOnBus = HasWiredPowerInput ? 0f : PowerConsumption + Math.Max(0f, WirelessLoadWatts);
                    _appliedChargeWatts = _desiredChargeWatts;
                    _appliedDischargeWatts = 0f;
                    return baseOnBus + _desiredChargeWatts;
                }

                _appliedChargeWatts = 0f;
                if (snap.CapacityWMin > 0.01f && HubMode != XePowerHubMode.XeOnly)
                {
                    return -1f; // Register bidirectional power pin as Grid Source
                }

                return HasWiredPowerInput ? 0f : PowerConsumption + Math.Max(0f, WirelessLoadWatts);
            }

            if (connection != powerIn || !HasWiredPowerInput)
            {
                return 0f;
            }

            currPowerConsumption = PowerConsumption + Math.Max(0f, WirelessLoadWatts);
            if (!HasPowerBusWire && _desiredChargeWatts > 0.5f)
            {
                _appliedChargeWatts = _desiredChargeWatts;
                currPowerConsumption += _desiredChargeWatts;
            }
            else if (!HasPowerBusWire)
            {
                _appliedChargeWatts = 0f;
            }

            item.GetComponent<Repairable>()?.AdjustPowerConsumption(ref currPowerConsumption);
            return currPowerConsumption;
        }

        public override PowerRange MinMaxPowerOut(Connection conn, float load = 0f)
        {
            if (!IsHealthy || conn != PowerBusConn || item?.Submarine == null || HubMode == XePowerHubMode.XeOnly || _desiredChargeWatts > 0.5f)
            {
                return PowerRange.Zero;
            }

            var snap = XeEnergyPoolService.GetSnapshot(item.Submarine.ID);
            if (snap.CapacityWMin <= 0.01f)
            {
                return PowerRange.Zero;
            }

            float floor = HubMode == XePowerHubMode.FullEmergency ? 0f : snap.CapacityWMin * Math.Clamp(ReserveRatio, 0f, 0.90f);
            if (snap.StoredWMin <= floor + 0.01f)
            {
                return PowerRange.Zero;
            }

            float maxAvailFromStored = Math.Max(0f, (snap.StoredWMin - floor) * 60f / PhysicsTickStep);
            float maxOut = Math.Min(snap.MaxTransferWatts, maxAvailFromStored);
            return maxOut > 0.5f ? new PowerRange(0f, maxOut) : PowerRange.Zero;
        }

        public override float GetConnectionPowerOut(Connection conn, float power, PowerRange minMaxPower, float load)
        {
            if (!IsHealthy || conn != PowerBusConn || item?.Submarine == null || minMaxPower.Max <= 0.01f || HubMode == XePowerHubMode.XeOnly)
            {
                _appliedDischargeWatts = 0f;
                return 0f;
            }

            if (power >= load * XeEnergyPoolService.DeficitDischargeRatio - 0.1f)
            {
                _appliedDischargeWatts = 0f;
                return 0f;
            }

            float maxOut = MinMaxPowerOut(conn, load).Max;
            float exported = MathHelper.Clamp((load - power) / minMaxPower.Max, 0f, 1f) * maxOut;
            _appliedDischargeWatts = exported;
            return exported;
        }

        public override void GridResolved(Connection conn)
        {
            if (!IsHealthy || item?.Submarine == null || conn?.Grid == null)
            {
                return;
            }

            bool isMainConn = conn == PowerBusConn || (!HasPowerBusWire && conn == powerIn);
            if (!isMainConn)
            {
                return;
            }

            int subId = item.Submarine.ID;
            var snap = XeEnergyPoolService.GetSnapshot(subId);
            if (snap.CapacityWMin <= 0.01f)
            {
                _desiredChargeWatts = 0f;
                return;
            }

            if (Authority.IsServerAuthority)
            {
                if (_appliedChargeWatts > 0.5f && conn.Grid.Voltage >= MinVoltage)
                {
                    XeEnergyPoolService.ApplyEnergyDeltaWatts(subId, _appliedChargeWatts * Math.Clamp(conn.Grid.Voltage, 0.5f, 1.2f), PhysicsTickStep);
                }
                else if (_appliedDischargeWatts > 0.5f)
                {
                    XeEnergyPoolService.ApplyEnergyDeltaWatts(subId, -_appliedDischargeWatts, PhysicsTickStep);
                }
            }

            // Re-evaluate raw ship supply & demand (stripping our own contribution to avoid oscillation)
            float rawPower = Math.Max(0f, conn.Grid.Power - _appliedDischargeWatts);
            float rawLoad = Math.Max(0f, conn.Grid.Load - _appliedChargeWatts);
            float chargeLimitWatts = snap.MaxTransferWatts * Math.Clamp(ChargeRateLimitRatio, 0.10f, 1.0f);
            float safeReserve = Math.Clamp(ReserveRatio, 0f, 0.80f);
            var decision = XeEnergyPoolService.ComputeBidirectionalDispatch(
                rawPower,
                rawLoad,
                snap.StoredWMin,
                snap.CapacityWMin,
                chargeLimitWatts,
                snap.MaxTransferWatts,
                HubMode,
                safeReserve);

            _desiredChargeWatts = decision.ChargeWatts;
            if (Authority.IsServerAuthority && decision.ChargeWatts <= 0.5f && _appliedDischargeWatts <= 0.5f)
            {
                XeEnergyPoolService.ClearNetFlow(subId);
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

            if (Item.ItemList == null || AutoCoupleRadius <= 1f)
            {
                return null;
            }

            float bestDistSq = AutoCoupleRadius * AutoCoupleRadius;
            PowerContainer? best = null;
            for (int i = 0; i < Item.ItemList.Count; i++)
            {
                var candidate = Item.ItemList[i];
                var pc = TryAsValidContainer(candidate);
                if (pc == null) { continue; }

                float distSq = Vector2.DistanceSquared(item.WorldPosition, candidate!.WorldPosition);
                if (distSq <= bestDistSq)
                {
                    bestDistSq = distSq;
                    best = pc;
                }
            }

            return best;
        }

        public void SetExplicitCoupledContainer(ushort containerId)
        {
            LinkedPowerContainerId = containerId;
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
        }

        public void UpdateWirelessSupply(float deltaTime, float totalUnwiredWatts, int unwiredNodeCount, int activeHubCount)
        {
            if (!IsHealthy)
            {
                ActiveSource = XePowerHubSource.None;
                WirelessLoadWatts = 0f;
                SuppliedNodeCount = 0;
                CoupledContainerId = 0;
                CoupledChargeRatio = 0f;
                EffectiveWirelessVoltage = 0f;
                return;
            }

            float shareWatts = Math.Max(0f, totalUnwiredWatts) / Math.Max(1, activeHubCount);
            WirelessLoadWatts = shareWatts;
            SuppliedNodeCount = Math.Max(0, unwiredNodeCount);

            var pc = ResolveCoupledPowerContainer();
            CoupledContainerId = pc?.Item?.ID ?? 0;
            CoupledChargeRatio = pc != null && pc.Capacity > 0.0001f
                ? Math.Clamp(pc.Charge / pc.Capacity, 0f, 1f)
                : 0f;

            bool wireOnline = (HasWiredPowerInput && HasPower) ||
                              (HasPowerBusWire && PowerBusConn?.Grid != null && PowerBusConn.Grid.Voltage >= MinVoltage);

            // Priority 1: Wired grid power (either power_in or bidirectional power pin)
            if (wireOnline)
            {
                float v = HasWiredPowerInput && HasPower
                    ? Voltage
                    : (PowerBusConn?.Grid?.Voltage ?? 1f);
                ActiveSource = XePowerHubSource.GridWire;
                EffectiveWirelessVoltage = Math.Clamp(v, 0.5f, 2.0f);
                TouchRepairableIfLoaded();
                return;
            }

            // Priority 2: XE Alien Energy Cells in Drives on the same submarine
            float totalDrawWatts = Math.Max(0f, PowerConsumption) + shareWatts;
            if (item?.Submarine != null && XeEnergyPoolService.TryDrawEmergencyWatts(item.Submarine.ID, totalDrawWatts, deltaTime))
            {
                ActiveSource = XePowerHubSource.EnergyPool;
                EffectiveWirelessVoltage = 1.0f;
                TouchRepairableIfLoaded();
                return;
            }

            // Priority 3: Coupled vanilla Supercapacitor or Battery (zero-wire or UPS backup)
            if (pc != null && CanDrawFromPowerContainer(pc.Charge, pc.Capacity, ReserveRatio))
            {
                float drain = ComputeChargeDrainKwMin(totalDrawWatts, deltaTime);
                if (drain > 0f)
                {
                    pc.Charge = ComputeRemainingAfterDrain(pc.Charge, pc.Capacity, ReserveRatio, drain);
                    CoupledChargeRatio = pc.Capacity > 0.0001f
                        ? Math.Clamp(pc.Charge / pc.Capacity, 0f, 1f)
                        : 0f;
                }

                ActiveSource = XePowerHubSource.PowerContainer;
                EffectiveWirelessVoltage = 1.0f;
                TouchRepairableIfLoaded();
                return;
            }

            ActiveSource = XePowerHubSource.None;
            EffectiveWirelessVoltage = 0f;
        }

        private PowerContainer? TryAsValidContainer(Item? candidate)
        {
            if (candidate == null || candidate.Removed || candidate.ParentInventory != null)
            {
                return null;
            }

            if (item == null || !ReferenceEquals(candidate.Submarine, item.Submarine))
            {
                return null;
            }

            return candidate.GetComponent<PowerContainer>();
        }

        private void TouchRepairableIfLoaded()
        {
            if (SuppliedNodeCount <= 0 || item == null) { return; }
            var repairable = item.GetComponent<Repairable>();
            if (repairable != null)
            {
                repairable.LastActiveTime = (float)Timing.TotalTime + 10f;
            }
        }
    }
}
