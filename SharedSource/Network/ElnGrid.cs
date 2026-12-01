using System;
using System.Collections.Generic;
using Barotrauma;
using ELN.Core;

namespace ELN.Network
{
    public sealed class ElnNodeInput
    {
        public ushort EntityId { get; init; }
        public bool IsController { get; init; }
        public bool IsStorageBus { get; init; }
        public bool IsTerminal { get; init; }
        public bool IsDrive { get; init; }
        public bool IsAutoAssembler { get; init; }
        public bool IsWirelessAp { get; init; }
        public bool IsWirelessBridge { get; init; }
        public bool IsPowerHub { get; init; }
        public int ControllerMaxBandwidth { get; init; }
        public string AdminIdTags { get; init; } = string.Empty;
        public string CraftIdTags { get; init; } = string.Empty;
        public bool HasPower { get; init; }
        public float ConditionPercentage { get; init; }
        public SubBoundaryInfo? Submarine { get; init; }
    }

    public readonly record struct ElnEdgeInput(ushort NodeA, ushort NodeB);

    public sealed class ElnNodeRuntimeState
    {
        public ushort EntityId { get; init; }
        public ushort GridId { get; init; }
        public int HopDistance { get; init; }
        public bool HasPower { get; init; }
        public float ConditionPercentage { get; init; }
        public bool HasBandwidth { get; init; }
        public bool ForceOnline { get; init; }
        public bool IsOnline => ForceOnline || (HasPower && ConditionPercentage >= ElnGridBuilder.MinConditionPercentage && HasBandwidth);
    }

    public sealed class ElnTopologyBuildResult
    {
        public IReadOnlyList<ElnGridSnapshot> Grids { get; init; } = Array.Empty<ElnGridSnapshot>();
        public IReadOnlyDictionary<ushort, ElnGridSnapshot> GridById { get; init; } = new Dictionary<ushort, ElnGridSnapshot>();
        public IReadOnlyDictionary<ushort, ElnGridSnapshot> GridByEntityId { get; init; } = new Dictionary<ushort, ElnGridSnapshot>();
        public IReadOnlyDictionary<ushort, ElnNodeRuntimeState> NodeStates { get; init; } = new Dictionary<ushort, ElnNodeRuntimeState>();
    }

    /// <summary>
    /// Pure deterministic ELN topology solver: partitions wire graphs respecting SubmarineBoundaryGuard,
    /// runs multi-source BFS from active controllers (tie-breaking by Entity.ID), and computes bandwidth/online states.
    /// </summary>
    public static class ElnGridBuilder
    {
        public const float MinConditionPercentage = 20f;

