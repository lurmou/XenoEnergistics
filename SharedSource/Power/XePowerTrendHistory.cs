using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using XenoEnergistics.Network;

namespace XenoEnergistics.Power
{
    public readonly struct XePowerTrendSample
    {
        public float EnergyRatio { get; init; }
        public float StoredWMin { get; init; }
        public float CapacityWMin { get; init; }
        public float NetFlowWatts { get; init; }
        public float WirelessLoadWatts { get; init; }
        public float TotalLoadWatts { get; init; }
        public float OtherWiredLoadWatts { get; init; }
        public float ReactorOutputWatts { get; init; }
        public float VanillaBatteryWatts { get; init; }
        public float GridVoltage { get; init; }
        public float ReserveRatio { get; init; }
        public bool IsShedding { get; init; }
        public int BreakdownSnapshotId { get; init; }
    }

    /// <summary>
    /// 90-second 1Hz circular telemetry buffer tracking Energy Pool %, Reactor output kW,
    /// Wireless ship power demand kW, net charge/discharge flow, and load-shedding windows.
    /// </summary>
    public static class XePowerTrendHistory
    {
        public const int MaxSamples = 90;
        public const float SampleIntervalSeconds = XeTickCadence.PowerTrendSampleIntervalSeconds;

        private static readonly float[] NicePowerCeilingStepsKw =
        {
            1f, 2f, 5f, 10f, 15f, 20f, 30f, 50f, 75f, 100f
        };

        /// <summary>
        /// Computes a clean, auto-scaling upper ceiling in kW for the 90-second power oscilloscope
        /// with >=15% headroom above <paramref name="peakWatts"/>, supporting arbitrary high-power reactors (100kW+).
        /// </summary>
        public static float ComputeNicePowerCeilingKw(float peakWatts)
        {
            float safePeakWatts = float.IsFinite(peakWatts) && peakWatts > 0f ? peakWatts : 0f;
            float neededKw = MathF.Max(1.0f, (safePeakWatts / 1000f) * 1.15f);
            for (int i = 0; i < NicePowerCeilingStepsKw.Length; i++)
            {
                if (neededKw <= NicePowerCeilingStepsKw[i])
                {
                    return NicePowerCeilingStepsKw[i];
                }
            }

            float magnitude = MathF.Pow(10f, MathF.Floor(MathF.Log10(neededKw)));
            float norm = neededKw / magnitude;
            float niceNorm = norm <= 1f ? 1f
                : norm <= 1.5f ? 1.5f
                : norm <= 2f ? 2f
                : norm <= 3f ? 3f
                : norm <= 5f ? 5f
                : norm <= 7.5f ? 7.5f
                : 10f;
            return niceNorm * magnitude;
        }

        private sealed class SubTrendBuffer
        {
            public readonly XePowerTrendSample[] Samples = new XePowerTrendSample[MaxSamples];
            public readonly XePowerBreakdownPool Breakdowns = new();
            public int Head;
            public int Count;
            public float LastStoredWMin;
            public bool HasLastStored;
        }

        private static readonly Dictionary<int, SubTrendBuffer> BuffersBySub = new();
        private static readonly List<Submarine> LoadedSubScratch = new();
        private static readonly List<XeBreakdownConsumerEntry> BreakdownEntryScratch = new(48);
        private static readonly List<(ushort EntityId, float Watts)> DirectWiredScratch = new(XePowerTelemetry.MaxDirectWiredEntries);
        private static float _sampleAccum;

        private static List<(Item Item, Reactor Reactor)> GetSubReactors(Submarine sub)
        {
            return SubmarineEntityIndex.GetSnapshot(sub).Reactors;
        }

        private static float SumReactorListOutput(List<(Item Item, Reactor Reactor)> reactors)
        {
            float sumWatts = 0f;
            for (int i = 0; i < reactors.Count; i++)
            {
                var reactor = reactors[i].Reactor;
                float outW = Math.Max(0f, -reactor.CurrPowerConsumption);
                if (outW <= 0.1f && reactor.PowerOn && reactor.TurbineOutput > 0.5f && reactor.MaxPowerOutput > 0.1f)
                {
                    outW = reactor.MaxPowerOutput * Math.Clamp(reactor.TurbineOutput / 100f, 0f, 1f);
                }
                sumWatts += outW;
            }
            return sumWatts;
        }

