using System;
using System.Collections.Generic;
using XenoEnergistics.Core;
using XenoEnergistics.Protocol;

namespace XenoEnergistics.Storage
{
    public sealed class TerminalViewerState
    {
        public ulong ClientKey { get; }
        public ushort TerminalId { get; set; }
        public ushort LastGridId { get; set; }
        public bool NeedsFullSnapshot { get; set; } = true;
        public ulong LastSentRevision { get; set; }
        public double LastSentTime { get; set; } = -1.0;
        public double LastValidatedTime { get; set; } = -1.0;

        public TerminalViewerState(ulong clientKey, ushort terminalId)
        {
            ClientKey = clientKey;
            TerminalId = terminalId;
        }
    }

    /// <summary>
    /// Tracks which clients are actively viewing which XE terminals and throttles
    /// DeltaUpdate pushes to ~100ms per viewer.
    /// </summary>
    public sealed class TerminalInterestTracker
    {
        public const double ThrottleIntervalSeconds = 0.1;
        public const double ViewerRevalidateIntervalSeconds = 0.75;

        private readonly Dictionary<ulong, TerminalViewerState> _viewers = new();
        private readonly List<ulong> _evictBuffer = new();
        private double _elapsedSeconds;

        public int ViewerCount => _viewers.Count;

        public void SetViewer(ulong clientKey, ushort terminalId, bool isViewing)
        {
            if (!isViewing || terminalId == 0)
            {
                _viewers.Remove(clientKey);
                return;
            }

            if (_viewers.TryGetValue(clientKey, out var state))
            {
                if (state.TerminalId != terminalId)
                {
                    state.TerminalId = terminalId;
                    state.LastGridId = 0;
                    state.LastSentRevision = 0;
                    state.NeedsFullSnapshot = true;
                    state.LastSentTime = -1.0;
                }
            }
            else
            {
                _viewers[clientKey] = new TerminalViewerState(clientKey, terminalId);
            }
        }

        public bool RemoveViewer(ulong clientKey) => _viewers.Remove(clientKey);

        public bool TryGetViewer(ulong clientKey, out TerminalViewerState? state)
            => _viewers.TryGetValue(clientKey, out state);

        public IReadOnlyCollection<TerminalViewerState> GetViewers() => _viewers.Values;

        public void MarkGridDirty(ushort gridId)
        {
            // No-op if gridId == 0; actual revision comparison happens in Flush.
            // If a viewer's terminal moved grids, Flush detects LastGridId != currentGridId and forces a snapshot.
        }

        public void MarkAllViewersNeedSnapshot()
        {
            foreach (var viewer in _viewers.Values)
            {
                viewer.NeedsFullSnapshot = true;
            }
        }

