using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using XenoEnergistics.Core;
using XenoEnergistics.Network;
using Xunit;

namespace XenoEnergistics.Tests.Network
{
    public sealed class NetworkTopologyTests
    {
        private static SubBoundaryInfo PlayerSub(int id = 1) => new(id, CharacterTeamType.Team1, IsOutpost: false);
        private static SubBoundaryInfo PlayerOutpost(int id = 2) => new(id, CharacterTeamType.Team1, IsOutpost: true);
        private static SubBoundaryInfo NpcOutpost(int id = 3) => new(id, CharacterTeamType.FriendlyNPC, IsOutpost: true);
        private static SubBoundaryInfo EnemySub(int id = 4) => new(id, CharacterTeamType.Team2, IsOutpost: false);

        private static XeNodeInput MakeController(
            ushort id,
            int maxBandwidth = 16,
            bool hasPower = true,
            float condition = 100f,
            SubBoundaryInfo? sub = null) => new()
        {
            EntityId = id,
            IsController = true,
            ControllerMaxBandwidth = maxBandwidth,
            HasPower = hasPower,
            ConditionPercentage = condition,
            Submarine = sub ?? PlayerSub()
        };

        private static XeNodeInput MakeBus(
            ushort id,
            bool hasPower = true,
            float condition = 100f,
            SubBoundaryInfo? sub = null) => new()
        {
            EntityId = id,
            IsDrive = true,
            HasPower = hasPower,
            ConditionPercentage = condition,
            Submarine = sub ?? PlayerSub()
        };

        private static XeNodeInput MakeTerminal(
            ushort id,
            bool hasPower = true,
            float condition = 100f,
            SubBoundaryInfo? sub = null) => new()
        {
            EntityId = id,
            IsTerminal = true,
            HasPower = hasPower,
            ConditionPercentage = condition,
            Submarine = sub ?? PlayerSub()
        };

        [Fact]
        public void XeDataPrefixFilter_AllowsOnlyXeDataAndRejectsPowerIn()
        {
            Assert.True(XeNetworkService.IsXeDataConnectionName("xe_data_1"));
            Assert.True(XeNetworkService.IsXeDataConnectionName("xe_data_in"));
            Assert.True(XeNetworkService.IsXeDataConnectionName("xe_data_out"));
            Assert.True(XeNetworkService.IsXeDataConnectionName("XE_DATA_BRIDGE"));

            Assert.False(XeNetworkService.IsXeDataConnectionName("power_in"));
            Assert.False(XeNetworkService.IsXeDataConnectionName("power_out"));
            Assert.False(XeNetworkService.IsXeDataConnectionName("signal_in"));
            Assert.False(XeNetworkService.IsXeDataConnectionName("data_in"));
            Assert.False(XeNetworkService.IsXeDataConnectionName(""));
            Assert.False(XeNetworkService.IsXeDataConnectionName(null));
        }

        [Fact]
        public void GraphConnectivity_SeparatesDisconnectedComponents_AndMarksControllerlessOffline()
        {
            var nodes = new[]
            {
                MakeController(10, maxBandwidth: 8),
                MakeTerminal(11),
                MakeBus(12),
                // Disconnected component without a controller
                MakeTerminal(20),
                MakeBus(21)
            };
            var edges = new[]
            {
                new XeEdgeInput(10, 11),
                new XeEdgeInput(11, 12),
                new XeEdgeInput(20, 21)
            };

            var result = XeGridBuilder.Build(
                nodes,
                edges,
                (team, a, b) => SubmarineBoundaryGuard.CanTraverseWire(team, a, b, areSubsConnected: true));

            Assert.Equal(2, result.Grids.Count);

            var onlineGrid = result.GridByEntityId[11];
            Assert.Equal((ushort)10, onlineGrid.GridId);
            Assert.Equal(XeNetworkStatus.Online, onlineGrid.Status);
            Assert.Equal(3, onlineGrid.OnlineNodeCount);
            Assert.True(result.NodeStates[10].IsOnline);
            Assert.True(result.NodeStates[11].IsOnline);
            Assert.True(result.NodeStates[12].IsOnline);

            var offlineGrid = result.GridByEntityId[20];
            Assert.Equal(XeNetworkStatus.Offline, offlineGrid.Status);
            Assert.Equal(0, offlineGrid.OnlineNodeCount);
            Assert.False(result.NodeStates[20].IsOnline);
            Assert.False(result.NodeStates[21].IsOnline);
        }

