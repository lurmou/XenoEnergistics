using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using ELN.Automation;
using ELN.Core;
using ELN.Network;
using Microsoft.Xna.Framework;
using Xunit;

namespace ELN.Tests.Automation
{
    public sealed class AutoRuleAndSupplyTests
    {
        [Fact]
        public void AutoRuleCodec_RoundTrip_PreservesValidRules_AndResistsMalformedEntries()
        {
            var rules = new List<ElnAutoRule>
            {
                new ElnAutoRule
                {
                    RuleId = 1,
                    Kind = ElnAutoRuleKind.MaintainStock,
                    TargetIdentifier = new Identifier("weldingfueltank"),
                    RecipeHash = 123456u,
                    TargetCount = 8,
                    TriggerBelow = 4,
                    Enabled = true
                },
                new ElnAutoRule
                {
                    RuleId = 2,
                    Kind = ElnAutoRuleKind.AutoRefill,
                    TargetIdentifier = new Identifier("oxygentank"),
                    RecipeHash = 789u,
                    TargetCount = 0,
                    TriggerBelow = 0,
                    Enabled = true
                },
                new ElnAutoRule
                {
                    RuleId = 3,
                    Kind = ElnAutoRuleKind.AutoDeconstruct,
                    TargetIdentifier = new Identifier("scrap"),
                    RecipeHash = 0u,
                    TargetCount = 2,
                    TriggerBelow = 0,
                    Enabled = false
                }
            };

            string blob = ElnAutoRuleCodec.Serialize(rules);
            var parsed = ElnAutoRuleCodec.Deserialize("broken|row;1|99|bad|0|0|0|1;" + blob + ";1|0|dup|0|5|5|1");

            Assert.Equal(3, parsed.Count);
            Assert.Equal(1, parsed[0].RuleId);
            Assert.Equal(ElnAutoRuleKind.MaintainStock, parsed[0].Kind);
            Assert.Equal(new Identifier("weldingfueltank"), parsed[0].TargetIdentifier);
            Assert.Equal(123456u, parsed[0].RecipeHash);
            Assert.Equal(8, parsed[0].TargetCount);
            Assert.Equal(4, parsed[0].TriggerBelow);
            Assert.True(parsed[0].Enabled);

            Assert.Equal(2, parsed[1].RuleId);
            Assert.Equal(ElnAutoRuleKind.AutoRefill, parsed[1].Kind);
            Assert.Equal(0, parsed[1].TargetCount);

            Assert.Equal(3, parsed[2].RuleId);
            Assert.Equal(ElnAutoRuleKind.AutoDeconstruct, parsed[2].Kind);
            Assert.Equal(2, parsed[2].TargetCount);
            Assert.False(parsed[2].Enabled);
        }

        [Fact]
        public void AutoRuleCodec_ConflictDetection_BlocksMaintainVsDeconstruct_AllowsMaintainVsRefill()
        {
            var existing = new List<ElnAutoRule>
            {
                new ElnAutoRule
                {
                    RuleId = 1,
                    Kind = ElnAutoRuleKind.MaintainStock,
                    TargetIdentifier = new Identifier("oxygentank"),
                    TargetCount = 8,
                    TriggerBelow = 4,
                    Enabled = true
                }
            };

            var deconSame = new ElnAutoRule
            {
                RuleId = 2,
                Kind = ElnAutoRuleKind.AutoDeconstruct,
                TargetIdentifier = new Identifier("oxygentank"),
                TargetCount = 0,
                Enabled = true
            };
            Assert.True(ElnAutoRuleCodec.HasConflict(existing, deconSame));

            var refillSame = new ElnAutoRule
            {
                RuleId = 3,
                Kind = ElnAutoRuleKind.AutoRefill,
                TargetIdentifier = new Identifier("oxygentank"),
                Enabled = true
            };
            Assert.False(ElnAutoRuleCodec.HasConflict(existing, refillSame));
        }

