using System;
using System.Collections.Generic;
using System.Diagnostics;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using FarseerPhysics;
using Microsoft.Xna.Framework;

namespace XenoEnergistics.Network
{
    public sealed partial class XeNetworkService
    {
        private void RebuildTopology()
        {
            bool hadPreviousGrids = _allGrids.Count > 0;
            bool debugMode = XeDebugMode.Enabled;
            _lastDebugMode = debugMode;
            _lastDebugItemListCount = Item.ItemList?.Count ?? 0;

            var nodes = new List<XeNodeInput>();
            var edgeSet = new HashSet<(ushort, ushort)>();
            var subById = new Dictionary<int, Submarine>();
            var subAutoMeshNodes = new Dictionary<int, List<ushort>>();
            var autoContainers = new List<Item>();
            var normalFabricators = new List<Item>();
            var normalDeconstructors = new List<Item>();
            var activeBridges = new List<(Item Item, XeControllerComponent Comp)>();
            _bridgePositions.Clear();
            int deployedXeCount = 0;

            void ProcessTopologyItem(Item item, bool fromNodeRegistry)
            {
                if (item == null || item.Removed || item.ParentInventory != null)
                {
                    return;
                }

                XeNodeRegistry.GetCachedPowerComponents(item, out var controller, out _);
                controller?.EnsureModulesFresh();
                var panel = item.GetComponent<ConnectionPanel>();
                var displayPanel = item.GetComponent<XeDisplayPanelComponent>();
                bool isTerminal = IsTerminal(item);
                bool isDrive = XeLinkerComponent.IsDrive(item);
                bool isAutoAssembler = XeLinkerComponent.IsAutoAssembler(item);
                bool isWirelessAp = controller != null && controller.HasWirelessApModule;
                bool isWirelessBridge = controller != null && controller.HasWirelessBridgeModule;
                bool isDisplayPanel = displayPanel != null;
                bool isXeDevice = controller != null || isTerminal || isDrive || isAutoAssembler || isDisplayPanel;
                bool hasXeConn = HasAnyXeConnection(panel);
                if (!isXeDevice && !hasXeConn)
                {
                    return;
                }

                if (isXeDevice)
                {
                    if (!fromNodeRegistry)
                    {
                        XeNodeRegistry.Register(item);
                    }
                    if (item.Submarine == null)
                    {
                        TryRepairAttachedSubmarine(item);
                    }
                    deployedXeCount++;
                    if (item.Submarine != null)
                    {
                        if (!subAutoMeshNodes.TryGetValue(item.Submarine.ID, out var subNodes))
                        {
                            subNodes = new List<ushort>(8);
                            subAutoMeshNodes[item.Submarine.ID] = subNodes;
                        }
                        subNodes.Add(item.ID);
                    }
                }

                if (item.Submarine != null)
                {
                    subById[item.Submarine.ID] = item.Submarine;
                }

                bool hasPower = HasEffectivePower(item);
                nodes.Add(new XeNodeInput
                {
                    EntityId = item.ID,
                    IsController = controller != null,
                    IsTerminal = isTerminal,
                    IsDrive = isDrive,
                    IsAutoAssembler = isAutoAssembler,
                    IsWirelessAp = isWirelessAp,
                    IsWirelessBridge = isWirelessBridge,
                    IsPowerHub = controller != null,
                    ControllerMaxBandwidth = controller?.EffectiveMaxBandwidth ?? 0,
                    StorageIdTags = controller?.StorageIdTags ?? string.Empty,
                    AdminIdTags = controller?.AdminIdTags ?? string.Empty,
                    CraftIdTags = controller?.CraftIdTags ?? string.Empty,
                    HasPower = hasPower,
                    ConditionPercentage = item.ConditionPercentage,
                    Submarine = SubmarineBoundaryGuard.ToBoundaryInfo(item.Submarine)
                });

                if (controller != null && controller.HasWirelessBridgeModule &&
                    (debugMode || (hasPower && item.ConditionPercentage >= XeGridBuilder.MinConditionPercentage)))
                {
                    activeBridges.Add((item, controller));
                    _bridgePositions[item.ID] = (item.Submarine?.ID ?? 0, item.Position);
                }

                if (panel != null)
                {
                    CollectXeEdges(item, panel, edgeSet);
                }
            }

            double now = Timing.TotalTime;
            bool refreshMachines = debugMode || (now - _lastNormalMachineScanTime) >= NormalMachineCacheRefreshSeconds;

            if (!debugMode && refreshMachines)
            {
                _cachedNormalFabricators.Clear();
                _cachedNormalDeconstructors.Clear();
                if (Submarine.Loaded != null)
                {
                    foreach (var sub in Submarine.Loaded)
                    {
                        if (sub == null) { continue; }
                        var idx = SubmarineEntityIndex.GetSnapshot(sub);
                        for (int i = 0; i < idx.Fabricators.Count; i++)
                        {
                            var item = idx.Fabricators[i];
                            if (IsDebugAutoMountMachine(item, isFabricator: true))
                            {
                                _cachedNormalFabricators.Add(item);
                                normalFabricators.Add(item);
                                subById[sub.ID] = sub;
                            }
                        }
                        for (int i = 0; i < idx.Deconstructors.Count; i++)
                        {
                            var item = idx.Deconstructors[i];
                            if (IsDebugAutoMountMachine(item, isFabricator: false))
                            {
                                _cachedNormalDeconstructors.Add(item);
                                normalDeconstructors.Add(item);
                                subById[sub.ID] = sub;
                            }
                        }
                    }
                }
                _lastNormalMachineScanTime = now;
            }
            else if (debugMode)
            {
                _cachedNormalFabricators.Clear();
                _cachedNormalDeconstructors.Clear();
                if (Item.ItemList != null) // xe-scan-ok: debug-mode auto-mount scans all containers including non-machine ones
                {
                    for (int i = 0; i < Item.ItemList.Count; i++)
                    {
                        var item = Item.ItemList[i];
                        if (item == null || item.Removed) { continue; }

                        if (IsDebugAutoMountContainer(item))
                        {
                            autoContainers.Add(item);
                            if (item.Submarine != null)
                            {
                                subById[item.Submarine.ID] = item.Submarine;
                            }
                        }
                        if (IsDebugAutoMountMachine(item, isFabricator: true))
                        {
                            _cachedNormalFabricators.Add(item);
                            normalFabricators.Add(item);
                            if (item.Submarine != null)
                            {
                                subById[item.Submarine.ID] = item.Submarine;
                            }
                        }
                        if (IsDebugAutoMountMachine(item, isFabricator: false))
                        {
                            _cachedNormalDeconstructors.Add(item);
                            normalDeconstructors.Add(item);
                            if (item.Submarine != null)
                            {
                                subById[item.Submarine.ID] = item.Submarine;
                            }
                        }

                        ProcessTopologyItem(item, fromNodeRegistry: false);
                    }
                }
                _lastNormalMachineScanTime = now;
            }
            else
            {
                for (int i = _cachedNormalFabricators.Count - 1; i >= 0; i--)
                {
                    var m = _cachedNormalFabricators[i];
                    if (m == null || m.Removed || m.ParentInventory != null)
                    {
                        _cachedNormalFabricators.RemoveAt(i);
                        continue;
                    }
                    normalFabricators.Add(m);
                    if (m.Submarine != null) { subById[m.Submarine.ID] = m.Submarine; }
                }
                for (int i = _cachedNormalDeconstructors.Count - 1; i >= 0; i--)
                {
                    var m = _cachedNormalDeconstructors[i];
                    if (m == null || m.Removed || m.ParentInventory != null)
                    {
                        _cachedNormalDeconstructors.RemoveAt(i);
                        continue;
                    }
                    normalDeconstructors.Add(m);
                    if (m.Submarine != null) { subById[m.Submarine.ID] = m.Submarine; }
                }
            }

            if (!debugMode)
            {
                var xeNodes = XeNodeRegistry.GetNodes();
                for (int i = 0; i < xeNodes.Count; i++)
                {
                    ProcessTopologyItem(xeNodes[i], fromNodeRegistry: true);
                }
            }

            _lastDeployedXeItemCount = deployedXeCount;

            // Zero-data-wire same-submarine auto-mesh: deployed XE devices on the same submarine auto-connect
            foreach (var subNodes in subAutoMeshNodes.Values)
            {
                if (subNodes.Count < 2) { continue; }
                subNodes.Sort();
                for (int i = 1; i < subNodes.Count; i++)
                {
                    ushort a = Math.Min(subNodes[i - 1], subNodes[i]);
                    ushort b = Math.Max(subNodes[i - 1], subNodes[i]);
                    edgeSet.Add((a, b));
                }
            }

            if (activeBridges.Count >= 2)
            {
                for (int i = 0; i < activeBridges.Count; i++)
                {
                    var (itemA, bridgeA) = activeBridges[i];
                    var subA = SubmarineBoundaryGuard.ToBoundaryInfo(itemA.Submarine);
                    for (int j = i + 1; j < activeBridges.Count; j++)
                    {
                        var (itemB, bridgeB) = activeBridges[j];
                        if (bridgeA.BridgeChannel != bridgeB.BridgeChannel || bridgeA.BridgeChannel <= 0) { continue; }
                        float maxRange = Math.Min(bridgeA.WirelessBridgeRange, bridgeB.WirelessBridgeRange);
                        if (Vector2.Distance(itemA.WorldPosition, itemB.WorldPosition) > maxRange) { continue; }

                        var subB = SubmarineBoundaryGuard.ToBoundaryInfo(itemB.Submarine);
                        bool connected = itemA.Submarine != null && itemB.Submarine != null &&
                                         (ReferenceEquals(itemA.Submarine, itemB.Submarine) ||
                                          SubmarineBoundaryGuard.AreSubmarinesConnected(itemA.Submarine, itemB.Submarine));
                        var teamA = itemA.Submarine?.TeamID ?? CharacterTeamType.None;
                        if (!debugMode && !SubmarineBoundaryGuard.CanTraverseWire(teamA, subA, subB, connected))
                        {
                            continue;
                        }

                        ushort a = Math.Min(itemA.ID, itemB.ID);
                        ushort b = Math.Max(itemA.ID, itemB.ID);
                        edgeSet.Add((a, b));
                    }
                }
            }

            var edges = new List<XeEdgeInput>(edgeSet.Count);
            foreach (var (a, b) in edgeSet)
            {
                edges.Add(new XeEdgeInput(a, b));
            }

            var buildResult = XeGridBuilder.Build(
                nodes,
                edges,
                (gridTeam, fromSub, toSub) =>
                {
                    if (fromSub == null || toSub == null) { return false; }
                    bool connected = fromSub.Value.SubId == toSub.Value.SubId;
                    if (!connected &&
                        subById.TryGetValue(fromSub.Value.SubId, out var sA) &&
                        subById.TryGetValue(toSub.Value.SubId, out var sB))
                    {
                        connected = SubmarineBoundaryGuard.AreSubmarinesConnected(sA, sB);
                    }
                    return SubmarineBoundaryGuard.CanTraverseWire(gridTeam, fromSub, toSub, connected);
                },
                _linkJournal,
                static containerId =>
                {
                    if (Entity.FindEntityByID(containerId) is Item item &&
                        !item.Removed &&
                        item.GetComponent<ItemContainer>()?.Inventory is { } inv)
                    {
                        int cap = Math.Max(0, inv.Capacity);
                        int used = XenoEnergistics.Storage.XeStorageService.CountUsedSlots(inv);
                        return (used, cap);
                    }
                    return (0, 0);
                },
                debugUnconditional: debugMode,
                getDebugAutoContainers: debugMode
                    ? clusterNodes => ResolveDebugContainersForCluster(clusterNodes, autoContainers, subById)
                    : null,
                isVanillaFabricator: static id => Entity.FindEntityByID(id) is Item it && !it.Removed && XeLinkerComponent.IsVanillaFabricator(it),
                isVanillaDeconstructor: static id => Entity.FindEntityByID(id) is Item it && !it.Removed && XeLinkerComponent.IsVanillaDeconstructor(it),
                getDebugAutoFabricators: debugMode
                    ? clusterNodes => ResolveDebugContainersForCluster(clusterNodes, normalFabricators, subById)
                    : null,
                getDebugAutoDeconstructors: debugMode
                    ? clusterNodes => ResolveDebugContainersForCluster(clusterNodes, normalDeconstructors, subById)
                    : null,
                getNormalAutoFabricators: !debugMode && normalFabricators.Count > 0
                    ? clusterNodes => ResolveDebugContainersForCluster(clusterNodes, normalFabricators, subById)
                    : null,
                getNormalAutoDeconstructors: !debugMode && normalDeconstructors.Count > 0
                    ? clusterNodes => ResolveDebugContainersForCluster(clusterNodes, normalDeconstructors, subById)
                    : null,
                getNormalAutoContainers: null);

            _allGrids = new List<XeGridSnapshot>(buildResult.Grids);
            var nextManagedFabs = new HashSet<ushort>();
            for (int i = 0; i < _allGrids.Count; i++)
            {
                var g = _allGrids[i];
                if (!g.IsOnline && g.ControllerId == 0) { continue; }
                for (int f = 0; f < g.OnlineFabricatorIds.Count; f++)
                {
                    nextManagedFabs.Add(g.OnlineFabricatorIds[f]);
                }
            }
            _managedFabricatorIds = nextManagedFabs;
            _gridsById = new Dictionary<ushort, XeGridSnapshot>(buildResult.GridById);
            _gridByEntityId = new Dictionary<ushort, XeGridSnapshot>(buildResult.GridByEntityId);
            _nodeStates = new Dictionary<ushort, XeNodeRuntimeState>(buildResult.NodeStates);

            if (_allGrids.Count > 0)
            {
                for (int i = 0; i < _allGrids.Count; i++)
                {
                    OnGridTopologyChanged?.Invoke(_allGrids[i].GridId);
                }
            }
            else if (hadPreviousGrids)
            {
                OnGridTopologyChanged?.Invoke(0);
            }
        }

