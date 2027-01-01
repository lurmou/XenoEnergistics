using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Barotrauma;
using XenoEnergistics.Core;
using XenoEnergistics.Network;
using XenoEnergistics.Storage;
using Xunit;

namespace XenoEnergistics.Tests.Storage
{
    public class QuickRuleAndReclaimTests
    {
        [Fact]
        public void StolenDisplayBadge_SplitsOutpostNoResellAndTeam1AndSeedExpiration()
        {
            // Non-resellable but legitimately takeable outpost item stays illicit for L2 metadata,
            // yet must NOT show a red stolen badge in the terminal UI.
            var nonResellNode = new XElement("V", new XElement("Item", new XAttribute("identifier", "bandage")));
            XeVaultSerializer.CaptureOriginAndStealingAttributes(
                nonResellNode,
                allowStealing: true,
                spawnedInNonPlayerOutpostOrSubmarine: true,
                stolenDuringRound: false,
                allowSellingIfSpawnedInCurrentOutpost: false,
                originalLocationSeed: "seed_outpost_a");

            Assert.True(XeVaultSerializer.IsVaultNodeIllicit(nonResellNode));
            Assert.False(XeVaultSerializer.IsVaultNodeStolenDisplay(nonResellNode, "seed_outpost_a", isLoadedTeam1Outpost: false));
            Assert.Equal(string.Empty, XeItemVariantHelper.InspectVaultXml(nonResellNode, "bandage".ToIdentifier(), "seed_outpost_a").VariantKey);

            // Non-stealable outpost item shows stolen badge in foreign outpost, clears in Team1 outpost,
            // and clears once moving to a different round seed.
            var foreignLootNode = new XElement("V", new XElement("Item", new XAttribute("identifier", "opium")));
            XeVaultSerializer.CaptureOriginAndStealingAttributes(
                foreignLootNode,
                allowStealing: false,
                spawnedInNonPlayerOutpostOrSubmarine: true,
                stolenDuringRound: false,
                allowSellingIfSpawnedInCurrentOutpost: false,
                originalLocationSeed: "seed_outpost_a");

            Assert.True(XeVaultSerializer.IsVaultNodeStolenDisplay(foreignLootNode, "seed_outpost_a", isLoadedTeam1Outpost: false));
            Assert.False(XeVaultSerializer.IsVaultNodeStolenDisplay(foreignLootNode, "seed_outpost_a", isLoadedTeam1Outpost: true));
            Assert.False(XeVaultSerializer.IsVaultNodeStolenDisplay(foreignLootNode, "seed_next_level", isLoadedTeam1Outpost: false));
            Assert.Equal("steal:illicit", XeItemVariantHelper.InspectVaultXml(foreignLootNode, "opium".ToIdentifier(), "seed_outpost_a", isLoadedTeam1Outpost: false).VariantKey);
            Assert.Equal(string.Empty, XeItemVariantHelper.InspectVaultXml(foreignLootNode, "opium".ToIdentifier(), "seed_next_level", isLoadedTeam1Outpost: false).VariantKey);
        }

        [Fact]
        public void ShouldReclaimExcess_OptionA_ReclaimsOnlyQuotaExcessUnlessUnlistedEnabled()
        {
            var quota = new Dictionary<Identifier, int>
            {
                ["oxygentank".ToIdentifier()] = 1
            };

            var kept = new Dictionary<Identifier, int>();
            // 1st usable tank stays, 2nd usable tank is reclaimed, empty tank left to EvictEmptyItems.
            Assert.False(XeTagFilter.ShouldReclaimExcess(quota, reclaimUnlisted: false, "oxygentank".ToIdentifier(), isEmptyDepletable: false, kept));
            Assert.True(XeTagFilter.ShouldReclaimExcess(quota, reclaimUnlisted: false, "oxygentank".ToIdentifier(), isEmptyDepletable: false, kept));
            Assert.False(XeTagFilter.ShouldReclaimExcess(quota, reclaimUnlisted: false, "oxygentank".ToIdentifier(), isEmptyDepletable: true, kept));

            // Option A default: unlisted item stays untouched.
            Assert.False(XeTagFilter.ShouldReclaimExcess(quota, reclaimUnlisted: false, "weldingtool".ToIdentifier(), isEmptyDepletable: false, kept));
            // Optional Clear Junk mode: unlisted item is reclaimed.
            Assert.True(XeTagFilter.ShouldReclaimExcess(quota, reclaimUnlisted: true, "weldingtool".ToIdentifier(), isEmptyDepletable: false, kept));
        }

