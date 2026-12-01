using System;
using System.Collections.Generic;
using ELN.Display;
using Xunit;

namespace ELN.Tests.Display
{
    public sealed class DisplayClusterAndTelemetryTests
    {
        private static ElnDisplayTileInput MakeTile(ushort id, float x, float y, int sub = 1, bool standalone = false, int group = 0)
            => new()
            {
                EntityId = id,
                SubmarineId = sub,
                WorldX = x,
                WorldY = y,
                TileWidth = 94f,
                TileHeight = 36f,
                Standalone = standalone,
                MergeGroup = group
            };

        [Fact]
        public void ClusterSolver_MergesAligned2x2AndPicksTopLeftMaster()
        {
            var tiles = new[]
            {
                MakeTile(10, 100f, 200f), // top-left
                MakeTile(11, 194f, 200f), // top-right
                MakeTile(12, 100f, 164f), // bottom-left
                MakeTile(13, 194f, 164f)  // bottom-right
            };

            var clusters = ElnDisplayClusterSolver.Solve(tiles);
            var c = Assert.Single(clusters);
            Assert.Equal(2, c.TilesWide);
            Assert.Equal(2, c.TilesHigh);
            Assert.Equal(4, c.LogicalCols);
            Assert.Equal(4, c.LogicalRows);
            Assert.Equal((ushort)10, c.MasterEntityId);
            Assert.Equal(4, c.MemberEntityIds.Count);
        }

        [Fact]
        public void ClusterSolver_SnapsWithinToleranceAndSplitsBeyondTolerance()
        {
            var alignedSlightlyOff = new[]
            {
                MakeTile(20, 0f, 0f),
                MakeTile(21, 94f + 10f, 8f) // within +-14px snap tolerance
            };
            var merged = ElnDisplayClusterSolver.Solve(alignedSlightlyOff);
            var mc = Assert.Single(merged);
            Assert.Equal(2, mc.TilesWide);
            Assert.Equal(1, mc.TilesHigh);

            var misaligned = new[]
            {
                MakeTile(30, 0f, 0f),
                MakeTile(31, 94f + 22f, 0f) // exceeds 14px tolerance
            };
            var split = ElnDisplayClusterSolver.Solve(misaligned);
            Assert.Equal(2, split.Count);
            Assert.All(split, s =>
            {
                Assert.Equal(1, s.TilesWide);
                Assert.Equal(1, s.TilesHigh);
            });
        }

        [Fact]
        public void ClusterSolver_DecomposesLShapeWithoutLosingAnyTile()
        {
            var lShape = new[]
            {
                MakeTile(1, 0f, 36f),
                MakeTile(2, 94f, 36f),
                MakeTile(3, 0f, 0f)
            };

            var clusters = ElnDisplayClusterSolver.Solve(lShape);
            Assert.Equal(2, clusters.Count);

            var allMembers = new HashSet<ushort>();
            foreach (var c in clusters)
            {
                foreach (var id in c.MemberEntityIds)
                {
                    Assert.True(allMembers.Add(id));
                }
            }
            Assert.Equal(3, allMembers.Count);
            Assert.Contains(clusters, c => c.TilesWide * c.TilesHigh == 2);
            Assert.Contains(clusters, c => c.TilesWide * c.TilesHigh == 1);
        }

        [Fact]
        public void ClusterSolver_RespectsStandaloneAndMergeGroups()
        {
            var tiles = new[]
            {
                MakeTile(1, 0f, 0f, standalone: true, group: 0),
                MakeTile(2, 94f, 0f, standalone: false, group: 0),
                MakeTile(3, 188f, 0f, standalone: false, group: 1),
                MakeTile(4, 282f, 0f, standalone: false, group: 1)
            };

            var clusters = ElnDisplayClusterSolver.Solve(tiles);
            Assert.Equal(3, clusters.Count);
            Assert.Contains(clusters, c => c.MasterEntityId == 1 && c.MemberEntityIds.Count == 1);
            Assert.Contains(clusters, c => c.MasterEntityId == 2 && c.MemberEntityIds.Count == 1);
            Assert.Contains(clusters, c => c.MasterEntityId == 3 && c.TilesWide == 2 && c.MemberEntityIds.Count == 2);
        }