        private static readonly Identifier ContainerTag = "container".ToIdentifier();
        private static readonly Identifier CargoContainerTag = "cargocontainer".ToIdentifier();
        private static readonly Identifier LockerTag = "locker".ToIdentifier();
        private static readonly Identifier CrateTag = "crate".ToIdentifier();
        private static readonly Identifier OxygenTankRefillerTag = "oxygentankrefiller".ToIdentifier();
        private static readonly Identifier BatteryRechargerTag = "batterycellrecharger".ToIdentifier();
        private static readonly Identifier ChargingDockTag = "chargingdock".ToIdentifier();
        private static readonly Identifier DontTakeItemsTag = XeTags.DontTakeItems;
        private static readonly Identifier TurretAmmoSourceTag = "turretammosource".ToIdentifier();
        private static readonly Identifier HiddenTag = "hidden".ToIdentifier();

        public static bool IsPortableCrateFlags(bool hasCrateTag, bool hasHoldable, bool isHoldableAttached)
        {
            return hasCrateTag && hasHoldable && !isHoldableAttached;
        }

        public static bool IsDebugAutoMountContainer(Item? item)
        {
            if (!XeLinkerComponent.IsLinkableContainer(item)) { return false; }
            if (item!.GetComponent<ItemContainer>()?.Inventory == null) { return false; }

            if (item.GetComponent<Reactor>() != null ||
                item.GetComponent<Fabricator>() != null ||
                item.GetComponent<Deconstructor>() != null)
            {
                return false;
            }

            if (item.HasTag(DontTakeItemsTag) ||
                item.HasTag(TurretAmmoSourceTag) ||
                item.HasTag(HiddenTag))
            {
                return false;
            }

            if (XenoEnergistics.Compat.XeExternalStorageRegistry.IsExternalStorageItem(item))
            {
                return true;
            }

            var holdable = item.GetComponent<Holdable>();
            if (IsPortableCrateFlags(item.HasTag(CrateTag), holdable != null, holdable?.Attached ?? false))
            {
                return false;
            }

            return item.HasTag(ContainerTag) ||
                   item.HasTag(CargoContainerTag) ||
                   item.HasTag(LockerTag) ||
                   item.HasTag(CrateTag) ||
                   item.HasTag(OxygenTankRefillerTag) ||
                   item.HasTag(BatteryRechargerTag) ||
                   item.HasTag(ChargingDockTag);
        }

