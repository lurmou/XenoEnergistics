using System;
using System.Collections.Generic;
using Barotrauma;
using ELN.Automation;
using Xunit;

namespace ELN.Tests.Automation
{
    public sealed class CraftingPlannerTests
    {
        private static readonly Identifier Fab = new("fabricator");
        private static readonly Identifier MedFab = new("medicalfabricator");
        private static readonly IReadOnlySet<Identifier> DefaultMachines = new HashSet<Identifier> { Fab };

        private static ElnRecipeSpec Recipe(
            uint hash,
            string target,
            int outAmount,
            string fab,
            params (string Id, int Amount)[] ingredients)
        {
            var list = new List<ElnRecipeIngredient>(ingredients.Length);
            foreach (var (id, amt) in ingredients)
            {
                var ident = new Identifier(id);
                list.Add(new ElnRecipeIngredient(ident, new[] { ident }, amt));
            }
            return new ElnRecipeSpec(hash, new Identifier(target), outAmount, 10f, null, new[] { new Identifier(fab) }, list);
        }

        [Fact]
        public void SingleStepCraft_UsesAvailableStock_Succeeds()
        {
            var rCopperCoil = Recipe(1, "coppercoil", 2, "fabricator", ("copper", 2), ("plastic", 1));
            var catalog = new Dictionary<Identifier, IReadOnlyList<ElnRecipeSpec>>
            {
                [rCopperCoil.TargetIdentifier] = new[] { rCopperCoil }
            };
            var stock = new Dictionary<Identifier, int>
            {
                [new Identifier("copper")] = 4,
                [new Identifier("plastic")] = 2
            };

            var plan = ElnCraftingPlanner.PlanCraft(rCopperCoil, desiredOutputCount: 3, catalog, stock, DefaultMachines);

            Assert.True(plan.CanCraft);
            Assert.Empty(plan.Missing);
            Assert.Single(plan.Steps);
            Assert.Equal(2, plan.Steps[0].CraftCycles);
            Assert.Equal(4, plan.Steps[0].TotalOutputAmount);
            Assert.Equal(4, plan.ConsumedStock[new Identifier("copper")]);
            Assert.Equal(2, plan.ConsumedStock[new Identifier("plastic")]);
        }

        [Fact]
        public void RecursiveThreeLevelTree_ConsumesIntermediateStockFirst_AndOrdersBottomUp()
        {
            var rCopper = Recipe(10, "fpga", 1, "fabricator", ("silicon", 2), ("tin", 1));
            var rWireCoil = Recipe(11, "wire", 2, "fabricator", ("copper", 1));
            var rRelay = Recipe(12, "relay", 1, "fabricator", ("fpga", 2), ("wire", 3));

            var catalog = new Dictionary<Identifier, IReadOnlyList<ElnRecipeSpec>>
            {
                [rCopper.TargetIdentifier] = new[] { rCopper },
                [rWireCoil.TargetIdentifier] = new[] { rWireCoil },
                [rRelay.TargetIdentifier] = new[] { rRelay }
            };

            // Already have 1 fpga and 1 wire in stock -> should only craft 1 more fpga and 1 batch of wire (producing 2)
            var stock = new Dictionary<Identifier, int>
            {
                [new Identifier("fpga")] = 1,
                [new Identifier("wire")] = 1,
                [new Identifier("silicon")] = 2,
                [new Identifier("tin")] = 1,
                [new Identifier("copper")] = 1
            };

            var plan = ElnCraftingPlanner.PlanCraft(rRelay, 1, catalog, stock, DefaultMachines);

            Assert.True(plan.CanCraft);
            Assert.Empty(plan.Missing);
            Assert.Equal(3, plan.Steps.Count);
            Assert.Equal(new Identifier("fpga"), plan.Steps[0].TargetIdentifier);
            Assert.Equal(1, plan.Steps[0].CraftCycles);
            Assert.Equal(new Identifier("wire"), plan.Steps[1].TargetIdentifier);
            Assert.Equal(1, plan.Steps[1].CraftCycles);
            Assert.Equal(new Identifier("relay"), plan.Steps[2].TargetIdentifier);
            Assert.Equal(1, plan.Steps[2].CraftCycles);
        }