        public static ElnTopologyBuildResult Build(
            IReadOnlyList<ElnNodeInput> nodes,
            IReadOnlyList<ElnEdgeInput> edges,
            Func<CharacterTeamType, SubBoundaryInfo?, SubBoundaryInfo?, bool> canTraverseSubmarine,
            DynamicLinkJournal? linkJournal = null,
            Func<ushort, (int UsedSlots, int TotalSlots)>? getContainerSlots = null,
            bool debugUnconditional = false,
            Func<IReadOnlyList<ElnNodeInput>, IReadOnlyList<ushort>>? getDebugAutoContainers = null,
            Func<ushort, bool>? isVanillaFabricator = null,
            Func<ushort, bool>? isVanillaDeconstructor = null,
            Func<IReadOnlyList<ElnNodeInput>, IReadOnlyList<ushort>>? getDebugAutoFabricators = null,
            Func<IReadOnlyList<ElnNodeInput>, IReadOnlyList<ushort>>? getDebugAutoDeconstructors = null,
            Func<IReadOnlyList<ElnNodeInput>, IReadOnlyList<ushort>>? getNormalAutoFabricators = null,
            Func<IReadOnlyList<ElnNodeInput>, IReadOnlyList<ushort>>? getNormalAutoDeconstructors = null,
            Func<IReadOnlyList<ElnNodeInput>, IReadOnlyList<ushort>>? getNormalAutoContainers = null)
        {
            if (nodes == null || nodes.Count == 0)
            {
                return new ElnTopologyBuildResult();
            }

            var nodeById = new Dictionary<ushort, ElnNodeInput>(nodes.Count);
            var sortedNodes = new List<ElnNodeInput>(nodes.Count);
            for (int i = 0; i < nodes.Count; i++)
            {
                var n = nodes[i];
                if (n != null && n.EntityId != 0 && nodeById.TryAdd(n.EntityId, n))
                {
                    sortedNodes.Add(n);
                }
            }

            sortedNodes.Sort(static (a, b) => a.EntityId.CompareTo(b.EntityId));

            if (debugUnconditional)
            {
                return BuildDebugUnconditional(
                    sortedNodes,
                    canTraverseSubmarine,
                    linkJournal,
                    getContainerSlots,
                    getDebugAutoContainers,
                    isVanillaFabricator,
                    isVanillaDeconstructor,
                    getDebugAutoFabricators,
                    getDebugAutoDeconstructors);
            }

            var adjacency = new Dictionary<ushort, List<ushort>>(sortedNodes.Count);
            foreach (var n in sortedNodes)
            {
                adjacency[n.EntityId] = new List<ushort>();
            }

            if (edges != null)
            {
                foreach (var edge in edges)
                {
                    if (edge.NodeA == edge.NodeB) { continue; }
                    if (!nodeById.ContainsKey(edge.NodeA) || !nodeById.ContainsKey(edge.NodeB)) { continue; }

                    var adjA = adjacency[edge.NodeA];
                    if (!adjA.Contains(edge.NodeB)) { adjA.Add(edge.NodeB); }

                    var adjB = adjacency[edge.NodeB];
                    if (!adjB.Contains(edge.NodeA)) { adjB.Add(edge.NodeA); }
                }
            }

            foreach (var list in adjacency.Values)
            {
                list.Sort();
            }

            // Seed controllers first (sorted by EntityId) so controllers always establish the grid's TeamID.
            var seedOrder = new List<ElnNodeInput>(sortedNodes.Count);
            for (int i = 0; i < sortedNodes.Count; i++)
            {
                if (sortedNodes[i].IsController) { seedOrder.Add(sortedNodes[i]); }
            }
            for (int i = 0; i < sortedNodes.Count; i++)
            {
                if (!sortedNodes[i].IsController) { seedOrder.Add(sortedNodes[i]); }
            }

            var visited = new HashSet<ushort>();
            var grids = new List<ElnGridSnapshot>();
            var gridById = new Dictionary<ushort, ElnGridSnapshot>();
            var gridByEntityId = new Dictionary<ushort, ElnGridSnapshot>();
            var nodeStates = new Dictionary<ushort, ElnNodeRuntimeState>(sortedNodes.Count);

            foreach (var seed in seedOrder)
            {
                if (!visited.Add(seed.EntityId)) { continue; }

                var gridTeam = seed.Submarine?.TeamId ?? CharacterTeamType.None;
                var componentNodes = new List<ElnNodeInput>();
                var componentQueue = new Queue<ElnNodeInput>();
                componentQueue.Enqueue(seed);

                while (componentQueue.Count > 0)
                {
                    var current = componentQueue.Dequeue();
                    componentNodes.Add(current);

                    var neighbors = adjacency[current.EntityId];
                    for (int i = 0; i < neighbors.Count; i++)
                    {
                        ushort nextId = neighbors[i];
                        if (visited.Contains(nextId)) { continue; }

                        var nextNode = nodeById[nextId];
                        if (!canTraverseSubmarine(gridTeam, current.Submarine, nextNode.Submarine))
                        {
                            continue;
                        }

                        if (visited.Add(nextId))
                        {
                            componentQueue.Enqueue(nextNode);
                        }
                    }
                }

                componentNodes.Sort(static (a, b) => a.EntityId.CompareTo(b.EntityId));
                var snapshot = BuildComponentGrid(
                    componentNodes,
                    adjacency,
                    gridTeam,
                    canTraverseSubmarine,
                    linkJournal,
                    getContainerSlots,
                    nodeStates,
                    isVanillaFabricator,
                    isVanillaDeconstructor,
                    getNormalAutoFabricators,
                    getNormalAutoDeconstructors,
                    getNormalAutoContainers);

                grids.Add(snapshot);
                gridById[snapshot.GridId] = snapshot;
                for (int i = 0; i < componentNodes.Count; i++)
                {
                    gridByEntityId[componentNodes[i].EntityId] = snapshot;
                }
            }

            grids.Sort(static (a, b) => a.GridId.CompareTo(b.GridId));

            return new ElnTopologyBuildResult
            {
                Grids = grids,
                GridById = gridById,
                GridByEntityId = gridByEntityId,
                NodeStates = nodeStates
            };
        }

