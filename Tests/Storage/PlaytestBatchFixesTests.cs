using System.Collections.Generic;
using Barotrauma;
using XenoEnergistics.Automation;
using XenoEnergistics.Core;
using XenoEnergistics.Storage;
using Xunit;

namespace XenoEnergistics.Tests.Storage
{
    public class PlaytestBatchFixesTests
    {
        [Fact]
        public void ParseVariantKey_EmptyAndIllicit_HandledCleanly()
        {
            var empty = XeItemVariantHelper.ParseVariantKey("");
            Assert.Equal(XeItemVariantHelper.XeVariantKind.None, empty.Kind);
            Assert.False(empty.IsIllicit);
            Assert.False(empty.IsMixed);
            Assert.Empty(empty.Parts);

            var illicitOnly = XeItemVariantHelper.ParseVariantKey("steal:illicit");
            Assert.Equal(XeItemVariantHelper.XeVariantKind.None, illicitOnly.Kind);
            Assert.True(illicitOnly.IsIllicit);
            Assert.False(illicitOnly.IsMixed);
            Assert.Empty(illicitOnly.Parts);

            var loadIllicit = XeItemVariantHelper.ParseVariantKey("load:smgmagazine+illicit");
            Assert.Equal(XeItemVariantHelper.XeVariantKind.Load, loadIllicit.Kind);
            Assert.True(loadIllicit.IsIllicit);
            Assert.False(loadIllicit.IsEmptyLoad);
            Assert.False(loadIllicit.IsMixed);
            Assert.Equal(new[] { "smgmagazine" }, loadIllicit.Parts);
        }

        [Fact]
        public void ParseVariantKey_LoadPackOwnerFixtureUnknown_ParsedAccurately()
        {
            var emptyLoad = XeItemVariantHelper.ParseVariantKey("load:oxygentank:empty");
            Assert.Equal(XeItemVariantHelper.XeVariantKind.Load, emptyLoad.Kind);
            Assert.True(emptyLoad.IsEmptyLoad);
            Assert.Equal(new[] { "oxygentank" }, emptyLoad.Parts);

            var packMixed = XeItemVariantHelper.ParseVariantKey("pack:mixed");
            Assert.Equal(XeItemVariantHelper.XeVariantKind.Pack, packMixed.Kind);
            Assert.True(packMixed.IsMixed);
            Assert.Empty(packMixed.Parts);

            var packIllicit = XeItemVariantHelper.ParseVariantKey("pack:steel+plastic+illicit");
            Assert.Equal(XeItemVariantHelper.XeVariantKind.Pack, packIllicit.Kind);
            Assert.True(packIllicit.IsIllicit);
            Assert.False(packIllicit.IsMixed);
            Assert.Equal(new[] { "steel", "plastic" }, packIllicit.Parts);

            var owner = XeItemVariantHelper.ParseVariantKey("id:Bob");
            Assert.Equal(XeItemVariantHelper.XeVariantKind.Owner, owner.Kind);
            Assert.Equal("Bob", owner.Body);

            var fixture = XeItemVariantHelper.ParseVariantKey("fix:steelcabinet");
            Assert.Equal(XeItemVariantHelper.XeVariantKind.Fixture, fixture.Kind);
            Assert.Equal("steelcabinet", fixture.Body);

            var unknown = XeItemVariantHelper.ParseVariantKey("unknown:xyz");
            Assert.Equal(XeItemVariantHelper.XeVariantKind.Unknown, unknown.Kind);
            Assert.Equal("unknown:xyz", unknown.Body);
            Assert.False(unknown.IsMixed);
        }

        [Fact]
        public void IsSafeAutoUnpackCrateFlags_AllowsOnlySafeCargoOrCrate()
        {
            Assert.True(XeStorageService.IsSafeAutoUnpackCrateFlags(
                hasCrateOrCargoTag: true,
                hasDontTakeTag: false,
                isConditionStorage: false,
                isProtectedMissionItem: false,
                isHiddenSynthetic: false,
                isIgnoredByAi: false));

            Assert.False(XeStorageService.IsSafeAutoUnpackCrateFlags(false, false, false, false, false, false));
            Assert.False(XeStorageService.IsSafeAutoUnpackCrateFlags(true, true, false, false, false, false));
            Assert.False(XeStorageService.IsSafeAutoUnpackCrateFlags(true, false, true, false, false, false));
            Assert.False(XeStorageService.IsSafeAutoUnpackCrateFlags(true, false, false, true, false, false));
            Assert.False(XeStorageService.IsSafeAutoUnpackCrateFlags(true, false, false, false, true, false));
            Assert.False(XeStorageService.IsSafeAutoUnpackCrateFlags(true, false, false, false, false, true));
        }

