using System;
using System.Collections.Generic;
using Barotrauma;
using XenoEnergistics.Core;
using XenoEnergistics.Protocol;
using XenoEnergistics.Storage;

namespace XenoEnergistics.Network
{
    /// <summary>
    /// On-demand docked logistics helper for player-managed submarines &amp; outposts.
    /// Reuses XeStorageService.RebalanceCabinetOnGrid so zero routing logic is duplicated
    /// and 100% real Item conservation is guaranteed.
    /// </summary>
    public static class XeDockTransferService
    {
        public const int MaxMovesPerAction = 64;

        public static bool HasDockedPartnerSub(ushort terminalId)
        {
            var termSub = XeFloorCollectorService.ResolveTerminalSubmarine(terminalId);
            if (termSub == null)
            {
                return false;
            }
            return FindDockedPartnerSubs(termSub, null, out _) > 0;
        }

        public static int FindDockedPartnerSubs(Submarine? hostSub, List<Submarine>? outPartners, out string firstName)
        {
            firstName = string.Empty;
            if (hostSub == null) { return 0; }
            var team = hostSub.TeamID;
            bool hostIsColony = hostSub.Info?.Type is SubmarineType.Outpost or SubmarineType.OutpostModule;
            var matches = new List<Submarine>();
            bool seenOutpost = false;
            foreach (var other in hostSub.GetConnectedSubs())
            {
                if (other == null || other.ID == hostSub.ID) { continue; }
                if (!SubmarineBoundaryGuard.IsPlayerManagedSubmarine(other, team)) { continue; }
                // Collapse connected Outpost/OutpostModule nodes belonging to the same colony into one partner,
                // and skip sibling modules when the host itself is already part of that colony.
                bool otherIsColony = other.Info?.Type is SubmarineType.Outpost or SubmarineType.OutpostModule;
                if (otherIsColony)
                {
                    if (hostIsColony || seenOutpost) { continue; }
                    seenOutpost = true;
                }
                matches.Add(other);
            }
            matches.Sort(static (a, b) => a.ID.CompareTo(b.ID));
            for (int i = 0; i < matches.Count; i++)
            {
                var m = matches[i];
                if (i == 0)
                {
                    firstName = m.Info?.Name ?? $"Sub #{m.ID}";
                }
                outPartners?.Add(m);
            }
            return matches.Count;
        }

        public static XeNetDockTransferStatus InspectDockStatus(ushort terminalId, Character? actor)
        {
            var result = new XeNetDockTransferStatus
            {
                TerminalId = terminalId,
                PartnerName = string.Empty
            };

            if (terminalId == 0 || XeServices.Storage is not XeStorageService storage || XeServices.Network == null)
            {
                return result;
            }

            var termSub = XeFloorCollectorService.ResolveTerminalSubmarine(terminalId, actor);
            if (termSub == null)
            {
                return result;
            }
            if (!XeDebugMode.Enabled && !SubmarineBoundaryGuard.IsPlayerManagedSubmarine(termSub, actor?.TeamID ?? CharacterTeamType.None))
            {
                return result;
            }

            result.PartnerCount = FindDockedPartnerSubs(termSub, null, out string partnerName);
            result.PartnerName = partnerName;

            var grid = XeServices.Network.ResolveGridForTerminal(terminalId, actor);
            if (grid == null || !grid.IsOnline)
            {
                return result;
            }
            if (actor != null && !XeDebugMode.Enabled)
            {
                if (!XePermissionGuard.IsSameTeamForSubmarineAccess(actor, termSub) ||
                    !XeServices.Network.HasStoragePermission(actor, grid.GridId))
                {
                    return result;
                }
            }

            result.GridId = grid.GridId;
            storage.GetDockCabinetStats(
                grid.GridId,
                out int bufferInCabs,
                out int bufferInStacks,
                out int pickupOutCabs);
            result.BufferInCabinetCount = bufferInCabs;
            result.BufferInItemCount = bufferInStacks;
            result.PickupOutCabinetCount = pickupOutCabs;
            result.CanSync = result.PartnerCount > 0 && (bufferInCabs > 0 || pickupOutCabs > 0);
            return result;
        }

        public static XeCommandResult ExecuteDockSync(Character? actor, ushort terminalId, XeDockSyncMode mode)
        {
            if (XeServices.Storage is not XeStorageService storage || XeServices.Network == null)
            {
                return XeCommandResult.Fail(XeResultCode.NetworkOffline, "xe.result.networkoffline");
            }

            if (!XePermissionGuard.IsCharacterInteractionEligible(actor))
            {
                return XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated");
            }

            var termSub = XeFloorCollectorService.ResolveTerminalSubmarine(terminalId, actor);
            if (termSub == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }
            if (!XeDebugMode.Enabled && !SubmarineBoundaryGuard.IsPlayerManagedSubmarine(termSub, actor!.TeamID))
            {
                return XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.linkfail.outpostprotected");
            }

            var grid = XeServices.Network.ResolveGridForTerminal(terminalId, actor);
            if (grid == null || !grid.IsOnline)
            {
                return XeCommandResult.Fail(XeResultCode.NetworkOffline, "xe.result.networkoffline");
            }
            if (!XeDebugMode.Enabled)
            {
                if (!XePermissionGuard.IsSameTeamForSubmarineAccess(actor, termSub) ||
                    (actor!.TeamID != CharacterTeamType.None && grid.TeamId != CharacterTeamType.None && actor.TeamID != grid.TeamId))
                {
                    return XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.linkfail.notsameteam");
                }
                if (!XeServices.Network.HasStoragePermission(actor, grid.GridId))
                {
                    return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
                }
            }

            if (FindDockedPartnerSubs(termSub, null, out _) <= 0)
            {
                return XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.dock.msg.notdocked");
            }

            bool unload = mode == XeDockSyncMode.UnloadBufferIn || mode == XeDockSyncMode.SyncBoth;
            bool refill = mode == XeDockSyncMode.RefillPickupOut || mode == XeDockSyncMode.SyncBoth;
            if (!unload && !refill)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.dock.msg.nothing");
            }

            storage.ExecuteDockTransferOnGrid(grid.GridId, unload, refill, MaxMovesPerAction, out int moved);
            if (moved <= 0)
            {
                return XeCommandResult.Ok(0, "xe.dock.msg.nothing");
            }
            return XeCommandResult.Ok(moved, "xe.dock.msg.synced");
        }
    }
}
