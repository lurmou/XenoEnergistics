namespace XenoEnergistics.Core
{
    /// <summary>
    /// Centralizes periodic scan/sync intervals and deterministic phase offsets so expensive
    /// background refreshes (entity index scans, power trends, telemetry, auto-coupling) never
    /// stack onto the exact same frame on large T3 submarines.
    /// </summary>
    public static class XeTickCadence
    {
        public const double EntityIndexRefreshSeconds = 15.0;
        public const double MachineCacheRefreshSeconds = 15.0;
        public const double ReactorCacheRefreshSeconds = 15.0;
        public const double PowerContainerAutoCoupleSeconds = 5.0;
        public const double WirelessConsumerRefreshSeconds = 15.0;
        public const double ModuleFallbackRefreshSeconds = 1.0;
        public const float PowerTrendSampleIntervalSeconds = 1.0f;
        public const float CellPayloadFlushIntervalSeconds = 1.0f;
        public const float BusRebalanceIntervalSeconds = 0.25f;

        /// <summary>
        /// Computes a stable phase offset in [0, intervalSeconds) for a given submarine/subsystem seed
        /// so multiple submarines or subsystems spread their periodic scans across frames.
        /// </summary>
        public static double ComputePhaseOffset(int seed, int salt, double intervalSeconds)
        {
            if (intervalSeconds <= 0.001) { return 0.0; }
            unchecked
            {
                uint h = (uint)(seed * 73856093) ^ (uint)(salt * 19349663);
                double frac = (h % 1000u) / 1000.0;
                return frac * intervalSeconds;
            }
        }
    }
}
