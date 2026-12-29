using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using XenoEnergistics.Network;
using XenoEnergistics.Protocol;

namespace XenoEnergistics.Power
{
    /// <summary>
    /// Single authoritative submarine power telemetry broadcast (Server -> ClientOnly) covering
    /// energy pool charge/flow, grid supply/other wired load, hub dispatch, and primary hub runtime flags.
    /// Eliminates ClientOnly Item.Condition differentiation and works even when 0 wireless devices are enrolled.
    /// </summary>
    public static class XePowerTelemetrySync
    {
        private const float FastSyncIntervalSeconds = 0.25f;
        private const float HeartbeatIntervalSeconds = 1.0f;

        private sealed class SubState
        {
            public XeNetPowerTelemetrySync LastSent;
            public bool HasSent;
            public float AccumSinceSend;
            public float EmaNetFlowWatts;
            public bool EmaSeeded;
        }

        private static readonly Dictionary<int, SubState> ServerStatesBySub = new();
        private static readonly Dictionary<int, XeNetPowerTelemetrySync> SyncedSnapshotsBySub = new();
        private static readonly List<Submarine> LoadedSubScratch = new();
        private static readonly HashSet<int> SeenSubIds = new();
        private static readonly List<int> PruneSubIds = new();
        private static readonly List<(ushort EntityId, float Watts)> DirectWiredScratch = new();
        private static float _evalAccum;

        public static event Action<XeNetPowerTelemetrySync>? OnPowerTelemetrySynced;

        public static bool TryGetSyncedSnapshot(int submarineId, out XeNetPowerTelemetrySync snapshot)
        {
            if (submarineId != 0 && SyncedSnapshotsBySub.TryGetValue(submarineId, out snapshot))
            {
                return true;
            }
            snapshot = default;
            return false;
        }

        public static IReadOnlyCollection<XeNetPowerTelemetrySync> GetAllServerSnapshotsForJoin()
        {
            var list = new List<XeNetPowerTelemetrySync>(ServerStatesBySub.Count);
            foreach (var st in ServerStatesBySub.Values)
            {
                if (st.HasSent)
                {
                    list.Add(st.LastSent);
                }
            }
            return list;
        }

        public static XeNetPowerTelemetrySync BuildAuthoritativePacket(int submarineId, float deltaTimeSeconds = 0f)
        {
            if (submarineId == 0) { return default; }

            var pool = XeEnergyPoolService.GetSnapshot(submarineId);
            var wp = XeWirelessPowerGridService.GetSnapshot(submarineId);
            XePowerTelemetry.ComputeSubGridMetrics(
                submarineId,
                out float supplyW,
                out float vanillaBatW,
                out float gridV,
                out float otherWiredLoadW);
            XePowerTelemetry.SumSubmarineWiredHubDispatch(
                submarineId,
                out float unwiredXeW,
                out float appliedChgW,
                out float appliedDisW);

            float instantFlowW = (appliedChgW > 0.5f || appliedDisW > 0.5f)
                ? (appliedChgW - appliedDisW)
                : pool.NetFlowWatts;

            if (!ServerStatesBySub.TryGetValue(submarineId, out var st))
            {
                st = new SubState();
                ServerStatesBySub[submarineId] = st;
            }

            float dt = Math.Max(0f, deltaTimeSeconds);
            if (dt > 0f || !st.EmaSeeded)
            {
                st.EmaNetFlowWatts = XeMath.UpdateEma(
                    st.EmaNetFlowWatts,
                    instantFlowW,
                    Math.Max(dt, 1f / 60f),
                    XeEnergyPoolService.EmaFlowTauSeconds,
                    st.EmaSeeded);
                st.EmaSeeded = true;
                if (Math.Abs(instantFlowW) < 0.5f && Math.Abs(st.EmaNetFlowWatts) < XePowerTelemetry.FlowIdleDeadbandWatts * 0.5f)
                {
                    st.EmaNetFlowWatts = 0f;
                }
            }

            XeEnergyPoolService.SetAuthoritativeFlow(submarineId, instantFlowW, st.EmaNetFlowWatts);

            XePowerTelemetry.CollectDirectWiredLoads(submarineId, DirectWiredScratch, XePowerTelemetry.MaxDirectWiredEntries);
            XeNetDirectWiredLoadEntry[] directWiredEntries;
            if (DirectWiredScratch.Count > 0)
            {
                directWiredEntries = new XeNetDirectWiredLoadEntry[DirectWiredScratch.Count];
                for (int i = 0; i < DirectWiredScratch.Count; i++)
                {
                    directWiredEntries[i] = new XeNetDirectWiredLoadEntry
                    {
                        EntityId = DirectWiredScratch[i].EntityId,
                        Watts = DirectWiredScratch[i].Watts
                    };
                }
            }
            else
            {
                directWiredEntries = Array.Empty<XeNetDirectWiredLoadEntry>();
            }

            var primary = XeEnergyPoolService.ResolvePrimaryController(submarineId);
            return new XeNetPowerTelemetrySync
            {
                SubmarineId = submarineId,
                StoredWMin = pool.StoredWMin,
                CapacityWMin = pool.CapacityWMin,
                MaxChargeWatts = pool.MaxChargeWatts,
                MaxTransferWatts = pool.MaxTransferWatts,
                MountedEnergyCellCount = pool.MountedEnergyCellCount,
                NetFlowWatts = instantFlowW,
                EmaNetFlowWatts = st.EmaNetFlowWatts,
                SupplyWatts = supplyW,
                VanillaBatteryWatts = vanillaBatW,
                OtherWiredLoadWatts = otherWiredLoadW,
                GridVoltage = gridV,
                UnwiredXeWatts = unwiredXeW,
                AppliedChargeWatts = appliedChgW,
                AppliedDischargeWatts = appliedDisW,
                WirelessTotalDemandWatts = wp.TotalDemandWatts,
                Tier0DemandWatts = wp.Tier0DemandWatts,
                Tier1DemandWatts = wp.Tier1DemandWatts,
                Tier2DemandWatts = wp.Tier2DemandWatts,
                IsShedding = wp.IsShedding,
                IsShorePower = XePowerTelemetry.IsDockedToOutpost(submarineId),
                PrimaryHubId = primary?.Item?.ID ?? 0,
                PrimaryHubSource = primary != null ? (byte)primary.ActiveSource : (byte)0,
                PrimaryHubOnUps = primary?.IsOnEmergencyUps ?? false,
                PrimaryHubCanRunHeavy = primary?.CanRunHeavyNodes ?? true,
                PrimaryHubSuppliedCount = primary?.SuppliedNodeCount ?? 0,
                PrimaryHubEffectiveVoltage = primary?.EffectiveWirelessVoltage ?? 0f,
                DirectWiredEntries = directWiredEntries
            };
        }