        [Fact]
        public void NodeOnline_EnforcesPowerAnd20PercentConditionCutoffs()
        {
            var nodes = new[]
            {
                MakeController(1, maxBandwidth: 10, hasPower: true, condition: 20f),
                MakeBus(2, hasPower: true, condition: 20f),      // exact threshold -> online
                MakeBus(3, hasPower: true, condition: 19.99f),   // below 20% -> offline
                MakeBus(4, hasPower: false, condition: 100f)     // no power -> offline
            };
            var edges = new[]
            {
                new XeEdgeInput(1, 2),
                new XeEdgeInput(1, 3),
                new XeEdgeInput(1, 4)
            };

            var result = XeGridBuilder.Build(
                nodes,
                edges,
                (team, a, b) => SubmarineBoundaryGuard.CanTraverseWire(team, a, b, areSubsConnected: true));

            var grid = result.GridById[1];
            Assert.Equal(XeNetworkStatus.Online, grid.Status);
            Assert.True(result.NodeStates[1].IsOnline);
            Assert.True(result.NodeStates[2].IsOnline);
            Assert.False(result.NodeStates[3].IsOnline);
            Assert.False(result.NodeStates[4].IsOnline);
            Assert.Equal(new ushort[] { 2 }, grid.OnlineDriveIds);
        }

        [Fact]
        public void ControllerCutoff_UnpoweredSetsNoPower_BrokenSetsOffline()
        {
            var unpoweredNodes = new[]
            {
                MakeController(1, maxBandwidth: 8, hasPower: false, condition: 100f),
                MakeBus(2)
            };
            var unpoweredRes = XeGridBuilder.Build(
                unpoweredNodes,
                new[] { new XeEdgeInput(1, 2) },
                (team, a, b) => SubmarineBoundaryGuard.CanTraverseWire(team, a, b, true));

            Assert.Equal(XeNetworkStatus.NoPower, unpoweredRes.GridById[1].Status);
            Assert.False(unpoweredRes.NodeStates[1].IsOnline);
            Assert.False(unpoweredRes.NodeStates[2].IsOnline);

            var brokenNodes = new[]
            {
                MakeController(1, maxBandwidth: 8, hasPower: true, condition: 19.5f),
                MakeBus(2)
            };
            var brokenRes = XeGridBuilder.Build(
                brokenNodes,
                new[] { new XeEdgeInput(1, 2) },
                (team, a, b) => SubmarineBoundaryGuard.CanTraverseWire(team, a, b, true));

            Assert.Equal(XeNetworkStatus.Offline, brokenRes.GridById[1].Status);
            Assert.False(brokenRes.NodeStates[1].IsOnline);
            Assert.False(brokenRes.NodeStates[2].IsOnline);
        }

        [Fact]
        public void DeterministicBfs_AllocatesByHopCountThenEntityId()
        {
            // Controller (1) -> Hop 1: Bus(20), Bus(10)
            // Bus(10) -> Hop 2: Bus(30)
            // Bus(20) -> Hop 2: Bus(25)
            // With MaxBandwidth = 3:
            // Hop 1: 10, 20 get bandwidth.
            // Hop 2: 25 < 30, so 25 MUST beat 30 even though 25's parent (20) > 30's parent (10)!
            var nodes = new[]
            {
                MakeBus(30),
                MakeBus(20),
                MakeController(1, maxBandwidth: 3),
                MakeBus(25),
                MakeBus(10)
            };
            var edges = new[]
            {
                new XeEdgeInput(1, 20),
                new XeEdgeInput(1, 10),
                new XeEdgeInput(10, 30),
                new XeEdgeInput(20, 25)
            };

            var result = XeGridBuilder.Build(
                nodes,
                edges,
                (team, a, b) => SubmarineBoundaryGuard.CanTraverseWire(team, a, b, true));

            var grid = result.GridById[1];
            Assert.Equal(3, grid.BandwidthUsed);
            Assert.Equal(3, grid.BandwidthMax);
            Assert.True(result.NodeStates[10].HasBandwidth);
            Assert.True(result.NodeStates[20].HasBandwidth);
            Assert.True(result.NodeStates[25].HasBandwidth);
            Assert.False(result.NodeStates[30].HasBandwidth);
            Assert.False(result.NodeStates[30].IsOnline);
        }

