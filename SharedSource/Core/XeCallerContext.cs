using System;
using Barotrauma;
using XenoEnergistics.Network;

namespace XenoEnergistics.Core
{
    /// <summary>
    /// Immutable, zero-allocation capability token proving how a command was initiated.
    /// Players must pass <see cref="TryCreateForPlayer"/> (running eligibility checks at the entry point);
    /// background automation must explicitly request <see cref="ForSystem"/>.
    /// </summary>
    public readonly struct XeCallerContext
    {
        public bool IsSystem { get; }
        public Character? Actor { get; }
        public CharacterTeamType TeamId { get; }
        public ushort SourceTerminalId { get; }
        public string SystemReason { get; }

        private XeCallerContext(
            bool isSystem,
            Character? actor,
            CharacterTeamType teamId,
            ushort sourceTerminalId,
            string systemReason)
        {
            IsSystem = isSystem;
            Actor = actor;
            TeamId = teamId;
            SourceTerminalId = sourceTerminalId;
            SystemReason = systemReason;
        }

        public static bool TryCreateForPlayer(
            Character? actor,
            ushort sourceTerminalId,
            out XeCallerContext context,
            out XeCommandResult fail)
        {
            if (!XePermissionGuard.IsCharacterInteractionEligible(actor))
            {
                context = default;
                fail = XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated");
                return false;
            }

            context = new XeCallerContext(
                isSystem: false,
                actor: actor,
                teamId: actor!.TeamID,
                sourceTerminalId: sourceTerminalId,
                systemReason: string.Empty);
            fail = XeCommandResult.Ok(0, string.Empty);
            return true;
        }

        public static XeCallerContext ForSystem(string reason, CharacterTeamType teamId = CharacterTeamType.None)
        {
            if (string.IsNullOrWhiteSpace(reason))
            {
                throw new ArgumentException("System caller context requires a non-empty reason.", nameof(reason));
            }
            return new XeCallerContext(
                isSystem: true,
                actor: null,
                teamId: teamId,
                sourceTerminalId: 0,
                systemReason: reason);
        }

        public bool IsValid => IsSystem || Actor != null;
    }

    /// <summary>
    /// Immutable, zero-allocation submarine/grid anchor resolving the authoritative controller submarine
    /// rather than relying on bare <c>termItem.Submarine</c> or <c>Submarine.MainSub</c>.
    /// </summary>
    public readonly struct XeGridAnchor
    {
        public ushort GridId { get; }
        public ushort ControllerId { get; }
        public Submarine? ControllerSubmarine { get; }
        public CharacterTeamType TeamId { get; }

        public int SubmarineId => ControllerSubmarine?.ID ?? 0;
        public bool IsValid => ControllerSubmarine != null;

        private XeGridAnchor(
            ushort gridId,
            ushort controllerId,
            Submarine? controllerSubmarine,
            CharacterTeamType teamId)
        {
            GridId = gridId;
            ControllerId = controllerId;
            ControllerSubmarine = controllerSubmarine;
            TeamId = teamId;
        }

        public static XeGridAnchor FromSubmarine(Submarine? submarine, CharacterTeamType teamId = CharacterTeamType.None)
        {
            if (submarine == null)
            {
                return default;
            }
            CharacterTeamType resolvedTeam = teamId != CharacterTeamType.None ? teamId : submarine.TeamID;
            return new XeGridAnchor(0, 0, submarine, resolvedTeam);
        }

        /// <summary>
        /// Pure selector for unit tests and runtime callers: prefers authoritative controller submarine,
        /// then a player-managed terminal submarine, then a player-managed fallback submarine.
        /// </summary>
        public static Submarine? SelectPreferredSubmarine(
            Submarine? controllerSub,
            Submarine? terminalSub,
            bool terminalSubIsPlayerManaged,
            Submarine? fallbackPlayerSub)
        {
            if (controllerSub != null) { return controllerSub; }
            if (terminalSub != null && terminalSubIsPlayerManaged) { return terminalSub; }
            if (fallbackPlayerSub != null) { return fallbackPlayerSub; }
            return terminalSub;
        }

        public static XeGridAnchor ResolveForTerminal(ushort terminalId, CharacterTeamType teamHint = CharacterTeamType.None)
        {
            if (terminalId == 0) { return default; }
            var termItem = Entity.FindEntityByID(terminalId) as Item;
            if (termItem == null || termItem.Removed) { return default; }

            ushort gridId = 0;
            ushort controllerId = 0;
            Submarine? controllerSub = null;

            if (Authority.IsServerAuthority && XeServices.Network != null)
            {
                var grid = XeServices.Network.ResolveGridForTerminal(terminalId);
                if (grid != null)
                {
                    gridId = grid.GridId;
                    controllerId = grid.ControllerId;
                    if (controllerId != 0 &&
                        Entity.FindEntityByID(controllerId) is Item ctrlItem &&
                        !ctrlItem.Removed)
                    {
                        controllerSub = ctrlItem.Submarine;
                    }
                }
            }

            Submarine? termSub = termItem.Submarine;
            if (termSub == null && termItem.GetRootInventoryOwner() is Entity rootOwner)
            {
                termSub = rootOwner.Submarine;
            }

            bool termManaged = termSub != null &&
                               SubmarineBoundaryGuard.IsPlayerManagedSubmarine(termSub, teamHint);
            Submarine? fallbackCtrlSub = null;
            if (controllerSub == null && !termManaged)
            {
                var controllers = XeNodeRegistry.GetControllers();
                for (int i = 0; i < controllers.Count; i++)
                {
                    var c = controllers[i];
                    if (c != null && !c.Removed && c.Submarine != null &&
                        SubmarineBoundaryGuard.IsPlayerManagedSubmarine(c.Submarine, teamHint))
                    {
                        controllerId = c.ID;
                        fallbackCtrlSub = c.Submarine;
                        break;
                    }
                }
            }

            Submarine? chosen = SelectPreferredSubmarine(controllerSub, termSub, termManaged, fallbackCtrlSub);
            CharacterTeamType resolvedTeam = teamHint != CharacterTeamType.None
                ? teamHint
                : (chosen?.TeamID ?? CharacterTeamType.None);
            return new XeGridAnchor(gridId, controllerId, chosen, resolvedTeam);
        }

        public static XeGridAnchor ResolveForTerminal(ushort terminalId, in XeCallerContext caller)
        {
            return ResolveForTerminal(terminalId, caller.TeamId);
        }
    }
}