        [Fact]
        public void CycleTokenThreeState_And_CountSetters_RoundTripCleanly()
        {
            XeTagFilter.CycleTokenThreeState("", "", "medical", out var a1, out var d1);
            Assert.Equal("medical", a1);
            Assert.Equal(string.Empty, d1);

            XeTagFilter.CycleTokenThreeState(a1, d1, "medical", out var a2, out var d2);
            Assert.Equal(string.Empty, a2);
            Assert.Equal("medical", d2);

            XeTagFilter.CycleTokenThreeState(a2, d2, "medical", out var a3, out var d3);
            Assert.Equal(string.Empty, a3);
            Assert.Equal(string.Empty, d3);

            string q = XeTagFilter.SetQuotaCount("", "oxygentank", 2);
            Assert.Equal("oxygentank:2", q);
            q = XeTagFilter.SetQuotaCount(q, "oxygentank", 3);
            Assert.Equal("oxygentank:3", q);
            q = XeTagFilter.SetQuotaCount(q, "oxygentank", 0);
            Assert.Equal(string.Empty, q);

            string k = XeTagFilter.SetKeepRuleCount("diving", "oxygentank", 2);
            Assert.Equal("diving, oxygentank:2", k);
            k = XeTagFilter.SetKeepRuleCount(k, "diving", 0);
            Assert.Equal("oxygentank:2", k);

            var cfg = new XeBusConfig { AutoReclaimExcess = true };
            Assert.False(XeCabinetRuleCodec.IsDefaultConfig(cfg));

            var cellsOnlyCfg = new XeBusConfig { RestockFromCellsOnly = true };
            Assert.False(XeCabinetRuleCodec.IsDefaultConfig(cellsOnlyCfg));
            Assert.True(cellsOnlyCfg.Clone().RestockFromCellsOnly);

            // Legacy JSON without RestockFromCellsOnly defaults cleanly to false
            var legacyMap = XeCabinetRuleCodec.Deserialize("[{\"cabinetId\":12,\"config\":{\"role\":2,\"autoReclaimExcess\":true}}]");
            Assert.True(legacyMap.TryGetValue(12, out var legacyCfg));
            Assert.False(legacyCfg.RestockFromCellsOnly);

            string roundTripJson = XeCabinetRuleCodec.Serialize(new Dictionary<ushort, XeBusConfig>
            {
                [12] = new XeBusConfig { Role = XeBusRole.PickupOut, RestockFromCellsOnly = true },
                [13] = new XeBusConfig { AllowLockedAutomation = true }
            });
            var rtMap = XeCabinetRuleCodec.Deserialize(roundTripJson);
            Assert.True(rtMap.TryGetValue(12, out var rtCfg));
            Assert.True(rtCfg.RestockFromCellsOnly);
            Assert.False(legacyCfg.AllowLockedAutomation);
            Assert.False(XeCabinetRuleCodec.IsDefaultConfig(new XeBusConfig { AllowLockedAutomation = true }));
            Assert.True(new XeBusConfig { AllowLockedAutomation = true }.Clone().AllowLockedAutomation);
            Assert.True(rtMap.TryGetValue(13, out var rtLockCfg));
            Assert.True(rtLockCfg.AllowLockedAutomation);
        }

