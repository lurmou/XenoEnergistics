using ELN.Core;
using ELN.Power;
using Microsoft.Xna.Framework;
using Xunit;

namespace ELN.Tests.Power
{
    public sealed class StageDWirelessPowerAndRelocatorTests
    {
        [Fact]
        public void AllocateTierVoltages_ShedsLowBeforeStandardAndCritical()
        {
            // Full supply -> regulated <= 1.05V across all tiers, no shedding
            var full = ElnWirelessPowerGridService.AllocateTierVoltages(
                availableWatts: 5000f, hubBaseVoltage: 1.2f,
                tier0Watts: 2000f, tier1Watts: 1500f, tier2Watts: 500f);
            Assert.Equal(1.05f, full.V0, 2);
            Assert.Equal(1.05f, full.V1, 2);
            Assert.Equal(1.05f, full.V2, 2);
            Assert.False(full.IsShedding);

            // Deficit: 2500W available vs 2000W Critical + 1500W Standard + 500W Low
            // Critical gets 1.00V, Standard gets 500/1500 = 0.333V, Low gets 0V
            var shed = ElnWirelessPowerGridService.AllocateTierVoltages(
                availableWatts: 2500f, hubBaseVoltage: 1.0f,
                tier0Watts: 2000f, tier1Watts: 1500f, tier2Watts: 500f);
            Assert.Equal(1.0f, shed.V0, 2);
            Assert.Equal(0.333f, shed.V1, 2);
            Assert.Equal(0f, shed.V2, 2);
            Assert.True(shed.IsShedding);

            // Severe deficit: 1000W available vs 2000W Critical -> Critical at 0.5V, others 0V
            var criticalBrownout = ElnWirelessPowerGridService.AllocateTierVoltages(
                availableWatts: 1000f, hubBaseVoltage: 1.0f,
                tier0Watts: 2000f, tier1Watts: 1000f, tier2Watts: 500f);
            Assert.Equal(0.5f, criticalBrownout.V0, 2);
            Assert.Equal(0f, criticalBrownout.V1, 2);
            Assert.Equal(0f, criticalBrownout.V2, 2);
            Assert.True(criticalBrownout.IsShedding);

            // Blackout: hubBaseVoltage = 0 -> all 0V
            var blackout = ElnWirelessPowerGridService.AllocateTierVoltages(
                availableWatts: 0f, hubBaseVoltage: 0f,
                tier0Watts: 1000f, tier1Watts: 0f, tier2Watts: 0f);
            Assert.Equal(0f, blackout.V0, 2);
            Assert.Equal(0f, blackout.V1, 2);
            Assert.Equal(0f, blackout.V2, 2);
            Assert.True(blackout.IsShedding);
        }

        [Fact]
        public void WirelessPowerEntriesSerialization_RoundtripsAndHandlesCorruptInput()
        {
            var entries = new[]
            {
                new ElnWirelessPowerEntry { EntityId = 101, Tier = ElnPowerPriorityTier.Critical },
                new ElnWirelessPowerEntry { EntityId = 205, Tier = ElnPowerPriorityTier.Low }
            };

            string json = ElnWirelessPowerGridService.SerializeEntries(entries);
            var parsed = ElnWirelessPowerGridService.DeserializeEntries(json);

            Assert.Equal(2, parsed.Count);
            Assert.Equal((ushort)101, parsed[0].EntityId);
            Assert.Equal(ElnPowerPriorityTier.Critical, parsed[0].Tier);
            Assert.Equal((ushort)205, parsed[1].EntityId);
            Assert.Equal(ElnPowerPriorityTier.Low, parsed[1].Tier);

            Assert.Empty(ElnWirelessPowerGridService.DeserializeEntries(""));
            Assert.Empty(ElnWirelessPowerGridService.DeserializeEntries("{not valid json"));
        }

        [Fact]
        public void SnapLocalPositionToGrid_SnapsCleanlyToFourPixelGrid()
        {
            Assert.Equal(new Vector2(100f, -48f), ElnFixtureRelocatorService.SnapLocalPositionToGrid(new Vector2(101.4f, -49.2f), 4f));
            Assert.Equal(new Vector2(104f, -48f), ElnFixtureRelocatorService.SnapLocalPositionToGrid(new Vector2(102.5f, -46.8f), 4f));
        }

        [Fact]
        public void AllocateTierVoltages_RespectsPowerGridProfilesWithoutFalseShedding()
        {
            // SilentRunning cuts Low (tier 2) intentionally -> if T0+T1 is met, IsShedding stays false
            var silent = ElnWirelessPowerGridService.AllocateTierVoltages(
                availableWatts: 3500f, hubBaseVoltage: 1.0f,
                tier0Watts: 2000f, tier1Watts: 1500f, tier2Watts: 900f,
                profile: ElnPowerGridProfile.SilentRunning);
            Assert.Equal(1.0f, silent.V0, 2);
            Assert.Equal(1.0f, silent.V1, 2);
            Assert.Equal(0f, silent.V2, 2);
            Assert.False(silent.IsShedding);

            // EmergencyBattery cuts both Standard and Low, keeping only Critical
            var eco = ElnWirelessPowerGridService.AllocateTierVoltages(
                availableWatts: 2000f, hubBaseVoltage: 1.0f,
                tier0Watts: 2000f, tier1Watts: 1500f, tier2Watts: 900f,
                profile: ElnPowerGridProfile.EmergencyBattery);
            Assert.Equal(1.0f, eco.V0, 2);
            Assert.Equal(0f, eco.V1, 2);
            Assert.Equal(0f, eco.V2, 2);
            Assert.False(eco.IsShedding);

            // Combat cuts Low and warns only if T0+T1 deficit occurs
            var combatDeficit = ElnWirelessPowerGridService.AllocateTierVoltages(
                availableWatts: 2500f, hubBaseVoltage: 1.0f,
                tier0Watts: 2000f, tier1Watts: 1500f, tier2Watts: 500f,
                profile: ElnPowerGridProfile.Combat);
            Assert.Equal(1.0f, combatDeficit.V0, 2);
            Assert.Equal(0.333f, combatDeficit.V1, 2);
            Assert.Equal(0f, combatDeficit.V2, 2);
            Assert.True(combatDeficit.IsShedding);
        }

