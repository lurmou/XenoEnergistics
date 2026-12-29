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

                // Skip unattached floor-dropped wall nodes (matching xe_display_panel's IsMountedFast check)
                if (item.GetComponent<Holdable>() is { Attachable: true, Attached: false })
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
    }
}