        [Fact]
        public void SharedRawMaterial_AcrossBranches_IsNeverDoubleCounted()
        {
            var rPartA = Recipe(20, "part_a", 1, "fabricator", ("steel", 2));
            var rPartB = Recipe(21, "part_b", 1, "fabricator", ("steel", 2));
            var rFinal = Recipe(22, "device", 1, "fabricator", ("part_a", 1), ("part_b", 1));

            var catalog = new Dictionary<Identifier, IReadOnlyList<ElnRecipeSpec>>
            {
                [rPartA.TargetIdentifier] = new[] { rPartA },
                [rPartB.TargetIdentifier] = new[] { rPartB },
                [rFinal.TargetIdentifier] = new[] { rFinal }
            };

            // Only 3 steel in stock (needs 4 total!) -> must report missing 1 steel, not falsely claim CanCraft!
            var stock = new Dictionary<Identifier, int>
            {
                [new Identifier("steel")] = 3
            };

            var plan = ElnCraftingPlanner.PlanCraft(rFinal, 1, catalog, stock, DefaultMachines);

            Assert.False(plan.CanCraft);
            Assert.Single(plan.Missing);
            Assert.Equal(new Identifier("steel"), plan.Missing[0].Identifier);
            Assert.Equal(1, plan.Missing[0].MissingCount);
        }

        [Fact]
        public void IntermediateSurplus_ReusedAcrossSiblingBranches()
        {
            // One batch of "wire" outputs 4, but part_a needs 3 and part_b needs 1 => total 1 craft cycle of wire needed!
            var rWire = Recipe(30, "wire", 4, "fabricator", ("copper", 1));
            var rPartA = Recipe(31, "part_a", 1, "fabricator", ("wire", 3));
            var rPartB = Recipe(32, "part_b", 1, "fabricator", ("wire", 1));
            var rFinal = Recipe(33, "machine", 1, "fabricator", ("part_a", 1), ("part_b", 1));

            var catalog = new Dictionary<Identifier, IReadOnlyList<ElnRecipeSpec>>
            {
                [rWire.TargetIdentifier] = new[] { rWire },
                [rPartA.TargetIdentifier] = new[] { rPartA },
                [rPartB.TargetIdentifier] = new[] { rPartB },
                [rFinal.TargetIdentifier] = new[] { rFinal }
            };

            var stock = new Dictionary<Identifier, int>
            {
                [new Identifier("copper")] = 1
            };

            var plan = ElnCraftingPlanner.PlanCraft(rFinal, 1, catalog, stock, DefaultMachines);

            Assert.True(plan.CanCraft);
            int totalWireCycles = 0;
            foreach (var s in plan.Steps)
            {
                if (s.TargetIdentifier == new Identifier("wire"))
                {
                    totalWireCycles += s.CraftCycles;
                }
            }
            Assert.Equal(1, totalWireCycles);
        }

        [Fact]
        public void RecipeCycle_TerminatesSafely_AndReportsMissing()
        {
            var rA = Recipe(40, "item_a", 1, "fabricator", ("item_b", 1));
            var rB = Recipe(41, "item_b", 1, "fabricator", ("item_a", 1));

            var catalog = new Dictionary<Identifier, IReadOnlyList<ElnRecipeSpec>>
            {
                [rA.TargetIdentifier] = new[] { rA },
                [rB.TargetIdentifier] = new[] { rB }
            };

            var plan = ElnCraftingPlanner.PlanCraft(rA, 1, catalog, new Dictionary<Identifier, int>(), DefaultMachines);

            Assert.False(plan.CanCraft);
            Assert.Single(plan.Missing);
            Assert.Equal(new Identifier("item_a"), plan.Missing[0].Identifier);
        }

