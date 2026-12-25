using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using Barotrauma;
using XenoEnergistics.Core;
using XenoEnergistics.Storage;
using Xunit;

namespace XenoEnergistics.Tests.Storage
{
    public sealed class VirtualCellTests
    {
        [Fact]
        public void VirtualCellStore_EnforcesAe2BytesAnd63TypeLimits()
        {
            var cell1k = new XeVirtualCellStore(maxBytes: 1024, maxTypes: 63, bytesPerType: 8);
            var steel = new XeItemKey(new Identifier("steel"), 0);

            // 1 type overhead = 8 bytes => remaining 1016 items fit
            Assert.True(cell1k.TryInsert(steel, 100f, 1016));
            Assert.Equal(1024, cell1k.UsedBytes);
            Assert.Equal(1, cell1k.UsedTypes);
            Assert.False(cell1k.CanInsert(steel, 1));

            // Multi-type cap: 63 types * 8 = 504 overhead + 63 items = 567 bytes; 64th type rejected
            var cellTypes = new XeVirtualCellStore(maxBytes: 4096, maxTypes: 63, bytesPerType: 8);
            for (int i = 0; i < 63; i++)
            {
                Assert.True(cellTypes.TryInsert(new XeItemKey(new Identifier($"item_{i}"), 0), 100f, 1));
            }
            Assert.Equal(63, cellTypes.UsedTypes);
            Assert.Equal(63 * 8 + 63, cellTypes.UsedBytes);
            Assert.False(cellTypes.CanInsert(new XeItemKey(new Identifier("item_64"), 0), 1));
        }

        [Fact]
        public void VirtualCellStore_ExtractsUsableHighestConditionFirst_AndReclaimsTypeBytes()
        {
            var cell = new XeVirtualCellStore(maxBytes: 1024, maxTypes: 63, bytesPerType: 8);
            var tank = new XeItemKey(new Identifier("oxygentank"), 0);

            Assert.True(cell.TryInsert(tank, 10f, 1));  // degraded
            Assert.True(cell.TryInsert(tank, 65f, 1));  // usable lower
            Assert.True(cell.TryInsert(tank, 100f, 2)); // usable highest

            Assert.Equal(8 + 4, cell.UsedBytes);

            var extracted = new List<(float ConditionPercentage, int Count)>();
            int took = cell.Extract(tank, 3, extracted);
            Assert.Equal(3, took);
            Assert.Equal(2, extracted.Count);
            Assert.Equal((100f, 2), extracted[0]);
            Assert.Equal((65f, 1), extracted[1]);
            Assert.Equal(1, cell.PeekAvailableCount(tank));

            // Extracting final degraded item reclaims type + bytes down to 0
            Assert.Equal(1, cell.Extract(tank, 1, extracted));
            Assert.Equal((10f, 1), extracted[0]);
            Assert.Equal(0, cell.UsedTypes);
            Assert.Equal(0, cell.StoredItemCount);
            Assert.Equal(0, cell.UsedBytes);
        }

        [Fact]
        public void VirtualCellStore_SerializeDeserialize_RoundtripsLosslessly()
        {
            var cell = new XeVirtualCellStore(maxBytes: 4096, maxTypes: 63, bytesPerType: 32);
            var steelQ0 = new XeItemKey(new Identifier("steel"), 0);
            var steelQ2 = new XeItemKey(new Identifier("steel"), 2);
            var bandage = new XeItemKey(new Identifier("bandage"), 1);

            Assert.True(cell.TryInsert(steelQ0, 100f, 12));
            Assert.True(cell.TryInsert(steelQ2, 47.5f, 3));
            Assert.True(cell.TryInsert(bandage, 0f, 2));

            string payload = cell.Serialize();
            Assert.StartsWith("v1;", payload);

            var restored = new XeVirtualCellStore(maxBytes: 4096, maxTypes: 63, bytesPerType: 32);
            restored.Deserialize(payload);

            Assert.Equal(cell.UsedTypes, restored.UsedTypes);
            Assert.Equal(cell.StoredItemCount, restored.StoredItemCount);
            Assert.Equal(cell.UsedBytes, restored.UsedBytes);
            Assert.Equal(12, restored.PeekAvailableCount(steelQ0));
            Assert.Equal(3, restored.PeekAvailableCount(steelQ2));
            Assert.Equal(2, restored.PeekAvailableCount(bandage));

            var buckets = restored.PeekExtractOrder(steelQ2);
            Assert.Single(buckets);
            Assert.Equal(47.5f, buckets[0].ConditionPercentage);
            Assert.Equal(3, buckets[0].Count);
        }