        [Fact]
        public void ResolveEffectiveTier_PromotesCombatPriorityOnlyInCombatProfile()
        {
            Assert.Equal(ElnPowerPriorityTier.Critical, ElnWirelessPowerGridService.ResolveEffectiveTier(
                ElnPowerPriorityTier.Standard, isCombatPriority: true, ElnPowerGridProfile.Combat));
            Assert.Equal(ElnPowerPriorityTier.Standard, ElnWirelessPowerGridService.ResolveEffectiveTier(
                ElnPowerPriorityTier.Standard, isCombatPriority: false, ElnPowerGridProfile.Combat));
            Assert.Equal(ElnPowerPriorityTier.Standard, ElnWirelessPowerGridService.ResolveEffectiveTier(
                ElnPowerPriorityTier.Standard, isCombatPriority: true, ElnPowerGridProfile.Normal));
        }

        [Fact]
        public void UpdateEma_SeedsAndConvergesExponentially()
        {
            Assert.Equal(1200f, ElnWirelessPowerGridService.UpdateEma(0f, 1200f, 0.5f, 5f, seeded: false), 2);
            Assert.Equal(1200f, ElnWirelessPowerGridService.UpdateEma(1200f, 2000f, 0f, 5f, seeded: true), 2);

            float fast = ElnWirelessPowerGridService.UpdateEma(0f, 1000f, 5f, 5f, seeded: true);
            float slow = ElnWirelessPowerGridService.UpdateEma(0f, 1000f, 5f, 30f, seeded: true);
            Assert.True(fast > slow);
            Assert.InRange(fast, 620f, 645f); // 1 - e^-1 ≈ 63.2%
            Assert.InRange(slow, 145f, 165f); // 1 - e^(-1/6) ≈ 15.35%
        }

        [Fact]
        public void ComputeBidirectionalDispatch_RespectsCustomReserveAndChargeCap()
        {
            // Grid surplus 3000W, charge rate capped at 40% of 4500W = 1800W
            var chg = ElnEnergyPoolService.ComputeBidirectionalDispatch(
                gridPowerWatts: 6000f, gridLoadWatts: 3000f,
                storedWMin: 5000f, capacityWMin: 10000f,
                maxChargeWatts: 4500f * 0.40f, maxDischargeWatts: 4500f,
                mode: ElnPowerHubMode.PeakShave, reserveRatio: 0.35f);
            Assert.Equal(1800f, chg.ChargeWatts, 1);
            Assert.Equal(0f, chg.DischargeWatts, 1);

            // Deficit at 30% stored with 35% reserve in PeakShave -> blocks discharge
            var blocked = ElnEnergyPoolService.ComputeBidirectionalDispatch(
                gridPowerWatts: 1000f, gridLoadWatts: 3000f,
                storedWMin: 3000f, capacityWMin: 10000f,
                maxChargeWatts: 1800f, maxDischargeWatts: 4500f,
                mode: ElnPowerHubMode.PeakShave, reserveRatio: 0.35f);
            Assert.Equal(0f, blocked.DischargeWatts, 1);

            // FullEmergency ignores reserve floor and supplies full deficit up to maxDischargeWatts
            var emergency = ElnEnergyPoolService.ComputeBidirectionalDispatch(
                gridPowerWatts: 1000f, gridLoadWatts: 3000f,
                storedWMin: 3000f, capacityWMin: 10000f,
                maxChargeWatts: 1800f, maxDischargeWatts: 4500f,
                mode: ElnPowerHubMode.FullEmergency, reserveRatio: 0.35f);
            Assert.Equal(2000f, emergency.DischargeWatts, 1);
        }

        [Fact]
        public void PowerTrendHistory_CircularBufferPreservesOrderAndCapsAtMaxSamples()
        {
            ElnPowerTrendHistory.Reset();
            var list = new System.Collections.Generic.List<ElnPowerTrendSample>();

            try
            {
                for (int i = 0; i < 110; i++)
                {
                    ElnPowerTrendHistory.RecordSample(77, new ElnPowerTrendSample
                    {
                        EnergyRatio = i / 110f,
                        StoredWMin = i * 10f,
                        CapacityWMin = 1100f,
                        NetFlowWatts = i - 50f,
                        WirelessLoadWatts = 1200f + i,
                        ReactorOutputWatts = 2400f + i,
                        ReserveRatio = 0.15f,
                        IsShedding = i % 10 == 0
                    });
                }

                int count = ElnPowerTrendHistory.CopySamples(77, list);
                Assert.Equal(ElnPowerTrendHistory.MaxSamples, count);
                Assert.Equal(90, list.Count);
                Assert.Equal(200f, list[0].StoredWMin, 1);   // Oldest retained is sample #20 (20 * 10 = 200)
                Assert.Equal(1090f, list[^1].StoredWMin, 1); // Newest is sample #109

                Assert.True(ElnPowerTrendHistory.TryGetLatest(77, out var latest));
                Assert.Equal(1090f, latest.StoredWMin, 1);
                Assert.Equal(2509f, latest.ReactorOutputWatts, 1);
            }
            finally
            {
                ElnPowerTrendHistory.Reset();
            }
        }
    }
}
