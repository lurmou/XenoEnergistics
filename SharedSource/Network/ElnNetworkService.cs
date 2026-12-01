using System;
using System.Collections.Generic;
using System.Diagnostics;
using Barotrauma;
using Barotrauma.Items.Components;
using ELN.Core;
using FarseerPhysics;
using Microsoft.Xna.Framework;

namespace ELN.Network
{
    /// <summary>
    /// Authoritative network topology, bandwidth allocation, submarine boundary guard,
    /// and dynamic link manager implementing INetworkService.
    /// </summary>
    public sealed class ElnNetworkService : INetworkService
    {
        private const string ElnDataPrefix = "eln_data";
        private const float PowerPollIntervalSeconds = 0.2f;
        private const float TopologyDebounceSeconds = 0.12f;

        private readonly SubmarineBoundaryGuard _boundaryGuard = new();
        private readonly DynamicLinkJournal _linkJournal = new();

        private Dictionary<ushort, ElnGridSnapshot> _gridsById = new();
        private Dictionary<ushort, ElnGridSnapshot> _gridByEntityId = new();
        private Dictionary<ushort, ElnNodeRuntimeState> _nodeStates = new();
        private readonly Dictionary<ushort, Vector2> _bridgePositions = new();
        private readonly HashSet<int> _subIdsWithWirelessPower = new();
        private readonly HashSet<int> _subIdsWithHeavyNodesBlocked = new();
        private readonly HashSet<int> _subIdsOnControllerUps = new();
        private readonly Dictionary<int, float> _wirelessVoltageBySub = new();
        private readonly Dictionary<ushort, bool> _lastHubSupplyState = new();
        private readonly Dictionary<int, List<ElnPowerHubComponent>> _hubsBySub = new();
        private readonly List<ElnControllerComponent> _controllersBuffer = new();
        private readonly Dictionary<int, float> _unwiredWattsBySub = new();
        private readonly Dictionary<int, int> _unwiredCountBySub = new();
        private readonly HashSet<ushort> _seenHubIds = new();
        private readonly List<ushort> _removedHubIdsBuffer = new();
        private List<ElnGridSnapshot> _allGrids = new();

        private bool _topologyDirty;
        private bool _hydratedInitialLinks;
        private bool _lastDebugMode;
        private int _lastDebugItemListCount = -1;
        private int _lastDeployedElnItemCount = -1;
        private float _powerPollAccum;
        private float _topologyDebounceAccum;

        public double AverageTickMicros { get; private set; }

        public event Action<ushort>? OnGridTopologyChanged;
        public event Action<ushort, ushort, bool>? OnDynamicLinkChanged;
        public event Action<ushort, int>? OnWirelessBridgeConfigSynced;
        public event Action<ushort, ElnLevelEmitterConfig>? OnLevelEmitterConfigSynced;
        public event Action<ushort, string>? OnDisplayConfigSynced;
        public event Action<ushort, int, float, float>? OnPowerHubModeSynced;

        public void MarkTopologyDirty()
        {
            _topologyDirty = true;
        }