        public static void Tick(float deltaTime)
        {
            if (!Authority.IsServerAuthority || !XeRuntime.IsActiveGameplayContext() || Submarine.Loaded == null)
            {
                return;
            }

            float dt = Math.Max(0f, deltaTime);
            _evalAccum += dt;
            if (_evalAccum < FastSyncIntervalSeconds)
            {
                return;
            }

            float elapsed = _evalAccum;
            _evalAccum = 0f;

            LoadedSubScratch.Clear();
            SeenSubIds.Clear();
            foreach (var s in Submarine.Loaded)
            {
                if (s != null && !s.Removed) { LoadedSubScratch.Add(s); }
            }

            for (int i = 0; i < LoadedSubScratch.Count; i++)
            {
                int subId = LoadedSubScratch[i].ID;
                var pool = XeEnergyPoolService.GetSnapshot(subId);
                var wp = XeWirelessPowerGridService.GetSnapshot(subId);
                var primary = XeEnergyPoolService.ResolvePrimaryController(subId);
                if (primary == null && pool.CapacityWMin <= 0.01f && wp.EnrolledCount == 0)
                {
                    continue;
                }

                SeenSubIds.Add(subId);
                var pkt = BuildAuthoritativePacket(subId, elapsed);
                var st = ServerStatesBySub[subId];
                st.AccumSinceSend += elapsed;
                bool shouldSend = !st.HasSent ||
                                  st.AccumSinceSend >= HeartbeatIntervalSeconds ||
                                  HasMaterialDelta(in st.LastSent, in pkt);
                if (shouldSend)
                {
                    st.LastSent = pkt;
                    st.HasSent = true;
                    st.AccumSinceSend = 0f;
                    OnPowerTelemetrySynced?.Invoke(pkt);
                }
            }

            if (ServerStatesBySub.Count > SeenSubIds.Count)
            {
                PruneSubIds.Clear();
                foreach (var sid in ServerStatesBySub.Keys)
                {
                    if (!SeenSubIds.Contains(sid)) { PruneSubIds.Add(sid); }
                }
                for (int i = 0; i < PruneSubIds.Count; i++)
                {
                    ServerStatesBySub.Remove(PruneSubIds[i]);
                }
                PruneSubIds.Clear();
            }
        }

