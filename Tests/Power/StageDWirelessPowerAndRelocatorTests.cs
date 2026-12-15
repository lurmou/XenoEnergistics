using XenoEnergistics.Core;
using XenoEnergistics.Display;
using XenoEnergistics.Power;
using Microsoft.Xna.Framework;
using Xunit;

namespace XenoEnergistics.Tests.Power
{
    public sealed class StageDWirelessPowerAndRelocatorTests
    {
        [Fact]
        public void AllocateTierVoltages_ShedsLowBeforeStandardAndCritical()
        {
            // Full supply -> regulated <= 1.05V across all tiers, no shedding
            var full = XeWirelessPowerGridService.AllocateTierVoltages(
                availableWatts: 5000f, hubBaseVoltage: 1.2f,
                tier0Watts: 2000f, tier1Watts: 1500f, tier2Watts: 500f);
            Assert.Equal(1.05f, full.V0, 2);
            Assert.Equal(1.05f, full.V1, 2);
            Assert.Equal(1.05f, full.V2, 2);
            Assert.False(full.IsShedding);

            // Deficit: 2500W available vs 2000W Critical + 1500W Standard + 500W Low
            // Critical gets 1.00V, Standard gets 500/1500 = 0.333V, Low gets 0V
            var shed = XeWirelessPowerGridService.AllocateTierVoltages(
                availableWatts: 2500f, hubBaseVoltage: 1.0f,
                tier0Watts: 2000f, tier1Watts: 1500f, tier2Watts: 500f);
            Assert.Equal(1.0f, shed.V0, 2);
            Assert.Equal(0.333f, shed.V1, 2);
            Assert.Equal(0f, shed.V2, 2);
            Assert.True(shed.IsShedding);

            // Severe deficit: 1000W available vs 2000W Critical -> Critical at 0.5V, others 0V
            var criticalBrownout = XeWirelessPowerGridService.AllocateTierVoltages(
                availableWatts: 1000f, hubBaseVoltage: 1.0f,
                tier0Watts: 2000f, tier1Watts: 1000f, tier2Watts: 500f);
            Assert.Equal(0.5f, criticalBrownout.V0, 2);
            Assert.Equal(0f, criticalBrownout.V1, 2);
            Assert.Equal(0f, criticalBrownout.V2, 2);
            Assert.True(criticalBrownout.IsShedding);

            // Blackout: hubBaseVoltage = 0 -> all 0V
            var blackout = XeWirelessPowerGridService.AllocateTierVoltages(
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
                new XeWirelessPowerEntry { EntityId = 101, Tier = XePowerPriorityTier.Critical },
                new XeWirelessPowerEntry { EntityId = 205, Tier = XePowerPriorityTier.Low }
            };

            string json = XeWirelessPowerGridService.SerializeEntries(entries);
            var parsed = XeWirelessPowerGridService.DeserializeEntries(json);

            Assert.Equal(2, parsed.Count);
            Assert.Equal((ushort)101, parsed[0].EntityId);
            Assert.Equal(XePowerPriorityTier.Critical, parsed[0].Tier);
            Assert.Equal((ushort)205, parsed[1].EntityId);
            Assert.Equal(XePowerPriorityTier.Low, parsed[1].Tier);

            Assert.Empty(XeWirelessPowerGridService.DeserializeEntries(""));
            Assert.Empty(XeWirelessPowerGridService.DeserializeEntries("{not valid json"));
        }

        [Fact]
        public void SnapLocalPositionToGrid_SnapsCleanlyToFourPixelGrid()
        {
            Assert.Equal(new Vector2(100f, -48f), XeFixtureRelocatorService.SnapLocalPositionToGrid(new Vector2(101.4f, -49.2f), 4f));
            Assert.Equal(new Vector2(104f, -48f), XeFixtureRelocatorService.SnapLocalPositionToGrid(new Vector2(102.5f, -46.8f), 4f));
        }

