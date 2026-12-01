using Barotrauma;
using Barotrauma.Items.Components;
using ELN.Core;
using ELN.Power;
using Xunit;

namespace ELN.Tests.Power
{
    public sealed class EnergyPoolAndStageCTests
    {
        [Fact]
        public void ComputeBidirectionalDispatch_RespectsDeadbandAndModes()
        {
            // Inside deadband (0.98 <= power/load <= 1.05): neither charge nor discharge
            var deadUpper = ElnEnergyPoolService.ComputeBidirectionalDispatch(
                gridPowerWatts: 1040f, gridLoadWatts: 1000f, storedWMin: 500f, capacityWMin: 2500f,
                maxChargeWatts: 1500f, maxDischargeWatts: 1500f, ElnPowerHubMode.PeakShave);
            Assert.Equal(0f, deadUpper.ChargeWatts);
            Assert.Equal(0f, deadUpper.DischargeWatts);

            var deadLower = ElnEnergyPoolService.ComputeBidirectionalDispatch(
                gridPowerWatts: 990f, gridLoadWatts: 1000f, storedWMin: 500f, capacityWMin: 2500f,
                maxChargeWatts: 1500f, maxDischargeWatts: 1500f, ElnPowerHubMode.PeakShave);
            Assert.Equal(0f, deadLower.ChargeWatts);
            Assert.Equal(0f, deadLower.DischargeWatts);

            // Clear surplus (> 1.05x load): absorbs surplus up to maxChargeWatts
            var surplus = ElnEnergyPoolService.ComputeBidirectionalDispatch(
                gridPowerWatts: 2200f, gridLoadWatts: 1000f, storedWMin: 500f, capacityWMin: 2500f,
                maxChargeWatts: 1500f, maxDischargeWatts: 1500f, ElnPowerHubMode.ElnOnly);
            Assert.Equal(1200f, surplus.ChargeWatts);
            Assert.Equal(0f, surplus.DischargeWatts);

            // Clear deficit (< 0.98x load): ElnOnly never discharges to grid
            var elnOnlyDeficit = ElnEnergyPoolService.ComputeBidirectionalDispatch(
                gridPowerWatts: 500f, gridLoadWatts: 1000f, storedWMin: 2000f, capacityWMin: 2500f,
                maxChargeWatts: 1500f, maxDischargeWatts: 1500f, ElnPowerHubMode.ElnOnly);
            Assert.Equal(0f, elnOnlyDeficit.ChargeWatts);
            Assert.Equal(0f, elnOnlyDeficit.DischargeWatts);

            // PeakShave respects 15% ELN reserve floor (15% of 2500 = 375 W·min)
            var peakAboveReserve = ElnEnergyPoolService.ComputeBidirectionalDispatch(
                gridPowerWatts: 600f, gridLoadWatts: 1000f, storedWMin: 500f, capacityWMin: 2500f,
                maxChargeWatts: 1500f, maxDischargeWatts: 1500f, ElnPowerHubMode.PeakShave);
            Assert.Equal(400f, peakAboveReserve.DischargeWatts);

            var peakAtReserve = ElnEnergyPoolService.ComputeBidirectionalDispatch(
                gridPowerWatts: 600f, gridLoadWatts: 1000f, storedWMin: 375f, capacityWMin: 2500f,
                maxChargeWatts: 1500f, maxDischargeWatts: 1500f, ElnPowerHubMode.PeakShave);
            Assert.Equal(0f, peakAtReserve.DischargeWatts);

            // FullEmergency discharges down to 0%
            var fullEmergency = ElnEnergyPoolService.ComputeBidirectionalDispatch(
                gridPowerWatts: 600f, gridLoadWatts: 1000f, storedWMin: 200f, capacityWMin: 2500f,
                maxChargeWatts: 1500f, maxDischargeWatts: 1500f, ElnPowerHubMode.FullEmergency);
            Assert.Equal(400f, fullEmergency.DischargeWatts);
        }

        [Fact]
        public void ComputeEtaAndFormatLabel_ComputesFillAndDrainTimes()
        {
            float fillEta = ElnEnergyPoolService.ComputeEtaSeconds(storedWMin: 500f, capacityWMin: 2500f, netFlowWatts: 1000f);
            Assert.Equal(120f, fillEta, 1);
            Assert.Equal("+2m00s", ElnEnergyPoolService.FormatEtaLabel(fillEta));

            float drainEta = ElnEnergyPoolService.ComputeEtaSeconds(storedWMin: 500f, capacityWMin: 2500f, netFlowWatts: -1000f);
            Assert.Equal(-30f, drainEta, 1);
            Assert.Equal("-30s", ElnEnergyPoolService.FormatEtaLabel(drainEta));

            Assert.Equal("--", ElnEnergyPoolService.FormatEtaLabel(0f));
        }

        [Fact]
        public void StorageBusMatchesExpression_EvaluatesBooleanAndLegacyLists()
        {
            var medTags = new[] { new Identifier("smallitem"), new Identifier("medical"), new Identifier("poison") };
            var bandageTags = new[] { new Identifier("smallitem"), new Identifier("medical") };

            // Boolean AND + NOT + parentheses
            const string expr = "(smallitem & medical) & !poison";
            Assert.True(ElnStorageBusComponent.MatchesExpression(expr, "antibleeding1", "Medical", bandageTags));
            Assert.False(ElnStorageBusComponent.MatchesExpression(expr, "morbusine", "Medical", medTags));

            // OR with comma & pipe backward compatibility
            const string legacyList = "uraniumrod, thoriumrod | fuelrod";
            Assert.True(ElnStorageBusComponent.MatchesExpression(legacyList, "thoriumrod", "Fuel", null));
            Assert.False(ElnStorageBusComponent.MatchesExpression(legacyList, "batterycell", "Electrical", null));

            // Deny negations / Allow+Deny combined
            Assert.False(ElnStorageBusComponent.MatchesExpressions("morbusine", "Medical", medTags, "medical", "poison"));
            Assert.True(ElnStorageBusComponent.MatchesExpressions("antibleeding1", "Medical", bandageTags, "medical", "poison"));
        }

        [Fact]
        public void PinyinInitialsAndStepMultiply_WorkDeterministically()
        {
            Assert.True(ElnPinyinHelper.MatchesInitials("ELN 异星电池", "yxdc"));
            Assert.True(ElnPinyinHelper.MatchesInitials("铀燃料棒", "yrlb"));
            Assert.True(ElnSearchMatcher.Matches("yxdc", "ELN 异星电池", "eln_energy_cell_1"));
            Assert.False(ElnPinyinHelper.MatchesInitials("急救绷带", "rlb"));

            Assert.Equal(16, ElnGridLayoutMath.ComputeStepMultiply(8, multiply: true, 1, 999));
            Assert.Equal(999, ElnGridLayoutMath.ComputeStepMultiply(600, multiply: true, 1, 999));
            Assert.Equal(4, ElnGridLayoutMath.ComputeStepMultiply(8, multiply: false, 1, 999));
            Assert.Equal(1, ElnGridLayoutMath.ComputeStepMultiply(1, multiply: false, 1, 999));
        }
    }
}