        [Fact]
        public void AutoRuleCodec_HysteresisAndOrderCalculations_AreExact()
        {
            // Target 8, triggerBelow 4:
            Assert.Equal(0, ElnAutoRuleCodec.ComputeMaintainStockOrderCount(currentUsable: 4, inFlightOutput: 0, targetCount: 8, triggerBelow: 4));
            Assert.Equal(0, ElnAutoRuleCodec.ComputeMaintainStockOrderCount(currentUsable: 2, inFlightOutput: 2, targetCount: 8, triggerBelow: 4));
            Assert.Equal(5, ElnAutoRuleCodec.ComputeMaintainStockOrderCount(currentUsable: 3, inFlightOutput: 0, targetCount: 8, triggerBelow: 4));

            // Refill & Deconstruct
            Assert.Equal(3, ElnAutoRuleCodec.ComputeAutoRefillOrderCount(emptyCount: 5, inFlightRefill: 2));
            Assert.Equal(0, ElnAutoRuleCodec.ComputeAutoRefillOrderCount(emptyCount: 2, inFlightRefill: 4));
            Assert.Equal(4, ElnAutoRuleCodec.ComputeAutoDeconstructOrderCount(safeStock: 7, inFlightDeconstruct: 1, keepCount: 2));
        }

        [Fact]
        public void StorageBus_ParseStockQuota_ParsesDeduplicatesAndFiltersInvalid()
        {
            var parsed = ElnStorageBusComponent.ParseStockQuota("oxygentank:4; weldingfueltank = 2, badpair, steel:0, Copper:-3, oxygentank:6");
            Assert.Equal(2, parsed.Length);
            Assert.Equal(new Identifier("oxygentank"), parsed[0].Identifier);
            Assert.Equal(6, parsed[0].TargetCount);
            Assert.Equal(new Identifier("weldingfueltank"), parsed[1].Identifier);
            Assert.Equal(2, parsed[1].TargetCount);
        }

        [Fact]
        public void LevelEmitter_EvaluateSignal_HandlesAllThreeModes()
        {
            Assert.Equal("1", ElnLevelEmitterComponent.EvaluateSignal(3, 4, ElnEmitterOutputMode.BelowThreshold));
            Assert.Equal("0", ElnLevelEmitterComponent.EvaluateSignal(4, 4, ElnEmitterOutputMode.BelowThreshold));

            Assert.Equal("0", ElnLevelEmitterComponent.EvaluateSignal(3, 4, ElnEmitterOutputMode.AboveOrEqual));
            Assert.Equal("1", ElnLevelEmitterComponent.EvaluateSignal(4, 4, ElnEmitterOutputMode.AboveOrEqual));

            Assert.Equal("17", ElnLevelEmitterComponent.EvaluateSignal(17, 4, ElnEmitterOutputMode.ExactCount));
            Assert.Equal("0", ElnLevelEmitterComponent.EvaluateSignal(-5, 4, ElnEmitterOutputMode.ExactCount));
        }

        [Fact]
        public void CraftingPlanner_AlignCraftQuantity_SnapsToCycleMultiples()
        {
            Assert.Equal(2, ElnCraftingPlanner.AlignCraftQuantity(1, outputAmount: 2));
            Assert.Equal(2, ElnCraftingPlanner.AlignCraftQuantity(2, outputAmount: 2));
            Assert.Equal(4, ElnCraftingPlanner.AlignCraftQuantity(3, outputAmount: 2));
            Assert.Equal(12, ElnCraftingPlanner.AlignCraftQuantity(11, outputAmount: 6));
            Assert.Equal(9998, ElnCraftingPlanner.AlignCraftQuantity(9999, outputAmount: 2));
        }

