using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Automation;
using XenoEnergistics.Core;
using XenoEnergistics.Display;
using XenoEnergistics.Network;
using XenoEnergistics.Storage;
using Microsoft.Xna.Framework;
using Xunit;

namespace XenoEnergistics.Tests.Automation
{
    public sealed class AutoRuleAndSupplyTests
    {
        [Fact]
        public void AutoRuleCodec_RoundTrip_PreservesValidRules_AndResistsMalformedEntries()
        {
            var rules = new List<XeAutoRule>
            {
                new XeAutoRule
                {
                    RuleId = 1,
                    Kind = XeAutoRuleKind.MaintainStock,
                    TargetIdentifier = new Identifier("weldingfueltank"),
                    RecipeHash = 123456u,
                    TargetCount = 8,
                    TriggerBelow = 4,
                    Enabled = true
                },
                new XeAutoRule
                {
                    RuleId = 2,
                    Kind = XeAutoRuleKind.AutoRefill,
                    TargetIdentifier = new Identifier("oxygentank"),
                    RecipeHash = 789u,
                    TargetCount = 0,
                    TriggerBelow = 0,
                    Enabled = true
                },
                new XeAutoRule
                {
                    RuleId = 3,
                    Kind = XeAutoRuleKind.AutoDeconstruct,
                    TargetIdentifier = new Identifier("scrap"),
                    RecipeHash = 0u,
                    TargetCount = 2,
                    TriggerBelow = 0,
                    Enabled = false
                }
            };

            string blob = XeAutoRuleCodec.Serialize(rules);
            var parsed = XeAutoRuleCodec.Deserialize("broken|row;1|99|bad|0|0|0|1;" + blob + ";1|0|dup|0|5|5|1");

            Assert.Equal(3, parsed.Count);
            Assert.Equal(1, parsed[0].RuleId);
            Assert.Equal(XeAutoRuleKind.MaintainStock, parsed[0].Kind);
            Assert.Equal(new Identifier("weldingfueltank"), parsed[0].TargetIdentifier);
            Assert.Equal(123456u, parsed[0].RecipeHash);
            Assert.Equal(8, parsed[0].TargetCount);
            Assert.Equal(4, parsed[0].TriggerBelow);
            Assert.True(parsed[0].Enabled);

            Assert.Equal(2, parsed[1].RuleId);
            Assert.Equal(XeAutoRuleKind.AutoRefill, parsed[1].Kind);
            Assert.Equal(0, parsed[1].TargetCount);

            Assert.Equal(3, parsed[2].RuleId);
            Assert.Equal(XeAutoRuleKind.AutoDeconstruct, parsed[2].Kind);
            Assert.Equal(2, parsed[2].TargetCount);
            Assert.False(parsed[2].Enabled);
        }

        [Fact]
        public void AutoRuleCodec_ConflictDetection_BlocksMaintainVsDeconstruct_AllowsMaintainVsRefill()
        {
            var existing = new List<XeAutoRule>
            {
                new XeAutoRule
                {
                    RuleId = 1,
                    Kind = XeAutoRuleKind.MaintainStock,
                    TargetIdentifier = new Identifier("oxygentank"),
                    TargetCount = 8,
                    TriggerBelow = 4,
                    Enabled = true
                }
            };

            var deconSame = new XeAutoRule
            {
                RuleId = 2,
                Kind = XeAutoRuleKind.AutoDeconstruct,
                TargetIdentifier = new Identifier("oxygentank"),
                TargetCount = 0,
                Enabled = true
            };
            Assert.True(XeAutoRuleCodec.HasConflict(existing, deconSame));

            var refillSame = new XeAutoRule
            {
                RuleId = 3,
                Kind = XeAutoRuleKind.AutoRefill,
                TargetIdentifier = new Identifier("oxygentank"),
                Enabled = true
            };
            Assert.False(XeAutoRuleCodec.HasConflict(existing, refillSame));
        }

        [Fact]
        public void AutoRuleCodec_HysteresisAndOrderCalculations_AreExact()
        {
            // Target 8, triggerBelow 4:
            Assert.Equal(0, XeAutoRuleCodec.ComputeMaintainStockOrderCount(currentUsable: 4, inFlightOutput: 0, targetCount: 8, triggerBelow: 4));
            Assert.Equal(0, XeAutoRuleCodec.ComputeMaintainStockOrderCount(currentUsable: 2, inFlightOutput: 2, targetCount: 8, triggerBelow: 4));
            Assert.Equal(5, XeAutoRuleCodec.ComputeMaintainStockOrderCount(currentUsable: 3, inFlightOutput: 0, targetCount: 8, triggerBelow: 4));

            // Refill & Deconstruct
            Assert.Equal(3, XeAutoRuleCodec.ComputeAutoRefillOrderCount(emptyCount: 5, inFlightRefill: 2));
            Assert.Equal(0, XeAutoRuleCodec.ComputeAutoRefillOrderCount(emptyCount: 2, inFlightRefill: 4));
            Assert.Equal(4, XeAutoRuleCodec.ComputeAutoDeconstructOrderCount(safeStock: 7, inFlightDeconstruct: 1, keepCount: 2));
        }