        public void MarkTopologyDirty(ushort entityId)
        {
            _topologyDirty = true;
            if (entityId != 0)
            {
                if (Entity.FindEntityByID(entityId) is not Item item || item.Removed)
                {
                    var removed = _linkJournal.RemoveEntity(entityId);
                    foreach (var (busId, containerId) in removed)
                    {
                        var busItem = Entity.FindEntityByID(busId) as Item;
                        var containerItem = Entity.FindEntityByID(containerId) as Item;
                        if (busItem != null && containerItem != null)
                        {
                            busItem.RemoveLinked(containerItem);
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
            ElnNodeRegistry.EnsureSeeded();
            _boundaryGuard.EnsureDockingSubscriptions(OnDockingChanged);
            TickWirelessPower(deltaTime);

            bool debugNow = ElnDebugMode.Enabled;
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
                    if (HasPowerOrConditionChanged() || CountDeployedElnItems() != _lastDeployedElnItemCount)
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
            ElnNodeRegistry.EnsureSeeded();
            _boundaryGuard.EnsureDockingSubscriptions(OnDockingChanged);
            TickWirelessPower(0f);

            bool debugNow = ElnDebugMode.Enabled;
            int itemCount = Item.ItemList?.Count ?? 0;

            if (!_hydratedInitialLinks || debugNow != _lastDebugMode)
            {
                _topologyDirty = true;
            }
            else if (debugNow && itemCount != _lastDebugItemListCount)
            {
                _topologyDirty = true;
            }
            else if (!_topologyDirty && (HasPowerOrConditionChanged() || CountDeployedElnItems() != _lastDeployedElnItemCount))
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

        public ElnGridSnapshot? GetGridForEntity(ushort entityId)
        {
            return _gridByEntityId.TryGetValue(entityId, out var grid) ? grid : null;
        }

        public ElnGridSnapshot? GetGridById(ushort gridId)
        {
            return _gridsById.TryGetValue(gridId, out var grid) ? grid : null;
        }

        public ElnGridSnapshot? ResolveGridForTerminal(ushort terminalId, Character? actor = null)
        {
            if (terminalId == 0) { return null; }

            var terminalItem = Entity.FindEntityByID(terminalId) as Item;
            if (terminalItem == null || terminalItem.Removed)
            {
                return GetGridForEntity(terminalId);
            }

            var termComp = terminalItem.GetComponent<ElnTerminalComponent>();
            if (termComp == null || !termComp.IsWireless)
            {
                return GetGridForEntity(terminalId);
            }

            Character? owner = actor ?? (terminalItem.GetRootInventoryOwner() as Character);
            Vector2 pos = owner?.WorldPosition ?? terminalItem.WorldPosition;
            Submarine? sub = owner?.Submarine ?? terminalItem.Submarine;
            CharacterTeamType team = owner?.TeamID ?? sub?.TeamID ?? CharacterTeamType.None;

            if (ElnDebugMode.Enabled)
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

                if (team != CharacterTeamType.None &&
                    grid.TeamId != CharacterTeamType.None &&
                    !Character.IsOnFriendlyTeam(team, grid.TeamId))
                {
                    continue;
                }

                for (int a = 0; a < grid.OnlineWirelessApIds.Count; a++)
                {
                    ushort apId = grid.OnlineWirelessApIds[a];
                    var apItem = Entity.FindEntityByID(apId) as Item;
                    var apComp = apItem != null && !apItem.Removed
                        ? apItem.GetComponent<ElnWirelessAccessPointComponent>()
                        : null;
                    if (apItem == null || apComp == null) { continue; }
                    if (apItem.Submarine?.Info?.IsOutpost == true && apItem.Submarine.TeamID != team) { continue; }

                    float dist = Vector2.Distance(pos, apItem.WorldPosition);
                    candidates.Add(new WirelessApCandidate(apId, grid.GridId, dist, apComp.WirelessRange));
                }
            }

            ushort bestGridId = ElnPermissionGuard.SelectBestWirelessGrid(candidates);
            return bestGridId != 0 ? GetGridById(bestGridId) : null;
        }

        public bool HasAdminPermission(Character? actor, ushort gridId)
        {
            return CheckGridPermission(actor, gridId, isAdmin: true);
        }

        public bool HasCraftPermission(Character? actor, ushort gridId)
        {
            return CheckGridPermission(actor, gridId, isAdmin: false);
        }

        private bool CheckGridPermission(Character? actor, ushort gridId, bool isAdmin)
        {
            if (ElnDebugMode.Enabled || gridId == 0 || actor == null)
            {
                return true;
            }

            var grid = GetGridById(gridId);
            if (grid == null) { return true; }

            string tags = isAdmin ? grid.AdminIdTags : grid.CraftIdTags;
            if (string.IsNullOrWhiteSpace(tags))
            {
                return true;
            }

            Submarine? gridSub = null;
            if (grid.ControllerId != 0 && Entity.FindEntityByID(grid.ControllerId) is Item ctrlItem && !ctrlItem.Removed)
            {
                gridSub = ctrlItem.Submarine;
            }

            return ElnPermissionGuard.CharacterSatisfiesTags(actor, gridSub, tags);
        }

        public ElnCommandResult ExecuteUpdateControllerConfig(Character? actor, ushort controllerId, ElnControllerConfig config)
        {
            if (config == null || controllerId == 0)
            {
                return ElnCommandResult.Fail(ElnResultCode.InvalidTarget, "eln.result.invalidtarget");
            }

            var ctrlItem = Entity.FindEntityByID(controllerId) as Item;
            var ctrlComp = ctrlItem != null && !ctrlItem.Removed ? ctrlItem.GetComponent<ElnControllerComponent>() : null;
            if (ctrlItem == null || ctrlComp == null)
            {
                return ElnCommandResult.Fail(ElnResultCode.InvalidTarget, "eln.result.invalidtarget");
            }

            var grid = GetGridForEntity(controllerId);
            if (actor != null)
            {
                if (actor.Removed || actor.IsDead || actor.IsUnconscious || actor.IsIncapacitated)
                {
                    return ElnCommandResult.Fail(ElnResultCode.CharacterIncapacitated, "eln.result.characterincapacitated");
                }

                bool viaTerminal = ElnServices.Storage != null && ElnServices.Storage.CanActorAccessEntityViaTerminal(actor, controllerId);
                if (!viaTerminal && !CanInteractWithEntity(actor, controllerId))
                {
                    return ElnCommandResult.Fail(ElnResultCode.OutOfRange, "eln.result.outofrange");
                }

                if (grid != null && !HasAdminPermission(actor, grid.GridId))
                {
                    return ElnCommandResult.Fail(ElnResultCode.PermissionDenied, "eln.result.permissiondenied");
                }
            }

            ctrlComp.ApplyConfig(config);
            FlushTopologyIfDirty();
            return ElnCommandResult.Ok(1, "eln.msg.controllerupdated");
        }

        public ElnCommandResult ExecuteUpdateWirelessBridgeConfig(Character? actor, ushort bridgeId, int channel)
        {
            if (bridgeId == 0)
            {
                return ElnCommandResult.Fail(ElnResultCode.InvalidTarget, "eln.result.invalidtarget");
            }

            var bridgeItem = Entity.FindEntityByID(bridgeId) as Item;
            var bridgeComp = bridgeItem != null && !bridgeItem.Removed ? bridgeItem.GetComponent<ElnWirelessBridgeComponent>() : null;
            if (bridgeItem == null || bridgeComp == null)
            {
                return ElnCommandResult.Fail(ElnResultCode.InvalidTarget, "eln.result.invalidtarget");
            }

            var grid = GetGridForEntity(bridgeId);
            if (actor != null)
            {
                if (actor.Removed || actor.IsDead || actor.IsUnconscious || actor.IsIncapacitated)
                {
                    return ElnCommandResult.Fail(ElnResultCode.CharacterIncapacitated, "eln.result.characterincapacitated");
                }

                bool viaTerminal = ElnServices.Storage != null && ElnServices.Storage.CanActorAccessEntityViaTerminal(actor, bridgeId);
                if (!viaTerminal && !CanInteractWithEntity(actor, bridgeId))
                {
                    return ElnCommandResult.Fail(ElnResultCode.OutOfRange, "eln.result.outofrange");
                }

                if (grid != null && !HasAdminPermission(actor, grid.GridId))
                {
                    return ElnCommandResult.Fail(ElnResultCode.PermissionDenied, "eln.result.permissiondenied");
                }
            }

            bridgeComp.Channel = Math.Clamp(channel, 1, 99);
            FlushTopologyIfDirty();
            OnWirelessBridgeConfigSynced?.Invoke(bridgeId, bridgeComp.Channel);
            return ElnCommandResult.Ok(1, "eln.msg.bridgeupdated");
        }

        public ElnCommandResult ExecuteUpdateLevelEmitterConfig(Character? actor, ushort emitterId, ElnLevelEmitterConfig config)
        {
            if (emitterId == 0 || config == null)
            {
                return ElnCommandResult.Fail(ElnResultCode.InvalidTarget, "eln.result.invalidtarget");
            }

            var emitterItem = Entity.FindEntityByID(emitterId) as Item;
            var emitterComp = emitterItem != null && !emitterItem.Removed ? emitterItem.GetComponent<ElnLevelEmitterComponent>() : null;
            if (emitterItem == null || emitterComp == null)
            {
                return ElnCommandResult.Fail(ElnResultCode.InvalidTarget, "eln.result.invalidtarget");
            }

            var grid = GetGridForEntity(emitterId);
            if (actor != null)
            {
                if (actor.Removed || actor.IsDead || actor.IsUnconscious || actor.IsIncapacitated)
                {
                    return ElnCommandResult.Fail(ElnResultCode.CharacterIncapacitated, "eln.result.characterincapacitated");
                }

                bool viaTerminal = ElnServices.Storage != null && ElnServices.Storage.CanActorAccessEntityViaTerminal(actor, emitterId);
                if (!viaTerminal && !CanInteractWithEntity(actor, emitterId))
                {
                    return ElnCommandResult.Fail(ElnResultCode.OutOfRange, "eln.result.outofrange");
                }

                if (grid != null && !HasAdminPermission(actor, grid.GridId))
                {
                    return ElnCommandResult.Fail(ElnResultCode.PermissionDenied, "eln.result.permissiondenied");
                }
            }

            emitterComp.ApplyConfig(config);
            var synced = emitterComp.GetConfig();
            OnLevelEmitterConfigSynced?.Invoke(emitterId, synced);
            return ElnCommandResult.Ok(1, "eln.msg.emitterupdated");
        }

        public ElnCommandResult ExecuteUpdateDisplayConfig(Character? actor, ushort panelId, ELN.Display.ElnDisplayConfig config)
        {
            if (panelId == 0 || config == null)
            {
                return ElnCommandResult.Fail(ElnResultCode.InvalidTarget, "eln.result.invalidtarget");
            }

            ushort masterId = ELN.Display.ElnDisplayClusterManager.ResolveMasterPanelId(panelId);
            var panelItem = Entity.FindEntityByID(masterId) as Item;
            var panelComp = panelItem != null && !panelItem.Removed ? panelItem.GetComponent<ElnDisplayPanelComponent>() : null;
            if (panelItem == null || panelComp == null)
            {
                return ElnCommandResult.Fail(ElnResultCode.InvalidTarget, "eln.result.invalidtarget");
            }

            if (actor != null)
            {
                if (actor.Removed || actor.IsDead || actor.IsUnconscious || actor.IsIncapacitated)
                {
                    return ElnCommandResult.Fail(ElnResultCode.CharacterIncapacitated, "eln.result.characterincapacitated");
                }

                var grid = ELN.Display.ElnDisplayTelemetryService.ResolveGridForPanel(panelItem);
                if (!ElnDebugMode.Enabled && !CanInteractWithEntity(actor, masterId) && !CanInteractWithEntity(actor, panelId))
                {
                    return ElnCommandResult.Fail(ElnResultCode.OutOfRange, "eln.result.outofrange");
                }

                if (grid != null && !HasAdminPermission(actor, grid.GridId))
                {
                    return ElnCommandResult.Fail(ElnResultCode.PermissionDenied, "eln.result.permissiondenied");
                }
            }

            panelComp.ApplyConfig(config);
            string syncedJson = ELN.Display.ElnDisplayConfigCodec.Serialize(panelComp.GetConfigSnapshot());
            OnDisplayConfigSynced?.Invoke(masterId, syncedJson);
            return ElnCommandResult.Ok(1, "eln.display.msg.updated");
        }

        public ElnCommandResult ExecuteToggleDisplaySwitch(Character? actor, ushort panelId, int channel, bool? explicitState)
        {
            if (panelId == 0)
            {
                return ElnCommandResult.Fail(ElnResultCode.InvalidTarget, "eln.result.invalidtarget");
            }

            ushort masterId = ELN.Display.ElnDisplayClusterManager.ResolveMasterPanelId(panelId);
            var panelItem = Entity.FindEntityByID(masterId) as Item;
            var panelComp = panelItem != null && !panelItem.Removed ? panelItem.GetComponent<ElnDisplayPanelComponent>() : null;
            if (panelItem == null || panelComp == null)
            {
                return ElnCommandResult.Fail(ElnResultCode.InvalidTarget, "eln.result.invalidtarget");
            }

            if (actor != null)
            {
                if (actor.Removed || actor.IsDead || actor.IsUnconscious || actor.IsIncapacitated)
                {
                    return ElnCommandResult.Fail(ElnResultCode.CharacterIncapacitated, "eln.result.characterincapacitated");
                }

                if (!ElnDebugMode.Enabled && !CanInteractWithEntity(actor, masterId) && !CanInteractWithEntity(actor, panelId))
                {
                    return ElnCommandResult.Fail(ElnResultCode.OutOfRange, "eln.result.outofrange");
                }
            }

            panelComp.ToggleSwitch(channel, explicitState);
            string syncedJson = ELN.Display.ElnDisplayConfigCodec.Serialize(panelComp.GetConfigSnapshot());
            OnDisplayConfigSynced?.Invoke(masterId, syncedJson);
            return ElnCommandResult.Ok(1, "eln.display.msg.switchtoggled");
        }

        public ElnCommandResult ExecuteUpdatePowerHubMode(
            Character? actor,
            ushort hubId,
            ELN.Power.ElnPowerHubMode mode,
            float reserveRatio = -1f,
            float chargeRateLimitRatio = -1f)
        {
            if (hubId == 0 || !Enum.IsDefined(typeof(ELN.Power.ElnPowerHubMode), mode))
            {
                return ElnCommandResult.Fail(ElnResultCode.InvalidTarget, "eln.result.invalidtarget");
            }

            var hubItem = Entity.FindEntityByID(hubId) as Item;
            var hubComp = hubItem != null && !hubItem.Removed ? hubItem.GetComponent<ElnPowerHubComponent>() : null;
            if (hubItem == null || hubComp == null)
            {
                return ElnCommandResult.Fail(ElnResultCode.InvalidTarget, "eln.result.invalidtarget");
            }

            var grid = GetGridForEntity(hubId);
            if (actor != null)
            {
                if (actor.Removed || actor.IsDead || actor.IsUnconscious || actor.IsIncapacitated)
                {
                    return ElnCommandResult.Fail(ElnResultCode.CharacterIncapacitated, "eln.result.characterincapacitated");
                }

                bool viaTerminal = ElnServices.Storage != null && ElnServices.Storage.CanActorAccessEntityViaTerminal(actor, hubId);
                if (!ElnDebugMode.Enabled && !viaTerminal && !CanInteractWithEntity(actor, hubId))
                {
                    return ElnCommandResult.Fail(ElnResultCode.OutOfRange, "eln.result.outofrange");
                }

                if (grid != null && !HasAdminPermission(actor, grid.GridId))
                {
                    return ElnCommandResult.Fail(ElnResultCode.PermissionDenied, "eln.result.permissiondenied");
                }
            }

            float nextReserve = reserveRatio >= 0f ? Math.Clamp(reserveRatio, 0f, 0.80f) : Math.Clamp(hubComp.ReserveRatio, 0f, 0.80f);
            float nextChargeCap = chargeRateLimitRatio >= 0f ? Math.Clamp(chargeRateLimitRatio, 0.10f, 1.0f) : Math.Clamp(hubComp.ChargeRateLimitRatio, 0.10f, 1.0f);

            hubComp.HubMode = mode;
            hubComp.ReserveRatio = nextReserve;
            hubComp.ChargeRateLimitRatio = nextChargeCap;

            if (hubItem.Submarine != null)
            {
                var allHubs = ElnNodeRegistry.GetPowerHubs();
                for (int i = 0; i < allHubs.Count; i++)
                {
                    var other = allHubs[i];
                    if (other != null && !other.Removed && other.ID != hubId && other.Submarine == hubItem.Submarine &&
                        other.GetComponent<ElnPowerHubComponent>() is { } otherComp)
                    {
                        otherComp.HubMode = mode;
                        otherComp.ReserveRatio = nextReserve;
                        otherComp.ChargeRateLimitRatio = nextChargeCap;
                    }
                }
            }

            OnPowerHubModeSynced?.Invoke(hubId, (int)mode, nextReserve, nextChargeCap);
            return ElnCommandResult.Ok(1, "eln.powerhub.msg.modeupdated");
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

        public ElnNodeRuntimeState? GetNodeState(ushort entityId)
        {
            return _nodeStates.TryGetValue(entityId, out var state) ? state : null;
        }

        public IReadOnlyList<ElnGridSnapshot> GetAllGrids()
        {
            return _allGrids;
        }

        public bool CanLinkBusToContainer(ushort busId, ushort containerItemId, out ElnLinkFailReason reason)
        {
            var busItem = Entity.FindEntityByID(busId) as Item;
            var containerItem = Entity.FindEntityByID(containerItemId) as Item;

            if (busItem != null && !busItem.Removed && ElnLinkerComponent.IsPowerHub(busItem))
            {
                if (containerItem == null || containerItem.Removed || !ElnLinkerComponent.IsPowerContainer(containerItem))
                {
                    reason = ElnLinkFailReason.InvalidEntity;
                    return false;
                }

                if (!ElnDebugMode.Enabled && !_boundaryGuard.CanLink(busItem, containerItem, out reason))
                {
                    return false;
                }

                float hubDist = ElnDebugMode.Enabled ? 0f : Vector2.Distance(busItem.WorldPosition, containerItem.WorldPosition);
                if (!ElnDebugMode.Enabled && hubDist > DynamicLinkJournal.DefaultMaxLinkDistance)
                {
                    reason = ElnLinkFailReason.OutOfRange;
                    return false;
                }

                reason = ElnLinkFailReason.None;
                return true;
            }

            if (busItem == null || busItem.Removed || !ElnLinkerComponent.IsStorageBus(busItem))
            {
                reason = ElnLinkFailReason.InvalidEntity;
                return false;
            }

            if (containerItem == null || containerItem.Removed)
            {
                reason = ElnLinkFailReason.InvalidEntity;
                return false;
            }

            if (!ElnLinkerComponent.IsLinkableContainer(containerItem))
            {
                reason = ElnLinkFailReason.NoItemContainer;
                return false;
            }

            bool boundaryOk = _boundaryGuard.CanLink(busItem, containerItem, out var boundaryReason);
            float distance = ElnDebugMode.Enabled ? 0f : Vector2.Distance(busItem.WorldPosition, containerItem.WorldPosition);

            return _linkJournal.CanAddLink(
                busId,
                containerItemId,
                distance,
                boundaryOk,
                boundaryReason,
                out reason,
                ignoreLimits: ElnDebugMode.Enabled);
        }

        public bool TryLinkBusToContainer(ushort busId, ushort containerItemId, out ElnLinkFailReason reason)
        {
            if (!CanLinkBusToContainer(busId, containerItemId, out reason))
            {
                return false;
            }

            var busItem = Entity.FindEntityByID(busId) as Item;
            var containerItem = Entity.FindEntityByID(containerItemId) as Item;
            if (busItem != null && !busItem.Removed && busItem.GetComponent<ElnPowerHubComponent>() is { } hub)
            {
                hub.SetExplicitCoupledContainer(containerItemId);
                _topologyDirty = true;
                OnDynamicLinkChanged?.Invoke(busId, containerItemId, true);
                reason = ElnLinkFailReason.None;
                return true;
            }

            if (!_linkJournal.TryAddLink(busId, containerItemId, out reason, ignoreLimits: ElnDebugMode.Enabled))
            {
                return false;
            }

            if (busItem != null && containerItem != null && !busItem.linkedTo.Contains(containerItem))
            {
                busItem.linkedTo.Add(containerItem);
            }

            _topologyDirty = true;
            OnDynamicLinkChanged?.Invoke(busId, containerItemId, true);
            return true;
        }

        public bool TryUnlinkBusFromContainer(ushort busId, ushort containerItemId)
        {
            var busItem = Entity.FindEntityByID(busId) as Item;
            var containerItem = Entity.FindEntityByID(containerItemId) as Item;
            if (busItem != null && !busItem.Removed && busItem.GetComponent<ElnPowerHubComponent>() is { } hub)
            {
                if (hub.LinkedPowerContainerId == 0 && (busItem.linkedTo == null || (containerItem != null && !busItem.linkedTo.Contains(containerItem))))
                {
                    return false;
                }
                hub.SetExplicitCoupledContainer(0);
                _topologyDirty = true;
                OnDynamicLinkChanged?.Invoke(busId, containerItemId, false);
                return true;
            }

            bool removed = _linkJournal.TryRemoveLink(busId, containerItemId);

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

        public IReadOnlyList<ushort> GetLinkedContainers(ushort busId)
        {
            return _linkJournal.GetLinkedContainers(busId);
        }

        public IReadOnlyList<ushort> GetBusesForContainer(ushort containerItemId)
        {
            return _linkJournal.GetBusesForContainer(containerItemId);
        }

        public IReadOnlyList<(ushort BusId, ushort ContainerItemId)> GetAllActiveDynamicLinks()
        {
            return _linkJournal.GetAllLinks();
        }

        public void ApplyRemoteLinkDelta(ushort busId, ushort containerItemId, bool isLinked)
        {
            var busItem = Entity.FindEntityByID(busId) as Item;
            var containerItem = Entity.FindEntityByID(containerItemId) as Item;

            if (busItem != null && !busItem.Removed && busItem.GetComponent<ElnPowerHubComponent>() is { } hub)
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
            // Clear native linkedTo for existing ELN journal entries before replacing.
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
            _subIdsOnControllerUps.Clear();
            _wirelessVoltageBySub.Clear();
            _controllersBuffer.Clear();
            _lastHubSupplyState.Clear();
            _allGrids.Clear();
            _topologyDirty = false;
            _hydratedInitialLinks = false;
            _lastDebugMode = false;
            _lastDebugItemListCount = -1;
            _lastDeployedElnItemCount = -1;
            _powerPollAccum = 0f;
            _topologyDebounceAccum = 0f;
            AverageTickMicros = 0.0;
            _hubsBySub.Clear();
            _unwiredWattsBySub.Clear();
            _unwiredCountBySub.Clear();
            _seenHubIds.Clear();
            _removedHubIdsBuffer.Clear();
        }

        private void OnDockingChanged()
        {
            StripInvalidLinks(emitDeltaEvents: Authority.IsServerAuthority);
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
                item.GetComponent<ElnAutoAssemblerComponent>() != null)
            {
                return false;
            }

            if (item.GetComponent<ElnPowerHubComponent>() is { } hub)
            {
                return hub.IsSupplyingWirelessPower || hub.HasPower;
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
                return item.GetComponent<ElnControllerComponent>() != null ||
                       item.GetComponent<ElnDriveComponent>() != null ||
                       IsTerminal(item) ||
                       ElnLinkerComponent.IsStorageBus(item);
            }

            return false;
        }

        private static bool IsDeployedElnNodeItem(Item? item)
        {
            if (item == null || item.Removed || item.ParentInventory != null)
            {
                return false;
            }

            return item.GetComponent<ElnControllerComponent>() != null ||
                   item.GetComponent<ElnPowerHubComponent>() != null ||
                   item.GetComponent<ElnLevelEmitterComponent>() != null ||
                   item.GetComponent<ElnDisplayPanelComponent>() != null ||
                   item.GetComponent<ElnWirelessAccessPointComponent>() != null ||
                   item.GetComponent<ElnWirelessBridgeComponent>() != null ||
                   ElnLinkerComponent.IsStorageBus(item) ||
                   IsTerminal(item) ||
                   ElnLinkerComponent.IsDrive(item) ||
                   ElnLinkerComponent.IsAutoAssembler(item);
        }

        private static int CountDeployedElnItems()
        {
            var nodes = ElnNodeRegistry.GetNodes();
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
            _subIdsOnControllerUps.Clear();
            _wirelessVoltageBySub.Clear();
            _controllersBuffer.Clear();

            var elnNodes = ElnNodeRegistry.GetNodes();
            if (elnNodes.Count == 0)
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

            for (int i = 0; i < elnNodes.Count; i++)
            {
                var item = elnNodes[i];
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
                if (item.GetComponent<ElnControllerComponent>() is { } ctrl)
                {
                    _controllersBuffer.Add(ctrl);
                }

                if (item.GetComponent<ElnPowerHubComponent>() is { } hub)
                {
                    if (!_hubsBySub.TryGetValue(subId, out var hubList))
                    {
                        hubList = new List<ElnPowerHubComponent>(2);
                        _hubsBySub[subId] = hubList;
                    }
                    hubList.Add(hub);
                    continue;
                }

                var powered = item.GetComponent<Powered>();
                if (powered == null || powered.HasPower)
                {
                    continue;
                }

                float watts = 0f;
                if (item.ConditionPercentage >= ElnGridBuilder.MinConditionPercentage)
                {
                    if (powered is ElnAutoAssemblerComponent asm)
                    {
                        watts = asm.IsCrafting ? Math.Max(0f, asm.PowerConsumption) : 0f;
                    }
                    else
                    {
                        watts = Math.Max(0f, powered.PowerConsumption);
                    }
                }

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
                float totalWatts = _unwiredWattsBySub.TryGetValue(subId, out float w) ? w : 0f;
                int nodeCount = _unwiredCountBySub.TryGetValue(subId, out int c) ? c : 0;
                totalWatts += ELN.Power.ElnWirelessPowerGridService.ComputeSubmarineUnwiredDemandWatts(subId, out int shipConsumerCount);
                nodeCount += shipConsumerCount;

                int candidateCount = 0;
                bool hasSubEnergyPool = ELN.Power.ElnEnergyPoolService.GetSnapshot(subId).StoredWMin > 0.05f;
                for (int i = 0; i < hubs.Count; i++)
                {
                    var h = hubs[i];
                    if (h.IsHealthy && ((h.HasWiredPowerInput && h.HasPower) || h.HasPowerBusWire || h.ResolveCoupledPowerContainer() != null || hasSubEnergyPool))
                    {
                        candidateCount++;
                    }
                }
                int activeDivider = Math.Max(1, candidateCount);

                float bestVoltage = 0f;
                bool anySupplying = false;
                for (int i = 0; i < hubs.Count; i++)
                {
                    var h = hubs[i];
                    h.UpdateWirelessSupply(deltaTime, totalWatts, nodeCount, activeDivider);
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
                var powered = ctrl.Item.GetComponent<Powered>();
                bool hasMainPower = (powered == null || powered.HasPower) || _subIdsWithWirelessPower.Contains(subId);
                ctrl.TickEmergencyUps(deltaTime, hasMainPower);
                if (ctrl.IsOnEmergencyUps)
                {
                    _subIdsOnControllerUps.Add(subId);
                }
                if (!ctrl.CanRunHeavyNodes)
                {
                    _subIdsWithHeavyNodesBlocked.Add(subId);
                }
            }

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

                bool condOk = item.ConditionPercentage >= ElnGridBuilder.MinConditionPercentage;
                bool prevCondOk = state.ConditionPercentage >= ElnGridBuilder.MinConditionPercentage;
                if (condOk != prevCondOk)
                {
                    return true;
                }

                if (_bridgePositions.TryGetValue(entityId, out var prevPos) &&
                    Vector2.DistanceSquared(item.WorldPosition, prevPos) > 16f)
                {
                    return true;
                }
            }

            return false;
        }

        private void HydrateAndPruneNativeLinks()
        {
            _hydratedInitialLinks = true;

            var elnNodes = ElnNodeRegistry.GetNodes();
            for (int i = 0; i < elnNodes.Count; i++)
            {
                var item = elnNodes[i];
                if (item == null || item.Removed || !ElnLinkerComponent.IsStorageBus(item))
                {
                    continue;
                }

                if (item.linkedTo == null || item.linkedTo.Count == 0)
                {
                    continue;
                }

                for (int j = item.linkedTo.Count - 1; j >= 0; j--)
                {
                    if (item.linkedTo[j] is not Item targetItem ||
                        targetItem.Removed ||
                        !ElnLinkerComponent.IsLinkableContainer(targetItem))
                    {
                        continue;
                    }

                    if (_linkJournal.IsLinked(item.ID, targetItem.ID))
                    {
                        continue;
                    }

                    if (_boundaryGuard.CanLink(item, targetItem, out _))
                    {
                        _linkJournal.TryAddLink(item.ID, targetItem.ID, out _);
                    }
                    else
                    {
                        item.RemoveLinked(targetItem);
                    }
                }
            }

            StripInvalidLinks(emitDeltaEvents: Authority.IsServerAuthority);
        }

        private void StripInvalidLinks(bool emitDeltaEvents)
        {
            var snapshot = _linkJournal.GetAllLinks();
            for (int i = 0; i < snapshot.Count; i++)
            {
                var (busId, containerId) = snapshot[i];
                var busItem = Entity.FindEntityByID(busId) as Item;
                var containerItem = Entity.FindEntityByID(containerId) as Item;

                bool valid = busItem != null &&
                    !busItem.Removed &&
                    containerItem != null &&
                    !containerItem.Removed &&
                    ElnLinkerComponent.IsStorageBus(busItem) &&
                    ElnLinkerComponent.IsLinkableContainer(containerItem) &&
                    _boundaryGuard.CanLink(busItem, containerItem, out _);

                if (valid) { continue; }

                _linkJournal.TryRemoveLink(busId, containerId);
                if (busItem != null && containerItem != null)
                {
                    busItem.RemoveLinked(containerItem);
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
            bool debugMode = ElnDebugMode.Enabled;
            _lastDebugMode = debugMode;
            _lastDebugItemListCount = Item.ItemList?.Count ?? 0;

            var nodes = new List<ElnNodeInput>();
            var edgeSet = new HashSet<(ushort, ushort)>();
            var subById = new Dictionary<int, Submarine>();
            var subAutoMeshNodes = new Dictionary<int, List<ushort>>();
            var autoContainers = new List<Item>();
            var normalFabricators = new List<Item>();
            var normalDeconstructors = new List<Item>();
            var activeBridges = new List<(Item Item, ElnWirelessBridgeComponent Comp)>();
            _bridgePositions.Clear();
            int deployedElnCount = 0;

            if (Item.ItemList != null)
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
                        normalFabricators.Add(item);
                        if (item.Submarine != null)
                        {
                            subById[item.Submarine.ID] = item.Submarine;
                        }
                    }
                    if (IsDebugAutoMountMachine(item, isFabricator: false))
                    {
                        normalDeconstructors.Add(item);
                        if (item.Submarine != null)
                        {
                            subById[item.Submarine.ID] = item.Submarine;
                        }
                    }

                    // Deployed hardware only (do not mount loose/uninstalled items held in inventory/crates)
                    if (item.ParentInventory != null)
                    {
                        continue;
                    }

                    var controller = item.GetComponent<ElnControllerComponent>();
                    var panel = item.GetComponent<ConnectionPanel>();
                    var wirelessAp = item.GetComponent<ElnWirelessAccessPointComponent>();
                    var wirelessBridge = item.GetComponent<ElnWirelessBridgeComponent>();
                    var levelEmitter = item.GetComponent<ElnLevelEmitterComponent>();
                    var displayPanel = item.GetComponent<ElnDisplayPanelComponent>();
                    var powerHub = item.GetComponent<ElnPowerHubComponent>();
                    bool isBus = ElnLinkerComponent.IsStorageBus(item);
                    bool isTerminal = IsTerminal(item);
                    bool isDrive = ElnLinkerComponent.IsDrive(item);
                    bool isAutoAssembler = ElnLinkerComponent.IsAutoAssembler(item);
                    bool isWirelessAp = wirelessAp != null;
                    bool isWirelessBridge = wirelessBridge != null;
                    bool isLevelEmitter = levelEmitter != null;
                    bool isDisplayPanel = displayPanel != null;
                    bool isPowerHub = powerHub != null;
                    bool isElnDevice = controller != null || isBus || isTerminal || isDrive || isAutoAssembler || isWirelessAp || isWirelessBridge || isLevelEmitter || isDisplayPanel || isPowerHub;
                    bool hasElnConn = HasAnyElnConnection(panel);
                    if (!isElnDevice && !hasElnConn)
                    {
                        continue;
                    }

                    if (isElnDevice)
                    {
                        ElnNodeRegistry.Register(item);
                        if (item.Submarine == null)
                        {
                            TryRepairAttachedSubmarine(item);
                        }
                        deployedElnCount++;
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
                    nodes.Add(new ElnNodeInput
                    {
                        EntityId = item.ID,
                        IsController = controller != null,
                        IsStorageBus = isBus,
                        IsTerminal = isTerminal,
                        IsDrive = isDrive,
                        IsAutoAssembler = isAutoAssembler,
                        IsWirelessAp = isWirelessAp,
                        IsWirelessBridge = isWirelessBridge,
                        IsPowerHub = isPowerHub,
                        ControllerMaxBandwidth = controller?.MaxBandwidth ?? 0,
                        AdminIdTags = controller?.AdminIdTags ?? string.Empty,
                        CraftIdTags = controller?.CraftIdTags ?? string.Empty,
                        HasPower = hasPower,
                        ConditionPercentage = item.ConditionPercentage,
                        Submarine = SubmarineBoundaryGuard.ToBoundaryInfo(item.Submarine)
                    });

                    if (wirelessBridge != null && (debugMode || (hasPower && item.ConditionPercentage >= ElnGridBuilder.MinConditionPercentage)))
                    {
                        activeBridges.Add((item, wirelessBridge));
                        _bridgePositions[item.ID] = item.WorldPosition;
                    }

                    if (panel != null)
                    {
                        CollectElnEdges(item, panel, edgeSet);
                    }
                }
            }

            _lastDeployedElnItemCount = deployedElnCount;

            // Zero-data-wire same-submarine auto-mesh: deployed ELN devices on the same submarine auto-connect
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
                        if (bridgeA.Channel != bridgeB.Channel || bridgeA.Channel <= 0) { continue; }
                        float maxRange = Math.Min(bridgeA.BridgeRange, bridgeB.BridgeRange);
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

            var edges = new List<ElnEdgeInput>(edgeSet.Count);
            foreach (var (a, b) in edgeSet)
            {
                edges.Add(new ElnEdgeInput(a, b));
            }

            var buildResult = ElnGridBuilder.Build(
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
                        int used = ELN.Storage.ElnStorageService.CountUsedSlots(inv);
                        return (used, cap);
                    }
                    return (0, 0);
                },
                debugUnconditional: debugMode,
                getDebugAutoContainers: debugMode
                    ? clusterNodes => ResolveDebugContainersForCluster(clusterNodes, autoContainers, subById)
                    : null,
                isVanillaFabricator: static id => Entity.FindEntityByID(id) is Item it && !it.Removed && ElnLinkerComponent.IsVanillaFabricator(it),
                isVanillaDeconstructor: static id => Entity.FindEntityByID(id) is Item it && !it.Removed && ElnLinkerComponent.IsVanillaDeconstructor(it),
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
                getNormalAutoContainers: !debugMode && autoContainers.Count > 0
                    ? clusterNodes => ResolveDebugContainersForCluster(clusterNodes, autoContainers, subById)
                    : null);

            _allGrids = new List<ElnGridSnapshot>(buildResult.Grids);
            _gridsById = new Dictionary<ushort, ElnGridSnapshot>(buildResult.GridById);
            _gridByEntityId = new Dictionary<ushort, ElnGridSnapshot>(buildResult.GridByEntityId);
            _nodeStates = new Dictionary<ushort, ElnNodeRuntimeState>(buildResult.NodeStates);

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
        private static readonly Identifier LockerTag = "locker".ToIdentifier();
        private static readonly Identifier CrateTag = "crate".ToIdentifier();
        private static readonly Identifier OxygenTankRefillerTag = "oxygentankrefiller".ToIdentifier();
        private static readonly Identifier BatteryRechargerTag = "batterycellrecharger".ToIdentifier();
        private static readonly Identifier ChargingDockTag = "chargingdock".ToIdentifier();
        private static readonly Identifier DontTakeItemsTag = "donttakeitems".ToIdentifier();
        private static readonly Identifier TurretAmmoSourceTag = "turretammosource".ToIdentifier();
        private static readonly Identifier HiddenTag = "hidden".ToIdentifier();

        public static bool IsDebugAutoMountContainer(Item? item)
        {
            if (!ElnLinkerComponent.IsLinkableContainer(item)) { return false; }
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

            return item.HasTag(ContainerTag) ||
                   item.HasTag(LockerTag) ||
                   item.HasTag(CrateTag) ||
                   item.HasTag(OxygenTankRefillerTag) ||
                   item.HasTag(BatteryRechargerTag) ||
                   item.HasTag(ChargingDockTag);
        }

        private static bool IsDebugAutoMountMachine(Item item, bool isFabricator)
        {
            if (item == null || item.Removed || item.ParentInventory != null) { return false; }
            if (item.HasTag(HiddenTag)) { return false; }
            return isFabricator
                ? item.GetComponent<Fabricator>() != null
                : item.GetComponent<Deconstructor>() != null;
        }

        private static IReadOnlyList<ushort> ResolveDebugContainersForCluster(
            IReadOnlyList<ElnNodeInput> clusterNodes,
            List<Item> debugContainers,
            Dictionary<int, Submarine> subById)
        {
            if (debugContainers.Count == 0) { return Array.Empty<ushort>(); }

            var clusterSubIds = new HashSet<int>();
            var clusterTeams = new HashSet<CharacterTeamType>();
            for (int i = 0; i < clusterNodes.Count; i++)
            {
                if (clusterNodes[i].Submarine is { } subInfo)
                {
                    clusterSubIds.Add(subInfo.SubId);
                    clusterTeams.Add(subInfo.TeamId);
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

        private static readonly Identifier TerminalPrefabId = "eln_terminal".ToIdentifier();
        private static readonly Identifier TerminalComponentName = "ElnTerminalComponent".ToIdentifier();

        private static bool IsTerminal(Item item)
        {
            var term = item.GetComponent<ElnTerminalComponent>();
            if (term != null)
            {
                return !term.IsWireless;
            }
            return item.Prefab.Identifier == TerminalPrefabId;
        }

        public static bool IsElnDataConnectionName(string? name)
        {
            return name != null &&
                   name.StartsWith(ElnDataPrefix, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsElnDataConnection(Connection? conn)
        {
            return IsElnDataConnectionName(conn?.Name);
        }

        private static bool HasAnyElnConnection(ConnectionPanel? panel)
        {
            if (panel?.Connections == null) { return false; }
            for (int i = 0; i < panel.Connections.Count; i++)
            {
                if (IsElnDataConnection(panel.Connections[i]))
                {
                    return true;
                }
            }
            return false;
        }

        private static void CollectElnEdges(
            Item item,
            ConnectionPanel panel,
            HashSet<(ushort, ushort)> edgeSet)
        {
            for (int i = 0; i < panel.Connections.Count; i++)
            {
                var conn = panel.Connections[i];
                if (!IsElnDataConnection(conn) || conn.Wires == null) { continue; }

                foreach (var wire in conn.Wires)
                {
                    if (wire == null || wire.Item == null || wire.Item.Removed) { continue; }
                    var other = wire.OtherConnection(conn);
                    if (other == null || !IsElnDataConnection(other)) { continue; }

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
