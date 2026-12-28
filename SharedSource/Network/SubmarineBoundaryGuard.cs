using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using Microsoft.Xna.Framework;

namespace XenoEnergistics.Network
{
    public readonly record struct SubBoundaryInfo(
        int SubId,
        CharacterTeamType TeamId,
        bool IsOutpost);

    /// <summary>
    /// Enforces Submarine.TeamID isolation, blocks NPC outposts and enemy/undocked subs,
    /// and tracks DockingPort.OnDocked / OnUnDocked to mark topology dirty and strip cross-team links.
    /// </summary>
    public sealed class SubmarineBoundaryGuard
    {
        public const float MaxInteractionDistance = 320f;

        private readonly Dictionary<DockingPort, Action> _dockedHandlers = new();
        private readonly Dictionary<DockingPort, Action> _undockedHandlers = new();
        private readonly List<DockingPort> _pruneBuffer = new();

        public static SubBoundaryInfo? ToBoundaryInfo(Submarine? sub)
        {
            if (sub == null) { return null; }
            return new SubBoundaryInfo(sub.ID, sub.TeamID, sub.Info?.IsOutpost ?? false);
        }

        public static bool IsOutpostSub(Submarine? sub) =>
            sub?.Info != null && (sub.Info.Type == SubmarineType.Outpost || sub.Info.Type == SubmarineType.OutpostModule);

        /// <summary>
        /// Returns true for player submarines/shuttles and player-team-owned outposts/modules
        /// (e.g., Home &amp; Harbor or custom player bases), while strictly excluding NPC outposts,
        /// enemy subs, wrecks, beacon stations, and ruins.
        /// </summary>
        public static bool IsPlayerManagedTypeAndTeam(SubmarineType type, CharacterTeamType subTeam, CharacterTeamType effectivePlayerTeam)
        {
            if (type == SubmarineType.Player)
            {
                return subTeam == CharacterTeamType.None ||
                       effectivePlayerTeam == CharacterTeamType.None ||
                       subTeam == effectivePlayerTeam;
            }
            if (type == SubmarineType.Outpost || type == SubmarineType.OutpostModule)
            {
                return subTeam != CharacterTeamType.None &&
                       subTeam != CharacterTeamType.FriendlyNPC &&
                       effectivePlayerTeam != CharacterTeamType.None &&
                       subTeam == effectivePlayerTeam;
            }
            return false;
        }

        /// <summary>
        /// Single source of truth for resolving the effective player team across SP, MP, and PvP.
        /// Explicitly falls back to <see cref="CharacterTeamType.Team1"/> when <see cref="Submarine.MainSub"/>
        /// is absent or has <see cref="CharacterTeamType.None"/> (avoids returning None unexpectedly).
        /// </summary>
        public static CharacterTeamType ResolveEffectivePlayerTeam(Character? actor = null, Submarine? anchorSub = null)
        {
            if (actor != null && actor.TeamID != CharacterTeamType.None && actor.TeamID != CharacterTeamType.FriendlyNPC)
            {
                return actor.TeamID;
            }
            if (anchorSub != null && anchorSub.TeamID != CharacterTeamType.None && anchorSub.TeamID != CharacterTeamType.FriendlyNPC)
            {
                return anchorSub.TeamID;
            }
            if (Submarine.MainSub != null && Submarine.MainSub.TeamID != CharacterTeamType.None && Submarine.MainSub.TeamID != CharacterTeamType.FriendlyNPC)
            {
                return Submarine.MainSub.TeamID;
            }
            return CharacterTeamType.Team1;
        }

        public static bool IsPlayerManagedSubmarine(Submarine? sub, CharacterTeamType playerTeam = CharacterTeamType.None)
        {
            if (sub?.Info == null) { return false; }
            CharacterTeamType effectiveTeam = playerTeam != CharacterTeamType.None
                ? playerTeam
                : ResolveEffectivePlayerTeam();
            return IsPlayerManagedTypeAndTeam(sub.Info.Type, sub.TeamID, effectiveTeam);
        }