        [Fact]
        public void StorageBus_ParseStockQuota_ParsesDeduplicatesAndFiltersInvalid()
        {
            var parsed = XeTagFilter.ParseStockQuota("oxygentank:4; weldingfueltank = 2, badpair, steel:0, Copper:-3, oxygentank:6");
            Assert.Equal(2, parsed.Length);
            Assert.Equal(new Identifier("oxygentank"), parsed[0].Identifier);
            Assert.Equal(6, parsed[0].TargetCount);
            Assert.Equal(new Identifier("weldingfueltank"), parsed[1].Identifier);
            Assert.Equal(2, parsed[1].TargetCount);
        }

        [Fact]
        public void DisplayPanel_EvaluateStockSignal_AndConfigSerialization_WorkCorrectly()
        {
            Assert.Equal("1", XeDisplayPanelComponent.EvaluateStockSignal(3, 4, XeEmitterOutputMode.BelowThreshold));
            Assert.Equal("0", XeDisplayPanelComponent.EvaluateStockSignal(4, 4, XeEmitterOutputMode.BelowThreshold));

            Assert.Equal("0", XeDisplayPanelComponent.EvaluateStockSignal(3, 4, XeEmitterOutputMode.AboveOrEqual));
            Assert.Equal("1", XeDisplayPanelComponent.EvaluateStockSignal(4, 4, XeEmitterOutputMode.AboveOrEqual));

            Assert.Equal("17", XeDisplayPanelComponent.EvaluateStockSignal(17, 4, XeEmitterOutputMode.ExactCount));
            Assert.Equal("0", XeDisplayPanelComponent.EvaluateStockSignal(-5, 4, XeEmitterOutputMode.ExactCount));

            var cfg = new XeDisplayConfig
            {
                DisplayName = "Ammo Monitor",
                Widgets = new List<XeDisplayWidgetConfig>
                {
                    new()
                    {
                        Id = "sig1",
                        Type = XeDisplayWidgetType.ItemStock,
                        TargetItemId = "coilgunammobox",
                        Threshold = 3,
                        SignalOutputChannel = 2,
                        SignalOutputMode = XeEmitterOutputMode.BelowThreshold
                    },
                    new()
                    {
                        Id = "sigclamp",
                        Type = XeDisplayWidgetType.ProgressBar,
                        ProgressMode = XeProgressMode.ItemTarget,
                        TargetItemId = "fuelrod",
                        TargetCount = 6,
                        SignalOutputChannel = 99,
                        SignalOutputMode = XeEmitterOutputMode.ExactCount
                    }
                }
            };

            string json = XeDisplayConfigCodec.Serialize(cfg);
            var parsed = XeDisplayConfigCodec.Deserialize(json);
            Assert.Equal(2, parsed.Widgets.Count);
            Assert.Equal(2, parsed.Widgets[0].SignalOutputChannel);
            Assert.Equal(XeEmitterOutputMode.BelowThreshold, parsed.Widgets[0].SignalOutputMode);
            Assert.Equal(2, parsed.Widgets[1].SignalOutputChannel);
            Assert.Equal(XeEmitterOutputMode.ExactCount, parsed.Widgets[1].SignalOutputMode);
        }

        [Fact]
        public void CraftingPlanner_AlignCraftQuantity_SnapsToCycleMultiples()
        {
            Assert.Equal(2, XeCraftingPlanner.AlignCraftQuantity(1, outputAmount: 2));
            Assert.Equal(2, XeCraftingPlanner.AlignCraftQuantity(2, outputAmount: 2));
            Assert.Equal(4, XeCraftingPlanner.AlignCraftQuantity(3, outputAmount: 2));
            Assert.Equal(12, XeCraftingPlanner.AlignCraftQuantity(11, outputAmount: 6));
            Assert.Equal(9998, XeCraftingPlanner.AlignCraftQuantity(9999, outputAmount: 2));
        }

        [Fact]
        public void SearchMatcher_SupportsAndOrTagDescriptionAndIdPrefixes()
        {
            var tags = new[] { new Identifier("medical"), new Identifier("smallitem") };
            Assert.True(XeSearchMatcher.Matches("band #med", "Bandage", "bandage", "Stops bleeding", tags));
            Assert.False(XeSearchMatcher.Matches("band #weapon", "Bandage", "bandage", "Stops bleeding", tags));
            Assert.True(XeSearchMatcher.Matches("oxygen|$bleed", "Bandage", "bandage", "Stops bleeding", tags));
            Assert.True(XeSearchMatcher.Matches("*band $STOPS", "绷带", "bandage", "Stops bleeding", tags));
            Assert.False(XeSearchMatcher.Matches("*oxy", "绷带", "bandage", "Stops bleeding", tags));
        }