        public static void OnItemRemoved(Item? item)
        {
            if (item == null || !XeSessionLifecycle.CanTouchWorldEntities) { return; }
            SubmarineEntityIndex.OnItemRemoved(item);
        }

        public static float ComputeReactorOutputWatts(Submarine? sub)
        {
            ComputeGridSupply(sub, out float reactorAndShoreW, out _, out _);
            return reactorAndShoreW;
        }

        public static void ComputeGridSupply(
            Submarine? sub,
            out float reactorAndShoreWatts,
            out float vanillaBatteryWatts,
            out float gridVoltage)
        {
            ComputeGridSupply(sub, out reactorAndShoreWatts, out vanillaBatteryWatts, out gridVoltage, out _);
        }

        public static void ComputeGridSupply(
            Submarine? sub,
            out float reactorAndShoreWatts,
            out float vanillaBatteryWatts,
            out float gridVoltage,
            out float otherWiredLoadWatts)
        {
            reactorAndShoreWatts = 0f;
            vanillaBatteryWatts = 0f;
            gridVoltage = 0f;
            otherWiredLoadWatts = 0f;

            if (sub == null) { return; }

            if (Authority.IsClientOnly && XePowerTelemetrySync.TryGetSyncedSnapshot(sub.ID, out var auth))
            {
                reactorAndShoreWatts = auth.SupplyWatts;
                vanillaBatteryWatts = auth.VanillaBatteryWatts;
                gridVoltage = auth.GridVoltage;
                otherWiredLoadWatts = auth.OtherWiredLoadWatts;
                return;
            }

            XePowerTelemetry.ComputeSubGridMetrics(
                sub.ID,
                out reactorAndShoreWatts,
                out vanillaBatteryWatts,
                out gridVoltage,
                out otherWiredLoadWatts);
        }

        public static void RecordSample(int submarineId, in XePowerTrendSample sample)
        {
            if (submarineId == 0) { return; }

            if (!BuffersBySub.TryGetValue(submarineId, out var buf))
            {
                buf = new SubTrendBuffer();
                BuffersBySub[submarineId] = buf;
            }

            int evictedSnapshotId = buf.Count >= MaxSamples ? buf.Samples[buf.Head].BreakdownSnapshotId : 0;
            buf.Samples[buf.Head] = sample;
            buf.Head = (buf.Head + 1) % MaxSamples;
            if (buf.Count < MaxSamples)
            {
                buf.Count++;
            }
            buf.LastStoredWMin = sample.StoredWMin;
            buf.HasLastStored = true;
            if (evictedSnapshotId != 0 && evictedSnapshotId != sample.BreakdownSnapshotId)
            {
                buf.Breakdowns.Prune(buf.Samples, buf.Count);
            }
        }

        public static bool TryGetBreakdownSnapshot(int submarineId, int snapshotId, out XePowerBreakdownSnapshot snapshot)
        {
            if (submarineId != 0 && snapshotId != 0 && BuffersBySub.TryGetValue(submarineId, out var buf))
            {
                return buf.Breakdowns.TryGet(snapshotId, out snapshot);
            }
            snapshot = default;
            return false;
        }

        public static int CopySamples(int submarineId, List<XePowerTrendSample> destination)
        {
            if (destination == null) { throw new ArgumentNullException(nameof(destination)); }
            destination.Clear();

            if (submarineId == 0 || !BuffersBySub.TryGetValue(submarineId, out var buf) || buf.Count == 0)
            {
                return 0;
            }

            int start = buf.Count < MaxSamples ? 0 : buf.Head;
            for (int i = 0; i < buf.Count; i++)
            {
                destination.Add(buf.Samples[(start + i) % MaxSamples]);
            }
            return buf.Count;
        }

