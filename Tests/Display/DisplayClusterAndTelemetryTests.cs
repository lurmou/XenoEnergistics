using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using XenoEnergistics.Automation;
using XenoEnergistics.Display;
using XenoEnergistics.Network;
using XenoEnergistics.Power;
using XenoEnergistics.Storage;
using Xunit;

namespace XenoEnergistics.Tests.Display
{
    public sealed class DisplayClusterAndTelemetryTests
    {
        private static XeDisplayTileInput MakeTile(ushort id, float x, float y, int sub = 1, bool standalone = false, int group = 0)
            => new()
            {
                EntityId = id,
                SubmarineId = sub,
                WorldX = x,
                WorldY = y,
                TileWidth = 72f,
                TileHeight = 72f,
                Standalone = standalone,
                MergeGroup = group
            };

        [Fact]
        public void ClusterSolver_MergesAligned2x2AndPicksTopLeftMaster()
        {
            var tiles = new[]
            {
                MakeTile(10, 100f, 200f), // top-left
                MakeTile(11, 172f, 200f), // top-right
                MakeTile(12, 100f, 128f), // bottom-left
                MakeTile(13, 172f, 128f)  // bottom-right
            };

            var clusters = XeDisplayClusterSolver.Solve(tiles);
            var c = Assert.Single(clusters);
            Assert.Equal(2, c.TilesWide);
            Assert.Equal(2, c.TilesHigh);
            Assert.Equal(2, c.LogicalCols);
            Assert.Equal(2, c.LogicalRows);
            Assert.Equal((ushort)10, c.MasterEntityId);
            Assert.Equal(4, c.MemberEntityIds.Count);
            Assert.Equal(-36f, c.MinRelX);
            Assert.Equal(108f, c.MaxRelX);
            Assert.Equal(-108f, c.MinRelY);
            Assert.Equal(36f, c.MaxRelY);
        }

        [Fact]
        public void ClusterSolver_SnapsWithinToleranceAndSplitsBeyondTolerance()
        {
            var alignedSlightlyOff = new[]
            {
                MakeTile(20, 0f, 0f),
                MakeTile(21, 72f + 10f, 8f) // within +-14px snap tolerance
            };
            var merged = XeDisplayClusterSolver.Solve(alignedSlightlyOff);
            var mc = Assert.Single(merged);
            Assert.Equal(2, mc.TilesWide);
            Assert.Equal(1, mc.TilesHigh);

            var misaligned = new[]
            {
                MakeTile(30, 0f, 0f),
                MakeTile(31, 72f + 22f, 0f) // exceeds 14px tolerance
            };
            var split = XeDisplayClusterSolver.Solve(misaligned);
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
                MakeTile(1, 0f, 72f),
                MakeTile(2, 72f, 72f),
                MakeTile(3, 0f, 0f)
            };

            var clusters = XeDisplayClusterSolver.Solve(lShape);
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
                MakeTile(2, 72f, 0f, standalone: false, group: 0),
                MakeTile(3, 144f, 0f, standalone: false, group: 1),
                MakeTile(4, 216f, 0f, standalone: false, group: 1)
            };

