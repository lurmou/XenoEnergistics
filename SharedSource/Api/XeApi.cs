using System;
using System.Collections.Generic;
using Barotrauma;
using XenoEnergistics.Core;

namespace XenoEnergistics.Api
{
    /// <summary>
    /// Frozen read-only item stock summary returned by <see cref="XeApi.GetAllItemCounts"/>.
    /// Do not rename, remove, or reorder constructor parameters within the same <see cref="XeApi.ApiVersion"/>.
    /// </summary>
    public readonly record struct XeItemStockSummary(
        Identifier Identifier,
        int TotalCount,
        int UsableCount);

    /// <summary>
    /// Frozen, low-surface-area public facade for third-party mod integrations (e.g., JEI recipe viewers,
    /// storage extensions, bridge addons). Prefer this API over internal services such as
    /// <see cref="XeServices"/> or UI view models, which may change between releases.
    /// </summary>
    public static partial class XeApi
    {
        /// <summary>
        /// Monotonically increasing ABI version. Additive changes preserve this number;
        /// breaking signature changes would increment it.
        /// </summary>
        public const int ApiVersion = 1;

        /// <summary>
        /// True when core XE network and storage services are initialized for the active session.
        /// Always check at call time rather than caching permanently in Plugin.Init().
        /// </summary>
        public static bool IsReady =>
            XeServices.Network != null &&
            XeServices.Storage != null;

        /// <summary>
        /// Resolves the online XE grid ID serving the given terminal entity ID.
        /// Returns false on pure MP clients (use <c>ActiveTerminalId</c> / client helpers there)
        /// or when the terminal/grid is offline.
        /// </summary>
        public static bool TryGetGridIdForTerminal(ushort terminalId, out ushort gridId)
        {
            gridId = 0;
            if (terminalId == 0 || XeServices.Network == null)
            {
                return false;
            }
            var grid = XeServices.Network.ResolveGridForTerminal(terminalId);
            if (grid == null || !grid.IsOnline || grid.GridId == 0)
            {
                return false;
            }
            gridId = grid.GridId;
            return true;
        }

        /// <summary>
        /// Returns the authoritative item count on the given XE grid (ME drives, linked physical cabinets,
        /// and adapted external virtual storage). Returns 0 when unavailable.
        /// </summary>
        public static int GetItemCount(ushort gridId, Identifier itemIdentifier, bool usableOnly = false)
        {
            if (gridId == 0 || itemIdentifier.IsEmpty || XeServices.Storage == null)
            {
                return 0;
            }
            var counts = usableOnly
                ? XeServices.Storage.GetUsableItemCountsByIdentifier(gridId, excludeAiLocked: false)
                : XeServices.Storage.GetTotalItemCountsByIdentifier(gridId, excludeAiLocked: false);
            return counts.TryGetValue(itemIdentifier, out int count) ? count : 0;
        }

        /// <summary>
        /// Returns a read-only snapshot of all item counts on the given XE grid.
        /// Returns an empty list when unavailable.
        /// </summary>
        public static IReadOnlyList<XeItemStockSummary> GetAllItemCounts(ushort gridId)
        {
            if (gridId == 0 || XeServices.Storage == null)
            {
                return Array.Empty<XeItemStockSummary>();
            }
            var totals = XeServices.Storage.GetTotalItemCountsByIdentifier(gridId, excludeAiLocked: false);
            if (totals.Count == 0)
            {
                return Array.Empty<XeItemStockSummary>();
            }
            var usables = XeServices.Storage.GetUsableItemCountsByIdentifier(gridId, excludeAiLocked: false);
            var list = new List<XeItemStockSummary>(totals.Count);
            foreach (var kv in totals)
            {
                if (kv.Key.IsEmpty || kv.Value <= 0) { continue; }
                usables.TryGetValue(kv.Key, out int usable);
                list.Add(new XeItemStockSummary(kv.Key, kv.Value, usable));
            }
            return list;
        }