        [Fact]
        public void QuantityParser_EvaluatesMathEqualsAndAe2Stepping()
        {
            Assert.True(XeQuantityParser.TryEvaluate("4*6", out int val1, out bool eq1));
            Assert.Equal(24, val1);
            Assert.False(eq1);

            Assert.True(XeQuantityParser.TryEvaluate("=(2+3)*4", out int val2, out bool eq2));
            Assert.Equal(20, val2);
            Assert.True(eq2);

            Assert.False(XeQuantityParser.TryEvaluate("10/0", out _, out _));
            Assert.False(XeQuantityParser.TryEvaluate("=   ", out _, out _));

            // '=20' with current usable stock 7 -> needs 13; aligned to x6 recipe => 18
            Assert.Equal(18, XeQuantityParser.ResolveOrderQuantity(20, true, currentUsableStock: 7, stepUnit: 6, minQty: 6, maxQty: 9999));
            // '=10' already satisfied by usable stock 12 -> 0
            Assert.Equal(0, XeQuantityParser.ResolveOrderQuantity(10, true, currentUsableStock: 12, stepUnit: 1, minQty: 1, maxQty: 9999));

            // AE2 stepping: 1 + 10 => 10, 10 + 10 => 20, 6 + 10*6 => 60
            Assert.Equal(10, XeQuantityParser.ComputeStepAdd(1, 10, 1));
            Assert.Equal(20, XeQuantityParser.ComputeStepAdd(10, 10, 1));
            Assert.Equal(60, XeQuantityParser.ComputeStepAdd(6, 10, 6));
            Assert.Equal(2, XeQuantityParser.ComputeStepAdd(1, 1, 1));
        }

        [Fact]
        public void PowerHub_DrainAndReserveMath_ProtectsSupercapacitorReserve()
        {
            // 600W for 60s = 0.6 kW*min
            Assert.Equal(0.6f, XeControllerComponent.ComputeChargeDrainKwMin(600f, 60f), 4);

            // 15% reserve floor blocks drawing at <= 15%
            Assert.False(XeControllerComponent.CanDrawFromPowerContainer(currentCharge: 3.0f, capacity: 20f, reserveRatio: 0.15f));
            Assert.False(XeControllerComponent.CanDrawFromPowerContainer(currentCharge: 0f, capacity: 20f, reserveRatio: 0.15f));
            Assert.True(XeControllerComponent.CanDrawFromPowerContainer(currentCharge: 3.2f, capacity: 20f, reserveRatio: 0.15f));

            // Draining must clamp at exact reserve floor (20 * 0.15 = 3.0)
            Assert.Equal(3.0f, XeControllerComponent.ComputeRemainingAfterDrain(3.2f, 20f, 0.15f, 1.0f), 4);
            Assert.Equal(17.5f, XeControllerComponent.ComputeRemainingAfterDrain(18.0f, 20f, 0.15f, 0.5f), 4);
        }

        [Fact]
        public void GridBuilder_NormalModeAutoMachines_IncludesVanillaFabricatorAndDeconstructor()
        {
            var sub = new XenoEnergistics.Network.SubBoundaryInfo(1, CharacterTeamType.Team1, false);
            var nodes = new[]
            {
                new XenoEnergistics.Network.XeNodeInput
                {
                    EntityId = 10,
                    IsController = true,
                    ControllerMaxBandwidth = 16,
                    HasPower = true,
                    ConditionPercentage = 100f,
                    Submarine = sub
                },
                new XenoEnergistics.Network.XeNodeInput
                {
                    EntityId = 11,
                    IsPowerHub = true,
                    HasPower = true,
                    ConditionPercentage = 100f,
                    Submarine = sub
                }
            };
            var edges = new[] { new XenoEnergistics.Network.XeEdgeInput(10, 11) };

            var onlineResult = XenoEnergistics.Network.XeGridBuilder.Build(
                nodes,
                edges,
                static (_, a, b) => a?.SubId == b?.SubId,
                getNormalAutoFabricators: static _ => new ushort[] { 200 },
                getNormalAutoDeconstructors: static _ => new ushort[] { 201 });

            Assert.Single(onlineResult.Grids);
            Assert.Equal(XeNetworkStatus.Online, onlineResult.Grids[0].Status);
            Assert.Contains((ushort)11, onlineResult.Grids[0].OnlinePowerHubIds);
            Assert.Contains((ushort)200, onlineResult.Grids[0].OnlineFabricatorIds);
            Assert.Contains((ushort)201, onlineResult.Grids[0].OnlineDeconstructorIds);

            // Offline controller must NOT attach auto machines
            nodes[0] = new XenoEnergistics.Network.XeNodeInput
            {
                EntityId = 10,
                IsController = true,
                ControllerMaxBandwidth = 16,
                HasPower = false,
                ConditionPercentage = 100f,
                Submarine = sub
            };
            var offlineResult = XenoEnergistics.Network.XeGridBuilder.Build(
                nodes,
                edges,
                static (_, a, b) => a?.SubId == b?.SubId,
                getNormalAutoFabricators: static _ => new ushort[] { 200 },
                getNormalAutoDeconstructors: static _ => new ushort[] { 201 });
            Assert.Empty(offlineResult.Grids[0].OnlineFabricatorIds);
            Assert.Empty(offlineResult.Grids[0].OnlineDeconstructorIds);
        }

