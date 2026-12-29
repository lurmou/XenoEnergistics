using System;
using System.Collections.Generic;
using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using XenoEnergistics.Network;

namespace XenoEnergistics.Power
{
    public enum XeSubPowerGridKind : byte
    {
        MainReactor = 0,
        MainBus = 1,
        RelaySubgrid = 2,
        BatterySubgrid = 3,
        Other = 4
    }

    public readonly struct XeSubPowerGridOption
    {
        public ushort AnchorEntityId { get; init; }
        public int GridId { get; init; }
        public XeSubPowerGridKind Kind { get; init; }
        public string AnchorName { get; init; }
        public string RoomName { get; init; }
        public int JunctionBoxCount { get; init; }
        public int ConnectionCount { get; init; }
        public float Voltage { get; init; }
        public float SupplyWatts { get; init; }
        public float LoadWatts { get; init; }
        public bool IsRelayLimited { get; init; }
        public float RelayMaxPowerWatts { get; init; }
        public bool IsRelayOff { get; init; }
        public bool IsBatteryOutput { get; init; }
        public float BatteryChargeRatio { get; init; }
    }

    /// <summary>
    /// Attaches unwired wall-mounted XE host controllers (xe_terminal) directly onto a real
    /// vanilla Barotrauma GridInfo inside Powered.UpdateGrids postfix, removing the mandatory
    /// copper wire to a JunctionBox while preserving physical wire priority and full vanilla
    /// power simulation (load, brownout, discharge, shore power, and blackout when all JBs fail).
    /// </summary>
    public static class XeVirtualPowerGridService
    {
        public const int AnchorAuto = 0;
        public const int AnchorPhysicalWireOnly = -1;

        private const double SlowSanityIntervalSeconds = 1.0;

        private static readonly Type? RelayComponentType =
            typeof(PowerTransfer).Assembly.GetType("Barotrauma.Items.Components.RelayComponent");
        private static readonly PropertyInfo? RelayMaxPowerProp =
            RelayComponentType?.GetProperty("MaxPower");
        private static readonly PropertyInfo? RelayIsOnProp =
            RelayComponentType?.GetProperty("IsOn");

        private static readonly string[] AnchorConnectionOrder = { "power_out", "power", "power_in" };

        private static bool _dirty = true;
        private static double _nextSlowSanityTime;

        private readonly struct GridCandidate
        {
            public readonly GridInfo Grid;
            public readonly ushort AnchorEntityId;
            public readonly Item AnchorItem;
            public readonly int Tier;
            public readonly int SubJbCount;
            public readonly int SubConnCount;
            public readonly bool HasReactor;
            public readonly bool HasRelayOut;
            public readonly float RelayMaxPowerWatts;
            public readonly bool AnyRelayOn;
            public readonly bool HasBatteryOut;
            public readonly float BatteryChargeRatio;

            public GridCandidate(
                GridInfo grid,
                ushort anchorEntityId,
                Item anchorItem,
                int tier,
                int subJbCount,
                int subConnCount,
                bool hasReactor,
                bool hasRelayOut,
                float relayMaxPowerWatts,
                bool anyRelayOn,
                bool hasBatteryOut,
                float batteryChargeRatio)
            {
                Grid = grid;
                AnchorEntityId = anchorEntityId;
                AnchorItem = anchorItem;
                Tier = tier;
                SubJbCount = subJbCount;
                SubConnCount = subConnCount;
                HasReactor = hasReactor;
                HasRelayOut = hasRelayOut;
                RelayMaxPowerWatts = relayMaxPowerWatts;
                AnyRelayOn = anyRelayOn;
                HasBatteryOut = hasBatteryOut;
                BatteryChargeRatio = batteryChargeRatio;
            }
        }

        public static void MarkDirty()
        {
            _dirty = true;
        }

        public static void Reset()
        {
            _dirty = true;
            _nextSlowSanityTime = 0;
        }

        public static int ComputeAutoGridTier(bool hasReactor, int subJbCount, int totalConnectionCount)
        {
            if (hasReactor && subJbCount >= 1) { return 3; }
            if (subJbCount >= 1) { return 2; }
            if (hasReactor && totalConnectionCount >= 2) { return 1; }
            return 0;
        }

