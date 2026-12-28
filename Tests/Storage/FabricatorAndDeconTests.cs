using System;
using System.Collections.Generic;
using XenoEnergistics.Core;
using XenoEnergistics.Protocol;
using XenoEnergistics.Storage;
using Xunit;

namespace XenoEnergistics.Tests.Storage
{
    public sealed class FabricatorAndDeconTests
    {
        [Fact]
        public void ComputeMissingFabricatorIngredientCount_DefaultUseConditionTrue_MinCond1_UsesItemCount()
        {
            // Regression: vanilla recipes default to UseCondition=true, MinCondition=1.0 (e.g. copper x2).
            // Previously treated raw count as condition total and pulled only 1 item!
            Assert.Equal(2, XeStorageService.ComputeMissingFabricatorIngredientCount(
                requiredAmount: 2,
                cycles: 1,
                minCondition: 1.0f,
                useCondition: true,
                existingSuitableConditionPercentages: Array.Empty<float>()));

            Assert.Equal(1, XeStorageService.ComputeMissingFabricatorIngredientCount(
                requiredAmount: 2,
                cycles: 1,
                minCondition: 1.0f,
                useCondition: true,
                existingSuitableConditionPercentages: new[] { 100f }));

            Assert.Equal(0, XeStorageService.ComputeMissingFabricatorIngredientCount(
                requiredAmount: 2,
                cycles: 1,
                minCondition: 1.0f,
                useCondition: true,
                existingSuitableConditionPercentages: new[] { 100f, 100f }));

            // Multi-cycle: 2 per cycle x 3 cycles = 6 total, 1 already present -> pull 5
            Assert.Equal(5, XeStorageService.ComputeMissingFabricatorIngredientCount(
                requiredAmount: 2,
                cycles: 3,
                minCondition: 1.0f,
                useCondition: true,
                existingSuitableConditionPercentages: new[] { 100f }));
        }

        [Fact]
        public void ComputeMissingFabricatorIngredientCount_EmptyTankRefill_UsesItemCount()
        {
            // Empty-tank refill recipes have MinCondition=0.0, MaxCondition=0.0
            Assert.Equal(3, XeStorageService.ComputeMissingFabricatorIngredientCount(
                requiredAmount: 1,
                cycles: 3,
                minCondition: 0.0f,
                useCondition: true,
                existingSuitableConditionPercentages: Array.Empty<float>()));

            Assert.Equal(2, XeStorageService.ComputeMissingFabricatorIngredientCount(
                requiredAmount: 1,
                cycles: 3,
                minCondition: 0.0f,
                useCondition: true,
                existingSuitableConditionPercentages: new[] { 0f }));
        }

        [Fact]
        public void ComputeMissingFabricatorIngredientCount_TruePartialConsumption_RespectsUsesAndDistinctItems()
        {
            // MinCondition=0.25 (4 uses per full 100% item), Amount=1, cycles=3 -> 1 full item suffices
            Assert.Equal(1, XeStorageService.ComputeMissingFabricatorIngredientCount(
                requiredAmount: 1,
                cycles: 3,
                minCondition: 0.25f,
                useCondition: true,
                existingSuitableConditionPercentages: Array.Empty<float>()));

            // Already have 1 full 100% item (4 uses) for 3 cycles -> 0 missing
            Assert.Equal(0, XeStorageService.ComputeMissingFabricatorIngredientCount(
                requiredAmount: 1,
                cycles: 3,
                minCondition: 0.25f,
                useCondition: true,
                existingSuitableConditionPercentages: new[] { 100f }));

            // Already have 1 item at 50% (2 uses) for 5 cycles -> need 3 more uses -> 1 more full item
            Assert.Equal(1, XeStorageService.ComputeMissingFabricatorIngredientCount(
                requiredAmount: 1,
                cycles: 5,
                minCondition: 0.25f,
                useCondition: true,
                existingSuitableConditionPercentages: new[] { 50f }));

            // Amount=2 distinct items required per cycle even if 1 item has 4 uses
            Assert.Equal(1, XeStorageService.ComputeMissingFabricatorIngredientCount(
                requiredAmount: 2,
                cycles: 1,
                minCondition: 0.25f,
                useCondition: true,
                existingSuitableConditionPercentages: new[] { 100f }));
        }

