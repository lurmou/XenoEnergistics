using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using XenoEnergistics.Display;
using XenoEnergistics.Storage;
using Xunit;

namespace XenoEnergistics.Tests.Storage
{
    public class V042RegressionTests
    {
        [Fact]
        public void TryExtractVaultMatching_SelectsLoadedLowerConditionSuitOverFullEmptySuit()
        {
            var store = new XeVirtualCellStore(maxBytes: 65536, maxTypes: 63, bytesPerType: 8, isArmoryCell: true);
            var key = new XeItemKey("divingsuit".ToIdentifier(), 0);

            var fullEmpty = new XeVaultRecord(key, 100f, subItemCount: 0, payloadBase64: "EMPTY100", isIgnoredByAi: false);
            var loadedNinety = new XeVaultRecord(key, 90f, subItemCount: 1, payloadBase64: "LOADED90", isIgnoredByAi: false);
            var loadedAiLocked = new XeVaultRecord(key, 95f, subItemCount: 1, payloadBase64: "LOCKED95", isIgnoredByAi: true);

            Assert.True(store.TryInsertVault(fullEmpty));
            Assert.True(store.TryInsertVault(loadedNinety));
            Assert.True(store.TryInsertVault(loadedAiLocked));

            // Predicate skips the 100% empty suit and skipIgnoredByAi skips the 95% AI-locked suit.
            bool ok = store.TryExtractVaultMatching(
                key,
                r => r.SubItemCount > 0,
                out var extracted,
                skipIgnoredByAi: true);

            Assert.True(ok);
            Assert.Equal("LOADED90", extracted.PayloadBase64);
            Assert.Equal(2, store.VaultItemCount);
        }

        [Fact]
        public void CountTotalItemsForIdentifier_ExcludeNestedVault_MatchesDirectMissionConsumption()
        {
            var store = new XeVirtualCellStore(maxBytes: 65536, maxTypes: 63, bytesPerType: 8);
            var tankId = "oxygentank".ToIdentifier();
            Assert.True(store.TryInsert(new XeItemKey(tankId, 0), 100f, 3));

            var crateKey = new XeItemKey("crateshell".ToIdentifier(), 0, "pack:oxygentank");
            var crateXml = new XElement("V",
                new XElement("Item", new XAttribute("identifier", "crateshell")),
                new XElement("Sub", new XAttribute("slot", "0"),
                    new XElement("V", new XElement("Item", new XAttribute("identifier", "oxygentank")))),
                new XElement("Sub", new XAttribute("slot", "1"),
                    new XElement("V", new XElement("Item", new XAttribute("identifier", "oxygentank")))))
                .ToString(SaveOptions.DisableFormatting);

            Assert.True(store.TryInsertVault(new XeVaultRecord(crateKey, 100f, subItemCount: 2, payloadBase64: crateXml)));

            Assert.Equal(5, store.CountTotalItemsForIdentifier(tankId, includeNestedVault: true));
            Assert.Equal(3, store.CountTotalItemsForIdentifier(tankId, includeNestedVault: false));

            int consumed = store.TryConsumeForMission(tankId, 10);
            Assert.Equal(3, consumed);
            Assert.Equal(0, store.CountTotalItemsForIdentifier(tankId, includeNestedVault: false));
            Assert.Equal(1, store.VaultItemCount);
        }

        [Fact]
        public void ShouldDisallowCellSelling_RespectsSyncPayloadAndLiveStore()
        {
            Assert.False(XeStorageCellComponent.ShouldDisallowCellSelling(storeIsEmpty: true, isPayloadDirty: false, serializedPayload: ""));
            Assert.False(XeStorageCellComponent.ShouldDisallowCellSelling(storeIsEmpty: true, isPayloadDirty: true, serializedPayload: "stale"));
            Assert.True(XeStorageCellComponent.ShouldDisallowCellSelling(storeIsEmpty: true, isPayloadDirty: false, serializedPayload: "server-payload"));
            Assert.True(XeStorageCellComponent.ShouldDisallowCellSelling(storeIsEmpty: false, isPayloadDirty: true, serializedPayload: ""));
            Assert.True(XeStorageCellComponent.ShouldDisallowCellSelling(storeIsEmpty: false, isPayloadDirty: false, serializedPayload: ""));
        }

        [Fact]
        public void DisplayClusterSolver_ExpandingLeftChangesMasterIdDeterministically()
        {
            var initial = XeDisplayClusterSolver.Solve(new[]
            {
                new XeDisplayTileInput { EntityId = 10, SubmarineId = 1, WorldX = 72f, WorldY = 0f, TileWidth = 72f, TileHeight = 72f, MergeGroup = 0 }
            });
            Assert.Single(initial);
            Assert.Equal((ushort)10, initial[0].MasterEntityId);

            var expanded = XeDisplayClusterSolver.Solve(new[]
            {
                new XeDisplayTileInput { EntityId = 20, SubmarineId = 1, WorldX = 0f, WorldY = 0f, TileWidth = 72f, TileHeight = 72f, MergeGroup = 0 },
                new XeDisplayTileInput { EntityId = 10, SubmarineId = 1, WorldX = 72f, WorldY = 0f, TileWidth = 72f, TileHeight = 72f, MergeGroup = 0 }
            });
            Assert.Single(expanded);
            Assert.Equal((ushort)20, expanded[0].MasterEntityId);
            Assert.Equal(2, expanded[0].TilesWide);
        }
    }
}