        public static bool CanTraverseWire(
            CharacterTeamType gridTeam,
            SubBoundaryInfo? fromSub,
            SubBoundaryInfo? toSub,
            bool areSubsConnected)
        {
            if (fromSub == null || toSub == null) { return false; }
            if (gridTeam == CharacterTeamType.None) { return false; }

            var from = fromSub.Value;
            var to = toSub.Value;

            if (from.IsOutpost && from.TeamId != gridTeam) { return false; }
            if (to.IsOutpost && to.TeamId != gridTeam) { return false; }
            if (from.TeamId != gridTeam || to.TeamId != gridTeam) { return false; }
            if (from.SubId != to.SubId && !areSubsConnected) { return false; }

            return true;
        }

        public static bool CanLinkEntities(
            SubBoundaryInfo? busSub,
            SubBoundaryInfo? targetSub,
            bool areSubsConnected,
            out XeLinkFailReason reason,
            bool bypassBoundary = false)
        {
            if (bypassBoundary)
            {
                reason = XeLinkFailReason.None;
                return true;
            }

            if (busSub == null || targetSub == null)
            {
                reason = XeLinkFailReason.InvalidEntity;
                return false;
            }

            var bus = busSub.Value;
            var target = targetSub.Value;

            if (target.IsOutpost && target.TeamId != bus.TeamId)
            {
                reason = XeLinkFailReason.OutpostProtected;
                return false;
            }

            if (bus.TeamId == CharacterTeamType.None || target.TeamId != bus.TeamId)
            {
                reason = XeLinkFailReason.NotSameTeam;
                return false;
            }

            if (bus.SubId != target.SubId && !areSubsConnected)
            {
                reason = XeLinkFailReason.NotSameTeam;
                return false;
            }

            reason = XeLinkFailReason.None;
            return true;
        }

        public static bool AreSubmarinesConnected(Submarine? subA, Submarine? subB)
        {
            if (subA == null || subB == null) { return false; }
            if (ReferenceEquals(subA, subB)) { return true; }
            return subA.IsConnectedTo(subB);
        }

        public bool CanTraverseWire(CharacterTeamType gridTeam, Submarine? fromSub, Submarine? toSub)
        {
            return CanTraverseWire(
                gridTeam,
                ToBoundaryInfo(fromSub),
                ToBoundaryInfo(toSub),
                AreSubmarinesConnected(fromSub, toSub));
        }

        public bool CanLink(Item? busItem, Item? targetItem, out XeLinkFailReason reason)
        {
            if (busItem == null || busItem.Removed || targetItem == null || targetItem.Removed)
            {
                reason = XeLinkFailReason.InvalidEntity;
                return false;
            }

            if (XeDebugMode.Enabled)
            {
                reason = XeLinkFailReason.None;
                return true;
            }

            return CanLinkEntities(
                ToBoundaryInfo(busItem.Submarine),
                ToBoundaryInfo(targetItem.Submarine),
                AreSubmarinesConnected(busItem.Submarine, targetItem.Submarine),
                out reason);
        }

        public static bool IsLinkedSideBySideOpen(Character? character, Item? item)
        {
            if (character == null || item == null || item.Removed || !item.DisplaySideBySideWhenLinked)
            {
                return false;
            }
            return (character.SelectedItem is { Removed: false } sel && sel.linkedTo != null && sel.linkedTo.Contains(item)) ||
                   (character.SelectedSecondaryItem is { Removed: false } sec && sec.linkedTo != null && sec.linkedTo.Contains(item));
        }

