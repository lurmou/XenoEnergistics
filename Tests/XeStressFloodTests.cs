using Xunit;
using XenoEnergistics.Core;
using XenoEnergistics.Storage;

namespace XenoEnergistics.Tests
{
    public sealed class XeStressFloodTests
    {
        private sealed class FakeConditionStorage
        {
            public int slotIndex { get; set; } = 0;
            public int maxItemCount { get; set; } = 256;
            public int currentItemCount { get; set; } = 12;
            public string ItemIdentifier { get; set; } = "steel";
            public int QualityStacked { get; set; } = 1;
            public float ConditionStacked { get; set; } = 100f;
        }

        [Fact]
        public void ConditionStorageBridge_ReadsAndClampsCountSafely()
        {
            var fake = new FakeConditionStorage();
            Assert.True(XeConditionStorageBridge.TryReadComponentState(
                fake, out int slot, out int max, out int cur, out var id, out int quality, out float cond));
            Assert.Equal(0, slot);
            Assert.Equal(256, max);
            Assert.Equal(12, cur);
            Assert.Equal("steel", id.Value);
            Assert.Equal(1, quality);
            Assert.Equal(100f, cond);

            Assert.True(XeConditionStorageBridge.TrySetComponentCount(fake, 400));
            Assert.Equal(256, fake.currentItemCount);
            Assert.True(XeConditionStorageBridge.TrySetComponentCount(fake, -5));
            Assert.Equal(0, fake.currentItemCount);
            Assert.True(XeConditionStorageBridge.TrySetComponentCount(fake, 77));
            Assert.Equal(77, fake.currentItemCount);
        }
        [Fact]
        public void FloodConfig_ParsesPositionalAndKeyValueArgs()
        {
            Assert.True(XeFloodConfig.TryParseStartArgs(new[] { "start", "120", "weapons", "15", "30" }, 1, out var posCfg, out var err1));
            Assert.Equal(string.Empty, err1);
            Assert.Equal(120, posCfg.ItemsPerSecond);
            Assert.Equal(XeFloodMode.Weapons, posCfg.Mode);
            Assert.Equal(15f, posCfg.DurationSeconds);
            Assert.Equal(30, posCfg.ExtractPerSecond);

            Assert.True(XeFloodConfig.TryParseStartArgs(
                new[] { "rate=250", "mode=bulk", "duration=10.5", "extract=40", "interval=0.5", "seed=42" },
                0,
                out var kvCfg,
                out var err2));
            Assert.Equal(string.Empty, err2);
            Assert.Equal(250, kvCfg.ItemsPerSecond);
            Assert.Equal(XeFloodMode.Bulk, kvCfg.Mode);
            Assert.Equal(10.5f, kvCfg.DurationSeconds);
            Assert.Equal(40, kvCfg.ExtractPerSecond);
            Assert.Equal(0.5f, kvCfg.IntervalSeconds);
            Assert.Equal(42, kvCfg.Seed);
        }

        [Fact]
        public void FloodConfig_ClampsExtremeValuesAndRejectsUnknownMode()
        {
            Assert.True(XeFloodConfig.TryParseStartArgs(new[] { "rate=99999", "interval=0.01", "extract=-5" }, 0, out var cfg, out _));
            Assert.Equal(5000, cfg.ItemsPerSecond);
            Assert.Equal(0.05f, cfg.IntervalSeconds);
            Assert.Equal(0, cfg.ExtractPerSecond);

            Assert.False(XeFloodConfig.TryParseStartArgs(new[] { "mode=bogus" }, 0, out _, out var err));
            Assert.Contains("Invalid mode", err);
        }

        [Fact]
        public void LatencyStats_ComputesExactPercentilesAndRingWrap()
        {
            var stats = new XeLatencyStats(capacity: 100);
            for (int i = 1; i <= 100; i++)
            {
                stats.Record(i);
            }

            Assert.Equal(100, stats.Count);
            Assert.Equal(50.5, stats.AvgMs, 3);
            Assert.Equal(100.0, stats.MaxMs, 3);
            Assert.Equal(50.0, stats.Percentile(0.50), 3);
            Assert.Equal(95.0, stats.Percentile(0.95), 3);
            Assert.Equal(99.0, stats.Percentile(0.99), 3);

            // Wrap around ring buffer with fast samples; max stays lifetime max while P95 reflects recent window.
            for (int i = 0; i < 100; i++)
            {
                stats.Record(1.5);
            }
            Assert.Equal(200, stats.Count);
            Assert.Equal(100.0, stats.MaxMs, 3);
            Assert.Equal(1.5, stats.Percentile(0.95), 3);
        }

        [Fact]
        public void StutterMonitor_TracksTpsAndHitchBuckets()
        {
            var mon = new XeStutterMonitor();
            mon.RecordFrame(16.0, 0.5);
            mon.RecordFrame(22.0, 1.2);
            mon.RecordFrame(35.0, 4.5);
            mon.RecordFrame(55.0, 6.2);

            Assert.Equal(4, mon.FrameCount);
            Assert.Equal(3, mon.HitchOver20Ms);
            Assert.Equal(2, mon.HitchOver33Ms);
            Assert.Equal(1, mon.HitchOver50Ms);
            Assert.Equal(2, mon.XeOver4Ms);
            Assert.Equal(55.0, mon.MaxFrameMs, 3);
            Assert.Equal(6.2, mon.MaxXeTickMs, 3);
            Assert.True(mon.EstimatedTps > 30.0 && mon.EstimatedTps < 33.0);
        }
    }
}
