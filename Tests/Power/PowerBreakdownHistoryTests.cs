using System;
using XenoEnergistics.Power;
using Xunit;

namespace XenoEnergistics.Tests.Power
{
    public sealed class PowerBreakdownHistoryTests
    {
        private static XeSubPowerBalance MakeBalance(float supplyW, float wirelessW, float otherWiredW = 0f, float chargeW = 0f, float dischargeW = 0f, bool isShore = false)
        {
            return new XeSubPowerBalance
            {
                SupplyW = supplyW,
                WirelessW = wirelessW,
                OtherWiredLoadW = otherWiredW,
                ChargeW = chargeW,
                DischargeW = dischargeW,
                TotalDemandW = wirelessW + otherWiredW + chargeW,
                BalanceW = supplyW + dischargeW - (wirelessW + otherWiredW + chargeW),
                IsShorePower = isShore
            };
        }

        [Fact]
        public void Record_ReusesSnapshotId_WhenWithinDeadband()
        {
            var pool = new XePowerBreakdownPool();
            var bal1 = MakeBalance(1500f, 1200f, 100f);
            var bal2 = MakeBalance(1503f, 1202f, 101f);
            var c1 = new[]
            {
                new XeBreakdownConsumerEntry(10, 1000f, XeBreakdownConsumerKind.WirelessCritical),
                new XeBreakdownConsumerEntry(20, 200f, XeBreakdownConsumerKind.WirelessStandard),
                new XeBreakdownConsumerEntry(30, 100f, XeBreakdownConsumerKind.DirectWired)
            };
            var c2 = new[]
            {
                new XeBreakdownConsumerEntry(10, 1004f, XeBreakdownConsumerKind.WirelessCritical),
                new XeBreakdownConsumerEntry(20, 198f, XeBreakdownConsumerKind.WirelessStandard),
                new XeBreakdownConsumerEntry(30, 102f, XeBreakdownConsumerKind.DirectWired)
            };

            int id1 = pool.Record(in bal1, 1000f, 200f, 0f, c1);
            int id2 = pool.Record(in bal2, 1003f, 198f, 0f, c2);

            Assert.True(id1 > 0);
            Assert.Equal(id1, id2);
            Assert.Equal(1, pool.Count);
        }

        [Fact]
        public void Record_AllocatesNewSnapshotId_OnSignificantChange_AndPreservesHistory()
        {
            var pool = new XePowerBreakdownPool();
            var bal1 = MakeBalance(1500f, 1200f, 100f);
            var bal2 = MakeBalance(1800f, 1200f, 400f);
            var c1 = new[] { new XeBreakdownConsumerEntry(10, 1000f, XeBreakdownConsumerKind.WirelessCritical) };
            var c2 = new[]
            {
                new XeBreakdownConsumerEntry(10, 1000f, XeBreakdownConsumerKind.WirelessCritical),
                new XeBreakdownConsumerEntry(44, 300f, XeBreakdownConsumerKind.DirectWired)
            };

            int id1 = pool.Record(in bal1, 1000f, 200f, 0f, c1);
            int id2 = pool.Record(in bal2, 1000f, 200f, 0f, c2);

            Assert.NotEqual(id1, id2);
            Assert.Equal(2, pool.Count);
            Assert.True(pool.TryGet(id1, out var s1));
            Assert.True(pool.TryGet(id2, out var s2));
            Assert.Equal(1500f, s1.Balance.SupplyW);
            Assert.Single(s1.Consumers);
            Assert.Equal(1800f, s2.Balance.SupplyW);
            Assert.Equal(2, s2.Consumers.Length);
            Assert.Equal((ushort)44, s2.Consumers[1].EntityId);
        }

        [Fact]
        public void Prune_EvictsUnreferencedSnapshots_AndKeepsLiveOnes()
        {
            var pool = new XePowerBreakdownPool();
            var b1 = MakeBalance(1000f, 800f);
            var b2 = MakeBalance(2000f, 1600f);
            var b3 = MakeBalance(3000f, 2400f);

            int id1 = pool.Record(in b1, 800f, 0f, 0f, Array.Empty<XeBreakdownConsumerEntry>());
            int id2 = pool.Record(in b2, 1600f, 0f, 0f, Array.Empty<XeBreakdownConsumerEntry>());
            int id3 = pool.Record(in b3, 2400f, 0f, 0f, Array.Empty<XeBreakdownConsumerEntry>());
            Assert.Equal(3, pool.Count);

            var ring = new XePowerTrendSample[4];
            ring[0] = new XePowerTrendSample { BreakdownSnapshotId = id2 };
            ring[1] = new XePowerTrendSample { BreakdownSnapshotId = id3 };
            pool.Prune(ring, count: 2);

            Assert.Equal(2, pool.Count);
            Assert.False(pool.TryGet(id1, out _));
            Assert.True(pool.TryGet(id2, out _));
            Assert.True(pool.TryGet(id3, out _));

            // Evicting everything including _lastId must reset cleanly without breaking future inserts.
            ring[0] = default;
            ring[1] = default;
            pool.Prune(ring, count: 2);
            Assert.Equal(0, pool.Count);
            Assert.False(pool.TryGet(0, out _));
            int id4 = pool.Record(in b3, 2400f, 0f, 0f, Array.Empty<XeBreakdownConsumerEntry>());
            Assert.True(id4 > 0);
            Assert.Equal(1, pool.Count);
        }
    }
}