        [Fact]
        public void AutoRefillThreshold_NormalizeAndCyclePresets()
        {
            Assert.Equal(0, XeAutomationService.NormalizeAutoRefillThresholdPct(-5));
            Assert.Equal(20, XeAutomationService.NormalizeAutoRefillThresholdPct(20));
            Assert.Equal(99, XeAutomationService.NormalizeAutoRefillThresholdPct(150));

            Assert.Equal(20, XeAutomationService.NextAutoRefillThresholdPreset(0));
            Assert.Equal(50, XeAutomationService.NextAutoRefillThresholdPreset(20));
            Assert.Equal(99, XeAutomationService.NextAutoRefillThresholdPreset(50));
            Assert.Equal(0, XeAutomationService.NextAutoRefillThresholdPreset(99));
            Assert.Equal(50, XeAutomationService.NextAutoRefillThresholdPreset(35));
        }

        [Fact]
        public void ComputeEffectiveRefillRange_RespectsRecipeCapAndUserThreshold()
        {
            XeAutomationService.ComputeEffectiveRefillRange(0f, 0.05f, hasStrictEmptyRecipeCap: true, userThresholdPct: 99, out float min1, out float max1);
            Assert.Equal(0f, min1, 3);
            Assert.Equal(0.05f, max1, 3);

            XeAutomationService.ComputeEffectiveRefillRange(0f, 0.50f, hasStrictEmptyRecipeCap: true, userThresholdPct: 20, out float min2, out float max2);
            Assert.Equal(0f, min2, 3);
            Assert.Equal(0.20f, max2, 3);

            XeAutomationService.ComputeEffectiveRefillRange(0f, 0.01f, hasStrictEmptyRecipeCap: false, userThresholdPct: 0, out float min3, out float max3);
            Assert.Equal(0f, min3, 3);
            Assert.Equal(0.01f, max3, 3);

            XeAutomationService.ComputeEffectiveRefillRange(0f, 0.01f, hasStrictEmptyRecipeCap: false, userThresholdPct: 99, out float min4, out float max4);
            Assert.Equal(0f, min4, 3);
            Assert.Equal(0.10f, max4, 3);
        }

        [Fact]
        public void ComputeUpgradeVirtualDeficit_HandlesPhysicalMixedAndInsufficient()
        {
            Assert.True(XeVanillaIntegrationBridge.ComputeUpgradeVirtualDeficit(5, physicalAvailable: 6, virtualAvailable: 0, out int d1));
            Assert.Equal(0, d1);

            Assert.True(XeVanillaIntegrationBridge.ComputeUpgradeVirtualDeficit(5, physicalAvailable: 2, virtualAvailable: 4, out int d2));
            Assert.Equal(3, d2);

            Assert.False(XeVanillaIntegrationBridge.ComputeUpgradeVirtualDeficit(5, physicalAvailable: 2, virtualAvailable: 2, out int d3));
            Assert.Equal(0, d3);
        }

        [Fact]
        public void VirtualCellStore_AccumulateOwnedCountsAndTryConsumeL1Matching()
        {
            var store = new XeVirtualCellStore(maxBytes: 1024, maxTypes: 16, bytesPerType: 8);
            var oxyId = new Identifier("oxygentank");
            var oxyKey = new XeItemKey(oxyId, quality: 0);

            Assert.True(store.TryInsert(oxyKey, conditionPercentage: 100f, count: 2));
            Assert.True(store.TryInsert(oxyKey, conditionPercentage: 0f, count: 1));
            Assert.True(store.TryInsertVault(new XeVaultRecord(oxyKey, conditionPercentage: 80f, subItemCount: 0, payloadBase64: "AAAA")));

            var owned = new Dictionary<Identifier, (int NonEmpty, int Total)>();
            store.AccumulateOwnedCounts(owned);
            Assert.True(owned.TryGetValue(oxyId, out var counts));
            Assert.Equal(3, counts.NonEmpty);
            Assert.Equal(4, counts.Total);

            int tookUsable = store.TryConsumeL1Matching(k => k.Identifier.Equals(oxyId), requestedCount: 3, usableOnly: true);
            Assert.Equal(2, tookUsable);

            Assert.Equal(1, store.CountL1Matching(k => k.Identifier.Equals(oxyId), usableOnly: false));
            Assert.Equal(0, store.CountL1Matching(k => k.Identifier.Equals(oxyId), usableOnly: true));
            Assert.Equal(1, store.VaultItemCount);
        }
    }
}
