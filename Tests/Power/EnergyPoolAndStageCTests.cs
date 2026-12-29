using System;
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
            // Inside deadband (0.98 <= power/load <= 1.10): neither charge nor discharge
            var deadUpper = XeEnergyPoolService.ComputeBidirectionalDispatch(
                gridPowerWatts: 1080f, gridLoadWatts: 1000f, storedWMin: 500f, capacityWMin: 2500f,
                maxChargeWatts: 1200f, maxDischargeWatts: 1500f, XePowerHubMode.PeakShave);
            Assert.Equal(0f, deadUpper.ChargeWatts);
            Assert.Equal(0f, deadUpper.DischargeWatts);

            var deadLower = XeEnergyPoolService.ComputeBidirectionalDispatch(
                gridPowerWatts: 930f, gridLoadWatts: 1000f, storedWMin: 500f, capacityWMin: 2500f,
                maxChargeWatts: 1500f, maxDischargeWatts: 1500f, XePowerHubMode.PeakShave);
            Assert.Equal(0f, deadLower.ChargeWatts);
            Assert.Equal(0f, deadLower.DischargeWatts);

            // Clear surplus (> 1.10x load): absorbs surplus up to maxChargeWatts
            var surplus = XeEnergyPoolService.ComputeBidirectionalDispatch(
                gridPowerWatts: 2200f, gridLoadWatts: 1000f, storedWMin: 500f, capacityWMin: 2500f,
                maxChargeWatts: 1500f, maxDischargeWatts: 1500f, XePowerHubMode.XeOnly);
            Assert.Equal(1200f, surplus.ChargeWatts);
            Assert.Equal(0f, surplus.DischargeWatts);

            // Clear deficit (< 0.92x load): XeOnly never discharges to grid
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

            // Small < FlowIdleDeadbandWatts (10W) tails return 0 ETA instead of bogus 599m59s
            Assert.Equal(0f, XeEnergyPoolService.ComputeEtaSeconds(storedWMin: 10162f, capacityWMin: 12500f, netFlowWatts: -9f), 1);
            Assert.Equal(0f, XeEnergyPoolService.ComputeEtaSeconds(storedWMin: 10162f, capacityWMin: 12500f, netFlowWatts: 9f), 1);
        }

        [Fact]
        public void ComputeSmoothChargeWatts_RespectsUpstreamGateDeadbandTaperAndNoCliffDrop()
        {
            const float cap = 10000f;
            const float maxChg = 1200f;
            const float dt = 1f / 60f;

            // 1) Steady healthy reactor grid (1.00V): ramps up gently at <= 160 W/s (~2.67 W/tick)
            float ramped = XeEnergyPoolService.ComputeSmoothChargeWatts(
                currentChargeWatts: 0f, gridVoltage: 1.00f,
                rawPowerWatts: 1000f, rawLoadWatts: 1000f,
                upstreamGeneratorWatts: 1000f, vanillaBatteryOutputWatts: 0f,
                storedWMin: 5000f, capacityWMin: cap, maxChargeWatts: maxChg,
                isDischarging: false, dischargeCooldownSeconds: 0f, tickSeconds: dt);
            Assert.InRange(ramped, 2.0f, 3.5f);

            // 2) Hold deadband (0.92V <= V < 0.97V): holds exact reactor headroom with zero oscillation
            float held = XeEnergyPoolService.ComputeSmoothChargeWatts(
                currentChargeWatts: 820f, gridVoltage: 0.95f,
                rawPowerWatts: 1800f, rawLoadWatts: 1895f,
                upstreamGeneratorWatts: 1800f, vanillaBatteryOutputWatts: 0f,
                storedWMin: 5000f, capacityWMin: cap, maxChargeWatts: maxChg,
                isDischarging: false, dischargeCooldownSeconds: 0f, tickSeconds: dt);
            Assert.Equal(820f, held, 1);

            // 3) Severe sag (0.85V < 0.92V): NEVER cliff-drops to 0W! Smoothly ramps down at <= 420 W/s (~7 W/tick)
            float backedOff = XeEnergyPoolService.ComputeSmoothChargeWatts(
                currentChargeWatts: 820f, gridVoltage: 0.85f,
                rawPowerWatts: 1500f, rawLoadWatts: 1800f,
                upstreamGeneratorWatts: 1500f, vanillaBatteryOutputWatts: 0f,
                storedWMin: 5000f, capacityWMin: cap, maxChargeWatts: maxChg,
                isDischarging: false, dischargeCooldownSeconds: 0f, tickSeconds: dt);
            Assert.InRange(backedOff, 812f, 819f);

            // 4) Reactor OFF + Vanilla Battery supplying 1.00V -> strictly ramps down to 0W (never steals vanilla battery!)
            float noSteal = XeEnergyPoolService.ComputeSmoothChargeWatts(
                currentChargeWatts: 0f, gridVoltage: 1.00f,
                rawPowerWatts: 1500f, rawLoadWatts: 1500f,
                upstreamGeneratorWatts: 0f, vanillaBatteryOutputWatts: 1500f,
                storedWMin: 5000f, capacityWMin: cap, maxChargeWatts: maxChg,
                isDischarging: false, dischargeCooldownSeconds: 0f, tickSeconds: dt);
            Assert.Equal(0f, noSteal, 2);

            // 5) Reactor ON but Vanilla Battery helping cover deficit -> blocks charging
            float noStealHybrid = XeEnergyPoolService.ComputeSmoothChargeWatts(
                currentChargeWatts: 0f, gridVoltage: 1.00f,
                rawPowerWatts: 2000f, rawLoadWatts: 2000f,
                upstreamGeneratorWatts: 1200f, vanillaBatteryOutputWatts: 800f,
                storedWMin: 5000f, capacityWMin: cap, maxChargeWatts: maxChg,
                isDischarging: false, dischargeCooldownSeconds: 0f, tickSeconds: dt);
            Assert.Equal(0f, noStealHybrid, 2);

            // 6) End-of-charge finite-time linear taper: at 99.5% (50 W*min remaining vs 80 W*min taper window) cap is 750W
            float tapered = XeEnergyPoolService.ComputeSmoothChargeWatts(
                currentChargeWatts: 730f, gridVoltage: 1.00f,
                rawPowerWatts: 2000f, rawLoadWatts: 1500f,
                upstreamGeneratorWatts: 2000f, vanillaBatteryOutputWatts: 0f,
                storedWMin: 9950f, capacityWMin: cap, maxChargeWatts: maxChg,
                isDischarging: false, dischargeCooldownSeconds: 0f, tickSeconds: dt);
            Assert.InRange(tapered, 730f, 755f);

            // 7) Dead grid (V < 0.50V) -> safe immediate 0W
            Assert.Equal(0f, XeEnergyPoolService.ComputeSmoothChargeWatts(
                800f, 0.2f, 0f, 1000f, 0f, 0f, 5000f, cap, maxChg, false), 1);

            // 8) Discharge cooldown prevents immediate charge flip-flop
            Assert.Equal(0f, XeEnergyPoolService.ComputeSmoothChargeWatts(
                0f, 1.0f, 2000f, 1000f, 2000f, 0f, 5000f, cap, maxChg, isDischarging: false, dischargeCooldownSeconds: 1.0f), 1);
        }

        [Fact]
        public void GridPowerAnalyzer_AttributesRelayFlowsCorrectly()
        {
            // Humpback-style vanilla battery behind a RelayComponent switch
            XeGridPowerAnalyzer.AttributeRelayFlow(
                relayOutputWatts: 1500f,
                upstreamGenWatts: 0f, upstreamBatteryWatts: 1500f, upstreamXeWatts: 0f,
                upstreamHasReactorStatic: false, upstreamHasBatteryStatic: true, upstreamHasXeStatic: false,
                out float g1, out float b1, out float x1);
            Assert.Equal(0f, g1, 1);
            Assert.Equal(1500f, b1, 1);
            Assert.Equal(0f, x1, 1);

            // Frame-0 fallback before upstream battery grid resolves: still classified as battery!
            XeGridPowerAnalyzer.AttributeRelayFlow(
                relayOutputWatts: 1000f,
                upstreamGenWatts: 0f, upstreamBatteryWatts: 0f, upstreamXeWatts: 0f,
                upstreamHasReactorStatic: false, upstreamHasBatteryStatic: true, upstreamHasXeStatic: false,
                out float g0, out float b0, out float x0);
            Assert.Equal(0f, g0, 1);
            Assert.Equal(1000f, b0, 1);
            Assert.Equal(0f, x0, 1);

            // Docked Outpost Reactor behind DockingPort Relay
            XeGridPowerAnalyzer.AttributeRelayFlow(
                relayOutputWatts: 1800f,
                upstreamGenWatts: 1800f, upstreamBatteryWatts: 0f, upstreamXeWatts: 0f,
                upstreamHasReactorStatic: true, upstreamHasBatteryStatic: false, upstreamHasXeStatic: false,
                out float g2, out float b2, out float x2);
            Assert.Equal(1800f, g2, 1);
            Assert.Equal(0f, b2, 1);
            Assert.Equal(0f, x2, 1);
        }

        [Fact]
        public void ClosedLoopReactorInertiaSimulation_ZeroOverloadsZeroSawtoothZeroBatteryTheft()
        {
            // Simulates a realistic Barotrauma 4000W AutoTemp Reactor (mechanical turbine slew ~450 W/s,
            // Junction Box OverloadVoltage = 2.0V) across 4 critical real-play phases at 60Hz:
            //  1) Cold wire-up of 600kJ cell (0% -> 100% full charge) over 600s (36,000 ticks)
            //  2) Sudden 2000W Engine surge & 1-frame cutoff
            //  3) Reactor shutdown with 2000W Vanilla Battery array holding 1.00V
            //  4) Dual-wire (power_in + power_out) blackout & recovery
            const float dt = 1f / 60f;
            const float reactorMaxW = 4000f;
            const float reactorSlewUpWPerSec = 450f;
            const float reactorSlewDownWPerSec = 450f;
            const float cellCapWMin = 10000f;
            const float cellMaxChgW = 1200f;
            const float cellMaxDisW = 4500f;

            float reactorOutW = 400f;
            float baseShipLoadW = 400f;
            float desiredChgW = 0f;
            float storedWMin = 0f;
            float cooldown = 0f;
            float peakV = 0f;
            int overloadTicks = 0;

            // Phase 1: Cold wire-up from 0% all the way to 100% full charge (600 seconds)
            for (int tick = 0; tick < 600 * 60; tick++)
            {
                float totalLoadW = baseShipLoadW + 120f + desiredChgW;
                // Reactor AutoTemp chases totalLoadW with realistic mechanical inertia
                float targetOut = Math.Clamp(totalLoadW, 0f, reactorMaxW);
                float maxStep = (targetOut >= reactorOutW ? reactorSlewUpWPerSec : reactorSlewDownWPerSec) * dt;
                reactorOutW += Math.Clamp(targetOut - reactorOutW, -maxStep, maxStep);

                float v = reactorOutW / Math.Max(1f, totalLoadW);
                if (v > peakV) { peakV = v; }
                if (v > 2.0f) { overloadTicks++; }

                storedWMin = Math.Min(cellCapWMin, storedWMin + desiredChgW * Math.Clamp(v, 0.5f, 1.0f) * (dt / 60f));
                desiredChgW = XeEnergyPoolService.ComputeSmoothChargeWatts(
                    desiredChgW, v, reactorOutW, baseShipLoadW + 120f,
                    reactorOutW, vanillaBatteryOutputWatts: 0f,
                    storedWMin, cellCapWMin, cellMaxChgW,
                    isDischarging: false, dischargeCooldownSeconds: cooldown, tickSeconds: dt);
            }

            Assert.Equal(0, overloadTicks);
            Assert.True(peakV < 1.35f, $"Cold-charge-to-100% peak voltage was {peakV:0.00}V (expected < 1.35V)");
            Assert.True(storedWMin > cellCapWMin * 0.99f, $"Cell should reach >99% charge in 600s, got {storedWMin / cellCapWMin * 100f:0.1}%");
            Assert.True(desiredChgW < 25f, $"Charge should taper near 0W at full, got {desiredChgW:0.1}W");

            // Phase 2: 70% cell, 2000W Engine runs 5s then cuts to 0W in 1 frame; XE cushions surge without secondary bounce
            storedWMin = cellCapWMin * 0.70f;
            desiredChgW = 600f;
            float p2PeakAfterT0 = 0f;
            int p2ReboundOverloads = 0;
            for (int tick = 0; tick < 15 * 60; tick++)
            {
                float engineW = tick < 5 * 60 ? 2000f : 0f;
                float rawLoadW = baseShipLoadW + 120f + engineW;
                float totalLoadW = rawLoadW + desiredChgW;

                float targetOut = Math.Clamp(totalLoadW, 0f, reactorMaxW);
                float maxStep = (targetOut >= reactorOutW ? reactorSlewUpWPerSec : reactorSlewDownWPerSec) * dt;
                reactorOutW += Math.Clamp(targetOut - reactorOutW, -maxStep, maxStep);

                float v = reactorOutW / Math.Max(1f, totalLoadW);
                // After initial 4s settle past cutoff, XE ramp-down must NEVER create secondary overvoltage spikes
                if (tick > 9 * 60)
                {
                    if (v > p2PeakAfterT0) { p2PeakAfterT0 = v; }
                    if (v > 2.0f) { p2ReboundOverloads++; }
                }

                storedWMin = Math.Min(cellCapWMin, storedWMin + desiredChgW * Math.Clamp(v, 0.5f, 1.0f) * (dt / 60f));
                desiredChgW = XeEnergyPoolService.ComputeSmoothChargeWatts(
                    desiredChgW, v, reactorOutW, rawLoadW,
                    reactorOutW, vanillaBatteryOutputWatts: 0f,
                    storedWMin, cellCapWMin, cellMaxChgW,
                    isDischarging: false, dischargeCooldownSeconds: 0f, tickSeconds: dt);
            }
            Assert.Equal(0, p2ReboundOverloads);
            Assert.True(p2PeakAfterT0 < 1.30f, $"Post-surge rebound peak voltage {p2PeakAfterT0:0.00}V too high");

            // Phase 3: Reactor OFF (0W) + Vanilla Battery supplying 1.00V -> XE must smoothly hit 0W and NOT steal charge
            storedWMin = cellCapWMin * 0.70f;
            desiredChgW = 800f;
            for (int tick = 0; tick < 8 * 60; tick++)
            {
                float rawLoadW = baseShipLoadW + 120f;
                float totalLoadW = rawLoadW + desiredChgW;
                float vanillaBatOutW = Math.Min(2000f, totalLoadW);
                float v = vanillaBatOutW / Math.Max(1f, totalLoadW);

                desiredChgW = XeEnergyPoolService.ComputeSmoothChargeWatts(
                    desiredChgW, v, vanillaBatOutW, rawLoadW,
                    upstreamGeneratorWatts: 0f, vanillaBatteryOutputWatts: vanillaBatOutW,
                    storedWMin, cellCapWMin, cellMaxChgW,
                    isDischarging: false, dischargeCooldownSeconds: 0f, tickSeconds: dt);
            }
            Assert.Equal(0f, desiredChgW, 2);

            // Phase 4: Dual-wire blackout discharge (no self-charge oscillation) + Reactor restore
            float p4StartStored = storedWMin;
            float p4PeakV = 0f;
            int p4Overloads = 0;
            reactorOutW = 0f;
            for (int tick = 0; tick < 10 * 60; tick++)
            {
                bool reactorRestored = tick >= 4 * 60;
                float rawLoadW = baseShipLoadW + 120f;
                float totalLoadW = rawLoadW + desiredChgW;
                if (reactorRestored)
                {
                    float targetOut = Math.Clamp(totalLoadW, 0f, reactorMaxW);
                    reactorOutW += Math.Clamp(targetOut - reactorOutW, -reactorSlewDownWPerSec * dt, reactorSlewUpWPerSec * dt);
                }

                float xeDisW = (desiredChgW <= 0.5f && reactorOutW < totalLoadW * XeEnergyPoolService.DeficitDischargeRatio)
                    ? Math.Min(cellMaxDisW, totalLoadW - reactorOutW)
                    : 0f;
                float gridPowerW = reactorOutW + xeDisW;
                float v = gridPowerW / Math.Max(1f, totalLoadW);
                if (v > p4PeakV) { p4PeakV = v; }
                if (v > 2.0f) { p4Overloads++; }

                if (xeDisW > 0.5f)
                {
                    storedWMin = Math.Max(0f, storedWMin - xeDisW * (dt / 60f));
                    cooldown = XeEnergyPoolService.DischargeToChargeCooldownSeconds;
                }
                else if (cooldown > 0f)
                {
                    cooldown = Math.Max(0f, cooldown - dt);
                }

                desiredChgW = XeEnergyPoolService.ComputeSmoothChargeWatts(
                    desiredChgW, v, reactorOutW, rawLoadW,
                    reactorOutW, vanillaBatteryOutputWatts: 0f,
                    storedWMin, cellCapWMin, cellMaxChgW,
                    isDischarging: xeDisW > 0.5f, dischargeCooldownSeconds: cooldown, tickSeconds: dt);
            }
            Assert.Equal(0, p4Overloads);
            Assert.True(p4PeakV < 1.35f, $"Dual-wire recovery PeakV={p4PeakV:0.00}V");
            Assert.True(storedWMin < p4StartStored, "Energy matrix should have genuinely discharged during blackout");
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

        [Fact]
        public void SplitGridBridge_SimultaneousChargeAndDischarge_StrictlyConservesEnergyNoFlicker()
        {
            // Grid A (Reactor 1.00V) charges cell (<= 1200W) while isolated Grid B draws via power_out.
            // Must NOT cause 1.5s blackout flicker and must strictly conserve net energy (charge - discharge).
            const float dt = 1f / 60f;
            const float capWMin = 10000f; // 600 kJ
            const float maxChgW = 1200f;
            const float maxDisW = 4500f;
            float storedWMin = 5000f; // 50%
            float desiredChgW = 0f;

            // Stage 1 (90s): Grid B draws 800W (< 1200W charge) -> Grid B stays 1.00V every single tick, net pool rises
            float startStored = storedWMin;
            int gridBFlickers = 0;
            for (int tick = 0; tick < 90 * 60; tick++)
            {
                float dischargeW = storedWMin > capWMin * 0.15f + 0.01f ? Math.Min(maxDisW, 800f) : 0f;
                float gridBV = dischargeW / 800f;
                if (gridBV < 0.99f) { gridBFlickers++; }

                // Isolated grids => feedbackLoop=false => charge is NOT blocked by Grid B discharge!
                float netW = desiredChgW - dischargeW;
                storedWMin = Math.Clamp(storedWMin + netW * (dt / 60f), 0f, capWMin);

                desiredChgW = XeEnergyPoolService.ComputeSmoothChargeWatts(
                    desiredChgW,
                    gridVoltage: 1.00f,
                    rawPowerWatts: 2500f,
                    rawLoadWatts: 1000f,
                    upstreamGeneratorWatts: 2500f,
                    vanillaBatteryOutputWatts: 0f,
                    storedWMin,
                    capWMin,
                    maxChgW,
                    isDischarging: false, // isolated Grid B discharge is NOT a feedback loop
                    dischargeCooldownSeconds: 0f,
                    tickSeconds: dt);
            }
            Assert.Equal(0, gridBFlickers);
            Assert.True(storedWMin > startStored + 300f, $"Expected net positive energy gain (+400W), delta={storedWMin - startStored:+0.0} W*min");
            Assert.True(storedWMin < startStored + 650f, $"Energy conservation breached! delta={storedWMin - startStored:+0.0} W*min");

            // Stage 2 (60s): Grid B draws 2000W (> 1200W max charge) -> pool drains strictly at net -800W/min
            float s2Start = storedWMin;
            for (int tick = 0; tick < 60 * 60; tick++)
            {
                float dischargeW = Math.Min(maxDisW, 2000f);
                float netW = desiredChgW - dischargeW;
                storedWMin = Math.Clamp(storedWMin + netW * (dt / 60f), 0f, capWMin);

                desiredChgW = XeEnergyPoolService.ComputeSmoothChargeWatts(
                    desiredChgW, 1.00f, 2500f, 1000f, 2500f, 0f,
                    storedWMin, capWMin, maxChgW, isDischarging: false, dischargeCooldownSeconds: 0f, tickSeconds: dt);
            }
            // Exact net drain over 60s at (1200 - 2000) = -800 W*min
            Assert.InRange(s2Start - storedWMin, 780f, 820f);
        }

        [Fact]
        public void AdversarialChaosFuzz_10000Ticks_RandomVoltageSourceCapSwaps_ZeroNaNZeroSpike()
        {
            var rng = new Random(20261217);
            const float dt = 1f / 60f;
            float curChg = 0f;

            for (int i = 0; i < 10000; i++)
            {
                float v = (float)(rng.NextDouble() * 2.5);
                float cap = rng.Next(0, 12) == 0 ? 0f : 10000f; // includes hot-pulling all energy cells!
                float stored = cap > 0f ? (float)(rng.NextDouble() * cap) : 0f;
                float maxChg = rng.Next(0, 8) == 0 ? (rng.Next(0, 2) == 0 ? 0f : 120f) : 1200f; // includes sudden Pause Charge (0%) & cap drops!
                int srcMode = rng.Next(0, 4);
                float genW = srcMode is 0 or 2 ? 2000f : 0f;
                float batW = srcMode is 1 or 2 ? 1000f : 0f;
                float rawPower = genW + batW;
                float rawLoad = 800f + (float)(rng.NextDouble() * 1600f);
                bool isDis = rng.Next(0, 5) == 0;
                float cd = rng.Next(0, 5) == 0 ? 1.0f : 0f;

                float next = XeEnergyPoolService.ComputeSmoothChargeWatts(
                    curChg, v, rawPower, rawLoad, genW, batW,
                    stored, cap, maxChg, isDis, cd, dt);

                Assert.False(float.IsNaN(next) || float.IsInfinity(next), $"Invalid float at tick {i}: {next}");
                Assert.True(next >= 0f, $"Negative charge at tick {i}: {next}");
                if (cap > 0f)
                {
                    Assert.True(next <= Math.Max(curChg, maxChg) + 0.01f, $"Exceeded cap at tick {i}: {next} > {maxChg}");
                }
                else
                {
                    Assert.Equal(0f, next);
                }

                // Never ramp UP when vanilla battery is supplying or reactor is off or discharging
                if (batW > 10f || genW <= 10f || isDis || cd > 0.001f)
                {
                    Assert.True(next <= curChg + 0.001f, $"Ramped UP during blocked state at tick {i}: {curChg} -> {next}");
                }

                // On a live healthy/brownout grid with intact pool and headroom, never cliff-drop > MaxBrownoutRampDown
                if (cap > 0f && v >= 0.50f && rawPower >= 5f && (cap - stored) > 10f && curChg <= maxChg)
                {
                    float maxDrop = XeEnergyPoolService.MaxBrownoutRampDownWattsPerSec * dt + 6f;
                    Assert.True(curChg - next <= maxDrop, $"Cliff drop at tick {i}: {curChg:0.0} -> {next:0.0} (V={v:0.00})");
                }

                curChg = next;
            }
        }

        [Fact]
        public void ChargeRateLimitZero_SmoothlyRampsDownToZeroWithoutCliffDrop()
        {
            const float dt = 1f / 60f;
            const float capWMin = 10000f;
            float storedWMin = 5000f;
            float curChg = 1200f; // actively charging before player clicks "Pause Grid Charge" (0%)
            float maxStep = 0f;

            for (int tick = 0; tick < 6 * 60; tick++)
            {
                float next = XeEnergyPoolService.ComputeSmoothChargeWatts(
                    curChg,
                    gridVoltage: 1.00f,
                    rawPowerWatts: 3000f,
                    rawLoadWatts: 1500f,
                    upstreamGeneratorWatts: 3000f,
                    vanillaBatteryOutputWatts: 0f,
                    storedWMin,
                    capWMin,
                    maxChargeWatts: 0f, // ChargeRateLimitRatio == 0.0f
                    isDischarging: false,
                    dischargeCooldownSeconds: 0f,
                    tickSeconds: dt);

                float step = Math.Abs(curChg - next);
                if (step > maxStep) { maxStep = step; }
                Assert.True(next <= curChg + 0.001f, "Paused grid charge must never ramp UP");
                curChg = next;
            }

            Assert.Equal(0f, curChg);
            Assert.True(maxStep <= XeEnergyPoolService.MaxChargeRampDownWattsPerSec * dt + 0.5f,
                $"Pause charge cliff-dropped! maxStep={maxStep:0.0}W/tick");

            // Once paused at 0W, stays strictly 0W even under high surplus voltage
            float afterPause = XeEnergyPoolService.ComputeSmoothChargeWatts(
                0f, 1.35f, 4000f, 1000f, 4000f, 0f,
                storedWMin, capWMin, maxChargeWatts: 0f, isDischarging: false, dischargeCooldownSeconds: 0f, tickSeconds: dt);
            Assert.Equal(0f, afterPause);
        }

        [Fact]
        public void EffectiveDischargeMaxWatts_MatchesVanillaTenPercentLowChargeTaper()
        {
            const float capWMin = 10000f;
            const float maxTransferW = 3500f;

            // FullEmergency (floor=0): >=10% gives full output; <10% linearly scales like vanilla PowerContainer.cs:480-483
            Assert.Equal(3500f, XeEnergyPoolService.ComputeEffectiveDischargeMaxWatts(5000f, capWMin, 0.15f, maxTransferW, XePowerHubMode.FullEmergency), 1);
            Assert.Equal(3500f, XeEnergyPoolService.ComputeEffectiveDischargeMaxWatts(1000f, capWMin, 0.15f, maxTransferW, XePowerHubMode.FullEmergency), 1);
            Assert.InRange(XeEnergyPoolService.ComputeEffectiveDischargeMaxWatts(500f, capWMin, 0.15f, maxTransferW, XePowerHubMode.FullEmergency), 1700f, 1800f);
            Assert.InRange(XeEnergyPoolService.ComputeEffectiveDischargeMaxWatts(100f, capWMin, 0.15f, maxTransferW, XePowerHubMode.FullEmergency), 340f, 360f);
            Assert.Equal(0f, XeEnergyPoolService.ComputeEffectiveDischargeMaxWatts(0f, capWMin, 0.15f, maxTransferW, XePowerHubMode.FullEmergency));

            // PeakShave (ReserveRatio=0.15): strictly 0W at/below 15% floor, smooth linear taper approaching floor
            Assert.Equal(0f, XeEnergyPoolService.ComputeEffectiveDischargeMaxWatts(1500f, capWMin, 0.15f, maxTransferW, XePowerHubMode.PeakShave));
            Assert.Equal(0f, XeEnergyPoolService.ComputeEffectiveDischargeMaxWatts(1200f, capWMin, 0.15f, maxTransferW, XePowerHubMode.PeakShave));
            float halfTaperW = XeEnergyPoolService.ComputeEffectiveDischargeMaxWatts(1925f, capWMin, 0.15f, maxTransferW, XePowerHubMode.PeakShave); // 5% of usable 8500 W*min
            Assert.InRange(halfTaperW, 1700f, 1800f);
            Assert.Equal(3500f, XeEnergyPoolService.ComputeEffectiveDischargeMaxWatts(4000f, capWMin, 0.15f, maxTransferW, XePowerHubMode.PeakShave), 1);

            // XeOnly: strictly 0W grid discharge at all charge levels
            Assert.Equal(0f, XeEnergyPoolService.ComputeEffectiveDischargeMaxWatts(10000f, capWMin, 0.15f, maxTransferW, XePowerHubMode.XeOnly));
        }

        [Fact]
        public void NearFullCharge_FinishesCleanlyToZeroWithoutEternalTrickle()
        {
            // Mirrors user's dual-cell 750 kJ (12,500 W*min) / 1800 W maxCharge pool starting at 99.8%.
            const float dt = 1f / 60f;
            const float capWMin = 12500f;
            const float maxChgW = 1800f;
            float storedWMin = capWMin * 0.998f; // 25 W*min remaining
            float desiredChgW = 300f;

            int zeroTick = -1;
            for (int tick = 0; tick < 20 * 60; tick++)
            {
                storedWMin = Math.Min(capWMin, storedWMin + desiredChgW * (dt / 60f));
                desiredChgW = XeEnergyPoolService.ComputeSmoothChargeWatts(
                    desiredChgW, 1.00f, 3000f, 1500f, 3000f, 0f,
                    storedWMin, capWMin, maxChgW, isDischarging: false, dischargeCooldownSeconds: 0f, tickSeconds: dt);
                if (desiredChgW == 0f)
                {
                    zeroTick = tick;
                    break;
                }
            }

            Assert.True(zeroTick >= 0, "Near-full pool failed to reach exact 0W charge within 20s (lingering trickle regression)");
            Assert.True(capWMin - storedWMin <= XeEnergyPoolService.FullChargeSnapRemainingWMin + 0.01f);

            // Once settled near full, overvoltage surge must NOT revive a 2-3kW trickle
            float afterFull = XeEnergyPoolService.ComputeSmoothChargeWatts(
                0f, 1.45f, 3000f, 1500f, 3000f, 0f,
                storedWMin, capWMin, maxChgW, isDischarging: false, dischargeCooldownSeconds: 0f, tickSeconds: dt);
            Assert.Equal(0f, afterFull);
        }

        [Fact]
        public void PowerTelemetry_ReconcilesOtherWiredLoad_ReserveEta_AndDirectionFlip()
        {
            // 1000 kW un-enrolled direct wired load must close balance to 0 instead of phantom +1000 kW margin.
            var balanced = XePowerTelemetry.ComputeBalancePure(
                supplyWatts: 2393f, vanillaBatteryWatts: 0f, effectiveNetFlowWatts: 3f,
                wirelessDemandWatts: 1270f, ctrlW: 120f, driveW: 0f, machW: 0f, dispW: 0f, accessPanelW: 0f,
                isShorePower: true, otherWiredLoadW: 1000f);
            Assert.Equal(2393f, balanced.TotalDemandW, 1);
            Assert.Equal(0f, balanced.BalanceW, 1);
            Assert.Equal(1000f, balanced.OtherWiredLoadW, 1);

            // PeakShave ETA drains only down to ReserveRatio floor (15% of 10000 = 1500 W*min; avail = 500 W*min at 2000 W*min stored).
            float peakEta = XeEnergyPoolService.ComputeEtaSeconds(2000f, 10000f, -1000f, XePowerHubMode.PeakShave, 0.15f);
            Assert.Equal(-30f, peakEta, 1);
            float fullEta = XeEnergyPoolService.ComputeEtaSeconds(2000f, 10000f, -1000f, XePowerHubMode.FullEmergency, 0.15f);
            Assert.Equal(-120f, fullEta, 1);

            // Direction flip immediately overrides stale opposite-sign EMA so UI never shows discharge while charging.
            Assert.Equal(234f, XePowerTelemetry.ResolveFlowForEta(234f, -62f), 1);
            Assert.Equal(0f, XePowerTelemetry.ResolveFlowForEta(0f, -62f), 1);
            Assert.Equal(-62f, XePowerTelemetry.ResolveFlowForEta(-120f, -62f), 1);
        }
    }
}