        /// <summary>
        /// Deterministic comparison used identically on Client and Server.
        /// Tier desc -> SubJbCount desc -> SubConnCount desc -> lowest AnchorEntityId asc.
        /// </summary>
        public static bool IsBetterAutoGridCandidate(
            int candTier,
            int candJbCount,
            int candConnCount,
            ushort candAnchorId,
            int bestTier,
            int bestJbCount,
            int bestConnCount,
            ushort bestAnchorId)
        {
            if (candTier <= 0) { return false; }
            if (bestTier <= 0) { return true; }
            if (candTier != bestTier) { return candTier > bestTier; }
            if (candJbCount != bestJbCount) { return candJbCount > bestJbCount; }
            if (candConnCount != bestConnCount) { return candConnCount > bestConnCount; }
            return candAnchorId < bestAnchorId;
        }

        private static bool IsRelayComponent(object? comp) =>
            comp != null && RelayComponentType != null && RelayComponentType.IsInstanceOfType(comp);

        private static bool IsLiveGrid(GridInfo? grid) =>
            grid != null &&
            Powered.Grids != null &&
            Powered.Grids.TryGetValue(grid.ID, out var live) &&
            ReferenceEquals(live, grid);

        private static bool IsControllerWallMounted(Item item)
        {
            var holdable = item.GetComponent<Holdable>();
            return holdable is not { Attachable: true, Attached: false };
        }

        private static bool IsControllerEligibleForVirtualTie(XeControllerComponent ctrl)
        {
            return ctrl.IsHealthy &&
                   ctrl.Item != null &&
                   !ctrl.Item.Removed &&
                   ctrl.Item.ParentInventory == null &&
                   ctrl.Item.Submarine != null &&
                   !ctrl.Item.Submarine.Removed &&
                   ctrl.PowerInConn != null &&
                   ctrl.PowerGridAnchorId != AnchorPhysicalWireOnly &&
                   IsControllerWallMounted(ctrl.Item);
        }

        public static void SyncVirtualControllerGrids()
        {
            if (!XeSessionLifecycle.CanTouchWorldEntities || Powered.Grids == null) { return; }

            var controllers = XeNodeRegistry.GetControllers();
            if (controllers.Count == 0)
            {
                _dirty = false;
                return;
            }

            double now = Timing.TotalTime;
            bool forceRefresh = _dirty || now >= _nextSlowSanityTime;

            for (int i = 0; i < controllers.Count; i++)
            {
                var ctrlItem = controllers[i];
                if (ctrlItem == null || ctrlItem.Removed) { continue; }
                var ctrl = ctrlItem.GetComponent<XeControllerComponent>();
                if (ctrl == null) { continue; }

                // Physical copper wire always takes priority.
                if (ctrl.HasPhysicalPowerWire)
                {
                    if (ctrl.IsAutoGridTied)
                    {
                        ctrl.SetAutoGridTied(false, 0);
                    }
                    continue;
                }

                if (!IsControllerEligibleForVirtualTie(ctrl))
                {
                    DetachController(ctrl);
                    continue;
                }

                var powerIn = ctrl.PowerInConn!;
                if (!forceRefresh &&
                    ctrl.IsAutoGridTied &&
                    IsLiveGrid(powerIn.Grid) &&
                    powerIn.Grid!.Connections.Contains(powerIn))
                {
                    continue;
                }

                int subId = ctrlItem.Submarine!.ID;
                GridInfo? targetGrid = null;
                ushort resolvedAnchorId = 0;

                if (ctrl.PowerGridAnchorId > 0 && ctrl.PowerGridAnchorId <= ushort.MaxValue)
                {
                    targetGrid = ResolvePinnedAnchorGrid(ctrlItem, subId, (ushort)ctrl.PowerGridAnchorId, out bool anchorExistsOnSub);
                    if (targetGrid != null)
                    {
                        resolvedAnchorId = (ushort)ctrl.PowerGridAnchorId;
                    }
                    else if (!anchorExistsOnSub)
                    {
                        // Anchor was removed or belongs to another submarine (e.g., bought new sub) -> fall back to Auto.
                        targetGrid = ResolveAutoMainGrid(subId, ctrlItem.ID, out resolvedAnchorId);
                    }
                    // If anchorExistsOnSub && targetGrid == null (broken/unpowered anchor), stay detached realistically.
                }
                else
                {
                    targetGrid = ResolveAutoMainGrid(subId, ctrlItem.ID, out resolvedAnchorId);
                }

                if (targetGrid == null)
                {
                    DetachController(ctrl);
                    continue;
                }

                if (!ReferenceEquals(powerIn.Grid, targetGrid))
                {
                    powerIn.Grid?.Connections.Remove(powerIn);
                    if (!targetGrid.Connections.Contains(powerIn))
                    {
                        targetGrid.Connections.Add(powerIn);
                    }
                    powerIn.Grid = targetGrid;
                }
                ctrl.SetAutoGridTied(true, resolvedAnchorId);
            }

            if (forceRefresh)
            {
                _dirty = false;
                _nextSlowSanityTime = now + SlowSanityIntervalSeconds;
            }
        }

