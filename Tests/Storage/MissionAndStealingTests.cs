using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Barotrauma;
using XenoEnergistics.Core;
using XenoEnergistics.Storage;
using Xunit;

namespace XenoEnergistics.Tests.Storage
{
    public sealed class MissionAndStealingTests
    {
        [Fact]
        public void MineralMission_VirtualCredit_PreventsPreExistingCheeseAndCapsToStock()
        {
            // Pre-existing ores already inside cells (harvestedToVirtual == 0) must not count toward mission.
            Assert.Equal(2, XeMissionBridge.ComputeEffectiveCollectedCount(
                physicalCollected: 2,
                harvestedToVirtual: 0,
                virtualStockAvailable: 50,
                totalLevelRelevant: 12));

            // Harvested cave ores stored in virtual cells count up to available stock in player sub drives.
            Assert.Equal(6, XeMissionBridge.ComputeEffectiveCollectedCount(
                physicalCollected: 0,
                harvestedToVirtual: 6,
                virtualStockAvailable: 10,
                totalLevelRelevant: 12));

            // If virtual ores were consumed or removed below harvested count, credit shrinks to live stock.
            Assert.Equal(4, XeMissionBridge.ComputeEffectiveCollectedCount(
                physicalCollected: 1,
                harvestedToVirtual: 6,
                virtualStockAvailable: 3,
                totalLevelRelevant: 12));

            // Hard upper cap at level-relevant spawned resources.
            Assert.Equal(8, XeMissionBridge.ComputeEffectiveCollectedCount(
                physicalCollected: 5,
                harvestedToVirtual: 6,
                virtualStockAvailable: 6,
                totalLevelRelevant: 8));
        }

        [Fact]
        public void MineralMission_HandoverPlan_ComputesExactExtraConsumptionForVirtualAndReclaimedOres()
        {
            // Vanilla 25% handover across 8 ores stored completely in virtual cells -> deduct 2 from virtual.
            var allVirtual = XeMissionBridge.ComputeMineralHandoverPlan(
                resourceHandoverAmount: 0.25f,
                vanillaPhysicalCount: 0,
                reclaimedPhysicalCount: 0,
                virtualCreditCount: 8,
                totalLevelRelevant: 12);
            Assert.Equal(8, allVirtual.TotalEffectiveCollected);
            Assert.Equal(2, allVirtual.TotalHandoverTarget);
            Assert.Equal(0, allVirtual.VanillaAlreadyRemoving);
            Assert.Equal(2, allVirtual.ExtraToRemove);

            // Mixed: 4 original physical + 2 reclaimed physical + 2 still virtual = 8 -> 2 total, vanilla removes 1, extra removes 1.
            var mixed = XeMissionBridge.ComputeMineralHandoverPlan(
                resourceHandoverAmount: 0.25f,
                vanillaPhysicalCount: 4,
                reclaimedPhysicalCount: 2,
                virtualCreditCount: 2,
                totalLevelRelevant: 12);
            Assert.Equal(8, mixed.TotalEffectiveCollected);
            Assert.Equal(2, mixed.TotalHandoverTarget);
            Assert.Equal(1, mixed.VanillaAlreadyRemoving);
            Assert.Equal(1, mixed.ExtraToRemove);

            // Zero handover rate -> nothing removed.
            var zeroHandover = XeMissionBridge.ComputeMineralHandoverPlan(
                resourceHandoverAmount: 0f,
                vanillaPhysicalCount: 0,
                reclaimedPhysicalCount: 0,
                virtualCreditCount: 10,
                totalLevelRelevant: 12);
            Assert.Equal(0, zeroHandover.ExtraToRemove);
        }

        [Fact]
        public void ProtectedMissionFlags_IdentifySalvageAndCargoItems()
        {
            Assert.True(XeMissionBridge.IsProtectedMissionItemFlags(isSalvageMissionItem: true, hasCargoMissionTag: false));
            Assert.True(XeMissionBridge.IsProtectedMissionItemFlags(isSalvageMissionItem: false, hasCargoMissionTag: true));
            Assert.True(XeMissionBridge.IsProtectedMissionItemFlags(isSalvageMissionItem: true, hasCargoMissionTag: true));
            Assert.False(XeMissionBridge.IsProtectedMissionItemFlags(isSalvageMissionItem: false, hasCargoMissionTag: false));
        }