        [Fact]
        public void ContainerAccounting_CombinesPhysicalCabinetsAndVirtualCellsWithoutMixingSlotsAndBytes()
        {
            var accounting = new ContainerAccounting();
            var steel = new XeItemKey(new Identifier("steel"), 0);

            // Physical cabinet: 2/12 slots, 10 usable steel
            accounting.UpdateContainer(new ContainerSnapshot(
                containerId: 100,
                gridId: 1,
                usedSlots: 2,
                totalSlots: 12,
                items: Enumerable.Range(0, 10).Select(_ => new ItemSnapshot(steel, 100f, 8)).ToArray()));

            // Virtual cell: 0 slots, 108/1024 bytes, 100 usable steel via Count
            var store = new XeVirtualCellStore(1024, 63, 8);
            Assert.True(store.TryInsert(steel, 100f, 100));
            accounting.UpdateContainer(new ContainerSnapshot(
                containerId: 200,
                gridId: 1,
                usedSlots: 0,
                totalSlots: 0,
                items: store.BuildItemSnapshots(_ => 8),
                isVirtualCell: true,
                usedBytes: store.UsedBytes,
                totalBytes: store.MaxBytes));

            var cap = accounting.GetGridCapacity(1);
            Assert.Equal(2, cap.UsedSlots);
            Assert.Equal(12, cap.TotalSlots);
            Assert.Equal(1, cap.LinkedCabinetCount);
            Assert.Equal(108, cap.UsedBytes);
            Assert.Equal(1024, cap.TotalBytes);
            Assert.Equal(1, cap.MountedCellCount);

            var entry = Assert.Single(accounting.GetAggregatedEntries(1));
            Assert.Equal(110, entry.UsableCount);
            Assert.Equal(0, entry.DegradedCount);

            accounting.UnmountContainer(200);
            var afterUnmount = accounting.GetGridCapacity(1);
            Assert.Equal(0, afterUnmount.TotalBytes);
            Assert.Equal(0, afterUnmount.MountedCellCount);
            Assert.Equal(10, Assert.Single(accounting.GetAggregatedEntries(1)).UsableCount);
        }

        [Fact]
        public void VirtualCellStore_CollectAllKeys_ReturnsAllStoredKeys()
        {
            var store = new XeVirtualCellStore(1024, 63, 8);
            var steel = new XeItemKey(new Identifier("steel"), 0);
            var copper = new XeItemKey(new Identifier("copper"), 1);

            Assert.True(store.TryInsert(steel, 100f, 3));
            Assert.True(store.TryInsert(copper, 50f, 2));

            var keys = new List<XeItemKey>();
            store.CollectAllKeys(keys);

            Assert.Equal(2, keys.Count);
            Assert.Contains(steel, keys);
            Assert.Contains(copper, keys);
        }

        [Fact]
        public void VirtualCellStore_MixedL1AndL2Vault_EnforcesUnifiedCostAndRoundtripsV3()
        {
            var store = new XeVirtualCellStore(maxBytes: 1024, maxTypes: 63, bytesPerType: 8, isArmoryCell: false);
            var steel = new XeItemKey(new Identifier("steel"), 0);
            var suit = new XeItemKey(new Identifier("divingsuit"), 1);

            Assert.True(store.TryInsert(steel, 100f, 10)); // 8 + 10 = 18B, 1 type

            // Unified cost: 1 real item = 1 unit => 1 + subItemCount(2) = 3B, +1 type (8B) = 11B
            var rec = new XeVaultRecord(suit, 85f, subItemCount: 2, payloadBase64: "AQIDBAUG");
            Assert.True(store.TryInsertVault(rec));

            Assert.Equal(2, store.UsedTypes);
            Assert.Equal(11, store.StoredItemCount);
            Assert.Equal(18 + 8 + 3, store.UsedBytes);
            Assert.Equal(10, store.PeekL1AvailableCount(steel));
            Assert.Equal(1, store.PeekAvailableCount(suit));

            string serialized = store.Serialize();
            Assert.StartsWith("v3;", serialized);

            var restored = new XeVirtualCellStore(maxBytes: 1024, maxTypes: 63, bytesPerType: 8, isArmoryCell: false);
            restored.Deserialize(serialized);

            Assert.Equal(2, restored.UsedTypes);
            Assert.Equal(11, restored.StoredItemCount);
            Assert.Equal(29, restored.UsedBytes);
            Assert.Equal(10, restored.PeekL1AvailableCount(steel));
            Assert.Equal(1, restored.PeekAvailableCount(suit));
            Assert.True(restored.TryExtractVault(suit, out var extracted));
            Assert.Equal("AQIDBAUG", extracted.PayloadBase64);
            Assert.Equal(2, extracted.SubItemCount);
            Assert.Equal(18, restored.UsedBytes);
        }

