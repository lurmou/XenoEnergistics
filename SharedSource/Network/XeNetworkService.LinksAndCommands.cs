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

                if (grid != null)
                {
                    if (!HasAdminPermission(actor, grid.GridId))
                    {
                        return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
                    }
                }
                else if (!XePermissionGuard.CharacterSatisfiesTags(actor, ctrlItem.Submarine, ctrlComp.AdminIdTags))
                {
                    return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
                }
            }

            int anchorId = config.PowerGridAnchorId;
            if (anchorId != XenoEnergistics.Power.XeVirtualPowerGridService.AnchorAuto &&
                anchorId != XenoEnergistics.Power.XeVirtualPowerGridService.AnchorPhysicalWireOnly)
            {
                if (anchorId < 0 || anchorId > ushort.MaxValue ||
                    Entity.FindEntityByID((ushort)anchorId) is not Item anchorItem ||
                    anchorItem.Removed ||
                    anchorItem.ParentInventory != null ||
                    ctrlItem.Submarine == null ||
                    anchorItem.Submarine?.ID != ctrlItem.Submarine.ID ||
                    anchorItem.ID == ctrlItem.ID ||
                    anchorItem.GetComponent<Powered>() == null)
                {
                    return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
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
    }
}