        private static bool HasMaterialDelta(in XeNetPowerTelemetrySync a, in XeNetPowerTelemetrySync b)
        {
            return Math.Abs(a.StoredWMin - b.StoredWMin) > 2.0f ||
                   Math.Abs(a.CapacityWMin - b.CapacityWMin) > 1.0f ||
                   a.MountedEnergyCellCount != b.MountedEnergyCellCount ||
                   Math.Abs(a.NetFlowWatts - b.NetFlowWatts) > 5.0f ||
                   (a.NetFlowWatts >= XePowerTelemetry.FlowIdleDeadbandWatts) != (b.NetFlowWatts >= XePowerTelemetry.FlowIdleDeadbandWatts) ||
                   (a.NetFlowWatts <= -XePowerTelemetry.FlowIdleDeadbandWatts) != (b.NetFlowWatts <= -XePowerTelemetry.FlowIdleDeadbandWatts) ||
                   Math.Abs(a.SupplyWatts - b.SupplyWatts) > 15.0f ||
                   Math.Abs(a.VanillaBatteryWatts - b.VanillaBatteryWatts) > 15.0f ||
                   Math.Abs(a.OtherWiredLoadWatts - b.OtherWiredLoadWatts) > 15.0f ||
                   Math.Abs(a.GridVoltage - b.GridVoltage) > 0.02f ||
                   Math.Abs(a.UnwiredXeWatts - b.UnwiredXeWatts) > 5.0f ||
                   Math.Abs(a.AppliedChargeWatts - b.AppliedChargeWatts) > 5.0f ||
                   Math.Abs(a.AppliedDischargeWatts - b.AppliedDischargeWatts) > 5.0f ||
                   Math.Abs(a.WirelessTotalDemandWatts - b.WirelessTotalDemandWatts) > 10.0f ||
                   a.IsShedding != b.IsShedding ||
                   a.IsShorePower != b.IsShorePower ||
                   a.PrimaryHubId != b.PrimaryHubId ||
                   a.PrimaryHubSource != b.PrimaryHubSource ||
                   a.PrimaryHubOnUps != b.PrimaryHubOnUps ||
                   a.PrimaryHubCanRunHeavy != b.PrimaryHubCanRunHeavy ||
                   DirectWiredChanged(a.DirectWiredEntries, b.DirectWiredEntries);
        }

        private static bool DirectWiredChanged(XeNetDirectWiredLoadEntry[]? a, XeNetDirectWiredLoadEntry[]? b)
        {
            int lenA = a?.Length ?? 0;
            int lenB = b?.Length ?? 0;
            if (lenA != lenB) { return true; }
            for (int i = 0; i < lenA; i++)
            {
                if (a![i].EntityId != b![i].EntityId || Math.Abs(a[i].Watts - b[i].Watts) > 15.0f)
                {
                    return true;
                }
            }
            return false;
        }

        public static void ApplySyncedSnapshot(XeNetPowerTelemetrySync pkt)
        {
            if (pkt.SubmarineId == 0) { return; }
            SyncedSnapshotsBySub[pkt.SubmarineId] = pkt;

            if (Authority.IsClientOnly)
            {
                XeWirelessPowerGridService.SyncClientHubWirelessLoad(
                    pkt.SubmarineId,
                    pkt.WirelessTotalDemandWatts,
                    pkt.UnwiredXeWatts,
                    pkt.AppliedChargeWatts,
                    pkt.AppliedDischargeWatts);

                var src = Enum.IsDefined(typeof(XePowerHubSource), (int)pkt.PrimaryHubSource)
                    ? (XePowerHubSource)pkt.PrimaryHubSource
                    : XePowerHubSource.None;
                if (pkt.PrimaryHubId != 0 &&
                    Entity.FindEntityByID(pkt.PrimaryHubId) is Item hubItem &&
                    !hubItem.Removed &&
                    hubItem.GetComponent<XeControllerComponent>() is { } hubCtrl)
                {
                    hubCtrl.ApplySyncedRuntimeState(
                        src,
                        pkt.PrimaryHubOnUps,
                        pkt.PrimaryHubCanRunHeavy,
                        pkt.PrimaryHubSuppliedCount,
                        pkt.PrimaryHubEffectiveVoltage);
                }
            }
        }

        public static void Reset()
        {
            ServerStatesBySub.Clear();
            SyncedSnapshotsBySub.Clear();
            LoadedSubScratch.Clear();
            SeenSubIds.Clear();
            PruneSubIds.Clear();
            _evalAccum = 0f;
        }
    }
}