        [Fact]
        public void SearchMatcher_SupportsAndOrTagDescriptionAndIdPrefixes()
        {
            var tags = new[] { new Identifier("medical"), new Identifier("smallitem") };
            Assert.True(ElnSearchMatcher.Matches("band #med", "Bandage", "bandage", "Stops bleeding", tags));
            Assert.False(ElnSearchMatcher.Matches("band #weapon", "Bandage", "bandage", "Stops bleeding", tags));
            Assert.True(ElnSearchMatcher.Matches("oxygen|$bleed", "Bandage", "bandage", "Stops bleeding", tags));
            Assert.True(ElnSearchMatcher.Matches("*band $STOPS", "绷带", "bandage", "Stops bleeding", tags));
            Assert.False(ElnSearchMatcher.Matches("*oxy", "绷带", "bandage", "Stops bleeding", tags));
        }

        [Fact]
        public void QuantityParser_EvaluatesMathEqualsAndAe2Stepping()
        {
            Assert.True(ElnQuantityParser.TryEvaluate("4*6", out int val1, out bool eq1));
            Assert.Equal(24, val1);
            Assert.False(eq1);

            Assert.True(ElnQuantityParser.TryEvaluate("=(2+3)*4", out int val2, out bool eq2));
            Assert.Equal(20, val2);
            Assert.True(eq2);

            Assert.False(ElnQuantityParser.TryEvaluate("10/0", out _, out _));
            Assert.False(ElnQuantityParser.TryEvaluate("=   ", out _, out _));

            // '=20' with current usable stock 7 -> needs 13; aligned to x6 recipe => 18
            Assert.Equal(18, ElnQuantityParser.ResolveOrderQuantity(20, true, currentUsableStock: 7, stepUnit: 6, minQty: 6, maxQty: 9999));
            // '=10' already satisfied by usable stock 12 -> 0
            Assert.Equal(0, ElnQuantityParser.ResolveOrderQuantity(10, true, currentUsableStock: 12, stepUnit: 1, minQty: 1, maxQty: 9999));

            // AE2 stepping: 1 + 10 => 10, 10 + 10 => 20, 6 + 10*6 => 60
            Assert.Equal(10, ElnQuantityParser.ComputeStepAdd(1, 10, 1));
            Assert.Equal(20, ElnQuantityParser.ComputeStepAdd(10, 10, 1));
            Assert.Equal(60, ElnQuantityParser.ComputeStepAdd(6, 10, 6));
            Assert.Equal(2, ElnQuantityParser.ComputeStepAdd(1, 1, 1));
        }

        [Fact]
        public void PowerHub_DrainAndReserveMath_ProtectsSupercapacitorReserve()
        {
            // 600W for 60s = 0.6 kW*min
            Assert.Equal(0.6f, ElnPowerHubComponent.ComputeChargeDrainKwMin(600f, 60f), 4);

            // 15% reserve floor blocks drawing at <= 15%
            Assert.False(ElnPowerHubComponent.CanDrawFromPowerContainer(currentCharge: 3.0f, capacity: 20f, reserveRatio: 0.15f));
            Assert.False(ElnPowerHubComponent.CanDrawFromPowerContainer(currentCharge: 0f, capacity: 20f, reserveRatio: 0.15f));
            Assert.True(ElnPowerHubComponent.CanDrawFromPowerContainer(currentCharge: 3.2f, capacity: 20f, reserveRatio: 0.15f));

            // Draining must clamp at exact reserve floor (20 * 0.15 = 3.0)
            Assert.Equal(3.0f, ElnPowerHubComponent.ComputeRemainingAfterDrain(3.2f, 20f, 0.15f, 1.0f), 4);
            Assert.Equal(17.5f, ElnPowerHubComponent.ComputeRemainingAfterDrain(18.0f, 20f, 0.15f, 0.5f), 4);
        }