        [Fact]
        public void UnsupportedMachineType_RejectsPlan()
        {
            var rMed = Recipe(50, "antibleeding1", 1, "medicalfabricator", ("opium", 1));
            var catalog = new Dictionary<Identifier, IReadOnlyList<ElnRecipeSpec>>
            {
                [rMed.TargetIdentifier] = new[] { rMed }
            };
            var stock = new Dictionary<Identifier, int>
            {
                [new Identifier("opium")] = 5
            };

            // Grid only has "fabricator" assembler, NOT "medicalfabricator"
            var plan = ElnCraftingPlanner.PlanCraft(rMed, 1, catalog, stock, DefaultMachines);

            Assert.False(plan.CanCraft);

            // Once medicalfabricator comes online, plan succeeds
            var withMed = new HashSet<Identifier> { Fab, MedFab };
            var planOk = ElnCraftingPlanner.PlanCraft(rMed, 1, catalog, stock, withMed);
            Assert.True(planOk.CanCraft);
        }

        [Fact]
        public void SubRecipeLockedByCrew_RejectsRecursivePlan()
        {
            var rSub = new ElnRecipeSpec(
                60,
                new Identifier("secret_part"),
                1,
                10f,
                null,
                new[] { Fab },
                new[] { new ElnRecipeIngredient(new Identifier("steel"), new[] { new Identifier("steel") }, 1) },
                requiresRecipe: true);
            var rRoot = Recipe(61, "final_tool", 1, "fabricator", ("secret_part", 1));

            var catalog = new Dictionary<Identifier, IReadOnlyList<ElnRecipeSpec>>
            {
                [rSub.TargetIdentifier] = new[] { rSub },
                [rRoot.TargetIdentifier] = new[] { rRoot }
            };
            var stock = new Dictionary<Identifier, int>
            {
                [new Identifier("steel")] = 5
            };

            var lockedPlan = ElnCraftingPlanner.PlanCraft(
                rRoot,
                1,
                catalog,
                stock,
                DefaultMachines,
                isRecipeUnlocked: s => !s.RequiresRecipe);

            Assert.False(lockedPlan.CanCraft);
            Assert.Single(lockedPlan.Missing);
            Assert.Equal(new Identifier("secret_part"), lockedPlan.Missing[0].Identifier);

            var unlockedPlan = ElnCraftingPlanner.PlanCraft(
                rRoot,
                1,
                catalog,
                stock,
                DefaultMachines,
                isRecipeUnlocked: _ => true);

            Assert.True(unlockedPlan.CanCraft);
        }

        [Fact]
        public void AlternateSubRecipe_PicksCraftableVariantWhenFirstMissingMaterials()
        {
            var rAlt1 = Recipe(70, "titaniumaluminiumalloy", 1, "fabricator", ("titanium", 2), ("aluminium", 2));
            var rAlt2 = Recipe(71, "titaniumaluminiumalloy", 1, "fabricator", ("scrap", 4));
            var rRoot = Recipe(72, "hull_plate", 1, "fabricator", ("titaniumaluminiumalloy", 1));

            var catalog = new Dictionary<Identifier, IReadOnlyList<ElnRecipeSpec>>
            {
                [rAlt1.TargetIdentifier] = new[] { rAlt1, rAlt2 },
                [rRoot.TargetIdentifier] = new[] { rRoot }
            };
            var stock = new Dictionary<Identifier, int>
            {
                [new Identifier("scrap")] = 4
            };

            var plan = ElnCraftingPlanner.PlanCraft(rRoot, 1, catalog, stock, DefaultMachines);

            Assert.True(plan.CanCraft);
            Assert.Equal(2, plan.Steps.Count);
            Assert.Equal(rAlt2.RecipeHash, plan.Steps[0].RecipeHash);
        }