        public void Flush(
            float deltaTime,
            Func<ushort, XeGridSnapshot?> resolveGridForTerminal,
            ContainerAccounting accounting,
            Action<ulong, XeNetTerminalSnapshot> emitSnapshot,
            Action<ulong, XeNetTerminalDelta> emitDelta,
            Func<ulong, ushort, ushort, bool>? validateViewer = null)
        {
            _elapsedSeconds += Math.Max(0.0, deltaTime);
            if (_viewers.Count == 0) { return; }

            _evictBuffer.Clear();
            foreach (var viewer in _viewers.Values)
            {
                var grid = resolveGridForTerminal(viewer.TerminalId);
                ushort currentGridId = grid?.GridId ?? 0;

                if (validateViewer != null &&
                    (viewer.LastValidatedTime < 0.0 || (_elapsedSeconds - viewer.LastValidatedTime) >= ViewerRevalidateIntervalSeconds))
                {
                    viewer.LastValidatedTime = _elapsedSeconds;
                    if (!validateViewer(viewer.ClientKey, viewer.TerminalId, currentGridId))
                    {
                        _evictBuffer.Add(viewer.ClientKey);
                        continue;
                    }
                }

                if (viewer.NeedsFullSnapshot || viewer.LastGridId != currentGridId)
                {
                    SendSnapshot(viewer, grid, currentGridId, accounting, emitSnapshot);
                    continue;
                }

                if (currentGridId == 0)
                {
                    continue;
                }

                ulong currentRev = accounting.GetGridRevision(currentGridId);
                if (currentRev <= viewer.LastSentRevision)
                {
                    continue;
                }

                if (viewer.LastSentTime >= 0.0 && (_elapsedSeconds - viewer.LastSentTime) < ThrottleIntervalSeconds)
                {
                    continue;
                }

                var delta = accounting.CollectDeltaSince(currentGridId, viewer.LastSentRevision);
                if (delta.Upserted.Count == 0 && delta.Removed.Count == 0)
                {
                    viewer.LastSentRevision = delta.Revision;
                    continue;
                }

                var upsertedNet = new XeNetItemEntry[delta.Upserted.Count];
                for (int i = 0; i < delta.Upserted.Count; i++)
                {
                    var e = delta.Upserted[i];
                    upsertedNet[i] = new XeNetItemEntry
                    {
                        Identifier = e.Key.Identifier,
                        Quality = e.Key.Quality,
                        VariantKey = e.Key.NormalizedVariantKey,
                        UsableCount = e.UsableCount,
                        DegradedCount = e.DegradedCount,
                        MaxStackSize = e.MaxStackSize,
                        VariantItemId = e.VariantItemId,
                        AmmoCount = e.AmmoCount,
                        AmmoCapacity = e.AmmoCapacity,
                        AmmoFillPct = e.AmmoFillPct,
                        PayloadSummary = e.PayloadSummary ?? string.Empty,
                        IsAiLocked = XeServices.Storage?.IsKeyAiLocked(currentGridId, e.Key) ?? e.IsAiLocked
                    };
                }

                var removedNet = new XeItemKey[delta.Removed.Count];
                for (int i = 0; i < delta.Removed.Count; i++)
                {
                    removedNet[i] = delta.Removed[i];
                }

                emitDelta(viewer.ClientKey, new XeNetTerminalDelta
                {
                    TerminalId = viewer.TerminalId,
                    Header = BuildHeader(viewer.TerminalId, grid, accounting.GetGridCapacity(currentGridId)),
                    Upserted = XeNetLimits.ClampArray(upsertedNet, XeNetLimits.MaxTerminalEntries),
                    Removed = XeNetLimits.ClampArray(removedNet, XeNetLimits.MaxTerminalEntries)
                });

                viewer.LastSentRevision = delta.Revision;
                viewer.LastSentTime = _elapsedSeconds;
            }

            if (_evictBuffer.Count > 0)
            {
                for (int i = 0; i < _evictBuffer.Count; i++)
                {
                    _viewers.Remove(_evictBuffer[i]);
                }
                _evictBuffer.Clear();
            }
        }

        public void PushImmediateSnapshot(
            ulong clientKey,
            XeGridSnapshot? grid,
            ContainerAccounting accounting,
            Action<ulong, XeNetTerminalSnapshot> emitSnapshot)
        {
            if (!_viewers.TryGetValue(clientKey, out var viewer)) { return; }
            ushort currentGridId = grid?.GridId ?? 0;
            SendSnapshot(viewer, grid, currentGridId, accounting, emitSnapshot);
        }

        public void Clear()
        {
            _viewers.Clear();
            _evictBuffer.Clear();
            _elapsedSeconds = 0.0;
        }