        public static void DetachController(XeControllerComponent? ctrl)
        {
            if (ctrl == null) { return; }
            if (!ctrl.HasPhysicalPowerWire && ctrl.PowerInConn is { } conn && conn.Grid != null)
            {
                conn.Grid.Connections.Remove(conn);
                conn.Grid = null;
            }
            ctrl.SetAutoGridTied(false, 0);
        }

        public static void EnumerateSubmarinePowerGrids(int subId, List<XeSubPowerGridOption> dest)
        {
            dest.Clear();
            if (subId == 0 || Powered.Grids == null) { return; }

            foreach (var grid in Powered.Grids.Values)
            {
                if (!TryInspectGridForSub(grid, subId, excludeItemId: 0, out var cand))
                {
                    continue;
                }

                XeSubPowerGridKind kind;
                if (cand.HasReactor && cand.SubJbCount >= 1)
                {
                    kind = XeSubPowerGridKind.MainReactor;
                }
                else if (cand.SubJbCount >= 1)
                {
                    kind = XeSubPowerGridKind.MainBus;
                }
                else if (cand.HasReactor && grid.Connections.Count >= 2)
                {
                    kind = XeSubPowerGridKind.MainReactor;
                }
                else if (cand.HasBatteryOut)
                {
                    kind = XeSubPowerGridKind.BatterySubgrid;
                }
                else if (cand.HasRelayOut)
                {
                    kind = XeSubPowerGridKind.RelaySubgrid;
                }
                else
                {
                    kind = XeSubPowerGridKind.Other;
                }

                string roomName = cand.AnchorItem.CurrentHull?.DisplayName.Value ?? string.Empty;
                dest.Add(new XeSubPowerGridOption
                {
                    AnchorEntityId = cand.AnchorEntityId,
                    GridId = grid.ID,
                    Kind = kind,
                    AnchorName = cand.AnchorItem.Name ?? string.Empty,
                    RoomName = roomName,
                    JunctionBoxCount = cand.SubJbCount,
                    ConnectionCount = cand.SubConnCount,
                    Voltage = grid.Voltage,
                    SupplyWatts = Math.Max(0f, grid.Power),
                    LoadWatts = Math.Max(0f, grid.Load),
                    IsRelayLimited = cand.HasRelayOut && cand.SubJbCount == 0 && !cand.HasReactor,
                    RelayMaxPowerWatts = cand.RelayMaxPowerWatts,
                    IsRelayOff = cand.HasRelayOut && cand.SubJbCount == 0 && !cand.HasReactor && !cand.AnyRelayOn,
                    IsBatteryOutput = cand.HasBatteryOut && cand.SubJbCount == 0 && !cand.HasReactor,
                    BatteryChargeRatio = cand.BatteryChargeRatio
                });
            }

            dest.Sort(static (a, b) =>
            {
                int kCmp = ((int)a.Kind).CompareTo((int)b.Kind);
                if (kCmp != 0) { return kCmp; }
                int jbCmp = b.JunctionBoxCount.CompareTo(a.JunctionBoxCount);
                if (jbCmp != 0) { return jbCmp; }
                int cCmp = b.ConnectionCount.CompareTo(a.ConnectionCount);
                if (cCmp != 0) { return cCmp; }
                return a.AnchorEntityId.CompareTo(b.AnchorEntityId);
            });
        }