        [Fact]
        public void AllocateTierVoltages_RespectsPowerGridProfilesWithoutFalseShedding()
        {
            // SilentRunning cuts Low (tier 2) intentionally -> if T0+T1 is met, IsShedding stays false
            var silent = XeWirelessPowerGridService.AllocateTierVoltages(
                availableWatts: 3500f, hubBaseVoltage: 1.0f,
                tier0Watts: 2000f, tier1Watts: 1500f, tier2Watts: 900f,
                profile: XePowerGridProfile.SilentRunning);
            Assert.Equal(1.0f, silent.V0, 2);
            Assert.Equal(1.0f, silent.V1, 2);
            Assert.Equal(0f, silent.V2, 2);
            Assert.False(silent.IsShedding);

            // EmergencyBattery cuts both Standard and Low, keeping only Critical
            var eco = XeWirelessPowerGridService.AllocateTierVoltages(
                availableWatts: 2000f, hubBaseVoltage: 1.0f,
                tier0Watts: 2000f, tier1Watts: 1500f, tier2Watts: 900f,
                profile: XePowerGridProfile.EmergencyBattery);
            Assert.Equal(1.0f, eco.V0, 2);
            Assert.Equal(0f, eco.V1, 2);
            Assert.Equal(0f, eco.V2, 2);
            Assert.False(eco.IsShedding);

            // Combat cuts Low and warns only if T0+T1 deficit occurs
            var combatDeficit = XeWirelessPowerGridService.AllocateTierVoltages(
                availableWatts: 2500f, hubBaseVoltage: 1.0f,
                tier0Watts: 2000f, tier1Watts: 1500f, tier2Watts: 500f,
                profile: XePowerGridProfile.Combat);
            Assert.Equal(1.0f, combatDeficit.V0, 2);
            Assert.Equal(0.333f, combatDeficit.V1, 2);
            Assert.Equal(0f, combatDeficit.V2, 2);
            Assert.True(combatDeficit.IsShedding);
        }

        [Fact]
        public void ResolveEffectiveTier_PromotesCombatPriorityOnlyInCombatProfile()
        {
            Assert.Equal(XePowerPriorityTier.Critical, XeWirelessPowerGridService.ResolveEffectiveTier(
                XePowerPriorityTier.Standard, isCombatPriority: true, XePowerGridProfile.Combat));
            Assert.Equal(XePowerPriorityTier.Standard, XeWirelessPowerGridService.ResolveEffectiveTier(
                XePowerPriorityTier.Standard, isCombatPriority: false, XePowerGridProfile.Combat));
            Assert.Equal(XePowerPriorityTier.Standard, XeWirelessPowerGridService.ResolveEffectiveTier(
                XePowerPriorityTier.Standard, isCombatPriority: true, XePowerGridProfile.Normal));
        }

        [Fact]
        public void UpdateEma_SeedsAndConvergesExponentially()
        {
            Assert.Equal(1200f, XeWirelessPowerGridService.UpdateEma(0f, 1200f, 0.5f, 5f, seeded: false), 2);
            Assert.Equal(1200f, XeWirelessPowerGridService.UpdateEma(1200f, 2000f, 0f, 5f, seeded: true), 2);

            float fast = XeWirelessPowerGridService.UpdateEma(0f, 1000f, 5f, 5f, seeded: true);
            float slow = XeWirelessPowerGridService.UpdateEma(0f, 1000f, 5f, 30f, seeded: true);
            Assert.True(fast > slow);
            Assert.InRange(fast, 620f, 645f); // 1 - e^-1 ≈ 63.2%
            Assert.InRange(slow, 145f, 165f); // 1 - e^(-1/6) ≈ 15.35%
        }