        [Fact]
        public void ControllerConfig_AutoReturnDeconOutput_DefaultsTrue_And_Clones()
        {
            var cfg = new XeControllerConfig();
            Assert.True(cfg.AutoReturnDeconOutput);

            cfg.AutoReturnDeconOutput = false;
            var cloned = cfg.Clone();
            Assert.False(cloned.AutoReturnDeconOutput);
        }

        [Fact]
        public void DeconReturnOutputProtocol_Contract_IsIntact()
        {
            Assert.Equal(69, (int)XeNetHeader.DeconReturnOutputRequest);
            var reqType = typeof(XeNetDeconReturnOutputRequest);
            Assert.NotNull(reqType.GetField(nameof(XeNetDeconReturnOutputRequest.DeconstructorId)));
            Assert.NotNull(typeof(XeNetControllerConfigUpdate).GetField(nameof(XeNetControllerConfigUpdate.AutoReturnDeconOutput)));
            Assert.NotNull(typeof(XeNetControllerConfigSync).GetField(nameof(XeNetControllerConfigSync.AutoReturnDeconOutput)));
        }

        [Fact]
        public void FabricatorPullRequest_AutoStart_DefaultsFalse_And_FieldExists()
        {
            var req = new XeNetFabricatorPullRequest();
            Assert.False(req.AutoStart);
            Assert.NotNull(typeof(XeNetFabricatorPullRequest).GetField(nameof(XeNetFabricatorPullRequest.AutoStart)));
        }

        [Fact]
        public void FabReturnInputProtocol_Contract_IsIntact()
        {
            Assert.Equal(70, (int)XeNetHeader.FabReturnInputRequest);
            var reqType = typeof(XeNetFabReturnInputRequest);
            Assert.NotNull(reqType.GetField(nameof(XeNetFabReturnInputRequest.FabricatorId)));
        }

        [Fact]
        public void ResolveMaxAttemptableCycles_DescendsToMaxAvailable_InsteadOfJumpingToOne()
        {
            int triedMax = XeStorageService.ResolveMaxAttemptableCycles(5, attempt => attempt <= 2);
            Assert.Equal(2, triedMax);

            int triedAll = XeStorageService.ResolveMaxAttemptableCycles(5, attempt => attempt <= 5);
            Assert.Equal(5, triedAll);

            int triedTen = XeStorageService.ResolveMaxAttemptableCycles(10, attempt => attempt <= 6);
            Assert.Equal(6, triedTen);

            int triedLarge = XeStorageService.ResolveMaxAttemptableCycles(40, attempt => attempt <= 40);
            Assert.Equal(40, triedLarge);

            int triedClamped = XeStorageService.ResolveMaxAttemptableCycles(150, attempt => attempt <= 150);
            Assert.Equal(99, triedClamped);

            int triedNone = XeStorageService.ResolveMaxAttemptableCycles(5, _ => false);
            Assert.Equal(0, triedNone);
        }

        [Fact]
        public void LastPullFailedDueToTargetSpace_PropertyExists()
        {
            var prop = typeof(XeStorageService).GetProperty(nameof(XeStorageService.LastPullFailedDueToTargetSpace));
            Assert.NotNull(prop);
            Assert.Equal(typeof(bool), prop!.PropertyType);
        }

        [Fact]
        public void TerminalPresetUpdate_SourceEntityId_FieldExists()
        {
            var req = new XeNetTerminalPresetUpdate();
            Assert.Equal(0, req.SourceEntityId);
            Assert.NotNull(typeof(XeNetTerminalPresetUpdate).GetField(nameof(XeNetTerminalPresetUpdate.SourceEntityId)));
        }
    }
}