        [Fact]
        public void IsHiddenSyntheticContainerXml_DetectsSpawnWithIdAndPreservesCircuitBox()
        {
            var moddedPelletMetal = XElement.Parse(
                "<Item identifier=\"steel\"><ItemContainer drawinventory=\"false\" SpawnWithId=\"steelpellet\" /></Item>");
            Assert.True(XeItemVariantHelper.IsHiddenSyntheticContainerXml(moddedPelletMetal));

            var circuitBoxLike = XElement.Parse(
                "<Item identifier=\"circuitbox\"><ItemContainer drawinventory=\"false\" canbeselected=\"false\" /></Item>");
            Assert.False(XeItemVariantHelper.IsHiddenSyntheticContainerXml(circuitBoxLike));

            var visibleContainer = XElement.Parse(
                "<Item identifier=\"crate\"><ItemContainer drawinventory=\"true\" SpawnWithId=\"oxygentank\" /></Item>");
            Assert.False(XeItemVariantHelper.IsHiddenSyntheticContainerXml(visibleContainer));

            Assert.True(XeStorageService.CanOwnInventoryUseStandardVirtualCell(isOwnInventoryEmpty: true, isHiddenSyntheticContainer: false));
            Assert.True(XeStorageService.CanOwnInventoryUseStandardVirtualCell(isOwnInventoryEmpty: false, isHiddenSyntheticContainer: true));
            Assert.False(XeStorageService.CanOwnInventoryUseStandardVirtualCell(isOwnInventoryEmpty: false, isHiddenSyntheticContainer: false));
        }

        [Fact]
        public void IsIllegitimateForPlayerDepositFlags_AllowsLegalNoResellSalvageAndBlocksStolen()
        {
            Assert.False(XeVaultSerializer.IsIllegitimateForPlayerDepositFlags(
                allowStealing: true,
                spawnedInNonPlayerOutpostOrSubmarine: true,
                isLoadedTeam1Outpost: false));
            Assert.False(XeVaultSerializer.IsIllegitimateForPlayerDepositFlags(
                allowStealing: false,
                spawnedInNonPlayerOutpostOrSubmarine: true,
                isLoadedTeam1Outpost: true));
            Assert.True(XeVaultSerializer.IsIllegitimateForPlayerDepositFlags(
                allowStealing: false,
                spawnedInNonPlayerOutpostOrSubmarine: true,
                isLoadedTeam1Outpost: false));
        }

        [Fact]
        public void Deserialize_AutoMigratesMisclassifiedVaultRecordsOnStandardCell_AndDrainsArmoryCell()
        {
            string cleanStolenB64 = CompressXml(new XElement("V",
                new XAttribute("xe_stolen", "1"),
                new XElement("Item", new XAttribute("identifier", "bandage"))));
            string genuineStolenB64 = CompressXml(new XElement("V",
                new XAttribute("xe_allowsteal", "0"),
                new XAttribute("xe_nonplayer", "1"),
                new XAttribute("xe_stolen", "1"),
                new XElement("Item", new XAttribute("identifier", "opium"))));
            string loadedWeaponB64 = CompressXml(new XElement("V",
                new XElement("Item", new XAttribute("identifier", "smg"), new XElement("RangedWeapon")),
                new XElement("Sub", new XAttribute("slot", "0"),
                    new XElement("V", new XElement("Item", new XAttribute("identifier", "smgmagazine"))))));

            string payload =
                $"v2;V|bandage|0|1000|0|{cleanStolenB64};V|opium|0|1000|0|{genuineStolenB64};V|smg|0|1000|1|{loadedWeaponB64};";

            // Standard cell: clean <V xe_stolen="1"> auto-migrates to L1; genuine stolen + loaded weapon remain in L2.
            var stdCell = new XeVirtualCellStore();
            stdCell.Configure(maxBytes: 4096, maxTypes: 63, bytesPerType: 8, isArmoryCell: false);
            stdCell.Deserialize(payload);
            Assert.Equal(1, stdCell.CountL1Matching(_ => true, usableOnly: false));
            Assert.Equal(2, stdCell.VaultItemCount);

            // Armory cell: keeps all 3 in vault on Deserialize, then drains only the clean stateless record to stdCell.
            var armoryCell = new XeVirtualCellStore();
            armoryCell.Configure(maxBytes: 8192, maxTypes: 63, bytesPerType: 16, isArmoryCell: true);
            armoryCell.Deserialize(payload);
            Assert.Equal(0, armoryCell.CountL1Matching(_ => true, usableOnly: false));
            Assert.Equal(3, armoryCell.VaultItemCount);

            int moved = armoryCell.ExtractMigratableVaultRecords(currentLevelSeed: "round_1", rec =>
                stdCell.TryInsert(new XeItemKey(rec.Key.Identifier, rec.Key.Quality), rec.ConditionPercentage, 1));
            Assert.Equal(1, moved);
            Assert.Equal(2, armoryCell.VaultItemCount);
            Assert.Equal(2, stdCell.CountL1Matching(_ => true, usableOnly: false));
        }