        private static bool IsDebugAutoMountMachine(Item item, bool isFabricator)
        {
            if (XeLinkerComponent.IsHiddenOrNonInteractable(item) || item.ParentInventory != null) { return false; }
            if (item.HasTag(HiddenTag)) { return false; }
            return isFabricator
                ? XeLinkerComponent.IsVanillaFabricator(item)
                : XeLinkerComponent.IsVanillaDeconstructor(item);
        }

        private static IReadOnlyList<ushort> ResolveDebugContainersForCluster(
            IReadOnlyList<XeNodeInput> clusterNodes,
            List<Item> debugContainers,
            Dictionary<int, Submarine> subById)
        {
            if (debugContainers.Count == 0) { return Array.Empty<ushort>(); }

            var clusterSubIds = new HashSet<int>();
            var clusterTeams = new HashSet<CharacterTeamType>();
            bool clusterHasPlayerSub = false;
            for (int i = 0; i < clusterNodes.Count; i++)
            {
                if (clusterNodes[i].Submarine is { } subInfo)
                {
                    clusterSubIds.Add(subInfo.SubId);
                    clusterTeams.Add(subInfo.TeamId);
                    if (subById.TryGetValue(subInfo.SubId, out var cNodeSub) &&
                        SubmarineBoundaryGuard.IsPlayerManagedSubmarine(cNodeSub))
                    {
                        clusterHasPlayerSub = true;
                    }
                }
            }

            var result = new List<ushort>();
            if (clusterSubIds.Count > 0)
            {
                for (int i = 0; i < debugContainers.Count; i++)
                {
                    var c = debugContainers[i];
                    var cSub = c.Submarine;
                    if (cSub == null) { continue; }
                    if (clusterHasPlayerSub && !SubmarineBoundaryGuard.IsPlayerManagedSubmarine(cSub)) { continue; }

                    bool include = clusterSubIds.Contains(cSub.ID);
                    if (!include && clusterTeams.Contains(cSub.TeamID))
                    {
                        foreach (int sId in clusterSubIds)
                        {
                            if (subById.TryGetValue(sId, out var clusterSub) &&
                                SubmarineBoundaryGuard.AreSubmarinesConnected(clusterSub, cSub))
                            {
                                include = true;
                                break;
                            }
                        }
                    }

                    if (include)
                    {
                        result.Add(c.ID);
                    }
                }
                return result;
            }

            // Fallback cluster (nodes outside any Submarine): mount MainSub containers if present, else all
            var mainSub = Submarine.MainSub;
            for (int i = 0; i < debugContainers.Count; i++)
            {
                var c = debugContainers[i];
                if (mainSub == null || ReferenceEquals(c.Submarine, mainSub))
                {
                    result.Add(c.ID);
                }
            }
            return result;
        }

