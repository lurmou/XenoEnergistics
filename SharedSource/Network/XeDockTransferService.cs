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
            if (terminalId == 0) { return false; }
            if (Entity.FindEntityByID(terminalId) is not Item termItem || termItem.Removed || termItem.Submarine == null)
            {
                return false;
            }
            return FindDockedPartnerSubs(termItem.Submarine, null, out _) > 0;
        }

        public static int FindDockedPartnerSubs(Submarine? hostSub, List<Submarine>? outPartners, out string firstName)
        {
            firstName = string.Empty;
            if (hostSub == null) { return 0; }
            int count = 0;
            var team = hostSub.TeamID;
            foreach (var other in hostSub.GetConnectedSubs())
            {
                if (other == null || other.ID == hostSub.ID) { continue; }
                if (!SubmarineBoundaryGuard.IsPlayerManagedSubmarine(other, team)) { continue; }
                count++;
                if (string.IsNullOrEmpty(firstName))
                {
                    firstName = other.Info?.Name ?? $"Sub #{other.ID}";
                }
                outPartners?.Add(other);
            }
            return count;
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

            if (Entity.FindEntityByID(terminalId) is not Item termItem || termItem.Removed || termItem.Submarine == null)
            {
                return result;
            }

            result.PartnerCount = FindDockedPartnerSubs(termItem.Submarine, null, out string partnerName);
            result.PartnerName = partnerName;

            var grid = XeServices.Network.ResolveGridForTerminal(terminalId);
            if (grid == null || !grid.IsOnline)
            {
                return result;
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
            _ = actor;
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

            if (Entity.FindEntityByID(terminalId) is not Item termItem || termItem.Removed || termItem.Submarine == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            var grid = XeServices.Network.ResolveGridForTerminal(terminalId, actor);
            if (grid == null || !grid.IsOnline)
            {
                return XeCommandResult.Fail(XeResultCode.NetworkOffline, "xe.result.networkoffline");
            }

            if (FindDockedPartnerSubs(termItem.Submarine, null, out _) <= 0)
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