        [Fact]
        public void GridBuilder_NormalModeAutoMachines_IncludesVanillaFabricatorAndDeconstructor()
        {
            var sub = new ELN.Network.SubBoundaryInfo(1, CharacterTeamType.Team1, false);
            var nodes = new[]
            {
                new ELN.Network.ElnNodeInput
                {
                    EntityId = 10,
                    IsController = true,
                    ControllerMaxBandwidth = 16,
                    HasPower = true,
                    ConditionPercentage = 100f,
                    Submarine = sub
                },
                new ELN.Network.ElnNodeInput
                {
                    EntityId = 11,
                    IsPowerHub = true,
                    HasPower = true,
                    ConditionPercentage = 100f,
                    Submarine = sub
                }
            };
            var edges = new[] { new ELN.Network.ElnEdgeInput(10, 11) };

            var onlineResult = ELN.Network.ElnGridBuilder.Build(
                nodes,
                edges,
                static (_, a, b) => a?.SubId == b?.SubId,
                getNormalAutoFabricators: static _ => new ushort[] { 200 },
                getNormalAutoDeconstructors: static _ => new ushort[] { 201 });

            Assert.Single(onlineResult.Grids);
            Assert.Equal(ElnNetworkStatus.Online, onlineResult.Grids[0].Status);
            Assert.Contains((ushort)11, onlineResult.Grids[0].OnlinePowerHubIds);
            Assert.Contains((ushort)200, onlineResult.Grids[0].OnlineFabricatorIds);
            Assert.Contains((ushort)201, onlineResult.Grids[0].OnlineDeconstructorIds);

            // Offline controller must NOT attach auto machines
            nodes[0] = new ELN.Network.ElnNodeInput
            {
                EntityId = 10,
                IsController = true,
                ControllerMaxBandwidth = 16,
                HasPower = false,
                ConditionPercentage = 100f,
                Submarine = sub
            };
            var offlineResult = ELN.Network.ElnGridBuilder.Build(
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

            var localPos = ElnNetworkService.ComputeLocalPositionFromWorld(worldPos, subPos);

            Assert.Equal(new Vector2(250f, 130f), localPos);
            Assert.Equal(worldPos, subPos + localPos);
        }

        [Fact]
        public void GridBuilder_NormalAutoContainers_MountsWhenBusOnline_AndSkipsWhenNoBus()
        {
            var sub = new SubBoundaryInfo(1, CharacterTeamType.Team1, false);
            var nodesWithBus = new[]
            {
                new ElnNodeInput
                {
                    EntityId = 10,
                    IsController = true,
                    ControllerMaxBandwidth = 16,
                    HasPower = true,
                    ConditionPercentage = 100f,
                    Submarine = sub
                },
                new ElnNodeInput
                {
                    EntityId = 12,
                    IsStorageBus = true,
                    HasPower = true,
                    ConditionPercentage = 100f,
                    Submarine = sub
                }
            };
            var edges = new[] { new ElnEdgeInput(10, 12) };

            var journal = new DynamicLinkJournal();
            journal.TryAddLink(12, 300, out _);

            var withBusResult = ElnGridBuilder.Build(
                nodesWithBus,
                edges,
                static (_, a, b) => a?.SubId == b?.SubId,
                journal,
                debugUnconditional: false,
                getNormalAutoContainers: static _ => new ushort[] { 300, 301, 302 });

            Assert.Single(withBusResult.Grids);
            var grid = withBusResult.Grids[0];
            Assert.Equal(3, grid.LinkedCabinetCount);
            Assert.Equal(new ushort[] { 300, 301, 302 }, grid.LinkedContainerIds);

            var nodesWithoutBus = new[]
            {
                nodesWithBus[0],
                new ElnNodeInput
                {
                    EntityId = 13,
                    IsTerminal = true,
                    HasPower = true,
                    ConditionPercentage = 100f,
                    Submarine = sub
                }
            };
            var noBusResult = ElnGridBuilder.Build(
                nodesWithoutBus,
                new[] { new ElnEdgeInput(10, 13) },
                static (_, a, b) => a?.SubId == b?.SubId,
                journal,
                debugUnconditional: false,
                getNormalAutoContainers: static _ => new ushort[] { 301, 302 });

            Assert.Empty(noBusResult.Grids[0].LinkedContainerIds);
            Assert.Equal(0, noBusResult.Grids[0].LinkedCabinetCount);
        }
    }
}