        /// <summary>
        /// Submits an authoritative crafting request through XE's standard command bus,
        /// preserving all permission checks, rate limits, and multiplayer transport routing.
        /// Returns false only when parameters are invalid or the command channel is not ready.
        /// </summary>
        public static bool TryRequestCraft(
            ushort terminalId,
            uint recipeHash,
            Identifier targetIdentifier,
            int count,
            bool autoCraftSubItems,
            Character? actor = null)
        {
            if (terminalId == 0 || recipeHash == 0 || targetIdentifier.IsEmpty || count <= 0)
            {
                return false;
            }
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Automation == null) { return false; }
            }
            else if (XeCommandBus.ClientSendCraftOrder == null)
            {
                return false;
            }
            XeCommandBus.RequestCraftOrder(terminalId, recipeHash, targetIdentifier, count, autoCraftSubItems, actor);
            return true;
        }

        /// <summary>
        /// Additive helper (v1-compatible): returns the total and usable virtual XE item counts
        /// accessible to <paramref name="actor"/> across player-managed submarines (and player outposts
        /// when <paramref name="excludeOutposts"/> is false), without requiring an open terminal UI.
        /// Returns false on pure MP clients or when storage services are unavailable.
        /// </summary>
        public static bool TryGetPlayerAccessibleItemCount(
            Identifier itemIdentifier,
            out int totalCount,
            out int usableCount,
            Character? actor = null,
            bool excludeOutposts = false)
        {
            totalCount = 0;
            usableCount = 0;
            if (!Authority.IsServerAuthority || itemIdentifier.IsEmpty || XeServices.Storage is not XenoEnergistics.Storage.XeStorageService storage)
            {
                return false;
            }
            var counts = new Dictionary<Identifier, (int NonEmpty, int Total)>();
            CharacterTeamType team = XenoEnergistics.Network.SubmarineBoundaryGuard.ResolveEffectivePlayerTeam(actor, actor?.Submarine);
            storage.AccumulatePlayerSubVirtualOwnedCounts(counts, team, excludeOutposts, actor);
            if (!counts.TryGetValue(itemIdentifier, out var pair))
            {
                return true;
            }
            usableCount = pair.NonEmpty;
            totalCount = pair.Total;
            return true;
        }

        /// <summary>
        /// Additive helper (v1-compatible): returns all virtual XE item counts accessible to
        /// <paramref name="actor"/> without requiring an open terminal UI. Returns an empty list
        /// on pure MP clients or when storage services are unavailable.
        /// </summary>
        public static IReadOnlyList<XeItemStockSummary> GetPlayerAccessibleItemCounts(
            Character? actor = null,
            bool excludeOutposts = false)
        {
            if (!Authority.IsServerAuthority || XeServices.Storage is not XenoEnergistics.Storage.XeStorageService storage)
            {
                return Array.Empty<XeItemStockSummary>();
            }
            var counts = new Dictionary<Identifier, (int NonEmpty, int Total)>();
            CharacterTeamType team = XenoEnergistics.Network.SubmarineBoundaryGuard.ResolveEffectivePlayerTeam(actor, actor?.Submarine);
            storage.AccumulatePlayerSubVirtualOwnedCounts(counts, team, excludeOutposts, actor);
            if (counts.Count == 0)
            {
                return Array.Empty<XeItemStockSummary>();
            }
            var list = new List<XeItemStockSummary>(counts.Count);
            foreach (var kv in counts)
            {
                if (kv.Key.IsEmpty || kv.Value.Total <= 0) { continue; }
                list.Add(new XeItemStockSummary(kv.Key, kv.Value.Total, kv.Value.NonEmpty));
            }
            return list;
        }

        /// <summary>
        /// Additive helper (v1-compatible): attempts an authoritative, AI-lock-respecting pull of
        /// <paramref name="count"/> units of <paramref name="itemIdentifier"/> into a target container
        /// or character inventory. Replaces fragile reflection into <c>_mountedCells</c> /
        /// <c>TryPullItemsForMachine</c>. Always checks server authority and storage permissions.
        /// </summary>
        public static bool TryExtractAccessibleItemToInventory(
            Identifier itemIdentifier,
            int count,
            Inventory targetInventory,
            out int immediateMoved,
            out int pendingVirtualSpawns,
            Character? actor = null,
            bool respectAiLock = true)
        {
            immediateMoved = 0;
            pendingVirtualSpawns = 0;
            if (!Authority.IsServerAuthority ||
                itemIdentifier.IsEmpty ||
                count <= 0 ||
                targetInventory == null ||
                XeServices.Storage is not XenoEnergistics.Storage.XeStorageService storage ||
                XeServices.Network == null)
            {
                return false;
            }

            var grids = XeServices.Network.GetAllGrids();
            if (grids.Count == 0) { return false; }

            int remaining = count;
            var accepted = new[] { itemIdentifier };
            Submarine? targetSub = actor?.Submarine ?? (targetInventory.Owner as Item)?.Submarine ?? (targetInventory.Owner as Character)?.Submarine;
            CharacterTeamType team = XenoEnergistics.Network.SubmarineBoundaryGuard.ResolveEffectivePlayerTeam(actor, targetSub);
            for (int i = 0; i < grids.Count && remaining > 0; i++)
            {
                var grid = grids[i];
                if (!grid.IsOnline || grid.GridId == 0) { continue; }
                if (grid.TeamId != CharacterTeamType.None && (team == CharacterTeamType.None || grid.TeamId != team)) { continue; }
                if (actor != null && !XeServices.Network.HasStoragePermission(actor, grid.GridId)) { continue; }

                var reqList = new[]
                {
                    new XeMachinePullRequest
                    {
                        AcceptedIdentifiers = accepted,
                        PreferredIdentifier = itemIdentifier,
                        Amount = remaining,
                        MinCondition = 0f,
                        MaxCondition = 1f,
                        PreferLowestCondition = false
                    }
                };
                if (storage.TryPullItemsForMachine(
                        grid.GridId,
                        reqList,
                        targetInventory,
                        out int moved,
                        out int pending,
                        isStillValid: actor == null ? null : () => actor != null && !actor.Removed,
                        actor: actor,
                        respectAiLock: respectAiLock))
                {
                    int got = moved + pending;
                    immediateMoved += moved;
                    pendingVirtualSpawns += pending;
                    remaining = Math.Max(0, remaining - got);
                }
            }
            return immediateMoved + pendingVirtualSpawns > 0;
        }
    }
}