        private static readonly Identifier TerminalPrefabId = "xe_terminal".ToIdentifier();

        private static bool IsTerminal(Item item)
        {
            var term = item.GetComponent<XeTerminalComponent>();
            if (term != null)
            {
                return !term.IsWireless;
            }
            return item.Prefab.Identifier == TerminalPrefabId;
        }

        public static bool IsXeDataConnectionName(string? name)
        {
            return name != null &&
                   name.StartsWith(XeDataPrefix, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsXeDataConnection(Connection? conn)
        {
            return IsXeDataConnectionName(conn?.Name);
        }

        private static bool HasAnyXeConnection(ConnectionPanel? panel)
        {
            if (panel?.Connections == null) { return false; }
            for (int i = 0; i < panel.Connections.Count; i++)
            {
                if (IsXeDataConnection(panel.Connections[i]))
                {
                    return true;
                }
            }
            return false;
        }

        private static void CollectXeEdges(
            Item item,
            ConnectionPanel panel,
            HashSet<(ushort, ushort)> edgeSet)
        {
            for (int i = 0; i < panel.Connections.Count; i++)
            {
                var conn = panel.Connections[i];
                if (!IsXeDataConnection(conn) || conn.Wires == null) { continue; }

                foreach (var wire in conn.Wires)
                {
                    if (wire == null || wire.Item == null || wire.Item.Removed) { continue; }
                    var other = wire.OtherConnection(conn);
                    if (other == null || !IsXeDataConnection(other)) { continue; }

                    var otherItem = other.Item;
                    if (otherItem == null || otherItem.Removed || otherItem.ID == item.ID) { continue; }

                    ushort a = Math.Min(item.ID, otherItem.ID);
                    ushort b = Math.Max(item.ID, otherItem.ID);
                    edgeSet.Add((a, b));
                }
            }
        }
    }
}
