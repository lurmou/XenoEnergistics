using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Barotrauma;
using XenoEnergistics.Core;
using XenoEnergistics.Storage;
using Xunit;

namespace XenoEnergistics.Tests.Storage
{
    public sealed class HighPressureStorageTests
    {
        [Fact]
        public void HighPressure_64kCellAndArmoryVault_SaturationRoundTrip_ConservesAllItems()
        {
            const int l1Types = 55;
            const int perTypeCount = 300;
            const int armoryRecords = 200;

            var sw = Stopwatch.StartNew();

            var cell64k = new XeVirtualCellStore(
                maxBytes: 65536,
                maxTypes: 63,
                bytesPerType: 512,
                isArmoryCell: false);

            var insertedKeys = new List<XeItemKey>(l1Types);
            float[] conditions = { 100f, 75f, 35f };
            for (int t = 0; t < l1Types; t++)
            {
                var key = new XeItemKey($"stress_mat_{t:D2}".ToIdentifier(), (byte)(t % 4));
                insertedKeys.Add(key);
                for (int c = 0; c < 3; c++)
                {
                    Assert.True(cell64k.TryInsert(key, conditions[c], perTypeCount / 3));
                }
            }

            int expectedL1Items = l1Types * perTypeCount;
            int expectedL1Bytes = (l1Types * 512) + expectedL1Items;
            Assert.Equal(l1Types, cell64k.UsedTypes);
            Assert.Equal(expectedL1Bytes, cell64k.UsedBytes);

            // Saturation fill up to MaxTypes = 63
            for (int extra = l1Types; extra < 63; extra++)
            {
                Assert.True(cell64k.TryInsert(new XeItemKey($"stress_cap_{extra:D2}".ToIdentifier(), 0), 100f, 1));
            }
            Assert.Equal(63, cell64k.UsedTypes);
            Assert.False(cell64k.CanInsert(new XeItemKey("stress_overflow".ToIdentifier(), 0), 1));
            Assert.False(cell64k.TryInsert(new XeItemKey("stress_overflow".ToIdentifier(), 0), 100f, 1));

            // Armory L2 vault high-record stress (200 distinct stateful items, unified 1 + subItemCount = 400 units)
            var armory = new XeVirtualCellStore(
                maxBytes: 512,
                maxTypes: 256,
                bytesPerType: 0,
                isArmoryCell: true);

            var vaultKeys = new List<XeItemKey>(armoryRecords);
            for (int i = 0; i < armoryRecords; i++)
            {
                var vKey = new XeItemKey($"stress_gear_{i:D3}".ToIdentifier(), (byte)(i % 3));
                vaultKeys.Add(vKey);
                string payload = Convert.ToBase64String(new byte[] { (byte)(i & 0xFF), (byte)(i >> 8), 42, 99 });
                Assert.True(armory.TryInsertVault(new XeVaultRecord(vKey, 20f + (i % 80), i % 3, payload)));
            }
            Assert.Equal(armoryRecords, armory.UsedTypes);

            // Full serialization + deserialization roundtrip
            string l1Payload = cell64k.Serialize();
            string l2Payload = armory.Serialize();
            Assert.True(l1Payload.Length > 200);
            Assert.StartsWith("v3;", l2Payload);

            var restored64k = new XeVirtualCellStore(65536, 63, 512, isArmoryCell: false);
            restored64k.Deserialize(l1Payload);
            Assert.Equal(cell64k.UsedTypes, restored64k.UsedTypes);
            Assert.Equal(cell64k.UsedBytes, restored64k.UsedBytes);

            var restoredArmory = new XeVirtualCellStore(512, 256, 0, isArmoryCell: true);
            restoredArmory.Deserialize(l2Payload);
            Assert.Equal(armory.UsedTypes, restoredArmory.UsedTypes);
            Assert.Equal(armory.UsedBytes, restoredArmory.UsedBytes);

            // Bulk extract conservation
            var outBins = new List<(float ConditionPercentage, int Count)>();
            int extractedTotal = 0;
            for (int t = 0; t < 25; t++)
            {
                outBins.Clear();
                int got = restored64k.Extract(insertedKeys[t], 200, outBins);
                Assert.Equal(200, got);
                extractedTotal += got;
                Assert.Equal(100, restored64k.PeekL1AvailableCount(insertedKeys[t]));
            }
            Assert.Equal(5000, extractedTotal);

            for (int i = 0; i < 100; i++)
            {
                Assert.True(restoredArmory.TryExtractVault(vaultKeys[i], out var rec));
                Assert.Equal(vaultKeys[i], rec.Key);
            }
            Assert.Equal(armoryRecords - 100, restoredArmory.UsedTypes);

            var snapshots = restored64k.BuildItemSnapshots(_ => 8);
            int remainingTotal = snapshots.Sum(s => s.Count);
            Assert.Equal((expectedL1Items + (63 - l1Types)) - extractedTotal, remainingTotal);

            sw.Stop();
            Assert.True(sw.ElapsedMilliseconds < 2000, $"64k/Armory stress took {sw.ElapsedMilliseconds}ms");
        }

