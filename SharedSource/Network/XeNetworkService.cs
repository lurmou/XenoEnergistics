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
    public sealed class XeNetworkService : INetworkService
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
                return GetGridForEntity(terminalId);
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

        public XeCommandResult ExecuteUpdateControllerConfig(Character? actor, ushort controllerId, XeControllerConfig config)
        {
            if (config == null || controllerId == 0)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            var ctrlItem = Entity.FindEntityByID(controllerId) as Item;
            var ctrlComp = ctrlItem != null && !ctrlItem.Removed ? ctrlItem.GetComponent<XeControllerComponent>() : null;
            if (ctrlItem == null || ctrlComp == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            var grid = GetGridForEntity(controllerId);
            if (actor != null)
            {
                if (!XePermissionGuard.IsCharacterInteractionEligible(actor))
                {
                    return XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated");
                }

                bool viaTerminal = XeServices.Storage != null && XeServices.Storage.CanActorAccessEntityViaTerminal(actor, controllerId);
                if (!viaTerminal && !CanInteractWithEntity(actor, controllerId))
                {
                    return XeCommandResult.Fail(XeResultCode.OutOfRange, "xe.result.outofrange");
                }

                if (grid != null && !HasAdminPermission(actor, grid.GridId))
                {
                    return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
                }
            }

            ctrlComp.ApplyConfig(config);
            FlushTopologyIfDirty();
            OnControllerConfigSynced?.Invoke(controllerId, ctrlComp.GetConfig());
            return XeCommandResult.Ok(1, "xe.msg.controllerupdated");
        }

        public XeCommandResult ExecuteUpdateWirelessBridgeConfig(Character? actor, ushort bridgeId, int channel)
        {
            if (bridgeId == 0)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            var bridgeItem = Entity.FindEntityByID(bridgeId) as Item;
            var bridgeCtrl = bridgeItem != null && !bridgeItem.Removed ? bridgeItem.GetComponent<XeControllerComponent>() : null;
            if (bridgeItem == null || bridgeCtrl == null || !bridgeCtrl.HasWirelessBridgeModule)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            var grid = GetGridForEntity(bridgeId);
            if (actor != null)
            {
                if (!XePermissionGuard.IsCharacterInteractionEligible(actor))
                {
                    return XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated");
                }

                bool viaTerminal = XeServices.Storage != null && XeServices.Storage.CanActorAccessEntityViaTerminal(actor, bridgeId);
                if (!viaTerminal && !CanInteractWithEntity(actor, bridgeId))
                {
                    return XeCommandResult.Fail(XeResultCode.OutOfRange, "xe.result.outofrange");
                }

                if (grid != null && !HasAdminPermission(actor, grid.GridId))
                {
                    return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
                }
            }

            bridgeCtrl.BridgeChannel = Math.Clamp(channel, 1, 99);
            FlushTopologyIfDirty();
            OnWirelessBridgeConfigSynced?.Invoke(bridgeId, bridgeCtrl.BridgeChannel);
            return XeCommandResult.Ok(1, "xe.msg.bridgeupdated");
        }

        public XeCommandResult ExecuteUpdateDisplayConfig(Character? actor, ushort panelId, XenoEnergistics.Display.XeDisplayConfig config)
        {
            if (panelId == 0 || config == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            ushort masterId = XenoEnergistics.Display.XeDisplayClusterManager.ResolveMasterPanelId(panelId);
            var panelItem = Entity.FindEntityByID(masterId) as Item;
            var panelComp = panelItem != null && !panelItem.Removed ? panelItem.GetComponent<XeDisplayPanelComponent>() : null;
            if (panelItem == null || panelComp == null || !panelComp.IsMountedFast)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            if (actor != null)
            {
                if (!XePermissionGuard.IsCharacterInteractionEligible(actor))
                {
                    return XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated");
                }

                var grid = XenoEnergistics.Display.XeDisplayTelemetryService.ResolveGridForPanel(panelItem);
                if (!XeDebugMode.Enabled && !CanInteractWithDisplayCluster(actor, masterId, panelId))
                {
                    return XeCommandResult.Fail(XeResultCode.OutOfRange, "xe.result.outofrange");
                }

                if (grid != null && !HasAdminPermission(actor, grid.GridId))
                {
                    return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
                }
            }

            var clusterBefore = XenoEnergistics.Display.XeDisplayClusterManager.GetClusterForPanel(masterId);
            bool oldStandalone = panelComp.Standalone;
            int oldMergeGroup = Math.Clamp(panelComp.MergeGroup, 0, 3);

            panelComp.ApplyConfig(config);
            string syncedJson = XenoEnergistics.Display.XeDisplayConfigCodec.Serialize(panelComp.GetConfigSnapshot());
            OnDisplayConfigSynced?.Invoke(masterId, syncedJson);

            bool clusterPolicyChanged = panelComp.Standalone != oldStandalone || panelComp.MergeGroup != oldMergeGroup;
            if (clusterPolicyChanged && clusterBefore != null && clusterBefore.MemberEntityIds.Count > 1)
            {
                for (int i = 0; i < clusterBefore.MemberEntityIds.Count; i++)
                {
                    ushort memberId = clusterBefore.MemberEntityIds[i];
                    if (memberId == masterId) { continue; }
                    if (Entity.FindEntityByID(memberId) is not Item memberItem || memberItem.Removed) { continue; }
                    var memberComp = memberItem.GetComponent<XeDisplayPanelComponent>();
                    if (memberComp == null) { continue; }

                    var memberCfg = memberComp.GetConfigSnapshot();
                    memberCfg.Standalone = panelComp.Standalone;
                    memberCfg.MergeGroup = panelComp.MergeGroup;
                    memberComp.ApplyConfig(memberCfg);

                    string memberJson = XenoEnergistics.Display.XeDisplayConfigCodec.Serialize(memberComp.GetConfigSnapshot());
                    OnDisplayConfigSynced?.Invoke(memberId, memberJson);
                }
            }

            return XeCommandResult.Ok(1, "xe.display.msg.updated");
        }

        public void NotifyDisplayConfigSynced(ushort panelId, string configJson)
        {
            OnDisplayConfigSynced?.Invoke(panelId, configJson);
        }

        public XeCommandResult ExecuteToggleDisplaySwitch(Character? actor, ushort panelId, int channel, bool? explicitState)
        {
            if (panelId == 0)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            ushort masterId = XenoEnergistics.Display.XeDisplayClusterManager.ResolveMasterPanelId(panelId);
            var panelItem = Entity.FindEntityByID(masterId) as Item;
            var panelComp = panelItem != null && !panelItem.Removed ? panelItem.GetComponent<XeDisplayPanelComponent>() : null;
            if (panelItem == null || panelComp == null || !panelComp.IsMountedFast)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            if (actor != null)
            {
                if (!XePermissionGuard.IsCharacterInteractionEligible(actor))
                {
                    return XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated");
                }

                if (!XeDebugMode.Enabled && !CanInteractWithDisplayCluster(actor, masterId, panelId))
                {
                    return XeCommandResult.Fail(XeResultCode.OutOfRange, "xe.result.outofrange");
                }
            }

            panelComp.ToggleSwitch(channel, explicitState);
            string syncedJson = XenoEnergistics.Display.XeDisplayConfigCodec.Serialize(panelComp.GetConfigSnapshot());
            OnDisplayConfigSynced?.Invoke(masterId, syncedJson);
            return XeCommandResult.Ok(1, "xe.display.msg.switchtoggled");
        }

        public bool CanInteractWithDisplayCluster(Character? actor, ushort masterId, ushort panelId)
        {
            if (actor == null) { return false; }
            if (CanInteractWithEntity(actor, masterId) || CanInteractWithEntity(actor, panelId))
            {
                return true;
            }

            var cluster = XenoEnergistics.Display.XeDisplayClusterManager.GetClusterForPanel(masterId);
            if (cluster != null)
            {
                for (int i = 0; i < cluster.MemberEntityIds.Count; i++)
                {
                    if (CanInteractWithEntity(actor, cluster.MemberEntityIds[i]))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        public bool CanActorAccessSubmarineViaDisplayPanel(Character? actor, Submarine? targetSub)
        {
            if (actor == null || targetSub == null) { return false; }
            if (actor.SelectedItem is not Item sel || sel.Removed || sel.Submarine != targetSub) { return false; }
            if (sel.GetComponent<XeDisplayPanelComponent>() == null) { return false; }
            if (!XePermissionGuard.IsSameTeamForSubmarineAccess(actor, targetSub)) { return false; }
            return CanInteractWithEntity(actor, sel.ID);
        }

        public XeCommandResult ExecuteUpdatePowerHubMode(
            Character? actor,
            ushort hubId,
            XenoEnergistics.Power.XePowerHubMode mode,
            float reserveRatio = -1f,
            float chargeRateLimitRatio = -1f)
        {
            if (hubId == 0 || !Enum.IsDefined(typeof(XenoEnergistics.Power.XePowerHubMode), mode))
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            var hubItem = Entity.FindEntityByID(hubId) as Item;
            var hubComp = hubItem != null && !hubItem.Removed ? hubItem.GetComponent<XeControllerComponent>() : null;
            if (hubItem == null || hubComp == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            var grid = GetGridForEntity(hubId);
            if (actor != null)
            {
                if (!XePermissionGuard.IsCharacterInteractionEligible(actor))
                {
                    return XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated");
                }

                bool viaTerminal = XeServices.Storage != null && XeServices.Storage.CanActorAccessEntityViaTerminal(actor, hubId);
                bool viaPanel = CanActorAccessSubmarineViaDisplayPanel(actor, hubItem.Submarine);
                if (!XeDebugMode.Enabled && !viaTerminal && !viaPanel && !CanInteractWithEntity(actor, hubId))
                {
                    return XeCommandResult.Fail(XeResultCode.OutOfRange, "xe.result.outofrange");
                }

                if (grid != null && !HasAdminPermission(actor, grid.GridId))
                {
                    return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
                }
            }

            float nextReserve = reserveRatio >= 0f ? Math.Clamp(reserveRatio, 0f, 0.80f) : Math.Clamp(hubComp.ReserveRatio, 0f, 0.80f);
            float nextChargeCap = chargeRateLimitRatio >= 0f ? Math.Clamp(chargeRateLimitRatio, 0.0f, 1.0f) : Math.Clamp(hubComp.ChargeRateLimitRatio, 0.0f, 1.0f);

            hubComp.HubMode = mode;
            hubComp.ReserveRatio = nextReserve;
            hubComp.ChargeRateLimitRatio = nextChargeCap;

            if (hubItem.Submarine != null)
            {
                var allHubs = XeNodeRegistry.GetControllers();
                for (int i = 0; i < allHubs.Count; i++)
                {
                    var other = allHubs[i];
                    if (other != null && !other.Removed && other.ID != hubId && other.Submarine == hubItem.Submarine &&
                        other.GetComponent<XeControllerComponent>() is { } otherComp)
                    {
                        otherComp.HubMode = mode;
                        otherComp.ReserveRatio = nextReserve;
                        otherComp.ChargeRateLimitRatio = nextChargeCap;
                    }
                }
            }

            OnPowerHubModeSynced?.Invoke(hubId, (int)mode, nextReserve, nextChargeCap);
            if (hubItem.Submarine != null)
            {
                var allHubs = XeNodeRegistry.GetControllers();
                for (int i = 0; i < allHubs.Count; i++)
                {
                    var other = allHubs[i];
                    if (other != null && !other.Removed && other.ID != hubId && other.Submarine == hubItem.Submarine &&
                        other.GetComponent<XeControllerComponent>() != null)
                    {
                        OnPowerHubModeSynced?.Invoke(other.ID, (int)mode, nextReserve, nextChargeCap);
                    }
                }
            }
            return XeCommandResult.Ok(1, "xe.powerhub.msg.modeupdated");
        }

        public bool IsNodeOnline(ushort entityId)
        {
            return _nodeStates.TryGetValue(entityId, out var state) && state.IsOnline;
        }

        public bool HasWirelessPower(ushort entityId)
        {
            if (entityId == 0) { return false; }
            if (Entity.FindEntityByID(entityId) is not Item item || item.Removed || item.ParentInventory != null || item.Submarine == null)
            {
                return false;
            }
            return _subIdsWithWirelessPower.Contains(item.Submarine.ID);
        }

        public float GetWirelessPowerVoltage(ushort entityId)
        {
            if (entityId == 0) { return 0f; }
            if (Entity.FindEntityByID(entityId) is not Item item || item.Removed || item.ParentInventory != null || item.Submarine == null)
            {
                return 0f;
            }
            return _wirelessVoltageBySub.TryGetValue(item.Submarine.ID, out float v) ? v : 0f;
        }

        public XeNodeRuntimeState? GetNodeState(ushort entityId)
        {
            return _nodeStates.TryGetValue(entityId, out var state) ? state : null;
        }

        public IReadOnlyList<XeGridSnapshot> GetAllGrids()
        {
            return _allGrids;
        }

        public bool CanLinkBusToContainer(ushort busId, ushort containerItemId, out XeLinkFailReason reason)
        {
            var busItem = Entity.FindEntityByID(busId) as Item;
            var containerItem = Entity.FindEntityByID(containerItemId) as Item;

            if (busItem == null || busItem.Removed || !XeLinkerComponent.IsController(busItem))
            {
                reason = XeLinkFailReason.InvalidEntity;
                return false;
            }

            if (containerItem == null || containerItem.Removed)
            {
                reason = XeLinkFailReason.InvalidEntity;
                return false;
            }

            if (XeLinkerComponent.IsPowerContainer(containerItem))
            {
                if (!XeDebugMode.Enabled && !_boundaryGuard.CanLink(busItem, containerItem, out reason))
                {
                    return false;
                }

                float hubDist = XeDebugMode.Enabled ? 0f : Vector2.Distance(busItem.WorldPosition, containerItem.WorldPosition);
                if (!XeDebugMode.Enabled && hubDist > 500f)
                {
                    reason = XeLinkFailReason.OutOfRange;
                    return false;
                }

                reason = XeLinkFailReason.None;
                return true;
            }

            if (!XeLinkerComponent.IsLinkableContainer(containerItem))
            {
                reason = XeLinkFailReason.NoItemContainer;
                return false;
            }

            bool boundaryOk = _boundaryGuard.CanLink(busItem, containerItem, out var boundaryReason);
            float distance = XeDebugMode.Enabled ? 0f : Vector2.Distance(busItem.WorldPosition, containerItem.WorldPosition);

            return _linkJournal.CanAddLink(
                busId,
                containerItemId,
                distance,
                boundaryOk,
                boundaryReason,
                out reason,
                ignoreLimits: XeDebugMode.Enabled);
        }

        public bool TryLinkBusToContainer(ushort busId, ushort containerItemId, out XeLinkFailReason reason)
        {
            if (!CanLinkBusToContainer(busId, containerItemId, out reason))
            {
                return false;
            }

            var busItem = Entity.FindEntityByID(busId) as Item;
            var containerItem = Entity.FindEntityByID(containerItemId) as Item;
            if (busItem != null && !busItem.Removed &&
                busItem.GetComponent<XeControllerComponent>() is { } hub &&
                XeLinkerComponent.IsPowerContainer(containerItem))
            {
                hub.SetExplicitCoupledContainer(containerItemId);
                _topologyDirty = true;
                OnDynamicLinkChanged?.Invoke(busId, containerItemId, true);
                reason = XeLinkFailReason.None;
                return true;
            }

            if (!_linkJournal.TryAddLink(busId, containerItemId, out reason, ignoreLimits: XeDebugMode.Enabled))
            {
                return false;
            }

            if (busItem != null && containerItem != null && !busItem.linkedTo.Contains(containerItem))
            {
                busItem.linkedTo.Add(containerItem);
            }

            if (busItem?.GetComponent<XeControllerComponent>() is { } hostCtrl &&
                containerItem?.GetComponent<ItemContainer>() is { } cont &&
                !hostCtrl.HasCabinetConfig(containerItemId))
            {
                string vanillaTags = XenoEnergistics.Storage.AutoZoningService.ComputeTagsFromVanillaContainerTags(cont);
                if (!string.IsNullOrEmpty(vanillaTags))
                {
                    var initCfg = hostCtrl.GetCabinetConfig(containerItemId);
                    initCfg.AllowTags = vanillaTags;
                    hostCtrl.SetCabinetConfig(containerItemId, initCfg);
                }
            }

            _topologyDirty = true;
            OnDynamicLinkChanged?.Invoke(busId, containerItemId, true);
            return true;
        }

        public bool TryUnlinkBusFromContainer(ushort busId, ushort containerItemId)
        {
            var busItem = Entity.FindEntityByID(busId) as Item;
            var containerItem = Entity.FindEntityByID(containerItemId) as Item;
            var hub = busItem != null && !busItem.Removed ? busItem.GetComponent<XeControllerComponent>() : null;
            if (hub != null &&
                (XeLinkerComponent.IsPowerContainer(containerItem) || hub.LinkedPowerContainerId == containerItemId))
            {
                if (hub.LinkedPowerContainerId == 0 && (busItem!.linkedTo == null || (containerItem != null && !busItem.linkedTo.Contains(containerItem))))
                {
                    return false;
                }
                hub.SetExplicitCoupledContainer(0);
                _topologyDirty = true;
                OnDynamicLinkChanged?.Invoke(busId, containerItemId, false);
                return true;
            }

            bool removed = _linkJournal.TryRemoveLink(busId, containerItemId);
            hub?.RemoveCabinetConfig(containerItemId);

            if (busItem != null && containerItem != null && busItem.linkedTo.Contains(containerItem))
            {
                busItem.RemoveLinked(containerItem);
                removed = true;
            }

            if (!removed) { return false; }

            _topologyDirty = true;
            OnDynamicLinkChanged?.Invoke(busId, containerItemId, false);
            return true;
        }

        public XeCommandResult ExecuteBulkContainerLink(Character? actor, ushort terminalId, bool linkAll)
        {
            if (terminalId == 0 || Item.ItemList == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            if (actor != null)
            {
                if (!XePermissionGuard.IsCharacterInteractionEligible(actor))
                {
                    return XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated");
                }

                if (!XeDebugMode.Enabled && !CanInteractWithEntity(actor, terminalId))
                {
                    return XeCommandResult.Fail(XeResultCode.OutOfRange, "xe.result.outofrange");
                }
            }

            var grid = ResolveGridForTerminal(terminalId, actor);
            if (grid == null || !grid.IsOnline || grid.OnlineControllerIds.Count == 0)
            {
                return XeCommandResult.Fail(XeResultCode.NetworkOffline, "xe.result.networkoffline");
            }

            if (actor != null && !HasAdminPermission(actor, grid.GridId))
            {
                return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
            }

            var hosts = new List<Item>(grid.OnlineControllerIds.Count);
            for (int i = 0; i < grid.OnlineControllerIds.Count; i++)
            {
                if (Entity.FindEntityByID(grid.OnlineControllerIds[i]) is Item host &&
                    !host.Removed &&
                    host.GetComponent<XeControllerComponent>() != null)
                {
                    hosts.Add(host);
                }
            }

            if (hosts.Count == 0)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            int changed = 0;
            if (linkAll)
            {
                var allowedSubs = new HashSet<Submarine>();
                for (int h = 0; h < hosts.Count; h++)
                {
                    if (hosts[h].Submarine is { } hs)
                    {
                        bool hostIsOutpost = hs.Info?.IsOutpost ?? false;
                        foreach (var cs in hs.GetConnectedSubs())
                        {
                            if (cs?.Info != null &&
                                cs.Info.IsOutpost == hostIsOutpost &&
                                SubmarineBoundaryGuard.IsPlayerManagedSubmarine(cs, grid.TeamId))
                            {
                                allowedSubs.Add(cs);
                            }
                        }
                    }
                }
                for (int i = 0; i < Item.ItemList.Count; i++) // xe-scan-ok: explicit user-triggered bulk-link action
                {
                    var cont = Item.ItemList[i];
                    if (!IsDebugAutoMountContainer(cont)) { continue; }
                    if (allowedSubs.Count > 0 && (cont.Submarine == null || !allowedSubs.Contains(cont.Submarine))) { continue; }
                    if (GetBusesForContainer(cont.ID).Count > 0) { continue; }

                    // Pick nearest controller host with spare capacity in O(H) without sorting every container.
                    var contPos = cont.WorldPosition;
                    if (hosts.Count == 1)
                    {
                        if (TryLinkBusToContainer(hosts[0].ID, cont.ID, out _)) { changed++; }
                        continue;
                    }

                    int bestIdx = -1;
                    float bestDistSq = float.MaxValue;
                    for (int h = 0; h < hosts.Count; h++)
                    {
                        float dSq = Microsoft.Xna.Framework.Vector2.DistanceSquared(hosts[h].WorldPosition, contPos);
                        if (dSq < bestDistSq)
                        {
                            bestDistSq = dSq;
                            bestIdx = h;
                        }
                    }

                    if (bestIdx >= 0 && TryLinkBusToContainer(hosts[bestIdx].ID, cont.ID, out _))
                    {
                        changed++;
                        continue;
                    }

                    for (int h = 0; h < hosts.Count; h++)
                    {
                        if (h == bestIdx) { continue; }
                        if (TryLinkBusToContainer(hosts[h].ID, cont.ID, out _))
                        {
                            changed++;
                            break;
                        }
                    }
                }
            }
            else
            {
                var toUnlink = new List<ushort>();
                for (int h = 0; h < hosts.Count; h++)
                {
                    toUnlink.Clear();
                    var linked = GetLinkedContainers(hosts[h].ID);
                    for (int c = 0; c < linked.Count; c++)
                    {
                        toUnlink.Add(linked[c]);
                    }
                    for (int c = 0; c < toUnlink.Count; c++)
                    {
                        ushort cabId = toUnlink[c];
                        if (Entity.FindEntityByID(cabId) is Item cabItem && XeLinkerComponent.IsPowerContainer(cabItem))
                        {
                            continue;
                        }
                        if (TryUnlinkBusFromContainer(hosts[h].ID, cabId))
                        {
                            changed++;
                        }
                    }
                }
            }

            if (changed > 0)
            {
                FlushTopologyIfDirty();
                return XeCommandResult.Ok(changed, linkAll ? "xe.msg.subcabslinked" : "xe.msg.subcabsunlinked");
            }

            return XeCommandResult.Ok(0, linkAll ? "xe.msg.nosubcabsfound" : "xe.msg.nosubcabsunlinked");
        }

        public IReadOnlyList<ushort> GetLinkedContainers(ushort busId)
        {
            return _linkJournal.GetLinkedContainers(busId);
        }

        public IReadOnlyList<ushort> GetBusesForContainer(ushort containerItemId)
        {
            return _linkJournal.GetBusesForContainer(containerItemId);
        }

        public bool IsContainerManaged(ushort containerItemId)
        {
            return containerItemId != 0 && _linkJournal.HasContainerLink(containerItemId);
        }

        public bool TryGetPrimaryHostForContainer(ushort containerItemId, out ushort hostId)
        {
            if (containerItemId == 0)
            {
                hostId = 0;
                return false;
            }
            return _linkJournal.TryGetPrimaryBusForContainer(containerItemId, out hostId);
        }

        public bool IsFabricatorManaged(ushort fabricatorItemId)
        {
            return fabricatorItemId != 0 && _managedFabricatorIds.Contains(fabricatorItemId);
        }

        public IReadOnlyList<(ushort BusId, ushort ContainerItemId)> GetAllActiveDynamicLinks()
        {
            return _linkJournal.GetAllLinks();
        }

        public void ApplyRemoteLinkDelta(ushort busId, ushort containerItemId, bool isLinked)
        {
            var busItem = Entity.FindEntityByID(busId) as Item;
            var containerItem = Entity.FindEntityByID(containerItemId) as Item;

            var hub = busItem != null && !busItem.Removed ? busItem.GetComponent<XeControllerComponent>() : null;
            if (hub != null &&
                (XeLinkerComponent.IsPowerContainer(containerItem) || (!isLinked && hub.LinkedPowerContainerId == containerItemId)))
            {
                hub.SetExplicitCoupledContainer(isLinked ? containerItemId : (ushort)0);
                _topologyDirty = true;
                if (!Authority.IsServerAuthority)
                {
                    RebuildTopology();
                }
                OnDynamicLinkChanged?.Invoke(busId, containerItemId, isLinked);
                return;
            }

            if (isLinked)
            {
                _linkJournal.TryAddLink(busId, containerItemId, out _);
                if (busItem != null && containerItem != null && !busItem.linkedTo.Contains(containerItem))
                {
                    busItem.linkedTo.Add(containerItem);
                }
            }
            else
            {
                _linkJournal.TryRemoveLink(busId, containerItemId);
                hub?.RemoveCabinetConfig(containerItemId);
                if (busItem != null && containerItem != null)
                {
                    busItem.RemoveLinked(containerItem);
                }
            }

            _topologyDirty = true;
            if (!Authority.IsServerAuthority)
            {
                RebuildTopology();
            }
            OnDynamicLinkChanged?.Invoke(busId, containerItemId, isLinked);
        }

        public void ApplyRemoteFullLinkSync(IReadOnlyList<(ushort BusId, ushort ContainerItemId)> links)
        {
            // Clear native linkedTo for existing XE journal entries before replacing.
            foreach (var (busId, containerId) in _linkJournal.GetAllLinks())
            {
                var busItem = Entity.FindEntityByID(busId) as Item;
                var containerItem = Entity.FindEntityByID(containerId) as Item;
                if (busItem != null && containerItem != null)
                {
                    busItem.RemoveLinked(containerItem);
                }
            }

            _linkJournal.ReplaceAllLinks(links);

            foreach (var (busId, containerId) in _linkJournal.GetAllLinks())
            {
                var busItem = Entity.FindEntityByID(busId) as Item;
                var containerItem = Entity.FindEntityByID(containerId) as Item;
                if (busItem != null && containerItem != null && !busItem.linkedTo.Contains(containerItem))
                {
                    busItem.linkedTo.Add(containerItem);
                }
            }

            _hydratedInitialLinks = true;
            _topologyDirty = true;
            if (!Authority.IsServerAuthority)
            {
                RebuildTopology();
            }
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

        private void TickWirelessPower(float deltaTime)
        {
            _subIdsWithWirelessPower.Clear();
            _subIdsWithHeavyNodesBlocked.Clear();
            _subIdsWithHealthyHeavyController.Clear();
            _subIdsOnControllerUps.Clear();
            _wirelessVoltageBySub.Clear();
            _controllersBuffer.Clear();

            var xeNodes = XeNodeRegistry.GetNodes();
            if (xeNodes.Count == 0)
            {
                if (_lastHubSupplyState.Count > 0)
                {
                    _lastHubSupplyState.Clear();
                    _topologyDirty = true;
                }
                return;
            }

            foreach (var list in _hubsBySub.Values)
            {
                list.Clear();
            }
            _unwiredWattsBySub.Clear();
            _unwiredCountBySub.Clear();

            for (int i = 0; i < xeNodes.Count; i++)
            {
                var item = xeNodes[i];
                if (item == null || item.Removed || item.ParentInventory != null)
                {
                    continue;
                }

                if (item.Submarine == null && TryRepairAttachedSubmarine(item))
                {
                    _topologyDirty = true;
                }

                if (item.Submarine == null)
                {
                    continue;
                }

                int subId = item.Submarine.ID;
                XeNodeRegistry.GetCachedPowerComponents(item, out var ctrl, out var powered);
                if (ctrl != null)
                {
                    _controllersBuffer.Add(ctrl);
                    if (!_hubsBySub.TryGetValue(subId, out var hubList))
                    {
                        hubList = new List<XeControllerComponent>(2);
                        _hubsBySub[subId] = hubList;
                    }
                    hubList.Add(ctrl);
                    continue;
                }

                if (powered == null || powered.HasPower)
                {
                    continue;
                }

                float watts = XenoEnergistics.Power.XePowerTelemetry.GetActiveXeNodeWatts(item, out _, out _);

                _unwiredWattsBySub.TryGetValue(subId, out float prevW);
                _unwiredWattsBySub[subId] = prevW + watts;
                _unwiredCountBySub.TryGetValue(subId, out int prevCnt);
                _unwiredCountBySub[subId] = prevCnt + 1;
            }

            _seenHubIds.Clear();
            foreach (var kvp in _hubsBySub)
            {
                int subId = kvp.Key;
                var hubs = kvp.Value;
                if (hubs.Count == 0) { continue; }
                float xeNodeWatts = _unwiredWattsBySub.TryGetValue(subId, out float w) ? w : 0f;
                int xeNodeCount = _unwiredCountBySub.TryGetValue(subId, out int c) ? c : 0;
                float shipWirelessWatts = XenoEnergistics.Power.XeWirelessPowerGridService.ComputeSubmarineUnwiredDemandWatts(subId, out int shipConsumerCount);

                int wiredShipCount = 0;
                int fallbackCandidateCount = 0;
                bool hasSubEnergyPool = XenoEnergistics.Power.XeEnergyPoolService.GetSnapshot(subId).StoredWMin > 0.05f;
                for (int i = 0; i < hubs.Count; i++)
                {
                    var h = hubs[i];
                    if (!h.IsHealthy) { continue; }
                    h.EnsureModulesFresh();
                    if (h.IsWirelessPowerUnlocked && h.HasPower && XenoEnergistics.Power.XeWirelessPowerGridService.HasWiredPowerInputLink(h))
                    {
                        wiredShipCount++;
                    }
                    if ((h.HasWiredPowerInput && h.HasPower) || h.ResolveCoupledPowerContainer() != null || hasSubEnergyPool)
                    {
                        fallbackCandidateCount++;
                    }
                }
                bool preferWiredForShip = wiredShipCount > 0;
                int shipDivider = Math.Max(1, preferWiredForShip ? wiredShipCount : fallbackCandidateCount);
                int xeDivider = Math.Max(1, fallbackCandidateCount);

                float bestVoltage = 0f;
                bool anySupplying = false;
                for (int i = 0; i < hubs.Count; i++)
                {
                    var h = hubs[i];
                    bool receivesShipShare = !preferWiredForShip || (h.IsWirelessPowerUnlocked && h.HasPower && XenoEnergistics.Power.XeWirelessPowerGridService.HasWiredPowerInputLink(h));
                    float assignedShipW = receivesShipShare ? shipWirelessWatts / shipDivider : 0f;
                    int assignedShipCount = receivesShipShare ? shipConsumerCount : 0;
                    h.UpdateWirelessSupply(deltaTime, xeNodeWatts / xeDivider, xeNodeCount, assignedShipW, assignedShipCount, 1);
                    ushort hubId = h.Item.ID;
                    _seenHubIds.Add(hubId);

                    bool nowSupplying = h.IsSupplyingWirelessPower;
                    if (_lastHubSupplyState.TryGetValue(hubId, out bool prevSupplying))
                    {
                        if (prevSupplying != nowSupplying)
                        {
                            _topologyDirty = true;
                        }
                    }
                    else if (nowSupplying)
                    {
                        _topologyDirty = true;
                    }
                    _lastHubSupplyState[hubId] = nowSupplying;

                    if (nowSupplying)
                    {
                        anySupplying = true;
                        if (h.EffectiveWirelessVoltage > bestVoltage)
                        {
                            bestVoltage = h.EffectiveWirelessVoltage;
                        }
                    }
                }

                if (anySupplying)
                {
                    _subIdsWithWirelessPower.Add(subId);
                    _wirelessVoltageBySub[subId] = bestVoltage;
                }
            }

            for (int i = 0; i < _controllersBuffer.Count; i++)
            {
                var ctrl = _controllersBuffer[i];
                if (ctrl.Item == null || ctrl.Item.Removed || ctrl.Item.Submarine == null)
                {
                    continue;
                }

                int subId = ctrl.Item.Submarine.ID;
                bool hasMainPower = ctrl.HasPower || ctrl.ActiveSource == XePowerHubSource.GridWire;
                ctrl.TickEmergencyUps(deltaTime, hasMainPower);
                if (ctrl.IsOnEmergencyUps)
                {
                    _subIdsOnControllerUps.Add(subId);
                }
                if (ctrl.CanRunHeavyNodes)
                {
                    _subIdsWithHealthyHeavyController.Add(subId);
                }
                else
                {
                    _subIdsWithHeavyNodesBlocked.Add(subId);
                }
            }
            _subIdsWithHeavyNodesBlocked.ExceptWith(_subIdsWithHealthyHeavyController);

            if (_lastHubSupplyState.Count != _seenHubIds.Count)
            {
                _removedHubIdsBuffer.Clear();
                foreach (var id in _lastHubSupplyState.Keys)
                {
                    if (!_seenHubIds.Contains(id)) { _removedHubIdsBuffer.Add(id); }
                }
                for (int i = 0; i < _removedHubIdsBuffer.Count; i++)
                {
                    _lastHubSupplyState.Remove(_removedHubIdsBuffer[i]);
                    _topologyDirty = true;
                }
            }
        }

        private bool HasPowerOrConditionChanged()
        {
            foreach (var (entityId, state) in _nodeStates)
            {
                if (Entity.FindEntityByID(entityId) is not Item item || item.Removed)
                {
                    return true;
                }

                bool hasPower = HasEffectivePower(item);
                if (hasPower != state.HasPower)
                {
                    return true;
                }

                bool condOk = item.ConditionPercentage >= XeGridBuilder.MinConditionPercentage;
                bool prevCondOk = state.ConditionPercentage >= XeGridBuilder.MinConditionPercentage;
                if (condOk != prevCondOk)
                {
                    return true;
                }

                if (_bridgePositions.TryGetValue(entityId, out var prevBridge) &&
                    (prevBridge.SubId != (item.Submarine?.ID ?? 0) ||
                     Vector2.DistanceSquared(item.Position, prevBridge.LocalPos) > 16f))
                {
                    return true;
                }
            }

            return false;
        }

        public static bool IsHardLinkSecurityViolation(
            CharacterTeamType busTeam,
            CharacterTeamType targetTeam,
            XeLinkFailReason reason)
        {
            if (busTeam == CharacterTeamType.None || targetTeam == CharacterTeamType.None)
            {
                return false;
            }
            if (reason == XeLinkFailReason.OutpostProtected)
            {
                return busTeam != targetTeam;
            }
            return busTeam != targetTeam;
        }

        private void HydrateAndPruneNativeLinks()
        {
            if (!XeSessionLifecycle.CanCommitCacheFresh) { return; }
            bool wasHydratedBefore = _hydratedInitialLinks;
            _hydratedInitialLinks = true;
            bool allowPermanentCleanup = !XeRuntime.IsItemRemovalBlocked();

            var xeNodes = XeNodeRegistry.GetNodes();
            List<ushort>? configuredIdsBuf = null;
            HashSet<Submarine>? allowedPendingSubs = null;

            for (int i = 0; i < xeNodes.Count; i++)
            {
                var item = xeNodes[i];
                if (item == null || item.Removed || !XeLinkerComponent.IsController(item))
                {
                    continue;
                }

                var hostCtrl = item.GetComponent<XeControllerComponent>();
                if (item.linkedTo != null && item.linkedTo.Count > 0)
                {
                    for (int j = item.linkedTo.Count - 1; j >= 0; j--)
                    {
                        if (item.linkedTo[j] is not Item targetItem ||
                            targetItem.Removed ||
                            !XeLinkerComponent.IsLinkableContainer(targetItem))
                        {
                            continue;
                        }

                        if (_boundaryGuard.CanLink(item, targetItem, out var failReason))
                        {
                            // Re-bind anchored cross-sub/shuttle rules before activating the mounted route.
                            if (hostCtrl != null && hostCtrl.HasPendingExternalRules && !hostCtrl.HasCabinetConfig(targetItem.ID))
                            {
                                hostCtrl.TryClaimPendingExternalRule(targetItem, allowCrossSubNameFallback: true);
                            }
                            if (!_linkJournal.IsLinked(item.ID, targetItem.ID))
                            {
                                _linkJournal.TryAddLink(item.ID, targetItem.ID, out _, ignoreLimits: true);
                                if (wasHydratedBefore && Authority.IsServerAuthority)
                                {
                                    OnDynamicLinkChanged?.Invoke(item.ID, targetItem.ID, true);
                                }
                            }
                        }
                        else if (allowPermanentCleanup &&
                                 IsHardLinkSecurityViolation(
                                     item.Submarine?.TeamID ?? CharacterTeamType.None,
                                     targetItem.Submarine?.TeamID ?? CharacterTeamType.None,
                                     failReason))
                        {
                            // Strictly strip cross-team / NPC-outpost links immediately.
                            // Transient disconnects (undocked same-team shuttle, TeamID==None before
                            // SetOutpostTeam, unloaded Home & Harbor modules) preserve linkedTo & rules.
                            hostCtrl?.RemoveCabinetConfig(targetItem.ID);
                            item.RemoveLinked(targetItem);
                        }
                    }
                }

                if (hostCtrl != null)
                {
                    // Pass A: Rehydrate configured cabinet IDs whose native linkedTo edge was dropped
                    // (e.g., cross-IsOutpost SaveLinkedEntities or third-party mod interference).
                    var configuredIds = hostCtrl.GetConfiguredCabinetIds();
                    if (configuredIds.Count > 0)
                    {
                        configuredIdsBuf ??= new List<ushort>();
                        configuredIdsBuf.Clear();
                        foreach (ushort cabId in configuredIds)
                        {
                            configuredIdsBuf.Add(cabId);
                        }
                        for (int c = 0; c < configuredIdsBuf.Count; c++)
                        {
                            ushort cabId = configuredIdsBuf[c];
                            if (_linkJournal.IsLinked(item.ID, cabId)) { continue; }
                            if (Entity.FindEntityByID(cabId) is not Item targetItem ||
                                targetItem.Removed ||
                                !XeLinkerComponent.IsLinkableContainer(targetItem))
                            {
                                continue;
                            }
                            if (!_boundaryGuard.CanLink(item, targetItem, out _) ||
                                !hostCtrl.MatchesSavedAnchorOrLegacy(cabId, targetItem))
                            {
                                continue;
                            }
                            if (item.linkedTo != null && !item.linkedTo.Contains(targetItem))
                            {
                                item.linkedTo.Add(targetItem);
                            }
                            _linkJournal.TryAddLink(item.ID, targetItem.ID, out _, ignoreLimits: true);
                            if (wasHydratedBefore && Authority.IsServerAuthority)
                            {
                                OnDynamicLinkChanged?.Invoke(item.ID, targetItem.ID, true);
                            }
                        }
                    }

                    // Pass B: Rehydrate pending external anchor rules (e.g., MainSub <-> Player Outpost
                    // or docked shuttle after vanilla SaveLinkedEntities dropped cross-IsOutpost links).
                    if (hostCtrl.HasPendingExternalRules && item.Submarine != null && Item.ItemList != null)
                    {
                        allowedPendingSubs ??= new HashSet<Submarine>();
                        allowedPendingSubs.Clear();
                        CharacterTeamType busTeam = item.Submarine.TeamID;
                        foreach (var cs in item.Submarine.GetConnectedSubs())
                        {
                            if (cs != null && SubmarineBoundaryGuard.IsPlayerManagedSubmarine(cs, busTeam))
                            {
                                allowedPendingSubs.Add(cs);
                            }
                        }

                        if (allowedPendingSubs.Count > 0)
                        {
                            for (int idx = 0; idx < Item.ItemList.Count; idx++)
                            {
                                var cand = Item.ItemList[idx];
                                if (cand == null || cand.Removed || !XeLinkerComponent.IsLinkableContainer(cand)) { continue; }
                                if (cand.Submarine == null || !allowedPendingSubs.Contains(cand.Submarine)) { continue; }
                                if (_linkJournal.IsLinked(item.ID, cand.ID) || hostCtrl.HasCabinetConfig(cand.ID)) { continue; }
                                if (!_boundaryGuard.CanLink(item, cand, out _)) { continue; }

                                if (hostCtrl.TryClaimPendingExternalRule(cand, allowCrossSubNameFallback: false))
                                {
                                    if (item.linkedTo != null && !item.linkedTo.Contains(cand))
                                    {
                                        item.linkedTo.Add(cand);
                                    }
                                    _linkJournal.TryAddLink(item.ID, cand.ID, out _, ignoreLimits: true);
                                    if (wasHydratedBefore && Authority.IsServerAuthority)
                                    {
                                        OnDynamicLinkChanged?.Invoke(item.ID, cand.ID, true);
                                    }
                                    if (!hostCtrl.HasPendingExternalRules) { break; }
                                }
                            }
                        }
                    }
                }
            }

            StripInvalidLinks(emitDeltaEvents: Authority.IsServerAuthority);
        }

        private void StripInvalidLinks(bool emitDeltaEvents)
        {
            bool allowPermanentCleanup = !XeRuntime.IsItemRemovalBlocked();
            var snapshot = _linkJournal.GetAllLinks();
            for (int i = 0; i < snapshot.Count; i++)
            {
                var (busId, containerId) = snapshot[i];
                var busItem = Entity.FindEntityByID(busId) as Item;
                var containerItem = Entity.FindEntityByID(containerId) as Item;

                XeLinkFailReason failReason = XeLinkFailReason.None;
                bool valid = busItem != null &&
                    !busItem.Removed &&
                    containerItem != null &&
                    !containerItem.Removed &&
                    XeLinkerComponent.IsController(busItem) &&
                    XeLinkerComponent.IsLinkableContainer(containerItem) &&
                    _boundaryGuard.CanLink(busItem, containerItem, out failReason);

                if (valid) { continue; }

                // Always evict invalid edges from the live runtime journal immediately so zero
                // items or power ever traverse an undocked, unloaded, or cross-team link.
                _linkJournal.TryRemoveLink(busId, containerId);

                bool hardViolation = busItem != null &&
                    containerItem != null &&
                    IsHardLinkSecurityViolation(
                        busItem.Submarine?.TeamID ?? CharacterTeamType.None,
                        containerItem.Submarine?.TeamID ?? CharacterTeamType.None,
                        failReason);
                bool containerDeleted = containerItem is { Removed: true };

                if (allowPermanentCleanup && (hardViolation || containerDeleted))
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

                if (emitDeltaEvents)
                {
                    OnDynamicLinkChanged?.Invoke(busId, containerId, false);
                }
            }
        }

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