            var clusters = XeDisplayClusterSolver.Solve(tiles);
            Assert.Equal(3, clusters.Count);
            Assert.Contains(clusters, c => c.MasterEntityId == 1 && c.MemberEntityIds.Count == 1);
            Assert.Contains(clusters, c => c.MasterEntityId == 2 && c.MemberEntityIds.Count == 1);
            Assert.Contains(clusters, c => c.MasterEntityId == 3 && c.TilesWide == 2 && c.MemberEntityIds.Count == 2);
        }

        [Fact]
        public void LayoutHelper_ShrinkMovesOverflowToStagingWithoutDeleting_AndUndoRedoWorks()
        {
            var cfg = new XeDisplayConfig
            {
                DisplayName = "Armory",
                Theme = XeDisplayTheme.AmberTac
            };
            cfg.Widgets.Add(new XeDisplayWidgetConfig { Id = "w1", Col = 0, Row = 0, ColSpan = 1, RowSpan = 1, TargetItemId = "coilgunammobox" });
            cfg.Widgets.Add(new XeDisplayWidgetConfig { Id = "w2", Col = 2, Row = 0, ColSpan = 1, RowSpan = 1, TargetItemId = "coilgunammoboxpiercing" });

            var undo = new XeDisplayUndoStack();
            undo.PushSnapshot(cfg);

            int moved = XeDisplayLayoutHelper.ClampLayoutToGrid(cfg, 2, 2);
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
            var cfg = new XeDisplayConfig
            {
                DisplayName = "Weapons",
                Widgets = new List<XeDisplayWidgetConfig>
                {
                    new() { Id = "a", Type = XeDisplayWidgetType.ItemStock, TargetItemId = "coilgunammobox" },
                    new() { Id = "b", Type = XeDisplayWidgetType.ItemStock, TargetItemId = "coilgunammoboxpiercing" },
                    new() { Id = "c", Type = XeDisplayWidgetType.ItemStock, TargetItemId = "coilgunammoboxexplosive" }
                }
            };

            string json = XeDisplayConfigCodec.Serialize(cfg);
            var back = XeDisplayConfigCodec.Deserialize(json);
            Assert.Equal(3, back.Widgets.Count);
            Assert.Equal("coilgunammobox", back.Widgets[0].TargetItemId);
            Assert.Equal("coilgunammoboxpiercing", back.Widgets[1].TargetItemId);
            Assert.Equal("coilgunammoboxexplosive", back.Widgets[2].TargetItemId);

            var safeEmpty = XeDisplayConfigCodec.Deserialize("{broken json!!!");
            Assert.Empty(safeEmpty.Widgets);
        }

        [Fact]
        public void VanillaDisplayCodec_FormatsAndEvaluatesAlertLevels()
        {
            var binding = new XeVanillaDisplayBinding
            {
                DisplayItemId = 42,
                TargetItemId = "coilgunammobox",
                Format = XeVanillaDisplayFormat.CompactAlert,
                LowThreshold = 3
            };

            Assert.Equal("[! 2] Regular Ammo", XeVanillaDisplayCodec.FormatDisplayText(binding, "Regular Ammo", 2, gridOnline: true));
            Assert.Equal("Regular Ammo: 8", XeVanillaDisplayCodec.FormatDisplayText(binding, "Regular Ammo", 8, gridOnline: true));
            Assert.Equal("XE OFF", XeVanillaDisplayCodec.FormatDisplayText(binding, "Regular Ammo", 8, gridOnline: false));
            Assert.Equal("!2", XeVanillaDisplayCodec.FormatDisplayText(binding, "Regular Ammo", 2, gridOnline: true, isCompactNumberDisplay: true));

            Assert.Equal(0, XeVanillaDisplayCodec.EvaluateAlertLevel(5, 3, gridOnline: false));
            Assert.Equal(1, XeVanillaDisplayCodec.EvaluateAlertLevel(0, 3, gridOnline: true));
            Assert.Equal(2, XeVanillaDisplayCodec.EvaluateAlertLevel(3, 3, gridOnline: true));
            Assert.Equal(3, XeVanillaDisplayCodec.EvaluateAlertLevel(4, 3, gridOnline: true));
        }

        [Fact]
        public void TelemetryService_Maintains30SampleCircularBufferAndThroughput()
        {
            XeDisplayTelemetryService.Reset();
            for (int i = 0; i < 35; i++)
            {
                XeDisplayTelemetryService.RecordSample(1, "coilgunammobox", true, i * 2, 2.0f);
            }

            var hist = XeDisplayTelemetryService.GetHistory(1, "coilgunammobox", true, out float tpm);
            Assert.Equal(XeDisplayTelemetryService.MaxHistorySamples, hist.Count);
            Assert.Equal(10, hist[0]);
            Assert.Equal(68, hist[^1]);
            Assert.True(tpm > 55f && tpm <= 65f);
            XeDisplayTelemetryService.Reset();
        }

        [Fact]
        public void ExternalVirtualStorageGuard_DetectsConditionStorageAndIoTags()
        {
            Assert.True(XeVaultSerializer.IsExternalVirtualStorageSignature(hasConditionStorageComponent: true, tags: null));
            Assert.True(XeVaultSerializer.IsExternalVirtualStorageSignature(hasConditionStorageComponent: false, new[] { "smallitem", "ConditionStorage" }));
            Assert.True(XeVaultSerializer.IsExternalVirtualStorageSignature(hasConditionStorageComponent: false, new[] { "ItemIO" }));
            Assert.True(XeVaultSerializer.IsExternalVirtualStorageSignature(hasConditionStorageComponent: false, new[] { "materialio" }));
            Assert.True(XeVaultSerializer.IsExternalVirtualStorageSignature(hasConditionStorageComponent: false, new[] { "IOSTORAGE" }));
            Assert.True(XeVaultSerializer.IsExternalVirtualStorageSignature(hasConditionStorageComponent: false, new[] { "smallitem", "io_box" }));

            Assert.False(XeVaultSerializer.IsExternalVirtualStorageSignature(hasConditionStorageComponent: false, null));
            Assert.False(XeVaultSerializer.IsExternalVirtualStorageSignature(hasConditionStorageComponent: false, new[] { "container", "steelcabinet" }));
        }

        private sealed class MockConditionStorage
        {
            public int slotIndex { get; set; } = 0;
            public int maxItemCount { get; set; } = 1024;
            public int currentItemCount { get; set; } = 42;
            public Barotrauma.Identifier ItemIdentifier { get; set; } = new("steel");
            public int QualityStacked { get; set; } = 2;
            public float ConditionStacked { get; set; } = 85f;
        }

        [Fact]
        public void ConditionStorageBridge_ReadsAndUpdatesOverflowCountWithBoundsClamping()
        {
            var mock = new MockConditionStorage();
            Assert.True(XeConditionStorageBridge.TryReadComponentState(
                mock,
                out int slotIdx,
                out int maxCount,
                out int curCount,
                out var id,
                out int quality,
                out float cond));

            Assert.Equal(0, slotIdx);
            Assert.Equal(1024, maxCount);
            Assert.Equal(42, curCount);
            Assert.Equal("steel", id.Value);
            Assert.Equal(2, quality);
            Assert.Equal(85f, cond);

            Assert.True(XeConditionStorageBridge.TrySetComponentCount(mock, 50));
            Assert.Equal(50, mock.currentItemCount);

            Assert.True(XeConditionStorageBridge.TrySetComponentCount(mock, 99999));
            Assert.Equal(1024, mock.currentItemCount);

            Assert.True(XeConditionStorageBridge.TrySetComponentCount(mock, -5));
            Assert.Equal(0, mock.currentItemCount);
        }

        [Fact]
        public void TelemetryAndTrendCaches_HandleNullRemovalAndResetCleanly()
        {
            XePowerTrendHistory.OnItemRemoved(null);
            XeDisplayTelemetryService.OnItemRemoved(null);
            Assert.Equal(0f, XePowerTrendHistory.ComputeReactorOutputWatts(null));
            Assert.Empty(XeDisplayTelemetryService.ScanSubmarineFaults(null));
            XePowerTrendHistory.Reset();
            XeDisplayTelemetryService.Reset();
        }

        [Fact]
        public void Round3Optimizations_HandleNullAndEmptyBoundaryInputsCleanly()
        {
            Assert.Null(XeNodeRegistry.GetCachedDisplayPanel(null));
            Assert.False(XeNodeRegistry.IsDisplayPanel(0));

            var auto = new XeAutomationService();
            auto.Reset();

            var storage = new XeStorageService();
            var emptyBatch = storage.CountItemsMatchingConditionsBatch(
                0,
                Array.Empty<(Barotrauma.Identifier, float, float, int, int)>(),
                new Dictionary<Barotrauma.Identifier, int>());
            Assert.Empty(emptyBatch);

            var filteredOutBatch = storage.CountItemsMatchingConditionsBatch(
                1,
                new[] { (new Barotrauma.Identifier("oxygentank"), 0f, 0.05f, 0, 50) },
                new Dictionary<Barotrauma.Identifier, int>());
            Assert.Empty(filteredOutBatch);
        }

        [Fact]
        public void SnapSolver_Merges2x1_NeedsRectForLShape_AndRejectsMismatch()
        {
            var existing = new[] { MakeTile(1, 100f, 200f, sub: 5, standalone: false, group: 0) };
            var snap2x1 = XeDisplaySnapSolver.EvaluatePlacementSnap(
                existing,
                5,
                new Microsoft.Xna.Framework.Vector2(172f + 12f, 200f - 8f),
                72f,
                72f,
                mergeGroup: 0,
                standalone: false);
            Assert.Equal(XeDisplaySnapStatus.WillMerge, snap2x1.Status);
            Assert.Equal(172f, snap2x1.SnappedLocalPos.X);
            Assert.Equal(200f, snap2x1.SnappedLocalPos.Y);
            Assert.Equal(2, snap2x1.ResultTilesWide);
            Assert.Equal(1, snap2x1.ResultTilesHigh);

            var lBase = new[]
            {
                MakeTile(1, 0f, 72f, sub: 5),
                MakeTile(2, 72f, 72f, sub: 5)
            };
            var lEval = XeDisplaySnapSolver.EvaluatePlacementSnap(
                lBase,
                5,
                new Microsoft.Xna.Framework.Vector2(0f, 0f),
                72f,
                72f,
                mergeGroup: 0,
                standalone: false);
            Assert.Equal(XeDisplaySnapStatus.NeedsRectCompletion, lEval.Status);
            Assert.Single(lEval.MissingCornerSlots);
            Assert.Equal(72f, lEval.MissingCornerSlots[0].X);
            Assert.Equal(0f, lEval.MissingCornerSlots[0].Y);

            var mismatch = XeDisplaySnapSolver.EvaluatePlacementSnap(
                existing,
                5,
                new Microsoft.Xna.Framework.Vector2(172f, 200f),
                72f,
                72f,
                mergeGroup: 2,
                standalone: false);
            Assert.Equal(XeDisplaySnapStatus.BlockedGroupMismatch, mismatch.Status);

            var outOfRange = XeDisplaySnapSolver.EvaluatePlacementSnap(
                existing,
                5,
                new Microsoft.Xna.Framework.Vector2(300f, 300f),
                72f,
                72f,
                mergeGroup: 0,
                standalone: false);
            Assert.Equal(XeDisplaySnapStatus.None, outOfRange.Status);
        }

        [Fact]
        public void HudLayoutCore_Serializes_AdaptsCornerAnchorAcrossResolutions_AndSnapsToPeers()
        {
            var cfg = XeHudLayoutCore.CreatePreset("captain_dashboard");
            string json = XeHudLayoutCore.Serialize(cfg);
            var roundTrip = XeHudLayoutCore.Deserialize(json);
            Assert.Equal(cfg.Cards.Count, roundTrip.Cards.Count);
            Assert.All(roundTrip.Cards, c => Assert.True(c.Width >= 110f));

            // Place a card in bottom-right on 1920x1080 and adapt anchor
            var card = XeHudLayoutCore.CreateCard(XeHudCardKind.StockList);
            XeHudLayoutCore.UpdateAnchorFromScreenRect(card, 1680f, 920f, 220f, 120f, 1920, 1080);
            Assert.Equal(XeHudAnchor.BottomRight, card.Anchor);
            Assert.Equal(20f, card.OffsetX);
            Assert.Equal(40f, card.OffsetY);

            // Resize down to 1280x720 -> card remains cleanly inside right/bottom margin
            var smallRect = XeHudLayoutCore.ResolveScreenRect(card, 1280, 720);
            Assert.Equal(1280f - 20f - 220f, smallRect.X);
            Assert.Equal(720f - 40f - 120f, smallRect.Y);
            Assert.True(smallRect.Right <= 1280f && smallRect.Bottom <= 720f);

            // Peer snap alignment guide when dragging within 7px of peer left edge
            var p1 = XeHudLayoutCore.CreateCard(XeHudCardKind.EnergyPool, XeHudAnchor.TopLeft, 120f, 100f);
            p1.Id = "p1";
            var p2 = XeHudLayoutCore.CreateCard(XeHudCardKind.FaultAlerts, XeHudAnchor.TopLeft, 200f, 300f);
            p2.Id = "p2";
            var guides = new List<XeHudGuideLine>();
            XeHudLayoutCore.SnapRectToGridAndPeers(
                "p2",
                124f,
                220f,
                240f,
                100f,
                new[] { p1, p2 },
                1920,
                1080,
                enableSnap: true,
                gridSnapPx: 8,
                out float sx,
                out float sy,
                guides);
            Assert.Equal(120f, sx);
            Assert.Contains(guides, g => g.IsVertical && Math.Abs(g.Coord - 120f) < 0.1f);
        }

        [Fact]
        public void SnapSolver_HasInteriorOverlap_AllowsEdgeAdjacentTilesAndBlocksCenterStacking()
        {
            var existing = new[]
            {
                MakeTile(1, 100f, 200f, sub: 1)
            };

            Assert.False(XeDisplaySnapSolver.HasInteriorOverlap(existing, 1, new Vector2(172f, 200f), 72f, 72f));
            Assert.False(XeDisplaySnapSolver.HasInteriorOverlap(existing, 1, new Vector2(171.1f, 200f), 72f, 72f));
            Assert.False(XeDisplaySnapSolver.HasInteriorOverlap(existing, 1, new Vector2(100f, 272f), 72f, 72f));
            Assert.True(XeDisplaySnapSolver.HasInteriorOverlap(existing, 1, new Vector2(100f, 200f), 72f, 72f));
            Assert.True(XeDisplaySnapSolver.HasInteriorOverlap(existing, 1, new Vector2(140f, 230f), 72f, 72f));
            Assert.False(XeDisplaySnapSolver.HasInteriorOverlap(existing, 2, new Vector2(100f, 200f), 72f, 72f));
        }

        [Fact]
        public void DisplayPanelComponent_IncrementsConfigRevisionOnApplyToggleAndJsonReload()
        {
            var panel = (XeDisplayPanelComponent)RuntimeHelpers.GetUninitializedObject(typeof(XeDisplayPanelComponent));
            Assert.Equal(0, panel.ConfigRevision);

            var cfg = new XeDisplayConfig
            {
                DisplayName = "Bridge Monitor",
                MergeGroup = 1,
                Standalone = false,
                Widgets = new List<XeDisplayWidgetConfig>
                {
                    new()
                    {
                        Id = "sw1",
                        Type = XeDisplayWidgetType.RemoteSwitch,
                        Col = 0,
                        Row = 0,
                        SwitchChannel = 1,
                        SwitchState = false
                    }
                }
            };

            panel.ApplyConfig(cfg);
            Assert.Equal(1, panel.ConfigRevision);
            var snap1 = panel.GetConfigSnapshot();
            Assert.Equal("Bridge Monitor", snap1.DisplayName);
            Assert.Equal(1, snap1.MergeGroup);
            Assert.False(snap1.Standalone);

            // Reading snapshot again without changes must not bump ConfigRevision.
            _ = panel.GetConfigSnapshot();
            Assert.Equal(1, panel.ConfigRevision);

            // Toggling remote switch must bump ConfigRevision and update widget state.
            Assert.True(panel.ToggleSwitch(1));
            Assert.Equal(2, panel.ConfigRevision);
            Assert.True(panel.GetConfigSnapshot().Widgets[0].SwitchState);

            // Clearing title to empty must propagate cleanly without sticking to previous DisplayName.
            var clearedTitle = panel.GetConfigSnapshot();
            clearedTitle.DisplayName = string.Empty;
            panel.ApplyConfig(clearedTitle);
            Assert.Equal(3, panel.ConfigRevision);
            Assert.Equal(string.Empty, panel.GetConfigSnapshot().DisplayName);

            // External DisplayConfigJson replacement (e.g. save load) must parse and bump ConfigRevision.
            var externalCfg = new XeDisplayConfig
            {
                DisplayName = "Armory",
                MergeGroup = 1,
                Standalone = false
            };
            panel.DisplayName = "Armory";
            panel.DisplayConfigJson = XeDisplayConfigCodec.Serialize(externalCfg);
            var snapAfterJson = panel.GetConfigSnapshot();
            Assert.Equal(4, panel.ConfigRevision);
            Assert.Equal("Armory", snapAfterJson.DisplayName);
        }

        [Fact]
        public void ClusterSolver_PropagatedMergeGroupAndStandaloneKeepOrSplit2x1Cleanly()
        {
            // Both left & right tiles updated together to MergeGroup=2 stay merged as 2x1 with left master.
            var movedGroup = XeDisplayClusterSolver.Solve(new[]
            {
                MakeTile(10, 100f, 200f, standalone: false, group: 2),
                MakeTile(11, 172f, 200f, standalone: false, group: 2)
            });
            var merged = Assert.Single(movedGroup);
            Assert.Equal((ushort)10, merged.MasterEntityId);
            Assert.Equal(2, merged.TilesWide);
            Assert.Equal(2, merged.MemberEntityIds.Count);

            // Both left & right tiles switched to Standalone=true split symmetrically into two 1x1 panels.
            var splitStandalone = XeDisplayClusterSolver.Solve(new[]
            {
                MakeTile(10, 100f, 200f, standalone: true, group: 2),
                MakeTile(11, 172f, 200f, standalone: true, group: 2)
            });
            Assert.Equal(2, splitStandalone.Count);
            Assert.All(splitStandalone, c => Assert.Single(c.MemberEntityIds));
        }

        [Fact]
        public void DisplaySyncGuard_IgnoresOwnEchoAndStaleInFlightEcho_AdoptsGenuineRemoteEdit()
        {
            var guard = new XeDisplaySyncGuard(maxPending: 8, ttlSeconds: 4.0);
            string cfgAddWidget = "{\"Widgets\":[{\"Id\":\"w1\",\"TargetItemId\":\"\"}]}";
            string cfgPickedNonShipItem = "{\"Widgets\":[{\"Id\":\"w1\",\"TargetItemId\":\"fulguriumfuelrod\"}]}";
            string cfgRemoteOtherPlayer = "{\"Widgets\":[{\"Id\":\"w2\",\"TargetItemId\":\"oxygentank\"}]}";

            // 1. Client adds widget (#1) and receives exact echo while typing search query -> must ignore without replacing _working!
            guard.RecordLocalCommit(cfgAddWidget, 10.0);
            Assert.Equal(XeDisplaySyncDecision.IgnoreLocalEcho, guard.EvaluateIncomingSync(cfgAddWidget, cfgAddWidget, 10.08));
            Assert.Equal(0, guard.PendingCount);

            // 2. Client rapidly sends #1 then #2; stale server echo for #1 arrives after #2 -> must NOT roll back #2!
            guard.RecordLocalCommit(cfgAddWidget, 20.0);
            guard.RecordLocalCommit(cfgPickedNonShipItem, 20.15);
            Assert.Equal(XeDisplaySyncDecision.IgnoreLocalEcho, guard.EvaluateIncomingSync(cfgPickedNonShipItem, cfgAddWidget, 20.20));
            Assert.Equal(1, guard.PendingCount);
            Assert.Equal(XeDisplaySyncDecision.IgnoreLocalEcho, guard.EvaluateIncomingSync(cfgPickedNonShipItem, cfgPickedNonShipItem, 20.30));
            Assert.Equal(0, guard.PendingCount);

            // 3. Another player changes the display remotely -> must adopt remote snapshot.
            Assert.Equal(XeDisplaySyncDecision.AdoptRemote, guard.EvaluateIncomingSync(cfgPickedNonShipItem, cfgRemoteOtherPlayer, 21.0));

            // 4. After TTL expires, an old commit is no longer treated as in-flight local echo.
            guard.RecordLocalCommit(cfgAddWidget, 30.0);
            Assert.Equal(XeDisplaySyncDecision.AdoptRemote, guard.EvaluateIncomingSync(cfgPickedNonShipItem, cfgAddWidget, 35.0));
        }
    }
}