        [Fact]
        public void MinConditionIngredient_IgnoresDegradedStockWhenUsableStockProvided()
        {
            var rFilledTank = new ElnRecipeSpec(
                80,
                new Identifier("weldingtool"),
                1,
                10f,
                null,
                new[] { Fab },
                new[]
                {
                    new ElnRecipeIngredient(
                        new Identifier("weldingfueltank"),
                        new[] { new Identifier("weldingfueltank") },
                        1,
                        minCondition: 0.9f,
                        maxCondition: 1f,
                        useCondition: true)
                });

            var catalog = new Dictionary<Identifier, IReadOnlyList<ElnRecipeSpec>>
            {
                [rFilledTank.TargetIdentifier] = new[] { rFilledTank }
            };
            var totalStock = new Dictionary<Identifier, int>
            {
                [new Identifier("weldingfueltank")] = 3 // 3 empty tanks
            };
            var usableStock = new Dictionary<Identifier, int>(); // 0 full/usable tanks

            var plan = ElnCraftingPlanner.PlanCraft(
                rFilledTank,
                1,
                catalog,
                totalStock,
                DefaultMachines,
                usableOnlyStock: usableStock);

            Assert.False(plan.CanCraft);
            Assert.Single(plan.Missing);
            Assert.Equal(new Identifier("weldingfueltank"), plan.Missing[0].Identifier);
        }

        [Fact]
        public void CanAnyMissingIngredientBeSubCrafted_ReturnsFalseForRawOresOnly()
        {
            var rSub = Recipe(90, "coppercoil", 1, "fabricator", ("copper", 2));
            var rSimple = Recipe(91, "crowbar", 1, "fabricator", ("iron", 2));
            var rComplex = Recipe(92, "junctionbox", 1, "fabricator", ("coppercoil", 1), ("steel", 1));

            var catalog = new Dictionary<Identifier, IReadOnlyList<ElnRecipeSpec>>
            {
                [rSub.TargetIdentifier] = new[] { rSub },
                [rSimple.TargetIdentifier] = new[] { rSimple },
                [rComplex.TargetIdentifier] = new[] { rComplex }
            };

            var emptyStock = new Dictionary<Identifier, int>();
            Assert.False(ElnCraftingPlanner.CanAnyMissingIngredientBeSubCrafted(rSimple, catalog, emptyStock, DefaultMachines));
            Assert.False(ElnCraftingPlanner.CanAnyMissingIngredientBeSubCrafted(rComplex, catalog, emptyStock, DefaultMachines));

            var withSteelAndCopper = new Dictionary<Identifier, int>
            {
                [new Identifier("steel")] = 1,
                [new Identifier("copper")] = 2
            };
            Assert.True(ElnCraftingPlanner.CanAnyMissingIngredientBeSubCrafted(rComplex, catalog, withSteelAndCopper, DefaultMachines));
        }