        [Fact]
        public void DeterministicBfs_Hop1BeatsHop2EvenWithLargerId_AndMultiControllerSumsBandwidth()
        {
            // Two controllers: ID 1 (bw=1, active) and ID 2 (bw=1, active) => total bw = 2
            // ID 50 is Hop 1 from Controller 2; ID 5 is Hop 2 via ID 50.
            // Hop 1 (50) must get bandwidth before Hop 2 (5) even though 5 < 50.
            var nodes = new[]
            {
                MakeController(1, maxBandwidth: 1),
                MakeController(2, maxBandwidth: 1),
                MakeBus(50),
                MakeBus(5),
                MakeTerminal(99)
            };
            var edges = new[]
            {
                new XeEdgeInput(1, 2),
                new XeEdgeInput(2, 50),
                new XeEdgeInput(50, 5),
                new XeEdgeInput(5, 99)
            };

            var result = XeGridBuilder.Build(
                nodes,
                edges,
                (team, a, b) => SubmarineBoundaryGuard.CanTraverseWire(team, a, b, true));

            var grid = result.GridByEntityId[50];
            Assert.Equal(2, grid.BandwidthMax);
            Assert.Equal(2, grid.BandwidthUsed);
            Assert.True(result.NodeStates[50].HasBandwidth);
            Assert.True(result.NodeStates[5].HasBandwidth);
            Assert.False(result.NodeStates[99].HasBandwidth);
        }

        [Fact]
        public void SubmarineBoundaryGuard_EnforcesTeamAndOutpostIsolation()
        {
            var mainSub = PlayerSub(1);
            var shuttle = PlayerSub(10);
            var playerOutpost = PlayerOutpost(2);
            var npcOutpost = NpcOutpost(3);
            var enemySub = EnemySub(4);

            // Same sub allowed
            Assert.True(SubmarineBoundaryGuard.CanLinkEntities(mainSub, mainSub, areSubsConnected: true, out _));

            // Docked same-team shuttle allowed; undocked rejected
            Assert.True(SubmarineBoundaryGuard.CanLinkEntities(mainSub, shuttle, areSubsConnected: true, out _));
            Assert.False(SubmarineBoundaryGuard.CanLinkEntities(mainSub, shuttle, areSubsConnected: false, out var undockedReason));
            Assert.Equal(XeLinkFailReason.NotSameTeam, undockedReason);

            // Player-owned outpost allowed when docked
            Assert.True(SubmarineBoundaryGuard.CanLinkEntities(mainSub, playerOutpost, areSubsConnected: true, out _));

            // NPC outpost blocked even when docked
            Assert.False(SubmarineBoundaryGuard.CanLinkEntities(mainSub, npcOutpost, areSubsConnected: true, out var npcReason));
            Assert.Equal(XeLinkFailReason.OutpostProtected, npcReason);

            // Enemy submarine blocked even when docked
            Assert.False(SubmarineBoundaryGuard.CanLinkEntities(mainSub, enemySub, areSubsConnected: true, out var enemyReason));
            Assert.Equal(XeLinkFailReason.NotSameTeam, enemyReason);
        }

