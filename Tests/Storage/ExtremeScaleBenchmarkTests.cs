using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Barotrauma;
using XenoEnergistics.Core;
using XenoEnergistics.Storage;
using Xunit;
using Xunit.Abstractions;

namespace XenoEnergistics.Tests.Storage
{
    public sealed class ExtremeScaleBenchmarkTests
    {
        private readonly ITestOutputHelper _output;

        public ExtremeScaleBenchmarkTests(ITestOutputHelper output)
        {
            _output = output;
        }

        private static double Percentile(List<double> sorted, double p)
        {
            if (sorted.Count == 0) { return 0; }
            int idx = (int)Math.Clamp(Math.Ceiling(p * sorted.Count) - 1, 0, sorted.Count - 1);
            return sorted[idx];
        }

        private static (double Avg, double P50, double P95, double P99, double Max) Summarize(List<double> samples)
        {
            if (samples.Count == 0) { return (0, 0, 0, 0, 0); }
            var copy = new List<double>(samples);
            copy.Sort();
            double sum = 0;
            for (int i = 0; i < copy.Count; i++) { sum += copy[i]; }
            return (sum / copy.Count, Percentile(copy, 0.50), Percentile(copy, 0.95), Percentile(copy, 0.99), copy[^1]);
        }

        private static void SyncCellToAccounting(ContainerAccounting accounting, ushort cellId, ushort gridId, XeVirtualCellStore store)
        {
            var items = store.BuildItemSnapshots(static _ => 8);
            accounting.UpdateContainer(new ContainerSnapshot(
                cellId,
                gridId,
                usedSlots: 0,
                totalSlots: 0,
                items: items,
                isVirtualCell: true,
                usedBytes: store.UsedBytes,
                totalBytes: store.MaxBytes));
        }

        private static (XeVirtualCellStore[] Cells, XeItemKey[] Keys, ContainerAccounting Accounting) BuildL1Cluster(
            ushort gridId,
            int cellCount,
            int typesPerCell,
            int itemsPerType)
        {
            var cells = new XeVirtualCellStore[cellCount];
            var keys = new XeItemKey[cellCount * typesPerCell];
            var accounting = new ContainerAccounting();
            float[] conds = { 100f, 85f, 50f, 15f };
            int perCond = itemsPerType / conds.Length;
            int remainder = itemsPerType - (perCond * conds.Length);

            int keyIdx = 0;
            for (int c = 0; c < cellCount; c++)
            {
                var store = new XeVirtualCellStore(
                    maxBytes: 65536,
                    maxTypes: 63,
                    bytesPerType: 512,
                    isArmoryCell: false);

                for (int t = 0; t < typesPerCell; t++)
                {
                    var key = new XeItemKey($"bench_mat_{c:D2}_{t:D2}".ToIdentifier(), (byte)(t % 4));
                    keys[keyIdx++] = key;
                    for (int ci = 0; ci < conds.Length; ci++)
                    {
                        int add = perCond + (ci == 0 ? remainder : 0);
                        if (add > 0)
                        {
                            Assert.True(store.TryInsert(key, conds[ci], add));
                        }
                    }
                }

                cells[c] = store;
                SyncCellToAccounting(accounting, (ushort)(1000 + c), gridId, store);
            }

            return (cells, keys, accounting);
        }