        [Fact]
        public void HighPressure_ContainerAccounting_40Containers_500DeltaFlushes_ZeroDrift()
        {
            const ushort gridId = 10;
            const int physicalContainers = 40;
            const int virtualCells = 8;
            const int stacksPerContainer = 32;
            const int baseStackCount = 10;
            const int viewers = 8;

            var sw = Stopwatch.StartNew();
            var accounting = new ContainerAccounting();
            var dirtyQueue = new DirtyContainerQueue();
            var tracker = new TerminalInterestTracker();

            var containerCounts = new Dictionary<ushort, int>();
            long expectedTotalItems = 0;

            for (ushort c = 1; c <= physicalContainers; c++)
            {
                var items = new List<ItemSnapshot>(stacksPerContainer);
                int countInContainer = 0;
                for (int s = 0; s < stacksPerContainer; s++)
                {
                    var key = new XeItemKey($"hp_item_{(s % 16):D2}".ToIdentifier(), (byte)(s % 2));
                    float cond = (s % 4 == 0) ? 50f : 100f;
                    items.Add(new ItemSnapshot(key, cond, 8, baseStackCount));
                    countInContainer += baseStackCount;
                }
                accounting.UpdateContainer(new ContainerSnapshot(c, gridId, stacksPerContainer, 35, items));
                containerCounts[c] = countInContainer;
                expectedTotalItems += countInContainer;
            }

            for (ushort v = 101; v <= 100 + virtualCells; v++)
            {
                var items = new List<ItemSnapshot>
                {
                    new ItemSnapshot(new XeItemKey("steel".ToIdentifier(), 0), 100f, 8, 400),
                    new ItemSnapshot(new XeItemKey("copper".ToIdentifier(), 1), 100f, 8, 250)
                };
                accounting.UpdateContainer(new ContainerSnapshot(
                    v, gridId, usedSlots: 2, totalSlots: 63, items: items, isVirtualCell: true, usedBytes: 1674, totalBytes: 65536));
                expectedTotalItems += 650;
            }

            Assert.True(expectedTotalItems > 10000);

            for (ulong u = 1; u <= viewers; u++)
            {
                tracker.SetViewer(u, (ushort)(500 + u), isViewing: true);
            }

            int snapshotCount = 0;
            int deltaCount = 0;
            var grid = new XeGridSnapshot
            {
                GridId = gridId,
                ControllerId = 900,
                Status = XeNetworkStatus.Online,
                BandwidthUsed = 48,
                BandwidthMax = 128,
                LinkedCabinetCount = physicalContainers,
                OnlineNodeCount = 12
            };

            var drainBuf = new List<ushort>(16);
            for (int tick = 0; tick < 500; tick++)
            {
                if ((tick % 4) == 0)
                {
                    for (int m = 0; m < 3; m++)
                    {
                        ushort cid = (ushort)(1 + ((tick + m) % physicalContainers));
                        dirtyQueue.Enqueue(cid);
                    }

                    dirtyQueue.Drain(drainBuf);
                    for (int i = 0; i < drainBuf.Count; i++)
                    {
                        ushort cid = drainBuf[i];
                        int newPerStack = baseStackCount + ((tick / 4) % 5);
                        int newCount = stacksPerContainer * newPerStack;
                        expectedTotalItems += (newCount - containerCounts[cid]);
                        containerCounts[cid] = newCount;

                        var items = new List<ItemSnapshot>(stacksPerContainer);
                        for (int s = 0; s < stacksPerContainer; s++)
                        {
                            var key = new XeItemKey($"hp_item_{(s % 16):D2}".ToIdentifier(), (byte)(s % 2));
                            float cond = (s % 4 == 0) ? 50f : 100f;
                            items.Add(new ItemSnapshot(key, cond, 8, newPerStack));
                        }
                        accounting.UpdateContainer(new ContainerSnapshot(cid, gridId, stacksPerContainer, 35, items));
                    }
                }

                tracker.Flush(
                    0.025f,
                    _ => grid,
                    accounting,
                    (_, _) => snapshotCount++,
                    (_, _) => deltaCount++);
            }

            Assert.Equal(viewers, snapshotCount);
            Assert.True(deltaCount > 0 && deltaCount <= viewers * 200, $"Unexpected delta count: {deltaCount}");

            var aggregated = accounting.GetAggregatedEntries(gridId);
            long observedTotal = aggregated.Sum(e => (long)e.TotalCount);
            Assert.Equal(expectedTotalItems, observedTotal);

            var capacity = accounting.GetGridCapacity(gridId);
            Assert.Equal(physicalContainers * 35, capacity.TotalSlots);
            Assert.Equal(virtualCells * 65536, capacity.TotalBytes);

            sw.Stop();
            Assert.True(sw.ElapsedMilliseconds < 2000, $"Accounting + tracker 500-tick stress took {sw.ElapsedMilliseconds}ms");
        }