        [Fact]
        public void ComputeLocalPositionFromWorld_PreservesWorldPositionRelativeToSubmarine()
        {
            var subPos = new Vector2(12400f, -3850f);
            var worldPos = new Vector2(12650f, -3720f);

            var localPos = XeNetworkService.ComputeLocalPositionFromWorld(worldPos, subPos);

            Assert.Equal(new Vector2(250f, 130f), localPos);
            Assert.Equal(worldPos, subPos + localPos);
        }

        [Fact]
        public void GridBuilder_DirectHostLinks_AndNormalAutoContainers_FollowControllerPresence()
        {
            var sub = new SubBoundaryInfo(1, CharacterTeamType.Team1, false);
            var onlineNodes = new[]
            {
                new XeNodeInput
                {
                    EntityId = 10,
                    IsController = true,
                    ControllerMaxBandwidth = 16,
                    HasPower = true,
                    ConditionPercentage = 100f,
                    Submarine = sub
                },
                new XeNodeInput
                {
                    EntityId = 12,
                    IsTerminal = true,
                    HasPower = true,
                    ConditionPercentage = 100f,
                    Submarine = sub
                }
            };
            var edges = new[] { new XeEdgeInput(10, 12) };

            var journal = new DynamicLinkJournal();
            journal.TryAddLink(10, 300, out _);

            var withHostResult = XeGridBuilder.Build(
                onlineNodes,
                edges,
                static (_, a, b) => a?.SubId == b?.SubId,
                journal,
                debugUnconditional: false,
                getNormalAutoContainers: static _ => new ushort[] { 300, 301, 302 });

            Assert.Single(withHostResult.Grids);
            var grid = withHostResult.Grids[0];
            Assert.Equal(3, grid.LinkedCabinetCount);
            Assert.Equal(new ushort[] { 300, 301, 302 }, grid.LinkedContainerIds);

            var offlineNodes = new[]
            {
                new XeNodeInput
                {
                    EntityId = 10,
                    IsController = true,
                    ControllerMaxBandwidth = 16,
                    HasPower = false,
                    ConditionPercentage = 100f,
                    Submarine = sub
                },
                new XeNodeInput
                {
                    EntityId = 13,
                    IsTerminal = true,
                    HasPower = true,
                    ConditionPercentage = 100f,
                    Submarine = sub
                }
            };
            var offlineResult = XeGridBuilder.Build(
                offlineNodes,
                new[] { new XeEdgeInput(10, 13) },
                static (_, a, b) => a?.SubId == b?.SubId,
                journal,
                debugUnconditional: false,
                getNormalAutoContainers: static _ => new ushort[] { 301, 302 });

            Assert.Empty(offlineResult.Grids[0].LinkedContainerIds);
            Assert.Equal(0, offlineResult.Grids[0].LinkedCabinetCount);
        }

        [Fact]
        public void AssemblerCycle_ExplosiveIngredients_FullConsumptionRemovesWithoutSettingZeroCondition()
        {
            // Standard recipe ingredients (sodium, potassium, uex, c4block) default to UseCondition=true, MinCondition=1.0
            Assert.False(XeAutomationService.ShouldConsumePartialCondition(useCondition: true, minCondition: 1.0f, itemConditionPercentage: 100f));
            Assert.False(XeAutomationService.ShouldConsumePartialCondition(useCondition: true, minCondition: 0.5f, itemConditionPercentage: 50f));
            Assert.False(XeAutomationService.ShouldConsumePartialCondition(useCondition: false, minCondition: 0.5f, itemConditionPercentage: 100f));

            // Only true partial consumption (leaving > 0% remaining condition) subtracts condition instead of removing
            Assert.True(XeAutomationService.ShouldConsumePartialCondition(useCondition: true, minCondition: 0.5f, itemConditionPercentage: 100f));
            Assert.True(XeAutomationService.ShouldConsumePartialCondition(useCondition: true, minCondition: 0.25f, itemConditionPercentage: 60f));
        }
    }
}