        [Fact]
        public void ComputeBidirectionalDispatch_RespectsCustomReserveAndChargeCap()
        {
            // Grid surplus 3000W, charge rate capped at 40% of 4500W = 1800W
            var chg = XeEnergyPoolService.ComputeBidirectionalDispatch(
                gridPowerWatts: 6000f, gridLoadWatts: 3000f,
                storedWMin: 5000f, capacityWMin: 10000f,
                maxChargeWatts: 4500f * 0.40f, maxDischargeWatts: 4500f,
                mode: XePowerHubMode.PeakShave, reserveRatio: 0.35f);
            Assert.Equal(1800f, chg.ChargeWatts, 1);
            Assert.Equal(0f, chg.DischargeWatts, 1);

            // Deficit at 30% stored with 35% reserve in PeakShave -> blocks discharge
            var blocked = XeEnergyPoolService.ComputeBidirectionalDispatch(
                gridPowerWatts: 1000f, gridLoadWatts: 3000f,
                storedWMin: 3000f, capacityWMin: 10000f,
                maxChargeWatts: 1800f, maxDischargeWatts: 4500f,
                mode: XePowerHubMode.PeakShave, reserveRatio: 0.35f);
            Assert.Equal(0f, blocked.DischargeWatts, 1);

            // FullEmergency ignores reserve floor and supplies full deficit up to maxDischargeWatts
            var emergency = XeEnergyPoolService.ComputeBidirectionalDispatch(
                gridPowerWatts: 1000f, gridLoadWatts: 3000f,
                storedWMin: 3000f, capacityWMin: 10000f,
                maxChargeWatts: 1800f, maxDischargeWatts: 4500f,
                mode: XePowerHubMode.FullEmergency, reserveRatio: 0.35f);
            Assert.Equal(2000f, emergency.DischargeWatts, 1);
        }