        [Fact]
        public void VirtualCellStore_ArmoryCell_Enforces256UnifiedUnitsAndRejectsL1Bulk()
        {
            var armory = new XeVirtualCellStore(maxBytes: 256, maxTypes: 256, bytesPerType: 0, isArmoryCell: true);

            // L1 bulk items are rejected so Armory Cells stay clean for L2 stateful gear
            Assert.False(armory.CanInsert(new XeItemKey(new Identifier("steel"), 0), 1));

            // 80 equipped items with 1 attachment each: 1 + 1 = 2 units each => 160 / 256 units, 80 / 256 types
            for (int i = 0; i < 80; i++)
            {
                var key = new XeItemKey(new Identifier($"gear_{i}"), 0);
                Assert.True(armory.TryInsertVault(new XeVaultRecord(key, 100f, subItemCount: 1, payloadBase64: "AAAA")));
            }

            Assert.Equal(80, armory.UsedTypes);
            Assert.Equal(80, armory.VaultItemCount);
            Assert.Equal(80 * 2, armory.UsedBytes);

            // Multiple instances of the same key prioritize usable highest condition first
            var suit = new XeItemKey(new Identifier("divingsuit"), 0);
            Assert.True(armory.TryInsertVault(new XeVaultRecord(suit, 10f, subItemCount: 1, payloadBase64: "BAD")));
            Assert.True(armory.TryInsertVault(new XeVaultRecord(suit, 95f, subItemCount: 1, payloadBase64: "GOOD")));

            Assert.Equal(81, armory.UsedTypes); // folded by XeItemKey
            Assert.Equal(82, armory.VaultItemCount);
            Assert.Equal(164, armory.UsedBytes);

            var peeked = armory.PeekVaultExtractOrder(suit);
            Assert.Equal(2, peeked.Count);
            Assert.Equal(95f, peeked[0].ConditionPercentage);

            Assert.True(armory.TryExtractVault(suit, out var best));
            Assert.Equal("GOOD", best.PayloadBase64);
        }

        [Fact]
        public void VirtualCellStore_V3TemplateDeduplication_FoldsTypesAndCachesSubItemCounts()
        {
            var itemEl = new XElement("Item",
                new XAttribute("identifier", "smg"),
                new XAttribute("rect", "123,-456,64,32"));
            XeVaultSerializer.NormalizeElementRectToOrigin(itemEl);
            Assert.Equal("0,0,64,32", itemEl.Attribute("rect")?.Value);

            var vaultXml = new XElement("V",
                itemEl,
                new XElement("Sub", new XAttribute("slot", "0"),
                    new XElement("V", new XElement("Item", new XAttribute("identifier", "smgmagazine")))))
                .ToString(SaveOptions.DisableFormatting);

            var cell64k = new XeVirtualCellStore(maxBytes: 65536, maxTypes: 63, bytesPerType: 512, isArmoryCell: false);
            var smgKey = new XeItemKey(new Identifier("smg"), 0, "load:smgmagazine");
            for (int i = 0; i < 50; i++)
            {
                Assert.True(cell64k.TryInsertVault(new XeVaultRecord(smgKey, 100f, subItemCount: 1, payloadBase64: vaultXml)));
            }

            Assert.Equal(1, cell64k.UsedTypes);
            Assert.Equal(50, cell64k.VaultItemCount);
            Assert.Equal(512 + 50 * 2, cell64k.UsedBytes);

            var snaps = cell64k.BuildItemSnapshots(_ => 1);
            Assert.Single(snaps);
            Assert.Equal(50, snaps[0].Count);

            // Populate cached sub-item counts and verify persistence across v3 roundtrip
            Assert.Equal(50, cell64k.CountTotalItemsForIdentifier(new Identifier("smgmagazine")));

            string serialized = cell64k.Serialize();
            Assert.StartsWith("v3;", serialized);
            Assert.True(serialized.Length < 1024, $"Expected folded v3 payload < 1KB, got {serialized.Length} chars");

            var restored = new XeVirtualCellStore(maxBytes: 65536, maxTypes: 63, bytesPerType: 512, isArmoryCell: false);
            restored.Deserialize(serialized);
            Assert.Equal(1, restored.UsedTypes);
            Assert.Equal(50, restored.VaultItemCount);
            Assert.Equal(512 + 50 * 2, restored.UsedBytes);
            Assert.Equal(50, restored.CountTotalItemsForIdentifier(new Identifier("smgmagazine")));
            Assert.Single(restored.BuildItemSnapshots(_ => 1));
        }