        [Fact]
        public void HighPressure_SmartItemPicker_2000Candidates_DeterministicAndFast()
        {
            const int count = 2000;
            var sw = Stopwatch.StartNew();

            var insertCandidates = new List<InsertBusSlotCandidate<int>>(count);
            var extractCandidates = new List<ExtractCandidate<int>>(count);
            for (int i = 0; i < count; i++)
            {
                int prio = (i * 37) % 10;
                ushort busId = (ushort)(100 + (i % 25));
                ushort cid = (ushort)(200 + (i % 40));
                int pref = (i % 7 == 0) ? 1 : 0;
                insertCandidates.Add(new InsertBusSlotCandidate<int>(i, prio, busId, cid, pref));

                float cond = (i % 100) + 1f;
                extractCandidates.Add(new ExtractCandidate<int>(i, prio, busId, cid, i % 35, (ushort)(1000 + i), cond));
            }

            var orderedInsert = SmartItemPicker.OrderInsertCandidates(insertCandidates);
            Assert.Equal(count, orderedInsert.Count);
            for (int i = 1; i < orderedInsert.Count; i++)
            {
                Assert.True(orderedInsert[i - 1].Priority >= orderedInsert[i].Priority);
                if (orderedInsert[i - 1].Priority == orderedInsert[i].Priority)
                {
                    Assert.True(orderedInsert[i - 1].PreferenceTier >= orderedInsert[i].PreferenceTier);
                }
            }

            var picked = SmartItemPicker.PickForExtract(extractCandidates, 350);
            Assert.Equal(350, picked.Count);
            Assert.Equal(350, picked.Distinct().Count());

            sw.Stop();
            Assert.True(sw.ElapsedMilliseconds < 1000, $"SmartItemPicker 2000-candidate test took {sw.ElapsedMilliseconds}ms");
        }
    }
}