        [Fact]
        public void PowerTrendHistory_CircularBufferPreservesOrderAndCapsAtMaxSamples()
        {
            XePowerTrendHistory.Reset();
            var list = new System.Collections.Generic.List<XePowerTrendSample>();

            try
            {
                for (int i = 0; i < 110; i++)
                {
                    XePowerTrendHistory.RecordSample(77, new XePowerTrendSample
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

                int count = XePowerTrendHistory.CopySamples(77, list);
                Assert.Equal(XePowerTrendHistory.MaxSamples, count);
                Assert.Equal(90, list.Count);
                Assert.Equal(200f, list[0].StoredWMin, 1);   // Oldest retained is sample #20 (20 * 10 = 200)
                Assert.Equal(1090f, list[^1].StoredWMin, 1); // Newest is sample #109

                Assert.True(XePowerTrendHistory.TryGetLatest(77, out var latest));
                Assert.Equal(1090f, latest.StoredWMin, 1);
                Assert.Equal(2509f, latest.ReactorOutputWatts, 1);
            }
            finally
            {
                XePowerTrendHistory.Reset();
            }
        }

        [Fact]
        public void AllocateTierVoltages_ControllerCapacityShedsWhenLoadExceedsMkLimit()
        {
            // Mk.I controller capacity 3000W vs 4500W demand (2000W Critical + 1500W Standard + 1000W Low)
            // -> Critical holds 1.00V, Standard brownouts to 1000/1500 = 0.667V, Low sheds to 0V
            var mk1 = XeWirelessPowerGridService.AllocateTierVoltages(
                availableWatts: 3000f, hubBaseVoltage: 1.0f,
                tier0Watts: 2000f, tier1Watts: 1500f, tier2Watts: 1000f);
            Assert.Equal(1.0f, mk1.V0, 2);
            Assert.Equal(0.667f, mk1.V1, 2);
            Assert.Equal(0f, mk1.V2, 2);
            Assert.True(mk1.IsShedding);

            // Upgrading to Mk.II controller capacity 8000W meets all 4500W cleanly with no shedding
            var mk2 = XeWirelessPowerGridService.AllocateTierVoltages(
                availableWatts: 8000f, hubBaseVoltage: 1.0f,
                tier0Watts: 2000f, tier1Watts: 1500f, tier2Watts: 1000f);
            Assert.Equal(1.0f, mk2.V0, 2);
            Assert.Equal(1.0f, mk2.V1, 2);
            Assert.Equal(1.0f, mk2.V2, 2);
            Assert.False(mk2.IsShedding);
        }

        [Fact]
        public void RelocatorGeometry_InsetAndWorldRectOverlap_EnforceYUpBounds()
        {
            // Barotrauma WorldRect: X=left, Y=top, Bottom=Y-Height
            var wall = new Rectangle(0, 100, 100, 20); // X:[0..100], Y:[80..100]
            var touchingCabinet = new Rectangle(0, 180, 60, 80); // X:[0..60], Y:[100..180] (shares Y=100 edge)
            Assert.False(XeFixtureRelocatorService.WorldRectsOverlap(wall, touchingCabinet));

            var insetWall = XeFixtureRelocatorService.ComputeInsetRect(wall, 2);
            Assert.Equal(new Rectangle(2, 98, 96, 16), insetWall);

            var insetCabinet = XeFixtureRelocatorService.ComputeInsetRect(touchingCabinet, 6);
            Assert.Equal(new Rectangle(6, 174, 48, 68), insetCabinet);
            Assert.False(XeFixtureRelocatorService.WorldRectsOverlap(insetWall, insetCabinet));

            // Overlapping into wall body by 12px -> inset rects overlap
            var embeddedCabinet = new Rectangle(10, 170, 60, 82); // Y:[88..170]
            var insetEmbedded = XeFixtureRelocatorService.ComputeInsetRect(embeddedCabinet, 6); // Y:[94..164]
            Assert.True(XeFixtureRelocatorService.WorldRectsOverlap(insetWall, insetEmbedded));

            // Small item inset never collapses below 4px
            var tiny = XeFixtureRelocatorService.ComputeInsetRect(new Rectangle(10, 20, 8, 8), 6);
            Assert.Equal(4, tiny.Width);
            Assert.Equal(4, tiny.Height);
        }

        [Fact]
        public void PowerContainerEligibility_AllowsSupercapacitorsAndRejectsShipBatteries()
        {
            Assert.True(XeWirelessPowerGridService.IsSupercapacitorIdentity("supercapacitor", hasSupercapacitorTag: false));
            Assert.True(XeWirelessPowerGridService.IsSupercapacitorIdentity("custom_cap", hasSupercapacitorTag: true));
            Assert.False(XeWirelessPowerGridService.IsSupercapacitorIdentity("battery", hasSupercapacitorTag: false));
            Assert.False(XeWirelessPowerGridService.IsSupercapacitorIdentity("shuttlebattery", hasSupercapacitorTag: false));

            Assert.True(XeWirelessPowerGridService.IsEligiblePowerContainer(isSupercapacitor: true));
            Assert.False(XeWirelessPowerGridService.IsEligiblePowerContainer(isSupercapacitor: false));
        }

        [Fact]
        public void RemapSerializedBlobs_ShiftsIdsDropsZeroAndDeduplicates()
        {
            string wpJson = XeWirelessPowerGridService.SerializeEntries(new[]
            {
                new XeWirelessPowerEntry { EntityId = 10, Tier = XePowerPriorityTier.Critical },
                new XeWirelessPowerEntry { EntityId = 20, Tier = XePowerPriorityTier.Low },
                new XeWirelessPowerEntry { EntityId = 30, Tier = XePowerPriorityTier.Standard }
            });
            string remappedWpJson = XeWirelessPowerGridService.RemapSerializedEntries(wpJson, id => id switch
            {
                10 => 1010,
                20 => 0,    // dropped
                30 => 1010, // duplicate target -> deduplicated
                _ => 0
            });
            var wpResult = XeWirelessPowerGridService.DeserializeEntries(remappedWpJson);
            Assert.Single(wpResult);
            Assert.Equal((ushort)1010, wpResult[0].EntityId);
            Assert.Equal(XePowerPriorityTier.Critical, wpResult[0].Tier);

            string vdJson = XeVanillaDisplayCodec.SerializeList(new[]
            {
                new XeVanillaDisplayBinding { DisplayItemId = 55, TargetItemId = "oxygentank" },
                new XeVanillaDisplayBinding { DisplayItemId = 77, TargetItemId = "weldingfueltank" }
            });
            string remappedVdJson = XeVanillaDisplayCodec.RemapSerializedBindings(vdJson, id => id == 55 ? (ushort)2055 : (ushort)0);
            var vdResult = XeVanillaDisplayCodec.DeserializeList(remappedVdJson);
            Assert.Single(vdResult);
            Assert.Equal((ushort)2055, vdResult[0].DisplayItemId);
            Assert.Equal("oxygentank", vdResult[0].TargetItemId);
        }
    }
}