        [Fact]
        public void LayoutHelper_ShrinkMovesOverflowToStagingWithoutDeleting_AndUndoRedoWorks()
        {
            var cfg = new ElnDisplayConfig
            {
                DisplayName = "Armory",
                Theme = ElnDisplayTheme.AmberTac
            };
            cfg.Widgets.Add(new ElnDisplayWidgetConfig { Id = "w1", Col = 0, Row = 0, ColSpan = 1, RowSpan = 1, TargetItemId = "coilgunammobox" });
            cfg.Widgets.Add(new ElnDisplayWidgetConfig { Id = "w2", Col = 2, Row = 0, ColSpan = 1, RowSpan = 1, TargetItemId = "coilgunammoboxpiercing" });

            var undo = new ElnDisplayUndoStack();
            undo.PushSnapshot(cfg);

            int moved = ElnDisplayLayoutHelper.ClampLayoutToGrid(cfg, 2, 2);
            Assert.Equal(1, moved);
            Assert.False(cfg.Widgets[0].Staged);
            Assert.True(cfg.Widgets[1].Staged);

            var restored = undo.Undo(cfg);
            Assert.NotNull(restored);
            Assert.False(restored!.Widgets[1].Staged);

            var redone = undo.Redo(restored);
            Assert.NotNull(redone);
            Assert.True(redone!.Widgets[1].Staged);
        }

        [Fact]
        public void ConfigCodec_PreservesDistinctAmmoIdsAndHandlesCorruptJson()
        {
            var cfg = new ElnDisplayConfig
            {
                DisplayName = "Weapons",
                Widgets = new List<ElnDisplayWidgetConfig>
                {
                    new() { Id = "a", Type = ElnDisplayWidgetType.ItemStock, TargetItemId = "coilgunammobox" },
                    new() { Id = "b", Type = ElnDisplayWidgetType.ItemStock, TargetItemId = "coilgunammoboxpiercing" },
                    new() { Id = "c", Type = ElnDisplayWidgetType.ItemStock, TargetItemId = "coilgunammoboxexplosive" }
                }
            };

            string json = ElnDisplayConfigCodec.Serialize(cfg);
            var back = ElnDisplayConfigCodec.Deserialize(json);
            Assert.Equal(3, back.Widgets.Count);
            Assert.Equal("coilgunammobox", back.Widgets[0].TargetItemId);
            Assert.Equal("coilgunammoboxpiercing", back.Widgets[1].TargetItemId);
            Assert.Equal("coilgunammoboxexplosive", back.Widgets[2].TargetItemId);

            var safeEmpty = ElnDisplayConfigCodec.Deserialize("{broken json!!!");
            Assert.Empty(safeEmpty.Widgets);
        }

        [Fact]
        public void VanillaDisplayCodec_FormatsAndEvaluatesAlertLevels()
        {
            var binding = new ElnVanillaDisplayBinding
            {
                DisplayItemId = 42,
                TargetItemId = "coilgunammobox",
                Format = ElnVanillaDisplayFormat.CompactAlert,
                LowThreshold = 3
            };

            Assert.Equal("[! 2] Regular Ammo", ElnVanillaDisplayCodec.FormatDisplayText(binding, "Regular Ammo", 2, gridOnline: true));
            Assert.Equal("Regular Ammo: 8", ElnVanillaDisplayCodec.FormatDisplayText(binding, "Regular Ammo", 8, gridOnline: true));
            Assert.Equal("ELN OFF", ElnVanillaDisplayCodec.FormatDisplayText(binding, "Regular Ammo", 8, gridOnline: false));
            Assert.Equal("!2", ElnVanillaDisplayCodec.FormatDisplayText(binding, "Regular Ammo", 2, gridOnline: true, isCompactNumberDisplay: true));

            Assert.Equal(0, ElnVanillaDisplayCodec.EvaluateAlertLevel(5, 3, gridOnline: false));
            Assert.Equal(1, ElnVanillaDisplayCodec.EvaluateAlertLevel(0, 3, gridOnline: true));
            Assert.Equal(2, ElnVanillaDisplayCodec.EvaluateAlertLevel(3, 3, gridOnline: true));
            Assert.Equal(3, ElnVanillaDisplayCodec.EvaluateAlertLevel(4, 3, gridOnline: true));
        }

        [Fact]
        public void TelemetryService_Maintains30SampleCircularBufferAndThroughput()
        {
            ElnDisplayTelemetryService.Reset();
            for (int i = 0; i < 35; i++)
            {
                ElnDisplayTelemetryService.RecordSample(1, "coilgunammobox", true, i * 2, 2.0f);
            }

            var hist = ElnDisplayTelemetryService.GetHistory(1, "coilgunammobox", true, out float tpm);
            Assert.Equal(ElnDisplayTelemetryService.MaxHistorySamples, hist.Count);
            Assert.Equal(10, hist[0]);
            Assert.Equal(68, hist[^1]);
            Assert.True(tpm > 55f && tpm <= 65f);
            ElnDisplayTelemetryService.Reset();
        }
    }
}