        [Fact]
        public void TryConsumeL1AndStatelessVault_Respects90PctSellGateAndLowQualityFirst()
        {
            var stdCell = new XeVirtualCellStore();
            stdCell.Configure(maxBytes: 4096, maxTypes: 63, bytesPerType: 8, isArmoryCell: false);
            var id = "oxygentank".ToIdentifier();

            // Insert Q3 first so dictionary iteration order would pick Q3 unless sorted.
            Assert.True(stdCell.TryInsert(new XeItemKey(id, 3), 100f, 1));
            Assert.True(stdCell.TryInsert(new XeItemKey(id, 0), 95f, 1));
            Assert.True(stdCell.TryInsert(new XeItemKey(id, 0), 50f, 1));

            var counts = new Dictionary<Identifier, int>();
            stdCell.CollectL1CountsByIdentifier(counts, null, usableOnly: true, minCondition10ById: _ => 900);
            Assert.Equal(2, counts[id]); // 100% Q3 + 95% Q0; 50% Q0 excluded by 90% gate.

            int took = stdCell.TryConsumeL1Matching(k => k.Identifier == id, 1, usableOnly: true, minCondition10ById: _ => 900);
            Assert.Equal(1, took);
            // Q0 95% must have been consumed, leaving Q3 100% and Q0 50%.
            Assert.Equal(1, stdCell.CountL1Matching(k => k.Identifier == id && k.Quality == 3, usableOnly: true));
            Assert.Equal(0, stdCell.CountL1Matching(k => k.Identifier == id && k.Quality == 0 && stdCell.PeekExtractOrder(k).Exists(b => b.ConditionPercentage >= 90f), usableOnly: true));

            // Now test ArmoryCell stateless L2 sell fallback.
            var armory = new XeVirtualCellStore();
            armory.Configure(maxBytes: 8192, maxTypes: 63, bytesPerType: 16, isArmoryCell: true);
            string cleanB64 = CompressXml(new XElement("V", new XAttribute("xe_stolen", "1"), new XElement("Item", new XAttribute("identifier", "oxygentank"))));
            string aiLockB64 = CompressXml(new XElement("V", new XAttribute("xe_ignored", "1"), new XElement("Item", new XAttribute("identifier", "oxygentank"))));
            string stolenB64 = CompressXml(new XElement("V", new XAttribute("xe_allowsteal", "0"), new XAttribute("xe_nonplayer", "1"), new XElement("Item", new XAttribute("identifier", "oxygentank"))));

            Assert.True(armory.TryInsertVault(new XeVaultRecord(new XeItemKey(id, 3), 100f, 0, cleanB64)));
            Assert.True(armory.TryInsertVault(new XeVaultRecord(new XeItemKey(id, 0), 95f, 0, cleanB64)));
            Assert.True(armory.TryInsertVault(new XeVaultRecord(new XeItemKey(id, 0), 50f, 0, cleanB64)));
            Assert.True(armory.TryInsertVault(new XeVaultRecord(new XeItemKey(id, 0), 100f, 0, aiLockB64, isIgnoredByAi: true)));
            Assert.True(armory.TryInsertVault(new XeVaultRecord(new XeItemKey(id, 0), 100f, 0, stolenB64)));

            var vaultCounts = new Dictionary<Identifier, int>();
            armory.CollectSellableStatelessVaultCounts(vaultCounts, null, _ => 900, "round_1");
            Assert.Equal(2, vaultCounts[id]); // Only Q3 100% + Q0 95% clean records.

            int vaultTook = armory.TryConsumeSellableStatelessVaultMatching(k => k.Identifier == id, 1, _ => 900, "round_1");
            Assert.Equal(1, vaultTook);
            Assert.Equal(4, armory.VaultItemCount);
            Assert.Single(armory.PeekVaultExtractOrder(new XeItemKey(id, 3))); // Q3 untouched!
        }