        [Fact]
        public void VirtualCellStore_CountAndConsumeForMission_WorksAcrossL1BucketsAndVaultCrates()
        {
            var store = new XeVirtualCellStore(maxBytes: 4096, maxTypes: 63, bytesPerType: 8);
            var quartzKey = new XeItemKey("quartz".ToIdentifier(), quality: 0);
            var quartzQ1Key = new XeItemKey("quartz".ToIdentifier(), quality: 1);

            Assert.True(store.TryInsert(quartzKey, 100f, 3));
            Assert.True(store.TryInsert(quartzQ1Key, 100f, 2));

            // Also store a Vault crate containing 2 quartz sub-items
            var crateXml = new XElement("V",
                new XElement("Item", new XAttribute("identifier", "metalcrate")),
                new XElement("Sub",
                    new XAttribute("slot", "0"),
                    new XElement("V", new XElement("Item", new XAttribute("identifier", "quartz")))),
                new XElement("Sub",
                    new XAttribute("slot", "1"),
                    new XElement("V", new XElement("Item", new XAttribute("identifier", "quartz")))));
            string b64 = CompressXml(crateXml);
            var crateKey = new XeItemKey("metalcrate".ToIdentifier(), 0, "pack:quartz");
            Assert.True(store.TryInsertVault(new XeVaultRecord(crateKey, 100f, 2, b64)));

            Assert.Equal(7, store.CountTotalItemsForIdentifier("quartz".ToIdentifier()));

            int consumed = store.TryConsumeForMission("quartz".ToIdentifier(), 4);
            Assert.Equal(4, consumed);
            Assert.Equal(3, store.CountTotalItemsForIdentifier("quartz".ToIdentifier()));
        }

        [Fact]
        public void OriginAndStealingMetadata_PreservesRoundTripAndVariantIsolation()
        {
            var emptyNode = new XElement("V",
                new XElement("Item", new XAttribute("identifier", "bandage")));
            XeVaultSerializer.CaptureOriginAndStealingAttributes(
                emptyNode,
                allowStealing: false,
                spawnedInNonPlayerOutpostOrSubmarine: true,
                stolenDuringRound: true,
                allowSellingIfSpawnedInCurrentOutpost: false,
                originalLocationSeed: "outpost_seed_abc");

            XeVaultSerializer.ReadOriginAndStealingMetadata(
                emptyNode,
                out bool allowSteal,
                out bool nonPlayer,
                out bool stolen,
                out bool allowSell,
                out string? seed);

            Assert.False(allowSteal);
            Assert.True(nonPlayer);
            Assert.True(stolen);
            Assert.False(allowSell);
            Assert.Equal("outpost_seed_abc", seed);
            Assert.True(XeVaultSerializer.IsVaultNodeIllicit(emptyNode));

            // Variant helper keeps stolen loose items strictly separate from clean L1 slots.
            var stolenBandageInfo = XeItemVariantHelper.InspectVaultXml(emptyNode, "bandage".ToIdentifier());
            Assert.Equal("steal:illicit", stolenBandageInfo.VariantKey);

            // Weapon holding a magazine AND flagged stolen preserves both load variant and +illicit marker.
            var stolenSmgNode = new XElement("V",
                new XElement("Item",
                    new XAttribute("identifier", "smg"),
                    new XElement("RangedWeapon")),
                new XElement("Sub",
                    new XAttribute("slot", "0"),
                    new XElement("V", new XElement("Item", new XAttribute("identifier", "smgmagazine")))));
            XeVaultSerializer.CaptureOriginAndStealingAttributes(
                stolenSmgNode,
                allowStealing: false,
                spawnedInNonPlayerOutpostOrSubmarine: true,
                stolenDuringRound: true,
                allowSellingIfSpawnedInCurrentOutpost: false,
                originalLocationSeed: "outpost_seed_abc");

            var stolenSmgInfo = XeItemVariantHelper.InspectVaultXml(stolenSmgNode, "smg".ToIdentifier());
            Assert.Equal("load:smgmagazine+illicit", stolenSmgInfo.VariantKey);

            // Outpost/round theft flags re-apply in the same level seed, and clear cleanly in a different level seed.
            Assert.True(XeVaultSerializer.ShouldRestoreOutpostRoundFlags("outpost_seed_abc", "outpost_seed_abc"));
            Assert.False(XeVaultSerializer.ShouldRestoreOutpostRoundFlags("outpost_seed_abc", "next_biome_seed_xyz"));
            Assert.True(XeVaultSerializer.ShouldRestoreOutpostRoundFlags(null, "next_biome_seed_xyz"));

            // Standalone StolenDuringRound on a normal owned item (vanilla HumanAIController.ItemTaken sets this
            // on every player-picked item) must NEVER classify the item as illicit or paint a stolen badge.
            var normalTouchedNode = new XElement("V",
                new XElement("Item", new XAttribute("identifier", "fuelrod")));
            XeVaultSerializer.CaptureOriginAndStealingAttributes(
                normalTouchedNode,
                allowStealing: true,
                spawnedInNonPlayerOutpostOrSubmarine: false,
                stolenDuringRound: true,
                allowSellingIfSpawnedInCurrentOutpost: false,
                originalLocationSeed: null);
            Assert.False(XeVaultSerializer.IsVaultNodeIllicit(normalTouchedNode));
            Assert.False(XeVaultSerializer.IsVaultNodeStolenDisplay(normalTouchedNode, "outpost_seed_abc", isLoadedTeam1Outpost: false));
            Assert.Equal(string.Empty, XeItemVariantHelper.InspectVaultXml(normalTouchedNode, "fuelrod".ToIdentifier(), "outpost_seed_abc").VariantKey);
            Assert.True(XeVaultSerializer.CanAutoMigrateVaultNodeToL1(normalTouchedNode, "fuelrod".ToIdentifier(), "outpost_seed_abc"));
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
