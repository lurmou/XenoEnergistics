using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Automation;
using XenoEnergistics.Compat;
using XenoEnergistics.Core;
using XenoEnergistics.Protocol;
using Microsoft.Xna.Framework;

namespace XenoEnergistics.Storage
{
    public sealed partial class XeStorageService
    {
        public XeCommandResult ExecuteUpdateDriveConfig(Character? actor, ushort driveId, XeDriveConfig config)
        {
            EnsureNetworkBound();
            if (config == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            var driveItem = Entity.FindEntityByID(driveId) as Item;
            var drive = driveItem?.GetComponent<XeDriveComponent>();
            if (driveItem == null || driveItem.Removed || drive == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            if (actor != null)
            {
                if (!ValidateActorBase(actor, out var fail))
                {
                    return fail;
                }
                if (!ValidateActorReachAndTeam(actor, driveItem, out fail) &&
                    !CanActorAccessDriveViaTerminal(actor, driveId))
                {
                    return fail;
                }

                var driveGrid = _boundNetwork?.GetGridForEntity(driveId);
                if (driveGrid != null && !_boundNetwork!.HasAdminPermission(actor, driveGrid.GridId))
                {
                    return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
                }
            }

            drive.ApplyConfig(config);
            ReconcileMountsSafe();
            FlushDirtyContainers();
            _interestTracker.MarkAllViewersNeedSnapshot();
            OnDriveConfigSynced?.Invoke(driveId, drive.GetConfig());

            return XeCommandResult.Ok(0, "xe.msg.driveupdated");
        }

        public XeCommandResult ExecuteUpdateBusConfig(Character? actor, ushort busId, XeBusConfig config)
        {
            EnsureNetworkBound();
            if (config == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            if (!ValidateCabinetRuleInteraction(actor, busId, out var hostCtrl, out _, out var fail))
            {
                return fail;
            }

            var hostGrid = _boundNetwork?.GetGridForEntity(hostCtrl!.Item.ID);
            if (actor != null && hostGrid != null && !_boundNetwork!.HasAdminPermission(actor, hostGrid.GridId))
            {
                return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
            }

            var prevCfg = hostCtrl!.GetCabinetConfig(busId);
            if (actor != null && config.AllowLockedAutomation != prevCfg.AllowLockedAutomation)
            {
                var cabIc = (Entity.FindEntityByID(busId) as Item)?.GetComponent<ItemContainer>();
                if (cabIc != null && !XePermissionGuard.CanAccessContainer(cabIc, actor))
                {
                    return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
                }
            }

            hostCtrl.SetCabinetConfig(busId, config);
            _pickupOutBackoff.Remove(busId);

            // AccessMode / Role changes can affect which containers are visible in terminal accounting.
            ReconcileMountsSafe();
            var appliedCfg = hostCtrl.GetCabinetConfig(busId);
            if (appliedCfg.Role == XeBusRole.PickupOut && appliedCfg.AccessMode != XeAccessMode.ReadOnly && hostGrid != null)
            {
                // Run immediately including Pass 2 excess reclaim when user actively edits rules in the Quick-Rule popup.
                int moved = RebalanceCabinetOnGrid(hostGrid.GridId, busId, appliedCfg, maxMoves: 16, respectSelection: false);
                if (moved > 0)
                {
                    _interestTracker.MarkAllViewersNeedSnapshot();
                }
            }
            FlushDirtyContainers();

            OnBusConfigSynced?.Invoke(busId, appliedCfg, new[] { busId });

            return XeCommandResult.Ok(0, "xe.msg.busupdated");
        }

        public XeCommandResult ExecuteAutoZoneBus(Character? actor, ushort busId)
        {
            EnsureNetworkBound();
            if (!ValidateCabinetRuleInteraction(actor, busId, out var hostCtrl, out var cabinetItem, out var fail))
            {
                return fail;
            }

            if (actor != null && _boundNetwork?.GetGridForEntity(hostCtrl!.Item.ID) is { } hostGrid && !_boundNetwork.HasAdminPermission(actor, hostGrid.GridId))
            {
                return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
            }

            var container = cabinetItem?.GetComponent<ItemContainer>();
            if (container == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            var updatedCfg = hostCtrl!.GetCabinetConfig(busId);
            if (!string.IsNullOrWhiteSpace(updatedCfg.AllowTags) || !string.IsNullOrWhiteSpace(updatedCfg.DenyTags))
            {
                updatedCfg.AllowTags = string.Empty;
                updatedCfg.DenyTags = string.Empty;
                hostCtrl.SetCabinetConfig(busId, updatedCfg);
                ReconcileMountsSafe();
                FlushDirtyContainers();
                _interestTracker.MarkAllViewersNeedSnapshot();
            }

            OnBusConfigSynced?.Invoke(busId, hostCtrl.GetCabinetConfig(busId), new[] { busId });
            return XeCommandResult.Ok(0, "xe.msg.autozoned");
        }

        public XeCommandResult ExecuteBulkAutoZone(Character? actor, ushort terminalId)
        {
            EnsureNetworkBound();
            if (!ValidateTerminalInteraction(actor, terminalId, out _, out var grid, out var fail))
            {
                return fail;
            }
            if (grid == null)
            {
                return XeCommandResult.Fail(XeResultCode.NetworkOffline, "xe.result.networkoffline");
            }
            if (actor != null && _boundNetwork != null && !_boundNetwork.HasAdminPermission(actor, grid.GridId))
            {
                return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
            }

            int updated = 0;
            var linkedIds = _gridLinkedCabinets(grid.GridId);
            if (linkedIds != null)
            {
                for (int i = 0; i < linkedIds.Count; i++)
                {
                    ushort cabId = linkedIds[i];
                    if (!ResolveCabinetHostAndConfig(cabId, out var hostCtrl, out var cfg) || hostCtrl == null) { continue; }
                    if (!string.IsNullOrWhiteSpace(cfg.DenyTags) || string.IsNullOrWhiteSpace(cfg.AllowTags)) { continue; }
                    if (Entity.FindEntityByID(cabId) is not Item cabItem || cabItem.Removed) { continue; }
                    if (cabItem.GetComponent<ItemContainer>() is not { } cont) { continue; }

                    // Only migrate auto-generated vanilla tag snapshots back to native vanilla mode; never overwrite custom rules.
                    string derived = AutoZoningService.ComputeTagsFromVanillaContainerTags(cont);
                    if (!string.Equals(cfg.AllowTags.Trim(), derived.Trim(), StringComparison.OrdinalIgnoreCase)) { continue; }
                    cfg.AllowTags = string.Empty;
                    hostCtrl.SetCabinetConfig(cabId, cfg);
                    OnBusConfigSynced?.Invoke(cabId, hostCtrl.GetCabinetConfig(cabId), new[] { cabId });
                    updated++;
                }
            }

            if (updated > 0)
            {
                _interestTracker.MarkAllViewersNeedSnapshot();
            }
            return XeCommandResult.Ok(updated, "xe.msg.bulkautozoned");
        }

        public XeCommandResult ExecuteRebalanceCabinet(Character? actor, ushort busId)
        {
            const int MaxRebalanceMoves = 32;
            EnsureNetworkBound();
            if (!ValidateCabinetRuleInteraction(actor, busId, out var hostCtrl, out var cabinetItem, out var fail))
            {
                return fail;
            }

            if (hostCtrl == null || cabinetItem == null || _boundNetwork?.GetGridForEntity(hostCtrl.Item.ID) is not { } hostGrid)
            {
                return XeCommandResult.Fail(XeResultCode.NetworkOffline, "xe.result.networkoffline");
            }

            if (actor != null && !_boundNetwork.HasAdminPermission(actor, hostGrid.GridId))
            {
                return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
            }

            var container = cabinetItem.GetComponent<ItemContainer>();
            var destInv = container?.Inventory;
            if (container == null || destInv == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            var cfg = hostCtrl.GetCabinetConfig(busId);
            int moved = RebalanceCabinetOnGrid(hostGrid.GridId, busId, cfg, maxMoves: MaxRebalanceMoves, respectSelection: false);

            _pickupOutBackoff.Remove(busId);
            FlushDirtyContainers();
            _interestTracker.MarkAllViewersNeedSnapshot();
            return XeCommandResult.Ok(moved, "xe.msg.rebalanced");
        }

        public void GetDockCabinetStats(ushort gridId, out int bufferInCabinets, out int bufferInStacks, out int pickupOutCabinets)
        {
            bufferInCabinets = 0;
            bufferInStacks = 0;
            pickupOutCabinets = 0;

            for (int i = 0; i < _cachedBufferInCabinets.Count; i++)
            {
                var (gId, cabId) = _cachedBufferInCabinets[i];
                if (gId != gridId) { continue; }
                if (!ResolveCabinetHostAndConfig(cabId, out _, out var cfg) || cfg.Role != XeBusRole.BufferIn) { continue; }
                bufferInCabinets++;
                if (_mountedContainers.TryGetValue(cabId, out var mc) && mc.Item != null && !mc.Item.Removed)
                {
                    var inv = mc.Container?.Inventory;
                    if (inv != null)
                    {
                        for (int s = 0; s < inv.Capacity; s++)
                        {
                            var it = inv.GetItemAt(s);
                            if (it != null && !it.Removed) { bufferInStacks++; }
                        }
                    }
                    var extSlots = new List<XeExternalStorageSlot>();
                    XeExternalStorageRegistry.CollectSlots(mc.Item, extSlots);
                    for (int e = 0; e < extSlots.Count; e++)
                    {
                        if (extSlots[e].CurrentCount > 0) { bufferInStacks++; }
                    }
                }
            }

            for (int i = 0; i < _cachedPickupOutCabinets.Count; i++)
            {
                var (gId, cabId) = _cachedPickupOutCabinets[i];
                if (gId != gridId) { continue; }
                if (!ResolveCabinetHostAndConfig(cabId, out _, out var cfg) || cfg.Role != XeBusRole.PickupOut) { continue; }
                pickupOutCabinets++;
            }
        }

        public void ExecuteDockTransferOnGrid(ushort gridId, bool unloadBufferIn, bool refillPickupOut, int maxMoves, out int moved)
        {
            moved = 0;
            if (maxMoves <= 0) { return; }

            var targets = new List<(int Priority, ushort BusId, XeBusConfig Config)>();
            if (unloadBufferIn)
            {
                for (int i = 0; i < _cachedBufferInCabinets.Count; i++)
                {
                    var (gId, cabId) = _cachedBufferInCabinets[i];
                    if (gId != gridId) { continue; }
                    if (!ResolveCabinetHostAndConfig(cabId, out _, out var cfg) ||
                        cfg.Role != XeBusRole.BufferIn ||
                        cfg.AccessMode == XeAccessMode.WriteOnly)
                    {
                        continue;
                    }
                    targets.Add((cfg.Priority, cabId, cfg));
                }
            }
            if (refillPickupOut)
            {
                for (int i = 0; i < _cachedPickupOutCabinets.Count; i++)
                {
                    var (gId, cabId) = _cachedPickupOutCabinets[i];
                    if (gId != gridId) { continue; }
                    if (!ResolveCabinetHostAndConfig(cabId, out _, out var cfg) ||
                        cfg.Role != XeBusRole.PickupOut ||
                        cfg.AccessMode == XeAccessMode.ReadOnly)
                    {
                        continue;
                    }
                    targets.Add((cfg.Priority, cabId, cfg));
                }
            }

            if (targets.Count == 0) { return; }
            targets.Sort(static (a, b) =>
            {
                int cmp = b.Priority.CompareTo(a.Priority);
                return cmp != 0 ? cmp : a.BusId.CompareTo(b.BusId);
            });

            EnterMountsScope();
            try
            {
                for (int i = 0; i < targets.Count && moved < maxMoves; i++)
                {
                    int budget = maxMoves - moved;
                    int delta = RebalanceCabinetOnGrid(gridId, targets[i].BusId, targets[i].Config, maxMoves: budget, respectSelection: false);
                    moved += delta;
                    _pickupOutBackoff.Remove(targets[i].BusId);
                }
            }
            finally
            {
                ExitMountsScope();
            }

            FlushDirtyContainers();
            FlushDirtyCellAccounting();
            _interestTracker.MarkAllViewersNeedSnapshot();
        }
    }
}
