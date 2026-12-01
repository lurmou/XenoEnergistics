using System;
using System.Collections.Generic;
using Barotrauma;
using XenoEnergistics.Core;
using XenoEnergistics.Network;
using Xunit;

namespace XenoEnergistics.Tests.Core
{
    public sealed class PermissionAndWirelessTests
    {
        [Fact]
        public void HasAnyRequiredTag_EmptyAllowsAll_MatchingAllows_MismatchedDenies()
        {
            Assert.True(XePermissionGuard.HasAnyRequiredTag(string.Empty, Array.Empty<string>()));
            Assert.True(XePermissionGuard.HasAnyRequiredTag("   ", null));
            Assert.True(XePermissionGuard.HasAnyRequiredTag("captain, engineer", new[] { "Engineer" }));
            Assert.False(XePermissionGuard.HasAnyRequiredTag("captain, security", new[] { "assistant", "mechanic" }));

            string charTok = XePermissionGuard.FormatCharacterToken("Artie Doolittle");
            Assert.Equal("char:Artie Doolittle", charTok);
            Assert.True(XePermissionGuard.HasAnyRequiredTag("char:Artie Doolittle, engineer", new[] { charTok }));
            Assert.False(XePermissionGuard.HasAnyRequiredTag("char:Artie Doolittle", new[] { "char:OtherBot", "mechanic" }));
        }

        [Fact]
        public void SelectBestWirelessGrid_PicksClosestInRangeAndIgnoresOutOfRange()
        {
            var candidates = new[]
            {
                new WirelessApCandidate(ApId: 10, GridId: 100, Distance: 2600f, Range: 2500f),
                new WirelessApCandidate(ApId: 12, GridId: 200, Distance: 1400f, Range: 2500f),
                new WirelessApCandidate(ApId: 11, GridId: 300, Distance: 420f, Range: 2500f)
            };

            ushort best = XePermissionGuard.SelectBestWirelessGrid(candidates);
            Assert.Equal((ushort)300, best);

            ushort none = XePermissionGuard.SelectBestWirelessGrid(new[]
            {
                new WirelessApCandidate(ApId: 10, GridId: 100, Distance: 3100f, Range: 2500f)
            });
            Assert.Equal((ushort)0, none);
        }

        [Fact]
        public void GridBuilder_MergesSeparateWireGraphsViaWirelessBridgeEdge()
        {
            var sub = new SubBoundaryInfo(SubId: 1, TeamId: CharacterTeamType.Team1, IsOutpost: false);
            var nodes = new[]
            {
                new XeNodeInput { EntityId = 1, IsController = true, ControllerMaxBandwidth = 32, HasPower = true, ConditionPercentage = 100f, Submarine = sub },
                new XeNodeInput { EntityId = 2, IsWirelessBridge = true, HasPower = true, ConditionPercentage = 100f, Submarine = sub },
                new XeNodeInput { EntityId = 3, IsWirelessBridge = true, HasPower = true, ConditionPercentage = 100f, Submarine = sub },
                new XeNodeInput { EntityId = 4, IsWirelessAp = true, HasPower = true, ConditionPercentage = 100f, Submarine = sub },
                new XeNodeInput { EntityId = 5, IsStorageBus = true, HasPower = true, ConditionPercentage = 100f, Submarine = sub }
            };

            // Node 1-2 wired in bow, Node 3-4-5 wired in stern, Edge (2,3) added by Wireless Bridge matcher
            var edges = new[]
            {
                new XeEdgeInput(1, 2),
                new XeEdgeInput(2, 3),
                new XeEdgeInput(3, 4),
                new XeEdgeInput(3, 5)
            };

            var res = XeGridBuilder.Build(nodes, edges, (_, _, _) => true);

            Assert.Single(res.Grids);
            var grid = res.Grids[0];
            Assert.Equal(XeNetworkStatus.Online, grid.Status);
            Assert.Equal(32, grid.BandwidthMax);
            Assert.Equal(new ushort[] { 1 }, grid.OnlineControllerIds);
            Assert.Equal(new ushort[] { 4 }, grid.OnlineWirelessApIds);
            Assert.Equal(new ushort[] { 2, 3 }, grid.OnlineWirelessBridgeIds);
            Assert.Equal(new ushort[] { 5 }, grid.OnlineBusIds);
        }

        [Fact]
        public void GridBuilder_AggregatesPermissionTagsOnlyFromActiveControllers()
        {
            var sub = new SubBoundaryInfo(SubId: 1, TeamId: CharacterTeamType.Team1, IsOutpost: false);
            var nodes = new[]
            {
                new XeNodeInput { EntityId = 1, IsController = true, ControllerMaxBandwidth = 16, AdminIdTags = "captain,engineer", CraftIdTags = "crew", HasPower = true, ConditionPercentage = 100f, Submarine = sub },
                new XeNodeInput { EntityId = 2, IsController = true, ControllerMaxBandwidth = 64, AdminIdTags = "clown", CraftIdTags = "clown", HasPower = false, ConditionPercentage = 100f, Submarine = sub }
            };

            var edges = new[] { new XeEdgeInput(1, 2) };
            var res = XeGridBuilder.Build(nodes, edges, (_, _, _) => true);

            Assert.Single(res.Grids);
            var grid = res.Grids[0];
            Assert.Equal(16, grid.BandwidthMax);
            Assert.Contains("captain", grid.AdminIdTags, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("clown", grid.AdminIdTags, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("crew", grid.CraftIdTags);
        }

        [Fact]
        public void BoundaryGuard_BlocksWirelessBridgeCrossingToOutpostOrEnemyTeam()
        {
            var playerSub = new SubBoundaryInfo(SubId: 1, TeamId: CharacterTeamType.Team1, IsOutpost: false);
            var outpostSub = new SubBoundaryInfo(SubId: 2, TeamId: CharacterTeamType.FriendlyNPC, IsOutpost: true);
            var enemySub = new SubBoundaryInfo(SubId: 3, TeamId: CharacterTeamType.Team2, IsOutpost: false);
            var shuttleSub = new SubBoundaryInfo(SubId: 4, TeamId: CharacterTeamType.Team1, IsOutpost: false);

            Assert.True(SubmarineBoundaryGuard.CanTraverseWire(CharacterTeamType.Team1, playerSub, shuttleSub, areSubsConnected: true));
            Assert.False(SubmarineBoundaryGuard.CanTraverseWire(CharacterTeamType.Team1, playerSub, shuttleSub, areSubsConnected: false));
            Assert.False(SubmarineBoundaryGuard.CanTraverseWire(CharacterTeamType.Team1, playerSub, outpostSub, areSubsConnected: true));
            Assert.False(SubmarineBoundaryGuard.CanTraverseWire(CharacterTeamType.Team1, playerSub, enemySub, areSubsConnected: true));
        }
    }
}