        [Fact]
        public void ExtremeScale_300kResident_10kPerSecIngest_BeforeVsAfterCoalescing()
        {
            const ushort gridId = 42;
            double ticksToMs = 1000.0 / Stopwatch.Frequency;
            double ticksToUs = 1_000_000.0 / Stopwatch.Frequency;
            var outBins = new List<(float ConditionPercentage, int Count)>(8);

            // Warmup JIT paths
            {
                var (wCells, wKeys, wAcc) = BuildL1Cluster(gridId, cellCount: 1, typesPerCell: 10, itemsPerType: 40);
                Assert.Equal(1, wCells[0].Extract(wKeys[0], 1, outBins));
                Assert.True(wCells[0].TryInsert(wKeys[0], 100f, 1));
                SyncCellToAccounting(wAcc, 1000, gridId, wCells[0]);
                string p = wCells[0].Serialize();
                var r = new XeVirtualCellStore(65536, 63, 512, false);
                r.Deserialize(p);
            }

            // ------------------------------------------------------------------
            // Baseline: 10,000 resident L1 items (2 x 64k cells, 100 item types)
            // ------------------------------------------------------------------
            var (baseCells, baseKeys, baseAcc) = BuildL1Cluster(gridId, cellCount: 2, typesPerCell: 50, itemsPerType: 100);
            Assert.Equal(10_000, baseCells.Sum(c => c.StoredItemCount));

            var baseRtUs = new List<double>(1000);
            for (int i = 0; i < 1000; i++)
            {
                int ci = i % baseCells.Length;
                var key = baseKeys[ci * 50 + (i % 50)];
                long t0 = Stopwatch.GetTimestamp();
                int got = baseCells[ci].Extract(key, 1, outBins);
                Assert.Equal(1, got);
                Assert.True(baseCells[ci].TryInsert(key, outBins[0].ConditionPercentage, 1));
                baseRtUs.Add((Stopwatch.GetTimestamp() - t0) * ticksToUs);
            }
            var baseRt = Summarize(baseRtUs);

            long baseAggT0 = Stopwatch.GetTimestamp();
            for (int i = 0; i < 1000; i++)
            {
                var _ = baseAcc.GetAggregatedEntries(gridId);
            }
            double baseAggAvgUs = (Stopwatch.GetTimestamp() - baseAggT0) * ticksToUs / 1000.0;

            long baseSerT0 = Stopwatch.GetTimestamp();
            var basePayloads = new string[baseCells.Length];
            for (int i = 0; i < baseCells.Length; i++) { basePayloads[i] = baseCells[i].Serialize(); }
            double baseSerMs = (Stopwatch.GetTimestamp() - baseSerT0) * ticksToMs;
            int basePayloadBytes = basePayloads.Sum(p => p.Length);

            long baseDeserT0 = Stopwatch.GetTimestamp();
            for (int i = 0; i < baseCells.Length; i++)
            {
                var restored = new XeVirtualCellStore(65536, 63, 512, false);
                restored.Deserialize(basePayloads[i]);
                Assert.Equal(baseCells[i].StoredItemCount, restored.StoredItemCount);
            }
            double baseDeserMs = (Stopwatch.GetTimestamp() - baseDeserT0) * ticksToMs;

            // ------------------------------------------------------------------
            // Extreme Scale: 300,000 resident L1 items (10 x 64k cells, 500 types)
            // Each cell has 50 types * 512B + 30,000 items = 55,600 / 65,536 bytes
            // leaving ~9,936 free bytes/cell (~99,360 free bytes total) for burst ingest.
            // ------------------------------------------------------------------
            const int cellCount = 10;
            const int typesPerCell = 50;
            const int itemsPerType = 600;
            const int burstCount = 10_000;

            // Scenario A: UNOPTIMIZED (Sync accounting rebuild per single-item insert)
            var (syncCells, syncKeys, syncAcc) = BuildL1Cluster(gridId, cellCount, typesPerCell, itemsPerType);
            Assert.Equal(300_000, syncCells.Sum(c => c.StoredItemCount));

            var syncOpMs = new List<double>(burstCount);
            long syncT0 = Stopwatch.GetTimestamp();
            for (int i = 0; i < burstCount; i++)
            {
                int ci = i % cellCount;
                var key = syncKeys[ci * typesPerCell + (i % typesPerCell)];
                long op0 = Stopwatch.GetTimestamp();
                Assert.True(syncCells[ci].TryInsert(key, 100f, 1));
                SyncCellToAccounting(syncAcc, (ushort)(1000 + ci), gridId, syncCells[ci]);
                syncOpMs.Add((Stopwatch.GetTimestamp() - op0) * ticksToMs);
            }
            double syncTotalMs = (Stopwatch.GetTimestamp() - syncT0) * ticksToMs;
            var syncStats = Summarize(syncOpMs);
            Assert.Equal(310_000, syncCells.Sum(c => c.StoredItemCount));
            Assert.Equal(310_000L, syncAcc.GetAggregatedEntries(gridId).Sum(e => (long)e.TotalCount));

            // Scenario B: OPTIMIZED (Coalesced dirty-cell accounting at 60 FPS + 8 viewers @ 10Hz)
            var (optCells, optKeys, optAcc) = BuildL1Cluster(gridId, cellCount, typesPerCell, itemsPerType);
            Assert.Equal(300_000, optCells.Sum(c => c.StoredItemCount));

            var tracker = new TerminalInterestTracker();
            for (ulong v = 1; v <= 8; v++) { tracker.SetViewer(v, (ushort)(700 + v), isViewing: true); }
            var gridSnap = new XeGridSnapshot
            {
                GridId = gridId,
                ControllerId = 999,
                Status = XeNetworkStatus.Online,
                BandwidthUsed = 10,
                BandwidthMax = 64,
                LinkedCabinetCount = 0,
                OnlineNodeCount = 10
            };
            int snapshotsSent = 0;
            int deltasSent = 0;

            var dirtyCellIds = new HashSet<int>();
            var frameMs = new List<double>(60);
            int inserted = 0;
            long optT0 = Stopwatch.GetTimestamp();
            for (int f = 0; f < 60; f++)
            {
                int targetForFrame = ((f + 1) * burstCount) / 60;
                long f0 = Stopwatch.GetTimestamp();
                while (inserted < targetForFrame)
                {
                    int ci = inserted % cellCount;
                    var key = optKeys[ci * typesPerCell + (inserted % typesPerCell)];
                    Assert.True(optCells[ci].TryInsert(key, 100f, 1));
                    dirtyCellIds.Add(ci);
                    inserted++;
                }

                // Coalesced once-per-frame accounting flush
                foreach (int ci in dirtyCellIds)
                {
                    SyncCellToAccounting(optAcc, (ushort)(1000 + ci), gridId, optCells[ci]);
                }
                dirtyCellIds.Clear();

                tracker.Flush(1f / 60f, _ => gridSnap, optAcc, (_, _) => snapshotsSent++, (_, _) => deltasSent++);
                frameMs.Add((Stopwatch.GetTimestamp() - f0) * ticksToMs);
            }
            double optTotalMs = (Stopwatch.GetTimestamp() - optT0) * ticksToMs;
            var optFrameStats = Summarize(frameMs);
            Assert.Equal(burstCount, inserted);
            Assert.Equal(310_000, optCells.Sum(c => c.StoredItemCount));
            Assert.Equal(310_000L, optAcc.GetAggregatedEntries(gridId).Sum(e => (long)e.TotalCount));

            // Scenario C: 10,000 Extract+Insert round-trips & 1,000 Aggregated reads at 310k resident
            var rtUs = new List<double>(10_000);
            for (int i = 0; i < 10_000; i++)
            {
                int ci = i % cellCount;
                var key = optKeys[ci * typesPerCell + (i % typesPerCell)];
                long t0 = Stopwatch.GetTimestamp();
                int got = optCells[ci].Extract(key, 1, outBins);
                Assert.Equal(1, got);
                Assert.True(optCells[ci].TryInsert(key, outBins[0].ConditionPercentage, 1));
                rtUs.Add((Stopwatch.GetTimestamp() - t0) * ticksToUs);
            }
            var optRt = Summarize(rtUs);

            long aggT0 = Stopwatch.GetTimestamp();
            for (int i = 0; i < 1000; i++)
            {
                var _ = optAcc.GetAggregatedEntries(gridId);
            }
            double optAggAvgUs = (Stopwatch.GetTimestamp() - aggT0) * ticksToUs / 1000.0;
            Assert.Equal(310_000, optCells.Sum(c => c.StoredItemCount));

            // Scenario D: Full Serialize + Deserialize of all 10 cells (310,000 items)
            var payloads = new string[cellCount];
            long serT0 = Stopwatch.GetTimestamp();
            for (int i = 0; i < cellCount; i++) { payloads[i] = optCells[i].Serialize(); }
            double serMs = (Stopwatch.GetTimestamp() - serT0) * ticksToMs;
            int totalPayloadBytes = payloads.Sum(p => p.Length);

            long deserT0 = Stopwatch.GetTimestamp();
            for (int i = 0; i < cellCount; i++)
            {
                var restored = new XeVirtualCellStore(65536, 63, 512, false);
                restored.Deserialize(payloads[i]);
                Assert.Equal(optCells[i].StoredItemCount, restored.StoredItemCount);
            }
            double deserMs = (Stopwatch.GetTimestamp() - deserT0) * ticksToMs;

            _output.WriteLine("=== EXTREME L1 BENCHMARK (10k Baseline vs 300k Resident + 10k/s Ingest) ===");
            _output.WriteLine($"[10k Baseline]  Extract+Insert (µs): avg={baseRt.Avg:F2} P50={baseRt.P50:F2} P95={baseRt.P95:F2} P99={baseRt.P99:F2} max={baseRt.Max:F2} | AggRead={baseAggAvgUs:F2}µs | Ser={baseSerMs:F2}ms ({basePayloadBytes / 1024.0:F1}KB) | Deser={baseDeserMs:F2}ms");
            _output.WriteLine($"[300k->310k A]  UNOPTIMIZED Sync-per-insert (10k x1): total={syncTotalMs:F2}ms ({burstCount / (syncTotalMs / 1000.0):F0} items/s) | per-op ms: avg={syncStats.Avg:F4} P50={syncStats.P50:F4} P95={syncStats.P95:F4} P99={syncStats.P99:F4} max={syncStats.Max:F4}");
            _output.WriteLine($"[300k->310k B]  OPTIMIZED Coalesced@60FPS (10k x1 + 8 viewers@10Hz): total={optTotalMs:F2}ms ({burstCount / (optTotalMs / 1000.0):F0} items/s) | per-frame ms (budget=16.67ms): avg={optFrameStats.Avg:F3} P50={optFrameStats.P50:F3} P95={optFrameStats.P95:F3} P99={optFrameStats.P99:F3} max={optFrameStats.Max:F3} | snaps={snapshotsSent} deltas={deltasSent}");
            _output.WriteLine($"[Speedup]       {syncTotalMs / Math.Max(0.001, optTotalMs):F1}x faster total ingest CPU time");
            _output.WriteLine($"[310k R/W]      Extract+Insert (µs): avg={optRt.Avg:F2} P50={optRt.P50:F2} P95={optRt.P95:F2} P99={optRt.P99:F2} max={optRt.Max:F2} | AggRead={optAggAvgUs:F2}µs");
            _output.WriteLine($"[310k Persist]  Serialize={serMs:F2}ms (avg {serMs / cellCount:F3}ms/cell, total {totalPayloadBytes / 1024.0:F1}KB) | Deserialize={deserMs:F2}ms");

            // Generous CI sanity bounds
            Assert.True(optTotalMs < 1000.0, $"Coalesced 10k ingest at 300k took too long: {optTotalMs:F2}ms");
            Assert.True(optFrameStats.Max < 16.67, $"Coalesced frame exceeded 60FPS budget: {optFrameStats.Max:F3}ms");
        }