        public bool CanInteract(Character? character, Item? item)
        {
            if (!XePermissionGuard.IsCharacterInteractionEligible(character))
            {
                return false;
            }
            if (item == null || item.Removed)
            {
                return false;
            }
            if (item.GetComponent<XeTerminalComponent>()?.IsWireless == true &&
                ReferenceEquals(item.GetRootInventoryOwner(), character))
            {
                return true;
            }
            if (XeDebugMode.Enabled)
            {
                return true;
            }

            var itemSub = item.Submarine;
            if (itemSub != null &&
                !XePermissionGuard.IsSameTeamForSubmarineAccess(
                    character!.TeamID,
                    itemSub.TeamID,
                    itemSub.Info?.IsOutpost == true))
            {
                return false;
            }

            if (IsLinkedSideBySideOpen(character, item))
            {
                Item? host = null;
                if (character!.SelectedItem is { Removed: false } sel && sel.linkedTo != null && sel.linkedTo.Contains(item))
                {
                    host = sel;
                }
                else if (character.SelectedSecondaryItem is { Removed: false } sec && sec.linkedTo != null && sec.linkedTo.Contains(item))
                {
                    host = sec;
                }
                if (host != null)
                {
                    float hostMaxDist = Math.Max(MaxInteractionDistance, host.InteractDistance);
                    float hostDistSq = Vector2.DistanceSquared(character.WorldPosition, host.WorldPosition);
                    if (float.IsFinite(hostDistSq) && hostDistSq <= hostMaxDist * hostMaxDist && host.IsInteractable(character))
                    {
                        return true;
                    }
                }
            }

            float maxDist = Math.Max(MaxInteractionDistance, item.InteractDistance);
            float distSq = Vector2.DistanceSquared(character!.WorldPosition, item.WorldPosition);
            if (!float.IsFinite(distSq) || distSq > maxDist * maxDist)
            {
                return false;
            }

            return item.IsInteractable(character);
        }

        /// <summary>
        /// Subscribes to DockingPort.OnDocked / OnUnDocked for all active docking ports.
        /// Barotrauma nulls OnDocked / OnUnDocked right after invoking them, so handlers detach their
        /// tracking entry and re-subscribe on the next flush.
        /// </summary>
        public void EnsureDockingSubscriptions(Action onDockOrUndock)
        {
            if (onDockOrUndock == null) { return; }

            _pruneBuffer.Clear();
            foreach (var port in _dockedHandlers.Keys)
            {
                if (port.Item == null || port.Item.Removed)
                {
                    _pruneBuffer.Add(port);
                }
            }
            foreach (var dead in _pruneBuffer)
            {
                if (_dockedHandlers.TryGetValue(dead, out var dh))
                {
                    dead.OnDocked -= dh;
                    _dockedHandlers.Remove(dead);
                }
                if (_undockedHandlers.TryGetValue(dead, out var uh))
                {
                    dead.OnUnDocked -= uh;
                    _undockedHandlers.Remove(dead);
                }
            }

            if (DockingPort.List == null) { return; }

            foreach (var port in DockingPort.List)
            {
                if (port == null || port.Item == null || port.Item.Removed) { continue; }

                if (!_dockedHandlers.ContainsKey(port))
                {
                    var capturedPort = port;
                    Action handler = () =>
                    {
                        _dockedHandlers.Remove(capturedPort);
                        onDockOrUndock();
                    };
                    port.OnDocked += handler;
                    _dockedHandlers[port] = handler;
                }

                if (!_undockedHandlers.ContainsKey(port))
                {
                    var capturedPort = port;
                    Action handler = () =>
                    {
                        _undockedHandlers.Remove(capturedPort);
                        onDockOrUndock();
                    };
                    port.OnUnDocked += handler;
                    _undockedHandlers[port] = handler;
                }
            }
        }

        public void ClearSubscriptions()
        {
            foreach (var (port, handler) in _dockedHandlers)
            {
                port.OnDocked -= handler;
            }
            _dockedHandlers.Clear();

            foreach (var (port, handler) in _undockedHandlers)
            {
                port.OnUnDocked -= handler;
            }
            _undockedHandlers.Clear();
            _pruneBuffer.Clear();
        }
    }
}