        [Fact]
        public void RecycleRecipe_MaxCondition_RejectsFullTanks_AndDoesNotSubCraft()
        {
            var rNewTank = Recipe(100, "weldingfueltank", 1, "fabricator", ("aluminium", 2), ("ethanol", 1));
            var rRecycleTank = new ElnRecipeSpec(
                101,
                new Identifier("weldingfueltank"),
                1,
                5f,
                null,
                new[] { Fab },
                new[]
                {
                    new ElnRecipeIngredient(new Identifier("weldingfueltank"), new[] { new Identifier("weldingfueltank") }, 1, minCondition: 0f, maxCondition: 0.1f, useCondition: false),
                    new ElnRecipeIngredient(new Identifier("ethanol"), new[] { new Identifier("ethanol") }, 1)
                },
                displayName: "Recycle Welding Fuel Tank");

            var catalog = new Dictionary<Identifier, IReadOnlyList<ElnRecipeSpec>>
            {
                [rNewTank.TargetIdentifier] = new[] { rNewTank, rRecycleTank }
            };

            // 3 full tanks and ethanol, plus aluminium available — recycle recipe must NOT think full tanks qualify or try to craft a new tank to feed itself.
            var totalStock = new Dictionary<Identifier, int>
            {
                [new Identifier("weldingfueltank")] = 3,
                [new Identifier("ethanol")] = 2,
                [new Identifier("aluminium")] = 4
            };
            var usableStock = new Dictionary<Identifier, int>(totalStock);
            var emptyCondStock = new Dictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int>();

            Assert.Equal(0, ElnCraftingPlanner.ComputeDirectCraftableCycles(rRecycleTank, totalStock, usableStock, emptyCondStock));
            Assert.False(ElnCraftingPlanner.CanAnyMissingIngredientBeSubCrafted(rRecycleTank, catalog, totalStock, DefaultMachines, usableStock, emptyCondStock));

            var failPlan = ElnCraftingPlanner.PlanCraft(
                rRecycleTank,
                1,
                catalog,
                totalStock,
                DefaultMachines,
                usableOnlyStock: usableStock,
                conditionStock: emptyCondStock);
            Assert.False(failPlan.CanCraft);
            Assert.Single(failPlan.Missing);
            Assert.Equal(new Identifier("weldingfueltank"), failPlan.Missing[0].Identifier);

            // Once 1 depleted (<=10%) weldingfueltank exists in conditionStock, recycle recipe succeeds.
            var matchingCondStock = new Dictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int>
            {
                [(new Identifier("weldingfueltank"), 0, 100)] = 1
            };
            Assert.Equal(1, ElnCraftingPlanner.ComputeDirectCraftableCycles(rRecycleTank, totalStock, usableStock, matchingCondStock));
            var okPlan = ElnCraftingPlanner.PlanCraft(
                rRecycleTank,
                1,
                catalog,
                totalStock,
                DefaultMachines,
                usableOnlyStock: usableStock,
                conditionStock: matchingCondStock);
            Assert.True(okPlan.CanCraft);
            Assert.Single(okPlan.Steps);
        }

        [Fact]
        public void HighMinConditionIngredient_UsesExactConditionStock_OverGenericUsableStock()
        {
            var rDepthCharge = new ElnRecipeSpec(
                102,
                new Identifier("nuclearshell"),
                1,
                10f,
                null,
                new[] { Fab },
                new[]
                {
                    new ElnRecipeIngredient(new Identifier("fuelrod"), new[] { new Identifier("fuelrod") }, 1, minCondition: 0.8f, maxCondition: 1f, useCondition: false)
                });

            var catalog = new Dictionary<Identifier, IReadOnlyList<ElnRecipeSpec>>
            {
                [rDepthCharge.TargetIdentifier] = new[] { rDepthCharge }
            };
            // Fuel rod is 50% condition -> counts as "usable" (>=20%), NOT eligible for >=80% condition requirement.
            var totalStock = new Dictionary<Identifier, int> { [new Identifier("fuelrod")] = 2 };
            var usableStock = new Dictionary<Identifier, int> { [new Identifier("fuelrod")] = 2 };
            var condLowOnly = new Dictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int>();

            var failPlan = ElnCraftingPlanner.PlanCraft(rDepthCharge, 1, catalog, totalStock, DefaultMachines, usableOnlyStock: usableStock, conditionStock: condLowOnly);
            Assert.False(failPlan.CanCraft);

            var condHighPresent = new Dictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int>
            {
                [(new Identifier("fuelrod"), 800, 1000)] = 1
            };
            var okPlan = ElnCraftingPlanner.PlanCraft(rDepthCharge, 1, catalog, totalStock, DefaultMachines, usableOnlyStock: usableStock, conditionStock: condHighPresent);
            Assert.True(okPlan.CanCraft);
        }

