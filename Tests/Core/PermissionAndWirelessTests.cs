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
                new XeNodeInput { EntityId = 5, IsTerminal = true, HasPower = true, ConditionPercentage = 100f, Submarine = sub }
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
            Assert.True(res.NodeStates[5].IsOnline);
        }

        [Theory]
        [InlineData(SubmarineType.Player, CharacterTeamType.Team1, CharacterTeamType.Team1, true)]
        [InlineData(SubmarineType.Player, CharacterTeamType.Team2, CharacterTeamType.Team1, false)]
        [InlineData(SubmarineType.Player, CharacterTeamType.Team2, CharacterTeamType.Team2, true)]
        [InlineData(SubmarineType.Player, CharacterTeamType.None, CharacterTeamType.Team1, true)]
        [InlineData(SubmarineType.Outpost, CharacterTeamType.Team1, CharacterTeamType.Team1, true)]
        [InlineData(SubmarineType.OutpostModule, CharacterTeamType.Team1, CharacterTeamType.Team1, true)]
        [InlineData(SubmarineType.Outpost, CharacterTeamType.Team2, CharacterTeamType.Team2, true)]
        [InlineData(SubmarineType.Outpost, CharacterTeamType.FriendlyNPC, CharacterTeamType.Team1, false)]
        [InlineData(SubmarineType.OutpostModule, CharacterTeamType.FriendlyNPC, CharacterTeamType.Team1, false)]
        [InlineData(SubmarineType.Outpost, CharacterTeamType.Team2, CharacterTeamType.Team1, false)]
        [InlineData(SubmarineType.Wreck, CharacterTeamType.None, CharacterTeamType.Team1, false)]
        [InlineData(SubmarineType.BeaconStation, CharacterTeamType.FriendlyNPC, CharacterTeamType.Team1, false)]
        [InlineData(SubmarineType.Ruin, CharacterTeamType.None, CharacterTeamType.Team1, false)]
        public void IsPlayerManagedTypeAndTeam_AllowsOwnedOutpostsAndBlocksNpcAndWrecks(
            SubmarineType type,
            CharacterTeamType subTeam,
            CharacterTeamType playerTeam,
            bool expected)
        {
            Assert.Equal(expected, SubmarineBoundaryGuard.IsPlayerManagedTypeAndTeam(type, subTeam, playerTeam));
        }

        [Theory]
        [InlineData(true, "deconstructor", true)]
        [InlineData(true, "geneticresearchstation", false)]
        [InlineData(true, "op_researchterminal", false)]
        [InlineData(false, "deconstructor", false)]
        public void AutoDeconstructorTagMatch_MatchesDefaultDeconstructorOnly(bool isAutoDecon, string req, bool expected)
        {
            Assert.Equal(expected, Barotrauma.Items.Components.XeLinkerComponent.IsAutoDeconstructorTagMatch(isAutoDecon, new Identifier(req)));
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

        [Fact]
        public void SessionLifecycle_DeduplicatesAndRunsRegisteredRoundResets()
        {
            int count = 0;
            XeSessionLifecycle.ClearRegistrations();
            XeSessionLifecycle.RegisterRoundReset("test_reset", () => count++);
            XeSessionLifecycle.RegisterRoundReset("test_reset", () => count++);
            XeSessionLifecycle.RunRoundResets();
            Assert.Equal(1, count);
            XeSessionLifecycle.ClearRegistrations();
        }

        [Fact]
        public void DockTransferService_HandlesNullAndZeroTerminalSafely()
        {
            Assert.False(XeDockTransferService.HasDockedPartnerSub(0));
            Assert.Equal(0, XeDockTransferService.FindDockedPartnerSubs(null, null, out string firstName));
            Assert.Equal(string.Empty, firstName);
            var status = XeDockTransferService.InspectDockStatus(0, null);
            Assert.False(status.CanSync);
            Assert.Equal(0, status.PartnerCount);
        }

        [Fact]
        public void ItemAndMachinePolicies_HandleNullItemsSafely()
        {
            Assert.False(XenoEnergistics.Storage.XeItemPolicy.IsWorldEntityInteractable(null));
            Assert.True(Barotrauma.Items.Components.XeLinkerComponent.IsHiddenOrNonInteractable(null));
            Assert.False(Barotrauma.Items.Components.XeLinkerComponent.IsVanillaFabricator(null));
            Assert.False(Barotrauma.Items.Components.XeLinkerComponent.IsVanillaDeconstructor(null));
            Assert.False(Barotrauma.Items.Components.XeLinkerComponent.IsDisplayTarget(null));
            Assert.False(Barotrauma.Items.Components.XeLinkerComponent.IsPowerContainer(null));
            Assert.False(Barotrauma.Items.Components.XeLinkerComponent.MatchesPrefabOrVariant(null, "op_researchterminal".ToIdentifier()));
            var ids = new System.Collections.Generic.HashSet<Identifier>();
            Barotrauma.Items.Components.XeLinkerComponent.CollectPrefabAndVariantIds(null, ids);
            Assert.Empty(ids);
        }

        [Fact]
        public void EvaluateUnattendedContainerAccess_AllowsUnlockedAndPlainIdCard_BlocksJobEquippedAndInaccessible()
        {
            Assert.True(XePermissionGuard.EvaluateUnattendedContainerAccess(
                isAccessible: true,
                hasEquippedOrOtherRequirement: false,
                pickedRequirements: null));

            Assert.True(XePermissionGuard.EvaluateUnattendedContainerAccess(
                isAccessible: true,
                hasEquippedOrOtherRequirement: false,
                pickedRequirements: new (bool, IEnumerable<Identifier>?)[]
                {
                    (false, new[] { "idcard".ToIdentifier() })
                }));

            Assert.True(XePermissionGuard.EvaluateUnattendedContainerAccess(
                isAccessible: true,
                hasEquippedOrOtherRequirement: false,
                pickedRequirements: new (bool, IEnumerable<Identifier>?)[]
                {
                    (false, new[] { Tags.IdCardTag })
                }));

            // Job-specific tags must stay blocked for unattended automation.
            Assert.False(XePermissionGuard.EvaluateUnattendedContainerAccess(
                isAccessible: true,
                hasEquippedOrOtherRequirement: false,
                pickedRequirements: new (bool, IEnumerable<Identifier>?)[]
                {
                    (false, new[] { "id_medic".ToIdentifier() })
                }));
            Assert.False(XePermissionGuard.EvaluateUnattendedContainerAccess(
                isAccessible: true,
                hasEquippedOrOtherRequirement: false,
                pickedRequirements: new (bool, IEnumerable<Identifier>?)[]
                {
                    (false, new[] { "idcard".ToIdentifier(), "id_security".ToIdentifier() })
                }));
            Assert.False(XePermissionGuard.EvaluateUnattendedContainerAccess(
                isAccessible: true,
                hasEquippedOrOtherRequirement: false,
                pickedRequirements: new (bool, IEnumerable<Identifier>?)[]
                {
                    (false, new[] { "idcard".ToIdentifier() }),
                    (false, new[] { "id_captain".ToIdentifier() })
                }));

            // Equipped / inaccessible / requireEmpty / empty identifiers must stay blocked.
            Assert.False(XePermissionGuard.EvaluateUnattendedContainerAccess(
                isAccessible: true,
                hasEquippedOrOtherRequirement: true,
                pickedRequirements: null));
            Assert.False(XePermissionGuard.EvaluateUnattendedContainerAccess(
                isAccessible: false,
                hasEquippedOrOtherRequirement: false,
                pickedRequirements: new (bool, IEnumerable<Identifier>?)[]
                {
                    (false, new[] { "idcard".ToIdentifier() })
                }));
            Assert.False(XePermissionGuard.EvaluateUnattendedContainerAccess(
                isAccessible: true,
                hasEquippedOrOtherRequirement: false,
                pickedRequirements: new (bool, IEnumerable<Identifier>?)[]
                {
                    (true, new[] { "idcard".ToIdentifier() })
                }));
            Assert.False(XePermissionGuard.EvaluateUnattendedContainerAccess(
                isAccessible: true,
                hasEquippedOrOtherRequirement: false,
                pickedRequirements: new (bool, IEnumerable<Identifier>?)[]
                {
                    (false, Array.Empty<Identifier>())
                }));
            Assert.False(XePermissionGuard.CanAccessContainer(null, null));

            // Matrix for SP vs MP, manual actor vs unattended, and AllowLockedAutomation opt-in.
            Assert.False(XePermissionGuard.EvaluateCanAccessContainer(true, false, false, true, true, true));
            Assert.False(XePermissionGuard.EvaluateCanAccessContainer(true, true, true, false, true, true));
            Assert.True(XePermissionGuard.EvaluateCanAccessContainer(false, true, true, true, false, false));
            Assert.True(XePermissionGuard.EvaluateCanAccessContainer(true, true, false, false, false, false));
            Assert.False(XePermissionGuard.EvaluateCanAccessContainer(false, true, false, false, false, false));
            Assert.True(XePermissionGuard.EvaluateCanAccessContainer(false, true, false, false, false, true));
            Assert.True(XePermissionGuard.EvaluateCanAccessContainer(false, true, false, false, true, false));
        }
    }
}
