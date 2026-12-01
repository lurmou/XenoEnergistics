using Barotrauma;

namespace XenoEnergistics
{
    /// <summary>
    /// Centralizes singleplayer/multiplayer authority checks across Client and DedicatedServer builds.
    /// </summary>
    public static class Authority
    {
        public static bool IsSingleplayer => GameMain.NetworkMember == null;

        public static bool IsMultiplayer => GameMain.NetworkMember != null;

        /// <summary>
        /// True when running simulation authoritatively (singleplayer or server).
        /// False on multiplayer clients.
        /// </summary>
        public static bool IsServerAuthority => GameMain.NetworkMember == null || GameMain.NetworkMember.IsServer;

        /// <summary>
        /// True only on a multiplayer client connected to a remote/dedicated server.
        /// </summary>
        public static bool IsClientOnly => GameMain.NetworkMember is { IsClient: true };

        /// <summary>
        /// True only on a multiplayer server.
        /// </summary>
        public static bool IsMultiplayerServer => GameMain.NetworkMember is { IsServer: true };

        /// <summary>
        /// Stable client key for TerminalInterestTracker (0 for local singleplayer; >= 1 for MP clients).
        /// </summary>
        public static ulong LocalClientKey => 0UL;

        public static ulong GetClientKey(Barotrauma.Networking.Client? client)
        {
            return client == null ? 0UL : (ulong)client.SessionId + 1UL;
        }
    }
}