        [Fact]
        public void ExtremeScale_L2Vault_BoundaryProbe()
        {
            double ticksToMs = 1000.0 / Stopwatch.Frequency;
            double ticksToUs = 1_000_000.0 / Stopwatch.Frequency;

            _output.WriteLine("=== EXTREME L2 VAULT v3 BENCHMARK (Armory Cell, canonical ~400B XML/item) ===");
            int[] sizes = { 500, 2000, 5000, 10000 };
            foreach (int n in sizes)
            {
                ProbeVaultScenario($"Dedup({n},50tmpl)", n, typeCount: 50, uniquePayloads: false, ticksToMs, ticksToUs);
            }
            foreach (int n in sizes)
            {
                ProbeVaultScenario($"Unique({n},50types)", n, typeCount: 50, uniquePayloads: true, ticksToMs, ticksToUs);
            }
            ProbeVaultScenario("PileupDedup(2000,1type)", 2000, typeCount: 1, uniquePayloads: false, ticksToMs, ticksToUs);
            ProbeVaultScenario("PileupUnique(2000,1type)", 2000, typeCount: 1, uniquePayloads: true, ticksToMs, ticksToUs);
        }

        private static string BuildCanonicalWeaponXml(string gunId, string magId, int uniqueSalt)
        {
            string extra = uniqueSalt >= 0
                ? $" xe_desc=\"custom_serial_{uniqueSalt:D5}_alpha_bravo_charlie_delta_echo_foxtrot_golf\""
                : string.Empty;
            return $"<V{extra}><Item identifier=\"{gunId}\" rect=\"0,0,64,28\" condition=\"100\" quality=\"0\" scale=\"0.5\" tags=\"weapon,smallitem\"><RangedWeapon reload=\"0.4\" spread=\"2\"/><ItemContainer capacity=\"1\" hideitems=\"true\"/></Item><Sub slot=\"0\"><V><Item identifier=\"{magId}\" rect=\"0,0,20,16\" condition=\"100\" scale=\"0.5\" tags=\"smgammo,smallitem\"><ItemContainer capacity=\"1\"/></Item></V></Sub></V>";
        }