        private static ElnGridSnapshot BuildComponentGrid(
            List<ElnNodeInput> componentNodes,
            Dictionary<ushort, List<ushort>> adjacency,
            CharacterTeamType gridTeam,
            Func<CharacterTeamType, SubBoundaryInfo?, SubBoundaryInfo?, bool> canTraverseSubmarine,
            DynamicLinkJournal? linkJournal,
            Func<ushort, (int UsedSlots, int TotalSlots)>? getContainerSlots,
            Dictionary<ushort, ElnNodeRuntimeState> outNodeStates,
            Func<ushort, bool>? isVanillaFabricator = null,
            Func<ushort, bool>? isVanillaDeconstructor = null,
            Func<IReadOnlyList<ElnNodeInput>, IReadOnlyList<ushort>>? getNormalAutoFabricators = null,
            Func<IReadOnlyList<ElnNodeInput>, IReadOnlyList<ushort>>? getNormalAutoDeconstructors = null,
            Func<IReadOnlyList<ElnNodeInput>, IReadOnlyList<ushort>>? getNormalAutoContainers = null)
        {
            var componentSet = new HashSet<ushort>(componentNodes.Count);
            var nodeById = new Dictionary<ushort, ElnNodeInput>(componentNodes.Count);
            var controllers = new List<ElnNodeInput>();
            var activeControllers = new List<ElnNodeInput>();
            int bandwidthMax = 0;

            for (int i = 0; i < componentNodes.Count; i++)
            {
                var n = componentNodes[i];
                componentSet.Add(n.EntityId);
                nodeById[n.EntityId] = n;

                if (n.IsController)
                {
                    controllers.Add(n);
                    if (n.HasPower && n.ConditionPercentage >= MinConditionPercentage)
                    {
                        activeControllers.Add(n);
                        bandwidthMax += Math.Max(0, n.ControllerMaxBandwidth);
                    }
                }
            }

            ushort controllerId = activeControllers.Count > 0
                ? activeControllers[0].EntityId
                : (controllers.Count > 0 ? controllers[0].EntityId : (ushort)0);

            ushort gridId = controllerId != 0 ? controllerId : componentNodes[0].EntityId;

            ElnNetworkStatus status;
            if (controllers.Count == 0)
            {
                status = ElnNetworkStatus.Offline;
            }
            else if (activeControllers.Count == 0)
            {
                bool anyUnpoweredHealthy = false;
                for (int i = 0; i < controllers.Count; i++)
                {
                    if (controllers[i].ConditionPercentage >= MinConditionPercentage && !controllers[i].HasPower)
                    {
                        anyUnpoweredHealthy = true;
                        break;
                    }
                }
                status = anyUnpoweredHealthy ? ElnNetworkStatus.NoPower : ElnNetworkStatus.Offline;
            }
            else if (bandwidthMax <= 0)
            {
                status = ElnNetworkStatus.NoBandwidth;
            }
            else
            {
                status = ElnNetworkStatus.Online;
            }

            // Compute minimum hop distances from active controllers via deterministic BFS.
            var hopByNode = new Dictionary<ushort, int>(componentNodes.Count);
            if (activeControllers.Count > 0)
            {
                var bfsQueue = new Queue<ushort>();
                for (int i = 0; i < activeControllers.Count; i++)
                {
                    var ctrlId = activeControllers[i].EntityId;
                    hopByNode[ctrlId] = 0;
                    bfsQueue.Enqueue(ctrlId);
                }

                while (bfsQueue.Count > 0)
                {
                    ushort currentId = bfsQueue.Dequeue();
                    int nextHop = hopByNode[currentId] + 1;
                    var currentNode = nodeById[currentId];
                    var neighbors = adjacency[currentId];

                    for (int i = 0; i < neighbors.Count; i++)
                    {
                        ushort nextId = neighbors[i];
                        if (!componentSet.Contains(nextId) || hopByNode.ContainsKey(nextId)) { continue; }
                        var nextNode = nodeById[nextId];
                        if (!canTraverseSubmarine(gridTeam, currentNode.Submarine, nextNode.Submarine)) { continue; }

                        hopByNode[nextId] = nextHop;
                        bfsQueue.Enqueue(nextId);
                    }
                }
            }

            // Allocate bandwidth to non-controller nodes ordered deterministically by (HopDistance, Entity.ID).
            var nonControllers = new List<ElnNodeInput>();
            for (int i = 0; i < componentNodes.Count; i++)
            {
                var n = componentNodes[i];
                if (!n.IsController)
                {
                    nonControllers.Add(n);
                }
            }

            nonControllers.Sort((a, b) =>
            {
                int hopA = hopByNode.TryGetValue(a.EntityId, out int ha) ? ha : int.MaxValue;
                int hopB = hopByNode.TryGetValue(b.EntityId, out int hb) ? hb : int.MaxValue;
                int cmp = hopA.CompareTo(hopB);
                return cmp != 0 ? cmp : a.EntityId.CompareTo(b.EntityId);
            });

            var hasBandwidthMap = new Dictionary<ushort, bool>(componentNodes.Count);
            for (int i = 0; i < controllers.Count; i++)
            {
                var c = controllers[i];
                bool ctrlActive = c.HasPower && c.ConditionPercentage >= MinConditionPercentage && bandwidthMax > 0;
                hasBandwidthMap[c.EntityId] = ctrlActive;
            }

            int bandwidthUsed = 0;
            for (int i = 0; i < nonControllers.Count; i++)
            {
                var n = nonControllers[i];
                bool reachable = hopByNode.ContainsKey(n.EntityId);
                bool hasBw = reachable && bandwidthUsed < bandwidthMax;
                if (hasBw)
                {
                    bandwidthUsed++;
                }
                hasBandwidthMap[n.EntityId] = hasBw;
            }

            var nodeIds = new ushort[componentNodes.Count];
            var onlineControllerIds = new List<ushort>();
            var onlineBusIds = new List<ushort>();
            var onlineDriveIds = new List<ushort>();
            var onlineAssemblerIds = new List<ushort>();
            var onlineWirelessApIds = new List<ushort>();
            var onlineWirelessBridgeIds = new List<ushort>();
            var onlinePowerHubIds = new List<ushort>();
            var adminTagList = new List<string>();
            var craftTagList = new List<string>();
            int onlineNodeCount = 0;

            for (int i = 0; i < componentNodes.Count; i++)
            {
                var n = componentNodes[i];
                nodeIds[i] = n.EntityId;
                int hop = hopByNode.TryGetValue(n.EntityId, out int h) ? h : int.MaxValue;
                bool hasBw = hasBandwidthMap.TryGetValue(n.EntityId, out bool bw) && bw;

                var state = new ElnNodeRuntimeState
                {
                    EntityId = n.EntityId,
                    GridId = gridId,
                    HopDistance = hop,
                    HasPower = n.HasPower,
                    ConditionPercentage = n.ConditionPercentage,
                    HasBandwidth = hasBw
                };
                outNodeStates[n.EntityId] = state;

                if (state.IsOnline)
                {
                    onlineNodeCount++;
                    if (n.IsController)
                    {
                        onlineControllerIds.Add(n.EntityId);
                        if (!string.IsNullOrWhiteSpace(n.AdminIdTags)) { adminTagList.Add(n.AdminIdTags); }
                        if (!string.IsNullOrWhiteSpace(n.CraftIdTags)) { craftTagList.Add(n.CraftIdTags); }
                    }
                    if (n.IsStorageBus)
                    {
                        onlineBusIds.Add(n.EntityId);
                    }
                    if (n.IsDrive)
                    {
                        onlineDriveIds.Add(n.EntityId);
                    }
                    if (n.IsAutoAssembler)
                    {
                        onlineAssemblerIds.Add(n.EntityId);
                    }
                    if (n.IsWirelessAp)
                    {
                        onlineWirelessApIds.Add(n.EntityId);
                    }
                    if (n.IsWirelessBridge)
                    {
                        onlineWirelessBridgeIds.Add(n.EntityId);
                    }
                    if (n.IsPowerHub)
                    {
                        onlinePowerHubIds.Add(n.EntityId);
                    }
                }
            }

            var linkedContainerSet = new HashSet<ushort>();
            var linkedContainers = new List<ushort>();
            var fabricatorSet = new HashSet<ushort>();
            var onlineFabricators = new List<ushort>();
            var deconstructorSet = new HashSet<ushort>();
            var onlineDeconstructors = new List<ushort>();
            if (linkJournal != null)
            {
                for (int i = 0; i < onlineBusIds.Count; i++)
                {
                    var targets = linkJournal.GetLinkedContainers(onlineBusIds[i]);
                    for (int j = 0; j < targets.Count; j++)
                    {
                        ushort targetId = targets[j];
                        if (isVanillaFabricator != null && isVanillaFabricator(targetId))
                        {
                            if (fabricatorSet.Add(targetId))
                            {
                                onlineFabricators.Add(targetId);
                            }
                        }
                        else if (isVanillaDeconstructor != null && isVanillaDeconstructor(targetId))
                        {
                            if (deconstructorSet.Add(targetId))
                            {
                                onlineDeconstructors.Add(targetId);
                            }
                        }
                        else if (linkedContainerSet.Add(targetId))
                        {
                            linkedContainers.Add(targetId);
                        }
                    }
                }
                linkedContainers.Sort();
                onlineFabricators.Sort();
                onlineDeconstructors.Sort();
            }

            if (status == ElnNetworkStatus.Online)
            {
                if (getNormalAutoFabricators != null)
                {
                    var autoFabs = getNormalAutoFabricators(componentNodes);
                    if (autoFabs != null)
                    {
                        for (int i = 0; i < autoFabs.Count; i++)
                        {
                            ushort id = autoFabs[i];
                            if (id != 0 && fabricatorSet.Add(id))
                            {
                                onlineFabricators.Add(id);
                            }
                        }
                    }
                }
                if (getNormalAutoDeconstructors != null)
                {
                    var autoDecons = getNormalAutoDeconstructors(componentNodes);
                    if (autoDecons != null)
                    {
                        for (int i = 0; i < autoDecons.Count; i++)
                        {
                            ushort id = autoDecons[i];
                            if (id != 0 && deconstructorSet.Add(id))
                            {
                                onlineDeconstructors.Add(id);
                            }
                        }
                    }
                }
                onlineFabricators.Sort();
                onlineDeconstructors.Sort();

                if (onlineBusIds.Count > 0 && getNormalAutoContainers != null)
                {
                    var autoContainers = getNormalAutoContainers(componentNodes);
                    if (autoContainers != null)
                    {
                        for (int i = 0; i < autoContainers.Count; i++)
                        {
                            ushort id = autoContainers[i];
                            if (id != 0 &&
                                !fabricatorSet.Contains(id) &&
                                !deconstructorSet.Contains(id) &&
                                linkedContainerSet.Add(id))
                            {
                                linkedContainers.Add(id);
                            }
                        }
                        linkedContainers.Sort();
                    }
                }
            }

            int usedSlots = 0;
            int totalSlots = 0;
            if (getContainerSlots != null)
            {
                for (int i = 0; i < linkedContainers.Count; i++)
                {
                    var (used, total) = getContainerSlots(linkedContainers[i]);
                    usedSlots += Math.Max(0, used);
                    totalSlots += Math.Max(0, total);
                }
            }

            return new ElnGridSnapshot
            {
                GridId = gridId,
                ControllerId = controllerId,
                TeamId = gridTeam,
                Status = status,
                BandwidthUsed = bandwidthUsed,
                BandwidthMax = bandwidthMax,
                OnlineNodeCount = onlineNodeCount,
                LinkedCabinetCount = linkedContainers.Count,
                UsedSlots = usedSlots,
                TotalSlots = totalSlots,
                NodeEntityIds = nodeIds,
                OnlineControllerIds = onlineControllerIds.ToArray(),
                OnlineBusIds = onlineBusIds.ToArray(),
                OnlineDriveIds = onlineDriveIds.ToArray(),
                OnlineAssemblerIds = onlineAssemblerIds.ToArray(),
                OnlineFabricatorIds = onlineFabricators.ToArray(),
                OnlineDeconstructorIds = onlineDeconstructors.ToArray(),
                OnlineWirelessApIds = onlineWirelessApIds.ToArray(),
                OnlineWirelessBridgeIds = onlineWirelessBridgeIds.ToArray(),
                OnlinePowerHubIds = onlinePowerHubIds.ToArray(),
                LinkedContainerIds = linkedContainers.ToArray(),
                AdminIdTags = ElnPermissionGuard.MergeTagCsv(adminTagList.ToArray()),
                CraftIdTags = ElnPermissionGuard.MergeTagCsv(craftTagList.ToArray()),
                IsDebugGrid = false
            };
        }