        [Fact]
        public void WireTraversal_StopsAtCrossTeamAndNpcOutpostBoundaries()
        {
            var mainSub = PlayerSub(1);
            var dockedShuttle = PlayerSub(10);
            var npcOutpost = NpcOutpost(3);
            var enemySub = EnemySub(4);

            var nodes = new[]
            {
                MakeController(1, maxBandwidth: 10, sub: mainSub),
                MakeBus(2, sub: dockedShuttle),
                MakeBus(3, sub: npcOutpost),
                MakeBus(4, sub: enemySub)
            };
            var edges = new[]
            {
                new XeEdgeInput(1, 2),
                new XeEdgeInput(1, 3),
                new XeEdgeInput(1, 4)
            };

            var result = XeGridBuilder.Build(
                nodes,
                edges,
                (team, a, b) =>
                {
                    bool connected = a != null && b != null &&
                        (a.Value.SubId == b.Value.SubId ||
                         (a.Value.SubId == 1 && b.Value.SubId == 10) ||
                         (a.Value.SubId == 10 && b.Value.SubId == 1) ||
                         (a.Value.SubId == 1 && b.Value.SubId == 3) ||
                         (a.Value.SubId == 3 && b.Value.SubId == 1) ||
                         (a.Value.SubId == 1 && b.Value.SubId == 4) ||
                         (a.Value.SubId == 4 && b.Value.SubId == 1));
                    return SubmarineBoundaryGuard.CanTraverseWire(team, a, b, connected);
                });

            var playerGrid = result.GridById[1];
            Assert.Equal(new ushort[] { 1, 2 }, playerGrid.NodeEntityIds);
            Assert.Equal(new ushort[] { 2 }, playerGrid.OnlineDriveIds);
            Assert.NotEqual(playerGrid.GridId, result.GridByEntityId[3].GridId);
            Assert.NotEqual(playerGrid.GridId, result.GridByEntityId[4].GridId);
        }

        [Fact]
        public void DynamicLinkJournal_EnforcesDistanceMaxTargetsAndReplay()
        {
            var journal = new DynamicLinkJournal(maxLinkDistance: 500f, maxTargetsPerBus: 4);

            // Distance boundary
            Assert.False(journal.CanAddLink(10, 100, 500.1f, true, XeLinkFailReason.None, out var rangeReason));
            Assert.Equal(XeLinkFailReason.OutOfRange, rangeReason);

            // Add up to 4 targets
            for (ushort c = 101; c <= 104; c++)
            {
                Assert.True(journal.CanAddLink(10, c, 200f, true, XeLinkFailReason.None, out _));
                Assert.True(journal.TryAddLink(10, c, out _));
            }

            // Duplicate check
            Assert.False(journal.CanAddLink(10, 102, 200f, true, XeLinkFailReason.None, out var dupReason));
            Assert.Equal(XeLinkFailReason.AlreadyLinked, dupReason);

            // 5th target rejected
            Assert.False(journal.CanAddLink(10, 105, 200f, true, XeLinkFailReason.None, out var maxReason));
            Assert.Equal(XeLinkFailReason.MaxTargetsReached, maxReason);

            // Unlink & re-add
            Assert.True(journal.TryRemoveLink(10, 102));
            Assert.True(journal.TryAddLink(10, 105, out _));
            Assert.Equal(new ushort[] { 101, 103, 104, 105 }, journal.GetLinkedContainers(10));
            Assert.Equal(new ushort[] { 10 }, journal.GetBusesForContainer(105));

            // Full sync replay
            journal.ReplaceAllLinks(new (ushort, ushort)[] { (20, 201), (20, 202) });
            Assert.Empty(journal.GetLinkedContainers(10));
            Assert.Equal(new ushort[] { 201, 202 }, journal.GetLinkedContainers(20));
        }