        [Fact]
        public void DeserializeV3_RejectsCorruptCounts_AndSafeCapsInputs()
        {
            var cell = new XeVirtualCellStore(maxBytes: 4096, maxTypes: 63, bytesPerType: 8);

            // Corrupt v3 payload claiming 2,000,000 L1 keys inside a 5-byte buffer
            string badCountB64;
            using (var rawMs = new System.IO.MemoryStream())
            using (var compMs = new System.IO.MemoryStream())
            {
                using (var writer = new System.IO.BinaryWriter(rawMs, System.Text.Encoding.UTF8, leaveOpen: true))
                {
                    writer.Write((byte)3); // BinaryFormatV3
                    writer.Write(2_000_000);
                }
                rawMs.Position = 0;
                using (var deflate = new System.IO.Compression.DeflateStream(compMs, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
                {
                    rawMs.CopyTo(deflate);
                }
                badCountB64 = Convert.ToBase64String(compMs.ToArray());
            }

            cell.Deserialize("v3;" + badCountB64);
            Assert.Equal(0, cell.StoredItemCount);
            Assert.Equal(0, cell.VaultItemCount);

            // Pinned filter normalization: dedup + count cap (128) + length cap (2048)
            string hugePinned = string.Join(",", Enumerable.Range(0, 200).Select(i => $"item_{i}"));
            string normPinned = Barotrauma.Items.Components.XeTerminalComponent.NormalizePinnedFilterIds(hugePinned);
            Assert.True(normPinned.Length <= Barotrauma.Items.Components.XeTerminalComponent.MaxPinnedFilterRawLength);
            Assert.Equal(Barotrauma.Items.Components.XeTerminalComponent.MaxPinnedFilterIds, normPinned.Split(',').Length);

            // Oversized display config JSON returns safe default config
            string hugeJson = "{\"DisplayName\":\"" + new string('A', XenoEnergistics.Display.XeDisplayConfigCodec.MaxSerializedLength + 16) + "\"}";
            var parsed = XenoEnergistics.Display.XeDisplayConfigCodec.Deserialize(hugeJson);
            Assert.Equal(string.Empty, parsed.DisplayName);
        }

        [Fact]
        public void SafeEmptyVault_CountsAndExtractsOnlyEmptyUnignoredRecords()
        {
            var armory = new XeVirtualCellStore(maxBytes: 1024 * 1024, maxTypes: 63, bytesPerType: 8, isArmoryCell: true);
            var suit = new XeItemKey(new Identifier("divingmask"), 0);

            armory.TryInsertVault(new XeVaultRecord(suit, 100f, subItemCount: 1, payloadBase64: "loaded", isIgnoredByAi: false));
            armory.TryInsertVault(new XeVaultRecord(suit, 90f, subItemCount: 0, payloadBase64: "ignored", isIgnoredByAi: true));
            armory.TryInsertVault(new XeVaultRecord(suit, 80f, subItemCount: 0, payloadBase64: "empty_safe", isIgnoredByAi: false));

            Assert.Equal(1, armory.PeekSafeEmptyVaultCount(suit));
            Assert.True(armory.TryExtractSafeEmptyVault(suit, out var extracted));
            Assert.Equal("empty_safe", extracted.PayloadBase64);
            Assert.Equal(0, armory.PeekSafeEmptyVaultCount(suit));
            Assert.False(armory.TryExtractSafeEmptyVault(suit, out _));
            Assert.Equal(2, armory.VaultItemCount);
        }
    }
}