        public static bool TryGetLatest(int submarineId, out XePowerTrendSample latest)
        {
            if (submarineId != 0 && BuffersBySub.TryGetValue(submarineId, out var buf) && buf.Count > 0)
            {
                int idx = (buf.Head - 1 + MaxSamples) % MaxSamples;
                latest = buf.Samples[idx];
                return true;
            }
            latest = default;
            return false;
        }

        public static void Tick(float deltaTime)
        {
            if (!XeRuntime.IsActiveGameplayContext()) { return; }
            _sampleAccum += Math.Max(0f, deltaTime);
            if (_sampleAccum < SampleIntervalSeconds)
            {
                return;
            }

            _sampleAccum = 0f;

            if (Submarine.Loaded == null)
            {
                return;
            }

            LoadedSubScratch.Clear();
            foreach (var s in Submarine.Loaded)
            {
                if (s != null) { LoadedSubScratch.Add(s); }
            }
            for (int si = 0; si < LoadedSubScratch.Count; si++)
            {
                var sub = LoadedSubScratch[si];
                if (sub == null) { continue; }
                int subId = sub.ID;
                var pool = XeEnergyPoolService.GetSnapshot(subId);
                var wp = XeWirelessPowerGridService.GetSnapshot(subId);
                bool hasHub = HasSubmarinePowerHub(subId);

                if (!hasHub && pool.CapacityWMin <= 0.01f && wp.EnrolledCount == 0)
                {
                    continue;
                }

                float flowW = XePowerTelemetry.ResolveFlowForDisplay(in pool);

                ComputeGridSupply(sub, out float reactorW, out float vanillaBatW, out float gridV, out float otherWiredW);
                var balance = XePowerTelemetry.ComputeSubPowerBalance(subId, in pool, in wp, reactorW, vanillaBatW, otherWiredW);
                int snapshotId = 0;
#if CLIENT
                if (!BuffersBySub.TryGetValue(subId, out var existingBuf))
                {
                    existingBuf = new SubTrendBuffer();
                    BuffersBySub[subId] = existingBuf;
                }
                float t0W = wp.Tier0DemandWatts, t1W = wp.Tier1DemandWatts, t2W = wp.Tier2DemandWatts;
                if (Authority.IsClientOnly && XePowerTelemetrySync.TryGetSyncedSnapshot(subId, out var authSnap))
                {
                    t0W = authSnap.Tier0DemandWatts; t1W = authSnap.Tier1DemandWatts; t2W = authSnap.Tier2DemandWatts;
                }
                XePowerBreakdownCollector.Collect(subId, BreakdownEntryScratch, DirectWiredScratch);
                snapshotId = existingBuf.Breakdowns.Record(in balance, t0W, t1W, t2W, BreakdownEntryScratch);
#endif
                var sample = new XePowerTrendSample
                {
                    EnergyRatio = pool.ChargeRatio,
                    StoredWMin = pool.StoredWMin,
                    CapacityWMin = pool.CapacityWMin,
                    NetFlowWatts = flowW,
                    WirelessLoadWatts = wp.TotalDemandWatts,
                    TotalLoadWatts = balance.TotalDemandW,
                    OtherWiredLoadWatts = balance.OtherWiredLoadW,
                    ReactorOutputWatts = balance.SupplyW,
                    VanillaBatteryWatts = balance.VanillaBatteryW,
                    GridVoltage = gridV,
                    ReserveRatio = pool.ReserveRatio,
                    IsShedding = wp.IsShedding,
                    BreakdownSnapshotId = snapshotId
                };

                RecordSample(subId, in sample);
            }
        }

        private static bool HasSubmarinePowerHub(int submarineId)
        {
            var ctrls = XeNodeRegistry.GetControllers();
            for (int i = 0; i < ctrls.Count; i++)
            {
                var h = ctrls[i];
                if (h != null && !h.Removed && h.ParentInventory == null && h.Submarine?.ID == submarineId)
                {
                    return true;
                }
            }
            return false;
        }

        public static void Reset()
        {
            BuffersBySub.Clear();
            LoadedSubScratch.Clear();
            BreakdownEntryScratch.Clear();
            DirectWiredScratch.Clear();
            _sampleAccum = 0f;
        }
    }
}