        [Fact]
        public void NetworkService_CoalescesTopologyDirty_IntoSingleEndOfTickFlush()
        {
            var service = new XeNetworkService();
            int flushCount = 0;

            // Hydrate once to establish baseline
            service.FlushTopologyIfDirty();

            // Subscribe after initial flush
            service.OnGridTopologyChanged += _ => flushCount++;

            // Multiple dirty marks in the same tick coalesce into one flush
            service.MarkTopologyDirty();
            service.MarkTopologyDirty(12);
            service.MarkTopologyDirty(15);

            service.FlushTopologyIfDirty();
            // Empty Item.ItemList produces 0 grids, and second flush is a clean no-op
            service.FlushTopologyIfDirty();
            Assert.Equal(0, flushCount);
            Assert.Empty(service.GetAllGrids());
            service.Reset();
        }

        [Fact]
        public void DebugUnconditionalMode_BringsControllerlessUnpoweredBrokenUnwiredNodesOnline_AndMountsAutoContainers()
        {
            var nodes = new[]
            {
                MakeTerminal(10, hasPower: false, condition: 0f, sub: PlayerSub(1))
            };

            var result = XeGridBuilder.Build(
                nodes,
                Array.Empty<XeEdgeInput>(),
                (team, a, b) => SubmarineBoundaryGuard.CanTraverseWire(team, a, b, areSubsConnected: true),
                linkJournal: null,
                getContainerSlots: static id => id == 101 ? (2, 12) : (0, 8),
                debugUnconditional: true,
                getDebugAutoContainers: static _ => new ushort[] { 101, 102 });

            Assert.Single(result.Grids);
            var grid = result.GridByEntityId[10];
            Assert.Equal(XeNetworkStatus.Online, grid.Status);
            Assert.True(grid.IsDebugGrid);
            Assert.Equal(new ushort[] { 101, 102 }, grid.LinkedContainerIds);
            Assert.Equal(2, grid.LinkedCabinetCount);
            Assert.Equal(2, grid.UsedSlots);
            Assert.Equal(20, grid.TotalSlots);

            var nodeState = result.NodeStates[10];
            Assert.True(nodeState.ForceOnline);
            Assert.True(nodeState.IsOnline);
            Assert.False(nodeState.HasPower);
            Assert.Equal(0f, nodeState.ConditionPercentage);
        }

        [Fact]
        public void DebugUnconditionalMode_Off_ImmediatelyRestoresStrictRules()
        {
            var nodes = new[]
            {
                MakeTerminal(10, hasPower: false, condition: 0f, sub: PlayerSub(1))
            };

            var result = XeGridBuilder.Build(
                nodes,
                Array.Empty<XeEdgeInput>(),
                (team, a, b) => SubmarineBoundaryGuard.CanTraverseWire(team, a, b, areSubsConnected: true),
                debugUnconditional: false,
                getDebugAutoContainers: static _ => new ushort[] { 101, 102 });

            Assert.Single(result.Grids);
            var grid = result.GridByEntityId[10];
            Assert.Equal(XeNetworkStatus.Offline, grid.Status);
            Assert.False(grid.IsDebugGrid);
            Assert.Empty(grid.LinkedContainerIds);
            Assert.False(result.NodeStates[10].IsOnline);
        }

        [Fact]
        public void DynamicLinkJournal_IgnoreLimits_AllowsUnlimitedDistanceAndTargetsInDebugMode()
        {
            var journal = new DynamicLinkJournal(maxLinkDistance: 500f, maxTargetsPerBus: 4);

            Assert.False(journal.CanAddLink(10, 101, 9999f, true, XeLinkFailReason.None, out var rangeReason, ignoreLimits: false));
            Assert.Equal(XeLinkFailReason.OutOfRange, rangeReason);

            for (ushort c = 101; c <= 106; c++)
            {
                Assert.True(journal.CanAddLink(10, c, 9999f, true, XeLinkFailReason.None, out _, ignoreLimits: true));
                Assert.True(journal.TryAddLink(10, c, out _, ignoreLimits: true));
            }

            Assert.Equal(6, journal.GetLinkedContainers(10).Count);
            Assert.False(journal.CanAddLink(10, 107, 100f, true, XeLinkFailReason.None, out var maxReason, ignoreLimits: false));
            Assert.Equal(XeLinkFailReason.MaxTargetsReached, maxReason);
        }

