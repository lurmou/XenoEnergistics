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
    /// <summary>
    /// Authoritative network topology, bandwidth allocation, submarine boundary guard,
    /// and dynamic link manager implementing INetworkService.
    /// </summary>
    public sealed partial class XeNetworkService : INetworkService
    {
        private const string XeDataPrefix = "xe_data";
        private const float PowerPollIntervalSeconds = 0.2f;
        private const float TopologyDebounceSeconds = 0.12f;
        private const double NormalMachineCacheRefreshSeconds = 15.0;

        private readonly SubmarineBoundaryGuard _boundaryGuard = new();
        private readonly DynamicLinkJournal _linkJournal = new();

        private Dictionary<ushort, XeGridSnapshot> _gridsById = new();
        private Dictionary<ushort, XeGridSnapshot> _gridByEntityId = new();
        private Dictionary<ushort, XeNodeRuntimeState> _nodeStates = new();
        private readonly Dictionary<ushort, (int SubId, Vector2 LocalPos)> _bridgePositions = new();
        private readonly HashSet<int> _subIdsWithWirelessPower = new();
        private readonly HashSet<int> _subIdsWithHeavyNodesBlocked = new();
        private readonly HashSet<int> _subIdsWithHealthyHeavyController = new();
        private readonly HashSet<int> _subIdsOnControllerUps = new();
        private readonly Dictionary<int, float> _wirelessVoltageBySub = new();
        private readonly Dictionary<ushort, bool> _lastHubSupplyState = new();
        private readonly Dictionary<int, List<XeControllerComponent>> _hubsBySub = new();
        private readonly List<XeControllerComponent> _controllersBuffer = new();
        private readonly Dictionary<int, float> _unwiredWattsBySub = new();
        private readonly Dictionary<int, int> _unwiredCountBySub = new();
        private readonly HashSet<ushort> _seenHubIds = new();
        private readonly List<ushort> _removedHubIdsBuffer = new();
        private readonly List<Item> _cachedNormalFabricators = new();
        private readonly List<Item> _cachedNormalDeconstructors = new();
        private double _lastNormalMachineScanTime = double.NegativeInfinity;
        private List<XeGridSnapshot> _allGrids = new();
        private HashSet<ushort> _managedFabricatorIds = new();

        private volatile bool _topologyDirty;
        private bool _hydratedInitialLinks;
        private bool _lastDebugMode;
        private int _lastDebugItemListCount = -1;
        private int _lastDeployedXeItemCount = -1;
        private float _powerPollAccum;
        private float _topologyDebounceAccum;

        public double AverageTickMicros { get; private set; }

        public event Action<ushort>? OnGridTopologyChanged;
        public event Action<ushort, ushort, bool>? OnDynamicLinkChanged;
        public event Action<ushort, int>? OnWirelessBridgeConfigSynced;
        public event Action<ushort, string>? OnDisplayConfigSynced;
        public event Action<ushort, int, float, float>? OnPowerHubModeSynced;
        public event Action<ushort, XeControllerConfig>? OnControllerConfigSynced;

        public void MarkTopologyDirty()
        {
            _topologyDirty = true;
        }

        public void MarkNormalMachinesDirty()
        {
            _lastNormalMachineScanTime = double.NegativeInfinity;
            _topologyDirty = true;
        }

        public void MarkTopologyDirty(ushort entityId)
        {
            _topologyDirty = true;
            if (!XeRuntime.IsMainThread)
            {
                return;
            }
            if (entityId != 0)
            {
                var item = Entity.FindEntityByID(entityId) as Item;
                if (item is { Removed: true })
                {
                    bool permanentlyRemoved = !XeRuntime.IsItemRemovalBlocked();
                    var removed = _linkJournal.RemoveEntity(entityId);
                    foreach (var (busId, containerId) in removed)
                    {
                        var busItem = Entity.FindEntityByID(busId) as Item;
                        var containerItem = Entity.FindEntityByID(containerId) as Item;
                        if (permanentlyRemoved)
                        {
                            if (busItem != null && !busItem.Removed)
                            {
                                busItem.GetComponent<XeControllerComponent>()?.RemoveCabinetConfig(containerId);
                            }
                            if (busItem != null && containerItem != null)
                            {
                                busItem.RemoveLinked(containerItem);
                            }
                        }
                        if (Authority.IsServerAuthority)
                        {
                            OnDynamicLinkChanged?.Invoke(busId, containerId, false);
                        }
                    }
                }
            }
        }

        public void TickTopology(float deltaTime)
        {
            long startTs = Stopwatch.GetTimestamp();
            XeNodeRegistry.EnsureSeeded();
            _boundaryGuard.EnsureDockingSubscriptions(OnDockingChanged);
            TickWirelessPower(deltaTime);

            bool debugNow = XeDebugMode.Enabled;
            int itemCount = Item.ItemList?.Count ?? 0;

            if (!_hydratedInitialLinks || debugNow != _lastDebugMode)
            {
                _topologyDirty = true;
            }
            else if (debugNow && itemCount != _lastDebugItemListCount)
            {
                _topologyDirty = true;
            }
            else if (!_topologyDirty)
            {
                _powerPollAccum += Math.Max(0f, deltaTime);
                if (_powerPollAccum >= PowerPollIntervalSeconds)
                {
                    _powerPollAccum = 0f;
                    if (HasPowerOrConditionChanged() || CountDeployedXeItems() != _lastDeployedXeItemCount)
                    {
                        _topologyDirty = true;
                    }
                }
            }

            if (!_topologyDirty)
            {
                _topologyDebounceAccum = 0f;
                RecordTickSample(startTs);
                return;
            }

            if (_hydratedInitialLinks && deltaTime > 0f && _topologyDebounceAccum < TopologyDebounceSeconds)
            {
                _topologyDebounceAccum += deltaTime;
                RecordTickSample(startTs);
                return;
            }

            _topologyDirty = false;
            _topologyDebounceAccum = 0f;
            _powerPollAccum = 0f;

            HydrateAndPruneNativeLinks();
            RebuildTopology();
            RecordTickSample(startTs);
        }

        private void RecordTickSample(long startTimestamp)
        {
            long elapsedTicks = Stopwatch.GetTimestamp() - startTimestamp;
            if (elapsedTicks < 0) { return; }
            double micros = elapsedTicks * 1_000_000.0 / Stopwatch.Frequency;
            AverageTickMicros = AverageTickMicros <= 0.0
                ? micros
                : AverageTickMicros * 0.9 + micros * 0.1;
        }

        public void FlushTopologyIfDirty()
        {
            if (!XeSessionLifecycle.CanCommitCacheFresh) { return; }
            XeNodeRegistry.EnsureSeeded();
            _boundaryGuard.EnsureDockingSubscriptions(OnDockingChanged);
            TickWirelessPower(0f);

            bool debugNow = XeDebugMode.Enabled;
            int itemCount = Item.ItemList?.Count ?? 0;

            if (!_hydratedInitialLinks || debugNow != _lastDebugMode)
            {
                _topologyDirty = true;
            }
            else if (debugNow && itemCount != _lastDebugItemListCount)
            {
                _topologyDirty = true;
            }
            else if (!_topologyDirty && (HasPowerOrConditionChanged() || CountDeployedXeItems() != _lastDeployedXeItemCount))
            {
                _topologyDirty = true;
            }

            if (!_topologyDirty) { return; }
            _topologyDirty = false;
            _topologyDebounceAccum = 0f;
            _powerPollAccum = 0f;

            HydrateAndPruneNativeLinks();
            RebuildTopology();
        }

        public XeGridSnapshot? GetGridForEntity(ushort entityId)
        {
            return _gridByEntityId.TryGetValue(entityId, out var grid) ? grid : null;
        }

        public XeGridSnapshot? GetGridById(ushort gridId)
        {
            return _gridsById.TryGetValue(gridId, out var grid) ? grid : null;
        }

        public XeGridSnapshot? ResolveGridForTerminal(ushort terminalId, Character? actor = null)
        {
            if (terminalId == 0) { return null; }

            var terminalItem = Entity.FindEntityByID(terminalId) as Item;
            if (terminalItem == null || terminalItem.Removed)
            {
                return GetGridForEntity(terminalId);
            }

            var termComp = terminalItem.GetComponent<XeTerminalComponent>();
            if (termComp == null)
            {
                var direct = GetGridForEntity(terminalId);
                if (direct != null) { return direct; }
                if (XeLinkerComponent.IsVanillaFabricator(terminalItem) || XeLinkerComponent.IsVanillaDeconstructor(terminalItem))
                {
                    var machineSub = terminalItem.Submarine;
                    CharacterTeamType machineTeam = actor?.TeamID ?? machineSub?.TeamID ?? CharacterTeamType.None;
                    bool isFab = XeLinkerComponent.IsVanillaFabricator(terminalItem);
                    for (int i = 0; i < _allGrids.Count; i++)
                    {
                        var g = _allGrids[i];
                        if (!g.IsOnline) { continue; }
                        var list = isFab ? g.OnlineFabricatorIds : g.OnlineDeconstructorIds;
                        for (int m = 0; m < list.Count; m++)
                        {
                            if (list[m] == terminalId) { return g; }
                        }
                    }
                    if (SubmarineBoundaryGuard.IsPlayerManagedSubmarine(machineSub, machineTeam))
                    {
                        for (int i = 0; i < _allGrids.Count; i++)
                        {
                            var g = _allGrids[i];
                            if (!g.IsOnline || g.ControllerId == 0) { continue; }
                            if (Entity.FindEntityByID(g.ControllerId) is Item ctrlItem &&
                                !ctrlItem.Removed &&
                                SubmarineBoundaryGuard.IsPlayerManagedSubmarine(ctrlItem.Submarine, machineTeam) &&
                                (ReferenceEquals(machineSub, ctrlItem.Submarine) || SubmarineBoundaryGuard.AreSubmarinesConnected(machineSub, ctrlItem.Submarine)))
                            {
                                return g;
                            }
                        }
                    }
                }
                return null;
            }

            if (termComp.IsAccessPanel)
            {
                var wired = GetGridForEntity(terminalId);
                if (wired != null) { return wired; }
            }
            else if (!termComp.IsWireless)
            {
                return GetGridForEntity(terminalId);
            }

            Character? owner = actor ?? (terminalItem.GetRootInventoryOwner() as Character);
            Vector2 pos = owner?.WorldPosition ?? terminalItem.WorldPosition;
            Submarine? sub = owner?.Submarine ?? terminalItem.Submarine;
            CharacterTeamType team = owner?.TeamID ?? sub?.TeamID ?? CharacterTeamType.None;

            if (XeDebugMode.Enabled)
            {
                for (int i = 0; i < _allGrids.Count; i++)
                {
                    var g = _allGrids[i];
                    if (!g.IsOnline) { continue; }
                    if (sub == null || g.TeamId == sub.TeamID || g.TeamId == CharacterTeamType.None)
                    {
                        return g;
                    }
                }
                for (int i = 0; i < _allGrids.Count; i++)
                {
                    if (_allGrids[i].IsOnline) { return _allGrids[i]; }
                }
                return null;
            }

            var candidates = new List<WirelessApCandidate>();
            for (int i = 0; i < _allGrids.Count; i++)
            {
                var grid = _allGrids[i];
                if (!grid.IsOnline || grid.OnlineWirelessApIds.Count == 0) { continue; }

                if (!XePermissionGuard.IsSameTeamForGridAccess(team, grid.TeamId))
                {
                    continue;
                }

                for (int a = 0; a < grid.OnlineWirelessApIds.Count; a++)
                {
                    ushort apId = grid.OnlineWirelessApIds[a];
                    var apItem = Entity.FindEntityByID(apId) as Item;
                    var apCtrl = apItem != null && !apItem.Removed
                        ? apItem.GetComponent<XeControllerComponent>()
                        : null;
                    if (apItem == null || apCtrl == null || !apCtrl.HasWirelessApModule || apCtrl.WirelessApRange <= 0f) { continue; }
                    if (apItem.Submarine != null && !XePermissionGuard.IsSameTeamForSubmarineAccess(team, apItem.Submarine.TeamID, apItem.Submarine.Info?.IsOutpost ?? false)) { continue; }

                    float dist = Vector2.Distance(pos, apItem.WorldPosition);
                    candidates.Add(new WirelessApCandidate(apId, grid.GridId, dist, apCtrl.WirelessApRange));
                }
            }

            ushort bestGridId = XePermissionGuard.SelectBestWirelessGrid(candidates);
            return bestGridId != 0 ? GetGridById(bestGridId) : null;
        }

        public bool HasStoragePermission(Character? actor, ushort gridId)
        {
            return CheckGridPermission(actor, gridId, permKind: 0);
        }

        public bool HasAdminPermission(Character? actor, ushort gridId)
        {
            return CheckGridPermission(actor, gridId, permKind: 1);
        }

        public bool HasCraftPermission(Character? actor, ushort gridId)
        {
            return CheckGridPermission(actor, gridId, permKind: 2);
        }

        private bool CheckGridPermission(Character? actor, ushort gridId, int permKind)
        {
            if (XeDebugMode.Enabled || gridId == 0 || actor == null)
            {
                return true;
            }

            var grid = GetGridById(gridId);
            if (grid == null) { return true; }

            string tags = permKind switch
            {
                0 => grid.StorageIdTags,
                1 => grid.AdminIdTags,
                _ => grid.CraftIdTags
            };
            if (string.IsNullOrWhiteSpace(tags))
            {
                return true;
            }

            Submarine? gridSub = null;
            if (grid.ControllerId != 0 && Entity.FindEntityByID(grid.ControllerId) is Item ctrlItem && !ctrlItem.Removed)
            {
                gridSub = ctrlItem.Submarine;
            }

            return XePermissionGuard.CharacterSatisfiesTags(actor, gridSub, tags);
        }

        public bool CanInteractWithEntity(Character? character, ushort entityId)
        {
            var item = Entity.FindEntityByID(entityId) as Item;
            return _boundaryGuard.CanInteract(character, item);
        }

        public void Reset()
        {
            _boundaryGuard.ClearSubscriptions();
            _linkJournal.Clear();
            _gridsById.Clear();
            _gridByEntityId.Clear();
            _nodeStates.Clear();
            _bridgePositions.Clear();
            _subIdsWithWirelessPower.Clear();
            _subIdsWithHeavyNodesBlocked.Clear();
            _subIdsWithHealthyHeavyController.Clear();
            _subIdsOnControllerUps.Clear();
            _wirelessVoltageBySub.Clear();
            _controllersBuffer.Clear();
            _lastHubSupplyState.Clear();
            _allGrids.Clear();
            _managedFabricatorIds.Clear();
            _topologyDirty = false;
            _hydratedInitialLinks = false;
            _lastDebugMode = false;
            _lastDebugItemListCount = -1;
            _lastDeployedXeItemCount = -1;
            _powerPollAccum = 0f;
            _topologyDebounceAccum = 0f;
            AverageTickMicros = 0.0;
            _hubsBySub.Clear();
            _unwiredWattsBySub.Clear();
            _unwiredCountBySub.Clear();
            _seenHubIds.Clear();
            _removedHubIdsBuffer.Clear();
            _cachedNormalFabricators.Clear();
            _cachedNormalDeconstructors.Clear();
            _lastNormalMachineScanTime = double.NegativeInfinity;
        }

        private void OnDockingChanged()
        {
            StripInvalidLinks(emitDeltaEvents: Authority.IsServerAuthority);
            XenoEnergistics.Power.XeEnergyPoolService.MarkDirty();
            XenoEnergistics.Display.XeDisplayClusterManager.MarkDirty();
            _topologyDirty = true;
        }

        private bool HasEffectivePower(Item item)
        {
            if (item == null || item.Removed || item.ParentInventory != null)
            {
                return false;
            }

            int subId = item.Submarine?.ID ?? 0;

            if (subId != 0 &&
                _subIdsWithHeavyNodesBlocked.Contains(subId) &&
                item.GetComponent<XeAutoAssemblerComponent>() != null)
            {
                return false;
            }

            if (item.GetComponent<XeControllerComponent>() is { } ctrl)
            {
                return ctrl.IsSupplyingWirelessPower || ctrl.HasPower || ctrl.IsOnEmergencyUps;
            }

            var powered = item.GetComponent<Powered>();
            if (powered == null || powered.HasPower)
            {
                return true;
            }

            if (subId != 0 && _subIdsWithWirelessPower.Contains(subId))
            {
                return true;
            }

            if (subId != 0 && _subIdsOnControllerUps.Contains(subId))
            {
                return item.GetComponent<XeDriveComponent>() != null ||
                       IsTerminal(item);
            }

            return false;
        }

        private static bool IsDeployedXeNodeItem(Item? item)
        {
            if (item == null || item.Removed || item.ParentInventory != null)
            {
                return false;
            }

            return item.GetComponent<XeControllerComponent>() != null ||
                   item.GetComponent<XeDisplayPanelComponent>() != null ||
                   IsTerminal(item) ||
                   XeLinkerComponent.IsDrive(item) ||
                   XeLinkerComponent.IsAutoAssembler(item);
        }

        private static int CountDeployedXeItems()
        {
            var nodes = XeNodeRegistry.GetNodes();
            int count = 0;
            for (int i = 0; i < nodes.Count; i++)
            {
                var item = nodes[i];
                if (item != null && !item.Removed && item.ParentInventory == null)
                {
                    count++;
                }
            }
            return count;
        }

        public static Vector2 ComputeLocalPositionFromWorld(Vector2 worldPos, Vector2 submarineWorldPos)
        {
            return worldPos - submarineWorldPos;
        }

        private static bool TryRepairAttachedSubmarine(Item? item)
        {
            if (item == null || item.Removed || item.ParentInventory != null || item.Submarine != null)
            {
                return false;
            }

            // Only repair wall-attached hardware (never interfere with loose dynamic items)
            if (item.body != null || item.GetComponent<Holdable>() is not { Attached: true })
            {
                return false;
            }

            Vector2 worldPos = item.WorldPosition;
            Submarine? sub = item.CurrentHull?.Submarine
                ?? Hull.FindHull(worldPos, item.CurrentHull)?.Submarine
                ?? Structure.GetAttachTarget(worldPos)?.Submarine;
            if (sub == null)
            {
                return false;
            }

            Vector2 localDisplayPos = ComputeLocalPositionFromWorld(worldPos, sub.Position);
            item.Submarine = sub;
            item.SetTransform(ConvertUnits.ToSimUnits(localDisplayPos), item.Rotation, findNewHull: false, setPrevTransform: true, forceSubmarine: sub);
            if (item.CurrentHull == null)
            {
                item.CurrentHull = Hull.FindHull(item.WorldPosition, null);
            }
            return true;
        }
    }
}