        private static ElnTopologyBuildResult BuildDebugUnconditional(
            List<ElnNodeInput> sortedNodes,
            Func<CharacterTeamType, SubBoundaryInfo?, SubBoundaryInfo?, bool> canTraverseSubmarine,
            DynamicLinkJournal? linkJournal,
            Func<ushort, (int UsedSlots, int TotalSlots)>? getContainerSlots,
            Func<IReadOnlyList<ElnNodeInput>, IReadOnlyList<ushort>>? getDebugAutoContainers,
            Func<ushort, bool>? isVanillaFabricator = null,
            Func<ushort, bool>? isVanillaDeconstructor = null,
            Func<IReadOnlyList<ElnNodeInput>, IReadOnlyList<ushort>>? getDebugAutoFabricators = null,
            Func<IReadOnlyList<ElnNodeInput>, IReadOnlyList<ushort>>? getDebugAutoDeconstructors = null,
            Func<IReadOnlyList<ElnNodeInput>, IReadOnlyList<ushort>>? getNormalAutoFabricators = null,
            Func<IReadOnlyList<ElnNodeInput>, IReadOnlyList<ushort>>? getNormalAutoDeconstructors = null)
        {
            var seedOrder = new List<ElnNodeInput>(sortedNodes.Count);
            for (int i = 0; i < sortedNodes.Count; i++)
            {
                if (sortedNodes[i].IsController) { seedOrder.Add(sortedNodes[i]); }
            }
            for (int i = 0; i < sortedNodes.Count; i++)
            {
                if (!sortedNodes[i].IsController) { seedOrder.Add(sortedNodes[i]); }
            }

            var visited = new HashSet<ushort>(sortedNodes.Count);
            var grids = new List<ElnGridSnapshot>();
            var gridById = new Dictionary<ushort, ElnGridSnapshot>();
            var gridByEntityId = new Dictionary<ushort, ElnGridSnapshot>(sortedNodes.Count);
            var nodeStates = new Dictionary<ushort, ElnNodeRuntimeState>(sortedNodes.Count);

            foreach (var seed in seedOrder)
            {
                if (!visited.Add(seed.EntityId)) { continue; }

                var gridTeam = seed.Submarine?.TeamId ?? CharacterTeamType.None;
                var clusterNodes = new List<ElnNodeInput> { seed };

                for (int i = 0; i < sortedNodes.Count; i++)
                {
                    var candidate = sortedNodes[i];
                    if (visited.Contains(candidate.EntityId)) { continue; }

                    bool sameCluster;
                    if (seed.Submarine == null)
                    {
                        sameCluster = candidate.Submarine == null;
                    }
                    else if (candidate.Submarine == null)
                    {
                        sameCluster = false;
                    }
                    else
                    {
                        sameCluster = seed.Submarine.Value.SubId == candidate.Submarine.Value.SubId ||
                                      canTraverseSubmarine(gridTeam, seed.Submarine, candidate.Submarine);
                    }

                    if (sameCluster && visited.Add(candidate.EntityId))
                    {
                        clusterNodes.Add(candidate);
                    }
                }

                clusterNodes.Sort(static (a, b) => a.EntityId.CompareTo(b.EntityId));

                ushort controllerId = 0;
                int sumControllerBw = 0;
                int nonControllerCount = 0;
                var nodeIds = new ushort[clusterNodes.Count];
                var onlineControllerIds = new List<ushort>();
                var onlineBusIds = new List<ushort>();
                var onlineDriveIds = new List<ushort>();
                var onlineAssemblerIds = new List<ushort>();
                var onlineWirelessApIds = new List<ushort>();
                var onlineWirelessBridgeIds = new List<ushort>();
                var onlinePowerHubIds = new List<ushort>();
                var adminTagList = new List<string>();
                var craftTagList = new List<string>();

                for (int i = 0; i < clusterNodes.Count; i++)
                {
                    var n = clusterNodes[i];
                    nodeIds[i] = n.EntityId;
                    if (n.IsController)
                    {
                        if (controllerId == 0) { controllerId = n.EntityId; }
                        sumControllerBw += Math.Max(0, n.ControllerMaxBandwidth);
                        onlineControllerIds.Add(n.EntityId);
                        if (!string.IsNullOrWhiteSpace(n.AdminIdTags)) { adminTagList.Add(n.AdminIdTags); }
                        if (!string.IsNullOrWhiteSpace(n.CraftIdTags)) { craftTagList.Add(n.CraftIdTags); }
                    }
                    else
                    {
                        nonControllerCount++;
                    }
                    if (n.IsStorageBus)
                    {
                        onlineBusIds.Add(n.EntityId);
                    }
                    if (n.IsDrive)
                    {
                        onlineDriveIds.Add(n.EntityId);
                    }
                    if (n.IsAutoAssembler)
                    {
                        onlineAssemblerIds.Add(n.EntityId);
                    }
                    if (n.IsWirelessAp)
                    {
                        onlineWirelessApIds.Add(n.EntityId);
                    }
                    if (n.IsWirelessBridge)
                    {
                        onlineWirelessBridgeIds.Add(n.EntityId);
                    }
                    if (n.IsPowerHub)
                    {
                        onlinePowerHubIds.Add(n.EntityId);
                    }
                }

                ushort gridId = controllerId != 0 ? controllerId : clusterNodes[0].EntityId;
                int bandwidthMax = Math.Max(999, Math.Max(sumControllerBw, nonControllerCount));

                for (int i = 0; i < clusterNodes.Count; i++)
                {
                    var n = clusterNodes[i];
                    nodeStates[n.EntityId] = new ElnNodeRuntimeState
                    {
                        EntityId = n.EntityId,
                        GridId = gridId,
                        HopDistance = 0,
                        HasPower = n.HasPower,
                        ConditionPercentage = n.ConditionPercentage,
                        HasBandwidth = true,
                        ForceOnline = true
                    };
                }

                var linkedContainerSet = new HashSet<ushort>();
                var linkedContainers = new List<ushort>();
                var fabricatorSet = new HashSet<ushort>();
                var onlineFabricators = new List<ushort>();
                var deconstructorSet = new HashSet<ushort>();
                var onlineDeconstructors = new List<ushort>();

                if (linkJournal != null)
                {
                    for (int i = 0; i < onlineBusIds.Count; i++)
                    {
                        var targets = linkJournal.GetLinkedContainers(onlineBusIds[i]);
                        for (int j = 0; j < targets.Count; j++)
                        {
                            ushort targetId = targets[j];
                            if (isVanillaFabricator != null && isVanillaFabricator(targetId))
                            {
                                if (fabricatorSet.Add(targetId))
                                {
                                    onlineFabricators.Add(targetId);
                                }
                            }
                            else if (isVanillaDeconstructor != null && isVanillaDeconstructor(targetId))
                            {
                                if (deconstructorSet.Add(targetId))
                                {
                                    onlineDeconstructors.Add(targetId);
                                }
                            }
                            else if (linkedContainerSet.Add(targetId))
                            {
                                linkedContainers.Add(targetId);
                            }
                        }
                    }
                }

                if (getDebugAutoContainers != null)
                {
                    var autoIds = getDebugAutoContainers(clusterNodes);
                    if (autoIds != null)
                    {
                        for (int i = 0; i < autoIds.Count; i++)
                        {
                            ushort id = autoIds[i];
                            if (id != 0 && linkedContainerSet.Add(id))
                            {
                                linkedContainers.Add(id);
                            }
                        }
                    }
                }

                if (getDebugAutoFabricators != null)
                {
                    var fabIds = getDebugAutoFabricators(clusterNodes);
                    if (fabIds != null)
                    {
                        for (int i = 0; i < fabIds.Count; i++)
                        {
                            ushort id = fabIds[i];
                            if (id != 0 && fabricatorSet.Add(id))
                            {
                                onlineFabricators.Add(id);
                            }
                        }
                    }
                }

                if (getDebugAutoDeconstructors != null)
                {
                    var deconIds = getDebugAutoDeconstructors(clusterNodes);
                    if (deconIds != null)
                    {
                        for (int i = 0; i < deconIds.Count; i++)
                        {
                            ushort id = deconIds[i];
                            if (id != 0 && deconstructorSet.Add(id))
                            {
                                onlineDeconstructors.Add(id);
                            }
                        }
                    }
                }

                linkedContainers.Sort();
                onlineFabricators.Sort();
                onlineDeconstructors.Sort();

                int usedSlots = 0;
                int totalSlots = 0;
                if (getContainerSlots != null)
                {
                    for (int i = 0; i < linkedContainers.Count; i++)
                    {
                        var (used, total) = getContainerSlots(linkedContainers[i]);
                        usedSlots += Math.Max(0, used);
                        totalSlots += Math.Max(0, total);
                    }
                }

                var snapshot = new ElnGridSnapshot
                {
                    GridId = gridId,
                    ControllerId = controllerId,
                    TeamId = gridTeam,
                    Status = ElnNetworkStatus.Online,
                    BandwidthUsed = nonControllerCount,
                    BandwidthMax = bandwidthMax,
                    OnlineNodeCount = clusterNodes.Count,
                    LinkedCabinetCount = linkedContainers.Count,
                    UsedSlots = usedSlots,
                    TotalSlots = totalSlots,
                    NodeEntityIds = nodeIds,
                    OnlineControllerIds = onlineControllerIds.ToArray(),
                    OnlineBusIds = onlineBusIds.ToArray(),
                    OnlineDriveIds = onlineDriveIds.ToArray(),
                    OnlineAssemblerIds = onlineAssemblerIds.ToArray(),
                    OnlineFabricatorIds = onlineFabricators.ToArray(),
                    OnlineDeconstructorIds = onlineDeconstructors.ToArray(),
                    OnlineWirelessApIds = onlineWirelessApIds.ToArray(),
                    OnlineWirelessBridgeIds = onlineWirelessBridgeIds.ToArray(),
                    OnlinePowerHubIds = onlinePowerHubIds.ToArray(),
                    LinkedContainerIds = linkedContainers.ToArray(),
                    AdminIdTags = ElnPermissionGuard.MergeTagCsv(adminTagList.ToArray()),
                    CraftIdTags = ElnPermissionGuard.MergeTagCsv(craftTagList.ToArray()),
                    IsDebugGrid = true
                };

                grids.Add(snapshot);
                gridById[snapshot.GridId] = snapshot;
                for (int i = 0; i < clusterNodes.Count; i++)
                {
                    gridByEntityId[clusterNodes[i].EntityId] = snapshot;
                }
            }

            grids.Sort(static (a, b) => a.GridId.CompareTo(b.GridId));

            return new ElnTopologyBuildResult
            {
                Grids = grids,
                GridById = gridById,
                GridByEntityId = gridByEntityId,
                NodeStates = nodeStates
            };
        }
    }
}
