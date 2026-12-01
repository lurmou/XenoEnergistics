using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using XenoEnergistics.Power;
using Xunit;

namespace XenoEnergistics.Tests.Power
{
    public sealed class EnergyPoolAndStageCTests
    {
        [Fact]
        public void ComputeBidirectionalDispatch_RespectsDeadbandAndModes()
        {
            // Inside deadband (0.98 <= power/load <= 1.05): neither charge nor discharge
            var deadUpper = XeEnergyPoolService.ComputeBidirectionalDispatch(
                gridPowerWatts: 1040f, gridLoadWatts: 1000f, storedWMin: 500f, capacityWMin: 2500f,
                maxChargeWatts: 1500f, maxDischargeWatts: 1500f, XePowerHubMode.PeakShave);
            Assert.Equal(0f, deadUpper.ChargeWatts);
            Assert.Equal(0f, deadUpper.DischargeWatts);

            var deadLower = XeEnergyPoolService.ComputeBidirectionalDispatch(
                gridPowerWatts: 990f, gridLoadWatts: 1000f, storedWMin: 500f, capacityWMin: 2500f,
                maxChargeWatts: 1500f, maxDischargeWatts: 1500f, XePowerHubMode.PeakShave);
            Assert.Equal(0f, deadLower.ChargeWatts);
            Assert.Equal(0f, deadLower.DischargeWatts);

            // Clear surplus (> 1.05x load): absorbs surplus up to maxChargeWatts
            var surplus = XeEnergyPoolService.ComputeBidirectionalDispatch(
                gridPowerWatts: 2200f, gridLoadWatts: 1000f, storedWMin: 500f, capacityWMin: 2500f,
                maxChargeWatts: 1500f, maxDischargeWatts: 1500f, XePowerHubMode.XeOnly);
            Assert.Equal(1200f, surplus.ChargeWatts);
            Assert.Equal(0f, surplus.DischargeWatts);

            // Clear deficit (< 0.98x load): XeOnly never discharges to grid
            var xeOnlyDeficit = XeEnergyPoolService.ComputeBidirectionalDispatch(
                gridPowerWatts: 500f, gridLoadWatts: 1000f, storedWMin: 2000f, capacityWMin: 2500f,
                maxChargeWatts: 1500f, maxDischargeWatts: 1500f, XePowerHubMode.XeOnly);
            Assert.Equal(0f, xeOnlyDeficit.ChargeWatts);
            Assert.Equal(0f, xeOnlyDeficit.DischargeWatts);

            // PeakShave respects 15% XE reserve floor (15% of 2500 = 375 W·min)
            var peakAboveReserve = XeEnergyPoolService.ComputeBidirectionalDispatch(
                gridPowerWatts: 600f, gridLoadWatts: 1000f, storedWMin: 500f, capacityWMin: 2500f,
                maxChargeWatts: 1500f, maxDischargeWatts: 1500f, XePowerHubMode.PeakShave);
            Assert.Equal(400f, peakAboveReserve.DischargeWatts);

            var peakAtReserve = XeEnergyPoolService.ComputeBidirectionalDispatch(
                gridPowerWatts: 600f, gridLoadWatts: 1000f, storedWMin: 375f, capacityWMin: 2500f,
                maxChargeWatts: 1500f, maxDischargeWatts: 1500f, XePowerHubMode.PeakShave);
            Assert.Equal(0f, peakAtReserve.DischargeWatts);

            // FullEmergency discharges down to 0%
            var fullEmergency = XeEnergyPoolService.ComputeBidirectionalDispatch(
                gridPowerWatts: 600f, gridLoadWatts: 1000f, storedWMin: 200f, capacityWMin: 2500f,
                maxChargeWatts: 1500f, maxDischargeWatts: 1500f, XePowerHubMode.FullEmergency);
            Assert.Equal(400f, fullEmergency.DischargeWatts);
        }

        [Fact]
        public void ComputeEtaAndFormatLabel_ComputesFillAndDrainTimes()
        {
            float fillEta = XeEnergyPoolService.ComputeEtaSeconds(storedWMin: 500f, capacityWMin: 2500f, netFlowWatts: 1000f);
            Assert.Equal(120f, fillEta, 1);
            Assert.Equal("+2m00s", XeEnergyPoolService.FormatEtaLabel(fillEta));

            float drainEta = XeEnergyPoolService.ComputeEtaSeconds(storedWMin: 500f, capacityWMin: 2500f, netFlowWatts: -1000f);
            Assert.Equal(-30f, drainEta, 1);
            Assert.Equal("-30s", XeEnergyPoolService.FormatEtaLabel(drainEta));

            Assert.Equal("--", XeEnergyPoolService.FormatEtaLabel(0f));
        }

        [Fact]
        public void StorageBusMatchesExpression_EvaluatesBooleanAndLegacyLists()
        {
            var medTags = new[] { new Identifier("smallitem"), new Identifier("medical"), new Identifier("poison") };
            var bandageTags = new[] { new Identifier("smallitem"), new Identifier("medical") };

            // Boolean AND + NOT + parentheses
            const string expr = "(smallitem & medical) & !poison";
            Assert.True(XeStorageBusComponent.MatchesExpression(expr, "antibleeding1", "Medical", bandageTags));
            Assert.False(XeStorageBusComponent.MatchesExpression(expr, "morbusine", "Medical", medTags));

            // OR with comma & pipe backward compatibility
            const string legacyList = "uraniumrod, thoriumrod | fuelrod";
            Assert.True(XeStorageBusComponent.MatchesExpression(legacyList, "thoriumrod", "Fuel", null));
            Assert.False(XeStorageBusComponent.MatchesExpression(legacyList, "batterycell", "Electrical", null));

            // Deny negations / Allow+Deny combined
            Assert.False(XeStorageBusComponent.MatchesExpressions("morbusine", "Medical", medTags, "medical", "poison"));
            Assert.True(XeStorageBusComponent.MatchesExpressions("antibleeding1", "Medical", bandageTags, "medical", "poison"));
        }

        [Fact]
        public void PinyinInitialsAndStepMultiply_WorkDeterministically()
        {
            Assert.True(XePinyinHelper.MatchesInitials("XE 异星电池", "yxdc"));
            Assert.True(XePinyinHelper.MatchesInitials("铀燃料棒", "yrlb"));
            Assert.True(XeSearchMatcher.Matches("yxdc", "XE 异星电池", "xe_energy_cell_1"));
            Assert.False(XePinyinHelper.MatchesInitials("急救绷带", "rlb"));

            Assert.Equal(16, XeGridLayoutMath.ComputeStepMultiply(8, multiply: true, 1, 999));
            Assert.Equal(999, XeGridLayoutMath.ComputeStepMultiply(600, multiply: true, 1, 999));
            Assert.Equal(4, XeGridLayoutMath.ComputeStepMultiply(8, multiply: false, 1, 999));
            Assert.Equal(1, XeGridLayoutMath.ComputeStepMultiply(1, multiply: false, 1, 999));
        }
    }
}
