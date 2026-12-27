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
        public float ReactorOutputWatts { get; init; }
        public float VanillaBatteryWatts { get; init; }
        public float GridVoltage { get; init; }
        public float ReserveRatio { get; init; }
        public bool IsShedding { get; init; }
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
            public int Head;
            public int Count;
            public float LastStoredWMin;
            public bool HasLastStored;
        }

        private static readonly Dictionary<int, SubTrendBuffer> BuffersBySub = new();
        private static readonly List<Submarine> LoadedSubScratch = new();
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
            reactorAndShoreWatts = 0f;
            vanillaBatteryWatts = 0f;
            gridVoltage = 0f;

            if (sub == null)
            {
                return;
            }

            float directReactorW = SumReactorListOutput(GetSubReactors(sub));
            if (directReactorW <= 1f)
            {
                foreach (var ds in sub.GetConnectedSubs())
                {
                    if (ds == null || ds == sub) { continue; }
                    directReactorW += SumReactorListOutput(GetSubReactors(ds));
                }
            }

            float analyzerGenW = 0f;
            float analyzerBatW = 0f;
            float bestV = 0f;
            var ctrls = XeNodeRegistry.GetControllers();
            for (int i = 0; i < ctrls.Count; i++)
            {
                var c = ctrls[i];
                if (c == null || c.Removed || c.ParentInventory != null || c.Submarine != sub) { continue; }
                var comp = c.GetComponent<XeControllerComponent>();
                if (comp == null) { continue; }

                var grid = comp.PowerInConn?.Grid ?? comp.PowerBusConn?.Grid;
                var breakdown = grid != null ? XeGridPowerAnalyzer.AnalyzeGrid(grid) : comp.LastGridBreakdown;
                if (breakdown.UpstreamGeneratorWatts > analyzerGenW) { analyzerGenW = breakdown.UpstreamGeneratorWatts; }
                if (breakdown.VanillaBatteryOutputWatts > analyzerBatW) { analyzerBatW = breakdown.VanillaBatteryOutputWatts; }
                if (breakdown.GridVoltage > bestV) { bestV = breakdown.GridVoltage; }
            }

            reactorAndShoreWatts = Math.Max(directReactorW, analyzerGenW);
            vanillaBatteryWatts = analyzerBatW;
            gridVoltage = bestV;
        }

        public static void RecordSample(int submarineId, in XePowerTrendSample sample)
        {
            if (submarineId == 0) { return; }

            if (!BuffersBySub.TryGetValue(submarineId, out var buf))
            {
                buf = new SubTrendBuffer();
                BuffersBySub[submarineId] = buf;
            }

            buf.Samples[buf.Head] = sample;
            buf.Head = (buf.Head + 1) % MaxSamples;
            if (buf.Count < MaxSamples)
            {
                buf.Count++;
            }
            buf.LastStoredWMin = sample.StoredWMin;
            buf.HasLastStored = true;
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

            float elapsed = _sampleAccum;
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

                float flowW = Math.Abs(pool.EmaNetFlowWatts) > 0.5f ? pool.EmaNetFlowWatts : pool.NetFlowWatts;
                if (Authority.IsClientOnly &&
                    Math.Abs(flowW) < 0.5f &&
                    BuffersBySub.TryGetValue(subId, out var prevBuf) &&
                    prevBuf.HasLastStored &&
                    elapsed > 0.1f)
                {
                    flowW = (pool.StoredWMin - prevBuf.LastStoredWMin) * 60f / elapsed;
                }

                ComputeGridSupply(sub, out float reactorW, out float vanillaBatW, out float gridV);
                var sample = new XePowerTrendSample
                {
                    EnergyRatio = pool.ChargeRatio,
                    StoredWMin = pool.StoredWMin,
                    CapacityWMin = pool.CapacityWMin,
                    NetFlowWatts = flowW,
                    WirelessLoadWatts = wp.TotalDemandWatts,
                    ReactorOutputWatts = reactorW,
                    VanillaBatteryWatts = vanillaBatW,
                    GridVoltage = gridV,
                    ReserveRatio = pool.ReserveRatio,
                    IsShedding = wp.IsShedding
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
            _sampleAccum = 0f;
        }
    }
}