        [Fact]
        public void SubCrafting_PrefersNormalRecipeOverRecycleVariant()
        {
            var rRecycle = new ElnRecipeSpec(
                103,
                new Identifier("weldingfueltank"),
                1,
                5f,
                null,
                new[] { Fab },
                new[]
                {
                    new ElnRecipeIngredient(new Identifier("weldingfueltank"), new[] { new Identifier("weldingfueltank") }, 1, minCondition: 0f, maxCondition: 0.1f, useCondition: false),
                    new ElnRecipeIngredient(new Identifier("ethanol"), new[] { new Identifier("ethanol") }, 1)
                });
            var rNormal = Recipe(104, "weldingfueltank", 1, "fabricator", ("aluminium", 2), ("ethanol", 1));
            var rTool = Recipe(105, "weldingtool", 1, "fabricator", ("weldingfueltank", 1), ("steel", 1));

            // Notice rRecycle appears BEFORE rNormal in the target list, and missing aluminium causes fallback choice.
            var catalog = new Dictionary<Identifier, IReadOnlyList<ElnRecipeSpec>>
            {
                [new Identifier("weldingfueltank")] = new[] { rRecycle, rNormal },
                [rTool.TargetIdentifier] = new[] { rTool }
            };
            var stock = new Dictionary<Identifier, int>
            {
                [new Identifier("steel")] = 1,
                [new Identifier("ethanol")] = 1
            };
            var emptyCondStock = new Dictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int>();

            var plan = ElnCraftingPlanner.PlanCraft(rTool, 1, catalog, stock, DefaultMachines, conditionStock: emptyCondStock);

            Assert.False(plan.CanCraft);
            // Missing material should come from rNormal (aluminium), not rRecycle (weldingfueltank).
            Assert.Single(plan.Missing);
            Assert.Equal(new Identifier("aluminium"), plan.Missing[0].Identifier);
        }

        [Fact]
        public void BalancedDeconstructBatch_SplitsAcrossIdleMachines_AndClampsCapacity()
        {
            // 10 items across 2 deconstructors (cap 5): 5 each
            Assert.Equal(5, ElnAutomationService.ComputeBalancedBatchSize(10, 2, 5));
            // 8 items across 2 deconstructors (cap 5): 4 each instead of 5+3
            Assert.Equal(4, ElnAutomationService.ComputeBalancedBatchSize(8, 2, 5));
            // 7 items across 3 deconstructors (cap 5): 3 + 2 + 2
            int first = ElnAutomationService.ComputeBalancedBatchSize(7, 3, 5);
            int second = ElnAutomationService.ComputeBalancedBatchSize(7 - first, 2, 5);
            int third = ElnAutomationService.ComputeBalancedBatchSize(7 - first - second, 1, 5);
            Assert.Equal(3, first);
            Assert.Equal(2, second);
            Assert.Equal(2, third);
            // 20 items across 2 deconstructors (cap 5): clamped to capacity 5
            Assert.Equal(5, ElnAutomationService.ComputeBalancedBatchSize(20, 2, 5));
            // 1 item across 3 deconstructors (cap 5): 1
            Assert.Equal(1, ElnAutomationService.ComputeBalancedBatchSize(1, 3, 5));
        }

        [Fact]
        public void ComputeMaxCraftableOutput_DirectStockAndMultiOutput_ReturnsExactMultiple()
        {
            var rCable = Recipe(201, "fpgacircuit", 2, "fabricator", ("copper", 2), ("silicon", 1));
            var catalog = new Dictionary<Identifier, IReadOnlyList<ElnRecipeSpec>>
            {
                [rCable.TargetIdentifier] = new[] { rCable }
            };
            var stock = new Dictionary<Identifier, int>
            {
                [new Identifier("copper")] = 7, // enough for 3 cycles
                [new Identifier("silicon")] = 5
            };

            int maxOut = ElnCraftingPlanner.ComputeMaxCraftableOutput(rCable, catalog, stock, DefaultMachines);
            Assert.Equal(6, maxOut); // 3 cycles * 2 OutputAmount
        }

