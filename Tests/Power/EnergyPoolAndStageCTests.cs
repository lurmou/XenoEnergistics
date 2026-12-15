using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using XenoEnergistics.Power;
using XenoEnergistics.Storage;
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
            Assert.True(XeTagFilter.MatchesExpression(expr, "antibleeding1", "Medical", bandageTags));
            Assert.False(XeTagFilter.MatchesExpression(expr, "morbusine", "Medical", medTags));

            // OR with comma & pipe backward compatibility
            const string legacyList = "uraniumrod, thoriumrod | fuelrod";
            Assert.True(XeTagFilter.MatchesExpression(legacyList, "thoriumrod", "Fuel", null));
            Assert.False(XeTagFilter.MatchesExpression(legacyList, "batterycell", "Electrical", null));

            // Deny negations / Allow+Deny combined
            Assert.False(XeTagFilter.MatchesExpressions("morbusine", "Medical", medTags, "medical", "poison"));
            Assert.True(XeTagFilter.MatchesExpressions("antibleeding1", "Medical", bandageTags, "medical", "poison"));
        }

        [Fact]
        public void PinyinInitialsAndStepMultiply_WorkDeterministically()
        {
            Assert.True(XePinyinHelper.MatchesInitials("XE 异星电池", "yxdc"));
            Assert.True(XePinyinHelper.MatchesInitials("铀燃料棒", "yrlb"));
            Assert.True(XeSearchMatcher.Matches("yxdc", "XE 异星电池", "xe_energy_cell_1"));
            Assert.False(XePinyinHelper.MatchesInitials("急救绷带", "rlb"));

            // PinIn / JEI full pinyin, partial syllable prefix, mixed Hanzi+pinyin, Level-2 & polyphones
            Assert.True(XePinyinHelper.Matches("烟斗", "yandou"));
            Assert.True(XePinyinHelper.Matches("烟斗", "yd"));
            Assert.True(XePinyinHelper.Matches("烟斗", "yand"));
            Assert.True(XePinyinHelper.Matches("烟斗", "ydou"));
            Assert.True(XePinyinHelper.Matches("烟斗", "烟d"));
            Assert.True(XeSearchMatcher.Matches("yandou", "烟斗", "pipe"));
            Assert.True(XeSearchMatcher.Matches("diancidanyaoxiang", "电磁弹药箱", "coilgunammobox"));
            Assert.True(XeSearchMatcher.Matches("diancidyx", "电磁弹药箱", "coilgunammobox"));
            Assert.True(XeSearchMatcher.Matches("电磁dyx", "电磁弹药箱", "coilgunammobox"));
            Assert.True(XeSearchMatcher.Matches("dan", "电磁弹药箱", "coilgunammobox"));
            Assert.True(XeSearchMatcher.Matches("tan", "弹簧", "spring"));
            Assert.True(XeSearchMatcher.Matches("you", "铀燃料棒", "uraniumrod"));
            Assert.True(XeSearchMatcher.Matches("li", "锂矿石", "lithium"));
            Assert.True(XeSearchMatcher.Matches("ouheqi", "XE 无线供能耦合器", "xe_coupler"));
            Assert.False(XePinyinHelper.Matches("烟斗", "nd"));
            Assert.False(XeSearchMatcher.Matches("nd", "烟斗", "pipe"));

            Assert.Equal(16, XeGridLayoutMath.ComputeStepMultiply(8, multiply: true, 1, 999));
            Assert.Equal(999, XeGridLayoutMath.ComputeStepMultiply(600, multiply: true, 1, 999));
            Assert.Equal(4, XeGridLayoutMath.ComputeStepMultiply(8, multiply: false, 1, 999));
            Assert.Equal(1, XeGridLayoutMath.ComputeStepMultiply(1, multiply: false, 1, 999));
        }

        [Fact]
        public void DecomposeEta_FormatsAndSplitsDurationCorrectly()
        {
            Assert.False(XeEnergyPoolService.DecomposeEta(0f, out _, out _, out _));
            Assert.False(XeEnergyPoolService.DecomposeEta(0.3f, out _, out _, out _));

            Assert.True(XeEnergyPoolService.DecomposeEta(125f, out bool chg1, out int m1, out int s1));
            Assert.True(chg1);
            Assert.Equal(2, m1);
            Assert.Equal(5, s1);

            Assert.True(XeEnergyPoolService.DecomposeEta(-1894f, out bool chg2, out int m2, out int s2));
            Assert.False(chg2);
            Assert.Equal(31, m2);
            Assert.Equal(34, s2);
        }

        [Fact]
        public void EmergencyFloorAndShipWirelessGate_EnforceHubModeAndReserveRatio()
        {
            const float cap = 2500f;
            const float reserve = 0.20f; // 500 W*min floor

            // XeOnly never allows ship wireless draw regardless of stored charge, and floor is full cap
            Assert.False(XeEnergyPoolService.CanSupplyShipWirelessFromPool(2500f, cap, XePowerHubMode.XeOnly, reserve));
            Assert.Equal(cap, XeEnergyPoolService.ComputeAllowedEmergencyFloorWMin(cap, XePowerHubMode.XeOnly, reserve, forShipWireless: true), 1);

            // PeakShave allows ship wireless only strictly above reserve floor
            Assert.True(XeEnergyPoolService.CanSupplyShipWirelessFromPool(600f, cap, XePowerHubMode.PeakShave, reserve));
            Assert.False(XeEnergyPoolService.CanSupplyShipWirelessFromPool(500f, cap, XePowerHubMode.PeakShave, reserve));
            Assert.False(XeEnergyPoolService.CanSupplyShipWirelessFromPool(450f, cap, XePowerHubMode.PeakShave, reserve));
            Assert.Equal(500f, XeEnergyPoolService.ComputeAllowedEmergencyFloorWMin(cap, XePowerHubMode.PeakShave, reserve, forShipWireless: true), 1);

            // FullEmergency allows ship wireless down to 0%
            Assert.True(XeEnergyPoolService.CanSupplyShipWirelessFromPool(10f, cap, XePowerHubMode.FullEmergency, reserve));
            Assert.Equal(0f, XeEnergyPoolService.ComputeAllowedEmergencyFloorWMin(cap, XePowerHubMode.FullEmergency, reserve, forShipWireless: true), 1);

            // XE-own survival draw always goes down to 0% even in XeOnly or PeakShave
            Assert.Equal(0f, XeEnergyPoolService.ComputeAllowedEmergencyFloorWMin(cap, XePowerHubMode.XeOnly, reserve, forShipWireless: false), 1);
            Assert.Equal(0f, XeEnergyPoolService.ComputeAllowedEmergencyFloorWMin(cap, XePowerHubMode.PeakShave, reserve, forShipWireless: false), 1);
        }

        [Fact]
        public void ComputeBrownoutAssistAndEtaNoiseCutoff_BehaveAsExpected()
        {
            // No assist needed at or above 0.85V
            Assert.Equal(0f, XeControllerComponent.ComputeBrownoutAssistWatts(1650f, 0.85f, 6000f), 1);
            Assert.Equal(0f, XeControllerComponent.ComputeBrownoutAssistWatts(1650f, 1.00f, 6000f), 1);

            // Deficit at 0.56V: 1650 * (1 - 0.56) = 726W
            Assert.Equal(726f, XeControllerComponent.ComputeBrownoutAssistWatts(1650f, 0.56f, 6000f), 1);

            // Capped by maxTransferWatts
            Assert.Equal(500f, XeControllerComponent.ComputeBrownoutAssistWatts(1650f, 0.56f, 500f), 1);

            // Small < 15W EMA tails return 0 ETA instead of bogus 599m59s
            Assert.Equal(0f, XeEnergyPoolService.ComputeEtaSeconds(storedWMin: 10162f, capacityWMin: 12500f, netFlowWatts: -10f), 1);
            Assert.Equal(0f, XeEnergyPoolService.ComputeEtaSeconds(storedWMin: 10162f, capacityWMin: 12500f, netFlowWatts: 14f), 1);
        }

        [Fact]
        public void ComputeAdaptiveChargeWatts_HandlesOutpostSteadyHoldAndSag()
        {
            const float cap = 2500f;
            const float maxChg = 1500f;

            // Steady docked outpost (1.00V, Power == Load): smoothly ramps up charge from 0
            float ramped = XeEnergyPoolService.ComputeAdaptiveChargeWatts(
                currentChargeWatts: 0f, gridVoltage: 1.00f,
                rawPowerWatts: 1000f, rawLoadWatts: 1000f,
                storedWMin: 500f, capacityWMin: cap, maxChargeWatts: maxChg, isDischarging: false);
            Assert.True(ramped > 0f && ramped <= maxChg);

            // Hold deadband (0.94V <= V < 0.99V): maintains steady charge without oscillation
            float held = XeEnergyPoolService.ComputeAdaptiveChargeWatts(
                currentChargeWatts: 820f, gridVoltage: 0.96f,
                rawPowerWatts: 1800f, rawLoadWatts: 1800f,
                storedWMin: 500f, capacityWMin: cap, maxChargeWatts: maxChg, isDischarging: false);
            Assert.Equal(820f, held, 1);

            // Mild sag (0.88V <= V < 0.94V): steps down smoothly
            float backedOff = XeEnergyPoolService.ComputeAdaptiveChargeWatts(
                currentChargeWatts: 820f, gridVoltage: 0.90f,
                rawPowerWatts: 1620f, rawLoadWatts: 1800f,
                storedWMin: 500f, capacityWMin: cap, maxChargeWatts: maxChg, isDischarging: false);
            Assert.True(backedOff >= 0f && backedOff < 820f);

            // Severe sag (< 0.88V): aborts immediately to 0W so discharge can take over
            float aborted = XeEnergyPoolService.ComputeAdaptiveChargeWatts(
                currentChargeWatts: 820f, gridVoltage: 0.85f,
                rawPowerWatts: 1500f, rawLoadWatts: 1800f,
                storedWMin: 500f, capacityWMin: cap, maxChargeWatts: maxChg, isDischarging: false);
            Assert.Equal(0f, aborted, 1);

            // Discharging or full -> always 0W
            Assert.Equal(0f, XeEnergyPoolService.ComputeAdaptiveChargeWatts(500f, 1.0f, 2000f, 1000f, 500f, cap, maxChg, isDischarging: true), 1);
            Assert.Equal(0f, XeEnergyPoolService.ComputeAdaptiveChargeWatts(500f, 1.0f, 2000f, 1000f, cap, cap, maxChg, isDischarging: false), 1);
        }

        [Fact]
        public void ControllerEffectiveTierSpecs_ScalesBandwidthAndWirelessCapByCoreChip()
        {
            var t1 = Barotrauma.Items.Components.XeControllerComponent.ComputeEffectiveTierSpecs(1, 16, 3000f);
            Assert.Equal(16, t1.MaxBandwidth);
            Assert.Equal(3000f, t1.MaxWirelessWatts);

            var t2 = Barotrauma.Items.Components.XeControllerComponent.ComputeEffectiveTierSpecs(2, 16, 3000f);
            Assert.Equal(32, t2.MaxBandwidth);
            Assert.Equal(8000f, t2.MaxWirelessWatts);

            var t3 = Barotrauma.Items.Components.XeControllerComponent.ComputeEffectiveTierSpecs(3, 16, 3000f);
            Assert.Equal(64, t3.MaxBandwidth);
            Assert.Equal(18000f, t3.MaxWirelessWatts);
        }
    }
}