        private void SendSnapshot(
            TerminalViewerState viewer,
            XeGridSnapshot? grid,
            ushort currentGridId,
            ContainerAccounting accounting,
            Action<ulong, XeNetTerminalSnapshot> emitSnapshot)
        {
            var cap = currentGridId != 0
                ? accounting.GetGridCapacity(currentGridId)
                : new XeStorageCapacity(0, 0, 0);

            var header = BuildHeader(viewer.TerminalId, grid, cap);
            IReadOnlyList<XeAggregatedEntry> entries;
            if (!header.IsWireless && (grid == null || !grid.IsOnline))
            {
                entries = XeServices.Storage?.GetEmergencyColdStartEntries(viewer.TerminalId)
                    ?? Array.Empty<XeAggregatedEntry>();
                header.IsEmergencyColdStart = true;
            }
            else
            {
                entries = currentGridId != 0
                    ? accounting.GetAggregatedEntries(currentGridId)
                    : Array.Empty<XeAggregatedEntry>();
            }

            var netEntries = new XeNetItemEntry[entries.Count];
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                netEntries[i] = new XeNetItemEntry
                {
                    Identifier = e.Key.Identifier,
                    Quality = e.Key.Quality,
                    VariantKey = e.Key.NormalizedVariantKey,
                    UsableCount = e.UsableCount,
                    DegradedCount = e.DegradedCount,
                    MaxStackSize = e.MaxStackSize,
                    VariantItemId = e.VariantItemId,
                    AmmoCount = e.AmmoCount,
                    AmmoCapacity = e.AmmoCapacity,
                    AmmoFillPct = e.AmmoFillPct,
                    PayloadSummary = e.PayloadSummary ?? string.Empty,
                    IsAiLocked = currentGridId != 0 ? (XeServices.Storage?.IsKeyAiLocked(currentGridId, e.Key) ?? e.IsAiLocked) : e.IsAiLocked
                };
            }

            emitSnapshot(viewer.ClientKey, new XeNetTerminalSnapshot
            {
                TerminalId = viewer.TerminalId,
                Header = header,
                Entries = XeNetLimits.ClampArray(netEntries, XeNetLimits.MaxTerminalEntries)
            });

            viewer.LastGridId = currentGridId;
            viewer.NeedsFullSnapshot = false;
            viewer.LastSentRevision = currentGridId != 0 ? accounting.GetGridRevision(currentGridId) : 0UL;
            viewer.LastSentTime = _elapsedSeconds;
        }

        private static XeNetGridHeader BuildHeader(ushort terminalId, XeGridSnapshot? grid, XeStorageCapacity cap)
        {
            bool isDebug = (grid?.IsDebugGrid ?? false) || XeDebugMode.Enabled;
            bool isWireless = Barotrauma.Entity.FindEntityByID(terminalId) is Barotrauma.Item item &&
                              !item.Removed &&
                              item.GetComponent<Barotrauma.Items.Components.XeTerminalComponent>()?.IsWireless == true;

            if (grid == null)
            {
                return new XeNetGridHeader
                {
                    GridId = 0,
                    Status = isWireless ? XeNetworkStatus.OutOfRange : XeNetworkStatus.Offline,
                    BandwidthUsed = 0,
                    BandwidthMax = 0,
                    LinkedCabinetCount = 0,
                    UsedSlots = 0,
                    TotalSlots = 0,
                    MountedCellCount = 0,
                    UsedBytes = 0,
                    TotalBytes = 0,
                    IsDebugMode = isDebug,
                    IsWireless = isWireless,
                    IsEmergencyColdStart = !isWireless
                };
            }

            return new XeNetGridHeader
            {
                GridId = grid.GridId,
                Status = grid.Status,
                BandwidthUsed = grid.BandwidthUsed,
                BandwidthMax = grid.BandwidthMax,
                LinkedCabinetCount = cap.LinkedCabinetCount > 0 ? cap.LinkedCabinetCount : grid.LinkedCabinetCount,
                UsedSlots = cap.UsedSlots,
                TotalSlots = cap.TotalSlots,
                MountedCellCount = cap.MountedCellCount,
                UsedBytes = cap.UsedBytes,
                TotalBytes = cap.TotalBytes,
                IsDebugMode = isDebug,
                IsWireless = isWireless,
                IsEmergencyColdStart = !isWireless && !grid.IsOnline
            };
        }
    }
}