        [Fact]
        public void ComputeMaxCraftableOutput_RecursiveSubCrafting_IncludesBaseMaterials()
        {
            var rSub = Recipe(202, "fpgacircuit", 1, "fabricator", ("copper", 2), ("tin", 1));
            var rRoot = Recipe(203, "sonarbeacon", 1, "fabricator", ("fpgacircuit", 1), ("steel", 1));
            var catalog = new Dictionary<Identifier, IReadOnlyList<ElnRecipeSpec>>
            {
                [rSub.TargetIdentifier] = new[] { rSub },
                [rRoot.TargetIdentifier] = new[] { rRoot }
            };
            var stock = new Dictionary<Identifier, int>
            {
                [new Identifier("fpgacircuit")] = 1,
                [new Identifier("copper")] = 4, // enough for 2 more sub-crafts
                [new Identifier("tin")] = 3,
                [new Identifier("steel")] = 5
            };

            int maxOut = ElnCraftingPlanner.ComputeMaxCraftableOutput(rRoot, catalog, stock, DefaultMachines);
            Assert.Equal(3, maxOut); // 1 stocked + 2 sub-crafted
        }

        [Fact]
        public void ComputeMaxCraftableOutput_ConditionConstrainedRecycle_RespectsEmptyCountOnly()
        {
            var rRefill = new ElnRecipeSpec(
                204,
                new Identifier("weldingfueltank"),
                1,
                5f,
                null,
                new[] { Fab },
                new[]
                {
                    new ElnRecipeIngredient(new Identifier("weldingfueltank"), new[] { new Identifier("weldingfueltank") }, 1, minCondition: 0f, maxCondition: 0.1f, useCondition: false),
                    new ElnRecipeIngredient(new Identifier("ethanol"), new[] { new Identifier("ethanol") }, 1)
                });
            var catalog = new Dictionary<Identifier, IReadOnlyList<ElnRecipeSpec>>
            {
                [rRefill.TargetIdentifier] = new[] { rRefill }
            };
            var totalStock = new Dictionary<Identifier, int>
            {
                [new Identifier("weldingfueltank")] = 10, // includes 8 full tanks that must not count
                [new Identifier("ethanol")] = 5
            };
            var usableStock = new Dictionary<Identifier, int>
            {
                [new Identifier("weldingfueltank")] = 8,
                [new Identifier("ethanol")] = 5
            };
            var condStock = new Dictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int>
            {
                [(new Identifier("weldingfueltank"), 0, 100)] = 2
            };

            int maxOut = ElnCraftingPlanner.ComputeMaxCraftableOutput(
                rRefill, catalog, totalStock, DefaultMachines, usableOnlyStock: usableStock, conditionStock: condStock);
            Assert.Equal(2, maxOut);
        }

        [Fact]
        public void ComputeMaxCraftableOutput_UnsupportedMachineOrMissingStock_ReturnsZero()
        {
            var rMed = Recipe(205, "antibleeding1", 2, "medicalfabricator", ("opium", 1));
            var catalog = new Dictionary<Identifier, IReadOnlyList<ElnRecipeSpec>>
            {
                [rMed.TargetIdentifier] = new[] { rMed }
            };
            var fullStock = new Dictionary<Identifier, int> { [new Identifier("opium")] = 4 };
            var fabOnly = new HashSet<Identifier> { Fab };
            Assert.Equal(0, ElnCraftingPlanner.ComputeMaxCraftableOutput(rMed, catalog, fullStock, fabOnly));

            var emptyStock = new Dictionary<Identifier, int>();
            var medSupported = new HashSet<Identifier> { new Identifier("medicalfabricator") };
            Assert.Equal(0, ElnCraftingPlanner.ComputeMaxCraftableOutput(rMed, catalog, emptyStock, medSupported));
        }
    }
}