        private void ProbeVaultScenario(string label, int n, int typeCount, bool uniquePayloads, double ticksToMs, double ticksToUs)
        {
            var store = new XeVirtualCellStore(maxBytes: 1_000_000, maxTypes: 512, bytesPerType: 0, isArmoryCell: true);
            var keys = new XeItemKey[typeCount];
            var sharedPayloads = new string[typeCount];
            for (int t = 0; t < typeCount; t++)
            {
                string gunId = $"vault_gun_{t:D3}";
                keys[t] = new XeItemKey(gunId.ToIdentifier(), (byte)(t % 4), "load:smgmagazine");
                sharedPayloads[t] = BuildCanonicalWeaponXml(gunId, "smgmagazine", uniqueSalt: -1);
            }

            long ins0 = Stopwatch.GetTimestamp();
            for (int i = 0; i < n; i++)
            {
                int ti = i % typeCount;
                string payload = uniquePayloads
                    ? BuildCanonicalWeaponXml(keys[ti].Identifier.Value, "smgmagazine", uniqueSalt: i)
                    : sharedPayloads[ti];
                Assert.True(store.TryInsertVault(new XeVaultRecord(keys[ti], 20f + (i % 80), 1, payload)));
            }
            double insMs = (Stopwatch.GetTimestamp() - ins0) * ticksToMs;

            var acc = new ContainerAccounting();
            long snap0 = Stopwatch.GetTimestamp();
            SyncCellToAccounting(acc, 2000, 99, store);
            double snapMs = (Stopwatch.GetTimestamp() - snap0) * ticksToMs;

            var magId = "smgmagazine".ToIdentifier();
            long subWarm0 = Stopwatch.GetTimestamp();
            int magCountWarm = store.CountTotalItemsForIdentifier(magId);
            double subFirstMs = (Stopwatch.GetTimestamp() - subWarm0) * ticksToMs;
            Assert.Equal(n, magCountWarm);

            long subCached0 = Stopwatch.GetTimestamp();
            for (int q = 0; q < 1000; q++)
            {
                int _ = store.CountTotalItemsForIdentifier(magId);
            }
            double subCachedAvgUs = (Stopwatch.GetTimestamp() - subCached0) * ticksToUs / 1000.0;

            long ser0 = Stopwatch.GetTimestamp();
            string blob = store.Serialize();
            double serMs = (Stopwatch.GetTimestamp() - ser0) * ticksToMs;
            Assert.StartsWith("v3;", blob);

            long deser0 = Stopwatch.GetTimestamp();
            var restored = new XeVirtualCellStore(maxBytes: 1_000_000, maxTypes: 512, bytesPerType: 0, isArmoryCell: true);
            restored.Deserialize(blob);
            double deserMs = (Stopwatch.GetTimestamp() - deser0) * ticksToMs;
            Assert.Equal(n, restored.VaultItemCount);
            Assert.Equal(n, restored.CountTotalItemsForIdentifier(magId));

            var extUs = new List<double>(200);
            for (int i = 0; i < 200; i++)
            {
                var k = keys[i % typeCount];
                long e0 = Stopwatch.GetTimestamp();
                Assert.True(store.TryExtractVault(k, out _));
                extUs.Add((Stopwatch.GetTimestamp() - e0) * ticksToUs);
            }
            var extStats = Summarize(extUs);

            _output.WriteLine(
                $"[{label,-24}] Ins={insMs:F2}ms | Snap+Acc={snapMs:F2}ms | SubQ(1st/cached)={subFirstMs:F2}ms/{subCachedAvgUs:F1}µs | Ext200(µs) P50={extStats.P50:F1} P99={extStats.P99:F1} max={extStats.Max:F1} | Ser={serMs:F2}ms ({blob.Length / 1024.0:F1}KB) | Deser={deserMs:F2}ms");
        }
    }
}