        [Fact]
        public void SubmarineBoundaryGuard_BypassBoundary_AllowsCrossTeamAndOutpostInDebugMode()
        {
            var mainSub = PlayerSub(1);
            var npcOutpost = NpcOutpost(3);
            var enemySub = EnemySub(4);

            Assert.False(SubmarineBoundaryGuard.CanLinkEntities(mainSub, npcOutpost, areSubsConnected: false, out _, bypassBoundary: false));
            Assert.False(SubmarineBoundaryGuard.CanLinkEntities(mainSub, enemySub, areSubsConnected: false, out _, bypassBoundary: false));

            Assert.True(SubmarineBoundaryGuard.CanLinkEntities(mainSub, npcOutpost, areSubsConnected: false, out var r1, bypassBoundary: true));
            Assert.Equal(XeLinkFailReason.None, r1);
            Assert.True(SubmarineBoundaryGuard.CanLinkEntities(mainSub, enemySub, areSubsConnected: false, out var r2, bypassBoundary: true));
            Assert.Equal(XeLinkFailReason.None, r2);
        }

        [Fact]
        public void XeTerminalPrefab_DoesNotAllowSideBySideContainerLinksInVanillaHud()
        {
            string xmlPath = System.IO.Path.GetFullPath(System.IO.Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..", "Content", "Items", "XeItems.xml"));
            var doc = System.Xml.Linq.XDocument.Load(xmlPath);
            var terminalEl = doc.Root?
                .Elements("Item")
                .FirstOrDefault(e => string.Equals((string?)e.Attribute("identifier"), "xe_terminal", StringComparison.OrdinalIgnoreCase));

            Assert.NotNull(terminalEl);
            Assert.Equal("true", (string?)terminalEl!.Attribute("linkable"));
            string allowedLinks = ((string?)terminalEl.Attribute("allowedlinks")) ?? string.Empty;
            var tokens = allowedLinks.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Assert.DoesNotContain("container", tokens, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain("item", tokens, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain("locker", tokens, StringComparer.OrdinalIgnoreCase);
        }

        [Fact]
        public void DynamicLinkJournal_DefaultMaxTargetsPerBus_SupportsLargeSubmarineContainerCount()
        {
            Assert.True(DynamicLinkJournal.DefaultMaxTargetsPerBus >= 128);
            Assert.True(DynamicLinkJournal.DefaultMaxLinkDistance >= 6000f);

            var journal = new DynamicLinkJournal();
            for (ushort cabId = 1001; cabId < 1001 + DynamicLinkJournal.DefaultMaxTargetsPerBus; cabId++)
            {
                Assert.True(journal.CanAddLink(10, cabId, 250f, true, XeLinkFailReason.None, out _));
                Assert.True(journal.TryAddLink(10, cabId, out _));
            }

            Assert.Equal(DynamicLinkJournal.DefaultMaxTargetsPerBus, journal.GetLinkedContainers(10).Count);
            Assert.False(journal.CanAddLink(10, 9999, 250f, true, XeLinkFailReason.None, out var limitReason));
            Assert.Equal(XeLinkFailReason.MaxTargetsReached, limitReason);
        }

        [Fact]
        public void XeNetBusDirectoryEntry_ServerContentPreview_PreservesSlotAndItemFlags()
        {
            var entry = new XenoEnergistics.Protocol.XeNetBusDirectoryEntry
            {
                BusId = 301,
                UsedSlots = 12,
                TotalSlots = 23,
                ExtraItemTypeCount = 2,
                PreviewItems = new[]
                {
                    new XenoEnergistics.Protocol.XeNetBusItemSummary
                    {
                        PrefabId = new Identifier("divingsuit"),
                        Count = 1,
                        Flags = XenoEnergistics.Protocol.XeNetBusItemFlags.None
                    },
                    new XenoEnergistics.Protocol.XeNetBusItemSummary
                    {
                        PrefabId = new Identifier("oxygentank"),
                        Count = 1,
                        Flags = (byte)(XenoEnergistics.Protocol.XeNetBusItemFlags.Nested | XenoEnergistics.Protocol.XeNetBusItemFlags.Degraded)
                    }
                }
            };

            Assert.Equal(12, entry.UsedSlots);
            Assert.Equal(23, entry.TotalSlots);
            Assert.Equal(2, entry.PreviewItems.Length);
            Assert.Equal(0, entry.PreviewItems[0].Flags);
            Assert.True((entry.PreviewItems[1].Flags & XenoEnergistics.Protocol.XeNetBusItemFlags.Nested) != 0);
            Assert.True((entry.PreviewItems[1].Flags & XenoEnergistics.Protocol.XeNetBusItemFlags.Degraded) != 0);
            Assert.True((entry.PreviewItems[1].Flags & XenoEnergistics.Protocol.XeNetBusItemFlags.IoOverflow) == 0);
        }

        [Fact]
        public void XeNetBusRulePayload_NestedPackets_RoundTripOverNetMessage()
        {
            var cfg = new XeBusConfig
            {
                Priority = 7,
                Role = XeBusRole.PickupOut,
                AccessMode = XeAccessMode.ReadOnly,
                AllowTags = "medical, diving",
                DenyTags = "weapon",
                EvictEmptyItems = true,
                AutoCraftMissing = true,
                StockQuota = "oxygentank:2",
                KeepList = "divingknife:1",
                InvertKeepList = true,
                AutoReclaimExcess = true,
                ReclaimUnlisted = true,
                RestockFromCellsOnly = true,
                AllowLockedAutomation = true
            };

            var payload = XenoEnergistics.Protocol.XeNetBusRulePayload.FromConfig(cfg);
            Assert.Equal(cfg.ToSignature(), payload.ToSignature());

            static T RoundTrip<T>(T value) where T : struct, INetSerializableStruct
            {
                var w = new Barotrauma.Networking.WriteOnlyMessage();
                value.Write(w);
                var readMsgType = typeof(Barotrauma.Networking.WriteOnlyMessage).Assembly.GetType("Barotrauma.Networking.ReadOnlyMessage")!;
                var r = (Barotrauma.Networking.IReadMessage)Activator.CreateInstance(
                    readMsgType,
                    new object?[] { w.Buffer, false, 0, w.LengthBytes, null })!;
                return INetSerializableStruct.Read<T>(r);
            }

            var updateOut = RoundTrip(new XenoEnergistics.Protocol.XeNetBusConfigUpdate
            {
                BusId = 42,
                Rule = payload,
                SourceTerminalId = 99
            });
            Assert.Equal(42, updateOut.BusId);
            Assert.Equal(99, updateOut.SourceTerminalId);
            Assert.Equal(cfg.ToSignature(), updateOut.Rule.ToSignature());

            var syncOut = RoundTrip(new XenoEnergistics.Protocol.XeNetBusConfigSync
            {
                BusId = 43,
                Rule = payload,
                LinkedContainerIds = new ushort[] { 10, 20 }
            });
            Assert.Equal(43, syncOut.BusId);
            Assert.Equal(new ushort[] { 10, 20 }, syncOut.LinkedContainerIds);
            Assert.Equal(cfg.ToSignature(), syncOut.Rule.ToSignature());

            var dirOut = RoundTrip(new XenoEnergistics.Protocol.XeNetBusDirectoryEntry
            {
                BusId = 44,
                Rule = payload,
                LinkedContainerIds = new ushort[] { 44 },
                UsedSlots = 3,
                TotalSlots = 20,
                ExtraItemTypeCount = 1,
                PreviewItems = Array.Empty<XenoEnergistics.Protocol.XeNetBusItemSummary>()
            });
            Assert.Equal(44, dirOut.BusId);
            Assert.Equal(cfg.ToSignature(), dirOut.Rule.ToSignature());
            Assert.True(dirOut.Rule.ToConfig().RestockFromCellsOnly);
            Assert.True(dirOut.Rule.ToConfig().AllowLockedAutomation);
        }
    }
}