        [Fact]
        public void TryPurgeKey_And_PurgeMissingPrefabs_RemoveOnlyTargetOrMissingAcrossL1AndL2()
        {
            var store = new XeVirtualCellStore();
            store.Configure(maxBytes: 8192, maxTypes: 63, bytesPerType: 8, isArmoryCell: false);

            var validId = "oxygentank".ToIdentifier();
            var missingL1Id = "utility_knife_blade_steel".ToIdentifier();
            var missingL2Id = "pistolmagazine".ToIdentifier();
            var missingL2OtherKey = new XeItemKey(missingL2Id, 1, "load:pistolround");

            Assert.True(store.TryInsert(new XeItemKey(validId, 0), 100f, 3));
            Assert.True(store.TryInsert(new XeItemKey(missingL1Id, 0), 100f, 2));

            string magPayload = CompressXml(new XElement("V",
                new XElement("Item", new XAttribute("identifier", "pistolmagazine")),
                new XElement("Sub", new XAttribute("slot", "0"),
                    new XElement("V", new XElement("Item", new XAttribute("identifier", "pistolround"))))));
            Assert.True(store.TryInsertVault(new XeVaultRecord(new XeItemKey(missingL2Id, 0, "load:pistolround"), 100f, 1, magPayload)));
            Assert.True(store.TryInsertVault(new XeVaultRecord(missingL2OtherKey, 100f, 1, magPayload)));

            int bytesBefore = store.UsedBytes;
            int purgedSingle = store.TryPurgeKey(missingL2OtherKey);
            Assert.Equal(1, purgedSingle);
            Assert.True(store.UsedBytes < bytesBefore);
            Assert.Equal(1, store.VaultItemCount);
            Assert.Equal(5, store.CountL1Matching(_ => true, usableOnly: false));

            int purgedMissing = store.PurgeMissingPrefabs(id => id == validId);
            Assert.Equal(3, purgedMissing); // 2 L1 missing + 1 L2 missing
            Assert.Equal(0, store.VaultItemCount);
            Assert.Equal(0, store.VaultBytes);
            Assert.Equal(3, store.StoredItemCount);
            Assert.Equal(3, store.CountL1Matching(k => k.Identifier == validId, usableOnly: false));
        }

        [Fact]
        public void DynamicLinkJournal_HasContainerLink_And_TryGetPrimaryBus_AreAccurate()
        {
            var journal = new DynamicLinkJournal();
            Assert.False(journal.HasContainerLink(42));
            Assert.False(journal.TryGetPrimaryBusForContainer(42, out ushort noneBus));
            Assert.Equal(0, noneBus);

            Assert.True(journal.TryAddLink(10, 42, out _));
            Assert.True(journal.HasContainerLink(42));
            Assert.True(journal.TryGetPrimaryBusForContainer(42, out ushort busId));
            Assert.Equal((ushort)10, busId);

            Assert.True(journal.TryRemoveLink(10, 42));
            Assert.False(journal.HasContainerLink(42));
            Assert.False(journal.TryGetPrimaryBusForContainer(42, out _));
        }

        private static string CompressXml(XElement element)
        {
            byte[] raw = Encoding.UTF8.GetBytes(element.ToString(SaveOptions.DisableFormatting));
            using var ms = new MemoryStream();
            using (var gzip = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
            {
                gzip.Write(raw, 0, raw.Length);
            }
            return Convert.ToBase64String(ms.ToArray());
        }
    }
}