        private static GridInfo? ResolvePinnedAnchorGrid(
            Item ctrlItem,
            int subId,
            ushort anchorId,
            out bool anchorExistsOnSub)
        {
            anchorExistsOnSub = false;
            if (anchorId == 0 || anchorId == ctrlItem.ID) { return null; }
            if (Entity.FindEntityByID(anchorId) is not Item anchorItem ||
                anchorItem.Removed ||
                anchorItem.ParentInventory != null ||
                anchorItem.Submarine?.ID != subId)
            {
                return null;
            }

            anchorExistsOnSub = true;
            if (anchorItem.ConditionPercentage < XeGridBuilder.MinConditionPercentage ||
                anchorItem.Connections == null)
            {
                return null;
            }

            // Two-port disambiguation (power_out -> power -> power_in) so pinning a Relay or Battery
            // attaches to its output branch rather than jumping back onto its upstream feed grid.
            for (int i = 0; i < AnchorConnectionOrder.Length; i++)
            {
                string connName = AnchorConnectionOrder[i];
                for (int c = 0; c < anchorItem.Connections.Count; c++)
                {
                    var conn = anchorItem.Connections[c];
                    if (conn == null || !string.Equals(conn.Name, connName, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (IsLiveGrid(conn.Grid))
                    {
                        return conn.Grid;
                    }
                }
            }

            return null;
        }

        private static GridInfo? ResolveAutoMainGrid(int subId, ushort excludeCtrlId, out ushort bestAnchorId)
        {
            bestAnchorId = 0;
            GridInfo? bestGrid = null;
            int bestTier = 0;
            int bestJbCount = 0;
            int bestConnCount = 0;

            foreach (var grid in Powered.Grids.Values)
            {
                if (!TryInspectGridForSub(grid, subId, excludeCtrlId, out var cand))
                {
                    continue;
                }
                if (IsBetterAutoGridCandidate(
                    cand.Tier, cand.SubJbCount, cand.SubConnCount, cand.AnchorEntityId,
                    bestTier, bestJbCount, bestConnCount, bestAnchorId))
                {
                    bestTier = cand.Tier;
                    bestJbCount = cand.SubJbCount;
                    bestConnCount = cand.SubConnCount;
                    bestAnchorId = cand.AnchorEntityId;
                    bestGrid = grid;
                }
            }

            return bestGrid;
        }

        private static bool TryInspectGridForSub(
            GridInfo? grid,
            int subId,
            ushort excludeItemId,
            out GridCandidate candidate)
        {
            candidate = default;
            if (grid?.Connections == null || grid.Connections.Count == 0) { return false; }

            bool hasReactor = false;
            int subJbCount = 0;
            int subConnCount = 0;
            bool hasRelayOut = false;
            float relayMaxPower = 0f;
            bool anyRelayOn = false;
            bool hasBatteryOut = false;
            float batteryChargeRatio = -1f;

            Item? bestAnchorItem = null;
            int bestAnchorRank = int.MaxValue;

            for (int i = 0; i < grid.Connections.Count; i++)
            {
                var conn = grid.Connections[i];
                var it = conn?.Item;
                if (it == null || it.Removed || it.ParentInventory != null || it.Submarine?.ID != subId)
                {
                    continue;
                }
                if (excludeItemId != 0 && it.ID == excludeItemId) { continue; }
                if (it.ConditionPercentage < XeGridBuilder.MinConditionPercentage) { continue; }
                if (it.GetComponent<XeControllerComponent>() != null) { continue; }

                subConnCount++;
                int rank = 5;
                bool isPowerOut = string.Equals(conn!.Name, "power_out", StringComparison.OrdinalIgnoreCase);

                if (it.GetComponent<ReactorBase>() != null)
                {
                    hasReactor = true;
                    rank = 1;
                }
                else
                {
                    var pt = it.GetComponent<PowerTransfer>();
                    if (pt != null && !IsRelayComponent(pt))
                    {
                        subJbCount++;
                        rank = 2;
                    }
                    else if (isPowerOut && it.GetComponent<PowerContainer>() is { } pc)
                    {
                        hasBatteryOut = true;
                        float ratio = pc.Capacity > 0.0001f ? Math.Clamp(pc.Charge / pc.Capacity, 0f, 1f) : 0f;
                        if (ratio > batteryChargeRatio) { batteryChargeRatio = ratio; }
                        rank = 3;
                    }
                    else if (isPowerOut && pt != null && IsRelayComponent(pt))
                    {
                        hasRelayOut = true;
                        if (RelayMaxPowerProp != null && RelayMaxPowerProp.GetValue(pt) is float mp && float.IsFinite(mp))
                        {
                            relayMaxPower = Math.Max(relayMaxPower, mp);
                        }
                        if (RelayIsOnProp == null || (RelayIsOnProp.GetValue(pt) is bool isOn && isOn))
                        {
                            anyRelayOn = true;
                        }
                        rank = 4;
                    }
                }

                if (rank < bestAnchorRank || (rank == bestAnchorRank && (bestAnchorItem == null || it.ID < bestAnchorItem.ID)))
                {
                    bestAnchorRank = rank;
                    bestAnchorItem = it;
                }
            }

            if (bestAnchorItem == null || subConnCount == 0)
            {
                return false;
            }

            int tier = ComputeAutoGridTier(hasReactor, subJbCount, grid.Connections.Count);
            candidate = new GridCandidate(
                grid,
                bestAnchorItem.ID,
                bestAnchorItem,
                tier,
                subJbCount,
                subConnCount,
                hasReactor,
                hasRelayOut,
                relayMaxPower,
                anyRelayOn,
                hasBatteryOut,
                batteryChargeRatio);
            return true;
        }
    }
}
